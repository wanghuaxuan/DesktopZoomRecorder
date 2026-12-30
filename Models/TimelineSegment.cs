namespace DesktopZoomRecorder.Models;

public sealed record TimelineSegment(double StartSeconds, double EndSeconds, RecordedClick? Click, double ZoomFactor = 1.0)
{
    public bool IsZoom => Click is not null && ZoomFactor > 1.001;

    public double DurationSeconds => EndSeconds - StartSeconds;
}
