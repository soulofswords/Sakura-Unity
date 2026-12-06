"""Package a clean Sakura Unity Linux x64 player as an executable archive."""

import argparse
from pathlib import Path
import tarfile
import tempfile


def package(player, output):
    player, output = Path(player).resolve(), Path(output).resolve()
    if player in output.parents:
        raise ValueError('Choose an archive path outside the player folder.')
    executable = player / (player.name + '.x86_64')
    data = player / (player.name + '_Data')
    for name in ('libmmd_runtime_ffi.so', 'libLive2DCubismCore.so'):
        if not any(file.is_file() for file in (data / 'Plugins').rglob(name)):
            raise FileNotFoundError(f'The Unity player is missing {name}.')
    for path in (executable, player / 'UnityPlayer.so', player / 'Tools/backend_bridge.py'):
        if not path.is_file():
            raise FileNotFoundError(path)

    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=output.parent) as staging:
        temporary = Path(staging) / output.name
        with tarfile.open(temporary, 'w:gz', compresslevel=5) as archive:
            for path in sorted(player.rglob('*')):
                relative = path.relative_to(player)
                if any('DoNotShip' in part or 'DontShip' in part for part in relative.parts):
                    continue
                if path.is_symlink() or getattr(path, 'is_junction', lambda: False)():
                    raise ValueError(f'Unexpected linked player file: {relative}')
                if not path.is_file():
                    continue
                entry = archive.gettarinfo(str(path), (Path(player.name) / relative).as_posix())
                entry.mode = 0o755 if path == executable else 0o644
                with path.open('rb') as stream:
                    archive.addfile(entry, stream)
        temporary.replace(output)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('player', type=Path)
    parser.add_argument('output', type=Path)
    args = parser.parse_args()
    package(args.player, args.output)
