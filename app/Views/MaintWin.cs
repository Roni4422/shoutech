using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using ShouTech.App.Services;
using ShouTech.Application.Services;
using ShouTech.Domain;
using ShouTech.Domain.Interfaces;
using ShouTech.Domain.Entities;
using ShouTech.Infrastructure;

using System.Text.Json;

namespace ShouTech.App.Views;

public sealed class MaintenanceWin : BaseWin
{
    protected override string? ScheduleTintName => "Keel";

    private static readonly string[] IntegrityMetrics = { "foreign_key_violations", "invalid_indexes", "unvalidated_constraints" };
    private static readonly char[] IntegritySeparators = { ';', '|', ' ' };
    private static readonly JsonSerializerOptions ReportJsonOptions = new() { WriteIndented = true };
    private readonly OperationsService? _service;
    private readonly IDatabaseHealth? _health;
    private readonly UniformGrid _checks = new() { Columns = 2 };
    private readonly TextBlock _statusBar = new();
    private readonly TextBlock _checksTitle = new();
    private readonly TextBlock _historyLink = new() { TextDecorations = TextDecorations.Underline, Foreground = Brushes.RoyalBlue, Cursor = System.Windows.Input.Cursors.Hand, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _runButton = new();
    private readonly Button _recalcButton = new();
    private readonly Button _postButton = new();
    private readonly Button _closeButton = new();
    private readonly DatePicker _recalcFrom = new();
    private readonly TextBlock _recalcFromLabel = new();
    private readonly DatePicker _recalcTo = new();
    private readonly TextBlock _recalcToLabel = new();
    private readonly TextBlock _changesTitle = new();
    private readonly TextBlock _adjustmentsTitle = new();
    private readonly DataGrid _changesGrid = new();
    private readonly DataGrid _adjustmentsGrid = new();
    private readonly ListBox _recalcResults = new();
    private readonly List<(DataGridColumn Column, string Key)> _gridHeaders = new();
    private RecalculationPreview? _preview;
    private readonly ProgressBar _progress = new() { Minimum = 0, Maximum = 100, Width = 190, Height = 16, Margin = new Thickness(14, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _progressText = new() { MinWidth = 48, VerticalAlignment = VerticalAlignment.Center };
    private bool _running;

    public MaintenanceWin(OperationsService service, IDatabaseHealth health)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _health = health ?? throw new ArgumentNullException(nameof(health));
        Width = 900;
        Height = 560;
        MinWidth = 640;
        MinHeight = 360;
        BuildUi();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.Has(PermCat.System.Maintenance))
        {
            MessageBox.Show(this, T("Maintenance.PermissionDenied"), Title,
                MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
            return;
        }

        PopulateCheckCatalog();
        _ = LoadRecalcDefaultRangeAsync();
    }

    private async Task LoadRecalcDefaultRangeAsync()
    {
        if (_service is null)
            return;
        try
        {
            var (rangeFrom, rangeTo) = await _service.GetRecalculationDefaultRangeAsync(CurrentCompanyCode);
            _recalcFrom.SelectedDate = rangeFrom.ToDateTime(TimeOnly.MinValue);
            _recalcTo.SelectedDate = rangeTo.ToDateTime(TimeOnly.MinValue);
        }
        catch (Exception ex)
        {
            _recalcResults.Items.Add(ex.Message);
        }
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12) };

        var status = F2Ui.StatusBar(_statusBar);
        DockPanel.SetDock(status, Dock.Bottom);
        root.Children.Add(status);

        F2Ui.StyleButton(_runButton, "Maintenance.RunChecks");
        F2Ui.StyleButton(_recalcButton, "Maintenance.RecalculateCosts");
        F2Ui.StyleButton(_postButton, "Maintenance.RecalcPostAdjustments");
        F2Ui.StyleButton(_closeButton, "Common.Close");
        _closeButton.Click += (_, _) => Close();
        _postButton.IsEnabled = false;
        _runButton.Click += async (_, _) => await ConfirmBackupAndRunAsync();
        _recalcButton.Click += async (_, _) => await RecalculateCostsAsync();
        _postButton.Click += async (_, _) => await PostAdjustmentsAsync();
        var bottomBar = F2Ui.BottomBar(_runButton, _recalcButton, _postButton, _closeButton);
        if (bottomBar.Child is Panel commands)
        {
            // Options -> Display: progress window visibility.
            var progressVisibility = Configuration.UsrPref.Load().ShowProgressWindow
                ? Visibility.Visible : Visibility.Collapsed;
            _progress.Visibility = progressVisibility;
            _progressText.Visibility = progressVisibility;
            commands.Children.Add(_progress);
            commands.Children.Add(_progressText);
        }
        DockPanel.SetDock(bottomBar, Dock.Bottom);
        root.Children.Add(bottomBar);

        var content = new Grid();
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 140 });

        _checksTitle.Margin = new Thickness(0, 0, 0, 8);
        _checksTitle.FontWeight = FontWeights.SemiBold;
        _historyLink.Text = T("Maintenance.History");
        _historyLink.MouseLeftButtonUp += (_, _) => ShouTech.App.Services.WindowActivator.ShowModeless(new MaintenanceHistoryWin(), this);
        var heading = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(_historyLink, Dock.Right);
        heading.Children.Add(_historyLink);
        heading.Children.Add(_checksTitle);
        Grid.SetRow(heading, 0);
        content.Children.Add(heading);

        _checks.Margin = new Thickness(0, 0, 0, 8);
        var checksScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _checks
        };
        Grid.SetRow(checksScroll, 1);
        content.Children.Add(checksScroll);

        // Recalculate Costs: preview over the picked range (nothing
        // posts), then Post Adjustments in the bottom bar posts the
        // approved adjustments as real journal entries.
        var recalcSection = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        var recalcRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        _recalcFromLabel.VerticalAlignment = VerticalAlignment.Center;
        _recalcFromLabel.Margin = new Thickness(0, 0, 8, 0);
        recalcRow.Children.Add(_recalcFromLabel);
        _recalcFrom.SelectedDate = new DateTime(AppClock.Today.Year, 1, 1);
        _recalcFrom.Width = 160;
        _recalcFrom.SelectedDateChanged += (_, _) => InvalidatePreview();
        recalcRow.Children.Add(_recalcFrom);
        _recalcToLabel.VerticalAlignment = VerticalAlignment.Center;
        _recalcToLabel.Margin = new Thickness(12, 0, 8, 0);
        recalcRow.Children.Add(_recalcToLabel);
        _recalcTo.SelectedDate = AppClock.Today;
        _recalcTo.Width = 160;
        _recalcTo.SelectedDateChanged += (_, _) => InvalidatePreview();
        recalcRow.Children.Add(_recalcTo);
        DockPanel.SetDock(recalcRow, Dock.Top);
        recalcSection.Children.Add(recalcRow);

        var previewArea = new Grid();
        previewArea.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        previewArea.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.2, GridUnitType.Star) });
        previewArea.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        previewArea.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0.8, GridUnitType.Star) });
        previewArea.RowDefinitions.Add(new RowDefinition { Height = new GridLength(64) });
        _changesTitle.Margin = new Thickness(0, 0, 0, 4);
        Grid.SetRow(_changesTitle, 0);
        previewArea.Children.Add(_changesTitle);
        BuildChangesGrid();
        Grid.SetRow(_changesGrid, 1);
        previewArea.Children.Add(_changesGrid);
        _adjustmentsTitle.Margin = new Thickness(0, 8, 0, 4);
        Grid.SetRow(_adjustmentsTitle, 2);
        previewArea.Children.Add(_adjustmentsTitle);
        BuildAdjustmentsGrid();
        Grid.SetRow(_adjustmentsGrid, 3);
        previewArea.Children.Add(_adjustmentsGrid);
        _recalcResults.Margin = new Thickness(0, 8, 0, 0);
        Grid.SetRow(_recalcResults, 4);
        previewArea.Children.Add(_recalcResults);
        recalcSection.Children.Add(previewArea);
        Grid.SetRow(recalcSection, 2);
        content.Children.Add(recalcSection);

        root.Children.Add(content);
        Content = root;
        ApplyLocalizedText();
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("Maintenance.Title");
        _checksTitle.Text = T("Maintenance.CheckListTitle");
        _historyLink.Text = T("Maintenance.History");
        if (_checks.Children.Count > 0)
            PopulateCheckCatalog();
        _recalcFromLabel.Text = T("Maintenance.RecalcFrom");
        _recalcToLabel.Text = T("Maintenance.RecalcTo");
        _changesTitle.Text = T("Maintenance.RecalcChangesTitle");
        _adjustmentsTitle.Text = T("Maintenance.RecalcAdjustmentsTitle");
        F2Ui.ApplyTexts(new List<(TextBlock Label, string Key)>(),
            _gridHeaders, new List<Button> { _runButton, _recalcButton, _postButton, _closeButton }, T);
        _progressText.Text = Tf("Maintenance.ChecksProgress", (int)_progress.Value);
    }

    private void BuildChangesGrid()
    {
        F2Ui.ConfigureGrid(_changesGrid);
        _changesGrid.Columns.Add(F2Ui.TextCol(_gridHeaders, "Maintenance.RecalcColItem", nameof(RecalcCostChange.ItemCode), 90));
        _changesGrid.Columns.Add(F2Ui.TextCol(_gridHeaders, "Maintenance.RecalcColName", nameof(RecalcCostChange.ItemName), 150));
        _changesGrid.Columns.Add(F2Ui.TextCol(_gridHeaders, "Maintenance.RecalcColWarehouse", nameof(RecalcCostChange.WarehouseId), 80, center: true));
        _changesGrid.Columns.Add(F2Ui.TextCol(_gridHeaders, "Maintenance.RecalcColQty", nameof(RecalcCostChange.QtyOnHand), 90, numeric: true));
        _changesGrid.Columns.Add(F2Ui.TextCol(_gridHeaders, "Maintenance.RecalcColOldCost", nameof(RecalcCostChange.OldAvgCost), 90, numeric: true));
        _changesGrid.Columns.Add(F2Ui.TextCol(_gridHeaders, "Maintenance.RecalcColNewCost", nameof(RecalcCostChange.NewAvgCost), 90, numeric: true));
        _changesGrid.Columns.Add(F2Ui.TextCol(_gridHeaders, "Maintenance.RecalcColOldValue", nameof(RecalcCostChange.OldValue), 100, numeric: true));
        _changesGrid.Columns.Add(F2Ui.TextCol(_gridHeaders, "Maintenance.RecalcColNewValue", nameof(RecalcCostChange.NewValue), 100, numeric: true));
        _changesGrid.Columns.Add(F2Ui.TextCol(_gridHeaders, "Maintenance.RecalcColDelta", nameof(RecalcCostChange.ValueDelta), 100, numeric: true));
    }

    private void BuildAdjustmentsGrid()
    {
        F2Ui.ConfigureGrid(_adjustmentsGrid);
        _adjustmentsGrid.Columns.Add(F2Ui.TextCol(_gridHeaders, "Maintenance.RecalcColItem", nameof(RecalcAdjustment.ItemCode), 90));
        _adjustmentsGrid.Columns.Add(F2Ui.TextCol(_gridHeaders, "Maintenance.RecalcColName", nameof(RecalcAdjustment.ItemName), 150));
        _adjustmentsGrid.Columns.Add(F2Ui.TextCol(_gridHeaders, "Maintenance.RecalcColInventoryAccount", nameof(RecalcAdjustment.InventoryAccountCode), 130, center: true));
        _adjustmentsGrid.Columns.Add(F2Ui.TextCol(_gridHeaders, "Maintenance.RecalcColOffsetAccount", nameof(RecalcAdjustment.OffsetAccountCode), 130, center: true));
        _adjustmentsGrid.Columns.Add(F2Ui.TextCol(_gridHeaders, "Maintenance.RecalcColAmount", nameof(RecalcAdjustment.Amount), 110, numeric: true));
    }

    private void InvalidatePreview()
    {
        _preview = null;
        _postButton.IsEnabled = false;
        _changesGrid.ItemsSource = null;
        _adjustmentsGrid.ItemsSource = null;
    }

    private async Task RecalculateCostsAsync()
    {
        try
        {
            if (_service is null)
                throw new InvalidOperationException(T("Maintenance.ServiceUnavailable"));
            if (_recalcFrom.SelectedDate is not DateTime fromPicked)
                throw new InvalidOperationException(T("Maintenance.RecalcFromRequired"));
            if (_recalcTo.SelectedDate is not DateTime toPicked)
                throw new InvalidOperationException(T("Maintenance.RecalcToRequired"));
            _recalcButton.IsEnabled = false;
            try
            {
                var preview = await _service.PreviewRecalculationAsync(
                    CurrentCompanyCode,
                    DateOnly.FromDateTime(fromPicked),
                    DateOnly.FromDateTime(toPicked));
                _preview = preview;
                _changesGrid.ItemsSource = preview.Changes;
                _adjustmentsGrid.ItemsSource = preview.Adjustments;
                _postButton.IsEnabled = preview.Changes.Count > 0;
                _recalcResults.Items.Add(Tf("Maintenance.RecalcPreviewSummary",
                    preview.MovementsReplayed, preview.Changes.Count, preview.Adjustments.Count,
                    F2Ui.Fmt(preview.TotalDelta)));
                if (preview.Changes.Count == 0)
                    _recalcResults.Items.Add(T("Maintenance.RecalcNoChanges"));
                _statusBar.Text = AppClock.LocalNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture);
            }
            finally
            {
                _recalcButton.IsEnabled = true;
            }
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private async Task PostAdjustmentsAsync()
    {
        if (_service is null || _preview is null)
            return;
        
            if (!DlgSvc.Confirm(this, Tf("Maintenance.RecalcPostConfirm", _preview.Adjustments.Count, F2Ui.Fmt(_preview.TotalDelta)), Title))
            return;
        try
        {
            _postButton.IsEnabled = false;
            _recalcButton.IsEnabled = false;
            try
            {
                var applied = await _service.ApplyRecalculationAsync(
                    CurrentCompanyCode, _preview.FromDate, _preview.ToDate,
                    T("Maintenance.RecalcReason"), CurrentUserId,
                    DateOnly.FromDateTime(AppClock.Today), _preview);
                _recalcResults.Items.Add(Tf("Maintenance.RecalcPosted", applied.JobId, applied.PostedEntries.Count));
                foreach (var entry in applied.PostedEntries)
                    _recalcResults.Items.Add(Tf("Maintenance.RecalcPostedEntry", entry.ItemCode, entry.DocumentNumber));
                _statusBar.Text = AppClock.LocalNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture);
            }
            finally
            {
                _recalcButton.IsEnabled = true;
                InvalidatePreview();
            }
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private void PopulateCheckCatalog()
    {
        _checks.Children.Clear();
        foreach (var key in new[]
        {
            "Maintenance.CheckDatabaseConnection",
            "Maintenance.CheckDatabaseIntegrity",
            "Maintenance.CheckMigrationLedger",
            "Maintenance.CheckTrialBalance"
        })
        {
            _checks.Children.Add(new TextBlock
            {
                Text = T(key),
                Margin = new Thickness(8, 8, 16, 8),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = Brushes.Black
            });
        }
    }

    private async Task ConfirmBackupAndRunAsync()
    {
        if (_running)
            return;

        var prompt = new MaintenanceBackupPromptWin { Owner = this };
        var decision = prompt.ShowDialog();
        if (decision is null)
            return;

        if (decision.Value)
        {
            try
            {
                if (AppHost.Backup is null)
                    throw new InvalidOperationException(T("Maintenance.BackupUnavailable"));
                if (!AppHost.Permissions.Has(PermCat.Backup.Create))
                    throw new InvalidOperationException(T("Maintenance.BackupPermissionDenied"));

                _runButton.IsEnabled = false;
                _statusBar.Text = T("Maintenance.CreatingBackup");
                var backupPath = await AppHost.Backup.CreateBackupAsync(CurrentCompanyCode);
                if (!await AppHost.Backup.ValidateBackupAsync(backupPath))
                    throw new InvalidOperationException(T("Maintenance.BackupVerifyFailed"));
                _statusBar.Text = Tf("Maintenance.BackupCreated", backupPath);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MaintenanceWin.Backup");
                _statusBar.Text = T("Maintenance.BackupFailed");
                MessageBox.Show(this, Tf("Maintenance.BackupFailedDetails", ex.Message),
                    Title, MessageBoxButton.OK, MessageBoxImage.Error);
                _runButton.IsEnabled = true;
                return;
            }
        }

        await RunChecksAsync();
    }

    private async Task RunChecksAsync()
    {
        if (_running)
            return;

        _running = true;
        _runButton.IsEnabled = false;
        _progress.Value = 0;
        _progressText.Text = Tf("Maintenance.ChecksProgress", 0);
        _statusBar.Text = T("Maintenance.ChecksRunning");

        var progress = new Progress<double>(value =>
        {
            _progress.Value = Math.Clamp(value, 0, 100);
            _progressText.Text = Tf("Maintenance.ChecksProgress", (int)Math.Round(_progress.Value));
        });

        var checks = new List<(string LabelKey, Func<Task<string>> Execute)>
        {
            ("Maintenance.CheckDatabaseConnection", CheckDatabaseConnectionAsync),
            ("Maintenance.CheckDatabaseIntegrity", CheckDatabaseIntegrityAsync),
            ("Maintenance.CheckMigrationLedger", CheckMigrationLedgerAsync),
            ("Maintenance.CheckTrialBalance", CheckTrialBalanceAsync)
        };

        try
        {
            var window = new MaintenanceChecksWin(checks, progress) { Owner = this };
            window.ShowDialog();
            if (window.WasCancelled)
            {
                _statusBar.Text = T("Maintenance.ChecksCancelled");
            }
            else
            {
                _statusBar.Text = window.FailedCount == 0
                    ? T("Maintenance.ChecksCompleted")
                    : Tf("Maintenance.ChecksCompletedWithErrors", window.FailedCount);
                _progress.Value = 100;
                _progressText.Text = Tf("Maintenance.ChecksProgress", 100);
            }

            if (_service is not null)
            {
                try
                {
                    var reportNo = await _service.SaveMaintenanceReportAsync(
                        CurrentCompanyCode,
                        AppHost.Session.CurrentUser ?? "system",
                        DatabaseRuntime.GetProvider(),
                        window.WasCancelled ? "Cancelled" : "Completed",
                        window.CheckCount,
                        window.PassedCount,
                        0,
                        window.FailedCount,
                        window.ReportJson);
                    _statusBar.Text = Tf("Maintenance.ReportSaved", reportNo);
                }
                catch (Exception reportError)
                {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, reportError, "MaintenanceWin.SaveReport");
                    _statusBar.Text = T("Maintenance.ReportSaveFailed");
                    MessageBox.Show(this, Tf("Maintenance.ReportSaveFailed", reportError.Message),
                        Title, MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }
        finally
        {
            _running = false;
            _runButton.IsEnabled = true;
        }

    }

    private async Task<string> CheckDatabaseConnectionAsync()
    {
        if (_health is not { } health)
            throw new InvalidOperationException(T("Maintenance.HealthUnavailable"));
        var result = await health.CheckAsync();
        if (!result.IsAvailable)
            throw new InvalidOperationException(result.Message);
        return Tf("Maintenance.DatabaseConnectionResult", result.Provider,
            result.Latency?.TotalMilliseconds.ToString("0", CultureInfo.CurrentCulture) ?? "-");
    }

    private async Task<string> CheckDatabaseIntegrityAsync()
    {
        if (_service is null)
            throw new InvalidOperationException(T("Maintenance.ServiceUnavailable"));

        var summary = await _service.GetIntegritySummaryAsync();
        if (!IntegritySummaryIsClean(summary))
            throw new InvalidOperationException(summary);
        return summary;
    }

    private async Task<string> CheckMigrationLedgerAsync()
    {
        if (_service is null)
            throw new InvalidOperationException(T("Maintenance.ServiceUnavailable"));
        var schema = await _service.GetSchemaVersionAsync();
        return Tf("Maintenance.MigrationLedgerResult", schema.AppliedCount,
            string.IsNullOrWhiteSpace(schema.HighestMigrationId) ? "-" : schema.HighestMigrationId);
    }

    private async Task<string> CheckTrialBalanceAsync()
    {
        if (_service is null)
            throw new InvalidOperationException(T("Maintenance.ServiceUnavailable"));

        var audit = await _service.GetTrialBalanceIntegrityAsync(CurrentCompanyCode);
        if (!audit.IsClean)
            throw new InvalidOperationException(T("Maintenance.TbFailed"));

        var periods = new List<string>();
        foreach (var period in audit.Periods)
        {
            var periodName = string.IsNullOrWhiteSpace(period.Period)
                ? T("Maintenance.NoPeriod") : period.Period;
            var line = Tf("Maintenance.TbPeriodLine", periodName, period.Entries,
                F2Ui.Fmt(period.Debit), F2Ui.Fmt(period.Credit),
                period.IsBalanced ? T("Maintenance.TbBalanced") : T("Maintenance.TbUnbalanced"));
            if (period.Status is "CLOSED" or "LOCKED")
                line += " " + T("Maintenance.TbPeriodClosed");
            periods.Add(line);
        }
        periods.Add(T("Maintenance.TbOk"));
        periods.Add(Tf("Maintenance.TbOrphans", audit.OrphanLineCount));
        periods.Add(Tf("Maintenance.TbNoLines", audit.PostedEntriesWithoutLines));
        return string.Join(Environment.NewLine, periods);
    }

    private static bool IntegritySummaryIsClean(string summary)
    {
        if (string.IsNullOrWhiteSpace(summary))
            return false;
        if (summary.Contains("integrity_check:", StringComparison.OrdinalIgnoreCase)
            && !summary.Contains("integrity_check: ok", StringComparison.OrdinalIgnoreCase))
            return false;

        foreach (var metric in IntegrityMetrics)
        {
            var marker = metric + ":";
            var index = summary.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
                continue;
            var value = summary[(index + marker.Length)..].TrimStart();
            var token = value.Split(IntegritySeparators, StringSplitOptions.RemoveEmptyEntries)[0];
            if (!long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) || count != 0)
                return false;
        }
        return true;
    }


private sealed class MaintenanceBackupPromptWin : BaseWin
{
    private readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16) };
    private readonly Button _backupButton = new();
    private readonly Button _skipButton = new();

    protected override bool PersistGeometry => false;

    public MaintenanceBackupPromptWin()
    {
        Width = 460;
        Height = 220;
        MinWidth = 460;
        MinHeight = 220;
        MaxWidth = 460;
        MaxHeight = 220;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        BuildUi();
        Closing += (_, e) => { if (DialogResult is null) e.Cancel = true; };
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(16) };
        F2Ui.StyleButton(_backupButton, "Maintenance.BackupPromptOk");
        F2Ui.StyleButton(_skipButton, "Maintenance.BackupPromptCancel");
        _backupButton.Click += (_, _) => DialogResult = true;
        _skipButton.Click += (_, _) => DialogResult = false;
        var commands = F2Ui.BottomBar(_skipButton, _backupButton);
        DockPanel.SetDock(commands, Dock.Bottom);
        root.Children.Add(commands);
        root.Children.Add(_message);
        Content = root;
        ApplyLocalizedText();
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("Maintenance.BackupPromptTitle");
        _message.Text = T("Maintenance.BackupPrompt");
        F2Ui.ApplyTexts(new List<(TextBlock Label, string Key)>(),
            new List<(DataGridColumn, string)>(), new[] { _backupButton, _skipButton }, T);
    }
}

private sealed class MaintenanceChecksWin : BaseWin
{
    private sealed record CheckRow(string LabelKey, Func<Task<string>> Execute, TextBlock Label, TextBlock Detail, TextBlock State);

    private readonly IReadOnlyList<(string LabelKey, Func<Task<string>> Execute)> _checks;
    private readonly IProgress<double> _progress;
    private readonly StackPanel _rows = new() { Orientation = Orientation.Vertical };
    private readonly TextBlock _summary = new() { Margin = new Thickness(0, 8, 0, 0) };
    private readonly Button _closeButton = new();
    private readonly Button _cancelButton = new();
    private readonly List<CheckRow> _items = new();
    private bool _started;
    private bool _finished;
    private bool _cancelRequested;

    public bool WasCancelled => _cancelRequested;

    public int FailedCount { get; private set; }
    public int PassedCount { get; private set; }
    public int CheckCount => _items.Count;
    public string ReportJson { get; private set; } = "{}";
    private readonly DateTimeOffset _startedAt = AppClock.LocalNowOffset;

    public MaintenanceChecksWin(
        IReadOnlyList<(string LabelKey, Func<Task<string>> Execute)> checks,
        IProgress<double> progress)
    {
        _checks = checks ?? throw new ArgumentNullException(nameof(checks));
        _progress = progress ?? throw new ArgumentNullException(nameof(progress));
        Title = T("Maintenance.ChecksWindowTitle");
        Width = 760;
        Height = 520;
        MinWidth = 600;
        MinHeight = 380;
        BuildUi();
        Loaded += async (_, _) => await ExecuteChecksAsync();
        Closing += (_, e) =>
        {
            if (_started && !_finished)
            {
                e.Cancel = true;
                RequestCancel();
            }
        };
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12) };
        F2Ui.StyleButton(_closeButton, "Maintenance.ChecksClose");
        F2Ui.StyleButton(_cancelButton, "Maintenance.ChecksCancel");
        _closeButton.IsEnabled = false;
        _closeButton.Click += (_, _) => Close();
        _cancelButton.Click += (_, _) => RequestCancel();
        var bottom = F2Ui.BottomBar(_cancelButton, _closeButton);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _rows
        };
        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(scroll, 0);
        Grid.SetRow(_summary, 1);
        body.Children.Add(scroll);
        body.Children.Add(_summary);
        root.Children.Add(body);
        Content = root;

        foreach (var check in _checks)
        {
            var label = new TextBlock { Text = T(check.LabelKey), Foreground = Brushes.Black, FontWeight = FontWeights.SemiBold };
            var detail = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Black, Margin = new Thickness(0, 4, 0, 0) };
            var state = new TextBlock { Text = T("Maintenance.CheckRunning"), Foreground = Brushes.Gray, Margin = new Thickness(8, 0, 0, 0) };
            var heading = new DockPanel();
            DockPanel.SetDock(state, Dock.Right);
            heading.Children.Add(state);
            heading.Children.Add(label);
            var rowPanel = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            rowPanel.Children.Add(heading);
            rowPanel.Children.Add(detail);
            var border = new Border { Child = rowPanel, Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 6), BorderThickness = new Thickness(1) };
            border.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            _rows.Children.Add(border);
            _items.Add(new CheckRow(check.LabelKey, check.Execute, label, detail, state));
        }
        ApplyLocalizedText();
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("Maintenance.ChecksWindowTitle");
        F2Ui.ApplyTexts(new List<(TextBlock Label, string Key)>(),
            new List<(DataGridColumn, string)>(), new[] { _cancelButton, _closeButton }, T);
        foreach (var item in _items)
            item.Label.Text = T(item.LabelKey);
    }

    private void RequestCancel()
    {
        if (_finished || _cancelRequested)
            return;

        _cancelRequested = true;
        _cancelButton.IsEnabled = false;
        _summary.Text = T("Maintenance.ChecksCancelPending");
    }

    private async Task ExecuteChecksAsync()
    {
        if (_started)
            return;
        _started = true;
        var completed = 0;

        foreach (var item in _items)
        {
            if (_cancelRequested)
                break;

            item.Label.Foreground = Brushes.DodgerBlue;
            item.State.Text = T("Maintenance.CheckRunning");
            item.State.Foreground = Brushes.DodgerBlue;
            try
            {
                var detail = await item.Execute();
                PassedCount++;
                item.Detail.Text = Tf("Maintenance.CheckPassed", T(item.LabelKey), detail);
                item.State.Text = "✓";
                item.State.Foreground = Brushes.Gray;
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MaintWin.Check");
                FailedCount++;
                item.Detail.Text = Tf("Maintenance.CheckFailed", T(item.LabelKey), ex.Message);
                item.State.Text = "!";
                item.State.Foreground = Brushes.DarkRed;
            }
            finally
            {
                // The active item is highlighted only while its check is running.
                item.Label.Foreground = Brushes.Black;
                completed++;
                _progress.Report(completed * 100d / Math.Max(1, _items.Count));
            }
        }

        ReportJson = JsonSerializer.Serialize(new
        {
            startedAt = _startedAt,
            completedAt = AppClock.LocalNowOffset,
            status = _cancelRequested ? "Cancelled" : "Completed",
            checks = _items.Select(item => new
            {
                key = item.LabelKey,
                label = T(item.LabelKey),
                state = item.State.Text == "✓" ? "Passed" : item.State.Text == "!" ? "Failed" : "NotRun",
                detail = item.Detail.Text
            }).ToArray()
        }, ReportJsonOptions);

        _summary.Text = _cancelRequested
            ? T("Maintenance.ChecksCancelled")
            : FailedCount == 0
                ? T("Maintenance.ChecksCompleted")
                : Tf("Maintenance.ChecksCompletedWithErrors", FailedCount);
        _finished = true;
        _cancelButton.IsEnabled = false;
        _closeButton.IsEnabled = true;
        if (_cancelRequested)
            Close();
    }
}

private sealed class MaintenanceHistoryWin : BaseWin
{
    private readonly OperationsService? _service;
    private readonly StackPanel _items = new() { Orientation = Orientation.Vertical };
    private readonly TextBlock _details = new() { TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Consolas") };
    private readonly TextBlock _empty = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8) };
    private readonly Button _closeButton = new() { MinWidth = 100, Margin = new Thickness(4) };

    public MaintenanceHistoryWin()
    {
        _service = AppHost.Operations;
        Width = 980;
        Height = 620;
        MinWidth = 640;
        MinHeight = 360;
        BuildUi();
        Loaded += async (_, _) => await LoadHistoryAsync();
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("Maintenance.ReportWindowTitle");
        _closeButton.Content = T("Maintenance.ReportClose");
    }

    private void BuildUi()
    {
        Title = T("Maintenance.ReportWindowTitle");
        var root = new DockPanel { Margin = new Thickness(12) };
        _closeButton.Click += (_, _) => Close();
        var bottom = F2Ui.BottomBar(_closeButton);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var listScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _items };
        Grid.SetColumn(listScroll, 0);
        body.Children.Add(listScroll);
        var detailScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(12, 0, 0, 0), Content = _details };
        Grid.SetColumn(detailScroll, 1);
        body.Children.Add(detailScroll);
        root.Children.Add(body);
        Content = root;
    }

    private async Task LoadHistoryAsync()
    {
        _items.Children.Clear();
        if (_service is not { } operations)
        {
            _empty.Text = T("Maintenance.ServiceUnavailable");
            _items.Children.Add(_empty);
            return;
        }

        try
        {
            var rows = await operations.GetMaintenanceReportsAsync(CurrentCompanyCode, 300);
            if (rows.Count == 0)
            {
                _empty.Text = T("Maintenance.ReportEmpty");
                _items.Children.Add(_empty);
                return;
            }

            foreach (var report in rows)
            {
                var button = new Button
                {
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Margin = new Thickness(2),
                    Padding = new Thickness(8),
                    Content = $"{T("Maintenance.ReportNumber")} {report.ReportNo:D6}\n{report.RunAt}\n{StatusText(report.Status)} · {report.FailedCount} {T("Maintenance.ReportFailed")}"
                };
                button.Click += async (_, _) => await ShowReportAsync(report.ReportNo);
                _items.Children.Add(button);
            }
            await ShowReportAsync(rows[0].ReportNo);
        }
        catch (Exception ex)
        {
            _empty.Text = ex.Message;
            _items.Children.Add(_empty);
        }
    }

    private static string StatusText(string status)
        => string.Equals(status, "Cancelled", StringComparison.OrdinalIgnoreCase)
            ? T("Maintenance.ReportCancelled")
            : T("Maintenance.ReportCompleted");

    private async Task ShowReportAsync(long reportNo)
    {
        if (_service is not { } operations)
            return;
        var report = await operations.GetMaintenanceReportAsync(CurrentCompanyCode, reportNo);
        if (report is null)
        {
            _details.Text = T("Maintenance.ReportEmpty");
            return;
        }

        var pretty = report.ReportJson;
        try
        {
            using var document = JsonDocument.Parse(report.ReportJson);
            pretty = JsonSerializer.Serialize(document, ReportJsonOptions);
        }
        catch (JsonException ex)
        {
            // The stored report JSON is invalid: show it raw below,
            // but never silently — the corruption is catalog-coded.
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "MaintenanceWin.ReportDetails.Json");
        }

        _details.Text =
            $"{T("Maintenance.ReportNumber")}: {report.ReportNo:D6}\n" +
            $"{T("Maintenance.ReportDate")}: {report.RunAt}\n" +
            $"{T("Maintenance.ReportUser")}: {report.CreatedBy}\n" +
            $"{T("Maintenance.ReportProvider")}: {report.Provider}\n" +
            $"{T("Maintenance.ReportStatus")}: {StatusText(report.Status)}\n" +
            $"{T("Maintenance.ReportChecks")}: {report.CheckCount} · {T("Maintenance.ReportPassed")}: {report.PassedCount} · " +
            $"{T("Maintenance.ReportWarnings")}: {report.WarningCount} · {T("Maintenance.ReportFailed")}: {report.FailedCount}\n\n{pretty}";
    }
}
}
