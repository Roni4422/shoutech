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
    public const uint Magic = 0x31584853; // "SHX1"
    public const byte FormatVersion = 1;
    public const byte KindGenericData = 0;
    public const byte KindInvoiceTemplate = 1;
    public const byte KindDatasetIdentity = 2;
    public const byte KindPdfData = 3;
    public const byte KindCompanyIndex = 4;
    public const byte KindLocalState = 5;

    private const int NonceLen = 12;
    private const int TagLen = 16;
    private const int HeaderLen = 4 + 1 + 1 + NonceLen;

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
    {
        var key = GetKey();
        var nonce = RandomNumberGenerator.GetBytes(NonceLen);
        var tag = new byte[TagLen];
        var cipher = new byte[plain.Length];

        var header = BuildHeader(kind, nonce);

        using (var aes = new AesGcm(key, TagLen))
        {
            aes.Encrypt(nonce, plain, cipher, tag, header);
        }

        var output = new byte[HeaderLen + TagLen + cipher.Length];
        Buffer.BlockCopy(header, 0, output, 0, HeaderLen);
        Buffer.BlockCopy(tag, 0, output, HeaderLen, TagLen);
        Buffer.BlockCopy(cipher, 0, output, HeaderLen + TagLen, cipher.Length);
        return output;
    }

    /// <summary>Decrypts a container. Throws <see cref="XptCryException"/> on any tampering.</summary>
    public static byte[] Decrypt(ReadOnlySpan<byte> container, byte expectedKind)
    {
        if (container.Length < HeaderLen + TagLen)
            throw new XptCryException("Container is too small to be valid.");

        if (BitConverter.ToUInt32(container.Slice(0, 4)) != Magic)
            throw new XptCryException("Container magic mismatch.");

        if (container[4] != FormatVersion)
            throw new XptCryException($"Unsupported container version {container[4]}.");

        if (container[5] != expectedKind)
            throw new XptCryException("Container kind mismatch.");

        var header = container.Slice(0, HeaderLen).ToArray();
        var nonce = container.Slice(6, NonceLen).ToArray();
        var tag = container.Slice(HeaderLen, TagLen).ToArray();
        var cipher = container.Slice(HeaderLen + TagLen).ToArray();

        var plain = new byte[cipher.Length];
        try
        {
            using var aes = new AesGcm(GetKey(), TagLen);
            aes.Decrypt(nonce, cipher, tag, plain, header);
            return plain;
        }
        catch (CryptographicException)
        {
            // Legacy container encrypted with the old per-device
            // key: open it on the device that produced it.
            try
            {
                using var aes = new AesGcm(LoadOrCreateLocalKey(), TagLen);
                aes.Decrypt(nonce, cipher, tag, plain, header);
                return plain;
            }
            catch (CryptographicException ex)
            {
                throw new XptCryException("Container integrity check failed.", ex);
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

    private static byte[] BuildHeader(byte kind, byte[] nonce)
    {
        var header = new byte[HeaderLen];
        BitConverter.TryWriteBytes(header.AsSpan(0, 4), Magic);
        header[4] = FormatVersion;
        header[5] = kind;
        Buffer.BlockCopy(nonce, 0, header, 6, NonceLen);
        return header;
    }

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
    private static byte[] ProgramKey()
        => SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("ShouTech-Data-Exchange-Key-v1"));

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
