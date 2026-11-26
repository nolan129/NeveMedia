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
    internal string PipeName => pipeName;
    public SingleInstance(string? testScope = null)
    {
        using var identity = WindowsIdentity.GetCurrent();
        string scope = $"{identity.User?.Value}:{Process.GetCurrentProcess().SessionId}:{testScope}";
        string suffix = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope)))[..24];
        pipeName = $"NeveMedia.Desktop.{suffix}";
        mutex = new Mutex(false, $"Local\\{pipeName}");
        try { IsPrimary = mutex.WaitOne(0); }
        catch (AbandonedMutexException) { IsPrimary = true; }
    }
    public void Listen(Action activate) => listener = Task.Run(async () =>
    {
        while (!lifetime.IsCancellationRequested)
        {
            try
            {
                using NamedPipeServerStream server = new(pipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(lifetime.Token);
                using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                readTimeout.CancelAfter(TimeSpan.FromSeconds(2));
                byte[] command = new byte[8];
                await server.ReadExactlyAsync(command, readTimeout.Token);
                if (command.AsSpan().SequenceEqual("activate"u8))
                {
                    activate();
                    await server.WriteAsync(new byte[] { 1 }, readTimeout.Token);
                    await server.FlushAsync(readTimeout.Token);
                }
            }
            catch (OperationCanceledException) { if (lifetime.IsCancellationRequested) return; }
            catch (IOException) { if (lifetime.IsCancellationRequested) return; }
        }
    }, lifetime.Token);

    public async Task<bool> ActivateExisting()
    {
        // Also covers simultaneous startup before the primary has bound its pipe.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        while (!timeout.IsCancellationRequested)
        {
            try
            {
                using NamedPipeClientStream client = new(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await client.ConnectAsync(timeout.Token);
                // Transfer the launched secondary's foreground permission to the actual pipe owner.
                if (NativeMethods.GetNamedPipeServerProcessId(client.SafePipeHandle, out uint processId))
                    NativeMethods.AllowSetForegroundWindow(processId);
                await client.WriteAsync("activate"u8.ToArray(), timeout.Token);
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
