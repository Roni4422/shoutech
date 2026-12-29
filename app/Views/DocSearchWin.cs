using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using ShouTech.App.Reporting.Invoices;
using ShouTech.App.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Domain.Interfaces;

namespace ShouTech.App.Views;

/// <summary>
/// Commercial document search (RS-5/RS-6): one window serves invoice,
/// quotation and order searches from the ribbon. Filters by kind, status,
/// free text and date range over sales_documents / purchase_documents;
/// Open loads THE selected document into its owning window — the row's
/// database id flows through (InvoiceWin(docId, kind) for
/// invoices/quotations, OrdWin.LoadOrderAsync for orders); Step 9 closed
/// the sweep defect (ORD-07 / I-8) where Open built a blank new
/// InvoiceWin and discarded the id. Quotations can be marked Lost and
/// converted to a sales order here (real writes through OrderService).
/// </summary>
public sealed class DocSearchWin : BaseWin, IWindowMode, IInfoContextProvider
{
    protected override string? ScheduleTintName => "Denim";
    public enum DocSearchMode
    {
        Invoices,
        Quotations,
        Orders
    }

    private readonly DocSearchMode _mode;

    /// <summary>The search mode this window was opened with (Step 11
    /// router identity: Invoices / Quotations / Orders).</summary>
    public DocSearchMode Mode => _mode;
    public string ModeKey => _mode.ToString();

    private readonly ComboBox _cmbStatus = new();
    private readonly TextBox _txtSearch = new();
    private readonly DatePicker _dtFrom = new();
    private readonly DatePicker _dtTo = new();
    private readonly Button _btnSearch = new();
    private readonly Button _btnOpen = new();
    private readonly Button _btnSetLost = new();
    private readonly Button _btnConvertOrder = new();
    private readonly Button _btnReverse = new();
    private readonly Button _btnEvents = new();
    private readonly Button _btnClose = new();
    private readonly DataGrid _grid = new();
    private readonly DataGrid _eventsGrid = new();
    private Grid? _bodyLayout;
    private readonly ObservableCollection<ShouTech.Infrastructure.DocEventRow> _events = new();
    private readonly TextBlock _lblStatus = new();
    private ObservableCollection<DocRow> _rows = new();
    private CancellationTokenSource? _searchCts;
    private bool _groupInvoicesByType;
    private Guid _companyId;

    public DocSearchWin(DocSearchMode mode = DocSearchMode.Orders)
    {
        _mode = mode;
        Width = 900;
        Height = 540;
        MinWidth = 660;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        BuildUi();
        ApplyLocalizedText();
        Loaded += OnLoaded;
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(10) };

        var toolbar = new WrapPanel();
        FlowAlign.End(toolbar);
        StyleButton(_btnSearch, "Common.Search");
        StyleButton(_btnOpen, "DocSearch.Open");
        StyleButton(_btnSetLost, "DocSearch.SetLost");
        StyleButton(_btnConvertOrder, "DocSearch.ConvertToOrder");
        StyleButton(_btnReverse, "DocSearch.Reverse");
        StyleButton(_btnEvents, "DocSearch.Events");
        StyleButton(_btnClose, "Common.Close");
        _btnSearch.Click += async (_, _) =>
        {
            if (_searchCts is { } activeSearch)
            {
                activeSearch.Cancel();
                return;
            }
            await SearchAsync();
        };
        _btnOpen.Click += (_, _) => OpenSelected();
        _btnSetLost.Click += async (_, _) => await SetLostAsync();
        _btnConvertOrder.Click += async (_, _) => await ConvertToOrderAsync();
        _btnReverse.Click += async (_, _) => await ReverseAsync();
        _btnEvents.Click += async (_, _) => await ShowEventsAsync();
        _btnClose.Click += (_, _) => Close();
        foreach (var b in new[] { _btnSearch, _btnOpen, _btnSetLost, _btnConvertOrder, _btnReverse, _btnEvents, _btnClose })
            toolbar.Children.Add(b);
        _btnSetLost.Visibility = _mode == DocSearchMode.Quotations ? Visibility.Visible : Visibility.Collapsed;
        _btnConvertOrder.Visibility = _mode == DocSearchMode.Quotations ? Visibility.Visible : Visibility.Collapsed;
        _btnReverse.Visibility = _mode == DocSearchMode.Invoices ? Visibility.Visible : Visibility.Collapsed;

        var actionBar = new Border
        {
            Child = toolbar,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 8, 0, 0),
            Margin = new Thickness(0, 8, 0, 0)
        };
        actionBar.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        DockPanel.SetDock(actionBar, Dock.Bottom);

        var footer = new Border
        {
            Margin = new Thickness(0, 8, 0, 0),
            Padding = new Thickness(8, 6, 8, 6),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6)
        };
        footer.SetResourceReference(Border.BackgroundProperty, "SurfaceSecondaryBrush");
        footer.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        footer.Child = _lblStatus;
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(actionBar);

        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0) });
        _bodyLayout = body;

        // Filter bar = one shared column grid (4 pairs), side labels,
        // equal quarters aligned to one grid (Phenix rule).
        var filters = CreateFormGrid(4);
        filters.Margin = new Thickness(0, 0, 0, 8);
        _cmbStatus.ItemsSource = new[] { "", CommercialDocumentStatus.Draft, CommercialDocumentStatus.Posted, CommercialDocumentStatus.Closed, CommercialDocumentStatus.Cancelled, CommercialDocumentStatus.Lost, CommercialDocumentStatus.Expired };
        _cmbStatus.SelectedIndex = 0;
        AddFormField(filters, 0, 0, "DocSearch.Status", _cmbStatus);
        AddFormField(filters, 0, 1, "DocSearch.Search", _txtSearch);
        AddFormField(filters, 0, 2, "DocSearch.From", _dtFrom);
        AddFormField(filters, 0, 3, "DocSearch.To", _dtTo);
        Grid.SetRow(filters, 0);
        body.Children.Add(filters);

        _grid.AutoGenerateColumns = false;
        _grid.SelectionChanged += (_, _) => PublishInfoSelection();
        _grid.CanUserAddRows = false;
        _grid.IsReadOnly = true;
        _grid.AlternationCount = 2;
        _grid.SetResourceReference(StyleProperty, "VisuDataGridStyle");
        _grid.SetResourceReference(DataGrid.ColumnHeaderStyleProperty, "VisuDataGridHeaderStyle");
        _grid.SetResourceReference(DataGrid.RowStyleProperty, "VisuDataGridRowStyle");
        _grid.SetResourceReference(DataGrid.CellStyleProperty, "VisuDataGridCellStyle");
        _grid.SetResourceReference(DataGrid.RowBackgroundProperty, "TableSurfaceBrush");
        _grid.SetResourceReference(DataGrid.AlternatingRowBackgroundProperty, "TableAlternateRowBrush");
        // Company file option: group invoices in the list by type.
        _groupInvoicesByType = CoOptSvc.Load().GroupInvoicesByType;
        BindRows();
        _grid.Columns.Add(TextCol(nameof(DocRow.DocNo), 110));
        _grid.Columns.Add(TextCol(nameof(DocRow.KindText), 90));
        _grid.Columns.Add(TextCol(nameof(DocRow.DateText), 95));
        _grid.Columns.Add(TextCol(nameof(DocRow.PartyText), 240));
        _grid.Columns.Add(TextCol(nameof(DocRow.TotalText), 110));
        _grid.Columns.Add(TextCol(nameof(DocRow.StatusText), 100));
        _grid.Columns.Add(TextCol(nameof(DocRow.DeliveryText), 110));
        _grid.MouseDoubleClick += (_, _) => OpenSelected();
        Grid.SetRow(_grid, 1);
        body.Children.Add(_grid);

        // W8: unified document events (sau_document_events, migration
        // 103) for the selected document — a read-only history strip
        // under the results grid, filled on demand by the Events button.
        _eventsGrid.AutoGenerateColumns = false;
        _eventsGrid.CanUserAddRows = false;
        _eventsGrid.IsReadOnly = true;
        _eventsGrid.AlternationCount = 2;
        _eventsGrid.MinHeight = 70;
        _eventsGrid.Margin = new Thickness(0, 8, 0, 0);
        _eventsGrid.Visibility = Visibility.Collapsed;
        _eventsGrid.SetResourceReference(StyleProperty, "VisuDataGridStyle");
        _eventsGrid.SetResourceReference(DataGrid.ColumnHeaderStyleProperty, "VisuDataGridHeaderStyle");
        _eventsGrid.SetResourceReference(DataGrid.RowStyleProperty, "VisuDataGridRowStyle");
        _eventsGrid.SetResourceReference(DataGrid.CellStyleProperty, "VisuDataGridCellStyle");
        _eventsGrid.SetResourceReference(DataGrid.RowBackgroundProperty, "TableSurfaceBrush");
        _eventsGrid.SetResourceReference(DataGrid.AlternatingRowBackgroundProperty, "TableAlternateRowBrush");
        _eventsGrid.ItemsSource = _events;
        _eventsGrid.Columns.Add(TextCol(nameof(ShouTech.Infrastructure.DocEventRow.CreatedAt), 150));
        _eventsGrid.Columns.Add(TextCol(nameof(ShouTech.Infrastructure.DocEventRow.EventType), 110));
        _eventsGrid.Columns.Add(TextCol(nameof(ShouTech.Infrastructure.DocEventRow.Actor), 120));
        _eventsGrid.Columns.Add(TextCol(nameof(ShouTech.Infrastructure.DocEventRow.Details), 420));
        Grid.SetRow(_eventsGrid, 2);
        body.Children.Add(_eventsGrid);

        root.Children.Add(body);
        Content = root;
    }

    /// <summary>Loads the selected document's unified event history
    /// (W8) into the events strip. Company keys: the document Guid key
    /// (chain/native events) and the company code (denial rows written
    /// before a document context existed) — the reader matches either.</summary>
    private async Task ShowEventsAsync()
    {
        if (_grid.SelectedItem is not DocRow row) return;
        try
        {
            var cs = DatabaseRuntime.GetConnectionString();
            if (string.IsNullOrWhiteSpace(cs))
            {
                _lblStatus.Text = T("OrderDoc.ServiceUnavailable");
                return;
            }
            var events = await ShouTech.Infrastructure.DocEvents.GetForDocumentAsync(
                DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite", cs,
                new[] { _companyId.ToString("D"), CurrentCompanyCode },
                row.Side == CommercialDocSide.Sales ? "SALES" : "PURCHASE",
                row.DocKind, row.DocId);
            _events.Clear();
            foreach (var ev in events)
                _events.Add(ev);
            _eventsGrid.Visibility = Visibility.Visible;
            if (_bodyLayout is { RowDefinitions.Count: > 2 })
            {
                _bodyLayout.RowDefinitions[1].Height = new GridLength(3, GridUnitType.Star);
                _bodyLayout.RowDefinitions[2].Height = new GridLength(1, GridUnitType.Star);
            }
            _lblStatus.Text = $"{T("DocSearch.Events")}: {_events.Count}";
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "DocSearchWin.ShowEvents");
            _lblStatus.Text = ex.Message;
        }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (AppHost.JournalStore is not null)
        {
            try
            {
                _companyId = await AppHost.JournalStore.ResolveCompanyIdAsync(CurrentCompanyCode);
            }
            catch (Exception ex)
            {
                // Step 9 (sweep ORD-13 pattern): company resolution
                // failures are reported centrally, never swallowed.
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "DocSearchWin.OnLoaded");
                _companyId = Guid.Empty;
            }
        }
        await SearchAsync();
    }

    private (CommercialDocSide Side, string? Kind)[] Queries()
    {
        return _mode switch
        {
            DocSearchMode.Invoices => new[]
            {
                (CommercialDocSide.Sales, (string?)CommercialDocKinds.SalesInvoice),
                (CommercialDocSide.Purchase, (string?)CommercialDocKinds.PurchaseInvoice),
                (CommercialDocSide.Sales, (string?)"SRT"),
                (CommercialDocSide.Purchase, (string?)"PRT")
            },
            DocSearchMode.Quotations => new[]
            {
                (CommercialDocSide.Sales, (string?)CommercialDocKinds.SalesQuotation)
            },
            _ => new[]
            {
                (CommercialDocSide.Sales, (string?)CommercialDocKinds.SalesOrder),
                (CommercialDocSide.Purchase, (string?)CommercialDocKinds.PurchaseOrder)
            }
        };
    }

    private void BindRows()
    {
        if (_groupInvoicesByType)
        {
            var view = new System.Windows.Data.ListCollectionView(_rows);
            view.GroupDescriptions.Add(
                new System.Windows.Data.PropertyGroupDescription(nameof(DocRow.KindText)));
            _grid.ItemsSource = view;
        }
        else
        {
            _grid.ItemsSource = _rows;
        }
    }

    private async Task SearchAsync()
    {
        if (AppHost.Orders is null || _companyId == Guid.Empty)
        {
            _lblStatus.Text = T("OrderDoc.ServiceUnavailable");
            return;
        }

        var searchCts = new CancellationTokenSource();
        var previousCts = _searchCts;
        _searchCts = searchCts;
        previousCts?.Cancel();

        _btnSearch.IsEnabled = true;
        _btnSearch.Content = T("Common.Cancel");
        _lblStatus.Text = T("Common.Search") + "...";
        var foundRows = new List<DocRow>();

        try
        {
            var token = searchCts.Token;
            if (_mode == DocSearchMode.Quotations)
            {
                // Listing quotations first sweeps Posted quotations whose
                // validity has passed into Expired, so the schedule never
                // shows a dead quotation as still Posted. A sweep failure
                // is reported centrally and does not block the listing.
                try
                {
                    await AppHost.Orders.ExpirePostedQuotationsAsync(
                        _companyId, DateOnly.FromDateTime(DateTime.Today), token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception sweepEx)
                {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, sweepEx, "DocSearchWin.ExpireQuotations");
                }
            }

            var status = _cmbStatus.SelectedItem as string;
            var from = _dtFrom.SelectedDate is { } f ? DateOnly.FromDateTime(f) : (DateOnly?)null;
            var to = _dtTo.SelectedDate is { } t ? DateOnly.FromDateTime(t) : (DateOnly?)null;
            var search = string.IsNullOrWhiteSpace(_txtSearch.Text) ? null : _txtSearch.Text.Trim();
            foreach (var (side, kind) in Queries())
            {
                token.ThrowIfCancellationRequested();
                // Repository paging caps each query at 5,000 rows. Keep the
                // bound explicit so a search cannot materialize an unbounded result.
                var docs = await AppHost.Orders.SearchAsync(side, _companyId, kind,
                    string.IsNullOrEmpty(status) ? null : status, search, from, to, 5000, token);
                foreach (var doc in docs)
                {
                    token.ThrowIfCancellationRequested();
                    foundRows.Add(new DocRow
                    {
                        DocId = doc.DocId,
                        Side = side,
                        DocKind = doc.DocKind,
                        DocNo = doc.DocNo,
                        KindText = doc.DocKind,
                        DateText = doc.DocDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        PartyText = string.IsNullOrWhiteSpace(doc.PartyCode) ? doc.PartyName ?? "" : $"{doc.PartyCode} - {doc.PartyName}",
                        TotalText = doc.GrandTotal.ToString("N2", CultureInfo.InvariantCulture),
                        StatusText = doc.Status,
                        DeliveryText = (doc.DeliveryDate ?? doc.ValidTill)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? ""
                    });
                }
            }

            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_searchCts, searchCts))
                return;

            // Publish one prebuilt collection so WPF does not process
            // thousands of per-row CollectionChanged notifications.
            _rows = new ObservableCollection<DocRow>(foundRows);
            BindRows();
            _lblStatus.Text = $"{T("DocSearch.Results")}: {_rows.Count}";
        }
        catch (OperationCanceledException) when (searchCts.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            if (!ReferenceEquals(_searchCts, searchCts))
                return;
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "DocSearchWin.Search");
            _lblStatus.Text = ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_searchCts, searchCts))
            {
                _searchCts = null;
                _btnSearch.Content = T("Common.Search");
                _btnSearch.IsEnabled = true;
            }
            searchCts.Dispose();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = null;
        base.OnClosed(e);
    }

    // Global Information Window provider (INFO_WINDOW_STUDY): the
    // selected search result as a document reference.
    public InfoRef? CurrentInfoRef
        => _grid.SelectedItem is DocRow row
            ? new InfoRef(InfoKind.Document, Id: row.DocId, DocKind: row.DocKind)
            : null;

    public InfoContext? CurrentInfoContext => null;

    private void OpenSelected()
    {
        if (_grid.SelectedItem is not DocRow row) return;
        try
        {
            if (row.DocKind is CommercialDocKinds.SalesOrder or CommercialDocKinds.PurchaseOrder)
            {
                var ord = new OrdWin(row.DocKind == CommercialDocKinds.SalesOrder ? OrdKind.Sales : OrdKind.Purchase)
                { Owner = this };
                ord.Show();
                _ = ord.LoadOrderAsync(row.DocId);
                return;
            }
            // Step 9 (ORD-07 / I-8): the selected document's id flows
            // into InvoiceWin's loading constructor — the window shows
            // THAT document, loaded from the database. Kinds with no
            // InvoiceWin surface (chain delivery/receipt notes) refuse
            // honestly instead of falling through to a blank sales
            // invoice, which is what the old switch did for every
            // unmapped kind.
            var invoiceKind = row.DocKind switch
            {
                CommercialDocKinds.SalesInvoice => (InvDocKind?)InvDocKind.SalesInvoice,
                CommercialDocKinds.PurchaseInvoice => (InvDocKind?)InvDocKind.PurchaseInvoice,
                CommercialDocKinds.SalesQuotation => (InvDocKind?)InvDocKind.Quotation,
                "SRT" => (InvDocKind?)InvDocKind.SalesReturn,
                "PRT" => (InvDocKind?)InvDocKind.PurchaseReturn,
                _ => null
            };
            if (invoiceKind is null)
            {
                AppHost.Errors.Report(ErrorCodes.NavigationFailed,
                    new InvalidOperationException($"Document kind '{row.DocKind}' cannot be opened from search."),
                    "DocSearchWin.OpenSelected");
                _lblStatus.Text = $"{T("DocSearch.OpenUnsupported")}: {row.DocNo}";
                return;
            }
            var win = new InvoiceWin(row.DocId, invoiceKind.Value) { Owner = this };
            if (win.LoadedDocumentId != row.DocId)
            {
                // Defensive: the loading constructor already throws
                // when the document is missing, so this can only trip
                // if a future load path regresses to a blank fallback.
                win.Close();
                AppHost.Errors.Report(ErrorCodes.NavigationFailed,
                    new InvalidOperationException($"Document {row.DocId} did not load into the invoice window."),
                    "DocSearchWin.OpenSelected");
                _lblStatus.Text = $"{T("DocSearch.OpenUnsupported")}: {row.DocNo}";
                return;
            }
            win.Show();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NavigationFailed, ex, "DocSearchWin.OpenSelected");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>
    /// Step 9 (sweep DS-02): the quotation → sales-order link of the
    /// chain, wired to the existing OrderService.ConvertQuotationToOrderAsync
    /// (posted, unexpired quotations only; the created order is a DRAFT
    /// the user posts from OrdWin). Before this, the service had no UI
    /// caller anywhere and a quotation could never become an order.
    /// </summary>
    private async Task ConvertToOrderAsync()
    {
        if (_grid.SelectedItem is not DocRow row || AppHost.Orders is null) return;
        if (!AppHost.Permissions.Has(PermCat.Sales.QuotationConvert))
        {
            MessageBox.Show(this, T("OrderDoc.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try
        {
            var orderId = await AppHost.Orders.ConvertQuotationToOrderAsync(
                row.DocId, DateOnly.FromDateTime(DateTime.Today), CurrentUserId,
                AppHost.Permissions.Has);
            _lblStatus.Text = $"{T("DocSearch.ConvertedToOrder")}: {orderId}";
            await SearchAsync();
        }
        catch (AppError ex)
        {
            AppHost.Errors.Report(ex.Code, ex, "DocSearchWin.ConvertToOrder");
            var info = AppHost.Errors.Resolve(ex.Code, ex.Args.ToArray());
            MessageBox.Show(this, $"{info.Message} (Error {info.Code})", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "DocSearchWin.ConvertToOrder");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>
    /// Reverses a posted CHAIN sales invoice (sales cycle B4, gap G13):
    /// the GL entry and the party-ledger debit are compensated, the
    /// document is cancelled and the reversal is audited with a reason.
    /// The repository blocks reversal when payments are allocated
    /// (SAL-7006). Native invoices keep their own reversal workflow in
    /// InvoiceWin and are refused here by kind: only sales_documents
    /// chain invoices (kind SAL on the sales side) are eligible.
    /// </summary>
    private async Task ReverseAsync()
    {
        if (_grid.SelectedItem is not DocRow row ||
            row.StatusText != CommercialDocumentStatus.Posted)
            return;
        var isPurchaseReturn = row.Side == CommercialDocSide.Purchase && row.DocKind == "PRT";
        var isSalesInvoice = row.Side == CommercialDocSide.Sales &&
            row.DocKind == CommercialDocKinds.SalesInvoice && AppHost.Orders is not null;
        if (!isPurchaseReturn && !isSalesInvoice)
            return;

        var input = PromptDialog.Show(this, T("DocSearch.ReverseTitle"),
            (T("DocSearch.Reason"), string.Empty));
        if (input is null || string.IsNullOrWhiteSpace(input[0]))
            return;

        try
        {
            if (row.Side == CommercialDocSide.Purchase && row.DocKind == "PRT")
            {
                if (!AppHost.Permissions.Require(PermCat.Purchasing.ReturnPost,
                        "PURCHASE", row.DocKind, row.DocId, row.DocNo))
                    return;
                InvRepo.ReversePostedInvoice(
                    row.DocId, InvDocKind.PurchaseReturn, input[0], CurrentUserId);
            }
            else if (row.Side == CommercialDocSide.Sales &&
                     row.DocKind == CommercialDocKinds.SalesInvoice && AppHost.Orders is not null)
            {
                if (!AppHost.Permissions.Has(PermCat.Sales.OrderConvert))
                {
                    MessageBox.Show(this, T("OrderDoc.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                await AppHost.Orders.ReverseSalesChainDocumentAsync(row.DocId, input[0], CurrentUserId);
            }
            else
            {
                return;
            }

            _lblStatus.Text = $"{T("DocSearch.Reversed")}: {row.DocNo}";
            await SearchAsync();
        }
        catch (AppError ex)
        {
            AppHost.Errors.Report(ex.Code, ex, "DocSearchWin.Reverse");
            var info = AppHost.Errors.Resolve(ex.Code, ex.Args.ToArray());
            MessageBox.Show(this, $"{info.Message} (Error {info.Code})", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "DocSearchWin.Reverse");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>Minimal modal prompt for the reversal reason (ChqListWin pattern).</summary>
    private static class PromptDialog
    {
        public static string[]? Show(Window owner, string title, params (string Label, string Value)[] fields)
        {
            var dialog = new Window
            {
                Title = title,
                Width = 420,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = owner,
                FlowDirection = owner.FlowDirection,
                ResizeMode = ResizeMode.NoResize
            };
            var panel = new StackPanel { Margin = new Thickness(12) };
            var boxes = new System.Collections.Generic.List<TextBox>();
            foreach (var (label, value) in fields)
            {
                panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 4) });
                var box = new TextBox { Text = value, Margin = new Thickness(0, 0, 0, 10) };
                boxes.Add(box);
                panel.Children.Add(box);
            }
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            FlowAlign.End(buttons);
            var ok = new Button { Content = T("Common.OK"), MinWidth = 84, Margin = new Thickness(0, 0, 6, 0), IsDefault = true };
            var cancel = new Button { Content = T("Common.Cancel"), MinWidth = 84, IsCancel = true };
            ok.Click += (_, _) => dialog.DialogResult = true;
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);
            dialog.Content = panel;
            return dialog.ShowDialog() == true ? boxes.Select(b => b.Text.Trim()).ToArray() : null;
        }
    }

    private async Task SetLostAsync()
    {
        if (_grid.SelectedItem is not DocRow row || AppHost.Orders is null) return;
        if (!AppHost.Permissions.Has(PermCat.Sales.QuotationConvert))
        {
            MessageBox.Show(this, T("OrderDoc.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        
        if (!DlgSvc.ConfirmDestructive(this, T("DocSearch.ConfirmLost"), Title)) return;
        try
        {
            await AppHost.Orders.MarkQuotationLostAsync(row.DocId, CurrentUserId);
            await SearchAsync();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "DocSearchWin.SetLost");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    protected override void ApplyLocalizedText()
    {
        Title = _mode switch
        {
            DocSearchMode.Invoices => T("DocSearch.TitleInvoices"),
            DocSearchMode.Quotations => T("DocSearch.TitleQuotations"),
            _ => T("DocSearch.TitleOrders")
        };
        if (_grid.Columns.Count >= 7)
        {
            _grid.Columns[0].Header = T("OrderDoc.OrderNo");
            _grid.Columns[1].Header = T("DocSearch.Kind");
            _grid.Columns[2].Header = T("OrderDoc.Date");
            _grid.Columns[3].Header = T("OrderDoc.Partner");
            _grid.Columns[4].Header = T("Invoice.Total");
            _grid.Columns[5].Header = T("OrderDoc.Status");
            _grid.Columns[6].Header = T("OrderDoc.DeliveryDate");
        }
        if (_eventsGrid.Columns.Count >= 4)
        {
            _eventsGrid.Columns[0].Header = T("DocSearch.EventDate");
            _eventsGrid.Columns[1].Header = T("DocSearch.EventType");
            _eventsGrid.Columns[2].Header = T("DocSearch.Actor");
            _eventsGrid.Columns[3].Header = T("DocSearch.Details");
        }
        RefreshLocalizedContent(Content as DependencyObject);
    }

    private static void RefreshLocalizedContent(DependencyObject? parent)
    {
        if (parent == null) return;
        if (parent is Button button && button.Tag is string bKey)
            button.Content = T(bKey);
        if (parent is TextBlock tb && tb.Tag is string tKey)
            tb.Text = T(tKey);
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
            RefreshLocalizedContent(System.Windows.Media.VisualTreeHelper.GetChild(parent, i));
    }


    private static void StyleButton(Button btn, string key)
    {
        btn.Content = T(key);
        btn.Margin = new Thickness(0, 0, 8, 0);
        btn.MinWidth = VisuId.ButtonMinWidth;
        btn.Tag = key;
        btn.SetResourceReference(StyleProperty, "VisuButtonStyle");
    }

    private static DataGridTextColumn TextCol(string path, double width)
        => new()
        {
            Binding = new Binding(path) { Mode = BindingMode.OneWay },
            Width = width,
            IsReadOnly = true
        };

    private sealed class DocRow
    {
        public long DocId { get; set; }
        public CommercialDocSide Side { get; set; }
        public string DocKind { get; set; } = "";
        public string DocNo { get; set; } = "";
        public string KindText { get; set; } = "";
        public string DateText { get; set; } = "";
        public string PartyText { get; set; } = "";
        public string TotalText { get; set; } = "";
        public string StatusText { get; set; } = "";
        public string DeliveryText { get; set; } = "";
    }
}
