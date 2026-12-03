using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NeveMedia.Application.Ai;
using NeveMedia.Infrastructure.Ai.Live;
using NeveMedia.Infrastructure.Windows.Audio;

namespace NeveMedia.Desktop.Services.Ai;

public sealed class LiveAudioDevices : ILiveAudioDevices
{
    public bool SupportsApplicationAudio => ProcessLoopbackSource.IsSupported;
    public IReadOnlyList<LiveAudioDevice> List()
    {
        var result = new List<LiveAudioDevice>();
        try { result.AddRange(new WasapiLiveAudioDevices().List()); }
        catch (Exception e) when (e is COMException or InvalidOperationException)
        { Trace.TraceWarning("Live endpoints unavailable: {0}", e.Message); }
        if (!SupportsApplicationAudio) return result;
        var audible = new HashSet<int>();
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (var endpoint in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                using (endpoint)
                {
                    try
                    {
                        var sessions = endpoint.AudioSessionManager.Sessions;
                        for (int i = 0; i < sessions.Count; i++)
                        {
                            using var session = sessions[i];
                            if (session.State == AudioSessionState.AudioSessionStateActive && session.GetProcessID is > 0 and <= int.MaxValue)
                                audible.Add((int)session.GetProcessID);
                        }
                    }
                    catch (COMException e) { Trace.TraceWarning("Live audio sessions unavailable: {0}", e.Message); }
                }
            }
        }
        catch (COMException e) { Trace.TraceWarning("Live audio enumeration unavailable: {0}", e.Message); }
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.Id == Environment.ProcessId || process.ProcessName.StartsWith("NeveMedia", StringComparison.OrdinalIgnoreCase) || process.HasExited) continue;
                    if (process.MainWindowHandle == IntPtr.Zero && !audible.Contains(process.Id)) continue;
                    string title = process.MainWindowTitle;
                    result.Add(new(process.Id.ToString(CultureInfo.InvariantCulture),
                        $"{process.ProcessName}{(title.Length == 0 ? "" : " · " + title)} · PID {process.Id}", false, LiveAudioSourceKind.Application));
                }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException)
                { /* Processes can exit or deny access during a refresh. */ }
            }
        }
        return result.OrderBy(d => d.Kind).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }
}
