using Microsoft.Win32;

namespace SysMonitor.Infrastructure.Bash;

/// <summary>
/// Locates Git for Windows bash.exe while rejecting Windows System32/WindowsApps WSL stubs.
/// </summary>
public static class GitBashLocator
{
    public static string? FindGitBash(IEnumerable<string>? candidatePaths = null)
    {
        var candidates = new List<string>();
        if (candidatePaths is not null)
        {
            candidates.AddRange(candidatePaths);
        }
        else
        {
            candidates.Add(@"C:\Program Files\Git\bin\bash.exe");
            candidates.Add(@"C:\Program Files (x86)\Git\bin\bash.exe");

            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\GitForWindows");
                if (key?.GetValue("InstallPath") is string installPath && !string.IsNullOrWhiteSpace(installPath))
                    candidates.Add(Path.Combine(installPath, "bin", "bash.exe"));
            }
            catch
            {
                // Ignore registry read error.
            }

            string? pathEnv = Environment.GetEnvironmentVariable("PATH");
            if (!string.IsNullOrWhiteSpace(pathEnv))
            {
                foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                    candidates.Add(Path.Combine(dir.Trim(), "bash.exe"));
            }
        }

        foreach (string raw in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (IsWslStubPath(raw))
                continue;

            if (File.Exists(raw))
                return raw;
        }

        return null;
    }

    public static bool IsWslStubPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return true;

        string normalized = path.Replace('/', '\\');
        return normalized.Contains(@"\System32\bash.exe", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains(@"\SysWOW64\bash.exe", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains(@"\WindowsApps\bash.exe", StringComparison.OrdinalIgnoreCase);
    }
}

