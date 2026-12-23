using System.Threading.Channels;
using NeveMedia.Application;
using NeveMedia.Application.Recording;
using NeveMedia.Application.Sharing;
using NeveMedia.Desktop.ViewModels;
using NeveMedia.Domain;
using NeveMedia.Infrastructure.Windows.Sharing;

namespace NeveMedia.Windows.Tests;

public sealed class SettingsIntegrationTests
{
    [Fact]
    public async Task FreshSettingsDefaultToShowResult24Hours2GiBAndStartupOffWithoutWritingRegistry()
    {
        using var f = new SharingFixture(); var values = new StartupValues();
        var prefs = new MainRecordingPreferences(f.Store, f.Sharing, startup: new WindowsStartupRegistration(values, f.SavePath));
        var current = await prefs.Load();
        Assert.Equal(AfterRecordingAction.ShowResult, current.Action); Assert.Equal(24, current.RetentionHours);
        Assert.Equal(QuotaPolicy.DefaultQuotaBytes, current.QuotaBytes); Assert.False(current.StartupEnabled);
        Assert.Equal(0, values.Writes); Assert.Equal(0, values.Removals);
    }
    [Fact]
    public async Task StorageSettingsPersistReloadAndApplyToFutureSessions()
    {
        using var f = new SharingFixture(); TemporaryStorageOptions? applied = null;
        var prefs = new MainRecordingPreferences(f.Store, f.Sharing, value => applied = value);
        var expected = new TemporaryStorageOptions(48, 4 * TemporaryStorageOptions.BytesPerGiB);
        await prefs.SetStorage(expected); Assert.Equal(expected, applied);
        applied = null;
        var reloaded = new MainRecordingPreferences(f.Store, f.Sharing, value => applied = value);
        await reloaded.InitializeStorage(); Assert.Equal(expected, applied);
        var current = await reloaded.Load(); Assert.Equal(48, current.RetentionHours); Assert.Equal(expected.QuotaBytes, current.QuotaBytes);
    }
    [Fact]
    public async Task ChangingRetentionDoesNotTouchExistingArtifactDeadlines()
    {
        using var f = new SharingFixture(); var old = await f.AddAsync(retention: TimeSpan.FromDays(10));
        var prefs = new MainRecordingPreferences(f.Store, f.Sharing);
        await prefs.SetStorage(new(48)); await prefs.SetStorage(new(24));
        Assert.Equal(old.RetainUntilUtc, (await f.Sharing.GetArtifactAsync(old.Id)).RetainUntilUtc);
        Assert.True(File.Exists(old.Path));
    }
    [Theory]
    [InlineData(1, 2)] [InlineData(24, 0)] [InlineData(48, 1025)]
    public async Task InvalidStorageSettingsDoNotCommitOrReconfigure(int hours, int gib)
    {
        using var f = new SharingFixture(); var configured = false;
        var prefs = new MainRecordingPreferences(f.Store, f.Sharing, _ => configured = true);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => prefs.SetStorage(new(hours, gib * TemporaryStorageOptions.BytesPerGiB)));
        Assert.False(configured); Assert.Equal(24, (await prefs.Load()).RetentionHours);
        Assert.Equal(QuotaPolicy.DefaultQuotaBytes, (await prefs.Load()).QuotaBytes);
    }
    [Theory]
    [InlineData(24)] [InlineData(48)] [InlineData(168)]
    public async Task NewRecordingGrantsConfiguredRetentionFromReadyAndRetainsSource(int hours)
    {
        using var f = new SharingFixture(); var backend = new Backend();
        await using var service = Service(f, backend, new(hours));
        await service.StartAsync(new(EntityId.New(), "monitor", "quickSend", 133_000));
        f.Clock.UtcNow = f.Clock.UtcNow.AddHours(2);
        var ready = (await service.StopAsync())!;
        Assert.Equal(f.Clock.UtcNow.AddHours(hours), ready.RetainUntilUtc);
        var artifacts = await f.Store.ExecuteAsync(s => Task.FromResult(s.ListArtifacts()));
        var source = Assert.Single(artifacts, a => a.ParentId == ready.Id);
        Assert.Equal(ready.RetainUntilUtc, source.RetainUntilUtc);
    }
    [Fact]
    public async Task ChangingOptionsDuringRecordingDoesNotShortenItsCapturedPolicy()
    {
        using var f = new SharingFixture(); var selected = new TemporaryStorageOptions(48);
        var prefs = new MainRecordingPreferences(f.Store, f.Sharing, value => selected = value);
        await prefs.SetStorage(selected);
        await using var first = Service(f, new Backend(), selected);
        await first.StartAsync(new(EntityId.New(), "monitor", "quickSend", 133_000));
        await prefs.SetStorage(new(24));
        var original = (await first.StopAsync())!; Assert.Equal(f.Clock.UtcNow.AddHours(48), original.RetainUntilUtc);
        await using var second = Service(f, new Backend(), selected);
        await second.StartAsync(new(EntityId.New(), "monitor", "quickSend", 133_000));
        var newer = (await second.StopAsync())!; Assert.Equal(f.Clock.UtcNow.AddHours(24), newer.RetainUntilUtc);
        Assert.Equal(original.RetainUntilUtc, (await f.Sharing.GetArtifactAsync(original.Id)).RetainUntilUtc);
    }
    [Fact]
    public async Task ChangedQuotaAffectsNextAdmissionAndNeverDeletesOldFiles()
    {
        using var f = new SharingFixture(); var old = await f.AddAsync(); var options = new TemporaryStorageOptions();
        var prefs = new MainRecordingPreferences(f.Store, f.Sharing, value => options = value);
        var gib = TemporaryStorageOptions.BytesPerGiB;
        await prefs.SetStorage(new(24, gib));
        var admission = new JobAdmissionService(f.Store, f.Cleanup, new QuotaPolicy(options.QuotaBytes));
        var refused = await admission.TryAdmitAsync(Job(), gib, gib, [new("volume", 20 * gib, 0, gib, gib)]);
        Assert.False(refused.Accepted); Assert.True(File.Exists(old.Path));
        await prefs.SetStorage(new(24, 4 * gib));
        admission = new(f.Store, f.Cleanup, new QuotaPolicy(options.QuotaBytes));
        Assert.True((await admission.TryAdmitAsync(Job(), gib, gib, [new("volume", 20 * gib, 0, gib, gib)])).Accepted);
    }
    [Fact]
    public void CleanupDefaultsOnlyExpiredCandidatesAndRequiresExplicitSelectionForRetained()
    {
        var retained = new CleanupSelectionRow(new(EntityId.New(), @"C:\retained.mp4", DateTimeOffset.UtcNow.AddDays(1), true, null));
        var expired = new CleanupSelectionRow(new(EntityId.New(), @"C:\expired.mp4", DateTimeOffset.UtcNow.AddDays(-1), false, null));
        var leased = new CleanupSelectionRow(new(EntityId.New(), @"C:\leased.mp4", DateTimeOffset.UtcNow, false, "Leased"));
        Assert.Equal([expired.Candidate.ArtifactId], CleanupSelectionRow.SelectedIds([retained, expired, leased]));
        retained.IsSelected = true; leased.IsSelected = true;
        Assert.Equal([retained.Candidate.ArtifactId, expired.Candidate.ArtifactId], CleanupSelectionRow.SelectedIds([retained, expired, leased]));
        retained.IsSelected = expired.IsSelected = false;
        Assert.Empty(CleanupSelectionRow.SelectedIds([retained, expired, leased]));
    }
    [Fact]
    public async Task StartupQuotesUnicodeExecutableAndOnlyTouchesNamedAppValue()
    {
        using var f = new SharingFixture(); var exe = Path.Combine(f.Root, "NeveMedia ứng dụng.exe");
        await File.WriteAllTextAsync(exe, "test executable path only; never launched");
        var values = new StartupValues(); values.Values["UnrelatedApp"] = "untouched.exe";
        var startup = new WindowsStartupRegistration(values, exe);
        Assert.False(startup.IsEnabled); startup.SetEnabled(true);
        Assert.Equal("\"" + exe + "\"", values.Values[WindowsStartupRegistration.ValueName]); Assert.True(startup.IsEnabled);
        startup.SetEnabled(false); Assert.False(startup.IsEnabled);
        Assert.Equal("untouched.exe", values.Values["UnrelatedApp"]);
    }
    [Fact]
    public async Task KeepingTheApplicationReadyIsOffUntilChosenAndSurvivesReload()
    {
        using var f = new SharingFixture(); var prefs = new MainRecordingPreferences(f.Store, f.Sharing);
        Assert.False((await prefs.Load()).KeepReady);
        await prefs.SetKeepReady(true);
        Assert.True((await new MainRecordingPreferences(f.Store, f.Sharing).Load()).KeepReady);
        // The tray process compares with this exact text (rust/nm-app/src/tray.rs).
        Assert.Equal("true", await f.Store.ExecuteAsync(s => Task.FromResult(s.GetSetting("app.keepReady"))));
        await prefs.SetKeepReady(false); Assert.False((await prefs.Load()).KeepReady);
    }
    [Fact]
    public async Task StartupInTrayAddsTrayArgumentAndIsRewrittenWhenToggled()
    {
        using var f = new SharingFixture(); var exe = Path.Combine(f.Root, "NeveMedia.exe"); await File.WriteAllTextAsync(exe, "fixture");
        var values = new StartupValues();
        var prefs = new MainRecordingPreferences(f.Store, f.Sharing, startup: new WindowsStartupRegistration(values, exe));
        var defaults = await prefs.Load();
        Assert.True(defaults.CloseToTray); Assert.True(defaults.StartInTray);
        await prefs.SetStartup(true);
        Assert.Equal("\"" + exe + "\" --tray", values.Values[WindowsStartupRegistration.ValueName]);
        await prefs.SetStartInTray(false);
        Assert.Equal("\"" + exe + "\"", values.Values[WindowsStartupRegistration.ValueName]);
        Assert.False((await prefs.Load()).StartInTray);
        await prefs.SetStartInTray(true);
        Assert.Equal("\"" + exe + "\" --tray", values.Values[WindowsStartupRegistration.ValueName]);
        await prefs.SetCloseToTray(false);
        Assert.False((await prefs.Load()).CloseToTray);
        await prefs.SetStartup(false); Assert.False(values.Values.ContainsKey(WindowsStartupRegistration.ValueName));
        await prefs.SetStartInTray(false); // must not re-enable startup when it is off
        Assert.False(values.Values.ContainsKey(WindowsStartupRegistration.ValueName));
    }
    [Fact]
    public async Task OldStartupEntryWithoutTrayArgumentIsHealedAtStartupButNeverCreatedFromNothing()
    {
        using var f = new SharingFixture(); var exe = Path.Combine(f.Root, "NeveMedia.exe"); await File.WriteAllTextAsync(exe, "fixture");
        var values = new StartupValues();
        var prefs = new MainRecordingPreferences(f.Store, f.Sharing, startup: new WindowsStartupRegistration(values, exe));
        // Startup disabled: nothing is created, even though "start in tray" defaults to on.
        await prefs.InitializeStorage();
        Assert.False(values.Values.ContainsKey(WindowsStartupRegistration.ValueName)); Assert.Equal(0, values.Writes);
        // Entry written by an older version (plain path): the next launch rewrites it with --tray.
        values.Values[WindowsStartupRegistration.ValueName] = "\"" + exe + "\"";
        await prefs.InitializeStorage();
        Assert.Equal("\"" + exe + "\" --tray", values.Values[WindowsStartupRegistration.ValueName]); Assert.Equal(1, values.Writes);
        // Already correct: no needless write.
        await prefs.InitializeStorage(); Assert.Equal(1, values.Writes);
        // The user turned "start in tray" off: the entry follows the setting.
        await prefs.SetStartInTray(false); await prefs.InitializeStorage();
        Assert.Equal("\"" + exe + "\"", values.Values[WindowsStartupRegistration.ValueName]);
    }
    [Fact]
    public async Task StartupHealingNeverHijacksAnEntryPointingAtAnotherExistingCopy()
    {
        using var f = new SharingFixture(); var mine = Path.Combine(f.Root, "mine", "NeveMedia.exe"); var other = Path.Combine(f.Root, "installed", "NeveMedia.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(mine)!); Directory.CreateDirectory(Path.GetDirectoryName(other)!);
        await File.WriteAllTextAsync(mine, "dev build"); await File.WriteAllTextAsync(other, "real install");
        var values = new StartupValues(); values.Values[WindowsStartupRegistration.ValueName] = "\"" + other + "\"";
        var prefs = new MainRecordingPreferences(f.Store, f.Sharing, startup: new WindowsStartupRegistration(values, mine));
        await prefs.InitializeStorage();
        Assert.Equal("\"" + other + "\"", values.Values[WindowsStartupRegistration.ValueName]); Assert.Equal(0, values.Writes);
        // The old target is gone (install moved): this executable takes over.
        File.Delete(other); await prefs.InitializeStorage();
        Assert.Equal("\"" + mine + "\" --tray", values.Values[WindowsStartupRegistration.ValueName]);
    }
    [Fact]
    public async Task StartupHealingIsSilentWhenTheExecutableIsMissing()
    {
        using var f = new SharingFixture(); var values = new StartupValues(); values.Values[WindowsStartupRegistration.ValueName] = "\"C:\\gone\\NeveMedia.exe\"";
        var prefs = new MainRecordingPreferences(f.Store, f.Sharing, startup: new WindowsStartupRegistration(values, Path.Combine(f.Root, "missing.exe")));
        await prefs.InitializeStorage(); // must not throw: a missing exe never blocks app startup
        Assert.Equal("\"C:\\gone\\NeveMedia.exe\"", values.Values[WindowsStartupRegistration.ValueName]); Assert.Equal(0, values.Writes);
    }
    [Fact]
    public async Task OpenWithEntryFollowsAMovedInstallationButIsNeverCreatedOrHijacked()
    {
        using var f = new SharingFixture(); string player = Path.Combine(f.Root, "ứng dụng mới", "NeveMediaPlayer.exe"), other = Path.Combine(f.Root, "NeveMedia.Desktop.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(player)!); await File.WriteAllTextAsync(other, "another copy");
        var commands = new Dictionary<string, string>(); int writes = 0;
        var registration = new FileOpenRegistration(commands.GetValueOrDefault, (name, command) => { writes++; commands[name] = command; }, player);
        string gone = $"\"{Path.Combine(f.Root, "cũ", "NeveMedia.Desktop.exe")}\" \"%1\"", expected = $"\"{player}\" \"%1\"";
        commands["NeveMedia.Desktop.exe"] = gone;
        registration.Refresh(); Assert.Equal(0, writes); // no player beside this build
        await File.WriteAllTextAsync(player, "player");
        foreach (var untouched in new[] { $"\"{other}\" \"%1\"", "C:\\gone folder\\x.exe %1", "", "\"relative.exe\" \"%1\"" })
        {
            commands["NeveMedia.Desktop.exe"] = untouched; registration.Refresh();
            Assert.Equal(untouched, commands["NeveMedia.Desktop.exe"]); Assert.Equal(0, writes);
        }
        commands["NeveMedia.Desktop.exe"] = gone; registration.Refresh();
        Assert.Equal(expected, commands["NeveMedia.Desktop.exe"]); Assert.Equal(1, writes);
        Assert.False(commands.ContainsKey("NeveMediaPlayer.exe")); // the user never chose it: not created
        registration.Refresh(); Assert.Equal(1, writes);
        new FileOpenRegistration(_ => gone, (_, _) => throw new UnauthorizedAccessException(), player).Refresh(); // never blocks startup
    }
    [Fact]
    public void StartupCannotEnableMissingOrRelativeExecutable()
    {
        var values = new StartupValues();
        Assert.Throws<FileNotFoundException>(() => new WindowsStartupRegistration(values, "NeveMedia.exe").SetEnabled(true));
        Assert.Equal(0, values.Writes);
    }
    [Fact]
    public async Task StartupFailureDoesNotPersistFictitiousEnabledState()
    {
        using var f = new SharingFixture(); var exe = Path.Combine(f.Root, "NeveMedia.exe"); await File.WriteAllTextAsync(exe, "fixture");
        var values = new StartupValues { FailWrite = true };
        var prefs = new MainRecordingPreferences(f.Store, f.Sharing, startup: new WindowsStartupRegistration(values, exe));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Task.Run(() => prefs.SetStartup(true)));
        Assert.False((await prefs.Load()).StartupEnabled);
    }
    private static Job Job() => new(EntityId.New(), "test-admission", JobState.Queued, [], null, 0, 0, false, null);
    private static RecordingService Service(SharingFixture f, Backend backend, TemporaryStorageOptions options)
    {
        var quota = new QuotaPolicy(options.QuotaBytes);
        return new(f.Store, f.Leases, new(f.Store, f.Cleanup, quota), f.Roots, f.Clock, quota,
            backend, new Probe(), new Disk(), f.Owner, TimeSpan.FromHours(1), options.ReadyRetention);
    }
    private sealed class StartupValues : IStartupValueStore
    {
        public Dictionary<string, string> Values { get; } = [];
        public bool FailWrite; public int Writes, Removals;
        public string? Read(string name) => Values.GetValueOrDefault(name);
        public void Write(string name, string command)
        { if (FailWrite) throw new UnauthorizedAccessException("Run key denied"); Writes++; Values[name] = command; }
        public void Remove(string name) { Removals++; Values.Remove(name); }
    }
    private sealed class Disk : IRecordingDisk
    {
        public long FreeBytes(string path) => 20 * TemporaryStorageOptions.BytesPerGiB;
        public long LengthIfPresent(string path) => File.Exists(path) ? new FileInfo(path).Length : 0;
    }
    private sealed class Probe : IRecordingOutputProbe
    { public RecordingMediaInfo Read(string path) => new(10_000_000, new FileInfo(path).Length, 1280, 720); }
    private sealed class Backend : IRecordingBackend
    {
        private readonly Channel<RecordingUpdate> updates = Channel.CreateUnbounded<RecordingUpdate>();
        private RecordingPaths paths = null!;
        public Task StartAsync(RecordingPaths value, CancellationToken cancellationToken)
        { paths = value; File.WriteAllText(paths.PartialPath, "fragments"); return Task.CompletedTask; }
        public Task PauseAsync() => Task.CompletedTask;
        public Task ResumeAsync() => Task.CompletedTask;
        public Task<RecordingOutput> StopAsync()
        { File.WriteAllText(paths.OutputPath, "completed fixture"); return Task.FromResult(new RecordingOutput(paths.ArtifactId, paths.OutputPath)); }
        public Task CancelAsync() => Task.CompletedTask;
        public IAsyncEnumerable<RecordingUpdate> Events(CancellationToken cancellationToken) => updates.Reader.ReadAllAsync(cancellationToken);
        public ValueTask DisposeAsync() { updates.Writer.TryComplete(); return ValueTask.CompletedTask; }
    }
}
