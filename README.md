# HubDesk

A native Windows x64 app that turns a Google Nest Hub into an extended desktop or a mirror of the main display. HubDesk discovers displays with mDNS and uses the third-party [DashCast receiver](https://stestagg.github.io/dashcast/) to open a local viewer.

![HubDesk desktop app with an example device](docs/desktop.png)

[Download HubDesk.exe for Windows x64](https://github.com/Arminmoh07/HubDesk/releases/latest/download/HubDesk.exe) · [Release notes](https://github.com/Arminmoh07/HubDesk/releases/latest)

## Use the app

1. Close older HubDesk versions and run **HubDesk.exe**. Allow access to your private network if Windows asks. Keep the PC and Nest Hub on the same trusted LAN.
2. Select a Nest Hub. **Test connection** checks TCP 8009, TLS and receiver availability without sharing a screen.
3. Leave **Extend desktop** selected for a separate Windows display. Choose **Mirror main** to share your existing main desktop instead. Enable touch only if you want the Hub to control Windows.
4. Click **Connect**. This can replace playback on the Hub. The first extended session may prompt for Windows administrator approval to install the bundled virtual display driver. The app itself is unsigned. Subsequent sessions normally need no elevation.
5. Move an app between screens with **Win + Shift + Left/Right Arrow**. To change the virtual screen’s position, use Windows Display settings, then reconnect if the stream stops.
6. Click **Disconnect** or close the window. When a viewer leaves or stops acknowledging frames, HubDesk ends the stream and detaches the extended screen. In a network outage this may take several seconds.

## What stays installed

The virtual display driver remains available between sessions. HubDesk matches its own device instance, hardware ID and video adapter ID before acting. It reuses an active HubDesk screen or attaches the detached one, and remembers the last layout. It refuses to use a different driver or detach the primary monitor. Mirror mode does not manage any virtual screens.

Windows may still list the disconnected monitor in Settings. It has no desktop area. Forced termination or system failure can bypass cleanup. If this happens, reconnect in Extend mode and disconnect normally, or disconnect only the HubDesk screen in Windows Display settings.

## Troubleshooting

- **No device found** — Use Rescan. Discovery uses local private IPv4 and multicast DNS on UDP 5353. Check guest Wi-Fi and network isolation.
- **TCP 8009 times out** — The service can be advertised even when Cast is stuck. Try another sender. If it also hangs, [restart the Hub](https://support.google.com/googlehome/answer/7072490) by disconnecting power for one minute. Rescan and use Test connection.
- **Viewer cannot connect** — Windows must allow inbound access for this executable from the selected Hub on the private LAN. The temporary viewer uses one TCP port in the range 49326–49330. Never forward these ports to the internet.
- **Slow stream** — Try 30 or 15 FPS. The 60 FPS setting is a target. The dashboard shows acknowledged frames, estimated video bandwidth and the capture-to-acknowledgment time. Actual refresh and touch response depend on the Hub, network and content. No audio is sent.
- **Touch** — Up to ten simultaneous pointer contacts can be forwarded. Hub firmware can intercept gestures, and secure or elevated Windows interfaces may reject input.

## Privacy

The desktop controls are native WPF. No browser or developer registration is needed on the PC. Only the viewer and frame socket are hosted during connection. A single session is bound to the selected device address and a random key. DashCast receives the local URL and session key. Cast certificates and discovery names do not authenticate device identity here. The local HTTP/WebSocket traffic is unencrypted. Use only on a trusted network with trusted devices and keep sensitive windows closed. Touch grants control of the PC.

## Build on Windows

Install the .NET 8 SDK. The build targets Windows x64 and includes its own runtime.

```powershell
dotnet restore
dotnet publish -c Release --no-restore
```

The executable is in `bin/Release/net8.0-windows/win-x64/publish`. The build uses WPF, DXGI with a GDI fallback, TurboJPEG and a short-lived Kestrel viewer. Only the bundled driver installer runs elevated.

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

## Bundled components

The signed [Virtual Display Driver 26.12.3](https://github.com/VirtualDrivers/Virtual-Display-Driver/releases/tag/26.12.3) x64 ZIP is verified before staging. The INF, DLL and catalog are unchanged. HubDesk generates the settings XML for one 1024 × 600 or 1280 × 800 display at 60 Hz. The installer uses a dedicated directory under Program Files and device instance `ROOT\HUBDESKDISPLAY\0000`.

The native JPEG encoder comes from [libjpeg-turbo 3.2.2](https://github.com/libjpeg-turbo/libjpeg-turbo/releases/tag/3.2.2). This software is based in part on the work of the Independent JPEG Group. See [third-party notices](vendor/Notices.txt) and About HubDesk. These licenses apply to the included dependencies.

