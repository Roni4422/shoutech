using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using ShouTech.App.Interaction;
using ShouTech.App.Services;

namespace ShouTech.App.Views;

/// <summary>
/// Item specifications window (Man 2026-12-25): ALL items in one table,
/// choose one item by typing part of its name (multi-part search, any
/// order) or tick several items, then edit their specifications below:
/// the standard specification fields of the item (brand, model, colour,
/// size/spec, grade, origin, manufacturer, weights, dimensions, volume,
/// warranty, description, spec sheet, tags) plus free specification
/// rows (group / name / value / unit / type / required / allowed values)
/// stored in item_attributes. One item: the rows replace its set.
/// Many items: filled fields and rows are applied to every ticked item
/// in one transaction (bulk edit), untouched specs stay.
/// Benchmarks: Odoo attributes &amp; variants + bulk multi-edit, ERPNext
/// item attributes, Al-Ameen item properties — power of all, one window.
/// </summary>
public sealed class SpecWin : BaseWin
{
    internal sealed class ItemRow : INotifyPropertyChanged
    {
        private bool _checked;
        public required MatRepo.MatRec Item { get; init; }
        public long Id => Item.Id;
        public string Code => Item.Code;
        public string Name => Item.Name;
        public string? Class => Item.Class;
        public string? Group => Item.GroupCode;
        public string? Brand => Item.Brand;
        public string? Model => Item.Model;
        public string? Color => Item.Color;
        public string? SizeSpec => Item.SizeSpec;
        public int SpecCount { get; set; }
        public string Summary { get; set; } = "";
        public bool Checked
        {
            get => _checked;
            set
            {
                if (_checked == value) return;
                _checked = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Checked)));
                CheckedChanged?.Invoke(this);
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
        public event Action<ItemRow>? CheckedChanged;
    }

    private readonly List<ItemRow> _all = new();
    private readonly ObservableCollection<ItemRow> _shown = new();
    private readonly ObservableCollection<MatAttrRow> _attrs = new();
    private readonly List<(TextBlock Label, string Key)> _labels = new();
    private readonly List<(DataGridColumn Column, string Key)> _headers = new();
    private readonly Dictionary<string, TextBox> _fields = new();

    private readonly TextBox _search = new();
    private readonly DataGrid _itemsGrid = new();
    private readonly DataGrid _attrsGrid = new();
    private readonly TextBlock _status = new();
    private readonly TextBlock _editorTitle = new();
    private readonly Button _selectAll = new();
    private readonly Button _selectNone = new();
    private readonly Button _save = new();
    private readonly Button _deleteSpec = new();
    private readonly Button _refresh = new();
    private readonly Button _close = new();
    private bool _loading;

    // Standard specification fields: column -> label key.
    private static readonly (string Column, string Key)[] StandardFields =
    {
        ("brand", "Specs.Brand"), ("model", "Specs.Model"),
        ("color", "Specs.Color"), ("size_spec", "Specs.SizeSpec"),
        ("grade", "Specs.Grade"), ("origin_country", "Specs.Origin"),
        ("manufacturer", "Specs.Manufacturer"), ("tags", "Specs.Tags"),
        ("weight_net", "Specs.WeightNet"), ("weight_gross", "Specs.WeightGross"),
        ("weight_unit", "Specs.WeightUnit"), ("length", "Specs.Length"),
        ("width", "Specs.Width"), ("height", "Specs.Height"),
        ("dim_unit", "Specs.DimUnit"), ("volume", "Specs.Volume"),
        ("volume_unit", "Specs.VolumeUnit"), ("warranty_months", "Specs.Warranty"),
        ("description", "Specs.Description"), ("spec_sheet", "Specs.SpecSheet")
    };

    public SpecWin()
    {
        Width = 1240;
        Height = 780;
        MinWidth = 660;
        MinHeight = 360;
        BuildUi();
        Loaded += (_, _) => Refresh();
    }

    private List<ItemRow> Checked => _all.Where(r => r.Checked).ToList();

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12) };

        var statusBorder = new Border { Child = _status, Padding = new Thickness(2, 5, 2, 0), BorderThickness = new Thickness(0, 1, 0, 0) };
        statusBorder.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        DockPanel.SetDock(statusBorder, Dock.Bottom);
        root.Children.Add(statusBorder);

        var bar = new WrapPanel { Orientation = Orientation.Horizontal };
        FlowAlign.End(bar);
        StyleButton(_save, "Common.Save");
        StyleButton(_deleteSpec, "Specs.DeleteSpec");
        StyleButton(_refresh, "Common.Refresh");
        StyleButton(_close, "Common.Close");
        _save.Click += (_, _) => Save();
        _deleteSpec.Click += (_, _) => DeleteSpec();
        _refresh.Click += (_, _) => Refresh();
        _close.Click += (_, _) => Close();
        foreach (var b in new[] { _save, _deleteSpec, _refresh, _close }) bar.Children.Add(b);
        var barBorder = new Border { Child = bar, Padding = new Thickness(4), Margin = new Thickness(0, 8, 0, 0), BorderThickness = new Thickness(0, 1, 0, 0) };
        barBorder.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        DockPanel.SetDock(barBorder, Dock.Bottom);
        root.Children.Add(barBorder);

        var content = new Grid();
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.1, GridUnitType.Star), MinHeight = 140 });

        // Search-by-name insert field + bulk selection.
        var searchBar = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        StyleButton(_selectAll, "Specs.SelectAll");
        StyleButton(_selectNone, "Specs.SelectNone");
        _selectAll.Click += (_, _) => SetChecked(_shown, true);
        _selectNone.Click += (_, _) => SetChecked(_all, false);
        var selPanel = new StackPanel { Orientation = Orientation.Horizontal };
        selPanel.Children.Add(_selectAll);
        selPanel.Children.Add(_selectNone);
        DockPanel.SetDock(selPanel, Dock.Right);
        searchBar.Children.Add(selPanel);
        _search.TextChanged += (_, _) => ApplyFilter();
        AttachEnterAction(_search, InsertByName);
        searchBar.Children.Add(_search);
        Grid.SetRow(searchBar, 0);
        content.Children.Add(searchBar);

        // All items table.
        F2Ui.ConfigureGrid(_itemsGrid);
        _itemsGrid.ItemsSource = _shown;
        _itemsGrid.IsReadOnly = false;
        _itemsGrid.CanUserAddRows = false;
        AddCheckColumn();
        AddColumn("Code", "Specs.Code", 110, true);
        AddColumn("Name", "Specs.Name", 280, true);
        AddColumn("Class", "Specs.Class", 130);
        AddColumn("Group", "Specs.ItemsGroup", 130);
        AddColumn("Brand", "Specs.Brand", 120);
        AddColumn("Model", "Specs.Model", 120);
        AddColumn("Color", "Specs.Color", 100);
        AddColumn("SizeSpec", "Specs.SizeSpec", 130);
        AddColumn("SpecCount", "Specs.Count", 80);
        AddColumn("Summary", "Specs.Summary", 320);
        _itemsGrid.MouseDoubleClick += (_, _) =>
        {
            if (_itemsGrid.SelectedItem is ItemRow row) row.Checked = !row.Checked;
        };
        Grid.SetRow(_itemsGrid, 1);
        content.Children.Add(_itemsGrid);

        _editorTitle.FontWeight = FontWeights.SemiBold;
        _editorTitle.Margin = new Thickness(0, 8, 0, 4);
        Grid.SetRow(_editorTitle, 2);
        content.Children.Add(_editorTitle);

        // Editor: standard fields beside free specification rows.
        var editor = new Grid();
        editor.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(460) });
        editor.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var form = CreateFormGrid(2);
        for (var i = 0; i < StandardFields.Length; i++)
        {
            var (column, key) = StandardFields[i];
            var box = new TextBox();
            _fields[column] = box;
            AddFormField(_labels, form, i / 2, i % 2, key, box);
        }
        var formScroll = new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetColumn(formScroll, 0);
        editor.Children.Add(formScroll);

        F2Ui.ConfigureGrid(_attrsGrid);
        _attrsGrid.ItemsSource = _attrs;
        _attrsGrid.IsReadOnly = false;
        _attrsGrid.CanUserAddRows = true;
        _attrsGrid.CanUserDeleteRows = true;
        AddAttrColumn("Group", "Specs.Group", 120);
        AddAttrColumn("Key", "Specs.SpecName", 170);
        AddAttrColumn("Value", "Specs.Value", 190);
        AddAttrColumn("Unit", "Specs.Unit", 80);
        AddAttrColumn("ValueType", "Specs.Type", 100);
        var required = new DataGridCheckBoxColumn
        {
            Binding = new Binding(nameof(MatAttrRow.IsRequired)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
            Width = new DataGridLength(80)
        };
        _headers.Add((required, "Specs.Required"));
        _attrsGrid.Columns.Add(required);
        AddAttrColumn("AllowedValues", "Specs.Allowed", 190);
        AddAttrColumn("SortOrder", "Specs.Sort", 70);
        Grid.SetColumn(_attrsGrid, 1);
        editor.Children.Add(_attrsGrid);

        Grid.SetRow(editor, 3);
        content.Children.Add(editor);

        root.Children.Add(content);
        Content = root;
        ApplyLocalizedText();
    }

    private void AddCheckColumn()
    {
        var column = new DataGridCheckBoxColumn
        {
            Binding = new Binding(nameof(ItemRow.Checked)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
            Width = new DataGridLength(44)
        };
        _headers.Add((column, "Specs.Select"));
        _itemsGrid.Columns.Add(column);
    }

    private void AddColumn(string path, string key, double width, bool readOnly = false)
    {
        var column = new DataGridTextColumn
        {
            Binding = new Binding(path),
            Width = new DataGridLength(width),
            IsReadOnly = true
        };
        _headers.Add((column, key));
        _itemsGrid.Columns.Add(column);
    }

    private void AddAttrColumn(string path, string key, double width)
    {
        var column = new DataGridTextColumn
        {
            Binding = new Binding(path) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
            Width = new DataGridLength(width)
        };
        _headers.Add((column, key));
        _attrsGrid.Columns.Add(column);
    }

    // CA1863: cache CompositeFormat instances for repeatedly used format strings.
    private static readonly ConcurrentDictionary<string, CompositeFormat> CompositeFormats =
        new(StringComparer.Ordinal);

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

    private static void StyleButton(Button button, string key)
    {
        button.Tag = key;
        button.MinWidth = VisuId.ButtonMinWidth;
        button.MinHeight = VisuId.ControlHeight;
        button.Margin = new Thickness(8, 0, 0, 0);
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("Inventory.EditItemSpecs");
        foreach (var (label, key) in _labels) label.Text = T(key);
        foreach (var (column, key) in _headers) column.Header = T(key);
        foreach (var b in new[] { _selectAll, _selectNone, _save, _deleteSpec, _refresh, _close })
            if (b.Tag is string key) b.Content = T(key);
        UpdateEditor();
    }

    private void Refresh()
    {
        try
        {
            var checkedIds = Checked.Select(r => r.Id).ToHashSet();
            var summaries = MatRepo.SpecSummaryMap();
            _all.Clear();
            foreach (var item in MatRepo.LoadAll())
            {
                var row = new ItemRow { Item = item, Checked = checkedIds.Contains(item.Id) };
                if (summaries.TryGetValue(item.Id, out var s))
                {
                    row.SpecCount = s.Count;
                    row.Summary = s.Summary;
                }
                row.CheckedChanged += _ => { if (!_loading) UpdateEditor(); };
                _all.Add(row);
            }
            ApplyFilter();
            UpdateEditor();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex);
        }
    }

    private static string Norm(string? value) =>
        LangDirSv.WesternDigits(value ?? "").Trim().ToLowerInvariant()
            .Replace('×', 'x').Replace('*', 'x');

    private void ApplyFilter()
    {
        var tokens = Norm(_search.Text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        _shown.Clear();
        foreach (var row in _all)
        {
            if (tokens.Length == 0 || tokens.All(t =>
                    Norm($"{row.Code} {row.Name} {row.Class} {row.Group} {row.Brand} {row.Model} {row.Color} {row.SizeSpec} {row.Summary}")
                        .Contains(t, StringComparison.Ordinal)))
                _shown.Add(row);
        }
        UpdateStatus();
    }

    /// <summary>Typing part of a name and Enter inserts (ticks) the item.</summary>
    private void InsertByName()
    {
        ApplyFilter();
        var first = _shown.FirstOrDefault();
        if (first is null)
        {
            _status.Text = T("Specs.NotFound");
            return;
        }
        first.Checked = true;
        _itemsGrid.SelectedItem = first;
        _itemsGrid.ScrollIntoView(first);
        UpdateEditor();
    }

    private void SetChecked(IEnumerable<ItemRow> rows, bool value)
    {
        _loading = true;
        foreach (var row in rows) row.Checked = value;
        _loading = false;
        UpdateEditor();
    }

    private void UpdateEditor()
    {
        var selected = Checked;
        var enabled = selected.Count > 0;
        _save.IsEnabled = enabled;
        _deleteSpec.IsEnabled = enabled;
        foreach (var box in _fields.Values) box.IsEnabled = enabled;
        _attrsGrid.IsEnabled = enabled;

        if (selected.Count == 1)
        {
            var item = selected[0].Item;
            _editorTitle.Text = FormatLocalized(
                T("Specs.EditingOne"), item.Code, item.Name);
            SetField("brand", item.Brand); SetField("model", item.Model);
            SetField("color", item.Color); SetField("size_spec", item.SizeSpec);
            SetField("grade", item.Grade); SetField("origin_country", item.OriginCountry);
            SetField("manufacturer", item.Manufacturer); SetField("tags", item.Tags);
            SetField("weight_net", Num(item.WeightNet)); SetField("weight_gross", Num(item.WeightGross));
            SetField("weight_unit", item.WeightUnit); SetField("length", Num(item.Length));
            SetField("width", Num(item.Width)); SetField("height", Num(item.Height));
            SetField("dim_unit", item.DimUnit); SetField("volume", Num(item.Volume));
            SetField("volume_unit", item.VolumeUnit);
            SetField("warranty_months", item.WarrantyMonths.ToString(CultureInfo.InvariantCulture));
            SetField("description", item.Description); SetField("spec_sheet", item.SpecSheet);
            _attrs.Clear();
            try
            {
                foreach (var attr in MatRepo.LoadAttributes(item.Id)) _attrs.Add(attr);
            }
            catch (Exception ex) { ReportWindowError(ex); }
        }
        else
        {
            _editorTitle.Text = selected.Count == 0
                ? T("Specs.SelectHint")
                : FormatLocalized(T("Specs.EditingMany"), selected.Count);
            foreach (var box in _fields.Values) box.Text = "";
            _attrs.Clear();
        }
        UpdateStatus();
    }

    private void SetField(string column, string? value) => _fields[column].Text = value ?? "";
    private static string Num(decimal value) =>
        value == 0m ? "0" : value.ToString(CultureInfo.InvariantCulture);

    private void UpdateStatus() =>
        _status.Text = FormatLocalized(
            T("Specs.Status"), _shown.Count, _all.Count, Checked.Count);

    private void Save()
    {
        try
        {
            var selected = Checked;
            if (selected.Count == 0) throw new InvalidOperationException(T("Specs.SelectHint"));
            _attrsGrid.CommitEdit(DataGridEditingUnit.Cell, true);
            _attrsGrid.CommitEdit(DataGridEditingUnit.Row, true);
            var attrs = _attrs.Where(a => !string.IsNullOrWhiteSpace(a.Key)).ToList();
            if (MatRepo.ValidateAttrs(attrs) is { } error)
                throw new InvalidOperationException(T("Specs.Invalid") + " " + error);

            var standard = new Dictionary<string, string?>();
            foreach (var (column, _) in StandardFields)
            {
                var text = _fields[column].Text.Trim();
                // One item: every field saves (blank clears). Many items:
                // only filled fields are applied to all of them.
                if (selected.Count == 1 || text.Length > 0)
                    standard[column] = text;
            }
            MatRepo.SaveSpecs(
                selected.Select(r => r.Id).ToList(), standard, attrs,
                replaceAttrs: selected.Count == 1);
            MessageBox.Show(this, T("Specs.Saved"), Title,
                MessageBoxButton.OK, MessageBoxImage.Information);
            Refresh();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex);
        }
    }

    private void DeleteSpec()
    {
        try
        {
            var selected = Checked;
            if (_attrsGrid.SelectedItem is not MatAttrRow attr || string.IsNullOrWhiteSpace(attr.Key))
                throw new InvalidOperationException(T("Specs.SelectSpecRow"));
            if (!DlgSvc.ConfirmDestructive(this, T("Common.ConfirmDelete"), Title)) return;
            MatRepo.DeleteSpecKey(selected.Select(r => r.Id).ToList(), attr.Key);
            Refresh();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex);
        }
    }
}
