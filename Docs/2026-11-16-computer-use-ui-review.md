# Computer Use UI comparison — 16 November 2026

Inspected live using the computer-use skill, `node_repl` and `@oai/sky`, with physical clicks and window activation. This is an inspection report; no application code was changed.

Compared:
- Unity: `C:/AI/unity exe/Sakura Companion/Sakura Companion.exe`, modified 16 November 2026 at 22:38.
- Python: `F:/AI/assistant/Sakura Companion.exe`, which launched the existing Qt/Python Companion installation under `F:/AI/assistant/Sakura Companion/Sakura`.

Both were started through Local LLM. Inspected startup chooser, Companion chat, Models, Settings/General, Agent entry and Companion return. Also inspected Unity Voice and expanded Agent task settings. No task or chat request was submitted, no privacy/security control changed, and no settings were saved.

## Confirmed Unity defect

**Settings → General → Updates & reinstall:** “Keep my settings when reinstalling” wraps into an almost single-character-wide column. The first card occupies most of the panel height and pushes the remaining settings far below it. Reproduced on repeated captures of the live build. The equivalent Python panel shows a readable single-line checkbox and a compact card.

Source evidence: `SakuraSettingsPanel.cs:768–771` creates this checkbox with `new Toggle { text = label }`. `Studio.uss:265` fixes `.panel .unity-toggle__input` to 20px and disables growth/shrinkage. The text-bearing input is therefore constrained to checkbox width. The adjacent rule at line 264 styles `.unity-toggle__label`, which does not address the text supplied through this construction. Voice controls created with `new Toggle(label)` remained readable in the inspected screen. This is a source-supported explanation; no patch/build experiment was performed.

## Visible parity differences

- Startup: Unity puts the chooser inside a large opaque application surface; Python opens a small standalone rounded chooser. Content is similar, but window behavior and icon treatment differ.
- Chat: Unity's greeting bubble stretches across the message area; Python sizes it to the greeting text. Both clients truncate the long composer placeholder, so placeholder truncation is shared, not a Unity-specific regression.
- Settings navigation: both clip later tabs horizontally; Python exposes a conventional horizontal scrollbar. Unity's horizontal scroll affordance is much less visible. Reachability of every offscreen tab was not tested.
- Agent: the Unity sidebar, task controls and character framing visibly differ from Python. Unity showed a small full-body ArisuMaid; Python retained a close crop of Ringo. Those are different saved models and framing, so this does not establish a renderer or zoom defect. The installations also showed different task histories and access/provider selections; those data differences are not defects by themselves.
- Returning from Agent opened Models automatically in Unity; Python returned with its settings panel closed. This is a navigation-state difference, without an assertion that either behavior is intended.

## Limits and next work

This is a focused Companion UI inspection, not exhaustive acceptance of the separate VTuber executable, every panel, compact transparency, input/caret handling, cloud behavior, or avatar rendering parity. The initial window captures differed in size (Unity 1472×978; Python initially 1920×1032 and subsequently 1100×760); both settings panels were approximately 410px wide. The checkbox failure is internal to that panel and was directly reproducible.

Prioritize correcting the text-bearing toggle layout, rebuilding, then repeating the exact physical-click General-panel check. Verify other checkboxes created by the shared `Check` helper as well as constructor-label toggles and foldouts, so a broad style change does not break their different structures. Preserve the original Python installation and existing user edits.
