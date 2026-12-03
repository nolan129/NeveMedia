using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace NeveMedia.Infrastructure.Ai.Live;

/// <summary>Raw PCM16 stereo 44.1 kHz. The adapter uses the same normalizer as endpoint capture.</summary>
public sealed record ProcessAudioPacket(long ElapsedUs, ReadOnlyMemory<byte> Pcm);

public interface IProcessLoopbackSource : IAsyncDisposable
{
    event Action<ProcessAudioPacket>? Packet;
    event Action<string>? Faulted;
    Task StartAsync(int processId, CancellationToken cancellationToken = default);
    Task StopAsync();
}

/// <summary>Only INCLUDE_TARGET_PROCESS_TREE is supported. No endpoint/system fallback exists.</summary>
[SupportedOSPlatform("windows")]
public sealed class ProcessLoopbackSource : IProcessLoopbackSource
{
    public static bool IsSupported => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348);
    public const string UnsupportedReason = "Thu âm ứng dụng cần Windows build 20348 trở lên.";
    public const string ProcessClosed = "Ứng dụng đã đóng";
    private readonly object sync = new();
    private Run? active;
    private bool disposed;
    public event Action<ProcessAudioPacket>? Packet;
    public event Action<string>? Faulted;

    private sealed class Run
    {
        public readonly CancellationTokenSource Life = new();
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public async Task StartAsync(int processId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsSupported) throw new NotSupportedException(UnsupportedReason);
        if (processId <= 0 || processId == Environment.ProcessId) throw new ArgumentException("Hãy chọn ứng dụng khác NeveMedia.");
        Run run;
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (active is not null) throw new InvalidOperationException("Đang thu âm ứng dụng.");
            active = run = new();
            var thread = new Thread(() => Capture(run, processId)) { IsBackground = true, Name = "Live process loopback" };
            try { thread.SetApartmentState(ApartmentState.MTA); thread.Start(); }
            catch { active = null; run.Life.Dispose(); throw; }
        }
        using var cancel = cancellationToken.Register(() => { lock (sync) { if (active == run) run.Life.Cancel(); } });
        try { await run.Started.Task.ConfigureAwait(false); }
        catch { await run.Stopped.Task.ConfigureAwait(false); throw; }
    }

    public Task StopAsync()
    {
        lock (sync)
        {
            if (active is not { } run) return Task.CompletedTask;
            run.Life.Cancel();
            return run.Stopped.Task;
        }
    }
    public async ValueTask DisposeAsync()
    {
        lock (sync) disposed = true;
        await StopAsync().ConfigureAwait(false);
    }

    private void Capture(Run run, int pid)
    {
        IAudioClient? audio = null;
        IAudioCaptureClient? capture = null;
        Process? process = null;
        AutoResetEvent? ready = null;
        bool initialized = false, started = false;
        try
        {
            Check(CoInitializeEx(IntPtr.Zero, 0)); initialized = true;
            try
            {
                process = Process.GetProcessById(pid);
                // Open and retain the original process handle, so PID reuse cannot switch the target.
                _ = process.Handle;
                if (process.HasExited) throw new IOException(ProcessClosed);
            }
            catch (ArgumentException) { throw new IOException(ProcessClosed); }
            catch (Win32Exception e) { throw new IOException("Không truy cập được ứng dụng đã chọn. Kiểm tra quyền của ứng dụng.", e); }

            using var activation = new Activation();
            var parameters = new ActivationParams { ActivationType = 1, ProcessId = (uint)pid, Mode = 0 };
            IntPtr blob = Marshal.AllocCoTaskMem(Marshal.SizeOf<ActivationParams>());
            IActivateOperation? operation = null;
            try
            {
                Marshal.StructureToPtr(parameters, blob, false);
                var variant = new PropVariant { Type = 65, Blob = new Blob { Size = (uint)Marshal.SizeOf<ActivationParams>(), Data = blob } };
                Guid iid = typeof(IAudioClient).GUID;
                Check(ActivateAudioInterfaceAsync("VAD\\Process_Loopback", ref iid, ref variant, activation, out operation));
                // Cancellation/timeout abandon the callback safely; a late result releases its own IUnknown.
                activation.Ready.Task.WaitAsync(TimeSpan.FromSeconds(8), run.Life.Token).GetAwaiter().GetResult();
                IntPtr pointer = activation.Take();
                try { audio = (IAudioClient)Marshal.GetObjectForIUnknown(pointer); }
                finally { Marshal.Release(pointer); }
            }
            finally
            {
                Release(operation);
                Marshal.FreeCoTaskMem(blob);
            }
            run.Life.Token.ThrowIfCancellationRequested();
            if (process.HasExited) throw new IOException(ProcessClosed);
            // Explicit PCM, as in Microsoft's ApplicationLoopback sample. GetMixFormat is not required.
            var format = new WaveFormat { Tag = 1, Channels = 2, Rate = 44100, BytesPerSecond = 176400, BlockAlign = 4, Bits = 16 };
            ready = new AutoResetEvent(false);
            Check(audio.Initialize(0, 0x00020000 | 0x00040000 | 0x80000000, 0, 0, ref format, IntPtr.Zero));
            Check(audio.SetEventHandle(ready.SafeWaitHandle.DangerousGetHandle()));
            Check(audio.GetService(typeof(IAudioCaptureClient).GUID, out object service));
            capture = (IAudioCaptureClient)service;
            var clock = Stopwatch.StartNew();
            Check(audio.Start()); started = true;
            run.Started.TrySetResult();
            WaitHandle[] waits = [run.Life.Token.WaitHandle, ready];
            while (!run.Life.IsCancellationRequested)
            {
                // Also poll the original process during silence; process loopback otherwise stays silent forever.
                if (process.HasExited) throw new IOException(ProcessClosed);
                if (WaitHandle.WaitAny(waits, 100) == 0) break;
                Check(capture.GetNextPacketSize(out uint available));
                while (available > 0 && !run.Life.IsCancellationRequested)
                {
                    Check(capture.GetBuffer(out IntPtr data, out uint frames, out uint flags, out _, out _));
                    try
                    {
                        if (frames > 44100) throw new IOException("Ứng dụng trả gói âm thanh quá lớn.");
                        byte[] pcm = new byte[checked((int)frames * 4)];
                        if ((flags & 2) == 0 && pcm.Length > 0) Marshal.Copy(data, pcm, 0, pcm.Length);
                        if (frames > 0) Packet?.Invoke(new(clock.Elapsed.Ticks / 10, pcm));
                    }
                    finally { Check(capture.ReleaseBuffer(frames)); }
                    Check(capture.GetNextPacketSize(out available));
                }
            }
        }
        catch (OperationCanceledException) when (run.Life.IsCancellationRequested) { run.Started.TrySetCanceled(run.Life.Token); }
        catch (Exception e)
        {
            var error = e is IOException ? e : new IOException(e is TimeoutException
                ? "Ứng dụng không phản hồi khi mở nguồn âm thanh (quá 8 giây)."
                : $"Không thu được âm thanh ứng dụng (0x{e.HResult:X8}). Kiểm tra quyền và chọn lại ứng dụng.", e);
            run.Started.TrySetException(error);
            if (!run.Life.IsCancellationRequested)
                try { Faulted?.Invoke(error.Message); }
                catch (Exception) { Trace.TraceError("Live process audio fault subscriber failed."); }
        }
        finally
        {
            try
            {
                try { if (started && audio is not null) Check(audio.Stop()); }
                catch (Exception e) { Trace.TraceWarning("Live process audio stop: {0}", e.Message); }
                Release(capture); Release(audio); ready?.Dispose(); process?.Dispose();
            }
            finally
            {
                if (initialized) CoUninitialize();
                lock (sync) { if (active == run) active = null; run.Life.Dispose(); }
                run.Stopped.TrySetResult();
            }
        }
    }

    private static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);
    private static void Release(object? value)
    {
        try { if (value is not null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value); }
        catch (Exception e) { Trace.TraceError("Live process COM cleanup: {0}", e.Message); }
    }

    // Native ABI: PROPVARIANT's union starts at 8; BLOB pointer is naturally aligned on x86/x64.
    [StructLayout(LayoutKind.Sequential)] private struct ActivationParams { public uint ActivationType, ProcessId, Mode; }
    [StructLayout(LayoutKind.Sequential)] private struct Blob { public uint Size; public IntPtr Data; }
    [StructLayout(LayoutKind.Explicit)] private struct PropVariant { [FieldOffset(0)] public ushort Type; [FieldOffset(8)] public Blob Blob; }
    [StructLayout(LayoutKind.Sequential, Pack = 2)] private struct WaveFormat
    { public ushort Tag, Channels; public uint Rate, BytesPerSecond; public ushort BlockAlign, Bits, Extra; }

    [DllImport("ole32.dll")] private static extern int CoInitializeEx(IntPtr reserved, uint mode);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();
    [DllImport("Mmdevapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int ActivateAudioInterfaceAsync(string path, ref Guid iid, ref PropVariant parameters,
        IActivateCompletion completion, out IActivateOperation operation);

    [ComVisible(true), Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IActivateCompletion { [PreserveSig] int ActivateCompleted(IActivateOperation operation); }
    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IActivateOperation { [PreserveSig] int GetActivateResult(out int result, out IntPtr activated); }
    [ComVisible(true), Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAgileObject { }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class Activation : IActivateCompletion, IAgileObject, IDisposable
    {
        private readonly object sync = new();
        private IntPtr pointer;
        private bool abandoned;
        public TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int ActivateCompleted(IActivateOperation operation)
        {
            IntPtr result = IntPtr.Zero;
            try
            {
                Check(operation.GetActivateResult(out int hr, out result)); Check(hr);
                if (result == IntPtr.Zero) throw new IOException("Ứng dụng không trả nguồn âm thanh.");
                lock (sync)
                {
                    if (!abandoned) { pointer = result; result = IntPtr.Zero; Ready.TrySetResult(); }
                }
            }
            catch (Exception e) { Ready.TrySetException(e); }
            finally { if (result != IntPtr.Zero) Marshal.Release(result); }
            return 0;
        }
        public IntPtr Take() { lock (sync) { var result = pointer; pointer = IntPtr.Zero; return result; } }
        public void Dispose()
        {
            lock (sync)
            {
                abandoned = true;
                if (pointer != IntPtr.Zero) { Marshal.Release(pointer); pointer = IntPtr.Zero; }
            }
        }
    }

    // Keep every preceding vtable slot, even when unused.
    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int mode, uint flags, long duration, long periodicity, ref WaveFormat format, IntPtr session);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint padding);
        [PreserveSig] int IsFormatSupported(int mode, IntPtr format, out IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long normal, out long minimum);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr handle);
        [PreserveSig] int GetService([In, MarshalAs(UnmanagedType.LPStruct)] Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }
    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong position, out ulong qpc);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }
}
