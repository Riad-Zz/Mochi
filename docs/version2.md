# SysMonitor 2.0 — Feature Specification

## 1. Version 2.0 Overview

SysMonitor 2.0 will expand the existing Windows system monitoring application with network monitoring, historical resource analysis, application usage tracking, compact monitoring interfaces, and laptop battery monitoring.

The development direction is **balanced**: introduce meaningful new capabilities while improving existing functionality and usability.

### Selected Scope

| Area | Decision |
|---|---|
| Network Monitoring | Full implementation |
| Historical Analysis | Timeline-based analysis |
| Application Usage Tracking | Individual application usage with historical data |
| Mini Monitor | Floating monitor + system tray monitor |
| Battery Monitoring | Included |
| Development Direction | Balanced |

---

## 2. New Features

### 2.1 Full Network Monitoring

Add a dedicated Network Monitor view to track network activity across available network adapters.

**Core functionality**
- Real-time download speed.
- Real-time upload speed.
- Total downloaded and uploaded data.
- Network utilization graphs.
- Adapter selection and monitoring.
- Adapter status (Connected, Disconnected, Disabled).
- Adapter details, including name, type, and link speed where available.
- IPv4 and IPv6 address information.
- Active network interface identification.

**Historical data**
- Download and upload usage history.
- Daily, weekly, monthly, and yearly network usage summaries.
- Total data transferred over selected periods.
- Per-adapter usage tracking where reliable interface identification is available.

**Additional functionality**
- Network activity overview on the dashboard.
- Configurable upload and download speed alerts.
- Network disconnection and reconnection notifications.
- Resettable usage statistics.

**Implementation considerations**
- Use Windows network performance counters or suitable Windows networking APIs.
- Handle multiple network adapters correctly.
- Account for adapter changes, sleep/resume, and network reconnection.
- Avoid double-counting traffic when switching between adapters.
- Store historical statistics efficiently in SQLite.

### 2.2 Historical Resource Analysis & Event Timeline

Introduce a unified timeline that helps users understand how system resource usage changes over time and what happened during periods of high consumption.

**Historical resource data**
- CPU utilization history.
- RAM utilization history.
- Disk read/write activity.
- GPU utilization history.
- Network upload/download history.
- Battery history where applicable.

**Timeline view**
- Select a date and inspect system activity.
- View resource usage across a selected time range.
- Display CPU, RAM, disk, GPU, and network activity together.
- Zoom into specific periods.
- Identify periods of unusually high resource consumption.
- Show recorded alerts and important system events alongside resource graphs.

**Timeline events**
- Resource threshold alerts.
- Application launches and exits, where reliably detectable.
- Foreground application changes.
- Network disconnections and reconnections.
- Battery charging-state changes.
- System sleep, resume, and session-lock events where available.

**Historical analysis**
- Daily, weekly, monthly, and yearly summaries.
- Average, minimum, and maximum resource usage.
- Identify peak resource consumption periods.
- Compare resource usage between selected dates.
- Identify applications associated with high resource consumption when historical process data is available.

**Data management**
- Configurable history retention period.
- Automatic cleanup of expired telemetry.
- SQLite-based historical storage.
- CSV export for selected time ranges.

### 2.3 Individual Application Usage Tracker

Expand the existing Application Usage Tracker into a dedicated application-by-application usage analytics feature, similar to the Digital Wellbeing experience on Android.

Users should be able to see exactly how much time they spend using individual desktop applications, such as Visual Studio Code, Google Chrome, Discord, Spotify, and other installed applications.

**Core functionality**
- Track time spent using each application.
- Identify the currently active foreground application.
- Record application start and end times.
- Calculate total usage duration for each application.
- Track usage across multiple sessions.
- Display the most-used applications.
- Identify applications that have not been used recently.
- Distinguish active application usage from system idle time.

**Individual application details**

Selecting an application should open a detailed usage view containing:
- Application name and icon.
- Total time used during the selected period.
- Number of sessions.
- Average session duration.
- Longest session.
- First and last usage times.
- Usage distribution throughout the day.
- Historical usage chart.

**Historical usage views**

Provide different time-range views:

- **Day:** Application usage throughout the day, with hourly breakdowns.
- **Week:** Daily usage totals across the selected week.
- **Month:** Daily or weekly usage trends across the month.
- **Year:** Monthly usage totals across the year.
- **Custom range:** Select a start and end date to inspect application usage.

**Application usage dashboard**
- Total computer usage time.
- Total active application usage.
- Most-used application.
- Top applications by usage duration.
- Daily usage summary.
- Usage distribution by application.
- Comparison with previous day, week, month, or year.
- Application usage trends over time.

**Application categorization**
- Allow applications to be grouped into categories.
- Provide categories such as Development, Browser, Communication, Entertainment, Productivity, and Other.
- Allow users to customize application categories.
- Display time spent in each category.
- Show category-level historical comparisons.

**Usage history and data management**
- Store application usage sessions in SQLite.
- Preserve historical usage across application restarts.
- Support daily, weekly, monthly, and yearly aggregation.
- Allow CSV export of application usage history.
- Provide configurable history retention.

**Tracking behavior**
- Track foreground application time rather than simply counting how long a process remains running.
- Exclude idle periods from active usage.
- Handle application switching correctly.
- Handle system lock, sleep, and resume.
- Avoid double-counting overlapping application sessions.
- Support traditional desktop applications and supported packaged Windows applications.

**Privacy**
- Keep application usage records locally.
- Do not upload application names or usage history to external services.
- Give users control over historical data retention.

### 2.4 Floating Mini Monitor

Provide a compact floating window that displays essential system statistics without requiring users to keep the main application open.

**Displayed information**
- CPU usage.
- RAM usage.
- Disk activity.
- GPU usage.
- Network download speed.
- Network upload speed.

**Behavior**
- Always-on-top option.
- Draggable and resizable window.
- Compact and expanded layouts.
- Adjustable transparency.
- Configurable displayed metrics.
- Option to hide labels and show compact meters.
- Click-through mode as an optional advanced setting.
- Option to open the main dashboard by clicking the monitor.

**User controls**
- Enable or disable the floating monitor.
- Select which metrics to display.
- Configure refresh frequency.
- Restore default position and size.

The floating monitor should reuse the existing telemetry system rather than creating independent monitoring loops.

### 2.5 Enhanced System Tray Monitor

Improve the existing system tray functionality with a more useful compact monitoring experience.

**Tray functionality**
- Display a system tray icon while SysMonitor runs in the background.
- Show a compact monitoring popup when the tray icon is clicked.
- Display CPU, RAM, disk, GPU, and network statistics.
- Show active alerts.
- Provide quick access to the main dashboard.
- Provide quick access to the floating mini monitor.
- Pause or resume monitoring.
- Open application settings.
- Exit SysMonitor safely.

**Tray icon improvements**
- Dynamic CPU or RAM usage indicator as an optional icon mode.
- Tooltip showing selected live statistics.
- Clear status indication when monitoring is paused or unavailable.

The tray monitor and floating monitor should share the same configuration and telemetry sources.

### 2.6 Battery & Power Monitoring

Add a dedicated Battery Monitor view for laptops and other supported Windows devices.

**Battery information**
- Current battery percentage.
- Charging or discharging status.
- AC power connection status.
- Estimated remaining time, when Windows provides a reliable estimate.
- Battery capacity information where available.
- Battery health information where supported.
- Battery presence detection.

**Power statistics**
- Battery percentage history.
- Charging and discharging history.
- Battery drain rate estimation.
- Power consumption trends where supported.
- Screen-on or active-session context where reliably available.

**Battery alerts**
- Low battery notification.
- Critical battery notification.
- Fully charged notification.
- Configurable battery percentage thresholds.

**Power insights**
- Daily battery usage summary.
- Estimated discharge rate.
- Comparison of battery drain across usage periods.
- Battery status history.

**Implementation considerations**
- Support devices without batteries gracefully.
- Do not present unsupported battery-health or remaining-time values as accurate measurements.
- Handle sleep, resume, and charging-state changes.
- Use appropriate Windows power-management APIs.

---

## 3. Existing Feature Improvements

### 3.1 Process Manager Improvements

- Open file location.
- View executable file properties.
- Display digital signature and publisher information where available.
- Copy process information.
- Improve process search and filtering.
- Improve process inspector details.
- Show historical resource usage for tracked processes where data is available.
- Improve error handling for protected and inaccessible processes.

### 3.2 Resource Alert Improvements

- Allow users to configure alert thresholds.
- Allow users to configure sustained-duration requirements.
- Add per-process resource alerts.
- Improve alert history filtering.
- Provide clearer alert explanations.
- Add alert categories and severity levels.
- Preserve existing cooldown and snooze functionality.

### 3.3 Application Usage Tracker Improvements

- Integrate individual application usage history.
- Add application usage categories.
- Compare application usage between selected dates.
- Improve daily, weekly, monthly, and yearly summaries.
- Show the most-used applications.
- Improve historical usage visualization.
- Provide more useful focus and idle-time summaries.

### 3.4 Dashboard Customization

- Allow users to rearrange dashboard cards.
- Allow users to show or hide selected metrics.
- Add configurable dashboard layouts.
- Remember the user's dashboard preferences.
- Provide a default layout reset option.

---

## 4. Engineering & Reliability Improvements

### 4.1 Performance Optimization

- Keep monitoring overhead low during normal operation.
- Reduce unnecessary database writes.
- Optimize historical telemetry storage.
- Avoid duplicate performance-counter queries.
- Reuse shared telemetry snapshots.
- Ensure floating and tray monitors do not create duplicate sampling loops.
- Keep historical application usage tracking lightweight.

### 4.2 Stability and Error Handling

- Handle missing hardware sensors.
- Handle disconnected and reconnected network adapters.
- Handle device sleep and resume.
- Handle process access-denied errors.
- Improve SQLite recovery and data integrity.
- Ensure graceful application shutdown.
- Prevent telemetry failures from crashing the UI.

### 4.3 Hardware Compatibility

Support a range of hardware configurations:
- Intel and AMD CPUs.
- NVIDIA, AMD, and Intel GPUs.
- Desktop computers.
- Laptops with supported battery hardware.
- Systems with multiple network adapters.
- Systems without dedicated GPUs or batteries.

### 4.4 Privacy and Security

- Keep monitoring data local by default.
- Do not upload telemetry to external services.
- Make historical data retention configurable.
- Validate file paths used by cleanup operations.
- Review process-management permission checks.
- Verify command execution and argument handling in the Bash utility.
- Avoid collecting unnecessary personal information.

---

## 5. Additional Features — Lower Priority

These are potential additions after the main Version 2.0 features.

### 5.1 Storage Analyzer

- Visualize disk space usage.
- Identify large folders and files.
- Show file-type distribution.
- Help users identify storage-consuming directories.

Any cleanup action should require explicit user confirmation.

### 5.2 Smarter Resource Insights

- Establish basic historical usage baselines.
- Identify unusual resource consumption.
- Highlight recurring high-usage periods.
- Provide explanatory insights based on collected telemetry.

Use transparent statistical rules initially rather than introducing a machine-learning subsystem.

---

## 6. Feature Priority Summary

| Priority | Feature |
|---|---|
| High | Full Network Monitoring |
| High | Historical Resource Analysis & Event Timeline |
| High | Individual Application Usage Tracker |
| High | Battery & Power Monitoring |
| High | Floating Mini Monitor |
| High | Enhanced System Tray Monitor |
| Medium | Process Manager Improvements |
| Medium | Resource Alert Improvements |
| Medium | Application Usage Tracker Enhancements |
| Medium | Dashboard Customization |
| Medium | Performance and Reliability Improvements |
| Medium | Privacy and Security Improvements |
| Low | Storage Analyzer |
| Low | Smarter Resource Insights |

---

**Final direction:** SysMonitor 2.0 should become a more complete local-first Windows monitoring application, combining real-time system monitoring, historical resource analysis, individual application usage analytics, power and network visibility, and convenient compact monitoring interfaces—without sacrificing performance or reliability.