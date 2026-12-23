using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;

namespace NeveMedia.Desktop.Services;

/// <summary>
/// The notification area icon belongs to a small process of its own (NeveMediaPlayer.exe --tray, rust/nm-app/src/tray.rs), so that this
/// application can leave memory when it is idle. While this process is attached it owns the global hotkeys; the tray takes them back as
/// soon as this process has ended.
/// </summary>
internal sealed class TrayAgent
{
    private const byte Attach = (byte)'A';
    private static string PlayerPath => Path.Combine(AppContext.BaseDirectory, PlayerHandoff.PlayerExe);
    private readonly string name;
    private readonly Func<int?, bool> start;
    private readonly object gate = new();
    private Task last = Task.CompletedTask;
    internal TrayAgent(string name, Func<int?, bool> start) { this.name = name; this.start = start; }

    /// <summary>Starts the tray process; a second one ends by itself. False without the player beside this program (a development build).</summary>
    public static bool TryStart(int? attached = null)
    {
        if (!File.Exists(PlayerPath)) return false;
        try
        {
            var info = new ProcessStartInfo(PlayerPath) { UseShellExecute = false, ArgumentList = { "--tray" } };
            if (attached is { } process) { info.ArgumentList.Add("--attached"); info.ArgumentList.Add(process.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
            using var started = Process.Start(info);
            return started is not null;
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException) { return false; }
    }
    /// <summary>Null when there is no tray process to work with; the application then shows an icon itself.</summary>
    public static async Task<TrayAgent?> AttachAsync()
    {
        if (!File.Exists(PlayerPath)) return null;
        var agent = new TrayAgent("NeveMedia.Tray." + SingleInstance.Suffix(SingleInstance.Scope), TryStart);
        return await agent.ConnectAsync().ConfigureAwait(false) ? agent : null;
    }

    public void SetText(string text) => Post('T', text);
    /// <summary>Shown once for as long as the tray process lives, however often this application starts.</summary>
    public void Hint(string text) => Post('H', text);
    public void Info(string text) => Post('I', text);
    public void Warn(string text) => Post('W', text);
    /// <summary>The user is ending NeveMedia altogether: takes the icon away too.</summary>
    public Task QuitAsync() => Post('Q', "", reconnect: false).WaitAsync(TimeSpan.FromSeconds(2)).ContinueWith(_ => { }, TaskScheduler.Default);

    internal async Task<bool> ConnectAsync()
    {
        long end = Environment.TickCount64 + 5000;
        bool started = false;
        do
        {
            // The mutex tells whether a tray process is alive without waiting for its pipe.
            if (started || Mutex.TryOpenExisting("Local\\" + name, out var alive) && Release(alive))
            {
                if (await SendAsync(Attach, "").ConfigureAwait(false) is { } accepted) return accepted;
            }
            if (!started && !(started = start(Environment.ProcessId))) return false;
            await Task.Delay(30).ConfigureAwait(false);
        } while (Environment.TickCount64 < end);
        return false;
        static bool Release(Mutex mutex) { mutex.Dispose(); return true; }
    }
    // One after the other, off the UI thread.
    private Task Post(char command, string text, bool reconnect = true)
    {
        lock (gate) return last = Next(last);
        async Task Next(Task previous)
        {
            await previous.ConfigureAwait(false);
            if (await SendAsync((byte)command, text).ConfigureAwait(false) is not null || !reconnect) return;
            // The tray process was ended by something else: bring the icon back.
            if (await ConnectAsync().ConfigureAwait(false)) await SendAsync((byte)command, text).ConfigureAwait(false);
        }
    }
    /// <summary>The answer, or null when nobody answered.</summary>
    private async Task<bool?> SendAsync(byte command, string text)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            using NamedPipeClientStream client = new(".", name, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            await client.ConnectAsync(500, timeout.Token).ConfigureAwait(false);
            await client.WriteAsync(Encode(command, text), timeout.Token).ConfigureAwait(false);
            byte[] answer = new byte[1];
            await client.ReadExactlyAsync(answer, timeout.Token).ConfigureAwait(false);
            return answer[0] == 1;
        }
        catch (Exception error) when (error is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException) { return null; }
    }
    internal static byte[] Encode(byte command, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var frame = new byte[5 + bytes.Length];
        frame[0] = command;
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(1), bytes.Length);
        bytes.CopyTo(frame, 5);
        return frame;
    }
}
