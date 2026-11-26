using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using ComDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace NeveMedia.PoC3;

public sealed class ClipboardService : IAsyncDisposable
{
    private readonly TaskCompletionSource<Dispatcher> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly SemaphoreSlim commands = new(1);
    private readonly Thread thread;
    private HwndSource? window;
    private long updates;
    private uint sequence;
    private bool disposed;

    private ClipboardService()
    {
        thread = new Thread(Run) { IsBackground = true, Name = "PoC3 clipboard STA" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    public long UpdateCount => Interlocked.Read(ref updates);
    public uint LastSequence => Volatile.Read(ref sequence);

    public async Task<ListenerStatus> ReadStatusAsync()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var dispatcher = await ready.Task;
        return await dispatcher.InvokeAsync(() => new ListenerStatus(UpdateCount, LastSequence,
            Thread.CurrentThread.GetApartmentState().ToString()));
    }

    public static async Task<ClipboardService> StartAsync()
    {
        var service = new ClipboardService();
        await service.ready.Task;
        return service;
    }

    private void Run()
    {
        var initialized = false;
        try
        {
            Marshal.ThrowExceptionForHR(NativeMethods.OleInitialize(0));
            initialized = true;
            var dispatcher = Dispatcher.CurrentDispatcher;
            window = new HwndSource(new HwndSourceParameters("PoC3 clipboard listener")
            {
                ParentWindow = new nint(-3), Width = 1, Height = 1, WindowStyle = 0
            });
            window.AddHook(OnMessage);
            if (!NativeMethods.AddClipboardFormatListener(window.Handle))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            ready.SetResult(dispatcher);
            Dispatcher.Run();
        }
        catch (Exception error) { ready.TrySetException(error); }
        finally
        {
            if (window != null)
            {
                NativeMethods.RemoveClipboardFormatListener(window.Handle);
                window.Dispose();
            }
            if (initialized) NativeMethods.OleUninitialize();
        }
    }

    private nint OnMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == NativeMethods.ClipboardUpdate)
        {
            Interlocked.Increment(ref updates);
            Volatile.Write(ref sequence, NativeMethods.GetClipboardSequenceNumber());
        }
        return 0; // Status only; never publish, clear or delete from a notification.
    }

    public Task<PublishResult> PublishAsync(ClipboardPacket packet)
    {
        var validated = ClipboardPacket.Create(packet.FilePath, packet.Id);
        return ExecuteAsync(() => PublishOnStaAsync(CreateData(validated)));
    }

    private static DataObject CreateData(ClipboardPacket packet)
    {
        var data = new DataObject();
        data.SetFileDropList(new StringCollection { packet.FilePath });
        data.SetData(ClipboardFormats.DropEffect, new MemoryStream(BitConverter.GetBytes(1u)), false);
        data.SetData(ClipboardFormats.Marker, new MemoryStream(packet.Id.ToByteArray()), false);
        data.SetData(ClipboardFormats.Exclude, new MemoryStream(new byte[] { 0 }), false);
        data.SetData(ClipboardFormats.History, new MemoryStream(BitConverter.GetBytes(0u)), false);
        data.SetData(ClipboardFormats.Cloud, new MemoryStream(BitConverter.GetBytes(0u)), false);
        return data;
    }

    private static async Task<PublishResult> PublishOnStaAsync(DataObject data)
    {
        Debug.Assert(Thread.CurrentThread.GetApartmentState() == ApartmentState.STA);
        var clock = Stopwatch.StartNew();
        var hr = NativeMethods.CannotOpen;
        var set = false;
        var attempts = 0;
        while (attempts < 5 && clock.ElapsedMilliseconds < 1500)
        {
            attempts++;
            if (!set)
            {
                hr = NativeMethods.OleSetClipboard((ComDataObject)data);
                set = hr >= 0;
            }
            if (set)
            {
                if (NativeMethods.OleIsCurrentClipboard((ComDataObject)data) != 0)
                    return new("Superseded", attempts, clock.Elapsed.TotalMilliseconds, 1);
                hr = NativeMethods.OleFlushClipboard();
            }
            if (hr >= 0) return new("Published", attempts, clock.Elapsed.TotalMilliseconds, hr);
            if (hr != NativeMethods.CannotOpen) return new("Failed", attempts, clock.Elapsed.TotalMilliseconds, hr);
            if (attempts == 5) break;
            var delay = (50 << (attempts - 1)) + Random.Shared.Next(0, 16);
            if (clock.Elapsed.TotalMilliseconds + delay >= 1500) break;
            await Task.Delay(delay); // Dispatcher keeps pumping; no UI-thread sleeps.
        }
        return new("Busy", attempts, clock.Elapsed.TotalMilliseconds, hr);
    }

    public Task<RevokeResult> RevokeAsync(ClipboardPacket packet) => ExecuteAsync(() =>
    {
        // Exactly ONE OpenClipboard: ownership check and clear share this lock.
        if (!NativeMethods.OpenClipboard(window!.Handle))
            return Task.FromResult(new RevokeResult("Busy", 1, Marshal.GetLastWin32Error()));
        try
        {
            if (!ClipboardInspector.MatchesLocked(packet))
                return Task.FromResult(new RevokeResult("Foreign", 1, 0));
            if (!NativeMethods.EmptyClipboard())
                return Task.FromResult(new RevokeResult("Failed", 1, Marshal.GetLastWin32Error()));
            return Task.FromResult(new RevokeResult("Revoked", 1, 0));
        }
        catch (InvalidDataException) { return Task.FromResult(new RevokeResult("Foreign", 1, 0)); }
        catch (Win32Exception error) { return Task.FromResult(new RevokeResult("Unreadable", 1, error.NativeErrorCode)); }
        finally { NativeMethods.CloseClipboard(); }
    });

    private async Task<T> ExecuteAsync<T>(Func<Task<T>> command)
    {
        await commands.WaitAsync();
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var dispatcher = await ready.Task;
            return await dispatcher.InvokeAsync(command).Task.Unwrap();
        }
        finally { commands.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        await commands.WaitAsync();
        try
        {
            if (disposed) return;
            disposed = true;
            var dispatcher = await ready.Task;
            dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
            await Task.Run(thread.Join);
        }
        finally { commands.Release(); }
    }
}
