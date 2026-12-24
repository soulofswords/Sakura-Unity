"""Check project assets, backend modules and optionally staged desktop editions."""
import argparse
import collections
import json
import re
import subprocess
from pathlib import Path


def scan(root, backend, staging=None):
    counts = collections.Counter()
    issues = []
    guids = collections.defaultdict(list)
    names = subprocess.check_output(
        ["git","ls-files","-z","--cached","--others","--exclude-standard"],cwd=root
    ).decode().split(chr(0))

    def check(p, unity=False):
        try:
            if p.is_symlink():
                issues.append(["Skipped link",str(p)])
            elif p.suffix == ".py":
                compile(p.read_bytes(),str(p),"exec")
                counts["Python modules"] += 1
            elif p.suffix in (".json",".asmdef",".asmref"):
                json.loads(p.read_text(encoding="utf-8-sig"))
                counts["JSON files"] += 1
            elif unity and p.suffix == ".meta":
                match = re.search(r"^guid: ([a-f0-9]{32})",p.read_text(encoding="utf-8-sig"),re.M)
                if match:
                    guids[match[1]].append(str(p))
                if not p.with_suffix("").exists():
                    issues.append(["Orphan Unity metadata",str(p)])
                counts["Unity metadata"] += 1
            elif p.suffix in (".cs",".uss",".uxml",".shader"):
                text = p.read_text(encoding="utf-8-sig")
                counts["Source and UI files"] += 1
                if re.search(r"^(<<<<<<< |>>>>>>> )",text,re.M):
                    issues.append(["Unresolved merge",str(p)])
                if p.is_relative_to(root/"Assets") and not Path(str(p)+".meta").exists():
                    issues.append(["Missing Unity metadata",str(p)])
        except (OSError,ValueError,SyntaxError) as error:
            issues.append(["Read or parse failure",str(p),str(error)])

    for name in filter(None,names):
        check(root/name, name.startswith(("Assets/","Packages/")))
    for paths in guids.values():
        if len(paths)>1:
            issues.append(["Duplicate Unity GUID", *paths])
    if not (backend/"app.py").is_file():
        issues.append(["Missing backend",str(backend)])
    for file in backend.glob("*.py"):
        check(file)
    if staging:
        for edition in ("Sakura Companion","Sakura VTuber"):
            for folder,source in (("Tools",root/"Tools"),("Sakura",backend)):
                package = staging/edition/folder
                required = "app.py" if folder=="Sakura" else "vrm_pmx_convert.py"
                if not (package/required).is_file():
                    issues.append(["Missing installed module",str(package/required)])
                for installed in package.glob("*.py"):
                    check(installed)
                    original = source/installed.name
                    if original.is_file() and installed.read_bytes().splitlines()!=original.read_bytes().splitlines():
                        issues.append(["Different installed code",str(installed)])
    return {"inventory":len(list(filter(None,names))),"checked":counts,"issues":issues}


if __name__ == "__main__":
    root = Path(__file__).resolve().parents[1]
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--backend",type=Path,default=root.parent/"Sakura")
    parser.add_argument("--staging",type=Path)
    args = parser.parse_args()
    result = scan(root,args.backend,args.staging)
    print(json.dumps(result,ensure_ascii=False,indent=2))
    raise SystemExit(bool(result["issues"]))
