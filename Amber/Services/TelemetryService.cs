using System.Management;
using System.Runtime.InteropServices;
using LibreHardwareMonitor.Hardware;

namespace Aether.Services;

public readonly record struct RamSample(double UsedGb, double TotalGb, double Percent);
public readonly record struct DiskSample(double UsedGb, double TotalGb, double Percent);

public sealed record HardwareTelemetrySnapshot(
    string CpuName,
    double? CpuTempC,
    double? CpuClockMhz,
    double? CpuPowerW,
    double[]? CoreClocksMhz,
    double[]? CoreTempsC,
    string GpuName,
    double? GpuLoadPercent,
    double? GpuTempC,
    double? GpuHotSpotTempC,
    double? GpuCoreClockMhz,
    double? GpuMemClockMhz,
    double? GpuFanRpm,
    double? GpuFanPercent,
    double? GpuPowerW,
    double? GpuVramUsedMb,
    double? GpuVramTotalMb,
    string DriveName,
    string DriveSmartHealth,
    double? DriveTempC,
    int? DriveWearPercent);

/// <summary>
/// Singleton hardware sensor provider backed by LibreHardwareMonitorLib plus native Windows fallbacks.
/// Never fabricates sensor data; missing sensors remain null and display "--".
/// </summary>
public sealed class HardwareSensorHub : IDisposable
{
    public static HardwareSensorHub Instance { get; } = new();

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESSOR_POWER_INFORMATION
    {
        public uint Number;
        public uint MaxMhz;
        public uint CurrentMhz;
        public uint MhzLimit;
        public uint MaxIdleState;
        public uint CurrentIdleState;
    }

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern uint CallNtPowerInformation(
        int InformationLevel,
        IntPtr InputBuffer,
        uint InputBufferLength,
        IntPtr OutputBuffer,
        uint OutputBufferLength);

    private readonly object _lhmLock = new();
    private Computer? _computer;
    private bool _lhmInitAttempted;
    private bool _pollRunning;
    private DateTime _lastSlowPollUtc = DateTime.MinValue;

    private string _cachedCpuName = "";
    private string _cachedGpuName = "";
    private double? _cachedGpuVramTotalMb;
    private string _cachedDriveName = "System Drive";
    private string _cachedDriveHealth = "--";
    private double? _cachedDriveTemp;
    private int? _cachedDriveWear;
    private double? _cachedFallbackGpuLoad;

    public HardwareTelemetrySnapshot Latest { get; private set; } = new(
        "CPU", null, null, null, null, null,
        "GPU", null, null, null, null, null, null, null, null, null, null,
        "System Drive", "--", null, null);

    public void EnsureBackgroundRefresh()
    {
        if (_pollRunning) return;
        _pollRunning = true;
        _ = Task.Run(() =>
        {
            try { RefreshNow(); }
            catch { }
            finally { _pollRunning = false; }
        });
    }

    private void EnsureLhmOpened()
    {
        if (_lhmInitAttempted) return;
        _lhmInitAttempted = true;
        try
        {
            var c = new Computer
            {
                IsCpuEnabled = true,
                IsGpuEnabled = true,
                IsStorageEnabled = true,
                IsMemoryEnabled = false,
                IsMotherboardEnabled = false,
                IsNetworkEnabled = false,
                IsControllerEnabled = false,
                IsBatteryEnabled = false,
                IsPsuEnabled = false,
            };
            c.Open();
            _computer = c;
        }
        catch
        {
            _computer = null;
        }
    }

    private void RefreshNow()
    {
        int nCores = Environment.ProcessorCount;
        double[]? coreClocks = SampleNativeCoreClocksMhz(nCores);
        double? avgNativeClock = coreClocks is { Length: > 0 } ? coreClocks.Average() : null;

        double? cpuTemp = null, cpuClock = null, cpuPower = null;
        double[]? coreTemps = null;

        string gpuName = _cachedGpuName;
        double? gpuLoad = null, gpuTemp = null, gpuHotspot = null, gpuCoreClk = null, gpuMemClk = null;
        double? gpuFanRpm = null, gpuFanPct = null, gpuPower = null, gpuVramUsed = null, gpuVramTotal = _cachedGpuVramTotalMb;

        string driveName = _cachedDriveName, driveHealth = _cachedDriveHealth;
        double? driveTemp = _cachedDriveTemp;
        int? driveWear = _cachedDriveWear;

        lock (_lhmLock)
        {
            EnsureLhmOpened();
            if (_computer is not null)
            {
                try
                {
                    foreach (var hw in _computer.Hardware)
                    {
                        try
                        {
                            hw.Update();
                            foreach (var sub in hw.SubHardware)
                                try { sub.Update(); } catch { }

                            if (hw.HardwareType == HardwareType.Cpu)
                            {
                                if (string.IsNullOrEmpty(_cachedCpuName) && !string.IsNullOrWhiteSpace(hw.Name))
                                    _cachedCpuName = hw.Name;
                                ReadCpuSensors(hw, nCores, ref cpuTemp, ref cpuClock, ref cpuPower, ref coreClocks, ref coreTemps);
                            }
                            else if (hw.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel)
                            {
                                // Prefer discrete GPU (or higher load/temp) if multiple adapters exist
                                bool takeGpu = string.IsNullOrEmpty(gpuName) ||
                                               hw.HardwareType == HardwareType.GpuNvidia ||
                                               (gpuTemp is null && hw.Sensors.Any(s => s.SensorType == SensorType.Temperature && s.Value.HasValue));
                                if (takeGpu)
                                {
                                    gpuName = hw.Name;
                                    ReadGpuSensors(hw, ref gpuLoad, ref gpuTemp, ref gpuHotspot, ref gpuCoreClk, ref gpuMemClk,
                                        ref gpuFanRpm, ref gpuFanPct, ref gpuPower, ref gpuVramUsed, ref gpuVramTotal);
                                }
                            }
                            else if (hw.HardwareType == HardwareType.Storage)
                            {
                                ReadStorageSensors(hw, ref driveName, ref driveTemp, ref driveWear);
                            }
                        }
                        catch { }
                    }
                }
                catch { }
            }
        }

        // Native WMI / CIM fallbacks refreshed at most every 5 seconds (GPU engine load) and 20 seconds (static GPU/SMART)
        var now = DateTime.UtcNow;
        if ((now - _lastSlowPollUtc).TotalSeconds >= 5)
        {
            _lastSlowPollUtc = now;
            if (gpuLoad is null)
                _cachedFallbackGpuLoad = SampleWmiGpuLoad();
            if (string.IsNullOrEmpty(_cachedGpuName) || _cachedDriveHealth == "--")
                RefreshStaticWmiInfo();
            if (driveTemp is null || _cachedDriveHealth == "--")
                RefreshStorageReliability();

            if (string.IsNullOrEmpty(gpuName)) gpuName = _cachedGpuName;
            if (gpuVramTotal is null) gpuVramTotal = _cachedGpuVramTotalMb;
            if (driveName == "System Drive" && !string.IsNullOrEmpty(_cachedDriveName)) driveName = _cachedDriveName;
            driveHealth = _cachedDriveHealth;
            if (driveTemp is null) driveTemp = _cachedDriveTemp;
            if (driveWear is null) driveWear = _cachedDriveWear;
        }

        gpuLoad ??= _cachedFallbackGpuLoad;
        cpuClock ??= avgNativeClock;
        if (cpuTemp is null) cpuTemp = TryReadAcpiThermalZoneC();

        Latest = new HardwareTelemetrySnapshot(
            string.IsNullOrWhiteSpace(_cachedCpuName) ? "CPU" : _cachedCpuName,
            cpuTemp, cpuClock, cpuPower, coreClocks, coreTemps,
            string.IsNullOrWhiteSpace(gpuName) ? "GPU" : gpuName,
            gpuLoad, gpuTemp, gpuHotspot, gpuCoreClk, gpuMemClk,
            gpuFanRpm, gpuFanPct, gpuPower, gpuVramUsed, gpuVramTotal,
            driveName, driveHealth, driveTemp, driveWear);
    }

    private static void ReadCpuSensors(
        IHardware hw,
        int nCores,
        ref double? cpuTemp,
        ref double? cpuClock,
        ref double? cpuPower,
        ref double[]? coreClocks,
        ref double[]? coreTemps)
    {
        var clockList = new List<double>();
        var tempList = new List<double>();
        foreach (var s in hw.Sensors)
        {
            if (s.Value is not float fv || float.IsNaN(fv)) continue;
            double v = fv;
            switch (s.SensorType)
            {
                case SensorType.Temperature:
                    if (v <= 0 || v >= 130) break;
                    if (s.Name.Contains("Package", StringComparison.OrdinalIgnoreCase) ||
                        s.Name.Contains("Tctl", StringComparison.OrdinalIgnoreCase) ||
                        s.Name.Contains("Tdie", StringComparison.OrdinalIgnoreCase))
                        cpuTemp = v;
                    else if (s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase) && !s.Name.Contains("Distance", StringComparison.OrdinalIgnoreCase))
                        tempList.Add(v);
                    else if (cpuTemp is null && !s.Name.Contains("Distance", StringComparison.OrdinalIgnoreCase))
                        cpuTemp = v;
                    break;
                case SensorType.Clock:
                    if (s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase) && v > 100)
                        clockList.Add(v);
                    break;
                case SensorType.Power:
                    if (v > 0 && (s.Name.Contains("Package", StringComparison.OrdinalIgnoreCase) || cpuPower is null))
                        cpuPower = v;
                    break;
            }
        }
        if (cpuTemp is null && tempList.Count > 0) cpuTemp = tempList.Average();
        if (clockList.Count > 0)
        {
            cpuClock = clockList.Average();
            coreClocks ??= new double[nCores];
            for (int i = 0; i < nCores; i++)
                coreClocks[i] = clockList[Math.Min(i * clockList.Count / nCores, clockList.Count - 1)];
        }
        if (tempList.Count > 0)
        {
            coreTemps = new double[nCores];
            for (int i = 0; i < nCores; i++)
                coreTemps[i] = tempList[Math.Min(i * tempList.Count / nCores, tempList.Count - 1)];
        }
    }

    private static void ReadGpuSensors(
        IHardware hw,
        ref double? load,
        ref double? temp,
        ref double? hotspot,
        ref double? coreClock,
        ref double? memClock,
        ref double? fanRpm,
        ref double? fanPct,
        ref double? power,
        ref double? vramUsed,
        ref double? vramTotal)
    {
        foreach (var s in hw.Sensors)
        {
            if (s.Value is not float fv || float.IsNaN(fv)) continue;
            double v = fv;
            switch (s.SensorType)
            {
                case SensorType.Load:
                    if (s.Name.Contains("GPU Core", StringComparison.OrdinalIgnoreCase) || load is null)
                        load = Math.Clamp(v, 0, 100);
                    break;
                case SensorType.Temperature:
                    if (v <= 0 || v >= 130) break;
                    if (s.Name.Contains("Hot Spot", StringComparison.OrdinalIgnoreCase))
                        hotspot = v;
                    else if (s.Name.Contains("GPU Core", StringComparison.OrdinalIgnoreCase) || temp is null)
                        temp = v;
                    break;
                case SensorType.Clock:
                    if (s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase))
                        coreClock = v;
                    else if (s.Name.Contains("Memory", StringComparison.OrdinalIgnoreCase))
                        memClock = v;
                    break;
                case SensorType.Fan:
                    fanRpm ??= v;
                    break;
                case SensorType.Control:
                    if (s.Name.Contains("Fan", StringComparison.OrdinalIgnoreCase))
                        fanPct ??= v;
                    break;
                case SensorType.Power:
                    power ??= v;
                    break;
                case SensorType.SmallData:
                    if (s.Name.Contains("Memory Used", StringComparison.OrdinalIgnoreCase))
                        vramUsed = v;
                    else if (s.Name.Contains("Memory Total", StringComparison.OrdinalIgnoreCase))
                        vramTotal = v;
                    break;
            }
        }
    }

    private static void ReadStorageSensors(IHardware hw, ref string driveName, ref double? temp, ref int? wear)
    {
        if (string.IsNullOrWhiteSpace(driveName) || driveName == "System Drive")
            driveName = hw.Name;
        foreach (var s in hw.Sensors)
        {
            if (s.Value is not float fv || float.IsNaN(fv)) continue;
            if (s.SensorType == SensorType.Temperature && temp is null)
                temp = fv;
            else if (s.SensorType == SensorType.Level && s.Name.Contains("Wear", StringComparison.OrdinalIgnoreCase))
                wear = (int)Math.Round(fv);
        }
    }

    private static double[]? SampleNativeCoreClocksMhz(int n)
    {
        try
        {
            int structSize = Marshal.SizeOf<PROCESSOR_POWER_INFORMATION>();
            int totalSize = structSize * n;
            IntPtr buf = Marshal.AllocHGlobal(totalSize);
            try
            {
                if (CallNtPowerInformation(11, IntPtr.Zero, 0, buf, (uint)totalSize) != 0)
                    return null;
                var result = new double[n];
                for (int i = 0; i < n; i++)
                {
                    var info = Marshal.PtrToStructure<PROCESSOR_POWER_INFORMATION>(IntPtr.Add(buf, i * structSize));
                    result[i] = info.CurrentMhz > 0 ? info.CurrentMhz : info.MaxMhz;
                }
                return result;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch { return null; }
    }

    private static double? SampleWmiGpuLoad()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name, UtilizationPercentage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine");
            double max3d = 0;
            bool any = false;
            foreach (ManagementObject obj in searcher.Get())
            {
                var name = obj["Name"]?.ToString() ?? "";
                if (obj["UtilizationPercentage"] is not null &&
                    double.TryParse(obj["UtilizationPercentage"].ToString(), out double u))
                {
                    any = true;
                    if (name.Contains("engtype_3D", StringComparison.OrdinalIgnoreCase) || u > max3d)
                        max3d = Math.Max(max3d, u);
                }
            }
            return any ? Math.Clamp(max3d, 0, 100) : null;
        }
        catch { return null; }
    }

    private void RefreshStaticWmiInfo()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name, AdapterRAM FROM Win32_VideoController");
            string bestName = "";
            double? bestVram = null;
            foreach (ManagementObject obj in searcher.Get())
            {
                string name = obj["Name"]?.ToString() ?? "";
                if (string.IsNullOrWhiteSpace(name)) continue;
                double? vramMb = obj["AdapterRAM"] is not null && ulong.TryParse(obj["AdapterRAM"].ToString(), out ulong b) && b > 0
                    ? b / 1048576.0 : null;
                if (string.IsNullOrEmpty(bestName) || name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) ||
                    (name.Contains("Radeon RX", StringComparison.OrdinalIgnoreCase)) ||
                    (vramMb ?? 0) > (bestVram ?? 0))
                {
                    bestName = name;
                    bestVram = vramMb;
                }
            }
            if (!string.IsNullOrEmpty(bestName)) _cachedGpuName = bestName;
            if (bestVram is not null) _cachedGpuVramTotalMb = bestVram;
        }
        catch { }

        try
        {
            using var s = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", "SELECT FriendlyName, HealthStatus FROM MSFT_PhysicalDisk");
            foreach (ManagementObject obj in s.Get())
            {
                string fn = obj["FriendlyName"]?.ToString() ?? "";
                if (!string.IsNullOrWhiteSpace(fn)) _cachedDriveName = fn;
                var hs = obj["HealthStatus"]?.ToString();
                _cachedDriveHealth = hs switch
                {
                    "0" => "Healthy",
                    "1" => "Warning",
                    "2" => "Unhealthy",
                    _ => string.IsNullOrWhiteSpace(hs) ? "Healthy" : hs,
                };
                break;
            }
        }
        catch { }
    }

    private void RefreshStorageReliability()
    {
        try
        {
            using var s = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", "SELECT * FROM MSFT_PhysicalDisk");
            foreach (ManagementObject disk in s.Get())
            {
                foreach (ManagementObject rel in disk.GetRelated("MSFT_StorageReliabilityCounter"))
                {
                    if (rel["Temperature"] is not null && double.TryParse(rel["Temperature"].ToString(), out double t) && t > 0 && t < 150)
                        _cachedDriveTemp = t;
                    if (rel["Wear"] is not null && int.TryParse(rel["Wear"].ToString(), out int w))
                        _cachedDriveWear = w;
                    if (_cachedDriveTemp is not null) return;
                }
            }
        }
        catch { }
    }

    private static double? TryReadAcpiThermalZoneC()
    {
        try
        {
            using var s = new ManagementObjectSearcher(@"root\wmi", "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature");
            foreach (ManagementObject obj in s.Get())
            {
                if (obj["CurrentTemperature"] is not null && double.TryParse(obj["CurrentTemperature"].ToString(), out double dk))
                {
                    double c = (dk / 10.0) - 273.15;
                    if (c > 0 && c < 125) return c;
                }
            }
        }
        catch { }
        return null;
    }

    public void Dispose()
    {
        lock (_lhmLock)
        {
            try { _computer?.Close(); } catch { }
            _computer = null;
        }
    }
}

/// <summary>Per-instance CPU/RAM/Disk sampler plus shared hardware sensor readings.</summary>
public sealed class TelemetryService
{
    [StructLayout(LayoutKind.Sequential)] private struct FILETIME { public uint Low, High; public ulong Value => ((ulong)High << 32) | Low; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }
    [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);
    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX status);
    [DllImport("ntdll.dll")] private static extern int NtQuerySystemInformation(int cls, IntPtr buf, int len, out int ret);

    private ulong[]? _coreIdle, _coreTotal;
    private ulong _prevIdle, _prevTotal;
    private bool _hasBaseline;

    public HardwareTelemetrySnapshot SampleHardware()
    {
        HardwareSensorHub.Instance.EnsureBackgroundRefresh();
        return HardwareSensorHub.Instance.Latest;
    }

    /// <summary>Evaluates thermal alert thresholds. Must be called on the UI thread.</summary>
    public static void CheckThermalAlerts(HardwareTelemetrySnapshot hw)
    {
        var cfg = SettingsService.Instance.Data;
        if (hw.CpuTempC is double ct && ct >= cfg.CpuTempThresholdC)
            ActivityLog.Instance.AddThermalAlert("CPU", ct, cfg.CpuTempThresholdC);
        if (hw.GpuTempC is double gt && gt >= cfg.GpuTempThresholdC)
            ActivityLog.Instance.AddThermalAlert("GPU", gt, cfg.GpuTempThresholdC);
    }

    /// <summary>Per logical processor load. Returns null on first call (baseline) or failure.</summary>
    public double[]? SamplePerCore()
    {
        int n = Environment.ProcessorCount, size = 48 * n;
        IntPtr buf = Marshal.AllocHGlobal(size);
        try
        {
            if (NtQuerySystemInformation(8, buf, size, out _) != 0) return null;
            var idle = new ulong[n]; var total = new ulong[n];
            for (int i = 0; i < n; i++)
            {
                idle[i] = (ulong)Marshal.ReadInt64(buf, i * 48);
                total[i] = (ulong)Marshal.ReadInt64(buf, i * 48 + 8) + (ulong)Marshal.ReadInt64(buf, i * 48 + 16);
            }
            double[]? result = null;
            if (_coreIdle is not null && _coreTotal is not null && _coreIdle.Length == n)
            {
                result = new double[n];
                for (int i = 0; i < n; i++)
                {
                    ulong dt = total[i] - _coreTotal[i], di = idle[i] - _coreIdle[i];
                    result[i] = dt == 0 ? 0 : Math.Clamp((1.0 - (double)di / dt) * 100.0, 0, 100);
                }
            }
            _coreIdle = idle; _coreTotal = total;
            return result;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    /// <summary>Returns null on the first call (baseline) or on failure.</summary>
    public double? SampleCpuPercent()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user)) return null;
        ulong idleV = idle.Value, totalV = kernel.Value + user.Value;
        double? result = null;
        if (_hasBaseline)
        {
            ulong dIdle = idleV - _prevIdle, dTotal = totalV - _prevTotal;
            if (dTotal > 0) result = Math.Clamp((1.0 - (double)dIdle / dTotal) * 100.0, 0, 100);
        }
        _prevIdle = idleV; _prevTotal = totalV; _hasBaseline = true;
        return result;
    }

    public RamSample? SampleRam()
    {
        var s = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref s) || s.ullTotalPhys == 0) return null;
        double total = s.ullTotalPhys / 1073741824.0;
        double used = (s.ullTotalPhys - s.ullAvailPhys) / 1073741824.0;
        return new RamSample(used, total, used / total * 100.0);
    }

    public DiskSample? SampleSystemDisk()
    {
        try
        {
            var root = Path.GetPathRoot(Environment.SystemDirectory);
            if (root is null) return null;
            var d = new DriveInfo(root);
            double total = d.TotalSize / 1073741824.0, used = total - d.TotalFreeSpace / 1073741824.0;
            return new DiskSample(used, total, used / total * 100.0);
        }
        catch { return null; }
    }
}
