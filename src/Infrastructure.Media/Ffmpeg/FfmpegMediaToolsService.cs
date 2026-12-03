using System.Diagnostics;
using System.Text.Json;
using NeveMedia.Application;
using NeveMedia.Application.Ai;
using NeveMedia.Application.Media;
using NeveMedia.Domain;

namespace NeveMedia.Infrastructure.Media.Ffmpeg;

public interface IMediaDiskSpace { long FreeBytes(string path); }
public sealed class MediaDiskSpace : IMediaDiskSpace
{
    public long FreeBytes(string path) => new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace;
}

/// <summary>Background media jobs. No caller-supplied output path is ever passed to an encoder.</summary>
public sealed class FfmpegMediaToolsService : IMediaToolsService
{
    private readonly IArtifactStore store;
    private readonly IArtifactLeaseManager leases;
    private readonly JobAdmissionService admission;
    private readonly ICacheRoots roots;
    private readonly IClock clock;
    private readonly QuotaPolicy quota;
    private readonly ProcessIdentity owner;
    private readonly FfmpegTools tools;
    private readonly IProcessRunner runner;
    private readonly IMediaDiskSpace disk;
    private readonly Ffprobe probe;
    private readonly EncoderSelector encoders;
    private const string LedgerKey = "storage.jobReservations.v1";

    public FfmpegMediaToolsService(IArtifactStore store, IArtifactLeaseManager leases, JobAdmissionService admission,
        ICacheRoots roots, IClock clock, QuotaPolicy quota, ProcessIdentity owner, FfmpegTools tools,
        IProcessRunner runner, IMediaDiskSpace? disk = null)
    {
        this.store = store; this.leases = leases; this.admission = admission; this.roots = roots;
        this.clock = clock; this.quota = quota; this.owner = owner; this.tools = tools; this.runner = runner;
        this.disk = disk ?? new MediaDiskSpace(); probe = new(tools, runner); encoders = new(tools, runner);
    }

    public async Task<SizeEstimate> EstimateAsync(CompressRequest request, CancellationToken cancellationToken = default)
    {
        Validate(request);
        await using var source = await OpenSourceAsync(request.SourceArtifactId, cancellationToken);
        var info = await probe.ReadAsync(source.Artifact.Path, cancellationToken);
        long duration = MediaEncodingPolicy.Duration(info, request.StartUs, request.EndUs);
        var (w, h) = MediaEncodingPolicy.Dimensions(info, request.MaxHeight);
        long bytes = new FileInfo(source.Artifact.Path).Length;
        if (MediaEncodingPolicy.CanReuse(request, info, bytes)) return new(bytes, bytes, 0, false, null);
        BitrateBudget? budget = request.Mode == CompressMode.TargetSize
            ? MediaEncodingPolicy.Budget(request.TargetBytes!.Value, duration, MediaEncodingPolicy.AudioBps(info), w, h, info.FramesPerSecond) : null;
        long estimated = budget?.EffectiveTargetBytes ?? checked((long)decimal.Ceiling(
            (Math.Max(250_000m, w * (decimal)h * Math.Max(1m, (decimal)info.FramesPerSecond) *
                (request.Quality switch { QualityPreset.Small => .045m, QualityPreset.High => .14m, _ => .08m })) +
             MediaEncodingPolicy.AudioBps(info)) * duration / 8_000_000m * 1.03m));
        return new(estimated, bytes, bytes == 0 ? 0 : (1 - (double)estimated / bytes) * 100,
            budget?.BelowQualityFloor ?? false, info.IsHdr ? "Nguồn HDR chưa có tone mapping được kiểm thử." : budget?.Warning);
    }

    public Task<MediaJobResult> CompressAsync(CompressRequest request, IProgress<MediaJobProgress>? progress = null,
        CancellationToken cancellationToken = default) => WithSourceAsync(request.SourceArtifactId, async (source, info) =>
    {
        Validate(request);
        long duration = MediaEncodingPolicy.Duration(info, request.StartUs, request.EndUs);
        var (w, h) = MediaEncodingPolicy.Dimensions(info, request.MaxHeight);
        long bytes = new FileInfo(source.Path).Length;
        if (MediaEncodingPolicy.CanReuse(request, info, bytes)) return new(true, source.Id, source.Path, bytes, true, 0, null);
        EnsureSdr(info);
        BitrateBudget? budget = request.Mode == CompressMode.TargetSize
            ? MediaEncodingPolicy.Budget(request.TargetBytes!.Value, duration, MediaEncodingPolicy.AudioBps(info), w, h, info.FramesPerSecond) : null;
        if (budget?.BelowQualityFloor == true)
            return new(false, null, null, 0, false, 0, budget.Warning);
        return await ExecuteAsync(source, info, request.Container, false, duration, budget is null ? null : request.TargetBytes,
            progress, async context =>
            {
                string encoder = await encoders.SelectAsync(request.Codec, cancellationToken);
                long? bps = budget?.VideoBps;
                BitrateMeasurement? previousMeasurement = null;
                Candidate? best = null;
                int attempts = 0;
                string? retryError = null;
                for (int i = 0; i < (budget is null ? 1 : 3); i++)
                {
                    attempts++;
                    var argv = MediaCommandBuilder.Encode(source.Path, context.Partials[i], info, encoder,
                        request.Container, request.Quality, request.MaxHeight, bps, request.StartUs, request.EndUs);
                    Candidate candidate;
                    try
                    {
                        candidate = await context.RunAsync(argv, context.Partials[i], false, $"Đang nén · lần {attempts}");
                        ValidateEncoded(candidate.Info, info, request.Codec, request.Container, request.MaxHeight, duration);
                    }
                    catch (Exception error) when (best is not null && error is not OperationCanceledException && error is not CapacityException)
                    { retryError = $"Lần thử {attempts} lỗi: {error.Message}"; break; }
                    bool candidateMet = budget is not null && candidate.Bytes <= request.TargetBytes;
                    bool bestMet = budget is not null && best is not null && best.Bytes <= request.TargetBytes;
                    if (best is null || candidateMet && (!bestMet || candidate.Bytes > best.Bytes) ||
                        !candidateMet && !bestMet && candidate.Bytes < best.Bytes)
                    {
                        if (best is not null) DeleteOwned(best.Path);
                        best = candidate;
                    }
                    else DeleteOwned(candidate.Path);
                    if (budget is null || i == 2) break;
                    if (encoder == "hevc_nvenc")
                    {
                        if (candidate.Bytes <= request.TargetBytes && candidate.Bytes >= request.TargetBytes!.Value * .95m) break;
                        var measurement = new BitrateMeasurement(bps!.Value, candidate.Bytes);
                        long refined = MediaEncodingPolicy.RefineHevcBitrate(measurement, previousMeasurement,
                            request.TargetBytes!.Value, duration, budget.AudioBps, w, h, info.FramesPerSecond);
                        if (refined == bps.Value) break;
                        previousMeasurement = measurement;
                        bps = refined;
                    }
                    else if (candidate.Bytes > request.TargetBytes)
                        bps = MediaEncodingPolicy.RetryBitrate(bps!.Value, request.TargetBytes!.Value, candidate.Bytes, duration, budget.AudioBps);
                    else if (candidate.Bytes < request.TargetBytes!.Value * .85m)
                    {
                        long increased = MediaEncodingPolicy.UndershootBitrate(bps!.Value, budget.EffectiveTargetBytes, candidate.Bytes, w, h, info.FramesPerSecond);
                        if (increased <= bps.Value) break;
                        bps = increased;
                    }
                    else break;
                }
                bool met = budget is not null && best!.Bytes <= request.TargetBytes;
                string? errorText = budget is not null && !met
                    ? $"Chưa đạt dung lượng: {best!.Bytes} byte > {request.TargetBytes} byte sau {attempts} lần. Giữ bản tốt nhất; hãy giảm độ phân giải/FPS hoặc cắt ngắn. {retryError}" : null;
                return new(best!, attempts, met, errorText);
            }, cancellationToken);
    }, cancellationToken);

    public Task<MediaJobResult> ExportRecordingAsync(RecordingExportRequest request, IProgress<MediaJobProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!request.Gif) return CutAsync(new(request.SourceArtifactId, request.StartUs, request.EndUs, true), progress, cancellationToken);
        return WithSourceAsync(request.SourceArtifactId, async (source, info) =>
        {
            long duration = MediaEncodingPolicy.Duration(info, request.StartUs, request.EndUs);
            EnsureSdr(info);
            return await ExecuteAsync(source, info, ContainerChoice.Mp4, false, duration, null, progress, async context =>
            {
                var candidate = await context.RunAsync(MediaCommandBuilder.RecordingGif(source.Path, context.Partials[0], info,
                    request.StartUs, request.EndUs), context.Partials[0], false, "Đang xuất GIF");
                if (candidate.Info.VideoCodec != "gif" || candidate.Info.Width > 960 || candidate.Info.HasAudio ||
                    candidate.Info.FramesPerSecond > 15.1 || Math.Abs(candidate.Info.DurationUs - duration) > 250_000)
                    throw new InvalidDataException("GIF không khớp định dạng/kích thước/FPS/thời lượng yêu cầu " +
                        $"(codec {candidate.Info.VideoCodec}, rộng {candidate.Info.Width}, audio {candidate.Info.HasAudio}, " +
                        $"{candidate.Info.FramesPerSecond:0.##} fps, {candidate.Info.DurationUs / 1000} ms / yêu cầu {duration / 1000} ms).");
                return new(candidate, 1, false, null);
            }, cancellationToken, gif: true);
        }, cancellationToken);
    }

    public Task<MediaJobResult> CutAsync(CutRequest request, IProgress<MediaJobProgress>? progress = null,
        CancellationToken cancellationToken = default) => WithSourceAsync(request.SourceArtifactId, async (source, info) =>
    {
        long duration = MediaEncodingPolicy.Duration(info, request.StartUs, request.EndUs);
        EnsureSdr(info);
        // MKV preserves stream-copy codecs that are not legal in MP4.
        var container = request.Exact || info.VideoCodec is "h264" or "hevc" && info.Streams.Where(s => s.Type == "audio").All(s => s.Codec == "aac")
            ? ContainerChoice.Mp4 : ContainerChoice.Mkv;
        return await ExecuteAsync(source, info, container, false, duration, null, progress, async context =>
        {
            string stage = "Cắt chính xác";
            IReadOnlyList<string> argv;
            if (request.Exact)
            {
                string encoder = await encoders.SelectAsync(VideoCodecChoice.H264, cancellationToken);
                argv = MediaCommandBuilder.Encode(source.Path, context.Partials[0], info, encoder, container,
                    QualityPreset.High, startUs: request.StartUs, endUs: request.EndUs);
            }
            else
            {
                long? keyframe = await probe.PreviousKeyframeAsync(source.Path, request.StartUs, cancellationToken);
                stage = keyframe is { } time
                    ? $"Cắt nhanh theo keyframe · đầu giải mã khoảng {MediaEncodingPolicy.Seconds(time)}s; lệch yêu cầu {MediaEncodingPolicy.Seconds(request.StartUs - time)}s"
                    : "Cắt nhanh theo keyframe · chưa xác định điểm cắt thực; có thể lệch yêu cầu";
                progress?.Report(new(0, 0, TimeSpan.Zero, stage));
                argv = MediaCommandBuilder.FastCut(source.Path, context.Partials[0], request.StartUs, request.EndUs, container);
            }
            var candidate = await context.RunAsync(argv, context.Partials[0], false, stage);
            if (request.Exact) ValidateEncoded(candidate.Info, info, VideoCodecChoice.H264, container, null, duration);
            progress?.Report(new(.99, candidate.Info.DurationUs, TimeSpan.Zero,
                $"{stage} · thời lượng thực {MediaEncodingPolicy.Seconds(candidate.Info.DurationUs)}s"));
            return new(candidate, 1, false, null);
        }, cancellationToken);
    }, cancellationToken);

    public Task<MediaJobResult> AddSoftSubtitleAsync(SoftSubtitleRequest request, IProgress<MediaJobProgress>? progress = null,
        CancellationToken cancellationToken = default) => WithSourceAsync(request.SourceArtifactId, async (source, info) =>
    {
        if (!Enum.IsDefined(request.Container)) throw new ArgumentException("Container phụ đề không hợp lệ.");
        SubtitleMediaPolicy.ValidateLanguage(request.Language);
        bool ranged = request.StartUs.HasValue || request.EndUs.HasValue;
        long duration = MediaEncodingPolicy.Duration(info, request.StartUs, request.EndUs);
        var cues = SubtitleMediaPolicy.Prepare(request.Cues, request.Text, info.DurationUs,
            request.StartUs, request.EndUs, allowEmpty: ranged);
        if (ranged && request.Exact) EnsureSdr(info);
        return await ExecuteAsync(source, info, request.Container, false, duration, null, progress, async context =>
        {
            string input = source.Path;
            MediaProbeInfo muxSource = info;
            string? rangeWarning = null;
            if (ranged)
            {
                long start = request.StartUs ?? 0, end = request.EndUs ?? info.DurationUs;
                long actualStart = start;
                string encoder = "libx264";
                if (request.Exact) encoder = await encoders.SelectAsync(VideoCodecChoice.H264, cancellationToken);
                else
                {
                    // ffprobe frame PTS are absolute; -ss is relative to the input format start_time.
                    var originResult = await runner.RunAsync(new(tools.FfprobePath,
                        ["-v", "error", "-show_entries", "format=start_time", "-of", "json", source.Path]), cancellationToken: cancellationToken);
                    if (originResult.ExitCode != 0) throw new InvalidDataException("Không đọc được mốc nguồn; hãy chọn cắt chính xác.");
                    using var originJson = JsonDocument.Parse(originResult.StandardOutput);
                    long origin = ReadTimestamp(originJson.RootElement.GetProperty("format"), "start_time");
                    long? keyframe = await probe.PreviousKeyframeAsync(source.Path, checked(start + origin), cancellationToken);
                    if (keyframe is null || keyframe.Value - origin < 0 || keyframe.Value - origin > start)
                        throw new InvalidDataException("Không xác định được keyframe thực; hãy chọn cắt chính xác.");
                    actualStart = keyframe.Value - origin;
                }
                var segment = await context.RunAsync(MediaCommandBuilder.SoftSubtitleSegment(source.Path, context.Partials[0],
                    info, request.Container, actualStart, end, request.Exact, encoder), context.Partials[0], false,
                    request.Exact ? "Đang cắt chính xác · H.264 cân bằng" : "Đang cắt nhanh theo keyframe");
                if (request.Exact) ValidateEncoded(segment.Info, info, VideoCodecChoice.H264, request.Container, null, duration);
                else
                {
                    var expected = info.Streams.Where(s => s.Type is "video" or "audio").Select(s => (s.Type, s.Codec)).Order();
                    var actual = segment.Info.Streams.Where(s => s.Type is "video" or "audio").Select(s => (s.Type, s.Codec)).Order();
                    if (!actual.SequenceEqual(expected) || (segment.Info.Width, segment.Info.Height, segment.Info.Rotation) != (info.Width, info.Height, info.Rotation))
                        throw new InvalidDataException("Đoạn cắt nhanh không giữ nguyên video/audio nguồn.");
                }
                long offset = 0;
                if (!request.Exact)
                {
                    // make_zero shifts DTS (not necessarily PTS) to zero. Measure the first keyframe's
                    // presentation time to include B-frame reorder/audio preroll in the cue transform.
                    var frameResult = await runner.RunAsync(new(tools.FfprobePath,
                        ["-v", "error", "-select_streams", "V:0", "-skip_frame", "nokey", "-read_intervals", "%+#128",
                         "-show_frames", "-show_entries", "frame=best_effort_timestamp_time", "-of", "json", segment.Path]), cancellationToken: cancellationToken);
                    if (frameResult.ExitCode != 0) throw new InvalidDataException("Không đo được mốc cắt thực; hãy chọn cắt chính xác.");
                    using var frames = JsonDocument.Parse(frameResult.StandardOutput);
                    var times = frames.RootElement.GetProperty("frames").EnumerateArray()
                        .Select(f => ReadTimestamp(f, "best_effort_timestamp_time")).ToArray();
                    if (times.Length == 0 || times[0] < 0 || times[0] >= segment.Info.DurationUs)
                        throw new InvalidDataException("Không đo được mốc cắt thực; hãy chọn cắt chính xác.");
                    offset = times[0];
                    rangeWarning = $"Cắt nhanh: keyframe nguồn {MediaEncodingPolicy.Seconds(actualStart)} s " +
                        $"(lệch đầu {MediaEncodingPolicy.Seconds(start - actualStart)} s), bù PTS {MediaEncodingPolicy.Seconds(offset)} s; " +
                        $"thời lượng thực {MediaEncodingPolicy.Seconds(segment.Info.DurationUs)} s.";
                }
                long actualEnd = Math.Min(info.DurationUs, checked(actualStart + segment.Info.DurationUs - offset));
                cues = SubtitleMediaPolicy.Prepare(request.Cues, request.Text, info.DurationUs, actualStart,
                    request.Exact ? end : actualEnd, allowEmpty: true)
                    .Select(c => c with { StartUs = Math.Min(segment.Info.DurationUs, checked(c.StartUs + offset)),
                        EndUs = Math.Min(segment.Info.DurationUs, checked(c.EndUs + offset)) })
                    .Where(c => c.EndUs > c.StartUs).ToArray();
                if (cues.Count == 0)
                    return new(segment, 1, false, "Không có cue trong đoạn đã chọn. Xuất video không có track phụ đề. " + rangeWarning);
                input = segment.Path;
                muxSource = segment.Info;
            }
        // Exporter writes source before translation. Project the chosen lines so bilingual is translation first.
        var projected = cues.Select(c =>
        {
            var lines = SubtitleMediaPolicy.Lines(c, request.Text);
            return c with { SourceText = lines[0], TranslatedText = lines.Count == 2 ? lines[1] : null };
        }).ToArray();
            string srt = Path.Combine(context.Directory, "subtitles.srt");
            await File.WriteAllBytesAsync(srt, SubtitleExporter.ExportUtf8(projected, "srt"), cancellationToken);
            string stage = request.Container == ContainerChoice.Mp4
                ? "Đang gắn phụ đề · MP4 mov_text không hiển thị ở mọi trình phát" : "Đang gắn track phụ đề";
            string destination = context.Partials[ranged ? 1 : 0];
            var candidate = await context.RunAsync(MediaCommandBuilder.SoftSubtitle(input, destination, srt,
                request.Container, request.Language, preserveTimestamps: ranged), destination, false, stage);
            ValidateSoftSubtitle(candidate.Info, muxSource, request.Container);
            string? warning = request.Container == ContainerChoice.Mp4 ? "MP4 mov_text không hiển thị ở mọi trình phát." : null;
            return new(candidate, ranged ? 2 : 1, false, string.Join(" ", new[] { warning, rangeWarning }.Where(s => s is not null)) is { Length: > 0 } message ? message : null);
        }, cancellationToken, auxiliaryFileName: "subtitles.srt");

        static long ReadTimestamp(JsonElement element, string name)
        {
            if (!element.TryGetProperty(name, out var value) || !decimal.TryParse(value.ToString(),
                System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var seconds))
                throw new InvalidDataException("Không đọc được timestamp media; hãy chọn cắt chính xác.");
            return checked((long)decimal.Round(seconds * 1_000_000));
        }
    }, cancellationToken);

    public Task<MediaJobResult> BurnInAsync(BurnInRequest request, IProgress<MediaJobProgress>? progress = null,
        CancellationToken cancellationToken = default) => WithSourceAsync(request.SourceArtifactId, async (source, info) =>
    {
        if (!Enum.IsDefined(request.Codec) || !Enum.IsDefined(request.Container) || !Enum.IsDefined(request.Quality))
            throw new ArgumentException("Thông số xuất video phụ đề không hợp lệ.");
        SubtitleMediaPolicy.ValidateStyle(request.Style);
        long duration = MediaEncodingPolicy.Duration(info, request.StartUs, request.EndUs);
        var (width, height) = MediaEncodingPolicy.Dimensions(info, request.MaxHeight);
        var cues = SubtitleMediaPolicy.Prepare(request.Cues, request.Text, info.DurationUs, request.StartUs, request.EndUs);
        EnsureSdr(info);
        return await ExecuteAsync(source, info, request.Container, false, duration, null, progress, async context =>
        {
            await File.WriteAllBytesAsync(Path.Combine(context.Directory, "subtitles.ass"),
                SubtitleAssWriter.WriteUtf8(cues, request.Text, request.Style, width, height, duration), cancellationToken);
            string encoder = await encoders.SelectAsync(request.Codec, cancellationToken);
            string fonts = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts");
            var argv = MediaCommandBuilder.BurnIn(source.Path, context.Partials[0], info, encoder, request.Container,
                request.Quality, "subtitles.ass", fonts, request.MaxHeight, request.StartUs, request.EndUs);
            var candidate = await context.RunAsync(argv, context.Partials[0], false, "Đang render phụ đề vào video");
            ValidateEncoded(candidate.Info, info, request.Codec, request.Container, request.MaxHeight, duration);
            return new(candidate, 1, false, null);
        }, cancellationToken, auxiliaryFileName: "subtitles.ass", useWorkingDirectory: true);
    }, cancellationToken);

    public Task<MediaJobResult> ConvertAsync(ConvertRequest request, IProgress<MediaJobProgress>? progress = null,
        CancellationToken cancellationToken = default) => WithSourceAsync(request.SourceArtifactId, async (source, info) =>
    {
        if (!Enum.IsDefined(request.Codec) || !Enum.IsDefined(request.Container)) throw new ArgumentOutOfRangeException(nameof(request));
        EnsureSdr(info);
        _ = MediaEncodingPolicy.Dimensions(info, request.MaxHeight);
        return await ExecuteAsync(source, info, request.Container, false, info.DurationUs, null, progress, async context =>
        {
            string encoder = await encoders.SelectAsync(request.Codec, cancellationToken);
            var argv = MediaCommandBuilder.Encode(source.Path, context.Partials[0], info, encoder, request.Container, QualityPreset.Balanced, request.MaxHeight);
            var candidate = await context.RunAsync(argv, context.Partials[0], false, "Đang chuyển đổi");
            ValidateEncoded(candidate.Info, info, request.Codec, request.Container, request.MaxHeight, info.DurationUs);
            return new(candidate, 1, false, null);
        }, cancellationToken);
    }, cancellationToken);

    public async Task<string> SnapshotAsync(string sourceArtifactId, long positionUs, string destinationPath, CancellationToken cancellationToken = default)
    {
        string destination = Path.GetFullPath(destinationPath);
        roots.EnsureSaveDestination(destination);
        if (!string.Equals(Path.GetExtension(destination), ".png", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Đích chụp frame phải là PNG.");
        if (File.Exists(destination)) throw new IOException("File đích đã tồn tại; hãy chọn tên mới.");
        await using var source = await OpenSourceAsync(sourceArtifactId, cancellationToken);
        var info = await probe.ReadAsync(source.Artifact.Path, cancellationToken);
        if (positionUs < 0 || positionUs >= info.DurationUs) throw new ArgumentOutOfRangeException(nameof(positionUs));
        EnsureSdr(info);
        string staging = destination + "." + Guid.NewGuid().ToString("N") + ".partial";
        var result = await ExecuteAsync(source.Artifact, info, ContainerChoice.Mp4, true, 1, null, null, async context =>
        {
            var candidate = await context.RunAsync(MediaCommandBuilder.Snapshot(source.Artifact.Path, context.Partials[0], positionUs),
                context.Partials[0], true, "Đang chụp frame");
            if (candidate.Info.VideoCodec != "png") throw new InvalidDataException("Output không phải PNG.");
            return new(candidate, 1, false, null);
        }, cancellationToken, destination, staging);
        if (!result.Succeeded) throw new IOException(result.Error);
        return destination;
    }

    private async Task<MediaJobResult> WithSourceAsync(string id, Func<MediaArtifact, MediaProbeInfo, Task<MediaJobResult>> action, CancellationToken ct)
    {
        try
        {
            await using var source = await OpenSourceAsync(id, ct);
            return await action(source.Artifact, await probe.ReadAsync(source.Artifact.Path, ct));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error) when (error is IOException or ArgumentException or InvalidOperationException or JsonException or KeyNotFoundException or OverflowException)
        { return new(false, null, null, 0, false, 0, error.Message); }
    }

    private async Task<SourceLease> OpenSourceAsync(string id, CancellationToken ct)
    {
        EntityId.Validate(id);
        var source = await store.ExecuteAsync(s => Task.FromResult(s.FindArtifact(id) ?? throw new KeyNotFoundException("Không tìm thấy artifact nguồn.")), ct);
        source.EnsureReady();
        var lease = await leases.AcquireAsync(id, source.Revision, LeaseKind.Transcode, owner, cancellationToken: ct);
        return new(source, leases, owner, lease);
    }

    private async Task<MediaJobResult> ExecuteAsync(MediaArtifact source, MediaProbeInfo info, ContainerChoice container, bool snapshot,
        long duration, long? targetBytes, IProgress<MediaJobProgress>? progress, Func<JobContext, Task<WorkResult>> work,
        CancellationToken ct, string? exportPath = null, string? exportStaging = null,
        string? auxiliaryFileName = null, bool useWorkingDirectory = false, bool gif = false)
    {
        string sessionId = EntityId.New(), outputId = EntityId.New();
        string directory = Path.Combine(roots.ManagedRoots[0], "Sessions", sessionId);
        string output = Path.Combine(directory, snapshot ? "frame.png" : gif ? "recording.gif" : container == ContainerChoice.Mp4 ? "video.mp4" : "video.mkv");
        string[] partials = Enumerable.Range(1, 3).Select(i => Path.Combine(directory, $"attempt-{i}.partial")).ToArray();
        string[] auxiliary = auxiliaryFileName is null ? [] : [Path.Combine(directory, auxiliaryFileName)];
        string[] owned = [.. partials, output, .. auxiliary];
        foreach (string path in owned) roots.EnsureManagedPath(path);
        if (Directory.Exists(directory)) throw new IOException("Không tái sử dụng thư mục phiên cũ.");
        long sourceBytes = new FileInfo(source.Path).Length;
        long perAttempt = snapshot ? checked(info.DisplayWidth * (long)info.DisplayHeight * 8 + 1_048_576)
            : checked(Math.Max(4_194_304, Math.Max(sourceBytes * 2, (targetBytes ?? 0) * 2)));
        // Palette animation can exceed the source's H.264 size by orders of magnitude.
        if (gif) perAttempt = checked(Math.Max(perAttempt, (long)(Math.Min(960, info.DisplayWidth) *
            (double)info.DisplayHeight * Math.Min(1, 960d / info.DisplayWidth) * 15 * duration / 1_000_000d * 2) + 1_048_576));
        long outputReservation = checked(perAttempt * (snapshot ? 1 : 2));
        // Managed inputs are already counted in the store. External inputs get a conservative source reservation.
        long sourceReservation = source.Ownership == ArtifactOwnership.ManagedTemporary ? 0 : sourceBytes;
        var volumes = new Dictionary<string, VolumeReservation>(StringComparer.OrdinalIgnoreCase);
        void Reserve(string path, long sourceAdditional, long outputBytes)
        {
            string volume = Path.GetPathRoot(path)!;
            if (volumes.TryGetValue(volume, out var previous))
                volumes[volume] = previous with { SourceAdditionalBytes = checked(previous.SourceAdditionalBytes + sourceAdditional), OutputBytes = checked(previous.OutputBytes + outputBytes) };
            else volumes.Add(volume, new(volume, disk.FreeBytes(path), 0, sourceAdditional, outputBytes));
        }
        Reserve(source.Path, sourceReservation, 0);
        Reserve(output, 0, outputReservation);
        if (exportPath is not null) { Reserve(exportPath, 0, perAttempt); outputReservation = checked(outputReservation + perAttempt); }
        var job = new Job(EntityId.New(), snapshot ? "Snapshot" : "MediaTranscode", JobState.Queued, [source.Id], outputId,
            10, 0, false, null, owner, exportStaging is null ? owned : [.. owned, exportStaging]);
        var decision = await admission.TryAdmitAsync(job, sourceReservation, outputReservation, volumes.Values.ToArray(), ct);
        if (!decision.Accepted) return new(false, null, null, 0, false, 0, $"Không đủ dung lượng ({decision.Reason}). Hãy dọn cache hoặc tăng quota.");
        var session = new RecordingSession(sessionId, RecordingState.Finalizing, [source.Id], "media-tools", clock.UtcNow, Stopwatch.GetTimestamp(), [], outputId);
        var artifact = new MediaArtifact(outputId, 1, partials[0], ArtifactOwnership.ManagedTemporary, clock.UtcNow)
        { ParentId = source.Id, SessionId = sessionId, Kind = snapshot ? ArtifactKind.Thumbnail : ArtifactKind.Video };
        OperationLease? outputLease = null;
        bool published = false, exportCreated = false;
        int attempts = 0;
        try
        {
            await store.ExecuteAsync(async s =>
            {
                await s.AtomicAsync(() => { s.SaveSession(session); s.SaveArtifact(artifact, owned.Select(p => new ArtifactFile(outputId, p, artifact.Ownership)).ToArray()); return Task.CompletedTask; });
                return true;
            }, ct);
            outputLease = await leases.AcquireAsync(outputId, 1, LeaseKind.Finalize, owner, job.Id, ct);
            Directory.CreateDirectory(directory);
            job = job.TransitionTo(JobState.Running);
            await SaveJobAsync(job);
            var context = new JobContext(directory, partials, async (argv, path, image, stage) =>
            {
                attempts++;
                var parser = new FfmpegProgress(duration, stage, progress);
                await RunBoundedAsync(argv, path, perAttempt, outputLease, source.Id, parser.Accept, ct,
                    useWorkingDirectory ? directory : null);
                long length = new FileInfo(path).Length;
                var outputInfo = await probe.ReadAsync(path, ct);
                if (length <= 0 || outputInfo.Width < 2 || outputInfo.Height < 2 || !image && outputInfo.DurationUs <= 0)
                    throw new InvalidDataException("Output media không hợp lệ; không công bố Ready.");
                return new(path, length, outputInfo);
            });
            var completed = await work(context);
            ct.ThrowIfCancellationRequested();
            foreach (string path in auxiliary) DeleteOwned(path);
            foreach (string path in partials.Where(p => p != completed.Candidate.Path)) DeleteOwned(path);
            artifact = artifact.TransitionTo(ArtifactState.Finalizing);
            await store.ExecuteAsync(s => { s.SaveArtifact(artifact); return Task.FromResult(true); }, ct);
            roots.EnsureManagedPath(output);
            File.Move(completed.Candidate.Path, output, overwrite: false);
            if (exportPath is not null)
            {
                roots.EnsureSaveDestination(exportPath);
                Directory.CreateDirectory(Path.GetDirectoryName(exportPath)!);
                try
                {
                    await using (var input = new FileStream(output, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true))
                    await using (var destination = new FileStream(exportStaging!, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                    {
                        exportCreated = true;
                        await input.CopyToAsync(destination, ct);
                        await destination.FlushAsync(ct);
                        destination.Flush(true);
                    }
                    ct.ThrowIfCancellationRequested();
                    roots.EnsureSaveDestination(exportPath);
                    File.Move(exportStaging!, exportPath, overwrite: false);
                    exportCreated = false;
                }
                finally { if (exportCreated) File.Delete(exportStaging!); }
            }
            ct.ThrowIfCancellationRequested();
            artifact = new RetentionPolicy(clock).OnReady((artifact with
            {
                Path = output, Bytes = completed.Candidate.Bytes, DurationUs = completed.Candidate.Info.DurationUs,
                Streams = completed.Candidate.Info.Streams, IntegrityStatus = IntegrityStatus.Verified
            }).TransitionTo(ArtifactState.Ready));
            session = session.TransitionTo(RecordingState.Completed);
            job = job.TransitionTo(JobState.Succeeded) with { Progress = 1 };
            await store.ExecuteAsync(async s =>
            {
                await s.AtomicAsync(() =>
                {
                    ct.ThrowIfCancellationRequested();
                    s.SaveArtifact(artifact, [new(outputId, output, artifact.Ownership)]);
                    s.SaveSession(session); s.SaveJob(job); ReleaseReservation(s, job.Id); return Task.CompletedTask;
                });
                return true;
            });
            published = true;
            progress?.Report(new(1, completed.Candidate.Info.DurationUs, TimeSpan.Zero, "Đã xác minh và hoàn tất"));
            return new(true, outputId, output, artifact.Bytes, completed.TargetMet, completed.Attempts, completed.Error);
        }
        catch (Exception error)
        {
            // A durable commit can succeed before a manifest I/O error. Never delete a published artifact.
            var saved = await store.ExecuteAsync(s => Task.FromResult((Artifact: s.FindArtifact(outputId),
                Job: s.GetJobs().SingleOrDefault(j => j.Id == job.Id), Session: s.GetSessions().SingleOrDefault(x => x.Id == sessionId))));
            var persisted = saved.Artifact;
            // Local records may already hold proposed terminal states while the transaction rolled back.
            // Resume failure handling from the durable states, never from those proposed records.
            job = saved.Job ?? job;
            session = saved.Session ?? new(sessionId, RecordingState.Finalizing, [source.Id], "media-tools", clock.UtcNow, 0, [], outputId);
            published = persisted?.State == ArtifactState.Ready;
            string? cleanupError = null;
            if (!published)
            {
                foreach (string path in owned)
                {
                    try { DeleteOwned(path); }
                    catch (Exception deletion) when (deletion is IOException or UnauthorizedAccessException) { cleanupError = deletion.Message; }
                }
                if (persisted is not null)
                {
                    artifact = cleanupError is null ? persisted.TransitionTo(ArtifactState.Missing) with { Bytes = 0 }
                        : new RetentionPolicy(clock).OnRecoverable(persisted.TransitionTo(ArtifactState.Recoverable) with
                        {
                            Path = owned.FirstOrDefault(File.Exists) ?? persisted.Path,
                            Bytes = owned.Where(File.Exists).Sum(p => new FileInfo(p).Length), CleanupDeferredReason = cleanupError
                        });
                    await store.ExecuteAsync(s => { s.SaveArtifact(artifact); return Task.FromResult(true); });
                }
            }
            if (job.State == JobState.Running && error is OperationCanceledException)
            {
                job = job.TransitionTo(JobState.Cancelling);
                await SaveJobAsync(job);
            }
            if (job.State != JobState.Succeeded)
                job = job.TransitionTo(error is OperationCanceledException ? JobState.Cancelled : JobState.Failed) with { ErrorCode = error.Message, CancelRequested = error is OperationCanceledException };
            await store.ExecuteAsync(async s =>
            {
                await s.AtomicAsync(() =>
                {
                    s.SaveJob(job); ReleaseReservation(s, job.Id);
                    if (!published) s.SaveSession(session.TransitionTo(RecordingState.Failed));
                    return Task.CompletedTask;
                }); return true;
            });
            if (error is OperationCanceledException && cleanupError is null) throw;
            return new(false, published ? outputId : null, published ? output : null, published ? persisted!.Bytes : 0, false, attempts,
                cleanupError is null ? error.Message : $"{error.Message} Không xóa được output dở: {cleanupError}. Đã giữ metadata để khôi phục/dọn lại.");
        }
        finally { if (outputLease is not null) await leases.ReleaseAsync(outputLease.Id, owner); }
    }

    private async Task RunBoundedAsync(IReadOnlyList<string> argv, string path, long budget, OperationLease outputLease,
        string sourceId, Action<string> stdout, CancellationToken ct, string? workingDirectory = null)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var monitoring = new CancellationTokenSource();
        Exception? capacityFailure = null;
        async Task MonitorAsync()
        {
            try
            {
                using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
                int ticks = 0;
                while (await timer.WaitForNextTickAsync(monitoring.Token))
                {
                    if (File.Exists(path) && new FileInfo(path).Length > budget || disk.FreeBytes(path) < quota.MinimumFreeBytes)
                    { capacityFailure = new CapacityException("Output vượt reservation hoặc ổ cache sắp hết chỗ; đã dừng encoder."); linked.Cancel(); return; }
                    if (++ticks % 50 == 0)
                    {
                        await leases.HeartbeatAsync(outputLease.Id, owner, monitoring.Token);
                        var sourceLeases = await store.ExecuteAsync(s => Task.FromResult(s.GetLeases(sourceId)
                            .Where(l => l.OwnerProcessIdentity == owner && l.Kind == LeaseKind.Transcode).ToArray()), monitoring.Token);
                        foreach (var lease in sourceLeases) await leases.HeartbeatAsync(lease.Id, owner, monitoring.Token);
                    }
                }
            }
            catch (OperationCanceledException) when (monitoring.IsCancellationRequested) { }
            catch (Exception error) { capacityFailure = error; linked.Cancel(); }
        }
        Task monitor = MonitorAsync();
        try
        {
            var result = await runner.RunAsync(new(tools.FfmpegPath, argv) { WorkingDirectory = workingDirectory }, stdout, linked.Token);
            linked.Token.ThrowIfCancellationRequested();
            if (result.ExitCode != 0) throw new IOException($"ffmpeg lỗi ({result.ExitCode}): {result.StandardError}");
            if (File.Exists(path) && new FileInfo(path).Length > budget) throw new CapacityException("Output vượt reservation.");
        }
        catch (OperationCanceledException) when (capacityFailure is not null && !ct.IsCancellationRequested)
        { throw new CapacityException(capacityFailure.Message, capacityFailure); }
        finally { monitoring.Cancel(); await monitor; }
    }

    private void DeleteOwned(string path) { roots.EnsureManagedPath(path); if (File.Exists(path)) File.Delete(path); }
    private Task SaveJobAsync(Job job) => store.ExecuteAsync(s => { s.SaveJob(job); return Task.FromResult(true); });
    private static void ReleaseReservation(IArtifactStoreSession s, string jobId)
    {
        var reservations = JsonSerializer.Deserialize<List<JobReservation>>(s.GetSetting(LedgerKey) ?? "[]") ?? [];
        reservations.RemoveAll(r => r.JobId == jobId); s.SetSetting(LedgerKey, JsonSerializer.Serialize(reservations));
    }
    private static void EnsureSdr(MediaProbeInfo info)
    { if (info.IsHdr) throw new InvalidOperationException("Nguồn HDR chưa có tone mapping được kiểm thử; hãy dùng nguồn SDR."); }
    private static void Validate(CompressRequest r)
    {
        if (!Enum.IsDefined(r.Mode) || !Enum.IsDefined(r.Quality) || !Enum.IsDefined(r.Codec) || !Enum.IsDefined(r.Container) ||
            r.Mode == CompressMode.TargetSize && r.TargetBytes is not > 0 || r.MaxHeight is < 2)
            throw new ArgumentException("Thông số nén không hợp lệ.", nameof(r));
    }
    private static void ValidateEncoded(MediaProbeInfo output, MediaProbeInfo source, VideoCodecChoice codec,
        ContainerChoice container, int? maxHeight, long duration)
    {
        var size = MediaEncodingPolicy.Dimensions(source, maxHeight);
        if ((output.Width, output.Height) != size || output.VideoCodec != (codec == VideoCodecChoice.H264 ? "h264" : "hevc") ||
            output.PixelFormat != "yuv420p" || output.IsHdr || output.Rotation != 0 ||
            source.HasAudio != output.HasAudio || output.Streams.Any(s => s.Type == "audio" && s.Codec != "aac") ||
            !(container == ContainerChoice.Mp4 ? output.Format.Split(',').Contains("mp4") : output.Format.Split(',').Contains("matroska")) ||
            Math.Abs(output.DurationUs - duration) > Math.Max(250_000, source.FramesPerSecond > 0 ? 2_000_000 / source.FramesPerSecond : 250_000))
            throw new InvalidDataException("Output không khớp codec/container/kích thước/thời lượng đã yêu cầu.");
    }
    private static void ValidateSoftSubtitle(MediaProbeInfo output, MediaProbeInfo source, ContainerChoice container)
    {
        string subtitleCodec = container == ContainerChoice.Mp4 ? "mov_text" : "subrip";
        // -map 0:V followed by -map 0:a groups streams by type. Preserve the order within each type.
        var expected = source.Streams.Where(s => s.Type is "video" or "audio").OrderBy(s => s.Type, StringComparer.Ordinal).Select(s => (s.Type, s.Codec));
        var actual = output.Streams.Where(s => s.Type is "video" or "audio").OrderBy(s => s.Type, StringComparer.Ordinal).Select(s => (s.Type, s.Codec));
        if (!actual.SequenceEqual(expected) || output.VideoCodec != source.VideoCodec ||
            (output.Width, output.Height, output.Rotation) != (source.Width, source.Height, source.Rotation) ||
            output.Streams.Count(s => s.Type == "subtitle") != 1 || !output.Streams.Any(s => s.Type == "subtitle" && s.Codec == subtitleCodec) ||
            !(container == ContainerChoice.Mp4 ? output.Format.Split(',').Contains("mp4") : output.Format.Split(',').Contains("matroska")) ||
            Math.Abs(output.DurationUs - source.DurationUs) > Math.Max(250_000, source.FramesPerSecond > 0 ? 2_000_000 / source.FramesPerSecond : 250_000))
            throw new InvalidDataException("Output không khớp video/audio/track phụ đề hoặc thời lượng nguồn.");
    }
    private sealed record Candidate(string Path, long Bytes, MediaProbeInfo Info);
    private sealed record WorkResult(Candidate Candidate, int Attempts, bool TargetMet, string? Error);
    private sealed record JobContext(string Directory, string[] Partials, Func<IReadOnlyList<string>, string, bool, string, Task<Candidate>> RunAsync);
    private sealed class CapacityException(string message, Exception? inner = null) : IOException(message, inner);
    private sealed class SourceLease(MediaArtifact artifact, IArtifactLeaseManager leases, ProcessIdentity owner, OperationLease lease) : IAsyncDisposable
    {
        public MediaArtifact Artifact { get; } = artifact;
        public ValueTask DisposeAsync() => new(leases.ReleaseAsync(lease.Id, owner));
    }
}
