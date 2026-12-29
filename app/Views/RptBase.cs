using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text;
using System.Text.Json;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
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
public abstract class RptBase : BaseWin, IDisposable
{
    // The whole report family shares one tint: reports are read/print
    // surfaces, and a single recognizable report color keeps them distinct
    // from the entry windows they summarize.
    protected override string? ScheduleTintName => "Silver";
    protected override bool OpenMaximized => true;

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
    private CancellationTokenSource? _searchCts;
    private DataGridRow? _highlightedRow;
    private readonly List<DataGridCell> _highlightedCells = new();
    private readonly Button _print = new();
    private readonly Button _preview = new();
    private readonly Button _columns = new();
    private readonly Button _exportExcel = new();
    private readonly Button _exportPdf = new();
    private readonly Button _close = new();
    private readonly CheckBox _gridLines = new();
    private readonly Border _filterHost = new();
    private readonly Grid _reportBody = new();
    private readonly Grid _reportSurface = new();
    private readonly TabControl _tabs = new();
    private readonly TabItem _reportTab = new();
    private readonly TabItem _analysisTab = new();
    private readonly RptAnV _analysis = new();
    private readonly Border _totalsBar = new();

    private readonly Dictionary<string, Control> _filterControls = new(StringComparer.Ordinal);
    private readonly Dictionary<RptFltKind, IReadOnlyList<KeyValuePair<string, string>>> _filterChoiceCache = new();
    private Dictionary<string, string?>? _restoredFilterValues;
    private bool _filterValuesLoaded;
    private string? _defaultWarehouseId;
    private RptDef? _def;
    private RptData? _data;
    private List<RptCol> _activeColumns = new();
    private bool _hasSavedColumnLayout;
    private bool _analysisDirty = true;
    private CancellationTokenSource? _refreshCts;

    /// <summary>Builds the static definition (columns + filters) of the report.</summary>
    protected abstract RptDef BuildDefinition();

    /// <summary>Loads report rows for the collected filter values.</summary>
    protected abstract Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct);

    /// <summary>Controls whether a report loads immediately when opened.</summary>
    protected virtual bool LoadOnOpen => true;

    /// <summary>Allows chart-first reports to open on their analysis surface.</summary>
    protected virtual bool ShowAnalysisOnOpen => false;

    protected virtual bool MaterialFilterPicker => true;

    /// <summary>Material movement is the only report that needs the expanded filter workspace.</summary>
    protected virtual bool UseAdvancedFilterPanel => false;

    /// <summary>Optional row drill-through. Reports remain read-only; derived
    /// reports may navigate to the exact source document on a row double-click.</summary>
    protected virtual Task OpenRowAsync(IReadOnlyDictionary<string, object?> row)
        => Task.CompletedTask;

    /// <summary>Allows each report to add actions for its own row type.</summary>
    protected virtual void AddRowContextActions(
        ContextMenu menu, IReadOnlyDictionary<string, object?> row)
    {
    }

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
        Closed += (_, _) => Dispose();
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
                {
                    await EnsureFilterChoicesAsync(CancellationToken.None);
                    BuildFilters();
                }
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "RptBase.InitializeDeferredFilters");
                ShowError("Report.LoadFailed");
            }
        };
    }

    public void Dispose()
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = null;
        _refreshCts?.Cancel();
        _refreshCts?.Dispose();
        _refreshCts = null;
        GC.SuppressFinalize(this);
    }

    // ------------------------------------------------------------------
    // Layout
    // ------------------------------------------------------------------

    private void BuildLayout()
    {
        _root.Margin = new Thickness(8);
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _title.FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(18);
        _title.FontWeight = FontWeights.SemiBold;
        _title.Margin = new Thickness(0);
        var heading = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        heading.Children.Add(_title);
        Grid.SetRow(heading, 0);
        _root.Children.Add(heading);

        _filterHost.HorizontalAlignment = HorizontalAlignment.Stretch;
        _filterHost.VerticalAlignment = VerticalAlignment.Stretch;
        _filterHost.Padding = new Thickness(8, 5, 8, 5);
        _filterHost.CornerRadius = new CornerRadius(6);
        _filterHost.BorderThickness = new Thickness(1);
        _filterHost.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        _filterHost.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        _filterHost.Child = _filterBar;

        _reportSurface.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _reportSurface.Margin = new Thickness(0, 4, 0, 0);
        ConfigureGrid();
        _reportTab.Content = _grid;
        _analysisTab.Content = _analysis;
        _tabs.Items.Add(_reportTab);
        _tabs.Items.Add(_analysisTab);
        _tabs.SelectionChanged += (_, _) =>
        {
            if (_tabs.SelectedItem == _analysisTab)
                BindAnalysis();
        };
        _tabs.SetResourceReference(StyleProperty, "VisuTabControlStyle");
        _reportSurface.Children.Add(_tabs);

        _reportBody.Margin = new Thickness(0, 4, 0, 4);
        Grid.SetRow(_reportBody, 1);
        _root.Children.Add(_reportBody);

        _totalsBar.Padding = new Thickness(6, 3, 6, 3);
        _totalsBar.Margin = new Thickness(0, 3, 0, 0);
        _totalsBar.CornerRadius = new CornerRadius(6);
        _totalsBar.SetResourceReference(Border.BackgroundProperty, "SurfaceSecondaryBrush");
        _totalsBar.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        _totalsBar.BorderThickness = new Thickness(1);
        _totalsBar.Visibility = Visibility.Collapsed;
        _totals.FontWeight = FontWeights.Bold;
        _totalsBar.Child = _totals;
        Grid.SetRow(_totalsBar, 2);
        _root.Children.Add(_totalsBar);

        _status.Margin = new Thickness(0, 2, 8, 0);
        _status.FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(10);
        _status.Opacity = 0.75;

        _search.MinWidth = 150;
        _search.Height = ShouTech.App.Services.VisuId.FieldHeight;
        _search.VerticalContentAlignment = VerticalAlignment.Center;
        _search.SetResourceReference(StyleProperty, "VisuTextBoxStyle");
        _search.ToolTip = T("Common.Search");
        _search.TextChanged += (_, _) => ScheduleSearch();
        _search.KeyDown += async (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Enter) return;
            e.Handled = true;
            _searchCts?.Cancel();
            _searchCts = null;
            await FindNextInGridAsync();
        };

        foreach (var button in new[] { _columns, _preview, _print, _exportExcel, _exportPdf, _refresh, _close })
        {
            button.Width = 34;
            button.Height = ShouTech.App.Services.VisuId.FieldHeight;
            button.Padding = new Thickness(2);
            button.Margin = new Thickness(3, 0, 0, 0);
            button.SetResourceReference(StyleProperty, "VisuButtonStyle");
        }
        _columns.Content = "☷";
        _columns.Click += OnColumnsClick;
        _preview.Content = T("Common.Preview");
        _preview.MinWidth = 82;
        _preview.Width = double.NaN;
        _preview.Padding = new Thickness(10, 2, 10, 2);
        _preview.Click += OnPreviewClick;
        _print.Content = T("Common.Print");
        _print.MinWidth = 82;
        _print.Width = double.NaN;
        _print.Padding = new Thickness(10, 2, 10, 2);
        _print.Click += OnPrintClick;
        _exportExcel.Content = "X";
        _exportExcel.Click += async (_, _) =>
        {
            if (_data == null || _data.Rows.Count == 0) { ShowInfo("Report.NoData"); return; }
            await XptServ.ExportExcelAsync(this, BuildExportModel());
        };
        _exportPdf.Content = "PDF";
        _exportPdf.Width = 42;
        _exportPdf.Click += (_, _) =>
        {
            if (_data == null || _data.Rows.Count == 0) { ShowInfo("Report.NoData"); return; }
            XptServ.ExportPdf(this, BuildExportModel());
        };
        _refresh.Content = "↻";
        _refresh.Click += async (_, _) =>
        {
            if (_refreshCts is { } activeRefresh)
            {
                activeRefresh.Cancel();
                return;
            }
            await RefreshAsync();
        };
        _close.Content = T("Common.Close");
        _close.MinWidth = 82;
        _close.Width = double.NaN;
        _close.Padding = new Thickness(10, 2, 10, 2);
        _close.Click += (_, _) => Close();
        _gridLines.Content = "▦";
        _gridLines.VerticalAlignment = VerticalAlignment.Center;
        _gridLines.Margin = new Thickness(5, 0, 3, 0);
        _gridLines.IsThreeState = false;
        _gridLines.Checked += (_, _) => _grid.GridLinesVisibility = DataGridGridLinesVisibility.All;
        _gridLines.Unchecked += (_, _) => _grid.GridLinesVisibility = DataGridGridLinesVisibility.None;

        var commandRow = new Grid { Margin = new Thickness(0, 5, 0, 0) };
        commandRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(7, GridUnitType.Star) });
        commandRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        var searchAndStatus = new Grid();
        searchAndStatus.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        searchAndStatus.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_search, 0);
        searchAndStatus.Children.Add(_search);
        Grid.SetColumn(_status, 1);
        searchAndStatus.Children.Add(_status);
        Grid.SetColumn(searchAndStatus, 0);
        commandRow.Children.Add(searchAndStatus);

        var commands = new StackPanel { Orientation = Orientation.Horizontal };
        FlowAlign.End(commands);
        commands.Children.Add(_columns);
        commands.Children.Add(_gridLines);
        commands.Children.Add(_exportExcel);
        commands.Children.Add(_exportPdf);
        commands.Children.Add(_refresh);
        commands.Children.Add(_preview);
        commands.Children.Add(_print);
        commands.Children.Add(_close);
        Grid.SetColumn(commands, 1);
        commandRow.Children.Add(commands);
        Grid.SetRow(commandRow, 3);
        _root.Children.Add(commandRow);

        Content = _root;
        ConfigureFilterLayout();
    }

    private void ConfigureFilterLayout()
    {
        _reportBody.Children.Clear();
        _reportBody.RowDefinitions.Clear();
        _reportBody.ColumnDefinitions.Clear();
        if (UseAdvancedFilterPanel && _def?.Filters.Count > 0)
        {
            _reportBody.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _reportBody.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _filterHost.Width = 286;
            _filterHost.MinWidth = 238;
            _filterHost.MaxWidth = 330;
            _filterHost.Padding = new Thickness(10, 8, 10, 8);
            _filterHost.BorderThickness = new Thickness(1);
            Grid.SetColumn(_filterHost, 0);
            Grid.SetColumn(_reportSurface, 1);
            _reportSurface.Margin = new Thickness(10, 0, 0, 0);
        }
        else
        {
            _reportBody.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _reportBody.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            _filterHost.Width = double.NaN;
            _filterHost.MinWidth = 0;
            _filterHost.MaxWidth = double.PositiveInfinity;
            _filterHost.Padding = new Thickness(4, 2, 4, 2);
            _filterHost.BorderThickness = new Thickness(0);
            Grid.SetRow(_filterHost, 0);
            Grid.SetRow(_reportSurface, 1);
            _reportSurface.Margin = new Thickness(0, 4, 0, 0);
        }
        _reportBody.Children.Add(_filterHost);
        _reportBody.Children.Add(_reportSurface);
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
        _grid.PreviewMouseRightButtonDown += (_, e) =>
        {
            if (e.OriginalSource is not DependencyObject source ||
                ItemsControl.ContainerFromElement(_grid, source) is not DataGridRow rowContainer ||
                rowContainer.Item is not IReadOnlyDictionary<string, object?> rowData)
            {
                _grid.ContextMenu = null;
                return;
            }

            _grid.SelectedItem = rowData;
            var menu = new ContextMenu
            {
                FlowDirection = FlowDirection
            };

            var copyItem = new MenuItem { Header = T("Context.Copy") };
            copyItem.Click += (_, _) =>
            {
                try
                {
                    var visible = _orderedAll
                        .Where(column => _visibility.GetValueOrDefault(column.Key))
                        .ToArray();
                    var lines = visible.Select(column =>
                    {
                        rowData.TryGetValue(column.Key, out var value);
                        return $"{T(column.HeaderTextKey)}: {RptRend.FormatCell(value, column)}";
                    });
                    Clipboard.SetText(string.Join(Environment.NewLine, lines));
                }
                catch (Exception copyException)
                {
                    AppHost.Errors.Report(
                        ErrorCodes.NonFatalInternalFailure,
                        copyException,
                        "RptBase.CopyRowContextAction");
                }
            };
            menu.Items.Add(copyItem);

            var supportsSourceOpen = GetType().GetMethod(
                nameof(OpenRowAsync),
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.DeclaringType != typeof(RptBase);
            var hasSourceIdentity =
                rowData.TryGetValue("SourceType", out var sourceType) &&
                rowData.TryGetValue("SourceId", out var sourceId) &&
                !string.IsNullOrWhiteSpace(Convert.ToString(sourceType, CultureInfo.InvariantCulture)) &&
                !string.IsNullOrWhiteSpace(Convert.ToString(sourceId, CultureInfo.InvariantCulture));
            var hasJournalIdentity =
                rowData.TryGetValue("JournalEntryId", out var journalEntryId) &&
                !string.IsNullOrWhiteSpace(Convert.ToString(journalEntryId, CultureInfo.InvariantCulture));
            if (supportsSourceOpen && (hasSourceIdentity || hasJournalIdentity))
            {
                var openSourceItem = new MenuItem { Header = T("DocSearch.Open") };
                openSourceItem.Click += async (_, _) =>
                {
                    try
                    {
                        await OpenRowAsync(rowData);
                    }
                    catch (Exception openException)
                    {
                        AppHost.Errors.Report(
                            ErrorCodes.WindowOperationFailed,
                            openException,
                            "RptBase.OpenRowContextAction");
                        MessageBox.Show(this, T("Report.OpenSourceFailed"), Title,
                            MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                };
                menu.Items.Add(openSourceItem);
            }

            AddRowContextActions(menu, rowData);
            _grid.ContextMenu = menu;
        };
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
        _grid.BorderThickness = new Thickness(0); // Excel-like: cell borders only
        _grid.SetResourceReference(DataGrid.BorderBrushProperty, "BorderBrush");
        _grid.EnableRowVirtualization = true;
        _grid.EnableColumnVirtualization = true;
        // Reuse row containers while scrolling large result sets instead of
        // repeatedly allocating and discarding visual containers.
        VirtualizingPanel.SetVirtualizationMode(_grid, VirtualizationMode.Recycling);
        ScrollViewer.SetCanContentScroll(_grid, true);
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
        ConfigureFilterLayout();

        if (_def.Filters.Count == 0)
        {
            _filterHost.Child = _filterBar;
            return;
        }

        if (!UseAdvancedFilterPanel)
        {
            var compactIndex = 0;
            foreach (var filter in _def.Filters)
                AddFilterField(_filterBar, compactIndex++, filter);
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
            RptFltKind.MaterialGroup => BuildCombo(GetFilterChoices(RptFltKind.MaterialGroup)),
            RptFltKind.Customer => BuildCombo(GetFilterChoices(RptFltKind.Customer)),
            RptFltKind.Rep => BuildCombo(GetFilterChoices(RptFltKind.Rep)),
            RptFltKind.CostCenter => BuildCombo(GetFilterChoices(RptFltKind.CostCenter)),
            RptFltKind.Currency => BuildCombo(GetFilterChoices(RptFltKind.Currency)),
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

        RestoreFilterValue(flt.Key, input);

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

        var pairsPerRow = Math.Max(1, bar.ColumnDefinitions.Count / 2);
        AddFormField(bar, index / pairsPerRow, index % pairsPerRow, flt.LabelTextKey, filterCell);
        _filterControls[flt.Key] = input;
    }

    private ComboBox BuildWarehouseCombo()
    {
        var combo = BuildCombo(GetFilterChoices(RptFltKind.Warehouse));
        if (!string.IsNullOrWhiteSpace(_defaultWarehouseId))
        {
            var option = combo.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(item => string.Equals(
                    item.Tag as string, _defaultWarehouseId, StringComparison.OrdinalIgnoreCase));
            if (option is not null)
                combo.SelectedItem = option;
        }
        return combo;
    }

    private IReadOnlyList<KeyValuePair<string, string>> GetFilterChoices(RptFltKind kind)
        => _filterChoiceCache.TryGetValue(kind, out var choices)
            ? choices
            : Array.Empty<KeyValuePair<string, string>>();

    private async Task EnsureFilterChoicesAsync(CancellationToken ct)
    {
        if (_def is null)
            return;

        var kinds = _def.Filters
            .Select(filter => filter.Kind)
            .Where(kind => kind is RptFltKind.Warehouse or RptFltKind.MaterialGroup or
                RptFltKind.Customer or RptFltKind.Rep or RptFltKind.CostCenter or RptFltKind.Currency)
            .Distinct()
            .Where(kind => !_filterChoiceCache.ContainsKey(kind))
            .ToArray();

        if (kinds.Length == 0)
            return;

        var pending = kinds.Select(async kind =>
        {
            var result = await Task.Run(() => LoadFilterChoices(kind), ct).ConfigureAwait(false);
            return (Kind: kind, result.Choices, result.DefaultWarehouseCode);
        }).ToArray();

        var loaded = await Task.WhenAll(pending).ConfigureAwait(true);
        ct.ThrowIfCancellationRequested();

        foreach (var item in loaded)
        {
            _filterChoiceCache[item.Kind] = item.Choices;
            if (item.Kind == RptFltKind.Warehouse)
                _defaultWarehouseId = item.DefaultWarehouseCode;
        }
    }

    private (IReadOnlyList<KeyValuePair<string, string>> Choices, string? DefaultWarehouseCode)
        LoadFilterChoices(RptFltKind kind)
    {
        return kind switch
        {
            RptFltKind.Warehouse => LoadWarehouseChoiceSet(),
            RptFltKind.MaterialGroup => (LoadMaterialGroupChoices(), null),
            RptFltKind.Customer => (LoadCustomerChoices(), null),
            RptFltKind.Rep => (LoadRepChoices(), null),
            RptFltKind.CostCenter => (LoadCostCenterChoices(), null),
            RptFltKind.Currency => (LoadCurrencyChoices(), null),
            _ => (Array.Empty<KeyValuePair<string, string>>(), null)
        };
    }

    private (IReadOnlyList<KeyValuePair<string, string>> Choices, string? DefaultWarehouseCode)
        LoadWarehouseChoiceSet()
    {
        var choices = LoadWarehouseChoices();
        try
        {
            var main = ShouTech.App.Services.MatRepo.LoadWarehouses()
                .FirstOrDefault(item => item.IsDefault && item.IsActive);
            return (choices, main?.Id.ToString(CultureInfo.InvariantCulture));
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex,
                "RptBase.LoadWarehouseChoiceSet");
            return (choices, null);
        }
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

    private void RestoreFilterValue(string key, Control control)
    {
        if (!_filterValuesLoaded)
        {
            _filterValuesLoaded = true;
            try
            {
                var json = WinPref.LoadValue(ColumnScope(), "FilterValues");
                if (!string.IsNullOrWhiteSpace(json))
                    _restoredFilterValues = JsonSerializer.Deserialize<Dictionary<string, string?>>(json);
            }
            catch (JsonException ex)
            {
                AppHost.Errors.Report(ErrorCodes.SettingsLoadFailed, ex,
                    "RptBase.RestoreFilterValue");
            }
        }

        var saved = _restoredFilterValues;
        if (saved is null || !saved.TryGetValue(key, out var value) || value is null)
            return;

        try
        {
            switch (control)
            {
                case DatePicker datePicker:
                    if (DateTime.TryParseExact(value, "yyyy-MM-dd",
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                        datePicker.SelectedDate = date;
                    break;

                case ComboBox combo:
                    var item = combo.Items.OfType<ComboBoxItem>()
                        .FirstOrDefault(candidate => string.Equals(
                            candidate.Tag as string, value, StringComparison.Ordinal));
                    if (item is not null)
                        combo.SelectedItem = item;
                    else
                        combo.Text = value;
                    break;

                case TextBox textBox:
                    textBox.Text = value;
                    break;
            }
        }
        catch (JsonException ex)
        {
            AppHost.Errors.Report(ErrorCodes.SettingsLoadFailed, ex,
                "RptBase.RestoreFilterValue");
        }
    }

    private void SaveFilterValues()
    {
        var saved = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, control) in _filterControls)
        {
            var value = control switch
            {
                DatePicker datePicker => datePicker.SelectedDate?.ToString(
                    "yyyy-MM-dd", CultureInfo.InvariantCulture),
                ComboBox combo => (combo.SelectedItem as ComboBoxItem)?.Tag as string
                    ?? (string.IsNullOrWhiteSpace(combo.Text) ? null : combo.Text.Trim()),
                TextBox textBox => textBox.Tag as string
                    ?? (string.IsNullOrWhiteSpace(textBox.Text) ? null : textBox.Text.Trim()),
                _ => null
            };
            if (!string.IsNullOrWhiteSpace(value))
                saved[key] = value;
        }

        try
        {
            _restoredFilterValues = saved;
            _filterValuesLoaded = true;
            WinPref.SaveValue(ColumnScope(), "FilterValues", JsonSerializer.Serialize(saved));
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.SettingsSaveFailed, ex,
                "RptBase.SaveFilterValues");
        }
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
        _searchCts?.Cancel();
        _searchCts = null;

        var refreshCts = new CancellationTokenSource();
        var previousCts = _refreshCts;
        _refreshCts = refreshCts;
        previousCts?.Cancel();
        _refresh.IsEnabled = true;
        _refresh.Content = "×";
        _refresh.ToolTip = T("Common.Cancel");

        try
        {
            // Definition/filter construction lives inside the try since
            // choice loaders can query the database and must share the
            // same error path as the report query.
            _def ??= BuildDefinition();
            if (_filterControls.Count == 0 && _def.Filters.Count > 0)
            {
                await EnsureFilterChoicesAsync(refreshCts.Token);
                refreshCts.Token.ThrowIfCancellationRequested();
                BuildFilters();
            }

            SaveFilterValues();
            var reportClock = Stopwatch.StartNew();
            var data = await LoadDataAsync(CollectFilters(), refreshCts.Token);
            reportClock.Stop();
            if (reportClock.ElapsedMilliseconds >= 750)
            {
                try
                {
                    AppHost.Logging?.LogLifecycle(
                        "REPORT-SLOW-LOAD",
                        $"Report={_def.ReportKey}; ElapsedMs={reportClock.ElapsedMilliseconds}; Rows={data.Rows.Count}");
                }
                catch (Exception logEx)
                {
                    AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, logEx,
                        "RptBase.RefreshAsync.PerformanceLog");
                }
            }
            refreshCts.Token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_refreshCts, refreshCts))
                return;

            _data = data;
            _analysisDirty = true;
            ApplyColumnLayout();
            BindGrid();
            RenderTotals();
            BindAnalysis();
            if (ShowAnalysisOnOpen && _analysisTab.Visibility == Visibility.Visible)
                _tabs.SelectedItem = _analysisTab;
        }
        catch (OperationCanceledException) when (refreshCts.IsCancellationRequested)
        {
            // A newer filter request or window close superseded this result.
        }
        catch (Exception exL366)
        {
            if (!ReferenceEquals(_refreshCts, refreshCts))
                return;

            if (exL366 is not ShouTech.Domain.AppError)
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL366, "RptBase.RefreshAsync");

            try
            {
                _def ??= BuildDefinition();
                ApplyColumnLayout();
                _analysisDirty = true;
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
            if (ReferenceEquals(_refreshCts, refreshCts))
            {
                _refreshCts = null;
                _refresh.Content = "↻";
                _refresh.ToolTip = T("Buttons.Refresh");
                _refresh.IsEnabled = true;
            }
            refreshCts.Dispose();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _refreshCts?.Cancel();
        _searchCts?.Cancel();
        _searchCts = null;
        base.OnClosed(e);
    }

    /// <summary>Feeds the Analysis tab the same filtered rows the
    /// grid shows, with the visible columns as its fields.</summary>
    private void BindAnalysis()
    {
        _analysisTab.Visibility = ShowAnalysisOnOpen ||
            AppHost.Permissions.Has(PermCat.Reporting.AnalysisView)
                ? Visibility.Visible : Visibility.Collapsed;
        if (_data is null || _def is null || !_analysisDirty)
            return;

        // Pivoting and chart rendering can be more expensive than the
        // report grid itself on large result sets. Defer that work until
        // the user actually opens Analysis, except for chart-first reports.
        if (_tabs.SelectedItem != _analysisTab && !ShowAnalysisOnOpen)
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
        _analysisDirty = false;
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

    private void ScheduleSearch()
    {
        _searchCursor = -1;
        _searchCts?.Cancel();
        _searchCts = null;

        var term = _search.Text.Trim();
        if (term.Length < 2 || _data?.Rows.Count is not > 0)
            return;

        var searchCts = _searchCts = new CancellationTokenSource();
        _ = RunDebouncedSearchAsync(searchCts);
    }

    private async Task RunDebouncedSearchAsync(CancellationTokenSource searchCts)
    {
        try
        {
            await Task.Delay(180, searchCts.Token);
            await FindNextInGridAsync(searchCts.Token);
        }
        catch (OperationCanceledException) when (searchCts.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex,
                "RptBase.RunDebouncedSearchAsync");
        }
        finally
        {
            if (ReferenceEquals(_searchCts, searchCts))
                _searchCts = null;
            searchCts.Dispose();
        }
    }

    private async Task FindNextInGridAsync(CancellationToken cancellationToken = default)
    {
        var term = _search.Text.Trim();
        var data = _data;
        if (term.Length == 0 || data?.Rows.Count is not > 0)
            return;

        var columns = _orderedAll.Where(column => _visibility.GetValueOrDefault(column.Key)).ToArray();
        if (columns.Length == 0)
            return;

        var rows = data.Rows;
        var startCursor = _searchCursor;
        var currentCulture = CultureInfo.CurrentCulture;
        var match = await Task.Run(() =>
        {
            var cellCount = rows.Count * columns.Length;
            for (var offset = 1; offset <= cellCount; offset++)
            {
                if ((offset & 255) == 0)
                    cancellationToken.ThrowIfCancellationRequested();

                var candidate = (startCursor + offset) % cellCount;
                var rowIndex = candidate / columns.Length;
                var columnIndex = candidate % columns.Length;
                var column = columns[columnIndex];
                var row = rows[rowIndex];
                if (!row.TryGetValue(column.Key, out var value) || value is null)
                    continue;

                var displayed = Convert.ToString(value, currentCulture) ?? string.Empty;
                var invariant = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
                if (displayed.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
                    invariant.Contains(term, StringComparison.OrdinalIgnoreCase))
                    return (Candidate: candidate, RowIndex: rowIndex, ColumnIndex: columnIndex, Row: row);
            }

            return (Candidate: -1, RowIndex: -1, ColumnIndex: -1,
                Row: (IReadOnlyDictionary<string, object?>?)null);
        }, cancellationToken).ConfigureAwait(true);

        cancellationToken.ThrowIfCancellationRequested();

        // A refresh or a new search may have replaced the data while the
        // background scan was running. Never apply a stale selection.
        if (!ReferenceEquals(_data, data) || !string.Equals(_search.Text.Trim(), term, StringComparison.Ordinal))
            return;

        if (match.Row is not null)
        {
            _searchCursor = match.Candidate;
            ClearSearchHighlight();
            _grid.SelectedItem = match.Row;
            _grid.CurrentCell = new DataGridCellInfo(match.Row, _grid.Columns[match.ColumnIndex]);
            _grid.ScrollIntoView(match.Row, _grid.Columns[match.ColumnIndex]);
            await _grid.Dispatcher.InvokeAsync(
                () => HighlightSearchRow(match.RowIndex),
                System.Windows.Threading.DispatcherPriority.Loaded,
                cancellationToken);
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
        var data = _data;
        if (data == null)
        {
            _totals.Text = string.Empty;
            _totalsBar.Visibility = Visibility.Collapsed;
            return;
        }

        var parts = new List<string>();
        if (data.Totals != null && data.Totals.Count > 0)
        {
            foreach (var col in _orderedAll)
            {
                if (!_visibility.GetValueOrDefault(col.Key))
                    continue;
                if (data.Totals.TryGetValue(col.Key, out var value) && value != null)
                    parts.Add($"{T(col.HeaderTextKey)}: {RptRend.FormatCell(value, col)}");
            }

            _totals.Text = string.Join("    |    ", parts);
            _totalsBar.Visibility = parts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            return;
        }

        if (!AllowComputedTotals || data.Rows.Count == 0)
        {
            _totals.Text = string.Empty;
            _totalsBar.Visibility = Visibility.Collapsed;
            return;
        }

        var numericColumns = _orderedAll
            .Where(column => _visibility.GetValueOrDefault(column.Key) && RptRend.IsNumeric(column.Type))
            .ToArray();
        _totals.Text = string.Empty;
        _totalsBar.Visibility = Visibility.Collapsed;
        _ = RenderComputedTotalsAsync(data, numericColumns);
    }

    private async Task RenderComputedTotalsAsync(
        RptData data, IReadOnlyList<RptCol> numericColumns)
    {
        try
        {
            var sums = await Task.Run(() =>
            {
                var results = new List<(RptCol Column, decimal Sum)>();
                foreach (var column in numericColumns)
                {
                    decimal sum = 0;
                    var any = false;
                    foreach (var row in data.Rows)
                    {
                        if (row.TryGetValue(column.Key, out var value) && value != null &&
                            decimal.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture),
                                NumberStyles.Any, CultureInfo.InvariantCulture, out var amount))
                        {
                            sum += amount;
                            any = true;
                        }
                    }

                    if (any)
                        results.Add((column, sum));
                }

                return results;
            }).ConfigureAwait(false);

            await Dispatcher.InvokeAsync(() =>
            {
                if (!ReferenceEquals(_data, data))
                    return;

                var parts = sums
                    .Select(item => $"{T(item.Column.HeaderTextKey)}: {RptRend.FormatCell(item.Sum, item.Column)}")
                    .ToList();
                if (parts.Count > 0)
                    parts.Insert(0, T("Reports.Totals"));

                _totals.Text = string.Join("    |    ", parts);
                _totalsBar.Visibility = parts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            });
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "RptBase.RenderComputedTotalsAsync");
        }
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
        _analysisDirty = true;
        BindAnalysis();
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
        _columns.ToolTip = T("Buttons.Columns");
        _gridLines.ToolTip = "Grid lines";
        _preview.Content = T("Common.Preview");
        _print.Content = T("Common.Print");
        _close.Content = T("Common.Close");
        _preview.ToolTip = T("Buttons.Preview");
        _print.ToolTip = T("Buttons.Print");
        _exportExcel.ToolTip = T("Buttons.Export") + " Excel";
        _exportPdf.ToolTip = T("Buttons.Export") + " PDF";
        _refresh.ToolTip = T("Buttons.Refresh");
        _close.ToolTip = T("Buttons.Close");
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
            _analysisDirty = true;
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
