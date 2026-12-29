using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.App.Reporting.Invoices;
using ShouTech.App.Services;
using ShouTech.App.ViewModels;
using ShouTech.Domain;
using ShouTech.Domain.Entities;

namespace ShouTech.App.Views;

/// <summary>
/// Company-wide POS invoice history, including session-less sales
/// and terminals configured to post SAL documents.
/// </summary>
public sealed class PosInvoiceLookupWin : BaseWin, IDisposable
{
    private sealed record SaleRow(
        long DocId,
        string DocNo,
        string Kind,
        string CreatedAt,
        string Customer,
        decimal Total,
        string Status,
        object CreatedAtSortKey);

    private readonly TextBox _search = new() { MinWidth = 240, Height = 28 };
    private readonly DataGrid _grid = new();
    private readonly TextBlock _status = new();
    private readonly Button _open = new();
    private readonly Button _print = new();
    private readonly Button _close = new();
    private readonly Button _more = new();
    private List<SaleRow> _rows = new();
    private CancellationTokenSource? _refreshCts;
    private object? _cursorCreatedAt;
    private long _cursorDocId;
    private bool _hasMore;
    private const int PageSize = 100;
    private bool _canEdit;
    private bool _canPrint;
    private bool _managerContext;
    private bool _disposed;
    private readonly MWin? _mainWindow;

    public PosInvoiceLookupWin(MWin? mainWindow = null)
    {
        _mainWindow = mainWindow;
        Title = L("PosLookup.Title", "POS sales invoices");
        Width = 650;
        Height = 440;
        MinWidth = 540;
        MinHeight = 340;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        BuildUi();
        Loaded += OnLoaded;
        Closed += (_, _) => Dispose();
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(8) };
        var statusBar = F2Ui.StatusBar(_status);
        DockPanel.SetDock(statusBar, Dock.Bottom);
        root.Children.Add(statusBar);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        FlowAlign.End(actions);
        StyleAction(_open, "Common.Open", "Open");
        StyleAction(_print, "Invoice.Print", "Print");
        StyleAction(_close, "Common.Close", "Close");
        _open.Click += (_, _) => OpenSelected();
        _print.Click += async (_, _) => await PrintSelectedAsync();
        _close.Click += (_, _) => Close();
        actions.Children.Add(_open);
        actions.Children.Add(_print);
        actions.Children.Add(_close);
        DockPanel.SetDock(actions, Dock.Bottom);
        root.Children.Add(actions);

        var content = new DockPanel();
        var searchRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        var label = new TextBlock
        {
            Text = L("PosLookup.InvoiceNumber", "Invoice number"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        searchRow.Children.Add(label);
        searchRow.Children.Add(_search);
        _search.ToolTip = L("PosLookup.SearchTip", "Search POS invoices by invoice number");
        _search.TextChanged += (_, _) => ScheduleRefreshRows();
        StyleAction(_more, "Common.LoadMore", "Load more");
        _more.Click += async (_, _) => await RefreshRowsAsync(reset: false);
        _more.IsEnabled = false;
        searchRow.Children.Add(_more);
        DockPanel.SetDock(searchRow, Dock.Top);
        content.Children.Add(searchRow);

        F2Ui.ConfigureGrid(_grid);
        _grid.IsReadOnly = true;
        _grid.SelectionMode = DataGridSelectionMode.Single;
        _grid.SelectionUnit = DataGridSelectionUnit.FullRow;
        _grid.Columns.Add(new DataGridTextColumn
        {
            Header = L("Invoice.DocNo", "Invoice number"),
            Binding = new System.Windows.Data.Binding(nameof(SaleRow.DocNo)),
            Width = new DataGridLength(1.2, DataGridLengthUnitType.Star),
            IsReadOnly = true
        });
        _grid.Columns.Add(new DataGridTextColumn
        {
            Header = L("Invoice.Date", "Date"),
            Binding = new System.Windows.Data.Binding(nameof(SaleRow.CreatedAt)),
            Width = new DataGridLength(1.1, DataGridLengthUnitType.Star),
            IsReadOnly = true
        });
        _grid.Columns.Add(new DataGridTextColumn
        {
            Header = L("Invoice.CustomerName", "Customer"),
            Binding = new System.Windows.Data.Binding(nameof(SaleRow.Customer)),
            Width = new DataGridLength(1.4, DataGridLengthUnitType.Star),
            IsReadOnly = true
        });
        _grid.Columns.Add(new DataGridTextColumn
        {
            Header = L("Invoice.Total", "Total"),
            Binding = new System.Windows.Data.Binding(nameof(SaleRow.Total)) { StringFormat = "N2" },
            Width = new DataGridLength(95),
            IsReadOnly = true
        });
        _grid.MouseDoubleClick += (_, _) => OpenSelected();
        content.Children.Add(_grid);
        root.Children.Add(content);
        Content = root;
        ApplyLocalizedText();
    }

    private async void OnLoaded(object? sender, RoutedEventArgs e)
    {
        // Historical POS editing is a main-shell management action,
        // not a cashier permission. A POS opened from login alone must
        // remain a review/reprint surface even if it has other POS grants.
        // Prefer the shell explicitly supplied by POS. If the lookup
        // was opened through another entry point, resolve the active
        // visible shell rather than silently downgrading an administrator
        // session to cashier mode.
        var mainWindow = _mainWindow is { IsLoaded: true, IsVisible: true }
            ? _mainWindow
            : global::System.Windows.Application.Current?.Windows.OfType<MWin>()
                .Where(window => window.IsLoaded && window.IsVisible)
                .OrderByDescending(window => window.IsActive)
                .FirstOrDefault();
        _managerContext = mainWindow is { IsLoaded: true, IsVisible: true } &&
            (mainWindow.DataContext is MainShVM mainViewModel
                ? mainViewModel.IsAdministratorUser
                : UsrSession.IsAdministrator);
        if (!AppHost.Permissions.HasDoc(PermCat.Documents.PosView, PermCat.Pos.ReportsView))
        {
            AppHost.Errors.Report(ErrorCodes.PermissionDenied, null, "PosInvoiceLookupWin.OnLoaded");
            MessageBox.Show(this, T("Permissions.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
            return;
        }
        // Editing historical POS documents is exposed only from the
        // authenticated manager shell, and still requires the explicit
        // POS update grant. Per-user denies remain authoritative.
        _canEdit = _managerContext && AppHost.Permissions.Has(PermCat.Documents.PosUpdate);
        _canPrint = AppHost.Permissions.HasDoc(PermCat.Documents.PosPrint, PermCat.Pos.ReportsView);
        _print.IsEnabled = _canPrint;
        await RefreshRowsAsync();
        _search.Focus();
    }

    protected override void ApplyLocalizedText()
    {
        Title = L("PosLookup.Title", "POS sales invoices");
        _open.Content = L("Common.Open", "Open");
        _print.Content = L("Invoice.Print", "Print");
        _close.Content = L("Common.Close", "Close");
    }

    private void ScheduleRefreshRows()
        => _ = RefreshRowsAsync(reset: true, debounce: true);

    private async Task RefreshRowsAsync(bool reset = true, bool debounce = false)
    {
        _refreshCts?.Cancel();
        var cts = _refreshCts = new CancellationTokenSource();
        var token = cts.Token;

        if (reset)
        {
            _cursorCreatedAt = null;
            _cursorDocId = 0;
            _hasMore = false;
            _rows = new List<SaleRow>();
            _grid.ItemsSource = _rows;
        }

        _more.IsEnabled = false;
        try
        {
            if (debounce)
                await Task.Delay(220, token);

            var company = AppState.CurrentCompanyCode ?? string.Empty;
            if (string.IsNullOrWhiteSpace(company))
            {
                _rows.Clear();
                _grid.ItemsSource = null;
                _status.Text = T("POS.ServiceUnavailable");
                return;
            }

            var connectionString = DatabaseRuntime.GetConnectionString();
            if (string.IsNullOrWhiteSpace(connectionString))
                throw new InvalidOperationException("The active company database connection is not configured.");

            await using var connection = CreateConnection(connectionString);
            await connection.OpenAsync(token);
            var companyGuid = await ResolveCompanyGuidAsync(connection, token);
            await using var command = connection.CreateCommand();
            var isPostgreSql = DatabaseRuntime.IsPostgreSql();
            var notDeleted = isPostgreSql ? "d.is_deleted = FALSE" : "d.is_deleted = 0";
            var tenderNotDeleted = isPostgreSql ? "pt.is_deleted = FALSE" : "pt.is_deleted = 0";
            var searchOperator = isPostgreSql ? "ILIKE" : "LIKE";
            var cursorFilter = _cursorCreatedAt is null
                ? string.Empty
                : "AND (d.created_at < @cursorCreatedAt OR (d.created_at = @cursorCreatedAt AND d.doc_id < @cursorDocId))";
            command.CommandText = $"""
                WITH company_documents AS (
                    SELECT d.doc_id, d.doc_no, d.doc_kind, d.created_at,
                           COALESCE(d.party_name, '') AS party_name, d.grand_total, d.status
                    FROM sales_documents d
                    WHERE d.company_id = @company
                      AND (
                          d.pos_session_id IS NOT NULL
                          OR EXISTS (
                              SELECT 1
                              FROM pos_sale_tenders pt
                              WHERE pt.company_id = d.company_id
                                AND pt.doc_id = d.doc_id
                                AND pt.doc_kind = d.doc_kind
                                AND {tenderNotDeleted}
                          )
                      )
                      AND {notDeleted}
                      AND d.doc_kind IN ('POS', 'SAL')
                      AND (@search = '' OR d.doc_no {searchOperator} @pattern
                           OR COALESCE(d.party_name, '') {searchOperator} @pattern)
                      {cursorFilter}
                    ORDER BY d.created_at DESC, d.doc_id DESC
                    LIMIT @take
                ),
                guid_documents AS (
                    SELECT d.doc_id, d.doc_no, d.doc_kind, d.created_at,
                           COALESCE(d.party_name, '') AS party_name, d.grand_total, d.status
                    FROM sales_documents d
                    WHERE d.company_id = @guid
                      AND @guid <> @company
                      AND (
                          d.pos_session_id IS NOT NULL
                          OR EXISTS (
                              SELECT 1
                              FROM pos_sale_tenders pt
                              WHERE pt.company_id = d.company_id
                                AND pt.doc_id = d.doc_id
                                AND pt.doc_kind = d.doc_kind
                                AND {tenderNotDeleted}
                          )
                      )
                      AND {notDeleted}
                      AND d.doc_kind IN ('POS', 'SAL')
                      AND (@search = '' OR d.doc_no {searchOperator} @pattern
                           OR COALESCE(d.party_name, '') {searchOperator} @pattern)
                      {cursorFilter}
                    ORDER BY d.created_at DESC, d.doc_id DESC
                    LIMIT @take
                )
                SELECT * FROM company_documents
                UNION ALL
                SELECT * FROM guid_documents
                ORDER BY created_at DESC, doc_id DESC
                LIMIT @take;
                """;
            Add(command, "@company", company);
            Add(command, "@guid", companyGuid);
            var search = _search.Text.Trim();
            Add(command, "@search", search);
            Add(command, "@pattern", $"{search}%");
            Add(command, "@take", PageSize + 1);
            if (_cursorCreatedAt is not null)
            {
                Add(command, "@cursorCreatedAt", _cursorCreatedAt);
                Add(command, "@cursorDocId", _cursorDocId);
            }

            var page = new List<SaleRow>(PageSize + 1);
            await using var reader = await command.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
            {
                var createdAtValue = reader.GetValue(3);
                page.Add(new SaleRow(
                    Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                    Convert.ToString(reader.GetValue(1), CultureInfo.CurrentCulture) ?? string.Empty,
                    Convert.ToString(reader.GetValue(2), CultureInfo.CurrentCulture) ?? string.Empty,
                    Convert.ToDateTime(createdAtValue, CultureInfo.CurrentCulture).ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture),
                    Convert.ToString(reader.GetValue(4), CultureInfo.CurrentCulture) ?? string.Empty,
                    Convert.ToDecimal(reader.GetValue(5), CultureInfo.InvariantCulture),
                    Convert.ToString(reader.GetValue(6), CultureInfo.CurrentCulture) ?? string.Empty,
                    createdAtValue));
            }

            token.ThrowIfCancellationRequested();
            _hasMore = page.Count > PageSize;
            if (_hasMore)
                page.RemoveAt(page.Count - 1);

            if (page.Count > 0)
            {
                var last = page[^1];
                _cursorCreatedAt = last.CreatedAtSortKey;
                _cursorDocId = last.DocId;
            }

            _rows.AddRange(page);
            _grid.ItemsSource = null;
            _grid.ItemsSource = _rows;
            if (_rows.Count > 0 && _grid.SelectedIndex < 0)
                _grid.SelectedIndex = 0;

            _more.IsEnabled = _hasMore;
            _status.Text = _hasMore
                ? $"{_rows.Count.ToString(CultureInfo.CurrentCulture)} · {L("PosLookup.MoreAvailable", "More results available")}"
                : _rows.Count.ToString(CultureInfo.CurrentCulture);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosInvoiceLookupWin.RefreshRowsAsync");
                _status.Text = ex.Message;
            }
        }
        finally
        {
            if (ReferenceEquals(_refreshCts, cts))
            {
                if (!_disposed)
                    _more.IsEnabled = _hasMore;
                _refreshCts = null;
            }
            cts.Dispose();
        }
    }


    private async void OpenSelected()
    {
        if (_grid.SelectedItem is not SaleRow row)
        {
            _status.Text = L("PosLookup.SelectInvoice", "Select an invoice first.");
            return;
        }

        try
        {
            var isDraft = string.Equals(row.Status, "Draft", StringComparison.OrdinalIgnoreCase);
            var kind = string.Equals(row.Kind, "SAL", StringComparison.OrdinalIgnoreCase)
                ? InvDocKind.SalesInvoice
                : InvDocKind.PosSale;
            var viewer = new InvoiceWin(
                row.DocId,
                kind,
                // A manager opens the document under the main shell's
                // rights. Drafts are editable; posted documents remain
                // ledger-locked but retain their authorized reversal action.
                readOnly: !_canEdit,
                allowDelete: false,
                posOrigin: true)
            {
                Owner = this
            };

            var managerUserId = _managerContext ? CurrentUserId : string.Empty;
            var auditDetails =
                $"Action=OpenHistoricalInvoice; DocId={row.DocId}; DocNo={row.DocNo}; DocKind={row.Kind}; Status={row.Status}; " +
                $"ManagerContext={_managerContext}; ManagerUserId={managerUserId}; CanEditDraft={_canEdit}; CanPrint={_canPrint}";
            SecurityAuditLog.Write(
                CurrentCompanyCode,
                null,
                CurrentUserId,
                SecurityAuditLog.PosActivityInvoiceLookupOpened,
                auditDetails);
            if (_canEdit && !isDraft)
                _status.Text = L("PosLookup.PostedReadOnly", "Posted POS invoices are protected. Use the authorized correction or reversal workflow.");
            viewer.ShowDialog();
            await RefreshRowsAsync();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosInvoiceLookupWin.OpenSelected");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async System.Threading.Tasks.Task PrintSelectedAsync()
    {
        if (!_canPrint)
        {
            _status.Text = T("Permissions.PermissionDenied");
            return;
        }
        if (_grid.SelectedItem is not SaleRow row)
        {
            _status.Text = L("PosLookup.SelectInvoice", "Select an invoice first.");
            return;
        }

        try
        {
            var kind = string.Equals(row.Kind, "SAL", StringComparison.OrdinalIgnoreCase)
                ? InvDocKind.SalesInvoice
                : InvDocKind.PosSale;
            var document = InvRepo.Load(row.DocId, kind)
                ?? throw new InvalidOperationException(row.DocNo);
            var tenders = LoadTenders(row);
            var change = tenders.Sum(tender => tender.ChangeAmount);
            var settings = AppHost.Pos is null
                ? null
                : await AppHost.Pos.GetSettingsAsync(CurrentCompanyCode);
            InvPrn.PrintPosReceipt(document, tenders, change, CurrentCompanyDisplay, null, CurrentUserDisplay, settings);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosInvoiceLookupWin.PrintSelectedAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static List<PosTender> LoadTenders(SaleRow row)
    {
        using var connection = OpenConnection();
        var companyGuid = ResolveCompanyGuid(connection);
        using var command = connection.CreateCommand();
        var notDeleted = DatabaseRuntime.IsPostgreSql() ? "is_deleted = FALSE" : "is_deleted = 0";
        command.CommandText = $"""
            SELECT tender_type, amount, tendered_amount, change_amount, card_ref,
                   payment_method_code, commission_amount, points_amount
            FROM pos_sale_tenders
            WHERE (company_id = @company OR company_id = @guid) AND doc_id = @doc AND doc_kind = @kind
              AND {notDeleted}
            ORDER BY created_at;
            """;
        Add(command, "@company", AppState.CurrentCompanyCode ?? string.Empty);
        Add(command, "@guid", companyGuid);
        Add(command, "@doc", row.DocId);
        Add(command, "@kind", row.Kind);

        var result = new List<PosTender>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new PosTender
            {
                DocId = row.DocId,
                DocNo = row.DocNo,
                DocKind = row.Kind,
                TenderType = Convert.ToString(reader.GetValue(0), CultureInfo.CurrentCulture) ?? string.Empty,
                Amount = Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture),
                TenderedAmount = reader.IsDBNull(2) ? null : Convert.ToDecimal(reader.GetValue(2), CultureInfo.InvariantCulture),
                ChangeAmount = Convert.ToDecimal(reader.GetValue(3), CultureInfo.InvariantCulture),
                CardRef = reader.IsDBNull(4) ? null : Convert.ToString(reader.GetValue(4), CultureInfo.CurrentCulture),
                PaymentMethodCode = reader.IsDBNull(5) ? null : Convert.ToString(reader.GetValue(5), CultureInfo.CurrentCulture),
                CommissionAmount = reader.IsDBNull(6) ? 0m : Convert.ToDecimal(reader.GetValue(6), CultureInfo.InvariantCulture),
                PointsAmount = reader.IsDBNull(7) ? 0m : Convert.ToDecimal(reader.GetValue(7), CultureInfo.InvariantCulture)
            });
        }
        return result;
    }

    private static async Task<string> ResolveCompanyGuidAsync(DbConnection connection, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT company_id FROM companies WHERE company_code = @company;";
        Add(command, "@company", AppState.CurrentCompanyCode ?? string.Empty);
        var value = await command.ExecuteScalarAsync(ct);
        return value is null or DBNull
            ? AppState.CurrentCompanyCode ?? string.Empty
            : Convert.ToString(value, CultureInfo.InvariantCulture) ?? AppState.CurrentCompanyCode ?? string.Empty;
    }

    private static string ResolveCompanyGuid(DbConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT company_id FROM companies WHERE company_code = @company;";
        Add(command, "@company", AppState.CurrentCompanyCode ?? string.Empty);
        var value = command.ExecuteScalar();
        return value is null or DBNull
            ? AppState.CurrentCompanyCode ?? string.Empty
            : Convert.ToString(value, CultureInfo.InvariantCulture) ?? AppState.CurrentCompanyCode ?? string.Empty;
    }

    private static DbConnection CreateConnection(string connectionString)
        => DatabaseRuntime.IsPostgreSql()
            ? new NpgsqlConnection(connectionString)
            : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(connectionString));

    private static DbConnection OpenConnection()
    {
        var connectionString = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("The active company database connection is not configured.");
        DbConnection connection = DatabaseRuntime.IsPostgreSql()
            ? new NpgsqlConnection(connectionString)
            : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(connectionString));
        connection.Open();
        return connection;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _refreshCts?.Cancel();
    }

    private static void Add(DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }

    private static void StyleAction(Button button, string key, string fallback)
    {
        button.Content = L(key, fallback);
        button.MinWidth = ShouTech.App.Services.VisuId.ButtonMinWidth;
        button.MinHeight = 28;
        button.Margin = new Thickness(4, 0, 0, 0);
        button.Padding = new Thickness(10, 4, 10, 4);
    }

    private static string L(string key, string fallback)
    {
        var value = T(key);
        return string.IsNullOrWhiteSpace(value) || string.Equals(value, key, StringComparison.Ordinal)
            ? fallback
            : value;
    }
}
