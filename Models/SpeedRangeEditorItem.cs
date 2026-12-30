using System.ComponentModel;

namespace DesktopZoomRecorder.Models;

public sealed class SpeedRangeEditorItem : INotifyPropertyChanged
{
    private double _startSeconds;
    private double _endSeconds;
    private double _speed;

    public SpeedRangeEditorItem(double startSeconds, double endSeconds, double speed)
    {
        _startSeconds = Math.Max(0, startSeconds);
        _endSeconds = Math.Max(0, endSeconds);
        _speed = Math.Clamp(speed, 0.1, 4.0);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public double StartSeconds
    {
        get => _startSeconds;
        set
        {
            var clamped = Math.Max(0, value);
            if (Math.Abs(_startSeconds - clamped) < 0.001)
            {
                return;
            }

            _startSeconds = clamped;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StartSeconds)));
        }
    }

    public double EndSeconds
    {
        get => _endSeconds;
        set
        {
            var clamped = Math.Max(0, value);
            if (Math.Abs(_endSeconds - clamped) < 0.001)
            {
                return;
            }

            _endSeconds = clamped;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(EndSeconds)));
        }
    }

    public double Speed
    {
        get => _speed;
        set
        {
            var clamped = Math.Clamp(value, 0.1, 4.0);
            if (Math.Abs(_speed - clamped) < 0.001)
            {
                return;
            }

            _speed = clamped;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Speed)));
        }
    }

    public SpeedRange ToSpeedRange()
    {
        var start = Math.Min(StartSeconds, EndSeconds);
        var end = Math.Max(StartSeconds, EndSeconds);
        return new SpeedRange(start, end, Speed);
    }

    public override string ToString()
    {
        return $"{Math.Min(StartSeconds, EndSeconds):0.##}s - {Math.Max(StartSeconds, EndSeconds):0.##}s  {Speed:0.##}x";
    }
}
