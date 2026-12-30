using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ShouTech.App.Services;
using ShouTech.Domain.Entities;

namespace ShouTech.App.Views;

/// <summary>
/// Cost center card (ribbon chunk B): fully persisted through
/// <see cref="ShouTech.Application.Services.MasterCardService"/>. Load by code,
/// save (insert/update), guarded delete, parent lookup from the company's cost
/// centers, and live debit/credit/balance from posted journal lines. Actions
/// live in the Explorer-style bottom command bar.
/// </summary>
public sealed class CcCard : BaseWin
{
    protected override string? ScheduleTintName => "Flint";
    private readonly TextBox _txtCode = new();
    private readonly ComboBox _cbParent = new();
    private readonly TextBox _txtNameAr = new();
    private readonly TextBox _txtNameEn = new();
    private readonly TextBox _txtLevel = new() { Text = "1", IsReadOnly = true };
    private readonly TextBox _txtNotes = new();
    private readonly CheckBox _chkGroup = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _chkActive = new() { VerticalAlignment = VerticalAlignment.Center, IsChecked = true };

    private readonly TextBlock _lblDr = new();
    private readonly TextBlock _lblCr = new();
    private readonly TextBlock _lblBal = new();

    private readonly TextBox _txtExpenseAccount = new() { IsReadOnly = true };
    private readonly TextBox _txtRevenueAccount = new() { IsReadOnly = true };
    private readonly Button _btnNew = new();
    private readonly Button _btnEdit = new();
    private readonly Button _btnDelete = new();
    private readonly Button _btnSave = new();
    private readonly Button _btnCancel = new();
    private readonly Button _btnClose = new();

    private readonly List<CostCenter> _parents = new();
    private Guid? _loadedId;
    private CardSerialNavigator<CostCenter>? _nav;
    private Guid? _presetParentId;

    /// <summary>When set before the window loads, the new card starts under this parent cost center.</summary>
    public Guid? InitialParentId
    {
        get => _presetParentId;
        set => _presetParentId = value;
    }

    public CcCard()
    {
        Width = 630;
        Height = 416;
        MinWidth = 620;
        MinHeight = 384;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        BuildUi();
        ApplyLocalizedText();
        ResetCard();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.Has(PermCat.Accounting.CostCenterView))
        {
            MessageBox.Show(this, T("MasterCards.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
            return;
        }
        await RefreshParentsAsync();
        if (_presetParentId.HasValue)
            SelectParent(_presetParentId.Value);
        _ = _nav?.RefreshAsync();
    }

    /// <summary>Loads the cost center with the given code into the card (used by CcListWin).</summary>
    public async Task LoadByCodeAsync(string code)
    {
        try
        {
            var service = AppHost.MasterCards;
            if (service is null)
            {
                MessageBox.Show(this, T("MasterCards.ServiceUnavailable"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            var center = await service.GetCostCenterByCodeAsync(CurrentCompanyCode, code);
            if (center is null)
            {
                MessageBox.Show(this, T("MasterCards.NotFound"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            await RefreshParentsAsync();
            ShowCenter(center);
            await RefreshBalanceAsync();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12) };

        var toolbar = new WrapPanel();
        FlowAlign.End(toolbar);
        // Program button order (Man 2026-12-25): New, Edit, Delete,
        // Save, Cancel, Close. Cards have no Preview/Print.
        StyleButton(_btnNew, "Common.New");
        StyleButton(_btnEdit, "Common.Edit");
        StyleButton(_btnDelete, "Common.Delete");
        StyleButton(_btnSave, "Common.Save");
        StyleButton(_btnCancel, "Common.Cancel");
        StyleButton(_btnClose, "Common.Close");

        _btnNew.Click += (_, _) => ResetCard();
        _btnEdit.Click += (_, _) => SetEditing(true);
        _btnDelete.Click += async (_, _) => await DeleteAsync();
        _btnSave.Click += async (_, _) => await SaveAsync();
        _btnCancel.Click += async (_, _) =>
        {
            if (_loadedId.HasValue && !string.IsNullOrWhiteSpace(_txtCode.Text))
                await LoadByCodeAsync(_txtCode.Text.Trim());
            else
                ResetCard();
        };
        _btnClose.Click += (_, _) => Close();

        foreach (var b in new[] { _btnNew, _btnEdit, _btnDelete, _btnSave, _btnCancel, _btnClose })
            toolbar.Children.Add(b);

        var actionBar = new Border
        {
            Child = toolbar,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 8, 0, 0),
            Margin = new Thickness(0, 8, 0, 0)
        };
        actionBar.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        DockPanel.SetDock(actionBar, Dock.Bottom);

        var metricsBorder = new Border
        {
            Margin = new Thickness(0, 10, 0, 0),
            Padding = new Thickness(12, 8, 12, 8),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6)
        };
        metricsBorder.SetResourceReference(Border.BackgroundProperty, "SurfaceSecondaryBrush");
        metricsBorder.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");

        _lblCr.Margin = new Thickness(24, 0, 0, 0);
        _lblBal.Margin = new Thickness(24, 0, 0, 0);
        var metricsPanel = new StackPanel { Orientation = Orientation.Horizontal };
        metricsPanel.Children.Add(_lblDr);
        metricsPanel.Children.Add(_lblCr);
        metricsPanel.Children.Add(_lblBal);
        metricsBorder.Child = metricsPanel;

        DockPanel.SetDock(metricsBorder, Dock.Bottom);
        root.Children.Add(metricsBorder);
        root.Children.Add(actionBar);

        // One shared column grid for the whole form (3 pairs), side labels,
        // field edges aligned across rows (Phenix rule).
        var form = CreateFormGrid(3);
        form.Margin = new Thickness(16);
        AddFormField(form, 0, 0, "CostCenter.Code", _txtCode);
        AddFormField(form, 0, 1, "CostCenter.ParentCode", _cbParent);
        AddFormField(form, 0, 2, "CostCenter.Level", _txtLevel);
        AddFormField(form, 1, 0, "CostCenter.NameAr", _txtNameAr);
        AddFormField(form, 1, 1, "CostCenter.NameEn", _txtNameEn, spanPairs: 2);
        _chkGroup.Content = T("MasterCards.IsGroup");
        _chkGroup.Tag = "MasterCards.IsGroup";
        _chkActive.Content = T("MasterCards.Active");
        _chkActive.Tag = "MasterCards.Active";
        AddFormElement(form, 2, 0, _chkGroup);
        AddFormElement(form, 2, 1, _chkActive);
        AddFormField(form, 3, 0, "CostCenter.ExpenseAccount", _txtExpenseAccount);
        AddFormField(form, 3, 1, "CostCenter.RevenueAccount", _txtRevenueAccount, spanPairs: 2);
        AddFormField(form, 4, 0, "CostCenter.Notes", _txtNotes, spanPairs: 3);

        _nav = CreateCardNavigator<CostCenter>(
            async () => AppHost.MasterCards is { } service
                ? await service.GetCostCentersAsync(CurrentCompanyCode)
                : throw new InvalidOperationException(T("MasterCards.ServiceUnavailable")),
            center => center.Id, center => center.Code, () => _loadedId,
            async center =>
            {
                await RefreshParentsAsync();
                ShowCenter(center);
                await RefreshBalanceAsync();
            });
        DockPanel.SetDock(_nav.Bar, Dock.Top);
        root.Children.Add(_nav.Bar);
        root.Children.Add(form);
        Content = root;
    }

    private async Task RefreshParentsAsync()
    {
        var service = AppHost.MasterCards;
        if (service is null)
            return;
        var all = await service.GetCostCentersAsync(CurrentCompanyCode);
        _parents.Clear();
        _parents.AddRange(all.Where(c => c.IsGroup));
        BindParentOptions();
    }

    // Parent combo shows code + localized name (never code alone):
    // Arabic UI prefers NameAr, every other language NameEn, each
    // falling back to the other so the row is never nameless.
    private sealed record ParentOption(CostCenter Item, string Display)
    {
        public override string ToString() => Display;
    }

    private static string ParentDisplay(CostCenter center)
    {
        var arabic = (App.CurrentLanguageCode ?? "en")
            .StartsWith("ar", StringComparison.OrdinalIgnoreCase);
        var name = arabic
            ? (string.IsNullOrWhiteSpace(center.NameAr) ? center.NameEn : center.NameAr)
            : (string.IsNullOrWhiteSpace(center.NameEn) ? center.NameAr : center.NameEn);
        return string.IsNullOrWhiteSpace(name)
            || string.Equals(name.Trim(), center.Code.Trim(), StringComparison.OrdinalIgnoreCase)
            ? center.Code
            : center.Code + " - " + name.Trim();
    }

    private void BindParentOptions()
    {
        var selected = (_cbParent.SelectedItem as ParentOption)?.Item.Id;
        _cbParent.ItemsSource = null;
        _cbParent.ItemsSource = _parents
            .Select(c => new ParentOption(c, ParentDisplay(c))).ToList();
        _cbParent.DisplayMemberPath = nameof(ParentOption.Display);
        if (selected.HasValue)
            SelectParent(selected.Value);
    }

    private void SelectParent(Guid parentId)
    {
        foreach (var item in _cbParent.Items.OfType<ParentOption>())
        {
            if (item.Item.Id == parentId)
            {
                _cbParent.SelectedItem = item;
                return;
            }
        }
    }

    private void ShowCenter(CostCenter center)
    {
        _loadedId = center.Id;
        _txtCode.Text = center.Code;
        _txtNameEn.Text = center.NameEn;
        _txtNameAr.Text = center.NameAr ?? string.Empty;
        _txtLevel.Text = center.Level.ToString(CultureInfo.InvariantCulture);
        _txtNotes.Text = center.Notes ?? string.Empty;
        _chkGroup.IsChecked = center.IsGroup;
        _chkActive.IsChecked = center.IsActive;
        _txtExpenseAccount.Text = center.ExpenseAccountCode ?? string.Empty;
        _txtRevenueAccount.Text = center.RevenueAccountCode ?? string.Empty;
        SetEditing(false);
        _cbParent.SelectedItem = null;
        if (center.ParentId.HasValue)
            SelectParent(center.ParentId.Value);
        _ = _nav?.RefreshAsync();
    }

    private async Task RefreshBalanceAsync()
    {
        var service = AppHost.MasterCards;
        if (service is null || string.IsNullOrWhiteSpace(_txtCode.Text))
        {
            UpdateBalances(0, 0);
            return;
        }
        var balance = await service.GetCostCenterBalanceAsync(CurrentCompanyCode, _txtCode.Text.Trim());
        UpdateBalances(balance.Debit, balance.Credit);
    }

    private async Task SaveAsync()
    {
        try
        {
            var service = AppHost.MasterCards
                ?? throw new InvalidOperationException(T("MasterCards.ServiceUnavailable"));
            if (!AppHost.Permissions.Has(PermCat.Accounting.CostCenterManage))
                throw new InvalidOperationException(T("MasterCards.PermissionDenied"));
            var center = new CostCenter
            {
                Id = _loadedId ?? Guid.NewGuid(),
                Code = _txtCode.Text.Trim(),
                NameEn = _txtNameEn.Text.Trim(),
                NameAr = string.IsNullOrWhiteSpace(_txtNameAr.Text) ? null : _txtNameAr.Text.Trim(),
                ParentId = (_cbParent.SelectedItem as ParentOption)?.Item.Id,
                IsGroup = _chkGroup.IsChecked == true,
                IsActive = _chkActive.IsChecked == true,
                Notes = string.IsNullOrWhiteSpace(_txtNotes.Text) ? null : _txtNotes.Text.Trim()
            };
            center.ExpenseAccountCode = NullIfBlank(_txtExpenseAccount.Text);
            center.RevenueAccountCode = NullIfBlank(_txtRevenueAccount.Text);
            await service.SaveCostCenterAsync(CurrentCompanyCode, center, CurrentUserId);
            _loadedId = center.Id;
            _txtExpenseAccount.Text = center.ExpenseAccountCode ?? string.Empty;
            _txtRevenueAccount.Text = center.RevenueAccountCode ?? string.Empty;
            SetEditing(false);
            _txtLevel.Text = center.Level.ToString(CultureInfo.InvariantCulture);
            MessageBox.Show(this, T("CostCenter.Saved"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            await RefreshParentsAsync();
            await RefreshBalanceAsync();
            _ = _nav?.RefreshAsync();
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
            var service = AppHost.MasterCards
                ?? throw new InvalidOperationException(T("MasterCards.ServiceUnavailable"));
            if (!_loadedId.HasValue)
                return;
            if (!AppHost.Permissions.Has(PermCat.Accounting.CostCenterManage))
                throw new InvalidOperationException(T("MasterCards.PermissionDenied"));
            if (!DlgSvc.ConfirmDestructive(this, T("Common.ConfirmDelete"), Title))
                return;
            await service.DeleteCostCenterAsync(CurrentCompanyCode, _loadedId.Value, CurrentUserId);
            MessageBox.Show(this, T("MasterCards.Deleted"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            ResetCard();
            await RefreshParentsAsync();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private void ResetCard()
    {
        _loadedId = null;
        _txtCode.Text = string.Empty;
        _txtNameAr.Text = string.Empty;
        _txtNameEn.Text = string.Empty;
        _txtLevel.Text = "1";
        _txtNotes.Text = string.Empty;
        _chkGroup.IsChecked = false;
        _chkActive.IsChecked = true;
        _txtExpenseAccount.Text = string.Empty;
        _txtRevenueAccount.Text = string.Empty;
        _cbParent.SelectedItem = null;
        SetEditing(true);
        UpdateBalances(0, 0);
        _ = _nav?.RefreshAsync();
    }

    private static string? NullIfBlank(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private void SetEditing(bool editing)
    {
        foreach (var box in new[] { _txtCode, _txtNameAr, _txtNameEn, _txtNotes })
            box.IsReadOnly = !editing;
        _cbParent.IsEnabled = editing;
        _chkGroup.IsEnabled = editing;
        _chkActive.IsEnabled = editing;
        _btnSave.IsEnabled = editing;
        _btnEdit.IsEnabled = !editing && _loadedId.HasValue;
        _btnDelete.IsEnabled = _loadedId.HasValue;
    }

    private void UpdateBalances(decimal debit, decimal credit)
    {
        _lblDr.Text = $"{T("CostCenter.Debit")}: {debit:N2}";
        _lblCr.Text = $"{T("CostCenter.Credit")}: {credit:N2}";
        var bal = debit - credit;
        _lblBal.Text = $"{T("CostCenter.Balance")}: {bal:N2}";
        _lblBal.FontWeight = FontWeights.Bold;
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("CostCenter.Title");
        _chkGroup.Content = T("MasterCards.IsGroup");
        _chkActive.Content = T("MasterCards.Active");
        if (_parents.Count > 0)
            BindParentOptions();
        RefreshLocalizedContent(Content as DependencyObject);
    }

    private static void RefreshLocalizedContent(DependencyObject? parent)
    {
        if (parent == null) return;
        // Nav-arrow buttons carry a localization key as Tag too, but
        // their content is the central chevron, never text.
        if (parent is Button button && button.Tag is string bKey && NavArrowOffset(bKey) is null)
            button.Content = T(bKey);
        if (parent is TextBlock tb && tb.Tag is string tKey)
            tb.Text = T(tKey);
        if (parent is CheckBox check && check.Tag is string cKey)
            check.Content = T(cKey);
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            RefreshLocalizedContent(VisualTreeHelper.GetChild(parent, i));
    }


    private static void StyleButton(Button btn, string key)
    {
        btn.Content = T(key);
        btn.Margin = new Thickness(0, 0, 8, 0);
        btn.MinWidth = VisuId.ButtonMinWidth;
        btn.Tag = key;
        btn.SetResourceReference(StyleProperty, "VisuButtonStyle");
    }
}
