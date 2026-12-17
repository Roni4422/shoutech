using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.App.Reporting.Invoices;
using ShouTech.App.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;

namespace ShouTech.App.Views;

/// <summary>
/// Compact POS receipt lookup. It is intentionally limited to POS sales
/// created today or yesterday and exposes view, print, and close only.
/// </summary>
public sealed class PosInvoiceLookupWin : BaseWin
{
    private sealed record SaleRow(
        long DocId,
        string DocNo,
        string Kind,
        string CreatedAt,
        string Customer,
        decimal Total,
        string Status);

    private readonly TextBox _search = new() { MinWidth = 240, Height = 28 };
    private readonly DataGrid _grid = new();
    private readonly TextBlock _status = new();
    private readonly Button _open = new();
    private readonly Button _print = new();
    private readonly Button _close = new();
    private List<SaleRow> _rows = new();
    private bool _canEdit;
    private bool _canPrint;

    public PosInvoiceLookupWin()
    {
        Title = L("PosLookup.Title", "POS sales invoices");
        Width = 650;
        Height = 440;
        MinWidth = 540;
        MinHeight = 340;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        BuildUi();
        Loaded += OnLoaded;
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
        _search.TextChanged += (_, _) => RefreshRows();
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

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.HasDoc(PermCat.Documents.PosView, PermCat.Pos.ReportsView))
        {
            AppHost.Errors.Report(ErrorCodes.PermissionDenied, null, "PosInvoiceLookupWin.OnLoaded");
            MessageBox.Show(this, T("Permissions.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
            return;
        }
        _canEdit = AppHost.Permissions.HasDoc(PermCat.Documents.PosUpdate, PermCat.Pos.InvoiceCreate);
        _canPrint = AppHost.Permissions.HasDoc(PermCat.Documents.PosPrint, PermCat.Pos.ReportsView);
        _print.IsEnabled = _canPrint;
        RefreshRows();
        _search.Focus();
    }

    protected override void ApplyLocalizedText()
    {
        Title = L("PosLookup.Title", "POS sales invoices");
        _open.Content = L("Common.Open", "Open");
        _print.Content = L("Invoice.Print", "Print");
        _close.Content = L("Common.Close", "Close");
    }

    private void RefreshRows()
    {
        try
        {
            var company = AppState.CurrentCompanyCode ?? string.Empty;
            if (string.IsNullOrWhiteSpace(company))
            {
                _rows.Clear();
                _grid.ItemsSource = null;
                _status.Text = T("POS.ServiceUnavailable");
                return;
            }

            using var connection = OpenConnection();
            var companyGuid = ResolveCompanyGuid(connection);
            using var command = connection.CreateCommand();
            var isPostgreSql = DatabaseRuntime.IsPostgreSql();
            var dateFilter = isPostgreSql
                ? "CAST(d.doc_date AS DATE) BETWEEN CAST(@from AS DATE) AND CAST(@to AS DATE)"
                : "date(d.doc_date) BETWEEN date(@from) AND date(@to)";
            var notDeleted = isPostgreSql ? "d.is_deleted = FALSE" : "d.is_deleted = 0";
            command.CommandText = $"""
                SELECT d.doc_id, d.doc_no, d.doc_kind, d.created_at,
                       COALESCE(d.party_name, ''), d.grand_total, d.status
                FROM sales_documents d
                WHERE (d.company_id = @company OR d.company_id = @guid)
                  AND d.pos_session_id IS NOT NULL
                  AND {notDeleted}
                  AND d.doc_kind = 'POS'
                  AND {dateFilter}
                  AND (@search = '' OR LOWER(d.doc_no) LIKE LOWER(@pattern))
                ORDER BY d.created_at DESC, d.doc_id DESC;
                """;
            Add(command, "@company", company);
            Add(command, "@guid", companyGuid);
            Add(command, "@from", DateTime.Today.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            Add(command, "@to", DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            var search = _search.Text.Trim();
            Add(command, "@search", search);
            Add(command, "@pattern", $"%{search}%");

            var rows = new List<SaleRow>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                rows.Add(new SaleRow(
                    Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                    Convert.ToString(reader.GetValue(1), CultureInfo.CurrentCulture) ?? string.Empty,
                    Convert.ToString(reader.GetValue(2), CultureInfo.CurrentCulture) ?? string.Empty,
                    Convert.ToDateTime(reader.GetValue(3), CultureInfo.CurrentCulture).ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture),
                    Convert.ToString(reader.GetValue(4), CultureInfo.CurrentCulture) ?? string.Empty,
                    Convert.ToDecimal(reader.GetValue(5), CultureInfo.InvariantCulture),
                    Convert.ToString(reader.GetValue(6), CultureInfo.CurrentCulture) ?? string.Empty));
            }

            _rows = rows;
            _grid.ItemsSource = null;
            _grid.ItemsSource = _rows;
            if (_rows.Count > 0)
                _grid.SelectedIndex = 0;
            _status.Text = _rows.Count.ToString(CultureInfo.CurrentCulture);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosInvoiceLookupWin.RefreshRows");
            _status.Text = ex.Message;
        }
    }

    private void OpenSelected()
    {
        if (_grid.SelectedItem is not SaleRow row)
        {
            _status.Text = L("PosLookup.SelectInvoice", "Select an invoice first.");
            return;
        }

        try
        {
            var isDraft = string.Equals(row.Status, "Draft", StringComparison.OrdinalIgnoreCase);
            var canEditThisDocument = _canEdit && isDraft;
            var viewer = new InvoiceWin(
                row.DocId,
                InvDocKind.PosSale,
                readOnly: !canEditThisDocument,
                allowDelete: false)
            {
                Owner = this
            };
            if (_canEdit && !isDraft)
                _status.Text = L("PosLookup.PostedReadOnly", "Posted POS invoices are protected. Use the authorized correction or reversal workflow.");
            viewer.ShowDialog();
            RefreshRows();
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
            var document = InvRepo.Load(row.DocId, InvDocKind.PosSale)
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

    private static void Add(DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }

    private void StyleAction(Button button, string key, string fallback)
    {
        button.Content = L(key, fallback);
        button.MinWidth = ShouTech.App.Services.VisuId.ButtonMinWidth;
        button.MinHeight = 28;
        button.Margin = new Thickness(4, 0, 0, 0);
        button.Padding = new Thickness(10, 4, 10, 4);
    }

    private string L(string key, string fallback)
    {
        var value = T(key);
        return string.IsNullOrWhiteSpace(value) || string.Equals(value, key, StringComparison.Ordinal)
            ? fallback
            : value;
    }
}
