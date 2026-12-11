using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using ShouTech.App.Services;
using ShouTech.Domain;

namespace ShouTech.App.Views;

/// <summary>
/// Maintains promotions owned by one material group. The group is the
/// qualifying set; a gift can be a different material. Rules are disabled
/// by default and only become active after the user explicitly enables them.
/// </summary>
public sealed class GroupOfferWin : BaseWin
{
    private readonly long _groupId;
    private readonly string _groupName;
    private readonly ObservableCollection<GroupPromotionRepo.PromotionRec> _rows = new();
    private readonly List<(TextBlock Label, string Key)> _labels = new();
    private readonly TextBlock _groupHeader = new();
    private readonly TextBlock _hint = new();
    private readonly System.Collections.Generic.List<MatRepo.CatMatRec> _materials = new();
    private readonly DataGrid _grid = new();
    private readonly TextBox _title = new();
    private readonly ComboBox _type = new();
    private readonly TextBox _discount = new();
    private readonly TextBox _minQty = new();
    private readonly ComboBox _giftMaterial = new();
    private readonly TextBox _giftQty = new();
    private readonly TextBox _customer = new();
    private readonly DatePicker _from = new();
    private readonly DatePicker _to = new();
    private readonly TextBox _priority = new();
    private readonly CheckBox _active = new();
    private readonly ComboBox _channel = new();
    private readonly ComboBox _qtyMode = new();
    private readonly ComboBox _concurrency = new();
    private readonly TextBlock _status = new();
    private readonly Button _new = new();
    private readonly Button _save = new();
    private readonly Button _enable = new();
    private readonly Button _disable = new();
    private readonly Button _archive = new();
    private readonly Button _close = new();
    private string? _editingId;
    private bool _loading;

    public GroupOfferWin(long groupId, string groupName)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(groupId);
        _groupId = groupId;
        _groupName = groupName ?? string.Empty;
        Title = T("GroupPromotions.Title");
        Width = 900;
        Height = 560;
        MinWidth = 660;
        MinHeight = 360;
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        BuildUi();
        ApplyLocalizedText();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.Has(PermCat.Sales.PromotionManage))
        {
            MessageBox.Show(this, T("GroupPromotions.PermissionDenied"), Title,
                MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
            return;
        }
        RefreshRows();
        ClearEditor();
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12) };

        var footer = new Border
        {
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 8, 0, 0),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = _status
        };
        footer.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);

        var actions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        actions.FlowDirection = FlowDirection;
        StyleAction(_new, "Common.New", (_, _) => ClearEditor());
        StyleAction(_save, "Common.Save", (_, _) => SaveEditor());
        StyleAction(_enable, "GroupPromotions.Enable", (_, _) => SetActive(true));
        StyleAction(_disable, "GroupPromotions.Disable", (_, _) => SetActive(false));
        StyleAction(_archive, "GroupPromotions.Archive", (_, _) => ArchiveSelected());
        StyleAction(_close, "Common.Close", (_, _) => Close());
        foreach (var button in new[] { _new, _save, _enable, _disable, _archive, _close })
            actions.Children.Add(button);
        DockPanel.SetDock(actions, Dock.Bottom);
        root.Children.Add(actions);

        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var form = CreateFormGrid(3);
        AddFormField(_labels, form, 0, 0, "GroupPromotions.Name", _title);
        _type.Items.Add(new ComboBoxItem { Content = T("GroupPromotions.Discount"), Tag = "DISCOUNT" });
        _type.Items.Add(new ComboBoxItem { Content = T("GroupPromotions.Gift"), Tag = "GIFT" });
        _type.SelectedIndex = 0;
        AddFormField(_labels, form, 0, 1, "GroupPromotions.Type", _type);
        AddFormField(_labels, form, 0, 2, "GroupPromotions.Priority", _priority);

        AddFormField(_labels, form, 1, 0, "GroupPromotions.DiscountPct", _discount);
        AddFormField(_labels, form, 1, 1, "GroupPromotions.MinQty", _minQty);
        AddFormField(_labels, form, 1, 2, "GroupPromotions.Customer", _customer);

        _materials.AddRange(MatRepo.LoadCategoryMaterials());
        _giftMaterial.ItemsSource = _materials;
        _giftMaterial.DisplayMemberPath = "Name";
        _giftMaterial.SelectedValuePath = "Code";
        _giftMaterial.IsEditable = true;
        _giftMaterial.IsTextSearchEnabled = true;
        AddFormField(_labels, form, 2, 0, "GroupPromotions.GiftMaterial", _giftMaterial);
        AddFormField(_labels, form, 2, 1, "GroupPromotions.GiftQty", _giftQty);

        var datePanel = new StackPanel { Orientation = Orientation.Horizontal };
        datePanel.Children.Add(_from);
        datePanel.Children.Add(_to);
        AddFormField(_labels, form, 2, 2, "GroupPromotions.Validity", datePanel);

        AddFormField(_labels, form, 3, 0, "GroupPromotions.Active", _active);
        FillCombo(_channel, ("ALL", "GroupPromotions.ChannelAll"), ("INVOICE", "GroupPromotions.ChannelInvoice"), ("POS", "GroupPromotions.ChannelPos"));
        AddFormField(_labels, form, 3, 1, "GroupPromotions.Channel", _channel);
        FillCombo(_qtyMode, ("LINE", "GroupPromotions.QtyLine"), ("GROUP", "GroupPromotions.QtyGroup"));
        AddFormField(_labels, form, 3, 2, "GroupPromotions.QtyMode", _qtyMode);
        FillCombo(_concurrency, ("BEST", "GroupPromotions.ConcurrencyBest"), ("EXCLUSIVE", "GroupPromotions.ConcurrencyExclusive"));
        AddFormField(_labels, form, 4, 0, "GroupPromotions.Concurrency", _concurrency);
        Grid.SetRow(form, 0);
        body.Children.Add(form);

        _type.SelectionChanged += (_, _) => UpdateTypeFields();
        _grid.AutoGenerateColumns = false;
        _grid.CanUserAddRows = false;
        _grid.CanUserReorderColumns = false;
        _grid.CanUserResizeColumns = true;
        _grid.CanUserSortColumns = true;
        _grid.MinHeight = 180;
        _grid.IsReadOnly = true;
        _grid.ItemsSource = _rows;
        _grid.SetResourceReference(StyleProperty, "VisuDataGridStyle");
        _grid.SetResourceReference(DataGrid.ColumnHeaderStyleProperty, "VisuDataGridHeaderStyle");
        _grid.SetResourceReference(DataGrid.RowStyleProperty, "VisuDataGridRowStyle");
        _grid.SetResourceReference(DataGrid.CellStyleProperty, "VisuDataGridCellStyle");
        _grid.Columns.Add(Column(T("GroupPromotions.Name"), nameof(GroupPromotionRepo.PromotionRec.Title), 130));
        _grid.Columns.Add(Column(T("GroupPromotions.Type"), nameof(GroupPromotionRepo.PromotionRec.OfferType), 60));
        _grid.Columns.Add(Column(T("GroupPromotions.DiscountPct"), nameof(GroupPromotionRepo.PromotionRec.DiscountPct), 65));
        _grid.Columns.Add(Column(T("GroupPromotions.MinQty"), nameof(GroupPromotionRepo.PromotionRec.MinQty), 60));
        _grid.Columns.Add(Column(T("GroupPromotions.GiftMaterial"), nameof(GroupPromotionRepo.PromotionRec.GiftMaterialCode), 85));
        _grid.Columns.Add(Column(T("GroupPromotions.GiftQty"), nameof(GroupPromotionRepo.PromotionRec.GiftQty), 55));
        _grid.Columns.Add(Column(T("GroupPromotions.Priority"), nameof(GroupPromotionRepo.PromotionRec.Priority), 50));
        _grid.Columns.Add(Column(T("GroupPromotions.Active"), nameof(GroupPromotionRepo.PromotionRec.IsActive), 55));
        _grid.SelectionChanged += (_, _) =>
        {
            if (!_loading && _grid.SelectedItem is GroupPromotionRepo.PromotionRec selected)
                LoadEditor(selected);
        };
        Grid.SetRow(_grid, 1);
        body.Children.Add(_grid);

        _groupHeader.FontWeight = FontWeights.SemiBold;
        _groupHeader.Margin = new Thickness(0, 0, 0, 8);
        var panel = new DockPanel();
        DockPanel.SetDock(_groupHeader, Dock.Top);
        panel.Children.Add(_groupHeader);
        _hint.TextWrapping = TextWrapping.Wrap;
        _hint.Margin = new Thickness(0, 0, 0, 8);
        _hint.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        DockPanel.SetDock(_hint, Dock.Top);
        panel.Children.Add(_hint);
        panel.Children.Add(body);
        root.Children.Add(panel);
        Content = root;
        UpdateTypeFields();
    }

    private void RefreshRows()
    {
        _loading = true;
        try
        {
            _rows.Clear();
            foreach (var row in GroupPromotionRepo.Load(_groupId))
                _rows.Add(row);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "GroupOfferWin.RefreshRows");
            _status.Text = T("GroupPromotions.LoadFailed");
        }
        finally { _loading = false; }
    }

    private static void FillCombo(ComboBox combo, params (string Tag, string Key)[] items)
    {
        foreach (var (tag, key) in items)
            combo.Items.Add(new ComboBoxItem { Content = T(key), Tag = tag });
        combo.SelectedIndex = 0;
    }

    private static string TagOf(ComboBox combo, string fallback)
        => (combo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? fallback;

    private static void RelabelCombo(ComboBox combo, params (string Tag, string Key)[] items)
    {
        foreach (var (tag, key) in items)
        {
            var item = combo.Items.Cast<ComboBoxItem>()
                .FirstOrDefault(candidate => string.Equals(candidate.Tag?.ToString(), tag, StringComparison.Ordinal));
            if (item is not null) item.Content = T(key);
        }
    }

    private static void SelectTag(ComboBox combo, string tag)
    {
        for (var i = 0; i < combo.Items.Count; i++)
            if ((combo.Items[i] as ComboBoxItem)?.Tag?.ToString() == tag)
            { combo.SelectedIndex = i; return; }
        combo.SelectedIndex = 0;
    }

    private void LoadEditor(GroupPromotionRepo.PromotionRec row)
    {
        _editingId = row.Id;
        _title.Text = row.Title;
        _type.SelectedIndex = row.OfferType == "GIFT" ? 1 : 0;
        _discount.Text = row.DiscountPct.ToString(CultureInfo.InvariantCulture);
        _minQty.Text = row.MinQty.ToString(CultureInfo.InvariantCulture);
        _giftMaterial.SelectedValue = row.GiftMaterialCode;
        _giftQty.Text = row.GiftQty.ToString(CultureInfo.InvariantCulture);
        _customer.Text = row.CustomerCode ?? string.Empty;
        _from.SelectedDate = ParseDate(row.ValidFrom);
        _to.SelectedDate = ParseDate(row.ValidTo);
        _priority.Text = row.Priority.ToString(CultureInfo.InvariantCulture);
        _active.IsChecked = row.IsActive;
        SelectTag(_channel, row.Channel);
        SelectTag(_qtyMode, row.QtyMode);
        SelectTag(_concurrency, row.Concurrency);
        UpdateTypeFields();
    }

    private void ClearEditor()
    {
        _editingId = null;
        _grid.SelectedItem = null;
        _title.Clear();
        _type.SelectedIndex = 0;
        _discount.Text = "0";
        _minQty.Text = "0";
        _giftMaterial.SelectedItem = null;
        _giftMaterial.Text = string.Empty;
        _giftQty.Text = "0";
        _customer.Clear();
        _from.SelectedDate = null;
        _to.SelectedDate = null;
        _priority.Text = "100";
        _active.IsChecked = false;
        _channel.SelectedIndex = 0;
        _qtyMode.SelectedIndex = 0;
        _concurrency.SelectedIndex = 0;
        _status.Text = string.Empty;
        UpdateTypeFields();
    }

    private void SaveEditor()
    {
        try
        {
            var type = (_type.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "DISCOUNT";
            var minQty = ParseDecimal(_minQty.Text, T("GroupPromotions.MinQty"), allowBlank: true);
            var discount = type == "DISCOUNT"
                ? ParseDecimal(_discount.Text, T("GroupPromotions.DiscountPct"))
                : 0m;
            var giftQty = type == "GIFT"
                ? ParseDecimal(_giftQty.Text, T("GroupPromotions.GiftQty"))
                : 0m;
            if (!int.TryParse(_priority.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var priority)
                || priority < 1 || priority > 9999)
                throw new InvalidOperationException(T("GroupPromotions.InvalidPriority"));
            var giftText = _giftMaterial.Text.Trim();
            if (string.IsNullOrWhiteSpace(giftText))
                giftText = _giftMaterial.SelectedValue?.ToString();
            var giftCode = _materials.FirstOrDefault(m =>
                string.Equals(m.Code, giftText, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(m.Name, giftText, StringComparison.OrdinalIgnoreCase))?.Code;
            var row = new GroupPromotionRepo.PromotionRec(
                _editingId ?? Guid.NewGuid().ToString("N"), _groupId, _title.Text.Trim(),
                type, type == "DISCOUNT" ? discount : 0m, minQty,
                type == "GIFT" ? giftCode : null, type == "GIFT" ? giftQty : 0m,
                string.IsNullOrWhiteSpace(_customer.Text) ? null : _customer.Text.Trim(),
                _from.SelectedDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                _to.SelectedDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                priority, _active.IsChecked == true,
                TagOf(_channel, "ALL"), TagOf(_qtyMode, "LINE"), TagOf(_concurrency, "BEST"));
            GroupPromotionRepo.Save(row);
            RefreshRows();
            _grid.SelectedItem = _rows.FirstOrDefault(x => x.Id == row.Id);
            _status.Text = T("GroupPromotions.Saved");
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "GroupOfferWin.SaveEditor");
            _status.Text = T("GroupPromotions.SaveFailed") + " " + ex.Message;
        }
    }

    private void SetActive(bool active)
    {
        if (_grid.SelectedItem is not GroupPromotionRepo.PromotionRec selected)
            return;
        try
        {
            GroupPromotionRepo.Save(selected with { IsActive = active });
            RefreshRows();
            _status.Text = active ? T("GroupPromotions.Enabled") : T("GroupPromotions.Disabled");
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "GroupOfferWin.SetActive");
            _status.Text = T("GroupPromotions.SaveFailed") + " " + ex.Message;
        }
    }

    private void ArchiveSelected()
    {
        if (_grid.SelectedItem is not GroupPromotionRepo.PromotionRec selected)
            return;
        var answer = MessageBox.Show(this, T("GroupPromotions.ArchiveConfirm"),
            Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes)
            return;
        try
        {
            GroupPromotionRepo.Archive(selected.Id, _groupId);
            RefreshRows();
            ClearEditor();
            _status.Text = T("GroupPromotions.Archived");
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "GroupOfferWin.ArchiveSelected");
            _status.Text = T("GroupPromotions.SaveFailed") + " " + ex.Message;
        }
    }

    private void UpdateTypeFields()
    {
        var gift = (_type.SelectedItem as ComboBoxItem)?.Tag?.ToString() == "GIFT";
        _discount.IsEnabled = !gift;
        _giftMaterial.IsEnabled = gift;
        _giftQty.IsEnabled = gift;
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("GroupPromotions.Title");
        _groupHeader.Text = T("GroupPromotions.GroupPrefix") + " " + _groupName;
        _hint.Text = T("GroupPromotions.TierHint");
        foreach (var (label, key) in _labels) label.Text = T(key);
        if (_type.Items.Count >= 2)
        {
            ((ComboBoxItem)_type.Items[0]).Content = T("GroupPromotions.Discount");
            ((ComboBoxItem)_type.Items[1]).Content = T("GroupPromotions.Gift");
        }
        RelabelCombo(_channel, ("ALL", "GroupPromotions.ChannelAll"), ("INVOICE", "GroupPromotions.ChannelInvoice"), ("POS", "GroupPromotions.ChannelPos"));
        RelabelCombo(_qtyMode, ("LINE", "GroupPromotions.QtyLine"), ("GROUP", "GroupPromotions.QtyGroup"));
        RelabelCombo(_concurrency, ("BEST", "GroupPromotions.ConcurrencyBest"), ("EXCLUSIVE", "GroupPromotions.ConcurrencyExclusive"));
        var headers = new[] { "Name", "Type", "DiscountPct", "MinQty", "GiftMaterial", "GiftQty", "Priority", "Active" };
        for (var i = 0; i < Math.Min(headers.Length, _grid.Columns.Count); i++)
            _grid.Columns[i].Header = T("GroupPromotions." + headers[i]);
        _new.Content = T("Common.New");
        _save.Content = T("Common.Save");
        _enable.Content = T("GroupPromotions.Enable");
        _disable.Content = T("GroupPromotions.Disable");
        _archive.Content = T("GroupPromotions.Archive");
        _close.Content = T("Common.Close");
    }

    private static void StyleAction(Button button, string key, RoutedEventHandler handler)
    {
        button.Content = T(key);
        button.MinWidth = 84;
        button.Margin = new Thickness(3, 2, 3, 2);
        button.Padding = new Thickness(10, 4, 10, 4);
        button.Click += handler;

    }

    private static DataGridTextColumn Column(string header, string path, double width)
        => new()
        {
            Header = header,
            Binding = new Binding(path),
            Width = new DataGridLength(width),
            IsReadOnly = true
        };

    private static decimal ParseDecimal(string value, string fieldName, bool allowBlank = false)
    {
        if (allowBlank && string.IsNullOrWhiteSpace(value))
            return 0m;
        if (decimal.TryParse(value, NumberStyles.Any, CultureInfo.CurrentCulture, out var result)
            || decimal.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out result))
        {
            if (result >= 0m)
                return result;
        }
        throw new InvalidOperationException(fieldName + " must be a valid non-negative number.");
    }

    private static DateTime? ParseDate(string? value)
        => DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var date) ? date : null;
}
