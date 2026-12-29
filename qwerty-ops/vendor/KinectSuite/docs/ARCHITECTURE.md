# Architecture

## Big picture

```
                     ┌─────────────────────────┐
                     │      KinectManager       │  singleton, owns the
                     │  (Core/KinectManager.cs) │  physical KinectSensor
                     └────────────┬─────────────┘
                                  │ events: ColorFrameReady,
                                  │ DepthFrameReady, SkeletonsReady,
                                  │ StatusChanged
                     ┌────────────┴─────────────┐
                     │                           │
             ┌───────▼───────┐           ┌───────▼────────┐
             │ GestureEngine │           │  Direct skeleton │
             │ (per-page      │           │  joint access    │
             │  instance)     │           │  (fitness reps,  │
             └───────┬───────┘           │  hand cursors)    │
                     │ event:            └──────────────────┘
                     │ GestureRecognized
             ┌───────▼────────────────────────────┐
             │  Pages / games (UserControls)        │
             │  implement IModulePage               │
             └───────────────────────────────────────┘
```

`MainWindow` is a thin shell: a sidebar of nav buttons and a `ContentControl` that swaps
in cached `UserControl` instances. It never touches the Kinect sensor itself.

## Core/

- **KinectManager.cs** - the only class that calls `KinectSensor.Start()`. Enables
  color, depth and skeleton streams once, and re-publishes frames as simplified events
  (`ColorFrameReadyArgs`, `DepthFrameReadyArgs`, `SkeletonsReadyArgs`) carrying already-
  copied managed arrays, so subscribers never need `using`/dispose Kinect frame objects
  themselves. Also owns sensor hot-plug handling (`KinectSensor.KinectSensors.StatusChanged`),
  tilt motor control, seated/near mode toggles.

- **GestureEngine.cs** - a small, stateful per-user gesture recognizer. Each page that
  wants gestures (games, Gesture Lab) creates *its own* `GestureEngine` instance and
  feeds it a `Skeleton` every frame via `Update(skeleton)`. It's intentionally not a
  singleton, because different games want different thresholds/behavior simultaneously
  possible in principle, and per-page instances avoid any shared mutable state between
  unrelated screens.

- **SkeletonMath.cs** - pure geometry helpers (angle at a vertex, 2D/3D distance,
  midpoint, safe joint lookup that treats `NotTracked` joints as absent rather than
  `(0,0,0)`). Shared by both the gesture engine and the fitness rep counters.

- **Models.cs** - `GestureType`/`BodySide` enums, `GestureEventArgs`, `JointSmoother`
  (exponential smoothing for jitter-prone cursor-style controls), `WorkoutRecord`.

- **KeySimulator.cs** - `keybd_event`-based synthetic key press, used by Gesture Lab's
  optional gesture → keyboard-key bindings so gestures can drive other applications.

- **IModulePage.cs** - `OnActivated()` / `OnDeactivated()`. `MainWindow` calls these
  when navigating so a page's Kinect event subscriptions and `CompositionTarget.Rendering`
  game loop only run while that page is visible - not all the time in the background.

## Games

Every game follows the same shape:
1. An **entity class** (`FruitEntity`, `PipeEntity`, `ObstacleEntity`, `BalloonEntity`) -
   plain data + a physics `Update(dt, ...)` method, no WPF types beyond simple brushes.
2. A **page** (`UserControl` + `IModulePage`) that:
   - Subscribes to `KinectManager.Instance.SkeletonsReady` (and/or its own
     `GestureEngine`) in `OnActivated`.
   - Drives a game loop via `CompositionTarget.Rendering` (runs once per render frame,
     computes `dt` from wall-clock time so speed is frame-rate independent).
   - Redraws by clearing and repopulating a `Canvas` each frame with plain WPF shapes
     (`Ellipse`, `Rectangle`, `Line`) - no image assets required, so the project has zero
     binary/art dependencies and is trivially diffable in source control.
   - Unsubscribes everything in `OnDeactivated` so switching away from a game stops its
     loop and frees CPU.

All hand/joint positions used for on-screen cursors are converted from Kinect skeleton
space to canvas pixels via `sensor.CoordinateMapper.MapSkeletonPointToColorPoint(...)`,
scaled to the canvas's actual size, and mirrored horizontally (`canvasWidth - x`) so
movement feels like looking in a mirror rather than a security camera.

## Fitness/

- **ExerciseDetectors.cs** - one class per exercise implementing `IExerciseDetector`.
  Each is a small state machine over a joint-angle or joint-position signal (e.g. squats
  use the hip-knee-ankle angle; jumping jacks combine "hands above head" with "ankles
  spread wider than shoulders"). Counting on a state *transition* (not just "angle below
  threshold") avoids counting the same rep multiple times per second.
- **WorkoutHistory.cs** - hand-rolled CSV read/write to `%AppData%\KinectSuite\` -
  deliberately dependency-free (no JSON library), the same pattern `Achievements.cs`
  and `Core/Automation/AutomationEngine.cs` use. `Core/Data/Database.cs` is the one
  place the project *does* pull in a real dependency (SQLite) - see
  docs/DATA_AND_AUTOMATION.md for why that tradeoff was made there specifically.
- **FitnessTrackerPage.xaml(.cs)** - exercise picker, live rep/timer/calorie display,
  start/stop session, history list.

## AI agent layer (Core/Ai, Core/Voice, Modules/AgentPage)

A deliberate split keeps the agent testable without Windows or the Kinect SDK:

- **`Core/Ai/Runtime/*`, `Core/Ai/Speech/*`, `AiTool.cs`, `LlmClient.cs`, `Core/AppConfig.cs`, `MiniJson.cs`** are
  platform-independent. They reach the sensor, the window and the speaker only through the small `IAgentHost`
  interface (`KinectAgentHost` is the real implementation; the test harness supplies a fake).
- **`AiToolRegistry`** (Windows/Chrome/SQLite/TV/MQTT/serial tools) and **`AgentCoreTools`** (memory, scheduling,
  files, web, Kinect-through-host) both register into **`ToolHub`**, the single list the agents, MCP and voice read.
- **`AgentService`** is the one entry point (`AskAsync`, `RunJobAsync`); **`ApprovalBroker`** is the single place
  that decides whether a tool call needs a human yes; **`McpProtocol`** holds MCP's logic and security checks so the
  HTTP shell in `McpServer` stays trivial.
- **`VoiceMode`** arbitrates the one microphone between the SAPI phrase engine and the Whisper assistant.
- Per-user data (memory markdown, jobs, audit log, sandbox) lives under `%AppData%\KinectSuite\agent\`.

Design notes and the safety model: [AGENT.md](AGENT.md).

## Adding a new game or tool

1. Create a folder under `Games/YourGame/` (or reuse `Modules/` for a non-game tool).
2. Add any entity classes you need (plain C#, a `Point`/`Vector` + an `Update(dt)` method
   is usually enough).
3. Add `YourGamePage.xaml` + `.xaml.cs`:
   - `public partial class YourGamePage : UserControl, IModulePage`
   - In `OnActivated`: `KinectManager.Instance.EnsureStarted();` then subscribe to
     `SkeletonsReady` and/or create a `GestureEngine` and subscribe to
     `GestureRecognized`; start `CompositionTarget.Rendering` if you need a game loop.
   - In `OnDeactivated`: unsubscribe everything you subscribed to.
4. Register it in `MainWindow.xaml.cs`:
   - Add a `using` for your namespace.
   - Add a case to `NavigateToKey`.
   - Add a nav button in `MainWindow.xaml` calling a new `Nav_YourGame` handler (copy
     the pattern of an existing one), or a tile on `DashboardPage.xaml`.

Because SDK-style `.csproj` globs all `.cs`/`.xaml` files automatically, you don't need
to edit the `.csproj` itself when adding new files - just drop them in the folder tree.

At minimum, call `Achievements.RecordScore(gameName, score)` wherever your game
currently shows its game-over screen, so it feeds the suite-wide XP/leaderboard system
for free. If you also want your game to support 1v1/Team duels the way Whack-a-Mole
does, see [docs/MULTIPLAYER.md](MULTIPLAYER.md)'s "Adding duel support to another game"
section - none of `Core/Multiplayer/` needs to change, it's designed to be reused as-is.

## Networking, robotics and IoT layer

Added on top of the core architecture above, and detailed in
[docs/INTEGRATIONS.md](INTEGRATIONS.md):

- **`Core/Networking/EventBus.cs`** - the single always-on hub turning live Kinect data
  into a throttled, broadcastable stream (`SkeletonSnapshotReady`, `GestureBroadcast`),
  independent of which UI page is active. Everything below reads from this rather than
  talking to `KinectManager` directly.
- **`Core/Networking/RosBridgeClient.cs`** - `rosbridge_suite` WebSocket/JSON client
  (publishes `std_msgs/String` skeleton data and `geometry_msgs/Twist` teleop commands).
- **`Core/Networking/RabbitMqPublisher.cs`** / **`MqttPublisher.cs`** - topic-exchange /
  MQTT-topic publishers for gesture and skeleton events, for message-broker and IoT use.
- **`Core/Networking/ApiServer.cs`** - a tiny `HttpListener`-based local REST API, the
  lowest-friction integration point (no broker, no ROS, just HTTP+JSON).
- **`Core/Networking/IntegrationsHub.cs`** - process-wide singletons for each of the
  above plus the serial and TV clients, so multiple pages (Integrations, Robotics Hub,
  TV Remote, Voice Control) can share one connection instead of each opening its own.
- **`Core/Hardware/SerialDeviceController.cs`** - newline-delimited serial protocol to
  drive an Arduino (servos/LEDs/PWM); paired with `/arduino/KinectSuiteBridge/`.
- **`Core/Voice/VoiceCommandEngine.cs`** - Kinect mic-array speech recognition via
  `System.Speech.Recognition`, following the same pattern as the official SDK v1.8
  "Speech Basics" sample.
- **`Core/Tv/WebOsTvClient.cs`** - LG webOS second-screen protocol client (pairing,
  command socket, pointer socket) for TV control.
- **`Core/Recording/SessionRecorder.cs`** / **`SessionPlayer.cs`** - JSON-Lines
  record/replay of the `EventBus` skeleton stream, re-timed to the original capture's
  frame spacing, feeding back into `EventBus.InjectSnapshot` so playback is
  indistinguishable from live data to every downstream integration.

None of these are referenced by the core gesture/game pipeline - they're purely
additive consumers of `EventBus`/`KinectManager`, so removing the entire `Networking`,
`Hardware`, `Voice`, `Tv`, and `Recording` folders (and their corresponding `Modules/`
pages) would leave the original testing-tools-and-games app fully intact.
