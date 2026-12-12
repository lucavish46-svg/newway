# PhoneCam — phone as a PC webcam (like iVCam, free)

Windows client for the [Webcam](https://github.com/lucavish46-svg/webcam-app) Android app.
The phone streams; this app shows it and (from Milestone 2) exposes it as a system
virtual camera — no OBS needed.

## Install (Milestone 1 — preview)

1. Download **`PhoneCam-win-x64.zip`** from the [Releases page](https://github.com/lucavish46-svg/webcamfinal/releases)
   (built automatically on every change).
2. Right-click the zip → **Extract all**.
3. Run **`PhoneCam.exe`**.

## Use

1. Start the **Webcam** app on the phone (it starts streaming on its own).
2. **USB mode (recommended):** enable USB debugging on the phone, plug it in,
   then click **USB connect** in PhoneCam — it finds the phone and fills the URL.
   **Wi-Fi mode:** type the `rtsp://<phone-ip>:8554/` URL shown on the phone's screen.
3. Click **Start** — the phone's picture appears in the window.

## Roadmap

- **M1 (done)** — stream receiver + live preview, USB + Wi-Fi connect
- **M2** — "PhoneCam Virtual Camera" driver: apps like WhatsApp/Meet/Zoom pick it as a camera
- **M3** — "PhoneCam Virtual Microphone": phone's voice as a system mic
- **M4** — polish: auto-reconnect, tray mode, auto phone discovery

## Building from source

Requirements: .NET 8 SDK (Windows). The CI builds everything automatically.

```powershell
dotnet publish pc-client/PhoneCam/PhoneCam.csproj -c Release -r win-x64 --self-contained true
```

Built on FFmpeg (LGPL/GPL depending on build) and Google platform-tools (adb).
