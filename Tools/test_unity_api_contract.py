import os
from pathlib import Path
import re
import unittest


ROOT = Path(__file__).resolve().parents[1]
TOOLS = ROOT / "Tools"
CSHARP = ROOT / "Assets" / "Sakura" / "Runtime"

# Routes registered by the Unity bridge itself.
BRIDGE_MODULES = [TOOLS / "backend_bridge.py", TOOLS / "unity_tracking_api.py"]

# The bridge serves the existing Sakura router. Scan the source modules that
# register HTTP routes; these are top-level modules, never venvs or vendored
# runtime directories.
SOURCE_MODULES = [
    "app.py",
    "agent_api.py",
    "agent_growth.py",
    "companion_features.py",
    "companion_studio_api.py",
    "companion_speakers.py",
    "cubism_editor.py",
    "gui_server.py",
    "local_model_library.py",
    "model_library.py",
    "model_library_confirm.py",
    "plugin_api.py",
    "scenery_assets.py",
    "twitch_auth.py",
]

# A literal that is deliberately composed with another literal at runtime.
# Each base must still have at least one registered route beneath it.
COMPOSED_BASES = {
    "/api/unity/tracking",
}

# Routes assembled from the output-channel IDs in SakuraOutput.cs.
GENERATED_ROUTES = {
    "/api/spout/configure",
    "/api/spout/frame",
    "/api/ndi/configure",
    "/api/ndi/frame",
    "/api/virtual-camera/configure",
    "/api/virtual-camera/frame",
    "/api/unity/tracking/stop",
    "/api/tracking/nvidia-ar/stop",
    "/api/tracking/nvidia-expressionapp/stop",
}

DECORATOR = re.compile(
    r"""@([\w.]+)\.(get|post|put|patch|delete|websocket)\(\s*([\"'])(.*?)\3""",
    re.IGNORECASE,
)
ROUTER = re.compile(r"(\w+)\s*=\s*APIRouter\(([^)]*)\)")
PREFIX = re.compile(r"""prefix\s*=\s*([\"'])(.*?)\1""")
LITERAL = re.compile(r'"(/api/[^"\r\n]*)"')
PARAM = re.compile(r"\{[^}]+\}")


def source_folder():
    candidates = [
        os.environ.get("SAKURA_EDITOR_SOURCE"),
        r"C:\AI\Sakura Unity Runtime\Sakura",
        str(ROOT.parent / "Sakura"),
    ]
    for candidate in candidates:
        if candidate and (Path(candidate) / "app.py").is_file():
            return Path(candidate)
    raise AssertionError(
        "Sakura backend source not found. Set SAKURA_EDITOR_SOURCE to the folder "
        "containing app.py before running the Unity API contract test."
    )


def registered_routes(source):
    routes = {}
    files = [path for path in BRIDGE_MODULES if path.is_file()]
    files += [source / name for name in SOURCE_MODULES if (source / name).is_file()]
    for path in files:
        text = path.read_text(encoding="utf-8")
        prefixes = {}
        for match in ROUTER.finditer(text):
            prefix = PREFIX.search(match.group(2))
            prefixes[match.group(1)] = prefix.group(2) if prefix else ""
        for match in DECORATOR.finditer(text):
            name, method, _, route = match.groups()
            prefix = prefixes.get(name.split(".")[0], "")
            if prefix:
                full = prefix.rstrip("/") + "/" + route.lstrip("/")
            else:
                full = route
            if not full:
                continue
            full = PARAM.sub("*", full).rstrip("/") or "/"
            line = text.count("\n", 0, match.start()) + 1
            routes.setdefault(full, set()).add((method.upper(), path.name, line))
    if len(routes) < 250:
        raise AssertionError(f"Only found {len(routes)} Python routes; the route scan is incomplete.")
    return routes


def csharp_literals():
    found = {}
    for path in sorted(CSHARP.glob("*.cs")):
        text = path.read_text(encoding="utf-8")
        for match in LITERAL.finditer(text):
            route = match.group(1).split("?", 1)[0]
            line = text.count("\n", 0, match.start()) + 1
            found.setdefault(route, []).append(f"{path.name}:{line}")
    return found


def route_pattern(route):
    return re.compile("^" + re.escape(route).replace(re.escape("*"), "[^/]+") + "$")


def main():
    source = source_folder()
    routes = registered_routes(source)
    patterns = [(route, route_pattern(route)) for route in routes]

    def matches(path):
        return any(pattern.match(path) for _, pattern in patterns)

    literals = csharp_literals()
    problems = []
    for route, locations in sorted(literals.items()):
        if route == "/api/":
            continue
        if matches(route):
            continue
        if route in COMPOSED_BASES and any(prefix.startswith(route + "/") for prefix in routes):
            continue
        if route.endswith("/") and any(prefix.startswith(route) for prefix in routes):
            continue
        problems.append(f"{route} at {', '.join(locations[:3])}")

    if problems:
        raise AssertionError(
            "C# calls API routes that the Python bridge does not register:\n  "
            + "\n  ".join(problems)
        )

    missing_generated = sorted(route for route in GENERATED_ROUTES if not matches(route))
    if missing_generated:
        raise AssertionError(
            "Routes composed at runtime are missing from the Python bridge:\n  "
            + "\n  ".join(missing_generated)
        )


class UnityApiContractTests(unittest.TestCase):
    def test_every_csharp_api_literal_is_registered(self):
        main()


if __name__ == "__main__":
    unittest.main()
