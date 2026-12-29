using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json;
using System.Text.RegularExpressions;
using Aether.Models;
using Aether.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Win32;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Aether.Pages;

public sealed partial class GameProfilesPage : Page, INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public SafetyPolicy Safety => SafetyPolicy.Instance;
    public ObservableCollection<GameProfile> Items { get; } = new();

    private const string KernelNote = "Keep to per-app settings (GPU preference, fullscreen optimizations, priority, shader cache). Avoid driver or anticheat service tweaks.";
    private const string AppCompatKey = @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers";
    private const string GpuPrefsKey = @"Software\Microsoft\DirectX\UserGpuPreferences";
    private const string GameBarKey = @"Software\Microsoft\GameBar";
    private const string IfeoKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";

    private readonly List<GameProfile> _catalog = new();
    private GameProfile? _sel;
    private bool _syncing, _isBusy;

    public GameProfile? Selected
    {
        get => _sel;
        set
        {
            _sel = value;
            R(nameof(Selected)); R(nameof(HasSelection)); R(nameof(IsCustomSelected));
            R(nameof(AntiCheatBadge)); R(nameof(LocationDisplay));
            LoadSelectedControls();
        }
    }
    public bool IsBusy
    {
        get => _isBusy;
        set { _isBusy = value; R(nameof(IsBusy)); R(nameof(IsNotBusy)); R(nameof(IsListEmpty)); }
    }
    public bool IsNotBusy => !IsBusy;
    public bool HasSelection => _sel is not null;
    public bool IsCustomSelected => _sel is { IsCustom: true };
    public bool IsListEmpty => !IsBusy && Items.Count == 0;
    public string AntiCheatBadge => _sel is null ? "" : _sel.AntiCheat.ToUpperInvariant();
    public string LocationDisplay => _sel?.LocationText ?? "";
    private void R(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));

    public GameProfilesPage() => InitializeComponent();

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        MotionHelper.PlayEntrance(this);
        await ScanLibraryAsync();
    }

    private async void Rescan_Click(object sender, RoutedEventArgs e) => await ScanLibraryAsync();
    private void FocusSearch_Invoked(Microsoft.UI.Xaml.Input.KeyboardAccelerator sender, Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        Search.Focus(FocusState.Programmatic);
        args.Handled = true;
    }

    private async Task ScanLibraryAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var discovered = await Task.Run(BuildCatalogAndDetect);
            _catalog.Clear();
            _catalog.AddRange(discovered);
            ApplyFilter();
        }
        finally { IsBusy = false; }
    }

    private static List<GameProfile> BuildCatalogAndDetect()
    {
        var list = new List<GameProfile>
        {
            new() { Id = "valorant", Name = "VALORANT", Studio = "Riot Games", Engine = "Unreal Engine | dx11", AntiCheat = "Riot Vanguard", ExeCandidates = new[] { "VALORANT-Win64-Shipping.exe", "VALORANT.exe" }, Guidance = "Built-in guidance: Vanguard runs at kernel level. " + KernelNote },
            new() { Id = "cs2", Name = "Counter-Strike 2", Studio = "Valve", Engine = "Source 2 | Vulkan or dx11", AntiCheat = "VAC", ExeCandidates = new[] { "cs2.exe" }, Guidance = "Built-in guidance: VAC is user-mode, though third-party platforms (FACEIT) use kernel clients. " + KernelNote },
            new() { Id = "fortnite", Name = "Fortnite", Studio = "Epic Games", Engine = "Unreal Engine 5 | dx12", AntiCheat = "EasyAntiCheat", ExeCandidates = new[] { "FortniteClient-Win64-Shipping.exe" }, Guidance = "Built-in guidance: EasyAntiCheat checks for tampering. " + KernelNote },
            new() { Id = "apex", Name = "Apex Legends", Studio = "Respawn Entertainment", Engine = "Source (modified) | dx11", AntiCheat = "EasyAntiCheat", ExeCandidates = new[] { "r5apex.exe", "r5apex_dx12.exe" }, Guidance = "Built-in guidance: EasyAntiCheat is active. " + KernelNote },
            new() { Id = "bluestacks", Name = "Free Fire (BlueStacks 5)", Studio = "Garena", Engine = "Unity | emulated on BlueStacks 5", AntiCheat = "Garena + emulator checks", ExeCandidates = new[] { "HD-Player.exe" }, Guidance = "Built-in guidance: runs inside BlueStacks 5. Tune GPU preference, fullscreen optimizations, and BlueStacks cores/RAM." },
        };

        var detectedInstalls = DiscoverInstalledGames();
        foreach (var (name, studio, installDir, exePath) in detectedInstalls)
        {
            var match = list.FirstOrDefault(g =>
                g.Name.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                name.Contains(g.Name, StringComparison.OrdinalIgnoreCase));

            if (match is not null)
            {
                if (!string.IsNullOrWhiteSpace(installDir)) match.InstallPath = installDir;
                if (!string.IsNullOrWhiteSpace(exePath)) match.ExecutablePath = exePath;
                else if (!string.IsNullOrWhiteSpace(installDir))
                    match.ExecutablePath = FindExeInDir(installDir, match.ExeCandidates) ?? "";
                if (match.State == GameState.NotOptimized && match.IsDetected) match.State = GameState.Ready;
            }
            else
            {
                list.Add(new GameProfile
                {
                    Id = "detected:" + name.ToLowerInvariant(),
                    Name = name,
                    Studio = string.IsNullOrWhiteSpace(studio) ? "Installed Game" : studio,
                    Engine = "Auto-detected install",
                    AntiCheat = "Standard",
                    InstallPath = installDir,
                    ExecutablePath = exePath,
                    State = GameState.Ready,
                    Guidance = "Auto-detected from local game library. Applies Windows GPU High-Performance preference, Fullscreen Optimizations, and CPU priority."
                });
            }
        }

        // BlueStacks 5 detection
        try
        {
            using var bs = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\BlueStacks_nxt");
            var dir = bs?.GetValue("InstallDir")?.ToString();
            if (!string.IsNullOrWhiteSpace(dir))
            {
                var bsItem = list.First(g => g.Id == "bluestacks");
                bsItem.InstallPath = dir;
                var exe = Path.Combine(dir, "HD-Player.exe");
                if (File.Exists(exe)) bsItem.ExecutablePath = exe;
                if (bsItem.State == GameState.NotOptimized) bsItem.State = GameState.Ready;
            }
        }
        catch { }

        // Custom user-added games + restore saved configs
        var settings = SettingsService.Instance.Data;
        foreach (var cg in settings.CustomGames)
        {
            if (list.Any(g => g.Id.Equals(cg.Id, StringComparison.OrdinalIgnoreCase))) continue;
            list.Add(new GameProfile
            {
                Id = cg.Id,
                Name = cg.Name,
                Studio = string.IsNullOrWhiteSpace(cg.Studio) ? "Custom Profile" : cg.Studio,
                Engine = string.IsNullOrWhiteSpace(cg.Engine) ? "User Executable" : cg.Engine,
                AntiCheat = cg.AntiCheat,
                InstallPath = cg.InstallPath,
                ExecutablePath = cg.ExecutablePath,
                IsCustom = true,
                State = GameState.Ready,
                Guidance = "Custom game executable added by user. Applies Windows GPU High-Performance preference, Fullscreen Optimizations, and CPU priority."
            });
        }

        foreach (var g in list)
        {
            if (settings.GameConfigs.TryGetValue(g.Id, out var cfg))
            {
                g.RenderingMode = cfg.RenderingMode;
                g.ResWidth = cfg.ResWidth;
                g.ResHeight = cfg.ResHeight;
                g.FpsLimit = cfg.FpsLimit;
                g.ReflexMode = cfg.ReflexMode;
                g.CpuPriority = cfg.CpuPriority;
                g.PowerPlanMode = cfg.PowerPlanMode;
                g.DisableFullscreenOpt = cfg.DisableFullscreenOpt;
                g.RunAsAdmin = cfg.RunAsAdmin;
                if (!string.IsNullOrWhiteSpace(cfg.ExecutablePath) && File.Exists(cfg.ExecutablePath))
                    g.ExecutablePath = cfg.ExecutablePath;
                if (cfg.Optimized) g.State = GameState.Optimized;
                else if (g.IsDetected) g.State = GameState.Ready;
            }
        }

        return list;
    }

    private static List<(string Name, string Studio, string InstallDir, string ExePath)> DiscoverInstalledGames()
    {
        var results = new List<(string, string, string, string)>();

        // 1. Steam libraries
        try
        {
            string? steamPath = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")?.GetValue("SteamPath")?.ToString()
                             ?? Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam")?.GetValue("InstallPath")?.ToString();
            if (!string.IsNullOrWhiteSpace(steamPath) && Directory.Exists(steamPath))
            {
                var libDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.Combine(steamPath, "steamapps") };
                string vdf = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
                if (File.Exists(vdf))
                {
                    foreach (Match m in Regex.Matches(File.ReadAllText(vdf), @"""path""\s+""([^""]+)"""))
                        libDirs.Add(Path.Combine(m.Groups[1].Value.Replace(@"\\", @"\"), "steamapps"));
                }
                foreach (var lib in libDirs.Where(Directory.Exists))
                {
                    foreach (var acf in Directory.EnumerateFiles(lib, "appmanifest_*.acf"))
                    {
                        try
                        {
                            string text = File.ReadAllText(acf);
                            string name = Regex.Match(text, @"""name""\s+""([^""]+)""").Groups[1].Value;
                            string dirName = Regex.Match(text, @"""installdir""\s+""([^""]+)""").Groups[1].Value;
                            if (string.IsNullOrWhiteSpace(name) || name.Contains("Steamworks", StringComparison.OrdinalIgnoreCase)) continue;
                            string fullDir = Path.Combine(lib, "common", dirName);
                            if (Directory.Exists(fullDir))
                            {
                                string exe = FindMainGameExe(fullDir) ?? "";
                                results.Add((name, "Steam", fullDir, exe));
                            }
                        }
                        catch { }
                    }
                }
            }
        }
        catch { }

        // 2. Epic Games manifests
        try
        {
            string epicDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests");
            if (Directory.Exists(epicDir))
            {
                foreach (var item in Directory.EnumerateFiles(epicDir, "*.item"))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(File.ReadAllText(item));
                        var root = doc.RootElement;
                        string name = root.TryGetProperty("DisplayName", out var dn) ? dn.GetString() ?? "" : "";
                        string loc = root.TryGetProperty("InstallLocation", out var il) ? il.GetString() ?? "" : "";
                        string exeRel = root.TryGetProperty("LaunchExecutable", out var le) ? le.GetString() ?? "" : "";
                        if (!string.IsNullOrWhiteSpace(name) && Directory.Exists(loc))
                        {
                            string exe = !string.IsNullOrWhiteSpace(exeRel) && File.Exists(Path.Combine(loc, exeRel))
                                ? Path.Combine(loc, exeRel) : (FindMainGameExe(loc) ?? "");
                            results.Add((name, "Epic Games", loc, exe));
                        }
                    }
                    catch { }
                }
            }
        }
        catch { }

        // 3. Riot Client installs
        try
        {
            string riotJson = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Riot Games\RiotClientInstalls.json");
            if (File.Exists(riotJson))
            {
                string valDir = Path.Combine(Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\", @"Riot Games\VALORANT\live");
                if (Directory.Exists(valDir))
                    results.Add(("VALORANT", "Riot Games", valDir, FindExeInDir(valDir, new[] { "VALORANT-Win64-Shipping.exe", "VALORANT.exe" }) ?? ""));
            }
        }
        catch { }

        return results;
    }

    private static string? FindExeInDir(string dir, string[] candidates)
    {
        try
        {
            foreach (var c in candidates)
            {
                var found = Directory.EnumerateFiles(dir, c, new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).FirstOrDefault();
                if (found is not null) return found;
            }
        }
        catch { }
        return null;
    }

    private static string? FindMainGameExe(string dir)
    {
        try
        {
            var exes = Directory.EnumerateFiles(dir, "*.exe", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true })
                .Where(p =>
                {
                    string fn = Path.GetFileName(p);
                    return !fn.Contains("unins", StringComparison.OrdinalIgnoreCase)
                        && !fn.Contains("crash", StringComparison.OrdinalIgnoreCase)
                        && !fn.Contains("redist", StringComparison.OrdinalIgnoreCase)
                        && !fn.Contains("setup", StringComparison.OrdinalIgnoreCase)
                        && !SafetyPolicy.ProtectedProcesses.Any(pp => pp.Equals(fn, StringComparison.OrdinalIgnoreCase));
                })
                .OrderByDescending(p => new FileInfo(p).Length)
                .FirstOrDefault();
            return exes;
        }
        catch { return null; }
    }

    private void ApplyFilter()
    {
        string? prevId = Selected?.Id;
        string q = Search.Text?.Trim() ?? "";
        var rows = _catalog.Where(g => q.Length == 0 || g.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || g.Studio.Contains(q, StringComparison.OrdinalIgnoreCase));
        rows = SortCombo.SelectedIndex == 1 ? rows.OrderByDescending(g => g.State).ThenBy(g => g.Name) : rows.OrderBy(g => g.Name);
        Items.Clear();
        foreach (var g in rows) Items.Add(g);
        if (prevId is not null) List.SelectedItem = Items.FirstOrDefault(g => g.Id == prevId);
        R(nameof(IsListEmpty));
    }

    private void LoadSelectedControls()
    {
        if (Selected is not { } g) return;
        _syncing = true;
        try
        {
            RenderCombo.SelectedIndex = Math.Clamp(g.RenderingMode, 0, 2);
            WidthBox.Value = g.ResWidth > 0 ? g.ResWidth : 1920;
            HeightBox.Value = g.ResHeight > 0 ? g.ResHeight : 1080;
            FpsBox.Value = Math.Max(0, g.FpsLimit);
            ReflexCombo.SelectedIndex = Math.Clamp(g.ReflexMode, 0, 2);
            PriorityCombo.SelectedIndex = Math.Clamp(g.CpuPriority, 0, 2);
            PowerPlanCombo.SelectedIndex = Math.Clamp(g.PowerPlanMode, 0, 1);
            FullscreenCheck.IsChecked = g.DisableFullscreenOpt;
            AdminCheck.IsChecked = g.RunAsAdmin;
        }
        finally { _syncing = false; }
    }

    private void SaveSelectedConfig()
    {
        if (_syncing || !IsLoaded || Selected is not { } g) return;
        g.RenderingMode = Math.Max(0, RenderCombo.SelectedIndex);
        g.ResWidth = double.IsNaN(WidthBox.Value) ? 1920 : WidthBox.Value;
        g.ResHeight = double.IsNaN(HeightBox.Value) ? 1080 : HeightBox.Value;
        g.FpsLimit = double.IsNaN(FpsBox.Value) ? 0 : FpsBox.Value;
        g.ReflexMode = Math.Max(0, ReflexCombo.SelectedIndex);
        g.CpuPriority = Math.Max(0, PriorityCombo.SelectedIndex);
        g.PowerPlanMode = Math.Max(0, PowerPlanCombo.SelectedIndex);
        g.DisableFullscreenOpt = FullscreenCheck.IsChecked == true;
        g.RunAsAdmin = AdminCheck.IsChecked == true;

        SettingsService.Instance.Data.GameConfigs[g.Id] = new SavedGameConfig
        {
            RenderingMode = g.RenderingMode,
            ResWidth = g.ResWidth,
            ResHeight = g.ResHeight,
            FpsLimit = g.FpsLimit,
            ReflexMode = g.ReflexMode,
            CpuPriority = g.CpuPriority,
            PowerPlanMode = g.PowerPlanMode,
            DisableFullscreenOpt = g.DisableFullscreenOpt,
            RunAsAdmin = g.RunAsAdmin,
            Optimized = g.State == GameState.Optimized,
            ExecutablePath = g.ExecutablePath,
        };
        SettingsService.Instance.Save();
    }

    private void Setting_Changed(object sender, SelectionChangedEventArgs e) => SaveSelectedConfig();
    private void Number_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args) => SaveSelectedConfig();
    private void Check_Changed(object sender, RoutedEventArgs e) => SaveSelectedConfig();

    private void Search_TextChanged(AutoSuggestBox s, AutoSuggestBoxTextChangedEventArgs e) { if (IsLoaded) ApplyFilter(); }
    private void Sort_Changed(object sender, SelectionChangedEventArgs e) { if (IsLoaded) ApplyFilter(); }
    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e) => Selected = List.SelectedItem as GameProfile;
    private void Scan_Click(object sender, RoutedEventArgs e) => MainWindow.Instance?.NavigateTo("agent");

    private async void BrowseExe_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } g || MainWindow.Instance is null) return;
        var file = await PickExeAsync();
        if (file is null) return;
        g.ExecutablePath = file.Path;
        g.InstallPath = Path.GetDirectoryName(file.Path) ?? "";
        if (g.State == GameState.NotOptimized) g.State = GameState.Ready;
        SaveSelectedConfig();
        R(nameof(LocationDisplay));
    }

    private async void AddGame_Click(object sender, RoutedEventArgs e)
    {
        if (MainWindow.Instance is null) return;
        var file = await PickExeAsync();
        if (file is null) return;
        string name = Path.GetFileNameWithoutExtension(file.Name);
        string id = "custom:" + file.Path.ToLowerInvariant();
        if (_catalog.Any(x => x.Id == id)) { List.SelectedItem = Items.FirstOrDefault(x => x.Id == id); return; }

        var entry = new CustomGameEntry
        {
            Id = id, Name = name, Studio = "Custom Game", Engine = "Windows Executable",
            AntiCheat = "Standard", ExecutablePath = file.Path, InstallPath = Path.GetDirectoryName(file.Path) ?? ""
        };
        SettingsService.Instance.Data.CustomGames.Add(entry);
        SettingsService.Instance.Save();

        await ScanLibraryAsync();
        List.SelectedItem = Items.FirstOrDefault(x => x.Id == id);
    }

    private static async Task<Windows.Storage.StorageFile?> PickExeAsync()
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".exe");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(MainWindow.Instance));
        return await picker.PickSingleFileAsync();
    }

    private async void AutoTune_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } g) return;
        SaveSelectedConfig();
        MainWindow.Instance?.NavigateTo("agent");
        await AgentOrchestrator.Instance.SendAsync(
            $"Analyze and safely optimize my system for {g.Name} ({g.Engine}, anti-cheat: {g.AntiCheat}). " +
            $"Current settings: Priority={(PriorityCombo.SelectedItem)}, PowerPlan={(PowerPlanCombo.SelectedItem)}, " +
            $"DisableFullscreenOptimizations={g.DisableFullscreenOpt}, FPSLimit={g.FpsLimit}. " +
            $"Executable: {(string.IsNullOrWhiteSpace(g.ExecutablePath) ? "not located" : g.ExecutablePath)}.");
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } g) return;
        SaveSelectedConfig();

        bool ok = await SafetyPolicy.Instance.RunAsync($"Apply profile: {g.Name}", async () =>
        {
            var notes = new List<string>();
            if (!string.IsNullOrWhiteSpace(g.ExecutablePath))
            {
                string exeName = Path.GetFileName(g.ExecutablePath);
                if (SafetyPolicy.ProtectedProcesses.Any(p => p.Equals(exeName, StringComparison.OrdinalIgnoreCase)))
                    return (false, $"Refused to modify protected anticheat executable {exeName}.");

                // 1. Windows Graphics High Performance preference (HKCU - no Admin needed)
                using (var gpu = Registry.CurrentUser.CreateSubKey(GpuPrefsKey, true))
                {
                    var prevGpu = gpu.GetValue(g.ExecutablePath);
                    gpu.SetValue(g.ExecutablePath, "GpuPreference=2;", RegistryValueKind.String);
                    string pathCopy = g.ExecutablePath;
                    RollbackService.Instance.Push($"{g.Name} GPU preference", () =>
                    {
                        using var rg = Registry.CurrentUser.CreateSubKey(GpuPrefsKey, true);
                        if (prevGpu is null) rg.DeleteValue(pathCopy, false); else rg.SetValue(pathCopy, prevGpu, RegistryValueKind.String);
                        return Task.FromResult((true, ""));
                    });
                }
                notes.Add("GPU High Performance");

                // 2. AppCompatFlags\Layers (HKCU - no Admin needed)
                var flags = new List<string>();
                if (g.DisableFullscreenOpt) flags.Add("DISABLEDXMAXIMIZEDWINDOWEDMODE");
                if (g.RunAsAdmin) flags.Add("RUNASADMIN");
                using (var compat = Registry.CurrentUser.CreateSubKey(AppCompatKey, true))
                {
                    var prevCompat = compat.GetValue(g.ExecutablePath);
                    if (flags.Count > 0)
                        compat.SetValue(g.ExecutablePath, "~ " + string.Join(" ", flags), RegistryValueKind.String);
                    else
                        compat.DeleteValue(g.ExecutablePath, false);
                    string pathCopy = g.ExecutablePath;
                    RollbackService.Instance.Push($"{g.Name} Compatibility flags", () =>
                    {
                        using var rc = Registry.CurrentUser.CreateSubKey(AppCompatKey, true);
                        if (prevCompat is null) rc.DeleteValue(pathCopy, false); else rc.SetValue(pathCopy, prevCompat, RegistryValueKind.String);
                        return Task.FromResult((true, ""));
                    });
                }
                if (flags.Count > 0) notes.Add(string.Join("+", flags));

                // 3. IFEO CPU Priority (requires Admin)
                if (g.CpuPriority > 0)
                {
                    int prioVal = g.CpuPriority == 2 ? 3 : 6; // 3 = High, 6 = Above Normal
                    try
                    {
                        using var perf = Registry.LocalMachine.CreateSubKey($@"{IfeoKey}\{exeName}\PerfOptions", true);
                        var prevPrio = perf.GetValue("CpuPriorityClass");
                        perf.SetValue("CpuPriorityClass", prioVal, RegistryValueKind.DWord);
                        notes.Add($"CPU Priority ({(prioVal == 3 ? "High" : "Above Normal")})");
                        RollbackService.Instance.Push($"{g.Name} CPU Priority", () =>
                        {
                            using var rp = Registry.LocalMachine.CreateSubKey($@"{IfeoKey}\{exeName}\PerfOptions", true);
                            if (prevPrio is null) rp.DeleteValue("CpuPriorityClass", false); else rp.SetValue("CpuPriorityClass", prevPrio, RegistryValueKind.DWord);
                            return Task.FromResult((true, ""));
                        });
                    }
                    catch (UnauthorizedAccessException)
                    {
                        notes.Add("CPU Priority skipped (needs Admin)");
                    }
                }
            }
            else
            {
                notes.Add("No .exe selected (applied Game Mode / power plan only)");
            }

            // 4. Enable Windows Game Mode (HKCU)
            using (var gb = Registry.CurrentUser.CreateSubKey(GameBarKey, true))
                gb.SetValue("AutoGameModeEnabled", 1, RegistryValueKind.DWord);
            notes.Add("Windows Game Mode ON");

            // 5. Power plan if requested
            if (g.PowerPlanMode == 1)
            {
                var pwr = await PowerControlService.ActivatePlanAsync(PowerControlService.HighPerfGuid, "High performance");
                notes.Add(pwr.Ok ? "High Performance plan" : pwr.Message);
            }

            return (true, string.Join(" · ", notes));
        });

        if (ok)
        {
            g.State = GameState.Optimized;
            SaveSelectedConfig();
        }
    }

    private async void Reset_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } g) return;
        if (!SafetyPolicy.Instance.DryRun && !await UI.ConfirmAsync(XamlRoot, $"Reset \"{g.Name}\" profile?",
            "Remove per-executable GPU preference, compatibility flags, and IFEO CPU priority from Windows Registry?", "Reset Profile"))
            return;

        bool ok = await SafetyPolicy.Instance.RunAsync($"Reset profile: {g.Name}", () =>
        {
            if (!string.IsNullOrWhiteSpace(g.ExecutablePath))
            {
                using (var gpu = Registry.CurrentUser.CreateSubKey(GpuPrefsKey, true))
                    gpu.DeleteValue(g.ExecutablePath, false);
                using (var compat = Registry.CurrentUser.CreateSubKey(AppCompatKey, true))
                    compat.DeleteValue(g.ExecutablePath, false);
                try
                {
                    string exeName = Path.GetFileName(g.ExecutablePath);
                    using var perf = Registry.LocalMachine.OpenSubKey($@"{IfeoKey}\{exeName}\PerfOptions", true);
                    perf?.DeleteValue("CpuPriorityClass", false);
                }
                catch { }
            }
            return Task.FromResult((true, "Reverted per-executable GPU, compatibility, and priority settings."));
        });

        if (ok)
        {
            g.State = g.IsDetected ? GameState.Ready : GameState.NotOptimized;
            SaveSelectedConfig();
        }
    }

    private async void ClearCache_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } g) return;
        if (!SafetyPolicy.Instance.DryRun && !await UI.ConfirmAsync(XamlRoot, "Clear global GPU shader caches?",
            "Deletes cached DirectX, NVIDIA DXCache, and AMD DxCache files across your user profile. Games will rebuild shaders on next launch.",
            "Clear Shader Cache"))
            return;

        IsBusy = true;
        try
        {
            await SafetyPolicy.Instance.RunAsync($"Clear shader cache: {g.Name}", () => Task.Run(() =>
            {
                var dirs = new[]
                {
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "D3DSCache"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"NVIDIA\DXCache"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"AMD\DxCache"),
                };
                int n = 0;
                foreach (var dir in dirs.Where(Directory.Exists))
                    foreach (var f in Directory.EnumerateFiles(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
                        try { File.Delete(f); n++; } catch { }
                return (true, $"{n} shader cache files removed. Games rebuild this cache on next launch.");
            }));
        }
        finally { IsBusy = false; }
    }

    private async void RemoveCustom_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { IsCustom: true } g) return;
        if (!await UI.ConfirmAsync(XamlRoot, $"Remove custom profile \"{g.Name}\"?",
            "Removes this custom game entry and its saved preferences from Amber.", "Remove"))
            return;
        var data = SettingsService.Instance.Data;
        data.CustomGames.RemoveAll(c => string.Equals(c.Id, g.Id, StringComparison.OrdinalIgnoreCase));
        data.GameConfigs.Remove(g.Id);
        SettingsService.Instance.Save();
        Selected = null;
        await ScanLibraryAsync();
    }
}
