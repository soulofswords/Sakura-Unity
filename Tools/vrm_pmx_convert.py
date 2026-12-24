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


def texture_key(name):
    return name.replace(chr(92), "/").casefold()


def texture_overrides(source):
    source = Path(source)
    config = source.parent / "textures.json"
    if not config.is_file():
        return {}, {}
    if config.resolve() != config or config.stat().st_size > 2 * 1024 * 1024:
        raise ValueError("Invalid or oversized textures.json")
    data = json.loads(config.read_text(encoding="utf-8-sig"))
    parts = next((v for k,v in data.get("materials",{}).items()
                  if k.casefold() == source.name.casefold()), {})
    aliases = {texture_key(k):v for k,v in data.get("textures",{}).items()}
    return parts, aliases


def apply_texture_overrides(source, model):
    parts, aliases = texture_overrides(source)
    if not parts and not aliases:
        return
    textures = model["textures"]
    indices = {texture_key(name):i for i,name in enumerate(textures)}
    for i, material in enumerate(model["materials"]):
        for slot,field in (("diffuse","tex"),("sphere","sph"),("toon","toon")):
            index = material[field]
            shared = slot == "toon" and material["toon_flag"]
            original = textures[index] if not shared and 0 <= index < len(textures) else ""
            target = parts.get(str(i),{}).get(slot)
            if target is None and original:
                target = aliases.get(texture_key(original))
            if target is None:
                continue
            if not isinstance(target,str) or not target.strip():
                raise ValueError(f"Invalid {slot} override on material {i}")
            validate_pmx_textures(Path(source).parent,[target])
            rel = target.replace(chr(92),"/")
            if not (Path(source).parent / rel).is_file():
                raise ValueError(f"Missing {slot} override on material {i}: {rel}")
            key = texture_key(rel)
            if key not in indices:
                indices[key] = len(textures)
                textures.append(rel)
            material[field] = indices[key]
            if slot == "toon":
                material["toon_flag"] = 0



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


def repair_parent_chains(bones):
    """Match Sakura's runtime repair without reordering skin or IK indices."""
    done = set()
    repaired = []
    for i in range(len(bones)):
        seen = set()
        while i not in done:
            seen.add(i)
            parent = bones[i]["parent"]
            if parent == -1:
                break
            if parent in seen or not 0 <= parent < len(bones):
                bones[i]["parent"] = -1
                repaired.append(i)
                break
            i = parent
        done.update(seen)
    return repaired


def repair_unused_vertices(model):
    """Keep orphan coordinates out of VRM accessor bounds without changing indices."""
    vertices, faces = model.get("vertices", []), model.get("faces", [])
    if not faces:
        return 0
    used = bytearray(len(vertices))
    for index in faces:
        if not 0 <= index < len(vertices):
            raise ValueError("PMX triangle refers to an invalid vertex")
        used[index] = 1
    if 0 not in used:
        return 0
    anchor = vertices[faces[0]]["pos"]
    count = 0
    for i, vertex in enumerate(vertices):
        if not used[i] and vertex["pos"] != anchor:
            vertex["pos"] = anchor
            count += 1
    return count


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


def _scale(points, target, default):
    ys = [p["pos"][1] for p in points] or [0]
    span = max(ys) - min(ys)
    return target / span if span > 1e-6 else default


def _parents(nodes):
    return {child: i for i, node in enumerate(nodes) for child in node.get("children", [])}


def _fix_spine(doc):
    # MMD upper and lower body are often siblings. VRM needs spine under hips.
    human = doc["extensions"]["VRMC_vrm"]["humanoid"]["humanBones"]
    nodes = doc["nodes"]
    hips, spine = (human[key]["node"] for key in ("hips", "spine"))
    parents = _parents(nodes)
    if spine not in parents or parents.get(hips) != parents[spine]:
        return
    nodes[parents[spine]]["children"].remove(spine)
    nodes[hips].setdefault("children", []).append(spine)
    nodes[spine]["translation"] = [a-b for a,b in zip(nodes[spine]["translation"], nodes[hips]["translation"])]


def add_vrm_physics(doc, model):
    _fix_spine(doc)
    nodes = doc["nodes"]
    skin = doc["skins"][0]["joints"]
    scale = _scale(model["vertices"], 1.6, .08)
    protected = {h["node"] for h in doc["extensions"]["VRMC_vrm"]["humanoid"]["humanBones"].values()}
    springs, colliders, groups = [], [], {}
    dynamic = {}
    strength = {}
    for joint in model["joints"]:
        index = joint["rb_b"]
        strength[index] = max(strength.get(index, 0), *map(abs, joint["spring_rot"]))
    for i, rb in enumerate(model["rigid_bodies"]):
        b = rb["bone"]
        if not 0 <= b < len(skin):
            continue
        node = skin[b]
        radius = max(.0001, rb["size"][0] * scale)
        if rb["mode"] == 0:
            offset = [(a-b)*s for a,b,s in zip(rb["pos"], model["bones"][b]["pos"], (scale,scale,-scale))]
            groups.setdefault(rb["group"], []).append(len(colliders))
            colliders.append(dict(node=node, shape={"sphere":dict(offset=offset, radius=radius)}))
        elif node not in protected and node not in dynamic:
            mass = max(.01, rb["mass"])
            stiffness = min(20, math.sqrt(strength.get(i, 0)/mass) + .5)
            dynamic[node] = (dict(node=node, hitRadius=radius, stiffness=stiffness,
                                  dragForce=min(.95,max(0,rb["rot_damp"])), gravityPower=min(1,mass*.3),
                                  gravityDir=[0,-1,0]), rb["mask"])
    parents = _parents(nodes)
    children = {n:[c for c in nodes[n].get("children",[]) if c in dynamic] for n in dynamic}
    for root in dynamic:
        if len(children.get(parents.get(root), [])) == 1:
            continue
        n = root
        chain = []
        while True:
            chain.append(dynamic[n][0])
            if len(children[n]) != 1:
                break
            n = children[n][0]
        # VRM simulates pairs. Give terminal bones a non-skinned local tip.
        if not children[n] or len(chain) == 1:
            delta = nodes[n]["translation"]
            if math.hypot(*delta) < 1e-6:
                delta = [0,-.01,0]
            nodes[n].setdefault("children", []).append(len(nodes))
            chain.append(dict(chain[-1],node=len(nodes)))
            nodes.append(dict(name="SakuraSpringTip", translation=delta))
        springs.append(dict(name=nodes[root]["name"], joints=chain,
                                colliderGroups=[i for i,g in enumerate(groups) if not dynamic[root][1] & (1<<g)]))
    if springs:
        for spring in springs:
            if not spring["colliderGroups"]:
                del spring["colliderGroups"]
        doc.setdefault("extensionsUsed", []).append("VRMC_springBone")
        spec = dict(specVersion="1.0", springs=springs)
        if colliders:
            spec.update(colliders=colliders, colliderGroups=[dict(colliders=v) for v in groups.values()])
        doc["extensions"]["VRMC_springBone"] = spec
    return dict(source_bones=len(model["bones"]), skin_joints=len(skin), source_rigid_bodies=len(model["rigid_bodies"]),
                source_joints=len(model["joints"]), spring_chains=len(springs), colliders=len(colliders),
                source_morphs=len(model["morphs"]), target_morphs=len(doc["meshes"][0].get("extras",{}).get("targetNames",[])),
                materials=len(doc["materials"]), embedded_images=len(doc.get("images",[])))


def vrm_chains(doc):
    ext = doc.get("extensions", {})
    if "VRMC_springBone" in ext:
        spec = ext["VRMC_springBone"]
        return spec.get("springs", []), spec.get("colliders", []), spec.get("colliderGroups", [])
    spec = ext.get("VRM",{}).get("secondaryAnimation",{})
    springs, colliders, groups = [], [], []
    for group in spec.get("colliderGroups", []):
        ids = []
        for c in group.get("colliders", []):
            ids.append(len(colliders))
            offset = [c.get("offset",{}).get(k,0) for k in "xyz"]
            colliders.append(dict(node=group["node"],shape={"sphere":dict(radius=c["radius"],offset=offset)}))
        groups.append(dict(colliders=ids))
    visited = set()
    for group in spec.get("boneGroups", []):
        stack = list(group["bones"])
        joints = []
        while stack:
            n = stack.pop()
            if n in visited:
                continue
            visited.add(n)
            stack.extend(doc["nodes"][n].get("children", []))
            joints.append(dict(node=n, stiffness=group.get("stiffiness",group.get("stiffness",1)),
                               hitRadius=group.get("hitRadius",0), dragForce=group.get("dragForce",.4)))
        springs.append(dict(joints=joints, colliderGroups=group.get("colliderGroups",[])))
    return springs, colliders, groups


def vrm_slots(doc, chains):
    # Match the pinned engine's DFS order. Include unweighted physics bones.
    ext = doc.get("extensions", {})
    human = (ext.get("VRMC_vrm") or ext.get("VRM") or {}).get("humanoid",{}).get("humanBones",[])
    if isinstance(human,dict):
        roles = {v["node"]:k for k,v in human.items()}
    else:
        # VRM 0.x calls the first two thumb bones proximal and intermediate.
        roles = {}
        for v in human:
            role = v["bone"].replace("ThumbProximal","ThumbMetacarpal").replace("ThumbIntermediate","ThumbProximal")
            roles[v["node"]] = role
    nodes = doc["nodes"]
    selected = {j for skin in doc.get("skins",[]) for j in skin["joints"]} | set(roles)
    if not selected:
        selected.update(range(len(nodes)))
    extra = {j["node"] for s in chains[0] for j in s["joints"]} | {c["node"] for c in chains[1]}
    extra = {i for i in extra-selected if nodes[i].get("name") != "SakuraSpringTip"}
    if extra:
        doc.setdefault("skins",[]).append(dict(joints=sorted(extra)))
        selected.update(extra)
    roots = [n for scene in doc.get("scenes",[]) for n in scene.get("nodes",[])]
    stack = list(reversed(roots or range(len(nodes))))
    seen, order = set(), []
    while stack:
        n = stack.pop()
        if n not in seen:
            seen.add(n)
            order.append(n)
            stack.extend(reversed(nodes[n].get("children",[])))
    order.extend(i for i in range(len(nodes)) if i not in seen)
    return {n:i for i,n in enumerate(n for n in order if n in selected)}, roles


def add_pmx_physics(model, doc, chains, slots, roles, vrmio):
    bones = model["bones"]
    if len(bones) != len(slots):
        raise ValueError("VRM joint order could not be verified.")
    bodies, joints = model["rigid_bodies"], model["joints"]
    springs, colliders, groups = chains
    worlds = vrmio.node_world_matrices(doc) if colliders else []
    # Use actual exported distances, independent of model centering.
    ratios = []
    for n,b in slots.items():
        p = bones[b]["parent"]
        if p >= 0:
            length = math.hypot(*doc["nodes"][n].get("translation",[0,0,0]))
            if length > 1e-5:
                ratios.append(math.dist(bones[b]["pos"],bones[p]["pos"])/length)
    scale = sorted(ratios)[len(ratios)//2] if ratios else 12.5
    zero = (0.,0.,0.)
    def body(b, pos, radius, group, mask, dynamic=False, drag=0):
        name = bones[b]["name"]
        bodies.append(dict(name=name,bone=b,group=group,mask=mask,shape=0,size=(max(.01,radius*scale),0,0),
                           pos=pos,rot=zero,mass=.1 if dynamic else 0,move_damp=drag,rot_damp=drag,
                           repulsion=0,friction=.3,mode=2 if dynamic else 0))
        return len(bodies)-1
    axes = (1,1,-1) if "VRMC_vrm" in doc["extensions"] else (-1,1,1)
    for g,group in enumerate(groups):
        for i in group["colliders"]:
            c = colliders[i]
            shape = c["shape"].get("sphere") or c["shape"]["capsule"]
            b = slots[c["node"]]
            offset = shape.get("offset",zero)
            world = worlds[c["node"]]
            rotated = [sum(world[4*k+r]*offset[k] for k in range(3)) for r in range(3)]
            pos = tuple(x+y*s*scale for x,y,s in zip(bones[b]["pos"],rotated,axes))
            body(b,pos,shape["radius"],min(g,14),0x7fff)
    anchors, moving = {}, {}
    for spring in springs:
        mask = 0xffff
        for g in spring.get("colliderGroups",[]):
            mask &= ~(1<<min(g,14))
        for j in spring["joints"]:
            n = j["node"]
            if n not in slots or n in roles or slots[n] in moving:
                continue
            b = slots[n]
            if bones[b]["parent"] < 0:
                continue
            drag = min(.99,max(0,j.get("dragForce",.4)))
            moving[b] = (body(b,bones[b]["pos"],j.get("hitRadius",0),15,mask,True,drag),j)
    for b,(i,j) in moving.items():
        p = bones[b]["parent"]
        if p in moving:
            a = moving[p][0]
        else:
            if p not in anchors:
                anchors[p] = body(p,bones[p]["pos"],0,0,0xffff)
            a = anchors[p]
        k = min(100,max(0,j.get("stiffness",1))**2*.1)
        joints.append(dict(name=bones[b]["name"],type=0,rb_a=a,rb_b=i,pos=bones[b]["pos"],rot=zero,
                           move_min=zero,move_max=zero,rot_min=(-.6,)*3,rot_max=(.6,)*3,
                           spring_move=zero,spring_rot=(k,)*3))
    return dict(source_spring_groups=len(springs), source_colliders=len(colliders), rigid_bodies=len(bodies),
                joints=len(joints),bones=len(bones),materials=len(model["materials"]),morphs=len(model["morphs"]),
                source_images=len(doc.get("images",[])), base_textures=len(model["textures"]))


def _save_extra_images(doc, data, path, model, vrmio):
    import hashlib
    import base64
    folder = Path(path).parent
    exported = {hashlib.sha256((folder/name).read_bytes()).digest():name for name in model["textures"]}
    files = []
    for i,img in enumerate(doc.get("images",[])):
        if "bufferView" in img:
            view = doc["bufferViews"][img["bufferView"]]
            start = view.get("byteOffset",0)
            raw = data[start:start+view["byteLength"]]
        elif img.get("uri","").startswith("data:"):
            raw = base64.b64decode(img["uri"].split(",",1)[1])
        else:
            files.append(None)
            continue
        digest = hashlib.sha256(raw).digest()
        if digest not in exported:
            exported[digest] = Path(vrmio.save_image(raw,str(folder/f"extra_{i:04}.bin"))).name
        files.append(exported[digest])
    return files


def preserve_materials(doc, data, model, folder):
    from io import BytesIO
    from PIL import Image
    alpha = {}
    used = set()
    for m,mat in zip(model["materials"], doc["materials"]):
        if m["tex"] < 0:
            continue
        base = mat["pbrMetallicRoughness"].get("baseColorTexture")
        if not base:
            raise ValueError("Missing or unreadable diffuse texture for " + m["name"])
        used.add(m["tex"])
        image = doc["textures"][base["index"]]["source"]
        if image not in alpha:
            view = doc["bufferViews"][doc["images"][image]["bufferView"]]
            start = view.get("byteOffset",0)
            with Image.open(BytesIO(data[start:start+view["byteLength"]])) as im:
                alpha[image] = ("A" in im.getbands() and im.getchannel("A").getextrema()[0] < 255
                                or "transparency" in im.info)
        if alpha[image] and mat["alphaMode"] == "OPAQUE":
            mat.update(alphaMode="MASK", alphaCutoff=.5)
    # Retain additional toon/sphere maps without interpreting names as output paths.
    extra = {}
    for index,ref in enumerate(model["textures"]):
        if index in used or not ref:
            continue
        rel = Path(ref.replace(chr(92),"/"))
        src = folder / rel
        if not src.is_file():
            src = folder / rel.name
        if src.is_file():
            suffix = src.suffix.lower()
            if suffix not in (".png",".jpg",".jpeg",".bmp",".tga",".dds",".sph",".spa",".webp"):
                continue
            with Image.open(src) as image:
                image.verify()
            extra[index] = (src,f"pmx_map_{index:04}{suffix}")
    return extra


def rig_signature(doc, native):
    """Detect edits, not provenance. Treat even matching metadata as untrusted."""
    import hashlib
    fields = [doc["nodes"],doc["skins"],doc["extensions"].get("VRMC_springBone"),native]
    return hashlib.sha256(json.dumps(fields,sort_keys=True,separators=(",",":")).encode()).hexdigest()


def restore_pmx_rig(model, doc, slots):
    extras = doc.get("extras") or {}
    native = extras.get("sakuraPMX") if isinstance(extras,dict) else None
    if not native or extras.get("sakuraRigHash") != rig_signature(doc,native):
        return False
    bones, bodies, joints = (native[k] for k in ("bones","rigid_bodies","joints"))
    skin = doc["skins"][0]["joints"]
    if not bones or len(bones) != len(slots) or len(skin) != len(bones) or len(set(skin)) != len(bones):
        return False
    remap = {slots[node]:i for i,node in enumerate(skin)}
    # Refuse invalid references, graph cycles and variable-width fields that could
    # corrupt PMX records. No file paths are taken from the embedded settings.
    done = set()
    for i,b in enumerate(bones):
        seen = set()
        n = i
        while n != -1 and n not in done:
            if n in seen or not 0 <= n < len(bones):
                return False
            seen.add(n)
            n = bones[n]["parent"]
        done.update(seen)
        flags = b["flag"]
        if flags & 1 and not -1 <= b["tail"] < len(bones):
            return False
        if flags & 0x800 and len(b["local_axis"]) != 2:
            return False
        for key in ("inherit_rot","inherit_mov"):
            if b.get(key) and not 0 <= b[key][0] < len(bones):
                return False
        if flags & 32:
            ik = b["ik"]
            if not 0 <= ik["iterations"] <= 1024 or not 0 <= ik["target"] < len(bones):
                return False
            if any(not 0 <= link["bone"] < len(bones) for link in ik["links"]):
                return False
    if any(not -1 <= r["bone"] < len(bones) or not 0 <= r["group"] < 16 for r in bodies):
        return False
    if any(not 0 <= j[k] < len(bodies) for j in joints for k in ("rb_a","rb_b")):
        return False
    # The engine recenters and rescales geometry. Undo only that uniform transform.
    positions = [model["bones"][slots[n]]["pos"] for n in skin]
    base = bones[0]["pos"]
    far = max(range(len(bones)),key=lambda i:math.dist(base,bones[i]["pos"]))
    span = math.dist(base,bones[far]["pos"])
    if span < 1e-6:
        return False
    scale = math.dist(positions[0],positions[far])/span
    if not 1e-6 < scale < 1e6:
        return False
    offset = [x-scale*y for x,y in zip(positions[0],base)]
    def unscale(pos):
        return [(x-t)/scale for x,t in zip(pos,offset)]
    if any(math.dist(unscale(x),b["pos"]) > .001 for x,b in zip(positions,bones)):
        return False
    for vertex in model["vertices"]:
        vertex["pos"] = unscale(vertex["pos"])
        vertex["wbones"] = [remap[i] for i in vertex["wbones"]]
    for morph in model["morphs"]:
        if morph["kind"] == 1:
            morph["offsets"] = [(i,[x/scale for x in delta]) for i,delta in morph["offsets"]]
    for frame in model["frames"]:
        frame["items"] = [(kind,remap[i] if kind == 0 else i) for kind,i in frame["items"]]
    model.update(bones=bones,rigid_bodies=bodies,joints=joints)
    return True



def _install_hooks(module, vrmio, script, state):
    if script.name == "pmx2vrm.py":
        write = vrmio.write_glb
        def write_vrm(doc, data, path):
            model = state["pmx"]
            stats = add_vrm_physics(doc,model)
            stats["repaired_parent_indices"] = state["repaired_parents"]
            extra = preserve_materials(doc,data,model,state["folder"])
            for src,name in extra.values():
                shutil.copyfile(src,Path(path).parent/name)
            stats["extra_texture_files"] = {i:name for i,(_,name) in extra.items()}
            stats["alpha_masks"] = sum(m["alphaMode"]=="MASK" for m in doc["materials"])
            # Keep source rig settings for manual recovery of nonportable constraints.
            doc.setdefault("extras",{})["sakuraPMX"] = {k:model[k] for k in
                ("bones","rigid_bodies","joints","frames","materials","comment","comment_en") if k in model}
            doc["extras"]["sakuraRigHash"] = rig_signature(doc,doc["extras"]["sakuraPMX"])
            _write_stats(path,stats)
            return write(doc,data,path)
        vrmio.write_glb = write_vrm
    else:
        read, write = vrmio.read_glb, module.write_pmx
        names = {}
        for name,role in runpy.run_path(str(script.with_name("pmx2vrm.py")))["MMD_TO_VRM"].items():
            names.setdefault(role,name)
        def read_vrm(path):
            doc,data = read(path)
            chains = vrm_chains(doc)
            slots, roles = vrm_slots(doc,chains)
            state.update(doc=doc,data=data,chains=chains,slots=slots,roles=roles)
            return doc,data
        def write_model(model,path):
            doc = state["doc"]
            slots,roles = state["slots"],state["roles"]
            stats = add_pmx_physics(model,doc,state["chains"],slots,roles,vrmio)
            used = {b["name"] for b in model["bones"]}
            for n,role in roles.items():
                name = names.get(role)
                if name and name not in used:
                    model["bones"][slots[n]]["name"] = name
                    used.add(name)
            stats["restored_native_rig"] = restore_pmx_rig(model,doc,slots)
            stats.update(rigid_bodies=len(model["rigid_bodies"]),joints=len(model["joints"]))
            stats["image_files"] = _save_extra_images(doc,state["data"],path,model,vrmio)
            # Keep shader bindings and original spring coefficients alongside PMX.
            native = {k:doc[k] for k in ("extensions","materials","textures") if k in doc}
            Path(path).with_name("vrm-settings.json").write_text(json.dumps(native,ensure_ascii=False),encoding="utf-8")
            _write_stats(path,stats)
            return write(model,path)
        vrmio.read_glb, module.write_pmx = read_vrm,write_model


def _write_stats(path, stats):
    Path(path).with_name("conversion-stats.json").write_text(json.dumps(stats,ensure_ascii=False,indent=2),encoding="utf-8")



def run_guarded_pmx_converter(script, arguments, appearance_only=False):
    script = Path(script)
    parser = script.parent.parent / "formats" / "pmxio.py"
    spec = importlib.util.spec_from_file_location("pmxio", parser)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    state = {}
    read = module.read_pmx

    def read_checked(path):
        model = read(path)
        validate_pmx_textures(Path(path).parent, model["textures"])
        apply_texture_overrides(path, model)
        repair_unused_vertices(model)
        state["pmx"] = model
        state["folder"] = Path(path).parent
        if appearance_only:
            return strip_source_rig(model)
        state["repaired_parents"] = repair_parent_chains(model["bones"])
        repair_pmx_weights(model)
        return model

    if appearance_only:
        write = module.write_pmx
        module.write_pmx = lambda model, path: write(strip_source_rig(model), path)
    module.read_pmx = read_checked
    sys.modules["pmxio"] = module
    if script.name in ("pmx2vrm.py","vrm2pmx.py"):
        vrm_spec = importlib.util.spec_from_file_location("vrmio", parser.with_name("vrmio.py"))
        vrmio = importlib.util.module_from_spec(vrm_spec)
        vrm_spec.loader.exec_module(vrmio)
        accessor = vrmio.read_accessor
        vrmio.read_accessor = lambda gltf, data, index: normalized_vrm_accessor(gltf, index, accessor(gltf, data, index))
        sys.modules["vrmio"] = vrmio
    if appearance_only and script.name == "pmx2vrm.py":
        write_glb = vrmio.write_glb
        def write_appearance(doc, data, path):
            preserve_materials(doc, data, state["pmx"], state["folder"])
            return write_glb(doc, data, path)
        vrmio.write_glb = write_appearance
    elif not appearance_only:
        _install_hooks(module, vrmio, script, state)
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
            "Dynamic chains, stiffness, damping and colliders are approximated in rigged mode. IK, exact joint limits, collision shapes and audio are not portable.",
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
        sys.path.insert(0, str(Path(__file__).resolve().parent))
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
                       "--out", str(staged_model), "--title", name, "--author", "unknown"]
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
        child_error = None
        if child.stdout:
            for line in child.stdout:
                line = line.rstrip()
                if line.startswith("SAKURA_CONVERTER_ERROR "):
                    child_error = line.split(" ",1)[1][:500]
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
            raise RuntimeError(child_error or f"External converter exited with code {code}.")
        if not staged_model.is_file() or staged_model.stat().st_size <= 0:
            raise RuntimeError("Converter exited successfully but did not produce the requested model file.")
        normalized_thumbnail = normalize_vrm(staged_model) if output_ext == ".vrm" else False
        files = [p for p in stage.rglob("*") if p.is_file()]
        total = sum(p.stat().st_size for p in files)
        if total > MAX_OUTPUT_BYTES:
            raise RuntimeError("Converted package exceeds Sakura's 4 GiB output limit.")
        report = mapping_report(source.name, staged_model.name, source.suffix, total, args.appearance_only)
        if not args.appearance_only:
            report["transfer"] = json.loads((stage / "conversion-stats.json").read_text(encoding="utf-8"))
        report["converter_log"] = converter_log
        report["omitted_null_thumbnail"] = normalized_thumbnail
        report_path.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
        # Windows rename fails if a destination appeared while the tool ran. It never replaces.
        if cancelled.is_set():
            emit(0, "Conversion cancelled")
            return 130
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
