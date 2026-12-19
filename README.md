# HubDesk 5.1 for Windows x64

[Download HubDesk.exe](https://github.com/Arminmoh07/HubDesk/releases/download/v5.1.0/HubDesk.exe) · [Release notes](https://github.com/Arminmoh07/HubDesk/releases/tag/v5.1.0)


Use a compatible Google Cast display as a separate Windows desktop or mirror your main screen. HubDesk discovers video receivers on the local network and launches the third-party [DashCast receiver](https://stestagg.github.io/dashcast/). Discovery alone cannot confirm that a device permits DashCast or can play the selected stream.

![Example devices in HubDesk](docs/desktop.png)

## Quick start

Run **HubDesk.exe** on its own. The first GPU session extracts FFmpeg into %LOCALAPPDATA%\HubDesk\Encoders. HubDesk checks its SHA-256 before use and replaces a damaged cache from the embedded copy. You can clear this cache while HubDesk is closed. No Cast app ID is required.

## Use the app

1. Close older HubDesk versions and run **HubDesk.exe**. Allow access to your private network if Windows asks. Keep the PC and display on the same trusted LAN.
2. Select your Cast display. **Test connection** checks TCP 8009, TLS and receiver availability without sharing a screen.
3. Leave **Extend desktop** selected for a separate Windows display. Choose **Mirror main** to share your existing main desktop instead. Enable touch only if you want the display to control Windows.
4. Click **Connect**. This can replace playback on the display. The first extended session may prompt for Windows administrator approval to install the bundled virtual display driver. The app itself is unsigned. Subsequent sessions normally need no elevation.
5. Move an app between screens with **Win + Shift + Left/Right Arrow**. To change the virtual screen’s position, use Windows Display settings, then reconnect if the stream stops.
6. Click **Disconnect** or close the window. When a viewer leaves or stops acknowledging frames, HubDesk ends the stream and detaches the extended screen. In a network outage this may take several seconds.

## Choosing a resolution

Automatic uses the advertised model. Nest Hub gets 1024 × 600, Nest Hub Max gets 1280 × 800 and other displays default to Full HD at 1920 × 1080. This is a starting point, not a measurement of the panel. HD at 1280 × 720 is available for slower devices. The 2560 × 1440 and 3840 × 2160 modes are experimental. In mirror mode the preset limits the stream size. Settings are saved per device on connection.

Start with Extend desktop, GPU video enabled and 60 FPS. Try scrolling or playing a moving video on the extended display. Check the encoder and decoded frame rate in HubDesk. Acknowledgments alone do not measure displayed frames. Disconnect and check that the extra desktop disappears.

HubDesk tries NVIDIA NVENC, Intel Quick Sync and AMD AMF for H.264. If the encoder or browser video features are unavailable, it can fall back to JPEG. For a blank picture or playback failure, disable GPU video and reconnect. If playback stutters, try HD or 30 FPS.

## What stays installed

Upgrading from 4.0 may prompt for administrator permission to add display modes and restart the HubDesk virtual adapter.

The virtual display driver remains available between sessions. HubDesk matches its own device instance, hardware ID and video adapter ID before acting. It reuses an active HubDesk screen or attaches the detached one, and remembers the last layout. It refuses to use a different driver or detach the primary monitor. Mirror mode does not manage any virtual screens.

Windows may still list the disconnected monitor in Settings. It has no desktop area. Forced termination or system failure can bypass cleanup. If this happens, reconnect in Extend mode and disconnect normally, or disconnect only the HubDesk screen in Windows Display settings.

## Troubleshooting

- **No device found** — Use Rescan. Discovery uses local private IPv4 and multicast DNS on UDP 5353. Check guest Wi-Fi and network isolation.
- **TCP 8009 times out** — The service can be advertised even when Cast is stuck. Try another sender. If it also hangs, [restart the Hub](https://support.google.com/googlehome/answer/7072490) by disconnecting power for one minute. Rescan and use Test connection.
- **Viewer cannot connect** — Windows must allow inbound access for this executable from the selected display on the private LAN. The temporary viewer uses one TCP port in the range 49326–49330. Never forward these ports to the internet.
- **Slow stream** — Try 30 or 15 FPS. The 60 FPS setting is a target. The dashboard shows acknowledged frames, estimated video bandwidth and the capture-to-acknowledgment time. Actual refresh and touch response depend on the receiver, network and content. No audio is sent.
- **Touch** — Up to ten simultaneous pointer contacts can be forwarded. Display firmware can intercept gestures, and secure or elevated Windows interfaces may reject input.

## Privacy

The desktop controls are native WPF. No browser or developer registration is needed on the PC. Only the viewer and frame socket are hosted during connection. A single session is bound to the selected device address and a random key. DashCast receives the local URL and session key. Cast certificates and discovery names do not authenticate device identity here. The local HTTP/WebSocket traffic is unencrypted. Use only on a trusted network with trusted devices and keep sensitive windows closed. Touch grants control of the PC.

## Build on Windows

Install the .NET 8 SDK. Download the [pinned FFmpeg LGPL archive](https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/download/autobuild-2026-12-19-13-21/ffmpeg-N-130314-g0fdbea2f63-win64-lgpl.zip) and copy its `bin/ffmpeg.exe` to `vendor/ffmpeg.exe`. This step is only for building from source. The build targets Windows x64 and includes its own runtime.

```powershell
if ((Get-FileHash vendor/ffmpeg.exe).Hash -ne 'CCD1C79386CA4A9EDC71571EE52769B3AAE66618E8E284AE8FF74DBBB8BBD9EE') { throw 'Unexpected FFmpeg binary' }
dotnet restore
dotnet publish -c Release --no-restore
```

The executable is in `bin/Release/net8.0-windows/win-x64/publish`. The build uses WPF, DXGI with a GDI fallback, TurboJPEG and a short-lived Kestrel viewer. Only the bundled driver installer runs elevated.

Run `HubDesk.exe --verify-encoder` to check extraction and invoke FFmpeg without starting a stream. The package uses the win64 LGPL build N-130314-g0fdbea2f63-20261219 from [BtbN](https://github.com/FFmpeg-Builds/FFmpeg-Builds), with [FFmpeg source](https://github.com/FFmpeg/FFmpeg/tree/0fdbea2f63) and license text included in About HubDesk.

## Tests

Use a Windows x64 desktop. The Python tests need Python 3.10 or newer, cryptography and websocket-client. Run one test at a time. The simulated Cast peer uses loopback only. No screen images are written to disk.

```powershell
dotnet build -c Debug
node receiver-test.cjs
python session-test.py cancel
python session-test.py mirror
```

The mirror test captures main desktop frames into memory. The following integration tests require an installed, detached HubDesk virtual display. They change the Windows monitor layout during testing and check for cleanup on a remote disconnect and a local stop, respectively.

```powershell
python session-test.py extend
python session-test.py stop
```

The additional command `python session-test.py video` uses headless Chrome on loopback and needs the detached driver and GPU encoder. It checks 1080p video and cleanup.

## Bundled components

The signed [Virtual Display Driver 26.12.3](https://github.com/VirtualDrivers/Virtual-Display-Driver/releases/tag/26.12.3) x64 ZIP is verified before staging. The INF, DLL and catalog are unchanged. HubDesk generates the settings XML for one display with six selectable resolutions at 60 Hz. The installer uses a dedicated directory under Program Files and device instance `ROOT\HUBDESKDISPLAY\0000`.

The native JPEG encoder comes from [libjpeg-turbo 3.2.2](https://github.com/libjpeg-turbo/libjpeg-turbo/releases/tag/3.2.2). This software is based in part on the work of the Independent JPEG Group. See [third-party notices](vendor/Notices.txt) and About HubDesk. These licenses apply to the included dependencies.
