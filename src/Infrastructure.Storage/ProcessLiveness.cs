using System.ComponentModel;
using System.Diagnostics;
using NeveMedia.Application;
using NeveMedia.Domain;

namespace NeveMedia.Infrastructure.Storage;

public sealed class ProcessLivenessProbe : IProcessLiveness
{
    public static ProcessIdentity Current
    {
        get { using var process = Process.GetCurrentProcess(); return new(process.Id, process.StartTime.ToUniversalTime()); }
    }
    public ProcessLiveness Probe(ProcessIdentity identity)
    {
        try
        {
            using var process = Process.GetProcessById(identity.Pid);
            if (process.HasExited) return ProcessLiveness.Dead;
            return process.StartTime.ToUniversalTime().Ticks == identity.StartedUtc.UtcTicks ? ProcessLiveness.Alive : ProcessLiveness.Dead;
        }
        catch (ArgumentException) { return ProcessLiveness.Dead; }
        catch (InvalidOperationException) { return ProcessLiveness.Dead; }
        catch (Win32Exception) { return ProcessLiveness.Unknown; }
    }
}
