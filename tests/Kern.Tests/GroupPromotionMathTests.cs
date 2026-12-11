using System;
using System.IO;
using ShouTech.Domain.Entities;
using Xunit;

namespace Kern.Tests;

public sealed class GroupPromotionMathTests
{
    [Theory]
    [InlineData(0, 5, 1, 0)]
    [InlineData(4, 5, 1, 0)]
    [InlineData(5, 5, 1, 1)]
    [InlineData(9, 5, 1, 1)]
    [InlineData(10, 5, 1, 2)]
    [InlineData(12, 5, 1, 2)]
    [InlineData(20, 10, 2, 4)]
    public void GiftQuantity_UsesCompleteThresholdMultiples(
        int qualifyingQuantity, int minimumQuantity, int giftQuantity, int expected)
    {
        Assert.Equal((decimal)expected,
            GroupPromotionMath.GiftQuantity(qualifyingQuantity, minimumQuantity, giftQuantity));
    }

    [Fact]
    public void GiftQuantity_WithNoMinimum_GrantsOneConfiguredGiftQuantity()
    {
        Assert.Equal(2m, GroupPromotionMath.GiftQuantity(100m, 0m, 2m));
    }

    [Theory]
    [InlineData("Bonus item (Bonus)", true)]
    [InlineData("Gift item (Promotion: Summer Offer)", true)]
    [InlineData("Regular material", false)]
    [InlineData("", false)]
    public void IsGeneratedGiftDescription_RecognizesPersistedGiftMarkers(string description, bool expected)
    {
        Assert.Equal(expected, GroupPromotionMath.IsGeneratedGiftDescription(description));
    }

    [Fact]
    public void GiftQuantity_RejectsNegativeRuleValues()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            GroupPromotionMath.GiftQuantity(5m, -1m, 1m));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            GroupPromotionMath.GiftQuantity(5m, 1m, -1m));
    }
    [Fact]
    public void GroupPromotionRepository_UsesIntegerSoftDeleteFlagForMaterialGroups()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var source = File.ReadAllText(Path.Combine(
            dir!.FullName, "app", "SvcApp", "GroupPromotionRepo.cs"));

        // material_groups.is_deleted is INTEGER in both provider schemas.
        Assert.Contains(
            "const string groupNotDeleted = \"COALESCE(is_deleted, 0) = 0\";",
            source);
        Assert.DoesNotContain(
            "var groupNotDeleted = DatabaseRuntime.IsPostgreSql() ? \"is_deleted = FALSE\"",
            source);
    }

}
