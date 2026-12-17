using System;
using System.Collections.Generic;
using System.IO;
using ShouTech.App.Views;
using Xunit;

namespace Kern.Tests;

/// <summary>Entry-table row-fill guards (owner rule 2026-12-17):
/// the first column is name-search and choosing a record fills the
/// remaining visible columns from the database. Covers the central
/// engine semantics (changed record refills, same record preserves
/// manual edits, hidden columns stay untouched, identity always
/// fills), the classifier designations for the named windows, and
/// source guards that the named windows use the central fill /
/// their own description search instead of a bare cell write.</summary>
public sealed class RowFillT
{
    private sealed class Line
    {
        public long? MaterialId { get; set; }
        public string MaterialCode { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string Unit { get; set; } = string.Empty;
        public string Warehouse { get; set; } = string.Empty;
        public decimal Qty { get; set; } = 1m;
        public decimal UnitPrice { get; set; }
        public string StandardCostText { get; private set; } = string.Empty;
        public decimal StandardUnitCost { get; set; }
    }

    private static RowFillData Material(
        long id = 7, string code = "MAT-7", string name = "Lenovo C230")
        => new(CtxKind.Material, code, name, id,
            Unit: "PCS", Warehouse: "WH1", Price: 250m, Cost: 180m,
            StandardCost: 175m, PurchaseUnit: "BOX", PurchasePrice: 190m,
            TaxRate: 15m, TaxCode: "VAT15");

    private static readonly string[] Visible =
    {
        "MaterialCode", "Description", "Unit", "Warehouse", "Qty",
        "UnitPrice", "StandardCostText"
    };

    [Fact]
    public void FirstChoiceFillsVisibleColumnsAndIdentity()
    {
        var line = new Line();
        var written = RowFill.Apply(
            line, Visible, Material(), (string.Empty, null));

        Assert.Equal(7, line.MaterialId);
        Assert.Equal("MAT-7", line.MaterialCode);
        Assert.Equal("Lenovo C230", line.Description);
        Assert.Equal("PCS", line.Unit);
        Assert.Equal("WH1", line.Warehouse);
        Assert.Equal(250m, line.UnitPrice);
        // Read-only display column fills through its value property.
        Assert.Equal(175m, line.StandardUnitCost);
        Assert.Equal(1m, line.Qty);
        Assert.Contains("Description", written);
        Assert.Contains("MaterialId", written);
    }

    [Fact]
    public void ChangedMaterialRefillsStaleCells()
    {
        var line = new Line
        {
            MaterialId = 3, MaterialCode = "MAT-3",
            Description = "Old material", Unit = "KG",
            Warehouse = "WH9", UnitPrice = 99m, Qty = 4m
        };
        RowFill.Apply(line, Visible, Material(), ("MAT-3", 3));

        Assert.Equal(7, line.MaterialId);
        Assert.Equal("Lenovo C230", line.Description);
        Assert.Equal("PCS", line.Unit);
        Assert.Equal("WH1", line.Warehouse);
        Assert.Equal(250m, line.UnitPrice);
        Assert.Equal(4m, line.Qty);
    }

    [Fact]
    public void SameMaterialPreservesManualEdits()
    {
        var line = new Line
        {
            MaterialId = 7, MaterialCode = "MAT-7",
            Description = "Custom description", Unit = "BOX",
            Warehouse = "WH2", UnitPrice = 200m
        };
        RowFill.Apply(line, Visible, Material(), ("MAT-7", 7));

        Assert.Equal("Custom description", line.Description);
        Assert.Equal("BOX", line.Unit);
        Assert.Equal("WH2", line.Warehouse);
        Assert.Equal(200m, line.UnitPrice);
    }

    [Fact]
    public void HiddenColumnsStayUntouched()
    {
        var line = new Line { UnitPrice = 0m, Warehouse = string.Empty };
        RowFill.Apply(
            line, new[] { "MaterialCode", "Description" },
            Material(), (string.Empty, null));

        Assert.Equal("MAT-7", line.MaterialCode);
        Assert.Equal(string.Empty, line.Warehouse);
        Assert.Equal(0m, line.UnitPrice);
        // Identity fills even when its column is hidden: saves key on it.
        Assert.Equal(7, line.MaterialId);
    }

    [Fact]
    public void PurchaseSideFillsPurchaseUnitAndLastPurchasePrice()
    {
        var line = new Line();
        RowFill.Apply(
            line, Visible, Material(), (string.Empty, null),
            purchaseSide: true);

        Assert.Equal("BOX", line.Unit);
        Assert.Equal(190m, line.UnitPrice);
    }

    [Fact]
    public void AccountAndWorkCenterFillNameCells()
    {
        var journal = new JournalLine();
        RowFill.Apply(
            journal, new[] { "AccountName", "AccountCode", "CostCenter" },
            new RowFillData(CtxKind.Account, "1101", "Cash", CostCenter: "CC1"),
            (string.Empty, null));
        Assert.Equal("1101", journal.AccountCode);
        Assert.Equal("Cash", journal.AccountName);
        Assert.Equal("CC1", journal.CostCenter);

        var step = new RoutingStep();
        RowFill.Apply(
            step, new[] { "WorkCenterCode", "WorkCenterName", "OperationName" },
            new RowFillData(CtxKind.WorkCenter, "WC1", "Cutting", HourlyRate: 40m),
            (string.Empty, null));
        Assert.Equal("WC1", step.WorkCenterCode);
        Assert.Equal("Cutting", step.WorkCenterName);
        // The operation description is the user's, never overwritten
        // with the work-center name.
        Assert.Equal(string.Empty, step.OperationName);
    }

    private sealed class JournalLine
    {
        public string AccountCode { get; set; } = string.Empty;
        public string AccountName { get; set; } = string.Empty;
        public string CostCenter { get; set; } = string.Empty;
    }

    private sealed class RoutingStep
    {
        public string WorkCenterCode { get; set; } = string.Empty;
        public string WorkCenterName { get; set; } = string.Empty;
        public string OperationName { get; set; } = string.Empty;
    }

    [Theory]
    // Named row-fill gaps: BOM component/work-centre, manufacturing
    // name cell, RMA/contract description, account name cell.
    [InlineData("ComponentCode", "BomWin", "Material", "Code")]
    [InlineData("ComponentName", "BomWin", "Material", "Name")]
    [InlineData("WorkCenterCode", "BomWin", "WorkCenter", "Code")]
    [InlineData("WorkCenterName", "BomWin", "WorkCenter", "Name")]
    [InlineData("ItemName", "MfgWin", "Material", "Name")]
    [InlineData("ItemCode", "MfgWin", "Material", "Code")]
    [InlineData("Description", "RmaWin", "Material", "Name")]
    [InlineData("Description", "ContractWin", "Material", "Name")]
    [InlineData("MaterialCode", "ContractWin", "Material", "Code")]
    [InlineData("AccountName", "CshWin", "Account", "Name")]
    public void ClassifierDesignatesRowFillCells(
        string signal, string window, string kind, string value)
    {
        var field = ContextualFieldClassifier.Classify(signal, window);
        Assert.NotNull(field);
        Assert.Equal(kind, field.Value.Kind.ToString());
        Assert.Equal(value, field.Value.Value.ToString());
    }

    [Theory]
    // Payroll components are not materials; description stays free
    // text outside the designated entry tables.
    [InlineData("ComponentCode", "HrPayrollWin")]
    [InlineData("ComponentName", "HrStructureWin")]
    [InlineData("Description", "JrnWin")]
    [InlineData("Description", "OrdWin")]
    public void ClassifierKeepsLookalikesUndesignated(string signal, string window)
        => Assert.Null(ContextualFieldClassifier.Classify(signal, window));

    [Fact]
    public void SiblingStemsGroupTriosNotRoles()
    {
        Assert.Equal("Party", ContextualFieldClassifier.StemFor("Contract.PartyId"));
        Assert.Equal("Party", ContextualFieldClassifier.StemFor("Contract.PartyCode"));
        Assert.Equal("Party", ContextualFieldClassifier.StemFor("Contract.Col.Party"));
        Assert.Equal("Customer", ContextualFieldClassifier.StemFor("TxtCustomerName"));
        Assert.NotEqual(
            ContextualFieldClassifier.StemFor("MfgOrder.SourceWarehouse"),
            ContextualFieldClassifier.StemFor("MfgOrder.TargetWarehouse"));
    }

    [Fact]
    public void CentralWireFillsRowsAndResolvesTypedText()
    {
        var root = FindRepoRoot();
        var suggest = File.ReadAllText(
            Path.Combine(root, "app", "Views", "LookupSuggest.cs"));
        // Selection fills the row; typed commit resolves exact/unique.
        Assert.Contains("RowFill.Apply(item, VisiblePaths(grid), data, previous,", suggest);
        Assert.Contains("OnTypedCellEditEnding", suggest);
        Assert.Contains("ResolveTyped(snapshot.Ctx, typed)", suggest);
        Assert.Contains("FillSiblings(designated, field, data)", suggest);
        // Full record, not the suggestion projection.
        Assert.Contains("LoadById(id, includeChildren: false)", suggest);
    }

    [Fact]
    public void NamedWindowsUseEntryTableSearch()
    {
        var root = FindRepoRoot();
        string Read(string file) => File.ReadAllText(
            Path.Combine(root, "app", "Views", file));

        // Order/requisition description cells have their own search.
        Assert.Contains("ResolveMaterialByDescription", Read("OrdWin.cs"));
        Assert.Contains("ResolveMaterialByDescription", Read("PurRqW.cs"));
        // Contract lines are an entry grid, not a CSV text box.
        var contract = Read("ContractWin.cs");
        Assert.Contains("nameof(ContractLineVm.MaterialCode)", contract);
        Assert.DoesNotContain("ParseLines", contract);
        // Budget account/dimension are editable name-search fields.
        var budget = Read("BudgetWin.cs");
        Assert.Contains("_lineAccount = new() { IsEditable = true }", budget);
        Assert.Contains("ResolveDimensionChoice", budget);
        // Warranty part choice fills the warehouse; ambiguous typed
        // text never takes the first match.
        var warranty = Read("WarrantyWin.cs");
        Assert.Contains("FillPartWarehouse", warranty);
        Assert.Contains("matches.Count == 1", warranty);
        // BOM routing shows the filled work-center name.
        Assert.Contains("nameof(BomOpVm.WorkCenterName)", Read("BomWin.cs"));
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
