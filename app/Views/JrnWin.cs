using System;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using ShouTech.App.Configuration;
using ShouTech.App.Interaction;
using ShouTech.App.Services;
using ShouTech.App.Reporting.Invoices;
using ShouTech.Application.Services;
using ShouTech.Infrastructure;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
namespace ShouTech.App.Views;

/// <summary>
/// Centralized styling, live balancing badge, and two-tone alternating row DataGrid (#FFFFFF / #E4F4F8).
/// </summary>
public sealed class JrnWin : BaseWin
{
    protected override string? ScheduleTintName => "Mint";

    private readonly JournalService _journal;
    private readonly JournalRepository _store;

    // Note: the former ShowOperationUnavailable helper was removed — every
    // JrnWin operation (New/Load/Save/Post/Reverse/Print) is implemented;
    // no placeholder operations remain in this window.

    // CA1863: cache CompositeFormat instances for repeatedly used format strings.
    private static readonly ConcurrentDictionary<string, CompositeFormat> CompositeFormats =
        new(StringComparer.Ordinal);

    private readonly TextBox _txtDocNo = new();
    private readonly DatePicker _dtDate = new() { SelectedDate = DateTime.Today };
    private readonly TextBox _txtRefNo = new();
    private readonly TextBox _txtCur = new() { Text = UsrPref.Load().CurrencyCode };
    private readonly TextBox _txtRate = new() { Text = "1.00" };
    private readonly TextBox _txtCc = new();
    private readonly TextBox _txtMemo = new();
    private readonly ComboBox _cbNature = new();

    private readonly Button _btnNew = new();
    private readonly Button _btnLoad = new();
    private readonly Button _btnSave = new();
    private readonly Button _btnPost = new();
    private readonly Button _btnReverse = new();
    private readonly Button _btnDelete = new();
    private readonly Button _btnPrint = new();
    private readonly Button _btnOrigin = new();
    private readonly Button _btnAddLine = new();
    private readonly Button _btnRemoveLine = new();
    private readonly Button _btnAutoBal = new();

    private readonly TextBlock _lblTotDr = new();
    private readonly TextBlock _lblTotCr = new();
    private readonly Border _badgeDiff = new();
    private readonly TextBlock _lblDiff = new();
    private readonly TextBlock _lblStatus = new();

    private readonly DataGrid _grid = new();

    // Grid columns by identity (owner grid spec): the account is the
    // first field; CostCenter/Memo are the optional (chooser) columns.
    private DataGridTextColumn _accountCodeColumn = null!;
    private DataGridTextColumn _accountNameColumn = null!;
    private DataGridTextColumn _debitColumn = null!;
    private DataGridTextColumn _creditColumn = null!;
    private DataGridTextColumn _costCenterColumn = null!;
    private DataGridTextColumn _memoColumn = null!;
    private LookupSuggest<AccRepo.AccRec>? _accountSuggest;
    private IReadOnlyList<AccRepo.AccRec>? _accountLookupCache;
    private readonly object _accountLookupLock = new();
    private readonly Button _btnColumns = new();
    private readonly ObservableCollection<JrnLineVm> _lines = new();
    private Guid? _currentJournalId;
    private string _storedDocNo = string.Empty;
    private string _editSnapshot = string.Empty;
    private bool _journalPosted;
    private bool _journalReversed;
    private string? _sourceDocType;
    private string? _sourceDocId;

    /// <summary>
    /// True while the window shows a loaded DRAFT that may still be edited
    /// and saved back (JournalService.UpdateDraftAsync). Posted/reversed
    /// entries load read-only and never set this flag.
    /// </summary>
    private bool _loadedDraft;

    public JrnWin(JournalService journal, JournalRepository store)
    {
        _journal = journal ?? throw new ArgumentNullException(nameof(journal));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        Width = 1100;
        Height = 700;
        MinWidth = 660;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        BuildUi();
        ApplyLocalizedText();
        ResetVoucher();
    }

    /// <summary>Loads the exact journal entry selected by a report drill-through.</summary>
    public async Task<bool> OpenEntryAsync(Guid journalEntryId)
    {
        if (journalEntryId == Guid.Empty)
            return false;

        var companyCode = UsrSession.Current?.CompanyId;
        if (string.IsNullOrWhiteSpace(companyCode))
            throw new InvalidOperationException("There is no active company in the user session.");

        var companyId = await _store.ResolveCompanyIdAsync(companyCode);
        var snapshot = await _journal.FindByIdAsync(companyId, journalEntryId);
        if (snapshot is null)
            return false;

        _dtDate.SelectedDate = snapshot.EntryDate.ToDateTime(TimeOnly.MinValue);
        var number = snapshot.DocumentNumber;
        if (string.IsNullOrWhiteSpace(number))
            throw new InvalidOperationException("The selected journal entry has no document number.");

        return await LoadVoucherAsync(number, showSuccess: false, suppressNotFound: true);
    }

    private void OpenDepreciationOrigin()
    {
        if (!Guid.TryParse(_sourceDocId, out var runId))
            return;
        var depreciation = new AssetWin(runId) { Owner = this };
        depreciation.Show();
    }

    private async Task OpenOriginAsync()
    {
        var sourceType = _sourceDocType?.Trim().ToUpperInvariant() ?? string.Empty;
        var sourceId = _sourceDocId?.Trim() ?? string.Empty;
        if (sourceType == "AST-DEP-RUN")
        {
            if (!Guid.TryParse(sourceId, out var runId))
                throw new InvalidOperationException("The linked depreciation run identity is invalid.");
            var depreciation = new AssetWin(runId) { Owner = this };
            depreciation.Show();
            return;
        }

        if (sourceType is "RCV" or "PAY")
        {
            if (!Guid.TryParse(sourceId, out var voucherId))
                throw new InvalidOperationException("The linked cash voucher identity is invalid.");
            var kind = sourceType == "RCV" ? CshKind.Receipt : CshKind.Payment;
            var voucher = AppHost.ResolveCompanyService<CshWin>(kind);
            voucher.Owner = this;
            if (!await voucher.OpenVoucherAsync(voucherId))
                throw new InvalidOperationException("The linked cash voucher could not be found in the active company.");
            voucher.Show();
            return;
        }

        var kindForDocument = sourceType switch
        {
            "SAL" => InvDocKind.SalesInvoice,
            "POS" => InvDocKind.PosSale,
            "SRT" => InvDocKind.SalesReturn,
            "PUR" => InvDocKind.PurchaseInvoice,
            "PRT" => InvDocKind.PurchaseReturn,
            "ENT" => InvDocKind.StockIn,
            "EXT" => InvDocKind.StockOut,
            "TRN" => InvDocKind.StockTransfer,
            "OPN" => InvDocKind.OpeningStock,
            "CNT" => InvDocKind.InventoryCount,
            "QUO" => InvDocKind.Quotation,
            _ => (InvDocKind?)null
        };
        if (kindForDocument is not InvDocKind documentKind ||
            !long.TryParse(sourceId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var documentId) ||
            documentId <= 0)
            throw new InvalidOperationException($"No source document window is registered for '{sourceType}'.");

        var document = new InvoiceWin(documentId, documentKind) { Owner = this };
        document.Show();
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(8) };

        // 1. Toolbar
        var toolbar = new WrapPanel { Margin = new Thickness(0) };
        FlowAlign.End(toolbar);
        StyleButton(_btnNew, "Common.New");
        StyleButton(_btnLoad, "Vouchers.Load");
        StyleButton(_btnSave, "Common.Save");
        StyleButton(_btnPost, "Vouchers.Post");
        StyleButton(_btnReverse, "Vouchers.Reverse");
        _btnReverse.IsEnabled = false;
        StyleButton(_btnPrint, "Invoice.Print");
        StyleButton(_btnOrigin, "Vouchers.Origin");
        _btnOrigin.IsEnabled = false;
        _btnOrigin.Click += async (_, _) =>
        {
            try
            {
                await OpenOriginAsync();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "JrnWin.OpenOriginAsync");
                MessageBox.Show(this, T("Report.OpenSourceFailed"), Title,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
        StyleButton(_btnAddLine, "Invoice.AddLine");
        StyleButton(_btnRemoveLine, "Invoice.RemoveLine");
        StyleButton(_btnAutoBal, "Vouchers.AutoBalance");

        // Options -> Warnings: confirm when the voucher date
        // change moves the equivalence rate.
        _dtDate.SelectedDateChanged += (_, e) =>
        {
            if (e.AddedItems.Count == 0 || e.AddedItems[0] is not DateTime newDate) return;
            if (!ShouTech.App.Services.WarnGate.Settings.EquivRateOnDateChange) return;
            var stored = ShouTech.App.Services.WarnGate.CurrencyRate(
                _txtCur.Text.Trim(), DateOnly.FromDateTime(newDate));
            if (stored is null) return;
            if (!decimal.TryParse(_txtRate.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out var current) &&
                !decimal.TryParse(_txtRate.Text, NumberStyles.Number, CultureInfo.InvariantCulture, out current))
                return;
            if (ShouTech.Domain.WarnEval.EquivRateChanged(current, stored.Value)
                && DlgSvc.ConfirmWarning(this, Tf("Warn.EquivRateChanged", current.ToString("0.####", CultureInfo.CurrentCulture),
                        stored.Value.ToString("0.####", CultureInfo.CurrentCulture)), T("Common.Warning")))
                _txtRate.Text = stored.Value.ToString("0.########", CultureInfo.CurrentCulture);
        };
        _btnNew.Click += (_, _) =>
        {
            if (ConfirmDiscardEdits()) ResetVoucher();
        };
        _btnLoad.Click += async (_, _) => await FetchTypedJournalNumberAsync(
            LangDirSv.WesternDigits(_txtDocNo.Text.Trim()));
        _btnSave.Click += async (_, _) => await SaveVoucherAsync();
        _btnPost.Click += async (_, _) => await PostVoucherAsync();
        _btnReverse.Click += async (_, _) => await ReverseVoucherAsync();
        StyleButton(_btnDelete, "RecycleBin.DeleteToBin");
        _btnDelete.IsEnabled = false;
        _btnDelete.Click += (_, _) => DeleteVoucher();
        _btnPrint.Click += (_, _) => PrintVoucher();
        _btnAddLine.Click += (_, _) =>
        {
            var line = new JrnLineVm { LineNo = _lines.Count + 1 };
            _lines.Add(line);
            _grid.SelectedItem = line;
            _grid.ScrollIntoView(line);
        };
        _btnRemoveLine.Click += (_, _) =>
        {
            if (_grid.SelectedItem is JrnLineVm selected && _lines.Count > 1)
            {
                _lines.Remove(selected);
                RenumberLines();
                RefreshBalances();
            }
        };
        _btnAutoBal.Click += (_, _) => AutoBalance();

        foreach (var b in new[] { _btnNew, _btnLoad, _btnSave, _btnPost, _btnReverse, _btnDelete, _btnPrint, _btnOrigin, _btnAddLine, _btnRemoveLine, _btnAutoBal })
            toolbar.Children.Add(b);

        // Explorer-style bottom command bar: flat, transparent, subtle 1px top divider.
        var actionBar = new Border
        {
            Child = toolbar,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 4, 0, 0),
            Margin = new Thickness(0, 4, 0, 0)
        };
        actionBar.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        DockPanel.SetDock(actionBar, Dock.Bottom);

        // 2. Footer summary with Live Difference Badge
        var footer = new Border
        {
            Margin = new Thickness(0, 4, 0, 0),
            Padding = new Thickness(6, 4, 6, 4),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6)
        };
        footer.SetResourceReference(Border.BackgroundProperty, "SurfaceSecondaryBrush");
        footer.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");

        var footerContent = new DockPanel();
        var leftSummary = new StackPanel { Orientation = Orientation.Horizontal };
        _lblTotCr.Margin = new Thickness(24, 0, 0, 0);
        _lblStatus.Margin = new Thickness(24, 0, 0, 0);
        leftSummary.Children.Add(_lblTotDr);
        leftSummary.Children.Add(_lblTotCr);
        leftSummary.Children.Add(_lblStatus);
        DockPanel.SetDock(leftSummary, Dock.Left);
        footerContent.Children.Add(leftSummary);

        _badgeDiff.CornerRadius = new CornerRadius(4);
        _badgeDiff.Padding = new Thickness(10, 3, 10, 3);
        _badgeDiff.Child = _lblDiff;
        _lblDiff.FontWeight = FontWeights.SemiBold;
        _lblDiff.Foreground = ShouTech.App.Services.VisuId.ResolveBrushResource("TextOnDarkBrush", "#FFFFFF");
        DockPanel.SetDock(_badgeDiff, Dock.Right);
        footerContent.Children.Add(_badgeDiff);

        footer.Child = footerContent;
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(actionBar);

        // 3. Center Body
        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Compact journal-voucher header: date, currency, required
        // classification and required description remain visible. The
        // serial number stays in the shared navigation strip; optional
        // reference, rate and cost center are kept in collapsed details.
        var headerForm = CreateFormGrid(4);
        AddFormField(headerForm, 0, 0, "Vouchers.Date", _dtDate);
        AddFormField(headerForm, 0, 1, "Vouchers.Currency", _txtCur);
        AddFormField(headerForm, 0, 2, "AccountingClassification.Nature", _cbNature);
        AddFormField(headerForm, 0, 3, "Vouchers.Memo", _txtMemo);

        var detailsForm = CreateFormGrid(4);
        AddFormField(detailsForm, 0, 0, "Vouchers.RefNo", _txtRefNo);
        AddFormField(detailsForm, 0, 1, "Vouchers.ExchangeRate", _txtRate);
        AddFormField(detailsForm, 0, 2, "Vouchers.CostCenter", _txtCc);
        PopulateNatureOptions();

        F2Ui.CompactHeaderFields(headerForm);
        F2Ui.CompactHeaderFields(detailsForm);
        var detailsExpander = new Expander
        {
            Header = T("Common.More"),
            Content = detailsForm,
            IsExpanded = false,
            Margin = new Thickness(0, 2, 0, 0)
        };
        var headerContent = new StackPanel();
        headerContent.Children.Add(headerForm);
        headerContent.Children.Add(detailsExpander);
        var headerHost = F2Ui.HeaderHost(headerContent);

        var recordBar = CreateRecordNumberBar(
            _txtDocNo,
            offset => { _ = NavigateJournalsAsync(offset); },
            FetchTypedJournalNumberAsync,
            CurrentSerialNumber);
        Grid.SetRow(recordBar, 0);
        body.Children.Add(recordBar);
        Grid.SetRow(headerHost, 1);
        body.Children.Add(headerHost);

        // Setup DataGrid
        _grid.AutoGenerateColumns = false;
        _grid.CanUserAddRows = false;
        _grid.AlternationCount = 2;
        _grid.SetResourceReference(StyleProperty, "VisuDataGridStyle");
        _grid.SetResourceReference(DataGrid.ColumnHeaderStyleProperty, "VisuDataGridHeaderStyle");
        _grid.SetResourceReference(DataGrid.RowStyleProperty, "VisuDataGridRowStyle");
        _grid.SetResourceReference(DataGrid.CellStyleProperty, "VisuDataGridCellStyle");
        _grid.SetResourceReference(DataGrid.RowBackgroundProperty, "TableSurfaceBrush");
        _grid.SetResourceReference(DataGrid.AlternatingRowBackgroundProperty, "TableAlternateRowBrush");

        _grid.ItemsSource = _lines;
        // The schedule always offers the next line: filling the last
        // row appends a fresh blank one (central behavior).
        DataGridTableBehavior.EnableTrailingBlankRow(
            _grid,
            () => new JrnLineVm { LineNo = _lines.Count + 1 },
            item => item is JrnLineVm vm && IsBlankJrnLine(vm),
            () => !_grid.IsReadOnly);
        // Excel-like grid (owner spec item 1): the fixed row-header
        // column carries the line numbers now — the old LineNo data
        // column is dropped from the grid (LineNo itself is still
        // maintained in code and persisted exactly as before).
        // Account first (item 5), then amounts, then the optional
        // columns managed by the chooser (item 4).
        GridEngine.ApplyStandard(_grid, "TableSurfaceBrush", "TableAlternateRowBrush");
        GridEngine.ApplyDocumentAccent(_grid, "GridAccentJournalBrush");
        _accountNameColumn = TextCol(nameof(JrnLineVm.AccountName), 220);
        _accountCodeColumn = TextCol(nameof(JrnLineVm.AccountCode), 110, readOnly: true);
        _debitColumn = TextCol(nameof(JrnLineVm.DebitText), 100);
        _creditColumn = TextCol(nameof(JrnLineVm.CreditText), 100);
        if (TryFindResource("VisuDataGridNumericCellStyle") is Style jrnNumStyle)
        {
            _debitColumn.CellStyle = jrnNumStyle;
            _creditColumn.CellStyle = jrnNumStyle;
        }
        _costCenterColumn = TextCol(nameof(JrnLineVm.CostCenter), 110);
        _memoColumn = TextCol(nameof(JrnLineVm.Memo), 200);
        // Account name is the first searchable column; choosing a
        // result fills the account code column without manual re-entry.
        _grid.Columns.Add(_accountNameColumn);
        _grid.Columns.Add(_accountCodeColumn);
        _grid.Columns.Add(_debitColumn);
        _grid.Columns.Add(_creditColumn);
        _grid.Columns.Add(_costCenterColumn);
        _grid.Columns.Add(_memoColumn);
        ApplySavedColumnLayout();
        GridEngine.ApplyFillColumns(_grid, _accountNameColumn, _memoColumn);

        _grid.CellEditEnding += OnCellEditEnding;
        _grid.PreparingCellForEdit += AttachAccountSuggestions;

        // Column chooser at the END of the grid header strip.
        var chooserStrip = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 0, 0, 2)
        };
        FlowAlign.SetAlignEnd(chooserStrip, true);
        StyleButton(_btnColumns, "Common.Columns");
        _btnColumns.Click += OnColumnsClick;
        chooserStrip.Children.Add(_btnColumns);
        var gridHost = new DockPanel
        {
            LastChildFill = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        _grid.HorizontalAlignment = HorizontalAlignment.Stretch;
        _grid.VerticalAlignment = VerticalAlignment.Stretch;
        _grid.MinWidth = 0;
        DockPanel.SetDock(chooserStrip, Dock.Top);
        gridHost.Children.Add(chooserStrip);
        gridHost.Children.Add(_grid);

        Grid.SetRow(gridHost, 2);
        body.Children.Add(gridHost);

        root.Children.Add(body);
        Content = root;
    }

    private void RenumberLines()
    {
        for (var i = 0; i < _lines.Count; i++)
            _lines[i].LineNo = i + 1;
    }

    private string CurrentSerialNumber() => LangDirSv.WesternDigits(_storedDocNo);

    private string CaptureEditState()
        => string.Join("\u001f",
            _txtRefNo.Text, _txtCc.Text, _txtMemo.Text,
            (_cbNature.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? string.Empty,
            string.Join("\u001e", _lines.Select(line =>
                $"{line.AccountCode}|{line.Debit}|{line.Credit}|{line.CostCenter}|{line.Memo}")));

    private bool ConfirmDiscardEdits()
        => string.Equals(_editSnapshot, CaptureEditState(), StringComparison.Ordinal)
           || DlgSvc.ConfirmDestructive(
               this, T("RecordNavigation.DiscardChanges"),
               T("RecordNavigation.Title"), "Common.Discard", "Discard");

    private static IEnumerable<string> TypedNumberCandidates(string typed)
    {
        yield return typed;
        if (long.TryParse(typed, NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var number))
        {
            yield return $"JV-{number.ToString(CultureInfo.InvariantCulture)}";
            yield return $"JV-{number.ToString("D4", CultureInfo.InvariantCulture)}";
        }
    }

    private async Task<bool> FetchTypedJournalNumberAsync(string typed)
    {
        foreach (var candidate in TypedNumberCandidates(typed).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (await LoadVoucherAsync(candidate, showSuccess: false,
                    suppressNotFound: true, confirmDiscard: true))
                return true;
        }
        AppHost.Errors.Report(ErrorCodes.NavigationFailed,
            new InvalidOperationException($"No journal record carries number {typed}."),
            "JrnWin.FetchTypedJournalNumber");
        MessageBox.Show(this, T("RecordNavigation.NotFound"), T("RecordNavigation.Title"),
            MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    /// <summary>The next sequential manual journal voucher number (JV),
    /// independent of the central GL journal sequence. A failure is reported through the
    /// error catalog and leaves the field empty rather than falling
    /// back to a fabricated timestamp number.</summary>
    private string AllocateVoucherNumber()
    {
        try
        {
            if (_store is not { } store)
                throw new InvalidOperationException("The journal store is not initialized.");
            var companyCode = AppState.CurrentCompanyCode ?? string.Empty;
            return store.PreviewDocumentNumber(companyCode, "JV", DateOnly.FromDateTime(DateTime.Today));
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NumberingAllocationFailed, ex, "JrnWin.AllocateVoucherNumber");
            return string.Empty;
        }
    }

    private void ResetVoucher()
    {
        _storedDocNo = LangDirSv.WesternDigits(AllocateVoucherNumber());
        _txtDocNo.Text = _storedDocNo;
        _currentJournalId = null;
        _sourceDocType = null;
        _sourceDocId = null;
        _btnOrigin.IsEnabled = false;
        _btnDelete.IsEnabled = false;
        _loadedDraft = false;
        _journalPosted = false;
        _journalReversed = false;
        _dtDate.SelectedDate = DateTime.Today;
        _txtRefNo.Text = string.Empty;
        _txtCc.Text = string.Empty;
        _txtMemo.Text = string.Empty;
        _cbNature.SelectedIndex = -1;
        _lines.Clear();
        _lines.Add(new JrnLineVm { LineNo = 1 });
        _lines.Add(new JrnLineVm { LineNo = 2 });
        _btnLoad.IsEnabled = true;
        _btnSave.IsEnabled = true;
        _btnPost.IsEnabled = true;
        _btnReverse.IsEnabled = false;
        SetVoucherReadOnly(false);
        RefreshBalances();
        WarnDirty = false;
        _editSnapshot = CaptureEditState();
    }

    private void RefreshBalances()
    {
        var totalDebit = _lines.Sum(l => l.Debit);
        var totalCredit = _lines.Sum(l => l.Credit);
        var diff = totalDebit - totalCredit;

        _lblTotDr.Text = $"{T("Vouchers.TotalDebit")}: {totalDebit:N2} {_txtCur.Text}";
        _lblTotCr.Text = $"{T("Vouchers.TotalCredit")}: {totalCredit:N2} {_txtCur.Text}";

        if (Math.Abs(diff) < 0.001m && (totalDebit > 0 || totalCredit > 0))
        {
            _badgeDiff.Background = ShouTech.App.Services.VisuId.ResolveBrushResource("SuccessBrush", "#198754");
            _lblDiff.Text = $"{T("Vouchers.Balanced")} (0.00)";
        }
        else
        {
            _badgeDiff.Background = ShouTech.App.Services.VisuId.ResolveBrushResource("ErrorBrush", "#C0392B");
            _lblDiff.Text = $"{T("Vouchers.Difference")}: {Math.Abs(diff):N2} {_txtCur.Text}";
        }
    }

    private void AutoBalance()
    {
        var totalDebit = _lines.Sum(l => l.Debit);
        var totalCredit = _lines.Sum(l => l.Credit);
        var diff = totalDebit - totalCredit;

        if (Math.Abs(diff) < 0.001m) return;

        var lastLine = _lines.LastOrDefault(l => l.Debit == 0 && l.Credit == 0);
        if (lastLine == null)
        {
            lastLine = new JrnLineVm { LineNo = _lines.Count + 1 };
            _lines.Add(lastLine);
        }

        if (diff > 0)
        {
            lastLine.Credit = diff;
            lastLine.Debit = 0;
        }
        else
        {
            lastLine.Debit = Math.Abs(diff);
            lastLine.Credit = 0;
        }

        RefreshBalances();
    }

    private async Task NavigateJournalsAsync(int offset)
    {
        try
        {
            var companyCode = AppState.CurrentCompanyCode ?? string.Empty;
            if (string.IsNullOrWhiteSpace(companyCode) ||
                _store is not { } store ||
                _journal is not { } journal)
                throw new InvalidOperationException(T("CashVoucher.ServiceUnavailable"));

            var companyId = await store.ResolveCompanyIdAsync(companyCode);
            var target = await journal.FindAdjacentDocumentNumberAsync(
                companyId, _storedDocNo, "JV", offset);
            if (string.IsNullOrWhiteSpace(target)
                || string.Equals(target, _storedDocNo, StringComparison.OrdinalIgnoreCase))
            {
                _txtDocNo.Text = CurrentSerialNumber();
                return;
            }
            await LoadVoucherAsync(target, showSuccess: false,
                suppressNotFound: false, confirmDiscard: true);
        }
        catch (Exception ex)
        {
            _txtDocNo.Text = CurrentSerialNumber();
            ReportPersistenceFailure("Navigate", ex);
        }
    }

    private async Task<bool> LoadVoucherAsync(
        string documentNumber,
        bool showSuccess = true,
        bool suppressNotFound = false,
        bool confirmDiscard = false)
    {
        documentNumber = LangDirSv.WesternDigits(documentNumber.Trim());
        if (string.IsNullOrWhiteSpace(documentNumber))
        {
            if (!suppressNotFound)
                MessageBox.Show(this, T("Vouchers.EntryNumberRequired"), T("Common.Warning"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        try
        {
            var user = ShouTech.App.Services.UsrSession.Current;
            var companyCode = user?.CompanyId;
            if (string.IsNullOrWhiteSpace(companyCode))
                throw new InvalidOperationException("There is no active company in the user session.");
            if (_store is not { } store ||
                _journal is not { } journal)
                throw new InvalidOperationException("The journal service is not initialized; check the database connection setup.");

            var companyId = await store.ResolveCompanyIdAsync(companyCode);
            var snapshot = await journal.FindByDocumentNumberAsync(companyId, documentNumber, DateOnly.FromDateTime(_dtDate.SelectedDate ?? DateTime.Today));
            if (snapshot is null)
            {
                if (suppressNotFound) return false;
                throw new InvalidOperationException($"Journal entry '{documentNumber}' was not found in the active company.");
            }
            if (_currentJournalId == snapshot.Id)
            {
                _txtDocNo.Text = CurrentSerialNumber();
                return true;
            }
            if (confirmDiscard && !ConfirmDiscardEdits())
                return false;

            _currentJournalId = snapshot.Id;
            _storedDocNo = LangDirSv.WesternDigits(snapshot.DocumentNumber ?? documentNumber);
            _sourceDocType = snapshot.SourceDocType;
            _sourceDocId = snapshot.SourceDocId;
            _btnOrigin.IsEnabled = !string.IsNullOrWhiteSpace(_sourceDocType)
                && !string.IsNullOrWhiteSpace(_sourceDocId);
            _journalPosted = snapshot.Status != ShouTech.Domain.Entities.JournalEntryStatus.Draft;
            _journalReversed = snapshot.Status == ShouTech.Domain.Entities.JournalEntryStatus.Reversed;
            _txtDocNo.Text = _storedDocNo;
            _dtDate.SelectedDate = snapshot.EntryDate.ToDateTime(TimeOnly.MinValue);
            _txtRefNo.Text = snapshot.ReferenceNumber ?? string.Empty;
            _txtCur.Text = snapshot.CurrencyCode;
            _txtRate.Text = snapshot.ExchangeRate.ToString("0.########", CultureInfo.CurrentCulture);
            _txtMemo.Text = snapshot.Description;
            var storedNature = snapshot.Classification?.Nature;
            _cbNature.SelectedItem = _cbNature.Items
                .OfType<ComboBoxItem>()
                .FirstOrDefault(item => item.Tag is AccountingTransactionNature value && value == storedNature);

            _lines.Clear();
            foreach (var line in snapshot.Lines)
            {
                _lines.Add(new JrnLineVm
                {
                    LineNo = line.LineNumber,
                    AccountCode = line.AccountCode,
                    AccountName = line.AccountName,
                    Debit = line.Debit,
                    Credit = line.Credit,
                    CostCenter = line.CostCenter ?? string.Empty,
                    Memo = line.Note ?? string.Empty
                });
            }

            var costCenters = snapshot.Lines
                .Select(line => line.CostCenter?.Trim())
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            _txtCc.Text = costCenters.Length == 1 &&
                snapshot.Lines.All(line => string.IsNullOrWhiteSpace(line.CostCenter) ||
                    string.Equals(line.CostCenter.Trim(), costCenters[0], StringComparison.OrdinalIgnoreCase))
                ? costCenters[0]!
                : string.Empty;

            // A loaded draft stays editable and can be saved back; posted
            // and reversed entries are immutable and load read-only.
            var isDraft = snapshot.Status == ShouTech.Domain.Entities.JournalEntryStatus.Draft;
            _loadedDraft = isDraft;
            _btnSave.IsEnabled = isDraft;
            _btnPost.IsEnabled = isDraft;
            _btnReverse.IsEnabled = snapshot.Status == ShouTech.Domain.Entities.JournalEntryStatus.Posted;
            _btnDelete.IsEnabled = snapshot.Status != ShouTech.Domain.Entities.JournalEntryStatus.Reversed;
            SetVoucherReadOnly(!isDraft);
            RefreshBalances();

            WarnDirty = false;
            _editSnapshot = CaptureEditState();
            if (showSuccess)
            {
                MessageBox.Show(
                    this,
                    FormatLocalized(T("Vouchers.EntryLoaded"), snapshot.Status, snapshot.Id.ToString("D")),
                    T("Vouchers.EntryLoadedTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            return true;
        }
        catch (Exception ex)
        {
            if (ex is not ShouTech.Domain.AppError)
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "JrnWin.LoadVoucherAsync");
            ReportPersistenceFailure("LoadByDocumentNumber", ex);
            return false;
        }
    }

    private void SetVoucherReadOnly(bool readOnly)
    {
        _grid.IsReadOnly = readOnly;
        _dtDate.IsEnabled = !readOnly;
        // Journal number is search only in every state: typing
        // fetches another entry and can never modify the stored one.
        _txtDocNo.IsReadOnly = false;
        _txtRefNo.IsReadOnly = readOnly;
        _txtCur.IsReadOnly = readOnly;
        _txtRate.IsReadOnly = readOnly;
        _txtCc.IsReadOnly = readOnly;
        _txtMemo.IsReadOnly = readOnly;
        _cbNature.IsEnabled = !readOnly;
        _btnAddLine.IsEnabled = !readOnly;
        _btnRemoveLine.IsEnabled = !readOnly;
        _btnAutoBal.IsEnabled = !readOnly;
    }

    /// <summary>
    /// Formats a localized pattern using a cached CompositeFormat
    /// to avoid re-parsing the format string on every call (CA1863),
    /// with the current UI culture applied explicitly (CA1305).
    /// </summary>
    private static string FormatLocalized(string pattern, params object?[] args)
    {
        if (string.IsNullOrEmpty(pattern))
            return string.Empty;

        var compositeFormat = CompositeFormats.GetOrAdd(
            pattern,
            static value => CompositeFormat.Parse(value));

        return string.Format(CultureInfo.CurrentCulture, compositeFormat, args);
    }

    private async Task SaveVoucherAsync()
    {
        if (!ShouTech.App.Services.AppHost.Permissions.Has(
                _currentJournalId.HasValue
                    ? ShouTech.App.Services.PermCat.Accounting.JournalUpdate
                    : ShouTech.App.Services.PermCat.Accounting.JournalCreate))
        {
            MessageBox.Show(this, T("Vouchers.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (_currentJournalId.HasValue && !_loadedDraft)
        {
            MessageBox.Show(this, T("Vouchers.EntryAlreadySaved"), T("Vouchers.Saved"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            _grid.CommitEdit(DataGridEditingUnit.Cell, true);
            _grid.CommitEdit(DataGridEditingUnit.Row, true);

            var user = ShouTech.App.Services.UsrSession.Current;
            var companyCode = user?.CompanyId;
            var actor = !string.IsNullOrWhiteSpace(user?.Id) ? user.Id : ShouTech.App.Services.AppHost.Session.CurrentUser;
            if (string.IsNullOrWhiteSpace(companyCode))
                throw new InvalidOperationException("There is no active company in the user session.");
            if (string.IsNullOrWhiteSpace(actor))
                throw new InvalidOperationException("Could not determine the current user to save the entry.");
            if (_store is not { } store ||
                _journal is not { } journal)
                throw new InvalidOperationException("The journal save service is not initialized; check the database connection and its settings.");

            if (_dtDate.SelectedDate is not DateTime selectedDate)
                throw new InvalidOperationException("The entry date is required.");
            if (string.IsNullOrWhiteSpace(_storedDocNo))
                throw new InvalidOperationException("Entry Number Required.");
            if (string.IsNullOrWhiteSpace(_txtMemo.Text))
                throw new InvalidOperationException("The entry description is required.");

            var currency = _txtCur.Text.Trim().ToUpperInvariant();
            if (currency.Length != 3 || !currency.All(char.IsAsciiLetter))
                throw new InvalidOperationException("The currency code must consist of three Latin letters.");
            if (!CardStore.LoadCurrencies().Any(c => string.Equals(c.Code, currency, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"Currency '{currency}' is not defined in the currencies master.");
            if (!decimal.TryParse(_txtRate.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out var rate) &&
                !decimal.TryParse(_txtRate.Text, NumberStyles.Number, CultureInfo.InvariantCulture, out rate))
                throw new InvalidOperationException("The exchange rate is invalid.");
            if (rate <= 0)
                throw new InvalidOperationException("The exchange rate must be greater than zero.");
            if (_cbNature.SelectedItem is not ComboBoxItem natureItem ||
                natureItem.Tag is not AccountingTransactionNature declaredNature)
                throw new InvalidOperationException(T("AccountingClassification.NatureRequired"));

            // Blank schedule rows (the trailing next-line row) never persist.
            var entryLines = _lines.Where(l => !IsBlankJrnLine(l)).ToList();
            if (entryLines.Count < 2)
                throw new InvalidOperationException("The entry requires at least two lines.");

            // Options -> Warnings: confirm on save/edit, duplicate
            // account, narration, cost-center imbalance, date.
            if (!ConfirmSaveGate(_currentJournalId.HasValue)) return;
            var journalFacts = entryLines.Select(l => new ShouTech.Domain.JournalLineFact(
                l.AccountCode ?? string.Empty, l.Memo,
                string.IsNullOrWhiteSpace(l.CostCenter) ? _txtCc.Text : l.CostCenter,
                l.Debit, l.Credit));
            if (!ConfirmWarnings(ShouTech.App.Services.WarnGate.JournalWarnings(
                    journalFacts, DateOnly.FromDateTime(selectedDate))))
                return;

            var companyId = await store.ResolveCompanyIdAsync(companyCode);
            var requests = new List<ShouTech.Application.Services.JournalLineRequest>();
            foreach (var line in entryLines)
            {
                if (string.IsNullOrWhiteSpace(line.AccountCode))
                    throw new InvalidOperationException($"The account code is required on line {line.LineNo}.");
                if (line.Debit < 0 || line.Credit < 0 || (line.Debit > 0 && line.Credit > 0) ||
                    (line.Debit == 0 && line.Credit == 0))
                    throw new InvalidOperationException($"Enter exactly one of debit or credit with a positive amount on line {line.LineNo}.");

                var accountId = await store.ResolveAccountIdAsync(companyId, line.AccountCode);
                line.AccountName = await store.ResolveAccountNameAsync(companyId, line.AccountCode);
                var costCenter = string.IsNullOrWhiteSpace(line.CostCenter) ? _txtCc.Text : line.CostCenter;
                requests.Add(new ShouTech.Application.Services.JournalLineRequest(
                    accountId, line.Debit, line.Credit, line.Memo, costCenter));
            }

            if (_currentJournalId.HasValue)
            {
                // Saving an edited draft back: the document number stays the
                // entry's identity; header and lines are replaced atomically
                // under the same validation as a new draft, and the change
                // is written to the journal audit trail.
                await journal.UpdateDraftAsync(
                    companyId,
                    _currentJournalId.Value,
                    DateOnly.FromDateTime(selectedDate),
                    _txtMemo.Text.Trim(),
                    actor,
                    requests,
                    referenceNumber: _txtRefNo.Text,
                    currencyCode: currency,
                    exchangeRate: rate,
                    classificationRequest: new AccountingClassificationRequest(AccountingSourceKind.JournalVoucher, declaredNature));
                WarnDirty = false;
                _editSnapshot = CaptureEditState();
                _loadedDraft = false;
                _btnSave.IsEnabled = false;
                _btnPost.IsEnabled = true;
                _btnReverse.IsEnabled = false;
                SetVoucherReadOnly(true);
                MessageBox.Show(this, FormatLocalized(T("Vouchers.EntryDraftUpdated"), _currentJournalId.Value.ToString("D")), T("Vouchers.Saved"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var id = await journal.CreateDraftAsync(
                companyId,
                DateOnly.FromDateTime(selectedDate),
                _txtMemo.Text.Trim(),
                actor,
                requests,
                referenceNumber: _txtRefNo.Text,
                currencyCode: currency,
                exchangeRate: rate,
                documentNumber: null,
                classificationRequest: new AccountingClassificationRequest(AccountingSourceKind.JournalVoucher, declaredNature));
            WarnDirty = false;
            _currentJournalId = id;
            // Show the number the allocator actually assigned.
            var saved = await journal.FindByIdAsync(companyId, id);
            if (saved is not null && !string.IsNullOrWhiteSpace(saved.DocumentNumber))
            {
                _storedDocNo = LangDirSv.WesternDigits(saved.DocumentNumber);
                _txtDocNo.Text = _storedDocNo;
            }
            _editSnapshot = CaptureEditState();
            _btnSave.IsEnabled = false;
            _btnPost.IsEnabled = true;
            _btnReverse.IsEnabled = false;
            SetVoucherReadOnly(true);
            MessageBox.Show(this, FormatLocalized(T("Vouchers.EntryDraftSaved"), id.ToString("D")), T("Vouchers.Saved"), MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            if (ex is not ShouTech.Domain.AppError)
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "JrnWin.SaveVoucherAsync");
            ReportPersistenceFailure("SaveDraft", ex);
        }
    }

    private async Task PostVoucherAsync()
    {
        if (_journalPosted)
            return;
        if (!ShouTech.App.Services.AppHost.Permissions.Has(
                ShouTech.App.Services.PermCat.Accounting.JournalPost))
        {
            MessageBox.Show(this, T("Vouchers.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            if (!_currentJournalId.HasValue || _loadedDraft)
            {
                // New entry, or a loaded draft with unsaved edits: persist
                // first so posting always acts on what the user sees.
                await SaveVoucherAsync();
                if (!_currentJournalId.HasValue || _loadedDraft)
                    return;
            }

            var user = ShouTech.App.Services.UsrSession.Current;
            var actor = !string.IsNullOrWhiteSpace(user?.Id) ? user.Id : ShouTech.App.Services.AppHost.Session.CurrentUser;
            if (string.IsNullOrWhiteSpace(actor))
                throw new InvalidOperationException("Could not determine the current user to post the entry.");
            if (_journal is not { } journal)
                throw new InvalidOperationException("The journal posting service is not initialized.");

            var budgetWarnings = await journal.PostAsync(_currentJournalId.Value, actor);
            _journalPosted = true;
            _btnSave.IsEnabled = false;
            _btnPost.IsEnabled = false;
            _btnReverse.IsEnabled = true;
            SetVoucherReadOnly(true);
            if (budgetWarnings.Count > 0)
            {
                // Phase B 055: Warn-mode budget overruns post with the
                // entry and are shown to the poster (the durable record
                // is the budget_control_events row the guard wrote).
                var warningText = string.Join(Environment.NewLine, budgetWarnings.Select(w =>
                    Tf("Budget.WarningLine", w.BudgetName, w.Horizon, w.Overage)));
                MessageBox.Show(this,
                    T("Vouchers.EntryPosted") + Environment.NewLine + Environment.NewLine + warningText,
                    T("Budget.WarningTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            else
            {
                MessageBox.Show(this, T("Vouchers.EntryPosted"), T("Vouchers.Posted"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            if (ex is not ShouTech.Domain.AppError)
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "JrnWin.PostVoucherAsync");
            ReportPersistenceFailure("Post", ex);
        }
    }

    /// <summary>Soft delete (SOFT_DELETE_STUDY): the entry moves to the
    /// recycle bin; DocBinSvc reverses its posting effects while it is
    /// binned and reinstates them on restore. The form resets — the
    /// entry no longer exists in working lists.</summary>
    private void DeleteVoucher()
    {
        if (string.Equals(_sourceDocType, "AST-DEP-RUN", StringComparison.OrdinalIgnoreCase))
        {
            OpenDepreciationOrigin();
            ShowInfo("Assets.RunLocked");
            return;
        }
        if (!_currentJournalId.HasValue || _journalReversed)
            return;
        if (!ShouTech.App.Services.AppHost.Permissions.Has(
                ShouTech.App.Services.PermCat.Accounting.JournalReverse))
        {
            MessageBox.Show(this, T("Vouchers.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!AskConfirm("RecycleBin.ConfirmDeleteJournal"))
            return;

        try
        {
            var user = ShouTech.App.Services.UsrSession.Current;
            var actor = !string.IsNullOrWhiteSpace(user?.Id) ? user.Id : ShouTech.App.Services.AppHost.Session.CurrentUser;
            DocBinSvc.SoftDeleteJournal(_currentJournalId.Value, actor ?? "system");
            ShowInfo("RecycleBin.MovedToBin");
            ResetVoucher();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "JrnWin.DeleteVoucher");
            ReportPersistenceFailure("Delete", ex);
        }
    }

    private async Task ReverseVoucherAsync()
    {
        if (string.Equals(_sourceDocType, "AST-DEP-RUN", StringComparison.OrdinalIgnoreCase))
        {
            OpenDepreciationOrigin();
            ShowInfo("Assets.RunLocked");
            return;
        }
        if (_journalReversed || !_currentJournalId.HasValue)
            return;
        if (!AskConfirm("Vouchers.ConfirmReverse"))
            return;

        try
        {
            if (!ShouTech.App.Services.AppHost.Permissions.Has(
                    ShouTech.App.Services.PermCat.Accounting.JournalReverse))
                throw new InvalidOperationException("The current user does not have permission to reverse journal entries (ACC.JOURNAL.REVERSE).");

            var user = ShouTech.App.Services.UsrSession.Current;
            var actor = !string.IsNullOrWhiteSpace(user?.Id) ? user.Id : ShouTech.App.Services.AppHost.Session.CurrentUser;
            if (string.IsNullOrWhiteSpace(actor))
                throw new InvalidOperationException("Could not determine the current user to reverse the entry.");
            if (_journal is not { } journal)
                throw new InvalidOperationException("The journal reversal service is not initialized.");

            // JournalRepository.ReverseAsync creates the compensating posted
            // entry (lines swapped, linked via reversal_of_entry_id), marks
            // this entry Reversed, and writes audit events in one transaction.
            await journal.ReverseAsync(_currentJournalId.Value, actor);
            _journalReversed = true;
            _btnSave.IsEnabled = false;
            _btnPost.IsEnabled = false;
            _btnReverse.IsEnabled = false;
            SetVoucherReadOnly(true);
            ShowInfo("Vouchers.Reversed");
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "JrnWin.ReverseVoucherAsync");
            ReportPersistenceFailure("Reverse", ex);
        }
    }

    private void ReportPersistenceFailure(string operation, Exception exception)
    {
        if (exception is ShouTech.Domain.AppError appError)
        {
            // Coded business blocks (ACC-5005 draft no longer editable,
            // ACC-5007/5008 cost-center rules at posting): the log line
            // carries the real catalog code and the dialog shows the
            // localized catalog message.
            AppHost.Errors.Report(appError.Code, appError, $"JrnWin.{operation}");
            var info = AppHost.Errors.Resolve(appError.Code, appError.Args.ToArray());
            var body = info.Message;
            if (!string.IsNullOrWhiteSpace(info.Hint))
                body += $"{Environment.NewLine}{Environment.NewLine}{info.Hint}";
            body += $"{Environment.NewLine}{Environment.NewLine}(Error {info.Code})";
            MessageBox.Show(this, body, T("Vouchers.SaveFailedTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        const string errorCode = "APP-2010";
        var definition = ShouTech.App.Localization.ErrorCatalog.Resolve(errorCode);
        var context = $"Operation={operation}; Window={GetType().Name}; Company={ShouTech.App.Services.UsrSession.Current?.CompanyId ?? "(none)"}";
        ShouTech.App.Services.AppHost.Logging?.LogError(
            "WindowPersistence",
            $"[{definition.Code}] {definition.Name} | {context} | {exception.Message}",
            exception);
        ShouTech.App.Services.AppHost.Logging?.LogOperation(
            "WindowPersistence",
            "DatabaseOperationFailed",
            $"Code={definition.Code}; {context}; Error={exception.Message}");
        MessageBox.Show(
            this,
            FormatLocalized(T("Vouchers.SaveFailedMsg"), definition.Code, exception.Message),
            T("Vouchers.SaveFailedTitle"),
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }

    private void PopulateNatureOptions()
    {
        _cbNature.Items.Clear();
        var options = new[]
        {
            (AccountingTransactionNature.Sale, "AccountingClassification.Sale"),
            (AccountingTransactionNature.Purchase, "AccountingClassification.Purchase"),
            (AccountingTransactionNature.OtherIncome, "AccountingClassification.OtherIncome"),
            (AccountingTransactionNature.OtherExpense, "AccountingClassification.OtherExpense"),
            (AccountingTransactionNature.InterestIncome, "AccountingClassification.InterestIncome"),
            (AccountingTransactionNature.ForeignExchangeGain, "AccountingClassification.ForeignExchangeGain"),
            (AccountingTransactionNature.ForeignExchangeLoss, "AccountingClassification.ForeignExchangeLoss"),
            (AccountingTransactionNature.Adjustment, "AccountingClassification.Adjustment"),
            (AccountingTransactionNature.InternalTransfer, "AccountingClassification.InternalTransfer")
        };
        foreach (var (nature, key) in options)
            _cbNature.Items.Add(new ComboBoxItem { Content = T(key), Tag = nature });
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("Vouchers.JournalTitle");
        // Headers bind by column identity — index-based assignment
        // would mislabel columns after a chooser reorder.
        _accountCodeColumn.Header = T("Vouchers.AccountCode");
        _accountNameColumn.Header = T("Vouchers.AccountName");
        _debitColumn.Header = T("Vouchers.Debit");
        _creditColumn.Header = T("Vouchers.Credit");
        _costCenterColumn.Header = T("Vouchers.CostCenter");
        _memoColumn.Header = T("Vouchers.Memo");
        foreach (var item in _cbNature.Items.OfType<ComboBoxItem>())
        {
            var key = item.Tag switch
            {
                AccountingTransactionNature.Sale => "AccountingClassification.Sale",
                AccountingTransactionNature.Purchase => "AccountingClassification.Purchase",
                AccountingTransactionNature.OtherIncome => "AccountingClassification.OtherIncome",
                AccountingTransactionNature.OtherExpense => "AccountingClassification.OtherExpense",
                AccountingTransactionNature.InterestIncome => "AccountingClassification.InterestIncome",
                AccountingTransactionNature.ForeignExchangeGain => "AccountingClassification.ForeignExchangeGain",
                AccountingTransactionNature.ForeignExchangeLoss => "AccountingClassification.ForeignExchangeLoss",
                AccountingTransactionNature.Adjustment => "AccountingClassification.Adjustment",
                AccountingTransactionNature.InternalTransfer => "AccountingClassification.InternalTransfer",
                _ => "AccountingClassification.Nature"
            };
            item.Content = T(key);
        }
        RefreshLocalizedContent(Content as DependencyObject);
        RefreshBalances();
    }

    // ------------------------------------------------------------------
    // Account entry (owner grid spec item 5, mirroring the material
    // entry of item 3): committing the ACCOUNT cell resolves the
    // typed code or (partial) name immediately when unambiguous
    // (AccRepo.MatchAccount over postable accounts); otherwise the
    // chart of accounts opens as the search window, pre-filtered.
    // ------------------------------------------------------------------

    private void AttachAccountSuggestions(object? sender, DataGridPreparingCellForEditEventArgs e)
    {
        if (!ReferenceEquals(e.Column, _accountNameColumn)
            || e.EditingElement is not TextBox editor
            || e.Row.Item is not JrnLineVm line)
            return;

        _accountSuggest?.Detach();
        _accountSuggest = new LookupSuggest<AccRepo.AccRec>(
            editor,
            query => Task.Run<IReadOnlyList<AccRepo.AccRec>>(() =>
            {
                IReadOnlyList<AccRepo.AccRec> accounts;
                lock (_accountLookupLock)
                {
                    _accountLookupCache ??= AccRepo.LoadAll()
                        .Where(account => string.Equals(account.PostingMode, "Postable", StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    accounts = _accountLookupCache;
                }
                return LookupSearch.Rank(
                    accounts,
                    query,
                    account => $"{account.Code} {account.Name} {account.NameEn}",
                    account => account.Code,
                    take: 8);
            }),
            account => $"{AccountDisplayName(account)}  |  {account.Code}",
            account =>
            {
                var displayName = AccountDisplayName(account);
                ApplyAccount(line, account.Code, account, displayName);
                editor.Text = displayName;
            },
            query => ContextSearch.Account(this, query, account =>
            {
                var displayName = AccountDisplayName(account);
                ApplyAccount(line, account.Code, account, displayName);
                editor.Text = displayName;
            }));
    }

    private void OnCellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit) return;
        WarnDirty = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (e.Row.Item is JrnLineVm line && ReferenceEquals(e.Column, _accountNameColumn))
                ResolveAccountEntry(line);
            RefreshBalances();
        }));
    }

    private static bool IsBlankJrnLine(JrnLineVm line)
        => string.IsNullOrWhiteSpace(line.AccountCode)
           && string.IsNullOrWhiteSpace(line.AccountName)
           && line.Debit == 0 && line.Credit == 0
           && string.IsNullOrWhiteSpace(line.Memo);

    private void ResolveAccountEntry(JrnLineVm line)
    {
        var text = line.AccountName?.Trim() ?? string.Empty;
        if (text.Length == 0)
            return;
        if (string.Equals(text, line.LastAccountText, StringComparison.Ordinal))
            return;
        line.LastAccountText = text;

        var match = AccRepo.MatchAccount(text);
        if (match is { Kind: AccRepo.AccountMatchKind.Exact or AccRepo.AccountMatchKind.UniquePartial, Account: not null })
        {
            ApplyAccount(line, match.Account.Code, match.Account);
            return;
        }

        var pick = CoaWin.ShowPicker(this, text);
        if (pick is not null)
        {
            ApplyAccount(line, pick.Code, null, pick.DisplayName);
        }
        else if (string.IsNullOrWhiteSpace(line.AccountName))
        {
            _lblStatus.Text = FormatLocalized(T("Vouchers.AccountNotMatched"), text);
        }
    }

    private static void ApplyAccount(JrnLineVm line, string code, AccRepo.AccRec? account, string? displayName = null)
    {
        line.AccountCode = code;
        line.AccountName = displayName ?? (account is null ? line.AccountName : AccountDisplayName(account));
        line.LastAccountText = line.AccountName;
    }

    private static string AccountDisplayName(AccRepo.AccRec account)
        => string.Equals(App.CurrentLanguageCode, "ar", StringComparison.OrdinalIgnoreCase)
            ? (!string.IsNullOrWhiteSpace(account.Name) ? account.Name : account.NameEn)
            : (!string.IsNullOrWhiteSpace(account.NameEn) ? account.NameEn : account.Name);

    // ------------------------------------------------------------------
    // Optional columns (spec item 4): CostCenter + Memo via the
    // shared ColChsWin; per-user persistence through WinPref.
    // ------------------------------------------------------------------

    private sealed record OptionalColumn(string Key, DataGridColumn Column, string HeaderKey);

    private List<OptionalColumn> OptionalColumns() => new()
    {
        new("CostCenter", _costCenterColumn, "Vouchers.CostCenter"),
        new("Memo", _memoColumn, "Vouchers.Memo"),
    };

    private static string ColumnScope()
    {
        var user = AppState.CurrentUser?.Username ?? "anonymous";
        var company = AppState.CurrentCompanyCode ?? "no-company";
        return $"{company}/{user}/Vch:JrnWin";
    }

    private void ApplySavedColumnLayout()
    {
        var saved = WinPref.LoadReportColumns(ColumnScope());
        if (saved is null || saved.Count == 0)
            return;
        var optionals = OptionalColumns();
        foreach (var rec in saved)
        {
            var opt = optionals.FirstOrDefault(o => string.Equals(o.Key, rec.Key, StringComparison.Ordinal));
            if (opt is null)
                continue;
            opt.Column.Visibility = rec.Visible ? Visibility.Visible : Visibility.Collapsed;
            opt.Column.DisplayIndex = 4 + Math.Max(0, rec.Order);
            if (rec.Width is >= 30 and <= 600)
                opt.Column.Width = new DataGridLength(rec.Width);
        }
    }

    private void OnColumnsClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var optionals = OptionalColumns();
            var items = optionals
                .OrderBy(o => o.Column.DisplayIndex)
                .Select(o => new ColChsWin.Item
                {
                    Key = o.Key,
                    Header = T(o.HeaderKey),
                    Visible = o.Column.Visibility == Visibility.Visible,
                    Locked = false
                })
                .ToList();
            var win = new ColChsWin(items) { Owner = this };
            if (win.ShowDialog() != true || win.Result is null)
                return;

            var recs = new List<WinPref.ColumnRec>();
            for (var i = 0; i < win.Result.Count; i++)
            {
                var chosen = win.Result[i];
                var opt = optionals.First(o => string.Equals(o.Key, chosen.Key, StringComparison.Ordinal));
                opt.Column.Visibility = chosen.Visible ? Visibility.Visible : Visibility.Collapsed;
                opt.Column.DisplayIndex = 4 + i;
                recs.Add(new WinPref.ColumnRec
                {
                    Key = opt.Key,
                    Visible = chosen.Visible,
                    Order = i,
                    Width = opt.Column.ActualWidth > 0 ? opt.Column.ActualWidth : opt.Column.Width.Value
                });
            }
            WinPref.SaveReportColumns(ColumnScope(), recs);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "JrnWin.OnColumnsClick");
        }
    }

    private static void RefreshLocalizedContent(DependencyObject? parent)
    {
        if (parent == null) return;
        if (parent is Button button && button.Tag is string bKey)
            button.Content = T(bKey);
        if (parent is TextBlock tb && tb.Tag is string tKey)
            tb.Text = T(tKey);
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            RefreshLocalizedContent(VisualTreeHelper.GetChild(parent, i));
    }


    private static void StyleButton(Button btn, string key)
    {
        btn.Content = T(key);
        btn.Margin = new Thickness(0, 0, 8, 0);
        btn.MinWidth = VisuId.ButtonMinWidth;
        btn.Tag = key;
        btn.SetResourceReference(StyleProperty, "VisuButtonStyle");
    }

    private static DataGridTextColumn TextCol(string path, double width, bool readOnly = false)
        => new()
        {
            Binding = new Binding(path) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
            Width = width,
            IsReadOnly = readOnly
        };

    /// <summary>
    /// Prints the current voucher on an A4 page, following the same visual
    /// print pattern as <see cref="ShouTech.App.Services.InvPrn"/> for invoices.
    /// Print rendering is paper output (white page), not window styling.
    /// </summary>
    private void PrintVoucher()
    {
        var page = BuildPrintPage();
        var paginator = new SinglePagePaginator(page);
        var dlg = new PrintDialog();
        // Options-governed print behaviour (§3.3): default printer +
        // the per-user voucher copy count.
        PrintSetSvc.ApplyDialogSettings(dlg, UsrPref.Load().PrintVoucherCopies);
        PrintSetSvc.ApplyTargetPageSetup(dlg, PrnTgts.JournalVoucher.Key);
        if (dlg.ShowDialog() == true)
            dlg.PrintDocument(paginator, string.IsNullOrWhiteSpace(_storedDocNo) ? T("Vouchers.JournalTitle") : _storedDocNo);
    }

    private Border BuildPrintPage()
    {
        var root = new Border
        {
            Background = Brushes.White,
            Padding = new Thickness(40),
            Width = 794,
            Height = 1123
        };
        var stack = new StackPanel();
        root.Child = stack;

        stack.Children.Add(new TextBlock
        {
            Text = CurrentCompanyDisplay,
            FontSize = 18,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(0x1F, 0x4E, 0x79))
        });
        stack.Children.Add(new TextBlock
        {
            Text = T("Vouchers.JournalTitle"),
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 4, 0, 10)
        });

        void Meta(string labelKey, string value)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 3) };
            row.Children.Add(new TextBlock { Text = T(labelKey) + ": ", FontWeight = FontWeights.SemiBold, FontSize = 12 });
            row.Children.Add(new TextBlock { Text = value, FontSize = 12 });
            stack.Children.Add(row);
        }

        Meta("Vouchers.VoucherNo", _storedDocNo);
        Meta("Vouchers.Date", (_dtDate.SelectedDate ?? DateTime.Today).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Meta("Vouchers.RefNo", _txtRefNo.Text.Trim());
        Meta("Vouchers.Currency", _txtCur.Text.Trim());
        Meta("Vouchers.Memo", _txtMemo.Text.Trim());

        var table = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        foreach (var (width, _) in new[] { (36, 0), (110, 0), (200, 0), (90, 0), (90, 0), (100, 0), (140, 0) })
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });

        void Cell(int row, int col, string text, bool bold = false)
        {
            var tb = new TextBlock
            {
                Text = text,
                FontSize = 11,
                FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
                Margin = new Thickness(3, 2, 3, 2),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetRow(tb, row);
            Grid.SetColumn(tb, col);
            table.Children.Add(tb);
        }

        table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Cell(0, 0, "#", true);
        Cell(0, 1, T("Vouchers.AccountCode"), true);
        Cell(0, 2, T("Vouchers.AccountName"), true);
        Cell(0, 3, T("Vouchers.Debit"), true);
        Cell(0, 4, T("Vouchers.Credit"), true);
        Cell(0, 5, T("Vouchers.CostCenter"), true);
        Cell(0, 6, T("Vouchers.Memo"), true);

        var rowIndex = 1;
        foreach (var line in _lines)
        {
            table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Cell(rowIndex, 0, line.LineNo.ToString(CultureInfo.InvariantCulture));
            Cell(rowIndex, 1, line.AccountCode);
            Cell(rowIndex, 2, line.AccountName);
            Cell(rowIndex, 3, line.Debit == 0 ? "" : CompanyNumberFormat.FormatMoney(line.Debit, CultureInfo.CurrentCulture));
            Cell(rowIndex, 4, line.Credit == 0 ? "" : CompanyNumberFormat.FormatMoney(line.Credit, CultureInfo.CurrentCulture));
            Cell(rowIndex, 5, line.CostCenter);
            Cell(rowIndex, 6, line.Memo);
            rowIndex++;
        }

        table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Cell(rowIndex, 2, T("Vouchers.TotalDebit") + " / " + T("Vouchers.TotalCredit"), true);
        Cell(rowIndex, 3, CompanyNumberFormat.FormatMoney(_lines.Sum(l => l.Debit), CultureInfo.CurrentCulture), true);
        Cell(rowIndex, 4, CompanyNumberFormat.FormatMoney(_lines.Sum(l => l.Credit), CultureInfo.CurrentCulture), true);

        stack.Children.Add(table);
        return root;
    }

    /// <summary>Single-page paginator, mirroring the one inside InvPrn.</summary>
    private sealed class SinglePagePaginator : DocumentPaginator
    {
        private readonly FrameworkElement _page;
        public SinglePagePaginator(FrameworkElement page) => _page = page;
        public override bool IsPageCountValid => true;
        public override int PageCount => 1;
        public override Size PageSize { get; set; } = new(794, 1123);
        public override IDocumentPaginatorSource Source => null!;
        public override DocumentPage GetPage(int pageNumber)
        {
            _page.Measure(PageSize);
            _page.Arrange(new Rect(PageSize));
            _page.UpdateLayout();
            return new DocumentPage(_page);
        }
    }

    private sealed class JrnLineVm : INotifyPropertyChanged
    {
        private int _lineNo;
        private string _accCode = "", _accName = "", _costCenter = "", _memo = "";
        private decimal _debit, _credit;

        public int LineNo { get => _lineNo; set { _lineNo = value; OnChanged(); } }
        public string AccountCode { get => _accCode; set { _accCode = value; OnChanged(); } }

        /// <summary>UI state only (never persisted): the last typed
        /// account text the entry matcher already processed.</summary>
        public string? LastAccountText { get; set; }
        public string AccountName { get => _accName; set { _accName = value; OnChanged(); } }
        public string CostCenter { get => _costCenter; set { _costCenter = value; OnChanged(); } }
        public string Memo { get => _memo; set { _memo = value; OnChanged(); } }

        public decimal Debit { get => _debit; set { _debit = value; OnChanged(nameof(DebitText)); } }
        public decimal Credit { get => _credit; set { _credit = value; OnChanged(nameof(CreditText)); } }

        public string DebitText
        {
            get => _debit == 0 ? "" : CompanyNumberFormat.FormatMoney(_debit, CultureInfo.CurrentCulture);
            set { if (decimal.TryParse(value, NumberStyles.Any, CultureInfo.CurrentCulture, out var v) || decimal.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out v)) Debit = v; else Debit = 0; }
        }

        public string CreditText
        {
            get => _credit == 0 ? "" : CompanyNumberFormat.FormatMoney(_credit, CultureInfo.CurrentCulture);
            set { if (decimal.TryParse(value, NumberStyles.Any, CultureInfo.CurrentCulture, out var v) || decimal.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out v)) Credit = v; else Credit = 0; }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
