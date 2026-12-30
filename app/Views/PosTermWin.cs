using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using ShouTech.App.Interaction;
using ShouTech.App.Services;
using ShouTech.Domain;

namespace ShouTech.App.Views;

/// <summary>
/// POS terminal definition (POS family P1, owner workstream
/// 2026-11-24): the terminal-definition window — a named
/// point-of-sale station
/// bound to its warehouse, cash + card/bank GL accounts, drawer,
/// receipt printer, walk-in default customer, price level and
/// permitted users (migration 119 completed the field set).
/// Replaces the generic definition-editor route for
/// POS.DefinePOS with a dedicated, complete-pillars window:
/// every field persists to pos_terminals through PosTermRepo,
/// sessions resolve the terminal's warehouse from here
/// (PosRepository.GetTerminalWarehouseIdAsync), and the session
/// window enforces the permitted-users list when opening.
/// </summary>
public sealed class PosTermWin : BaseWin
{
    protected override string? ScheduleTintName => "Heather";

    private readonly List<(TextBlock Label, string Key)> _labels = new();
    private readonly List<(DataGridColumn Column, string Key)> _headers = new();

    private readonly DataGrid _grid = new();
    private readonly TextBox _code = new();
    private readonly TextBox _nameEn = new();
    private readonly TextBox _nameAr = new();
    private readonly ComboBox _warehouse = new() { IsEditable = true };
    private readonly ComboBox _cashAccount = new() { IsEditable = true };
    private readonly ComboBox _bankAccount = new() { IsEditable = true };
    private readonly TextBox _drawer = new();
    private readonly TextBox _printer = new();
    private readonly TextBox _customer = new();
    private readonly ComboBox _priceLevel = new() { IsEditable = true };
    private readonly ComboBox _receiptPrinter = new() { IsEditable = true };
    private readonly ComboBox _drawerPrinter = new() { IsEditable = true };
    private readonly ComboBox _barcodePrinter = new() { IsEditable = true };
    private readonly TextBox _receiptWidth = new() { Text = "80" };
    private readonly CheckBox _autoPrint = new() { IsChecked = true };
    private readonly CheckBox _directPrint = new() { IsChecked = true };
    private readonly CheckBox _drawerOnCash = new() { IsChecked = true };
    private readonly CheckBox _custDisplay = new();
    private readonly TextBox _custDisplayText = new();
    private readonly TabItem _tabHardware = new();
    private readonly TextBox _users = new();
    private readonly ComboBox _salesKind = new() { IsEditable = true };
    private readonly ComboBox _closingAccount = new() { IsEditable = true };
    private readonly TextBox _currency = new();
    private readonly ComboBox _custGroup = new() { IsEditable = true };
    private readonly ComboBox _saleDesign = new() { IsEditable = true };
    private readonly ComboBox _returnDesign = new() { IsEditable = true };
    private readonly ComboBox _giftDesign = new() { IsEditable = true };
    private readonly ComboBox _returnKind = new();
    private readonly ComboBox _exchangeKind = new() { IsEditable = true };
    private readonly CheckBox _protection = new() { IsChecked = true };
    private readonly TextBox _autoLock = new() { Text = "0" };
    private readonly TabItem _tabOptions = new();
    private readonly TabItem _tabTasks = new();
    private readonly TabItem _tabPricing = new();
    private readonly CheckBox _active = new() { IsChecked = true };
    private readonly PasswordBox _entryPassword = new();
    private readonly PasswordBox _entryPasswordConfirm = new();
    private readonly CheckBox _clearEntryPassword = new();
    // L6: per-terminal task rail + touch surface.
    private readonly DataGrid _taskGrid = new();
    private readonly System.Collections.ObjectModel.ObservableCollection<TaskRow> _taskRows = new();
    private readonly TextBox _touchWidth = new();
    private readonly TextBox _touchHeight = new();
    private readonly CheckBox _touchImages = new() { IsChecked = true };
    private readonly CheckBox _touchStock = new() { IsChecked = true };
    private readonly TextBlock _statusBar = new();
    private readonly Button _newButton = new();
    private readonly Button _editButton = new();
    private readonly TextBlock _patternLabel = new();
    private readonly CheckBox _touchEnabled = new() { IsChecked = true };
    private readonly CheckBox _showGroups = new();
    private readonly Button _customizeButton = new();
    private readonly Button _fieldsButton = new();
    private readonly Button _designButton = new();
    private readonly TextBox _itemsLabel = new() { IsReadOnly = true, BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent };
    private List<string> _assignedItems = new();
    private bool _showCustomerField = true;
    private bool _showRepField = true;
    private bool _showDiscountField = true;
    private readonly Button _saveButton = new();
    private readonly Button _deleteButton = new();
    private readonly Button _refreshButton = new();
    private readonly Button _closeButton = new();

    private List<PosTermRepo.PosTermRec> _terminals = new();
    private PosTermRepo.PosTermRec? _current;

    public PosTermWin()
    {
        Width = 980;
        Height = 620;
        MinWidth = 660;
        MinHeight = 360;
        BuildUi();
        Loaded += (_, _) => RefreshList();
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12) };
        root.Children.Add(F2Ui.StatusBar(_statusBar));

        F2Ui.StyleButton(_newButton, "Common.New");
        F2Ui.StyleButton(_editButton, "Common.Edit");
        F2Ui.StyleButton(_saveButton, "Common.Save");
        F2Ui.StyleButton(_deleteButton, "Common.Delete");
        F2Ui.StyleButton(_refreshButton, "Common.Refresh");
        F2Ui.StyleButton(_closeButton, "Common.Close");
        _newButton.Click += (_, _) => NewRecord();
        _editButton.Click += (_, _) =>
        {
            if (_current is not null) LoadRecord(_current);
            _nameEn.Focus();
            _nameEn.SelectAll();
        };
        _saveButton.Click += (_, _) => SaveRecord();
        _deleteButton.Click += (_, _) => DeleteRecord();
        _refreshButton.Click += (_, _) => RefreshList();
        _closeButton.Click += (_, _) => Close();
        // Enter in the terminal code loads that terminal's row.
        AttachEnterAction(_code, () =>
        {
            var row = _terminals.FirstOrDefault(x => string.Equals(
                x.Code, _code.Text.Trim(), StringComparison.OrdinalIgnoreCase));
            if (row is not null)
                SelectGridRow(_grid, row);
        });
        root.Children.Add(F2Ui.BottomBar(_newButton, _editButton, _saveButton, _deleteButton, _refreshButton, _closeButton));

        var content = new DockPanel();

        F2Ui.ConfigureGrid(_grid);
        DataGridTableBehavior.SetShowRowNumbers(_grid, true);
        _grid.IsReadOnly = true;
        _grid.Columns.Add(F2Ui.TextCol(_headers, "PosTerm.Code", nameof(PosTermRepo.PosTermRec.Code), 90));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "PosTerm.Name", nameof(PosTermRepo.PosTermRec.NameEn), 170));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "PosTerm.Warehouse", nameof(PosTermRepo.PosTermRec.WarehouseCode), 100));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "PosTerm.CashAccount", nameof(PosTermRepo.PosTermRec.CashAccountCode), 120));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "PosTerm.BankAccount", nameof(PosTermRepo.PosTermRec.BankAccountCode), 120));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "PosTerm.PriceLevel", nameof(PosTermRepo.PosTermRec.PriceLevel), 100));
        _grid.SelectionChanged += (_, _) =>
        {
            if (_grid.SelectedItem is PosTermRepo.PosTermRec rec)
                LoadRecord(rec);
        };
        DockPanel.SetDock(_patternLabel, Dock.Top);
        _patternLabel.Margin = new Thickness(2, 0, 2, 4);
        _patternLabel.FontWeight = FontWeights.Bold;
        content.Children.Add(_patternLabel);
        DockPanel.SetDock(_grid, Dock.Top);
        _grid.Height = 170;
        content.Children.Add(_grid);

        // Tabs (owner POS-definition video, legible tabs only):
        // point options / tasks / buying & pricing. Existing
        // fields grouped, plus returns/exchange invoice bindings
        // and protection-screen options (migration 190).
        var form = F2Ui.CreateFormGrid(3);
        form.Margin = new Thickness(0, 8, 0, 4);
        F2Ui.AddField(_labels, form, 0, 0, "PosTerm.Code", _code);
        F2Ui.AddField(_labels, form, 0, 1, "PosTerm.Name", _nameEn);
        F2Ui.AddField(_labels, form, 0, 2, "PosTerm.NameAr", _nameAr);
        F2Ui.AddField(_labels, form, 1, 0, "PosTerm.Warehouse", _warehouse);
        F2Ui.AddField(_labels, form, 1, 1, "PosTerm.CashAccount", _cashAccount);
        F2Ui.AddField(_labels, form, 1, 2, "PosTerm.BankAccount", _bankAccount);
        F2Ui.AddField(_labels, form, 2, 0, "PosTerm.Drawer", _drawer);
        F2Ui.AddField(_labels, form, 2, 1, "PosTerm.Printer", _printer);
        F2Ui.AddField(_labels, form, 2, 2, "PosTerm.Active", _active);
        // Double-click opens the party search (customers are
        // parties under the canonical model) and fills the code.
        _customer.MouseDoubleClick += (_, _) =>
        {
            var picker = new PartySearchWin { Owner = this };
            if (picker.ShowDialog() == true && !string.IsNullOrWhiteSpace(picker.SelectedPartyCode))
                _customer.Text = picker.SelectedPartyCode;
        };
        F2Ui.AddField(_labels, form, 3, 0, "PosTerm.DefaultCustomer", _customer);
        F2Ui.AddField(_labels, form, 3, 1, "PosTerm.PermittedUsers", _users);
        // P4 bindings: document kinds the point issues (sales /
        // returns / exchange invoices), the separate closing
        // account, per-point print designs.
        _salesKind.ItemsSource = new[] { "POS", "SAL" };
        _returnKind.ItemsSource = new[] { "SRT" };
        _exchangeKind.ItemsSource = new[] { "POS", "SAL" };
        F2Ui.AddField(_labels, form, 3, 2, "PosTerm.SalesDocKind", _salesKind);
        F2Ui.AddField(_labels, form, 4, 0, "PosTerm.ReturnDocKind", _returnKind);
        F2Ui.AddField(_labels, form, 4, 1, "PosTerm.ExchangeDocKind", _exchangeKind);
        F2Ui.AddField(_labels, form, 4, 2, "PosTerm.ClosingAccount", _closingAccount);
        F2Ui.AddField(_labels, form, 5, 0, "PosTerm.SaleDesign", _saleDesign);
        F2Ui.AddField(_labels, form, 5, 1, "PosTerm.ReturnDesign", _returnDesign);
        F2Ui.AddField(_labels, form, 5, 2, "PosTerm.GiftDesign", _giftDesign);
        F2Ui.AddField(_labels, form, 6, 0, "PosTerm.ProtectionEnabled", _protection);
        F2Ui.AddField(_labels, form, 6, 1, "PosTerm.ProtectionAutoLock", _autoLock);
        F2Ui.StyleButton(_designButton, "PosTerm.PosInvoiceDesign");
        // «تصميم فاتورة البيع لنقاط البيع»: the unified designer
        // bound to the POS sales invoice/receipt type (own .stpor
        // extension, encrypted portable design, posReceiptRoll80
        // sample); the chosen design drives POS printing through
        // InvPrn.PrintPosReceipt. No duplicate POS designer.
        _designButton.Click += (_, _) =>
            ShouTech.App.Services.WindowActivator.ShowModeless(new PrnDesWin(PrnTgts.PosReceipt), this);
        F2Ui.AddField(_labels, form, 6, 2, "PosTerm.PosInvoiceDesign", _designButton);
        F2Ui.AddField(_labels, form, 7, 0, "PosTerm.EntryPassword", _entryPassword);
        F2Ui.AddField(_labels, form, 7, 1, "PosTerm.EntryPasswordConfirm", _entryPasswordConfirm);
        F2Ui.AddField(_labels, form, 7, 2, "PosTerm.ClearEntryPassword", _clearEntryPassword);

        var pricingForm = F2Ui.CreateFormGrid(3);
        pricingForm.Margin = new Thickness(0, 8, 0, 4);
        F2Ui.AddField(_labels, pricingForm, 0, 0, "PosTerm.PriceLevel", _priceLevel);
        F2Ui.AddField(_labels, pricingForm, 0, 1, "PosTerm.Currency", _currency);
        F2Ui.AddField(_labels, pricingForm, 0, 2, "PosTerm.CustomerGroup", _custGroup);

        var touchForm = F2Ui.CreateFormGrid(3);
        touchForm.Margin = new Thickness(0, 8, 0, 4);
        F2Ui.AddField(_labels, touchForm, 0, 0, "PosTerm.TouchButtonWidth", _touchWidth);
        F2Ui.AddField(_labels, touchForm, 0, 1, "PosTerm.TouchButtonHeight", _touchHeight);
        F2Ui.AddField(_labels, touchForm, 0, 2, "PosTerm.TouchShowImages", _touchImages);
        F2Ui.AddField(_labels, touchForm, 1, 0, "PosTerm.TouchShowStock", _touchStock);
        F2Ui.AddField(_labels, touchForm, 1, 1, "PosTerm.TouchEnabled", _touchEnabled);
        F2Ui.AddField(_labels, touchForm, 1, 2, "PosTerm.ShowItemGroups", _showGroups);
        F2Ui.StyleButton(_customizeButton, "PosTerm.CustomizeItems");
        _customizeButton.Click += (_, _) => CustomizeItems();
        F2Ui.AddField(_labels, touchForm, 2, 0, "PosTerm.CustomizeItems", _customizeButton);
        F2Ui.StyleButton(_fieldsButton, "PosTerm.PosFields");
        _fieldsButton.Click += (_, _) => EditPosFields();
        F2Ui.AddField(_labels, touchForm, 2, 1, "PosTerm.PosFields", _fieldsButton);
        F2Ui.AddField(_labels, touchForm, 2, 2, "PosTerm.CustomizeItems", _itemsLabel);

        F2Ui.ConfigureGrid(_taskGrid);
        DataGridTableBehavior.SetShowRowNumbers(_taskGrid, true);
        _taskGrid.ItemsSource = _taskRows;
        _taskGrid.Columns.Add(F2Ui.TextCol(_headers, "PosTerm.TaskOperation", nameof(TaskRow.OperationKey), 130));
        _taskGrid.Columns.Add(F2Ui.TextCol(_headers, "PosTerm.TaskShortcut", nameof(TaskRow.Shortcut), 110));
        _taskGrid.Columns.Add(F2Ui.TextCol(_headers, "PosTerm.TaskGroup", nameof(TaskRow.GroupKey), 110));
        _taskGrid.Columns.Add(F2Ui.TextCol(_headers, "PosTerm.TaskColour", nameof(TaskRow.Colour), 110));
        _taskGrid.Columns.Add(F2Ui.TextCol(_headers, "PosTerm.TaskSortOrder", nameof(TaskRow.SortOrder), 90, numeric: true));
        var visibleCol = new DataGridCheckBoxColumn
        {
            Header = T("PosTerm.TaskVisible"),
            Binding = new System.Windows.Data.Binding(nameof(TaskRow.IsVisible)),
            Width = 80
        };
        _headers.Add((visibleCol, "PosTerm.TaskVisible"));
        _taskGrid.Columns.Add(visibleCol);
        _taskGrid.IsReadOnly = false;
        foreach (var column in _taskGrid.Columns)
            column.IsReadOnly = (column as DataGridTextColumn)?.Binding is System.Windows.Data.Binding b
                && b.Path?.Path == nameof(TaskRow.OperationKey);
        _taskGrid.Height = 200;

        var tasksPanel = new DockPanel();
        DockPanel.SetDock(touchForm, Dock.Top);
        tasksPanel.Children.Add(touchForm);
        tasksPanel.Children.Add(_taskGrid);

        var hardwareForm = F2Ui.CreateFormGrid(3);
        hardwareForm.Margin = new Thickness(0, 8, 0, 4);
        F2Ui.AddField(_labels, hardwareForm, 0, 0, "PosTerm.Printer", _receiptPrinter);
        F2Ui.AddField(_labels, hardwareForm, 0, 1, "PosTerm.DrawerPrinter", _drawerPrinter);
        F2Ui.AddField(_labels, hardwareForm, 0, 2, "PosTerm.BarcodePrinter", _barcodePrinter);
        F2Ui.AddField(_labels, hardwareForm, 1, 0, "PosTerm.ReceiptWidthMm", _receiptWidth);
        F2Ui.AddField(_labels, hardwareForm, 1, 1, "PosTerm.AutoPrintReceipt", _autoPrint);
        F2Ui.AddField(_labels, hardwareForm, 1, 2, "PosTerm.DirectPrint", _directPrint);
        F2Ui.AddField(_labels, hardwareForm, 2, 0, "PosTerm.OpenDrawerOnCash", _drawerOnCash);
        F2Ui.AddField(_labels, hardwareForm, 2, 1, "PosTerm.CustomerDisplay", _custDisplay);
        F2Ui.AddField(_labels, hardwareForm, 2, 2, "PosTerm.CustomerDisplayText", _custDisplayText);
        _tabHardware.Content = hardwareForm;

        _tabOptions.Content = new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _tabTasks.Content = tasksPanel;
        _tabPricing.Content = pricingForm;
        var tabs = new TabControl();
        tabs.Items.Add(_tabOptions);
        tabs.Items.Add(_tabTasks);
        tabs.Items.Add(_tabPricing);
        tabs.Items.Add(_tabHardware);
        content.Children.Add(tabs);

        root.Children.Add(content);
        Content = root;
        ApplyLocalizedText();
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("PosTerm.Title");
        _tabOptions.Header = T("PosTerm.TabOptions");
        _tabTasks.Header = T("PosTerm.TabTasks");
        _tabPricing.Header = T("PosTerm.TabBuyingPricing");
        _tabHardware.Header = T("PosTerm.TabHardwarePrint");
        _patternLabel.Text = T("PosTerm.PatternList");
        UpdateItemsLabel();
        F2Ui.ApplyTexts(_labels, _headers, new[] { _newButton, _editButton, _saveButton, _deleteButton, _refreshButton, _closeButton, _customizeButton, _fieldsButton, _designButton }, T);
    }

    private void UpdateItemsLabel()
        => _itemsLabel.Text = T("PosTerm.ItemsAssigned")
            .Replace("{0}", _assignedItems.Count.ToString(System.Globalization.CultureInfo.CurrentCulture), StringComparison.Ordinal);

    /// <summary>Customize items: pick the point's touch
    /// assortment (empty = whole catalog). Saved with the
    /// terminal definition.</summary>
    private void CustomizeItems()
    {
        var picked = SerWin.PickItems(this, string.Empty);
        if (picked.Count == 0) return;
        _assignedItems = picked.Select(m => m.Code).ToList();
        UpdateItemsLabel();
    }

    /// <summary>POS-fields button: which fields the till shows
    /// (customer / sales rep / discount), saved with the touch
    /// options.</summary>
    private void EditPosFields()
    {
        var dlg = new Window
        {
            Title = T("PosTerm.PosFields"),
            Owner = this,
            Width = 380,
            Height = 300,
            MinWidth = 320,
            MinHeight = 260,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            FlowDirection = FlowDirection
        };
        var panel = new StackPanel { Margin = new Thickness(16) };
        var customer = new CheckBox { Content = T("PosTerm.ShowCustomerField"), IsChecked = _showCustomerField, Margin = new Thickness(0, 0, 0, 10) };
        var rep = new CheckBox { Content = T("PosTerm.ShowRepField"), IsChecked = _showRepField, Margin = new Thickness(0, 0, 0, 10) };
        var discount = new CheckBox { Content = T("PosTerm.ShowDiscountField"), IsChecked = _showDiscountField, Margin = new Thickness(0, 0, 0, 16) };
        panel.Children.Add(customer);
        panel.Children.Add(rep);
        panel.Children.Add(discount);
        var ok = new Button { Content = T("Common.Save"), MinWidth = 100, Height = 36 };
        FlowAlign.End(ok);
        ok.Click += (_, _) =>
        {
            _showCustomerField = customer.IsChecked == true;
            _showRepField = rep.IsChecked == true;
            _showDiscountField = discount.IsChecked == true;
            dlg.DialogResult = true;
            dlg.Close();
        };
        panel.Children.Add(ok);
        dlg.Content = panel;
        dlg.ShowDialog();
    }

    private void RefreshList()
    {
        try
        {
            _terminals = PosTermRepo.LoadAll();
            _grid.ItemsSource = null;
            _grid.ItemsSource = _terminals;
            var keep = _current is null
                ? null
                : _terminals.FirstOrDefault(t => t.Id == _current.Id);
            if (keep is not null)
                SelectGridRow(_grid, keep);
            else
                SelectFirstGridRow(_grid);
            _statusBar.Text = _terminals.Count.ToString(System.Globalization.CultureInfo.CurrentCulture);

            _warehouse.ItemsSource = MatRepo.LoadAllWarehouses()
                .Select(w => w.Code.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .ToList();
            var accounts = AccRepo.LoadAll()
                .OrderBy(a => a.Code, StringComparer.Ordinal)
                .Select(a => a.Code)
                .ToList();
            _cashAccount.ItemsSource = accounts;
            _bankAccount.ItemsSource = accounts;
            _closingAccount.ItemsSource = accounts;
            _priceLevel.ItemsSource = PosTermRepo.LoadPriceLevels();
            var designs = PosTermRepo.LoadDesignNames();
            _saleDesign.ItemsSource = designs;
            _returnDesign.ItemsSource = designs;
            _giftDesign.ItemsSource = designs;
            _custGroup.ItemsSource = PosTermRepo.LoadCustomerGroups();
            var printers = CashDrawerService.GetInstalledPrinters();
            _receiptPrinter.ItemsSource = printers;
            _drawerPrinter.ItemsSource = printers;
            _barcodePrinter.ItemsSource = printers;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosTermWin.RefreshList");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void NewRecord()
    {
        _current = null;
        _grid.SelectedItem = null;
        _code.Clear();
        _nameEn.Clear();
        _nameAr.Clear();
        _warehouse.Text = string.Empty;
        _cashAccount.Text = string.Empty;
        _bankAccount.Text = string.Empty;
        _drawer.Clear();
        _printer.Clear();
        _customer.Clear();
        _priceLevel.Text = string.Empty;
        _users.Clear();
        _salesKind.Text = string.Empty;
        _closingAccount.Text = string.Empty;
        _currency.Clear();
        _custGroup.Text = string.Empty;
        _saleDesign.Text = string.Empty;
        _returnDesign.Text = string.Empty;
        _giftDesign.Text = string.Empty;
        _returnKind.Text = "SRT";
        _exchangeKind.Text = string.Empty;
        _protection.IsChecked = true;
        _autoLock.Text = "0";
        _active.IsChecked = true;
        _entryPassword.Clear();
        _entryPasswordConfirm.Clear();
        _clearEntryPassword.IsChecked = false;
        SetTaskRows(ShouTech.Domain.Entities.PosTaskOperations.All
            .Select((op, i) => new ShouTech.Domain.Entities.PosTerminalTask { OperationKey = op, SortOrder = (i + 1) * 10 }));
        _touchWidth.Text = "140";
        _touchHeight.Text = "96";
        _touchImages.IsChecked = true;
        _touchStock.IsChecked = true;
        _touchEnabled.IsChecked = true;
        _showGroups.IsChecked = false;
        _showCustomerField = true;
        _showRepField = true;
        _showDiscountField = true;
        _assignedItems = new List<string>();
        _receiptPrinter.Text = string.Empty;
        _drawerPrinter.Text = string.Empty;
        _barcodePrinter.Text = string.Empty;
        _receiptWidth.Text = "80";
        _autoPrint.IsChecked = true;
        _directPrint.IsChecked = true;
        _drawerOnCash.IsChecked = true;
        _custDisplay.IsChecked = false;
        _custDisplayText.Clear();
        UpdateItemsLabel();
        _code.Focus();
    }

    private async void LoadRecord(PosTermRepo.PosTermRec rec)
    {
        _current = rec;
        _code.Text = rec.Code;
        _nameEn.Text = rec.NameEn;
        _nameAr.Text = rec.NameAr;
        _warehouse.Text = rec.WarehouseCode ?? string.Empty;
        _cashAccount.Text = rec.CashAccountCode ?? string.Empty;
        _bankAccount.Text = rec.BankAccountCode ?? string.Empty;
        _drawer.Text = rec.DrawerName ?? string.Empty;
        _printer.Text = rec.PrinterName ?? string.Empty;
        _customer.Text = rec.DefaultCustomerCode ?? string.Empty;
        _priceLevel.Text = rec.PriceLevel ?? string.Empty;
        _users.Text = rec.PermittedUsers ?? string.Empty;
        _salesKind.Text = rec.SalesDocKind ?? string.Empty;
        _closingAccount.Text = rec.ClosingAccountCode ?? string.Empty;
        _currency.Text = rec.CurrencyCode ?? string.Empty;
        _custGroup.Text = rec.CustomerGroupCode ?? string.Empty;
        _saleDesign.Text = rec.SaleDesignName ?? string.Empty;
        _returnDesign.Text = rec.ReturnDesignName ?? string.Empty;
        _giftDesign.Text = rec.GiftDesignName ?? string.Empty;
        _returnKind.Text = rec.ReturnDocKind ?? "SRT";
        _exchangeKind.Text = rec.ExchangeDocKind ?? string.Empty;
        _protection.IsChecked = rec.ProtectionEnabled;
        _autoLock.Text = rec.ProtectionAutoLockMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _active.IsChecked = rec.IsActive;
        _receiptPrinter.Text = rec.PrinterName ?? string.Empty;
        _drawerPrinter.Text = rec.DrawerName ?? string.Empty;
        _barcodePrinter.Text = rec.BarcodePrinterName ?? string.Empty;
        _receiptWidth.Text = rec.ReceiptWidthMm.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _autoPrint.IsChecked = rec.AutoPrintReceipt;
        _directPrint.IsChecked = rec.DirectPrint;
        _drawerOnCash.IsChecked = rec.OpenDrawerOnCash;
        _custDisplay.IsChecked = rec.CustomerDisplayEnabled;
        _custDisplayText.Text = rec.CustomerDisplayText ?? string.Empty;
        _entryPassword.Clear();
        _entryPasswordConfirm.Clear();
        _clearEntryPassword.IsChecked = false;
        _statusBar.Text = T(rec.HasEntryPassword ? "PosTerm.EntryPasswordSet" : "PosTerm.EntryPasswordNotSet");
        try
        {
            var service = AppHost.Pos ?? throw new InvalidOperationException(T("POS.ServiceUnavailable"));
            SetTaskRows(await service.GetTerminalTasksAsync(CurrentCompanyCode, rec.Code, CurrentUserId));
            var touch = await service.GetTerminalTouchAsync(CurrentCompanyCode, rec.Code);
            _touchWidth.Text = touch.ProductButtonWidth.ToString(System.Globalization.CultureInfo.InvariantCulture);
            _touchHeight.Text = touch.ProductButtonHeight.ToString(System.Globalization.CultureInfo.InvariantCulture);
            _touchImages.IsChecked = touch.ShowProductImages;
            _touchStock.IsChecked = touch.ShowProductStock;
            _touchEnabled.IsChecked = touch.TouchEnabled;
            _showGroups.IsChecked = touch.ShowItemGroups;
            _showCustomerField = touch.ShowCustomerField;
            _showRepField = touch.ShowRepField;
            _showDiscountField = touch.ShowDiscountField;
            _assignedItems = PosTermRepo.LoadTerminalItems(rec.Code);
            UpdateItemsLabel();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosTermWin.LoadRecord.Tasks");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void SetTaskRows(IEnumerable<ShouTech.Domain.Entities.PosTerminalTask> tasks)
    {
        _taskRows.Clear();
        foreach (var task in tasks.OrderBy(t => t.SortOrder).ThenBy(t => t.OperationKey, StringComparer.OrdinalIgnoreCase))
            _taskRows.Add(new TaskRow
            {
                OperationKey = task.OperationKey,
                Shortcut = task.Shortcut ?? string.Empty,
                GroupKey = task.GroupKey ?? string.Empty,
                Colour = task.Colour ?? string.Empty,
                SortOrder = task.SortOrder,
                IsVisible = task.IsVisible
            });
    }

    private async void SaveRecord()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(_code.Text) || string.IsNullOrWhiteSpace(_nameEn.Text))
            {
                MessageBox.Show(this, T("PosTerm.CodeRequired"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var value = new PosTermRepo.PosTermRec(
                _current?.Id ?? string.Empty,
                _code.Text.Trim(),
                _nameEn.Text.Trim(),
                _nameAr.Text.Trim(),
                Blank(_warehouse.Text), Blank(_cashAccount.Text), Blank(_bankAccount.Text),
                Blank(_drawerPrinter.Text) ?? Blank(_drawer.Text), Blank(_receiptPrinter.Text) ?? Blank(_printer.Text), Blank(_customer.Text),
                Blank(_priceLevel.Text), Blank(_users.Text),
                _active.IsChecked == true,
                Blank(_salesKind.Text), Blank(_closingAccount.Text),
                Blank(_currency.Text), Blank(_custGroup.Text),
                Blank(_saleDesign.Text), Blank(_returnDesign.Text), Blank(_giftDesign.Text),
                ReturnDocKind: Blank(_returnKind.Text) ?? "SRT",
                ExchangeDocKind: Blank(_exchangeKind.Text),
                ProtectionEnabled: _protection.IsChecked == true,
                ProtectionAutoLockMinutes: int.TryParse(_autoLock.Text, out var autoLock) ? Math.Clamp(autoLock, 0, 480) : 0,
                ReceiptWidthMm: int.TryParse(_receiptWidth.Text, out var receiptWidth) ? Math.Clamp(receiptWidth, 40, 120) : 80,
                AutoPrintReceipt: _autoPrint.IsChecked == true,
                DirectPrint: _directPrint.IsChecked == true,
                OpenDrawerOnCash: _drawerOnCash.IsChecked == true,
                BarcodePrinterName: Blank(_barcodePrinter.Text),
                CustomerDisplayEnabled: _custDisplay.IsChecked == true,
                CustomerDisplayText: Blank(_custDisplayText.Text));
            _taskGrid.CommitEdit();
            var tasks = _taskRows.Select(r => new ShouTech.Domain.Entities.PosTerminalTask
            {
                TerminalCode = value.Code,
                OperationKey = r.OperationKey,
                Shortcut = Blank(r.Shortcut),
                GroupKey = Blank(r.GroupKey),
                Colour = Blank(r.Colour),
                SortOrder = r.SortOrder,
                IsVisible = r.IsVisible
            }).ToList();
            foreach (var task in tasks)
            {
                if (!IsValidShortcut(task.Shortcut))
                    throw new AppError(ErrorCodes.PosTerminalTaskInvalid,
                        $"Shortcut '{task.Shortcut}' is not usable at the till; use F8 or Ctrl+digit (F1, F2, F6 Total, F7, F9 and F12 are reserved).", task.Shortcut ?? string.Empty);
                if (!IsValidColour(task.Colour))
                    throw new AppError(ErrorCodes.PosTerminalTaskInvalid,
                        $"Colour '{task.Colour}' is not a valid colour; use a hex value such as #087F8C.", task.Colour ?? string.Empty);
            }
            if (_entryPassword.Password.Length > 0
                && !string.Equals(_entryPassword.Password, _entryPasswordConfirm.Password, StringComparison.Ordinal))
                throw new AppError(ErrorCodes.PosEntryPasswordInvalid, T("PosTerm.EntryPasswordMismatch"));
            if (_entryPassword.Password.Length > 0 && _clearEntryPassword.IsChecked == true)
                throw new AppError(ErrorCodes.PosEntryPasswordInvalid, T("PosTerm.EntryPasswordClearConflict"));
            if (_entryPassword.Password.Length > 0)
                PosTermRepo.ValidateEntryPassword(value.Id, _entryPassword.Password, value.PermittedUsers);
            if (!int.TryParse(_touchWidth.Text, out var touchWidth) || !int.TryParse(_touchHeight.Text, out var touchHeight))
                throw new AppError(ErrorCodes.PosTerminalTaskInvalid, "POS product-button width and height must be whole numbers.");
            var id = PosTermRepo.Save(value, CurrentUserDisplay);
            if (_clearEntryPassword.IsChecked == true)
                PosTermRepo.ClearEntryPassword(id, CurrentUserDisplay);
            else if (_entryPassword.Password.Length > 0)
                PosTermRepo.SetEntryPassword(id, _entryPassword.Password, value.PermittedUsers, CurrentUserDisplay);
            _entryPassword.Clear();
            _entryPasswordConfirm.Clear();
            _clearEntryPassword.IsChecked = false;
            var service = AppHost.Pos ?? throw new InvalidOperationException(T("POS.ServiceUnavailable"));
            await service.SaveTerminalTasksAsync(CurrentCompanyCode, value.Code, tasks, CurrentUserId);
            await service.SaveTerminalTouchAsync(CurrentCompanyCode, new ShouTech.Domain.Entities.PosTerminalTouch
            {
                TerminalCode = value.Code,
                ProductButtonWidth = touchWidth,
                ProductButtonHeight = touchHeight,
                ShowProductImages = _touchImages.IsChecked == true,
                ShowProductStock = _touchStock.IsChecked == true,
                TouchEnabled = _touchEnabled.IsChecked == true,
                ShowItemGroups = _showGroups.IsChecked == true,
                ShowCustomerField = _showCustomerField,
                ShowRepField = _showRepField,
                ShowDiscountField = _showDiscountField
            }, CurrentUserId);
            PosTermRepo.SaveTerminalItems(value.Code, _assignedItems, CurrentUserDisplay);
            _statusBar.Text = T("PosTerm.Saved");
            RefreshList();
            _grid.SelectedItem = _terminals.FirstOrDefault(t => t.Id == id);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ex is AppError appError ? appError.Code : ErrorCodes.WindowOperationFailed, ex, "PosTermWin.SaveRecord");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void DeleteRecord()
    {
        try
        {
            if (_current is null)
                return;
            if (!DlgSvc.ConfirmDestructive(this, T("PosTerm.ConfirmDelete"), Title))
                return;
            PosTermRepo.SoftDelete(_current.Id, CurrentUserDisplay);
            NewRecord();
            RefreshList();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosTermWin.DeleteRecord");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static bool IsValidShortcut(string? shortcut)
    {
        if (string.IsNullOrWhiteSpace(shortcut)) return true;
        var parts = shortcut.Split('+').Select(p => p.Trim()).ToArray();
        var key = parts[^1];
        if (parts.Length > 2 || (parts.Length == 2 && !string.Equals(parts[0], "Ctrl", StringComparison.OrdinalIgnoreCase)))
            return false;
        if (key.Length == 1 && char.IsDigit(key[0])) return parts.Length == 2;
        if (!Enum.TryParse<System.Windows.Input.Key>(key, ignoreCase: true, out var parsed)) return false;
        return parsed is not (System.Windows.Input.Key.F1 or System.Windows.Input.Key.F2
            or System.Windows.Input.Key.F6 or System.Windows.Input.Key.F7
            or System.Windows.Input.Key.F9 or System.Windows.Input.Key.F12);
    }

    private static bool IsValidColour(string? colour)
    {
        if (string.IsNullOrWhiteSpace(colour)) return true;
        try
        {
            _ = System.Windows.Media.ColorConverter.ConvertFromString(colour.Trim());
            return true;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.PosTerminalTaskInvalid, ex, $"PosTermWin.IsValidColour | Colour={colour.Trim()}");
            return false;
        }
    }

    private sealed class TaskRow
    {
        public string OperationKey { get; set; } = string.Empty;
        public string Shortcut { get; set; } = string.Empty;
        public string GroupKey { get; set; } = string.Empty;
        public string Colour { get; set; } = string.Empty;
        public int SortOrder { get; set; }
        public bool IsVisible { get; set; } = true;
    }

    private static string? Blank(string? text)
        => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
