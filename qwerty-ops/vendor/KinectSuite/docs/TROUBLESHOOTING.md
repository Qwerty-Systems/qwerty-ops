# Troubleshooting

This doc covers problems that have actually come up building and running Kinect
Suite, with root causes and fixes - as opposed to `SETUP.md`'s quick-reference table,
which stays short on purpose. If you hit something not listed here, `SETUP.md` section
5 is the first place to check, then come back here for the deeper cases.

## 1. Build errors

### 1.1 `error CS2001: Source file '...\obj\x86\Debug\net48\Modules\<Page>.g.cs' could not be found`

**Symptom:** `dotnet build` fails with several `CS2001` errors, each pointing at a
missing generated `.g.cs` file for one or more `.xaml` pages under `obj\`. Often only
*some* pages are affected while others in the same folder compile fine.

**Cause:** This is not a source code problem. WPF's XAML markup compiler
(`XamlMarkupCompile`) generates a `.g.cs` file per `.xaml` page as a build step before
`csc` runs. If `obj/` (and sometimes `bin/`) contains stale state from a previous build
under a different configuration - a different `Platform` (`AnyCPU` vs `x86` vs `x64`),
an interrupted/cancelled build, or files carried over from a `git` branch switch -
MSBuild's incremental-build logic can incorrectly treat a subset of pages as
"already up to date" and skip regenerating their `.g.cs`, while `csc` still expects the
file to exist. Because this project's `.csproj` declares `<Platforms>x86;x64</Platforms>`
with no single default, this is especially easy to trigger by building once without
`-p:Platform` and once with it.

**Fix:**

```
# from the folder containing KinectSuite.sln
rmdir /s /q KinectSuite\obj
rmdir /s /q KinectSuite\bin
dotnet restore KinectSuite.sln -p:Platform=x86
dotnet build KinectSuite.sln -c Debug -p:Platform=x86
```

If it still fails after a fully clean `obj`/`bin`, get a verbose log rather than
guessing further:

```
dotnet build KinectSuite.sln -c Debug -p:Platform=x86 -v:diag > build.log
```

then search `build.log` for `MarkupCompilePass` - the real underlying error (a missing
type reference, a bad `x:Class`, etc.) will be in there even when the default-verbosity
`csc` output only shows the downstream `CS2001`.

If `dotnet build` continues to have trouble with this net48/WPF project specifically,
try building from a **Developer Command Prompt for VS** with the full MSBuild toolchain
instead of the `dotnet` CLI host:

```
msbuild KinectSuite.sln /p:Configuration=Debug /p:Platform=x86
```

### 1.2 `error CS1061: 'ItemsControl' does not contain a definition for 'Content'`

**Where:** `Modules/GestureLabPage.xaml.cs`, in the constructor, on
`BindingsList.Content = panel;`

**Cause:** `Modules/GestureLabPage.xaml` originally declared
`<ItemsControl x:Name="BindingsList"/>`. `ItemsControl` only exposes `ItemsSource`/
`Items` for a collection of child items via templating - it has no `Content` property.
The code-behind, however, builds one single `StackPanel` (`panel`) containing all the
gesture-to-key-binding rows and assigns it wholesale, which is a `ContentControl`
pattern, not an `ItemsControl` one.

**Fix applied:** changed the element in `GestureLabPage.xaml` to
`<ContentControl x:Name="BindingsList"/>`. No code-behind changes were needed since
`ContentControl.Content` accepts any single `UIElement`, which is exactly what `panel`
is.

*(If you ever want each binding row to be a proper virtualized/templated item instead
of one big hand-built panel, that would be a larger refactor to actually use
`ItemsControl` with an `ItemTemplate` and an `ObservableCollection` as
`ItemsSource` - worth doing eventually, but out of scope for just getting the build
green.)*

### 1.3 `error CS0104: 'Path' is an ambiguous reference between 'System.Windows.Shapes.Path' and 'System.IO.Path'`

**Where:** `Modules/RecorderPage.xaml.cs`, three call sites: `RecordButton_Click`,
`RefreshList`, `Play_Click`.

**Cause:** The file has both `using System.IO;` and `using System.Windows.Shapes;`.
The latter is genuinely needed elsewhere in the same file for the `Line` and `Ellipse`
shapes drawn on `PreviewCanvas` - so it can't just be removed. But `System.Windows.Shapes`
also defines a `Path` class (the shape), which collides with `System.IO.Path` (the
file-path helper) that the three call sites actually mean (`Path.GetFileName`,
`Path.Combine`).

**Fix applied:** left both `using` directives in place, and fully qualified the three
ambiguous call sites as `System.IO.Path.GetFileName(...)` and
`System.IO.Path.Combine(...)`. This is the standard way to resolve a genuine two-sided
ambiguity without losing either namespace - the alternative (a `using IOPath =
System.IO.Path;` alias at the top of the file) is equivalent if you'd rather not repeat
`System.IO.` at each call site.

### 1.4 Remaining build warnings (non-blocking)

These do not fail the build and can be left as-is, but are noted here for completeness:

| Warning | Location | What it means |
|---|---|---|
| `CS8321: The local function 'Handler' is declared but never used` | `Core/Tv/WebOsTvClient.cs:130` | A local function was defined but never invoked - either dead code left over from a refactor, or it was meant to be wired up as a callback/event handler and the wiring got dropped. Needs a source read to tell which; safe to ignore for now. |
| `CS0169: The field 'DangerSurfPage._lanePixelX' is never used` | `Games/DangerSurf/DangerSurfPage.xaml.cs:31` | A field is written nowhere and read nowhere (or declared and never touched at all) - likely a leftover from an earlier version of the lane-tracking logic. Safe to delete if you want a clean warnings list, no functional impact either way. |

## 2. Runtime: driver / hardware issues

### 2.1 "A driver cannot load on this device" - `kinectcamera.sys`

**Symptom:** Windows' Program Compatibility Assistant pops up (usually right after
plugging in the Kinect, or on first launch of the app) with:

> A driver cannot load on this device
> Driver: kinectcamera.sys
> A security setting is preventing this driver from loading. You'll need to adjust
> your settings to load this driver.

**Cause:** This is unrelated to the Kinect Suite codebase or build - it's a Windows/OS
issue. `kinectcamera.sys` is part of the Kinect for Windows SDK v1.8 driver package,
which predates modern Windows driver-signing requirements and is not WHQL-certified
against current Windows 10/11 security features. The most common blocker is **Memory
Integrity** (Core Isolation / HVCI), which enforces stricter kernel-driver signature
checks than standard Driver Signature Enforcement and blocks legacy unsigned/older-signed
drivers like this one outright. Secure Boot state and elevation during SDK install can
also be contributing factors.

**Fix, in order of most-to-least likely to be the actual cause:**

1. **Turn off Memory Integrity.** Windows Security → Device security → Core isolation
   details → Memory integrity → Off → restart. This resolves the large majority of
   cases, since HVCI is specifically what blocks legacy unsigned drivers like this one.
2. **Reinstall the Kinect SDK/runtime elevated.** Uninstall "Kinect for Windows SDK
   v1.8" and "Kinect for Windows Runtime" via Settings → Apps, reboot, then right-click
   the installer and choose "Run as administrator" before reinstalling. A driver
   install that didn't run elevated can leave `kinectcamera.sys` registered in the
   driver store without being properly trusted.
3. **Check Secure Boot.** If turning off Memory Integrity alone doesn't fix it, and
   Secure Boot is enabled in UEFI/BIOS, try temporarily disabling Secure Boot and
   rebooting to confirm whether that's the actual blocker before deciding whether to
   leave it off long-term.
4. **Confirm the driver's actual state.** From an elevated PowerShell:
   `Get-WindowsDriver -Online -All | Where-Object {$_.OriginalFileName -like
   '*kinectcamera*'}` to see whether Windows has it installed at all, and check
   Device Manager for a yellow warning icon under "Kinect for Windows" / "Cameras" -
   a Code 52 there specifically confirms a signature problem (as opposed to a missing
   driver or a hardware/power fault).
5. **Rule out hardware/power as a red herring.** Kinect v1 needs its own external
   power (see `SETUP.md` section 1) and works best on a native USB 2.0 controller.
   If the driver still won't load after the above steps, try reseating the
   power+USB breakout cable and a different (ideally USB 2.0) port, since a
   power/enumeration failure can sometimes surface through the same Program
   Compatibility Assistant dialog.

Once `kinectcamera.sys` loads cleanly, "Kinect for Windows Device" should show in
Device Manager with no warning icon, and Kinect Explorer (see `SETUP.md` step 2.5)
should show live color/depth/skeleton streams without errors.

## 3. Runtime app crashes

### 3.1 `"An unexpected error occurred"` > details `Object reference not set to an instance of an object` (on navigating to Gesture Lab / Point Cloud)

**Symptom:** Clicking **Gesture Lab** or **Point Cloud** in the sidebar throws a modal
dialog:

> Kinect Suite - Error
> An unexpected error occurred:
> Exception has been thrown by the target of an invocation.
> Details: Object reference not set to an instance of an object.
> The application will try to continue running.

**Where:** `Modules/GestureLabPage.xaml.cs -> Threshold_Changed` (and the identical
shape in `Modules/PointCloudViewerPage.xaml.cs -> Density_Changed`).

**Cause:** This is a `TargetInvocationException` wrapping a `NullReferenceException`.
WPF raises `Slider.ValueChanged` *during XAML load*: when `Minimum`/`Maximum` are
applied via the BAML writer (`System.Xaml`/`WpfMemberInvoker`, which sets properties
through reflection), the slider coerces its default `Value` into the new
`[Minimum, Maximum]` range, which raises `ValueChanged`. The code-behind handlers run
before `EndInit()` completes - i.e. before the *sibling* `Slider`/`Canvas` fields have
been wired up by `InitializeComponent()`. `Threshold_Changed` only null-guarded
`SwipeDistSlider` and then dereferenced `JumpSlider`/`CrouchSlider`/`LeanSlider`/
`PushSlider`; `Density_Changed` unconditionally called `RebuildPool()`, which touches
`PointCanvas`. The first of those fields to be read while still null throws NRE, and
because the trigger (`SetValue`) was reflection-based, WPF wraps it in
`TargetInvocationException` ("thrown by the target of an invocation").

Note this is a *load-time* crash, so it reproduces whether or not a Kinect is
plugged in - the dialog appears the moment the page is navigated to, before any frame
data arrives.

**Fix applied:** guard both handlers so they no-op until the page finishes loading:

```csharp
private void Threshold_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
{
    if (!IsInitialized) return;          // ignore pre-load coercion notifications
    _engine.SwipeMinDistance = SwipeDistSlider.Value;
    ...
}
```

```csharp
private void Density_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
{
    if (!IsInitialized) return;          // ignore pre-load coercion notifications
    _step = Math.Max(2, (int)e.NewValue);
    RebuildPool();
}
```

`IsInitialized` becomes `true` only after `EndInit()` completes (i.e. after
`InitializeComponent()` returns in the constructor, when every `x:Name` field is wired),
so real user-driven value changes still run the handlers normally while the spurious
coercion notifications from `Minimum`/`Maximum` assignment during BAML parse are skipped.

**Reproducing the stacktrace locally (no hardware needed):** the same exception can be
forced without a Kinect by navigating to either page; the NRE is triggered purely by
the XAML load, not by frame data. To capture the full trace, wrap navigation in a
try/catch and print `.ToString()` (which includes the `InnerException` chain) - the
top frame is `RangeBase.OnMinimumChanged -> OnValueChanged -> <handler>`.

## 4. Gestures fire constantly, or never fire at all

**Symptom:** gestures trigger on their own while you are just standing there - Flappy Bird's
bird flaps non-stop, Danger Surf changes lanes by itself, the pre-game menu scrolls and activates
a card without you. Or the opposite: nothing you do is ever recognized.

**Where:** `%AppData%\KinectSuite\config.ini` - the `Gesture*Threshold` keys.

**Cause (the one that was actually happening):** an earlier build's Gesture Lab wrote the
*slider minimums* into the config file (jump 0.03, crouch 0.03, lean 0.05, push 0.1) and saved
them as if they were your settings. Its constructor set `SwipeDistSlider.Value`, which raised
`ValueChanged`; the handler then read *all five* sliders - four of them still at their load-time
value, i.e. their minimum - pushed those into the engine and persisted them. Every game loads
those numbers at startup, so with `LeanThreshold = 0.05 m` the ordinary shoulder-over-hip offset
of a standing person exceeds the threshold continuously, and with `JumpRiseThreshold = 0.03 m`
every small bob registers as a jump.

**Fix applied:** Gesture Lab now ignores the value changes it causes itself while loading
(`_slidersReady`), and gesture settings are versioned - a file written by the buggy build is
detected (`GestureConfigVersion` < 2), its values are discarded in favour of the defaults, and
every value read afterwards is clamped to the slider's legal range (NaN/infinite rejected).

**What you need to do:** nothing. The first launch of the fixed build heals the file. If you want
to confirm, open **Gesture Lab** - the new *Live signal readout* prints the thresholds actually in
force next to the live measurements - or press **Restore default thresholds**.

## 5. Voice control never starts, or never hears you

**Symptom:** **Start Listening** reports an error straight away, or the recognition log stays
empty forever.

**Causes, in the order the engine now checks them:**

1. **No recognizer at all.** `SpeechRecognitionEngine.InstalledRecognizers()` is empty - add an
   en-* Windows language pack, or install the Microsoft Speech Platform Runtime.
2. **No Kinect-tuned acoustic model.** This is the common case: it only ships with the SDK's
   optional Speech Platform components, and a typical machine (including the one this was
   developed on) has just `MS-1033-80-DESK`. The engine used to *refuse to start* here. It now
   falls back to the installed en-* recognizer, logs a warning saying so, and tells you what to
   install for the better model.
3. **No sensor, or a sensor another app already holds.** The Kinect mic array is preferred when
   the sensor is running; otherwise the default recording device is used, so the feature still
   works without a Kinect.
4. **Phrases that sound alike.** A fixed-phrase grammar matches best with short, distinct phrases
   ("go home", "volume up"). Anything below the confidence floor is reported as
   `(unclear: ...)` instead of firing an action.

**Where to look:** the Voice Control page logs a `diagnostics:` block the first time you open it -
which recognizers are installed, which one will be used, and which audio path (Kinect mic array
vs default device). The confidence floor is editable there and persisted. The "type a phrase" box
pushes a phrase through exactly the same code path as speech, which separates "the recognizer
can't hear me" from "my binding is wrong".

## 6. The AI assistant does not answer

See `docs/AI.md` §6 - the two usual causes are Ollama not running (`ollama serve`) and a model
that was never pulled (`ollama list`, then `ollama pull <model>`). The **Integrations → AI
assistant → Save and test connection** button reports the endpoint's own error text, which is
usually the whole answer.

## 7. Automation rules do nothing

**Symptom:** you add a rule on the **Automation** page ("when I wave right, POST to this webhook"),
the page says it is running, you wave, and nothing happens - no entry in the automation log.

**Cause:** `AutomationEngine` fires rules from `EventBus`'s gesture stream, and `EventBus` is
opt-in by design (it is what the ROS/RabbitMQ/MQTT forwarders and the recorder also read from, so
a stock install does not broadcast anything). Nothing started it, so the rules subscribed to a bus
that was never running - the page's "Running - watching every gesture in the app" only reflected
`AutomationEngine.IsRunning`, not whether it actually had a gesture source.

**Fix applied:** `AutomationEngine.Start()` now starts the event bus as well (enabling automation
*is* opting in to gesture events), `Stop()` unsubscribes but deliberately leaves the shared bus
running for the recorder/teleop, and the page reports the truth: if the bus is not live it says
so instead of claiming to be watching gestures. There is also a new `IsWatchingGestures` property
if you are poking at this from code.

**Related:** the same bus is what feeds `get_recent_gestures` over MCP and the local HTTP API, so
"gesture history is empty" has the same root cause - press **Start Event Bus** on the Integrations
page (or start Automation, which now does it for you).

## 8. There is no sound in the games

**Symptom:** a game plays fine but is completely silent - no hit, no score, no game-over sound.

**Cause (the one that was actually happening):** sound effects used to be Windows' four
*system* sounds (`SystemSounds.Asterisk`, `Beep`, `Exclamation`, `Hand`, `Question`). Those
follow the Windows sound scheme, and any machine set to "No Sounds" (a common default, and the
default on many OEM images) is silent no matter what the app does. They were also never game
feedback - every event played one of four alert noises.

**Fix applied:** effects are now synthesized as real PCM audio
(`Core/Audio/ToneSynth.cs`) and played through `SoundPlayer` (`Core/Audio/SoundManager.cs`), one
distinct sound per event (hit, slice, score, miss, life lost, countdown, flap, jump, shoot,
power-up, round end, duel win/lose, badge unlock, menu move/select/back). Nothing is bundled and
nothing depends on the Windows sound scheme.

**Check it in this order:**

1. **Settings → "Test sound"** - plays a hit and a score. If you hear those, the suite is fine and
   the problem is elsewhere (game volume, a muted device).
2. **Settings → Volume** - make sure it isn't at 0%. The value is stored as `SoundVolume` in
   `config.ini` and the samples are re-rendered when you move the slider.
3. **Settings → "Sound effects"** checkbox - i.e. `SoundEffectsEnabled=True`. Games honour this
   everywhere through `SoundManager.Play`.
4. **Windows**: your default playback device, and the per-app volume in the Windows volume mixer
   (right-click the speaker icon).
5. Wrong sound for an event? Drop your own WAV at
   `%AppData%\KinectSuite\Sounds\<EventName>.wav` - see `docs/GAMES.md` §Sound.
