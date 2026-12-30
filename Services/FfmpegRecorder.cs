using System.Diagnostics;
using System.Globalization;
using DesktopZoomRecorder.Models;

namespace DesktopZoomRecorder.Services;

public sealed class FfmpegRecorder : IDisposable
{
    private Process? _process;
    private Task<string>? _stderrReader;

    public async Task StartAsync(ScreenRegion region, string outputPath, int fps, CancellationToken cancellationToken = default)
    {
        if (_process is { HasExited: false })
        {
            throw new InvalidOperationException("录制进程已经在运行。");
        }

        region = region.NormalizeForVideo();

        var startInfo = new ProcessStartInfo(FfmpegPath.Resolve())
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            CreateNoWindow = true
        };

        startInfo.ArgumentList.Add("-y");
        startInfo.ArgumentList.Add("-rtbufsize");
        startInfo.ArgumentList.Add("256M");
        startInfo.ArgumentList.Add("-f");
        startInfo.ArgumentList.Add("gdigrab");
        startInfo.ArgumentList.Add("-framerate");
        startInfo.ArgumentList.Add(fps.ToString(CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("-offset_x");
        startInfo.ArgumentList.Add(region.Left.ToString(CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("-offset_y");
        startInfo.ArgumentList.Add(region.Top.ToString(CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("-video_size");
        startInfo.ArgumentList.Add($"{region.Width}x{region.Height}");
        startInfo.ArgumentList.Add("-draw_mouse");
        startInfo.ArgumentList.Add("0");
        startInfo.ArgumentList.Add("-i");
        startInfo.ArgumentList.Add("desktop");
        startInfo.ArgumentList.Add("-an");
        startInfo.ArgumentList.Add("-c:v");
        startInfo.ArgumentList.Add("libx264");
        startInfo.ArgumentList.Add("-preset");
        startInfo.ArgumentList.Add("ultrafast");
        startInfo.ArgumentList.Add("-crf");
        startInfo.ArgumentList.Add("18");
        startInfo.ArgumentList.Add("-pix_fmt");
        startInfo.ArgumentList.Add("yuv420p");
        startInfo.ArgumentList.Add(outputPath);

        _process = new Process { StartInfo = startInfo };
        if (!_process.Start())
        {
            throw new InvalidOperationException("无法启动 ffmpeg。");
        }

        _stderrReader = _process.StandardError.ReadToEndAsync(cancellationToken);
        await Task.Delay(800, cancellationToken);
        if (_process.HasExited)
        {
            var error = await _stderrReader;
            throw new InvalidOperationException($"ffmpeg 启动失败: {error}");
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (_process is null)
        {
            return;
        }

        if (!_process.HasExited)
        {
            await _process.StandardInput.WriteLineAsync("q");
            await _process.StandardInput.FlushAsync();
            await _process.WaitForExitAsync(cancellationToken);
        }

        var errorOutput = _stderrReader is null ? string.Empty : await _stderrReader;
        var exitCode = _process.ExitCode;
        _process.Dispose();
        _process = null;
        _stderrReader = null;

        if (exitCode != 0)
        {
            throw new InvalidOperationException($"ffmpeg 停止异常，退出码 {exitCode}: {errorOutput}");
        }
    }

    public void Dispose()
    {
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
    }
}
