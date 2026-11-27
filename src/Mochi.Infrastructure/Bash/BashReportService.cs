using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Mochi.Core.Interfaces;
using Mochi.Core.Models;
using Mochi.Infrastructure.Storage;

namespace Mochi.Infrastructure.Bash;

public sealed partial class BashReportService : IBashReportService
{
    private static readonly HashSet<string> AllowedModeFlags = new(StringComparer.Ordinal)
    {
        "--full",
        "--sys",
        "--cpu-mem",
        "--disk"
    };

    private static readonly HashSet<string> AllowedFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        "txt",
        "csv"
    };
    public BashReportService(string? reportsDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(reportsDirectory))
        {
            SqliteConnectionFactory.EnsureLegacyDataMigrated();
            ReportsDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Mochi",
                "reports");
        }
        else
        {
            ReportsDirectory = reportsDirectory;
        }

        Directory.CreateDirectory(ReportsDirectory);
    }

    public string ReportsDirectory { get; }

    public string? DetectGitBashPath() => GitBashLocator.FindGitBash();

    public string? LocateScriptPath()
    {
        string appLocal = Path.Combine(AppContext.BaseDirectory, "scripts", "system-report.sh");
        if (File.Exists(appLocal))
            return appLocal;

        DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            string probe = Path.Combine(dir.FullName, "scripts", "system-report.sh");
            if (File.Exists(probe))
                return probe;
        }

        return null;
    }

    public async Task<BashReportResult> RunReportAsync(BashReportOptions options, CancellationToken cancellationToken = default)
    {
        string? bashPath = DetectGitBashPath();
        if (string.IsNullOrWhiteSpace(bashPath))
        {
            return new BashReportResult(
                Success: false,
                CommandLine: string.Empty,
                OutputText: string.Empty,
                ExitCode: -1,
                WarningCount: 0,
                SavedFilePath: null,
                ErrorMessage: "Git Bash was not detected. Install Git for Windows (C:\\Program Files\\Git\\bin\\bash.exe).");
        }

        string? scriptPath = LocateScriptPath();
        if (string.IsNullOrWhiteSpace(scriptPath))
        {
            return new BashReportResult(
                Success: false,
                CommandLine: string.Empty,
                OutputText: string.Empty,
                ExitCode: -1,
                WarningCount: 0,
                SavedFilePath: null,
                ErrorMessage: "Could not locate scripts/system-report.sh.");
        }

        string modeFlag = options.Section switch
        {
            BashReportSection.SystemInfo => "--sys",
            BashReportSection.CpuAndMemory => "--cpu-mem",
            BashReportSection.DiskAndWarnings => "--disk",
            _ => "--full"
        };

        string ext = options.SaveExtension.StartsWith('.') ? options.SaveExtension : $".{options.SaveExtension}";
        if (ext is not (".txt" or ".csv"))
            ext = ".txt";

        Directory.CreateDirectory(ReportsDirectory);
        string fileName = $"system-report_{DateTime.Now:yyyy-MM-dd_HHmmss}{ext}";
        string outputFileWin = Path.Combine(ReportsDirectory, fileName);

        int warnPct = Math.Clamp(options.DiskWarningThresholdPercent, 10, 99);
        string fmt = ext.TrimStart('.');

        string displayCommand = $"bash system-report.sh {modeFlag} --warn {warnPct} --format {fmt}";
        ProcessStartInfo psi = BuildStartInfo(bashPath, scriptPath, modeFlag, warnPct, fmt, outputFileWin, ReportsDirectory);

        var stdout = new StringBuilder();
        var stderr = new StringBuilder();

        using var proc = new Process { StartInfo = psi };
        proc.OutputDataReceived += (_, e) => { if (e.Data is not null) stdout.AppendLine(e.Data); };
        proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) stderr.AppendLine(e.Data); };

        proc.Start();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

        string outputText = stdout.ToString().TrimEnd();
        if (stderr.Length > 0)
        {
            outputText = string.IsNullOrEmpty(outputText)
                ? stderr.ToString().TrimEnd()
                : $"{outputText}\n\n[STDERR]\n{stderr.ToString().TrimEnd()}";
        }

        int warnings = CountWarnings(outputText);
        bool savedExists = File.Exists(outputFileWin);

        return new BashReportResult(
            Success: proc.ExitCode == 0,
            CommandLine: displayCommand,
            OutputText: outputText,
            ExitCode: proc.ExitCode,
            WarningCount: warnings,
            SavedFilePath: savedExists ? outputFileWin : null,
            ErrorMessage: proc.ExitCode == 0 ? null : $"Script exited with code {proc.ExitCode}.");
    }

    public IReadOnlyList<SavedReportInfo> ListSavedReports()
    {
        if (!Directory.Exists(ReportsDirectory))
            return Array.Empty<SavedReportInfo>();

        return Directory.EnumerateFiles(ReportsDirectory, "system-report_*.*")
            .Select(p => new FileInfo(p))
            .OrderByDescending(f => f.CreationTimeUtc)
            .Take(25)
            .Select(f => new SavedReportInfo(f.Name, f.FullName, f.Length, f.LastWriteTime))
            .ToList();
    }

    public static int CountWarnings(string output)
        => string.IsNullOrEmpty(output) ? 0 : WarnRegex().Matches(output).Count;

    /// <summary>
    /// Constructs a shell-injection-safe ProcessStartInfo using ArgumentList and strict allowlists.
    /// </summary>
    public static ProcessStartInfo BuildStartInfo(
        string bashPath,
        string scriptPath,
        string modeFlag,
        int warnThresholdPercent,
        string format,
        string outputFileWin,
        string fallbackWorkingDirectory)
    {
        if (string.IsNullOrWhiteSpace(bashPath) || !Path.IsPathRooted(bashPath))
            throw new ArgumentException("Bash path must be a rooted executable path.", nameof(bashPath));
        if (string.IsNullOrWhiteSpace(scriptPath) || !scriptPath.EndsWith(".sh", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Script path must point to a .sh script.", nameof(scriptPath));
        if (!AllowedModeFlags.Contains(modeFlag))
            throw new ArgumentOutOfRangeException(nameof(modeFlag), modeFlag, "Unsupported report section flag.");
        if (!AllowedFormats.Contains(format))
            throw new ArgumentOutOfRangeException(nameof(format), format, "Unsupported report output format.");

        int clampedWarn = Math.Clamp(warnThresholdPercent, 10, 99);
        string normalizedScript = ToBashPath(Path.GetFullPath(scriptPath));
        string normalizedOutput = ToBashPath(Path.GetFullPath(outputFileWin));

        var psi = new ProcessStartInfo
        {
            FileName = Path.GetFullPath(bashPath),
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(scriptPath)) ?? fallbackWorkingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        psi.ArgumentList.Add(normalizedScript);
        psi.ArgumentList.Add(modeFlag);
        psi.ArgumentList.Add("--warn");
        psi.ArgumentList.Add(clampedWarn.ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("--format");
        psi.ArgumentList.Add(format.ToLowerInvariant());
        psi.ArgumentList.Add("--out");
        psi.ArgumentList.Add(normalizedOutput);

        return psi;
    }

    private static string ToBashPath(string windowsPath) => windowsPath.Replace('\\', '/');

    [GeneratedRegex(@"\[WARN\]", RegexOptions.CultureInvariant)]
    private static partial Regex WarnRegex();
}

