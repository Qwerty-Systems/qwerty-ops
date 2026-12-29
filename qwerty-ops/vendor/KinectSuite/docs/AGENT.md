# The agent runtime

A small team of local agents behind one `AgentService`. This page explains how it works and why it is built the
way it is; setup is in [LOCAL_AI.md](LOCAL_AI.md), the older single-assistant features in [AI.md](AI.md).

## The team

| Agent | Role (model) | Tools it can use | Job |
|---|---|---|---|
| **Kin** (chief) | Brain | memory, calculator, time, schedule, `agent_delegate`, guarded `http_get`, status | General questions; coordinates the others |
| **Hands** | Brain | windows_*, chrome_*, tv_command, mqtt_publish, serial_command, app_navigate, speak | Operates the PC, browser, TV, hardware |
| **Eyes** | Brain | kinect_* (status, skeleton, gestures, tilt), `kinect_describe_scene`, `windows_describe_screen` | Sees through the camera / the screen |
| **Ledger** | Brain | achievements_summary, leaderboard, data_games/tables/query (read-only SQL) | Scores, XP, fitness history |
| **Builder** | Coder | file_list/read/write in a sandbox folder | Writes small scripts and notes; cannot run anything |
| **Pulse** | Fast | app_status, kinect_status, time | Scheduled health checks; silent unless something is wrong |

Each agent sees only its own 4-12 tools. That is the main reason 1-4B models stay reliable.

## How a request is answered (cheapest first)

1. **Fast intents** - regexes for "volume up", "mute", "next track", "open notepad", "go to fitness",
   "what time is it", "how many people are here". These run a tool directly with **no model call at all**
   (still subject to approval).
2. **Routing** - keyword scoring picks a specialist; only if that is unclear and a dedicated Fast model is set
   does the tiny model pick one (`{"agent":"eyes"}` in JSON mode). Two domains in one sentence → the Chief.
3. **The loop** (`AgentRunner`) - ask the model; run the tool(s) it picks; feed results back; repeat until it
   answers. Native tool calling or a JSON text protocol, decided per model. A bad tool name or argument is
   returned to the model as an error so it can correct itself; identical repeated calls are cut off; every run
   has a step and time budget; a model that prints its tool call as text is still understood.
4. **Cascade** - if the Fast model errors or returns nothing it escalates to the Brain, then to the optional
   *Escalation* model (e.g. a hosted one, off by default).
5. History (four exchanges per channel), a daily log, and - when you tell it something lasting - memory.

Only one model run happens at a time (a gate), so two big models never load at once on a small machine.

## Memory: a folder of markdown

`%AppData%\KinectSuite\agent\`

| File | What it is |
|---|---|
| `SOUL.md` | Personality and standing rules, injected into every prompt. Edit freely. |
| `USER.md` | What it should know about you. |
| `MEMORY.md` | Facts it learned, one bullet each (`- [id] (date) text`). Add/edit/delete lines by hand. |
| `logs/yyyy-MM-dd.md` | A one-line-per-exchange diary of the day. |
| `jobs.json`, `audit.jsonl`, `workspace/` | Heartbeat jobs, the action log, the files sandbox. |

Recall is **semantic** when an embedding model is set (cosine similarity; vectors cached, re-computed if you
change the model) and falls back to **keyword matching** when not or when the embedder is down - so memory works
with nothing extra installed and gets smarter with a 50 MB model. The default *Nightly reflection* job can distil
the day's log into a few durable facts.

## The heartbeat

Jobs live in `jobs.json` and are edited on the **Schedule** tab: **Interval**, **Daily** (time + weekdays),
**Once** (reminders: "in 10 minutes"), **Startup**, **Gesture**, **PersonEntered** (someone steps in front of
the Kinect after a gap), **FileDrop** (a file lands in a folder). The agent can add reminders itself
(`schedule_add`). Quiet hours silence timed jobs. Jobs run **unattended**: anything that needs approval is refused.
Every shipped job is **off** until you enable it.

## Safety model

* **Risk levels** on every tool: *Read*, *Act* (reversible), *Sensitive* (types, sends keys, runs JavaScript,
  writes files, reaches the network, publishes to MQTT, captures the screen).
* **Autonomy** (Safety tab): *Ask* (everything that acts asks), *Balanced* (default: Sensitive asks), *Auto*
  (nothing asks - a dedicated machine only; switching to it shows a warning).
* **Approvals** appear as a bar on every page. Answer with the buttons **or your body: raise your right hand
  (or push forward) to approve, your left hand (or swipe left) to deny**. A 1.5 s settle time prevents accidents;
  unanswered requests are denied after a timeout. Unattended runs and remote callers cannot self-approve.
* **Master switch** *Allow Windows/Chrome/hardware control tools* (off by default) removes those tools entirely.
* **Untrusted data**: output from the web, files, window titles and SQL rows is labelled as data in the prompt.
* **Sandboxes**: file tools only touch the `workspace` folder (path traversal refused, executable/script types
  refused, the app will not launch anything from it); `http_get` is off until you allow-list hosts and `*` never
  reaches localhost or the LAN; SQL is one read-only `SELECT` on a read-only connection.
* **Audit log**: every action, denial and refusal, with secrets masked (Safety tab, `audit.jsonl`).
* **API keys** and the local token are stored encrypted with Windows DPAPI.

## The MCP server and webhook

`POST http://localhost:8789/mcp` (JSON-RPC 2.0). Real input schemas, tool annotations, proper notification
handling, `isError` results. Browser requests from other sites are refused (Origin/Host checks, no CORS);
anything that acts needs `Authorization: Bearer <token>` (Safety tab) **and** passes the approval policy;
`agent_ask` lets an MCP client (e.g. Claude Desktop) hand a task to this local team. `POST /api/agent/ask`
with `{"task":"..."}` and the same token is the webhook form (Node-RED, scripts, Home Assistant).

## Code map

```
Core/Ai/
  AiTool.cs            tool schema + risk + ToolHub (the single tool list)
  LlmClient.cs         OpenAI-compatible client: tools, images, JSON mode, streaming, embeddings, retries
  AiToolRegistry.cs    Windows-side tools        KinectAgentHost.cs   real IAgentHost (Kinect, window, speech)
  Runtime/             platform-independent (compiled and tested without Windows):
    ModelCatalog.cs    catalog, roles, hardware fit      OllamaAdmin.cs   pull/delete/ps/warm/unload
    AgentTypes.cs      profiles, events, IAgentHost      AgentRunner.cs   the loop, guards, audit
    AgentRouter.cs     fast intents + routing            AgentService.cs  the orchestrator
    AgentMemory.cs     markdown memory                   AgentScheduler.cs the heartbeat
    ApprovalBroker.cs  policy + gesture approvals        AgentCoreTools.cs memory/schedule/files/web/vision tools
    McpProtocol.cs     MCP logic + security              SqlGuard.cs      read-only SQL validation
  Speech/              LocalSpeech.cs (Whisper client, Piper), VAD recorder, WakeWord
Core/Voice/            AssistantVoiceLoop.cs, PcmSources.cs (Kinect / waveIn), VoiceMode.cs
Modules/AgentPage.*    the UI
tests/                 harness + mock Ollama (see below)
```

## Tests

`tests/run-harness.sh` (Mono) or `dotnet run --project tests/KinectSuite.AgentHarness` runs 70+ checks of the
runtime against a mock Ollama server: native and JSON tool loops, self-correction, loop breaking, approvals
(including the gesture path), unattended refusal, cascade, delegation, vision requests, memory (keyword,
semantic, cache invalidation, outage fallback), scheduler logic and triggers, MCP security, SQL guarding,
VAD, wake word, Whisper upload, Ollama admin calls. `tests/check-xaml.py` cross-checks every XAML page against its
code-behind (handlers, names, resource keys). The Windows/Kinect/WPF layer is **not** covered by automated
tests - see the notes in the README.
