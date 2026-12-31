using System;
using System.IO;
using System.Text.Json;
using ShouTech.Application.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using Xunit;

namespace Kern.Tests;

/// <summary>POS layout guards (owner screenshot structure,
/// 2026-12-17): two-column command panel + bottom command stack
/// wired to real actions, keypad payment entry, totals pinned in
/// a fixed bottom zone, sensitive commands permission-gated,
/// F6 = Total, standalone confinement inherited by modal
/// children, and the K-Net/card tender + drawer-permission seeds
/// present in both migration bundles.</summary>
public sealed class PosLayoutT
{
    [Fact]
    public void SideAndBottomCommandsAreWired()
    {
        var pos = Read("app", "Views", "PosWin.cs");
        foreach (var handler in new[]
        {
            "InvoiceDiscountCmd", "CancelInvoiceCmd", "OpenReturn",
            "OpenDrawerCmd", "AddCustomerCmd", "PrintPreviousCmd",
            "InfoWindowCmd", "SwitchUserCmd", "PriceCheckCmd",
            "EditQtyCmd", "ServiceScreenCmd", "AdvancedSearchCmd",
            "CloseCashboxCmd", "PrintBarcodeCmd", "ItemMovementCmd",
            "ItemCardCmd", "ChooseCustomerCmd", "ChooseRepCmd",
            "SwitchItemCmd", "GiftInvoiceCmd", "CancelItemCmd",
            "ProtectionScreenCmd", "ClassCardCmd", "ApplyDiscountPercent",
            "RefreshCustomerMetaAsync"
        })
            Assert.Contains(handler, pos);
        // Table structure: # / code / item / qty / unit / price / total.
        Assert.Contains("nameof(PosLine.LineNo)", pos);
        Assert.Contains("nameof(PosLine.Unit)", pos);
        // Header invoice number previews without allocating.
        Assert.Contains("InvRepo.PreviewDocNo", pos);
        // Keypad + tendered amount flow into checkout.
        Assert.Contains("KeypadPress", pos);
        Assert.Contains("initialCashTendered", pos);
        // Gift print shares the checkout document construction.
        Assert.Contains("BuildCurrentDoc", pos);
        Assert.Contains("PrintGiftReceipt", pos);
    }

    [Fact]
    public void SensitiveCommandsArePermissionGated()
    {
        var pos = Read("app", "Views", "PosWin.cs");
        Assert.Contains("PermCat.Pos.DrawerOpen", pos);
        Assert.Contains("PermCat.Pos.SessionClose", pos);
        Assert.Contains("PermCat.Pos.InvoiceDelete", pos);
        Assert.Contains("PermCat.Pos.InvoiceCorrect", pos);
        Assert.Contains("PermCat.Pos.ItemDelete", pos);
        Assert.Contains("PermCat.Pos.QuantityOverride", pos);
        Assert.Contains("PermCat.Customers.Create", pos);
        // Delete key and Ctrl+/- go through the same gates as the
        // buttons (no ungated neighbour path).
        Assert.Contains("CancelItemCmd(); e.Handled = true;", pos);
    }

    [Fact]
    public void F6IsTotalAndConfinementIsInherited()
    {
        var pos = Read("app", "Views", "PosWin.cs");
        Assert.Contains("RegionCycleKeyEnabled => false", pos);
        Assert.Contains("e.Key == Key.F6", pos);
        Assert.Contains("ShellShortcutsConfined => _standalone", pos);
        var baseWin = Read("app", "Views", "BaseWin.cs");
        Assert.Contains("EffectiveShellConfined", baseWin);
        Assert.Contains("window.Owner", baseWin);
        Assert.Contains("RegionCycleKeyEnabled", baseWin);
    }

    [Fact]
    public void LayoutKeysExistInAllFourLanguages()
    {
        foreach (var lang in new[] { "En", "Ar", "Fr", "Tr" })
        {
            using var doc = JsonDocument.Parse(
                Read("app", "Resources", "Lang", lang + ".json"));
            var pos = doc.RootElement.GetProperty("POS");
            foreach (var key in new[]
            {
                "InvoiceNo", "CmdInvoiceDiscount", "CmdCancelInvoice",
                "CmdOpenDrawer", "CmdCloseCashbox", "CmdChooseCustomer",
                "CmdGiftInvoice", "CmdCancelItem", "TotalQty",
                "LineDiscount", "LinesTotal", "Tendered", "TotalF6",
                "SelectCustomerPrompt", "GiftReceiptTitle",
                "CmdProtectionScreen", "CmdClassCard", "Balance"
            })
                Assert.True(pos.TryGetProperty(key, out _),
                    $"{lang}.json POS.{key} missing");
        }
    }

    [Fact]
    public void Migration189SeedsTendersAndDrawerPermissionBothProviders()
    {
        foreach (var provider in new[] { "sqlite", "postgresql" })
        {
            var bundle = Read("dba", "mig", provider, "pos_tax.sql");
            Assert.Contains("189_pos_layout_tenders_drawer.sql", bundle);
            Assert.Contains("'KNET'", bundle);
            Assert.Contains("'CARD'", bundle);
            Assert.Contains("POS.DRAWER.OPEN", bundle);
        }
        var permissions = Read("app", "SvcApp", "Permissions.cs");
        Assert.Contains("DrawerOpen = \"POS.DRAWER.OPEN\"", permissions);
    }

    [Fact]
    public void GiftReceiptSuppressesPrices()
    {
        var prn = Read("app", "SvcApp", "InvPrn.cs");
        Assert.Contains("PrintGiftReceipt", prn);
        Assert.Contains("gift: true", prn);
        Assert.Contains("GiftReceiptNote", prn);
    }

    [Fact]
    public void SearchWindowsShowBalanceAndPrice()
    {
        // Item partial search: live stock balance + sale price.
        var ser = Read("app", "Views", "SerWin.xaml.cs");
        Assert.Contains("StockBalanceMap", ser);
        Assert.Contains("\"Balance\"", ser);
        Assert.Contains("PriceList", ser);
        // Customer partial search: ledger balance + points + price tier.
        var party = Read("app", "Views", "PtySrW.cs");
        Assert.Contains("PartyBalanceMap", party);
        Assert.Contains("PartyRow.Balance", party);
        Assert.Contains("PartyRow.Points", party);
        Assert.Contains("PriceTier", party);
        // Protection screen verifies through the real login path.
        var pos = Read("app", "Views", "PosWin.cs");
        Assert.Contains("AppHost.Auth.LoginAsync(CurrentUserId", pos);
        Assert.Contains("PosLoyaltyMath.EarnFor", pos);
    }

    [Fact]
    public void TerminalDefinitionCoversLegibleVideoFields()
    {
        // Tabs: point options / tasks / buying & pricing; fields:
        // sales/returns/exchange invoices, cashbox + closing
        // account, currency, customer group, touch/protection,
        // print (owner definition-window video, legible only).
        var win = Read("app", "Views", "PosTermWin.cs");
        foreach (var field in new[]
        {
            "PosTerm.TabOptions", "PosTerm.TabTasks", "PosTerm.TabBuyingPricing",
            "PosTerm.SalesDocKind", "PosTerm.ReturnDocKind", "PosTerm.ExchangeDocKind",
            "PosTerm.CashAccount", "PosTerm.ClosingAccount", "PosTerm.Currency",
            "PosTerm.CustomerGroup", "PosTerm.TouchButtonWidth",
            "PosTerm.ProtectionEnabled", "PosTerm.ProtectionAutoLock",
            "PosTerm.Printer", "PosTerm.SaleDesign"
        })
            Assert.Contains(field, win);
        var repo = Read("app", "SvcApp", "PosTermRepo.cs");
        Assert.Contains("return_doc_kind", repo);
        Assert.Contains("exchange_doc_kind", repo);
        Assert.Contains("protection_enabled", repo);
        foreach (var provider in new[] { "sqlite", "postgresql" })
        {
            var bundle = Read("dba", "mig", provider, "pos_tax.sql");
            Assert.Contains("190_pos_term_return_exchange_protection.sql", bundle);
            Assert.Contains("191_pos_term_touch_fields_items.sql", bundle);
        }
        // Consumption: exchange kind in the return window,
        // protection options at the till.
        Assert.Contains("ExchangeDocKind ?? terminal?.SalesDocKind",
            Read("app", "Views", "PosReturnWin.cs"));
        var pos = Read("app", "Views", "PosWin.cs");
        Assert.Contains("_protectionAutoLockMinutes", pos);
        Assert.Contains("ProtectionEnabled", pos);
        // Touch enable / groups / POS fields / customized
        // items / design button / New-Edit-Delete.
        foreach (var field in new[]
        {
            "PosTerm.PatternList", "PosTerm.TouchEnabled",
            "PosTerm.ShowItemGroups", "PosTerm.CustomizeItems",
            "PosTerm.PosFields", "PosTerm.PosInvoiceDesign", "Common.Edit"
        })
            Assert.Contains(field, win);
        Assert.Contains("LoadTerminalItems", repo);
        Assert.Contains("SaveTerminalItems", repo);
        Assert.Contains("_touch.TouchEnabled", pos);
        Assert.Contains("_touch.ShowItemGroups", pos);
        Assert.Contains("_assignedItems", pos);
    }

    [Fact]
    public void TerminalHardwarePrintSettingsHaveConsumers()
    {
        // Migration 195 hardware profile in both bundles.
        foreach (var provider in new[] { "sqlite", "postgresql" })
        {
            var bundle = Read("dba", "mig", provider, "pos_tax.sql");
            Assert.Contains("195_pos_terminal_hardware_print.sql", bundle);
            Assert.Contains("receipt_width_mm", bundle);
            Assert.Contains("customer_display_enabled", bundle);
        }
        var repo = Read("app", "SvcApp", "PosTermRepo.cs");
        foreach (var field in new[]
        {
            "ReceiptWidthMm", "AutoPrintReceipt", "DirectPrint",
            "OpenDrawerOnCash", "BarcodePrinterName",
            "CustomerDisplayEnabled", "CustomerDisplayText"
        })
            Assert.Contains(field, repo);
        // Definition window exposes the hardware tab.
        var win = Read("app", "Views", "PosTermWin.cs");
        Assert.Contains("PosTerm.TabHardwarePrint", win);
        Assert.Contains("GetInstalledPrinters", win);
        // Consumers: direct print + named designs in InvPrn,
        // drawer-on-cash + customer display + barcode printer in
        // PosWin, auto-print gate in checkout.
        var prn = Read("app", "SvcApp", "InvPrn.cs");
        Assert.Contains("terminal?.SaleDesignName", prn);
        Assert.Contains("terminal?.ReturnDesignName", prn);
        Assert.Contains("terminal?.GiftDesignName", prn);
        Assert.Contains("DirectPrint: true", prn);
        var pos = Read("app", "Views", "PosWin.cs");
        Assert.Contains("OpenDrawerOnCash", pos);
        Assert.Contains("UpdateCustomerDisplay", pos);
        Assert.Contains("BarcodePrinterName", pos);
        Assert.Contains("terminal?.AutoPrintReceipt",
            Read("app", "Views", "PosCoW.cs"));
    }

    [Fact]
    public void DatWinSidesMirrorByLanguage()
    {
        // Owner correction 2026-12-23: Arabic check+table RIGHT,
        // controls LEFT; English table+check LEFT, controls RIGHT.
        var dat = Read("app", "Views", "DatWin.xaml.cs");
        Assert.Contains("ApplySectionSides", dat);
        Assert.Contains("Grid.SetColumn(RightSection, arabic ? 1 : 0)", dat);
        Assert.Contains("Grid.SetColumn(LeftSection, arabic ? 0 : 1)", dat);
        // Owner final word 2026-12-23: combo fields stay beside
        // the Import/Export buttons; data visible at opening.
        var xaml = Read("app", "Views", "DatWin.xaml");
        Assert.Contains("ImportFormatBox", xaml);
        Assert.Contains("ExportFormatBox", xaml);
        Assert.Contains("WorkAreaCapExempt", dat);
        var baseWin = Read("app", "Views", "BaseWin.cs");
        Assert.Contains("WindowOpenPolicy.SizeFamily.Exempt", baseWin);
        var policy = Read("app", "SvcApp", "WinAct.cs");
        Assert.Contains("case SizeFamily.Exempt:", policy);
        Assert.Contains("w = Math.Min(w, workWidth);", policy);
    }

    [Fact]
    public void PartyCardOnePageFiveButtons()
    {
        var card = Read("app", "Views", "CstCard.cs");
        Assert.DoesNotContain("TabControl", card);
        Assert.Contains("Common.New", card);
        Assert.Contains("Common.Edit", card);
        Assert.Contains("Common.Delete", card);
        Assert.Contains("Common.Cancel", card);
        Assert.Contains("Common.Close", card);
        Assert.Contains("RiskBlacklist", card);
        Assert.Contains("spanPairs: 2", card);
    }

    [Fact]
    public void EntryTablesFirstColumnNameSearchFillsRow()
    {
        // Owner rule 2026-12-23: first column = name search cell;
        // chosen thing appears there and fills the same row.
        var bar = Read("app", "Views", "BarWin.cs");
        Assert.Contains("SearchRowItem", bar);
        Assert.Contains("FillRow(row, match)", bar);
        // Unit cell opens its list in place, never another window.
        Assert.DoesNotContain("SearchRowItem(row, row.Name)", bar);
        var inv = Read("app", "Views", "InvoiceWin.cs");
        Assert.Contains("SerWin.PickItems", inv);
    }


    [Fact]
    public void PosOperatorKeysPriceQuantityUnit()
    {
        // Man 2026-12-30: +number price, *number quantity,
        // /number unit (/ then Enter alone opens the list),
        // permission checked before typing, central unit list.
        var pos = Read("app", "Views", "PosWin.cs");
        Assert.Contains("EditPriceCmd()", pos);
        Assert.Contains("StartShortcutCommand('/')", pos);
        Assert.Contains("Key.Divide", pos);
        Assert.Contains("Key.OemPlus", pos);
        Assert.Contains("PosOperator.TryValue", pos);
        Assert.Contains("MatRepo.UnitsOf(item)", pos);
        Assert.Contains("line.PriceManual = false", pos);
        Assert.Contains("ClampDiscountValues();", pos);
        foreach (var lang in new[] { "En", "Ar", "Fr", "Tr" })
        {
            using var doc = JsonDocument.Parse(
                Read("app", "Resources", "Lang", lang + ".json"));
            var posJson = doc.RootElement.GetProperty("POS");
            foreach (var key in new[]
            {
                "HintQtyCommand", "HintPriceCommand", "HintUnitCommand",
                "HintOperatorApply", "StatusOperatorInvalid",
                "StatusUnitNumberInvalid", "StatusQtySet",
                "StatusPriceSet", "StatusUnitSelected", "StatusSelectLine"
            })
                Assert.True(posJson.TryGetProperty(key, out _),
                    $"{lang}.json POS.{key} missing");
            Assert.Contains("/",
                posJson.GetProperty("ShortcutDetails").GetString());
        }
    }


    [Fact]
    public void PosTaskShortcutsCannotClashOrTakeReservedKeys()
    {
        // Service-layer conflict prevention (comparison with the
        // second team's branch, 2026-12-30): usable shape only,
        // reserved shell/till keys refused, no duplicate task
        // keys, no taking a payment method's key.
        Assert.Equal("Ctrl+4", PosService.CanonicalPosShortcut(" ctrl + 4 "));
        Assert.Equal("F8", PosService.CanonicalPosShortcut("f8"));
        foreach (var reserved in new[]
                 { "F1", "F2", "F3", "F5", "F6", "F7", "F9", "F11", "F12",
                   "A", "5", "Ctrl+A", "Delete", "F13" })
            Assert.Null(PosService.CanonicalPosShortcut(reserved));

        PosTerminalTask Task(string op, string? shortcut) => new()
        { OperationKey = op, Shortcut = shortcut };

        var tasks = new[] { Task("A", "f8"), Task("B", null) };
        PosService.ValidateTerminalTaskShortcuts(tasks, new[] { "Ctrl+5" });
        Assert.Equal("F8", tasks[0].Shortcut);

        Assert.Throws<AppError>(() =>
            PosService.ValidateTerminalTaskShortcuts(
                new[] { Task("A", "F8"), Task("B", "f8") },
                Array.Empty<string?>()));
        Assert.Throws<AppError>(() =>
            PosService.ValidateTerminalTaskShortcuts(
                new[] { Task("A", "Ctrl+5") }, new[] { "Ctrl + 5" }));
        Assert.Throws<AppError>(() =>
            PosService.ValidateTerminalTaskShortcuts(
                new[] { Task("A", "F6") }, Array.Empty<string?>()));
    }

    private static string Read(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        var root = dir?.FullName ?? throw new InvalidOperationException("repo root not found");
        return File.ReadAllText(Path.Combine(root, Path.Combine(parts)));
    }
}
