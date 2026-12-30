# DesktopZoomRecorder

[English](README.md) | [简体中文](README.zh-CN.md) | [日本語](README.ja.md) | [한국어](README.ko.md)

A Windows desktop screen recorder (WPF / .NET 8) with click-zoom export: record a selected region of your desktop, automatically capture mouse clicks, then zoom in smoothly around each click when exporting. You can also overlay a custom cursor and click effects. Built for software demos and tutorial videos.

## Features

- Record a fixed region of the desktop, with reusable region presets
- Capture mouse clicks during recording and zoom in around each click on export (zoom factor, duration, lead-in, smoothing, and merge range are all adjustable)
- Smooth mouse-follow: the exported view pans along your mouse movement
- Custom cursor (built-in icons or your own PNG / JPG / ICO) and click-effect styles
- Record system audio (WASAPI loopback) and microphone, with selectable audio devices
- Export preview editor: trim segments, change segment speed, adjust zoom events, audio tracks, and aspect ratio
- Screen capture via Windows Graphics Capture, MP4 encoding with `ffmpeg`

## Requirements

- Windows 10 version 19041 or later
- `ffmpeg`: the installer bundles `ffmpeg.exe`; when running from source, make sure `ffmpeg` is on your PATH or place `ffmpeg.exe` next to the program

## Build from source

Requires the .NET 8 SDK:

```powershell
dotnet build -c Release
dotnet run -c Release
```

See [RELEASE.md](RELEASE.md) for publishing the self-contained Windows x64 build and installer.

## How to use

1. Click "Select recording region" and drag to frame the area you want to record.
2. Adjust the output file, frame rate, click-zoom, cursor, and audio settings as needed.
3. Click "Start recording"; you can pause while recording.
4. Click "Stop recording and open preview", adjust trimming, speed, and zoom events in the preview, then export the MP4.

## License

[MIT](LICENSE)
