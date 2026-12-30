using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using DesktopZoomRecorder.Models;

namespace DesktopZoomRecorder.Services;

public static partial class AudioCaptureDeviceService
{
    private static IReadOnlyList<AudioCaptureDevice>? _cachedDevices;

    public static async Task<IReadOnlyList<AudioCaptureDevice>> GetAudioDevicesAsync(CancellationToken cancellationToken = default)
    {
        if (_cachedDevices is not null)
        {
            return _cachedDevices;
        }

        var startInfo = new ProcessStartInfo(FfmpegPath.Resolve())
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            StandardErrorEncoding = Encoding.UTF8,
            StandardOutputEncoding = Encoding.UTF8,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("-hide_banner");
        startInfo.ArgumentList.Add("-list_devices");
        startInfo.ArgumentList.Add("true");
        startInfo.ArgumentList.Add("-f");
        startInfo.ArgumentList.Add("dshow");
        startInfo.ArgumentList.Add("-i");
        startInfo.ArgumentList.Add("dummy");

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            return [];
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        var output = $"{await stdoutTask}\n{await stderrTask}";
        var devices = new List<AudioCaptureDevice>();
        string? pendingName = null;
        foreach (var line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var deviceMatch = AudioDeviceLineRegex().Match(line);
            if (deviceMatch.Success)
            {
                pendingName = deviceMatch.Groups["name"].Value;
                continue;
            }

            var alternativeMatch = AlternativeNameLineRegex().Match(line);
            if (alternativeMatch.Success && !string.IsNullOrWhiteSpace(pendingName))
            {
                var alternativeName = alternativeMatch.Groups["name"].Value;
                devices.Add(new AudioCaptureDevice(pendingName, alternativeName));
                pendingName = null;
            }
        }

        _cachedDevices = devices
            .GroupBy(device => device.InputName, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToList();
        return _cachedDevices;
    }

    public static async Task<AudioCaptureDevice?> FindMicrophoneAsync(CancellationToken cancellationToken = default)
    {
        var devices = await GetAudioDevicesAsync(cancellationToken);
        return devices.FirstOrDefault(device => IsLikelyMicrophone(device.DisplayName)) ?? devices.FirstOrDefault();
    }

    public static async Task<AudioCaptureDevice?> FindSystemAudioAsync(CancellationToken cancellationToken = default)
    {
        var devices = await GetAudioDevicesAsync(cancellationToken);
        return devices.FirstOrDefault(device => IsLikelySystemAudio(device.DisplayName));
    }

    public static bool IsSystemAudioDevice(AudioCaptureDevice device)
    {
        return IsLikelySystemAudio(device.DisplayName);
    }

    private static bool IsLikelyMicrophone(string name)
    {
        return ContainsAny(name, "microphone", "mic", "麦克风", "マイク") &&
               !IsLikelySystemAudio(name);
    }

    private static bool IsLikelySystemAudio(string name)
    {
        return ContainsAny(name, "stereo mix", "what u hear", "wave out", "loopback", "virtual-audio-capturer", "立体声混音", "ステレオ ミキサー");
    }

    private static bool ContainsAny(string value, params string[] needles)
    {
        return needles.Any(needle => value.Contains(needle, StringComparison.OrdinalIgnoreCase));
    }

    [GeneratedRegex("\"(?<name>[^\"]+)\" \\(audio\\)")]
    private static partial Regex AudioDeviceLineRegex();

    [GeneratedRegex("Alternative name \"(?<name>[^\"]+)\"")]
    private static partial Regex AlternativeNameLineRegex();
}
