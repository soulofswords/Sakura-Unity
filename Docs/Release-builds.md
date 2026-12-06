# Sakura release build handoff

Set `SAKURA_BUILD_OUTPUT` to a fresh staging directory. Use Unity
6000.3.28f1 with the build support module for your target and open the same
project with only one Unity editor at a time. Build the release from the
same reviewed source snapshot across platforms.

| Platform | Unity build target | Batch entry point after `Sakura.Unity.Editor.SakuraBuild.` | Distribution |
| --- | --- | --- | --- |
| Windows x64 | `StandaloneWindows64` | `BuildBothWindows` | Separate Companion and VTuber Inno Setup EXEs |
| Android ARM64 | `Android` | `BuildAndroid` | Sakura Mobile APK |
| Apple silicon Mac | `StandaloneOSX` | `BuildBothMac` | Separate Companion and VTuber DMGs |
| iPhone and iPad | `iOS` | `ExportIos` | Test IPA for AltStore Classic or a signed TestFlight/App Store build |
| Linux x64 | `StandaloneLinux64` | `BuildBothLinux` | Separate Companion and VTuber portable archives |

Add `-batchmode -nographics -quit -projectPath <checkout> -buildTarget
<target> -executeMethod <full-entry-point> -logFile <log>` for a command-line
build.

## Windows and Android

Package fresh Windows players using `Tools/package_windows.py` with the
backend packaging source and runtime it expects. If the original backend
packaging helper is unavailable, pass `--backend-payload <previous clean
Sakura Unity staging folder>` together with `--source <current backend
source>`. The packer uses the staging manifest for shared dependencies and
refreshes the backend code from the current source. Compile each staging
folder with `Tools/SakuraWindowsInstaller.iss` using the Unity bundle version.
Check that
updating leaves the settings and user-imported models in place.

Sign the Android APK with the same release key as the existing APK, and
verify the signing certificate and package ID before testing an update.
The app keeps the existing Unity Android package ID.

## Apple

Use the [Apple PMX build](Apple-PMX.md) to stage the native plugins with
Bullet physics before exporting either platform. On Windows, build the Mac
players and generate a ZIP with
`python Tools/prepare_macos_players.py "<output>/macOS" "<staging>/macOS.zip"`.
Put that trusted ZIP at a private HTTPS URL, set the Actions secret
`MACOS_PLAYERS_URL`, and run **Package Sakura macOS test installers** with its
SHA-256. On a Mac, you can also run `bash Tools/package_macos.sh "<bundle>.app"
"<installer>.dmg"` directly. The test DMGs use ad-hoc signatures.
Gatekeeper-ready distribution requires Developer ID signing and Apple
notarization.

Install the Mac backend separately using the existing macOS setup. See
[iPhone and Mac setup](iOS-testing.md) for the Mac backend location, the iOS
export, the unsigned IPA workflow, and the signed TestFlight workflow.

## Linux

Install Unity's Linux Build Support (Mono) module. Run **Build Linux MMD
plugin** on GitHub Actions, then extract its artifact into
`Packages/com.yohawing.mmd-loader/Runtime/Plugins` with the `Linux/x86_64`
directory intact. After building each player, package it with
`python Tools/package_linux.py "<output>/Linux/Sakura Companion"
"Sakura-Companion-Linux-x64.tar.gz"`. Use the VTuber names for the second
archive.

For the current backend setup, use a separate Sakura backend folder with
`app.py` and `local_api_security.py`. On Ubuntu, install Python with venv
and Tk support, PortAudio and FFmpeg, create `venv` under that folder, and
install the backend's Linux-compatible `requirements.txt` in that venv.
Set `SAKURA_LINUX_BACKEND` to the absolute backend folder or place it at
`Sakura` inside the Unity persistent data folder. Extract the player
archive and run the `.x86_64` file. Test Companion startup, VTuber startup,
PMX, VRM and Live2D imports, cameras and phone pairing on an actual Ubuntu
desktop before publishing.
