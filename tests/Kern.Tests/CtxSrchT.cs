using System;
using System.IO;
using ShouTech.App.Views;
using Xunit;

namespace Kern.Tests;

/// <summary>Contextual-search (F9) guards: the central classifier
/// designates customer/supplier/party/material/account/warehouse/
/// sales-rep/cost-center/currency/employee fields and schedule
/// cells in every window, BaseWin auto-wires them on load and on
/// cell edit, and F9 is never swallowed before the focused field's
/// own handler runs.</summary>
public sealed class CtxSrchT
{
    [Theory]
    [InlineData("Assets.AcquisitionAccount", "Account", "Code")]
    [InlineData("CustCard.AccountLink", "Account", "Code")]
    [InlineData("GroupPromotions.Customer", "Customer", "Code")]
    [InlineData("Invoice.SupplierCode", "Supplier", "Code")]
    [InlineData("Invoice.SupplierName", "Supplier", "Name")]
    [InlineData("Delivery.PartyCode", "Party", "Code")]
    [InlineData("Comm.PartyId", "Party", "Id")]
    [InlineData("Comm.MaterialId", "Material", "Id")]
    [InlineData("GroupPromotions.GiftMaterial", "Material", "Code")]
    [InlineData("MfgOrder.SourceWarehouse", "Warehouse", "Code")]
    [InlineData("Invoice.CostCenter", "CostCenter", "Code")]
    [InlineData("Vouchers.Currency", "Currency", "Code")]
    [InlineData("MfgOps.Employee", "Employee", "Name")]
    [InlineData("Projects.Customer", "Customer", "Name")]
    [InlineData("Projects.CustomerId", "Customer", "Id")]
    [InlineData("Options.DefaultWarehouse", "Warehouse", "Name")]
    [InlineData("Options.DefaultSalesRep", "SalesRep", "Name")]
    [InlineData("Comm.Col.Rep", "SalesRep", "Code")]
    // Schedule-cell binding paths and XAML names designate too.
    [InlineData("AccountCode", "Account", "Code")]
    [InlineData("MaterialCode", "Material", "Code")]
    [InlineData("WarehouseName", "Warehouse", "Name")]
    [InlineData("TxtSupplierCode", "Supplier", "Code")]
    [InlineData("CmbDefaultWarehouse", "Warehouse", "Code")]
    public void ClassifierDesignatesLookupFields(string signal, string kind, string value)
    {
        var field = ContextualFieldClassifier.Classify(signal, "SomeWin");
        Assert.NotNull(field);
        Assert.Equal(kind, field.Value.Kind.ToString());
        Assert.Equal(value, field.Value.Value.ToString());
    }

    [Theory]
    [InlineData("Vouchers.PartyKind")]
    [InlineData("Comm.Col.CustomerScope")]
    [InlineData("PosTerm.CustomerGroup")]
    [InlineData("BankCard.AccountNo")]
    [InlineData("Hr.BankName")]
    [InlineData("Hr.BankAccount")]
    [InlineData("Crm.ConvertedParty")]
    [InlineData("Invoice.Col.Description")]
    [InlineData("Common.Search")]
    [InlineData("")]
    [InlineData(null)]
    public void ClassifierLeavesFreeTextFieldsAlone(string? signal)
        => Assert.Null(ContextualFieldClassifier.Classify(signal, "SomeWin"));

    [Fact]
    public void ClassifierKnowsWindowSpecificStoredValues()
    {
        // Order header warehouse stores a name; manufacturing stores a code.
        Assert.Equal("Name",
            ContextualFieldClassifier.Classify("Invoice.Warehouse", "OrdWin")?.Value.ToString());
        Assert.Equal("Code",
            ContextualFieldClassifier.Classify("Invoice.Warehouse", "MfgWin")?.Value.ToString());
        // The employee card's own code is its identity, not a lookup.
        Assert.Null(ContextualFieldClassifier.Classify("Hr.EmployeeCode", "HrEmployeeWin"));
        Assert.Equal("Employee",
            ContextualFieldClassifier.Classify("EmployeeCode", "HrPayrollWin")?.Kind.ToString());
    }

    [Fact]
    public void BaseWinAutoWiresEveryWindowAndGridCell()
    {
        var root = FindRepoRoot();
        var baseWin = File.ReadAllText(Path.Combine(root, "app", "Views", "BaseWin.cs"));
        // Every window on load, every schedule cell on edit.
        Assert.Contains("ContextualSearchAutoWire.AttachWindow(this)", baseWin);
        Assert.Contains("ContextualSearchAutoWire.AttachGridCell(this, (DataGrid)sender!, e)", baseWin);
        Assert.Contains("grid.PreparingCellForEdit += OnGridPreparingCellForEdit", baseWin);
        // F9 routing: registered lookup wins in the tunnel, the
        // field's own handler runs next, Information only on bubble.
        Assert.Contains("ContextualSearchRegistry.TryOpen", baseWin);
        Assert.Contains("KeyDown += OnInfoKeyDown", baseWin);
        Assert.Contains("e.Handled", baseWin);

        var suggest = File.ReadAllText(Path.Combine(root, "app", "Views", "LookupSuggest.cs"));
        // Already-wired fields are never double-wired, read-only and
        // serial-search fields are left alone, picker surfaces do
        // not recurse.
        Assert.Contains("ContextualSearchRegistry.IsRegistered(field)", suggest);
        Assert.Contains("TextBox { IsReadOnly: true }", suggest);
        Assert.Contains("\"SerialSearch\"", suggest);
        Assert.Contains("ExcludedWindows", suggest);
        // Unique match auto-places; none/multiple opens the search
        // window (LookupSuggest commit contract).
        Assert.Contains("CommitContextualAsync", suggest);
        Assert.Contains("OpenContextualSearch(query)", suggest);
    }

    [Fact]
    public void OwnPickerFieldsRegisterTheirF9()
    {
        var root = FindRepoRoot();
        // Fields whose own pick fills more than the field itself
        // register that pick as their F9, so central auto-wire
        // leaves them to it instead of applying a bare code.
        foreach (var file in new[] { "RptBase.cs", "BarWin.cs", "PurRqW.cs" })
        {
            var text = File.ReadAllText(Path.Combine(root, "app", "Views", file));
            Assert.Contains("ContextualSearchRegistry.Register(", text);
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
