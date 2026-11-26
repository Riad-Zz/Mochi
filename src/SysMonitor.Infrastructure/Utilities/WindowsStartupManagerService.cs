using System.Security;
using Microsoft.Win32;
using SysMonitor.Core.Interfaces;
using SysMonitor.Core.Models;
using WindowsShortcutFactory;

namespace SysMonitor.Infrastructure.Utilities;

/// <summary>
/// Enumerates Windows Registry Run keys and Startup folder shortcuts, toggling status
/// non-destructively via Windows Explorer's StartupApproved flags.
/// </summary>
public sealed class WindowsStartupManagerService : IStartupManagerService
{
    private const string RunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string WowRunSubKey = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedRunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string ApprovedRun32SubKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32";
    private const string ApprovedFolderSubKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";

    public Task<IReadOnlyList<StartupEntry>> GetStartupEntriesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var entries = new List<StartupEntry>();

        ReadRegistryRunKey(RegistryHive.CurrentUser, RunSubKey, ApprovedRunSubKey, StartupLocationScope.CurrentUserRegistry, false, "HKCU\\...\\Run", entries);
        ReadRegistryRunKey(RegistryHive.LocalMachine, RunSubKey, ApprovedRunSubKey, StartupLocationScope.LocalMachineRegistry, true, "HKLM\\...\\Run", entries);
        ReadRegistryRunKey(RegistryHive.LocalMachine, WowRunSubKey, ApprovedRun32SubKey, StartupLocationScope.LocalMachineRegistry, true, "HKLM\\...\\WOW6432Node\\Run", entries);
        ReadStartupFolder(entries);

        IReadOnlyList<StartupEntry> ordered = entries
            .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return Task.FromResult(ordered);
    }

    public Task<(bool Success, bool RequiresElevation, string Message)> SetEnabledAsync(
        StartupEntry entry,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            (RegistryHive hive, string approvedSubKey, string valueName) = ResolveApprovedTarget(entry);
            using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
            using var approvedKey = baseKey.CreateSubKey(approvedSubKey, writable: true);
            if (approvedKey is null)
                return Task.FromResult((false, entry.RequiresElevation, "Unable to open StartupApproved registry key."));

            byte[] flagBytes = BuildStartupApprovedBytes(enabled);
            approvedKey.SetValue(valueName, flagBytes, RegistryValueKind.Binary);

            return Task.FromResult((true, false, $"{entry.Name} {(enabled ? "enabled" : "disabled")} at Windows startup."));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
        {
            return Task.FromResult((
                false,
                true,
                $"Administrator privileges are required to modify {entry.SourceLocation} entries."));
        }
        catch (Exception ex)
        {
            return Task.FromResult((false, false, ex.Message));
        }
    }

    public static bool IsStartupApprovedEnabled(byte[]? rawBytes)
    {
        if (rawBytes is null || rawBytes.Length == 0)
            return true;

        // Windows Task Manager convention: even value (0x02 / 0x00) = Enabled, odd (0x03 / 0x01) = Disabled.
        return (rawBytes[0] & 0x01) == 0;
    }

    public static byte[] BuildStartupApprovedBytes(bool enabled)
    {
        byte[] data = new byte[12];
        data[0] = enabled ? (byte)0x02 : (byte)0x03;
        if (!enabled)
        {
            long ft = DateTime.UtcNow.ToFileTimeUtc();
            BitConverter.GetBytes(ft).CopyTo(data, 4);
        }
        return data;
    }

    private static void ReadRegistryRunKey(
        RegistryHive hive,
        string runSubKey,
        string approvedSubKey,
        StartupLocationScope scope,
        bool requiresElevation,
        string displayLocation,
        List<StartupEntry> output)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
            using var runKey = baseKey.OpenSubKey(runSubKey, writable: false);
            if (runKey is null)
                return;

            using var approvedKey = baseKey.OpenSubKey(approvedSubKey, writable: false);
            foreach (string valueName in runKey.GetValueNames())
            {
                if (string.IsNullOrWhiteSpace(valueName))
                    continue;

                string command = runKey.GetValue(valueName)?.ToString() ?? string.Empty;
                byte[]? approvedRaw = approvedKey?.GetValue(valueName) as byte[];
                bool enabled = IsStartupApprovedEnabled(approvedRaw);

                output.Add(new StartupEntry(
                    Id: $"{hive}:{runSubKey}:{valueName}",
                    Name: valueName,
                    Command: command,
                    Scope: scope,
                    IsEnabled: enabled,
                    RequiresElevation: requiresElevation,
                    SourceLocation: displayLocation));
            }
        }
        catch
        {
            // Ignore unreadable registry hives.
        }
    }

    private static void ReadStartupFolder(List<StartupEntry> output)
    {
        try
        {
            string startupDir = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
            if (string.IsNullOrWhiteSpace(startupDir) || !Directory.Exists(startupDir))
                return;

            using var approvedKey = Registry.CurrentUser.OpenSubKey(ApprovedFolderSubKey, writable: false);

            foreach (string file in Directory.EnumerateFiles(startupDir))
            {
                string fileName = Path.GetFileName(file);
                if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
                    continue;

                string command = file;
                if (file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        using var lnk = WindowsShortcut.Load(file);
                        string args = string.IsNullOrWhiteSpace(lnk.Arguments) ? string.Empty : $" {lnk.Arguments}";
                        if (!string.IsNullOrWhiteSpace(lnk.Path))
                            command = $"{lnk.Path}{args}";
                    }
                    catch
                    {
                        // Keep raw .lnk path if shortcut target could not be parsed.
                    }
                }

                byte[]? approvedRaw = approvedKey?.GetValue(fileName) as byte[];
                bool enabled = IsStartupApprovedEnabled(approvedRaw);

                output.Add(new StartupEntry(
                    Id: $"StartupFolder:{fileName}",
                    Name: Path.GetFileNameWithoutExtension(fileName),
                    Command: command,
                    Scope: StartupLocationScope.StartupFolder,
                    IsEnabled: enabled,
                    RequiresElevation: false,
                    SourceLocation: "Startup Folder",
                    ShortcutPath: file));
            }
        }
        catch
        {
            // Ignore inaccessible startup folder.
        }
    }

    private static (RegistryHive Hive, string ApprovedSubKey, string ValueName) ResolveApprovedTarget(StartupEntry entry)
    {
        if (entry.Scope == StartupLocationScope.StartupFolder)
        {
            string fileName = entry.ShortcutPath is not null ? Path.GetFileName(entry.ShortcutPath) : entry.Name;
            return (RegistryHive.CurrentUser, ApprovedFolderSubKey, fileName);
        }

        if (entry.Scope == StartupLocationScope.LocalMachineRegistry)
        {
            bool isWow = entry.SourceLocation.Contains("WOW6432Node", StringComparison.OrdinalIgnoreCase);
            return (RegistryHive.LocalMachine, isWow ? ApprovedRun32SubKey : ApprovedRunSubKey, entry.Name);
        }

        return (RegistryHive.CurrentUser, ApprovedRunSubKey, entry.Name);
    }
}

