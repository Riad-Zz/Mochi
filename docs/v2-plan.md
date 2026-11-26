# SysMonitor 2.0 — Master Implementation Plan & Roadmap

> **Project:** SysMonitor — Local-First Windows System Monitoring & Analytics Application  
> **Baseline:** SysMonitor v1.0 (`net8.0-windows`, 3-Layer Clean Architecture + SQLite WAL + WPF-UI)  
> **Source Specification:** [version2.md](file:///e:/A%20Journey/Web%20DeV/SysMonitor/docs/version2.md)  
> **v1.0 Reference Docs:** [plan.md](file:///e:/A%20Journey/Web%20DeV/SysMonitor/docs/plan.md), [srs.md](file:///e:/A%20Journey/Web%20DeV/SysMonitor/docs/srs.md)

---

## 1. Executive Summary & v1.0 → v2.0 Evolution

**SysMonitor 2.0** expands the v1.0 monitoring foundation (System Pulse, Process Manager & Tree, Basic Usage Tracker, Resource Alerts, GPU Monitor, Git Bash Report Utility, and Utilities/Tray) with **Full Network Monitoring**, a **Unified Historical Resource & Event Timeline**, a **Digital Wellbeing-grade Application Usage Tracker**, **Battery & Power Analytics**, **Floating Mini Monitor & Interactive System Tray Popup**, **v2 Upgrades to Existing Modules**, and **Storage Analyzer + Statistical Resource Insights**.

### Priority & Phase Mapping (`docs/version2.md` Section 6)

| Priority | Feature Area (`version2.md`) | Target Phase | Phase Spec |
|---|---|---|---|
| **Core Eng.** | Telemetry Hub Refactor, Buffered Persistence, SQLite v3–v5 & Integrity/Retention | **Phase 1** | [phase-1.md](file:///e:/A%20Journey/Web%20DeV/SysMonitor/implementation/v2/phase-1.md) |
| **High** | Full Network Monitoring (Multi-adapter, Speed/Totals, History, Alerts, Dashboard Card) | **Phase 1** | [phase-1.md](file:///e:/A%20Journey/Web%20DeV/SysMonitor/implementation/v2/phase-1.md) |
| **High** | Battery & Power Monitoring (Charge/Health/Drain/Alerts/History/Desktop Fallback) | **Phase 2** | [phase-2.md](file:///e:/A%20Journey/Web%20DeV/SysMonitor/implementation/v2/phase-2.md) |
| **High** | Floating Mini Monitor (Overlay, Opacity, Click-Through, Layouts, Shared Loop) | **Phase 2** | [phase-2.md](file:///e:/A%20Journey/Web%20DeV/SysMonitor/implementation/v2/phase-2.md) |
| **High** | Enhanced System Tray Monitor (Click Popup, Dynamic CPU/RAM Icon, Live Tooltip) | **Phase 2** | [phase-2.md](file:///e:/A%20Journey/Web%20DeV/SysMonitor/implementation/v2/phase-2.md) |
| **High** | Historical Resource Analysis & Event Timeline (Zoomable Charts, Events, Date Compare) | **Phase 3** | [phase-3.md](file:///e:/A%20Journey/Web%20DeV/SysMonitor/implementation/v2/phase-3.md) |
| **High + Med** | Individual App Usage Tracker v2 (App Drilldown, Categories, Year/Custom, Icons, Dormant) | **Phase 4** | [phase-4.md](file:///e:/A%20Journey/Web%20DeV/SysMonitor/implementation/v2/phase-4.md) |
| **Medium** | Process Manager v2 (Location, Properties, Signatures, Copy Info, Peak History) | **Phase 5** | [phase-5.md](file:///e:/A%20Journey/Web%20DeV/SysMonitor/implementation/v2/phase-5.md) |
| **Medium** | Resource Alerts v2 (Per-Process Rules, Network/Battery Rules, Severity/Filters) | **Phase 5** | [phase-5.md](file:///e:/A%20Journey/Web%20DeV/SysMonitor/implementation/v2/phase-5.md) |
| **Medium** | Dashboard Customization, Hardware Compatibility & Privacy/Security Audit | **Phase 5** | [phase-5.md](file:///e:/A%20Journey/Web%20DeV/SysMonitor/implementation/v2/phase-5.md) |
| **Low** | Storage Analyzer & Smarter Statistical Resource Insights + Release QA | **Phase 6** | [phase-6.md](file:///e:/A%20Journey/Web%20DeV/SysMonitor/implementation/v2/phase-6.md) |

---

## 2. Phased Roadmap

```mermaid
flowchart LR
    P1["Phase 1: Core Hardening & Full Network Monitor"] --> P2["Phase 2: Battery, Floating Mini Monitor & Tray Popup"]
    P2 --> P3["Phase 3: Historical Timeline & Event Correlation"]
    P3 --> P4["Phase 4: Digital Wellbeing App Usage Tracker v2"]
    P4 --> P5["Phase 5: Module v2 Upgrades, Dashboard Custom & Security"]
    P5 --> P6["Phase 6: Storage Analyzer, Smart Insights & Release QA"]
```

---

## 3. Architecture & Technology Continuity

SysMonitor 2.0 preserves the v1.0 **3-layer clean architecture** (`SysMonitor.Core` → `SysMonitor.Infrastructure` → `SysMonitor.App`) and `.NET 8` runtime baseline without introducing unnecessary framework rewrites.

### 3.1 Existing Libraries Reused (Zero Extra Bloat)

| Component | v1.0 Package / API | v2.0 Expanded Role |
|---|---|---|
| **UI Shell & Tray** | `WPF-UI 4.3.0`, `WPF-UI.Tray 4.3.0`, `MahApps.Metro.IconPacks.Lucide 6.2.1` | Added `Network`, `Timeline`, `Battery` routes, `MiniMonitorWindow`, and dark `TrayPopupWindow` on tray left-click. |
| **Charts** | `LiveChartsCore.SkiaSharpView.WPF 2.2.0` | Network Up/Down dual-line graphs, zoomable/pannable historical timeline charts, per-app 24h distribution charts, category & file-type breakdowns. |
| **Win32 Interop** | `Microsoft.Windows.CsWin32 0.3.371` (`NativeMethods.txt`) | Extended with `GetSystemPowerStatus`, `CallNtPowerInformation`, `SHGetFileInfoW`, `DestroyIcon`, `ShellExecuteExW`, `WinVerifyTrust`, `GetWindowLongW`, `SetWindowLongW`. |
| **Hardware & Storage** | `Microsoft.Data.Sqlite 8.0.34`, `Dapper 2.1.100`, `CsvHelper 34.1.0`, `Hardware.Info 110.0.0.1` | Schema migrations v3–v5, buffered batch writes, CSV export for timeline/network/usage v2, optional `System.Management 8.0.1` explicit reference for WMI battery static capacity & disabled NIC fallback. |
| **Networking** | `System.Net.NetworkInformation` (`.NET 8` BCL) | Adapter discovery, IPv4/IPv6 inspection, link speed, byte-counter delta calculation, and `NetworkChange` events. |
| **Notifications & MVVM** | `Notification.Wpf 11.0.0`, `CommunityToolkit.Mvvm 8.4.2`, `Microsoft.Extensions.Hosting 8.0.1` | Extended toast templates for Network disconnect/reconnect and Battery Low/Critical/Full alerts. |

### 3.2 Shared Single-Loop Telemetry Hub (No Duplicate Polling)

To satisfy `version2.md` §4.1 (*avoid duplicate loops; reuse shared telemetry snapshots*):
- `TelemetryCoordinator` remains the **single 1-second timer owner**.
- Each tick fans out into isolated, fault-tolerant collectors (`ISystemMetricsProvider`, `INetworkMonitorService`, `IBatteryMonitorService`, optional slow-cadence `IGpuMonitorService` / `IProcessService`).
- Immutable unified telemetry frames (`TelemetryFrame` carrying `SystemSnapshot`, `NetworkSnapshot`, `BatterySnapshot`, and optional `GpuSummary`) are published to:
  1. `DashboardViewModel`
  2. `MiniMonitorViewModel` (UI-throttled to user's configured refresh frequency, e.g. 1s / 2s / 5s)
  3. `TrayMonitorService` (updates dynamic icon only on >= 2% change or pause toggle; updates popup when open)
  4. `IHistoryRecorderService` (accumulates into memory and flushes batched averages/peaks to SQLite every `15s`/`60s` instead of hitting disk every second)
  5. `IAlertEngine` (evaluates system, network, battery, and per-process rules).

---

## 4. Target Solution Extensions

```text
src/
├── SysMonitor.Core/
│   ├── Models/
│   │   ├── NetworkModels.cs             # NetworkAdapterSnapshot, NetworkSummary, NetworkUsageBucket
│   │   ├── BatteryModels.cs             # BatterySnapshot, BatteryHealthInfo, BatteryHistoryPoint
│   │   ├── TimelineModels.cs            # TimelineSample, SystemEventEntry, ProcessPeakSample, DateCompareSummary
│   │   ├── UsageV2Models.cs             # AppCategory, AppDetailStats, DormantAppInfo, CategoryUsageSummary
│   │   ├── MiniMonitorConfig.cs         # Layout mode, opacity, click-through, metrics flags, bounds
│   │   ├── DashboardLayoutConfig.cs     # Visible/ordered card metadata & column assignment
│   │   ├── ProcessAlertRule.cs          # Per-process threshold rule + Severity + Category
│   │   └── InsightModels.cs             # StorageNode, FileTypeStat, ResourceInsightCard
│   ├── Interfaces/                      # INetworkMonitorService, IBatteryMonitorService, IHistoryRepository, etc.
│   └── Services/
│       ├── NetworkDeltaCalculator.cs    # Sleep/overflow/adapter-switch safe delta math
│       ├── BatteryDrainEstimator.cs     # Rolling discharge rate & transition detection
│       ├── ResourceBaselineAnalyzer.cs  # Statistical mean/P95/z-score insights (Phase 6)
│       └── AlertEvaluationEngine.cs     # Extended for Network, Battery, Per-Process, Severity
├── SysMonitor.Infrastructure/
│   ├── NativeMethods.txt                # Expanded with Power, Shell, Authenticode, Window Style APIs
│   ├── Telemetry/
│   │   ├── WindowsNetworkMonitorService.cs
│   │   └── WindowsBatteryMonitorService.cs
│   ├── Storage/
│   │   ├── SqliteSchemaInitializer.cs   # Migrations v3, v4, v5 + PRAGMA quick_check recovery
│   │   ├── HistoryBufferedWriter.cs     # Batch rollup writer & retention pruning service
│   │   ├── SqliteNetworkRepository.cs
│   │   ├── SqliteTimelineRepository.cs
│   │   ├── SqliteBatteryRepository.cs
│   │   └── SqliteUsageRepository.cs     # Upgraded for Categories, Year/Custom, App Detail
│   ├── Processes/
│   │   ├── WindowsProcessMetadataService.cs # Async icon + Authenticode signature + FileVersionInfo cache
│   │   └── WindowsProcessService.cs     # Added Explorer/Properties shell helpers
│   └── Utilities/
│       └── WindowsStorageAnalyzerService.cs # Reparse-safe directory scanner & Recycle Bin delete
└── SysMonitor.App/
    ├── Controls/                        # Reorderable card host, MiniMeter, AppIconCache
    ├── Services/
    │   ├── TrayMonitorService.cs        # Extracted from MainWindow + dynamic icon generator
    │   ├── MiniMonitorController.cs     # Lifecycle, bounds persistence, WS_EX_TRANSPARENT helper
    │   └── NavigationService.cs         # Routes: Network, Timeline, Battery (plus Usage/Processes deep links)
    ├── Windows/
    │   ├── MiniMonitorWindow.xaml/.cs
    │   └── TrayPopupWindow.xaml/.cs
    ├── ViewModels/                      # NetworkVM, BatteryVM, TimelineVM, MiniMonitorVM, TrayPopupVM, StorageAnalyzerVM
    └── Views/                           # NetworkView, BatteryView, TimelineView, StorageAnalyzerView (in Utilities/Tools)
```

---

## 5. UI Navigation & UX Coherence

The `76px` Obsidian (`#0B0C0E`) left navigation rail scales cleanly (inside a subtle `ScrollViewer` for short screens) to host v2 routes while preserving v1 visual clarity:

| Order | Route | Icon (`Lucide`) | Notes |
|---|---|---|---|
| 1 | **Dashboard** | `LayoutGrid` | Customizable card order/visibility + Network & Battery overview + Smart Insights banner |
| 2 | **Processes** | `Menu` | Added Open Location, Properties, Publisher/Signature, Copy Info, History tab |
| 3 | **Network** *(New)* | `ArrowDownUp` | Multi-adapter selector, live Up/Down graph, IPv4/IPv6/Link, Day/Week/Month/Year history |
| 4 | **Timeline** *(New)* | `History` | Unified multi-resource historical graph, zoom/pan, Event Timeline, Compare Dates |
| 5 | **Usage** | `Clock` | Digital Wellbeing v2: Per-app detail drawer, Categories, Year/Custom, Dormant apps |
| 6 | **Alerts** | `Bell` + Badge | Global + Per-Process rules, Network/Battery thresholds, Severity & Filters |
| 7 | **Battery** *(New)* | `BatteryCharging` | Charge %, Health, Drain Rate, History & Alerts (graceful Desktop AC fallback) |
| 8 | **GPU** | `Cpu` | Existing Vortice.DXGI + multi-engine counters |
| 9 | **Report** | `SquareTerminal` | Hardened Git Bash `system-report.sh` runner |
| 10 | **Utilities** | `SlidersHorizontal` | Startup, Temp Cleaner, Thermals, **Storage Analyzer** tab, **Settings & Retention** tab |

---

## 6. SQLite Schema Migration Roadmap (`%LocalAppData%\SysMonitor\sysmonitor.db`)

All new migrations run atomically inside `SqliteSchemaInitializer` inside `schema_migrations`:

- **Migration v3 (Phase 1 & 2 — Telemetry History & Network/Battery):**
  - `network_usage_daily` (`date_local`, `adapter_id`, `adapter_name`, `rx_bytes`, `tx_bytes`, `peak_rx_bps`, `peak_tx_bps`, `is_aggregate`)
  - `network_usage_hourly` (`bucket_utc`, `adapter_id`, `rx_bytes`, `tx_bytes`, `avg_rx_bps`, `avg_tx_bps`)
  - `battery_history` (`timestamp_utc`, `charge_percent`, `is_charging`, `ac_online`, `rate_mw`, `estimated_minutes`)
  - Seed default `app_settings` keys (`retention_days='30'`, `sampling_interval_ms='1000'`, `mini_monitor_config`, `tray_icon_mode='Brand'`).
- **Migration v4 (Phase 3 — Unified Timeline & Process Spikes):**
  - `resource_timeline_samples` (`bucket_utc`, `bucket_seconds`, `cpu_avg`, `cpu_max`, `ram_avg`, `ram_max`, `disk_read_mbps`, `disk_write_mbps`, `gpu_avg`, `net_rx_mbps`, `net_tx_mbps`, `battery_pct`)
  - `system_events` (`id`, `occurred_utc`, `category`, `severity`, `title`, `detail`, `related_process`, `related_pid`, `metric_value`)
  - `process_peak_samples` (`occurred_utc`, `process_name`, `pid`, `cpu_percent`, `ram_mb`, `disk_mbps`, `trigger_reason`)
- **Migration v5 (Phase 4 & 5 — Usage Categories, Alerts v2 & Dashboard Layout):**
  - `app_categories` (`process_name` PK, `category_name`, `display_name`, `is_user_override`, `updated_utc`)
  - `process_alert_rules` (`id`, `process_name`, `metric`, `threshold_value`, `sustained_seconds`, `cooldown_seconds`, `severity`, `is_enabled`)
  - Alter `alert_rules` & `alert_history` cleanly via additive `ALTER TABLE` (`category`, `severity` columns with safe defaults) while keeping all existing v1 rows intact.

---

## 7. Security, Stability & Verification Standards

1. **Privacy First:** Zero outbound telemetry; SQLite stays local; user controls exact retention (`7`/`30`/`90`/`365` days) and has a one-click `Purge History` action.
2. **Fault Isolation:** Each collector wraps Win32/WMI/PerfCounter reads with clean status notices (`StatusNotice`) and fallback DTOs; unsupported sensors or desktops without batteries never fabricate numbers.
3. **Sleep & Clock Jump Protection:** Listening to `SystemEvents.PowerModeChanged` (`Suspend`/`Resume`) inserts a timeline gap event, resets transient counter deltas (`Cpu`, `Network`, `Battery` drain), and stops usage accumulation cleanly.
4. **Automated Tests (`tests/SysMonitor.Tests`):** Every phase adds pure unit tests (`NetworkDeltaCalculator`, `BatteryDrainEstimator`, `TimelineAggregator`, `UsageV2`, `AlertV2`, `BaselineAnalyzer`) and SQLite migration/repository integration tests before exit.

---

## 8. Phase Specification Index

- **Phase 1:** [implementation/v2/phase-1.md](file:///e:/A%20Journey/Web%20DeV/SysMonitor/implementation/v2/phase-1.md) — Core Hardening, SQLite Migrations & Full Network Monitoring
- **Phase 2:** [implementation/v2/phase-2.md](file:///e:/A%20Journey/Web%20DeV/SysMonitor/implementation/v2/phase-2.md) — Battery & Power Monitoring, Floating Mini Monitor & Enhanced Tray
- **Phase 3:** [implementation/v2/phase-3.md](file:///e:/A%20Journey/Web%20DeV/SysMonitor/implementation/v2/phase-3.md) — Historical Resource Analysis & Unified Event Timeline
- **Phase 4:** [implementation/v2/phase-4.md](file:///e:/A%20Journey/Web%20DeV/SysMonitor/implementation/v2/phase-4.md) — Individual Application Usage Tracker v2 (Digital Wellbeing Upgrade)
- **Phase 5:** [implementation/v2/phase-5.md](file:///e:/A%20Journey/Web%20DeV/SysMonitor/implementation/v2/phase-5.md) — Process Manager v2, Alerts v2, Dashboard Customization & Security Hardening
- **Phase 6:** [implementation/v2/phase-6.md](file:///e:/A%20Journey/Web%20DeV/SysMonitor/implementation/v2/phase-6.md) — Storage Analyzer, Smarter Resource Insights & v2 Release QA

