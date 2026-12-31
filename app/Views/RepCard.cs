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
/// Sales representative card (ribbon chunk B): fully persisted through
/// <see cref="ShouTech.Application.Services.MasterCardService"/> — code, names,
/// phone, commission %, target amount and group (from sales_rep_groups).
/// Load by code, save (insert/update), delete. Bottom command bar.
/// </summary>
public sealed class RepCard : BaseWin, IInfoContextProvider
{
    protected override string? ScheduleTintName => "Grove";
    private readonly TextBox _txtCode = new();
    private readonly TextBox _txtNameEn = new();
    private readonly TextBox _txtNameAr = new();
    private readonly TextBox _txtPhone = new();
    private readonly TextBox _txtComm = new() { Text = "0" };
    private readonly TextBox _txtTarget = new() { Text = "0.00" };
    private readonly ComboBox _cbGroup = new();
    private readonly TextBox _txtGlAccount = new();
    private readonly TextBox _txtMobile = new();
    private readonly TextBox _txtEmail = new();
    private readonly TextBox _txtAddress = new();
    private readonly ComboBox _cbCommType = new();
    private readonly TextBox _txtBranch = new();
    private readonly TextBox _txtBarcode = new();
    private readonly TextBox _txtCurrency = new();
    private readonly TextBox _txtCreditLimit = new() { Text = "0.00" };
    private readonly TextBox _txtLinkedUser = new();
    private readonly TextBox _txtSupervisor = new();
    private readonly TextBox _txtCostCenter = new();
    private readonly CheckBox _chkActive = new() { VerticalAlignment = VerticalAlignment.Center, IsChecked = true };

    private readonly Button _btnLoad = new();
    private readonly Button _btnNew = new();
    private readonly Button _btnSave = new();
    private readonly Button _btnDelete = new();
    private readonly Button _btnClose = new();

    private readonly TextBlock _lblSummary = new();

    private readonly List<SalesRepGroup> _groups = new();
    private Guid? _loadedId;
    private CardSerialNavigator<SalesRep>? _nav;

    // Global Information Window provider (INFO_WINDOW_STUDY): the
    // card's loaded sales rep, resolved by code.
    public InfoRef? CurrentInfoRef
        => _loadedId is not null && !string.IsNullOrWhiteSpace(_txtCode.Text)
            ? new InfoRef(InfoKind.SalesRep, Code: _txtCode.Text.Trim())
            : null;

    public InfoContext? CurrentInfoContext => null;

    public RepCard()
    {
        Width = 650;
        Height = 560;
        MinWidth = 600;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        BuildUi();
        ApplyLocalizedText();
        ResetCard();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.Has(PermCat.Representatives.View))
        {
            DlgSvc.Warning(this, T("MasterCards.PermissionDenied"), Title);
            Close();
            return;
        }
        await RefreshGroupsAsync();
        _ = _nav?.RefreshAsync();
    }

    /// <summary>Loads the sales rep with the given code into the card.</summary>
    public async Task LoadByCodeAsync(string code)
    {
        try
        {
            var service = AppHost.MasterCards;
            if (service is null)
            {
                DlgSvc.Warning(this, T("MasterCards.ServiceUnavailable"), Title);
                return;
            }
            var rep = await service.GetSalesRepByCodeAsync(CurrentCompanyCode, code);
            if (rep is null)
            {
                DlgSvc.Info(this, T("MasterCards.NotFound"), Title);
                return;
            }
            await RefreshGroupsAsync();
            ShowRep(rep);
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(10) };

        var toolbar = new WrapPanel();
        FlowAlign.End(toolbar);
        StyleButton(_btnLoad, "MasterCards.Load");
        StyleButton(_btnNew, "Common.New");
        StyleButton(_btnSave, "Common.Save");
        StyleButton(_btnDelete, "Common.Delete");
        StyleButton(_btnClose, "Common.Close");
        _btnClose.Click += (_, _) => Close();
        // Enter in the code field loads that rep (owner search rule).
        AttachEnterAction(_txtCode, () => _ = LoadByCodeAsync(_txtCode.Text.Trim()));

        _btnLoad.Click += async (_, _) => await LoadByCodeAsync(_txtCode.Text.Trim());
        _btnNew.Click += (_, _) => ResetCard();
        _btnSave.Click += async (_, _) => await SaveAsync();
        _btnDelete.Click += async (_, _) => await DeleteAsync();

        foreach (var b in new[] { _btnLoad, _btnNew, _btnSave, _btnDelete, _btnClose })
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
            Margin = new Thickness(0, 8, 0, 0),
            Padding = new Thickness(10, 6, 10, 6),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6)
        };
        metricsBorder.SetResourceReference(Border.BackgroundProperty, "SurfaceSecondaryBrush");
        metricsBorder.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        metricsBorder.Child = _lblSummary;
        _lblSummary.FontWeight = FontWeights.Bold;

        DockPanel.SetDock(metricsBorder, Dock.Bottom);
        // Dock order: the action bar is added first so it sits at
        // the very bottom, metrics above it (layout rule).
        root.Children.Add(actionBar);
        root.Children.Add(metricsBorder);

        // One shared column grid for the whole form (3 pairs), side labels,
        // field edges aligned across rows (Phenix rule).
        var form = CreateFormGrid(3);
        form.Margin = new Thickness(16);
        AddFormField(form, 0, 0, "SalesRepCard.Code", _txtCode);
        AddFormField(form, 0, 1, "SalesRepCard.Name", _txtNameEn);
        AddFormField(form, 0, 2, "SalesRepCard.Phone", _txtPhone);
        AddFormField(form, 1, 0, "MasterCards.NameAr", _txtNameAr, spanPairs: 2);
        AddFormField(form, 1, 2, "MasterCards.Group", _cbGroup);
        AddFormField(form, 2, 0, "SalesRepCard.Commission", _txtComm);
        AddFormField(form, 2, 1, "SalesRepCard.Target", _txtTarget);
        _chkActive.Content = T("MasterCards.Active");
        _chkActive.Tag = "MasterCards.Active";
        AddFormElement(form, 2, 2, _chkActive);
        AddFormField(form, 3, 0, "SalesRepCard.GlAccount", _txtGlAccount);
        AddFormField(form, 3, 1, "SalesRepCard.Mobile", _txtMobile);
        AddFormField(form, 3, 2, "SalesRepCard.Email", _txtEmail);
        AddFormField(form, 4, 0, "SalesRepCard.Address", _txtAddress, spanPairs: 2);
        AddFormField(form, 4, 2, "SalesRepCard.CommissionType", _cbCommType);
        AddFormField(form, 5, 0, "SalesRepCard.Branch", _txtBranch);
        AddFormField(form, 5, 1, "SalesRepCard.Barcode", _txtBarcode);
        AddFormField(form, 5, 2, "SalesRepCard.Currency", _txtCurrency);
        AddFormField(form, 6, 0, "SalesRepCard.CreditLimit", _txtCreditLimit);
        AddFormField(form, 6, 1, "SalesRepCard.LinkedUser", _txtLinkedUser);
        AddFormField(form, 6, 2, "SalesRepCard.Supervisor", _txtSupervisor);
        AddFormField(form, 7, 0, "SalesRepCard.CostCenter", _txtCostCenter);
        BindCommTypes("Percent");

        _nav = CreateCardNavigator<SalesRep>(
            async () => AppHost.MasterCards is { } service
                ? await service.GetSalesRepsAsync(CurrentCompanyCode)
                : throw new InvalidOperationException(T("MasterCards.ServiceUnavailable")),
            rep => rep.Id, rep => rep.Code, () => _loadedId,
            async rep => { await RefreshGroupsAsync(); ShowRep(rep); });
        DockPanel.SetDock(_nav.Bar, Dock.Top);
        root.Children.Add(_nav.Bar);
        root.Children.Add(form);
        Content = root;
    }

    private async Task RefreshGroupsAsync()
    {
        var service = AppHost.MasterCards;
        if (service is null)
            return;
        var groups = await service.GetSalesRepGroupsAsync(CurrentCompanyCode);
        _groups.Clear();
        _groups.AddRange(groups);
        BindGroupOptions();
    }

    // Group combo shows code + localized name (never code alone).
    private sealed record GroupOption(SalesRepGroup Item, string Display)
    {
        public override string ToString() => Display;
    }

    private static string GroupDisplay(SalesRepGroup group)
    {
        var arabic = (App.CurrentLanguageCode ?? "en")
            .StartsWith("ar", StringComparison.OrdinalIgnoreCase);
        var name = arabic
            ? (string.IsNullOrWhiteSpace(group.NameAr) ? group.NameEn : group.NameAr)
            : (string.IsNullOrWhiteSpace(group.NameEn) ? group.NameAr : group.NameEn);
        return string.IsNullOrWhiteSpace(name)
            || string.Equals(name.Trim(), group.Code.Trim(), StringComparison.OrdinalIgnoreCase)
            ? group.Code
            : group.Code + " - " + name.Trim();
    }

    private void BindGroupOptions()
    {
        var selected = (_cbGroup.SelectedItem as GroupOption)?.Item.Id;
        _cbGroup.ItemsSource = null;
        _cbGroup.ItemsSource = _groups
            .Select(g => new GroupOption(g, GroupDisplay(g))).ToList();
        _cbGroup.DisplayMemberPath = nameof(GroupOption.Display);
        if (selected.HasValue)
            SelectGroup(selected.Value);
    }

    private void SelectGroup(Guid groupId)
    {
        foreach (var item in _cbGroup.Items.OfType<GroupOption>())
        {
            if (item.Item.Id == groupId)
            {
                _cbGroup.SelectedItem = item;
                return;
            }
        }
    }

    private void BindCommTypes(string selected)
    {
        _cbCommType.ItemsSource = new[]
        {
            new ComboBoxItem { Content = T("SalesRepCard.CommPercent"), Tag = "Percent" },
            new ComboBoxItem { Content = T("SalesRepCard.CommFixed"), Tag = "Fixed" },
            new ComboBoxItem { Content = T("SalesRepCard.CommPerUnit"), Tag = "PerUnit" }
        };
        _cbCommType.SelectedItem = _cbCommType.Items.Cast<ComboBoxItem>()
            .FirstOrDefault(i => (string)i.Tag == selected) ?? _cbCommType.Items[0];
    }

    private static string? Blank(TextBox box)
        => string.IsNullOrWhiteSpace(box.Text) ? null : box.Text.Trim();

    private void ShowRep(SalesRep rep)
    {
        _loadedId = rep.Id;
        _txtCode.Text = rep.Code;
        PublishInfoSelection();
        _txtNameEn.Text = rep.NameEn;
        _txtNameAr.Text = rep.NameAr ?? string.Empty;
        _txtPhone.Text = rep.Phone ?? string.Empty;
        _txtComm.Text = rep.CommissionPct.ToString(CultureInfo.InvariantCulture);
        _txtTarget.Text = rep.TargetAmount.ToString(CultureInfo.InvariantCulture);
        _chkActive.IsChecked = rep.IsActive;
        _txtGlAccount.Text = rep.GlAccountCode ?? string.Empty;
        _txtMobile.Text = rep.Mobile ?? string.Empty;
        _txtEmail.Text = rep.Email ?? string.Empty;
        _txtAddress.Text = rep.Address ?? string.Empty;
        BindCommTypes(rep.CommissionType);
        _txtBranch.Text = rep.BranchCode ?? string.Empty;
        _txtBarcode.Text = rep.Barcode ?? string.Empty;
        _txtCurrency.Text = rep.CurrencyCode ?? string.Empty;
        _txtCreditLimit.Text = rep.CreditLimit.ToString(CultureInfo.InvariantCulture);
        _txtLinkedUser.Text = rep.LinkedUserId ?? string.Empty;
        _txtCostCenter.Text = rep.CostCenterCode ?? string.Empty;
        _txtSupervisor.Text = string.Empty;
        if (rep.SupervisorId.HasValue && AppHost.MasterCards is { } svc)
            _ = svc.GetSalesRepsAsync(CurrentCompanyCode).ContinueWith(t =>
            {
                var sup = t.IsCompletedSuccessfully
                    ? t.Result.FirstOrDefault(r => r.Id == rep.SupervisorId.Value) : null;
                if (sup is not null)
                    Dispatcher.Invoke(() => _txtSupervisor.Text = sup.Code);
            }, TaskScheduler.Default);
        _cbGroup.SelectedItem = null;
        if (rep.GroupId.HasValue)
            SelectGroup(rep.GroupId.Value);
        UpdateSummary(rep.TargetAmount, rep.CommissionPct);
        _ = _nav?.RefreshAsync();
    }

    private async Task SaveAsync()
    {
        try
        {
            var service = AppHost.MasterCards
                ?? throw new InvalidOperationException(T("MasterCards.ServiceUnavailable"));
            var permission = _loadedId.HasValue ? PermCat.Representatives.Update : PermCat.Representatives.Create;
            if (!AppHost.Permissions.Has(permission))
                throw new InvalidOperationException(T("MasterCards.PermissionDenied"));
            var rep = new SalesRep
            {
                Id = _loadedId ?? Guid.NewGuid(),
                Code = _txtCode.Text.Trim(),
                NameEn = _txtNameEn.Text.Trim(),
                NameAr = string.IsNullOrWhiteSpace(_txtNameAr.Text) ? null : _txtNameAr.Text.Trim(),
                Phone = string.IsNullOrWhiteSpace(_txtPhone.Text) ? null : _txtPhone.Text.Trim(),
                CommissionPct = ParseDecimal(_txtComm.Text),
                TargetAmount = ParseDecimal(_txtTarget.Text),
                GroupId = (_cbGroup.SelectedItem as GroupOption)?.Item.Id,
                IsActive = _chkActive.IsChecked == true,
                GlAccountCode = Blank(_txtGlAccount),
                Address = Blank(_txtAddress),
                Email = Blank(_txtEmail),
                Mobile = Blank(_txtMobile),
                CommissionType = (_cbCommType.SelectedItem as ComboBoxItem)?.Tag as string ?? "Percent",
                BranchCode = Blank(_txtBranch),
                Barcode = Blank(_txtBarcode),
                CurrencyCode = Blank(_txtCurrency),
                CreditLimit = ParseDecimal(_txtCreditLimit.Text),
                LinkedUserId = Blank(_txtLinkedUser),
                CostCenterCode = Blank(_txtCostCenter)
            };
            if (Blank(_txtSupervisor) is { } supervisorCode)
            {
                var supervisor = await service.GetSalesRepByCodeAsync(CurrentCompanyCode, supervisorCode)
                    ?? throw new InvalidOperationException(T("MasterCards.NotFound"));
                rep.SupervisorId = supervisor.Id;
            }
            await service.SaveSalesRepAsync(CurrentCompanyCode, rep, CurrentUserId);
            _loadedId = rep.Id;
            UpdateSummary(rep.TargetAmount, rep.CommissionPct);
            DlgSvc.Info(this, T("SalesRepCard.Saved"), Title);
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
                throw new InvalidOperationException(T("Common.SelectRecord"));
            if (!AppHost.Permissions.Has(PermCat.Representatives.Delete))
                throw new InvalidOperationException(T("MasterCards.PermissionDenied"));
            if (!DlgSvc.ConfirmDestructive(this, T("Common.ConfirmDelete"), Title))
                return;
            await service.DeleteSalesRepAsync(CurrentCompanyCode, _loadedId.Value, CurrentUserId);
            DlgSvc.Info(this, T("MasterCards.Deleted"), Title);
            ResetCard();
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
        _txtNameEn.Text = string.Empty;
        _txtNameAr.Text = string.Empty;
        _txtPhone.Text = string.Empty;
        _txtComm.Text = "0";
        _txtTarget.Text = "0.00";
        _cbGroup.SelectedItem = null;
        _chkActive.IsChecked = true;
        foreach (var box in new[] { _txtGlAccount, _txtMobile, _txtEmail, _txtAddress,
                     _txtBranch, _txtBarcode, _txtCurrency, _txtLinkedUser,
                     _txtSupervisor, _txtCostCenter })
            box.Text = string.Empty;
        _txtCreditLimit.Text = "0.00";
        BindCommTypes("Percent");
        UpdateSummary(0, 0);
        _ = _nav?.RefreshAsync();
    }

    private void UpdateSummary(decimal target, decimal commissionPct)
    {
        _lblSummary.Text = $"{T("SalesRepCard.Target")}: {target.ToString("N2", CultureInfo.CurrentCulture)} · {T("SalesRepCard.Commission")}: {commissionPct.ToString("0.##", CultureInfo.CurrentCulture)}%";
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("SalesRepCard.Title");
        _chkActive.Content = T("MasterCards.Active");
        if (_groups.Count > 0)
            BindGroupOptions();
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

    private static decimal ParseDecimal(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return 0m;
        if (decimal.TryParse(text.Trim(), NumberStyles.Number, CultureInfo.CurrentCulture, out var v) ||
            decimal.TryParse(text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out v))
            return v;
        throw new InvalidOperationException("Invalid number format.");
    }
}
