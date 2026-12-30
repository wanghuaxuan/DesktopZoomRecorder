namespace DesktopZoomRecorder.Services;

internal static class FfmpegPath
{
    public static string Resolve()
    {
        var localPath = System.IO.Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe");
        return System.IO.File.Exists(localPath) ? localPath : "ffmpeg";
    }
}
