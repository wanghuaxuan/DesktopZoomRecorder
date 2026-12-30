namespace DesktopZoomRecorder.Models;

public sealed record CursorIconDescriptor(
    string Id,
    string DisplayName,
    string ImagePath,
    int HotspotX,
    int HotspotY,
    bool IsCustom,
    string? SourcePath = null);
