namespace DesktopZoomRecorder.Models;

public readonly record struct ScreenRegion(int Left, int Top, int Width, int Height)
{
    public ScreenRegion NormalizeForVideo()
    {
        var normalizedWidth = MakeEven(Width);
        var normalizedHeight = MakeEven(Height);
        return new ScreenRegion(Left, Top, normalizedWidth, normalizedHeight);
    }

    public bool Contains(int x, int y)
    {
        return x >= Left && x < Left + Width && y >= Top && y < Top + Height;
    }

    private static int MakeEven(int value)
    {
        var normalized = value % 2 == 0 ? value : value - 1;
        return Math.Max(2, normalized);
    }
}
