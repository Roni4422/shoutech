using System;
using System.IO;
using Xunit;

namespace Kern.Tests;

/// <summary>itemsGroup two-column window + central group-policy
/// consumer guards. The WPF window cannot run on this host, so the
/// layout contract and the central invocation points that every
/// consumer (sales invoice, POS, sales order, purchase line,
/// material card, reports) must go through are pinned at source
/// level, in the FamT style.</summary>
public sealed class GrpColT
{
    private static string Read(params string[] parts)
        => File.ReadAllText(Path.Combine(FindRepoRoot(), Path.Combine(parts)))
            .Replace("\r\n", "\n");

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    [Fact]
    public void FieldsColumnAtReadingStartMaterialsBesideIt()
    {
        var xaml = Read("app", "Views", "MtGrW.xaml");
        // Column 0 = reading start (right in Arabic RTL, left in LTR);
        // WPF Grid mirrors columns with FlowDirection, so no
        // language-specific layout code may exist.
        // Proportional columns so both shrink at the 660 minimum
        // instead of clipping (screen-fit cap 684x384).
        Assert.Contains("<ColumnDefinition Width=\"2*\"/>", xaml);
        Assert.Contains("<ColumnDefinition Width=\"3*\"/>", xaml);
        Assert.Contains("GrpGroups\" Grid.Column=\"0\" Grid.Row=\"0\"", xaml);
        Assert.Contains("GrpMaterials\" Grid.Column=\"1\" Grid.Row=\"0\"", xaml);
        Assert.Contains("Grid.ColumnSpan=\"2\"", xaml);
        Assert.DoesNotContain("FlowDirection=\"LeftToRight\"", xaml);
        Assert.DoesNotContain("FlowDirection=\"RightToLeft\"", xaml);
        // Tables tight to the edges, full height, central styles only.
        Assert.Contains("<Grid Margin=\"0\"", xaml);
        Assert.Contains("Padding=\"0\"", xaml);
        Assert.Contains("VisuDataGridStyle", xaml);
        Assert.Contains("VisuComboBoxStyle", xaml);
        Assert.Contains("VisuTextBoxStyle", xaml);
    }

    [Fact]
    public void FieldsColumnPersistsOnlyFieldsWithRealConsumers()
    {
        var code = Read("app", "Views", "MtGrW.xaml.cs");
        foreach (var field in new[]
                 {
                     "TxtGroupCode", "TxtGroupName", "TxtGroupNameEn",
                     "CmbParent", "CmbWarehouse", "ChkActive", "TxtNotes",
                     "BtnOffers", "BtnNew", "BtnSave"
                 })
            Assert.Contains(field, Read("app", "Views", "MtGrW.xaml"));
        Assert.Contains("record.ParentCode = SelectedParentCode();", code);
        Assert.Contains("record.Warehouse = SelectedWarehouseValue();", code);
        Assert.Contains("record.Status = ChkActive.IsChecked == true ? \"Active\" : \"Inactive\";", code);
        Assert.Contains("new GroupOfferWin(group.Id, group.DisplayName)", code);
        // Code is search-only: Enter fetches and highlights the row.
        Assert.Contains("TxtGroupCode_PreviewKeyDown", code);
        Assert.Contains("GridGroups.ScrollIntoView(match);", code);
        // Parent picker excludes self and descendants (no tree cycles).
        Assert.Contains("excluded.Add(current.Code);", code);
    }

    [Fact]
    public void CentralPolicyInvokedByEveryConsumer()
    {
        var pricing = Read("src", "Infra", "SalesPricing.cs");
        // Inactive groups never supply offers; exclusive concurrency
        // is reported to callers instead of being re-derived.
        Assert.Contains("AND g.status = 'Active'", pricing);
        Assert.Contains("promotionExclusive", pricing);
        // Save-time gift expansion carries caller channel and the
        // whole document, so GROUP-quantity and channel-scoped rules
        // fire at save exactly as at line entry.
        Assert.Contains("string channel = \"ALL\")", pricing);
        Assert.Contains("documentLines: kept.Where", pricing);
        Assert.Contains("channel: \"INVOICE\"", Read("app", "SvcApp", "InvRepo.cs"));
        Assert.Contains("channel: \"INVOICE\"", Read("src", "Infra", "ComDocRepo.cs"));

        var invoice = Read("app", "Views", "InvoiceWin.cs");
        Assert.Contains("\"INVOICE\", DocumentGroupLines()", invoice);
        Assert.Contains("resolution.PromotionExclusive", invoice);
        // Purchase + sales lines take the group default warehouse
        // through the central repo, never by reading group tables.
        Assert.Contains("MatGroupRepo.DefaultWarehouseCodeFor(match.Id)", invoice);
        Assert.Contains("public static string? DefaultWarehouseCodeFor(long materialId)",
            Read("app", "SvcApp", "MatGroupRepo.cs"));

        var order = Read("app", "Views", "OrdWin.cs");
        Assert.Contains("documentLines: _lines.Where", order);
        Assert.Contains("resolution.PromotionExclusive", order);

        var pos = Read("app", "Views", "PosWin.cs");
        Assert.Contains("channel: \"POS\"", pos);
        Assert.Contains("resolution?.PromotionExclusive == true", pos);
        // First add (scan and product button) re-resolves with the
        // POS channel and cart, like the merge path always did.
        Assert.True(pos.Split("ApplyResolvedPricing(existing);").Length - 1 >= 4,
            "POS first-add paths must re-resolve pricing");

        // Material card membership sync and the by-group report
        // dimension stay on the same membership table.
        Assert.Contains("SyncMaterialGroupMembership",
            Read("app", "SvcApp", "Inventory.cs"));
        Assert.Contains("material_group_items gi", Read("app", "SvcApp", "Rpt.cs"));
    }

    // Owner 2026-12-18: «الاحظ وجود حقل مجموعة المواد في اغلب النوافذ
    // لا اريده حقا لأنها ليست اساسية في اغلب النوافذ» — the items-group
    // field is not essential in most windows. It stays ONLY where
    // essential by design (next fact); the windows below must never
    // grow it back. Class (الصنف) fields are a different entity and
    // remain. Material search (SerWin), warehouse inventory/count
    // (WhsWin) and material movement (MatMoveWin) are owned by
    // parallel work and deliberately not pinned here.
    [Fact]
    public void NonEssentialWindowsHaveNoItemsGroupField()
    {
        foreach (var file in new[]
                 {
                     "SalRpt.cs", "PurRpt.cs", "SupAgingWin.cs",
                     "PriceListWin.cs"
                 })
        {
            var code = Read("app", "Views", file);
            Assert.DoesNotContain("RptFltKind.MaterialGroup", code);
            Assert.DoesNotContain("MaterialGroupFilter", code);
            Assert.DoesNotContain("Filter.MaterialGroup", code);
            Assert.DoesNotContain("LoadItemsGroups", code);
        }
        // Report windows pass null (= all) for the backend group
        // parameter; saved preferences naming the removed filter
        // are ignored, queries and persistence are untouched.
        Assert.Contains("null);", Read("app", "Views", "SalRpt.cs"));
        Assert.Contains("null);", Read("app", "Views", "PurRpt.cs"));

        var settle = Read("app", "Views", "SetlWin.cs");
        Assert.DoesNotContain("Reports.Col.GroupCode", settle);
        Assert.Contains("Reports.Col.Class", settle);

        var directory = Read("app", "Views", "MtDrW.xaml.cs");
        Assert.DoesNotContain("GroupCode", directory);
        Assert.Contains("LoadClasses()", directory);

        // Class card rows carry class only, never items group.
        Assert.DoesNotContain("GroupCode",
            Read("app", "Views", "ClsWin.xaml.cs"));

        // Material info sheet: class stays, items group goes
        // (party/rep "Group" properties are other entities).
        var info = Read("app", "SvcApp", "InfoSvc.cs");
        Assert.DoesNotContain("rec.GroupCode", info);
        Assert.Contains("\"Class\"", info);
    }

    [Fact]
    public void ItemsGroupKeptOnlyWhereEssential()
    {
        // MatCard membership field and the items-group window itself.
        Assert.Contains("TxtGroupName", Read("app", "Views", "MatCard.xaml"));
        Assert.Contains("LoadItemsGroups",
            Read("app", "Views", "MatCard.xaml.cs"));
        Assert.Contains("MatGroupWin", Read("app", "Views", "MtGrW.xaml.cs"));
        Assert.Contains("GroupOfferWin",
            Read("app", "Views", "MtGrW.xaml.cs"));
        // POS/sales group-policy invocation (no casual field):
        // opt-in POS grouping, invoice/order offer resolution,
        // commission policy scoped by group.
        Assert.Contains("PosTerm.ShowMaterialGroups",
            Read("app", "Views", "PosTermWin.cs"));
        Assert.Contains("_touch.ShowMaterialGroups",
            Read("app", "Views", "PosWin.cs"));
        Assert.Contains("MatGroupRepo.DefaultWarehouseCodeFor(match.Id)",
            Read("app", "Views", "InvoiceWin.cs"));
        Assert.Contains("MaterialGroupCode",
            Read("app", "Views", "CommWin.cs"));
        // By-group reports: the group columns ARE the report
        // dimension; only their redundant filter was removed.
        Assert.Contains("Reports.Col.GroupName",
            Read("app", "Views", "SalRpt.cs"));
        Assert.Contains("Reports.Col.GroupName",
            Read("app", "Views", "PurRpt.cs"));
    }
}
