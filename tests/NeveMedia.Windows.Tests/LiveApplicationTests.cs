using System.Buffers.Binary;
using System.Reflection;
using System.Runtime.InteropServices;
using NeveMedia.Application.Ai;
using NeveMedia.Infrastructure.Ai.Live;
using NeveMedia.Infrastructure.Storage;

namespace NeveMedia.Windows.Tests;

public sealed class LiveApplicationTests
{
    [Fact] public async Task Process_source_reuses_resampler_producing_mono_16k_PCM16_and_flushes_on_stop()
    {
        var source = new Raw();
        await using var capture = (ILiveAudioCapture)LiveUiDesktop.New("Services.Ai.ProcessLiveAudioCapture", source);
        var blocks = new List<LiveAudioBlock>(); capture.BlockCaptured += blocks.Add;
        await capture.StartAsync(LiveAudioSourceKind.Application, "12345"); Assert.Equal(12345, source.Pid);
        byte[] pcm = new byte[44100 * 4];
        for (int i = 0; i < 44100; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 4), 16384);
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 4 + 2), 0);
        }
        source.Emit(new(1_000_000, pcm)); await capture.StopAsync();
        Assert.Equal(5, blocks.Count);
        Assert.Equal(new long[] { 0, 200_000, 400_000, 600_000, 800_000 }, blocks.Select(b => b.StartUs));
        Assert.All(blocks, b =>
        {
            Assert.Equal(6400, b.Pcm16Mono16k.Length);
            for (int i = 0; i < 3200; i++) Assert.Equal(8192, BinaryPrimitives.ReadInt16LittleEndian(b.Pcm16Mono16k.Span.Slice(i * 2, 2)));
        });
    }
    [Fact] public async Task Bad_process_PCM_and_process_exit_are_clear_faults_and_stop_joins_the_source()
    {
        var source = new Raw();
        await using var capture = (ILiveAudioCapture)LiveUiDesktop.New("Services.Ai.ProcessLiveAudioCapture", source);
        var faults = new List<string>(); var blocks = new List<LiveAudioBlock>();
        capture.Faulted += faults.Add; capture.BlockCaptured += blocks.Add;
        await capture.StartAsync(LiveAudioSourceKind.Application, "12345"); source.Emit(new(1, new byte[3]));
        Assert.Contains("chuyển đổi", Assert.Single(faults)); Assert.Empty(blocks);
        await capture.StopAsync(); Assert.True(source.Stopped);
        await capture.StartAsync(LiveAudioSourceKind.Application, "12345"); source.Fail("Ứng dụng đã đóng");
        Assert.Equal("Ứng dụng đã đóng", faults.Last()); await capture.StopAsync();
    }
    [Fact] public Task Application_requires_explicit_PID_refresh_clears_stale_selection_and_exit_clears_PID() => LiveUiDesktop.Sta(async () =>
    {
        var service = new LiveUiFakeService(); var devices = new Apps(); dynamic vm = Create(service, devices);
        await (Task)vm.RefreshAsync(); vm.SourceKindIndex = 2;
        Assert.Null((object?)vm.SelectedDevice); Assert.False((bool)vm.CanStart); Assert.Single((IEnumerable<object>)vm.Devices);
        vm.SelectedDevice = vm.Devices[0]; vm.IncludeMicrophone = true;
        Assert.True((bool)vm.CanStart); await (Task)vm.StartAsync(); await LiveUiDesktop.Drain();
        Assert.Equal(LiveAudioSourceKind.Application, service.Request!.Source); Assert.Equal("12345", service.Request.DeviceId); Assert.True(service.Request.IncludeMicrophone);
        service.Status(new("failed", 0, "Ứng dụng đã đóng")); await LiveUiDesktop.Drain();
        Assert.False((bool)vm.IsRunning); Assert.False((bool)vm.CanStart); Assert.Contains("Ứng dụng đã đóng", (string)vm.ServiceNotice);
        devices.Items = []; await (Task)vm.RefreshAsync(); Assert.Equal(0, (int)vm.Devices.Count);
        Assert.Null((object?)vm.SelectedDevice); Assert.False((bool)vm.CanStart);
        await (Task)vm.ShutdownAsync();
    });
    [Fact] public Task Unsupported_application_item_is_disabled_and_existing_system_microphone_still_work() => LiveUiDesktop.Sta(async () =>
    {
        var service = new LiveUiFakeService(); dynamic vm = Create(service, new Apps { SupportsApplicationAudio = false });
        await (Task)vm.RefreshAsync(); Assert.False((bool)vm.SourceKinds[2].IsEnabled);
        Assert.Contains("20348", (string)vm.SourceHint); vm.SourceKindIndex = 2; Assert.Equal(0, (int)vm.SourceKindIndex);
        vm.SourceKindIndex = 1; Assert.False((bool)vm.CanIncludeMicrophone);
        await (Task)vm.StartAsync(); Assert.Equal(LiveAudioSourceKind.Microphone, service.Request!.Source);
        await (Task)vm.ShutdownAsync();
    });
    [Fact] public Task Preferences_restore_only_source_kind_require_new_PID_and_serialize_changes() => LiveUiDesktop.Sta(async () =>
    {
        var saved = new Preferences { Value = LiveAudioSourceKind.Application };
        dynamic vm = Create(new LiveUiFakeService(), new Apps()); vm.SourcePreferences = saved;
        await (Task)vm.RefreshAsync(); Assert.Equal(2, (int)vm.SourceKindIndex); Assert.Null((object?)vm.SelectedDevice);
        vm.SelectedDevice = vm.Devices[0]; vm.SourceKindIndex = 1; vm.SourceKindIndex = 2;
        await (Task)vm.ShutdownAsync(); Assert.Equal(new[] { LiveAudioSourceKind.Microphone, LiveAudioSourceKind.Application }, saved.Writes);
        dynamic next = Create(new LiveUiFakeService(), new Apps()); next.SourcePreferences = saved;
        await (Task)next.RefreshAsync(); Assert.Null((object?)next.SelectedDevice); Assert.False((bool)next.CanStart);
        await (Task)next.ShutdownAsync();
    });
    [Fact] public async Task Source_preference_uses_existing_SQLite_settings_with_no_PID()
    {
        string directory = Path.Combine(Path.GetTempPath(), "NeveMedia-LiveApp-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            using var store = new SqliteArtifactStore(Path.Combine(directory, "settings.sqlite"));
            var preferences = (ILiveSourcePreferences)LiveUiDesktop.New("Services.Ai.LiveSourcePreferences", store);
            await preferences.SaveAsync(LiveAudioSourceKind.Application); Assert.Equal(LiveAudioSourceKind.Application, await preferences.LoadAsync());
            await store.ExecuteAsync(s => { Assert.Equal("Application", s.GetSetting("ai.live.sourceKind")); s.SetSetting("ai.live.sourceKind", "12345"); return Task.FromResult(true); });
            Assert.Equal(LiveAudioSourceKind.SystemLoopback, await preferences.LoadAsync());
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
    [Fact] public void Native_layout_and_agile_callback_match_Windows_ABI_without_opening_audio()
    {
        var type = typeof(ProcessLoopbackSource);
        Type Nested(string name) => type.GetNestedType(name, BindingFlags.NonPublic)!;
        Assert.Equal(12, Marshal.SizeOf(Nested("ActivationParams")));
        Assert.Equal(IntPtr.Size == 8 ? 24 : 16, Marshal.SizeOf(Nested("PropVariant")));
        Assert.Equal(18, Marshal.SizeOf(Nested("WaveFormat")));
        object callback = Activator.CreateInstance(Nested("Activation"), nonPublic: true)!;
        IntPtr unknown = Marshal.GetIUnknownForObject(callback);
        try
        {
            foreach (var iid in new[] { typeof(ProcessLoopbackSource.IActivateCompletion).GUID, typeof(ProcessLoopbackSource.IAgileObject).GUID })
            {
                Assert.Equal(0, Marshal.QueryInterface(unknown, in iid, out var pointer)); Marshal.Release(pointer);
            }
        }
        finally { Marshal.Release(unknown); ((IDisposable)callback).Dispose(); }
    }
    private static dynamic Create(LiveUiFakeService service, ILiveAudioDevices devices) => LiveUiDesktop.New("ViewModels.LiveSubtitleViewModel", service,
        devices, LiveUiDesktop.Dispatch, (Func<Task<string?>>)(() => Task.FromResult<string?>(null)), (Action)(() => { }), (Action)(() => { }));
    private sealed class Apps : ILiveAudioDevices
    {
        public bool SupportsApplicationAudio { get; init; } = true;
        public IReadOnlyList<LiveAudioDevice> Items = [new("12345", "Music · Bài hát · PID 12345", false, LiveAudioSourceKind.Application)];
        public IReadOnlyList<LiveAudioDevice> List() => Items;
    }
    private sealed class Preferences : ILiveSourcePreferences
    {
        public LiveAudioSourceKind Value;
        public List<LiveAudioSourceKind> Writes = [];
        public Task<LiveAudioSourceKind> LoadAsync() => Task.FromResult(Value);
        public Task SaveAsync(LiveAudioSourceKind value) { Value = value; Writes.Add(value); return Task.CompletedTask; }
    }
    private sealed class Raw : IProcessLoopbackSource
    {
        public event Action<ProcessAudioPacket>? Packet;
        public event Action<string>? Faulted;
        public int Pid; public bool Stopped;
        public Task StartAsync(int processId, CancellationToken cancellationToken = default) { Pid = processId; Stopped = false; return Task.CompletedTask; }
        public Task StopAsync() { Stopped = true; return Task.CompletedTask; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public void Emit(ProcessAudioPacket packet) => Packet?.Invoke(packet);
        public void Fail(string message) => Faulted?.Invoke(message);
    }
}
