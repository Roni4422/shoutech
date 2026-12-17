using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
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
            var cols = model.Columns.Select(c => new XlsxWrt.Col
            {
                Header = model.Translate(c.HeaderTextKey),
                Width = Math.Max(10, c.Width / 7.0),
                Numeric = RptRend.IsNumeric(c.Type)
            }).ToList();

            var rows = model.Rows
                .Select(r => (IReadOnlyList<object?>)model.Columns
                    .Select(c => r.TryGetValue(c.Key, out var v) ? v : null)
                    .ToList())
                .ToList();

            if (model.Totals != null)
            {
                rows.Add(model.Columns
                    .Select(c => model.Totals.TryGetValue(c.Key, out var v) ? v : null)
                    .ToList());
            }

            XlsxWrt.Write(path, model.Title, cols, rows, model.Rtl, model.DatasetIdentityHeader);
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
        var cols = model.Columns.Select(c => new XlsxWrt.Col
        {
            Header = model.Translate(c.HeaderTextKey),
            Width = Math.Max(10, c.Width / 7.0),
            Numeric = RptRend.IsNumeric(c.Type)
        }).ToList();
        var rows = model.Rows
            .Select(r => (IReadOnlyList<object?>)model.Columns
                .Select(c => r.TryGetValue(c.Key, out var v) ? v : null).ToList())
            .ToList();
        if (model.Totals != null)
            rows.Add(model.Columns
                .Select(c => model.Totals.TryGetValue(c.Key, out var v) ? v : null).ToList());
        return XlsxWrt.WriteBytes(model.Title, cols, rows, model.Rtl, model.DatasetIdentityHeader);
    }

    /// <summary>Headless PDF rendering for scheduled reports.</summary>
    public static byte[] RenderPdfBytes(ExportModel model)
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
                Style = model.Style,
                CompanyAddress = model.CompanyAddress
            };
            pages.AddRange(RenderPages(pageModel));
        }
        var pdfSize = RptRend.PageSizeFor(model.Style);
        return PdfWrt.WriteBytes(pages, pdfSize.Width * 72.0 / 96.0, pdfSize.Height * 72.0 / 96.0);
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
                generatedAt = DateTime.UtcNow,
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
        var target = PrnTgts.ForPosReportKey(model.ReportKey);
        if (target is null)
            return model;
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
            GeneratedAt = DateTime.Now,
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
            FileName = $"{Sanitize(string.IsNullOrWhiteSpace(model.FileName) ? model.Title : model.FileName)}_{DateTime.Now:yyyyMMdd_HHmm}.{ext}"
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
