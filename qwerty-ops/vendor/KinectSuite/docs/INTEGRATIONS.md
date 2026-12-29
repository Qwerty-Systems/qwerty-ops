# Integrations Guide

Everything in this doc lives behind the **Integrations** and **Robotics Hub** pages, and
is off by default - the app broadcasts nothing anywhere until you connect something.

## AI assistant (optional)

`docs/AI.md` covers the newest integration: a local Ollama model, or any OpenAI-compatible
gateway (OpenRouter, a 9router instance, LM Studio, vLLM...), which can answer questions, handle
free-form voice commands, and drive Windows/Chrome through the very same tools the MCP server
exposes. Off by default; nothing is sent anywhere until you pick a provider.

## Architecture: the Event Bus

`Core/Networking/EventBus.cs` is the single always-on hub that every integration reads
from. It runs its own `GestureEngine` against the live skeleton stream and publishes:
- Throttled `SkeletonSnapshot`s (~10Hz - plenty for robotics/IoT, far less network/CPU
  load than the full ~30Hz Kinect frame rate).
- Recognized `GestureEventArgs` (swipes, jump, crouch, lean, push, hands-up).

`IntegrationsSettingsPage` wires `EventBus` output to whichever of ROS/RabbitMQ/MQTT is
currently connected, exactly once, in its constructor - so once you've connected
something, it keeps receiving data even if you navigate to a completely different page.
`Core/Networking/IntegrationsHub.cs` holds the actual shared client instances so other
pages (Robotics Hub, TV Remote) can reuse an already-connected client instead of
duplicating connections.

**Performance note:** the forwarding handlers run on the same thread the Kinect SDK
delivers frames on (which, thanks to how the SDK's `SynchronizationContext` handling
works, is the UI thread if you started the sensor from the UI thread - which this app
always does). `RabbitMQ.Client`'s `BasicPublish` and the serial writes are synchronous
network/IO calls. On a healthy local broker/device this is imperceptible, but if you
point RabbitMQ or MQTT at a broker with high latency, you may see UI stutter during
publishes. If that happens, the fix is to wrap the relevant `Publish*` calls in
`Task.Run(...)` inside `IntegrationsSettingsPage.WireForwarding` - not done by default to
keep the ordering/threading model simple and predictable for a first implementation.

## ROS (via rosbridge_suite)

This app is a plain WebSocket/JSON client speaking the `rosbridge_suite` protocol - it
does not require ROS, catkin, colcon, or any ROS client library to be installed on
Windows. On the robot/Linux side:

```bash
# ROS 1
sudo apt install ros-<distro>-rosbridge-server
roslaunch rosbridge_server rosbridge_websocket.launch

# ROS 2
sudo apt install ros-<distro>-rosbridge-suite
ros2 launch rosbridge_server rosbridge_websocket_launch.xml
```

Then in Kinect Suite's Integrations page, set the URL to `ws://<robot-ip>:9090` and hit
Connect. Two things happen automatically:
- The skeleton topic (default `/kinect/skeleton`) is advertised as `std_msgs/String`,
  carrying the same JSON shape as `SkeletonSnapshot.ToJson()`.
- Robotics Hub's teleop publishes `geometry_msgs/Twist` to the configured topic (default
  `/cmd_vel`) - the standard message a `diff_drive_controller`, `turtlebot`, or most
  mobile-base ROS nodes already subscribe to.

To consume the skeleton topic from a ROS node, parse the `data` field's JSON string -
it's not a proper ROS message type (there isn't a standard one for arbitrary joint
positions), just a String carrying JSON, which is a common pragmatic pattern.

## RabbitMQ

Uses the official `RabbitMQ.Client` NuGet package (6.x). Publishes to a topic exchange
(default name `kinect_suite`) with routing keys:
- `kinect.gesture.<GestureType>` - e.g. `kinect.gesture.Jump`
- `kinect.skeleton`

Subscribe from any other service with a matching binding, e.g. in Python with `pika`:

```python
import pika, json

connection = pika.BlockingConnection(pika.ConnectionParameters('localhost'))
channel = connection.channel()
channel.exchange_declare(exchange='kinect_suite', exchange_type='topic')
queue = channel.queue_declare('', exclusive=True).method.queue
channel.queue_bind(exchange='kinect_suite', queue=queue, routing_key='kinect.gesture.*')

def on_message(ch, method, properties, body):
    print(method.routing_key, json.loads(body))

channel.basic_consume(queue=queue, on_message_callback=on_message, auto_ack=True)
channel.start_consuming()
```

## MQTT

Uses `MQTTnet` (v4.x client API). Publishes to `{prefix}/gesture/<GestureType>` and
`{prefix}/skeleton` (default prefix `kinect`). Works with Mosquitto, Home Assistant's
built-in broker, AWS IoT Core, or any microcontroller MQTT client (ESP32/ESP8266 with
PubSubClient, etc.). Example Home Assistant automation trigger:

```yaml
trigger:
  - platform: mqtt
    topic: "kinect/gesture/Jump"
```

## Local HTTP API

No broker needed at all - just plain HTTP:

```
GET http://localhost:8787/api/status
GET http://localhost:8787/api/skeleton
GET http://localhost:8787/api/gestures/recent
GET http://localhost:8787/api/match/latest
```

`/api/match/latest` returns the most recent local match result (Solo, 1v1, or Team) as
JSON, or `204 No Content` if nothing's been played yet this session - it's how Team
(2v2) matches exchange scores between two paired KinectSuite instances; see
`docs/MULTIPLAYER.md` for the full flow.

`HttpListener` (what this is built on) requires either running Kinect Suite as
Administrator, or a one-time URL reservation so it can bind without elevation:

```
netsh http add urlacl url=http://+:8787/ user=Everyone
```

Run that once (as Administrator) in a command prompt, then Kinect Suite can start the API
server normally afterward without elevation.

**Security note:** every `/api/*` endpoint above is unauthenticated and readable by
anyone who can reach the port - there's no API key, token, or IP allowlist. This is fine
on a trusted home/LAN network (which is the only scenario this suite is designed for),
but don't start the API server and expose the port to the open internet, e.g. via port
forwarding, without putting your own auth/reverse proxy in front of it.

## Arduino / serial

See `docs/SETUP.md`'s hardware section and the sketch at
`/arduino/KinectSuiteBridge/KinectSuiteBridge.ino`. The wire protocol is deliberately
tiny (`SERVO:<ch>:<angle>`, `LED:<ch>:<0|1>`, `PWM:<ch>:<0-255>`, `RAW:<text>`) so it's
easy to extend on the microcontroller side for your own project - e.g. add a `SET:<ch>:<value>`
command to drive a stepper, an OLED display, whatever you're tinkering with.

Robotics Hub's teleop can also drive a serial-connected robot directly (no ROS needed)
via `RAW:DRIVE:<linear>:<angular>` lines - add a case for `DRIVE` in your own sketch's
`handleCommand` function to wire it to motor driver logic.

## Session recording & playback

`Core/Recording/SessionRecorder.cs` / `SessionPlayer.cs` capture the `EventBus` skeleton
stream to a JSON-Lines file and can replay it later, re-timed to the original frame
spacing, feeding the exact same `EventBus.InjectSnapshot` path as a live session. This
means every integration above sees identical data whether you're standing in front of
the sensor or replaying a saved file - genuinely useful for testing an integration (or
demoing the app) without needing a person and a Kinect in the room.
