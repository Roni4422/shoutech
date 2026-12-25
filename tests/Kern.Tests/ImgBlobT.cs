using System;
using System.IO;
using Xunit;

namespace Kern.Tests;

/// <summary>Item/class picture guards (Man 2026-12-25): clicking
/// the picture place opens the file picker, a Delete Image button
/// sits under the picture, and the picture is stored IN the
/// database as item data (blob, migration 205, both providers),
/// not only as a path on one device. Export carries it as base64
/// and import stores it back as the blob.</summary>
public sealed class ImgBlobT
{
    [Fact]
    public void MatCardPictureClicksDeletesAndPersistsBlob()
    {
        var xaml = Read("app", "Views", "MatCard.xaml");
        Assert.Contains("MouseLeftButtonUp=\"BrowseImage_Click\"", xaml);
        Assert.Contains("x:Name=\"BtnClearImage\"", xaml);
        Assert.Contains("MatCard.ClearImage", xaml);
        var code = Read("app", "Views", "MatCard.xaml.cs");
        Assert.Contains("_pendingImageData = bytes;", code);
        Assert.Contains("m.ImageData = _pendingImageData;", code);
        Assert.Contains("LoadImageBytes(_pendingImageData)", code);
    }

    [Fact]
    public void ClassPicturePersistsBlobToo()
    {
        var code = Read("app", "Views", "ClsWin.xaml.cs");
        Assert.Contains("ImageData = AbsorbLegacyImage()", code);
        Assert.Contains("_current.ImageData = AbsorbLegacyImage();", code);
        var xaml = Read("app", "Views", "ClsWin.xaml");
        Assert.Contains("MouseLeftButtonUp=\"PickImage_Click\"", xaml);
        Assert.Contains("x:Name=\"BtnClearImage\"", xaml);
    }

    [Fact]
    public void Migration205AddsBlobBothProvidersAndRepoBindsIt()
    {
        var sqlite = Read("dba", "mig", "sqlite", "inv.sql");
        var pg = Read("dba", "mig", "postgresql", "inv.sql");
        Assert.Contains("205_item_image_blob.sql", sqlite);
        Assert.Contains("205_item_image_blob.sql", pg);
        Assert.Contains("ALTER TABLE items ADD COLUMN image_data BLOB;", sqlite);
        Assert.Contains("ALTER TABLE item_groups ADD COLUMN image_data BLOB;", sqlite);
        Assert.Contains("image_data BYTEA", pg);
        var repo = Read("app", "SvcApp", "Inventory.cs");
        Assert.Contains("image_data=$image_data", repo);
        Assert.Contains("image_data = $imgd", repo);
        Assert.Contains("m.ImageData = r.IsDBNull(162)", repo);
    }

    [Fact]
    public void ExportImportCarriesPictureAsBase64()
    {
        var code = Read("app", "SvcApp", "DtExS.cs");
        Assert.Contains("\"image_data\", \"image_mime\"", code);
        Assert.Contains("Convert.ToBase64String(blob)", code);
        Assert.Contains("Convert.FromBase64String(imageText.Trim())", code);
    }

    private static string Read(params string[] parts)
        => File.ReadAllText(Path.Combine(FindRepoRoot(), Path.Combine(parts)));

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null
            && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        return dir?.FullName
            ?? throw new InvalidOperationException("repo root not found");
    }
}
