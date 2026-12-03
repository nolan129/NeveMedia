using System.Collections;
using NeveMedia.Application.Batch;
using NeveMedia.Application.Media;

namespace NeveMedia.Windows.Tests;

public sealed class BatchViewModelTests
{
    private sealed class Runner : IBatchJobRunner
    {
        public bool Fail;
        public Task<IDisposable?> AcquireAsync(BatchRequest request, CancellationToken cancellationToken) => Task.FromResult<IDisposable?>(null);
        public Task<BatchResult> RunAsync(BatchRequest request, IProgress<double> progress, CancellationToken cancellationToken) =>
            Task.FromResult(Fail ? new BatchResult(false, [], "FixtureError", "Lỗi thử nghiệm") : new(true, [new("artifact", "output.mp4")]));
    }
    private static dynamic Create(BatchQueue queue)
    {
        var assembly = ((object)SubtitleFixture.Session()).GetType().Assembly;
        return Activator.CreateInstance(assembly.GetType("NeveMedia.Desktop.ViewModels.BatchViewModel", true)!,
            new object?[] { queue, (Action<Action>)(_ => { }) })!;
    }
    private static int Count(dynamic vm) => ((IEnumerable)vm.Items).Cast<object>().Count();
    private static dynamic Row(dynamic vm) => ((IEnumerable)vm.Items).Cast<object>().First();
    private static async Task Idle(BatchQueue queue)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (queue.IsBusy) await Task.Delay(10, timeout.Token);
    }
    [Fact]
    public async Task BatchViewModel_captures_compression_settings_for_all_added_files_without_trim()
    {
        await using var queue = new BatchQueue(new Runner()); queue.SetPaused(true); dynamic vm = Create(queue);
        try
        {
            vm.TargetMb = "12,5"; vm.QualityIndex = 2; vm.FormatIndex = 3; vm.ResolutionIndex = 2;
            vm.AddFiles(new[] { "one.mp4", "two.mp4" }); vm.TargetMb = "50"; vm.FormatIndex = 0;
            Assert.Equal(2, Count(vm));
            Assert.All(queue.Items, i => Assert.Equal(new BatchCompression(CompressMode.TargetSize, 12_500_000, QualityPreset.High,
                VideoCodecChoice.H265, ContainerChoice.Mkv, 720), i.Request.Compression));
            Assert.Contains("phiên", (string)vm.PersistenceNotice);
        }
        finally { vm.Dispose(); }
    }
    [Theory]
    [InlineData("0")][InlineData("-1")][InlineData("bad")][InlineData("1,000.5")][InlineData("0.0000001")]
    public async Task BatchViewModel_invalid_target_rejected_before_any_item_added(string input)
    {
        await using var queue = new BatchQueue(new Runner()); queue.SetPaused(true); dynamic vm = Create(queue);
        try { vm.TargetMb = input; vm.AddFiles(new[] { "one.mp4" }); Assert.Empty(queue.Items); Assert.NotEmpty((string)vm.Status); }
        finally { vm.Dispose(); }
    }
    [Fact]
    public async Task BatchViewModel_quality_mode_ignores_target_and_subtitle_captures_engine_languages_profile()
    {
        await using var queue = new BatchQueue(new Runner()); queue.SetPaused(true); dynamic vm = Create(queue);
        try
        {
            vm.ModeIndex = 1; vm.TargetMb = "invalid"; vm.AddFiles(new[] { "quality.mp4" });
            Assert.Null(queue.Items[0].Request.Compression!.TargetBytes);
            vm.KindIndex = 1; vm.EngineIndex = 1; vm.SourceLanguageIndex = 2; vm.TargetLanguageIndex = 1; vm.ProfileIndex = 2;
            vm.AddFiles(new[] { "subtitle.mp4" }); vm.EngineIndex = 0;
            Assert.True((bool)vm.IsSubtitle); Assert.Equal(new BatchSubtitle("qwen", "zh", "vi", "cpu"), queue.Items[1].Request.Subtitle);
        }
        finally { vm.Dispose(); }
    }
    [Fact]
    public async Task BatchViewModel_full_queue_reports_partial_add_and_pause_cancel_clear_commands_work()
    {
        await using var queue = new BatchQueue(new Runner()); queue.SetPaused(true); dynamic vm = Create(queue);
        try
        {
            vm.AddFiles(Enumerable.Range(0, 101).Select(n => "file" + n).ToArray());
            Assert.Equal(100, Count(vm)); Assert.Contains("đầy", (string)vm.Status);
            vm.PauseCommand.Execute(null); Assert.False(queue.IsPaused);
            vm.PauseCommand.Execute(null); Assert.True(queue.IsPaused);
            vm.CancelAllCommand.Execute(null); await Idle(queue); vm.ClearFinishedCommand.Execute(null); vm.AddFiles(Array.Empty<string>());
            Assert.Empty(queue.Items); Assert.Equal(0, Count(vm));
        }
        finally { vm.Dispose(); }
    }
    [Fact]
    public async Task BatchViewModel_failure_can_retry_and_open_result_and_clear_removes_terminal_rows()
    {
        var runner = new Runner { Fail = true }; await using var queue = new BatchQueue(runner); dynamic vm = Create(queue);
        try
        {
            vm.AddFiles(new[] { "bad.mp4" }); await Idle(queue); vm.AddFiles(Array.Empty<string>());
            dynamic row = Row(vm); Assert.True((bool)row.RetryCommand.CanExecute(null)); Assert.False((bool)row.OpenOutputCommand.CanExecute(null));
            Assert.Contains("FixtureError", (string)row.Error);
            runner.Fail = false; row.RetryCommand.Execute(null); await Idle(queue); vm.AddFiles(Array.Empty<string>());
            row = Row(vm); Assert.Equal("Hoàn tất", (string)row.State); Assert.True((bool)row.OpenOutputCommand.CanExecute(null));
            string? opened = null; Action<string> open = path => opened = path;
            ((object)vm).GetType().GetEvent("OpenOutputRequested")!.AddEventHandler(vm, open); row.OpenOutputCommand.Execute(null);
            Assert.Equal("output.mp4", opened); Assert.False((bool)row.CancelCommand.CanExecute(null));
            runner.Fail = true; vm.AddFiles(new[] { "second-failure.mp4" }); await Idle(queue);
            vm.ClearFinishedCommand.Execute(null); Assert.Empty(queue.Items);
        }
        finally { vm.Dispose(); }
    }
}
