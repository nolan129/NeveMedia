using System.IO;
using NeveMedia.Application;
using NeveMedia.Domain;
using NeveMedia.Infrastructure.Media.Ffmpeg;

namespace NeveMedia.Desktop.Services.MediaTools;

/// <summary>Optional composition adapter for fresh duration/codec/dimensions of imported references.
/// Probe stays in Infrastructure.Media; this reader never changes artifact metadata or input bytes.</summary>
public sealed class MediaEditorSourceReader(IArtifactStore store, Ffprobe probe)
{
    public async Task<MediaEditorSource> Read(string id)
    {
        var artifact = await store.ExecuteAsync(s =>
        {
            var value = s.FindArtifact(id) ?? throw new InvalidOperationException("Không tìm thấy video nguồn.");
            value.EnsureReady();
            return Task.FromResult(value);
        });
        var info = await probe.ReadAsync(artifact.Path);
        var video = info.Streams.FirstOrDefault(s => s.Type == "video");
        var source = MediaEditorGateway.Map(artifact);
        return source with
        {
            Artifact = source.Artifact with
            {
                DurationMicroseconds = info.DurationUs, Bytes = new FileInfo(artifact.Path).Length,
                Width = video?.Width ?? source.Artifact.Width, Height = video?.Height ?? source.Artifact.Height
            },
            Codec = string.Join(" / ", info.Streams.Select(s => s.Codec))
        };
    }
}
