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
    private readonly Button _newButton = new();
    private readonly Button _saveButton = new();
    private readonly Button _deleteButton = new();
    private readonly Button _postDepButton = new();
    private readonly Button _reverseDepButton = new();
    private readonly Button _acquireButton = new();
    private readonly Button _disposeButton = new();
    private readonly Button _reversePostingButton = new();
    private readonly TextBox _acquisitionAccount = new();
    private readonly TextBox _disposalProceeds = new();
    private readonly TextBox _disposalAccount = new();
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
        StyleButton(_postDepButton, "Assets.PostDepreciation");
        StyleButton(_reverseDepButton, "Assets.ReverseDepreciation");
        StyleButton(_acquireButton, "Assets.PostAcquisition");
        StyleButton(_disposeButton, "Assets.Dispose");
        StyleButton(_reversePostingButton, "Assets.ReversePosting");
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
        _refreshButton.Click += async (_, _) => await RefreshAsync();
        _closeButton.Click += (_, _) => Close();
        foreach (var b in new[] { _newButton, _saveButton, _deleteButton, _postDepButton, _reverseDepButton, _acquireButton, _disposeButton, _reversePostingButton, _refreshButton, _closeButton })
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
        AddFormField(_labels, editor, 13, 0, "Assets.AcquisitionAccount", _acquisitionAccount);
        AddFormField(_labels, editor, 14, 0, "Assets.DisposalProceeds", _disposalProceeds);
        AddFormField(_labels, editor, 15, 0, "Assets.DisposalAccount", _disposalAccount);
        // Enter in the code field searches the register: a matching
        // asset row is selected/highlighted and loaded; no match
        // leaves the typed code for a new asset.
        _code.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Return))
                return;
            var query = _code.Text.Trim();
            if (query.Length == 0)
                return;
            var match = _assets.FirstOrDefault(a =>
                    string.Equals(a.Code, query, StringComparison.OrdinalIgnoreCase))
                ?? _assets.FirstOrDefault(a =>
                    LookupSearch.MatchScore($"{a.Code} {a.Name}", query, a.Code) > 0);
            if (match == null)
                return;
            e.Handled = true;
            _grid.SelectedItem = match;
            _grid.ScrollIntoView(match);
            if (_grid.Columns.Count > 0)
                _grid.CurrentCell = new DataGridCellInfo(match, _grid.Columns[0]);
            _grid.Focus();
        };
        _accumulated.IsReadOnly = true;
        _bookValue.IsReadOnly = true;
        _method.ItemsSource = DepreciationMethods.All;
        _method.SelectedItem = DepreciationMethods.StraightLine;
        _status.ItemsSource = new[] { AssetStatuses.Active, AssetStatuses.FullyDepreciated };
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
        foreach (var b in new[] { _newButton, _saveButton, _deleteButton, _postDepButton, _reverseDepButton, _acquireButton, _disposeButton, _reversePostingButton, _refreshButton, _closeButton })
            if (b.Tag is string key)
                b.Content = T(key);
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
            _assets.Clear();
            _assets.AddRange(rows.OrderBy(a => a.Code, StringComparer.OrdinalIgnoreCase));
            _grid.ItemsSource = null;
            _grid.ItemsSource = _assets;
            UpdateStatusBar();
            _ = _nav?.RefreshAsync();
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
        // A disposed asset shows its status but Disposed is never a
        // save-time choice: it is reached only via Dispose.
        _status.ItemsSource = asset.Status == AssetStatuses.Disposed
            ? AssetStatuses.All
            : new[] { AssetStatuses.Active, AssetStatuses.FullyDepreciated };
        _status.SelectedItem = asset.Status;
        _acquisitionAccount.Text = asset.AcquisitionAccountCode ?? string.Empty;
        _disposalProceeds.Text = asset.DisposalProceeds?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        _disposalAccount.Text = asset.DisposalAccountCode ?? string.Empty;
        _notes.Text = asset.Notes ?? string.Empty;
        var today = DateOnly.FromDateTime(DateTime.Today);
        _accumulated.Text = AssetService.AccumulatedDepreciation(asset, today).ToString("N2", CultureInfo.CurrentCulture);
        _bookValue.Text = AssetService.BookValue(asset, today).ToString("N2", CultureInfo.CurrentCulture);
        _schedule.Clear();
        _schedule.AddRange(AssetService.BuildSchedule(asset));
        _scheduleGrid.ItemsSource = null;
        _scheduleGrid.ItemsSource = _schedule;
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
                Category = NullIfBlank(_category.Text),
                PurchaseDate = _purchase.SelectedDate.HasValue ? DateOnly.FromDateTime(_purchase.SelectedDate.Value) : DateOnly.FromDateTime(DateTime.Today),
                Cost = ParseDecimal(_cost.Text),
                SalvageValue = ParseDecimal(_salvage.Text),
                UsefulLifeYears = ParseInt(_life.Text),
                DepreciationMethod = _method.SelectedItem as string ?? DepreciationMethods.StraightLine,
                Location = NullIfBlank(_location.Text),
                Status = _status.SelectedItem as string ?? AssetStatuses.Active,
                AcquisitionAccountCode = NullIfBlank(_acquisitionAccount.Text),
                DisposalProceeds = string.IsNullOrWhiteSpace(_disposalProceeds.Text) ? null : ParseDecimal(_disposalProceeds.Text),
                DisposalAccountCode = NullIfBlank(_disposalAccount.Text),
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
            MessageBox.Show(this,
                T("Assets.DepreciationReversed").Replace("{0}", journalNo, StringComparison.Ordinal),
                Title, MessageBoxButton.OK, MessageBoxImage.Information);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AssetWin.ReverseDepreciationAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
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
            MessageBox.Show(this,
                T("Assets.AcquisitionPosted").Replace("{0}", journalNo, StringComparison.Ordinal),
                Title, MessageBoxButton.OK, MessageBoxImage.Information);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AssetWin.PostAcquisitionAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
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
            if (MessageBox.Show(this, T("Assets.DisposeConfirm"), Title,
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
            var journalNo = await _service.DisposeAsync(
                CurrentCompanyCode, _selectedId.Value, DateOnly.FromDateTime(DateTime.Today),
                ParseDecimal(_disposalProceeds.Text), _disposalAccount.Text.Trim(), CurrentUserId);
            MessageBox.Show(this,
                T("Assets.DisposalPosted").Replace("{0}", journalNo, StringComparison.Ordinal),
                Title, MessageBoxButton.OK, MessageBoxImage.Information);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AssetWin.DisposeAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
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
            MessageBox.Show(this,
                T("Assets.PostingReversed").Replace("{0}", journalNo, StringComparison.Ordinal),
                Title, MessageBoxButton.OK, MessageBoxImage.Information);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AssetWin.ReversePostingAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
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
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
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
        UpdateStatusBar();
        _ = _nav?.RefreshAsync();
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
