# AI assistant, Windows/Chrome tooling and MCP control

Kinect Suite can drive the PC and the browser from a language model - locally (Ollama) or through any hosted
or self-hosted **OpenAI-compatible** endpoint (OpenRouter, 9router, LM Studio, llama.cpp's server, vLLM, ...).
Since v2 the assistant is a small **team of agents** with memory, a scheduler and approvals - read
[AGENT.md](AGENT.md) for the design and [LOCAL_AI.md](LOCAL_AI.md) for installing the small local models,
Whisper and Piper. This page covers the tools and the integration points.

## 1. Pick a model

Two ways, same result:

* **AI Agent → Models**: choose a hardware profile (Lean / Balanced / Strong), download the models with a
  progress bar, and assign which model plays which role (Fast, Brain, Vision, Coder, Embeddings, Escalation).
* **Integrations → AI assistant**: the original *base URL + model + optional key* form (this sets the Brain).

| Provider preset | Base URL | Model | Notes |
|---|---|---|---|
| Ollama (local) | `http://127.0.0.1:11434/v1` | `qwen3:1.7b` | Offline. |
| Ollama + Hermes (local) | `http://127.0.0.1:11434/v1` | `hermes3:3b` | Strong at structured/JSON tool use. |
| LM Studio (local) | `http://127.0.0.1:1234/v1` | the loaded model's id | Start LM Studio's server. |
| llama.cpp server (local) | `http://127.0.0.1:8080/v1` | `local` | Start with `--jinja` for native tool calling. |
| OpenRouter | `https://openrouter.ai/api/v1` | e.g. `nousresearch/hermes-3-llama-3.1-8b` | Needs a key. Good as the optional *Escalation* role. |
| 9Router / gateway | your gateway URL + `/v1` | whatever it serves | Key if the gateway wants one. |
| Custom | any `/v1` endpoint | any | vLLM, a company gateway, ... |

API keys are stored encrypted (Windows DPAPI), not as plain text in `config.ini`. Existing plain keys keep
working and are encrypted the next time you save.

## 2. Talking to it

* **AI Agent → Chat**: type, or pick a specific agent. The trace shows every model call, tool call and approval.
* **Voice Control → hands-free assistant** (needs a local Whisper server): free-form speech with a wake word.
  Your configured phrases get first refusal; everything else goes to the agent team.
* **Voice Control → "Send unmatched phrases to the AI assistant"** applies to phrases typed into the test box.
  (The SAPI phrase engine only ever recognises the phrases you configured, so it cannot deliver free-form
  speech - that is what the hands-free mode is for.)
* **Automation rules**: the new `AskAgent` action - e.g. *on gesture Jump → "tell me my best Fruit Ninja score"*.
* **MCP / webhook** (below).

## 3. Tools

Defined once (`AiTool` with a typed JSON schema and a risk level), used by the agents, the MCP server and the
voice pipeline alike.

**Windows** - `windows_list`, `windows_focus`, `windows_open_app`, `windows_open_url`, `windows_type_text`
(Unicode-safe `SendInput`), `windows_send_keys` (`"ctrl+shift+esc"`), `windows_media` (volume/mute/play/next),
`windows_screenshot`, `windows_describe_screen` (screenshot → local vision model).

**Chrome** - `chrome_launch`, `chrome_tabs`, `chrome_read_page`, `chrome_open`, `chrome_close`,
`chrome_navigate`, `chrome_run_js`. Implemented directly against the **DevTools Protocol** - no extension and no
driver. `chrome_launch` starts its own Chrome with `--remote-debugging-port=9222` and a dedicated profile in
`%TEMP%\KinectSuiteChromeProfile`, because an already-running Chrome cannot be given a debug port. To use your
own browser start it as `chrome.exe --remote-debugging-port=9222 --user-data-dir=C:\some\profile`.

**Kinect** - `kinect_status`, `kinect_skeleton`, `kinect_gestures`, `kinect_tilt`, `kinect_describe_scene`.

**Data** - `achievements_summary`, `leaderboard`, `data_games`, `data_tables`, `data_query` (one read-only SELECT).

**Hardware** - `tv_command` (LG webOS), `mqtt_publish`, `serial_command` (Arduino servo/LED/PWM).

**Agent** - `memory_remember/recall/forget`, `schedule_add/list/remove`, `calculator`, `time_now`,
`agent_delegate`, `http_get` (allow-listed), `file_list/read/write` (sandbox), `app_navigate`, `speak`, `app_status`.

## 4. MCP and the webhook

`POST http://localhost:8789/mcp` (JSON-RPC 2.0; start it on the Integrations page). Changes in v2:

* `tools/list` returns **real input schemas** and read-only/destructive annotations (the old server advertised
  an empty `{"type":"object"}`, so clients could not see any arguments); old tool names still work as aliases.
* Notifications get `202` with no body; `ping`; tool failures come back as `isError` results.
* **Security.** The old endpoint answered `Access-Control-Allow-Origin: *` and executed any POST, so any web
  page you opened could have called a tool. Now: no CORS headers; requests with a non-local `Origin` or `Host`
  are refused; every tool that is not read-only needs `Authorization: Bearer <token>` (token on **AI Agent →
  Safety**); control tools stay off until you tick the master switch; and they pass the same on-screen approval
  policy as the agent. `run_sql_query` is now a single read-only `SELECT` on a read-only connection (the old
  "starts with select" check allowed `SELECT 1; DROP TABLE ...`).
* `agent_ask {task}` hands a request to the local agent team; `POST /api/agent/ask {"task":"..."}` with the
  same bearer token is the equivalent webhook (unattended: anything needing approval is refused).

## 5. What was verified

See the "Tests" section of [AGENT.md](AGENT.md): the agent runtime, MCP protocol logic, SQL guard, memory,
scheduler, VAD, wake word and the Whisper/Ollama clients are exercised by `tests/run-harness.sh` against a mock
Ollama server. **Not** exercised automatically: anything that needs Windows, the Kinect SDK, WPF, a real model,
a real Whisper/Piper install or a microphone - including `windows_*` input injection, the `waveIn` capture
path, JPEG capture from the colour camera, and the new XAML pages beyond the static consistency check.
Treat those as "written carefully, reviewed, not yet run on hardware".

## 6. Troubleshooting

| Symptom | Cause |
|---|---|
| `404 ... model not found` | The model isn't pulled: `ollama list`, then `ollama pull <model>` (or AI Agent → Models). |
| Connection refused on 11434 | Ollama isn't running (`ollama serve`). |
| `chrome ... nothing is listening on port 9222` | Start Chrome with the debug port, or call `chrome_launch` first. |
| "control tools are switched off" | Tick *Allow Windows/Chrome/hardware control tools* (AI Agent → Safety). |
| MCP tool says "needs authentication" | Send `Authorization: Bearer <token>` (AI Agent → Safety → token). |
| Approval bar appears and nothing happens | Click *Approve* or raise your **right hand**; unanswered requests are denied after the timeout. |
| Replies are slow | Local models on CPU are; use the Lean profile or a smaller Brain, and keep thinking off. |
