using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace NeveMedia.Infrastructure.Windows.Sharing;

/// <summary>Dedicated STA with a pumping message-only HWND. No UI thread sleeps, WPF dependency or OLE delayed data.</summary>
internal sealed class StaMessageWindow : IAsyncDisposable
{
    private const uint WorkMessage = 0x8001;
    private readonly ConcurrentQueue<Action> queue = new();
    private readonly TaskCompletionSource<nint> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Thread thread;
    private readonly NativeClipboardMethods.WindowProc windowProc;
    private readonly object gate = new();
    private bool disposed;
    private readonly bool listen;
    private long updates;
    private uint sequence;
    public long Updates => Interlocked.Read(ref updates);
    public uint Sequence => Volatile.Read(ref sequence);

    public StaMessageWindow(bool listen)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows clipboard requires Windows.");
        this.listen = listen;
        windowProc = OnMessage;
        thread = new Thread(Run) { IsBackground = true, Name = "NeveMedia clipboard STA" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    private void Run()
    {
        var className = "NeveMedia.Clipboard." + Guid.NewGuid().ToString("N");
        nint window = 0;
        ushort atom = 0;
        try
        {
            var cls = new NativeClipboardMethods.WindowClass { ClassName = className,
                Procedure = Marshal.GetFunctionPointerForDelegate(windowProc) };
            atom = NativeClipboardMethods.RegisterClass(ref cls);
            if (atom == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            window = NativeClipboardMethods.CreateWindowEx(0, className, "NeveMedia clipboard", 0, 0, 0, 0, 0, new nint(-3), 0, 0, 0);
            if (window == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            if (listen && !NativeClipboardMethods.AddClipboardFormatListener(window)) throw new Win32Exception(Marshal.GetLastWin32Error());
            ready.TrySetResult(window);
            int result;
            while ((result = NativeClipboardMethods.GetMessage(out var message, 0, 0, 0)) > 0)
            {
                NativeClipboardMethods.TranslateMessage(ref message);
                NativeClipboardMethods.DispatchMessage(ref message);
            }
            if (result < 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        catch (Exception error)
        {
            ready.TrySetException(error);
            // Drain queued completions: they observe disposal/failure rather than hanging forever.
            lock (gate) disposed = true;
            while (queue.TryDequeue(out var action)) action();
        }
        finally
        {
            if (window != 0)
            {
                if (listen) NativeClipboardMethods.RemoveClipboardFormatListener(window);
                NativeClipboardMethods.DestroyWindow(window);
            }
            if (atom != 0) NativeClipboardMethods.UnregisterClass(className, 0);
        }
    }

    private nint OnMessage(nint hwnd, uint message, nuint wParam, nint lParam)
    {
        if (message == WorkMessage)
        {
            while (queue.TryDequeue(out var action)) action();
            return 0;
        }
        if (message == 0x031D)
        {
            Interlocked.Increment(ref updates);
            Volatile.Write(ref sequence, NativeClipboardMethods.GetClipboardSequenceNumber());
            return 0; // Status only. Never infer paste/delivery or trigger cleanup here.
        }
        if (message == 0x0010) { NativeClipboardMethods.PostQuitMessage(0); return 0; }
        return NativeClipboardMethods.DefWindowProc(hwnd, message, wParam, lParam);
    }

    public async Task<T> InvokeAsync<T>(Func<nint, T> command, CancellationToken cancellationToken)
    {
        var hwnd = await ready.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            queue.Enqueue(() =>
            {
                try
                {
                    ObjectDisposedException.ThrowIf(disposed, this);
                    cancellationToken.ThrowIfCancellationRequested();
                    completion.TrySetResult(command(hwnd));
                }
                catch (OperationCanceledException) { completion.TrySetCanceled(cancellationToken); }
                catch (Exception error) { completion.TrySetException(error); }
            });
            if (!NativeClipboardMethods.PostMessage(hwnd, WorkMessage, 0, 0))
                completion.TrySetException(new Win32Exception(Marshal.GetLastWin32Error()));
        }
        return await completion.Task.ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        nint hwnd;
        try { hwnd = await ready.Task.ConfigureAwait(false); }
        catch { await Task.Run(thread.Join).ConfigureAwait(false); return; }
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            NativeClipboardMethods.PostMessage(hwnd, 0x0010, 0, 0);
        }
        await Task.Run(thread.Join).ConfigureAwait(false);
    }
}
