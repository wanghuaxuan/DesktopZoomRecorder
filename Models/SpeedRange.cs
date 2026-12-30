namespace DesktopZoomRecorder.Models;

public readonly record struct SpeedRange(double StartSeconds, double EndSeconds, double Speed)
{
    public double DurationSeconds => EndSeconds - StartSeconds;
}
