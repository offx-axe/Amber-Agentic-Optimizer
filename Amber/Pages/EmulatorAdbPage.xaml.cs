using System.Collections.ObjectModel;
using System.ComponentModel;
using Aether.Models;
using Aether.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Aether.Pages;

public sealed partial class EmulatorAdbPage : Page, INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public SafetyPolicy Safety => SafetyPolicy.Instance;
    public ObservableCollection<EmulatorInstanceItem> Emulators { get; } = new();
    public ObservableCollection<EmulatorPackageItem> FilteredPackages { get; } = new();

    private readonly List<EmulatorPackageItem> _allPackages = new();
    private string _activeAdbExe = "";
    private string _connectedSerial = "";
    private bool _isBusy;
    private string _bannerMsg = "";
    private InfoBarSeverity _bannerSeverity = InfoBarSeverity.Informational;
    private AdbDeviceTelemetry? _telemetry;

    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            _isBusy = value;
            R(nameof(IsBusy)); R(nameof(IsNotBusy)); R(nameof(CanOperateDevice)); R(nameof(CanRemoveSelected));
        }
    }
    public bool IsNotBusy => !IsBusy;
    public bool CanOperateDevice => IsNotBusy && !string.IsNullOrWhiteSpace(_connectedSerial) && !string.IsNullOrWhiteSpace(_activeAdbExe);
    public bool CanRemoveSelected => CanOperateDevice && _allPackages.Any(p => p.IsChecked);
    public bool HasNoEmulators => !IsBusy && Emulators.Count == 0;
    public bool HasNoPackages => !IsBusy && FilteredPackages.Count == 0;
    public bool HasBanner => !string.IsNullOrWhiteSpace(_bannerMsg);
    public string BannerMessage { get => _bannerMsg; set { _bannerMsg = value; R(nameof(BannerMessage)); R(nameof(HasBanner)); } }
    public InfoBarSeverity BannerSeverity { get => _bannerSeverity; set { _bannerSeverity = value; R(nameof(BannerSeverity)); } }
    public string AdbExeLabel => string.IsNullOrWhiteSpace(_activeAdbExe) ? "HD-Adb.exe not detected" : _activeAdbExe;
    public string ConnectedSerialText => _connectedSerial;
    public bool HasDeviceTelemetry => _telemetry is not null;
    public string DeviceHeaderText => _telemetry is null ? "" : $"{_telemetry.Model} | {_telemetry.AndroidVersion} ({_telemetry.Abi})";
    public string DeviceMemText => _telemetry?.MemorySummary ?? "";
    public string DeviceStorageText => _telemetry?.StorageSummary ?? "";
    public string DeviceDisplayText => _telemetry?.DisplaySummary ?? "";

    public string RemoveSelectedLabel
    {
        get
        {
            int count = _allPackages.Count(p => p.IsChecked);
            return count > 0 ? $"Remove Selected ({count})" : "Remove Selected";
        }
    }

    public string PackageCountLabel => _allPackages.Count == 0
        ? "No packages loaded yet"
        : $"Showing {FilteredPackages.Count} of {_allPackages.Count} packages ({_allPackages.Count(p => p.IsRecommendedBloat)} recommended bloat)";

    private void R(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public EmulatorAdbPage() => InitializeComponent();

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        MotionHelper.PlayEntrance(this);
        await ScanEmulatorsAsync();
    }

    private async Task ScanEmulatorsAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var found = await AdbBridgeService.Instance.DiscoverEmulatorsAsync();
            Emulators.Clear();
            foreach (var item in found) Emulators.Add(item);
            R(nameof(HasNoEmulators));

            _activeAdbExe = AdbBridgeService.FindAnyAdbExe(found) ?? "";
            R(nameof(AdbExeLabel));

            var connected = found.FirstOrDefault(e => e.IsConnected);
            if (connected is not null && !string.IsNullOrWhiteSpace(connected.AdbExePath))
            {
                _activeAdbExe = connected.AdbExePath;
                _connectedSerial = connected.DeviceSerial;
                EndpointBox.Text = connected.Endpoint;
                R(nameof(AdbExeLabel));
                R(nameof(ConnectedSerialText));
                await LoadConnectedDeviceDataAsync();
            }
            else if (found.FirstOrDefault() is { } first)
            {
                EndpointBox.Text = first.Endpoint;
            }
        }
        finally
        {
            IsBusy = false;
            R(nameof(HasNoPackages));
            R(nameof(CanOperateDevice));
            R(nameof(CanRemoveSelected));
        }
    }

    private async Task LoadConnectedDeviceDataAsync()
    {
        if (string.IsNullOrWhiteSpace(_activeAdbExe) || string.IsNullOrWhiteSpace(_connectedSerial)) return;

        var telTask = AdbBridgeService.Instance.GetDeviceTelemetryAsync(_activeAdbExe, _connectedSerial);
        var pkgTask = AdbBridgeService.Instance.ListPackagesAsync(_activeAdbExe, _connectedSerial);
        await Task.WhenAll(telTask, pkgTask);

        _telemetry = telTask.Result;
        R(nameof(HasDeviceTelemetry));
        R(nameof(DeviceHeaderText));
        R(nameof(DeviceMemText));
        R(nameof(DeviceStorageText));
        R(nameof(DeviceDisplayText));

        var (ok, list, err) = pkgTask.Result;
        _allPackages.Clear();
        if (ok)
        {
            _allPackages.AddRange(list);
            ApplyPackageFilter();
        }
        else if (!string.IsNullOrWhiteSpace(err))
        {
            BannerSeverity = InfoBarSeverity.Warning;
            BannerMessage = err;
        }
        R(nameof(RemoveSelectedLabel));
        R(nameof(CanRemoveSelected));
    }

    private void ApplyPackageFilter()
    {
        if (PackageSearchBox is null || CategoryFilterCombo is null) return;
        string q = (PackageSearchBox.Text ?? "").Trim();
        int cat = CategoryFilterCombo.SelectedIndex;

        FilteredPackages.Clear();
        foreach (var p in _allPackages)
        {
            bool catOk = cat switch
            {
                1 => p.IsRecommendedBloat,
                2 => !p.IsSystem,
                3 => p.IsSystem,
                4 => p.IsDisabled,
                _ => true,
            };
            if (!catOk) continue;
            if (!string.IsNullOrEmpty(q) &&
                !p.PackageName.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                !p.Notes.Contains(q, StringComparison.OrdinalIgnoreCase))
                continue;

            FilteredPackages.Add(p);
        }

        R(nameof(PackageCountLabel));
        R(nameof(HasNoPackages));
    }

    private async void Scan_Click(object sender, RoutedEventArgs e) => await ScanEmulatorsAsync();

    private async void EnableAdbConf_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not EmulatorInstanceItem emu || IsBusy) return;
        IsBusy = true;
        try
        {
            var (ok, msg) = await AdbBridgeService.Instance.EnableAdbInConfigAsync(emu);
            BannerSeverity = ok ? InfoBarSeverity.Success : InfoBarSeverity.Warning;
            BannerMessage = msg;
        }
        finally { IsBusy = false; }
    }

    private async void LaunchEmu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not EmulatorInstanceItem emu || IsBusy) return;
        IsBusy = true;
        try
        {
            var (ok, msg) = await AdbBridgeService.Instance.LaunchEmulatorAsync(emu);
            BannerSeverity = ok ? InfoBarSeverity.Informational : InfoBarSeverity.Warning;
            BannerMessage = msg;
        }
        finally { IsBusy = false; }
    }

    private async void ConnectInstance_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not EmulatorInstanceItem emu || IsBusy) return;
        EndpointBox.Text = emu.Endpoint;
        string adb = !string.IsNullOrWhiteSpace(emu.AdbExePath) ? emu.AdbExePath : _activeAdbExe;
        await ConnectEndpointAsync(adb, emu.Endpoint, emu);
    }

    private async void CustomConnect_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy) return;
        await ConnectEndpointAsync(_activeAdbExe, EndpointBox.Text, null);
    }

    private async Task ConnectEndpointAsync(string adbExe, string endpoint, EmulatorInstanceItem? instance)
    {
        IsBusy = true;
        try
        {
            var (ok, serial, msg) = await AdbBridgeService.Instance.ConnectAsync(adbExe, endpoint);
            BannerSeverity = ok ? InfoBarSeverity.Success : InfoBarSeverity.Warning;
            BannerMessage = msg;

            if (ok)
            {
                _activeAdbExe = adbExe;
                _connectedSerial = serial;
                if (instance is not null)
                {
                    instance.IsConnected = true;
                    instance.DeviceSerial = serial;
                }
                R(nameof(AdbExeLabel));
                R(nameof(ConnectedSerialText));
                await LoadConnectedDeviceDataAsync();
            }
        }
        finally
        {
            IsBusy = false;
            R(nameof(HasNoPackages));
            R(nameof(CanOperateDevice));
            R(nameof(CanRemoveSelected));
        }
    }

    private async void Disconnect_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(_activeAdbExe) || string.IsNullOrWhiteSpace(_connectedSerial)) return;
        IsBusy = true;
        try
        {
            var (_, msg) = await AdbBridgeService.Instance.DisconnectAsync(_activeAdbExe, _connectedSerial);
            foreach (var emu in Emulators)
            {
                if (string.Equals(emu.DeviceSerial, _connectedSerial, StringComparison.OrdinalIgnoreCase))
                {
                    emu.IsConnected = false;
                    emu.DeviceSerial = "";
                }
            }
            _connectedSerial = "";
            _telemetry = null;
            _allPackages.Clear();
            FilteredPackages.Clear();
            R(nameof(ConnectedSerialText));
            R(nameof(HasDeviceTelemetry));
            R(nameof(PackageCountLabel));
            R(nameof(RemoveSelectedLabel));
            BannerSeverity = InfoBarSeverity.Informational;
            BannerMessage = string.IsNullOrWhiteSpace(msg) ? "Disconnected from ADB bridge." : msg;
        }
        finally
        {
            IsBusy = false;
            R(nameof(HasNoPackages));
            R(nameof(CanOperateDevice));
            R(nameof(CanRemoveSelected));
        }
    }

    private async void TrimCaches_Click(object sender, RoutedEventArgs e)
    {
        if (!CanOperateDevice) return;
        IsBusy = true;
        try
        {
            var (ok, msg) = await AdbBridgeService.Instance.TrimAndroidCachesAsync(_activeAdbExe, _connectedSerial);
            BannerSeverity = ok ? InfoBarSeverity.Success : InfoBarSeverity.Warning;
            BannerMessage = msg;
            if (ok) await LoadConnectedDeviceDataAsync();
        }
        finally { IsBusy = false; }
    }

    private void Filter_Changed(object sender, object e) => ApplyPackageFilter();

    private void PackageCheck_Changed(object sender, RoutedEventArgs e)
    {
        R(nameof(RemoveSelectedLabel));
        R(nameof(CanRemoveSelected));
    }

    private void SelectBloat_Click(object sender, RoutedEventArgs e)
    {
        foreach (var p in _allPackages)
            p.IsChecked = p.IsRecommendedBloat && !p.IsDisabled;
        R(nameof(RemoveSelectedLabel));
        R(nameof(CanRemoveSelected));
    }

    private async void RemoveSelected_Click(object sender, RoutedEventArgs e)
        => await ModifyBatchAsync("uninstall", "Remove Selected Emulator Apps");

    private async void DisableSelected_Click(object sender, RoutedEventArgs e)
        => await ModifyBatchAsync("disable", "Disable Selected Emulator Apps");

    private async Task ModifyBatchAsync(string action, string title)
    {
        var targets = _allPackages.Where(p => p.IsChecked && !p.IsProtectedCore).ToList();
        if (targets.Count == 0 || !CanOperateDevice) return;

        if (!await UI.ConfirmAsync(XamlRoot, $"{title}?",
            $"Runs ADB `{action}` on {targets.Count} selected emulator package(s). Protected Android/emulator core packages are skipped.",
            action == "uninstall" ? "Remove" : "Disable"))
            return;

        IsBusy = true;
        int okCount = 0, failCount = 0;
        try
        {
            foreach (var p in targets)
            {
                var (ok, _) = await AdbBridgeService.Instance.RemoveOrModifyPackageAsync(_activeAdbExe, _connectedSerial, p.PackageName, action);
                if (ok) okCount++; else failCount++;
            }
            BannerSeverity = failCount == 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning;
            BannerMessage = $"ADB {action}: {okCount} succeeded, {failCount} failed on {_connectedSerial}.";
            if (!SafetyPolicy.Instance.DryRun) await LoadConnectedDeviceDataAsync();
        }
        finally
        {
            IsBusy = false;
            R(nameof(RemoveSelectedLabel));
            R(nameof(CanRemoveSelected));
        }
    }

    private async void RemoveRow_Click(object sender, RoutedEventArgs e) => await ModifySingleRowAsync(sender, "uninstall");
    private async void DisableRow_Click(object sender, RoutedEventArgs e) => await ModifySingleRowAsync(sender, "disable");
    private async void EnableRow_Click(object sender, RoutedEventArgs e) => await ModifySingleRowAsync(sender, "enable");

    private async Task ModifySingleRowAsync(object sender, string action)
    {
        if (sender is not Button b || b.Tag is not EmulatorPackageItem pkg || !CanOperateDevice) return;
        if (action == "uninstall" && pkg.IsProtectedCore)
        {
            BannerSeverity = InfoBarSeverity.Warning;
            BannerMessage = $"'{pkg.PackageName}' is marked as a core Android/emulator package and was protected.";
            return;
        }

        if (action == "uninstall" && !await UI.ConfirmAsync(XamlRoot, $"Remove {pkg.PackageName}?",
            "Uninstalls or removes this package for Android user 0 inside the connected emulator.", "Remove"))
            return;

        IsBusy = true;
        try
        {
            var (ok, msg) = await AdbBridgeService.Instance.RemoveOrModifyPackageAsync(_activeAdbExe, _connectedSerial, pkg.PackageName, action);
            BannerSeverity = ok ? InfoBarSeverity.Success : InfoBarSeverity.Warning;
            BannerMessage = msg;
            if (ok && !SafetyPolicy.Instance.DryRun) await LoadConnectedDeviceDataAsync();
        }
        finally { IsBusy = false; }
    }
}
