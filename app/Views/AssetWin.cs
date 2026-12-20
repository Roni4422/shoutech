using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using ShouTech.App.Interaction;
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
    private readonly DataGrid _resultGrid = new();
    private readonly TextBox _revisionAmount = new();
    private readonly TextBox _revisionReason = new();
    private readonly Button _calculateButton = new();
    private readonly Button _applyRevisionButton = new();
    private DepreciationDraft? _draft;
    private readonly Button _newButton = new();
    private readonly Button _saveButton = new();
    private readonly Button _deleteButton = new();
    private readonly Button _postDepButton = new();
    private readonly Button _refreshButton = new();
    private readonly Button _closeButton = new();

    private Guid? _selectedId;

    public AssetWin()
    {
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
        await RefreshAsync();
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12) };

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
        StyleButton(_refreshButton, "Common.Refresh");
        StyleButton(_closeButton, "Common.Close");
        _newButton.Click += (_, _) => ClearEditor();
        _saveButton.Click += async (_, _) => await SaveAsync();
        _deleteButton.Click += async (_, _) => await DeleteAsync();
        _calculateButton.Click += async (_, _) => await CalculateDepreciationAsync();
        _refreshButton.Click += async (_, _) => await RefreshAsync();
        _closeButton.Click += (_, _) => Close();
        foreach (var b in new[] { _newButton, _saveButton, _deleteButton, _calculateButton, _refreshButton, _closeButton })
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
        _status.ItemsSource = AssetStatuses.All;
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
        workspaceFilters.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        workspaceFilters.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        AddWorkspaceFilter(workspaceFilters, 0, 0, "Assets.PeriodFrom", _periodStart);
        AddWorkspaceFilter(workspaceFilters, 0, 2, "Assets.PeriodTo", _periodEnd);
        AddWorkspaceFilter(workspaceFilters, 0, 4, "Assets.Basis", _basis);
        SetBasisOptions();
        _basis.SelectedValue = DepreciationBasis.Accounting;
        var today = DateTime.Today;
        _periodStart.SelectedDate = new DateTime(today.Year, today.Month, 1);
        _periodEnd.SelectedDate = new DateTime(today.Year, today.Month, DateTime.DaysInMonth(today.Year, today.Month));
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
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("Assets.Title");
        _assetsHeader.Text = T("Assets.Title");
        _scheduleHeader.Text = T("Assets.DepreciationResults");
        foreach (var (label, key) in _labels)
            label.Text = T(key);
        foreach (var (label, key) in _workspaceLabels)
            label.Text = T(key);
        SetBasisOptions();
        foreach (var (column, key) in _headers)
            column.Header = T(key);
        foreach (var b in new[] { _newButton, _saveButton, _deleteButton, _calculateButton, _refreshButton, _closeButton, _applyRevisionButton })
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

            var assets = await _service.GetAllAsync(CurrentCompanyCode);
            var nodes = new List<DepreciationAssetNode>();
            foreach (var asset in assets)
            {
                var policy = new AssetDepreciationPolicy
                {
                    Method = asset.DepreciationMethod == DepreciationMethods.DecliningBalance
                        ? AssetDepreciationMethod.DoubleDecliningBalance
                        : AssetDepreciationMethod.StraightLine,
                    UsefulLifeMonths = checked(asset.UsefulLifeYears * 12)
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
                        PeriodEnd = openingDate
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
                    Policy = policy
                });
            }

            _draft = AssetDepreciationEngine.Calculate(new AssetDepreciationBook
            {
                BookCode = "ACCOUNTING",
                Basis = basis,
                PeriodStart = start,
                PeriodEnd = end
            }, nodes);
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
            line.Revise(amount, _revisionReason.Text);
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
            UpdateStatusBar();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AssetWin.RefreshAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnAssetSelected()
    {
        if (_grid.SelectedItem is not FixedAsset asset)
            return;
        _selectedId = asset.Id;
        _code.Text = asset.Code;
        _name.Text = asset.Name;
        _category.Text = asset.Category ?? string.Empty;
        _purchase.SelectedDate = asset.PurchaseDate.ToDateTime(TimeOnly.MinValue);
        _cost.Text = asset.Cost.ToString(CultureInfo.InvariantCulture);
        _salvage.Text = asset.SalvageValue.ToString(CultureInfo.InvariantCulture);
        _life.Text = asset.UsefulLifeYears.ToString(CultureInfo.InvariantCulture);
        _method.SelectedItem = asset.DepreciationMethod;
        _location.Text = asset.Location ?? string.Empty;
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
        _code.Clear();
        _name.Clear();
        _category.Clear();
        _purchase.SelectedDate = DateTime.Today;
        _cost.Clear();
        _salvage.Clear();
        _life.Clear();
        _method.SelectedItem = DepreciationMethods.StraightLine;
        _location.Clear();
        _status.SelectedItem = AssetStatuses.Active;
        _notes.Clear();
        _accumulated.Clear();
        _bookValue.Clear();
        _schedule.Clear();
        _scheduleGrid.ItemsSource = null;
        _resultGrid.ItemsSource = null;
        _draft = null;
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
