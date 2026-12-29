# Kinect Suite

A single, self-contained Windows desktop app (WPF, C#, .NET Framework 4.8) that bundles
together interactive testing tools, several body-controlled games, a fitness tracker,
and a full set of robotics/IoT/smart-home integrations for the **Kinect for Xbox 360**
sensor. Built as a one-project playground for exploring what the Kinect 360 hardware can
do - from "can I slice fruit with my hands" to "can I drive a ROS robot by leaning" to
"can I turn my TV up without a remote." Inspired by projects like NIGameController,
KinectToVR, TT_FAAST, Kinect-game and dp.kinect.

> ⚠️ **Build/runtime note:** this project was written and reviewed carefully against the
> Kinect for Windows SDK v1.8 API and the documented wire protocols for rosbridge,
> RabbitMQ, MQTT, and LG's webOS second-screen API, but it was authored in an environment
> without Windows, a physical Kinect, or any of those external services available, so
> none of it has been compiled or run against real hardware/services. Treat it as a
> complete, ready-to-open Visual Studio solution rather than a pre-verified binary - see
> [docs/SETUP.md](docs/SETUP.md) for what to check first if something doesn't build, and
> [docs/INTEGRATIONS.md](docs/INTEGRATIONS.md) / [docs/TV_REMOTE.md](docs/TV_REMOTE.md)
> for integration-specific troubleshooting.

## What's inside

**Testing tools**
- **Dashboard** - home screen / launcher tiles for every module.
- **Skeleton Viewer** - live color or depth video with a full skeleton overlay.
- **Gesture Lab** - live gesture feed, tunable thresholds, gesture → keyboard bindings.
- **Point Cloud Viewer** - orbit-able 3D depth point cloud (drag to rotate, scroll to
  zoom) - real depth-camera geometry via `CoordinateMapper`, not a simulation.
- **Session Recorder** - record skeleton sessions to disk, replay them later through the
  exact same pipeline every integration uses - test without a person or sensor present.
- **Voice Control** - map spoken phrases (via the Kinect's 4-mic array) to actions:
  navigate pages, control the TV, publish to MQTT/RabbitMQ, send a serial command.
- **Settings** - tilt motor, seated/near mode.

**Robotics & IoT**
- **Integrations** - connect to ROS (via `rosbridge_suite`), RabbitMQ, MQTT, a local
  HTTP API server, and an Arduino/serial device, all from one page.
- **Robotics Hub** - lean-to-drive teleop for a mobile robot base (publishes
  `geometry_msgs/Twist` over ROS, mirrored to MQTT/serial), plus a live shoulder/elbow
  angle readout with a 2-link arm schematic for arm-mimicry projects.
- **TV Remote** - gesture- and button-control an LG webOS Smart TV (any UA/UB/UH/SK/
  NANO/OLED model, including 65" UA80-series sets) over your network: cursor control,
  volume/channel, app launching, all from hand tracking or the on-screen remote.

**Games** (all controlled with body movement, no controller)
- **Fruit Ninja** - swipe either hand through falling fruit; avoid bombs; combo scoring.
- **Flappy Bird** - hop/jump to flap.
- **Danger Surf** - 3-lane endless runner: lean to change lanes, jump hurdles, duck
  overhangs, pseudo-3D scaling road.
- **Balloon Pop** - low-pressure hand-tracking warm-up game.
- **Space Blaster** - aim with your hand, push forward to fire at descending asteroids.
- **Whack-a-Mole** - fast two-hand reaction game against a 45-second clock. The suite's
  flagship multiplayer game: play Solo, duel a second person 1v1 on the same sensor
  (split-screen columns), or pair up with another KinectSuite instance over the network
  for a "Team" (2v2) match - see [docs/MULTIPLAYER.md](docs/MULTIPLAYER.md).
- **Simon Says** - full-body gesture memory game (raise hand / jump / crouch / lean) -
  also doubles as a fun sanity test that your gesture thresholds are well tuned.

**Multiplayer & Progress**
- **Multiplayer Hub** - lobby for launching Solo/1v1/Team matches, and a shared "Team
  match peer" address used by every duel-ready game's online mode.
- **Achievements** - suite-wide XP and levels, unlockable badges, a daily challenge with
  a play streak, and a per-game high-score leaderboard. Every game (and the fitness
  tracker) feeds this, not just the ones with duel support. Whack-a-Mole's game-over
  screen can export a shareable PNG score card, too.

**Developer & Automation**
- **Data Explorer** - a real local SQLite database mirroring your score/workout/
  achievement history - run actual SQL against it, not just the built-in leaderboards.
- **Automation** - "when gesture X happens, call this webhook / publish to this MQTT
  topic" - generalizes the one-off TV/Robotics gesture mappings into something you can
  point at Home Assistant, IFTTT, Node-RED, or your own script.
- An **MCP server** (start it from the Integrations page) exposes live sensor data,
  gesture history, Achievements/leaderboard data and (opt-in) PC control to MCP-aware AI
  clients - with real tool schemas, bearer-token auth and approvals. It can also hand tasks to
  the local agent team (`agent_ask`). See [docs/AI.md](docs/AI.md) and
  [docs/DATA_AND_AUTOMATION.md](docs/DATA_AND_AUTOMATION.md).

**Local AI agent team** (new in v2 - see [docs/AGENT.md](docs/AGENT.md))
- A team of specialised agents - **Kin** (chief), **Hands** (PC/browser/TV/hardware), **Eyes**
  (Kinect camera and screen), **Ledger** (scores and fitness data), **Builder** (code/files in a
  sandbox), **Pulse** (watchdog) - running on **tiny local models**: a catalog of ~40 lightweight models
  (Qwen3/3.5, Gemma 3/4, SmolLM2, Llama 3.2, Phi-4-mini, Ministral, Moondream, Qwen-VL, embeddings...)
  with RAM-fit estimates, one-click downloads with progress, and per-role assignment
  (Fast router / Brain / Vision / Coder / Embeddings / optional Escalation).
- Multi-step tool use with self-correction, plain commands ("volume up") that run with **no model at all**,
  and a model cascade (tiny model first, bigger one only if needed).
- **Memory as markdown files** (`SOUL.md`, `USER.md`, `MEMORY.md`, daily logs) with semantic recall; a
  **heartbeat** (morning briefing, hourly health check by the tiny model, nightly reflection, reminders,
  and triggers on a gesture / someone arriving / a file dropped in a folder).
- **Human-in-the-loop by body language**: risky actions pop an approval bar - raise your **right hand** to
  approve, your **left hand** to deny. Autonomy levels, an audit log, sandboxes and untrusted-data labelling.
- **Local voice**: hands-free wake word -> local Whisper -> agents -> Piper (or the Windows voice).
  Setup: [docs/LOCAL_AI.md](docs/LOCAL_AI.md) and `scripts/setup-local-ai.ps1`.

**Fitness**
- **Fitness Tracker** - joint-angle rep counting for squats, jumping jacks, and overhead
  arm raises, MET-based calorie estimate, live form feedback, persisted CSV history.

## Verification (be honest about what was and wasn't run)

- **Run and passing** (`tests/run-harness.sh`, Mono + a mock Ollama server): 74 checks of the platform-independent
  agent runtime, MCP security, SQL guard, memory, scheduler, VAD, wake word, and the Whisper/Ollama clients;
  `tests/check-xaml.py` cross-checks all XAML pages against their code-behind; every C# file parses.
- **Not run** - written and reviewed but never compiled or executed against the real thing: the WPF/Kinect layer
  (`AgentPage`, `KinectAgentHost`, `AiToolRegistry`, `VoiceMode`, `PcmSources` incl. the `waveIn` microphone path,
  the Main window approval bar, `McpServer`/`ApiServer` HTTP shells), real Ollama models, real Whisper/Piper,
  gesture approvals on a live skeleton, and `scripts/setup-local-ai.ps1`. Expect to fix a typo or two on first
  build, and check the first run of each feature with the Kinect plugged in.

## Requirements

- Windows 7, 8, or 10/11 (Kinect SDK v1.8 targets Windows 7 SP1+; it generally still
  installs and runs on 10/11, but see docs/SETUP.md for caveats).
- A **Kinect for Xbox 360** sensor with the official power/USB adapter.
- [Kinect for Windows SDK v1.8](https://www.microsoft.com/en-us/download/details.aspx?id=40278)
  installed (this is the last SDK version that supports the Xbox 360 sensor).
- **Visual Studio 2019 or later** (Community edition is fine) with the ".NET desktop
  development" workload, **or Visual Studio Code** with the C# extension + .NET SDK
  (see [Running in VS Code](#running-in-visual-studio-code) below). Both cover `net48`
  + WPF. VS Code's .NET Framework debugger only attaches to **x64** builds, so when
  debugging from VS Code be sure to build with the `x64` platform.
- An internet connection the first time you build, so NuGet can restore `RabbitMQ.Client`,
  `MQTTnet`, and `System.Data.SQLite.Core` (the three third-party packages this project uses).
- Optional, depending which features you use: a ROS robot running `rosbridge_suite`, a
  RabbitMQ broker, an MQTT broker, an Arduino, an LG webOS TV.

## Getting started

1. Install the Kinect for Windows SDK v1.8 (see docs/SETUP.md for a step-by-step guide).
2. Plug in the Kinect sensor and let Windows install its drivers.
3. Open `KinectSuite.sln` in Visual Studio.
4. Set the solution platform to **x86** (unless you've confirmed x64 works for your
   setup - see docs/SETUP.md).
5. Build & run (F5) - NuGet will restore `RabbitMQ.Client`, `MQTTnet`, and
   `System.Data.SQLite.Core` automatically on first build.
6. The Dashboard should appear; the status bar shows whether a sensor was detected.
   Everything under "Robotics & IoT" is opt-in and connects to nothing until you tell it
   to - see docs/INTEGRATIONS.md and docs/TV_REMOTE.md.

## Running in Visual Studio Code

You can build, run, and debug Kinect Suite from VS Code on Windows as an alternative to
Visual Studio. A ready-made `.vscode/` config ships in this repo (`tasks.json` for
building, `launch.json` for debugging).

### Prerequisites

- Windows 10/11. The Kinect SDK v1.8 and the .NET Framework 4.8 target are
  Windows-only.
- The [Kinect for Windows SDK v1.8](https://www.microsoft.com/en-us/download/details.aspx?id=40278)
  installed **and the Kinect sensor plugged in and powered**. The SDK installer sets a
  `KINECTSDK10_DIR` environment variable that this project's `.csproj` references via
  `$(KINECTSDK10_DIR)`; if your build can't find `Microsoft.Kinect`, that variable isn't
  on the environment VS Code started from — close and reopen VS Code (env vars are read
  at process start), or confirm it with `echo $KINECTSDK10_DIR` in a new terminal.
- The .NET SDK (6.0 or later — tested with .NET SDK 10.0.x on Windows). Building `net48`
  from the command line also needs the .NET Framework 4.8 *targeting pack*, which Visual
  Studio's ".NET desktop development" workload installs; if you only have the .NET SDK
  without VS, install the [.NET Framework 4.8 Developer Pack](https://dotnet.microsoft.com/download/dotnet-framework/net482)
  so `dotnet build` can resolve the `net48` target.
- VS Code with the **C#** extension (`ms-dotnettools.csharp`) — provides IntelliSense and
  the .NET Framework debugger.

### Limitations vs. Visual Studio

- **No WPF designer** in VS Code — edit `.xaml` files by hand (IntelliSense on, visual
  preview only at runtime).
- The C# extension's .NET Framework debugger is **x64-only**. Build and debug with the
  `x64` platform (the included `launch.json` points at `bin\x64\Debug\net48\KinectSuite.exe`).
  `x86` builds run fine, but you can't attach the debugger to them.
- Only one process can own the Kinect at a time — close other Kinect apps (and any
  already-running Kinect Suite instance) before a debug session.

### Build, run, and debug

1. Clone/open this folder in VS Code.
2. Open the integrated terminal (`Ctrl+``).
3. Build an x64 debug build. Either run the default build task with **Ctrl+Shift+B**
   (*Terminal → Run Build Task*), or manually:
   ```bash
   dotnet build KinectSuite.sln -p:Platform=x64
   ```
   Output lands in `KinectSuite/bin/x64/Debug/net48/KinectSuite.exe`.
4. **Run without debugging:** start the exe directly (the `.sln`/`.csproj` reference the
   SDK's `Microsoft.Kinect.dll`, and the three NuGet packages — `RabbitMQ.Client`,
   `MQTTnet`, `System.Data.SQLite.Core` — restore on first build), e.g.:
   ```bash
   ./KinectSuite/bin/x64/Debug/net48/KinectSuite.exe
   ```
   **Debug:** press **F5** using the included `.vscode/launch.json`.

### The `.vscode/` config

`tasks.json` (bound to **Ctrl+Shift+B**):
```json
{
  "version": "2.0.0",
  "tasks": [
    {
      "name": "Build (x64, Debug)",
      "command": "dotnet",
      "type": "shell",
      "args": ["build", "KinectSuite.sln", "-p:Platform=x64", "-c", "Debug"],
      "group": { "kind": "build", "isDefault": true },
      "problemMatcher": "$msCompile"
    }
  ]
}
```

`launch.json` (uses the legacy CLR debugger for a .NET Framework process):
```json
{
  "version": "0.2.0",
  "configurations": [
    {
      "name": ".NET Framework Launch (x64)",
      "type": "clr",
      "request": "launch",
      "program": "${workspaceFolder}/KinectSuite/bin/x64/Debug/net48/KinectSuite.exe",
      "args": "",
      "cwd": "${workspaceFolder}/KinectSuite",
      "stopAtEntry": false
    }
  ]
}
```

> The debugger `type` is `"clr"` (**not** `"coreclr"`). `program` must point at the built
> `.exe`, and the build must be **x64** with a portable PDB (`KinectSuite.pdb`, produced
> by default for SDK-style projects). If the debugger complains about symbols, add
> `<DebugType>portable</DebugType>` to `KinectSuite.csproj` and rebuild.

## Project layout

```
KinectSuite.sln
KinectSuite/
  Core/
    KinectManager.cs, GestureEngine.cs, SkeletonMath.cs, Models.cs, KeySimulator.cs, AppConfig.cs
    Achievements.cs   XP/levels/badges/leaderboards/daily challenge/streaks, shared by every game
    Audio/          SoundManager (system-sound feedback, gated by a Settings toggle)
    Multiplayer/      MatchState, DualPlayerTracker, TeamMatchClient, PendingMatchRequest
    Networking/    EventBus, RosBridgeClient, RabbitMqPublisher, MqttPublisher, ApiServer,
                    McpServer, MiniJson, IntegrationsHub
    Data/           Database (SQLite mirror of score/workout/achievement history)
    Automation/     AutomationRule, AutomationEngine (gesture -> webhook/MQTT rules)
    Sharing/        ScoreCardExporter (renders a shareable PNG score card)
    Hardware/      SerialDeviceController (Arduino)
    Voice/         VoiceCommandEngine (Kinect mic array + System.Speech)
    Tv/            WebOsTvClient (LG webOS control)
    Recording/     SessionRecorder, SessionPlayer
  Modules/          Dashboard, Skeleton Viewer, Gesture Lab, Point Cloud, Recorder,
                    Voice Control, Settings, Integrations, Robotics Hub, TV Remote,
                    Multiplayer Hub, Achievements, Data Explorer, Automation
  Games/
    FruitNinja/, FlappyBird/, DangerSurf/, BalloonPop/, SpaceBlaster/, WhackAMole/, SimonSays/
  Fitness/          Rep counters, calorie estimate, session history
  Resources/        Shared WPF styles
arduino/
  KinectSuiteBridge/KinectSuiteBridge.ino   Arduino-side counterpart to SerialDeviceController
docs/
  SETUP.md            SDK/driver/build install + troubleshooting
  TROUBLESHOOTING.md  Build-error and driver-loading fixes, with root causes
  ARCHITECTURE.md     How the pieces fit together, and how to add a new game/tool
  MULTIPLAYER.md      Solo/1v1/Team match modes, Achievements/XP/badges, how to extend
  DATA_AND_AUTOMATION.md  SQLite Data Explorer, MCP server, gesture automation rules
  GESTURES.md         Every recognized gesture, its detection logic and thresholds
  INTEGRATIONS.md      ROS / RabbitMQ / MQTT / local API / Arduino - setup and examples
  TV_REMOTE.md         LG webOS TV control - pairing, gestures, troubleshooting
  AI.md                Providers, the tool list, MCP + webhook (security model), what was verified
  AGENT.md             The agent team: routing, memory, heartbeat, approvals, code map, tests
  LOCAL_AI.md          Ollama + small models, Whisper, Piper, tuning, troubleshooting
  GAMES.md             Game pacing: lives, grace windows, difficulty ramps, and the sound engine
```

## Extending it

Adding a new game or tool is meant to be low-friction - see
[docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) for the exact steps. In short: create a
`UserControl` implementing `IModulePage`, subscribe to `KinectManager.Instance` (or
`EventBus.Instance` if you want throttled/recording-compatible data) in `OnActivated`,
unsubscribe in `OnDeactivated`, add a nav button in `MainWindow.xaml`.

## License

MIT - see [LICENSE](LICENSE). Do whatever you like with it.
