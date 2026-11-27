using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using Mochi.Core.Interfaces;
using Mochi.Core.Models;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security.WinTrust;

namespace Mochi.Infrastructure.Processes;

/// <summary>
/// Provides cached Authenticode signature verification, PE version metadata,
/// and guarded Explorer / Shell file properties actions without stalling telemetry.
/// </summary>
public sealed class WindowsProcessMetadataService : IProcessMetadataService
{
    private const int MaxCacheEntries = 512;
    private static readonly Guid WinTrustActionGenericVerifyV2 = new("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");

    private readonly ConcurrentDictionary<string, ProcessBinaryInfo> _cache = new(StringComparer.OrdinalIgnoreCase);

    public bool TryGetCachedBinaryInfo(string? executablePath, out ProcessBinaryInfo? info)
    {
        info = null;
        if (string.IsNullOrWhiteSpace(executablePath))
            return false;

        return _cache.TryGetValue(executablePath, out info);
    }

    public Task<ProcessBinaryInfo> GetBinaryInfoAsync(string? executablePath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return Task.FromResult(new ProcessBinaryInfo(
                string.Empty,
                string.Empty,
                string.Empty,
                string.Empty,
                SignatureVerificationStatus.Unavailable,
                string.Empty));
        }

        if (_cache.TryGetValue(executablePath, out ProcessBinaryInfo? cached))
            return Task.FromResult(cached);

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            ProcessBinaryInfo info = InspectExecutable(executablePath);
            if (_cache.Count < MaxCacheEntries)
                _cache.TryAdd(executablePath, info);
            return info;
        }, cancellationToken);
    }

    public bool OpenFileLocation(string? executablePath, out string? errorMessage)
    {
        errorMessage = null;
        if (!TryNormalizeLocalExistingFile(executablePath, out string fullPath, out errorMessage))
            return false;

        return Mochi.Infrastructure.Utilities.WindowsShellExplorerHelper.SelectItemInExplorer(fullPath, out errorMessage);
    }

    public bool ShowFileProperties(string? executablePath, out string? errorMessage)
    {
        errorMessage = null;
        if (!TryNormalizeLocalExistingFile(executablePath, out string fullPath, out errorMessage))
            return false;

        try
        {
            var info = new ShellExecuteInfo
            {
                cbSize = Marshal.SizeOf<ShellExecuteInfo>(),
                fMask = SeeMaskInvokeIdList,
                lpVerb = "properties",
                lpFile = fullPath,
                nShow = 1
            };

            if (!ShellExecuteEx(ref info))
            {
                errorMessage = $"Failed to open file properties (Win32 error {Marshal.GetLastWin32Error()}).";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    private const uint SeeMaskInvokeIdList = 0x0000000C;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ShellExecuteEx(ref ShellExecuteInfo lpExecInfo);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellExecuteInfo
    {
        public int cbSize;
        public uint fMask;
        public nint hwnd;
        public string? lpVerb;
        public string? lpFile;
        public string? lpParameters;
        public string? lpDirectory;
        public int nShow;
        public nint hInstApp;
        public nint lpIDList;
        public string? lpClass;
        public nint hkeyClass;
        public uint dwHotKey;
        public nint hIcon;
        public nint hProcess;
    }

    private static ProcessBinaryInfo InspectExecutable(string rawPath)
    {
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(rawPath);
            if (!File.Exists(fullPath))
            {
                return new ProcessBinaryInfo(
                    rawPath,
                    string.Empty,
                    string.Empty,
                    string.Empty,
                    SignatureVerificationStatus.Unavailable,
                    string.Empty);
            }
        }
        catch
        {
            return new ProcessBinaryInfo(
                rawPath,
                string.Empty,
                string.Empty,
                string.Empty,
                SignatureVerificationStatus.Unavailable,
                string.Empty);
        }

        string company = string.Empty;
        string description = string.Empty;
        string version = string.Empty;

        try
        {
            var vi = FileVersionInfo.GetVersionInfo(fullPath);
            company = vi.CompanyName?.Trim() ?? string.Empty;
            description = vi.FileDescription?.Trim() ?? string.Empty;
            version = vi.FileVersion?.Trim() ?? string.Empty;
        }
        catch
        {
            // Protected or unreadable resource section.
        }

        string publisher = ReadSignerPublisher(fullPath);
        SignatureVerificationStatus sigStatus = VerifyAuthenticode(fullPath);

        if (sigStatus == SignatureVerificationStatus.Verified && string.IsNullOrWhiteSpace(publisher))
            publisher = company;

        return new ProcessBinaryInfo(
            fullPath,
            company,
            description,
            version,
            sigStatus,
            publisher);
    }

    private static string ReadSignerPublisher(string fullPath)
    {
        try
        {
#pragma warning disable SYSLIB0057 // CreateFromSignedFile intentionally inspects embedded Authenticode PE signer
            using X509Certificate cert = X509Certificate.CreateFromSignedFile(fullPath);
#pragma warning restore SYSLIB0057
            using var cert2 = new X509Certificate2(cert);
            return cert2.GetNameInfo(X509NameType.SimpleName, forIssuer: false)?.Trim() ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static unsafe SignatureVerificationStatus VerifyAuthenticode(string fullPath)
    {
        try
        {
            fixed (char* pFile = fullPath)
            {
                var fileInfo = new WINTRUST_FILE_INFO
                {
                    cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
                    pcwszFilePath = new PCWSTR(pFile)
                };

                var trustData = new WINTRUST_DATA
                {
                    cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                    dwUIChoice = WINTRUST_DATA_UICHOICE.WTD_UI_NONE,
                    fdwRevocationChecks = WINTRUST_DATA_REVOCATION_CHECKS.WTD_REVOKE_NONE,
                    dwUnionChoice = WINTRUST_DATA_UNION_CHOICE.WTD_CHOICE_FILE,
                    dwStateAction = WINTRUST_DATA_STATE_ACTION.WTD_STATEACTION_VERIFY,
                    dwProvFlags = WINTRUST_DATA_PROVIDER_FLAGS.WTD_SAFER_FLAG | WINTRUST_DATA_PROVIDER_FLAGS.WTD_CACHE_ONLY_URL_RETRIEVAL
                };
                trustData.Anonymous.pFile = &fileInfo;

                Guid action = WinTrustActionGenericVerifyV2;
                int result = PInvoke.WinVerifyTrust(new HWND(nint.Zero), &action, &trustData);

                trustData.dwStateAction = WINTRUST_DATA_STATE_ACTION.WTD_STATEACTION_CLOSE;
                PInvoke.WinVerifyTrust(new HWND(nint.Zero), &action, &trustData);

                return result switch
                {
                    0 => SignatureVerificationStatus.Verified,
                    unchecked((int)0x800B0100) => SignatureVerificationStatus.Unsigned, // TRUST_E_NOSIGNATURE
                    _ => SignatureVerificationStatus.InvalidOrUntrusted
                };
            }
        }
        catch
        {
            return SignatureVerificationStatus.Unavailable;
        }
    }

    private static bool TryNormalizeLocalExistingFile(string? path, out string fullPath, out string? errorMessage)
    {
        fullPath = string.Empty;
        errorMessage = null;

        if (string.IsNullOrWhiteSpace(path))
        {
            errorMessage = "Executable path is unavailable (possibly a protected system process).";
            return false;
        }

        try
        {
            fullPath = Path.GetFullPath(path);
            if (!Path.IsPathRooted(fullPath) || fullPath.StartsWith(@"\\", StringComparison.Ordinal))
            {
                errorMessage = "Unsupported or non-local executable path.";
                return false;
            }

            if (!File.Exists(fullPath))
            {
                errorMessage = "Executable file was not found on disk.";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }
}
