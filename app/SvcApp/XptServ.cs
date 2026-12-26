using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Buffers;
using System.Text;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Microsoft.Win32;
using ShouTech.App.Reporting;

using ShouTech.Domain;
namespace ShouTech.App.Services;

/// <summary>
/// Unified export service for every report window.
///
/// Channels:
///   - Excel  : professional styled XLSX via <see cref="XlsxWrt"/> (no dependencies).
///   - PDF    : page-perfect PDF via <see cref="RptRend"/> + <see cref="PdfWrt"/>.
///   - Data   : encrypted internal container (.shx) for branch-to-branch exchange,
///              openable only by another licensed ShouTech ERP installation.
///   - Print  : paginated through <see cref="RptPaginator"/>.
/// </summary>
public static class XptServ
{
    /// <summary>Everything needed to render/export a report page set.</summary>
    public sealed class ExportModel
    {
        public required string ReportKey { get; init; }
        public required string Title { get; init; }
        public required string CompanyName { get; init; }
        public required string GeneratedBy { get; init; }
        public required string FilterSummary { get; init; }
        public required IReadOnlyList<RptCol> Columns { get; init; }
        public required IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows { get; init; }
        public IReadOnlyDictionary<string, object?>? Totals { get; init; }
        public required bool Rtl { get; init; }
        public required Func<string, string> Translate { get; init; }

        /// <summary>True when <see cref="Translate"/> already returns
        /// the invariant English export header for every column (the
        /// DatWin dataset export: Cls Id, Item No, Class, Unit1
        /// Factor, ...). Data-file headers then use it verbatim;
        /// ordinary report models leave this false and their headers
        /// are resolved in English through localization instead, so
        /// an Arabic UI never leaks Arabic headers into a data file.</summary>
        public bool TranslateIsEnglish { get; init; }

        public string? DatasetIdentityHeader { get; init; }

        /// <summary>Optional invariant English filename stem; independent of UI/report language.</summary>
        public string? FileName { get; init; }

        /// <summary>Optional design styling (B2) — only designed
        /// (custom) reports carry one; built-ins keep the stock look.</summary>
        public RptStyle? Style { get; init; }

        /// <summary>Company address lines for the header block when
        /// the design enables them.</summary>
        public string? CompanyAddress { get; init; }
    }

    // ------------------------------------------------------------------
    // Excel
    // ------------------------------------------------------------------

    public static bool ExportExcel(Window owner, ExportModel model)
    {
        var path = AskSavePath(owner, model, "xlsx", "Excel Files (*.xlsx)|*.xlsx");
        if (path == null)
            return false;

        try
        {
            var (cols, rows) = DataExportShape(model);
            XlsxWrt.Write(path, EnglishSheetName(model), cols, rows, model.Rtl, model.DatasetIdentityHeader);
            NotifySuccess(owner, path);
            return true;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "XptServ.ExportExcel");
            NotifyFailure(owner, ex);
            return false;
        }
    }

    /// <summary>Headless Excel rendering for scheduled reports: same
    /// writer as the save-dialog export, bytes instead of a file.</summary>
    public static byte[] RenderExcelBytes(ExportModel model)
    {
        var (cols, rows) = DataExportShape(model);
        return XlsxWrt.WriteBytes(EnglishSheetName(model), cols, rows, model.Rtl, model.DatasetIdentityHeader);
    }

    /// <summary>Headless PDF rendering for scheduled reports.</summary>
    public static byte[] RenderPdfBytes(ExportModel model, (string Name, byte[] Bytes)? attachment = null)
    {
        model = WithEffectiveStyle(model);
        const int pdfColumnsPerPage = 8;
        var columnGroups = model.Columns.Chunk(pdfColumnsPerPage).ToArray();
        var pages = new List<byte[]>();
        for (var i = 0; i < columnGroups.Length; i++)
        {
            var pageModel = new ExportModel
            {
                ReportKey = model.ReportKey,
                Title = columnGroups.Length == 1 ? model.Title : $"{model.Title} ({i + 1}/{columnGroups.Length})",
                CompanyName = model.CompanyName,
                GeneratedBy = model.GeneratedBy,
                FilterSummary = model.FilterSummary,
                Columns = columnGroups[i],
                Rows = model.Rows,
                Totals = model.Totals,
                Rtl = model.Rtl,
                Translate = model.Translate,
                TranslateIsEnglish = model.TranslateIsEnglish,
                Style = model.Style,
                CompanyAddress = model.CompanyAddress
            };
            pages.AddRange(RenderPages(pageModel));
        }
        var pdfSize = RptRend.PageSizeFor(model.Style);
        return PdfWrt.WriteBytes(pages, pdfSize.Width * 72.0 / 96.0, pdfSize.Height * 72.0 / 96.0, attachment);
    }

    // ------------------------------------------------------------------
    // Data exports (Excel / CSV / TXT / Word): English-only headers
    // and sheet names, all-empty columns omitted (identity/first
    // column kept), exact decimals — owner export rule 2026-12-17.
    // PDF/print stay in the UI language: they are the designed
    // report itself, not a data file.
    // ------------------------------------------------------------------

    internal static string EnglishHeader(ExportModel model, RptCol column)
    {
        // Dataset exports carry their exact English Title-Case
        // headers in Translate; re-resolving the raw field name
        // through localization returned the snake_case field name
        // for most columns (item_id, class_code, unit1_factor) and
        // a Title Case label only where a catalog key happened to
        // exist — the mixed sheet the owner reported.
        if (model.TranslateIsEnglish)
        {
            var label = model.Translate(column.HeaderTextKey);
            if (!string.IsNullOrWhiteSpace(label) &&
                !label.Any(c => c is >= '\u0600' and <= '\u06FF'))
                return TitleCaseHeader(label);
        }
        return EnglishHeader(column);
    }

    internal static string EnglishHeader(RptCol column)
    {
        var english = AppHost.Localization.GetString(
            column.HeaderTextKey, "en", column.HeaderTextKey);
        // A literal caption (custom report) or an untranslated key
        // in a non-English script falls back to the field key, so
        // the exported header is always English.
        if (string.IsNullOrWhiteSpace(english) ||
            english.Any(c => c is >= '\u0600' and <= '\u06FF'))
            return column.Key;
        return TitleCaseHeader(english);
    }

    /// <summary>Uniform English Title-Case data header: a raw
    /// snake_case field name (unit1_price_sale) or dotted
    /// localization key never reaches the sheet; an already
    /// Title-Case label (Cls Id, Items Group Code) is unchanged.</summary>
    private static string TitleCaseHeader(string header)
    {
        var text = header.Trim();
        if (!text.Contains('_') && !text.Contains('.'))
            return text;
        if (text.Contains('.') && !text.Contains(' '))
            text = text[(text.LastIndexOf('.') + 1)..];
        var words = System.Text.RegularExpressions.Regex.Replace(
            text.Replace('_', ' '), "([a-z0-9])([A-Z])", "$1 $2");
        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(
            words.ToLowerInvariant());
    }

    internal static string EnglishSheetName(ExportModel model)
    {
        var raw = string.IsNullOrWhiteSpace(model.FileName)
            ? model.ReportKey : model.FileName!;
        var clean = new string(raw
            .Select(c => char.IsLetterOrDigit(c) || c is ' ' or '_' or '-' ? c : ' ')
            .ToArray()).Trim();
        if (clean.Length == 0 || clean.Any(c => c is >= '\u0600' and <= '\u06FF'))
            clean = "Report";
        return clean.Length <= 31 ? clean : clean[..31].TrimEnd();
    }

    /// <summary>Columns kept for a data export: a column empty in
    /// every row (and in totals) is omitted, except the first
    /// (identity) column which always travels.</summary>
    internal static IReadOnlyList<RptCol> DataExportColumns(ExportModel model)
    {
        if (model.Rows.Count == 0)
            return model.Columns;
        return model.Columns.Where((c, i) => i == 0 ||
            model.Rows.Any(r => HasValue(r, c.Key)) ||
            (model.Totals != null && HasValue(model.Totals, c.Key))).ToList();

        static bool HasValue(IReadOnlyDictionary<string, object?> row, string key)
            => row.TryGetValue(key, out var v) && v is not null and not DBNull &&
               !(v is string text && string.IsNullOrWhiteSpace(text));
    }

    private static (List<XlsxWrt.Col> Cols, List<IReadOnlyList<object?>> Rows)
        DataExportShape(ExportModel model)
    {
        var kept = DataExportColumns(model);
        var cols = kept.Select(c => new XlsxWrt.Col
        {
            Header = EnglishHeader(model, c),
            Width = Math.Max(10, c.Width / 7.0),
            Numeric = RptRend.IsNumeric(c.Type)
        }).ToList();
        var rows = model.Rows
            .Select(r => (IReadOnlyList<object?>)kept
                .Select(c => r.TryGetValue(c.Key, out var v) ? v : null)
                .ToList())
            .ToList();
        if (model.Totals != null)
            rows.Add(kept
                .Select(c => model.Totals.TryGetValue(c.Key, out var v) ? v : null)
                .ToList());
        return (cols, rows);
    }

    /// <summary>Exact-decimal cell text for CSV/TXT/Word: decimals
    /// travel as written, binary floats are rounded to 6 places so
    /// no 2305.7199999999998 tail ever leaves the program.</summary>
    internal static string CellText(object? value) => value switch
    {
        null or DBNull => string.Empty,
        decimal d => d.ToString(CultureInfo.InvariantCulture),
        double db when double.IsFinite(db) =>
            decimal.Round(Convert.ToDecimal(db, CultureInfo.InvariantCulture), 6,
                MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture),
        float f when float.IsFinite(f) =>
            decimal.Round(Convert.ToDecimal(f, CultureInfo.InvariantCulture), 6,
                MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture),
        DateTime dt => dt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
        bool b => b ? "Yes" : "No",
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty
    };

    private static List<List<string>> DataExportTextRows(ExportModel model)
    {
        var kept = DataExportColumns(model);
        var rows = new List<List<string>>
        {
            kept.Select(c => EnglishHeader(model, c)).ToList()
        };
        foreach (var row in model.Rows)
            rows.Add(kept.Select(c =>
                CellText(row.TryGetValue(c.Key, out var v) ? v : null)).ToList());
        if (model.Totals != null)
            rows.Add(kept.Select(c =>
                CellText(model.Totals.TryGetValue(c.Key, out var v) ? v : null)).ToList());
        return rows;
    }

    private static readonly SearchValues<char> CsvSpecialChars =
        SearchValues.Create(",\"\n\r");

    /// <summary>Issue 41 — spreadsheet formula injection (OWASP):
    /// a text cell whose first non-space character is =, +, - or @
    /// is executed as a formula when the CSV/TXT is opened in Excel
    /// or LibreOffice (a customer/item name is attacker-controlled
    /// text in a shared company file). Prefixing an apostrophe keeps
    /// it inert text. Genuinely numeric text (-5, +3.25) is data,
    /// not a formula, and stays untouched so exact decimals and
    /// negative amounts round-trip. XLSX needs none of this: the
    /// writer emits inlineStr cells, never formulas.</summary>
    internal static string NeutralizeFormulaCell(string text)
    {
        var trimmed = text.AsSpan().TrimStart(" \t\r\n");
        if (trimmed.IsEmpty || trimmed[0] is not ('=' or '+' or '-' or '@'))
            return text;
        if (trimmed[0] is '+' or '-'
            && decimal.TryParse(trimmed, NumberStyles.Number,
                CultureInfo.InvariantCulture, out _))
            return text;
        return "'" + text;
    }

    public static byte[] RenderCsvBytes(ExportModel model)
    {
        var sb = new StringBuilder();
        foreach (var row in DataExportTextRows(model))
            sb.AppendLine(string.Join(",", row.Select(CsvCell)));
        return new UTF8Encoding(true).GetBytes(sb.ToString());

        static string CsvCell(string raw)
        {
            var text = NeutralizeFormulaCell(raw);
            return text.AsSpan().IndexOfAny(CsvSpecialChars) < 0
                ? text
                : "\"" + text.Replace("\"", "\"\"") + "\"";
        }
    }

    public static byte[] RenderTxtBytes(ExportModel model)
    {
        var sb = new StringBuilder();
        foreach (var row in DataExportTextRows(model))
            sb.AppendLine(string.Join("\t",
                row.Select(t => NeutralizeFormulaCell(t)
                    .Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '))));
        return new UTF8Encoding(true).GetBytes(sb.ToString());
    }

    /// <summary>Word (.docx) table export: minimal OpenXML package,
    /// English headers, exact-decimal cell text.</summary>
    public static byte[] RenderWordBytes(ExportModel model)
    {
        var rows = DataExportTextRows(model);
        var body = new StringBuilder();
        body.Append("<w:tbl><w:tblPr><w:tblStyle w:val=\"TableGrid\"/></w:tblPr>");
        for (var i = 0; i < rows.Count; i++)
        {
            body.Append("<w:tr>");
            foreach (var cell in rows[i])
            {
                body.Append("<w:tc><w:p><w:r>");
                if (i == 0)
                    body.Append("<w:rPr><w:b/></w:rPr>");
                body.Append("<w:t xml:space=\"preserve\">")
                    .Append(XmlEscape(cell)).Append("</w:t></w:r></w:p></w:tc>");
            }
            body.Append("</w:tr>");
        }
        body.Append("</w:tbl>");
        var document =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\">" +
            "<w:body>" + body + "</w:body></w:document>";
        const string contentTypes =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
            "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
            "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
            "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/></Types>";
        const string rels =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/></Relationships>";
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            AddZipEntry(zip, "[Content_Types].xml", contentTypes);
            AddZipEntry(zip, "_rels/.rels", rels);
            AddZipEntry(zip, "word/document.xml", document);
        }
        return stream.ToArray();

        static void AddZipEntry(ZipArchive zip, string name, string content)
        {
            var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write(content);
        }

        static string XmlEscape(string text) => text
            .Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")
            .Replace("\"", "&quot;");
    }

    public static bool ExportCsv(Window owner, ExportModel model)
        => ExportBytes(owner, model, "csv", "CSV Files (*.csv)|*.csv", RenderCsvBytes);
    public static bool ExportTxt(Window owner, ExportModel model)
        => ExportBytes(owner, model, "txt", "Text Files (*.txt)|*.txt", RenderTxtBytes);
    public static bool ExportWord(Window owner, ExportModel model)
        => ExportBytes(owner, model, "docx", "Word Files (*.docx)|*.docx", RenderWordBytes);

    private static bool ExportBytes(Window owner, ExportModel model,
        string ext, string filter, Func<ExportModel, byte[]> render)
    {
        var path = AskSavePath(owner, model, ext, filter);
        if (path == null)
            return false;
        try
        {
            File.WriteAllBytes(path, render(model));
            NotifySuccess(owner, path);
            return true;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex,
                "XptServ.ExportBytes." + ext);
            NotifyFailure(owner, ex);
            return false;
        }
    }

    // ------------------------------------------------------------------
    // PDF
    // ------------------------------------------------------------------

    public static bool ExportPdf(Window owner, ExportModel model)
    {
        var path = AskSavePath(owner, model, "pdf", "PDF Files (*.pdf)|*.pdf");
        if (path == null)
            return false;

        try
        {
            model = WithEffectiveStyle(model);
            const int pdfColumnsPerPage = 8;
            var columnGroups = model.Columns.Chunk(pdfColumnsPerPage).ToArray();
            var pages = new List<byte[]>();
            for (var i = 0; i < columnGroups.Length; i++)
            {
                var pageModel = new ExportModel
                {
                    ReportKey = model.ReportKey,
                    Title = columnGroups.Length == 1
                        ? model.Title
                        : $"{model.Title} ({i + 1}/{columnGroups.Length})",
                    CompanyName = model.CompanyName,
                    GeneratedBy = model.GeneratedBy,
                    FilterSummary = model.FilterSummary,
                    Columns = columnGroups[i],
                    Rows = model.Rows,
                    Totals = model.Totals,
                    Rtl = model.Rtl,
                    Translate = model.Translate,
                    TranslateIsEnglish = model.TranslateIsEnglish,
                    Style = model.Style,
                    CompanyAddress = model.CompanyAddress
                };
                pages.AddRange(RenderPages(pageModel));
            }
            var pdfSize = RptRend.PageSizeFor(model.Style);
            PdfWrt.Write(path, pages, pdfSize.Width * 72.0 / 96.0, pdfSize.Height * 72.0 / 96.0);
            NotifySuccess(owner, path);
            return true;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "XptServ.ExportPdf");
            NotifyFailure(owner, ex);
            return false;
        }
    }

    // ------------------------------------------------------------------
    // Encrypted branch data (.shx)
    // ------------------------------------------------------------------

    public static bool ExportEncrypted(Window owner, ExportModel model)
    {
        var path = AskSavePath(owner, model, "shx", "ShouTech Data (*.shx)|*.shx");
        if (path == null)
            return false;

        try
        {
            var payload = new
            {
                report = model.ReportKey,
                company = model.CompanyName,
                generatedBy = model.GeneratedBy,
                generatedAt = AppClock.UtcNow,
                filters = model.FilterSummary,
                columns = model.Columns.Select(c => new
                {
                    c.Key,
                    c.HeaderTextKey,
                    type = c.Type switch
                    {
                        RptColType.WholeNumber => "Integer",
                        RptColType.FractionalNumber => "Decimal",
                        _ => c.Type.ToString()
                    }
                }),
                rows = model.Rows
            };

            var json = JsonSerializer.SerializeToUtf8Bytes(payload);
            XptCry.EncryptToFile(path, json, XptCry.KindGenericData);
            NotifySuccess(owner, path);
            return true;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "XptServ.ExportEncrypted");
            NotifyFailure(owner, ex);
            return false;
        }
    }

    // ------------------------------------------------------------------
    // Print
    // ------------------------------------------------------------------

    /// <summary>Prints with a design chosen from the Print
    /// dropdown: its page setup becomes the report style.</summary>
    public static void Print(Window owner, ExportModel model, PageSetup? chosenDesign)
    {
        if (chosenDesign is not null)
        {
            model = new ExportModel
            {
                ReportKey = model.ReportKey,
                Title = model.Title,
                CompanyName = model.CompanyName,
                GeneratedBy = model.GeneratedBy,
                FilterSummary = model.FilterSummary,
                Columns = model.Columns,
                Rows = model.Rows,
                Totals = model.Totals,
                Rtl = model.Rtl,
                Translate = model.Translate,
                TranslateIsEnglish = model.TranslateIsEnglish,
                DatasetIdentityHeader = model.DatasetIdentityHeader,
                FileName = model.FileName,
                Style = new RptStyle
                {
                    PageSize = chosenDesign.ToReportPageSize(),
                    MarginMm = chosenDesign.MarginTopMm,
                    IsLandscape = chosenDesign.Landscape
                },
                CompanyAddress = model.CompanyAddress
            };
        }
        Print(owner, model);
    }

    public static void Print(Window owner, ExportModel model)
    {
        try
        {
            PrintCore(owner, model);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "XptServ.Print");
            MessageBox.Show(owner, ex.Message, model.Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }


    /// <summary>Print preview window for a report model: the same
    /// paged rendering Print/PDF use, shown in a DocumentViewer
    /// with Print and Close (owner Preview button, 2026-12-17).</summary>
    public static void Preview(Window owner, ExportModel model)
    {
        try
        {
            model = WithEffectiveStyle(model);
            var pageCount = PageCount(model);
            var size = RptRend.PageSizeFor(model.Style);
            var document = new FixedDocument();
            for (var i = 0; i < pageCount; i++)
            {
                var page = new FixedPage { Width = size.Width, Height = size.Height };
                var visual = RptRend.BuildPage(BuildPageModel(model, i, pageCount));
                visual.Width = size.Width;
                visual.Height = size.Height;
                page.Children.Add(visual);
                document.Pages.Add(new PageContent { Child = page });
            }
            var viewer = new DocumentViewer { Document = document };
            var print = new Button
            {
                Content = model.Translate("Common.Print"),
                MinWidth = 90,
                Margin = new Thickness(8, 0, 0, 0),
                Padding = new Thickness(14, 4, 14, 4)
            };
            var close = new Button
            {
                Content = model.Translate("Common.Close"),
                MinWidth = 90,
                Margin = new Thickness(8, 0, 0, 0),
                Padding = new Thickness(14, 4, 14, 4),
                IsCancel = true
            };
            var bar = new StackPanel { Orientation = Orientation.Horizontal };
            bar.Children.Add(print);
            bar.Children.Add(close);
            var barHost = new Border
            {
                Child = bar,
                Padding = new Thickness(8, 6, 8, 6)
            };
            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(viewer, 0);
            Grid.SetRow(barHost, 1);
            root.Children.Add(viewer);
            root.Children.Add(barHost);
            var preview = new Window
            {
                Title = model.Title,
                Owner = owner,
                Width = Math.Min(1100, size.Width + 80),
                Height = Math.Min(850, size.Height + 120),
                FlowDirection = model.Rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                Content = root
            };
            print.Click += (_, _) => Print(preview, model);
            close.Click += (_, _) => preview.Close();
            preview.ShowDialog();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "XptServ.Preview");
            MessageBox.Show(owner, ex.Message, model.Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static void PrintCore(Window owner, ExportModel model)
    {
        model = WithEffectiveStyle(model);
        var dialog = new PrintDialog();
        PrintSetSvc.ApplyDefaultPrinter(dialog);
        if (PrnTgts.ForPosReportKey(model.ReportKey) is { } posTarget)
            PrintSetSvc.ApplyTargetPageSetup(dialog, posTarget.Key);
        if (dialog.ShowDialog() != true)
            return;

        var pageCount = PageCount(model);
        var paginator = new RptPaginator(pageCount, i =>
            RptRend.BuildPage(BuildPageModel(model, i, pageCount)))
        {
            PageSize = RptRend.PageSizeFor(model.Style)
        };
        dialog.PrintDocument(paginator, $"{model.Title} - {model.CompanyName}");
    }

    // ------------------------------------------------------------------
    // Page rendering shared by PDF and print
    // ------------------------------------------------------------------

    private static int PageCount(ExportModel model)
        => Math.Max(1, (int)Math.Ceiling(model.Rows.Count / (double)RptRend.RowsPerPageFor(model.Style)));

    /// <summary>Built-in POS reports carry no RptStyle; their
    /// unified-designer page setup (sheet or thermal roll, stored
    /// per POS report target) becomes the effective style so the
    /// designed paper drives print and PDF. Custom reports keep
    /// their own stored style.</summary>
    private static ExportModel WithEffectiveStyle(ExportModel model)
    {
        if (model.Style is not null)
            return model;
        // The chosen design for this report/window type drives
        // print and PDF: POS report target first, then the
        // per-report design target (its own extension/key).
        var target = PrnTgts.ForPosReportKey(model.ReportKey)
                     ?? PrnTgts.ForReport(model.ReportKey);
        var setup = PrintSetSvc.LoadTargetPageSetup(target.Key);
        if (setup is null)
            return model;
        return new ExportModel
        {
            ReportKey = model.ReportKey,
            Title = model.Title,
            CompanyName = model.CompanyName,
            GeneratedBy = model.GeneratedBy,
            FilterSummary = model.FilterSummary,
            Columns = model.Columns,
            Rows = model.Rows,
            Totals = model.Totals,
            Rtl = model.Rtl,
            Translate = model.Translate,
            TranslateIsEnglish = model.TranslateIsEnglish,
            DatasetIdentityHeader = model.DatasetIdentityHeader,
            FileName = model.FileName,
            Style = new RptStyle
            {
                PageSize = setup.ToReportPageSize(),
                MarginMm = setup.MarginTopMm,
                IsLandscape = setup.Landscape
            },
            CompanyAddress = model.CompanyAddress
        };
    }

    // The Options-governed print header (print settings §3.3),
    // resolved once per company and reused across the pages of a
    // print/PDF run; a company switch re-resolves. Resolution
    // failures degrade to the historic header inside PrintSetSvc.
    private static PrintSetSvc.PrintHeader? _governedHeader;
    private static string? _governedHeaderCompany;
    private static int _governedHeaderVersion = -1;

    private static PrintSetSvc.PrintHeader? ResolveGovernedHeader()
    {
        var company = AppState.CurrentCompanyCode ?? string.Empty;
        if (_governedHeaderVersion != PrintSetSvc.HeaderVersion ||
            !string.Equals(_governedHeaderCompany, company, StringComparison.OrdinalIgnoreCase))
        {
            _governedHeader = PrintSetSvc.ResolveHeader();
            _governedHeaderCompany = company;
            _governedHeaderVersion = PrintSetSvc.HeaderVersion;
        }
        return _governedHeader;
    }

    private static RptRend.PageModel BuildPageModel(ExportModel model, int pageIndex, int pageCount)
    {
        var perPage = RptRend.RowsPerPageFor(model.Style);
        var rows = model.Rows
            .Skip(pageIndex * perPage)
            .Take(perPage)
            .ToList();

        var header = ResolveGovernedHeader();
        return new RptRend.PageModel
        {
            CompanyName = model.CompanyName,
            ReportTitle = model.Title,
            FilterSummary = model.FilterSummary,
            GeneratedBy = model.GeneratedBy,
            GeneratedAt = AppClock.LocalNow,
            Columns = model.Columns,
            Rows = rows,
            PageIndex = pageIndex,
            PageCount = pageCount,
            Rtl = model.Rtl,
            Translate = model.Translate,
            Totals = model.Totals,
            Style = model.Style,
            CompanyAddress = model.CompanyAddress,
            HeaderLines = header?.Lines,
            LogoData = header?.LogoData
        };
    }

    private static List<byte[]> RenderPages(ExportModel model)
    {
        var count = PageCount(model);
        var pages = new List<byte[]>(count);
        for (var i = 0; i < count; i++)
            pages.Add(RptRend.RenderJpeg(
                RptRend.BuildPage(BuildPageModel(model, i, count)),
                size: RptRend.PageSizeFor(model.Style)));
        return pages;
    }

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------

    private static string? AskSavePath(Window owner, ExportModel model, string ext, string filter)
    {
        var dialog = new SaveFileDialog
        {
            Filter = filter,
            DefaultExt = ext,
            AddExtension = true,
            OverwritePrompt = true,
            FileName = $"{Sanitize(string.IsNullOrWhiteSpace(model.FileName) ? model.Title : model.FileName)}_{AppClock.LocalNow:yyyyMMdd_HHmm}.{ext}"
        };
        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    }

    private static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Select(c => invalid.Contains(c) ? '_' : c).ToArray();
        return new string(chars);
    }

    private static void NotifySuccess(Window owner, string path)
    {
        var app = System.Windows.Application.Current as App;
        var loc = app?.Localization;
        var text = string.Format(CultureInfo.CurrentCulture,
            loc?.GetString("Export.Success") ?? "Exported: {0}", path);
        MessageBox.Show(owner, text, loc?.GetString("Common.Info") ?? string.Empty,
            MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private static void NotifyFailure(Window owner, Exception exception)
    {
        var app = System.Windows.Application.Current as App;
        var loc = app?.Localization;
        MessageBox.Show(owner,
            $"{loc?.GetString("Export.Failed") ?? "Export failed."}{Environment.NewLine}{Environment.NewLine}{exception.Message}",
            loc?.GetString("Common.Error") ?? string.Empty,
            MessageBoxButton.OK, MessageBoxImage.Error);
    }
}
