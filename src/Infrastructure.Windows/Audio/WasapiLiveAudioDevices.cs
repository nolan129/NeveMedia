using NAudio.CoreAudioApi;
using NeveMedia.Application.Ai;

namespace NeveMedia.Infrastructure.Windows.Audio;

public sealed class WasapiLiveAudioDevices : ILiveAudioDevices
{
    public IReadOnlyList<LiveAudioDevice> List()
    {
        using var enumerator = new MMDeviceEnumerator();
        var result = new List<LiveAudioDevice>();
        foreach (var flow in new[] { DataFlow.Render, DataFlow.Capture })
        {
            string? defaultId = null;
            try { using var device = enumerator.GetDefaultAudioEndpoint(flow, Role.Multimedia); defaultId = device.ID; }
            catch (System.Runtime.InteropServices.COMException) { /* No default endpoint is a valid empty-device state. */ }
            foreach (var endpoint in enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active))
            {
                using (endpoint) result.Add(new(endpoint.ID, endpoint.FriendlyName, endpoint.ID == defaultId,
                    flow == DataFlow.Render ? LiveAudioSourceKind.SystemLoopback : LiveAudioSourceKind.Microphone));
            }
        }
        return result;
    }
}
