using System.Diagnostics;
using System.Text.Json;
using NeveMedia.Infrastructure.Media;
using NeveMedia.Recorder.Protocol;

var worker = args[0]; int seconds = int.Parse(args[1]); int pauseAt = int.Parse(args[2]); int pauseFor = int.Parse(args[3]);
string kindArg = args.Length > 4 ? args[4] : "monitor";
var id = Guid.NewGuid().ToString();
var dir = Path.Combine(Path.GetTempPath(), "nm-driver", id); Directory.CreateDirectory(dir);
await using var host = new RecorderProcessHost(new RecorderHostOptions(worker));
var sw = Stopwatch.StartNew();
await host.ConnectAsync(id); Console.WriteLine($"connect {sw.Elapsed.TotalSeconds:F2}s"); if (Environment.GetEnvironmentVariable("WARM") == "1") await Task.Delay(3000);
var probe = await host.ProbeSourcesAsync(id);
Console.WriteLine("PROBE " + probe.Payload.GetRawText());
var monitors = probe.Payload.GetProperty("sources").GetProperty("monitors");
var first = monitors.EnumerateArray().First();
string dev = first.TryGetProperty("deviceName", out var d) ? d.GetString()! : first.EnumerateObject().First(p => p.Value.ValueKind == JsonValueKind.String).Value.GetString()!;
Console.WriteLine("monitor=" + dev);
var artifactId = Guid.NewGuid().ToString();
var req = new StartCaptureRequest(dir, Path.Combine(dir, "rec.mp4.partial"), Path.Combine(dir, "rec.mp4"), artifactId,
    kindArg == "region" ? new CaptureSource(CaptureSourceKind.Region, dev, null, RegionOf(dev)) : new CaptureSource(CaptureSourceKind.Monitor, dev), new CaptureAudio(CaptureAudioMode.System), CapturePreset.QuickSend);
_ = Task.Run(async () => { await foreach (var e in host.Events()) Console.WriteLine($"[{sw.Elapsed.TotalSeconds,6:F1}s] {e.Type} {e.Payload.GetRawText()[..Math.Min(260, e.Payload.GetRawText().Length)]}"); });
var swStart = Stopwatch.StartNew(); await host.StartAsync(id, req); Console.WriteLine($"StartAsync took {swStart.Elapsed.TotalSeconds:F2}s");
Console.WriteLine($"started at {sw.Elapsed.TotalSeconds:F1}s");
await Task.Delay(TimeSpan.FromSeconds(pauseAt));
if (pauseFor > 0) { await host.PauseAsync(); await Task.Delay(TimeSpan.FromSeconds(pauseFor)); await host.ResumeAsync(); }
await Task.Delay(TimeSpan.FromSeconds(seconds - pauseAt));
var t0 = sw.Elapsed; var art = await host.StopAsync();
Console.WriteLine($"STOP->ArtifactReady {(sw.Elapsed - t0).TotalSeconds:F1}s  path={art.Path} dur={art.DurationUs / 1e6:F2}s bytes={art.SizeBytes} fragmented={art.Fragmented}");
Console.WriteLine("snapshot " + JsonSerializer.Serialize(host.Snapshot));

static PixelRect RegionOf(string dev)
{
    var s = System.Windows.Forms.Screen.AllScreens.First(x => x.DeviceName == dev);
    Console.WriteLine($"monitor bounds {s.Bounds}");
    return new PixelRect(s.Bounds.X + 200, s.Bounds.Y + 150, 640, 360);
}

