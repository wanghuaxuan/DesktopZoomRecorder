using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using WinRT;
using DesktopZoomRecorder.Interop;
using DesktopZoomRecorder.Models;

namespace DesktopZoomRecorder.Services;

public sealed class WindowsGraphicsCaptureRecorder : IDisposable
{
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private Process? _process;
    private Task<string>? _stderrReader;
    private IDirect3DDevice? _device;
    private GraphicsCaptureItem? _item;
    private Direct3D11CaptureFramePool? _framePool;
    private GraphicsCaptureSession? _session;
    private Stopwatch _clock = new();
    private TimeSpan _frameInterval;
    private TimeSpan _lastFrameTime = TimeSpan.MinValue;
    private bool _isStopping;
    private int _width;
    private int _height;
    private int _cropLeft;
    private int _cropTop;
    private int _cropWidth;
    private int _cropHeight;
    private Exception? _frameWriteException;
    private Action? _captureStarted;
    private int _captureStartedSignaled;

    public async Task StartAsync(
        ScreenRegion region,
        IntPtr windowHandle,
        string outputPath,
        int fps,
        bool captureSystemCursor,
        string? systemAudioDeviceName,
        string? microphoneDeviceName,
        Action? captureStarted = null,
        CancellationToken cancellationToken = default)
    {
        if (_process is { HasExited: false })
        {
            throw new InvalidOperationException("录制进程已经在运行。");
        }

        if (!GraphicsCaptureSession.IsSupported())
        {
            throw new InvalidOperationException("当前系统不支持 Windows Graphics Capture。需要 Windows 10 1903 或更高版本。");
        }

        _device = Direct3D11Helper.CreateDevice();
        _item = windowHandle != IntPtr.Zero
            ? CaptureItemFactory.CreateForWindow(windowHandle)
            : CaptureItemFactory.CreateForMonitor(region);
        _width = Math.Max(2, _item.Size.Width);
        _height = Math.Max(2, _item.Size.Height);
        ConfigureCrop(region, windowHandle != IntPtr.Zero);
        _frameInterval = TimeSpan.FromSeconds(1.0 / Math.Clamp(fps, 5, 120));
        _lastFrameTime = TimeSpan.MinValue;
        _frameWriteException = null;
        _captureStarted = captureStarted;
        _captureStartedSignaled = 0;
        _isStopping = false;

        await Task.CompletedTask;
        var audioDevices = ResolveAudioDevices(systemAudioDeviceName, microphoneDeviceName);
        StartFfmpeg(outputPath, fps, audioDevices);

        _framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
            _device,
            DirectXPixelFormat.B8G8R8A8UIntNormalized,
            2,
            _item.Size);
        _session = _framePool.CreateCaptureSession(_item);
        TrySetCursorCapture(_session, captureSystemCursor);
        _framePool.FrameArrived += OnFrameArrived;
        _clock = Stopwatch.StartNew();
        _session.StartCapture();

        await Task.Delay(500, cancellationToken);
        if (_process?.HasExited == true)
        {
            var error = _stderrReader is null ? string.Empty : await _stderrReader;
            throw new InvalidOperationException($"ffmpeg 启动失败: {error}");
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        _isStopping = true;
        _framePool?.Dispose();
        _session?.Dispose();
        _framePool = null;
        _session = null;
        _item = null;

        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            if (_process is { HasExited: false })
            {
                await _process.StandardInput.BaseStream.FlushAsync(cancellationToken);
                _process.StandardInput.Close();
            }
        }
        finally
        {
            _writeLock.Release();
        }

        if (_process is not null)
        {
            await _process.WaitForExitAsync(cancellationToken);
            var errorOutput = _stderrReader is null ? string.Empty : await _stderrReader;
            var exitCode = _process.ExitCode;
            _process.Dispose();
            _process = null;
            _stderrReader = null;

            if (_frameWriteException is not null)
            {
                throw new InvalidOperationException("Windows Graphics Capture 写入录制帧失败。", _frameWriteException);
            }

            if (exitCode != 0)
            {
                throw new InvalidOperationException($"Windows Graphics Capture 编码失败，退出码 {exitCode}: {errorOutput}");
            }
        }

        _device?.Dispose();
        _device = null;
        _isStopping = false;
    }

    public void Dispose()
    {
        _isStopping = true;
        _framePool?.Dispose();
        _session?.Dispose();
        _device?.Dispose();
        if (_process is { HasExited: false })
        {
            try
            {
                _process.Kill(true);
            }
            catch
            {
            }
        }

        _process?.Dispose();
        _writeLock.Dispose();
    }

    private static IReadOnlyList<string> ResolveAudioDevices(string? systemAudioDeviceName, string? microphoneDeviceName)
    {
        var devices = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(systemAudioDeviceName))
        {
            devices.Add(systemAudioDeviceName);
        }

        if (!string.IsNullOrWhiteSpace(microphoneDeviceName) &&
            !devices.Contains(microphoneDeviceName, StringComparer.OrdinalIgnoreCase))
        {
            devices.Add(microphoneDeviceName);
        }

        return devices;
    }

    private void StartFfmpeg(string outputPath, int fps, IReadOnlyList<string> audioDevices)
    {
        var startInfo = new ProcessStartInfo(FfmpegPath.Resolve())
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            CreateNoWindow = true
        };

        startInfo.ArgumentList.Add("-y");
        startInfo.ArgumentList.Add("-f");
        startInfo.ArgumentList.Add("rawvideo");
        startInfo.ArgumentList.Add("-pixel_format");
        startInfo.ArgumentList.Add("bgra");
        startInfo.ArgumentList.Add("-video_size");
        startInfo.ArgumentList.Add($"{_width}x{_height}");
        startInfo.ArgumentList.Add("-framerate");
        startInfo.ArgumentList.Add(fps.ToString(CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("-i");
        startInfo.ArgumentList.Add("pipe:0");
        foreach (var audioDevice in audioDevices)
        {
            startInfo.ArgumentList.Add("-thread_queue_size");
            startInfo.ArgumentList.Add("1024");
            startInfo.ArgumentList.Add("-f");
            startInfo.ArgumentList.Add("dshow");
            startInfo.ArgumentList.Add("-audio_buffer_size");
            startInfo.ArgumentList.Add("80");
            startInfo.ArgumentList.Add("-i");
            startInfo.ArgumentList.Add($"audio={audioDevice}");
        }

        startInfo.ArgumentList.Add("-vf");
        startInfo.ArgumentList.Add($"crop={_cropWidth}:{_cropHeight}:{_cropLeft}:{_cropTop}");
        startInfo.ArgumentList.Add("-map");
        startInfo.ArgumentList.Add("0:v:0");
        if (audioDevices.Count == 0)
        {
            startInfo.ArgumentList.Add("-an");
        }
        else if (audioDevices.Count == 1)
        {
            startInfo.ArgumentList.Add("-map");
            startInfo.ArgumentList.Add("1:a:0");
            startInfo.ArgumentList.Add("-c:a");
            startInfo.ArgumentList.Add("aac");
            startInfo.ArgumentList.Add("-b:a");
            startInfo.ArgumentList.Add("160k");
        }
        else
        {
            startInfo.ArgumentList.Add("-filter_complex");
            startInfo.ArgumentList.Add("[1:a:0][2:a:0]amix=inputs=2:duration=longest:dropout_transition=0[aout]");
            startInfo.ArgumentList.Add("-map");
            startInfo.ArgumentList.Add("[aout]");
            startInfo.ArgumentList.Add("-c:a");
            startInfo.ArgumentList.Add("aac");
            startInfo.ArgumentList.Add("-b:a");
            startInfo.ArgumentList.Add("192k");
        }

        startInfo.ArgumentList.Add("-c:v");
        startInfo.ArgumentList.Add("libx264");
        startInfo.ArgumentList.Add("-preset");
        startInfo.ArgumentList.Add("ultrafast");
        startInfo.ArgumentList.Add("-crf");
        startInfo.ArgumentList.Add("18");
        startInfo.ArgumentList.Add("-pix_fmt");
        startInfo.ArgumentList.Add("yuv420p");
        startInfo.ArgumentList.Add("-shortest");
        startInfo.ArgumentList.Add(outputPath);

        _process = new Process { StartInfo = startInfo };
        if (!_process.Start())
        {
            throw new InvalidOperationException("无法启动 ffmpeg。");
        }

        _stderrReader = _process.StandardError.ReadToEndAsync();
    }

    private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        if (_isStopping || _process is null || _process.HasExited)
        {
            return;
        }

        using var frame = sender.TryGetNextFrame();
        if (frame is null)
        {
            return;
        }

        var now = _clock.Elapsed;
        if (_lastFrameTime != TimeSpan.MinValue && now - _lastFrameTime < _frameInterval)
        {
            return;
        }

        if (Interlocked.Exchange(ref _captureStartedSignaled, 1) == 0)
        {
            _captureStarted?.Invoke();
        }

        _lastFrameTime = now;
        WriteFrame(frame.Surface);
    }

    private void WriteFrame(IDirect3DSurface surface)
    {
        if (_isStopping || _process is null || _process.HasExited)
        {
            return;
        }

        _writeLock.Wait();
        try
        {
            if (_isStopping || _process is null || _process.HasExited)
            {
                return;
            }

            using var bitmap = SoftwareBitmap.CreateCopyFromSurfaceAsync(surface, BitmapAlphaMode.Premultiplied).AsTask().GetAwaiter().GetResult();
            using var converted = SoftwareBitmap.Convert(bitmap, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
            var buffer = new Windows.Storage.Streams.Buffer((uint)(_width * _height * 4));
            converted.CopyToBuffer(buffer);
            var bytes = new byte[buffer.Length];
            using (var reader = DataReader.FromBuffer(buffer))
            {
                reader.ReadBytes(bytes);
            }
            _process.StandardInput.BaseStream.Write(bytes);
        }
        catch (Exception ex)
        {
            _frameWriteException ??= ex;
            _isStopping = true;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private static void TrySetCursorCapture(GraphicsCaptureSession session, bool enabled)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
        {
            return;
        }

        try
        {
            session.IsCursorCaptureEnabled = enabled;
        }
        catch
        {
        }
    }

    private void ConfigureCrop(ScreenRegion region, bool isWindowCapture)
    {
        if (isWindowCapture)
        {
            _cropLeft = 0;
            _cropTop = 0;
            _cropWidth = MakeEven(_width);
            _cropHeight = MakeEven(_height);
            return;
        }

        var monitorRegion = CaptureItemFactory.GetMonitorRegion(region);
        _cropLeft = Math.Clamp(region.Left - monitorRegion.Left, 0, Math.Max(0, _width - 2));
        _cropTop = Math.Clamp(region.Top - monitorRegion.Top, 0, Math.Max(0, _height - 2));
        _cropWidth = MakeEven(Math.Min(region.Width, _width - _cropLeft));
        _cropHeight = MakeEven(Math.Min(region.Height, _height - _cropTop));
    }

    private static int MakeEven(int value)
    {
        var normalized = value % 2 == 0 ? value : value - 1;
        return Math.Max(2, normalized);
    }

    private static class CaptureItemFactory
    {
        private static readonly Guid GraphicsCaptureItemGuid = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");

        public static GraphicsCaptureItem CreateForWindow(IntPtr windowHandle)
        {
            var factory = GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>();
            var hr = factory.CreateForWindow(windowHandle, in GraphicsCaptureItemGuid, out var itemPointer);
            Marshal.ThrowExceptionForHR(hr);
            try
            {
                return MarshalInterface<GraphicsCaptureItem>.FromAbi(itemPointer);
            }
            finally
            {
                Marshal.Release(itemPointer);
            }
        }

        public static GraphicsCaptureItem CreateForMonitor(ScreenRegion region)
        {
            var monitor = GetMonitorHandle(region);
            if (monitor == IntPtr.Zero)
            {
                throw new InvalidOperationException("未找到录制区域所在显示器。");
            }

            var factory = GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>();
            var hr = factory.CreateForMonitor(monitor, in GraphicsCaptureItemGuid, out var itemPointer);
            Marshal.ThrowExceptionForHR(hr);
            try
            {
                return MarshalInterface<GraphicsCaptureItem>.FromAbi(itemPointer);
            }
            finally
            {
                Marshal.Release(itemPointer);
            }
        }

        public static ScreenRegion GetMonitorRegion(ScreenRegion region)
        {
            var monitor = GetMonitorHandle(region);
            var info = new NativeMethods.MonitorInfo { CbSize = Marshal.SizeOf<NativeMethods.MonitorInfo>() };
            if (monitor == IntPtr.Zero || !NativeMethods.GetMonitorInfo(monitor, ref info))
            {
                return region;
            }

            var rect = info.RcMonitor;
            return new ScreenRegion(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
        }

        private static IntPtr GetMonitorHandle(ScreenRegion region)
        {
            var point = new NativeMethods.Point
            {
                X = region.Left + Math.Max(0, region.Width / 2),
                Y = region.Top + Math.Max(0, region.Height / 2)
            };
            return NativeMethods.MonitorFromPoint(point, NativeMethods.MonitorDefaultToNearest);
        }

        [ComImport]
        [Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IGraphicsCaptureItemInterop
        {
            int CreateForWindow(IntPtr window, in Guid iid, out IntPtr result);

            int CreateForMonitor(IntPtr monitor, in Guid iid, out IntPtr result);
        }
    }

    private static class Direct3D11Helper
    {
        private const int D3DDriverTypeHardware = 1;
        private const uint D3D11CreateDeviceBgraSupport = 0x20;
        private const uint D3D11SdkVersion = 7;
        private static readonly Guid IdxgiDeviceGuid = new("54ec77fa-1377-44e6-8C32-88FD5F44C84C");

        public static IDirect3DDevice CreateDevice()
        {
            var hr = D3D11CreateDevice(
                IntPtr.Zero,
                D3DDriverTypeHardware,
                IntPtr.Zero,
                D3D11CreateDeviceBgraSupport,
                IntPtr.Zero,
                0,
                D3D11SdkVersion,
                out var d3dDevice,
                out _,
                out var context);
            Marshal.ThrowExceptionForHR(hr);
            if (context != IntPtr.Zero)
            {
                Marshal.Release(context);
            }

            try
            {
                hr = Marshal.QueryInterface(d3dDevice, in IdxgiDeviceGuid, out var dxgiDevice);
                Marshal.ThrowExceptionForHR(hr);
                try
                {
                    hr = CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice, out var inspectable);
                    Marshal.ThrowExceptionForHR(hr);
                    try
                    {
                        return MarshalInterface<IDirect3DDevice>.FromAbi(inspectable);
                    }
                    finally
                    {
                        Marshal.Release(inspectable);
                    }
                }
                finally
                {
                    Marshal.Release(dxgiDevice);
                }
            }
            finally
            {
                Marshal.Release(d3dDevice);
            }
        }

        [DllImport("d3d11.dll", ExactSpelling = true)]
        private static extern int D3D11CreateDevice(
            IntPtr pAdapter,
            int driverType,
            IntPtr software,
            uint flags,
            IntPtr pFeatureLevels,
            uint featureLevels,
            uint sdkVersion,
            out IntPtr ppDevice,
            out int pFeatureLevel,
            out IntPtr ppImmediateContext);

        [DllImport("d3d11.dll", ExactSpelling = true)]
        private static extern int CreateDirect3D11DeviceFromDXGIDevice(
            IntPtr dxgiDevice,
            out IntPtr graphicsDevice);
    }
}
