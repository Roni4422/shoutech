using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Window layout/opening contract (Man 2026-12-30):
///  * top/bottom sections shrink to their fields; in invoices and
///    vouchers (every grid work window) the table is the largest
///    section at open and takes all remaining height;
///  * every window opens in the middle of the screen regardless of
///    the main window's place (saved size/state survive, saved
///    position does not);
///  * work windows are modeless — the ONLY exclusive windows are
///    company creation and backup, which close other work windows
///    and block new ones while they work. Short result dialogs
///    (search/choice/confirm/print preview/file/login) may stay
///    modal; a work window may not hide behind that excuse.
/// </summary>
public sealed class WinLayT
{
    [Fact]
    public void ExclusiveWindowsAreOnlyCompanyCreationAndBackup()
    {
        Assert.True(WindowOpenPolicy.IsExclusiveTypeName("ComWin"));
        Assert.True(WindowOpenPolicy.IsExclusiveTypeName("StpWiz"));
        Assert.True(WindowOpenPolicy.IsExclusiveTypeName("BkpWin"));
        foreach (var name in new[]
                 {
                     "InvoiceWin", "JrnWin", "CshWin", "OptWin", "HelpWin",
                     "MatCard", "PosWin", "DatWin", "MWin", null
                 })
            Assert.False(WindowOpenPolicy.IsExclusiveTypeName(name), name);
    }

    [Fact]
    public void WhileExclusiveWorksOnlyItsOwnFlowMayOpen()
    {
        // No exclusive window: everything opens.
        Assert.True(WindowOpenPolicy.CanOpenWhileExclusive(
            "InvoiceWin", Array.Empty<string>(), null));
        // A work window may not open over backup/company creation.
        Assert.False(WindowOpenPolicy.CanOpenWhileExclusive(
            "InvoiceWin", new[] { "MWin" }, "BkpWin"));
        Assert.False(WindowOpenPolicy.CanOpenWhileExclusive(
            "OptWin", Array.Empty<string>(), "ComWin"));
        // The exclusive flow itself: wizard from the company window,
        // and a short dialog owned by the exclusive window.
        Assert.True(WindowOpenPolicy.CanOpenWhileExclusive(
            "StpWiz", new[] { "ComWin" }, "ComWin"));
        Assert.True(WindowOpenPolicy.CanOpenWhileExclusive(
            "Window", new[] { "BkpWin", "MWin" }, "BkpWin"));
        Assert.True(WindowOpenPolicy.CanOpenWhileExclusive(
            "MWin", Array.Empty<string>(), "BkpWin"));
    }

    [Fact]
    public void CenteredTopLeftIsScreenMiddleAndNeverLeavesWorkArea()
    {
        var (left, top) = WindowOpenPolicy.CenteredTopLeft(
            0, 0, 1920, 1040, 1100, 700);
        Assert.Equal(410, left);
        Assert.Equal(170, top);
        // Second monitor work area offset is honoured.
        var (left2, top2) = WindowOpenPolicy.CenteredTopLeft(
            1920, 40, 1280, 1000, 1280, 1000);
        Assert.Equal(1920, left2);
        Assert.Equal(40, top2);
        // Oversized window pins to the work-area corner (trimmed by caller).
        var (left3, top3) = WindowOpenPolicy.CenteredTopLeft(
            100, 50, 800, 600, 1200, 900);
        Assert.Equal(100, left3);
        Assert.Equal(50, top3);
    }

    [Fact]
    public void GridIsLargestSection_InvoiceRowsAndCentralPass()
    {
        var root = FindRepoRoot();
        var invoice = File.ReadAllText(
            Path.Combine(root, "app", "Views", "InvoiceWin.cs"));
        // Header Auto, lines Star, totals Auto: no star header/totals
        // band stretching with the window and starving the table.
        Assert.Contains(
            "root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // header band",
            invoice);
        Assert.Contains(
            "root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // lines schedule",
            invoice);
        Assert.Contains(
            "root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // totals band",
            invoice);

        var baseWin = File.ReadAllText(
            Path.Combine(root, "app", "Views", "BaseWin.cs"));
        Assert.Contains("ApplyGridDominantLayout", baseWin);
        Assert.Contains("GridWindowWidthFraction = 0.78", baseWin);
        Assert.Contains("GridWindowHeightFraction = 0.84", baseWin);
        Assert.Contains("WindowCentering.CenterOnScreen(this)", baseWin);
    }


    [Fact]
    public void OpeningSize_CardAboutHalfWidth_GridWide_SavedOversizedClamped()
    {
        // Man photo acceptance 2026-12-30: item card hand-resized
        // to about half screen width, full height, "enough like
        // this". Declared 830x560 on 1920x1040 opens ~960 wide.
        var card = WindowOpenPolicy.OpeningSize(
            WindowOpenPolicy.SizeFamily.Card, 830, 560,
            1920, 1040, 660, 360, saved: false);
        Assert.Equal(960, card.Width);
        Assert.Equal(560, card.Height);
        // Small screen: card stays about half, minimum respected.
        var small = WindowOpenPolicy.OpeningSize(
            WindowOpenPolicy.SizeFamily.Card, 830, 560,
            1366, 728, 660, 360, saved: false);
        Assert.True(small.Width <= 1366 * 0.52 + 1, small.Width.ToString());
        Assert.True(small.Height <= 728 * 0.94 + 1);
        // Saved oversized card (old near-fullscreen) clamped;
        // saved narrower kept as left.
        var savedBig = WindowOpenPolicy.OpeningSize(
            WindowOpenPolicy.SizeFamily.Card, 1700, 1000,
            1920, 1040, 660, 360, saved: true);
        Assert.True(savedBig.Width <= 1920 * 0.52 + 1);
        Assert.True(savedBig.Height <= 1040 * 0.94 + 1);
        var savedSmall = WindowOpenPolicy.OpeningSize(
            WindowOpenPolicy.SizeFamily.Card, 700, 500,
            1920, 1040, 660, 360, saved: true);
        Assert.Equal(700, savedSmall.Width);
        // Grid/invoice: wide for the table, never absurd.
        var grid = WindowOpenPolicy.OpeningSize(
            WindowOpenPolicy.SizeFamily.Grid, 1180, 680,
            1920, 1040, 660, 372, saved: false);
        Assert.Equal(1920 * 0.78, grid.Width, 1);
        Assert.Equal(1040 * 0.84, grid.Height, 1);
        var gridSaved = WindowOpenPolicy.OpeningSize(
            WindowOpenPolicy.SizeFamily.Grid, 1900, 1030,
            1920, 1040, 660, 372, saved: true);
        Assert.True(gridSaved.Width <= 1920 * 0.88 + 1);
        Assert.True(gridSaved.Height <= 1040 * 0.92 + 1);
        // Entry/tool and exempt caps.
        var entry = WindowOpenPolicy.OpeningSize(
            WindowOpenPolicy.SizeFamily.Entry, 1600, 1000,
            1920, 1040, 400, 300, saved: false);
        Assert.True(entry.Width <= 1920 * 0.62 + 1);
        Assert.True(entry.Height <= 1040 * 0.88 + 1);
        var exempt = WindowOpenPolicy.OpeningSize(
            WindowOpenPolicy.SizeFamily.Exempt, 900, 860,
            1366, 728, 420, 360, saved: false);
        Assert.Equal(900, exempt.Width);
        Assert.Equal(728, exempt.Height);
    }

    [Fact]
    public void CardWithTabGridIsNotGridDominant()
    {
        var root = FindRepoRoot();
        var baseWin = File.ReadAllText(
            Path.Combine(root, "app", "Views", "BaseWin.cs"));
        Assert.Contains("!IsCardWindow", baseWin);
        Assert.Contains(
            "ContainsOutsideTabs(content, typeof(DataGrid))", baseWin);
        Assert.Contains("WindowOpenPolicy.OpeningSize", baseWin);
    }


    [Fact]
    public void RibbonPopupClosesBeforeWindowShows()
    {
        var root = FindRepoRoot();
        var activator = File.ReadAllText(
            Path.Combine(root, "app", "SvcApp", "WinAct.cs"));
        Assert.Contains("CloseShellRibbonPopups", activator);
        Assert.Contains("ribbon.IsDropDownOpen = false", activator);
        // Every show path closes it first.
        Assert.True(activator.Split("CloseShellRibbonPopups();").Length >= 5);
        var shell = File.ReadAllText(
            Path.Combine(root, "app", "Views", "MWin.xaml.cs"));
        Assert.Contains("RibbonButton.ClickEvent", shell);
        Assert.Contains("RibbonControl.IsDropDownOpen = false", shell);
    }

    [Fact]
    public void SavedPositionIsNotRestored_AndNoCascadeNearShell()
    {
        var root = FindRepoRoot();
        var winPref = File.ReadAllText(
            Path.Combine(root, "app", "SvcApp", "WinPref.cs"));
        Assert.DoesNotContain("rec.Left", winPref);
        Assert.DoesNotContain("rec.Top", winPref);
        Assert.Contains("WindowCentering.CenterOnScreen(window)", winPref);

        var common = File.ReadAllText(Path.Combine(root, "app", "Common.cs"));
        Assert.DoesNotContain("PositionNearShell", common);

        var dlg = File.ReadAllText(
            Path.Combine(root, "app", "SvcApp", "DlgSvc.cs"));
        Assert.DoesNotContain("CenterOwner", dlg);

        // No window anywhere opens centred on its owner: screen
        // centre is the one rule (Man 2026-12-30).
        var offenders = Directory.GetFiles(
                Path.Combine(root, "app"), "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".cs") || f.EndsWith(".xaml"))
            .Where(f => File.ReadAllText(f).Contains("CenterOwner"))
            .Select(Path.GetFileName)
            .ToList();
        Assert.True(offenders.Count == 0,
            "CenterOwner remains in: " + string.Join(", ", offenders));
    }

    [Fact]
    public void CompanyCreationNeverFreezesWizardOrHidesMessageBehindIt()
    {
        // Man 2026-12-31 live defect: Create company froze the
        // wizard unmovable/unclosable and the success message went
        // behind it. Root causes pinned here: ownerless modal
        // dialogs (ShowDialog disables all windows, ownerless can
        // land behind) and creation's synchronous prefix running
        // on the UI thread with no progress.
        var root = FindRepoRoot();
        var dlg = File.ReadAllText(
            Path.Combine(root, "app", "SvcApp", "DlgSvc.cs"));
        Assert.Contains("ResolveOwner(owner)", dlg);
        Assert.Contains("window.IsActive", dlg);
        Assert.DoesNotContain("Owner = owner is { IsVisible: true } ? owner : null", dlg);

        var wiz = File.ReadAllText(
            Path.Combine(root, "app", "Views", "StpWiz.xaml.cs"));
        Assert.Contains("Task.Run(", wiz);
        Assert.Contains("CreateAsync(request, stageProgress)", wiz);
        Assert.DoesNotContain("DlgSvc.Info(null", wiz);
        Assert.DoesNotContain("DlgSvc.Warning(null", wiz);
        Assert.DoesNotContain("DlgSvc.Error(null", wiz);
        Assert.Contains("btnCancel.IsEnabled = !_isSaving", wiz);

        var xaml = File.ReadAllText(
            Path.Combine(root, "app", "Views", "StpWiz.xaml"));
        Assert.Contains("creationProgress", xaml);
        Assert.Contains("barCreation", xaml);

        var company = File.ReadAllText(
            Path.Combine(root, "app", "SvcApp", "Company.cs"));
        Assert.Contains("IProgress<string>? progress", company);
        Assert.Contains("stage={stage} elapsedMs=", company);

        // Schema-lock family (Man 2026-12-31 19:42): login-open
        // of a fully migrated company must not run history DDL,
        // transient locks retry silently with pools cleared and
        // bounded busy timeout, and raw SQLite text never reaches
        // the user.
        var schMig = File.ReadAllText(
            Path.Combine(root, "app", "SvcApp", "SchMig.cs"));
        Assert.Contains("PRAGMA busy_timeout = 5000", schMig);
        Assert.Contains("ClearAllPools", schMig);
        Assert.Contains("ErrorCodes.CompanyDatabaseLocked", schMig);
        Assert.Contains("name='schema_migrations'", schMig);

        var comWin = File.ReadAllText(
            Path.Combine(root, "app", "Views", "ComWin.xaml.cs"));
        Assert.DoesNotContain(": ex.Message;", comWin);

        // DialogResult family (Man 2026-12-31 19:53): the wizard
        // success path sets DialogResult, so every launch site
        // must be modal, the close must never throw, and a
        // post-commit UI error must never surface as creation
        // failure or delete the committed company.
        var mainShVm = File.ReadAllText(
            Path.Combine(root, "app", "VwMdl", "MainShVM.cs"));
        Assert.Contains("wizard.ShowDialog();", mainShVm);
        Assert.DoesNotContain("wizard.Show();", mainShVm);
        Assert.Contains("creationCommitted", wiz);
        Assert.Contains("catch (Exception ex) when (creationCommitted)", wiz);
        Assert.Contains("catch (InvalidOperationException)", wiz);
    }

    [Fact]
    public void NoWorkWindowIsOpenedModal()
    {
        // Work windows that were ShowDialog before 2026-12-30 and
        // must stay modeless. A line naming one of them together
        // with ShowDialog is the defect returning.
        var workWindows = new[]
        {
            "HelpWin", "OptWin", "AbtWin", "EulaWin", "PrnDesWin",
            "BranchCardWin", "GroupOfferWin", "BinWin", "AccCard",
            "MaintenanceHistoryWin", "ApprWin", "CashDrawerOptionsWin",
            "ChkWin", "WhBinWin", "PurchaseAttachmentsWin",
            "SupplierQuotationCompareWin", "SupplierQuotationEntryWin",
            "PurchaseRequisitionWin", "PosReturnWin", "PayRecWin",
            "PosSalesWin", "PosSessionWin", "SetlWin"
        };
        var root = FindRepoRoot();
        var offenders = new List<string>();
        foreach (var file in Directory.GetFiles(
                     Path.Combine(root, "app"), "*.cs",
                     SearchOption.AllDirectories))
        {
            foreach (var line in File.ReadLines(file))
            {
                if (!line.Contains("ShowDialog"))
                    continue;
                foreach (var name in workWindows)
                    if (line.Contains(name))
                        offenders.Add(
                            $"{Path.GetFileName(file)}: {line.Trim()}");
            }
        }
        Assert.True(offenders.Count == 0,
            "Work windows opened modal: " + string.Join(" | ", offenders));
    }

    [Fact]
    public void ExclusiveWindowsOpenThroughTheGate()
    {
        var root = FindRepoRoot();
        var winAct = File.ReadAllText(
            Path.Combine(root, "app", "SvcApp", "WinAct.cs"));
        Assert.Contains("ExclusiveWindowGate.TryEnter", winAct);
        Assert.Contains("ExclusiveWindowGate.AllowOpen", winAct);
        // Backup/company windows are never shown by a bare Show()
        // that would skip the gate: every construction site either
        // goes through ShowModeless or is the shell's cached field
        // shown through it on the next lines.
        foreach (var file in Directory.GetFiles(
                     Path.Combine(root, "app"), "*.cs",
                     SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            if (!text.Contains("new BkpWin"))
                continue;
            Assert.Contains("ShowModeless", text);
            Assert.DoesNotContain("new BkpWin { Owner = this }.ShowDialog()", text);
        }
    }

    [Fact]
    public void GridResizeContract_AncestorsStackScrollAndFill()
    {
        // Man 2026-12-30: tables expand/shrink with the window and
        // never begin mid-window, in every container shape.
        var root = FindRepoRoot();
        var baseWin = File.ReadAllText(
            Path.Combine(root, "app", "Views", "BaseWin.cs"));
        Assert.Contains("NormalizeGridTracks", baseWin);
        Assert.Contains("TransformStackToGrid", baseWin);
        Assert.Contains("HookScrollFill", baseWin);
        Assert.Contains("MakeDockFill", baseWin);
        Assert.Contains("grid.MaxHeight = double.PositiveInfinity",
            baseWin);
        Assert.Contains("SetHorizontalScrollBarVisibility", baseWin);
        // Fill column always exists and its designed minimum is
        // restored on widening (no one-way ratchet to 60).
        Assert.Contains("_fillDesignedMin", baseWin);
        Assert.DoesNotContain("fixedWidth >= available", baseWin);
        // Named residuals no longer freeze their tables.
        var mat = File.ReadAllText(
            Path.Combine(root, "app", "Views", "MatCard.xaml"));
        Assert.DoesNotContain("MinHeight=\"240\" Height=\"260\"", mat);
        var cst = File.ReadAllText(
            Path.Combine(root, "app", "Views", "CstCard.cs"));
        Assert.DoesNotContain("grid.MaxHeight = 140", cst);
        var msg = File.ReadAllText(
            Path.Combine(root, "app", "Views", "MsgWin.cs"));
        Assert.DoesNotContain("_grid.Height = 220", msg);
        foreach (var (file, frozen) in new[]
                 {
                     ("SpecWin.cs", "new GridLength(330)"),
                     ("LoyaltyWin.cs", "new GridLength(190)"),
                     ("InsW.cs", "new GridLength(180)")
                 })
        {
            var text = File.ReadAllText(
                Path.Combine(root, "app", "Views", file));
            Assert.DoesNotContain(frozen, text);
        }
        // Maintenance preview row is star now; its remaining
        // fixed 300 is a field sidebar column, not the table.
        var maint = File.ReadAllText(
            Path.Combine(root, "app", "Views", "MaintWin.cs"));
        Assert.Contains(
            "Height = new GridLength(1, GridUnitType.Star), MinHeight = 140",
            maint);
    }

    [Fact]
    public void SavedColumnLayoutPreservesStarFillUnit()
    {
        // A star fill column saved at its expanded pixel width
        // defeated fill on reopen; the unit now round-trips and
        // legacy pixel records still restore as pixels (the
        // central fill pass re-stars after restore).
        var star = GridLayoutBehavior.SavedWidth(
            new WinPref.ColumnRec
            {
                Key = "Name", Width = 900, Unit = "Star", Weight = 1
            },
            new System.Windows.Controls.DataGridLength(100));
        Assert.Equal(
            System.Windows.Controls.DataGridLengthUnitType.Star,
            star.UnitType);
        var legacy = GridLayoutBehavior.SavedWidth(
            new WinPref.ColumnRec { Key = "Name", Width = 220 },
            new System.Windows.Controls.DataGridLength(100));
        Assert.Equal(
            System.Windows.Controls.DataGridLengthUnitType.Pixel,
            legacy.UnitType);
        Assert.Equal(220, legacy.Value);
    }

    [Fact]
    public void NoRawMessageBoxOrGridCombo_EntityCombosSearchInPlace()
    {
        // Issue 40 (2026-12-31): 652 raw MessageBox.Show calls
        // bypassed the central DlgSvc shape/theme/RTL/safe-default;
        // all converted. The only raw MessageBox left is the
        // pre-shell fatal reporter in App.xaml.cs (root, not app/).
        var root = FindRepoRoot();
        var offenders = Directory
            .EnumerateFiles(Path.Combine(root, "app"), "*.cs",
                SearchOption.AllDirectories)
            .Where(f => File.ReadAllText(f).Contains("MessageBox.Show"))
            .Select(f => Path.GetRelativePath(root, f))
            .ToArray();
        Assert.True(offenders.Length == 0,
            "raw MessageBox.Show bypasses DlgSvc: " +
            string.Join(", ", offenders));

        // No table is a combo, anywhere.
        var gridCombos = Directory
            .EnumerateFiles(Path.Combine(root, "app"), "*.*",
                SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".cs") || f.EndsWith(".xaml"))
            .Where(f => File.ReadAllText(f)
                .Contains("DataGridComboBoxColumn"))
            .ToArray();
        Assert.Empty(gridCombos);

        // Entity-bound combos search in place centrally; fixed
        // choices stay dropdowns (BaseWin.ApplyFieldStyle).
        var baseWin = File.ReadAllText(
            Path.Combine(root, "app", "Views", "BaseWin.cs"));
        Assert.Contains("comboBox.IsEditable = true", baseWin);
        Assert.Contains("comboBox.IsTextSearchEnabled = true", baseWin);
        Assert.Contains("DisplayMemberPath", baseWin);

        // Man live 2026-12-31: DatWin open showed generic
        // navigation error with ribbon still above. Ribbon popup
        // closes at click entry (all direct paths), DatWin opens
        // through WindowActivator, error shows code + real cause.
        var mwin = File.ReadAllText(Path.Combine(
            root, "app", "Views", "MWin.xaml.cs"));
        var click = mwin.IndexOf("private void OnRibbonButtonClick(",
            StringComparison.Ordinal);
        var close = mwin.IndexOf("CloseShellRibbonPopups();", click,
            StringComparison.Ordinal);
        var core = mwin.IndexOf("OnRibbonButtonClickCore(sender, e);",
            click, StringComparison.Ordinal);
        Assert.True(click >= 0 && close > click && close < core,
            "ribbon popup must close before the command runs");
        Assert.Contains("[{info.Code}] {info.Message}", mwin);
        Assert.Contains("WindowActivator.Show(window, this)", mwin);

        // Man live 2026-12-31 20:24: yesterday fast, today
        // freezes. The one-turn settle (25b187b40) blocked input
        // for the whole settle; slices yield to input between
        // Background turns again, grid-dominant layout is not
        // repeated, settle total stays timed in the log.
        Assert.Contains("void RunSlice()", baseWin);
        Assert.DoesNotContain("void RunSlices()", baseWin);
        Assert.Contains("settle-total", baseWin);
        var sliceStart = baseWin.IndexOf("var slices = new Action[]",
            StringComparison.Ordinal);
        var sliceEnd = baseWin.IndexOf("void RunSlice()", sliceStart,
            StringComparison.Ordinal);
        Assert.True(sliceStart >= 0 && sliceEnd > sliceStart);
        Assert.DoesNotContain("ApplyGridDominantLayout();",
            baseWin[sliceStart..sliceEnd]);

        // Man 2026-12-31: window places/sizes recorded in the
        // database, not lost here and there. WinPref geometry
        // lives in company user_preferences (per company/user)
        // or the opaque system DB; legacy prefs.json is
        // migrate-once, never written.
        var winPref = File.ReadAllText(Path.Combine(
            root, "app", "SvcApp", "WinPref.cs"));
        Assert.Contains("PrefDb.SetCompany", winPref);
        Assert.Contains("PrefDb.SetGlobal", winPref);
        Assert.Contains("MigrateLegacyFile", winPref);
        Assert.DoesNotContain("File.WriteAllText", winPref);
        Assert.DoesNotContain("Registry", winPref);
    }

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
