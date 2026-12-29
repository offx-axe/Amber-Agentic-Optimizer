using System.Collections.ObjectModel;
using Aether.Models;

namespace Aether.Services;

public sealed class ActivityLog : ObservableBase
{
    public static ActivityLog Instance { get; } = new();

    private bool _hasUnreadAlerts;
    public ObservableCollection<LogEntry> Recent { get; } = new();   // latest 4
    public ObservableCollection<LogEntry> Alerts { get; } = new();   // failures + thermal alerts
    public List<LogEntry> All { get; } = new();

    public bool HasUnreadAlerts
    {
        get => _hasUnreadAlerts;
        private set => Set(ref _hasUnreadAlerts, value);
    }

    public event Action? Changed;

    public void Add(string summary, bool ok, string details = "")
    {
        var e = new LogEntry(DateTime.Now.ToString("HH:mm:ss"), summary, ok, details);
        All.Insert(0, e);
        Recent.Insert(0, e);
        while (Recent.Count > 4) Recent.RemoveAt(Recent.Count - 1);
        if (!ok) AddAlertEntry(e);
        Changed?.Invoke();
    }

    public void AddThermalAlert(string component, double tempC, double thresholdC)
    {
        string msg = $"{component} temperature {tempC:0}°C exceeded {thresholdC:0}°C threshold";
        // Avoid flooding identical alerts within 30 seconds
        if (Alerts.Count > 0 && Alerts[0].Summary == msg &&
            TimeSpan.TryParse(Alerts[0].Time, out var t) &&
            Math.Abs((DateTime.Now.TimeOfDay - t).TotalSeconds) < 30)
            return;

        AddAlertEntry(new LogEntry(DateTime.Now.ToString("HH:mm:ss"), msg, false,
            $"Thermal threshold alert ({thresholdC:0}°C). Check airflow, fan curve, or reduce boost/power limits."));
    }

    private void AddAlertEntry(LogEntry e)
    {
        Alerts.Insert(0, e);
        while (Alerts.Count > 25) Alerts.RemoveAt(Alerts.Count - 1);
        HasUnreadAlerts = true;
    }

    public void MarkAlertsRead() => HasUnreadAlerts = false;
}
