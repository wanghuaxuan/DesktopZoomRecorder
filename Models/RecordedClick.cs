namespace DesktopZoomRecorder.Models;

public readonly record struct RecordedClick(TimeSpan Timestamp, int X, int Y);
