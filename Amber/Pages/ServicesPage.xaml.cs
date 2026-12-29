using System.Collections.ObjectModel;
using System.ComponentModel;
using System.ServiceProcess;
using Aether.Models;
using Aether.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Aether.Pages;

public sealed partial class ServicesPage : Page, INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public SafetyPolicy Safety => SafetyPolicy.Instance;
    public ObservableCollection<ServiceItem> Items { get; } = new();
    private List<ServiceItem> _all = new();
    private ServiceItem? _selected;
    private bool _isBusy;

    private static readonly Dictionary<string, string> Curated = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SysMain"] = "Superfetch/prefetch. Helps HDDs; on an SSD it is usually safe to set to Manual.",
        ["DiagTrack"] = "Connected User Experiences and Telemetry. Sends diagnostic data to Microsoft. Safe to set to Manual for most people.",
        ["WSearch"] = "Windows Search indexer. Disabling makes file search slower and can affect Outlook search.",
        ["Spooler"] = "Print Spooler. Stop it only if you never print. Printing and PDF printers need it.",
        ["MapsBroker"] = "Downloaded Maps Manager. Only needed for offline maps.",
        ["Fax"] = "Fax service. Almost never needed.",
        ["XblAuthManager"] = "Xbox Live Auth Manager. Needed for Xbox app and some Microsoft Store games.",
        ["XblGameSave"] = "Xbox Live Game Save. Needed for cloud saves in some Microsoft Store games.",
        ["RetailDemo"] = "Retail Demo Service. Only used on store demo PCs.",
        ["WerSvc"] = "Windows Error Reporting. Disabling stops crash reports being sent.",
        ["RemoteRegistry"] = "Allows remote users to modify registry settings. Safe to keep Disabled on personal PCs.",
        ["bthserv"] = "Bluetooth Support Service. Safe to set to Manual if you never use Bluetooth devices.",
        ["BTAGService"] = "Bluetooth Audio Gateway Service. Safe to set to Manual if you do not use Bluetooth headsets.",
        ["PrintNotify"] = "Printer Extensions and Notifications. Safe to set to Manual when not printing.",
        ["XboxNetApiSvc"] = "Xbox Live Networking Service. Required only for Xbox Live multiplayer and achievements.",
        ["XboxGipSvc"] = "Xbox Accessory Management Service. Needed only when using Xbox wireless/wired accessories.",
        ["fhsvc"] = "File History Service. Safe to set to Manual if Windows File History backups are unused.",
        ["WMPNetworkSvc"] = "Windows Media Player Network Sharing Service. Safe to Disable unless streaming media via WMP.",
        ["icssvc"] = "Windows Mobile Hotspot Service. Safe to set to Manual if hotspot sharing is unused.",
        ["lfsvc"] = "Geolocation Service. Safe to set to Manual if location features are not needed.",
        ["WpcMonSvc"] = "Parental Controls. Safe to set to Manual on personal single-user PCs.",
        ["diagnosticshub.standardcollector.service"] = "Diagnostics Hub Standard Collector. Safe to set to Manual when not profiling.",
        ["Wecsvc"] = "Windows Event Collector. Safe to keep Manual unless forwarding remote event logs.",
        ["GraphicsPerfSvc"] = "Graphics Performance Monitor Service. Optional telemetry monitor.",
        ["TabletInputService"] = "Touch Keyboard and Handwriting Panel Service. Safe to set to Manual on desktop PCs.",
        ["wisvc"] = "Windows Insider Service. Safe to keep Manual unless enrolled in Windows Insider.",
    };

    public ServicesPage() => InitializeComponent();
    private void R(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));

    public ServiceItem? Selected
    {
        get => _selected;
        set
        {
            _selected = value;
            R(nameof(Selected)); R(nameof(HasSelection)); R(nameof(CanAct));
            R(nameof(CanStartSelected)); R(nameof(CanStopSelected));
            R(nameof(CanStopText)); R(nameof(ProtectedText));
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            _isBusy = value;
            R(nameof(IsBusy)); R(nameof(IsNotBusy));
            R(nameof(CanAct)); R(nameof(CanStartSelected)); R(nameof(CanStopSelected));
            R(nameof(IsListEmpty));
        }
    }
    public bool IsNotBusy => !IsBusy;
    public bool HasSelection => _selected is not null;
    public bool CanAct => IsNotBusy && _selected is { IsProtected: false };
    public bool CanStartSelected => IsNotBusy && _selected is { CanStart: true };
    public bool CanStopSelected => IsNotBusy && _selected is { CanStopNow: true };
    public bool IsListEmpty => !IsBusy && Items.Count == 0;
    public string CountLabel => $"{Items.Count} shown";
    public string CanStopText => _selected is null ? "--" : _selected.CanStop ? "Yes" : "No";
    public string ProtectedText => _selected is null ? "--" : _selected.IsProtected ? "Yes (anticheat)" : "No";

    private async void Page_Loaded(object sender, RoutedEventArgs e) { MotionHelper.PlayEntrance(this); await LoadAsync(); }
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadAsync();
    private void FocusSearch_Invoked(Microsoft.UI.Xaml.Input.KeyboardAccelerator sender, Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        Search.Focus(FocusState.Programmatic);
        args.Handled = true;
    }

    private async Task LoadAsync()
    {
        if (IsBusy) return;
        string? prevName = Selected?.Name;
        IsBusy = true;
        try
        {
            _all = await Task.Run(() =>
            {
                var list = new List<ServiceItem>();
                foreach (var s in ServiceController.GetServices())
                {
                    try
                    {
                        string deps = string.Join("\n", s.ServicesDependedOn.Select(d => "needs: " + d.ServiceName).Concat(s.DependentServices.Select(d => "required by: " + d.ServiceName)));
                        string startType = s.StartType.ToString();
                        string orig = SettingsService.Instance.GetOriginalServiceStartType(s.ServiceName) ?? startType;
                        list.Add(new ServiceItem
                        {
                            Name = s.ServiceName, Display = s.DisplayName, IsRunning = s.Status == ServiceControllerStatus.Running,
                            StartType = startType, OriginalStartType = orig, ServiceType = s.ServiceType.ToString(), CanStop = s.CanStop,
                            IsProtected = SafetyPolicy.IsProtectedService(s.ServiceName),
                            Dependencies = string.IsNullOrEmpty(deps) ? "None" : deps,
                            Guidance = SafetyPolicy.IsProtectedService(s.ServiceName)
                                ? "Anticheat component. Amber will not stop, disable or modify it. Changing it can break games or get your account flagged."
                                : Curated.TryGetValue(s.ServiceName, out var g) ? g : "No built-in guidance for this service. Research it before changing it, or ask the AI agent.",
                        });
                    }
                    catch { }
                    finally { s.Dispose(); }
                }
                return list.OrderBy(i => i.Display).ToList();
            });
            ApplyFilter(prevName);
        }
        finally { IsBusy = false; }
    }

    private void ApplyFilter(string? reselectName = null)
    {
        string q = Search.Text?.Trim() ?? "";
        bool curatedOnly = FilterCombo.SelectedIndex == 0;
        int statusMode = StateCombo?.SelectedIndex ?? 0; // 0 Any, 1 Running, 2 Stopped

        var shown = _all.Where(i => (!curatedOnly || Curated.ContainsKey(i.Name)) &&
                                    (statusMode == 0 || (statusMode == 1 && i.IsRunning) || (statusMode == 2 && !i.IsRunning)) &&
                                    (q.Length == 0 || i.Display.Contains(q, StringComparison.OrdinalIgnoreCase) || i.Name.Contains(q, StringComparison.OrdinalIgnoreCase)));
        Items.Clear();
        foreach (var i in shown) Items.Add(i);

        R(nameof(CountLabel));
        R(nameof(IsListEmpty));

        if (!string.IsNullOrEmpty(reselectName))
        {
            var match = Items.FirstOrDefault(i => string.Equals(i.Name, reselectName, StringComparison.OrdinalIgnoreCase));
            if (match is not null) List.SelectedItem = match;
        }
    }

    private void Search_TextChanged(AutoSuggestBox s, AutoSuggestBoxTextChangedEventArgs e) { if (IsLoaded) ApplyFilter(); }
    private void Filter_Changed(object sender, SelectionChangedEventArgs e) { if (IsLoaded) ApplyFilter(); }
    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e) => Selected = List.SelectedItem as ServiceItem;

    private static string ScArg(string startType) => startType switch { "Automatic" => "auto", "Disabled" => "disabled", _ => "demand" };

    private async Task Act(string label, string args, string? undoCommand = null)
    {
        if (Selected is not { IsProtected: false } s) return;
        IsBusy = true;
        try
        {
            SettingsService.Instance.RecordOriginalServiceStartTypeIfMissing(s.Name, s.StartType);
            bool ok = await SafetyPolicy.Instance.RunAsync($"{label}: {s.Display}", async () =>
            {
                var (code, o, err) = await ProcessRunner.RunAsync("sc.exe", args.Replace("{n}", s.Name));
                return (code == 0, code == 0 ? "" : (err + o).Trim().Split('\n')[0]);
            });
            if (ok && !SafetyPolicy.Instance.DryRun && !string.IsNullOrEmpty(undoCommand))
            {
                string svcName = s.Name;
                string disp = s.Display;
                RollbackService.Instance.Push($"{disp} ({label})", async () =>
                {
                    var (rc, o, err) = await ProcessRunner.RunAsync("sc.exe", undoCommand.Replace("{n}", svcName));
                    return (rc == 0, rc == 0 ? "" : (err + o).Trim().Split('\n')[0]);
                });
            }
        }
        finally { IsBusy = false; }
        if (!SafetyPolicy.Instance.DryRun) await LoadAsync();
    }

    private async void Start_Click(object sender, RoutedEventArgs e)
        => await Act("Start service", "start {n}", "stop {n}");

    private async void Stop_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } s) return;
        if (!SafetyPolicy.Instance.DryRun && !await UI.ConfirmAsync(XamlRoot, $"Stop \"{s.Display}\"?",
            $"Running sc.exe stop {s.Name} may interrupt features or dependent Windows services.", "Stop Service"))
            return;
        await Act("Stop service", "stop {n}", "start {n}");
    }

    private async void Manual_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is { } s)
            await Act("Set to Manual", "config {n} start= demand", $"config {{n}} start= {ScArg(s.StartType)}");
    }

    private async void Disable_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } s) return;
        if (!SafetyPolicy.Instance.DryRun && !await UI.ConfirmAsync(XamlRoot, $"Disable \"{s.Display}\"?",
            $"Setting {s.Name} start type to Disabled prevents Windows and apps from starting it automatically.", "Disable Service"))
            return;
        await Act("Disable service", "config {n} start= disabled", $"config {{n}} start= {ScArg(s.StartType)}");
    }

    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } s) return;
        string orig = SettingsService.Instance.GetOriginalServiceStartType(s.Name) ?? s.OriginalStartType;
        await Act($"Restore start type ({orig})", $"config {{n}} start= {ScArg(orig)}");
    }
}
