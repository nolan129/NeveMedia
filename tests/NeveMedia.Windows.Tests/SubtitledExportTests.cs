using System.Reflection;
using NeveMedia.Application.Ai;
using NeveMedia.Application.Media;

namespace NeveMedia.Windows.Tests;

public class SubtitledExportTests
{
    internal static readonly Assembly Desktop = ((object)SubtitleFixture.Session()).GetType().Assembly;
    internal static Type Type(string name) => Desktop.GetType("NeveMedia.Desktop." + name, true)!;
    internal static SubtitleCue Cue(string text = "saved", string? translation = "đã lưu") => new("cue", 1_000_000, 3_000_000, text, translation, "en", 1, SubtitleCueStatus.Final);
    private static object Snapshot(SubtitleCue[] cues, bool dirty = false) => Activator.CreateInstance(Type("ViewModels.SubtitledExportSnapshot"), "source", "saved-version", cues, 10_000_000L, dirty)!;
    private static Func<CancellationToken, Task<T>> Reload<T>(Func<object> next) => _ => Task.FromResult((T)next());
    private static object ReloadDelegate(Func<object> next) => typeof(SubtitledExportTests).GetMethod(nameof(Reload), BindingFlags.NonPublic | BindingFlags.Static)!
        .MakeGenericMethod(Type("ViewModels.SubtitledExportSnapshot")).Invoke(null, [next])!;
    private static dynamic Create(Engine? engine = null, SubtitleCue[]? cues = null, bool dirty = false,
        Func<object>? reload = null, Func<Task<bool>>? confirm = null, Func<MediaJobResult, Task>? validate = null,
        Func<MediaJobResult, string, Task>? use = null, long? start = null, long? end = null)
    {
        var snapshot = Snapshot(cues ?? [Cue()], dirty);
        return Activator.CreateInstance(Type("ViewModels.SubtitledExportViewModel"), engine ?? new Engine(), snapshot,
            ReloadDelegate(reload ?? (() => snapshot)), confirm ?? (() => Task.FromResult(true)),
            validate ?? (_ => Task.CompletedTask), use ?? ((_, _) => Task.CompletedTask), start, end)!;
    }
    public sealed class Engine : IMediaToolsService
    {
        public BurnInRequest? Burn;
        public SoftSubtitleRequest? Soft;
        public IProgress<MediaJobProgress>? Updates;
        public TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<MediaJobResult>? Pending;
        public MediaJobResult Output = new(true, "child", "child.mp4", 1234567, false, 1, null);
        public Exception? Error;
        public int Calls;
        private async Task<MediaJobResult> Run(IProgress<MediaJobProgress>? progress, CancellationToken ct)
        {
            Calls++; Updates = progress; Started.TrySetResult();
            if (Error is { } error) throw error;
            return Pending is { } pending ? await pending.Task.WaitAsync(ct) : Output;
        }
        public Task<MediaJobResult> BurnInAsync(BurnInRequest request, IProgress<MediaJobProgress>? progress = null, CancellationToken cancellationToken = default)
        { Burn = request; return Run(progress, cancellationToken); }
        public Task<MediaJobResult> AddSoftSubtitleAsync(SoftSubtitleRequest request, IProgress<MediaJobProgress>? progress = null, CancellationToken cancellationToken = default)
        { Soft = request; return Run(progress, cancellationToken); }
        public Task<SizeEstimate> EstimateAsync(CompressRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<MediaJobResult> CompressAsync(CompressRequest request, IProgress<MediaJobProgress>? progress = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<MediaJobResult> CutAsync(CutRequest request, IProgress<MediaJobProgress>? progress = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<MediaJobResult> ConvertAsync(ConvertRequest request, IProgress<MediaJobProgress>? progress = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<string> SnapshotAsync(string sourceArtifactId, long positionUs, string destinationPath, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
    [Theory]
    [InlineData(0, null)] [InlineData(1, 1080)] [InlineData(2, 720)] [InlineData(3, 480)]
    public async Task Burn_in_maps_style_codec_quality_container_and_height(int index, int? height)
    {
        var engine = new Engine(); dynamic vm = Create(engine);
        vm.FontSizePercent = 8; vm.MarginBottomPercent = 12; vm.OutlineBox = false; vm.HeightIndex = index;
        vm.CodecIndex = 1; vm.QualityIndex = 2; vm.ContainerIndex = 1; vm.TextIndex = 2;
        await (Task)vm.RunAsync();
        var request = Assert.IsType<BurnInRequest>(engine.Burn);
        Assert.Equal(new BurnInStyle(FontSizePercentOfHeight: 8, OutlineBox: false, MarginBottomPercent: 12), request.Style);
        Assert.Equal(height, request.MaxHeight); Assert.Equal(VideoCodecChoice.H265, request.Codec);
        Assert.Equal(QualityPreset.High, request.Quality); Assert.Equal(ContainerChoice.Mkv, request.Container);
        Assert.Equal(SubtitleTextMode.Bilingual, request.Text); Assert.Equal("source", request.SourceArtifactId);
        Assert.Null(request.StartUs); Assert.Null(request.EndUs); Assert.Null(engine.Soft);
    }
    [Theory] [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public async Task Soft_maps_text_and_defaults_to_recommended_mkv(int mode)
    {
        var engine = new Engine(); dynamic vm = Create(engine); vm.KindIndex = 1; vm.TextIndex = mode;
        Assert.Equal(1, (int)vm.ContainerIndex); Assert.Equal("", (string)vm.Warning);
        await (Task)vm.RunAsync(); Assert.Equal((SubtitleTextMode)mode, engine.Soft!.Text);
        Assert.Equal(ContainerChoice.Mkv, engine.Soft.Container); Assert.Null(engine.Burn);
    }
    [Fact]
    public async Task Soft_mp4_has_exact_compatibility_warning_and_exports_the_whole_video_by_default()
    {
        var engine = new Engine(); dynamic vm = Create(engine, start: 1_000_000, end: 4_000_000);
        vm.KindIndex = 1; vm.ContainerIndex = 0;
        Assert.False((bool)vm.UseSelectedRange); Assert.True((bool)vm.CanSelectRange);
        Assert.Equal("MP4: track phụ đề chỉ hiện ở một số trình phát; dùng MKV hoặc burn-in nếu cần chắc chắn", (string)vm.Warning);
        Assert.Contains("cả video", (string)vm.SoftRangeHint);
        await (Task)vm.RunAsync(); Assert.Equal(ContainerChoice.Mp4, engine.Soft!.Container);
        Assert.Null(engine.Soft.StartUs); Assert.Null(engine.Soft.EndUs); Assert.False(engine.Soft.Exact);
    }
    [Fact]
    public async Task Soft_export_passes_the_selected_range_with_fast_or_exact_cut()
    {
        var engine = new Engine(); dynamic vm = Create(engine, start: 1_234_567, end: 4_567_890);
        vm.KindIndex = 1; Assert.False((bool)vm.ShowSoftCutOptions);
        vm.UseSelectedRange = true; Assert.True((bool)vm.CanSelectRange); Assert.True((bool)vm.ShowSoftCutOptions); Assert.True((bool)vm.FastSoftCut);
        string fastHint = (string)vm.SoftRangeHint;
        await (Task)vm.RunAsync();
        Assert.Equal(1_234_567, engine.Soft!.StartUs); Assert.Equal(4_567_890, engine.Soft.EndUs); Assert.False(engine.Soft.Exact);
        vm.ExactSoftCut = true; Assert.False((bool)vm.FastSoftCut); Assert.NotEqual(fastHint, (string)vm.SoftRangeHint);
        await (Task)vm.RunAsync(); Assert.True(engine.Soft.Exact); Assert.Equal(1_234_567, engine.Soft.StartUs);
        vm.UseSelectedRange = false; Assert.False((bool)vm.ShowSoftCutOptions);
        await (Task)vm.RunAsync(); Assert.Null(engine.Soft.StartUs); Assert.Null(engine.Soft.EndUs);
    }
    [Fact]
    public async Task Burn_in_preserves_selected_microseconds_and_can_return_to_full_video()
    {
        var engine = new Engine(); dynamic vm = Create(engine, start: 1_234_567, end: 4_567_890);
        vm.UseSelectedRange = true; await (Task)vm.RunAsync();
        Assert.Equal(1_234_567, engine.Burn!.StartUs); Assert.Equal(4_567_890, engine.Burn.EndUs);
        vm.UseSelectedRange = false; await (Task)vm.RunAsync(); Assert.Null(engine.Burn.StartUs); Assert.Null(engine.Burn.EndUs);
    }
    [Fact]
    public async Task No_cues_locks_export_and_no_translation_defaults_to_source_and_blocks_translated_modes()
    {
        var engine = new Engine(); dynamic empty = Create(engine, []);
        Assert.False((bool)empty.CanExport); Assert.Contains("Chưa có cue", (string)empty.BlockReason);
        await (Task)empty.RunAsync(); Assert.Equal(0, engine.Calls);
        dynamic vm = Create(cues: [Cue(translation: null)]); Assert.Equal(0, (int)vm.TextIndex); Assert.False((bool)vm.HasTranslation);
        foreach (int mode in new[] { 1, 2 }) { vm.TextIndex = mode; Assert.False((bool)vm.CanExport); }
        Assert.Equal(1, (int)Create().TextIndex);
    }
    [Theory] [InlineData(2)] [InlineData(9)]
    public void Invalid_font_size_is_blocked(int size)
    { dynamic vm = Create(); vm.FontSizePercent = size; Assert.False((bool)vm.CanExport); }
    [Fact]
    public async Task Latest_saved_snapshot_is_reloaded_at_export_instead_of_using_the_opening_snapshot()
    {
        var engine = new Engine(); dynamic vm = Create(engine, reload: () => Snapshot([Cue("newest version")]));
        await (Task)vm.RunAsync(); Assert.Equal("newest version", Assert.Single(engine.Burn!.Cues).SourceText);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Unsaved_changes_require_confirmation_and_export_only_saved_cues(bool accept)
    {
        var engine = new Engine(); int prompts = 0;
        dynamic vm = Create(engine, dirty: true, confirm: () => { prompts++; return Task.FromResult(accept); });
        Assert.Contains("chưa lưu", (string)vm.SavedInfo);
        await (Task)vm.RunAsync(); Assert.Equal(1, prompts); Assert.Equal(accept ? 1 : 0, engine.Calls);
        Assert.False((bool)vm.IsBusy); if (accept) Assert.Equal("saved", engine.Burn!.Cues[0].SourceText);
    }
    [Fact]
    public async Task Reload_failure_and_removed_translation_prevent_service_calls()
    {
        var engine = new Engine(); dynamic missing = Create(engine, reload: () => throw new FileNotFoundException("Không còn file video nguồn."));
        await (Task)missing.RunAsync(); Assert.Contains("Không còn file", (string)missing.Status); Assert.False((bool)missing.HasOutput);
        dynamic noTranslation = Create(engine, reload: () => Snapshot([Cue(translation: null)]));
        await (Task)noTranslation.RunAsync(); Assert.Contains("Chưa có bản dịch", (string)noTranslation.Status); Assert.Equal(0, engine.Calls);
    }
    [Fact]
    public async Task Progress_cancel_waits_for_service_then_returns_ready_and_ignores_late_updates()
    {
        var engine = new Engine { Pending = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        dynamic vm = Create(engine); var run = (Task)vm.RunAsync(); await engine.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ((System.ComponentModel.INotifyPropertyChanged)vm).PropertyChanged += (_, _) => { if ((double)vm.Progress == .45) reached.TrySetResult(); };
        engine.Updates!.Report(new(.45, 4_500_000, TimeSpan.FromSeconds(1), "encode"));
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(5)); Assert.True((bool)vm.IsBusy); Assert.Contains("Đã chạy", (string)vm.Elapsed);
        vm.Cancel(); await run.WaitAsync(TimeSpan.FromSeconds(5)); Assert.False((bool)vm.IsBusy); Assert.True((bool)vm.CanExport);
        Assert.False((bool)vm.HasOutput); Assert.Contains("Đã hủy", (string)vm.Status); Assert.Equal(0, (double)vm.Progress);
        engine.Updates.Report(new(1, 10_000_000, TimeSpan.Zero, "late"));
        Assert.False((bool)vm.HasOutput);
        engine.Pending = null; await (Task)vm.RunAsync(); Assert.True((bool)vm.HasOutput);
    }
    [Fact]
    public async Task Successful_output_must_validate_and_all_actions_use_the_verified_new_result()
    {
        int validations = 0; var actions = new List<string>(); var engine = new Engine();
        dynamic vm = Create(engine, validate: r => { Assert.Same(engine.Output, r); validations++; return Task.CompletedTask; },
            use: (r, action) => { Assert.Same(engine.Output, r); actions.Add(action); return Task.CompletedTask; });
        await (Task)vm.RunAsync(); Assert.Equal(1, validations); Assert.True((bool)vm.HasOutput); Assert.Equal(1, (double)vm.Progress);
        Assert.Contains("1.234567 MB", (string)vm.OutputInfo);
        foreach (string name in new[] { "PlayerCommand", "CopyCommand", "SaveCommand", "LocationCommand" })
        {
            var command = (System.Windows.Input.ICommand)((object)vm).GetType().GetProperty(name)!.GetValue(vm)!;
            Assert.True(command.CanExecute(null)); command.Execute(null);
        }
        Assert.Equal(new[] { "player", "copy", "save", "location" }, actions);
    }
    [Fact]
    public async Task Failed_validation_never_exposes_output_or_share_actions()
    {
        dynamic vm = Create(validate: _ => Task.FromException(new InvalidOperationException("Sai ParentId / byte thực")));
        await (Task)vm.RunAsync(); Assert.False((bool)vm.HasOutput); Assert.Contains("ParentId", (string)vm.Status);
        Assert.False((bool)vm.CopyCommand.CanExecute(null));
    }
    [Fact]
    public async Task Admission_error_and_exception_are_visible_and_leave_ui_ready()
    {
        var engine = new Engine { Output = new(false, null, null, 0, false, 0, "Không đủ dung lượng lưu bản mới.") };
        dynamic vm = Create(engine); await (Task)vm.RunAsync();
        Assert.False((bool)vm.HasOutput); Assert.Contains("Không đủ dung lượng", (string)vm.Status); Assert.True((bool)vm.CanExport);
        engine.Error = new IOException("Lỗi đọc nguồn"); await (Task)vm.RunAsync();
        Assert.Contains("Lỗi đọc nguồn", (string)vm.Status); Assert.False((bool)vm.IsBusy);
    }
}
