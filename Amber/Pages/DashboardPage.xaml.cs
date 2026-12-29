using Aether.Models;
using Aether.Services;
using Aether.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Aether.Pages;

public sealed partial class DashboardPage : Page
{
    public DashboardViewModel ViewModel { get; } = new();

    public DashboardPage() => InitializeComponent();

    private void Page_Loaded(object sender, RoutedEventArgs e)
    {
        MotionHelper.PlayEntrance(this);
        MotionHelper.PlayStagger(TelemetryStrip, 45);
        ViewModel.Start();
    }

    public void ReplayTelemetryStagger() => MotionHelper.PlayStagger(TelemetryStrip, 45);

    private void Page_Unloaded(object sender, RoutedEventArgs e) => ViewModel.Stop();

    private void Configure_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string key) MainWindow.Instance?.NavigateTo(key);
    }

    private void QuickAction_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string key) MainWindow.Instance?.NavigateTo(key);
    }

    private void ScanWithAi_Click(object sender, RoutedEventArgs e) => MainWindow.Instance?.NavigateTo("agent");

    private async void Opt_Toggled(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsSyncing || sender is not ToggleSwitch ts) return;
        var item = (ts.Tag as OptimizationItem) ?? (ts.DataContext as OptimizationItem);
        if (item is null || ts.IsOn == item.IsEnabled) return;
        bool target = ts.IsOn;

        if (!SafetyPolicy.Instance.DryRun)
        {
            string action = target ? $"Enable \"{item.Title}\"" : $"Revert \"{item.Title}\"";
            if (!await UI.ConfirmAsync(XamlRoot, action, $"{action} on Windows right now?\n\n{item.Description}", target ? "Apply" : "Revert", destructive: false))
            {
                ts.IsOn = item.IsEnabled;
                return;
            }
        }

        ts.IsEnabled = false;
        ViewModel.IsBusy = true;
        try
        {
            bool ok = await ViewModel.ToggleOptimizationAsync(item, target);
            if (!ok && !SafetyPolicy.Instance.DryRun)
                ts.IsOn = item.IsEnabled;
        }
        finally
        {
            ViewModel.IsBusy = false;
            ts.IsEnabled = true;
        }
    }

    private async void ViewLogDetails_Click(object sender, RoutedEventArgs e)
    {
        var fe = sender as FrameworkElement;
        var entry = (fe?.Tag as LogEntry) ?? (fe?.DataContext as LogEntry);
        if (entry is null) return;
        string body = string.IsNullOrWhiteSpace(entry.Details) ? entry.Summary : entry.Details;
        var content = new ScrollViewer
        {
            MaxHeight = 320,
            Content = new TextBlock
            {
                Text = body,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
            }
        };
        await UI.ShowInfoDialogAsync(XamlRoot, $"{(entry.Succeeded ? "Action Succeeded" : "Action Failed")} — {entry.Time}", content);
    }

    private async void Notifications_Click(object sender, RoutedEventArgs e)
    {
        var alerts = ActivityLog.Instance.Alerts;
        string text = alerts.Count == 0
            ? "No thermal or action alerts recorded in this session."
            : string.Join("\n\n", alerts.Select(a => $"[{a.Time}] {a.Summary}"));

        ActivityLog.Instance.MarkAlertsRead();
        var content = new ScrollViewer
        {
            MaxHeight = 320,
            Content = new TextBlock
            {
                Text = text,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
            }
        };
        await UI.ShowInfoDialogAsync(XamlRoot, "Notifications & Alerts", content);
    }
}
