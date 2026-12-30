using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using ShouTech.App.Services;
using ShouTech.Domain;
using ShouTech.Infrastructure;

namespace ShouTech.App.Views;

/// <summary>
/// Warehouse bins for one warehouse (migration 166): optional
/// sub-locations (zone/aisle/rack/shelf/bin) with capacity and a
/// default bin, plus the open goods-in-transit list. Family shape
/// matches the other card windows: form on top, schedule below,
/// action buttons at the bottom, table tint only differs.
/// </summary>
public sealed class WhBinWin : BaseWin
{
    private readonly long _warehouseId;
    private readonly string _warehouseName;
    private readonly ObservableCollection<WarehouseBins.BinRow> _rows = new();
    private readonly ObservableCollection<WarehouseBins.TransitRow> _transit = new();
    private readonly System.Collections.Generic.List<(TextBlock Label, string Key)> _labels = new();
    private readonly TextBlock _header = new();
    private readonly TextBlock _hint = new();
    private readonly DataGrid _grid = new();
    private readonly DataGrid _transitGrid = new();
    private readonly TextBox _code = new();
    private readonly TextBox _zone = new();
    private readonly TextBox _aisle = new();
    private readonly TextBox _rack = new();
    private readonly TextBox _shelf = new();
    private readonly TextBox _capacity = new();
    private readonly CheckBox _default = new();
    private readonly TextBlock _status = new();
    private readonly Button _new = new();
    private readonly Button _save = new();
    private readonly Button _close = new();

    public WhBinWin(long warehouseId, string warehouseName)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(warehouseId);
        _warehouseId = warehouseId;
        _warehouseName = warehouseName ?? string.Empty;
        Title = T("WarehouseBins.Title");
        Width = 860;
        Height = 560;
        MinWidth = 660;
        MinHeight = 360;
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        BuildUi();
        ApplyLocalizedText();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.Has(PermCat.Inventory.BinView))
        {
            MessageBox.Show(this, T("WarehouseBins.PermissionDenied"), Title,
                MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
            return;
        }
        RefreshRows();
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
        StyleAction(_close, "Common.Close", (_, _) => Close());
        foreach (var button in new[] { _new, _save, _close })
            actions.Children.Add(button);
        DockPanel.SetDock(actions, Dock.Bottom);
        root.Children.Add(actions);

        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var form = CreateFormGrid(3);
        AddFormField(_labels, form, 0, 0, "WarehouseBins.BinCode", _code);
        AddFormField(_labels, form, 0, 1, "WarehouseBins.Zone", _zone);
        AddFormField(_labels, form, 0, 2, "WarehouseBins.Aisle", _aisle);
        AddFormField(_labels, form, 1, 0, "WarehouseBins.Rack", _rack);
        AddFormField(_labels, form, 1, 1, "WarehouseBins.Shelf", _shelf);
        AddFormField(_labels, form, 1, 2, "WarehouseBins.Capacity", _capacity);
        AddFormField(_labels, form, 2, 0, "WarehouseBins.Default", _default);
        Grid.SetRow(form, 0);
        body.Children.Add(form);

        StyleGrid(_grid, _rows);
        _grid.Columns.Add(Column(T("WarehouseBins.BinCode"), nameof(WarehouseBins.BinRow.BinCode), 110));
        _grid.Columns.Add(Column(T("WarehouseBins.Zone"), nameof(WarehouseBins.BinRow.Zone), 90));
        _grid.Columns.Add(Column(T("WarehouseBins.Aisle"), nameof(WarehouseBins.BinRow.Aisle), 90));
        _grid.Columns.Add(Column(T("WarehouseBins.Rack"), nameof(WarehouseBins.BinRow.Rack), 90));
        _grid.Columns.Add(Column(T("WarehouseBins.Shelf"), nameof(WarehouseBins.BinRow.Shelf), 90));
        _grid.Columns.Add(Column(T("WarehouseBins.Capacity"), nameof(WarehouseBins.BinRow.CapacityQty), 90));
        _grid.Columns.Add(Column(T("WarehouseBins.Default"), nameof(WarehouseBins.BinRow.IsDefault), 80));
        _grid.Columns.Add(Column(T("WarehouseBins.Active"), nameof(WarehouseBins.BinRow.IsActive), 70));
        Grid.SetRow(_grid, 1);
        body.Children.Add(_grid);

        var transitTitle = new TextBlock
        {
            Text = T("WarehouseBins.InTransit"),
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 8, 0, 4)
        };
        _labels.Add((transitTitle, "WarehouseBins.InTransit"));
        Grid.SetRow(transitTitle, 2);
        body.Children.Add(transitTitle);

        StyleGrid(_transitGrid, _transit);
        _transitGrid.Columns.Add(Column(T("WarehouseBins.Document"), nameof(WarehouseBins.TransitRow.DocumentNo), 140));
        _transitGrid.Columns.Add(Column(T("WarehouseBins.Qty"), nameof(WarehouseBins.TransitRow.Qty), 90));
        _transitGrid.Columns.Add(Column(T("WarehouseBins.Received"), nameof(WarehouseBins.TransitRow.ReceivedQty), 90));
        _transitGrid.Columns.Add(Column(T("WarehouseBins.Status"), nameof(WarehouseBins.TransitRow.Status), 140));
        Grid.SetRow(_transitGrid, 3);
        body.Children.Add(_transitGrid);

        _header.FontWeight = FontWeights.SemiBold;
        _header.Margin = new Thickness(0, 0, 0, 8);
        var panel = new DockPanel();
        DockPanel.SetDock(_header, Dock.Top);
        panel.Children.Add(_header);
        _hint.TextWrapping = TextWrapping.Wrap;
        _hint.Margin = new Thickness(0, 0, 0, 8);
        _hint.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        DockPanel.SetDock(_hint, Dock.Top);
        panel.Children.Add(_hint);
        panel.Children.Add(body);
        root.Children.Add(panel);
        Content = root;
        ClearEditor();
    }

    private void RefreshRows()
    {
        try
        {
            _rows.Clear();
            foreach (var row in BinRepo.LoadBins(_warehouseId))
                _rows.Add(row);
            _transit.Clear();
            foreach (var row in BinRepo.LoadOpenInTransit())
                _transit.Add(row);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "WhBinWin.RefreshRows");
            _status.Text = T("WarehouseBins.LoadFailed");
        }
    }

    private void ClearEditor()
    {
        _code.Clear(); _zone.Clear(); _aisle.Clear(); _rack.Clear(); _shelf.Clear();
        _capacity.Text = "0";
        _default.IsChecked = false;
        _status.Text = string.Empty;
    }

    private void SaveEditor()
    {
        try
        {
            if (!decimal.TryParse(_capacity.Text, NumberStyles.Any, CultureInfo.InvariantCulture, out var capacity)
                || capacity < 0m)
                throw new InvalidOperationException(T("WarehouseBins.Capacity"));
            BinRepo.CreateBin(_warehouseId, _code.Text.Trim(), _zone.Text.Trim(),
                _aisle.Text.Trim(), _rack.Text.Trim(), _shelf.Text.Trim(),
                capacity, _default.IsChecked == true);
            RefreshRows();
            ClearEditor();
            _status.Text = T("WarehouseBins.Saved");
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "WhBinWin.SaveEditor");
            _status.Text = T("WarehouseBins.SaveFailed") + " " + ex.Message;
        }
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("WarehouseBins.Title");
        _header.Text = T("WarehouseBins.WarehousePrefix") + " " + _warehouseName;
        _hint.Text = T("WarehouseBins.Hint");
        foreach (var (label, key) in _labels) label.Text = T(key);
        var headers = new[] { "BinCode", "Zone", "Aisle", "Rack", "Shelf", "Capacity", "Default", "Active" };
        for (var i = 0; i < Math.Min(headers.Length, _grid.Columns.Count); i++)
            _grid.Columns[i].Header = T("WarehouseBins." + headers[i]);
        var transitHeaders = new[] { "Document", "Qty", "Received", "Status" };
        for (var i = 0; i < Math.Min(transitHeaders.Length, _transitGrid.Columns.Count); i++)
            _transitGrid.Columns[i].Header = T("WarehouseBins." + transitHeaders[i]);
        _new.Content = T("Common.New");
        _save.Content = T("Common.Save");
        _close.Content = T("Common.Close");
    }

    private static void StyleGrid<T>(DataGrid grid, ObservableCollection<T> rows)
    {
        grid.AutoGenerateColumns = false;
        grid.CanUserAddRows = false;
        grid.CanUserReorderColumns = false;
        grid.CanUserResizeColumns = true;
        grid.CanUserSortColumns = true;
        grid.MinHeight = 120;
        grid.IsReadOnly = true;
        grid.ItemsSource = rows;
        grid.SetResourceReference(StyleProperty, "VisuDataGridStyle");
        grid.SetResourceReference(DataGrid.ColumnHeaderStyleProperty, "VisuDataGridHeaderStyle");
        grid.SetResourceReference(DataGrid.RowStyleProperty, "VisuDataGridRowStyle");
        grid.SetResourceReference(DataGrid.CellStyleProperty, "VisuDataGridCellStyle");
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
}
