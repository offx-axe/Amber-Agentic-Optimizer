using System.Text.Json;

namespace Aether.Services;

public sealed class SavedGameConfig
{
    public int RenderingMode { get; set; }
    public double ResWidth { get; set; } = 1920;
    public double ResHeight { get; set; } = 1080;
    public double FpsLimit { get; set; }
    public int ReflexMode { get; set; }
    public int CpuPriority { get; set; }
    public int PowerPlanMode { get; set; }
    public bool DisableFullscreenOpt { get; set; } = true;
    public bool RunAsAdmin { get; set; }
    public bool Optimized { get; set; }
    public string ExecutablePath { get; set; } = "";
}

public sealed class CustomGameEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Studio { get; set; } = "";
    public string Engine { get; set; } = "";
    public string AntiCheat { get; set; } = "None / Unknown";
    public string ExecutablePath { get; set; } = "";
    public string InstallPath { get; set; } = "";
}

public sealed class AetherSettings
{
    public int AutonomyIndex { get; set; } // 0 = Supervised, 1 = Smart Auto, 2 = Full Control
    public bool DryRun { get; set; }
    public bool AutoRamCleanEnabled { get; set; }
    public int AutoRamCleanThresholdPct { get; set; } = 85;
    public bool ForegroundBoostEnabled { get; set; }
    public double CpuTempThresholdC { get; set; } = 85;
    public double GpuTempThresholdC { get; set; } = 85;
    public int ProviderIndex { get; set; } // 0 = NVIDIA NIM, 1 = Gemini
    public int KeyAuthTabIndex { get; set; } // 0 = Sign In, 1 = License Key, 2 = Register
    public bool KeyAuthRemember { get; set; } = true;
    public bool KeyAuthAutoSignIn { get; set; }
    public string NvidiaInvokeUrl { get; set; } = "https://integrate.api.nvidia.com/v1/chat/completions";
    public string NvidiaModel { get; set; } = "nvidia/nemotron-3.5-super-vl-120b-a12b";
    public string NvidiaReasoningEffort { get; set; } = "low";
    public bool NvidiaStream { get; set; } = true;
    public int NvidiaMaxTokens { get; set; } = 16384;
    public int NvidiaSeed { get; set; }
    public string GeminiModel { get; set; } = "gemini-2.5-flash";
    public Dictionary<string, string> OriginalServiceStartTypes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, SavedGameConfig> GameConfigs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<CustomGameEntry> CustomGames { get; set; } = new();
}

/// <summary>Persists user settings, original service snapshots, and game profile configs in %LocalAppData%\Aether\settings.json.</summary>
public sealed class SettingsService
{
    public static SettingsService Instance { get; } = new();

    private static readonly string SettingsDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Aether");
    private static readonly string SettingsPath = Path.Combine(SettingsDir, "settings.json");
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private readonly object _lock = new();
    public AetherSettings Data { get; }

    private SettingsService()
    {
        Data = Load();
    }

    private static AetherSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                var loaded = JsonSerializer.Deserialize<AetherSettings>(json);
                if (loaded is not null)
                {
                    loaded.OriginalServiceStartTypes = new Dictionary<string, string>(
                        loaded.OriginalServiceStartTypes ?? new(), StringComparer.OrdinalIgnoreCase);
                    loaded.GameConfigs = new Dictionary<string, SavedGameConfig>(
                        loaded.GameConfigs ?? new(), StringComparer.OrdinalIgnoreCase);
                    loaded.CustomGames ??= new();
                    if (string.IsNullOrWhiteSpace(loaded.NvidiaInvokeUrl)) loaded.NvidiaInvokeUrl = "https://integrate.api.nvidia.com/v1/chat/completions";
                    if (string.IsNullOrWhiteSpace(loaded.NvidiaModel)) loaded.NvidiaModel = "nvidia/nemotron-3.5-super-vl-120b-a12b";
                    if (string.IsNullOrWhiteSpace(loaded.NvidiaReasoningEffort)) loaded.NvidiaReasoningEffort = "low";
                    if (loaded.NvidiaMaxTokens <= 0) loaded.NvidiaMaxTokens = 16384;
                    if (string.IsNullOrWhiteSpace(loaded.GeminiModel)) loaded.GeminiModel = "gemini-2.5-flash";
                    if (loaded.CpuTempThresholdC < 50 || loaded.CpuTempThresholdC > 105) loaded.CpuTempThresholdC = 85;
                    if (loaded.GpuTempThresholdC < 50 || loaded.GpuTempThresholdC > 105) loaded.GpuTempThresholdC = 85;
                    return loaded;
                }
            }
        }
        catch { }
        return new AetherSettings();
    }

    public void Save()
    {
        lock (_lock)
        {
            try
            {
                Directory.CreateDirectory(SettingsDir);
                File.WriteAllText(SettingsPath, JsonSerializer.Serialize(Data, JsonOpts));
            }
            catch { }
        }
    }

    public void RecordOriginalServiceStartTypeIfMissing(string serviceName, string startType)
    {
        lock (_lock)
        {
            if (Data.OriginalServiceStartTypes.ContainsKey(serviceName)) return;
            Data.OriginalServiceStartTypes[serviceName] = startType;
        }
        Save();
    }

    public string? GetOriginalServiceStartType(string serviceName)
    {
        lock (_lock)
        {
            return Data.OriginalServiceStartTypes.TryGetValue(serviceName, out var st) ? st : null;
        }
    }
}
