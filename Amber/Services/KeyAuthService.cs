using System.Net.Http;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using Aether.Models;
using Microsoft.Win32;
using Windows.Security.Credentials;

namespace Aether.Services;

public sealed record KeyAuthSubscription(string Name, string ExpiryText, string TimeLeftText);

public sealed class KeyAuthUser
{
    public string Username { get; init; } = "";
    public string Ip { get; init; } = "--";
    public string Hwid { get; init; } = "";
    public string CreatedAt { get; init; } = "--";
    public string LastLogin { get; init; } = "--";
    public IReadOnlyList<KeyAuthSubscription> Subscriptions { get; init; } = Array.Empty<KeyAuthSubscription>();
}

public sealed record KeyAuthActionResult(bool Success, string Message);

/// <summary>KeyAuth v1.2 authentication, session, subscription, and Windows Credential Vault client.</summary>
public sealed class KeyAuthService : ObservableBase
{
    public static KeyAuthService Instance { get; } = new();

    public const string AppName = "AimkillPvt";
    public const string OwnerId = "xojh7RFC3N";
    public const string Secret = "dd7a7571f8197359119da43e9ebc4972a5b4f4be3ea88c5650d8a41717ecb950";
    public const string AppVersion = "1.0";
    private const string ApiUrl = "https://keyauth.win/api/1.2/";

    private const string VaultUserPassResource = "Aether_KeyAuth_Account";
    private const string VaultLicenseResource = "Aether_KeyAuth_License";
    private const string VaultLicenseKeyLabel = "license_key";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(18) };
    private readonly SemaphoreSlim _initGate = new(1, 1);
    private string _sessionId = "";
    private string _appHash = "";

    private bool _isInitializing;
    private bool _isInitialized;
    private bool _isBusy;
    private bool _isAuthenticated;
    private bool _initFailed;
    private string _initStatusText = "Connecting to KeyAuth...";
    private string _lastError = "";
    private string _customerPanelUrl = "";
    private string _updateDownloadUrl = "";
    private KeyAuthUser? _currentUser;

    public string Hwid { get; }
    public string HwidShort => Hwid.Length > 26 ? Hwid[..14] + "..." + Hwid[^9..] : Hwid;
    public string AppTitleDisplay => $"{AppName} v{AppVersion}";

    public bool IsInitializing { get => _isInitializing; private set { if (Set(ref _isInitializing, value)) Raise(nameof(IsNotBusy)); } }
    public bool IsInitialized { get => _isInitialized; private set => Set(ref _isInitialized, value); }
    public bool IsBusy { get => _isBusy; private set { if (Set(ref _isBusy, value)) Raise(nameof(IsNotBusy)); } }
    public bool IsNotBusy => !IsBusy;
    public bool InitFailed { get => _initFailed; private set => Set(ref _initFailed, value); }
    public string InitStatusText { get => _initStatusText; private set => Set(ref _initStatusText, value); }
    public string LastError { get => _lastError; private set => Set(ref _lastError, value); }
    public string CustomerPanelUrl { get => _customerPanelUrl; private set => Set(ref _customerPanelUrl, value); }
    public string UpdateDownloadUrl { get => _updateDownloadUrl; private set => Set(ref _updateDownloadUrl, value); }

    public bool IsAuthenticated
    {
        get => _isAuthenticated;
        private set
        {
            if (!Set(ref _isAuthenticated, value)) return;
            RaiseUserProps();
            if (value) Authenticated?.Invoke(this, EventArgs.Empty);
        }
    }

    public KeyAuthUser? CurrentUser
    {
        get => _currentUser;
        private set
        {
            if (Set(ref _currentUser, value)) RaiseUserProps();
        }
    }

    public string Username => CurrentUser?.Username is { Length: > 0 } u ? u : "Guest";
    public string SubscriptionName => CurrentUser?.Subscriptions.FirstOrDefault()?.Name ?? "Standard";
    public string ExpiryDisplay => CurrentUser?.Subscriptions.FirstOrDefault()?.ExpiryText ?? "--";
    public string TimeLeftDisplay => CurrentUser?.Subscriptions.FirstOrDefault()?.TimeLeftText ?? "--";
    public string IpDisplay => CurrentUser?.Ip is { Length: > 0 } ip ? ip : "--";
    public string AccountSummary => IsAuthenticated ? $"{Username} · {SubscriptionName} ({TimeLeftDisplay})" : "Not signed in";

    public event EventHandler? Authenticated;

    private KeyAuthService()
    {
        Hwid = ComputeMachineHwid();
        _appHash = ComputeExeSha256();
    }

    private void RaiseUserProps()
    {
        Raise(nameof(Username));
        Raise(nameof(SubscriptionName));
        Raise(nameof(ExpiryDisplay));
        Raise(nameof(TimeLeftDisplay));
        Raise(nameof(IpDisplay));
        Raise(nameof(AccountSummary));
    }

    public async Task<bool> InitializeAndTryAutoLoginAsync()
    {
        if (!await InitializeAsync()) return false;
        if (!SettingsService.Instance.Data.KeyAuthAutoSignIn) return false;

        var mode = SettingsService.Instance.Data.KeyAuthTabIndex;
        if (mode == 1)
        {
            var key = LoadSavedLicenseKey();
            if (!string.IsNullOrWhiteSpace(key))
            {
                var r = await LicenseLoginAsync(key, remember: true, autoSignIn: true);
                return r.Success;
            }
        }
        else if (LoadSavedAccount() is var acct && acct is not null)
        {
            var r = await LoginAsync(acct.Value.Username, acct.Value.Password, remember: true, autoSignIn: true);
            return r.Success;
        }
        return false;
    }

    public async Task<bool> InitializeAsync(bool force = false)
    {
        await _initGate.WaitAsync();
        try
        {
            if (IsInitialized && !force && !string.IsNullOrEmpty(_sessionId)) return true;

            IsInitializing = true;
            InitFailed = false;
            LastError = "";
            InitStatusText = $"Connecting to {AppName}...";

            var form = new Dictionary<string, string>
            {
                ["type"] = "init",
                ["ver"] = AppVersion,
                ["hash"] = _appHash,
                ["name"] = AppName,
                ["ownerid"] = OwnerId,
            };

            using var doc = await PostFormAsync(form);
            if (doc is null)
            {
                IsInitialized = false;
                InitFailed = true;
                InitStatusText = "KeyAuth server unreachable";
                return false;
            }

            var root = doc.RootElement;
            bool ok = GetBool(root, "success");
            string msg = GetString(root, "message");
            if (root.TryGetProperty("appinfo", out var appInfo) && appInfo.ValueKind == JsonValueKind.Object)
            {
                CustomerPanelUrl = GetString(appInfo, "customerPanelLink");
                UpdateDownloadUrl = GetString(appInfo, "downloadLink");
            }

            if (ok)
            {
                _sessionId = GetString(root, "sessionid");
                IsInitialized = !string.IsNullOrEmpty(_sessionId);
                InitFailed = !IsInitialized;
                InitStatusText = IsInitialized ? $"{AppName} v{AppVersion} · Ready" : "Missing KeyAuth session";
                if (!IsInitialized) LastError = "KeyAuth did not return a session ID.";
                return IsInitialized;
            }

            IsInitialized = false;
            InitFailed = true;
            LastError = FriendlyInitMessage(msg, UpdateDownloadUrl);
            InitStatusText = msg.Equals("invalidver", StringComparison.OrdinalIgnoreCase)
                ? "Update required"
                : "Initialization error";
            return false;
        }
        finally
        {
            IsInitializing = false;
            _initGate.Release();
        }
    }

    public async Task<KeyAuthActionResult> LoginAsync(string username, string password, bool remember, bool autoSignIn)
    {
        username = username.Trim();
        if (string.IsNullOrWhiteSpace(username)) return new(false, "Enter your KeyAuth username.");
        if (string.IsNullOrEmpty(password)) return new(false, "Enter your password.");

        IsBusy = true;
        LastError = "";
        try
        {
            var res = await SendSessionActionAsync(new Dictionary<string, string>
            {
                ["type"] = "login",
                ["username"] = username,
                ["pass"] = password,
                ["hwid"] = Hwid,
            });
            if (!res.Ok)
            {
                LastError = res.Message;
                return new(false, res.Message);
            }

            ApplyAuthenticatedSession(res.Info, fallbackUsername: username);
            SaveAccountSettings(tabIndex: 0, remember, autoSignIn);
            if (remember) SaveAccountVault(username, password);
            else ClearAccountVault();
            return new(true, res.Message);
        }
        finally { IsBusy = false; }
    }

    public async Task<KeyAuthActionResult> LicenseLoginAsync(string licenseKey, bool remember, bool autoSignIn)
    {
        licenseKey = licenseKey.Trim();
        if (string.IsNullOrWhiteSpace(licenseKey)) return new(false, "Enter a valid license key.");

        IsBusy = true;
        LastError = "";
        try
        {
            var res = await SendSessionActionAsync(new Dictionary<string, string>
            {
                ["type"] = "license",
                ["key"] = licenseKey,
                ["hwid"] = Hwid,
            });
            if (!res.Ok)
            {
                LastError = res.Message;
                return new(false, res.Message);
            }

            ApplyAuthenticatedSession(res.Info, fallbackUsername: MaskKeyLabel(licenseKey));
            SaveAccountSettings(tabIndex: 1, remember, autoSignIn);
            if (remember) SaveLicenseVault(licenseKey);
            else ClearLicenseVault();
            return new(true, res.Message);
        }
        finally { IsBusy = false; }
    }

    public async Task<KeyAuthActionResult> RegisterAsync(string username, string password, string licenseKey, string email, bool remember, bool autoSignIn)
    {
        username = username.Trim();
        licenseKey = licenseKey.Trim();
        email = email.Trim();

        if (string.IsNullOrWhiteSpace(username) || username.Length < 3)
            return new(false, "Username must be at least 3 characters.");
        if (string.IsNullOrEmpty(password) || password.Length < 4)
            return new(false, "Password must be at least 4 characters.");
        if (string.IsNullOrWhiteSpace(licenseKey))
            return new(false, "Enter an unused KeyAuth license key to register.");

        IsBusy = true;
        LastError = "";
        try
        {
            var fields = new Dictionary<string, string>
            {
                ["type"] = "register",
                ["username"] = username,
                ["pass"] = password,
                ["key"] = licenseKey,
                ["hwid"] = Hwid,
            };
            if (!string.IsNullOrWhiteSpace(email)) fields["email"] = email;

            var res = await SendSessionActionAsync(fields);
            if (!res.Ok)
            {
                LastError = res.Message;
                return new(false, res.Message);
            }

            ApplyAuthenticatedSession(res.Info, fallbackUsername: username);
            SaveAccountSettings(tabIndex: 0, remember, autoSignIn);
            if (remember) SaveAccountVault(username, password);
            return new(true, res.Message);
        }
        finally { IsBusy = false; }
    }

    public async Task<KeyAuthActionResult> UpgradeAsync(string username, string licenseKey)
    {
        username = username.Trim();
        licenseKey = licenseKey.Trim();
        if (string.IsNullOrWhiteSpace(username)) return new(false, "Enter the account username to upgrade.");
        if (string.IsNullOrWhiteSpace(licenseKey)) return new(false, "Enter the new KeyAuth license key.");

        IsBusy = true;
        LastError = "";
        try
        {
            var res = await SendSessionActionAsync(new Dictionary<string, string>
            {
                ["type"] = "upgrade",
                ["username"] = username,
                ["key"] = licenseKey,
            });
            if (!res.Ok)
            {
                LastError = res.Message;
                return new(false, res.Message);
            }
            return new(true, string.IsNullOrWhiteSpace(res.Message) ? "Subscription upgraded." : res.Message);
        }
        finally { IsBusy = false; }
    }

    public async Task<KeyAuthActionResult> CheckSessionAsync()
    {
        if (!IsAuthenticated || string.IsNullOrEmpty(_sessionId))
            return new(false, "Not signed in.");

        var res = await SendSessionActionAsync(new Dictionary<string, string> { ["type"] = "check" }, allowReinit: false);
        if (!res.Ok)
        {
            await LogoutAsync(clearRemembered: false);
            LastError = "Session expired. Please sign in again.";
            return new(false, LastError);
        }
        return new(true, string.IsNullOrWhiteSpace(res.Message) ? "Session valid." : res.Message);
    }

    public async Task LogoutAsync(bool clearRemembered = true)
    {
        if (!string.IsNullOrEmpty(_sessionId))
        {
            try
            {
                using var _ = await PostFormAsync(new Dictionary<string, string>
                {
                    ["type"] = "logout",
                    ["sessionid"] = _sessionId,
                    ["name"] = AppName,
                    ["ownerid"] = OwnerId,
                });
            }
            catch { }
        }

        _sessionId = "";
        IsInitialized = false;
        CurrentUser = null;
        IsAuthenticated = false;
        LastError = "";

        SettingsService.Instance.Data.KeyAuthAutoSignIn = false;
        if (clearRemembered)
        {
            SettingsService.Instance.Data.KeyAuthRemember = false;
            ClearAccountVault();
            ClearLicenseVault();
        }
        SettingsService.Instance.Save();
        _ = InitializeAsync(force: true);
    }

    private async Task<(bool Ok, string Message, JsonElement? Info)> SendSessionActionAsync(
        Dictionary<string, string> payload, bool allowReinit = true)
    {
        if (!IsInitialized && !await InitializeAsync())
            return (false, string.IsNullOrEmpty(LastError) ? "Unable to reach KeyAuth server." : LastError, null);

        for (int attempt = 0; attempt < 2; attempt++)
        {
            payload["sessionid"] = _sessionId;
            payload["name"] = AppName;
            payload["ownerid"] = OwnerId;

            using var doc = await PostFormAsync(payload);
            if (doc is null)
                return (false, LastError, null);

            var root = doc.RootElement;
            bool ok = GetBool(root, "success");
            string msg = GetString(root, "message");
            if (ok)
            {
                JsonElement? infoCopy = root.TryGetProperty("info", out var inf) && inf.ValueKind == JsonValueKind.Object
                    ? inf.Clone()
                    : null;
                return (true, string.IsNullOrWhiteSpace(msg) ? "Authenticated." : msg, infoCopy);
            }

            if (allowReinit && attempt == 0 && msg.Contains("Session is not validated", StringComparison.OrdinalIgnoreCase))
            {
                if (!await InitializeAsync(force: true)) break;
                continue;
            }
            return (false, string.IsNullOrWhiteSpace(msg) ? "Authentication rejected by KeyAuth." : msg, null);
        }
        return (false, string.IsNullOrEmpty(LastError) ? "KeyAuth session expired." : LastError, null);
    }

    private async Task<JsonDocument?> PostFormAsync(Dictionary<string, string> fields)
    {
        try
        {
            using var content = new FormUrlEncodedContent(fields);
            using var resp = await Http.PostAsync(ApiUrl, content);
            string raw = await resp.Content.ReadAsStringAsync();
            if (string.IsNullOrWhiteSpace(raw))
            {
                LastError = $"Empty response from KeyAuth ({(int)resp.StatusCode}).";
                return null;
            }
            return JsonDocument.Parse(raw);
        }
        catch (TaskCanceledException)
        {
            LastError = "KeyAuth request timed out. Check your internet connection.";
            return null;
        }
        catch (HttpRequestException ex)
        {
            LastError = $"Network error contacting KeyAuth: {ex.Message}";
            return null;
        }
        catch (Exception ex)
        {
            LastError = $"KeyAuth error: {ex.Message}";
            return null;
        }
    }

    private void ApplyAuthenticatedSession(JsonElement? infoEl, string fallbackUsername)
    {
        if (infoEl is not JsonElement inf)
        {
            CurrentUser = new KeyAuthUser
            {
                Username = fallbackUsername,
                Hwid = Hwid,
                Subscriptions = new[] { new KeyAuthSubscription("Standard", "Active", "Verified") },
            };
            IsAuthenticated = true;
            return;
        }

        var subs = new List<KeyAuthSubscription>();
        if (inf.TryGetProperty("subscriptions", out var subArr) && subArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in subArr.EnumerateArray())
            {
                string subName = GetString(item, "subscription");
                if (string.IsNullOrWhiteSpace(subName)) subName = "Standard";
                string rawExp = GetString(item, "expiry");
                subs.Add(new KeyAuthSubscription(subName, FormatUnixExpiry(rawExp), FormatTimeLeft(rawExp, GetString(item, "timeleft"))));
            }
        }
        if (subs.Count == 0) subs.Add(new KeyAuthSubscription("Standard", "Active", "Verified"));

        string uname = GetString(inf, "username");
        CurrentUser = new KeyAuthUser
        {
            Username = string.IsNullOrWhiteSpace(uname) ? fallbackUsername : uname,
            Ip = GetString(inf, "ip"),
            Hwid = GetString(inf, "hwid") is { Length: > 0 } h ? h : Hwid,
            CreatedAt = FormatUnixExpiry(GetString(inf, "createdate"), isDate: true),
            LastLogin = FormatUnixExpiry(GetString(inf, "lastlogin"), isDate: true),
            Subscriptions = subs,
        };
        IsAuthenticated = true;
    }

    // ----- Windows Credential Locker persistence (matching AgentOrchestrator pattern) -----
    public static (string Username, string Password)? LoadSavedAccount()
    {
        try
        {
            var list = new PasswordVault().FindAllByResource(VaultUserPassResource);
            var cred = list.FirstOrDefault();
            if (cred is null) return null;
            cred.RetrievePassword();
            return (cred.UserName, cred.Password);
        }
        catch { return null; }
    }

    public static string? LoadSavedLicenseKey()
    {
        try
        {
            var cred = new PasswordVault().Retrieve(VaultLicenseResource, VaultLicenseKeyLabel);
            cred.RetrievePassword();
            return cred.Password;
        }
        catch { return null; }
    }

    private static void SaveAccountVault(string username, string password)
    {
        ClearVaultResource(VaultUserPassResource);
        try { new PasswordVault().Add(new PasswordCredential(VaultUserPassResource, username, password)); } catch { }
    }

    private static void SaveLicenseVault(string licenseKey)
    {
        ClearVaultResource(VaultLicenseResource);
        try { new PasswordVault().Add(new PasswordCredential(VaultLicenseResource, VaultLicenseKeyLabel, licenseKey)); } catch { }
    }

    private static void ClearAccountVault() => ClearVaultResource(VaultUserPassResource);
    private static void ClearLicenseVault() => ClearVaultResource(VaultLicenseResource);

    private static void ClearVaultResource(string resource)
    {
        try
        {
            var v = new PasswordVault();
            foreach (var c in v.FindAllByResource(resource)) v.Remove(c);
        }
        catch { }
    }

    private static void SaveAccountSettings(int tabIndex, bool remember, bool autoSignIn)
    {
        var d = SettingsService.Instance.Data;
        d.KeyAuthTabIndex = tabIndex;
        d.KeyAuthRemember = remember;
        d.KeyAuthAutoSignIn = remember && autoSignIn;
        SettingsService.Instance.Save();
    }

    // ----- Helpers -----
    private static string ComputeMachineHwid()
    {
        try
        {
            var sid = WindowsIdentity.GetCurrent().User?.Value;
            if (!string.IsNullOrWhiteSpace(sid)) return sid;
        }
        catch { }

        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            var guid = k?.GetValue("MachineGuid")?.ToString();
            if (!string.IsNullOrWhiteSpace(guid)) return guid;
        }
        catch { }

        byte[] hash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{Environment.MachineName}:{Environment.UserName}:{Environment.ProcessorCount}"));
        return Convert.ToHexString(hash)[..24];
    }

    private static string ComputeExeSha256()
    {
        try
        {
            string? path = Environment.ProcessPath;
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return "";
            using var fs = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
        }
        catch { return ""; }
    }

    private static bool GetBool(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var prop)) return false;
        return prop.ValueKind == JsonValueKind.True ||
               (prop.ValueKind == JsonValueKind.String && bool.TryParse(prop.GetString(), out bool b) && b);
    }

    private static string GetString(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var prop)) return "";
        return prop.ValueKind switch
        {
            JsonValueKind.String => prop.GetString() ?? "",
            JsonValueKind.Number => prop.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => "",
        };
    }

    private static string FormatUnixExpiry(string raw, bool isDate = false)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "--";
        if (!long.TryParse(raw, out long unix)) return raw;
        if (unix <= 0) return "--";
        if (!isDate && unix >= 253402300799L) return "Lifetime";
        try
        {
            var dt = DateTimeOffset.FromUnixTimeSeconds(unix).LocalDateTime;
            if (!isDate && dt - DateTime.Now > TimeSpan.FromDays(3650 * 2)) return "Lifetime";
            return dt.ToString("yyyy-MM-dd HH:mm");
        }
        catch { return raw; }
    }

    private static string FormatTimeLeft(string rawExpiry, string rawTimeLeft)
    {
        if (long.TryParse(rawExpiry, out long unix) && unix > 0)
        {
            try
            {
                var remaining = DateTimeOffset.FromUnixTimeSeconds(unix) - DateTimeOffset.UtcNow;
                if (remaining.TotalDays > 3650) return "Lifetime";
                if (remaining.TotalSeconds <= 0) return "Expired";
                if (remaining.TotalDays >= 1) return $"{(int)remaining.TotalDays}d {remaining.Hours}h left";
                if (remaining.TotalHours >= 1) return $"{(int)remaining.TotalHours}h {remaining.Minutes}m left";
                return $"{Math.Max(1, remaining.Minutes)}m left";
            }
            catch { }
        }
        if (long.TryParse(rawTimeLeft, out long secs) && secs > 0)
        {
            var ts = TimeSpan.FromSeconds(secs);
            if (ts.TotalDays > 3650) return "Lifetime";
            return ts.TotalDays >= 1 ? $"{(int)ts.TotalDays}d {ts.Hours}h left" : $"{(int)ts.TotalHours}h {ts.Minutes}m left";
        }
        return "Active";
    }

    private static string FriendlyInitMessage(string msg, string downloadLink)
    {
        if (msg.Equals("invalidver", StringComparison.OrdinalIgnoreCase))
            return string.IsNullOrWhiteSpace(downloadLink)
                ? $"Application version {AppVersion} is outdated. Download the latest release."
                : $"Application version {AppVersion} is outdated. Update URL: {downloadLink}";
        return string.IsNullOrWhiteSpace(msg) ? "Unable to initialize KeyAuth application." : msg;
    }

    private static string MaskKeyLabel(string key) =>
        key.Length > 10 ? key[..6] + "..." + key[^4..] : key;
}
