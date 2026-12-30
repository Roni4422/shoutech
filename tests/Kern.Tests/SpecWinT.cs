using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Item specifications window guards (Man 2026-12-25): both ribbon
/// entries open the dedicated all-items specs window (never the generic
/// definition grid with a raw item_id), the window carries the standard
/// specification fields plus free spec rows, bulk save is one
/// transaction, and specification values are type-validated.
/// </summary>
public sealed class SpecWinT
{
    private static string Read(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray()));
    }

    [Fact]
    public void BothEntriesOpenDedicatedSpecsWindow()
    {
        var nav = Read("app", "SvcApp", "RibbonNav.cs");
        Assert.Contains("case \"Inventory.EditItemSpecs\": Show(new SpecWin(), owner)", nav);
        Assert.Contains("case \"OtherTools.ItemSpecs\": Show(new SpecWin(), owner)", nav);
        Assert.DoesNotContain("ShowDef(DefSets.ItemSpecs", nav);
    }

    [Fact]
    public void WindowHasAllItemsSearchBulkAndSpecFields()
    {
        var win = Read("app", "Views", "SpecWin.cs");
        Assert.Contains("MatRepo.LoadAll()", win);          // all items table
        Assert.Contains("InsertByName", win);               // type name + Enter inserts
        Assert.Contains("Checked", win);                    // one or many items
        Assert.Contains("replaceAttrs: selected.Count == 1", win);
        foreach (var field in new[] { "brand", "model", "color", "size_spec", "grade",
                     "origin_country", "manufacturer", "weight_net", "length",
                     "volume", "warranty_months", "description", "spec_sheet" })
            Assert.Contains($"\"{field}\"", win);
        foreach (var column in new[] { "Group", "Key", "Value", "Unit", "ValueType", "IsRequired", "AllowedValues" })
            Assert.Contains(column, win);
    }

    [Fact]
    public void ValidateAttrs_TypesRequiredAndDuplicates()
    {
        Assert.Null(MatRepo.ValidateAttrs(new List<MatAttrRow>
        {
            new() { Key = "Voltage", Value = "220", ValueType = "Number", Unit = "V", IsRequired = true },
            new() { Key = "Finish", Value = "Matte", ValueType = "List", AllowedValues = "Matte, Gloss" }
        }));
        Assert.StartsWith("BadValue", MatRepo.ValidateAttrs(new List<MatAttrRow>
            { new() { Key = "Voltage", Value = "abc", ValueType = "Number" } }));
        Assert.StartsWith("ValueRequired", MatRepo.ValidateAttrs(new List<MatAttrRow>
            { new() { Key = "Voltage", Value = "", IsRequired = true } }));
        Assert.StartsWith("DuplicateKey", MatRepo.ValidateAttrs(new List<MatAttrRow>
            { new() { Key = "A" }, new() { Key = "a" } }));
        Assert.StartsWith("BadValue", MatRepo.ValidateAttrs(new List<MatAttrRow>
            { new() { Key = "Finish", Value = "Satin", ValueType = "List", AllowedValues = "Matte, Gloss" } }));
    }

    [Fact]
    public void Migration207_AddsSpecFieldColumnsBothProviders()
    {
        Assert.Contains("207_item_spec_fields.sql", Read("dba", "mig", "sqlite", "inv.sql"));
        Assert.Contains("207_item_spec_fields.sql", Read("dba", "mig", "postgresql", "inv.sql"));
        Assert.Contains("attr_unit", Read("dba", "mig", "sqlite", "inv.sql"));
        Assert.Contains("allowed_values", Read("dba", "mig", "postgresql", "inv.sql"));
    }
}
