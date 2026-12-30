using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using DesktopZoomRecorder.Interop;
using DesktopZoomRecorder.Models;
using DesktopZoomRecorder.Services;
using Microsoft.Win32;

namespace DesktopZoomRecorder;

public partial class MainWindow : Window
{
    private const int PauseHotkeyId = 1;
    private const int StopHotkeyId = 2;

    private readonly WindowsGraphicsCaptureRecorder _recorder = new();
    private readonly WasapiLoopbackRecorder _systemAudioRecorder = new();
    private readonly GlobalMouseHook _mouseHook = new();
    private readonly VideoExportService _exportService = new();
    private readonly CursorIconLibrary _cursorIconLibrary = new();
    private readonly Stopwatch _recordingClock = new();
    private readonly Stopwatch _activeSegmentClock = new();
    private readonly List<string> _recordingSegments = new();
    private readonly Dictionary<string, string> _systemAudioSegments = new();
    private readonly List<AudioTrack> _recordedSystemAudioTracks = new();
    private readonly List<RecordedClick> _clicks = new();
    private readonly List<RecordedMouseSample> _mouseSamples = new();
    private readonly ObservableCollection<CursorIconDescriptor> _cursorIcons = new();
    private readonly DispatcherTimer _cursorSampleTimer = new() { Interval = TimeSpan.FromMilliseconds(40) };

    private ScreenRegion? _selectedRegion;
    private IntPtr _selectedWindowHandle;
    private string? _workingDirectory;
    private string? _lastOutputPath;
    private bool _isRecording;
    private bool _isPaused;
    private bool _isBusy;
    private bool _isDraggingSettingsPopup;
    private bool _isSettingsPopupMaximized;
    private HwndSource? _hwndSource;
    private RecordingControlWindow? _recordingControlWindow;
    private RecordingHotkeyHintWindow? _recordingHotkeyHintWindow;
    private RecordingBorderHintWindow? _recordingBorderHintWindow;
    private Point _settingsDragStart;
    private double _settingsDragStartHorizontalOffset;
    private double _settingsDragStartVerticalOffset;
    private double _settingsRestoreHorizontalOffset;
    private double _settingsRestoreVerticalOffset;
    private double _settingsRestoreWidth = 860;
    private double _settingsRestoreMaxHeight = 640;
    private bool _wasToolbarHiddenForRecording;
    private int _pendingRecordedClickCount;
    private TimeSpan _recordedDuration;
    private double _clickMergeWindowSeconds = 3.0;
    private double _clickMergeRangePercent = 20.0;
    private double _mouseFollowZoomFactor = 1.0;
    private double _mouseFollowSmoothSeconds = 1.6;
    private double _cursorScale = 1.0;
    private bool _replaceCursorForRecording;
    private bool _captureSystemAudio = true;
    private bool _captureMicrophone = true;
    private WasapiLoopbackRecorder.PlaybackDevice? _playbackDevice;
    private AudioCaptureDevice? _systemAudioDevice;
    private AudioCaptureDevice? _microphoneDevice;

    public MainWindow()
    {
        InitializeComponent();
        OverlayCursorCheckBox.IsChecked = true;
        _mouseHook.LeftButtonDown += MouseHookOnLeftButtonDown;
        _cursorSampleTimer.Tick += CursorSampleTimerOnTick;
        CursorIconComboBox.ItemsSource = _cursorIcons;
        LoadCursorIcons();
        LoadClickEffects();
        OutputPathTextBox.Text = BuildDefaultOutputPath();
        AppendStatus("选择录制区域后即可开始。");
        UpdateFeatureVisibility();
        UpdateUiState();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(handle);
        _hwndSource?.AddHook(WndProc);
        RegisterRecordingHotkeys(handle);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _mouseHook.Stop();
        _cursorSampleTimer.Stop();
        _ = _systemAudioRecorder.StopAsync();

        _mouseHook.Dispose();
        _recorder.Dispose();
        _systemAudioRecorder.Dispose();
        UnregisterRecordingHotkeys(new WindowInteropHelper(this).Handle);
        _hwndSource?.RemoveHook(WndProc);
        base.OnClosing(e);
    }

    private async void SelectRegionButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _isBusy = true;
            UpdateUiState();
            var modeWindow = new RegionSelectionModeWindow
            {
                Owner = this
            };
            if (modeWindow.ShowDialog() != true || modeWindow.SelectedMode is not { } selectionMode)
            {
                return;
            }

            var targetWindowHandle = NativeMethods.GetForegroundWindow();
            var currentWindowHandle = new WindowInteropHelper(this).Handle;
            if (targetWindowHandle == currentWindowHandle)
            {
                targetWindowHandle = IntPtr.Zero;
            }

            Hide();
            await Task.Delay(200);
            if (targetWindowHandle == IntPtr.Zero)
            {
                targetWindowHandle = NativeMethods.GetForegroundWindow();
            }

            var selector = new RegionSelectionWindow(targetWindowHandle, selectionMode, modeWindow.SelectedFixedRegionPreset);
            var result = selector.ShowDialog();

            Show();
            Activate();

            if (result == true && selector.SelectedRegion is { } region)
            {
                _selectedRegion = region;
                _selectedWindowHandle = selector.SelectedWindowHandle;
                RegionTextBlock.Text = $"{region.Width} x {region.Height} @ ({region.Left}, {region.Top})";
                AppendStatus($"已选择区域: {RegionTextBlock.Text}");
                AppendStatus("录制区域已自动校正为视频编码可用的偶数宽高。");
                if (string.IsNullOrWhiteSpace(OutputPathTextBox.Text))
                {
                    OutputPathTextBox.Text = BuildDefaultOutputPath();
                }
            }
        }
        finally
        {
            _isBusy = false;
            UpdateUiState();
        }
    }

    private void BrowseOutputButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Filter = "MP4 视频|*.mp4",
            FileName = Path.GetFileName(OutputPathTextBox.Text),
            InitialDirectory = GetSafeInitialDirectory(OutputPathTextBox.Text)
        };

        if (dialog.ShowDialog(this) == true)
        {
            OutputPathTextBox.Text = dialog.FileName;
        }
    }

    private void OpenOutputFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var path = !string.IsNullOrWhiteSpace(_lastOutputPath)
            ? _lastOutputPath
            : OutputPathTextBox.Text.Trim();
        var directory = Path.GetDirectoryName(path);
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            MessageBox.Show(this, "视频目录不存在。", "无法打开目录", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
                return;
            }

            Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "打开目录失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (!SettingsPopup.IsOpen)
        {
            var popupWidth = SettingsPopupPanel?.Width ?? 860;
            const double popupHeight = 560;
            SettingsPopup.HorizontalOffset = SystemParameters.WorkArea.Left + Math.Max(0, (SystemParameters.WorkArea.Width - popupWidth) / 2.0);
            SettingsPopup.VerticalOffset = SystemParameters.WorkArea.Top + Math.Max(0, (SystemParameters.WorkArea.Height - popupHeight) / 2.0);
        }

        SettingsPopup.IsOpen = !SettingsPopup.IsOpen;
    }

    private void CloseSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        SettingsPopup.IsOpen = false;
    }

    private void MinimizeSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        SettingsPopup.IsOpen = false;
    }

    private void MaximizeSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_isSettingsPopupMaximized)
        {
            _settingsRestoreHorizontalOffset = SettingsPopup.HorizontalOffset;
            _settingsRestoreVerticalOffset = SettingsPopup.VerticalOffset;
            _settingsRestoreWidth = SettingsPopupPanel.Width;
            _settingsRestoreMaxHeight = SettingsPopupPanel.MaxHeight;

            SettingsPopup.HorizontalOffset = SystemParameters.WorkArea.Left + 8;
            SettingsPopup.VerticalOffset = SystemParameters.WorkArea.Top + 8;
            SettingsPopupPanel.Width = Math.Max(520, SystemParameters.WorkArea.Width - 16);
            SettingsPopupPanel.MaxHeight = Math.Max(420, SystemParameters.WorkArea.Height - 16);
            MaximizeSettingsButtonIcon.Data = Geometry.Parse("M5,8 L12,8 L12,15 L5,15 Z M8,5 L15,5 L15,12");
            MaximizeSettingsButton.ToolTip = "还原设置窗口";
            _isSettingsPopupMaximized = true;
            return;
        }

        SettingsPopup.HorizontalOffset = _settingsRestoreHorizontalOffset;
        SettingsPopup.VerticalOffset = _settingsRestoreVerticalOffset;
        SettingsPopupPanel.Width = _settingsRestoreWidth;
        SettingsPopupPanel.MaxHeight = _settingsRestoreMaxHeight;
        MaximizeSettingsButtonIcon.Data = Geometry.Parse("M4,4 L14,4 L14,14 L4,14 Z");
        MaximizeSettingsButton.ToolTip = "最大化设置窗口";
        _isSettingsPopupMaximized = false;
    }

    private void SettingsDragHandle_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_isSettingsPopupMaximized)
        {
            return;
        }

        _isDraggingSettingsPopup = true;
        _settingsDragStart = e.GetPosition(this);
        _settingsDragStartHorizontalOffset = SettingsPopup.HorizontalOffset;
        _settingsDragStartVerticalOffset = SettingsPopup.VerticalOffset;
        ((UIElement)sender).CaptureMouse();
        e.Handled = true;
    }

    private void SettingsDragHandle_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingSettingsPopup)
        {
            return;
        }

        var current = e.GetPosition(this);
        SettingsPopup.HorizontalOffset = _settingsDragStartHorizontalOffset + current.X - _settingsDragStart.X;
        SettingsPopup.VerticalOffset = _settingsDragStartVerticalOffset + current.Y - _settingsDragStart.Y;
        e.Handled = true;
    }

    private void SettingsDragHandle_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingSettingsPopup)
        {
            return;
        }

        _isDraggingSettingsPopup = false;
        ((UIElement)sender).ReleaseMouseCapture();
        e.Handled = true;
    }

    private void UploadCursorButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = "鼠标和图片文件|*.cur;*.ico;*.png;*.jpg;*.jpeg;*.bmp|鼠标指针|*.cur|ICO 图标|*.ico|PNG 图片|*.png|JPG 图片|*.jpg;*.jpeg|所有文件|*.*",
            Multiselect = false,
            Title = "选择鼠标图标图片"
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            var descriptor = _cursorIconLibrary.CreateCustomIcon(dialog.FileName);
            _cursorIcons.Add(descriptor);
            CursorIconComboBox.SelectedItem = descriptor;
            AppendStatus($"已导入自定义鼠标图标: {descriptor.DisplayName}");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "导入图标失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void DeleteCursorButton_Click(object sender, RoutedEventArgs e)
    {
        if (ReadCursorIcon() is not { } cursorIcon)
        {
            return;
        }

        if (!cursorIcon.IsCustom)
        {
            MessageBox.Show(this, "内置鼠标图标不能删除。", "无法删除", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var result = MessageBox.Show(this, $"确定删除“{cursorIcon.DisplayName}”吗？", "删除鼠标图标", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            _cursorIconLibrary.DeleteCustomIcon(cursorIcon);
            _cursorIcons.Remove(cursorIcon);
            CursorIconComboBox.SelectedIndex = _cursorIcons.Count > 0 ? 0 : -1;
            AppendStatus($"已删除自定义鼠标图标: {cursorIcon.DisplayName}");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "删除图标失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }


    private void CursorIconComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateCursorPreview();
        UpdateUiState();
    }

    private void OverlayCursorCheckBox_CheckedChanged(object sender, RoutedEventArgs e)
    {
        UpdateFeatureVisibility();
        UpdateCursorPreview();
        UpdateUiState();
    }

    private void CursorScaleSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        _cursorScale = Math.Round(e.NewValue, 1);
        if (CursorScaleValueTextBlock is not null)
        {
            CursorScaleValueTextBlock.Text = $"{_cursorScale:0.0}x";
        }
    }

    private void CursorScalePresetButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string valueText } ||
            !double.TryParse(valueText, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
        {
            return;
        }

        CursorScaleSlider.Value = Math.Clamp(value, CursorScaleSlider.Minimum, CursorScaleSlider.Maximum);
    }

    private void ResetSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        ResetSettingsToDefaults();
        AppendStatus("已重置所有设置为默认值。");
    }

    private void EnableClickZoomCheckBox_CheckedChanged(object sender, RoutedEventArgs e)
    {
        UpdateFeatureVisibility();
        UpdateUiState();
    }

    private void EnableMouseFollowCheckBox_CheckedChanged(object sender, RoutedEventArgs e)
    {
        UpdateFeatureVisibility();
        UpdateUiState();
    }

    private void ClickEffectComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateUiState();
    }

    private void PreviewClickEffectButton_Click(object sender, RoutedEventArgs e)
    {
        if (ReadClickEffectStyle() is not { } style)
        {
            return;
        }

        var preview = new ClickEffectPreviewWindow(style, ReadCursorIcon()?.ImagePath)
        {
            Owner = this
        };
        preview.ShowDialog();
    }

    private void PreviewClickMergeRangeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedRegion is null)
        {
            MessageBox.Show(this, "请先选择录制区域。", "缺少区域", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!TryReadClickMergeOptions(out _, out var rangePercent))
        {
            return;
        }

        var preview = new ClickMergeRangePreviewWindow(_selectedRegion.Value, rangePercent)
        {
            Owner = this
        };
        preview.ShowDialog();
    }

    private async void StartButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedRegion is null)
        {
            MessageBox.Show(this, "请先选择录制区域。", "缺少区域", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!TryReadOptions(out var options))
        {
            return;
        }

        if (!await EnsureAudioDevicesSelectedAsync(options.CaptureSystemAudio, options.CaptureMicrophone))
        {
            return;
        }

        var outputPath = OutputPathTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            MessageBox.Show(this, "请先选择输出文件。", "缺少输出", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
            _workingDirectory = Path.Combine(Path.GetTempPath(), "DesktopZoomRecorder", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_workingDirectory);

            _clicks.Clear();
            _mouseSamples.Clear();
            _recordingSegments.Clear();
            _systemAudioSegments.Clear();
            _recordedSystemAudioTracks.Clear();
            _pendingRecordedClickCount = 0;
            _recordedDuration = TimeSpan.Zero;
            ClickCountTextBlock.Text = "点击记录数: 0";

            _isBusy = true;
            UpdateUiState();
            AppendStatus("正在准备录制画面...");
            var recordingBounds = HideToolbarForRecording();
            await WaitForDesktopToSettleAsync();
            AppendStatus("正在启动 Windows Graphics Capture 录制...");
            _replaceCursorForRecording = options.OverlayCursor;
            await StartRecordingSegmentAsync(options.Fps, () => Dispatcher.Invoke(() => BeginActiveRecordingSegment(restartTotalClock: true)));
            if (!ShowRecordingControlWindow(recordingBounds))
            {
                ShowRecordingHotkeyHint(recordingBounds);
            }
            ShowRecordingBorderHint(recordingBounds);

            RecordingStateTextBlock.Text = "录制中";
            AppendStatus(options.OverlayCursor
                ? $"录制已开始，导出时替换鼠标图标: {options.CursorIcon.DisplayName}。"
                : "录制已开始，保留系统鼠标指针。");
        }
        catch (Exception ex)
        {
            RestoreToolbarAfterRecording();
            AppendStatus($"启动失败: {ex.Message}");
            CleanupWorkingDirectory();
            MessageBox.Show(this, ex.Message, "启动录制失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isBusy = false;
            UpdateUiState();
        }
    }

    private async void StopButton_Click(object sender, RoutedEventArgs e)
    {
        await StopRecordingAsync();
    }

    private async Task StopRecordingAsync()
    {
        if (!_isRecording)
        {
            return;
        }

        if (_selectedRegion is null || !TryReadOptions(out var options))
        {
            return;
        }

        var outputPath = OutputPathTextBox.Text.Trim();
        var keepWorkingDirectory = false;
        if (_recordingSegments.Count == 0)
        {
            MessageBox.Show(this, "未找到临时录制文件。", "导出失败", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        try
        {
            _isBusy = true;
            UpdateUiState();
            _mouseHook.Stop();
            _cursorSampleTimer.Stop();
            CaptureCursorSample();
            _recordingClock.Stop();
            _activeSegmentClock.Stop();
            AppendStatus("正在停止录制...");
            if (!_isPaused)
            {
                _recordedDuration += _activeSegmentClock.Elapsed;
                await _recorder.StopAsync();
                await StopSystemAudioSegmentAsync();
            }
            _isRecording = false;
            _isPaused = false;
            RecordingStateTextBlock.Text = "导出中";
            RestoreToolbarAfterRecording();

            var mergeDistancePixels = CalculateClickMergeDistancePixels(_selectedRegion.Value, _clickMergeRangePercent);
            var clicks = CoalesceClicks(_clicks.OrderBy(click => click.Timestamp).ToList(), _clickMergeWindowSeconds, mergeDistancePixels);
            var mouseSamples = _mouseSamples.OrderBy(sample => sample.Timestamp).ToList();
            ClickCountTextBlock.Text = $"点击记录数: {_pendingRecordedClickCount}";
            AppendStatus($"录制期间记录点击: {_pendingRecordedClickCount} 次。");
            var progress = new Progress<string>(AppendStatus);
            var rawRecordingPath = await PrepareRawRecordingAsync(progress);
            var rawVideoDuration = await GetVideoDurationAsync(rawRecordingPath);
            if (rawVideoDuration is { TotalSeconds: > 0 } &&
                _recordedDuration.TotalSeconds > 0 &&
                Math.Abs(rawVideoDuration.Value.TotalSeconds - _recordedDuration.TotalSeconds) > 0.08)
            {
                var timeScale = rawVideoDuration.Value.TotalSeconds / _recordedDuration.TotalSeconds;
                clicks = ScaleRecordedClicks(clicks, timeScale);
                mouseSamples = ScaleMouseSamples(mouseSamples, timeScale);
                AppendStatus($"已按实际视频时长校准鼠标轨迹: {_recordedDuration.TotalSeconds:0.###}s -> {rawVideoDuration.Value.TotalSeconds:0.###}s。");
                _recordedDuration = rawVideoDuration.Value;
            }

            var previewOptions = options with { AudioTracks = _recordedSystemAudioTracks.ToList() };
            var preview = new ExportPreviewWindow(rawRecordingPath, clicks, mouseSamples, previewOptions, async (zoomEvents, trimStart, trimEnd, cutRanges, speedRanges, exportOptions, exportProgress, cancellationToken) =>
            {
                if (_selectedRegion is null || _workingDirectory is null)
                {
                    throw new InvalidOperationException("预览上下文已失效。");
                }

                var editPlan = await PrepareEditedSourceAsync(rawRecordingPath, trimStart, trimEnd, cutRanges, speedRanges, progress, exportProgress, 0, 25, cancellationToken);
                var adjustedZoomEvents = ApplyTimelineEditsToZoomEvents(zoomEvents, editPlan.Segments);
                var adjustedMouseSamples = ApplyTimelineEditsToMouseSamples(mouseSamples, editPlan.Segments);
                var previewPath = Path.Combine(_workingDirectory, $"effect-preview-{DateTime.Now:HHmmssfff}.mp4");
                await _exportService.ExportAsync(
                    editPlan.VideoPath,
                    previewPath,
                    _selectedRegion.Value,
                    adjustedZoomEvents,
                    adjustedMouseSamples,
                    TimeSpan.FromSeconds(editPlan.DurationSeconds),
                    exportOptions,
                    progress,
                    progressStart: 25,
                    progressEnd: 100,
                    exportProgress: exportProgress,
                    cancellationToken: cancellationToken);
                return previewPath;
            },
            async (zoomEvents, trimStart, trimEnd, cutRanges, speedRanges, exportOptions, exportProgress, cancellationToken) =>
            {
                if (_selectedRegion is null)
                {
                    throw new InvalidOperationException("预览上下文已失效。");
                }

                var editPlan = await PrepareEditedSourceAsync(rawRecordingPath, trimStart, trimEnd, cutRanges, speedRanges, progress, exportProgress, 0, 25, cancellationToken);
                var finalZoomEvents = ApplyTimelineEditsToZoomEvents(zoomEvents, editPlan.Segments);
                var exportMouseSamples = ApplyTimelineEditsToMouseSamples(mouseSamples, editPlan.Segments);
                AppendStatus("正在生成最终视频...");
                await _exportService.ExportAsync(
                    editPlan.VideoPath,
                    outputPath,
                    _selectedRegion.Value,
                    finalZoomEvents,
                    exportMouseSamples,
                    TimeSpan.FromSeconds(editPlan.DurationSeconds),
                    exportOptions,
                    progress,
                    progressStart: 25,
                    progressEnd: 100,
                    exportProgress: exportProgress,
                    cancellationToken: cancellationToken);
            })
            {
                Owner = this
            };
            RecordingStateTextBlock.Text = "预览中";
            AppendStatus("打开预览窗口，可调整每次点击前后的放大时间。");
            if (preview.ShowDialog() != true)
            {
                RecordingStateTextBlock.Text = "已取消导出";
                AppendStatus("已取消导出。");
                return;
            }

            RecordingStateTextBlock.Text = "已完成";
            _lastOutputPath = outputPath;
            AppendStatus($"导出完成: {outputPath}");
            OutputPathTextBox.Text = BuildDefaultOutputPath();
        }
        catch (Exception ex)
        {
            keepWorkingDirectory = true;
            var logPath = ErrorLogService.Write("导出失败", ex, $"OutputPath: {outputPath}");
            RecordingStateTextBlock.Text = "失败";
            AppendStatus($"导出失败: {ex.Message}，日志: {logPath}");
            if (!string.IsNullOrWhiteSpace(_workingDirectory))
            {
                AppendStatus($"临时录制文件已保留: {_workingDirectory}");
            }
            MessageBox.Show(this, $"{ex.Message}\n\n错误日志已保存:\n{logPath}", "导出失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isRecording = false;
            _isPaused = false;
            _recordingClock.Reset();
            _activeSegmentClock.Reset();
            _mouseHook.Stop();
            _cursorSampleTimer.Stop();
            if (!keepWorkingDirectory)
            {
                CleanupWorkingDirectory();
            }
            _isBusy = false;
            UpdateUiState();
        }
    }

    private async void PauseButton_Click(object sender, RoutedEventArgs e)
    {
        await TogglePauseRecordingAsync();
    }

    private async void SystemAudioButton_Click(object sender, RoutedEventArgs e)
    {
        await ToggleSystemAudioCaptureAsync();
    }

    private async void MicrophoneButton_Click(object sender, RoutedEventArgs e)
    {
        await ToggleMicrophoneCaptureAsync();
    }

    private async Task ToggleSystemAudioCaptureAsync()
    {
        _captureSystemAudio = !_captureSystemAudio;
        AppendStatus(_captureSystemAudio ? "已启用本机音频录制。" : "已禁用本机音频录制。");
        await ApplyAudioCaptureChangeAsync();
    }

    private async Task ToggleMicrophoneCaptureAsync()
    {
        _captureMicrophone = !_captureMicrophone;
        AppendStatus(_captureMicrophone ? "已启用麦克风录制。" : "已禁用麦克风录制。");
        await ApplyAudioCaptureChangeAsync();
    }

    private async Task ApplyAudioCaptureChangeAsync()
    {
        UpdateAudioButtons();
        if (_recordingControlWindow is not null)
        {
            _recordingControlWindow.SetAudioCapture(_captureSystemAudio, _captureMicrophone);
        }

        if (!_isRecording || _isPaused || _isBusy)
        {
            return;
        }

        if (!TryReadOptions(out var options))
        {
            return;
        }

        if (!await EnsureAudioDevicesSelectedAsync(options.CaptureSystemAudio, options.CaptureMicrophone))
        {
            return;
        }

        try
        {
            _isBusy = true;
            UpdateUiState();
            CaptureCursorSample();
            _mouseHook.Stop();
            _cursorSampleTimer.Stop();
            _activeSegmentClock.Stop();
            _recordedDuration += _activeSegmentClock.Elapsed;
            await _recorder.StopAsync();
            await StopSystemAudioSegmentAsync();
            await StartRecordingSegmentAsync(options.Fps, () => Dispatcher.Invoke(() => BeginActiveRecordingSegment(restartTotalClock: false)));
            AppendStatus("音频录制设置已应用到新的录制片段。");
        }
        catch (Exception ex)
        {
            AppendStatus($"切换音频录制失败: {ex.Message}");
            MessageBox.Show(this, ex.Message, "切换音频录制失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isBusy = false;
            UpdateUiState();
        }
    }

    private async Task TogglePauseRecordingAsync()
    {
        if (!_isRecording || _selectedRegion is null || !TryReadOptions(out var options))
        {
            return;
        }

        try
        {
            _isBusy = true;
            UpdateUiState();

            if (!_isPaused)
            {
                CaptureCursorSample();
                _mouseHook.Stop();
                _cursorSampleTimer.Stop();
                _activeSegmentClock.Stop();
                _recordedDuration += _activeSegmentClock.Elapsed;
                await _recorder.StopAsync();
                await StopSystemAudioSegmentAsync();
                _isPaused = true;
                RecordingStateTextBlock.Text = "已暂停";
                SetPauseButtonMode(isPaused: true);
                _recordingControlWindow?.SetPaused(true);
                _recordingHotkeyHintWindow?.SetPaused(true);
                _recordingBorderHintWindow?.SetPaused(true);
                AppendStatus("录制已暂停。");
                return;
            }

            await StartRecordingSegmentAsync(options.Fps, () => Dispatcher.Invoke(() => BeginActiveRecordingSegment(restartTotalClock: false)));
            RecordingStateTextBlock.Text = "录制中";
            SetPauseButtonMode(isPaused: false);
            _recordingControlWindow?.SetPaused(false);
            _recordingHotkeyHintWindow?.SetPaused(false);
            _recordingBorderHintWindow?.SetPaused(false);
            AppendStatus("录制已继续。");
        }
        catch (Exception ex)
        {
            AppendStatus($"暂停/继续失败: {ex.Message}");
            MessageBox.Show(this, ex.Message, "暂停/继续失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isBusy = false;
            UpdateUiState();
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != NativeMethods.WmHotkey)
        {
            return IntPtr.Zero;
        }

        handled = true;
        var hotkeyId = wParam.ToInt32();
        if (hotkeyId == PauseHotkeyId)
        {
            _ = TogglePauseRecordingAsync();
        }
        else if (hotkeyId == StopHotkeyId)
        {
            _ = StopRecordingAsync();
        }

        return IntPtr.Zero;
    }

    private void RegisterRecordingHotkeys(IntPtr handle)
    {
        const uint pauseModifiers = NativeMethods.ModControl | NativeMethods.ModAlt | NativeMethods.ModNoRepeat;
        const uint stopModifiers = NativeMethods.ModControl | NativeMethods.ModAlt | NativeMethods.ModNoRepeat;
        var pauseRegistered = NativeMethods.RegisterHotKey(handle, PauseHotkeyId, pauseModifiers, (uint)KeyInterop.VirtualKeyFromKey(Key.F9));
        var stopRegistered = NativeMethods.RegisterHotKey(handle, StopHotkeyId, stopModifiers, (uint)KeyInterop.VirtualKeyFromKey(Key.F10));
        AppendStatus(pauseRegistered && stopRegistered
            ? "录制快捷键已注册: Ctrl+Alt+F9 暂停/继续，Ctrl+Alt+F10 停止。"
            : "录制快捷键注册失败，请使用录制控制窗暂停或停止。");
    }

    private static void UnregisterRecordingHotkeys(IntPtr handle)
    {
        if (handle == IntPtr.Zero)
        {
            return;
        }

        NativeMethods.UnregisterHotKey(handle, PauseHotkeyId);
        NativeMethods.UnregisterHotKey(handle, StopHotkeyId);
    }

    private void MouseHookOnLeftButtonDown(MouseClickInfo clickInfo)
    {
        if (!_isRecording || _isPaused || _selectedRegion is null)
        {
            return;
        }

        if (!_selectedRegion.Value.Contains(clickInfo.X, clickInfo.Y))
        {
            return;
        }

        if (IsClickOnRecorderUi(clickInfo.X, clickInfo.Y))
        {
            return;
        }

        var relativeX = clickInfo.X - _selectedRegion.Value.Left;
        var relativeY = clickInfo.Y - _selectedRegion.Value.Top;
        var click = new RecordedClick(GetCurrentRecordedTimestamp(), relativeX, relativeY);

        lock (_clicks)
        {
            _clicks.Add(click);
        }

        _pendingRecordedClickCount = _clicks.Count;
    }

    private bool IsClickOnRecorderUi(int screenX, int screenY)
    {
        return IsPointInWindow(_recordingControlWindow, screenX, screenY) ||
               IsPointInWindow(_recordingHotkeyHintWindow, screenX, screenY);
    }

    private static bool IsPointInWindow(Window? window, int screenX, int screenY)
    {
        if (window is null || !window.IsVisible)
        {
            return false;
        }

        return screenX >= window.Left &&
               screenX < window.Left + window.ActualWidth &&
               screenY >= window.Top &&
               screenY < window.Top + window.ActualHeight;
    }

    private void CursorSampleTimerOnTick(object? sender, EventArgs e)
    {
        CaptureCursorSample();
    }

    private bool TryReadOptions(out ExportOptions options)
    {
        options = default;

        if (!int.TryParse(FpsTextBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var fps) || fps < 5 || fps > 120)
        {
            MessageBox.Show(this, "录制帧率请输入 5 到 120 之间的整数。", "参数错误", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        var enableClickZoom = EnableClickZoomCheckBox.IsChecked == true;
        var overlayCursor = OverlayCursorCheckBox.IsChecked == true;
        var zoomFactor = 1.0;
        var zoomDuration = 0.0;
        var clickLead = 0.0;
        var zoomSmooth = 0.0;
        var clickMergeWindow = _clickMergeWindowSeconds;
        var clickMergeRangePercent = _clickMergeRangePercent;
        var enableMouseFollow = EnableMouseFollowCheckBox.IsChecked == true;
        var mouseFollowZoomFactor = _mouseFollowZoomFactor;
        var mouseFollowSmoothSeconds = _mouseFollowSmoothSeconds;

        if (enableClickZoom && (!double.TryParse(ZoomFactorTextBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out zoomFactor) || zoomFactor < 1.1 || zoomFactor > 5.0))
        {
            MessageBox.Show(this, "放大倍数请输入 1.1 到 5.0 之间的数字。", "参数错误", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        if (enableClickZoom && (!double.TryParse(ZoomDurationTextBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out zoomDuration) || zoomDuration < 0.2 || zoomDuration > 10.0))
        {
            MessageBox.Show(this, "放大时长请输入 0.2 到 10.0 之间的数字。", "参数错误", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        if (enableClickZoom && (!double.TryParse(ClickLeadTextBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out clickLead) || clickLead < 0.0 || clickLead > 5.0))
        {
            MessageBox.Show(this, "点击前放大请输入 0 到 5.0 之间的数字。", "参数错误", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        if (enableClickZoom && (!double.TryParse(ZoomSmoothTextBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out zoomSmooth) || zoomSmooth < 0.0 || zoomSmooth > 2.0))
        {
            MessageBox.Show(this, "缩放平滑请输入 0 到 2.0 之间的数字。", "参数错误", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        if (enableClickZoom && !TryReadClickMergeOptions(out clickMergeWindow, out clickMergeRangePercent))
        {
            return false;
        }

        if (enableMouseFollow &&
            (!double.TryParse(MouseFollowZoomTextBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out mouseFollowZoomFactor) ||
             mouseFollowZoomFactor < 1.0 ||
             mouseFollowZoomFactor > 3.0))
        {
            MessageBox.Show(this, "跟随放大倍数请输入 1.0 到 3.0 之间的数字。", "参数错误", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        if (enableMouseFollow &&
            (!double.TryParse(MouseFollowSmoothTextBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out mouseFollowSmoothSeconds) ||
             mouseFollowSmoothSeconds < 0.0 ||
             mouseFollowSmoothSeconds > 3.0))
        {
            MessageBox.Show(this, "跟随平滑请输入 0 到 3.0 之间的数字。", "参数错误", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        var cursorIcon = ReadCursorIcon();
        if (overlayCursor && cursorIcon is null)
        {
            MessageBox.Show(this, "请先选择一个鼠标图标。", "缺少图标", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        cursorIcon ??= _cursorIcons.FirstOrDefault();
        if (cursorIcon is null)
        {
            MessageBox.Show(this, "没有可用的鼠标图标。", "缺少图标", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        var clickEffectStyle = overlayCursor
            ? ReadClickEffectStyle() ?? ClickEffectStyle.Fireworks
            : ClickEffectStyle.None;
        options = new ExportOptions(
            fps,
            zoomFactor,
            zoomDuration,
            clickLead,
            zoomSmooth,
            enableClickZoom,
            clickEffectStyle,
            cursorIcon,
            VideoAspectRatio.Original,
            overlayCursor,
            _cursorScale,
            _captureSystemAudio,
            _captureMicrophone,
            enableMouseFollow,
            mouseFollowZoomFactor,
            mouseFollowSmoothSeconds);
        _clickMergeWindowSeconds = clickMergeWindow;
        _clickMergeRangePercent = clickMergeRangePercent;
        _mouseFollowZoomFactor = mouseFollowZoomFactor;
        _mouseFollowSmoothSeconds = mouseFollowSmoothSeconds;
        return true;
    }

    private bool TryReadClickMergeOptions(out double mergeWindowSeconds, out double mergeRangePercent)
    {
        mergeWindowSeconds = _clickMergeWindowSeconds;
        mergeRangePercent = _clickMergeRangePercent;

        if (!double.TryParse(ClickMergeWindowTextBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out mergeWindowSeconds) ||
            mergeWindowSeconds < 0.05 ||
            mergeWindowSeconds > 5.0)
        {
            MessageBox.Show(this, "点击合并时间请输入 0.05 到 5.0 之间的数字。", "参数错误", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        if (!double.TryParse(ClickMergeRangePercentTextBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out mergeRangePercent) ||
            mergeRangePercent < 1.0 ||
            mergeRangePercent > 50.0)
        {
            MessageBox.Show(this, "点击合并范围请输入 1 到 50 之间的百分比。", "参数错误", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        return true;
    }

    private void UpdateUiState()
    {
        if (SelectRegionButton is null ||
            BrowseOutputButton is null ||
            OutputPathTextBox is null ||
            FpsTextBox is null ||
            EnableClickZoomCheckBox is null ||
            ZoomFactorTextBox is null ||
            ZoomDurationTextBox is null ||
            ClickLeadTextBox is null ||
            ZoomSmoothTextBox is null ||
            ClickMergeWindowTextBox is null ||
            ClickMergeRangePercentTextBox is null ||
            EnableMouseFollowCheckBox is null ||
            MouseFollowZoomTextBox is null ||
            MouseFollowSmoothTextBox is null ||
            OverlayCursorCheckBox is null ||
            CursorScaleSlider is null ||
            CursorScaleValueTextBlock is null ||
            CursorIconComboBox is null ||
            UploadCursorButton is null ||
            DeleteCursorButton is null ||
            ResetSettingsButton is null ||
            ClickEffectComboBox is null ||
            PreviewClickEffectButton is null ||
            OpenOutputFolderButton is null ||
            StartButton is null ||
            StopButton is null ||
            PauseButton is null ||
            SystemAudioButton is null ||
            MicrophoneButton is null)
        {
            return;
        }

        var canEdit = !_isRecording && !_isBusy;
        var enableClickZoom = EnableClickZoomCheckBox.IsChecked == true;
        var enableMouseFollow = EnableMouseFollowCheckBox.IsChecked == true;
        var overlayCursor = OverlayCursorCheckBox.IsChecked == true;
        SelectRegionButton.IsEnabled = canEdit;
        BrowseOutputButton.IsEnabled = canEdit;
        OutputPathTextBox.IsEnabled = canEdit;
        FpsTextBox.IsEnabled = canEdit;
        EnableClickZoomCheckBox.IsEnabled = canEdit;
        ZoomFactorTextBox.IsEnabled = canEdit && enableClickZoom;
        ZoomDurationTextBox.IsEnabled = canEdit && enableClickZoom;
        ClickLeadTextBox.IsEnabled = canEdit && enableClickZoom;
        ZoomSmoothTextBox.IsEnabled = canEdit && enableClickZoom;
        ClickMergeWindowTextBox.IsEnabled = canEdit && enableClickZoom;
        ClickMergeRangePercentTextBox.IsEnabled = canEdit && enableClickZoom;
        EnableMouseFollowCheckBox.IsEnabled = canEdit;
        MouseFollowZoomTextBox.IsEnabled = canEdit;
        MouseFollowSmoothTextBox.IsEnabled = canEdit;
        OverlayCursorCheckBox.IsEnabled = canEdit;
        CursorIconComboBox.IsEnabled = canEdit && overlayCursor;
        UploadCursorButton.IsEnabled = canEdit && overlayCursor;
        DeleteCursorButton.IsEnabled = canEdit && overlayCursor && ReadCursorIcon()?.IsCustom == true;
        ResetSettingsButton.IsEnabled = canEdit;
        CursorScaleSlider.IsEnabled = canEdit && overlayCursor;
        ClickEffectComboBox.IsEnabled = canEdit && overlayCursor;
        PreviewClickEffectButton.IsEnabled = canEdit && overlayCursor && ClickEffectComboBox.SelectedItem is not null;
        OpenOutputFolderButton.IsEnabled = !_isBusy && (!string.IsNullOrWhiteSpace(_lastOutputPath) || !string.IsNullOrWhiteSpace(OutputPathTextBox.Text));
        StartButton.IsEnabled = canEdit && _selectedRegion is not null;
        StopButton.IsEnabled = _isRecording && !_isBusy;
        PauseButton.IsEnabled = _isRecording && !_isBusy;
        SetPauseButtonMode(_isPaused);
        SystemAudioButton.IsEnabled = !_isBusy;
        MicrophoneButton.IsEnabled = !_isBusy;
        UpdateAudioButtons();
    }

    private void SetPauseButtonMode(bool isPaused)
    {
        if (PauseButton is null || PauseButtonIcon is null)
        {
            return;
        }

        if (isPaused)
        {
            PauseButton.ToolTip = "继续录制";
            PauseButtonIcon.Data = Geometry.Parse("M4,2 L16,8.5 L4,15 Z");
            return;
        }

        PauseButton.ToolTip = "暂停录制";
        PauseButtonIcon.Data = Geometry.Parse("M3,2 L7,2 L7,15 L3,15 Z M10,2 L14,2 L14,15 L10,15 Z");
    }

    private void UpdateAudioButtons()
    {
        SetAudioToggleButtonState(SystemAudioButton, _captureSystemAudio, _captureSystemAudio ? "禁用本机音频录制" : "启用本机音频录制");
        SetAudioToggleButtonState(MicrophoneButton, _captureMicrophone, _captureMicrophone ? "禁用麦克风录制" : "启用麦克风录制");
    }

    private static void SetAudioToggleButtonState(Button? button, bool isActive, string toolTip)
    {
        if (button is null)
        {
            return;
        }

        button.ToolTip = toolTip;
        button.Opacity = isActive ? 1.0 : 0.42;
        button.Background = isActive ? new SolidColorBrush(Color.FromRgb(239, 246, 255)) : Brushes.Transparent;
        button.BorderBrush = isActive ? new SolidColorBrush(Color.FromRgb(96, 165, 250)) : new SolidColorBrush(Color.FromRgb(203, 213, 225));
    }

    private Rect HideToolbarForRecording()
    {
        if (_selectedRegion is not { } region)
        {
            return Rect.Empty;
        }

        var recordingBounds = new Rect(region.Left, region.Top, region.Width, region.Height);
        SettingsPopup.IsOpen = false;

        var toolbarBounds = new Rect(Left, Top, ActualWidth, ActualHeight);
        if (toolbarBounds.IntersectsWith(recordingBounds))
        {
            _wasToolbarHiddenForRecording = true;
            Hide();
        }

        return recordingBounds;
    }

    private void RestoreToolbarAfterRecording()
    {
        CloseRecordingControlWindow();
        CloseRecordingHotkeyHint();
        CloseRecordingBorderHint();

        if (!_wasToolbarHiddenForRecording)
        {
            return;
        }

        Show();
        WindowState = WindowState.Normal;
        Activate();
        _wasToolbarHiddenForRecording = false;
    }

    private bool ShowRecordingControlWindow(Rect recordingBounds)
    {
        CloseRecordingControlWindow();

        var controlWindow = new RecordingControlWindow();
        controlWindow.PauseRequested += async (_, _) => await TogglePauseRecordingAsync();
        controlWindow.SystemAudioToggled += async (_, _) => await ToggleSystemAudioCaptureAsync();
        controlWindow.MicrophoneToggled += async (_, _) => await ToggleMicrophoneCaptureAsync();
        controlWindow.StopRequested += async (_, _) => await StopRecordingAsync();
        controlWindow.SetAudioCapture(_captureSystemAudio, _captureMicrophone);
        controlWindow.SetPaused(false);

        var controlPosition = FindRecordingControlPosition(recordingBounds, controlWindow.Width, controlWindow.Height);
        if (controlPosition is null)
        {
            AppendStatus("录制区域外没有空间显示控制窗，请使用 Ctrl+Alt+F9 暂停/继续，Ctrl+Alt+F10 停止。");
            return false;
        }

        controlWindow.Left = controlPosition.Value.X;
        controlWindow.Top = controlPosition.Value.Y;
        _recordingControlWindow = controlWindow;
        controlWindow.Show();
        return true;
    }

    private void CloseRecordingControlWindow()
    {
        if (_recordingControlWindow is null)
        {
            return;
        }

        _recordingControlWindow.Close();
        _recordingControlWindow = null;
    }

    private void ShowRecordingHotkeyHint(Rect recordingBounds)
    {
        CloseRecordingHotkeyHint();
        var hintWindow = new RecordingHotkeyHintWindow();
        hintWindow.PauseRequested += async (_, _) => await TogglePauseRecordingAsync();
        hintWindow.StopRequested += async (_, _) => await StopRecordingAsync();
        hintWindow.SetPaused(false);
        var position = FindHotkeyHintTopCenterPosition(hintWindow.Width, hintWindow.Height);
        hintWindow.Left = position.X;
        hintWindow.Top = position.Y;
        _recordingHotkeyHintWindow = hintWindow;
        hintWindow.Loaded += (_, _) =>
        {
            var adjustedPosition = FindHotkeyHintTopCenterPosition(
                Math.Max(hintWindow.Width, hintWindow.ActualWidth),
                Math.Max(hintWindow.Height, hintWindow.ActualHeight));
            hintWindow.Left = adjustedPosition.X;
            hintWindow.Top = adjustedPosition.Y;
        };
        hintWindow.Closed += (_, _) =>
        {
            if (ReferenceEquals(_recordingHotkeyHintWindow, hintWindow))
            {
                _recordingHotkeyHintWindow = null;
            }
        };
        hintWindow.Show();
    }

    private void CloseRecordingHotkeyHint()
    {
        if (_recordingHotkeyHintWindow is null)
        {
            return;
        }

        _recordingHotkeyHintWindow.Close();
        _recordingHotkeyHintWindow = null;
    }

    private void ShowRecordingBorderHint(Rect recordingBounds)
    {
        CloseRecordingBorderHint();
        if (recordingBounds.IsEmpty || recordingBounds.Width <= 0 || recordingBounds.Height <= 0)
        {
            return;
        }

        var borderWindow = new RecordingBorderHintWindow(recordingBounds);
        _recordingBorderHintWindow = borderWindow;
        borderWindow.Closed += (_, _) =>
        {
            if (ReferenceEquals(_recordingBorderHintWindow, borderWindow))
            {
                _recordingBorderHintWindow = null;
            }
        };
        borderWindow.Show();
    }

    private void CloseRecordingBorderHint()
    {
        if (_recordingBorderHintWindow is null)
        {
            return;
        }

        _recordingBorderHintWindow.Close();
        _recordingBorderHintWindow = null;
    }

    private static async Task WaitForDesktopToSettleAsync()
    {
        await Task.Delay(120);
        try
        {
            NativeMethods.DwmFlush();
        }
        catch
        {
        }

        await Task.Delay(180);
    }

    private static Point? FindRecordingControlPosition(Rect recordingBounds, double controlWidth, double controlHeight)
    {
        const double gap = 10;
        var workArea = SystemParameters.WorkArea;
        var candidates = new[]
        {
            new Point(recordingBounds.Right + gap, recordingBounds.Top),
            new Point(recordingBounds.Left - controlWidth - gap, recordingBounds.Top),
            new Point(recordingBounds.Left, recordingBounds.Bottom + gap),
            new Point(recordingBounds.Left, recordingBounds.Top - controlHeight - gap),
            new Point(workArea.Right - controlWidth - gap, workArea.Top + gap)
        };

        foreach (var candidate in candidates)
        {
            var bounds = new Rect(candidate.X, candidate.Y, controlWidth, controlHeight);
            if (workArea.Contains(bounds) && !bounds.IntersectsWith(recordingBounds))
            {
                return candidate;
            }
        }

        return null;
    }

    private static Point FindHotkeyHintTopCenterPosition(double hintWidth, double hintHeight)
    {
        var workArea = SystemParameters.WorkArea;
        return new Point(
            workArea.Left + ((workArea.Width - hintWidth) / 2.0),
            workArea.Top + 16);
    }

    private void UpdateFeatureVisibility()
    {
        if (ClickZoomSettingsPanel is null ||
            EnableClickZoomCheckBox is null ||
            OverlayCursorCheckBox is null ||
            CursorReplacementDetailsPanel is null ||
            CursorIconComboBox is null ||
            UploadCursorButton is null ||
            DeleteCursorButton is null ||
            CursorPreviewPanel is null ||
            ClickEffectSettingsPanel is null ||
            CursorPreviewImage is null ||
            CursorPreviewTitleTextBlock is null)
        {
            return;
        }

        var zoomVisibility = EnableClickZoomCheckBox.IsChecked == true
            ? Visibility.Visible
            : Visibility.Collapsed;
        ClickZoomSettingsPanel.Visibility = zoomVisibility;

        if (MouseFollowSettingsPanel is not null)
        {
            MouseFollowSettingsPanel.Visibility = Visibility.Visible;
        }

        var cursorVisibility = OverlayCursorCheckBox.IsChecked == true
            ? Visibility.Visible
            : Visibility.Collapsed;
        CursorReplacementDetailsPanel.Visibility = cursorVisibility;
        ClickEffectSettingsPanel.Visibility = cursorVisibility;
    }

    private void AppendStatus(string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        StatusTextBox.AppendText(line + Environment.NewLine);
        StatusTextBox.ScrollToEnd();
    }

    private void LoadCursorIcons()
    {
        _cursorIcons.Clear();
        foreach (var icon in _cursorIconLibrary.GetBuiltInIcons())
        {
            _cursorIcons.Add(icon);
        }

        CursorIconComboBox.SelectedIndex = _cursorIcons.Count > 0 ? 0 : -1;
        UpdateCursorPreview();
    }

    private void LoadClickEffects()
    {
        ClickEffectComboBox.ItemsSource = new[]
        {
            new ClickEffectOption(ClickEffectStyle.Fireworks, "星星礼花泡泡"),
            new ClickEffectOption(ClickEffectStyle.Ring, "圆环扩散"),
            new ClickEffectOption(ClickEffectStyle.Pulse, "白色脉冲"),
            new ClickEffectOption(ClickEffectStyle.None, "无特效")
        };
        ClickEffectComboBox.SelectedIndex = 0;
    }

    private void ResetSettingsToDefaults()
    {
        FpsTextBox.Text = "30";
        EnableClickZoomCheckBox.IsChecked = true;
        ZoomFactorTextBox.Text = "2.0";
        ZoomDurationTextBox.Text = "1.2";
        ClickLeadTextBox.Text = "0.6";
        ZoomSmoothTextBox.Text = "0.9";
        ClickMergeWindowTextBox.Text = "3";
        ClickMergeRangePercentTextBox.Text = "20";
        OverlayCursorCheckBox.IsChecked = true;
        CursorScaleSlider.Value = 1.0;
        CursorIconComboBox.SelectedIndex = _cursorIcons.Count > 0 ? 0 : -1;
        ClickEffectComboBox.SelectedIndex = 0;
        EnableMouseFollowCheckBox.IsChecked = true;
        MouseFollowZoomTextBox.Text = "1.0";
        MouseFollowSmoothTextBox.Text = "1.6";
        _clickMergeWindowSeconds = 3.0;
        _clickMergeRangePercent = 20.0;
        _mouseFollowZoomFactor = 1.0;
        _mouseFollowSmoothSeconds = 1.6;
        _cursorScale = 1.0;
        UpdateFeatureVisibility();
        UpdateCursorPreview();
        UpdateUiState();
    }

    private void UpdateCursorPreview()
    {
        if (CursorIconComboBox is null ||
            CursorPreviewImage is null ||
            CursorPreviewTitleTextBlock is null ||
            CursorPreviewDescriptionTextBlock is null ||
            OverlayCursorCheckBox is null)
        {
            return;
        }

        if (ReadCursorIcon() is not { } cursorIcon)
        {
            CursorPreviewImage.Source = null;
            CursorPreviewTitleTextBlock.Text = "未选择图标";
            CursorPreviewDescriptionTextBlock.Text = "请选择内置图标，或上传 PNG / JPG / ICO 图片。";
            CursorPreviewTitleTextBlock.ToolTip = CursorPreviewDescriptionTextBlock.Text;
            return;
        }

        CursorPreviewImage.Source = _cursorIconLibrary.LoadPreview(cursorIcon);
        CursorPreviewTitleTextBlock.Text = cursorIcon.DisplayName;
        CursorPreviewDescriptionTextBlock.Text = cursorIcon.IsCustom && !string.IsNullOrWhiteSpace(cursorIcon.SourcePath)
            ? $"自定义图标来源: {cursorIcon.SourcePath}"
            : "录制时不捕获系统鼠标，导出时按鼠标轨迹叠加内置图标。";
        CursorPreviewTitleTextBlock.ToolTip = CursorPreviewDescriptionTextBlock.Text;
    }

    private CursorIconDescriptor? ReadCursorIcon()
    {
        if (CursorIconComboBox is null)
        {
            return null;
        }

        return CursorIconComboBox.SelectedItem as CursorIconDescriptor;
    }

    private ClickEffectStyle? ReadClickEffectStyle()
    {
        if (ClickEffectComboBox is null)
        {
            return null;
        }

        return (ClickEffectComboBox.SelectedItem as ClickEffectOption)?.Style;
    }

    private string BuildDefaultOutputPath()
    {
        var baseDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "DesktopZoomRecorder");
        Directory.CreateDirectory(baseDirectory);
        return Path.Combine(baseDirectory, $"recording-{DateTime.Now:yyyyMMdd-HHmmss}.mp4");
    }

    private static string GetSafeInitialDirectory(string? outputPath)
    {
        if (!string.IsNullOrWhiteSpace(outputPath))
        {
            var directory = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory))
            {
                return directory;
            }
        }

        return Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
    }

    private void CleanupWorkingDirectory()
    {
        if (string.IsNullOrWhiteSpace(_workingDirectory) || !Directory.Exists(_workingDirectory))
        {
            _workingDirectory = null;
            return;
        }

        try
        {
            Directory.Delete(_workingDirectory, true);
        }
        catch
        {
            AppendStatus($"临时目录保留: {_workingDirectory}");
            return;
        }

        _workingDirectory = null;
    }

    private async Task StartRecordingSegmentAsync(int fps, Action? captureStarted = null)
    {
        if (_selectedRegion is null || string.IsNullOrWhiteSpace(_workingDirectory))
        {
            throw new InvalidOperationException("录制区域或临时目录未准备好。");
        }

        var segmentPath = Path.Combine(_workingDirectory, $"raw-recording-{_recordingSegments.Count:D3}.mp4");
        _recordingSegments.Add(segmentPath);
        try
        {
            await _recorder.StartAsync(
                _selectedRegion.Value,
                _selectedWindowHandle,
                segmentPath,
                fps,
                captureSystemCursor: !_replaceCursorForRecording,
                systemAudioDeviceName: null,
                microphoneDeviceName: _captureMicrophone ? _microphoneDevice?.InputName : null,
                captureStarted: captureStarted);

            if (_captureSystemAudio)
            {
                var systemAudioPath = Path.ChangeExtension(segmentPath, ".system.wav");
                await _systemAudioRecorder.StartAsync(systemAudioPath, _playbackDevice?.Id);
                _systemAudioSegments[segmentPath] = systemAudioPath;
            }
        }
        catch
        {
            try
            {
                await _systemAudioRecorder.StopAsync();
            }
            catch
            {
            }

            try
            {
                await _recorder.StopAsync();
            }
            catch
            {
            }

            throw;
        }
    }

    private async Task StopSystemAudioSegmentAsync()
    {
        if (_systemAudioRecorder.IsRecording)
        {
            await _systemAudioRecorder.StopAsync();
        }
    }

    private async Task<bool> EnsureAudioDevicesSelectedAsync(bool captureSystemAudio, bool captureMicrophone)
    {
        if (captureSystemAudio && !EnsurePlaybackDeviceSelected())
        {
            return false;
        }

        if (!captureMicrophone)
        {
            return true;
        }

        var devices = await AudioCaptureDeviceService.GetAudioDevicesAsync();
        if (devices.Count == 0)
        {
            MessageBox.Show(this, "未找到可用的 DirectShow 音频设备。", "选择录音设备", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        _systemAudioDevice = NormalizeSelectedDevice(_systemAudioDevice, devices);
        _microphoneDevice = NormalizeSelectedDevice(_microphoneDevice, devices);
        return ShowAudioDeviceSelection(devices, captureMicrophone);
    }

    private bool EnsurePlaybackDeviceSelected()
    {
        var devices = WasapiLoopbackRecorder.GetPlaybackDevices();
        if (devices.Count == 0)
        {
            MessageBox.Show(this, "未找到可用的 Windows 播放设备。", "选择本机音频", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        var dialog = new PlaybackDeviceSelectionWindow(devices, _playbackDevice?.Id)
        {
            Owner = this
        };
        if (dialog.ShowDialog() != true || dialog.SelectedDevice is null)
        {
            return false;
        }

        _playbackDevice = dialog.SelectedDevice;
        return true;
    }

    private bool ShowAudioDeviceSelection(IReadOnlyList<AudioCaptureDevice> devices, bool captureMicrophone)
    {
        var dialog = new AudioDeviceSelectionWindow(devices, captureSystemAudio: false, captureMicrophone, _systemAudioDevice, _microphoneDevice)
        {
            Owner = this
        };
        if (dialog.ShowDialog() != true)
        {
            return false;
        }

        if (captureMicrophone)
        {
            _microphoneDevice = dialog.SelectedMicrophoneDevice;
        }

        return !captureMicrophone || _microphoneDevice is not null;
    }

    private static AudioCaptureDevice? NormalizeSelectedDevice(AudioCaptureDevice? selectedDevice, IReadOnlyList<AudioCaptureDevice> devices)
    {
        return devices.FirstOrDefault(device => string.Equals(device.InputName, selectedDevice?.InputName, StringComparison.OrdinalIgnoreCase));
    }

    private void BeginActiveRecordingSegment(bool restartTotalClock)
    {
        if (restartTotalClock)
        {
            _recordingClock.Restart();
        }

        _activeSegmentClock.Restart();
        _isRecording = true;
        _isPaused = false;
        CaptureCursorSample();
        _cursorSampleTimer.Start();
        _mouseHook.Start();
    }

    private async Task<string> PrepareRawRecordingAsync(IProgress<string>? progress)
    {
        if (_workingDirectory is null)
        {
            throw new InvalidOperationException("临时目录不存在。");
        }

        var existingSegments = _recordingSegments.Where(File.Exists).ToList();
        if (existingSegments.Count == 0)
        {
            throw new InvalidOperationException("未找到临时录制文件。");
        }

        if (existingSegments.Count == 1)
        {
            RegisterSystemAudioTrack(existingSegments[0]);
            return existingSegments[0];
        }

        foreach (var segment in existingSegments)
        {
            RegisterSystemAudioTrack(segment);
        }

        var concatListPath = Path.Combine(_workingDirectory, "raw-segments.txt");
        await File.WriteAllLinesAsync(concatListPath, existingSegments.Select(path => $"file '{path.Replace("'", "''")}'"));
        var mergedPath = Path.Combine(_workingDirectory, "raw-recording.mp4");
        progress?.Report("合并暂停前后的录制片段...");
        await RunFfmpegConcatAsync(concatListPath, mergedPath);
        return mergedPath;
    }

    private void RegisterSystemAudioTrack(string videoPath)
    {
        if (!_systemAudioSegments.TryGetValue(videoPath, out var systemAudioPath) ||
            !File.Exists(systemAudioPath) ||
            new FileInfo(systemAudioPath).Length <= 64)
        {
            return;
        }

        _recordedSystemAudioTracks.Add(new AudioTrack(systemAudioPath, "本机音频", 0, 1.0));
    }

    private async Task<string> PrepareSegmentAudioAsync(string videoPath, IProgress<string>? progress)
    {
        if (!_systemAudioSegments.TryGetValue(videoPath, out var systemAudioPath) || !File.Exists(systemAudioPath))
        {
            return videoPath;
        }

        if (_workingDirectory is null)
        {
            throw new InvalidOperationException("临时目录不存在。");
        }

        var outputPath = Path.Combine(_workingDirectory, $"{Path.GetFileNameWithoutExtension(videoPath)}-with-system-audio.mp4");
        progress?.Report("合并本机播放声音...");
        if (new FileInfo(systemAudioPath).Length <= 64)
        {
            progress?.Report("未捕获到本机播放声音，跳过本机音频合并。");
            return videoPath;
        }

        var duration = await GetVideoDurationAsync(videoPath) ?? TimeSpan.FromSeconds(Math.Max(0.1, _activeSegmentClock.Elapsed.TotalSeconds));
        try
        {
            await RunFfmpegMuxSystemAudioAsync(videoPath, systemAudioPath, outputPath, duration);
        }
        catch (Exception ex)
        {
            progress?.Report($"本机音频合并失败，已保留无本机音频的视频片段: {ex.Message}");
            return videoPath;
        }

        return outputPath;
    }

    private static async Task<TimeSpan?> GetVideoDurationAsync(string videoPath, CancellationToken cancellationToken = default)
    {
        var startInfo = new ProcessStartInfo(FfmpegPath.Resolve())
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("-hide_banner");
        startInfo.ArgumentList.Add("-i");
        startInfo.ArgumentList.Add(videoPath);

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            return null;
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            TryKillProcessTree(process);
            throw;
        }

        await Task.WhenAll(stdoutTask, stderrTask);
        return TryParseFfmpegDuration(stderrTask.Result) ?? TryParseFfmpegDuration(stdoutTask.Result);
    }

    private static TimeSpan? TryParseFfmpegDuration(string output)
    {
        var match = System.Text.RegularExpressions.Regex.Match(
            output,
            @"Duration:\s*(\d{2}):(\d{2}):(\d{2}(?:\.\d+)?)",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        if (!match.Success)
        {
            return null;
        }

        var hours = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        var minutes = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        var seconds = double.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
        return TimeSpan.FromSeconds((hours * 3600) + (minutes * 60) + seconds);
    }

    private static List<RecordedClick> ScaleRecordedClicks(IEnumerable<RecordedClick> clicks, double timeScale)
    {
        return clicks
            .Select(click => click with { Timestamp = TimeSpan.FromSeconds(click.Timestamp.TotalSeconds * timeScale) })
            .ToList();
    }

    private static List<RecordedMouseSample> ScaleMouseSamples(IEnumerable<RecordedMouseSample> samples, double timeScale)
    {
        return samples
            .Select(sample => sample with { Timestamp = TimeSpan.FromSeconds(sample.Timestamp.TotalSeconds * timeScale) })
            .ToList();
    }

    private static async Task RunFfmpegConcatAsync(string concatListPath, string outputPath, CancellationToken cancellationToken = default)
    {
        var startInfo = new ProcessStartInfo(FfmpegPath.Resolve())
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("-y");
        startInfo.ArgumentList.Add("-f");
        startInfo.ArgumentList.Add("concat");
        startInfo.ArgumentList.Add("-safe");
        startInfo.ArgumentList.Add("0");
        startInfo.ArgumentList.Add("-i");
        startInfo.ArgumentList.Add(concatListPath);
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add("copy");
        startInfo.ArgumentList.Add(outputPath);

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new InvalidOperationException("无法启动 ffmpeg 合并录制片段。");
        }

        await WaitForProcessExitAsync(process, cancellationToken);
        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await Task.WhenAll(stdoutTask, stderrTask);
        if (process.ExitCode != 0)
        {
            var stderr = stderrTask.Result;
            var stdout = stdoutTask.Result;
            throw new InvalidOperationException($"ffmpeg 合并录制片段失败，退出码 {process.ExitCode}: {(string.IsNullOrWhiteSpace(stderr) ? stdout : stderr)}");
        }
    }

    private static async Task RunFfmpegMuxSystemAudioAsync(string videoPath, string audioPath, string outputPath, TimeSpan duration, CancellationToken cancellationToken = default)
    {
        var startInfo = new ProcessStartInfo(FfmpegPath.Resolve())
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("-y");
        startInfo.ArgumentList.Add("-i");
        startInfo.ArgumentList.Add(videoPath);
        startInfo.ArgumentList.Add("-i");
        startInfo.ArgumentList.Add(audioPath);
        startInfo.ArgumentList.Add("-t");
        startInfo.ArgumentList.Add(duration.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("-map");
        startInfo.ArgumentList.Add("0:v:0");
        startInfo.ArgumentList.Add("-map");
        startInfo.ArgumentList.Add("1:a:0");
        startInfo.ArgumentList.Add("-c:v");
        startInfo.ArgumentList.Add("copy");
        startInfo.ArgumentList.Add("-c:a");
        startInfo.ArgumentList.Add("aac");
        startInfo.ArgumentList.Add("-b:a");
        startInfo.ArgumentList.Add("192k");
        startInfo.ArgumentList.Add(outputPath);

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new InvalidOperationException("无法启动 ffmpeg 合并本机音频。");
        }

        await WaitForProcessExitAsync(process, cancellationToken, TimeSpan.FromSeconds(30));
        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await Task.WhenAll(stdoutTask, stderrTask);
        if (process.ExitCode != 0)
        {
            var stderr = stderrTask.Result;
            var stdout = stdoutTask.Result;
            throw new InvalidOperationException($"ffmpeg 合并本机音频失败，退出码 {process.ExitCode}: {(string.IsNullOrWhiteSpace(stderr) ? stdout : stderr)}");
        }
    }

    private sealed record TimelineEditSegment(double SourceStartSeconds, double SourceEndSeconds, double OutputStartSeconds, double Speed)
    {
        public double SourceDurationSeconds => SourceEndSeconds - SourceStartSeconds;

        public double OutputDurationSeconds => SourceDurationSeconds / Speed;
    }

    private sealed record EditedSourcePlan(string VideoPath, IReadOnlyList<TimelineEditSegment> Segments)
    {
        public double DurationSeconds => Segments.Sum(segment => segment.OutputDurationSeconds);
    }

    private TimeSpan GetCurrentRecordedTimestamp()
    {
        return _recordedDuration + (_isPaused ? TimeSpan.Zero : _activeSegmentClock.Elapsed);
    }

    private async Task<EditedSourcePlan> PrepareEditedSourceAsync(
        string rawRecordingPath,
        double trimStart,
        double trimEnd,
        IReadOnlyList<CutRange> cutRanges,
        IReadOnlyList<SpeedRange> speedRanges,
        IProgress<string>? progress,
        IProgress<ExportProgress>? exportProgress,
        double progressStart,
        double progressEnd,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_workingDirectory is null)
        {
            throw new InvalidOperationException("临时目录不存在。");
        }

        var keptRanges = BuildKeptRanges(trimStart, trimEnd, cutRanges);
        if (keptRanges.Count == 0)
        {
            throw new InvalidOperationException("裁切后没有可导出的画面。");
        }

        var editSegments = BuildTimelineEditSegments(keptRanges, speedRanges);
        var hasSpeedChanges = editSegments.Any(segment => Math.Abs(segment.Speed - 1.0) >= 0.001);
        if (!hasSpeedChanges &&
            keptRanges.Count == 1 &&
            Math.Abs(keptRanges[0].StartSeconds) < 0.001 &&
            Math.Abs(keptRanges[0].EndSeconds - _recordedDuration.TotalSeconds) < 0.001)
        {
            exportProgress?.Report(new ExportProgress("无需剪辑源视频", progressEnd));
            return new EditedSourcePlan(rawRecordingPath, editSegments);
        }

        var segmentFiles = new List<string>();
        for (var i = 0; i < editSegments.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var range = editSegments[i];
            var segmentPath = Path.Combine(_workingDirectory, $"kept-{DateTime.Now:HHmmssfff}-{i:D3}.mp4");
            var message = Math.Abs(range.Speed - 1.0) < 0.001
                ? $"裁切片段 {i + 1}/{editSegments.Count}"
                : $"变速片段 {i + 1}/{editSegments.Count}: {range.Speed:0.##}x";
            progress?.Report(message);
            exportProgress?.Report(new ExportProgress(message, Lerp(progressStart, progressEnd, i / (double)Math.Max(1, editSegments.Count + 1))));
            await ExtractVideoRangeAsync(rawRecordingPath, segmentPath, range.SourceStartSeconds, range.SourceDurationSeconds, range.Speed, cancellationToken);
            segmentFiles.Add(segmentPath);
        }

        if (segmentFiles.Count == 1)
        {
            return new EditedSourcePlan(segmentFiles[0], editSegments);
        }

        var listPath = Path.Combine(_workingDirectory, $"kept-list-{DateTime.Now:HHmmssfff}.txt");
        await File.WriteAllLinesAsync(listPath, segmentFiles.Select(path => $"file '{path.Replace("'", "''")}'"), cancellationToken);
        var outputPath = Path.Combine(_workingDirectory, $"edited-source-{DateTime.Now:HHmmssfff}.mp4");
        progress?.Report("拼接保留片段...");
        exportProgress?.Report(new ExportProgress("拼接保留片段...", Lerp(progressStart, progressEnd, 0.9)));
        await RunFfmpegConcatAsync(listPath, outputPath, cancellationToken);
        exportProgress?.Report(new ExportProgress("源视频处理完成", progressEnd));
        return new EditedSourcePlan(outputPath, editSegments);
    }

    private static async Task ExtractVideoRangeAsync(string inputPath, string outputPath, double startSeconds, double durationSeconds, double speed, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo(FfmpegPath.Resolve())
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("-y");
        startInfo.ArgumentList.Add("-ss");
        startInfo.ArgumentList.Add(startSeconds.ToString("0.###", CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("-t");
        startInfo.ArgumentList.Add(durationSeconds.ToString("0.###", CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("-i");
        startInfo.ArgumentList.Add(inputPath);
        if (Math.Abs(speed - 1.0) < 0.001)
        {
            startInfo.ArgumentList.Add("-c");
            startInfo.ArgumentList.Add("copy");
        }
        else
        {
            startInfo.ArgumentList.Add("-filter_complex");
            startInfo.ArgumentList.Add($"[0:v]setpts={(1.0 / speed).ToString("0.######", CultureInfo.InvariantCulture)}*PTS[v]");
            startInfo.ArgumentList.Add("-map");
            startInfo.ArgumentList.Add("[v]");
            startInfo.ArgumentList.Add("-map");
            startInfo.ArgumentList.Add("0:a?");
            startInfo.ArgumentList.Add("-af");
            startInfo.ArgumentList.Add(BuildAtempoFilter(speed));
            startInfo.ArgumentList.Add("-c:v");
            startInfo.ArgumentList.Add("libx264");
            startInfo.ArgumentList.Add("-c:a");
            startInfo.ArgumentList.Add("aac");
            startInfo.ArgumentList.Add("-b:a");
            startInfo.ArgumentList.Add("160k");
            startInfo.ArgumentList.Add("-preset");
            startInfo.ArgumentList.Add("veryfast");
            startInfo.ArgumentList.Add("-crf");
            startInfo.ArgumentList.Add("18");
            startInfo.ArgumentList.Add("-pix_fmt");
            startInfo.ArgumentList.Add("yuv420p");
        }
        startInfo.ArgumentList.Add(outputPath);

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new InvalidOperationException("无法启动 ffmpeg 裁切视频。");
        }

        await WaitForProcessExitAsync(process, cancellationToken);
        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await Task.WhenAll(stdoutTask, stderrTask);
        if (process.ExitCode != 0)
        {
            var stderr = stderrTask.Result;
            var stdout = stdoutTask.Result;
            throw new InvalidOperationException($"ffmpeg 裁切视频失败，退出码 {process.ExitCode}: {(string.IsNullOrWhiteSpace(stderr) ? stdout : stderr)}");
        }
    }

    private static string BuildAtempoFilter(double speed)
    {
        var filters = new List<string>();
        var remaining = Math.Clamp(speed, 0.05, 100.0);
        while (remaining > 2.0)
        {
            filters.Add("atempo=2.0");
            remaining /= 2.0;
        }

        while (remaining < 0.5)
        {
            filters.Add("atempo=0.5");
            remaining /= 0.5;
        }

        filters.Add($"atempo={remaining.ToString("0.######", CultureInfo.InvariantCulture)}");
        return string.Join(",", filters);
    }

    private static async Task WaitForProcessExitAsync(Process process, CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        try
        {
            if (timeout is null)
            {
                await process.WaitForExitAsync(cancellationToken);
                return;
            }

            using var timeoutCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCancellation.CancelAfter(timeout.Value);
            await process.WaitForExitAsync(timeoutCancellation.Token);
        }
        catch (OperationCanceledException)
        {
            TryKillProcessTree(process);
            if (!cancellationToken.IsCancellationRequested && timeout is not null)
            {
                throw new TimeoutException($"ffmpeg 处理超过 {timeout.Value.TotalSeconds:0} 秒未结束，已终止进程。");
            }

            throw;
        }
    }

    private static void TryKillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
        }
    }

    private static IReadOnlyList<CutRange> BuildKeptRanges(double trimStart, double trimEnd, IReadOnlyList<CutRange> cutRanges)
    {
        var cuts = cutRanges
            .Select(range => new CutRange(Math.Max(trimStart, range.StartSeconds), Math.Min(trimEnd, range.EndSeconds)))
            .Where(range => range.EndSeconds - range.StartSeconds >= 0.05)
            .OrderBy(range => range.StartSeconds)
            .ToList();

        var kept = new List<CutRange>();
        var cursor = trimStart;
        foreach (var cut in cuts)
        {
            if (cut.StartSeconds > cursor)
            {
                kept.Add(new CutRange(cursor, cut.StartSeconds));
            }

            cursor = Math.Max(cursor, cut.EndSeconds);
        }

        if (cursor < trimEnd)
        {
            kept.Add(new CutRange(cursor, trimEnd));
        }

        return kept;
    }

    private static IReadOnlyList<TimelineEditSegment> BuildTimelineEditSegments(IReadOnlyList<CutRange> keptRanges, IReadOnlyList<SpeedRange> speedRanges)
    {
        var result = new List<TimelineEditSegment>();
        var outputOffset = 0.0;
        foreach (var kept in keptRanges)
        {
            var cursor = kept.StartSeconds;
            var speeds = speedRanges
                .Select(speed => new SpeedRange(Math.Max(kept.StartSeconds, speed.StartSeconds), Math.Min(kept.EndSeconds, speed.EndSeconds), speed.Speed))
                .Where(speed => speed.EndSeconds - speed.StartSeconds >= 0.05)
                .OrderBy(speed => speed.StartSeconds)
                .ToList();

            foreach (var speed in speeds)
            {
                if (speed.StartSeconds > cursor)
                {
                    AddTimelineEditSegment(result, cursor, speed.StartSeconds, 1.0, ref outputOffset);
                }

                AddTimelineEditSegment(result, speed.StartSeconds, speed.EndSeconds, speed.Speed, ref outputOffset);
                cursor = Math.Max(cursor, speed.EndSeconds);
            }

            if (cursor < kept.EndSeconds)
            {
                AddTimelineEditSegment(result, cursor, kept.EndSeconds, 1.0, ref outputOffset);
            }
        }

        return result;
    }

    private static void AddTimelineEditSegment(List<TimelineEditSegment> result, double start, double end, double speed, ref double outputOffset)
    {
        if (end - start < 0.05)
        {
            return;
        }

        var normalizedSpeed = Math.Clamp(speed, 0.1, 4.0);
        var segment = new TimelineEditSegment(start, end, outputOffset, normalizedSpeed);
        result.Add(segment);
        outputOffset += segment.OutputDurationSeconds;
    }

    private static IReadOnlyList<ZoomEvent> ApplyTimelineEditsToZoomEvents(IReadOnlyList<ZoomEvent> zoomEvents, IReadOnlyList<TimelineEditSegment> segments)
    {
        var result = new List<ZoomEvent>();
        foreach (var segment in segments)
        {
            result.AddRange(zoomEvents
                .Where(zoomEvent => zoomEvent.Timestamp.TotalSeconds >= segment.SourceStartSeconds && zoomEvent.Timestamp.TotalSeconds <= segment.SourceEndSeconds)
                .Select(zoomEvent => zoomEvent with
                {
                    Timestamp = TimeSpan.FromSeconds(segment.OutputStartSeconds + ((zoomEvent.Timestamp.TotalSeconds - segment.SourceStartSeconds) / segment.Speed)),
                    LeadSeconds = zoomEvent.LeadSeconds / segment.Speed,
                    DurationSeconds = zoomEvent.DurationSeconds / segment.Speed
                }));
        }

        return result;
    }

    private static IReadOnlyList<RecordedMouseSample> ApplyTimelineEditsToMouseSamples(IReadOnlyList<RecordedMouseSample> samples, IReadOnlyList<TimelineEditSegment> segments)
    {
        var result = new List<RecordedMouseSample>();
        foreach (var segment in segments)
        {
            result.AddRange(samples
                .Where(sample => sample.Timestamp.TotalSeconds >= segment.SourceStartSeconds && sample.Timestamp.TotalSeconds <= segment.SourceEndSeconds)
                .Select(sample => sample with { Timestamp = TimeSpan.FromSeconds(segment.OutputStartSeconds + ((sample.Timestamp.TotalSeconds - segment.SourceStartSeconds) / segment.Speed)) }));
        }

        return result;
    }

    private void CaptureCursorSample()
    {
        if (!_isRecording || _isPaused || _selectedRegion is null)
        {
            return;
        }

        if (!NativeMethods.GetCursorPos(out var point))
        {
            return;
        }

        var visible = _selectedRegion.Value.Contains(point.X, point.Y);
        var relativeX = visible ? point.X - _selectedRegion.Value.Left : -1;
        var relativeY = visible ? point.Y - _selectedRegion.Value.Top : -1;
        var sample = new RecordedMouseSample(GetCurrentRecordedTimestamp(), relativeX, relativeY, visible);

        if (_mouseSamples.Count > 0)
        {
            var previous = _mouseSamples[^1];
            if (previous.Visible == sample.Visible &&
                previous.X == sample.X &&
                previous.Y == sample.Y &&
                (sample.Timestamp - previous.Timestamp).TotalMilliseconds < 150)
            {
                return;
            }
        }

        _mouseSamples.Add(sample);
    }

    private static IReadOnlyList<RecordedClick> CoalesceClicks(IReadOnlyList<RecordedClick> clicks, double mergeWindowSeconds, double mergeDistancePixels)
    {
        if (clicks.Count <= 1)
        {
            return clicks;
        }

        var result = new List<RecordedClick>();
        var cluster = new List<RecordedClick>();

        foreach (var click in clicks.OrderBy(click => click.Timestamp))
        {
            if (cluster.Count == 0 || ShouldMergeClick(cluster, click, mergeWindowSeconds, mergeDistancePixels))
            {
                cluster.Add(click);
                continue;
            }

            result.Add(MergeClickCluster(cluster));
            cluster.Clear();
            cluster.Add(click);
        }

        if (cluster.Count > 0)
        {
            result.Add(MergeClickCluster(cluster));
        }

        return result;
    }

    private static bool ShouldMergeClick(IReadOnlyList<RecordedClick> cluster, RecordedClick current, double mergeWindowSeconds, double mergeDistancePixels)
    {
        var previous = cluster[^1];
        if (current.Timestamp.TotalSeconds - previous.Timestamp.TotalSeconds > mergeWindowSeconds)
        {
            return false;
        }

        var centerX = cluster.Average(click => click.X);
        var centerY = cluster.Average(click => click.Y);
        var dx = current.X - centerX;
        var dy = current.Y - centerY;
        return Math.Sqrt((dx * dx) + (dy * dy)) <= mergeDistancePixels;
    }

    private static double CalculateClickMergeDistancePixels(ScreenRegion region, double rangePercent)
    {
        return Math.Min(region.Width, region.Height) * Math.Clamp(rangePercent, 1.0, 50.0) / 100.0;
    }

    private static double Lerp(double start, double end, double amount)
    {
        return start + ((end - start) * Math.Clamp(amount, 0.0, 1.0));
    }

    private static RecordedClick MergeClickCluster(IReadOnlyList<RecordedClick> cluster)
    {
        if (cluster.Count == 1)
        {
            return cluster[0];
        }

        var last = cluster[^1];
        var averageX = (int)Math.Round(cluster.Average(click => click.X));
        var averageY = (int)Math.Round(cluster.Average(click => click.Y));
        return new RecordedClick(last.Timestamp, averageX, averageY);
    }

    private sealed record ClickEffectOption(ClickEffectStyle Style, string DisplayName);
}
