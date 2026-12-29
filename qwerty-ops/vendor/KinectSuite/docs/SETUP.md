# Setup Guide

## 1. Hardware

You need an original **Kinect for Xbox 360** sensor *with its external power
supply/adapter*. If your Kinect came bundled with an Xbox 360 console (no separate power
brick, single USB-only cable), you'll need a "Kinect USB AC Adapter" - Xbox 360-only
Kinects that shipped without one draw more power than a PC USB port can supply and will
not enumerate correctly on a PC.

## 2. Install the Kinect for Windows SDK v1.8

This is the important part: **v1.8 is the last SDK version with Kinect for Xbox 360
sensor support.** Kinect SDK v2.x / Kinect for Windows v2 sensor is a completely
different, incompatible product line - do not install that instead.

1. Download "Kinect for Windows SDK v1.8" from Microsoft's download archive
   (search "Kinect for Windows SDK v1.8 download" - Microsoft's official ID for this
   package is 40278).
2. Run the installer **before** plugging in the sensor.
3. Reboot if prompted.
4. Plug in the Kinect sensor (USB + external power). Windows should install drivers
   automatically ("Kinect for Windows Device" should appear cleanly in Device Manager
   with no warning icons).
5. Run "Kinect for Windows Developer Toolkit" (optional but useful) → "Kinect Explorer"
   sample to confirm color/depth/skeleton streams work *before* trying this project -
   that isolates hardware/driver problems from anything in this codebase.

The installer sets an environment variable `KINECTSDK10_DIR` pointing at the install
folder (typically `C:\Program Files\Microsoft SDKs\Kinect\v1.8\`). `KinectSuite.csproj`
references `Microsoft.Kinect.dll` via that variable, so as long as the SDK installed
correctly, the project should locate the assembly without any manual reference fixing.
If Visual Studio still shows a missing-reference warning, close and reopen Visual Studio
(environment variables are read at process start) or verify the variable exists via
`echo %KINECTSDK10_DIR%` in a *new* command prompt.

## 3. Windows version compatibility notes

- Officially, SDK v1.8 supports Windows 7 SP1, Windows 8/8.1, and Windows Embedded
  Standard 7.
- It is commonly reported to install and run on Windows 10 and 11 as well, but this is
  unsupported by Microsoft. If the installer refuses to proceed on a newer Windows
  version, try running the installer in Windows 7/8 compatibility mode
  (right-click the installer → Properties → Compatibility).
- Some newer USB 3.0 controllers have trouble with the Kinect 360's USB 2.0 isochronous
  transfers. If the sensor doesn't enumerate, try a USB 2.0 port, or a powered USB 2.0
  hub, before assuming it's a software problem.

## 4. Building the project

1. Open `KinectSuite.sln` in Visual Studio 2019+.
2. Set the platform target to **x86** first (Solution Configuration dropdown, or
   per-project Build settings) - this matches how most Kinect SDK v1.8 sample apps ship
   and avoids any 32/64-bit native interop mismatches. If you've confirmed x64 works
   fine on your machine, that's also supported by the csproj (`Platforms=x86;x64`).
3. Build (Ctrl+Shift+B). First build restores three NuGet packages (see section 8
   below) - all from nuget.org, so you'll need general internet access (or an internal
   mirror configured) for that first build.
4. Run (F5).

## 5. Troubleshooting

| Symptom | Likely cause / fix |
|---|---|
| "No sensor found" in the app's status bar | Sensor not powered externally, wrong USB port, or drivers not installed - check Device Manager first. |
| Build error: cannot find `Microsoft.Kinect` reference | SDK not installed, or `KINECTSDK10_DIR` not set - reinstall the SDK, reboot, reopen Visual Studio. |
| App builds but throws on startup enabling streams | Another application (Kinect Explorer, a previous run of this app, etc.) still has the sensor open - close it and retry. Only one process can own the sensor's streams at a time. |
| Skeleton tracking is jittery or loses tracking easily | Increase distance from the sensor (ideal range is roughly 1.2m-3.5m for default mode), improve lighting (the color camera needs decent light; depth/skeleton tracking is IR-based and works in the dark, but very strong sunlight/IR sources can interfere), remove reflective/IR-absorbing surfaces from the background. |
| "Near mode" checkbox greyed out in Settings | Expected on a genuine Kinect for Xbox 360 sensor - near mode is a Kinect-for-Windows-sensor-only hardware feature. |
| Games feel unresponsive to jump/lean gestures | Open Gesture Lab and watch the live log while you move - use the threshold sliders to loosen (lower) the relevant threshold until gestures register reliably for your body size/distance from the sensor. |
| "A driver cannot load on this device" / `kinectcamera.sys` security-setting popup | Windows Memory Integrity (Core Isolation) blocking the legacy unsigned driver - see `TROUBLESHOOTING.md` section 2.1 for the full fix. |
| `CS2001` build errors about missing `.g.cs` files, or other build-time compiler errors | See `TROUBLESHOOTING.md` section 1 for root causes and fixes - these are almost always a stale `obj`/`bin` folder, not a real code problem. |

For anything not covered by this table, `TROUBLESHOOTING.md` goes into full detail on
both build-time and runtime issues encountered so far, including exact fixes applied to
this codebase.

## 6. Uninstalling / switching SDK versions

If you ever need the Kinect for Windows v2 SDK for a different (non-Xbox-360) sensor,
uninstall SDK v1.8 first via Windows "Apps & features" - the two SDKs' drivers can
conflict if both are installed simultaneously.

## 7. Arduino / serial hardware

If you're using the Robotics Hub's serial output or the Integrations page's serial test
buttons:

1. Install the Arduino IDE (or PlatformIO, if that's your preference).
2. Open `/arduino/KinectSuiteBridge/KinectSuiteBridge.ino`, adjust the pin numbers at the
   top to match your wiring, and upload it to your board.
3. Note which COM port it enumerated as (Arduino IDE's Tools menu, or Device Manager).
4. In Kinect Suite's Integrations page, refresh the port list, select it, set the baud
   rate to match the sketch (9600 by default), and Connect.
5. Only one application can hold a serial port open at a time - close the Arduino IDE's
   Serial Monitor before connecting from Kinect Suite, and vice versa.

## 8. NuGet packages

This project has three third-party dependencies: `RabbitMQ.Client`, `MQTTnet`, and
`System.Data.SQLite.Core`, all restored automatically from nuget.org on first build. If
you're on a machine without general internet access but with an internal NuGet
feed/mirror, add it via **Tools → NuGet Package Manager → Package Sources** before
building.

- If you don't need RabbitMQ or MQTT at all, you can delete
  `Core/Networking/RabbitMqPublisher.cs` and/or `MqttPublisher.cs` (and their
  `PackageReference` entries in `KinectSuite.csproj`) along with the corresponding
  sections of `IntegrationsSettingsPage` - everything else in the project has zero
  dependency on them.
- If you don't want the SQLite dependency, delete `Core/Data/Database.cs` and
  `Modules/DataExplorerPage.xaml(.cs)`, remove the `System.Data.SQLite.Core`
  `PackageReference`, and remove the Data Explorer's `run_sql_query` tool from
  `Core/Networking/McpServer.cs` (the rest of the MCP server works fine without it) -
  see docs/DATA_AND_AUTOMATION.md.
