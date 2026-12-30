using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using DesktopZoomRecorder.Interop;

namespace DesktopZoomRecorder;

public sealed class RecordingBorderHintWindow : Window
{
    private readonly Rectangle _border;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(520) };
    private bool _pulse;

    public RecordingBorderHintWindow(Rect bounds)
    {
        Left = bounds.Left;
        Top = bounds.Top;
        Width = bounds.Width;
        Height = bounds.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStyle = WindowStyle.None;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        AllowsTransparency = true;
        Background = Brushes.Transparent;

        _border = new Rectangle
        {
            Stroke = new SolidColorBrush(Color.FromRgb(250, 204, 21)),
            StrokeThickness = 2.5,
            Opacity = 0.92,
            Fill = Brushes.Transparent,
            IsHitTestVisible = false
        };
        Content = new Grid
        {
            Children = { _border }
        };

        Loaded += (_, _) =>
        {
            MakeClickThrough();
            _border.Visibility = Visibility.Visible;
            _timer.Tick += (_, _) =>
            {
                _pulse = !_pulse;
                _border.StrokeThickness = _pulse ? 8.0 : 2.0;
                _border.Opacity = _pulse ? 1.0 : 0.42;
                _border.Stroke = new SolidColorBrush(_pulse
                    ? Color.FromRgb(255, 245, 0)
                    : Color.FromRgb(217, 119, 6));
            };
            _timer.Start();
        };
        Closed += (_, _) => _timer.Stop();
    }

    public void SetPaused(bool isPaused)
    {
        if (isPaused)
        {
            _timer.Stop();
            _border.Visibility = Visibility.Visible;
            _border.Opacity = 0.72;
            return;
        }

        _border.Opacity = 0.92;
        _border.StrokeThickness = 2.0;
        _border.Visibility = Visibility.Visible;
        if (!_timer.IsEnabled)
        {
            _timer.Start();
        }
    }

    private void MakeClickThrough()
    {
        var handle = new WindowInteropHelper(this).Handle;
        var style = NativeMethods.GetWindowLong(handle, NativeMethods.GwlExStyle);
        NativeMethods.SetWindowLong(handle, NativeMethods.GwlExStyle, style | NativeMethods.WsExTransparent | NativeMethods.WsExNoActivate);
        NativeMethods.SetWindowDisplayAffinity(handle, NativeMethods.WdaExcludeFromCapture);
    }
}
