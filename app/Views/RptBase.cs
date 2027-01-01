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
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Automation;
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

    // Report family (Man 2026-12-25): visible buttons are only
    // Preview / Print / Close. No New/Edit/Delete/Cancel/More and
    // no visible Refresh; refresh runs from Enter in a filter,
    // from changing a check/choice/date filter, and from the grid
    // right-click menu, where Columns/Export/Search/Options and
    // any report-specific action also live.
    protected override bool IsReportWindow => true;

    // Declared Enter-contract exception (Man 2026-12-30): a
    // report is read-only, so Enter in a filter executes/
    // refreshes the report instead of advancing a field.
    protected override bool EnterContractEnabled => false;
    protected override bool HasTopRefresh => true;
    protected override string[]? EssentialActionKeys => new[]
        { "Common.Preview", "Common.Print", "Common.Close" };

    private static readonly ConcurrentDictionary<string, CompositeFormat> LocalizedFormats = new(StringComparer.Ordinal);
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
    private readonly Button _preview = new();
    private readonly Button _columns = new();
    private readonly Button _export = new();
    private readonly Button _print = new();
    private readonly Button _search = new();
    private readonly Button _close = new();
    private readonly Button _options = new();
    private bool _showTotals = true;
    private bool _filtersReady;
    private bool _previewAfterRun;
    private bool _printAfterRun;
    private bool _optionsDialogOpen;
    private Action? _optionsAccept;
    private readonly Border _filterHost = new();
    private readonly TabControl _tabs = new();
    private readonly TabItem _reportTab = new();
    private readonly TabItem _analysisTab = new();
    private readonly RptAnV _analysis = new();
    private readonly Border _totalsBar = new();

    private readonly Dictionary<string, Control> _filterControls = new(StringComparer.Ordinal);
    private RptDef? _def;
    private RptData? _data;
    // Row audit (Man 2026-12-30): marks keyed by source identity
    // (RptAudit.Key), so a mark survives sorting, filtering and
    // reopening the report; totals/aggregate rows carry no source
    // identity and can never be audited. The checkbox itself is
    // painted by the central row-number column (GrdTbB) only for
    // rows the provider below reports as audited.
    private Dictionary<string, RowAuditMark> _auditMarks =
        new(StringComparer.Ordinal);
    private bool _hasAuditedRows;
    private bool _auditLoadFailed;
    private bool _auditShowInPrint = true;
    private enum AuditFilterMode { All, Audited, Unaudited }
    private AuditFilterMode _auditFilter = AuditFilterMode.All;
    private string? _highlightValue;
    private List<RptCol> _activeColumns = new();

    /// <summary>Builds the static definition (columns + filters) of the report.</summary>
    protected abstract RptDef BuildDefinition();

    /// <summary>Loads report rows for the collected filter values.</summary>
    protected abstract Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct);

    /// <summary>Permission gate for sensitive reports (issue 39):
    /// returns an empty, note-only result when the signed-in user
    /// lacks the catalog permission, so the grid, preview, print
    /// and filtered export all stay empty; null when allowed.</summary>
    protected RptData? DeniedIfNoPermission(string permission,
        string messageKey)
        => AppHost.Permissions.Has(permission) ? null : new RptData
        {
            Columns = BuildDefinition().Columns,
            Rows = Array.Empty<IReadOnlyDictionary<string, object?>>(),
            Totals = null,
            StatusNote = T(messageKey)
        };

    /// <summary>One extra bottom-bar command a report may add beside
    /// Refresh/Columns/Export/Print (P1: GRNI closing save/approve).
    /// LabelKey is localized; the handler runs with the window's
    /// current filters available through <see cref="CurrentFilters"/>
    /// and the selected grid row through <see cref="SelectedRow"/>.</summary>
    protected sealed record ReportAction(string LabelKey, Func<Task> Handler);

    /// <summary>Optional extra bottom-bar commands; empty by default,
    /// so existing reports keep exactly the essential four buttons.</summary>
    protected virtual IReadOnlyList<ReportAction> BuildExtraActions()
        => Array.Empty<ReportAction>();

    /// <summary>Drill-through (Man 2026-12-25): report tables
    /// are fixed display only; double-clicking a row opens the
    /// operation/document that created it. The default resolves
    /// the row's source id/kind or exact document number
    /// centrally (DocOpen); a report may override for aggregated
    /// rows with no single source (e.g. purchases by supplier
    /// opens that supplier's statement).</summary>
    protected virtual void OnRowDrill(IReadOnlyDictionary<string, object?> row)
        => _ = OpenSourceRowAsync(row);

    private async Task OpenSourceRowAsync(
        IReadOnlyDictionary<string, object?> row)
    {
        try
        {
            var opened = await DocOpen.TryOpenRowAsync(
                this, row, CurrentCompanyCode, CurrentUserId);
            if (!opened)
                _status.Text = T("Reports.NoSourceDocument");
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(
                ErrorCodes.NavigationFailed, ex, "RptBase.OpenSourceRow");
            _status.Text = T("Reports.NoSourceDocument");
        }
    }

    /// <summary>The currently selected grid row, or null.</summary>
    protected IReadOnlyDictionary<string, object?>? SelectedRow
        => _grid.SelectedItem as IReadOnlyDictionary<string, object?>;

    /// <summary>Filter values as currently shown in the filter bar.</summary>
    protected RptFltValues CurrentFilters() => CollectFilters();

    /// <summary>Re-runs the report with the current filters (extra
    /// actions call this after changing the underlying data).</summary>
    protected Task RefreshReportAsync() => RefreshAsync();

    private readonly List<(Button Button, string LabelKey)> _extraButtons = new();

    /// <summary>Optional: choices for warehouse filters (id + display text).</summary>
    protected virtual IReadOnlyList<KeyValuePair<string, string>> LoadWarehouseChoices()
        => RptQuery.WarehouseChoices();

    /// <summary>Optional: choices for item-group filters (id + display text).</summary>
    protected virtual IReadOnlyList<KeyValuePair<string, string>> LoadItemGroupChoices()
        => RptQuery.ItemGroupChoices();

    /// <summary>Choices for class (صنف) filters — classes only,
    /// never items groups (owner 2026-12-18).</summary>
    protected virtual IReadOnlyList<KeyValuePair<string, string>> LoadClassChoices()
        => RptQuery.ClassChoices();

    /// <summary>One-table reports (owner 2026-12-18 Shortage
    /// List): no Analysis tab, the table is the whole window.</summary>
    protected virtual bool HideAnalysisTab => false;

    /// <summary>Simple report (Man 2026-12-26, Shortage List):
    /// only the report's own few filters, grouped side by side
    /// WITHOUT coloured section cards/backgrounds, and none of
    /// the rich common filters (search/unit/price/qty/non-zero/
    /// totals) other reports gain centrally. Strength in
    /// simplicity: item/class/warehouse beside the from/to
    /// dates beside the source checkboxes, nothing more.</summary>
    protected virtual bool PlainSimpleFilters => false;

    /// <summary>Optional chart panel shown ABOVE the data table
    /// (owner 2026-12-25, item movement chart: the window is a
    /// graph first, table under it). Null = table only, the
    /// default for every other report.</summary>
    protected virtual FrameworkElement? BuildChartPanel() => null;

    /// <summary>Called on the UI thread after fresh rows bind, so a
    /// chart panel redraws from the same dataset the table shows.</summary>
    protected virtual void OnDataLoaded(RptData data) { }

    /// <summary>Search windows (owner 2026-12-18 item
    /// search): open with every field and the table EMPTY and
    /// load only when the user asks — never pull the whole
    /// catalogue on open (that eager load froze the program).
    /// Refresh then re-queries the current request only.</summary>
    protected virtual bool LoadOnOpen => true;

    /// <summary>Chosen pattern (Man 2026-12-25, research in
    /// docs/REPORT_OPTIONS_RESEARCH_2026-12-25.md): the report
    /// opens DIRECTLY with its rich filters merged into the top
    /// section (Odoo/ERPNext top filters), grouped in side-by-side
    /// sections by purpose (Al-Ameen condition richness, Phenix
    /// tabs) — no first options window on request. The Options
    /// button still opens the same fields in a vertical advanced
    /// dialog. A report may opt back into options-first.</summary>
    protected virtual bool ShowOptionsOnOpen => false;

    /// <summary>Whether Enter/F9 in a item filter opens the
    /// item picker window. Search windows whose table IS
    /// the result set turn this off: the field searches itself
    /// and Enter queries the table directly (the picker loads
    /// every item synchronously, a freeze path).</summary>
    protected virtual bool ItemFilterPicker => true;
    /// <summary>Excel/Dynamics header filtering (owner 2026-12-18,
    /// Warehouse Inventory): every column header carries a filter
    /// button opening search + distinct values + sort/clear; the
    /// header itself still click-sorts. Opt-in per window.</summary>
    protected virtual bool HeaderFiltersEnabled => true;

    /// <summary>Load data off the UI thread by default (Man
    /// 2026-12-31: windows froze 1-2 s settling, strong PC;
    /// Al-Ameen opens a 28,000-row statement in 4 s). Query,
    /// materialization and common filters run on a worker;
    /// virtualization already bounds rendering. Loaders must
    /// touch no UI controls (audit: none do; localization is
    /// read-only). A serialized load gate (see RefreshAsync)
    /// means a superseded refresh still running on a worker can
    /// never race the next load's instance fields/caches, which
    /// was the documented reason for the old opt-in default.
    /// A window whose loader truly needs the UI thread opts out.</summary>
    protected virtual bool LoadOffUiThread => true;

    /// <summary>Runs before the filter bar is (re)built; windows
    /// that load off-thread warm their choice caches here.</summary>
    protected virtual Task PrepareFiltersAsync(CancellationToken ct)
        => Task.CompletedTask;

    /// <summary>Right-mouse commands for the clicked row, appended
    /// after the central grid menu (owner 2026-12-18: researched
    /// context commands per window, e.g. movement/card/filter-by).</summary>
    protected virtual IReadOnlyList<ReportAction> BuildRowContextActions(
        IReadOnlyDictionary<string, object?> row)
        => Array.Empty<ReportAction>();

    /// <summary>Single click on a cell (owner 2026-12-18: clicking
    /// a item opens its movement window). Double-click/Enter
    /// keep the OnRowDrill path.</summary>
    protected virtual void OnCellClick(
        IReadOnlyDictionary<string, object?> row, string columnKey) { }

    /// <summary>Opens the column chooser (context-menu entry).</summary>
    protected void OpenColumnChooser() => OnColumnsClick(this, new RoutedEventArgs());

    /// <summary>Sets one filter field's value and refreshes (the
    /// "show only this warehouse/class" context commands).</summary>
    protected Task SetFilterAndRefreshAsync(string key, string? value)
    {
        if (_filterControls.TryGetValue(key, out var control))
            RestoreFilterValue(control, value);
        return RefreshAsync();
    }

    /// <summary>Back to the definition's default filters, header
    /// filters cleared, fresh query.</summary>
    protected Task ResetReportFiltersAsync()
    {
        _headerFilters.Clear();
        _auditFilter = AuditFilterMode.All;
        if (_def is not null)
            BuildFilters();
        return RefreshAsync();
    }

    // Sales filters (S2-R1): choices come from the company masters
    // through RptQuery by default; a window may override.
    protected virtual IReadOnlyList<KeyValuePair<string, string>> LoadCustomerChoices()
        => RptQuery.CustomerChoices();

    protected virtual IReadOnlyList<KeyValuePair<string, string>> LoadSupplierChoices()
        => RptQuery.SupplierChoices();

    protected virtual IReadOnlyList<KeyValuePair<string, string>> LoadRepChoices()
        => RptQuery.RepChoices();

    protected virtual IReadOnlyList<KeyValuePair<string, string>> LoadCostCenterChoices()
        => RptQuery.CostCenterChoices();

    protected virtual IReadOnlyList<KeyValuePair<string, string>> LoadCurrencyChoices()
        => RptQuery.CurrencyChoices();

    /// <summary>Choices for unit filters (unit name = value and
    /// display); empty means the window offers no unit list.</summary>
    protected virtual IReadOnlyList<KeyValuePair<string, string>> LoadUnitChoices()
        => new[] { new KeyValuePair<string, string>("", T("Reports.Filter.All")) };

    protected RptBase()
    {
        Closed += (_, _) => Dispose();
        Width = 1040;
        Height = 620;
        MinWidth = 660;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        BuildLayout();
        Loaded += async (_, _) =>
        {
            if (!LoadOnOpen)
            {
                InitializeEmpty();
                return;
            }
            if (ShowOptionsOnOpen && !await ShowReportOptionsAsync(firstRequest: true))
            {
                Close();
                return;
            }
            await RefreshAsync();
            RunAfterOptions();
        };
    }

    // ------------------------------------------------------------------
    // Layout
    // ------------------------------------------------------------------

    private void BuildLayout()
    {
        _root.Margin = new Thickness(6);
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // title and actions
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // filters
        var chartPanel = BuildChartPanel();
        if (chartPanel is not null)
            // Chart is a share, not a fixed 240px band: the table
            // stays the largest section (Man 2026-12-30).
            _root.RowDefinitions.Add(new RowDefinition
            {
                Height = new GridLength(0.35, GridUnitType.Star),
                MinHeight = 120,
                MaxHeight = 300
            }); // chart
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 120 }); // grid
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // totals
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // status
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // actions (bottom, layout rule)
        var rowShift = chartPanel is null ? 0 : 1;

        Grid.SetRow(_title, 0);
        _title.FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(13);
        _title.FontWeight = FontWeights.SemiBold;
        _title.Margin = new Thickness(0);

        _filterHost.Padding = new Thickness(6, 2, 6, 2);
        _filterHost.CornerRadius = new CornerRadius(6);
        _filterHost.BorderThickness = new Thickness(1);
        _filterHost.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        _filterHost.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        // Filters scroll vertically inside a capped host instead
        // of pushing the grid/actions off a shrunken window
        // (Man 2026-12-25: fields must respond to resize, never
        // disappear when the window shrinks greatly).
        _filterHost.Child = new ScrollViewer
        {
            Content = _filterBar,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = 150
        };
        // WrapPanel: at the <=50% first-open width the bottom commands
        // must wrap, never slide off-screen (owner defect class).
        var toolbar = new WrapPanel
        {
            Orientation = Orientation.Horizontal
        };
        FlowAlign.End(toolbar);
        _refresh.MinWidth = ShouTech.App.Services.VisuId.ButtonMinWidth;
        _refresh.Click += async (_, _) => await RefreshAsync();
        _preview.MinWidth = ShouTech.App.Services.VisuId.ButtonMinWidth;
        _preview.Margin = new Thickness(8, 0, 0, 0);
        _preview.Tag = "Common.Preview";
        _preview.Click += OnPreviewClick;
        _columns.MinWidth = ShouTech.App.Services.VisuId.ButtonMinWidth;
        _columns.Margin = new Thickness(8, 0, 0, 0);
        _columns.Click += OnColumnsClick;
        _export.MinWidth = ShouTech.App.Services.VisuId.ButtonMinWidth;
        _export.Margin = new Thickness(8, 0, 0, 0);
        _export.Click += OnExportClick;
        _print.MinWidth = ShouTech.App.Services.VisuId.ButtonMinWidth;
        _print.Margin = new Thickness(8, 0, 0, 0);
        _print.Click += OnPrintClick;
        _search.MinWidth = ShouTech.App.Services.VisuId.ButtonMinWidth;
        _search.Margin = new Thickness(8, 0, 0, 0);
        _search.Tag = "Common.Search";
        _search.Click += (_, _) => OpenGridSearch();
        _close.MinWidth = ShouTech.App.Services.VisuId.ButtonMinWidth;
        _close.Margin = new Thickness(8, 0, 0, 0);
        _options.MinWidth = ShouTech.App.Services.VisuId.ButtonMinWidth;
        _options.Margin = new Thickness(8, 0, 0, 0);
        _options.Tag = "Reports.Options";
        _options.Click += async (_, _) =>
        {
            if (await ShowReportOptionsAsync(firstRequest: false))
            {
                await RefreshAsync();
                RunAfterOptions();
            }
        };
        _close.Tag = "Common.Close";
        _close.IsCancel = true;
        _close.Click += (_, _) => Close();
        _refresh.Tag = "Common.Refresh";
        _columns.Tag = "Common.Columns";
        _export.Tag = "Common.Export";
        _print.Tag = "Common.Print";
        // No IsDefault refresh: Enter executes only through the
        // declared filter/grid handlers, never silently from an
        // unrelated field (unified Enter contract 2026-12-30).
        foreach (var button in new[] { _refresh, _preview, _columns, _export, _print, _search, _options, _close })
            button.SetResourceReference(StyleProperty, "VisuButtonStyle");
        foreach (var action in BuildExtraActions())
        {
            var extra = new Button { MinWidth = ShouTech.App.Services.VisuId.ButtonMinWidth, Margin = new Thickness(8, 0, 0, 0) };
            extra.SetResourceReference(StyleProperty, "VisuButtonStyle");
            var handler = action.Handler;
            extra.Click += async (_, _) =>
            {
                extra.IsEnabled = false;
                try { await handler(); }
                catch (Exception exAction)
                {
                    if (exAction is not ShouTech.Domain.AppError)
                        AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exAction, "RptBase.ExtraAction");
                    ShowError("Report.LoadFailed", exAction);
                }
                finally { extra.IsEnabled = true; }
            };
            extra.Tag = action.LabelKey;
            _extraButtons.Add((extra, action.LabelKey));
        }

        var heading = new Grid { Margin = new Thickness(0, 0, 0, 2) };
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_title, 0);
        heading.Children.Add(_title);
        // Only Preview / Print / Close are visible report buttons
        // (Man 2026-12-25). The other command objects stay alive
        // for the grid right-click menu, never as buttons.
        toolbar.Children.Add(_refresh);
        toolbar.Children.Add(_preview);
        toolbar.Children.Add(_print);
        toolbar.Children.Add(_close);
        Grid.SetRow(heading, 0);
        _root.Children.Add(heading);

        Grid.SetRow(_filterHost, 1);
        _root.Children.Add(_filterHost);

        ConfigureGrid();
        // Analysis tab over the same filtered dataset (pivot/chart/
        // slicers/drillthrough/saved views); permission-gated, the
        // report tab remains the default surface.
        _reportTab.Content = _grid;
        _analysisTab.Content = _analysis;
        _tabs.Items.Add(_reportTab);
        _tabs.Items.Add(_analysisTab);
        // Lazy analysis (Man 2026-12-31): pivot/chart bind only
        // when the user first opens the Analysis tab.
        _tabs.SelectionChanged += (_, _) =>
        {
            if (ReferenceEquals(_tabs.SelectedItem, _analysisTab)
                && _analysisDirty)
                BindAnalysisNow();
        };
        _tabs.SetResourceReference(StyleProperty, "VisuTabControlStyle");
        if (chartPanel is not null)
        {
            Grid.SetRow(chartPanel, 2);
            _root.Children.Add(chartPanel);
        }
        Grid.SetRow(_tabs, 2 + rowShift);
        _root.Children.Add(_tabs);

        _totalsBar.Padding = new Thickness(6, 2, 6, 2);
        _totalsBar.Margin = new Thickness(0, 2, 0, 0);
        _totalsBar.CornerRadius = new CornerRadius(6);
        _totalsBar.SetResourceReference(Border.BackgroundProperty, "SurfaceSecondaryBrush");
        _totalsBar.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        _totalsBar.BorderThickness = new Thickness(1);
        _totalsBar.Visibility = Visibility.Collapsed;
        _totals.FontWeight = FontWeights.Bold;
        _totalsBar.Child = _totals;
        Grid.SetRow(_totalsBar, 3 + rowShift);
        _root.Children.Add(_totalsBar);

        _status.Margin = new Thickness(0, 2, 0, 0);
        _status.FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(11);
        _status.Opacity = 0.75;
        Grid.SetRow(_status, 4 + rowShift);
        _root.Children.Add(_status);

        // Action bar at the BOTTOM of the window (layout rule): the report
        // commands (Refresh / Columns / Export / Print) live under the status
        // line instead of in the title row.
        // Explorer-style bottom command bar: flat, transparent, subtle 1px top divider.
        var actionBar = new Border
        {
            Child = toolbar,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 2, 0, 0),
            Margin = new Thickness(0, 2, 0, 0)
        };
        actionBar.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        Grid.SetRow(actionBar, 5 + rowShift);
        _root.Children.Add(actionBar);

        Content = _root;
    }

    private void ConfigureGrid()
    {
        _grid.AutoGenerateColumns = false;
        // Fixed display only (Man 2026-12-25): no editing, no
        // adding/deleting rows; double-click opens the source.
        _grid.IsReadOnly = true;
        _grid.CanUserAddRows = false;
        _grid.CanUserDeleteRows = false;
        _grid.CanUserResizeColumns = true;
        _grid.CanUserReorderColumns = true;
        _grid.CanUserSortColumns = true;
        _grid.Sorting += OnReportGridSorting;
        // Excel-like grids (owner spec item 1): numbered row
        // headers on every report grid — one central switch here
        // covers all 71 RptBase-derived report windows.
        GridEngine.ApplyStandard(_grid, "TableSurfaceBrush", "TableAlternateRowBrush");
        // ApplyStandard is the entry-grid (cell) policy; a report is a
        // read-only list, so restore full-row selection AFTER it or the
        // selected row never takes the TableSelectedBrush row colour
        // and SelectedRow/extra actions (GRNI approve) see no row.
        _grid.SelectionMode = DataGridSelectionMode.Single;
        _grid.SelectionUnit = DataGridSelectionUnit.FullRow;
        _grid.AlternationCount = 2;
        _grid.SetResourceReference(StyleProperty, "VisuDataGridStyle");
        _grid.SetResourceReference(DataGrid.ColumnHeaderStyleProperty, "VisuDataGridHeaderStyle");
        _grid.SetResourceReference(DataGrid.RowStyleProperty, "VisuDataGridRowStyle");
        _grid.SetResourceReference(DataGrid.CellStyleProperty, "VisuDataGridCellStyle");
        _grid.BorderThickness = new Thickness(0); // Excel-like: cell borders only
        _grid.SetResourceReference(DataGrid.BorderBrushProperty, "BorderBrush");
        _grid.MouseDoubleClick += (_, _) =>
        {
            if (SelectedRow is { } row)
                OnRowDrill(row);
        };
        // Enter opens/drills the selected row (read-only grid Enter
        // bubbles here from the central behavior); with no selection
        // it jumps to the first row instead of doing nothing.
        _grid.KeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Enter)
                return;
            e.Handled = true;
            if (SelectedRow is { } row)
                OnRowDrill(row);
            else
                JumpToFirstRow();
        };
        _grid.EnableRowVirtualization = true;
        _grid.EnableColumnVirtualization = true;
        // Central right-mouse mechanism: report row commands append
        // to the family set; header gets the column checkbox list.
        DataGridTableBehavior.SetCellMenuAugment(
            _grid, OnGridContextMenuOpening);
        // Audited rows get the central checkbox + green highlight
        // in the row-number column; unaudited rows show nothing.
        DataGridTableBehavior.SetRowAuditProvider(
            _grid,
            item => item is IReadOnlyDictionary<string, object?> row &&
                    AuditMarkOf(row) is { } mark
                ? new RowAuditInfo(AuditedByText(mark))
                : null,
            () => _hasAuditedRows);
        _grid.PreviewMouseLeftButtonDown += OnGridCellClick;
        // Totals follow the rows actually shown: central grid search
        // filtering must re-total, not leave full-report sums under
        // a filtered table.
        ((System.Collections.Specialized.INotifyCollectionChanged)_grid.Items)
            .CollectionChanged += (_, _) => RenderTotals();
    }

    private void JumpToFirstRow()
    {
        if (_grid.Items.Count == 0)
            return;
        _grid.SelectedIndex = 0;
        _grid.ScrollIntoView(_grid.Items[0]);
        if (_grid.Columns.Count > 0)
            _grid.CurrentCell = new DataGridCellInfo(_grid.Items[0], _grid.Columns[0]);
        _grid.Focus();
    }

    private static T? FindGridAncestor<T>(DependencyObject? node) where T : DependencyObject
    {
        for (var current = node; current is not null;
             current = WpfTree.ParentOf(current))
            if (current is T match)
                return match;
        return null;
    }

    private void OnGridCellClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 1)
            return;
        var cell = FindGridAncestor<DataGridCell>(e.OriginalSource as DependencyObject);
        if (cell?.DataContext is not IReadOnlyDictionary<string, object?> row)
            return;
        var key = ((cell.Column as DataGridTextColumn)?.Binding as Binding)?.Path.Path
            ?.Trim('[', ']');
        if (!string.IsNullOrEmpty(key))
            OnCellClick(row, key);
    }

    // ------------------------------------------------------------------
    // Row audit (Man 2026-12-30): right-mouse only, no extra report
    // buttons; the auditor holds REPORTS.AUDIT.MARK / .CLEAR.
    // ------------------------------------------------------------------

    /// <summary>The audit mark of one row, or null when the row is
    /// unaudited or carries no source identity (totals/aggregates).</summary>
    private RowAuditMark? AuditMarkOf(
        IReadOnlyDictionary<string, object?> row)
        => RptAudit.IdentityOf(row) is { } identity &&
           _auditMarks.TryGetValue(RptAudit.Key(identity), out var mark)
            ? mark
            : null;

    private static string AuditedByText(RowAuditMark mark)
    {
        var name = !string.IsNullOrWhiteSpace(mark.ByName)
            ? mark.ByName
            : mark.By ?? string.Empty;
        // Western digits in every language (owner rule): the date
        // is formatted invariantly, never CurrentCulture.
        var date = DateTimeOffset.TryParse(
                mark.AtUtc, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var at)
            ? at.ToLocalTime().ToString(
                "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            : mark.AtUtc;
        return string.Format(
            CultureInfo.InvariantCulture,
            LocalizedFormats.GetOrAdd(
                T("Reports.AuditedBy"), CompositeFormat.Parse),
            name, date);
    }

    /// <summary>Reloads the company's marks after a successful
    /// refresh (and after every mark/clear). A load failure is
    /// reported and shown in the status line, never swallowed and
    /// never modal on every refresh.</summary>
    private void LoadAuditMarks()
    {
        _auditLoadFailed = false;
        if (string.IsNullOrWhiteSpace(CurrentCompanyCode))
        {
            _auditMarks = new Dictionary<string, RowAuditMark>(
                StringComparer.Ordinal);
            _hasAuditedRows = false;
            return;
        }
        try
        {
            _auditMarks = RptAudit.LoadMarks(CurrentCompanyCode);
        }
        catch (Exception exAudit)
        {
            AppHost.Errors.Report(
                ErrorCodes.WindowOperationFailed, exAudit,
                "RptBase.LoadAuditMarks");
            _auditMarks = new Dictionary<string, RowAuditMark>(
                StringComparer.Ordinal);
            _auditLoadFailed = true;
        }
        // Dataset-level (not shown-level) so filtering never makes
        // the row-number column change width back and forth.
        _hasAuditedRows = _data is not null &&
            _data.Rows.Any(row => AuditMarkOf(row) is not null);
    }

    private List<IReadOnlyDictionary<string, object?>> ShownRows()
        => _grid.Items.Cast<object>()
            .OfType<IReadOnlyDictionary<string, object?>>().ToList();

    private void RunAuditCommand(
        bool mark, IReadOnlyList<RowAuditIdentity> identities)
    {
        if (identities.Count == 0)
            return;
        try
        {
            var display = string.IsNullOrWhiteSpace(CurrentUserDisplay)
                ? CurrentUserId
                : CurrentUserDisplay;
            if (mark)
                RptAudit.Mark(
                    CurrentCompanyCode, identities, CurrentUserId, display);
            else
                RptAudit.Clear(
                    CurrentCompanyCode, identities, CurrentUserId, display);
        }
        catch (InvalidOperationException exDenied)
        {
            // Permission refusal from the service: clear localized
            // message, never a silent no-op.
            ShowError("Reports.AuditDenied", exDenied);
            return;
        }
        catch (Exception exAudit)
        {
            AppHost.Errors.Report(
                ErrorCodes.WindowOperationFailed, exAudit,
                "RptBase.RunAuditCommand");
            ShowError("Reports.AuditFailed", exAudit);
            return;
        }
        LoadAuditMarks();
        if (_auditFilter != AuditFilterMode.All)
            ApplyHeaderFilterPredicate();
        DataGridTableBehavior.RefreshRowNumbers(_grid);
        RenderTotals();
        UpdateStatus();
    }

    /// <summary>Audit section of the grid right-mouse menu. Row
    /// commands appear only for a selected row with a source
    /// identity and the matching permission; the filter and the
    /// print toggle appear whenever shown rows can be audited.</summary>
    private void AddAuditMenuItems(ContextMenu menu)
    {
        var shown = ShownRows();
        var shownIdentities = shown
            .Select(row => RptAudit.IdentityOf(row))
            .Where(identity => identity is not null)
            .Select(identity => identity!.Value)
            .ToList();
        if (shownIdentities.Count == 0)
            return;
        menu.Items.Add(new Separator());
        void Command(string key, Action run)
        {
            var item = new MenuItem { Header = T(key) };
            AutomationProperties.SetName(item, T(key));
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }
        if (SelectedRow is { } row &&
            RptAudit.IdentityOf(row) is { } identity)
        {
            var audited = AuditMarkOf(row) is not null;
            if (!audited && AppHost.Permissions.Has(
                    PermCat.Reporting.AuditMark))
                Command("Reports.AuditRow", () => RunAuditCommand(
                    true, new[] { identity }));
            if (audited && AppHost.Permissions.Has(
                    PermCat.Reporting.AuditClear))
                Command("Reports.AuditClearRow", () => RunAuditCommand(
                    false, new[] { identity }));
        }
        // The grid is Single-selection, so the bulk command audits
        // every shown unaudited row with an identity, named so.
        var unauditedShown = shown
            .Where(r => AuditMarkOf(r) is null)
            .Select(r => RptAudit.IdentityOf(r))
            .Where(id => id is not null)
            .Select(id => id!.Value)
            .GroupBy(id => RptAudit.Key(id), StringComparer.Ordinal)
            .Select(group => group.First())
            .ToList();
        if (unauditedShown.Count > 0 && AppHost.Permissions.Has(
                PermCat.Reporting.AuditMark))
            Command("Reports.AuditAllShown", () => RunAuditCommand(
                true, unauditedShown));
        var filterMenu = new MenuItem { Header = T("Reports.AuditFilter") };
        AutomationProperties.SetName(filterMenu, T("Reports.AuditFilter"));
        foreach (var (mode, key) in new[]
                 {
                     (AuditFilterMode.All, "Reports.AuditFilterAll"),
                     (AuditFilterMode.Audited, "Reports.AuditFilterAudited"),
                     (AuditFilterMode.Unaudited, "Reports.AuditFilterUnaudited")
                 })
        {
            var item = new MenuItem
            {
                Header = T(key),
                IsCheckable = true,
                IsChecked = _auditFilter == mode
            };
            AutomationProperties.SetName(item, T(key));
            var chosen = mode;
            item.Click += (_, _) =>
            {
                _auditFilter = chosen;
                ApplyHeaderFilterPredicate();
                DataGridTableBehavior.RefreshRowNumbers(_grid);
                RenderTotals();
                UpdateStatus();
            };
            filterMenu.Items.Add(item);
        }
        menu.Items.Add(filterMenu);
        var showInPrint = new MenuItem
        {
            Header = T("Reports.AuditShowInPrint"),
            IsCheckable = true,
            IsChecked = _auditShowInPrint
        };
        AutomationProperties.SetName(
            showInPrint, T("Reports.AuditShowInPrint"));
        showInPrint.Click += (_, _) =>
        {
            _auditShowInPrint = !_auditShowInPrint;
            showInPrint.IsChecked = _auditShowInPrint;
        };
        menu.Items.Add(showInPrint);
    }

    private void OnGridContextMenuOpening(ContextMenu menu)
    {
        // Report commands live here, not as extra buttons
        // (Man 2026-12-25: Preview/Print/Close only).
        menu.Items.Add(new Separator());
        void Command(string key, Action run)
        {
            var item = new MenuItem { Header = T(key) };
            AutomationProperties.SetName(item, T(key));
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }
        Command("Common.Refresh", () => _ = RefreshAsync());
        Command("Common.Columns", () => OnColumnsClick(this, new RoutedEventArgs()));
        Command("Common.Export", () => OnExportClick(this, new RoutedEventArgs()));
        Command("Common.Search", OpenGridSearch);
        Command("Reports.Options", () => _options.RaiseEvent(
            new RoutedEventArgs(Button.ClickEvent, _options)));
        foreach (var (extra, labelKey) in _extraButtons)
            Command(labelKey, () => extra.RaiseEvent(
                new RoutedEventArgs(Button.ClickEvent, extra)));
        AddAuditMenuItems(menu);
        // The central mechanism already made the clicked cell
        // current, so row commands act on what was clicked.
        if (SelectedRow is not { } row)
            return;
        var actions = BuildRowContextActions(row);
        if (actions.Count == 0 && _headerFilters.Count == 0)
            return;
        menu.Items.Add(new Separator());
        foreach (var action in actions)
        {
            var item = new MenuItem { Header = T(action.LabelKey) };
            AutomationProperties.SetName(item, T(action.LabelKey));
            var handler = action.Handler;
            item.Click += async (_, _) =>
            {
                try { await handler(); }
                catch (Exception exCtx)
                {
                    if (exCtx is not ShouTech.Domain.AppError)
                        AppHost.Errors.Report(
                            ErrorCodes.WindowOperationFailed, exCtx, "RptBase.RowContext");
                    ShowError("Report.LoadFailed", exCtx);
                }
            };
            menu.Items.Add(item);
        }
        if (_headerFilters.Count > 0)
        {
            var clear = new MenuItem { Header = T("Reports.HeaderFilter.ClearAll") };
            clear.Click += (_, _) => ClearHeaderFilters();
            menu.Items.Add(clear);
        }
    }

    /// <summary>Enter in a item filter first jumps to the best
    /// matching row already in the table (item list / price
    /// list); only when nothing matches does the caller open the
    /// item search window.</summary>
    private bool TryJumpToItem(string query)
    {
        if (string.IsNullOrWhiteSpace(query) || _grid.Items.Count == 0)
            return false;
        object? best = null;
        var bestScore = 0;
        foreach (var item in _grid.Items)
        {
            if (item is not IReadOnlyDictionary<string, object?> row)
                continue;
            var text = string.Join(" ", row.Values
                .Select(value => Convert.ToString(value, CultureInfo.InvariantCulture)));
            var code = row.TryGetValue("Code", out var codeValue)
                ? Convert.ToString(codeValue, CultureInfo.InvariantCulture)
                : row.TryGetValue("ItemCode", out var itemCode)
                    ? Convert.ToString(itemCode, CultureInfo.InvariantCulture)
                    : null;
            var score = LookupSearch.MatchScore(text, query.Trim(), code);
            if (score > bestScore)
            {
                bestScore = score;
                best = item;
            }
        }
        if (best is null || bestScore == 0)
            return false;
        _grid.SelectedItem = best;
        _grid.ScrollIntoView(best);
        if (_grid.Columns.Count > 0)
            _grid.CurrentCell = new DataGridCellInfo(best, _grid.Columns[0]);
        _grid.Focus();
        return true;
    }

    // ------------------------------------------------------------------
    // Filters
    // ------------------------------------------------------------------

    private void BuildFilters()
    {
        _filtersReady = false;
        var filters = EffectiveFilters();
        _filterHost.Visibility = filters.Count == 0
            ? Visibility.Collapsed
            : Visibility.Visible;
        _filterBar.Children.Clear();
        _filterControls.Clear();

        // Sections SIDE BY SIDE and all visible (Man
        // 2026-12-25): rich filters group by purpose — main /
        // period / values / sources / search — as section cards
        // in a wrapping host, never tabs hiding each other.
        // Period from/to stay stacked in one column inside
        // their card. The capped scroll host is preserved so
        // rich filters never push the grid/actions off-screen.
        if (PlainSimpleFilters ||
            filters.Any(f => f.TabTextKey != null) || filters.Count > 6)
        {
            var groups = filters.Any(f => f.TabTextKey != null)
                ? filters.GroupBy(f => f.TabTextKey ?? string.Empty)
                    .Select(g => (Key: g.Key, Items: g.ToList()))
                    .ToList()
                : SectionOrder
                    .Select(section => (Key: section,
                        Items: filters.Where(f => SectionOf(f) == section).ToList()))
                    .Where(g => g.Items.Count > 0)
                    .ToList();
            var sections = new WrapPanel
            {
                Orientation = Orientation.Horizontal
            };
            foreach (var group in groups)
            {
                var pairs = group.Items.Count > 5 ? 2 : 1;
                var bar = CreateFormGrid(pairs);
                AddFilterFields(bar, group.Items);
                var card = new StackPanel { Margin = new Thickness(0, 0, 4, 2) };
                // Plain simple report: no section headings except
                // Sources (the checkboxes need their name), and no
                // coloured card background/border at all.
                if (!PlainSimpleFilters ||
                    group.Key == "Reports.Section.Sources")
                {
                    var heading = new TextBlock
                    {
                        Text = group.Key.Length == 0
                            ? T("Reports.Filter.All")
                            : T(group.Key),
                        FontWeight = FontWeights.SemiBold,
                        FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(11),
                        Margin = new Thickness(0, 0, 0, 3)
                    };
                    heading.SetResourceReference(
                        TextBlock.ForegroundProperty, "TextSecondaryBrush");
                    card.Children.Add(heading);
                }
                card.Children.Add(bar);
                // Plain widths fit their text: the date pair is
                // only as wide as a date beside its label, the
                // main fields a little wider, sources two check
                // columns. Rich reports keep the card widths.
                var plainWidth = group.Key switch
                {
                    "Reports.Section.Period" => 252.0,
                    "Reports.Section.Sources" => 316.0,
                    _ => 344.0
                };
                var host = new Border
                {
                    Child = card,
                    MinWidth = PlainSimpleFilters
                        ? plainWidth
                        : pairs == 2 ? 520 : 300,
                    MaxWidth = PlainSimpleFilters
                        ? plainWidth
                        : pairs == 2 ? 680 : 430,
                    Padding = PlainSimpleFilters
                        ? new Thickness(0)
                        : new Thickness(6, 3, 6, 3),
                    Margin = new Thickness(0, 0, 4, 4),
                    CornerRadius = new CornerRadius(6),
                    BorderThickness = new Thickness(
                        PlainSimpleFilters ? 0 : 1)
                };
                if (!PlainSimpleFilters)
                {
                    host.SetResourceReference(
                        Border.BackgroundProperty, "SurfaceSecondaryBrush");
                    host.SetResourceReference(
                        Border.BorderBrushProperty, "BorderBrush");
                }
                sections.Children.Add(host);
            }
            _filterHost.Child = new ScrollViewer
            {
                Content = sections,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                MaxHeight = 170
            };
            _filtersReady = true;
            return;
        }

        _filterHost.Child = new ScrollViewer
        {
            Content = _filterBar,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = 150
        };
        AddFilterFields(_filterBar, filters.ToList());
        _filtersReady = true;
    }

    private static readonly string[] SectionOrder =
    {
        "Reports.Section.Main", "Reports.Section.Period",
        "Reports.Section.Values", "Reports.Section.Sources",
        "Reports.Section.Search"
    };

    private static string SectionOf(RptFlt flt)
    {
        if (flt.Kind == RptFltKind.Check)
            return "Reports.Section.Sources";
        if (flt.Kind is RptFltKind.DateFrom or RptFltKind.DateTo)
            return "Reports.Section.Period";
        if (flt.Kind is RptFltKind.Item or RptFltKind.Warehouse or
            RptFltKind.ItemClass or RptFltKind.ItemGroup or
            RptFltKind.Customer or RptFltKind.Supplier or
            RptFltKind.Rep or RptFltKind.CostCenter or
            RptFltKind.Currency or RptFltKind.Unit)
            return "Reports.Section.Main";
        if (flt.Kind is RptFltKind.Number or RptFltKind.Choice)
            return "Reports.Section.Values";
        return "Reports.Section.Search";
    }

    private static readonly string[] PriceColumns =
        { "SalePrice", "UnitPrice", "Price", "AvgCost" };
    private static readonly string[] QtyColumns = { "Qty", "OnHand" };
    private static readonly string[] AmountColumns =
    {
        "Total", "Amount", "Net", "Balance", "GrandTotal",
        "OpenBase", "OpenAmount", "Remaining", "Debit", "Credit"
    };
    private static readonly string[] SourceColumns =
        { "MoveType", "DocType", "Source" };
    private static readonly string[] SourceRowKeys =
        { "MoveTypeCode", "MoveType", "DocType", "Source" };
    private static readonly string[] SourceNames =
        { "Purchases", "Sales", "Returns", "StockIn", "StockOut" };
    private static readonly (string Key, string Label)[] SourceFilters =
    {
        ("CmnSrcPurchases", "Inventory.MoveType.Purchase"),
        ("CmnSrcSales", "Inventory.MoveType.Sale"),
        ("CmnSrcReturns", "Reports.Filter.Returns"),
        ("CmnSrcStockIn", "Inventory.MoveType.StockIn"),
        ("CmnSrcStockOut", "Inventory.MoveType.StockOut")
    };

    /// <summary>The report's own purpose filters plus the rich
    /// common set its columns support (Man 2026-12-25: pre-report
    /// filters were very poor; each report by name needs search
    /// over its related data — item/unit/price/movement/
    /// stagnation and source checkboxes purchases/sales/returns/
    /// stock in/out). Common filters apply centrally to the
    /// loaded rows (ApplyCommonFilters), so every value has a
    /// real effect and totals are recomputed.</summary>
    private List<RptFlt> EffectiveFilters()
    {
        // Simple report: its own filters only, no rich common set.
        if (PlainSimpleFilters)
            return new List<RptFlt>(_def!.Filters);
        var filters = new List<RptFlt>(_def!.Filters);
        var keys = new HashSet<string>(
            filters.Select(f => f.Key), StringComparer.Ordinal);
        var columns = new HashSet<string>(
            _def.Columns.Select(c => c.Key), StringComparer.Ordinal);
        void Add(RptFlt flt)
        {
            if (keys.Add(flt.Key))
                filters.Add(flt);
        }
        Add(new RptFlt
        {
            Key = "CmnSearch", LabelTextKey = "Reports.Filter.SearchText",
            Kind = RptFltKind.Text
        });
        if (columns.Contains("Unit"))
            Add(new RptFlt
            {
                Key = "CmnUnit", LabelTextKey = "Reports.Col.Unit",
                Kind = RptFltKind.Text
            });
        if (columns.Overlaps(PriceColumns) &&
            !keys.Contains("PriceFrom"))
        {
            Add(new RptFlt
            {
                Key = "CmnPriceFrom", LabelTextKey = "Reports.Filter.PriceFrom",
                Kind = RptFltKind.Number
            });
            Add(new RptFlt
            {
                Key = "CmnPriceTo", LabelTextKey = "Reports.Filter.PriceTo",
                Kind = RptFltKind.Number
            });
        }
        if (columns.Overlaps(QtyColumns) &&
            !keys.Contains("QtyFrom"))
        {
            Add(new RptFlt
            {
                Key = "CmnQtyFrom", LabelTextKey = "Reports.Filter.QtyFrom",
                Kind = RptFltKind.Number
            });
            Add(new RptFlt
            {
                Key = "CmnQtyTo", LabelTextKey = "Reports.Filter.QtyTo",
                Kind = RptFltKind.Number
            });
        }
        if (columns.Contains("LastMovement"))
            Add(new RptFlt
            {
                Key = "CmnStagnantDays",
                LabelTextKey = "Reports.Filter.StagnantDays",
                Kind = RptFltKind.Number
            });
        if (columns.Overlaps(AmountColumns) &&
            !keys.Contains("AmountFrom"))
        {
            Add(new RptFlt
            {
                Key = "CmnAmountFrom",
                LabelTextKey = "Reports.Filter.AmountFrom",
                Kind = RptFltKind.Number
            });
            Add(new RptFlt
            {
                Key = "CmnAmountTo",
                LabelTextKey = "Reports.Filter.AmountTo",
                Kind = RptFltKind.Number
            });
        }
        // A dated report with no period of its own still gets a
        // real from/to pair (blank = all dates), stacked together.
        if (!filters.Any(f => f.Kind is RptFltKind.DateFrom or RptFltKind.DateTo) &&
            _def.Columns.Any(c => c.Type is RptColType.Date or RptColType.DateTime))
        {
            Add(new RptFlt
            {
                Key = "CmnDateFrom", LabelTextKey = "Reports.Filter.DateFrom",
                Kind = RptFltKind.DateFrom
            });
            Add(new RptFlt
            {
                Key = "CmnDateTo", LabelTextKey = "Reports.Filter.DateTo",
                Kind = RptFltKind.DateTo
            });
        }
        if (_def.Columns.Any(c => RptRend.IsNumeric(c.Type)))
            Add(new RptFlt
            {
                Key = "CmnNonZeroOnly",
                LabelTextKey = "Reports.Filter.NonZeroOnly",
                Kind = RptFltKind.Check, DefaultValue = false
            });
        Add(new RptFlt
        {
            Key = "CmnShowTotals",
            LabelTextKey = "Reports.Filter.ShowTotals",
            Kind = RptFltKind.Check, DefaultValue = true
        });
        if (columns.Overlaps(SourceColumns) &&
            !keys.Any(k => k.StartsWith("Op", StringComparison.Ordinal)))
        {
foreach (var (key, label) in SourceFilters)
                Add(new RptFlt
                {
                    Key = key, LabelTextKey = label,
                    Kind = RptFltKind.Check, DefaultValue = true
                });
        }
        return filters;
    }

    /// <summary>Applies the common rich filters to loaded rows:
    /// multi-part search (any order, Arabic digits normalized),
    /// unit, price/quantity ranges, stagnation days, and source
    /// checkboxes. Totals recompute over the kept rows.</summary>
    private static RptData ApplyCommonFilters(RptData data, RptFltValues filters)
    {
        var search = NormalizeSearch(filters.GetString("CmnSearch"));
        var tokens = search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var unit = filters.GetString("CmnUnit")?.Trim();
        var priceFrom = ParseCommonDec(filters.GetString("CmnPriceFrom"));
        var priceTo = ParseCommonDec(filters.GetString("CmnPriceTo"));
        var qtyFrom = ParseCommonDec(filters.GetString("CmnQtyFrom"));
        var qtyTo = ParseCommonDec(filters.GetString("CmnQtyTo"));
        var stagnant = ParseCommonDec(filters.GetString("CmnStagnantDays"));
        var amountFrom = ParseCommonDec(filters.GetString("CmnAmountFrom"));
        var amountTo = ParseCommonDec(filters.GetString("CmnAmountTo"));
        var dateFrom = filters.GetDate("CmnDateFrom");
        var dateTo = filters.GetDate("CmnDateTo");
        var nonZeroOnly = filters.GetString("CmnNonZeroOnly") == "1";
        var sources = SourceNames
            .Where(name => filters.GetString("CmnSrc" + name) is not null)
            .ToDictionary(name => name,
                name => filters.GetString("CmnSrc" + name) == "1",
                StringComparer.Ordinal);
        if (tokens.Length == 0 && string.IsNullOrEmpty(unit) &&
            priceFrom is null && priceTo is null && qtyFrom is null &&
            qtyTo is null && stagnant is null &&
            amountFrom is null && amountTo is null &&
            dateFrom is null && dateTo is null && !nonZeroOnly &&
            (sources.Count == 0 || sources.Values.All(v => v)))
            return data;

        decimal? CellDec(IReadOnlyDictionary<string, object?> row,
            params string[] names)
        {
            foreach (var name in names)
                if (row.TryGetValue(name, out var value) && value is not null &&
                    decimal.TryParse(Convert.ToString(value,
                        CultureInfo.InvariantCulture),
                        NumberStyles.Number, CultureInfo.InvariantCulture,
                        out var parsed))
                    return parsed;
            return null;
        }
        bool InRange(decimal? value, decimal? from, decimal? to)
            => (from is null || (value is not null && value >= from)) &&
               (to is null || (value is not null && value <= to));

        var rows = data.Rows.Where(row =>
        {
            if (tokens.Length > 0)
            {
                var text = NormalizeSearch(string.Join(" ",
                    row.Values.Select(v => Convert.ToString(v,
                        CultureInfo.InvariantCulture))));
                if (!tokens.All(text.Contains))
                    return false;
            }
            if (!string.IsNullOrEmpty(unit) &&
                !(row.GetValueOrDefault("Unit")?.ToString() ?? string.Empty)
                    .Contains(unit, StringComparison.OrdinalIgnoreCase))
                return false;
            if (!InRange(CellDec(row, PriceColumns),
                    priceFrom, priceTo))
                return false;
            if (!InRange(CellDec(row, QtyColumns), qtyFrom, qtyTo))
                return false;
            if (!InRange(CellDec(row, AmountColumns), amountFrom, amountTo))
                return false;
            if (dateFrom is not null || dateTo is not null)
            {
                DateTime? rowDate = null;
                foreach (var col in data.Columns.Where(c =>
                             c.Type is RptColType.Date or RptColType.DateTime))
                {
                    var value = row.GetValueOrDefault(col.Key);
                    rowDate = value switch
                    {
                        DateTime dt => dt,
                        DateOnly d => d.ToDateTime(TimeOnly.MinValue),
                        _ => DateTime.TryParse(
                            Convert.ToString(value, CultureInfo.InvariantCulture),
                            CultureInfo.InvariantCulture,
                            DateTimeStyles.None, out var parsed)
                            ? parsed : null
                    };
                    if (rowDate is not null)
                        break;
                }
                if (rowDate is null ||
                    (dateFrom is not null && rowDate.Value.Date < dateFrom.Value.Date) ||
                    (dateTo is not null && rowDate.Value.Date > dateTo.Value.Date))
                    return false;
            }
            if (nonZeroOnly && !data.Columns
                    .Where(c => RptRend.IsNumeric(c.Type))
                    .Any(c => (CellDec(row, c.Key) ?? 0m) != 0m))
                return false;
            if (stagnant is not null)
            {
                var last = row.GetValueOrDefault("LastMovement");
                if (last is DateTime moved &&
                    moved.Date > AppClock.Today.AddDays(-(double)stagnant.Value))
                    return false;
            }
            if (sources.Count > 0 && !sources.Values.All(v => v))
            {
                var kind = ClassifySource(row);
                if (kind is not null && !sources.GetValueOrDefault(kind, true))
                    return false;
            }
            return true;
        }).ToList();

        IReadOnlyDictionary<string, object?>? totals = data.Totals;
        if (totals is not null)
        {
            var recomputed = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var (key, value) in totals)
            {
                var column = data.Columns.FirstOrDefault(c => c.Key == key);
                recomputed[key] = column is not null &&
                    IsSummableColumn(column)
                    ? rows.Sum(row => CellDec(row, key) ?? 0m)
                    : value;
            }
            totals = recomputed;
        }
        return new RptData
        {
            Columns = data.Columns, Rows = rows,
            Totals = totals, StatusNote = data.StatusNote
        };
    }

    /// <summary>Columns a totals line may sum: money/counts, never
    /// percents, averages, unit prices or rates (summing those
    /// across rows is a false total).</summary>
    internal static bool IsSummableColumn(RptCol col) =>
        RptRend.IsNumeric(col.Type) &&
        col.Type != RptColType.Percent &&
        !col.Key.Contains("Avg", StringComparison.OrdinalIgnoreCase) &&
        !col.Key.Contains("Price", StringComparison.OrdinalIgnoreCase) &&
        !col.Key.Contains("Rate", StringComparison.OrdinalIgnoreCase) &&
        !col.Key.Contains("Pct", StringComparison.OrdinalIgnoreCase) &&
        !col.Key.Contains("Percent", StringComparison.OrdinalIgnoreCase) &&
        !col.Key.Contains("Ratio", StringComparison.OrdinalIgnoreCase);

    private static string? ClassifySource(
        IReadOnlyDictionary<string, object?> row)
    {
        var text = string.Join(" ", SourceRowKeys
            .Select(name => row.GetValueOrDefault(name)?.ToString()))
            .ToUpperInvariant();
        if (text.Contains("SRT") || text.Contains("PRT") ||
            text.Contains("RETURN") || text.Contains("مرتجع"))
            return "Returns";
        if (text.Contains("PUR") || text.Contains("شراء"))
            return "Purchases";
        if (text.Contains("SAL") || text.Contains("POS") ||
            text.Contains("بيع"))
            return "Sales";
        if (text.Contains("ENT") || text.Contains("إدخال") ||
            text.Contains("STOCKIN") || text.Contains("STOCK IN"))
            return "StockIn";
        if (text.Contains("EXT") || text.Contains("إخراج") ||
            text.Contains("STOCKOUT") || text.Contains("STOCK OUT"))
            return "StockOut";
        return null;
    }

    private static string NormalizeSearch(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;
        var chars = text.Trim().ToLowerInvariant().Select(c => c switch
        {
            >= '٠' and <= '٩' => (char)('0' + (c - '٠')),
            >= '۰' and <= '۹' => (char)('0' + (c - '۰')),
            _ => c
        });
        return new string(chars.ToArray());
    }

    private static decimal? ParseCommonDec(string? value)
        => decimal.TryParse(NormalizeSearch(value),
            NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed)
            ? parsed : null;

    // From/to pairs (dates, quantity, price) always stacked
    // under each other in the same pair column, never split
    // across sections/rows (Man 2026-12-25).
    private void AddFilterFields(Grid bar, List<RptFlt> filters)
    {
        var pairCount = Math.Max(1, bar.ColumnDefinitions.Count / 2);
        var occupied = new HashSet<(int Row, int Pair)>();
        (int Row, int Pair) NextFree()
        {
            for (var row = 0; ; row++)
                for (var pair = 0; pair < pairCount; pair++)
                    if (occupied.Add((row, pair)))
                        return (row, pair);
        }
        var placed = new HashSet<RptFlt>();
        foreach (var flt in filters)
        {
            if (placed.Contains(flt))
                continue;
            var (row, pair) = NextFree();
            AddFilterField(bar, row, pair, flt);
            placed.Add(flt);
            if (flt.Kind == RptFltKind.DateFrom ||
                flt.Key.EndsWith("From", StringComparison.Ordinal))
            {
                var to = filters.FirstOrDefault(f =>
                    !placed.Contains(f) &&
                    ((flt.Kind == RptFltKind.DateFrom &&
                      f.Kind == RptFltKind.DateTo) ||
                     string.Equals(f.Key,
                         flt.Key[..^4] + "To", StringComparison.Ordinal)));
                if (to is not null && occupied.Add((row + 1, pair)))
                {
                    AddFilterField(bar, row + 1, pair, to);
                    placed.Add(to);
                }
            }
        }
    }

    // Owner 2026-12-25: field width suits its text, neither less
    // nor more — a filter field never stretches across its star
    // column (item-movement fields were huge). Width is measured
    // from the longest choice/value text at the field font.
    private double FitWidth(RptFlt flt, Control input)
    {
        var sample = flt.Kind switch
        {
            RptFltKind.DateFrom or RptFltKind.DateTo => "2026-12-25",
            RptFltKind.Number => "123456789.00",
            RptFltKind.Item => "123456 - Item name example text",
            _ when input is ComboBox combo => combo.Items
                .OfType<ComboBoxItem>()
                .Select(i => i.Content?.ToString() ?? string.Empty)
                .OrderByDescending(t => t.Length)
                .FirstOrDefault() ?? "Choice",
            _ => "Search text example"
        };
        var formatted = new System.Windows.Media.FormattedText(
            sample, CultureInfo.CurrentUICulture, FlowDirection,
            new System.Windows.Media.Typeface(
                input.FontFamily, input.FontStyle,
                input.FontWeight, input.FontStretch),
            Math.Max(11, input.FontSize),
            System.Windows.Media.Brushes.Black, 1.0);
        var chrome = input is ComboBox ? 42 : input is DatePicker ? 34 : 16;
        return Math.Clamp(formatted.Width + chrome, 104, 320);
    }

    private void AddFilterField(Grid bar, int row, int pair, RptFlt flt)
    {
            Control input = flt.Kind switch
            {
                RptFltKind.DateFrom or RptFltKind.DateTo => new DatePicker
                {
                    MinWidth = ShouTech.App.Services.VisuId.FieldWidthShort
                },
                RptFltKind.Choice => BuildCombo(flt.Choices, localizeItems: true),
                RptFltKind.Warehouse => BuildCombo(LoadWarehouseChoices()),
                RptFltKind.ItemGroup => BuildCombo(LoadItemGroupChoices()),
                RptFltKind.ItemClass => BuildCombo(LoadClassChoices()),
                RptFltKind.Customer => BuildCombo(LoadCustomerChoices()),
                RptFltKind.Supplier => BuildCombo(LoadSupplierChoices()),
                RptFltKind.Rep => BuildCombo(LoadRepChoices()),
                RptFltKind.CostCenter => BuildCombo(LoadCostCenterChoices()),
                RptFltKind.Currency => BuildCombo(LoadCurrencyChoices()),
                RptFltKind.Check => new CheckBox
                {
                    IsChecked = flt.DefaultValue is not bool startChecked || startChecked,
                    VerticalAlignment = VerticalAlignment.Center,
                    FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(11)
                },
                RptFltKind.Unit => BuildCombo(LoadUnitChoices()),
                RptFltKind.Item => new TextBox { MinWidth = ShouTech.App.Services.VisuId.FieldWidthShort, ToolTip = T("Inventory.ItemFilterHint") },
                RptFltKind.Number => new TextBox
                {
                    MinWidth = ShouTech.App.Services.VisuId.FieldWidthShort,
                    TextAlignment = TextAlignment.Center
                },
                _ => new TextBox { MinWidth = ShouTech.App.Services.VisuId.FieldWidthShort }
            };

            if (flt.DefaultValue is DateTime dt && input is DatePicker dp)
                dp.SelectedDate = dt;
            else if (flt.DefaultValue is string s && input is TextBox tb)
                tb.Text = s;
            else if (flt.DefaultValue is string choice && input is ComboBox combo)
            {
                var match = combo.Items.OfType<ComboBoxItem>()
                    .FirstOrDefault(item => string.Equals(
                        item.Tag as string, choice, StringComparison.Ordinal));
                if (match is not null)
                    combo.SelectedItem = match;
            }

            if (flt.Kind == RptFltKind.Number)
                // Western digits only, like every number field.
                FlowAlign.SetLtrContent(input, true);
            UIElement filterCell = input;
            if (flt.Kind == RptFltKind.Item && input is TextBox itemFilter)
            {
                // Search fields search themselves (owner rule
                // 2026-12-17/18): no magnifier/lookup button beside
                // the field. Enter searches (AttachFilterEnter);
                // F9 opens the picker where the window allows it.
                ApplyFieldStyle(itemFilter);
                itemFilter.TextChanged += (_, _) => itemFilter.Tag = null;
                if (ItemFilterPicker)
                {
                    void PickAndShow()
                    {
                        var item = SerWin.PickItem(this, itemFilter.Text);
                        if (item == null)
                            return;
                        itemFilter.Text = $"{item.Code} - {item.Name}";
                        itemFilter.Tag = item.Code;
                        _highlightValue = item.Code;
                        _ = RefreshAndSelectFirstAsync();
                    }
                    ContextualSearchRegistry.Register(itemFilter,
                        () => { PickAndShow(); return true; });
                }
            }

            // Enter in any filter is wired once, centrally, by
            // AttachFilterEnter (owner search rule 2026-12-16).
            if (input is not CheckBox)
            {
                input.MinWidth = FitWidth(flt, input);
                input.Width = double.NaN;
                input.HorizontalAlignment = HorizontalAlignment.Stretch;
            }
            // No visible Refresh button (Man 2026-12-25):
            // changing a check/choice/date re-queries at once;
            // text/number filters run on Enter.
            switch (input)
            {
                case CheckBox check:
                    check.Click += (_, _) =>
                    { if (_filtersReady && !_optionsDialogOpen) _ = RefreshAsync(); };
                    break;
                case ComboBox choice:
                    choice.SelectionChanged += (_, _) =>
                    { if (_filtersReady && !_optionsDialogOpen) _ = RefreshAsync(); };
                    break;
                case DatePicker picker:
                    picker.SelectedDateChanged += (_, _) =>
                    { if (_filtersReady && !_optionsDialogOpen) _ = RefreshAsync(); };
                    break;
            }
            AddFormField(bar, row, pair, flt.LabelTextKey, filterCell);
            _filterControls[flt.Key] = input;
            AttachFilterEnter(input, flt.Kind == RptFltKind.Item);
    }

    private static ComboBox BuildCombo(
        IReadOnlyList<KeyValuePair<string, string>>? choices,
        bool localizeItems = false)
    {
        // The field searches itself (owner 2026-12-18): editable,
        // typing jumps to / narrows by the typed text, no side button.
        var combo = new ComboBox
        {
            MinWidth = ShouTech.App.Services.VisuId.FieldWidthShort,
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
                    values.Set(key, ComboValue(cb));
                    break;
                case CheckBox check:
                    values.Set(key, check.IsChecked == true ? "1" : "0");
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

    /// <summary>Enter in any filter field runs the report (owner
    /// search rule: Enter searches, it is never dead). A item
    /// filter with no picked item yet opens the item search
    /// window instead; picking there refreshes and highlights the
    /// first matching row.</summary>
    private void AttachFilterEnter(Control input, bool isItem)
    {
        input.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (System.Windows.Input.Key.Enter or System.Windows.Input.Key.Return))
                return;
            if (input is ComboBox combo && combo.IsDropDownOpen)
                return; // Enter picks the highlighted choice first.
            e.Handled = true;
            if (_optionsDialogOpen)
            {
                _optionsAccept?.Invoke();
                return;
            }
            if (isItem && ItemFilterPicker && input is TextBox itemBox && itemBox.Tag is null
                && !string.IsNullOrWhiteSpace(itemBox.Text))
            {
                var item = SerWin.PickItem(this, itemBox.Text);
                if (item == null)
                    return;
                itemBox.Text = $"{item.Code} - {item.Name}";
                itemBox.Tag = item.Code;
                _highlightValue = item.Code;
            }
            _ = RefreshAndSelectFirstAsync();
        };
    }

    private async Task RefreshAndSelectFirstAsync()
    {
        await RefreshAsync();
        SelectFirstRow();
    }

    /// <summary>Moves to and highlights (selected-row color) the
    /// first result row after a search/refresh, so the found row is
    /// visible without hunting through the schedule.</summary>
    private void SelectFirstRow()
    {
        if (_grid.Items.Count == 0)
            return;
        // A searched/picked value (e.g. item code) wins over the
        // first row: move to and highlight its row by row colour.
        if (!string.IsNullOrWhiteSpace(_highlightValue) && _data is not null)
        {
            var match = _data.Rows.FirstOrDefault(row => row.Values.Any(value =>
                string.Equals(Convert.ToString(value, CultureInfo.InvariantCulture),
                    _highlightValue, StringComparison.OrdinalIgnoreCase)));
            if (match is not null)
            {
                _grid.SelectedItem = match;
                _grid.ScrollIntoView(match);
                if (_grid.Columns.Count > 0)
                    _grid.CurrentCell = new DataGridCellInfo(match, _grid.Columns[0]);
                return;
            }
        }
        var first = _grid.Items[0];
        _grid.SelectedItem = first;
        _grid.ScrollIntoView(first);
        if (_grid.Columns.Count > 0)
            _grid.CurrentCell = new DataGridCellInfo(first, _grid.Columns[0]);
    }

    private void OpenGridSearch()
    {
        _tabs.SelectedItem = _reportTab;
        GridSearchBehavior.OpenSearch(_grid);
    }

    /// <summary>Central report START / options window (Man
    /// 2026-12-25, compared with Al-Ameen conditions window,
    /// Dynamics request page, Odoo/ERPNext top filters — see
    /// docs/REPORT_OPTIONS_RESEARCH_2026-12-25.md). Reports that
    /// need a start window (final statements) open it first;
    /// every other report opens directly and reaches the same
    /// professional window from Options. One set of real fields,
    /// grouped in purpose sections side by side; period presets;
    /// range validation before running; Reset to the report's
    /// defaults; last accepted options remembered per company/
    /// user/report (Dynamics SaveValues, Al-Ameen saved options);
    /// Cancel restores exactly what was there before — editing
    /// in the dialog never re-queries behind it. Buttons follow
    /// the report contract: Run / Preview / Print / Close.</summary>
    private void RunAfterOptions()
    {
        if (_previewAfterRun)
            OnPreviewClick(this, new RoutedEventArgs());
        else if (_printAfterRun)
            OnPrintClick(this, new RoutedEventArgs());
        _previewAfterRun = false;
        _printAfterRun = false;
    }

    private Dictionary<string, object?> SnapshotFilters()
        => _filterControls.ToDictionary(
            entry => entry.Key,
            entry => CaptureFilterValue(entry.Value),
            StringComparer.Ordinal);

    private void RestoreSnapshot(Dictionary<string, object?> snapshot)
    {
        foreach (var (key, value) in snapshot)
            if (_filterControls.TryGetValue(key, out var control))
                RestoreFilterValue(control, value);
    }

    private void SaveStartOptions()
    {
        try
        {
            var values = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var (key, control) in _filterControls)
                values[key] = control switch
                {
                    DatePicker picker => picker.SelectedDate?.ToString(
                        "yyyy-MM-dd", CultureInfo.InvariantCulture),
                    CheckBox check => check.IsChecked == true ? "1" : "0",
                    ComboBox combo => ComboValue(combo),
                    TextBox text => text.Tag as string ?? text.Text,
                    _ => null
                };
            WinPref.SaveValue(ColumnScope(), "StartOptions",
                JsonSerializer.Serialize(values));
        }
        catch (Exception exSave)
        {
            AppHost.Errors.Report(ErrorCodes.SettingsSaveFailed,
                exSave, "RptBase.SaveStartOptions");
        }
    }

    private void LoadStartOptions()
    {
        try
        {
            var json = WinPref.LoadValue(ColumnScope(), "StartOptions");
            if (string.IsNullOrWhiteSpace(json))
                return;
            var values = JsonSerializer.Deserialize<Dictionary<string, string?>>(json);
            if (values is null)
                return;
            foreach (var (key, value) in values)
            {
                if (!_filterControls.TryGetValue(key, out var control))
                    continue;
                switch (control)
                {
                    case DatePicker picker:
                        picker.SelectedDate = DateTime.TryParseExact(value,
                            "yyyy-MM-dd", CultureInfo.InvariantCulture,
                            DateTimeStyles.None, out var date) ? date : null;
                        break;
                    case CheckBox check:
                        check.IsChecked = value == "1";
                        break;
                    case ComboBox combo:
                        RestoreFilterValue(combo, value ?? string.Empty);
                        break;
                    case TextBox text:
                        text.Text = value ?? string.Empty;
                        text.Tag = null;
                        break;
                }
            }
        }
        catch (Exception exLoad)
        {
            AppHost.Errors.Report(ErrorCodes.SettingsLoadFailed,
                exLoad, "RptBase.LoadStartOptions");
        }
    }

    /// <summary>Range validation before running (Dynamics request
    /// page validates From &lt;= To in its contract): every
    /// date pair and numeric from/to pair, and every numeric
    /// field must hold a number. Returns the offending control
    /// so the dialog can focus it; null means valid.</summary>
    private Control? ValidateStartOptions(out string errorKey)
    {
        errorKey = string.Empty;
        var filters = EffectiveFilters();
        foreach (var flt in filters)
        {
            if (!_filterControls.TryGetValue(flt.Key, out var control))
                continue;
            if (flt.Kind == RptFltKind.Number &&
                control is TextBox number &&
                !string.IsNullOrWhiteSpace(number.Text) &&
                ParseCommonDec(number.Text) is null)
            {
                errorKey = "Reports.StartInvalidNumber";
                return control;
            }
            if (flt.Kind == RptFltKind.DateFrom &&
                control is DatePicker fromPicker)
            {
                var toFlt = filters.FirstOrDefault(f =>
                    f.Kind == RptFltKind.DateTo);
                if (toFlt is not null &&
                    _filterControls.TryGetValue(toFlt.Key, out var toControl) &&
                    toControl is DatePicker toPicker &&
                    fromPicker.SelectedDate is { } fromDate &&
                    toPicker.SelectedDate is { } toDate &&
                    fromDate.Date > toDate.Date)
                {
                    errorKey = "Reports.StartInvalidRange";
                    return toControl;
                }
            }
            if (flt.Key.EndsWith("From", StringComparison.Ordinal) &&
                control is TextBox fromBox)
            {
                var toKey = flt.Key[..^4] + "To";
                if (_filterControls.TryGetValue(toKey, out var toControl) &&
                    toControl is TextBox toBox &&
                    ParseCommonDec(fromBox.Text) is { } fromValue &&
                    ParseCommonDec(toBox.Text) is { } toValue &&
                    fromValue > toValue)
                {
                    errorKey = "Reports.StartInvalidRange";
                    return toControl;
                }
            }
        }
        return null;
    }

    private async Task<bool> ShowReportOptionsAsync(bool firstRequest)
    {
        try
        {
            await PrepareFiltersAsync(CancellationToken.None);
            _def ??= BuildDefinition();
            if (_filterControls.Count == 0)
                BuildFilters();
            if (firstRequest)
                LoadStartOptions();
            var snapshot = SnapshotFilters();
            var error = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 0),
                Visibility = Visibility.Collapsed
            };
            error.SetResourceReference(
                TextBlock.ForegroundProperty, "ErrorBrush");
            Button MakeButton(string key, bool isDefault = false,
                bool isCancel = false)
            {
                var button = new Button
                {
                    Content = T(key),
                    IsDefault = isDefault,
                    IsCancel = isCancel,
                    MinWidth = ShouTech.App.Services.VisuId.ButtonMinWidth,
                    Margin = new Thickness(8, 0, 0, 0)
                };
                button.SetResourceReference(StyleProperty, "VisuButtonStyle");
                return button;
            }
            var run = MakeButton("Reports.Run", isDefault: true);
            var preview = MakeButton("Common.Preview");
            var print = MakeButton("Common.Print");
            var close = MakeButton("Common.Close", isCancel: true);
            var reset = MakeButton("Reports.ResetDefaults");
            reset.Margin = new Thickness(0);
            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal
            };
            FlowAlign.End(buttons);
            buttons.Children.Add(run);
            buttons.Children.Add(preview);
            buttons.Children.Add(print);
            buttons.Children.Add(close);
            var footer = new Grid { Margin = new Thickness(0, 12, 0, 0) };
            footer.ColumnDefinitions.Add(
                new ColumnDefinition { Width = GridLength.Auto });
            footer.ColumnDefinitions.Add(
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(reset, 0);
            Grid.SetColumn(buttons, 1);
            footer.Children.Add(reset);
            footer.Children.Add(buttons);
            // Header expresses the report's purpose, like every
            // report's first window must (Man 2026-12-25).
            var heading = new TextBlock
            {
                Text = T(_def.TitleTextKey),
                FontWeight = FontWeights.SemiBold,
                FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(13),
                TextWrapping = TextWrapping.Wrap
            };
            var hint = new TextBlock
            {
                Text = T("Reports.StartHint"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 8)
            };
            hint.SetResourceReference(
                TextBlock.ForegroundProperty, "TextSecondaryBrush");
            // Period presets (Odoo/Dynamics): one click sets the
            // from/to pair; the fields stay editable after.
            var presets = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 0, 0, 8)
            };
            var datePickers = EffectiveFilters()
                .Where(f => f.Kind is RptFltKind.DateFrom or RptFltKind.DateTo)
                .Select(f => _filterControls.GetValueOrDefault(f.Key) as DatePicker)
                .OfType<DatePicker>().ToList();
            if (datePickers.Count >= 2)
            {
                void Preset(string key, DateTime? from, DateTime? to)
                {
                    var button = MakeButton(key);
                    button.Margin = new Thickness(0, 0, 8, 0);
                    button.Click += (_, _) =>
                    {
                        datePickers[0].SelectedDate = from;
                        datePickers[1].SelectedDate = to;
                        error.Visibility = Visibility.Collapsed;
                    };
                    presets.Children.Add(button);
                }
                var today = AppClock.Today;
                Preset("Reports.PeriodToday", today, today);
                Preset("Reports.PeriodThisMonth",
                    new DateTime(today.Year, today.Month, 1), today);
                Preset("Reports.PeriodThisYear",
                    new DateTime(today.Year, 1, 1), today);
                Preset("Reports.PeriodAll", null, null);
            }
            // Host the report's real filter controls in the dialog,
            // then return them to the window: one set of fields,
            // values identical in dialog and report.
            _root.Children.Remove(_filterHost);
            var body = new StackPanel { Margin = new Thickness(8) };
            body.Children.Add(heading);
            body.Children.Add(hint);
            if (presets.Children.Count > 0)
                body.Children.Add(presets);
            if (_filterControls.Count > 0)
                body.Children.Add(_filterHost);
            body.Children.Add(error);
            body.Children.Add(footer);
            // Size to the report's own fields: a small report gets
            // a small start window, a rich one the vertical
            // taller-than-wide window (Man 2026-12-25), always
            // inside the work area.
            var filterCount = Math.Max(1, _filterControls.Count);
            var work = SystemParameters.WorkArea;
            var width = Math.Min(820,
                Math.Min(Math.Max(560, filterCount > 8 ? 820 : 640),
                    Math.Max(360, work.Width - 32)));
            var height = Math.Min(920,
                Math.Min(Math.Max(420, 300 + filterCount * 34),
                    Math.Max(360, work.Height - 32)));
            var dialog = new Window
            {
                Title = T("Reports.Options") + " - " + T(_def.TitleTextKey),
                Owner = this,
                Width = width,
                MinWidth = Math.Min(560, width),
                Height = height,
                MaxHeight = Math.Min(920, Math.Max(360, work.Height - 32)),
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                FlowDirection = FlowDirection,
                FontFamily = FontFamily,
                FontSize = FontSize,
                ShowInTaskbar = false,
                ResizeMode = ResizeMode.CanResizeWithGrip,
                Content = new ScrollViewer
                {
                    Content = body,
                    HorizontalScrollBarVisibility =
                        ScrollBarVisibility.Disabled,
                    VerticalScrollBarVisibility =
                        ScrollBarVisibility.Auto
                }
            };
            dialog.SetResourceReference(
                Window.BackgroundProperty, "DialogSurfaceBrush");
            dialog.SetResourceReference(
                Window.ForegroundProperty, "TextBrush");
            void Accept(bool previewAfter, bool printAfter)
            {
                if (ValidateStartOptions(out var errorKey) is { } bad)
                {
                    error.Text = T(errorKey);
                    error.Visibility = Visibility.Visible;
                    bad.Focus();
                    return;
                }
                _previewAfterRun = previewAfter;
                _printAfterRun = printAfter;
                dialog.DialogResult = true;
            }
            run.Click += (_, _) => Accept(false, false);
            preview.Click += (_, _) => Accept(true, false);
            print.Click += (_, _) => Accept(false, true);
            reset.Click += (_, _) =>
            {
                // Back to the definition's defaults; Cancel still
                // restores the pre-dialog values from the snapshot.
                BuildFilters();
                error.Visibility = Visibility.Collapsed;
            };
            _optionsAccept = () => Accept(false, false);
            _optionsDialogOpen = true;
            dialog.Loaded += (_, _) =>
                _filterControls.Values.FirstOrDefault()?.Focus();
            bool accepted;
            try
            {
                accepted = dialog.ShowDialog() == true;
            }
            finally
            {
                _optionsDialogOpen = false;
                _optionsAccept = null;
                body.Children.Remove(_filterHost);
                Grid.SetRow(_filterHost, 1);
                _root.Children.Add(_filterHost);
            }
            if (accepted)
            {
                _showTotals =
                    !_filterControls.TryGetValue("CmnShowTotals", out var totalsControl) ||
                    totalsControl is not CheckBox totalsCheck ||
                    totalsCheck.IsChecked == true;
                SaveStartOptions();
            }
            else
            {
                RestoreSnapshot(snapshot);
                _previewAfterRun = false;
                _printAfterRun = false;
            }
            return accepted;
        }
        catch (Exception exOptions)
        {
            _optionsDialogOpen = false;
            _optionsAccept = null;
            if (exOptions is not ShouTech.Domain.AppError)
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed,
                    exOptions, "RptBase.ShowReportOptions");
            ShowError("Report.LoadFailed", exOptions);
            return !firstRequest;
        }
    }

    /// <summary>Opens a search window empty (LoadOnOpen = false):
    /// definition, filter fields and table columns are built,
    /// but NO data query runs until the user requests one.</summary>
    private void InitializeEmpty()
    {
        try
        {
            _def ??= BuildDefinition();
            if (_filterControls.Count == 0)
                BuildFilters();
            _data = new RptData
            {
                Columns = _def.Columns,
                Rows = Array.Empty<IReadOnlyDictionary<string, object?>>()
            };
            ApplyColumnLayout();
            BindGrid();
            RenderTotals();
            BindAnalysis();
        }
        catch (Exception exEmpty)
        {
            if (exEmpty is not ShouTech.Domain.AppError)
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exEmpty, "RptBase.InitializeEmpty");
            ShowError("Report.LoadFailed", exEmpty);
        }
    }

    private CancellationTokenSource? _refreshCts;
    private int _refreshSeq;
    // Serializes off-thread loads per window: cancellation is
    // cooperative, so a superseded loader may still be running;
    // the next load waits (async, UI free) instead of racing it.
    private readonly SemaphoreSlim _loadGate = new(1, 1);

    public void Dispose()
    {
        _loadGate.Dispose();
        GC.SuppressFinalize(this);
    }
    private bool _analysisDirty;
    private bool _totalsQueued;

    private async Task RefreshAsync()
    {
        // A new refresh cancels the previous one: a slow query can
        // never land after a newer filter and overwrite it, and the
        // window never waits on a stale load (no freeze).
        _refreshCts?.Cancel();
        var cts = new CancellationTokenSource();
        _refreshCts = cts;
        var seq = ++_refreshSeq;
        var ct = cts.Token;
        ClearReportSort();
        _refresh.IsEnabled = false;
        // Preview/Print act on _data: while a refresh is in flight
        // they would print the stale (or half-replaced) dataset.
        _preview.IsEnabled = false;
        _print.IsEnabled = false;
        try
        {
            await PrepareFiltersAsync(cts.Token);
            // Definition/filter construction lives inside the try since
            // Step 6: filter choice loaders query the database
            // (RptQuery.WarehouseChoices), and a query failure there must
            // surface through this same path now that RptQuery throws
            // cataloged errors instead of returning empty sets (RC-5).
            _def ??= BuildDefinition();
            if (_filterControls.Count == 0)
                BuildFilters();
            else if (_filterControls.Count > 0 && HasChoiceFilters())
            {
                // Refresh re-queries everything (owner rule
                // 2026-12-17): filter choices are rebuilt from the
                // database too, so masters another user just added
                // appear, with the current filter values preserved.
                // Text/date-only filter bars have no choices to
                // refresh; rebuilding them would only destroy the
                // focused search field on every Enter.
                var values = _filterControls.ToDictionary(
                    entry => entry.Key,
                    entry => CaptureFilterValue(entry.Value),
                    StringComparer.Ordinal);
                BuildFilters();
                foreach (var (key, value) in values)
                {
                    if (_filterControls.TryGetValue(key, out var control))
                        RestoreFilterValue(control, value);
                }
            }

            // Always a fresh database query, never the cached rows:
            // operations another user posted since the last load
            // appear on Refresh. Off-thread windows run the whole
            // query+map on a worker so the UI never blocks.
            var filters = CollectFilters();
            if (filters.GetString("CmnShowTotals") is { } showTotals)
                _showTotals = showTotals == "1";
            var loadStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            if (LoadOffUiThread)
            {
                await _loadGate.WaitAsync(cts.Token);
                try
                {
                    // Filters run inside the worker too: scanning
                    // 28,000 rows must never block the UI thread.
                    _data = await Task.Run(async () =>
                        ApplyCommonFilters(
                            await LoadDataAsync(filters, cts.Token),
                            filters), cts.Token);
                }
                finally
                {
                    _loadGate.Release();
                }
            }
            else
            {
                _data = ApplyCommonFilters(
                    await LoadDataAsync(filters, cts.Token), filters);
            }
            var loadMs = System.Diagnostics.Stopwatch
                .GetElapsedTime(loadStarted).TotalMilliseconds;
            if (loadMs >= 50)
                AppHost.Logging?.LogLifecycle("ReportLoadTiming",
                    $"{GetType().Name} {_data.Rows.Count} rows {loadMs:0}ms");
            if (seq != _refreshSeq)
                return; // superseded while loading
            LoadAuditMarks();
            ApplyColumnLayout();
            BindGrid();
            DataGridTableBehavior.RefreshRowNumbers(_grid);
            RenderTotals();
            BindAnalysis();
            OnDataLoaded(_data);
        }
        catch (OperationCanceledException) when (seq != _refreshSeq)
        {
            // Superseded by a newer refresh; not an error.
        }
        catch (Exception exL366)
        {
            if (seq != _refreshSeq)
                return;
            // A cataloged AppError was already reported centrally by its
            // source (e.g. RptQuery reports DB-1005); report only the
            // failures that arrive unreported, so one failure = one log.
            if (exL366 is not ShouTech.Domain.AppError)
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL366, "RptBase.RefreshAsync");
            ShowError("Report.LoadFailed", exL366);
        }
        finally
        {
            if (seq == _refreshSeq)
            {
                _refresh.IsEnabled = true;
                _preview.IsEnabled = true;
                _print.IsEnabled = true;
            }
        }
    }

    private bool HasChoiceFilters()
        => _def!.Filters.Any(flt => flt.Kind is
            RptFltKind.Choice or RptFltKind.Warehouse or
            RptFltKind.ItemGroup or RptFltKind.ItemClass or
            RptFltKind.Customer or RptFltKind.Supplier or
            RptFltKind.Rep or RptFltKind.CostCenter or
            RptFltKind.Currency);

    /// <summary>Feeds the Analysis tab the same filtered rows the
    /// grid shows, with the visible columns as its fields.</summary>
    private void BindAnalysis()
    {
        _analysisTab.Visibility = !HideAnalysisTab && AppHost.Permissions.Has(
            PermCat.Reporting.AnalysisView)
            ? Visibility.Visible : Visibility.Collapsed;
        // Defer the pivot/chart/slicer computation over all rows
        // until the Analysis tab is actually opened (Man
        // 2026-12-31); refreshes only mark it dirty.
        _analysisDirty = true;
        if (ReferenceEquals(_tabs.SelectedItem, _analysisTab))
            BindAnalysisNow();
    }

    private void BindAnalysisNow()
    {
        _analysisDirty = false;
        // A hidden analysis tab must not still recompute its
        // pivot/chart/slicers over every row on the UI thread —
        // on a large result that alone froze the window
        // (owner 2026-12-18, item search).
        if (HideAnalysisTab || _data is null || _def is null)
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
                CoCcy.Code(), this),
            fields, _data.Rows);
    }

    /// <summary>Applies the saved per-user column layout (visibility, order, width).</summary>
    private void ApplyColumnLayout()
    {
        var saved = WinPref.LoadReportColumns(ColumnScope());
        var byKey = _def!.Columns.ToDictionary(c => c.Key, StringComparer.Ordinal);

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
            var textCol = new DataGridTextColumn
            {
                Header = T(col.HeaderTextKey),
                Binding = new Binding($"[{col.Key}]"),
                Width = col.Width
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

        var selectedIndex = _grid.SelectedIndex;
        _grid.ItemsSource = _data?.Rows;
        ApplyHeaderFilterPredicate();
        ClearSortGlyphs();
        // Keep the highlighted row across refresh; land on the first
        // row when there is none, so the selected-row colour always
        // shows where the user is.
        if (selectedIndex >= 0 && selectedIndex < _grid.Items.Count)
        {
            _grid.SelectedIndex = selectedIndex;
            _grid.ScrollIntoView(_grid.Items[selectedIndex]);
        }
        else if (_grid.Items.Count > 0)
        {
            _grid.SelectedIndex = 0;
            _grid.ScrollIntoView(_grid.Items[0]);
        }
        UpdateStatus();
    }

    // ---- Header filtering (owner 2026-12-18) ----------------------
    // Clicking a header sorts (native); its filter button opens an
    // Excel/Dynamics-style popup: search box, distinct values with
    // check boxes, sort asc/desc, apply/clear. Distinct values are
    // computed off the UI thread and the list is capped, so opening
    // a filter on a huge table never freezes the window.
    private readonly Dictionary<string, HashSet<string>> _headerFilters =
        new(StringComparer.Ordinal);

    private DockPanel BuildHeaderContent(RptCol col)
    {
        var panel = new DockPanel { LastChildFill = true };
        var active = _headerFilters.ContainsKey(col.Key);
        var button = new Button
        {
            Content = active ? "▼" : "▾",
            Padding = new Thickness(2, 0, 2, 0),
            Margin = new Thickness(2, 0, 0, 0),
            ToolTip = T("Reports.HeaderFilter.Title"),
            Focusable = false
        };
        button.SetResourceReference(StyleProperty, "VisuButtonStyle");
        if (active)
            button.SetResourceReference(ForegroundProperty, "AccentBrush");
        AutomationProperties.SetName(button,
            $"{T(col.HeaderTextKey)} — {T("Reports.HeaderFilter.Title")}");
        button.Click += (_, e) =>
        {
            e.Handled = true; // filter, not sort
            OpenHeaderFilter(col, button);
        };
        DockPanel.SetDock(button, Dock.Right);
        panel.Children.Add(button);
        panel.Children.Add(new TextBlock
        {
            Text = T(col.HeaderTextKey),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        return panel;
    }

    private void ApplyHeaderFilterPredicate()
    {
        if (_grid.ItemsSource is null)
            return;
        var view = CollectionViewSource.GetDefaultView(_grid.ItemsSource);
        if (view is null)
            return;
        // Header filters and the audit filter compose: a row must
        // pass both, neither replaces the other.
        view.Filter = _headerFilters.Count == 0 &&
                      _auditFilter == AuditFilterMode.All
            ? null
            : item => item is IReadOnlyDictionary<string, object?> row &&
                      _headerFilters.All(filter =>
                          _def!.Columns.FirstOrDefault(c => c.Key == filter.Key) is { } col &&
                          filter.Value.Contains(RptRend.FormatCell(
                              row.GetValueOrDefault(filter.Key), col))) &&
                      (_auditFilter == AuditFilterMode.All ||
                       (AuditMarkOf(row) is not null) ==
                           (_auditFilter == AuditFilterMode.Audited));
    }

    private void ClearHeaderFilters()
    {
        _headerFilters.Clear();
        BindGrid();
        RenderTotals();
        UpdateStatus();
    }

    private async void OpenHeaderFilter(RptCol col, Button anchor)
    {
        try
        {
            var rows = _data?.Rows ?? Array.Empty<IReadOnlyDictionary<string, object?>>();
            // Distinct values off the UI thread; formatting is pure.
            var values = await Task.Run(() => rows
                .Select(row => RptRend.FormatCell(row.GetValueOrDefault(col.Key), col))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(value => value, StringComparer.CurrentCultureIgnoreCase)
                .ToList());
            var selected = _headerFilters.TryGetValue(col.Key, out var current)
                ? new HashSet<string>(current, StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(values, StringComparer.OrdinalIgnoreCase);

            var search = new TextBox { Margin = new Thickness(0, 0, 0, 4) };
            ApplyFieldStyle(search);
            var list = new ListBox
            {
                MaxHeight = 260,
                MinWidth = 220,
                SelectionMode = SelectionMode.Single
            };
            void FillList()
            {
                list.Items.Clear();
                var needle = search.Text.Trim();
                var shown = 0;
                foreach (var value in values)
                {
                    if (needle.Length > 0 &&
                        !value.Contains(needle, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (++shown > 300)
                        break; // capped; search narrows further
                    var check = new CheckBox
                    {
                        Content = value.Length == 0 ? T("Reports.HeaderFilter.Blank") : value,
                        IsChecked = selected.Contains(value),
                        Tag = value
                    };
                    check.Checked += (_, _) => selected.Add(value);
                    check.Unchecked += (_, _) => selected.Remove(value);
                    list.Items.Add(check);
                }
            }
            search.TextChanged += (_, _) => FillList();
            FillList();

            var popup = new Popup
            {
                PlacementTarget = anchor,
                Placement = PlacementMode.Bottom,
                StaysOpen = false,
                AllowsTransparency = true
            };
            Button PopupButton(string key, Action action)
            {
                var b = new Button
                {
                    Content = T(key),
                    Margin = new Thickness(0, 0, 4, 0),
                    MinWidth = ShouTech.App.Services.VisuId.ButtonMinWidth
                };
                b.SetResourceReference(StyleProperty, "VisuButtonStyle");
                b.Click += (_, _) => { action(); popup.IsOpen = false; };
                return b;
            }
            var buttons = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            buttons.Children.Add(PopupButton("Common.OK", () =>
            {
                if (selected.Count >= values.Count)
                    _headerFilters.Remove(col.Key);
                else
                    _headerFilters[col.Key] = selected;
                BindGrid();
                RenderTotals();
                UpdateStatus();
            }));
            buttons.Children.Add(PopupButton("Common.Clear", () =>
            {
                _headerFilters.Remove(col.Key);
                BindGrid();
                RenderTotals();
                UpdateStatus();
            }));
            buttons.Children.Add(PopupButton("Reports.HeaderFilter.SortAsc",
                () => SortByColumn(col.Key, ListSortDirection.Ascending)));
            buttons.Children.Add(PopupButton("Reports.HeaderFilter.SortDesc",
                () => SortByColumn(col.Key, ListSortDirection.Descending)));

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = $"{T(col.HeaderTextKey)} — {T("Reports.HeaderFilter.Title")}",
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 4)
            });
            stack.Children.Add(search);
            stack.Children.Add(list);
            stack.Children.Add(buttons);
            var border = new Border
            {
                Child = stack,
                Padding = new Thickness(8),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1)
            };
            border.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
            border.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            popup.Child = border;
            popup.IsOpen = true;
            search.Focus();
        }
        catch (Exception exFilter)
        {
            AppHost.Errors.Report(
                ErrorCodes.WindowOperationFailed, exFilter, "RptBase.OpenHeaderFilter");
            ShowError("Report.LoadFailed", exFilter);
        }
    }

    private void OnReportGridSorting(object? sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        var key = (e.Column as DataGridTextColumn)?.Binding is Binding binding
            ? binding.Path.Path.Trim('[', ']')
            : e.Column.SortMemberPath;
        if (string.IsNullOrWhiteSpace(key))
            return;

        var current = _grid.Items.SortDescriptions.FirstOrDefault();
        var direction = string.Equals(current.PropertyName, key, StringComparison.Ordinal)
            && current.Direction == ListSortDirection.Ascending
                ? ListSortDirection.Descending
                : ListSortDirection.Ascending;
        _grid.Items.SortDescriptions.Clear();
        _grid.Items.SortDescriptions.Add(new SortDescription(key, direction));
        ClearSortGlyphs();
    }

    private void ClearSortGlyphs()
    {
        foreach (var column in _grid.Columns)
            column.SortDirection = null;
    }

    private void ClearReportSort()
    {
        if (_grid.Items.SortDescriptions.Count > 0)
            _grid.Items.SortDescriptions.Clear();
        ClearSortGlyphs();
    }

    private void SortByColumn(string key, ListSortDirection direction)
    {
        _grid.Items.SortDescriptions.Clear();
        _grid.Items.SortDescriptions.Add(new SortDescription(key, direction));
        foreach (var column in _grid.Columns.OfType<DataGridTextColumn>())
            column.SortDirection =
                (column.Binding as Binding)?.Path.Path == $"[{key}]" ? direction : null;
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

    // Coalesced: grid CollectionChanged can fire many times per
    // refresh; one queued Background pass re-totals the shown
    // rows instead of a full scan per change (Man 2026-12-31).
    private void RenderTotals()
    {
        if (_totalsQueued)
            return;
        _totalsQueued = true;
        Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Background,
            new Action(() =>
            {
                _totalsQueued = false;
                RenderTotalsNow();
            }));
    }

    private void RenderTotalsNow()
    {
        if (_data == null)
        {
            _totalsBar.Visibility = Visibility.Collapsed;
            return;
        }

        var parts = new List<string>();
        if (_headerFilters.Count > 0 || _auditFilter != AuditFilterMode.All)
        {
            // Filtered table: totals follow the visible rows,
            // never the full loaded set under a filtered table.
            var visible = _grid.Items.Cast<object>()
                .OfType<IReadOnlyDictionary<string, object?>>().ToList();
            foreach (var col in _orderedAll)
            {
                if (!_visibility.GetValueOrDefault(col.Key) ||
                    !IsSummableColumn(col) ||
                    _data.Totals?.ContainsKey(col.Key) != true)
                    continue;
                var sum = visible.Sum(row =>
                    row.TryGetValue(col.Key, out var v) && v is not null
                        ? Convert.ToDecimal(v, CultureInfo.InvariantCulture)
                        : 0m);
                parts.Add($"{T(col.HeaderTextKey)}: {RptRend.FormatCell(sum, col)}");
            }
            if (parts.Count > 0)
                parts.Insert(0, T("Reports.Totals"));
        }
        else if (_data.Totals != null && _data.Totals.Count > 0)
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
            // No totals supplied by the report: compute them from the
            // rows the grid currently shows (central Ctrl+F search may
            // have filtered them) for numeric columns only.
            // Non-numeric or heterogeneous values are skipped
            // cell-by-cell, never guessed.
            var visibleRows = _grid.Items.Cast<object>()
                .OfType<System.Collections.Generic.IReadOnlyDictionary<string, object?>>()
                .ToList();
            var sourceRows = visibleRows.Count > 0 || _grid.Items.Count == 0
                ? visibleRows
                : _data.Rows.Cast<System.Collections.Generic.IReadOnlyDictionary<string, object?>>().ToList();
            foreach (var col in _orderedAll)
            {
                if (!_visibility.GetValueOrDefault(col.Key) || !IsSummableColumn(col))
                    continue;
                decimal sum = 0;
                var any = false;
                foreach (var row in sourceRows)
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
        _totalsBar.Visibility = _showTotals && parts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateStatus()
    {
        var count = _headerFilters.Count > 0 ||
                    _auditFilter != AuditFilterMode.All
            ? _grid.Items.Count
            : _data?.Rows.Count ?? 0;
        var format = LocalizedFormats.GetOrAdd(T("Report.StatusLine"), CompositeFormat.Parse);
        _status.Text = string.Format(
            CultureInfo.CurrentCulture,
            format,
            count, CurrentCompanyDisplay, CurrentUserDisplay);
        // Audited counter over the shown rows that carry a source
        // identity; reports with none show no counter.
        var shownIdentities = ShownRows()
            .Where(row => RptAudit.IdentityOf(row) is not null)
            .ToList();
        if (shownIdentities.Count > 0)
        {
            var audited = shownIdentities.Count(
                row => AuditMarkOf(row) is not null);
            _status.Text += "  ·  " + string.Format(
                CultureInfo.InvariantCulture,
                LocalizedFormats.GetOrAdd(
                    T("Reports.AuditCounter"), CompositeFormat.Parse),
                audited, shownIdentities.Count);
        }
        if (_auditLoadFailed)
            _status.Text += $"  ·  {T("Reports.AuditFailed")}";
        if (!string.IsNullOrWhiteSpace(_data?.StatusNote))
            _status.Text += $"  ·  {_data.StatusNote}";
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

    private void OnExportClick(object sender, RoutedEventArgs e)
    {
        if (_data == null || _data.Rows.Count == 0)
        {
            ShowInfo("Report.NoData");
            return;
        }

        var menu = new ContextMenu { FlowDirection = FlowDirection };
        menu.Items.Add(MenuItem("Export.Excel", (_, _) => XptServ.ExportExcel(this, BuildExportModel())));
        menu.Items.Add(MenuItem("Export.Pdf", (_, _) => XptServ.ExportPdf(this, BuildExportModel())));
        menu.Items.Add(MenuItem("Export.Word", (_, _) => XptServ.ExportWord(this, BuildExportModel())));
        menu.Items.Add(MenuItem("Export.Csv", (_, _) => XptServ.ExportCsv(this, BuildExportModel())));
        menu.Items.Add(MenuItem("Export.Txt", (_, _) => XptServ.ExportTxt(this, BuildExportModel())));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuItem("Export.DataEncrypted", (_, _) => XptServ.ExportEncrypted(this, BuildExportModel())));
        menu.PlacementTarget = _grid;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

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
        // Print/export what the user sees: filtered rows when a
        // header or audit filter is active.
        IReadOnlyList<IReadOnlyDictionary<string, object?>> rows =
            _headerFilters.Count > 0 || _auditFilter != AuditFilterMode.All
                ? ShownRows()
                : _data!.Rows;
        // Small check mark in print/export (no highlight), only
        // when at least one shown row is audited and the user has
        // not hidden it from the right-mouse menu. Values go into
        // copies; the loaded rows are never mutated.
        if (_auditShowInPrint &&
            rows.Any(row => AuditMarkOf(row) is not null))
        {
            visibleCols = visibleCols
                .Append(new RptCol
                {
                    Key = "__RowAudit",
                    HeaderTextKey = "Reports.AuditColumn",
                    Type = RptColType.Text,
                    Width = 180
                })
                .ToList();
            rows = rows.Select(row =>
            {
                var copy = new Dictionary<string, object?>(
                    row, StringComparer.Ordinal);
                copy["__RowAudit"] = AuditMarkOf(row) is { } mark
                    ? $"\u2713 {AuditedByText(mark)}"
                    : string.Empty;
                return (IReadOnlyDictionary<string, object?>)copy;
            }).ToList();
        }

        return new XptServ.ExportModel
        {
            ReportKey = _def!.ReportKey,
            Title = T(_def.TitleTextKey),
            CompanyName = CurrentCompanyDisplay,
            GeneratedBy = CurrentUserDisplay,
            FilterSummary = FilterSummary(),
            Columns = visibleCols,
            Rows = rows,
            Totals = _data!.Totals,
            Rtl = FlowDirection == FlowDirection.RightToLeft,
            Translate = T
        };
    }

    private string FilterSummary()
    {
        if (_def == null)
            return string.Empty;

        var parts = new List<string>();
        foreach (var flt in EffectiveFilters())
        {
            if (!_filterControls.TryGetValue(flt.Key, out var control))
                continue;

            string? value = control switch
            {
                DatePicker dp when dp.SelectedDate.HasValue => dp.SelectedDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ComboBox cb => (cb.SelectedItem as ComboBoxItem)?.Content?.ToString(),
                TextBox tb when !string.IsNullOrWhiteSpace(tb.Text) => tb.Text.Trim(),
                CheckBox check when check.IsChecked != true => "0",
                _ => null
            };
            if (!string.IsNullOrEmpty(value))
                parts.Add($"{T(flt.LabelTextKey)}: {value}");
        }
        return string.Join("   ·   ", parts);
    }

    private static StackPanel RefreshButtonContent()
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(new TextBlock
        {
            Text = "\uE72C",
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        panel.Children.Add(new TextBlock
        {
            Text = T("Common.Refresh"),
            VerticalAlignment = VerticalAlignment.Center
        });
        return panel;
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
        var target = PrnTgts.ForPosReportKey(_def!.ReportKey)
                     ?? PrnTgts.ForReport(_def.ReportKey);
        ShowPrintDesignMenu(_print, target,
            setup => XptServ.Print(this, BuildExportModel(), setup));
    }


    // ------------------------------------------------------------------
    // Localization
    // ------------------------------------------------------------------

    protected override void ApplyLocalizedText()
    {
        _def ??= BuildDefinition();
        Title = $"{T(_def.TitleTextKey)} - {CurrentCompanyDisplay}";
        _title.Text = T(_def.TitleTextKey);
        _refresh.Content = RefreshButtonContent();
        AutomationProperties.SetName(_refresh, T("Common.Refresh"));
        _preview.Content = T("Common.Preview");
        _columns.Content = T("Common.Columns");
        _export.Content = T("Common.Export");
        _print.Content = T("Common.Print");
        _search.Content = T("Common.Search");
        _close.Content = T("Common.Close");
        foreach (var (extra, labelKey) in _extraButtons)
            extra.Content = T(labelKey);
        _reportTab.Header = T("Analysis.ReportTab");
        _analysisTab.Header = T("Analysis.Title");
        _analysis.RefreshLocalization();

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

    /// <summary>Value of a searchable filter combo: the picked
    /// item's tag, else an item whose display/tag matches the typed
    /// text, else the typed text itself (a unit name typed by hand
    /// still filters), empty text = all.</summary>
    private static string? ComboValue(ComboBox combo)
    {
        if (combo.SelectedItem is ComboBoxItem picked &&
            string.Equals(picked.Content?.ToString(), combo.Text, StringComparison.Ordinal))
            return picked.Tag as string;
        var text = combo.Text?.Trim();
        if (string.IsNullOrEmpty(text))
            return string.Empty;
        var match = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(item =>
            string.Equals(item.Content?.ToString(), text, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(item.Tag as string, text, StringComparison.OrdinalIgnoreCase));
        return match?.Tag as string ?? text;
    }

    private static object? CaptureFilterValue(Control control)
        => control switch
        {
            DatePicker picker => picker.SelectedDate,
            ComboBox combo => ComboValue(combo),
            TextBox text => (text.Text, text.Tag),
            CheckBox check => check.IsChecked == true,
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
                var item = combo.Items
                    .OfType<ComboBoxItem>()
                    .FirstOrDefault(i => string.Equals(i.Tag as string, selected, StringComparison.Ordinal));
                combo.SelectedItem = item;
                combo.Text = item?.Content?.ToString() ?? selected;
                break;
            case (TextBox text, ValueTuple<string, object?> state):
                text.Text = state.Item1;
                text.Tag = state.Item2;
                break;
            case (CheckBox check, bool isChecked):
                check.IsChecked = isChecked;
                break;
        }
    }

    protected override void OnLanguageChanged()
    {
        // Keep the family tint: resolve through the window resource
        // BaseWin overrides with ScheduleTintName, never a local zebra.
        _grid.SetResourceReference(
            DataGrid.AlternatingRowBackgroundProperty, "TableAlternateRowBrush");
    }
}
