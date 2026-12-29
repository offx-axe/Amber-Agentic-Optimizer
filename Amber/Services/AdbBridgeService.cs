using System.Diagnostics;
using System.Text.RegularExpressions;
using Aether.Models;
using Microsoft.Win32;

namespace Aether.Services;

public sealed record AdbDeviceTelemetry(
    string Serial,
    string Model,
    string AndroidVersion,
    string Abi,
    string MemorySummary,
    string StorageSummary,
    string DisplaySummary);

/// <summary>
/// Discovers BlueStacks 5, MSI App Player 5, and Android ADB instances, manages ADB bridge
/// configuration and connections, inspects emulator state, and removes/disables Android apps.
/// </summary>
public sealed class AdbBridgeService
{
    public static AdbBridgeService Instance { get; } = new();

    private static readonly Dictionary<string, string> KnownBloatDescriptions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["com.bluestacks.appmart"] = "BlueStacks Store / App Center bloat",
        ["com.bluestacks.gamecenter"] = "Emulator Game Center overlay",
        ["com.bluestacks.nowgg"] = "now.gg cloud companion promo",
        ["com.bluestacks.piggy"] = "Rewards / Piggy promo service",
        ["com.bluestacks.searchapp"] = "Home search bar & promo cards",
        ["com.bluestacks.appfinder"] = "App Finder promotion package",
        ["com.android.chrome"] = "Google Chrome browser (heavy background RAM)",
        ["com.google.android.youtube"] = "YouTube client",
        ["com.google.android.videos"] = "Google TV / Play Movies",
        ["com.google.android.music"] = "Play Music legacy app",
        ["com.google.android.apps.docs"] = "Google Drive",
        ["com.google.android.apps.maps"] = "Google Maps",
        ["com.google.android.apps.photos"] = "Google Photos",
        ["com.google.android.gm"] = "Gmail app",
        ["com.facebook.katana"] = "Facebook app",
        ["com.facebook.system"] = "Meta App Installer stub",
        ["com.facebook.appmanager"] = "Meta App Manager background service",
        ["com.facebook.services"] = "Meta background services",
        ["com.android.calendar"] = "Stock Android Calendar",
        ["com.android.camera2"] = "Stock Camera stub",
        ["com.android.gallery3d"] = "Stock Gallery",
        ["com.android.deskclock"] = "Stock Clock",
        ["com.android.egg"] = "Android Easter Egg",
    };

    private static readonly string[] ProtectedPrefixes =
    {
        "com.android.providers.",
        "com.android.inputmethod",
        "com.bluestacks.home",
        "com.bluestacks.settings",
        "com.bluestacks.setup",
        "com.bluestacks.BstCommandProcessor",
    };

    private static readonly HashSet<string> ProtectedExact = new(StringComparer.OrdinalIgnoreCase)
    {
        "android",
        "com.android.systemui",
        "com.android.settings",
        "com.android.phone",
        "com.android.packageinstaller",
        "com.google.android.packageinstaller",
        "com.android.permissioncontroller",
        "com.google.android.permissioncontroller",
        "com.google.android.gms",
        "com.google.android.gsf",
        "com.android.vending",
        "com.android.webview",
        "com.google.android.webview",
    };

    private sealed record EngineCandidate(string Id, string Name, string RegSubKey, string DefaultInstall, string DefaultData);

    private static readonly EngineCandidate[] Candidates =
    {
        new("bs5", "BlueStacks 5", @"SOFTWARE\BlueStacks_nxt", @"BlueStacks_nxt", @"BlueStacks_nxt"),
        new("msi5", "MSI App Player 5", @"SOFTWARE\BlueStacks_msi5", @"BlueStacks_msi5", @"BlueStacks_msi5"),
        new("bs4", "BlueStacks 4", @"SOFTWARE\BlueStacks_bgp64", @"BlueStacks", @"BlueStacks"),
    };

    private AdbBridgeService() { }

    public async Task<List<EmulatorInstanceItem>> DiscoverEmulatorsAsync()
    {
        var items = new List<EmulatorInstanceItem>();
        var runningDirs = GetRunningPlayerDirectories();

        foreach (var c in Candidates)
        {
            string? installDir = ReadRegString(RegistryHive.LocalMachine, c.RegSubKey, "InstallDir");
            string? dataDir = ReadRegString(RegistryHive.LocalMachine, c.RegSubKey, "UserDefinedDir")
                              ?? ReadRegString(RegistryHive.LocalMachine, c.RegSubKey, "DataDir");

            if (string.IsNullOrWhiteSpace(installDir))
            {
                string pf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), c.DefaultInstall);
                if (Directory.Exists(pf)) installDir = pf;
            }
            if (string.IsNullOrWhiteSpace(dataDir))
            {
                string pd = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), c.DefaultData);
                if (Directory.Exists(pd)) dataDir = pd;
            }

            string confPath = string.IsNullOrWhiteSpace(dataDir) ? "" : Path.Combine(dataDir, "bluestacks.conf");
            bool hasInstall = !string.IsNullOrWhiteSpace(installDir) && Directory.Exists(installDir);
            if (!hasInstall && !File.Exists(confPath))
                continue;

            string? adbExe = ResolveAdbExe(installDir);

            bool isRunning = !string.IsNullOrWhiteSpace(installDir) &&
                             runningDirs.Contains(NormalizeDir(installDir));
            string playerExe = string.IsNullOrWhiteSpace(installDir) ? "" : Path.Combine(installDir, "HD-Player.exe");

            if (File.Exists(confPath))
            {
                var parsed = ParseBlueStacksConf(confPath);
                if (parsed.Instances.Count > 0)
                {
                    foreach (var inst in parsed.Instances)
                    {
                        items.Add(new EmulatorInstanceItem
                        {
                            EngineId = c.Id,
                            EngineName = c.Name,
                            InstanceKey = inst.Key,
                            DisplayName = inst.DisplayName,
                            AdbExePath = adbExe ?? "",
                            ConfPath = confPath,
                            PlayerExePath = File.Exists(playerExe) ? playerExe : "",
                            Port = inst.Port,
                            Cpus = inst.Cpus,
                            RamMb = inst.RamMb,
                            AdbEnabledInConf = parsed.AdbEnabled,
                            IsProcessRunning = isRunning,
                        });
                    }
                    continue;
                }
            }

            items.Add(new EmulatorInstanceItem
            {
                EngineId = c.Id,
                EngineName = c.Name,
                InstanceKey = "Pie64",
                DisplayName = c.Name,
                AdbExePath = adbExe ?? "",
                ConfPath = File.Exists(confPath) ? confPath : "",
                PlayerExePath = File.Exists(playerExe) ? playerExe : "",
                Port = 5555,
                AdbEnabledInConf = true,
                IsProcessRunning = isRunning,
            });
        }

        if (items.Count == 0)
        {
            string? sdkAdb = FindFallbackAdbExe();
            if (!string.IsNullOrWhiteSpace(sdkAdb))
            {
                items.Add(new EmulatorInstanceItem
                {
                    EngineId = "adb",
                    EngineName = "Android ADB Bridge",
                    InstanceKey = "default",
                    DisplayName = "Local Emulator (127.0.0.1:5555)",
                    AdbExePath = sdkAdb,
                    Port = 5555,
                    AdbEnabledInConf = true,
                });
            }
        }

        // Probe active ADB connections grouped by adb binary so status reflects real state.
        var adbGroups = items.Where(i => !string.IsNullOrWhiteSpace(i.AdbExePath))
                             .Select(i => i.AdbExePath)
                             .Distinct(StringComparer.OrdinalIgnoreCase);
        var onlineSerials = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string exe in adbGroups)
        {
            foreach (var dev in await ListRawDevicesAsync(exe))
            {
                if (string.Equals(dev.State, "device", StringComparison.OrdinalIgnoreCase))
                    onlineSerials.Add(dev.Serial);
            }
        }

        foreach (var item in items)
        {
            if (onlineSerials.Contains(item.Endpoint))
            {
                item.IsConnected = true;
                item.DeviceSerial = item.Endpoint;
            }
        }

        return items;
    }

    public static string? FindAnyAdbExe(IEnumerable<EmulatorInstanceItem> emulators)
    {
        foreach (var e in emulators)
            if (!string.IsNullOrWhiteSpace(e.AdbExePath) && File.Exists(e.AdbExePath))
                return e.AdbExePath;
        return FindFallbackAdbExe();
    }

    public async Task<(bool Ok, string Message)> EnableAdbInConfigAsync(EmulatorInstanceItem emu)
    {
        string msg = "";
        bool ok = await SafetyPolicy.Instance.RunAsync($"Enable ADB in {emu.DisplayName}", () =>
        {
            var r = EnableAdbConfDirect(emu);
            msg = r.Message;
            return Task.FromResult(r);
        });

        return (ok, SafetyPolicy.Instance.DryRun ? $"[DRY RUN] Would set bst.enable_adb_access=\"1\" in {emu.ConfPath}." : msg);
    }

    internal (bool Ok, string Message) EnableAdbConfDirect(EmulatorInstanceItem emu)
    {
        if (string.IsNullOrWhiteSpace(emu.ConfPath) || !File.Exists(emu.ConfPath))
            return (false, "Emulator configuration file (bluestacks.conf) was not found.");

        try
        {
            string[] lines = File.ReadAllLines(emu.ConfPath);
            bool replaced = false;
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].StartsWith("bst.enable_adb_access=", StringComparison.OrdinalIgnoreCase))
                {
                    lines[i] = "bst.enable_adb_access=\"1\"";
                    replaced = true;
                }
            }
            if (!replaced)
                lines = lines.Append("bst.enable_adb_access=\"1\"").ToArray();

            File.WriteAllLines(emu.ConfPath, lines);
            emu.AdbEnabledInConf = true;
            string m = emu.IsProcessRunning
                ? $"Enabled bst.enable_adb_access=\"1\" in {Path.GetFileName(emu.ConfPath)}. Restart {emu.EngineName} if connect refuses."
                : $"Enabled bst.enable_adb_access=\"1\" in {Path.GetFileName(emu.ConfPath)}. Launch {emu.EngineName}, then click Connect.";
            return (true, m);
        }
        catch (UnauthorizedAccessException)
        {
            return (false, $"Access denied writing {emu.ConfPath}. Run Amber as Administrator or enable ADB inside Emulator Settings > Advanced.");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task<(bool Ok, string Message)> LaunchEmulatorAsync(EmulatorInstanceItem emu)
    {
        if (string.IsNullOrWhiteSpace(emu.PlayerExePath) || !File.Exists(emu.PlayerExePath))
            return (false, "HD-Player.exe path was not found.");

        string msg = "";
        bool ok = await SafetyPolicy.Instance.RunAsync($"Launch {emu.DisplayName}", () =>
        {
            string args = string.IsNullOrWhiteSpace(emu.InstanceKey) ? "" : $"--instance {emu.InstanceKey}";
            Process.Start(new ProcessStartInfo(emu.PlayerExePath, args) { UseShellExecute = true });
            emu.IsProcessRunning = true;
            msg = $"Started {emu.EngineName} ({emu.InstanceKey}). Wait a few seconds for Android boot, then click Connect.";
            return Task.FromResult((true, msg));
        });

        return (ok, SafetyPolicy.Instance.DryRun ? $"[DRY RUN] Would start {emu.PlayerExePath}." : msg);
    }

    public async Task<(bool Ok, string Serial, string Message)> ConnectAsync(string adbExe, string targetEndpoint)
    {
        if (string.IsNullOrWhiteSpace(adbExe) || !File.Exists(adbExe))
            return (false, "", "HD-Adb.exe / adb.exe not found.");

        string endpoint = NormalizeEndpoint(targetEndpoint);
        if (string.IsNullOrWhiteSpace(endpoint))
            return (false, "", "Enter a valid port or host:port (for example 5555 or 127.0.0.1:5555).");

        var (code, outText, errText) = await ProcessRunner.RunAsync(adbExe, $"connect {endpoint}", 12000);
        string combined = (outText + " " + errText).Trim();

        var devices = await ListRawDevicesAsync(adbExe);
        var match = devices.FirstOrDefault(d => string.Equals(d.Serial, endpoint, StringComparison.OrdinalIgnoreCase));
        if (match is not null && string.Equals(match.State, "device", StringComparison.OrdinalIgnoreCase))
            return (true, match.Serial, $"Connected to {match.Serial} via {Path.GetFileName(adbExe)}.");

        if (match is not null && string.Equals(match.State, "unauthorized", StringComparison.OrdinalIgnoreCase))
            return (false, match.Serial, $"Device {match.Serial} is unauthorized. Allow USB debugging prompt inside the emulator.");

        if (code != 0 || combined.Contains("cannot connect", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("refused", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("failed", StringComparison.OrdinalIgnoreCase))
        {
            return (false, "", $"Could not connect to {endpoint}: {combined} (ensure the emulator is running and ADB is enabled in Settings > Advanced).");
        }

        // If connected via single active USB/emulator bridge already listed:
        var anyOnline = devices.FirstOrDefault(d => string.Equals(d.State, "device", StringComparison.OrdinalIgnoreCase));
        if (anyOnline is not null)
            return (true, anyOnline.Serial, $"Connected to {anyOnline.Serial}.");

        return (false, "", string.IsNullOrWhiteSpace(combined) ? $"No active ADB device found at {endpoint}." : combined);
    }

    public async Task<(bool Ok, string Message)> DisconnectAsync(string adbExe, string endpoint)
    {
        if (string.IsNullOrWhiteSpace(adbExe) || !File.Exists(adbExe))
            return (false, "ADB binary missing.");
        var (_, o, err) = await ProcessRunner.RunAsync(adbExe, $"disconnect {NormalizeEndpoint(endpoint)}", 8000);
        return (true, string.IsNullOrWhiteSpace(o) ? err.Trim() : o.Trim());
    }

    public async Task<AdbDeviceTelemetry?> GetDeviceTelemetryAsync(string adbExe, string serial)
    {
        if (string.IsNullOrWhiteSpace(adbExe) || string.IsNullOrWhiteSpace(serial)) return null;

        var propsTask = ProcessRunner.RunAsync(adbExe, $"-s {serial} shell \"getprop ro.product.model; echo '|'; getprop ro.build.version.release; echo '|'; getprop ro.product.cpu.abi\"", 8000);
        var memTask = ProcessRunner.RunAsync(adbExe, $"-s {serial} shell \"grep -E 'MemTotal|MemAvailable' /proc/meminfo\"", 8000);
        var dfTask = ProcessRunner.RunAsync(adbExe, $"-s {serial} shell \"df -h /data | tail -n 1\"", 8000);
        var wmTask = ProcessRunner.RunAsync(adbExe, $"-s {serial} shell \"wm size; wm density\"", 8000);

        await Task.WhenAll(propsTask, memTask, dfTask, wmTask);

        string[] parts = propsTask.Result.Out.Split('|');
        string model = parts.Length > 0 ? parts[0].Trim() : "Android Emulator";
        string ver = parts.Length > 1 ? $"Android {parts[1].Trim()}" : "Android";
        string abi = parts.Length > 2 ? parts[2].Trim() : "--";

        string memSummary = ParseAndroidMemInfo(memTask.Result.Out);
        string diskSummary = ParseAndroidDf(dfTask.Result.Out);
        string dispSummary = ParseAndroidWm(wmTask.Result.Out);

        return new AdbDeviceTelemetry(serial, model, ver, abi, memSummary, diskSummary, dispSummary);
    }

    public async Task<(bool Ok, List<EmulatorPackageItem> Packages, string Error)> ListPackagesAsync(string adbExe, string serial)
    {
        if (string.IsNullOrWhiteSpace(adbExe) || string.IsNullOrWhiteSpace(serial))
            return (false, new(), "Connect to an ADB emulator first.");

        var thirdPartyTask = ProcessRunner.RunAsync(adbExe, $"-s {serial} shell pm list packages -3", 15000);
        var systemTask = ProcessRunner.RunAsync(adbExe, $"-s {serial} shell pm list packages -s", 15000);
        var disabledTask = ProcessRunner.RunAsync(adbExe, $"-s {serial} shell pm list packages -d", 15000);
        await Task.WhenAll(thirdPartyTask, systemTask, disabledTask);

        if (thirdPartyTask.Result.Exit != 0 && systemTask.Result.Exit != 0)
        {
            string err = (thirdPartyTask.Result.Err + " " + systemTask.Result.Err).Trim();
            return (false, new(), string.IsNullOrWhiteSpace(err) ? "ADB package query failed." : err);
        }

        var userSet = ParsePackageLines(thirdPartyTask.Result.Out);
        var sysSet = ParsePackageLines(systemTask.Result.Out);
        var disabledSet = ParsePackageLines(disabledTask.Result.Out);

        var allNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in userSet) allNames.Add(p);
        foreach (var p in sysSet) allNames.Add(p);
        foreach (var p in disabledSet) allNames.Add(p);

        var result = new List<EmulatorPackageItem>(allNames.Count);
        foreach (var pkg in allNames.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            bool isSys = sysSet.Contains(pkg);
            bool isDisabled = disabledSet.Contains(pkg);
            bool isCore = IsProtectedCore(pkg);
            bool hasBloatNote = KnownBloatDescriptions.TryGetValue(pkg, out string? bloatNote);
            bool isBloat = hasBloatNote && !isCore;

            string category = isDisabled ? "Disabled" : isBloat ? "Bloatware" : isSys ? "System" : "User";
            string notes = isCore
                ? "Core Android or emulator component (keep enabled)"
                : hasBloatNote
                    ? bloatNote!
                    : isSys ? "Preinstalled system package" : "Installed user app / game";

            result.Add(new EmulatorPackageItem
            {
                PackageName = pkg,
                Category = category,
                Notes = notes,
                IsSystem = isSys,
                IsDisabled = isDisabled,
                IsRecommendedBloat = isBloat,
                IsProtectedCore = isCore,
                IsChecked = isBloat && !isDisabled,
            });
        }

        return (true, result, "");
    }

    public async Task<(bool Ok, string Message)> RemoveOrModifyPackageAsync(
        string adbExe,
        string serial,
        string packageName,
        string action)
    {
        if (string.IsNullOrWhiteSpace(packageName) || !IsValidPackageName(packageName))
            return (false, "Invalid Android package identifier.");

        if (IsProtectedCore(packageName) && !string.Equals(action, "enable", StringComparison.OrdinalIgnoreCase))
            return (false, $"Skipped '{packageName}': core Android/emulator package.");

        string cleanAction = action.ToLowerInvariant();
        string msg = "";
        bool ok = await SafetyPolicy.Instance.RunAsync($"ADB {cleanAction}: {packageName}", async () =>
        {
            var r = await RemoveOrModifyPackageDirectAsync(adbExe, serial, packageName, cleanAction);
            msg = r.Message;
            return r;
        });

        return (ok, SafetyPolicy.Instance.DryRun ? $"[DRY RUN] Would run '{cleanAction}' on {packageName}." : msg);
    }

    internal async Task<(bool Ok, string Message)> RemoveOrModifyPackageDirectAsync(
        string adbExe,
        string serial,
        string packageName,
        string cleanAction)
    {
        if (string.IsNullOrWhiteSpace(packageName) || !IsValidPackageName(packageName))
            return (false, "Invalid Android package identifier.");

        if (IsProtectedCore(packageName) && !string.Equals(cleanAction, "enable", StringComparison.OrdinalIgnoreCase))
            return (false, $"Skipped '{packageName}': core Android/emulator package.");

        if (cleanAction == "uninstall")
        {
            var (c1, o1, e1) = await ProcessRunner.RunAsync(adbExe, $"-s {serial} uninstall {packageName}", 20000);
            string t1 = (o1 + " " + e1).Trim();
            if (c1 == 0 && t1.Contains("Success", StringComparison.OrdinalIgnoreCase))
                return (true, $"Uninstalled {packageName}.");

            var (c2, o2, e2) = await ProcessRunner.RunAsync(adbExe, $"-s {serial} shell pm uninstall -k --user 0 {packageName}", 20000);
            string t2 = (o2 + " " + e2).Trim();
            if (c2 == 0 && t2.Contains("Success", StringComparison.OrdinalIgnoreCase))
                return (true, $"Removed {packageName} for user 0.");

            var (c3, o3, e3) = await ProcessRunner.RunAsync(adbExe, $"-s {serial} shell pm disable-user --user 0 {packageName}", 15000);
            string t3 = (o3 + " " + e3).Trim();
            if (c3 == 0 && t3.Contains("disabled", StringComparison.OrdinalIgnoreCase))
                return (true, $"Disabled {packageName} (ROM protected from uninstall).");

            return (false, $"Could not remove {packageName}: {(!string.IsNullOrWhiteSpace(t2) ? t2 : t1)}");
        }

        if (cleanAction == "disable")
        {
            var (c, o, err) = await ProcessRunner.RunAsync(adbExe, $"-s {serial} shell pm disable-user --user 0 {packageName}", 15000);
            string t = (o + " " + err).Trim();
            bool success = c == 0 && t.Contains("disabled", StringComparison.OrdinalIgnoreCase);
            return (success, success ? $"Disabled {packageName}." : t);
        }

        if (cleanAction == "enable")
        {
            var (c, o, err) = await ProcessRunner.RunAsync(adbExe, $"-s {serial} shell pm enable {packageName}", 15000);
            string t = (o + " " + err).Trim();
            bool success = c == 0 && t.Contains("enabled", StringComparison.OrdinalIgnoreCase);
            return (success, success ? $"Enabled {packageName}." : t);
        }

        if (cleanAction == "force_stop")
        {
            var (c, o, err) = await ProcessRunner.RunAsync(adbExe, $"-s {serial} shell am force-stop {packageName}", 12000);
            string t = (o + " " + err).Trim();
            return (c == 0, c == 0 ? $"Stopped {packageName}." : t);
        }

        return (false, $"Unsupported ADB action: {cleanAction}");
    }

    public async Task<(bool Ok, string Message)> TrimAndroidCachesAsync(string adbExe, string serial)
    {
        if (string.IsNullOrWhiteSpace(adbExe) || string.IsNullOrWhiteSpace(serial))
            return (false, "Connect to an ADB emulator first.");

        string msg = "";
        bool ok = await SafetyPolicy.Instance.RunAsync($"Trim emulator caches ({serial})", async () =>
        {
            var r = await TrimAndroidCachesDirectAsync(adbExe, serial);
            msg = r.Message;
            return r;
        });

        return (ok, SafetyPolicy.Instance.DryRun ? $"[DRY RUN] Would run `pm trim-caches 4G` on {serial}." : msg);
    }

    internal async Task<(bool Ok, string Message)> TrimAndroidCachesDirectAsync(string adbExe, string serial)
    {
        if (string.IsNullOrWhiteSpace(adbExe) || string.IsNullOrWhiteSpace(serial))
            return (false, "Connect to an ADB emulator first.");

        var (c, o, err) = await ProcessRunner.RunAsync(adbExe, $"-s {serial} shell pm trim-caches 4G", 20000);
        string t = (o + " " + err).Trim();
        return (c == 0, c == 0
            ? $"Trimmed Android application caches on {serial}."
            : (string.IsNullOrWhiteSpace(t) ? $"Exited with code {c}." : t));
    }

    private static bool IsProtectedCore(string pkg) =>
        ProtectedExact.Contains(pkg) ||
        ProtectedPrefixes.Any(p => pkg.StartsWith(p, StringComparison.OrdinalIgnoreCase));

    private static bool IsValidPackageName(string pkg) =>
        Regex.IsMatch(pkg, @"^[A-Za-z0-9._-]+$");

    private static HashSet<string> ParsePackageLines(string raw)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in raw.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string pkg = line.StartsWith("package:", StringComparison.OrdinalIgnoreCase)
                ? line["package:".Length..].Trim()
                : line.Trim();
            if (!string.IsNullOrWhiteSpace(pkg)) set.Add(pkg);
        }
        return set;
    }

    private static string NormalizeEndpoint(string input)
    {
        string s = input.Trim();
        if (int.TryParse(s, out int portOnly) && portOnly is >= 1 and <= 65535)
            return $"127.0.0.1:{portOnly}";
        return Regex.IsMatch(s, @"^[A-Za-z0-9.\-]+:\d{1,5}$") ? s : "";
    }

    private sealed record RawAdbDevice(string Serial, string State);

    private static async Task<List<RawAdbDevice>> ListRawDevicesAsync(string adbExe)
    {
        var list = new List<RawAdbDevice>();
        var (code, outText, _) = await ProcessRunner.RunAsync(adbExe, "devices", 6000);
        if (code != 0) return list;

        foreach (var line in outText.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase)) continue;
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
                list.Add(new RawAdbDevice(parts[0], parts[1]));
        }
        return list;
    }

    private static (bool AdbEnabled, List<(string Key, string DisplayName, int Port, int Cpus, int RamMb)> Instances) ParseBlueStacksConf(string confPath)
    {
        bool adbEnabled = false;
        var map = new Dictionary<string, (string? Name, int? Port, int? Cpus, int? Ram)>(StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (var rawLine in File.ReadLines(confPath))
            {
                string line = rawLine.Trim();
                if (string.IsNullOrEmpty(line)) continue;

                int eq = line.IndexOf('=');
                if (eq <= 0) continue;

                string key = line[..eq].Trim();
                string val = line[(eq + 1)..].Trim().Trim('"');

                if (string.Equals(key, "bst.enable_adb_access", StringComparison.OrdinalIgnoreCase))
                {
                    adbEnabled = val == "1";
                    continue;
                }

                if (!key.StartsWith("bst.instance.", StringComparison.OrdinalIgnoreCase))
                    continue;

                string rest = key["bst.instance.".Length..];
                int dot = rest.IndexOf('.');
                if (dot <= 0) continue;

                string instKey = rest[..dot];
                string prop = rest[(dot + 1)..];
                map.TryGetValue(instKey, out var cur);

                if (string.Equals(prop, "display_name", StringComparison.OrdinalIgnoreCase))
                    cur.Name = val;
                else if (string.Equals(prop, "status.adb_port", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, out int sp) && sp > 0)
                    cur.Port = sp;
                else if (string.Equals(prop, "adb_port", StringComparison.OrdinalIgnoreCase) && cur.Port is null && int.TryParse(val, out int p) && p > 0)
                    cur.Port = p;
                else if (string.Equals(prop, "cpus", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, out int c))
                    cur.Cpus = c;
                else if (string.Equals(prop, "ram", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, out int r))
                    cur.Ram = r;

                map[instKey] = cur;
            }
        }
        catch { }

        var instances = map.Select(kv => (
            kv.Key,
            string.IsNullOrWhiteSpace(kv.Value.Name) ? kv.Key : kv.Value.Name!,
            kv.Value.Port ?? 5555,
            kv.Value.Cpus ?? 0,
            kv.Value.Ram ?? 0)).ToList();

        return (adbEnabled, instances);
    }

    private static string? ResolveAdbExe(string? installDir)
    {
        if (!string.IsNullOrWhiteSpace(installDir))
        {
            string hd = Path.Combine(installDir, "HD-Adb.exe");
            if (File.Exists(hd)) return hd;
            string adb = Path.Combine(installDir, "adb.exe");
            if (File.Exists(adb)) return adb;
        }
        return FindFallbackAdbExe();
    }

    private static string? FindFallbackAdbExe()
    {
        string sdk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Android\Sdk\platform-tools\adb.exe");
        if (File.Exists(sdk)) return sdk;
        foreach (var candidate in new[]
        {
            @"C:\Program Files\BlueStacks_nxt\HD-Adb.exe",
            @"C:\Program Files\BlueStacks_msi5\HD-Adb.exe",
        })
        {
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static HashSet<string> GetRunningPlayerDirectories()
    {
        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in new[] { "HD-Player", "Bluestacks" })
        {
            foreach (var p in Process.GetProcessesByName(name))
            {
                try
                {
                    string? path = p.MainModule?.FileName;
                    if (!string.IsNullOrWhiteSpace(path))
                    {
                        string? dir = Path.GetDirectoryName(path);
                        if (!string.IsNullOrWhiteSpace(dir)) dirs.Add(NormalizeDir(dir));
                    }
                }
                catch { }
                finally { p.Dispose(); }
            }
        }
        return dirs;
    }

    private static string NormalizeDir(string d) =>
        d.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static string? ReadRegString(RegistryHive hive, string subKey, string valueName)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var k = baseKey.OpenSubKey(subKey);
            return k?.GetValue(valueName)?.ToString();
        }
        catch { return null; }
    }

    private static string ParseAndroidMemInfo(string raw)
    {
        double totalKb = 0, availKb = 0;
        foreach (var line in raw.Split('\n'))
        {
            var m = Regex.Match(line, @"^(MemTotal|MemAvailable):\s+(\d+)\s+kB", RegexOptions.IgnoreCase);
            if (!m.Success) continue;
            if (m.Groups[1].Value.Equals("MemTotal", StringComparison.OrdinalIgnoreCase))
                double.TryParse(m.Groups[2].Value, out totalKb);
            else
                double.TryParse(m.Groups[2].Value, out availKb);
        }
        if (totalKb <= 0) return "Memory: --";
        double usedMb = (totalKb - availKb) / 1024.0;
        return $"Android RAM: {usedMb:N0} / {totalKb / 1024.0:N0} MB";
    }

    private static string ParseAndroidDf(string raw)
    {
        var parts = raw.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 5 ? $"/data Free: {parts[3]} of {parts[1]} ({parts[4]} used)" : "Storage: --";
    }

    private static string ParseAndroidWm(string raw)
    {
        var lines = raw.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.Length > 0 ? string.Join(" | ", lines) : "Display: --";
    }
}
