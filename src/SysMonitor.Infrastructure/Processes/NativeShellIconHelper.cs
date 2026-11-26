using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.UI.WindowsAndMessaging;

namespace SysMonitor.Infrastructure.Processes;

/// <summary>
/// Safely extracts native Win32 HICON handles for executables using Shell32 SHGetFileInfoW
/// and guarantees immediate CsWin32 DestroyIcon cleanup so zero GDI handles leak.
/// </summary>
public static partial class NativeShellIconHelper
{
    private const uint ShgfiIcon = 0x000000100;
    private const uint ShgfiLargeIcon = 0x000000000;

    public static T? ExtractIcon<T>(string? executablePath, Func<nint, T?> converter) where T : class
    {
        if (string.IsNullOrWhiteSpace(executablePath))
            return null;

        try
        {
            if (!Path.IsPathFullyQualified(executablePath) || !File.Exists(executablePath))
                return null;

            var shfi = new ShFileInfoW();
            nuint res = SHGetFileInfoW(
                executablePath,
                0,
                ref shfi,
                (uint)Marshal.SizeOf<ShFileInfoW>(),
                ShgfiIcon | ShgfiLargeIcon);

            if (res == 0 || shfi.hIcon == nint.Zero)
                return null;

            try
            {
                return converter(shfi.hIcon);
            }
            finally
            {
                PInvoke.DestroyIcon(new HICON(shfi.hIcon));
            }
        }
        catch
        {
            return null;
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nuint SHGetFileInfoW(
        string pszPath,
        uint dwFileAttributes,
        ref ShFileInfoW psfi,
        uint cbFileInfo,
        uint uFlags);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileInfoW
    {
        public nint hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }
}
