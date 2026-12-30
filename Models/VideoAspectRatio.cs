namespace DesktopZoomRecorder.Models;

public readonly record struct VideoAspectRatio(string Id, string DisplayName, int Width, int Height)
{
    public bool IsOriginal => Width <= 0 || Height <= 0;

    public double Ratio => IsOriginal ? 0.0 : Width / (double)Height;

    public static VideoAspectRatio Original { get; } = new("original", "原始比例", 0, 0);

    public override string ToString() => DisplayName;
}
