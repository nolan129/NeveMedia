using NeveMedia.Desktop.Services.Ai;
using NeveMedia.Desktop.Services.Player;

namespace NeveMedia.Desktop.ViewModels;

public sealed partial class PlayerPlaybackViewModel
{
    private CueEditorPlayerLink? cueEditorLink;
    private (string Path, long Position, long Generation)? pendingCueSeek;
    public async Task<bool> SeekCueAsync(string path, long positionUs)
    {
        if (player is null || !string.Equals(filePath, path, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(player.Snapshot.Path, path, StringComparison.OrdinalIgnoreCase) ||
            player.Snapshot.State is not (PlayerState.Playing or PlayerState.Paused or PlayerState.Ended)) return false;
        long target = Math.Max(0, positionUs);
        if (player.Snapshot.DurationUs > 0) target = Math.Min(target, player.Snapshot.DurationUs);
        await player.Seek(target); return true;
    }
    public async Task SeekCueWhenReady(string path, long positionUs)
    {
        pendingCueSeek = (path, positionUs, subtitleMediaGeneration);
        await FlushCueSeek();
    }
    private async Task FlushCueSeek()
    {
        if (pendingCueSeek is not { } request) return;
        if (request.Generation != subtitleMediaGeneration || !string.Equals(request.Path, filePath, StringComparison.OrdinalIgnoreCase))
        { pendingCueSeek = null; return; }
        if (player is null || player.Snapshot.State is not (PlayerState.Playing or PlayerState.Paused or PlayerState.Ended) ||
            !string.Equals(player.Snapshot.Path, request.Path, StringComparison.OrdinalIgnoreCase)) return;
        pendingCueSeek = null;
        try { await SeekCueAsync(request.Path, request.Position); }
        catch (Exception error) { Fail(error); }
    }
}
