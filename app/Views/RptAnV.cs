using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using ShouTech.App.Localization;
using ShouTech.App.Reporting;
using ShouTech.App.Services;
using ShouTech.Domain;

namespace ShouTech.App.Views;

/// <summary>
/// Analysis tab hosted inside the existing report viewers (RptBase
/// filtered dataset and the custom-report designer dataset): pivot
/// matrix with row/column dimensions, measures, date buckets,
/// slicer, sorting, conditional formatting, column/bar/line chart,
/// drillthrough to source rows, saved views and export. All styling
/// comes from the central VisuId resources, so language direction,
/// theme and accent follow the shell; no local theme is defined.
/// </summary>
public sealed class RptAnV : UserControl
{
    public sealed record Field(string Key, string Header, bool Numeric, bool Date);
    public sealed record Context(
        string ReportKey, string Title, string CompanyDisplay,
        string UserDisplay, string CurrencyCode, Window? Owner);

    private sealed record Opt(string Value, string Display)
    {
        public override string ToString() => Display;
    }

    private readonly ComboBox _rowField = new();
    private readonly ComboBox _colField = new();
    private readonly ComboBox _measure = new();
    private readonly ComboBox _aggregate = new();
    private readonly ComboBox _bucket = new();
    private readonly ComboBox _sort = new();
    private readonly ComboBox _chartKind = new();
    private readonly ComboBox _conditional = new();
    private readonly ComboBox _slicerField = new();
    private readonly ListBox _slicerValues = new();
    private readonly ComboBox _savedViews = new();
    private readonly TextBox _viewName = new();
    private readonly CheckBox _shared = new();
    private readonly Button _flip = new();
    private readonly Button _saveView = new();
    private readonly Button _deleteView = new();
    private readonly Button _exportExcel = new();
    private readonly Button _exportPdf = new();
    private readonly DataGrid _pivotGrid = new();
    private readonly DataGrid _drillGrid = new();
    private readonly Canvas _chart = new();
    private readonly TextBlock _status = new();
    private readonly TextBlock _drillTitle = new();
    private readonly List<(TextBlock Label, string Key)> _labels = new();
    private readonly List<(Button Button, string Key)> _buttons = new();

    private IReadOnlyList<Field> _fields = Array.Empty<Field>();
    private IReadOnlyList<IReadOnlyDictionary<string, object?>> _rows =
        Array.Empty<IReadOnlyDictionary<string, object?>>();
    private Context? _context;
    private PivotResult? _result;
    private List<AnalysisView> _views = new();
    private string _viewsScope = string.Empty;
    private bool _binding;
    private Grid? _rootGrid;
    private Grid? _splitGrid;
    private Border? _chartHost;
    private bool _narrowLayout;

    private static string T(string key) => Loc.Get(key, key);

    public RptAnV()
    {
        BuildUi();
        _chart.SizeChanged += (_, _) => DrawChart();
        SizeChanged += (_, e) => ApplyResponsive(e.NewSize.Width, e.NewSize.Height);
    }

    // ------------------------------------------------------------------
    // Host binding
    // ------------------------------------------------------------------

    public void Bind(Context context, IReadOnlyList<Field> fields,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> rows)
    {
        _context = context;
        _fields = fields;
        _rows = rows;
        _binding = true;
        try
        {
            FillFieldCombos();
            ApplyDefaults();
            RefreshSlicerValues(Array.Empty<string>());
        }
        finally { _binding = false; }
        Recompute();
        var scope = $"{CompanyId}|{context.ReportKey}|{UserName}";
        if (scope != _viewsScope)
        {
            _viewsScope = scope;
            _ = LoadViewsAsync();
        }
    }

    public void RefreshLocalization()
    {
        foreach (var (label, key) in _labels)
            label.Text = T(key);
        foreach (var (button, key) in _buttons)
            button.Content = T(key);
        _shared.Content = T("Analysis.Shared");
        if (_context is not null && _fields.Count > 0)
        {
            var spec = CurrentSpec();
            _binding = true;
            try
            {
                FillFieldCombos();
                FillOptionCombos();
                ApplySpec(spec);
                RefreshSlicerValues(spec.SlicerValues);
            }
            finally { _binding = false; }
            Recompute();
        }
    }

    // ------------------------------------------------------------------
    // Layout
    // ------------------------------------------------------------------

    private void BuildUi()
    {
        var root = new Grid { Margin = new Thickness(4) };
        _rootGrid = root;
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition
            { Height = new GridLength(1, GridUnitType.Star), MinHeight = 120 });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(150) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Three proportional columns keep the chart controls aligned
        // while labels and inputs share each compact row.
        var controls = new Grid();
        for (var i = 0; i < 3; i++)
            controls.ColumnDefinitions.Add(new ColumnDefinition
                { Width = new GridLength(1, GridUnitType.Star), MinWidth = 180 });
        for (var i = 0; i < 5; i++)
            controls.RowDefinitions.Add(new RowDefinition
                { Height = GridLength.Auto });

        AddCompactLabeled(controls, 0, 0, "Analysis.Rows", _rowField, 150);
        AddCompactLabeled(controls, 0, 1, "Analysis.Columns", _colField, 150);
        AddCompactLabeled(controls, 0, 2, "Analysis.Measure", _measure, 150);
        AddCompactLabeled(controls, 1, 0, "Analysis.Aggregate", _aggregate, 110);
        AddCompactLabeled(controls, 1, 1, "Analysis.DateBucket", _bucket, 110);
        AddCompactLabeled(controls, 1, 2, "Analysis.Sort", _sort, 130);
        AddCompactLabeled(controls, 2, 0, "Analysis.Chart", _chartKind, 110);
        AddCompactLabeled(controls, 2, 1, "Analysis.Conditional", _conditional, 130);
        AddCompactLabeled(controls, 2, 2, "Analysis.Slicer", _slicerField, 150);

        _slicerValues.SelectionMode = SelectionMode.Multiple;
        _slicerValues.Height = 38;
        var slicerCell = AddCompactLabeled(
            controls, 3, 0, "Analysis.SlicerValues", _slicerValues, 220);
        Grid.SetColumnSpan(slicerCell, 2);
        StyleButton(_flip, "Analysis.FlipAxes");
        _flip.Click += (_, _) => FlipAxes();
        _flip.VerticalAlignment = VerticalAlignment.Center;
        _flip.Margin = new Thickness(4, 2, 4, 2);
        Grid.SetRow(_flip, 3);
        Grid.SetColumn(_flip, 2);
        controls.Children.Add(_flip);

        AddCompactLabeled(controls, 4, 0, "Analysis.SavedView", _savedViews, 180);
        AddCompactLabeled(controls, 4, 1, "Analysis.ViewName", _viewName, 160);
        var viewActions = new WrapPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2)
        };
        _shared.VerticalAlignment = VerticalAlignment.Center;
        _shared.Margin = new Thickness(0, 0, 6, 0);
        viewActions.Children.Add(_shared);
        StyleButton(_saveView, "Common.Save");
        _saveView.Click += async (_, _) => await SaveViewAsync();
        viewActions.Children.Add(_saveView);
        StyleButton(_deleteView, "Common.Delete");
        _deleteView.Click += async (_, _) => await DeleteViewAsync();
        viewActions.Children.Add(_deleteView);
        StyleButton(_exportExcel, "Export.Excel");
        _exportExcel.Click += (_, _) => Export(pdf: false);
        viewActions.Children.Add(_exportExcel);
        StyleButton(_exportPdf, "Export.Pdf");
        _exportPdf.Click += (_, _) => Export(pdf: true);
        viewActions.Children.Add(_exportPdf);
        Grid.SetRow(viewActions, 4);
        Grid.SetColumn(viewActions, 2);
        controls.Children.Add(viewActions);

        var header = new ScrollViewer
        {
            Content = controls,
            MaxHeight = 156,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent
        };
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        var split = new Grid();
        _splitGrid = split;
        split.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(3, GridUnitType.Star) });
        split.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(2, GridUnitType.Star), MinWidth = 220 });
        F2Ui.ConfigureGrid(_pivotGrid);
        // CellOrRowHeader, never Cell: central table behavior
        // selects the row on click/right-click/keyboard, and
        // SelectionUnit.Cell throws on row selection — the
        // SYS-0002 dialog cascade on invoice aging / service
        // items Analysis (Man 2026-12-25). Cell clicks still
        // select the cell for drillthrough; the row highlights
        // full-width in one color.
        ShouTech.App.Interaction.DataGridTableBehavior.SetPreserveSelectionContract(_pivotGrid, true);
        _pivotGrid.SelectionUnit = DataGridSelectionUnit.CellOrRowHeader;
        _pivotGrid.SelectionMode = DataGridSelectionMode.Single;
        _drillGrid.SelectionUnit = DataGridSelectionUnit.FullRow;
        _drillGrid.SelectionMode = DataGridSelectionMode.Single;
        _pivotGrid.SelectedCellsChanged += (_, _) => DrillSelected();
        split.Children.Add(_pivotGrid);
        var chartHost = new Border
        {
            Child = _chart,
            Margin = new Thickness(6, 0, 0, 0),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6)
        };
        chartHost.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        chartHost.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        _chartHost = chartHost;
        Grid.SetColumn(chartHost, 1);
        split.Children.Add(chartHost);
        Grid.SetRow(split, 1);
        root.Children.Add(split);

        _drillTitle.FontWeight = FontWeights.SemiBold;
        _drillTitle.Margin = new Thickness(0, 6, 0, 2);
        Grid.SetRow(_drillTitle, 2);
        root.Children.Add(_drillTitle);

        F2Ui.ConfigureGrid(_drillGrid);
        Grid.SetRow(_drillGrid, 3);
        root.Children.Add(_drillGrid);

        _status.Margin = new Thickness(0, 4, 0, 0);
        _status.Opacity = 0.8;
        Grid.SetRow(_status, 4);
        root.Children.Add(_status);

        Content = root;
        FillOptionCombos();
        _rowField.SelectionChanged += (_, _) => { if (!_binding) Recompute(); };
        _colField.SelectionChanged += (_, _) => { if (!_binding) Recompute(); };
        _measure.SelectionChanged += (_, _) => { if (!_binding) Recompute(); };
        _aggregate.SelectionChanged += (_, _) => { if (!_binding) Recompute(); };
        _bucket.SelectionChanged += (_, _) => { if (!_binding) Recompute(); };
        _sort.SelectionChanged += (_, _) => { if (!_binding) Recompute(); };
        _chartKind.SelectionChanged += (_, _) => { if (!_binding) Recompute(); };
        _conditional.SelectionChanged += (_, _) => { if (!_binding) Recompute(); };
        _slicerField.SelectionChanged += (_, _) =>
        {
            if (_binding) return;
            RefreshSlicerValues(Array.Empty<string>());
            Recompute();
        };
        _slicerValues.SelectionChanged += (_, _) =>
        {
            if (!_binding) Recompute();
        };
        _savedViews.SelectionChanged += (_, _) =>
        {
            if (_binding || _savedViews.SelectedItem is not Opt opt)
                return;
            var view = _views.FirstOrDefault(v => v.Id == opt.Value);
            if (view is null) return;
            _viewName.Text = view.Name;
            _shared.IsChecked = view.IsShared;
            _binding = true;
            try
            {
                ApplySpec(view.Spec);
                RefreshSlicerValues(view.Spec.SlicerValues);
            }
            finally { _binding = false; }
            Recompute();
        };
        RefreshLocalization();
    }


    /// <summary>Responsive contract: the compact three-column
    /// filter surface remains aligned; below ~760px the chart
    /// stacks under the pivot, and short windows shrink the drill
    /// area before the filter controls.</summary>
    private void ApplyResponsive(double width, double height)
    {
        if (width <= 0 || _splitGrid is null || _chartHost is null ||
            _rootGrid is null)
            return;
        _slicerValues.Height = height < 560 ? 34 : 38;
        _rootGrid.RowDefinitions[3].Height =
            new GridLength(height < 560 ? 90 : 150);
        var narrow = width < 760;
        if (narrow == _narrowLayout)
            return;
        _narrowLayout = narrow;
        _splitGrid.ColumnDefinitions.Clear();
        _splitGrid.RowDefinitions.Clear();
        if (narrow)
        {
            _splitGrid.RowDefinitions.Add(new RowDefinition
                { Height = new GridLength(3, GridUnitType.Star), MinHeight = 90 });
            _splitGrid.RowDefinitions.Add(new RowDefinition
                { Height = new GridLength(2, GridUnitType.Star), MinHeight = 80 });
            Grid.SetRow(_pivotGrid, 0);
            Grid.SetColumn(_pivotGrid, 0);
            Grid.SetRow(_chartHost, 1);
            Grid.SetColumn(_chartHost, 0);
            _chartHost.Margin = new Thickness(0, 6, 0, 0);
        }
        else
        {
            _splitGrid.ColumnDefinitions.Add(new ColumnDefinition
                { Width = new GridLength(3, GridUnitType.Star) });
            _splitGrid.ColumnDefinitions.Add(new ColumnDefinition
                { Width = new GridLength(2, GridUnitType.Star), MinWidth = 220 });
            Grid.SetRow(_pivotGrid, 0);
            Grid.SetColumn(_pivotGrid, 0);
            Grid.SetRow(_chartHost, 0);
            Grid.SetColumn(_chartHost, 1);
            _chartHost.Margin = new Thickness(6, 0, 0, 0);
        }
        DrawChart();
    }

    private Grid AddCompactLabeled(Grid host, int row, int column,
        string key, Control control, double preferredWidth)
    {
        var cell = new Grid { Margin = new Thickness(2, 1, 6, 1) };
        cell.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(88) });
        cell.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(1, GridUnitType.Star) });
        var label = new TextBlock
        {
            Text = T(key),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = T(key)
        };
        label.SetResourceReference(FrameworkElement.StyleProperty,
            "VisuTextBlockLabelStyle");
        label.SetResourceReference(TextBlock.ForegroundProperty,
            "TextSecondaryBrush");
        _labels.Add((label, key));
        Grid.SetColumn(label, 0);
        cell.Children.Add(label);

        control.Width = double.NaN;
        control.MinWidth = 84;
        control.MaxWidth = preferredWidth;
        control.HorizontalAlignment = HorizontalAlignment.Stretch;
        control.VerticalAlignment = VerticalAlignment.Center;
        F2Ui.ApplyFieldStyle(control);
        Grid.SetColumn(control, 1);
        cell.Children.Add(control);

        Grid.SetRow(cell, row);
        Grid.SetColumn(cell, column);
        host.Children.Add(cell);
        return cell;
    }

    private void StyleButton(Button button, string key)
    {
        F2Ui.StyleButton(button, key);
        button.VerticalAlignment = VerticalAlignment.Bottom;
        button.Margin = new Thickness(0, 0, 8, 2);
        button.SetResourceReference(StyleProperty, "VisuButtonStyle");
        _buttons.Add((button, key));
    }

    // ------------------------------------------------------------------
    // Options / spec
    // ------------------------------------------------------------------

    private void FillFieldCombos()
    {
        var all = _fields.Select(f => new Opt(f.Key, f.Header)).ToList();
        var none = new Opt(string.Empty, T("Analysis.None"));
        SetItems(_rowField, all);
        SetItems(_colField, new[] { none }.Concat(all));
        SetItems(_measure, all);
        SetItems(_slicerField, new[] { none }.Concat(all));
    }

    private void FillOptionCombos()
    {
        SetItems(_aggregate, new[]
        {
            new Opt(nameof(PivotAgg.Sum), T("Analysis.Sum")),
            new Opt(nameof(PivotAgg.Count), T("Analysis.Count")),
            new Opt(nameof(PivotAgg.Average), T("Analysis.Average")),
            new Opt(nameof(PivotAgg.Min), T("Analysis.Min")),
            new Opt(nameof(PivotAgg.Max), T("Analysis.Max"))
        });
        SetItems(_bucket, new[]
        {
            new Opt(nameof(PivotBucket.None), T("Analysis.None")),
            new Opt(nameof(PivotBucket.Day), T("Analysis.Day")),
            new Opt(nameof(PivotBucket.Week), T("Analysis.Week")),
            new Opt(nameof(PivotBucket.Month), T("Analysis.Month")),
            new Opt(nameof(PivotBucket.Quarter), T("Analysis.Quarter")),
            new Opt(nameof(PivotBucket.Year), T("Analysis.Year"))
        });
        SetItems(_sort, new[]
        {
            new Opt(nameof(PivotSort.LabelAscending), T("Analysis.SortLabelAsc")),
            new Opt(nameof(PivotSort.LabelDescending), T("Analysis.SortLabelDesc")),
            new Opt(nameof(PivotSort.ValueDescending), T("Analysis.SortValueDesc")),
            new Opt(nameof(PivotSort.ValueAscending), T("Analysis.SortValueAsc"))
        });
        SetItems(_chartKind, new[]
        {
            new Opt(nameof(PivotChart.Column), T("Analysis.ColumnChart")),
            new Opt(nameof(PivotChart.Bar), T("Analysis.BarChart")),
            new Opt(nameof(PivotChart.Line), T("Analysis.LineChart")),
            new Opt(nameof(PivotChart.Pie), T("Analysis.PieChart"))
        });
        SetItems(_conditional, new[]
        {
            new Opt(nameof(PivotCond.None), T("Analysis.None")),
            new Opt(nameof(PivotCond.DataBars), T("Analysis.DataBars")),
            new Opt(nameof(PivotCond.ColorScale), T("Analysis.ColorScale")),
            new Opt(nameof(PivotCond.NegativeRed), T("Analysis.NegativeRed"))
        });
    }

    private static void SetItems(ComboBox combo, IEnumerable<Opt> items)
    {
        var selected = (combo.SelectedItem as Opt)?.Value;
        combo.ItemsSource = items.ToList();
        combo.SelectedItem = combo.Items.Cast<Opt>()
            .FirstOrDefault(o => o.Value == selected) ?? combo.Items.Cast<Opt>().FirstOrDefault();
    }

    private static void Select(ComboBox combo, string value)
        => combo.SelectedItem = combo.Items.Cast<Opt>()
            .FirstOrDefault(o => o.Value == value) ?? combo.SelectedItem;

    private static string Selected(ComboBox combo)
        => (combo.SelectedItem as Opt)?.Value ?? string.Empty;

    private void ApplyDefaults()
    {
        var dimension = _fields.FirstOrDefault(f => !f.Numeric) ?? (_fields.Count > 0 ? _fields[0] : null);
        var measure = _fields.FirstOrDefault(f => f.Numeric) ?? (_fields.Count > 0 ? _fields[0] : null);
        if (dimension is not null) Select(_rowField, dimension.Key);
        Select(_colField, string.Empty);
        if (measure is not null) Select(_measure, measure.Key);
        Select(_aggregate, nameof(PivotAgg.Sum));
        Select(_bucket, dimension is { Date: true }
            ? nameof(PivotBucket.Month) : nameof(PivotBucket.None));
        Select(_sort, nameof(PivotSort.LabelAscending));
        Select(_chartKind, nameof(PivotChart.Column));
        Select(_conditional, nameof(PivotCond.DataBars));
        Select(_slicerField, string.Empty);
    }

    private void ApplySpec(PivotSpec spec)
    {
        Select(_rowField, spec.RowField);
        Select(_colField, spec.ColField);
        Select(_measure, spec.MeasureField);
        Select(_aggregate, spec.Aggregate.ToString());
        Select(_bucket, spec.Bucket.ToString());
        Select(_sort, spec.Sort.ToString());
        Select(_chartKind, spec.Chart.ToString());
        Select(_conditional, spec.Conditional.ToString());
        Select(_slicerField, spec.SlicerField);
    }

    private PivotSpec CurrentSpec() => new()
    {
        RowField = Selected(_rowField),
        ColField = Selected(_colField),
        MeasureField = Selected(_measure),
        Aggregate = Enum.TryParse<PivotAgg>(Selected(_aggregate), out var a) ? a : PivotAgg.Sum,
        Bucket = Enum.TryParse<PivotBucket>(Selected(_bucket), out var b) ? b : PivotBucket.None,
        Sort = Enum.TryParse<PivotSort>(Selected(_sort), out var s) ? s : PivotSort.LabelAscending,
        Chart = Enum.TryParse<PivotChart>(Selected(_chartKind), out var c) ? c : PivotChart.Column,
        Conditional = Enum.TryParse<PivotCond>(Selected(_conditional), out var k) ? k : PivotCond.None,
        SlicerField = Selected(_slicerField),
        SlicerValues = _slicerValues.SelectedItems.Cast<Opt>()
            .Select(o => o.Value).ToList()
    };

    private void RefreshSlicerValues(IReadOnlyList<string> selected)
    {
        var field = Selected(_slicerField);
        _binding = true;
        try
        {
            _slicerValues.ItemsSource = string.IsNullOrEmpty(field)
                ? Array.Empty<Opt>()
                : Pivot.DistinctValues(_rows, field)
                    .Select(v => new Opt(v, DisplayLabel(v))).ToList();
            foreach (var item in _slicerValues.Items.Cast<Opt>()
                         .Where(o => selected.Contains(o.Value)))
                _slicerValues.SelectedItems.Add(item);
        }
        finally { _binding = false; }
    }

    private void FlipAxes()
    {
        var row = Selected(_rowField);
        var col = Selected(_colField);
        if (string.IsNullOrEmpty(col))
        {
            _status.Text = T("Analysis.FlipNeedsColumn");
            return;
        }
        _binding = true;
        try
        {
            Select(_rowField, col);
            Select(_colField, row);
        }
        finally { _binding = false; }
        Recompute();
    }

    // ------------------------------------------------------------------
    // Compute + render
    // ------------------------------------------------------------------

    private string DisplayLabel(string label)
        => label == Pivot.Blank ? T("Analysis.Blank")
            : label.Length == 0 ? HeaderOf(Selected(_measure)) : label;

    private string HeaderOf(string fieldKey)
        => _fields.FirstOrDefault(f => f.Key == fieldKey)?.Header ?? fieldKey;

    private void Recompute()
    {
        if (_context is null || _fields.Count == 0)
            return;
        try
        {
            var spec = CurrentSpec();
            _result = Pivot.Build(_rows, spec);
            RenderPivot(spec);
            DrawChart();
            _drillGrid.ItemsSource = null;
            _drillTitle.Text = T("Analysis.DrillHint");
            _status.Text = string.Format(CultureInfo.CurrentCulture,
                Composite(T("Analysis.Status")), _result.FilteredRowCount,
                _context.CompanyDisplay, _context.CurrencyCode);
            var canManage = AppHost.Permissions.Has(PermCat.Reporting.AnalysisManage);
            _saveView.IsEnabled = canManage;
            _deleteView.IsEnabled = canManage;
            var canExport = AppHost.Permissions.Has(PermCat.Reporting.Export);
            _exportExcel.IsEnabled = canExport;
            _exportPdf.IsEnabled = canExport;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(
                ex is AppError coded ? coded.Code : ErrorCodes.WindowOperationFailed,
                ex, "RptAnV.Recompute");
            _status.Text = ex.Message;
        }
    }

    private static CompositeFormat Composite(string pattern)
        => CompositeFormat.Parse(pattern);

    private void RenderPivot(PivotSpec spec)
    {
        var result = _result!;
        var values = result.Cells.Values.Where(v => v.HasValue)
            .Select(v => v!.Value).ToList();
        var min = values.Count > 0 ? values.Min() : 0m;
        var max = values.Count > 0 ? values.Max() : 0m;

        var table = new List<Dictionary<string, object?>>();
        foreach (var rowLabel in result.RowLabels)
        {
            var row = new Dictionary<string, object?>
                { ["__row"] = DisplayLabel(rowLabel) };
            foreach (var colLabel in result.ColLabels)
                row[ColKey(colLabel)] = result.Cell(rowLabel, colLabel);
            row["__total"] = result.RowTotals.GetValueOrDefault(rowLabel);
            table.Add(row);
        }
        var totalRow = new Dictionary<string, object?>
            { ["__row"] = T("Reports.Totals") };
        foreach (var colLabel in result.ColLabels)
            totalRow[ColKey(colLabel)] = result.ColTotals.GetValueOrDefault(colLabel);
        totalRow["__total"] = result.GrandTotal;
        table.Add(totalRow);

        _pivotGrid.Columns.Clear();
        _pivotGrid.Columns.Add(new DataGridTextColumn
        {
            Header = HeaderOf(spec.RowField),
            Binding = new Binding("[__row]"),
            Width = 180,
            ElementStyle = F2Ui.StartAlignStyle
        });
        foreach (var colLabel in result.ColLabels)
            _pivotGrid.Columns.Add(ValueColumn(
                DisplayLabel(colLabel), ColKey(colLabel), spec, min, max));
        _pivotGrid.Columns.Add(ValueColumn(
            T("Reports.Totals"), "__total", spec, min, max));
        _pivotGrid.ItemsSource = table;
    }

    private static string ColKey(string colLabel) => "__c:" + colLabel;

    private static DataGridTemplateColumn ValueColumn(
        string header, string key, PivotSpec spec, decimal min, decimal max)
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetBinding(Border.BackgroundProperty, new Binding($"[{key}]")
        {
            Converter = new CondBrush(spec.Conditional, min, max)
        });
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding($"[{key}]")
        {
            Converter = new ValueText()
        });
        text.SetBinding(TextBlock.ForegroundProperty, new Binding($"[{key}]")
        {
            Converter = new CondForeground(spec.Conditional)
        });
        text.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Center);
        text.SetValue(FrameworkElement.MarginProperty, new Thickness(4, 0, 4, 0));
        border.AppendChild(text);
        return new DataGridTemplateColumn
        {
            Header = header,
            Width = 130,
            CellTemplate = new DataTemplate { VisualTree = border }
        };
    }

    private sealed class ValueText : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter,
            CultureInfo culture)
            => value is decimal d ? d.ToString("N2", CultureInfo.CurrentCulture)
                : string.Empty;
        public object ConvertBack(object value, Type targetType, object parameter,
            CultureInfo culture) => Binding.DoNothing;
    }

    private sealed class CondBrush(PivotCond mode, decimal min, decimal max)
        : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter,
            CultureInfo culture)
        {
            if (value is not decimal d || mode is PivotCond.None or PivotCond.NegativeRed)
                return Brushes.Transparent;
            var ratio = max == min ? 0.5
                : (double)((d - min) / (max - min));
            ratio = Math.Clamp(ratio, 0, 1);
            var accent = VisuId.ResolveBrushResource("AccentBrush", "#51708E")
                as SolidColorBrush;
            var color = accent?.Color ?? Color.FromRgb(0x51, 0x70, 0x8E);
            var alpha = mode == PivotCond.DataBars
                ? (byte)(30 + 170 * Math.Abs(ratio))
                : (byte)(25 + 200 * ratio);
            return new SolidColorBrush(
                Color.FromArgb(alpha, color.R, color.G, color.B));
        }
        public object ConvertBack(object value, Type targetType, object parameter,
            CultureInfo culture) => Binding.DoNothing;
    }

    private sealed class CondForeground(PivotCond mode) : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter,
            CultureInfo culture)
            => mode == PivotCond.NegativeRed && value is decimal d && d < 0
                ? Brushes.Red
                : DependencyProperty.UnsetValue;
        public object ConvertBack(object value, Type targetType, object parameter,
            CultureInfo culture) => Binding.DoNothing;
    }

    // ------------------------------------------------------------------
    // Chart (native shapes over row totals, central accent)
    // ------------------------------------------------------------------

    private void DrawChart()
    {
        _chart.Children.Clear();
        if (_result is null || _chart.ActualWidth < 60 || _chart.ActualHeight < 60)
            return;

        var spec = CurrentSpec();
        var points = _result.RowLabels
            .Select(l => (Label: DisplayLabel(l),
                Value: _result.RowTotals.GetValueOrDefault(l) ?? 0m))
            .Take(24).ToList();
        if (points.Count == 0)
        {
            AddChartMessage(T("Analysis.NoChartData"));
            return;
        }

        var width = _chart.ActualWidth;
        var height = _chart.ActualHeight;
        var accent = VisuId.ResolveBrushResource("AccentBrush", "#51708E");
        const double pad = 28;
        var plotW = width - pad * 2;
        var plotH = height - pad * 2;

        var title = new TextBlock
        {
            Text = $"{HeaderOf(spec.MeasureField)} · {_context?.CurrencyCode}",
            FontWeight = FontWeights.SemiBold,
            FontSize = 11
        };
        Canvas.SetLeft(title, pad);
        Canvas.SetTop(title, 4);
        _chart.Children.Add(title);

        if (spec.Chart == PivotChart.Pie)
        {
            if (points.Any(p => p.Value < 0m))
            {
                AddChartMessage(T("Analysis.PieRequiresNonNegative"));
                return;
            }

            var total = points.Sum(p => p.Value);
            if (total <= 0m)
            {
                AddChartMessage(T("Analysis.NoPositivePieData"));
                return;
            }

            var palette = new[]
            {
                "#51708E", "#2E7D32", "#1565C0", "#8E24AA", "#EF6C00",
                "#00838F", "#AD1457", "#6D4C41", "#546E7A", "#7CB342",
                "#3949AB", "#C0CA33"
            };
            var radius = Math.Max(12, Math.Min(plotH * 0.43, width * 0.22));
            var center = new Point(Math.Max(radius + 8, width * 0.32),
                pad + plotH * 0.52);
            var legendX = Math.Min(width - 120, center.X + radius + 18);
            var legendWidth = Math.Max(70, width - legendX - 8);
            var startAngle = -90d;

            for (var i = 0; i < points.Count; i++)
            {
                var sweep = (double)(points[i].Value / total * 360m);
                var endAngle = startAngle + sweep;
                var color = (Color)ColorConverter.ConvertFromString(
                    palette[i % palette.Length]);
                var brush = new SolidColorBrush(color);

                if (sweep >= 359.999d)
                {
                    var circle = new Ellipse
                    {
                        Width = radius * 2,
                        Height = radius * 2,
                        Fill = brush,
                        Stroke = Brushes.White,
                        StrokeThickness = 1,
                        ToolTip = Tip(points[i])
                    };
                    Canvas.SetLeft(circle, center.X - radius);
                    Canvas.SetTop(circle, center.Y - radius);
                    _chart.Children.Add(circle);
                }
                else if (sweep > 0.001d)
                {
                    Point OnCircle(double angle)
                    {
                        var radians = angle * Math.PI / 180d;
                        return new Point(center.X + radius * Math.Cos(radians),
                            center.Y + radius * Math.Sin(radians));
                    }

                    var figure = new PathFigure
                    {
                        StartPoint = center,
                        IsClosed = true,
                        IsFilled = true
                    };
                    figure.Segments.Add(new LineSegment(OnCircle(startAngle), true));
                    figure.Segments.Add(new ArcSegment(
                        OnCircle(endAngle), new Size(radius, radius), 0,
                        sweep > 180d, SweepDirection.Clockwise, true));
                    var geometry = new PathGeometry();
                    geometry.Figures.Add(figure);
                    _chart.Children.Add(new System.Windows.Shapes.Path
                    {
                        Data = geometry,
                        Fill = brush,
                        Stroke = Brushes.White,
                        StrokeThickness = 1,
                        ToolTip = Tip(points[i])
                    });
                }

                var swatch = new Rectangle
                {
                    Width = 9, Height = 9, Fill = brush,
                    ToolTip = Tip(points[i])
                };
                Canvas.SetLeft(swatch, legendX);
                Canvas.SetTop(swatch, 30 + i * 20);
                _chart.Children.Add(swatch);

                var legend = new TextBlock
                {
                    Text = $"{points[i].Label}: {points[i].Value.ToString("N2", CultureInfo.CurrentCulture)}",
                    FontSize = 11,
                    MaxWidth = legendWidth,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    ToolTip = Tip(points[i])
                };
                Canvas.SetLeft(legend, legendX + 14);
                Canvas.SetTop(legend, 27 + i * 20);
                _chart.Children.Add(legend);
                startAngle = endAngle;
            }
            return;
        }

        var min = Math.Min(0m, points.Min(p => p.Value));
        var max = Math.Max(0m, points.Max(p => p.Value));
        if (max == min)
            max = min + 1m;
        double Y(decimal value) => pad + plotH
            - (double)((value - min) / (max - min)) * plotH;
        double X(decimal value) => pad
            + (double)((value - min) / (max - min)) * plotW;
        var zeroY = Y(0m);
        var zeroX = X(0m);
        var axis = new Line
        {
            X1 = spec.Chart == PivotChart.Bar ? zeroX : pad,
            X2 = spec.Chart == PivotChart.Bar ? zeroX : pad + plotW,
            Y1 = spec.Chart == PivotChart.Bar ? pad : zeroY,
            Y2 = spec.Chart == PivotChart.Bar ? pad + plotH : zeroY,
            Stroke = VisuId.ResolveBrushResource("BorderBrush", "#B0BEC5"),
            StrokeThickness = 1
        };
        _chart.Children.Add(axis);

        if (spec.Chart == PivotChart.Bar)
        {
            var slot = plotH / points.Count;
            for (var i = 0; i < points.Count; i++)
            {
                var valueX = X(points[i].Value);
                var bar = new Rectangle
                {
                    Width = Math.Max(1, Math.Abs(valueX - zeroX)),
                    Height = Math.Max(2, slot - 4),
                    Fill = accent,
                    ToolTip = Tip(points[i])
                };
                Canvas.SetLeft(bar, Math.Min(zeroX, valueX));
                Canvas.SetTop(bar, pad + i * slot + 2);
                _chart.Children.Add(bar);
                AddChartLabel(points[i].Label, 2, pad + i * slot + 2);
            }
            return;
        }

        var slotW = plotW / points.Count;
        if (spec.Chart == PivotChart.Line)
        {
            var line = new Polyline
            {
                Stroke = accent,
                StrokeThickness = 2,
                Points = new PointCollection(points.Select((p, i) =>
                    new Point(pad + slotW * (i + 0.5), Y(p.Value))))
            };
            _chart.Children.Add(line);
            for (var i = 0; i < points.Count; i++)
            {
                var dot = new Ellipse
                {
                    Width = 8, Height = 8, Fill = accent,
                    ToolTip = Tip(points[i])
                };
                Canvas.SetLeft(dot, pad + slotW * (i + 0.5) - 4);
                Canvas.SetTop(dot, Y(points[i].Value) - 4);
                _chart.Children.Add(dot);
                AddChartLabel(points[i].Label, pad + slotW * i,
                    height - pad + 4);
            }
            return;
        }

        for (var i = 0; i < points.Count; i++)
        {
            var valueY = Y(points[i].Value);
            var bar = new Rectangle
            {
                Width = Math.Max(2, slotW - 6),
                Height = Math.Max(1, Math.Abs(zeroY - valueY)),
                Fill = accent,
                ToolTip = Tip(points[i])
            };
            Canvas.SetLeft(bar, pad + slotW * i + 3);
            Canvas.SetTop(bar, Math.Min(zeroY, valueY));
            _chart.Children.Add(bar);
            AddChartLabel(points[i].Label, pad + slotW * i,
                height - pad + 4);
        }
    }

    private void AddChartMessage(string message)
    {
        var block = new TextBlock
        {
            Text = message,
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            MaxWidth = Math.Max(100, _chart.ActualWidth - 32),
            Foreground = VisuId.ResolveBrushResource("TextBrush", "#263238")
        };
        Canvas.SetLeft(block, 16);
        Canvas.SetTop(block, Math.Max(24, _chart.ActualHeight / 2 - 12));
        _chart.Children.Add(block);
    }

    private string Tip((string Label, decimal Value) point)
        => $"{point.Label}: {point.Value.ToString("N2", CultureInfo.CurrentCulture)} {_context?.CurrencyCode}";

    private void AddChartLabel(string text, double left, double top)
    {
        var label = new TextBlock
        {
            Text = text, FontSize = 11,
            TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 90
        };
        Canvas.SetLeft(label, left);
        Canvas.SetTop(label, top);
        _chart.Children.Add(label);
    }

    // ------------------------------------------------------------------
    // Drillthrough
    // ------------------------------------------------------------------

    private void DrillSelected()
    {
        if (_result is null || _pivotGrid.SelectedCells.Count == 0)
            return;
        var cell = _pivotGrid.SelectedCells[0];
        if (cell.Item is not Dictionary<string, object?> row)
            return;
        var rowIndex = _pivotGrid.Items.IndexOf(row);
        var colIndex = cell.Column.DisplayIndex;
        var isTotalRow = rowIndex == _result.RowLabels.Count;
        var isTotalCol = colIndex == _result.ColLabels.Count + 1;
        if (colIndex == 0)
            return;
        IEnumerable<IReadOnlyDictionary<string, object?>> source;
        string caption;
        if (!isTotalRow && !isTotalCol)
        {
            var key = (_result.RowLabels[rowIndex], _result.ColLabels[colIndex - 1]);
            source = _result.SourceRows.GetValueOrDefault(key)
                ?? Array.Empty<IReadOnlyDictionary<string, object?>>();
            caption = $"{DisplayLabel(key.Item1)} · {DisplayLabel(key.Item2)}";
        }
        else if (!isTotalRow)
        {
            var label = _result.RowLabels[rowIndex];
            source = _result.SourceRows
                .Where(kv => kv.Key.Row == label).SelectMany(kv => kv.Value);
            caption = DisplayLabel(label);
        }
        else if (!isTotalCol)
        {
            var label = _result.ColLabels[colIndex - 1];
            source = _result.SourceRows
                .Where(kv => kv.Key.Col == label).SelectMany(kv => kv.Value);
            caption = DisplayLabel(label);
        }
        else
        {
            source = _result.SourceRows.SelectMany(kv => kv.Value);
            caption = T("Reports.Totals");
        }
        var rows = source.ToList();
        _drillTitle.Text = string.Format(CultureInfo.CurrentCulture,
            Composite(T("Analysis.DrillTitle")), caption, rows.Count);
        _drillGrid.Columns.Clear();
        foreach (var field in _fields)
            _drillGrid.Columns.Add(new DataGridTextColumn
            {
                Header = field.Header,
                Binding = new Binding($"[{field.Key}]"),
                Width = 130,
                ElementStyle = field.Numeric
                    ? F2Ui.CenterAlignStyle : F2Ui.StartAlignStyle
            });
        _drillGrid.ItemsSource = rows;
    }

    // ------------------------------------------------------------------
    // Saved views + export
    // ------------------------------------------------------------------

    private static string CompanyId => AppState.CurrentCompanyCode ?? string.Empty;
    private static string UserName => AppState.CurrentUser?.Username ?? string.Empty;

    private async Task LoadViewsAsync()
    {
        if (_context is null)
            return;
        try
        {
            _views = (await AnalysisRepo.ListAsync(
                CompanyId, _context.ReportKey, UserName)).ToList();
            _binding = true;
            try
            {
                _savedViews.ItemsSource = _views
                    .Select(v => new Opt(v.Id,
                        v.IsShared ? $"{v.Name} ({v.OwnerUser})" : v.Name))
                    .ToList();
                _savedViews.SelectedItem = null;
            }
            finally { _binding = false; }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.DatabaseQueryFailed, ex,
                "RptAnV.LoadViewsAsync");
            _status.Text = T("Analysis.ViewsLoadFailed");
        }
    }

    private async Task SaveViewAsync()
    {
        if (_context is null)
            return;
        try
        {
            if (!AppHost.Permissions.Has(PermCat.Reporting.AnalysisManage))
                throw new AppError(ErrorCodes.WindowOperationFailed,
                    T("Analysis.PermissionDenied"));
            await AnalysisRepo.SaveAsync(CompanyId, _context.ReportKey,
                UserName, _viewName.Text.Trim(), _shared.IsChecked == true,
                CurrentSpec());
            _status.Text = T("Analysis.ViewSaved");
            await LoadViewsAsync();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(
                ex is AppError coded ? coded.Code : ErrorCodes.DatabaseQueryFailed,
                ex, "RptAnV.SaveViewAsync");
            _status.Text = ex.Message;
        }
    }

    private async Task DeleteViewAsync()
    {
        if (_context is null || _savedViews.SelectedItem is not Opt opt)
        {
            _status.Text = T("Analysis.SelectViewFirst");
            return;
        }
        try
        {
            if (!AppHost.Permissions.Has(PermCat.Reporting.AnalysisManage))
                throw new AppError(ErrorCodes.WindowOperationFailed,
                    T("Analysis.PermissionDenied"));
            var deleted = await AnalysisRepo.DeleteAsync(
                CompanyId, _context.ReportKey, UserName, opt.Value);
            _status.Text = deleted
                ? T("Analysis.ViewDeleted") : T("Analysis.ViewNotOwned");
            await LoadViewsAsync();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.DatabaseQueryFailed, ex,
                "RptAnV.DeleteViewAsync");
            _status.Text = ex.Message;
        }
    }

    private void Export(bool pdf)
    {
        if (_context is null || _result is null || _context.Owner is null)
            return;
        try
        {
            if (!AppHost.Permissions.Has(PermCat.Reporting.Export))
                throw new AppError(ErrorCodes.WindowOperationFailed,
                    T("Analysis.PermissionDenied"));
            var spec = CurrentSpec();
            var columns = new List<RptCol>
            {
                new() { Key = "__row", HeaderTextKey = HeaderOf(spec.RowField),
                        Type = RptColType.Text, Width = 180 }
            };
            columns.AddRange(_result.ColLabels.Select(l => new RptCol
            {
                Key = ColKey(l), HeaderTextKey = DisplayLabel(l),
                Type = RptColType.Money, Width = 130
            }));
            columns.Add(new RptCol
            {
                Key = "__total", HeaderTextKey = T("Reports.Totals"),
                Type = RptColType.Money, Width = 130
            });
            var rows = _pivotGrid.Items.Cast<Dictionary<string, object?>>()
                .Select(r => (IReadOnlyDictionary<string, object?>)r).ToList();
            var model = new XptServ.ExportModel
            {
                ReportKey = _context.ReportKey + ".Analysis",
                Title = $"{_context.Title} · {T("Analysis.Title")}",
                CompanyName = _context.CompanyDisplay,
                GeneratedBy = _context.UserDisplay,
                FilterSummary = $"{HeaderOf(spec.RowField)} x " +
                    $"{HeaderOf(spec.ColField)} · {HeaderOf(spec.MeasureField)} " +
                    $"({_context.CurrencyCode})",
                Columns = columns,
                Rows = rows,
                Rtl = FlowDirection == FlowDirection.RightToLeft,
                Translate = key => key
            };
            if (pdf)
                XptServ.ExportPdf(_context.Owner, model);
            else
                XptServ.ExportExcel(_context.Owner, model);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(
                ex is AppError coded ? coded.Code : ErrorCodes.WindowOperationFailed,
                ex, "RptAnV.Export");
            _status.Text = ex.Message;
        }
    }
}
