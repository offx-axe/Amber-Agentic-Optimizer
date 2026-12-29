using System.ComponentModel;
using Aether.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace Aether.Views;

public sealed partial class KeyAuthGate : UserControl
{
    public KeyAuthService KeyAuth => KeyAuthService.Instance;
    private int _activeTab;

    public KeyAuthGate()
    {
        InitializeComponent();
        KeyAuth.PropertyChanged += KeyAuth_PropertyChanged;
    }

    private void UserControl_Loaded(object sender, RoutedEventArgs e)
    {
        SyncInitDot();
        LoadSavedInputs();
        int initialTab = Math.Clamp(SettingsService.Instance.Data.KeyAuthTabIndex, 0, 1);
        SwitchTab(initialTab, animate: false);
    }

    private void KeyAuth_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(KeyAuthService.IsInitialized) or nameof(KeyAuthService.InitFailed) or nameof(KeyAuthService.IsInitializing))
            DispatcherQueue.TryEnqueue(SyncInitDot);
        if (e.PropertyName == nameof(KeyAuthService.LastError) && !string.IsNullOrWhiteSpace(KeyAuth.LastError))
            DispatcherQueue.TryEnqueue(() => ShowBanner(KeyAuth.LastError, InfoBarSeverity.Error));
    }

    private void SyncInitDot()
    {
        string key = KeyAuth.IsInitialized ? "StatusSuccessBrush"
            : KeyAuth.InitFailed ? "StatusErrorBrush"
            : "StatusWarningBrush";
        InitStatusDot.Fill = (Brush)Application.Current.Resources[key];
    }

    private void LoadSavedInputs()
    {
        var d = SettingsService.Instance.Data;
        LoginRememberCheck.IsChecked = d.KeyAuthRemember;
        LicenseRememberCheck.IsChecked = d.KeyAuthRemember;
        LoginAutoCheck.IsChecked = d.KeyAuthAutoSignIn;
        LicenseAutoCheck.IsChecked = d.KeyAuthAutoSignIn;

        if (KeyAuthService.LoadSavedAccount() is { } acct)
        {
            LoginUserBox.Text = acct.Username;
            LoginPassBox.Password = acct.Password;
        }
        if (KeyAuthService.LoadSavedLicenseKey() is { Length: > 0 } savedKey)
        {
            LicenseOnlyBox.Text = savedKey;
        }
    }

    private void Tab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement el && int.TryParse(el.Tag?.ToString(), out int idx))
            SwitchTab(idx, animate: true);
    }

    private void SwitchTab(int index, bool animate)
    {
        _activeTab = Math.Clamp(index, 0, 3);
        var tabs = new ToggleButton[] { TabSignIn, TabLicense, TabRegister, TabUpgrade };
        var panels = new FrameworkElement[] { SignInPanel, LicensePanel, RegisterPanel, UpgradePanel };
        for (int i = 0; i < tabs.Length; i++)
        {
            tabs[i].IsChecked = i == _activeTab;
            panels[i].Visibility = i == _activeTab ? Visibility.Visible : Visibility.Collapsed;
        }
        ClearErrors();
        AuthBanner.IsOpen = false;
        if (animate) MotionHelper.PlayEntrance(panels[_activeTab]);
    }

    private void AutoSignIn_Checked(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, LoginAutoCheck)) LoginRememberCheck.IsChecked = true;
        if (ReferenceEquals(sender, LicenseAutoCheck)) LicenseRememberCheck.IsChecked = true;
    }

    private async void RetryInit_Click(object sender, RoutedEventArgs e)
    {
        AuthBanner.IsOpen = false;
        bool ok = await KeyAuth.InitializeAsync(force: true);
        if (!ok && !string.IsNullOrWhiteSpace(KeyAuth.LastError))
            ShowBanner(KeyAuth.LastError, InfoBarSeverity.Error);
    }

    private async void LoginSubmit_Click(object sender, RoutedEventArgs e) => await SubmitLoginAsync();
    private async void LicenseSubmit_Click(object sender, RoutedEventArgs e) => await SubmitLicenseAsync();
    private async void RegisterSubmit_Click(object sender, RoutedEventArgs e) => await SubmitRegisterAsync();
    private async void UpgradeSubmit_Click(object sender, RoutedEventArgs e) => await SubmitUpgradeAsync();

    private void LoginField_KeyDown(object sender, KeyRoutedEventArgs e) { if (e.Key == VirtualKey.Enter && KeyAuth.IsNotBusy) _ = SubmitLoginAsync(); }
    private void LicenseField_KeyDown(object sender, KeyRoutedEventArgs e) { if (e.Key == VirtualKey.Enter && KeyAuth.IsNotBusy) _ = SubmitLicenseAsync(); }
    private void RegisterField_KeyDown(object sender, KeyRoutedEventArgs e) { if (e.Key == VirtualKey.Enter && KeyAuth.IsNotBusy) _ = SubmitRegisterAsync(); }
    private void UpgradeField_KeyDown(object sender, KeyRoutedEventArgs e) { if (e.Key == VirtualKey.Enter && KeyAuth.IsNotBusy) _ = SubmitUpgradeAsync(); }

    private async Task SubmitLoginAsync()
    {
        ClearErrors();
        string user = LoginUserBox.Text.Trim();
        string pass = LoginPassBox.Password;
        bool valid = true;
        if (string.IsNullOrEmpty(user)) { SetErr(LoginUserErr, "Enter your KeyAuth username."); valid = false; }
        if (string.IsNullOrEmpty(pass)) { SetErr(LoginPassErr, "Enter your password."); valid = false; }
        if (!valid) return;

        bool remember = LoginRememberCheck.IsChecked == true;
        bool auto = remember && LoginAutoCheck.IsChecked == true;
        var res = await KeyAuth.LoginAsync(user, pass, remember, auto);
        if (!res.Success) ShowBanner(res.Message, InfoBarSeverity.Error);
    }

    private async Task SubmitLicenseAsync()
    {
        ClearErrors();
        string key = LicenseOnlyBox.Text.Trim();
        if (string.IsNullOrEmpty(key)) { SetErr(LicenseOnlyErr, "Enter your license key."); return; }

        bool remember = LicenseRememberCheck.IsChecked == true;
        bool auto = remember && LicenseAutoCheck.IsChecked == true;
        var res = await KeyAuth.LicenseLoginAsync(key, remember, auto);
        if (!res.Success) ShowBanner(res.Message, InfoBarSeverity.Error);
    }

    private async Task SubmitRegisterAsync()
    {
        ClearErrors();
        string user = RegUserBox.Text.Trim();
        string pass = RegPassBox.Password;
        string confirm = RegConfirmBox.Password;
        string key = RegKeyBox.Text.Trim();
        string email = RegEmailBox.Text.Trim();

        bool valid = true;
        if (user.Length < 3) { SetErr(RegUserErr, "Username must be at least 3 characters."); valid = false; }
        if (pass.Length < 4) { SetErr(RegPassErr, "Min 4 characters."); valid = false; }
        if (pass != confirm) { SetErr(RegConfirmErr, "Passwords do not match."); valid = false; }
        if (string.IsNullOrEmpty(key)) { SetErr(RegKeyErr, "Enter a valid registration license key."); valid = false; }
        if (!valid) return;

        bool remember = RegRememberCheck.IsChecked == true;
        var res = await KeyAuth.RegisterAsync(user, pass, key, email, remember, autoSignIn: false);
        if (!res.Success) ShowBanner(res.Message, InfoBarSeverity.Error);
    }

    private async Task SubmitUpgradeAsync()
    {
        ClearErrors();
        string user = UpgradeUserBox.Text.Trim();
        string key = UpgradeKeyBox.Text.Trim();
        bool valid = true;
        if (string.IsNullOrEmpty(user)) { SetErr(UpgradeUserErr, "Enter the existing KeyAuth username."); valid = false; }
        if (string.IsNullOrEmpty(key)) { SetErr(UpgradeKeyErr, "Enter the new KeyAuth license key."); valid = false; }
        if (!valid) return;

        var res = await KeyAuth.UpgradeAsync(user, key);
        if (res.Success)
        {
            LoginUserBox.Text = user;
            ShowBanner($"{res.Message} You can now sign in.", InfoBarSeverity.Success);
        }
        else
        {
            ShowBanner(res.Message, InfoBarSeverity.Error);
        }
    }

    private async void PasteLicense_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var view = Clipboard.GetContent();
            if (view.Contains(StandardDataFormats.Text))
                LicenseOnlyBox.Text = (await view.GetTextAsync()).Trim();
        }
        catch { }
    }

    private async void CopyHwid_Click(object sender, RoutedEventArgs e)
    {
        var pkg = new DataPackage();
        pkg.SetText(KeyAuth.Hwid);
        Clipboard.SetContent(pkg);
        CopyHwidBtn.Content = "Copied";
        await Task.Delay(1500);
        CopyHwidBtn.Content = "Copy";
    }

    private void ClearErrors()
    {
        foreach (var err in new[] { LoginUserErr, LoginPassErr, LicenseOnlyErr, RegUserErr, RegPassErr, RegConfirmErr, RegKeyErr, UpgradeUserErr, UpgradeKeyErr })
            err.Visibility = Visibility.Collapsed;
    }

    private static void SetErr(TextBlock tb, string msg) { tb.Text = msg; tb.Visibility = Visibility.Visible; }

    private void ShowBanner(string msg, InfoBarSeverity sev)
    {
        AuthBanner.Severity = sev;
        AuthBanner.Message = msg;
        AuthBanner.IsOpen = true;
    }
}
