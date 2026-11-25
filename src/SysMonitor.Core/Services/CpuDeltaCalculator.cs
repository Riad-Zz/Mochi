namespace SysMonitor.Core.Services;

/// <summary>
/// Computes overall CPU utilization from cumulative Windows FILETIME counters.
/// Windows kernelTime includes idleTime, so active time equals (kernelDelta + userDelta) - idleDelta.
/// </summary>
public static class CpuDeltaCalculator
{
    public static double CalculatePercent(
        ulong prevIdle, ulong prevKernel, ulong prevUser,
        ulong currIdle, ulong currKernel, ulong currUser)
    {
        if (currIdle < prevIdle || currKernel < prevKernel || currUser < prevUser)
            return 0.0;

        ulong idleDelta = currIdle - prevIdle;
        ulong kernelDelta = currKernel - prevKernel;
        ulong userDelta = currUser - prevUser;

        ulong totalSystem = kernelDelta + userDelta;
        if (totalSystem == 0)
            return 0.0;

        ulong busy = totalSystem >= idleDelta ? totalSystem - idleDelta : 0;
        return Math.Clamp((double)busy / totalSystem * 100.0, 0.0, 100.0);
    }

    public static ulong CombineFileTime(uint lowDateTime, uint highDateTime)
        => ((ulong)highDateTime << 32) | lowDateTime;
}

