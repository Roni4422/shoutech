using System;
using System.IO;
using System.Linq;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

public sealed class FldLblT
{
    [Theory]
    [InlineData("Name", "en", "Name:")]
    [InlineData("Name:", "en", "Name:")]
    [InlineData("Name::  ", "en", "Name:")]
    [InlineData("Nom", "fr", "Nom :")]
    [InlineData("Nom :", "fr", "Nom :")]
    [InlineData("Ad", "tr", "Ad:")]
    [InlineData("Unit 1", "en", "Unit 1:")]
    public void Field_labels_receive_one_language_aware_colon(
        string text, string language, string expected)
    {
        Assert.Equal(expected, FldLbl.WithColon(text, language));
        Assert.Equal(expected, FldLbl.WithColon(expected, language));
    }

    [Theory]
    [InlineData("Are you sure?")]
    [InlineData("Saved successfully.")]
    [InlineData("Total: 1,250.00")]
    [InlineData("Ratio 1:2")]
    [InlineData("")]
    [InlineData(null)]
    public void Prompts_statuses_and_values_are_not_rewritten(string? text)
    {
        Assert.False(FldLbl.IsFieldLabelText(text));
        Assert.Equal(text ?? string.Empty, FldLbl.WithColon(text, "en"));
    }

    [Fact]
    public void BaseWindowAppliesLabelContractAfterLocalizationAndOnTabSwitch()
    {
        var root = FindRepoRoot();
        var baseWindow = File.ReadAllText(
            Path.Combine(root, "app", "Views", "BaseWin.cs"));

        Assert.Contains("ApplyFieldLabelContract();", baseWindow);
        Assert.Contains("FldLbl.WithColon", baseWindow);
        Assert.Contains("HookTabLabelRefresh();", baseWindow);
        Assert.Contains("tabs.SelectionChanged", baseWindow);
        Assert.Contains("FlowDirection == FlowDirection.RightToLeft", baseWindow);
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null &&
               !File.Exists(Path.Combine(directory.FullName, "ShouTech.ERP.csproj")))
            directory = directory.Parent;

        Assert.NotNull(directory);
        return directory!.FullName;
    }
}
