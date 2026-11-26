using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using SysMonitor.Core.Interfaces;
using SysMonitor.Core.Models;

namespace SysMonitor.Infrastructure.Bash;

public sealed partial class BashReportService : IBashReportService
{
    public BashReportService(string? reportsDirectory = null)
    {
        ReportsDirectory = string.IsNullOrWhiteSpace(reportsDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SysMonitor", "reports")
            : reportsDirectory;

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

        // Pass MSYS-friendly forward-slash path to bash script
        string scriptPosix = ToBashPath(scriptPath);
        string outPosix = ToBashPath(outputFileWin);
        int warnPct = Math.Clamp(options.DiskWarningThresholdPercent, 10, 99);
        string fmt = ext.TrimStart('.');

        string displayCommand = $"bash system-report.sh {modeFlag} --warn {warnPct} --format {fmt}";
        string bashArgs = $"\"{scriptPosix}\" {modeFlag} --warn {warnPct} --format {fmt} --out \"{outPosix}\"";

        var psi = new ProcessStartInfo
        {
            FileName = bashPath,
            Arguments = bashArgs,
            WorkingDirectory = Path.GetDirectoryName(scriptPath) ?? ReportsDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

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

    private static string ToBashPath(string windowsPath) => windowsPath.Replace('\\', '/');

    [GeneratedRegex(@"\[WARN\]", RegexOptions.CultureInvariant)]
    private static partial Regex WarnRegex();
}

