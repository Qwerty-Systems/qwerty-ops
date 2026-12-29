# Changelog

## 2.0 - Local AI agent team

**Added**
- Agent runtime: six specialised agents (Kin, Hands, Eyes, Ledger, Builder, Pulse), multi-step tool loop,
  native tool calling with an automatic JSON-protocol fallback, self-correction, loop breaking, step/time
  budgets, model cascade (Fast -> Brain -> optional Escalation), per-channel history.
- Model roles (Fast, Brain, Vision, Coder, Embeddings, Escalation) and a catalog of ~40 lightweight local
  models with RAM-fit estimates and hardware presets; Ollama admin (list, pull with progress, delete, warm,
  unload).
- No-model "fast intents" for plain commands; tiny-model router.
- Markdown memory (`SOUL.md`, `USER.md`, `MEMORY.md`, daily logs) with semantic recall and keyword fallback.
- Heartbeat scheduler: interval, daily, once (reminders), startup, gesture, person-arrived, file-drop triggers.
- Approvals with autonomy levels, a global approval bar, **gesture approvals** (right hand = yes, left hand = no),
  audit log, sandboxed files, guarded web fetch, untrusted-data labelling.
- Vision: `kinect_describe_scene` and `windows_describe_screen` through a local vision model.
- Local voice: hands-free wake word + Whisper client, VAD, Piper TTS; `VoiceMode` microphone arbitration.
- New **AI Agent** page (Chat, Models, Memory, Schedule, Safety); `AskAgent` automation action;
  `agent_ask` MCP tool and `POST /api/agent/ask` webhook.
- `scripts/setup-local-ai.ps1`, docs (`AGENT.md`, `LOCAL_AI.md`), test harness with a mock Ollama server.

**Fixed / hardened**
- MCP: advertised empty input schemas; mishandled notifications; sent `Access-Control-Allow-Origin: *`
  (any web page could call tools); now Origin/Host checks, bearer token for acting tools, approvals, `isError`.
- `run_sql_query`: "starts with select" allowed stacked statements; now one read-only SELECT on a read-only
  connection (`SqlGuard`, `Database.RunReadOnlyQuery`).
- The voice page's "AI fallback" could never fire (the SAPI grammar only contains configured phrases).
- API keys were stored in plain text; now DPAPI-encrypted. `AppConfig` is thread-safe and saves atomically.
- `MiniJson`: lenient parsing of sloppy model output, a real serializer (the old hand-built JSON broke on
  control characters), numeric getters accept any boxed number.
- Whisper uploads use strictly quoted multipart headers (whisper.cpp's server rejects .NET's default).
- `Database`/MCP/agent code can no longer write to the database through the AI path.

**Changed**
- `AiAssistant` is now a thin front for `AgentService` (same API).
- Default Ollama presets updated (`qwen3:1.7b`, `hermes3:3b`); LM Studio and llama.cpp presets added.

**Needs your eyes (not verifiable in the authoring environment)**
- Everything that requires Windows, WPF, the Kinect SDK or hardware: see README "Verification".
