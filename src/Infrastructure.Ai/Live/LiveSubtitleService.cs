using System.Text.Json;
using System.Threading.Channels;
using NeveMedia.Application.Ai;

namespace NeveMedia.Infrastructure.Ai.Live;

public sealed record LiveSubtitleOptions
{
    public int AudioQueueBytes { get; init; } = 320_000;
    public long CueBudgetBytes { get; init; } = 16 * 1024 * 1024;
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan StopTimeout { get; init; } = TimeSpan.FromSeconds(3);
    public TimeSpan TranslationTimeout { get; init; } = TimeSpan.FromSeconds(3);
}

/// <summary>One admitted live session. Audio callbacks only enqueue; cloud translation never runs on the control reader.</summary>
public sealed class LiveSubtitleService(IAiRuntimeProbe runtime, IModelManager models, IAiWorkerClient worker,
    ILiveAudioCapture capture, ITextTranslator[] cloud, ITranslationKeyStore keys,
    TimeProvider? timeProvider = null, LiveSubtitleOptions? options = null, IGlossaryStore? glossaryStore = null) : ILiveSubtitleService
{
    private readonly TimeProvider time = timeProvider ?? TimeProvider.System;
    private readonly LiveSubtitleOptions options = options ?? new();
    private readonly object lifecycle = new(), cueLock = new();
    private readonly Dictionary<string, SubtitleCue> latest = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> workerRevisions = new(StringComparer.Ordinal);
    private long cueBytes;
    private Run? active;
    public bool IsRunning { get { lock (lifecycle) return active is not null; } }
    public event Action<SubtitleCue>? CueChanged;
    public event Action<LiveStatus>? StatusChanged;

    public async Task PrepareAsync(CancellationToken cancellationToken = default)
    {
        if (IsRunning || worker.Activities.IsBusy || cancellationToken.IsCancellationRequested) return;
        try { await worker.WarmUpAsync(cancellationToken).ConfigureAwait(false); }
        catch (Exception) { /* Preparation is optional; StartAsync reports actionable failures. */ }
    }

    private sealed class Run(IDisposable reservation, CancellationToken ct)
    {
        public readonly string Id = Guid.NewGuid().ToString();
        public readonly IDisposable Reservation = reservation;
        public readonly CancellationTokenSource Startup = CancellationTokenSource.CreateLinkedTokenSource(ct);
        public readonly CancellationTokenSource AudioLife = new(), TranslationLife = new();
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Stop = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly Channel<SubtitleCue> Translate = Channel.CreateBounded<SubtitleCue>(256);
        public readonly Channel<Action> Events = Channel.CreateBounded<Action>(512);
        public readonly object AudioLock = new();
        public readonly Queue<LiveAudioBlock> Queue = new();
        public readonly Channel<bool> Wake = Channel.CreateBounded<bool>(1);
        public int QueuedBytes;
        public long DroppedBlocks;
        public long? GapStart;
        public long GapEnd;
        public bool GapNoticeQueued;
        public bool AudioCompleted, CloudDisabled;
        public string? Failure;
        public Task Task = Task.CompletedTask;
        public ITextTranslator? Translator;
        public void Fail(string message)
        {
            Interlocked.CompareExchange(ref Failure, message, null);
            Stop.TrySetResult();
        }
    }

    public Task StartAsync(LiveSubtitleRequest request, CancellationToken cancellationToken = default)
    {
        Validate(request);
        cancellationToken.ThrowIfCancellationRequested();
        lock (lifecycle)
        {
            if (active is not null) throw new AiWorkerException("LiveBusy", "AI đang bận phụ đề trực tiếp.");
            var reservation = worker.Activities.TryEnter(true) ?? throw new AiWorkerException("AiBusy", "AI đang bận xử lý phụ đề file. Hãy chờ hoặc hủy job file trước.");
            lock (cueLock) { latest.Clear(); workerRevisions.Clear(); cueBytes = 0; }
            var run = new Run(reservation, cancellationToken); active = run;
            run.Task = Task.Run(() => RunAsync(run, request));
            return run.Started.Task;
        }
    }

    public Task StopAsync()
    {
        lock (lifecycle)
        {
            if (active is not { } run) return Task.CompletedTask;
            run.Stop.TrySetResult();
            if (!run.Started.Task.IsCompleted) run.Startup.Cancel();
            return run.Task;
        }
    }
    public IReadOnlyList<SubtitleCue> SnapshotFinalCues()
    {
        lock (cueLock) return latest.Values.Where(c => c.Status is SubtitleCueStatus.Final or SubtitleCueStatus.TranslationPending)
            .OrderBy(c => c.StartUs).ThenBy(c => c.Id, StringComparer.Ordinal).ToArray();
    }

    private async Task RunAsync(Run r, LiveSubtitleRequest request)
    {
        Exception? startError = null;
        bool startCancelled = false;
        Task dispatch = DispatchAsync(r);
        Status(r, "starting", "Đang kiểm tra AI runtime…");
        try
        {
            var capability = await runtime.ProbeAsync(r.Startup.Token);
            if (!capability.PythonFound) throw new AiWorkerException("RuntimeMissing", "Chưa cài runtime AI. Mở Cài đặt > Model & Tài nguyên.");
            if (AiRuntimeHealth.StartError(capability, request.TranslationEngine, request.TargetLanguage is not null) is { } healthError)
                throw new AiWorkerException("RuntimeMissing", healthError);
            Status(r, "starting", "Đang kiểm tra model…");
            var installed = (await models.ListAsync(r.Startup.Token)).Where(m => m.State == ModelInstallState.Installed && !string.IsNullOrWhiteSpace(m.Path))
                .ToDictionary(m => m.Descriptor.Id, StringComparer.Ordinal);
            bool offline = request.TargetLanguage is not null && request.TranslationEngine == TranslationEngines.Nllb;
            if (request.TargetLanguage is not null && TranslationEngines.IsCloud(request.TranslationEngine))
            {
                r.Translator = cloud.FirstOrDefault(t => t.EngineId == request.TranslationEngine);
                bool hasKey = await keys.HasKeyAsync(request.TranslationEngine, r.Startup.Token);
                if (!hasKey || r.Translator is null)
                {
                    r.Translator = null;
                    offline = installed.ContainsKey(ModelManifest.Translator);
                    Status(r, "starting", offline ? "Chưa có key hoặc engine cloud chưa khả dụng; đang dùng NLLB offline." :
                        "Chưa có key hoặc engine cloud chưa khả dụng; chưa cài NLLB, chỉ chép lời, không dịch. Mở Cài đặt > Model & Tài nguyên.");
                }
            }
            if (offline && !installed.ContainsKey(ModelManifest.Translator))
                throw new AiWorkerException("ModelMissing", "Chưa cài model dịch NLLB. Mở Cài đặt > Model & Tài nguyên.");
            var profiles = Profiles(request.Profile, capability.CudaAvailable).Where(p => installed.ContainsKey(p.Id)).ToArray();
            if (profiles.Length == 0) throw new AiWorkerException("ModelMissing", "Chưa cài model nhận diện phù hợp. Mở Cài đặt > Model & Tài nguyên.");
            Status(r, "starting", "Đang khởi động AI worker…");
            await worker.RunExclusiveAsync(async (session, workerToken) =>
            {
                using var startup = CancellationTokenSource.CreateLinkedTokenSource(r.Startup.Token, workerToken);
                await session.EnsureReadyAsync(startup.Token);
                await LoadAsync(session, profiles, installed, offline, r, startup.Token);
                await RunSessionAsync(session, r, request, offline, startup.Token, workerToken);
                return true;
            }, r.Startup.Token);
        }
        catch (OperationCanceledException) when (r.Startup.IsCancellationRequested)
        { startCancelled = true; }
        catch (Exception e)
        {
            string message = r.Failure ?? (e is AiWorkerException or IOException or NotSupportedException ? e.Message : "Không khởi động được phụ đề trực tiếp. Kiểm tra thiết bị, runtime và model.");
            r.Fail(message); startError = new AiWorkerException("LiveFailed", message);
        }
        finally
        {
            r.Reservation.Dispose();
            r.Events.Writer.TryComplete(); await dispatch;
            // Publish terminal status only after releasing the exclusive worker and admission reservation.
            lock (lifecycle) { if (ReferenceEquals(active, r)) active = null; }
            NotifyStatus(new(r.Failure is null ? "stopped" : "failed", 0, r.Failure));
            if (startError is not null) r.Started.TrySetException(startError);
            else if (startCancelled) r.Started.TrySetCanceled(r.Startup.Token);
            r.Startup.Dispose(); r.AudioLife.Dispose(); r.TranslationLife.Dispose();
        }
    }

    private async Task RunSessionAsync(IAiWorkerSession session, Run r, LiveSubtitleRequest request, bool offline, CancellationToken startup, CancellationToken workerToken)
    {
        await using var pipe = new LiveAudioPipe();
        bool sentStart = false;
        Task pump = Task.CompletedTask, translate = TranslateAsync(r);
        Status(r, "starting", "Đang mở thiết bị âm thanh…");
        void Audio(LiveAudioBlock b) => EnqueueAudio(r, b);
        void Fault(string message) => r.Fail(message);
        capture.BlockCaptured += Audio; capture.Faulted += Fault;
        try
        {
            Status(r, "starting", "Đang kết nối luồng âm thanh…");
            using var connectLimit = new CancellationTokenSource(options.ConnectTimeout, time);
            using var connect = CancellationTokenSource.CreateLinkedTokenSource(startup, connectLimit.Token);
            Task authentication = pipe.AuthenticateAsync(connect.Token);
            try
            {
                sentStart = true;
                var glossary = glossaryStore is null ? GlossaryDocument.Empty : await glossaryStore.LoadAsync(connect.Token);
                var glossaryPayload = await WorkerGlossary.PrepareAsync(session, glossary, connect.Token);
                var reply = await session.CommandAsync("StartLive", new { liveId = r.Id, sourceLanguage = request.SourceLanguage,
                    targetLanguage = offline ? "vi" : null, audioPipe = new { name = pipe.Name, token = pipe.Token },
                    glossary = glossaryPayload.Entries, glossaryRef = glossaryPayload.Reference },
                    m => Accept(r, m), cancellationToken: connect.Token);
                if (reply.Type != "LiveStarted" || reply.Payload.GetProperty("liveId").GetString() != r.Id)
                    throw new AiWorkerException("InvalidLive", "Worker trả sai phiên phụ đề trực tiếp.");
                await authentication;
            }
            finally { connect.Cancel(); try { await authentication; } catch (OperationCanceledException) when (connect.IsCancellationRequested) { } }
            pump = PumpAsync(r, pipe);
            // Audio setup includes authenticating the consumer. Never activate capture for an untrusted pipe peer.
            await capture.StartAsync(request, startup);
            if (r.Failure is not null) throw new AiWorkerException("CaptureFailed", r.Failure);
            startup.ThrowIfCancellationRequested();
            Status(r, "listening"); r.Started.TrySetResult();
            await r.Stop.Task.WaitAsync(workerToken);
        }
        finally
        {
            Status(r, "stopping");
            try { await capture.StopAsync(); } catch (Exception) { r.Fail("Không dừng được thiết bị âm thanh một cách bình thường."); }
            capture.BlockCaptured -= Audio; capture.Faulted -= Fault;
            lock (r.AudioLock) r.AudioCompleted = true;
            r.Wake.Writer.TryWrite(true);
            try { await pump.WaitAsync(options.StopTimeout, time); }
            catch (TimeoutException) { Status(r, "degraded", "Đã bỏ phần âm thanh còn chờ khi dừng pipe quá hạn."); }
            finally { r.AudioLife.Cancel(); await pipe.DisposeAsync(); }
            try { await pump; } catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
            if (sentStart && !startup.IsCancellationRequested)
            {
                try
                {
                    using var stopLimit = new CancellationTokenSource(options.StopTimeout, time);
                    var stopped = await session.CommandAsync("StopLive", new { liveId = r.Id }, cancellationToken: stopLimit.Token).WaitAsync(stopLimit.Token);
                    if (stopped.Type != "LiveStopped" || stopped.Payload.GetProperty("liveId").GetString() != r.Id)
                        throw new AiWorkerException("InvalidLive", "Worker trả sai phiên khi dừng phụ đề trực tiếp.");
                }
                catch (Exception)
                {
                    Status(r, "degraded", "Worker không xác nhận dừng trong thời hạn; đang giải phóng model.");
                    try
                    {
                        using var unload = new CancellationTokenSource(options.StopTimeout, time);
                        await session.CommandAsync("UnloadModels", new { }, cancellationToken: unload.Token).WaitAsync(unload.Token);
                    }
                    catch (Exception) { r.Fail("Không giải phóng được worker AI sau khi dừng quá hạn."); }
                }
            }
            r.Translate.Writer.TryComplete();
            // At most the current translation gets a stop grace period, queued text remains pending.
            try { await translate.WaitAsync(options.StopTimeout, time); }
            catch (TimeoutException) { r.TranslationLife.Cancel(); }
            finally { r.TranslationLife.Cancel(); }
            await translate;
        }
    }

    private void EnqueueAudio(Run r, LiveAudioBlock block)
    {
        int bytes = block.Pcm16Mono16k.Length;
        if (block.StartUs < 0 || block.StartUs > long.MaxValue - 500_000 || bytes is < 3200 or > 16000 || (bytes & 1) != 0)
        { r.Fail("Thiết bị trả block âm thanh không hợp lệ."); return; }
        bool notifyGap = false;
        lock (r.AudioLock)
        {
            if (r.AudioCompleted) return;
            while (r.Queue.Count > 0 && r.QueuedBytes + bytes > options.AudioQueueBytes)
            {
                var dropped = r.Queue.Dequeue(); r.QueuedBytes -= dropped.Pcm16Mono16k.Length; r.DroppedBlocks++;
                r.GapStart = Math.Min(r.GapStart ?? dropped.StartUs, dropped.StartUs);
                r.GapEnd = Math.Max(r.GapEnd, dropped.StartUs + dropped.Pcm16Mono16k.Length * 1_000_000L / 32000);
            }
            r.Queue.Enqueue(block); r.QueuedBytes += bytes;
            if (r.GapStart is not null && !r.GapNoticeQueued) { r.GapNoticeQueued = true; notifyGap = true; }
        }
        // Notifications use the dispatcher even when the audio writer is stalled on a full OS pipe.
        if (notifyGap) Post(r, () => ReportGap(r));
        r.Wake.Writer.TryWrite(true);
    }

    private void ReportGap(Run r)
    {
        long? start; long end, drops;
        lock (r.AudioLock)
        {
            start = r.GapStart; end = r.GapEnd; drops = r.DroppedBlocks;
            r.GapStart = null; r.GapNoticeQueued = false;
        }
        if (start is null) return;
        // Already on the dispatcher: do not enqueue again while its writer may be completing on stop.
        // Host gaps are notifications, not final cues retained for export.
        CueChanged?.Invoke(new("host-gap-" + Guid.NewGuid().ToString("N"), start.Value, end, "", null, "und", 1, SubtitleCueStatus.Gap));
        NotifyStatus(new("degraded", 0, $"Hàng đợi âm thanh đầy; đã bỏ {drops} block cũ nhất."));
    }

    private async Task PumpAsync(Run r, LiveAudioPipe pipe)
    {
        var writer = new MtaWriter(pipe.Stream);
        try
        {
            while (true)
            {
                LiveAudioBlock? block; bool done;
                lock (r.AudioLock)
                {
                    block = r.Queue.Count == 0 ? null : r.Queue.Dequeue();
                    if (block is not null) r.QueuedBytes -= block.Pcm16Mono16k.Length;
                    done = r.AudioCompleted && block is null;
                }
                if (block is not null) await writer.WriteAsync(block, r.AudioLife.Token);
                else if (done) return;
                else await r.Wake.Reader.ReadAsync(r.AudioLife.Token);
            }
        }
        catch (OperationCanceledException) when (r.AudioLife.IsCancellationRequested) { }
        catch (Exception) when (r.AudioLife.IsCancellationRequested) { }
        catch (Exception) { r.Fail("Pipe âm thanh đã ngắt; đã dừng phụ đề trực tiếp."); }
    }

    private void Accept(Run r, AiMessage message)
    {
        if (r.Failure is not null) return;
        try
        {
            var p = message.Payload;
            if (p.TryGetProperty("liveId", out var id) && id.GetString() != r.Id) return;
            switch (message.Type)
            {
                case "JobFailed": r.Fail("Worker AI gặp lỗi; đã dừng phụ đề trực tiếp."); return;
                case "Warning": Status(r, "degraded", "Worker AI báo cảnh báo; câu chưa dịch sẽ được giữ nguyên."); return;
                case "LiveStatus":
                    if (!p.TryGetProperty("liveId", out _)) throw new JsonException();
                    string? state = p.GetProperty("state").GetString(); double backlog = p.GetProperty("backlogSeconds").GetDouble();
                    if (state is not ("listening" or "speech" or "degraded") || !double.IsFinite(backlog) || backlog < 0) throw new JsonException();
                    Status(r, state, backlog: backlog); return;
                case "LiveCue":
                    if (!p.TryGetProperty("liveId", out _) || p.GetProperty("liveId").GetString() != r.Id) return;
                    var cue = p.GetProperty("cue").Deserialize<SubtitleCue>(AiMessage.Json) ?? throw new JsonException();
                    if (string.IsNullOrWhiteSpace(cue.Id) || cue.Id.Length > 128 || cue.StartUs < 0 || cue.StartUs > long.MaxValue - 60_000_000 ||
                        cue.EndUs <= cue.StartUs || cue.Status != SubtitleCueStatus.Gap && cue.EndUs - cue.StartUs > 12_000_000 ||
                        cue.Revision < 1 || cue.Revision >= int.MaxValue - 1 || !Enum.IsDefined(cue.Status) ||
                        cue.SourceText is null || cue.SourceText.Length > 16384 || cue.TranslatedText?.Length > 16384 ||
                        string.IsNullOrWhiteSpace(cue.SourceLanguage) || cue.SourceLanguage.Length > 12 ||
                        (cue.Status == SubtitleCueStatus.Gap ? cue.SourceText.Length != 0 || cue.TranslatedText is not null : string.IsNullOrWhiteSpace(cue.SourceText)) ||
                        cue.Status == SubtitleCueStatus.Partial && cue.TranslatedText is not null) throw new JsonException();
                    lock (cueLock)
                    {
                        if (workerRevisions.TryGetValue(cue.Id, out int revision) && revision >= cue.Revision) return;
                        // Revision map is covered by the same budget as the retained cues.
                        workerRevisions[cue.Id] = cue.Revision;
                        if (latest.TryGetValue(cue.Id, out var old) && old.Revision >= cue.Revision)
                        {
                            if (old.Revision >= int.MaxValue - 2) throw new JsonException();
                            cue = cue with { Revision = old.Revision + 1 };
                        }
                        cue = cue with { SourceText = cue.SourceText.Trim(), TranslatedText = cue.TranslatedText?.Trim(), EditedByUser = false };
                        if (r.Translator is not null && cue.Status is SubtitleCueStatus.Final or SubtitleCueStatus.TranslationPending)
                        {
                            cue = cue with { Status = SubtitleCueStatus.TranslationPending, TranslatedText = null };
                            Publish(r, cue);
                            if (!r.Translate.Writer.TryWrite(cue)) Status(r, "degraded", "Hàng đợi dịch đầy; đã giữ câu gốc chờ dịch.");
                        }
                        else Publish(r, cue);
                    }
                    return;
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException)
        { r.Fail("Worker trả cue hoặc trạng thái trực tiếp không hợp lệ."); }
    }

    private void Publish(Run r, SubtitleCue cue)
    {
        lock (cueLock)
        {
            if (latest.TryGetValue(cue.Id, out var old) && old.Revision >= cue.Revision) return;
            long bytes = Cost(cue) - (old is null ? 0 : Cost(old));
            if (cueBytes + bytes > options.CueBudgetBytes) { r.Fail("Phụ đề trực tiếp vượt ngân sách bộ nhớ; đã dừng AI."); return; }
            latest[cue.Id] = cue; cueBytes += bytes;
        }
        Post(r, () => CueChanged?.Invoke(cue));
    }
    private static long Cost(SubtitleCue c) => 512L + (c.Id.Length + c.SourceText.Length + (c.TranslatedText?.Length ?? 0) + c.SourceLanguage.Length) * 2L;

    private async Task TranslateAsync(Run r)
    {
        var context = new List<(string Id, string Text)>();
        try
        {
            await foreach (var cue in r.Translate.Reader.ReadAllAsync(r.TranslationLife.Token))
            {
                if (r.CloudDisabled || r.Translator is null) continue;
                using var timeout = new CancellationTokenSource(options.TranslationTimeout, time);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, r.TranslationLife.Token);
                try
                {
                    string translated = await r.Translator.TranslateAsync(cue.SourceText, cue.SourceLanguage, "vi",
                        context.Where(c => c.Id != cue.Id).Select(c => c.Text).ToArray(), linked.Token).WaitAsync(linked.Token);
                    if (string.IsNullOrWhiteSpace(translated) || translated.Length > 16384) throw new TranslationException("BadResponse", "Bản dịch không hợp lệ.");
                    lock (cueLock)
                    {
                        if (!latest.TryGetValue(cue.Id, out var current) || current.Revision != cue.Revision || current.SourceText != cue.SourceText) continue;
                        Publish(r, cue with { TranslatedText = translated.Trim(), Revision = cue.Revision + 1, Status = SubtitleCueStatus.Final });
                    }
                }
                catch (OperationCanceledException) when (r.TranslationLife.IsCancellationRequested) { return; }
                catch (Exception e)
                {
                    bool disable = e is TranslationException te && te.Code is "QuotaExceeded" or "NoKey" or "InvalidKey";
                    if (disable) r.CloudDisabled = true;
                    Status(r, "degraded", disable ? "Đã tắt dịch cloud cho phiên này do hết hạn mức hoặc API key thiếu/không hợp lệ. Câu gốc được giữ chờ dịch." :
                        "Dịch cloud lỗi hoặc quá 3 giây; đã giữ câu gốc chờ dịch.");
                }
                finally
                {
                    context.RemoveAll(c => c.Id == cue.Id); context.Add((cue.Id, cue.SourceText));
                    while (context.Count > 2) context.RemoveAt(0);
                }
            }
        }
        catch (OperationCanceledException) when (r.TranslationLife.IsCancellationRequested) { }
    }

    private async Task LoadAsync(IAiWorkerSession session, Profile[] profiles, Dictionary<string, ModelStatus> installed, bool offline, Run r, CancellationToken ct)
    {
        for (int i = 0; i < profiles.Length; i++)
        {
            var profile = profiles[i];
            try
            {
                Status(r, "starting", offline ? "Đang nạp model nhận dạng và dịch (lần đầu có thể mất ~10–20 giây)…" :
                    "Đang nạp model nhận dạng…");
                await session.CommandAsync("LoadModels", new
                {
                    asr = new { id = profile.Id, path = installed[profile.Id].Path, device = profile.Device, computeType = profile.Compute },
                    translator = !offline ? null : new { id = ModelManifest.Translator, path = installed[ModelManifest.Translator].Path,
                        kind = "nllb", device = profile.Device, computeType = "int8" }
                }, cancellationToken: ct);
                return;
            }
            catch (AiWorkerException e) when (e.Code is "OutOfMemory" or "ModelMissing" or "ModelLoadFailed" or "LoadFailed" or "CudaError" or "UnsupportedComputeType" or "RuntimeError")
            {
                await session.CommandAsync("UnloadModels", new { }, cancellationToken: ct);
                Status(r, "starting", "AI chuyển sang model/thiết bị nhẹ hơn sau lỗi nạp hoặc thiếu bộ nhớ.");
            }
        }
        throw new AiWorkerException("ProfilesExhausted", "Không nạp được model ở các profile dự phòng. Mở Cài đặt > Model & Tài nguyên.");
    }
    private sealed record Profile(string Id, string Device, string Compute);
    private static IEnumerable<Profile> Profiles(string profile, bool cuda)
    {
        if (profile == "balanced" && cuda) { yield return new(ModelManifest.Turbo, "cuda", "int8_float16"); yield return new(ModelManifest.Turbo, "cuda", "int8"); }
        if (profile != "cpu" && cuda) { yield return new(ModelManifest.Small, "cuda", "int8_float16"); yield return new(ModelManifest.Small, "cuda", "int8"); }
        yield return new(ModelManifest.Small, "cpu", "int8");
    }
    private static void Validate(LiveSubtitleRequest r)
    {
        if (r.Source == LiveAudioSourceKind.Application &&
            (!int.TryParse(r.DeviceId, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int pid) || pid <= 0 || pid == Environment.ProcessId))
            throw new ArgumentException("Hãy làm mới và chọn ứng dụng cần nghe.");
        if (r.Source == LiveAudioSourceKind.Microphone && r.IncludeMicrophone)
            throw new ArgumentException("Không thể kết hợp micro với chính nguồn micro.");
        if (!Enum.IsDefined(r.Source) || r.Profile is not ("balanced" or "light" or "cpu") || r.TargetLanguage is not (null or "vi") ||
            r.TranslationEngine is not (TranslationEngines.Nllb or TranslationEngines.GoogleNmt or TranslationEngines.Gemini) ||
            string.IsNullOrWhiteSpace(r.SourceLanguage) || r.SourceLanguage.Length > 12 || !r.SourceLanguage.All(c => char.IsAsciiLetter(c) || c == '-'))
            throw new ArgumentException("Yêu cầu phụ đề trực tiếp không hợp lệ (Qwen không hỗ trợ live).");
    }
    private void Status(Run r, string state, string? message = null, double backlog = 0) => Post(r, () => NotifyStatus(new(state, backlog, message)));
    private void NotifyStatus(LiveStatus status)
    { try { StatusChanged?.Invoke(status); } catch (Exception) { /* UI subscribers cannot take down the worker/capture. */ } }
    private static void Post(Run r, Action action)
    { if (!r.Events.Writer.TryWrite(action)) r.Fail("Ứng dụng không xử lý kịp sự kiện phụ đề trực tiếp; đã dừng AI."); }
    private static async Task DispatchAsync(Run r)
    {
        await foreach (var action in r.Events.Reader.ReadAllAsync())
            try { action(); } catch (Exception) { r.Fail("Không chuyển được sự kiện phụ đề tới ứng dụng."); }
    }
}
