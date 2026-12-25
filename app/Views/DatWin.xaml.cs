using Microsoft.Win32;
using Npgsql;
using System.Data;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using ShouTech.App.Reporting;
using ShouTech.App.Services;
using ShouTech.Domain;
using ShouTech.Domain.Interfaces;

namespace ShouTech.App.Views;

/// <summary>
/// Data import/export window, owner design 2026-12-23: two adjacent
/// sections. Visual left (Arabic): Import and Export buttons, each
/// with a combo of Excel / PDF / encrypted file; below them the
/// import-file field (Excel, encrypted PDF, or the program's .stei
/// encrypted file — all portable across devices with the same
/// program version); below that the large exportable-data list.
/// Visual right: a small top section that checks the attached file
/// and shows the check result, and below it a non-editable table
/// previewing the attached file with its own columns. Bottom: New
/// (clears everything as if the window just opened) and Close.
/// The engine is unchanged: pre-check against database columns,
/// extra columns with a database place, English headers, dynamic
/// unlimited units, atomic import.
/// </summary>
public partial class DatWin : BaseWin, IWindowMode
{
    protected override string? ScheduleTintName => "Hazel";

    /// <summary>Owner design 2026-12-23: the bottom bar is New +
    /// Close only, so the central six-button pass must not inject
    /// Edit/Delete/Preview/Save into this window.</summary>
    protected override bool ButtonMinimumExempt => true;

    /// <summary>Owner defect 2026-12-23: import/export data did
    /// not appear until the window was dragged taller — the 50%
    /// first-open cap starved the star rows. This data window
    /// opens at its designed size (still trimmed to the work
    /// area) so every section and the data list are visible at
    /// opening with no drag and no dead empty space.</summary>
    protected override bool WorkAreaCapExempt => true;

    /// <summary>Router identity: which side the ribbon asked for.
    /// The window itself always shows both sections.</summary>
    public string ModeKey { get; }
    private const string LogClass = "DataExchange";
    private List<DataExportOption> _allOptions = [];
    private ExcelImportPreview? _lastPreview;
    private string _lastCheckedPath = string.Empty;

    public DatWin() : this(false) { }

    public DatWin(bool exportMode)
    {
        ModeKey = exportMode ? "StructuredExport" : "Import";
        InitializeComponent();
        VisuId.ApplyWindow(this);
        Loaded += (_, _) =>
        {
            RefreshTexts();
            RefreshMetadata();
            UpdatePasswordVisibility();
            _ = LoadOptionsAsync();
        };
    }

    protected override void ApplyLocalizedText() => RefreshTexts();

    protected override void OnLanguageChanged()
    {
        base.OnLanguageChanged();
        RefreshMetadata();
        _ = LoadOptionsAsync();
    }

    private static string L(string key, string fallback)
        => AppServiceHost.Localization.GetString($"DataExchange.{key}", fallback);

    private static void LogOp(string action, string message)
    {
        try { AppServiceHost.Logging.LogOperation(LogClass, action, message); }
        catch (Exception ex) { AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "DatWin.LogOp"); }
    }

    private static void LogWarn(string message)
    {
        try { AppServiceHost.Logging.LogWarning(LogClass, message); }
        catch (Exception ex) { AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "DatWin.LogWarn"); }
    }

    /// <summary>Owner correction 2026-12-23: physical sides are
    /// fixed by his design — in Arabic the check section with the
    /// preview table below it is on the RIGHT and the
    /// import/export section on the LEFT; English mirrors
    /// logically. The shell's native RTL layout mirroring plus
    /// WPF FlowDirection double-mirrored the XAML columns in his
    /// live run (table landed left), so the columns are assigned
    /// explicitly per language here instead of trusting the
    /// XAML column order to survive mirroring.</summary>
    private void ApplySectionSides()
    {
        var arabic = string.Equals(App.CurrentLanguageCode, "ar",
            StringComparison.OrdinalIgnoreCase);
        Grid.SetColumn(RightSection, arabic ? 1 : 0);
        Grid.SetColumn(LeftSection, arabic ? 0 : 1);
        RightSection.Margin = arabic
            ? new Thickness(6, 12, 0, 0) : new Thickness(0, 12, 6, 0);
        LeftSection.Margin = arabic
            ? new Thickness(0, 12, 6, 0) : new Thickness(6, 12, 0, 0);
    }

    private void RefreshTexts()
    {
        ApplySectionSides();
        Title = L("Title", "Data Import & Export");
        TitleText.Text = L("Title", "Data Import & Export");
        PathHintText.Text = L("PortableHint",
            "Excel, PDF and encrypted files work on any device with the same ShouTech version.");
        ContextUserLabel.Text = L("User", "User");
        ContextCompanyLabel.Text = L("Company", "Company");
        ContextDatabaseLabel.Text = L("Database", "Database");
        ContextProviderLabel.Text = L("Provider", "Provider");
        ImportButton.Content = L("Import", "Import");
        ExportButton.Content = L("Export", "Export");
        foreach (var box in new[] { ImportFormatBox, ExportFormatBox })
        {
            if (box.Items.Count < 3) continue;
            ((ComboBoxItem)box.Items[0]).Content = L("ExcelFormat", "Excel (.xlsx)");
            ((ComboBoxItem)box.Items[1]).Content = L("PdfFormat", "PDF (.pdf)");
            ((ComboBoxItem)box.Items[2]).Content = L("EncryptedFormat", "Encrypted file (.stei)");
        }
        ImportFileLabel.Text = L("ImportFile", "Import file");
        ImportBrowseButton.ToolTip = L("Browse", "Choose file");
        ImportHintText.Text = L("ImportDatasetHint",
            "Attach an Excel file, a ShouTech PDF (encrypted PDFs need their password) or an encrypted .stei file. The file is checked against the database columns before anything is imported.");
        PasswordLabel.Text = L("Password", "Package password");
        PasswordConfirmLabel.Text = L("ConfirmPassword", "Confirm password");
        ImportModeLabel.Text = L("ImportModeLabel", "Import mode for master data (e.g. item cards)");
        ImportUpsertRadio.Content = L("ImportUpsertMode",
            "Update / insert only — rows deleted from the file stay in the database");
        ImportReplaceRadio.Content = L("ImportReplaceMode",
            "Wipe missing rows to recycle bin (soft-delete) — can restore from Bin on main window");
        DatasetLabel.Text = L("ExportableData", "Exportable data");
        ExportSearchBox.ToolTip = L("SearchDatasets", "Search datasets");
        StructuredExportHintText.Text = L("ChooseDataset",
            "Select the data, then Export. A PDF exported with a password is an encrypted PDF; without a password it is a plain PDF.");
        CheckTitleText.Text = L("FileCheck", "File check");
        CheckButton.Content = L("CheckFile", "Check file");
        PreviewTitleText.Text = L("AttachedFile", "Attached file");
        NewButton.Content = L("New", "New");
        CloseButton.Content = L("Close", "Close");
        if (string.IsNullOrWhiteSpace(ResultTextBox.Text))
            ResultStatusText.Text = L("Ready", "Ready");
    }

    private string ImportFormat =>
        (ImportFormatBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "xlsx";
    private string ExportFormat =>
        (ExportFormatBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "xlsx";
    private DataExportOption? SelectedOption =>
        ExportItemsList.SelectedItem as DataExportOption;
    private bool FullPackageSelected => SelectedOption?.Key == "$FullPackage";

    private async Task LoadOptionsAsync()
    {
        try
        {
            var selectedKey = SelectedOption?.Key;
            var options = await DataExportSvc.GetAvailableOptionsAsync();
            _allOptions =
            [
                new("$FullPackage", L("FullDatabasePackage", "Full database package (.stei)"), string.Empty),
                .. options
            ];
            ApplyFilter();
            ExportItemsList.SelectedItem =
                _allOptions.FirstOrDefault(x => x.Key == selectedKey) ?? _allOptions[0];
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.ExportFailed, ex, "DatWin.LoadOptionsAsync");
            ResultStatusText.Text = L("Failed", "Operation failed");
            ResultTextBox.Text = ex.Message;
        }
    }

    private void ExportSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsInitialized) ApplyFilter();
    }

    private void ApplyFilter()
    {
        var query = ExportSearchBox?.Text?.Trim() ?? string.Empty;
        var selected = SelectedOption?.Key;
        IEnumerable<DataExportOption> view = _allOptions;
        if (!string.IsNullOrWhiteSpace(query))
            view = view.Where(o =>
                o.DisplayName.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                o.Key.Contains(query, StringComparison.OrdinalIgnoreCase));
        var list = view.ToList();
        ExportItemsList.ItemsSource = list;
        ExportItemsList.SelectedItem =
            list.FirstOrDefault(o => o.Key == selected) ?? (list.Count > 0 ? list[0] : null);
    }

    private void ExportItemsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized) return;
        UpdatePasswordVisibility();
        var path = ImportPathBox.Text.Trim();
        if (path.Length > 0 && IsSupportedImportFile(path) &&
            !string.Equals(Path.GetExtension(path), ".stei", StringComparison.OrdinalIgnoreCase))
            _ = CheckFileAsync();
    }

    private void ImportFormatBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsInitialized) UpdatePasswordVisibility();
    }

    private void ExportFormatBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsInitialized) UpdatePasswordVisibility();
    }

    /// <summary>Password fields appear when either side needs one:
    /// encrypted import/export, or a PDF (password = encrypted PDF).</summary>
    private void UpdatePasswordVisibility()
    {
        var path = ImportPathBox?.Text.Trim() ?? string.Empty;
        var pdfEncrypted = path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) &&
            DataExportSvc.TryReadPdfPayloadInfo(path, out var enc) && enc;
        var need = ImportFormat == "stei" || ExportFormat == "stei" ||
                   ImportFormat == "pdf" || ExportFormat == "pdf" || pdfEncrypted;
        PasswordGrid.Visibility = need ? Visibility.Visible : Visibility.Collapsed;
    }

    private static bool IsSupportedImportFile(string path)
    {
        var ext = Path.GetExtension(path);
        return ext.Equals(".xlsx", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".stei", StringComparison.OrdinalIgnoreCase);
    }

    private void ImportBrowse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = L("Import", "Import"),
            Filter = L("OpenPackage",
                "ShouTech data files (*.xlsx;*.pdf;*.stei)|*.xlsx;*.pdf;*.stei"),
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) == true)
            SetImportFile(dialog.FileName);
    }

    private void SetImportFile(string fileName)
    {
        if (!IsSupportedImportFile(fileName))
        {
            MessageBox.Show(L("InvalidExtension",
                "Choose an Excel file (.xlsx), a PDF (.pdf) or an encrypted ShouTech file (.stei)."),
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        ImportPathBox.Text = fileName;
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        ImportFormatBox.SelectedIndex = ext switch { ".pdf" => 1, ".stei" => 2, _ => 0 };
        _lastPreview = null;
        _lastCheckedPath = string.Empty;
        UpdatePasswordVisibility();
        _ = CheckFileAsync();
    }

    private void ImportDropZone_DragOver(object sender, DragEventArgs e)
    {
        var allowed = e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files &&
            IsSupportedImportFile(files[0]);
        e.Effects = allowed ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void ImportDropZone_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
            SetImportFile(files[0]);
    }

    private void CheckButton_Click(object sender, RoutedEventArgs e) => _ = CheckFileAsync();

    /// <summary>The right-top check: compares the attached file
    /// against the database columns and fills the preview table.
    /// Nothing is inserted here.</summary>
    private async Task CheckFileAsync()
    {
        var path = ImportPathBox.Text.Trim();
        if (path.Length == 0)
        {
            ResultStatusText.Text = L("Ready", "Ready");
            ResultTextBox.Text = L("NoFile", "Select an import file first.");
            return;
        }
        try
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".stei")
            {
                await CheckSteiAsync(path);
                return;
            }
            var option = SelectedOption is { Key: not "$FullPackage" } selected
                ? selected
                : _allOptions.FirstOrDefault(o =>
                    o.Key != "$FullPackage" && o.Policy == DatasetImportPolicy.Master);
            if (option == null)
                throw new InvalidOperationException(L("SelectDataset", "Select a dataset first."));
            var preview = ext == ".pdf"
                ? await DataExportSvc.PreviewPdfAsync(path, option, PasswordBox.Password)
                : await DataExportSvc.PreviewExcelAsync(path, option);
            if (preview.DatasetDiffersFromSelection)
            {
                var match = _allOptions.FirstOrDefault(o => o.Key == preview.DatasetKey);
                if (match != null)
                {
                    ExportItemsList.SelectedItem = match;
                    option = match;
                }
            }
            _lastPreview = preview;
            _lastCheckedPath = path;
            ShowPreviewTable(preview.PreviewHeaders, preview.PreviewRows);
            var lines = new List<string>
            {
                preview.HasIdentityMarker
                    ? L("PreviewMarked", "ShouTech file recognized.")
                    : L("PreviewPlain", "Plain file. Columns were matched by name."),
                $"{L("DatasetType", "Dataset type")}: {option.DisplayName}",
                $"{L("Rows", "Rows")}: {preview.DataRows.ToString("N0", CultureInfo.CurrentCulture)}",
                $"{L("MatchedColumns", "Matched columns")}: {preview.MatchedColumns.Count.ToString(CultureInfo.CurrentCulture)}"
            };
            if (preview.MatchedColumns.Count > 0)
                lines.Add(string.Join(", ", preview.MatchedColumns.Take(12)) +
                          (preview.MatchedColumns.Count > 12 ? ", ..." : ""));
            if (preview.ExtraColumns.Count > 0)
            {
                lines.Add($"{L("ExtraColumns", "Extra columns with a database place")}: {preview.ExtraColumns.Count.ToString(CultureInfo.CurrentCulture)}");
                lines.Add(string.Join(", ", preview.ExtraColumns.Take(8)));
            }
            if (preview.SkippedColumns.Count > 0)
            {
                lines.Add($"{L("SkippedColumns", "Ignored columns")}: {preview.SkippedColumns.Count.ToString(CultureInfo.CurrentCulture)}");
                lines.Add(string.Join(", ", preview.SkippedColumns.Take(8)));
            }
            if (preview.MissingRequired.Count > 0)
                lines.Add($"{L("MissingRequired", "Missing required columns")}: {string.Join(", ", preview.MissingRequired)}");
            lines.AddRange(preview.ValidationErrors.Take(8));
            ResultStatusText.Text = preview.IsValid
                ? L("PreviewReady", "File checked — ready to import")
                : L("PreviewFailed", "This file cannot be imported yet");
            ResultTextBox.Text = string.Join(Environment.NewLine, lines);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.ImportFailed, ex, "DatWin.CheckFileAsync");
            _lastPreview = null;
            ResultStatusText.Text = L("PreviewFailed", "This file cannot be imported yet");
            ResultTextBox.Text = ex.Message;
            ShowPreviewTable([], []);
        }
    }

    private async Task CheckSteiAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(PasswordBox.Password))
        {
            ResultStatusText.Text = L("PreviewFailed", "This file cannot be imported yet");
            ResultTextBox.Text = L("NoPassword", "Enter the package password, then check the file again.");
            ShowPreviewTable([], []);
            return;
        }
        var (manifest, tables) = await SteiSvc.DecodePackageAsync(path, PasswordBox.Password);
        _lastCheckedPath = path;
        var lines = new List<string>
        {
            L("PreviewMarked", "ShouTech file recognized."),
            $"{L("DatasetType", "Dataset type")}: {manifest.DataScope}",
            $"{L("Tables", "Tables")}: {tables.Count.ToString(CultureInfo.CurrentCulture)}",
            $"{L("Rows", "Rows")}: {tables.Values.Sum(r => r.Count).ToString("N0", CultureInfo.CurrentCulture)}"
        };
        lines.AddRange(tables.Select(t => $"{t.Key}: {t.Value.Count.ToString("N0", CultureInfo.CurrentCulture)}"));
        ResultStatusText.Text = L("PreviewReady", "File checked — ready to import");
        ResultTextBox.Text = string.Join(Environment.NewLine, lines);
        // Preview the selected dataset's table, else the first table.
        var table = SelectedOption is { } sel && tables.TryGetValue(sel.TableName, out var chosen)
            ? chosen
            : tables.Values.FirstOrDefault() ?? [];
        var headers = table.Count > 0
            ? table[0].Keys.ToArray()
            : [];
        var rows = table.Take(200).Select(r => (IReadOnlyList<string?>)headers
            .Select(h => r.TryGetValue(h, out var v) ? JsonCellText(v) : null).ToArray()).ToArray();
        ShowPreviewTable(headers, rows);
    }

    private static string? JsonCellText(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => value.GetRawText()
    };

    private void ShowPreviewTable(
        IReadOnlyList<string> headers, IReadOnlyList<IReadOnlyList<string?>> rows)
    {
        PreviewGrid.Columns.Clear();
        var table = new DataTable();
        for (var i = 0; i < headers.Count; i++)
        {
            var name = string.IsNullOrWhiteSpace(headers[i]) ? $"Column {i + 1}" : headers[i];
            var unique = name;
            var suffix = 2;
            while (table.Columns.Contains(unique))
                unique = $"{name} ({suffix++})";
            table.Columns.Add(unique, typeof(string));
            PreviewGrid.Columns.Add(new DataGridTextColumn
            {
                Header = name,
                Binding = new Binding($"[{i}]"),
                IsReadOnly = true
            });
        }
        foreach (var row in rows)
        {
            var cells = new object?[headers.Count];
            for (var i = 0; i < headers.Count; i++)
                cells[i] = i < row.Count ? row[i] : null;
            table.Rows.Add(cells);
        }
        PreviewGrid.ItemsSource = table.DefaultView;
    }

    private async void ImportButton_Click(object sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.Has(PermCat.Data.Import))
        {
            await SecurityAuditLog.WriteAsync(
                GetCurrentCompanyCode(), null, GetCurrentUserName(),
                SecurityAuditLog.DataImportDenied, "DatWin import | user lacks DATA.IMPORT");
            MessageBox.Show(L("ImportNotPermitted",
                "You do not have permission to import data (DATA.IMPORT)."),
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var path = ImportPathBox.Text.Trim();
        if (path.Length == 0)
        {
            MessageBox.Show(L("NoFile", "Select an import file first."),
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var ext = Path.GetExtension(path).ToLowerInvariant();
        var formatExt = ImportFormat switch { "pdf" => ".pdf", "stei" => ".stei", _ => ".xlsx" };
        if (ext != formatExt)
        {
            MessageBox.Show(L("FormatMismatch",
                "The attached file does not match the selected import format."),
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        SetBusy(true);
        try
        {
            var replaceMode = ImportReplaceRadio.IsChecked == true;
            if (ext == ".stei")
            {
                if (string.IsNullOrWhiteSpace(PasswordBox.Password))
                {
                    MessageBox.Show(L("NoPassword", "Enter the package password."),
                        Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                await CheckFileAsync();
                if (!string.Equals(_lastCheckedPath, path, StringComparison.OrdinalIgnoreCase) ||
                    ResultStatusText.Text != L("PreviewReady", "File checked — ready to import"))
                    return;
                if (MessageBox.Show(ResultTextBox.Text, Title,
                        MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
                    return;
                var progress = Progress();
                SteiResult result;
                if (FullPackageSelected)
                    result = await SteiSvc.ImportAsync(path, PasswordBox.Password,
                        simulation: false, progress: progress, ct: CancellationToken.None);
                else if (SelectedOption is { } steiOption)
                    result = await DataExportSvc.ImportDatasetPackageAsync(
                        path, PasswordBox.Password, steiOption,
                        progress: progress, ct: CancellationToken.None);
                else
                    return;
                ShowResult(result, path, export: false);
                return;
            }

            // Excel / PDF: check first, insert only after the check
            // passes and the user confirms; insert is atomic.
            await CheckFileAsync();
            if (_lastPreview is not { IsValid: true } preview)
                return;
            if (replaceMode && !DlgSvc.ConfirmDestructive(this,
                    L("ReplaceConfirm",
                        "This will update/insert every row in the file and move existing company rows that are not in the file to the recycle bin (soft-delete).\n\nYou can restore them from the Archive Bin on the main window. Continue?"),
                    Title, "Common.Replace", "Replace"))
                return;
            var confirm = string.Join(Environment.NewLine,
                $"{L("Rows", "Rows")}: {preview.DataRows.ToString("N0", CultureInfo.CurrentCulture)}",
                $"{L("MatchedColumns", "Matched columns")}: {preview.MatchedColumns.Count.ToString(CultureInfo.CurrentCulture)}",
                preview.ExtraColumns.Count == 0 ? string.Empty
                    : $"{L("ExtraColumns", "Extra columns with a database place")}: {string.Join(", ", preview.ExtraColumns.Take(8))}",
                preview.SkippedColumns.Count == 0 ? string.Empty
                    : $"{L("SkippedColumns", "Ignored columns")}: {string.Join(", ", preview.SkippedColumns.Take(8))}");
            if (MessageBox.Show(confirm, Title, MessageBoxButton.OKCancel,
                    MessageBoxImage.Question) != MessageBoxResult.OK)
                return;
            var option = SelectedOption!;
            var company = AppState.CurrentCompanyCode ?? string.Empty;
            var importResult = ext == ".pdf"
                ? await DataExportSvc.ImportPdfAsync(path, option, company,
                    PasswordBox.Password, replaceMode, CancellationToken.None)
                : await DataExportSvc.ImportExcelAsync(path, option, company,
                    replaceMode, CancellationToken.None);
            ResultStatusText.Text = L("Success", "Completed successfully");
            ResultTextBox.Text = string.Join(Environment.NewLine,
                option.DisplayName,
                $"{L("Mode", "Mode")}: {(replaceMode ? L("Replace", "Wipe to bin (missing rows soft-deleted)") : L("Upsert", "Update / insert only (missing rows kept)"))}",
                $"{L("UpsertedRows", "Written rows")}: {importResult.UpsertedRows.ToString("N0", CultureInfo.CurrentCulture)}",
                $"{L("DeletedRows", "Removed rows")}: {importResult.DeletedRows.ToString("N0", CultureInfo.CurrentCulture)}",
                $"{L("User", "User")}: {GetCurrentUserName()}",
                $"{L("Company", "Company")}: {GetCurrentCompanyCode()}",
                $"{L("Date", "Date")}: {AppClock.LocalNow:yyyy-MM-dd}",
                $"{L("Time", "Time")}: {AppClock.LocalNow:HH:mm:ss}");
            LogOp("Import", $"{ext} | {option.Key} | upserted={importResult.UpsertedRows} | file={path}");
        }
        catch (Exception ex)
        {
            ResultStatusText.Text = L("Failed", "Operation failed");
            ResultTextBox.Text = ex.Message;
            AppHost.Errors.Report(ErrorCodes.ImportFailed, ex, "DatWin.ImportButton_Click");
        }
        finally
        {
            SetBusy(false);
            PasswordBox.Clear();
            PasswordConfirmBox.Clear();
        }
    }

    private async void ExportButton_Click(object sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.Has(PermCat.Data.Export))
        {
            await SecurityAuditLog.WriteAsync(
                GetCurrentCompanyCode(), null, GetCurrentUserName(),
                SecurityAuditLog.DataExportDenied, "DatWin export | user lacks DATA.EXPORT");
            MessageBox.Show(L("ExportNotPermitted",
                "You do not have permission to export data (DATA.EXPORT)."),
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (SelectedOption is not { } option)
        {
            MessageBox.Show(L("SelectDataset", "Select the data to export first."),
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var format = ExportFormat;
        if (FullPackageSelected && format != "stei")
        {
            MessageBox.Show(L("ChooseDatasetForFormat",
                "The full database package is an encrypted file. For Excel or PDF, select one dataset from the list."),
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var password = PasswordBox.Password;
        var encryptedPdf = format == "pdf" && password.Length > 0;
        if ((format == "stei" || encryptedPdf) &&
            (password.Length < 8 ||
             !string.Equals(password, PasswordConfirmBox.Password, StringComparison.Ordinal)))
        {
            MessageBox.Show(password.Length < 8
                    ? L("WeakPassword", "Use a package password of at least 8 characters.")
                    : L("PasswordMismatch", "The package passwords do not match."),
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        SetBusy(true);
        try
        {
            if (FullPackageSelected)
            {
                var dialog = SaveDialog("stei",
                    $"ShouTech_{SanitizeFilePart(GetCurrentCompanyCode())}_{AppClock.LocalNow:yyyyMMdd_HHmmss}.stei");
                if (dialog.ShowDialog(this) != true) return;
                var result = await SteiSvc.ExportAsync(dialog.FileName, password,
                    progress: Progress(), ct: CancellationToken.None);
                ShowResult(result, dialog.FileName, export: true);
                return;
            }

            var model = await DataExportSvc.BuildExportModelAsync(
                option,
                AppState.CurrentCompanyCode ?? string.Empty,
                AppState.CurrentCompanyName ?? GetCurrentCompanyCode(),
                GetCurrentUserName(),
                CancellationToken.None);

            bool completed;
            string outputPath = string.Empty;
            if (format == "xlsx")
            {
                completed = XptServ.ExportExcel(this, model);
            }
            else if (format == "pdf")
            {
                var dialog = SaveDialog("pdf", $"ShouTech_{option.Key}_{AppClock.LocalNow:yyyyMMdd_HHmm}.pdf");
                if (dialog.ShowDialog(this) != true) return;
                outputPath = dialog.FileName;
                var payload = DataExportSvc.CreatePdfPayload(
                    option, model, encryptedPdf ? password : null);
                var visible = encryptedPdf ? CoverModel(option, model) : model;
                var bytes = XptServ.RenderPdfBytes(visible,
                    (DataExportSvc.PdfPayloadAttachmentName, payload));
                await File.WriteAllBytesAsync(outputPath, bytes);
                completed = true;
            }
            else
            {
                var dialog = SaveDialog("stei", DataExportSvc.GetDatasetPackageFileName(option));
                if (dialog.ShowDialog(this) != true) return;
                outputPath = dialog.FileName;
                var result = await DataExportSvc.ExportDatasetPackageAsync(
                    outputPath, password, option, model, Progress(), CancellationToken.None);
                ShowResult(result, outputPath, export: true);
                return;
            }

            ResultStatusText.Text = completed
                ? L("Success", "Completed successfully")
                : L("ExportNotCompleted", "Export was cancelled or could not be completed.");
            if (completed)
            {
                ResultTextBox.Text = string.Join(Environment.NewLine,
                    option.DisplayName,
                    $"{L("Rows", "Rows")}: {model.Rows.Count.ToString("N0", CultureInfo.CurrentCulture)}",
                    $"{L("Format", "Format")}: {(encryptedPdf ? "PDF (encrypted)" : format.ToUpperInvariant())}",
                    outputPath,
                    $"{L("User", "User")}: {GetCurrentUserName()}",
                    $"{L("Company", "Company")}: {GetCurrentCompanyCode()}",
                    $"{L("Date", "Date")}: {AppClock.LocalNow:yyyy-MM-dd}",
                    $"{L("Time", "Time")}: {AppClock.LocalNow:HH:mm:ss}");
                LogOp("Export", $"{format} | {option.Key} | rows={model.Rows.Count}");
                await SecurityAuditLog.WriteAsync(
                    GetCurrentCompanyCode(), null, GetCurrentUserName(),
                    SecurityAuditLog.DataExport,
                    $"format={(encryptedPdf ? "PDF-ENCRYPTED" : format.ToUpperInvariant())} | dataset={option.Key} | table={option.TableName} | rows={model.Rows.Count}");
            }
            else
            {
                LogWarn($"Export cancelled or incomplete | format={format} | dataset={option.Key}");
            }
        }
        catch (Exception ex)
        {
            ResultStatusText.Text = L("Failed", "Operation failed");
            ResultTextBox.Text = ex.Message;
            AppHost.Errors.Report(ErrorCodes.ExportFailed, ex, "DatWin.ExportButton_Click");
        }
        finally
        {
            SetBusy(false);
            PasswordBox.Clear();
            PasswordConfirmBox.Clear();
        }
    }

    /// <summary>Encrypted PDF pages show only this cover; the data
    /// itself travels in the password-encrypted payload.</summary>
    private static XptServ.ExportModel CoverModel(DataExportOption option, XptServ.ExportModel model)
    {
        var columns = new[]
        {
            new RptCol { Key = "Dataset", HeaderTextKey = "Reports.Col.Dataset", Type = RptColType.Text, Width = 220 },
            new RptCol { Key = "Rows", HeaderTextKey = "Reports.Col.Rows", Type = RptColType.WholeNumber, Width = 120 },
            new RptCol { Key = "Note", HeaderTextKey = "Reports.Col.Note", Type = RptColType.Text, Width = 320 }
        };
        var row = new Dictionary<string, object?>
        {
            ["Dataset"] = option.Key,
            ["Rows"] = model.Rows.Count,
            ["Note"] = "Encrypted ShouTech data file. Import it from Data Import & Export with its package password."
        };
        return new XptServ.ExportModel
        {
            ReportKey = model.ReportKey,
            Title = option.DisplayName,
            FileName = model.FileName,
            CompanyName = model.CompanyName,
            GeneratedBy = model.GeneratedBy,
            FilterSummary = model.FilterSummary,
            Columns = columns,
            Rows = [row],
            Rtl = false,
            Translate = key => key,
            TranslateIsEnglish = true
        };
    }

    private static SaveFileDialog SaveDialog(string ext, string fileName) => new()
    {
        Title = L("Export", "Export"),
        Filter = ext switch
        {
            "pdf" => "PDF (*.pdf)|*.pdf",
            "stei" => L("SavePackage", "ShouTech encrypted file (*.stei)|*.stei"),
            _ => "Excel (*.xlsx)|*.xlsx"
        },
        DefaultExt = "." + ext,
        AddExtension = true,
        FileName = fileName,
        OverwritePrompt = true,
        ValidateNames = true
    };

    private Progress<(long done, long total)> Progress() =>
        new(p => OperationProgress.Value =
            p.total <= 0 ? 0 : Math.Min(100, p.done * 100d / p.total));

    private void SetBusy(bool busy)
    {
        ImportButton.IsEnabled = !busy;
        ExportButton.IsEnabled = !busy;
        CheckButton.IsEnabled = !busy;
        NewButton.IsEnabled = !busy;
        OperationProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (busy)
        {
            OperationProgress.Value = 0;
            ResultStatusText.Text = L("Running", "Operation in progress...");
        }
    }

    /// <summary>New: clear every field as if the window just opened.</summary>
    private void NewButton_Click(object sender, RoutedEventArgs e)
    {
        ImportPathBox.Text = string.Empty;
        PasswordBox.Clear();
        PasswordConfirmBox.Clear();
        ExportSearchBox.Text = string.Empty;
        ImportFormatBox.SelectedIndex = 0;
        ExportFormatBox.SelectedIndex = 0;
        ImportUpsertRadio.IsChecked = true;
        _lastPreview = null;
        _lastCheckedPath = string.Empty;
        ShowPreviewTable([], []);
        ResultStatusText.Text = L("Ready", "Ready");
        ResultTextBox.Text = string.Empty;
        OperationProgress.Visibility = Visibility.Collapsed;
        ApplyFilter();
        if (_allOptions.Count > 0)
            ExportItemsList.SelectedItem = _allOptions[0];
        UpdatePasswordVisibility();
    }

    private void ShowResult(SteiResult result, string path, bool export)
    {
        if (export && (result.Success || result.Partial))
            _ = SecurityAuditLog.WriteAsync(
                GetCurrentCompanyCode(), null, GetCurrentUserName(),
                SecurityAuditLog.DataExport,
                $"format=STEI | file={Path.GetFileName(path)} | rows={result.Rows} | tables={result.Tables} | partial={result.Partial}");
        ResultStatusText.Text = result.Success
            ? L("Success", "Completed successfully")
            : result.Partial
                ? L("Partial", "Completed with issues")
                : L("Failed", "Operation failed");
        var lines = new List<string>
        {
            export ? L("ExportResult", "Export result") : L("ImportResult", "Import result"),
            $"{L("Message", "Message")}: {result.Message}",
            $"{L("Rows", "Rows")}: {result.Rows.ToString("N0", CultureInfo.InvariantCulture)}",
            $"{L("FailedRows", "Failed rows")}: {result.FailedRows.ToString("N0", CultureInfo.InvariantCulture)}",
            $"{L("SkippedDuplicates", "Skipped duplicates")}: {result.SkippedDuplicates.ToString("N0", CultureInfo.InvariantCulture)}",
            $"{L("Tables", "Tables")}: {result.Tables.ToString(CultureInfo.InvariantCulture)}",
            $"{L("FailedTables", "Failed tables")}: {result.FailedTables.ToString(CultureInfo.InvariantCulture)}",
            $"{L("Date", "Date")}: {AppClock.LocalNow:yyyy-MM-dd}",
            $"{L("Time", "Time")}: {AppClock.LocalNow:HH:mm:ss}",
            $"{L("User", "User")}: {GetCurrentUserName()}",
            $"{L("Company", "Company")}: {GetCurrentCompanyCode()}",
            $"{(export ? L("OutputFile", "Output file") : L("InputFile", "Input file"))}: {path}"
        };
        if (result.Errors.Count > 0)
        {
            lines.Add(L("Errors", "Details"));
            lines.AddRange(result.Errors.Take(20).Select((x, i) => $"{i + 1}. {x}"));
        }
        ResultTextBox.Text = string.Join(Environment.NewLine, lines);
    }

    private void RefreshMetadata()
    {
        ContextUserValue.Text = GetCurrentUserName();
        ContextCompanyValue.Text = GetCurrentCompanyCode();
        ContextDatabaseValue.Text = GetCurrentDatabaseName();
        ContextProviderValue.Text = GetCurrentProvider();
    }

    private static string GetCurrentUserName()
    {
        try
        {
            var user = AppState.CurrentUser;
            if (user is not null)
                return !string.IsNullOrWhiteSpace(user.FullName) ? user.FullName : user.Username;
        }
        catch (Exception ex) { AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "DatWin.GetCurrentUserName"); }
        return Environment.UserName;
    }

    private static string GetCurrentCompanyCode()
        => string.IsNullOrWhiteSpace(AppState.CurrentCompanyCode) ? "-" : AppState.CurrentCompanyCode!;

    private static string GetCurrentDatabaseName()
    {
        try
        {
            var connection = DatabaseRuntime.GetConnectionString();
            if (DatabaseRuntime.IsSqlite())
            {
                var source = DatabaseRuntime.GetSqliteDataSource(connection);
                if (!string.IsNullOrWhiteSpace(source) &&
                    !source.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
                    return Path.GetFileName(source);
            }
            else if (DatabaseRuntime.IsPostgreSql() && !string.IsNullOrWhiteSpace(connection))
            {
                var builder = new NpgsqlConnectionStringBuilder(connection);
                if (!string.IsNullOrWhiteSpace(builder.Database))
                    return builder.Database;
            }
        }
        catch (Exception ex) { AppHost.Errors.Report(ErrorCodes.DatabaseConnectionFailed, ex, "DatWin.GetCurrentDatabaseName"); }
        return "-";
    }

    private static string GetCurrentProvider() => DatabaseRuntime.GetProvider();

    private static string SanitizeFilePart(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "Company";
        var invalid = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder(value.Length);
        foreach (var ch in value)
            builder.Append(invalid.Contains(ch) ? '_' : ch);
        return builder.ToString();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
