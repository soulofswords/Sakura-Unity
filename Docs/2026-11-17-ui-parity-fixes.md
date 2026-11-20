# UI parity fixes and converter verification — 17 November 2026

Reference: the existing Python/Qt Companion app launched through `F:/AI/assistant/Sakura Companion.exe`. Changes are local in `F:/AI/assistant/sakura-unity`; no release or installer was published. Existing owner edits were preserved, with the starting diff at `C:/AI/Unity-Verification/ui-parity-2026-11-16/starting-changes.patch`.

## Changes

- General settings: the shared checkbox builder now uses a constructor label, matching the readable Voice controls. Text-bearing toggles also get flexible input width. Physical built-player inspection confirmed the reinstall checkbox is a readable single line and its card is compact. An earlier Editor-only layout pass missed the runtime theme difference; it was caught and corrected in the built app.
- Sliders: removed the 72px cap on the entire slider input, limited only the numeric field, removed the artificial 42px track gap, restored a continuous track and centered thumb, and corrected numeric-field spacing. Scrollbar sizing is scoped to vertical scrollbars so the horizontal settings-tab scrollbar remains usable.
- Startup: the Companion chooser uses a 620×755 native window and restores the previous application placement after mode selection. Verified through Computer Use. Greeting bubbles size to their text.
- PMX texture remapping: added the reference app's package-file assignment section for diffuse, sphere/shine and toon slots, including shared-toon overrides, original/current references, file refresh, Apply texture and Restore original. Uses the same `texture-options` and `texture-material` routes; source PMX files are preserved. Reload keeps framing, and repeated saves are blocked until reload completes.
- Texture checks now re-read all confirmed valid/repairable PMX references using the MMD decoder, preserving saved manual replacements and colors. Confirmed path repairs use the shared backend mapping route. The flow captures full-body before/after images while restoring framing, compares against an actual PMX Editor reference, inspects loaded textures, and saves a per-model JSON report. Progress and snapshots are placed under the check button.
- VRM/Live2D remapping now exposes loaded-image inspection and before/after snapshots. Its result explicitly describes its limits: it validates loaded image dimensions and does not claim to detect every missing source binding.

## Converters

Both directions ran against private model copies, then imported and rendered successfully in Unity. The original external converter installation was modified despite reporting the pinned Git revision; its VRM→PMX conversion crashed. The bridge now rejects modified converter source. The original installation was preserved; a clean local pinned copy is at:

`C:/AI/Unity-Verification/converter-2026-11-16/Model-To-PMX-pinned`

PMX→VRM also emitted an optional `thumbnailImage: null`, which Unity's VRM importer rejects as an integer index. The bridge now omits that absent field while preserving the binary chunk, with an idempotence/binary-preservation regression test. Specific bridge errors and cancellation messages remain visible in the converter panel.

Converted outputs used for importer/render checks:
- `C:/AI/Unity-Verification/converter-2026-11-16/models/converted/Irida_to_PMX_final/Irida_to_PMX_final.pmx`
- `C:/AI/Unity-Verification/converter-2026-11-16/models/converted/Irida_to_VRM_unity/Irida_to_VRM_unity.vrm`

The formats are lossy: these outputs contain no converted rigid-body/spring-bone physics. Successful import does not establish equivalent shading, extreme-pose rigging or facial behavior. See `Docs/2026-11-16-converter-verification.md` for structural evidence.

## Verification evidence

All evidence below is under `C:/AI/Unity-Verification/ui-parity-2026-11-16/`:
- `python-tools-final.log`: 53 tests run, OK; one symlink test skipped because the host cannot create symlinks.
- `control-layout.txt`: checkbox/foldout/slider bounds pass at 410px and 300px.
- `textures-red.log` → `textures-green.log`: valid-file reread and stale-byte refresh failure reproduced, then corrected; saved replacement/color state preserved.
- `package-texture-red.log` → `package-texture-green.log`: authored references remain available after assignment changes.
- `runtime-checks.json`: seven checks passed: converted PMX import/render, converted VRM import/render, PMX material controls, model-settings UI including package selectors, Agent UI, compact UI, and voice encoding. Older checks were corrected to include the already-existing Effects and Integrations entries.
- `converted-pmx.png`, `converted-vrm.png`: actual Unity render captures, visually inspected.
- `live-pmx-texture-report.json`: actual mouse-invoked Unity Ringo diagnostic; 28 references, 28 loaded images, zero repairs, no issues, actual PMX Editor comparison completed. Python's mouse-invoked Ringo diagnostic also reported 28 references/images and zero repairs, with comparison and snapshots. Full Unity PMX overrides were backed up before this check.
- Both Windows build routines completed successfully and copy the patched converter bridge into each edition. Final binary/UI verification is recorded in the session and appended below.

Independent review found two issues: an overbroad loaded-texture success claim and an Apply/Restore reload race. Both were corrected. No merge, commit, publishing or original-model deletion was performed.

### Final physical checks

- Both rebuilt editions displayed a readable General checkbox. Companion showed a working full-width horizontal tab scrollbar.
- Companion's numeric color-strength slider was fully visible and responded from 100 to 50 and back to 100; no color change was applied.
- The actual package-image Apply texture / Restore original round trip reloaded Ringo successfully. The override was removed, framing was retained, and source PMX SHA-256 hashes remained unchanged (`ringo-source-before.json`). The shared mapping file retains only an empty material entry after restore, matching the backend's reset behavior.
- VTuber's VRM diagnostic checked 17 loaded images and saved its report and before/after snapshots. It correctly qualified its source-binding limitation.
- The converter form was opened in Settings → Models: source selection, automatic PMX→VRM target, output name, converter-folder field and action controls were visible. Both conversion directions were tested through its actual process bridge, followed by Unity importer/render checks; the form itself was not used to generate another personal-library conversion.
- After a later interruption, newer local Agent/browser and phone-control edits and a newer built binary were found. They were preserved. `runtime-current.log` reran all seven checks successfully against the current source. Both Python and Unity Companion were reopened and left available for review, with Unity at Texture remapping.

## Acceptance boundary

These fixes and checks do not establish full application-wide 1:1 parity. Remaining acceptance includes same-character/same-framing rendering comparisons across formats, every unrelated panel, physical microphone/tracking/output receivers, cloud workflows and installer behavior. The original Python app and personal assets remain intact. Further feature work should stay gated on the owner's parity review.
