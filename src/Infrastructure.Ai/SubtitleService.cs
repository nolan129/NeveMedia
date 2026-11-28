using System.Text.Json;
using NeveMedia.Application;
using NeveMedia.Application.Ai;
using NeveMedia.Domain;
using SubtitleCue = NeveMedia.Application.Ai.SubtitleCue;

namespace NeveMedia.Infrastructure.Ai;

public sealed record SubtitleDocument(int SchemaVersion, string SourceArtifactId, bool Partial, IReadOnlyList<SubtitleCue> Cues);
public sealed record SubtitleServiceOptions
{
    public long OutputBudgetBytes { get; init; } = 16 * 1024 * 1024;
    public int MaximumCues { get; init; } = 100_000;
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
}

/// <summary>Offline optional AI jobs. Source leases and output reservations are independent of recorder/playback.</summary>
public sealed class SubtitleService(IArtifactStore store, IArtifactLeaseManager leases, JobAdmissionService admission,
    ICacheRoots roots, IClock clock, QuotaPolicy quota, ProcessIdentity owner, IAiRuntimeProbe runtime, IModelManager models,
    IAiWorkerClient worker, IAiDiskSpace? disk = null, SubtitleServiceOptions? options = null) : ISubtitleService, ISubtitleEditService, IRecordedSubtitleService
{
    private readonly IAiDiskSpace disk = disk ?? new AiDiskSpace();
    private readonly SubtitleServiceOptions options = options ?? new();
    public event Action<string>? Warning;
    private sealed record Profile(string ModelId, string Device, string ComputeType);

    public Task<SubtitleResult> GenerateAsync(SubtitleRequest request, IProgress<SubtitleProgress>? progress = null,
        IProgress<SubtitleCue>? cues = null, CancellationToken cancellationToken = default) =>
        Task.Run(() => GenerateCoreAsync(request, progress, cues, cancellationToken));

    private async Task<SubtitleResult> GenerateCoreAsync(SubtitleRequest request, IProgress<SubtitleProgress>? progress,
        IProgress<SubtitleCue>? cues, CancellationToken cancellationToken)
    {
        using var activity = worker.Activities.TryEnter(false);
        if (activity is null) return Failed("AI đang bận phụ đề trực tiếp. Hãy dừng phụ đề trực tiếp trước.");
        OperationLease? sourceLease = null;
        Job? job = null;
        using var work = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var heartbeats = new CancellationTokenSource();
        Task heartbeat = Task.CompletedTask;
        Exception? heartbeatFailure = null;
        var generated = new Dictionary<string, SubtitleCue>(StringComparer.Ordinal);
        long receivedBytes = 0, lastEmitted = -1;
        MediaArtifact? source = null;
        IReadOnlyList<SubtitleCue> edits = [];
        bool translationIncomplete = false;
        const string qwenMemoryWarning = "Không đủ VRAM để dịch bằng Qwen; đã giữ phụ đề gốc. Thử NLLB hoặc đóng ứng dụng nặng.";
        try
        {
            Validate(request); work.Token.ThrowIfCancellationRequested();
            EntityId.Validate(request.SourceArtifactId);
            source = await store.ExecuteAsync(s => Task.FromResult(s.FindArtifact(request.SourceArtifactId) ?? throw new KeyNotFoundException("Không tìm thấy file nguồn.")), work.Token);
            source.EnsureReady();
            sourceLease = await leases.AcquireAsync(source.Id, source.Revision, LeaseKind.Ai, owner, cancellationToken: work.Token);
            if (!File.Exists(source.Path)) throw new IOException("File nguồn không còn trên đĩa.");
            if (request.StartUs is { } start && source.DurationUs > 0 && start >= source.DurationUs) throw new ArgumentException("Khoảng phụ đề vượt thời lượng nguồn.");
            string jobId = EntityId.New();
            string directory = Path.Combine(roots.ManagedRoots[0], "Ai", jobId);
            roots.EnsureManagedPath(Path.Combine(directory, "cues.json"));
            if (Directory.Exists(directory)) throw new IOException("Không tái sử dụng thư mục output cũ.");
            string[] paths = new[] { "cues.json" }.Concat(Formats(request).Select(f => "subtitles." + f)).Select(f => Path.Combine(directory, f)).ToArray();
            job = new(jobId, "AiSubtitles", JobState.Queued, [source.Id], null, 1, 0, false, null, owner, paths);
            var decision = await admission.TryAdmitAsync(job, 0, this.options.OutputBudgetBytes,
                [new(Path.GetPathRoot(directory)!, this.disk.FreeBytes(directory), 0, 0, this.options.OutputBudgetBytes)], work.Token);
            if (!decision.Accepted) return Failed("Không đủ dung lượng tạo phụ đề (" + decision.Reason + "). Hãy dọn cache hoặc tăng quota.");
            job = job.TransitionTo(JobState.Running);
            await SaveJobAsync(job);
            heartbeat = HeartbeatAsync();
            // Read edits before beginning a fresh generation. Existing JSON and exports are never overwritten.
            edits = await ReadPreviousEditsAsync(source.Id, work.Token);
            var capability = await runtime.ProbeAsync(work.Token);
            if (!capability.PythonFound) throw new AiWorkerException("RuntimeMissing", capability.Error ?? "Chưa cài Python AI.");
            var installed = (await models.ListAsync(work.Token)).Where(m => m.State == ModelInstallState.Installed && m.Path is not null)
                .ToDictionary(m => m.Descriptor.Id, StringComparer.Ordinal);
            ModelStatus? translator = null;
            bool qwen = request.TranslationEngine == TranslationEngines.Qwen;
            if (request.TargetLanguage is not null && !installed.TryGetValue(qwen ? ModelManifest.TranslatorQwen : ModelManifest.Translator, out translator))
                throw new AiWorkerException("ModelMissing", qwen ? "Chưa cài model dịch Qwen3-4B." : "Chưa cài model dịch NLLB.");
            var profiles = Profiles(request.Profile, capability.CudaAvailable).Where(p => installed.ContainsKey(p.ModelId)).ToArray();
            if (profiles.Length == 0) throw new AiWorkerException("ModelMissing", "Chưa cài model nhận diện phù hợp; cần Whisper small hoặc large-v3-turbo.");
            await worker.RunExclusiveAsync(async (session, ct) =>
            {
                Exception? previous = null;
                foreach (var profile in profiles)
                {
                    ct.ThrowIfCancellationRequested();
                    if (previous is not null) Warn("AI chuyển sang model/thiết bị nhẹ hơn sau lỗi nạp hoặc thiếu bộ nhớ.");
                    bool transcribing = false;
                    try
                    {
                        await session.CommandAsync("LoadModels", new
                        {
                            asr = new { id = profile.ModelId, path = installed[profile.ModelId].Path, device = profile.Device, computeType = profile.ComputeType },
                            translator = translator is null ? null : new { id = translator.Descriptor.Id, path = translator.Path,
                                kind = qwen ? "qwen" : "nllb", device = qwen && capability.CudaAvailable ? "cuda" : "cpu",
                                computeType = qwen && capability.CudaAvailable ? "int8_float16" : "int8" }
                        }, cancellationToken: ct);
                        transcribing = true;
                        var result = await session.CommandAsync("TranscribeFile", new
                        {
                            jobId, path = source.Path, sourceLanguage = request.SourceLanguage, targetLanguage = request.TargetLanguage,
                            startUs = request.StartUs, endUs = request.EndUs, vad = true, beamSize = 1
                        }, Accept, cancellationToken: ct);
                        if (result.Type == "JobCancelled") throw new OperationCanceledException("Worker đã hủy job.", ct);
                        return true;
                    }
                    catch (AiWorkerException e) when (e.Code == "OutOfMemory" && qwen && translator is not null && transcribing &&
                        generated.Count > 0 && generated.Values.All(c => c.Revision == 1 && c.Status == SubtitleCueStatus.TranslationPending))
                    {
                        // Deferred Qwen loading failed after phase 1. Do not restart ASR or discard its cues.
                        translationIncomplete = true;
                        Warn(qwenMemoryWarning);
                        return true;
                    }
                    catch (AiWorkerException e) when (e.Code is "OutOfMemory" or "ModelMissing" or "ModelLoadFailed" or "LoadFailed" or "CudaError" or "UnsupportedComputeType" or "RuntimeError")
                    {
                        previous = e;
                        await session.CommandAsync("UnloadModels", new { }, cancellationToken: ct);
                    }
                }
                throw new AiWorkerException("ProfilesExhausted", "Không nạp được model ở các profile dự phòng. Kiểm tra runtime/model và bộ nhớ.");
            }, work.Token);
            work.Token.ThrowIfCancellationRequested();
            edits = await ReadPreviousEditsAsync(source.Id, work.Token);
            var all = SubtitleTimeline.PreserveEdits(generated.Values, edits);
            var completed = await PublishAsync(source, request, all, translationIncomplete, job, directory, work.Token);
            if (translationIncomplete) completed = completed with { Succeeded = true, Error = qwenMemoryWarning };
            job = job.TransitionTo(JobState.Succeeded) with { Progress = 1, OutputId = completed.CuesArtifactId };
            await SaveJobAsync(job);
            return completed;

            void Accept(AiMessage message)
            {
                if (message.Type == "Warning") { Warn("Worker AI báo cảnh báo; bản dịch chưa có sẽ để trống."); return; }
                if (message.Type == "JobProgress")
                {
                    var p = message.Read<WorkerProgress>();
                    if (p.JobId != jobId || !double.IsFinite(p.Fraction) || p.ProcessedUs < 0) return;
                    progress?.Report(new(Math.Clamp(p.Fraction, 0, 1), p.ProcessedUs, generated.Count,
                        p.Stage is "decode" or "vad" or "asr" or "translate" ? p.Stage : "asr", p.RealtimeFactor));
                    return;
                }
                if (message.Type != "CueFinal") return;
                var item = message.Read<WorkerCue>(); var cue = item.Cue;
                if (item.JobId != jobId || cue is null || string.IsNullOrWhiteSpace(cue.Id) || string.IsNullOrWhiteSpace(cue.SourceText) ||
                    cue.StartUs < 0 || cue.EndUs <= cue.StartUs || cue.EndUs - cue.StartUs > 12_000_000 || cue.Revision < 1 ||
                    string.IsNullOrWhiteSpace(cue.SourceLanguage) || cue.Status is not (SubtitleCueStatus.Final or SubtitleCueStatus.TranslationPending))
                    throw new AiWorkerException("InvalidCue", "Worker trả cue không hợp lệ.");
                if (request.StartUs is { } lower && cue.StartUs < lower || request.EndUs is { } upper && cue.EndUs > upper)
                    throw new AiWorkerException("InvalidCue", "Cue nằm ngoài khoảng đã yêu cầu.");
                if (generated.TryGetValue(cue.Id, out var old) && old.Revision >= cue.Revision) return;
                receivedBytes = checked(receivedBytes + JsonSerializer.SerializeToUtf8Bytes(cue, AiMessage.Json).Length);
                if (receivedBytes > this.options.OutputBudgetBytes / 4 || generated.Count >= this.options.MaximumCues && !generated.ContainsKey(cue.Id))
                    throw new AiWorkerException("OutputLimit", "Phụ đề vượt ngân sách output; đã dừng AI.");
                cue = SubtitleTimeline.Clamp(cue with { EditedByUser = false });
                generated[cue.Id] = cue;
                var effective = SubtitleTimeline.PreserveEdits([cue], edits.Where(e => e.Id == cue.Id || e.StartUs < cue.EndUs && cue.StartUs < e.EndUs));
                foreach (var emitted in effective.Where(c => old is not null || c.StartUs >= lastEmitted))
                { lastEmitted = Math.Max(lastEmitted, emitted.StartUs); cues?.Report(emitted); }
            }
            void Warn(string text) { Warning?.Invoke(text); progress?.Report(new(0, 0, generated.Count, "warning: " + text)); }

            async Task HeartbeatAsync()
            {
                try
                {
                    using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5), this.options.TimeProvider);
                    while (await timer.WaitForNextTickAsync(heartbeats.Token)) await leases.HeartbeatAsync(sourceLease.Id, owner, heartbeats.Token);
                }
                catch (OperationCanceledException) when (heartbeats.IsCancellationRequested) { }
                catch (Exception e) { heartbeatFailure = e; work.Cancel(); }
            }
        }
        catch (OperationCanceledException)
        {
            bool userCancelled = cancellationToken.IsCancellationRequested;
            SubtitleResult partial = Failed(userCancelled ? "Đã hủy tạo phụ đề." : "AI đã dừng; lease hoặc worker không còn khả dụng.");
            if (userCancelled && generated.Count > 0 && source is not null && job is not null)
            {
                try
                {
                    edits = await ReadPreviousEditsAsync(source.Id, CancellationToken.None);
                    var all = SubtitleTimeline.PreserveEdits(generated.Values, edits);
                    string directory = Path.GetDirectoryName(job.OwnedPaths![0])!;
                    partial = await PublishAsync(source, request, all, true, job, directory, CancellationToken.None);
                }
                catch (Exception e) when (e is IOException or InvalidOperationException or JsonException or UnauthorizedAccessException) { partial = Failed("Đã hủy; không đủ tài nguyên để lưu phần phụ đề đã nhận."); }
            }
            if (job is not null)
            {
                if (job.State == JobState.Running) { job = job.TransitionTo(JobState.Cancelling); await SaveJobAsync(job); }
                job = job.TransitionTo(JobState.Cancelled) with { CancelRequested = true, ErrorCode = heartbeatFailure is null ? "Cancelled" : "LeaseLost", OutputId = partial.CuesArtifactId };
                await SaveJobAsync(job);
            }
            return partial;
        }
        catch (Exception e) when (e is IOException or ArgumentException or InvalidOperationException or JsonException or KeyNotFoundException or OverflowException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            if (job is not null) await SaveJobAsync(job.TransitionTo(JobState.Failed) with { ErrorCode = e is AiWorkerException w ? w.Code : "AiFailed" });
            return Failed(e is AiWorkerException a && a.Code is "RuntimeMissing" or "ModelMissing" or "ProfilesExhausted"
                ? a.Message + " Mở Cài đặt > Model & Tài nguyên."
                : "Không tạo được phụ đề. Kiểm tra file nguồn, dung lượng và runtime trong Cài đặt > Model & Tài nguyên. [" + (e is AiWorkerException d ? d.Code : e.GetType().Name) + ": " + e.Message + "]");
        }
        finally
        {
            heartbeats.Cancel(); await heartbeat;
            if (sourceLease is not null) await leases.ReleaseAsync(sourceLease.Id, owner);
        }
    }

    public async Task<IReadOnlyList<SubtitleCue>> LoadCuesAsync(string cuesArtifactId, CancellationToken cancellationToken = default)
    {
        var artifact = await store.ExecuteAsync(s => Task.FromResult(s.FindArtifact(cuesArtifactId) ?? throw new KeyNotFoundException("Không tìm thấy artifact phụ đề.")), cancellationToken);
        artifact.EnsureReady();
        if (artifact.Kind != ArtifactKind.Subtitle || !Path.GetExtension(artifact.Path).Equals(".json", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Artifact không phải cue JSON.");
        var lease = await leases.AcquireAsync(artifact.Id, artifact.Revision, LeaseKind.Ai, owner, cancellationToken: cancellationToken);
        try
        {
            if (new FileInfo(artifact.Path).Length > this.options.OutputBudgetBytes) throw new IOException("Cue JSON vượt ngân sách.");
            await using var input = new FileStream(artifact.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
            using var json = await JsonDocument.ParseAsync(input, cancellationToken: cancellationToken);
            IReadOnlyList<SubtitleCue> list;
            if (json.RootElement.ValueKind == JsonValueKind.Array) list = json.RootElement.Deserialize<SubtitleCue[]>(AiMessage.Json) ?? [];
            else
            {
                var document = json.RootElement.Deserialize<SubtitleDocument>(AiMessage.Json) ?? throw new JsonException();
                if (document.SchemaVersion != 1 || document.SourceArtifactId != artifact.ParentId) throw new JsonException("Sai phiên bản/nguồn của cue JSON.");
                list = document.Cues ?? throw new JsonException("Thiếu danh sách cue.");
            }
            return SubtitleTimeline.Normalize(list);
        }
        finally { await leases.ReleaseAsync(lease.Id, owner); }
    }

    public Task<SubtitleResult> SaveEditsAsync(string baseCuesArtifactId, IReadOnlyList<SubtitleCue> edited,
        bool exportSrt, bool exportVtt, bool exportTxt, CancellationToken cancellationToken = default)
    {
        // Snapshot on the caller's context; neither file IO nor export serialization runs on the UI thread.
        var snapshot = edited.ToArray();
        return Task.Run(() => SaveEditsCoreAsync(baseCuesArtifactId, snapshot, exportSrt, exportVtt, exportTxt, cancellationToken));
    }

    private async Task<SubtitleResult> SaveEditsCoreAsync(string baseId, IReadOnlyList<SubtitleCue> edited,
        bool srt, bool vtt, bool txt, CancellationToken ct)
    {
        // No Activities/RunExclusive: editing must work during a live session or a file AI job.
        var held = new List<OperationLease>();
        Job? job = null;
        using var work = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var heartbeatStop = new CancellationTokenSource();
        Task heartbeat = Task.CompletedTask;
        try
        {
            work.Token.ThrowIfCancellationRequested(); EntityId.Validate(baseId);
            var basis = await store.ExecuteAsync(s => Task.FromResult(s.FindArtifact(baseId) ?? throw new KeyNotFoundException("Không tìm thấy bản phụ đề gốc.")), work.Token);
            basis.EnsureReady();
            if (basis.Kind != ArtifactKind.Subtitle || !Path.GetExtension(basis.Path).Equals(".json", StringComparison.OrdinalIgnoreCase) || basis.ParentId is null)
                throw new ArgumentException("Bản gốc phải là artifact cue JSON có media nguồn.");
            held.Add(await leases.AcquireAsync(basis.Id, basis.Revision, LeaseKind.Ai, owner, cancellationToken: work.Token));
            var source = await store.ExecuteAsync(s => Task.FromResult(s.FindArtifact(basis.ParentId) ?? throw new KeyNotFoundException("Không tìm thấy media nguồn.")), work.Token);
            source.EnsureReady();
            held.Add(await leases.AcquireAsync(source.Id, source.Revision, LeaseKind.Ai, owner, cancellationToken: work.Token));
            heartbeat = KeepAliveAsync();
            var previous = await LoadCuesAsync(baseId, work.Token);
            var cues = SubtitleEdits.Prepare(edited, previous, source.DurationUs, this.options.MaximumCues);
            long receivedBytes = 0;
            foreach (var cue in cues)
            {
                work.Token.ThrowIfCancellationRequested();
                receivedBytes = checked(receivedBytes + JsonSerializer.SerializeToUtf8Bytes(cue, AiMessage.Json).Length);
                if (receivedBytes > this.options.OutputBudgetBytes / 4) throw new IOException("Phụ đề vượt ngân sách output.");
            }
            string jobId = EntityId.New(), directory = Path.Combine(roots.ManagedRoots[0], "Ai", jobId);
            roots.EnsureManagedPath(Path.Combine(directory, "cues.json"));
            if (Directory.Exists(directory)) throw new IOException("Không tái sử dụng thư mục output cũ.");
            var request = new SubtitleRequest(source.Id, "auto", null, "cpu", srt, vtt, txt);
            string[] paths = new[] { "cues.json" }.Concat(Formats(request).Select(f => "subtitles." + f)).Select(f => Path.Combine(directory, f)).ToArray();
            var pending = new Job(jobId, "SubtitleEdits", JobState.Queued, [source.Id, basis.Id], null, 1, 0, false, null, owner, paths);
            // Reserve against the same quota ledger, without triggering deletion of historical versions.
            var decision = await new JobAdmissionService(store, new EditAdmissionCleanup(), quota).TryAdmitAsync(pending, 0, this.options.OutputBudgetBytes,
                [new(Path.GetPathRoot(directory)!, this.disk.FreeBytes(directory), 0, 0, this.options.OutputBudgetBytes)], work.Token);
            if (!decision.Accepted) return Failed("Không đủ dung lượng lưu bản phụ đề mới (" + decision.Reason + ").");
            job = pending.TransitionTo(JobState.Running); await SaveJobAsync(job);
            var result = await PublishAsync(source, request, cues, false, job, directory, work.Token);
            // An authoritative edit snapshot prevents older revisions (including removed merged parts)
            // from reappearing when ReadPreviousEdits aggregates historical AI outputs.
            await store.ExecuteAsync(s => { s.SetSetting(EditSnapshotKey(source.Id), result.CuesArtifactId!); return Task.FromResult(true); });
            await SaveJobAsync(job.TransitionTo(JobState.Succeeded) with { Progress = 1, OutputId = result.CuesArtifactId });
            return result;
        }
        catch (OperationCanceledException)
        {
            if (job is not null) await SaveJobAsync(job.TransitionTo(JobState.Cancelling).TransitionTo(JobState.Cancelled) with { CancelRequested = true });
            return Failed(ct.IsCancellationRequested ? "Đã hủy lưu phụ đề; bản trước được giữ nguyên." : "Không lưu được phụ đề vì lease không còn khả dụng.");
        }
        catch (Exception e) when (e is IOException or ArgumentException or InvalidOperationException or JsonException or KeyNotFoundException or OverflowException or UnauthorizedAccessException)
        {
            if (job is not null) await SaveJobAsync(job.TransitionTo(JobState.Failed) with { ErrorCode = "SubtitleEditsFailed" });
            return Failed("Không lưu được bản phụ đề mới: " + e.Message);
        }
        finally
        {
            heartbeatStop.Cancel(); await heartbeat;
            foreach (var lease in held) await leases.ReleaseAsync(lease.Id, owner);
        }
        async Task KeepAliveAsync()
        {
            try
            {
                using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5), this.options.TimeProvider);
                while (await timer.WaitForNextTickAsync(heartbeatStop.Token))
                    foreach (var lease in held) await leases.HeartbeatAsync(lease.Id, owner, heartbeatStop.Token);
            }
            catch (OperationCanceledException) when (heartbeatStop.IsCancellationRequested) { }
            catch (Exception) { work.Cancel(); }
        }
    }

    private static string EditSnapshotKey(string sourceId) => "ai.subtitleEditSnapshot." + sourceId;

    public Task<SubtitleResult> SaveRecordedCuesAsync(string mediaArtifactId, IReadOnlyList<SubtitleCue> cues,
        bool exportSrt, bool exportVtt, bool exportTxt, CancellationToken cancellationToken = default)
    {
        var snapshot = cues.ToArray();
        return Task.Run(() => SaveRecordedCoreAsync(mediaArtifactId, snapshot, exportSrt, exportVtt, exportTxt, cancellationToken));
    }

    private async Task<SubtitleResult> SaveRecordedCoreAsync(string mediaId, IReadOnlyList<SubtitleCue> input,
        bool srt, bool vtt, bool txt, CancellationToken ct)
    {
        OperationLease? held = null;
        Job? job = null;
        using var work = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var heartbeatStop = new CancellationTokenSource();
        Task heartbeat = Task.CompletedTask;
        try
        {
            work.Token.ThrowIfCancellationRequested(); EntityId.Validate(mediaId);
            // Reject excessive input before normalization can hide duplicate/gap rows.
            if (input.Count > this.options.MaximumCues) throw new ArgumentException("Số cue vượt ngân sách output phụ đề.");
            long bytes = 0;
            foreach (var cue in input)
            {
                bytes = checked(bytes + JsonSerializer.SerializeToUtf8Bytes(cue, AiMessage.Json).Length);
                if (bytes > this.options.OutputBudgetBytes / 4) throw new IOException("Phụ đề vượt ngân sách output.");
            }
            var usable = input.Where(c => c is not null && c.Status is SubtitleCueStatus.Final or SubtitleCueStatus.TranslationPending &&
                !string.IsNullOrWhiteSpace(c.SourceText)).ToArray();
            if (usable.Length == 0) return new(true, null, [], 0, "Không nhận được lời thoại");
            var source = await store.ExecuteAsync(s => Task.FromResult(s.FindArtifact(mediaId) ?? throw new KeyNotFoundException("Không tìm thấy video nguồn.")), work.Token);
            source.EnsureReady();
            if (source.Kind != ArtifactKind.Video || source.DurationUs <= 0 || !File.Exists(source.Path))
                throw new ArgumentException("Video nguồn chưa có thời lượng hoặc không còn trên đĩa.");
            held = await leases.AcquireAsync(source.Id, source.Revision, LeaseKind.Ai, owner, cancellationToken: work.Token);
            heartbeat = KeepAliveAsync(held);
            // Passing the same rows as originals validates without marking AI cues as user edits.
            var cues = SubtitleEdits.Prepare(usable, usable, source.DurationUs, this.options.MaximumCues);
            string jobId = EntityId.New(), directory = Path.Combine(roots.ManagedRoots[0], "Ai", jobId);
            roots.EnsureManagedPath(Path.Combine(directory, "cues.json"));
            if (Directory.Exists(directory)) throw new IOException("Không tái sử dụng thư mục output cũ.");
            var request = new SubtitleRequest(source.Id, "auto", null, "cpu", srt, vtt, txt);
            var paths = new[] { "cues.json" }.Concat(Formats(request).Select(f => "subtitles." + f)).Select(f => Path.Combine(directory, f)).ToArray();
            var pending = new Job(jobId, "RecordedSubtitles", JobState.Queued, [source.Id], null, 1, 0, false, null, owner, paths);
            var decision = await new JobAdmissionService(store, new EditAdmissionCleanup(), quota).TryAdmitAsync(pending, 0, this.options.OutputBudgetBytes,
                [new(Path.GetPathRoot(directory)!, this.disk.FreeBytes(directory), 0, 0, this.options.OutputBudgetBytes)], work.Token);
            if (!decision.Accepted) return Failed("Không đủ dung lượng lưu phụ đề (" + decision.Reason + ").");
            job = pending.TransitionTo(JobState.Running); await SaveJobAsync(job);
            var result = await PublishAsync(source, request, cues, false, job, directory, work.Token);
            await SaveJobAsync(job.TransitionTo(JobState.Succeeded) with { Progress = 1, OutputId = result.CuesArtifactId });
            return result;
        }
        catch (OperationCanceledException)
        {
            if (job is not null) await SaveJobAsync(job.TransitionTo(JobState.Cancelling).TransitionTo(JobState.Cancelled) with { CancelRequested = true });
            return Failed(ct.IsCancellationRequested ? "Đã hủy lưu phụ đề." : "Không lưu được phụ đề vì lease không còn khả dụng.");
        }
        catch (Exception e) when (e is IOException or ArgumentException or InvalidOperationException or JsonException or KeyNotFoundException or OverflowException or UnauthorizedAccessException)
        {
            if (job is not null) await SaveJobAsync(job.TransitionTo(JobState.Failed) with { ErrorCode = "RecordedSubtitlesFailed" });
            return Failed("Không lưu được phụ đề: " + e.Message);
        }
        finally
        {
            heartbeatStop.Cancel(); await heartbeat;
            if (held is not null) await leases.ReleaseAsync(held.Id, owner);
        }
        async Task KeepAliveAsync(OperationLease lease)
        {
            try
            {
                using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5), this.options.TimeProvider);
                while (await timer.WaitForNextTickAsync(heartbeatStop.Token)) await leases.HeartbeatAsync(lease.Id, owner, heartbeatStop.Token);
            }
            catch (OperationCanceledException) when (heartbeatStop.IsCancellationRequested) { }
            catch (Exception) { work.Cancel(); }
        }
    }
    private sealed class EditAdmissionCleanup : ICleanupService
    {
        public Task<CleanupReport> RunAsync(CancellationToken cancellationToken = default) => Task.FromResult(new CleanupReport(0, 0, 0, 0));
        public Task<CleanupOutcome> DeleteAsync(string artifactId, bool ignoreRetention = false, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Lưu phụ đề không xóa phiên bản trước.");
    }

    private async Task<IReadOnlyList<SubtitleCue>> ReadPreviousEditsAsync(string sourceId, CancellationToken ct)
    {
        string? snapshot = await store.ExecuteAsync(s => Task.FromResult(s.GetSetting(EditSnapshotKey(sourceId))), ct);
        if (snapshot is not null)
        {
            var artifact = await store.ExecuteAsync(s => Task.FromResult(s.FindArtifact(snapshot)), ct);
            if (artifact is { State: ArtifactState.Ready, Kind: ArtifactKind.Subtitle } && artifact.ParentId == sourceId && File.Exists(artifact.Path))
            {
                var saved = (await LoadCuesAsync(snapshot, ct)).Where(c => c.EditedByUser).ToArray();
                long savedBytes = 0;
                foreach (var cue in saved) savedBytes = checked(savedBytes + JsonSerializer.SerializeToUtf8Bytes(cue, AiMessage.Json).Length);
                if (saved.Length > this.options.MaximumCues || savedBytes > this.options.OutputBudgetBytes / 4)
                    throw new IOException("Bản sửa phụ đề vượt ngân sách output.");
                return saved;
            }
        }
        var previous = await store.ExecuteAsync(s =>
        {
            var result = new List<MediaArtifact>();
            for (int offset = 0; ; offset += 100)
            {
                var page = s.ListArtifacts(offset);
                result.AddRange(page.Where(a => a.ParentId == sourceId && a.Kind == ArtifactKind.Subtitle && a.State == ArtifactState.Ready && Path.GetExtension(a.Path).Equals(".json", StringComparison.OrdinalIgnoreCase)));
                if (page.Count < 100) break;
            }
            return Task.FromResult(result.OrderByDescending(a => a.CreatedUtc).ToArray());
        }, ct);
        var edits = new List<SubtitleCue>();
        long bytes = 0;
        foreach (var artifact in previous)
        {
            foreach (var cue in (await LoadCuesAsync(artifact.Id, ct)).Where(c => c.EditedByUser))
            {
                // Latest saved generation wins if several historical artifacts hold the same edit.
                if (edits.Any(e => e.Id == cue.Id || e.StartUs < cue.EndUs && cue.StartUs < e.EndUs)) continue;
                bytes = checked(bytes + JsonSerializer.SerializeToUtf8Bytes(cue, AiMessage.Json).Length);
                if (bytes > this.options.OutputBudgetBytes / 4 || edits.Count >= this.options.MaximumCues) throw new IOException("Bản sửa phụ đề vượt ngân sách output.");
                edits.Add(cue);
            }
        }
        return SubtitleTimeline.Normalize(edits);
    }

    private async Task<SubtitleResult> PublishAsync(MediaArtifact source, SubtitleRequest request, IReadOnlyList<SubtitleCue> cues,
        bool partial, Job job, string directory, CancellationToken ct)
    {
        var outputs = new List<(string Format, byte[] Content)> { ("json", JsonSerializer.SerializeToUtf8Bytes(new SubtitleDocument(1, source.Id, partial, cues), AiMessage.Json)) };
        outputs.AddRange(Formats(request).Select(f => (f, SubtitleExporter.ExportUtf8(cues, f))));
        long bytes = outputs.Sum(o => (long)o.Content.Length);
        if (bytes > this.options.OutputBudgetBytes || this.disk.FreeBytes(directory) - bytes < quota.MinimumFreeBytes) throw new IOException("Không đủ ngân sách output phụ đề.");
        var artifacts = outputs.Select(o => new MediaArtifact(EntityId.New(), 1, Path.Combine(directory, o.Format == "json" ? "cues.json" : "subtitles." + o.Format),
            ArtifactOwnership.ManagedTemporary, clock.UtcNow) { ParentId = source.Id, Kind = ArtifactKind.Subtitle, Bytes = o.Content.Length }).ToArray();
        var outputLeases = new List<OperationLease>();
        var created = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool committed = false;
        try
        {
            foreach (var artifact in artifacts) roots.EnsureManagedPath(artifact.Path);
            await store.ExecuteAsync(async s => { await s.AtomicAsync(() => { foreach (var a in artifacts) s.SaveArtifact(a, [new(a.Id, a.Path, a.Ownership)]); return Task.CompletedTask; }); return true; }, ct);
            foreach (var a in artifacts) outputLeases.Add(await leases.AcquireAsync(a.Id, a.Revision, LeaseKind.Finalize, owner, job.Id, ct));
            Directory.CreateDirectory(directory);
            for (int i = 0; i < artifacts.Length; i++)
            {
                roots.EnsureManagedPath(artifacts[i].Path);
                await using var output = new FileStream(artifacts[i].Path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
                created.Add(artifacts[i].Path);
                await output.WriteAsync(outputs[i].Content, ct); await output.FlushAsync(ct); output.Flush(true);
            }
            ct.ThrowIfCancellationRequested();
            await store.ExecuteAsync(async s =>
            {
                await s.AtomicAsync(() =>
                {
                    foreach (var artifact in artifacts)
                    {
                        var finalizing = artifact.TransitionTo(ArtifactState.Finalizing);
                        s.SaveArtifact(finalizing);
                        var ready = new RetentionPolicy(clock).OnReady((finalizing with { IntegrityStatus = IntegrityStatus.Verified }).TransitionTo(ArtifactState.Ready));
                        s.SaveArtifact(ready);
                    }
                    return Task.CompletedTask;
                });
                return true;
            }, ct);
            committed = true;
            return new(!partial, artifacts[0].Id, artifacts.Skip(1).Select((a, i) => new ExportedSubtitle(outputs[i + 1].Format, a.Id, a.Path)).ToArray(), cues.Count,
                partial ? "Đã hủy; đã giữ phụ đề một phần (partial=true)." : null);
        }
        finally
        {
            if (!committed)
            {
                foreach (string path in created) { roots.EnsureManagedPath(path); File.Delete(path); }
                await store.ExecuteAsync(s => { foreach (var a in artifacts) if (s.FindArtifact(a.Id) is { State: ArtifactState.Writing } current) s.SaveArtifact(current.TransitionTo(ArtifactState.Missing)); return Task.FromResult(true); });
            }
            foreach (var lease in outputLeases) await leases.ReleaseAsync(lease.Id, owner);
        }
    }

    private Task SaveJobAsync(Job job) => store.ExecuteAsync(async s =>
    {
        await s.AtomicAsync(() =>
        {
            s.SaveJob(job);
            if (!job.IsActive)
            {
                const string key = "storage.jobReservations.v1";
                var reservations = JsonSerializer.Deserialize<List<JobReservation>>(s.GetSetting(key) ?? "[]") ?? [];
                reservations.RemoveAll(r => r.JobId == job.Id); s.SetSetting(key, JsonSerializer.Serialize(reservations));
            }
            return Task.CompletedTask;
        });
        return true;
    });
    private static IEnumerable<Profile> Profiles(string profile, bool cuda)
    {
        if (profile == "balanced" && cuda) { yield return new(ModelManifest.Turbo, "cuda", "int8_float16"); yield return new(ModelManifest.Turbo, "cuda", "int8"); }
        if (profile != "cpu" && cuda) { yield return new(ModelManifest.Small, "cuda", "int8_float16"); yield return new(ModelManifest.Small, "cuda", "int8"); }
        yield return new(ModelManifest.Small, "cpu", "int8");
    }
    private static IEnumerable<string> Formats(SubtitleRequest r)
    { if (r.ExportSrt) yield return "srt"; if (r.ExportVtt) yield return "vtt"; if (r.ExportTxt) yield return "txt"; }
    private static SubtitleResult Failed(string error) => new(false, null, [], 0, error);
    private static void Validate(SubtitleRequest r)
    {
        if (TranslationEngines.IsCloud(r.TranslationEngine))
            throw new ArgumentException("Engine cloud xử lý ở bước host sau, chưa hỗ trợ cho job file.");
        if (r.Profile is not ("balanced" or "light" or "cpu") || string.IsNullOrWhiteSpace(r.SourceLanguage) || r.SourceLanguage.Length > 12 ||
            !TranslationEngines.IsLocal(r.TranslationEngine) ||
            r.TargetLanguage is not (null or "vi") || r.StartUs is < 0 || r.EndUs is <= 0 || r.EndUs is { } end && end <= (r.StartUs ?? 0))
            throw new ArgumentException("Yêu cầu phụ đề không hợp lệ.");
    }
    private sealed record WorkerCue(string JobId, SubtitleCue? Cue);
    private sealed record WorkerProgress(string JobId, double Fraction, long ProcessedUs, string Stage, double? RealtimeFactor);
}
