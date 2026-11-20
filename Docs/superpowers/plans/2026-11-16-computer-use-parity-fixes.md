# Computer Use parity fixes implementation plan

**Goal:** Correct the reproduced Unity UI defects against the existing Python app, verify PMX↔VRM conversion, and match texture-remapping behavior before further feature work.
**Architecture:** Keep the native Unity UI and existing Python service. Correct shared control styling and existing panel wiring; reuse existing diagnostic, reference-render and reversible material-override code.
**Tech stack:** Unity 6000.3.28f1, UI Toolkit, C#, Python.
**Spec:** User's 16 November request and `Docs/2026-11-16-computer-use-ui-review.md`.

## Constraints and approach
- Execute now as requested; no redesign or additional approval round. Python is the UI/behavior reference.
- Work in the current source checkout because the tested build includes the owner's uncommitted changes. Snapshot the starting diff externally, preserve those edits, and do not commit/publish.
- Keep large verification/model outputs on C:. Preserve original models and Python installation.
- Distinguish UI parity from lossy format conversion and from full application acceptance.

## Tasks
- [x] 1. Inspect Python texture-remapping and slider UI first, trace Unity controls, record concrete gaps.
- [x] 2. Add runtime layout assertions that fail for collapsed toggle text and short slider tracks. Fix shared layout, chat sizing and navigation affordances with minimal changes. Inspect the built players by physical clicks.
- [x] 3. Verify reversible replacement and texture diagnostics, including diffuse/sphere/toon references, confirmed repairs, model-switch protection and before/after/reference flow. Add failing behavioral checks for confirmed gaps, then fix and rerun.
- [x] 4. Verify both converter directions on private fixtures/copies. Independent converter agent owns converter files only. Run the full Python tooling suite and relevant Unity checks; rebuild both Windows editions and physically inspect the changed UI.
- [x] 5. Review final changes independently, resolve material findings, and record exact evidence and remaining acceptance limits.

## Review focus
- Text-bearing Toggle inputs and constructor-label Toggles must both remain readable; foldout text must still expand.
- Sliders must retain useful track width at normal and compact panel widths, preserve numeric entry, and expose min/max behavior.
- Texture checks must preserve artwork, alpha, saved colors and camera framing, and stop applying results after a model switch.
- Conversions must never overwrite sources or existing outputs, must produce importable output in both directions, and report unavoidable format losses.
- Existing local changes must survive; passing harness assertions alone do not prove visual parity.

## Progress
Completed targeted fixes and verification; see `Docs/2026-11-17-ui-parity-fixes.md`. Full application-wide 1:1 acceptance remains open. No further feature work or publishing performed.
