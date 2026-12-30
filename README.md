# DesktopZoomRecorder

Windows 桌面录屏工具（WPF / .NET 8）：录制选定区域，自动记录鼠标点击，导出时在点击处平滑放大，并可叠加自定义鼠标指针和点击特效。适合录制软件演示、教程类视频。

A Windows desktop screen recorder (WPF / .NET 8) with click-zoom export: it records a selected region and your mouse clicks, then zooms in smoothly around each click when exporting.

## 功能

- 选择桌面固定区域录制，支持固定区域预设
- 记录录制期间的鼠标点击，导出时按点击位置自动放大（倍数、时长、提前量、平滑、合并范围可调）
- 鼠标平滑跟随：导出时画面按鼠标轨迹移动
- 自定义鼠标指针（内置图标或上传 PNG / JPG / ICO）与点击特效样式
- 录制本机音频（WASAPI loopback）和麦克风，可选择音频设备
- 导出预览编辑：裁剪片段、变速片段、缩放事件、音轨调整、画面比例
- 基于 Windows Graphics Capture 捕获画面，使用 `ffmpeg` 编码导出 MP4

## 运行要求

- Windows 10 19041 或更高版本
- `ffmpeg`：安装版会自带 `ffmpeg.exe`；从源码运行时需保证命令行可直接执行 `ffmpeg`，或把 `ffmpeg.exe` 放到程序目录

## 从源码构建

需要 .NET 8 SDK：

```powershell
dotnet build -c Release
dotnet run -c Release
```

发布 Windows x64 自包含版本与安装包的流程见 [RELEASE.md](RELEASE.md)。

## 使用方式

1. 点击“选择录制区域”，框选要录制的桌面区域。
2. 按需调整输出文件、帧率、点击放大、鼠标和音频设置。
3. 点击“开始录制”，录制中可暂停。
4. 点击“停止录制并打开预览”，在预览中调整裁剪、变速和缩放事件后导出 MP4。

## License

[MIT](LICENSE)
