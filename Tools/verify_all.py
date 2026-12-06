#!/usr/bin/env python3
"""Run the Python and Unity EditMode verification gates for Sakura Unity."""

from __future__ import annotations

import argparse
import hashlib
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import time
from urllib.request import urlopen
import xml.etree.ElementTree as ET


ROOT = Path(__file__).resolve().parents[1]
DEFAULT_ASSEMBLY = "Sakura.EditModeTests"
# UniVRM v0.131.4, matching the embedded com.vrmc.vrm package.
UNIVRM_FIXTURE_URL = (
    "https://raw.githubusercontent.com/vrm-c/UniVRM/"
    "efd20f62f1bf0ac3fcc34de1e497324c5197d146/Tests/Models"
)
UNIVRM_FIXTURES = {
    "Alicia_vrm-0.51/AliciaSolid_vrm-0.51.vrm":
        "237bb02efadf8c13a114af91dd8e860173081457dee87017e51011c448d05dc2",
    "Materials/EmissionMigration_v0.106.0.vrm":
        "33d34e83f87ad8ecf60c9db6723dc7324ba86785934cedca5b9ae76dae6fdd84",
    "Materials/EmissionMigration_v0.107.0.vrm":
        "6c0b6e3ee314ad2c2b45d1b7dfa2e79f0e1403cbd013bd2729ba3e3b44374054",
}
# unity-mmd-loader v0.5.1 fixtures that carry third-party model credits.
MMD_FIXTURE_DIR = "Packages/com.yohawing.mmd-loader/Tests/Fixtures/Assets"
MMD_FIXTURE_URL = (
    "https://raw.githubusercontent.com/yohawing/unity-mmd-loader/"
    "8928de9076c79df6dc1263f990725785c245d581/"
    + MMD_FIXTURE_DIR.replace("Packages/", "packages/", 1)
)
MMD_FIXTURES = {
    "test_basic_bone.pmx": "1bcf48129d90e8439e7413d7d7b4acfe8505aaa1dd5625a2db6880646f3b9423",
    "test_hair_physics.pmx": "f4e62dac932f3980a8520565b7cbe9078ce68ea04de39896624072cf65987ad3",
    "test_semi_basic_bone.pmx": "376dafd4e8e8b5d225e36f7453cacebfd857a56d123469e1502ee7525bbed1ba",
}


def prepare_unity_fixtures() -> None:
    prepare_fixture_files(UNIVRM_FIXTURE_URL, ROOT / "Tests" / "Models", UNIVRM_FIXTURES)
    prepare_fixture_files(MMD_FIXTURE_URL, ROOT / MMD_FIXTURE_DIR, MMD_FIXTURES)


def prepare_fixture_files(source_url: str, destination: Path, fixtures: dict[str, str]) -> None:
    for relative_path, expected_hash in fixtures.items():
        fixture = destination / relative_path
        if fixture.exists():
            if hashlib.sha256(fixture.read_bytes()).hexdigest() != expected_hash:
                raise OSError(f"Unexpected Unity fixture checksum at {fixture}")
            continue

        print(f"Downloading Unity test fixture {relative_path}", flush=True)
        with urlopen(f"{source_url}/{relative_path}", timeout=30) as response:
            data = response.read()
        if hashlib.sha256(data).hexdigest() != expected_hash:
            raise OSError(f"Unexpected checksum for downloaded Unity fixture {relative_path}")

        fixture.parent.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(dir=fixture.parent) as staging:
            download = Path(staging) / fixture.name
            download.write_bytes(data)
            download.replace(fixture)


def project_version() -> str | None:
    file = ROOT / "ProjectSettings" / "ProjectVersion.txt"
    if not file.is_file():
        return None
    match = re.search(r"^m_EditorVersion:\s*(\S+)", file.read_text(encoding="utf-8"), re.MULTILINE)
    return match.group(1) if match else None


def find_unity(explicit: str | None) -> Path | None:
    candidates = [explicit, os.environ.get("UNITY_EDITOR"), os.environ.get("UNITY_PATH")]
    version = project_version()
    if version:
        candidates.append(rf"C:\Program Files\Unity\Hub\Editor\{version}\Editor\Unity.exe")
    candidates.append(r"C:\Program Files\Unity\Hub\Editor\6000.3.28f1\Editor\Unity.exe")
    candidates.append(r"C:\Program Files\Unity\Editor\Unity.exe")
    for candidate in candidates:
        if candidate and Path(candidate).is_file():
            return Path(candidate)
    return None


def run_python_tests(timeout: float) -> bool:
    print("\n== Python tests ==", flush=True)
    command = [sys.executable, "-m", "unittest", "discover", "-s", "Tools", "-p", "test_*.py", "-v"]
    environment = dict(os.environ, PYTHONUNBUFFERED="1")
    started = time.monotonic()
    try:
        result = subprocess.run(command, cwd=ROOT, env=environment, timeout=timeout)
    except subprocess.TimeoutExpired:
        print(f"Python tests timed out after {timeout:g}s.", file=sys.stderr)
        return False
    print(f"Python tests finished in {time.monotonic() - started:.1f}s (exit {result.returncode}).")
    return result.returncode == 0


def unity_result(xml_path: Path) -> tuple[bool, str]:
    if not xml_path.is_file():
        return False, "Unity did not write a test result file."
    try:
        root = ET.parse(xml_path).getroot()
    except (OSError, ET.ParseError) as error:
        return False, f"Could not read Unity test results: {error}"
    if root.tag != "test-run":
        return False, f"Unexpected Unity result root: {root.tag}"
    total = int(root.get("total", "0"))
    failed = int(root.get("failed", "0"))
    errors = int(root.get("errors", "0"))
    skipped = int(root.get("skipped", "0"))
    passed = int(root.get("passed", "0"))
    result = root.get("result", "")
    summary = f"{passed} passed, {failed} failed, {errors} errors, {skipped} skipped, {total} total (result {result})"
    # Unity can report Skipped:Ignored at the root when some assemblies contain
    # optional tests. The run must still have executed and passed real tests.
    completed = result.startswith("Passed") or result == "Skipped:Ignored"
    return passed > 0 and passed + skipped == total and failed == 0 and errors == 0 and completed, summary


def run_unity_tests(unity: Path, assembly: str | None, unity_filter: str | None, timeout: float) -> bool:
    print("\n== Unity EditMode tests ==", flush=True)
    stamp = time.strftime("%Y%m%d-%H%M%S")
    output = Path(os.environ.get("SAKURA_VERIFY_DIR", Path(tempfile.gettempdir()) / "SakuraVerification")) / stamp
    output.mkdir(parents=True, exist_ok=True)
    results = output / "editmode-results.xml"
    log = output / "editmode.log"
    command = [
        str(unity), "-batchmode",
        "-projectPath", str(ROOT),
        "-runTests", "-testPlatform", "EditMode",
        "-testResults", str(results),
        "-logFile", str(log),
    ]
    if unity_filter:
        command += ["-testFilter", unity_filter]
    elif assembly:
        command += ["-assemblyNames", assembly]
    print("Running:", " ".join(f'"{part}"' if " " in part else part for part in command), flush=True)
    started = time.monotonic()
    try:
        result = subprocess.run(command, cwd=ROOT, timeout=timeout)
    except subprocess.TimeoutExpired:
        print(f"Unity tests timed out after {timeout:g}s. Log: {log}", file=sys.stderr)
        return False
    passed, summary = unity_result(results)
    elapsed = time.monotonic() - started
    print(f"Unity tests finished in {elapsed:.1f}s (exit {result.returncode}): {summary}")
    print(f"Results: {results}\nLog: {log}")
    if not passed:
        print(f"Unity exited with {result.returncode}. Last log lines:", file=sys.stderr)
        try:
            lines = log.read_text(encoding="utf-8", errors="replace").splitlines()
            print("\n".join(lines[-40:]), file=sys.stderr)
        except OSError:
            pass
        return False
    return result.returncode == 0


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--unity", help="Path to Unity.exe (default: UNITY_EDITOR or the versioned Hub install)")
    parser.add_argument("--unity-assembly", default=DEFAULT_ASSEMBLY, help=f"Unity test assembly (default: {DEFAULT_ASSEMBLY})")
    parser.add_argument("--unity-filter", help="Optional Unity test-name filter; overrides the assembly selection")
    parser.add_argument("--all-unity", action="store_true", help="Run every EditMode test, including package suites")
    parser.add_argument("--skip-python", action="store_true", help="Skip the Python test suite")
    parser.add_argument("--skip-unity", action="store_true", help="Skip the Unity test suite")
    parser.add_argument("--timeout", type=float, default=1800, help="Per-suite timeout in seconds (default: 1800)")
    args = parser.parse_args()

    if args.skip_python and args.skip_unity:
        parser.error("Nothing to run: --skip-python and --skip-unity were both supplied.")

    checks: list[tuple[str, bool]] = []
    if not args.skip_python:
        checks.append(("Python tests", run_python_tests(args.timeout)))

    if not args.skip_unity:
        unity = find_unity(args.unity)
        if unity is None:
            print(
                "Unity editor not found. Set UNITY_EDITOR, pass --unity, or install the version in "
                f"ProjectSettings/ProjectVersion.txt ({project_version() or 'unknown'}).",
                file=sys.stderr,
            )
            checks.append(("Unity EditMode tests", False))
        else:
            try:
                if args.all_unity:
                    prepare_unity_fixtures()
            except OSError as error:
                print(f"Could not prepare Unity test fixtures: {error}", file=sys.stderr)
                checks.append(("Unity EditMode tests", False))
            else:
                checks.append(("Unity EditMode tests", run_unity_tests(
                    unity,
                    None if args.all_unity or args.unity_filter else args.unity_assembly,
                    args.unity_filter,
                    args.timeout,
                )))

    print("\n== Verification summary ==")
    for name, passed in checks:
        print(f"{'PASS' if passed else 'FAIL'}  {name}")
    return 0 if all(passed for _, passed in checks) else 1


if __name__ == "__main__":
    raise SystemExit(main())
