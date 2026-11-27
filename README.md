<p align="center">
  <img src="src/Mochi.App/Assets/mochi-icon.png" alt="Mochi Mascot" width="96" />
</p>

# Mochi

**Mochi** is a native Windows 10/11 desktop system monitor, process inspector, resource analytics suite, and disk maintenance toolkit built with **.NET 8**, **WPF**, **CsWin32**, **LiveCharts2**, **SQLite + Dapper**, and **Git Bash** diagnostics.

---

## What We Built

### Core Monitoring & Telemetry
- **Overview Dashboard**: Live multi-core CPU, RAM, Disk I/O, and Network throughput cards with customizable 2-column layout (reorder/show/hide cards) and resizable panels.
- **Process Manager**: Low-overhead Win32 `Toolhelp32` + `QueryFullProcessImageName` capture, extracted native application icons, Authenticode digital signature verification, hierarchical Process Tree view, hover-freeze ordering, sticky End Process confirmation, priority control, process right-click context menu, and Explorer file location lookup.
- **Network Monitor**: Real-time upload/download curves per network adapter, active TCP endpoints, and per-process network attribution.
- **GPU & Hardware Thermals**: Windows performance-counter GPU engine & VRAM telemetry plus hardware temperature sensor readouts.
- **Battery & Power Analytics**: Charge/discharge history chart, battery design vs. full-charge wear health, AC/DC state tracking, and abnormal discharge rate detection.

### History, Usage & Intelligent Alerts
- **Timeline & Statistical Resource Insights**: Persisted SQLite telemetry (`%LocalAppData%\Mochi\mochi.db`, automatically migrated from legacy `%LocalAppData%\SysMonitor\`) powering 24h event timelines, spike culprit attribution, and a deterministic 7–30 day baseline engine ($\mu$, $\sigma$, P95, recurring peak hours, sustained memory pressure, and battery drain anomalies).
- **App Usage & Screen Time**: Foreground window session tracking grouped by category (`Productivity`, `Development`, `Browsing`, `Communication`, etc.) with 24-hour activity bars.
- **Resource Alerts v2**: Global CPU/RAM/Disk/Battery thresholds, custom per-process rules, quiet hours, filtered history log, and interactive Windows toast notifications.

### Storage, Cleanup, Launcher & Shell Modes
- **Storage Analyzer & Interactive Visual Map**: Cancellable, reparse-safe directory & drive scanner with protected OS directory guards, file-category doughnut chart, **squarified hierarchical Treemap** with drill-down, paginated file explorer (`25 / 50 / 100 / 250` rows per page), and confirmed Recycle Bin cleanup.
- **Smart Temp Cleaner**: Scans Windows Temp and User Temp directories, displays every selectable file (path, size, category, timestamp, Search, Select/Clear All), and uses Windows Restart Manager (`rstrtmgr.dll`) to identify locking processes safely.
- **Startup Manager**: View and toggle Windows startup entries across Registry (`HKCU` / `HKLM`) and Startup folders.
- **Features & Tools Hub**: Categorized, searchable quick-launcher page with direct deep-linking to every screen and utility sub-tab.
- **Floating Mini Monitor & System Tray**: Always-on-top translucent mini telemetry strip/card plus live taskbar tray popup (`Brand`, `CPU %`, `RAM %` indicator modes) and resizable `GridSplitter` panels across views.
- **Bash System Diagnostic Report**: Cross-tool diagnostic export (Markdown, JSON, CSV, HTML) executed cleanly via [`scripts/system-report.sh`](scripts/system-report.sh).

---

## How It Works

### Architecture Overview

Mochi follows a strict 3-layer Clean Architecture so pure statistical, alert, and classification logic stays decoupled from Windows P/Invoke and UI frameworks:

```mermaid
flowchart TD
    UI["Mochi.App (WPF UI, ViewModels, Treemap & Charts)"]
    Core["Mochi.Core (Domain Models, Interfaces & Engines)"]
    Infra["Mochi.Infrastructure (Win32 Telemetry, SQLite & Utilities)"]
    WinOS["Windows OS APIs (CsWin32, PDH, Shell32, RestartManager)"]
    DB["Local SQLite Database (%LocalAppData%\\Mochi\\mochi.db)"]
    Bash["Git Bash (scripts/system-report.sh)"]

    UI --> Core
    UI --> Infra
    Infra --> Core
    Infra --> WinOS
    Infra --> DB
    Infra --> Bash
```

### Live Telemetry, Storage & Statistical Insights Pipeline

```mermaid
flowchart LR
    Samplers["Win32 Samplers (CPU, RAM, GPU, Net, Battery, Processes)"] --> Coordinator["TelemetryCoordinator (Live 500ms-2000ms Loop)"]
    Coordinator --> Ring["MetricRingBuffer (Real-Time UI Charts & Mini Widget)"]
    Coordinator --> Alerts["AlertEvaluationEngine (Rules, Quiet Hours & Toasts)"]
    Coordinator --> Writer["HistoryBufferedWriter (Batched SQLite Flush)"]
    Writer --> SQLite["SQLite WAL Store (Timeline, Peaks, Usage & Battery)"]
    SQLite --> Baseline["ResourceBaselineAnalyzer (Mean, P95, StdDev & Culprits)"]
    Baseline --> Banner["InsightsBannerCard (Dashboard & Timeline)"]
```

---

## Requirements

To build and run **Mochi** from source on Windows:
- **OS:** Windows 10 (19041+) or Windows 11 (`x64`)
- **SDK:** [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (`net8.0-windows10.0.19041.0`)
- **Optional (only for System Report generation):** [Git for Windows](https://gitforwindows.org/) (provides `bash.exe` for [`scripts/system-report.sh`](scripts/system-report.sh))

---

## Installation & Running

### 1. Clone the Repository
```powershell
git clone https://github.com/Riad-Zz/SysMonitor.git Mochi
cd Mochi
```

### 2. Run Directly from Source
```powershell
dotnet restore src/Mochi.App/Mochi.App.csproj
dotnet run --project src/Mochi.App/Mochi.App.csproj
```

### 3. Build Portable / Distributable Build for Another Windows PC

**Option A — Self-contained (no .NET install required on the destination PC):**
```powershell
dotnet publish src/Mochi.App/Mochi.App.csproj -c Release -r win-x64 --self-contained true -o publish/mochi-standalone
```
Copy the entire `publish/mochi-standalone` folder to any Windows 10/11 PC and launch **`Mochi.exe`**.

**Option B — Compact build (for PCs with .NET 8 Desktop Runtime installed):**
```powershell
dotnet publish src/Mochi.App/Mochi.App.csproj -c Release -r win-x64 --no-self-contained -o publish/mochi-win-x64
```
Launch **`publish/mochi-win-x64\Mochi.exe`**.

---

## Local Data Location
Mochi stores configuration, historical telemetry, and alert rules locally on your machine:
```text
%LocalAppData%\Mochi\mochi.db
```
All telemetry and disk scans run **100% locally**—no external servers or telemetry uploads. If you previously ran `SysMonitor`, Mochi automatically preserves and migrates your existing `%LocalAppData%\SysMonitor\sysmonitor.db` on first startup.
