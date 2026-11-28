using System.Reflection;

namespace NeveMedia.Windows.Tests;

public class CueEditorPlayerTests
{
    public class PlayerProxy : DispatchProxy
    {
        public object Snapshot = null!;
        public object Tracks = null!;
        public List<long> Seeks = [];
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method!.Name)
            {
                case "get_Snapshot": return Snapshot;
                case "get_Tracks": return Tracks;
                case "Seek": Seeks.Add((long)args![0]!); return Task.CompletedTask;
                case "add_Changed": case "remove_Changed": case "Dispose": return null;
                default: return Task.CompletedTask;
            }
        }
        public void State(string state, string path, long duration = 10_000_000)
        {
            var type = Snapshot.GetType();
            type.GetProperty("State")!.SetValue(Snapshot, Enum.Parse(type.GetProperty("State")!.PropertyType, state));
            type.GetProperty("Path")!.SetValue(Snapshot, path); type.GetProperty("DurationUs")!.SetValue(Snapshot, duration);
        }
    }
    [Fact]
    public async Task Seek_targets_only_matching_ready_media_and_clamps_to_duration()
    {
        var (vm, proxy) = Create();
        try
        {
            string path = Path.GetFullPath("CueEditor-media.mp4");
            await vm.Open(path, false); proxy.State("Paused", path);
            Assert.True((bool)await vm.SeekCueAsync(path, 1_234_000)); Assert.Equal(1_234_000, Assert.Single(proxy.Seeks));
            Assert.False((bool)await vm.SeekCueAsync(Path.GetFullPath("CueEditor-other.mp4"), 2_000_000));
            Assert.True((bool)await vm.SeekCueAsync(path, long.MaxValue)); Assert.Equal(10_000_000, proxy.Seeks[^1]);
            proxy.State("Loading", path); Assert.False((bool)await vm.SeekCueAsync(path, 100)); Assert.Equal(2, proxy.Seeks.Count);
        }
        finally { vm.Dispose(); }
    }
    [Fact]
    public async Task Pending_seek_waits_for_media_ready_and_is_discarded_after_a_different_open()
    {
        var (vm, proxy) = Create();
        try
        {
            string first = Path.GetFullPath("CueEditor-first.mp4"), second = Path.GetFullPath("CueEditor-second.mp4");
            await vm.Open(first, false); proxy.State("Loading", first); await vm.SeekCueWhenReady(first, 2_000_000);
            Assert.Empty(proxy.Seeks);
            proxy.State("Paused", first); Update(vm, proxy); Assert.Equal(2_000_000, Assert.Single(proxy.Seeks));
            proxy.State("Loading", first); await vm.SeekCueWhenReady(first, 3_000_000);
            await vm.Open(second, false); proxy.State("Paused", second); Update(vm, proxy); Assert.Single(proxy.Seeks);
        }
        finally { vm.Dispose(); }
    }
    private static void Update(object vm, PlayerProxy proxy) => vm.GetType().GetMethod("Update", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, [proxy.Snapshot]);
    private static (dynamic Vm, PlayerProxy Proxy) Create()
    {
        var assembly = ((object)SubtitleFixture.Session()).GetType().Assembly;
        var contract = assembly.GetType("NeveMedia.Desktop.Services.Player.IPlayerService", true)!;
        var service = DispatchProxy.Create(contract, typeof(PlayerProxy)); var proxy = (PlayerProxy)service;
        var snapshot = assembly.GetType("NeveMedia.Desktop.Services.Player.PlayerSnapshot", true)!;
        var constructor = snapshot.GetConstructors().Single(c => c.GetParameters().Length > 0);
        proxy.Snapshot = constructor.Invoke(constructor.GetParameters().Select(p => p.DefaultValue).ToArray());
        proxy.Tracks = Array.CreateInstance(assembly.GetType("NeveMedia.Desktop.Services.Player.PlayerTrack", true)!, 0);
        var vm = Activator.CreateInstance(assembly.GetType("NeveMedia.Desktop.ViewModels.PlayerPlaybackViewModel", true)!, service)!;
        return (vm, proxy);
    }
}
