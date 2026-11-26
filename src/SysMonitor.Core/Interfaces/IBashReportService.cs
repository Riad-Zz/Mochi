using SysMonitor.Core.Models;

namespace SysMonitor.Core.Interfaces;

public interface IBashReportService
{
    string? DetectGitBashPath();

    string? LocateScriptPath();

    string ReportsDirectory { get; }

    Task<BashReportResult> RunReportAsync(BashReportOptions options, CancellationToken cancellationToken = default);

    IReadOnlyList<SavedReportInfo> ListSavedReports();
}

