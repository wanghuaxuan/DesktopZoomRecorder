using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace DesktopZoomRecorder.Models;

public sealed class AudioTrackEditorItem : INotifyPropertyChanged
{
    private double _volume;
    private double _startSeconds;

    public AudioTrackEditorItem(string path, string displayName, double startSeconds = 0, double volume = 1.0)
    {
        Path = path;
        DisplayName = displayName;
        _startSeconds = startSeconds;
        _volume = volume;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Path { get; }

    public string DisplayName { get; }

    public double StartSeconds
    {
        get => _startSeconds;
        set
        {
            var normalized = Math.Round(Math.Max(0, value), 2);
            if (Math.Abs(_startSeconds - normalized) < 0.001)
            {
                return;
            }

            _startSeconds = normalized;
            OnPropertyChanged();
        }
    }

    public double Volume
    {
        get => _volume;
        set
        {
            var normalized = Math.Round(Math.Clamp(value, 0.0, 3.0), 2);
            if (Math.Abs(_volume - normalized) < 0.001)
            {
                return;
            }

            _volume = normalized;
            OnPropertyChanged();
        }
    }

    public AudioTrack ToAudioTrack() => new(Path, DisplayName, StartSeconds, Volume);

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
