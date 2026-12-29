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
    private readonly TextBox _users = new();
    private readonly ComboBox _salesKind = new() { IsEditable = true };
    private readonly ComboBox _closingAccount = new() { IsEditable = true };
    private readonly TextBox _currency = new();
    private readonly ComboBox _custGroup = new() { IsEditable = true };
    private readonly ComboBox _saleDesign = new() { IsEditable = true };
    private readonly ComboBox _returnDesign = new() { IsEditable = true };
    private readonly ComboBox _giftDesign = new() { IsEditable = true };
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
        F2Ui.StyleButton(_saveButton, "Common.Save");
        F2Ui.StyleButton(_deleteButton, "Common.Delete");
        F2Ui.StyleButton(_refreshButton, "Common.Refresh");
        F2Ui.StyleButton(_closeButton, "Common.Close");
        _newButton.Click += (_, _) => NewRecord();
        _saveButton.Click += (_, _) => SaveRecord();
        _deleteButton.Click += (_, _) => DeleteRecord();
        _refreshButton.Click += (_, _) => RefreshList();
        _closeButton.Click += (_, _) => Close();
        root.Children.Add(F2Ui.BottomBar(_newButton, _saveButton, _deleteButton, _refreshButton, _closeButton));

        var content = new Grid();
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star), MinHeight = 80 });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star), MinHeight = 100 });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star), MinHeight = 80 });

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
        _grid.MinHeight = 80;
        Grid.SetRow(_grid, 0);
        content.Children.Add(_grid);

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
        F2Ui.AddField(_labels, form, 2, 2, "PosTerm.PriceLevel", _priceLevel);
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
        F2Ui.AddField(_labels, form, 3, 2, "PosTerm.Active", _active);
        // P4 (Phenix-verified bindings): document kinds the point
        // issues, the separate closing account, per-point currency,
        // customer-group scoping, per-point print designs.
        _salesKind.ItemsSource = new[] { "POS", "SAL" };
        F2Ui.AddField(_labels, form, 4, 0, "PosTerm.SalesDocKind", _salesKind);
        F2Ui.AddField(_labels, form, 4, 1, "PosTerm.ClosingAccount", _closingAccount);
        F2Ui.AddField(_labels, form, 4, 2, "PosTerm.Currency", _currency);
        F2Ui.AddField(_labels, form, 5, 0, "PosTerm.CustomerGroup", _custGroup);
        F2Ui.AddField(_labels, form, 5, 1, "PosTerm.SaleDesign", _saleDesign);
        F2Ui.AddField(_labels, form, 5, 2, "PosTerm.ReturnDesign", _returnDesign);
        F2Ui.AddField(_labels, form, 6, 0, "PosTerm.GiftDesign", _giftDesign);
        F2Ui.AddField(_labels, form, 7, 0, "PosTerm.TouchButtonWidth", _touchWidth);
        F2Ui.AddField(_labels, form, 7, 1, "PosTerm.TouchButtonHeight", _touchHeight);
        F2Ui.AddField(_labels, form, 7, 2, "PosTerm.TouchShowImages", _touchImages);
        F2Ui.AddField(_labels, form, 8, 0, "PosTerm.TouchShowStock", _touchStock);
        F2Ui.AddField(_labels, form, 9, 0, "PosTerm.EntryPassword", _entryPassword);
        F2Ui.AddField(_labels, form, 9, 1, "PosTerm.EntryPasswordConfirm", _entryPasswordConfirm);
        F2Ui.AddField(_labels, form, 9, 2, "PosTerm.ClearEntryPassword", _clearEntryPassword);
        var formScroll = new ScrollViewer
        {
            Content = form,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(formScroll, 1);
        content.Children.Add(formScroll);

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
        _taskGrid.MinHeight = 80;
        Grid.SetRow(_taskGrid, 2);
        content.Children.Add(_taskGrid);

        root.Children.Add(content);
        Content = root;
        ApplyLocalizedText();
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("PosTerm.Title");
        F2Ui.ApplyTexts(_labels, _headers, new[] { _newButton, _saveButton, _deleteButton, _refreshButton, _closeButton }, T);
    }

    private void RefreshList()
    {
        try
        {
            _terminals = PosTermRepo.LoadAll();
            _grid.ItemsSource = null;
            _grid.ItemsSource = _terminals;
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
        _active.IsChecked = rec.IsActive;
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
                Blank(_drawer.Text), Blank(_printer.Text), Blank(_customer.Text),
                Blank(_priceLevel.Text), Blank(_users.Text),
                _active.IsChecked == true,
                Blank(_salesKind.Text), Blank(_closingAccount.Text),
                Blank(_currency.Text), Blank(_custGroup.Text),
                Blank(_saleDesign.Text), Blank(_returnDesign.Text), Blank(_giftDesign.Text));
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
            var service = AppHost.Pos ?? throw new InvalidOperationException(T("POS.ServiceUnavailable"));
            var paymentMethods = await service.GetPosPaymentMethodsAsync(CurrentCompanyCode);
            var paymentShortcuts = paymentMethods
                .Where(method => !string.IsNullOrWhiteSpace(method.Shortcut))
                .Select(method => string.Concat(method.Shortcut!.Where(character => !char.IsWhiteSpace(character))))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var shortcutOwners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var task in tasks)
            {
                if (!IsValidShortcut(task.Shortcut))
                    throw new AppError(ErrorCodes.PosTerminalTaskInvalid,
                        $"Shortcut '{task.Shortcut}' is not usable at the till; use F6-F8 or Ctrl+digit (F1, F2, F9 and F12 are reserved).", task.Shortcut ?? string.Empty);
                if (!string.IsNullOrWhiteSpace(task.Shortcut))
                {
                    var normalizedShortcut = string.Concat(task.Shortcut.Where(character => !char.IsWhiteSpace(character)));
                    if (shortcutOwners.TryGetValue(normalizedShortcut, out var existingOperation))
                        throw new AppError(ErrorCodes.PosTerminalTaskInvalid,
                            $"Shortcut '{task.Shortcut}' is assigned to both '{existingOperation}' and '{task.OperationKey}'. Assign a different shortcut to each task.",
                            task.Shortcut);
                    if (paymentShortcuts.Contains(normalizedShortcut))
                        throw new AppError(ErrorCodes.PosTerminalTaskInvalid,
                            $"Shortcut '{task.Shortcut}' is already assigned to a POS payment method. Use a different shortcut for this task.",
                            task.Shortcut);
                    shortcutOwners.Add(normalizedShortcut, task.OperationKey);
                }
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
            await service.SaveTerminalTasksAsync(CurrentCompanyCode, value.Code, tasks, CurrentUserId);
            await service.SaveTerminalTouchAsync(CurrentCompanyCode, new ShouTech.Domain.Entities.PosTerminalTouch
            {
                TerminalCode = value.Code,
                ProductButtonWidth = touchWidth,
                ProductButtonHeight = touchHeight,
                ShowProductImages = _touchImages.IsChecked == true,
                ShowProductStock = _touchStock.IsChecked == true
            }, CurrentUserId);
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
        var normalized = string.Concat(shortcut.Where(character => !char.IsWhiteSpace(character)));
        if (normalized.Equals("F6", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("F7", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("F8", StringComparison.OrdinalIgnoreCase))
            return true;
        return normalized.Length == 6
            && normalized.StartsWith("Ctrl+", StringComparison.OrdinalIgnoreCase)
            && normalized[5] is >= '0' and <= '9';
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
