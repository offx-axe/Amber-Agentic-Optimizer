using System.ComponentModel;
using Aether.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Aether.Pages;

public sealed partial class SystemInputPage : Page, INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public SafetyPolicy Safety => SafetyPolicy.Instance;

    private bool _syncing;
    private int _dpiPct = 100;
    private double _ramGb;
    private bool _trimEnabled = true;

    public string DpiBadgeText => $"{_dpiPct}% DPI";
    public string RamBadgeText => _ramGb > 0 ? $"{_ramGb:0.0} GB RAM" : "RAM --";
    public bool NeedsTrimFix => !_trimEnabled;
    public string TrimBadgeText => _trimEnabled ? "ACTIVE" : "DISABLED";
    public Brush TrimBadgeFg => (Brush)Application.Current.Resources[_trimEnabled ? "StatusSuccessBrush" : "StatusWarningBrush"];
    public Brush TrimBadgeBg => (Brush)Application.Current.Resources[_trimEnabled ? "StatusSuccessTintBrush" : "StatusWarningTintBrush"];

    public SystemInputPage() => InitializeComponent();

    private void R(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        MotionHelper.PlayEntrance(this);
        await LoadStateAsync();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadStateAsync();
    private void AskAi_Click(object sender, RoutedEventArgs e) => MainWindow.Instance?.NavigateTo("agent");

    private async Task LoadStateAsync()
    {
        var s = await Task.Run(() => SystemTweaksService.ReadStateAsync());
        _syncing = true;
        try
        {
            _dpiPct = s.DisplayDpiScalePercent;
            _ramGb = s.TotalRamGb;
            _trimEnabled = s.TrimEnabled;
            R(nameof(DpiBadgeText));
            R(nameof(RamBadgeText));
            R(nameof(NeedsTrimFix));
            R(nameof(TrimBadgeText));
            R(nameof(TrimBadgeFg));
            R(nameof(TrimBadgeBg));

            MarkCSwitch.IsOn = s.MarkCApplied;
            KeyboardSwitch.IsOn = s.KeyboardTuned;
            DesktopSwitch.IsOn = s.DesktopResponsive;
            GameDvrSwitch.IsOn = s.GameDvrDisabled;
            FsoSwitch.IsOn = s.GlobalFsoDisabled;
            Ntfs83Switch.IsOn = s.Ntfs8dot3Disabled;
            PagingExecSwitch.IsOn = s.PagingExecutiveDisabled;
            MemCompSwitch.IsOn = s.MemoryCompressionDisabled ?? false;
            MemCompSwitch.IsEnabled = s.MemoryCompressionDisabled.HasValue;

            HagsSwitch.IsOn = s.HagsEnabled;
            GameModeSwitch.IsOn = s.GameModeEnabled;
            WindowedOptSwitch.IsOn = s.WindowedOptEnabled;
            MpoSwitch.IsOn = s.MpoDisabled;
            HvciSwitch.IsOn = s.HvciDisabled;
            TelemetrySwitch.IsOn = s.TelemetryDisabled;
            SearchBloatSwitch.IsOn = s.SearchBloatDisabled;
            NvTelemetrySwitch.IsOn = s.NvidiaTelemetryDisabled ?? false;
            NvTelemetrySwitch.IsEnabled = s.NvidiaTelemetryDisabled.HasValue;
        }
        finally { _syncing = false; }
    }

    private async void Tweak_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncing || !IsLoaded || sender is not ToggleSwitch ts || ts.Tag is not string tag) return;
        bool on = ts.IsOn;

        if (on && !SafetyPolicy.Instance.DryRun)
        {
            if (tag == "fso" && !await UI.ConfirmAsync(XamlRoot, "Disable Fullscreen Optimizations Globally?",
                "Preferring legacy exclusive fullscreen across Windows can disable AutoHDR or independent flip in DX12 titles. Continue?",
                "Disable FSO Globally", destructive: false))
            { RevertToggle(ts, on); return; }

            if (tag == "pagingexec" && _ramGb > 0 && _ramGb < 14.5 && !await UI.ConfirmAsync(XamlRoot,
                $"Enable DisablePagingExecutive on {_ramGb:0.0} GB RAM?",
                "Keeping kernel drivers non-pageable works best on 16 GB+ systems. On lower-RAM PCs it reduces memory headroom.",
                "Apply Anyway", destructive: false))
            { RevertToggle(ts, on); return; }

            if (tag == "memcomp" && !await UI.ConfirmAsync(XamlRoot,
                "Disable Windows Memory Compression?",
                $"Memory compression reduces physical RAM pressure ({_ramGb:0.0} GB detected). Disabling it avoids CPU compression overhead but increases memory usage.",
                "Disable Compression", destructive: false))
            { RevertToggle(ts, on); return; }

            if (tag == "hvci" && !await UI.ConfirmAsync(XamlRoot,
                "Disable Memory Integrity (HVCI)?",
                "Turning off Hypervisor-Protected Code Integrity reclaims 3-10% CPU gaming FPS on many systems, but reduces Core Isolation kernel defense and requires a reboot. Continue?",
                "Disable HVCI", destructive: true))
            { RevertToggle(ts, on); return; }
        }

        bool ok = tag switch
        {
            "markc" => await SafetyPolicy.Instance.RunAsync($"{(on ? "Apply" : "Restore")} MarkC 1:1 Pointer Fix",
                () => SystemTweaksService.SetMarkC1To1Async(on)),
            "keyboard" => await SafetyPolicy.Instance.RunAsync($"{(on ? "Tune" : "Restore")} Keyboard Repeat Response",
                () => SystemTweaksService.SetKeyboardResponseAsync(on)),
            "desktop" => await SafetyPolicy.Instance.RunAsync($"{(on ? "Tune" : "Restore")} Desktop UI Responsiveness",
                () => SystemTweaksService.SetDesktopResponsiveAsync(on)),
            "gamedvr" => await SafetyPolicy.Instance.RunAsync($"{(on ? "Disable" : "Restore")} GameDVR Background Capture",
                () => SystemTweaksService.SetGameDvrDisabledAsync(on)),
            "fso" => await SafetyPolicy.Instance.RunAsync($"{(on ? "Disable" : "Restore")} Global Fullscreen Optimizations",
                () => SystemTweaksService.SetGlobalFsoDisabledAsync(on)),
            "ntfs83" => await SafetyPolicy.Instance.RunAsync($"{(on ? "Disable" : "Restore")} NTFS 8.3 Short Names",
                () => SystemTweaksService.SetNtfs8dot3DisabledAsync(on)),
            "pagingexec" => await SafetyPolicy.Instance.RunAsync($"{(on ? "Enable" : "Disable")} DisablePagingExecutive",
                () => SystemTweaksService.SetPagingExecutiveDisabledAsync(on)),
            "memcomp" => await SafetyPolicy.Instance.RunAsync($"{(on ? "Disable" : "Enable")} Windows Memory Compression",
                () => SystemTweaksService.SetMemoryCompressionDisabledAsync(on)),
            "hags" => await SafetyPolicy.Instance.RunAsync($"{(on ? "Enable" : "Disable")} Hardware GPU Scheduling (HAGS)",
                () => SystemTweaksService.SetHagsEnabledAsync(on)),
            "gamemode" => await SafetyPolicy.Instance.RunAsync($"{(on ? "Enable" : "Disable")} Windows Game Mode",
                () => SystemTweaksService.SetGameModeEnabledAsync(on)),
            "windowed" => await SafetyPolicy.Instance.RunAsync($"{(on ? "Enable" : "Disable")} Windowed-Game Optimizations",
                () => SystemTweaksService.SetWindowedOptEnabledAsync(on)),
            "mpo" => await SafetyPolicy.Instance.RunAsync($"{(on ? "Disable" : "Restore")} Multi-Plane Overlay (MPO)",
                () => SystemTweaksService.SetMpoDisabledAsync(on)),
            "hvci" => await SafetyPolicy.Instance.RunAsync($"{(on ? "Disable" : "Enable")} Memory Integrity (HVCI)",
                () => SystemTweaksService.SetHvciDisabledAsync(on)),
            "telemetry" => await SafetyPolicy.Instance.RunAsync($"{(on ? "Disable" : "Restore")} Windows Telemetry & DiagTrack",
                () => SystemTweaksService.SetTelemetryDisabledAsync(on)),
            "search" => await SafetyPolicy.Instance.RunAsync($"{(on ? "Disable" : "Restore")} Start Web Search & Copilot",
                () => SystemTweaksService.SetSearchBloatDisabledAsync(on)),
            "nv_telemetry" => await SafetyPolicy.Instance.RunAsync($"{(on ? "Disable" : "Restore")} NVIDIA Telemetry",
                () => SystemTweaksService.SetNvidiaTelemetryDisabledAsync(on)),
            _ => false,
        };

        if (!ok && !SafetyPolicy.Instance.DryRun) RevertToggle(ts, on);
    }

    private void RevertToggle(ToggleSwitch ts, bool attemptedValue)
    {
        _syncing = true;
        ts.IsOn = !attemptedValue;
        _syncing = false;
    }

    private async void FixTrim_Click(object sender, RoutedEventArgs e)
    {
        bool ok = await SafetyPolicy.Instance.RunAsync("Ensure SSD TRIM Enabled", SystemTweaksService.EnsureTrimEnabledAsync);
        if (ok && !SafetyPolicy.Instance.DryRun) await LoadStateAsync();
    }
}
