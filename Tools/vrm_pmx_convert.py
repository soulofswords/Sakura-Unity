#!/usr/bin/env python3
"""Safe process bridge for the optional, separately installed Model-To-PMX tool.

The GPL-3.0 converter is not bundled. This bridge accepts only its reviewed pinned
commit, writes into Sakura's converted-model area, never edits the source, and
uses stdin line `CANCEL` to stop the child process and discard its private stage.
"""
from __future__ import annotations

import argparse
import importlib.util
import json
import math
import os
import re
import runpy
import shutil
import subprocess
import struct
import sys
import threading
import time
import uuid
from pathlib import Path

PINNED_COMMIT = "5b00e66ac5585e0c6402ea30ccab5c05fad6db2e"
MAX_INPUT_BYTES = 1024 * 1024 * 1024
MAX_OUTPUT_BYTES = 4 * 1024 * 1024 * 1024


def target_extension(source_ext: str) -> str:
    ext = (source_ext or "").lower()
    if ext == ".vrm": return ".pmx"
    if ext == ".pmx": return ".vrm"
    raise ValueError("Only VRM ↔ PMX conversion is supported.")


def validate_source(model_root: Path, source: Path, max_bytes: int = MAX_INPUT_BYTES) -> Path:
    root = Path(model_root).resolve(strict=True)
    candidate = Path(source).resolve(strict=True)
    if not candidate.is_file() or not candidate.is_relative_to(root):
        raise ValueError("Select a model file inside Sakura's local models folder.")
    target_extension(candidate.suffix)
    size = candidate.stat().st_size
    if size <= 0 or size > max_bytes:
        raise ValueError(f"The selected model must be between 1 byte and {max_bytes // (1024**2)} MiB.")
    return candidate


def safe_name(value: str) -> str:
    value = (value or "").strip()
    if (not value or len(value) > 80 or value in {".", ".."}
            or not re.fullmatch(r"[\w -]+", value, flags=re.UNICODE)):
        raise ValueError("Use a name with letters, numbers, spaces, '_' or '-'.")
    return re.sub(r"\s+", "_", value)


def output_path(model_root: Path, name: str, extension: str, source: Path) -> Path:
    root = Path(model_root).resolve() / "converted"
    if root.resolve() != root:
        raise ValueError("The converted-model folder cannot be a filesystem link.")
    output = (root / safe_name(name)).resolve()
    if output == Path(source).resolve() or not output.is_relative_to(root):
        raise ValueError("Unsafe output path; conversion cannot overwrite its source.")
    if output.exists():
        raise FileExistsError(f"Output already exists: {output}")
    return output


def staging_path(converted_root: Path, job_id: str) -> Path:
    if not re.fullmatch(r"[0-9a-fA-F-]{36}", job_id or ""):
        raise ValueError("Invalid conversion job ID.")
    root = Path(converted_root).resolve()
    stage = (root / (".sakura-convert-" + job_id.lower())).resolve()
    if not stage.is_relative_to(root):
        raise ValueError("Unsafe temporary output path.")
    return stage


def converter_script(converter_root: Path, source_ext: str) -> Path:
    root = Path(converter_root).resolve(strict=True)
    script_name = "vrm2pmx.py" if source_ext.lower() == ".vrm" else "pmx2vrm.py" if source_ext.lower() == ".pmx" else None
    if not script_name:
        target_extension(source_ext)
    script = (root / "convert" / script_name).resolve(strict=True)
    formats = (root / "formats").resolve(strict=True)
    if not script.is_file() or not script.is_relative_to(root) or not formats.is_dir() or not formats.is_relative_to(root):
        raise ValueError("Select the full pinned Model-To-PMX source folder (it must contain convert/ and formats/).")
    try:
        result = subprocess.run(["git", "-C", str(root), "rev-parse", "HEAD"], check=True,
                                capture_output=True, text=True, timeout=10)
        commit = result.stdout.strip().lower()
        changes = subprocess.run(["git", "-C", str(root), "diff", "--name-only", "HEAD", "--", "convert", "formats"],
                                 check=True, capture_output=True, text=True, timeout=10).stdout.strip()
    except (OSError, subprocess.SubprocessError) as exc:
        raise ValueError("Git is required to verify the optional converter's pinned revision.") from exc
    if commit != PINNED_COMMIT:
        raise ValueError(f"Unsupported converter revision. Sakura requires pinned commit {PINNED_COMMIT}.")
    if changes:
        raise ValueError("The converter's tracked convert/ or formats/ files are modified. Select a clean copy of the pinned revision.")
    return script


def validate_pmx_textures(package, references):
    package = Path(package).resolve(strict=True)
    for reference in references:
        if not reference:
            continue
        relative = Path(reference.replace("\\", "/"))
        # Check the converter's exact-path and basename-fallback lookups before either runs.
        if relative.anchor or ":" in reference or ".." in relative.parts or not relative.name or any(
                not (package / candidate).resolve().is_relative_to(package)
                for candidate in (relative, relative.name)):
            raise ValueError("PMX conversion requires all texture references to stay inside the model folder.")


def strip_source_rig(model):
    """Keep rendered geometry and bind every PMX vertex to one neutral root."""
    model["bones"] = [{"name": "Sakura appearance root", "name_en": "Sakura appearance root",
                       "pos": [0.0, 0.0, 0.0], "parent": -1, "layer": 0, "flag": 0,
                       "tail": [0.0, 1.0, 0.0]}]
    for vertex in model["vertices"]:
        vertex.update(wtype=0, wbones=[0], wweights=[])
    for key in ("rigid_bodies", "joints", "frames"):
        model[key] = []
    model["soft_bodies"] = 0
    morphs = model.get("morphs", [])
    kept = {index: morph for index, morph in enumerate(morphs) if morph["kind"] not in (2, 10)}
    mapping = {old: new for new, old in enumerate(kept)}
    for morph in kept.values():
        if morph["kind"] in (0, 9):
            morph["offsets"] = [(mapping[index], weight) for index, weight in morph["offsets"] if index in mapping]
    model["morphs"] = list(kept.values())
    return model


def repair_pmx_weights(model):
    """Keep a usable rig, repairing malformed influences without moving weights to another slot."""
    bones = model["bones"]
    if not bones:
        return
    root = next((index for index, bone in enumerate(bones) if bone["parent"] == -1), 0)
    for vertex in model["vertices"]:
        indices, weights = vertex["wbones"], vertex["wweights"]
        deform = vertex["wtype"]
        if deform == 0:
            weights = [1.0]
        elif deform in (1, 3):
            first = weights[0] if weights else 1.0
            weights = [first, 1.0 - first]
        if (len(indices) == len(weights) and all(0 <= index < len(bones) for index in indices)
                and all(math.isfinite(weight) and 0 <= weight <= 1 for weight in weights)
                and math.isclose(sum(weights), 1.0, abs_tol=1e-5)):
            continue
        totals = {}
        for index, weight in zip(indices, weights):
            if 0 <= index < len(bones) and math.isfinite(weight) and weight > 0:
                totals[index] = totals.get(index, 0.0) + min(1.0, weight)
        items = list(totals.items()) or [(root, 1.0)]
        total = sum(weight for _, weight in items)
        indices = [index for index, _ in items]
        weights = [weight / total for _, weight in items]
        if len(items) == 1:
            vertex.update(wtype=0, wbones=indices, wweights=[])
        elif len(items) == 2:
            vertex.update(wtype=1, wbones=indices, wweights=weights[:1])
        else:
            vertex.update(wtype=2, wbones=(indices + [indices[0]] * 4)[:4], wweights=(weights + [0.0] * 4)[:4])


def normalized_vrm_accessor(document, index, values):
    accessor = document["accessors"][index]
    if not accessor.get("normalized"):
        return values
    component = accessor["componentType"]
    if component in (5121, 5123):
        scale = 255 if component == 5121 else 65535
        return [value / scale for value in values]
    if component in (5120, 5122):
        scale = 127 if component == 5120 else 32767
        return [max(-1.0, value / scale) for value in values]
    return values


def run_guarded_pmx_converter(script, arguments, appearance_only=False):
    script = Path(script)
    parser = script.parent.parent / "formats" / "pmxio.py"
    spec = importlib.util.spec_from_file_location("pmxio", parser)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    read = module.read_pmx

    def read_checked(path):
        model = read(path)
        validate_pmx_textures(Path(path).parent, model["textures"])
        if appearance_only:
            return strip_source_rig(model)
        repair_pmx_weights(model)
        return model

    if appearance_only:
        write = module.write_pmx
        module.write_pmx = lambda model, path: write(strip_source_rig(model), path)
    module.read_pmx = read_checked
    sys.modules["pmxio"] = module
    if script.name == "vrm2pmx.py":
        vrm_spec = importlib.util.spec_from_file_location("vrmio", parser.with_name("vrmio.py"))
        vrmio = importlib.util.module_from_spec(vrm_spec)
        vrm_spec.loader.exec_module(vrmio)
        accessor = vrmio.read_accessor
        vrmio.read_accessor = lambda gltf, data, index: normalized_vrm_accessor(gltf, index, accessor(gltf, data, index))
        sys.modules["vrmio"] = vrmio
    sys.argv = [str(script), *arguments]
    runpy.run_path(str(script), run_name="__main__")


def mapping_report(source_name: str, output_name: str, source_ext: str, output_bytes: int, appearance_only=False) -> dict:
    direction = "VRM to PMX" if source_ext.lower() == ".vrm" else "PMX to VRM"
    return {
        "schema": 1, "status": "needs-review", "direction": direction,
        "mode": "appearance" if appearance_only else "rigged",
        "source": Path(source_name).name, "output": Path(output_name).name,
        "output_bytes": output_bytes, "converter_commit": PINNED_COMMIT,
        "limitations": [
            ("Source bones and skin weights are omitted; the target uses neutral placeholders."
             if appearance_only else "Bone hierarchy and up to four skin influences per vertex are converted. PMX SDEF/QDEF use linear skinning in VRM; bone axes, constraints, and IK may need target-side adjustment."),
            "⚠️ Morphs/Expressions: Support depends on source data structure. Not guaranteed one-to-one mapping; some shapes may be lost or altered.",
            "⚠️ Materials & Textures: Converted best-effort. Alpha channels, toon shading, sphere mapping, and MToon properties may change unexpectedly. Re-apply materials manually if needed.",
            ("Source spring bones, rigid bodies, joints, and bone morphs are omitted." if appearance_only else
             "Spring bones, rigid bodies, and bone morphs have different format semantics. Check the target rig's physics separately."),
            "⚠️ Scale & Axes: Scale factors and forward-axis conventions (Y-up vs Z-up) can differ. Verify stance, handedness, and camera framing after conversion.",
            "⚠️ Audio & Physics: Physics parameters and audio clips are not transferred; configure separately in the target engine.",
        ],
    }


def emit(progress: int, message: str) -> None:
    print("SAKURA_PROGRESS " + json.dumps({"progress": max(0, min(100, progress)), "message": message}, ensure_ascii=False), flush=True)


def normalize_vrm(path: Path) -> bool:
    """Omit the converter's absent thumbnail rather than writing an invalid null index."""
    raw = Path(path).read_bytes()
    if len(raw) < 20 or struct.unpack_from("<III", raw) != (0x46546C67, 2, len(raw)):
        raise ValueError("Converter produced an invalid VRM/GLB header.")
    length, kind = struct.unpack_from("<II", raw, 12)
    if kind != 0x4E4F534A or length % 4 or length > len(raw) - 20:
        raise ValueError("Converter produced an invalid VRM JSON chunk.")
    document = json.loads(raw[20:20 + length])
    meta = document.get("extensions", {}).get("VRMC_vrm", {}).get("meta", {})
    if "thumbnailImage" not in meta or meta["thumbnailImage"] is not None:
        return False
    del meta["thumbnailImage"]
    encoded = json.dumps(document, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
    encoded += b" " * (-len(encoded) % 4)
    tail = raw[20 + length:]
    Path(path).write_bytes(struct.pack("<III", 0x46546C67, 2, 20 + len(encoded) + len(tail))
                          + struct.pack("<II", len(encoded), kind) + encoded + tail)
    return True


def parse_args(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--input", required=True)
    parser.add_argument("--model-root", required=True)
    parser.add_argument("--converter-root", required=True)
    parser.add_argument("--python", required=True, dest="python_exe")
    parser.add_argument("--output-name", required=True)
    parser.add_argument("--job-id", required=True)
    parser.add_argument("--appearance-only", action="store_true")
    return parser.parse_args(argv)


def run(args) -> int:
    desktop = Path(args.model_root).resolve(strict=True)
    model_root = (desktop / "models").resolve(strict=True)
    requested = Path(args.input).absolute()
    resolved = requested.resolve(strict=True)
    allowed_root = model_root
    if not resolved.is_relative_to(model_root) and requested.suffix.lower() == ".pmx":
        from backend_bridge import linked_pmx_library
        library = linked_pmx_library(desktop)
        if library is not None and resolved == requested and resolved.is_relative_to(library):
            allowed_root = library
    source = validate_source(allowed_root, resolved)
    output_ext = target_extension(source.suffix)
    name = safe_name(args.output_name)
    converter = Path(args.converter_root).resolve(strict=True)
    script = converter_script(converter, source.suffix)
    python_exe = Path(args.python_exe).resolve(strict=True)
    if not python_exe.is_file():
        raise ValueError("Select an installed Python executable.")
    final = output_path(model_root, name, output_ext, source)
    converted_root = final.parent
    converted_root.mkdir(parents=True, exist_ok=True)
    stage = staging_path(converted_root, args.job_id)
    stage.mkdir()
    staged_model = stage / (name + output_ext)
    report_path = stage / "mapping-report.json"
    child = None
    cancelled = threading.Event()

    def read_cancel():
        try:
            if sys.stdin.readline().strip().upper() == "CANCEL":
                cancelled.set()
                if child and child.poll() is None:
                    child.terminate()
        except OSError:
            pass

    threading.Thread(target=read_cancel, daemon=True).start()
    try:
        if source.suffix.lower() == ".vrm":
            command = [str(python_exe), str(Path(__file__).resolve()), "--guarded-pmx", str(script), str(source),
                       "--out", str(staged_model), "--name", name]
        else:
            command = [str(python_exe), str(Path(__file__).resolve()), "--guarded-pmx", str(script), str(source),
                       "--out", str(staged_model), "--title", name, "--author", "Sakura"]
        if args.appearance_only:
            command.insert(3, "--appearance-only")
        emit(4, "Verifying pinned converter and preparing a private output folder")
        environment = dict(os.environ, PYTHONUTF8="1", PYTHONIOENCODING="utf-8")
        child = subprocess.Popen(command, cwd=str(converter), stdin=subprocess.DEVNULL, env=environment,
                                 stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True,
                                 encoding="utf-8", errors="replace", bufsize=1)
        emit(10, "Running optional converter; model inspection is still required")
        last_emit = time.monotonic()
        converter_log = []
        if child.stdout:
            for line in child.stdout:
                line = line.rstrip()
                if line and len(converter_log) < 300:
                    converter_log.append(line[:2000])
                if line:
                    print("SAKURA_CONVERTER_LOG " + line[:2000], flush=True)
                if time.monotonic() - last_emit >= 2:
                    emit(12, "Converter is processing the model; this tool does not expose a precise percent")
                    last_emit = time.monotonic()
        code = child.wait()
        if cancelled.is_set():
            emit(0, "Conversion cancelled")
            return 130
        if code != 0:
            raise RuntimeError(f"External converter exited with code {code}.")
        if not staged_model.is_file() or staged_model.stat().st_size <= 0:
            raise RuntimeError("Converter exited successfully but did not produce the requested model file.")
        normalized_thumbnail = normalize_vrm(staged_model) if output_ext == ".vrm" else False
        files = [p for p in stage.rglob("*") if p.is_file()]
        total = sum(p.stat().st_size for p in files)
        if total > MAX_OUTPUT_BYTES:
            raise RuntimeError("Converted package exceeds Sakura's 4 GiB output limit.")
        report = mapping_report(source.name, staged_model.name, source.suffix, total, args.appearance_only)
        report["converter_log"] = converter_log
        report["omitted_null_thumbnail"] = normalized_thumbnail
        report_path.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
        # Windows rename fails if a destination appeared while the tool ran. It never replaces.
        os.rename(stage, final)
        final_model = final / staged_model.name
        emit(100, "Conversion complete; inspect the model and mapping report")
        print("SAKURA_RESULT " + json.dumps({"output": str(final_model), "folder": str(final),
                                             "report": str(final / report_path.name)}, ensure_ascii=False), flush=True)
        return 0
    finally:
        if child is not None and child.poll() is None:
            child.terminate()
            try: child.wait(timeout=5)
            except subprocess.TimeoutExpired: child.kill(); child.wait(timeout=5)
        if stage.exists():
            shutil.rmtree(stage, ignore_errors=True)


if __name__ == "__main__":
    for stream in (sys.stdout, sys.stderr):
        if hasattr(stream, "reconfigure"):
            stream.reconfigure(encoding="utf-8", errors="replace")
    try:
        if sys.argv[1:2] == ["--guarded-pmx"]:
            arguments = sys.argv[2:]
            appearance_only = arguments[:1] == ["--appearance-only"]
            if appearance_only:
                arguments = arguments[1:]
            run_guarded_pmx_converter(arguments[0], arguments[1:], appearance_only)
            raise SystemExit(0)
        raise SystemExit(run(parse_args()))
    except Exception as error:
        print("SAKURA_CONVERTER_ERROR " + str(error), file=sys.stderr, flush=True)
        raise SystemExit(2)
