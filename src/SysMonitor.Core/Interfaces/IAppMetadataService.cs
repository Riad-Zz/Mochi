namespace SysMonitor.Core.Interfaces;

public interface IAppMetadataService
{
    string ResolveDisplayName(string processName, string? executablePath);

    string ResolveCategory(string processName, string? savedCategoryOverride);
}

