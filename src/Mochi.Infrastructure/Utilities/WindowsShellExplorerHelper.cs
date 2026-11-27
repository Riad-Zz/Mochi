using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Mochi.Infrastructure.Utilities;

/// <summary>
/// Opens Windows File Explorer reliably for local files and folders, handling paths with spaces
/// via Shell item selection (SHOpenFolderAndSelectItems) with quoted explorer.exe fallback.
/// </summary>
internal static class WindowsShellExplorerHelper
{
    public static bool SelectItemInExplorer(string fullPath, out string? errorMessage)
    {
        errorMessage = null;
        try
        {
            if (TryShellSelect(fullPath))
                return true;

            Process.Start(new ProcessStartInfo("explorer.exe")
            {
                UseShellExecute = false,
                Arguments = $"/select,\"{fullPath}\""
            });
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    public static bool OpenFolderInExplorer(string fullPath, out string? errorMessage)
    {
        errorMessage = null;
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe")
            {
                UseShellExecute = false,
                Arguments = $"\"{fullPath}\""
            });
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    private static bool TryShellSelect(string fullPath)
    {
        nint pidl = nint.Zero;
        try
        {
            pidl = ILCreateFromPathW(fullPath);
            if (pidl == nint.Zero)
                return false;

            return SHOpenFolderAndSelectItems(pidl, 0, nint.Zero, 0) == 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (pidl != nint.Zero)
                ILFree(pidl);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern nint ILCreateFromPathW(string pszPath);

    [DllImport("shell32.dll")]
    private static extern int SHOpenFolderAndSelectItems(nint pidlFolder, uint cidl, nint apidl, uint dwFlags);

    [DllImport("shell32.dll")]
    private static extern void ILFree(nint pidl);
}

