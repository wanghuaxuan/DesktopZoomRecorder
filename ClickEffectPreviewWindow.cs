using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using DesktopZoomRecorder.Models;

namespace DesktopZoomRecorder;

public sealed class ClickEffectPreviewWindow : Window
{
    private readonly Canvas _canvas = new();
    private readonly ClickEffectStyle _style;
    private readonly string? _cursorImagePath;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private DateTime _startedAt;
    private TimeSpan _pausedElapsed;
    private bool _isPaused;

    public ClickEffectPreviewWindow(ClickEffectStyle style, string? cursorImagePath)
    {
        _style = style;
        _cursorImagePath = cursorImagePath;
        Title = "鼠标点击特效预览";
        Width = 420;
        Height = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;

        _canvas.Background = new SolidColorBrush(Color.FromRgb(15, 23, 42));
        Content = _canvas;
        Loaded += (_, _) => Start();
        Closed += (_, _) => _timer.Stop();
        KeyDown += OnKeyDown;
        MouseLeftButtonDown += (_, _) => TogglePause();
    }

    private void Start()
    {
        _startedAt = DateTime.Now;
        _timer.Tick += (_, _) => DrawFrame();
        _timer.Start();
    }

    private void DrawFrame()
    {
        var elapsed = (_isPaused ? _pausedElapsed : DateTime.Now - _startedAt).TotalSeconds % 1.8;
        _canvas.Children.Clear();
        var centerX = ActualWidth / 2.0;
        var centerY = ActualHeight / 2.0;

        DrawCursor(centerX, centerY);
        if (_style == ClickEffectStyle.None)
        {
            return;
        }

        var progress = Math.Clamp(elapsed / 1.15, 0, 1);
        var opacity = 1.0 - progress;
        if (_style is ClickEffectStyle.Ring)
        {
            DrawRing(centerX, centerY, 18 + (progress * 85), opacity);
        }

        if (_style is ClickEffectStyle.Fireworks)
        {
            DrawPartyPopper(centerX, centerY, progress, opacity);
        }

        if (_style is ClickEffectStyle.Pulse)
        {
            DrawPulse(centerX, centerY, 24 + (progress * 55), opacity);
        }
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space)
        {
            return;
        }

        TogglePause();
        e.Handled = true;
    }

    private void TogglePause()
    {
        if (_isPaused)
        {
            _startedAt = DateTime.Now - _pausedElapsed;
            _isPaused = false;
            return;
        }

        _pausedElapsed = DateTime.Now - _startedAt;
        _isPaused = true;
    }

    private void DrawCursor(double x, double y)
    {
        var cursorImagePath = _cursorImagePath;
        if (!string.IsNullOrWhiteSpace(cursorImagePath) && File.Exists(cursorImagePath))
        {
            var image = new Image
            {
                Source = new BitmapImage(new Uri(cursorImagePath, UriKind.Absolute)),
                Width = 72,
                Height = 72,
                Stretch = Stretch.Uniform
            };
            Canvas.SetLeft(image, x - 8);
            Canvas.SetTop(image, y - 8);
            _canvas.Children.Add(image);
            return;
        }

        var path = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M0,0 L0,42 L11,31 L18,50 L29,46 L21,27 L36,27 Z"),
            Fill = Brushes.White,
            Stroke = Brushes.Black,
            StrokeThickness = 2
        };
        Canvas.SetLeft(path, x - 5);
        Canvas.SetTop(path, y - 5);
        _canvas.Children.Add(path);
    }

    private void DrawRing(double x, double y, double size, double opacity)
    {
        var ring = new Ellipse
        {
            Width = size,
            Height = size,
            Stroke = Brushes.DeepSkyBlue,
            StrokeThickness = 4,
            Opacity = opacity
        };
        Canvas.SetLeft(ring, x - size / 2);
        Canvas.SetTop(ring, y - size / 2);
        _canvas.Children.Add(ring);
    }

    private void DrawPulse(double x, double y, double size, double opacity)
    {
        var pulse = new Ellipse
        {
            Width = size,
            Height = size,
            Fill = Brushes.White,
            Opacity = opacity * 0.35
        };
        Canvas.SetLeft(pulse, x - size / 2);
        Canvas.SetTop(pulse, y - size / 2);
        _canvas.Children.Add(pulse);
    }

    private void DrawPartyPopper(double x, double y, double progress, double opacity)
    {
        var colors = new[]
        {
            Color.FromRgb(255, 91, 61),
            Color.FromRgb(255, 215, 90),
            Color.FromRgb(107, 255, 150),
            Color.FromRgb(85, 231, 255),
            Color.FromRgb(255, 98, 229),
            Color.FromRgb(157, 123, 255)
        };
        var starBrush = new SolidColorBrush(BlendColor(Color.FromRgb(255, 230, 109), Colors.White, progress));

        var star = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M0,-22 L6,-6 L22,0 L6,6 L0,22 L-6,6 L-22,0 L-6,-6 Z"),
            Stroke = starBrush,
            StrokeThickness = 3,
            Fill = Brushes.Transparent,
            Opacity = opacity,
            RenderTransform = new ScaleTransform(1.0 + progress * 0.12, 1.0 + progress * 0.12),
            Effect = new BlurEffect { Radius = 1.2 }
        };
        Canvas.SetLeft(star, x - 52);
        Canvas.SetTop(star, y - 38);
        _canvas.Children.Add(star);

        var particleOffsets = new (double Angle, double Radius, double Size, double Delay)[]
        {
            (-96, 58, 0.95, 0.00),
            (-38, 66, 0.86, 0.00),
            (17, 54, 1.04, 0.00),
            (83, 63, 0.88, 0.00),
            (151, 56, 0.96, 0.00),
            (232, 67, 0.82, 0.00),
            (-68, 51, 0.78, 0.24),
            (-12, 61, 0.74, 0.28),
            (48, 57, 0.80, 0.22),
            (119, 65, 0.72, 0.30),
            (184, 52, 0.78, 0.26),
            (264, 60, 0.70, 0.32)
        };

        for (var i = 0; i < particleOffsets.Length; i++)
        {
            var particle = particleOffsets[i];
            if (progress < particle.Delay)
            {
                continue;
            }

            var particleProgress = Math.Clamp((progress - particle.Delay) / (1.0 - particle.Delay), 0, 1);
            var angle = particle.Angle * Math.PI / 180.0;
            var radius = 12 + (particle.Radius * particleProgress);
            var bubbleX = x + Math.Cos(angle) * radius;
            var bubbleY = y + Math.Sin(angle) * radius;
            var particleBrush = new SolidColorBrush(BlendColor(colors[i % colors.Length], Colors.White, particleProgress));
            var particleOpacity = opacity * Math.Clamp((progress - particle.Delay) / 0.16, 0, 1);
            DrawBubble(bubbleX, bubbleY, particleOpacity, particleBrush, i, particle.Size);
        }
    }

    private static Color BlendColor(Color start, Color end, double progress)
    {
        var amount = Math.Clamp((progress - 0.35) / 0.45, 0, 1);
        return Color.FromArgb(
            235,
            (byte)Math.Round(start.R + ((end.R - start.R) * amount)),
            (byte)Math.Round(start.G + ((end.G - start.G) * amount)),
            (byte)Math.Round(start.B + ((end.B - start.B) * amount)));
    }

    private void DrawBubble(double x, double y, double opacity, Brush brush, int index, double sizeScale)
    {
        var bubble = new Ellipse
        {
            Width = 10 * sizeScale,
            Height = 10 * sizeScale,
            Fill = Brushes.Transparent,
            Stroke = brush,
            StrokeThickness = 2,
            Opacity = opacity,
            Effect = new BlurEffect { Radius = 0.8 }
        };
        Canvas.SetLeft(bubble, x - (bubble.Width / 2));
        Canvas.SetTop(bubble, y - (bubble.Height / 2));
        _canvas.Children.Add(bubble);
    }
}
