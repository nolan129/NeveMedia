using System.Diagnostics;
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
    private Task? listener;
    public bool IsPrimary { get; }
    public SingleInstance()
    {
        using var identity = WindowsIdentity.GetCurrent();
        string scope = $"{identity.User?.Value}:{Process.GetCurrentProcess().SessionId}";
        string suffix = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope)))[..24];
        pipeName = $"NeveMedia.Desktop.{suffix}";
        mutex = new Mutex(true, $"Local\\{pipeName}", out bool created);
        IsPrimary = created;
    }
    public void Listen(Action activate) => listener = Task.Run(async () =>
    {
        while (!lifetime.IsCancellationRequested)
        {
            try
            {
                using NamedPipeServerStream server = new(pipeName, PipeDirection.In, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(lifetime.Token);
                using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                readTimeout.CancelAfter(TimeSpan.FromSeconds(2));
                byte[] command = new byte[8];
                await server.ReadExactlyAsync(command, readTimeout.Token);
                if (command.AsSpan().SequenceEqual("activate"u8)) activate();
            }
            catch (OperationCanceledException) { if (lifetime.IsCancellationRequested) return; }
            catch (IOException) when (!lifetime.IsCancellationRequested) { await Task.Delay(50, lifetime.Token); }
        }
    }, lifetime.Token);

    public async Task<bool> ActivateExisting()
    {
        // Also covers simultaneous startup before the primary has bound its pipe.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        try
        {
            using NamedPipeClientStream client = new(".", pipeName, PipeDirection.Out, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await client.ConnectAsync(timeout.Token);
            await client.WriteAsync("activate"u8.ToArray(), timeout.Token);
            await client.FlushAsync(timeout.Token);
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (IOException) { return false; }
    }
    public void Dispose()
    {
        lifetime.Cancel();
        // No mutex ownership is taken by secondary instances.
        if (IsPrimary) mutex.ReleaseMutex();
        mutex.Dispose();
        // The asynchronous listener may still observe this token while closing its pipe.
        if (listener is null || listener.IsCompleted) lifetime.Dispose();
        else _ = listener.ContinueWith(_ => lifetime.Dispose(), TaskScheduler.Default);
    }
}
