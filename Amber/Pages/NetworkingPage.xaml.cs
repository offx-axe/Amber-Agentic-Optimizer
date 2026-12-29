using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net.NetworkInformation;
using Aether.Models;
using Aether.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace Aether.Pages;

public sealed partial class NetworkingPage : Page, INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public SafetyPolicy Safety => SafetyPolicy.Instance;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Queue<double?> _samples = new();
    private bool _busy, _toggleGuard, _benchmarking;
    private string _stats = "-- ms avg · -- ms jitter · -- loss";
    private string _chartMax = "-- ms";
    private Brush _statsBrush = (Brush)Application.Current.Resources["TextSecondaryBrush"];

    public string StatsText { get => _stats; set { _stats = value; R(nameof(StatsText)); } }
    public string ChartMaxText { get => _chartMax; set { _chartMax = value; R(nameof(ChartMaxText)); } }
    public Brush StatsBrush { get => _statsBrush; set { _statsBrush = value; R(nameof(StatsBrush)); } }
    public bool IsBenchmarking { get => _benchmarking; set { _benchmarking = value; R(nameof(IsBenchmarking)); R(nameof(IsNotBenchmarking)); } }
    public bool IsNotBenchmarking => !IsBenchmarking;
    private void R(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));

    private static readonly Dictionary<string, string[]> Servers = new()
    {
        ["Cloudflare"] = new[] { "1.1.1.1", "1.0.0.1" },
        ["Google"] = new[] { "8.8.8.8", "8.8.4.4" },
        ["Quad9"] = new[] { "9.9.9.9", "149.112.112.112" },
    };
    public ObservableCollection<DnsEntry> Dns { get; } = new();

    public NetworkingPage()
    {
        InitializeComponent();
        foreach (var (n, ips) in Servers) Dns.Add(new DnsEntry { Name = n, Ip = $"{ips[0]} / {ips[1]}" });
        _timer.Tick += async (_, _) => await TickAsync();
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        MotionHelper.PlayEntrance(this);
        _timer.Start();
        await Task.WhenAll(BenchmarkAsync(), LoadTweakStateAsync());
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e) => _timer.Stop();

    private async Task LoadTweakStateAsync()
    {
        var state = await NetworkControlService.ReadStateAsync();
        _toggleGuard = true;
        try
        {
            NagleSwitch.IsOn = state.NagleDisabled;
            InterruptSwitch.IsOn = state.InterruptModDisabled;
            DnsCacheSwitch.IsOn = state.DnsCacheTuned;
            QosSwitch.IsOn = state.QosGamingEnabled;
            QosReserveSwitch.IsOn = state.QosReserveRemoved;
            LowLatencySwitch.IsOn = state.LowLatencyProfileEnabled;
            SmbSwitch.IsOn = state.SmbUnthrottled;
            TcpRscSwitch.IsOn = state.TcpRscOptimized;
            NicPowerSwitch.IsOn = state.NicPowerSavingDisabled;
        }
        finally { _toggleGuard = false; }
    }

    private static async Task<double?> PingAsync(string host)
    {
        try { using var p = new Ping(); var r = await p.SendPingAsync(host, 1000); return r.Status == IPStatus.Success ? r.RoundtripTime : null; }
        catch { return null; }
    }

    private readonly List<double> _chartValues = new();
    private double _chartMaxMs = 20;

    private async Task TickAsync()
    {
        if (_busy) return; _busy = true;
        try
        {
            _samples.Enqueue(await PingAsync("1.1.1.1")); while (_samples.Count > 60) _samples.Dequeue();
            var ok = _samples.Where(s => s.HasValue).Select(s => s!.Value).ToList();
            _chartValues.Clear();
            if (ok.Count > 0)
            {
                double avg = ok.Average(), jit = ok.Count > 1 ? ok.Zip(ok.Skip(1), (a, b) => Math.Abs(b - a)).Average() : 0;
                double loss = 100.0 * (_samples.Count - ok.Count) / _samples.Count;
                StatsText = $"{avg:0} ms avg · {jit:0.0} ms jitter · {loss:0.0}% loss";
                StatsBrush = (Brush)Application.Current.Resources[loss == 0 ? "StatusSuccessBrush" : loss < 10 ? "StatusWarningBrush" : "StatusErrorBrush"];

                _chartMaxMs = Math.Max(ok.Max() * 1.15, 20);
                ChartMaxText = $"{_chartMaxMs:0} ms";
                double lastValid = avg;
                foreach (var s in _samples)
                {
                    if (s.HasValue) lastValid = s.Value;
                    _chartValues.Add(lastValid);
                }
                RenderChart();
            }
            else
            {
                StatsText = "No replies · 100% loss";
                StatsBrush = (Brush)Application.Current.Resources["StatusErrorBrush"];
                ChartMaxText = "-- ms";
                RenderChart();
            }
        }
        finally { _busy = false; }
    }

    private void RenderChart() => UI.UpdateAreaChart(ChartHost, Chart, ChartFill, _chartValues, _chartMaxMs);
    private void ChartHost_SizeChanged(object sender, SizeChangedEventArgs e) => RenderChart();

    private async Task BenchmarkAsync()
    {
        if (IsBenchmarking) return;
        IsBenchmarking = true;
        try
        {
            foreach (var d in Dns) d.Latency = "...";
            foreach (var d in Dns)
            {
                var ms = await PingAsync(Servers[d.Name][0]);
                d.Latency = ms is double v ? $"{v:0} ms" : "no reply";
            }
        }
        finally { IsBenchmarking = false; }
    }

    private async void Retest_Click(object sender, RoutedEventArgs e) => await BenchmarkAsync();

    private async void ApplyDns_Click(object sender, RoutedEventArgs e)
    {
        var fe = sender as FrameworkElement;
        var d = (fe?.Tag as DnsEntry) ?? (fe?.DataContext as DnsEntry);
        if (d is null) return;
        var ips = Servers[d.Name];
        if (!SafetyPolicy.Instance.DryRun && !await UI.ConfirmAsync(XamlRoot, $"Switch DNS to {d.Name}?",
            $"Set primary/secondary DNS ({ips[0]} / {ips[1]}) on active network adapters.", "Apply DNS", destructive: false))
            return;
        await SafetyPolicy.Instance.RunAsync($"Set DNS to {d.Name} ({ips[0]})",
            () => NetworkControlService.SetDnsServersAsync(d.Name, ips));
    }

    private async void ResetDns_Click(object sender, RoutedEventArgs e)
    {
        if (!SafetyPolicy.Instance.DryRun && !await UI.ConfirmAsync(XamlRoot, "Reset DNS to DHCP?",
            "Clear custom static DNS servers on active adapters and obtain DNS automatically from your router.", "Reset to DHCP", destructive: false))
            return;
        await SafetyPolicy.Instance.RunAsync("Reset DNS to DHCP", NetworkControlService.ResetDnsToDhcpAsync);
    }

    private async void FlushDns_Click(object sender, RoutedEventArgs e)
    {
        await SafetyPolicy.Instance.RunAsync("Flush DNS resolver cache", async () =>
        {
            var (code, o, err) = await ProcessRunner.RunAsync("ipconfig", "/flushdns");
            return (code == 0, code == 0 ? "DNS resolver cache flushed." : (err + o).Trim());
        });
    }

    private async void Tweak_Toggled(object sender, RoutedEventArgs e)
    {
        if (_toggleGuard || !IsLoaded || sender is not ToggleSwitch ts || ts.Tag is not string key) return;
        bool on = ts.IsOn;
        bool ok = key switch
        {
            "nagle" => await SafetyPolicy.Instance.RunAsync($"{(on ? "Disable" : "Enable")} Nagle's Algorithm",
                () => NetworkControlService.SetNagleDisabledAsync(on)),
            "interrupt" => await SafetyPolicy.Instance.RunAsync($"{(on ? "Disable" : "Enable")} Interrupt Moderation",
                () => NetworkControlService.SetInterruptModerationAsync(on)),
            "dnscache" => await SafetyPolicy.Instance.RunAsync($"{(on ? "Enable" : "Reset")} DNS Cache Tuning",
                () => NetworkControlService.SetDnsCacheTuningAsync(on)),
            "qos" => await SafetyPolicy.Instance.RunAsync($"{(on ? "Enable" : "Reset")} QoS Gaming Priority",
                () => NetworkControlService.SetQosGamingPriorityAsync(on)),
            "qos_bw" => await SafetyPolicy.Instance.RunAsync($"{(on ? "Remove" : "Restore")} QoS 20% Bandwidth Reserve",
                () => NetworkControlService.SetQosReserveRemovedAsync(on)),
            "low_latency" => await SafetyPolicy.Instance.RunAsync($"{(on ? "Enable" : "Remove")} MMCSS Low Latency Profile",
                () => NetworkControlService.SetLowLatencyProfileAsync(on)),
            "smb_throttle" => await SafetyPolicy.Instance.RunAsync($"{(on ? "Disable" : "Restore")} SMB Bandwidth Throttling",
                () => NetworkControlService.SetSmbUnthrottledAsync(on)),
            "tcp_rsc" => await SafetyPolicy.Instance.RunAsync($"{(on ? "Optimize" : "Restore")} TCP Stack & Disable RSC",
                () => NetworkControlService.SetTcpRscLowLatencyAsync(on)),
            "nic_eee" => await SafetyPolicy.Instance.RunAsync($"{(on ? "Disable" : "Restore")} NIC Energy Saving & Flow Control",
                () => NetworkControlService.SetNicPowerSavingDisabledAsync(on)),
            _ => false,
        };
        if (!SafetyPolicy.Instance.DryRun && !ok)
        {
            _toggleGuard = true;
            ts.IsOn = !on;
            _toggleGuard = false;
        }
    }
}
