namespace DesktopZoomRecorder.Models;

public readonly record struct RecordedMouseSample(TimeSpan Timestamp, int X, int Y, bool Visible);
