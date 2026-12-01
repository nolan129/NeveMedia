using System.IO;
using System.Text;
using NeveMedia.Desktop.Services.Player;

namespace NeveMedia.Desktop.Verification;

internal static class PlayerNativeVerification
{
    internal static async Task Run(string output, Action<bool, string> check)
    {
        string path = Path.Combine(output, "player-" + Guid.NewGuid().ToString("N") + ".y4m");
        try
        {
            // A tiny deterministic video exercises real libmpv commands without capture, GPU or FFmpeg.
            using (var file = new FileStream(path, FileMode.CreateNew))
            {
                file.Write(Encoding.ASCII.GetBytes("YUV4MPEG2 W16 H16 F30:1 Ip A1:1 C420jpeg\n"));
                for (int frame = 0; frame < 60; frame++)
                {
                    file.Write(Encoding.ASCII.GetBytes("FRAME\n"));
                    file.Write(Enumerable.Repeat((byte)(16 + frame), 256).ToArray());
                    file.Write(Enumerable.Repeat((byte)128, 128).ToArray());
                }
            }
            using var player = new MpvPlayer(0, headless: true);
            await player.Open(path, false);
            for (int i = 0; i < 250 && (player.Snapshot.State != PlayerState.Paused || player.Snapshot.DurationUs == 0); i++) await Task.Delay(20);
            check(player.Snapshot.State == PlayerState.Paused && player.Snapshot.DurationUs > 0, "native mpv opens decoded fixture");
            await player.SetSpeed(1.25); await player.SetLoop(true); await player.SetAspectRatio("16:9");
            await player.SetVolume(35); await player.SetMute(true);
            check(player.Snapshot.Speed == 1.25 && player.Snapshot.Loop && player.Snapshot.AspectRatio == "16:9" && player.Snapshot.Volume == 35 && player.Snapshot.Mute,
                "native mpv accepts speed loop-file video-aspect-override volume and mute");
            await player.Seek(500_000); await Task.Delay(100);
            await player.StepFrame(true); await Task.Delay(100); await player.StepFrame(false);
            check(player.Snapshot.State == PlayerState.Paused, "native mpv accepts frame-step and frame-back-step");
            await player.SetLoop(false); await player.SetAspectRatio("-1");
            check(!player.Snapshot.Loop && player.Snapshot.AspectRatio == "-1", "native mpv restores loop and aspect defaults");
            await player.Close(); await Task.Delay(100);
            check(player.Snapshot.State == PlayerState.Empty && player.Snapshot.Path is null && player.Tracks.Count == 0, "native close unloads media and tracks");
        }
        finally { File.Delete(path); }
    }
}
