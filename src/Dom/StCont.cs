using System;
using System.Security.Cryptography;
using System.Text;

namespace ShouTech.Domain;

/// <summary>
/// Shared program-bound encrypted container ("SHX1", AES-256-GCM).
/// One implementation for the main program (XptCry delegates here)
/// and the standalone tools (StCore CompanyList decrypts the
/// company index coms.stci through here), so the format and key
/// can never drift between entry points.
///
/// Binary layout (little-endian):
///   [0..3]   Magic "SHX1"
///   [4]      Format version (1)
///   [5]      Payload kind
///   [6..17]  12-byte nonce
///   [18..33] 16-byte GCM authentication tag
///   [34..]   Ciphertext
/// Header bytes [0..17] are bound as additional authenticated
/// data, so tampering with kind/version/nonce is detected.
/// </summary>
public static class StCont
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

    public sealed class StContException : Exception
    {
        public StContException(string message) : base(message) { }
        public StContException(string message, Exception inner) : base(message, inner) { }
    }

    public static bool IsContainer(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= HeaderLen + TagLen
        && BitConverter.ToUInt32(bytes.Slice(0, 4)) == Magic;

    /// <summary>Program-bound product key: every ShouTech
    /// installation derives the same key, so a container opens on
    /// any device with the program (owner 2026-12-23), while
    /// remaining unreadable outside ShouTech.</summary>
    public static byte[] ProgramKey() =>
        SHA256.HashData(Encoding.UTF8.GetBytes("ShouTech-Data-Exchange-Key-v1"));

    public static byte[] Encrypt(ReadOnlySpan<byte> plain, byte kind, byte[]? key = null)
    {
        var nonce = RandomNumberGenerator.GetBytes(NonceLen);
        var tag = new byte[TagLen];
        var cipher = new byte[plain.Length];
        var header = BuildHeader(kind, nonce);
        using (var aes = new AesGcm(key ?? ProgramKey(), TagLen))
            aes.Encrypt(nonce, plain, cipher, tag, header);
        var output = new byte[HeaderLen + TagLen + cipher.Length];
        Buffer.BlockCopy(header, 0, output, 0, HeaderLen);
        Buffer.BlockCopy(tag, 0, output, HeaderLen, TagLen);
        Buffer.BlockCopy(cipher, 0, output, HeaderLen + TagLen, cipher.Length);
        return output;
    }

    /// <summary>Decrypts a container. Throws
    /// <see cref="StContException"/> on any tampering, wrong kind
    /// or wrong key.</summary>
    public static byte[] Decrypt(ReadOnlySpan<byte> container, byte expectedKind, byte[]? key = null)
    {
        if (container.Length < HeaderLen + TagLen)
            throw new StContException("Container is too small to be valid.");
        if (BitConverter.ToUInt32(container.Slice(0, 4)) != Magic)
            throw new StContException("Container magic mismatch.");
        if (container[4] != FormatVersion)
            throw new StContException($"Unsupported container version {container[4]}.");
        if (container[5] != expectedKind)
            throw new StContException("Container kind mismatch.");

        var header = container.Slice(0, HeaderLen).ToArray();
        var nonce = container.Slice(6, NonceLen).ToArray();
        var tag = container.Slice(HeaderLen, TagLen).ToArray();
        var cipher = container.Slice(HeaderLen + TagLen).ToArray();
        var plain = new byte[cipher.Length];
        try
        {
            using var aes = new AesGcm(key ?? ProgramKey(), TagLen);
            aes.Decrypt(nonce, cipher, tag, plain, header);
            return plain;
        }
        catch (CryptographicException ex)
        {
            throw new StContException("Container integrity check failed.", ex);
        }
    }

    private static byte[] BuildHeader(byte kind, byte[] nonce)
    {
        var header = new byte[HeaderLen];
        BitConverter.TryWriteBytes(header.AsSpan(0, 4), Magic);
        header[4] = FormatVersion;
        header[5] = kind;
        Buffer.BlockCopy(nonce, 0, header, 6, NonceLen);
        return header;
    }
}
