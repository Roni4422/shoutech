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
    public void ItmGrpPromoRepository_UsesProviderCorrectSoftDeletePredicate()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var source = File.ReadAllText(Path.Combine(
            dir!.FullName, "app", "SvcApp", "GroupPromotionRepo.cs"));

        Assert.Contains(
            "DatabaseRuntime.IsPostgreSql() ? \"is_deleted = FALSE\" : \"COALESCE(is_deleted, 0) = 0\"",
            source);
    }

    [Fact]
    public void GroupPromotion_UsesExclusiveEndTimestamp()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var source = File.ReadAllText(Path.Combine(
            dir!.FullName, "src", "Infra", "SalesPricing.cs"));

        Assert.Contains("TrustedTimeService.Shared.TryGetUtcNow", source);
        Assert.Contains("DateTime.MaxValue.ToString", source);
        Assert.Contains("r.valid_from <= @promotionNow", source);
        Assert.Contains("r.valid_to > @promotionNow", source);
        Assert.DoesNotContain("r.valid_to >= @promotionNow", source);
    }

    [Fact]
    public void GroupPromotion_RequiresDateAndTimeForBothBoundaries()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var source = File.ReadAllText(Path.Combine(
            dir!.FullName, "app", "SvcApp", "GroupPromotionRepo.cs"));

        Assert.Contains("yyyy-MM-dd'T'HH:mm:ss", source);
        Assert.Contains("A promotion requires valid start and end date-times", source);
    }

    [Fact]
    public void GroupPromotion_UsesProviderCorrectBooleanPredicates()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var pricing = File.ReadAllText(Path.Combine(dir!.FullName, "src", "Infra", "SalesPricing.cs"));
        var repository = File.ReadAllText(Path.Combine(dir.FullName, "app", "SvcApp", "GroupPromotionRepo.cs"));
        var membership = File.ReadAllText(Path.Combine(dir.FullName, "app", "SvcApp", "MatGroupRepo.cs"));

        Assert.Contains("isPg ? \"mg.is_deleted = FALSE\" : \"COALESCE(mg.is_deleted, 0) = 0\"", pricing);
        Assert.Contains("DatabaseRuntime.IsPostgreSql() ? \"is_deleted = FALSE\" : \"COALESCE(is_deleted, 0) = 0\"", repository);
        Assert.Contains("DatabaseRuntime.IsPostgreSql() ? \"is_deleted = FALSE\" : \"COALESCE(is_deleted, 0) = 0\"", membership);
    }

    [Fact]
    public void MaterialGroupWindow_ContainsPromotionEditorAndDoesNotOpenSeparatePopup()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var xaml = File.ReadAllText(Path.Combine(dir!.FullName, "app", "Views", "MtGrW.xaml"));
        var code = File.ReadAllText(Path.Combine(dir.FullName, "app", "Views", "MtGrW.xaml.cs"));

        Assert.Contains("x:Name=\"GrpPromotion\"", xaml);
        Assert.Contains("x:Name=\"DpOfferFrom\"", xaml);
        Assert.Contains("x:Name=\"DpOfferTo\"", xaml);
        Assert.DoesNotContain("x:Name=\"BtnPromotions\"", xaml);
        Assert.Contains("SavePromotion(groupId)", code);
        Assert.Contains("LoadPromotionEditor(groupId)", code);
    }

    [Fact]
    public void PosCheckout_RepricesCartImmediatelyBeforePromotionDiscountGate()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var source = File.ReadAllText(Path.Combine(
            dir!.FullName, "app", "Views", "PosWin.cs"));
        var checkout = source.IndexOf("private async void Checkout()", StringComparison.Ordinal);
        Assert.True(checkout >= 0);
        var reprice = source.IndexOf("RepriceCart();", checkout, StringComparison.Ordinal);
        var gate = source.IndexOf("DiscountGateAsync()", checkout, StringComparison.Ordinal);
        Assert.True(reprice > checkout && gate > reprice);
    }

}
