using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using ShouTech.App.Interaction;
using ShouTech.App.Services;
using ShouTech.Application.Services;
using ShouTech.Domain.Entities;

using ShouTech.Domain;
namespace ShouTech.App.Views;

/// <summary>
/// Fixed Assets register: upper table lists every asset, side fields
/// insert the asset / accumulated-depreciation / expense accounts and
/// the annual depreciation percent per asset, and the lower table is
/// the persisted calendar schedule pivoted per asset — name, cost at
/// purchase, the last four calendar years (2023, 2024, 2025, 2026)
/// and accumulated depreciation — exactly Man's 2026-12-25 shape.
/// Straight-line and declining-balance both stop when accumulated
/// reaches cost (less salvage). Writes are validated, transactional,
/// and RBAC-checked; acquisition, depreciation and disposal post to
/// the asset's own accounts.
/// </summary>
public sealed class AssetWin : BaseWin
{
    protected override string? ScheduleTintName => "Stone";

    private readonly AssetService? _service;
    private readonly List<FixedAsset> _assets = new();
    private readonly List<AssetSchedulePivotRow> _schedule = new();
    private readonly List<LookupSuggest<AccRepo.AccRec>> _accountSuggests = new();
    private List<AccRepo.AccRec>? _accountCache;
    private readonly List<(TextBlock Label, string Key)> _labels = new();
    private readonly List<(DataGridColumn Column, string Key)> _headers = new();

    private readonly DataGrid _grid = new();
    private readonly DataGrid _scheduleGrid = new();
    private readonly TextBox _code = new();
    private readonly TextBox _name = new();
    private readonly TextBox _class = new();
    private readonly ComboBox _kind = new();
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
    private readonly Button _newButton = new();
    private readonly Button _saveButton = new();
    private readonly Button _deleteButton = new();
    private readonly Button _postDepButton = new();
    private readonly Button _reverseDepButton = new();
    private readonly Button _acquireButton = new();
    private readonly Button _disposeButton = new();
    private readonly Button _reversePostingButton = new();
    private readonly TextBox _assetAccount = new();
    private readonly TextBox _accumulatedAccount = new();
    private readonly TextBox _expenseAccount = new();
    private readonly TextBox _rate = new();
    private readonly TextBox _acquisitionAccount = new();
    private readonly TextBox _disposalProceeds = new();
    private readonly TextBox _disposalAccount = new();
    private readonly TextBox _branch = new();
    private readonly TextBox _costCenter = new();
    private readonly TextBox _custodian = new();
    private readonly ComboBox _assetClass = new();
    private readonly List<AssetClass> _classes = new();
    private readonly Button _transferButton = new();
    private readonly Button _saveClassButton = new();
    private readonly Button _refreshButton = new();
    private readonly Button _closeButton = new();

    private Guid? _selectedId;
    private CardSerialNavigator<FixedAsset>? _nav;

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
            DlgSvc.Warning(this, T("Assets.PermissionDenied"), Title);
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
        StyleButton(_postDepButton, "Assets.PostDepreciation");
        StyleButton(_reverseDepButton, "Assets.ReverseDepreciation");
        StyleButton(_acquireButton, "Assets.PostAcquisition");
        StyleButton(_disposeButton, "Assets.Dispose");
        StyleButton(_reversePostingButton, "Assets.ReversePosting");
        StyleButton(_transferButton, "Assets.Transfer");
        StyleButton(_saveClassButton, "Assets.SaveClass");
        StyleButton(_refreshButton, "Common.Refresh");
        StyleButton(_closeButton, "Common.Close");
        _newButton.Click += (_, _) => ClearEditor();
        _saveButton.Click += async (_, _) => await SaveAsync();
        _deleteButton.Click += async (_, _) => await DeleteAsync();
        _postDepButton.Click += async (_, _) => await PostDepreciationAsync();
        _reverseDepButton.Click += async (_, _) => await ReverseDepreciationAsync();
        _acquireButton.Click += async (_, _) => await PostAcquisitionAsync();
        _disposeButton.Click += async (_, _) => await DisposeAsync();
        _reversePostingButton.Click += async (_, _) => await ReversePostingAsync();
        _transferButton.Click += async (_, _) => await TransferAsync();
        _saveClassButton.Click += async (_, _) => await SaveClassAsync();
        _assetClass.SelectionChanged += (_, _) => ApplyClassDefaults();
        _refreshButton.Click += async (_, _) => await RefreshAsync();
        _closeButton.Click += (_, _) => Close();
        foreach (var b in new[] { _newButton, _saveButton, _deleteButton, _postDepButton, _reverseDepButton, _acquireButton, _disposeButton, _reversePostingButton, _transferButton, _saveClassButton, _refreshButton, _closeButton })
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
        _grid.Columns.Add(TextCol("Assets.Class", nameof(FixedAsset.Class), 110));
        _grid.Columns.Add(TextCol("Assets.PurchaseDate", nameof(FixedAsset.PurchaseDate), 100, center: true));
        _grid.Columns.Add(TextCol("Assets.Cost", nameof(FixedAsset.Cost), 110, numeric: true));
        _grid.Columns.Add(TextCol("Assets.RatePercent", nameof(FixedAsset.DepreciationRatePercent), 90, numeric: true));
        _grid.Columns.Add(TextCol("Assets.AssetAccount", nameof(FixedAsset.AssetAccountCode), 100, center: true));
        _grid.Columns.Add(TextCol("Assets.AccumulatedAccount", nameof(FixedAsset.AccumulatedAccountCode), 110, center: true));
        _grid.Columns.Add(TextCol("Assets.ExpenseAccount", nameof(FixedAsset.ExpenseAccountCode), 100, center: true));
        _grid.Columns.Add(TextCol("Assets.Accumulated", nameof(FixedAsset.AccumulatedToday), 150, numeric: true));
        _grid.Columns.Add(TextCol("Assets.BookValue", nameof(FixedAsset.BookValueToday), 130, numeric: true));
        _grid.Columns.Add(TextCol("Assets.Kind", nameof(FixedAsset.Kind), 100));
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
        AddFormField(_labels, editor, 3, 0, "Assets.Class", _class);
        AddFormField(_labels, editor, 4, 0, "Assets.Kind", _kind);
        AddFormField(_labels, editor, 5, 0, "Assets.Location", _location);
        AddFormField(_labels, editor, 6, 0, "Assets.PurchaseDate", _purchase);
        AddFormField(_labels, editor, 7, 0, "Assets.Cost", _cost);
        AddFormField(_labels, editor, 8, 0, "Assets.Salvage", _salvage);
        AddFormField(_labels, editor, 9, 0, "Assets.LifeYears", _life);
        AddFormField(_labels, editor, 10, 0, "Assets.Method", _method);
        AddFormField(_labels, editor, 11, 0, "Assets.RatePercent", _rate);
        AddFormField(_labels, editor, 12, 0, "Assets.AssetAccount", _assetAccount);
        AddFormField(_labels, editor, 13, 0, "Assets.AccumulatedAccount", _accumulatedAccount);
        AddFormField(_labels, editor, 14, 0, "Assets.ExpenseAccount", _expenseAccount);
        AddFormField(_labels, editor, 15, 0, "Assets.Accumulated", _accumulated);
        AddFormField(_labels, editor, 16, 0, "Assets.BookValue", _bookValue);
        AddFormField(_labels, editor, 17, 0, "Assets.Notes", _notes);
        AddFormField(_labels, editor, 18, 0, "Assets.AcquisitionAccount", _acquisitionAccount);
        AddFormField(_labels, editor, 19, 0, "Assets.DisposalProceeds", _disposalProceeds);
        AddFormField(_labels, editor, 20, 0, "Assets.DisposalAccount", _disposalAccount);
        AddFormField(_labels, editor, 21, 0, "Assets.Branch", _branch);
        AddFormField(_labels, editor, 22, 0, "Assets.CostCenter", _costCenter);
        AddFormField(_labels, editor, 23, 0, "Assets.Custodian", _custodian);
        AddFormField(_labels, editor, 24, 0, "Assets.AssetClass", _assetClass);
        // Every account side field is a self-searching field (type part
        // of the code/name, multi-part any order; Enter opens search),
        // never a bare code box the user must guess into.
        foreach (var field in new[] { _assetAccount, _accumulatedAccount, _expenseAccount, _acquisitionAccount, _disposalAccount })
            AttachAccountSearch(field);
        // Enter in the code field searches the register: a matching
        // asset row is selected/highlighted and loaded; no match
        // leaves the typed code for a new asset.
        _code.PreviewKeyDown += (_, e) => SearchAssetField(_code, e);
        _name.PreviewKeyDown += (_, e) => SearchAssetField(_name, e);
        _accumulated.IsReadOnly = true;
        _bookValue.IsReadOnly = true;
        SetMethodItems(DepreciationMethods.StraightLine);
        SetKindItems(AssetKinds.Fixed);
        SetStatusItems(AssetStatuses.Active, includeDisposed: false);
        _assetAccount.Text = AssetDepreciation.DefaultAssetAccount;
        _accumulatedAccount.Text = AssetDepreciation.DefaultAccumulatedAccount;
        _expenseAccount.Text = AssetDepreciation.DefaultExpenseAccount;
        _purchase.SelectedDate = AppClock.Today;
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
        // Lower table (Man's shape): one row per asset — name, cost at
        // purchase, depreciation of the last four calendar years
        // (2023, 2024, 2025, 2026 in 2026), accumulated, book value.
        var currentYear = AppClock.Today.Year;
        _scheduleGrid.Columns.Add(TextCol("Assets.Name", nameof(AssetSchedulePivotRow.Name), 200));
        _scheduleGrid.Columns.Add(TextCol("Assets.CostAtPurchase", nameof(AssetSchedulePivotRow.Cost), 140, numeric: true));
        _scheduleGrid.Columns.Add(YearCol(currentYear - 3, nameof(AssetSchedulePivotRow.YearMinus3)));
        _scheduleGrid.Columns.Add(YearCol(currentYear - 2, nameof(AssetSchedulePivotRow.YearMinus2)));
        _scheduleGrid.Columns.Add(YearCol(currentYear - 1, nameof(AssetSchedulePivotRow.YearMinus1)));
        _scheduleGrid.Columns.Add(YearCol(currentYear, nameof(AssetSchedulePivotRow.YearCurrent)));
        _scheduleGrid.Columns.Add(TextCol("Assets.Accumulated", nameof(AssetSchedulePivotRow.Accumulated), 170, numeric: true));
        _scheduleGrid.Columns.Add(TextCol("Assets.BookValue", nameof(AssetSchedulePivotRow.BookValue), 140, numeric: true));
        Grid.SetRow(_scheduleGrid, 2);
        Grid.SetColumnSpan(_scheduleGrid, 2);
        content.Children.Add(_scheduleGrid);

        // Central serial number bar (owner rule): search-only
        // serial, last+1 preview on a new asset, first/prev-10/
        // prev/next/next-10/last arrows at the reading-direction
        // end — the BaseWin navigator every card carries.
        _nav = CreateCardNavigator<FixedAsset>(
            async () => _service is { } service
                ? (await service.GetAllAsync(CurrentCompanyCode))
                    .OrderBy(a => a.Code, StringComparer.OrdinalIgnoreCase).ToList()
                : throw new InvalidOperationException(T("Assets.ServiceUnavailable")),
            asset => asset.Id, asset => asset.Code, () => _selectedId,
            async asset =>
            {
                var row = _assets.FirstOrDefault(a => a.Id == asset.Id);
                if (row is null)
                {
                    await RefreshAsync();
                    row = _assets.FirstOrDefault(a => a.Id == asset.Id);
                }
                if (row is not null)
                {
                    _grid.SelectedItem = row;
                    _grid.ScrollIntoView(row);
                }
            });
        DockPanel.SetDock(_nav.Bar, Dock.Top);
        root.Children.Add(_nav.Bar);
        root.Children.Add(content);
        Content = root;
        ApplyLocalizedText();
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("Assets.Title");
        _assetsHeader.Text = T("Assets.Title");
        _scheduleHeader.Text = T("Assets.Schedule");
        foreach (var (label, key) in _labels)
            label.Text = T(key);
        foreach (var (column, key) in _headers)
            column.Header = T(key);
        foreach (var b in new[] { _newButton, _saveButton, _deleteButton, _postDepButton, _reverseDepButton, _acquireButton, _disposeButton, _reversePostingButton, _transferButton, _saveClassButton, _refreshButton, _closeButton })
            if (b.Tag is string key)
                b.Content = T(key);
        SetMethodItems(SelectedMethod());
        SetKindItems(SelectedKind());
        SetStatusItems(SelectedStatus(), includeDisposed: SelectedStatus() == AssetStatuses.Disposed);
        UpdateStatusBar();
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
            _classes.Clear();
            _classes.AddRange(await _service.GetAssetClassesAsync(CurrentCompanyCode));
            var selectedClass = (_assetClass.SelectedItem as AssetClass)?.Id;
            _assetClass.ItemsSource = null;
            _assetClass.ItemsSource = _classes;
            _assetClass.DisplayMemberPath = nameof(AssetClass.Code);
            _assetClass.SelectedItem = _classes.FirstOrDefault(c => c.Id == selectedClass);
            _assets.Clear();
            _assets.AddRange(rows.OrderBy(a => a.Code, StringComparer.OrdinalIgnoreCase));
            _grid.ItemsSource = null;
            _grid.ItemsSource = _assets;
            await RefreshSchedulePivotAsync();
            if (_selectedId is Guid selected)
            {
                var row = _assets.FirstOrDefault(a => a.Id == selected);
                if (row is not null)
                {
                    _grid.SelectedItem = row;
                    _grid.ScrollIntoView(row);
                }
            }
            UpdateStatusBar();
            _ = _nav?.RefreshAsync();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AssetWin.RefreshAsync");
            DlgSvc.Error(this, ex.Message, Title);
        }
    }

    private void OnAssetSelected()
    {
        if (_grid.SelectedItem is not FixedAsset asset)
            return;
        _selectedId = asset.Id;
        _code.Text = asset.Code;
        _name.Text = asset.Name;
        _class.Text = asset.Class ?? string.Empty;
        SetKindItems(asset.Kind);
        _purchase.SelectedDate = asset.PurchaseDate.ToDateTime(TimeOnly.MinValue);
        _cost.Text = asset.Cost.ToString(CultureInfo.InvariantCulture);
        _salvage.Text = asset.SalvageValue.ToString(CultureInfo.InvariantCulture);
        _life.Text = asset.UsefulLifeYears.ToString(CultureInfo.InvariantCulture);
        SetMethodItems(asset.DepreciationMethod);
        _rate.Text = asset.DepreciationRatePercent?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        _assetAccount.Text = AssetDepreciation.AssetAccount(asset);
        _accumulatedAccount.Text = AssetDepreciation.AccumulatedAccount(asset);
        _expenseAccount.Text = AssetDepreciation.ExpenseAccount(asset);
        _location.Text = asset.Location ?? string.Empty;
        _branch.Text = asset.BranchCode ?? string.Empty;
        _costCenter.Text = asset.CostCenterCode ?? string.Empty;
        _custodian.Text = asset.Custodian ?? string.Empty;
        _assetClass.SelectedItem = _classes.FirstOrDefault(c => c.Id == asset.AssetClassId);
        // A disposed asset shows its status but Disposed is never a
        // save-time choice: it is reached only via Dispose.
        SetStatusItems(asset.Status, includeDisposed: asset.Status == AssetStatuses.Disposed);
        _acquisitionAccount.Text = asset.AcquisitionAccountCode ?? string.Empty;
        _disposalProceeds.Text = asset.DisposalProceeds?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        _disposalAccount.Text = asset.DisposalAccountCode ?? string.Empty;
        _notes.Text = asset.Notes ?? string.Empty;
        var today = DateOnly.FromDateTime(AppClock.Today);
        _accumulated.Text = AssetService.AccumulatedDepreciation(asset, today).ToString("N2", CultureInfo.CurrentCulture);
        _bookValue.Text = AssetService.BookValue(asset, today).ToString("N2", CultureInfo.CurrentCulture);
        UpdateStatusBar();
        _ = _nav?.RefreshAsync();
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
                Class = NullIfBlank(_class.Text),
                Kind = SelectedKind(),
                PurchaseDate = _purchase.SelectedDate.HasValue ? DateOnly.FromDateTime(_purchase.SelectedDate.Value) : DateOnly.FromDateTime(AppClock.Today),
                Cost = ParseDecimal(_cost.Text),
                SalvageValue = ParseDecimal(_salvage.Text),
                UsefulLifeYears = ParseInt(_life.Text),
                DepreciationMethod = SelectedMethod(),
                DepreciationRatePercent = string.IsNullOrWhiteSpace(_rate.Text) ? null : ParseDecimal(_rate.Text),
                AssetAccountCode = NullIfBlank(_assetAccount.Text),
                AccumulatedAccountCode = NullIfBlank(_accumulatedAccount.Text),
                ExpenseAccountCode = NullIfBlank(_expenseAccount.Text),
                Location = NullIfBlank(_location.Text),
                BranchCode = NullIfBlank(_branch.Text),
                CostCenterCode = NullIfBlank(_costCenter.Text),
                Custodian = NullIfBlank(_custodian.Text),
                AssetClassId = (_assetClass.SelectedItem as AssetClass)?.Id,
                Status = SelectedStatus(),
                AcquisitionAccountCode = NullIfBlank(_acquisitionAccount.Text),
                DisposalProceeds = string.IsNullOrWhiteSpace(_disposalProceeds.Text) ? null : ParseDecimal(_disposalProceeds.Text),
                DisposalAccountCode = NullIfBlank(_disposalAccount.Text),
                Notes = NullIfBlank(_notes.Text)
            };
            await _service.SaveAsync(CurrentCompanyCode, asset, CurrentUserId);
            _selectedId = asset.Id;
            DlgSvc.Info(this, T("Assets.Saved"), Title);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AssetWin.SaveAsync");
            DlgSvc.Error(this, ex.Message, Title);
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
                CurrentCompanyCode, _selectedId.Value, DateOnly.FromDateTime(AppClock.Today), CurrentUserId);
            DlgSvc.Info(this, journalNo is null ? T("Assets.DepreciationNone") : T("Assets.DepreciationPosted").Replace("{0}", journalNo, StringComparison.Ordinal), Title);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AssetWin.PostDepreciationAsync");
            DlgSvc.Error(this, ex.Message, Title);
        }
    }

    /// <summary>Reverses the selected asset's latest posted
    /// depreciation run through AssetService: a linked compensating
    /// journal at the original entry's exact amounts, with the
    /// mandatory reason recorded in the journal audit trail. The
    /// reversal journal document number is shown to the user.</summary>
    private async Task ReverseDepreciationAsync()
    {
        try
        {
            if (_service is null || !_selectedId.HasValue)
                return;
            if (!AppHost.Permissions.Has(PermCat.Assets.Update))
                throw new InvalidOperationException(T("Assets.PermissionDenied"));
            var reason = PromptReason();
            if (string.IsNullOrWhiteSpace(reason))
                return;
            var journalNo = await _service.ReverseDepreciationAsync(
                CurrentCompanyCode, _selectedId.Value, reason, CurrentUserId);
            DlgSvc.Info(this, T("Assets.DepreciationReversed").Replace("{0}", journalNo, StringComparison.Ordinal), Title);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AssetWin.ReverseDepreciationAsync");
            DlgSvc.Error(this, ex.Message, Title);
        }
    }

    /// <summary>Posts the selected asset's acquisition journal
    /// (Dr fixed assets / Cr the acquisition-account field: payable,
    /// cash, bank, or opening equity) through AssetService.</summary>
    private async Task PostAcquisitionAsync()
    {
        try
        {
            if (_service is null || !_selectedId.HasValue)
                return;
            if (!AppHost.Permissions.Has(PermCat.Assets.Post))
                throw new InvalidOperationException(T("Assets.PermissionDenied"));
            var journalNo = await _service.PostAcquisitionAsync(
                CurrentCompanyCode, _selectedId.Value, _acquisitionAccount.Text.Trim(), CurrentUserId);
            DlgSvc.Info(this, T("Assets.AcquisitionPosted").Replace("{0}", journalNo, StringComparison.Ordinal), Title);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AssetWin.PostAcquisitionAsync");
            DlgSvc.Error(this, ex.Message, Title);
        }
    }

    /// <summary>Disposes the selected asset today for the proceeds
    /// in the editor fields; depreciation to today and the disposal
    /// journal post in one transaction through AssetService.</summary>
    private async Task DisposeAsync()
    {
        try
        {
            if (_service is null || !_selectedId.HasValue)
                return;
            if (!AppHost.Permissions.Has(PermCat.Assets.Post))
                throw new InvalidOperationException(T("Assets.PermissionDenied"));
            if (!DlgSvc.Confirm(this, T("Assets.DisposeConfirm"), Title))
                return;
            var journalNo = await _service.DisposeAsync(
                CurrentCompanyCode, _selectedId.Value, DateOnly.FromDateTime(AppClock.Today),
                ParseDecimal(_disposalProceeds.Text), _disposalAccount.Text.Trim(), CurrentUserId);
            DlgSvc.Info(this, T("Assets.DisposalPosted").Replace("{0}", journalNo, StringComparison.Ordinal), Title);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AssetWin.DisposeAsync");
            DlgSvc.Error(this, ex.Message, Title);
        }
    }

    /// <summary>Reverses the standing disposal (disposed asset) or
    /// acquisition (active asset) journal, with the mandatory
    /// reason recorded in the journal audit trail.</summary>
    private async Task ReversePostingAsync()
    {
        try
        {
            if (_service is null || !_selectedId.HasValue)
                return;
            if (!AppHost.Permissions.Has(PermCat.Assets.Post))
                throw new InvalidOperationException(T("Assets.PermissionDenied"));
            var asset = _assets.FirstOrDefault(a => a.Id == _selectedId.Value);
            var reason = PromptReason();
            if (string.IsNullOrWhiteSpace(reason))
                return;
            var journalNo = asset?.DisposalJournalId is not null
                ? await _service.ReverseDisposalAsync(CurrentCompanyCode, _selectedId.Value, reason, CurrentUserId)
                : await _service.ReverseAcquisitionAsync(CurrentCompanyCode, _selectedId.Value, reason, CurrentUserId);
            DlgSvc.Info(this, T("Assets.PostingReversed").Replace("{0}", journalNo, StringComparison.Ordinal), Title);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AssetWin.ReversePostingAsync");
            DlgSvc.Error(this, ex.Message, Title);
        }
    }

    /// <summary>Minimal modal prompt for the mandatory reversal
    /// reason (DocSearchWin pattern); null/blank cancels.</summary>
    private string? PromptReason()
    {
        var dialog = new Window
        {
            Title = T("Assets.ReverseDepreciation"),
            Width = 420,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Owner = this,
            FlowDirection = FlowDirection,
            ResizeMode = ResizeMode.NoResize
        };
        var panel = new StackPanel { Margin = new Thickness(12) };
        panel.Children.Add(new TextBlock
        {
            Text = T("Assets.ReverseDepreciationReason"),
            Margin = new Thickness(0, 0, 0, 4)
        });
        var box = new TextBox { Margin = new Thickness(0, 0, 0, 10) };
        panel.Children.Add(box);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        FlowAlign.End(buttons);
        var ok = new Button { Content = T("Common.OK"), MinWidth = 84, Margin = new Thickness(0, 0, 6, 0), IsDefault = true };
        var cancel = new Button { Content = T("Common.Cancel"), MinWidth = 84, IsCancel = true };
        ok.Click += (_, _) => dialog.DialogResult = true;
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        dialog.Content = panel;
        return dialog.ShowDialog() == true ? box.Text.Trim() : null;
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
            DlgSvc.Info(this, T("Assets.Deleted"), Title);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AssetWin.DeleteAsync");
            DlgSvc.Error(this, ex.Message, Title);
        }
    }


    /// <summary>Choosing an asset class fills the editor defaults
    /// (method, life, salvage % of cost, blank GL accounts) from the
    /// class card; typed values are never overwritten except method/life.</summary>
    private void ApplyClassDefaults()
    {
        if (_assetClass.SelectedItem is not AssetClass cls)
            return;
        _class.Text = cls.Code;
        SetMethodItems(cls.DepreciationMethod);
        _life.Text = cls.UsefulLifeYears.ToString(CultureInfo.InvariantCulture);
        var cost = ParseDecimal(_cost.Text);
        if (cost > 0 && ParseDecimal(_salvage.Text) == 0)
            _salvage.Text = decimal.Round(cost * cls.SalvagePct / 100m, 2).ToString(CultureInfo.InvariantCulture);
        if (string.IsNullOrWhiteSpace(_assetAccount.Text) && cls.AssetAccountCode is not null)
            _assetAccount.Text = cls.AssetAccountCode;
        if (string.IsNullOrWhiteSpace(_accumulatedAccount.Text) && cls.AccumulatedAccountCode is not null)
            _accumulatedAccount.Text = cls.AccumulatedAccountCode;
        if (string.IsNullOrWhiteSpace(_expenseAccount.Text) && cls.ExpenseAccountCode is not null)
            _expenseAccount.Text = cls.ExpenseAccountCode;
    }

    /// <summary>Saves the class card from the editor: code/name from the
    /// class field, depreciation defaults and accounts as shown.</summary>
    private async Task SaveClassAsync()
    {
        try
        {
            if (_service is null)
                throw new InvalidOperationException(T("Assets.ServiceUnavailable"));
            if (!AppHost.Permissions.Has(PermCat.Assets.Update))
                throw new InvalidOperationException(T("Assets.PermissionDenied"));
            var code = _class.Text.Trim();
            var existing = _classes.FirstOrDefault(c => string.Equals(c.Code, code, StringComparison.OrdinalIgnoreCase));
            var cost = ParseDecimal(_cost.Text);
            var salvagePct = cost > 0 ? decimal.Round(ParseDecimal(_salvage.Text) / cost * 100m, 2) : existing?.SalvagePct ?? 0m;
            var cls = new AssetClass
            {
                Id = existing?.Id ?? Guid.NewGuid(),
                Code = code,
                NameEn = existing?.NameEn ?? code,
                NameAr = existing?.NameAr,
                DepreciationMethod = SelectedMethod(),
                UsefulLifeYears = ParseInt(_life.Text),
                SalvagePct = salvagePct,
                AssetAccountCode = NullIfBlank(_assetAccount.Text),
                AccumulatedAccountCode = NullIfBlank(_accumulatedAccount.Text),
                ExpenseAccountCode = NullIfBlank(_expenseAccount.Text)
            };
            await _service.SaveAssetClassAsync(CurrentCompanyCode, cls, CurrentUserId);
            MessageBox.Show(this, T("Assets.Saved"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            await RefreshAsync();
            _assetClass.SelectedItem = _classes.FirstOrDefault(c => c.Id == cls.Id);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AssetWin.SaveClassAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>Transfers the selected asset to the location/branch/
    /// cost centre/custodian shown in the editor, logging the move.</summary>
    private async Task TransferAsync()
    {
        try
        {
            if (_service is null || !_selectedId.HasValue)
                throw new InvalidOperationException(T("Assets.SelectFirst"));
            if (!AppHost.Permissions.Has(PermCat.Assets.Update))
                throw new InvalidOperationException(T("Assets.PermissionDenied"));
            await _service.TransferAsync(CurrentCompanyCode, _selectedId.Value,
                NullIfBlank(_location.Text), NullIfBlank(_branch.Text),
                NullIfBlank(_costCenter.Text), NullIfBlank(_custodian.Text),
                DateOnly.FromDateTime(AppClock.Today),
                NullIfBlank(_notes.Text), CurrentUserId);
            MessageBox.Show(this, T("Assets.Saved"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AssetWin.TransferAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ClearEditor()
    {
        _selectedId = null;
        _grid.SelectedItem = null;
        _code.Clear();
        _name.Clear();
        _class.Clear();
        SetKindItems(AssetKinds.Fixed);
        _purchase.SelectedDate = AppClock.Today;
        _cost.Clear();
        _salvage.Clear();
        _life.Clear();
        SetMethodItems(DepreciationMethods.StraightLine);
        _rate.Clear();
        _assetAccount.Text = AssetDepreciation.DefaultAssetAccount;
        _accumulatedAccount.Text = AssetDepreciation.DefaultAccumulatedAccount;
        _expenseAccount.Text = AssetDepreciation.DefaultExpenseAccount;
        _location.Clear();
        SetStatusItems(AssetStatuses.Active, includeDisposed: false);
        _notes.Clear();
        _accumulated.Clear();
        _bookValue.Clear();
        _acquisitionAccount.Clear();
        _disposalProceeds.Clear();
        _disposalAccount.Clear();
        _branch.Clear();
        _costCenter.Clear();
        _custodian.Clear();
        _assetClass.SelectedItem = null;
        UpdateStatusBar();
        _ = _nav?.RefreshAsync();
    }

    /// <summary>Code and name fields search the register themselves:
    /// typing part of the code or name (multi-part, any order) and
    /// Enter selects/highlights the matching asset row and loads it;
    /// no match leaves the typed text for a new asset.</summary>
    private void SearchAssetField(TextBox field, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Return))
            return;
        var query = field.Text.Trim();
        if (query.Length == 0)
            return;
        var match = _assets.FirstOrDefault(a =>
                string.Equals(a.Code, query, StringComparison.OrdinalIgnoreCase)
                || string.Equals(a.Name, query, StringComparison.OrdinalIgnoreCase))
            ?? _assets
                .Select(a => (Asset: a, Score: LookupSearch.MatchScore($"{a.Code} {a.Name}", query, a.Code)))
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score)
                .Select(x => x.Asset)
                .FirstOrDefault();
        e.Handled = true; // no match: stay, never fire a default
        if (match == null)
            return;
        _grid.SelectedItem = match;
        _grid.ScrollIntoView(match);
        if (_grid.Columns.Count > 0)
            _grid.CurrentCell = new DataGridCellInfo(match, _grid.Columns[0]);
        _grid.Focus();
    }

    private string SelectedKind()
        => (_kind.SelectedItem as ComboBoxItem)?.Tag as string ?? AssetKinds.Fixed;

    private void SetKindItems(string selected)
    {
        _kind.ItemsSource = new[]
        {
            new ComboBoxItem { Content = T("Assets.KindFixed"), Tag = AssetKinds.Fixed },
            new ComboBoxItem { Content = T("Assets.KindIntangible"), Tag = AssetKinds.Intangible }
        };
        _kind.SelectedItem = _kind.Items.Cast<ComboBoxItem>()
            .FirstOrDefault(i => (string)i.Tag == selected) ?? _kind.Items[0];
    }

    private string SelectedMethod()
        => (_method.SelectedItem as ComboBoxItem)?.Tag as string ?? DepreciationMethods.StraightLine;

    private string SelectedStatus()
        => (_status.SelectedItem as ComboBoxItem)?.Tag as string ?? AssetStatuses.Active;

    private void SetMethodItems(string selected)
    {
        _method.ItemsSource = new[]
        {
            new ComboBoxItem { Content = T("Assets.MethodStraightLine"), Tag = DepreciationMethods.StraightLine },
            new ComboBoxItem { Content = T("Assets.MethodDecliningBalance"), Tag = DepreciationMethods.DecliningBalance }
        };
        _method.SelectedItem = _method.Items.Cast<ComboBoxItem>()
            .FirstOrDefault(i => (string)i.Tag == selected) ?? _method.Items[0];
    }

    private void SetStatusItems(string selected, bool includeDisposed)
    {
        var items = new List<ComboBoxItem>
        {
            new() { Content = T("Assets.StatusActive"), Tag = AssetStatuses.Active },
            new() { Content = T("Assets.StatusFullyDepreciated"), Tag = AssetStatuses.FullyDepreciated }
        };
        if (includeDisposed)
            items.Add(new ComboBoxItem { Content = T("Assets.StatusDisposed"), Tag = AssetStatuses.Disposed });
        _status.ItemsSource = items;
        _status.SelectedItem = items.FirstOrDefault(i => (string)i.Tag == selected) ?? items[0];
    }

    private void AttachAccountSearch(TextBox field)
    {
        _accountSuggests.Add(new LookupSuggest<AccRepo.AccRec>(
            field,
            query => Task.Run<IReadOnlyList<AccRepo.AccRec>>(() =>
            {
                _accountCache ??= AccRepo.LoadAll()
                    .Where(account => string.Equals(account.PostingMode, "Postable", StringComparison.OrdinalIgnoreCase)
                        && string.Equals(account.Status, "Active", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                return LookupSearch.Rank(
                    _accountCache, query,
                    account => $"{account.Code} {account.Name} {account.NameEn}",
                    account => account.Code, take: 8);
            }),
            AccRepo.FormatAccountDisplay,
            account => field.Text = account.Code,
            query => ContextSearch.Account(this, query, account => field.Text = account.Code)));
    }

    /// <summary>Lower pivot from the persisted schedule: every asset,
    /// cost at purchase, depreciation of current-3..current calendar
    /// years, accumulated through the current year, book value.</summary>
    private async Task RefreshSchedulePivotAsync()
    {
        _schedule.Clear();
        if (_service is not null)
        {
            var stored = await _service.GetSchedulesAsync(CurrentCompanyCode);
            var currentYear = AppClock.Today.Year;
            foreach (var asset in _assets)
            {
                var byYear = stored.Where(r => r.AssetId == asset.Id)
                    .ToDictionary(r => r.CalendarYear);
                decimal YearDepreciation(int year)
                    => byYear.TryGetValue(year, out var row) ? row.Depreciation : 0m;
                var accumulated = byYear
                    .Where(kv => kv.Key <= currentYear)
                    .OrderBy(kv => kv.Key)
                    .Select(kv => kv.Value.Accumulated)
                    .LastOrDefault();
                _schedule.Add(new AssetSchedulePivotRow(
                    asset.Name, asset.Cost,
                    YearDepreciation(currentYear - 3), YearDepreciation(currentYear - 2),
                    YearDepreciation(currentYear - 1), YearDepreciation(currentYear),
                    accumulated, asset.Cost - accumulated));
            }
        }
        _scheduleGrid.ItemsSource = null;
        _scheduleGrid.ItemsSource = _schedule;
    }

    private static DataGridTextColumn YearCol(int year, string path)
    {
        var column = new DataGridTextColumn
        {
            Binding = new Binding(path) { StringFormat = "N2" },
            Width = new DataGridLength(120),
            Header = year.ToString(CultureInfo.InvariantCulture),
            ElementStyle = CenterAlignStyle
        };
        return column;
    }

    private sealed record AssetSchedulePivotRow(
        string Name, decimal Cost, decimal YearMinus3, decimal YearMinus2,
        decimal YearMinus1, decimal YearCurrent, decimal Accumulated, decimal BookValue);

    private void UpdateStatusBar()
    {
        var today = DateOnly.FromDateTime(AppClock.Today);
        var totalCost = _assets.Sum(a => a.Cost);
        var totalBook = _assets.Sum(a => AssetService.BookValue(a, today));
        var totalAccumulated = _assets.Sum(a => a.AccumulatedToday);
        var perAccount = string.Join(" · ", _assets
            .GroupBy(a => AssetDepreciation.AccumulatedAccount(a))
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => $"{g.Key}: {g.Sum(a => a.AccumulatedToday):N2}"));
        _statusBar.Text = $"{_assets.Count} · {T("Assets.Cost")}: {totalCost:N2} · {T("Assets.Accumulated")}: {totalAccumulated:N2}"
            + (perAccount.Length > 0 ? $" ({perAccount})" : string.Empty)
            + $" · {T("Assets.BookValue")}: {totalBook:N2}";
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
