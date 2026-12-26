using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using ShouTech.App.Interaction;
using ShouTech.App.Reporting;
using ShouTech.App.Services;
using ShouTech.Application.Services;
using ShouTech.Domain.Entities;

using ShouTech.Domain;
namespace ShouTech.App.Views;

/// <summary>
/// Fixed Assets register (Phase 3): Explorer-style list + editor with the
/// computed depreciation schedule of the selected asset below (Al-Ameen
/// schedule pattern: sortable grid + totals in the status bar). Depreciation
/// is computed by <see cref="AssetService"/> and never stored. Actions live in
/// the Explorer-style bottom command bar; writes are validated, transactional,
/// and RBAC-checked.
/// </summary>
public sealed class AssetWin : BaseWin
{
    protected override string? ScheduleTintName => "Stone";

    private readonly AssetService? _service;
    private readonly List<FixedAsset> _assets = new();
    private readonly List<DepreciationYearRow> _schedule = new();
    private readonly List<(TextBlock Label, string Key)> _labels = new();
    private readonly List<(TextBlock Label, string Key)> _workspaceLabels = new();
    private readonly List<(DataGridColumn Column, string Key)> _headers = new();

    private readonly DataGrid _grid = new();
    private readonly DataGrid _scheduleGrid = new();
    private readonly TextBox _serial = new();
    private readonly TextBox _code = new();
    private readonly TextBox _name = new();
    private readonly TextBox _category = new();
    private readonly DatePicker _purchase = new();
    private readonly TextBox _cost = new();
    private readonly TextBox _salvage = new();
    private readonly TextBox _life = new();
    private readonly ComboBox _method = new();
    private readonly TextBox _location = new();
    private readonly ComboBox _status = new();
    private readonly TextBox _notes = new();
    private readonly TextBox _accumulated = new();
    private readonly TextBox _bookValue = new();
    private readonly TextBlock _assetsHeader = new();
    private readonly TextBlock _scheduleHeader = new();
    private readonly TextBlock _statusBar = new();
    private readonly DatePicker _periodStart = new();
    private readonly DatePicker _periodEnd = new();
    private readonly ComboBox _basis = new();
    private readonly ComboBox _frequency = new();
    private readonly ComboBox _dayCount = new();
    private readonly ComboBox _proration = new();
    private readonly ComboBox _rounding = new();
    private readonly ComboBox _precision = new();
    private readonly ComboBox _reportMethod = new();
    private readonly ComboBox _rateSource = new();
    private readonly ComboBox _assetCostAccount = new();
    private readonly ComboBox _accumulatedAccount = new();
    private readonly ComboBox _expenseAccount = new();
    private readonly TextBox _annualRate = new();
    private readonly TextBox _productionUnits = new();
    private readonly TextBox _expectedProductionUnits = new();
    private readonly TextBox _manualAmount = new();
    private readonly TextBox _profileName = new();
    private readonly DataGrid _resultGrid = new();
    private readonly TextBox _revisionAmount = new();
    private readonly TextBox _revisionReason = new();
    private readonly Button _calculateButton = new();
    private readonly Button _saveDraftButton = new();
    private readonly Button _approveDraftButton = new();
    private readonly Button _archiveDraftButton = new();
    private readonly Button _saveProfileButton = new();
    private readonly Button _postRunButton = new();
    private readonly Button _priorReferenceButton = new();
    private readonly Button _returnToCurrentRunButton = new();
    private readonly Button _reverseRunButton = new();
    private readonly Button _newCorrectionButton = new();
    private readonly Button _previewButton = new();
    private readonly Button _printButton = new();
    private readonly Button _applyRevisionButton = new();
    private DepreciationDraft? _draft;
    private Guid? _draftRunId;
    private Guid? _priorRunId;
    private Guid? _returnRunId;
    private bool _draftSaved;
    private bool _draftApproved;
    private bool _draftArchived;
    private bool _draftPosted;
    private bool _draftReversed;
    private Guid? _profileId;
    private readonly Guid? _openRunId;
    private bool _loadingWorkspaceOptions;
    private bool _loadingWorkspaceProfile;
    private readonly Button _newButton = new();
    private readonly Button _saveButton = new();
    private readonly Button _deleteButton = new();
    private readonly Button _postDepButton = new();
    private readonly Button _refreshButton = new();
    private readonly Button _closeButton = new();

    private Guid? _selectedId;

    public AssetWin() : this(null) { }

    public AssetWin(Guid runId) : this((Guid?)runId) { }

    private AssetWin(Guid? runId)
    {
        _openRunId = runId;
        _service = AppHost.Assets;
        Width = 1180;
        Height = 740;
        MinWidth = 660;
        MinHeight = 360;
        BuildUi();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.Has(PermCat.Assets.View))
        {
            MessageBox.Show(this, T("Assets.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
            return;
        }
        await LoadPostingAccountsAsync();
        await LoadDefaultDepreciationProfileAsync();
        await RefreshAsync();
        if (_openRunId.HasValue)
            await LoadDepreciationRunAsync(_openRunId.Value);
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12) };

        var serialBar = CreateRecordNumberBar(
            _serial,
            offset => _ = NavigateAssetsAsync(offset),
            FetchTypedAssetNumberAsync,
            CurrentSerialNumber);
        DockPanel.SetDock(serialBar, Dock.Top);
        root.Children.Add(serialBar);

        var statusBorder = new Border
        {
            Child = _statusBar,
            Padding = new Thickness(2, 5, 2, 0),
            BorderThickness = new Thickness(0, 1, 0, 0)
        };
        statusBorder.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        DockPanel.SetDock(statusBorder, Dock.Bottom);
        root.Children.Add(statusBorder);

        var bar = new StackPanel { Orientation = Orientation.Horizontal };
        FlowAlign.End(bar);
        StyleButton(_newButton, "Common.New");
        StyleButton(_saveButton, "Common.Save");
        StyleButton(_deleteButton, "Common.Delete");
        StyleButton(_calculateButton, "Assets.Calculate");
        StyleButton(_saveDraftButton, "Assets.SaveDraft");
        StyleButton(_approveDraftButton, "Assets.ApproveDraft");
        StyleButton(_archiveDraftButton, "Assets.ArchiveReference");
        StyleButton(_saveProfileButton, "Assets.SaveProfile");
        StyleButton(_postRunButton, "Assets.PostRun");
        StyleButton(_priorReferenceButton, "Assets.ViewPriorReference");
        StyleButton(_returnToCurrentRunButton, "Assets.ReturnToCurrentRun");
        StyleButton(_reverseRunButton, "Assets.ReverseRun");
        StyleButton(_newCorrectionButton, "Assets.NewCorrection");
        StyleButton(_previewButton, "Common.Preview");
        StyleButton(_printButton, "Common.Print");
        StyleButton(_refreshButton, "Common.Refresh");
        StyleButton(_closeButton, "Common.Close");
        _newButton.Click += (_, _) => ClearEditor();
        _saveButton.Click += async (_, _) => await SaveAsync();
        _deleteButton.Click += async (_, _) => await DeleteAsync();
        _calculateButton.Click += async (_, _) => await CalculateDepreciationAsync();
        _saveDraftButton.Click += async (_, _) => await SaveDepreciationDraftAsync();
        _approveDraftButton.Click += async (_, _) => await ApproveDepreciationDraftAsync();
        _archiveDraftButton.Click += async (_, _) => await ArchiveDepreciationDraftAsync();
        _saveProfileButton.Click += async (_, _) => await SaveDepreciationProfileAsync();
        _postRunButton.Click += async (_, _) => await PostDepreciationRunAsync();
        _priorReferenceButton.Click += async (_, _) => await OpenPriorYearReferenceAsync();
        _returnToCurrentRunButton.Click += async (_, _) => await ReturnToCurrentRunAsync();
        _reverseRunButton.Click += async (_, _) => await ReverseDepreciationRunAsync();
        _newCorrectionButton.Click += (_, _) => BeginDepreciationCorrection();
        _previewButton.Click += (_, _) => PreviewDepreciationDraft();
        _printButton.Click += (_, _) => PrintDepreciationDraft();
        _refreshButton.Click += async (_, _) => await RefreshAsync();
        _closeButton.Click += (_, _) => Close();
        foreach (var b in new[] { _newButton, _saveButton, _deleteButton, _calculateButton, _saveDraftButton,
            _approveDraftButton, _archiveDraftButton, _saveProfileButton, _postRunButton, _priorReferenceButton, _returnToCurrentRunButton, _reverseRunButton, _newCorrectionButton, _previewButton, _printButton, _refreshButton, _closeButton })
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

        var content = new Grid();
        // Step 12 screen-fit: the depreciation-schedule row was a fixed
        // 180 DIP and the editor column a fixed 330 — at the 660x360
        // minimum they starved the asset list. Star proportions now
        // (1.25* / 0.85* rows; 2.5* / 1* editor column, MinWidth 240);
        // the schedule grid and the already-scrollable editor shrink
        // with the window instead of clipping.
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.25, GridUnitType.Star) });
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0.85, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2.5, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 240 });

        var listPanel = new DockPanel { Margin = new Thickness(0, 0, 12, 0) };
        _assetsHeader.FontWeight = FontWeights.SemiBold;
        _assetsHeader.Margin = new Thickness(0, 0, 0, 6);
        DockPanel.SetDock(_assetsHeader, Dock.Top);
        listPanel.Children.Add(_assetsHeader);
        ConfigureGrid(_grid);
        _grid.Columns.Add(TextCol("Assets.Code", nameof(FixedAsset.Code), 90));
        _grid.Columns.Add(TextCol("Assets.Name", nameof(FixedAsset.Name), 190));
        _grid.Columns.Add(TextCol("Assets.Category", nameof(FixedAsset.Category), 110));
        _grid.Columns.Add(TextCol("Assets.PurchaseDate", nameof(FixedAsset.PurchaseDate), 100, center: true));
        _grid.Columns.Add(TextCol("Assets.Cost", nameof(FixedAsset.Cost), 110, numeric: true));
        _grid.Columns.Add(TextCol("Assets.Status", nameof(FixedAsset.Status), 90));
        _grid.SelectionChanged += (_, _) => OnAssetSelected();
        listPanel.Children.Add(_grid);
        Grid.SetRow(listPanel, 0);
        Grid.SetColumn(listPanel, 0);
        content.Children.Add(listPanel);

        // Editor = a one-pair form grid: side labels, fields stretch to
        // the panel width, edges aligned down the whole editor (Phenix rule).
        var editor = CreateFormGrid(1);
        AddFormField(_labels, editor, 0, 0, "Assets.Code", _code);
        AddFormField(_labels, editor, 1, 0, "Assets.Status", _status);
        AddFormField(_labels, editor, 2, 0, "Assets.Name", _name);
        AddFormField(_labels, editor, 3, 0, "Assets.Category", _category);
        AddFormField(_labels, editor, 4, 0, "Assets.Location", _location);
        AddFormField(_labels, editor, 5, 0, "Assets.PurchaseDate", _purchase);
        AddFormField(_labels, editor, 6, 0, "Assets.Cost", _cost);
        AddFormField(_labels, editor, 7, 0, "Assets.Salvage", _salvage);
        AddFormField(_labels, editor, 8, 0, "Assets.LifeYears", _life);
        AddFormField(_labels, editor, 9, 0, "Assets.Method", _method);
        AddFormField(_labels, editor, 10, 0, "Assets.Accumulated", _accumulated);
        AddFormField(_labels, editor, 11, 0, "Assets.BookValue", _bookValue);
        AddFormField(_labels, editor, 12, 0, "Assets.Notes", _notes);
        _accumulated.IsReadOnly = true;
        _bookValue.IsReadOnly = true;
        _method.ItemsSource = DepreciationMethods.All;
        _method.SelectedItem = DepreciationMethods.StraightLine;
        _status.ItemsSource = AssetStatuses.Editable;
        _status.IsEnabled = true;
        _status.SelectedItem = AssetStatuses.Active;
        _purchase.SelectedDate = DateTime.Today;
        var editorScroll = new ScrollViewer { Content = editor, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetRow(editorScroll, 0);
        Grid.SetColumn(editorScroll, 1);
        content.Children.Add(editorScroll);

        _scheduleHeader.FontWeight = FontWeights.SemiBold;
        _scheduleHeader.Margin = new Thickness(0, 10, 0, 6);
        Grid.SetRow(_scheduleHeader, 1);
        Grid.SetColumnSpan(_scheduleHeader, 2);
        content.Children.Add(_scheduleHeader);

        ConfigureGrid(_scheduleGrid);
        _scheduleGrid.Columns.Add(TextCol("Assets.Year", nameof(DepreciationYearRow.Year), 80, center: true));
        _scheduleGrid.Columns.Add(TextCol("Assets.Depreciation", nameof(DepreciationYearRow.Depreciation), 150, numeric: true));
        _scheduleGrid.Columns.Add(TextCol("Assets.Accumulated", nameof(DepreciationYearRow.Accumulated), 170, numeric: true));
        _scheduleGrid.Columns.Add(TextCol("Assets.BookValue", nameof(DepreciationYearRow.BookValue), 150, numeric: true));
        Grid.SetRow(_scheduleGrid, 2);
        Grid.SetColumnSpan(_scheduleGrid, 2);
        content.Children.Add(_scheduleGrid);

        var workspaceFilters = new Grid { Margin = new Thickness(0, 6, 0, 8) };
        workspaceFilters.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        workspaceFilters.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        workspaceFilters.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        workspaceFilters.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        workspaceFilters.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        workspaceFilters.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var row = 0; row < 6; row++)
            workspaceFilters.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        AddWorkspaceFilter(workspaceFilters, 0, 0, "Assets.PeriodFrom", _periodStart);
        AddWorkspaceFilter(workspaceFilters, 0, 2, "Assets.PeriodTo", _periodEnd);
        AddWorkspaceFilter(workspaceFilters, 0, 4, "Assets.Basis", _basis);
        AddWorkspaceFilter(workspaceFilters, 1, 0, "Assets.Frequency", _frequency);
        AddWorkspaceFilter(workspaceFilters, 1, 2, "Assets.DayCount", _dayCount);
        AddWorkspaceFilter(workspaceFilters, 1, 4, "Assets.Proration", _proration);
        AddWorkspaceFilter(workspaceFilters, 2, 0, "Assets.Rounding", _rounding);
        AddWorkspaceFilter(workspaceFilters, 2, 2, "Assets.Precision", _precision);
        AddWorkspaceFilter(workspaceFilters, 2, 4, "Assets.ReportMethod", _reportMethod);
        AddWorkspaceFilter(workspaceFilters, 3, 0, "Assets.RateSource", _rateSource);
        AddWorkspaceFilter(workspaceFilters, 3, 2, "Assets.AnnualRate", _annualRate);
        AddWorkspaceFilter(workspaceFilters, 3, 4, "Assets.ProductionUnits", _productionUnits);
        AddWorkspaceFilter(workspaceFilters, 4, 0, "Assets.ExpectedProductionUnits", _expectedProductionUnits);
        AddWorkspaceFilter(workspaceFilters, 4, 2, "Assets.ManualAmount", _manualAmount);
        AddWorkspaceFilter(workspaceFilters, 4, 4, "Assets.ProfileName", _profileName);
        AddWorkspaceFilter(workspaceFilters, 5, 0, "Assets.AssetCostAccount", _assetCostAccount);
        AddWorkspaceFilter(workspaceFilters, 5, 2, "Assets.AccumulatedAccount", _accumulatedAccount);
        AddWorkspaceFilter(workspaceFilters, 5, 4, "Assets.ExpenseAccount", _expenseAccount);
        SetBasisOptions();
        SetWorkspaceOptions();
        _frequency.SelectionChanged += (_, _) => ApplyFrequencyToEndDate();
        _assetCostAccount.SelectionChanged += (_, _) => UpdateDraftActionState();
        _accumulatedAccount.SelectionChanged += (_, _) => UpdateDraftActionState();
        _expenseAccount.SelectionChanged += (_, _) => UpdateDraftActionState();
        _basis.SelectedValue = DepreciationBasis.Accounting;
        _basis.SelectionChanged += async (_, _) =>
        {
            if (!_loadingWorkspaceProfile && _draft is null && _basis.SelectedValue is DepreciationBasis selectedBasis)
                await LoadDefaultDepreciationProfileAsync(selectedBasis);
        };
        var today = DateTime.Today;
        _periodStart.SelectedDate = new DateTime(today.Year, today.Month, 1);
        _periodEnd.SelectedDate = new DateTime(today.Year, today.Month, DateTime.DaysInMonth(today.Year, today.Month));
        _annualRate.Text = "0.2";
        _productionUnits.Text = "0";
        _expectedProductionUnits.Text = "100000";
        _manualAmount.Text = "0";
        _profileName.Text = "Default";
        var filterBorder = new Border { Child = workspaceFilters, Padding = new Thickness(8, 5, 8, 5), BorderThickness = new Thickness(0, 0, 0, 1) };
        filterBorder.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        DockPanel.SetDock(filterBorder, Dock.Top);
        root.Children.Add(filterBorder);

        var resultPanel = new DockPanel();
        var revisionBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        revisionBar.Children.Add(new TextBlock { Text = T("Assets.RevisedAmount"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) });
        _revisionAmount.Width = 100;
        _revisionAmount.Margin = new Thickness(0, 0, 8, 0);
        revisionBar.Children.Add(_revisionAmount);
        revisionBar.Children.Add(new TextBlock { Text = T("Assets.AdjustmentReason"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) });
        _revisionReason.Width = 240;
        _revisionReason.Margin = new Thickness(0, 0, 8, 0);
        revisionBar.Children.Add(_revisionReason);
        StyleButton(_applyRevisionButton, "Assets.ApplyRevision");
        _applyRevisionButton.Click += (_, _) => ApplyRevision();
        revisionBar.Children.Add(_applyRevisionButton);
        DockPanel.SetDock(revisionBar, Dock.Bottom);
        resultPanel.Children.Add(revisionBar);

        ConfigureGrid(_resultGrid);
        _resultGrid.Columns.Add(TextCol("Assets.Code", nameof(DepreciationDraftLine.AssetCode), 100));
        _resultGrid.Columns.Add(TextCol("Assets.Name", nameof(DepreciationDraftLine.AssetName), 170));
        _resultGrid.Columns.Add(TextCol("Assets.Cost", nameof(DepreciationDraftLine.Cost), 100, numeric: true));
        _resultGrid.Columns.Add(TextCol("Assets.Accumulated", nameof(DepreciationDraftLine.OpeningAccumulatedDepreciation), 130, numeric: true));
        _resultGrid.Columns.Add(TextCol("Assets.CalculatedAmount", nameof(DepreciationDraftLine.CalculatedAmount), 130, numeric: true));
        _resultGrid.Columns.Add(TextCol("Assets.RevisedAmount", nameof(DepreciationDraftLine.RevisedAmount), 120, numeric: true));
        _resultGrid.Columns.Add(TextCol("Assets.BookValue", nameof(DepreciationDraftLine.ClosingBookValue), 120, numeric: true));
        _resultGrid.SelectionChanged += (_, _) =>
        {
            if (_resultGrid.SelectedItem is DepreciationDraftLine line)
            {
                _revisionAmount.Text = line.RevisedAmount.ToString(CultureInfo.InvariantCulture);
                _revisionReason.Text = line.AdjustmentReason ?? string.Empty;
            }
        };
        resultPanel.Children.Add(_resultGrid);
        _scheduleHeader.Text = T("Assets.DepreciationResults");
        _scheduleGrid.Visibility = Visibility.Collapsed;
        Grid.SetRow(resultPanel, 2);
        Grid.SetColumnSpan(resultPanel, 2);
        content.Children.Add(resultPanel);

        root.Children.Add(content);
        Content = root;
        ApplyLocalizedText();
        UpdateDraftActionState();
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("Assets.WorkspaceTitle");
        _assetsHeader.Text = T("Assets.Title");
        _scheduleHeader.Text = T("Assets.DepreciationResults");
        foreach (var (label, key) in _labels)
            label.Text = T(key);
        foreach (var (label, key) in _workspaceLabels)
            label.Text = T(key);
        SetBasisOptions();
        SetWorkspaceOptions();
        foreach (var (column, key) in _headers)
            column.Header = T(key);
        foreach (var b in new[] { _newButton, _saveButton, _deleteButton, _calculateButton, _saveDraftButton,
            _approveDraftButton, _archiveDraftButton, _saveProfileButton, _postRunButton, _priorReferenceButton, _returnToCurrentRunButton, _reverseRunButton, _newCorrectionButton, _previewButton, _printButton,
            _refreshButton, _closeButton, _applyRevisionButton })
            if (b.Tag is string key)
                b.Content = T(key);
        UpdateStatusBar();
    }

    private void AddWorkspaceFilter(Grid grid, int row, int column, string key, Control control)
    {
        var label = new TextBlock { Text = T(key), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) };
        _workspaceLabels.Add((label, key));
        control.Margin = new Thickness(0, 0, 12, 0);
        control.MinWidth = 110;
        Grid.SetRow(label, row);
        Grid.SetColumn(label, column);
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column + 1);
        grid.Children.Add(label);
        grid.Children.Add(control);
    }

    private void SetWorkspaceOptions()
    {
        _loadingWorkspaceOptions = true;
        SetChoice(_frequency, new[]
        {
            Choice(T("Assets.FrequencyMonthly"), DepreciationPeriodFrequency.Monthly),
            Choice(T("Assets.FrequencyQuarterly"), DepreciationPeriodFrequency.Quarterly),
            Choice(T("Assets.FrequencySemiAnnual"), DepreciationPeriodFrequency.SemiAnnual),
            Choice(T("Assets.FrequencyAnnual"), DepreciationPeriodFrequency.Annual),
            Choice(T("Assets.FrequencyCustom"), DepreciationPeriodFrequency.Custom)
        }, DepreciationPeriodFrequency.Monthly);
        SetChoice(_dayCount, new[]
        {
            Choice(T("Assets.DayCountActual365"), DepreciationDayCountConvention.Actual365),
            Choice(T("Assets.DayCountActualActual"), DepreciationDayCountConvention.ActualActual),
            Choice(T("Assets.DayCountThirty360"), DepreciationDayCountConvention.Thirty360)
        }, DepreciationDayCountConvention.Actual365);
        SetChoice(_proration, new[]
        {
            Choice(T("Assets.ProrationActual"), DepreciationProrationConvention.ActualDays),
            Choice(T("Assets.ProrationFull"), DepreciationProrationConvention.FullPeriod),
            Choice(T("Assets.ProrationHalf"), DepreciationProrationConvention.HalfPeriod)
        }, DepreciationProrationConvention.ActualDays);
        SetChoice(_rounding, new[]
        {
            Choice(T("Assets.RoundAway"), MidpointRounding.AwayFromZero),
            Choice(T("Assets.RoundEven"), MidpointRounding.ToEven),
            Choice(T("Assets.RoundZero"), MidpointRounding.ToZero),
            Choice(T("Assets.RoundDown"), MidpointRounding.ToNegativeInfinity),
            Choice(T("Assets.RoundUp"), MidpointRounding.ToPositiveInfinity)
        }, MidpointRounding.AwayFromZero);
        _precision.ItemsSource = new[] { 0, 2, 3, 4 };
        if (_precision.SelectedItem is null) _precision.SelectedItem = 2;
        SetChoice(_reportMethod, new[]
        {
            new KeyValuePair<string, AssetDepreciationMethod?>(T("Assets.UseAssetMethod"), null),
            Choice(T("Assets.MethodStraightLine"), (AssetDepreciationMethod?)AssetDepreciationMethod.StraightLine),
            Choice(T("Assets.MethodDeclining"), (AssetDepreciationMethod?)AssetDepreciationMethod.DecliningBalance),
            Choice(T("Assets.MethodDoubleDeclining"), (AssetDepreciationMethod?)AssetDepreciationMethod.DoubleDecliningBalance),
            Choice(T("Assets.MethodDecliningThenStraight"), (AssetDepreciationMethod?)AssetDepreciationMethod.DecliningThenStraightLine),
            Choice(T("Assets.MethodUnitsProduction"), (AssetDepreciationMethod?)AssetDepreciationMethod.UnitsOfProduction),
            Choice(T("Assets.MethodManual"), (AssetDepreciationMethod?)AssetDepreciationMethod.Manual)
        }, (AssetDepreciationMethod?)null);
        SetChoice(_rateSource, new[]
        {
            Choice(T("Assets.RateSourceAsset"), DepreciationRateSource.Asset),
            Choice(T("Assets.RateSourceGroup"), DepreciationRateSource.Group),
            Choice(T("Assets.RateSourceCompany"), DepreciationRateSource.Company),
            Choice(T("Assets.RateSourceManual"), DepreciationRateSource.Manual)
        }, DepreciationRateSource.Asset);
        _loadingWorkspaceOptions = false;
    }

    private static KeyValuePair<string, T> Choice<T>(string label, T value) => new(label, value);

    private static void SetChoice<T>(ComboBox combo, IReadOnlyList<KeyValuePair<string, T>> choices, T defaultValue)
    {
        var selected = combo.SelectedValue;
        combo.ItemsSource = choices;
        combo.DisplayMemberPath = "Key";
        combo.SelectedValuePath = "Value";
        var selectedMatches = false;
        if (selected is T value)
        {
            for (var index = 0; index < choices.Count; index++)
            {
                if (!EqualityComparer<T>.Default.Equals(choices[index].Value, value))
                    continue;
                selectedMatches = true;
                break;
            }
        }
        combo.SelectedValue = selectedMatches ? selected : defaultValue;
    }

    private void ApplyFrequencyToEndDate()
    {
        if (_loadingWorkspaceOptions || !_periodStart.SelectedDate.HasValue ||
            _frequency.SelectedValue is not DepreciationPeriodFrequency frequency ||
            frequency == DepreciationPeriodFrequency.Custom)
            return;
        var months = frequency switch
        {
            DepreciationPeriodFrequency.Monthly => 1,
            DepreciationPeriodFrequency.Quarterly => 3,
            DepreciationPeriodFrequency.SemiAnnual => 6,
            DepreciationPeriodFrequency.Annual => 12,
            _ => 1
        };
        _periodEnd.SelectedDate = _periodStart.SelectedDate.Value.Date.AddMonths(months).AddDays(-1);
    }

    private AssetDepreciationBook BuildDepreciationBook(DateOnly start, DateOnly end, DepreciationBasis basis)
        => new()
        {
            BookCode = basis.ToString().ToUpperInvariant(),
            Basis = basis,
            PeriodStart = start,
            PeriodEnd = end,
            Frequency = _frequency.SelectedValue is DepreciationPeriodFrequency frequency ? frequency : DepreciationPeriodFrequency.Monthly,
            DayCountConvention = _dayCount.SelectedValue is DepreciationDayCountConvention dayCount ? dayCount : DepreciationDayCountConvention.Actual365,
            ProrationConvention = _proration.SelectedValue is DepreciationProrationConvention proration ? proration : DepreciationProrationConvention.ActualDays,
            RoundingMode = _rounding.SelectedValue is MidpointRounding rounding ? rounding : MidpointRounding.AwayFromZero,
            DecimalPlaces = _precision.SelectedItem is int precision ? precision : 2,
            AssetCostAccountCode = _assetCostAccount.SelectedValue as string,
            AccumulatedDepreciationAccountCode = _accumulatedAccount.SelectedValue as string,
            DepreciationExpenseAccountCode = _expenseAccount.SelectedValue as string
        };

    private void SetBasisOptions()
    {
        var selected = _basis.SelectedValue;
        _basis.ItemsSource = new[]
        {
            new KeyValuePair<string, DepreciationBasis>(T("Assets.BasisAccounting"), DepreciationBasis.Accounting),
            new KeyValuePair<string, DepreciationBasis>(T("Assets.BasisTax"), DepreciationBasis.Tax),
            new KeyValuePair<string, DepreciationBasis>(T("Assets.BasisManagement"), DepreciationBasis.Management)
        };
        _basis.DisplayMemberPath = "Key";
        _basis.SelectedValuePath = "Value";
        _basis.SelectedValue = selected is DepreciationBasis value ? value : DepreciationBasis.Accounting;
    }

    private async Task LoadDefaultDepreciationProfileAsync(DepreciationBasis? requestedBasis = null)
    {
        if (_service is null || _loadingWorkspaceProfile)
            return;
        var basis = requestedBasis ?? (_basis.SelectedValue is DepreciationBasis selected ? selected : DepreciationBasis.Accounting);
        try
        {
            _loadingWorkspaceProfile = true;
            var profile = await _service.GetDefaultDepreciationProfileAsync(
                CurrentCompanyCode, basis.ToString(), CurrentUserId);
            if (profile is null)
            {
                _profileId = null;
                return;
            }

            using var document = JsonDocument.Parse(profile.SettingsJson);
            var root = document.RootElement;
            if (!root.TryGetProperty("Book", out var bookElement))
                throw new InvalidOperationException(T("Assets.InvalidSavedSettings"));
            var book = JsonSerializer.Deserialize<AssetDepreciationBook>(bookElement.GetRawText())
                ?? throw new InvalidOperationException(T("Assets.InvalidSavedSettings"));

            _profileId = profile.ProfileId;
            _profileName.Text = profile.ProfileName;
            _basis.SelectedValue = basis;
            _frequency.SelectedValue = book.Frequency;
            _dayCount.SelectedValue = book.DayCountConvention;
            _proration.SelectedValue = book.ProrationConvention;
            _rounding.SelectedValue = book.RoundingMode;
            _precision.SelectedItem = book.DecimalPlaces;
            _assetCostAccount.SelectedValue = book.AssetCostAccountCode;
            _accumulatedAccount.SelectedValue = book.AccumulatedDepreciationAccountCode;
            _expenseAccount.SelectedValue = book.DepreciationExpenseAccountCode;

            if (root.TryGetProperty("Method", out var method))
                _reportMethod.SelectedValue = method.ValueKind == JsonValueKind.Number
                    ? (AssetDepreciationMethod?)method.GetInt32() : null;
            if (root.TryGetProperty("RateSource", out var rateSource) && rateSource.ValueKind == JsonValueKind.Number)
                _rateSource.SelectedValue = (DepreciationRateSource)rateSource.GetInt32();
            if (root.TryGetProperty("AnnualRate", out var annualRate))
                _annualRate.Text = annualRate.GetDecimal().ToString(CultureInfo.CurrentCulture);
            if (root.TryGetProperty("ProductionUnits", out var productionUnits))
                _productionUnits.Text = productionUnits.GetDecimal().ToString(CultureInfo.CurrentCulture);
            if (root.TryGetProperty("ExpectedProductionUnits", out var expectedUnits))
                _expectedProductionUnits.Text = expectedUnits.GetDecimal().ToString(CultureInfo.CurrentCulture);
            if (root.TryGetProperty("ManualAmount", out var manualAmount))
                _manualAmount.Text = manualAmount.GetDecimal().ToString(CultureInfo.CurrentCulture);

            _statusBar.Text = T("Assets.ProfileLoaded").Replace("{0}", profile.ProfileName, StringComparison.Ordinal);
            UpdateDraftActionState();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AssetWin.LoadDefaultDepreciationProfileAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _loadingWorkspaceProfile = false;
        }
    }

    private async Task CalculateDepreciationAsync()
    {
        try
        {
            if (_service is null)
                throw new InvalidOperationException(T("Assets.ServiceUnavailable"));
            if (!_periodStart.SelectedDate.HasValue || !_periodEnd.SelectedDate.HasValue)
                throw new InvalidOperationException(T("Assets.PeriodRequired"));
            var start = DateOnly.FromDateTime(_periodStart.SelectedDate.Value);
            var end = DateOnly.FromDateTime(_periodEnd.SelectedDate.Value);
            if (end < start)
                throw new InvalidOperationException(T("Assets.InvalidPeriod"));

            var basis = _basis.SelectedValue is DepreciationBasis selectedBasis ? selectedBasis : DepreciationBasis.Accounting;
            if (basis != DepreciationBasis.Accounting)
                throw new InvalidOperationException(T("Assets.BasisNotConfigured"));

            var priorRuns = await _service.GetArchivedDepreciationRunsAsync(CurrentCompanyCode, basis.ToString(), start);
            _priorRunId = priorRuns.Count > 0 ? priorRuns[0].RunId : null;
            var assets = await _service.GetAllAsync(CurrentCompanyCode);
            var nodes = new List<DepreciationAssetNode>();
            var selectedMethod = _reportMethod.SelectedValue is AssetDepreciationMethod methodOverride ? methodOverride : (AssetDepreciationMethod?)null;
            var rateSource = _rateSource.SelectedValue is DepreciationRateSource selectedRateSource ? selectedRateSource : DepreciationRateSource.Asset;
            var annualRate = ParseDecimal(_annualRate.Text);
            var periodUnits = ParseDecimal(_productionUnits.Text);
            var expectedUnits = ParseDecimal(_expectedProductionUnits.Text);
            var manualAmount = ParseDecimal(_manualAmount.Text);
            foreach (var asset in assets)
            {
                var policy = new AssetDepreciationPolicy
                {
                    Method = selectedMethod ?? (asset.DepreciationMethod == DepreciationMethods.DecliningBalance
                        ? AssetDepreciationMethod.DoubleDecliningBalance
                        : AssetDepreciationMethod.StraightLine),
                    UsefulLifeMonths = checked(asset.UsefulLifeYears * 12),
                    AnnualRate = annualRate,
                    ExpectedProductionUnits = expectedUnits,
                    ManualPeriodAmount = manualAmount,
                    RateSource = rateSource
                };
                var historicalNode = new DepreciationAssetNode
                {
                    Id = asset.Id,
                    Code = asset.Code,
                    Name = asset.Name,
                    Cost = asset.Cost,
                    ResidualValue = asset.SalvageValue,
                    PurchaseDate = asset.PurchaseDate,
                    AvailableForUseDate = asset.PurchaseDate,
                    Policy = policy
                };
                var openingDate = start.AddDays(-1);
                var openingAccumulated = openingDate >= asset.PurchaseDate
                    ? AssetDepreciationEngine.Calculate(new AssetDepreciationBook
                    {
                        BookCode = "ACCOUNTING-HISTORY",
                        Basis = basis,
                        PeriodStart = asset.PurchaseDate,
                        PeriodEnd = openingDate,
                        Frequency = DepreciationPeriodFrequency.Custom,
                        DayCountConvention = _dayCount.SelectedValue is DepreciationDayCountConvention historyDayCount ? historyDayCount : DepreciationDayCountConvention.Actual365,
                        ProrationConvention = DepreciationProrationConvention.ActualDays,
                        DecimalPlaces = _precision.SelectedItem is int historyPrecision ? historyPrecision : 2,
                        RoundingMode = _rounding.SelectedValue is MidpointRounding historyRounding ? historyRounding : MidpointRounding.AwayFromZero
                    }, new[] { historicalNode }).TotalCalculated
                    : 0m;

                nodes.Add(new DepreciationAssetNode
                {
                    Id = asset.Id,
                    Code = asset.Code,
                    Name = asset.Name,
                    Cost = asset.Cost,
                    ResidualValue = asset.SalvageValue,
                    PurchaseDate = asset.PurchaseDate,
                    AvailableForUseDate = asset.PurchaseDate,
                    OpeningAccumulatedDepreciation = openingAccumulated,
                    OpeningBalanceDate = openingAccumulated > 0m ? openingDate : null,
                    Policy = policy,
                    PeriodProductionUnits = periodUnits
                });
            }

            if (_draftApproved && !_draftArchived)
                throw new InvalidOperationException(T("Assets.RunLocked"));
            _draft = AssetDepreciationEngine.Calculate(BuildDepreciationBook(start, end, basis), nodes)
                with { Assets = nodes };
            if (!_draftRunId.HasValue || _draftApproved || _draftArchived || _draftPosted || _draftReversed)
                _draftRunId = Guid.NewGuid();
            _draftSaved = false;
            _draftApproved = false;
            _draftArchived = false;
            _draftPosted = false;
            _draftReversed = false;
            UpdateDraftActionState();
            _resultGrid.ItemsSource = null;
            _resultGrid.ItemsSource = _draft.Lines;
            _statusBar.Text = $"{_draft.Lines.Count} · {T("Assets.CalculatedAmount")}: {_draft.TotalCalculated:N2} · {T("Assets.RevisedAmount")}: {_draft.TotalRevised:N2}";
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AssetWin.CalculateDepreciationAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ApplyRevision()
    {
        try
        {
            if (_resultGrid.SelectedItem is not DepreciationDraftLine line)
                throw new InvalidOperationException(T("Assets.SelectResult"));
            var amount = ParseDecimal(_revisionAmount.Text);
            if (_draftApproved || _draftArchived)
                throw new InvalidOperationException(T("Assets.RunLocked"));
            line.Revise(amount, _revisionReason.Text);
            _draftSaved = false;
            UpdateDraftActionState();
            _resultGrid.Items.Refresh();
            if (_draft is not null)
                _statusBar.Text = $"{_draft.Lines.Count} · {T("Assets.CalculatedAmount")}: {_draft.TotalCalculated:N2} · {T("Assets.RevisedAmount")}: {_draft.TotalRevised:N2}";
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AssetWin.ApplyRevision");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void UpdateDraftActionState()
    {
        _saveDraftButton.IsEnabled = _draft is not null && !_draftApproved && !_draftArchived;
        _approveDraftButton.IsEnabled = _draft is not null && _draftSaved && !_draftApproved && !_draftArchived;
        _archiveDraftButton.IsEnabled = _draft is not null && _draftSaved && _draftPosted && !_draftArchived;
        _previewButton.IsEnabled = _draft is not null;
        _printButton.IsEnabled = _draft is not null;
        _postRunButton.IsEnabled = _draft is not null && _draftApproved && !_draftPosted && !_draftArchived &&
            !string.IsNullOrWhiteSpace(_assetCostAccount.SelectedValue as string) &&
            !string.IsNullOrWhiteSpace(_accumulatedAccount.SelectedValue as string) &&
            !string.IsNullOrWhiteSpace(_expenseAccount.SelectedValue as string);
        _priorReferenceButton.IsEnabled = _priorRunId.HasValue;
        _returnToCurrentRunButton.IsEnabled = _returnRunId.HasValue;
        _reverseRunButton.IsEnabled = _draft is not null && _draftPosted && !_draftReversed;
        _newCorrectionButton.IsEnabled = _draft is not null && (_draftArchived || _draftReversed);
    }

    private async Task SaveDepreciationDraftAsync()
    {
        try
        {
            if (_service is null || _draft is null || !_draftRunId.HasValue)
                throw new InvalidOperationException(T("Assets.CalculateFirst"));
            if (_draftApproved || _draftArchived)
                throw new InvalidOperationException(T("Assets.RunLocked"));

            var run = new AssetDepreciationRunRecord
            {
                RunId = _draftRunId.Value,
                FiscalYearId = _draft.Book.PeriodStart.Year.ToString(CultureInfo.InvariantCulture),
                Basis = _draft.Book.Basis.ToString(),
                PeriodStart = _draft.Book.PeriodStart,
                PeriodEnd = _draft.Book.PeriodEnd,
                Status = "Draft",
                ProfileId = _profileId,
                SourceRunId = _priorRunId,
                SettingsJson = JsonSerializer.Serialize(new
                {
                    Book = _draft.Book,
                    Method = _reportMethod.SelectedValue,
                    RateSource = _rateSource.SelectedValue,
                    AnnualRate = ParseDecimal(_annualRate.Text),
                    ProductionUnits = ParseDecimal(_productionUnits.Text),
                    ExpectedProductionUnits = ParseDecimal(_expectedProductionUnits.Text),
                    ManualAmount = ParseDecimal(_manualAmount.Text)
                }),
                SnapshotJson = JsonSerializer.Serialize(new
                {
                    Book = _draft.Book,
                    Assets = _draft.Assets,
                    TotalCalculated = _draft.TotalCalculated,
                    TotalRevised = _draft.TotalRevised,
                    TotalClosingBookValue = _draft.TotalClosingBookValue,
                    CalculatedAt = DateTimeOffset.UtcNow
                })
            };
            foreach (var line in _draft.Lines)
            {
                run.Lines.Add(new AssetDepreciationRunLineRecord
                {
                    AssetId = line.AssetId,
                    ParentAssetId = line.ParentId,
                    AssetCode = line.AssetCode,
                    AssetName = line.AssetName,
                    Method = line.Method,
                    Cost = line.Cost,
                    ResidualValue = line.ResidualValue,
                    OpeningAccumulated = line.OpeningAccumulatedDepreciation,
                    CalculatedAmount = line.CalculatedAmount,
                    RevisedAmount = line.RevisedAmount,
                    ClosingAccumulated = line.ClosingAccumulatedDepreciation,
                    ClosingBookValue = line.ClosingBookValue,
                    AdjustmentReason = line.AdjustmentReason
                });
            }

            await _service.SaveDepreciationRunAsync(CurrentCompanyCode, run, CurrentUserId);
            _draftSaved = true;
            UpdateDraftActionState();
            _statusBar.Text = $"{T("Assets.DraftSaved")} · {_draftRunId.Value:D}";
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AssetWin.SaveDepreciationDraftAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task ApproveDepreciationDraftAsync()
    {
        try
        {
            if (_service is null || !_draftRunId.HasValue || !_draftSaved)
                throw new InvalidOperationException(T("Assets.SaveDraftFirst"));
            if (_draftArchived)
                throw new InvalidOperationException(T("Assets.RunLocked"));
            if (!AppHost.Permissions.Has(PermCat.Assets.Update))
                throw new InvalidOperationException(T("Assets.PermissionDenied"));
            await _service.ApproveDepreciationRunAsync(CurrentCompanyCode, _draftRunId.Value, CurrentUserId);
            _draftApproved = true;
            UpdateDraftActionState();
            _statusBar.Text = T("Assets.RunApproved");
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AssetWin.ApproveDepreciationDraftAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task ArchiveDepreciationDraftAsync()
    {
        try
        {
            if (_service is null || !_draftRunId.HasValue || !_draftSaved || !_draftPosted)
                throw new InvalidOperationException(T("Assets.ArchiveAfterPost"));
            if (_draftArchived)
                return;
            await _service.ArchiveDepreciationRunAsync(CurrentCompanyCode, _draftRunId.Value, null, CurrentUserId);
            _draftArchived = true;
            UpdateDraftActionState();
            _statusBar.Text = T("Assets.RunArchived");
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AssetWin.ArchiveDepreciationDraftAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task SaveDepreciationProfileAsync()
    {
        try
        {
            if (_service is null)
                throw new InvalidOperationException(T("Assets.ServiceUnavailable"));
            if (string.IsNullOrWhiteSpace(_profileName.Text))
                throw new InvalidOperationException(T("Assets.ProfileNameRequired"));
            var start = DateOnly.FromDateTime(_periodStart.SelectedDate ?? DateTime.Today);
            var end = DateOnly.FromDateTime(_periodEnd.SelectedDate ?? DateTime.Today);
            var basis = _basis.SelectedValue is DepreciationBasis selectedBasis ? selectedBasis : DepreciationBasis.Accounting;
            var book = BuildDepreciationBook(start, end, basis);
            var profile = new AssetDepreciationProfile
            {
                ProfileId = _profileId ?? Guid.NewGuid(),
                ProfileName = _profileName.Text.Trim(),
                Basis = basis.ToString(),
                OwnerUserId = CurrentUserId,
                SettingsJson = JsonSerializer.Serialize(new
                {
                    Book = book,
                    Method = _reportMethod.SelectedValue,
                    RateSource = _rateSource.SelectedValue,
                    AnnualRate = ParseDecimal(_annualRate.Text),
                    ProductionUnits = ParseDecimal(_productionUnits.Text),
                    ExpectedProductionUnits = ParseDecimal(_expectedProductionUnits.Text),
                    ManualAmount = ParseDecimal(_manualAmount.Text)
                }),
                IsDefault = true
            };
            await _service.SaveDepreciationProfileAsync(CurrentCompanyCode, profile, CurrentUserId);
            _profileId = profile.ProfileId;
            _statusBar.Text = T("Assets.ProfileSaved");
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AssetWin.SaveDepreciationProfileAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private XptServ.ExportModel BuildDepreciationExportModel()
    {
        if (_draft is null)
            throw new InvalidOperationException(T("Assets.CalculateFirst"));
        var columns = new RptCol[]
        {
            new() { Key = "Code", HeaderTextKey = "Assets.Code", Type = RptColType.Text, Width = 100 },
            new() { Key = "Name", HeaderTextKey = "Assets.Name", Type = RptColType.Text, Width = 180 },
            new() { Key = "Method", HeaderTextKey = "Assets.Method", Type = RptColType.Text, Width = 130 },
            new() { Key = "Cost", HeaderTextKey = "Assets.Cost", Type = RptColType.Money, Width = 110 },
            new() { Key = "Opening", HeaderTextKey = "Assets.Accumulated", Type = RptColType.Money, Width = 130 },
            new() { Key = "Calculated", HeaderTextKey = "Assets.CalculatedAmount", Type = RptColType.Money, Width = 130 },
            new() { Key = "Revised", HeaderTextKey = "Assets.RevisedAmount", Type = RptColType.Money, Width = 130 },
            new() { Key = "ClosingAccumulated", HeaderTextKey = "Assets.ClosingAccumulated", Type = RptColType.Money, Width = 130 },
            new() { Key = "BookValue", HeaderTextKey = "Assets.BookValue", Type = RptColType.Money, Width = 120 },
            new() { Key = "Reason", HeaderTextKey = "Assets.AdjustmentReason", Type = RptColType.Text, Width = 180 }
        };
        var rows = _draft.Lines.Select(line => (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
        {
            ["Code"] = line.AssetCode,
            ["Name"] = line.AssetName,
            ["Method"] = line.Method,
            ["Cost"] = line.Cost,
            ["Opening"] = line.OpeningAccumulatedDepreciation,
            ["Calculated"] = line.CalculatedAmount,
            ["Revised"] = line.RevisedAmount,
            ["ClosingAccumulated"] = line.ClosingAccumulatedDepreciation,
            ["BookValue"] = line.ClosingBookValue,
            ["Reason"] = line.AdjustmentReason
        }).ToList();
        var totals = new Dictionary<string, object?>
        {
            ["Name"] = T("Reports.Totals"),
            ["Cost"] = _draft.TotalOpeningCost,
            ["Calculated"] = _draft.TotalCalculated,
            ["Revised"] = _draft.TotalRevised,
            ["BookValue"] = _draft.TotalClosingBookValue
        };
        return new XptServ.ExportModel
        {
            ReportKey = "Accounts.Depreciation",
            Title = T("Assets.DepreciationResults"),
            CompanyName = CurrentCompanyCode,
            GeneratedBy = CurrentUserId,
            FilterSummary = $"{_draft.Book.PeriodStart:yyyy-MM-dd} - {_draft.Book.PeriodEnd:yyyy-MM-dd} · {_draft.Book.Basis}",
            Columns = columns,
            Rows = rows,
            Totals = totals,
            Rtl = FlowDirection == System.Windows.FlowDirection.RightToLeft,
            Translate = T
        };
    }

    private void PreviewDepreciationDraft()
    {
        if (_draft is null)
        {
            MessageBox.Show(this, T("Assets.CalculateFirst"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        XptServ.Preview(this, BuildDepreciationExportModel());
    }

    private void PrintDepreciationDraft()
    {
        if (_draft is null)
        {
            MessageBox.Show(this, T("Assets.CalculateFirst"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        XptServ.Print(this, BuildDepreciationExportModel());
    }

    private void BeginDepreciationCorrection()
    {
        if ((!_draftArchived && !_draftReversed) || !_draftRunId.HasValue || _draft is null)
            return;
        _priorRunId = _draftRunId;
        _draftRunId = Guid.NewGuid();
        _draftSaved = false;
        _draftApproved = false;
        _draftPosted = false;
        _draftReversed = false;
        _draftArchived = false;
        _revisionReason.Clear();
        UpdateDraftActionState();
        _statusBar.Text = T("Assets.CorrectionDraftCreated");
    }

    private async Task ReverseDepreciationRunAsync()
    {
        try
        {
            if (_service is null || !_draftRunId.HasValue || !_draftPosted || _draftReversed)
                throw new InvalidOperationException(T("Assets.ReversePostedOnly"));
            if (string.IsNullOrWhiteSpace(_revisionReason.Text))
                throw new InvalidOperationException(T("Assets.ReversalReasonRequired"));
            if (!AppHost.Permissions.Has(PermCat.Assets.Update))
                throw new InvalidOperationException(T("Assets.PermissionDenied"));
            if (!DlgSvc.ConfirmDestructive(this, T("Assets.ConfirmReverseRun"), Title, "Assets.ReverseRun", "Reverse journal"))
                return;
            await _service.ReverseDepreciationRunAsync(CurrentCompanyCode, _draftRunId.Value, _revisionReason.Text, CurrentUserId);
            _draftApproved = false;
            _draftPosted = false;
            _draftReversed = true;
            _draftArchived = true;
            UpdateDraftActionState();
            _statusBar.Text = T("Assets.RunReversed");
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AssetWin.ReverseDepreciationRunAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task OpenPriorYearReferenceAsync()
    {
        if (!_priorRunId.HasValue)
            return;
        if (_draft is not null && !_draftSaved)
        {
            MessageBox.Show(this, T("Assets.SaveDraftFirst"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (_draftRunId.HasValue && _draftRunId.Value != _priorRunId.Value)
            _returnRunId = _draftRunId;
        await LoadDepreciationRunAsync(_priorRunId.Value);
        UpdateDraftActionState();
    }

    private async Task ReturnToCurrentRunAsync()
    {
        if (!_returnRunId.HasValue)
            return;
        var runId = _returnRunId.Value;
        await LoadDepreciationRunAsync(runId);
        if (_draftRunId == runId)
            _returnRunId = null;
        UpdateDraftActionState();
    }

    private async Task LoadPostingAccountsAsync()
    {
        if (_service is null)
            return;
        try
        {
            var accounts = await _service.GetDepreciationPostingAccountsAsync(CurrentCompanyCode);
            foreach (var combo in new[] { _assetCostAccount, _accumulatedAccount, _expenseAccount })
            {
                var selected = combo.SelectedValue as string;
                combo.ItemsSource = accounts;
                combo.DisplayMemberPath = "Value";
                combo.SelectedValuePath = "Key";
                combo.SelectedValue = selected;
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AssetWin.LoadPostingAccountsAsync");
            _statusBar.Text = ex.Message;
        }
    }

    private async Task LoadDepreciationRunAsync(Guid runId)
    {
        if (_service is null)
            return;
        try
        {
            var run = await _service.GetDepreciationRunAsync(CurrentCompanyCode, runId)
                ?? throw new InvalidOperationException(T("Assets.RunNotFound"));
            using var savedSettings = JsonDocument.Parse(run.SettingsJson);
            var settingsRoot = savedSettings.RootElement;
            var bookElement = settingsRoot.TryGetProperty("Book", out var savedBook) ? savedBook : settingsRoot;
            var book = JsonSerializer.Deserialize<AssetDepreciationBook>(bookElement.GetRawText())
                ?? throw new InvalidOperationException(T("Assets.InvalidSavedSettings"));
            if (settingsRoot.TryGetProperty("Method", out var savedMethod))
                _reportMethod.SelectedValue = savedMethod.ValueKind == JsonValueKind.Number
                    ? (AssetDepreciationMethod?)savedMethod.GetInt32() : null;
            if (settingsRoot.TryGetProperty("RateSource", out var savedRateSource) && savedRateSource.ValueKind == JsonValueKind.Number)
                _rateSource.SelectedValue = (DepreciationRateSource)savedRateSource.GetInt32();
            if (settingsRoot.TryGetProperty("AnnualRate", out var savedAnnualRate))
                _annualRate.Text = savedAnnualRate.GetDecimal().ToString(CultureInfo.CurrentCulture);
            if (settingsRoot.TryGetProperty("ProductionUnits", out var savedProductionUnits))
                _productionUnits.Text = savedProductionUnits.GetDecimal().ToString(CultureInfo.CurrentCulture);
            if (settingsRoot.TryGetProperty("ExpectedProductionUnits", out var savedExpectedUnits))
                _expectedProductionUnits.Text = savedExpectedUnits.GetDecimal().ToString(CultureInfo.CurrentCulture);
            if (settingsRoot.TryGetProperty("ManualAmount", out var savedManualAmount))
                _manualAmount.Text = savedManualAmount.GetDecimal().ToString(CultureInfo.CurrentCulture);
            _draft = new DepreciationDraft
            {
                Book = book,
                Lines = run.Lines.Select(line =>
                {
                    var draftLine = new DepreciationDraftLine(
                        line.AssetId, line.ParentAssetId, line.AssetCode, line.AssetName,
                        book.Basis, line.Cost, line.ResidualValue, line.OpeningAccumulated,
                        line.CalculatedAmount, line.ClosingAccumulated, line.ClosingBookValue,
                        line.Method, book.DecimalPlaces, book.RoundingMode);
                    if (line.RevisedAmount != line.CalculatedAmount)
                        draftLine.Revise(line.RevisedAmount, line.AdjustmentReason
                            ?? throw new InvalidOperationException($"Adjustment reason is missing for {line.AssetCode}."));
                    return draftLine;
                }).ToList()
            };
            _draftRunId = run.RunId;
            _priorRunId = run.SourceRunId;
            _profileId = run.ProfileId;
            _draftSaved = true;
            _draftApproved = run.Status is "Approved" or "Posted";
            _draftPosted = run.Status == "Posted";
            _draftReversed = run.Status == "Reversed";
            _draftArchived = run.IsArchived;
            _periodStart.SelectedDate = book.PeriodStart.ToDateTime(TimeOnly.MinValue);
            _periodEnd.SelectedDate = book.PeriodEnd.ToDateTime(TimeOnly.MinValue);
            _basis.SelectedValue = book.Basis;
            _frequency.SelectedValue = book.Frequency;
            _dayCount.SelectedValue = book.DayCountConvention;
            _proration.SelectedValue = book.ProrationConvention;
            _rounding.SelectedValue = book.RoundingMode;
            _precision.SelectedItem = book.DecimalPlaces;
            _assetCostAccount.SelectedValue = book.AssetCostAccountCode;
            _accumulatedAccount.SelectedValue = book.AccumulatedDepreciationAccountCode;
            _expenseAccount.SelectedValue = book.DepreciationExpenseAccountCode;
            _resultGrid.ItemsSource = null;
            _resultGrid.ItemsSource = _draft.Lines;
            UpdateDraftActionState();
            _statusBar.Text = $"{T("Assets.RunReference")}: {run.RunId:D} · {run.Status}" +
                (string.IsNullOrWhiteSpace(run.JournalDocumentNo) ? string.Empty : $" · {run.JournalDocumentNo}");
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AssetWin.LoadDepreciationRunAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task PostDepreciationRunAsync()
    {
        try
        {
            if (_service is null || !_draftRunId.HasValue || !_draftSaved || !_draftApproved || _draftPosted)
                throw new InvalidOperationException(T("Assets.ApproveBeforePost"));
            if (_draftArchived)
                throw new InvalidOperationException(T("Assets.RunLocked"));
            var book = _draft?.Book ?? throw new InvalidOperationException(T("Assets.CalculateFirst"));
            book.ValidatePostingAccounts();
            if (!AppHost.Permissions.Has(PermCat.Assets.Update))
                throw new InvalidOperationException(T("Assets.PermissionDenied"));
            var journalNo = await _service.PostDepreciationRunAsync(CurrentCompanyCode, _draftRunId.Value, CurrentUserId);
            _draftPosted = true;
            UpdateDraftActionState();
            _statusBar.Text = T("Assets.DepreciationPosted").Replace("{0}", journalNo, StringComparison.Ordinal);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AssetWin.PostDepreciationRunAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task RefreshAsync()
    {
        try
        {
            if (_service is null)
            {
                _statusBar.Text = T("Assets.ServiceUnavailable");
                return;
            }
            var rows = await _service.GetAllAsync(CurrentCompanyCode);
            _assets.Clear();
            _assets.AddRange(rows);
            _grid.ItemsSource = null;
            _grid.ItemsSource = _assets;
            UpdateSerial();
            if (_selectedId is Guid selectedId)
                _grid.SelectedItem = _assets.FirstOrDefault(asset => asset.Id == selectedId);
            UpdateStatusBar();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AssetWin.RefreshAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private string CurrentSerialNumber()
    {
        if (_selectedId.HasValue)
        {
            var index = _assets.FindIndex(item => item.Id == _selectedId.Value);
            if (index >= 0) return (index + 1).ToString(CultureInfo.InvariantCulture);
        }
        return (_assets.Count + 1).ToString(CultureInfo.InvariantCulture);
    }

    private void UpdateSerial() => _serial.Text = CurrentSerialNumber();

    private Task<bool> FetchTypedAssetNumberAsync(string typed)
    {
        var value = typed.Trim();
        FixedAsset? asset = null;
        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var serial))
        {
            if (serial > 0 && serial <= _assets.Count)
                asset = _assets[serial - 1];
        }
        else
        {
            asset = _assets.FirstOrDefault(item =>
                string.Equals(item.Code, value, StringComparison.OrdinalIgnoreCase));
        }
        if (asset is null) return Task.FromResult(false);
        SelectAsset(asset);
        return Task.FromResult(_selectedId == asset.Id);
    }

    private Task NavigateAssetsAsync(int offset)
    {
        if (_assets.Count == 0) return Task.CompletedTask;
        var currentIndex = _selectedId.HasValue ? _assets.FindIndex(item => item.Id == _selectedId.Value) : _assets.Count;
        var target = ResolveSerialNavigationTarget(currentIndex, _assets.Count, offset);
        if (target >= 0 && target < _assets.Count)
            SelectAsset(_assets[target]);
        else
            UpdateSerial();
        return Task.CompletedTask;
    }

    private void SelectAsset(FixedAsset asset)
    {
        var alreadySelected = _selectedId == asset.Id;
        _grid.SelectedItem = asset;
        _grid.ScrollIntoView(asset);
        if (alreadySelected)
            OnAssetSelected();
    }

    private void OnAssetSelected()
    {
        if (_grid.SelectedItem is not FixedAsset asset)
            return;
        _selectedId = asset.Id;
        UpdateSerial();
        _code.Text = asset.Code;
        _name.Text = asset.Name;
        _category.Text = asset.Category ?? string.Empty;
        _purchase.SelectedDate = asset.PurchaseDate.ToDateTime(TimeOnly.MinValue);
        _cost.Text = asset.Cost.ToString(CultureInfo.InvariantCulture);
        _salvage.Text = asset.SalvageValue.ToString(CultureInfo.InvariantCulture);
        _life.Text = asset.UsefulLifeYears.ToString(CultureInfo.InvariantCulture);
        _method.SelectedItem = asset.DepreciationMethod;
        _location.Text = asset.Location ?? string.Empty;
        var isDisposed = string.Equals(asset.Status, AssetStatuses.Disposed, StringComparison.OrdinalIgnoreCase);
        _status.ItemsSource = isDisposed ? AssetStatuses.All : AssetStatuses.Editable;
        _status.IsEnabled = !isDisposed;
        _status.SelectedItem = asset.Status;
        _notes.Text = asset.Notes ?? string.Empty;
        var today = DateOnly.FromDateTime(DateTime.Today);
        _accumulated.Text = AssetService.AccumulatedDepreciation(asset, today).ToString("N2", CultureInfo.CurrentCulture);
        _bookValue.Text = AssetService.BookValue(asset, today).ToString("N2", CultureInfo.CurrentCulture);
        _schedule.Clear();
        _schedule.AddRange(AssetService.BuildSchedule(asset));
        UpdateStatusBar();
    }

    private async Task SaveAsync()
    {
        try
        {
            if (_service is null)
                throw new InvalidOperationException(T("Assets.ServiceUnavailable"));
            var isNew = !_selectedId.HasValue;
            if (!AppHost.Permissions.Has(isNew ? PermCat.Assets.Create : PermCat.Assets.Update))
                throw new InvalidOperationException(T("Assets.PermissionDenied"));
            var asset = new FixedAsset
            {
                Id = _selectedId ?? Guid.NewGuid(),
                Code = _code.Text.Trim(),
                Name = _name.Text.Trim(),
                Category = NullIfBlank(_category.Text),
                PurchaseDate = _purchase.SelectedDate.HasValue ? DateOnly.FromDateTime(_purchase.SelectedDate.Value) : DateOnly.FromDateTime(DateTime.Today),
                Cost = ParseDecimal(_cost.Text),
                SalvageValue = ParseDecimal(_salvage.Text),
                UsefulLifeYears = ParseInt(_life.Text),
                DepreciationMethod = _method.SelectedItem as string ?? DepreciationMethods.StraightLine,
                Location = NullIfBlank(_location.Text),
                Status = _status.SelectedItem as string ?? AssetStatuses.Active,
                Notes = NullIfBlank(_notes.Text)
            };
            await _service.SaveAsync(CurrentCompanyCode, asset, CurrentUserId);
            _selectedId = asset.Id;
            MessageBox.Show(this, T("Assets.Saved"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            await RefreshAsync();
            _grid.SelectedItem = _assets.FirstOrDefault(item => item.Id == asset.Id);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AssetWin.SaveAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>Posts the selected asset's accumulated depreciation to
    /// the GL through AssetService (Step 3, AST-01): Dr depreciation
    /// expense / Cr accumulated depreciation, only the not-yet-posted
    /// increment. The journal document number is shown to the user.</summary>
    private async Task PostDepreciationAsync()
    {
        try
        {
            if (_service is null || !_selectedId.HasValue)
                return;
            if (!AppHost.Permissions.Has(PermCat.Assets.Update))
                throw new InvalidOperationException(T("Assets.PermissionDenied"));
            var journalNo = await _service.PostDepreciationAsync(
                CurrentCompanyCode, _selectedId.Value, DateOnly.FromDateTime(DateTime.Today), CurrentUserId);
            MessageBox.Show(this,
                journalNo is null ? T("Assets.DepreciationNone") : T("Assets.DepreciationPosted").Replace("{0}", journalNo, StringComparison.Ordinal),
                Title, MessageBoxButton.OK, MessageBoxImage.Information);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AssetWin.PostDepreciationAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task DeleteAsync()
    {
        try
        {
            if (_service is null || !_selectedId.HasValue)
                return;
            if (!AppHost.Permissions.Has(PermCat.Assets.Delete))
                throw new InvalidOperationException(T("Assets.PermissionDenied"));
            if (!DlgSvc.ConfirmDestructive(this, T("Common.ConfirmDelete"), Title))
                return;
            await _service.DeleteAsync(CurrentCompanyCode, _selectedId.Value, CurrentUserId);
            _selectedId = null;
            ClearEditor();
            MessageBox.Show(this, T("Assets.Deleted"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AssetWin.DeleteAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ClearEditor()
    {
        _selectedId = null;
        _grid.SelectedItem = null;
        UpdateSerial();
        _code.Clear();
        _name.Clear();
        _category.Clear();
        _purchase.SelectedDate = DateTime.Today;
        _cost.Clear();
        _salvage.Clear();
        _life.Clear();
        _method.SelectedItem = DepreciationMethods.StraightLine;
        _location.Clear();
        _status.ItemsSource = AssetStatuses.Editable;
        _status.IsEnabled = true;
        _status.SelectedItem = AssetStatuses.Active;
        _notes.Clear();
        _accumulated.Clear();
        _bookValue.Clear();
        _schedule.Clear();
        _scheduleGrid.ItemsSource = null;
        _resultGrid.ItemsSource = null;
        _draft = null;
        _draftRunId = null;
        _priorRunId = null;
        _returnRunId = null;
        _draftSaved = false;
        _draftApproved = false;
        _draftArchived = false;
        _draftPosted = false;
        _draftReversed = false;
        UpdateDraftActionState();
        UpdateStatusBar();
    }

    private void UpdateStatusBar()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var totalCost = _assets.Sum(a => a.Cost);
        var totalBook = _assets.Sum(a => AssetService.BookValue(a, today));
        _statusBar.Text = $"{_assets.Count} · {T("Assets.Cost")}: {totalCost:N2} · {T("Assets.BookValue")}: {totalBook:N2}";
    }

    private static void ConfigureGrid(DataGrid grid) => F2Ui.ConfigureGrid(grid);

    private DataGridTextColumn TextCol(string key, string path, double width, bool numeric = false, bool center = false)
    {
        var column = new DataGridTextColumn
        {
            Binding = new Binding(path),
            Width = new DataGridLength(width)
        };
        if (numeric || center)
            column.ElementStyle = CenterAlignStyle;
        _headers.Add((column, key));
        return column;
    }

    private static readonly Style CenterAlignStyle = new(typeof(TextBlock))
    {
        Setters = { new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Center) }
    };


    private static void StyleButton(Button button, string key)
    {
        button.Tag = key;
        button.MinWidth = VisuId.ButtonMinWidth;
        button.MinHeight = VisuId.ControlHeight;
        button.Margin = new Thickness(8, 0, 0, 0);
        button.Padding = new Thickness(14, 0, 14, 0);
    }

    private static string? NullIfBlank(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static decimal ParseDecimal(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return 0m;
        if (decimal.TryParse(text.Trim(), NumberStyles.Number, CultureInfo.CurrentCulture, out var v) ||
            decimal.TryParse(text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out v))
            return v;
        throw new InvalidOperationException("Invalid number format.");
    }

    private static int ParseInt(string text)
    {
        if (int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var v) ||
            int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v))
            return v;
        throw new InvalidOperationException("Useful life must be a whole number of years.");
    }
}
