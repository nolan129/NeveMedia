using System.Buffers.Binary;
using System.Text;
using NeveMedia.Application.Sharing;
using NeveMedia.Desktop.Services;
using NeveMedia.Desktop.ViewModels;
using NeveMedia.Domain;

namespace NeveMedia.Windows.Tests;

public sealed class DesktopIntegrationTests
{
    private static RecordingArtifact Artifact() => new(EntityId.New(), @"C:\Videos\ready.mp4", 1_000_000, 200, 1280, 720, false);
    [Fact]
    public async Task CopyAndSavePublishesSavedIdentityInOrder()
    {
        var original = Artifact(); var saved = Artifact();
        var sharing = new ScriptedSharing { SaveReceipt = new(true, false, saved.Path, saved) };
        var receipt = await new ResultActions(sharing, new Interaction()).CopyAndSave(original);
        Assert.True(receipt.Completed); Assert.Same(saved, sharing.Copied);
        Assert.Equal(["save", "copy"], sharing.Calls);
    }
    [Fact]
    public async Task CancelSaveLeavesClipboardUntouched()
    {
        var sharing = new ScriptedSharing { SaveReceipt = new(false, false) };
        Assert.False((await new ResultActions(sharing, new Interaction()).CopyAndSave(Artifact())).Completed);
        Assert.Equal(["save"], sharing.Calls); Assert.Null(sharing.Copied);
    }
    [Fact]
    public async Task SuccessfulSaveWithoutSavedIdentityCannotCopyOriginalByMistake()
    {
        var sharing = new ScriptedSharing { SaveReceipt = new(true, false, @"C:\saved.mp4") };
        await Assert.ThrowsAsync<InvalidOperationException>(() => new ResultActions(sharing, new Interaction()).CopyAndSave(Artifact()));
        Assert.Equal(["save"], sharing.Calls);
    }
    [Fact]
    public async Task ClipboardFailureAfterSavePropagatesWithoutAnotherSave()
    {
        var saved = Artifact(); var sharing = new ScriptedSharing { SaveReceipt = new(true, false, saved.Path, saved), FailCopy = true };
        await Assert.ThrowsAsync<IOException>(() => new ResultActions(sharing, new Interaction()).CopyAndSave(Artifact()));
        Assert.Equal(["save", "copy"], sharing.Calls); Assert.Same(saved, sharing.Copied);
    }
    [Theory]
    [InlineData(24)] [InlineData(168)]
    public async Task ExtensionUsesNewContract(int hours)
    {
        var sharing = new ScriptedSharing();
        await new ResultActions(sharing, new Interaction()).Extend(Artifact(), TimeSpan.FromHours(hours));
        Assert.Equal(TimeSpan.FromHours(hours), sharing.Extension);
    }
    [Fact]
    public void InvalidExtensionNeverReachesController()
    {
        var sharing = new ScriptedSharing();
        Assert.Throws<ArgumentOutOfRangeException>(() => { _ = new ResultActions(sharing, new Interaction()).Extend(Artifact(), TimeSpan.FromHours(1)); });
        Assert.Null(sharing.Extension);
    }
    [Fact]
    public async Task RejectedDeleteNeitherClosesPreviewNorDeletes()
    {
        var sharing = new ScriptedSharing(); var ui = new Interaction(); var closed = false;
        Assert.False(await new ResultActions(sharing, ui).Delete(Artifact(), () => closed = true));
        Assert.False(closed); Assert.Empty(sharing.Calls); Assert.Equal("ConfirmDeleteTemporary", ui.LastConfirmation);
    }
    [Fact]
    public async Task ConfirmedDeleteClosesDecoderAndLeaseBeforeCleanup()
    {
        var sharing = new ScriptedSharing(); var ui = new Interaction { Answer = true };
        Assert.True(await new ResultActions(sharing, ui).Delete(Artifact(), () => sharing.Calls.Add("close-preview")));
        Assert.Equal(["close-preview", "delete"], sharing.Calls);
    }
    [Fact]
    public async Task DeferredDeletionIsNotReportedAsDeleted()
    {
        var sharing = new ScriptedSharing { FailDelete = true };
        await Assert.ThrowsAsync<InvalidOperationException>(() => new ResultActions(sharing, new Interaction { Answer = true }).Delete(Artifact(), () => { }));
        Assert.Equal(["delete"], sharing.Calls);
    }
    [Fact]
    public async Task LeavingPreviewWhileLeaseIsBeingAcquiredDisposesLateLease()
    {
        var pending = new TaskCompletionSource<IDisposable>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var lifetime = new ResultPreviewLease(_ => pending.Task);
        var opening = lifetime.Open(Artifact()); lifetime.Dispose();
        var lease = new CountingLease(); pending.SetResult(lease);
        Assert.False(await opening); Assert.False(lifetime.IsHeld); Assert.Equal(1, lease.Releases);
    }
    [Fact]
    public async Task NewPreviewSupersedesOldAcquireAndReleasesExactlyOnce()
    {
        var old = new TaskCompletionSource<IDisposable>(TaskCreationOptions.RunContinuationsAsynchronously);
        var latest = new CountingLease(); var stale = new CountingLease(); var count = 0;
        using var lifetime = new ResultPreviewLease(_ => ++count == 1 ? old.Task : Task.FromResult<IDisposable>(latest));
        var first = lifetime.Open(Artifact()); Assert.True(await lifetime.Open(Artifact()));
        old.SetResult(stale); Assert.False(await first); Assert.Equal(1, stale.Releases);
        lifetime.Dispose(); lifetime.Dispose(); Assert.Equal(1, latest.Releases);
    }
    [Fact]
    public async Task ManualAndAutomaticReadyDeliveryRunAfterActionOnce()
    {
        var gate = new RecordingCompletionGate(); var artifact = Artifact(); var calls = 0;
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task Complete(RecordingArtifact _) { Interlocked.Increment(ref calls); return finish.Task; }
        var manual = gate.Run(artifact, Complete); var automatic = gate.Run(artifact, Complete);
        Assert.Same(manual, automatic); finish.SetResult(); await Task.WhenAll(manual, automatic);
        Assert.Equal(1, calls);
    }
    [Fact]
    public async Task SeparateReadyArtifactsHaveSeparateCompletionActions()
    {
        var gate = new RecordingCompletionGate(); var calls = 0;
        Task Complete(RecordingArtifact _) { Interlocked.Increment(ref calls); return Task.CompletedTask; }
        await Task.WhenAll(gate.Run(Artifact(), Complete), gate.Run(Artifact(), Complete)); Assert.Equal(2, calls);
    }
    [Fact]
    public async Task RecordingDefaultsNeverOptIntoClipboardAutomatically()
    {
        using var f = new SharingFixture(); var prefs = new MainRecordingPreferences(f.Store, f.Sharing);
        Assert.Equal(AfterRecordingAction.ShowResult, (await prefs.Load()).Action);
        await f.Store.ExecuteAsync(s => { s.SetSetting(MainRecordingPreferences.ActionSetting, "999"); return Task.FromResult(true); });
        Assert.Equal(AfterRecordingAction.ShowResult, (await prefs.Load()).Action);
    }
    [Fact]
    public async Task RecordingActionAndDirectorySurvivePreferenceReload()
    {
        using var f = new SharingFixture(); var prefs = new MainRecordingPreferences(f.Store, f.Sharing);
        await prefs.SetDirectory(f.Root); await prefs.SetAction(AfterRecordingAction.AutoCopyAndSave);
        var loaded = await new MainRecordingPreferences(f.Store, f.Sharing).Load();
        Assert.Equal(AfterRecordingAction.AutoCopyAndSave, loaded.Action); Assert.Equal(f.Root, loaded.SaveDirectory);
    }
    [Fact]
    public async Task AutoSaveCannotBeEnabledWithoutDirectory()
    {
        using var f = new SharingFixture(); var prefs = new MainRecordingPreferences(f.Store, f.Sharing);
        await Assert.ThrowsAsync<InvalidOperationException>(() => prefs.SetAction(AfterRecordingAction.AutoSave));
        Assert.Equal(AfterRecordingAction.ShowResult, (await prefs.Load()).Action);
    }
    [Fact]
    public async Task LegacyActivateFrameStillWorks()
    { Assert.Null(await SingleInstance.ReadRequestAsync(new MemoryStream(SingleInstance.EncodeRequest(null)))); }
    [Fact]
    public async Task UnicodeAbsoluteFileActivationRoundTrips()
    {
        using var f = new SharingFixture(); await File.WriteAllTextAsync(f.SavePath, "video");
        var frame = SingleInstance.EncodeRequest(f.SavePath);
        Assert.Equal(f.SavePath, await SingleInstance.ReadRequestAsync(new MemoryStream(frame)));
    }
    [Theory]
    [InlineData(-1)] [InlineData(0)] [InlineData(131073)]
    public async Task ActivationRejectsUnboundedPayloadBeforeReadingIt(int size)
    {
        var frame = new byte[12]; "openfile"u8.CopyTo(frame); BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(8), size);
        await Assert.ThrowsAsync<InvalidDataException>(() => SingleInstance.ReadRequestAsync(new MemoryStream(frame)));
    }
    [Fact]
    public async Task ActivationRejectsUnknownCommand()
    { await Assert.ThrowsAsync<InvalidDataException>(() => SingleInstance.ReadRequestAsync(new MemoryStream("notvalid"u8.ToArray()))); }
    [Fact]
    public async Task ActivationRevalidatesFileExistenceOnReceiver()
    {
        using var f = new SharingFixture(); await File.WriteAllTextAsync(f.SavePath, "video");
        var frame = SingleInstance.EncodeRequest(f.SavePath); File.Delete(f.SavePath);
        await Assert.ThrowsAsync<FileNotFoundException>(() => SingleInstance.ReadRequestAsync(new MemoryStream(frame)));
    }
    [Fact]
    public void ActivationRejectsRelativeOrExcessivelyLongPath()
    {
        Assert.Throws<ArgumentException>(() => SingleInstance.EncodeRequest("video.mp4"));
        Assert.Throws<ArgumentException>(() => SingleInstance.EncodeRequest("C:\\" + new string('a', 32768)));
    }
    [Fact]
    public async Task ActivationRejectsInvalidUtf8()
    {
        var frame = new byte[13]; "openfile"u8.CopyTo(frame);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(8), 1); frame[12] = 0xff;
        await Assert.ThrowsAsync<DecoderFallbackException>(() => SingleInstance.ReadRequestAsync(new MemoryStream(frame)));
    }
    private static byte[] ShellFrame(string json)
    {
        var text = System.Text.Encoding.UTF8.GetBytes(json);
        var frame = new byte[12 + text.Length]; "shellcmd"u8.CopyTo(frame);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(8), text.Length); text.CopyTo(frame, 12);
        return frame;
    }
    [Fact]
    public async Task ShellCommandCarriesFileAndRange()
    {
        using var f = new SharingFixture(); await File.WriteAllTextAsync(f.SavePath, "video");
        // Same shape as the Rust player writes (rust/nm-app/src/ipc.rs, requests_are_valid_json).
        var json = $"{{\"action\":\"editor\",\"file\":{System.Text.Json.JsonSerializer.Serialize(f.SavePath)},\"tab\":\"trim\",\"startUs\":1,\"endUs\":2,\"durationUs\":9}}";
        var (path, command) = await SingleInstance.ReadAsync(new MemoryStream(ShellFrame(json)));
        Assert.Null(path);
        Assert.Equal(new ShellRequest("editor", f.SavePath, "trim", 1, 2, 9), command);
        Assert.Equal(new ShellRequest("live"), (await SingleInstance.ReadAsync(new MemoryStream(ShellFrame("{\"action\":\"live\"}")))).Command);
        Assert.Equal(new ShellRequest("subtitles", Tab: "live"), (await SingleInstance.ReadAsync(new MemoryStream(ShellFrame("{\"action\":\"subtitles\",\"tab\":\"live\"}")))).Command);
    }
    [Theory]
    [InlineData("{}")] [InlineData("null")] [InlineData("[")] [InlineData("{\"action\":\"delete\"}")] [InlineData("{\"action\":\"settings\",\"tab\":\"x\"}")]
    [InlineData("{\"action\":\"export-subtitled\"}")] [InlineData("{\"action\":\"editor\",\"startUs\":5}")] [InlineData("{\"action\":\"editor\",\"startUs\":5,\"endUs\":5}")]
    public async Task ShellCommandRejectsAnythingUnexpected(string json)
    { await Assert.ThrowsAsync<InvalidDataException>(() => SingleInstance.ReadAsync(new MemoryStream(ShellFrame(json)))); }
    [Fact]
    public async Task ShellCommandRejectsMissingFile()
    { await Assert.ThrowsAsync<FileNotFoundException>(() => SingleInstance.ReadAsync(new MemoryStream(ShellFrame("{\"action\":\"editor\",\"file\":\"C:\\\\khong-co.mp4\"}")))); }
    [Fact]
    public async Task SecondInstanceForwardsPathAfterMalformedClient()
    {
        using var f = new SharingFixture(); await File.WriteAllTextAsync(f.SavePath, "video");
        var scope = Guid.NewGuid().ToString();
        var ready = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var activated = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = new ManualResetEventSlim();
        var primaryTask = Task.Run(() =>
        {
            using var primary = new SingleInstance(scope);
            Assert.True(primary.IsPrimary); primary.Listen(path => activated.TrySetResult(path));
            ready.SetResult(primary.PipeName); stop.Wait();
        });
        try
        {
            var pipe = await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
            using var secondary = await Task.Run(() => new SingleInstance(scope));
            Assert.False(secondary.IsPrimary);
            using (var malformed = new System.IO.Pipes.NamedPipeClientStream(".", pipe,
                System.IO.Pipes.PipeDirection.Out, System.IO.Pipes.PipeOptions.Asynchronous | System.IO.Pipes.PipeOptions.CurrentUserOnly))
            {
                await malformed.ConnectAsync(2000); await malformed.WriteAsync("notvalid"u8.ToArray());
            }
            Assert.True(await secondary.ActivateExisting(f.SavePath));
            Assert.Equal(f.SavePath, await activated.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        finally { stop.Set(); await primaryTask.WaitAsync(TimeSpan.FromSeconds(10)); }
    }
    [Theory]
    [InlineData("record")] [InlineData("exit")]
    public async Task TrayCommandsAreAccepted(string action) =>
        Assert.Equal(new ShellRequest(action), (await SingleInstance.ReadAsync(new MemoryStream(ShellFrame($"{{\"action\":\"{action}\"}}")))).Command);
    [Fact]
    public async Task ListeningStopsBeforeAnIdleExitAndCanResume()
    {
        var scope = Guid.NewGuid().ToString();
        int activations = 0;
        SingleInstance primary = null!;
        using var ready = new ManualResetEventSlim(); using var stop = new ManualResetEventSlim();
        // The mutex belongs to the thread that took it, so that thread has to stay.
        var owner = new Thread(() => { using (primary = new SingleInstance(scope)) { ready.Set(); stop.Wait(); } });
        owner.Start(); ready.Wait();
        primary.Listen(() => Interlocked.Increment(ref activations));
        using var client = await Task.Run(() => new SingleInstance(scope));
        Assert.True(await client.ActivateExisting(null, TimeSpan.FromSeconds(5)));
        await primary.StopListeningAsync();
        Assert.False(await client.ActivateExisting(null, TimeSpan.FromMilliseconds(300)));
        Assert.Equal(1, activations);
        primary.Listen(() => Interlocked.Increment(ref activations));
        Assert.True(await client.ActivateExisting(null, TimeSpan.FromSeconds(5)));
        Assert.Equal(2, activations);
        stop.Set(); owner.Join();
    }
    [Fact]
    public void IdleCountdownNeedsAnUninterruptedQuietPeriod()
    {
        var countdown = new IdleExit.Countdown(TimeSpan.FromSeconds(10), 0);
        Assert.False(countdown.Due(true, 9_999)); Assert.True(countdown.Due(true, 10_000));
        Assert.False(countdown.Due(false, 12_000)); Assert.False(countdown.Due(true, 21_999)); Assert.True(countdown.Due(true, 22_000));
        countdown.Restart(22_000); Assert.False(countdown.Due(true, 31_999));
        countdown.Grace = TimeSpan.FromMinutes(5); Assert.False(countdown.Due(true, 60_000)); Assert.True(countdown.Due(true, 322_000));
        // Busy right now is never idle, whatever the clock says.
        countdown.Grace = TimeSpan.Zero; Assert.False(countdown.Due(false, 999_999));
    }
    [Fact]
    public async Task TrayAgentAttachesAndKeepsCommandsInOrder()
    {
        string name = "NeveMedia.Tray.Test." + Guid.NewGuid().ToString("N");
        var received = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var stop = new CancellationTokenSource();
        Task? tray = null; Mutex? alive = null; int starts = 0;
        // Reads like rust/nm-app/src/ipc.rs, read_tray_command.
        async Task Serve()
        {
            while (!stop.IsCancellationRequested)
            {
                await using var server = new System.IO.Pipes.NamedPipeServerStream(name, System.IO.Pipes.PipeDirection.InOut, 1,
                    System.IO.Pipes.PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.Asynchronous);
                await server.WaitForConnectionAsync(stop.Token);
                var header = new byte[5]; await server.ReadExactlyAsync(header, stop.Token);
                var text = new byte[BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(1))]; await server.ReadExactlyAsync(text, stop.Token);
                received.Enqueue((char)header[0] + Encoding.UTF8.GetString(text));
                await server.WriteAsync(new byte[] { 1 }, stop.Token);
            }
        }
        var agent = new TrayAgent(name, attached =>
        {
            Assert.Equal(Environment.ProcessId, attached); starts++;
            alive = new Mutex(false, "Local\\" + name); tray = Task.Run(Serve); return true;
        });
        Assert.True(await agent.ConnectAsync());
        agent.SetText("Đang quay"); agent.Hint("ẩn"); agent.Warn("lỗi"); await agent.QuitAsync();
        Assert.Equal(["A", "TĐang quay", "Hẩn", "Wlỗi", "Q"], received); Assert.Equal(1, starts);
        stop.Cancel();
        try { await tray!; } catch (OperationCanceledException) { }
        alive!.Dispose();
        Assert.False(await new TrayAgent(name, _ => false).ConnectAsync()); // no player installed
    }
    [Fact]
    public void OnlyOneExistingFileIsHandedToThePlayer()
    {
        var folder = Directory.CreateTempSubdirectory("nm-handoff-").FullName;
        try
        {
            string video = Path.Combine(folder, "phim tiếng Việt.mp4"), player = Path.Combine(folder, PlayerHandoff.PlayerExe);
            File.WriteAllText(video, "x");
            Assert.Null(PlayerHandoff.Plan([video], folder)); // no player installed: this application opens it
            File.WriteAllText(player, "x");
            Assert.Equal((player, video), PlayerHandoff.Plan([video], folder));
            foreach (string[] args in new string[][] { [], ["--tray"], ["--tray", video], [video, video], ["phim tiếng Việt.mp4"], [Path.Combine(folder, "missing.mp4")], [folder], [""] })
                Assert.Null(PlayerHandoff.Plan(args, folder));
        }
        finally { Directory.Delete(folder, true); }
    }
    private sealed class CountingLease : IDisposable { public int Releases; public void Dispose() => Releases++; }
    private sealed class Interaction : IUserInteraction
    {
        public bool Answer; public string? LastConfirmation;
        public bool Confirm(string messageKey) { LastConfirmation = messageKey; return Answer; }
        public string? ChooseSavePath() => null;
        public void ShowMain() { }
    }
    private sealed class ScriptedSharing : ISharingController
    {
        public List<string> Calls { get; } = [];
        public ShareReceipt SaveReceipt { get; init; } = new(false, false);
        public RecordingArtifact? Copied; public TimeSpan? Extension; public bool FailCopy, FailDelete;
        public RetentionInfo GetRetention(RecordingArtifact artifact) => new(DateTimeOffset.UtcNow.AddDays(1), true);
        public Task<ShareReceipt> CopyForSend(RecordingArtifact artifact)
        {
            Calls.Add("copy"); Copied = artifact;
            if (FailCopy) throw new IOException("Clipboard busy; saved artifact remains.");
            return Task.FromResult(new ShareReceipt(true, false));
        }
        public Task<ShareReceipt> SaveAs(RecordingArtifact artifact) { Calls.Add("save"); return Task.FromResult(SaveReceipt); }
        public ShareDragPayload DragPayload(RecordingArtifact artifact) => throw new NotSupportedException();
        public Task DeleteTemporary(RecordingArtifact artifact)
        { Calls.Add("delete"); if (FailDelete) throw new InvalidOperationException("ForeignReference"); return Task.CompletedTask; }
        public Task<RetentionInfo> ExtendRetention(RecordingArtifact artifact) => ExtendRetention(artifact, TimeSpan.FromHours(24));
        public Task<RetentionInfo> ExtendRetention(RecordingArtifact artifact, TimeSpan extension)
        { Extension = extension; return Task.FromResult(new RetentionInfo(DateTimeOffset.UtcNow + extension, true)); }
        public Task<ShareReceipt> CopyPath(RecordingArtifact artifact) => throw new NotSupportedException();
        public Task<ShareReceipt> OpenLocation(RecordingArtifact artifact) => throw new NotSupportedException();
    }
}
