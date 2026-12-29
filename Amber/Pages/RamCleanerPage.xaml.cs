using System.Collections.ObjectModel;
using System.ComponentModel;
using Aether.Models;
using Aether.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Aether.Pages;

public sealed partial class RamCleanerPage : Page, INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public SafetyPolicy Safety => SafetyPolicy.Instance;
    public ObservableCollection<RamProcessItem> TopProcesses { get; } = new();

    private DispatcherTimer? _timer;
    private bool _loading;
    private bool _isBusy;
    private string _loadHeadline = "--";
    private string _used = "Active Used: --";
    private string _cache = "System Cache: --";
    private string _avail = "Available: --";
    private string _commit = "Commit: --";
    private string _kernel = "Kernel: --";
    private string _procCount = "";
    private string _lastSummary = "";
    private InfoBarSeverity _lastSeverity = InfoBarSeverity.Success;

    public bool IsBusy { get => _isBusy; set { _isBusy = value; R(nameof(IsBusy)); R(nameof(IsNotBusy)); } }
    public bool IsNotBusy => !IsBusy;
    public string LoadHeadlineText { get => _loadHeadline; set { _loadHeadline = value; R(nameof(LoadHeadlineText)); } }
    public string UsedText { get => _used; set { _used = value; R(nameof(UsedText)); } }
    public string CacheText { get => _cache; set { _cache = value; R(nameof(CacheText)); } }
    public string AvailableText { get => _avail; set { _avail = value; R(nameof(AvailableText)); } }
    public string CommitText { get => _commit; set { _commit = value; R(nameof(CommitText)); } }
    public string KernelText { get => _kernel; set { _kernel = value; R(nameof(KernelText)); } }
    public string ProcessCountText { get => _procCount; set { _procCount = value; R(nameof(ProcessCountText)); } }
    public string LastSummary { get => _lastSummary; set { _lastSummary = value; R(nameof(LastSummary)); R(nameof(HasLastSummary)); } }
    public bool HasLastSummary => !string.IsNullOrWhiteSpace(_lastSummary);
    public InfoBarSeverity LastSeverity { get => _lastSeverity; set { _lastSeverity = value; R(nameof(LastSeverity)); } }
    public string ThresholdLabel => $"{SettingsService.Instance.Data.AutoRamCleanThresholdPct}%";

    private void R(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public RamCleanerPage() => InitializeComponent();

    private void Page_Loaded(object sender, RoutedEventArgs e)
    {
        MotionHelper.PlayEntrance(this);
        _loading = true;
        try
        {
            var cfg = SettingsService.Instance.Data;
            AutoCleanSwitch.IsOn = cfg.AutoRamCleanEnabled;
            ThresholdSlider.Value = Math.Clamp(cfg.AutoRamCleanThresholdPct, 60, 95);
            R(nameof(ThresholdLabel));
        }
        finally { _loading = false; }

        RefreshMetrics();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _timer.Tick += (_, _) => RefreshMetrics();
        _timer.Start();
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        _timer?.Stop();
        _timer = null;
    }

    private void RefreshMetrics()
    {
        var snap = RamCleanerService.Instance.GetMemoryInfo();
        LoadHeadlineText = $"{snap.UsedPercent:F1}% Used ({snap.UsedPhysicalMb / 1024.0:F1} / {snap.TotalPhysicalMb / 1024.0:F1} GB)";
        UsedText = $"Active Used: {snap.UsedPhysicalMb:N0} MB";
        CacheText = $"System Cache: {snap.SystemCacheMb:N0} MB";
        AvailableText = $"Available: {snap.AvailablePhysicalMb:N0} MB";
        CommitText = $"Commit: {snap.CommitTotalMb / 1024.0:F1} / {snap.CommitLimitMb / 1024.0:F1} GB";
        KernelText = $"Kernel Paged/NonPaged: {snap.KernelPagedMb:N0} / {snap.KernelNonPagedMb:N0} MB";
        ProcessCountText = $"{snap.ProcessCount} processes | {snap.ThreadCount} threads";

        if (snap.TotalPhysicalMb > 0)
        {
            double cache = Math.Min(snap.SystemCacheMb, snap.UsedPhysicalMb);
            double active = Math.Max(0, snap.UsedPhysicalMb - cache);
            ColActive.Width = new GridLength(Math.Max(1, active), GridUnitType.Star);
            ColCache.Width = new GridLength(Math.Max(0, cache), GridUnitType.Star);
            ColFree.Width = new GridLength(Math.Max(1, snap.AvailablePhysicalMb), GridUnitType.Star);
        }

        if (!IsBusy)
        {
            TopProcesses.Clear();
            foreach (var p in RamCleanerService.Instance.GetTopProcesses(15))
                TopProcesses.Add(p);
        }
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => RefreshMetrics();

    private Task RunCleanAsync(bool workingSet, bool standby, bool modified, bool fileCache) =>
        RunCleanInternalAsync(workingSet, standby, modified, fileCache);

    private async Task RunCleanInternalAsync(bool workingSet, bool standby, bool modified, bool fileCache)
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var res = await RamCleanerService.Instance.CleanMemoryAsync(workingSet, standby, modified, fileCache);
            LastSeverity = res.Ok ? InfoBarSeverity.Success : InfoBarSeverity.Warning;
            LastSummary = res.Summary;
        }
        finally
        {
            IsBusy = false;
            RefreshMetrics();
        }
    }

    private async void QuickTrim_Click(object sender, RoutedEventArgs e)
        => await RunCleanAsync(true, false, false, false);

    private async void DeepPurge_Click(object sender, RoutedEventArgs e)
        => await RunCleanAsync(true, true, true, true);

    private async void RunCustomClean_Click(object sender, RoutedEventArgs e)
        => await RunCleanAsync(
            ChkWorkingSet.IsChecked == true,
            ChkStandby.IsChecked == true,
            ChkModified.IsChecked == true,
            ChkFileCache.IsChecked == true);

    private async void TrimRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not RamProcessItem item || IsBusy) return;
        IsBusy = true;
        try
        {
            var (ok, msg) = await RamCleanerService.Instance.TrimProcessAsync(item.Pid, item.Name);
            LastSeverity = ok ? InfoBarSeverity.Success : InfoBarSeverity.Warning;
            LastSummary = msg;
        }
        finally
        {
            IsBusy = false;
            RefreshMetrics();
        }
    }

    private void AutoClean_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || !IsLoaded || sender is not ToggleSwitch ts) return;
        SettingsService.Instance.Data.AutoRamCleanEnabled = ts.IsOn;
        SettingsService.Instance.Save();
        RamCleanerService.Instance.ReconfigureAutoCleanTimer();
    }

    private void Threshold_Changed(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_loading || !IsLoaded) return;
        SettingsService.Instance.Data.AutoRamCleanThresholdPct = (int)Math.Round(e.NewValue);
        SettingsService.Instance.Save();
        R(nameof(ThresholdLabel));
    }
}
