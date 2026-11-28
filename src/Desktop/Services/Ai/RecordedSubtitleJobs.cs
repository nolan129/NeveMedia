using System.Diagnostics;
using NeveMedia.Application.Ai;

namespace NeveMedia.Desktop.Services.Ai;

public enum RecordedSubtitleState { NotCreated, Running, Completed, Cancelled, Failed, NoAudio }

public sealed record RecordedSubtitleJob(RecordingArtifact Artifact, bool HasAudio,
    RecordedSubtitleState State = RecordedSubtitleState.NotCreated, string Status = "Chưa tạo",
    SubtitleProgress? Progress = null, TimeSpan Elapsed = default, bool NeedsSetup = false, SubtitleResult? Result = null)
{
    public bool IsBusy => State == RecordedSubtitleState.Running;
}

/// <summary>Session-scoped registry. Jobs never own or wait for the recorder or video sharing.</summary>
public sealed class RecordedSubtitleJobs(
    Func<SubtitleSession> createSession, Func<CancellationToken, Task<AiRuntimeStatus>> probe,
    Func<bool> aiBusy, Func<string> fileEngine, Action<Action> dispatch)
{
    private sealed class Entry(RecordedSubtitleJob snapshot)
    {
        public RecordedSubtitleJob Snapshot = snapshot;
        public CancellationTokenSource? Cancellation;
        public Task Operation = Task.CompletedTask;
    }
    private readonly object gate = new();
    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
    private bool closed;
    public Func<IDisposable?>? ReserveAi { get; set; }
    public event Action<string>? Changed;
    public event Action<RecordedSubtitleJob>? Finished;
    public bool IsBusy { get { lock (gate) return entries.Values.Any(e => e.Snapshot.IsBusy); } }
    public RecordedSubtitleJob Register(RecordingArtifact artifact, bool hasAudio)
    {
        lock (gate)
        {
            if (!entries.TryGetValue(artifact.Id, out var entry))
                entries.Add(artifact.Id, entry = new(new(artifact, hasAudio,
                    hasAudio ? RecordedSubtitleState.NotCreated : RecordedSubtitleState.NoAudio,
                    hasAudio ? "Chưa tạo" : "Bản quay không có âm thanh nên không tạo được phụ đề")));
            return entry.Snapshot;
        }
    }
    public RecordedSubtitleJob? Find(string id) { lock (gate) return entries.GetValueOrDefault(id)?.Snapshot; }
    public Task Completion(string id) { lock (gate) return entries.GetValueOrDefault(id)?.Operation ?? Task.CompletedTask; }
    // Called on the UI context. Busy admission and ownership are synchronous; all AI work is background.
    public void Start(string id)
    {
        Entry entry;
        lock (gate)
        {
            if (closed || !entries.TryGetValue(id, out entry!) || !entry.Snapshot.HasAudio || entry.Snapshot.IsBusy) return;
            IDisposable? reservation = null;
            if (IsBusy || aiBusy() || ReserveAi is not null && (reservation = ReserveAi()) is null)
            {
                entry.Snapshot = entry.Snapshot with { State = RecordedSubtitleState.Failed, NeedsSetup = false,
                    Status = "AI đang bận phụ đề Trực tiếp hoặc một job file khác. Hãy dừng hoặc chờ tác vụ đó rồi thử lại." };
                Publish(entry, true); return;
            }
            var engine = fileEngine();
            entry.Cancellation = new();
            entry.Snapshot = entry.Snapshot with { State = RecordedSubtitleState.Running, Status = "Đang tạo…",
                Progress = new(0, 0, 0, "Kiểm tra model/runtime"), Elapsed = TimeSpan.Zero, NeedsSetup = false, Result = null };
            var cancellation = entry.Cancellation;
            entry.Operation = Task.Run(() => RunAsync(entry, engine, cancellation, reservation));
        }
        Publish(entry);
    }
    public void StartAutomatically(string id, bool enabled)
    {
        if (enabled && Find(id) is { HasAudio: true, State: RecordedSubtitleState.NotCreated }) Start(id);
    }
    public void Cancel(string id)
    {
        lock (gate)
        {
            if (!entries.TryGetValue(id, out var entry) || !entry.Snapshot.IsBusy) return;
            entry.Cancellation?.Cancel();
            entry.Snapshot = entry.Snapshot with { Status = "Đang hủy…" }; Publish(entry);
        }
    }
    private async Task RunAsync(Entry entry, string engine, CancellationTokenSource cancellation, IDisposable? reservation)
    {
        var clock = Stopwatch.StartNew();
        using var timerStop = new CancellationTokenSource();
        var ticker = TickAsync();
        SubtitleSession? session = null;
        RecordedSubtitleJob outcome = entry.Snapshot;
        void UpdateSession(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            lock (gate) entry.Snapshot = entry.Snapshot with { Progress = session!.Progress, Elapsed = clock.Elapsed };
            Publish(entry);
        }
        try
        {
            var capability = await probe(cancellation.Token).ConfigureAwait(false);
            cancellation.Token.ThrowIfCancellationRequested();
            session = createSession();
            session.SourceArtifactId = entry.Snapshot.Artifact.Id;
            session.SourceLanguage = SubtitleSourceLanguage.Auto; session.TargetLanguage = SubtitleTargetLanguage.Vietnamese;
            session.TranslationEngine = engine;
            session.Profile = capability.CudaAvailable ? SubtitleProfile.Balanced : SubtitleProfile.Cpu;
            session.ExportSrt = session.ExportVtt = session.ExportTxt = true;
            session.PropertyChanged += UpdateSession;
            await session.GenerateAsync(cancellation.Token).ConfigureAwait(false);
            cancellation.Token.ThrowIfCancellationRequested();
            outcome = entry.Snapshot with
            {
                State = session.Completed ? RecordedSubtitleState.Completed : RecordedSubtitleState.Failed,
                Status = session.Completed ? $"Đã tạo xong phụ đề ({session.Result!.CueCount} câu)" +
                    (session.HasWarning ? " · " + session.Warning : "") : session.Status,
                Result = session.Result, NeedsSetup = session.NeedsSetup || !session.Completed && SetupRelated(session.Status)
            };
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        { outcome = entry.Snapshot with { State = RecordedSubtitleState.Cancelled, Status = "Đã hủy tạo phụ đề", NeedsSetup = false }; }
        catch (Exception error)
        { outcome = entry.Snapshot with { State = RecordedSubtitleState.Failed, Status = "Không tạo được phụ đề: " + error.Message, NeedsSetup = SetupRelated(error.Message) }; }
        finally
        {
            if (session is not null) session.PropertyChanged -= UpdateSession;
            timerStop.Cancel(); await ticker.ConfigureAwait(false);
            reservation?.Dispose();
            lock (gate)
            {
                entry.Snapshot = outcome with { Progress = session?.Progress ?? entry.Snapshot.Progress, Elapsed = clock.Elapsed };
                entry.Cancellation = null; cancellation.Dispose();
                // Capture completion before another Start can replace this artifact's snapshot.
                Publish(entry, true);
            }
        }
        async Task TickAsync()
        {
            try
            {
                using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
                while (await timer.WaitForNextTickAsync(timerStop.Token).ConfigureAwait(false))
                {
                    lock (gate) entry.Snapshot = entry.Snapshot with { Elapsed = clock.Elapsed };
                    Publish(entry);
                }
            }
            catch (OperationCanceledException) when (timerStop.IsCancellationRequested) { }
        }
    }
    private static bool SetupRelated(string message) => new[] { "model", "runtime", "Python" }
        .Any(word => message.Contains(word, StringComparison.OrdinalIgnoreCase));
    private void Publish(Entry entry, bool finished = false)
    {
        RecordedSubtitleJob snapshot;
        lock (gate) snapshot = entry.Snapshot;
        dispatch(() => { Changed?.Invoke(snapshot.Artifact.Id); if (finished) Finished?.Invoke(snapshot); });
    }
    public Task ShutdownAsync()
    {
        lock (gate)
        {
            closed = true;
            foreach (var entry in entries.Values) entry.Cancellation?.Cancel();
            return Task.WhenAll(entries.Values.Select(e => e.Operation));
        }
    }
}
