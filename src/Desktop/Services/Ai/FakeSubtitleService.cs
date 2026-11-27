using System.IO;
using System.Text;
using NeveMedia.Application.Ai;
using NeveMedia.Desktop.Services.MediaTools;
using NeveMedia.Domain;
using SubtitleCue = NeveMedia.Application.Ai.SubtitleCue;
using SubtitleCueStatus = NeveMedia.Application.Ai.SubtitleCueStatus;

namespace NeveMedia.Desktop.Services.Ai;

/// <summary>Deterministic fixtures only. Writes NEW fixture artifacts under the explicitly supplied test directory.</summary>
public sealed class FakeSubtitleService(string outputDirectory) : ISubtitleService
{
    public Dictionary<string, MediaEditorSource> Artifacts { get; } = [];
    private readonly Dictionary<string, IReadOnlyList<SubtitleCue>> cueLists = [];
    public async Task<SubtitleResult> GenerateAsync(SubtitleRequest request, IProgress<SubtitleProgress>? progress = null,
        IProgress<SubtitleCue>? cues = null, CancellationToken cancellationToken = default)
    {
        List<SubtitleCue> values = [];
        for (int i = 0; i < 4; i++)
        {
            await Task.Delay(30, cancellationToken);
            var cue = new SubtitleCue($"fixture-{i}", i * 3_000_000L, (i + 1) * 3_000_000L,
                $"[GIẢ LẬP] NeveMedia 2026 · câu {i + 1}", request.TargetLanguage is null ? null : $"[Bản dịch giả lập] Câu {i + 1}", "en", 1, SubtitleCueStatus.Final);
            values.Add(cue); cues?.Report(cue); progress?.Report(new((i + 1) / 4d, cue.EndUs, i + 1, "asr", .03));
        }
        Directory.CreateDirectory(outputDirectory);
        var files = new List<ExportedSubtitle>();
        foreach (string format in new[] { request.ExportSrt ? "srt" : "", request.ExportVtt ? "vtt" : "", request.ExportTxt ? "txt" : "" }.Where(s => s.Length > 0))
        {
            string content = format == "txt" ? string.Join('\n', values.Select(c => c.SourceText)) :
                (format == "vtt" ? "WEBVTT\n\n" : "") + string.Join('\n', values.Select((c, i) => $"{i + 1}\n{Time(c.StartUs, format)} --> {Time(c.EndUs, format)}\n{c.SourceText}\n{c.TranslatedText}\n"));
            var artifact = Write(request.SourceArtifactId, format, content);
            files.Add(new(format, artifact.Artifact.Id, artifact.Artifact.Path));
        }
        var json = Write(request.SourceArtifactId, "json", System.Text.Json.JsonSerializer.Serialize(values)); cueLists[json.Artifact.Id] = values;
        return new(true, json.Artifact.Id, files, values.Count, null);
    }
    public Task<IReadOnlyList<SubtitleCue>> LoadCuesAsync(string cuesArtifactId, CancellationToken cancellationToken = default) => Task.FromResult(cueLists[cuesArtifactId]);
    private MediaEditorSource Write(string parentId, string format, string content)
    {
        var id = Guid.NewGuid().ToString("N"); var now = DateTimeOffset.UtcNow;
        string path = Path.Combine(outputDirectory, "subtitle-fixture-" + id + "." + format);
        using (var stream = new FileStream(path, FileMode.CreateNew)) { var bytes = Encoding.UTF8.GetBytes(content); stream.Write(bytes); }
        var a = new MediaArtifact(id, 1, path, ArtifactOwnership.ManagedTemporary, now, ArtifactState.Ready)
        { Kind = ArtifactKind.Subtitle, ParentId = parentId, Bytes = new FileInfo(path).Length, IntegrityStatus = IntegrityStatus.Verified, RetainUntilUtc = now.AddHours(24) };
        var source = MediaEditorGateway.Map(a); Artifacts.Add(id, source); return source;
    }
    private static string Time(long us, string format) => TimeSpan.FromTicks(us * 10).ToString(format == "srt" ? @"hh\:mm\:ss\,fff" : @"hh\:mm\:ss\.fff");
}
