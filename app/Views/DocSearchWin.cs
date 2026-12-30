using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using ShouTech.App.Reporting.Invoices;
using ShouTech.App.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Domain.Interfaces;
using ShouTech.Infrastructure;

namespace ShouTech.App.Views;

/// <summary>
/// Document search (RS-5/RS-6, search-coverage phase): one window
/// serves invoice, quotation and order searches from the ribbon, and
/// the Scope filter widens any of them to every document family —
/// delivery notes, purchase receipts, stock documents, POS sales,
/// journal vouchers, receipt/payment vouchers, cheques and attachment
/// metadata — through the unified DocSearchService. Results are
/// capped and paged (never unbounded), permission-filtered per kind
/// and company-scoped; free text matches header and line text with
/// Arabic-tolerant partial matching. Open loads THE selected
/// document into its owning window — the row's database identity
/// flows through (InvoiceWin(docId, kind), OrdWin.LoadOrderAsync,
/// JrnWin/CshWin/ChqWin load-by-number, PosSalesWin preselect);
/// Step 9 closed the sweep defect (ORD-07 / I-8) where Open built a
/// blank new InvoiceWin and discarded the id. Quotations can be
/// marked Lost and converted to a sales order here (real writes
/// through OrderService).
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
    private readonly ComboBox _cmbScope = new();
    private readonly Button _btnPrev = new();
    private readonly Button _btnNext = new();
    private int _offset;
    private bool _hasMore;
    private readonly TextBox _txtSearch = new();
    private readonly DatePicker _dtFrom = new();
    private readonly DatePicker _dtTo = new();
    private readonly Button _btnSearch = new();
    private readonly Button _btnOpen = new();
    private readonly Button _btnSetLost = new();
    private readonly Button _btnConvertOrder = new();
    private readonly Button _btnReverse = new();
    private readonly Button _btnEvents = new();
    private readonly Button _btnSend = new();
    private readonly Button _btnClose = new();
    private readonly DataGrid _grid = new();
    private readonly DataGrid _eventsGrid = new();
    private readonly ObservableCollection<ShouTech.Infrastructure.DocEventRow> _events = new();
    private readonly TextBlock _lblStatus = new();
    private readonly ObservableCollection<DocRow> _rows = new();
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
        StyleButton(_btnPrev, "DocSearch.Previous");
        StyleButton(_btnNext, "DocSearch.Next");
        StyleButton(_btnOpen, "DocSearch.Open");
        StyleButton(_btnSetLost, "DocSearch.SetLost");
        StyleButton(_btnConvertOrder, "DocSearch.ConvertToOrder");
        StyleButton(_btnReverse, "DocSearch.Reverse");
        StyleButton(_btnEvents, "DocSearch.Events");
        StyleButton(_btnSend, "DocSearch.SendToCustomer");
        StyleButton(_btnClose, "Common.Close");
        _btnSearch.Click += async (_, _) => { _offset = 0; await SearchAsync(); };
        _btnPrev.Click += async (_, _) =>
        {
            _offset = Math.Max(0, _offset - DocSearchService.DefaultLimit);
            await SearchAsync();
        };
        _btnNext.Click += async (_, _) =>
        {
            if (!_hasMore) return;
            _offset += DocSearchService.DefaultLimit;
            await SearchAsync();
        };
        _btnOpen.Click += (_, _) => OpenSelected();
        _btnSetLost.Click += async (_, _) => await SetLostAsync();
        _btnConvertOrder.Click += async (_, _) => await ConvertToOrderAsync();
        _btnReverse.Click += async (_, _) => await ReverseAsync();
        _btnEvents.Click += async (_, _) => await ShowEventsAsync();
        _btnSend.Click += async (_, _) => await SendSelectedAsync();
        _btnClose.Click += (_, _) => Close();
        foreach (var b in new[] { _btnSearch, _btnPrev, _btnNext, _btnOpen, _btnSetLost, _btnConvertOrder, _btnReverse, _btnEvents, _btnSend, _btnClose })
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
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Filter bar = one shared column grid (4 pairs), side labels,
        // equal quarters aligned to one grid (Phenix rule).
        var filters = CreateFormGrid(4);
        filters.Margin = new Thickness(0, 0, 0, 8);
        _cmbStatus.ItemsSource = new[] { "", CommercialDocumentStatus.Draft, CommercialDocumentStatus.Posted, CommercialDocumentStatus.Closed, CommercialDocumentStatus.Cancelled, CommercialDocumentStatus.Lost, CommercialDocumentStatus.Expired };
        _cmbStatus.SelectedIndex = 0;
        BuildScopeItems();
        _cmbScope.SelectedIndex = 0;
        AddFormField(filters, 0, 0, "DocSearch.Scope", _cmbScope);
        AddFormField(filters, 0, 1, "DocSearch.Search", _txtSearch);
        // Enter in the search field searches (not only the Search button).
        _txtSearch.PreviewKeyDown += async (_, e) =>
        {
            if (e.Key is System.Windows.Input.Key.Enter or System.Windows.Input.Key.Return)
            { e.Handled = true; _offset = 0; await SearchAsync(); }
        };
        AddFormField(filters, 0, 2, "DocSearch.Status", _cmbStatus);
        AddFormField(filters, 0, 3, "DocSearch.From", _dtFrom);
        AddFormField(filters, 1, 3, "DocSearch.To", _dtTo);
        Grid.SetRow(filters, 0);
        body.Children.Add(filters);

        _grid.AutoGenerateColumns = false;
        _grid.SelectionMode = DataGridSelectionMode.Single;
        _grid.SelectionUnit = DataGridSelectionUnit.FullRow;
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
        if (CoOptSvc.Load().GroupInvoicesByType)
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
        _grid.Columns.Add(TextCol(nameof(DocRow.DocNo), 110));
        _grid.Columns.Add(TextCol(nameof(DocRow.KindText), 90));
        _grid.Columns.Add(TextCol(nameof(DocRow.DateText), 95));
        _grid.Columns.Add(TextCol(nameof(DocRow.PartyText), 240));
        _grid.Columns.Add(TextCol(nameof(DocRow.TotalText), 110));
        _grid.Columns.Add(TextCol(nameof(DocRow.StatusText), 100));
        _grid.Columns.Add(TextCol(nameof(DocRow.DeliveryText), 110));
        _grid.Columns.Add(TextCol(nameof(DocRow.DetailText), 220));
        _grid.MouseDoubleClick += (_, _) => OpenSelected();
        _grid.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is System.Windows.Input.Key.Enter or System.Windows.Input.Key.Return)
            { e.Handled = true; OpenSelected(); }
        };
        Grid.SetRow(_grid, 1);
        body.Children.Add(_grid);

        // W8: unified document events (sau_document_events, migration
        // 103) for the selected document — a read-only history strip
        // under the results grid, filled on demand by the Events button.
        _eventsGrid.AutoGenerateColumns = false;
        _eventsGrid.SelectionMode = DataGridSelectionMode.Single;
        _eventsGrid.SelectionUnit = DataGridSelectionUnit.FullRow;
        _eventsGrid.CanUserAddRows = false;
        _eventsGrid.IsReadOnly = true;
        _eventsGrid.AlternationCount = 2;
        _eventsGrid.Height = 150;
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
        if (_grid.SelectedItem is not DocRow row || row.DocId <= 0) return;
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

    /// <summary>Scope choices: this window's own search, every
    /// document family, or one kind. Kind codes are
    /// DocSearchService.Catalog codes; null = all kinds.</summary>
    private sealed record ScopeItem(string LabelKey, string[]? Kinds)
    {
        public override string ToString() => T(LabelKey);
    }

    private string[] ModeKinds() => _mode switch
    {
        DocSearchMode.Invoices => new[]
        {
            DocSearchService.Kinds.SalesInvoice, DocSearchService.Kinds.PurchaseInvoice,
            DocSearchService.Kinds.SalesReturn, DocSearchService.Kinds.PurchaseReturn,
            DocSearchService.Kinds.PosSale, DocSearchService.Kinds.DeliveryNote,
            DocSearchService.Kinds.PurchaseReceipt
        },
        DocSearchMode.Quotations => new[] { DocSearchService.Kinds.SalesQuotation },
        _ => new[] { DocSearchService.Kinds.SalesOrder, DocSearchService.Kinds.PurchaseOrder }
    };

    private void BuildScopeItems()
    {
        var selected = _cmbScope.SelectedIndex;
        var items = new List<ScopeItem>
        {
            new("DocSearch.ScopeMode", ModeKinds()),
            new("DocSearch.ScopeAll", null)
        };
        foreach (var kind in DocSearchService.Catalog)
            items.Add(new ScopeItem(kind.LabelKey, new[] { kind.Code }));
        _cmbScope.ItemsSource = items;
        _cmbScope.SelectedIndex = selected >= 0 && selected < items.Count ? selected : 0;
    }

    /// <summary>Kinds the signed-in user may view, from the DOC
    /// matrix / generic family keys. DocSearchService never queries
    /// a kind outside this set, so search cannot leak documents the
    /// user has no right to see — not even through counts.</summary>
    private static HashSet<string> AllowedKinds()
    {
        var allowed = new HashSet<string>();
        foreach (var kind in DocSearchService.Catalog)
        {
            var canView = kind.DocPermissionKey is { } docKey
                ? AppHost.Permissions.HasDoc(docKey, kind.GenericPermissionKey)
                : AppHost.Permissions.Has(kind.GenericPermissionKey);
            if (canView)
                allowed.Add(kind.Code);
        }
        return allowed;
    }

    private async Task SearchAsync()
    {
        _rows.Clear();
        var connectionString = DatabaseRuntime.GetConnectionString();
        if (_companyId == Guid.Empty || string.IsNullOrWhiteSpace(connectionString))
        {
            _lblStatus.Text = T("OrderDoc.ServiceUnavailable");
            return;
        }
        try
        {
            if (_mode == DocSearchMode.Quotations && AppHost.Orders is not null)
            {
                // Listing quotations first sweeps Posted quotations whose
                // validity has passed into Expired, so the schedule never
                // shows a dead quotation as still Posted. A sweep failure
                // is reported centrally and does not block the listing.
                try
                {
                    await AppHost.Orders.ExpirePostedQuotationsAsync(
                        _companyId, DateOnly.FromDateTime(AppClock.Today));
                }
                catch (Exception sweepEx)
                {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, sweepEx, "DocSearchWin.ExpireQuotations");
                }
            }
            var scope = (_cmbScope.SelectedItem as ScopeItem)?.Kinds;
            var allowed = AllowedKinds();
            if (scope is not null)
                allowed.IntersectWith(scope);
            var service = new DocSearchService(
                DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite", connectionString);
            var page = await service.SearchAsync(new DocSearchService.Request(
                _companyId, allowed,
                Query: string.IsNullOrWhiteSpace(_txtSearch.Text) ? null : _txtSearch.Text.Trim(),
                Status: _cmbStatus.SelectedItem as string,
                From: _dtFrom.SelectedDate is { } f ? DateOnly.FromDateTime(f) : null,
                To: _dtTo.SelectedDate is { } t ? DateOnly.FromDateTime(t) : null,
                Limit: DocSearchService.DefaultLimit,
                Offset: _offset,
                // Ordinary users search only their own POS bills; a
                // manager (POS.INVOICE.CORRECT) searches all of them.
                PosOwnerScope: AppHost.Permissions.Has(PermCat.Pos.InvoiceCorrect)
                    ? null : CurrentUserId));
            foreach (var doc in page.Rows)
            {
                _rows.Add(new DocRow
                {
                    DocId = doc.DocId ?? 0,
                    Side = IsPurchaseKind(doc.OwnerKind ?? doc.Kind)
                        ? CommercialDocSide.Purchase
                        : CommercialDocSide.Sales,
                    DocKind = doc.OwnerKind ?? doc.Kind,
                    Kind = doc.Kind,
                    RefId = doc.RefId,
                    OwnerKind = doc.OwnerKind,
                    DocNo = LangDirSv.WesternDigits(doc.DocNo),
                    KindText = KindLabel(doc.Kind),
                    DateText = doc.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                    PartyText = doc.Party,
                    TotalText = doc.Total.ToString("N2", CultureInfo.InvariantCulture),
                    StatusText = doc.Status,
                    DeliveryText = "",
                    DetailText = doc.Detail
                });
            }
            if (_rows.Count > 0) { _grid.SelectedItem = _rows[0]; _grid.ScrollIntoView(_rows[0]); }
            _hasMore = page.HasMore;
            _btnPrev.IsEnabled = _offset > 0;
            _btnNext.IsEnabled = _hasMore;
            var note = Tf("DocSearch.PageNote",
                _rows.Count.ToString(CultureInfo.InvariantCulture),
                page.MatchedInScan.ToString(CultureInfo.InvariantCulture));
            if (page.ScanTruncated)
                note += " · " + Tf("DocSearch.ScanNote",
                    DocSearchService.ScanCapPerSource.ToString(CultureInfo.InvariantCulture));
            else if (page.HasMore)
                note += " · " + T("DocSearch.MoreNote");
            _lblStatus.Text = $"{T("DocSearch.Results")}: {note}";
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "DocSearchWin.Search");
            _lblStatus.Text = ex.Message;
        }
    }

    private static bool IsPurchaseKind(string kind) => kind is
        DocSearchService.Kinds.PurchaseInvoice or DocSearchService.Kinds.PurchaseReturn
        or DocSearchService.Kinds.PurchaseOrder or DocSearchService.Kinds.PurchaseReceipt
        or DocSearchService.Kinds.StockIn or DocSearchService.Kinds.StockOut
        or DocSearchService.Kinds.StockTransfer or DocSearchService.Kinds.OpeningStock
        or DocSearchService.Kinds.InventoryCount;

    private static string KindLabel(string kind)
        => DocSearchService.Catalog.FirstOrDefault(k => k.Code == kind) is { } info
            ? T(info.LabelKey)
            : kind;

    // Global Information Window provider (INFO_WINDOW_STUDY): the
    // selected search result as a document reference.
    public InfoRef? CurrentInfoRef
        => _grid.SelectedItem is DocRow row
            ? new InfoRef(InfoKind.Document, Id: row.DocId, DocKind: row.DocKind)
            : null;

    public InfoContext? CurrentInfoContext => null;

    /// <summary>Invoice/voucher send-to-party (migration 213):
    /// queues the selected document to the party on the first
    /// configured channel that can reach them; refuses clearly
    /// when no provider/contact exists.</summary>
    private async Task SendSelectedAsync()
    {
        if (_grid.SelectedItem is not DocRow row) return;
        try
        {
            var (channel, recipient) = await MsgSvc.QueueDocumentAsync(row.Kind, row.DocNo);
            _lblStatus.Text = Fmt("Messaging.Queued", row.DocNo, channel, recipient);
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Warning);
        }
    }

    private static readonly ConcurrentDictionary<string, CompositeFormat> Formats =
        new(StringComparer.Ordinal);

    private static string Fmt(string key, params object?[] args)
        => string.Format(CultureInfo.CurrentCulture,
            Formats.GetOrAdd(T(key), static v => CompositeFormat.Parse(v)), args);

    private void OpenSelected()
    {
        if (_grid.SelectedItem is not DocRow row) return;
        try
        {
            OpenRow(row.Kind, row.DocId, row.DocNo, row.OwnerKind);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NavigationFailed, ex, "DocSearchWin.OpenSelected");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>Opens THE selected document in its owning window.
    /// Attachments open their owner document; delivery notes and
    /// purchase receipts open read-only in the order window (their
    /// chain family window); POS sales land on the session-sales
    /// window with the bill selected.</summary>
    private void OpenRow(string kind, long docId, string docNo, string? ownerKind)
    {
        switch (kind)
        {
            case DocSearchService.Kinds.AttachmentSales:
            case DocSearchService.Kinds.AttachmentPurchase:
                if (ownerKind is not null)
                    OpenRow(ownerKind, docId, docNo, null);
                return;
            case DocSearchService.Kinds.SalesOrder:
            case DocSearchService.Kinds.DeliveryNote:
            {
                var ord = new OrdWin(OrdKind.Sales) { Owner = this };
                ord.Show();
                _ = ord.LoadOrderAsync(docId);
                return;
            }
            case DocSearchService.Kinds.PurchaseOrder:
            case DocSearchService.Kinds.PurchaseReceipt:
            {
                var ord = new OrdWin(OrdKind.Purchase) { Owner = this };
                ord.Show();
                _ = ord.LoadOrderAsync(docId);
                return;
            }
            case DocSearchService.Kinds.PosSale:
            {
                var pos = new PosSalesWin(docId) { Owner = this };
                pos.Show();
                return;
            }
            case DocSearchService.Kinds.Journal:
            {
                if (AppHost.Journal is null || AppHost.JournalStore is null)
                    throw new InvalidOperationException(T("OrderDoc.ServiceUnavailable"));
                var jrn = new JrnWin(AppHost.Journal, AppHost.JournalStore) { Owner = this };
                jrn.Show();
                _ = jrn.LoadByNumberAsync(docNo);
                return;
            }
            case DocSearchService.Kinds.ReceiptVoucher:
            case DocSearchService.Kinds.PaymentVoucher:
            {
                if (AppHost.Journal is null || AppHost.JournalStore is null)
                    throw new InvalidOperationException(T("OrderDoc.ServiceUnavailable"));
                var csh = new CshWin(
                    kind == DocSearchService.Kinds.ReceiptVoucher ? CshKind.Receipt : CshKind.Payment,
                    AppHost.Journal, AppHost.JournalStore) { Owner = this };
                csh.Show();
                _ = csh.LoadByNumberAsync(docNo);
                return;
            }
            case DocSearchService.Kinds.ChequeIn:
            case DocSearchService.Kinds.ChequeOut:
            {
                var chq = new ChqWin(
                    kind == DocSearchService.Kinds.ChequeIn ? ChqKind.Incoming : ChqKind.Outgoing)
                    { Owner = this };
                chq.Show();
                _ = chq.LoadByBatchNumberAsync(docNo);
                return;
            }
        }
        // Invoice family (incl. stock documents): the selected
        // document's id flows into InvoiceWin's loading constructor —
        // the window shows THAT document, loaded from the database.
        // Kinds with no InvoiceWin surface refuse honestly instead of
        // falling through to a blank sales invoice.
        var invoiceKind = kind switch
        {
            DocSearchService.Kinds.SalesInvoice => (InvDocKind?)InvDocKind.SalesInvoice,
            DocSearchService.Kinds.PurchaseInvoice => (InvDocKind?)InvDocKind.PurchaseInvoice,
            DocSearchService.Kinds.SalesQuotation => (InvDocKind?)InvDocKind.Quotation,
            DocSearchService.Kinds.SalesReturn => (InvDocKind?)InvDocKind.SalesReturn,
            DocSearchService.Kinds.PurchaseReturn => (InvDocKind?)InvDocKind.PurchaseReturn,
            DocSearchService.Kinds.StockIn => (InvDocKind?)InvDocKind.StockIn,
            DocSearchService.Kinds.StockOut => (InvDocKind?)InvDocKind.StockOut,
            DocSearchService.Kinds.StockTransfer => (InvDocKind?)InvDocKind.StockTransfer,
            DocSearchService.Kinds.OpeningStock => (InvDocKind?)InvDocKind.OpeningStock,
            DocSearchService.Kinds.InventoryCount => (InvDocKind?)InvDocKind.InventoryCount,
            _ => null
        };
        if (invoiceKind is null)
        {
            AppHost.Errors.Report(ErrorCodes.NavigationFailed,
                new InvalidOperationException($"Document kind '{kind}' cannot be opened from search."),
                "DocSearchWin.OpenSelected");
            _lblStatus.Text = $"{T("DocSearch.OpenUnsupported")}: {docNo}";
            return;
        }
        var win = new InvoiceWin(docId, invoiceKind.Value) { Owner = this };
        if (win.LoadedDocumentId != docId)
        {
            // Defensive: the loading constructor already throws when
            // the document is missing, so this can only trip if a
            // future load path regresses to a blank fallback.
            win.Close();
            AppHost.Errors.Report(ErrorCodes.NavigationFailed,
                new InvalidOperationException($"Document {docId} did not load into the invoice window."),
                "DocSearchWin.OpenSelected");
            _lblStatus.Text = $"{T("DocSearch.OpenUnsupported")}: {docNo}";
            return;
        }
        win.Show();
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
        if (_grid.SelectedItem is not DocRow row || AppHost.Orders is null ||
            row.Kind != DocSearchService.Kinds.SalesQuotation) return;
        if (!AppHost.Permissions.Has(PermCat.Sales.QuotationConvert))
        {
            MessageBox.Show(this, T("OrderDoc.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try
        {
            var orderId = await AppHost.Orders.ConvertQuotationToOrderAsync(
                row.DocId, DateOnly.FromDateTime(AppClock.Today), CurrentUserId,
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
            row.StatusText != CommercialDocumentStatus.Posted ||
            row.Kind is not (DocSearchService.Kinds.SalesInvoice
                or DocSearchService.Kinds.PosSale
                or DocSearchService.Kinds.SalesReturn
                or DocSearchService.Kinds.PurchaseReturn
                or DocSearchService.Kinds.StockIn or DocSearchService.Kinds.StockOut
                or DocSearchService.Kinds.StockTransfer
                or DocSearchService.Kinds.OpeningStock
                or DocSearchService.Kinds.InventoryCount))
            return;
        var isPurchaseReturn = row.Side == CommercialDocSide.Purchase && row.DocKind == "PRT";
        var isStockDocument = row.Side == CommercialDocSide.Purchase &&
            row.DocKind is "ENT" or "EXT" or "OPN" or "TRN" or "CNT";
        var isSalesReturn = row.Side == CommercialDocSide.Sales && row.DocKind == "SRT";
        var isSalesInvoice = row.Side == CommercialDocSide.Sales &&
            row.DocKind == CommercialDocKinds.SalesInvoice && AppHost.Orders is not null;
        if (row.Kind == DocSearchService.Kinds.PosSale)
        {
            // Manager correction of a searched POS bill: linked
            // return/exchange with mandatory reason inside POS, so
            // tenders/session settlement stay consistent. Ordinary
            // users are refused here and in PosPosting.
            if (!AppHost.Permissions.Require(PermCat.Pos.InvoiceCorrect,
                    "SALES", row.DocKind, row.DocId, row.DocNo))
                return;
            var correction = new PosReturnWin(null, row.DocNo, managerCorrection: true);
            ShouTech.App.Services.WindowActivator.ShowModeless(correction, this, () => _ = SearchAsync());
            return;
        }
        if (!isPurchaseReturn && !isStockDocument && !isSalesReturn && !isSalesInvoice)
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
                    row.DocId, InvDocKind.PurchaseReturn, input[0], CurrentUserId,
                    AppHost.Permissions.Has);
            }
            else if (isStockDocument)
            {
                if (!AppHost.Permissions.Require(
                        row.DocKind == "TRN"
                            ? PermCat.Inventory.StockTransfer
                            : PermCat.Inventory.StockAdjust,
                        "PURCHASE", row.DocKind, row.DocId, row.DocNo))
                    return;
                InvRepo.ReversePostedInvoice(
                    row.DocId,
                    row.DocKind switch
                    {
                        "ENT" => InvDocKind.StockIn,
                        "EXT" => InvDocKind.StockOut,
                        "TRN" => InvDocKind.StockTransfer,
                        "CNT" => InvDocKind.InventoryCount,
                        _ => InvDocKind.OpeningStock
                    },
                    input[0], CurrentUserId, AppHost.Permissions.Has);
            }
            else if (row.Side == CommercialDocSide.Sales && row.DocKind == "SRT")
            {
                if (!AppHost.Permissions.Require(PermCat.Sales.ReturnPost,
                        "SALES", row.DocKind, row.DocId, row.DocNo))
                    return;
                // Re-invoice commission entries generate atomically
                // inside the reversal document's posting transaction.
                InvRepo.ReversePostedInvoice(
                    row.DocId, InvDocKind.SalesReturn, input[0], CurrentUserId,
                    AppHost.Permissions.Has);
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
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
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
        if (_grid.SelectedItem is not DocRow row || AppHost.Orders is null ||
            row.Kind != DocSearchService.Kinds.SalesQuotation) return;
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
        BuildScopeItems();
        if (_grid.Columns.Count >= 8)
        {
            _grid.Columns[0].Header = T("OrderDoc.OrderNo");
            _grid.Columns[1].Header = T("DocSearch.Kind");
            _grid.Columns[2].Header = T("OrderDoc.Date");
            _grid.Columns[3].Header = T("OrderDoc.Partner");
            _grid.Columns[4].Header = T("Invoice.Total");
            _grid.Columns[5].Header = T("OrderDoc.Status");
            _grid.Columns[6].Header = T("OrderDoc.DeliveryDate");
            _grid.Columns[7].Header = T("DocSearch.Detail");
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
        public string Kind { get; set; } = "";
        public string RefId { get; set; } = "";
        public string? OwnerKind { get; set; }
        public string DocNo { get; set; } = "";
        public string KindText { get; set; } = "";
        public string DateText { get; set; } = "";
        public string PartyText { get; set; } = "";
        public string TotalText { get; set; } = "";
        public string StatusText { get; set; } = "";
        public string DeliveryText { get; set; } = "";
        public string DetailText { get; set; } = "";
    }
}
