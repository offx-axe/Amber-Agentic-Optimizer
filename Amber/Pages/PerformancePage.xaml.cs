using System.Collections.ObjectModel;
using System.ComponentModel;
using Aether.Models;
using Aether.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace Aether.Pages;

public sealed partial class PerformancePage : Page, INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public SafetyPolicy Safety => SafetyPolicy.Instance;

    private static readonly (string Name, string Guid, int Parking, int BoostIdx, int AspmIdx, bool IdleOff)[] Profiles =
    {
        ("Ultimate Performance", PowerControlService.UltimateGuid, 100, 0, 0, false),
        ("Balanced", PowerControlService.BalancedGuid, 50, 1, 1, false),
        ("Power saver", PowerControlService.PowerSaverGuid, 10, 2, 2, false),
    };

    private readonly TelemetryService _tele = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private readonly DispatcherTimer _parkDebounce = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly List<Rectangle[]> _cells = new();
    private readonly List<TextBlock> _pctLabels = new();
    private readonly List<Border> _cellBorders = new();
    private readonly Queue<double> _history = new();

    private Brush? _brushOff, _brushLow, _brushMid, _brushHigh, _brushPeak;
    private int _profile = 1;
    private int _activeSystemProfile = -1;
    private bool _syncing;
    private bool _bcdForced;
    private string _bcdDetail = "Checking BCDEdit timer state...";
    private string _boostStatus = "Automatically elevates the active focused foreground app/game to AboveNormal (Process Lasso style).";
    private string _plan = "Reading active power plan...";
    private string _parking = "100%";
    private string _timerStatus = "Default";

    public ObservableCollection<PciMsiDeviceItem> MsiDevices { get; } = new();
    public bool HasNoMsiDevices => MsiDevices.Count == 0;
    public string MsiSummaryText => MsiDevices.Count == 0 ? "0 PCI" : $"{MsiDevices.Count} PCI";
    public bool BcdTimersForced { get => _bcdForced; private set { _bcdForced = value; Raise(nameof(BcdTimersForced)); } }
    public string BcdTimerText { get => _bcdDetail; private set { _bcdDetail = value; Raise(nameof(BcdTimerText)); } }
    public string BoostStatusText { get => _boostStatus; private set { _boostStatus = value; Raise(nameof(BoostStatusText)); } }
    public string PlanText { get => _plan; private set { _plan = value; Raise(nameof(PlanText)); } }
    public string ParkingText { get => _parking; private set { _parking = value; Raise(nameof(ParkingText)); } }
    public string TimerStatusText { get => _timerStatus; private set { _timerStatus = value; Raise(nameof(TimerStatusText)); } }
    public bool HasStagedPreset => _activeSystemProfile >= 0 && _profile != _activeSystemProfile;
    private void Raise(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));

    public PerformancePage()
    {
        InitializeComponent();
        BuildCoreGrid();
        ApplyProfileStyles();
        _timer.Tick += (_, _) => Poll();
        _parkDebounce.Tick += async (_, _) =>
        {
            _parkDebounce.Stop();
            if (_syncing) return;
            int val = (int)ParkingSlider.Value;
            await SafetyPolicy.Instance.RunAsync($"Set Core Parking Min Cores to {val}%",
                () => PowerControlService.SetCoreParkingMinCoresAsync(val));
        };
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        MotionHelper.PlayEntrance(this);
        ProcessBoosterService.Instance.PropertyChanged += Booster_PropertyChanged;
        Poll();
        _timer.Start();
        await RefreshFromSystemAsync();
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        ProcessBoosterService.Instance.PropertyChanged -= Booster_PropertyChanged;
        _timer.Stop();
        _parkDebounce.Stop();
    }

    private void Booster_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ProcessBoosterService.CurrentBoostedLabel))
            DispatcherQueue.TryEnqueue(UpdateBoostStatusText);
    }

    private void UpdateBoostStatusText()
    {
        BoostStatusText = SettingsService.Instance.Data.ForegroundBoostEnabled
            ? $"Active: {ProcessBoosterService.Instance.CurrentBoostedLabel}"
            : "Elevates the focused foreground app/game to AboveNormal and restores priority on unfocus (ProBalance style).";
    }

    private async Task RefreshFromSystemAsync()
    {
        var snapTask = PowerControlService.ReadSnapshotAsync();
        var sysTask = Task.Run(() => SystemTweaksService.ReadStateAsync());
        var msiTask = Task.Run(HardwareInterruptService.ScanGpuAndNetworkDevices);
        await Task.WhenAll(snapTask, sysTask, msiTask);
        var snap = snapTask.Result;
        var sys = sysTask.Result;
        var msiList = msiTask.Result;
        var tr = TimerResolutionService.Instance.Query();

        _syncing = true;
        try
        {
            PlanText = string.IsNullOrEmpty(snap.ActiveSchemeGuid)
                ? "Could not read the active plan."
                : $"Active plan: {snap.ActiveSchemeName}\n{snap.ActiveSchemeGuid}";

            _profile = snap.ActiveSchemeName.Contains("Ultimate", StringComparison.OrdinalIgnoreCase) ||
                       snap.ActiveSchemeName.Contains("High", StringComparison.OrdinalIgnoreCase)
                ? 0
                : snap.ActiveSchemeName.Contains("saver", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
            _activeSystemProfile = _profile;
            Raise(nameof(HasStagedPreset));
            ApplyProfileStyles();

            if (snap.MinCoresPercent is int mc)
            {
                ParkingSlider.Value = mc;
                ParkingText = $"{mc}%";
            }

            if (snap.BoostMode is int bm)
                BoostCombo.SelectedIndex = bm switch { 0 => 2, 4 or 3 or 6 => 1, _ => 0 };

            if (snap.PcieAspm is int aspm)
                AspmCombo.SelectedIndex = Math.Clamp(aspm, 0, 2);

            if (snap.IdleDisable is int id)
                IdleSwitch.IsOn = id == 1;

            ThrottleSwitch.IsOn = snap.ThrottleGuardEnabled;
            PrioSepCombo.SelectedIndex = sys.PrioritySeparationMode;
            EnergyLogSwitch.IsOn = sys.EnergyTelemetryDisabled;
            FastStartupSwitch.IsOn = sys.FastStartupDisabled;
            ForegroundBoostSwitch.IsOn = SettingsService.Instance.Data.ForegroundBoostEnabled;
            UpdateBoostStatusText();
            BcdTimersForced = sys.BcdTimersForced;
            BcdTimerText = sys.BcdTimerDetail;

            MsiDevices.Clear();
            foreach (var d in msiList) MsiDevices.Add(d);
            Raise(nameof(HasNoMsiDevices));
            Raise(nameof(MsiSummaryText));

            TimerSwitch.IsOn = TimerResolutionService.Instance.IsActive;
            if (TimerResolutionService.Instance.IsActive)
                TimerCombo.SelectedIndex = TimerResolutionService.Instance.Requested100Ns <= 6000 ? 0 : 1;
            TimerStatusText = $"{tr.CurrentMs:0.##} ms";
        }
        finally { _syncing = false; }
    }

    private static string AspmLabel(int idx) => idx switch { 1 => "Moderate", 2 => "Maximum", _ => "Off" };

    private void BuildCoreGrid()
    {
        int n = Environment.ProcessorCount, cols = 4, rows = (n + cols - 1) / cols;
        for (int c = 0; c < cols; c++) CoreGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int r = 0; r < rows; r++) CoreGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var glassTile = new SolidColorBrush(Windows.UI.Color.FromArgb(0xD8, 0x09, 0x09, 0x0E));
        var tileBorder = new SolidColorBrush(Windows.UI.Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
        var sec = (Brush)Application.Current.Resources["TextSecondaryBrush"];
        var mono = (FontFamily)Application.Current.Resources["MonoFont"];

        _brushOff = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x1D, 0x1D, 0x25));
        _brushLow = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x5A, 0x38, 0x16));
        _brushMid = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x9A, 0x54, 0x10));
        _brushHigh = (Brush)Application.Current.Resources["AccentHoverBrush"];
        _brushPeak = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0xFB, 0xBF, 0x24));

        for (int i = 0; i < n; i++)
        {
            var matrix = new Grid { ColumnSpacing = 1.5, RowSpacing = 1.5, HorizontalAlignment = HorizontalAlignment.Stretch };
            for (int c = 0; c < 4; c++) matrix.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int r = 0; r < 4; r++) matrix.RowDefinitions.Add(new RowDefinition { Height = new GridLength(6) });
            var rects = new Rectangle[16];
            for (int k = 0; k < 16; k++)
            {
                rects[k] = new Rectangle { RadiusX = 1.2, RadiusY = 1.2, Fill = _brushOff };
                Grid.SetColumn(rects[k], k % 4); Grid.SetRow(rects[k], k / 4); matrix.Children.Add(rects[k]);
            }
            _cells.Add(rects);

            var hdr = new Grid { ColumnSpacing = 4 };
            hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var lbl = new TextBlock { Text = $"C{i:00}", FontSize = 10.5, FontFamily = mono, Foreground = sec };
            var pct = new TextBlock { Text = "--", FontSize = 10.5, FontFamily = mono, Foreground = sec };
            Grid.SetColumn(pct, 1);
            hdr.Children.Add(lbl);
            hdr.Children.Add(pct);
            _pctLabels.Add(pct);

            var sp = new StackPanel { Spacing = 5 };
            sp.Children.Add(hdr);
            sp.Children.Add(matrix);
            var cell = new Border
            {
                Background = glassTile,
                BorderBrush = tileBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(7, 5, 7, 6),
                Child = sp
            };
            _cellBorders.Add(cell);
            Grid.SetColumn(cell, i % cols); Grid.SetRow(cell, i / cols); CoreGrid.Children.Add(cell);
        }
    }

    private void Poll()
    {
        if (_tele.SamplePerCore() is double[] cores && _brushOff is not null)
        {
            for (int i = 0; i < cores.Length && i < _cells.Count; i++)
            {
                double val = cores[i];
                _pctLabels[i].Text = $"{val:0}%";
                ToolTipService.SetToolTip(_cellBorders[i], $"Core {i:00}: {val:0.0}% load");
                Brush shade = val < 3 ? _brushOff : val < 25 ? _brushLow! : val < 55 ? _brushMid! : val < 80 ? _brushHigh! : _brushPeak!;
                int lit = val < 3 ? 0 : Math.Max(1, (int)Math.Ceiling(val / 100.0 * 16));
                for (int k = 0; k < 16; k++)
                {
                    if (k >= lit) { _cells[i][k].Fill = _brushOff; continue; }
                    // Warm row gradation from copper base to brighter gold crown on peak segments
                    _cells[i][k].Fill = k >= 12 && val >= 55 ? _brushPeak! : shade;
                }
            }
        }
        if (_tele.SampleCpuPercent() is double cpu)
        {
            _history.Enqueue(cpu); while (_history.Count > 40) _history.Dequeue();
            RenderSpark();
        }
    }

    private void RenderSpark() => UI.UpdateAreaChart(SparkHost, Spark, SparkFill, _history.ToList(), 100.0);
    private void SparkHost_SizeChanged(object sender, SizeChangedEventArgs e) => RenderSpark();

    private void ApplyProfileStyles()
    {
        var buttons = new[] { ProfUltimate, ProfBalanced, ProfEco };
        for (int i = 0; i < 3; i++)
            buttons[i].IsChecked = i == _profile;
    }

    private void Profile_Click(object sender, RoutedEventArgs e)
    {
        _profile = int.Parse((string)((FrameworkElement)sender).Tag);
        ApplyProfileStyles();
        Raise(nameof(HasStagedPreset));
        var (_, _, park, boostIdx, aspmIdx, idleOff) = Profiles[_profile];
        _syncing = true;
        try
        {
            ParkingSlider.Value = park;
            ParkingText = $"{park}%";
            BoostCombo.SelectedIndex = boostIdx;
            AspmCombo.SelectedIndex = aspmIdx;
            IdleSwitch.IsOn = idleOff;
        }
        finally { _syncing = false; }
    }

    private void Parking_Changed(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        ParkingText = $"{(int)e.NewValue}%";
        if (!_syncing && IsLoaded)
        {
            _parkDebounce.Stop();
            _parkDebounce.Start();
        }
    }

    private async void Boost_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || !IsLoaded) return;
        await SafetyPolicy.Instance.RunAsync("Set Processor Boost Mode",
            () => PowerControlService.SetBoostModeAsync(BoostCombo.SelectedIndex));
    }

    private async void Aspm_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || !IsLoaded) return;
        int idx = AspmCombo.SelectedIndex;
        await SafetyPolicy.Instance.RunAsync($"Set PCIe ASPM to {AspmLabel(idx)}",
            () => PowerControlService.SetPcieAspmAsync(idx));
    }

    private async void Idle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncing || !IsLoaded) return;
        bool off = IdleSwitch.IsOn;
        if (off && !SafetyPolicy.Instance.DryRun)
        {
            if (!await UI.ConfirmAsync(XamlRoot, "Disable CPU Idle States?",
                "Keeping all CPU cores continuously active (C0) prevents deep power saving and noticeably increases CPU temperatures and fan noise.",
                "Disable Idle States", destructive: true))
            {
                _syncing = true; IdleSwitch.IsOn = false; _syncing = false;
                return;
            }
        }
        bool ok = await SafetyPolicy.Instance.RunAsync($"{(off ? "Disable" : "Enable")} CPU Idle States",
            () => PowerControlService.SetIdleDisableAsync(off));
        if (!ok && !SafetyPolicy.Instance.DryRun)
        {
            _syncing = true; IdleSwitch.IsOn = !off; _syncing = false;
        }
    }

    private async void Throttle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncing || !IsLoaded) return;
        bool on = ThrottleSwitch.IsOn;
        bool ok = await SafetyPolicy.Instance.RunAsync($"{(on ? "Enable" : "Disable")} Power Throttling Guard",
            () => PowerControlService.SetThrottleGuardAsync(on));
        if (!ok && !SafetyPolicy.Instance.DryRun)
        {
            _syncing = true; ThrottleSwitch.IsOn = !on; _syncing = false;
        }
    }

    private async void PrioSep_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || !IsLoaded) return;
        int idx = PrioSepCombo.SelectedIndex;
        await SafetyPolicy.Instance.RunAsync("Set Win32PrioritySeparation",
            () => SystemTweaksService.SetPrioritySeparationAsync(idx));
    }

    private async void EnergyLog_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncing || !IsLoaded) return;
        bool on = EnergyLogSwitch.IsOn;
        bool ok = await SafetyPolicy.Instance.RunAsync($"{(on ? "Disable" : "Enable")} Tagged Energy Telemetry",
            () => SystemTweaksService.SetEnergyTelemetryDisabledAsync(on));
        if (!ok && !SafetyPolicy.Instance.DryRun) { _syncing = true; EnergyLogSwitch.IsOn = !on; _syncing = false; }
    }

    private async void FastStartup_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncing || !IsLoaded) return;
        bool on = FastStartupSwitch.IsOn;
        bool ok = await SafetyPolicy.Instance.RunAsync($"{(on ? "Disable" : "Enable")} Fast Startup",
            () => SystemTweaksService.SetFastStartupDisabledAsync(on));
        if (!ok && !SafetyPolicy.Instance.DryRun) { _syncing = true; FastStartupSwitch.IsOn = !on; _syncing = false; }
    }

    private async void ForegroundBoost_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncing || !IsLoaded) return;
        bool on = ForegroundBoostSwitch.IsOn;
        await SafetyPolicy.Instance.RunAsync($"{(on ? "Enable" : "Disable")} Foreground Process Booster", () =>
        {
            SettingsService.Instance.Data.ForegroundBoostEnabled = on;
            SettingsService.Instance.Save();
            ProcessBoosterService.Instance.Reconfigure();
            UpdateBoostStatusText();
            return Task.FromResult((true, on ? "Foreground process priority booster enabled." : "Foreground process priority booster disabled."));
        });
    }

    private async void RestoreBcdTimers_Click(object sender, RoutedEventArgs e)
    {
        bool ok = await SafetyPolicy.Instance.RunAsync("Restore Stock Invariant TSC Timers",
            SystemTweaksService.ResetBcdTimersAsync);
        if (ok && !SafetyPolicy.Instance.DryRun) await RefreshFromSystemAsync();
    }

    private async void Msi_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncing || !IsLoaded || sender is not ToggleSwitch ts || ts.DataContext is not PciMsiDeviceItem dev) return;
        bool targetMsi = ts.IsOn;
        if (targetMsi == dev.MsiEnabled) return;
        bool ok = await SafetyPolicy.Instance.RunAsync($"{(targetMsi ? "Enable" : "Disable")} MSI Mode on {dev.DeviceName}",
            () => HardwareInterruptService.SetDeviceMsiAsync(dev, targetMsi, dev.PriorityIndex));
        if (!ok && !SafetyPolicy.Instance.DryRun)
        {
            _syncing = true; ts.IsOn = dev.MsiEnabled; _syncing = false;
        }
    }

    private async void MsiPriority_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || !IsLoaded || sender is not ComboBox cb || cb.DataContext is not PciMsiDeviceItem dev) return;
        int idx = cb.SelectedIndex;
        if (idx < 0 || idx == dev.PriorityIndex) return;
        bool ok = await SafetyPolicy.Instance.RunAsync($"Set MSI Priority on {dev.DeviceName}",
            () => HardwareInterruptService.SetDeviceMsiAsync(dev, dev.MsiEnabled, idx));
        if (!ok && !SafetyPolicy.Instance.DryRun)
        {
            _syncing = true; cb.SelectedIndex = dev.PriorityIndex; _syncing = false;
        }
    }

    private async void TimerCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || !IsLoaded) return;
        if (TimerCombo.SelectedIndex == 2)
        {
            _syncing = true; TimerSwitch.IsOn = false; _syncing = false;
            await ApplyTimerAsync(false);
        }
        else if (TimerSwitch.IsOn)
            await ApplyTimerAsync(true);
    }

    private async void TimerSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncing || !IsLoaded) return;
        if (TimerSwitch.IsOn && TimerCombo.SelectedIndex == 2)
        {
            _syncing = true; TimerCombo.SelectedIndex = 0; _syncing = false;
        }
        await ApplyTimerAsync(TimerSwitch.IsOn);
    }

    private async Task ApplyTimerAsync(bool enable)
    {
        double targetMs = TimerCombo.SelectedIndex == 1 ? 1.0 : 0.5;
        await SafetyPolicy.Instance.RunAsync(enable ? $"Set Timer Resolution to {targetMs:0.0} ms" : "Restore default Timer Resolution", () =>
        {
            var r = enable ? TimerResolutionService.Instance.SetMilliseconds(targetMs) : TimerResolutionService.Instance.Reset();
            TimerStatusText = $"{r.CurrentMs:0.##} ms";
            return Task.FromResult((r.Ok, r.Message));
        });
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        var (name, guid, _, _, _, _) = Profiles[_profile];
        int park = (int)ParkingSlider.Value;
        int boostIdx = BoostCombo.SelectedIndex;
        int aspmIdx = AspmCombo.SelectedIndex;
        bool idleOff = IdleSwitch.IsOn;
        bool throttleOn = ThrottleSwitch.IsOn;

        if (!SafetyPolicy.Instance.DryRun && !await UI.ConfirmAsync(XamlRoot, $"Apply \"{name}\" power profile?",
            $"Switch active Windows power scheme to {name} (Core Parking {park}%, Boost {BoostCombo.SelectedItem}, ASPM {AspmLabel(aspmIdx)})?",
            "Apply Profile", destructive: false))
            return;

        bool ok = await SafetyPolicy.Instance.RunAsync($"Apply Power Profile: {name}", async () =>
        {
            var res = await PowerControlService.ActivatePlanAsync(guid, name);
            if (!res.Ok) return res;
            var sub = new[]
            {
                await PowerControlService.SetCoreParkingMinCoresAsync(park),
                await PowerControlService.SetBoostModeAsync(boostIdx),
                await PowerControlService.SetPcieAspmAsync(aspmIdx),
                await PowerControlService.SetIdleDisableAsync(idleOff),
                await PowerControlService.SetThrottleGuardAsync(throttleOn),
            };
            var failed = sub.Where(x => !x.Ok && !string.IsNullOrWhiteSpace(x.Message)).Select(x => x.Message).ToList();
            string summary = $"{name} active (Min cores {park}%, Boost {BoostCombo.SelectedItem}, ASPM {AspmLabel(aspmIdx)}).";
            if (failed.Count > 0) summary += $" Note: {string.Join("; ", failed)}";
            return (true, summary);
        });

        if (ok && !SafetyPolicy.Instance.DryRun) await RefreshFromSystemAsync();
    }

    private async void Diagnostics_Click(object sender, RoutedEventArgs e)
    {
        var (_, listOut, _) = await ProcessRunner.RunAsync("powercfg", "/list");
        var tr = TimerResolutionService.Instance.Query();
        PlanText = $"{listOut.Trim()}\n\nTimer resolution: current {tr.CurrentMs:0.##} ms (range {tr.MaxMs:0.##}–{tr.MinMs:0.##} ms)";
    }

    private void AskAi_Click(object sender, RoutedEventArgs e) => MainWindow.Instance?.NavigateTo("agent");
}
