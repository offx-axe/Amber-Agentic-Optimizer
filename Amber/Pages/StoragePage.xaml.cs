using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json;
using Aether.Models;
using Aether.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Aether.Pages;

public sealed partial class StoragePage : Page, INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public SafetyPolicy Safety => SafetyPolicy.Instance;
    private static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static readonly string ProgData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

    private static readonly Dictionary<string, string> KnownBloat = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Clipchamp.Clipchamp"] = "Clipchamp video editor",
        ["Microsoft.BingNews"] = "Microsoft News",
        ["Microsoft.BingWeather"] = "MSN Weather",
        ["Microsoft.MicrosoftSolitaireCollection"] = "Solitaire Collection",
        ["Microsoft.People"] = "People app",
        ["Microsoft.WindowsFeedbackHub"] = "Feedback Hub",
        ["Microsoft.GetHelp"] = "Get Help assistant",
        ["Microsoft.Getstarted"] = "Tips / Get Started",
        ["Microsoft.WindowsMaps"] = "Windows Maps",
        ["Microsoft.ZuneVideo"] = "Movies & TV",
        ["Microsoft.MicrosoftOfficeHub"] = "Microsoft 365 Hub",
        ["Microsoft.Todos"] = "Microsoft To Do",
        ["Microsoft.549981C3F5F10"] = "Legacy Cortana",
    };

    public ObservableCollection<CleanupTarget> Targets { get; } = new()
    {
        new() { Id = "d3d", Name = "DirectX Shader Cache", Paths = new[] { Path.Combine(Local, "D3DSCache") } },
        new() { Id = "wu", Name = "Windows Update Delivery Cache", Paths = new[] { @"C:\Windows\SoftwareDistribution\Download" } },
        new() { Id = "do", Name = "Delivery Optimization Cache", Paths = new[] { @"C:\Windows\SoftwareDistribution\DeliveryOptimization\Cache" } },
        new() { Id = "temp", Name = "User Temporary Files", Paths = new[] { Path.GetTempPath() } },
        new() { Id = "browser", Name = "Browser Cache (Chrome & Edge)", Paths = new[]
        {
            Path.Combine(Local, @"Google\Chrome\User Data\Default\Cache"),
            Path.Combine(Local, @"Google\Chrome\User Data\Default\Code Cache"),
            Path.Combine(Local, @"Google\Chrome\User Data\Default\GPUCache"),
            Path.Combine(Local, @"Microsoft\Edge\User Data\Default\Cache"),
            Path.Combine(Local, @"Microsoft\Edge\User Data\Default\Code Cache"),
            Path.Combine(Local, @"Microsoft\Edge\User Data\Default\GPUCache"),
        } },
        new() { Id = "wer", Name = "Windows Error Reports", Paths = new[]
        {
            Path.Combine(ProgData, @"Microsoft\Windows\WER\ReportArchive"),
            Path.Combine(ProgData, @"Microsoft\Windows\WER\ReportQueue"),
            Path.Combine(Local, @"Microsoft\Windows\WER\ReportArchive"),
        } },
        new() { Id = "thumb", Name = "Thumbnail & Icon Cache", Paths = new[] { Path.Combine(Local, @"Microsoft\Windows\Explorer") } },
    };

    public ObservableCollection<AppxBloatItem> BloatApps { get; } = new();

    private string _driveTitle = "System drive", _used = "Used: --", _cache = "Temp & cache: --", _free = "Free: --", _smart = "SMART Health: --", _bloatErr = "";
    private string _systemHealthStatus = "Verifies core Windows component store integrity via DISM /CheckHealth (replaces unsafe registry cleaners).";
    private bool _isBusy, _syncingTweaks;
    public string DriveTitle { get => _driveTitle; set { _driveTitle = value; R(nameof(DriveTitle)); } }
    public string UsedText { get => _used; set { _used = value; R(nameof(UsedText)); } }
    public string CacheText { get => _cache; set { _cache = value; R(nameof(CacheText)); } }
    public string FreeText { get => _free; set { _free = value; R(nameof(FreeText)); } }
    public string SmartHealthText { get => _smart; set { _smart = value; R(nameof(SmartHealthText)); } }
    public string SystemHealthStatusText { get => _systemHealthStatus; set { _systemHealthStatus = value; R(nameof(SystemHealthStatusText)); } }
    public string BloatLoadError { get => _bloatErr; set { _bloatErr = value; R(nameof(BloatLoadError)); R(nameof(HasBloatLoadError)); R(nameof(HasNoBloatApps)); } }
    public bool HasBloatLoadError => !string.IsNullOrWhiteSpace(_bloatErr);
    public bool IsBusy
    {
        get => _isBusy;
        set { _isBusy = value; R(nameof(IsBusy)); R(nameof(IsNotBusy)); R(nameof(CanClean)); R(nameof(CanRemoveApps)); }
    }
    public bool IsNotBusy => !IsBusy;
    public string ToggleAllLabel => Targets.All(t => t.IsChecked) ? "Select None" : "Select All";
    public string CleanLabel => "Clean " + CleanupTarget.Format(Targets.Where(t => t.IsChecked && t.Bytes > 0).Sum(t => t.Bytes));
    public bool CanClean => IsNotBusy && Targets.Any(t => t.IsChecked && t.Bytes > 0);
    public bool CanRemoveApps => IsNotBusy && BloatApps.Any(a => a.IsChecked);
    public bool HasNoBloatApps => !IsBusy && !HasBloatLoadError && BloatApps.Count == 0;
    private void R(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));

    public StoragePage() => InitializeComponent();

    private static IEnumerable<FileInfo> EnumerateTargetFiles(CleanupTarget target, string path)
    {
        if (!Directory.Exists(path)) return Array.Empty<FileInfo>();
        string pattern = target.Id == "thumb" ? "*cache_*.db" : "*";
        return new DirectoryInfo(path).EnumerateFiles(pattern, new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true });
    }

    private static long TargetSize(CleanupTarget target)
    {
        long total = 0;
        foreach (var path in target.Paths)
        {
            try
            {
                foreach (var f in EnumerateTargetFiles(target, path))
                    try { total += f.Length; } catch { }
            }
            catch { }
        }
        return total;
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        MotionHelper.PlayEntrance(this);
        await RunScanAsync();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RunScanAsync();

    private async Task RunScanAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try { await Task.WhenAll(RefreshAsync(), LoadBloatAppsAsync(), LoadDebloatTweaksAsync()); }
        finally { IsBusy = false; R(nameof(HasNoBloatApps)); }
    }

    private async Task LoadDebloatTweaksAsync()
    {
        var s = await Task.Run(() => SystemTweaksService.ReadStateAsync());
        _syncingTweaks = true;
        try
        {
            BgUwpSwitch.IsOn = s.BackgroundUwpDisabled;
            ConsumerAdsSwitch.IsOn = s.ConsumerAdsDisabled;
            HiberSwitch.IsOn = s.HibernationDisabled;
        }
        finally { _syncingTweaks = false; }
    }

    private async Task RefreshAsync()
    {
        var tele = new TelemetryService();
        var disk = tele.SampleSystemDisk();
        var hw = tele.SampleHardware();
        SmartHealthText = hw.DriveTempC is double dt
            ? $"SMART Health: {hw.DriveSmartHealth} · {dt:0}°C"
            : $"SMART Health: {hw.DriveSmartHealth}";

        await Task.WhenAll(Targets.Select(async t => t.Bytes = await Task.Run(() => TargetSize(t))));
        long cache = Targets.Sum(t => Math.Max(0, t.Bytes));
        if (disk is DiskSample d)
        {
            double cacheGb = cache / 1073741824.0, usedOther = Math.Max(0, d.UsedGb - cacheGb), free = Math.Max(0.01, d.TotalGb - d.UsedGb);
            DriveTitle = $"System drive ({d.TotalGb:0} GB)";
            ColUsed.Width = new GridLength(usedOther, GridUnitType.Star);
            ColCache.Width = new GridLength(Math.Max(cacheGb, 0.01), GridUnitType.Star);
            ColFree.Width = new GridLength(free, GridUnitType.Star);
            UsedText = $"Used: {usedOther:0} GB"; CacheText = $"Temp & cache: {CleanupTarget.Format(cache)}"; FreeText = $"Free: {free:0} GB";
        }
        R(nameof(CleanLabel)); R(nameof(CanClean)); R(nameof(ToggleAllLabel));
    }

    private async Task LoadBloatAppsAsync()
    {
        BloatLoadError = "";
        var list = new List<AppxBloatItem>();
        var (code, o, err) = await ProcessRunner.PowerShellAsync(
            "Get-AppxPackage | Select-Object Name, PackageFullName | ConvertTo-Json -Compress");
        if (code != 0)
        {
            BloatLoadError = string.IsNullOrWhiteSpace(err) ? "Could not query installed AppX packages." : err.Trim().Split('\n')[0];
        }
        else if (!string.IsNullOrWhiteSpace(o))
        {
            try
            {
                using var doc = JsonDocument.Parse(o);
                var els = doc.RootElement.ValueKind == JsonValueKind.Array
                    ? doc.RootElement.EnumerateArray()
                    : new[] { doc.RootElement }.AsEnumerable();
                foreach (var el in els)
                {
                    string name = el.GetProperty("Name").GetString() ?? "";
                    string full = el.GetProperty("PackageFullName").GetString() ?? "";
                    if (KnownBloat.TryGetValue(name, out var desc) && !string.IsNullOrWhiteSpace(full))
                        list.Add(new AppxBloatItem { Name = name, PackageFullName = full, Description = desc });
                }
            }
            catch (Exception ex) { BloatLoadError = "Failed to parse AppX package list: " + ex.Message; }
        }
        BloatApps.Clear();
        foreach (var item in list.OrderBy(i => i.Description)) BloatApps.Add(item);
        R(nameof(CanRemoveApps)); R(nameof(HasNoBloatApps));
    }

    private void ToggleAll_Click(object sender, RoutedEventArgs e)
    {
        bool selectAll = !Targets.All(t => t.IsChecked);
        foreach (var t in Targets) t.IsChecked = selectAll;
        R(nameof(CleanLabel)); R(nameof(CanClean)); R(nameof(ToggleAllLabel));
    }

    private void Check_Changed(object sender, RoutedEventArgs e) { R(nameof(CleanLabel)); R(nameof(CanClean)); R(nameof(ToggleAllLabel)); }
    private void AppCheck_Changed(object sender, RoutedEventArgs e) => R(nameof(CanRemoveApps));

    private async void Clean_Click(object sender, RoutedEventArgs e)
    {
        var picked = Targets.Where(t => t.IsChecked && t.Bytes > 0).ToList();
        if (picked.Count == 0) return;

        long totalBytes = picked.Sum(t => t.Bytes);
        if (!SafetyPolicy.Instance.DryRun && !await UI.ConfirmAsync(XamlRoot,
            $"Clean {CleanupTarget.Format(totalBytes)}?",
            $"Permanently delete files in:\n• {string.Join("\n• ", picked.Select(t => $"{t.Name} ({t.SizeText})"))}\n\nOpen files in use will be skipped.",
            "Clean Selected"))
            return;

        IsBusy = true;
        try
        {
            await SafetyPolicy.Instance.RunAsync($"Clean {string.Join(", ", picked.Select(t => t.Name))}", () => Task.Run(() =>
            {
                long freed = 0; int skipped = 0;
                foreach (var t in picked)
                {
                    foreach (var p in t.Paths.Where(Directory.Exists))
                    {
                        try
                        {
                            foreach (var f in EnumerateTargetFiles(t, p))
                            {
                                try { long len = f.Length; f.Delete(); freed += len; }
                                catch { skipped++; }
                            }
                            if (t.Id != "thumb" && t.Id != "temp")
                            {
                                foreach (var d in new DirectoryInfo(p).EnumerateDirectories("*", SearchOption.AllDirectories).OrderByDescending(x => x.FullName.Length))
                                {
                                    try { if (!d.EnumerateFileSystemInfos().Any()) d.Delete(); } catch { }
                                }
                            }
                        }
                        catch { skipped++; }
                    }
                }
                return (true, $"{CleanupTarget.Format(freed)} freed, {skipped} files in use skipped.");
            }));
            if (!SafetyPolicy.Instance.DryRun) await RefreshAsync();
        }
        finally { IsBusy = false; R(nameof(HasNoBloatApps)); }
    }

    private async void RemoveApps_Click(object sender, RoutedEventArgs e)
    {
        var picked = BloatApps.Where(a => a.IsChecked).ToList();
        if (picked.Count == 0) return;

        if (!SafetyPolicy.Instance.DryRun && !await UI.ConfirmAsync(XamlRoot,
            $"Remove {picked.Count} Windows App(s)?",
            $"Uninstall for current user:\n• {string.Join("\n• ", picked.Select(a => a.Description))}",
            "Remove Apps"))
            return;

        IsBusy = true;
        try
        {
            await SafetyPolicy.Instance.RunAsync($"Remove {picked.Count} AppX package(s)", async () =>
            {
                int removed = 0;
                string lastErr = "";
                foreach (var app in picked)
                {
                    string escaped = app.PackageFullName.Replace("'", "''");
                    var (code, _, err) = await ProcessRunner.PowerShellAsync($"Remove-AppxPackage -Package '{escaped}'");
                    if (code == 0) removed++;
                    else lastErr = err.Trim().Split('\n')[0];
                }
                return removed > 0
                    ? (true, $"Removed {removed}/{picked.Count} package(s).")
                    : (false, string.IsNullOrWhiteSpace(lastErr) ? "Failed to remove selected package(s)." : lastErr);
            });
            if (!SafetyPolicy.Instance.DryRun) await LoadBloatAppsAsync();
        }
        finally { IsBusy = false; R(nameof(HasNoBloatApps)); }
    }

    private async void SystemDebloat_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncingTweaks || !IsLoaded || sender is not ToggleSwitch ts || ts.Tag is not string tag) return;
        bool on = ts.IsOn;

        if (tag == "hiber" && on && !SafetyPolicy.Instance.DryRun)
        {
            if (!await UI.ConfirmAsync(XamlRoot, "Disable Windows Hibernation?",
                "Disabling hibernation frees hiberfil.sys SSD storage and disables Fast Startup, but Hibernate sleep states will no longer be available on this PC.",
                "Disable Hibernation", destructive: false))
            {
                _syncingTweaks = true; ts.IsOn = false; _syncingTweaks = false;
                return;
            }
        }

        bool ok = tag switch
        {
            "bguwp" => await SafetyPolicy.Instance.RunAsync($"{(on ? "Disable" : "Enable")} Background UWP Apps",
                () => SystemTweaksService.SetBackgroundUwpDisabledAsync(on)),
            "ads" => await SafetyPolicy.Instance.RunAsync($"{(on ? "Disable" : "Restore")} Consumer Ads & Suggestions",
                () => SystemTweaksService.SetConsumerAdsDisabledAsync(on)),
            "hiber" => await SafetyPolicy.Instance.RunAsync($"{(on ? "Disable" : "Enable")} Hibernation",
                () => SystemTweaksService.SetHibernationDisabledAsync(on)),
            _ => false,
        };
        if (!ok && !SafetyPolicy.Instance.DryRun)
        {
            _syncingTweaks = true; ts.IsOn = !on; _syncingTweaks = false;
        }
    }

    private async void CheckHealth_Click(object sender, RoutedEventArgs e)
    {
        IsBusy = true;
        SystemHealthStatusText = "Running DISM /Online /Cleanup-Image /CheckHealth...";
        try
        {
            var (ok, summary) = await Task.Run(SystemTweaksService.CheckWindowsHealthAsync);
            SystemHealthStatusText = summary;
            ActivityLog.Instance.Add("Windows System Health Check", ok, summary);
            SafetyPolicy.Instance.PostStatus(summary, !ok);
        }
        finally { IsBusy = false; }
    }
}
