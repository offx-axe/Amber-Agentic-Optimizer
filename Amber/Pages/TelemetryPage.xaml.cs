using System.Collections.ObjectModel;
using System.ComponentModel;
using Aether.Models;
using Aether.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Aether.Pages;

public sealed partial class TelemetryPage : Page, INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private readonly TelemetryService _tele = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(1500) };

    private string _headerSub = "Hardware sensors and thermals";
    private string _cpuText = "--", _cpuDetail = "Temp | Clock | Power: --";
    private string _gpuText = "--", _gpuDetail = "Temp | Clock: --", _gpuName = "GPU";
    private string _diskText = "--", _diskDetail = "SMART and temperature: --";
    private string _gpuTemp = "--", _gpuClock = "--", _gpuFan = "--", _gpuPower = "--", _gpuVram = "--", _driveSmart = "--";
    private double _cpuValue, _gpuValue, _diskValue;
    private bool _showHint;
    private bool _isPaused;

    public ObservableCollection<CoreRow> Cores { get; } = new();
    public string HeaderSubtitle { get => _headerSub; set { _headerSub = value; R(nameof(HeaderSubtitle)); } }
    public bool IsPaused
    {
        get => _isPaused;
        set { _isPaused = value; R(nameof(IsPaused)); R(nameof(PauseLabel)); R(nameof(PauseGlyph)); }
    }
    public string PauseLabel => IsPaused ? "Resume" : "Pause";
    public string PauseGlyph => IsPaused ? "\uE768" : "\uE769";
    public string CpuText { get => _cpuText; set { _cpuText = value; R(nameof(CpuText)); } }
    public string CpuDetailText { get => _cpuDetail; set { _cpuDetail = value; R(nameof(CpuDetailText)); } }
    public double CpuValue { get => _cpuValue; set { _cpuValue = value; R(nameof(CpuValue)); } }

    public string GpuText { get => _gpuText; set { _gpuText = value; R(nameof(GpuText)); } }
    public string GpuDetailText { get => _gpuDetail; set { _gpuDetail = value; R(nameof(GpuDetailText)); } }
    public string GpuNameText { get => _gpuName; set { _gpuName = value; R(nameof(GpuNameText)); } }
    public double GpuValue { get => _gpuValue; set { _gpuValue = value; R(nameof(GpuValue)); } }

    public string DiskText { get => _diskText; set { _diskText = value; R(nameof(DiskText)); } }
    public string DiskDetailText { get => _diskDetail; set { _diskDetail = value; R(nameof(DiskDetailText)); } }
    public double DiskValue { get => _diskValue; set { _diskValue = value; R(nameof(DiskValue)); } }

    public string GpuTempText { get => _gpuTemp; set { _gpuTemp = value; R(nameof(GpuTempText)); } }
    public string GpuClockText { get => _gpuClock; set { _gpuClock = value; R(nameof(GpuClockText)); } }
    public string GpuFanText { get => _gpuFan; set { _gpuFan = value; R(nameof(GpuFanText)); } }
    public string GpuPowerText { get => _gpuPower; set { _gpuPower = value; R(nameof(GpuPowerText)); } }
    public string GpuVramText { get => _gpuVram; set { _gpuVram = value; R(nameof(GpuVramText)); } }
    public string DriveSmartText { get => _driveSmart; set { _driveSmart = value; R(nameof(DriveSmartText)); } }
    public bool ShowElevationHint { get => _showHint; set { _showHint = value; R(nameof(ShowElevationHint)); } }

    private void R(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));

    public TelemetryPage()
    {
        InitializeComponent();
        for (int i = 0; i < Environment.ProcessorCount; i++) Cores.Add(new CoreRow { Name = $"Core {i:00}" });
        _timer.Tick += (_, _) => Poll();
    }

    private void Page_Loaded(object sender, RoutedEventArgs e) { MotionHelper.PlayEntrance(this); Poll(); if (!IsPaused) _timer.Start(); }
    private void Page_Unloaded(object sender, RoutedEventArgs e) => _timer.Stop();

    private void Pause_Click(object sender, RoutedEventArgs e)
    {
        if (IsPaused) _timer.Stop();
        else { Poll(); _timer.Start(); }
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => Poll();

    private void Poll()
    {
        var hw = _tele.SampleHardware();
        TelemetryService.CheckThermalAlerts(hw);
        if (!string.IsNullOrWhiteSpace(hw.CpuName) && hw.CpuName != "CPU")
            HeaderSubtitle = $"{hw.CpuName} · {hw.GpuName}";

        if (_tele.SampleCpuPercent() is double c) { CpuValue = c; CpuText = $"{c:0}%"; }
        CpuDetailText = $"{FmtTemp(hw.CpuTempC)} | {FmtMhz(hw.CpuClockMhz)} | {FmtWatts(hw.CpuPowerW)}";
        ShowElevationHint = hw.CpuTempC is null && !SafetyPolicy.Instance.IsElevated;

        if (_tele.SamplePerCore() is double[] pc)
        {
            for (int i = 0; i < pc.Length && i < Cores.Count; i++)
            {
                Cores[i].Percent = pc[i];
                Cores[i].PercentText = $"{pc[i]:0}%";
            }
        }
        if (hw.CoreClocksMhz is double[] clks)
            for (int i = 0; i < clks.Length && i < Cores.Count; i++) Cores[i].ClockText = $"{clks[i]:0} MHz";
        if (hw.CoreTempsC is double[] temps)
            for (int i = 0; i < temps.Length && i < Cores.Count; i++) Cores[i].TempText = $"{temps[i]:0}°C";

        GpuNameText = hw.GpuName;
        if (hw.GpuLoadPercent is double gl) { GpuValue = gl; GpuText = $"{gl:0}%"; }
        GpuDetailText = $"{FmtTemp(hw.GpuTempC)} | {FmtMhz(hw.GpuCoreClockMhz)}";

        GpuTempText = hw.GpuHotSpotTempC is double hs
            ? $"{FmtTemp(hw.GpuTempC)} / {hs:0}°C"
            : FmtTemp(hw.GpuTempC);
        GpuClockText = $"{FmtMhz(hw.GpuCoreClockMhz)} / {FmtMhz(hw.GpuMemClockMhz)}";
        GpuFanText = hw.GpuFanRpm is double rpm
            ? (hw.GpuFanPercent is double fp ? $"{rpm:0} RPM ({fp:0}%)" : $"{rpm:0} RPM")
            : (hw.GpuFanPercent is double fp2 ? $"{fp2:0}%" : "--");
        GpuPowerText = FmtWatts(hw.GpuPowerW);
        GpuVramText = hw.GpuVramUsedMb is double vu && hw.GpuVramTotalMb is double vt
            ? $"{vu / 1024.0:0.0} / {vt / 1024.0:0.0} GB"
            : (hw.GpuVramTotalMb is double vtOnly ? $"-- / {vtOnly / 1024.0:0.0} GB" : "--");

        if (_tele.SampleSystemDisk() is DiskSample d) { DiskValue = d.Percent; DiskText = $"{d.Percent:0}%"; }
        DiskDetailText = $"{hw.DriveSmartHealth} | {FmtTemp(hw.DriveTempC)}";
        DriveSmartText = hw.DriveWearPercent is int wear
            ? $"{hw.DriveSmartHealth} · {FmtTemp(hw.DriveTempC)} · {wear}% wear"
            : $"{hw.DriveSmartHealth} · {FmtTemp(hw.DriveTempC)}";
    }

    private static string FmtTemp(double? t) => t is double v ? $"{v:0}°C" : "--";
    private static string FmtMhz(double? m) => m is double v ? $"{v:0} MHz" : "--";
    private static string FmtWatts(double? w) => w is double v ? $"{v:0.0} W" : "--";

    private void Elevate_Click(object sender, RoutedEventArgs e)
    {
        if (SafetyPolicy.Instance.TryRelaunchElevated()) MainWindow.Instance?.Close();
    }
}
