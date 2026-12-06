"""Create a host-independent ZIP for the hosted macOS packaging job."""

import argparse
import os
from pathlib import Path
import plistlib
import shutil
import stat
import tempfile
import zipfile


MACH_O_MAGICS = {
    b'\xca\xfe\xba\xbe', b'\xca\xfe\xba\xbf', b'\xbe\xba\xfe\xca', b'\xbf\xba\xfe\xca',
    b'\xcf\xfa\xed\xfe', b'\xfe\xed\xfa\xcf',
}


def is_executable(path):
    if path.suffix in ('.sh', '.command'):
        return True
    with path.open('rb') as stream:
        return stream.read(4) in MACH_O_MAGICS


def package(players, output):
    players, output = Path(players).resolve(), Path(output).resolve()
    bundles = [players / f'Sakura {edition}.app' for edition in ('Companion', 'VTuber')]
    for bundle, edition in zip(bundles, ('companion', 'vtuber')):
        with (bundle / 'Contents/Info.plist').open('rb') as stream:
            info = plistlib.load(stream)
        name = info['CFBundleExecutable']
        if (info['CFBundleIdentifier'] != f'app.sakura.{edition}' or Path(name).name != name
                or not is_executable(bundle / 'Contents/MacOS' / name)):
            raise ValueError(f'Unexpected macOS player: {bundle}')
    if any(bundle in output.parents for bundle in bundles):
        raise ValueError('Keep the ZIP outside the application bundles.')

    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=output.parent) as staging:
        temporary = Path(staging) / output.name
        with zipfile.ZipFile(temporary, 'w', zipfile.ZIP_DEFLATED, compresslevel=4) as archive:
            for bundle in bundles:
                for path in sorted(bundle.rglob('*')):
                    name = path.relative_to(players).as_posix()
                    if path.is_symlink():
                        link = os.readlink(path)
                        if Path(link).is_absolute() or not path.resolve().is_relative_to(bundle):
                            raise ValueError(f'Unexpected external link: {name}')
                        item = zipfile.ZipInfo(name)
                        item.create_system = 3
                        item.external_attr = (stat.S_IFLNK | 0o777) << 16
                        archive.writestr(item, link)
                    elif path.is_file():
                        permissions = 0o755 if is_executable(path) else 0o644
                        item = zipfile.ZipInfo.from_file(path, name)
                        item.create_system = 3
                        item.external_attr = (stat.S_IFREG | permissions) << 16
                        item.compress_type = zipfile.ZIP_DEFLATED
                        with path.open('rb') as source, archive.open(item, 'w', force_zip64=True) as target:
                            shutil.copyfileobj(source, target)
        temporary.replace(output)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('players', type=Path)
    parser.add_argument('output', type=Path)
    args = parser.parse_args()
    package(args.players, args.output)
