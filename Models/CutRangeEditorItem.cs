using System.ComponentModel;

namespace DesktopZoomRecorder.Models;

public sealed class CutRangeEditorItem : INotifyPropertyChanged
{
    private double _startSeconds;
    private double _endSeconds;

    public CutRangeEditorItem(double startSeconds, double endSeconds)
    {
        _startSeconds = startSeconds;
        _endSeconds = endSeconds;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public double StartSeconds
    {
        get => _startSeconds;
        set
        {
            if (Math.Abs(_startSeconds - value) < 0.001)
            {
                return;
            }

            _startSeconds = Math.Max(0, value);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StartSeconds)));
        }
    }

    public double EndSeconds
    {
        get => _endSeconds;
        set
        {
            if (Math.Abs(_endSeconds - value) < 0.001)
            {
                return;
            }

            _endSeconds = Math.Max(0, value);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(EndSeconds)));
        }
    }

    public CutRange ToCutRange()
    {
        var start = Math.Min(StartSeconds, EndSeconds);
        var end = Math.Max(StartSeconds, EndSeconds);
        return new CutRange(start, end);
    }

    public override string ToString()
    {
        return $"剪掉 {Math.Min(StartSeconds, EndSeconds):0.##}s - {Math.Max(StartSeconds, EndSeconds):0.##}s";
    }
}
