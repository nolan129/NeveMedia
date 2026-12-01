namespace NeveMedia.Desktop.Services.Player;

public enum PlayerState { Empty, Loading, Paused, Playing, Ended, Failed, Disposed }
public sealed record PlayerTrack(string Id, string Type, string Title, string Language)
{
    public string Label => Id == "no" ? UiText.Get("PlayerTrackOff") : $"#{Id} {Title} {Language}".Trim();
}
public sealed record PlayerSnapshot(PlayerState State = PlayerState.Empty, string? Path = null,
    long PositionUs = 0, long DurationUs = 0, double Volume = 100, bool Mute = false,
    double Speed = 1, bool Fullscreen = false, long SubtitleDelayUs = 0, double SubtitleFontSize = 40,
    string AudioId = "no", string SubtitleId = "no", long Generation = 0, string? Error = null, long TracksRevision = 0,
    bool Loop = false, string AspectRatio = "-1");

// Notifications originate on the player thread; consumers marshal them to their dispatcher.
public interface IPlayerService : IDisposable
{
    PlayerSnapshot Snapshot { get; }
    IReadOnlyList<PlayerTrack> Tracks { get; }
    event EventHandler<PlayerSnapshot>? Changed;
    Task Open(string path, bool autoplay = true);
    Task Play();
    Task Pause();
    Task Stop();
    Task Close();
    Task SetLoop(bool loop);
    Task StepFrame(bool forward);
    Task SetAspectRatio(string ratio);
    Task Seek(long microseconds);
    Task SetVolume(double volume);
    Task SetMute(bool mute);
    Task SetSpeed(double speed);
    Task SetFullscreen(bool fullscreen);
    Task SelectAudio(string id);
    Task SelectSubtitle(string id);
    Task AddSubtitle(string path);
    Task SetSubtitleDelay(long microseconds);
    Task SetSubtitleFontSize(double size);
    Task CaptureFrame(string newPngPath);
}
