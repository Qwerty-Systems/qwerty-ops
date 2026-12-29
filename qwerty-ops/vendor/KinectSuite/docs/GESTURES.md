# Gesture Reference

All gestures are computed by `Core/GestureEngine.cs` from raw Kinect skeleton joint
positions (meters, sensor-relative coordinate space) - nothing here depends on screen
resolution, so the same engine works identically whether it's driving a full-screen game
or a small preview. Every threshold below is a public field on `GestureEngine` and can be
tuned live from the **Gesture Lab** page.

| Gesture | How it's detected | Default threshold | Used by |
|---|---|---|---|
| `SwipeLeft` / `SwipeRight` | A hand (left or right) travels further than `SwipeMinDistance` horizontally within `SwipeMaxDuration`, *at or above* `SwipeMinSpeed`, with horizontal movement dominating vertical by 1.3x. The speed gate is what stops a slow reach from registering as a swipe. | 0.28 m within 0.45 s at >= 0.55 m/s | Fruit Ninja (also draws the raw trail), TV Remote, Gesture Lab bindings |
| `SwipeUp` / `SwipeDown` | Same, vertical-dominant. Suppressed when the hand *finishes above the head* - that is a raise, not a swipe. | 0.28 m within 0.45 s at >= 0.55 m/s | Gesture Lab bindings |
| `Jump` | Hip-center Y rises more than `JumpRiseThreshold` above the **adaptive** standing baseline. Fires once per hop; re-arms only after you are back inside 60% of the threshold (`ReArmRatio`). | 0.09 m | Flappy Bird (flap), Danger Surf (hop), pre-game menus |
| `Crouch` | Hip-center Y drops more than `CrouchDropThreshold` below the baseline, with the same one-shot/re-arm behaviour. (Danger Surf still derives ducking as a *held* pose from head-to-hip distance, because ducking must persist while an obstacle passes.) | 0.12 m | Gesture Lab bindings, pre-game menus |
| `LeanLeft` / `LeanRight` | Shoulder-center X offset from hip-center X exceeds `LeanThreshold`. Re-arms once upright again - a held lean used to re-fire every cooldown and scroll menus endlessly. | 0.14 m | Danger Surf (lane change), pre-game menus |
| `PushForward` | A hand's Z (depth) decreases toward the sensor by more than `PushDepthThreshold` within the window, at or above `PushMinSpeed`. | 0.22 m at >= 0.6 m/s | Space Blaster (fire), TV Remote (click) |
| `HandRaised` | One hand above head Y + `HandsUpHeightMargin`. **Latched**: one event per raise, re-armed when the hand drops back below half the margin. | 0.05 m | Simon Says, pre-game menus |
| `HandsUp` | Both hands above the head simultaneously, same latching. | 0.05 m | Pre-game menus (activate) |
| `WaveLeft` / `WaveRight` | The hand reverses horizontal direction `WaveDirectionChanges` times (default 3) inside the window while sweeping at least `WaveAmplitude` peak-to-peak. Reported *instead of* a swipe, so a wave never leaks into swipe handling. | 0.07 m sweep, 3 reversals | Gesture Lab bindings |

## Calibration

`GestureEngine.Calibrate(skeleton)` records the current hip-center Y as the "standing"
baseline used by jump/crouch detection. You rarely need to call it manually now:

- The baseline is captured automatically the first time a tracked player appears.
- It then **follows the player's real standing height** (per-frame EMA, `BaselineFollowAlpha`)
  but only while they are idle - inside half the jump/crouch thresholds - so a jump or crouch
  can never drag it along with them.
- It resets automatically when the tracked player changes (different `TrackingId`), when
  tracking is lost, or when you press **Recalibrate standing baseline** in Gesture Lab.

That combination is what makes a crouched start, a shorter player, or a player who drifts
closer to the sensor behave correctly - all of which used to break jump/crouch detection until
the one-shot baseline was manually recalibrated.

## Cooldown and re-arming

Two mechanisms keep one real-world motion from becoming a stream of events at 30 fps:

1. **Cooldown** - `GestureCooldownSeconds` (default 0.35 s) is the minimum gap between two
   events *of the same gesture type*.
2. **Re-arming** - for the sustained gestures (Jump, Crouch, LeanLeft/Right, HandRaised,
   HandsUp) the engine additionally requires the driving measurement to fall back below
   `ReArmRatio` (default 0.6) of its threshold before it can fire again. Cooldown alone was not
   enough: someone simply standing still has a non-zero shoulder-vs-hip offset, so a "held"
   lean re-fired forever - which is exactly what made the pre-game menus scroll and activate
   by themselves.

Swipes, waves and pushes are momentary by nature: they clear their sample window when they
fire and rely on the cooldown plus their speed gates.

## Gesture → keyboard bindings (Gesture Lab)

Gesture Lab lets you map any gesture type to a keyboard key (arrow keys, WASD, Space,
Enter). When bound, recognizing that gesture sends a synthetic key press to whatever
application currently has focus (via `Core/KeySimulator.cs`, using the Win32
`keybd_event` API) - handy for quickly testing "can I drive some other keyboard-controlled
game/app with Kinect gestures" without writing any new code.

Bindings are **saved and restored between sessions** (config.ini keys named
`GestureBinding<GestureType>`, e.g. `GestureBindingSwipeRight=Space`). Pick `(none)` to clear
one; the row's saved value is selected again the next time the page opens, and the log tells you
how many were restored.

## Gestures in the newer modules

- **Space Blaster** uses `PushForward` to fire.
- **Simon Says** uses `HandRaised` (Left/Right), `Jump`, `Crouch`, `LeanLeft`, `LeanRight`
  as its six "buttons" - a good practical test that all six remain distinguishable for
  your body size and distance from the sensor; if the game keeps mis-registering one
  gesture as another, that's your cue to go tune thresholds in Gesture Lab.
- **TV Remote** uses `PushForward` (click), `Jump` (Home), `Crouch` (Back), and all four
  swipe directions (volume/channel) - see docs/TV_REMOTE.md.
- **Robotics Hub**'s teleop does *not* use the one-shot gesture events at all - it reads
  continuous lean offset directly from `EventBus`'s skeleton snapshots every ~100ms, since
  driving a robot needs proportional/held control rather than discrete triggered events.

## The live signal readout (Gesture Lab)

Gesture Lab prints the numbers behind the most recent frame, which turns "gestures don't work"
into an answerable question:

```
player 0x1A2   baseline hip Y 1.021 m   hip dY +0.004 m   lean +0.012 m
thresholds   jump 0.09  crouch 0.12  lean 0.14  swipe 0.28 m at >= 0.55 m/s  push 0.22 m
left hand    dX +0.01  dY +0.00  dZ -0.00   speed 0.31 m/s   above head -0.88 m   wave reversals 0
right hand   dX -0.02  dY +0.01  dZ +0.00   speed 0.28 m/s   above head -0.85 m   wave reversals 0
last gesture: SwipeRight  (0.4s ago)
```

If `lean` reads 0.06 m while the threshold line says 0.14 m, either lean further or lower the
threshold. If `hip dY` never moves at all, the sensor is not seeing your hips (step back, or
check the Skeleton Viewer). "No tracked player" means the recognizer is not receiving a
skeleton in the `Tracked` state.

## Everything you can tune

| Field | Default | Effect |
|---|---|---|
| `SwipeMinDistance` | 0.28 m | travel required for a swipe |
| `SwipeMinSpeed` | 0.55 m/s | below this, motion is a reach, not a swipe |
| `SwipeMaxDuration` | 0.45 s | how much hand history the window keeps |
| `JumpRiseThreshold` | 0.09 m | hip rise that counts as a jump |
| `CrouchDropThreshold` | 0.12 m | hip drop that counts as a crouch |
| `LeanThreshold` | 0.14 m | shoulder-past-hip offset that counts as a lean |
| `PushDepthThreshold` / `PushMinSpeed` | 0.22 m / 0.6 m/s | push detection |
| `HandsUpHeightMargin` | 0.05 m | how far above the head a hand must be |
| `GestureCooldownSeconds` | 0.35 s | per-type debounce |
| `ReArmRatio` | 0.6 | how far back to neutral a sustained gesture must return before re-firing |
| `BaselineFollowAlpha` | 0.02 | how quickly the standing baseline tracks the player |
| `WaveAmplitude` / `WaveDirectionChanges` | 0.07 m / 3 | wave detection |

The five thresholds with sliders in Gesture Lab are persisted to `config.ini` (that page also
has **Restore default thresholds**); everything else lives in code.

**A note on saved values:** the gesture keys carry a schema version (`GestureConfigVersion`).
An earlier build accidentally persisted the sliders' *minimum* values (jump 0.03, crouch 0.03,
lean 0.05, push 0.1), which made a standing player fire gestures continuously in every game.
That version is now detected and replaced with the defaults on first load, and every value read
back is clamped to the slider's legal range - see `docs/TROUBLESHOOTING.md` §4.
