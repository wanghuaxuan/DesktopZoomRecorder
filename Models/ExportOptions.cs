namespace DesktopZoomRecorder.Models;

public readonly record struct ExportOptions(
    int Fps,
    double ZoomFactor,
    double ZoomDurationSeconds,
    double ClickLeadSeconds,
    double ZoomSmoothSeconds,
    bool EnableClickZoom,
    ClickEffectStyle ClickEffectStyle,
    CursorIconDescriptor CursorIcon,
    VideoAspectRatio AspectRatio,
    bool OverlayCursor,
    double CursorScale,
    bool CaptureSystemAudio,
    bool CaptureMicrophone,
    bool EnableMouseFollow,
    double MouseFollowZoomFactor,
    double MouseFollowSmoothSeconds,
    IReadOnlyList<AudioTrack>? AudioTracks = null);
