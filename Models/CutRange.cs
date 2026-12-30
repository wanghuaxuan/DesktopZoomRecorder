namespace DesktopZoomRecorder.Models;

public readonly record struct CutRange(double StartSeconds, double EndSeconds)
{
    public double DurationSeconds => EndSeconds - StartSeconds;
}
