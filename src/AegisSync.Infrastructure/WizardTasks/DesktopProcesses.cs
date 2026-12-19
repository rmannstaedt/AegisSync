using System.Diagnostics;

namespace AegisSync.Infrastructure;

// The local Windows process survives a failed control request or an Orchestrator restart.
public sealed class DesktopProcesses : IDesktopProcesses
{
    public bool HasExited(ReviewDesktop desktop)
    {
        if (desktop.ProcessId <= 0 || desktop.StartedUtcTicks <= 0 || desktop.Instance == Guid.Empty)
            return false;
        Process process;
        try { process = Process.GetProcessById(desktop.ProcessId); }
        catch (ArgumentException) { return true; }
        catch (InvalidOperationException) { return false; }
        using (process)
        {
            try { return process.HasExited || process.StartTime.ToUniversalTime().Ticks != desktop.StartedUtcTicks; }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                return false;
            }
        }
    }
}
