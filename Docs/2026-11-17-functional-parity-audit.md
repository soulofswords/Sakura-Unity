# Functional parity audit — 17 November 2026

This pass checks outcomes, not whether code or buttons exist. No product source was changed during this audit. Existing UI/converter fixes and later owner edits were preserved.

## Confirmed failures and missing behavior

### 1. Computer Use task does not complete the basic Notepad test

Actual Unity Agent UI test, with the installed **Computer Use · See the screen and act on it** skill selected, Current Companion model, the existing run mode unchanged, and a temporary workspace at `C:/AI/Unity-Verification/computer-use-functional-2026-11-17`.

A blank Untitled - Notepad window was opened and inspected first. The exact task allowed only `computer.windows`, `computer.focus` and `computer.type`, to type the harmless literal `SAKURA COMPUTER USE TEST`. It explicitly prohibited clicks, screenshots/analysis, shell/browser use, saving, and touching other documents.

Task `1f3daa7543a1446a9c4e51f62203bbb4` completed **three `computer.windows` calls**, then became **blocked** by the repeated-call guard. Its first window list included the exact Notepad handle/title, so discovery worked. It executed **zero focus calls and zero type calls**. One planner reason also mentions an invalid invented `title` argument. The exact cause of the planner's repeated choice is not established; do not label all computer tools broken or claim typing was verified.

Evidence: `C:/AI/Unity-Verification/computer-use-functional-2026-11-17/live-task-result.json`, extracted from the actual persisted task. No real user document was edited. The original workspace preference was restored; the blocked test task remains as evidence.

### 2. Window-cropped screenshots give the wrong click coordinate contract

Confirmed against the packaged `C:/AI/unity exe/Sakura Companion/Sakura/agent_computer_use.py`, using its real `prepare`, `_grab` crop logic and `execute` functions with a synthetic screen and a mocked input sink. **No real desktop capture or input was used.**

Given a window at screen `(300,200)`, a target at local image `(20,30)` is at screen `(320,230)`. The tool crops the screenshot to 640×480, but returns no origin offset and says image coordinates are directly usable with `computer.click`. Passing `(20,30)` dispatches an absolute screen click to `(20,30)`, not the target. This can click another app when a window is not at the screen origin.

Evidence: `C:/AI/Unity-Verification/ui-parity-2026-11-16/computer-coordinate-result.json` and reproducible `probe_computer_coordinates.py` beside it. Owning code: `agent_computer_use.py` `_grab`, the screenshot result, and the click branch in `execute`.

### 3. Sakura-branded computer activity indicator is absent

The newer backend advertises and executes `computer.*` tools, but its execution path has no corresponding Sakura activity-banner or desktop overlay lifecycle. Neither the Unity Agent UI nor current Python frontend supplies the requested **“Sakura is using your computer”** state.

The task's recorded window list contains **ChatGPT-branded helper overlays**, which belong to the external Computer Use helper used during this inspection. Those are not evidence that Sakura displays its own indicator or that Sakura completed an action. A label alone would not repair the failed task or coordinate contract above.

### 4. Unity's reserved visibility/transparency shortcuts are not connected

With no text field focused, Ctrl+Shift+T and Ctrl+Shift+H did not change Unity's transparency or controls. Double-clicking the same stage did hide the controls, and a second double-click restored them, proving the mouse action works.

Python handles the shortcuts in `static/js/app.js` around line 1520. Unity reserves the chords in `SakuraAvatarExpressions.cs` but does not execute them in the keyboard handlers. Both shortcuts were retested with only Unity and Codex open, after clicking the blank stage to remove text-field focus. Neither changed the visible state. This isolated retest removes the earlier possible confound from Python's global hotkey registration.

### 5. Virtual camera cannot start in the current Unity installation

Read-only installation check returned `driver_installed_for_this_install: false`. Calling the actual camera constructor under that condition failed before opening a device, with:

> Install Sakura Virtual Camera using native/sakura-camera/install-camera.ps1, then reopen your video app.

Unity offers start/stop output but lacks the Python UI's driver-status/install/remove flow. No driver was installed, uninstalled or re-registered to manufacture or resolve this result. This is a setup/flow blocker, not proof that an already configured output receiver fails.

Evidence: `C:/AI/Unity-Verification/computer-use-functional-2026-11-17/camera-result.json` and `probe_camera.py`.

## Additional gaps requiring separate live acceptance

- **Undo automatic PMX match:** Python persists the previous settings and offers exact restoration. Unity saves a successful match but keeps the initial values only for exception rollback; its Reset button restores defaults. The missing undo path is source-confirmed, but a destructive-to-preferences matching test was not run on the owner's model. Reproduce on a disposable model/profile copy.
- **Phone PC status and clipboard permissions:** both current settings are false. Python exposes explicit permission controls; Unity's pairing UI has no equivalent writes to `phone_system_access_enabled` or `phone_clipboard_enabled`. No paired phone was used, and no privacy permission was changed. Treat this as a parity/setup gap awaiting device acceptance, not a claimed live phone failure.

## Priority

First repair and retest Computer Use task progression and the window-coordinate contract; then add the real Sakura activity/stop lifecycle. Wire the existing visibility shortcuts and finish camera setup parity. Preserve exact-match undo and phone permission semantics when completing the remaining surfaces. Full 1:1 acceptance remains open.
