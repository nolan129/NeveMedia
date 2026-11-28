using NeveMedia.Application.Ai;
using NeveMedia.Desktop.Services.MediaTools;
using NeveMedia.Desktop.ViewModels;

namespace NeveMedia.Desktop.Verification;

internal static class SubtitledExportVerification
{
    public static void Run(Action<bool, string> check)
    {
        var empty = new SubtitledExportSnapshot("source", "saved", [], 10_000_000);
        var vm = new SubtitledExportViewModel(new FakeMediaToolsService(), empty, _ => Task.FromResult(empty),
            () => Task.FromResult(false), _ => Task.CompletedTask, (_, _) => Task.CompletedTask);
        check(!vm.CanExport && vm.BlockReason.Contains("Chưa có cue"), "subtitled export: no saved cues blocks export");
        SubtitleCue cue = new("cue", 0, 1_000_000, "source", "dịch", "en", 1, SubtitleCueStatus.Final);
        var saved = empty with { Cues = new[] { cue } };
        vm = new(new FakeMediaToolsService(), saved, _ => Task.FromResult(saved), () => Task.FromResult(false),
            _ => Task.CompletedTask, (_, _) => Task.CompletedTask);
        check(vm.TextIndex == 1 && vm.CanExport, "subtitled export: translation default");
        vm.KindIndex = 1; vm.ContainerIndex = 0;
        check(vm.Warning.StartsWith("MP4:") && !vm.CanSelectRange, "subtitled export: soft MP4 compatibility warning");
    }
}
