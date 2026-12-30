using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Vendor daily-backup envelope (stage 5, owner 2026-12-30): plain
/// ZIP container with no password, inner backup AES-256-GCM under a
/// per-copy data key wrapped to the vendor company public key,
/// retention of exactly two copies per company folder, strict
/// customer isolation. Test keys are generated here only; no real
/// vendor key exists in the repository.
/// </summary>
public sealed class VndBkpT
{
    private static VndBkpMeta Meta(string code = "C001") => new(
        code, "Acme Trading", "owner@acme.example",
        "pkg-" + code, "2026-12-30T00:00:00Z");

    [Fact]
    public void RoundTrip_PlainZipOpens_InnerIsEncrypted_TamperAndWrongKeyRefused()
    {
        using var vendor = RSA.Create(3072);
        using var sender = RSA.Create(3072);
        var plain = Encoding.UTF8.GetBytes(
            "STEI-PACKAGE-BYTES-with-company-data-0123456789");
        var zip = VndBkp.Seal(plain, Meta(),
            vendor.ExportSubjectPublicKeyInfoPem(), sender);

        // Outer ZIP opens with no password; entries are extractable,
        // but the inner backup is ciphertext, not the package.
        using (var archive = new ZipArchive(new MemoryStream(zip),
                   ZipArchiveMode.Read))
        {
            Assert.NotNull(archive.GetEntry(VndBkp.ManifestEntry));
            var inner = archive.GetEntry(VndBkp.InnerEntry);
            Assert.NotNull(inner);
            using var stream = inner!.Open();
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            Assert.DoesNotContain("STEI-PACKAGE-BYTES",
                Encoding.UTF8.GetString(copy.ToArray()));
        }

        var (meta, opened) = VndBkp.Open(zip, vendor);
        Assert.Equal(Meta(), meta);
        Assert.Equal(plain, opened);
        Assert.Equal(
            Convert.ToHexString(SHA256.HashData(plain)),
            Convert.ToHexString(SHA256.HashData(opened)));

        // One tampered byte anywhere in the inner file is refused.
        var (manifest, innerBytes) = VndBkp.Inspect(zip);
        innerBytes[^1] ^= 0xFF;
        var tampered = Rezip(manifest, innerBytes);
        Assert.Throws<CryptographicException>(() => VndBkp.Open(tampered, vendor));

        // The wrong private key cannot unwrap the data key.
        using var stranger = RSA.Create(3072);
        Assert.ThrowsAny<CryptographicException>(() => VndBkp.Open(zip, stranger));
    }

    [Fact]
    public void Seal_RefusesWithoutVendorPublicKey()
    {
        Assert.Throws<InvalidOperationException>(() =>
            VndBkp.Seal(new byte[] { 1, 2, 3 }, Meta(), null));
        Assert.Throws<InvalidOperationException>(() =>
            VndBkp.Seal(new byte[] { 1, 2, 3 }, Meta(), "  "));
        Assert.Equal(2, VndBkp.RetentionCopies);
    }

    [Fact]
    public void StoreSim_KeepsTwoCopies_DeletesOldest_IsolatesCustomers()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "vndbkp-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new VndBkpStoreSim(root);
            store.Put("Acme Trading", "owner@acme.example", "pkg-1",
                new byte[] { 1 });
            store.Put("Acme Trading", "owner@acme.example", "pkg-2",
                new byte[] { 2 });
            // Idempotent re-delivery never duplicates or evicts.
            store.Put("Acme Trading", "owner@acme.example", "pkg-2",
                new byte[] { 2 });
            Assert.Equal(2, store.List("Acme Trading",
                "owner@acme.example").Count);
            store.Put("Acme Trading", "owner@acme.example", "pkg-3",
                new byte[] { 3 });
            var copies = store.List("Acme Trading", "owner@acme.example");
            Assert.Equal(2, copies.Count);
            Assert.DoesNotContain("pkg-1.zip", copies);

            // A second customer is fully isolated in its own folder.
            store.Put("Beta Co", "boss@beta.example", "pkg-1",
                new byte[] { 9 });
            Assert.Single(store.List("Beta Co", "boss@beta.example"));
            Assert.Equal(2, store.List("Acme Trading",
                "owner@acme.example").Count);
            Assert.Equal("Acme-Trading__owner@acme.example",
                VndBkp.FolderName("Acme Trading", "owner@acme.example"));
        }
        finally
        {
            try { Directory.Delete(root, true); }
            catch (Exception ex) { Console.WriteLine(ex.Message); }
        }
    }

    private static byte[] Rezip(VndBkpManifest manifest, byte[] inner)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create,
                   leaveOpen: true))
        {
            var m = zip.CreateEntry(VndBkp.ManifestEntry);
            using (var s = m.Open())
            {
                var json = System.Text.Json.JsonSerializer
                    .SerializeToUtf8Bytes(manifest);
                s.Write(json, 0, json.Length);
            }
            var e = zip.CreateEntry(VndBkp.InnerEntry);
            using var stream = e.Open();
            stream.Write(inner, 0, inner.Length);
        }
        return output.ToArray();
    }
}
