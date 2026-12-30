using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using ShouTech.App.Reporting;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Report designer development 2026-12-18: formula safety,
/// design validation, filters/grouping application, English data
/// exports, per-window-type design targets and encrypted,
/// portable, type-bound design files.
/// </summary>
public sealed class RptDesT
{
    private static ReportRow Row(params (string Key, object? Value)[] cells)
    {
        var row = new ReportRow();
        foreach (var (key, value) in cells)
            row[key] = value;
        return row;
    }

    // ── Formula engine ──────────────────────────────────────────

    [Fact]
    public void Formula_WrongArity_IsRefusedAtCompileTime()
    {
        // Was: compiled, then threw per cell at render and crashed
        // the grid. Now refused while designing.
        Assert.False(CompiledFormula.TryCompile("=ABS([A],[B])", out _));
        Assert.False(CompiledFormula.TryCompile("=IF([A],1)", out _));
        Assert.False(CompiledFormula.TryCompile("=ROUND([A],1,2)", out _));
        Assert.True(CompiledFormula.TryCompile("=ABS([A])", out _));
    }

    [Fact]
    public void Formula_IfAndCoalesce_AreLazy()
    {
        var row = Row(("A", 0m));
        Assert.Equal(0m, CompiledFormula.Compile("=IF([A]=0,0,1/[A])").Evaluate(row));
        Assert.Equal(5m, CompiledFormula.Compile("=COALESCE(5,1/[A])").Evaluate(row));
        Assert.Equal(7m, CompiledFormula.Compile("=COALESCE([Missing],7)").Evaluate(row));
    }

    [Fact]
    public void Formula_PowerAndScientific_HaveNoFloatTail()
    {
        var row = Row();
        Assert.Equal(1.4142135624m,
            CompiledFormula.Compile("=2^0.5").Evaluate(row));
        Assert.Equal(1500m, CompiledFormula.Compile("=1.5E3").Evaluate(row));
        Assert.Null(CompiledFormula.Compile("=(-1)^0.5").Evaluate(row));
    }

    [Fact]
    public void Formula_EditedText_RecomputesWithNewFormula()
    {
        var col = new ReportColumnDef
        {
            FieldKey = "CALC_1", CaptionAR = "Calc",
            ColumnType = ReportColumnType.Formula, FormulaText = "=[A]+1"
        };
        var row = Row(("A", 10m));
        Assert.Equal(11m, col.GetCompiled()!.Evaluate(row));
        col.FormulaText = "=[A]*2";
        // Stale-cache defect: this used to keep returning 11.
        Assert.Equal(20m, col.GetCompiled()!.Evaluate(row));
    }

    [Fact]
    public void Design_ReferenceCycle_IsRefused()
    {
        var def = new ReportDefinition { ReportName = "T", ReportKey = "T" };
        def.Columns.Add(new ReportColumnDef
        {
            FieldKey = "CALC_1", CaptionAR = "A", DisplayOrder = 0,
            ColumnType = ReportColumnType.Formula, FormulaText = "=[CALC_2]+1"
        });
        def.Columns.Add(new ReportColumnDef
        {
            FieldKey = "CALC_2", CaptionAR = "B", DisplayOrder = 1,
            ColumnType = ReportColumnType.Formula, FormulaText = "=[CALC_1]+1"
        });
        Assert.NotNull(ReportDesignValidator.Validate(def));
        var vm = new ReportDesignerVM(def, Guid.Empty, 1);
        Assert.NotNull(vm.ValidateDesign());
    }

    [Fact]
    public void Design_UnknownReference_IsRefusedByValidator()
    {
        var def = new ReportDefinition { ReportName = "T", ReportKey = "T" };
        def.Columns.Add(new ReportColumnDef
        {
            FieldKey = "CALC_1", CaptionAR = "A", DisplayOrder = 0,
            ColumnType = ReportColumnType.Formula, FormulaText = "=[Nope]+1"
        });
        Assert.NotNull(ReportDesignValidator.Validate(def));
    }

    // ── Filters / grouping application ──────────────────────────

    [Fact]
    public void RunApply_FiltersAndGroupingSort_Apply()
    {
        var def = new ReportDefinition { ReportName = "T", ReportKey = "T" };
        def.Filters.Add(new ReportFilterDef
        {
            FilterKey = "Amount", Operator = "GTE", ValueFrom = "100"
        });
        def.Filters.Add(new ReportFilterDef
        {
            FilterKey = "Name", Operator = "CONTAINS", ValueFrom = "a"
        });
        def.Groupings.Add(new ReportGroupingDef
        {
            FieldKey = "City", GroupLevel = 0, SortDirection = "ASC"
        });
        var rows = new[]
        {
            Row(("Name", "Alpha"), ("City", "Kuwait"), ("Amount", 150m)),
            Row(("Name", "Beta"), ("City", "Ahmadi"), ("Amount", 200m)),
            Row(("Name", "Gamma"), ("City", "Ahmadi"), ("Amount", 50m)),
            Row(("Name", "Zed"), ("City", "Ahmadi"), ("Amount", 500m))
        };
        var applied = ReportRunApply.Apply(def, rows);
        Assert.Equal(2, applied.Count);
        Assert.Equal("Beta", applied[0]["Name"]);   // Ahmadi first
        Assert.Equal("Alpha", applied[1]["Name"]);
    }

    [Fact]
    public void RunApply_BetweenFilter_Applies()
    {
        var def = new ReportDefinition { ReportName = "T", ReportKey = "T" };
        def.Filters.Add(new ReportFilterDef
        {
            FilterKey = "Amount", Operator = "BETWEEN",
            ValueFrom = "10", ValueTo = "20"
        });
        var applied = ReportRunApply.Apply(def, new[]
        {
            Row(("Amount", 5m)), Row(("Amount", 15m)), Row(("Amount", 25m))
        });
        Assert.Single(applied);
        Assert.Equal(15m, applied[0]["Amount"]);
    }

    // ── English data exports ────────────────────────────────────

    private static XptServ.ExportModel Model()
    {
        var cols = new List<RptCol>
        {
            new() { Key = "Code", HeaderTextKey = "Code", Type = RptColType.Text },
            new() { Key = "Price", HeaderTextKey = "السعر", Type = RptColType.Money },
            new() { Key = "Empty", HeaderTextKey = "Empty", Type = RptColType.Text }
        };
        var rows = new List<IReadOnlyDictionary<string, object?>>
        {
            new Dictionary<string, object?>
            {
                ["Code"] = "A1", ["Price"] = 2305.7199999999998, ["Empty"] = null
            },
            new Dictionary<string, object?>
            {
                ["Code"] = "A2", ["Price"] = 10.5m, ["Empty"] = ""
            }
        };
        return new XptServ.ExportModel
        {
            ReportKey = "SalesByItem",
            Title = "تقرير المبيعات",
            CompanyName = "Co",
            GeneratedBy = "User",
            FilterSummary = string.Empty,
            Columns = cols,
            Rows = rows,
            Rtl = true,
            Translate = key => key,
            FileName = "SalesByItem"
        };
    }

    [Fact]
    public void CsvExport_EnglishHeaders_OmitsEmptyColumn_ExactDecimals()
    {
        var csv = Encoding.UTF8.GetString(XptServ.RenderCsvBytes(Model()));
        Assert.Contains("Code,Price", csv);
        Assert.DoesNotContain("Empty", csv);
        Assert.DoesNotContain("السعر", csv);
        Assert.Contains("2305.72", csv);
        Assert.DoesNotContain("2305.7199999999998", csv);
    }

    [Fact]
    public void CsvExport_FormulaCellsNeutralized_NumbersUntouched()
    {
        // Issue 41: a name starting with = + - @ must not execute as
        // a spreadsheet formula; genuine numbers stay exact.
        Assert.Equal("'=2+5", XptServ.NeutralizeFormulaCell("=2+5"));
        Assert.Equal("'+cmd", XptServ.NeutralizeFormulaCell("+cmd"));
        Assert.Equal("'-cmd", XptServ.NeutralizeFormulaCell("-cmd"));
        Assert.Equal("'@SUM(A1)", XptServ.NeutralizeFormulaCell("@SUM(A1)"));
        Assert.Equal("'  =2+5", XptServ.NeutralizeFormulaCell("  =2+5"));
        Assert.Equal("-5", XptServ.NeutralizeFormulaCell("-5"));
        Assert.Equal("+3.25", XptServ.NeutralizeFormulaCell("+3.25"));
        Assert.Equal("Acme", XptServ.NeutralizeFormulaCell("Acme"));
        Assert.Equal("", XptServ.NeutralizeFormulaCell(""));
    }

    [Fact]
    public void TxtAndWordExports_CarrySameEnglishShape()
    {
        var txt = Encoding.UTF8.GetString(XptServ.RenderTxtBytes(Model()));
        Assert.Contains("Code\tPrice", txt);
        Assert.Contains("2305.72", txt);

        using var zip = new ZipArchive(
            new MemoryStream(XptServ.RenderWordBytes(Model())), ZipArchiveMode.Read);
        var entry = zip.GetEntry("word/document.xml");
        Assert.NotNull(entry);
        using var reader = new StreamReader(entry!.Open());
        var xml = reader.ReadToEnd();
        Assert.Contains("Price", xml);
        Assert.Contains("2305.72", xml);
        Assert.DoesNotContain("السعر", xml);
    }

    [Fact]
    public void ExcelExport_SheetNameIsEnglish()
    {
        using var zip = new ZipArchive(
            new MemoryStream(XptServ.RenderExcelBytes(Model())), ZipArchiveMode.Read);
        var entry = zip.GetEntry("xl/workbook.xml");
        Assert.NotNull(entry);
        using var reader = new StreamReader(entry!.Open());
        var xml = reader.ReadToEnd();
        Assert.Contains("SalesByItem", xml);
        Assert.DoesNotContain("تقرير", xml);
    }

    // ── Per-window-type targets ─────────────────────────────────

    [Fact]
    public void Registry_EveryTargetHasItsOwnExtension()
    {
        var extensions = PrnTgts.All.Select(t => t.Extension).ToList();
        Assert.Equal(extensions.Count,
            extensions.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        // Owner 2026-12-23: exactly three letters, special to
        // the window type; derived targets too.
        Assert.All(extensions, e =>
        {
            Assert.Equal(4, e.Length);
            Assert.All(e.Skip(1), c => Assert.True(char.IsLetter(c)));
        });
        Assert.Equal(4, PrnTgts.ForWindow("SomeReportWin").Extension.Length);
        Assert.Equal(4, PrnTgts.ForReport("SALES").Extension.Length);
        Assert.Equal(4, DesignFileSvc.ExtensionFor(
            DesignFileSvc.Kind.Report).Length);
        // Cards, vouchers, orders, statements, POS are covered.
        Assert.Contains(PrnTgts.ItemCard, PrnTgts.All);
        Assert.Contains(PrnTgts.ReceiptVoucher, PrnTgts.All);
        Assert.Contains(PrnTgts.SalesOrder, PrnTgts.All);
        Assert.Contains(PrnTgts.CustomerStatement, PrnTgts.All);
        Assert.Contains(PrnTgts.PosInvoice, PrnTgts.All);
    }

    [Fact]
    public void ForWindow_EveryWindowGetsItsOwnTarget()
    {
        Assert.Equal(PrnTgts.ItemCard, PrnTgts.ForWindow("MatCard"));
        Assert.Equal(PrnTgts.SalesInvoice, PrnTgts.ForWindow("InvoiceWin"));
        var a = PrnTgts.ForWindow("SomeReportWin");
        var b = PrnTgts.ForWindow("OtherReportWin");
        Assert.NotEqual(a.Key, b.Key);
        Assert.NotEqual(a.Extension, b.Extension);
        // Deterministic: same window, same extension, any device.
        Assert.Equal(a, PrnTgts.ForWindow("SomeReportWin"));
    }

    [Fact]
    public void Variables_FollowWindowTypeDataset()
    {
        Assert.Contains(PrnVars.ForTarget(PrnTgts.ItemCard),
            v => v.Key == "Barcode");
        Assert.Contains(PrnVars.ForTarget(PrnTgts.ReceiptVoucher),
            v => v.Key == "AmountWords");
        Assert.Contains(PrnVars.ForTarget(PrnTgts.CustomerStatement),
            v => v.Key == "ClosingBalance");
    }

    // ── Encrypted, portable, type-bound design files ────────────

    private static string TempPath(string extension)
        => Path.Combine(Path.GetTempPath(),
            $"shoutech-rptdes-{Guid.NewGuid():N}{extension}");

    [Fact]
    public void InvoiceDesign_RefusedFromVouchers_AcceptedFromInvoice()
    {
        // Owner example: a sales-invoice design opens ONLY through
        // the invoice window — never from Vouchers (سندات).
        var invoicePath = TempPath(PrnTgts.SalesInvoice.Extension);
        var renamedPath = TempPath(PrnTgts.JournalVoucher.Extension);
        try
        {
            Assert.True(DesignFileSvc.ExportForTarget(
                invoicePath, PrnTgts.SalesInvoice, "Invoice design", "{\"v\":1}"));

            // Encrypted at rest: payload is not readable in the file.
            var raw = File.ReadAllBytes(invoicePath);
            Assert.DoesNotContain("Invoice design",
                Encoding.UTF8.GetString(raw));

            Assert.Equal("{\"v\":1}", DesignFileSvc.ImportForTarget(
                invoicePath, PrnTgts.SalesInvoice, out _));
            Assert.Null(DesignFileSvc.ImportForTarget(
                invoicePath, PrnTgts.JournalVoucher, out _));
            Assert.Null(DesignFileSvc.ImportForTarget(
                invoicePath, PrnTgts.ReceiptVoucher, out _));

            // Renaming to the voucher extension does not smuggle it.
            File.Copy(invoicePath, renamedPath);
            Assert.Null(DesignFileSvc.ImportForTarget(
                renamedPath, PrnTgts.JournalVoucher, out _));
        }
        finally
        {
            if (File.Exists(invoicePath)) File.Delete(invoicePath);
            if (File.Exists(renamedPath)) File.Delete(renamedPath);
        }
    }

    public static IEnumerable<object[]> CrossTypePairs()
    {
        yield return new object[] { PrnTgts.ItemCard, PrnTgts.CustomerCard };
        yield return new object[] { PrnTgts.CustomReport, PrnTgts.BarcodeLabel };
        yield return new object[] { PrnTgts.PosReceipt, PrnTgts.PosInvoice };
        yield return new object[] { PrnTgts.CustomerStatement, PrnTgts.SupplierStatement };
        yield return new object[] { PrnTgts.SalesOrder, PrnTgts.PurchaseOrder };
    }

    [Theory]
    [MemberData(nameof(CrossTypePairs))]
    public void Design_RefusedAcrossWindowTypes(PrnTgt ownTarget, PrnTgt otherTarget)
    {
        var path = TempPath(ownTarget.Extension);
        var renamedPath = TempPath(otherTarget.Extension);
        try
        {
            Assert.True(DesignFileSvc.ExportForTarget(
                path, ownTarget, "Design", "{\"v\":2}"));
            Assert.NotNull(DesignFileSvc.ImportForTarget(path, ownTarget, out _));
            Assert.Null(DesignFileSvc.ImportForTarget(path, otherTarget, out _));
            File.Copy(path, renamedPath);
            Assert.Null(DesignFileSvc.ImportForTarget(renamedPath, otherTarget, out _));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(renamedPath)) File.Delete(renamedPath);
        }
    }

    [Fact]
    public void Design_TamperedBytes_AreRefused()
    {
        var path = TempPath(PrnTgts.ItemCard.Extension);
        try
        {
            Assert.True(DesignFileSvc.ExportForTarget(
                path, PrnTgts.ItemCard, "Card", "{\"v\":1}"));
            var bytes = File.ReadAllBytes(path);
            bytes[^5] ^= 0xFF;
            File.WriteAllBytes(path, bytes);
            Assert.Null(DesignFileSvc.ImportForTarget(
                path, PrnTgts.ItemCard, out _));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void Design_PortableAcrossDevicesAndVersions()
    {
        // Application-bound key/format: a file written here reads
        // back in a fresh context (another device / version), and
        // a legacy family file still imports for its kind.
        var path = TempPath(PrnTgts.CustomerCard.Extension);
        var legacyPath = TempPath(".strd");
        try
        {
            Assert.True(DesignFileSvc.ExportForTarget(
                path, PrnTgts.CustomerCard, "Card", "{\"v\":3}"));
            var copyPath = TempPath(PrnTgts.CustomerCard.Extension);
            File.Copy(path, copyPath);
            try
            {
                Assert.Equal("{\"v\":3}", DesignFileSvc.ImportForTarget(
                    copyPath, PrnTgts.CustomerCard, out var name));
                Assert.Equal("Card", name);
            }
            finally
            {
                File.Delete(copyPath);
            }

            Assert.True(DesignFileSvc.Export(
                legacyPath, DesignFileSvc.Kind.Report, "Legacy", "{\"v\":1}"));
            Assert.Equal("{\"v\":1}", DesignFileSvc.Import(
                legacyPath, DesignFileSvc.Kind.Report, out _));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(legacyPath)) File.Delete(legacyPath);
        }
    }

    [Fact]
    public void DesignsFolder_SeedsReadyDesignPerType_EncryptedAndTypeBound()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "shoutech-designs-" + Guid.NewGuid().ToString("N"));
        try
        {
            var seeded = DesignFolderSvc.EnsureSeeded(root);
            Assert.Equal(PrnTgts.All.Count + 3, seeded); // + salesRoll80, posReceiptRoll58, posRoll80
            // Second run never overwrites (user-edited defaults stay).
            Assert.Equal(0, DesignFolderSvc.EnsureSeeded(root));

            foreach (var target in PrnTgts.All)
            {
                var path = DesignFolderSvc.DefaultDesignPath(target, root);
                Assert.True(File.Exists(DesignFolderSvc.ContainerPath(root)), target.Key);
                Assert.EndsWith(target.Extension, path);
                Assert.False(Directory.Exists(Path.Combine(root, "Designs")));
                Assert.False(Directory.Exists(Path.Combine(root, "dsg")));
                // Encrypted at rest, opens only for its own type.
                Assert.NotNull(DesignFolderSvc.LoadSetupForPrint(target, path));
                var other = PrnTgts.All.First(t => t != target);
                Assert.Null(DesignFolderSvc.LoadSetupForPrint(other, path));
                var listed = DesignFolderSvc.ListDesigns(target, root);
                Assert.Contains(listed, c => c.IsShippedDefault);
                // Shipped sample names: English window+paper only.
                Assert.All(listed.Where(c => c.IsShippedDefault),
                    c => Assert.All(c.Name, ch => Assert.True(ch < 128)));
            }
            Assert.Equal("salesA4",
                DesignFolderSvc.SampleNameFor(PrnTgts.SalesInvoice));
            Assert.Contains(DesignFolderSvc.ListDesigns(PrnTgts.SalesInvoice, root),
                c => c.Name == "salesRoll80");
            Assert.Equal("posA4", DesignFolderSvc.SampleNameFor(PrnTgts.PosInvoice));
            Assert.Contains(DesignFolderSvc.ListDesigns(PrnTgts.PosInvoice, root),
                c => c.Name == "posRoll80");
            Assert.Equal("voucherA4",
                DesignFolderSvc.SampleNameFor(PrnTgts.JournalVoucher));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void DesignsFolder_UserDesignSavedAlongside_IsListedOnlyForItsType()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "shoutech-designs-" + Guid.NewGuid().ToString("N"));
        try
        {
            DesignFolderSvc.EnsureSeeded(root);
            Assert.True(DesignFolderSvc.SaveDesign(PrnTgts.SalesInvoice,
                "My invoice",
                DesignFolderSvc.DefaultPayloadFor(PrnTgts.SalesInvoice), root));

            Assert.Contains(DesignFolderSvc.ListDesigns(PrnTgts.SalesInvoice, root),
                c => c.Name == "My invoice");
            Assert.DoesNotContain(DesignFolderSvc.ListDesigns(PrnTgts.JournalVoucher, root),
                c => c.Name == "My invoice");
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
}
