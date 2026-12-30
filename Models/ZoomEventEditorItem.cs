using System.ComponentModel;
using System.Globalization;

namespace DesktopZoomRecorder.Models;

public sealed class ZoomEventEditorItem : INotifyPropertyChanged
{
    private TimeSpan _timestamp;
    private double _leadSeconds;
    private double _durationSeconds;
    private double _maxDurationSeconds = 10.0;

    public ZoomEventEditorItem(RecordedClick click, double leadSeconds, double durationSeconds)
    {
        _timestamp = click.Timestamp;
        X = click.X;
        Y = click.Y;
        _leadSeconds = leadSeconds;
        _durationSeconds = durationSeconds;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public TimeSpan Timestamp
    {
        get => _timestamp;
        set
        {
            if (Math.Abs((_timestamp - value).TotalSeconds) < 0.001)
            {
                return;
            }

            _timestamp = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Timestamp)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TimeText)));
        }
    }

    public string TimeText => Timestamp.TotalSeconds.ToString("0.00", CultureInfo.InvariantCulture);

    public int X { get; set; }

    public int Y { get; set; }

    public double LeadSeconds
    {
        get => _leadSeconds;
        set
        {
            var clamped = Math.Clamp(value, 0.0, 5.0);
            if (Math.Abs(_leadSeconds - clamped) < 0.001)
            {
                return;
            }

            _leadSeconds = clamped;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LeadSeconds)));
        }
    }

    public double DurationSeconds
    {
        get => _durationSeconds;
        set
        {
            var clamped = Math.Clamp(value, 0.08, 60.0);
            if (Math.Abs(_durationSeconds - clamped) < 0.001)
            {
                return;
            }

            _durationSeconds = clamped;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DurationSeconds)));
        }
    }

    public double MaxDurationSeconds
    {
        get => _maxDurationSeconds;
        set
        {
            var clamped = Math.Max(0.08, value);
            if (Math.Abs(_maxDurationSeconds - clamped) < 0.001)
            {
                return;
            }

            _maxDurationSeconds = clamped;
            if (_durationSeconds > _maxDurationSeconds)
            {
                _durationSeconds = _maxDurationSeconds;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DurationSeconds)));
            }

            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MaxDurationSeconds)));
        }
    }

    public ZoomEvent ToZoomEvent()
    {
        return new ZoomEvent(Timestamp, X, Y, LeadSeconds, DurationSeconds);
    }

    public override string ToString()
    {
        return $"{TimeText}s  X:{X} Y:{Y}  提前:{LeadSeconds:0.##}s  时长:{DurationSeconds:0.##}s";
    }
}
