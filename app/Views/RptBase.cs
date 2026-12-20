using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using ShouTech.App.Configuration;
using ShouTech.App.Interaction;
using ShouTech.App.Reporting;
using ShouTech.App.Services;

using ShouTech.Domain;
namespace ShouTech.App.Views;

/// <summary>
/// Base window for every report in ShouTech ERP.
///
/// Each report is an independent window class (per product decision) that
/// inherits this base and only supplies:
///   - <see cref="BuildDefinition"/>   columns + filters
///   - <see cref="LoadDataAsync"/>     rows for the current filter values
///
/// The base provides, uniformly and without duplicated code:
///   filter bar, column chooser (per-user persisted), zebra striping bound to
///   the central theme, professional Excel/PDF export, encrypted branch export,
///   paginated printing, live re-localization, and full shell context
///   (language, flow direction, theme, company, user).
/// </summary>
public abstract class RptBase : BaseWin
{
    // The whole report family shares one tint: reports are read/print
    // surfaces, and a single recognizable report color keeps them distinct
    // from the entry windows they summarize.
    protected override string? ScheduleTintName => "Silver";

    private static readonly ConcurrentDictionary<string, CompositeFormat> StatusFormats = new(StringComparer.Ordinal);
    private readonly Grid _root = new();
    // Report filter scheme: ONE 3-pair form grid for every report — side
    // labels, star field columns, filters flow row by row so edges align
    // across all reports (Phenix rule; docs/WINDOW_PROPORTIONS.md).
    private readonly Grid _filterBar = CreateFormGrid(3);
    private readonly DataGrid _grid = new();
    private readonly TextBlock _title = new();
    private readonly TextBlock _status = new();
    private readonly TextBlock _totals = new();
    private readonly Button _refresh = new();
    private readonly TextBox _search = new();
    private int _searchCursor = -1;
    private DataGridRow? _highlightedRow;
    private readonly List<DataGridCell> _highlightedCells = new();
    private readonly Button _print = new();
    private readonly Button _preview = new();
    private readonly Border _filterHost = new();
    private readonly TabControl _tabs = new();
    private readonly TabItem _reportTab = new();
    private readonly TabItem _analysisTab = new();
    private readonly RptAnV _analysis = new();
    private readonly Border _totalsBar = new();

    private readonly Dictionary<string, Control> _filterControls = new(StringComparer.Ordinal);
    private RptDef? _def;
    private RptData? _data;
    private List<RptCol> _activeColumns = new();
    private bool _hasSavedColumnLayout;

    /// <summary>Builds the static definition (columns + filters) of the report.</summary>
    protected abstract RptDef BuildDefinition();

    /// <summary>Loads report rows for the collected filter values.</summary>
    protected abstract Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct);

    /// <summary>Controls whether a report loads immediately when opened.</summary>
    protected virtual bool LoadOnOpen => true;

    /// <summary>Allows chart-first reports to open on their analysis surface.</summary>
    protected virtual bool ShowAnalysisOnOpen => false;

    protected virtual bool MaterialFilterPicker => true;

    /// <summary>Optional row drill-through. Reports remain read-only; derived
    /// reports may navigate to the exact source document on a row double-click.</summary>
    protected virtual Task OpenRowAsync(IReadOnlyDictionary<string, object?> row)
        => Task.CompletedTask;

    /// <summary>Optional: choices for warehouse filters (id + display text).</summary>
    protected virtual IReadOnlyList<KeyValuePair<string, string>> LoadWarehouseChoices()
        => Array.Empty<KeyValuePair<string, string>>();

    /// <summary>Optional: choices for material-group filters (id + display text).</summary>
    protected virtual IReadOnlyList<KeyValuePair<string, string>> LoadMaterialGroupChoices()
        => Array.Empty<KeyValuePair<string, string>>();

    // Sales filters (S2-R1): choices come from the company masters
    // through RptQuery by default; a window may override.
    protected virtual IReadOnlyList<KeyValuePair<string, string>> LoadCustomerChoices()
        => RptQuery.CustomerChoices();

    protected virtual IReadOnlyList<KeyValuePair<string, string>> LoadRepChoices()
        => RptQuery.RepChoices();

    protected virtual IReadOnlyList<KeyValuePair<string, string>> LoadCostCenterChoices()
        => RptQuery.CostCenterChoices();

    protected virtual IReadOnlyList<KeyValuePair<string, string>> LoadCurrencyChoices()
        => RptQuery.CurrencyChoices();

    protected RptBase()
    {
        Width = 1040;
        Height = 620;
        MinWidth = 660;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        BuildLayout();
        Loaded += async (_, _) =>
        {
            if (LoadOnOpen)
            {
                await RefreshAsync();
                return;
            }

            try
            {
                _def ??= BuildDefinition();
                if (_filterControls.Count == 0 && _def.Filters.Count > 0)
                    BuildFilters();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "RptBase.InitializeDeferredFilters");
                ShowError("Report.LoadFailed");
            }
        };
    }

    // ------------------------------------------------------------------
    // Layout
    // ------------------------------------------------------------------

    private void BuildLayout()
    {
        _root.Margin = new Thickness(8);
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // report title
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // filters and report surface
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // totals
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // status
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // actions

        Grid.SetRow(_title, 0);
        _title.FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(18);
        _title.FontWeight = FontWeights.SemiBold;
        _title.Margin = new Thickness(0);

        _filterHost.Width = 286;
        _filterHost.MinWidth = 238;
        _filterHost.MaxWidth = 330;
        _filterHost.HorizontalAlignment = HorizontalAlignment.Stretch;
        _filterHost.VerticalAlignment = VerticalAlignment.Stretch;
        _filterHost.Padding = new Thickness(10, 8, 10, 8);
        _filterHost.CornerRadius = new CornerRadius(6);
        _filterHost.BorderThickness = new Thickness(1);
        _filterHost.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        _filterHost.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        _filterHost.Child = _filterBar;
        var toolbar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            
        };
        FlowAlign.End(toolbar);
        _refresh.MinWidth = ShouTech.App.Services.VisuId.ButtonMinWidth;
        _refresh.Click += async (_, _) => await RefreshAsync();
        _preview.MinWidth = ShouTech.App.Services.VisuId.ButtonMinWidth;
        _preview.Margin = new Thickness(8, 0, 0, 0);
        _preview.Click += OnPreviewClick;
        _print.MinWidth = ShouTech.App.Services.VisuId.ButtonMinWidth;
        _print.Margin = new Thickness(8, 0, 0, 0);
        _print.Click += OnPrintClick;
        foreach (var button in new[] { _refresh, _preview, _print })
            button.SetResourceReference(StyleProperty, "VisuButtonStyle");

        var heading = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_title, 0);
        heading.Children.Add(_title);
        toolbar.Children.Add(_refresh);
        toolbar.Children.Add(_preview);
        toolbar.Children.Add(_print);
        Grid.SetRow(heading, 0);
        _root.Children.Add(heading);

        var reportBody = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        reportBody.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        reportBody.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_filterHost, 0);
        reportBody.Children.Add(_filterHost);

        var reportSurface = new Grid { Margin = new Thickness(10, 0, 0, 0) };
        reportSurface.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        reportSurface.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(reportSurface, 1);
        reportBody.Children.Add(reportSurface);

        var searchRow = new Grid { Margin = new Thickness(0, 0, 0, 5) };
        searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _search.MinWidth = 240;
        _search.MaxWidth = 520;
        _search.Height = ShouTech.App.Services.VisuId.FieldHeight;
        _search.VerticalContentAlignment = VerticalAlignment.Center;
        _search.SetResourceReference(StyleProperty, "VisuTextBoxStyle");
        _search.ToolTip = T("Common.Search");
        _search.TextChanged += (_, _) => _searchCursor = -1;
        _search.KeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Enter) return;
            e.Handled = true;
            FindNextInGrid();
        };
        Grid.SetColumn(_search, 0);
        searchRow.Children.Add(_search);
        Grid.SetRow(searchRow, 0);
        reportSurface.Children.Add(searchRow);

        ConfigureGrid();
        // Analysis tab over the same filtered dataset (pivot/chart/
        // slicers/drillthrough/saved views); permission-gated, the
        // report tab remains the default surface.
        _reportTab.Content = _grid;
        _analysisTab.Content = _analysis;
        _tabs.Items.Add(_reportTab);
        _tabs.Items.Add(_analysisTab);
        _tabs.SetResourceReference(StyleProperty, "VisuTabControlStyle");
        Grid.SetRow(_tabs, 1);
        reportSurface.Children.Add(_tabs);

        Grid.SetRow(reportBody, 1);
        _root.Children.Add(reportBody);

        _totalsBar.Padding = new Thickness(6, 3, 6, 3);
        _totalsBar.Margin = new Thickness(0, 4, 0, 0);
        _totalsBar.CornerRadius = new CornerRadius(6);
        _totalsBar.SetResourceReference(Border.BackgroundProperty, "SurfaceSecondaryBrush");
        _totalsBar.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        _totalsBar.BorderThickness = new Thickness(1);
        _totalsBar.Visibility = Visibility.Collapsed;
        _totals.FontWeight = FontWeights.Bold;
        _totalsBar.Child = _totals;
        Grid.SetRow(_totalsBar, 2);
        _root.Children.Add(_totalsBar);

        _status.Margin = new Thickness(0, 3, 0, 0);
        _status.FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(10);
        _status.Opacity = 0.75;
        Grid.SetRow(_status, 3);
        _root.Children.Add(_status);

        // Action bar at the BOTTOM of the window (layout rule): the report
        // commands (Refresh / Columns / Export / Print) live under the status
        // line instead of in the title row.
        // Explorer-style bottom command bar: flat, transparent, subtle 1px top divider.
        var actionBar = new Border
        {
            Child = toolbar,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 6, 0, 0),
            Margin = new Thickness(0, 6, 0, 0)
        };
        actionBar.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        Grid.SetRow(actionBar, 4);
        _root.Children.Add(actionBar);

        Content = _root;
    }

    private void ConfigureGrid()
    {
        _grid.AutoGenerateColumns = false;
        _grid.IsReadOnly = true;
        _grid.CanUserResizeColumns = true;
        _grid.CanUserReorderColumns = true;
        _grid.CanUserSortColumns = true;
        _grid.SelectionMode = DataGridSelectionMode.Single;
        _grid.SelectionUnit = DataGridSelectionUnit.FullRow;
        _grid.MouseDoubleClick += async (_, e) =>
        {
            if (_grid.SelectedItem is not IReadOnlyDictionary<string, object?> row)
                return;
            if (e.OriginalSource is not DependencyObject source ||
                ItemsControl.ContainerFromElement(_grid, source) is not DataGridRow)
                return;
            try
            {
                await OpenRowAsync(row);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "RptBase.OpenRowAsync");
                MessageBox.Show(this, T("Report.OpenSourceFailed"), Title,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
        // Excel-like grids (owner spec item 1): numbered row
        // headers on every report grid — one central switch here
        // covers all 71 RptBase-derived report windows.
        GridEngine.ApplyStandard(_grid, "TableSurfaceBrush", "TableAlternateRowBrush");
        _grid.AlternationCount = 2;
        _grid.SetResourceReference(StyleProperty, "VisuDataGridStyle");
        _grid.SetResourceReference(DataGrid.ColumnHeaderStyleProperty, "VisuDataGridHeaderStyle");
        _grid.SetResourceReference(DataGrid.RowStyleProperty, "VisuDataGridRowStyle");
        _grid.SetResourceReference(DataGrid.CellStyleProperty, "VisuDataGridCellStyle");
        _grid.BorderThickness = new Thickness(1);
        _grid.SetResourceReference(DataGrid.BorderBrushProperty, "BorderBrush");
        _grid.EnableRowVirtualization = true;
        _grid.EnableColumnVirtualization = true;
    }

    // ------------------------------------------------------------------
    // Filters
    // ------------------------------------------------------------------

    private void BuildFilters()
    {
        _filterBar.Children.Clear();
        _filterControls.Clear();
        _filterHost.Visibility = _def!.Filters.Count == 0
            ? Visibility.Collapsed
            : Visibility.Visible;

        if (_def.Filters.Count == 0)
        {
            _filterHost.Child = _filterBar;
            return;
        }

        var groupedFilters = _def.Filters
            .GroupBy(filter => filter.TabTextKey ?? ResolveFilterTabKey(filter))
            .ToList();

        if (groupedFilters.Count == 1)
        {
            _filterHost.Child = _filterBar;
            var flatIndex = 0;
            foreach (var filter in groupedFilters[0])
                AddFilterField(_filterBar, flatIndex++, filter);
            return;
        }

        var tabs = new TabControl
        {
            TabStripPlacement = Dock.Left,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch
        };
        tabs.SetResourceReference(StyleProperty, "VisuTabControlStyle");
        foreach (var group in groupedFilters)
        {
            var bar = CreateFormGrid(1);
            var index = 0;
            foreach (var filter in group)
                AddFilterField(bar, index++, filter);
            tabs.Items.Add(new TabItem
            {
                Header = T(group.Key),
                Content = bar
            });
        }
        _filterHost.Child = tabs;
    }

    private static string ResolveFilterTabKey(RptFlt filter)
    {
        return filter.Kind switch
        {
            RptFltKind.DateFrom or RptFltKind.DateTo =>
                "Reports.MaterialMovesTabs.Operation",
            RptFltKind.Warehouse or RptFltKind.MaterialGroup or
            RptFltKind.MaterialClass or RptFltKind.Material or
            RptFltKind.Customer or RptFltKind.Rep or
            RptFltKind.CostCenter or RptFltKind.Currency =>
                "Reports.MaterialMovesTabs.Material",
            _ when filter.Key.Contains("doc", StringComparison.OrdinalIgnoreCase) ||
                   filter.Key.Contains("number", StringComparison.OrdinalIgnoreCase) ||
                   filter.Key.Contains("status", StringComparison.OrdinalIgnoreCase) =>
                "Reports.MaterialMovesTabs.Document",
            _ => "Reports.MaterialMovesTabs.Operation"
        };
    }

    private void AddFilterField(Grid bar, int index, RptFlt flt)
    {
        Control input = flt.Kind switch
        {
            RptFltKind.DateFrom or RptFltKind.DateTo => new DatePicker
            {
                MinWidth = ShouTech.App.Services.VisuId.FieldWidthShort
            },
            RptFltKind.Choice => BuildCombo(flt.Choices, localizeItems: true),
            RptFltKind.Warehouse => BuildWarehouseCombo(),
            RptFltKind.MaterialGroup => BuildCombo(LoadMaterialGroupChoices()),
            RptFltKind.Customer => BuildCombo(LoadCustomerChoices()),
            RptFltKind.Rep => BuildCombo(LoadRepChoices()),
            RptFltKind.CostCenter => BuildCombo(LoadCostCenterChoices()),
            RptFltKind.Currency => BuildCombo(LoadCurrencyChoices()),
            RptFltKind.Material => new TextBox
            {
                MinWidth = ShouTech.App.Services.VisuId.FieldWidthMedium,
                ToolTip = T("Inventory.MaterialFilterHint")
            },
            _ => new TextBox { MinWidth = ShouTech.App.Services.VisuId.FieldWidthShort }
        };

        if (flt.DefaultValue is DateTime date && input is DatePicker datePicker)
            datePicker.SelectedDate = date;
        else if (flt.DefaultValue is string text && input is TextBox textBox)
            textBox.Text = text;
        else if (flt.DefaultValue is string choice && input is ComboBox combo)
        {
            var match = combo.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(item => string.Equals(
                    item.Tag as string, choice, StringComparison.Ordinal));
            if (match is not null)
                combo.SelectedItem = match;
        }

        UIElement filterCell = input;
        if (flt.Kind == RptFltKind.Material && input is TextBox materialFilter)
        {
            ApplyFieldStyle(materialFilter);
            materialFilter.TextChanged += (_, _) => materialFilter.Tag = null;
            if (!MaterialFilterPicker)
            {
                materialFilter.KeyDown += async (_, e) =>
                {
                    if (e.Key != System.Windows.Input.Key.Enter)
                        return;
                    e.Handled = true;
                    await RefreshAsync();
                };
            }
        }
        else
        {
            input.KeyDown += async (_, e) =>
            {
                if (e.Key != System.Windows.Input.Key.Enter)
                    return;
                e.Handled = true;
                await RefreshAsync();
            };
        }

        AddFormField(bar, index / 3, index % 3, flt.LabelTextKey, filterCell);
        _filterControls[flt.Key] = input;
    }

    private ComboBox BuildWarehouseCombo()
    {
        var combo = BuildCombo(LoadWarehouseChoices());
        try
        {
            var main = ShouTech.App.Services.MatRepo.LoadWarehouses()
                .FirstOrDefault(item => item.IsDefault && item.IsActive);
            if (main is not null)
            {
                var code = main.Code.ToString(CultureInfo.InvariantCulture);
                var option = combo.Items.OfType<ComboBoxItem>()
                    .FirstOrDefault(item => string.Equals(
                        item.Tag as string, code, StringComparison.OrdinalIgnoreCase));
                if (option is not null)
                    combo.SelectedItem = option;
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex,
                "RptBase.BuildWarehouseCombo");
        }
        return combo;
    }

    private static ComboBox BuildCombo(
        IReadOnlyList<KeyValuePair<string, string>>? choices,
        bool localizeItems = false)
    {
        var combo = new ComboBox
        {
            MinWidth = ShouTech.App.Services.VisuId.FieldWidthMedium,
            IsEditable = true,
            IsTextSearchEnabled = true,
            StaysOpenOnEdit = true
        };
        if (choices != null)
        {
            foreach (var (value, display) in choices)
                combo.Items.Add(new ComboBoxItem
                {
                    Content = localizeItems ? T(display) : display,
                    Tag = value
                });
        }
        if (combo.Items.Count > 0)
            combo.SelectedIndex = 0;
        return combo;
    }

    private RptFltValues CollectFilters()
    {
        var values = new RptFltValues();
        foreach (var (key, control) in _filterControls)
        {
            switch (control)
            {
                case DatePicker dp:
                    values.Set(key, dp.SelectedDate);
                    break;
                case ComboBox cb:
                    values.Set(key,
                        (cb.SelectedItem as ComboBoxItem)?.Tag as string
                        ?? (string.IsNullOrWhiteSpace(cb.Text) ? null : cb.Text.Trim()));
                    break;
                case TextBox tb:
                    values.Set(
                        key,
                        tb.Tag as string ??
                        (string.IsNullOrWhiteSpace(tb.Text) ? null : tb.Text.Trim()));
                    break;
            }
        }
        return values;
    }

    // ------------------------------------------------------------------
    // Data + columns
    // ------------------------------------------------------------------

    private async Task RefreshAsync()
    {
        _refresh.IsEnabled = false;
        try
        {
            // Definition/filter construction lives inside the try since
            // Step 6: filter choice loaders query the database
            // (RptQuery.WarehouseChoices), and a query failure there must
            // surface through this same path now that RptQuery throws
            // cataloged errors instead of returning empty sets (RC-5).
            _def ??= BuildDefinition();
            if (_filterControls.Count == 0 && _def.Filters.Count > 0)
                BuildFilters();

            _data = await LoadDataAsync(CollectFilters(), CancellationToken.None);
            ApplyColumnLayout();
            BindGrid();
            RenderTotals();
            BindAnalysis();
            if (ShowAnalysisOnOpen && _analysisTab.Visibility == Visibility.Visible)
                _tabs.SelectedItem = _analysisTab;
        }
        catch (Exception exL366)
        {
            // A cataloged AppError was already reported centrally by its
            // source (e.g. RptQuery reports DB-1005); report only the
            // failures that arrive unreported, so one failure = one log.
            if (exL366 is not ShouTech.Domain.AppError)
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL366, "RptBase.RefreshAsync");

            // Keep the report surface structurally usable when its data query
            // fails. A database/query error must not leave users with an empty
            // shell or a stray placeholder column instead of the report headers.
            try
            {
                _def ??= BuildDefinition();
                ApplyColumnLayout();
                _data = new RptData
                {
                    Columns = _def.Columns,
                    Rows = Array.Empty<IReadOnlyDictionary<string, object?>>()
                };
                BindGrid();
                RenderTotals();
                BindAnalysis();
            }
            catch (Exception layoutException)
            {
                AppHost.Errors.Report(
                    ErrorCodes.WindowOperationFailed,
                    layoutException,
                    "RptBase.RefreshAsync.RenderFallback");
            }

            ShowError("Report.LoadFailed");
        }
        finally
        {
            _refresh.IsEnabled = true;
        }
    }

    /// <summary>Feeds the Analysis tab the same filtered rows the
    /// grid shows, with the visible columns as its fields.</summary>
    private void BindAnalysis()
    {
        _analysisTab.Visibility = ShowAnalysisOnOpen ||
            AppHost.Permissions.Has(PermCat.Reporting.AnalysisView)
                ? Visibility.Visible : Visibility.Collapsed;
        if (_data is null || _def is null)
            return;
        var fields = _orderedAll
            .Where(c => _visibility.GetValueOrDefault(c.Key))
            .Select(c => new RptAnV.Field(c.Key, T(c.HeaderTextKey),
                RptRend.IsNumeric(c.Type),
                c.Type is RptColType.Date or RptColType.DateTime))
            .ToList();
        _analysis.Bind(
            new RptAnV.Context(_def.ReportKey, T(_def.TitleTextKey),
                CurrentCompanyDisplay, CurrentUserDisplay,
                UsrPref.Load().CurrencyCode, this),
            fields, _data.Rows);
    }

    /// <summary>Applies the saved per-user column layout (visibility, order, width).</summary>
    private void ApplyColumnLayout()
    {
        var saved = WinPref.LoadReportColumns(ColumnScope());
        var byKey = _def!.Columns.ToDictionary(c => c.Key, StringComparer.Ordinal);

        _hasSavedColumnLayout = saved is { Count: > 0 };
        if (saved != null)
        {
            _activeColumns = saved
                .OrderBy(s => s.Order)
                .Where(s => byKey.ContainsKey(s.Key))
                .Select(s =>
                {
                    var col = byKey[s.Key];
                    col.Width = s.Width > 0 ? s.Width : col.Width;
                    return new KeyValuePair<RptCol, bool>(col, s.Visible || !col.AllowHide);
                })
                .Where(p => p.Value)
                .Select(p => p.Key)
                .Concat(byKey.Values.Where(c => saved.All(s => s.Key != c.Key)))
                .ToList();
        }
        else
        {
            _activeColumns = _def.Columns.Where(c => c.VisibleByDefault || !c.AllowHide).ToList();
        }

        // A saved layout can become stale after a report definition changes.
        // Never allow an all-hidden persisted state to produce a blank report
        // surface; recover the definition's default visible columns.
        if (_activeColumns.Count == 0)
            _activeColumns = _def.Columns
                .Where(c => c.VisibleByDefault || !c.AllowHide)
                .ToList();
        if (_activeColumns.Count == 0 && _def.Columns.Count > 0)
            _activeColumns.Add(_def.Columns[0]);

        // Visibility flags for the chooser dialog.
        _visibility = _def.Columns.ToDictionary(
            c => c.Key,
            c => _activeColumns.Any(a => a.Key == c.Key),
            StringComparer.Ordinal);
        _orderedAll = _activeColumns
            .Concat(_def.Columns.Where(c => !_activeColumns.Any(a => a.Key == c.Key)))
            .ToList();
    }

    private Dictionary<string, bool> _visibility = new(StringComparer.Ordinal);
    private List<RptCol> _orderedAll = new();

    private void BindGrid()
    {
        _grid.Columns.Clear();
        foreach (var col in _orderedAll.Where(c => _visibility.GetValueOrDefault(c.Key)))
        {
            var isLastVisible = _orderedAll
                .Where(c => _visibility.GetValueOrDefault(c.Key))
                .LastOrDefault()?.Key == col.Key;
            var textCol = new DataGridTextColumn
            {
                Header = T(col.HeaderTextKey),
                Binding = new Binding($"[{col.Key}]"),
                Width = isLastVisible && !_hasSavedColumnLayout
                    ? new DataGridLength(1, DataGridLengthUnitType.Star)
                    : new DataGridLength(Math.Max(48, col.Width))
            };

            var style = new Style(typeof(TextBlock));
            if (RptRend.IsNumeric(col.Type))
            {
                style.Setters.Add(new Setter(FlowAlign.LtrContentProperty, true));
                style.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Center));
            }
            else if (col.Type is RptColType.Date or RptColType.DateTime)
            {
                style.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Center));
            }
            else
            {
                // Text cells inherit FlowDirection from the window/grid, so
                // TextAlignment.Left always places text at the reading-start edge.
                style.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Left));
            }
            style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(1, 0, 1, 0)));
            style.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center));
            textCol.ElementStyle = style;

            if (RptRend.IsNumeric(col.Type) || col.Type is RptColType.Date or RptColType.DateTime)
            {
                textCol.Binding.StringFormat = col.Type switch
                {
                    RptColType.Money or RptColType.FractionalNumber => col.Format ?? "N2",
                    RptColType.WholeNumber => col.Format ?? "N0",
                    RptColType.Percent => col.Format ?? "P1",
                    RptColType.Date => "yyyy-MM-dd",
                    RptColType.DateTime => "yyyy-MM-dd HH:mm",
                    _ => col.Format
                };
            }

            _grid.Columns.Add(textCol);
        }

        _grid.ItemsSource = _data?.Rows;
        _searchCursor = -1;
        ClearSearchHighlight();
        ApplySavedSort();
        UpdateStatus();
    }

    private void FindNextInGrid()
    {
        var term = _search.Text.Trim();
        if (term.Length == 0 || _data?.Rows.Count is not > 0)
            return;

        var columns = _orderedAll.Where(column => _visibility.GetValueOrDefault(column.Key)).ToList();
        if (columns.Count == 0)
            return;

        var cellCount = _data.Rows.Count * columns.Count;
        for (var offset = 1; offset <= cellCount; offset++)
        {
            var candidate = (_searchCursor + offset) % cellCount;
            var rowIndex = candidate / columns.Count;
            var columnIndex = candidate % columns.Count;
            var column = columns[columnIndex];
            var row = _data.Rows[rowIndex];
            if (!row.TryGetValue(column.Key, out var value) || value is null)
                continue;

            var displayed = Convert.ToString(value, CultureInfo.CurrentCulture) ?? string.Empty;
            var invariant = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
            if (displayed.IndexOf(term, StringComparison.CurrentCultureIgnoreCase) < 0 &&
                invariant.IndexOf(term, StringComparison.OrdinalIgnoreCase) < 0)
                continue;

            _searchCursor = candidate;
            ClearSearchHighlight();
            _grid.SelectedItem = row;
            _grid.CurrentCell = new DataGridCellInfo(row, _grid.Columns[columnIndex]);
            _grid.ScrollIntoView(row, _grid.Columns[columnIndex]);
            _grid.Dispatcher.BeginInvoke(new Action(() => HighlightSearchRow(rowIndex)),
                System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        _searchCursor = -1;
        ClearSearchHighlight();
        System.Media.SystemSounds.Beep.Play();
    }

    private void HighlightSearchRow(int rowIndex)
    {
        if (rowIndex < 0 || rowIndex >= _grid.Items.Count)
            return;
        var row = _grid.ItemContainerGenerator.ContainerFromIndex(rowIndex) as DataGridRow;
        if (row is null) return;

        _highlightedRow = row;
        var highlight = new SolidColorBrush(Color.FromRgb(255, 235, 120));
        var border = new SolidColorBrush(Color.FromRgb(190, 145, 20));
        row.Background = highlight;
        row.Foreground = Brushes.Black;

        var presenter = FindVisualChild<DataGridCellsPresenter>(row);
        if (presenter is null) return;
        for (var index = 0; index < _grid.Columns.Count; index++)
        {
            if (presenter.ItemContainerGenerator.ContainerFromIndex(index) is not DataGridCell cell)
                continue;
            _highlightedCells.Add(cell);
            cell.Background = highlight;
            cell.Foreground = Brushes.Black;
            cell.BorderBrush = border;
            cell.BorderThickness = new Thickness(0, 1, 0, 1);
        }
    }

    private void ClearSearchHighlight()
    {
        if (_highlightedRow is not null)
        {
            _highlightedRow.ClearValue(Control.BackgroundProperty);
            _highlightedRow.ClearValue(Control.ForegroundProperty);
            _highlightedRow = null;
        }

        foreach (var cell in _highlightedCells)
        {
            cell.ClearValue(DataGridCell.BackgroundProperty);
            cell.ClearValue(Control.ForegroundProperty);
            cell.ClearValue(Control.BorderBrushProperty);
            cell.ClearValue(Control.BorderThicknessProperty);
        }
        _highlightedCells.Clear();
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, index);
            if (child is T match) return match;
            var nested = FindVisualChild<T>(child);
            if (nested is not null) return nested;
        }
        return null;
    }

    private bool _sortRestoreReported;

    /// <summary>Restores the user's saved grid sort (WinPref grid
    /// state). A row shape that cannot be view-sorted falls back to
    /// the natural order — reported once, never blocking.</summary>
    private void ApplySavedSort()
    {
        var state = WinPref.LoadGridState(ColumnScope());
        if (state?.SortKey is not { Length: > 0 } key)
            return;
        try
        {
            var direction = state.Ascending ? ListSortDirection.Ascending : ListSortDirection.Descending;
            _grid.Items.SortDescriptions.Clear();
            _grid.Items.SortDescriptions.Add(new SortDescription(key, direction));
            foreach (var col in _grid.Columns.OfType<DataGridTextColumn>())
            {
                if ((col.Binding as Binding)?.Path.Path == $"[{key}]")
                    col.SortDirection = direction;
            }
        }
        catch (Exception exSort)
        {
            if (!_sortRestoreReported)
            {
                _sortRestoreReported = true;
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exSort, "RptBase.ApplySavedSort");
            }
        }
    }

    /// <summary>Captures the grid's current sort into the per-user
    /// store when the window closes (BaseWin state hook).</summary>
    protected override void OnSaveWindowState()
    {
        try
        {
            var sd = _grid.Items.SortDescriptions.FirstOrDefault();
            WinPref.SaveGridState(ColumnScope(), new WinPref.GridStateRec
            {
                SortKey = sd.PropertyName,
                Ascending = sd.Direction != ListSortDirection.Descending
            });
        }
        catch (Exception exSort)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exSort, "RptBase.OnSaveWindowState");
        }
    }

    /// <summary>
    /// Al-Ameen schedule pattern: a totals footer pinned at the bottom of the
    /// grid. Reports may opt out when their rows are a structured statement
    /// (sections/subtotals) where a flat column sum would double-count.
    /// </summary>
    protected virtual bool AllowComputedTotals => true;

    private void RenderTotals()
    {
        if (_data == null)
        {
            _totalsBar.Visibility = Visibility.Collapsed;
            return;
        }

        var parts = new List<string>();
        if (_data.Totals != null && _data.Totals.Count > 0)
        {
            foreach (var col in _orderedAll)
            {
                if (!_visibility.GetValueOrDefault(col.Key))
                    continue;
                if (_data.Totals.TryGetValue(col.Key, out var v) && v != null)
                    parts.Add($"{T(col.HeaderTextKey)}: {RptRend.FormatCell(v, col)}");
            }
        }
        else if (AllowComputedTotals && _data.Rows.Count > 0)
        {
            // No totals supplied by the report: compute them from the bound
            // rows for numeric columns only. Non-numeric or heterogeneous
            // values are skipped cell-by-cell, never guessed.
            foreach (var col in _orderedAll)
            {
                if (!_visibility.GetValueOrDefault(col.Key) || !RptRend.IsNumeric(col.Type))
                    continue;
                decimal sum = 0;
                var any = false;
                foreach (var row in _data.Rows)
                {
                    if (row.TryGetValue(col.Key, out var v) && v != null &&
                        decimal.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture),
                            NumberStyles.Any, CultureInfo.InvariantCulture, out var d))
                    {
                        sum += d;
                        any = true;
                    }
                }
                if (any)
                    parts.Add($"{T(col.HeaderTextKey)}: {RptRend.FormatCell(sum, col)}");
            }
            if (parts.Count > 0)
                parts.Insert(0, T("Reports.Totals"));
        }

        _totals.Text = string.Join("    |    ", parts);
        _totalsBar.Visibility = parts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateStatus()
    {
        var count = _data?.Rows.Count ?? 0;
        var format = StatusFormats.GetOrAdd(T("Report.StatusLine"), CompositeFormat.Parse);
        _status.Text = string.Format(
            CultureInfo.CurrentCulture,
            format,
            count, CurrentCompanyDisplay, CurrentUserDisplay);
    }

    // ------------------------------------------------------------------
    // Column chooser
    // ------------------------------------------------------------------

    private void OnColumnsClick(object sender, RoutedEventArgs e)
    {
        var items = _orderedAll.Select(c => new ColChsWin.Item
        {
            Key = c.Key,
            Header = T(c.HeaderTextKey),
            Visible = _visibility.GetValueOrDefault(c.Key),
            Locked = !c.AllowHide
        });

        var dialog = new ColChsWin(items) { Owner = this };
        if (dialog.ShowDialog() != true)
            return;

        _orderedAll = dialog.Result
            .Select(i => _def!.Columns.First(c => c.Key == i.Key))
            .ToList();
        _visibility = dialog.Result.ToDictionary(i => i.Key, i => i.Visible, StringComparer.Ordinal);

        var recs = dialog.Result.Select((i, idx) =>
        {
            var col = _def!.Columns.First(c => c.Key == i.Key);
            return new WinPref.ColumnRec { Key = i.Key, Visible = i.Visible, Order = idx, Width = col.Width };
        }).ToList();
        WinPref.SaveReportColumns(ColumnScope(), recs);

        BindGrid();
        RenderTotals();
    }

    private string ColumnScope()
    {
        var user = AppState.CurrentUser?.Username ?? "anonymous";
        var company = AppState.CurrentCompanyCode ?? "no-company";
        return $"{company}/{user}/Rpt:{_def!.ReportKey}";
    }

    // ------------------------------------------------------------------
    // Export / print
    // ------------------------------------------------------------------

    private static MenuItem MenuItem(string key, RoutedEventHandler handler)
    {
        var item = new MenuItem { Header = T(key) };
        item.Click += handler;
        return item;
    }

    private XptServ.ExportModel BuildExportModel()
    {
        var visibleCols = _orderedAll
            .Where(c => _visibility.GetValueOrDefault(c.Key))
            .ToList();

        return new XptServ.ExportModel
        {
            ReportKey = _def!.ReportKey,
            Title = T(_def.TitleTextKey),
            CompanyName = CurrentCompanyDisplay,
            GeneratedBy = CurrentUserDisplay,
            FilterSummary = FilterSummary(),
            Columns = visibleCols,
            Rows = _data!.Rows,
            Totals = _data.Totals,
            Rtl = FlowDirection == FlowDirection.RightToLeft,
            Translate = T
        };
    }

    private string FilterSummary()
    {
        if (_def == null)
            return string.Empty;

        var parts = new List<string>();
        foreach (var flt in _def.Filters)
        {
            if (!_filterControls.TryGetValue(flt.Key, out var control))
                continue;

            string? value = control switch
            {
                DatePicker dp when dp.SelectedDate.HasValue => dp.SelectedDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ComboBox cb => (cb.SelectedItem as ComboBoxItem)?.Content?.ToString(),
                TextBox tb when !string.IsNullOrWhiteSpace(tb.Text) => tb.Text.Trim(),
                _ => null
            };
            if (!string.IsNullOrEmpty(value))
                parts.Add($"{T(flt.LabelTextKey)}: {value}");
        }
        return string.Join("   ·   ", parts);
    }

    private void OnPreviewClick(object sender, RoutedEventArgs e)
    {
        if (_data == null || _data.Rows.Count == 0)
        {
            ShowInfo("Report.NoData");
            return;
        }
        XptServ.Preview(this, BuildExportModel());
    }

    private void OnPrintClick(object sender, RoutedEventArgs e)
    {
        if (_data == null || _data.Rows.Count == 0)
        {
            ShowInfo("Report.NoData");
            return;
        }
        XptServ.Print(this, BuildExportModel());
    }

    // ------------------------------------------------------------------
    // Localization
    // ------------------------------------------------------------------

    protected override void ApplyLocalizedText()
    {
        _def ??= BuildDefinition();
        Title = $"{T(_def.TitleTextKey)} - {CurrentCompanyDisplay}";
        _title.Text = T(_def.TitleTextKey);
        _refresh.Content = T("Common.Refresh");
        _preview.Content = T("Common.Preview");
        _print.Content = T("Common.Print");
        _reportTab.Header = T("Analysis.ReportTab");
        _analysisTab.Header = T("Analysis.Title");
        _analysis.RefreshLocalization();
        _search.ToolTip = T("Common.Search");

        if (_filterControls.Count > 0)
        {
            var filterValues = _filterControls.ToDictionary(
                entry => entry.Key,
                entry => CaptureFilterValue(entry.Value),
                StringComparer.Ordinal);
            BuildFilters();
            foreach (var (key, value) in filterValues)
            {
                if (_filterControls.TryGetValue(key, out var control))
                    RestoreFilterValue(control, value);
            }
        }
        if (_data != null)
        {
            BindGrid();
            RenderTotals();
            BindAnalysis();
        }
        UpdateStatus();
    }

    private static object? CaptureFilterValue(Control control)
        => control switch
        {
            DatePicker picker => picker.SelectedDate,
            ComboBox combo => (combo.SelectedItem as ComboBoxItem)?.Tag as string,
            TextBox text => (text.Text, text.Tag),
            _ => null
        };

    private static void RestoreFilterValue(Control control, object? value)
    {
        switch (control, value)
        {
            case (DatePicker picker, DateTime date):
                picker.SelectedDate = date;
                break;
            case (DatePicker picker, null):
                picker.SelectedDate = null;
                break;
            case (ComboBox combo, string selected):
                combo.SelectedItem = combo.Items
                    .OfType<ComboBoxItem>()
                    .FirstOrDefault(item => string.Equals(item.Tag as string, selected, StringComparison.Ordinal));
                break;
            case (TextBox text, ValueTuple<string, object?> state):
                text.Text = state.Item1;
                text.Tag = state.Item2;
                break;
        }
    }

    protected override void OnLanguageChanged()
    {
        _grid.AlternatingRowBackground = RptRend.ZebraBrush();
    }
}
