using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using DesktopZoomRecorder.Models;

namespace DesktopZoomRecorder;

public sealed class ClickMergeRangePreviewWindow : Window
{
    public ClickMergeRangePreviewWindow(ScreenRegion region, double rangePercent)
    {
        Title = "点击合并范围预览";
        Width = 520;
        Height = 420;
        MinWidth = 420;
        MinHeight = 340;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.CanResize;

        var root = new Grid { Margin = new Thickness(16) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var radius = Math.Min(region.Width, region.Height) * Math.Clamp(rangePercent, 1.0, 50.0) / 100.0;
        var caption = new TextBlock
        {
            Text = $"录制区域: {region.Width} x {region.Height}，合并半径: {radius:0}px（短边 {rangePercent:0.##}%）",
            Foreground = Brushes.DimGray,
            Margin = new Thickness(0, 0, 0, 12)
        };
        root.Children.Add(caption);

        var canvas = new Canvas
        {
            Background = new SolidColorBrush(Color.FromRgb(18, 24, 38)),
            ClipToBounds = true
        };
        Grid.SetRow(canvas, 1);
        root.Children.Add(canvas);

        canvas.SizeChanged += (_, _) => DrawPreview(canvas, region, radius);
        Content = root;
    }

    private static void DrawPreview(Canvas canvas, ScreenRegion region, double radius)
    {
        canvas.Children.Clear();
        if (canvas.ActualWidth <= 0 || canvas.ActualHeight <= 0 || region.Width <= 0 || region.Height <= 0)
        {
            return;
        }

        const double padding = 28;
        var scale = Math.Min(
            (canvas.ActualWidth - (padding * 2)) / region.Width,
            (canvas.ActualHeight - (padding * 2)) / region.Height);
        scale = Math.Max(0.01, scale);

        var previewWidth = region.Width * scale;
        var previewHeight = region.Height * scale;
        var left = (canvas.ActualWidth - previewWidth) / 2.0;
        var top = (canvas.ActualHeight - previewHeight) / 2.0;
        var centerX = left + (previewWidth / 2.0);
        var centerY = top + (previewHeight / 2.0);
        var previewRadius = radius * scale;

        var frame = new Rectangle
        {
            Width = previewWidth,
            Height = previewHeight,
            Stroke = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
            StrokeThickness = 1.5,
            Fill = new SolidColorBrush(Color.FromRgb(31, 41, 55))
        };
        canvas.Children.Add(frame);
        Canvas.SetLeft(frame, left);
        Canvas.SetTop(frame, top);

        var circle = new Ellipse
        {
            Width = previewRadius * 2,
            Height = previewRadius * 2,
            Stroke = new SolidColorBrush(Color.FromRgb(250, 204, 21)),
            StrokeThickness = 2.5,
            Fill = new SolidColorBrush(Color.FromArgb(70, 250, 204, 21))
        };
        canvas.Children.Add(circle);
        Canvas.SetLeft(circle, centerX - previewRadius);
        Canvas.SetTop(circle, centerY - previewRadius);

        var center = new Ellipse
        {
            Width = 8,
            Height = 8,
            Fill = new SolidColorBrush(Color.FromRgb(239, 68, 68))
        };
        canvas.Children.Add(center);
        Canvas.SetLeft(center, centerX - 4);
        Canvas.SetTop(center, centerY - 4);
    }
}
