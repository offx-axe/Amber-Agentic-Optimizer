using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using Aether.Models;
using Aether.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Aether.Pages;

public sealed partial class RestorePointsPage : Page, INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public RollbackService Rollback => RollbackService.Instance;
    public ObservableCollection<RestoreItem> Items { get; } = new();
    private string _errTitle = "", _errDetail = "", _dTitle = "Select a restore point", _dBody = "";
    private bool _hasError, _isBusy;

    public bool HasError { get => _hasError; set { _hasError = value; R(nameof(HasError)); R(nameof(EmptyText)); } }
    public string ErrorTitle { get => _errTitle; set { _errTitle = value; R(nameof(ErrorTitle)); } }
    public string ErrorDetail { get => _errDetail; set { _errDetail = value; R(nameof(ErrorDetail)); } }
    public string DetailTitle { get => _dTitle; set { _dTitle = value; R(nameof(DetailTitle)); } }
    public string DetailBody { get => _dBody; set { _dBody = value; R(nameof(DetailBody)); } }
    public bool IsBusy
    {
        get => _isBusy;
        set { _isBusy = value; R(nameof(IsBusy)); R(nameof(IsNotBusy)); R(nameof(IsEmpty)); R(nameof(CanRollbackNow)); }
    }
    public bool IsNotBusy => !IsBusy;
    public bool IsEmpty => !IsBusy && Items.Count == 0;
    public bool CanRollbackNow => IsNotBusy && Rollback.CanRollback;
    public string EmptyText => HasError ? "Could not load restore points." : "No restore points found. System Protection may be off.";
    private void R(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));

    public RestorePointsPage()
    {
        InitializeComponent();
        Rollback.PropertyChanged += OnRollbackChanged;
    }

    private void OnRollbackChanged(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(RollbackService.CanRollback) or nameof(RollbackService.Count))
            DispatcherQueue.TryEnqueue(() => R(nameof(CanRollbackNow)));
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e) { MotionHelper.PlayEntrance(this); await LoadAsync(); }
    private void Page_Unloaded(object sender, RoutedEventArgs e) => Rollback.PropertyChanged -= OnRollbackChanged;
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadAsync();

    private async Task LoadAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        HasError = false;
        Items.Clear();
        try
        {
            var (code, o, err) = await ProcessRunner.PowerShellAsync("Get-ComputerRestorePoint | Select-Object Description,SequenceNumber,RestorePointType,CreationTime | ConvertTo-Json -Compress");
            if (code != 0) throw new InvalidOperationException(string.IsNullOrWhiteSpace(err) ? "PowerShell exited with " + code : err);
            if (!string.IsNullOrWhiteSpace(o))
            {
                using var doc = JsonDocument.Parse(o);
                var els = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().ToList() : new List<JsonElement> { doc.RootElement };
                foreach (var el in els.OrderByDescending(x => x.GetProperty("SequenceNumber").GetInt32()))
                {
                    string raw = el.GetProperty("CreationTime").GetString() ?? "";
                    string when = DateTime.TryParseExact(raw.Length >= 14 ? raw[..14] : raw, "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt) ? dt.ToString("yyyy-MM-dd HH:mm") : raw;
                    Items.Add(new RestoreItem(el.GetProperty("Description").GetString() ?? "(no description)", when, "OS Restore Point", el.GetProperty("SequenceNumber").GetInt32().ToString()));
                }
            }
        }
        catch (Exception ex)
        {
            HasError = true; ErrorTitle = "Could not read restore points. Try again as Administrator."; ErrorDetail = ex.Message;
        }
        finally
        {
            IsBusy = false;
            R(nameof(IsEmpty));
            R(nameof(EmptyText));
        }
    }

    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (List.SelectedItem is RestoreItem r)
        {
            DetailTitle = r.Description;
            DetailBody = $"Type: {r.Kind}\nCreated: {r.Time}\nSequence: {r.Sequence}";
        }
    }

    private async void Create_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy) return;
        if (!SafetyPolicy.Instance.DryRun && !await UI.ConfirmAsync(XamlRoot, "Create Windows Restore Point?",
            "Runs Checkpoint-Computer on C: (requires Administrator rights and System Protection enabled). This may take 15-60 seconds.",
            "Create Point", destructive: false))
            return;

        IsBusy = true;
        string errCaptured = "";
        bool ok = false;
        try
        {
            ok = await SafetyPolicy.Instance.RunAsync("Create restore point", async () =>
            {
                var (code, _, err) = await ProcessRunner.PowerShellAsync("Checkpoint-Computer -Description 'Amber manual restore point' -RestorePointType MODIFY_SETTINGS", 120000);
                errCaptured = err.Trim();
                return (code == 0, code == 0 ? "System restore point created." : "Needs Administrator rights and System Protection on. " + errCaptured.Split('\n')[0]);
            });
            if (!ok && !SafetyPolicy.Instance.DryRun)
            {
                HasError = true;
                ErrorTitle = "Could not create restore point.";
                ErrorDetail = string.IsNullOrWhiteSpace(errCaptured) ? "Requires Administrator rights and System Protection enabled on C:." : errCaptured;
            }
        }
        finally { IsBusy = false; }

        if (ok && !SafetyPolicy.Instance.DryRun)
            await LoadAsync();
    }

    private async void RollbackSession_Click(object sender, RoutedEventArgs e)
    {
        if (!await UI.ConfirmAsync(XamlRoot, "Rollback session changes?",
            $"Undo {Rollback.Count} reversible modification(s) recorded during this session?", "Rollback All"))
            return;
        IsBusy = true;
        try
        {
            var (_, _, summary) = await RollbackService.Instance.RollbackAllAsync();
            SafetyPolicy.Instance.PostStatus(summary);
        }
        finally { IsBusy = false; }
    }

    private void OpenRestore_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("rstrui.exe") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            SafetyPolicy.Instance.PostStatus("Could not launch System Restore (rstrui.exe): " + ex.Message, isError: true);
        }
    }
}
