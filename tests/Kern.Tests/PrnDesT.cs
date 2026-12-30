using System;
using System.IO;
using System.Linq;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests
{
    /// <summary>Unified print designer: per-window design-file
    /// extensions and import refusal. A design exported for one
    /// window must import only for that window — by extension and
    /// by the target key embedded in the encrypted envelope, so
    /// renaming another window's file does not smuggle it in.</summary>
    public class PrnDesT
    {
        private static string TempPath(string extension)
            => Path.Combine(Path.GetTempPath(), $"shoutech-prndes-{Guid.NewGuid():N}{extension}");

        [Fact]
        public void InvoiceDesign_ImportsOnlyForItsOwnInvoiceKind()
        {
            var salesPath = TempPath(PrnTgts.SalesInvoice.Extension);
            var renamedPath = TempPath(PrnTgts.PurchaseInvoice.Extension);
            try
            {
                Assert.True(DesignFileSvc.ExportForTarget(
                    salesPath, PrnTgts.SalesInvoice, "Sales design", "{\"v\":1}"));

                var payload = DesignFileSvc.ImportForTarget(
                    salesPath, PrnTgts.SalesInvoice, out var name);
                Assert.Equal("{\"v\":1}", payload);
                Assert.Equal("Sales design", name);

                // Another window's extension is refused outright.
                Assert.Null(DesignFileSvc.ImportForTarget(
                    salesPath, PrnTgts.PurchaseInvoice, out _));

                // Renaming the file to the other window's extension
                // still fails: the embedded target key differs.
                File.Copy(salesPath, renamedPath);
                Assert.Null(DesignFileSvc.ImportForTarget(
                    renamedPath, PrnTgts.PurchaseInvoice, out _));
            }
            finally
            {
                if (File.Exists(salesPath)) File.Delete(salesPath);
                if (File.Exists(renamedPath)) File.Delete(renamedPath);
            }
        }

        [Fact]
        public void PosDesign_ImportsOnlyForItsOwnPosWindow()
        {
            var receiptPath = TempPath(PrnTgts.PosReceipt.Extension);
            var renamedPath = TempPath(PrnTgts.PosSessionReport.Extension);
            try
            {
                var setup = PageSetup.ForPaper(PageSetup.PaperThermal80);
                Assert.True(DesignFileSvc.ExportForTarget(
                    receiptPath, PrnTgts.PosReceipt, "POS receipt", setup.ToJson()));

                var payload = DesignFileSvc.ImportForTarget(
                    receiptPath, PrnTgts.PosReceipt, out _);
                Assert.NotNull(PageSetup.FromJson(payload));

                Assert.Null(DesignFileSvc.ImportForTarget(
                    receiptPath, PrnTgts.PosSessionReport, out _));

                File.Copy(receiptPath, renamedPath);
                Assert.Null(DesignFileSvc.ImportForTarget(
                    renamedPath, PrnTgts.PosSessionReport, out _));
            }
            finally
            {
                if (File.Exists(receiptPath)) File.Delete(receiptPath);
                if (File.Exists(renamedPath)) File.Delete(renamedPath);
            }
        }

        [Fact]
        public void PosReportTargets_MapFromBuiltInReportKeys()
        {
            Assert.Equal(PrnTgts.PosCashReport.Key,
                PrnTgts.ForPosReportKey("POS.POSCashReport")?.Key);
            Assert.Equal(PrnTgts.PosPerformanceReport.Key,
                PrnTgts.ForPosReportKey("POS.Performance")?.Key);
            Assert.Equal(PrnTgts.PosSessionReport.Key,
                PrnTgts.ForPosReportKey("POS.ZReport")?.Key);
            Assert.Null(PrnTgts.ForPosReportKey("Inv.StockStatus"));
        }

        [Fact]
        public void ReceiptDesign_RoundTripsPageElementsColumnsAndTerms()
        {
            var design = new RcptDes
            {
                PageSetup = new PageSetup
                {
                    PaperKey = PageSetup.PaperRoll72, Landscape = true,
                    PrinterName = "ReceiptPrinter", Copies = 3, Collate = false,
                    SeparateJobPerCopy = true, PrintCondition = "HasChange",
                    PageName = "Till roll", Direction = "RTL", RollPrinting = true,
                    DesignHeightMm = 1200,
                    BackgroundImageBase64 = Convert.ToBase64String(new byte[] { 1, 2, 3 })
                },
                TermsText = "Terms", ExchangeReturnTerms = "Exchange within 7 days"
            };
            design.Elements.Add(new RcptEl { Kind = "Text", Text = "Own identity" });
            design.Elements.Add(new RcptEl { Kind = "AutoText", VariableKey = "NoSuchVariable" });

            var loaded = RcptDes.FromJson(design.ToJson());
            Assert.NotNull(loaded);
            Assert.Equal(72, loaded!.PageSetup.WidthMm);
            Assert.Equal(280, loaded.PageSetup.HeightMm);
            Assert.Equal(7.2, loaded.PageSetup.SizeCm.WidthCm, 3);
            Assert.Equal(28, loaded.PageSetup.SizeCm.HeightCm, 3);
            Assert.True(loaded.PageSetup.Landscape);
            Assert.Equal("ReceiptPrinter", loaded.PageSetup.PrinterName);
            Assert.False(loaded.PageSetup.Collate);
            Assert.True(loaded.PageSetup.SeparateJobPerCopy);
            Assert.Equal("HasChange", loaded.PageSetup.PrintCondition);
            Assert.Equal("RTL", loaded.PageSetup.Direction);
            Assert.True(loaded.PageSetup.IsRoll);
            Assert.Equal(1200, loaded.PageSetup.DesignHeightMm);
            Assert.NotEmpty(loaded.PageSetup.BackgroundImageBase64);
            Assert.Equal("Exchange within 7 days", loaded.ExchangeReturnTerms);
            // Unknown auto-text variables degrade to free text, never print raw keys.
            Assert.Equal("Text", loaded.Elements[^1].Kind);
            Assert.Contains(loaded.Elements, e => e.Kind == "Items");
            Assert.Contains(loaded.Elements, e => e.Kind == "Summary");
            Assert.Contains(loaded.Elements, e => e.Kind == "Payments");
            Assert.Equal(
                new[] { "LineNo", "Description", "Unit", "Qty", "UnitPrice", "LineTotal" },
                loaded.ItemColumns.Where(c => c.Visible).Select(c => c.FieldKey).ToArray());
            // Nested page setup is readable through the legacy entry point.
            Assert.Equal(PageSetup.PaperRoll72, PageSetup.FromJson(design.ToJson())?.PaperKey);
        }

        [Fact]
        public void ReceiptDesign_LegacyBarePageSetupStillLoads()
        {
            var legacy = PageSetup.ForPaper(PageSetup.PaperRoll48).ToJson();
            var loaded = RcptDes.FromJson(legacy);
            Assert.NotNull(loaded);
            Assert.Equal(48, loaded!.PageSetup.WidthMm);
            Assert.Equal(210, loaded.PageSetup.HeightMm);
            Assert.NotEmpty(loaded.Elements);
        }

        [Fact]
        public void CustomCmSize_AndConditionalPrinting()
        {
            var setup = PageSetup.CustomCm(7.20, 28, landscape: true);
            Assert.Equal(72, setup.WidthMm);
            Assert.Equal(280, setup.HeightMm);
            Assert.True(setup.SizeDip().Width > setup.SizeDip().Height);

            setup.PrintCondition = "ReturnOnly";
            Assert.False(PrintConditions.ShouldPrint(setup,
                new PrintFacts(false, true, false, false, false)));
            Assert.True(PrintConditions.ShouldPrint(setup,
                new PrintFacts(true, false, false, false, false)));
            setup.PrintCondition = "bogus";
            Assert.Equal("Always", setup.Normalized().PrintCondition);
            Assert.True(PrintConditions.ShouldPrint(setup,
                new PrintFacts(false, false, false, false, false)));
        }

        [Fact]
        public void VariableCatalog_CoversReceiptSpec()
        {
            foreach (var key in new[]
                     {
                         "BillNo", "ReferenceNo", "PaymentMethod", "PaymentDetails",
                         "CostCenter", "CreatedBy", "CreatedTime", "DueDate", "Statement",
                         "SalesRep", "TotalQty", "LineDiscount", "Additional", "Rounding",
                         "InvoiceDiscount", "LineCount", "SubTotal", "GrandTotal", "Paid",
                         "Change", "CustomerMobile", "Account", "CompanyContact"
                     })
                Assert.True(RcptVars.IsKnown(key), key);
            Assert.Equal(new[] { "File", "Computer", "System", "User", "Company", "Customer", "Invoice" }, RcptVars.Classes);
        }

        [Fact]
        public void ReportPageSize_RoundTripsThermalAndLabelRolls()
        {
            var thermal = PageSetup.FromReportPageSize("THERMAL80:400", 3, false);
            Assert.Equal(PageSetup.PaperThermal80, thermal.PaperKey);
            Assert.Equal(80, thermal.WidthMm);
            Assert.Equal(400, thermal.HeightMm);

            // Fixed receipt rolls round-trip through the report
            // PageSize string at their preset size, never A4.
            var roll72 = PageSetup.FromReportPageSize(
                PageSetup.ForPaper(PageSetup.PaperRoll72).ToReportPageSize(), 3, false);
            Assert.Equal(PageSetup.PaperRoll72, roll72.PaperKey);
            Assert.Equal(72, roll72.WidthMm);
            Assert.Equal(280, roll72.HeightMm);
            var roll48 = PageSetup.FromReportPageSize("ROLL48X210:210", 3, false);
            Assert.Equal(PageSetup.PaperRoll48, roll48.PaperKey);
            Assert.Equal(48, roll48.WidthMm);
            Assert.Equal(210, roll48.HeightMm);

            var label = PageSetup.FromReportPageSize("LABEL:50x30x3x2.5", 2, false);
            Assert.Equal(PageSetup.PaperLabelRoll, label.PaperKey);
            Assert.Equal(50, label.WidthMm);
            Assert.Equal(30, label.HeightMm);
            Assert.Equal(3, label.LabelColumns);
            Assert.Equal(2.5, label.LabelGapMm);
        }
    }
}
