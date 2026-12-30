using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Microsoft.Win32;
using ShouTech.App.Common;
using ShouTech.App.Configuration;
using ShouTech.App.Reporting;
using ShouTech.App.Reporting.Invoices;
using ShouTech.Domain;

namespace ShouTech.App.Services;

/// <summary>
/// Invoice print / PDF pipeline. Renders a professional bilingual-capable
/// invoice visual then reuses <see cref="RptRend"/> / <see cref="PdfWrt"/>.
/// </summary>
public static class InvPrn
{
    public static void Print(InvDoc doc, string companyName, DocDesign? design = null, string? companyAddress = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var pages = BuildPages(doc, companyName, design, companyAddress,
            PrintSetSvc.ResolveHeader(), ResolveExtras(doc));
        var paginator = new InvDocumentPaginator(pages)
        {
            PageSize = (design?.PageSetup ?? PageSetup.Default()).Normalized().SizeDip()
        };
        var dlg = new PrintDialog();
        int copies = 1;
        try { copies = UsrPref.Load().PrintInvoiceCopies; }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "InvPrn.Print.Copies");
        }
        var setup = (design?.PageSetup ?? PageSetup.Default()).Normalized();
        if (!PrintConditions.ShouldPrint(setup, Facts(doc, change: 0m)))
            return;
        if (setup.Copies > 1)
            copies = setup.Copies;
        PrintSetSvc.ApplyDialogSettings(dlg, copies);
        PrintSetSvc.ApplyPageSetup(dlg, setup);
        if (dlg.ShowDialog() == true)
            PrintJobs(dlg, paginator, JobName(doc.DocNo, setup), copies, setup.SeparateJobPerCopy);
    }

    private static PrintFacts Facts(InvDoc doc, decimal change) => new(
        IsReturn: doc.Kind is InvDocKind.SalesReturn or InvDocKind.PurchaseReturn,
        PaidInFull: doc.RemainingAmount <= 0m && doc.GrandTotal > 0m,
        HasDiscount: doc.LinesDiscountAmount > 0m || doc.Lines.Any(l => l.DiscountPct > 0m),
        HasChange: change > 0m,
        IsCredit: doc.PaymentMethod == InvPaymentMethod.Credit);

    private static string JobName(string docNo, PageSetup setup)
        => string.IsNullOrWhiteSpace(setup.PageName) ? docNo : $"{docNo} - {setup.PageName}";

    /// <summary>One job with CopyCount, or one separate spooler
    /// job per copy when the design asks for it.</summary>
    private static void PrintJobs(PrintDialog dlg, DocumentPaginator paginator,
        string jobName, int copies, bool separateJobPerCopy)
    {
        if (!separateJobPerCopy || copies <= 1)
        {
            dlg.PrintDocument(paginator, jobName);
            return;
        }
        for (var i = 1; i <= copies; i++)
            dlg.PrintDocument(paginator, $"{jobName} ({i}/{copies})");
    }

    /// <summary>Resolves the Options-governed extras for one
    /// document (print settings §3.3): previous/current party
    /// balance from party_ledger (excluding this document's own
    /// rows for "previous") and the posting-user line. Any failure
    /// degrades to no extras — printing never breaks over them.</summary>
    private static PrintSetSvc.PrintExtras? ResolveExtras(InvDoc doc)
    {
        try
        {
            var settings = PrintSetSvc.Load();
            decimal? previous = null, current = null;
            var partyKind = doc.Kind switch
            {
                InvDocKind.SalesInvoice or InvDocKind.SalesReturn or InvDocKind.PosSale => "C",
                InvDocKind.PurchaseInvoice or InvDocKind.PurchaseReturn => "S",
                _ => null
            };
            if ((settings.PrintPreviousBalance || settings.PrintCurrentBalance) &&
                partyKind is not null && doc.PartyId is long partyId)
            {
                var (curr, prev) = PrintSetSvc.PartyBalances(
                    partyKind, partyId, doc.KindCode, doc.DocId);
                if (settings.PrintPreviousBalance) previous = prev;
                if (settings.PrintCurrentBalance) current = curr;
            }
            var postedBy = settings.PrintUserOnInvoice
                ? (!string.IsNullOrWhiteSpace(doc.PostedBy)
                    ? doc.PostedBy
                    : AppState.CurrentUser?.Username)
                : null;
            IReadOnlyList<string>? installmentLines = null;
            if (doc.DocId > 0 && doc.Kind is InvDocKind.SalesInvoice
                or InvDocKind.PurchaseInvoice or InvDocKind.PosSale)
            {
                var lines = PrintSetSvc.InstallmentPrintLines(
                    doc.Kind == InvDocKind.PurchaseInvoice ? "PURCHASE" : "SALES",
                    doc.DocId, doc.CurrencyCode);
                if (lines.Count > 0)
                    installmentLines = lines;
            }
            if (previous is null && current is null
                && string.IsNullOrWhiteSpace(postedBy) && installmentLines is null)
                return null;
            return new PrintSetSvc.PrintExtras(previous, current, postedBy, installmentLines);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "InvPrn.ResolveExtras");
            return null;
        }
    }

    public static void ExportPdf(InvDoc doc, string companyName, DocDesign? design = null, string? companyAddress = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var dlg = new SaveFileDialog
        {
            Filter = "PDF (*.pdf)|*.pdf",
            FileName = $"{doc.DocNo}.pdf"
        };
        if (dlg.ShowDialog() != true) return;

        var pages = BuildPages(doc, companyName, design, companyAddress,
            PrintSetSvc.ResolveHeader(), ResolveExtras(doc));
        var size = (design?.PageSetup ?? PageSetup.Default()).Normalized().SizeDip();
        var jpegs = new List<byte[]>(pages.Count);
        foreach (var visual in pages)
        {
            visual.Measure(size);
            visual.Arrange(new Rect(0, 0, size.Width, size.Height));
            visual.UpdateLayout();
            jpegs.Add(RptRend.RenderJpeg(visual, 94, size));
        }
        PdfWrt.Write(dlg.FileName, jpegs, size.Width * 72.0 / 96.0, size.Height * 72.0 / 96.0);
    }

    /// <summary>Designer preview entry point (InvDesWin): renders a
    /// document through the exact production page builder.</summary>
    public static FrameworkElement BuildPreviewPage(
        InvDoc doc, string companyName, DocDesign design, string? companyAddress = null)
        => BuildPages(doc, companyName, design, companyAddress)[0];

    /// <summary>Every preview page, same split as print/PDF, so a
    /// long document previews numbered page by page (6.9).</summary>
    public static IReadOnlyList<FrameworkElement> BuildPreviewPages(
        InvDoc doc, string companyName, DocDesign design, string? companyAddress = null)
        => BuildPages(doc, companyName, design, companyAddress);

    /// <summary>
    /// Splits a document into sheet pages (Ultimate 6.9): measured
    /// line heights packed greedily, column header on every page,
    /// company/doc header repeated when the design asks, party/meta
    /// on page 1, totals/footer bands only on the last page with at
    /// least one line kept beside them, "n / total" Western digits.
    /// Roll/thermal designs stay one continuous page (receipts are
    /// not sheet-paginated).
    /// </summary>
    private static List<Border> BuildPages(InvDoc doc, string companyName, DocDesign? design,
        string? companyAddress, PrintSetSvc.PrintHeader? header = null,
        PrintSetSvc.PrintExtras? extras = null)
    {
        design ??= DocDesign.BuiltInDefault();
        var setup = (design.PageSetup ?? PageSetup.Default()).Normalized();
        var pageSize = setup.SizeDip();
        if (setup.IsRoll || doc.Lines.Count == 0)
            return new List<Border>
            {
                BuildPage(doc, companyName, design, companyAddress, header, extras,
                    doc.Lines, pageNo: 1, pageCount: 1, lastPage: true)
            };

        double Measure(Border page)
        {
            page.Height = double.NaN;
            page.Measure(new Size(pageSize.Width, double.PositiveInfinity));
            return page.DesiredSize.Height;
        }

        var firstBase = Measure(BuildPage(doc, companyName, design, companyAddress,
            header, extras, Array.Empty<InvLine>(), 1, 1, lastPage: false));
        var nextBase = Measure(BuildPage(doc, companyName, design, companyAddress,
            header, extras, Array.Empty<InvLine>(), 2, 2, lastPage: false));
        var footer = Math.Max(0, Measure(BuildPage(doc, companyName, design,
            companyAddress, header, extras, Array.Empty<InvLine>(), 1, 1,
            lastPage: true)) - firstBase);
        var rowHeights = new double[doc.Lines.Count];
        for (var i = 0; i < doc.Lines.Count; i++)
            rowHeights[i] = Math.Max(1, Measure(BuildPage(doc, companyName, design,
                companyAddress, header, extras, new[] { doc.Lines[i] }, 1, 1,
                lastPage: false)) - firstBase);

        var slices = PackLines(rowHeights,
            pageSize.Height - firstBase, pageSize.Height - nextBase, footer);
        var pages = new List<Border>(slices.Count);
        for (var p = 0; p < slices.Count; p++)
        {
            var (start, count) = slices[p];
            pages.Add(BuildPage(doc, companyName, design, companyAddress, header,
                extras, doc.Lines.GetRange(start, count),
                pageNo: p + 1, pageCount: slices.Count,
                lastPage: p == slices.Count - 1));
        }
        return pages;
    }

    /// <summary>
    /// Pure page packing: greedy rows into the first page's room,
    /// then continuation room; the last page also reserves the
    /// footer band and keeps at least one line with it. A row
    /// taller than a page sits alone (progress, never a loop).
    /// Returns (start, count) slices covering every row once.
    /// </summary>
    internal static List<(int Start, int Count)> PackLines(
        IReadOnlyList<double> rowHeights, double firstRoom, double nextRoom,
        double footerHeight)
    {
        var slices = new List<(int, int)>();
        if (rowHeights.Count == 0)
        {
            slices.Add((0, 0));
            return slices;
        }
        var index = 0;
        while (index < rowHeights.Count)
        {
            var room = slices.Count == 0 ? firstRoom : nextRoom;
            var remaining = 0.0;
            for (var i = index; i < rowHeights.Count; i++)
                remaining += rowHeights[i];
            if (remaining + footerHeight <= room)
            {
                slices.Add((index, rowHeights.Count - index));
                break;
            }
            var used = 0.0;
            var count = 0;
            while (index + count < rowHeights.Count
                   && (count == 0 || used + rowHeights[index + count] <= room))
            {
                used += rowHeights[index + count];
                count++;
            }
            // Never strand the footer alone: if this page would eat
            // every remaining row yet they do not fit with the
            // footer, hold the last row back for the final page.
            if (index + count == rowHeights.Count && count > 1)
                count--;
            slices.Add((index, count));
            index += count;
        }
        return slices;
    }

    private static SolidColorBrush ParseBrush(string? hex, Color fallback)
    {
        if (!string.IsNullOrWhiteSpace(hex))
        {
            try
            {
                return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex.Trim()));
            }
            catch (FormatException ex)
            {
                // An invalid stored color falls back, but never
                // silently: the bad value is catalog-coded so the
                // setting can be found and corrected.
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, $"InvPrn.ParseBrush | Hex={hex.Trim()}");
            }
        }
        return new SolidColorBrush(fallback);
    }

    /// <summary>
    /// Banded page builder (B3): header band (company + optional
    /// address), title/meta, party band, lines band (the design's
    /// columns), totals band (+ tax), then the footer elements the
    /// design enables (amount in words, notes, barcode, signatures).
    /// A null design uses DocDesign.BuiltInDefault — the historic
    /// layout as a design.
    /// </summary>
    private static Border BuildPage(InvDoc doc, string companyName, DocDesign? design, string? companyAddress,
        PrintSetSvc.PrintHeader? header = null, PrintSetSvc.PrintExtras? extras = null,
        IReadOnlyList<InvLine>? lines = null, int pageNo = 1, int pageCount = 1,
        bool lastPage = true)
    {
        lines ??= doc.Lines;
        var firstPage = pageNo == 1;
        design ??= DocDesign.BuiltInDefault();
        var accent = ParseBrush(design.HeaderBackColor, Color.FromRgb(0x51, 0x70, 0x8E));
        var zebra = new SolidColorBrush(Color.FromArgb(0x16, accent.Color.R, accent.Color.G, accent.Color.B));

        var setup = (design.PageSetup ?? PageSetup.Default()).Normalized();
        var pageSize = setup.SizeDip();
        var root = new Border
        {
            Background = Brushes.White,
            Padding = setup.MarginDip(),
            Width = pageSize.Width,
            Height = pageSize.Height
        };
        root.FlowDirection = setup.Direction switch
        {
            "RTL" => FlowDirection.RightToLeft,
            "LTR" => FlowDirection.LeftToRight,
            _ => LangDirSv.GetFlowDirection(AppHost.Localization.GetCurrentLanguage())
        };
        ApplyBackground(root, setup);
        var stack = new StackPanel();
        var pageGrid = new Grid();
        pageGrid.Children.Add(stack);
        root.Child = pageGrid;

        // ── Header band ──
        // When the Options-governed header resolves (print settings,
        // §3.3), it replaces the historic name+address pair: optional
        // logo, then the composed lines (first line = company name).
        // A null header keeps the historic layout byte-for-byte.
        // Continuation pages repeat the company header only when
        // the design's RepeatHeader is on (6.9); the document
        // title/date below always repeat so pages stay identified.
        var showCompany = firstPage || setup.RepeatHeader;
        if (showCompany && header is not null)
        {
            if (header.LogoData is { Length: > 0 } logoBytes)
            {
                try
                {
                    var bitmap = new System.Windows.Media.Imaging.BitmapImage();
                    using (var stream = new System.IO.MemoryStream(logoBytes))
                    {
                        bitmap.BeginInit();
                        bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                        bitmap.StreamSource = stream;
                        bitmap.EndInit();
                    }
                    bitmap.Freeze();
                    stack.Children.Add(new System.Windows.Controls.Image
                    {
                        Source = bitmap,
                        Height = 56,
                        HorizontalAlignment = HorizontalAlignment.Left,
                        Margin = new Thickness(0, 0, 0, 6)
                    });
                }
                catch (Exception ex)
                {
                    AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "InvPrn.BuildPage.Logo");
                }
            }
            for (var i = 0; i < header.Lines.Count; i++)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = header.Lines[i],
                    FontSize = i == 0 ? 18 : 10.5,
                    FontWeight = i == 0 ? FontWeights.Bold : FontWeights.Normal,
                    Foreground = i == 0 ? accent : Brushes.Black,
                    Opacity = i == 0 ? 1 : 0.8,
                    TextWrapping = TextWrapping.Wrap
                });
            }
        }
        else if (showCompany)
        {
            stack.Children.Add(new TextBlock
            {
                Text = companyName,
                FontSize = 18,
                FontWeight = FontWeights.Bold,
                Foreground = accent
            });
            if (design.ShowCompanyAddress && !string.IsNullOrWhiteSpace(companyAddress))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = companyAddress,
                    FontSize = 10.5,
                    Opacity = 0.8,
                    TextWrapping = TextWrapping.Wrap
                });
            }
        }
        stack.Children.Add(new TextBlock
        {
            Text = $"{doc.KindCode}  {doc.DocNo}",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 4, 0, 0)
        });
        stack.Children.Add(new TextBlock
        {
            Text = NumFmt.FormatDate(doc.DocDate),
            FontSize = 12,
            Opacity = 0.8,
            Margin = new Thickness(0, 0, 0, 12)
        });

        // ── Party band ──
        if (firstPage && design.ShowPartyBlock && !string.IsNullOrWhiteSpace(doc.PartyName + doc.PartyCode))
        {
            stack.Children.Add(new TextBlock
            {
                Text = $"{doc.PartyCode}  {doc.PartyName}",
                FontSize = 13,
                Margin = new Thickness(0, 0, 0, 8)
            });
            // Options-governed balance lines (§3.3): previous =
            // party_ledger balance before this document, current =
            // including it; resolved by ResolveExtras, formatted by
            // the program-wide NumFmt.
            if (extras?.PreviousBalance is { } previousBalance)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = $"Previous balance: {NumFmt.FormatMoney(previousBalance)} {doc.CurrencyCode}",
                    FontSize = 11,
                    Opacity = 0.85,
                    Margin = new Thickness(0, 0, 0, 2)
                });
            }
            if (extras?.CurrentBalance is { } currentBalance)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = $"Current balance: {NumFmt.FormatMoney(currentBalance)} {doc.CurrencyCode}",
                    FontSize = 11,
                    Opacity = 0.85,
                    Margin = new Thickness(0, 0, 0, 8)
                });
            }
        }

        // ── Document meta band ──
        if (firstPage && design.ShowDocMeta)
        {
            var meta = new List<string>();
            if (!string.IsNullOrWhiteSpace(doc.WarehouseName)) meta.Add($"Warehouse: {doc.WarehouseName}");
            if (!string.IsNullOrWhiteSpace(doc.TargetWarehouseName)) meta.Add($"To: {doc.TargetWarehouseName}");
            if (!string.IsNullOrWhiteSpace(doc.Reference)) meta.Add($"Ref: {doc.Reference}");
            if (!string.IsNullOrWhiteSpace(doc.BranchName)) meta.Add($"Branch: {doc.BranchName}");
            if (!string.IsNullOrWhiteSpace(doc.SalesRepName)) meta.Add($"Sales rep: {doc.SalesRepName}");
            meta.Add($"Currency: {doc.CurrencyCode}");
            stack.Children.Add(new TextBlock
            {
                Text = string.Join("    ", meta),
                FontSize = 11,
                Opacity = 0.8,
                Margin = new Thickness(0, 0, 0, 8)
            });
        }

        // ── Lines band ──
        var columns = design.Columns.Where(c => c.Visible).ToList();
        if (columns.Count == 0)
            columns = DocDesign.DefaultColumns();
        var grid = new Grid();
        foreach (var col in columns)
            grid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(Math.Max(0.1, col.Width), GridUnitType.Star)
            });

        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var c = 0; c < columns.Count; c++)
        {
            var h = new TextBlock
            {
                Text = columns[c].Caption,
                FontWeight = FontWeights.Bold,
                Padding = new Thickness(4),
                Background = accent,
                Foreground = Brushes.White,
                TextAlignment = DocDesign.IsNumericField(columns[c].FieldKey)
                    ? TextAlignment.Right : TextAlignment.Left
            };
            Grid.SetColumn(h, c);
            Grid.SetRow(h, 0);
            grid.Children.Add(h);
        }

        var rowIndex = 1;
        foreach (var line in lines)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var c = 0; c < columns.Count; c++)
            {
                var cell = new TextBlock
                {
                    Text = DocDesign.FormatLineValue(line, columns[c].FieldKey),
                    Padding = new Thickness(4),
                    Background = rowIndex % 2 == 0 ? zebra : Brushes.Transparent,
                    TextAlignment = DocDesign.IsNumericField(columns[c].FieldKey)
                        ? TextAlignment.Right : TextAlignment.Left
                };
                Grid.SetRow(cell, rowIndex);
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }
            rowIndex++;
        }
        stack.Children.Add(grid);

        // ── Totals/footer bands: last page only (6.9) ──
        IReadOnlyList<string> taxLines = design.ShowTaxBlock
            ? TaxStatementLines(doc) : Array.Empty<string>();
        if (lastPage)
        {
        var totalsText = design.ShowTaxBlock
            ? $"Subtotal: {NumFmt.FormatMoney(doc.Subtotal)}" +
              (taxLines.Count > 0
                  ? "    " + string.Join("    ", taxLines)
                  : $"    Tax: {NumFmt.FormatMoney(doc.TaxAmount)}") +
              $"    Total: {NumFmt.FormatMoney(doc.GrandTotal)} {doc.CurrencyCode}"
            : $"Total: {NumFmt.FormatMoney(doc.GrandTotal)} {doc.CurrencyCode}";
        stack.Children.Add(new TextBlock
        {
            Text = totalsText,
            FontSize = 13,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 16, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Right
        });

        if (design.ShowAmountInWords)
        {
            stack.Children.Add(new TextBlock
            {
                Text = AmountWordsFor(doc),
                FontSize = 11,
                FontStyle = FontStyles.Italic,
                Margin = new Thickness(0, 8, 0, 0),
                TextWrapping = TextWrapping.Wrap
            });
        }

        if (design.ShowNotes && !string.IsNullOrWhiteSpace(doc.Notes))
        {
            stack.Children.Add(new TextBlock
            {
                Text = doc.Notes,
                FontSize = 11,
                Opacity = 0.75,
                Margin = new Thickness(0, 12, 0, 0),
                TextWrapping = TextWrapping.Wrap
            });
        }

        // ── Barcode element: the document number as Code-128 (the
        // repo's encoder; QR has no encoder in the repo and is not
        // faked — see SERVICES_GAP_INVENTORY). ──
        if (design.ShowBarcode && !string.IsNullOrWhiteSpace(doc.DocNo))
        {
            var barcodeStack = new StackPanel { Margin = new Thickness(0, 16, 0, 0) };
            barcodeStack.Children.Add(Code128.BuildVisual(doc.DocNo, moduleWidth: 1.6, barHeight: 40));
            barcodeStack.Children.Add(new TextBlock
            {
                Text = doc.DocNo,
                FontSize = 10,
                Margin = new Thickness(12, 2, 0, 0)
            });
            stack.Children.Add(barcodeStack);
        }

        // ── Signature blocks ──
        if (design.ShowSignatures)
        {
            var sigGrid = new Grid { Margin = new Thickness(0, 36, 0, 0) };
            for (var c = 0; c < 3; c++)
                sigGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            string[] labels = { "Prepared by", "Approved by", "Received by" };
            for (var c = 0; c < labels.Length; c++)
            {
                var cell = new StackPanel { Margin = new Thickness(0, 0, 24, 0) };
                cell.Children.Add(new Border { Height = 1, Background = Brushes.Gray });
                cell.Children.Add(new TextBlock
                {
                    Text = labels[c],
                    FontSize = 10.5,
                    Opacity = 0.8,
                    Margin = new Thickness(0, 4, 0, 0)
                });
                Grid.SetColumn(cell, c);
                sigGrid.Children.Add(cell);
            }
            stack.Children.Add(sigGrid);
        }

        // ── Advanced installment schedule (migration 217) ──
        if (extras?.InstallmentLines is { Count: > 0 } installmentLines)
        {
            foreach (var line in installmentLines)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = line,
                    FontSize = 11,
                    Opacity = 0.9,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2, 0, 0)
                });
            }
        }

        // ── Posting-user line (Options-governed, §3.3) ──
        if (!string.IsNullOrWhiteSpace(extras?.PostedBy))
        {
            stack.Children.Add(new TextBlock
            {
                Text = $"Posted by: {extras.PostedBy}",
                FontSize = 10,
                Opacity = 0.7,
                Margin = new Thickness(0, 18, 0, 0)
            });
        }

        }

        // Page number on every sheet page when the design asks;
        // Western digits always (Man).
        if (setup.ShowPageNumbers)
        {
            stack.Children.Add(new TextBlock
            {
                Text = string.Create(CultureInfo.InvariantCulture,
                    $"{pageNo} / {pageCount}"),
                FontSize = 10,
                Opacity = 0.7,
                Margin = new Thickness(0, 12, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center
            });
        }

        // Linked field cubes dragged in the general designer:
        // absolute millimetre elements over the banded page,
        // resolved from the real document/company at print time.
        if (design.Elements is { Count: > 0 })
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["COMPANY_NAME"] = companyName,
                ["COMPANY_ADDRESS"] = companyAddress ?? string.Empty,
                ["DOC_NO"] = doc.DocNo,
                ["DOC_DATE"] = NumFmt.FormatDate(doc.DocDate),
                ["PARTY_NAME"] = doc.PartyName,
                ["PARTY_CODE"] = doc.PartyCode,
                ["WAREHOUSE"] = doc.WarehouseName,
                ["CURRENCY"] = doc.CurrencyCode,
                ["REFERENCE"] = doc.Reference,
                ["SALES_REP"] = doc.SalesRepName,
                ["SUBTOTAL"] = NumFmt.FormatMoney(doc.Subtotal),
                ["TAX_AMOUNT"] = NumFmt.FormatMoney(doc.TaxAmount),
                ["GRAND_TOTAL"] = NumFmt.FormatMoney(doc.GrandTotal),
                ["AMOUNT_WORDS"] = AmountWordsFor(doc),
                ["NOTES"] = doc.Notes ?? string.Empty,
                ["PAGE_NO"] = pageNo.ToString(CultureInfo.InvariantCulture),
                ["BARCODE"] = doc.DocNo
            };
            var overlay = new Canvas { IsHitTestVisible = false };
            foreach (var element in design.Elements.Where(e => e.Visible))
            {
                element.Normalize();
                FrameworkElement visual;
                if (element.Kind == "BARCODE")
                {
                    visual = Code128.BuildVisual(
                        values.TryGetValue(element.FieldKey, out var code) && code.Length > 0 ? code : doc.DocNo,
                        moduleWidth: 1.6, barHeight: Math.Max(12, PageSetup.MmToDip(element.HeightMm)));
                }
                else if (element.Kind == "LINE")
                {
                    visual = new Border { Background = Brushes.Black, Height = Math.Max(1, PageSetup.MmToDip(element.HeightMm)) };
                }
                else if (element.Kind == "RECTANGLE")
                {
                    visual = new Border { BorderBrush = Brushes.Black, BorderThickness = new Thickness(1) };
                }
                else
                {
                    visual = new TextBlock
                    {
                        Text = element.Kind == "TEXT"
                            ? element.Text
                            : values.TryGetValue(element.FieldKey, out var value) ? value : string.Empty,
                        FontFamily = new FontFamily(element.Font),
                        FontSize = element.FontSize * 96 / 72,
                        FontWeight = element.Bold ? FontWeights.Bold : FontWeights.Normal,
                        TextWrapping = TextWrapping.Wrap,
                        TextAlignment = element.Alignment switch
                        {
                            "Left" => TextAlignment.Left,
                            "Right" => TextAlignment.Right,
                            _ => TextAlignment.Center
                        }
                    };
                }
                visual.Width = PageSetup.MmToDip(element.WidthMm);
                visual.Height = PageSetup.MmToDip(element.HeightMm);
                Canvas.SetLeft(visual, PageSetup.MmToDip(element.Xmm));
                Canvas.SetTop(visual, PageSetup.MmToDip(element.Ymm));
                overlay.Children.Add(visual);
            }
            pageGrid.Children.Add(overlay);
        }

        return root;
    }

    // ---------------------------------------------------------------
    // POS receipt (Build POS 066): the till's thermal-width receipt —
    // store, bill, cashier/session, lines, totals, every tender and
    // the change. Direction follows the active language (LangDirSv),
    // so an Arabic till prints a fully RTL receipt. Labels come from
    // the POS.* language keys, never literals.
    // ---------------------------------------------------------------

    public static void PrintPosReceipt(
        InvDoc doc, IReadOnlyList<ShouTech.Domain.Entities.PosTender> tenders,
        decimal change, string companyName, string? sessionNo, string? cashier,
        ShouTech.Domain.Entities.PosSettings? settings = null,
        PosTermRepo.PosTermRec? terminal = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(tenders);
        settings ??= new ShouTech.Domain.Entities.PosSettings();
        if (terminal is not null)
            settings.ReceiptWidthMm = Math.Clamp(terminal.ReceiptWidthMm, 40, 120);
        // Unified print designer: the stored POS receipt design
        // (page setup + elements + items columns + terms) governs
        // the receipt; without one the Options receipt settings
        // keep their historic behavior with default elements.
        var design = PrintSetSvc.LoadTargetReceiptDesign(
            doc.Kind == InvDocKind.SalesReturn ? terminal?.ReturnDesignName : terminal?.SaleDesignName);
        var setup = design?.PageSetup;
        if (setup is not null && !PrintConditions.ShouldPrint(setup, Facts(doc, change)))
            return;
        var visual = BuildReceiptPage(doc, tenders, change, companyName, sessionNo, cashier, settings, design, useDesignPage: design is not null);
        var paginator = new InvDocumentPaginator(visual)
        {
            PageSize = setup?.SizeDip() ?? new Size(MmToDip(settings.ReceiptWidthMm), 1123)
        };
        var dlg = new PrintDialog();
        PrintSetSvc.ApplyDialogSettings(dlg, setup?.Copies ?? 1);
        if (setup is not null)
            PrintSetSvc.ApplyPageSetup(dlg, setup);
        // Terminal hardware profile wins: its receipt printer is
        // selected, and direct print sends the job with no dialog
        // (Microsoft/Odoo till pattern); a missing printer falls
        // back to the dialog so the sale is never lost silently.
        var direct = terminal is { DirectPrint: true }
            && PrintSetSvc.SelectPrinter(dlg, terminal.PrinterName);
        if (direct || dlg.ShowDialog() == true)
            PrintJobs(dlg, paginator,
                setup is null ? doc.DocNo : JobName(doc.DocNo, setup),
                setup?.Copies ?? 1, setup?.SeparateJobPerCopy ?? false);
    }

    private static string L(string key, string fallback)
    {
        var value = AppHost.Localization.GetString("POS." + key);
        return string.IsNullOrWhiteSpace(value) || value == "POS." + key ? fallback : value;
    }

    /// <summary>Per-tax print lines (Ultimate 11.21/11.22): every
    /// tax named with rate, base and amount from the same
    /// InvDoc.TaxStatement the screen shows. Empty when the
    /// document carries no tax.</summary>
    private static ReadOnlyCollection<string> TaxStatementLines(InvDoc doc)
    {
        IReadOnlyList<TaxSvc.TaxCodeRec> codes;
        try { codes = TaxSvc.LoadCodes(doc.DocDate, doc.TaxProgramCode); }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "InvPrn.TaxStatementLines");
            codes = Array.Empty<TaxSvc.TaxCodeRec>();
        }
        return doc.TaxStatement(code => codes.FirstOrDefault(x =>
                string.Equals(x.Code, code, StringComparison.OrdinalIgnoreCase))?.Name)
            .Select(r => $"{r.Name} {r.Rate.ToString("0.##", CultureInfo.InvariantCulture)}%: " +
                $"{NumFmt.FormatMoney(r.TaxableBase)} = {NumFmt.FormatMoney(r.Amount)}")
            .ToList()
            .AsReadOnly();
    }

    private static string VarLabel(string variableKey)
    {
        var value = AppHost.Localization.GetString("PrnDes.Var" + variableKey);
        return string.IsNullOrWhiteSpace(value) || value == "PrnDes.Var" + variableKey
            ? variableKey : value;
    }

    private static double MmToDip(int mm) => mm * 96.0 / 25.4;

    /// <summary>Gift receipt (POS layout, 2026-12-17): the same
    /// thermal page with every price, discount, tax, total and
    /// tender suppressed — quantities and items only, so the
    /// recipient can exchange without seeing what was paid. It is a
    /// print of an existing/current sale, never a posting path.</summary>
    public static void PrintGiftReceipt(
        InvDoc doc, string companyName, string? sessionNo, string? cashier,
        ShouTech.Domain.Entities.PosSettings? settings = null,
        PosTermRepo.PosTermRec? terminal = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        settings ??= new ShouTech.Domain.Entities.PosSettings();
        if (terminal is not null)
            settings.ReceiptWidthMm = Math.Clamp(terminal.ReceiptWidthMm, 40, 120);
        var design = PrintSetSvc.LoadTargetReceiptDesign(terminal?.GiftDesignName);
        var setup = design?.PageSetup;
        var visual = BuildReceiptPage(doc,
            Array.Empty<ShouTech.Domain.Entities.PosTender>(), 0m,
            companyName, sessionNo, cashier, settings, design,
            useDesignPage: design is not null, gift: true);
        var paginator = new InvDocumentPaginator(visual)
        {
            PageSize = setup?.SizeDip() ?? new Size(MmToDip(settings.ReceiptWidthMm), 1123)
        };
        var dlg = new PrintDialog();
        PrintSetSvc.ApplyDialogSettings(dlg, setup?.Copies ?? 1);
        if (setup is not null)
            PrintSetSvc.ApplyPageSetup(dlg, setup);
        // Terminal hardware profile wins: its receipt printer is
        // selected, and direct print sends the job with no dialog
        // (Microsoft/Odoo till pattern); a missing printer falls
        // back to the dialog so the sale is never lost silently.
        var direct = terminal is { DirectPrint: true }
            && PrintSetSvc.SelectPrinter(dlg, terminal.PrinterName);
        if (direct || dlg.ShowDialog() == true)
            PrintJobs(dlg, paginator,
                setup is null ? doc.DocNo : JobName(doc.DocNo, setup),
                setup?.Copies ?? 1, setup?.SeparateJobPerCopy ?? false);
    }

    /// <summary>Resolves every catalog variable for one receipt.
    /// Values are formatted through NumFmt (Western digits always);
    /// an empty value suppresses its auto-text element.</summary>
    private static Dictionary<string, string> ReceiptValues(
        InvDoc doc, IReadOnlyList<ShouTech.Domain.Entities.PosTender> tenders,
        decimal change, string companyName, string? sessionNo, string? cashier,
        ShouTech.Domain.Entities.PosSettings settings, RcptDes design)
    {
        PrintSetSvc.CompanyProfileRec? profile = null;
        try { profile = PrintSetSvc.LoadProfile(); }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "InvPrn.ReceiptValues.Profile");
        }
        string Money(decimal v) => NumFmt.FormatMoney(v) + " " + doc.CurrencyCode;
        var paid = tenders.Sum(t => Math.Abs(t.Amount));
        if (paid == 0m) paid = doc.PaidAmount;
        var lineDiscount = doc.Lines.Sum(l =>
            decimal.Round(l.Qty * l.UnitPrice * l.DiscountPct / 100m, 4, MidpointRounding.AwayFromZero));
        var rounded = decimal.Round(doc.GrandTotal, NumFmt.Current.PriceDigits, MidpointRounding.AwayFromZero);
        var contact = string.Join("  ",
            new[] { profile?.Address, profile?.Phone, profile?.Mobile, profile?.Email }
                .Where(v => !string.IsNullOrWhiteSpace(v)));
        if (contact.Length == 0 && !string.IsNullOrWhiteSpace(settings.ReceiptHeaderText))
            contact = settings.ReceiptHeaderText.Replace("\n", "  ");
        var paymentDetails = string.Join("\n", tenders.Select(t =>
        {
            var label = TenderLabel(t);
            var text = $"{label}: {Money(Math.Abs(t.Amount))}";
            if (!string.IsNullOrWhiteSpace(t.CardRef))
                text += $"  {L("ReceiptCardRef", "Card ref")}: {t.CardRef}";
            return text;
        }));
        var now = AppClock.LocalNow;
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["FileUser"] = AppState.CurrentUser?.Username ?? string.Empty,
            ["ComputerName"] = Environment.MachineName,
            ["PrintDate"] = NumFmt.FormatDate(now),
            ["PrintTime"] = NumFmt.FormatTimeOfDay(now),
            ["PrinterName"] = design.PageSetup.PrinterName,
            ["PageName"] = design.PageSetup.PageName,
            ["CreatedBy"] = doc.PostedBy ?? cashier ?? AppState.CurrentUser?.Username ?? string.Empty,
            ["Cashier"] = cashier ?? string.Empty,
            ["SessionNo"] = sessionNo ?? string.Empty,
            ["CompanyName"] = companyName,
            ["CompanyContact"] = contact,
            ["CompanyAddress"] = profile?.Address ?? string.Empty,
            ["CompanyPhone"] = profile?.Phone ?? string.Empty,
            ["CompanyMobile"] = profile?.Mobile ?? string.Empty,
            ["CompanyEmail"] = profile?.Email ?? string.Empty,
            ["CompanyTaxNo"] = profile?.TaxNumber ?? string.Empty,
            ["CompanyWebsite"] = profile?.Website ?? string.Empty,
            ["CompanyLicense"] = profile?.License ?? string.Empty,
            ["CustomerCode"] = doc.PartyCode,
            ["CustomerName"] = doc.PartyName,
            ["CustomerAccount"] = doc.PartyAccountName,
            ["ReceiptTitle"] = doc.Kind == InvDocKind.SalesReturn
                ? L("ReceiptReturnTitle", "POS RETURN") : L("ReceiptTitle", "POS RECEIPT"),
            ["BillNo"] = doc.DocNo,
            ["ReferenceNo"] = !string.IsNullOrWhiteSpace(doc.Reference) ? doc.Reference : doc.OriginalDocNo,
            ["InvoiceDate"] = NumFmt.FormatDate(doc.DocDate),
            ["InvoiceTime"] = NumFmt.FormatTimeOfDay(now),
            ["PaymentMethod"] = tenders.Count > 0
                ? string.Join(" + ", tenders.Select(TenderLabel).Distinct())
                : doc.PaymentMethod.ToString(),
            ["PaymentDetails"] = paymentDetails,
            ["Account"] = !string.IsNullOrWhiteSpace(doc.PartyAccountName)
                ? doc.PartyAccountName
                : string.Join("  ", new[] { doc.PartyCode, doc.PartyName }.Where(v => !string.IsNullOrWhiteSpace(v))),
            ["Customer"] = string.Join("  ",
                new[] { doc.PartyCode, doc.PartyName }.Where(v => !string.IsNullOrWhiteSpace(v))),
            ["CustomerMobile"] = doc.PartyId is long partyId
                ? PrintSetSvc.PartyMobile(partyId) ?? string.Empty : string.Empty,
            ["CostCenter"] = doc.CostCenter,
            ["CreatedTime"] = !string.IsNullOrWhiteSpace(doc.PostedAt)
                ? doc.PostedAt : $"{NumFmt.FormatDate(doc.DocDate)} {NumFmt.FormatTimeOfDay(now)}",
            ["DueDate"] = doc.DueDate is DateTime due ? NumFmt.FormatDate(due) : string.Empty,
            ["Statement"] = doc.Notes ?? string.Empty,
            ["SalesRep"] = doc.SalesRepName,
            ["Warehouse"] = doc.WarehouseName,
            ["Currency"] = doc.CurrencyCode,
            ["TotalQty"] = NumFmt.FormatQty(doc.Lines.Sum(l => l.Qty)),
            ["LineCount"] = doc.Lines.Count.ToString(CultureInfo.InvariantCulture),
            ["LineDiscount"] = Money(lineDiscount),
            ["Additional"] = Money(doc.LinesExtraAmount),
            ["Rounding"] = Money(doc.GrandTotal - rounded),
            ["InvoiceDiscount"] = Money(doc.LinesDiscountAmount),
            ["SubTotal"] = Money(doc.Subtotal),
            ["TaxTotal"] = Money(doc.TaxAmount),
            ["GrandTotal"] = Money(doc.GrandTotal),
            ["AmountWords"] = AmountWordsFor(doc),
            ["PageNumber"] = "1",
            ["TotalPages"] = "1",
            ["Paid"] = Money(paid),
            ["Remaining"] = Money(Math.Max(0m, doc.GrandTotal - paid)),
            ["Change"] = change > 0m ? Money(change) : string.Empty,
            ["Terms"] = design.TermsText,
            ["ExchangeReturnTerms"] = design.ExchangeReturnTerms,
            ["Thanks"] = !string.IsNullOrWhiteSpace(settings.ReceiptFooterText)
                ? settings.ReceiptFooterText : L("ReceiptThanks", "Thank you")
        };
    }

    private static string AmountWordsFor(InvDoc doc)
    {
        var (partyKind, partyIsDebit) = doc.Kind switch
        {
            InvDocKind.SalesInvoice or InvDocKind.PosSale => ("C", true),
            InvDocKind.SalesReturn => ("C", false),
            InvDocKind.PurchaseInvoice => ("S", false),
            InvDocKind.PurchaseReturn => ("S", true),
            _ => ("", true)
        };
        return partyKind.Length == 0
            ? NumWords.ToWords(doc.GrandTotal, doc.CurrencyCode,
                AppHost.Localization.GetCurrentLanguage())
            : NumWords.WithPartyContext(partyKind, partyIsDebit,
                doc.GrandTotal, doc.CurrencyCode,
                AppHost.Localization.GetCurrentLanguage());
    }

    private static string TenderLabel(ShouTech.Domain.Entities.PosTender tender)
    {
        var label = tender.TenderType switch
        {
            ShouTech.Domain.Entities.PosTenderTypes.Card => L("Card", "Card"),
            ShouTech.Domain.Entities.PosTenderTypes.OnAccount => L("OnAccount", "On account"),
            ShouTech.Domain.Entities.PosTenderTypes.Points => L("Points", "Points"),
            _ => L("Cash", "Cash")
        };
        if (!string.IsNullOrWhiteSpace(tender.PaymentMethodCode) &&
            tender.TenderType != ShouTech.Domain.Entities.PosTenderTypes.Points)
            label = $"{label} ({tender.PaymentMethodCode})";
        return label;
    }

    private static void ApplyBackground(Border root, PageSetup setup)
    {
        if (string.IsNullOrWhiteSpace(setup.BackgroundImageBase64))
            return;
        try
        {
            var bitmap = new System.Windows.Media.Imaging.BitmapImage();
            using (var stream = new System.IO.MemoryStream(
                       Convert.FromBase64String(setup.BackgroundImageBase64)))
            {
                bitmap.BeginInit();
                bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bitmap.StreamSource = stream;
                bitmap.EndInit();
            }
            bitmap.Freeze();
            root.Background = new ImageBrush(bitmap)
            {
                Stretch = Stretch.UniformToFill,
                Opacity = 0.12
            };
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "InvPrn.ApplyBackground");
        }
    }

    /// <summary>Designer preview: a sample POS bill rendered
    /// through the production receipt builder, at the design
    /// canvas height when a large design height is set.</summary>
    public static FrameworkElement BuildReceiptPreview(RcptDes design)
    {
        design = (design ?? new RcptDes()).Normalized();
        var doc = new InvDoc
        {
            Kind = InvDocKind.PosSale,
            DocNo = "POS-1001",
            DocDate = AppClock.Today,
            PartyCode = "C-100",
            PartyName = "Sample Customer",
            PartyAccountName = "Cash box",
            WarehouseName = "Main Warehouse",
            CurrencyCode = CoCcy.Code(),
            SalesRepName = "Sample Rep",
            CostCenter = "Main",
            Reference = "REF-1",
            Notes = "Sample statement",
            LinesDiscountAmount = 5m,
            PaidAmount = 200m
        };
        doc.Lines.Add(new InvLine
        {
            LineNo = 1, ItemCode = "M-001", Description = "Sample item A",
            Unit = "pcs", Qty = 2, UnitPrice = 50m, WarehouseName = "Main Warehouse"
        });
        doc.Lines.Add(new InvLine
        {
            LineNo = 2, ItemCode = "M-002", Description = "Sample item B",
            Unit = "pcs", Qty = 1, UnitPrice = 40m, DiscountPct = 10m,
            WarehouseName = "Main Warehouse"
        });
        var tenders = new List<ShouTech.Domain.Entities.PosTender>
        {
            new()
            {
                TenderType = ShouTech.Domain.Entities.PosTenderTypes.Cash,
                Amount = 100m, TenderedAmount = 100m
            },
            new()
            {
                TenderType = ShouTech.Domain.Entities.PosTenderTypes.Card,
                Amount = doc.GrandTotal - 100m, PaymentMethodCode = "VISA", CardRef = "1234"
            }
        };
        var page = BuildReceiptPage(doc, tenders, 0m, "Sample Company", "S-1", "Cashier",
            new ShouTech.Domain.Entities.PosSettings(), design, useDesignPage: true);
        if (design.PageSetup.DesignHeightMm > 0)
            page.MinHeight = design.PageSetup.DesignSizeDip().Height;
        return page;
    }

    private static Border BuildReceiptPage(
        InvDoc doc, IReadOnlyList<ShouTech.Domain.Entities.PosTender> tenders,
        decimal change, string companyName, string? sessionNo, string? cashier,
        ShouTech.Domain.Entities.PosSettings settings, RcptDes? design = null,
        bool useDesignPage = false, bool gift = false)
    {
        design = (design ?? new RcptDes()).Normalized();
        var setup = design.PageSetup;
        var hasStoredDesign = useDesignPage;
        var direction = setup.Direction switch
        {
            "RTL" => FlowDirection.RightToLeft,
            "LTR" => FlowDirection.LeftToRight,
            _ => LangDirSv.GetFlowDirection(AppHost.Localization.GetCurrentLanguage())
        };
        var root = new Border
        {
            Background = Brushes.White,
            Padding = hasStoredDesign
                ? setup.MarginDip()
                : new Thickness(
                    MmToDip(settings.ReceiptMarginLeftMm), MmToDip(settings.ReceiptMarginTopMm),
                    MmToDip(settings.ReceiptMarginRightMm), 14),
            Width = hasStoredDesign ? setup.SizeDip().Width : MmToDip(settings.ReceiptWidthMm),
            FlowDirection = direction
        };
        ApplyBackground(root, setup);
        var stack = new StackPanel();
        var pageGrid = new Grid();
        pageGrid.Children.Add(stack);
        root.Child = pageGrid;
        var values = ReceiptValues(doc, tenders, change, companyName, sessionNo, cashier, settings, design);
        if (gift)
        {
            // Gift receipt: no price-bearing variable may print,
            // whatever elements the design carries.
            values["ReceiptTitle"] = L("GiftReceiptTitle", "GIFT RECEIPT");
            foreach (var moneyKey in new[]
                     {
                         "LineDiscount", "Additional", "Rounding", "InvoiceDiscount",
                         "SubTotal", "TaxTotal", "GrandTotal", "Paid", "Remaining",
                         "Change", "PaymentMethod", "PaymentDetails"
                     })
                values[moneyKey] = string.Empty;
        }
        string Money(decimal value) => NumFmt.FormatMoney(value) + " " + doc.CurrencyCode;

        void Line(string text, double size = 11, bool bold = false, bool center = false)
        {
            if (string.IsNullOrWhiteSpace(text))
                return;
            stack.Children.Add(new TextBlock
            {
                Text = text,
                FontSize = size,
                FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = center ? TextAlignment.Center : TextAlignment.Left,
                HorizontalAlignment = center ? HorizontalAlignment.Center : HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 1, 0, 1)
            });
        }
        void Rule() => stack.Children.Add(new Border
            { Height = 1, Background = Brushes.Gray, Margin = new Thickness(0, 5, 0, 5) });

        void ItemsTable()
        {
            var columns = design.ItemColumns.Where(c => c.Visible).ToList();
            if (gift)
                columns = columns.Where(c => c.FieldKey is
                    "LineNo" or "ItemCode" or "Description" or "Unit" or "Qty"
                    or "WarehouseName").ToList();
            if (columns.Count == 0)
                columns = RcptDes.DefaultItemColumns();
            var grid = new Grid();
            foreach (var col in columns)
                grid.ColumnDefinitions.Add(new ColumnDefinition
                    { Width = new GridLength(Math.Max(0.1, col.Width), GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var c = 0; c < columns.Count; c++)
            {
                var caption = columns[c].Caption;
                var localized = AppHost.Localization.GetString("PrnDes.Col" + columns[c].FieldKey);
                if (!string.IsNullOrWhiteSpace(localized) &&
                    localized != "PrnDes.Col" + columns[c].FieldKey &&
                    string.Equals(caption, RcptDes.DefaultItemColumns()
                        .FirstOrDefault(d => d.FieldKey == columns[c].FieldKey)?.Caption,
                        StringComparison.Ordinal))
                    caption = localized;
                var h = new TextBlock
                {
                    Text = caption, FontSize = 10, FontWeight = FontWeights.Bold,
                    Padding = new Thickness(2), TextWrapping = TextWrapping.Wrap
                };
                Grid.SetColumn(h, c);
                grid.Children.Add(h);
            }
            var row = 1;
            foreach (var line in doc.Lines)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                for (var c = 0; c < columns.Count; c++)
                {
                    var cell = new TextBlock
                    {
                        Text = ReceiptLineValue(line, columns[c].FieldKey),
                        FontSize = 10.5, Padding = new Thickness(2),
                        TextWrapping = TextWrapping.Wrap
                    };
                    Grid.SetRow(cell, row);
                    Grid.SetColumn(cell, c);
                    grid.Children.Add(cell);
                }
                row++;
            }
            stack.Children.Add(grid);
        }

        void Summary()
        {
            Line($"{VarLabel("SubTotal")}: {Money(doc.Subtotal)}");
            if (doc.LinesDiscountAmount > 0)
                Line($"{VarLabel("InvoiceDiscount")}: -{Money(doc.LinesDiscountAmount)}");
            if (doc.LinesExtraAmount > 0)
                Line($"{VarLabel("Additional")}: {Money(doc.LinesExtraAmount)}");
            var taxLines = TaxStatementLines(doc);
            if (taxLines.Count > 0)
                foreach (var taxLine in taxLines) Line(taxLine);
            else
                Line($"{L("Tax", "Tax")}: {Money(doc.TaxAmount)}");
            Line($"{VarLabel("GrandTotal")}: {Money(doc.GrandTotal)}", 13, bold: true);
            var paid = tenders.Sum(t => Math.Abs(t.Amount));
            if (paid == 0m) paid = doc.PaidAmount;
            Line($"{VarLabel("Paid")}: {Money(paid)}");
        }

        void Payments()
        {
            foreach (var tender in tenders)
            {
                Line($"{TenderLabel(tender)}: {Money(Math.Abs(tender.Amount))}");
                if (tender.TenderedAmount is decimal handed &&
                    tender.TenderType == ShouTech.Domain.Entities.PosTenderTypes.Cash)
                    Line($"{L("ReceiptTendered", "Tendered")}: {Money(handed)}");
                if (!string.IsNullOrWhiteSpace(tender.CardRef))
                    Line($"{L("ReceiptCardRef", "Card ref")}: {tender.CardRef}");
            }
        }

        foreach (var element in design.Elements.Where(e => e.Visible))
        {
            switch (element.Kind)
            {
                case "Line":
                    Rule();
                    break;
                case "Items":
                    ItemsTable();
                    break;
                case "Summary":
                    if (!gift) Summary();
                    break;
                case "Payments":
                    if (!gift) Payments();
                    break;
                case "Text":
                    Line(element.Text, element.FontSize, element.Bold, element.Center);
                    break;
                default: // AutoText
                    var key = RcptVars.CanonicalKey(element.VariableKey);
                    if (key.Length == 0 || !values.TryGetValue(key, out var value) ||
                        string.IsNullOrWhiteSpace(value))
                        break;
                    Line(element.ShowLabel ? $"{VarLabel(key)}: {value}" : value,
                        element.FontSize, element.Bold, element.Center);
                    break;
            }
        }
        if (gift)
            Line(L("GiftReceiptNote", "Gift receipt - no prices shown."), 11, bold: true, center: true);
        return root;
    }

    private static string ReceiptLineValue(InvLine line, string fieldKey) => fieldKey switch
    {
        "LineNo" => line.LineNo.ToString(CultureInfo.InvariantCulture),
        "ItemCode" => line.ItemCode,
        "Description" => line.Description,
        "Unit" => line.Unit,
        "Qty" => NumFmt.FormatQty(line.Qty),
        "UnitPrice" => NumFmt.FormatPrice(line.UnitPrice),
        "DiscountPct" => NumFmt.FormatPercent(line.DiscountPct),
        "LineDiscount" => NumFmt.FormatMoney(decimal.Round(
            line.Qty * line.UnitPrice * line.DiscountPct / 100m, 4, MidpointRounding.AwayFromZero)),
        "TaxRate" => NumFmt.FormatPercent(line.TaxRate),
        "LineSubtotal" => NumFmt.FormatMoney(line.LineSubtotal),
        "LineTax" => NumFmt.FormatMoney(line.LineTax),
        "LineTotal" => NumFmt.FormatMoney(line.LineTotal),
        "WarehouseName" => line.WarehouseName,
        _ => string.Empty
    };

    private sealed class InvDocumentPaginator : DocumentPaginator
    {
        private readonly IReadOnlyList<FrameworkElement> _pages;
        public InvDocumentPaginator(FrameworkElement page)
            : this(new[] { page }) { }
        public InvDocumentPaginator(IReadOnlyList<FrameworkElement> pages)
            => _pages = pages.Count > 0
                ? pages
                : throw new ArgumentException("At least one page.", nameof(pages));
        public override bool IsPageCountValid => true;
        public override int PageCount => _pages.Count;
        public override Size PageSize { get; set; } = new(794, 1123);
        public override IDocumentPaginatorSource Source => null!;
        public override DocumentPage GetPage(int pageNumber)
        {
            var page = _pages[Math.Clamp(pageNumber, 0, _pages.Count - 1)];
            page.Measure(PageSize);
            page.Arrange(new Rect(PageSize));
            page.UpdateLayout();
            // Explicit page size/content box: DocumentPage(visual)
            // alone can report a zero/element size to the spooler,
            // which prints a blank invoice (Man 2026-12-24).
            return new DocumentPage(page, PageSize,
                new Rect(PageSize), new Rect(PageSize));
        }
    }
}
