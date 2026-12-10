using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace ShouTech.Domain;

/// <summary>
/// Encrypted program-resource pack ("ShouTech.stpk") shipped beside the
/// executable in customer installations. Every app-owned data file that
/// used to install as plaintext — machine configuration, language and
/// error catalogs, chart-of-accounts templates, migration SQL and its
/// checksum manifest, and the shipped help text — is packed at build
/// time (tools/ProtPack, run by packaging/build-installer.ps1) into this
/// single AES-256-GCM container and the plaintext files are removed
/// from the publish output. Loaders ask this class first and fall back
/// to the loose file only when no pack is present (developer builds
/// running from the source tree), so startup never depends on
/// extracting plaintext to disk: entries decrypt in memory only.
///
/// Format v1 (little-endian):
///   magic "STPK", version byte (1), entry count (int32)
///   per entry: nonce (12 bytes, random per entry),
///              cipher length (int32), GCM tag (16 bytes), ciphertext
///   entry plaintext: path length (int32), path (UTF-8, '/'
///              separators), file bytes
/// Paths are encrypted with the content, so the installed pack does
/// not even reveal the program's file layout. The entry index is
/// bound as GCM additional authenticated data, so an entry cannot be
/// swapped, truncated, or edited without failing authentication. A tampered pack fails closed with
/// <see cref="InvalidDataException"/>; it never silently falls back to
/// a planted plaintext file.
///
/// Honest limit (docs/PROTECTION.md): the decryption key must ship
/// inside the program for the program to read its own resources
/// offline, so this is strong encryption at rest plus tamper evidence
/// against casual inspection and modification — not secrecy against a
/// determined reverse engineer who extracts the key from the binary.
/// The key is stored as two XOR shares so no single byte string in the
/// binary is the key, and rotating it is a shares change plus a repack.
/// </summary>
public static class ProtPack
{
    public const string PackFileName = "ShouTech.stpk";
    private const byte FormatVersion = 1;
    private const int NonceLen = 12;
    private const int TagLen = 16;
    private const int MaxEntries = 100000;
    private const int MaxEntryBytes = 256 * 1024 * 1024;

    // Two XOR shares of the 256-bit pack key; neither share alone is
    // the key. The packaging tool links this same file, so reader and
    // writer can never drift apart.
    private static readonly byte[] ShareA =
    {
        0xCF, 0xFC, 0xF9, 0x6F, 0xD1, 0xEA, 0xB5, 0x6C,
        0x21, 0xE9, 0x15, 0x58, 0xB2, 0x61, 0xC5, 0xBC,
        0x44, 0xF2, 0x5F, 0xCF, 0x62, 0x6B, 0x56, 0x97,
        0xED, 0x41, 0xC6, 0x2A, 0x6F, 0xE6, 0x24, 0x3C
    };

    private static readonly byte[] ShareB =
    {
        0x5A, 0xA8, 0xA2, 0xC3, 0xB8, 0x43, 0xF0, 0xC9,
        0x1F, 0xB2, 0x9A, 0x4E, 0x44, 0x46, 0x70, 0xC4,
        0xEC, 0xBA, 0xB8, 0x9C, 0xCB, 0xCF, 0x9D, 0x27,
        0x90, 0x74, 0xB4, 0x8B, 0xC9, 0x24, 0xB9, 0xF8
    };

    private sealed record Entry(string Path, byte[] Content);

    private static readonly object Gate = new();
    private static bool _loaded;
    private static Dictionary<string, Entry>? _entries;

    /// <summary>True when a pack file sits beside the executable
    /// (customer installation). Developer builds have none.</summary>
    public static bool IsPresent
    {
        get { EnsureLoaded(); return _entries is not null; }
    }

    /// <summary>All packed relative paths ('/' separators), or empty
    /// when no pack is present.</summary>
    public static IReadOnlyList<string> Paths
    {
        get
        {
            EnsureLoaded();
            return _entries is null
                ? Array.Empty<string>()
                : _entries.Keys.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
        }
    }

    public static bool Contains(string relativePath)
    {
        EnsureLoaded();
        return _entries is not null && _entries.ContainsKey(Normalize(relativePath));
    }

    /// <summary>Packed paths under a folder prefix, optionally filtered
    /// by extension (e.g. List("Resources/COA", ".shc")).</summary>
    public static IReadOnlyList<string> List(string prefix, string? extension = null)
    {
        var normalizedPrefix = Normalize(prefix).TrimEnd('/') + "/";
        return Paths
            .Where(p => p.StartsWith(normalizedPrefix, StringComparison.OrdinalIgnoreCase)
                        && (extension is null || p.EndsWith(extension, StringComparison.OrdinalIgnoreCase)))
            .ToArray();
    }

    /// <summary>Decrypts one entry in memory. Returns false only when
    /// no pack is present or the entry is absent; a present but
    /// tampered entry throws <see cref="InvalidDataException"/>
    /// (fail closed, never a plaintext fallback).</summary>
    public static bool TryRead(string relativePath, out byte[] bytes)
    {
        EnsureLoaded();
        bytes = Array.Empty<byte>();
        if (_entries is null || !_entries.TryGetValue(Normalize(relativePath), out var entry))
            return false;
        bytes = (byte[])entry.Content.Clone();
        return true;
    }

    public static bool TryReadText(string relativePath, out string text)
    {
        text = string.Empty;
        if (!TryRead(relativePath, out var bytes))
            return false;
        text = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
        return true;
    }

    /// <summary>Pack-first, loose-file-second text read for loaders.
    /// The loose file is consulted only when the pack has no such
    /// entry (developer layout); when a pack is present its content
    /// always wins, so a planted plaintext file cannot override the
    /// shipped, authenticated resource.</summary>
    public static string? ReadText(string relativePath, string? loosePath = null)
    {
        if (TryReadText(relativePath, out var text))
            return text;
        if (IsPresent)
            return null;
        var path = loosePath ?? Path.Combine(AppContext.BaseDirectory, relativePath);
        return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null;
    }

    public static string Normalize(string relativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        var normalized = relativePath.Replace('\\', '/').Trim();
        while (normalized.StartsWith("./", StringComparison.Ordinal))
            normalized = normalized[2..];
        return normalized.TrimStart('/');
    }

    private static void EnsureLoaded()
    {
        lock (Gate)
        {
            if (_loaded)
                return;
            _loaded = true;
            var path = Path.Combine(AppContext.BaseDirectory, PackFileName);
            if (!File.Exists(path))
                return;
            _entries = Parse(File.ReadAllBytes(path));
        }
    }

    /// <summary>Parses and indexes a pack image without decrypting
    /// entries. Exposed for the packaging tool's verify step and for
    /// tests; entry decryption still authenticates per entry.</summary>
    public static IReadOnlyList<string> ParsePaths(byte[] pack)
        => Parse(pack).Keys.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>Decrypts one entry from a pack image (tool verify and
    /// tests). Throws on tampering or a missing entry.</summary>
    public static byte[] ReadFrom(byte[] pack, string relativePath)
    {
        var entries = Parse(pack);
        if (!entries.TryGetValue(Normalize(relativePath), out var entry))
            throw new InvalidDataException($"Pack has no entry '{relativePath}'.");
        return (byte[])entry.Content.Clone();
    }

    private static Dictionary<string, Entry> Parse(byte[] pack)
    {
        ArgumentNullException.ThrowIfNull(pack);
        var entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        using var stream = new MemoryStream(pack, writable: false);
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);

        if (pack.Length < 9 || Encoding.ASCII.GetString(reader.ReadBytes(4)) != "STPK")
            throw new InvalidDataException("Resource pack is missing or damaged (bad header). Reinstall ShouTech ERP.");
        var version = reader.ReadByte();
        if (version != FormatVersion)
            throw new InvalidDataException($"Resource pack version {version} is not supported by this build. Reinstall ShouTech ERP.");
        var count = reader.ReadInt32();
        if (count < 0 || count > MaxEntries)
            throw new InvalidDataException("Resource pack is damaged (entry count). Reinstall ShouTech ERP.");

        for (var i = 0; i < count; i++)
        {
            var nonce = reader.ReadBytes(NonceLen);
            var cipherLength = reader.ReadInt32();
            if (nonce.Length != NonceLen || cipherLength <= 4 || cipherLength > MaxEntryBytes)
                throw new InvalidDataException("Resource pack is damaged (entry size). Reinstall ShouTech ERP.");
            var tag = reader.ReadBytes(TagLen);
            var cipher = reader.ReadBytes(cipherLength);
            if (tag.Length != TagLen || cipher.Length != cipherLength)
                throw new InvalidDataException("Resource pack is truncated. Reinstall ShouTech ERP.");

            var plain = new byte[cipher.Length];
            try
            {
                using var aes = new AesGcm(Key(), TagLen);
                aes.Decrypt(nonce, cipher, tag, plain, Aad(i));
            }
            catch (CryptographicException ex)
            {
                throw new InvalidDataException(
                    "Resource pack failed its integrity check. Reinstall ShouTech ERP.", ex);
            }

            var pathLength = BitConverter.ToInt32(plain, 0);
            if (pathLength <= 0 || pathLength > 4096 || 4 + pathLength > plain.Length)
                throw new InvalidDataException("Resource pack is damaged (entry path). Reinstall ShouTech ERP.");
            var path = Normalize(Encoding.UTF8.GetString(plain, 4, pathLength));
            if (path.Contains("..", StringComparison.Ordinal))
                throw new InvalidDataException("Resource pack is damaged (entry path escapes the program folder). Reinstall ShouTech ERP.");
            var content = plain.AsSpan(4 + pathLength).ToArray();
            if (!entries.TryAdd(path, new Entry(path, content)))
                throw new InvalidDataException($"Resource pack contains '{path}' twice. Reinstall ShouTech ERP.");
        }

        if (stream.Position != stream.Length)
            throw new InvalidDataException("Resource pack has trailing data. Reinstall ShouTech ERP.");
        return entries;
    }

    private static byte[] Aad(int index)
        => Encoding.UTF8.GetBytes($"STPK1:{index}");

    private static byte[] Key()
    {
        var key = new byte[ShareA.Length];
        for (var i = 0; i < key.Length; i++)
            key[i] = (byte)(ShareA[i] ^ ShareB[i]);
        return key;
    }

#if PROTPACK_TOOL
    /// <summary>Builds a pack image. Compiled only into the packaging
    /// tool (tools/ProtPack), never into the shipped program, so the
    /// installed binary carries no pack writer.</summary>
    public static byte[] Create(IReadOnlyDictionary<string, byte[]> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(Encoding.ASCII.GetBytes("STPK"));
        writer.Write(FormatVersion);
        var ordered = files
            .Select(pair => (Path: Normalize(pair.Key), Bytes: pair.Value))
            .OrderBy(item => item.Path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        writer.Write(ordered.Length);
        using var aes = new AesGcm(Key(), TagLen);
        for (var i = 0; i < ordered.Length; i++)
        {
            var (path, bytes) = ordered[i];
            var pathBytes = Encoding.UTF8.GetBytes(path);
            var plain = new byte[4 + pathBytes.Length + bytes.Length];
            BitConverter.TryWriteBytes(plain.AsSpan(0, 4), pathBytes.Length);
            pathBytes.CopyTo(plain.AsSpan(4));
            bytes.CopyTo(plain.AsSpan(4 + pathBytes.Length));
            var nonce = RandomNumberGenerator.GetBytes(NonceLen);
            writer.Write(nonce);
            var cipher = new byte[plain.Length];
            var tag = new byte[TagLen];
            aes.Encrypt(nonce, plain, cipher, tag, Aad(i));
            writer.Write(cipher.Length);
            writer.Write(tag);
            writer.Write(cipher);
        }
        writer.Flush();
        return stream.ToArray();
    }
#endif
}
