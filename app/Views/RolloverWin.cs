using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using ShouTech.App.Configuration;
using ShouTech.App.Services;
using ShouTech.Domain;
using ShouTech.Application.Services;
using ShouTech.Domain.Entities;

namespace ShouTech.App.Views;

/// <summary>
/// Data rollover window (Man 2026-12-26): roll over to a NEW
/// database — every card with its full data, account cards
/// without balances, one opening journal voucher with every
/// account balance, opening-goods invoices at cost, source
/// database unchanged (docs/OPENING_ROLLOVER_RESEARCH_2026-12-26.md).
/// The same window lists fiscal years and keeps the continuous-
/// ledger year tools (create next year, checked close, reopen).
/// </summary>
public sealed class RolloverWin : BaseWin
{
    private static readonly ConcurrentDictionary<string, CompositeFormat> CompositeFormats =
        new(StringComparer.Ordinal);

    private static string FormatLocalized(string pattern, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture,
            CompositeFormats.GetOrAdd(pattern, static v => CompositeFormat.Parse(v)), args);

    protected override string? ScheduleTintName => "Cedar";
    private readonly OperationsService? _service;
    private readonly List<FiscalYearRow> _years = new();
    private readonly List<(TextBlock Label, string Key)> _labels = new();
    private readonly List<(DataGridColumn Column, string Key)> _headers = new();

    private readonly DataGrid _grid = new();
    private readonly TextBlock _note = new();
    private readonly TextBlock _statusBar = new();
    private readonly Button _createButton = new();
    private readonly Button _closingEntryButton = new();
    private readonly Button _closeYearButton = new();
    private readonly Button _reopenYearButton = new();
    private readonly Button _newDbButton = new();
    private readonly Button _refreshButton = new();
    private readonly Button _closeButton = new();

    public RolloverWin()
    {
        _service = AppHost.Operations;
        Width = 920;
        Height = 560;
        MinWidth = 660;
        MinHeight = 360;
        BuildUi();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.Has(PermCat.System.FiscalRollForward))
        {
            MessageBox.Show(this, T("Rollover.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
            return;
        }
        await RefreshAsync();
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12) };
        root.Children.Add(F2Ui.StatusBar(_statusBar));

        F2Ui.StyleButton(_createButton, "Rollover.CreateNext");
        F2Ui.StyleButton(_closingEntryButton, "Rollover.ClosingEntry");
        F2Ui.StyleButton(_closeYearButton, "Rollover.CloseYear");
        F2Ui.StyleButton(_reopenYearButton, "Rollover.ReopenYear");
        F2Ui.StyleButton(_newDbButton, "Rollover.NewDb");
        F2Ui.StyleButton(_refreshButton, "Common.Refresh");
        F2Ui.StyleButton(_closeButton, "Common.Close");
        _createButton.Click += async (_, _) => await CreateNextAsync();
        _closingEntryButton.Click += async (_, _) => await GenerateClosingEntryAsync();
        _closeYearButton.Click += async (_, _) => await CloseYearAsync();
        _reopenYearButton.Click += async (_, _) => await ReopenYearAsync();
        _newDbButton.Click += async (_, _) => await RolloverNewDbAsync();
        _refreshButton.Click += async (_, _) => await RefreshAsync();
        _closeButton.Click += (_, _) => Close();
        root.Children.Add(F2Ui.BottomBar(_newDbButton, _createButton, _closingEntryButton, _closeYearButton, _reopenYearButton, _refreshButton, _closeButton));

        var content = new DockPanel();
        _note.Margin = new Thickness(0, 0, 0, 8);
        _note.TextWrapping = TextWrapping.Wrap;
        DockPanel.SetDock(_note, Dock.Top);
        content.Children.Add(_note);

        F2Ui.ConfigureGrid(_grid);
        _grid.Columns.Add(F2Ui.TextCol(_headers, "Rollover.Year", nameof(FiscalYearRow.FiscalYear), 90, center: true));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "Rollover.Start", nameof(FiscalYearRow.StartDate), 120, center: true));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "Rollover.End", nameof(FiscalYearRow.EndDate), 120, center: true));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "Rollover.Current", nameof(FiscalYearRow.IsCurrent), 90, center: true));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "Rollover.Closed", nameof(FiscalYearRow.IsClosed), 90, center: true));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "Rollover.ClosedBy", nameof(FiscalYearRow.ClosedBy), 130));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "Rollover.ClosedAt", nameof(FiscalYearRow.ClosedAt), 160, center: true));
        content.Children.Add(_grid);

        root.Children.Add(content);
        Content = root;
        ApplyLocalizedText();
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("Rollover.Title");
        _note.Text = T("Rollover.BalancesNote");
        F2Ui.ApplyTexts(_labels, _headers, new[] { _newDbButton, _createButton, _closingEntryButton, _closeYearButton, _reopenYearButton, _refreshButton, _closeButton }, T);
        _statusBar.Text = $"{_years.Count}";
    }

    private async Task RefreshAsync()
    {
        try
        {
            if (_service is null)
            {
                _statusBar.Text = T("Rollover.ServiceUnavailable");
                return;
            }
            var rows = await _service.GetFiscalYearsAsync(CurrentCompanyCode);
            _years.Clear();
            _years.AddRange(rows);
            _grid.ItemsSource = null;
            _grid.ItemsSource = _years;
            _statusBar.Text = $"{_years.Count}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task RolloverNewDbAsync()
    {
        try
        {
            if (_service is null)
                throw new InvalidOperationException(T("Rollover.ServiceUnavailable"));
            var all = await CoLocalStore.LoadAllAsync();
            var source = all.FirstOrDefault(c => string.Equals(
                c.Code, CurrentCompanyCode, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException(T("Rollover.ServiceUnavailable"));

            var code = DlgSvc.PromptText(this, T("Rollover.NewDb"), T("Rollover.NewCode"));
            if (string.IsNullOrWhiteSpace(code)) return;
            code = code.Trim();
            if (all.Any(c => string.Equals(c.Code, code, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException(T("Rollover.CodeExists"));
            var name = DlgSvc.PromptText(this, T("Rollover.NewDb"), T("Rollover.NewName"));
            if (string.IsNullOrWhiteSpace(name)) return;
            var defaultOpening = _years.Count > 0
                ? DateOnly.Parse(_years.Max(y => y.EndDate)!, CultureInfo.InvariantCulture).AddDays(1)
                : new DateOnly(AppClock.Today.Year + 1, 1, 1);
            var dateText = DlgSvc.PromptText(this, T("Rollover.NewDb"),
                $"{T("Rollover.OpeningDate")} [{defaultOpening:yyyy-MM-dd}]");
            if (dateText is null) return;
            var opening = string.IsNullOrWhiteSpace(dateText)
                ? defaultOpening
                : DateOnly.TryParseExact(dateText.Trim(), "yyyy-MM-dd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
                    ? parsed
                    : throw new InvalidOperationException(T("Rollover.BadDate"));
            if (!DlgSvc.ConfirmWarning(this, T("Rollover.ConfirmNewDb"), Title))
                return;

            var clone = JsonSerializer.Deserialize<StoredCoRec>(
                JsonSerializer.Serialize(source))!;
            clone.Code = code;
            clone.Name = name.Trim();
            clone.FiscalYearStart = opening.ToDateTime(TimeOnly.MinValue);
            clone.FiscalYearEnd = opening.AddYears(1).AddDays(-1).ToDateTime(TimeOnly.MinValue);
            clone.CreatedAt = AppClock.UtcNow;
            clone.LastOpenedAt = null;
            clone.Enabled = true;

            string target;
            if (string.Equals(source.DatabaseProvider, "PostgreSQL", StringComparison.OrdinalIgnoreCase)
                || !string.IsNullOrWhiteSpace(source.PgDatabase))
            {
                var dbName = new string(code.ToLowerInvariant()
                    .Select(ch => char.IsAsciiLetterOrDigit(ch) || ch == '_' ? ch : '_').ToArray());
                if (dbName.Length == 0 || char.IsDigit(dbName[0])) dbName = "co_" + dbName;
                clone.PgDatabase = dbName;
                clone.DbPath = dbName;
                target = PgConn.BuildRecordConnectionString(clone)
                    ?? throw new InvalidOperationException(T("Rollover.ServiceUnavailable"));
            }
            else
            {
                var targetPath = AppPaths.CompanyDbPath(name.Trim(), code,
                    all.Select(c => AppPaths.CompanyFolderName(c.Name, c.Code)));
                clone.DbPath = targetPath;
                clone.AltDbPath = string.Empty;
                target = $"Data Source={targetPath}";
            }

            _newDbButton.IsEnabled = false;
            RolloverNewDbResult result;
            try
            {
                result = await _service.RolloverToNewDatabaseAsync(
                    CurrentCompanyCode, CurrentUserId, target, opening, code, name.Trim());
            }
            finally
            {
                _newDbButton.IsEnabled = true;
            }
            // Register only after the new database exists complete.
            await CoLocalStore.SaveCompanyAsync(clone);
            MessageBox.Show(this, FormatLocalized(
                T("Rollover.DoneNewDb"), result.NewCompanyCode, result.OpeningDate,
                result.OpeningJournalLines, result.OpeningDebit, result.OpeningCredit,
                result.OpeningStockDocuments, result.OpeningStockLines,
                result.StockValue, result.InventoryAccountBalance,
                result.StockGlDifference),
                Title, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task CreateNextAsync()
    {
        try
        {
            if (_service is null)
                throw new InvalidOperationException(T("Rollover.ServiceUnavailable"));
            await _service.CreateNextFiscalYearAsync(CurrentCompanyCode, CurrentUserId);
            MessageBox.Show(this, T("Rollover.Created"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task GenerateClosingEntryAsync()
    {
        try
        {
            if (_service is null)
                throw new InvalidOperationException(T("Rollover.ServiceUnavailable"));
            if (_grid.SelectedItem is not FiscalYearRow row)
                throw new InvalidOperationException(T("Rollover.SelectYear"));
            if (row.IsClosed)
                throw new InvalidOperationException(T("Rollover.AlreadyClosed"));
            if (!DlgSvc.ConfirmDestructive(this, T("Rollover.ConfirmClosingEntry"), Title))
                return;
            var result = await _service.GenerateClosingEntryAsync(
                CurrentCompanyCode, row.Id, CurrentUserId);
            MessageBox.Show(this, FormatLocalized(
                T("Rollover.ClosingEntryDone"), result.DocumentNumber,
                result.Lines,
                result.NetProfit.ToString("N2", CultureInfo.InvariantCulture),
                result.RetainedEarningsCode),
                Title, MessageBoxButton.OK, MessageBoxImage.Information);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task CloseYearAsync()
    {
        try
        {
            if (_service is null)
                throw new InvalidOperationException(T("Rollover.ServiceUnavailable"));
            if (_grid.SelectedItem is not FiscalYearRow row)
                throw new InvalidOperationException(T("Rollover.SelectYear"));
            if (row.IsClosed)
                throw new InvalidOperationException(T("Rollover.AlreadyClosed"));
            if (!DlgSvc.ConfirmDestructive(this, T("Rollover.ConfirmClose"), Title))
                return;
            await _service.CloseFiscalYearAsync(CurrentCompanyCode, row.Id, CurrentUserId);
            MessageBox.Show(this, T("Rollover.ClosedOk"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task ReopenYearAsync()
    {
        try
        {
            if (_service is null)
                throw new InvalidOperationException(T("Rollover.ServiceUnavailable"));
            if (_grid.SelectedItem is not FiscalYearRow row)
                throw new InvalidOperationException(T("Rollover.SelectYear"));
            if (!row.IsClosed)
                throw new InvalidOperationException(T("Rollover.NotClosed"));
            if (!DlgSvc.ConfirmDestructive(this, T("Rollover.ConfirmReopen"), Title))
                return;
            var reason = DlgSvc.PromptText(this, T("Rollover.ReopenYear"), T("Rollover.ReopenReason"));
            if (string.IsNullOrWhiteSpace(reason))
                return;
            await _service.ReopenFiscalYearAsync(CurrentCompanyCode, row.Id, CurrentUserId, reason);
            MessageBox.Show(this, T("Rollover.ReopenedOk"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
