using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ShouTech.App.Services;
using ShouTech.App.Views.Reports;
using ShouTech.Domain;
using ShouTech.Domain.Entities;

namespace ShouTech.App.Views;

/// <summary>
/// Customer/supplier card (ribbon chunk B): fully persisted to the parties
/// table through <see cref="ShouTech.Application.Services.MasterCardService"/>.
/// The parameterless constructor defaults to Customer (the existing RptNav
/// routing for both cards); <see cref="CstCard(bool)"/> or
/// <see cref="PartyKind"/> selects Supplier. Group lookup comes from
/// party_groups, the balance from party_ledger, and Statement opens the
/// account-statement report window.
/// </summary>
public sealed class CstCard : BaseWin, IInfoContextProvider
{
    protected override string? ScheduleTintName => "Rose";

    // Field sizes are NOT set here: height comes from the central styles
    // (ControlHeight 32) and width from the form-grid column the field sits
    // in (see BuildUi / docs/WINDOW_PROPORTIONS.md).
    private readonly TextBox _txtCode = new();
    private readonly TextBox _txtNameAr = new();
    private readonly TextBox _txtNameEn = new();
    private readonly ComboBox _cbType = new();
    private readonly ComboBox _cbGroup = new();
    private readonly TextBox _txtTaxNo = new();
    private readonly TextBox _txtCrNo = new();

    private readonly TextBox _txtCreditLimit = new() { Text = "0.00" };
    private readonly TextBox _txtCreditDays = new() { Text = "30" };
    private readonly ComboBox _cbPriceTier = new();
    private readonly TextBox _txtGlAcc = new();

    private readonly TextBox _txtPhone = new();
    private readonly TextBox _txtMobile = new();
    private readonly TextBox _txtEmail = new();
    private readonly TextBox _txtAddress = new();
    private readonly TextBox _txtNotes = new();
    private readonly CheckBox _chkActive = new() { VerticalAlignment = VerticalAlignment.Center, IsChecked = true };

    // W1 (migration 095): header additions + party structure tabs.
    private readonly TextBox _txtCurrency = new();
    private readonly ComboBox _cbRisk = new();
    private readonly CheckBox _chkBlacklisted = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _txtBlacklistReason = new();
    private readonly TextBlock _lblOpening = new();
    private string? _loadedBlacklistedAt;
    private string? _loadedBlacklistedBy;

    private readonly ObservableCollection<PartyContact> _contacts = new();
    private readonly ObservableCollection<PartyAddress> _addresses = new();
    private readonly ObservableCollection<PartyBranch> _branches = new();
    private readonly DataGrid _gridContacts = new();
    private readonly DataGrid _gridAddresses = new();
    private readonly DataGrid _gridBranches = new();
    private readonly Button _btnAddContact = new();
    private readonly Button _btnDelContact = new();
    private readonly Button _btnAddAddress = new();
    private readonly Button _btnDelAddress = new();
    private readonly Button _btnAddBranch = new();
    private readonly Button _btnDelBranch = new();

    private readonly TextBlock _lblCurBal = new();
    private readonly TextBlock _lblTotDr = new();
    private readonly TextBlock _lblTotCr = new();

    private readonly Button _btnNew = new();
    private readonly Button _btnDelete = new();

    private readonly List<PartyGroup> _groups = new();
    private Guid? _loadedId;
    private CardSerialNavigator<Party>? _nav;
    private bool _childrenLoaded;
    private string _loadedCode = string.Empty;
    private string _partyKind = PartyKinds.Customer;
    private bool _applyingKind;

    /// <summary>Party kind of this card: "C" customer (default) or "S" supplier.</summary>
    public string PartyKind
    {
        get => _partyKind;
        set
        {
            _partyKind = value == PartyKinds.Supplier ? PartyKinds.Supplier : PartyKinds.Customer;
            SyncTypeCombo();
        }
    }

    // Global Information Window provider (INFO_WINDOW_STUDY): the
    // card's loaded party, resolved by its code (the resolver maps
    // the code to the party's ledger id).
    public InfoRef? CurrentInfoRef
        => _loadedId is not null && !string.IsNullOrWhiteSpace(_txtCode.Text)
            ? new InfoRef(_partyKind == PartyKinds.Supplier ? InfoKind.Supplier : InfoKind.Customer,
                Code: _txtCode.Text.Trim())
            : null;

    public InfoContext? CurrentInfoContext => null;

    public CstCard() : this(false)
    {
    }

    public CstCard(bool isSupplier)
    {
        _partyKind = isSupplier ? PartyKinds.Supplier : PartyKinds.Customer;
        Width = 860;
        Height = 680;
        MinWidth = 660;
        MinHeight = 384;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        BuildUi();
        ApplyLocalizedText();
        ResetCard();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.Has(PermCat.Customers.View))
        {
            MessageBox.Show(this, T("MasterCards.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
            return;
        }
        await RefreshGroupsAsync();
        _ = _nav?.RefreshAsync();
    }

    /// <summary>Loads a party by kind + code into the card (used by PartyManagerWin).</summary>
    public async Task LoadParty(string kind, string code)
    {
        try
        {
            var service = AppHost.MasterCards;
            if (service is null)
            {
                MessageBox.Show(this, T("MasterCards.ServiceUnavailable"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            PartyKind = kind;
            var party = await service.GetPartyByCodeAsync(CurrentCompanyCode, PartyKind, code);
            if (party is null)
            {
                MessageBox.Show(this, T("MasterCards.NotFound"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            await RefreshGroupsAsync();
            ShowParty(party);
            await RefreshBalanceAsync();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private readonly Button _btnEdit = new();
    private readonly Button _btnCancel = new();
    private readonly Button _btnClose = new();
    private bool _editing;

    // Owner redesign 2026-12-23: NO tabs — one page. Top three wide
    // rows: customer name, English name, then type combo beside the
    // five-class customer-risk field (last: blacklist). All other
    // fields compact in two columns; contacts/addresses/branches
    // grids stacked below. Bottom exactly five buttons:
    // New / Edit / Delete / Cancel / Close. Save path: New or Edit
    // enables editing; pressing Edit again while editing saves;
    // Cancel discards; Close asks to save unsaved changes.
    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(8) };

        var toolbar = new WrapPanel();
        FlowAlign.End(toolbar);
        StyleButton(_btnNew, "Common.New");
        StyleButton(_btnEdit, "Common.Edit");
        StyleButton(_btnDelete, "Common.Delete");
        StyleButton(_btnCancel, "Common.Cancel");
        StyleButton(_btnClose, "Common.Close");
        _btnNew.Click += (_, _) => { ResetCard(); SetEditing(true); };
        _btnEdit.Click += async (_, _) =>
        {
            if (_editing) { await SaveAsync(); SetEditing(false); }
            else SetEditing(true);
        };
        _btnDelete.Click += async (_, _) => await DeleteAsync();
        _btnCancel.Click += async (_, _) =>
        {
            SetEditing(false);
            if (_loadedId is not null && _loadedCode.Length > 0)
                await LoadParty(PartyKind, _loadedCode);
            else ResetCard();
        };
        _btnClose.Click += async (_, _) =>
        {
            if (_editing)
            {
                var answer = MessageBox.Show(this, T("Common.Save") + "?",
                    Title, MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (answer == MessageBoxResult.Cancel) return;
                if (answer == MessageBoxResult.Yes) await SaveAsync();
            }
            Close();
        };
        foreach (var b in new[] { _btnNew, _btnEdit, _btnDelete, _btnCancel, _btnClose })
            toolbar.Children.Add(b);
        var actionBar = new Border
        {
            Child = toolbar,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 4, 0, 0),
            Margin = new Thickness(0, 4, 0, 0)
        };
        actionBar.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        DockPanel.SetDock(actionBar, Dock.Bottom);
        root.Children.Add(actionBar);

        // Statement / opening / attachments: right-click menu, not
        // bottom buttons (owner: only the five main buttons).
        var menu = new ContextMenu { FlowDirection = FlowDirection };
        var miStmt = new MenuItem { Header = T("CustCard.Statement"), Tag = "CustCard.Statement" };
        miStmt.Click += (_, _) => OpenStatement();
        var miOpen = new MenuItem { Header = T("CustCard.OpeningBalance"), Tag = "CustCard.OpeningBalance" };
        miOpen.Click += async (_, _) => await PostOpeningBalanceAsync();
        var miAtt = new MenuItem { Header = T("PurchaseAttachments.Open"), Tag = "PurchaseAttachments.Open" };
        miAtt.Click += async (_, _) => await OpenAttachmentsAsync();
        menu.Items.Add(miStmt);
        menu.Items.Add(miOpen);
        menu.Items.Add(miAtt);
        root.ContextMenu = menu;

        var page = new StackPanel { Margin = new Thickness(4, 0, 4, 0) };

        // Top wide rows.
        var top = CreateFormGrid(2);
        AddFormField(top, 0, 0, "CustCard.NameAr", _txtNameAr, spanPairs: 2);
        AddFormField(top, 1, 0, "CustCard.NameEn", _txtNameEn, spanPairs: 2);
        AddFormField(top, 2, 0, "CustCard.Type", _cbType);
        AddFormField(top, 2, 1, "CustCard.RiskClass", _cbRisk);
        page.Children.Add(top);

        // All remaining fields, two columns, close vertically.
        var form = CreateFormGrid(2);
        AddFormField(form, 0, 0, "CustCard.Code", _txtCode);
        AddFormField(form, 0, 1, "CustCard.Group", _cbGroup);
        AddFormField(form, 1, 0, "CustCard.TaxNumber", _txtTaxNo);
        AddFormField(form, 1, 1, "CustCard.CommercialReg", _txtCrNo);
        AddFormField(form, 2, 0, "CustCard.CreditLimit", _txtCreditLimit);
        AddFormField(form, 2, 1, "CustCard.CreditDays", _txtCreditDays);
        AddFormField(form, 3, 0, "CustCard.PriceTier", _cbPriceTier);
        AddFormField(form, 3, 1, "CustCard.DefaultCurrency", _txtCurrency);
        AddFormField(form, 4, 0, "CustCard.AccountLink", _txtGlAcc);
        AddFormField(form, 4, 1, "CustCard.Phone", _txtPhone);
        AddFormField(form, 5, 0, "CustCard.Mobile", _txtMobile);
        AddFormField(form, 5, 1, "CustCard.Email", _txtEmail);
        AddFormField(form, 6, 0, "CustCard.Address", _txtAddress);
        AddFormField(form, 6, 1, "MasterCards.Notes", _txtNotes);
        _chkActive.Content = T("MasterCards.Active");
        _chkActive.Tag = "MasterCards.Active";
        AddFormElement(form, 7, 0, _chkActive);
        _chkBlacklisted.Content = T("CustCard.Blacklisted");
        _chkBlacklisted.Tag = "CustCard.Blacklisted";
        AddFormElement(form, 7, 1, _chkBlacklisted);
        AddFormField(form, 8, 0, "CustCard.BlacklistReason", _txtBlacklistReason);
        AddFormElement(form, 8, 1, _lblOpening);
        page.Children.Add(form);

        var metrics = new WrapPanel { Margin = new Thickness(0, 4, 0, 4) };
        _lblTotDr.Margin = new Thickness(24, 0, 0, 0);
        _lblTotCr.Margin = new Thickness(24, 0, 0, 0);
        metrics.Children.Add(_lblCurBal);
        metrics.Children.Add(_lblTotDr);
        metrics.Children.Add(_lblTotCr);
        page.Children.Add(metrics);

        page.Children.Add(BuildStructureSection("CustCard.TabContacts", _gridContacts, _contacts, _btnAddContact, _btnDelContact, grid =>
        {
            grid.Columns.Add(new DataGridTextColumn { Header = T("CustCard.ContactName"), Binding = new System.Windows.Data.Binding(nameof(PartyContact.Name)) { Mode = System.Windows.Data.BindingMode.TwoWay }, Width = 150 });
            grid.Columns.Add(new DataGridTextColumn { Header = T("CustCard.ContactRole"), Binding = new System.Windows.Data.Binding(nameof(PartyContact.Role)) { Mode = System.Windows.Data.BindingMode.TwoWay }, Width = 110 });
            grid.Columns.Add(new DataGridTextColumn { Header = T("CustCard.Phone"), Binding = new System.Windows.Data.Binding(nameof(PartyContact.Phone)) { Mode = System.Windows.Data.BindingMode.TwoWay }, Width = 110 });
            grid.Columns.Add(new DataGridTextColumn { Header = T("CustCard.Mobile"), Binding = new System.Windows.Data.Binding(nameof(PartyContact.Mobile)) { Mode = System.Windows.Data.BindingMode.TwoWay }, Width = 110 });
            grid.Columns.Add(new DataGridTextColumn { Header = T("CustCard.Email"), Binding = new System.Windows.Data.Binding(nameof(PartyContact.Email)) { Mode = System.Windows.Data.BindingMode.TwoWay }, Width = 170 });
            grid.Columns.Add(new DataGridCheckBoxColumn { Header = T("CustCard.Primary"), Binding = new System.Windows.Data.Binding(nameof(PartyContact.IsPrimary)) { Mode = System.Windows.Data.BindingMode.TwoWay }, Width = 70 });
            grid.Columns.Add(new DataGridCheckBoxColumn { Header = T("MasterCards.Active"), Binding = new System.Windows.Data.Binding(nameof(PartyContact.IsActive)) { Mode = System.Windows.Data.BindingMode.TwoWay }, Width = 70 });
        }));
        _btnAddContact.Click += (_, _) => _contacts.Add(new PartyContact { PartyId = _loadedId ?? Guid.Empty, IsPrimary = _contacts.Count == 0 });
        _btnDelContact.Click += (_, _) => { if (_gridContacts.SelectedItem is PartyContact c) _contacts.Remove(c); };

        page.Children.Add(BuildStructureSection("CustCard.TabAddresses", _gridAddresses, _addresses, _btnAddAddress, _btnDelAddress, grid =>
        {
            grid.Columns.Add(new DataGridTextColumn { Header = T("CustCard.AddressKind"), Binding = new System.Windows.Data.Binding(nameof(PartyAddress.Kind)) { Mode = System.Windows.Data.BindingMode.TwoWay }, Width = 90 });
            grid.Columns.Add(new DataGridTextColumn { Header = T("CustCard.City"), Binding = new System.Windows.Data.Binding(nameof(PartyAddress.City)) { Mode = System.Windows.Data.BindingMode.TwoWay }, Width = 110 });
            grid.Columns.Add(new DataGridTextColumn { Header = T("CustCard.Country"), Binding = new System.Windows.Data.Binding(nameof(PartyAddress.Country)) { Mode = System.Windows.Data.BindingMode.TwoWay }, Width = 110 });
            grid.Columns.Add(new DataGridTextColumn { Header = T("CustCard.PostalCode"), Binding = new System.Windows.Data.Binding(nameof(PartyAddress.PostalCode)) { Mode = System.Windows.Data.BindingMode.TwoWay }, Width = 90 });
            grid.Columns.Add(new DataGridTextColumn { Header = T("CustCard.Address"), Binding = new System.Windows.Data.Binding(nameof(PartyAddress.Address)) { Mode = System.Windows.Data.BindingMode.TwoWay }, Width = 240 });
            grid.Columns.Add(new DataGridCheckBoxColumn { Header = T("CustCard.Default"), Binding = new System.Windows.Data.Binding(nameof(PartyAddress.IsDefault)) { Mode = System.Windows.Data.BindingMode.TwoWay }, Width = 70 });
            grid.Columns.Add(new DataGridCheckBoxColumn { Header = T("MasterCards.Active"), Binding = new System.Windows.Data.Binding(nameof(PartyAddress.IsActive)) { Mode = System.Windows.Data.BindingMode.TwoWay }, Width = 70 });
        }));
        _btnAddAddress.Click += (_, _) => _addresses.Add(new PartyAddress { PartyId = _loadedId ?? Guid.Empty, IsDefault = _addresses.Count == 0 });
        _btnDelAddress.Click += (_, _) => { if (_gridAddresses.SelectedItem is PartyAddress a) _addresses.Remove(a); };

        page.Children.Add(BuildStructureSection("CustCard.TabBranches", _gridBranches, _branches, _btnAddBranch, _btnDelBranch, grid =>
        {
            grid.Columns.Add(new DataGridTextColumn { Header = T("CustCard.BranchName"), Binding = new System.Windows.Data.Binding(nameof(PartyBranch.Name)) { Mode = System.Windows.Data.BindingMode.TwoWay }, Width = 170 });
            grid.Columns.Add(new DataGridTextColumn { Header = T("CustCard.Address"), Binding = new System.Windows.Data.Binding(nameof(PartyBranch.Address)) { Mode = System.Windows.Data.BindingMode.TwoWay }, Width = 260 });
            grid.Columns.Add(new DataGridTextColumn { Header = T("CustCard.Phone"), Binding = new System.Windows.Data.Binding(nameof(PartyBranch.Phone)) { Mode = System.Windows.Data.BindingMode.TwoWay }, Width = 120 });
            grid.Columns.Add(new DataGridCheckBoxColumn { Header = T("MasterCards.Active"), Binding = new System.Windows.Data.Binding(nameof(PartyBranch.IsActive)) { Mode = System.Windows.Data.BindingMode.TwoWay }, Width = 70 });
        }));
        _btnAddBranch.Click += (_, _) => _branches.Add(new PartyBranch { PartyId = _loadedId ?? Guid.Empty });
        _btnDelBranch.Click += (_, _) => { if (_gridBranches.SelectedItem is PartyBranch b) _branches.Remove(b); };

        _nav = CreateCardNavigator<Party>(
            async () => AppHost.MasterCards is { } service
                ? await service.GetPartiesAsync(CurrentCompanyCode, PartyKind)
                : throw new InvalidOperationException(T("MasterCards.ServiceUnavailable")),
            party => party.Id, party => party.Code, () => _loadedId,
            async party =>
            {
                await RefreshGroupsAsync();
                ShowParty(party);
                await RefreshBalanceAsync();
            });
        DockPanel.SetDock(_nav.Bar, Dock.Top);
        root.Children.Add(_nav.Bar);
        root.Children.Add(new ScrollViewer
        {
            Content = page,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
        Content = root;

        _cbType.SelectionChanged += async (_, _) =>
        {
            if (_applyingKind)
                return;
            _partyKind = _cbType.SelectedIndex == 1 ? PartyKinds.Supplier : PartyKinds.Customer;
            ResetCard();
            await RefreshGroupsAsync();
        };
        // Nine price types only (Man 2026-12-24).
        _cbPriceTier.ItemsSource = new[] { "Sale", "HalfWholesale", "Wholesale", "Special", "Distributor" };
        _cbPriceTier.SelectedIndex = 0;
        BindRiskOptions();
        SetEditing(true);
    }

    private sealed record RiskOption(string Value, string Display)
    {
        public override string ToString() => Display;
    }

    private void BindRiskOptions()
    {
        var selected = (_cbRisk.SelectedItem as RiskOption)?.Value;
        _cbRisk.ItemsSource = new[]
        {
            new RiskOption(string.Empty, string.Empty),
            new RiskOption(PartyRiskClasses.Excellent, T("CustCard.RiskExcellent")),
            new RiskOption(PartyRiskClasses.Good, T("CustCard.RiskGood")),
            new RiskOption(PartyRiskClasses.Medium, T("CustCard.RiskMedium")),
            new RiskOption(PartyRiskClasses.High, T("CustCard.RiskHigh")),
            new RiskOption(PartyRiskClasses.Blacklist, T("CustCard.RiskBlacklist"))
        };
        _cbRisk.DisplayMemberPath = nameof(RiskOption.Display);
        SelectRisk(selected ?? string.Empty);
    }

    private void SelectRisk(string value)
    {
        foreach (var item in _cbRisk.Items.OfType<RiskOption>())
        {
            if (item.Value == value || (value == PartyRiskClasses.Low && item.Value == PartyRiskClasses.Good))
            {
                _cbRisk.SelectedItem = item;
                return;
            }
        }
        _cbRisk.SelectedIndex = 0;
    }

    private string SelectedRisk => (_cbRisk.SelectedItem as RiskOption)?.Value ?? string.Empty;

    private void SetEditing(bool editing)
    {
        _editing = editing;
        foreach (var field in new Control[]
        {
            _txtCode, _txtNameAr, _txtNameEn, _cbType, _cbGroup, _cbRisk,
            _txtTaxNo, _txtCrNo, _txtCreditLimit, _txtCreditDays, _cbPriceTier,
            _txtGlAcc, _txtCurrency, _txtPhone, _txtMobile, _txtEmail,
            _txtAddress, _txtNotes, _txtBlacklistReason,
            _gridContacts, _gridAddresses, _gridBranches
        })
            field.IsEnabled = editing;
        _chkActive.IsEnabled = editing;
        _chkBlacklisted.IsEnabled = editing;
    }

    private static DockPanel BuildStructureSection(string headerKey, DataGrid grid, System.Collections.IEnumerable items, Button addButton, Button deleteButton, Action<DataGrid> buildColumns)
    {
        var panel = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        var header = new TextBlock { Text = T(headerKey), Tag = headerKey, FontWeight = FontWeights.SemiBold };
        DockPanel.SetDock(header, Dock.Top);
        panel.Children.Add(header);
        var bar = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
        FlowAlign.End(bar);
        StyleButton(addButton, "Common.New");
        StyleButton(deleteButton, "Common.Delete");
        bar.Children.Add(addButton);
        bar.Children.Add(deleteButton);
        DockPanel.SetDock(bar, Dock.Bottom);
        panel.Children.Add(bar);
        grid.AutoGenerateColumns = false;
        grid.CanUserAddRows = false;
        grid.MinHeight = 64;
        grid.MaxHeight = 140;
        grid.ItemsSource = items;
        grid.SetResourceReference(StyleProperty, "VisuDataGridStyle");
        buildColumns(grid);
        panel.Children.Add(grid);
        return panel;
    }

    private void SyncTypeCombo()
    {
        _applyingKind = true;
        try { _cbType.SelectedIndex = _partyKind == PartyKinds.Supplier ? 1 : 0; }
        finally { _applyingKind = false; }
    }

    private async Task RefreshGroupsAsync()
    {
        var service = AppHost.MasterCards;
        if (service is null)
            return;
        var groups = await service.GetPartyGroupsAsync(CurrentCompanyCode, PartyKind);
        _groups.Clear();
        _groups.AddRange(groups);
        BindGroupOptions();
    }

    // Group combo shows code + localized name (never code alone).
    private sealed record GroupOption(PartyGroup Item, string Display)
    {
        public override string ToString() => Display;
    }

    private static string GroupDisplay(PartyGroup group)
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

    private void ShowParty(Party party)
    {
        _loadedId = party.Id;
        _partyKind = party.Kind;
        SyncTypeCombo();
        _txtCode.Text = party.Code;
        PublishInfoSelection();
        _txtNameEn.Text = party.NameEn;
        _txtNameAr.Text = party.NameAr ?? string.Empty;
        _txtTaxNo.Text = party.TaxNo ?? string.Empty;
        _txtCrNo.Text = party.CommercialRegNo ?? string.Empty;
        _txtCreditLimit.Text = party.CreditLimit.ToString("0.##", CultureInfo.InvariantCulture);
        _txtCreditDays.Text = party.CreditDays.ToString(CultureInfo.InvariantCulture);
        _cbPriceTier.SelectedItem = party.PriceTier switch
        {
            "HalfWholesale" => "HalfWholesale",
            "Wholesale" => "Wholesale",
            "Special" => "Special",
            "Distributor" => "Distributor",
            _ => "Sale"
        };
        _txtGlAcc.Text = party.GlAccountCode ?? string.Empty;
        _txtPhone.Text = party.Phone ?? string.Empty;
        _txtMobile.Text = party.Mobile ?? string.Empty;
        _txtEmail.Text = party.Email ?? string.Empty;
        _txtAddress.Text = party.Address ?? string.Empty;
        _txtNotes.Text = party.Notes ?? string.Empty;
        _chkActive.IsChecked = party.IsActive;
        _txtCurrency.Text = party.DefaultCurrency ?? string.Empty;
        SelectRisk(party.RiskClass ?? string.Empty);
        _chkBlacklisted.IsChecked = party.IsBlacklisted;
        _txtBlacklistReason.Text = party.BlacklistReason ?? string.Empty;
        _loadedBlacklistedAt = party.BlacklistedAt;
        _loadedBlacklistedBy = party.BlacklistedBy;
        _lblOpening.Text = party.OpeningBalanceAmount.HasValue
            ? $"{T("CustCard.OpeningBalance")}: {party.OpeningBalanceAmount.Value.ToString("N2", CultureInfo.CurrentCulture)} ({party.OpeningBalanceDate})"
            : string.Empty;
        _loadedCode = party.Code;
        _childrenLoaded = false;
        _ = LoadChildrenAsync(party.Id);
        _cbGroup.SelectedItem = null;
        if (party.PartyGroupId.HasValue)
            SelectGroup(party.PartyGroupId.Value);
        _ = _nav?.RefreshAsync();
    }

    private async Task LoadChildrenAsync(Guid partyId)
    {
        var service = AppHost.MasterCards;
        if (service is null)
            return;
        try
        {
            _contacts.Clear();
            foreach (var c in await service.GetPartyContactsAsync(CurrentCompanyCode, partyId))
                _contacts.Add(c);
            _addresses.Clear();
            foreach (var a in await service.GetPartyAddressesAsync(CurrentCompanyCode, partyId))
                _addresses.Add(a);
            _branches.Clear();
            foreach (var b in await service.GetPartyBranchesAsync(CurrentCompanyCode, partyId))
                _branches.Add(b);
            _childrenLoaded = true;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ShouTech.Domain.ErrorCodes.NonFatalInternalFailure, ex, "CstCard.LoadChildren");
        }
    }

    private async Task SaveChildrenAsync(ShouTech.Application.Services.MasterCardService service, Guid partyId)
    {
        // Diff-deleting against a grid whose load failed (or has not
        // finished) would delete every stored child row. Refuse until
        // the children are known to be loaded.
        if (!_childrenLoaded)
            throw new InvalidOperationException(T("CustCard.ChildrenNotLoaded"));
        // Persist grid rows; rows removed from a grid are soft-deleted by
        // diffing against the stored set (full persistence, no orphans).
        var storedContacts = await service.GetPartyContactsAsync(CurrentCompanyCode, partyId);
        foreach (var stored in storedContacts)
            if (_contacts.All(c => c.Id != stored.Id))
                await service.DeletePartyContactAsync(CurrentCompanyCode, stored.Id, CurrentUserId);
        foreach (var contact in _contacts)
        {
            contact.PartyId = partyId;
            if (string.IsNullOrWhiteSpace(contact.Name))
                continue;
            await service.SavePartyContactAsync(CurrentCompanyCode, contact, CurrentUserId);
        }

        var storedAddresses = await service.GetPartyAddressesAsync(CurrentCompanyCode, partyId);
        foreach (var stored in storedAddresses)
            if (_addresses.All(a => a.Id != stored.Id))
                await service.DeletePartyAddressAsync(CurrentCompanyCode, stored.Id, CurrentUserId);
        foreach (var address in _addresses)
        {
            address.PartyId = partyId;
            if (!PartyAddressKinds.IsValid(address.Kind))
                address.Kind = PartyAddressKinds.Delivery;
            await service.SavePartyAddressAsync(CurrentCompanyCode, address, CurrentUserId);
        }

        var storedBranches = await service.GetPartyBranchesAsync(CurrentCompanyCode, partyId);
        foreach (var stored in storedBranches)
            if (_branches.All(b => b.Id != stored.Id))
                await service.DeletePartyBranchAsync(CurrentCompanyCode, stored.Id, CurrentUserId);
        foreach (var branch in _branches)
        {
            branch.PartyId = partyId;
            if (string.IsNullOrWhiteSpace(branch.Name))
                continue;
            await service.SavePartyBranchAsync(CurrentCompanyCode, branch, CurrentUserId);
        }

        await LoadChildrenAsync(partyId);
        // Primary contact / default address mirror onto the card summary.
        var refreshed = await service.GetPartyByCodeAsync(CurrentCompanyCode, PartyKind, _txtCode.Text.Trim());
        if (refreshed is not null)
        {
            _txtPhone.Text = refreshed.Phone ?? string.Empty;
            _txtMobile.Text = refreshed.Mobile ?? string.Empty;
            _txtEmail.Text = refreshed.Email ?? string.Empty;
            _txtAddress.Text = refreshed.Address ?? string.Empty;
        }
    }

    private async Task RefreshBalanceAsync()
    {
        var service = AppHost.MasterCards;
        if (service is null || string.IsNullOrWhiteSpace(_txtCode.Text))
        {
            UpdateBalances(0, 0);
            return;
        }
        var balance = await service.GetPartyBalanceAsync(CurrentCompanyCode, PartyKind, _txtCode.Text.Trim());
        UpdateBalances(balance.Debit, balance.Credit);
    }

    private async Task SaveAsync()
    {
        try
        {
            var service = AppHost.MasterCards
                ?? throw new InvalidOperationException(T("MasterCards.ServiceUnavailable"));
            var permission = _loadedId.HasValue ? PermCat.Customers.Update : PermCat.Customers.Create;
            if (!AppHost.Permissions.Has(permission))
                throw new InvalidOperationException(T("MasterCards.PermissionDenied"));
            var party = new Party
            {
                Id = _loadedId ?? Guid.NewGuid(),
                Kind = PartyKind,
                Code = _txtCode.Text.Trim(),
                NameEn = _txtNameEn.Text.Trim(),
                NameAr = NullIfBlank(_txtNameAr.Text),
                PartyGroupId = (_cbGroup.SelectedItem as GroupOption)?.Item.Id,
                TaxNo = NullIfBlank(_txtTaxNo.Text),
                CommercialRegNo = NullIfBlank(_txtCrNo.Text),
                CreditLimit = ParseDecimal(_txtCreditLimit.Text),
                CreditDays = ParseInt(_txtCreditDays.Text),
                PriceTier = _cbPriceTier.SelectedItem as string ?? "Sale",
                GlAccountCode = NullIfBlank(_txtGlAcc.Text),
                Phone = NullIfBlank(_txtPhone.Text),
                Mobile = NullIfBlank(_txtMobile.Text),
                Email = NullIfBlank(_txtEmail.Text),
                Address = NullIfBlank(_txtAddress.Text),
                IsActive = _chkActive.IsChecked == true,
                Notes = NullIfBlank(_txtNotes.Text),
                DefaultCurrency = NullIfBlank(_txtCurrency.Text)?.ToUpperInvariant(),
                RiskClass = NullIfBlank(SelectedRisk),
                IsBlacklisted = _chkBlacklisted.IsChecked == true || SelectedRisk == PartyRiskClasses.Blacklist,
                BlacklistReason = NullIfBlank(_txtBlacklistReason.Text),
                BlacklistedAt = _chkBlacklisted.IsChecked == true
                    ? _loadedBlacklistedAt ?? DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                    : null,
                BlacklistedBy = _chkBlacklisted.IsChecked == true
                    ? _loadedBlacklistedBy ?? CurrentUserId
                    : null
            };
            if (!_childrenLoaded)
                throw new InvalidOperationException(T("CustCard.ChildrenNotLoaded"));
            // Fully blank grid rows are not data; rows carrying data
            // are validated by the service (never silently skipped).
            var contacts = _contacts.Where(c => !string.IsNullOrWhiteSpace(c.Name)
                || !string.IsNullOrWhiteSpace(c.Phone) || !string.IsNullOrWhiteSpace(c.Mobile)
                || !string.IsNullOrWhiteSpace(c.Email) || !string.IsNullOrWhiteSpace(c.Role)).ToList();
            var addresses = _addresses.Where(a => !string.IsNullOrWhiteSpace(a.Address)
                || !string.IsNullOrWhiteSpace(a.City) || !string.IsNullOrWhiteSpace(a.Country)).ToList();
            var branches = _branches.Where(b => !string.IsNullOrWhiteSpace(b.Name)
                || !string.IsNullOrWhiteSpace(b.Address) || !string.IsNullOrWhiteSpace(b.Phone)).ToList();
            await service.SavePartyWithChildrenAsync(CurrentCompanyCode, party, contacts, addresses, branches, CurrentUserId);
            // The repository may advance a stale preview when another user
            // saves first; always display the number actually committed.
            _txtCode.Text = party.Code;
            _loadedId = party.Id;
            if (_chkBlacklisted.IsChecked == true)
            {
                _loadedBlacklistedAt = party.BlacklistedAt;
                _loadedBlacklistedBy = party.BlacklistedBy;
            }
            else
            {
                _loadedBlacklistedAt = null;
                _loadedBlacklistedBy = null;
            }
            await LoadChildrenAsync(party.Id);
            var refreshed = await service.GetPartyByCodeAsync(CurrentCompanyCode, PartyKind, _txtCode.Text.Trim());
            if (refreshed is not null)
            {
                _txtPhone.Text = refreshed.Phone ?? string.Empty;
                _txtMobile.Text = refreshed.Mobile ?? string.Empty;
                _txtEmail.Text = refreshed.Email ?? string.Empty;
                _txtAddress.Text = refreshed.Address ?? string.Empty;
            }
            MessageBox.Show(this, T("CustCard.Saved"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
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
                throw new InvalidOperationException(T("Common.SelectRecord"));
            if (!AppHost.Permissions.Has(PermCat.Customers.Delete))
                throw new InvalidOperationException(T("MasterCards.PermissionDenied"));
            if (!DlgSvc.ConfirmDestructive(this, T("Common.ConfirmDelete"), Title))
                return;
            await service.DeletePartyAsync(CurrentCompanyCode, _loadedId.Value, PartyKind, _loadedCode, CurrentUserId);
            MessageBox.Show(this, T("CustCard.Deleted"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            ResetCard();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    /// <summary>W23: opens this party's attachments (PARTY owner) in the
    /// shared attachment window; the party must be saved/loaded first so
    /// the owner reference is a real party id.</summary>
    private async Task OpenAttachmentsAsync()
    {
        if (_loadedId is not Guid partyId)
        {
            MessageBox.Show(this, T("OrderDoc.SaveFirst"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (AppHost.PurchaseAttachments is null || AppHost.JournalStore is null)
        {
            MessageBox.Show(this, T("PurchaseAttachments.MissingService"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try
        {
            var companyId = await AppHost.JournalStore.ResolveCompanyIdAsync(CurrentCompanyCode);
            new PurchaseAttachmentsWin(companyId, AttachmentOwnerKind.Party,
                partyId.ToString("D"), CurrentUserId) { Owner = this }.ShowDialog();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ShouTech.Domain.ErrorCodes.WindowOperationFailed, ex, "CstCard.OpenAttachments");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OpenStatement()
    {
        // W1: customers open the party-ledger customer statement
        // (CustStmtWin) pre-filtered to this party; suppliers keep the
        // supplier statement. (Previously this opened the GL statement.)
        if (PartyKind == PartyKinds.Supplier)
        {
            var supplierWindow = new SupStatementWin { Owner = this, InitialSearch = NullIfBlank(_txtCode.Text) };
            supplierWindow.Show();
            return;
        }
        var window = new CustStmtWin { Owner = this, InitialSearch = NullIfBlank(_txtCode.Text) };
        window.Show();
    }

    private async Task PostOpeningBalanceAsync()
    {
        try
        {
            var service = AppHost.MasterCards
                ?? throw new InvalidOperationException(T("MasterCards.ServiceUnavailable"));
            if (!_loadedId.HasValue)
                throw new InvalidOperationException(T("CustCard.SaveFirst"));
            var party = await service.GetPartyByCodeAsync(CurrentCompanyCode, PartyKind, _txtCode.Text.Trim());
            if (party is null)
                throw new InvalidOperationException(T("MasterCards.NotFound"));
            if (party.OpeningBalanceAmount.HasValue)
                throw new InvalidOperationException(T("CustCard.OpeningAlreadyPosted"));

            var amountBox = new TextBox { Text = "0.00", Margin = new Thickness(0, 4, 0, 8) };
            var datePicker = new DatePicker { SelectedDate = DateTime.Today, Margin = new Thickness(0, 4, 0, 8) };
            var ok = new Button { Content = T("Common.Save"), MinWidth = VisuId.ButtonMinWidth, IsDefault = true };
            var panel = new StackPanel { Margin = new Thickness(16) };
            panel.Children.Add(new TextBlock { Text = T("CustCard.OpeningAmount") });
            panel.Children.Add(amountBox);
            panel.Children.Add(new TextBlock { Text = T("CustCard.OpeningDate") });
            panel.Children.Add(datePicker);
            panel.Children.Add(ok);
            var dialog = new Window
            {
                Title = T("CustCard.OpeningBalance"),
                Content = panel,
                Width = 320,
                Height = 230,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                FlowDirection = FlowDirection
            };
            ok.Click += (_, _) => dialog.DialogResult = true;
            if (dialog.ShowDialog() != true)
                return;
            var amount = ParseDecimal(amountBox.Text);
            var date = DateOnly.FromDateTime(datePicker.SelectedDate ?? DateTime.Today);
            await service.PostPartyOpeningBalanceAsync(CurrentCompanyCode, PartyKind, party.Code, amount, date, party.DefaultCurrency, CurrentUserId);
            MessageBox.Show(this, T("CustCard.Saved"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            ShowParty(party);
            var refreshed = await service.GetPartyByCodeAsync(CurrentCompanyCode, PartyKind, party.Code);
            if (refreshed is not null)
                ShowParty(refreshed);
            await RefreshBalanceAsync();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    /// <summary>Pre-fills the next sequential party code from the
    /// central allocator (NUMBERING_STUDY) for a NEW party; the field
    /// stays editable before first save (it doubles as the load key).
    /// Failures are reported through the error catalog and leave the
    /// field empty.</summary>
    private async Task PrefillNextCodeAsync()
    {
        try
        {
            if (_loadedId is not null || !string.IsNullOrWhiteSpace(_txtCode.Text)) return;
            var service = AppHost.MasterCards;
            if (service is null) return;
            var code = await service.NextPartyCodeAsync(CurrentCompanyCode, PartyKind);
            if (_loadedId is null && string.IsNullOrWhiteSpace(_txtCode.Text))
                _txtCode.Text = code;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NumberingAllocationFailed, ex, "CstCard.PrefillNextCode");
        }
    }

    private void ResetCard()
    {
        _childrenLoaded = true;
        _loadedCode = string.Empty;
        _loadedId = null;
        _txtCode.Text = string.Empty;
        _txtNameAr.Text = string.Empty;
        _txtNameEn.Text = string.Empty;
        _txtTaxNo.Text = string.Empty;
        _txtCrNo.Text = string.Empty;
        _txtCreditLimit.Text = "0.00";
        _txtCreditDays.Text = "30";
        _cbPriceTier.SelectedIndex = 0;
        _txtGlAcc.Text = string.Empty;
        _txtPhone.Text = string.Empty;
        _txtMobile.Text = string.Empty;
        _txtEmail.Text = string.Empty;
        _txtAddress.Text = string.Empty;
        _txtNotes.Text = string.Empty;
        _chkActive.IsChecked = true;
        _cbGroup.SelectedItem = null;
        _txtCurrency.Text = string.Empty;
        _cbRisk.SelectedIndex = 0;
        _chkBlacklisted.IsChecked = false;
        _txtBlacklistReason.Text = string.Empty;
        _loadedBlacklistedAt = null;
        _loadedBlacklistedBy = null;
        _lblOpening.Text = string.Empty;
        _contacts.Clear();
        _addresses.Clear();
        _branches.Clear();
        UpdateBalances(0, 0);
        _ = _nav?.RefreshAsync();
        _ = PrefillNextCodeAsync();
    }

    private void UpdateBalances(decimal debit, decimal credit)
    {
        // Step 4 (sweep C-3): a supplier's balance is what the company
        // OWES (credit - debit); customers show debit - credit. The raw
        // totals below stay as recorded in the ledger.
        var balance = PartyKind == PartyKinds.Supplier ? credit - debit : debit - credit;
        _lblCurBal.Text = $"{T("CustCard.Balance")}: {balance.ToString("N2", CultureInfo.CurrentCulture)}";
        _lblCurBal.FontWeight = FontWeights.Bold;
        _lblTotDr.Text = $"{T("CustCard.TotalDebit")}: {debit.ToString("N2", CultureInfo.CurrentCulture)}";
        _lblTotCr.Text = $"{T("CustCard.TotalCredit")}: {credit.ToString("N2", CultureInfo.CurrentCulture)}";
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("CustCard.Title");
        if (_groups.Count > 0)
            BindGroupOptions();

        _applyingKind = true;
        try
        {
            _cbType.Items.Clear();
            _cbType.Items.Add(T("CustCard.Customer"));
            _cbType.Items.Add(T("CustCard.Supplier"));
            _cbType.SelectedIndex = _partyKind == PartyKinds.Supplier ? 1 : 0;
        }
        finally { _applyingKind = false; }

        _chkActive.Content = T("MasterCards.Active");
        BindRiskOptions();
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
        if (string.IsNullOrWhiteSpace(text))
            return 0;
        if (int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var v) ||
            int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v))
            return v;
        throw new InvalidOperationException("Invalid number format.");
    }
}
