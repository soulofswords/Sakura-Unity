#!/usr/bin/env bash
set -euo pipefail

if [[ "$(uname -s)" != Darwin ]]; then
    echo "Building the Apple MMD plugins with Bullet requires macOS and Xcode." >&2
    exit 1
fi

project="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
package="$project/Packages/com.yohawing.mmd-loader"
scratch="$(mktemp -d)"
trap 'rm -rf -- "$scratch"' EXIT

revision=7c626636ef75dfeca4d32771d1eebccc15441615
source="$scratch/mmd-anim"
git init -q "$source"
git -C "$source" fetch -q --depth=1 https://github.com/yohawing/mmd-anim.git "$revision"
git -C "$source" checkout -q --detach FETCH_HEAD
[[ "$(git -C "$source" rev-parse HEAD)" == "$revision" ]]

toolchain=1.90.0
rustup toolchain install "$toolchain" --profile minimal
rustup target add --toolchain "$toolchain" aarch64-apple-ios aarch64-apple-darwin x86_64-apple-darwin
export IPHONEOS_DEPLOYMENT_TARGET=15.0
export MACOSX_DEPLOYMENT_TARGET=12.0

cd "$source"
cargo_args=(--release --locked -p mmd-anim-ffi)
cargo "+$toolchain" rustc "${cargo_args[@]}" --target aarch64-apple-ios --crate-type staticlib -- --print native-static-libs
for target in aarch64-apple-darwin x86_64-apple-darwin; do
    cargo "+$toolchain" rustc "${cargo_args[@]}" --target "$target" --crate-type cdylib -- \
        -C link-arg=-Wl,-install_name,@rpath/libmmd_runtime_ffi.dylib
done

iphone="$source/target/aarch64-apple-ios/release/libmmd_runtime_ffi.a"
mac="$scratch/libmmd_runtime_ffi.dylib"
xcrun lipo -create -output "$mac" \
    "$source/target/aarch64-apple-darwin/release/libmmd_runtime_ffi.dylib" \
    "$source/target/x86_64-apple-darwin/release/libmmd_runtime_ffi.dylib"
xcrun lipo -verify_arch arm64 x86_64 "$mac"
codesign --force --sign - "$mac"

# Resolve every archive object against the libraries that Unity's Xcode export links.
printf 'extern "C" void mmd_ios_link_probe() {}\n' > "$scratch/probe.cpp"
probe="$scratch/probe.dylib"
xcrun --sdk iphoneos clang++ -target "arm64-apple-ios$IPHONEOS_DEPLOYMENT_TARGET" \
    -isysroot "$(xcrun --sdk iphoneos --show-sdk-path)" -dynamiclib "$scratch/probe.cpp" \
    "-Wl,-force_load,$iphone" -liconv -o "$probe"

export LC_ALL=C
find "$package/Runtime" -name '*.cs' -exec \
    sed -nE 's/.*EntryPoint = "(mmd_runtime_[[:alnum:]_]+)".*/_\1/p' {} + |
    sort -u > "$scratch/expected-symbols"
test -s "$scratch/expected-symbols"
for platform in iphone arm64 x86_64; do
    if [[ "$platform" == iphone ]]; then
        xcrun nm -gUj "$probe"
    else
        xcrun nm -arch "$platform" -gUj "$mac"
    fi | sort -u > "$scratch/exported-symbols"
    missing="$(comm -23 "$scratch/expected-symbols" "$scratch/exported-symbols")"
    if [[ -n "$missing" ]]; then
        printf '%s is missing MMD symbols:\n%s\n' "$platform" "$missing" >&2
        exit 1
    fi
done

python3 - "$mac" <<'PY'
import ctypes
import sys

runtime = ctypes.CDLL(sys.argv[1])
assert runtime.mmd_runtime_abi_version() == 3, "MMD runtime ABI mismatch"
assert runtime.mmd_runtime_feature_flags() & (1 << 1), "MMD runtime lacks Bullet physics"
PY

plugins="$package/Runtime/Plugins"
mkdir -p "$plugins/iOS" "$plugins/macOS"
cp "$iphone" "$plugins/iOS/"
cp "$mac" "$plugins/macOS/"
cp "$project/Tools/apple-mmd/ios.meta" "$plugins/iOS/libmmd_runtime_ffi.a.meta"
cp "$project/Tools/apple-mmd/macos.meta" "$plugins/macOS/libmmd_runtime_ffi.dylib.meta"
