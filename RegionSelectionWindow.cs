using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Automation;
using DesktopZoomRecorder.Interop;
using DesktopZoomRecorder.Models;
using System.Windows.Interop;
using System.Windows.Threading;
using DesktopZoomRecorder.Services;

namespace DesktopZoomRecorder;

public sealed class RegionSelectionWindow : Window
{
    private readonly Canvas _canvas;
    private readonly Rectangle _selectionRectangle;
    private readonly Rectangle _hoverWindowRectangle;
    private readonly TextBlock _sizeTextBlock;
    private readonly RegionSelectionMode _mode;
    private Point? _dragStart;
    private ScreenRegion? _hoverWindowRegion;
    private IntPtr _hoverWindowHandle;
    private bool _fixedSizeReady;
    private bool _isReadyForScreenCoordinates;
    private bool _isClosed;
    private readonly FixedRegionPreset _fixedRegionPreset;
    private readonly DispatcherTimer _captureTimer = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private readonly GlobalMouseHook _captureMouseHook = new();

    public RegionSelectionWindow(IntPtr targetWindowHandle = default, RegionSelectionMode mode = RegionSelectionMode.Rectangle, FixedRegionPreset? fixedRegionPreset = null)
    {
        _mode = mode;
        _fixedRegionPreset = fixedRegionPreset ?? new FixedRegionPreset("16:9 720p 1280 x 720", 1280, 720);
        Title = "选择录制区域";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = new SolidColorBrush(Color.FromArgb(90, 15, 23, 42));
        Topmost = true;
        ShowInTaskbar = false;
        Cursor = Cursors.Cross;
        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;

        var root = new Grid();
        _canvas = new Canvas();
        root.Children.Add(_canvas);

        var instructionPanel = new StackPanel
        {
            Orientation = Orientation.Vertical
        };
        instructionPanel.Children.Add(new TextBlock
        {
            Text = mode switch
            {
                RegionSelectionMode.WindowOrObject => "移动到窗口或对象上，红框表示将被选中区域，鼠标变手形后单击选中。按 Esc 取消。",
                RegionSelectionMode.FixedSize => $"移动固定 {_fixedRegionPreset.Width} x {_fixedRegionPreset.Height} 区域，单击选中。按 Esc 取消。",
                _ => "拖拽鼠标选择矩形录制区域。按 Esc 取消。"
            },
            Foreground = Brushes.Black,
            FontSize = 14
        });

        var instruction = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(220, 255, 255, 255)),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 10, 14, 10),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(24),
            Child = instructionPanel
        };
        root.Children.Add(instruction);

        _selectionRectangle = new Rectangle
        {
            Stroke = Brushes.DeepSkyBlue,
            StrokeThickness = 3,
            Fill = new SolidColorBrush(Color.FromArgb(70, 59, 130, 246)),
            Visibility = Visibility.Collapsed
        };
        _canvas.Children.Add(_selectionRectangle);

        _hoverWindowRectangle = new Rectangle
        {
            Stroke = Brushes.Red,
            StrokeThickness = 3,
            Fill = new SolidColorBrush(Color.FromArgb(28, 239, 68, 68)),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false
        };
        _canvas.Children.Add(_hoverWindowRectangle);

        _sizeTextBlock = new TextBlock
        {
            Foreground = Brushes.White,
            Background = new SolidColorBrush(Color.FromArgb(180, 15, 23, 42)),
            Padding = new Thickness(8, 4, 8, 4),
            Visibility = Visibility.Collapsed
        };
        _canvas.Children.Add(_sizeTextBlock);

        Content = root;
        MouseLeftButtonDown += OnMouseLeftButtonDown;
        MouseMove += OnMouseMove;
        MouseLeftButtonUp += OnMouseLeftButtonUp;
        PreviewKeyDown += OnPreviewKeyDown;
        SourceInitialized += OnSourceInitialized;
        Loaded += (_, _) =>
        {
            _isReadyForScreenCoordinates = PresentationSource.FromVisual(this) is not null;
            SelectImmediateModeIfNeeded();
        };
        Closed += (_, _) =>
        {
            _isClosed = true;
            _isReadyForScreenCoordinates = false;
            _captureTimer.Stop();
            _captureMouseHook.Dispose();
        };
    }

    public ScreenRegion? SelectedRegion { get; private set; }

    public IntPtr SelectedWindowHandle { get; private set; }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        if (_mode != RegionSelectionMode.WindowOrObject)
        {
            return;
        }

        var handle = new WindowInteropHelper(this).Handle;
        var style = NativeMethods.GetWindowLong(handle, NativeMethods.GwlExStyle);
        NativeMethods.SetWindowLong(handle, NativeMethods.GwlExStyle, style | NativeMethods.WsExTransparent);
        _captureTimer.Tick += (_, _) => RefreshWindowCapture();
        Dispatcher.BeginInvoke(() =>
        {
            if (!_isClosed && PresentationSource.FromVisual(this) is not null)
            {
                _isReadyForScreenCoordinates = true;
                _captureTimer.Start();
            }
        }, DispatcherPriority.Loaded);
        _captureMouseHook.PreviewLeftButtonDown += OnCaptureMouseDown;
        _captureMouseHook.Start();
    }

    private bool OnCaptureMouseDown(MouseClickInfo clickInfo)
    {
        if (_mode != RegionSelectionMode.WindowOrObject)
        {
            return false;
        }

        Dispatcher.Invoke(() =>
        {
            if (_hoverWindowRegion is null)
            {
                RefreshWindowCapture();
            }

            if (_hoverWindowRegion is { } region)
            {
                SelectedRegion = region.NormalizeForVideo();
                SelectedWindowHandle = _hoverWindowHandle;
                DialogResult = true;
                Close();
            }
        });

        return true;
    }

    private void RefreshWindowCapture()
    {
        if (!CanUseScreenCoordinates())
        {
            return;
        }

        if (!NativeMethods.GetCursorPos(out var point))
        {
            return;
        }

        UpdateHoverWindowRegion(PointFromScreen(new Point(point.X, point.Y)));
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_mode is RegionSelectionMode.WindowOrObject or RegionSelectionMode.FixedSize)
        {
            if (_hoverWindowRegion is { } region)
            {
                SelectedRegion = region.NormalizeForVideo();
                SelectedWindowHandle = _mode == RegionSelectionMode.WindowOrObject ? _hoverWindowHandle : IntPtr.Zero;
                DialogResult = true;
                Close();
            }

            return;
        }

        _dragStart = e.GetPosition(_canvas);
        _selectionRectangle.Visibility = Visibility.Visible;
        _sizeTextBlock.Visibility = Visibility.Visible;
        CaptureMouse();
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is null)
        {
            if (_mode == RegionSelectionMode.WindowOrObject)
            {
                UpdateHoverWindowRegion(e.GetPosition(_canvas));
            }
            else if (_mode == RegionSelectionMode.FixedSize)
            {
                UpdateFixedSizeRegion(e.GetPosition(_canvas));
            }

            return;
        }

        var current = e.GetPosition(_canvas);
        var left = Math.Min(_dragStart.Value.X, current.X);
        var top = Math.Min(_dragStart.Value.Y, current.Y);
        var width = Math.Abs(current.X - _dragStart.Value.X);
        var height = Math.Abs(current.Y - _dragStart.Value.Y);

        Canvas.SetLeft(_selectionRectangle, left);
        Canvas.SetTop(_selectionRectangle, top);
        _selectionRectangle.Width = width;
        _selectionRectangle.Height = height;

        Canvas.SetLeft(_sizeTextBlock, left);
        Canvas.SetTop(_sizeTextBlock, Math.Max(12, top - 34));
        _sizeTextBlock.Text = $"{Math.Round(width)} x {Math.Round(height)}";
    }

    private void OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragStart is null)
        {
            return;
        }

        var endPoint = e.GetPosition(_canvas);
        var startScreen = PointToScreen(_dragStart.Value);
        var endScreen = PointToScreen(endPoint);
        ReleaseMouseCapture();

        var left = (int)Math.Round(Math.Min(startScreen.X, endScreen.X));
        var top = (int)Math.Round(Math.Min(startScreen.Y, endScreen.Y));
        var width = (int)Math.Round(Math.Abs(endScreen.X - startScreen.X));
        var height = (int)Math.Round(Math.Abs(endScreen.Y - startScreen.Y));

        _dragStart = null;
        if (width < 32 || height < 32)
        {
            SelectedRegion = null;
            DialogResult = false;
            Close();
            return;
        }

        SelectedRegion = new ScreenRegion(left, top, width, height).NormalizeForVideo();
        DialogResult = true;
        Close();
    }

    private void UpdateHoverWindowRegion(Point canvasPoint)
    {
        if (!CanUseScreenCoordinates())
        {
            return;
        }

        var screenPoint = PointToScreen(canvasPoint);
        var point = new NativeMethods.Point
        {
            X = (int)Math.Round(screenPoint.X),
            Y = (int)Math.Round(screenPoint.Y)
        };
        var handle = NativeMethods.WindowFromPoint(point);
        handle = handle == IntPtr.Zero ? IntPtr.Zero : NativeMethods.GetAncestor(handle, NativeMethods.GaRoot);
        if (handle == IntPtr.Zero || !TryGetSelectableObjectRegion(point, handle, out var region))
        {
            _hoverWindowRegion = null;
            _hoverWindowHandle = IntPtr.Zero;
            _hoverWindowRectangle.Visibility = Visibility.Collapsed;
            Cursor = Cursors.Cross;
            return;
        }

        _hoverWindowRegion = region;
        _hoverWindowHandle = handle;
        Cursor = Cursors.Hand;
        DrawHoverRegion(region, $"对象 {region.Width} x {region.Height}");
    }

    private void UpdateFixedSizeRegion(Point canvasPoint)
    {
        if (!CanUseScreenCoordinates())
        {
            return;
        }

        var screenPoint = PointToScreen(canvasPoint);
        var fixedWidth = _fixedRegionPreset.Width;
        var fixedHeight = _fixedRegionPreset.Height;
        var left = (int)Math.Round(screenPoint.X - (fixedWidth / 2.0));
        var top = (int)Math.Round(screenPoint.Y - (fixedHeight / 2.0));
        var virtualLeft = (int)SystemParameters.VirtualScreenLeft;
        var virtualTop = (int)SystemParameters.VirtualScreenTop;
        var virtualRight = virtualLeft + (int)SystemParameters.VirtualScreenWidth;
        var virtualBottom = virtualTop + (int)SystemParameters.VirtualScreenHeight;
        left = Math.Clamp(left, virtualLeft, Math.Max(virtualLeft, virtualRight - fixedWidth));
        top = Math.Clamp(top, virtualTop, Math.Max(virtualTop, virtualBottom - fixedHeight));
        var region = new ScreenRegion(left, top, fixedWidth, fixedHeight);
        _hoverWindowRegion = region;
        _fixedSizeReady = true;
        Cursor = Cursors.Hand;
        DrawHoverRegion(region, $"{fixedWidth} x {fixedHeight}");
    }

    private void DrawHoverRegion(ScreenRegion region, string text)
    {
        if (!CanUseScreenCoordinates())
        {
            return;
        }

        var topLeft = PointFromScreen(new Point(region.Left, region.Top));
        _hoverWindowRectangle.Visibility = Visibility.Visible;
        _hoverWindowRectangle.Width = region.Width;
        _hoverWindowRectangle.Height = region.Height;
        Canvas.SetLeft(_hoverWindowRectangle, topLeft.X);
        Canvas.SetTop(_hoverWindowRectangle, topLeft.Y);

        _sizeTextBlock.Visibility = Visibility.Visible;
        _sizeTextBlock.Text = text;
        Canvas.SetLeft(_sizeTextBlock, topLeft.X);
        Canvas.SetTop(_sizeTextBlock, Math.Max(12, topLeft.Y - 34));
    }

    private void SelectImmediateModeIfNeeded()
    {
        if (_mode is RegionSelectionMode.ScreenWithoutTaskbar or RegionSelectionMode.FullScreen)
        {
            SelectedRegion = GetCurrentMonitorRegion(_mode == RegionSelectionMode.ScreenWithoutTaskbar).NormalizeForVideo();
            DialogResult = true;
            Close();
            return;
        }

        if (_mode == RegionSelectionMode.FixedSize && !_fixedSizeReady)
        {
            UpdateFixedSizeRegion(new Point(ActualWidth / 2.0, ActualHeight / 2.0));
        }
    }

    private bool CanUseScreenCoordinates()
    {
        return !_isClosed &&
               _isReadyForScreenCoordinates &&
               PresentationSource.FromVisual(this) is not null;
    }

    private static bool TryGetSelectableObjectRegion(NativeMethods.Point point, IntPtr rootHandle, out ScreenRegion region)
    {
        if (TryGetAutomationRegion(point, rootHandle, out region) && region.Width >= 32 && region.Height >= 32)
        {
            return true;
        }

        return TryGetWindowRegionByPointer(point, rootHandle, out region);
    }

    private static bool TryGetAutomationRegion(NativeMethods.Point point, IntPtr rootHandle, out ScreenRegion region)
    {
        region = default;
        try
        {
            var element = AutomationElement.FromPoint(new System.Windows.Point(point.X, point.Y));
            var root = AutomationElement.FromHandle(rootHandle);
            if (element is null || root is null)
            {
                return false;
            }

            var selected = element;
            while (selected is not null && !Equals(selected, root))
            {
                var bounds = selected.Current.BoundingRectangle;
                var controlType = selected.Current.ControlType;
                if (IsBrowserDocumentLike(controlType, bounds))
                {
                    region = RectToRegion(bounds);
                    return true;
                }

                selected = TreeWalker.ControlViewWalker.GetParent(selected);
            }
        }
        catch
        {
        }

        return false;
    }

    private static bool IsBrowserDocumentLike(ControlType controlType, Rect bounds)
    {
        if (bounds.Width < 200 || bounds.Height < 120)
        {
            return false;
        }

        return controlType == ControlType.Document ||
               controlType == ControlType.Pane ||
               controlType == ControlType.Custom;
    }

    private static bool TryGetWindowRegionByPointer(NativeMethods.Point point, IntPtr handle, out ScreenRegion region)
    {
        region = default;
        if (!TryGetClientRegion(handle, out var clientRegion) ||
            !NativeMethods.GetWindowRect(handle, out var windowRect))
        {
            return false;
        }

        var inClient = clientRegion.Contains(point.X, point.Y);
        region = inClient
            ? clientRegion
            : new ScreenRegion(windowRect.Left, windowRect.Top, windowRect.Right - windowRect.Left, windowRect.Bottom - windowRect.Top);
        return region.Width >= 32 && region.Height >= 32;
    }

    private static ScreenRegion RectToRegion(Rect rect)
    {
        return new ScreenRegion(
            (int)Math.Round(rect.Left),
            (int)Math.Round(rect.Top),
            (int)Math.Round(rect.Width),
            (int)Math.Round(rect.Height));
    }

    private static ScreenRegion GetCurrentMonitorRegion(bool workAreaOnly)
    {
        if (!NativeMethods.GetCursorPos(out var point))
        {
            point = new NativeMethods.Point { X = 0, Y = 0 };
        }

        var monitor = NativeMethods.MonitorFromPoint(point, NativeMethods.MonitorDefaultToNearest);
        var info = new NativeMethods.MonitorInfo { CbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MonitorInfo>() };
        if (monitor != IntPtr.Zero && NativeMethods.GetMonitorInfo(monitor, ref info))
        {
            var rect = workAreaOnly ? info.RcWork : info.RcMonitor;
            var region = new ScreenRegion(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
            return workAreaOnly ? ExcludeShellTaskbar(region, info.RcMonitor) : region;
        }

        return new ScreenRegion(
            (int)SystemParameters.VirtualScreenLeft,
            (int)SystemParameters.VirtualScreenTop,
            (int)SystemParameters.VirtualScreenWidth,
            (int)SystemParameters.VirtualScreenHeight);
    }

    private static ScreenRegion ExcludeShellTaskbar(ScreenRegion workAreaRegion, NativeMethods.Rect monitorRect)
    {
        var taskbar = NativeMethods.FindWindow("Shell_TrayWnd", null);
        if (taskbar == IntPtr.Zero || !NativeMethods.GetWindowRect(taskbar, out var taskbarRect))
        {
            return workAreaRegion;
        }

        var monitor = new ScreenRegion(
            monitorRect.Left,
            monitorRect.Top,
            monitorRect.Right - monitorRect.Left,
            monitorRect.Bottom - monitorRect.Top);
        var taskbarWidth = taskbarRect.Right - taskbarRect.Left;
        var taskbarHeight = taskbarRect.Bottom - taskbarRect.Top;
        if (taskbarWidth <= 0 || taskbarHeight <= 0 ||
            !RectanglesIntersect(monitorRect, taskbarRect))
        {
            return workAreaRegion;
        }

        var region = workAreaRegion;
        if (taskbarRect.Left <= monitor.Left &&
            taskbarRect.Right > monitor.Left &&
            taskbarHeight >= monitor.Height / 2)
        {
            var left = Math.Max(region.Left, taskbarRect.Right);
            region = new ScreenRegion(left, region.Top, Math.Max(2, region.Left + region.Width - left), region.Height);
        }
        else if (taskbarRect.Right >= monitor.Left + monitor.Width &&
                 taskbarRect.Left < monitor.Left + monitor.Width &&
                 taskbarHeight >= monitor.Height / 2)
        {
            var right = Math.Min(region.Left + region.Width, taskbarRect.Left);
            region = new ScreenRegion(region.Left, region.Top, Math.Max(2, right - region.Left), region.Height);
        }
        else if (taskbarRect.Top <= monitor.Top &&
                 taskbarRect.Bottom > monitor.Top &&
                 taskbarWidth >= monitor.Width / 2)
        {
            var top = Math.Max(region.Top, taskbarRect.Bottom);
            region = new ScreenRegion(region.Left, top, region.Width, Math.Max(2, region.Top + region.Height - top));
        }
        else if (taskbarRect.Bottom >= monitor.Top + monitor.Height &&
                 taskbarRect.Top < monitor.Top + monitor.Height &&
                 taskbarWidth >= monitor.Width / 2)
        {
            var bottom = Math.Min(region.Top + region.Height, taskbarRect.Top);
            region = new ScreenRegion(region.Left, region.Top, region.Width, Math.Max(2, bottom - region.Top));
        }

        return region;
    }

    private static bool RectanglesIntersect(NativeMethods.Rect a, NativeMethods.Rect b)
    {
        return a.Left < b.Right &&
               a.Right > b.Left &&
               a.Top < b.Bottom &&
               a.Bottom > b.Top;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
        {
            return;
        }

        SelectedRegion = null;
        DialogResult = false;
        Close();
    }

    private static bool TryGetClientRegion(IntPtr handle, out ScreenRegion region)
    {
        region = default;
        if (!NativeMethods.GetClientRect(handle, out var clientRect))
        {
            return false;
        }

        var width = clientRect.Right - clientRect.Left;
        var height = clientRect.Bottom - clientRect.Top;
        if (width <= 0 || height <= 0)
        {
            return false;
        }

        var origin = new NativeMethods.Point { X = clientRect.Left, Y = clientRect.Top };
        if (!NativeMethods.ClientToScreen(handle, ref origin))
        {
            return false;
        }

        region = new ScreenRegion(origin.X, origin.Y, width, height);
        return true;
    }
}
