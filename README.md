# Sakura Unity

Sakura's Unity 6 app is available as separate **Companion** and **standalone VTuber** installers for Windows x64. **Sakura Mobile** is available as an Android ARM64 preview. Both Windows installers include the backend and its Python runtime.

[Download from Sakura-Downloads](https://github.com/soulofswords/Sakura-Downloads/releases/latest) · [Quick-start guide](Docs/Quick-start.md) · [Project site](https://soulofswords.github.io/Sakura-website/)

<p align="center">
  <img src="Docs/screenshots/companion-chat.png" alt="Sakura Companion on Unity: chat card and rendered VRM character" width="49%">
  <img src="Docs/screenshots/vtuber-vrm.png" alt="Sakura VTuber on Unity: studio with rendered VRM character" width="49%">
</p>
<p align="center">
  <img src="Docs/screenshots/companion-compact.png" alt="Transparent compact Companion window on the desktop" width="30%">
</p>
<p align="center"><sub>Built players, not Editor captures: VRM rendering, chat and the transparent desktop widget verified in the shipped executables.</sub></p>

## Why Unity

The Python/web original renders avatars in a browser view. Unity gives the project native transparent-window compositing (per-pixel alpha on the desktop), GPU-side rendering for Live2D/PMX/VRM in one viewport, native window placement and multi-instance support, and one codebase for Windows and Android. The intelligence did not move: AI, memory, personas, agent runtime, skills, speech and the model library stay in the Python backend, reached over an **authenticated loopback bridge** (`Tools/backend_bridge.py`). Tokens live in process memory only — never in scenes, assets or source.

## What is in this repo

- `Assets/Sakura/Runtime/` — the client: avatar viewport (VRM via UniVRM, PMX via the MMD loader, Live2D via Cubism), transparent window and placement, tracking rig, expressions and idle motion, stage and props, chat/Agent panels, settings, output (virtual camera/NDI/Spout bridges), plugin WebSocket API.
- `Assets/Sakura/Editor/` — batch build entry points (`SakuraBuild.cs`) and Editor-side parity checks.
- Embedded packages: `com.vrmc.vrm`, `com.vrmc.gltf` (UniVRM), `com.yohawing.mmd-loader` (PMX/MMD), Cubism SDK, `com.webviewtoolkit.core` (embedded Agent browser).
- `Tools/` — the loopback bridge, tracking worker, wake helper, library migration/backup scripts and their tests; copied next to every built player.
- `Docs/` — migration notes and verification screenshots.

## Build

Unity **6000.3.28f1** (Unity 6.3), URP. From a terminal with Unity on PATH, or substitute your Editor path:

```bash
Unity -batchmode -quit -projectPath <this repo> \
  -executeMethod Sakura.Unity.Editor.SakuraBuild.BuildBothWindows \
  -logFile build.log
```

`BuildCompanion` builds Companion and `BuildAndroid` produces the ARM64 IL2CPP APK. Set `SAKURA_BUILD_OUTPUT` to direct the outputs to a separate build folder.

Stage each clean Windows player with `Tools/package_windows.py --source <backend-checkout> --player <player-folder> --output <new-stage-folder> --edition <companion|vtuber>`. The backend checkout must have its release dependencies and runtime cache prepared. Compile `Tools/SakuraWindowsInstaller.iss` with Inno Setup 6, passing `/DEdition=Companion` or `/DEdition=VTuber`, `/DVersion=<version>`, and `/DPayload=<absolute-stage-folder>` to ISCC. The installers use separate per-user directories and keep each edition's existing settings on reinstall.

## Work and streaming controls

- In Windows Companion, open **Voice & speech → Meeting notes**. Choose computer audio, a microphone, or both before starting. Sakura saves searchable Markdown transcripts locally and labels each entry by input source.
- Open **Commands** or press **Ctrl+K** while Sakura has focus to find a panel or switch modes.
- In Agent, open **Skills → Workflow packs** to share procedures as JSON and review each workflow before importing it. In **Integrations → Local knowledge folders**, approved DOCX, PPTX, XLSX, and text-based PDF files retain their heading, slide, sheet, or page in search results.
- In Windows settings, open **General → More Sakura features → OBS producer and phone hotkey deck**. Configure OBS WebSocket and save scene buttons to the deck. A paired Android client can use those buttons in **Connect to PC** when connected to VTuber. The **Chat Reader** and **AI VTuber cohost** panels have an optional review queue and blocked phrases.

## Verification

Run the full Unity EditMode suite with `python Tools/verify_all.py --all-unity --skip-python`. The runner downloads any missing UniVRM v0.131.4 and MMD Loader v0.5.1 fixtures from pinned upstream revisions and verifies their SHA-256 checksums.

Rendering bugs that only appear in built players (Unity strips shaders no scene references) are guarded by a built-player harness: run any edition with `--sakura-verify` and it loads real Live2D/PMX/VRM models, **counts rendered avatar pixels**, exercises greeting/dance rigs, panels and the transparent window, then writes `built-<edition>-<index>.json` plus screenshots to `G:\AI assistant sakura\Unity-Verification` and quits. `--sakura-verify-hold` keeps the window open for inspection. Example receipt from the current build: VRM import error `null`, 4513 visible avatar pixels, shaders `VRM10/Universal Render Pipeline/MToon10` + `UniGLTF/UniUnlit`, mode isolation and transparent-window restore `true`.

Use `--sakura-verify --sakura-verify-strict` on a developer build with the bundled backend and verification avatar fixtures. A failed backend connection, zero rendered VRM pixels, a microphone left on, or a failed edition-specific check produces exit code 1. Set `SAKURA_VERIFY_OUTPUT` to collect each run in its own folder.

## Status

Active migration, verified per change: VRM/PMX/Live2D rendering, transparent Companion window and restore, edition mode isolation, greeting/dance rigs, settings/panel surfaces and the Agent panel are checked in the built players. Remaining parity edge cases (panel and tracking details) are tracked against the Python reference implementation. The Python app remains the service backend for both clients.

## License

Sakura Unity's original application source is licensed under **GNU GPL version 3**; the full text is in [LICENSE](LICENSE). Linking it with the unmodified Live2D Cubism runtime is covered by the optional permission in [LICENSE-EXCEPTIONS.md](LICENSE-EXCEPTIONS.md).

Third-party packages and SDKs (UniVRM, Cubism, MMD tooling, WebView toolkit, Unity packages) retain their own licenses — see [Docs/ThirdPartyNotices.md](Docs/ThirdPartyNotices.md). Personal character models, artwork and weights are excluded. The embedded MMD Loader includes redistributable upstream test fixtures and sample models.
