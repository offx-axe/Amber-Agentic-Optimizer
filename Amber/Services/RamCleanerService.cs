using System.Diagnostics;
using System.Runtime.InteropServices;
using Aether.Models;

namespace Aether.Services;

public sealed record RamSnapshot(
    double TotalPhysicalMb,
    double AvailablePhysicalMb,
    double UsedPhysicalMb,
    double UsedPercent,
    double SystemCacheMb,
    double CommitTotalMb,
    double CommitLimitMb,
    double KernelPagedMb,
    double KernelNonPagedMb,
    uint ProcessCount,
    uint ThreadCount,
    uint HandleCount);

public sealed record RamCleanResult(
    bool Ok,
    double BeforeAvailableMb,
    double AfterAvailableMb,
    double FreedMb,
    int TrimmedProcesses,
    bool StandbyPurged,
    bool ModifiedFlushed,
    bool FileCacheTrimmed,
    string Summary);

/// <summary>
/// Real Win32 physical memory analyzer and cleaner supporting per-process working set trimming,
/// System File Cache trimming, and NT Standby/Modified page list purging.
/// </summary>
public sealed class RamCleanerService
{
    public static RamCleanerService Instance { get; } = new();

    private const int SystemMemoryListInformation = 80;
    private const int MemoryEmptyWorkingSets = 2;
    private const int MemoryFlushModifiedList = 3;
    private const int MemoryPurgeStandbyList = 4;
    private const int MemoryPurgeLowPriorityStandbyList = 5;

    private const uint ProcessSetQuota = 0x0100;
    private const uint ProcessQueryLimitedInfo = 0x1000;
    private const uint TokenAdjustPrivileges = 0x0020;
    private const uint TokenQuery = 0x0008;
    private const uint SePrivilegeEnabled = 0x00000002;

    private static readonly HashSet<string> CriticalSystemProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Idle", "System", "Registry", "Memory Compression", "csrss", "smss", "wininit", "services", "lsass"
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct PerformanceInformation
    {
        public uint Size;
        public UIntPtr CommitTotal;
        public UIntPtr CommitLimit;
        public UIntPtr CommitPeak;
        public UIntPtr PhysicalTotal;
        public UIntPtr PhysicalAvailable;
        public UIntPtr SystemCache;
        public UIntPtr KernelTotal;
        public UIntPtr KernelPaged;
        public UIntPtr KernelNonpaged;
        public UIntPtr PageSize;
        public uint HandleCount;
        public uint ProcessCount;
        public uint ThreadCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid { public uint LowPart; public int HighPart; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenPrivileges
    {
        public uint PrivilegeCount;
        public Luid Luid;
        public uint Attributes;
    }

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool GetPerformanceInfo(out PerformanceInformation pPerformanceInformation, uint cb);

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetSystemFileCacheSize(IntPtr minimumFileCacheSize, IntPtr maximumFileCacheSize, uint flags);

    [DllImport("ntdll.dll")]
    private static extern int NtSetSystemInformation(int systemInformationClass, ref int systemInformation, int systemInformationLength);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool LookupPrivilegeValue(string? lpSystemName, string lpName, out Luid lpLuid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(
        IntPtr tokenHandle,
        bool disableAllPrivileges,
        ref TokenPrivileges newState,
        uint bufferLength,
        IntPtr previousState,
        IntPtr returnLength);

    private Timer? _autoTimer;
    private DateTime _lastAutoCleanUtc = DateTime.MinValue;
    private int _autoBusy;

    private RamCleanerService()
    {
        ReconfigureAutoCleanTimer();
    }

    public RamSnapshot GetMemoryInfo()
    {
        var pi = new PerformanceInformation { Size = (uint)Marshal.SizeOf<PerformanceInformation>() };
        if (!GetPerformanceInfo(out pi, pi.Size))
            return new RamSnapshot(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

        double pageMb = (double)pi.PageSize / (1024.0 * 1024.0);
        double total = (ulong)pi.PhysicalTotal * pageMb;
        double avail = (ulong)pi.PhysicalAvailable * pageMb;
        double used = Math.Max(0, total - avail);
        double pct = total > 0 ? Math.Round(used / total * 100.0, 1) : 0;

        return new RamSnapshot(
            Math.Round(total, 0),
            Math.Round(avail, 0),
            Math.Round(used, 0),
            pct,
            Math.Round((ulong)pi.SystemCache * pageMb, 0),
            Math.Round((ulong)pi.CommitTotal * pageMb, 0),
            Math.Round((ulong)pi.CommitLimit * pageMb, 0),
            Math.Round((ulong)pi.KernelPaged * pageMb, 0),
            Math.Round((ulong)pi.KernelNonpaged * pageMb, 0),
            pi.ProcessCount,
            pi.ThreadCount,
            pi.HandleCount);
    }

    public List<RamProcessItem> GetTopProcesses(int maxCount = 15)
    {
        var rows = new List<RamProcessItem>();
        int selfPid = Environment.ProcessId;
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.Id <= 4) continue;
                double mb = Math.Round(p.WorkingSet64 / (1024.0 * 1024.0), 1);
                bool prot = p.Id == selfPid ||
                            CriticalSystemProcesses.Contains(p.ProcessName) ||
                            SafetyPolicy.FindProtectedMention(p.ProcessName) is not null;
                rows.Add(new RamProcessItem
                {
                    Pid = p.Id,
                    Name = p.ProcessName,
                    WorkingSetMb = mb,
                    IsProtected = prot
                });
            }
            catch { }
            finally { p.Dispose(); }
        }
        return rows.OrderByDescending(r => r.WorkingSetMb).Take(maxCount).ToList();
    }

    public async Task<RamCleanResult> CleanMemoryAsync(
        bool trimWorkingSets,
        bool purgeStandbyList,
        bool flushModifiedList,
        bool trimFileCache)
    {
        var before = GetMemoryInfo();
        RamCleanResult result = new(false, before.AvailablePhysicalMb, before.AvailablePhysicalMb, 0, 0, false, false, false, "Nothing selected.");

        bool ok = await SafetyPolicy.Instance.RunAsync("RAM Cleaner purge", async () =>
        {
            result = await CleanMemoryDirectAsync(trimWorkingSets, purgeStandbyList, flushModifiedList, trimFileCache);
            return (result.Ok, result.Summary);
        });

        if (SafetyPolicy.Instance.DryRun)
        {
            var simSummary = $"[DRY RUN] Simulated RAM clean (Current available: {before.AvailablePhysicalMb:N0} MB, {before.UsedPercent:F1}% used).";
            return new RamCleanResult(true, before.AvailablePhysicalMb, before.AvailablePhysicalMb, 0, 0, false, false, false, simSummary);
        }

        return ok ? result : result with { Ok = false };
    }

    internal Task<RamCleanResult> CleanMemoryDirectAsync(
        bool trimWorkingSets,
        bool purgeStandbyList,
        bool flushModifiedList,
        bool trimFileCache)
    {
        var before = GetMemoryInfo();
        return Task.Run(() => ExecuteCleanInternal(before, trimWorkingSets, purgeStandbyList, flushModifiedList, trimFileCache));
    }

    public async Task<(bool Ok, string Message)> TrimProcessAsync(int pid, string name)
    {
        if (pid == Environment.ProcessId || CriticalSystemProcesses.Contains(name) || SafetyPolicy.FindProtectedMention(name) is not null)
            return (false, $"'{name}' is protected and skipped.");

        string msg = "";
        bool ok = await SafetyPolicy.Instance.RunAsync($"Trim RAM: {name} ({pid})", () =>
        {
            double beforeMb = 0;
            double afterMb = 0;
            try
            {
                using var p = Process.GetProcessById(pid);
                beforeMb = p.WorkingSet64 / (1024.0 * 1024.0);
            }
            catch { }

            IntPtr handle = OpenProcess(ProcessSetQuota | ProcessQueryLimitedInfo, false, pid);
            if (handle == IntPtr.Zero)
                return Task.FromResult((false, $"Access denied trimming {name} (PID {pid}). Try Run as Admin."));

            bool trimmed = false;
            try { trimmed = EmptyWorkingSet(handle); }
            finally { CloseHandle(handle); }

            if (!trimmed)
                return Task.FromResult((false, $"EmptyWorkingSet failed for {name} ({Marshal.GetLastWin32Error()})."));

            try
            {
                using var p = Process.GetProcessById(pid);
                afterMb = p.WorkingSet64 / (1024.0 * 1024.0);
            }
            catch { }

            double delta = Math.Max(0, beforeMb - afterMb);
            msg = $"Trimmed {name} (PID {pid}): freed ~{delta:F1} MB ({beforeMb:F1} -> {afterMb:F1} MB).";
            return Task.FromResult((true, msg));
        });

        return (ok, SafetyPolicy.Instance.DryRun ? $"[DRY RUN] Would trim working set of {name} ({pid})." : msg);
    }

    public void ReconfigureAutoCleanTimer()
    {
        var cfg = SettingsService.Instance.Data;
        _autoTimer?.Dispose();
        _autoTimer = null;

        if (!cfg.AutoRamCleanEnabled) return;
        _autoTimer = new Timer(_ => _ = AutoCleanTickAsync(), null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30));
    }

    private async Task AutoCleanTickAsync()
    {
        var cfg = SettingsService.Instance.Data;
        if (!cfg.AutoRamCleanEnabled || SafetyPolicy.Instance.DryRun) return;
        if ((DateTime.UtcNow - _lastAutoCleanUtc).TotalSeconds < 60) return;
        if (Interlocked.Exchange(ref _autoBusy, 1) == 1) return;

        try
        {
            var snap = GetMemoryInfo();
            if (snap.UsedPercent >= cfg.AutoRamCleanThresholdPct)
            {
                _lastAutoCleanUtc = DateTime.UtcNow;
                await CleanMemoryAsync(trimWorkingSets: true, purgeStandbyList: true, flushModifiedList: false, trimFileCache: true);
            }
        }
        catch { }
        finally { Interlocked.Exchange(ref _autoBusy, 0); }
    }

    private RamCleanResult ExecuteCleanInternal(
        RamSnapshot before,
        bool trimWorkingSets,
        bool purgeStandbyList,
        bool flushModifiedList,
        bool trimFileCache)
    {
        int trimmed = 0;
        bool standbyDone = false;
        bool modifiedDone = false;
        bool cacheDone = false;
        bool needAdminWarning = false;

        if (trimWorkingSets)
        {
            int selfPid = Environment.ProcessId;
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (p.Id <= 4 || p.Id == selfPid) continue;
                    if (CriticalSystemProcesses.Contains(p.ProcessName)) continue;
                    if (SafetyPolicy.FindProtectedMention(p.ProcessName) is not null) continue;

                    IntPtr h = OpenProcess(ProcessSetQuota | ProcessQueryLimitedInfo, false, p.Id);
                    if (h == IntPtr.Zero) continue;
                    try
                    {
                        if (EmptyWorkingSet(h)) trimmed++;
                    }
                    finally { CloseHandle(h); }
                }
                catch { }
                finally { p.Dispose(); }
            }

            if (TryEnablePrivilege("SeProfileSingleProcessPrivilege"))
            {
                int cmd = MemoryEmptyWorkingSets;
                _ = NtSetSystemInformation(SystemMemoryListInformation, ref cmd, sizeof(int));
            }
        }

        if (flushModifiedList || purgeStandbyList)
        {
            if (TryEnablePrivilege("SeProfileSingleProcessPrivilege"))
            {
                if (flushModifiedList)
                {
                    int cmd = MemoryFlushModifiedList;
                    modifiedDone = NtSetSystemInformation(SystemMemoryListInformation, ref cmd, sizeof(int)) == 0;
                }
                if (purgeStandbyList)
                {
                    int low = MemoryPurgeLowPriorityStandbyList;
                    bool sLow = NtSetSystemInformation(SystemMemoryListInformation, ref low, sizeof(int)) == 0;
                    int main = MemoryPurgeStandbyList;
                    bool sMain = NtSetSystemInformation(SystemMemoryListInformation, ref main, sizeof(int)) == 0;
                    standbyDone = sLow || sMain;
                }
            }
            if ((flushModifiedList && !modifiedDone) || (purgeStandbyList && !standbyDone))
                needAdminWarning = true;
        }

        if (trimFileCache)
        {
            if (TryEnablePrivilege("SeIncreaseQuotaPrivilege"))
                cacheDone = SetSystemFileCacheSize(new IntPtr(-1), new IntPtr(-1), 0);
            if (!cacheDone) needAdminWarning = true;
        }

        var after = GetMemoryInfo();
        double delta = after.AvailablePhysicalMb - before.AvailablePhysicalMb;
        var notes = new List<string>();
        if (trimWorkingSets) notes.Add($"{trimmed} processes trimmed");
        if (standbyDone) notes.Add("standby list purged");
        if (modifiedDone) notes.Add("modified list flushed");
        if (cacheDone) notes.Add("file cache trimmed");
        if (needAdminWarning && !SafetyPolicy.Instance.IsElevated)
            notes.Add("run as Admin for Standby List & File Cache purge");

        string freedText = delta >= 0 ? $"Freed {delta:N0} MB" : $"Net {delta:N0} MB";
        string summary = $"{freedText} ({before.AvailablePhysicalMb:N0} -> {after.AvailablePhysicalMb:N0} MB free) - {string.Join(", ", notes)}.";
        bool anyDone = trimmed > 0 || standbyDone || modifiedDone || cacheDone;
        return new RamCleanResult(anyDone, before.AvailablePhysicalMb, after.AvailablePhysicalMb, delta, trimmed, standbyDone, modifiedDone, cacheDone, summary);
    }

    private static bool TryEnablePrivilege(string privilegeName)
    {
        if (!OpenProcessToken(Process.GetCurrentProcess().Handle, TokenAdjustPrivileges | TokenQuery, out IntPtr token))
            return false;

        try
        {
            if (!LookupPrivilegeValue(null, privilegeName, out Luid luid))
                return false;

            var tp = new TokenPrivileges
            {
                PrivilegeCount = 1,
                Luid = luid,
                Attributes = SePrivilegeEnabled
            };
            return AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero) &&
                   Marshal.GetLastWin32Error() == 0;
        }
        finally { CloseHandle(token); }
    }
}
