using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using ShouTech.App.Reporting.Invoices;
using ShouTech.App.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;

namespace ShouTech.App.Views;

/// <summary>
/// POS return window (Build POS 066): loads a posted POS bill by
/// number, shows sold / already-returned / returnable per line, takes
/// return quantities (validated against the original — POS-1006),
/// and a refund split (cash / card; the remainder is the on-account
/// part). Posting runs through PosPosting.CreatePosReturn — the
/// step-5 symmetric engine path, never a negative sale. Gated on
/// POS.INVOICE.REFUND; the return posts into the CURRENT open session.
/// </summary>
public sealed class PosReturnWin : BaseWin
{
    protected override string? ScheduleTintName => "Celadon";
    private readonly Guid? _sessionId;
    // Manager correction of a searched posted POS invoice
    // (POS.INVOICE.CORRECT + mandatory reason) vs an ordinary
    // customer return (POS.INVOICE.REFUND). PosPosting enforces
    // the same rule in the service layer.
    private readonly bool _managerCorrection;
    private readonly List<(TextBlock Label, string Key)> _labels = new();
    private readonly List<(DataGridColumn Column, string Key)> _headers = new();

    private readonly TextBox _docNo = new();
    private readonly TextBlock _billInfo = new();
    private readonly ObservableCollection<ReturnRow> _rows = new();
    private readonly DataGrid _grid = new();
    private readonly TextBox _cashRefund = new() { Text = "0" };
    private readonly TextBox _cardRefund = new() { Text = "0" };
    private readonly TextBox _pointsRefund = new() { Text = "0" };
    private IReadOnlyList<PosTender> _originalTenders = Array.Empty<PosTender>();
    private readonly TextBox _reason = new();
    private readonly TextBlock _returnTotal = new();
    private readonly TextBlock _statusBar = new();
    private readonly Button _loadButton = new();
    private readonly Button _postButton = new();
    private readonly Button _closeButton = new();

    // Exchange mode (W9): the return panel doubles as an exchange —
    // new sale lines below, settled on the NET (new − returned).
    private readonly Button _exchangeButton = new();
    private readonly Button _postExchangeButton = new();
    private readonly DockPanel _exchangePanel = new();
    private readonly TextBox _newCode = new();
    private LookupSuggest<MatRepo.MatLookupRec>? _newItemSuggest;
    private readonly TextBox _newQty = new() { Text = "1" };
    private readonly Button _addLineButton = new();
    private readonly ObservableCollection<ExchangeRow> _exchangeRows = new();
    private readonly DataGrid _exchangeGrid = new();
    private readonly TextBox _exCash = new() { Text = "0" };
    private readonly TextBox _exCashGiven = new() { Text = "0" };
    private readonly TextBox _exCard = new() { Text = "0" };
    private readonly TextBox _exOnAccount = new() { Text = "0" };
    private readonly TextBlock _netTotal = new();
    private bool _exchangeMode;
    private decimal _returnTotalValue;

    private PosOriginalBill? _original;
    // One idempotency key per return / exchange attempt: minted on
    // first post, kept across a failed/cancelled retry so the retry
    // returns the same documents, reset when another bill loads.
    private string? _returnKey;
    private string? _exchangeKey;
    private InvDocKind _exchangeKind = InvDocKind.PosSale;

    public PosReturnWin(Guid? sessionId, string? initialDocNo = null, bool managerCorrection = false)
    {
        _sessionId = sessionId;
        _managerCorrection = managerCorrection;
        Width = 980;
        Height = 620;
        MinWidth = 660;
        MinHeight = 360;
        BuildUi();
        Loaded += async (_, _) =>
        {
            if (!AppHost.Permissions.Has(_managerCorrection
                    ? PermCat.Pos.InvoiceCorrect
                    : PermCat.Pos.InvoiceRefund))
            {
                ShowWarn("POS.PermissionDenied");
                Close();
                return;
            }
            // Opened from the session-sales window (POS family P3)
            // with a bill chosen: prefill and load it directly.
            if (!string.IsNullOrWhiteSpace(initialDocNo))
            {
                _docNo.Text = initialDocNo;
                await LoadBillAsync();
            }
        };
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(8) };
        root.Children.Add(F2Ui.StatusBar(_statusBar));

        F2Ui.StyleButton(_loadButton, "POS.LoadBill");
        F2Ui.StyleButton(_postButton, "POS.PostReturn");
        F2Ui.StyleButton(_exchangeButton, "POS.ExchangeMode");
        F2Ui.StyleButton(_postExchangeButton, "POS.PostExchange");
        F2Ui.StyleButton(_closeButton, "Common.Close");
        _loadButton.Click += async (_, _) => await LoadBillAsync();
        _postButton.Click += (_, _) => PostReturn();
        _exchangeButton.Click += (_, _) => ToggleExchangeMode();
        _postExchangeButton.Click += (_, _) => PostExchange();
        _closeButton.Click += (_, _) => Close();
        _postExchangeButton.Visibility = Visibility.Collapsed;
        root.Children.Add(F2Ui.BottomBar(_loadButton, _postButton, _exchangeButton, _postExchangeButton, _closeButton));

        var content = new DockPanel();
        var form = F2Ui.CreateFormGrid(3);
        form.Margin = new Thickness(0, 0, 0, 4);
        F2Ui.AddField(_labels, form, 0, 0, "POS.OriginalBill", _docNo);
        F2Ui.AddField(_labels, form, 0, 1, "POS.RefundCash", _cashRefund);
        F2Ui.AddField(_labels, form, 0, 2, "POS.RefundCard", _cardRefund);
        F2Ui.AddField(_labels, form, 1, 0, "POS.ReturnReason", _reason, spanPairs: 2);
        F2Ui.AddField(_labels, form, 1, 2, "POS.RefundPoints", _pointsRefund);
        DockPanel.SetDock(form, Dock.Top);
        content.Children.Add(form);

        var info = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };
        _billInfo.FontWeight = FontWeights.SemiBold;
        info.Children.Add(_billInfo);
        info.Children.Add(_returnTotal);
        DockPanel.SetDock(info, Dock.Top);
        content.Children.Add(info);

        F2Ui.ConfigureGrid(_grid);
        _grid.ItemsSource = _rows;
        _grid.Columns.Add(F2Ui.TextCol(_headers, "POS.Col.Code", nameof(ReturnRow.Code), 110));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "POS.Col.Product", nameof(ReturnRow.Description), 220));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "POS.Col.Unit", nameof(ReturnRow.Unit), 70, center: true));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "POS.Col.Sold", nameof(ReturnRow.Sold), 80, numeric: true));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "POS.Col.AlreadyReturned", nameof(ReturnRow.AlreadyReturned), 110, numeric: true));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "POS.Col.ReturnQty", nameof(ReturnRow.ReturnQty), 90, numeric: true));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "POS.Col.Price", nameof(ReturnRow.Price), 90, numeric: true));
        // Only the return quantity is editable; every other column is
        // the original bill's fact.
        _grid.IsReadOnly = false;
        foreach (var column in _grid.Columns)
            column.IsReadOnly = (column as DataGridTextColumn)?.Binding is not System.Windows.Data.Binding b
                || b.Path?.Path != nameof(ReturnRow.ReturnQty);
        _grid.CellEditEnding += (_, _) => Dispatcher.BeginInvoke(new Action(UpdateTotals));
        content.Children.Add(_grid);

        BuildExchangePanel();
        DockPanel.SetDock(_exchangePanel, Dock.Bottom);
        _exchangePanel.Visibility = Visibility.Collapsed;
        content.Children.Add(_exchangePanel);

        root.Children.Add(content);
        Content = root;
        ApplyLocalizedText();
    }

    /// <summary>The exchange panel (W9): new-sale lines (code + qty
    /// added through the same item/price resolution as the till)
    /// and the NET settlement boxes. A positive net is paid with
    /// these tenders; a negative net refunds through the return's
    /// own cash/card refund boxes above.</summary>
    private void BuildExchangePanel()
    {
        var addForm = F2Ui.CreateFormGrid(3);
        addForm.Margin = new Thickness(0, 4, 0, 2);
        F2Ui.AddField(_labels, addForm, 0, 0, "POS.ExchangeNewCode", _newCode);
        _newItemSuggest = new LookupSuggest<MatRepo.MatLookupRec>(
            _newCode,
            query => Task.Run<IReadOnlyList<MatRepo.MatLookupRec>>(() => MatRepo.SearchLookup(query, 8)),
            item => $"{item.Name}  |  {item.Code}  |  {item.Gtin}",
            item => _newCode.Text = item.Code,
            query => ContextSearch.Item(this, query, picked => _newCode.Text = picked[0].Code));
        F2Ui.AddField(_labels, addForm, 0, 1, "POS.Col.Qty", _newQty);
        F2Ui.StyleButton(_addLineButton, "POS.AddItem");
        _addLineButton.Click += (_, _) => AddExchangeLine();
        var addCell = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        addCell.Children.Add(_addLineButton);
        Grid.SetRow(addCell, 0);
        Grid.SetColumn(addCell, 5);
        addForm.Children.Add(addCell);
        DockPanel.SetDock(addForm, Dock.Top);
        _exchangePanel.Children.Add(addForm);

        F2Ui.ConfigureGrid(_exchangeGrid);
        _exchangeGrid.Height = 110;
        _exchangeGrid.ItemsSource = _exchangeRows;
        _exchangeGrid.Columns.Add(F2Ui.TextCol(_headers, "POS.Col.Code", nameof(ExchangeRow.Code), 110));
        _exchangeGrid.Columns.Add(F2Ui.TextCol(_headers, "POS.Col.Product", nameof(ExchangeRow.Description), 220));
        _exchangeGrid.Columns.Add(F2Ui.TextCol(_headers, "POS.Col.Unit", nameof(ExchangeRow.Unit), 70, center: true));
        _exchangeGrid.Columns.Add(F2Ui.TextCol(_headers, "POS.Col.Qty", nameof(ExchangeRow.Qty), 80, numeric: true));
        _exchangeGrid.Columns.Add(F2Ui.TextCol(_headers, "POS.Col.Price", nameof(ExchangeRow.Price), 90, numeric: true));
        _exchangeGrid.Columns.Add(F2Ui.TextCol(_headers, "POS.Col.LineTotal", nameof(ExchangeRow.Total), 100, numeric: true));
        _exchangeGrid.IsReadOnly = false;
        foreach (var column in _exchangeGrid.Columns)
            column.IsReadOnly = (column as DataGridTextColumn)?.Binding is not System.Windows.Data.Binding b
                || b.Path?.Path != nameof(ExchangeRow.Qty);
        _exchangeGrid.CellEditEnding += (_, _) => Dispatcher.BeginInvoke(new Action(UpdateTotals));
        DockPanel.SetDock(_exchangeGrid, Dock.Top);
        _exchangePanel.Children.Add(_exchangeGrid);

        var tenderForm = F2Ui.CreateFormGrid(4);
        tenderForm.Margin = new Thickness(0, 4, 0, 0);
        F2Ui.AddField(_labels, tenderForm, 0, 0, "POS.TenderCash", _exCash);
        F2Ui.AddField(_labels, tenderForm, 0, 1, "POS.TenderCashGiven", _exCashGiven);
        F2Ui.AddField(_labels, tenderForm, 0, 2, "POS.TenderCard", _exCard);
        F2Ui.AddField(_labels, tenderForm, 0, 3, "POS.TenderOnAccount", _exOnAccount);
        DockPanel.SetDock(tenderForm, Dock.Top);
        _exchangePanel.Children.Add(tenderForm);

        _netTotal.FontWeight = FontWeights.SemiBold;
        _netTotal.Margin = new Thickness(0, 6, 0, 0);
        DockPanel.SetDock(_netTotal, Dock.Top);
        _exchangePanel.Children.Add(_netTotal);
    }

    private void ToggleExchangeMode()
    {
        _exchangeMode = !_exchangeMode;
        _exchangePanel.Visibility = _exchangeMode ? Visibility.Visible : Visibility.Collapsed;
        _postButton.Visibility = _exchangeMode ? Visibility.Collapsed : Visibility.Visible;
        _postExchangeButton.Visibility = _exchangeMode ? Visibility.Visible : Visibility.Collapsed;
        UpdateTotals();
    }

    private void AddExchangeLine()
    {
        try
        {
            var code = _newCode.Text.Trim();
            if (code.Length == 0) return;
            var qty = F2Ui.ParseDecimal(_newQty.Text);
            if (qty <= 0) { ShowWarn("POS.ExchangeNeedsQty"); return; }
            var taxProgram = TaxSvc.GetDefaultProgramCode();
            var match = TaxSvc.MatchItem(code, taxProgram, AppClock.Today);
            var item = match is { Kind: TaxSvc.ItemMatchKind.Exact or TaxSvc.ItemMatchKind.UniquePartial }
                ? (match.Id, match.Name, match.Price, match.Unit, match.TaxRate)
                : TaxSvc.ResolveItem(code, taxProgram, AppClock.Today);
            if (item is null) { ShowWarn("POS.ExchangeItemNotFound"); return; }
            var existing = _exchangeRows.FirstOrDefault(x => x.ItemId == item.Value.Id
                && string.Equals(x.Unit, item.Value.Unit, StringComparison.OrdinalIgnoreCase));
            if (existing is not null) existing.Qty += qty;
            else
            {
                var resolution = TaxSvc.ResolveSalesPrice(_original?.PartyCode, item.Value.Id, code, qty, item.Value.Unit);
                var tax = match is { Kind: TaxSvc.ItemMatchKind.Exact or TaxSvc.ItemMatchKind.UniquePartial }
                    ? (Rate: match.TaxRate, Code: match.TaxCode, CalculationMode: match.TaxCalculationMode)
                    : TaxSvc.ResolveRateForItem(item.Value.TaxRate, taxProgram, AppClock.Today);
                _exchangeRows.Add(new ExchangeRow
                {
                    ItemId = item.Value.Id, Code = match is { Kind: TaxSvc.ItemMatchKind.Exact or TaxSvc.ItemMatchKind.UniquePartial } ? match.Code : code, Description = item.Value.Name,
                    Unit = item.Value.Unit, Qty = qty,
                    Price = resolution is not null && resolution.Price > 0 ? resolution.Price : item.Value.Price,
                    TaxRate = tax.Rate, TaxCode = tax.Code, TaxCalculationMode = tax.CalculationMode
                });
            }
            _newCode.Clear();
            _exchangeGrid.Items.Refresh();
            UpdateTotals();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosReturnWin.AddExchangeLine");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private decimal ExchangeSaleTotal()
        => _exchangeRows.Sum(r => r.Total);

    // Flush any in-progress grid edit (return qty / exchange lines)
    // into the rows before posting reads them.
    private void CommitGridEdits()
    {
        _grid.CommitEdit(DataGridEditingUnit.Cell, true);
        _grid.CommitEdit(DataGridEditingUnit.Row, true);
        _exchangeGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        _exchangeGrid.CommitEdit(DataGridEditingUnit.Row, true);
        UpdateTotals();
    }

    /// <summary>Posted: close. DialogResult is set only when this
    /// window was shown modal; modeless it would throw AFTER the
    /// posting succeeded (Man 2026-12-30 modeless rule).</summary>
    private void ClosePosted()
    {
        try { DialogResult = true; }
        catch (InvalidOperationException) { /* modeless close: DialogResult unsettable by design, posting already succeeded */ }
        Close();
    }

    private void PostExchange()
    {
        try
        {
            CommitGridEdits();
            if (_original is null) { ShowWarn("POS.LoadBillFirst"); return; }
            var qty = SelectedQuantities();
            if (qty.Count == 0) { ShowWarn("POS.ReturnNeedsLines"); return; }
            if (_exchangeRows.Count == 0) { ShowWarn("POS.ExchangeNeedsLines"); return; }
            var net = PosTenderMath.ExchangeNet(ExchangeSaleTotal(), _returnTotalValue);
            var cashRefund = F2Ui.ParseDecimal(_cashRefund.Text);
            var cardRefund = F2Ui.ParseDecimal(_cardRefund.Text);
            var pointsRefund = F2Ui.ParseDecimal(_pointsRefund.Text);
            if (net >= 0 && (cashRefund != 0m || cardRefund != 0m || pointsRefund != 0m)) { ShowWarn("POS.ExchangeRefundOnlyWhenNegative"); return; }
            if (net < 0 && PosTenderMath.Round(cashRefund + cardRefund + pointsRefund) != -net) { ShowWarn("POS.ExchangeRefundMustEqualExcess"); return; }
            if (!AskConfirm("POS.ConfirmExchange")) return;

            var warehouseId = _original.Lines.Select(l => l.WarehouseId).FirstOrDefault(w => w is not null);
            var taxProgram = TaxSvc.GetDefaultProgramCode();
            var newSale = new InvDoc
            {
                Kind = _exchangeKind,
                DocNo = InvRepo.NextDocNo(_exchangeKind),
                DocDate = AppClock.Today,
                CurrencyCode = _original.CurrencyCode,
                ExchangeRate = _original.ExchangeRate,
                WarehouseId = warehouseId,
                TaxProgramCode = taxProgram,
                TaxCode = TaxSvc.GetDefaultCode(taxProgram, AppClock.Today),
                DefaultTaxRate = TaxSvc.GetDefaultRate(taxProgram, AppClock.Today),
                Notes = $"POS exchange of {_original.DocNo}. Reason: {_reason.Text.Trim()}".Trim(),
                Lines = _exchangeRows.Select((r, i) => new InvLine
                {
                    LineNo = i + 1, ItemId = r.ItemId, ItemCode = r.Code, Description = r.Description,
                    Unit = r.Unit, Qty = r.Qty, UnitPrice = r.Price, TaxRate = r.TaxRate,
                    TaxCode = !string.IsNullOrWhiteSpace(r.TaxCode) ? r.TaxCode : TaxSvc.GetCodeForRate(r.TaxRate, taxProgram, AppClock.Today),
                    TaxCalculationMode = r.TaxCalculationMode,
                    WarehouseId = warehouseId
                }).ToList()
            };
            var netTenders = new List<PosTender>();
            var cash = F2Ui.ParseDecimal(_exCash.Text);
            var card = F2Ui.ParseDecimal(_exCard.Text);
            var account = F2Ui.ParseDecimal(_exOnAccount.Text);
            if (cash > 0)
            {
                var given = F2Ui.ParseDecimal(_exCashGiven.Text);
                netTenders.Add(new PosTender
                {
                    TenderType = PosTenderTypes.Cash, Amount = cash,
                    TenderedAmount = given > 0 ? given : cash,
                    ChangeAmount = Math.Max(0m, (given > 0 ? given : cash) - cash)
                });
            }
            if (card > 0) netTenders.Add(new PosTender { TenderType = PosTenderTypes.Card, Amount = card });
            if (account > 0) netTenders.Add(new PosTender { TenderType = PosTenderTypes.OnAccount, Amount = account });

            var result = PosPosting.CompleteExchange(
                _original, qty, newSale, netTenders, cashRefund, cardRefund,
                _sessionId, _reason.Text.Trim(), CurrentUserId,
                doc => BatchSerialCaptureSvc.CaptureForPosting(doc, this), pointsRefund,
                _exchangeKey ??= PosPosting.NewIdempotencyKey(),
                AppHost.Permissions.Has, _managerCorrection);
            if (result.SaleDoc.Status == InvDocStatus.Posted && result.ReturnDoc.Status == InvDocStatus.Posted)
            {
                ShowInfo("POS.ExchangePosted");
                ClosePosted();
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosReturnWin.PostExchange");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("POS.ReturnTitle");
        F2Ui.ApplyTexts(_labels, _headers, new[] { _loadButton, _postButton, _exchangeButton, _postExchangeButton, _addLineButton, _closeButton }, T);
    }

    private async Task LoadBillAsync()
    {
        try
        {
            var service = AppHost.Pos ?? throw new InvalidOperationException(T("POS.ServiceUnavailable"));
            _original = await service.GetOriginalBillAsync(CurrentCompanyCode, _docNo.Text.Trim());
            _returnKey = null;
            _exchangeKey = null;
            _originalTenders = await service.GetTendersForDocAsync(CurrentCompanyCode, _original.DocId, "POS");
            // The exchange's new sale follows the terminal's bound
            // exchange document kind (migration 190), falling back
            // to its sales kind: SAL exchanges into a sales invoice,
            // others into a POS sale.
            _exchangeKind = InvDocKind.PosSale;
            if (_sessionId is { } sessionId)
            {
                var session = await service.GetSessionAsync(CurrentCompanyCode, sessionId);
                var terminal = session is null ? null : PosTermRepo.FindByCode(session.TerminalCode);
                if (string.Equals(terminal?.ExchangeDocKind ?? terminal?.SalesDocKind, "SAL", StringComparison.OrdinalIgnoreCase))
                    _exchangeKind = InvDocKind.SalesInvoice;
            }
            _rows.Clear();
            foreach (var line in _original.Lines)
                _rows.Add(new ReturnRow
                {
                    LineNo = line.LineNo, Code = line.ItemCode, Description = line.Description,
                    Unit = line.Unit ?? string.Empty, Sold = line.QtySold,
                    AlreadyReturned = line.QtyAlreadyReturned, Price = line.UnitPrice
                });
            _billInfo.Text = $"{_original.DocNo} · {_original.DocDate} · {_original.PartyName} · {F2Ui.Fmt(_original.GrandTotal)} {_original.CurrencyCode}";
            // Default refund: the pro-rata collected part of the FULL
            // bill is the ceiling; per-return defaults are set when
            // quantities change (UpdateTotals).
            UpdateTotals();
            _statusBar.Text = $"{_rows.Count}";
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosReturnWin.LoadBillAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void UpdateTotals()
    {
        if (_original is null) { _returnTotal.Text = string.Empty; _returnTotalValue = 0m; return; }
        var qty = SelectedQuantities();
        var subtotal = _original.Lines
            .Where(l => qty.TryGetValue(l.LineNo, out var q) && q > 0)
            .Sum(l => decimal.Round(qty[l.LineNo] * l.UnitPrice * (1m - l.DiscountPct / 100m), 4, MidpointRounding.AwayFromZero));
        var tax = _original.Lines
            .Where(l => qty.TryGetValue(l.LineNo, out var q) && q > 0)
            .Sum(l => decimal.Round(decimal.Round(qty[l.LineNo] * l.UnitPrice * (1m - l.DiscountPct / 100m), 4, MidpointRounding.AwayFromZero) * l.TaxRate / 100m, 4, MidpointRounding.AwayFromZero));
        var discount = PosTenderMath.ProRata(_original.DiscountAmount, subtotal, _original.LinesSubtotal);
        var extra = PosTenderMath.ProRata(_original.ExtraAmount, subtotal, _original.LinesSubtotal);
        var total = decimal.Round(subtotal - discount + extra + tax, 4, MidpointRounding.AwayFromZero);
        _returnTotalValue = total;
        _returnTotal.Text = $"{T("POS.ReturnTotal")}: {F2Ui.Fmt(total)}";
        if (_exchangeMode)
        {
            var net = PosTenderMath.ExchangeNet(ExchangeSaleTotal(), total);
            _netTotal.Text = $"{T("POS.ExchangeNet")}: {F2Ui.Fmt(net)} "
                + (net > 0 ? $"({T("POS.ExchangeNetPay")})" : net < 0 ? $"({T("POS.ExchangeNetRefund")})" : $"({T("POS.ExchangeNetZero")})");
        }
        // Default the refund split pro-rata by the original bill's
        // tender types (points refund as points, never as cash),
        // unless the cashier typed a split.
        if (decimal.TryParse(_cashRefund.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out var cash) && cash == 0m
            && decimal.TryParse(_cardRefund.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out var card) && card == 0m
            && decimal.TryParse(_pointsRefund.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out var points) && points == 0m)
        {
            var decimals = PosTenderMath.DecimalsForCurrency(_original.CurrencyCode);
            decimal ProRataType(string type) => _original.GrandTotal > 0
                ? PosTenderMath.Round(_originalTenders.Where(t => t.TenderType == type).Sum(t => t.Amount) * total / _original.GrandTotal, decimals)
                : 0m;
            _cashRefund.Text = ProRataType(PosTenderTypes.Cash).ToString("F" + decimals, CultureInfo.InvariantCulture);
            _cardRefund.Text = ProRataType(PosTenderTypes.Card).ToString("F" + decimals, CultureInfo.InvariantCulture);
            _pointsRefund.Text = ProRataType(PosTenderTypes.Points).ToString("F" + decimals, CultureInfo.InvariantCulture);
        }
    }

    private Dictionary<int, decimal> SelectedQuantities()
        => _rows.Where(r => r.ReturnQty > 0).ToDictionary(r => r.LineNo, r => r.ReturnQty);

    private void PostReturn()
    {
        try
        {
            CommitGridEdits();
            if (_original is null) { ShowWarn("POS.LoadBillFirst"); return; }
            var qty = SelectedQuantities();
            if (qty.Count == 0) { ShowWarn("POS.ReturnNeedsLines"); return; }
            if (!AskConfirm("POS.ConfirmReturn")) return;
            var posted = PosPosting.CreatePosReturn(
                _original, qty,
                F2Ui.ParseDecimal(_cashRefund.Text), F2Ui.ParseDecimal(_cardRefund.Text),
                _sessionId, _reason.Text.Trim(), CurrentUserId,
                doc => BatchSerialCaptureSvc.CaptureForPosting(doc, this),
                F2Ui.ParseDecimal(_pointsRefund.Text),
                _returnKey ??= PosPosting.NewIdempotencyKey(),
                AppHost.Permissions.Has, _managerCorrection);
            if (posted.Status == InvDocStatus.Posted)
            {
                ShowInfo("POS.ReturnPosted");
                ClosePosted();
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosReturnWin.PostReturn");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private sealed class ReturnRow
    {
        public int LineNo { get; set; }
        public string Code { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string Unit { get; set; } = string.Empty;
        public decimal Sold { get; set; }
        public decimal AlreadyReturned { get; set; }
        public decimal ReturnQty { get; set; }
        public decimal Price { get; set; }
    }

    /// <summary>One new-sale line of an exchange (W9): priced through
    /// the same resolver as the till; tax exclusive, the PosWin
    /// cart shape.</summary>
    private sealed class ExchangeRow
    {
        public long? ItemId { get; set; }
        public string Code { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string Unit { get; set; } = string.Empty;
        public decimal Qty { get; set; }
        public decimal Price { get; set; }
        public decimal TaxRate { get; set; }
        public string TaxCode { get; set; } = string.Empty;
        public string TaxCalculationMode { get; set; } = "Exclusive";
        private decimal EnteredAmount => decimal.Round(Qty * Price, 4, MidpointRounding.AwayFromZero);
        public decimal Subtotal => TaxRate > 0 && string.Equals(TaxCalculationMode, "Inclusive", StringComparison.OrdinalIgnoreCase)
            ? decimal.Round(EnteredAmount / (1m + TaxRate / 100m), 4, MidpointRounding.AwayFromZero)
            : EnteredAmount;
        public decimal Total => Subtotal + (TaxRate > 0 && string.Equals(TaxCalculationMode, "Inclusive", StringComparison.OrdinalIgnoreCase)
            ? EnteredAmount - Subtotal
            : decimal.Round(Subtotal * TaxRate / 100m, 4, MidpointRounding.AwayFromZero));
    }
}
