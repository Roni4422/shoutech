using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using ShouTech.App.Services;
using ShouTech.Application.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;

namespace ShouTech.App.Views;

/// <summary>
/// POS sync / outbox window: a real viewer over outbound_messages
/// (migration 006) — channel, recipient, subject, status, attempts, last
/// error and schedule. Retry performs a real write: a FAILED row is reset to
/// QUEUED with attempts cleared so the sync engine picks it up again.
/// </summary>
public sealed class PosSyncWin : BaseWin
{
    protected override string? ScheduleTintName => "Harbor";
    private readonly OperationsService? _service;
    private readonly List<OutboundMessageRow> _rows = new();
    private readonly List<(TextBlock Label, string Key)> _labels = new();
    private readonly List<(DataGridColumn Column, string Key)> _headers = new();

    private readonly DataGrid _grid = new();
    private readonly TextBlock _statusBar = new();
    private readonly TextBlock _securityNote = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ComboBox _statusFilter = new();
    private readonly Button _retryButton = new();
    private readonly Button _syncButton = new();
    private readonly Button _refreshButton = new();
    private readonly Button _closeButton = new();
    private readonly Button _reportButton = new();

    public PosSyncWin()
    {
        _service = AppHost.Operations;
        Width = 1080;
        Height = 600;
        MinWidth = 660;
        MinHeight = 360;
        BuildUi();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.Has(PermCat.Pos.SyncExecute))
        {
            MessageBox.Show(this, T("PosSync.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
            return;
        }
        await RefreshAsync();
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12) };
        root.Children.Add(F2Ui.StatusBar(_statusBar));

        F2Ui.StyleButton(_retryButton, "PosSync.Retry");
        F2Ui.StyleButton(_syncButton, "PosSync.SyncNow");
        F2Ui.StyleButton(_refreshButton, "Common.Refresh");
        F2Ui.StyleButton(_closeButton, "Common.Close");
        F2Ui.StyleButton(_reportButton, "PosSync.Report");
        _retryButton.Click += async (_, _) => await RetryAsync();
        _syncButton.Click += async (_, _) => await SyncNowAsync();
        _refreshButton.Click += async (_, _) => await RefreshAsync();
        _closeButton.Click += (_, _) => Close();
        _reportButton.Click += async (_, _) => await ReportAsync();
        root.Children.Add(F2Ui.BottomBar(_syncButton, _reportButton, _retryButton, _refreshButton, _closeButton));

        // Status filter strip (R5): All / Queued / Sent / Failed
        // over the loaded outbox rows.
        var filterStrip = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        var filterLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        _labels.Add((filterLabel, "PosSync.Status"));
        filterStrip.Children.Add(filterLabel);
        _statusFilter.Width = 160;
        _statusFilter.Items.Add(new ComboBoxItem { Tag = "", Content = T("PosSync.All") });
        _statusFilter.Items.Add(new ComboBoxItem { Tag = "QUEUED", Content = T("PosSync.Queued") });
        _statusFilter.Items.Add(new ComboBoxItem { Tag = "SENT", Content = T("PosSync.Sent") });
        _statusFilter.Items.Add(new ComboBoxItem { Tag = "FAILED", Content = T("PosSync.Failed") });
        _statusFilter.SelectedIndex = 0;
        _statusFilter.SelectionChanged += (_, _) => ApplyFilter();
        AttachEnterAction(_statusFilter, () => _ = RefreshAsync());
        filterStrip.Children.Add(_statusFilter);
        DockPanel.SetDock(filterStrip, Dock.Top);
        root.Children.Add(filterStrip);

        // Branch-security requirements stay visible where sync is
        // managed (Man 2026-12-25): VPN MFA, SMB encryption/signing,
        // unique per-branch keys. Full text in the user guide.
        _securityNote.Margin = new Thickness(0, 0, 0, 8);
        _labels.Add((_securityNote, "PosSync.SecurityNote"));
        DockPanel.SetDock(_securityNote, Dock.Top);
        root.Children.Add(_securityNote);

        F2Ui.ConfigureGrid(_grid);
        _grid.Columns.Add(F2Ui.TextCol(_headers, "PosSync.Channel", nameof(OutboundMessageRow.Channel), 90, center: true));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "PosSync.Recipient", nameof(OutboundMessageRow.Recipient), 190));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "PosSync.Subject", nameof(OutboundMessageRow.Subject), 220));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "PosSync.Status", nameof(OutboundMessageRow.Status), 90, center: true));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "PosSync.Attempts", nameof(OutboundMessageRow.Attempts), 80, numeric: true));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "PosSync.LastError", nameof(OutboundMessageRow.LastError), 240));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "PosSync.Created", nameof(OutboundMessageRow.CreatedAt), 150, center: true));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "PosSync.NextAttempt", nameof(OutboundMessageRow.NextAttemptAt), 150, center: true));
        root.Children.Add(_grid);

        Content = root;
        ApplyLocalizedText();
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("PosSync.Title");
        F2Ui.ApplyTexts(_labels, _headers, new[] { _syncButton, _reportButton, _retryButton, _refreshButton, _closeButton }, T);
        foreach (ComboBoxItem item in _statusFilter.Items)
        {
            item.Content = (item.Tag as string) switch
            {
                "QUEUED" => T("PosSync.Queued"),
                "SENT" => T("PosSync.Sent"),
                "FAILED" => T("PosSync.Failed"),
                _ => T("PosSync.All")
            };
        }
        UpdateStatus();
    }

    private async Task RefreshAsync()
    {
        try
        {
            if (_service is null)
            {
                _statusBar.Text = T("PosSync.ServiceUnavailable");
                return;
            }
            var rows = await _service.GetOutboundMessagesAsync(CurrentCompanyCode);
            _rows.Clear();
            _rows.AddRange(rows);
            ApplyFilter();
            UpdateStatus();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosSyncWin.RefreshAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ApplyFilter()
    {
        var keepId = (_grid.SelectedItem as OutboundMessageRow)?.Id;
        var status = (_statusFilter.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty;
        var visible = status.Length == 0
            ? _rows
            : _rows.Where(r => string.Equals(r.Status, status, StringComparison.OrdinalIgnoreCase)).ToList();
        _grid.ItemsSource = null;
        _grid.ItemsSource = visible;
        var keep = visible.FirstOrDefault(r => r.Id == keepId);
        if (keep is not null)
            SelectGridRow(_grid, keep);
        else
            SelectFirstGridRow(_grid);
    }

    private void UpdateStatus()
    {
        var failed = 0;
        foreach (var r in _rows)
            if (r.Status == "FAILED")
                failed++;
        _statusBar.Text = $"{_rows.Count} · {T("PosSync.Failed")}: {failed}";
    }

    private async Task SyncNowAsync()
    {
        try
        {
            var sent = await PosSyncEngine.ProcessDueAsync();
            var pulled = await PosSyncEngine.PullMasterAsync();
            var text = Tf("PosSync.Synced", sent);
            if (pulled is { } counts)
                text += Environment.NewLine + Tf("PosSync.Pulled", counts.Items, counts.Customers);
            MessageBox.Show(this, text, Title,
                MessageBoxButton.OK, MessageBoxImage.Information);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosSyncWin.SyncNowAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task ReportAsync()
    {
        try
        {
            var json = await PosSyncEngine.GetConsolidatedReportJsonAsync();
            if (json is null)
            {
                MessageBox.Show(this, T("PosSync.NoReceiver"), Title,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            using var document = System.Text.Json.JsonDocument.Parse(json);
            var lines = new System.Collections.Generic.List<string>();
            if (document.RootElement.TryGetProperty("rows", out var rows))
                foreach (var row in rows.EnumerateArray())
                    lines.Add(string.Create(CultureInfo.InvariantCulture,
                        $"{Text(row, "docDate")}  {Text(row, "branch")}  {Text(row, "eventKind")}  x{Number(row, "documents")}  {Number(row, "grandTotal")}"));
            MessageBox.Show(this,
                lines.Count == 0 ? T("PosSync.NoReceiver") : string.Join(Environment.NewLine, lines),
                T("PosSync.Report"), MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosSyncWin.ReportAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static string Text(System.Text.Json.JsonElement row, string name) =>
        row.TryGetProperty(name, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static string Number(System.Text.Json.JsonElement row, string name) =>
        row.TryGetProperty(name, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.Number
            ? value.GetRawText()
            : "0";

    private async Task RetryAsync()
    {
        try
        {
            if (_service is null)
                throw new InvalidOperationException(T("PosSync.ServiceUnavailable"));
            if (_grid.SelectedItem is not OutboundMessageRow row)
                throw new InvalidOperationException(T("PosSync.SelectFailed"));
            if (row.Status != "FAILED")
                throw new InvalidOperationException(T("PosSync.SelectFailed"));
            await _service.RetryOutboundMessageAsync(row.Id);
            MessageBox.Show(this, T("PosSync.Requeued"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosSyncWin.RetryAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
