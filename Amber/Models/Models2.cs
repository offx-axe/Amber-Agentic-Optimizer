namespace Aether.Models;

public sealed class CoreRow : ObservableBase
{
    private double _percent;
    private string _text = "--";
    private string _clock = "--";
    private string _temp = "--";
    public string Name { get; set; } = "";
    public double Percent { get => _percent; set => Set(ref _percent, value); }
    public string PercentText { get => _text; set => Set(ref _text, value); }
    public string ClockText { get => _clock; set => Set(ref _clock, value); }
    public string TempText { get => _temp; set => Set(ref _temp, value); }
}

public enum ToolState { Running, AwaitingApproval, Done, Denied, Failed }

public sealed class ChatItem : ObservableBase
{
    private ToolState _state;
    private string _text = "";
    private string _reasoning = "";
    private string _output = "";
    private string _imageLabel = "";

    public bool IsUser { get; set; }
    public bool IsTool { get; set; }
    public string Text { get => _text; set => Set(ref _text, value); }
    public string Reasoning { get => _reasoning; set { if (Set(ref _reasoning, value)) Raise(nameof(HasReasoning)); } }
    public bool HasReasoning => !string.IsNullOrWhiteSpace(_reasoning);
    public string ImageLabel { get => _imageLabel; set { if (Set(ref _imageLabel, value)) Raise(nameof(HasImage)); } }
    public bool HasImage => !string.IsNullOrWhiteSpace(_imageLabel);
    public string ToolName { get; set; } = "";
    public string Reason { get; set; } = "";
    public string Script { get; set; } = "";
    public string Output { get => _output; set { if (Set(ref _output, value)) Raise(nameof(HasOutput)); } }
    public bool HasOutput => !string.IsNullOrWhiteSpace(_output);
    public ToolState State { get => _state; set { if (Set(ref _state, value)) { Raise(nameof(StateText)); Raise(nameof(IsAwaiting)); } } }
    public bool IsAssistant => !IsUser && !IsTool;
    public bool IsAwaiting => State == ToolState.AwaitingApproval;
    public string StateText => State switch { ToolState.Running => "RUNNING", ToolState.AwaitingApproval => "AWAITING APPROVAL", ToolState.Done => "DONE", ToolState.Denied => "DENIED", _ => "FAILED" };
}

public enum GameState { NotOptimized, Ready, Optimized }

public sealed class GameProfile : ObservableBase
{
    private GameState _state = GameState.NotOptimized;
    private string _installPath = "";
    private string _exePath = "";
    private int _renderingMode;
    private double _resWidth = 1920;
    private double _resHeight = 1080;
    private double _fpsLimit;
    private int _reflexMode;
    private int _cpuPriority;
    private int _powerPlanMode;
    private bool _disableFullscreenOpt = true;
    private bool _runAsAdmin;

    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Studio { get; set; } = "";
    public string Engine { get; set; } = "";
    public string AntiCheat { get; set; } = "";
    public string Guidance { get; set; } = "";
    public string[] ExeCandidates { get; set; } = Array.Empty<string>();
    public bool IsCustom { get; set; }

    public string InstallPath { get => _installPath; set { if (Set(ref _installPath, value)) { Raise(nameof(IsDetected)); Raise(nameof(LocationText)); } } }
    public string ExecutablePath { get => _exePath; set { if (Set(ref _exePath, value)) { Raise(nameof(IsDetected)); Raise(nameof(LocationText)); } } }
    public bool IsDetected => !string.IsNullOrWhiteSpace(_exePath) || !string.IsNullOrWhiteSpace(_installPath);
    public string LocationText => !string.IsNullOrWhiteSpace(_exePath) ? _exePath : !string.IsNullOrWhiteSpace(_installPath) ? _installPath : "Not detected on disk — browse for executable or apply system-level settings";

    public int RenderingMode { get => _renderingMode; set => Set(ref _renderingMode, value); }
    public double ResWidth { get => _resWidth; set => Set(ref _resWidth, value); }
    public double ResHeight { get => _resHeight; set => Set(ref _resHeight, value); }
    public double FpsLimit { get => _fpsLimit; set => Set(ref _fpsLimit, value); }
    public int ReflexMode { get => _reflexMode; set => Set(ref _reflexMode, value); }
    public int CpuPriority { get => _cpuPriority; set => Set(ref _cpuPriority, value); }
    public int PowerPlanMode { get => _powerPlanMode; set => Set(ref _powerPlanMode, value); }
    public bool DisableFullscreenOpt { get => _disableFullscreenOpt; set => Set(ref _disableFullscreenOpt, value); }
    public bool RunAsAdmin { get => _runAsAdmin; set => Set(ref _runAsAdmin, value); }

    public GameState State { get => _state; set { if (Set(ref _state, value)) Raise(nameof(StateText)); } }
    public string StateText => State switch { GameState.Optimized => "OPTIMIZED", GameState.Ready => "DETECTED", _ => "NOT OPTIMIZED" };
    public string Glyph => "\uE7FC";
    public override string ToString() => $"{Name} — {StateText}";
}

public sealed class ServiceItem
{
    public string Name { get; set; } = "";
    public string Display { get; set; } = "";
    public bool IsRunning { get; set; }
    public string StartType { get; set; } = "";
    public string OriginalStartType { get; set; } = "";
    public string ServiceType { get; set; } = "";
    public bool CanStop { get; set; }
    public bool IsProtected { get; set; }
    public string Dependencies { get; set; } = "";
    public string Guidance { get; set; } = "";
    public string StatusText => IsRunning ? "RUNNING" : "STOPPED";
    public bool CanStart => !IsRunning && !IsProtected;
    public bool CanStopNow => IsRunning && CanStop && !IsProtected;
    public override string ToString() => $"{Display} ({Name}) — {StatusText}";
}

public sealed class StartupItem : ObservableBase
{
    private bool _enabled = true;
    public string Name { get; set; } = "";
    public string Publisher { get; set; } = "";
    public string Command { get; set; } = "";
    public string Source { get; set; } = "";
    public string ApprovalSubKey { get; set; } = "";
    public bool RequiresAdmin => Source.StartsWith("HKLM", StringComparison.OrdinalIgnoreCase) || Source.Contains("All", StringComparison.OrdinalIgnoreCase);
    public bool IsEnabled { get => _enabled; set => Set(ref _enabled, value); }
}

public sealed class CleanupTarget : ObservableBase
{
    private long _bytes = -1; private bool _checked = true;
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string[] Paths { get; set; } = Array.Empty<string>();
    public string PathsSummary => Paths.Length == 0 ? "" : string.Join("\n", Paths);
    public long Bytes { get => _bytes; set { if (Set(ref _bytes, value)) Raise(nameof(SizeText)); } }
    public bool IsChecked { get => _checked; set => Set(ref _checked, value); }
    public string SizeText => Bytes < 0 ? "--" : Format(Bytes);
    public static string Format(long b) => b >= 1L << 30 ? $"{b / 1073741824.0:0.0} GB" : b >= 1L << 20 ? $"{b / 1048576.0:0.0} MB" : b >= 1024 ? $"{b / 1024.0:0} KB" : $"{b} B";
}

public sealed class AppxBloatItem : ObservableBase
{
    private bool _checked;
    public string Name { get; set; } = "";
    public string PackageFullName { get; set; } = "";
    public string Description { get; set; } = "";
    public bool IsChecked { get => _checked; set => Set(ref _checked, value); }
}

public sealed class DnsEntry : ObservableBase
{
    private string _latency = "--";
    public string Name { get; set; } = "";
    public string Ip { get; set; } = "";
    public string Latency { get => _latency; set => Set(ref _latency, value); }
}

public sealed record RestoreItem
{
    public RestoreItem(string description, string time, string kind, string sequence)
    {
        Description = description;
        Time = time;
        Kind = kind;
        Sequence = sequence;
    }

    public string Description { get; }
    public string Time { get; }
    public string Kind { get; }
    public string Sequence { get; }
    public override string ToString() => $"{Description} ({Time})";
}

public sealed class RamProcessItem
{
    public int Pid { get; set; }
    public string Name { get; set; } = "";
    public double WorkingSetMb { get; set; }
    public bool IsProtected { get; set; }
    public bool CanTrim => !IsProtected;
    public string PidText => $"PID {Pid}";
    public string MbText => $"{WorkingSetMb:F1} MB";
}

public sealed class EmulatorInstanceItem : ObservableBase
{
    private bool _adbEnabledInConf;
    private bool _isProcessRunning;
    private bool _isConnected;
    private string _deviceSerial = "";

    public string EngineId { get; set; } = "";
    public string EngineName { get; set; } = "";
    public string InstanceKey { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string AdbExePath { get; set; } = "";
    public string ConfPath { get; set; } = "";
    public string PlayerExePath { get; set; } = "";
    public int Port { get; set; } = 5555;
    public int Cpus { get; set; }
    public int RamMb { get; set; }

    public string Endpoint => $"127.0.0.1:{Port}";
    public bool AdbEnabledInConf { get => _adbEnabledInConf; set { if (Set(ref _adbEnabledInConf, value)) Raise(nameof(StatusText)); } }
    public bool IsProcessRunning { get => _isProcessRunning; set { if (Set(ref _isProcessRunning, value)) Raise(nameof(StatusText)); } }
    public bool IsConnected { get => _isConnected; set { if (Set(ref _isConnected, value)) Raise(nameof(StatusText)); } }
    public string DeviceSerial { get => _deviceSerial; set => Set(ref _deviceSerial, value); }

    public string SpecLine => Cpus > 0 && RamMb > 0 ? $"{Endpoint} | {Cpus} vCPU | {RamMb} MB RAM" : Endpoint;
    public string StatusText => IsConnected ? "CONNECTED" : !AdbEnabledInConf ? "ADB OFF IN CONF" : IsProcessRunning ? "READY" : "OFFLINE";
    public override string ToString() => $"{EngineName}: {DisplayName} ({Endpoint})";
}

public sealed class EmulatorPackageItem : ObservableBase
{
    private bool _checked;
    public string PackageName { get; set; } = "";
    public string Category { get; set; } = "User";
    public string Notes { get; set; } = "";
    public bool IsSystem { get; set; }
    public bool IsDisabled { get; set; }
    public bool IsRecommendedBloat { get; set; }
    public bool IsProtectedCore { get; set; }
    public bool IsChecked { get => _checked; set => Set(ref _checked, value); }
    public string KindBadge => IsDisabled ? "DISABLED" : IsRecommendedBloat ? "BLOAT" : IsSystem ? "SYSTEM" : "USER";
}

public sealed class PciMsiDeviceItem : ObservableBase
{
    private bool _msiEnabled;
    private int _priorityIndex;

    public string DeviceName { get; set; } = "";
    public string Category { get; set; } = "";
    public string PciRegPath { get; set; } = "";
    public bool MsiSupportedKeyExists { get; set; }
    public bool MsiEnabled { get => _msiEnabled; set { if (Set(ref _msiEnabled, value)) Raise(nameof(StatusLabel)); } }
    public int PriorityIndex { get => _priorityIndex; set => Set(ref _priorityIndex, value); } // 0=Default, 1=Low, 2=Normal, 3=High
    public string StatusLabel => MsiEnabled ? $"MSI ON | {(PriorityIndex == 3 ? "HIGH" : PriorityIndex == 2 ? "NORMAL" : PriorityIndex == 1 ? "LOW" : "DEFAULT")}" : "LINE IRQ";
}
