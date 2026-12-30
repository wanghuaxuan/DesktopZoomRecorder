using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using DesktopZoomRecorder.Models;
using DesktopZoomRecorder.Services;
using Microsoft.Win32;

namespace DesktopZoomRecorder;

public sealed class ExportPreviewWindow : Window
{
    private const double TimelineResizeHandleWidth = 12.0;

    private readonly string _rawVideoPath;
    private readonly IReadOnlyList<RecordedMouseSample> _mouseSamples;
    private ExportOptions _options;
    private readonly Grid _rootGrid;
    private readonly Grid _previewHost;
    private readonly Grid _previewViewport;
    private readonly Border _previewFrame;
    private readonly Button _previewFullscreenButton;
    private readonly ScaleTransform _previewScaleTransform = new(1.0, 1.0);
    private readonly TranslateTransform _previewTranslateTransform = new(0.0, 0.0);
    private readonly MediaElement _mediaElement;
    private readonly Image _cursorOverlayImage;
    private readonly List<MediaElement> _audioPreviewElements = new();
    private readonly ObservableCollection<ZoomEventEditorItem> _items;
    private readonly ObservableCollection<CutRangeEditorItem> _cutItems = new();
    private readonly ObservableCollection<SpeedRangeEditorItem> _speedItems = new();
    private readonly ObservableCollection<AudioTrackEditorItem> _audioItems = new();
    private readonly ObservableCollection<VideoAspectRatio> _aspectRatios = new();
    private readonly Func<IReadOnlyList<ZoomEvent>, double, double, IReadOnlyList<CutRange>, IReadOnlyList<SpeedRange>, ExportOptions, IProgress<ExportProgress>, CancellationToken, Task<string>>? _renderPreviewAsync;
    private readonly Func<IReadOnlyList<ZoomEvent>, double, double, IReadOnlyList<CutRange>, IReadOnlyList<SpeedRange>, ExportOptions, IProgress<ExportProgress>, CancellationToken, Task>? _confirmExportAsync;
    private readonly TextBlock _statusTextBlock;
    private readonly Slider _positionSlider;
    private readonly TextBlock _timeTextBlock;
    private readonly TextBlock _timelineHintTextBlock;
    private readonly Canvas _timelineEditorCanvas;
    private readonly Canvas _timelineLabelCanvas;
    private readonly ProgressBar _previewProgressBar;
    private readonly Button _confirmExportButton;
    private readonly Button _renderPreviewButton;
    private readonly Line _timelinePlayheadLine;
    private readonly ComboBox _aspectRatioComboBox;
    private readonly ScrollViewer _timelineScrollViewer;
    private readonly Slider _audioVolumeSlider;
    private readonly TextBlock _audioVolumeTextBlock;
    private readonly DispatcherTimer _positionTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private double _cursorSourcePixelWidth = 1.0;
    private double _cursorSourcePixelHeight = 1.0;
    private bool _isDraggingPosition;
    private bool _isDraggingTimelinePlayhead;
    private bool _isPlaying;
    private bool _isRenderingPreview;
    private bool _isShowingRenderedEffectPreview;
    private bool _isInitializingPreview = true;
    private bool _isPreviewFullscreen;
    private bool _hasReachedPreviewEnd;
    private WindowState _previousWindowState;
    private WindowStyle _previousWindowStyle;
    private ResizeMode _previousResizeMode;
    private GridLength[]? _previousRootRowHeights;
    private TimelineDragState? _timelineDrag;
    private TimelineItemReference? _selectedTimelineItem;
    private CancellationTokenSource? _activeExportCancellation;
    private bool _isConfirmExportRunning;
    private double _trimStartSeconds;
    private double _trimEndSeconds = 1.0;
    private static readonly double[] TimelineTickSteps = [0.05, 0.1, 0.2, 0.5, 1, 2, 5, 10, 15, 30, 60];
    private double _timelineTickFrequency = 1.0;
    private double _timelinePixelsPerSecond = 48.0;

    public ExportPreviewWindow(
        string videoPath,
        IReadOnlyList<RecordedClick> clicks,
        IReadOnlyList<RecordedMouseSample> mouseSamples,
        ExportOptions options,
        Func<IReadOnlyList<ZoomEvent>, double, double, IReadOnlyList<CutRange>, IReadOnlyList<SpeedRange>, ExportOptions, IProgress<ExportProgress>, CancellationToken, Task<string>>? renderPreviewAsync = null,
        Func<IReadOnlyList<ZoomEvent>, double, double, IReadOnlyList<CutRange>, IReadOnlyList<SpeedRange>, ExportOptions, IProgress<ExportProgress>, CancellationToken, Task>? confirmExportAsync = null)
    {
        Title = "视频预览与放大时间线";
        Width = 1100;
        Height = 820;
        MinWidth = 860;
        MinHeight = 640;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.CanResize;
        WindowState = WindowState.Maximized;
        _rawVideoPath = videoPath;
        _mouseSamples = mouseSamples.OrderBy(sample => sample.Timestamp).ToList();
        _options = options;
        _renderPreviewAsync = renderPreviewAsync;
        _confirmExportAsync = confirmExportAsync;

        _items = new ObservableCollection<ZoomEventEditorItem>(
            options.EnableClickZoom
                ? clicks.Select(click => new ZoomEventEditorItem(click, options.ClickLeadSeconds, options.ZoomDurationSeconds))
                : []);
        foreach (var item in _items)
        {
            AttachZoomItemHandlers(item);
        }
        UpdateDurationLimits();
        _cutItems.CollectionChanged += (_, e) =>
        {
            if (e.OldItems is not null)
            {
                foreach (CutRangeEditorItem item in e.OldItems)
                {
                    item.PropertyChanged -= OnCutRangeItemPropertyChanged;
                    ClearSelectionIfRemoved(item);
                }
            }

            if (e.NewItems is not null)
            {
                foreach (CutRangeEditorItem item in e.NewItems)
                {
                    item.PropertyChanged += OnCutRangeItemPropertyChanged;
                }
            }

            RefreshRealtimePreviewAfterEdit();
            UpdateTimelineOverlay();
        };
        _speedItems.CollectionChanged += (_, e) =>
        {
            if (e.OldItems is not null)
            {
                foreach (SpeedRangeEditorItem item in e.OldItems)
                {
                    item.PropertyChanged -= OnSpeedRangeItemPropertyChanged;
                    ClearSelectionIfRemoved(item);
                }
            }

            if (e.NewItems is not null)
            {
                foreach (SpeedRangeEditorItem item in e.NewItems)
                {
                    item.PropertyChanged += OnSpeedRangeItemPropertyChanged;
                }
            }

            RefreshRealtimePreviewAfterEdit();
            UpdateTimelineOverlay();
        };
        if (options.AudioTracks is not null)
        {
            foreach (var track in options.AudioTracks)
            {
                _audioItems.Add(new AudioTrackEditorItem(track.Path, track.DisplayName, track.StartSeconds, track.Volume));
            }
        }
        _audioItems.CollectionChanged += (_, _) =>
        {
            RefreshAudioOptions();
            RebuildAudioPreviewElements();
            UpdateAudioVolumeControls();
            UpdateTimelineOverlay();
        };

        var root = new Grid { Margin = new Thickness(12) };
        _rootGrid = root;
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _previewHost = new Grid
        {
            ClipToBounds = true
        };
        _previewHost.SizeChanged += (_, _) => ApplyPreviewFrameAspect();
        root.Children.Add(_previewHost);

        _previewViewport = new Grid
        {
            ClipToBounds = true,
            Background = Brushes.Black
        };
        _previewFrame = new Border
        {
            Child = _previewViewport,
            Background = Brushes.Black,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 12)
        };
        _previewFrame.SizeChanged += (_, _) => ApplyPreviewFrameAspect();
        var previewTransformGroup = new TransformGroup();
        previewTransformGroup.Children.Add(_previewScaleTransform);
        previewTransformGroup.Children.Add(_previewTranslateTransform);
        _mediaElement = new MediaElement
        {
            Source = new Uri(videoPath, UriKind.Absolute),
            LoadedBehavior = MediaState.Manual,
            UnloadedBehavior = MediaState.Stop,
            Stretch = Stretch.Uniform,
            ScrubbingEnabled = true,
            RenderTransform = previewTransformGroup,
            RenderTransformOrigin = new Point(0, 0)
        };
        _mediaElement.MediaFailed += (_, e) =>
        {
            var logPath = ErrorLogService.Write(
                "普通预览播放失败",
                e.ErrorException ?? new InvalidOperationException("MediaElement 播放失败。"),
                BuildExportLogContext());
            _statusTextBlock!.Text = $"预览播放失败，日志: {logPath}";
        };
        _previewViewport.Children.Add(_mediaElement);
        RebuildAudioPreviewElements();
        _cursorOverlayImage = new Image
        {
            Width = 32 * Math.Clamp(options.CursorScale, 0.5, 3.0),
            Height = 32 * Math.Clamp(options.CursorScale, 0.5, 3.0),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Stretch = Stretch.Uniform
        };
        if (options.OverlayCursor && File.Exists(options.CursorIcon.ImagePath))
        {
            var cursorBitmap = new BitmapImage();
            cursorBitmap.BeginInit();
            cursorBitmap.CacheOption = BitmapCacheOption.OnLoad;
            cursorBitmap.UriSource = new Uri(options.CursorIcon.ImagePath, UriKind.Absolute);
            cursorBitmap.DecodePixelWidth = 64;
            cursorBitmap.EndInit();
            cursorBitmap.Freeze();
            _cursorSourcePixelWidth = Math.Max(1.0, cursorBitmap.PixelWidth);
            _cursorSourcePixelHeight = Math.Max(1.0, cursorBitmap.PixelHeight);
            _cursorOverlayImage.Source = cursorBitmap;
        }
        Panel.SetZIndex(_cursorOverlayImage, 10);
        _previewViewport.Children.Add(_cursorOverlayImage);
        _previewFullscreenButton = CreateButton("全屏预览", (_, _) => TogglePreviewFullscreen());
        _previewFullscreenButton.HorizontalAlignment = HorizontalAlignment.Right;
        _previewFullscreenButton.VerticalAlignment = VerticalAlignment.Bottom;
        _previewFullscreenButton.Margin = new Thickness(0, 0, 12, 12);
        _previewFullscreenButton.Opacity = 0.88;
        _previewViewport.Children.Add(_previewFullscreenButton);
        _previewHost.Children.Add(_previewFrame);

        var editorPanel = new Grid();
        editorPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        editorPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        editorPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        editorPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(editorPanel, 1);

        var timelinePanel = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        timelinePanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(34) });
        timelinePanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(20) });
        timelinePanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        timelinePanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(188) });
        timelinePanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        timelinePanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        timelinePanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetRow(timelinePanel, 0);
        _positionSlider = new Slider
        {
            Minimum = 0,
            Maximum = 1,
            VerticalAlignment = VerticalAlignment.Center,
            IsMoveToPointEnabled = true,
            TickPlacement = System.Windows.Controls.Primitives.TickPlacement.BottomRight,
            TickFrequency = 1.0,
            IsSnapToTickEnabled = false,
            Margin = new Thickness(0, 0, 12, 0)
        };
        _positionSlider.PreviewMouseWheel += OnPositionSliderMouseWheel;
        _positionSlider.SizeChanged += (_, _) => UpdateTimelineLabels();
        _positionSlider.PreviewMouseLeftButtonDown += OnPositionSliderMouseDown;
        _positionSlider.PreviewMouseMove += OnPositionSliderMouseMove;
        _positionSlider.PreviewMouseLeftButtonUp += OnPositionSliderMouseUp;
        _positionSlider.ValueChanged += (_, _) =>
        {
            if (_isDraggingPosition)
            {
                UpdateSeekPreview(_positionSlider.Value);
            }
        };
        var timelineSurface = new Grid
        {
            ClipToBounds = true,
            Margin = new Thickness(0, 0, 12, 0),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand
        };
        timelineSurface.PreviewMouseLeftButtonDown += OnTimelineSurfaceMouseDown;
        timelineSurface.PreviewMouseMove += OnTimelineSurfaceMouseMove;
        timelineSurface.PreviewMouseLeftButtonUp += OnTimelineSurfaceMouseUp;
        timelineSurface.Children.Add(_positionSlider);
        timelinePanel.Children.Add(timelineSurface);

        _timelineLabelCanvas = new Canvas
        {
            Height = 20,
            ClipToBounds = true,
            Margin = new Thickness(0, 0, 12, 0)
        };
        Grid.SetRow(_timelineLabelCanvas, 1);
        timelinePanel.Children.Add(_timelineLabelCanvas);

        _timeTextBlock = new TextBlock
        {
            MinWidth = 120,
            VerticalAlignment = VerticalAlignment.Center,
            Text = "00:00 / 00:00"
        };
        Grid.SetColumn(_timeTextBlock, 1);
        Grid.SetRowSpan(_timeTextBlock, 2);
        timelinePanel.Children.Add(_timeTextBlock);

        _timelineHintTextBlock = new TextBlock
        {
            MinWidth = 260,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Brushes.DimGray,
            Text = "刻度: 1 秒，Ctrl + 鼠标滚轮调整精度"
        };
        Grid.SetColumn(_timelineHintTextBlock, 2);
        Grid.SetRowSpan(_timelineHintTextBlock, 2);
        timelinePanel.Children.Add(_timelineHintTextBlock);

        var timelineToolbar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 6) };
        var addZoomButton = CreateButton("添加缩放", (_, _) => AddZoomRangeAtCurrent());
        addZoomButton.IsEnabled = _options.EnableClickZoom;
        timelineToolbar.Children.Add(addZoomButton);
        timelineToolbar.Children.Add(CreateButton("添加剪辑", (_, _) => AddCutRangeAtCurrent()));
        timelineToolbar.Children.Add(CreateButton("添加慢放", (_, _) => AddSpeedRangeAtCurrent(0.5)));
        timelineToolbar.Children.Add(CreateButton("添加快放", (_, _) => AddSpeedRangeAtCurrent(2.0)));
        timelineToolbar.Children.Add(new TextBlock
        {
            Text = "拖动块调整位置，拖左右边调整时间长度，Backspace/Delete 删除选中效果",
            Foreground = Brushes.DimGray,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0)
        });
        Grid.SetRow(timelineToolbar, 2);
        Grid.SetColumnSpan(timelineToolbar, 3);
        timelinePanel.Children.Add(timelineToolbar);

        _timelineEditorCanvas = new Canvas
        {
            Background = new SolidColorBrush(Color.FromRgb(24, 26, 30)),
            ClipToBounds = true,
            Height = 188,
            MinHeight = 188,
            AllowDrop = true
        };
        _timelineEditorCanvas.Drop += OnAudioDrop;
        _timelineEditorCanvas.DragOver += OnAudioDragOver;
        _timelineEditorCanvas.PreviewMouseLeftButtonDown += OnTimelineEditorMouseDown;
        _timelineEditorCanvas.PreviewMouseLeftButtonDown += OnTimelineOverlayMouseDown;
        _timelineEditorCanvas.PreviewMouseMove += OnTimelineOverlayMouseMove;
        _timelineEditorCanvas.PreviewMouseMove += OnTimelineEditorMouseMove;
        _timelineEditorCanvas.PreviewMouseLeftButtonUp += OnTimelineOverlayMouseUp;
        _timelineEditorCanvas.PreviewMouseLeftButtonUp += OnTimelineEditorMouseUp;
        _timelineEditorCanvas.SizeChanged += (_, _) => UpdateTimelineOverlay();
        _timelinePlayheadLine = new Line
        {
            Stroke = Brushes.White,
            StrokeThickness = 2,
            Opacity = 0.95,
            IsHitTestVisible = false
        };
        _timelineScrollViewer = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(0, 0, 12, 0),
            Content = _timelineEditorCanvas
        };
        _timelineScrollViewer.ScrollChanged += (_, _) =>
        {
            UpdateTimelineLabels();
            UpdateTimelinePlayhead();
        };
        Grid.SetRow(_timelineScrollViewer, 3);
        timelinePanel.Children.Add(_timelineScrollViewer);
        var audioToolbar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 6, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        audioToolbar.Children.Add(CreateButton("添加音频", (_, _) => AddAudioTrackFromDialog()));
        audioToolbar.Children.Add(new TextBlock
        {
            Text = "音量",
            Foreground = Brushes.DimGray,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 6, 0)
        });
        _audioVolumeSlider = new Slider
        {
            Width = 140,
            Minimum = 0,
            Maximum = 3,
            TickFrequency = 0.1,
            IsSnapToTickEnabled = false,
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = false,
            Margin = new Thickness(0, 0, 8, 0)
        };
        _audioVolumeSlider.ValueChanged += (_, _) => ApplySelectedAudioVolumeFromSlider();
        audioToolbar.Children.Add(_audioVolumeSlider);
        _audioVolumeTextBlock = new TextBlock
        {
            Text = "未选中音频",
            MinWidth = 72,
            Foreground = Brushes.DimGray,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        audioToolbar.Children.Add(_audioVolumeTextBlock);
        audioToolbar.Children.Add(new TextBlock
        {
            Text = "拖入音频到下方轨道，选中后可调音量或 Delete 删除",
            Foreground = Brushes.DimGray,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0)
        });
        Grid.SetRow(audioToolbar, 4);
        Grid.SetColumnSpan(audioToolbar, 3);
        timelinePanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        timelinePanel.Children.Add(audioToolbar);
        editorPanel.Children.Add(timelinePanel);

        var footerBar = new Grid
        {
            Margin = new Thickness(0, 0, 0, 12)
        };
        footerBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footerBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetRow(footerBar, 3);

        var leftControls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        leftControls.Children.Add(CreateButton("播放", (_, _) => Play()));
        leftControls.Children.Add(CreateButton("暂停", (_, _) => Pause()));
        leftControls.Children.Add(CreateButton("从头播放", (_, _) =>
        {
            _hasReachedPreviewEnd = false;
            _mediaElement.Position = TimeSpan.Zero;
            Play();
        }));
        _renderPreviewButton = CreateButton("生成完整特效预览", async (_, _) => await RenderEffectPreviewAsync());
        leftControls.Children.Add(_renderPreviewButton);
        leftControls.Children.Add(new TextBlock
        {
            Text = "导出比例",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 6, 0)
        });
        _aspectRatioComboBox = new ComboBox
        {
            Width = 150,
            Margin = new Thickness(0, 0, 10, 0),
            Padding = new Thickness(6, 2, 6, 2),
            DisplayMemberPath = nameof(VideoAspectRatio.DisplayName)
        };
        _aspectRatioComboBox.ItemsSource = _aspectRatios;
        LoadAspectRatios();
        _aspectRatioComboBox.SelectedItem = _aspectRatios.FirstOrDefault(item => item.Id == _options.AspectRatio.Id);
        _aspectRatioComboBox.SelectionChanged += (_, _) =>
        {
            if (_aspectRatioComboBox.SelectedItem is VideoAspectRatio aspectRatio)
            {
                _options = _options with { AspectRatio = aspectRatio };
                ApplyPreviewFrameAspect();
            }
        };
        leftControls.Children.Add(_aspectRatioComboBox);
        _previewProgressBar = new ProgressBar
        {
            Width = 160,
            Height = 10,
            Margin = new Thickness(0, 0, 10, 0),
            Minimum = 0,
            Maximum = 100,
            Value = 0,
            IsIndeterminate = false,
            Visibility = Visibility.Collapsed,
            VerticalAlignment = VerticalAlignment.Center
        };
        leftControls.Children.Add(_previewProgressBar);
        _statusTextBlock = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Brushes.DimGray,
            Text = "实时预览放大效果；点击“生成完整特效预览”可检查点击特效和声音。"
        };
        leftControls.Children.Add(_statusTextBlock);
        footerBar.Children.Add(leftControls);

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        Grid.SetColumn(footer, 1);
        footer.Children.Add(CreateButton("关闭", (_, _) =>
        {
            DialogResult = false;
            Close();
        }));
        _confirmExportButton = CreateButton("确认导出", async (_, _) => await ConfirmExportAsync());
        footer.Children.Add(_confirmExportButton);
        footerBar.Children.Add(footer);
        editorPanel.Children.Add(footerBar);
        root.Children.Add(editorPanel);

        Content = root;
        _mediaElement.MediaOpened += (_, _) =>
        {
            var duration = GetNaturalDurationSeconds();
            _positionSlider.Maximum = Math.Max(1, duration);
            UpdateTimelineTickFrequency();
            _trimStartSeconds = 0;
            _trimEndSeconds = duration;
            UpdateTimeText(_mediaElement.Position.TotalSeconds, duration);
            UpdateTimelineLabels();
            UpdateTimelineOverlay();
            ApplyPreviewFrameAspect();
            ApplyRealtimeZoomPreview();
        };
        _mediaElement.MediaEnded += (_, _) => HandlePreviewMediaEnded();
        Loaded += (_, _) =>
        {
            _positionTimer.Tick += (_, _) => UpdatePlaybackPosition();
            _positionTimer.Start();
            CompositionTarget.Rendering += OnCompositionRendering;
            _isInitializingPreview = false;
            Play();
        };
        Closed += (_, _) =>
        {
            CancelActiveExport();
            _positionTimer.Stop();
            CompositionTarget.Rendering -= OnCompositionRendering;
            CloseAudioPreviewElements();
            _mediaElement.Close();
        };
        PreviewKeyDown += OnPreviewKeyDown;
        PreviewKeyUp += OnPreviewKeyUp;
    }

    public IReadOnlyList<ZoomEvent> ZoomEvents => _options.EnableClickZoom
        ? _items.Select(item => item.ToZoomEvent()).ToList()
        : [];

    public double TrimStartSeconds => _trimStartSeconds;

    public double TrimEndSeconds => _trimEndSeconds;

    public IReadOnlyList<CutRange> CutRanges => _cutItems
        .Select(item => item.ToCutRange())
        .Where(range => range.EndSeconds - range.StartSeconds >= 0.05)
        .OrderBy(range => range.StartSeconds)
        .ToList();

    public IReadOnlyList<SpeedRange> SpeedRanges => _speedItems
        .Select(item => item.ToSpeedRange())
        .Where(range => range.EndSeconds - range.StartSeconds >= 0.05 && Math.Abs(range.Speed - 1.0) >= 0.001)
        .OrderBy(range => range.StartSeconds)
        .ToList();

    public IReadOnlyList<AudioTrack> AudioTracks => _audioItems
        .Select(item => item.ToAudioTrack())
        .Where(track => File.Exists(track.Path))
        .ToList();

    private void UpdateDurationLimits()
    {
        var ordered = _items
            .OrderBy(item => item.Timestamp.TotalSeconds)
            .ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            var current = ordered[i];
            if (i + 1 >= ordered.Count)
            {
                current.MaxDurationSeconds = 60.0;
                continue;
            }

            var next = ordered[i + 1];
            var nextZoomStart = next.Timestamp.TotalSeconds - next.LeadSeconds;
            current.MaxDurationSeconds = Math.Max(0.08, nextZoomStart - current.Timestamp.TotalSeconds);
        }
    }

    private void OnCutRangeItemPropertyChanged(object? sender, EventArgs e)
    {
        RefreshRealtimePreviewAfterEdit();
        UpdateTimelineOverlay();
    }

    private void AttachZoomItemHandlers(ZoomEventEditorItem item)
    {
        item.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ZoomEventEditorItem.Timestamp) ||
                e.PropertyName == nameof(ZoomEventEditorItem.LeadSeconds))
            {
                UpdateDurationLimits();
            }

            if (e.PropertyName == nameof(ZoomEventEditorItem.Timestamp) ||
                e.PropertyName == nameof(ZoomEventEditorItem.LeadSeconds) ||
                e.PropertyName == nameof(ZoomEventEditorItem.DurationSeconds))
            {
                RefreshRealtimePreviewAfterEdit();
            }
        };
    }

    private void OnSpeedRangeItemPropertyChanged(object? sender, EventArgs e)
    {
        RefreshRealtimePreviewAfterEdit();
        UpdateTimelineOverlay();
    }

    private void ClearSelectionIfRemoved(object item)
    {
        if (_selectedTimelineItem is not null && ReferenceEquals(_selectedTimelineItem.Item, item))
        {
            _selectedTimelineItem = null;
        }
    }

    private void OnCompositionRendering(object? sender, EventArgs e)
    {
        if (_hasReachedPreviewEnd)
        {
            return;
        }

        ApplyRealtimeZoomPreview();
        SyncAudioPreviewToVideo();
    }

    private void ReturnToRealtimePreview()
    {
        _hasReachedPreviewEnd = false;
        if (!_isShowingRenderedEffectPreview)
        {
            return;
        }

        var currentPosition = _mediaElement.Position;
        var wasPlaying = _isPlaying;
        _mediaElement.Source = new Uri(_rawVideoPath, UriKind.Absolute);
        _mediaElement.Position = TimeSpan.FromSeconds(Math.Max(0, currentPosition.TotalSeconds));
        _isShowingRenderedEffectPreview = false;
        ResetRealtimeZoomPreview();
        _statusTextBlock.Text = "实时预览放大效果；点击“生成完整特效预览”可检查点击特效和声音。";
        if (wasPlaying)
        {
            Play();
        }
    }

    private void RebuildAudioPreviewElements()
    {
        if (_previewViewport is null)
        {
            return;
        }

        CloseAudioPreviewElements();
        if (_audioItems.Count == 0)
        {
            return;
        }

        foreach (var item in _audioItems.Where(item => File.Exists(item.Path)))
        {
            var audioElement = new MediaElement
            {
                Source = new Uri(item.Path, UriKind.Absolute),
                LoadedBehavior = MediaState.Manual,
                UnloadedBehavior = MediaState.Stop,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false,
                Volume = Math.Clamp(item.Volume, 0.0, 1.0),
                Tag = item
            };
            _audioPreviewElements.Add(audioElement);
            _previewViewport.Children.Add(audioElement);
        }
    }

    private void CloseAudioPreviewElements()
    {
        if (_previewViewport is not null)
        {
            foreach (var element in _audioPreviewElements)
            {
                _previewViewport.Children.Remove(element);
                element.Close();
            }
        }

        _audioPreviewElements.Clear();
    }

    private void SyncAudioPreviewToVideo()
    {
        if (_isShowingRenderedEffectPreview || _isRenderingPreview || _audioPreviewElements.Count == 0)
        {
            PauseAudioPreviewElements();
            return;
        }

        var videoSeconds = _mediaElement.Position.TotalSeconds;
        var duration = GetNaturalDurationSeconds();
        foreach (var element in _audioPreviewElements)
        {
            if (element.Tag is not AudioTrackEditorItem item)
            {
                continue;
            }

            element.Volume = Math.Clamp(item.Volume, 0.0, 1.0);
            var relativeSeconds = videoSeconds - item.StartSeconds;
            if (!_isPlaying || relativeSeconds < 0 || videoSeconds > duration)
            {
                element.Pause();
                continue;
            }

            if (Math.Abs(element.Position.TotalSeconds - relativeSeconds) > 0.2)
            {
                element.Position = TimeSpan.FromSeconds(relativeSeconds);
            }

            element.Play();
        }
    }

    private void PauseAudioPreviewElements()
    {
        foreach (var element in _audioPreviewElements)
        {
            element.Pause();
        }
    }

    private void StopAudioPreviewElements()
    {
        foreach (var element in _audioPreviewElements)
        {
            element.Stop();
        }
    }

    private void SeekAudioPreviewElements(double videoSeconds)
    {
        foreach (var element in _audioPreviewElements)
        {
            if (element.Tag is not AudioTrackEditorItem item)
            {
                continue;
            }

            var relativeSeconds = videoSeconds - item.StartSeconds;
            if (relativeSeconds < 0)
            {
                element.Stop();
            }
            else
            {
                element.Position = TimeSpan.FromSeconds(relativeSeconds);
                if (_isPlaying && !_isShowingRenderedEffectPreview && !_isRenderingPreview)
                {
                    element.Play();
                }
            }
        }
    }

    private void RefreshRealtimePreviewAfterEdit()
    {
        if (_isInitializingPreview)
        {
            return;
        }

        ReturnToRealtimePreview();
        ApplyRealtimeZoomPreview();
    }

    private void ResetRealtimeZoomPreview()
    {
        _previewScaleTransform.ScaleX = 1.0;
        _previewScaleTransform.ScaleY = 1.0;
        _previewTranslateTransform.X = 0.0;
        _previewTranslateTransform.Y = 0.0;
        UpdateRealtimeCursorOverlay();
    }

    private void ApplyRealtimeZoomPreview()
    {
        if (_isShowingRenderedEffectPreview || _isRenderingPreview)
        {
            _mediaElement.SpeedRatio = 1.0;
            _cursorOverlayImage.Visibility = Visibility.Collapsed;
            return;
        }

        ApplyRealtimeSpeedPreview();

        var viewportWidth = _previewViewport.ActualWidth;
        var viewportHeight = _previewViewport.ActualHeight;
        if (viewportWidth <= 0 || viewportHeight <= 0)
        {
            ResetRealtimeZoomPreview();
            return;
        }

        var currentSeconds = _mediaElement.Position.TotalSeconds;
        if (TryGetRealtimeZoom(currentSeconds, out var zoomEvent, out var zoomFactor))
        {
            ApplyRealtimeViewportTransform(zoomEvent.X, zoomEvent.Y, zoomFactor, viewportWidth, viewportHeight);
            UpdateRealtimeCursorOverlay();
            return;
        }

        if (TryGetRealtimeMouseFollow(currentSeconds, out var followX, out var followY, out var followZoomFactor))
        {
            ApplyRealtimeViewportTransform(followX, followY, followZoomFactor, viewportWidth, viewportHeight);
            UpdateRealtimeCursorOverlay();
            return;
        }

        ResetRealtimeZoomPreview();
        ApplyRealtimeSpeedPreview();
    }

    private void ApplyRealtimeSpeedPreview()
    {
        if (_isShowingRenderedEffectPreview || _isRenderingPreview)
        {
            _mediaElement.SpeedRatio = 1.0;
            return;
        }

        var currentSeconds = _mediaElement.Position.TotalSeconds;
        var activeSpeed = SpeedRanges.FirstOrDefault(range => currentSeconds >= range.StartSeconds && currentSeconds <= range.EndSeconds);
        _mediaElement.SpeedRatio = activeSpeed.EndSeconds > activeSpeed.StartSeconds
            ? Math.Clamp(activeSpeed.Speed, 0.1, 4.0)
            : 1.0;
    }

    private bool TryGetRealtimeZoom(double currentSeconds, out ZoomEvent zoomEvent, out double zoomFactor)
    {
        var orderedEvents = CoalesceZoomEvents(ZoomEvents
            .Where(item => item.Timestamp.TotalSeconds >= 0)
            .OrderBy(item => item.Timestamp)
            .ToList());
        var cursor = 0.0;

        for (var i = 0; i < orderedEvents.Count; i++)
        {
            var current = orderedEvents[i];
            var clickTime = current.Timestamp.TotalSeconds;
            var rawZoomStart = Math.Max(0, clickTime - Math.Max(0, current.LeadSeconds));
            var rawZoomEnd = clickTime + Math.Max(0.08, current.DurationSeconds);
            var connectedToPrevious = i > 0 &&
                                      rawZoomStart <= orderedEvents[i - 1].Timestamp.TotalSeconds + Math.Max(0.08, orderedEvents[i - 1].DurationSeconds) + 0.001;
            var connectedToNext = i + 1 < orderedEvents.Count &&
                                  orderedEvents[i + 1].Timestamp.TotalSeconds - Math.Max(0, orderedEvents[i + 1].LeadSeconds) <= rawZoomEnd + 0.001;
            var zoomStart = Math.Max(cursor, rawZoomStart);
            var zoomEnd = rawZoomEnd;
            if (i + 1 < orderedEvents.Count)
            {
                zoomEnd = Math.Min(zoomEnd, orderedEvents[i + 1].Timestamp.TotalSeconds - Math.Max(0, orderedEvents[i + 1].LeadSeconds));
            }

            if (currentSeconds >= zoomStart && currentSeconds <= zoomEnd)
            {
                zoomEvent = current;
                zoomFactor = CalculateRealtimeZoomFactor(
                    currentSeconds,
                    zoomStart,
                    zoomEnd,
                    clickTime,
                    Math.Max(1.0, _options.ZoomFactor),
                    Math.Max(0.0, _options.ZoomSmoothSeconds),
                    !connectedToPrevious,
                    !connectedToNext);
                return zoomFactor > 1.001;
            }

            cursor = Math.Max(cursor, zoomEnd);
        }

        zoomEvent = default!;
        zoomFactor = 1.0;
        return false;
    }

    private bool TryGetRealtimeMouseFollow(double currentSeconds, out double x, out double y, out double zoomFactor)
    {
        x = 0;
        y = 0;
        zoomFactor = Math.Max(1.0, _options.MouseFollowZoomFactor);
        if (!_options.EnableMouseFollow || zoomFactor <= 1.001 || _mouseSamples.Count == 0)
        {
            return false;
        }

        var duration = GetNaturalDurationSeconds();
        var stepSeconds = 1.0 / Math.Clamp(_options.Fps, 5, 120);
        var smoothing = Math.Clamp(_options.MouseFollowSmoothSeconds, 0.0, 3.0);
        var alpha = smoothing <= 0.001
            ? 1.0
            : Math.Clamp(stepSeconds / (smoothing + stepSeconds), 0.005, 1.0);
        double? smoothedX = null;
        double? smoothedY = null;
        var sampleIndex = 0;

        for (var t = 0.0; t <= currentSeconds + 0.001; t += stepSeconds)
        {
            if (!TryGetMousePositionAt(t, duration, ref sampleIndex, out var sampleX, out var sampleY))
            {
                continue;
            }

            smoothedX = smoothedX is null ? sampleX : Lerp(smoothedX.Value, sampleX, alpha);
            smoothedY = smoothedY is null ? sampleY : Lerp(smoothedY.Value, sampleY, alpha);
        }

        if (smoothedX is null || smoothedY is null)
        {
            return false;
        }

        x = smoothedX.Value;
        y = smoothedY.Value;
        return true;
    }

    private bool TryGetMousePositionAt(double timeSeconds, double durationSeconds, ref int sampleIndex, out double x, out double y)
    {
        x = 0;
        y = 0;
        while (sampleIndex + 1 < _mouseSamples.Count && _mouseSamples[sampleIndex + 1].Timestamp.TotalSeconds <= timeSeconds)
        {
            sampleIndex++;
        }

        var previous = _mouseSamples[sampleIndex].Timestamp.TotalSeconds <= timeSeconds || sampleIndex == 0
            ? _mouseSamples[sampleIndex]
            : (RecordedMouseSample?)null;
        var next = sampleIndex + 1 < _mouseSamples.Count
            ? _mouseSamples[sampleIndex + 1]
            : (RecordedMouseSample?)null;

        previous ??= next;
        next ??= previous;

        if (previous is null || !previous.Value.Visible)
        {
            return false;
        }

        if (next is null || !next.Value.Visible)
        {
            x = previous.Value.X;
            y = previous.Value.Y;
            return timeSeconds - previous.Value.Timestamp.TotalSeconds <= Math.Max(0.25, durationSeconds);
        }

        var previousTime = previous.Value.Timestamp.TotalSeconds;
        var nextTime = next.Value.Timestamp.TotalSeconds;
        if (nextTime <= previousTime)
        {
            x = previous.Value.X;
            y = previous.Value.Y;
            return true;
        }

        var amount = Math.Clamp((timeSeconds - previousTime) / (nextTime - previousTime), 0.0, 1.0);
        x = Lerp(previous.Value.X, next.Value.X, amount);
        y = Lerp(previous.Value.Y, next.Value.Y, amount);
        return true;
    }

    private void ApplyRealtimeViewportTransform(
        double sourceX,
        double sourceY,
        double zoomFactor,
        double viewportWidth,
        double viewportHeight)
    {
        var videoWidth = _mediaElement.NaturalVideoWidth > 0 ? _mediaElement.NaturalVideoWidth : viewportWidth;
        var videoHeight = _mediaElement.NaturalVideoHeight > 0 ? _mediaElement.NaturalVideoHeight : viewportHeight;
        var videoScale = Math.Min(viewportWidth / videoWidth, viewportHeight / videoHeight);
        var displayedWidth = videoWidth * videoScale;
        var displayedHeight = videoHeight * videoScale;
        var videoLeft = (viewportWidth - displayedWidth) / 2.0;
        var videoTop = (viewportHeight - displayedHeight) / 2.0;
        var focusX = videoLeft + (sourceX / videoWidth * displayedWidth);
        var focusY = videoTop + (sourceY / videoHeight * displayedHeight);
        var minTranslateX = Math.Min(0, viewportWidth - ((videoLeft + displayedWidth) * zoomFactor));
        var maxTranslateX = Math.Max(0, -videoLeft * zoomFactor);
        var minTranslateY = Math.Min(0, viewportHeight - ((videoTop + displayedHeight) * zoomFactor));
        var maxTranslateY = Math.Max(0, -videoTop * zoomFactor);

        _previewScaleTransform.ScaleX = zoomFactor;
        _previewScaleTransform.ScaleY = zoomFactor;
        _previewTranslateTransform.X = Math.Clamp((viewportWidth / 2.0) - (focusX * zoomFactor), minTranslateX, maxTranslateX);
        _previewTranslateTransform.Y = Math.Clamp((viewportHeight / 2.0) - (focusY * zoomFactor), minTranslateY, maxTranslateY);
    }

    private void UpdateRealtimeCursorOverlay()
    {
        if (!_options.OverlayCursor ||
            _cursorOverlayImage.Source is null ||
            _isShowingRenderedEffectPreview ||
            _isRenderingPreview)
        {
            _cursorOverlayImage.Visibility = Visibility.Collapsed;
            return;
        }

        var currentSeconds = _mediaElement.Position.TotalSeconds;
        var duration = GetNaturalDurationSeconds();
        var sampleIndex = 0;
        if (!TryGetMousePositionAt(currentSeconds, duration, ref sampleIndex, out var mouseX, out var mouseY))
        {
            _cursorOverlayImage.Visibility = Visibility.Collapsed;
            return;
        }

        var viewportWidth = _previewViewport.ActualWidth;
        var viewportHeight = _previewViewport.ActualHeight;
        var videoWidth = _mediaElement.NaturalVideoWidth > 0 ? _mediaElement.NaturalVideoWidth : viewportWidth;
        var videoHeight = _mediaElement.NaturalVideoHeight > 0 ? _mediaElement.NaturalVideoHeight : viewportHeight;
        if (viewportWidth <= 0 || viewportHeight <= 0 || videoWidth <= 0 || videoHeight <= 0)
        {
            _cursorOverlayImage.Visibility = Visibility.Collapsed;
            return;
        }

        var videoScale = Math.Min(viewportWidth / videoWidth, viewportHeight / videoHeight);
        var displayedWidth = videoWidth * videoScale;
        var displayedHeight = videoHeight * videoScale;
        var videoLeft = (viewportWidth - displayedWidth) / 2.0;
        var videoTop = (viewportHeight - displayedHeight) / 2.0;
        var baseX = videoLeft + (mouseX / videoWidth * displayedWidth);
        var baseY = videoTop + (mouseY / videoHeight * displayedHeight);
        var transformedX = (baseX * _previewScaleTransform.ScaleX) + _previewTranslateTransform.X;
        var transformedY = (baseY * _previewScaleTransform.ScaleY) + _previewTranslateTransform.Y;
        var hotspotX = _options.CursorIcon.HotspotX * (_cursorOverlayImage.Width / _cursorSourcePixelWidth);
        var hotspotY = _options.CursorIcon.HotspotY * (_cursorOverlayImage.Height / _cursorSourcePixelHeight);

        _cursorOverlayImage.Visibility = Visibility.Visible;
        _cursorOverlayImage.Margin = new Thickness(
            transformedX - hotspotX,
            transformedY - hotspotY,
            0,
            0);
    }

    private static List<ZoomEvent> CoalesceZoomEvents(IReadOnlyList<ZoomEvent> zoomEvents)
    {
        if (zoomEvents.Count <= 1)
        {
            return zoomEvents.ToList();
        }

        const double mergeWindowSeconds = 0.32;
        var result = new List<ZoomEvent>();
        var cluster = new List<ZoomEvent>();

        foreach (var zoomEvent in zoomEvents)
        {
            if (cluster.Count == 0 || zoomEvent.Timestamp.TotalSeconds - cluster[^1].Timestamp.TotalSeconds <= mergeWindowSeconds)
            {
                cluster.Add(zoomEvent);
                continue;
            }

            result.Add(MergeZoomCluster(cluster));
            cluster.Clear();
            cluster.Add(zoomEvent);
        }

        if (cluster.Count > 0)
        {
            result.Add(MergeZoomCluster(cluster));
        }

        return result;
    }

    private static ZoomEvent MergeZoomCluster(IReadOnlyList<ZoomEvent> cluster)
    {
        if (cluster.Count == 1)
        {
            return cluster[0];
        }

        var last = cluster[^1];
        var averageX = (int)Math.Round(cluster.Average(item => item.X));
        var averageY = (int)Math.Round(cluster.Average(item => item.Y));
        var start = cluster.Min(item => item.Timestamp.TotalSeconds - Math.Max(0, item.LeadSeconds));
        var end = cluster.Max(item => item.Timestamp.TotalSeconds + Math.Max(0.08, item.DurationSeconds));
        return new ZoomEvent(
            last.Timestamp,
            averageX,
            averageY,
            Math.Clamp(last.Timestamp.TotalSeconds - start, 0.0, 5.0),
            Math.Max(0.08, end - last.Timestamp.TotalSeconds));
    }

    private static double CalculateRealtimeZoomFactor(
        double time,
        double zoomStart,
        double zoomEnd,
        double clickTime,
        double fullZoom,
        double smoothSeconds,
        bool rampInFromNormal,
        bool rampOutToNormal)
    {
        if (smoothSeconds <= 0.01)
        {
            return fullZoom;
        }

        var rampInEnd = rampInFromNormal ? Math.Min(clickTime, zoomStart + smoothSeconds) : zoomStart;
        var rampOutStart = rampOutToNormal ? Math.Max(clickTime, zoomEnd - smoothSeconds) : zoomEnd;

        if (rampInFromNormal && rampInEnd > zoomStart && time < rampInEnd)
        {
            return Lerp(1.0, fullZoom, SmoothStep((time - zoomStart) / (rampInEnd - zoomStart)));
        }

        if (rampOutToNormal && zoomEnd > rampOutStart && time > rampOutStart)
        {
            return Lerp(fullZoom, 1.0, SmoothStep((time - rampOutStart) / (zoomEnd - rampOutStart)));
        }

        return fullZoom;
    }

    private static double SmoothStep(double value)
    {
        var t = Math.Clamp(value, 0.0, 1.0);
        return t * t * (3.0 - (2.0 * t));
    }

    private static double Lerp(double start, double end, double amount)
    {
        return start + ((end - start) * amount);
    }

    private async Task RenderEffectPreviewAsync()
    {
        if (_renderPreviewAsync is null)
        {
            return;
        }

        if (_isRenderingPreview)
        {
            return;
        }

        try
        {
            _isRenderingPreview = true;
            _activeExportCancellation = new CancellationTokenSource();
            var cancellationToken = _activeExportCancellation.Token;
            _renderPreviewButton.IsEnabled = false;
            _confirmExportButton.IsEnabled = false;
            _statusTextBlock.Text = "正在生成完整特效预览...";
            StartProgress();
            _previewProgressBar.Visibility = Visibility.Visible;
            ResetRealtimeZoomPreview();
            _mediaElement.SpeedRatio = 1.0;
            _mediaElement.Stop();
            StopAudioPreviewElements();
            _isPlaying = false;
            var progress = new Progress<ExportProgress>(UpdateExportProgress);
            RefreshAudioOptions();
            var previewPath = await _renderPreviewAsync(ZoomEvents, TrimStartSeconds, TrimEndSeconds, CutRanges, SpeedRanges, _options, progress, cancellationToken);
            _mediaElement.Source = new Uri(previewPath, UriKind.Absolute);
            _mediaElement.Position = TimeSpan.Zero;
            _isShowingRenderedEffectPreview = true;
            Play();
            _statusTextBlock.Text = "正在播放完整特效预览。继续调整参数会切回实时预览。";
        }
        catch (OperationCanceledException)
        {
            _statusTextBlock.Text = "已取消生成完整特效预览。";
        }
        catch (Exception ex)
        {
            var logPath = ErrorLogService.Write(
                "生成完整特效预览失败",
                ex,
                BuildExportLogContext());
            _statusTextBlock.Text = "完整特效预览生成失败。";
            MessageBox.Show(this, $"{ex.Message}\n\n错误日志已保存:\n{logPath}", "生成效果预览失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isRenderingPreview = false;
            _activeExportCancellation?.Dispose();
            _activeExportCancellation = null;
            _renderPreviewButton.IsEnabled = true;
            _confirmExportButton.IsEnabled = true;
            _previewProgressBar.Visibility = Visibility.Collapsed;
        }
    }

    private async Task ConfirmExportAsync()
    {
        if (_confirmExportAsync is null)
        {
            DialogResult = true;
            Close();
            return;
        }

        if (_isRenderingPreview)
        {
            if (_isConfirmExportRunning)
            {
                CancelActiveExport();
                _statusTextBlock.Text = "正在取消导出...";
            }

            return;
        }

        try
        {
            _isRenderingPreview = true;
            _isConfirmExportRunning = true;
            _activeExportCancellation = new CancellationTokenSource();
            var cancellationToken = _activeExportCancellation.Token;
            _renderPreviewButton.IsEnabled = false;
            _confirmExportButton.Content = "取消导出";
            _statusTextBlock.Text = "正在生成最终视频...";
            StartProgress();
            _previewProgressBar.Visibility = Visibility.Visible;
            var progress = new Progress<ExportProgress>(UpdateExportProgress);
            RefreshAudioOptions();
            await _confirmExportAsync(ZoomEvents, TrimStartSeconds, TrimEndSeconds, CutRanges, SpeedRanges, _options, progress, cancellationToken);
            DialogResult = true;
            Close();
        }
        catch (OperationCanceledException)
        {
            _statusTextBlock.Text = "已取消导出。";
        }
        catch (Exception ex)
        {
            var logPath = ErrorLogService.Write(
                "确认导出失败",
                ex,
                BuildExportLogContext());
            _statusTextBlock.Text = "导出失败，可继续调整后重试。";
            MessageBox.Show(this, $"{ex.Message}\n\n错误日志已保存:\n{logPath}", "导出失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isRenderingPreview = false;
            _isConfirmExportRunning = false;
            _activeExportCancellation?.Dispose();
            _activeExportCancellation = null;
            _renderPreviewButton.IsEnabled = true;
            _confirmExportButton.Content = "确认导出";
            _previewProgressBar.Visibility = Visibility.Collapsed;
        }
    }

    private void CancelActiveExport()
    {
        if (_activeExportCancellation is { IsCancellationRequested: false })
        {
            _activeExportCancellation.Cancel();
        }
    }

    private void StartProgress()
    {
        _previewProgressBar.IsIndeterminate = false;
        _previewProgressBar.Value = 0;
    }

    private void UpdateExportProgress(ExportProgress progress)
    {
        _previewProgressBar.IsIndeterminate = false;
        _previewProgressBar.Value = Math.Clamp(progress.Percent, 0, 100);
        if (!string.IsNullOrWhiteSpace(progress.Message))
        {
            _statusTextBlock.Text = $"{progress.Message}  {_previewProgressBar.Value:0}%";
        }
    }

    private string BuildExportLogContext()
    {
        return string.Join(Environment.NewLine, new[]
        {
            $"RawVideo: {_rawVideoPath}",
            $"Duration: {GetNaturalDurationSeconds():0.###}",
            $"Trim: {TrimStartSeconds:0.###} - {TrimEndSeconds:0.###}",
            $"EnableClickZoom: {_options.EnableClickZoom}",
            $"ZoomEvents: {ZoomEvents.Count}",
            $"CutRanges: {CutRanges.Count}",
            $"SpeedRanges: {SpeedRanges.Count}",
            $"AspectRatio: {_options.AspectRatio.DisplayName}",
            $"OverlayCursor: {_options.OverlayCursor}",
            $"ClickEffect: {_options.ClickEffectStyle}"
        });
    }

    private void Play()
    {
        if (_hasReachedPreviewEnd)
        {
            _mediaElement.Position = TimeSpan.Zero;
            SeekAudioPreviewElements(0);
            _hasReachedPreviewEnd = false;
        }

        _mediaElement.Play();
        _isPlaying = true;
        SyncAudioPreviewToVideo();
    }

    private void Pause()
    {
        _mediaElement.Pause();
        PauseAudioPreviewElements();
        _isPlaying = false;
    }

    private void TogglePreviewFullscreen()
    {
        if (!_isPreviewFullscreen)
        {
            _previousWindowState = WindowState;
            _previousWindowStyle = WindowStyle;
            _previousResizeMode = ResizeMode;
            _previousRootRowHeights = _rootGrid.RowDefinitions.Select(row => row.Height).ToArray();

            for (var i = 1; i < _rootGrid.RowDefinitions.Count; i++)
            {
                _rootGrid.RowDefinitions[i].Height = new GridLength(0);
            }

            _rootGrid.RowDefinitions[0].Height = new GridLength(1, GridUnitType.Star);
            _rootGrid.Margin = new Thickness(0);
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
            _previewFullscreenButton.Content = "返回编辑";
            _isPreviewFullscreen = true;
            return;
        }

        if (_previousRootRowHeights is not null)
        {
            for (var i = 0; i < _rootGrid.RowDefinitions.Count && i < _previousRootRowHeights.Length; i++)
            {
                _rootGrid.RowDefinitions[i].Height = _previousRootRowHeights[i];
            }
        }

        _rootGrid.Margin = new Thickness(12);
        WindowStyle = _previousWindowStyle;
        ResizeMode = _previousResizeMode;
        WindowState = _previousWindowState;
        _previewFullscreenButton.Content = "全屏预览";
        _isPreviewFullscreen = false;
    }

    private void ApplyPreviewFrameAspect()
    {
        if (_previewFrame is null)
        {
            return;
        }

        var availableWidth = Math.Max(0, _previewHost.ActualWidth);
        var availableHeight = Math.Max(0, _previewHost.ActualHeight - 12);
        if (availableWidth <= 0 || availableHeight <= 0)
        {
            return;
        }

        var naturalWidth = _mediaElement.NaturalVideoWidth > 0 ? _mediaElement.NaturalVideoWidth : 16;
        var naturalHeight = _mediaElement.NaturalVideoHeight > 0 ? _mediaElement.NaturalVideoHeight : 9;
        var ratio = _options.AspectRatio.IsOriginal ? naturalWidth / (double)naturalHeight : _options.AspectRatio.Ratio;
        if (ratio <= 0)
        {
            ratio = 16.0 / 9.0;
        }

        var width = Math.Min(availableWidth, availableHeight * ratio);
        var height = width / ratio;
        if (height > availableHeight)
        {
            height = availableHeight;
            width = height * ratio;
        }

        _previewFrame.Width = width;
        _previewFrame.Height = height;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.Back or Key.Delete && DeleteSelectedTimelineItem())
        {
            e.Handled = true;
            return;
        }

        if (key != Key.Space)
        {
            return;
        }

        if (_isPlaying)
        {
            Pause();
        }
        else
        {
            Play();
        }

        e.Handled = true;
    }

    private static void OnPreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.System || e.Key == Key.LeftAlt || e.Key == Key.RightAlt)
        {
            e.Handled = true;
        }
    }

    private void SeekToSliderPosition()
    {
        SeekToSeconds(_positionSlider.Value);
    }

    private void UpdatePlaybackPosition()
    {
        var duration = GetNaturalDurationSeconds();
        if (_hasReachedPreviewEnd)
        {
            if (!_isDraggingPosition)
            {
                _positionSlider.Maximum = Math.Max(1, duration);
                _positionSlider.Value = Math.Clamp(duration, 0, _positionSlider.Maximum);
            }

            UpdateTimeText(duration, duration);
            UpdateTimelinePlayhead();
            return;
        }

        var currentSeconds = NormalizeRealtimePreviewSourcePosition(_mediaElement.Position.TotalSeconds);
        if (_isPlaying && duration > 0 && currentSeconds >= duration - 0.05)
        {
            HandlePreviewMediaEnded();
            return;
        }

        if (Math.Abs(currentSeconds - _mediaElement.Position.TotalSeconds) > 0.001)
        {
            _mediaElement.Position = TimeSpan.FromSeconds(currentSeconds);
        }

        if (!_isDraggingPosition)
        {
            _positionSlider.Maximum = Math.Max(1, duration);
            UpdateTimelineTickFrequency();
            _positionSlider.Value = Math.Clamp(currentSeconds, 0, _positionSlider.Maximum);
        }

        UpdateTimeText(currentSeconds, duration);
        UpdateTimelinePlayhead();
        ApplyRealtimeZoomPreview();
    }

    private void HandlePreviewMediaEnded()
    {
        _mediaElement.Pause();
        PauseAudioPreviewElements();
        _mediaElement.SpeedRatio = 1.0;
        _isPlaying = false;
        _hasReachedPreviewEnd = true;
        var duration = GetNaturalDurationSeconds();
        _mediaElement.Position = TimeSpan.FromSeconds(duration);
        _positionSlider.Value = Math.Clamp(duration, 0, _positionSlider.Maximum);
        UpdateTimeText(duration, duration);
        UpdateTimelinePlayhead();
        ResetRealtimeZoomPreview();
    }

    private void AddZoomRangeAtCurrent()
    {
        if (!_options.EnableClickZoom)
        {
            MessageBox.Show(this, "当前未启用点击放大。可在主窗口设置中开启。", "未启用放大", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var duration = GetNaturalDurationSeconds();
        var currentSeconds = Math.Clamp(_positionSlider.Value, 0, duration);
        var item = CreateZoomEventAt(currentSeconds, Math.Min(1.0, Math.Max(0.08, duration - currentSeconds)));
        AttachZoomItemHandlers(item);
        _items.Add(item);
        UpdateDurationLimits();
        _selectedTimelineItem = new TimelineItemReference(TimelineItemKind.Zoom, item);
        UpdateTimelineOverlay();
        RefreshRealtimePreviewAfterEdit();
    }

    private ZoomEventEditorItem CreateZoomEventAt(double seconds, double durationSeconds)
    {
        var duration = GetNaturalDurationSeconds();
        var sampleIndex = 0;
        var x = _mediaElement.NaturalVideoWidth > 0 ? _mediaElement.NaturalVideoWidth / 2 : 0;
        var y = _mediaElement.NaturalVideoHeight > 0 ? _mediaElement.NaturalVideoHeight / 2 : 0;
        if (TryGetMousePositionAt(seconds, duration, ref sampleIndex, out var mouseX, out var mouseY))
        {
            x = (int)Math.Round(mouseX);
            y = (int)Math.Round(mouseY);
        }

        return new ZoomEventEditorItem(
            new RecordedClick(TimeSpan.FromSeconds(seconds), x, y),
            leadSeconds: 0,
            durationSeconds: Math.Clamp(durationSeconds, 0.08, 60.0));
    }

    private void AddCutRangeAtCurrent()
    {
        var start = Math.Clamp(_positionSlider.Value, TrimStartSeconds, TrimEndSeconds);
        var end = Math.Min(TrimEndSeconds, start + 1.0);
        if (end - start < 0.05)
        {
            return;
        }

        var item = new CutRangeEditorItem(start, end);
        _cutItems.Add(item);
        _selectedTimelineItem = new TimelineItemReference(TimelineItemKind.Cut, item);
        UpdateTimelineOverlay();
    }

    private void AddSpeedRangeAtCurrent(double speed)
    {
        var start = Math.Clamp(_positionSlider.Value, TrimStartSeconds, TrimEndSeconds);
        var end = Math.Min(TrimEndSeconds, start + 1.0);
        if (end - start < 0.05)
        {
            return;
        }

        var item = new SpeedRangeEditorItem(start, end, speed);
        _speedItems.Add(item);
        _selectedTimelineItem = new TimelineItemReference(TimelineItemKind.Speed, item);
        UpdateTimelineOverlay();
    }

    private void OnPositionSliderMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) != ModifierKeys.Control)
        {
            return;
        }

        var currentIndex = Array.FindIndex(TimelineTickSteps, step => Math.Abs(step - _timelineTickFrequency) < 0.001);
        if (currentIndex < 0)
        {
            currentIndex = Array.FindIndex(TimelineTickSteps, step => step >= _timelineTickFrequency);
            if (currentIndex < 0)
            {
                currentIndex = TimelineTickSteps.Length - 1;
            }
        }

        var nextIndex = e.Delta > 0
            ? Math.Max(0, currentIndex - 1)
            : Math.Min(TimelineTickSteps.Length - 1, currentIndex + 1);
        _timelineTickFrequency = TimelineTickSteps[nextIndex];
        UpdateTimelineTickFrequency();
        e.Handled = true;
    }

    private void OnPositionSliderMouseDown(object sender, MouseButtonEventArgs e)
    {
        _isDraggingPosition = true;
        SeekSliderTo(e.GetPosition(_positionSlider).X);
        _positionSlider.CaptureMouse();
        Focus();
        e.Handled = true;
    }

    private void OnPositionSliderMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingPosition || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        SeekSliderTo(e.GetPosition(_positionSlider).X);
        e.Handled = true;
    }

    private void OnPositionSliderMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingPosition)
        {
            return;
        }

        SeekSliderTo(e.GetPosition(_positionSlider).X);
        _isDraggingPosition = false;
        _positionSlider.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void OnTimelineSurfaceMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement surface)
        {
            return;
        }

        _isDraggingPosition = true;
        SeekTimelineSurfaceTo(e.GetPosition(surface).X, surface.ActualWidth);
        surface.CaptureMouse();
        Focus();
        e.Handled = true;
    }

    private void OnTimelineSurfaceMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingPosition ||
            e.LeftButton != MouseButtonState.Pressed ||
            sender is not FrameworkElement surface)
        {
            return;
        }

        SeekTimelineSurfaceTo(e.GetPosition(surface).X, surface.ActualWidth);
        e.Handled = true;
    }

    private void OnTimelineSurfaceMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingPosition ||
            sender is not FrameworkElement surface)
        {
            return;
        }

        SeekTimelineSurfaceTo(e.GetPosition(surface).X, surface.ActualWidth);
        _isDraggingPosition = false;
        surface.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void UpdateTimelineTickFrequency()
    {
        _timelinePixelsPerSecond = Math.Clamp(48.0 / Math.Max(0.05, _timelineTickFrequency), 12.0, 420.0);
        _positionSlider.TickFrequency = _timelineTickFrequency;
        _positionSlider.SmallChange = _timelineTickFrequency;
        _positionSlider.LargeChange = _timelineTickFrequency * 5;
        if (_timelineHintTextBlock is not null)
        {
            _timelineHintTextBlock.Text = $"刻度: {_timelineTickFrequency:0.##} 秒，Ctrl+上滚放大，下滚缩小";
        }

        UpdateTimelineLabels();
        UpdateTimelineOverlay();
    }

    private void UpdateTimelineLabels()
    {
        if (_timelineLabelCanvas is null || _positionSlider is null)
        {
            return;
        }

        _timelineLabelCanvas.Children.Clear();
        var duration = GetNaturalDurationSeconds();
        var width = GetTimelineContentWidth(duration);
        if (duration <= 0 || width <= 0)
        {
            return;
        }

        var labelStep = ChooseTimelineLabelStep(duration, _timelineTickFrequency);
        for (var second = 0.0; second <= duration + 0.001; second += labelStep)
        {
            var label = new TextBlock
            {
                Text = FormatTime(second),
                FontSize = 10,
                Foreground = Brushes.DimGray
            };
            _timelineLabelCanvas.Children.Add(label);
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var x = (second / duration * width) - _timelineScrollViewer.HorizontalOffset - (label.DesiredSize.Width / 2.0);
            Canvas.SetLeft(label, Math.Clamp(x, 0, Math.Max(0, _timelineLabelCanvas.ActualWidth - label.DesiredSize.Width)));
            Canvas.SetTop(label, 0);
        }
    }

    private void UpdateTimelineOverlay()
    {
        if (_timelineEditorCanvas is null || _positionSlider is null)
        {
            return;
        }

        _timelineEditorCanvas.Children.Clear();
        var duration = GetNaturalDurationSeconds();
        var width = GetTimelineContentWidth(duration);

        if (duration <= 0 || width <= 0)
        {
            return;
        }

        _timelineEditorCanvas.Width = width;
        DrawTimelineLaneBackgrounds(width);

        foreach (var item in _items)
        {
            var start = Math.Max(0, item.Timestamp.TotalSeconds - Math.Max(0, item.LeadSeconds));
            var end = Math.Min(duration, item.Timestamp.TotalSeconds + Math.Max(0.08, item.DurationSeconds));
            AddTimelineEditorBlock(start, end, duration, 0, Brushes.SeaGreen, $"缩放 {_options.ZoomFactor:0.#}x", new TimelineItemReference(TimelineItemKind.Zoom, item));
        }

        foreach (var item in _cutItems)
        {
            var cut = item.ToCutRange();
            AddTimelineEditorBlock(cut.StartSeconds, cut.EndSeconds, duration, 1, Brushes.IndianRed, "剪辑", new TimelineItemReference(TimelineItemKind.Cut, item));
        }

        foreach (var item in _speedItems)
        {
            var speed = item.ToSpeedRange();
            AddTimelineEditorBlock(speed.StartSeconds, speed.EndSeconds, duration, 2, Brushes.DarkOrange, $"{speed.Speed:0.##}x", new TimelineItemReference(TimelineItemKind.Speed, item));
        }

        foreach (var item in _audioItems)
        {
            var end = Math.Min(duration, item.StartSeconds + Math.Max(0.5, duration - item.StartSeconds));
            AddTimelineEditorBlock(item.StartSeconds, end, duration, 3, Brushes.SteelBlue, $"{item.DisplayName}  {item.Volume:0.##}x", new TimelineItemReference(TimelineItemKind.Audio, item));
        }

        _timelineEditorCanvas.Children.Add(_timelinePlayheadLine);
        UpdateTimelinePlayhead();
    }

    private void UpdateTimelinePlayhead()
    {
        if (_timelineEditorCanvas is null || _timelinePlayheadLine is null)
        {
            return;
        }

        var duration = GetNaturalDurationSeconds();
        var width = GetTimelineContentWidth(duration);
        if (duration <= 0 || width <= 1)
        {
            return;
        }

        var x = Math.Clamp(_positionSlider.Value / duration * width, 0, width);
        _timelinePlayheadLine.X1 = x;
        _timelinePlayheadLine.X2 = x;
        _timelinePlayheadLine.Y1 = 0;
        _timelinePlayheadLine.Y2 = Math.Max(1, _timelineEditorCanvas.ActualHeight);
        Canvas.SetZIndex(_timelinePlayheadLine, 1000);

        if (_isDraggingTimelinePlayhead || _isDraggingPosition)
        {
            var left = _timelineScrollViewer.HorizontalOffset;
            var right = left + _timelineScrollViewer.ViewportWidth;
            if (x < left)
            {
                _timelineScrollViewer.ScrollToHorizontalOffset(Math.Max(0, x - 24));
            }
            else if (x > right)
            {
                _timelineScrollViewer.ScrollToHorizontalOffset(Math.Max(0, x - _timelineScrollViewer.ViewportWidth + 24));
            }
        }
    }

    private void DrawTimelineLaneBackgrounds(double width)
    {
        var laneHeight = 42.0;
        var labels = new[] { "缩放", "剪辑", "速度", "音频" };
        _timelineEditorCanvas.Height = 10 + (labels.Length * laneHeight) + 10;
        for (var i = 0; i < labels.Length; i++)
        {
            var top = 10 + (i * laneHeight);
            var background = new Rectangle
            {
                Width = width,
                Height = 34,
                Fill = new SolidColorBrush(i % 2 == 0 ? Color.FromRgb(28, 30, 34) : Color.FromRgb(22, 24, 28)),
                IsHitTestVisible = false
            };
            _timelineEditorCanvas.Children.Add(background);
            Canvas.SetLeft(background, 0);
            Canvas.SetTop(background, top - 2);

            var laneLabel = new TextBlock
            {
                Text = labels[i],
                FontSize = 11,
                Foreground = Brushes.Gray,
                IsHitTestVisible = false
            };
            _timelineEditorCanvas.Children.Add(laneLabel);
            Canvas.SetLeft(laneLabel, 8);
            Canvas.SetTop(laneLabel, top + 9);
        }
    }

    private void AddTimelineEditorBlock(double start, double end, double duration, int lane, Brush brush, string text, TimelineItemReference reference)
    {
        if (_timelineEditorCanvas is null)
        {
            return;
        }

        var width = GetTimelineContentWidth(duration);

        var laneHeight = 42.0;
        var top = 10 + (lane * laneHeight);
        var x = Math.Clamp(start / duration * width, 0, width);
        var right = Math.Clamp(end / duration * width, 0, width);
        var rangeWidth = Math.Max(8, right - x);

        var selected = _selectedTimelineItem is not null &&
                       ReferenceEquals(_selectedTimelineItem.Item, reference.Item) &&
                       _selectedTimelineItem.Kind == reference.Kind;
        var rect = new Border
        {
            Width = rangeWidth,
            Height = 30,
            Background = brush,
            Opacity = 0.86,
            CornerRadius = new CornerRadius(4),
            BorderThickness = selected ? new Thickness(2) : new Thickness(0),
            BorderBrush = Brushes.White,
            Tag = reference,
            Cursor = Cursors.SizeAll,
            Child = new TextBlock
            {
                Text = $"{text}  {start:0.##}s - {end:0.##}s",
                Foreground = Brushes.White,
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(8, 0, 8, 0),
                IsHitTestVisible = false
            }
        };
        rect.MouseMove += OnTimelineBlockMouseMove;
        rect.MouseLeave += (_, _) => rect.Cursor = Cursors.SizeAll;
        _timelineEditorCanvas.Children.Add(rect);
        Canvas.SetLeft(rect, x);
        Canvas.SetTop(rect, top);
    }

    private static void OnTimelineBlockMouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not FrameworkElement element)
        {
            return;
        }

        var x = e.GetPosition(element).X;
        element.Cursor = x <= TimelineResizeHandleWidth || element.ActualWidth - x <= TimelineResizeHandleWidth
            ? Cursors.SizeWE
            : Cursors.SizeAll;
    }

    private void OnTimelineOverlayMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (FindTimelineElement(e.OriginalSource as DependencyObject) is not { Tag: TimelineItemReference reference } element)
        {
            return;
        }

        var canvas = sender as Canvas ?? _timelineEditorCanvas;
        var mouse = e.GetPosition(canvas);
        var left = Canvas.GetLeft(element);
        var width = element.ActualWidth;
        var mode = mouse.X - left <= TimelineResizeHandleWidth
            ? TimelineDragMode.ResizeStart
            : left + width - mouse.X <= TimelineResizeHandleWidth
                ? TimelineDragMode.ResizeEnd
                : TimelineDragMode.Move;
        var (start, end) = GetTimelineItemRange(reference);
        _timelineDrag = new TimelineDragState(reference, mode, mouse.X, start, end);
        _selectedTimelineItem = reference;
        UpdateAudioVolumeControls();
        UpdateTimelineOverlay();
        canvas.CaptureMouse();
        e.Handled = true;
    }

    private void OnTimelineEditorMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (FindTimelineElement(e.OriginalSource as DependencyObject) is not null)
        {
            return;
        }

        _isDraggingTimelinePlayhead = true;
        SeekTimelineCanvasTo(e.GetPosition(_timelineEditorCanvas).X);
        _timelineEditorCanvas.CaptureMouse();
        e.Handled = true;
    }

    private bool DeleteSelectedTimelineItem()
    {
        if (_selectedTimelineItem is null)
        {
            return false;
        }

        var deleted = false;
        switch (_selectedTimelineItem.Item)
        {
            case ZoomEventEditorItem item:
                deleted = _items.Remove(item);
                break;
            case CutRangeEditorItem item:
                deleted = _cutItems.Remove(item);
                break;
            case SpeedRangeEditorItem item:
                deleted = _speedItems.Remove(item);
                break;
            case AudioTrackEditorItem item:
                deleted = _audioItems.Remove(item);
                break;
        }

        if (!deleted)
        {
            return false;
        }

        _selectedTimelineItem = null;
        UpdateAudioVolumeControls();
        UpdateDurationLimits();
        UpdateTimelineOverlay();
        RefreshRealtimePreviewAfterEdit();
        return true;
    }

    private void OnTimelineOverlayMouseMove(object sender, MouseEventArgs e)
    {
        if (_timelineDrag is null)
        {
            return;
        }

        var duration = GetNaturalDurationSeconds();
        var canvas = sender as Canvas ?? _timelineEditorCanvas;
        var width = GetTimelineContentWidth(duration);
        var deltaSeconds = (e.GetPosition(canvas).X - _timelineDrag.StartMouseX) / width * duration;
        var start = _timelineDrag.StartSeconds;
        var end = _timelineDrag.EndSeconds;
        var length = Math.Max(0.05, end - start);

        switch (_timelineDrag.Mode)
        {
            case TimelineDragMode.Move:
                start = Math.Clamp(_timelineDrag.StartSeconds + deltaSeconds, 0, Math.Max(0, duration - length));
                end = start + length;
                break;
            case TimelineDragMode.ResizeStart:
                start = Math.Clamp(_timelineDrag.StartSeconds + deltaSeconds, 0, end - 0.05);
                break;
            case TimelineDragMode.ResizeEnd:
                end = Math.Clamp(_timelineDrag.EndSeconds + deltaSeconds, start + 0.05, duration);
                break;
        }

        ApplyTimelineItemRange(_timelineDrag.Reference, start, end);
        UpdateTimelineOverlay();
        RefreshRealtimePreviewAfterEdit();
        e.Handled = true;
    }

    private void OnTimelineEditorMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingTimelinePlayhead)
        {
            return;
        }

        SeekTimelineCanvasTo(e.GetPosition(_timelineEditorCanvas).X);
        e.Handled = true;
    }

    private void OnTimelineOverlayMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_timelineDrag is null)
        {
            return;
        }

        _timelineDrag = null;
        (sender as Canvas ?? _timelineEditorCanvas).ReleaseMouseCapture();
        e.Handled = true;
    }

    private void OnTimelineEditorMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingTimelinePlayhead)
        {
            return;
        }

        _isDraggingTimelinePlayhead = false;
        _timelineEditorCanvas.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void SeekTimelineCanvasTo(double x)
    {
        var duration = GetNaturalDurationSeconds();
        var width = GetTimelineContentWidth(duration);
        var seconds = Math.Clamp(x / width * duration, 0, duration);
        SeekToSeconds(seconds);
    }

    private void SeekSliderTo(double x)
    {
        var duration = GetNaturalDurationSeconds();
        var width = Math.Max(1, _positionSlider.ActualWidth);
        var seconds = Math.Clamp(x / width * duration, 0, duration);
        SeekToSeconds(seconds);
    }

    private void SeekTimelineSurfaceTo(double x, double surfaceWidth)
    {
        var duration = GetNaturalDurationSeconds();
        var width = Math.Max(1, surfaceWidth);
        var seconds = Math.Clamp(x / width * duration, 0, duration);
        SeekToSeconds(seconds);
    }

    private void SeekToSeconds(double seconds)
    {
        var duration = GetNaturalDurationSeconds();
        seconds = NormalizeRealtimePreviewSourcePosition(Math.Clamp(seconds, 0, duration));
        var wasPlaying = _isPlaying;
        _mediaElement.Pause();
        ReturnToRealtimePreview();
        _hasReachedPreviewEnd = false;
        _positionSlider.Value = seconds;
        _mediaElement.Position = TimeSpan.FromSeconds(seconds);
        SeekAudioPreviewElements(seconds);
        UpdateTimeText(seconds, duration);
        UpdateTimelinePlayhead();
        ApplyRealtimeZoomPreview();
        if (wasPlaying)
        {
            _mediaElement.Play();
            _isPlaying = true;
        }
        else
        {
            _isPlaying = false;
        }
    }

    private void UpdateSeekPreview(double seconds)
    {
        var duration = GetNaturalDurationSeconds();
        seconds = NormalizeRealtimePreviewSourcePosition(Math.Clamp(seconds, 0, duration));
        ReturnToRealtimePreview();
        _hasReachedPreviewEnd = false;
        _mediaElement.Position = TimeSpan.FromSeconds(seconds);
        SeekAudioPreviewElements(seconds);
        UpdateTimeText(seconds, duration);
        UpdateTimelinePlayhead();
        ApplyRealtimeZoomPreview();
    }

    private double NormalizeRealtimePreviewSourcePosition(double seconds)
    {
        if (_isShowingRenderedEffectPreview || _isRenderingPreview)
        {
            return Math.Clamp(seconds, 0, GetNaturalDurationSeconds());
        }

        var duration = GetNaturalDurationSeconds();
        var normalized = Math.Clamp(seconds, 0, duration);
        foreach (var cut in CutRanges)
        {
            if (normalized >= cut.StartSeconds && normalized < cut.EndSeconds)
            {
                normalized = Math.Min(duration, cut.EndSeconds);
            }
        }

        return normalized;
    }

    private double GetTimelineContentWidth(double duration)
    {
        var viewportWidth = Math.Max(1, _timelineScrollViewer?.ViewportWidth ?? _timelineEditorCanvas.ActualWidth);
        if (duration <= 0)
        {
            return viewportWidth;
        }

        return Math.Max(viewportWidth, duration * _timelinePixelsPerSecond);
    }

    private static FrameworkElement? FindTimelineElement(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is FrameworkElement { Tag: TimelineItemReference } element)
            {
                return element;
            }

            source = VisualTreeHelper.GetParent(source);
        }

        return null;
    }

    private static (double Start, double End) GetTimelineItemRange(TimelineItemReference reference)
    {
        return reference.Item switch
        {
            ZoomEventEditorItem item => (Math.Max(0, item.Timestamp.TotalSeconds - item.LeadSeconds), item.Timestamp.TotalSeconds + item.DurationSeconds),
            CutRangeEditorItem item => (item.ToCutRange().StartSeconds, item.ToCutRange().EndSeconds),
            SpeedRangeEditorItem item => (item.ToSpeedRange().StartSeconds, item.ToSpeedRange().EndSeconds),
            AudioTrackEditorItem item => (item.StartSeconds, item.StartSeconds + 3.0),
            _ => (0, 0)
        };
    }

    private static void ApplyTimelineItemRange(TimelineItemReference reference, double start, double end)
    {
        switch (reference.Item)
        {
            case ZoomEventEditorItem item:
                item.Timestamp = TimeSpan.FromSeconds(Math.Max(0, start));
                item.LeadSeconds = 0;
                item.DurationSeconds = Math.Max(0.08, end - start);
                break;
            case CutRangeEditorItem item:
                item.StartSeconds = start;
                item.EndSeconds = end;
                break;
            case SpeedRangeEditorItem item:
                item.StartSeconds = start;
                item.EndSeconds = end;
                break;
            case AudioTrackEditorItem item:
                item.StartSeconds = start;
                break;
        }
    }

    private void AddAudioTrackFromDialog()
    {
        var dialog = new OpenFileDialog
        {
            Filter = "音频文件|*.wav;*.mp3;*.m4a;*.aac;*.flac;*.ogg;*.wma|所有文件|*.*",
            Multiselect = true
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        foreach (var fileName in dialog.FileNames)
        {
            AddAudioTrack(fileName, _positionSlider.Value);
        }
    }

    private void OnAudioDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnAudioDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            return;
        }

        var seconds = TimelinePointToSeconds(e.GetPosition(_timelineEditorCanvas).X);
        foreach (var file in (string[])e.Data.GetData(DataFormats.FileDrop)!)
        {
            if (IsSupportedAudioFile(file))
            {
                AddAudioTrack(file, seconds);
            }
        }
    }

    private void AddAudioTrack(string path, double startSeconds)
    {
        var item = new AudioTrackEditorItem(path, System.IO.Path.GetFileName(path), startSeconds, 1.0);
        item.PropertyChanged += (_, _) =>
        {
            RefreshAudioOptions();
            SyncAudioPreviewToVideo();
            UpdateTimelineOverlay();
        };
        _audioItems.Add(item);
        _selectedTimelineItem = new TimelineItemReference(TimelineItemKind.Audio, item);
        UpdateAudioVolumeControls();
        RefreshAudioOptions();
        UpdateTimelineOverlay();
    }

    private void ApplySelectedAudioVolumeFromSlider()
    {
        if (_selectedTimelineItem?.Item is not AudioTrackEditorItem item)
        {
            return;
        }

        var volume = Math.Round(_audioVolumeSlider.Value, 2);
        if (Math.Abs(item.Volume - volume) < 0.001)
        {
            return;
        }

        item.Volume = volume;
        _audioVolumeTextBlock.Text = $"{volume:0.00}x";
        RefreshAudioOptions();
        UpdateTimelineOverlay();
        SyncAudioPreviewToVideo();
    }

    private void UpdateAudioVolumeControls()
    {
        if (_selectedTimelineItem?.Item is AudioTrackEditorItem item)
        {
            _audioVolumeSlider.IsEnabled = true;
            _audioVolumeSlider.Value = item.Volume;
            _audioVolumeTextBlock.Text = $"{item.Volume:0.00}x";
            return;
        }

        _audioVolumeSlider.IsEnabled = false;
        _audioVolumeSlider.Value = 0;
        _audioVolumeTextBlock.Text = "未选中音频";
    }

    private void RefreshAudioOptions()
    {
        _options = _options with { AudioTracks = AudioTracks };
    }

    private double TimelinePointToSeconds(double x)
    {
        var duration = GetNaturalDurationSeconds();
        var width = GetTimelineContentWidth(duration);
        return width <= 0 ? 0 : Math.Clamp(x / width * duration, 0, duration);
    }

    private static bool IsSupportedAudioFile(string path)
    {
        var extension = System.IO.Path.GetExtension(path).ToLowerInvariant();
        return extension is ".wav" or ".mp3" or ".m4a" or ".aac" or ".flac" or ".ogg" or ".wma";
    }

    private static double ChooseTimelineLabelStep(double duration, double tickFrequency)
    {
        var minimumStepByWidth = duration <= 60 ? 2.0 : duration <= 180 ? 5.0 : 10.0;
        return Math.Max(minimumStepByWidth, tickFrequency);
    }

    private double GetNaturalDurationSeconds()
    {
        return _mediaElement.NaturalDuration.HasTimeSpan
            ? Math.Max(0, _mediaElement.NaturalDuration.TimeSpan.TotalSeconds)
            : Math.Max(1, _positionSlider.Maximum);
    }

    private void UpdateTimeText(double currentSeconds, double durationSeconds)
    {
        _timeTextBlock.Text = $"{FormatTime(currentSeconds)} / {FormatTime(durationSeconds)}";
    }

    private static string FormatTime(double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return time.TotalHours >= 1
            ? $"{(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}"
            : $"{time.Minutes:00}:{time.Seconds:00}";
    }

    private static DataGridTemplateColumn CreateSliderColumn(string header, string bindingPath, double minimum, double? maximum)
    {
        var stackFactory = new FrameworkElementFactory(typeof(StackPanel));
        stackFactory.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);

        var sliderFactory = new FrameworkElementFactory(typeof(Slider));
        sliderFactory.SetValue(Slider.MinimumProperty, minimum);
        if (maximum is { } fixedMaximum)
        {
            sliderFactory.SetValue(Slider.MaximumProperty, fixedMaximum);
        }
        else
        {
            sliderFactory.SetBinding(Slider.MaximumProperty, new Binding(nameof(ZoomEventEditorItem.MaxDurationSeconds)));
        }
        sliderFactory.SetValue(Slider.WidthProperty, 180.0);
        sliderFactory.SetValue(Slider.TickFrequencyProperty, 0.1);
        sliderFactory.SetValue(Slider.IsSnapToTickEnabledProperty, false);
        sliderFactory.SetBinding(Slider.ValueProperty, new Binding(bindingPath)
        {
            Mode = BindingMode.TwoWay,
            UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged
        });
        stackFactory.AppendChild(sliderFactory);

        var textFactory = new FrameworkElementFactory(typeof(TextBlock));
        textFactory.SetValue(TextBlock.WidthProperty, 56.0);
        textFactory.SetValue(TextBlock.MarginProperty, new Thickness(8, 0, 0, 0));
        textFactory.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
        textFactory.SetBinding(TextBlock.TextProperty, new Binding(bindingPath) { StringFormat = "0.00" });
        stackFactory.AppendChild(textFactory);

        return new DataGridTemplateColumn
        {
            Header = header,
            CellTemplate = new DataTemplate { VisualTree = stackFactory },
            Width = 270
        };
    }

    private static Button CreateButton(string text, RoutedEventHandler handler)
    {
        var button = new Button
        {
            Content = text,
            MinWidth = text.Length > 5 ? 108 : 76,
            Height = 24,
            Padding = new Thickness(8, 1, 8, 1),
            Margin = new Thickness(0, 0, 8, 0)
        };
        button.Click += handler;
        return button;
    }

    private void LoadAspectRatios()
    {
        _aspectRatios.Clear();
        _aspectRatios.Add(VideoAspectRatio.Original);
        _aspectRatios.Add(new VideoAspectRatio("16:9", "16:9 横屏", 16, 9));
        _aspectRatios.Add(new VideoAspectRatio("9:16", "9:16 竖屏", 9, 16));
        _aspectRatios.Add(new VideoAspectRatio("1:1", "1:1 方形", 1, 1));
        _aspectRatios.Add(new VideoAspectRatio("4:3", "4:3 标准", 4, 3));
    }

    private enum TimelineItemKind
    {
        Zoom,
        Cut,
        Speed,
        Audio
    }

    private enum TimelineDragMode
    {
        Move,
        ResizeStart,
        ResizeEnd
    }

    private sealed record TimelineItemReference(TimelineItemKind Kind, object Item);

    private sealed record TimelineDragState(
        TimelineItemReference Reference,
        TimelineDragMode Mode,
        double StartMouseX,
        double StartSeconds,
        double EndSeconds);
}
