using System;
using System.IO;
using System.Security.Cryptography;

using ShouTech.App.Configuration;
using ShouTech.Domain;
namespace ShouTech.App.Services;

/// <summary>
/// Internal encrypted container used for branch-to-branch data exchange and for
/// invoice design templates. Files produced here can only be opened by another
/// licensed installation of ShouTech ERP on the same trust boundary.
///
/// Binary layout (little-endian):
///   [0..3]   Magic "SHX1"
///   [4]      Format version (1)
///   [5]      Payload kind (0 = generic data, 1 = invoice template)
///   [6..17]  12-byte nonce
///   [18..33] 16-byte GCM authentication tag
///   [34..]   Ciphertext
///
/// The header bytes [0..17] are bound as additional authenticated data, so any
/// tampering with kind/version/nonce is detected at decrypt time.
///
/// Key management (owner rule 2026-12-23): exchange files work on
/// several devices running the same program version, so encryption
/// is PROGRAM-bound (product key, like the design files), never
/// device-bound. Decryption still accepts the legacy per-device
/// DPAPI key so files exported before this rule open on the device
/// that made them. An external key provider, when installed, wins.
/// </summary>
public static class XptCry
{
    public const uint Magic = StCont.Magic;
    public const byte FormatVersion = StCont.FormatVersion;
    public const byte KindGenericData = StCont.KindGenericData;
    public const byte KindInvoiceTemplate = StCont.KindInvoiceTemplate;
    public const byte KindDatasetIdentity = StCont.KindDatasetIdentity;
    public const byte KindPdfData = StCont.KindPdfData;
    public const byte KindCompanyIndex = StCont.KindCompanyIndex;
    public const byte KindLocalState = StCont.KindLocalState;

    private static readonly object KeyLock = new();
    private static Func<byte[]>? _externalKeyProvider;
    private static byte[]? _cachedKey;

    /// <summary>Raised when a file fails integrity or authenticity checks.</summary>
    public sealed class XptCryException : Exception
    {
        public XptCryException(string message) : base(message) { }
        public XptCryException(string message, Exception inner) : base(message, inner) { }
    }

    /// <summary>
    /// Installs an external key provider (e.g. the native security core).
    /// Must be called once at application startup before any encrypt/decrypt.
    /// </summary>
    public static void SetKeyProvider(Func<byte[]> provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        lock (KeyLock)
        {
            _externalKeyProvider = provider;
            _cachedKey = null;
        }
    }

    /// <summary>Encrypts a payload into the internal container format.</summary>
    public static byte[] Encrypt(ReadOnlySpan<byte> plain, byte kind)
        => StCont.Encrypt(plain, kind, GetKey());

    /// <summary>Decrypts a container. Throws <see cref="XptCryException"/> on any tampering.</summary>
    public static byte[] Decrypt(ReadOnlySpan<byte> container, byte expectedKind)
    {
        try
        {
            return StCont.Decrypt(container, expectedKind, GetKey());
        }
        catch (StCont.StContException ex)
        {
            // Legacy container encrypted with the old per-device
            // key: open it on the device that produced it.
            try
            {
                return StCont.Decrypt(container, expectedKind, LoadOrCreateLocalKey());
            }
            catch (StCont.StContException)
            {
                throw new XptCryException(ex.Message, ex);
            }
        }
    }

    /// <summary>Encrypts a payload and writes it to disk atomically.</summary>
    public static void EncryptToFile(string path, ReadOnlySpan<byte> plain, byte kind)
    {
        var container = Encrypt(plain, kind);
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, container);
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Reads and decrypts a container file.</summary>
    public static byte[] DecryptFromFile(string path, byte expectedKind)
        => Decrypt(File.ReadAllBytes(path), expectedKind);

    // ------------------------------------------------------------------
    // Key management
    // ------------------------------------------------------------------

    private static byte[] GetKey()
    {
        lock (KeyLock)
        {
            if (_cachedKey != null)
                return _cachedKey;

            _cachedKey = _externalKeyProvider != null
                ? ValidateKey(_externalKeyProvider())
                : ProgramKey();
            return _cachedKey;
        }
    }

    /// <summary>Program-bound product key: every ShouTech
    /// installation derives the same key, so an exchange file
    /// opens on any device with the program (owner 2026-12-23),
    /// while remaining unreadable outside ShouTech.</summary>
    private static byte[] ProgramKey() => StCont.ProgramKey();

    private static byte[] ValidateKey(byte[] key)
    {
        if (key.Length != 32)
            throw new XptCryException("External key provider must return a 256-bit key.");
        return key;
    }

    /// <summary>
    /// Local fallback: random 256-bit master key generated once per installation,
    /// persisted DPAPI-protected (CurrentUser). Replace by SetKeyProvider wiring
    /// to the native security core for hardened builds.
    /// </summary>
    private static byte[] LoadOrCreateLocalKey()
    {
        var path = KeyFilePath();
        // Legacy sec folder fallback if the layout migration could
        // not move the protected key yet; new keys always write to
        // the Settings location.
        var legacyPath = File.Exists(Path.Combine(AppPaths.Settings, "xpt.key"))
            ? Path.Combine(AppPaths.Settings, "xpt.key")
            : Path.Combine(AppPaths.Root, "sec", "xpt.key");
        var readPath = File.Exists(path) ? path
            : File.Exists(legacyPath) ? legacyPath : path;
        try
        {
            if (File.Exists(readPath))
            {
                var protectedBytes = File.ReadAllBytes(readPath);
                return ProtectedData.Unprotect(protectedBytes, null, DataProtectionScope.CurrentUser);
            }
        }
        catch (Exception exL188)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL188, "XptCry.LoadOrCreateLocalKey");
            // Fall through and regenerate; tampered key files are never trusted.
        }

        var key = RandomNumberGenerator.GetBytes(32);
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllBytes(path, ProtectedData.Protect(key, null, DataProtectionScope.CurrentUser));
        return key;
    }

    private static string KeyFilePath()
        => Path.Combine(AppPaths.Settings, "xpt.stc");
}

/// <summary>Local state files the customer must never read
/// (owner 2026-12-30): license, trial, device, install and
/// check-in state live in short opaque AES-256-GCM containers
/// (KindLocalState), never plaintext JSON. A legacy plaintext
/// file is read once, rewritten encrypted, then deleted.</summary>
public static class SecSt
{
    public static string? Read(string opaquePath, params string[] legacyPaths)
    {
        if (File.Exists(opaquePath))
        {
            var text = System.Text.Encoding.UTF8.GetString(
                XptCry.DecryptFromFile(opaquePath, XptCry.KindLocalState));
            DeleteLegacy(legacyPaths);
            return text;
        }
        foreach (var legacy in legacyPaths)
        {
            if (!File.Exists(legacy))
                continue;
            var text = File.ReadAllText(legacy);
            Write(opaquePath, text, legacyPaths);
            return text;
        }
        return null;
    }

    public static void Write(string opaquePath, string text,
        params string[] legacyPaths)
    {
        XptCry.EncryptToFile(opaquePath,
            System.Text.Encoding.UTF8.GetBytes(text), XptCry.KindLocalState);
        DeleteLegacy(legacyPaths);
    }

    public static void DeleteLegacy(params string[] legacyPaths)
    {
        foreach (var legacy in legacyPaths)
        {
            try { if (File.Exists(legacy)) File.Delete(legacy); }
            catch (IOException) { /* next write retries */ }
            catch (UnauthorizedAccessException) { /* next write retries */ }
        }
    }
}
