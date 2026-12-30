using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopZoomRecorder.Models;

namespace DesktopZoomRecorder.Services;

public sealed class CursorIconLibrary
{
    private const int IconCanvasSize = 96;
    private const int IconOutputSize = 64;
    private const int PreviewSize = 84;

    private readonly string _baseDirectory;
    private readonly string _builtInDirectory;
    private readonly string _customDirectory;
    private readonly string _appAssetDirectory;
    private readonly List<CursorIconDescriptor> _builtInIcons;

    public CursorIconLibrary()
    {
        _baseDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DesktopZoomRecorder",
            "CursorIcons");
        _builtInDirectory = Path.Combine(_baseDirectory, "BuiltIn");
        _customDirectory = Path.Combine(_baseDirectory, "Custom");
        _appAssetDirectory = Path.Combine(AppContext.BaseDirectory, "Assets", "CursorIcons");

        Directory.CreateDirectory(_builtInDirectory);
        Directory.CreateDirectory(_customDirectory);

        _builtInIcons = EnsureBuiltInIcons();
    }

    public IReadOnlyList<CursorIconDescriptor> GetBuiltInIcons()
    {
        return _builtInIcons.Concat(GetCustomIcons()).ToList();
    }

    public CursorIconDescriptor CreateCustomIcon(string sourceFilePath)
    {
        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
        {
            throw new FileNotFoundException("未找到要导入的鼠标图标文件。", sourceFilePath);
        }

        var displayName = $"自定义 - {Path.GetFileNameWithoutExtension(sourceFilePath)}";
        var targetPath = Path.Combine(_customDirectory, $"{SanitizeFileName(displayName)}-{Guid.NewGuid():N}.png");
        using var sourceStream = File.OpenRead(sourceFilePath);
        var decoder = BitmapDecoder.Create(sourceStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var sourceFrame = decoder.Frames[0];
        var scaled = BuildScaledFrame(sourceFrame);
        SaveBitmap(targetPath, scaled);

        return new CursorIconDescriptor(
            Id: $"custom-{Path.GetFileNameWithoutExtension(targetPath)}",
            DisplayName: displayName,
            ImagePath: targetPath,
            HotspotX: 8,
            HotspotY: 6,
            IsCustom: true,
            SourcePath: sourceFilePath);
    }

    private IReadOnlyList<CursorIconDescriptor> GetCustomIcons()
    {
        return Directory.EnumerateFiles(_customDirectory, "*.png")
            .OrderBy(path => path)
            .Select(path =>
            {
                var fileName = Path.GetFileNameWithoutExtension(path);
                var namePart = fileName;
                var guidSeparatorIndex = fileName.LastIndexOf('-');
                if (guidSeparatorIndex > 0)
                {
                    namePart = fileName[..guidSeparatorIndex];
                }

                var displayName = namePart.Replace('_', ' ');
                return new CursorIconDescriptor(
                    Id: $"custom-{fileName}",
                    DisplayName: displayName,
                    ImagePath: path,
                    HotspotX: 8,
                    HotspotY: 6,
                    IsCustom: true);
            })
            .ToList();
    }

    private static string SanitizeFileName(string value)
    {
        var invalidChars = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            builder.Append(invalidChars.Contains(character) ? '_' : character);
        }

        return builder.ToString();
    }

    public ImageSource LoadPreview(CursorIconDescriptor descriptor)
    {
        var bitmap = LoadBitmap(descriptor.ImagePath, PreviewSize);
        bitmap.Freeze();
        return bitmap;
    }

    public void DeleteCustomIcon(CursorIconDescriptor descriptor)
    {
        if (!descriptor.IsCustom)
        {
            throw new InvalidOperationException("内置鼠标图标不能删除。");
        }

        var fullPath = Path.GetFullPath(descriptor.ImagePath);
        var customRoot = Path.GetFullPath(_customDirectory);
        if (!fullPath.StartsWith(customRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("只能删除自定义鼠标图标目录中的文件。");
        }

        if (File.Exists(fullPath))
        {
            File.Delete(fullPath);
        }
    }

    private List<CursorIconDescriptor> EnsureBuiltInIcons()
    {
        var descriptors = new List<CursorIconDescriptor>();
        var defaultNormalPath = Path.Combine(_appAssetDirectory, "default-normal.png");
        if (File.Exists(defaultNormalPath))
        {
            descriptors.Add(new CursorIconDescriptor(
                Id: "default-normal",
                DisplayName: "默认指针 - Normal",
                ImagePath: defaultNormalPath,
                HotspotX: 14,
                HotspotY: 10,
                IsCustom: false));
        }

        var definitions = new[]
        {
            new BuiltInDefinition("neon-arrow", "霓虹渐变指针", CreateNeonArrowDrawing),
            new BuiltInDefinition("classic-arrow", "经典白色箭头", CreateClassicArrowDrawing),
            new BuiltInDefinition("glass-arrow", "深色玻璃指针", CreateGlassArrowDrawing),
            new BuiltInDefinition("sunset-arrow", "日落暖光指针", CreateSunsetArrowDrawing),
            new BuiltInDefinition("mint-arrow", "薄荷清透指针", CreateMintArrowDrawing)
        };

        foreach (var definition in definitions)
        {
            var filePath = Path.Combine(_builtInDirectory, $"{definition.Id}.png");
            if (!File.Exists(filePath))
            {
                SaveDrawing(filePath, definition.Factory());
            }

            descriptors.Add(new CursorIconDescriptor(
                Id: definition.Id,
                DisplayName: definition.DisplayName,
                ImagePath: filePath,
                HotspotX: 8,
                HotspotY: 6,
                IsCustom: false));
        }

        return descriptors;
    }

    private static DrawingGroup CreateNeonArrowDrawing()
    {
        var group = new DrawingGroup();
        var body = BuildArrowBody(new SolidColorBrush(Color.FromRgb(255, 255, 255)), new Pen(new SolidColorBrush(Color.FromRgb(26, 31, 47)), 3));
        group.Children.Add(CreateGlow(body.Geometry, Color.FromRgb(255, 89, 213), 16, 0.45));
        group.Children.Add(CreateGlow(body.Geometry, Color.FromRgb(72, 242, 255), 9, 0.55));
        group.Children.Add(body);
        group.Children.Add(new GeometryDrawing(
            new SolidColorBrush(Color.FromRgb(77, 239, 255)),
            null,
            Geometry.Parse("M18,17 L32,23 L23,27 Z")));
        group.Children.Add(new GeometryDrawing(
            new SolidColorBrush(Color.FromRgb(255, 204, 82)),
            null,
            new EllipseGeometry(new System.Windows.Point(19, 23), 4.5, 4.5)));
        return group;
    }

    private static DrawingGroup CreateClassicArrowDrawing()
    {
        var group = new DrawingGroup();
        group.Children.Add(BuildArrowBody(
            new SolidColorBrush(Color.FromRgb(255, 255, 255)),
            new Pen(new SolidColorBrush(Color.FromRgb(21, 21, 21)), 2.4)));
        group.Children.Add(new GeometryDrawing(
            new SolidColorBrush(Color.FromRgb(226, 226, 226)),
            null,
            Geometry.Parse("M16,14 L27,19 L21,22 Z")));
        return group;
    }

    private static DrawingGroup CreateGlassArrowDrawing()
    {
        var group = new DrawingGroup();
        var glassBrush = new LinearGradientBrush(
            Color.FromArgb(240, 220, 231, 246),
            Color.FromArgb(230, 125, 171, 226),
            62);
        group.Children.Add(CreateGlow(Geometry.Parse("M8,6 L8,50 L18,37 L25,62 L38,57 L29,32 L47,31 Z"), Color.FromRgb(122, 165, 255), 12, 0.35));
        group.Children.Add(BuildArrowBody(glassBrush, new Pen(new SolidColorBrush(Color.FromRgb(33, 48, 65)), 2.8)));
        group.Children.Add(new GeometryDrawing(
            new SolidColorBrush(Color.FromArgb(180, 255, 255, 255)),
            null,
            Geometry.Parse("M13,11 L27,18 L17,22 Z")));
        group.Children.Add(new GeometryDrawing(
            new SolidColorBrush(Color.FromRgb(132, 255, 243)),
            null,
            new EllipseGeometry(new System.Windows.Point(18, 23), 4.2, 4.2)));
        return group;
    }

    private static DrawingGroup CreateSunsetArrowDrawing()
    {
        var group = new DrawingGroup();
        var gradient = new LinearGradientBrush(
            Color.FromRgb(255, 247, 237),
            Color.FromRgb(251, 146, 60),
            70);
        group.Children.Add(CreateGlow(Geometry.Parse("M8,6 L8,50 L18,37 L25,62 L38,57 L29,32 L47,31 Z"), Color.FromRgb(251, 146, 60), 11, 0.4));
        group.Children.Add(BuildArrowBody(gradient, new Pen(new SolidColorBrush(Color.FromRgb(124, 45, 18)), 2.8)));
        group.Children.Add(new GeometryDrawing(
            new SolidColorBrush(Color.FromRgb(254, 215, 170)),
            null,
            Geometry.Parse("M17,15 L31,22 L22,26 Z")));
        group.Children.Add(new GeometryDrawing(
            new SolidColorBrush(Color.FromRgb(255, 237, 213)),
            null,
            new EllipseGeometry(new System.Windows.Point(20, 24), 4.6, 4.6)));
        return group;
    }

    private static DrawingGroup CreateMintArrowDrawing()
    {
        var group = new DrawingGroup();
        var gradient = new LinearGradientBrush(
            Color.FromRgb(236, 253, 245),
            Color.FromRgb(16, 185, 129),
            68);
        group.Children.Add(CreateGlow(Geometry.Parse("M8,6 L8,50 L18,37 L25,62 L38,57 L29,32 L47,31 Z"), Color.FromRgb(45, 212, 191), 10, 0.35));
        group.Children.Add(BuildArrowBody(gradient, new Pen(new SolidColorBrush(Color.FromRgb(17, 94, 89)), 2.8)));
        group.Children.Add(new GeometryDrawing(
            new SolidColorBrush(Color.FromRgb(167, 243, 208)),
            null,
            Geometry.Parse("M17,15 L29,21 L21,25 Z")));
        group.Children.Add(new GeometryDrawing(
            new SolidColorBrush(Color.FromRgb(15, 118, 110)),
            null,
            new EllipseGeometry(new System.Windows.Point(19, 24), 4.1, 4.1)));
        return group;
    }

    private static GeometryDrawing BuildArrowBody(Brush fill, Pen pen)
    {
        return new GeometryDrawing(
            fill,
            pen,
            Geometry.Parse("M8,6 L8,50 L18,37 L25,62 L38,57 L29,32 L47,31 Z"));
    }

    private static GeometryDrawing CreateGlow(Geometry geometry, Color color, double blurRadius, double opacity)
    {
        var drawing = new GeometryDrawing(
            new SolidColorBrush(Color.FromArgb((byte)(opacity * 255), color.R, color.G, color.B)),
            null,
            geometry);
        drawing.Freeze();

        var effect = new BlurEffectProxy(blurRadius);
        return effect.Apply(drawing);
    }

    private static BitmapFrame BuildScaledFrame(BitmapSource source)
    {
        var drawingVisual = new DrawingVisual();
        using (var context = drawingVisual.RenderOpen())
        {
            context.DrawImage(source, FitIntoCanvas(source.PixelWidth, source.PixelHeight));
        }

        var renderTarget = new RenderTargetBitmap(IconCanvasSize, IconCanvasSize, 96, 96, PixelFormats.Pbgra32);
        renderTarget.Render(drawingVisual);
        renderTarget.Freeze();
        return BitmapFrame.Create(renderTarget);
    }

    private static Rect FitIntoCanvas(double width, double height)
    {
        if (width <= 0 || height <= 0)
        {
            return new Rect(0, 0, IconCanvasSize, IconCanvasSize);
        }

        var scale = Math.Min(IconOutputSize / width, IconOutputSize / height);
        var targetWidth = width * scale;
        var targetHeight = height * scale;
        return new Rect(0, 0, targetWidth, targetHeight);
    }

    private static BitmapImage LoadBitmap(string path, int decodePixelWidth)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.UriSource = new Uri(path, UriKind.Absolute);
        image.DecodePixelWidth = decodePixelWidth;
        image.EndInit();
        return image;
    }

    private static void SaveDrawing(string path, Drawing drawing)
    {
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, IconCanvasSize, IconCanvasSize));
            context.DrawDrawing(drawing);
        }

        var renderTarget = new RenderTargetBitmap(IconCanvasSize, IconCanvasSize, 96, 96, PixelFormats.Pbgra32);
        renderTarget.Render(visual);
        renderTarget.Freeze();
        SaveBitmap(path, BitmapFrame.Create(renderTarget));
    }

    private static void SaveBitmap(string path, BitmapSource bitmap)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private sealed record BuiltInDefinition(string Id, string DisplayName, Func<DrawingGroup> Factory);

    private sealed class BlurEffectProxy
    {
        private readonly double _radius;

        public BlurEffectProxy(double radius)
        {
            _radius = radius;
        }

        public GeometryDrawing Apply(GeometryDrawing drawing)
        {
            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen())
            {
                context.DrawDrawing(drawing);
            }

            visual.Effect = new System.Windows.Media.Effects.BlurEffect
            {
                Radius = _radius,
                KernelType = System.Windows.Media.Effects.KernelType.Gaussian
            };

            var renderTarget = new RenderTargetBitmap(IconCanvasSize, IconCanvasSize, 96, 96, PixelFormats.Pbgra32);
            renderTarget.Render(visual);
            renderTarget.Freeze();
            return new GeometryDrawing(
                new ImageBrush(renderTarget),
                null,
                new RectangleGeometry(new Rect(0, 0, IconCanvasSize, IconCanvasSize)));
        }
    }
}
