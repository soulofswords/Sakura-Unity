# MYRAA feature adoption — Unity-first design

**Date:** 2026-11-16  
**Status:** Proposed  
**Target:** Sakura Unity 6.3 frontend with the existing Python backend  
**Decision:** Build the four MYRAA-derived features for the Unity frontend first. Do not add new web UI. Python remains the backend and the only place that holds API keys, memory, tools, and network policy.

## 1. Intent

Add the four genuinely useful pieces found in MYRAA, without copying its Electron shell or duplicating systems Sakura already owns:

1. Gemini Live continuous voice.
2. An autonomous initiative layer.
3. A verified public-API hub.
4. Typed, user-visible memory.

The current app already has the hard parts: Gemini text/vision, microphone capture, screen capture and reactions, SQLite memory with confidence and supersede, a memory workbench, agent tools, and a Unity UI Toolkit frontend. These are adapters over those systems, not four new applications.

## 2. Goals and non-goals

### Goals

- The Unity Companion can hold a natural spoken conversation with Gemini Live, interrupt Sakura mid-sentence, and see live input/output transcripts.
- Sakura can occasionally initiate a useful, low-risk comment when the user is idle — off by default, rate-limited, and never during a game or an active conversation.
- A small curated set of public, no-key APIs can be searched, health-checked, and called by the model through normal tool approval.
- Remembered facts can be viewed, added, corrected, and forgotten in Unity, with a stable category on every record.

### Non-goals

- No React/Electron/WebGL frontend work.
- No second memory database.
- No public-API crawl, arbitrary URL calls, or credential storage for third-party APIs in v1.
- No autonomous desktop actions, purchases, messages, or file writes from the initiative layer.
- No attempt to replace the existing push-to-talk / STT / TTS path. Gemini Live is an optional mode with the existing path as fallback.
- No web UI changes. The Python routes exist for Unity and tests only.

### Anti-goals

- A feature that speaks over the user, speaks during a game, or repeats the same observation.
- A feature that exposes the Gemini key to the Unity process or a log.
- A memory feature that silently turns on long-term storage or stores credentials.
- An API hub that can reach loopback, private networks, or arbitrary user-supplied URLs.

## 3. Constraints

- Unity 6.3, UI Toolkit, existing `SakuraBackend` HTTP bridge and local auth token.
- Python 3.11.9 in this environment; `websockets` is declared in `requirements.txt` but is not installed in the current shell environment. The embedded runtime must include it before Live ships.
- Python serves the local backend through `Tools/backend_bridge.py` and the existing FastAPI app.
- Gemini API key already lives in the Python settings/credentials layer. It must not cross into Unity.
- The current `SakuraVoice` owns microphone permission, device selection, wake phrase, and the existing STT path. Live mode must not break it.
- Screen capture is already explicit and permissioned in `SakuraScreenFeatures`; initiative must not start capture.
- User data stays local except for model/API requests the user has already enabled.
- All new Python routes under `/api/` are covered by the existing local-origin/token middleware.

## 4. Approaches considered

### 4.1 Gemini Live transport

**A. Backend WebSocket proxy (chosen).** Unity opens a local authenticated WebSocket to Python. Python opens the Gemini Live WebSocket, keeps the key, builds the setup message, forwards PCM both ways, and executes tool calls against existing Python functions.  
Trade-off: one more hop and a new dependency; but no key exposure, one implementation for tool safety, and easier logging/redaction.

**B. Direct Unity-to-Gemini.** Unity fetches the key from the backend and connects directly.  
Trade-off: fewer Python moving parts, but the key enters the Unity process, tool calls still need local HTTP, and protocol/version handling is duplicated.

**C. Ephemeral token.** Backend mints a short-lived token, Unity connects directly.  
Trade-off: good long-term security model, but extra token endpoint and still duplicates tool handling. Not worth it for v1.

### 4.2 Initiative source

**A. Conversation/time signals first, screen signals only when screen viewing is already on (chosen).** The loop uses last interaction time, unfinished assistant question, daily-life context, optional last screen frame, and user presence. No new capture.  
Trade-off: less “desktop awareness” than MYRAA; safe and shippable.

**B. Continuous desktop observer.** Poll active window, idle time, downloads, disk.  
Trade-off: closer to MYRAA, but a new telemetry surface and more privacy work. Deferred.

**C. Screen-only reactions.** Reuse existing `screen_reaction`.  
Trade-off: no new value; Sakura already has it.

### 4.3 API hub

**A. Curated declarative adapters (chosen).** A local JSON catalogue of no-key, read-only HTTPS APIs; adapters declare method, URL template, parameters, output mapping, and a fixture. Health checks call the real endpoint with a short timeout.  
Trade-off: limited catalogue, but verifiable and safe.

**B. Import public-apis automatically.** Crawl a catalogue and generate adapters.  
Trade-off: volume without verification, auth complexity, and SSRF risk. Rejected.

**C. One-off hardcoded tools.** Add weather/currency as bespoke Python functions.  
Trade-off: simple, but no searchable catalogue and no health signal.

### 4.4 Typed memory

**A. Extend the existing `MemoryStore` with a nullable `category` column and expose ledger routes (chosen).** Manual entries are written as `User-provided`, confidence 1.0; categories are a view over the same ledger.  
Trade-off: one migration; no duplicate store, and existing retrieval/decay/supersede keep working.

**B. New typed-memory JSON store.**  
Trade-off: simple schema, but it forks memory, breaks retrieval, and creates two sources of truth.

**C. Store category in `classification` only.**  
Trade-off: no migration, but categories become free text and cannot be filtered reliably.

## 5. Design

### 5.1 Gemini Live voice

**Backend**

- New `live_voice.py` owns the Gemini Live session and protocol.
- Route: `GET /api/live/status` (configured, model, active sessions, last error).
- WebSocket: `/ws/live` on the same FastAPI app, authenticated with the existing desktop token in the `X-Sakura-Desktop` header and a local `Origin`. Reject missing/invalid token before accepting.
- Python connects to:
  `wss://generativelanguage.googleapis.com/ws/google.ai.generativelanguage.v1beta.GenerativeService.BidiGenerateContent?key=...`
- Setup uses the configured live model. **The backend setting `gemini_live_model` is the only authority**; Unity sends no model name. Default is `gemini-3.1-flash-live-preview`; if the key does not offer it, `/api/live/status` reports the model list/setup error and the user can enter another Live model in Settings. `responseModalities: ["AUDIO"]`, a prebuilt voice, the current persona/system instruction, current conversation mode, and a small tool list.
- **Voice parity with MYRAA:** `gemini_live_voice` defaults to `Aoede`, the exact voice MYRAA uses. `gemini_live_language` defaults to `auto`: follow the app’s selected speech language, so a Hindi voice selection makes Live reply in Hindi/Hinglish while the same Aoede timbre is kept. For Hindi, send `speechConfig.languageCode = "hi-IN"`; for Hinglish, `hi-IN`; for English, `en-IN`. If the API rejects the language code, omit it and let the Hindi system instruction drive the reply, but keep the voice name.
- The system instruction is built by `llm.live_instruction()` so name, mode, language, and existing memory context stay consistent with text chat. No duplicate persona file.
- Tools in v1:
  - `changeTheme(color)` — writes the existing `ui_theme` setting and emits a `theme` control message so Unity immediately calls `SakuraStudio.ApplyTheme`. A settings write alone does not repaint the live UI.
  - `rememberFact(text, category)` — writes a `User-provided` memory record. If long-term memory is off, it returns an explicit refusal and does not quietly discard the fact.
  - `getCurrentTime()` — local clock.
  - `lookAtScreen()` — only when the bridge’s `screen_enabled` is true; reuses the existing desktop capture path, never starts capture. A Live `toolResponse` is text-only, so the screenshot is sent separately as a `realtimeInput` image/JPEG chunk after the text acknowledgement.
- Tool calls are executed by Python, not Unity. Tool results return as `toolResponse`. No tool may bypass the existing approval policy; the v1 list is deliberately non-destructive.
- `inputTranscription` and `outputTranscription` are forwarded to Unity for display. On `turnComplete`, the final user/model text is appended to `llm.history` through `llm.remember_exchange` so text chat and initiative see the same conversation. Partial transcripts are display-only.
- `interrupted` clears Unity playback and is forwarded as a control message.
- Upstream frames may be JSON or binary; the backend handles both. It applies a 20-second connect/setup timeout and a 15-second “no `start` from Unity” timeout. Session close/`goAway` sends a final `closed` message with a reason. No automatic infinite reconnect; Unity offers “Reconnect”.

**Unity**

- New `SakuraLiveVoice.cs`; `SakuraVoice` remains the existing STT/TTS path.
- `SakuraVoice` gets an explicit `SuspendForLive()` / `ResumeAfterLive()` pair. `SuspendForLive` sets a live-suspend flag, stops the wake/listen loop, closes its `Microphone` clip, and prevents `Update`/mode/TTS events from re-opening the device. `ResumeAfterLive` restores only the previous listening state. This is required because `SakuraVoice` otherwise re-arms from its own events and would fight Live for the microphone.
- `ClientWebSocket` (`System.Net.WebSockets`) with the backend token; no new package.
- Mic: reuse the selected `Microphone.devices` entry and 16 kHz mono capture. Convert float samples to little-endian Int16 and base64 at ~100 ms cadence. Do not use the existing SpeechGate/VAD; Gemini Live owns turn detection.
- Playback: a dedicated `SakuraLiveAudio` filter reads a float queue in `OnAudioFilterRead`, resamples 24 kHz to the output rate, and clears immediately on `interrupted`.
- UI: a small mode switch in Voice & speech: `Push to talk` / `Live conversation`. Live mode shows “Connecting / Listening / Speaking / Reconnecting”, live transcripts, and a Stop button. Starting Live stops the existing listening and TTS playback; leaving Live restores the previous mode.
- Echo: while Sakura is speaking, keep sending mic audio (for barge-in), but suppress the local TTS path. If echo is audible, the existing selected microphone and output device are the first thing to adjust; no automatic self-hearing filter in v1.
- Failure: if the backend has no key or the model rejects the setup, show the exact backend error and fall back to normal push-to-talk. Never silently switch.

### 5.2 Initiative layer

**Backend**

- New `initiative.py`, owned by the app lifespan, one thread or asyncio task.
- Config (settings, all additive):
  - `initiative_enabled` = false.
  - `initiative_cooldown_minutes` = 10 (min 2, max 120).
  - `initiative_quiet_hours` = `"22:00-08:00"`.
  - `initiative_screen_reactions` = false (requires screen viewing already on).
- Tick every 60 seconds. Candidate is considered only when:
  - enabled and not paused;
  - not in a game (`game_detection` / existing game state);
  - no active chat, speech, or tool run;
  - cooldown elapsed;
  - local time outside quiet hours;
  - user has been idle for at least 5 minutes;
  - at least one signal exists: an unanswered assistant question from the last turn, a change in the last screen frame, or a time-of-day/daily-life cue.
- Generation uses the existing model through a new `llm.initiative_candidate(context)` with a strict JSON result: `{ "speak": bool, "text": str, "reason": str }`. If the model is unavailable, no initiative. If `speak` is false, no event.
- Output: `/api/initiative/pending` (Unity polls) returns at most one unread event with an id, text, created_at, and reason. `/api/initiative/ack` marks it delivered. `/api/initiative/status` gives enabled/cooldown/last decision/pause_until for the UI. `POST /api/initiative/pause` accepts `{until: "tomorrow"|ISO timestamp|null}` and `POST /api/initiative/resume` clears it; the generic settings POST cannot express a timed pause.
- Limits: max one spoken event per cooldown; max 3 per hour; no repeat of the same normalized text within 6 hours; never during an active agent task; no tool calls.
- Privacy: no new capture. The screen cue uses the Unity heartbeat’s `frame_hash`, and only when the heartbeat also says `screen_enabled` and `screen_reactions` are already true. The backend receives only the hash, not a new screenshot stream, in v1. Without a heartbeat, screen-based initiative never fires.
- Persistence: `desktop-profile/initiative.json` holds last-spoken time, recent normalized texts, and pause state. Atomic write.

**Unity**

- Send a heartbeat to `POST /api/unity/presence` every 15 seconds and on state changes: `{mode, busy, speaking, listening, typing, game_active, screen_enabled, screen_reactions, last_user_at, frame_hash}`. The bridge stores it on `app.state.unity_presence` for `initiative.py`; the current Unity lifecycle closure is not importable by a separate module.
- Poll `/api/initiative/pending` every 5 seconds while Companion is active and not busy.
- If a new event arrives: show it as a normal Sakura reply, speak it through the existing TTS path, and mark it acknowledged. Do not steal focus, open a panel, or change the avatar mode.
- Settings: add “Let Sakura start a quiet comment” toggle, cooldown slider, quiet-hours field, and a “Pause until tomorrow” button under Memory & privacy → Presence. Default off.
- If the user is typing, in a menu, in a game, or speaking, discard the event instead of queuing it.

### 5.3 API hub

**Backend**

- New `api_hub.py` and `api_hub/catalog.json`.
- Unity-facing routes, under the existing `/api/agent` guard and `X-Sakura-Agent` token because the panel lives in the Agent workspace:
  - `GET /api/agent/api-hub/catalog` — cards + health.
  - `POST /api/agent/api-hub/check` — `{id}`; rate-limited health check.
  - `GET /api/agent/api-hub/status` — last error/version.
- Catalogue entries are declarative:
  `id, name, provider, capability, method, url, params, output, auth, verified_at, notes`.
- v1 catalogue (all no-key, read-only, HTTPS):
  - Open-Meteo current weather.
  - Frankfurter exchange rate.
  - REST Countries country lookup.
  - WorldTimeAPI time zone.
  - Launch Library upcoming launches.
- Health check: one real request with a 5-second connect/read timeout, schema check against the adapter’s output keys, and a stored `healthy/last_checked/error`. Cached for 15 minutes; no background polling.
- Tool additions in `agent_runtime.catalog()`:
  - `api_hub.search(query)` — search id/name/capability.
  - `api_hub.check(id)` — health check.
  - `api_hub.call(id, params)` — only read-only GET adapters; parameters are validated against the declared schema; output is projected through the declared mapping.
- URL policy: only the exact catalogue URL template; no user-supplied host. Path parameters are strict per-field regexes (`[A-Za-z][A-Za-z .'-]{0,60}` for country/name, `[A-Za-z0-9_+/-]{1,80}` for timezone), percent-encoded as one segment, and rejected on `/`, `\`, `?`, `#`, `..`, control characters, or any substitution that changes the template’s host or path shape. Reuse `agent_web`’s public-address and redirect protections. No credentials, no POST in v1.
- Output mapping: a missing key yields `null`, not a guessed value; declared numeric/boolean fields are coerced only when unambiguous, otherwise the adapter returns the raw value plus a mapping warning. `Copy example` uses the catalogue’s `example` params.
- No auto-run: these are network reads, so they follow the current Agent approval policy unless the user explicitly adds a read-only allowance later.

**Unity**

- Add `API Hub` to the Agent panel navigation.
- List catalogue entries with capability, auth (`No key`), health state, last checked, and a “Check” button.
- Show the declared parameters and a “Copy example” action. Do not build a generic JSON editor in v1.
- A failed check shows the provider’s error, not a green badge.

### 5.4 Typed memory

**Backend**

- Extend `memory_vectors.py` end-to-end, not just the table:
  - `category TEXT` nullable, with `_migrate` adding it safely.
  - Allowed values: `identity`, `preference`, `goal`, `project`, `relationship`, `milestone`, `behaviour`, `other`; NULL means legacy/uncategorised.
  - `sanitize_memory_record()` must preserve `category`; `_rows()`, `_store_record()` insert and exact-text update, `supersede()`, `search()`, and `recent()` must all carry it. Updating a duplicate keeps the newest explicit category rather than silently writing NULL.
  - `remember()` keeps its existing bool contract; add `remember_manual()` returning `{ok, id, added}` so the UI can show the new row immediately. Exact-text duplicates return the existing id and update classification/confidence/category.
  - Manual records use `classification='User-provided'`, `confidence=1.0`, `method='Manual entry'`.
  - Add `forget_id(id)` that deletes the row plus its supersede chain and dependent entity/retired rows, reusing the current `forget()` cleanup. `forget(words)` stays for chat commands.
- Routes use the **desktop-token namespace** because the Memory & privacy panel is Companion UI, not Agent UI:
  - `GET /api/long-term-memory/ledger?category=&limit=` — live records only, with id/text/category/classification/confidence/sources/observed_at/superseded_by.
  - `POST /api/long-term-memory/ledger` — `{text, category}`; validates length, refuses credentials via existing sanitizer, writes manual record.
  - `POST /api/long-term-memory/ledger/{id}/correct` — `{text, category}`; uses existing `supersede`, keeps the old row as evidence.
  - `DELETE /api/long-term-memory/ledger/{id}` — `forget_id`.
  - These sit beside the existing `/api/long-term-memory` routes and use the same local-origin guard. The Agent API Hub routes stay under `X-Sakura-Agent`.
- If long-term memory is off, the routes return `enabled:false` and do not create a database.
- Existing conversation memory and the workbench are unchanged; categories are metadata, not a replacement.

**Unity**

- Extend Memory & privacy with “Remembered facts”:
  - category filter chips (All, Identity, Preferences, Goals, Projects, Relationships, Milestones, Behaviour, Other, Uncategorised);
  - list of live records with text, category, confidence, age, and source label;
  - Add fact (text + category), Correct, Forget;
  - “Turn on long-term memory” link when disabled.
- Use the existing UI Toolkit list/card styles; no new panel.
- Do not show superseded rows by default; add a “Show corrections” toggle later if needed.
- Manual entries are visible immediately after the POST response, without a full app restart.

## 6. Data and protocol details

### Live WebSocket messages

Unity → backend:

```json
{"type":"start"}
{"type":"audio","data":"<base64 int16le pcm>","rate":16000}
{"type":"stop"}
```

Backend → Unity:

```json
{"type":"ready","model":"..."}
{"type":"audio","data":"<base64 int16le pcm>","rate":24000}
{"type":"input_transcript","text":"..."}
{"type":"output_transcript","text":"..."}
{"type":"interrupted"}
{"type":"theme","value":"light|dark|system"}
{"type":"tool","name":"rememberFact","status":"running|done|error"}
{"type":"error","message":"..."}
{"type":"closed","reason":"..."}
```

The backend accepts only `start`, `audio`, `stop`. Audio frames are capped (e.g. 256 KB base64) and dropped with an error if oversized. Send/receive tasks are separate; the backend never blocks the local event loop on a slow Unity client.

### Unity presence heartbeat

```json
{"mode":"Companion","busy":false,"speaking":false,"listening":true,"typing":false,"game_active":false,"screen_enabled":true,"screen_reactions":false,"last_user_at":1790000000,"frame_hash":"..."}
```

### Initiative event

```json
{"id":"...","text":"...","reason":"...","created_at":1790000000}
```

### API catalogue entry

```json
{
  "id":"weather.open-meteo.current",
  "name":"Open-Meteo current weather",
  "provider":"Open-Meteo",
  "capability":"weather.current",
  "method":"GET",
  "url":"https://api.open-meteo.com/v1/forecast",
  "params":{"latitude":"number","longitude":"number","current":"string"},
  "output":{"temperatureC":".current.temperature_2m","windKmh":".current.wind_speed_10m"},
  "auth":"none",
  "verified_at":"2026-11-16"
}
```

## 7. Security and privacy

- Gemini key never leaves Python. Unity logs only session state and transcripts, never the key or raw auth headers.
- `/ws/live` validates the same desktop token and Origin as the HTTP bridge before accepting. Reject cross-origin.
- Live tools are allow-listed and non-destructive in v1. `lookAtScreen` refuses when screen viewing is off.
- Initiative is opt-in, quiet by default, rate-limited, and cannot call tools or start capture. It reads the Unity heartbeat and refuses to speak when `busy`, `speaking`, `typing`, or `game_active` is true.
- API hub only calls exact HTTPS catalogue templates; no user URL, no loopback/private addresses, no credentials, no writes.
- Manual memory entries pass the existing credential redaction/sanitizer. Corrections preserve the old row; forgetting removes it from live retrieval.
- No new analytics or telemetry.

## 8. Failure handling

- **No `websockets` in the runtime:** `/api/live/status` reports unavailable; Unity shows “Live voice is not installed in this build” and keeps push-to-talk. Packaging must include it in the embedded runtime; the test suite asserts its presence.
- **Invalid/model-unavailable Live model:** backend returns a setup error; Unity shows it and does not retry in a loop.
- **Network drop:** close the session, show Reconnecting once, then require a manual Retry after 10 seconds.
- **No mic/permission:** no session start; show the same guidance as the existing voice path. `SakuraVoice` remains suspended until Live stops, even if Live fails during setup.
- **Unity never sends `start`:** backend closes the upstream socket after 15 seconds instead of leaving a Gemini session open.
- **Memory disabled:** ledger routes return disabled; Unity shows the enable link instead of an empty list.
- **API provider down:** health badge red with the provider error; the tool returns the error to the model as data, not a fabricated answer.
- **Initiative model failure:** silently skip that tick; do not speak a canned line.

## 9. Testing and acceptance

### Automated

- Python:
  - memory migration adds `category` without losing rows; insert/duplicate/update/supersede all preserve it; manual/correct/forget_id round-trip; credentials refused.
  - API hub rejects non-catalogue URLs, unsafe path params, private addresses, and writes; parses a fixture; health check timeout; missing output keys become `null`.
  - initiative decisions: disabled, quiet hours, game, busy, typing, cooldown, duplicate, missing heartbeat, and model-refusal paths; pause/resume.
  - Live setup message shape, JSON **and binary** upstream frames, audio frame caps, no-start timeout; unauthorized WebSocket rejected; embedded runtime contains `websockets`.
- Unity EditMode:
  - category filter and add/correct/forget request mapping;
  - API hub health badge states;
  - initiative poll respects busy/game/typing;
  - Live state machine: start → ready → audio → interrupted → stop.
- Build both Windows editions in batchmode.

### Manual/headless evidence

- Short live conversation: speak, receive audio, interrupt mid-reply, transcript updates, stop.
- Memory: add a fact, see it in Unity, correct it, forget it, confirm retrieval no longer returns it.
- API Hub: check a healthy and a failing provider; call weather through the Agent and see a sourced answer.
- Initiative: enable, wait for cooldown with a question left open, confirm exactly one comment; confirm silence during a game and while typing.

## 10. Rollout order

1. **Gemini Live** — the user’s priority: a continuous spoken conversation first. `rememberFact` can use the existing memory writer until typed memory lands.
2. **Typed memory** — backs the Live fact ledger and the Unity list.
3. **API Hub** — independent backend + Agent page.
4. **Initiative** — last; uses Live/voice and memory but must be stable before it speaks unprompted.

This is the user’s requested order, not the earlier dependency order. All four are delivered before other work.

## 11. Decisions left to the builder

- Exact Gemini Live model default if `gemini-3.1-flash-live-preview` is unavailable on the user’s key; fall back to the documented Live model and surface the error.
- Exact PCM buffering size and resampling quality; prefer a simple linear resampler and a 200 ms queue target.
- Exact wording/placement of the Unity Live controls inside Voice & speech.
- Whether to show “Show corrections” in v1; default is no.
- Exact curated API list if one provider is dead at implementation time; replace it with another no-key read-only provider rather than shipping a broken card.
- The Live model default is a setting, not a code constant; the UI must be able to change it without a rebuild.
