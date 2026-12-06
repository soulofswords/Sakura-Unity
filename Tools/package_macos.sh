#!/usr/bin/env bash
set -euo pipefail

[[ "$(uname -s)" == Darwin ]] || { echo "DMG creation requires macOS." >&2; exit 1; }
[[ $# == 2 ]] || { echo "Usage: package_macos.sh <Unity .app> <output.dmg>" >&2; exit 2; }
bundle="$1"
output="$2"
[[ -d "$bundle" && "$bundle" == *.app && "$output" == *.dmg ]] || { echo "Specify a Unity .app and a .dmg output." >&2; exit 2; }

scratch="$(mktemp -d)"
trap 'rm -rf -- "$scratch"' EXIT
name="$(basename "$bundle")"
stage="$scratch/volume"
mkdir "$stage"
ditto "$bundle" "$stage/$name"
app="$stage/$name"
executable="$(/usr/libexec/PlistBuddy -c 'Print CFBundleExecutable' "$app/Contents/Info.plist")"
[[ "$executable" != */* && -x "$app/Contents/MacOS/$executable" ]]
xcrun lipo "$app/Contents/MacOS/$executable" -verify_arch arm64
test -f "$app/Contents/Resources/Tools/backend_bridge.py"
pmx="$(find "$app/Contents" -name libmmd_runtime_ffi.dylib -print -quit)"
test -n "$pmx"
xcrun lipo "$pmx" -verify_arch arm64
# These test images use ad-hoc signatures. Public distribution requires notarization.
codesign --force --deep --sign - "$app"
codesign --verify --deep --strict "$app"
ln -s /Applications "$stage/Applications"
hdiutil create -quiet -format UDZO -volname "${name%.app}" -srcfolder "$stage" "$scratch/Sakura.dmg"
hdiutil verify "$scratch/Sakura.dmg"
mkdir -p "$(dirname "$output")"
mv "$scratch/Sakura.dmg" "$output"
