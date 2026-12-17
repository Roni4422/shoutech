using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using ShouTech.App.Services;
using ShouTech.Application.Services;
using ShouTech.Domain.Entities;

namespace ShouTech.App.Views;

/// <summary>
/// Tools → Payment Methods definition (owner 2026-12-17): the small
/// dedicated window over the canonical payment_methods schedule —
/// name, deposit (bank) account, commission expense account, shortcut,
/// fixed commission amount and commission percent (e.g. Visa 2.5%) —
/// with the defined methods in the table below and the six main
/// buttons. It writes through the same DefinitionService /
/// DefSets.PaymentMethods path as the generic manager (no parallel
/// store): saving a shared global seed (cash / Visa / K-Net / credit)
/// creates the company's override row, which is how a seed such as
/// K-Net is explicitly activated with its accounts filled in.
/// POS split payment consumes the result through
/// PosService.GetPosPaymentMethodsAsync + PosPaymentMethodMath.
/// </summary>
public sealed class PayMethWin : BaseWin
{
    protected override string? ScheduleTintName => "Jade";

    private static readonly string[] Kinds = { "Cash", "Card", "BankTransfer", "Cheque", "Other" };

    private readonly DefinitionService? _service = AppHost.Definitions;
    private readonly List<DefRow> _allRows = new();
    private readonly List<Row> _rows = new();
    private readonly List<(TextBlock Label, string Key)> _labels = new();
    private readonly List<(DataGridColumn Column, string Key)> _headers = new();

    private readonly TextBox _txtCode = new();
    private readonly ComboBox _cmbKind = new();
    private readonly TextBox _txtNameEn = new();
    private readonly TextBox _txtNameAr = new();
    private readonly TextBox _txtDeposit = new();
    private readonly TextBox _txtCommissionAccount = new();
    private readonly TextBox _txtShortcut = new();
    private readonly TextBox _txtFixed = new();
    private readonly TextBox _txtPct = new();
    private readonly CheckBox _chkActive = new() { IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _chkPos = new() { IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
    private readonly DataGrid _grid = new();
    private readonly TextBlock _status = new();

    private readonly Button _btnNew = new();
    private readonly Button _btnEdit = new();
    private readonly Button _btnDelete = new();
    private readonly Button _btnPreview = new();
    private readonly Button _btnSave = new();
    private readonly Button _btnClose = new();

    private string? _selectedId;
    private IReadOnlyList<CardStore.LookupRec>? _accounts;

    public PayMethWin()
    {
        Width = 760;
        Height = 560;
        MinWidth = 660;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        BuildUi();
        ApplyLocalizedText();
        ClearEditor();
        Loaded += OnLoaded;
    }

    private static bool CanManage() => AppHost.Permissions.Has(PermCat.Vouchers.PaymentMethodManage);

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!CanManage() && !AppHost.Permissions.Has("VCH.VOUCHER.VIEW"))
        {
            MessageBox.Show(this, T("Definitions.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
            return;
        }
        ApplyManageGating();
        await RefreshAsync();
    }

    private void ApplyManageGating()
    {
        var canManage = CanManage();
        foreach (var editor in new Control[]
                 { _txtCode, _cmbKind, _txtNameEn, _txtNameAr, _txtDeposit, _txtCommissionAccount, _txtShortcut, _txtFixed, _txtPct, _chkActive, _chkPos })
            editor.IsEnabled = canManage;
        _btnNew.IsEnabled = canManage;
        _btnEdit.IsEnabled = canManage;
        _btnDelete.IsEnabled = canManage;
        _btnSave.IsEnabled = canManage;
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(10) };

        var bar = new WrapPanel { Orientation = Orientation.Horizontal };
        FlowAlign.End(bar);
        StyleButton(_btnNew, "Common.New");
        StyleButton(_btnEdit, "Common.Edit");
        StyleButton(_btnDelete, "Common.Delete");
        StyleButton(_btnPreview, "Common.Preview");
        StyleButton(_btnSave, "Common.Save");
        StyleButton(_btnClose, "Common.Close");
        _btnNew.Click += (_, _) => { ClearEditor(); _txtNameEn.Focus(); };
        _btnEdit.Click += (_, _) => EditSelected();
        _btnDelete.Click += async (_, _) => await DeleteAsync();
        _btnPreview.Click += (_, _) => ShowPreview();
        _btnSave.Click += async (_, _) => await SaveAsync();
        _btnClose.Click += (_, _) => Close();
        foreach (var b in new[] { _btnNew, _btnEdit, _btnDelete, _btnPreview, _btnSave, _btnClose })
            bar.Children.Add(b);
        var barBorder = new Border
        {
            Child = bar,
            Padding = new Thickness(4),
            Margin = new Thickness(0, 8, 0, 0),
            BorderThickness = new Thickness(0, 1, 0, 0)
        };
        barBorder.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        DockPanel.SetDock(barBorder, Dock.Bottom);
        root.Children.Add(barBorder);

        _status.Margin = new Thickness(2, 4, 2, 0);
        DockPanel.SetDock(_status, Dock.Bottom);
        root.Children.Add(_status);

        var form = CreateFormGrid(2);
        foreach (var kind in Kinds)
            _cmbKind.Items.Add(new ComboBoxItem { Tag = kind, Content = kind });
        // Owner order (2026-12-17): method name first, then the deposit
        // account, commission account, shortcut, fixed amount, percent.
        AddFormField(_labels, form, 0, 0, "PayMeth.Name", _txtNameEn);
        AddFormField(_labels, form, 0, 1, "PayMeth.Code", _txtCode);
        AddFormField(_labels, form, 1, 0, "PayMeth.Kind", _cmbKind);
        AddFormField(_labels, form, 1, 1, "PayMeth.NameAr", _txtNameAr);
        AddFormField(_labels, form, 2, 0, "PayMeth.DepositAccount", LookupField(_txtDeposit, () => ResolveAccount(_txtDeposit, openPicker: true)));
        AddFormField(_labels, form, 2, 1, "PayMeth.CommissionAccount", LookupField(_txtCommissionAccount, () => ResolveAccount(_txtCommissionAccount, openPicker: true)));
        AddFormField(_labels, form, 3, 0, "PayMeth.Shortcut", _txtShortcut);
        AddFormField(_labels, form, 3, 1, "PayMeth.Fixed", _txtFixed);
        AddFormField(_labels, form, 4, 0, "PayMeth.Pct", _txtPct);
        var flags = new WrapPanel { Orientation = Orientation.Horizontal };
        _chkActive.Margin = new Thickness(0, 0, 16, 0);
        flags.Children.Add(_chkActive);
        flags.Children.Add(_chkPos);
        AddFormElement(form, 4, 1, flags);
        DockPanel.SetDock(form, Dock.Top);
        root.Children.Add(form);

        // Enter in a search field searches (owner rule): an account
        // field resolves typed code/name, the code field loads its row.
        AttachEnterAction(_txtDeposit, () => ResolveAccount(_txtDeposit, openPicker: true));
        AttachEnterAction(_txtCommissionAccount, () => ResolveAccount(_txtCommissionAccount, openPicker: true));
        AttachEnterAction(_txtCode, () =>
        {
            var q = _txtCode.Text.Trim();
            var row = _rows.FirstOrDefault(r => string.Equals(r.Code, q, StringComparison.OrdinalIgnoreCase));
            if (row is not null)
                SelectGridRow(_grid, row);
        });

        F2Ui.ConfigureGrid(_grid);
        _grid.Margin = new Thickness(0, 8, 0, 0);
        AddColumn(nameof(Row.Code), "PayMeth.Code", 90);
        AddColumn(nameof(Row.Name), "PayMeth.Name", 150);
        AddColumn(nameof(Row.Kind), "PayMeth.Kind", 110);
        AddColumn(nameof(Row.DepositAccount), "PayMeth.DepositAccount", 120);
        AddColumn(nameof(Row.CommissionAccount), "PayMeth.CommissionAccount", 130);
        AddColumn(nameof(Row.Shortcut), "PayMeth.Shortcut", 80);
        AddColumn(nameof(Row.Fixed), "PayMeth.Fixed", 90);
        AddColumn(nameof(Row.Pct), "PayMeth.Pct", 90);
        AddColumn(nameof(Row.Active), "Definitions.IsActive", 70);
        AddColumn(nameof(Row.PosEnabled), "Definitions.Field.is_pos_enabled", 90);
        _grid.SelectionChanged += (_, _) => OnRowSelected();
        _grid.MouseDoubleClick += (_, _) => EditSelected();
        root.Children.Add(_grid);

        Content = root;
    }

    private void AddColumn(string property, string key, double width)
    {
        var column = new DataGridTextColumn
        {
            Binding = new Binding(property),
            Width = new DataGridLength(width)
        };
        _headers.Add((column, key));
        _grid.Columns.Add(column);
    }

    private static Grid LookupField(TextBox field, Action onSearch)
    {
        var host = new Grid();
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(field, 0);
        host.Children.Add(field);
        var search = new Button
        {
            Content = "\uE721",
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            Width = 32,
            MinWidth = 32,
            Padding = new Thickness(0),
            Margin = new Thickness(2, 0, 0, 0),
            ToolTip = T("Common.Search")
        };
        search.SetResourceReference(StyleProperty, "VisuButtonStyle");
        System.Windows.Automation.AutomationProperties.SetName(search, T("Common.Search"));
        search.Click += (_, _) => onSearch();
        Grid.SetColumn(search, 1);
        host.Children.Add(search);
        return host;
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("Definitions.Set.PaymentMethods");
        foreach (var (label, key) in _labels)
            label.Text = T(key);
        foreach (var (column, key) in _headers)
            column.Header = T(key);
        foreach (var b in new[] { _btnNew, _btnEdit, _btnDelete, _btnPreview, _btnSave, _btnClose })
            if (b.Tag is string key)
                b.Content = T(key);
        foreach (ComboBoxItem item in _cmbKind.Items)
            item.Content = T($"PayMeth.Kind.{item.Tag}");
        _chkActive.Content = T("Definitions.IsActive");
        _chkPos.Content = T("Definitions.Field.is_pos_enabled");
        UpdateStatus();
    }

    private void UpdateStatus() => _status.Text = $"{_rows.Count} · {T("Definitions.Set.PaymentMethods")}";

    private async Task RefreshAsync()
    {
        try
        {
            if (_service is null)
            {
                _status.Text = T("Definitions.ServiceUnavailable");
                return;
            }
            _accounts = CardStore.LoadAccounts();
            var rows = await _service.ListAsync(DefSets.PaymentMethods, CurrentCompanyCode);
            _allRows.Clear();
            _allRows.AddRange(rows);
            // Effective set: a company row shadows the global seed of
            // the same code, exactly as POS resolution does.
            var effective = new Dictionary<string, DefRow>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows.OrderBy(r => r.CompanyId.Length == 0 ? 0 : 1))
                effective[Text(row, "code")] = row;
            _rows.Clear();
            _rows.AddRange(effective.Values
                .OrderBy(r => Num(r, "pos_sort_order"))
                .ThenBy(r => Text(r, "code"), StringComparer.OrdinalIgnoreCase)
                .Select(r => new Row(r)));
            _grid.ItemsSource = null;
            _grid.ItemsSource = _rows;
            var keep = _rows.FirstOrDefault(r => r.Source.Id == _selectedId);
            if (keep is not null)
                SelectGridRow(_grid, keep);
            else
                SelectFirstGridRow(_grid);
            UpdateStatus();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private void OnRowSelected()
    {
        if (_grid.SelectedItem is not Row row)
            return;
        _selectedId = row.Source.Id;
        var v = row.Source;
        _txtCode.Text = Text(v, "code");
        SelectKind(Text(v, "kind"));
        _txtNameEn.Text = Text(v, "name_en");
        _txtNameAr.Text = Text(v, "name_ar");
        _txtDeposit.Text = FormatAccount(Text(v, "gl_account_code"));
        _txtCommissionAccount.Text = FormatAccount(Text(v, "commission_account_code"));
        _txtShortcut.Text = Text(v, "shortcut");
        _txtFixed.Text = Num(v, "commission_fixed").ToString("0.##", CultureInfo.InvariantCulture);
        _txtPct.Text = Num(v, "commission_pct").ToString("0.##", CultureInfo.InvariantCulture);
        _chkActive.IsChecked = v.IsActive;
        _chkPos.IsChecked = Bool(v, "is_pos_enabled");
    }

    private void EditSelected()
    {
        if (_grid.SelectedItem is not Row)
        {
            MessageBox.Show(this, T("Common.SelectRecord"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        OnRowSelected();
        _txtNameEn.Focus();
        _txtNameEn.SelectAll();
    }

    private void ClearEditor()
    {
        _selectedId = null;
        _grid.SelectedItem = null;
        _txtCode.Text = string.Empty;
        SelectKind("Card");
        _txtNameEn.Text = string.Empty;
        _txtNameAr.Text = string.Empty;
        _txtDeposit.Text = string.Empty;
        _txtCommissionAccount.Text = string.Empty;
        _txtShortcut.Text = string.Empty;
        _txtFixed.Text = "0";
        _txtPct.Text = "0";
        _chkActive.IsChecked = true;
        _chkPos.IsChecked = true;
    }

    private async Task SaveAsync()
    {
        try
        {
            if (_service is null)
                throw new InvalidOperationException(T("Definitions.ServiceUnavailable"));
            if (!CanManage())
                throw new InvalidOperationException(T("Definitions.PermissionDenied"));

            var code = LangDirSv.WesternDigits(_txtCode.Text.Trim()).ToUpperInvariant();
            if (code.Length == 0)
                code = DeriveCode(_txtNameEn.Text);
            if (code.Length == 0 || string.IsNullOrWhiteSpace(_txtNameEn.Text))
                throw new InvalidOperationException(T("PayMeth.NameRequired"));

            var deposit = ResolveAccount(_txtDeposit, openPicker: false);
            var commissionAccount = ResolveAccount(_txtCommissionAccount, openPicker: false);

            // Columns this small window does not edit are preserved
            // from the selected row, never silently reset.
            var source = _allRows.FirstOrDefault(r => r.Id == _selectedId);
            var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["code"] = code,
                ["name_en"] = _txtNameEn.Text.Trim(),
                ["name_ar"] = NullIfBlank(_txtNameAr.Text),
                ["kind"] = SelectedKind(),
                ["gl_account_code"] = deposit,
                ["settlement_bank_code"] = source is null ? null : NullIfBlank(Text(source, "settlement_bank_code")),
                ["commission_pct"] = ParseAmount(_txtPct.Text),
                ["commission_fixed"] = ParseAmount(_txtFixed.Text),
                ["commission_cap"] = source is null ? 0m : Num(source, "commission_cap"),
                ["commission_account_code"] = commissionAccount,
                ["requires_reference"] = source is not null && Bool(source, "requires_reference"),
                ["is_pos_enabled"] = _chkPos.IsChecked == true,
                ["pos_sort_order"] = source is null
                    ? (long)(_rows.Count == 0 ? 1 : _rows.Max(r => (long)Num(r.Source, "pos_sort_order")) + 1)
                    : (long)Num(source, "pos_sort_order"),
                ["shortcut"] = NullIfBlank(LangDirSv.WesternDigits(_txtShortcut.Text.Trim())),
                ["is_active"] = _chkActive.IsChecked == true
            };
            _selectedId = await _service.SaveAsync(
                DefSets.PaymentMethods, CurrentCompanyCode, _selectedId, values, CurrentUserId);
            MessageBox.Show(this, T("Definitions.Saved"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private async Task DeleteAsync()
    {
        try
        {
            if (_grid.SelectedItem is not Row row)
                throw new InvalidOperationException(T("Common.SelectRecord"));
            if (_service is null)
                throw new InvalidOperationException(T("Definitions.ServiceUnavailable"));
            if (!CanManage())
                throw new InvalidOperationException(T("Definitions.PermissionDenied"));
            if (row.Source.CompanyId.Length == 0)
                throw new InvalidOperationException(T("Definitions.GlobalRowProtected"));
            if (!DlgSvc.ConfirmDestructive(this, T("Common.ConfirmDelete"), Title))
                return;
            await _service.SoftDeleteAsync(DefSets.PaymentMethods, CurrentCompanyCode, row.Source.Id, CurrentUserId);
            _selectedId = null;
            ClearEditor();
            MessageBox.Show(this, T("Definitions.Deleted"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private void ShowPreview()
    {
        var grid = new DataGrid { IsReadOnly = true, AutoGenerateColumns = false, ItemsSource = _rows };
        F2Ui.ConfigureGrid(grid);
        foreach (var (column, key) in _headers)
            grid.Columns.Add(new DataGridTextColumn
            {
                Header = T(key),
                Binding = ((DataGridTextColumn)column).Binding,
                Width = column.Width
            });
        var close = new Button { Content = T("Common.Close"), MinWidth = VisuId.ButtonMinWidth, Margin = new Thickness(0, 8, 0, 0), IsCancel = true };
        close.SetResourceReference(StyleProperty, "VisuButtonStyle");
        var panel = new DockPanel { Margin = new Thickness(10) };
        DockPanel.SetDock(close, Dock.Bottom);
        panel.Children.Add(close);
        panel.Children.Add(grid);
        var preview = new Window
        {
            Title = $"{T("Common.Preview")} · {T("Definitions.Set.PaymentMethods")}",
            Width = 820,
            Height = 440,
            MinWidth = 660,
            MinHeight = 360,
            Owner = this,
            FlowDirection = FlowDirection,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = panel
        };
        preview.SetResourceReference(BackgroundProperty, "BackgroundBrush");
        close.Click += (_, _) => preview.Close();
        preview.ShowDialog();
    }

    /// <summary>Resolves an account search field against the postable
    /// chart accounts: exact code, else a unique code/name match, else
    /// (when asked) the search picker. Returns the stored account code,
    /// or null for a blank field; an unmatched non-blank entry is an
    /// error, never stored as free text.</summary>
    /// <summary>Editor display for a stored account code: "code · name"
    /// when the chart name is known (owner: the deposit field shows the
    /// account name), the bare code otherwise.</summary>
    private string FormatAccount(string code)
    {
        if (code.Length == 0)
            return string.Empty;
        var account = _accounts?.FirstOrDefault(
            a => string.Equals(a.Code, code, StringComparison.OrdinalIgnoreCase));
        return account is null ? code : $"{account.Code} · {account.Name}";
    }

    private string? ResolveAccount(TextBox field, bool openPicker)
    {
        // The editor may show "code · name"; the stored value is the code.
        var typed = LangDirSv.WesternDigits(field.Text.Trim());
        var codePart = typed.Split('·')[0].Trim();
        if (typed.Length == 0 && !openPicker)
            return null;
        var accounts = CardStore.LoadAccounts();
        _accounts = accounts;
        var exact = accounts.FirstOrDefault(a => string.Equals(a.Code, codePart, StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
        {
            field.Text = FormatAccount(exact.Code);
            field.ToolTip = exact.Name;
            return exact.Code;
        }
        var matches = typed.Length == 0
            ? accounts
            : accounts.Where(a => a.SearchText.Contains(typed, StringComparison.OrdinalIgnoreCase)).ToList();
        // Contextual-search rule: a unique match is placed automatically;
        // none/multiple opens the search picker.
        if (matches.Count == 1 && typed.Length > 0)
        {
            field.Text = FormatAccount(matches[0].Code);
            field.ToolTip = matches[0].Name;
            return matches[0].Code;
        }
        if (!openPicker)
            throw new InvalidOperationException(T("PayMeth.AccountNotFound").Replace("{0}", typed, StringComparison.Ordinal));
        var picked = PickAccount(matches.Count > 0 ? matches : accounts);
        if (picked is not null)
        {
            field.Text = FormatAccount(picked.Code);
            field.ToolTip = picked.Name;
            return picked.Code;
        }
        return NullIfBlank(codePart);
    }

    private CardStore.LookupRec? PickAccount(IReadOnlyList<CardStore.LookupRec> accounts)
    {
        var list = new ListBox
        {
            ItemsSource = accounts.Select(a => $"{a.Code} · {a.Name}").ToList()
        };
        var ok = new Button { Content = T("Common.OK"), MinWidth = VisuId.ButtonMinWidth, IsDefault = true, Margin = new Thickness(0, 8, 8, 0) };
        var cancel = new Button { Content = T("Common.Cancel"), MinWidth = VisuId.ButtonMinWidth, IsCancel = true, Margin = new Thickness(0, 8, 0, 0) };
        ok.SetResourceReference(StyleProperty, "VisuButtonStyle");
        cancel.SetResourceReference(StyleProperty, "VisuButtonStyle");
        var buttons = new WrapPanel { Orientation = Orientation.Horizontal };
        FlowAlign.End(buttons);
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new DockPanel { Margin = new Thickness(10) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(list);
        var dialog = new Window
        {
            Title = T("PayMeth.PickAccount"),
            Width = 480,
            Height = 420,
            MinWidth = 360,
            MinHeight = 300,
            Owner = this,
            FlowDirection = FlowDirection,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = panel
        };
        dialog.SetResourceReference(BackgroundProperty, "BackgroundBrush");
        ok.Click += (_, _) => { if (list.SelectedIndex >= 0) dialog.DialogResult = true; };
        list.MouseDoubleClick += (_, _) => { if (list.SelectedIndex >= 0) dialog.DialogResult = true; };
        return dialog.ShowDialog() == true && list.SelectedIndex >= 0
            ? accounts[list.SelectedIndex]
            : null;
    }

    private string SelectedKind()
        => (_cmbKind.SelectedItem as ComboBoxItem)?.Tag as string ?? "Card";

    private void SelectKind(string kind)
    {
        foreach (ComboBoxItem item in _cmbKind.Items)
            if (string.Equals(item.Tag as string, kind, StringComparison.OrdinalIgnoreCase))
            {
                _cmbKind.SelectedItem = item;
                return;
            }
        _cmbKind.SelectedIndex = 1;
    }

    private static string DeriveCode(string name)
    {
        // "K-Net" derives KNET, "Visa" derives VISA.
        var chars = name.Trim().ToUpperInvariant()
            .Where(char.IsAsciiLetterOrDigit)
            .Take(20)
            .ToArray();
        return new string(chars);
    }

    private static decimal ParseAmount(string text)
    {
        var normalized = LangDirSv.WesternDigits(text.Trim());
        if (normalized.Length == 0)
            return 0m;
        if (!decimal.TryParse(normalized, NumberStyles.Number, CultureInfo.InvariantCulture, out var value))
            throw new InvalidOperationException(T("Common.InvalidNumberFormat"));
        return value;
    }

    private static string? NullIfBlank(string? text)
        => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string Text(DefRow row, string key)
        => row.Values.TryGetValue(key, out var v) && v is not null
            ? Convert.ToString(v, CultureInfo.InvariantCulture) ?? string.Empty
            : string.Empty;

    private static decimal Num(DefRow row, string key)
        => row.Values.TryGetValue(key, out var v) && v is not null
            ? Convert.ToDecimal(v, CultureInfo.InvariantCulture)
            : 0m;

    private static bool Bool(DefRow row, string key)
        => row.Values.TryGetValue(key, out var v) && v is not null
           && Convert.ToBoolean(v, CultureInfo.InvariantCulture);

    private static void StyleButton(Button button, string key)
    {
        button.Tag = key;
        button.MinWidth = VisuId.ButtonMinWidth;
        button.MinHeight = VisuId.ControlHeight;
        button.Margin = new Thickness(8, 0, 0, 0);
        button.Padding = new Thickness(14, 0, 14, 0);
    }

    /// <summary>One effective payment-method row for the table below
    /// the editor (Western digits, invariant formatting).</summary>
    private sealed class Row
    {
        public Row(DefRow source) => Source = source;
        public DefRow Source { get; }
        public string Code => Text(Source, "code");
        public string Name => Text(Source, "name_en");
        public string Kind => Text(Source, "kind");
        public string DepositAccount => Text(Source, "gl_account_code");
        public string CommissionAccount => Text(Source, "commission_account_code");
        public string Shortcut => Text(Source, "shortcut");
        public string Fixed => Num(Source, "commission_fixed").ToString("0.##", CultureInfo.InvariantCulture);
        public string Pct => Num(Source, "commission_pct").ToString("0.##", CultureInfo.InvariantCulture);
        public string Active => Source.IsActive ? "✓" : string.Empty;
        public string PosEnabled => Bool(Source, "is_pos_enabled") ? "✓" : string.Empty;
    }
}
