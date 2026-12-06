# Building the Apple PMX runtime

On macOS with Xcode, Python 3 and Rustup installed, run `bash Tools/build_mmd_apple.sh`
from the Sakura Unity repository. It builds the pinned mmd-anim runtime with
Bullet physics and installs the iPhone ARM64 archive and universal macOS dylib
alongside their Unity import settings.

From Windows, run **Build Apple MMD plugins** in GitHub Actions. Extract the
`mmd-apple-plugins` artifact into
`Packages/com.yohawing.mmd-loader/Runtime/Plugins/` before exporting the Unity
player. Keep the extracted `iOS/` and `macOS/` folders and the library metadata.
The iOS archive targets physical iPhones and iPads running iOS 15.0 or newer.
The macOS library targets Intel and Apple silicon running macOS 12.0 or newer.

For iPhone, [export and build the Xcode project](iOS-testing.md) after the
archive is in place. For macOS, build the desktop player after Unity imports the
dylib.
