using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using Aether.Models;
using Aether.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Win32;

namespace Aether.Pages;

public sealed partial class StartupPage : Page, INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public SafetyPolicy Safety => SafetyPolicy.Instance;
    public ObservableCollection<StartupItem> Items { get; } = new();
    private List<StartupItem> _all = new();
    private string _summary = "Active: --";
    private bool _guard, _isLoading;

    public string SummaryText { get => _summary; set { _summary = value; R(nameof(SummaryText)); } }
    public bool IsLoading
    {
        get => _isLoading;
        set { _isLoading = value; R(nameof(IsLoading)); R(nameof(IsNotLoading)); R(nameof(IsEmpty)); }
    }
    public bool IsNotLoading => !IsLoading;
    public bool IsEmpty => !IsLoading && Items.Count == 0;
    public string EmptyMessage => _all.Count > 0 ? "No startup apps match your search." : "No startup entries found.";

    private void R(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));

    private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Run32Path = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedRunPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string ApprovedRun32Path = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32";
    private const string ApprovedFolderPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";

    public StartupPage() => InitializeComponent();

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        MotionHelper.PlayEntrance(this);
        await LoadAsync();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadAsync();
    private void FocusSearch_Invoked(Microsoft.UI.Xaml.Input.KeyboardAccelerator sender, Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        Search.Focus(FocusState.Programmatic);
        args.Handled = true;
    }

    private async Task LoadAsync()
    {
        if (IsLoading) return;
        IsLoading = true;
        try
        {
            _all = await Task.Run(Read);
            ApplyFilter();
        }
        finally { IsLoading = false; R(nameof(IsEmpty)); R(nameof(EmptyMessage)); }
    }

    private void ApplyFilter()
    {
        string q = Search.Text?.Trim() ?? "";
        var filtered = _all.Where(i => q.Length == 0 ||
            i.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            i.Publisher.Contains(q, StringComparison.OrdinalIgnoreCase));

        _guard = true;
        try
        {
            Items.Clear();
            foreach (var i in filtered) Items.Add(i);
        }
        finally { _guard = false; }

        UpdateSummary();
        R(nameof(IsEmpty));
        R(nameof(EmptyMessage));
    }

    private void UpdateSummary()
        => SummaryText = $"Active: {_all.Count(i => i.IsEnabled)} | Total: {_all.Count}";

    private void Search_TextChanged(AutoSuggestBox s, AutoSuggestBoxTextChangedEventArgs e)
    {
        if (IsLoaded) ApplyFilter();
    }

    private static List<StartupItem> Read()
    {
        var res = new List<StartupItem>();
        var regSources = new (RegistryKey Hive, string RunKey, string ApprovedKey, string Source)[]
        {
            (Registry.CurrentUser, RunPath, ApprovedRunPath, "HKCU"),
            (Registry.LocalMachine, RunPath, ApprovedRunPath, "HKLM"),
            (Registry.LocalMachine, Run32Path, ApprovedRun32Path, "HKLM32"),
        };

        foreach (var (hive, runPath, apprPath, src) in regSources)
        {
            using var run = hive.OpenSubKey(runPath);
            using var appr = hive.OpenSubKey(apprPath);
            if (run is null) continue;
            foreach (var name in run.GetValueNames())
            {
                if (string.IsNullOrEmpty(name)) continue;
                var cmd = run.GetValue(name)?.ToString() ?? "";
                bool enabled = !(appr?.GetValue(name) is byte[] b && b.Length > 0 && (b[0] & 1) == 1);
                res.Add(new StartupItem { Name = name, Command = cmd, Source = src, ApprovalSubKey = apprPath, Publisher = Publisher(cmd), IsEnabled = enabled });
            }
        }

        var folderSources = new (Environment.SpecialFolder Folder, RegistryKey Hive, string Source)[]
        {
            (Environment.SpecialFolder.Startup, Registry.CurrentUser, "Folder (User)"),
            (Environment.SpecialFolder.CommonStartup, Registry.LocalMachine, "Folder (All)"),
        };

        foreach (var (folder, hive, src) in folderSources)
        {
            try
            {
                string dir = Environment.GetFolderPath(folder);
                if (!Directory.Exists(dir)) continue;
                using var appr = hive.OpenSubKey(ApprovedFolderPath);
                foreach (var file in Directory.EnumerateFiles(dir))
                {
                    string fileName = Path.GetFileName(file);
                    if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    bool enabled = !(appr?.GetValue(fileName) is byte[] b && b.Length > 0 && (b[0] & 1) == 1);
                    res.Add(new StartupItem
                    {
                        Name = fileName, Command = file, Source = src,
                        ApprovalSubKey = ApprovedFolderPath, Publisher = Publisher(file), IsEnabled = enabled
                    });
                }
            }
            catch { }
        }

        return res.OrderBy(i => i.Name).ToList();
    }

    private static string Publisher(string cmd)
    {
        try
        {
            var path = cmd.StartsWith('"') ? cmd.Split('"')[1] : cmd.Split(' ')[0];
            var c = FileVersionInfo.GetVersionInfo(Environment.ExpandEnvironmentVariables(path)).CompanyName;
            return string.IsNullOrWhiteSpace(c) ? "Unknown" : c;
        }
        catch { return "Unknown"; }
    }

    private static (bool Ok, string Msg) WriteApproval(StartupItem item, bool enable)
    {
        try
        {
            RegistryKey hive = item.Source.StartsWith("HKCU", StringComparison.Ordinal) || item.Source == "Folder (User)"
                ? Registry.CurrentUser
                : Registry.LocalMachine;
            using var k = hive.CreateSubKey(item.ApprovalSubKey, true);
            var data = new byte[12];
            data[0] = enable ? (byte)2 : (byte)3;
            if (!enable)
                BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(data, 4);
            k.SetValue(item.Name, data, RegistryValueKind.Binary);
            return (true, "");
        }
        catch (UnauthorizedAccessException)
        {
            return (false, $"Needs Administrator rights to modify {item.Source} startup entries.");
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    private async void Toggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_guard || !IsLoaded || sender is not ToggleSwitch ts) return;
        var item = (ts.Tag as StartupItem) ?? (ts.DataContext as StartupItem);
        if (item is null || ts.IsOn == item.IsEnabled) return;
        bool want = ts.IsOn;
        bool prev = item.IsEnabled;

        if (!want && !SafetyPolicy.Instance.DryRun && !await UI.ConfirmAsync(XamlRoot,
            $"Disable startup app \"{item.Name}\"?",
            $"{item.Name} ({item.Source}) will not launch automatically at Windows sign-in.", "Disable Startup", destructive: false))
        {
            _guard = true; ts.IsOn = item.IsEnabled; _guard = false;
            return;
        }

        ts.IsEnabled = false;
        try
        {
            bool done = await SafetyPolicy.Instance.RunAsync($"{(want ? "Enable" : "Disable")} startup: {item.Name}",
                () => Task.FromResult(WriteApproval(item, want)));

            if (done && !SafetyPolicy.Instance.DryRun)
            {
                item.IsEnabled = want;
                UpdateSummary();
                RollbackService.Instance.Push($"Startup {item.Name}", () => Task.FromResult(WriteApproval(item, prev)));
            }
            else if (SafetyPolicy.Instance.DryRun || !done)
            {
                _guard = true; ts.IsOn = item.IsEnabled; _guard = false;
            }
        }
        finally { ts.IsEnabled = true; }
    }
}
