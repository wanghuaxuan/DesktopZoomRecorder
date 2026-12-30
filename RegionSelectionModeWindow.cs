using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using DesktopZoomRecorder.Models;

namespace DesktopZoomRecorder;

public sealed class RegionSelectionModeWindow : Window
{
    public RegionSelectionModeWindow()
    {
        Title = "屏幕录像机";
        MinWidth = 410;
        SizeToContent = SizeToContent.WidthAndHeight;
        MaxHeight = Math.Max(320, SystemParameters.WorkArea.Height - 120);
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var group = new GroupBox
        {
            Header = "选择录制区域",
            Margin = new Thickness(10)
        };

        var panel = new StackPanel { Margin = new Thickness(14, 10, 14, 10) };
        panel.Children.Add(CreateModeButton("窗口或对象", RegionSelectionMode.WindowOrObject, "M3,5 L17,5 L17,15 L3,15 Z M5,3 L19,3 L19,13"));
        panel.Children.Add(CreateModeButton("矩形区域", RegionSelectionMode.Rectangle, "M3,4 L17,4 L17,16 L3,16 Z", "3,2"));
        panel.Children.Add(CreateFixedSizeModeButton());
        panel.Children.Add(CreateModeButton("整个屏幕（不含任务栏）", RegionSelectionMode.ScreenWithoutTaskbar, "M2,4 L18,4 L18,15 L2,15 Z M2,13 L18,13 M8,18 L12,18 M10,15 L10,18"));
        panel.Children.Add(CreateModeButton("整个屏幕", RegionSelectionMode.FullScreen, "M2,4 L18,4 L18,15 L2,15 Z M7,18 L13,18 M10,15 L10,18"));
        group.Content = panel;
        Content = new ScrollViewer
        {
            Content = group,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
    }

    public RegionSelectionMode? SelectedMode { get; private set; }

    public FixedRegionPreset? SelectedFixedRegionPreset { get; private set; }

    private Button CreateModeButton(string text, RegionSelectionMode mode, string iconData, string? strokeDashArray = null, Func<bool>? beforeSelect = null)
    {
        var icon = new Path
        {
            Data = Geometry.Parse(iconData),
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
        };
        if (!string.IsNullOrWhiteSpace(strokeDashArray))
        {
            icon.StrokeDashArray = DoubleCollection.Parse(strokeDashArray);
        }

        var label = new TextBlock
        {
            Text = text,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
            FontWeight = FontWeights.SemiBold
        };

        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal
        };
        content.Children.Add(icon);
        content.Children.Add(label);

        var button = new Button
        {
            Content = content,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            MinHeight = 42,
            Margin = new Thickness(0, 4, 0, 4),
            Padding = new Thickness(12, 8, 12, 8),
            ToolTip = text
        };
        button.Click += (_, _) =>
        {
            if (beforeSelect is not null && !beforeSelect())
            {
                return;
            }

            SelectedMode = mode;
            DialogResult = true;
            Close();
        };
        return button;
    }

    private Button CreateModeGlyphButton(string text, RegionSelectionMode mode, string glyph)
    {
        var icon = new TextBlock
        {
            Text = glyph,
            Width = 22,
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 18,
            Foreground = Brushes.DodgerBlue,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center
        };

        var label = new TextBlock
        {
            Text = text,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
            FontWeight = FontWeights.SemiBold
        };

        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal
        };
        content.Children.Add(icon);
        content.Children.Add(label);

        var button = new Button
        {
            Content = content,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            MinHeight = 42,
            Margin = new Thickness(0, 4, 0, 4),
            Padding = new Thickness(12, 8, 12, 8),
            ToolTip = text
        };
        button.Click += (_, _) =>
        {
            SelectedMode = mode;
            DialogResult = true;
            Close();
        };
        return button;
    }

    private Button CreateFixedSizeModeButton()
    {
        return CreateModeButton(
            "固定大小区域",
            RegionSelectionMode.FixedSize,
            "M4,5 L16,5 L16,15 L4,15 Z M4,2 L4,4 M16,2 L16,4 M4,16 L4,18 M16,16 L16,18 M1,5 L3,5 M17,5 L19,5 M1,15 L3,15 M17,15 L19,15",
            null,
            SelectFixedSizePreset);
    }

    private bool SelectFixedSizePreset()
    {
        var presetWindow = new FixedRegionPresetWindow
        {
            Owner = this
        };

        if (presetWindow.ShowDialog() != true || presetWindow.SelectedPreset is not { } preset)
        {
            return false;
        }

        SelectedFixedRegionPreset = preset;
        return true;
    }

}
