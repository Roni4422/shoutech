using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Data;
using Microsoft.Win32;
using ShouTech.App.Reporting;
using ShouTech.App.Views;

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

    /// <summary>
    /// Asynchronous Excel export for interactive report windows.
    /// The save dialog stays on the UI thread; workbook construction and
    /// compression run in the background so large exports do not freeze WPF.
    /// </summary>
    public static async Task<bool> ExportExcelAsync(Window owner, ExportModel model)
    {
        var path = AskSavePath(owner, model, "xlsx", "Excel Files (*.xlsx)|*.xlsx");
        if (path == null)
            return false;

        var previousCursor = owner.Cursor;
        owner.Cursor = System.Windows.Input.Cursors.Wait;
        try
        {
            var cols = model.Columns.Select(c => new XlsxWrt.Col
            {
                Header = model.Translate(c.HeaderTextKey),
                Width = Math.Max(10, c.Width / 7.0),
                Numeric = RptRend.IsNumeric(c.Type)
            }).ToList();

            path = await Task.Run(() =>
            {
                IEnumerable<IReadOnlyList<object?>> EnumerateRows()
                {
                    foreach (var row in model.Rows)
                    {
                        yield return model.Columns
                            .Select(column => row.TryGetValue(column.Key, out var value) ? value : null)
                            .ToArray();
                    }

                    if (model.Totals != null)
                    {
                        yield return model.Columns
                            .Select(column => model.Totals.TryGetValue(column.Key, out var value) ? value : null)
                            .ToArray();
                    }
                }

                var rowCount = model.Rows.Count + (model.Totals is null ? 0 : 1);
                try
                {
                    XlsxWrt.WriteStreaming(
                        path, model.Title, cols, EnumerateRows(), rowCount,
                        model.Rtl, model.DatasetIdentityHeader);
                }
                catch (IOException) when (File.Exists(path))
                {
                    var alternativePath = CreateAlternativeExportPath(path);
                    XlsxWrt.WriteStreaming(
                        alternativePath, model.Title, cols, EnumerateRows(), rowCount,
                        model.Rtl, model.DatasetIdentityHeader);
                    return alternativePath;
                }

                return path;
            });

            NotifySuccess(owner, path);
            return true;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "XptServ.ExportExcelAsync");
            NotifyFailure(owner, ex);
            return false;
        }
        finally
        {
            owner.Cursor = previousCursor;
        }
    }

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

            try
            {
                XlsxWrt.Write(path, model.Title, cols, rows, model.Rtl, model.DatasetIdentityHeader);
            }
            catch (IOException) when (File.Exists(path))
            {
                // Excel may keep a previously exported workbook open. Preserve that file
                // and write this export to a fresh sibling path instead of failing.
                path = CreateAlternativeExportPath(path);
                XlsxWrt.Write(path, model.Title, cols, rows, model.Rtl, model.DatasetIdentityHeader);
            }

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
    public static byte[] RenderPdfBytes(ExportModel model,
        (string Name, byte[] Bytes)? attachment = null)
        => WithEnglishCulture(() => RenderPdfBytesCore(model, attachment));

    private static byte[] RenderPdfBytesCore(ExportModel model,
        (string Name, byte[] Bytes)? attachment = null)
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
        return PdfWrt.WriteBytes(pages, pdfSize.Width * 72.0 / 96.0, pdfSize.Height * 72.0 / 96.0, attachment);
    }

    // ------------------------------------------------------------------
    // PDF
    // ------------------------------------------------------------------

    private static T WithEnglishCulture<T>(Func<T> action)
    {
        var previousCulture = CultureInfo.CurrentCulture;
        var previousUiCulture = CultureInfo.CurrentUICulture;
        var english = CultureInfo.GetCultureInfo("en-US");
        try
        {
            CultureInfo.CurrentCulture = english;
            CultureInfo.CurrentUICulture = english;
            return action();
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
            CultureInfo.CurrentUICulture = previousUiCulture;
        }
    }

    public static bool ExportPdf(Window owner, ExportModel model)
    {
        var path = AskSavePath(owner, model, "pdf", "PDF Files (*.pdf)|*.pdf");
        if (path == null)
            return false;

        try
        {
            return WithEnglishCulture(() =>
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
            });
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

    private static byte[] SerializeEncryptedPayload(ExportModel model)
    {
        var payload = new
        {
            report = model.ReportKey,
            title = model.Title,
            company = model.CompanyName,
            generatedBy = model.GeneratedBy,
            generatedAt = DateTime.UtcNow,
            filters = model.FilterSummary,
            columns = model.Columns.Select(c => new
            {
                c.Key,
                c.HeaderTextKey,
                header = model.Translate(c.HeaderTextKey),
                type = c.Type switch
                {
                    RptColType.WholeNumber => "Integer",
                    RptColType.FractionalNumber => "Decimal",
                    _ => c.Type.ToString()
                }
            }),
            rows = model.Rows
        };
        return JsonSerializer.SerializeToUtf8Bytes(payload);
    }

    public static bool ExportEncrypted(Window owner, ExportModel model)
    {
        var path = AskSavePath(owner, model, "shx", "ShouTech Data (*.shx)|*.shx");
        if (path == null)
            return false;

        try
        {
            var json = SerializeEncryptedPayload(model);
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

    public static void PreviewGrid(
        Window owner,
        DataGrid grid,
        string reportKey,
        string title,
        string companyName,
        string filterSummary)
        => Preview(owner, BuildGridExportModel(owner, grid, reportKey, title, companyName, filterSummary));

    public static void PrintGrid(
        Window owner,
        DataGrid grid,
        string reportKey,
        string title,
        string companyName,
        string filterSummary)
        => Print(owner, BuildGridExportModel(owner, grid, reportKey, title, companyName, filterSummary));

    private static ExportModel BuildGridExportModel(
        Window owner,
        DataGrid grid,
        string reportKey,
        string title,
        string companyName,
        string filterSummary)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(grid);
        var visibleColumns = grid.Columns
            .Where(column => column.Visibility == Visibility.Visible)
            .ToList();
        if (visibleColumns.Count == 0)
            throw new InvalidOperationException("The selected table has no visible columns.");

        var firstRow = grid.Items.Cast<object>()
            .FirstOrDefault(item => item != CollectionView.NewItemPlaceholder);
        if (firstRow == null)
            throw new InvalidOperationException("There are no rows to print or preview.");

        var definitions = visibleColumns.Select((column, index) =>
        {
            var path = column.SortMemberPath;
            if (string.IsNullOrWhiteSpace(path) && column is DataGridBoundColumn bound
                && bound.Binding is Binding binding)
                path = binding.Path?.Path;
            if (string.IsNullOrWhiteSpace(path))
                path = "Column" + index.ToString(CultureInfo.InvariantCulture);
            var propertyType = ResolvePropertyType(firstRow, path);
            return new
            {
                Key = path,
                Header = Convert.ToString(column.Header, CultureInfo.CurrentCulture) ?? path,
                Type = ResolveColumnType(propertyType),
                Width = Math.Max(48, double.IsFinite(column.ActualWidth) ? column.ActualWidth : 120)
            };
        }).ToList();

        var rows = grid.Items.Cast<object>()
            .Where(item => item != CollectionView.NewItemPlaceholder)
            .Select(item => (IReadOnlyDictionary<string, object?>)definitions.ToDictionary(
                column => column.Key,
                column => ReadPropertyValue(item, column.Key),
                StringComparer.Ordinal))
            .ToList();

        return new ExportModel
        {
            ReportKey = string.IsNullOrWhiteSpace(reportKey) ? "GRID_PREVIEW" : reportKey,
            Title = title,
            CompanyName = companyName,
            GeneratedBy = AppState.CurrentUser?.Username ?? string.Empty,
            FilterSummary = filterSummary,
            Columns = definitions.Select(column => new RptCol
            {
                Key = column.Key,
                HeaderTextKey = column.Header,
                Type = column.Type,
                Width = column.Width
            }).ToList(),
            Rows = rows,
            Rtl = owner.FlowDirection == FlowDirection.RightToLeft,
            Translate = key => key
        };
    }

    private static Type? ResolvePropertyType(object row, string path)
    {
        var currentType = row.GetType();
        foreach (var segment in path.Split('.'))
        {
            var descriptor = TypeDescriptor.GetProperties(currentType).Find(segment, true);
            if (descriptor == null)
                return null;
            currentType = descriptor.PropertyType;
        }
        return currentType;
    }

    private static object? ReadPropertyValue(object row, string path)
    {
        object? current = row;
        foreach (var segment in path.Split('.'))
        {
            if (current == null)
                return null;
            if (current is System.Collections.IDictionary dictionary)
            {
                current = dictionary.Contains(segment) ? dictionary[segment] : null;
                continue;
            }
            current = TypeDescriptor.GetProperties(current).Find(segment, true)?.GetValue(current);
        }
        return current;
    }

    private static RptColType ResolveColumnType(Type? type)
    {
        type = Nullable.GetUnderlyingType(type ?? typeof(string)) ?? type;
        if (type == typeof(DateTime) || type == typeof(DateTimeOffset))
            return RptColType.DateTime;
        if (type == typeof(bool))
            return RptColType.Boolean;
        if (type == typeof(byte) || type == typeof(short) || type == typeof(int)
            || type == typeof(long) || type == typeof(uint) || type == typeof(ulong))
            return RptColType.WholeNumber;
        if (type == typeof(decimal) || type == typeof(double) || type == typeof(float))
            return RptColType.FractionalNumber;
        return RptColType.Text;
    }

    public static void Preview(Window owner, ExportModel model)
    {
        try
        {
            model = WithEffectiveStyle(model);
            var setup = PageSetup.FromReportPageSize(
                model.Style?.PageSize, model.Style?.MarginMm ?? 12, model.Style?.IsLandscape ?? false);
            new PrintPreviewWin(owner, model.Title, model.Title,
                pageSetup => CreatePaginator(WithPageSetup(model, pageSetup)), setup).ShowDialog();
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

        var paginator = CreatePaginator(model);
        dialog.PrintDocument(paginator, $"{model.Title} - {model.CompanyName}");
    }

    private static ExportModel WithPageSetup(ExportModel model, PageSetup setup)
    {
        var current = model.Style ?? new RptStyle();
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
            CompanyAddress = model.CompanyAddress,
            Style = new RptStyle
            {
                TitleFontFamily = current.TitleFontFamily,
                TitleFontSize = current.TitleFontSize,
                TitleBold = current.TitleBold,
                HeaderFontFamily = current.HeaderFontFamily,
                HeaderFontSize = current.HeaderFontSize,
                HeaderBold = current.HeaderBold,
                HeaderBackColor = current.HeaderBackColor,
                HeaderTextColor = current.HeaderTextColor,
                BodyFontFamily = current.BodyFontFamily,
                BodyFontSize = current.BodyFontSize,
                TotalsFontFamily = current.TotalsFontFamily,
                TotalsFontSize = current.TotalsFontSize,
                TotalsBold = current.TotalsBold,
                BandingColor = current.BandingColor,
                ShowGridLines = current.ShowGridLines,
                PageSize = setup.ToReportPageSize(),
                MarginMm = setup.MarginTopMm,
                IsLandscape = setup.Landscape,
                ShowCompanyAddress = current.ShowCompanyAddress
            }
        };
    }

    private static RptPaginator CreatePaginator(ExportModel model)
    {
        var pageCount = PageCount(model);
        return new RptPaginator(pageCount, i =>
            RptRend.BuildPage(BuildPageModel(model, i, pageCount)))
        {
            PageSize = RptRend.PageSizeFor(model.Style)
        };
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

    private static string CreateAlternativeExportPath(string originalPath)
    {
        var directory = Path.GetDirectoryName(originalPath) ?? string.Empty;
        var stem = Path.GetFileNameWithoutExtension(originalPath);
        var extension = Path.GetExtension(originalPath);
        var candidate = Path.Combine(directory, $"{stem}_{DateTime.Now:yyyyMMdd_HHmmss_fff}{extension}");
        var suffix = 2;
        while (File.Exists(candidate))
            candidate = Path.Combine(directory, $"{stem}_{DateTime.Now:yyyyMMdd_HHmmss_fff}_{suffix++}{extension}");
        return candidate;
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
