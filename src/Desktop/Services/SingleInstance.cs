using System.Diagnostics;
using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace NeveMedia.Desktop.Services;

internal sealed class SingleInstance : IDisposable
{
    private readonly Mutex mutex;
    private readonly string pipeName;
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource? accepting;
    private Task? listener;
    public bool IsPrimary { get; }
    internal string PipeName => pipeName;
    internal const int MaxPathCharacters = 32767;
    internal const int MaxPathBytes = 128 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    /// <summary>Set only to try a build beside the installed one; the Rust processes read the same variable (ipc.rs).</summary>
    internal static string? Scope => Environment.GetEnvironmentVariable("NEVEMEDIA_DESKTOP_SCOPE");
    internal static string Suffix(string? scope)
    {
        using var identity = WindowsIdentity.GetCurrent();
        string text = $"{identity.User?.Value}:{Process.GetCurrentProcess().SessionId}:{scope}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..24];
    }
    public SingleInstance(string? testScope = null)
    {
        pipeName = $"NeveMedia.Desktop.{Suffix(testScope)}";
        mutex = new Mutex(false, $"Local\\{pipeName}");
        try { IsPrimary = mutex.WaitOne(0); }
        catch (AbandonedMutexException) { IsPrimary = true; }
    }
    public void Listen(Action activate) => Listen(_ => activate());
    public void Listen(Action<string?> activate) => Listen(activate, null);
    public void Listen(Action<string?> activate, Action<ShellRequest>? command)
    {
        if (!IsPrimary || listener is not null) throw new InvalidOperationException("Only the primary may start one activation listener.");
        var accept = accepting = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        listener = Task.Run(async () =>
    {
        while (!accept.IsCancellationRequested)
        {
            try
            {
                using NamedPipeServerStream server = new(pipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(accept.Token);
                using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                readTimeout.CancelAfter(TimeSpan.FromSeconds(2));
                var (path, request) = await ReadAsync(server, readTimeout.Token);
                if (request is null) activate(path);
                else if (command is not null) command(request);
                else throw new InvalidDataException("Shell commands are not accepted here.");
                await server.WriteAsync(new byte[] { 1 }, readTimeout.Token);
                await server.FlushAsync(readTimeout.Token);
            }
            catch (OperationCanceledException) { if (accept.IsCancellationRequested) return; }
            catch (IOException) { if (lifetime.IsCancellationRequested) return; }
            catch (InvalidDataException) { if (lifetime.IsCancellationRequested) return; }
            catch (ArgumentException) { if (lifetime.IsCancellationRequested) return; }
            catch (UnauthorizedAccessException) { if (lifetime.IsCancellationRequested) return; }
        }
    }, lifetime.Token);
    }

    /// <summary>Accepts no new request; one that is being read is still answered. Listen may be called again afterwards.</summary>
    public async Task StopListeningAsync()
    {
        if (listener is not { } running) return;
        accepting!.Cancel();
        await running;
        accepting.Dispose(); accepting = null; listener = null;
    }

    public Task<bool> ActivateExisting() => ActivateExisting(null);
    public async Task<bool> ActivateExisting(string? filePath, TimeSpan? patience = null)
    {
        var request = EncodeRequest(filePath);
        // Also covers simultaneous startup before the primary has bound its pipe.
        using var timeout = new CancellationTokenSource(patience ?? TimeSpan.FromSeconds(4));
        while (!timeout.IsCancellationRequested)
        {
            try
            {
                using NamedPipeClientStream client = new(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await client.ConnectAsync(timeout.Token);
                // Transfer the launched secondary's foreground permission to the actual pipe owner.
                if (NativeMethods.GetNamedPipeServerProcessId(client.SafePipeHandle, out uint processId))
                    NativeMethods.AllowSetForegroundWindow(processId);
                await client.WriteAsync(request, timeout.Token);
                await client.FlushAsync(timeout.Token);
                byte[] acknowledgment = new byte[1];
                await client.ReadExactlyAsync(acknowledgment, timeout.Token);
                return acknowledgment[0] == 1;
            }
            catch (OperationCanceledException) { return false; }
            catch (IOException)
            {
                try { await Task.Delay(50, timeout.Token); }
                catch (OperationCanceledException) { return false; }
            }
        }
        return false;
    }

    internal static string ValidateFilePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > MaxPathCharacters || path.Contains('\0') ||
            !Path.IsPathFullyQualified(path)) throw new ArgumentException("Cần đường dẫn file tuyệt đối, trong giới hạn Windows.", nameof(path));
        var full = Path.GetFullPath(path);
        if (full.Length > MaxPathCharacters || !File.Exists(full)) throw new FileNotFoundException("File cần mở không còn tồn tại.", full);
        return full;
    }
    internal static byte[] EncodeRequest(string? filePath)
    {
        if (filePath is null) return "activate"u8.ToArray();
        var bytes = StrictUtf8.GetBytes(ValidateFilePath(filePath));
        if (bytes.Length > MaxPathBytes) throw new ArgumentException("Activation payload is too long.", nameof(filePath));
        var request = new byte[12 + bytes.Length];
        "openfile"u8.CopyTo(request);
        BinaryPrimitives.WriteInt32LittleEndian(request.AsSpan(8), bytes.Length);
        bytes.CopyTo(request, 12);
        return request;
    }
    internal static async Task<string?> ReadRequestAsync(Stream stream, CancellationToken cancellationToken = default) =>
        (await ReadAsync(stream, cancellationToken).ConfigureAwait(false)).Path;
    internal static async Task<(string? Path, ShellRequest? Command)> ReadAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        var header = new byte[8];
        await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        if (header.AsSpan().SequenceEqual("activate"u8)) return (null, null);
        bool command = header.AsSpan().SequenceEqual("shellcmd"u8);
        if (!command && !header.AsSpan().SequenceEqual("openfile"u8)) throw new InvalidDataException("Unknown activation command.");
        var size = new byte[4];
        await stream.ReadExactlyAsync(size, cancellationToken).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadInt32LittleEndian(size);
        if (length is <= 0 or > MaxPathBytes) throw new InvalidDataException("Activation path outside payload bounds.");
        var payload = new byte[length];
        await stream.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);
        var text = StrictUtf8.GetString(payload);
        return command ? (null, ShellRequest.Parse(text)) : (ValidateFilePath(text), null);
    }
    public void Dispose()
    {
        lifetime.Cancel();
        // No mutex ownership is taken by secondary instances.
        if (IsPrimary) mutex.ReleaseMutex();
        mutex.Dispose();
        // The asynchronous listener may still observe this token while closing its pipe.
        if (listener is null || listener.IsCompleted) lifetime.Dispose();
        else _ = listener.ContinueWith(task => { _ = task.Exception; lifetime.Dispose(); }, TaskScheduler.Default);
    }
}
