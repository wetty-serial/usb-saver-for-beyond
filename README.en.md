# USB Saver for Beyond

[日本語](README.md)

Plugging a USB device such as a VIVE Facial Tracker into the Bigscreen Beyond 2e's USB port can cause the headset's board to heat up during use, leading to tracking dropouts and frame drops that worsen over time. USB Saver for Beyond is a Windows app aimed at addressing this instability. It reduces load by turning off unused cameras (the USB face camera and built-in eye cameras) based on your VRChat state, while automatically adjusting the fan speed to cool the board. This is an unofficial tool and is not affiliated with Bigscreen, Inc.

![Alone in a world: cameras off, fan 100%. Someone joins: cameras on. Mic muted: fan 100%. Board at 75 °C or higher: face camera off.](docs/how_en.png)

![USB Saver for Beyond](docs/screen_en.png)

## Requirements

- Bigscreen Beyond 2e (the only model tested)
- Windows 11
- SteamVR and the official Bigscreen Beyond utility
- VRChat
- Optional: a USB face camera, such as the VIVE Facial Tracker

## Installation and setup

Download `UsbSaverForBeyond-Setup-<version>.exe` from [Releases](https://github.com/wetty-serial/usb-saver-for-beyond/releases) and run it. No administrator rights or extra dependencies are needed. Because the installer is not signed, Windows may show a warning; choose "More info" and then "Run anyway".

The app lives in the system tray. Once SteamVR has run while the app is open, the app starts together with SteamVR from then on. It has a single screen available both as a desktop window and as a panel in the SteamVR dashboard, where you can operate it with the controller laser. The interface uses Japanese on Japanese Windows and English otherwise.

Fan control works right away. Switching cameras requires a one-time setup for each camera using the "Set up" button in the app:

- The face camera setup asks for administrator permission once on the PC screen. It puts a small helper program that switches the camera into `C:\Program Files\UsbSaverForBeyond`. This is not needed if you use a VIVE Facial Tracker through SRanipatch.
- The eye camera setup restarts the official utility once, pausing eye tracking for about 10 seconds. It relies on the utility's option to run eye tracking only while a chosen app is open, so the utility will report that it is waiting for a VR app while the camera is off. That is normal. Removing the setup restores your previous setting.

## How it works

By default, the app follows these rules. Every rule can be turned off and every threshold can be changed. Because the fan only runs at full speed when the microphone is not in use, it stays quieter while you talk.

| Condition | Action |
| --- | --- |
| Muted, changing worlds, AFK, or VRChat not running | Fan 100% |
| Alone in a world for 30 seconds | Fan 100%, face and eye cameras off (restored when someone joins) |
| Board temperature expected to reach the limit within 5 minutes | Fan 80% |
| Board temperature 75 °C or higher, or tracking loss 8% or higher | Face camera off (for at least 5 minutes and until the value recovers) |
| Otherwise | Fan 60% |

When frame drops exceed 20%, the app turns off the cameras that are set to stop under heavy load (the face camera by default) for about 40 seconds and compares the result. It keeps them off only if that helped twice in a row; otherwise it leaves them on.

Both the fan and the cameras can also be controlled manually. When the app or SteamVR closes, the cameras turn back on and the fan returns to the speed set in the official utility.

## Updating and uninstalling

When a new version is available, an "Update" button appears in the "App settings" tab. Your settings are kept across updates.

To uninstall, use Windows Settings → Apps → Installed apps. The camera setup is removed as part of uninstalling. Settings remain in `%APPDATA%\UsbSaverForBeyond`.

## Building from source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download) and [Inno Setup 6](https://jrsoftware.org/isdl.php).

```powershell
dotnet test tests
.\build.ps1
```

`dotnet test tests` runs the test suite without touching real hardware. `.\build.ps1` outputs the installer to `dist\`.

## Issues and license

Report bugs on GitHub Issues; there may not be a reply. Pull requests are not accepted.

Licensed under GPL-3.0 ([LICENSE](LICENSE)). The bundled `openvr_api.dll` is by Valve under BSD-3-Clause ([lib/openvr-LICENSE.txt](lib/openvr-LICENSE.txt)). The licenses of .NET, Vortice.Windows and SharpGenTools, which the installer includes, are in [lib/licenses](lib/licenses).
