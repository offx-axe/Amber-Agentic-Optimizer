using System.Runtime.InteropServices;

namespace Aether.Services;

/// <summary>Controls process-requested Windows timer resolution via ntdll NtSetTimerResolution.</summary>
public sealed class TimerResolutionService
{
    public static TimerResolutionService Instance { get; } = new();

    [DllImport("ntdll.dll")]
    private static extern int NtQueryTimerResolution(out uint minimumResolution, out uint maximumResolution, out uint currentResolution);

    [DllImport("ntdll.dll")]
    private static extern int NtSetTimerResolution(uint desiredResolution, bool setResolution, out uint currentResolution);

    public bool IsActive { get; private set; }
    public uint Requested100Ns { get; private set; }

    public (bool Ok, double MinMs, double MaxMs, double CurrentMs) Query()
    {
        try
        {
            int status = NtQueryTimerResolution(out uint min, out uint max, out uint cur);
            if (status != 0) return (false, 15.625, 0.5, 15.625);
            return (true, min / 10000.0, max / 10000.0, cur / 10000.0);
        }
        catch
        {
            return (false, 15.625, 0.5, 15.625);
        }
    }

    public (bool Ok, double CurrentMs, string Message) SetMilliseconds(double ms)
    {
        try
        {
            uint desired = (uint)Math.Clamp(Math.Round(ms * 10000.0), 5000, 156250);
            if (IsActive && Requested100Ns > 0)
                NtSetTimerResolution(Requested100Ns, false, out _);

            int status = NtSetTimerResolution(desired, true, out uint cur);
            if (status != 0) return (false, Query().CurrentMs, $"NtSetTimerResolution returned 0x{status:X8}.");
            IsActive = true;
            Requested100Ns = desired;
            double curMs = cur / 10000.0;
            return (true, curMs, $"Timer resolution active at {curMs:0.##} ms.");
        }
        catch (Exception ex)
        {
            return (false, 15.625, ex.Message);
        }
    }

    public (bool Ok, double CurrentMs, string Message) Reset()
    {
        try
        {
            if (IsActive && Requested100Ns > 0)
                NtSetTimerResolution(Requested100Ns, false, out uint cur);
            IsActive = false;
            Requested100Ns = 0;
            var q = Query();
            return (true, q.CurrentMs, $"Timer resolution restored to system default ({q.CurrentMs:0.##} ms).");
        }
        catch (Exception ex)
        {
            return (false, 15.625, ex.Message);
        }
    }
}
