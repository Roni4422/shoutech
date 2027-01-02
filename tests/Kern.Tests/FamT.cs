using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using ShouTech.App.Views;
using Xunit;

namespace Kern.Tests;

/// <summary>Window-family uniformity guards (docs/FAMILY_CONSISTENCY.md):
/// report windows inherit the family Silver tint from RptBase with no
/// per-report override, and the voucher entry windows declare their
/// essential purpose verbs so overflow never buries them.</summary>
public sealed class FamT
{
    [Fact]
    public void ReportWindowsDoNotOverrideFamilyTint()
    {
        var root = FindRepoRoot();
        var offenders = new List<string>();
        foreach (var file in Directory.GetFiles(
                     Path.Combine(root, "app", "Views"), "*.cs", SearchOption.AllDirectories))
        {
            if (Path.GetFileName(file) == "RptBase.cs") continue;
            var text = File.ReadAllText(file);
            // Class blocks: from each class declaration to the next one.
            var classes = Regex.Matches(text,
                @"class\s+(\w+)\s*:\s*([^{]+)\{");
            for (var i = 0; i < classes.Count; i++)
            {
                var bases = classes[i].Groups[2].Value;
                if (!Regex.IsMatch(bases, @"\bRptBase\b")) continue;
                var start = classes[i].Index;
                var end = i + 1 < classes.Count ? classes[i + 1].Index : text.Length;
                var block = text.Substring(start, end - start);
                if (block.Contains("ScheduleTintName"))
                    offenders.Add($"{Path.GetFileName(file)}:{classes[i].Groups[1].Value}");
            }
        }
        Assert.True(offenders.Count == 0,
            "RptBase subclasses overriding the family tint: " + string.Join(", ", offenders));
    }

    [Fact]
    public void RowsOneZebraTint_OnlyClickedSelectionHighlighted()
    {
        // Man 2026-12-24: rows one color with white (white + one
        // central tint) program-wide; only the row the user
        // selects by mouse click is highlighted, distinct from
        // the zebra. Hover/keyboard focus do not paint rows.
        var root = FindRepoRoot();
        var baseWin = File.ReadAllText(Path.Combine(root, "app", "Views", "BaseWin.cs"));
        Assert.Contains("one zebra tint program-wide", baseWin);
        Assert.DoesNotContain("Resources[\"TableAlternateRowBrush\"] = tint", baseWin);
        var theme = File.ReadAllText(Path.Combine(root, "app", "Themes", "VisuId.xaml"));
        var start = theme.IndexOf("VisuDataGridRowStyle", StringComparison.Ordinal);
        var rowEnd = theme.IndexOf("VisuDataGridRowHeaderStyle", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && rowEnd > start);
        var rowStyle = theme.Substring(start, rowEnd - start);
        Assert.Contains("AlternationIndex", rowStyle);
        Assert.Contains("TableAlternateRowBrush", rowStyle);
        Assert.Contains("IsSelected", rowStyle);
        Assert.Contains("TableSelectedBrush", rowStyle);
        Assert.DoesNotContain("IsMouseOver", rowStyle);
        Assert.DoesNotContain("IsKeyboardFocusWithin", rowStyle);
    }

    [Fact]
    public void DocumentTypesHaveDistinctSemanticTableTints()
    {
        var root = FindRepoRoot();
        var theme = File.ReadAllText(Path.Combine(root, "app", "Themes", "VisuId.xaml"));
        foreach (var key in new[]
                 {
                     "DocSaleRowBrush", "DocPurchaseRowBrush",
                     "DocSalesReturnRowBrush", "DocPurchaseReturnRowBrush",
                     "DocVoucherRowBrush", "DocJournalRowBrush",
                     "DocChequeRowBrush", "DocStockRowBrush"
                 })
            Assert.Contains(key, theme);
        var engine = File.ReadAllText(Path.Combine(root, "app", "SvcApp", "GridEngine.cs"));
        Assert.Contains("DocumentTintKey", engine);
        var invoice = File.ReadAllText(Path.Combine(root, "app", "Views", "InvoiceWin.cs"));
        Assert.Contains("ApplyDocumentTint(_grid, _doc.Kind.ToString())", invoice);
    }

    [Fact]
    public void AppearanceThemesCentralDarkLevelsAndPopupStyles()
    {
        // Man 2026-12-30: themes leave the item card and the main
        // window; Options/Appearance holds Default, multi-level
        // Dark with white text (ribbon and every window), and
        // seven color themes. Context menus and tooltips are
        // popups outside the window tree, so their implicit styles
        // must live in the central dictionary itself.
        var root = FindRepoRoot();
        var theme = File.ReadAllText(Path.Combine(root, "app", "Themes", "VisuId.xaml"));
        Assert.Contains(
            "<Style TargetType=\"{x:Type ContextMenu}\" BasedOn=\"{StaticResource Win11ContextMenuStyle}\"/>",
            theme);
        Assert.Contains(
            "<Style TargetType=\"{x:Type MenuItem}\" BasedOn=\"{StaticResource Win11MenuItemStyle}\"/>",
            theme);
        Assert.Contains(
            "<Style TargetType=\"{x:Type ToolTip}\" BasedOn=\"{StaticResource Win11ToolTipStyle}\"/>",
            theme);
        var app = File.ReadAllText(Path.Combine(root, "App.xaml"));
        Assert.Contains("SurfaceFlyoutBrush", app);
        var visu = File.ReadAllText(Path.Combine(root, "app", "SvcApp", "VisuId.cs"));
        Assert.Contains("[\"SurfaceFlyoutBrush\"] = \"#223342\"", visu);
        Assert.Contains("[\"ShellRibbonBackgroundBrush\"] = \"#0E1821\"", visu);
        Assert.Contains("[\"ShellRibbonForegroundBrush\"] = \"#F2F7FA\"", visu);
        Assert.Contains("[\"TextBrush\"] = \"#F2F7FA\"", visu);
        Assert.Contains("seven color themes", visu);
        var mat = File.ReadAllText(Path.Combine(root, "app", "Views", "MatCard.xaml"));
        Assert.DoesNotContain("CmbColor", mat);
        var main = File.ReadAllText(Path.Combine(root, "app", "Views", "MWin.xaml"));
        Assert.DoesNotContain("AccentPickerButton", main);
        var opt = File.ReadAllText(Path.Combine(root, "app", "Views", "OptWin.cs"));
        Assert.Contains("_cmbAppearance", opt);
        Assert.Contains("_loadingAppearance", opt);
        Assert.DoesNotContain("BeginSection(\"Options.FontSection\"", opt);
    }

    [Fact]
    public void PrintPathsScaleToPrintableAreaAndBindLabelData()
    {
        // Man 2026-12-24: invoice print failed, barcode label
        // blank. Guards: print scales to printable area, never
        // reparents live content, invoice page carries explicit
        // size, barcode viewbox scales uniform, empty caller
        // values cannot blank label name/code/barcode.
        var root = FindRepoRoot();
        var print = File.ReadAllText(Path.Combine(root, "app", "SvcApp", "PrintSetSvc.cs"));
        Assert.Contains("PrintableAreaWidth", print);
        Assert.Contains("VisualBrush", print);
        Assert.Contains("Stretch.Uniform", print);
        var inv = File.ReadAllText(Path.Combine(root, "app", "SvcApp", "InvPrn.cs"));
        Assert.Contains("new DocumentPage(page, PageSize", inv);
        var label = File.ReadAllText(Path.Combine(root, "app", "Rptng", "LabelDesignRenderer.cs"));
        Assert.Contains("Stretch = Stretch.Uniform", label);
        Assert.DoesNotContain("Stretch = Stretch.None", label);
        var code = File.ReadAllText(Path.Combine(root, "app", "Code128.cs"));
        Assert.Contains("data[\"BARCODE\"] = code", code);
    }

    [Fact]
    public void ReportOpensDirectlyWithRichTopFilters()
    {
        // Man 2026-12-25: no first options window; rich filters
        // merged into the top section in purpose sections, the
        // Options button opens a vertical advanced dialog.
        var root = FindRepoRoot();
        var rpt = File.ReadAllText(Path.Combine(root, "app", "Views", "RptBase.cs"));
        Assert.Contains("ShowOptionsOnOpen => false", rpt);
        Assert.Contains("EffectiveFilters()", rpt);
        Assert.Contains("ApplyCommonFilters(", rpt);
        Assert.Contains("CmnSrcPurchases", rpt);
        Assert.Contains("CmnSrcStockOut", rpt);
        Assert.Contains("CmnStagnantDays", rpt);
        Assert.Contains("CreateFormGrid(3)", rpt);
        Assert.Contains("AddFilterFields(_filterBar, ordered)", rpt);
        Assert.DoesNotContain("Reports.Section.Sources", rpt);
        Assert.Contains("Math.Min(920", rpt);
        Assert.Contains("\"Reports.Filter.ShowTotals\"", rpt);
        Assert.Contains("Key = \"CmnShowTotals\"", rpt);
        Assert.Contains("_options.Tag = \"Reports.Options\"", rpt);
        Assert.True(File.Exists(Path.Combine(root, "docs",
            "REPORT_OPTIONS_RESEARCH_2026-12-25.md")));
    }

    [Fact]
    public void ReportOptionsDialog_PairsRanges_LocalizedKeys_WorkingCombos()
    {
        // Man 2026-12-25 (warehouse inventory options): fields
        // clipped, from-date and to-date in different sections,
        // most combos dead, raw Reports.Filter.* keys visible.
        var root = FindRepoRoot();
        var rpt = File.ReadAllText(Path.Combine(root, "app", "Views", "RptBase.cs"));
        // From/to pairs stay on one row; dialog sized to the grid.
        Assert.Contains("stacked", rpt);
        Assert.Contains("Math.Min(820", rpt);
        Assert.DoesNotContain("Width = 760", rpt);
        // Editable combo text must not cover the drop-down toggle.
        var theme = File.ReadAllText(Path.Combine(root, "app", "Themes", "VisuId.xaml"));
        var editable = theme.IndexOf("PART_EditableTextBox", StringComparison.Ordinal);
        Assert.True(editable >= 0);
        Assert.Contains("Margin=\"2,0,26,0\"",
            theme.Substring(editable, 300));
        // Every Reports.*/Inventory.* key referenced by a view
        // exists in all four catalogs — no raw keys on screen.
        var referenced = new HashSet<string>();
        foreach (var file in Directory.GetFiles(
                     Path.Combine(root, "app", "Views"), "*.cs"))
            foreach (Match m in Regex.Matches(File.ReadAllText(file),
                         "\"((?:Reports|Inventory)\\.[A-Za-z0-9_.]+)\""))
                referenced.Add(m.Groups[1].Value);
        Assert.NotEmpty(referenced);
        foreach (var lang in new[] { "En", "Ar", "Fr", "Tr" })
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(
                Path.Combine(root, "app", "Resources", "Lang", lang + ".json")));
            var flat = new HashSet<string>();
            void Walk(JsonElement el, string prefix)
            {
                if (el.ValueKind != JsonValueKind.Object)
                {
                    flat.Add(prefix);
                    return;
                }
                foreach (var prop in el.EnumerateObject())
                    Walk(prop.Value,
                        prefix.Length == 0 ? prop.Name : prefix + "." + prop.Name);
            }
            Walk(doc.RootElement, "");
            // Dynamic prefixes ("Reports.Section." + name,
            // "Reports.VchMon.Sev" + severity) are not whole keys:
            // they resolve when catalog keys carry that prefix.
            var missing = referenced
                .Where(k => !flat.Contains(k)
                    && !flat.Any(f => f.StartsWith(k, StringComparison.Ordinal)))
                .ToList();
            Assert.True(missing.Count == 0,
                lang + " missing report keys: " + string.Join(", ", missing));
        }
    }

    [Fact]
    public void ReportStartWindow_ProfessionalContract()
    {
        // Man 2026-12-25: every report that has a start window
        // must have a professional one (Al-Ameen conditions,
        // Dynamics request page, Odoo/ERPNext presets). One
        // central window serves the final statements first and
        // every report's Options.
        var root = FindRepoRoot();
        var rpt = File.ReadAllText(Path.Combine(root, "app", "Views", "RptBase.cs"));
        Assert.Contains("SnapshotFilters()", rpt);
        Assert.Contains("RestoreSnapshot(snapshot)", rpt);
        Assert.Contains("!_optionsDialogOpen", rpt);
        Assert.Contains("ValidateStartOptions", rpt);
        Assert.Contains("Reports.StartInvalidRange", rpt);
        Assert.Contains("Reports.PeriodThisMonth", rpt);
        Assert.Contains("Reports.ResetDefaults", rpt);
        Assert.Contains("SaveStartOptions()", rpt);
        Assert.Contains("LoadStartOptions()", rpt);
        Assert.Contains("DialogSurfaceBrush", rpt);
        Assert.Contains("RunAfterOptions()", rpt);
        // No duplicate totals/preview checkboxes: totals is a
        // real filter, Preview/Print are buttons.
        Assert.DoesNotContain("Reports.PreviewAfter\",", rpt);
    }

    [Fact]
    public void VoucherWindowsDeclareEssentialActions()
    {
        var root = FindRepoRoot();
        foreach (var file in new[] { "JrnWin.cs", "CshWin.cs", "ChqWin.cs" })
        {
            var text = File.ReadAllText(Path.Combine(root, "app", "Views", file));
            Assert.Contains("EssentialActionKeys", text);
            Assert.Contains("\"Common.New\"", text);
            Assert.Contains("\"Common.Save\"", text);
            Assert.Contains("\"Invoice.Print\"", text);
        }
    }


    // Man 2026-12-25 whole-program button contract: entry and
    // cards New/Edit/Delete/Cancel/Close (Save replaces Edit in
    // the flow), invoices/vouchers add Preview/Print, reports
    // only Preview/Print/Close, tools keep real actions, and
    // there is never a More button.
    [Fact]
    public void MainButtonsGuaranteedCentrally()
    {
        var root = FindRepoRoot();
        var baseWin = File.ReadAllText(Path.Combine(root, "app", "Views", "BaseWin.cs"));
        Assert.Contains("EnsureMainButtons();", baseWin);
        Assert.Contains(
            "internal static readonly string[] MainButtonVerbs =\n        { \"New\", \"Edit\", \"Delete\", \"Cancel\", \"Close\" };",
            baseWin.Replace("\r\n", "\n"));
        Assert.Contains("AttachTableGrid(ordered[ordinal], ordinal)", baseWin);
        Assert.Contains(
            "owner.AttachTableGrid(grid, owner.StableGridOrdinal(grid))",
            baseWin);
        var crm = File.ReadAllText(Path.Combine(root, "app", "Views", "CrmPlW.cs"));
        Assert.Contains("AttachTableGrid(grid, 10 + _boardGrids.Count)", crm);
    }

    [Theory]
    [InlineData("Add", "New")]
    [InlineData("Open", null)]
    [InlineData("AddLine", null)]
    [InlineData("Apply", null)]
    [InlineData("Remove", "Delete")]
    [InlineData("DeleteToBin", "Delete")]
    [InlineData("EditItem", "Edit")]
    [InlineData("Preview", "Preview")]
    [InlineData("Post", "Save")]
    [InlineData("Cancel", "Cancel")]
    [InlineData("Print", "Print")]
    [InlineData("Refresh", "Refresh")]
    [InlineData("Approve", null)]
    public void MainVerbSynonyms(string segment, string? expected)
        => Assert.Equal(expected, BaseWin.MainVerbForSegment(segment));

    [Theory]
    [InlineData("MatGroupWin", true)]
    [InlineData("PayMethWin", true)]
    [InlineData("MatCard", true)]
    [InlineData("ClsWin", true)]
    [InlineData("JobCardWin", false)]
    [InlineData("InvoiceWin", false)]
    public void CardRegistry(string name, bool expected)
        => Assert.Equal(expected, BaseWin.IsCardWindowName(name));

    [Theory]
    [InlineData("Preview", true)]
    [InlineData("Print", true)]
    [InlineData("PrintPreview", true)]
    [InlineData("PrintDesign", true)]
    [InlineData("Design", true)]
    [InlineData("Save", false)]
    [InlineData("DeleteToBin", false)]
    public void CardHiddenSegments(string segment, bool expected)
        => Assert.Equal(expected, BaseWin.IsCardHiddenSegment(segment));

    // Print opens a small Print/Design/Close window where
    // Print belongs; cards/entry windows never grow Print from
    // a former More button, and More itself is deleted.
    [Theory]
    [InlineData(false, true, false, true)]
    [InlineData(true, true, false, false)]
    [InlineData(false, false, false, false)]
    [InlineData(false, true, true, false)]
    public void MoreReplacedByPrintExceptCards(
        bool card, bool hasDesign, bool closeOnly, bool expected)
        => Assert.Equal(expected,
            BaseWin.ShouldReplaceMoreWithPrint(card, hasDesign, closeOnly));

    [Fact]
    public void WholeProgramButtonContractAndNoMore()
    {
        Assert.Equal(
            new[] { "New", "Edit", "Delete", "Cancel", "Close" },
            BaseWin.MainButtonVerbs);
        Assert.Equal(
            new[] { "New", "Edit", "Delete", "Cancel", "Close" },
            BaseWin.CardButtonVerbs);
        Assert.Equal(
            new[] { "New", "Edit", "Delete", "Cancel",
                    "Preview", "Print", "Close" },
            BaseWin.PrintableButtonVerbs);
        Assert.Equal(new[] { "Preview", "Print", "Close" },
            BaseWin.ReportButtonVerbs);
        Assert.True(BaseWin.IsPrintableEntryWindowName("InvoiceWin"));
        Assert.True(BaseWin.IsPrintableEntryWindowName("CashJournalWin"));
        Assert.False(BaseWin.IsPrintableEntryWindowName("MatCard"));
        var root = FindRepoRoot();
        var baseWin = File.ReadAllText(Path.Combine(
            root, "app", "Views", "BaseWin.cs"));
        Assert.Contains("WireSaveIntoEditFlow", baseWin);
        Assert.Contains("NormalizeButtonColors", baseWin);
        Assert.Contains("ApplyFormProportions", baseWin);
        Assert.DoesNotContain("Content = T(\"Common.More\")", baseWin);
        Assert.DoesNotContain("\"Save\" when button.IsEnabled => \"VisuAccentButtonStyle\"", baseWin);
        var rptSch = File.ReadAllText(Path.Combine(
            root, "app", "Views", "RptSchWin.cs"));
        Assert.DoesNotContain("Common.More", rptSch);
        var rptBase = File.ReadAllText(Path.Combine(
            root, "app", "Views", "RptBase.cs"));
        Assert.Contains("CreateFormGrid(3)", rptBase);
        Assert.Contains("AddFilterFields(_filterBar, ordered)", rptBase);
        Assert.DoesNotContain("_filterHost.Child = tabs", rptBase);
    }

    [Fact]
    public void PrintDialogThreeButtonsAndTablePropertiesColumnsOnly()
    {
        Assert.Equal(new[] { "Print", "Design", "Close" },
            BaseWin.PrintDialogButtons);
        var root = FindRepoRoot();
        var baseWin = File.ReadAllText(Path.Combine(
            root, "app", "Views", "BaseWin.cs"));
        Assert.Contains("ShowPrintOrDesignDialog", baseWin);
        Assert.Contains("Common.PrintQuestion", baseWin);
        Assert.Contains("HookPrintAndMoreButtons(buttons)", baseWin);
        // No standalone Design button injection any more.
        Assert.DoesNotContain(
            "design.Click += (_, _) => OpenPrintDesigner();", baseWin);
        foreach (var lang in new[] { "Ar", "En", "Fr", "Tr" })
            Assert.Contains("\"PrintQuestion\"", File.ReadAllText(
                Path.Combine(root, "app", "Resources", "Lang",
                    lang + ".json")));
        // Table properties only adds/removes columns: the chooser
        // carries column items with visibility, nothing else.
        var chooser = File.ReadAllText(Path.Combine(
            root, "app", "Views", "ColChW.xaml.cs"));
        Assert.Contains("Visible", chooser);
        Assert.DoesNotContain("Print", chooser);
        Assert.DoesNotContain("Export", chooser);
        // Designer tidy: two field pairs, main bottom bar only,
        // variables tree and preview tab present.
        var designer = File.ReadAllText(Path.Combine(
            root, "app", "Views", "PrnDesWin.cs"));
        Assert.Contains("F2Ui.CreateFormGrid(2)", designer);
        Assert.Contains("_varsTree", designer);
        Assert.Contains("InvDesigner.Preview", designer);
        Assert.DoesNotContain("_addTextButton, _addLineButton, _addAutoButton, _removeElButton,\n            _upElButton", designer);
    }

    [Fact]
    public void ReportBarColumnsOverflowAndRefreshFallback()
    {
        var root = FindRepoRoot();
        var baseWin = File.ReadAllText(Path.Combine(root, "app", "Views", "BaseWin.cs"));
        // Columns is an action button, so MinimizePanel overflows
        // it onto Print's right-click menu (owner 2026-12-23: More
        // replaced by Print); only Preview/Print/Close stay visible.
        Assert.DoesNotContain(
            "\"Common.First\" or \"Common.Last\" or \"Common.Columns\"",
            baseWin);
        Assert.Contains("IsCardHiddenSegment(PrimarySegment(b))", baseWin);
        // Edit*/DeleteToBin reuse the existing button, no twin.
        Assert.Contains("already ARE the verb", baseWin);
        // Refresh fallback never borrows Search.
        Assert.DoesNotContain(
            "CreateMainButton(\"Refresh\",\n                    buttons.FirstOrDefault(b => PrimarySegment(b) == \"Search\"",
            baseWin.Replace("\r\n", "\n"));
        // The fallback is a disabled Refresh with the unavailable
        // reason, never a borrowed Search action.
        Assert.Contains("case \"Refresh\":", baseWin);
        Assert.Contains("never borrow the", baseWin);
        // Preview copies: ticket CopyCount OR loop, never both.
        // The ticket side lives in PrintSetSvc.ApplyPageSetup.
        var printSet = File.ReadAllText(Path.Combine(
            root, "app", "SvcApp", "PrintSetSvc.cs"));
        Assert.Contains(
            "ticket.CopyCount = setup.SeparateJobPerCopy ? 1 : Math.Max(1, setup.Copies);",
            printSet);
        Assert.Contains(
            "var jobs = setup.SeparateJobPerCopy ? setup.Copies : 1;", baseWin);
        Assert.DoesNotContain("for (var i = 0; i < setup.Copies; i++)", baseWin);
        var rpt = File.ReadAllText(Path.Combine(root, "app", "Views", "RptBase.cs"));
        Assert.Contains("_preview.IsEnabled = false;", rpt);
        Assert.Contains("_print.IsEnabled = false;", rpt);
        Assert.Contains("_preview.IsEnabled = true;", rpt);
        Assert.Contains("_print.IsEnabled = true;", rpt);
        // LoadOffUiThread default on since 2026-12-31, serialized
        // by the load gate so superseded loads cannot race.
        Assert.Contains("protected virtual bool LoadOffUiThread => true;", rpt);
        Assert.Contains("_loadGate", rpt);
    }

    [Fact]
    public void ReportButtonsAndRefreshRequery()
    {
        var root = FindRepoRoot();
        var rpt = File.ReadAllText(Path.Combine(root, "app", "Views", "RptBase.cs"));
        Assert.Contains("protected override bool IsReportWindow => true;", rpt);
        Assert.Contains("protected override bool HasTopRefresh => true;", rpt);
        Assert.Contains("\"Common.Preview\", \"Common.Print\", \"Common.Close\"", rpt);
        Assert.Contains("_refresh.Click += async (_, _) => await RefreshAsync();", rpt);
        Assert.Contains("_refresh.Tag = \"Common.Refresh\";", rpt);
        Assert.Contains("Segoe MDL2 Assets", rpt);
        // Refresh always re-queries rows and filter choices.
        Assert.Contains("LoadDataAsync(filters, cts.Token)", rpt);
        Assert.Contains("filter choices are rebuilt from the", rpt);
        var xpt = File.ReadAllText(Path.Combine(root, "app", "SvcApp", "XptServ.cs"));
        Assert.Contains("public static void Preview(Window owner, ExportModel model)", xpt);
    }

    // Owner rule (2026-12-11): every card carries the serial
    // navigator/search-only number bar with a last+1 preview on a
    // new card, like the item/account/class/warehouse cards.
    // The code-built cards must wire the central BaseWin navigator
    // (which builds the shared CreateRecordNumberBar strip) rather
    // than copying arrows locally, refresh it on New/Load/Save, and
    // keep the localization refresh from overwriting the chevrons.
    [Fact]
    public void CodeBuiltCardsHaveSerialNavigator()
    {
        var root = FindRepoRoot();
        var cards = new[]
        {
            ("CstCard.cs", "CreateCardNavigator<Party>"),
            ("BnkCard.cs", "CreateCardNavigator<Bank>"),
            ("CcCard.cs", "CreateCardNavigator<CostCenter>"),
            ("CurCard.cs", "CreateCardNavigator<Currency>"),
            ("RepCard.cs", "CreateCardNavigator<SalesRep>")
        };
        foreach (var (file, wiring) in cards)
        {
            var text = File.ReadAllText(Path.Combine(root, "app", "Views", file));
            Assert.Contains(wiring, text);
            Assert.Contains("DockPanel.SetDock(_nav.Bar, Dock.Top)", text);
            // Refresh on open/New, show, and save keeps the serial
            // (loaded position or last+1 preview) truthful.
            Assert.True(Regex.Matches(text, @"_nav\?\.RefreshAsync\(\)").Count >= 4,
                $"{file}: navigator refresh missing on a New/Load/Save path");
            Assert.Contains("NavArrowOffset(bKey) is null", text);
            // No locally copied arrow strip: the central bar owns it.
            Assert.DoesNotContain("CreateNavArrowButton", text);
            Assert.DoesNotContain("AttachSerialSearch", text);
        }

        // Assets, projects and employees carry the same central
        // bar (they were the remaining cards without one): wired
        // through CreateCardNavigator, docked at the top, refreshed
        // on refresh/select/new, list kept in code order so the
        // serial position matches the visible rows.
        foreach (var (file, wiring) in new[]
        {
            ("AssetWin.cs", "CreateCardNavigator<FixedAsset>"),
            ("ProjWin.cs", "CreateCardNavigator<Project>"),
            ("HrEmW.cs", "CreateCardNavigator<HrEmployee>")
        })
        {
            var text = File.ReadAllText(Path.Combine(root, "app", "Views", file));
            Assert.Contains(wiring, text);
            Assert.Contains("DockPanel.SetDock(_nav.Bar, Dock.Top)", text);
            Assert.True(Regex.Matches(text, @"_nav\?\.RefreshAsync\(\)").Count >= 3,
                $"{file}: navigator refresh missing on a Refresh/Select/New path");
            Assert.DoesNotContain("CreateNavArrowButton", text);
            Assert.DoesNotContain("AttachSerialSearch", text);
        }

        // Normalize line endings: a Windows checkout (autocrlf)
        // reads back CRLF, which must not fail the multi-line
        // wiring assertion below.
        var baseWin = File.ReadAllText(Path.Combine(root, "app", "Views", "BaseWin.cs"))
            .Replace("\r\n", "\n");
        Assert.Contains("CreateRecordNumberBar(\n                _serialBox,", baseWin);
        Assert.Contains("ResolveSerialNavigationTarget(index, rows.Count, offset)", baseWin);
        Assert.Contains("ResolveNextSerialNumber(", baseWin);
        Assert.Contains("ErrorCodes.NavigationFailed", baseWin);
        Assert.Contains("T(\"RecordNavigation.NotFound\")", baseWin);
    }

    [Fact]
    public void CardSerialIndex_LoadedPositionOrNewPastLast()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var rows = new[] { (Id: a, Code: "A1"), (Id: b, Code: "B2") };
        Assert.Equal(0, BaseWin.ResolveCardSerialIndex(rows, a, r => r.Id));
        Assert.Equal(1, BaseWin.ResolveCardSerialIndex(rows, b, r => r.Id));
        // New card (nothing loaded) sits past the last record, so the
        // bar previews last + 1 and Previous reaches the last record.
        Assert.Equal(2, BaseWin.ResolveCardSerialIndex(rows, null, r => r.Id));
        Assert.Equal(2, BaseWin.ResolveCardSerialIndex(rows, Guid.NewGuid(), r => r.Id));
        Assert.Equal(0, BaseWin.ResolveCardSerialIndex(
            Array.Empty<(Guid Id, string Code)>(), null, r => r.Id));
    }

    [Fact]
    public void CardSerialSearch_TypedPositionOrCodeFetches()
    {
        var rows = new[]
        {
            (Id: Guid.NewGuid(), Code: "USD"),
            (Id: Guid.NewGuid(), Code: "99"),
            (Id: Guid.NewGuid(), Code: "SAR")
        };
        // The displayed serial is the one-based position in code order.
        Assert.Equal(0, BaseWin.FindCardSerialIndex(rows, "1", r => r.Code));
        Assert.Equal(2, BaseWin.FindCardSerialIndex(rows, "3", r => r.Code));
        // Arabic-Indic digits normalize to Western before searching.
        Assert.Equal(1, BaseWin.FindCardSerialIndex(rows, "\u0662", r => r.Code));
        // An exact code fetches too, case-insensitively; a numeric
        // code outside the position range still resolves by code.
        Assert.Equal(0, BaseWin.FindCardSerialIndex(rows, "usd", r => r.Code));
        Assert.Equal(1, BaseWin.FindCardSerialIndex(rows, "99", r => r.Code));
        Assert.Equal(-1, BaseWin.FindCardSerialIndex(rows, "EUR", r => r.Code));
        Assert.Equal(-1, BaseWin.FindCardSerialIndex(rows, " ", r => r.Code));
    }

    [Fact]
    public void InvoicePriceDropdownAndContextMenu_CarryEveryPriceKind()
    {
        var root = FindRepoRoot();
        var invoice = File.ReadAllText(Path.Combine(root, "app", "Views", "InvoiceWin.cs"));
        // Every price kind Man named, in dropdown and right-mouse.
        foreach (var level in new[] { "Sale", "Purchase", "Cost",
                     "AverageSale", "LastCustomerSale",
                     "LastSupplierPurchase" })
            Assert.Contains($"new(\"{level}\"", invoice);
        foreach (var level in new[] { "Work", "Approved", "Retail" })
            Assert.DoesNotContain($"new(\"{level}\"", invoice);
        // Reaching the price cell offers the dropdown; choosing asks
        // whole-invoice vs selected line (Yes/No scope message).
        Assert.Contains("ShowPriceDropdown", invoice);
        Assert.Contains("Invoice.ApplyPriceScope", invoice);
        // Right-mouse set exceeds ten options.
        foreach (var key in new[] { "CtxAddLine", "CtxDeleteLine",
                     "CtxDuplicateLine", "CtxCopySelected", "CtxCopyAll",
                     "CtxPastePrices", "CtxMoveUp", "CtxMoveDown",
                     "CtxClearLine", "CtxInformation", "CtxSelectAll",
                     "CtxFitColumns", "CtxDeleteEmpty", "CtxRecalculate" })
            Assert.Contains(key, invoice);
        var pricing = File.ReadAllText(Path.Combine(root, "src", "Infra", "SalesPricing.cs"));
        Assert.Contains("avg_cost", pricing);
        Assert.Contains("standard_cost", pricing);
        // Price types only (Man 2026-12-24): sale, purchase,
        // cost, half-wholesale, wholesale, special, average,
        // last sale to customer, last purchase from supplier. Retail/work/export/online/minimum/
        // approved are deleted from resolver, card and database.
        Assert.Contains("price_cost", pricing);
        Assert.Contains("LastCustomerSale", pricing);
        Assert.Contains("LastSupplierPurchase", pricing);
        foreach (var column in new[] { "price_retail", "price_work",
                     "price_export", "price_online", "price_min",
                     "price_approved", "price_distributor",
                     "price_supplier" })
            Assert.DoesNotContain(column, pricing);
        var matCardXaml = File.ReadAllText(Path.Combine(root, "app", "Views", "MatCard.xaml"));
        foreach (var prop in new[] { "PriceSale", "PricePurchase", "PriceCost",
                     "PriceHalfWholesale", "PriceWholesale", "PriceSpecial" })
            Assert.Contains("Binding " + prop, matCardXaml);
        foreach (var prop in new[] { "PriceRetail", "PriceWork",
                     "PriceExport", "PriceOnline", "PriceMin", "PriceApproved",
                     "PriceDistributor", "PriceSupplier" })
            Assert.DoesNotContain("Binding " + prop, matCardXaml);
    }

    [Fact]
    public void PrintPreview_CentralOfficeLikeTools()
    {
        var root = FindRepoRoot();
        var baseWin = File.ReadAllText(Path.Combine(root, "app", "Views", "BaseWin.cs"));
        // Owner 2026-12-18: Preview in every table/printable window
        // opens Office-like print preview with page tools.
        foreach (var token in new[]
                 {
                     "ShowWindowPreview", "DocumentViewer", "paperBox",
                     "landscapeBox", "marginBox", "designBox", "copiesBox",
                     "viewer.Zoom", "MasterPageNumber", "PrintDialog",
                     "ListDesigns(PrintDesignTarget)"
                 })
            Assert.Contains(token, baseWin);
        foreach (var lang in new[] { "En", "Ar", "Fr", "Tr" })
        {
            var catalog = File.ReadAllText(Path.Combine(root, "app",
                "Resources", "Lang", lang + ".json"));
            Assert.Contains("\"PrintPreview\"", catalog);
        }
        // Cards do not print: no Preview/Print/Design there.
        Assert.Contains("CardButtonVerbs", baseWin);
        Assert.Contains("IsCardWindow", baseWin);
        // Button size fits its text: no fixed oversized min width.
        var theme = File.ReadAllText(Path.Combine(root, "app", "Themes", "VisuId.xaml"));
        Assert.Contains("x:Key=\"ButtonMinWidth\">0<", theme);
        Assert.Contains("x:Key=\"PrimaryButtonMinWidth\">0<", theme);
    }


    // Man 2026-12-24: one central right-mouse mechanism. Header
    // right-click = column checkbox list only; cell right-click =
    // the table family's set (invoice rich, voucher debit/credit,
    // card/units, report/picker read-only); fields outside tables =
    // the BaseWin set. No dead/disabled entries.
    [Fact]
    public void RightClick_HeaderColumnsAndFamilyCellMenus()
    {
        var root = FindRepoRoot();
        string Read(params string[] parts) =>
            File.ReadAllText(Path.Combine(root, Path.Combine(parts)));
        var grid = Read("app", "GrdTbB.cs");
        // Header branch precedes any cell/factory menu.
        var header = grid.IndexOf("IsColumnHeader(e.OriginalSource", StringComparison.Ordinal);
        var factory = grid.IndexOf("cellState.Factory", StringComparison.Ordinal);
        Assert.True(header >= 0 && factory > header,
            "header column menu must win over window cell menus");
        foreach (var token in new[]
                 {
                     "GridCtxFamily", "FamilyForWindow", "AddColumnItems",
                     "IsCheckable = true", "StaysOpenOnClick = true",
                     "ColumnMandatory", "ColumnChoosable",
                     "SetCellMenuFactory", "SetCellMenuAugment",
                     "SwapDebitCredit", "DuplicateRow", "ClearRow",
                     "InsertRowAt(grid, 0)"
                 })
            Assert.Contains(token, grid);
        // Right-click makes the clicked cell current.
        Assert.Contains("grid.CurrentCell = new DataGridCellInfo(row.Item, cell.Column)", grid);
        // BaseWin stamps the family on every attached table and the
        // field menu offers lookup search / date actions.
        var baseWin = Read("app", "Views", "BaseWin.cs");
        Assert.Contains("FamilyForWindow(this)", baseWin);
        Assert.Contains("ContextualSearchRegistry.TryOpen(field)", baseWin);
        Assert.Contains("\"Common.Today\"", baseWin);
        // Bespoke menus register centrally, never subscribe directly.
        foreach (var file in new[] { "InvoiceWin.cs", "SetlWin.cs", "WhsWin.xaml.cs" })
        {
            var text = Read("app", "Views", file);
            Assert.Contains("SetCellMenuFactory", text);
            Assert.DoesNotContain(".ContextMenuOpening +=", text);
        }
        Assert.Contains("SetCellMenuAugment", Read("app", "Views", "RptBase.cs"));
        // Header layout options (Man 2026-12-24, all tables):
        // expand, shrink to default, move, reorder, drag header.
        foreach (var token in new[]
                 {
                     "AddColumnLayoutItems", "ExpandColumn",
                     "ShrinkColumnToDefault", "MoveColumn(grid, column, -1)",
                     "MoveColumnToEdge", "ReorderColumns(grid)",
                     "grid.CanUserReorderColumns = true",
                     "grid.CanUserResizeColumns = true",
                     "CaptureDefaultWidths",
                     "GridLayoutBehavior.Attach(grid, owner, 0)"
                 })
            Assert.Contains(token, grid);
        var layout = Read("app", "SvcApp", "GridLayoutBehavior.cs");
        foreach (var token in new[]
                 {
                     "ColumnReordered", "ColumnDisplayIndexChanged",
                     "DataGridColumn.WidthProperty",
                     "DataGridColumn.VisibilityProperty",
                     "Grid_{windowKey}_{gridKey}"
                 })
            Assert.Contains(token, layout);
        // Mandatory / permission-gated columns.
        Assert.Contains("SetColumnMandatory(core, true)", Read("app", "Views", "InvoiceWin.cs"));
        Assert.Contains("SetColumnChoosable(_marginColumn", Read("app", "Views", "InvoiceWin.cs"));
        Assert.Contains("SetColumnMandatory(DgUnits.Columns[1], true)",
            Read("app", "Views", "MatCard.xaml.cs"));
        Assert.Contains("GetColumnChoosable(column)",
            Read("app", "SvcApp", "GridLayoutBehavior.cs"));
        // Every new menu key exists in all four catalogs.
        foreach (var lang in new[] { "En", "Ar", "Fr", "Tr" })
        {
            var catalog = Read("app", "Resources", "Lang", lang + ".json");
            foreach (var key in new[]
                     {
                         "\"InsertRowAbove\"", "\"DuplicateRow\"",
                         "\"MoveRowUp\"", "\"MoveRowDown\"", "\"ClearRow\"",
                         "\"ClearCell\"", "\"CopySelection\"", "\"Paste\"",
                         "\"FitColumns\"", "\"SwapDebitCredit\"",
                         "\"ShowAllColumns\"", "\"Today\"",
                         "\"ExpandColumn\"", "\"ShrinkColumnDefault\"",
                         "\"MoveColumnEarlier\"", "\"MoveColumnLater\"",
                         "\"MoveColumnStart\"", "\"MoveColumnEnd\"",
                         "\"ReorderColumns\""
                     })
                Assert.Contains(key, catalog);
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
