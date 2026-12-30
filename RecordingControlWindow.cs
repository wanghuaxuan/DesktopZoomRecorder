using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace DesktopZoomRecorder;

public sealed class RecordingControlWindow : Window
{
    private readonly Button _pauseButton;
    private readonly Button _systemAudioButton;
    private readonly Button _microphoneButton;
    private readonly Path _pauseIcon;

    public RecordingControlWindow()
    {
        Title = "录制控制";
        Width = 188;
        Height = 52;
        ResizeMode = ResizeMode.NoResize;
        WindowStyle = WindowStyle.None;
        ShowInTaskbar = false;
        Topmost = true;
        Background = Brushes.Transparent;
        AllowsTransparency = true;
        SizeToContent = SizeToContent.WidthAndHeight;

        var root = new Border
        {
            Padding = new Thickness(8),
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(200, 210, 224)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 18,
                ShadowDepth = 4,
                Opacity = 0.18,
                Color = Color.FromRgb(15, 23, 42)
            }
        };

        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal
        };

        _pauseIcon = CreateIcon("M3,2 L7,2 L7,15 L3,15 Z M10,2 L14,2 L14,15 L10,15 Z");
        _pauseButton = CreateIconButton(_pauseIcon, "暂停录制");
        _pauseButton.Click += (_, _) => PauseRequested?.Invoke(this, EventArgs.Empty);

        _systemAudioButton = CreateIconButton(CreateSystemAudioIcon(), "录制本机音频");
        _systemAudioButton.Click += (_, _) => SystemAudioToggled?.Invoke(this, EventArgs.Empty);

        _microphoneButton = CreateIconButton(CreateMicrophoneIcon(), "录制麦克风");
        _microphoneButton.Click += (_, _) => MicrophoneToggled?.Invoke(this, EventArgs.Empty);

        var stopButton = CreateIconButton(CreateStopIcon(), "停止录制并打开预览");
        stopButton.Click += (_, _) => StopRequested?.Invoke(this, EventArgs.Empty);

        panel.Children.Add(_pauseButton);
        panel.Children.Add(stopButton);
        panel.Children.Add(_systemAudioButton);
        panel.Children.Add(_microphoneButton);
        root.Child = panel;
        Content = root;
    }

    public event EventHandler? PauseRequested;

    public event EventHandler? SystemAudioToggled;

    public event EventHandler? MicrophoneToggled;

    public event EventHandler? StopRequested;

    public void SetPaused(bool isPaused)
    {
        _pauseButton.ToolTip = isPaused ? "继续录制" : "暂停录制";
        _pauseIcon.Data = Geometry.Parse(isPaused
            ? "M4,2 L16,8.5 L4,15 Z"
            : "M3,2 L7,2 L7,15 L3,15 Z M10,2 L14,2 L14,15 L10,15 Z");
    }

    public void SetAudioCapture(bool captureSystemAudio, bool captureMicrophone)
    {
        SetToggleButtonState(_systemAudioButton, captureSystemAudio, captureSystemAudio ? "禁用本机音频录制" : "启用本机音频录制");
        SetToggleButtonState(_microphoneButton, captureMicrophone, captureMicrophone ? "禁用麦克风录制" : "启用麦克风录制");
    }

    private static Button CreateIconButton(UIElement icon, string toolTip)
    {
        return new Button
        {
            Width = 38,
            Height = 34,
            Margin = new Thickness(0, 0, 6, 0),
            Padding = new Thickness(0),
            Content = icon,
            ToolTip = toolTip,
            FocusVisualStyle = null
        };
    }

    private static void SetToggleButtonState(Button button, bool isEnabled, string toolTip)
    {
        button.ToolTip = toolTip;
        button.Opacity = isEnabled ? 1.0 : 0.38;
        button.Background = isEnabled
            ? new SolidColorBrush(Color.FromRgb(239, 246, 255))
            : Brushes.Transparent;
        button.BorderBrush = isEnabled
            ? new SolidColorBrush(Color.FromRgb(96, 165, 250))
            : new SolidColorBrush(Color.FromRgb(209, 213, 219));
    }

    private static Path CreateIcon(string data)
    {
        return CreateIcon(Geometry.Parse(data));
    }

    private static Path CreateIcon(Geometry geometry)
    {
        return new Path
        {
            Width = 17,
            Height = 17,
            Stretch = Stretch.Uniform,
            Fill = new SolidColorBrush(Color.FromRgb(17, 24, 39)),
            Stroke = new SolidColorBrush(Color.FromRgb(17, 24, 39)),
            StrokeThickness = 1.8,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Data = geometry
        };
    }

    private static Rectangle CreateStopIcon()
    {
        return new Rectangle
        {
            Width = 15,
            Height = 15,
            RadiusX = 2,
            RadiusY = 2,
            Fill = new SolidColorBrush(Color.FromRgb(220, 38, 38))
        };
    }

    private static UIElement CreateSystemAudioIcon()
    {
        var group = new GeometryGroup();
        group.Children.Add(Geometry.Parse("M2.5,7 L5.7,7 L9.4,3.8 L9.4,14.2 L5.7,11 L2.5,11 Z"));
        group.Children.Add(Geometry.Parse("M12,6 C13.1,7.35 13.1,10.65 12,12"));
        group.Children.Add(Geometry.Parse("M14.6,4.2 C16.8,6.8 16.8,11.2 14.6,13.8"));
        return CreateIcon(group);
    }

    private static UIElement CreateMicrophoneIcon()
    {
        var group = new GeometryGroup();
        group.Children.Add(Geometry.Parse("M8.5,2.5 C7.12,2.5 6,3.62 6,5 L6,8.2 C6,9.58 7.12,10.7 8.5,10.7 C9.88,10.7 11,9.58 11,8.2 L11,5 C11,3.62 9.88,2.5 8.5,2.5 Z"));
        group.Children.Add(Geometry.Parse("M3.6,7.4 C3.6,10.1 5.8,12.3 8.5,12.3 C11.2,12.3 13.4,10.1 13.4,7.4"));
        group.Children.Add(Geometry.Parse("M8.5,12.3 L8.5,15.4"));
        group.Children.Add(Geometry.Parse("M5.6,15.4 L11.4,15.4"));
        return CreateIcon(group);
    }
}
