using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace ShouTech.App.Services;

/// <summary>
/// Verifies every first-party application binary with the Windows Authenticode trust provider.
/// Assembly metadata is never treated as proof of publisher identity.
/// </summary>
public static class ExecutableSignatureVerifier
{
    private static readonly Guid AuthenticodePolicy = new("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");

    private static readonly string[] RequiredBinaries =
    {
        "ShouTech.ERP.exe",
        "ShouTech.ERP.dll",
        "Domain.dll",
        "App.dll",
        "Infra.dll"
    };

    private static readonly string[] OptionalBinaries =
    {
        "StDevId.exe",
        "StDevId.dll"
    };

    public static ExecutableSignatureResult VerifyCurrentInstallation()
    {
        if (!OperatingSystem.IsWindows())
            return ExecutableSignatureResult.Untrusted(AppContext.BaseDirectory, unchecked((int)0x80004001));

        var baseDirectory = AppContext.BaseDirectory;
        var paths = new List<string>(RequiredBinaries.Length + OptionalBinaries.Length);
        foreach (var binary in RequiredBinaries)
            paths.Add(Path.Combine(baseDirectory, binary));

        foreach (var binary in OptionalBinaries)
        {
            var optionalPath = Path.Combine(baseDirectory, binary);
            if (File.Exists(optionalPath))
                paths.Add(optionalPath);
        }

        string? publisherName = null;
        string? certificateThumbprint = null;

        foreach (var path in paths)
        {
            var result = Verify(path);
            if (!result.IsTrusted)
                return ExecutableSignatureResult.Untrusted(path, result.StatusCode);

            if (publisherName is null)
            {
                publisherName = result.PublisherName;
                certificateThumbprint = result.CertificateThumbprint;
                continue;
            }

            if (!string.Equals(certificateThumbprint, result.CertificateThumbprint, StringComparison.OrdinalIgnoreCase))
                return ExecutableSignatureResult.Untrusted(path, unchecked((int)0x800B0109));
        }

        return new ExecutableSignatureResult(
            true,
            publisherName ?? string.Empty,
            string.Join("; ", paths),
            0,
            certificateThumbprint ?? string.Empty);
    }

    public static ExecutableSignatureResult Verify(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !OperatingSystem.IsWindows())
            return ExecutableSignatureResult.Untrusted(filePath ?? string.Empty, unchecked((int)0x80004001));

        var fullPath = Path.GetFullPath(filePath);
        if (!File.Exists(fullPath))
            return ExecutableSignatureResult.Untrusted(fullPath, unchecked((int)0x80070002));

        var pathPointer = Marshal.StringToCoTaskMemUni(fullPath);
        var fileInfoPointer = IntPtr.Zero;
        try
        {
            var fileInfo = new WinTrustFileInfo
            {
                StructSize = (uint)Marshal.SizeOf<WinTrustFileInfo>(),
                FilePath = pathPointer,
                FileHandle = IntPtr.Zero,
                KnownSubject = IntPtr.Zero
            };
            fileInfoPointer = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
            Marshal.StructureToPtr(fileInfo, fileInfoPointer, false);

            var trustData = new WinTrustData
            {
                StructSize = (uint)Marshal.SizeOf<WinTrustData>(),
                UiChoice = 2,
                RevocationChecks = 0,
                UnionChoice = 1,
                FileInfo = fileInfoPointer,
                StateAction = 1,
                ProviderFlags = 0x00000080
            };

            var actionIdentifier = AuthenticodePolicy;
            var status = WinVerifyTrust(IntPtr.Zero, ref actionIdentifier, ref trustData);
            try
            {
                if (status != 0)
                    return ExecutableSignatureResult.Untrusted(fullPath, status);

                using var certificate = X509Certificate.CreateFromSignedFile(fullPath);
                var publisher = certificate.GetNameInfo(X509NameType.SimpleName, false);
                var thumbprint = certificate.GetCertHashString();
                return new ExecutableSignatureResult(true, publisher, fullPath, 0, thumbprint);
            }
            finally
            {
                trustData.StateAction = 2;
                actionIdentifier = AuthenticodePolicy;
                _ = WinVerifyTrust(IntPtr.Zero, ref actionIdentifier, ref trustData);
            }
        }
        catch (Exception)
        {
            return ExecutableSignatureResult.Untrusted(fullPath, unchecked((int)0x800B0100));
        }
        finally
        {
            if (fileInfoPointer != IntPtr.Zero)
                Marshal.FreeHGlobal(fileInfoPointer);
            Marshal.FreeCoTaskMem(pathPointer);
        }
    }

    [DllImport("wintrust.dll", ExactSpelling = true, PreserveSig = true)]
    private static extern int WinVerifyTrust(
        IntPtr windowHandle,
        ref Guid actionIdentifier,
        ref WinTrustData trustData);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustFileInfo
    {
        public uint StructSize;
        public IntPtr FilePath;
        public IntPtr FileHandle;
        public IntPtr KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustData
    {
        public uint StructSize;
        public IntPtr PolicyCallbackData;
        public IntPtr SipClientData;
        public uint UiChoice;
        public uint RevocationChecks;
        public uint UnionChoice;
        public IntPtr FileInfo;
        public uint StateAction;
        public IntPtr StateData;
        public IntPtr UrlReference;
        public uint ProviderFlags;
        public uint UiContext;
        public IntPtr SignatureSettings;
    }
}

public sealed record ExecutableSignatureResult(
    bool IsTrusted,
    string PublisherName,
    string FilePath,
    int StatusCode,
    string CertificateThumbprint)
{
    public static ExecutableSignatureResult Untrusted(string filePath, int statusCode) =>
        new(false, string.Empty, filePath, statusCode, string.Empty);
}
