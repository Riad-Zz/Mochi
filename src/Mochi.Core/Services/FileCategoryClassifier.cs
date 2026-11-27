using Mochi.Core.Models;

namespace Mochi.Core.Services;

/// <summary>
/// Deterministic extension-to-category classifier for Storage Analyzer breakdown charts.
/// </summary>
public static class FileCategoryClassifier
{
    private static readonly Dictionary<string, StorageFileCategory> ExtensionMap =
        new(StringComparer.OrdinalIgnoreCase)
        {
            // Media
            [".mp4"] = StorageFileCategory.Media, [".mkv"] = StorageFileCategory.Media,
            [".avi"] = StorageFileCategory.Media, [".mov"] = StorageFileCategory.Media,
            [".wmv"] = StorageFileCategory.Media, [".webm"] = StorageFileCategory.Media,
            [".mp3"] = StorageFileCategory.Media, [".flac"] = StorageFileCategory.Media,
            [".wav"] = StorageFileCategory.Media, [".aac"] = StorageFileCategory.Media,
            [".ogg"] = StorageFileCategory.Media, [".m4a"] = StorageFileCategory.Media,
            [".jpg"] = StorageFileCategory.Media, [".jpeg"] = StorageFileCategory.Media,
            [".png"] = StorageFileCategory.Media, [".webp"] = StorageFileCategory.Media,
            [".gif"] = StorageFileCategory.Media, [".bmp"] = StorageFileCategory.Media,
            [".heic"] = StorageFileCategory.Media, [".raw"] = StorageFileCategory.Media,
            [".psd"] = StorageFileCategory.Media, [".svg"] = StorageFileCategory.Media,

            // Archives
            [".zip"] = StorageFileCategory.Archives, [".7z"] = StorageFileCategory.Archives,
            [".rar"] = StorageFileCategory.Archives, [".tar"] = StorageFileCategory.Archives,
            [".gz"] = StorageFileCategory.Archives, [".tgz"] = StorageFileCategory.Archives,
            [".bz2"] = StorageFileCategory.Archives, [".xz"] = StorageFileCategory.Archives,
            [".zst"] = StorageFileCategory.Archives, [".cab"] = StorageFileCategory.Archives,

            // Code & Dev / Build Artifacts
            [".cs"] = StorageFileCategory.CodeAndDev, [".csproj"] = StorageFileCategory.CodeAndDev,
            [".sln"] = StorageFileCategory.CodeAndDev, [".xaml"] = StorageFileCategory.CodeAndDev,
            [".ts"] = StorageFileCategory.CodeAndDev, [".tsx"] = StorageFileCategory.CodeAndDev,
            [".js"] = StorageFileCategory.CodeAndDev, [".jsx"] = StorageFileCategory.CodeAndDev,
            [".py"] = StorageFileCategory.CodeAndDev, [".java"] = StorageFileCategory.CodeAndDev,
            [".cpp"] = StorageFileCategory.CodeAndDev, [".c"] = StorageFileCategory.CodeAndDev,
            [".h"] = StorageFileCategory.CodeAndDev, [".hpp"] = StorageFileCategory.CodeAndDev,
            [".go"] = StorageFileCategory.CodeAndDev, [".rs"] = StorageFileCategory.CodeAndDev,
            [".dll"] = StorageFileCategory.CodeAndDev, [".pdb"] = StorageFileCategory.CodeAndDev,
            [".lib"] = StorageFileCategory.CodeAndDev, [".obj"] = StorageFileCategory.CodeAndDev,
            [".nupkg"] = StorageFileCategory.CodeAndDev, [".vsix"] = StorageFileCategory.CodeAndDev,
            [".whl"] = StorageFileCategory.CodeAndDev, [".jar"] = StorageFileCategory.CodeAndDev,
            [".db"] = StorageFileCategory.CodeAndDev, [".sqlite"] = StorageFileCategory.CodeAndDev,

            // Documents
            [".pdf"] = StorageFileCategory.Documents, [".doc"] = StorageFileCategory.Documents,
            [".docx"] = StorageFileCategory.Documents, [".xls"] = StorageFileCategory.Documents,
            [".xlsx"] = StorageFileCategory.Documents, [".ppt"] = StorageFileCategory.Documents,
            [".pptx"] = StorageFileCategory.Documents, [".txt"] = StorageFileCategory.Documents,
            [".md"] = StorageFileCategory.Documents, [".csv"] = StorageFileCategory.Documents,
            [".json"] = StorageFileCategory.Documents, [".xml"] = StorageFileCategory.Documents,
            [".yaml"] = StorageFileCategory.Documents, [".yml"] = StorageFileCategory.Documents,

            // Installers / Disk Images
            [".exe"] = StorageFileCategory.Installers, [".msi"] = StorageFileCategory.Installers,
            [".msix"] = StorageFileCategory.Installers, [".appx"] = StorageFileCategory.Installers,
            [".iso"] = StorageFileCategory.Installers, [".img"] = StorageFileCategory.Installers,
            [".vhd"] = StorageFileCategory.Installers, [".vhdx"] = StorageFileCategory.Installers,

            // Logs & Temporary
            [".log"] = StorageFileCategory.LogsAndTemp, [".tmp"] = StorageFileCategory.LogsAndTemp,
            [".temp"] = StorageFileCategory.LogsAndTemp, [".dmp"] = StorageFileCategory.LogsAndTemp,
            [".etl"] = StorageFileCategory.LogsAndTemp, [".bak"] = StorageFileCategory.LogsAndTemp,
            [".old"] = StorageFileCategory.LogsAndTemp, [".cache"] = StorageFileCategory.LogsAndTemp
        };

    public static StorageFileCategory Classify(string fileNameOrExtension)
    {
        if (string.IsNullOrWhiteSpace(fileNameOrExtension))
            return StorageFileCategory.Other;

        string ext = fileNameOrExtension.StartsWith('.') && !fileNameOrExtension.Contains(Path.DirectorySeparatorChar)
            ? fileNameOrExtension
            : Path.GetExtension(fileNameOrExtension);

        if (string.IsNullOrWhiteSpace(ext))
            return StorageFileCategory.Other;

        return ExtensionMap.TryGetValue(ext, out var category)
            ? category
            : StorageFileCategory.Other;
    }

    public static string GetDisplayName(StorageFileCategory category) => category switch
    {
        StorageFileCategory.Media => "Media",
        StorageFileCategory.Archives => "Archives",
        StorageFileCategory.CodeAndDev => "Code & Dev",
        StorageFileCategory.Documents => "Documents",
        StorageFileCategory.Installers => "Installers & ISOs",
        StorageFileCategory.LogsAndTemp => "Logs & Temp",
        _ => "Other"
    };
}

