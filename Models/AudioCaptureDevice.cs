namespace DesktopZoomRecorder.Models;

public sealed record AudioCaptureDevice(string DisplayName, string InputName)
{
    public override string ToString() => DisplayName;
}
