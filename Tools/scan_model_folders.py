"""Recursive Sakura library preflight. No model code or animation is run."""
import argparse
import json
import os
import stat
import struct
import sys
from pathlib import Path


def files(root):
    pending = [root]
    while pending:
        folder = pending.pop()
        try:
            with os.scandir(folder) as entries:
                for entry in entries:
                    if entry.name.startswith("._") or entry.name == "__MACOSX":
                        continue
                    try:
                        info = entry.stat(follow_symlinks=False)
                        if stat.S_ISLNK(info.st_mode) or getattr(info, "st_file_attributes", 0) & 1024:
                            continue
                        if stat.S_ISDIR(info.st_mode):
                            pending.append(Path(entry.path))
                        elif stat.S_ISREG(info.st_mode) and entry.name.lower().endswith((".pmx",".vrm",".model3.json")):
                            yield Path(entry.path), None
                    except OSError as error:
                        yield Path(entry.path), str(error)
        except OSError as error:
            yield folder, str(error)


def dependency(folder, name):
    if not isinstance(name, str) or not name.strip():
        return "Empty asset reference"
    relative = Path(name.replace(chr(92),"/"))
    if relative.anchor or ":" in name or ".." in relative.parts:
        return "Outside package or unsupported path: " + name
    p = folder
    for part in relative.parts:
        p = p / part
        try:
            info = p.lstat()
        except (FileNotFoundError, NotADirectoryError):
            return "Missing asset: " + name
        if stat.S_ISLNK(info.st_mode) or getattr(info, "st_file_attributes", 0) & 1024:
            return "Linked asset skipped: " + name
    if not relative.parts or not stat.S_ISREG(info.st_mode) or not info.st_size:
        return "Empty or invalid asset: " + name


def pmx(data, rig):
    r = rig._Reader(data)
    if r.take(4) != b"PMX " or not 2 <= struct.unpack("<f",r.take(4))[0] <= 2.2 or r.u8()!=8:
        raise ValueError("Invalid PMX header")
    enc,uv,vi,ti,mi,bi,moi,ri = r.take(8)
    if enc > 1 or uv > 4 or any(s not in (1,2,4) for s in (vi,ti,mi,bi,moi,ri)):
        raise ValueError("Invalid PMX encoding or index sizes")
    for _ in range(4):
        r.text(enc)
    layouts = (bi,bi*2+4,bi*4+16,bi*2+40,bi*4+16)
    base = 32+16*uv
    count = r.count("vertex")
    pos = r.pos
    for _ in range(count):
        pos += base
        pos += 5+layouts[data[pos]]
    r.pos = pos
    faces = r.count("indices",12_000_000)
    r.take(faces*vi)
    textures = [r.text(enc) for _ in range(r.count("texture",100000))]
    refs = []
    covered = 0
    for index in range(r.count("material",100000)):
        r.text(enc); r.text(enc); r.take(65)
        diffuse, sphere = r.index(ti), r.index(ti)
        mode = r.u8()
        if r.u8():
            r.u8()
            toon = -1
        else:
            toon = r.index(ti)
        for slot,ref in (("diffuse",diffuse),("sphere",sphere if mode else -1),("toon",toon)):
            if not -1 <= ref < len(textures):
                raise ValueError("Material texture index out of range")
            refs.append((index,slot,textures[ref] if ref>=0 else ""))
        r.text(enc)
        covered += r.i32()
    if not count or not faces:
        return [],[],[]
    if faces%3 or covered != faces:
        raise ValueError("Invalid face or material ranges")
    names, parents = [], []
    for _ in range(r.count("bone",100000)):
        names.extend([r.text(enc),r.text(enc)])
        r.take(12)
        parents.append(r.index(bi))
        r.take(4)
        flags = int.from_bytes(r.take(2),"little")
        r.take(bi if flags&1 else 12)
        if flags&768: r.take(bi+4)
        if flags&1024: r.take(12)
        if flags&2048: r.take(24)
        if flags&8192: r.take(4)
        if flags&32:
            r.take(bi+8)
            for _ in range(r.count("IK link",100000)):
                r.take(bi)
                if r.u8(): r.take(24)
    from vrm_pmx_convert import repair_parent_chains
    repaired = repair_parent_chains([dict(parent=p) for p in parents])
    return names, refs, repaired


def recover_name(folder, name):
    """Accept only a reversible filename encoding error or one unique local file."""
    from PIL import Image
    if not name or ":" in name or ".." in name.replace(chr(92),"/").split("/"):
        return None
    rel = Path(name.replace(chr(92),"/"))
    if rel.anchor or not rel.suffix or rel.suffix.lower() not in {".png",".jpg",".jpeg",".bmp",".tga",".sph",".spa",".dds"}:
        return None
    try:
        from pmx_texture_repair import texture_spellings
    except ImportError:
        # A standalone tools checkout can still check the common ZIP code pages.
        choices = {rel.as_posix()}
        for source in ("gb18030","big5","cp932","utf-8"):
            for target in ("cp850","cp437","cp1252","cp932"):
                try:
                    encoded = rel.as_posix().encode(source).decode(target)
                    if encoded.encode(target).decode(source)==rel.as_posix():
                        choices.add(encoded)
                except UnicodeError:
                    pass
    else:
        choices = set(texture_spellings(rel.as_posix()))
    matches = set()
    for candidate in choices:
        if not dependency(folder,candidate):
            matches.add(candidate)
    if not matches:
        for sub in ("","tex","textures","texture","sph","spa","toon"):
            for candidate in choices:
                alt = (Path(sub)/Path(candidate).name).as_posix()
                if not dependency(folder,alt):
                    matches.add(alt)
    if not any(c in matches for c in choices):
        # Search unusual folder names too, but never descend into another model.
        names = {Path(c).name.casefold() for c in choices}
        pending = [folder]
        budget = 10000
        while pending:
            here = pending.pop()
            with os.scandir(here) as entries:
                items = []
                for item in entries:
                    budget -= 1
                    if budget < 0:
                        return None
                    items.append(item)
            if here != folder and any(i.name.lower().endswith((".pmx",".vrm",".model3.json")) for i in items):
                continue
            for item in items:
                if item.is_symlink() or getattr(item.stat(follow_symlinks=False),"st_file_attributes",0) & 1024:
                    continue
                if item.is_dir(follow_symlinks=False):
                    pending.append(Path(item.path))
                elif item.name.casefold() in names and item.is_file(follow_symlinks=False):
                    actual = Path(item.path).relative_to(folder).as_posix()
                    if not any(os.path.normcase(x)==os.path.normcase(actual) for x in matches):
                        matches.add(actual)
    if len(matches)!=1:
        return None
    match = matches.pop()
    try:
        with Image.open(folder/match) as image:
            if image.width*image.height > 16777216:
                return None
            image.load()
    except (OSError,ValueError,Image.DecompressionBombError):
        return None
    return match


def inspect_pmx(path, rig, repair=False):
    from vrm_pmx_convert import texture_overrides, texture_key
    names, refs, repaired = pmx(path.read_bytes(),rig)
    if not names and not refs:
        return "review",["Helper file without a renderable mesh"]
    parts,aliases = texture_overrides(path)
    notes, errors, replacements = [], [], {}
    if repaired:
        notes.append("Parent links repaired on conversion: "+", ".join(map(str,repaired)))
    try:
        rig.validate_humanoid_names(names)
    except ValueError:
        notes.append("Possible prop, stage or nonstandard skeleton")
    targets = set()
    for index,slot,name in refs:
        chosen = parts.get(str(index),{}).get(slot,aliases.get(texture_key(name),name))
        if chosen:
            targets.add((slot,chosen))
    config = path.parent/"textures.json"
    can_repair = repair and not config.exists() and not config.is_symlink()
    for slot,name in sorted(targets):
        issue = dependency(path.parent,name)
        if not issue:
            continue
        if can_repair and issue.startswith("Missing asset:"):
            match = recover_name(path.parent,name)
            if match:
                replacements[name] = match
                continue
        (errors if slot=="diffuse" else notes).append(slot+" / "+issue)
    if replacements:
        payload = json.dumps({"textures":replacements},ensure_ascii=False,indent=2)
        if len(payload.encode())>2*1024*1024:
            raise ValueError("Proposed mapping too large")
        with config.open("x",encoding="utf-8") as f:
            f.write(payload)
        status,issues = inspect_pmx(path,rig)
        return ("repaired" if status=="ok" else status),issues+["Mapped "+str(len(replacements))+" assets"]
    return ("fix" if errors else "review" if notes else "ok"),errors+notes



def inspect(path, rig, repair=False):
    if path.stat().st_size > 512*1024*1024:
        return "review", ["File over 512 MiB, skipped"]
    notes, assets = [], []
    if path.suffix.lower()==".pmx":
        return inspect_pmx(path,rig,repair)
    elif path.suffix.lower()==".vrm":
        rig.validate_vrm_glb(path.read_bytes())
    else:
        refs = json.loads(path.read_text(encoding="utf-8-sig"))["FileReferences"]
        if not refs.get("Textures"):
            raise ValueError("Live2D texture list missing")
        assets = [refs["Moc"],*refs["Textures"]]
        for field in ("Physics","Pose","DisplayInfo","UserData"):
            if refs.get(field): assets.append(refs[field])
        for expression in refs.get("Expressions",[]):
            name = expression["File"]
            if (repair and ":" not in name and Path(name).name == name and "/" not in name and chr(92) not in name
                    and name.lower().endswith(".exp3.json") and not (path.parent/name).exists()
                    and not dependency(path.parent,"expressions/"+name)):
                source = path.parent/"expressions"/name
                if source.stat().st_size <= 2*1024*1024:
                    payload = source.read_bytes()
                    if isinstance(json.loads(payload.decode("utf-8-sig")).get("Parameters"),list):
                        with (path.parent/name).open("xb") as dest:
                            dest.write(payload)
                        notes.append("Restored expression "+name)
            assets.append(name)
        for motions in refs.get("Motions",{}).values():
            assets.extend(m["File"] for m in motions)
    errors = [issue for name in dict.fromkeys(assets) if (issue:=dependency(path.parent,name))]
    return ("fix" if errors else "repaired" if notes else "ok"), errors+notes


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folders",nargs="+",type=Path)
    parser.add_argument("--backend",type=Path,default=Path(__file__).resolve().parents[2]/"Sakura")
    parser.add_argument("--repair",action="store_true",help="Create missing texture maps and restore missing Live2D expression files from the expressions folder")
    parser.add_argument("--report", type=Path, help="Write a new UTF-8 CSV file instead of JSON lines")
    args = parser.parse_args()
    sys.path.insert(0,str(args.backend.resolve(strict=True)))
    sys.path.insert(0,str(Path(__file__).resolve().parent))
    import model_rig_validation as rig
    import csv
    from contextlib import nullcontext
    with (args.report.open("x",encoding="utf-8-sig",newline="") if args.report else nullcontext()) as output:
        if output:
            writer = csv.writer(output)
            writer.writerow(["Status","Model path","Findings"])
        for folder in args.folders:
            for path,error in files(folder.resolve()):
                try:
                    status,issues = ("unreadable",[error]) if error else inspect(path,rig,args.repair)
                except Exception as exc:
                    status,issues = "fix",[str(exc) or type(exc).__name__]
                if output:
                    writer.writerow([status,str(path)," | ".join(issues)])
                else:
                    print(json.dumps(dict(path=str(path),status=status,issues=issues),ensure_ascii=False),flush=True)


if __name__ == "__main__":
    main()
