using System.ComponentModel;
using Aether.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Aether.Pages;

public sealed partial class SettingsPage : Page, INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private bool _loading;
    public SafetyPolicy Safety => SafetyPolicy.Instance;
    public AgentOrchestrator Orchestrator => AgentOrchestrator.Instance;
    public KeyAuthService KeyAuth => KeyAuthService.Instance;
    public List<string> Tags { get; } = SafetyPolicy.ProtectedProcesses.Concat(SafetyPolicy.ProtectedServices.Select(s => s + " (service)")).ToList();

    public bool IsNvidiaActive => Orchestrator.ProviderIndex == 0;
    public bool IsGeminiActive => Orchestrator.ProviderIndex == 1;

    public SettingsPage() => InitializeComponent();

    private void RaiseProviderActive()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsNvidiaActive)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsGeminiActive)));
    }

    private void SetStatus(TextBlock tb, string msg, bool? ok = null)
    {
        tb.Text = msg;
        string key = ok switch
        {
            true => "StatusSuccessBrush",
            false => "StatusErrorBrush",
            null => "TextSecondaryBrush",
        };
        tb.Foreground = (Brush)Application.Current.Resources[key];
    }

    private void Page_Loaded(object sender, RoutedEventArgs e)
    {
        MotionHelper.PlayEntrance(this);
        _loading = true;
        try
        {
            var cfg = SettingsService.Instance.Data;
            NvidiaUrlBox.Text = cfg.NvidiaInvokeUrl;
            NvidiaModelCombo.Text = cfg.NvidiaModel;
            ReasoningCombo.SelectedIndex = cfg.NvidiaReasoningEffort.ToLowerInvariant() switch
            {
                "medium" => 1,
                "high" => 2,
                "none" or "off" => 3,
                _ => 0,
            };
            MaxTokensBox.Value = cfg.NvidiaMaxTokens;
            SeedBox.Value = cfg.NvidiaSeed;
            StreamSwitch.IsOn = cfg.NvidiaStream;

            ModelBox.Text = cfg.GeminiModel;
            CpuThreshBox.Value = cfg.CpuTempThresholdC;
            GpuThreshBox.Value = cfg.GpuTempThresholdC;
            DryRunSwitch.IsOn = Safety.DryRun;
        }
        finally { _loading = false; }

        RaiseProviderActive();

        if (AgentOrchestrator.LoadNvidiaKey() is null)
            SetStatus(NvidiaKeyStatus, "No NVIDIA NIM key saved.");
        else if (Orchestrator.NvidiaConnected)
            SetStatus(NvidiaKeyStatus, "NVIDIA NIM key saved and connected.", true);
        else
            SetStatus(NvidiaKeyStatus, "NVIDIA NIM key is saved in Credential Locker.");

        if (AgentOrchestrator.LoadKey() is null)
            SetStatus(KeyStatus, "No Gemini key saved.");
        else if (Orchestrator.GeminiConnected)
            SetStatus(KeyStatus, "Gemini key saved and connected.", true);
        else
            SetStatus(KeyStatus, "A Gemini key is saved. Use Test Key to verify it.");
    }

    private void Provider_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || !IsLoaded) return;
        RaiseProviderActive();
        _ = Orchestrator.TestActiveKeyAsync();
    }

    private void SaveNvidiaKey_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(NvidiaKeyBox.Password)) { SetStatus(NvidiaKeyStatus, "Paste an NVIDIA API key first.", false); return; }
        try
        {
            AgentOrchestrator.SaveNvidiaKey(NvidiaKeyBox.Password.Trim());
            NvidiaKeyBox.Password = "";
            SetStatus(NvidiaKeyStatus, "Saved NVIDIA API key to Windows Credential Locker.", true);
        }
        catch (Exception ex) { SetStatus(NvidiaKeyStatus, "Could not save: " + ex.Message, false); }
    }

    private async void TestNvidiaKey_Click(object sender, RoutedEventArgs e)
    {
        var key = string.IsNullOrWhiteSpace(NvidiaKeyBox.Password) ? AgentOrchestrator.LoadNvidiaKey() : NvidiaKeyBox.Password.Trim();
        if (string.IsNullOrEmpty(key)) { SetStatus(NvidiaKeyStatus, "No NVIDIA key to test.", false); return; }
        TestNvidiaKeyBtn.IsEnabled = false;
        NvidiaBusyRing.IsActive = true;
        NvidiaBusyRing.Visibility = Visibility.Visible;
        SetStatus(NvidiaKeyStatus, "Testing NVIDIA NIM endpoint...");
        try
        {
            var (ok, msg) = await Orchestrator.TestNvidiaKeyAsync(key);
            SetStatus(NvidiaKeyStatus, msg, ok);
        }
        finally
        {
            NvidiaBusyRing.IsActive = false;
            NvidiaBusyRing.Visibility = Visibility.Collapsed;
            TestNvidiaKeyBtn.IsEnabled = true;
        }
    }

    private void SaveNvidiaSettings_Click(object sender, RoutedEventArgs e)
    {
        var cfg = SettingsService.Instance.Data;
        cfg.NvidiaInvokeUrl = string.IsNullOrWhiteSpace(NvidiaUrlBox.Text) ? "https://integrate.api.nvidia.com/v1/chat/completions" : NvidiaUrlBox.Text.Trim();
        string chosenModel = NvidiaModelCombo.Text?.Trim() ?? NvidiaModelCombo.SelectedItem?.ToString() ?? "";
        cfg.NvidiaModel = string.IsNullOrWhiteSpace(chosenModel) ? "nvidia/nemotron-3.5-super-vl-120b-a12b" : chosenModel;
        cfg.NvidiaReasoningEffort = ReasoningCombo.SelectedItem?.ToString() ?? "low";
        cfg.NvidiaMaxTokens = double.IsNaN(MaxTokensBox.Value) ? 16384 : Math.Clamp((int)MaxTokensBox.Value, 256, 65536);
        cfg.NvidiaSeed = double.IsNaN(SeedBox.Value) ? 0 : Math.Max(0, (int)SeedBox.Value);
        cfg.NvidiaStream = StreamSwitch.IsOn;
        SettingsService.Instance.Save();

        NvidiaUrlBox.Text = cfg.NvidiaInvokeUrl;
        NvidiaModelCombo.Text = cfg.NvidiaModel;
        Orchestrator.NotifyProviderProps();
        SafetyPolicy.Instance.PostStatus($"Saved NVIDIA NIM config ({cfg.NvidiaModel}, stream={cfg.NvidiaStream}, reasoning={cfg.NvidiaReasoningEffort}).");
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(KeyBox.Password)) { SetStatus(KeyStatus, "Paste a key first.", false); return; }
        try
        {
            AgentOrchestrator.SaveKey(KeyBox.Password.Trim());
            KeyBox.Password = "";
            SetStatus(KeyStatus, "Saved to the Windows Credential Locker.", true);
        }
        catch (Exception ex) { SetStatus(KeyStatus, "Could not save: " + ex.Message, false); }
    }

    private async void Test_Click(object sender, RoutedEventArgs e)
    {
        var key = string.IsNullOrWhiteSpace(KeyBox.Password) ? AgentOrchestrator.LoadKey() : KeyBox.Password.Trim();
        if (string.IsNullOrEmpty(key)) { SetStatus(KeyStatus, "No key to test.", false); return; }
        TestGeminiKeyBtn.IsEnabled = false;
        GeminiBusyRing.IsActive = true;
        GeminiBusyRing.Visibility = Visibility.Visible;
        SetStatus(KeyStatus, "Testing Gemini endpoint...");
        try
        {
            var (ok, msg) = await Orchestrator.TestKeyAsync(key);
            SetStatus(KeyStatus, msg, ok);
        }
        finally
        {
            GeminiBusyRing.IsActive = false;
            GeminiBusyRing.Visibility = Visibility.Collapsed;
            TestGeminiKeyBtn.IsEnabled = true;
        }
    }

    private void SaveModel_Click(object sender, RoutedEventArgs e)
    {
        string m = ModelBox.Text?.Trim() ?? "";
        if (string.IsNullOrEmpty(m)) m = "gemini-2.5-flash";
        SettingsService.Instance.Data.GeminiModel = m;
        SettingsService.Instance.Save();
        ModelBox.Text = m;
        Orchestrator.NotifyProviderProps();
        SafetyPolicy.Instance.PostStatus($"Gemini model set to {m}.");
    }

    private void Threshold_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_loading || !IsLoaded || CpuThreshBox is null || GpuThreshBox is null) return;
        if (double.IsNaN(CpuThreshBox.Value) || double.IsNaN(GpuThreshBox.Value)) return;
        SettingsService.Instance.Data.CpuTempThresholdC = Math.Clamp(CpuThreshBox.Value, 50, 105);
        SettingsService.Instance.Data.GpuTempThresholdC = Math.Clamp(GpuThreshBox.Value, 50, 105);
        SettingsService.Instance.Save();
    }

    private async void DryRunSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading || !IsLoaded || sender is not ToggleSwitch ts) return;
        bool nextDry = ts.IsOn;
        if (nextDry == Safety.DryRun) return;
        if (!nextDry && !await UI.ConfirmAsync(XamlRoot, "Switch to Live system mode?",
            "Turning Dry-Run off means approved AI tools and UI tweaks will directly modify Windows settings, services, and registry values.", "Enable Live Mode", destructive: false))
        {
            _loading = true;
            ts.IsOn = Safety.DryRun;
            _loading = false;
            return;
        }
        Safety.DryRun = nextDry;
    }

    private void Elevate_Click(object sender, RoutedEventArgs e)
    {
        if (SafetyPolicy.Instance.TryRelaunchElevated()) MainWindow.Instance?.Close();
    }

    private async void CopyHwid_Click(object sender, RoutedEventArgs e)
    {
        var pkg = new Windows.ApplicationModel.DataTransfer.DataPackage();
        pkg.SetText(KeyAuth.Hwid);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(pkg);
        SettingsCopyHwidBtn.Content = "Copied";
        await Task.Delay(1500);
        SettingsCopyHwidBtn.Content = "Copy";
    }

    private async void RedeemUpgrade_Click(object sender, RoutedEventArgs e)
    {
        string key = UpgradeLicenseBox.Text?.Trim() ?? "";
        if (string.IsNullOrEmpty(key))
        {
            SetStatus(UpgradeKeyStatus, "Enter a valid KeyAuth license key to redeem.", false);
            return;
        }
        var res = await KeyAuth.UpgradeAsync(KeyAuth.Username, key);
        SetStatus(UpgradeKeyStatus, res.Message, res.Success);
        if (res.Success) UpgradeLicenseBox.Text = "";
    }

    private async void KeyAuthSignOut_Click(object sender, RoutedEventArgs e)
    {
        if (!await UI.ConfirmAsync(XamlRoot, "Sign out of KeyAuth?",
            $"You will be returned to the {KeyAuthService.AppName} sign-in screen.", "Sign Out", destructive: false))
            return;
        await KeyAuth.LogoutAsync(clearRemembered: true);
    }
}
