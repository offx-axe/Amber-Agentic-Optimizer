[README.md](https://github.com/user-attachments/files/36955418/README.md)
<div align="center">

<img src="docs/images/amber-hero-banner.png" alt="Amber — Agentic Windows PC Optimizer" width="100%" />

<br />

[![Windows](https://img.shields.io/badge/Windows-10%20%2F%2011-0B0B10?style=for-the-badge&logo=windows&logoColor=F59E0B&labelColor=07070A)](Aether.csproj)
[![.NET 8](https://img.shields.io/badge/.NET-8.0-0B0B10?style=for-the-badge&logo=dotnet&logoColor=F59E0B&labelColor=07070A)](Aether.csproj)
[![WinUI 3](https://img.shields.io/badge/WinUI%203-WinAppSDK%202.7-0B0B10?style=for-the-badge&labelColor=07070A)](App.xaml)
[![AI Providers](https://img.shields.io/badge/AI-NVIDIA%20NIM%20%2B%20Gemini-F59E0B?style=for-the-badge&labelColor=07070A)](Services/AgentOrchestrator.cs)
[![Architecture](https://img.shields.io/badge/Arch-x64%20%7C%20ARM64-0B0B10?style=for-the-badge&labelColor=07070A)](Aether.csproj)
[![Version](https://img.shields.io/badge/Version-v1.4.2-22C55E?style=for-the-badge&labelColor=07070A)](MainWindow.xaml)

<p>
  <a href="#interface-overview">Interface</a> •
  <a href="#core-capabilities">Capabilities</a> •
  <a href="#ai-agent--24-native-tools">AI Agent</a> •
  <a href="#architecture--safety-model">Safety Model</a> •
  <a href="#build--publish">Build &amp; Publish</a> •
  <a href="#project-structure">Project Structure</a>
</p>

</div>

---

**Amber** (`Amber · Agentic Optimizer`, built under the `Aether` root namespace by **kaiser**) is a native **WinUI 3 / .NET 8** desktop optimization suite for Windows 10 & 11. It combines real-time hardware sensor telemetry, deterministic registry/Win32/network tuning, BlueStacks & MSI App Player ADB management, and a dual-provider AI agent (**NVIDIA NIM** + **Google Gemini**) gated by an anticheat allowlist, **Dry-Run** simulation, and a **LIFO session rollback** engine.

---

## Interface Overview

<div align="center">
  <img src="docs/images/amber-ui-showcase.png" alt="Amber WinUI 3 Smoked Acrylic Workspace & AI Tool Approval Overview" width="100%" />
  <br />
  <sub><em>Illustrated UI showcase of Amber's Smoked-Acrylic WinUI 3 shell (<code>MainWindow</code>, <code>DashboardPage</code>, and <code>AgentConsolePage</code> tool-approval flow) using the <code>AmberPrecisionTheme</code> obsidian &amp; <code>#F59E0B</code> palette.</em></sub>
</div>

### Key UX Highlights
- **Smoked-Acrylic Desktop Shell** — Custom `SmokedAcrylicBackdrop` with deep obsidian surfaces (`#07070A`), subtle hairline borders, and zero-glare `#F59E0B` amber accents.
- **Persistent Top Safety Bar** — Instant breadcrumb navigation (`Amber › <Page>`), `Stop Agent` abort button, `Run as Admin` UAC relaunch, `LIVE` / `DRY-RUN` mode toggle, and `Supervised` / `Smart Auto` / `Full Control` policy switcher.
- **Zero-Fabrication Telemetry** — Backed by `LibreHardwareMonitorLib 0.9.6` and native Win32/NT fallbacks; unavailable hardware sensors cleanly render `--` instead of mocked readings.
- **Session-Aware Controls** — Every page tracks real Windows state on load and records reversible pre-change snapshots directly into `RollbackService`.

---

## Core Capabilities

<div align="center">
  <img src="docs/images/amber-modules-grid.png" alt="Amber 8 Core Optimization Subsystems" width="100%" />
</div>

<br />

| Module | Page | Underlying Services & APIs | What It Controls |
| :--- | :--- | :--- | :--- |
| **Dashboard** | `DashboardPage` | `DashboardViewModel`, `TelemetryService`, `ActivityLog` | 1500 ms CPU/GPU/RAM/Disk strip, 4 baseline optimization checks, Quick Actions, thermal alert badge, and `Scan with AI`. |
| **System Telemetry** | `TelemetryPage` | `HardwareSensorHub` (`LibreHardwareMonitorLib`), `NtQuerySystemInformation`, `CallNtPowerInformation` | Per-core load, clock & temp; GPU load, core/mem clock, hot spot, fan RPM, wattage & VRAM; Drive SMART health, temp & wear %. |
| **Performance & IRQ** | `PerformancePage` | `PowerControlService`, `TimerResolutionService`, `HardwareInterruptService`, `ProcessBoosterService` | Power schemes (`Ultimate`, `Balanced`, `Power saver`), Core Parking, Boost Mode, PCIe ASPM, `0.5 ms` timer resolution (`NtSetTimerResolution`), PCI **MSI Mode** & `DevicePriority`, ProBalance-style `AboveNormal` focus booster. |
| **RAM Cleaner** | `RamCleanerPage` | `RamCleanerService` (`psapi.dll`, `ntdll.dll`, `kernel32.dll`) | Per-process `EmptyWorkingSet` trim (skips OS/anticheat processes), `SetSystemFileCacheSize` trim, NT Standby & Modified page list purging, and threshold-based Auto-Clean (`85%` default). |
| **Input & Tweaks** | `SystemInputPage` | `SystemTweaksService` (`SystemParametersInfo`, table-driven `RegSpec`) | DPI-aware **MarkC 1:1** mouse curve, keyboard repeat delay/speed, menu delay, `Win32PrioritySeparation` (`0x02`/`0x26`/`0x28`), `HAGS`, `Game Mode`, Windowed Optimizations, `MPO`, `HVCI`, `GameDVR`, global `FSO`, NTFS 8.3 & `TRIM`, memory compression, privacy & NVIDIA telemetry. |
| **Debloating & Health** | `StoragePage` | `StoragePage`, `SystemTweaksService` | Cache cleanup (`D3DSCache`, Temp, Windows Update, Delivery Optimization, Chrome/Edge, WER, Thumbnails), AppX bloat removal, hibernation/fast startup toggles, and `DISM /Online /Cleanup-Image /CheckHealth`. |
| **Networking** | `NetworkingPage` | `NetworkControlService`, `Ping` | Live `1.1.1.1` ping/jitter/loss sparkline, DNS latency benchmark & switcher (`Cloudflare`, `Google`, `Quad9`, `DHCP`), Nagle disable, Interrupt Moderation, DNS cache tuning, QoS gaming/reserve, Low Latency profile, SMB unthrottling, TCP RSC, and NIC EEE. |
| **Services & Startup** | `ServicesPage`, `StartupPage` | `ServiceController`, `SettingsService`, `Registry` | 26 curated service guides, dependency tree, `OriginalServiceStartTypes` preservation, anticheat lock, `HKCU`/`HKLM` `Run` + `StartupApproved` toggle, and Explorer's 10-second boot delay removal. |
| **Game Profiles** | `GameProfilesPage` | `GameProfilesPage`, `SettingsService` | Built-in guidance for **VALORANT**, **CS2**, **Fortnite**, **Apex Legends**, and **Free Fire (BlueStacks 5)**; auto-discovers Steam, Epic Games & custom executables for per-app DirectX GPU preference, FSO, and IFEO CPU priority. |
| **Emulator ADB** | `EmulatorAdbPage` | `AdbBridgeService` (`HD-Adb.exe` / `adb.exe`) | Detects **BlueStacks 5**, **MSI App Player 5**, and **BlueStacks 4**; enables ADB in `bluestacks.conf`; inspects Android telemetry; trims caches; removes/disables emulator bloat while protecting system & Play packages. |
| **Restore & Rollback** | `RestorePointsPage` | `RollbackService`, `ProcessRunner` (`Checkpoint-Computer`) | Queries Windows System Restore points, creates new VSS checkpoints, and executes reverse-order LIFO rollback for all reversible changes from the active session. |

---

## Architecture & Safety Model

<div align="center">
  <img src="docs/images/amber-architecture.png" alt="Amber System Architecture & SafetyPolicy Pipeline" width="100%" />
</div>

### Protected Anticheat Allowlist (`SafetyPolicy`)
Amber treats competitive kernel and user-mode anticheat stacks as **immutable**. `SafetyPolicy.FindProtectedMention` and `SafetyPolicy.IsProtectedService` inspect AI tool arguments, raw PowerShell scripts, service actions, RAM trimming, and foreground priority boosting — refusing any operation that targets protected components:

- **Protected Processes:** `vgc.exe`, `vgtray.exe`, `vanguard.exe`, `EasyAntiCheat.exe`, `EasyAntiCheat_EOS.exe`, `BEService.exe`, `EAAntiCheat.GameService.exe`, `FACEITClient.exe`, `faceit.exe`, `ESEA.exe`, `GameGuard.des`, `xigncode.exe`
- **Protected Services:** `vgc`, `vgk`, `EasyAntiCheat`, `EasyAntiCheatSys`, `EasyAntiCheat_EOS`, `BEService`, `BEDaisy`, `FACEIT`, `FACEITService`, `EABackgroundService`, `EAAntiCheatService`

### Execution & Autonomy Controls
| Control | Options | Behavior |
| :--- | :--- | :--- |
| **Autonomy Mode** | `Supervised` *(default)* | Prompts for explicit `Approve & Run` / `Deny` confirmation on every AI tool call. |
| | `Smart Auto` | Runs the 11 read-only diagnostic tools automatically; prompts before any mutating tool. |
| | `Full Control` | Executes both diagnostic and mutating tool calls autonomously (still gated by `SafetyPolicy` & `Dry-Run`). |
| **Execution Mode** | `LIVE` vs `DRY-RUN` | In `DRY-RUN`, all mutations and agent writes are simulated and logged to `ActivityLog` without touching Windows. |
| **Session Rollback** | `RollbackService` | Records pre-change registry, power plan, service startup, and PCI MSI values on an in-session LIFO stack for one-click reversal. |
| **Credential Storage** | `PasswordVault` | NVIDIA NIM keys, Google Gemini keys, and KeyAuth credentials are stored per-user in **Windows Credential Locker**, never in plaintext JSON. |

---

## AI Agent & 24 Native Tools

`AgentOrchestrator` supports two pluggable LLM backends with **multimodal screenshot analysis** (`image_url` / `inline_data`), structured tool calling (capped at 8 tool turns per request for safety), and live cancellation via `Stop Agent`:

- **NVIDIA NIM (OpenAI-Compatible)** — Defaults to `nvidia/nemotron-3.5-super-vl-120b-a12b` with SSE streaming, configurable `reasoning_effort` (`low`, `medium`, `high`, `none`), `max_tokens`, `seed`, custom Invoke URL, and quick presets (`nemotron-3.5-lightning-30b-a3b`, `mistralai/mistral-large-4-1t-a52b`, `minimaxai/minimax-m3.1-flash`, `moonshotai/kimi-k3.1-pro`).
- **Google Gemini** — Defaults to `gemini-2.5-flash` via the Generative Language `v1beta` `generateContent` endpoint with native function declarations.

<details>
<summary><strong>Inspect all 24 AI Agent Tools (11 Read-Only Diagnostics + 13 Reversible Mutations)</strong></summary>

#### Read-Only Diagnostic Tools (11)
| Tool | Purpose |
| :--- | :--- |
| `get_system_telemetry` | Reads live CPU/GPU/RAM/Disk telemetry, temperatures, clocks, SMART health, power plan, and timer resolution. |
| `get_memory_status` | Reads physical memory, system cache, commit, kernel memory, and top 10 processes by working set. |
| `get_system_tweaks_status` | Reads DPI, RAM, MarkC 1:1, HAGS/GameMode/Windowed/MPO/HVCI, BCDEdit timers, scheduler, NTFS, and telemetry states. |
| `get_hardware_msi` | Scans `HKLM\SYSTEM\CurrentControlSet\Enum\PCI` for MSI-capable GPU and Network controllers. |
| `get_network_status` | Pings `1.1.1.1` and reads Nagle, Interrupt Moderation, DNS cache, QoS, Low Latency, SMB, RSC, and NIC EEE state. |
| `get_storage_status` | Inspects system drive capacity and reclaimable cache sizes (`d3d`, `temp`, `wu`). |
| `list_services` | Lists Windows services with running state, startup type, and anticheat protection flags. |
| `list_startup_apps` | Lists `HKCU` and `HKLM` `Run` entries and `StartupApproved` states. |
| `list_restore_points` | Queries Windows System Restore points via PowerShell `Get-ComputerRestorePoint`. |
| `check_windows_health` | Verifies OS component store integrity via `DISM /Online /Cleanup-Image /CheckHealth`. |
| `adb_list_emulators` | Discovers BlueStacks / MSI App Player instances, `bluestacks.conf` ADB flags, device telemetry, and installed packages. |

#### Mutating & Optimization Tools (13)
| Tool | Purpose |
| :--- | :--- |
| `set_power_plan` | Switches Windows power scheme (`ultimate`, `high`, `balanced`, `powersaver`). |
| `set_cpu_power_setting` | Adjusts `core_parking_min`, `boost_mode`, `pcie_aspm`, `idle_disable`, or `timer_resolution_ms`. |
| `set_system_tweak` | Applies or reverts 24 named `SystemTweaksService` registry/SPI/BCDEdit optimizations. |
| `manage_service` | Runs `start`, `stop`, `manual`, `disable`, or `restore` on non-protected services. |
| `set_network_tweak` | Toggles `nagle`, `interrupt_moderation`, `dns_cache`, `qos_gaming`, `qos_bw`, `low_latency`, `smb_throttle`, `tcp_rsc`, or `nic_eee`. |
| `set_dns_servers` | Applies `cloudflare`, `google`, `quad9`, or resets active interfaces to `dhcp`. |
| `clean_storage_targets` | Clears safe cache subsets (`d3d`, `temp`, `wu`, `browser`). |
| `clean_ram` | Executes working-set trimming, Standby/Modified list purging, and System File Cache trimming. |
| `set_msi_mode` | Configures PCI `MSISupported` and `DevicePriority` (`default`, `low`, `normal`, `high`) for GPU/NIC devices. |
| `set_foreground_boost` | Toggles dynamic `AboveNormal` priority boosting for focused foreground apps. |
| `adb_manage_emulator` | Runs `enable_adb_config`, `connect`, `trim_caches`, `uninstall`, `disable`, `enable`, or `force_stop` on emulator packages. |
| `create_restore_point` | Creates a Windows System Restore checkpoint (`MODIFY_SETTINGS`). |
| `run_powershell` | Executes custom PowerShell commands guarded by `SafetyPolicy.FindProtectedMention`. |

</details>

---

## Build & Publish

### Prerequisites
- **OS:** Windows 10 (build `17763` / `19041`+) or Windows 11 (`x64` or `ARM64`)
- **SDK:** [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) with Windows App SDK `2.7.0` / Windows SDK Build Tools (`10.0.26100.4654`)
- **Privileges:** Standard user works for read-only telemetry and `HKCU` tweaks; **Administrator** elevation is required for `HKLM` registry writes, PCI MSI interrupts, `powercfg`, NT Standby List purging, service control, `DISM`, and restore point creation.

### Build from Source

```powershell
# Restore dependencies
dotnet restore Aether.csproj

# Debug build (x64)
dotnet build Aether.csproj -c Debug -p:Platform=x64

# Run
dotnet run --project Aether.csproj -p:Platform=x64
```

### Standalone Single-File Release Publish

Using the included publish profile ([`Standalone-win-x64.pubxml`](Properties/PublishProfiles/Standalone-win-x64.pubxml)):

```powershell
dotnet publish Aether.csproj /p:PublishProfile=Standalone-win-x64
```

Outputs a compressed, self-contained single-file executable (`Amber.exe`) to `publish\win-x64\`.

### Runtime Configuration & Keys
1. **Authentication Gate:** Sign in or activate via the `KeyAuthGate` (`KeyAuth v1.2`) on first launch.
2. **AI Provider Setup:** Open **Settings** (`Ctrl+,`), choose **NVIDIA NIM** or **Google Gemini**, paste your API key, click **Save Key to Vault**, and verify connectivity with **Test Key**.
3. **App Data Path:** Non-secret preferences, game profile configs, and service restore snapshots are persisted in `%LocalAppData%\Aether\settings.json` (and crash logs in `%LocalAppData%\Aether\crash.log`).

---

## Project Structure

> **Naming Note:** The display product, executable, and UI brand are **Amber** (`AssemblyName = Amber`), while the C# root namespace, `.csproj` filename, asset filenames, and `%LocalAppData%\Aether` config directory retain the internal **Aether** identifier.

```text
Amber/
├── Aether.csproj                     # .NET 8 + WinUI 3 / Windows App SDK 2.7 project file
├── App.xaml / App.xaml.cs            # Application entry point & global exception logging
├── MainWindow.xaml(.cs)              # Smoked-acrylic shell, navigation, safety topbar & KeyAuth host
├── Assets/                           # Bundled app icons & branding (Aether.ico, AetherIcon.png, etc.)
├── Controls/                         # Custom XAML controls (TickBar, WrapPanel)
├── Models/                           # ObservableBase, NavEntry, ChatItem, Telemetry & GameProfile models
├── Pages/                            # 14 WinUI 3 feature pages (Dashboard, Telemetry, AI Agent, Tweaks...)
├── Properties/PublishProfiles/       # Self-contained win-x64 single-file publish profile
├── Services/                         # AgentOrchestrator, SafetyPolicy, RollbackService, Telemetry, ADB, KeyAuth...
├── Themes/AmberPrecisionTheme.xaml   # Obsidian + #F59E0B design tokens, typography & control styles
├── ViewModels/DashboardViewModel.cs  # 1500 ms telemetry polling & optimization overview state
├── Views/KeyAuthGate.xaml(.cs)       # KeyAuth v1.2 login, license activation & registration overlay
└── docs/images/                      # GitHub README visual assets (excluded from app publish output)
```
