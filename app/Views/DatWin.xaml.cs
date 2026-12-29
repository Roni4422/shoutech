using Microsoft.Win32;
using Npgsql;
using System.Data;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Collections.ObjectModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using ShouTech.App.Services;
using ShouTech.Domain;
using ShouTech.Domain.Interfaces;

namespace ShouTech.App.Views;

/// <summary>
/// Compact ShouTech data exchange window.
/// The UI deliberately does not claim a successful import/export until the data engine completes it.
/// </summary>
public partial class DatWin : BaseWin, IWindowMode
{
    protected override string? ScheduleTintName => "Hazel";
    /// <summary>Owner design 2026-12-23: bottom bar is New + Close.</summary>
    protected override bool ButtonMinimumExempt => true;
    private enum ExchangeMode { Import, Export, StructuredExport }
    private ExchangeMode _mode = ExchangeMode.Import;

    /// <summary>Step 11 router identity (IWindowMode): the CURRENT
    /// exchange mode. DatWin is the one mode-ful window that can switch
    /// mode live (its mode cards do exactly this), so the key tracks
    /// the current mode: a request for the mode the user already
    /// switched to reactivates this window, and a request for another
    /// mode opens a second instance in that mode (sweep S-3).</summary>
    public string ModeKey => _mode.ToString();
    private string _lastDetails = string.Empty;
    private string _structuredExportFormat = "xlsx";
    private const string LogCategory = "DataExchange";
    private static readonly JsonSerializerOptions ProjectJsonOptions = new() { WriteIndented = true };
    private List<DataExportOption> _allExportOptions = [];
    private readonly HashSet<string> _selectedExportKeys = new(StringComparer.OrdinalIgnoreCase);
    private bool _refreshingExportList;
    private bool _applyingImportProject;
    private readonly ObservableCollection<ImportMappingRow> _importMappingRows = [];
    private readonly ObservableCollection<ImportStageIssueRow> _importStageIssues = [];
    private List<ImportProjectProfile> _importProjects = [];
    private sealed record ExchangeJobRecord(
        DateTime CompletedUtc,
        string Operation,
        string Dataset,
        string Format,
        string Status,
        long Rows,
        string FileName,
        string Company,
        string User,
        string? ApprovedBy = null,
        int SkippedRows = 0);

    private sealed record ImportApproval(UserInfo Approver, string Reason);

    private sealed class ImportMappingRow
    {
        public string SourceHeader { get; init; } = string.Empty;
        public string? TargetField { get; set; }
        public IReadOnlyList<string> AllowedFields { get; init; } = [];
    }

    private sealed record ImportProjectProfile(
        string Name,
        string DatasetKey,
        bool ReplaceMode,
        bool RequireValidationApproval,
        Dictionary<string, string> ColumnMappings,
        DateTime UpdatedUtc);

    private sealed class ImportStageIssueRow
    {
        public int RowNumber { get; init; }
        public string Column { get; init; } = string.Empty;
        public string Message { get; init; } = string.Empty;
        public bool SkipRow { get; set; }
    }

    public DatWin() : this(ExchangeMode.Import)
    {
    }

    public DatWin(bool exportMode) : this(exportMode ? ExchangeMode.StructuredExport : ExchangeMode.Import)
    {
    }

    private DatWin(ExchangeMode mode)
    {
        _mode = mode;
        InitializeComponent();
        // BaseWin applies the shared visual identity and window behavior.
        // Keep startup initialization isolated so an optional data-source
        // failure cannot prevent the exchange window from being displayed.
        Loaded += (_, _) =>
        {
            try
            {
                RefreshTexts();
                ApplyMode();
                RefreshMetadata();
                LoadImportProjects();
                ImportMappingGrid.ItemsSource = _importMappingRows;
                ImportStageGrid.ItemsSource = _importStageIssues;
                _ = LoadExportOptionsAsync();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex,
                    "DatWin.InitializeWindow");
                ResultStatusText.Text = L("Failed", "Operation failed");
                ResultTextBox.Text = ex.GetBaseException().Message;
                _lastDetails = ResultTextBox.Text;
                DetailsButton.IsEnabled = true;
            }
        };
    }

    /// <summary>BaseWin localization hook: applies every window string.</summary>
    protected override void ApplyLocalizedText() => RefreshTexts();

    /// <summary>BaseWin language-change hook: re-applies mode, context and datasets.</summary>
    protected override void OnLanguageChanged()
    {
        base.OnLanguageChanged();
        ApplyMode();
        RefreshMetadata();
        _ = LoadExportOptionsAsync();
    }

    private static string L(string key, string fallback)
        => AppServiceHost.Localization.GetString($"DataExchange.{key}", fallback);

    private static string FormatLocalized(string key, string fallback, params object?[] args)
    {
#pragma warning disable CA1863
        return string.Format(CultureInfo.CurrentCulture, L(key, fallback), args);
#pragma warning restore CA1863
    }

    private static void LogInfo(string message)
    {
        try { AppServiceHost.Logging.LogInfo(LogCategory, message); } catch (Exception logEx) { AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, logEx, "DatWin.LogInfo"); }
    }

    private static void LogWarn(string message)
    {
        try { AppServiceHost.Logging.LogWarning(LogCategory, message); } catch (Exception logEx) { AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, logEx, "DatWin.LogWarn"); }
    }

    private static void LogError(string message, Exception? ex = null)
    {
        try
        {
            if (ex != null) AppServiceHost.Logging.LogError(LogCategory, message, ex);
            else AppServiceHost.Logging.LogError(LogCategory, message);
        }
        catch (Exception logEx) { AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, logEx, "DatWin.LogError"); }
    }

    private static void LogOp(string action, string message)
    {
        try { AppServiceHost.Logging.LogOperation(LogCategory, action, message); } catch (Exception logEx) { AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, logEx, "DatWin.LogOp"); }
    }


    protected override bool WorkAreaCapExempt => true;

    /// <summary>Owner sides 2026-12-23: Arabic check+table
    /// RIGHT, controls LEFT; English mirrored. Explicit column
    /// assignment because shell RTL + WPF FlowDirection
    /// double-mirrored the Arabic window.</summary>
    private void ApplySectionSides()
    {
        var arabic = System.Globalization.CultureInfo.CurrentUICulture
            .TwoLetterISOLanguageName == "ar";
        Grid.SetColumn(RightSection, arabic ? 2 : 0);
        Grid.SetColumn(LeftSection, arabic ? 0 : 2);
        var cols = WorkspaceGrid.ColumnDefinitions;
        cols[0].Width = arabic ? new GridLength(380) : new GridLength(1, GridUnitType.Star);
        cols[0].MinWidth = arabic ? 320 : 360;
        cols[2].Width = arabic ? new GridLength(1, GridUnitType.Star) : new GridLength(380);
        cols[2].MinWidth = arabic ? 360 : 320;
    }

    private void RefreshTexts()
    {
        ApplySectionSides();
        Title = L("Title", "Data Import &amp; Export");
        TitleText.Text = L("Title", "Data Import &amp; Export");
        DropZoneTitleText.Text = L("DropFileHere", "Drag & drop the import file here");
        DropZoneHintText.Text = L("DropFileHint", ".stei package or .xlsx workbook — or use the Browse button");
        ContextUserLabel.Text = L("User", "User");
        ContextCompanyLabel.Text = L("Company", "Company");
        ContextDatabaseLabel.Text = L("Database", "Database");
        ContextProviderLabel.Text = L("Provider", "Provider");
        StructuredExportHintText.Text = L("ChooseDataset", "Choose a dataset and export it as Excel, PDF or an encrypted STEI package.");
        ImportButton.Content = L("Import", "Import");
        ExportButton.Content = L("Export", "Export");
        CheckTitleText.Text = L("FileCheck", "File check");
        CheckButton.Content = L("CheckFile", "Check file");
        PreviewTitleText.Text = L("AttachedFile", "Attached file");
        NewButton.Content = L("New", "New");
        PathHintText.Text = L("PortableHint",
            "Excel, PDF and encrypted files work on any device with the same ShouTech version.");
        foreach (var box in new[] { ImportFormatBox, ExportFormatBox })
        {
            if (box.Items.Count < 3) continue;
            ((ComboBoxItem)box.Items[0]).Content = L("ExcelFormat", "Excel (.xlsx)");
            ((ComboBoxItem)box.Items[1]).Content = L("PdfFormat", "PDF (.pdf)");
            ((ComboBoxItem)box.Items[2]).Content = L("EncryptedFormat", "Encrypted file (.stei)");
        }
        ResultTitleText.Text = L("Result", "Operation result");
        DetailsButton.Content = L("Details", "View details");
        CloseButton.Content = L("Close", "Close");
        if (HistoryButton != null)
            HistoryButton.Content = L("History", "History");
        if (RefreshImportMappingButton != null)
            RefreshImportMappingButton.Content = L("Recheck", "Recheck");
        ImportBrowseButton.ToolTip = L("Browse", "Choose file");
        ExportBrowseButton.ToolTip = L("Browse", "Choose destination");
        if (ExportSearchBox != null)
            ExportSearchBox.ToolTip = L("SearchDatasets", "Search datasets");
        if (SelectAllExportButton != null)
            SelectAllExportButton.Content = L("SelectAllShown", "Select all shown");
        if (ClearExportSelectionButton != null)
            ClearExportSelectionButton.Content = L("ClearSelection", "Clear selection");
        UpdateExportSelectionCount();
        ImportPasswordLabel.Text = L("Password", "Package password");
        PackageInfoButton.Content = L("ReadFileInfo", "Read file info");
        ExportPasswordLabel.Text = L("Password", "Package password");
        ExportPasswordConfirmLabel.Text = L("ConfirmPassword", "Confirm password");
        DatasetPasswordLabel.Text = L("Password", "Package password");
        DatasetPasswordConfirmLabel.Text = L("ConfirmPassword", "Confirm password");
        ImportDatasetLabel.Text = L("DatasetType", "Dataset type");
        if (TemplateButton != null)
            TemplateButton.Content = L("DownloadTemplate", "Download blank template");
        if (ImportMappingTitle != null)
            ImportMappingTitle.Text = L("ColumnMapping", "Column mapping");
        if (ImportMappingGrid?.Columns.Count >= 2)
        {
            ImportMappingGrid.Columns[0].Header = L("SourceColumn", "Source column");
            ImportMappingGrid.Columns[1].Header = L("TargetField", "Target field");
        }
        if (ImportProjectBox != null)
            ImportProjectBox.ToolTip = L("LoadProject", "Load a saved import project");
        if (RequireApprovalCheckBox != null)
            RequireApprovalCheckBox.Content = L("RequireValidationApproval", "Require a second user with DATA.VALIDATE to approve imports");
        if (SaveImportProjectButton != null)
            SaveImportProjectButton.Content = L("SaveProject", "Save project");
        if (ImportProjectNameBox != null)
            ImportProjectNameBox.ToolTip = L("ProjectName", "Import project name");
        ImportHintText.Text = L("ImportDatasetHint", "Choose a .stei package or Excel file. For materials, download the blank template; leave Internal ID blank for new materials and keep it unchanged to update existing cards. Fill only fields you intend to change.");
        if (ImportStagingTitle != null)
            ImportStagingTitle.Text = L("ImportStagingTitle", "Validation staging — review invalid master-data rows and choose which to skip");
        if (ImportStageGrid?.Columns.Count >= 4)
        {
            ImportStageGrid.Columns[0].Header = L("StageRow", "Row");
            ImportStageGrid.Columns[1].Header = L("StageField", "Field");
            ImportStageGrid.Columns[2].Header = L("StageIssue", "Validation issue");
            ImportStageGrid.Columns[3].Header = L("StageSkip", "Skip row");
        }
        if (ImportModeLabel != null)
            ImportModeLabel.Text = L("ImportModeLabel", "Import mode for master data");
        if (ImportUpsertRadio != null)
            ImportUpsertRadio.Content = L("ImportUpsertMode", "Update / insert only — rows deleted from Excel stay in the database");
        if (ImportReplaceRadio != null)
            ImportReplaceRadio.Content = L("ImportReplaceMode", "Wipe missing rows to recycle bin (soft-delete) — can restore from Bin on main window");
        if (ImportReplaceHintText != null)
            ImportReplaceHintText.Text = L("ImportReplaceHint", "Example: export a master-data dataset, remove selected records in Excel, then import. Upsert keeps missing records unchanged; Replace moves missing records to the recycle bin so they can be restored later.");
        StructuredExportHintText.Text = L("ChooseDataset", "Select a data type to export as Excel, PDF or an encrypted STEI package. Excel files include a hidden encrypted type marker; edit data cells, not column headers.");
    }

    private void ApplyMode()
    {
        // Owner design 2026-12-23: both sections always visible.
        // Left: Import/Export buttons + combos, import-file field,
        // exportable-data list. Right: file check + preview table
        // (+ v3 column mapping / staging). ExportPanel (full
        // package destination) shows only for a full export.
        ImportPanel.Visibility = Visibility.Visible;
        DatasetPanel.Visibility = Visibility.Visible;
        ExportPanel.Visibility = _mode == ExchangeMode.Export
            ? Visibility.Visible : Visibility.Collapsed;
        PathHintText.Text = L("PortableHint",
            "Excel, PDF and encrypted files work on any device with the same ShouTech version.");
        ResultStatusText.Text = L("Ready", "Ready");
        OperationProgress.Visibility = Visibility.Collapsed;
        DetailsButton.IsEnabled = false;
        UpdateDatasetPasswordVisibility();
        UpdateRightWorkspaceRows();
    }

    private void ImportButton_Click(object sender, RoutedEventArgs e)
    {
        _mode = ExchangeMode.Import;
        var path = ImportPathBox.Text.Trim();
        var format = (ImportFormatBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "xlsx";
        var ext = Path.GetExtension(path).ToLowerInvariant();
        var wanted = format switch { "pdf" => ".pdf", "stei" => ".stei", _ => ".xlsx" };
        if (path.Length > 0 && ext != wanted && ext != ".zip")
        {
            MessageBox.Show(L("FormatMismatch",
                "The attached file does not match the selected import format."),
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        StartButton_Click(sender, e);
    }

    private void ExportButton_Click(object sender, RoutedEventArgs e)
    {
        var format = (ExportFormatBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "xlsx";
        _structuredExportFormat = format;
        // No dataset selected + encrypted = full database package.
        _mode = format == "stei" && GetSelectedExportOptions().Count == 0
            ? ExchangeMode.Export
            : ExchangeMode.StructuredExport;
        ApplyMode();
        StartButton_Click(sender, e);
    }

    private void ImportFormatBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsInitialized) UpdateDatasetPasswordVisibility();
    }

    private void CheckButton_Click(object sender, RoutedEventArgs e)
    {
        var path = ImportPathBox.Text.Trim();
        if (path.Length == 0)
        {
            ResultStatusText.Text = L("Ready", "Ready");
            ResultTextBox.Text = L("NoFile", "Select an import file first.");
            return;
        }
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".stei")
            PackageInfoButton_Click(sender, e);
        else if (ext == ".pdf")
            _ = PreviewPdfImportAsync(path);
        else
            _ = PreviewImportAsync(path);
    }

    /// <summary>New: clear every field as if the window just opened.</summary>
    private void NewButton_Click(object sender, RoutedEventArgs e)
    {
        ImportPathBox.Text = string.Empty;
        ExportPathBox.Text = string.Empty;
        ImportPasswordBox.Clear();
        ExportPasswordBox.Clear();
        ExportPasswordConfirmBox.Clear();
        DatasetPasswordBox.Clear();
        DatasetPasswordConfirmBox.Clear();
        ExportSearchBox.Text = string.Empty;
        ImportProjectNameBox.Text = string.Empty;
        ImportFormatBox.SelectedIndex = 0;
        ExportFormatBox.SelectedIndex = 0;
        ImportUpsertRadio.IsChecked = true;
        RequireApprovalCheckBox.IsChecked = false;
        ShowPreviewTable([], []);
        ResultStatusText.Text = L("Ready", "Ready");
        ResultTextBox.Text = string.Empty;
        DetailsButton.IsEnabled = false;
        OperationProgress.Visibility = Visibility.Collapsed;
        _mode = ExchangeMode.Import;
        ApplyMode();
    }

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

    private async Task PreviewPdfImportAsync(string path)
    {
        try
        {
            if (ImportDatasetBox.SelectedItem is not DataExportOption option ||
                option.Key == "$FullPackage")
            {
                ResultTextBox.Text = L("SelectDatasetBeforePreview",
                    "Select the dataset that this file belongs to, then the columns will be checked.");
                return;
            }
            var preview = await DataExportSvc.PreviewPdfAsync(
                path, option, ImportPasswordBox.Password);
            ShowPreviewTable(preview.PreviewHeaders, preview.PreviewRows);
            UpdateImportStaging(preview.Issues);
            ResultStatusText.Text = preview.IsValid
                ? L("PreviewReady", "File checked — ready to import")
                : L("PreviewFailed", "This file cannot be imported yet");
            ResultTextBox.Text = BuildExcelImportPreviewSummary(option, preview);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.ImportFailed, ex, "DatWin.PreviewPdfImportAsync");
            ResultStatusText.Text = L("PreviewFailed", "This file cannot be imported yet");
            ResultTextBox.Text = ex.Message;
            ShowPreviewTable([], []);
        }
    }

    private void ExportFormatBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized)
            return;

        if ((ExportFormatBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() is { } format)
            _structuredExportFormat = format;
        UpdateDatasetPasswordVisibility();
    }

    private void UpdateDatasetPasswordVisibility()
    {
        // Password = encrypted file / encrypted PDF.
        DatasetPasswordGrid.Visibility =
            (ExportFormatBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() is "stei" or "pdf"
                ? Visibility.Visible
                : Visibility.Collapsed;
    }

    private async Task LoadExportOptionsAsync()
    {
        try
        {
            var importSelectedKey = (ImportDatasetBox.SelectedItem as DataExportOption)?.Key;
            var options = await DataExportSvc.GetAvailableOptionsAsync();
            _allExportOptions = options.ToList();
            if (_selectedExportKeys.Count == 0 && _allExportOptions.Count > 0)
                _selectedExportKeys.Add(_allExportOptions[0].Key);
            ApplyExportFilter();
            var importOptions = new List<DataExportOption>
            {
                new("$FullPackage", L("FullDatabasePackage", "Full database package (.stei)"), string.Empty)
            };
            importOptions.AddRange(options.Where(x => !x.IsSystemInfo));
            ImportDatasetBox.ItemsSource = importOptions;
            ImportDatasetBox.SelectedItem = importOptions.FirstOrDefault(x => x.Key == importSelectedKey)
                ?? importOptions[0];
            if (options.Count > 0)
            {
                ResultStatusText.Text = L("Ready", "Ready");
            }
            else
            {
                ResultStatusText.Text = L("NoDatasets", "No exportable datasets were found.");
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.ExportFailed, ex, "DatWin.LoadExportOptionsAsync");
            ResultStatusText.Text = L("Failed", "Operation failed");
            ResultTextBox.Text = ex.Message;
            _lastDetails = ResultTextBox.Text;
            DetailsButton.IsEnabled = true;
        }
    }


    private void ExportSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized)
            return;
        ApplyExportFilter();
    }

    private void ApplyExportFilter()
    {
        var query = ExportSearchBox?.Text?.Trim() ?? string.Empty;
        var previous = ExportItemsList.SelectedItems.Cast<DataExportOption>()
            .Select(option => option.Key).ToArray();
        foreach (var key in previous)
            _selectedExportKeys.Add(key);

        IEnumerable<DataExportOption> view = _allExportOptions;
        if (!string.IsNullOrWhiteSpace(query))
            view = view.Where(option =>
                option.DisplayName.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                option.Key.Contains(query, StringComparison.OrdinalIgnoreCase));
        var list = view.ToList();

        _refreshingExportList = true;
        try
        {
            ExportItemsList.ItemsSource = list;
            foreach (var option in list)
                if (_selectedExportKeys.Contains(option.Key))
                    ExportItemsList.SelectedItems.Add(option);
        }
        finally
        {
            _refreshingExportList = false;
        }
        UpdateExportSelectionCount();
    }

    private void ExportItemsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingExportList)
            return;
        foreach (DataExportOption option in e.RemovedItems)
            _selectedExportKeys.Remove(option.Key);
        foreach (DataExportOption option in e.AddedItems)
            _selectedExportKeys.Add(option.Key);
        UpdateExportSelectionCount();
    }

    private void SelectAllExportButton_Click(object sender, RoutedEventArgs e)
    {
        foreach (var option in ExportItemsList.Items.Cast<DataExportOption>())
            _selectedExportKeys.Add(option.Key);
        _refreshingExportList = true;
        try
        {
            ExportItemsList.SelectAll();
        }
        finally
        {
            _refreshingExportList = false;
        }
        UpdateExportSelectionCount();
    }

    private void ClearExportSelectionButton_Click(object sender, RoutedEventArgs e)
    {
        _selectedExportKeys.Clear();
        _refreshingExportList = true;
        try
        {
            ExportItemsList.SelectedItems.Clear();
        }
        finally
        {
            _refreshingExportList = false;
        }
        UpdateExportSelectionCount();
    }

    private void UpdateExportSelectionCount()
    {
        if (ExportSelectionCountText == null)
            return;
        var count = _selectedExportKeys.Count;
        ExportSelectionCountText.Text = FormatLocalized("SelectedCount", "{0} selected", count);
    }

    private List<DataExportOption> GetSelectedExportOptions()
        => _allExportOptions.Where(option => _selectedExportKeys.Contains(option.Key)).ToList();

    private async Task ExportSelectedDatasetsToZipAsync(List<DataExportOption> options)
    {
        var dialog = new SaveFileDialog
        {
            Title = L("Export", "Export Data"),
            Filter = L("DatasetBatchZip", "Excel dataset collection (*.zip)|*.zip"),
            DefaultExt = ".zip",
            AddExtension = true,
            FileName = $"ShouTech_{SanitizeFilePart(GetCurrentCompanyCode())}_Datasets_{DateTime.Now:yyyyMMdd_HHmmss}.zip",
            OverwritePrompt = true,
            ValidateNames = true
        };
        if (dialog.ShowDialog(this) != true)
            return;

        var companyCode = AppState.CurrentCompanyCode ?? string.Empty;
        var companyName = AppState.CurrentCompanyName ?? GetCurrentCompanyCode();
        var actor = GetCurrentUserName();
        var successes = new List<string>();
        var failures = new List<string>();
        var exportedRows = 0;

        await using (var file = new FileStream(dialog.FileName, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        using (var archive = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: false, Encoding.UTF8))
        {
            for (var index = 0; index < options.Count; index++)
            {
                var option = options[index];
                OperationProgress.Value = (index * 100d) / Math.Max(1, options.Count);
                ResultStatusText.Text = FormatLocalized("ExportingDatasetProgress", "Exporting {0} of {1}: {2}", index + 1, options.Count, option.DisplayName);
                try
                {
                    var model = await DataExportSvc.BuildExportModelAsync(
                        option, companyCode, companyName, actor, CancellationToken.None);
                    var bytes = XptServ.RenderExcelBytes(model);
                    var entryName = $"{index + 1:000}_{SanitizeFilePart(option.Key)}.xlsx";
                    var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
                    await using (var entryStream = entry.Open())
                        await entryStream.WriteAsync(bytes);

                    exportedRows += model.Rows.Count;
                    successes.Add($"{option.Key}	{model.Rows.Count}	{entryName}");
                    await SecurityAuditLog.WriteAsync(
                        GetCurrentCompanyCode(), null, actor, SecurityAuditLog.DataExport,
                        $"format=XLSX | dataset={option.Key} | table={option.TableName} | rows={model.Rows.Count} | batch={Path.GetFileName(dialog.FileName)}");
                    LogOp("Export.Batch.Dataset",
                        $"XLSX | {option.Key} | rows={model.Rows.Count} | user={actor} | company={GetCurrentCompanyCode()}");
                }
                catch (Exception ex)
                {
                    failures.Add($"{option.Key}	{option.DisplayName}	{ex.Message}");
                    LogWarn($"Batch export skipped | dataset={option.Key} | reason={ex.Message}");
                }
            }

            var manifest = archive.CreateEntry("manifest.tsv", CompressionLevel.Optimal);
            await using (var stream = manifest.Open())
            await using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                await writer.WriteLineAsync("DatasetKey	Rows	File");
                foreach (var line in successes)
                    await writer.WriteLineAsync(line);
                await writer.WriteLineAsync();
                await writer.WriteLineAsync("FailedDatasetKey	DisplayName	Reason");
                foreach (var line in failures)
                    await writer.WriteLineAsync(line);
            }
        }

        var succeeded = successes.Count;
        ResultStatusText.Text = succeeded == options.Count
            ? L("Success", "Completed successfully")
            : succeeded > 0
                ? L("PartialSuccess", "Completed with some datasets skipped")
                : L("Failed", "Operation failed");
        ResultTextBox.Text = string.Join(Environment.NewLine,
            $"{L("SelectedDatasets", "Selected datasets")}: {options.Count}",
            $"{L("ExportedDatasets", "Exported datasets")}: {succeeded}",
            $"{L("SkippedDatasets", "Skipped datasets")}: {failures.Count}",
            $"{L("Rows", "Rows")}: {exportedRows.ToString("N0", CultureInfo.CurrentCulture)}",
            $"{L("File", "File")}: {dialog.FileName}",
            string.Empty,
            string.Join(Environment.NewLine, successes.Select(line => "OK  " + line)),
            failures.Count == 0 ? string.Empty : string.Join(Environment.NewLine, failures.Select(line => "SKIP  " + line)));
        _lastDetails = ResultTextBox.Text;
        DetailsButton.IsEnabled = true;
        OperationProgress.Value = 100;
        await SecurityAuditLog.WriteAsync(
            GetCurrentCompanyCode(), null, actor, SecurityAuditLog.DataExport,
            $"format=XLSX-ZIP | selected={options.Count} | exported={succeeded} | skipped={failures.Count} | rows={exportedRows} | file={Path.GetFileName(dialog.FileName)}");
        RecordExchangeJob("Export", $"{succeeded} datasets", "XLSX-ZIP",
            succeeded == options.Count ? "Success" : "Partial", exportedRows, dialog.FileName);
        LogOp("Export.Batch.Completed",
            $"XLSX-ZIP | selected={options.Count} | exported={succeeded} | skipped={failures.Count} | rows={exportedRows} | file={dialog.FileName}");
    }

    private void ImportDatasetBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized)
            return;

        var isMaterialDataset = ImportDatasetBox.SelectedItem is DataExportOption selectedOption &&
            selectedOption.TableName.Equals("cls", StringComparison.OrdinalIgnoreCase);
        if (ImportReplaceRadio != null)
        {
            ImportReplaceRadio.Visibility = isMaterialDataset ? Visibility.Collapsed : Visibility.Visible;
            if (isMaterialDataset && ImportReplaceRadio.IsChecked == true && ImportUpsertRadio != null)
                ImportUpsertRadio.IsChecked = true;
        }
        if (ImportReplaceHintText != null)
            ImportReplaceHintText.Visibility = isMaterialDataset ? Visibility.Collapsed : Visibility.Visible;
        if (TemplateButton != null)
            TemplateButton.Visibility = isMaterialDataset ? Visibility.Visible : Visibility.Collapsed;

        var path = ImportPathBox.Text.Trim();
        if (!_applyingImportProject && string.Equals(Path.GetExtension(path), ".xlsx", StringComparison.OrdinalIgnoreCase) && File.Exists(path))
        {
            _ = PreviewImportAsync(path);
        }
        else if (ImportDatasetBox.SelectedItem is not DataExportOption selected ||
                 selected.Policy != DatasetImportPolicy.Master || !File.Exists(path))
        {
            _importStageIssues.Clear();
            ImportStagingPanel.Visibility = Visibility.Collapsed;
            UpdateRightWorkspaceRows();
        }
    }

    private async void TemplateButton_Click(object sender, RoutedEventArgs e)
    {
        if (ImportDatasetBox.SelectedItem is not DataExportOption option ||
            !option.TableName.Equals("cls", StringComparison.OrdinalIgnoreCase))
            return;

        var dialog = new SaveFileDialog
        {
            Filter = "Excel workbook (*.xlsx)|*.xlsx",
            FileName = "ShouTech_Material_Import_Template.xlsx",
            AddExtension = true,
            DefaultExt = ".xlsx"
        };
        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            var model = await DataExportSvc.BuildMaterialImportTemplateAsync(
                GetCurrentCompanyCode(),
                AppState.CurrentCompanyName ?? string.Empty,
                GetCurrentUserName());
            await File.WriteAllBytesAsync(dialog.FileName, XptServ.RenderExcelBytes(model));
            ResultStatusText.Text = L("TemplateReady", "Blank material template created");
            ResultTextBox.Text = L("TemplateInstructions",
                "Enter a unique material code and name. Leave the ID blank for new materials; keep the ID unchanged to update an existing material. Fill only the fields you intend to change. Stock balances and valuation fields are excluded.");
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.ExportFailed, ex, "DatWin.TemplateButton_Click");
            ResultStatusText.Text = L("TemplateFailed", "The template could not be created");
            ResultTextBox.Text = ex.Message;
        }
    }

    private async void PackageInfoButton_Click(object sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.Has(PermCat.Data.Import))
        {
            await SecurityAuditLog.WriteAsync(
                GetCurrentCompanyCode(), null, GetCurrentUserName(),
                SecurityAuditLog.DataImportDenied,
                "mode=PackageInfoPreview | user lacks DATA.IMPORT");
            MessageBox.Show(
                L("ImportNotPermitted", "You do not have permission to import data (DATA.IMPORT)."),
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var path = ImportPathBox.Text.Trim();
        var password = ImportPasswordBox.Password;
        if (string.IsNullOrWhiteSpace(path) ||
            !string.Equals(Path.GetExtension(path), ".stei", StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(
                L("SelectSteiFile", "Select a STEI package first."),
                Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (string.IsNullOrWhiteSpace(password))
        {
            MessageBox.Show(
                L("NoPassword", "Enter the package password."),
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            ImportPasswordBox.Focus();
            return;
        }

        PackageInfoButton.IsEnabled = false;
        ImportButton.IsEnabled = false;
        ExportButton.IsEnabled = false;
        OperationProgress.Visibility = Visibility.Visible;
        OperationProgress.IsIndeterminate = true;
        ResultStatusText.Text = L("VerifyingPackage", "Authenticating package and reading metadata...");
        ResultTextBox.Text = string.Empty;

        try
        {
            var preview = await SteiSvc.InspectPackageAsync(path, password);
            var manifest = preview.Manifest;
            var lines = new List<string>
            {
                L("PackageInfoReady", "Package signature, password and payload integrity verified."),
                $"{L("PackageId", "Package ID")}: {manifest.PackageId}",
                $"{L("DataScope", "Data scope")}: {manifest.DataScope}",
                $"{L("SourceCompany", "Source company")}: {manifest.SourceCompanyName} ({manifest.SourceCompanyCode})",
                $"{L("SourceDatabase", "Source database")}: {manifest.SourceDatabaseName} ({manifest.SourceDatabaseProvider})",
                $"{L("ExportedBy", "Exported by")}: {manifest.ExportedByUserName} ({manifest.ExportedByUserId})",
                $"{L("ExportedAt", "Exported at")}: {manifest.ExportedLocal}",
                $"{L("Rows", "Rows")}: {manifest.RowCount.ToString("N0", CultureInfo.InvariantCulture)}",
                $"{L("Tables", "Tables")}: {manifest.TableCount.ToString("N0", CultureInfo.InvariantCulture)}",
                $"{L("Encryption", "Encryption")}: {manifest.EncryptionAlgorithm}",
                $"{L("Signature", "Signature")}: {manifest.SignatureAlgorithm}",
                string.Empty,
                L("PackageTablesAndFields", "Tables and fields:")
            };

            foreach (var table in preview.Tables)
            {
                lines.Add($"{table.Name} | {table.Rows.ToString("N0", CultureInfo.InvariantCulture)} {L("Rows", "rows")}");
                lines.Add($"  {L("Fields", "Fields")}: {string.Join(", ", table.Fields)}");
            }

            ResultStatusText.Text = L("PackageInfoVerified", "Package information verified");
            LogOp("Import.PackagePreview",
                $"packageId={manifest.PackageId} | sourceCompany={manifest.SourceCompanyCode} | tables={manifest.TableCount} | rows={manifest.RowCount} | file={Path.GetFileName(path)} | user={GetCurrentUserName()} | company={GetCurrentCompanyCode()}");
            ResultTextBox.Text = string.Join(Environment.NewLine, lines);
            _lastDetails = ResultTextBox.Text;
            DetailsButton.IsEnabled = true;
        }
        catch (Exception ex)
        {
            ResultStatusText.Text = L("PackageInfoFailed", "Package verification failed");
            ResultTextBox.Text = BuildFailureText(ex);
            _lastDetails = ResultTextBox.Text;
            DetailsButton.IsEnabled = true;
            AppHost.Errors.Report(ErrorCodes.ImportFailed, ex, "DatWin.PackageInfoButton_Click");
        }
        finally
        {
            OperationProgress.IsIndeterminate = false;
            OperationProgress.Visibility = Visibility.Collapsed;
            PackageInfoButton.IsEnabled = true;
            ImportButton.IsEnabled = true;
            ExportButton.IsEnabled = true;
        }
    }

    private void ImportBrowse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = L("Import", "Import Data"),
            Filter = L("OpenPackage", "ShouTech data files (*.xlsx;*.pdf;*.stei;*.zip)|*.xlsx;*.pdf;*.stei;*.zip"),
            CheckFileExists = true,
            Multiselect = false,
            AddExtension = true
        };

        if (dialog.ShowDialog(this) != true)
            return;

        SetImportFile(dialog.FileName);
    }

    private static bool IsSupportedImportFile(string path)
    {
        var extension = Path.GetExtension(path);
        return string.Equals(extension, ".stei", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".xlsx", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".pdf", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".zip", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Single entry point for choosing the import file — used by the Browse
    /// button and by drag-and-drop onto the drop zone, so both paths apply
    /// identical validation, password handling and preview behavior.
    /// </summary>
    private void SetImportFile(string fileName)
    {
        var extension = Path.GetExtension(fileName);
        if (!IsSupportedImportFile(fileName))
        {
            MessageBox.Show(L("InvalidExtension", "Choose an Excel file (.xlsx), a PDF (.pdf), an encrypted ShouTech file (.stei), or a dataset collection (.zip)."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        ImportPathBox.Text = fileName;
        var extensionNeedsPassword = string.Equals(extension, ".stei", StringComparison.OrdinalIgnoreCase)
            || (string.Equals(extension, ".pdf", StringComparison.OrdinalIgnoreCase) &&
                DataExportSvc.TryReadPdfPayloadInfo(fileName, out var pdfEncrypted) && pdfEncrypted);
        ImportFormatBox.SelectedIndex = extension.ToLowerInvariant() switch
        { ".pdf" => 1, ".stei" => 2, _ => 0 };
        var isDatasetCollection = string.Equals(extension, ".zip", StringComparison.OrdinalIgnoreCase);
        ImportPasswordGrid.Visibility = extensionNeedsPassword ? Visibility.Visible : Visibility.Collapsed;
        ImportDatasetBox.IsEnabled = !isDatasetCollection;
        if (!extensionNeedsPassword)
            ImportPasswordBox.Clear();
        ResultStatusText.Text = L("Ready", "Ready");
        ResultTextBox.Text = isDatasetCollection
            ? L("DatasetZipImportHint", "Dataset collection detected. Each Excel file will be matched to its dataset and imported using safe upsert rules.")
            : string.Empty;
        DetailsButton.IsEnabled = false;
        if (string.Equals(extension, ".xlsx", StringComparison.OrdinalIgnoreCase))
            _ = PreviewImportAsync(fileName);
        else if (string.Equals(extension, ".pdf", StringComparison.OrdinalIgnoreCase))
            _ = PreviewPdfImportAsync(fileName);
    }

    private void ImportDropZone_DragOver(object sender, DragEventArgs e)
    {
        var allowed = e.Data.GetDataPresent(DataFormats.FileDrop)
            && e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files
            && IsSupportedImportFile(files[0]);
        e.Effects = allowed ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void ImportDropZone_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
            SetImportFile(files[0]);
    }

    private async Task ImportDatasetZipAsync(string path)
    {
        var actor = GetCurrentUserName();
        var company = AppState.CurrentCompanyCode ?? string.Empty;
        var available = _allExportOptions.ToDictionary(option => option.Key, StringComparer.OrdinalIgnoreCase);
        var imported = new List<string>();
        var commitErrors = new List<string>();
        var preflightErrors = new List<string>();
        var candidates = new List<(DataExportOption Option, string TempPath, ExcelImportPreview Preview, string EntryName)>();
        var writtenRows = 0;
        var tempFiles = new List<string>();
        ImportApproval? batchApproval = null;

        try
        {
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var archive = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: false, Encoding.UTF8);
            var manifestEntry = archive.GetEntry("manifest.tsv");
            if (manifestEntry == null)
                throw new InvalidDataException("The dataset collection has no manifest.tsv file.");

            var manifestRows = new Dictionary<string, (string DatasetKey, int Rows)>(StringComparer.OrdinalIgnoreCase);
            await using (var manifestStream = manifestEntry.Open())
            using (var reader = new StreamReader(manifestStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
            {
                var header = await reader.ReadLineAsync();
                if (!string.Equals(header, "DatasetKey\tRows\tFile", StringComparison.Ordinal))
                    throw new InvalidDataException("The dataset collection manifest is invalid.");

                string? line;
                while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync()))
                {
                    var fields = line.Split('\t');
                    if (fields.Length != 3 ||
                        string.IsNullOrWhiteSpace(fields[0]) ||
                        string.IsNullOrWhiteSpace(fields[2]) ||
                        !int.TryParse(fields[1], NumberStyles.Integer | NumberStyles.AllowThousands,
                            CultureInfo.InvariantCulture, out var rows) ||
                        rows < 0 ||
                        !manifestRows.TryAdd(fields[2], (fields[0], rows)))
                        throw new InvalidDataException("The dataset collection manifest contains an invalid or duplicate workbook entry.");
                }
            }

            var dataEntries = archive.Entries
                .Where(entry => string.Equals(Path.GetExtension(entry.FullName), ".xlsx", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (dataEntries.Count == 0)
                throw new InvalidDataException("The dataset collection contains no Excel dataset files.");
            if (dataEntries.Count > 100)
                throw new InvalidDataException("The dataset collection contains more than 100 workbooks.");
            if (manifestRows.Count != dataEntries.Count)
                throw new InvalidDataException("The dataset collection manifest does not match the workbook files.");
            if (manifestRows.Values.Select(row => row.DatasetKey).Distinct(StringComparer.OrdinalIgnoreCase).Count() != manifestRows.Count)
                throw new InvalidDataException("The dataset collection contains more than one workbook for the same dataset.");
            var archiveNames = dataEntries.Select(entry => entry.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (archiveNames.Count != dataEntries.Count || !archiveNames.SetEquals(manifestRows.Keys))
                throw new InvalidDataException("The dataset collection contains duplicate, missing, or unlisted workbook files.");

            long expandedBytes = 0;
            for (var index = 0; index < dataEntries.Count; index++)
            {
                var entry = dataEntries[index];
                OperationProgress.Value = (index * 45d) / Math.Max(1, dataEntries.Count);
                ResultStatusText.Text = FormatLocalized("PreviewingDatasetProgress", "Checking {0} of {1}: {2}", index + 1, dataEntries.Count, entry.Name);

                if (entry.Length <= 0 || entry.Length > 100L * 1024 * 1024)
                {
                    preflightErrors.Add($"{entry.FullName}: invalid or oversized workbook.");
                    continue;
                }

                expandedBytes += entry.Length;
                if (expandedBytes > 500L * 1024 * 1024)
                    throw new InvalidDataException("The expanded dataset collection exceeds the 500 MB safety limit.");

                if (!manifestRows.TryGetValue(entry.FullName, out var manifestRow))
                {
                    preflightErrors.Add($"{entry.FullName}: workbook is missing from the manifest.");
                    continue;
                }

                if (!available.TryGetValue(manifestRow.DatasetKey, out var option))
                {
                    preflightErrors.Add($"{entry.FullName}: dataset '{manifestRow.DatasetKey}' is not recognized by this version.");
                    continue;
                }

                var tempPath = Path.Combine(Path.GetTempPath(), $"ShouTechImport_{Guid.NewGuid():N}.xlsx");
                tempFiles.Add(tempPath);

                try
                {
                    await using (var source = entry.Open())
                    await using (var target = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        await source.CopyToAsync(target);

                    var preview = await DataExportSvc.PreviewExcelAsync(tempPath, option);
                    if (preview.HasIdentityMarker &&
                        !string.Equals(preview.DatasetKey, manifestRow.DatasetKey, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException(
                            $"Workbook identity '{preview.DatasetKey}' does not match manifest dataset '{manifestRow.DatasetKey}'.");

                    if (preview.DataRows != manifestRow.Rows)
                        throw new InvalidDataException(
                            $"Manifest row count {manifestRow.Rows} does not match workbook row count {preview.DataRows}.");

                    if (preview.Issues.Count > 0)
                        throw new InvalidDataException(string.Join(Environment.NewLine, preview.Issues
                            .Select(issue => $"Row {issue.RowNumber} | {issue.Column}: {issue.Message}")));

                    candidates.Add((option, tempPath, preview, entry.FullName));
                }
                catch (Exception ex)
                {
                    preflightErrors.Add($"{entry.FullName}: {ex.Message}");
                    LogWarn($"Dataset collection preflight failed | dataset={option.Key} | reason={ex.Message}");
                }
            }

            var totalRows = candidates.Sum(item => item.Preview.DataRows);
            var confirmationLines = new List<string>
            {
                L("DatWin.BatchPreviewPassed", "The collection inventory is complete. Valid workbooks will be processed independently."),
                $"{L("DatWin.BatchDatasetsReady", "Datasets ready")}: {candidates.Count}",
                $"{L("DatWin.BatchRowsReady", "Rows ready")}: {totalRows.ToString("N0", CultureInfo.CurrentCulture)}",
                $"{L("DatWin.BatchRejectedFiles", "Files rejected during inventory")}: {preflightErrors.Count}",
                string.Empty
            };
            foreach (var item in candidates)
            {
                confirmationLines.Add(BuildExcelImportPreviewSummary(item.Option, item.Preview));
                confirmationLines.Add(string.Empty);
            }
            if (preflightErrors.Count > 0)
            {
                confirmationLines.AddRange(preflightErrors.Select(error => "SKIPPED  " + error));
                confirmationLines.Add(string.Empty);
            }

            ResultTextBox.Text = string.Join(Environment.NewLine, confirmationLines);
            ResultStatusText.Text = candidates.Count > 0
                ? L("PreviewReady", "Collection checked — ready to import")
                : L("Failed", "No valid workbooks are available to import.");

            if (candidates.Count > 0)
            {
                if (MessageBox.Show(this,
                        ResultTextBox.Text + Environment.NewLine + Environment.NewLine + L("DatWin.BatchConfirm", "Apply the valid workbooks independently?"),
                        L("Import", "Import data"),
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question) != MessageBoxResult.Yes)
                {
                    ResultStatusText.Text = L("ImportCancelled", "Import cancelled. No data was changed.");
                    return;
                }

                if (RequireApprovalCheckBox?.IsChecked == true)
                {
                    batchApproval = await RequestImportApprovalAsync(ResultTextBox.Text);
                    if (batchApproval is null)
                    {
                        ResultStatusText.Text = L("ImportCancelled", "Import cancelled. No data was changed.");
                        return;
                    }
                }

                for (var index = 0; index < candidates.Count; index++)
                {
                    var item = candidates[index];
                    OperationProgress.Value = 45d + ((index * 55d) / Math.Max(1, candidates.Count));
                    ResultStatusText.Text = FormatLocalized("ImportingDatasetProgress", "Importing {0} of {1}: {2}", index + 1, candidates.Count, item.Option.DisplayName);
                    try
                    {
                        var result = await DataExportSvc.ImportExcelAsync(
                            item.TempPath, item.Option, company, replaceMode: false, ct: CancellationToken.None);
                        writtenRows += result.UpsertedRows;
                        imported.Add($"{item.EntryName}: {result.UpsertedRows}");
                    }
                    catch (Exception ex)
                    {
                        commitErrors.Add($"{item.EntryName}: {ex.Message}");
                        LogWarn($"Dataset collection commit failed | dataset={item.Option.Key} | file={item.EntryName} | reason={ex.Message}");
                    }
                }
            }
        }
        finally
        {
            foreach (var tempPath in tempFiles)
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); }
                catch (Exception ex) { LogWarn($"Temporary import cleanup failed | file={Path.GetFileName(tempPath)} | reason={ex.Message}"); }
            }
        }

        var failedFiles = preflightErrors.Concat(commitErrors).ToList();
        ResultStatusText.Text = failedFiles.Count == 0
            ? L("Success", "Completed successfully")
            : imported.Count > 0
                ? L("PartialSuccess", "Completed with some files skipped")
                : L("Failed", "No files were imported successfully");
        ResultTextBox.Text = string.Join(Environment.NewLine,
            $"{L("DatWin.BatchImportedFiles", "Imported files")}: {imported.Count}",
            $"{L("DatWin.BatchFailedFiles", "Failed files")}: {failedFiles.Count}",
            $"{L("DatWin.BatchWrittenRows", "Written rows")}: {writtenRows.ToString("N0", CultureInfo.CurrentCulture)}",
            $"{L("DatWin.BatchCollection", "Collection")}: {path}",
            string.Empty,
            string.Join(Environment.NewLine, imported.Select(line => "OK  " + line)),
            failedFiles.Count == 0 ? string.Empty : string.Join(Environment.NewLine, failedFiles.Select(line => "FAILED  " + line)));
        if (failedFiles.Count > 0)
        {
            MessageBox.Show(this,
                L("DatWin.BatchFileFailure", "Some files could not be imported. Their individual transactions were rolled back; other files were processed independently.") +
                Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, failedFiles),
                L("DatWin.BatchFailureTitle", "Import completed with file errors"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        _lastDetails = ResultTextBox.Text;
        DetailsButton.IsEnabled = true;
        OperationProgress.Value = 100;
        await SecurityAuditLog.WriteAsync(
            GetCurrentCompanyCode(), null, actor, SecurityAuditLog.DataImport,
            $"format=XLSX-ZIP | imported={imported.Count} | failed={failedFiles.Count} | rows={writtenRows} | file={Path.GetFileName(path)}");
        RecordExchangeJob("Import", $"{imported.Count} datasets", "XLSX-ZIP",
            failedFiles.Count == 0 ? "Success" : imported.Count > 0 ? "Partial" : "Failed", writtenRows, path,
            batchApproval?.Approver.Username);
        if (batchApproval is not null)
            await SecurityAuditLog.WriteAsync(GetCurrentCompanyCode(), batchApproval.Approver.Id, batchApproval.Approver.Username,
                SecurityAuditLog.DataImport,
                $"approval=DATA.VALIDATE | approvedBy={batchApproval.Approver.Username} | importer={actor} | reason={batchApproval.Reason} | format=XLSX-ZIP");
        LogOp("Import.Batch.Completed",
            $"XLSX-ZIP | imported={imported.Count} | failed={failedFiles.Count} | rows={writtenRows} | user={actor} | company={GetCurrentCompanyCode()}");
    }

    private static string BuildExcelImportPreviewSummary(DataExportOption option, ExcelImportPreview preview)
    {
        var lines = new List<string>
        {
            $"{L("DatasetType", "Dataset type")}: {option.DisplayName}",
            $"{L("Rows", "Rows")}: {preview.DataRows.ToString("N0", CultureInfo.CurrentCulture)}",
            $"{L("MatchedColumns", "Matched columns")}: {preview.MatchedColumns.Count.ToString(CultureInfo.CurrentCulture)}"
        };

        if (string.Equals(preview.TableName, "cls", StringComparison.OrdinalIgnoreCase))
        {
            lines.Add($"{L("NewRows", "New materials")}: {preview.NewRows.ToString("N0", CultureInfo.CurrentCulture)}");
            lines.Add($"{L("UpdatedRows", "Existing materials to update")}: {preview.UpdatedRows.ToString("N0", CultureInfo.CurrentCulture)}");
            lines.Add(L("StockBalancesRemainUnchanged", "Stock balances, reservations and posted movements remain unchanged."));
            if (preview.RejectedBalanceColumns.Count > 0)
                lines.Add($"{L("ProtectedFields", "Protected stock fields ignored")}: {string.Join(", ", preview.RejectedBalanceColumns)}");
        }

        if (preview.SimulationPassed)
        {
            lines.Add($"{L("DryRunPassed", "Transactional dry-run passed")}: {preview.SimulationRows.ToString("N0", CultureInfo.CurrentCulture)} {L("RowsReady", "rows ready")}");
            if (preview.SimulationDeletes > 0)
                lines.Add($"{L("RowsToArchive", "Rows to move to recycle bin")}: {preview.SimulationDeletes.ToString("N0", CultureInfo.CurrentCulture)}");
        }
        foreach (var issue in preview.Issues)
            lines.Add($"{(issue.IsWarning ? L("Warning", "Warning") : L("Error", "Error"))}: {issue.Message}");

        if (preview.SkippedColumns.Count > 0)
            lines.Add($"{L("SkippedColumns", "Ignored columns")}: {string.Join(", ", preview.SkippedColumns.Take(12))}");

        return string.Join(Environment.NewLine, lines);
    }

    private async Task PreviewImportAsync(string path)
    {
        if (ImportDatasetBox.SelectedItem is not DataExportOption option || option.Key == "$FullPackage")
        {
            ResultTextBox.Text = L("SelectDatasetBeforePreview", "Select the dataset that this workbook belongs to, then the columns will be checked.");
            return;
        }

        try
        {
            var mappingOptions = await DataExportSvc.GetExcelColumnMappingsAsync(path, option);
            var existingMappings = GetSelectedColumnMappings();
            _importMappingRows.Clear();
            foreach (var mapping in mappingOptions)
            {
                var selected = existingMappings.TryGetValue(mapping.SourceHeader, out var configured) &&
                    mapping.AllowedFields.Contains(configured, StringComparer.OrdinalIgnoreCase)
                    ? configured
                    : mapping.TargetField;
                _importMappingRows.Add(new ImportMappingRow
                {
                    SourceHeader = mapping.SourceHeader,
                    TargetField = selected,
                    AllowedFields = mapping.AllowedFields
                });
            }
            var activeMappings = GetSelectedColumnMappings();
            var preview = await DataExportSvc.PreviewExcelAsync(path, option, columnMappings: activeMappings,
                replaceMode: ImportReplaceRadio?.IsChecked == true);
            UpdateImportStaging(preview.Issues);
            ShowPreviewTable(preview.PreviewHeaders, preview.PreviewRows);
            if (preview.HasIdentityMarker && preview.DatasetDiffersFromSelection)
            {
                var match = (ImportDatasetBox.ItemsSource as IEnumerable<DataExportOption>)?
                    .FirstOrDefault(item => item.Key == preview.DatasetKey);
                if (match != null)
                {
                    ImportDatasetBox.SelectedItem = match;
                    option = match;
                }
            }

            var lines = new List<string>
            {
                preview.HasIdentityMarker
                    ? L("PreviewMarked", "ShouTech Excel export recognized.")
                    : L("PreviewPlain", "Plain Excel workbook. Columns were matched by name."),
                $"{L("DatasetType", "Dataset type")}: {option.DisplayName}",
                $"{L("Rows", "Rows")}: {preview.DataRows.ToString("N0", CultureInfo.CurrentCulture)}",
                $"{L("MatchedColumns", "Matched columns")}: {preview.MatchedColumns.Count.ToString(CultureInfo.CurrentCulture)}"
            };
            if (string.Equals(preview.TableName, "cls", StringComparison.OrdinalIgnoreCase))
            {
                lines.Add($"{L("NewRows", "New materials")}: {preview.NewRows.ToString("N0", CultureInfo.CurrentCulture)}");
                lines.Add($"{L("UpdatedRows", "Existing materials to update")}: {preview.UpdatedRows.ToString("N0", CultureInfo.CurrentCulture)}");
                lines.Add($"{L("PreviewIssues", "Rows with errors")}: {preview.Issues.Count.ToString("N0", CultureInfo.CurrentCulture)}");
                if (preview.RejectedBalanceColumns.Count > 0)
                    lines.Add($"{L("ProtectedFields", "Protected stock and valuation fields (ignored)")}: {string.Join(", ", preview.RejectedBalanceColumns)}");
                foreach (var issue in preview.Issues.Take(12))
                    lines.Add($"Row {issue.RowNumber} | {issue.Column}: {issue.Message}");
            }
            else if (preview.Issues.Count > 0)
            {
                lines.Add($"{L("PreviewIssues", "Rows with errors")}: {preview.Issues.Count.ToString("N0", CultureInfo.CurrentCulture)}");
                foreach (var issue in preview.Issues.Take(12))
                    lines.Add($"{(issue.RowNumber > 0 ? $"Row {issue.RowNumber}" : "Preflight")} | {issue.Column}: {issue.Message}");
            }
            if (preview.SimulationPassed)
            {
                lines.Add($"{L("DryRunPassed", "Transactional dry-run passed")}: {preview.SimulationRows.ToString("N0", CultureInfo.CurrentCulture)} {L("RowsReady", "rows ready")}");
                if (preview.SimulationDeletes > 0)
                    lines.Add($"{L("RowsToArchive", "Rows to move to recycle bin")}: {preview.SimulationDeletes.ToString("N0", CultureInfo.CurrentCulture)}");
            }
            if (preview.MatchedColumns.Count > 0)
                lines.Add(string.Join(", ", preview.MatchedColumns.Take(12)) + (preview.MatchedColumns.Count > 12 ? ", ..." : ""));
            if (preview.SkippedColumns.Count > 0)
            {
                lines.Add($"{L("SkippedColumns", "Ignored columns")}: {preview.SkippedColumns.Count.ToString(CultureInfo.CurrentCulture)}");
                lines.Add(string.Join(", ", preview.SkippedColumns.Take(8)));
            }
            ResultStatusText.Text = preview.Issues.Any(issue => !issue.IsWarning)
                ? L("PreviewIssuesFound", "Preview found rows that need correction")
                : L("PreviewReady", "File checked — ready to import");
            ResultTextBox.Text = string.Join(Environment.NewLine, lines);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.ImportFailed, ex, "DatWin.PreviewImportAsync");
            ResultStatusText.Text = L("PreviewFailed", "This workbook cannot be imported yet");
            ResultTextBox.Text = ex.Message;
        }
    }

    private void ExportBrowse_Click(object sender, RoutedEventArgs e)
    {
        var now = DateTime.Now;
        var company = GetCurrentCompanyCode();
        var fileName = $"ShouTech_{SanitizeFilePart(company)}_{now:yyyyMMdd_HHmmss}.stei";

        var dialog = new SaveFileDialog
        {
            Title = L("Export", "Export Data"),
            Filter = L("SavePackage", "ShouTech Export/Import (*.stei)|*.stei"),
            DefaultExt = ".stei",
            AddExtension = true,
            FileName = fileName,
            OverwritePrompt = true,
            ValidateNames = true
        };

        if (dialog.ShowDialog(this) != true)
            return;

        ExportPathBox.Text = dialog.FileName;
        ResultStatusText.Text = L("Ready", "Ready");
        ResultTextBox.Text = string.Empty;
        DetailsButton.IsEnabled = false;
    }

    private async void StartButton_Click(object sender, RoutedEventArgs e)
    {
        // Phase 4 export governance: every export mode (full .stei package and
        // structured dataset export) requires the DATA.EXPORT permission, and
        // each completed export is written to the durable security audit log.
        // Step 10 import governance: every import mode requires DATA.IMPORT —
        // pre-checked here for a clear message, and enforced again in the
        // service layer (DataExchangeGuard) on every import path, where the
        // denial is audit-logged and thrown as DATA-4004.
        if (_mode != ExchangeMode.Import &&
            !AppHost.Permissions.Has(PermCat.Data.Export))
        {
            await SecurityAuditLog.WriteAsync(
                GetCurrentCompanyCode(), null, GetCurrentUserName(),
                SecurityAuditLog.DataExportDenied,
                $"mode={_mode} | user lacks DATA.EXPORT");
            try
            {
                if (AppHost.Audit is { } audit)
                    _ = audit.LogSecurityViolationAsync(
                        "DataExportDenied",
                        $"Export attempted without DATA.EXPORT | mode={_mode} | user={GetCurrentUserName()}",
                        GetCurrentUserName());
            }
            catch (Exception ex) { AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "DatWin.SecurityAuditForwarding"); }

            MessageBox.Show(
                L("ExportNotPermitted", "You do not have permission to export data (DATA.EXPORT)."),
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        ImportButton.IsEnabled = false;
        ExportButton.IsEnabled = false;
        DetailsButton.IsEnabled = false;
        OperationProgress.Visibility = Visibility.Visible;
        OperationProgress.IsIndeterminate = false;
        OperationProgress.Value = 0;
        ResultStatusText.Text = L("Running", "Operation in progress...");
        ResultTextBox.Text = string.Empty;

        try
        {
            if (_mode == ExchangeMode.StructuredExport)
            {
                var selectedOptions = GetSelectedExportOptions();
                if (selectedOptions.Count == 0)
                {
                    MessageBox.Show(L("SelectDataset", "Select at least one dataset to export first."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var format = (ExportFormatBox.SelectedItem as ComboBoxItem)?.Tag?.ToString();
                if (format is not ("xlsx" or "pdf" or "stei"))
                {
                    MessageBox.Show(L("SelectFormat", "Select Excel, PDF or encrypted STEI as the export format."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                if (selectedOptions.Count > 1 && format != "xlsx")
                {
                    MessageBox.Show(
                        L("MultiDatasetExcelOnly", "Multiple datasets can currently be exported together as an Excel ZIP collection. Select one dataset for PDF or encrypted STEI."),
                        Title, MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                if (selectedOptions.Count > 1)
                {
                    await ExportSelectedDatasetsToZipAsync(selectedOptions);
                    return;
                }

                var option = selectedOptions[0];
                var model = await DataExportSvc.BuildExportModelAsync(
                    option,
                    AppState.CurrentCompanyCode ?? string.Empty,
                    AppState.CurrentCompanyName ?? GetCurrentCompanyCode(),
                    GetCurrentUserName(),
                    CancellationToken.None);

                if (format == "stei")
                {
                    var password = DatasetPasswordBox.Password;
                    if (string.IsNullOrWhiteSpace(password) || password.Length < 8)
                    {
                        MessageBox.Show(L("WeakPassword", "Use a package password of at least 8 characters."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                    if (!string.Equals(password, DatasetPasswordConfirmBox.Password, StringComparison.Ordinal))
                    {
                        MessageBox.Show(L("PasswordMismatch", "The package passwords do not match."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }

                    var dialog = new SaveFileDialog
                    {
                        Title = L("Export", "Export Data"),
                        Filter = L("SavePackage", "ShouTech dataset package (*.stei)|*.stei"),
                        DefaultExt = ".stei",
                        AddExtension = true,
                        FileName = DataExportSvc.GetDatasetPackageFileName(option),
                        OverwritePrompt = true,
                        ValidateNames = true
                    };
                    if (dialog.ShowDialog(this) != true)
                        return;

                    var progress = new Progress<(long done, long total)>(p =>
                        OperationProgress.Value = p.total <= 0 ? 0 : Math.Min(100, p.done * 100d / p.total));
                    var packageResult = await DataExportSvc.ExportDatasetPackageAsync(
                        dialog.FileName, password, option, model, progress, CancellationToken.None);
                    ShowResult(packageResult, dialog.FileName, true);
                    return;
                }

                bool completed;
                if (format == "pdf")
                {
                    // DatWin PDF carries an embedded data payload;
                    // a password makes it an encrypted PDF (cover
                    // pages only, data in the encrypted payload).
                    var pdfPassword = DatasetPasswordBox.Password;
                    var encryptedPdf = pdfPassword.Length > 0;
                    if (encryptedPdf && (pdfPassword.Length < 8 ||
                        !string.Equals(pdfPassword, DatasetPasswordConfirmBox.Password, StringComparison.Ordinal)))
                    {
                        MessageBox.Show(pdfPassword.Length < 8
                                ? L("WeakPassword", "Use a package password of at least 8 characters.")
                                : L("PasswordMismatch", "The package passwords do not match."),
                            Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                    var pdfDialog = new SaveFileDialog
                    {
                        Title = L("Export", "Export Data"),
                        Filter = "PDF (*.pdf)|*.pdf",
                        DefaultExt = ".pdf",
                        AddExtension = true,
                        FileName = $"ShouTech_{option.Key}_{DateTime.Now:yyyyMMdd_HHmm}.pdf",
                        OverwritePrompt = true,
                        ValidateNames = true
                    };
                    if (pdfDialog.ShowDialog(this) != true)
                        return;
                    var payload = DataExportSvc.CreatePdfPayload(
                        option, model, encryptedPdf ? pdfPassword : null);
                    var visible = encryptedPdf ? CoverModel(option, model) : model;
                    await File.WriteAllBytesAsync(pdfDialog.FileName,
                        XptServ.RenderPdfBytes(visible,
                            (DataExportSvc.PdfPayloadAttachmentName, payload)));
                    completed = true;
                }
                else
                {
                    completed = XptServ.ExportExcel(this, model);
                }
                ResultStatusText.Text = completed
                    ? L("Success", "Completed successfully")
                    : L("ExportNotCompleted", "Export was cancelled or could not be completed.");
                if (completed)
                {
                    var exportAt = DateTime.Now;
                    ResultTextBox.Text = string.Join(Environment.NewLine,
                        option.DisplayName,
                        $"{L("Rows", "Rows")}: {model.Rows.Count.ToString("N0", CultureInfo.CurrentCulture)}",
                        $"{L("User", "User")}: {GetCurrentUserName()}",
                        $"{L("Company", "Company")}: {GetCurrentCompanyCode()}",
                        $"{L("Date", "Date")}: {exportAt:yyyy-MM-dd}",
                        $"{L("Time", "Time")}: {exportAt:HH:mm:ss}",
                        $"{L("Format", "Format")}: {format.ToUpperInvariant()}");
                    _lastDetails = ResultTextBox.Text;
                    RecordExchangeJob("Export", option.DisplayName, format.ToUpperInvariant(), "Success",
                        model.Rows.Count, ExportPathBox.Text);
                    LogOp("Export",
                        $"{format.ToUpperInvariant()} | {option.Key} | rows={model.Rows.Count} | user={GetCurrentUserName()} | company={GetCurrentCompanyCode()} | at={exportAt:yyyy-MM-dd HH:mm:ss}");
                    await SecurityAuditLog.WriteAsync(
                        GetCurrentCompanyCode(), null, GetCurrentUserName(),
                        SecurityAuditLog.DataExport,
                        $"format={format.ToUpperInvariant()} | dataset={option.Key} | table={option.TableName} | rows={model.Rows.Count}");
                }
                else
                {
                    ResultTextBox.Text = string.Empty;
                    _lastDetails = string.Empty;
                    LogWarn($"Export cancelled or incomplete | format={format} | dataset={option.Key}");
                }
                DetailsButton.IsEnabled = false;
                return;
            }

            if (_mode == ExchangeMode.Import)
            {
                if (!AppHost.Permissions.Has(PermCat.Data.Import))
                {
                    await SecurityAuditLog.WriteAsync(
                        GetCurrentCompanyCode(), null, GetCurrentUserName(),
                        SecurityAuditLog.DataImportDenied,
                        $"mode=Import | user lacks DATA.IMPORT");
                    MessageBox.Show(
                        L("ImportNotPermitted", "You do not have permission to import data (DATA.IMPORT)."),
                        Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var path = ImportPathBox.Text.Trim();
                var password = ImportPasswordBox.Password;
                if (string.IsNullOrWhiteSpace(path))
                {
                    MessageBox.Show(L("NoFile", "Select an import file first."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                var importExtension = Path.GetExtension(path);
                if (string.Equals(importExtension, ".zip", StringComparison.OrdinalIgnoreCase))
                {
                    await ImportDatasetZipAsync(path);
                    return;
                }
                if (string.Equals(importExtension, ".pdf", StringComparison.OrdinalIgnoreCase))
                {
                    if (ImportDatasetBox.SelectedItem is not DataExportOption pdfOption ||
                        pdfOption.Key == "$FullPackage")
                    {
                        MessageBox.Show(L("SelectDataset", "Select the dataset type that matches the file."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                    var pdfPreview = await DataExportSvc.PreviewPdfAsync(
                        path, pdfOption, ImportPasswordBox.Password);
                    ShowPreviewTable(pdfPreview.PreviewHeaders, pdfPreview.PreviewRows);
                    UpdateImportStaging(pdfPreview.Issues);
                    if (!pdfPreview.IsValid)
                    {
                        ResultStatusText.Text = L("PreviewFailed", "This file cannot be imported yet");
                        ResultTextBox.Text = BuildExcelImportPreviewSummary(pdfOption, pdfPreview);
                        return;
                    }
                    var pdfSummary = BuildExcelImportPreviewSummary(pdfOption, pdfPreview);
                    ResultStatusText.Text = L("PreviewReady", "File checked — ready to import");
                    ResultTextBox.Text = pdfSummary;
                    if (MessageBox.Show(this,
                            pdfSummary + Environment.NewLine + Environment.NewLine + L("ConfirmImport", "Apply these changes?"),
                            L("Import", "Import data"), MessageBoxButton.YesNo,
                            MessageBoxImage.Question) != MessageBoxResult.Yes)
                    {
                        ResultStatusText.Text = L("ImportCancelled", "Import cancelled. No data was changed.");
                        return;
                    }
                    var pdfResult = await DataExportSvc.ImportPdfAsync(
                        path, pdfOption, AppState.CurrentCompanyCode ?? string.Empty,
                        ImportPasswordBox.Password,
                        ImportReplaceRadio?.IsChecked == true, CancellationToken.None);
                    ResultStatusText.Text = L("Success", "Completed successfully");
                    ResultTextBox.Text = string.Join(Environment.NewLine,
                        pdfOption.DisplayName,
                        $"{L("UpsertedRows", "Written rows")}: {pdfResult.UpsertedRows.ToString("N0", CultureInfo.CurrentCulture)}",
                        $"{L("DeletedRows", "Removed rows")}: {pdfResult.DeletedRows.ToString("N0", CultureInfo.CurrentCulture)}");
                    RecordExchangeJob("Import", pdfOption.DisplayName, "PDF", "Success",
                        pdfResult.UpsertedRows, path);
                    return;
                }
                if (string.Equals(importExtension, ".xlsx", StringComparison.OrdinalIgnoreCase))
                {
                    if (ImportDatasetBox.SelectedItem is not DataExportOption importOption)
                    {
                        MessageBox.Show(L("SelectDataset", "Select the dataset type that matches the workbook."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }

                    ImportStageGrid.CommitEdit(DataGridEditingUnit.Cell, true);
                    ImportStageGrid.CommitEdit(DataGridEditingUnit.Row, true);
                    var importPreview = await DataExportSvc.PreviewExcelAsync(path, importOption,
                        columnMappings: GetSelectedColumnMappings(),
                        replaceMode: ImportReplaceRadio?.IsChecked == true);
                    UpdateImportStaging(importPreview.Issues);
                    var blockingPreviewIssues = importPreview.Issues
                        .Where(issue => !issue.IsWarning)
                        .ToArray();
                    var skippedRows = _importStageIssues
                        .Where(issue => issue.SkipRow)
                        .Select(issue => issue.RowNumber)
                        .ToHashSet();
                    var canSkipInvalidRows = importOption.Policy == DatasetImportPolicy.Master &&
                        ImportReplaceRadio?.IsChecked != true &&
                        blockingPreviewIssues.Length > 0 &&
                        blockingPreviewIssues.All(issue => issue.RowNumber > 1 && skippedRows.Contains(issue.RowNumber));
                    if (blockingPreviewIssues.Length > 0 && !canSkipInvalidRows)
                    {
                        ResultStatusText.Text = L("PreviewIssuesFound", "Preview found rows that need correction or an explicit skip decision");
                        ResultTextBox.Text = string.Join(Environment.NewLine, importPreview.Issues
                            .Select(issue => $"{(issue.IsWarning ? L("Warning", "Warning") : L("Error", "Error"))} | {(issue.RowNumber > 0 ? $"Row {issue.RowNumber} | " : string.Empty)}{issue.Column}: {issue.Message}"));
                        return;
                    }

                    var replaceMode = ImportReplaceRadio?.IsChecked == true;
                    var previewSummary = BuildExcelImportPreviewSummary(importOption, importPreview);
                    if (skippedRows.Count > 0)
                        previewSummary += Environment.NewLine + $"{L("RowsToSkip", "Invalid rows explicitly marked to skip")}: {skippedRows.Count.ToString("N0", CultureInfo.CurrentCulture)}";
                    ResultStatusText.Text = L("PreviewReady", "File checked — ready to import");
                    ResultTextBox.Text = previewSummary;

                    if (replaceMode)
                    {
                        if (!DlgSvc.ConfirmDestructive(this,
                            L("ReplaceConfirm",
                                "This will update/insert every row in the file and move existing company rows that are not in the workbook to the recycle bin (soft-delete).\n\nYou can restore them from the Archive Bin on the main window. Continue?"),
                            Title, "Common.Replace", "Replace"))
                            return;
                    }
                    else if (MessageBox.Show(this,
                        previewSummary + Environment.NewLine + Environment.NewLine + L("ConfirmImport", "Apply these changes?"),
                        L("Import", "Import data"),
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question) != MessageBoxResult.Yes)
                    {
                        ResultStatusText.Text = L("ImportCancelled", "Import cancelled. No data was changed.");
                        return;
                    }

                    ImportApproval? approval = null;
                    if (RequireApprovalCheckBox?.IsChecked == true || replaceMode)
                    {
                        approval = await RequestImportApprovalAsync(previewSummary);
                        if (approval is null)
                        {
                            ResultStatusText.Text = L("ImportCancelled", "Import cancelled. No data was changed.");
                            return;
                        }
                    }

                    var actor = GetCurrentUserName();
                    var company = GetCurrentCompanyCode();
                    var startedAt = DateTime.Now;
                    LogOp("ImportExcel.Start",
                        $"key={importOption.Key} | mode={(replaceMode ? "Replace" : "Upsert")} | user={actor} | company={company} | at={startedAt:yyyy-MM-dd HH:mm:ss} | file={path}");

                    var importResult = await DataExportSvc.ImportExcelAsync(
                        path,
                        importOption,
                        AppState.CurrentCompanyCode ?? string.Empty,
                        replaceMode: replaceMode,
                        ct: CancellationToken.None,
                        columnMappings: GetSelectedColumnMappings(),
                        skippedRows: skippedRows);

                    var finishedAt = DateTime.Now;
                    ResultStatusText.Text = L("Success", "Completed successfully");
                    ResultTextBox.Text = string.Join(Environment.NewLine,
                        importOption.DisplayName,
                        importResult.FollowedWorkbookIdentity ? L("FollowedIdentity", "Dataset was taken from the workbook, not from the dropdown.") : string.Empty,
                        $"{L("Mode", "Mode")}: {(replaceMode ? L("Replace", "Wipe to bin (missing rows soft-deleted)") : L("Upsert", "Update / insert only (missing rows kept)"))}",
                        $"{L("UpsertedRows", "Written rows")}: {importResult.UpsertedRows.ToString("N0", CultureInfo.CurrentCulture)}",
                        $"{L("RowsSkipped", "Rows skipped by decision")}: {importResult.SkippedRows.ToString("N0", CultureInfo.CurrentCulture)}",
                        $"{L("MatchedColumns", "Matched columns")}: {importResult.MatchedColumns.Count.ToString(CultureInfo.CurrentCulture)}",
                        importResult.SkippedColumns.Count == 0 ? string.Empty : $"{L("SkippedColumns", "Ignored columns")}: {string.Join(", ", importResult.SkippedColumns.Take(8))}",
                        $"{L("DeletedRows", "Removed rows")}: {importResult.DeletedRows.ToString("N0", CultureInfo.CurrentCulture)}",
                        $"{L("User", "User")}: {actor}",
                        $"{L("Company", "Company")}: {company}",
                        $"{L("Date", "Date")}: {finishedAt:yyyy-MM-dd}",
                        $"{L("Time", "Time")}: {finishedAt:HH:mm:ss}",
                        replaceMode
                            ? L("ReplaceExplain", "Cards present in Excel were updated; cards removed from Excel were moved to the recycle bin for this company (restorable).")
                            : L("UpsertExplain", "Only cards present in Excel were updated or inserted. Cards you deleted from Excel remain in the database."));
                    _lastDetails = ResultTextBox.Text;
                    DetailsButton.IsEnabled = false;
                    RecordExchangeJob("Import", importOption.DisplayName, "XLSX",
                        approval is null ? "Success" : $"Approved by {approval.Approver.Username}",
                        importResult.UpsertedRows, path, approval?.Approver.Username, importResult.SkippedRows);
                    if (approval is not null)
                        await SecurityAuditLog.WriteAsync(company, approval.Approver.Id, approval.Approver.Username,
                            SecurityAuditLog.DataImport,
                            $"approval=DATA.VALIDATE | approvedBy={approval.Approver.Username} | importer={actor} | reason={approval.Reason} | dataset={importOption.Key}");
                    LogOp("ImportExcel",
                        $"{importOption.Key} | mode={(replaceMode ? "Replace" : "Upsert")} | upserted={importResult.UpsertedRows} | skippedRows={importResult.SkippedRows} | deleted={importResult.DeletedRows} | user={actor} | company={company} | at={finishedAt:yyyy-MM-dd HH:mm:ss} | file={path}");
                    return;
                }

                if (string.IsNullOrWhiteSpace(password))
                {
                    MessageBox.Show(L("NoPassword", "Enter the package password."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var progress = new Progress<(long done, long total)>(p => OperationProgress.Value = p.total <= 0 ? 0 : Math.Min(100, p.done * 100d / p.total));
                SteiResult result;
                ImportApproval? packageApproval = null;
                if (RequireApprovalCheckBox?.IsChecked == true)
                {
                    var packagePreview = await SteiSvc.InspectPackageAsync(path, password);
                    var packageSummary = string.Join(Environment.NewLine,
                        $"Package: {packagePreview.Manifest.PackageId}",
                        $"Source company: {packagePreview.Manifest.SourceCompanyName} ({packagePreview.Manifest.SourceCompanyCode})",
                        $"Tables: {packagePreview.Manifest.TableCount}",
                        $"Rows: {packagePreview.Manifest.RowCount}",
                        string.Join(Environment.NewLine, packagePreview.Tables.Take(20)
                            .Select(table => $"{table.Name}: {table.Rows} rows")));
                    packageApproval = await RequestImportApprovalAsync(packageSummary);
                    if (packageApproval is null)
                    {
                        ResultStatusText.Text = L("ImportCancelled", "Import cancelled. No data was changed.");
                        return;
                    }
                }
                if (ImportDatasetBox.SelectedItem is not DataExportOption steiOption)
                {
                    MessageBox.Show(L("SelectDataset", "Select whether this is a full package or a specific dataset package."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                if (steiOption.Key == "$FullPackage")
                    result = await SteiSvc.ImportAsync(path, password, simulation: false, progress: progress, ct: CancellationToken.None);
                else
                    result = await DataExportSvc.ImportDatasetPackageAsync(path, password, steiOption, progress: progress, ct: CancellationToken.None);
                ShowResult(result, path, false, packageApproval?.Approver.Username, packageApproval?.Reason);
            }
            else
            {
                var path = ExportPathBox.Text.Trim();
                var password = ExportPasswordBox.Password;
                var confirm = ExportPasswordConfirmBox.Password;
                if (string.IsNullOrWhiteSpace(path))
                {
                    MessageBox.Show(L("NoDestination", "Select an export destination first."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                if (string.IsNullOrWhiteSpace(password) || password.Length < 8)
                {
                    MessageBox.Show(L("WeakPassword", "Use a package password of at least 8 characters."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                if (!string.Equals(password, confirm, StringComparison.Ordinal))
                {
                    MessageBox.Show(L("PasswordMismatch", "The package passwords do not match."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var progress = new Progress<(long done, long total)>(p => OperationProgress.Value = p.total <= 0 ? 0 : Math.Min(100, p.done * 100d / p.total));
                var result = await SteiSvc.ExportAsync(path, password, progress: progress, ct: CancellationToken.None);
                ShowResult(result, path, true);
            }
        }
        catch (OperationCanceledException)
        {
            ResultStatusText.Text = L("Cancelled", "Operation cancelled");
            LogWarn($"Data exchange cancelled | mode={_mode}");
        }
        catch (Exception ex)
        {
            ResultStatusText.Text = L("Failed", "Operation failed");
            ResultTextBox.Text = BuildFailureText(ex);
            _lastDetails = ResultTextBox.Text;
            DetailsButton.IsEnabled = true;
            AppHost.Errors.Report(_mode == ExchangeMode.Import ? ErrorCodes.ImportFailed : ErrorCodes.ExportFailed, ex, $"DatWin.Execute{_mode}");
        }
        finally
        {
            OperationProgress.Visibility = Visibility.Collapsed;
            ImportPasswordBox.Clear();
            ExportPasswordBox.Clear();
            ExportPasswordConfirmBox.Clear();
            DatasetPasswordBox.Clear();
            DatasetPasswordConfirmBox.Clear();
            ImportButton.IsEnabled = true;
            ExportButton.IsEnabled = true;
        }
    }

    private static XptServ.ExportModel CoverModel(
        DataExportOption option, XptServ.ExportModel model)
    {
        var columns = new[]
        {
            new ShouTech.App.Reporting.RptCol { Key = "Dataset", HeaderTextKey = "Dataset", Type = ShouTech.App.Reporting.RptColType.Text, Width = 220 },
            new ShouTech.App.Reporting.RptCol { Key = "Rows", HeaderTextKey = "Rows", Type = ShouTech.App.Reporting.RptColType.WholeNumber, Width = 120 },
            new ShouTech.App.Reporting.RptCol { Key = "Note", HeaderTextKey = "Note", Type = ShouTech.App.Reporting.RptColType.Text, Width = 320 }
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
            Translate = key => key
        };
    }

    private void ShowResult(SteiResult result, string path, bool export, string? approvedBy = null, string? approvalReason = null)
    {
        // Phase 4: durable audit for every completed package export (full
        // database package and encrypted dataset packages both end here).
        if (export && (result.Success || result.Partial))
        {
            _ = SecurityAuditLog.WriteAsync(
                GetCurrentCompanyCode(), null, GetCurrentUserName(),
                SecurityAuditLog.DataExport,
                $"format=STEI | file={System.IO.Path.GetFileName(path)} | rows={result.Rows} | tables={result.Tables} | partial={result.Partial}");
        }

        RecordExchangeJob(export ? "Export" : "Import", "Company / dataset package", "STEI",
            result.Success ? "Success" : result.Partial ? "Partial" : "Failed", result.Rows, path, approvedBy);
        if (!export && result.Success && !string.IsNullOrWhiteSpace(approvedBy))
            _ = SecurityAuditLog.WriteAsync(GetCurrentCompanyCode(), null, approvedBy,
                SecurityAuditLog.DataImport,
                $"approval=DATA.VALIDATE | approvedBy={approvedBy} | importer={GetCurrentUserName()} | reason={approvalReason} | format=STEI");
        ResultStatusText.Text = result.Success
            ? L("Success", "Completed successfully")
            : result.Partial
                ? L("Partial", "Completed with issues")
                : L("Failed", "Operation failed");

        var lines = new List<string>
        {
            export ? L("ExportResult", "Export result") : L("ImportResult", "Import result"),
            new string('─', 42),
            $"{L("Message", "Message")}: {result.Message}",
            $"{L("Rows", "Rows")}: {result.Rows.ToString("N0", CultureInfo.InvariantCulture)}",
            $"{L("FailedRows", "Failed rows")}: {result.FailedRows.ToString("N0", CultureInfo.InvariantCulture)}",
            $"{L("SkippedDuplicates", "Skipped duplicates")}: {result.SkippedDuplicates.ToString("N0", CultureInfo.InvariantCulture)}",
            $"{L("Tables", "Tables")}: {result.Tables.ToString(CultureInfo.InvariantCulture)}",
            $"{L("FailedTables", "Failed tables")}: {result.FailedTables.ToString(CultureInfo.InvariantCulture)}",
            $"{L("Date", "Date")}: {DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}",
            $"{L("Time", "Time")}: {DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture)}",
            $"{L("User", "User")}: {GetCurrentUserName()}",
            $"{L("Company", "Company")}: {GetCurrentCompanyCode()}",
            $"{L("Database", "Database")}: {GetCurrentDatabaseName()}",
            $"{L("Provider", "Provider")}: {GetCurrentProvider()}",
            $"{(export ? L("OutputFile", "Output file") : L("InputFile", "Input file"))}: {path}"
        };
        if (result.Errors.Count > 0)
        {
            lines.Add(string.Empty);
            lines.Add(L("Errors", "Details"));
            lines.AddRange(result.Errors.Take(20).Select((x, i) => $"{i + 1}. {x}"));
            if (result.Errors.Count > 20) lines.Add($"... +{result.Errors.Count - 20} {L("More", "more")}");
        }
        ResultTextBox.Text = string.Join(Environment.NewLine, lines);
        _lastDetails = ResultTextBox.Text;
        DetailsButton.IsEnabled = result.Errors.Count > 0;
    }

    private static string BuildFailureText(Exception ex)
        => string.Join(Environment.NewLine,
            L("Failed", "Operation failed"),
            new string('─', 42),
            $"{L("Date", "Date")}: {DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}",
            $"{L("Time", "Time")}: {DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture)}",
            $"{L("User", "User")}: {GetCurrentUserName()}",
            $"{L("Company", "Company")}: {GetCurrentCompanyCode()}",
            $"{L("Database", "Database")}: {GetCurrentDatabaseName()}",
            $"{L("Provider", "Provider")}: {GetCurrentProvider()}",
            $"{L("Error", "Error")}: {ex.Message}");

    private async Task<ImportApproval?> RequestImportApprovalAsync(string previewSummary)
    {
        var dialog = new Window
        {
            Owner = this,
            Title = L("ApprovalTitle", "Approve data import"),
            Width = 520,
            Height = 360,
            MinWidth = 460,
            MinHeight = 340,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            WindowStyle = WindowStyle.ToolWindow,
            ShowInTaskbar = false,
            Background = Background,
            Foreground = Foreground,
            FontFamily = FontFamily,
            FontSize = FontSize,
            FlowDirection = FlowDirection
        };

        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock
        {
            Text = L("ApprovalIntro", "A second authorized user must review this import and authenticate with their own account."),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        });
        panel.Children.Add(new TextBlock
        {
            Text = L("ApprovalPreview", "Import summary"),
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 4)
        });

        var previewBox = new TextBox
        {
            Text = previewSummary,
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 92,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(0, 0, 0, 8)
        };
        if (TryFindResource("VisuTextBoxStyle") is Style previewStyle)
            previewBox.Style = previewStyle;
        panel.Children.Add(previewBox);

        var approvalFieldHeight = TryFindResource("FieldHeight") is double configuredFieldHeight
            ? configuredFieldHeight
            : 22d;
        panel.Children.Add(new TextBlock
        {
            Text = L("ApproverUsername", "Approver username"),
            Margin = new Thickness(0, 2, 0, 2)
        });
        var usernameBox = new TextBox
        {
            Height = approvalFieldHeight,
            MinHeight = approvalFieldHeight,
            Padding = new Thickness(3, 0, 3, 0),
            Margin = new Thickness(0, 0, 0, 2)
        };
        if (TryFindResource("VisuTextBoxStyle") is Style usernameStyle)
            usernameBox.Style = usernameStyle;
        panel.Children.Add(usernameBox);

        panel.Children.Add(new TextBlock
        {
            Text = L("ApproverPassword", "Approver password"),
            Margin = new Thickness(0, 2, 0, 2)
        });
        var passwordBox = new PasswordBox
        {
            Height = approvalFieldHeight,
            MinHeight = approvalFieldHeight,
            Padding = new Thickness(3, 0, 3, 0),
            Margin = new Thickness(0, 0, 0, 2)
        };
        if (TryFindResource("VisuPasswordBoxStyle") is Style passwordStyle)
            passwordBox.Style = passwordStyle;
        panel.Children.Add(passwordBox);

        panel.Children.Add(new TextBlock
        {
            Text = L("ApprovalReason", "Approval reason"),
            Margin = new Thickness(0, 2, 0, 2)
        });
        var reasonBox = new TextBox
        {
            Height = 54,
            Padding = new Thickness(7, 4, 7, 4),
            Margin = new Thickness(0, 0, 0, 2),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        if (TryFindResource("VisuTextBoxStyle") is Style reasonStyle)
            reasonBox.Style = reasonStyle;
        panel.Children.Add(reasonBox);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = FlowDirection == FlowDirection.RightToLeft ? HorizontalAlignment.Left : HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0)
        };
        var approveButton = new Button
        {
            Content = L("Approve", "Approve"),
            MinWidth = 110,
            Padding = new Thickness(14, 5, 14, 5),
            IsDefault = true
        };
        if (TryFindResource("VisuAccentButtonStyle") is Style approveStyle)
            approveButton.Style = approveStyle;
        approveButton.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(usernameBox.Text) ||
                string.IsNullOrWhiteSpace(passwordBox.Password) ||
                string.IsNullOrWhiteSpace(reasonBox.Text))
            {
                MessageBox.Show(dialog,
                    L("ApprovalReasonRequired", "Enter the approver credentials and an approval reason."),
                    dialog.Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            dialog.DialogResult = true;
        };
        var cancelButton = new Button
        {
            Content = L("Cancel", "Cancel"),
            MinWidth = 90,
            Padding = new Thickness(12, 5, 12, 5),
            IsCancel = true,
            Margin = new Thickness(8, 0, 0, 0)
        };
        if (TryFindResource("VisuSecondaryButtonStyle") is Style cancelStyle)
            cancelButton.Style = cancelStyle;
        actions.Children.Add(approveButton);
        actions.Children.Add(cancelButton);
        panel.Children.Add(actions);
        dialog.Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = panel
        };

        if (dialog.ShowDialog() != true)
        {
            passwordBox.Clear();
            return null;
        }

        var approver = await AuthServ.VerifyDataImportApproverAsync(
            usernameBox.Text, passwordBox.Password,
            AppState.CurrentUser?.Id ?? string.Empty,
            AppState.CurrentUser?.Username ?? GetCurrentUserName());
        passwordBox.Clear();
        if (approver is null)
        {
            MessageBox.Show(this,
                L("ApprovalDenied", "Approval was refused. Check the credentials, ensure the approver is a different user, and verify DATA.VALIDATE permission."),
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }

        return new ImportApproval(approver, reasonBox.Text.Trim());
    }

    private static string GetExchangeHistoryPath()
        => Path.ChangeExtension(GetImportProjectsPath(), ".history.json");

    private static void RecordExchangeJob(string operation, string dataset, string format, string status, long rows, string path, string? approvedBy = null, int skippedRows = 0)
    {
        try
        {
            var historyPath = GetExchangeHistoryPath();
            var history = File.Exists(historyPath)
                ? JsonSerializer.Deserialize<List<ExchangeJobRecord>>(File.ReadAllText(historyPath)) ?? []
                : [];
            history.Add(new ExchangeJobRecord(
                DateTime.UtcNow, operation, dataset, format, status, rows,
                Path.GetFileName(path), GetCurrentCompanyCode(), GetCurrentUserName(), approvedBy, skippedRows));
            if (history.Count > 500)
                history = history.OrderByDescending(item => item.CompletedUtc).Take(500).ToList();
            var temporaryPath = historyPath + ".tmp";
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(history, ProjectJsonOptions));
            File.Move(temporaryPath, historyPath, true);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "DatWin.RecordExchangeJob");
        }
    }

    private void HistoryButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var historyPath = GetExchangeHistoryPath();
            var history = File.Exists(historyPath)
                ? JsonSerializer.Deserialize<List<ExchangeJobRecord>>(File.ReadAllText(historyPath)) ?? []
                : [];
            var lines = history.OrderByDescending(item => item.CompletedUtc).Take(30)
                .Select(item => $"{item.CompletedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} | {item.Operation} | {item.Dataset} | {item.Format} | {item.Status} | {item.Rows:N0} rows | skipped {item.SkippedRows:N0} | {item.FileName}" + (string.IsNullOrWhiteSpace(item.ApprovedBy) ? string.Empty : $" | approved by {item.ApprovedBy}"));
            var content = string.Join(Environment.NewLine, lines);
            MessageBox.Show(string.IsNullOrWhiteSpace(content)
                    ? L("NoHistory", "No data exchange jobs have been recorded on this device for the current company and user.")
                    : content,
                L("History", "Recent data exchange jobs"), MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "DatWin.HistoryButton_Click");
            MessageBox.Show(ex.Message, L("History", "Recent data exchange jobs"),
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void DetailsButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_lastDetails))
            return;

        MessageBox.Show(_lastDetails, L("Details", "Details"), MessageBoxButton.OK, MessageBoxImage.Information);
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
                if (!string.IsNullOrWhiteSpace(source) && !source.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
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

    private static string GetCurrentProvider()
        => DatabaseRuntime.GetProvider();

    private static string GetDatabaseScopeFingerprint()
    {
        var connection = DatabaseRuntime.GetConnectionString();
        string identity;
        if (DatabaseRuntime.IsSqlite())
        {
            var source = DatabaseRuntime.GetSqliteDataSource(connection);
            identity = $"sqlite|{(string.IsNullOrWhiteSpace(source) ? GetCurrentDatabaseName() : source.Trim())}";
            if (!string.IsNullOrWhiteSpace(source) &&
                !source.StartsWith("file:", StringComparison.OrdinalIgnoreCase) &&
                !source.Equals(":memory:", StringComparison.OrdinalIgnoreCase))
            {
                try { identity = $"sqlite|{Path.GetFullPath(source)}"; }
                catch (Exception ex) { AppHost.Errors.Report(ErrorCodes.DatabaseConnectionFailed, ex, "DatWin.DatabaseScopeFingerprint"); }
            }
        }
        else if (DatabaseRuntime.IsPostgreSql())
        {
            var builder = new NpgsqlConnectionStringBuilder(connection);
            identity = string.Join("|", "postgresql", builder.Host, builder.Port, builder.Database,
                builder.Username, builder.SearchPath);
        }
        else
        {
            identity = $"{GetCurrentProvider()}|{GetCurrentDatabaseName()}";
        }

        var hash = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(identity));
        return Convert.ToHexString(hash)[..16];
    }

    private static string SanitizeFilePart(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "Company";

        var invalid = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder(value.Length);
        foreach (var ch in value)
            builder.Append(invalid.Contains(ch) ? '_' : ch);

        return builder.ToString();
    }

    private void UpdateRightWorkspaceRows()
    {
        if (RightWorkspaceGrid is null || RightWorkspaceGrid.RowDefinitions.Count < 5)
            return;

        var panels = new UIElement[] { PreviewGrid, ImportMappingPanel, ImportStagingPanel };
        for (var index = 0; index < panels.Length; index++)
        {
            RightWorkspaceGrid.RowDefinitions[index + 2].Height =
                panels[index].Visibility == Visibility.Collapsed
                    ? new GridLength(0)
                    : new GridLength(1, GridUnitType.Star);
        }
    }

    private void UpdateImportStaging(IReadOnlyList<ExcelImportPreviewIssue> issues)
    {
        var priorDecisions = _importStageIssues
            .GroupBy(item => item.RowNumber)
            .ToDictionary(group => group.Key, group => group.Any(item => item.SkipRow));
        _importStageIssues.Clear();

        foreach (var group in issues
                     .Where(issue => !issue.IsWarning && issue.RowNumber > 0)
                     .GroupBy(issue => issue.RowNumber)
                     .OrderBy(group => group.Key))
        {
            _importStageIssues.Add(new ImportStageIssueRow
            {
                RowNumber = group.Key,
                Column = string.Join(", ", group.Select(issue => issue.Column).Distinct(StringComparer.OrdinalIgnoreCase)),
                Message = string.Join(" | ", group.Select(issue => issue.Message).Distinct(StringComparer.Ordinal)),
                SkipRow = priorDecisions.TryGetValue(group.Key, out var skip) && skip
            });
        }

        ImportStagingPanel.Visibility = _importStageIssues.Count > 0 &&
            ImportDatasetBox.SelectedItem is DataExportOption selected &&
            selected.Policy == DatasetImportPolicy.Master &&
            ImportReplaceRadio?.IsChecked != true
                ? Visibility.Visible
                : Visibility.Collapsed;
        ImportStageGrid.Items.Refresh();
        UpdateRightWorkspaceRows();
    }

    private Dictionary<string, string> GetSelectedColumnMappings()
        => _importMappingRows
            .Where(row => !string.IsNullOrWhiteSpace(row.SourceHeader) &&
                          !string.IsNullOrWhiteSpace(row.TargetField))
            .GroupBy(row => row.SourceHeader, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Last().TargetField!, StringComparer.OrdinalIgnoreCase);

    private static string GetImportProjectsPath()
    {
        var directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ShouTech", "DataExchange", "Projects");
        Directory.CreateDirectory(directory);
        var company = SanitizeFilePart(GetCurrentCompanyCode());
        var user = SanitizeFilePart(GetCurrentUserName());
        var provider = SanitizeFilePart(GetCurrentProvider());
        var database = SanitizeFilePart(GetCurrentDatabaseName());
        return Path.Combine(directory, $"{company}_{provider}_{database}_{GetDatabaseScopeFingerprint()}_{user}.json");
    }

    private void LoadImportProjects()
    {
        try
        {
            var path = GetImportProjectsPath();
            if (File.Exists(path))
            {
                var info = new FileInfo(path);
                if (info.Length > 1024 * 1024)
                    throw new InvalidDataException("The saved import-project file exceeds the 1 MB safety limit.");
                _importProjects = JsonSerializer.Deserialize<List<ImportProjectProfile>>(File.ReadAllText(path)) ?? [];
                if (_importProjects.Count > 100)
                    throw new InvalidDataException("The saved import-project file contains more than 100 profiles.");
            }
            else
            {
                _importProjects = [];
            }
            ImportProjectBox.ItemsSource = _importProjects;
            ImportProjectBox.SelectedIndex = -1;
        }
        catch (Exception ex)
        {
            _importProjects = [];
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "DatWin.LoadImportProjects");
        }
    }

    private void SaveImportProjectButton_Click(object sender, RoutedEventArgs e)
    {
        if (ImportDatasetBox.SelectedItem is not DataExportOption option || option.Key == "$FullPackage")
        {
            MessageBox.Show(L("SelectDataset", "Select a dataset before saving an import project."),
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var name = ImportProjectNameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            MessageBox.Show(L("ProjectNameRequired", "Enter a name for this import project."),
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            ImportProjectNameBox.Focus();
            return;
        }

        try
        {
            ImportMappingGrid.CommitEdit(DataGridEditingUnit.Cell, true);
            ImportMappingGrid.CommitEdit(DataGridEditingUnit.Row, true);
            var profile = new ImportProjectProfile(
                name,
                option.Key,
                ImportReplaceRadio?.IsChecked == true,
                RequireApprovalCheckBox?.IsChecked == true,
                GetSelectedColumnMappings(),
                DateTime.UtcNow);
            _importProjects.RemoveAll(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (_importProjects.Count >= 100)
                throw new InvalidOperationException("A maximum of 100 import projects can be stored for this company, database and user.");
            _importProjects.Add(profile);
            var projectPath = GetImportProjectsPath();
            var temporaryPath = projectPath + ".tmp";
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(_importProjects, ProjectJsonOptions));
            File.Move(temporaryPath, projectPath, true);
            ImportProjectBox.ItemsSource = null;
            ImportProjectBox.ItemsSource = _importProjects;
            ImportProjectBox.SelectedItem = profile;
            ResultStatusText.Text = L("ProjectSaved", "Import project saved");
            ResultTextBox.Text = $"{name} | {option.DisplayName} | {GetCurrentCompanyCode()}";
            LogOp("ImportProject.Save", $"name={name} | dataset={option.Key} | mappings={profile.ColumnMappings.Count}");
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "DatWin.SaveImportProject");
            MessageBox.Show(ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void ImportProjectBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ImportProjectBox.SelectedItem is not ImportProjectProfile profile)
            return;

        var option = _allExportOptions.FirstOrDefault(item => item.Key.Equals(profile.DatasetKey, StringComparison.OrdinalIgnoreCase));
        if (option is null)
        {
            MessageBox.Show(L("ProjectDatasetUnavailable", "The saved project dataset is not available in this company database."),
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _applyingImportProject = true;
        try { ImportDatasetBox.SelectedItem = option; }
        finally { _applyingImportProject = false; }
        if (ImportReplaceRadio is not null)
            ImportReplaceRadio.IsChecked = profile.ReplaceMode;
        if (RequireApprovalCheckBox is not null)
            RequireApprovalCheckBox.IsChecked = profile.RequireValidationApproval;
        if (ImportUpsertRadio is not null)
            ImportUpsertRadio.IsChecked = !profile.ReplaceMode;

        var workbookPath = ImportPathBox.Text.Trim();
        if (string.Equals(Path.GetExtension(workbookPath), ".xlsx", StringComparison.OrdinalIgnoreCase) && File.Exists(workbookPath))
            await PreviewImportAsync(workbookPath);

        // Apply the saved mapping after the workbook has rebuilt its source-header
        // rows, then rerun preflight so the displayed preview reflects the saved
        // project rather than the automatic header matcher.
        foreach (var row in _importMappingRows)
        {
            if (profile.ColumnMappings.TryGetValue(row.SourceHeader, out var target) &&
                row.AllowedFields.Contains(target, StringComparer.OrdinalIgnoreCase))
                row.TargetField = target;
        }
        ImportMappingGrid.Items.Refresh();

        if (string.Equals(Path.GetExtension(workbookPath), ".xlsx", StringComparison.OrdinalIgnoreCase) && File.Exists(workbookPath))
            await PreviewImportAsync(workbookPath);
        ImportProjectNameBox.Text = profile.Name;
        ResultStatusText.Text = L("ProjectLoaded", "Import project loaded");
        ResultTextBox.Text = $"{profile.Name} | {option.DisplayName} | {profile.ColumnMappings.Count} mappings";
        LogOp("ImportProject.Load", $"name={profile.Name} | dataset={profile.DatasetKey}");
    }

    private async void RefreshImportMappingButton_Click(object sender, RoutedEventArgs e)
    {
        var path = ImportPathBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return;
        await PreviewImportAsync(path);
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
