using Mochi.Core.Models;

namespace Mochi.Core.Services;

/// <summary>
/// Provides deterministic default application categories and friendly product names
/// from executable stems (e.g., "Code.exe" -> "Visual Studio Code" / "Development").
/// </summary>
public static class DefaultAppCategorizer
{
    public static IReadOnlyList<string> StandardCategories { get; } =
    [
        nameof(AppCategoryOption.Development),
        nameof(AppCategoryOption.Browser),
        nameof(AppCategoryOption.Communication),
        nameof(AppCategoryOption.Entertainment),
        nameof(AppCategoryOption.Productivity),
        nameof(AppCategoryOption.System),
        nameof(AppCategoryOption.Other)
    ];

    private static readonly Dictionary<string, (AppCategoryOption Category, string FriendlyName)> KnownApps =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["code"] = (AppCategoryOption.Development, "Visual Studio Code"),
            ["devenv"] = (AppCategoryOption.Development, "Visual Studio"),
            ["rider64"] = (AppCategoryOption.Development, "JetBrains Rider"),
            ["idea64"] = (AppCategoryOption.Development, "IntelliJ IDEA"),
            ["pycharm64"] = (AppCategoryOption.Development, "PyCharm"),
            ["webstorm64"] = (AppCategoryOption.Development, "WebStorm"),
            ["clion64"] = (AppCategoryOption.Development, "CLion"),
            ["cursor"] = (AppCategoryOption.Development, "Cursor"),
            ["windsurf"] = (AppCategoryOption.Development, "Windsurf"),
            ["antigravity"] = (AppCategoryOption.Development, "Antigravity"),
            ["windowsterminal"] = (AppCategoryOption.Development, "Windows Terminal"),
            ["wt"] = (AppCategoryOption.Development, "Windows Terminal"),
            ["powershell"] = (AppCategoryOption.Development, "PowerShell"),
            ["pwsh"] = (AppCategoryOption.Development, "PowerShell"),
            ["cmd"] = (AppCategoryOption.Development, "Command Prompt"),
            ["bash"] = (AppCategoryOption.Development, "Git Bash"),
            ["mintty"] = (AppCategoryOption.Development, "Git Bash"),
            ["postman"] = (AppCategoryOption.Development, "Postman"),
            ["docker desktop"] = (AppCategoryOption.Development, "Docker Desktop"),
            ["ssms"] = (AppCategoryOption.Development, "SQL Server Management Studio"),

            ["chrome"] = (AppCategoryOption.Browser, "Google Chrome"),
            ["msedge"] = (AppCategoryOption.Browser, "Microsoft Edge"),
            ["firefox"] = (AppCategoryOption.Browser, "Mozilla Firefox"),
            ["brave"] = (AppCategoryOption.Browser, "Brave Browser"),
            ["opera"] = (AppCategoryOption.Browser, "Opera"),
            ["vivaldi"] = (AppCategoryOption.Browser, "Vivaldi"),
            ["arc"] = (AppCategoryOption.Browser, "Arc Browser"),

            ["discord"] = (AppCategoryOption.Communication, "Discord"),
            ["slack"] = (AppCategoryOption.Communication, "Slack"),
            ["teams"] = (AppCategoryOption.Communication, "Microsoft Teams"),
            ["ms-teams"] = (AppCategoryOption.Communication, "Microsoft Teams"),
            ["zoom"] = (AppCategoryOption.Communication, "Zoom"),
            ["telegram"] = (AppCategoryOption.Communication, "Telegram"),
            ["whatsapp"] = (AppCategoryOption.Communication, "WhatsApp"),
            ["outlook"] = (AppCategoryOption.Communication, "Microsoft Outlook"),
            ["olk"] = (AppCategoryOption.Communication, "Outlook"),
            ["thunderbird"] = (AppCategoryOption.Communication, "Thunderbird"),

            ["spotify"] = (AppCategoryOption.Entertainment, "Spotify"),
            ["vlc"] = (AppCategoryOption.Entertainment, "VLC Media Player"),
            ["mpv"] = (AppCategoryOption.Entertainment, "mpv"),
            ["mpc-hc64"] = (AppCategoryOption.Entertainment, "MPC-HC"),
            ["steam"] = (AppCategoryOption.Entertainment, "Steam"),
            ["steamwebhelper"] = (AppCategoryOption.Entertainment, "Steam"),
            ["epicgameslauncher"] = (AppCategoryOption.Entertainment, "Epic Games"),

            ["winword"] = (AppCategoryOption.Productivity, "Microsoft Word"),
            ["excel"] = (AppCategoryOption.Productivity, "Microsoft Excel"),
            ["powerpnt"] = (AppCategoryOption.Productivity, "Microsoft PowerPoint"),
            ["onenote"] = (AppCategoryOption.Productivity, "OneNote"),
            ["notion"] = (AppCategoryOption.Productivity, "Notion"),
            ["obsidian"] = (AppCategoryOption.Productivity, "Obsidian"),
            ["notepad++"] = (AppCategoryOption.Productivity, "Notepad++"),
            ["notepad"] = (AppCategoryOption.Productivity, "Notepad"),
            ["acrobat"] = (AppCategoryOption.Productivity, "Adobe Acrobat"),
            ["acrord32"] = (AppCategoryOption.Productivity, "Adobe Reader"),
            ["figma"] = (AppCategoryOption.Productivity, "Figma"),
            ["blender"] = (AppCategoryOption.Productivity, "Blender"),

            ["explorer"] = (AppCategoryOption.System, "File Explorer"),
            ["taskmgr"] = (AppCategoryOption.System, "Task Manager"),
            ["systemsettings"] = (AppCategoryOption.System, "Windows Settings"),
            ["mmc"] = (AppCategoryOption.System, "Management Console"),
            ["mochi"] = (AppCategoryOption.System, "Mochi"),
            ["sysmonitor.app"] = (AppCategoryOption.System, "SysMonitor (Legacy)")
        };

    public static string NormalizeProcessStem(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
            return string.Empty;

        string trimmed = processName.Trim();
        return trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? trimmed[..^4]
            : trimmed;
    }

    public static AppCategoryOption GetDefaultCategory(string processName)
    {
        string stem = NormalizeProcessStem(processName);
        return KnownApps.TryGetValue(stem, out var entry)
            ? entry.Category
            : AppCategoryOption.Other;
    }

    public static string GetKnownDisplayName(string processName)
    {
        string stem = NormalizeProcessStem(processName);
        if (KnownApps.TryGetValue(stem, out var entry))
            return entry.FriendlyName;

        return string.IsNullOrEmpty(stem) ? processName : stem;
    }
}

