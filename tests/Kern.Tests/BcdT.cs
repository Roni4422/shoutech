using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using ShouTech.App.Common;
using ShouTech.App.Reporting;
using ShouTech.App.Services;
using ShouTech.Domain;
using Xunit;

namespace Kern.Tests
{
    /// <summary>Barcode designer roll sizes are millimetres, never
    /// screen pixels. Presets cover the common adhesive rolls,
    /// custom sizes round-trip through the saved design, and a
    /// design saved before the millimetre fields existed keeps its
    /// physical size instead of being silently resized.</summary>
    public class BcdT
    {
        [Fact]
        public void RollPresets_IncludeOwnerExamplesInMillimetres()
        {
            Assert.Contains(LabelDesign.RollPresets,
                p => p.WidthMm == 25 && p.HeightMm == 38);
            Assert.Contains(LabelDesign.RollPresets,
                p => p.WidthMm == 38 && p.HeightMm == 50);
        }

        [Fact]
        public void CustomRollSize_RoundTripsThroughDesignJson()
        {
            var design = new LabelDesign
            {
                Name = "Custom roll",
                WidthMm = 33.5,
                HeightMm = 47.25
            };

            var loaded = LabelDesign.FromJson(design.ToJson());

            Assert.NotNull(loaded);
            Assert.Equal(33.5, loaded!.WidthMm);
            Assert.Equal(47.25, loaded.HeightMm);
            Assert.Equal(PageSetup.MmToDip(33.5), loaded.Width, 6);
            Assert.Equal(PageSetup.MmToDip(47.25), loaded.Height, 6);
            Assert.Equal(33.5, loaded.ToStyle().WidthMm);
            Assert.Equal(47.25, loaded.ToStyle().HeightMm);
        }

        [Fact]
        public void LegacyDesign_RecoversMillimetresFromScreenUnits()
        {
            // Payload saved before WidthMm/HeightMm existed: only the
            // legacy device-independent size is present.
            var loaded = LabelDesign.FromJson(
                "{\"Version\":1,\"Name\":\"Legacy\",\"Width\":240,\"Height\":150}");

            Assert.NotNull(loaded);
            Assert.Equal(PageSetup.DipToMm(240), loaded!.WidthMm, 6);
            Assert.Equal(PageSetup.DipToMm(150), loaded.HeightMm, 6);
        }

        [Fact]
        public void RollSize_IsClampedToPhysicalRange()
        {
            var design = new LabelDesign { WidthMm = 500, HeightMm = 1 }
                .Normalized();

            Assert.Equal(200, design.WidthMm);
            Assert.Equal(10, design.HeightMm);
        }
        // ---- Free-form designer (v3 port, owner 2026-12-18) ----

        private static LabelDesign SampleDesign() => new()
        {
            Name = "Roll 38x50",
            WidthMm = 38,
            HeightMm = 50,
            ShowCompanyName = true,
            ShowPhone = true,
            ShowClass = true,
            ShowExpiryDate = true,
            ShowPrintDate = true
        };

        [Fact]
        public void StarterElements_CarryEveryShownVariableInMillimetres()
        {
            var design = SampleDesign();
            design.EnsureStarterElements();

            var keys = design.Elements.Select(e => e.FieldKey).ToList();
            Assert.Contains("COMPANY_NAME", keys);
            Assert.Contains("COMPANY_PHONE", keys);
            Assert.Contains("ITEM_NAME", keys);
            Assert.Contains("BARCODE", keys);
            Assert.Contains("SALE_PRICE", keys);
            Assert.Contains("CLASS", keys);
            Assert.Contains("EXPIRY_DATE", keys);
            Assert.Contains("PRINT_DATE", keys);
            Assert.Contains(design.Elements, e => e.Kind == "BARCODE");
            Assert.All(design.Elements, e =>
            {
                Assert.InRange(e.Xmm, 0, design.WidthMm);
                Assert.InRange(e.Ymm, 0, design.HeightMm);
                Assert.True(e.Xmm + e.WidthMm <= design.WidthMm + 0.001);
                Assert.True(e.Ymm + e.HeightMm <= design.HeightMm + 0.001);
            });
            // Idempotent: existing elements are the user's layout.
            var count = design.Elements.Count;
            design.EnsureStarterElements();
            Assert.Equal(count, design.Elements.Count);
        }

        [Fact]
        public void Elements_RoundTripThroughDesignJsonWithMmGeometry()
        {
            var design = SampleDesign();
            design.EnsureStarterElements();
            design.Elements[0].Xmm = 3.5;
            design.Elements[0].Ymm = 4.25;
            design.QuietZoneMm = 2.5;
            design.StockKind = "A4";
            design.SheetRows = 8;
            design.PageMarginLeftMm = 6;

            var loaded = LabelDesign.FromJson(design.ToJson());

            Assert.NotNull(loaded);
            Assert.Equal(LabelDesign.CurrentVersion, loaded!.Version);
            Assert.Equal(design.Elements.Count, loaded.Elements.Count);
            Assert.Equal(3.5, loaded.Elements[0].Xmm);
            Assert.Equal(4.25, loaded.Elements[0].Ymm);
            Assert.Equal(2.5, loaded.QuietZoneMm);
            Assert.Equal("A4", loaded.StockKind);
            Assert.Equal(8, loaded.SheetRows);
            Assert.Equal(6, loaded.PageMarginLeftMm);
            Assert.True(loaded.ShowCompanyName);
            Assert.True(loaded.ShowClass);
            // Print style carries the free-form layout.
            Assert.Equal(loaded.Elements.Count, loaded.ToStyle().Elements.Count);
            Assert.Equal(2.5, loaded.ToStyle().QuietZoneMm);
        }

        [Fact]
        public void LegacyV1Design_ConvertsBarcodeDimensionsToMillimetres()
        {
            var loaded = LabelDesign.FromJson(
                "{\"Version\":1,\"Name\":\"Old\",\"WidthMm\":38,\"HeightMm\":50,"
                + "\"ModuleWidth\":2,\"BarHeight\":44,\"ShowClass\":true}");

            Assert.NotNull(loaded);
            Assert.Equal(PageSetup.DipToMm(2), loaded!.ModuleWidth, 6);
            Assert.Equal(PageSetup.DipToMm(44), loaded.BarHeight, 6);
            Assert.True(loaded.ShowClass);
            loaded.EnsureStarterElements();
            Assert.Contains(loaded.Elements, e => e.FieldKey == "CLASS");
        }

        [Fact]
        public void Variables_ClassAndItemsGroupAreDistinctNeverCategory()
        {
            var keys = LabelDesign.Variables.Select(v => v.Key).ToList();
            Assert.Contains("CLASS", keys);
            Assert.Contains("ITEMS_GROUP", keys);
            Assert.DoesNotContain("CATEGORY", keys);
            foreach (var required in new[]
                     {
                         "COMPANY_NAME", "COMPANY_PHONE", "COMPANY_ADDRESS",
                         "ITEM_NAME", "ITEM_CODE", "BARCODE",
                         "SALE_PRICE", "WHOLESALE_PRICE", "UNIT", "BRAND",
                         "EXPIRY_DATE", "PRODUCTION_DATE", "PRINT_DATE",
                         "CURRENCY"
                     })
                Assert.Contains(required, keys);

            // A design saved with the old key still resolves as class.
            var element = new LabelDesignElement { FieldKey = "CATEGORY" };
            element.Normalize();
            Assert.Equal("CLASS", element.FieldKey);
            Assert.Equal("Juice", LabelDesign.ResolveVariable("CATEGORY",
                new Dictionary<string, string> { ["CLASS"] = "Juice" }));
        }

        [Fact]
        public void TemplateVariables_CompanyItemAndAllPrices()
        {
            var keys = LabelDesign.Variables.Select(v => v.Key).ToList();
            foreach (var required in new[]
                     {
                         "COMPANY_NAME", "COMPANY_ADDRESS", "COMPANY_PHONE",
                         "COMPANY_TAX_NUMBER", "COMPANY_EMAIL", "COMPANY_WEBSITE",
                         "ITEM_NAME", "BARCODE", "UNIT", "COLOR", "SIZE", "MODEL",
                         "SALE_PRICE", "HALF_WHOLESALE_PRICE", "WHOLESALE_PRICE",
                         "PURCHASE_PRICE", "COST_PRICE", "SPECIAL_PRICE"
                     })
                Assert.Contains(required, keys);

            var design = new LabelDesign
            {
                Name = "Prices", WidthMm = 58, HeightMm = 80,
                ShowHalfWholesalePrice = true, ShowPurchasePrice = true,
                ShowCostPrice = true, ShowSpecialPrice = true,
                ShowColor = true, ShowSize = true, ShowModel = true
            };
            design.EnsureStarterElements();
            var fields = design.Elements.Select(e => e.FieldKey).ToList();
            foreach (var key in new[]
                     {
                         "HALF_WHOLESALE_PRICE", "PURCHASE_PRICE", "COST_PRICE",
                         "SPECIAL_PRICE", "COLOR", "SIZE", "MODEL"
                     })
                Assert.Contains(key, fields);
            var loaded = LabelDesign.FromJson(design.ToJson());
            Assert.True(loaded!.ShowHalfWholesalePrice);
            Assert.True(loaded.ShowModel);
        }

        [Fact]
        public void Ean13_CheckDigitAndModulesAreStandard()
        {
            // 5901234123457 is the canonical GS1 example.
            Assert.Equal("5901234123457", Ean13.Normalize("590123412345"));
            Assert.Equal("5901234123457", Ean13.Normalize("5901234123457"));
            var modules = Ean13.EncodeToModules("5901234123457");
            Assert.Equal(95, modules.Length);
            Assert.StartsWith("101", modules);
            Assert.EndsWith("101", modules);
            Assert.Equal("01010", modules.Substring(45, 5));
            Assert.Throws<ArgumentException>(() => Ean13.Normalize("5901234123458"));
            Assert.Throws<ArgumentException>(() => Ean13.Normalize("12345"));
            var design = LabelDesign.FromJson(
                "{\"Version\":4,\"Name\":\"EAN\",\"Symbology\":\"EAN13\",\"WidthMm\":38,\"HeightMm\":25}");
            Assert.Equal(LabelDesign.SymbologyEan13, design!.Symbology);
        }

        [Fact]
        public void ResolveVariable_ValuesWinAndPrintDateFallsBackToToday()
        {
            var values = new Dictionary<string, string>
            {
                ["COMPANY_PHONE"] = "1234",
                ["SALE_PRICE"] = "25.00"
            };
            Assert.Equal("1234", LabelDesign.ResolveVariable("COMPANY_PHONE", values));
            Assert.Equal("25.00", LabelDesign.ResolveVariable("sale_price", values));
            Assert.Equal(string.Empty, LabelDesign.ResolveVariable("BRAND", values));
            Assert.Equal(
                DateTime.Today.ToString("yyyy-MM-dd",
                    System.Globalization.CultureInfo.InvariantCulture),
                LabelDesign.ResolveVariable("PRINT_DATE", values));
        }

        [Fact]
        public void StockCatalog_AndMeasurementUnitsAreMillimetreTrue()
        {
            Assert.Contains(LabelStockCatalog.All,
                p => p.WidthMm == 25 && p.HeightMm == 38 && p.StockKind == "ROLL");
            Assert.Contains(LabelStockCatalog.All,
                p => p.WidthMm == 38 && p.HeightMm == 50 && p.StockKind == "ROLL");
            Assert.Contains(LabelStockCatalog.All, p => p.StockKind == "A4");
            Assert.Equal(25.4, BarcodeMeasurement.ToMillimetres(1, "IN"), 6);
            Assert.Equal(0.0254, BarcodeMeasurement.ToMillimetres(1, "MIL"), 6);
            Assert.Equal(0.53, BarcodeMeasurement.ToMillimetres(0.53, "MM"), 6);
            Assert.Equal(1, BarcodeMeasurement.FromMillimetres(25.4, "IN"), 6);
        }

        [Fact]
        public void Renderer_BuildsLabelAtExactMillimetreSize()
        {
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    var design = SampleDesign();
                    design.EnsureStarterElements();
                    var visual = LabelDesignRenderer.BuildVisual(design,
                        new Dictionary<string, string>
                        {
                            ["ITEM_NAME"] = "Sample",
                            ["BARCODE"] = "6281001234562",
                            ["SALE_PRICE"] = "25.00",
                            ["COMPANY_NAME"] = "Company",
                            ["CLASS"] = "General"
                        });
                    Assert.Equal(PageSetup.MmToDip(38), visual.Width, 6);
                    Assert.Equal(PageSetup.MmToDip(50), visual.Height, 6);
                }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(60)));
            if (failure != null)
                throw new InvalidOperationException("renderer failed", failure);
        }

        // ---- Encrypted, type-bound design files (owner 2026-12-18) ----

        private static string TempDesignPath(string extension)
            => Path.Combine(Path.GetTempPath(),
                $"shoutech-bcd-{Guid.NewGuid():N}{extension}");

        [Fact]
        public void BarcodeDesignFile_EncryptedFreshReadBackAnyDevice()
        {
            var design = SampleDesign();
            design.EnsureStarterElements();
            var path = TempDesignPath(PrnTgts.BarcodeLabel.Extension);
            try
            {
                Assert.Equal(".lbl", PrnTgts.BarcodeLabel.Extension);
                Assert.True(DesignFileSvc.ExportForTarget(path,
                    PrnTgts.BarcodeLabel, design.Name, design.ToJson()));

                // Encrypted at rest: neither the design name nor the
                // payload is readable in the file bytes.
                var bytes = File.ReadAllBytes(path);
                var text = Encoding.UTF8.GetString(bytes);
                Assert.DoesNotContain("Roll 38x50", text);
                Assert.DoesNotContain("COMPANY_NAME", text);
                Assert.DoesNotContain("WidthMm", text);

                // Fresh-context read-back (no device/version state):
                // the application-bound format opens as-is.
                var payload = DesignFileSvc.ImportForTarget(path,
                    PrnTgts.BarcodeLabel, out var name, out var refusal);
                Assert.Equal(DesignFileSvc.Refusal.None, refusal);
                Assert.Equal(design.Name, name);
                var loaded = LabelDesign.FromJson(payload!);
                Assert.NotNull(loaded);
                Assert.Equal(design.Elements.Count, loaded!.Elements.Count);
            }
            finally { if (File.Exists(path)) File.Delete(path); }
        }

        [Fact]
        public void BarcodeDesignFile_TamperAndWrongTypeRefused()
        {
            var design = SampleDesign();
            var path = TempDesignPath(PrnTgts.BarcodeLabel.Extension);
            var renamed = TempDesignPath(PrnTgts.SalesInvoice.Extension);
            var invoiceAsLabel = TempDesignPath(PrnTgts.BarcodeLabel.Extension);
            try
            {
                Assert.True(DesignFileSvc.ExportForTarget(path,
                    PrnTgts.BarcodeLabel, design.Name, design.ToJson()));

                // Renamed to another type's extension: refused.
                File.Copy(path, renamed);
                Assert.Null(DesignFileSvc.ImportForTarget(renamed,
                    PrnTgts.BarcodeLabel, out _, out var refusal));
                Assert.Equal(DesignFileSvc.Refusal.WrongType, refusal);

                // Barcode design opened via the invoice window: refused.
                Assert.Null(DesignFileSvc.ImportForTarget(path,
                    PrnTgts.SalesInvoice, out _, out refusal));
                Assert.Equal(DesignFileSvc.Refusal.WrongType, refusal);

                // Invoice design renamed to .lbl: still refused
                // (embedded target, not just the extension).
                Assert.True(DesignFileSvc.ExportForTarget(renamed,
                    PrnTgts.SalesInvoice, "Invoice", "{\"v\":1}"));
                File.Copy(renamed, invoiceAsLabel, overwrite: true);
                Assert.Null(DesignFileSvc.ImportForTarget(invoiceAsLabel,
                    PrnTgts.BarcodeLabel, out _, out refusal));
                Assert.Equal(DesignFileSvc.Refusal.WrongType, refusal);

                // One flipped ciphertext byte: tamper-evident refusal.
                var bytes = File.ReadAllBytes(path);
                bytes[^20] ^= 0xFF;
                File.WriteAllBytes(path, bytes);
                Assert.Null(DesignFileSvc.ImportForTarget(path,
                    PrnTgts.BarcodeLabel, out _, out refusal));
                Assert.Equal(DesignFileSvc.Refusal.TamperedOrForeign, refusal);
            }
            finally
            {
                foreach (var p in new[] { path, renamed, invoiceAsLabel })
                    if (File.Exists(p)) File.Delete(p);
            }
        }

        [Fact]
        public void StoredPayload_EncryptedAtRestBoundToBarcodeType()
        {
            var payload = SampleDesign().ToJson();
            var stored = DesignFileSvc.ProtectPayload(
                payload, PrnTgts.BarcodeLabel.Key);
            Assert.DoesNotContain("Roll 38x50", stored);
            Assert.Equal(payload, DesignFileSvc.UnprotectPayload(
                stored, PrnTgts.BarcodeLabel.Key));
            // Another design type cannot read it.
            Assert.Null(DesignFileSvc.UnprotectPayload(
                stored, PrnTgts.SalesInvoice.Key));
            // Tampered stored payload is refused.
            var tampered = stored[..^4] + "AAAA";
            Assert.Null(DesignFileSvc.UnprotectPayload(
                tampered, PrnTgts.BarcodeLabel.Key));
            // Legacy plain payloads (older versions) still open.
            Assert.Equal(payload, DesignFileSvc.UnprotectPayload(
                payload, PrnTgts.BarcodeLabel.Key));
        }

        [Fact]
        public void Designer_RibbonSixButtonsAndPrintDesignDropdownWired()
        {
            var root = FindRepoRoot();
            string Read(params string[] parts)
                => File.ReadAllText(Path.Combine(new[] { root }.Concat(parts).ToArray()));

            var nav = Read("app", "SvcApp", "RptNav.cs");
            Assert.Contains("case \"Inventory.DesignBarcode\":", nav);
            Assert.Contains("OpenBarcodeDesigner(owner)", nav);

            var designer = Read("app", "Views", "BcdDesWin.cs");
            foreach (var key in new[]
                     {
                         "Common.New", "Common.Edit", "Common.Delete",
                         "Common.Preview", "BarcodeDesign.SaveDesign",
                         "Common.Close"
                     })
                Assert.Contains($"\"{key}\"", designer);
            Assert.Contains("LabelDesignSurface", designer);
            Assert.Contains("WrongDesignType", designer);
            // General designer palette (owner 2026-12-30): grouped
            // field cubes are dragged onto the canvas and become
            // linked FIELD/BARCODE elements; no checkbox field list
            // or field-picker combo remains the way to add data.
            var surface = Read("app", "Views", "LabelDesignSurface.cs");
            Assert.Contains("FieldCube", surface);
            Assert.Contains("ShouTech.DesignField", surface);
            Assert.Contains("CanvasDrop", surface);
            Assert.Contains("COMPANY_NAME", surface);
            Assert.Contains("ITEM_NAME", surface);
            Assert.DoesNotContain("_fieldPicker", surface);
            Assert.DoesNotContain("FieldGroup(", designer);
            // Designer combo lists the same saved designs.
            Assert.Contains("RefreshDesignsAsync", designer);
            Assert.Contains("DefaultSuffix", designer);

            // Print Barcode + generator: Print dropdown lists saved
            // designs and the chosen/default design actually prints.
            foreach (var file in new[] { "BarWin.cs", "BcdGenWin.cs" })
            {
                var text = Read("app", "Views", file);
                Assert.Contains("ShowPrintDesignsAsync", text);
                Assert.Contains("ListCurrentAsync", text);
                Assert.Contains("LoadDesignAsync", text);
                Assert.Contains("ResolveDefaultAsync", text);
            }
            var gen = Read("app", "Views", "BcdGenWin.cs");
            Assert.Contains("Elements = labelStyle.Elements", gen);
            // Unlimited units: both barcode windows read every
            // unit through the central merged unit list
            // (units_json + barcode mirrors, owner 2026-12-26)
            // with per-unit barcode/price.
            var bar = Read("app", "Views", "BarWin.cs");
            Assert.Contains("MatRepo.UnitsOf(m)", bar);
            Assert.Contains("u.PriceSale", bar);
            Assert.Contains("MatRepo.UnitsOf(item)", gen);
            Assert.Contains("ItemUnits(item)", gen);
            // Designs folder scheme alignment.
            var repo = Read("app", "Rptng", "LabelDesign.cs");
            Assert.Contains("DesignFolderSvc.SaveDesign(PrnTgts.BarcodeLabel", repo);
            Assert.Contains("ReadyEntryNames", repo);
        }


        [Fact]
        public void ReadyDesigns_EnglishNamesEncryptedFilesInDesignsFolder()
        {
            var names = LabelDesignRepo.ReadyDesigns.Select(d => d.Name).ToList();
            Assert.Contains("barcode25x38", names);
            Assert.Contains("barcode38x50", names);
            Assert.All(names, n => Assert.Matches(@"^barcode\d+x\d+$", n));
            Assert.All(LabelDesignRepo.ReadyDesigns, d =>
            {
                Assert.NotEmpty(d.Elements);
                Assert.Contains(d.Elements, e => e.Kind == "BARCODE");
            });

            var folder = Path.Combine(Path.GetTempPath(),
                "shoutech-designs-" + Guid.NewGuid().ToString("N"));
            try
            {
                LabelDesignRepo.EnsureReadyDesignFiles(folder);
                Assert.True(File.Exists(Path.Combine(folder, "dsg.stc")));
                Assert.False(Directory.Exists(Path.Combine(folder, "Designs")));
                foreach (var design in LabelDesignRepo.ReadyDesigns)
                {
                    var choice = DesignFolderSvc.ListDesigns(
                        PrnTgts.BarcodeLabel, folder)
                        .First(c => c.Name == design.Name);
                    var setup = DesignFolderSvc.LoadSetupForPrint(
                        PrnTgts.BarcodeLabel, choice.Path);
                    Assert.NotNull(setup);
                }
                // Shipped ready files in the repo Designs folder
                // import as barcode designs with matching sizes.
                var shipped = Path.Combine(FindRepoRoot(), "dsg", "BARCODE_LABEL");
                foreach (var design in LabelDesignRepo.ReadyDesigns)
                {
                    var path = Path.Combine(shipped, design.Name + ".lbl");
                    Assert.True(File.Exists(path), path);
                    var payload = DesignFileSvc.ImportForTarget(path,
                        PrnTgts.BarcodeLabel, out var name);
                    Assert.Equal(design.Name, name);
                    Assert.Equal(design.WidthMm,
                        LabelDesign.FromJson(payload!)!.WidthMm);
                }
                // Existing entries are never overwritten.
                DesignFolderSvc.SaveDesign(PrnTgts.BarcodeLabel,
                    "barcode25x38", "user copy", folder);
                LabelDesignRepo.EnsureReadyDesignFiles(folder);
                Assert.Contains(DesignFolderSvc.ListDesigns(
                    PrnTgts.BarcodeLabel, folder),
                    c => c.Name == "barcode25x38");
            }
            finally
            {
                if (Directory.Exists(folder))
                    Directory.Delete(folder, recursive: true);
            }
        }

        [Fact]
        public void PrintBarcode_SearchInsertFieldsNeverCombos()
        {
            // Owner 2026-12-25: Print Barcode columns are
            // search-and-insert fields, not combos; inserting an
            // item fills every visible field from its card.
            var bar = File.ReadAllText(Path.Combine(FindRepoRoot(),
                "app", "Views", "BarWin.cs"));
            Assert.DoesNotContain("DataGridComboBoxColumn", bar);
            Assert.DoesNotContain("ComboColumn", bar);
            Assert.Contains("SearchColumn(\"Invoice.Col.Unit\"", bar);
            Assert.Contains("SearchColumn(\"MatCard.Color\"", bar);
            Assert.Contains("SearchColumn(\"MatCard.SizeSpec\"", bar);
            Assert.Contains("SearchColumn(\"Inventory.Barcode\"", bar);
            Assert.Contains("SearchInsertCell", bar);
            Assert.Contains("SrchTok.MatchScore", bar);
            Assert.Contains("SetShowRowNumbers(_scheduleGrid, true)", bar);
            // Man 2026-12-26: header fields + basic buttons, not
            // a bare table with only Close; entering an item in
            // the name cell collapsed the program because the
            // central inference double-wired BarWin's own
            // search-and-insert — BarWin is own-wiring now and
            // its Enter handler is guarded.
            Assert.Contains("WindowButtonKind.PrintableEntry", bar);
            foreach (var key in new[]
                     {
                         "Common.New", "Common.Edit", "Common.Delete",
                         "Common.Cancel", "Common.Preview",
                         "BarcodeTool.Print", "Common.Close"
                     })
                Assert.Contains($"\"{key}\"", bar);
            Assert.Contains("BuildHeader()", bar);
            Assert.Contains("_txtItemName", bar);
            Assert.Contains("_cbDesign", bar);
            Assert.Contains("PreviewLabelsAsync", bar);
            Assert.Contains("BarWin.ScheduleGridEnter", bar);
            var lookup = File.ReadAllText(Path.Combine(FindRepoRoot(),
                "app", "Views", "LookupSuggest.cs"));
            Assert.Contains("\"BarWin\"", lookup);
            // FillRow writes every visible column.
            foreach (var field in new[]
                     {
                         "row.Name = m.Name", "row.Unit =", "row.Color =",
                         "row.Size =", "row.Price =", "row.Barcode =",
                         "row.Copies"
                     })
                Assert.Contains(field, bar);
        }

        [Fact]
        public void DesignLists_MapThroughLongRowDb1005()
        {
            // DB-1005: SQLite INTEGER arrives as Int64, so Dapper
            // cannot build the (int, string, bool) list records
            // directly; both design lists map via a long row.
            var root = FindRepoRoot();
            var label = File.ReadAllText(Path.Combine(root,
                "app", "Rptng", "LabelDesign.cs"));
            var doc = File.ReadAllText(Path.Combine(root,
                "app", "DocDesign.cs"));
            Assert.DoesNotContain("QueryAsync<LabelDesignListItem>", label);
            Assert.DoesNotContain("QueryAsync<DocDesignListItem>", doc);
            foreach (var text in new[] { label, doc })
            {
                Assert.Contains("QueryAsync<ListRow>", text);
                Assert.Contains("public long DesignID { get; set; }", text);
                Assert.Contains("public long IsDefault { get; set; }", text);
                Assert.Contains("checked((int)r.DesignID)", text);
                Assert.Contains("r.IsDefault != 0", text);
            }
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
        [Fact]
        public void ScaleLabel_WeightAndPriceModesWithCheckDigit()
        {
            // 21 | 0123 item code | 01.250 weight-or-total | 0 | check 1
            var weight = new BarcodeTemplate("21", 13, 3, 4, 7, 2, 9, 3, "Weight", true);
            Assert.True(weight.TryParse("2101230125001", out var code, out var qty));
            Assert.Equal("0123", code);
            Assert.Equal(1.250m, qty);
            Assert.False(weight.TryParse("2101230125002", out _, out _)); // bad check
            var price = weight with { Mode = "Price" };
            Assert.True(price.TryParse("2101230125001", out code, out var total));
            Assert.Equal(1.250m, total); // printed total stays exact
        }


        // ---- QR (Ultimate stage 4.4): byte mode, ECC M, v1-10 ----

        // Independent matrix reader for version 1: reads the format
        // bits to learn the mask, unmasks, and walks the zigzag to
        // recover the 26 codewords. This proves placement, masking
        // and format placement against published codeword vectors,
        // not against the encoder's own internals.
        private static byte[] ExtractV1Codewords(bool[,] m)
        {
            Assert.Equal(21, m.GetLength(0));
            var format = 0;
            for (var i = 0; i <= 5; i++) if (m[i, 8]) format |= 1 << i;
            if (m[7, 8]) format |= 1 << 6;
            if (m[8, 8]) format |= 1 << 7;
            if (m[8, 7]) format |= 1 << 8;
            for (var i = 9; i < 15; i++) if (m[8, 14 - i]) format |= 1 << i;
            var data5 = (format ^ 0x5412) >> 10;
            Assert.Equal(0, data5 >> 3);          // level M format bits
            var mask = data5 & 7;

            var function = new bool[21, 21];
            for (var i = 0; i < 21; i++) { function[6, i] = true; function[i, 6] = true; }
            for (var y = 0; y < 9; y++)
                for (var x = 0; x < 9; x++) function[y, x] = true;
            for (var y = 0; y < 9; y++)
                for (var x = 13; x < 21; x++) function[y, x] = true;
            for (var y = 13; y < 21; y++)
                for (var x = 0; x < 9; x++) function[y, x] = true;

            bool MaskBit(int x, int y) => mask switch
            {
                0 => (x + y) % 2 == 0,
                1 => y % 2 == 0,
                2 => x % 3 == 0,
                3 => (x + y) % 3 == 0,
                4 => (y / 2 + x / 3) % 2 == 0,
                5 => (x * y) % 2 + (x * y) % 3 == 0,
                6 => ((x * y) % 2 + (x * y) % 3) % 2 == 0,
                _ => ((x + y) % 2 + (x * y) % 3) % 2 == 0
            };
            var bits = new List<bool>();
            for (var right = 20; right >= 1; right -= 2)
            {
                if (right == 6) right = 5;
                for (var vert = 0; vert < 21; vert++)
                    for (var j = 0; j < 2; j++)
                    {
                        var x = right - j;
                        var y = ((right + 1) & 2) == 0 ? 20 - vert : vert;
                        if (function[y, x]) continue;
                        bits.Add(m[y, x] ^ MaskBit(x, y));
                    }
            }
            Assert.Equal(26 * 8, bits.Count);
            var codewords = new byte[26];
            for (var i = 0; i < bits.Count; i++)
                if (bits[i]) codewords[i / 8] |= (byte)(0x80 >> (i % 8));
            return codewords;
        }

        [Fact]
        public void Qr_HiMatchesPublishedByteModeVector()
        {
            var matrix = QrCode.Encode("Hi", out var version);
            Assert.Equal(1, version);
            // Finder pattern corners and dark module.
            Assert.True(matrix[0, 0] && matrix[0, 6] && matrix[6, 0]);
            Assert.True(matrix[3, 3]);
            Assert.False(matrix[1, 1]);
            Assert.True(matrix[13, 8]);
            // Byte-mode data codewords for "Hi" at v1-M and their
            // Reed-Solomon ECC (algorithm cross-checked against the
            // published HELLO WORLD v1-M vector: data
            // 32 91 11 120 ... -> ECC 196 35 39 119 ...).
            Assert.Equal(
                new byte[]
                {
                    0x40, 0x24, 0x86, 0x90, 236, 17, 236, 17,
                    236, 17, 236, 17, 236, 17, 236, 17,
                    134, 112, 158, 123, 184, 138, 38, 225, 174, 58
                },
                ExtractV1Codewords(matrix));
        }

        [Fact]
        public void Qr_ArabicCarriesEciUtf8Header()
        {
            var matrix = QrCode.Encode("مادة", out var version);
            Assert.Equal(1, version);
            var codewords = ExtractV1Codewords(matrix);
            var bits = string.Concat(codewords.Select(
                b => Convert.ToString(b, 2).PadLeft(8, '0')));
            // ECI mode 0111, designator 26, byte mode 0100,
            // length 8 (UTF-8 bytes), then the UTF-8 payload.
            Assert.StartsWith("011100011010010000001000", bits);
            var payload = new byte[8];
            for (var i = 0; i < 8; i++)
                payload[i] = Convert.ToByte(bits.Substring(24 + i * 8, 8), 2);
            Assert.Equal("مادة", Encoding.UTF8.GetString(payload));
        }

        [Fact]
        public void Qr_VersionBoundariesAndCapacityRefusal()
        {
            Assert.Equal(1, VersionOf(new string('A', 14)));
            Assert.Equal(2, VersionOf(new string('A', 15)));
            Assert.Equal(10, VersionOf(new string('A', QrCode.MaxBytes)));
            var matrix = QrCode.Encode(new string('A', QrCode.MaxBytes), out _);
            Assert.Equal(57, matrix.GetLength(0));
            Assert.Throws<ArgumentException>(
                () => QrCode.Encode(new string('A', QrCode.MaxBytes + 1), out _));
            Assert.Throws<ArgumentException>(() => QrCode.Encode("", out _));
            static int VersionOf(string s) { QrCode.Encode(s, out var v); return v; }
        }

        [Fact]
        public void Qr_DesignSymbologyRoundTripsAndVariableExists()
        {
            var design = LabelDesign.FromJson(
                "{\"Version\":4,\"Name\":\"QR\",\"Symbology\":\"QR\",\"WidthMm\":38,\"HeightMm\":38}");
            Assert.Equal(LabelDesign.SymbologyQr, design!.Symbology);
            Assert.Contains(LabelDesign.Variables, v => v.Key == "GS1_LINK");
            Assert.Contains(LabelDesign.Variables, v => v.Key == "CLASS");
            Assert.Contains(LabelDesign.Variables, v => v.Key == "ITEMS_GROUP");
        }

        [Fact]
        public void Gs1Link_BuildsCanonicalDigitalLinkOnlyForValidGtin()
        {
            Assert.Equal(
                "https://id.gs1.org/01/05901234123457",
                Gs1Link.TryBuild("5901234123457"));
            Assert.Equal(
                "https://id.gs1.org/01/05901234123457/10/LOT-9/21/SN%2F42?17=271231",
                Gs1Link.TryBuild("5901234123457", "LOT-9", "SN/42",
                    new DateOnly(2027, 12, 31)));
            Assert.Null(Gs1Link.TryBuild("5901234123458"));   // bad check digit
            Assert.Null(Gs1Link.TryBuild("ABC-123"));         // not a GTIN
            Assert.Null(Gs1Link.TryBuild("5901234123457", new string('L', 21)));
            Assert.Null(Gs1Link.TryBuild("5901234123457", "lot with space"));
            Assert.Null(Gs1Link.TryBuild(null));
        }

        [Fact]
        public void Designer_GroupUngroupAndGuidesRoundTrip()
        {
            var design = new LabelDesign { WidthMm = 50, HeightMm = 30 };
            var a = new LabelDesignElement { Kind = "TEXT", Text = "A", Xmm = 1, Ymm = 1 };
            var b = new LabelDesignElement { Kind = "FIELD", FieldKey = "ITEM_NAME", Xmm = 1, Ymm = 8 };
            design.Elements.AddRange(new[] { a, b });
            var groupId = design.GroupElements(new[] { a.Id, b.Id });
            Assert.NotEqual(string.Empty, groupId);
            Assert.Equal(groupId, a.GroupId);
            Assert.Equal(groupId, b.GroupId);
            design.GuidesXmm.Add(10);
            design.GuidesYmm.Add(5);
            var back = LabelDesign.FromJson(design.ToJson())!;
            Assert.Equal(2, back.Elements.Count(e => e.GroupId == groupId));
            Assert.Equal(new[] { 10d }, back.GuidesXmm);
            Assert.Equal(new[] { 5d }, back.GuidesYmm);
            Assert.Equal(2, back.UngroupElements(back.Elements.Select(e => e.Id)));
            Assert.All(back.Elements, e => Assert.Equal(string.Empty, e.GroupId));
            Assert.Equal(string.Empty, back.GroupElements(new[] { back.Elements[0].Id }));
        }

        [Fact]
        public void Designer_ReplaceInElementsTextAndFieldKey()
        {
            var design = new LabelDesign { WidthMm = 50, HeightMm = 30 };
            design.Elements.Add(new LabelDesignElement { Kind = "TEXT", Text = "Price: total price" });
            design.Elements.Add(new LabelDesignElement { Kind = "FIELD", FieldKey = "SALE_PRICE" });
            design.Elements.Add(new LabelDesignElement { Kind = "FIELD", FieldKey = "ITEM_NAME" });
            Assert.Equal(2, design.ReplaceInElements("price", "amount"));
            Assert.Equal("amount: total amount", design.Elements[0].Text);
            Assert.Equal("SALE_AMOUNT", design.Elements[1].FieldKey);
            Assert.Equal("ITEM_NAME", design.Elements[2].FieldKey);
            Assert.Equal(0, design.ReplaceInElements("", "x"));
        }

        [Fact]
        public void Designer_RepairClampsDedupesAndClearsOrphans()
        {
            var design = new LabelDesign { WidthMm = 50, HeightMm = 30 };
            var dupId = Guid.NewGuid().ToString("N");
            design.Elements.Add(new LabelDesignElement
                { Id = dupId, Kind = "TEXT", Text = "A", Xmm = 48, Ymm = 28, WidthMm = 20, HeightMm = 6, GroupId = "orphan" });
            design.Elements.Add(new LabelDesignElement
                { Id = dupId, Kind = "TEXT", Text = "B", Xmm = 1, Ymm = 1 });
            design.Elements.Add(new LabelDesignElement { Kind = "FIELD", FieldKey = "" });
            design.Elements.Add(new LabelDesignElement { Kind = "IMAGE", Text = "C:\\logo.png" });
            design.Elements.Add(new LabelDesignElement { Kind = "BARCODE", FieldKey = "" });
            design.GuidesXmm.AddRange(new[] { 10d, 999d });
            var fixes = design.Repair();
            Assert.Contains("unbound-field", fixes);
            Assert.Contains("broken-image", fixes);
            Assert.Contains("barcode-key", fixes);
            Assert.Contains("duplicate-id", fixes);
            Assert.Contains("orphan-group", fixes);
            Assert.Contains("guide-out-of-range", fixes);
            Assert.Equal(3, design.Elements.Count);
            Assert.All(design.Elements, e =>
            {
                Assert.InRange(e.Xmm + e.WidthMm, 0, 50.001);
                Assert.InRange(e.Ymm + e.HeightMm, 0, 30.001);
                Assert.Equal(string.Empty, e.GroupId);
            });
            Assert.Equal(new[] { 10d }, design.GuidesXmm);
            Assert.Equal(design.Elements.Count,
                design.Elements.Select(e => e.Id).Distinct().Count());
        }

        [Fact]
        public void Designer_SurfaceHasMultiSelectGroupFindGuidesRepair()
        {
            var root = FindRepoRoot();
            var surface = File.ReadAllText(Path.Combine(
                root, "app", "Views", "LabelDesignSurface.cs"));
            foreach (var marker in new[]
                     {
                         "_selection", "GroupSelected", "UngroupSelected",
                         "SelectAll", "FindNext", "ReplaceAll",
                         "RepairTemplate", "AddGuide", "ClearGuides",
                         "CanvasMouseDown", "Key.F3", "Key.G"
                     })
                Assert.Contains(marker, surface);
        }

        [Fact]
        public void DesignerFindReplace_TextOnly_FieldCubesNeverRewritten()
        {
            var elements = new List<LabelDesignElement>
            {
                new() { Kind = "TEXT", Text = "Total includes VAT" },
                new() { Kind = "FIELD", FieldKey = "PRICE", Text = "" },
                new() { Kind = "TEXT", Text = "vat number" },
                new() { Kind = "IMAGE", Text = "data:image/png;base64,VAT" }
            };
            // Find wraps and matches text or field key, any case.
            Assert.Equal(0, LabelDesign.FindNextElementIndex(elements, -1, "vat"));
            Assert.Equal(2, LabelDesign.FindNextElementIndex(elements, 0, "VAT"));
            Assert.Equal(0, LabelDesign.FindNextElementIndex(elements, 2, "vat"));
            Assert.Equal(1, LabelDesign.FindNextElementIndex(elements, -1, "price"));
            Assert.Equal(-1, LabelDesign.FindNextElementIndex(elements, -1, "missing"));
            Assert.Equal(-1, LabelDesign.FindNextElementIndex(elements, -1, "  "));

            // Replace-all rewrites TEXT elements only: the PRICE cube
            // and the image payload stay byte-identical.
            Assert.Equal(2, LabelDesign.ReplaceAllText(elements, "vat", "tax"));
            Assert.Equal("Total includes tax", elements[0].Text);
            Assert.Equal("PRICE", elements[1].FieldKey);
            Assert.Equal("tax number", elements[2].Text);
            Assert.Equal("data:image/png;base64,VAT", elements[3].Text);
            Assert.Equal(0, LabelDesign.ReplaceAllText(elements, "", "x"));
        }

    }
}
