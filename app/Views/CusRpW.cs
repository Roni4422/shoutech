using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;
using Npgsql;
using ShouTech.App.Configuration;
using ShouTech.App.Reporting;
using ShouTech.App.Services;
using ShouTech.App.Views.Modules;
using ShouTech.Domain;

namespace ShouTech.App.Views;

/// <summary>
/// Custom Reports window over the existing ReportRepo / ReportDefinition
/// store (CustomReportDefinitions). Superiority phase 2026-12-09
/// (Sahli report flexibility + Al-Ameen calculated fields, reviewed
/// in docs/SUPERIORITY_2026-12-09.md): this window now HOSTS the
/// ReportGridVw designer surface over ReportDesignerVM — add/remove/
/// reorder columns, titles, widths, visibility and Excel-style
/// formula columns evaluated per cell at render — instead of the old
/// read-only seeded-columns text. Definitions list per base report
/// key, run against the RptQuery sources below, and save via
/// ReportRepo.SaveReportAsync (SQLite + PostgreSQL). A definition
/// whose data source is not an RptQuery source reports that honestly
/// instead of rendering fake rows.
/// </summary>
public sealed class CustomReportsWin : BaseWin
{
    protected override string? ScheduleTintName => "Violet";
    private static readonly string[] DataSources = RptRun.SourceKeys;

    // CA1863: cache CompositeFormat instances for repeatedly used format strings.
    private static readonly ConcurrentDictionary<string, CompositeFormat> CompositeFormats =
        new(StringComparer.Ordinal);

    private readonly List<ReportDefinition> _definitions = new();
    private readonly List<(TextBlock Label, string Key)> _labels = new();
    private readonly List<(DataGridColumn Column, string Key)> _headers = new();

    private readonly ComboBox _reportKey = new();
    private readonly DataGrid _listGrid = new();
    private readonly TextBox _name = new();
    private readonly TextBox _key = new();
    private readonly ComboBox _dataSource = new();
    private readonly ComboBox _visibility = new();
    private readonly ComboBox _pageSize = new();
    private readonly CheckBox _landscape = new();
    private readonly TextBox _marginMm = new();
    private readonly TextBox _pageWidthMm = new();
    private readonly TextBox _pageHeightMm = new();
    private readonly TextBox _labelColumns = new();
    private readonly TextBox _labelGapMm = new();
    private readonly TextBox _titleSize = new();
    private readonly TextBox _headerBack = new();
    private readonly TextBox _headerText = new();
    private readonly TextBox _banding = new();
    private readonly TextBox _bodySize = new();
    private readonly CheckBox _gridLines = new();
    private readonly CheckBox _companyAddress = new();
    private readonly TextBox _totalsFormulas = new();
    private readonly ReportGridVw _designerView = new();
    private readonly TabControl _tabs = new();
    private readonly TabItem _designerTab = new();
    private readonly TabItem _analysisTab = new();
    private readonly RptAnV _analysis = new();
    private readonly TextBlock _statusBar = new();
    private readonly Button _runButton = new();
    private readonly Button _newButton = new();
    private readonly Button _editButton = new();
    private readonly Button _saveButton = new();
    private readonly Button _refreshButton = new();
    private readonly Button _printButton = new();
    private readonly Button _previewButton = new();
    private readonly Button _deleteButton = new();
    private readonly Button _exportButton = new();
    private readonly DatePicker _dateFrom = new()
        { SelectedDate = new DateTime(DateTime.Today.Year, 1, 1) };
    private readonly DatePicker _dateTo = new() { SelectedDate = DateTime.Today };
    private readonly TextBox _groupBy = new();
    private readonly TextBox _filters = new();
    private readonly Button _exportDesignButton = new();
    private readonly Button _importDesignButton = new();
    private readonly Button _closeButton = new();

    private static readonly string[] AndSeparator = { " AND " };
    private ReportDefinition? _editing;
    private ReportDesignerVM? _vm;
    private bool _bindingDesigner;
    private ReportDefinition? _lastRunDef;
    private IReadOnlyList<ReportRow>? _lastRunRows;
    private Dictionary<string, object?>? _lastRunTotals;

    public CustomReportsWin()
    {
        Width = 1180;
        Height = 720;
        MinWidth = 660;
        MinHeight = 360;
        BuildUi();
        Loaded += OnLoaded;
    }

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

    private static int UserId => int.TryParse(AppState.CurrentUser?.Id, out var id) ? id : 0;

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.Has(PermCat.Reporting.CustomView))
        {
            MessageBox.Show(this, T("CustomReports.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
            return;
        }
        _dataSource.SelectionChanged += async (_, _) =>
        {
            if (_bindingDesigner || _editing is null || _editing.ReportDefID is not null)
                return;
            _editing.Columns.Clear();
            await BindDesignerAsync(_editing, editMode: true);
        };
        _dataSource.ItemsSource = DataSources;
        _dataSource.SelectedIndex = 0;
        _visibility.ItemsSource = Enum.GetNames<ReportVisibility>();
        _visibility.SelectedItem = ReportVisibility.Private.ToString();
        _pageSize.ItemsSource = new[] { "A4", "A5", "A3", "Letter", "Legal", "Thermal58", "Thermal80", "LabelRoll", "Custom" };
        _pageSize.SelectedItem = "A4";
        LoadStyleIntoForm(new ReportDefinition());
        await LoadKeysAsync();
        await RefreshAsync();
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12) };
        root.Children.Add(F2Ui.StatusBar(_statusBar));

        F2Ui.StyleButton(_runButton, "CustomReports.Run");
        F2Ui.StyleButton(_newButton, "Common.New");
        F2Ui.StyleButton(_editButton, "CustomReports.Edit");
        F2Ui.StyleButton(_saveButton, "Common.Save");
        F2Ui.StyleButton(_refreshButton, "Common.Refresh");
        F2Ui.StyleButton(_printButton, "Common.Print");
        F2Ui.StyleButton(_previewButton, "Common.Preview");
        F2Ui.StyleButton(_deleteButton, "Common.Delete");
        F2Ui.StyleButton(_exportButton, "Common.Export");
        F2Ui.StyleButton(_exportDesignButton, "CustomReports.ExportDesign");
        F2Ui.StyleButton(_importDesignButton, "CustomReports.ImportDesign");
        F2Ui.StyleButton(_closeButton, "Common.Close");
        _runButton.Click += async (_, _) => await RunAsync();
        _newButton.Click += async (_, _) => await NewDefinitionAsync();
        _editButton.Click += async (_, _) => await EditAsync();
        _saveButton.Click += async (_, _) => await SaveAsync();
        _refreshButton.Click += async (_, _) => await RefreshAsync();
        _printButton.Click += async (_, _) => await PrintRunAsync();
        _previewButton.Click += async (_, _) => await PreviewRunAsync();
        _deleteButton.Click += async (_, _) => await DeleteAsync();
        _exportButton.Click += (_, _) => ShowExportMenu();
        _exportDesignButton.Click += async (_, _) => await ExportDesignAsync();
        _importDesignButton.Click += async (_, _) => await ImportDesignAsync();
        _closeButton.Click += (_, _) => Close();
        root.Children.Add(F2Ui.BottomBar(_runButton, _newButton, _editButton, _deleteButton,
            _previewButton, _saveButton, _refreshButton,
            _printButton, _exportButton, _exportDesignButton, _importDesignButton, _closeButton));

        var content = new Grid();
        // Step 12 screen-fit: the run-results row was a fixed 190 DIP
        // and the designer column a fixed 330 — at the 660x360 minimum
        // the designer form (taller than the remaining star row) clipped.
        // Star proportions now (1.4* / 1* rows, results MinHeight 80;
        // 2.5* / 1* designer column, MinWidth 240) + a scrollable
        // designer host below.
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.4, GridUnitType.Star) });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 80 });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2.5, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 240 });

        var listPanel = new DockPanel { Margin = new Thickness(0, 0, 12, 0) };
        var keyRow = F2Ui.CreateFormGrid(1);
        keyRow.Margin = new Thickness(0, 0, 0, 8);
        _reportKey.IsEditable = true;
        _reportKey.SelectionChanged += async (_, _) => await RefreshAsync();
        F2Ui.AddField(_labels, keyRow, 0, 0, "CustomReports.ReportKey", _reportKey);
        DockPanel.SetDock(keyRow, Dock.Top);
        listPanel.Children.Add(keyRow);

        F2Ui.ConfigureGrid(_listGrid);
        _listGrid.Columns.Add(F2Ui.TextCol(_headers, "CustomReports.Name", nameof(ReportDefinition.ReportName), 220));
        _listGrid.Columns.Add(F2Ui.TextCol(_headers, "CustomReports.ReportKey", nameof(ReportDefinition.ReportKey), 130));
        _listGrid.Columns.Add(F2Ui.TextCol(_headers, "CustomReports.DataSource", nameof(ReportDefinition.DataSourceKey), 140));
        _listGrid.Columns.Add(F2Ui.TextCol(_headers, "CustomReports.Visibility", nameof(ReportDefinition.Visibility), 100, center: true));
        _listGrid.Columns.Add(F2Ui.TextCol(_headers, "CustomReports.System", nameof(ReportDefinition.IsSystem), 70, center: true));
        listPanel.Children.Add(_listGrid);
        Grid.SetRow(listPanel, 0);
        Grid.SetColumn(listPanel, 0);
        content.Children.Add(listPanel);

        // Designer = a one-pair form grid: side labels, aligned edges
        // down the whole panel (Phenix rule).
        var designer = F2Ui.CreateFormGrid(1);
        F2Ui.AddField(_labels, designer, 0, 0, "CustomReports.Name", _name);
        F2Ui.AddField(_labels, designer, 1, 0, "CustomReports.ReportKey", _key);
        F2Ui.AddField(_labels, designer, 2, 0, "CustomReports.DataSource", _dataSource);
        F2Ui.AddField(_labels, designer, 3, 0, "CustomReports.Visibility", _visibility);
        // Columns are designed in the hosted ReportGridVw surface
        // below (add/remove/reorder/formula), not seeded text here.
        // B2 styling + page setup (migration 115 columns).
        F2Ui.AddField(_labels, designer, 4, 0, "CustomReports.PageSize", _pageSize);
        F2Ui.AddField(_labels, designer, 5, 0, "CustomReports.Landscape", _landscape);
        F2Ui.AddField(_labels, designer, 6, 0, "CustomReports.MarginMm", _marginMm);
        F2Ui.AddField(_labels, designer, 7, 0, "PrnDes.PageWidthMm", _pageWidthMm);
        F2Ui.AddField(_labels, designer, 8, 0, "PrnDes.PageHeightMm", _pageHeightMm);
        F2Ui.AddField(_labels, designer, 9, 0, "PrnDes.LabelColumns", _labelColumns);
        F2Ui.AddField(_labels, designer, 10, 0, "PrnDes.LabelGapMm", _labelGapMm);
        F2Ui.AddField(_labels, designer, 11, 0, "CustomReports.TitleFontSize", _titleSize);
        F2Ui.AddField(_labels, designer, 12, 0, "CustomReports.HeaderBackColor", _headerBack);
        F2Ui.AddField(_labels, designer, 13, 0, "CustomReports.HeaderTextColor", _headerText);
        F2Ui.AddField(_labels, designer, 14, 0, "CustomReports.BandingColor", _banding);
        F2Ui.AddField(_labels, designer, 15, 0, "CustomReports.BodyFontSize", _bodySize);
        F2Ui.AddField(_labels, designer, 16, 0, "CustomReports.GridLines", _gridLines);
        F2Ui.AddField(_labels, designer, 17, 0, "CustomReports.CompanyAddress", _companyAddress);
        _totalsFormulas.AcceptsReturn = true;
        _totalsFormulas.Height = 64;
        _totalsFormulas.TextWrapping = TextWrapping.Wrap;
        F2Ui.AddField(_labels, designer, 18, 0, "CustomReports.TotalsFormulas", _totalsFormulas);
        F2Ui.AddField(_labels, designer, 19, 0, "Reports.Filter.DateFrom", _dateFrom);
        F2Ui.AddField(_labels, designer, 20, 0, "Reports.Filter.DateTo", _dateTo);
        F2Ui.AddField(_labels, designer, 21, 0, "CustomReports.GroupBy", _groupBy);
        _filters.AcceptsReturn = true;
        _filters.Height = 48;
        _filters.TextWrapping = TextWrapping.Wrap;
        F2Ui.AddField(_labels, designer, 22, 0, "CustomReports.Filters", _filters);
        var designerScroll = new ScrollViewer { Content = designer, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetRow(designerScroll, 0);
        Grid.SetColumn(designerScroll, 1);
        content.Children.Add(designerScroll);

        // Designer surface and Analysis tab share the same designer
        // dataset; analysis is permission-gated like the viewer tab.
        _designerTab.Content = _designerView;
        _analysisTab.Content = _analysis;
        _tabs.Items.Add(_designerTab);
        _tabs.Items.Add(_analysisTab);
        _tabs.SetResourceReference(StyleProperty, "VisuTabControlStyle");
        Grid.SetRow(_tabs, 1);
        Grid.SetColumnSpan(_tabs, 2);
        content.Children.Add(_tabs);

        root.Children.Add(content);
        Content = root;
        ApplyLocalizedText();
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("CustomReports.Title");
        _designerTab.Header = T("CustomReports.Designer");
        _analysisTab.Header = T("Analysis.Title");
        _analysis.RefreshLocalization();
        F2Ui.ApplyTexts(_labels, _headers, new[]
        {
            _runButton, _newButton, _editButton, _deleteButton, _previewButton,
            _saveButton, _refreshButton,
            _printButton, _exportButton, _exportDesignButton, _importDesignButton, _closeButton
        }, T);
    }

    private string SelectedKey => (_reportKey.SelectedItem as string) ?? _reportKey.Text.Trim();

    private async Task LoadKeysAsync()
    {
        try
        {
            var keys = await QueryReportKeysAsync();
            _reportKey.ItemsSource = keys;
            if (keys.Count > 0)
                _reportKey.SelectedIndex = 0;
        }
        catch (Exception ex)
        {
            // Step 6 (report-layer swallow inventory): this catch used to
            // be silent, so a broken definitions store looked like "no
            // custom reports exist". The failure is now reported through
            // the central mechanism; the window still opens with an
            // empty key list, and listing then surfaces the problem.
            AppHost.Errors.Report(ErrorCodes.DatabaseQueryFailed, ex, "CustomReportsWin.LoadKeysAsync");
        }
    }

    private static async Task<IReadOnlyList<string>> QueryReportKeysAsync()
    {
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs))
            // Step 6: no connection string is a configuration failure,
            // not "no report keys" — surface it cataloged (DB-1004);
            // LoadKeysAsync reports it through the central mechanism.
            throw new AppError(ErrorCodes.DatabaseNotInitialized,
                "No database connection is configured for reports.");
        var isPg = DatabaseRuntime.IsPostgreSql();
        await using var connection = isPg
            ? (DbConnection)new ShouTech.Infrastructure.GuardedPgConnection(cs)
            : new SqliteConnection(cs);
        await connection.OpenAsync();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText =
            "SELECT DISTINCT ReportKey FROM CustomReportDefinitions WHERE IsDeleted = 0 ORDER BY ReportKey";
        var result = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            result.Add(reader.GetString(0));
        return result;
    }

    private async Task RefreshAsync()
    {
        try
        {
            // Refresh re-queries: definitions list AND the last
            // run's data, so another user's operations appear.
            if (_lastRunDef?.ReportDefID is int lastId)
            {
                var selected = _definitions.FirstOrDefault(d => d.ReportDefID == lastId);
                if (selected is not null)
                    _listGrid.SelectedItem = selected;
                await RunAsync();
            }
            _definitions.Clear();
            _listGrid.ItemsSource = null;
            var key = SelectedKey;
            if (!string.IsNullOrWhiteSpace(key))
            {
                var rows = await ReportRepo.ListReportsAsync(key, UserId);
                _definitions.AddRange(rows);
                _listGrid.ItemsSource = _definitions;
            }
            _statusBar.Text = $"{_definitions.Count} · {key}";
        }
        catch (Exception ex)
        {
            _statusBar.Text = ex.Message;
        }
    }

    private async Task NewDefinitionAsync()
    {
        try
        {
            _editing = new ReportDefinition
            {
                ReportKey = string.IsNullOrWhiteSpace(_key.Text) ? SelectedKey : _key.Text.Trim(),
                OwnerUserID = UserId,
                LanguageCode = "en",
                DataSourceKey = _dataSource.SelectedItem as string ?? DataSources[0]
            };
            _name.Text = string.Empty;
            _key.Text = _editing.ReportKey;
            _visibility.SelectedItem = ReportVisibility.Private.ToString();
            LoadStyleIntoForm(new ReportDefinition());
            await BindDesignerAsync(_editing, editMode: true);
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    /// <summary>Hosts the designer surface for a definition: seeds
    /// columns from the live source fields when the design has none,
    /// feeds real rows through the VM so formula columns compute per
    /// cell, and opens the column designer when editing.</summary>
    private async Task BindDesignerAsync(ReportDefinition def, bool editMode)
    {
        _bindingDesigner = true;
        try
        {
            def.DataSourceKey = _dataSource.SelectedItem as string ?? def.DataSourceKey;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var rows = await ExecuteSourceAsync(def.DataSourceKey, cts.Token);
            if (rows is null)
            {
                _statusBar.Text = FormatLocalized(
                    T("CustomReports.SourceNotRunnable"), def.DataSourceKey);
                rows = Array.Empty<IReadOnlyDictionary<string, object?>>();
            }
            if (def.Columns.Count == 0)
                SeedColumns(def, rows);
            var companyGuid = await ResolveCompanyGuidAsync();
            _vm = new ReportDesignerVM(def, companyGuid, UserId);
            _vm.SetData(rows.Select(r => new Dictionary<string, object?>(r)));
            _designerView.Bind(_vm);
            BindAnalysis(def, _vm.Rows);
            if (editMode && !_vm.IsEditMode)
                _vm.ToggleEditModeCommand.Execute(null);
        }
        finally
        {
            _bindingDesigner = false;
        }
    }

    /// <summary>Feeds the Analysis tab the designer dataset
    /// (visible designed columns, formula results included).</summary>
    private void BindAnalysis(
        ReportDefinition def,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> rows)
    {
        _analysisTab.Visibility = AppHost.Permissions.Has(
            PermCat.Reporting.AnalysisView)
            ? Visibility.Visible : Visibility.Collapsed;
        var fields = def.VisibleColumns.Select(c => new RptAnV.Field(
            c.FieldKey,
            string.IsNullOrWhiteSpace(c.CaptionAR) ? c.FieldKey : c.CaptionAR,
            c.DataFormat is ReportDataFormat.Money or ReportDataFormat.Qty
                or ReportDataFormat.Percent,
            c.DataFormat is ReportDataFormat.Date or ReportDataFormat.DateTime))
            .ToList();
        _analysis.Bind(
            new RptAnV.Context(
                string.IsNullOrWhiteSpace(def.ReportKey)
                    ? def.DataSourceKey : def.ReportKey,
                string.IsNullOrWhiteSpace(def.ReportName)
                    ? T("CustomReports.Title") : def.ReportName,
                CurrentCompanyDisplay, CurrentUserDisplay,
                UsrPref.Load().CurrencyCode, this),
            fields, rows);
    }

    private static void SeedColumns(
        ReportDefinition def,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> rows)
    {
        var fields = rows.Count > 0
            ? rows[0].Keys.ToList()
            : new List<string> { "Code", "Name" };
        var order = 0;
        foreach (var field in fields)
        {
            def.Columns.Add(new ReportColumnDef
            {
                FieldKey = field,
                CaptionEN = field,
                CaptionAR = field,
                DisplayOrder = order++,
                ColumnWidth = 140,
                IsVisible = true,
                DataFormat = ReportDataFormat.Text
            });
        }
    }

    /// <summary>Pushes a definition's B2 styling + page setup into
    /// the designer form (also used to reset the form to defaults).</summary>
    private void LoadStyleIntoForm(ReportDefinition def)
    {
        var setup = PageSetup.FromReportPageSize(def.PageSize, def.MarginMm, def.IsLandscape);
        _pageSize.SelectedItem = setup.PaperKey;
        _landscape.IsChecked = def.IsLandscape;
        _marginMm.Text = def.MarginMm.ToString(CultureInfo.InvariantCulture);
        _pageWidthMm.Text = setup.WidthMm.ToString(CultureInfo.InvariantCulture);
        _pageHeightMm.Text = setup.HeightMm.ToString(CultureInfo.InvariantCulture);
        _labelColumns.Text = setup.LabelColumns.ToString(CultureInfo.InvariantCulture);
        _labelGapMm.Text = setup.LabelGapMm.ToString(CultureInfo.InvariantCulture);
        _titleSize.Text = def.TitleFontSize.ToString(CultureInfo.InvariantCulture);
        _headerBack.Text = def.HeaderBackColor ?? string.Empty;
        _headerText.Text = def.HeaderTextColor ?? string.Empty;
        _banding.Text = def.BandingColor ?? string.Empty;
        _bodySize.Text = def.BodyFontSize.ToString(CultureInfo.InvariantCulture);
        _gridLines.IsChecked = def.ShowGridLines;
        _companyAddress.IsChecked = def.ShowCompanyAddress;
        _groupBy.Text = string.Join(", ", def.Groupings
            .OrderBy(g => g.GroupLevel)
            .Select(g => string.Equals(g.SortDirection, "DESC",
                StringComparison.OrdinalIgnoreCase) ? g.FieldKey + " DESC" : g.FieldKey));
        _filters.Text = string.Join(Environment.NewLine, def.Filters.Select(f =>
            f.Operator == "BETWEEN"
                ? $"{f.FilterKey} BETWEEN {f.ValueFrom} AND {f.ValueTo}"
                : $"{f.FilterKey} {f.Operator} {f.ValueFrom}"));
        _totalsFormulas.Text = string.Join(Environment.NewLine,
            def.Columns
                .Where(c => !string.IsNullOrWhiteSpace(c.TotalsFormula))
                .OrderBy(c => c.DisplayOrder)
                .Select(c => $"{c.FieldKey} = {c.TotalsFormula}"));
    }

    /// <summary>Reads the B2 styling + page setup back from the form
    /// into the definition, including the totals-formula editor (one
    /// "FieldKey = expression" per line; expressions are validated
    /// by ReportRepo at save).</summary>
    private void ApplyStyleFromForm(ReportDefinition def)
    {
        var setup = PageSetup.FromReportPageSize(
            _pageSize.SelectedItem as string ?? "A4", def.MarginMm, _landscape.IsChecked == true);
        if (double.TryParse(_pageWidthMm.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var pageWidth) && pageWidth > 0)
            setup.WidthMm = pageWidth;
        if (double.TryParse(_pageHeightMm.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var pageHeight) && pageHeight > 0)
            setup.HeightMm = pageHeight;
        if (int.TryParse(_labelColumns.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var labelColumns) && labelColumns > 0)
            setup.LabelColumns = labelColumns;
        if (double.TryParse(_labelGapMm.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var labelGap) && labelGap >= 0)
            setup.LabelGapMm = labelGap;
        if (setup.PaperKey is PageSetup.PaperA4 or PageSetup.PaperA5 or PageSetup.PaperA3 or
                PageSetup.PaperLetter or PageSetup.PaperLegal &&
            (Math.Abs(setup.WidthMm - PageSetup.ForPaper(setup.PaperKey).WidthMm) > 0.01 ||
             Math.Abs(setup.HeightMm - PageSetup.ForPaper(setup.PaperKey).HeightMm) > 0.01))
            setup.PaperKey = PageSetup.PaperCustom;
        def.PageSize = setup.ToReportPageSize();
        def.IsLandscape = _landscape.IsChecked == true;
        if (double.TryParse(_marginMm.Text.Trim(), NumberStyles.Number,
                CultureInfo.InvariantCulture, out var margin) && margin >= 0)
            def.MarginMm = margin;
        if (double.TryParse(_titleSize.Text.Trim(), NumberStyles.Number,
                CultureInfo.InvariantCulture, out var titleSize) && titleSize > 0)
            def.TitleFontSize = titleSize;
        if (double.TryParse(_bodySize.Text.Trim(), NumberStyles.Number,
                CultureInfo.InvariantCulture, out var bodySize) && bodySize > 0)
            def.BodyFontSize = bodySize;
        def.HeaderBackColor = NullIfBlank(_headerBack.Text);
        def.HeaderTextColor = NullIfBlank(_headerText.Text);
        def.BandingColor = NullIfBlank(_banding.Text);
        def.ShowGridLines = _gridLines.IsChecked == true;
        def.ShowCompanyAddress = _companyAddress.IsChecked == true;

        // Grouping spec: "FieldKey, OtherField DESC" in level
        // order; applied as sort keys + subtotal breaks at run.
        def.Groupings.Clear();
        var level = 0;
        foreach (var part in _groupBy.Text.Split(',',
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var bits = part.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            def.Groupings.Add(new ReportGroupingDef
            {
                FieldKey = bits[0],
                GroupLevel = level++,
                ShowSubTotals = true,
                SortDirection = bits.Length > 1 &&
                    string.Equals(bits[1], "DESC", StringComparison.OrdinalIgnoreCase)
                    ? "DESC" : "ASC"
            });
        }
        // Filter spec, one per line: "FieldKey OP value" with OP in
        // EQ NE GT GTE LT LTE CONTAINS, or "FieldKey BETWEEN a AND b".
        def.Filters.Clear();
        foreach (var rawLine in _filters.Text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
                continue;
            var bits = line.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
            if (bits.Length < 3)
                throw new InvalidOperationException(
                    FormatLocalized(T("CustomReports.FilterInvalid"), line));
            if (string.Equals(bits[1], "BETWEEN", StringComparison.OrdinalIgnoreCase))
            {
                var range = bits[2].Split(AndSeparator,
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (range.Length != 2)
                    throw new InvalidOperationException(
                        FormatLocalized(T("CustomReports.FilterInvalid"), line));
                def.Filters.Add(new ReportFilterDef
                {
                    FilterKey = bits[0], Operator = "BETWEEN",
                    ValueFrom = range[0], ValueTo = range[1]
                });
            }
            else
            {
                def.Filters.Add(new ReportFilterDef
                {
                    FilterKey = bits[0],
                    Operator = bits[1].ToUpperInvariant(),
                    ValueFrom = bits[2].Trim()
                });
            }
        }

        foreach (var col in def.Columns)
            col.TotalsFormula = null;
        foreach (var rawLine in _totalsFormulas.Text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
                continue;
            var eq = line.IndexOf('=');
            if (eq <= 0)
                throw new InvalidOperationException(
                    FormatLocalized(T("CustomReports.TotalsFormulaUnknownField"), line));
            var field = line[..eq].Trim();
            var col = def.Columns.FirstOrDefault(c =>
                string.Equals(c.FieldKey, field, StringComparison.OrdinalIgnoreCase));
            if (col is null)
                throw new InvalidOperationException(
                    FormatLocalized(T("CustomReports.TotalsFormulaUnknownField"), field));
            col.TotalsFormula = line[(eq + 1)..].Trim();
        }
    }

    private static string? NullIfBlank(string text)
        => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private async Task EditAsync()
    {
        try
        {
            if (!AppHost.Permissions.Has(PermCat.Reporting.DesignerView))
                throw new InvalidOperationException(T("CustomReports.PermissionDenied"));
            if (_listGrid.SelectedItem is not ReportDefinition selected || selected.ReportDefID is not int id)
                throw new InvalidOperationException(T("CustomReports.SelectFirst"));
            var loaded = await ReportRepo.LoadReportAsync(id, UserId);
            if (loaded is null)
                throw new InvalidOperationException(T("CustomReports.NotFound"));
            _editing = loaded;
            _name.Text = loaded.ReportName;
            _key.Text = loaded.ReportKey;
            _bindingDesigner = true;
            try { _dataSource.SelectedItem = loaded.DataSourceKey; }
            finally { _bindingDesigner = false; }
            _visibility.SelectedItem = loaded.Visibility.ToString();
            LoadStyleIntoForm(loaded);
            await BindDesignerAsync(loaded, editMode: true);
            _statusBar.Text = loaded.ReportName;
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private async Task SaveAsync()
    {
        try
        {
            if (!AppHost.Permissions.Has(PermCat.Reporting.CustomManage) &&
                !AppHost.Permissions.Has(PermCat.Reporting.DesignerManage))
                throw new InvalidOperationException(T("CustomReports.PermissionDenied"));
            var def = _editing ?? new ReportDefinition { OwnerUserID = UserId, LanguageCode = "en" };
            def.ReportName = _name.Text.Trim();
            def.ReportKey = _key.Text.Trim();
            def.DataSourceKey = _dataSource.SelectedItem as string ?? string.Empty;
            if (Enum.TryParse<ReportVisibility>(_visibility.SelectedItem as string, out var visibility))
                def.Visibility = visibility;
            if (string.IsNullOrWhiteSpace(def.ReportName) || string.IsNullOrWhiteSpace(def.ReportKey))
                throw new InvalidOperationException(T("CustomReports.NameAndKeyRequired"));

            if (def.Columns.Count == 0)
            {
                var rows = await ExecuteSourceAsync(def.DataSourceKey, CancellationToken.None)
                    ?? Array.Empty<IReadOnlyDictionary<string, object?>>();
                SeedColumns(def, rows);
            }

            ApplyStyleFromForm(def);

            // Designer validation (duplicate keys, empty/invalid
            // formulas, unknown/self field references) before the
            // transactional save; ReportRepo re-validates at write.
            var order = 0;
            foreach (var col in def.Columns.OrderBy(c => c.DisplayOrder))
                col.DisplayOrder = order++;
            var validator = _vm is not null && ReferenceEquals(_vm.Definition, def)
                ? _vm
                : new ReportDesignerVM(def, Guid.Empty, UserId);
            if (validator.ValidateDesign() is { } designError)
                throw new InvalidOperationException(designError);

            var companyGuid = await ResolveCompanyGuidAsync();
            var id = await ReportRepo.SaveReportAsync(def, companyGuid, UserId);
            def.ReportDefID = id;
            _editing = def;
            MessageBox.Show(this, T("CustomReports.Saved"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            await LoadKeysAsync();
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private async Task RunAsync()
    {
        try
        {
            if (_listGrid.SelectedItem is not ReportDefinition selected || selected.ReportDefID is not int id)
                throw new InvalidOperationException(T("CustomReports.SelectFirst"));
            var loaded = await ReportRepo.LoadReportAsync(id, UserId);
            if (loaded is null)
                throw new InvalidOperationException(T("CustomReports.NotFound"));
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var rows = await ExecuteSourceAsync(loaded.DataSourceKey, cts.Token);
            if (rows is null)
            {
                _statusBar.Text = FormatLocalized(
                    T("CustomReports.SourceNotRunnable"), loaded.DataSourceKey);
                return;
            }

            var companyGuid = await ResolveCompanyGuidAsync();
            _vm = new ReportDesignerVM(loaded, companyGuid, UserId);
            _vm.SetData(rows.Select(r => new Dictionary<string, object?>(r)));
            // Stored filters + grouping sort apply to the run
            // (they were persisted but never applied before).
            var applied = ReportRunApply.Apply(loaded, _vm.Rows);
            _vm.Rows.Clear();
            foreach (var row in applied)
                _vm.Rows.Add(row);

            // Totals = plain aggregates + cell-level totals formulas,
            // computed over the full result set. The export snapshot
            // excludes the display totals row appended afterwards.
            var totals = loaded.ShowTotalsRow ? _vm.ComputeTotals(_vm.Rows) : null;
            _lastRunDef = loaded;
            _lastRunRows = _vm.Rows.ToList();
            _lastRunTotals = totals;
            var rowCount = _vm.Rows.Count;
            // Group subtotal rows in the grid (export keeps the
            // plain rows + grand totals only).
            if (loaded.Groupings.Count > 0 && totals != null)
            {
                var groupKey = loaded.Groupings
                    .OrderBy(g => g.GroupLevel).First().FieldKey;
                var display = new List<ReportRow>();
                foreach (var group in _vm.Rows.GroupBy(r =>
                             r.TryGetValue(groupKey, out var v) ? v : null))
                {
                    display.AddRange(group);
                    var subtotal = _vm.ComputeTotals(group.ToList());
                    var subRow = new ReportRow();
                    foreach (var kv in subtotal)
                        subRow[kv.Key] = kv.Value;
                    subRow[groupKey] = group.Key;
                    display.Add(subRow);
                }
                _vm.Rows.Clear();
                foreach (var row in display)
                    _vm.Rows.Add(row);
            }
            if (totals != null)
            {
                var totalRow = new ReportRow();
                foreach (var kv in totals)
                    totalRow[kv.Key] = kv.Value;
                _vm.Rows.Add(totalRow);
            }
            _designerView.Bind(_vm);
            BindAnalysis(loaded, _lastRunRows ?? _vm.Rows);
            _statusBar.Text = $"{loaded.ReportName} \u00b7 {rowCount}";
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private async Task PrintRunAsync()
    {
        try
        {
            var model = await BuildExportModelAsync();
            if (model != null)
                ShowPrintDesignMenu(_printButton,
                    PrnTgts.ForReport(model.ReportKey),
                    setup => XptServ.Print(this, model, setup));
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private async Task PreviewRunAsync()
    {
        try
        {
            var model = await BuildExportModelAsync();
            if (model != null)
                XptServ.Preview(this, model);
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private async void ShowExportMenu()
    {
        try
        {
            var model = await BuildExportModelAsync();
            if (model == null)
                return;
            var menu = new ContextMenu { FlowDirection = FlowDirection };
            void Add(string key, Action<XptServ.ExportModel> action)
            {
                var item = new MenuItem { Header = T(key) };
                item.Click += (_, _) => action(model);
                menu.Items.Add(item);
            }
            Add("Export.Excel", m => XptServ.ExportExcel(this, m));
            Add("Export.Pdf", m => XptServ.ExportPdf(this, m));
            Add("Export.Word", m => XptServ.ExportWord(this, m));
            Add("Export.Csv", m => XptServ.ExportCsv(this, m));
            Add("Export.Txt", m => XptServ.ExportTxt(this, m));
            menu.PlacementTarget = _exportButton;
            menu.IsOpen = true;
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
            if (!AppHost.Permissions.Has(PermCat.Reporting.CustomManage) &&
                !AppHost.Permissions.Has(PermCat.Reporting.DesignerManage))
                throw new InvalidOperationException(T("CustomReports.PermissionDenied"));
            if (_listGrid.SelectedItem is not ReportDefinition selected ||
                selected.ReportDefID is not int id)
                throw new InvalidOperationException(T("CustomReports.SelectFirst"));
            if (MessageBox.Show(this, T("Common.ConfirmDelete"), Title,
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;
            await ReportRepo.DeleteReportAsync(id, UserId);
            if (_lastRunDef?.ReportDefID == id)
            {
                _lastRunDef = null;
                _lastRunRows = null;
                _lastRunTotals = null;
            }
            _statusBar.Text = T("CustomReports.Deleted");
            await LoadKeysAsync();
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    /// <summary>Builds the export/print model for the last run,
    /// carrying the design's style + totals through the real report
    /// path (XptServ → RptRend).</summary>
    private async Task<XptServ.ExportModel?> BuildExportModelAsync()
    {
        if (_lastRunDef is null || _lastRunRows is null)
        {
            _statusBar.Text = T("CustomReports.RunFirst");
            return null;
        }

        var def = _lastRunDef;
        var cols = def.VisibleColumns.Select(c => new RptCol
        {
            Key = c.FieldKey,
            HeaderTextKey = string.IsNullOrWhiteSpace(c.CaptionEN) ? c.FieldKey : c.CaptionEN!,
            Type = c.DataFormat switch
            {
                ReportDataFormat.Money => RptColType.Money,
                ReportDataFormat.Qty => RptColType.FractionalNumber,
                ReportDataFormat.Percent => RptColType.Percent,
                ReportDataFormat.Date => RptColType.Date,
                ReportDataFormat.DateTime => RptColType.DateTime,
                _ => RptColType.Text
            },
            Width = c.ColumnWidth
        }).ToList();

        return new XptServ.ExportModel
        {
            ReportKey = def.ReportKey,
            Title = def.ReportName,
            CompanyName = CurrentCompanyDisplay,
            GeneratedBy = CurrentUserDisplay,
            FilterSummary = string.Empty,
            Columns = cols,
            Rows = _lastRunRows.Select(r => (IReadOnlyDictionary<string, object?>)r).ToList(),
            Totals = _lastRunTotals,
            Rtl = FlowDirection == FlowDirection.RightToLeft,
            Translate = key => T(key),
            Style = def.ToStyle(),
            CompanyAddress = def.ShowCompanyAddress ? await CompanyAddressAsync() : null
        };
    }

    private static async Task<string?> CompanyAddressAsync()
    {
        try
        {
            var companies = await CoLocalStore.LoadAsync();
            var rec = companies.FirstOrDefault(c =>
                string.Equals(c.Code, CurrentCompanyCode, StringComparison.OrdinalIgnoreCase));
            if (rec is null)
                return null;
            var cityCountry = string.Join(", ",
                new[] { rec.City, rec.Country }.Where(s => !string.IsNullOrWhiteSpace(s)));
            var parts = new[] { rec.AddressLine1, rec.AddressLine2, cityCountry }
                .Where(s => !string.IsNullOrWhiteSpace(s));
            var text = string.Join("\n", parts);
            return text.Length == 0 ? null : text;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.DatabaseQueryFailed, ex, "CustomReportsWin.CompanyAddressAsync");
            return null;
        }
    }

    /// <summary>Exports the selected design as an encrypted .strd
    /// file (B0 mechanism) — readable only by ShouTech.</summary>
    private async Task ExportDesignAsync()
    {
        try
        {
            if (!AppHost.Permissions.Has(PermCat.Reporting.DesignerView))
                throw new InvalidOperationException(T("CustomReports.PermissionDenied"));
            if (_listGrid.SelectedItem is not ReportDefinition selected || selected.ReportDefID is not int id)
                throw new InvalidOperationException(T("CustomReports.SelectFirst"));
            var loaded = await ReportRepo.LoadReportAsync(id, UserId);
            if (loaded is null)
                throw new InvalidOperationException(T("CustomReports.NotFound"));
            var target = PrnTgts.ForReport(loaded.ReportKey);
            var dialog = new SaveFileDialog
            {
                Filter = DesignFileSvc.FilterForTarget(target),
                DefaultExt = target.Extension,
                AddExtension = true,
                OverwritePrompt = true,
                FileName = loaded.ReportKey + target.Extension
            };
            if (dialog.ShowDialog(this) != true)
                return;
            if (!DesignFileSvc.ExportForTarget(dialog.FileName, target,
                    loaded.ReportName, ReportDesignJson.Serialize(loaded)))
                throw new InvalidOperationException(T("CustomReports.DesignExportFailed"));
            _statusBar.Text = T("CustomReports.DesignExported");
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    /// <summary>Imports an encrypted .strd design as a NEW private
    /// design owned by the current user.</summary>
    private async Task ImportDesignAsync()
    {
        try
        {
            if (!AppHost.Permissions.Has(PermCat.Reporting.CustomManage) &&
                !AppHost.Permissions.Has(PermCat.Reporting.DesignerManage))
                throw new InvalidOperationException(T("CustomReports.PermissionDenied"));
            var importTarget = PrnTgts.ForReport(SelectedKey);
            var dialog = new OpenFileDialog
            {
                Filter = DesignFileSvc.FilterForTarget(importTarget)
            };
            if (dialog.ShowDialog(this) != true)
                return;
            var json = DesignFileSvc.ImportForTarget(dialog.FileName, importTarget, out _);
            var def = json is null ? null : ReportDesignJson.Deserialize(json, UserId);
            if (def is not null &&
                !string.Equals(def.ReportKey, SelectedKey, StringComparison.OrdinalIgnoreCase))
                def = null;
            if (def is null)
                throw new InvalidOperationException(T("CustomReports.DesignImportFailed"));
            var companyGuid = await ResolveCompanyGuidAsync();
            await ReportRepo.SaveReportAsync(def, companyGuid, UserId);
            _statusBar.Text = T("CustomReports.DesignImported");
            await LoadKeysAsync();
            if (_reportKey.ItemsSource is IEnumerable<string> keys && keys.Contains(def.ReportKey))
                _reportKey.SelectedItem = def.ReportKey;
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    /// <summary>Executes a DataSourceKey against the RptQuery sources that
    /// exist; returns null for any other key (honest not-runnable state).</summary>
    private Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>?> ExecuteSourceAsync(
        string dataSourceKey, CancellationToken ct)
        => RptRun.ExecuteAsync(dataSourceKey,
            _dateFrom.SelectedDate ?? new DateTime(DateTime.Today.Year, 1, 1),
            _dateTo.SelectedDate ?? DateTime.Today, ct);

    private static async Task<Guid> ResolveCompanyGuidAsync()
    {
        try
        {
            var companies = await CoLocalStore.LoadAsync();
            return companies.FirstOrDefault(c => string.Equals(c.Code, CurrentCompanyCode, StringComparison.OrdinalIgnoreCase))?.CompanyId ?? Guid.Empty;
        }
        catch (Exception ex)
        {
            // Step 6 (report-layer swallow inventory): a failed company
            // lookup used to silently become Guid.Empty, so custom
            // reports ran against no company and returned nothing. The
            // failure is now reported centrally before the fallback.
            AppHost.Errors.Report(ErrorCodes.DatabaseQueryFailed, ex, "CustomReportsWin.ResolveCompanyGuidAsync");
            return Guid.Empty;
        }
    }
}
