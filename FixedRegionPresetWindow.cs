using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using DesktopZoomRecorder.Models;

namespace DesktopZoomRecorder;

public sealed class FixedRegionPresetWindow : Window
{
    public static readonly FixedRegionPreset[] Presets =
    [
        new("16:9 720p 1280 x 720", 1280, 720),
        new("16:9 1080p 1920 x 1080", 1920, 1080),
        new("16:9 1440p 2560 x 1440", 2560, 1440),
        new("16:9 4K 3840 x 2160", 3840, 2160),
        new("16:10 1280 x 800", 1280, 800),
        new("16:10 1920 x 1200", 1920, 1200),
        new("4:3 1024 x 768", 1024, 768),
        new("4:3 1600 x 1200", 1600, 1200),
        new("1:1 1080 x 1080", 1080, 1080),
        new("9:16 1080 x 1920", 1080, 1920)
    ];

    public FixedRegionPresetWindow()
    {
        Title = "选择固定大小";
        MinWidth = 360;
        SizeToContent = SizeToContent.WidthAndHeight;
        MaxHeight = Math.Max(320, SystemParameters.WorkArea.Height - 120);
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var panel = new StackPanel
        {
            Margin = new Thickness(14)
        };

        foreach (var preset in Presets)
        {
            panel.Children.Add(CreatePresetButton(preset));
        }

        Content = new ScrollViewer
        {
            Content = panel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
    }

    public FixedRegionPreset? SelectedPreset { get; private set; }

    private Button CreatePresetButton(FixedRegionPreset preset)
    {
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal
        };
        content.Children.Add(new Path
        {
            Data = Geometry.Parse("M4,5 L16,5 L16,15 L4,15 Z M4,2 L4,4 M16,2 L16,4 M4,16 L4,18 M16,16 L16,18 M1,5 L3,5 M17,5 L19,5 M1,15 L3,15 M17,15 L19,15"),
            Width = 22,
            Height = 22,
            Stretch = Stretch.Uniform,
            Stroke = Brushes.DodgerBlue,
            StrokeThickness = 1.8,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Fill = Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Center
        });
        content.Children.Add(new TextBlock
        {
            Text = preset.DisplayName,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
            FontWeight = FontWeights.SemiBold
        });

        var button = new Button
        {
            Content = content,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            MinHeight = 42,
            Margin = new Thickness(0, 4, 0, 4),
            Padding = new Thickness(12, 8, 12, 8),
            ToolTip = preset.DisplayName
        };
        button.Click += (_, _) =>
        {
            SelectedPreset = preset;
            DialogResult = true;
            Close();
        };
        return button;
    }
}
