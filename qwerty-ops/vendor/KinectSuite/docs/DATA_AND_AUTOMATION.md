# Data, MCP & Automation

This doc covers the three "developer platform" additions that aren't specific to any
game: the local SQLite database, the MCP server, and the gesture automation engine. All
three are optional - the rest of the suite has zero dependency on any of them.

## SQLite database (Data Explorer)

**What it is:** a real SQLite database at `%AppData%\KinectSuite\kinectsuite.db`,
populated from your existing `scores.csv` / `workout_history.csv` /
`achievements_state.csv` files, queryable with actual SQL from the **Data Explorer**
page.

**Why a real dependency, here specifically:** every other CSV-backed store in the
project (`Achievements.cs`, `WorkoutHistory.cs`, `AutomationEngine.cs`) deliberately
avoids third-party packages, because a flat CSV is all those need. But "a database you
can run SQL against" isn't something you can honestly fake with string-splitting - so
`Core/Data/Database.cs` pulls in `System.Data.SQLite.Core` from NuGet, the first
non-integration third-party dependency in the project (RabbitMQ.Client and MQTTnet are
both opt-in integrations you can delete; see docs/SETUP.md section 8 for how to remove
SQLite the same way if you'd rather not have it).

**How it works - read-oriented mirror, not a rewrite:** `Database.SyncFromCsv()` wipes
and reloads four tables (`scores`, `workouts`, `badges_unlocked`, `achievement_totals`)
from the CSV files each time you click **Sync** on the Data Explorer page. Nothing you
do in the SQL box writes back to the CSVs or changes your actual scores/badges/XP -
`Achievements.cs` and `WorkoutHistory.cs` are still the source of truth and don't know
this database exists. This was a deliberate choice to avoid a much riskier change
(rewriting the working CSV stores to use SQLite as their primary backend) for a feature
that's fundamentally about *querying*, not *storing*.

You're free to `CREATE TABLE` your own tables and `INSERT` into them for your own
analysis/notes - `SyncFromCsv` only ever touches the four tables it owns.

Example queries to try:
```sql
-- Best score per game
SELECT game_name, MAX(score) AS best, COUNT(*) AS rounds
FROM scores GROUP BY game_name ORDER BY best DESC;

-- Your last 7 days of play, by day
SELECT date(played_at) AS day, COUNT(*) AS rounds, SUM(score) AS total_score
FROM scores WHERE played_at >= date('now', '-7 days')
GROUP BY day ORDER BY day;

-- Calories burned per exercise
SELECT exercise_name, SUM(calories) AS total_calories, SUM(reps) AS total_reps
FROM workouts GROUP BY exercise_name ORDER BY total_calories DESC;
```

`Database.RunQuery(sql)` is also exposed read-only through the MCP server's
`run_sql_query` tool (below) - it rejects anything that doesn't start with `SELECT`
before running it, since that surface is reachable over the network.

## MCP server

**What it is:** a minimal [Model Context Protocol](https://modelcontextprotocol.io)
server (`Core/Networking/McpServer.cs`), so an MCP-aware AI client can query Kinect
Suite's live state as tools instead of you writing HTTP calls by hand. Start it from the
Integrations page (default port `8789`); it listens for JSON-RPC 2.0 POSTs at
`http://localhost:8789/mcp`.

**Honesty about scope:** this hand-rolls the JSON-RPC method surface
(`initialize`, `tools/list`, `tools/call`) over plain HTTP POST rather than using the
official MCP SDK - there isn't a mature one targeting .NET Framework 4.8, and pulling in
a package just for the wire format on top of already adding SQLite felt like the wrong
tradeoff. It implements the core request/response methods a basic MCP HTTP client needs,
but **not** the newer Streamable HTTP transport's SSE/session-ID negotiation, so it may
not satisfy every MCP client's transport expectations out of the box. Treat it as a
working reference implementation of the tool-calling surface, not a certified one.

**Tools exposed** (all read-only, see `McpServer.Tools`):

| Tool | Arguments | Returns |
|---|---|---|
| `get_status` | - | Sensor connected? Event bus running? |
| `get_skeleton_snapshot` | - | Latest tracked skeleton's joint positions |
| `get_recent_gestures` | - | Last ~50 recognized gestures with timestamps |
| `get_achievements_summary` | - | Level, XP, streak, duel record, today's challenge |
| `get_leaderboard` | `game_name` (required), `limit` (optional, default 10) | Top scores for that game |
| `run_sql_query` | `sql` (required, must start with `SELECT`) | Rows from the SQLite mirror above |

Example raw request (what an MCP HTTP client sends under the hood):
```json
POST http://localhost:8789/mcp
{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"get_leaderboard","arguments":{"game_name":"Whack-a-Mole","limit":5}}}
```

**Control tools (opt-in).** The same request handler can also drive the machine, so those tools
live in one shared registry (`Core/Ai/AiToolRegistry.cs`) that both this server and the voice
assistant use:

| Group | Tools |
|---|---|
| Windows | `windows_list`, `windows_focus`, `windows_open_app`, `windows_open_url`, `windows_type_text`, `windows_send_keys`, `windows_media`, `windows_screenshot` |
| Chrome | `chrome_launch`, `chrome_tabs`, `chrome_open`, `chrome_close`, `chrome_navigate`, `chrome_run_js` |
| Kinect Suite | `app_navigate`, `speak`, `app_status` |

They are **hidden from `tools/list`, and refused on `tools/call`, unless
`McpAllowControlTools=True`** - either the Integrations page's "Allow Windows/Chrome control
tools" checkbox or that key in `config.ini`. `docs/AI.md` covers the model configuration that
uses the same registry for free-form voice commands.

**Security note:** exactly the same posture as the local HTTP API
(`docs/INTEGRATIONS.md`) - no authentication, LAN-only by design. The built-in query tools are
deliberately read-only (nothing there can change scores or write files) precisely because there's
no auth layer, and that is why the control tools above are off by default.

## Gesture automation ("when X happens, do Y")

**What it is:** `Core/Automation/AutomationEngine.cs` + the **Automation** page - a
generalized, user-programmable version of what `Tv/WebOsTvClient.cs` and the Robotics
Hub already do as one-off hard-coded mappings ("wave right turns the robot"). A rule
here says "when gesture X happens, call this HTTP webhook / publish to this MQTT topic"
- point it at Home Assistant, an IFTTT/Zapier webhook, a Node-RED flow, your own script,
anything that accepts an HTTP POST or subscribes to MQTT.

**Setting up a rule:**
1. Open the **Automation** page and click **Start Automation** (it needs to be running
   to actually watch gestures - same on/off pattern as the Event Bus and other
   integrations, so it doesn't cost anything when you're not using it).
2. Pick a **Gesture** (or "Any gesture" to fire on all of them), an **Action**
   (`HttpWebhook`, `MqttPublish`, or `LogOnly` for testing), a **Target** (a URL for
   webhooks, a topic name for MQTT - published under the suite's existing prefix, so
   `lights/on` becomes `kinect/lights/on`, same as every other MQTT publish in the app),
   and a **Payload** template.
3. The payload supports four placeholders: `{gesture}`, `{side}`, `{trackingId}`,
   `{timestamp}` - e.g. `{"gesture":"{gesture}","side":"{side}"}` becomes
   `{"gesture":"Jump","side":"Both"}` when fired.
4. Each rule has a **cooldown** (default 2s) - Kinect's gesture detectors can re-report
   a held gesture every frame while it's held, so without a cooldown a single 3-second
   jump could fire a webhook 90 times. The cooldown is per-rule, not global.

**MqttPublish** requires the MQTT client on the Integrations page to already be
connected (`IntegrationsHub.Mqtt.IsConnected`) - if it isn't, the rule logs "skipped,
MQTT not connected" rather than failing silently or queuing. **HttpWebhook** fires a
plain `POST` with `Content-Type: application/json` and the rendered payload as the body,
using `WebClient` - no retry logic, a failed webhook just gets logged as `FAILED:
<message>`.

Rules and their enabled/disabled state persist to
`%AppData%\KinectSuite\automation_rules.csv`. The **Recent activity** panel on the
Automation page shows the last 100 fired rules (success/failure/skip), refreshed live.

### Adding a new action type

`AutomationActionType` currently has `HttpWebhook`, `MqttPublish`, `LogOnly`. To add
another (say, a Windows Toast notification, or forwarding to RabbitMQ like the other
integrations already do), add an enum value and a case in
`AutomationEngine.FireRuleAsync` - the rule model, persistence, cooldown tracking, and
UI list are all already generic over `ActionType` and don't need to change.
