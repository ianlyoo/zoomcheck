# Optional vision module: camera status check

[한국어](vision.ko.md) · [README](../README.md)

**Status:** off by default · experimental · clean-room re-implementation · tested on synthetic frames only · accuracy not measured.

The vision module helps one operator watch a large Zoom class. While it is on, ZoomCheck takes a still frame every few seconds from the Zoom gallery on the operator's own screen, or from a folder of images. A vision model you choose reads each tile's name label and says what is visible: a person, an empty seat, a camera that is off, or "can't tell". Names are matched to the roster with the same matcher the attendance board uses. When a state lasts, ZoomCheck drafts a short reminder. By default it only records what it would have sent.

## What it never does

- **No face recognition.** Identity comes only from the printed name label on the tile, matched against your roster. The model is told not to identify or describe anyone from their face.
- **No emotion, attention, drowsiness or gaze.** The shipped states are observable presence states only. See [Why only these states](#why-only-these-states).
- **No stored frames.** A frame lives in memory, is scaled down, goes to the model, and is zeroed as soon as the model answers. There is no option to save frames.
- **No Zoom automation.** The screen source only copies pixels. It never clicks, types, focuses or moves Zoom windows.
- **No attendance changes.** The module reads the roster and writes only its own audit table. Results are AI estimates for a person to confirm.
- **No default model and no stored key.** Nothing is sent anywhere until the operator picks an endpoint and opts in for the meeting. Keys come only from environment variables.
- **No automatic private messages.** The Zoom Apps chat API (`sendMessageToChat`) has no recipient field, so automatic messages can only go to the whole meeting chat, and they never name anyone. Person-by-person reminders are drafts the operator pastes.

## Provenance

This module is a clean-room re-implementation of a separate tool the maintainer built with Jev and used in production during a national medical society's mandatory online training. That tool's source code stays with the organisation, and none of it is in this repository. This version has been tested only on synthetic frames, and its accuracy has not been measured.

## How it works

```mermaid
flowchart LR
  S1[Image folder] --> F
  S2[Operator's screen region<br/>Windows, scaled to ≤1280 px] --> F
  F[Frame in memory] -->|image only| R[Reader<br/>OpenAI-compatible<br/>/chat/completions]
  R -->|name label + state| C{Classifier}
  C -->|same model| M
  C -->|image + label text| J[Jev or another<br/>System One model<br/>/systemone]
  J -->|state + probability| M
  F -.zeroed after reply.-> X((discarded))
  M[Roster matcher<br/>on this PC] --> P[Policy<br/>debounce · cooldown · caps<br/>grace · pause · confidence]
  P --> D{Mode}
  D -->|dry-run| A[(Audit log<br/>SQLite, append-only)]
  D -->|queue| Q[Drafts the operator<br/>copies into Zoom] --> A
  D -->|live| Z[One non-naming message<br/>to the meeting chat<br/>via the Zoom App companion] --> A
```

Each sample runs these steps in order:

1. **Capture.** The frame comes from the image folder (files in name order, looping) or from the screen rectangle you set (Windows GDI copy, scaled down to at most 1280 px wide, encoded as PNG in memory).
2. **Read.** The frame goes to the reader endpoint as a `data:` URI. The reply must be JSON: `{"tiles":[{"row","column","name","state","confidence"}]}`. A reply that does not parse fails the whole frame. An unknown state, or a missing or out-of-range confidence, becomes `unreadable`.
3. **Classify (optional).** With the Jev classifier, each tile becomes one typed `choice` question: the tile's position and label text, with the configured states as choices. Jev returns a choice and a probability for each tile.
4. **Discard.** The frame buffer is zeroed.
5. **Match.** Each label is matched locally through ZoomCheck's roster matcher: exact name, saved alias, or the safe Korean reordering (`영인 유` → `유영인`). Ambiguous, fuzzy or unmatched labels never lead to a message. If one person appears in two tiles, a confident "present" wins.
6. **Decide.** The policy below decides for each person.
7. **Dispatch and audit.** Every decision, and every held-back reminder with its reason, is written to the audit log.

**What leaves the PC:** only the frame image goes to the reader, plus the label text inside the questions when Jev classifies. Roster rows, emails, phone numbers and attendance records are never sent to a model.

## Model endpoints and presets

The operator picks one preset in the panel and can edit every field. None is applied by default.

| Preset | Reader (name labels) | Classifier (state) |
|---|---|---|
| `opencode-zen-jev` | `https://opencode.ai/inference/openai/v1` · `mimo-v2.6-flash-free` | Jev: `https://opencode.ai/inference/systemone/v1` · `jev-1.13-free` |
| `openai-compatible` | any OpenAI-compatible vision endpoint and model | the same model, in one call |
| `ollama-local` | `http://127.0.0.1:11434/v1` and a local vision model | the same model; frames never leave the PC |

**Jev** is a decision model on OpenCode Zen. Instead of writing text, it answers typed questions (yes/no, choice, score) with probabilities. That fits state classification well, but it cannot read a name, so a vision chat model reads the labels first. Plain `http` is accepted only for a model on this PC; any other host must use `https`. A host other than this PC needs a second acknowledgment before the session starts.

**API keys** are read only from environment variables, never from settings files or the dashboard, and never written to logs or the audit table:

```powershell
[Environment]::SetEnvironmentVariable("ZOOMCHECK_Vision__ApiKey", "YOUR_READER_KEY", "User")
# Optional: a separate key for the classifier host. Without it, the reader key is
# sent to the classifier only when both use the same host.
[Environment]::SetEnvironmentVariable("ZOOMCHECK_Vision__ClassifierApiKey", "YOUR_CLASSIFIER_KEY", "User")
```

Restart ZoomCheck after setting them. No key is needed for a model on this PC (`ollama-local`) or for the free OpenCode Zen models in `opencode-zen-jev`, which work anonymously within OpenCode's free usage limit; when that limit is reached, samples fail and every tile reads "can't tell" until it resets. Free model tiers may log inputs or use them for training. Check the provider's terms; for real participants, prefer a provider under contract or a local model.

**Live check (2026-11-27):** the [synthetic gallery](#synthetic-gallery) ran end to end against real models, with Gemini 3.8 Flash (Google's OpenAI-compatible endpoint) reading the labels and `jev-1.13-free` classifying. All twelve labels were read and eleven matched the roster; the device tile "iPad (2)" correctly stayed unmatched. Reminders were drafted for the camera-off and away tiles after two consistent samples. The Gemini free tier (the reader) returned HTTP 503 four times in two runs; each time every tile became "can't tell" and no reminder went out, as designed. Samples took 7–37 s. A later recorded run used `gemini-3-flash-preview` after Gemini 3.8 Flash's free daily quota (20 requests) ran out, at 5–7 s per sample. Keep the interval at 20 s or more on free tiers. This shows the request formats work; it is not an accuracy measurement.

## Using it

1. **Tell participants first.** Use the [notice template](#notice-template) in the course invitation and again at the start of the session.
2. Enter the meeting ID and upload the Excel roster as usual.
3. Open **Vision assist** in the dashboard and choose a source:
   - **Screen region (Windows):** put Zoom in gallery view on the screen where ZoomCheck runs, enter the rectangle in screen pixels (x, y, width, height) or leave all four empty for the whole main screen, and press **Preview** to check it. The preview is shown once and not stored.
   - **Image folder:** PNG or JPEG files of 4 MB or less (export at 1280 px or less).
4. Pick a preset or enter an endpoint. Confirm that participants were told. If a model host is not this PC, acknowledge that frames go to that host.
5. Start in **Dry run** and watch the **Log** tab. Switch to **Operator queue** to get one draft per person with a copy button. Use **Live broadcast** only after turning on its own confirmation, with the ZoomCheck Zoom App paired and `sendMessageToChat` enabled in its Marketplace configuration.
6. **Pause** during breaks: no frames are captured while paused. **Turn off** at the end.

Only tiles visible in the captured region are checked. With more participants than one gallery page shows, page through the gallery in Zoom yourself; ZoomCheck does not page Zoom for you.

## Settings file

Policy, states and the log's retention period live in **`%LOCALAPPDATA%\ZoomCheck\config\vision.json`**. Create the file if it does not exist. It holds only the vision settings, survives updates, and wins over environment variables. Restart ZoomCheck after editing it. If the file is not valid JSON or a state is invalid, the panel shows the problem and no session starts until it is fixed. API keys never go in this file.

```json
{
  "AuditRetentionDays": 30,
  "Policy": { "CooldownMinutes": 10, "MinConfidence": 0.7 }
}
```

## Policy

| Rule | Default | Key in `vision.json` |
|---|---|---|
| A state must be seen in consecutive samples before any reminder | 2 samples | `Policy.DebounceSamples` |
| Gap between reminders to one person for the same reason | 10 min | `Policy.CooldownMinutes` |
| Reminders per person per session, then "needs a human" | 3 | `Policy.MaxPerParticipant` |
| Reminders across everyone per rolling minute | 6 | `Policy.GlobalPerMinute` |
| No reminder right after a person first appears | 120 s | `Policy.JoinGraceSeconds` |
| Model probability below this counts as "can't tell" | 0.7 | `Policy.MinConfidence` |
| Live broadcast: gap between two broadcasts for the same reason | 5 min | `Policy.BroadcastCooldownMinutes` |
| Log rows older than this are deleted | 30 days | `AuditRetentionDays` |

A model failure (timeout, HTTP error, malformed reply) marks everyone "can't tell" for that sample, which resets every streak, so a failure can never complete the two-sample rule. The sample interval is chosen per session (5–600 s, default 20 s).

## States and message templates

The shipped states are `present`, `away`, `camera_off` and `unreadable`. Only `away` and `camera_off` can lead to a reminder. **The shipped reminders are in Korean:**

| State | Draft for one person (Operator queue) | Meeting-wide message (Live broadcast) |
|---|---|---|
| `away` | {name}님, 지금 화면에 보이지 않아요. 수강 중이시면 화면 앞으로 와 주세요. | 화면에 보이지 않는 분은 출석 확인을 위해 화면 앞으로 와 주세요. |
| `camera_off` | {name}님, 카메라가 꺼져 있어요. 출석 확인을 위해 카메라를 켜 주세요. | 카메라가 꺼져 있는 분은 출석 확인을 위해 카메라를 켜 주세요. |

For another language, or other states, put a `Labels` list in `vision.json`. The list replaces the shipped set; `unreadable` is added automatically as the fallback. Each state has:

- `Id`: lowercase letters, digits and `_`.
- `Description`: what the model should see for this state. It is sent to the model.
- `Advisory`: `true` if this state may lead to a reminder.
- `PrivateTemplate`: the per-person draft; `{name}` becomes the roster name. Required when `Advisory` is `true`.
- `BroadcastTemplate`: the meeting-wide message for Live broadcast. It goes to everyone, so it may not contain `{name}`. Leave it empty to never broadcast this state.

English reminders, keeping the shipped descriptions:

```json
{
  "Labels": [
    { "Id": "present", "Description": "A person (head and shoulders or body) is visible in the video tile.", "Advisory": false },
    { "Id": "away", "Description": "Live video with no person in it: only an empty chair, desk, wall or room is visible.",
      "Advisory": true,
      "PrivateTemplate": "{name}, we can't see you on screen. If you are attending, please come back in front of the camera.",
      "BroadcastTemplate": "If you are not visible on screen, please come back in front of the camera for attendance." },
    { "Id": "camera_off", "Description": "No live video: the tile is a dark card showing only the participant's name, initials or a profile picture.",
      "Advisory": true,
      "PrivateTemplate": "{name}, your camera is off. Please turn it on for attendance.",
      "BroadcastTemplate": "If your camera is off, please turn it on for attendance." }
  ]
}
```

## Audit log

Every session start (with the operator's confirmation that participants were told), mode change, pause, sample, decision and operator action is a row in the `vision_audit` table of `%LOCALAPPDATA%\ZoomCheck\data\zoomcheck.db`. Each row holds the time, session, meeting, person, state, probability, rule, mode, message text, operator action, model ID and prompt version. It holds no images and no keys. Database triggers reject `UPDATE` and `DELETE`, so the application cannot rewrite history. The one exception is retention: rows older than `AuditRetentionDays` (default 30 days) are deleted automatically when ZoomCheck starts and once a day. Set it to the period you promise in your notice. The same database file holds rosters and attendance records, so do not delete the file to clear the vision log.

## Privacy and consent

- **The operator is responsible for notice and consent.** Screen capture does not show Zoom's recording indicator, so participants learn about the check only from you. Zoom's Terms of Service make the host responsible for laws on monitoring and recording meetings.
- **Korea.** Under the Personal Information Protection Act, video in which a person can be identified is personal information. Tell participants what is checked, why, how long records are kept, and that frames go to an outside AI provider, possibly overseas, if you use one. This is not legal advice; check with your organisation's privacy officer.
- **Keep the purpose narrow.** Use the check to support attendance in a course that already requires cameras on. Do not use it to grade people.

### Why only these states

Inferring emotions in education is prohibited in the EU by the AI Act, Article 5(1)(f) (Regulation (EU) 2024/1689, applicable since 2 February 2025). Zoom's Acceptable Use Guidelines also prohibit attempts to "infer a person's emotional state from their physical, physiological, or behavioral characteristics". The defaults therefore cover only what anyone can see: whether a person is in the frame and whether the camera is on.

### Notice template

Replace the blanks. If you change `AuditRetentionDays`, change the number of days to match.

> 이번 교육은 출석 확인을 위해 카메라를 켜고 참여하셔야 합니다. 운영자는 ZoomCheck의 카메라 상태 확인 기능으로 갤러리 화면을 약 20초마다 확인합니다. 확인하는 것은 화면에 보이는 이름표와 '화면에 사람이 있는지, 카메라가 켜져 있는지'뿐이며, 얼굴 인식이나 표정·집중도 판단은 하지 않습니다. 화면 이미지는 판정 직후 지우고 저장하지 않습니다. 판정에는 외부 AI 서비스(〇〇)를 사용하며, 이미지가 해외 서버에서 처리될 수 있습니다. 판정 기록(시각, 이름, 상태)은 운영자 PC에만 저장되며 30일이 지나면 자동으로 지워집니다. 카메라가 꺼져 있거나 화면에 보이지 않으면 안내 메시지를 받을 수 있습니다. 문의: 〇〇〇

> This course requires your camera to be on for attendance. The organiser uses ZoomCheck's camera status check to look at the gallery about every 20 seconds. It reads only the name label and whether a person is in the frame and the camera is on. It does not recognise faces or judge expressions or attention. Images are deleted right after each check and never stored. The check uses an outside AI service (___), and images may be processed on servers abroad. Check records (time, name, state) are stored only on the organiser's PC and deleted automatically after 30 days. If your camera is off or you are out of frame, you may receive a reminder. Contact: ___

## Synthetic gallery

`/vision-gallery.html` on the local dashboard draws a Zoom-like gallery of twelve fake participants, with a "Synthetic demo — fake names" caption: 김예린, 이도윤, 박수안, 최하람, 정민결, 강이든, 조서하, 윤태오, 장보미, 임재원, Alex Kim, and a device tile "iPad (2)" that should stay unmatched. `?frame=1` to `?frame=6` render a fixed scenario; without a parameter it plays through the frames. The same six frames are in `tests/fixtures/vision-gallery/` for folder-source demos. To try the whole flow with no real people, upload an Excel roster with the eleven names (one per row, in the name column your rosters use), then point the folder source at `tests/fixtures/vision-gallery/` or show the gallery full-screen and use the screen source.

## Limitations

- **Accuracy is not measured.** Tested on synthetic frames only.
- **Screen capture is experimental.** It needs a real Windows desktop check; until then, the image folder is the primary source. CI runs a GDI capture test on a Windows runner.
- **Live broadcast is unverified in a real meeting.** Whether Zoom shows a confirmation dialog when an app calls `sendMessageToChat` during a meeting has not been tested.
- **Zoom's own photo API is not used.** `takeParticipantPhoto` in the Zoom Apps SDK (host or co-host, fewer than 50 participants per call) could become a consented source later. It is not built.
- One session per ZoomCheck instance; only visible tiles are checked.

## Tests

- `tests/ZoomCheck.Vision.Tests`: reply parsing, policy (debounce, cooldown, caps, grace, pause, confidence, model failure), dispatch (dry-run, queue, live, broadcast cooldown and failure), model adapters against stub HTTP handlers, PNG encoding, folder and screen sources, key isolation, label validation, and sessions (frames zeroed, unmatched names, duplicate tiles, operator actions).
- `tests/ZoomCheck.Tests/VisionIntegrationTests.cs`: the real backend with a stub OpenAI-compatible and System One server on a loopback port: off by default, consent checks, dry-run end to end with attendance tables byte-for-byte unchanged, the Jev path, the queue, model failure, live mode, pause, stop, preview, the append-only table and its retention purge, invalid settings refusing start, and `vision.json` loading.
- `tests/vision-panel.test.cjs`: the dashboard panel.
