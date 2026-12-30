namespace DesktopZoomRecorder.Models;

public sealed record ZoomEvent(
    TimeSpan Timestamp,
    int X,
    int Y,
    double LeadSeconds,
    double DurationSeconds)
{
    public RecordedClick ToRecordedClick()
    {
        return new RecordedClick(Timestamp, X, Y);
    }
}
