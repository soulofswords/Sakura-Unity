# Hands-free barge-in implementation plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add natural voice barge-in for headphones and an echo-resistant speaker profile, with a persistent “How you listen” setting and no native audio dependency.

**Architecture:** A pure `BargeInDetector` decides double-talk from mic RMS and playback RMS. `SakuraVoice` keeps the mic open during playback, stops immediately in Headphones mode, and in Speakers mode ducks the TTS, transcribes, verifies with the existing voice-profile and echo guard, then stops or resumes. Settings persist in `PlayerPrefs`.

**Tech Stack:** Unity 6.3 UI Toolkit, C#, existing Python `/api/stt` and `/api/tts` routes, Unity Editor validation checks.

**Spec:** `docs/superpowers/specs/2026-11-19-barge-in-audio-output-design.md`

## Global Constraints

- No native audio plugin and no new Python dependency.
- No output-device enumeration or routing; the setting describes how the user listens.
- `Docs/` is gitignored; commit only source and editor files.
- Existing stop/wait, wake word, push-to-talk, enrolment and VTuber readout must keep working.
- Speaker mode is echo-resistant, not acoustic echo cancellation.

## Review Focus

- A TTS-only reply must not trigger barge-in on speakers, including one-word replies.
- A real user utterance during playback must submit exactly one turn, not two.
- A rejected echo must restore the TTS volume and let the reply continue.
- Switching output profile mid-reply must not restart or double-submit.
- Talking while Sakura is thinking (no clip) must cancel the in-flight turn, not overlap it.

---

### Task 1: BargeInDetector

**Files:**
- Create: `Assets/Sakura/Runtime/SakuraBargeInDetector.cs`
- Test: `Assets/Sakura/Editor/SakuraVoiceParityChecks.cs`

**Interfaces:**
- Produces: `enum BargeInState { Idle, Candidate, Confirmed }`; `sealed class BargeInDetector` with `BargeInState State { get; }`, `BargeInState Push(float micRms, float playbackRms, float seconds)`, `void Reset()`, constructor `BargeInDetector(float speechFloor = .012f, float echoMargin = 1.8f, float attackSeconds = .25f, float releaseSeconds = .2f)`.

- [ ] **Step 1: Write the failing checks** in `SakuraVoiceParityChecks.Run` before the final `Debug.Log`:

```csharp
var detector = new SakuraVoice.BargeInDetector();
for (int i = 0; i < 6; i++) Require(detector.Push(.02f, 0f, .05f) == SakuraVoice.BargeInState.Idle, "speech below attack stays idle");
for (int i = 0; i < 6; i++) detector.Push(.02f, 0f, .05f);
Require(detector.State == SakuraVoice.BargeInState.Candidate, "near-end speech becomes candidate");
detector.Reset();
for (int i = 0; i < 12; i++) Require(detector.Push(.03f, .10f, .05f) == SakuraVoice.BargeInState.Idle, "playback echo stays idle");
for (int i = 0; i < 6; i++) detector.Push(.09f, .10f, .05f);
Require(detector.State == SakuraVoice.BargeInState.Candidate, "double talk over echo becomes candidate");
for (int i = 0; i < 6; i++) detector.Push(.01f, .10f, .05f);
Require(detector.State == SakuraVoice.BargeInState.Idle, "release returns to idle");
```

- [ ] **Step 2: Run the check and verify it fails**  
Run: `Unity -batchmode -quit -projectPath F:/AI/assistant/sakura-unity -executeMethod Sakura.Unity.Editor.SakuraVoiceParityChecks.Run -logFile C:/AI/Unity-Verification/bargein-check-1.log`  
Expected: compile error `BargeInDetector could not be found`.

- [ ] **Step 3: Implement `SakuraBargeInDetector.cs`** with a 0.35 s priming window, `echoFloor` lerp, attack/release accumulators, and `State` returning `Idle`/`Candidate`. `Confirmed` is returned once after the attack threshold and then `Candidate` until release.

- [ ] **Step 4: Run the check and verify it passes**  
Same command; expected `PASS: spoken stop/wait parsing…` and exit 0.

- [ ] **Step 5: Commit** source and test.

### Task 2: Short-reply echo guard

**Files:**
- Modify: `Assets/Sakura/Runtime/SakuraVoice.cs` (`PlaybackEchoGuard`)
- Test: `Assets/Sakura/Editor/SakuraVoiceParityChecks.cs`

**Interfaces:**
- `PlaybackEchoGuard.Remember(string text, float now)` accepts 1+ words; `Matches` exact-matches one-word phrases and word-set-contains two-word-plus phrases within the existing window.

- [ ] **Step 1: Add failing checks**

```csharp
var shortEcho = new SakuraVoice.PlaybackEchoGuard();
shortEcho.Remember("Okay.", 20);
Require(shortEcho.Matches("okay", 21), "one-word reply echo recognized");
Require(!shortEcho.Matches("okay", 19), "one-word echo respects its window");
shortEcho.Remember("Sure, done now.", 22);
Require(shortEcho.Matches("sure done", 23), "short phrase echo recognized");
```

- [ ] **Step 2: Run and verify failure** (the current four-word minimum returns false).

- [ ] **Step 3: Implement** the one-word exact path and lower the minimum to two words for overlap; keep the 60 s window and 1.8 s finish grace.

- [ ] **Step 4: Run and verify pass.**

- [ ] **Step 5: Commit.**

### Task 3: SakuraVoice state machine

**Files:**
- Modify: `Assets/Sakura/Runtime/SakuraVoice.cs`

**Interfaces:**
- Add `enum AudioOutput { Headphones, Speakers }`, `AudioOutput Output { get; set; }` (`PlayerPrefs` `sakura_audio_output`), `bool BargeInEnabled { get; set; }` (`sakura_barge_in`, default true), alias `SpokenInterruptionEnabled`.
- Add `BargeInDetector` field, `Duck()`, `Unduck()`, `PlaybackRms()` from `OnAudioFilterRead`, and `Submit(float[] pcm, int sampleRate, bool interruptOnly = false, bool bargeIn = false)`.

- [ ] **Step 1: Load/save settings** in `OnEnable` and property setters.
- [ ] **Step 2: Keep the mic open** while `BargeInEnabled && (Speaking || Backend.Busy)`; always use the normal `SpeechGate(rate, SpeechThreshold, .3f, .65f, 15f)`.
- [ ] **Step 3: Speaker double-talk** — push `Rms(mono)` and `PlaybackRms()` into the detector per block; on `Candidate` duck to 10%; latch `bargeInTriggered` until `gate.Take()`; drop the segment if not triggered.
- [ ] **Step 4: Headphones** — on `gate.Push` returning true, `StopSpeaking()` happened at candidate time; pass `bargeIn: true`.
- [ ] **Step 5: Verification** — on `speaker_rejected`, echo match, empty text, or STT error: `Unduck()`, `bargeIn.Reset()`, status “Speaker echo ignored · continuing”.
- [ ] **Step 6: Stop/wait** — in `Submit`, parse `ParseSpeechInterrupt`; stop only on empty follow-up, otherwise submit the follow-up. Bypass the wake gate when `bargeIn`.
- [ ] **Step 7: Busy window** — if `Backend.Busy` and not `Speaking`, call `Backend.InterruptChat()` before `SendChat`.
- [ ] **Step 8: Compile** and commit.

### Task 4: Settings UI

**Files:**
- Modify: `Assets/Sakura/Runtime/SakuraSettingsPanel.cs`

- [ ] **Step 1: Replace the session-only stop/wait toggle** with a “How you listen” dropdown (Speakers / Headphones), a “Hands-free barge-in” toggle bound to `BargeInEnabled`, and the note from the spec.
- [ ] **Step 2: Persist changes** through the `SakuraVoice` properties; no `changes` dictionary entry.
- [ ] **Step 3: Compile** and commit.

### Task 5: Build and verify

- [ ] **Step 1: Run the voice checks** and read the PASS line.
- [ ] **Step 2: Batch compile**; expected 0 errors.
- [ ] **Step 3: Build both Windows players** with `SakuraBuild.BuildBothWindows`; expected 2/2 success.
- [ ] **Step 4: Launch the Companion**, confirm the settings render, and record the manual audio matrix results (headphones, speakers, no profile, stop/wait).
- [ ] **Step 5: Commit** any fixes and report the build log paths.
