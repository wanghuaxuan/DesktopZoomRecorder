using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using DesktopZoomRecorder.Models;

namespace DesktopZoomRecorder.Services;

public sealed class VideoExportService
{
    public async Task ExportAsync(
        string inputPath,
        string outputPath,
        ScreenRegion region,
        IReadOnlyList<RecordedClick> clicks,
        IReadOnlyList<RecordedMouseSample> mouseSamples,
        TimeSpan recordingDuration,
        ExportOptions options,
        IProgress<string>? progress = null,
        double progressStart = 0,
        double progressEnd = 100,
        IProgress<ExportProgress>? exportProgress = null,
        CancellationToken cancellationToken = default,
        double inputStartOffsetSeconds = 0)
    {
        var zoomEvents = options.EnableClickZoom
            ? clicks.Select(click => new ZoomEvent(click.Timestamp, click.X, click.Y, options.ClickLeadSeconds, options.ZoomDurationSeconds)).ToList()
            : [];
        await ExportAsync(inputPath, outputPath, region, zoomEvents, mouseSamples, recordingDuration, options, progress, progressStart, progressEnd, exportProgress, inputStartOffsetSeconds, cancellationToken);
    }

    public async Task ExportAsync(
        string inputPath,
        string outputPath,
        ScreenRegion region,
        IReadOnlyList<ZoomEvent> zoomEvents,
        IReadOnlyList<RecordedMouseSample> mouseSamples,
        TimeSpan recordingDuration,
        ExportOptions options,
        IProgress<string>? progress = null,
        double progressStart = 0,
        double progressEnd = 100,
        IProgress<ExportProgress>? exportProgress = null,
        double inputStartOffsetSeconds = 0,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);

        zoomEvents = options.EnableClickZoom ? zoomEvents : [];
        var clicks = zoomEvents.Select(zoomEvent => zoomEvent.ToRecordedClick()).ToList();
        var segments = BuildSegments(zoomEvents, recordingDuration.TotalSeconds, options);
        if (segments.Count == 0)
        {
            throw new InvalidOperationException("录制时长太短，没有可导出的内容。");
        }

        var tempDirectory = Path.Combine(Path.GetTempPath(), "DesktopZoomRecorderExport", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);

        try
        {
            progress?.Report($"开始处理 {segments.Count} 个片段。");
            exportProgress?.Report(new ExportProgress($"开始处理 {segments.Count} 个片段", progressStart));
            var segmentFiles = new List<string>(segments.Count);
            for (var i = 0; i < segments.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var segment = segments[i];
                var segmentPath = Path.Combine(tempDirectory, $"segment-{i:D3}.mp4");
                var subtitlePath = Path.Combine(tempDirectory, $"segment-{i:D3}.ass");
                var cursorCommandPath = Path.Combine(tempDirectory, $"segment-{i:D3}-cursor.cmd");
                var viewportCommandPath = Path.Combine(tempDirectory, $"segment-{i:D3}-viewport.cmd");
                var viewportFrames = BuildViewportFrames(region, segment, options, mouseSamples, recordingDuration.TotalSeconds);
                var message = segment.IsZoom
                    ? $"渲染放大片段 {i + 1}/{segments.Count}"
                    : $"渲染普通片段 {i + 1}/{segments.Count}";
                progress?.Report(message);
                exportProgress?.Report(new ExportProgress(message, Lerp(progressStart, progressEnd, (i / (double)Math.Max(1, segments.Count)) * 0.82)));

                WriteViewportCommandFile(viewportCommandPath, viewportFrames);
                WriteSubtitleFile(subtitlePath, region, segment, viewportFrames, clicks, options);
                WriteCursorCommandFile(cursorCommandPath, region, segment, viewportFrames, options, mouseSamples, recordingDuration.TotalSeconds);
                await RenderSegmentAsync(inputPath, segmentPath, region, segment, viewportFrames, subtitlePath, cursorCommandPath, viewportCommandPath, options, inputStartOffsetSeconds, cancellationToken);
                segmentFiles.Add(segmentPath);
            }

            var finalVideoPath = Path.Combine(tempDirectory, "final-video.mp4");
            if (segmentFiles.Count == 1)
            {
                File.Copy(segmentFiles[0], finalVideoPath, true);
            }
            else
            {
                var concatListPath = Path.Combine(tempDirectory, "segments.txt");
                await File.WriteAllLinesAsync(concatListPath, segmentFiles.Select(path => $"file '{path.Replace("'", "''")}'"), cancellationToken);
                progress?.Report("合并片段...");
                exportProgress?.Report(new ExportProgress("合并片段...", Lerp(progressStart, progressEnd, 0.85)));
                await RunFfmpegAsync(
                    null,
                    cancellationToken,
                    "-y",
                    "-f", "concat",
                    "-safe", "0",
                    "-i", concatListPath,
                    "-c", "copy",
                    "-movflags", "+faststart",
                    finalVideoPath);
            }

            await AddMixedAudioAsync(finalVideoPath, outputPath, clicks, options.AudioTracks ?? [], recordingDuration.TotalSeconds, tempDirectory, progress, exportProgress, Lerp(progressStart, progressEnd, 0.92), progressEnd, cancellationToken);
            exportProgress?.Report(new ExportProgress("视频处理完成", progressEnd));
        }
        finally
        {
            try
            {
                Directory.Delete(tempDirectory, true);
            }
            catch
            {
            }
        }
    }

    private static List<TimelineSegment> BuildSegments(IReadOnlyList<ZoomEvent> zoomEvents, double totalSeconds, ExportOptions options)
    {
        var segments = new List<TimelineSegment>();
        var orderedEvents = CoalesceZoomEvents(zoomEvents
            .Where(zoomEvent => zoomEvent.Timestamp.TotalSeconds >= 0 && zoomEvent.Timestamp.TotalSeconds < totalSeconds)
            .OrderBy(zoomEvent => zoomEvent.Timestamp)
            .ToList());

        var cursor = 0.0;
        for (var i = 0; i < orderedEvents.Count; i++)
        {
            var zoomEvent = orderedEvents[i];
            var click = zoomEvent.ToRecordedClick();
            var clickTime = zoomEvent.Timestamp.TotalSeconds;
            var leadSeconds = Math.Max(0, zoomEvent.LeadSeconds);
            var durationSeconds = Math.Max(0.08, zoomEvent.DurationSeconds);
            var rawZoomStart = Math.Max(0, clickTime - leadSeconds);
            var rawZoomEnd = Math.Min(totalSeconds, clickTime + durationSeconds);
            var connectedToPrevious = i > 0 &&
                                      rawZoomStart <= orderedEvents[i - 1].Timestamp.TotalSeconds + Math.Max(0.08, orderedEvents[i - 1].DurationSeconds) + 0.001;
            var connectedToNext = i + 1 < orderedEvents.Count &&
                                  orderedEvents[i + 1].Timestamp.TotalSeconds - Math.Max(0, orderedEvents[i + 1].LeadSeconds) <= rawZoomEnd + 0.001;
            var zoomStart = Math.Max(cursor, rawZoomStart);
            if (zoomStart > cursor)
            {
                segments.Add(new TimelineSegment(cursor, zoomStart, null));
            }

            var zoomEnd = rawZoomEnd;
            if (i + 1 < orderedEvents.Count)
            {
                zoomEnd = Math.Min(zoomEnd, orderedEvents[i + 1].Timestamp.TotalSeconds - Math.Max(0, orderedEvents[i + 1].LeadSeconds));
            }

            if (zoomEnd > zoomStart)
            {
                AddZoomSegments(segments, zoomStart, zoomEnd, clickTime, click, options, !connectedToPrevious, !connectedToNext);
                cursor = zoomEnd;
            }
        }

        if (cursor < totalSeconds)
        {
            segments.Add(new TimelineSegment(cursor, totalSeconds, null));
        }

        return segments.Where(segment => segment.DurationSeconds >= 0.08).ToList();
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

        var first = cluster[0];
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

    private static void AddZoomSegments(
        List<TimelineSegment> segments,
        double zoomStart,
        double zoomEnd,
        double clickTime,
        RecordedClick click,
        ExportOptions options,
        bool rampInFromNormal,
        bool rampOutToNormal)
    {
        var fullZoom = Math.Max(1.0, options.ZoomFactor);
        var smoothSeconds = Math.Max(0.0, options.ZoomSmoothSeconds);
        if (smoothSeconds <= 0.01 || fullZoom <= 1.001)
        {
            segments.Add(new TimelineSegment(zoomStart, zoomEnd, click, fullZoom));
            return;
        }

        var rampInEnd = rampInFromNormal ? Math.Min(clickTime, zoomStart + smoothSeconds) : zoomStart;
        var rampOutStart = rampOutToNormal ? Math.Max(clickTime, zoomEnd - smoothSeconds) : zoomEnd;
        if (rampInFromNormal)
        {
            AddSmoothZoomRange(segments, zoomStart, rampInEnd, zoomStart, rampInEnd, click, 1.0, fullZoom);
        }

        var holdStart = Math.Max(zoomStart, rampInEnd);
        var holdEnd = Math.Min(zoomEnd, rampOutStart);
        if (holdEnd > holdStart)
        {
            segments.Add(new TimelineSegment(holdStart, holdEnd, click, fullZoom));
        }

        if (rampOutToNormal)
        {
            AddSmoothZoomRange(segments, rampOutStart, zoomEnd, rampOutStart, zoomEnd, click, fullZoom, 1.0);
        }
    }

    private static void AddSmoothZoomRange(
        List<TimelineSegment> segments,
        double start,
        double end,
        double rampStart,
        double rampEnd,
        RecordedClick click,
        double fromZoom,
        double toZoom)
    {
        if (end <= start)
        {
            return;
        }

        const double stepSeconds = 0.12;
        var cursor = start;
        while (cursor < end)
        {
            var next = Math.Min(end, cursor + stepSeconds);
            var mid = (cursor + next) / 2.0;
            var progress = rampEnd > rampStart ? (mid - rampStart) / (rampEnd - rampStart) : 1.0;
            var factor = Lerp(fromZoom, toZoom, SmoothStep(progress));
            segments.Add(new TimelineSegment(cursor, next, click, factor));
            cursor = next;
        }
    }

    private static double CalculateSmoothZoomFactor(
        double time,
        double zoomStart,
        double zoomEnd,
        double clickTime,
        double fullZoom,
        double smoothSeconds)
    {
        var rampInStart = zoomStart;
        var rampInEnd = Math.Min(clickTime, zoomStart + smoothSeconds);
        var rampOutStart = Math.Max(clickTime, zoomEnd - smoothSeconds);
        var rampOutEnd = zoomEnd;

        if (rampInEnd > rampInStart && time < rampInEnd)
        {
            return Lerp(1.0, fullZoom, SmoothStep((time - rampInStart) / (rampInEnd - rampInStart)));
        }

        if (rampOutEnd > rampOutStart && time > rampOutStart)
        {
            return Lerp(fullZoom, 1.0, SmoothStep((time - rampOutStart) / (rampOutEnd - rampOutStart)));
        }

        return fullZoom;
    }

    private static double SmoothStep(double value)
    {
        var t = Math.Clamp(value, 0.0, 1.0);
        return t * t * (3.0 - 2.0 * t);
    }

    private static double Lerp(double start, double end, double amount)
    {
        return start + ((end - start) * amount);
    }

    private static async Task RenderSegmentAsync(
        string inputPath,
        string outputPath,
        ScreenRegion region,
        TimelineSegment segment,
        IReadOnlyList<ViewportFrame> viewportFrames,
        string subtitlePath,
        string cursorCommandPath,
        string viewportCommandPath,
        ExportOptions options,
        double inputStartOffsetSeconds,
        CancellationToken cancellationToken)
    {
        var duration = segment.DurationSeconds.ToString("0.###", CultureInfo.InvariantCulture);
        var start = (segment.StartSeconds + inputStartOffsetSeconds).ToString("0.###", CultureInfo.InvariantCulture);
        var viewport = GetInitialViewport(region, viewportFrames);
        var hasViewportCrop = viewport.RequiresCrop;
        var hasDynamicViewport = hasViewportCrop && File.Exists(viewportCommandPath);

        var args = new List<string>
        {
            "-y",
            "-ss", start,
            "-t", duration,
            "-i", inputPath
        };
        if (options.OverlayCursor)
        {
            args.Add("-loop");
            args.Add("1");
            args.Add("-i");
            args.Add(options.CursorIcon.ImagePath);
        }

        var cursorOverlay = options.OverlayCursor ? BuildCursorOverlayFilter(cursorCommandPath) : string.Empty;
        var videoSource = "0:v";
        var filterChain = new List<string>();
        var outputFrame = GetOutputFrame(region, options.AspectRatio);

        if (hasDynamicViewport)
        {
            filterChain.Add($"[{videoSource}]sendcmd=f='{EscapeFilterPath(Path.GetFileName(viewportCommandPath))}'[viewportcmd]");
            videoSource = "viewportcmd";
        }

        if (hasViewportCrop)
        {
            filterChain.Add($"[{videoSource}]crop@viewport={viewport.CropWidth}:{viewport.CropHeight}:{viewport.CropX}:{viewport.CropY},scale={region.Width}:{region.Height}:flags=lanczos[base]");
            videoSource = "base";
        }

        if (outputFrame.Width != region.Width || outputFrame.Height != region.Height)
        {
            var padLeft = Math.Max(0, outputFrame.Left);
            var padTop = Math.Max(0, outputFrame.Top);
            filterChain.Add($"[{videoSource}]pad={outputFrame.Width}:{outputFrame.Height}:{padLeft}:{padTop}:color=black[aspect]");
            videoSource = "aspect";
        }

        if (!string.IsNullOrWhiteSpace(cursorOverlay))
        {
            filterChain.Add($"[{videoSource}]sendcmd=f='{EscapeFilterPath(Path.GetFileName(cursorCommandPath))}'[cursorcmd]");
            var cursorSource = "1:v";
            var cursorScale = Math.Clamp(options.CursorScale, 0.5, 3.0);
            if (Math.Abs(cursorScale - 1.0) > 0.001)
            {
                filterChain.Add($"[1:v]scale=iw*{FormatCommandNumber(cursorScale)}:ih*{FormatCommandNumber(cursorScale)}:flags=lanczos[cursorimg]");
                cursorSource = "cursorimg";
            }

            filterChain.Add($"[cursorcmd][{cursorSource}]{cursorOverlay}[cursor]");
            videoSource = "cursor";
        }

        if (File.Exists(subtitlePath))
        {
            filterChain.Add($"[{videoSource}]subtitles={EscapeFilterPath(Path.GetFileName(subtitlePath))}[vout]");
            videoSource = "vout";
        }

        if (filterChain.Count > 0)
        {
            args.Add("-filter_complex");
            args.Add(string.Join(";", filterChain));
            args.Add("-map");
            args.Add($"[{videoSource}]");
        }
        else
        {
            args.Add("-map");
            args.Add("0:v:0");
        }

        args.Add("-map");
        args.Add("0:a?");
        args.Add("-c:v");
        args.Add("libx264");
        args.Add("-c:a");
        args.Add("aac");
        args.Add("-b:a");
        args.Add("160k");
        args.Add("-preset");
        args.Add("veryfast");
        args.Add("-crf");
        args.Add("18");
        args.Add("-pix_fmt");
        args.Add("yuv420p");
        args.Add("-movflags");
        args.Add("+faststart");
        args.Add("-shortest");
        args.Add(outputPath);

        await RunFfmpegAsync(Path.GetDirectoryName(subtitlePath), cancellationToken, args.ToArray());
    }

    private static string BuildCursorOverlayFilter(string cursorCommandPath)
    {
        return File.Exists(cursorCommandPath)
            ? "overlay@cursor=x=-10000:y=-10000:eval=init:eof_action=pass"
            : string.Empty;
    }

    private static void WriteViewportCommandFile(string viewportCommandPath, IReadOnlyList<ViewportFrame> viewportFrames)
    {
        if (viewportFrames.Count <= 1 || viewportFrames.All(frame => !frame.Viewport.RequiresCrop))
        {
            if (File.Exists(viewportCommandPath))
            {
                File.Delete(viewportCommandPath);
            }

            return;
        }

        var builder = new StringBuilder();
        foreach (var frame in viewportFrames)
        {
            builder.AppendLine($"{FormatCommandTime(frame.StartSeconds)} crop@viewport x {frame.Viewport.CropX}, crop@viewport y {frame.Viewport.CropY};");
        }

        File.WriteAllText(viewportCommandPath, builder.ToString(), new UTF8Encoding(false));
    }

    private static List<ViewportFrame> BuildViewportFrames(
        ScreenRegion region,
        TimelineSegment segment,
        ExportOptions options,
        IReadOnlyList<RecordedMouseSample> mouseSamples,
        double totalDurationSeconds)
    {
        if (segment.Click is not null)
        {
            return [new ViewportFrame(0.0, segment.DurationSeconds, SegmentViewport.Create(region, segment.Click, segment.ZoomFactor))];
        }

        if (!options.EnableMouseFollow || options.MouseFollowZoomFactor <= 1.001 || mouseSamples.Count == 0)
        {
            return [new ViewportFrame(0.0, segment.DurationSeconds, SegmentViewport.Create(region, null, 1.0))];
        }

        var ordered = mouseSamples.OrderBy(sample => sample.Timestamp).ToList();
        var stepSeconds = 1.0 / Math.Clamp(options.Fps, 5, 120);
        var smoothing = Math.Clamp(options.MouseFollowSmoothSeconds, 0.0, 3.0);
        var alpha = smoothing <= 0.001
            ? 1.0
            : Math.Clamp(stepSeconds / (smoothing + stepSeconds), 0.005, 1.0);
        var frames = new List<ViewportFrame>();
        double? smoothedX = null;
        double? smoothedY = null;
        var sampleIndex = 0;

        for (var relativeTime = 0.0; relativeTime < segment.DurationSeconds; relativeTime += stepSeconds)
        {
            var absoluteTime = segment.StartSeconds + relativeTime;
            var nextRelativeTime = Math.Min(segment.DurationSeconds, relativeTime + stepSeconds);
            SegmentViewport viewport;
            if (TryGetMousePositionAt(ordered, absoluteTime, totalDurationSeconds, ref sampleIndex, out var mouseX, out var mouseY))
            {
                smoothedX = smoothedX is null ? mouseX : Lerp(smoothedX.Value, mouseX, alpha);
                smoothedY = smoothedY is null ? mouseY : Lerp(smoothedY.Value, mouseY, alpha);
                viewport = SegmentViewport.Create(region, smoothedX.Value, smoothedY.Value, options.MouseFollowZoomFactor);
            }
            else if (smoothedX is not null && smoothedY is not null)
            {
                viewport = SegmentViewport.Create(region, smoothedX.Value, smoothedY.Value, options.MouseFollowZoomFactor);
            }
            else
            {
                viewport = SegmentViewport.Create(region, region.Width / 2.0, region.Height / 2.0, options.MouseFollowZoomFactor);
            }

            AddViewportFrame(frames, new ViewportFrame(relativeTime, nextRelativeTime, viewport));
        }

        if (frames.Count == 0)
        {
            frames.Add(new ViewportFrame(0.0, segment.DurationSeconds, SegmentViewport.Create(region, null, 1.0)));
        }

        return frames;
    }

    private static void AddViewportFrame(List<ViewportFrame> frames, ViewportFrame frame)
    {
        if (frames.Count > 0 &&
            Math.Abs(frames[^1].EndSeconds - frame.StartSeconds) < 0.001 &&
            frames[^1].Viewport.Equals(frame.Viewport))
        {
            frames[^1] = frames[^1] with { EndSeconds = frame.EndSeconds };
            return;
        }

        frames.Add(frame);
    }

    private static bool TryGetMousePositionAt(
        IReadOnlyList<RecordedMouseSample> ordered,
        double timeSeconds,
        double totalDurationSeconds,
        ref int sampleIndex,
        out double x,
        out double y)
    {
        x = 0;
        y = 0;
        if (ordered.Count == 0)
        {
            return false;
        }

        while (sampleIndex + 1 < ordered.Count && ordered[sampleIndex + 1].Timestamp.TotalSeconds <= timeSeconds)
        {
            sampleIndex++;
        }

        var previous = ordered[sampleIndex].Timestamp.TotalSeconds <= timeSeconds || sampleIndex == 0
            ? ordered[sampleIndex]
            : (RecordedMouseSample?)null;
        var next = sampleIndex + 1 < ordered.Count
            ? ordered[sampleIndex + 1]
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
            return timeSeconds - previous.Value.Timestamp.TotalSeconds <= Math.Max(0.25, totalDurationSeconds);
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

    private static SegmentViewport GetInitialViewport(ScreenRegion region, IReadOnlyList<ViewportFrame> viewportFrames)
    {
        return viewportFrames.Count > 0
            ? viewportFrames[0].Viewport
            : SegmentViewport.Create(region, null, 1.0);
    }

    private static SegmentViewport GetViewportAt(IReadOnlyList<ViewportFrame> viewportFrames, double relativeSeconds)
    {
        if (viewportFrames.Count == 0)
        {
            return default;
        }

        foreach (var frame in viewportFrames)
        {
            if (relativeSeconds >= frame.StartSeconds && relativeSeconds <= frame.EndSeconds + 0.001)
            {
                return frame.Viewport;
            }
        }

        return viewportFrames[^1].Viewport;
    }

    private static async Task AddMixedAudioAsync(
        string videoPath,
        string outputPath,
        IReadOnlyList<RecordedClick> clicks,
        IReadOnlyList<AudioTrack> audioTracks,
        double totalSeconds,
        string tempDirectory,
        IProgress<string>? progress,
        IProgress<ExportProgress>? exportProgress,
        double progressStart,
        double progressEnd,
        CancellationToken cancellationToken)
    {
        var validClicks = clicks
            .Where(click => click.Timestamp.TotalSeconds >= 0 && click.Timestamp.TotalSeconds <= totalSeconds)
            .OrderBy(click => click.Timestamp)
            .ToList();
        var validAudioTracks = audioTracks.Where(track => File.Exists(track.Path) && track.Volume > 0.001).ToList();
        if (validClicks.Count == 0 && validAudioTracks.Count == 0)
        {
            File.Copy(videoPath, outputPath, true);
            exportProgress?.Report(new ExportProgress("复制最终视频", progressEnd));
            return;
        }

        var outputDuration = Math.Max(0.05, totalSeconds).ToString("0.###", CultureInfo.InvariantCulture);
        var args = new List<string> { "-y", "-i", videoPath };
        var inputIndex = 1;
        var audioLabels = new List<string>();
        if (await HasAudioStreamAsync(videoPath, cancellationToken))
        {
            audioLabels.Add("[0:a:0]");
        }

        if (validClicks.Count > 0)
        {
            var clickAudioPath = Path.Combine(tempDirectory, "clicks.wav");
            WriteClickSoundTrack(clickAudioPath, validClicks, totalSeconds);
            args.Add("-i");
            args.Add(clickAudioPath);
            audioLabels.Add($"[{inputIndex}:a:0]");
            inputIndex++;
        }

        var filters = new List<string>();
        foreach (var track in validAudioTracks)
        {
            args.Add("-i");
            args.Add(track.Path);
            var delayMs = Math.Max(0, (int)Math.Round(track.StartSeconds * 1000));
            var volume = Math.Clamp(track.Volume, 0.0, 3.0).ToString("0.###", CultureInfo.InvariantCulture);
            var label = $"a{inputIndex}";
            filters.Add($"[{inputIndex}:a:0]adelay={delayMs}:all=1,volume={volume},apad,atrim=0:{outputDuration}[{label}]");
            audioLabels.Add($"[{label}]");
            inputIndex++;
        }

        var audioOutput = audioLabels.Count == 1 ? audioLabels[0] : "[aout]";
        if (audioLabels.Count > 1)
        {
            filters.Add($"{string.Concat(audioLabels)}amix=inputs={audioLabels.Count}:duration=longest:dropout_transition=0[aout]");
        }

        if (filters.Count > 0)
        {
            args.Add("-filter_complex");
            args.Add(string.Join(";", filters));
        }

        progress?.Report("混入音频轨道...");
        exportProgress?.Report(new ExportProgress("混入音频轨道...", progressStart));
        args.AddRange(["-map", "0:v:0", "-map", audioOutput, "-t", outputDuration, "-c:v", "copy", "-c:a", "aac", "-b:a", "160k", "-movflags", "+faststart", outputPath]);
        await RunFfmpegAsync(null, cancellationToken, args.ToArray());
    }

    private static async Task<bool> HasAudioStreamAsync(string videoPath, CancellationToken cancellationToken)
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
            return false;
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        var output = $"{await stdoutTask}\n{await stderrTask}";
        return output.Contains("Audio:", StringComparison.OrdinalIgnoreCase);
    }

    private static void WriteClickSoundTrack(string path, IReadOnlyList<RecordedClick> clicks, double totalSeconds)
    {
        const int sampleRate = 48000;
        var totalSamples = Math.Max(1, (int)Math.Ceiling((totalSeconds + 0.25) * sampleRate));
        var samples = new double[totalSamples];

        foreach (var click in clicks)
        {
            var startSample = Math.Clamp((int)Math.Round(click.Timestamp.TotalSeconds * sampleRate), 0, totalSamples - 1);
            var clickSamples = Math.Min((int)(0.08 * sampleRate), totalSamples - startSample);
            for (var i = 0; i < clickSamples; i++)
            {
                var t = i / (double)sampleRate;
                var envelope = Math.Exp(-t * 42.0);
                var value = ((Math.Sin(2.0 * Math.PI * 1800.0 * t) * 0.75) +
                             (Math.Sin(2.0 * Math.PI * 3200.0 * t) * 0.25)) * envelope * 0.55;
                samples[startSample + i] = Math.Clamp(samples[startSample + i] + value, -1.0, 1.0);
            }
        }

        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream, Encoding.ASCII);
        var dataLength = totalSamples * sizeof(short);
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + dataLength);
        writer.Write(Encoding.ASCII.GetBytes("WAVE"));
        writer.Write(Encoding.ASCII.GetBytes("fmt "));
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(sampleRate);
        writer.Write(sampleRate * sizeof(short));
        writer.Write((short)sizeof(short));
        writer.Write((short)16);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(dataLength);

        foreach (var sample in samples)
        {
            writer.Write((short)Math.Round(Math.Clamp(sample, -1.0, 1.0) * short.MaxValue));
        }
    }

    private static void WriteCursorCommandFile(
        string cursorCommandPath,
        ScreenRegion region,
        TimelineSegment segment,
        IReadOnlyList<ViewportFrame> viewportFrames,
        ExportOptions options,
        IReadOnlyList<RecordedMouseSample> mouseSamples,
        double totalDurationSeconds)
    {
        if (!options.OverlayCursor)
        {
            if (File.Exists(cursorCommandPath))
            {
                File.Delete(cursorCommandPath);
            }

            return;
        }

        var outputFrame = GetOutputFrame(region, options.AspectRatio);
        var cursorFrames = BuildCursorFrames(segment, viewportFrames, outputFrame, options, mouseSamples, totalDurationSeconds);
        if (cursorFrames.Count == 0)
        {
            if (File.Exists(cursorCommandPath))
            {
                File.Delete(cursorCommandPath);
            }

            return;
        }

        var builder = new StringBuilder();
        for (var i = 0; i < cursorFrames.Count; i++)
        {
            var frame = cursorFrames[i];
            builder.AppendLine($"{FormatCommandTime(frame.StartSeconds)} overlay@cursor x {FormatCommandNumber(frame.X)}, overlay@cursor y {FormatCommandNumber(frame.Y)};");

            var nextStartsImmediately = i + 1 < cursorFrames.Count && cursorFrames[i + 1].StartSeconds <= frame.EndSeconds + 0.02;
            if (!nextStartsImmediately)
            {
                builder.AppendLine($"{FormatCommandTime(frame.EndSeconds)} overlay@cursor x -10000, overlay@cursor y -10000;");
            }
        }

        File.WriteAllText(cursorCommandPath, builder.ToString(), new UTF8Encoding(false));
    }

    private static List<CursorFrame> BuildCursorFrames(
        TimelineSegment segment,
        IReadOnlyList<ViewportFrame> viewportFrames,
        ScreenRegion outputFrame,
        ExportOptions options,
        IReadOnlyList<RecordedMouseSample> mouseSamples,
        double totalDurationSeconds)
    {
        var ordered = mouseSamples.OrderBy(sample => sample.Timestamp).ToList();
        var frames = new List<CursorFrame>();
        var stepSeconds = 1.0 / Math.Clamp(options.Fps, 5, 120);
        var sampleIndex = 0;
        var cursorScale = Math.Clamp(options.CursorScale, 0.5, 3.0);
        var hotspotX = options.CursorIcon.HotspotX * cursorScale;
        var hotspotY = options.CursorIcon.HotspotY * cursorScale;

        for (var relativeTime = 0.0; relativeTime < segment.DurationSeconds; relativeTime += stepSeconds)
        {
            var absoluteTime = segment.StartSeconds + relativeTime;
            var nextRelativeTime = Math.Min(segment.DurationSeconds, relativeTime + stepSeconds);
            if (!TryGetMousePositionAt(ordered, absoluteTime, totalDurationSeconds, ref sampleIndex, out var mouseX, out var mouseY))
            {
                continue;
            }

            var viewport = GetViewportAt(viewportFrames, relativeTime);
            if (!viewport.TryTransform(mouseX, mouseY, out var mappedX, out var mappedY))
            {
                continue;
            }

            var outputX = mappedX + outputFrame.Left;
            var outputY = mappedY + outputFrame.Top;
            if (outputX < 0 || outputX >= outputFrame.Width ||
                outputY < 0 || outputY >= outputFrame.Height)
            {
                continue;
            }

            var frame = new CursorFrame(
                relativeTime,
                nextRelativeTime,
                outputX - hotspotX,
                outputY - hotspotY);
            if (frames.Count > 0 &&
                Math.Abs(frames[^1].EndSeconds - frame.StartSeconds) < 0.001 &&
                Math.Abs(frames[^1].X - frame.X) < 0.001 &&
                Math.Abs(frames[^1].Y - frame.Y) < 0.001)
            {
                frames[^1] = frames[^1] with { EndSeconds = frame.EndSeconds };
                continue;
            }

            frames.Add(frame);
        }

        return frames;
    }

    private static void WriteSubtitleFile(
        string subtitlePath,
        ScreenRegion region,
        TimelineSegment segment,
        IReadOnlyList<ViewportFrame> viewportFrames,
        IReadOnlyList<RecordedClick> clicks,
        ExportOptions options)
    {
        var clickEffectStyle = options.ClickEffectStyle;
        if (clickEffectStyle == ClickEffectStyle.None)
        {
            if (File.Exists(subtitlePath))
            {
                File.Delete(subtitlePath);
            }

            return;
        }

        var outputFrame = GetOutputFrame(region, options.AspectRatio);
        var events = BuildClickEvents(segment, viewportFrames, outputFrame, clicks, clickEffectStyle).ToList();

        if (events.Count == 0)
        {
            if (File.Exists(subtitlePath))
            {
                File.Delete(subtitlePath);
            }

            return;
        }

        var builder = new StringBuilder();
        builder.AppendLine("[Script Info]");
        builder.AppendLine("ScriptType: v4.00+");
        builder.AppendLine($"PlayResX: {outputFrame.Width}");
        builder.AppendLine($"PlayResY: {outputFrame.Height}");
        builder.AppendLine("ScaledBorderAndShadow: yes");
        builder.AppendLine("WrapStyle: 0");
        builder.AppendLine();
        builder.AppendLine("[V4+ Styles]");
        builder.AppendLine("Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding");
        builder.AppendLine("Style: Default,Segoe UI,24,&H00FFFFFF,&H000000FF,&H00121B24,&H00000000,0,0,0,0,100,100,0,0,1,2,0,7,0,0,0,1");
        builder.AppendLine();
        builder.AppendLine("[Events]");
        builder.AppendLine("Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text");

        foreach (var line in events)
        {
            builder.AppendLine(line);
        }

        File.WriteAllText(subtitlePath, builder.ToString(), Encoding.UTF8);
    }

    private static IEnumerable<string> BuildClickEvents(
        TimelineSegment segment,
        IReadOnlyList<ViewportFrame> viewportFrames,
        ScreenRegion outputFrame,
        IReadOnlyList<RecordedClick> clicks,
        ClickEffectStyle clickEffectStyle)
    {
        const string flashStarPath = "m 0 -16 l 4 -4 l 16 0 l 4 4 l 0 16 l -4 4 l -16 0 l -4 -4";
        const string emberPath = "m 0 -4 b 2 -4 4 -2 4 0 b 4 2 2 4 0 4 b -2 4 -4 2 -4 0 b -4 -2 -2 -4 0 -4";
        var palette = new[]
        {
            "3D5BFF",
            "5AD7FF",
            "96FF6B",
            "FFE755",
            "E562FF",
            "FF7B9D"
        };
        var bubbles = new (double Angle, double Scale, double Delay)[]
        {
            (-96, 0.95, 0.00),
            (-38, 0.86, 0.00),
            (17, 1.04, 0.00),
            (83, 0.88, 0.00),
            (151, 0.96, 0.00),
            (232, 0.82, 0.00),
            (-68, 0.78, 0.24),
            (-12, 0.74, 0.28),
            (48, 0.80, 0.22),
            (119, 0.72, 0.30),
            (184, 0.78, 0.26),
            (264, 0.70, 0.32)
        };
        var particleRadii = new[]
        {
            58,
            66,
            54,
            63,
            56,
            67,
            51,
            61,
            57,
            65,
            52,
            60
        };

        foreach (var click in clicks)
        {
            var time = click.Timestamp.TotalSeconds;
            if (time < segment.StartSeconds || time > segment.EndSeconds)
            {
                continue;
            }

            var viewport = GetViewportAt(viewportFrames, time - segment.StartSeconds);
            if (!viewport.TryTransform(click.X, click.Y, out var mappedX, out var mappedY))
            {
                continue;
            }

            var outputX = mappedX + outputFrame.Left;
            var outputY = mappedY + outputFrame.Top;
            if (outputX < 0 || outputX >= outputFrame.Width ||
                outputY < 0 || outputY >= outputFrame.Height)
            {
                continue;
            }

            var start = time - segment.StartSeconds;
            var ringEnd = Math.Min(segment.DurationSeconds, start + 0.65);
            var pulseEnd = Math.Min(segment.DurationSeconds, start + 0.35);
            var x = (int)Math.Round(outputX);
            var y = (int)Math.Round(outputY);

            var flashText =
                $"{{\\an5\\pos({x},{y})\\p1\\bord0\\blur2\\1c&HFFFFFF&\\1a&H22&\\fscx80\\fscy80\\t(0,260,\\fscx250\\fscy250\\1a&HFF&)}}{flashStarPath}";
            yield return $"Dialogue: 5,{FormatAssTime(start)},{FormatAssTime(pulseEnd)},Default,,0,0,0,,{flashText}";

            if (clickEffectStyle == ClickEffectStyle.Pulse)
            {
                continue;
            }

            if (clickEffectStyle == ClickEffectStyle.Ring)
            {
                var ringOnlyText =
                    $"{{\\an5\\pos({x},{y})\\p1\\1a&HFF&\\bord4\\blur1.5\\3c&H5AF0FF&\\3a&H00&\\fscx100\\fscy100\\t(0,650,\\fscx310\\fscy310\\3a&HFF&)}}{flashStarPath}";
                yield return $"Dialogue: 9,{FormatAssTime(start)},{FormatAssTime(ringEnd)},Default,,0,0,0,,{ringOnlyText}";
                continue;
            }

            var starText =
                $"{{\\an5\\pos({x - 32},{y - 26})\\p1\\bord3\\blur0.8\\1a&HFF&\\3c&H6DE6FF&\\3a&H08&\\fscx132\\fscy132\\fad(0,450)\\t(260,620,\\3c&HFFFFFF&\\blur1.3)\\t(0,500,\\fscx150\\fscy150\\3a&HAA&)}}{flashStarPath}";
            yield return $"Dialogue: 6,{FormatAssTime(start)},{FormatAssTime(ringEnd)},Default,,0,0,0,,{starText}";

            for (var i = 0; i < bubbles.Length; i++)
            {
                var bubble = bubbles[i];
                var color = palette[i % palette.Length];
                var particleStart = start + bubble.Delay;
                var particleEnd = Math.Min(segment.DurationSeconds, particleStart + 0.9);
                var angle = bubble.Angle * Math.PI / 180.0;
                var radius = particleRadii[i % particleRadii.Length];
                var endX = x + (int)Math.Round(Math.Cos(angle) * radius);
                var endY = y + (int)Math.Round(Math.Sin(angle) * radius);
                var scale = (int)Math.Round(118 * bubble.Scale);
                var particleBorder = 2;

                var bubbleText =
                    $"{{\\an5\\move({x},{y},{endX},{endY})\\p1\\1a&HFF&\\bord{particleBorder}\\blur0.6\\3c&H{color}&\\3a&H08&\\fad(0,280)\\fscx{scale}\\fscy{scale}\\t(260,760,\\3c&HFFFFFF&\\blur1.1)\\t(0,700,\\3a&H90&)}}{emberPath}";
                yield return $"Dialogue: 8,{FormatAssTime(particleStart)},{FormatAssTime(particleEnd)},Default,,0,0,0,,{bubbleText}";
            }

        }
    }

    private static string EscapeFilterPath(string path)
    {
        return path.Replace("\\", "\\\\").Replace(":", "\\:").Replace("'", "\\'");
    }

    private static string FormatAssTime(double totalSeconds)
    {
        var clamped = Math.Max(0, totalSeconds);
        var hours = (int)(clamped / 3600);
        var minutes = (int)((clamped % 3600) / 60);
        var seconds = (int)(clamped % 60);
        var centiseconds = (int)Math.Round((clamped - Math.Floor(clamped)) * 100);
        if (centiseconds == 100)
        {
            centiseconds = 0;
            seconds++;
        }

        if (seconds == 60)
        {
            seconds = 0;
            minutes++;
        }

        if (minutes == 60)
        {
            minutes = 0;
            hours++;
        }

        return $"{hours}:{minutes:00}:{seconds:00}.{centiseconds:00}";
    }

    private static string FormatCommandTime(double seconds)
    {
        return Math.Max(0, seconds).ToString("0.###", CultureInfo.InvariantCulture);
    }

    private static string FormatCommandNumber(double value)
    {
        return value.ToString("0.###", CultureInfo.InvariantCulture);
    }

    private static async Task RunFfmpegAsync(string? workingDirectory, CancellationToken cancellationToken, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo(FfmpegPath.Resolve())
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };
        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            startInfo.WorkingDirectory = workingDirectory;
        }

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new InvalidOperationException("无法启动 ffmpeg。");
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await WaitForProcessExitAsync(process, cancellationToken);
        await Task.WhenAll(stdoutTask, stderrTask);
        var error = stderrTask.Result;

        if (process.ExitCode != 0)
        {
            var output = stdoutTask.Result;
            var detail = string.IsNullOrWhiteSpace(error) ? output : error;
            throw new InvalidOperationException($"ffmpeg 处理失败，退出码 {process.ExitCode}: {detail}");
        }
    }

    private static async Task WaitForProcessExitAsync(Process process, CancellationToken cancellationToken)
    {
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            TryKillProcessTree(process);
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

    private static int MakeEven(int value)
    {
        return value % 2 == 0 ? value : value - 1;
    }

    private static int Clamp(int value, int min, int max)
    {
        return Math.Max(min, Math.Min(max, value));
    }

    private static int Clamp(double value, int min, int max)
    {
        return Clamp((int)Math.Round(value), min, max);
    }

    private static ScreenRegion GetOutputFrame(ScreenRegion region, VideoAspectRatio aspectRatio)
    {
        if (aspectRatio.IsOriginal)
        {
            return new ScreenRegion(0, 0, MakeEven(region.Width), MakeEven(region.Height));
        }

        var targetRatio = aspectRatio.Ratio;
        var currentRatio = region.Width / (double)region.Height;
        var width = MakeEven(region.Width);
        var height = MakeEven(region.Height);
        var left = 0;
        var top = 0;

        if (Math.Abs(currentRatio - targetRatio) < 0.001)
        {
            return new ScreenRegion(0, 0, width, height);
        }

        if (currentRatio > targetRatio)
        {
            height = MakeEven((int)Math.Round(width / targetRatio));
            top = MakeEven(Math.Max(0, (height - region.Height) / 2));
        }
        else
        {
            width = MakeEven((int)Math.Round(height * targetRatio));
            left = MakeEven(Math.Max(0, (width - region.Width) / 2));
        }

        return new ScreenRegion(left, top, width, height);
    }

    private readonly record struct CursorFrame(double StartSeconds, double EndSeconds, double X, double Y);

    private readonly record struct ViewportFrame(double StartSeconds, double EndSeconds, SegmentViewport Viewport);

    private readonly record struct SegmentViewport(int CropX, int CropY, int CropWidth, int CropHeight, int OutputWidth, int OutputHeight)
    {
        public bool RequiresCrop => CropX != 0 || CropY != 0 || CropWidth != OutputWidth || CropHeight != OutputHeight;

        public static SegmentViewport Create(ScreenRegion region, RecordedClick? click, ExportOptions options)
        {
            return Create(region, click, options.ZoomFactor);
        }

        public static SegmentViewport Create(ScreenRegion region, RecordedClick? click, double zoomFactor)
        {
            if (click is null)
            {
                return new SegmentViewport(0, 0, region.Width, region.Height, region.Width, region.Height);
            }

            var effectiveZoomFactor = zoomFactor <= 0 ? 1.0 : zoomFactor;
            var cropWidth = MakeEven(Math.Max(2, (int)Math.Round(region.Width / effectiveZoomFactor)));
            var cropHeight = MakeEven(Math.Max(2, (int)Math.Round(region.Height / effectiveZoomFactor)));
            cropWidth = Math.Min(cropWidth, MakeEven(region.Width));
            cropHeight = Math.Min(cropHeight, MakeEven(region.Height));

            var cropX = Clamp(click.Value.X - (cropWidth / 2), 0, region.Width - cropWidth);
            var cropY = Clamp(click.Value.Y - (cropHeight / 2), 0, region.Height - cropHeight);
            return new SegmentViewport(cropX, cropY, cropWidth, cropHeight, region.Width, region.Height);
        }

        public static SegmentViewport Create(ScreenRegion region, double focusX, double focusY, double zoomFactor)
        {
            var effectiveZoomFactor = zoomFactor <= 0 ? 1.0 : zoomFactor;
            var cropWidth = MakeEven(Math.Max(2, (int)Math.Round(region.Width / effectiveZoomFactor)));
            var cropHeight = MakeEven(Math.Max(2, (int)Math.Round(region.Height / effectiveZoomFactor)));
            cropWidth = Math.Min(cropWidth, MakeEven(region.Width));
            cropHeight = Math.Min(cropHeight, MakeEven(region.Height));

            var cropX = Clamp(focusX - (cropWidth / 2.0), 0, region.Width - cropWidth);
            var cropY = Clamp(focusY - (cropHeight / 2.0), 0, region.Height - cropHeight);
            return new SegmentViewport(cropX, cropY, cropWidth, cropHeight, region.Width, region.Height);
        }

        public bool TryTransform(int x, int y, out double mappedX, out double mappedY)
        {
            return TryTransform((double)x, y, out mappedX, out mappedY);
        }

        public bool TryTransform(double x, double y, out double mappedX, out double mappedY)
        {
            if (x < CropX || x >= CropX + CropWidth || y < CropY || y >= CropY + CropHeight)
            {
                mappedX = 0;
                mappedY = 0;
                return false;
            }

            mappedX = (x - CropX) * (double)OutputWidth / CropWidth;
            mappedY = (y - CropY) * (double)OutputHeight / CropHeight;
            return true;
        }
    }
}
