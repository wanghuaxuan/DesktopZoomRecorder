using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using DesktopZoomRecorder.Interop;

namespace DesktopZoomRecorder;

public sealed class RecordingHotkeyHintWindow : Window
{
    private readonly Button _pauseButton;
    private TextBlock _leftTooltipTextBlock = null!;
    private TextBlock _rightTooltipTextBlock = null!;

    public RecordingHotkeyHintWindow()
    {
        Width = 430;
        Height = 46;
        ResizeMode = ResizeMode.NoResize;
        WindowStyle = WindowStyle.None;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        SizeToContent = SizeToContent.WidthAndHeight;

        var buttonHost = new Border
        {
            Padding = new Thickness(8),
            Background = new SolidColorBrush(Color.FromArgb(176, 32, 32, 32)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(128, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal
            }
        };
        buttonHost.MouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject source && IsInsideButton(source))
            {
                return;
            }

            DragMove();
        };

        var layout = CreateLayout(buttonHost);
        var panel = (StackPanel)buttonHost.Child;
        var iconBrush = new SolidColorBrush(Color.FromRgb(243, 244, 246));
        _pauseButton = CreateButton(CreateIcon("M3,2 L7,2 L7,15 L3,15 Z M10,2 L14,2 L14,15 L10,15 Z", iconBrush));
        AttachInlineTooltip(_pauseButton, "暂停/继续录制 (Ctrl+Alt+F9)");
        _pauseButton.Click += (_, _) => PauseRequested?.Invoke(this, EventArgs.Empty);

        var stopButton = CreateButton(CreateStopIcon());
        AttachInlineTooltip(stopButton, "停止录制 (Ctrl+Alt+F10)");
        stopButton.Margin = new Thickness(0);
        stopButton.Click += (_, _) => StopRequested?.Invoke(this, EventArgs.Empty);

        panel.Children.Add(_pauseButton);
        panel.Children.Add(stopButton);
        Content = layout;

        Loaded += (_, _) => ExcludeFromCapture();
    }

    public event EventHandler? PauseRequested;

    public event EventHandler? StopRequested;

    public void SetPaused(bool isPaused)
    {
        _pauseButton.Content = isPaused
            ? CreateIcon("M4,2 L16,8.5 L4,15 Z", new SolidColorBrush(Color.FromRgb(243, 244, 246)))
            : CreateIcon("M3,2 L7,2 L7,15 L3,15 Z M10,2 L14,2 L14,15 L10,15 Z", new SolidColorBrush(Color.FromRgb(243, 244, 246)));
        AttachInlineTooltip(_pauseButton, isPaused ? "继续录制 (Ctrl+Alt+F9)" : "暂停录制 (Ctrl+Alt+F9)");
    }

    private static Button CreateButton(UIElement icon)
    {
        return new Button
        {
            Width = 38,
            Height = 30,
            Margin = new Thickness(0, 0, 8, 0),
            Padding = new Thickness(0),
            Content = icon,
            Foreground = new SolidColorBrush(Color.FromRgb(243, 244, 246)),
            Background = new SolidColorBrush(Color.FromArgb(120, 55, 65, 81)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(150, 148, 163, 184)),
            BorderThickness = new Thickness(1),
            FocusVisualStyle = null
        };
    }

    private void AttachInlineTooltip(Button button, string text)
    {
        button.ToolTip = null;
        var isPauseButton = ReferenceEquals(button, _pauseButton);
        button.MouseEnter += (_, _) =>
        {
            if (isPauseButton)
            {
                _leftTooltipTextBlock.Text = text;
                return;
            }

            _rightTooltipTextBlock.Text = text;
        };
        button.MouseLeave += (_, _) =>
        {
            if (isPauseButton)
            {
                _leftTooltipTextBlock.Text = string.Empty;
                return;
            }

            _rightTooltipTextBlock.Text = string.Empty;
        };
    }

    private Grid CreateLayout(Border buttonHost)
    {
        _leftTooltipTextBlock = CreateTooltipTextBlock(HorizontalAlignment.Left);
        _rightTooltipTextBlock = CreateTooltipTextBlock(HorizontalAlignment.Right);

        var layout = new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_leftTooltipTextBlock, 0);
        Grid.SetColumn(buttonHost, 1);
        Grid.SetColumn(_rightTooltipTextBlock, 2);
        layout.Children.Add(_leftTooltipTextBlock);
        layout.Children.Add(buttonHost);
        layout.Children.Add(_rightTooltipTextBlock);
        return layout;
    }

    private static TextBlock CreateTooltipTextBlock(HorizontalAlignment alignment)
    {
        return new TextBlock
        {
            Width = 155,
            Foreground = new SolidColorBrush(Color.FromRgb(239, 68, 68)),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = alignment,
            TextAlignment = alignment == HorizontalAlignment.Left ? TextAlignment.Left : TextAlignment.Right,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
    }

    private static bool IsInsideButton(DependencyObject source)
    {
        while (source is not null)
        {
            if (source is Button)
            {
                return true;
            }

            source = VisualTreeHelper.GetParent(source);
        }

        return false;
    }

    private static Path CreateIcon(string data, Brush brush)
    {
        return new Path
        {
            Width = 15,
            Height = 15,
            Stretch = Stretch.Uniform,
            Fill = brush,
            Stroke = brush,
            StrokeThickness = 1.5,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Data = Geometry.Parse(data)
        };
    }

    private static Rectangle CreateStopIcon()
    {
        return new Rectangle
        {
            Width = 13,
            Height = 13,
            RadiusX = 2,
            RadiusY = 2,
            Fill = new SolidColorBrush(Color.FromRgb(248, 113, 113))
        };
    }

    private void ExcludeFromCapture()
    {
        var handle = new WindowInteropHelper(this).Handle;
        var style = NativeMethods.GetWindowLong(handle, NativeMethods.GwlExStyle);
        NativeMethods.SetWindowLong(handle, NativeMethods.GwlExStyle, style | NativeMethods.WsExNoActivate);
        NativeMethods.SetWindowDisplayAffinity(handle, NativeMethods.WdaExcludeFromCapture);
    }
}
