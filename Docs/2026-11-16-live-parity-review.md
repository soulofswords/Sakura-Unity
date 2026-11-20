# Live desktop parity review — 16 November 2026

Reference UI: the owner's restored original UI. No redesign or new controls are authorized in this review.

Reviewed Unity source: `d7a1632` plus existing local changes. Existing local edits to Studio.uss, SakuraStartupChooser.cs, ProjectSettings.asset and the proposed MYRAA design were preserved.

## Fresh checks

- Unity tooling: 51 tests run; OK, one skipped because the host cannot create symlinks.
- Companion standalone run: authenticated backend connected, 539 catalog entries, VRM imported with MToon10/UniUnlit and 4505 visible pixels at the harness resolution. Greeting motion ran, microphone remained off, transparent compact geometry restored after Agent, Agent became opaque, checked Models/settings/voice panels were captured.
- VTuber standalone run: backend connected, 539 catalog entries, VRM imported with 4513 visible pixels, greeting motion ran, Companion switch remained isolated, secondary instance started fresh.
- Current evidence: `C:/AI/Unity-Verification/codex-live-companion-2026-11-16.log`, `codex-live-vtuber-2026-11-16.log`, `built-companion-1.json`, `built-vtuber-1.json` and `match-*.png`. Earlier screenshots/receipts were copied into `2026-11-16-before-codex` before the runs.

The existing harness proves these particular paths, not every button, speech audibility, physical input, complete shader equivalence or cloud-account behavior. It deliberately selects ArisuMaid; it is not a persistent user-model acceptance run.

## Reproduced defect

Companion shutdown emitted “Coroutine couldn't be started because the game object Sakura Studio is inactive”. API cleanup callers can outlive active Studio state. The shared `Api` and `ApiDelete` methods now finish inactive requests through their error callbacks before attempting a coroutine. A fresh Unity batch compile/check passed both inactive-request assertions and the existing voice encoding/gating checks. The PASS receipt is at line 14300 of `codex-shutdown-check-2026-11-16.log`.

Both Windows players were rebuilt successfully in `codex-fixed-players-2026-11-16.log`. Companion was incrementally rebuilt with an opt-in developer-only `--sakura-verify-voice` check (`codex-voice-player-2026-11-16.log`). The resulting built-player run confirmed `ttsGeneratedAudio`, `voicePlaybackStarted` and `voiceListenerActive`, with a 1.664-second clip. Evidence: `built-companion-1.json` and `codex-fixed-companion-voice-run.log`. The rebuilt VTuber rerun retained mode isolation, model rendering and greeting checks. Neither rebuilt run reproduced the inactive-coroutine shutdown error. These are developer verification builds, not a published release/installer.

Qwen 4B also answered a nonpersistent one-sentence request through the existing runtime helper in 9.88 seconds. The saved provider/model/voice remain Ollama, `qwen3-vl:4b-instruct`, and `kokoro_af_heart`. An earlier request to a previously used stopped port was refused; the runtime-helper request, rather than a hardcoded port, is the meaningful inference result.

No UI controls or layout were added by this correction. Existing owner edits were preserved. The computer-use plugin search did not expose the missing node_repl/@oai/sky capability; physical mouse/keyboard acceptance remains unavailable in this session.

## Remaining acceptance and investigation

- Full same-character, same-framing PMX/VRM/Live2D comparison with the original application. Existing `reference-desktop.png` is a differently styled, empty reference and cannot establish current avatar parity. The captured ArisuMaid face/dress appears bright, but appearance matching is not accepted without a matching reference render.
- Sustained typed and spoken Qwen 4B conversation, visible caret/focus, TTS download/playback and lip sync; physical microphone/wake/interruption/RVC.
- Actual click/type/picker interaction for each panel. The computer-use skill's required node_repl/@oai/sky tool is not exposed in this session; standalone harness captures are the available live evidence, not mouse-control verification.
- Agent localhost browser interaction, tasks and extension lifecycle; archaeology save/edit/delete/config and screen observation behavior against the current reference.
- Signed-in cloud downloads, phone/device pairing and transfer, external output receivers, Cubism round trip and cross-machine collab.
- Real installer/update/uninstall preservation and converter rig fidelity.

Earlier missing-feature claims are partly obsolete: current source has attachment upload/tray, smart home, guest/SDK controls, extension-store/messaging and bone-repair backend wiring. Their existence alone does not close live acceptance.

Full 1:1 parity remains unaccepted. Preserve the original app and personal assets.
