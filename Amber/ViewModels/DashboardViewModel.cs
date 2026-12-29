using System.Collections.ObjectModel;
using System.ComponentModel;
using System.ServiceProcess;
using Aether.Models;
using Aether.Services;
using Microsoft.UI.Xaml;
using Microsoft.Win32;

namespace Aether.ViewModels;

public sealed class DashboardViewModel : ObservableBase
{
    private const string SerializeRegPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Serialize";
    private static readonly string[] BaselineServices = { "DiagTrack", "Fax", "MapsBroker", "RetailDemo" };

    private readonly TelemetryService _telemetry = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private bool _syncing;

    public TelemetryCard Cpu { get; } = new() { Label = "CPU" };
    public TelemetryCard Gpu { get; } = new() { Label = "GPU" };
    public TelemetryCard Ram { get; } = new() { Label = "RAM" };
    public TelemetryCard Disk { get; } = new() { Label = "Disk C:" };

    public ObservableCollection<OptimizationItem> Optimizations { get; } = new()
    {
        new() { Title = "Power Profile", Description = "High/Ultimate power scheme, 100% active cores, and PCIe ASPM off.", Status = OptStatus.Review, NavKey = "performance", IsEnabled = false },
        new() { Title = "Background Services", Description = "Telemetry, Fax, Maps, and RetailDemo set to manual start.", Status = OptStatus.Review, NavKey = "services", IsEnabled = false },
        new() { Title = "Startup Applications", Description = "Remove Explorer's 10-second boot startup app delay.", Status = OptStatus.Review, NavKey = "startup", IsEnabled = false },
        new() { Title = "Network Tweaks", Description = "DNS cache tuning, QoS gaming priority, and Nagle disable.", Status = OptStatus.Idle, NavKey = "network", IsEnabled = false },
    };

    public ObservableCollection<LogEntry> Logs => ActivityLog.Instance.Recent;
    public bool HasLogs => Logs.Count > 0;
    public bool HasNoLogs => Logs.Count == 0;
    public string ActivitySummaryText => Logs.Count == 0 ? "" : $"Latest {Logs.Count}";
    public bool HasUnreadAlerts => ActivityLog.Instance.HasUnreadAlerts;
    public bool IsHealthy => !HasUnreadAlerts;
    public string HealthText => HasUnreadAlerts ? "Alert Active" : "System Healthy";
    public bool IsSyncing => _syncing;
    private bool _isBusy;
    public bool IsBusy { get => _isBusy; set => Set(ref _isBusy, value); }

    public DashboardViewModel()
    {
        _timer.Tick += (_, _) => Poll();
    }

    private void OnLogsChanged(object? s, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    { Raise(nameof(HasLogs)); Raise(nameof(HasNoLogs)); Raise(nameof(ActivitySummaryText)); }

    private void OnAlertPropChanged(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ActivityLog.HasUnreadAlerts))
        {
            Raise(nameof(HasUnreadAlerts));
            Raise(nameof(IsHealthy));
            Raise(nameof(HealthText));
        }
    }

    public void Start()
    {
        Logs.CollectionChanged += OnLogsChanged;
        ActivityLog.Instance.PropertyChanged += OnAlertPropChanged;
        Raise(nameof(HasLogs)); Raise(nameof(HasNoLogs)); Raise(nameof(ActivitySummaryText));
        Raise(nameof(HasUnreadAlerts)); Raise(nameof(IsHealthy)); Raise(nameof(HealthText));
        Poll();
        _timer.Start();
        _ = LoadStatesWithBusyAsync();
    }

    private async Task LoadStatesWithBusyAsync()
    {
        IsBusy = true;
        try { await RefreshOptimizationStatesAsync(); }
        finally { IsBusy = false; }
    }

    public void Stop()
    {
        _timer.Stop();
        Logs.CollectionChanged -= OnLogsChanged;
        ActivityLog.Instance.PropertyChanged -= OnAlertPropChanged;
    }

    private void Poll()
    {
        var hw = _telemetry.SampleHardware();
        TelemetryService.CheckThermalAlerts(hw);

        if (_telemetry.SampleCpuPercent() is double cpu)
        {
            Cpu.Percent = cpu;
            Cpu.PercentText = $"{cpu:0}%";
        }

        var cpuParts = new List<string>();
        if (hw.CpuClockMhz is double clk) cpuParts.Add($"{clk:0} MHz");
        if (hw.CpuTempC is double ct) cpuParts.Add($"{ct:0}°C");
        if (cpuParts.Count == 0) cpuParts.Add($"{Environment.ProcessorCount} threads");
        Cpu.Detail = string.Join(" · ", cpuParts);

        if (hw.GpuLoadPercent is double gl)
        {
            Gpu.Percent = gl;
            Gpu.PercentText = $"{gl:0}%";
        }
        var gpuParts = new List<string>();
        if (hw.GpuTempC is double gt) gpuParts.Add($"{gt:0}°C");
        if (hw.GpuCoreClockMhz is double gclk) gpuParts.Add($"{gclk:0} MHz");
        if (gpuParts.Count == 0 && !string.IsNullOrWhiteSpace(hw.GpuName) && hw.GpuName != "GPU")
            gpuParts.Add(ShortGpuName(hw.GpuName));
        if (gpuParts.Count > 0) Gpu.Detail = string.Join(" · ", gpuParts);

        if (_telemetry.SampleRam() is RamSample r)
        {
            Ram.Percent = r.Percent;
            Ram.PercentText = $"{r.Percent:0}%";
            Ram.Detail = $"{r.UsedGb:0.0} / {r.TotalGb:0.0} GB";
        }

        if (_telemetry.SampleSystemDisk() is DiskSample d)
        {
            Disk.Percent = d.Percent;
            Disk.PercentText = $"{d.Percent:0}%";
            Disk.Detail = hw.DriveTempC is double dt
                ? $"{d.UsedGb:0} / {d.TotalGb:0} GB · {dt:0}°C"
                : $"{d.UsedGb:0} / {d.TotalGb:0} GB";
        }
    }

    private static string ShortGpuName(string name)
        => name.Replace("NVIDIA GeForce ", "").Replace("AMD Radeon(TM) ", "Radeon ").Trim();

    public async Task RefreshOptimizationStatesAsync()
    {
        var pwrTask = PowerControlService.ReadSnapshotAsync();
        var netTask = NetworkControlService.ReadStateAsync();
        var svcTask = Task.Run(CheckServicesOptimized);
        var startupDelay = CheckStartupDelayRemoved();
        await Task.WhenAll(pwrTask, netTask, svcTask);

        var pwr = pwrTask.Result;
        bool pwrOn = pwr.ActiveSchemeName.Contains("Ultimate", StringComparison.OrdinalIgnoreCase)
                     || pwr.ActiveSchemeName.Contains("High", StringComparison.OrdinalIgnoreCase)
                     || (pwr.MinCoresPercent == 100 && pwr.PcieAspm == 0);
        bool svcOn = svcTask.Result;
        var net = netTask.Result;
        bool netOn = net.NagleDisabled || net.DnsCacheTuned || net.QosGamingEnabled;

        _syncing = true;
        try
        {
            SetOptState(Optimizations[0], pwrOn, pwrOn ? OptStatus.Active : OptStatus.Review,
                $"Active scheme: {pwr.ActiveSchemeName}. Core parking: {(pwr.MinCoresPercent?.ToString() ?? "--")}%.");
            SetOptState(Optimizations[1], svcOn, svcOn ? OptStatus.Active : OptStatus.Review,
                svcOn ? "Non-essential telemetry/demo services are set to Manual." : "Telemetry or unused background services are set to Automatic.");
            SetOptState(Optimizations[2], startupDelay, startupDelay ? OptStatus.Active : OptStatus.Review,
                startupDelay ? "Explorer 10-second startup app delay is removed." : "Windows applies default startup launch delay after login.");
            SetOptState(Optimizations[3], netOn, netOn ? OptStatus.Active : OptStatus.Idle,
                netOn ? "Low-latency TCP/DNS/QoS network tweaks active." : "Using stock Windows TCP/IP, DNS cache, and QoS defaults.");
        }
        finally { _syncing = false; }
    }

    private static void SetOptState(OptimizationItem item, bool enabled, OptStatus status, string desc)
    {
        item.IsEnabled = enabled;
        item.Status = status;
        item.Description = desc;
    }

    private static bool CheckServicesOptimized()
    {
        try
        {
            int checkedCount = 0, manualOrDisabled = 0;
            foreach (var name in BaselineServices)
            {
                try
                {
                    using var sc = new ServiceController(name);
                    checkedCount++;
                    if (sc.StartType is ServiceStartMode.Manual or ServiceStartMode.Disabled)
                        manualOrDisabled++;
                }
                catch { }
            }
            return checkedCount > 0 && manualOrDisabled == checkedCount;
        }
        catch { return false; }
    }

    private static bool CheckStartupDelayRemoved()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(SerializeRegPath);
            return k?.GetValue("StartupDelayInMSec") is int v && v == 0;
        }
        catch { return false; }
    }

    public async Task<bool> ToggleOptimizationAsync(OptimizationItem item, bool enable)
    {
        bool ok = item.NavKey switch
        {
            "performance" => await SafetyPolicy.Instance.RunAsync(
                enable ? "Apply low-latency Power Profile" : "Restore Balanced Power Profile",
                async () =>
                {
                    var res = enable
                        ? await PowerControlService.ActivatePlanAsync(PowerControlService.UltimateGuid, "Ultimate Performance")
                        : await PowerControlService.ActivatePlanAsync(PowerControlService.BalancedGuid, "Balanced");
                    if (!res.Ok) return res;
                    await PowerControlService.SetCoreParkingMinCoresAsync(enable ? 100 : 50);
                    await PowerControlService.SetPcieAspmAsync(enable ? 0 : 1);
                    return res;
                }),
            "services" => await SafetyPolicy.Instance.RunAsync(
                enable ? "Set baseline non-essential services to Manual" : "Restore baseline services",
                () => ApplyBaselineServicesAsync(enable)),
            "startup" => await SafetyPolicy.Instance.RunAsync(
                enable ? "Remove Explorer startup delay" : "Restore default Explorer startup delay",
                () => SetStartupDelayAsync(enable)),
            "network" => await SafetyPolicy.Instance.RunAsync(
                enable ? "Apply network latency tweaks" : "Restore default network settings",
                async () =>
                {
                    var r1 = await NetworkControlService.SetDnsCacheTuningAsync(enable);
                    var r2 = await NetworkControlService.SetQosGamingPriorityAsync(enable);
                    var r3 = await NetworkControlService.SetNagleDisabledAsync(enable);
                    bool anyOk = r1.Ok || r2.Ok || r3.Ok;
                    string msg = string.Join(" ", new[] { r1.Message, r2.Message, r3.Message }.Where(m => !string.IsNullOrWhiteSpace(m)));
                    return (anyOk, msg);
                }),
            _ => false,
        };

        if (!SafetyPolicy.Instance.DryRun)
            await RefreshOptimizationStatesAsync();
        else if (ok)
        {
            _syncing = true;
            item.IsEnabled = enable;
            item.Status = enable ? OptStatus.Active : OptStatus.Idle;
            _syncing = false;
        }
        return ok;
    }

    private static async Task<(bool Ok, string Message)> ApplyBaselineServicesAsync(bool optimize)
    {
        int changed = 0;
        string lastErr = "";
        foreach (var name in BaselineServices)
        {
            if (SafetyPolicy.IsProtectedService(name)) continue;
            try
            {
                using var sc = new ServiceController(name);
                string curStart = sc.StartType.ToString();
                SettingsService.Instance.RecordOriginalServiceStartTypeIfMissing(name, curStart);
                string targetArg = optimize
                    ? "demand"
                    : (SettingsService.Instance.GetOriginalServiceStartType(name) switch
                    {
                        "Automatic" => "auto",
                        "Disabled" => "disabled",
                        _ => "demand",
                    });

                var (code, o, err) = await ProcessRunner.RunAsync("sc.exe", $"config {name} start= {targetArg}");
                if (code == 0)
                {
                    if (optimize && sc.Status == ServiceControllerStatus.Running && sc.CanStop)
                        await ProcessRunner.RunAsync("sc.exe", $"stop {name}");
                    changed++;
                }
                else lastErr = (err + o).Trim().Split('\n')[0];
            }
            catch { }
        }
        return changed > 0
            ? (true, $"Updated {changed} background service(s).")
            : (false, string.IsNullOrWhiteSpace(lastErr) ? "Needs Administrator rights to modify services." : lastErr);
    }

    private static Task<(bool Ok, string Message)> SetStartupDelayAsync(bool removeDelay)
    {
        try
        {
            using var existing = Registry.CurrentUser.OpenSubKey(SerializeRegPath, false);
            var prevDelay = existing?.GetValue("StartupDelayInMSec");
            var prevWait = existing?.GetValue("WaitForIdleState");

            using var k = Registry.CurrentUser.CreateSubKey(SerializeRegPath, true);
            if (removeDelay)
            {
                k.SetValue("StartupDelayInMSec", 0, RegistryValueKind.DWord);
                k.SetValue("WaitForIdleState", 0, RegistryValueKind.DWord);
            }
            else
            {
                k.DeleteValue("StartupDelayInMSec", false);
                k.DeleteValue("WaitForIdleState", false);
            }

            RollbackService.Instance.Push("Startup Launch Delay", () =>
            {
                try
                {
                    using var rk = Registry.CurrentUser.CreateSubKey(SerializeRegPath, true);
                    if (prevDelay is null) rk.DeleteValue("StartupDelayInMSec", false); else rk.SetValue("StartupDelayInMSec", prevDelay, RegistryValueKind.DWord);
                    if (prevWait is null) rk.DeleteValue("WaitForIdleState", false); else rk.SetValue("WaitForIdleState", prevWait, RegistryValueKind.DWord);
                    return Task.FromResult((true, ""));
                }
                catch (Exception ex) { return Task.FromResult((false, ex.Message)); }
            });
            return Task.FromResult((true, removeDelay ? "Explorer startup delay set to 0 ms." : "Explorer startup delay restored to Windows default."));
        }
        catch (Exception ex) { return Task.FromResult((false, ex.Message)); }
    }
}
