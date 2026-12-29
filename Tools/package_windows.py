"""Stage a standalone Unity player with Sakura's allowlisted backend and Python.

Never copies settings, memories, imported models or owner sessions from the source.
Existing user state in a staged install is preserved on updates.
"""
import argparse
from contextlib import contextmanager
import importlib.util
import json
import os
from pathlib import Path, PurePosixPath
import shutil
import subprocess
import sys
import tempfile
import zipfile


def unity_version():
    project_settings = Path(__file__).resolve().parents[1] / 'ProjectSettings' / 'ProjectSettings.asset'
    for line in project_settings.read_text(encoding='utf-8').splitlines():
        if line.startswith('  bundleVersion: '):
            version = line.removeprefix('  bundleVersion: ').strip()
            if version:
                return version
    raise ValueError('Unity ProjectSettings must specify a bundleVersion.')


def safe_target(root, name):
    parts = name.split('/')
    if '\\' in name or ':' in name or any(part in ('', '.', '..') or part.endswith(('.', ' ')) for part in parts):
        raise ValueError('Invalid package destination.')
    root = Path(root).resolve()
    result = root.joinpath(*parts)
    current = result
    while current != root:
        if current.is_symlink() or getattr(current, 'is_junction', lambda: False)():
            raise ValueError('Package destination crosses a link.')
        current = current.parent
    return result


@contextmanager
def atomic_output(target):
    target.parent.mkdir(parents=True, exist_ok=True)
    temporary = tempfile.NamedTemporaryFile(dir=target.parent, prefix='.sakura-update-', delete=False)
    try:
        with temporary:
            yield temporary
        os.replace(temporary.name, target)
    finally:
        Path(temporary.name).unlink(missing_ok=True)


def atomic_copy(source, target):
    with source.open('rb') as incoming, atomic_output(target) as outgoing:
        shutil.copyfileobj(incoming, outgoing)


def atomic_write(target, content):
    with atomic_output(target) as temporary:
        temporary.write(content)


def managed_name(name):
    """Return whether a manifest path belongs to the application payload.

    Keep the accepted roots narrow: a corrupt manifest must not turn arbitrary
    files under the install directory into cleanup targets.
    """
    path = PurePosixPath(name)
    if not name or "\\" in name or ":" in name or path.is_absolute() or ".." in path.parts:
        return False
    parts = path.parts
    if not parts or path.as_posix() != name:
        return False
    if len(parts) >= 2 and parts[0] == 'Sakura':
        blocked = ('settings.json', 'models', 'voices', 'desktop-profile', 'llm-models')
        if parts[1] in blocked:
            return False
        if parts[1] in ('runtime', 'static', 'templates', 'kokoro-assets', 'sdk',
                        'launcher', 'personality'):
            return True
        if parts[1:3] in (('tools', 'pmx-editor'), ('native', 'sakura-camera')):
            return True
        if name in ('Sakura/product.json', 'Sakura/sakura-project.cjs'):
            return True
        return len(parts) == 2 and Path(parts[1]).suffix.lower() in (
            '.py', '.pyd', '.dll', '.txt', '.md', '.ps1', '.command', '.ico')
    if name == 'Tools/backend_bridge.py':
        return True
    # Unity player-owned roots. User data is never stored beneath these.
    if parts[0] in ('D3D12', 'MonoBleedingEdge', 'Tools'):
        return True
    if parts[0] in ('Sakura Companion_Data', 'Sakura VTuber_Data'):
        return True
    return len(parts) == 1 and Path(name).suffix.lower() in ('.exe', '.dll')


def cleanup_stale(output, old_names, new_names):
    blocked = ('Sakura/settings.json', 'Sakura/models/', 'Sakura/voices/',
               'Sakura/desktop-profile/', 'Sakura/llm-models/')
    current_names = {os.path.normcase(name) for name in new_names}
    for name in old_names:
        if os.path.normcase(name) in current_names or name.startswith(blocked) or not managed_name(name):
            continue
        target = safe_target(output, name)
        if target.is_file():
            target.unlink()
        parent = target.parent
        while parent != output and parent.exists():
            try:
                parent.rmdir()
            except OSError:
                break
            parent = parent.parent


def load_builder(source):
    sys.path.insert(0, str(source))
    spec = importlib.util.spec_from_file_location('unity_backend_builder', source/'tools/build-installers.py')
    builder = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(builder)
    return builder


def tkinter_runtime_files(python_home):
    """Native file dialogs need Tk, and some Tcl builds also need zlib at load time."""
    files = []
    for name in ('_tkinter.pyd', 'tcl86t.dll', 'tk86t.dll'):
        file = python_home/'DLLs'/name
        if not file.is_file():
            raise FileNotFoundError('Install Python with Tcl/Tk before packaging native dialogs: ' + name)
        files.append((file, 'Sakura/runtime/' + name))
    # The embeddable runtime ships no zlib1.dll. Some Tcl builds import it
    # directly, so copy it when the packaging Python has one alongside Tk.
    zlib = python_home/'DLLs'/'zlib1.dll'
    if zlib.is_file():
        files.append((zlib, 'Sakura/runtime/zlib1.dll'))
    return files


def portable_tk_records(source):
    runtime = source / 'runtime'
    libraries = ('_tkinter.pyd', 'tcl86t.dll', 'tk86t.dll', 'zlib1.dll')
    if not all((runtime / name).is_file() for name in (*libraries[:3], 'python312.dll',
                'tcl/tcl8.6/init.tcl', 'tcl/tk8.6/tk.tcl', 'Lib/site-packages/tkinter/__init__.py')):
        return {}
    files = [runtime / name for name in libraries if (runtime / name).is_file()]
    for root in ('tcl', 'Lib/site-packages/tkinter'):
        files.extend(path for path in (runtime / root).rglob('*')
                     if path.is_file() and '__pycache__' not in path.parts)
    return {'Sakura/runtime/' + file.relative_to(runtime).as_posix(): file for file in files}


def player_records(player):
    for file in player.rglob('*'):
        if not file.is_file():
            continue
        relative = file.relative_to(player)
        if any('DoNotShip' in part or 'DontShip' in part for part in relative.parts) or relative.name == 'TEST-BUILD.txt':
            continue
        tracking = ('Tools', 'SakuraTracking-venv')
        if relative.parts[:2] == tracking and relative.parts[2:4] != ('Lib', 'site-packages'):
            continue
        if relative.parts[0] == 'Sakura':
            raise ValueError('Choose a clean Unity build, not a previously packaged install.')
        yield file, relative.as_posix()


def records(source, player, builder):
    yield from builder.app_files()
    yield from builder.editor_files(source/'tools/pmx-editor')
    yield from player_records(player)
    packages = source/'venv/Lib/site-packages'
    for file in packages.rglob('*'):
        if not file.is_file():
            continue
        relative = file.relative_to(packages)
        if any(part in ('__pycache__', '.pytest_cache', 'tests', 'test', 'datasets') for part in relative.parts):
            continue
        if relative.parts[0].startswith(('pytest', '_pytest', 'pycdlib', 'onnxruntime-dml', 'edge_tts', 'phonemizer_fork-')):
            continue
        if file.suffix.lower() in ('.pyc', '.pmx', '.vrm', '.gguf', '.safetensors', '.pth'):
            continue
        yield file, 'Sakura/runtime/Lib/site-packages/' + relative.as_posix()
    # The embeddable Python distribution omits Tk. Use the matching portable
    # bundle, or require the same Python minor version as the embedded runtime.
    portable = portable_tk_records(source)
    if portable:
        yield from ((file, name) for name, file in portable.items())
        return
    if sys.version_info[:2] != (3, 12):
        raise ValueError('Run Windows packaging with Python 3.12 and Tcl/Tk installed.')
    python_home = Path(sys.base_prefix)
    yield from tkinter_runtime_files(python_home)
    for folder, destination in ((python_home/'Lib/tkinter', 'Sakura/runtime/Lib/site-packages/tkinter'), (python_home/'tcl', 'Sakura/runtime/tcl')):
        for file in folder.rglob('*'):
            if file.is_file() and '__pycache__' not in file.parts:
                yield file, destination + '/' + file.relative_to(folder).as_posix()


def backend_from_package(source, payload):
    marker = safe_target(payload, '.sakura-unity-package.json')
    manifest = json.loads(marker.read_text(encoding='utf-8'))
    if not isinstance(manifest, dict):
        raise ValueError('The previous package has an invalid manifest.')
    names = manifest.get('files')
    if manifest.get('format') != 1 or not isinstance(names, list) or any(
            not isinstance(name, str) or not managed_name(name) for name in names):
        raise ValueError('Choose a previous Sakura Unity package with a valid application manifest.')
    required = {'Sakura/app.py', 'Sakura/runtime/python.exe'}
    if not required.issubset(names):
        raise ValueError('The previous package lacks a complete backend runtime.')

    portable = portable_tk_records(source)
    studio_assets = ('static/css/studio-polish.css',
                     'static/fonts/bricolage-grotesque.woff2', 'static/fonts/bricolage-grotesque-OFL.txt',
                     'static/fonts/dm-sans.woff2', 'static/fonts/dm-sans-OFL.txt')
    # Agent workspace UI is served by the backend and must not stay frozen on an older install.
    agent_assets = ('static/assets/agent.html', 'static/js/agent-workspace.js')
    synced_assets = (*studio_assets, *agent_assets)
    for name in names:
        if name in portable:
            continue
        if not name.startswith('Sakura/') or name in ('Sakura/product.json', 'Sakura/runtime/python312._pth'):
            continue
        prior = safe_target(payload, name)
        relative = PurePosixPath(name).relative_to('Sakura')
        current = source.joinpath(*relative.parts)
        updated_code = len(relative.parts) == 1 and (
            relative.suffix == '.py' or relative.name in ('sakura-project.cjs', 'sakura-project-LICENSE.txt')
        ) and current.is_file()
        # Keep the Studio stylesheet, local fonts and Agent workspace UI in sync on upgrades.
        updated_style = relative.as_posix() in synced_assets
        yield current if updated_code or (updated_style and current.is_file()) else prior, name
    yield from ((file, name) for name, file in portable.items())
    for module in ('agent_box.py','agent_native.py','agent_project.py','agent_pixels.py','sakura-project.cjs','sakura-project-LICENSE.txt','agent_goal.py', 'agent_editor.py', 'agent_desktop_workflow.py', 'agent_computer_use.py', 'computer_overlay.py', 'booking_workflow.py', 'token_budget_check.py', 'mobile_desktop.py',
                   'agent_grounding.py', 'MiniSkydive-LICENSE.txt',
                   'live_reader.py', 'overlay_window.py', 'screen_reader.py', 'screen_translation.py',
                   'comic_japanese.py', 'kokoro_cuda_worker.py', 'desktop_transcript.py',
                   'strata_bridge.py',
                   *synced_assets):
        name = f'Sakura/{module}'
        if name not in names and (source / module).is_file():
            yield source / module, name


def excluded_pillow_math(name):
    """Keep unused Pillow arithmetic out of both Windows runtimes (CVE-2026-137940)."""
    path = PurePosixPath(name.lower())
    parent = path.parent.parent if path.parent.name == '__pycache__' else path.parent
    return parent.as_posix() in (
        'sakura/runtime/lib/site-packages/pil',
        'tools/sakuratracking-venv/lib/site-packages/pil',
    ) and path.name.split('.')[0] in {'imagemath', '_imagingmath'}


def stage(source, player, output, edition, dry_run=False, *, backend_payload=None):
    source, player, output = map(lambda value: Path(value).resolve(), (source, player, output))
    executable = 'Sakura VTuber.exe' if edition == 'vtuber' else 'Sakura Companion.exe'
    if not (player/executable).is_file() or not (player/'Tools/backend_bridge.py').is_file():
        raise ValueError('Build this Unity edition before packaging it.')
    if (player/'Tools/unity_tracking_worker.py').is_file():
        tracking = player/'Tools/SakuraTracking-venv/Lib/site-packages/mediapipe'
        if not (tracking/'__init__.py').is_file():
            raise FileNotFoundError('Build the Windows player with MediaPipe tracking packages before packaging.')
    if source == output or source in output.parents or player == output or player in output.parents:
        raise ValueError('Package output must be outside the source and clean player folders.')
    marker = safe_target(output, '.sakura-unity-package.json')
    settings = safe_target(output, 'Sakura/settings.json')
    runtime_config = safe_target(output, 'Sakura/runtime/python312._pth')
    product = safe_target(output, 'Sakura/product.json')
    identity = {'edition': edition, 'format': 1}
    old_names = []
    if output.exists():
        try:
            existing = json.loads(marker.read_text(encoding='utf-8'))
        except (OSError, ValueError, TypeError):
            existing = None
        if not isinstance(existing, dict) or any(existing.get(key) != value for key, value in identity.items()):
            raise ValueError('Choose a new output folder or the same edition staging folder.')
        old_names = existing.get('files', [])
        if not isinstance(old_names, list) or any(not isinstance(name, str) or not managed_name(name) for name in old_names):
            raise ValueError('Existing package manifest is invalid; refusing to modify this folder.')
        for name in old_names:
            safe_target(output, name)
    if backend_payload:
        backend_payload = Path(backend_payload).resolve()
        if backend_payload == output or backend_payload in output.parents:
            raise ValueError('Package output must be outside the previous package.')
        files = [*backend_from_package(source, backend_payload), *player_records(player)]
        defaults = {'computer_control_enabled': False, 'screen_enabled': False, 'screen_reactions_enabled': False}
    else:
        builder = load_builder(source)
        files = list(records(source, player, builder))
        defaults = builder.DEFAULTS
    blocked = ('Sakura/settings.json', 'Sakura/models/', 'Sakura/voices/', 'Sakura/desktop-profile/', 'Sakura/llm-models/')
    files = [(file, name) for file, name in files if not excluded_pillow_math(name)]
    for file, name in files:
        safe_target(output, name)
        if name.startswith(blocked) or file.is_symlink() or getattr(file, 'is_junction', lambda: False)():
            raise ValueError('Personal data or linked input cannot be packaged.')
        if not file.is_file():
            raise FileNotFoundError(file)
    runtime_path = source/'tools/packaging-cache/python-3.12.10-embed-amd64.zip'
    runtime_files = []
    if not backend_payload:
        with zipfile.ZipFile(runtime_path) as runtime:
            runtime_files = [(name, 'Sakura/runtime/' + name) for name in runtime.namelist()
                            if name != 'python312._pth' and not name.endswith('/')]
    for _, target in runtime_files:
        safe_target(output, target)
    destinations = ([name for _, name in files] + [target for _, target in runtime_files]
                    + ['Sakura/runtime/python312._pth', 'Sakura/product.json'])
    if len(destinations) != len({name.casefold() for name in destinations}):
        raise ValueError('Duplicate package destinations.')
    new_names = set(destinations)
    if dry_run:
        runtime_bytes = 0
        if runtime_files:
            with zipfile.ZipFile(runtime_path) as runtime:
                runtime_names = {name for name, _ in runtime_files}
                runtime_bytes = sum(item.file_size for item in runtime.infolist() if item.filename in runtime_names)
        return {'files': len(new_names), 'bytes': sum(file.stat().st_size for file, _ in files) + runtime_bytes,
                'output': str(output)}
    output.mkdir(parents=True, exist_ok=True)
    for file, name in files:
        target = safe_target(output, name)
        atomic_copy(file, target)
    if runtime_files:
        with zipfile.ZipFile(runtime_path) as runtime:
            for name, destination in runtime_files:
                target = safe_target(output, destination)
                with runtime.open(name) as incoming, atomic_output(target) as outgoing:
                    shutil.copyfileobj(incoming, outgoing)
    try:
        with settings.open('x', encoding='utf-8') as stream:
            json.dump(dict(defaults, vtuber_tracking_only=edition == 'vtuber'), stream, indent=2)
    except FileExistsError:
        pass
    atomic_write(runtime_config, b'python312.zip\n.\nLib/site-packages\nLib/site-packages/win32\nLib/site-packages/win32/lib\n..\nimport site\n')
    atomic_write(product, json.dumps({'edition': edition, 'display_name': executable[:-4], 'version': unity_version()}).encode('utf-8'))
    cleanup_stale(output, old_names, new_names)
    atomic_write(marker, json.dumps({**identity, 'files': sorted(new_names)}, separators=(',', ':')).encode('utf-8'))
    return {'files': len(new_names), 'output': str(output), 'edition': edition}


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--source', required=True)
    parser.add_argument('--player', required=True)
    parser.add_argument('--output', required=True)
    parser.add_argument('--edition', choices=('companion', 'vtuber'), required=True)
    parser.add_argument('--dry-run', action='store_true')
    parser.add_argument('--backend-payload', help='Reuse the managed backend files from a previous clean package.')
    args = parser.parse_args()
    result = stage(args.source, args.player, args.output, args.edition, args.dry_run,
                   backend_payload=args.backend_payload)
    if os.name == 'nt' and not args.dry_run:
        python = Path(args.output).resolve() / 'Sakura/runtime/python.exe'
        subprocess.run([str(python), '-I', '-c', 'import tkinter; tkinter.Tcl()'],
                       check=True, timeout=30)
    print(json.dumps(result))
