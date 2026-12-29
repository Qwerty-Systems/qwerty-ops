# LG webOS TV Remote

Controls any LG Smart TV running webOS (the platform LG has shipped across its "UA",
"UB", "UH", "SK", "NANO", "OLED" etc. model lines for years - including 65" UA80-series
sets) over your local network, using the same second-screen protocol LG's own "LG
ThinQ" / "LG TV Plus" phone apps use.

## How it works

1. **Command socket** - `ws://<tv-ip>:3000/`. After connecting, the app sends a
   `register` request with a permissions "manifest". The TV shows an on-screen pairing
   prompt the first time; once you accept it, the TV returns a persistent `client-key`
   that's saved to `%AppData%\KinectSuite\config.ini` so future connections don't need
   the prompt again.
2. **Pointer socket** - after registering, the app requests
   `ssap://com.webos.service.networkinput/getPointerInputSocket`, which returns a *second*
   WebSocket URL. That socket uses a small plain-text protocol (not JSON) for mouse-style
   move/click/button events - this is genuinely how the Magic Remote's point-and-click
   cursor works under the hood.

Both sockets are plain, unencrypted, LAN-only WebSocket connections - the TV only
accepts them from devices already on your network, which is the same trust model the
official remote apps use.

## Setup

1. On the TV: **Settings → All Settings → Network → Wi-Fi (or Wired) Connection** to find
   its IP address. Consider setting a DHCP reservation on your router so the IP doesn't
   change later.
2. On the TV: **Settings → General → Mobile TV On** (naming varies by firmware version) -
   this is the "LG Connect Apps" / mobile-app-control toggle; it needs to be on for any
   second-screen app (including this one) to be allowed to pair at all.
3. In Kinect Suite's TV Remote page, enter the IP and click **Connect & Pair**.
4. Accept the prompt that appears on the TV screen.
5. You're paired - future connections are silent (no prompt) as long as the saved
   `client-key` is still valid (it can be invalidated if you factory-reset the TV, or
   remove the app's pairing from **Settings → General → Devices connected to this TV**).

## Gesture mapping

| Gesture | Action |
|---|---|
| Move right hand | Move on-screen pointer |
| Push hand toward the TV | Click |
| Jump | Home |
| Crouch | Back |
| Swipe up / down | Volume up / down |
| Swipe left / right | Channel down / up |

Toggle "Enable gesture remote" on the TV Remote page to turn this on - manual buttons
work regardless, so you can drive the TV from the UI alone without standing in front of
the sensor.

## About the quick-launch app IDs

App IDs on webOS (`netflix`, `youtube.leanback.v4`, `amazon`, etc.) are not perfectly
standardized across every firmware version/region, since LG and content partners have
changed them over the years. If a quick-launch button opens the wrong thing (or nothing),
here's how to find the exact ID for your TV:

1. Enable **Developer Mode** on the TV (search "LG Developer Mode" in the TV's own app
   store, install it, follow the on-screen activation steps - free, no jailbreak
   involved).
2. With Developer Mode active, LG's `ares-cli` tools (part of the free
   [webOS TV SDK](https://webostv.developer.lge.com/)) can list installed apps:
   `ares-install --device <device> --list` or query via the same `ssap://` protocol
   this app uses: send a request to `ssap://com.webos.applicationManager/listApps` over
   the command socket and read the `id` field of the app you want from the response.
3. Update the app ID string passed to `LaunchAppAsync(...)` in
   `Modules/TvRemotePage.xaml.cs`, or bind a Voice Control command with action type
   "TV command" and value `launch:<the-id-you-found>`.

## Troubleshooting

| Symptom | Likely cause |
|---|---|
| Connect hangs / times out | Wrong IP, TV is on a different VLAN/subnet than your PC, or "Mobile TV On" is disabled. |
| Pairing prompt never appears | Some firmware only shows the prompt while the TV's currently-selected input allows it - try with the TV on its home screen rather than a specific HDMI input. |
| Pointer moves but clicks do nothing | Confirm `HasPointerControl` is true (check Integrations/TV Remote status) - the pointer socket sometimes takes an extra second to establish after pairing; try again after a couple of seconds. |
| Buttons work, pointer doesn't | Some older webOS versions have a shorter list of supported pointer socket commands - `SendButtonAsync` (HOME/BACK/volume/channel) is the more universally-supported path if pointer control misbehaves on your specific model/firmware. |
