using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using ShouTech.App.Interaction;
using ShouTech.App.Services;
using ShouTech.Domain;
using ShouTech.Infrastructure;

namespace ShouTech.App.Views;

/// <summary>
/// Warranty window (sales Level 3, migration 105, workstream W10) —
/// one window for the whole after-sales warranty pillar:
///   * Warranties: the register of warranties (one per sold serial,
///     derived from the migration-054 serial records). Actions:
///     "Register warranties" scans a posted invoice / POS sale number
///     and registers every sold serial that lacks a warranty
///     (idempotent; posting itself is never hooked), manual
///     registration by serial lookup, and Void.
///   * Claims: claims filed against the selected warranty, with the
///     decision workflow. Filing against an expired / void warranty
///     is SAL-7026. An approved claim with action Return first creates
///     an RMA through SrtRepo (the returns machinery owns it) and the
///     claim links it.
/// Status shown is the EFFECTIVE status (Void terminal; otherwise the
/// stored expiry decides Active vs Expired). RBAC:
/// SALES.WARRANTY.VIEW gates the window, SALES.WARRANTY.MANAGE the
/// writes; the claim-created RMA additionally flows through
/// SrtRepo.CreateRma under the caller's return permissions.
/// </summary>
public sealed class WarrantyWin : BaseWin
{
    protected override string? ScheduleTintName => "Reed";

    private readonly WarrantyService? _service;
    private readonly List<WarrantyRow> _warranties = new();
    private readonly List<WarrantyClaimRecord> _claims = new();
    private readonly List<(TextBlock Label, string Key)> _labels = new();
    private readonly List<(DataGridColumn Column, string Key)> _headers = new();

    private readonly TabControl _tabs = new();
    private readonly TabItem _warrantiesTab = new();
    private readonly TabItem _claimsTab = new();
    private readonly TextBlock _statusBar = new();

    // Warranties tab
    private readonly DataGrid _warrantyGrid = new();
    private readonly TextBox _invoiceNo = new();
    private readonly TextBox _defaultMonths = new();
    private readonly TextBox _serialNo = new();
    private readonly TextBox _manualMonths = new();
    private readonly TextBox _terms = new();
    private readonly Button _registerFromInvoiceButton = new();
    private readonly Button _registerManualButton = new();
    private readonly Button _voidButton = new();
    private readonly Button _refreshWarrantiesButton = new();
    private WarrantyRecord? _selectedWarranty;

    // Claims tab
    private readonly DataGrid _claimGrid = new();
    private readonly TextBox _claimIssue = new();
    private readonly DatePicker _claimDate = new();
    private readonly ComboBox _claimAction = new();
    private readonly TextBox _claimNote = new();
    // P1 claim execution (migration 182): Replace needs the
    // replacement serial + warehouse; Repair may carry a cost and
    // the credit account it is booked against (payable by default).
    private readonly TextBox _replacementSerial = new();
    private readonly ComboBox _replacementWarehouse = new() { IsEditable = true };
    // Repair parts (migration 186): pending parts are entered here and
    // sent with a Repair approval; after the decision the same grid
    // shows the persisted part lines the engine issued from stock.
    private readonly ComboBox _partMaterial = new() { IsEditable = true };
    private readonly ComboBox _partWarehouse = new() { IsEditable = true };
    private readonly TextBox _partQty = new() { Text = "1" };
    private readonly TextBox _partSerial = new();
    private readonly Button _addPartButton = new();
    private readonly Button _removePartButton = new();
    private readonly DataGrid _partsGrid = new();
    private readonly List<PartRow> _partRows = new();
    private readonly List<WarrantyRepairPart> _pendingParts = new();
    private readonly TextBox _repairCost = new();
    private readonly TextBox _repairAccount = new() { Text = "2201" };
    private readonly Button _fileClaimButton = new();
    private readonly Button _approveClaimButton = new();
    private readonly Button _rejectClaimButton = new();
    private readonly Button _refreshClaimsButton = new();

    private readonly Button _closeButton = new();

    /// <summary>Grid row: the warranty plus its effective status.</summary>
    /// <summary>Parts-grid row: a pending part (no cost yet) or a
    /// persisted issued part with its valuation cost.</summary>
    public sealed record PartRow(
        string Material, string Warehouse, decimal Qty, string? SerialNo, string TotalCost);

    public sealed record WarrantyRow(
        long Id, string SerialNo, string MaterialCode, string PartyName, string SourceDocNo,
        string SaleDate, int WarrantyMonths, string ExpiryDate, string Status);

    public WarrantyWin()
    {
        _service = AppHost.Warranties;
        Width = 1120;
        Height = 640;
        MinWidth = 660;
        MinHeight = 360;
        BuildUi();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.Has(PermCat.Sales.WarrantyView))
        {
            MessageBox.Show(this, T("Warranty.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
            return;
        }
        RefreshWarranties();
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

        var bar = new WrapPanel { Orientation = Orientation.Horizontal };
        FlowAlign.End(bar);
        StyleButton(_closeButton, "Common.Close");
        _closeButton.Click += (_, _) => Close();
        bar.Children.Add(_closeButton);
        var barBorder = new Border
        {
            Child = bar,
            Padding = new Thickness(0, 8, 0, 0),
            Margin = new Thickness(0, 8, 0, 0),
            BorderThickness = new Thickness(0, 1, 0, 0)
        };
        barBorder.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        DockPanel.SetDock(barBorder, Dock.Bottom);
        root.Children.Add(barBorder);

        _warrantiesTab.Content = BuildWarrantiesTab();
        _claimsTab.Content = BuildClaimsTab();
        _tabs.Items.Add(_warrantiesTab);
        _tabs.Items.Add(_claimsTab);
        root.Children.Add(_tabs);

        Content = root;
        ApplyLocalizedText();
    }

    private DockPanel BuildWarrantiesTab()
    {
        var panel = new DockPanel { Margin = new Thickness(8) };

        var actions = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        AddActionField(actions, "Warranty.InvoiceNo", _invoiceNo, 130);
        AddActionField(actions, "Warranty.DefaultMonths", _defaultMonths, 60);
        AddActionField(actions, "Warranty.SerialNo", _serialNo, 150);
        AddActionField(actions, "Warranty.ManualMonths", _manualMonths, 60);
        AddActionField(actions, "Warranty.Terms", _terms, 220);
        DockPanel.SetDock(actions, Dock.Top);
        panel.Children.Add(actions);
        // Enter searches the register and highlights the matching
        // row; registering stays on its explicit buttons.
        AttachEnterAction(_invoiceNo, () => FindWarrantyRow(_invoiceNo.Text, bySerial: false));
        AttachEnterAction(_serialNo, () => FindWarrantyRow(_serialNo.Text, bySerial: true));

        var bar = BottomBar(_registerFromInvoiceButton, _registerManualButton, _voidButton, _refreshWarrantiesButton);
        StyleButton(_registerFromInvoiceButton, "Warranty.RegisterFromInvoice");
        StyleButton(_registerManualButton, "Warranty.RegisterManual");
        StyleButton(_voidButton, "Warranty.Void");
        StyleButton(_refreshWarrantiesButton, "Common.Refresh");
        _registerFromInvoiceButton.Click += (_, _) => RegisterFromInvoice();
        _registerManualButton.Click += (_, _) => RegisterManual();
        _voidButton.Click += (_, _) => VoidSelected();
        _refreshWarrantiesButton.Click += (_, _) => RefreshWarranties();
        DockPanel.SetDock(bar, Dock.Bottom);
        panel.Children.Add(bar);

        ConfigureGrid(_warrantyGrid);
        _warrantyGrid.Columns.Add(TextCol("Warranty.Col.Serial", nameof(WarrantyRow.SerialNo), 140));
        _warrantyGrid.Columns.Add(TextCol("Warranty.Col.Material", nameof(WarrantyRow.MaterialCode), 110));
        _warrantyGrid.Columns.Add(TextCol("Warranty.Col.Party", nameof(WarrantyRow.PartyName), 170));
        _warrantyGrid.Columns.Add(TextCol("Warranty.Col.SourceDoc", nameof(WarrantyRow.SourceDocNo), 110));
        _warrantyGrid.Columns.Add(TextCol("Warranty.Col.SaleDate", nameof(WarrantyRow.SaleDate), 95));
        _warrantyGrid.Columns.Add(TextCol("Warranty.Col.Months", nameof(WarrantyRow.WarrantyMonths), 70, numeric: true));
        _warrantyGrid.Columns.Add(TextCol("Warranty.Col.Expiry", nameof(WarrantyRow.ExpiryDate), 95));
        _warrantyGrid.Columns.Add(TextCol("Warranty.Col.Status", nameof(WarrantyRow.Status), 85));
        _warrantyGrid.SelectionChanged += (_, _) => OnWarrantySelected();
        panel.Children.Add(_warrantyGrid);
        return panel;
    }

    private DockPanel BuildClaimsTab()
    {
        var panel = new DockPanel { Margin = new Thickness(8) };

        var actions = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        AddActionField(actions, "Warranty.ClaimIssue", _claimIssue, 260);
        AddActionField(actions, "Warranty.ClaimDate", _claimDate, 130);
        AddActionField(actions, "Warranty.ClaimAction", _claimAction, 110);
        AddActionField(actions, "Warranty.ResolutionNote", _claimNote, 260);
        AddActionField(actions, "Warranty.ReplacementSerial", _replacementSerial, 150);
        AddActionField(actions, "Warranty.ReplacementWarehouse", _replacementWarehouse, 80);
        AddActionField(actions, "Warranty.RepairCost", _repairCost, 90);
        AddActionField(actions, "Warranty.RepairAccount", _repairAccount, 90);
        AddActionField(actions, "Warranty.PartMaterial", _partMaterial, 200);
        AddActionField(actions, "Warranty.PartWarehouse", _partWarehouse, 170);
        AddActionField(actions, "Warranty.PartQty", _partQty, 60);
        AddActionField(actions, "Warranty.PartSerial", _partSerial, 130);
        _partMaterial.SelectionChanged += (_, _) => FillPartWarehouse();
        _claimAction.ItemsSource = WarrantyClaimActions.All;
        _claimAction.SelectedItem = WarrantyClaimActions.Repair;
        _claimDate.SelectedDate = DateTime.Today;
        DockPanel.SetDock(actions, Dock.Top);
        panel.Children.Add(actions);

        var bar = BottomBar(_addPartButton, _removePartButton, _fileClaimButton, _approveClaimButton, _rejectClaimButton, _refreshClaimsButton);
        StyleButton(_addPartButton, "Warranty.AddPart");
        StyleButton(_removePartButton, "Warranty.RemovePart");
        _addPartButton.Click += (_, _) => AddPendingPart();
        _removePartButton.Click += (_, _) => RemovePendingPart();
        StyleButton(_fileClaimButton, "Warranty.FileClaim");
        StyleButton(_approveClaimButton, "Warranty.ApproveClaim");
        StyleButton(_rejectClaimButton, "Warranty.RejectClaim");
        StyleButton(_refreshClaimsButton, "Common.Refresh");
        _fileClaimButton.Click += (_, _) => FileClaim();
        _approveClaimButton.Click += (_, _) => DecideClaim(approve: true);
        _rejectClaimButton.Click += (_, _) => DecideClaim(approve: false);
        _refreshClaimsButton.Click += (_, _) => RefreshClaims();
        DockPanel.SetDock(bar, Dock.Bottom);
        panel.Children.Add(bar);

        ConfigureGrid(_claimGrid);
        _claimGrid.Columns.Add(TextCol("Warranty.Col.ClaimDate", nameof(WarrantyClaimRecord.ClaimDate), 95));
        _claimGrid.Columns.Add(TextCol("Warranty.Col.Issue", nameof(WarrantyClaimRecord.Issue), 260));
        _claimGrid.Columns.Add(TextCol("Warranty.Col.Decision", nameof(WarrantyClaimRecord.Decision), 90));
        _claimGrid.Columns.Add(TextCol("Warranty.Col.Action", nameof(WarrantyClaimRecord.Action), 85));
        _claimGrid.Columns.Add(TextCol("Warranty.Col.Resolution", nameof(WarrantyClaimRecord.ResolutionNote), 220));
        _claimGrid.Columns.Add(TextCol("Warranty.Col.Rma", nameof(WarrantyClaimRecord.RmaId), 70, numeric: true));
        _claimGrid.Columns.Add(TextCol("Warranty.Col.Replacement", nameof(WarrantyClaimRecord.ReplacementSerialNo), 130));
        _claimGrid.Columns.Add(TextCol("Warranty.Col.RepairCost", nameof(WarrantyClaimRecord.RepairCost), 90, numeric: true));
        _claimGrid.SelectionChanged += (_, _) => RefreshParts();
        ConfigureGrid(_partsGrid);
        _partsGrid.Columns.Add(TextCol("Warranty.Col.PartMaterial", nameof(PartRow.Material), 240));
        _partsGrid.Columns.Add(TextCol("Warranty.Col.PartWarehouse", nameof(PartRow.Warehouse), 180));
        _partsGrid.Columns.Add(TextCol("Warranty.Col.PartQty", nameof(PartRow.Qty), 70, numeric: true));
        _partsGrid.Columns.Add(TextCol("Warranty.Col.PartSerial", nameof(PartRow.SerialNo), 140));
        _partsGrid.Columns.Add(TextCol("Warranty.Col.PartCost", nameof(PartRow.TotalCost), 100, numeric: true));
        var split = new Grid();
        split.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star) });
        split.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_claimGrid, 0);
        Grid.SetRow(_partsGrid, 1);
        _partsGrid.Margin = new Thickness(0, 8, 0, 0);
        split.Children.Add(_claimGrid);
        split.Children.Add(_partsGrid);
        panel.Children.Add(split);
        return panel;
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("Warranty.Title");
        _warrantiesTab.Header = T("Warranty.Warranties");
        _claimsTab.Header = T("Warranty.Claims");
        foreach (var (label, key) in _labels)
            label.Text = T(key);
        foreach (var (column, key) in _headers)
            column.Header = T(key);
        foreach (var b in new[]
        {
            _closeButton, _registerFromInvoiceButton, _registerManualButton, _voidButton, _refreshWarrantiesButton,
            _fileClaimButton, _approveClaimButton, _rejectClaimButton, _refreshClaimsButton,
            _addPartButton, _removePartButton
        })
            if (b.Tag is string key)
                b.Content = T(key);
    }

    // ------------------------------------------------------------------
    // Warranties
    // ------------------------------------------------------------------
    private void RefreshWarranties()
    {
        try
        {
            if (_service is null) { _statusBar.Text = T("Warranty.ServiceUnavailable"); return; }
            var today = DateOnly.FromDateTime(DateTime.Today);
            LoadPartOptions();
            var rows = _service.ListWarranties(CurrentCompanyCode);
            _warranties.Clear();
            _warranties.AddRange(rows.Select(w => new WarrantyRow(
                w.Id, w.SerialNo, w.MaterialCode, w.PartyName, w.SourceDocNo,
                w.SaleDate, w.WarrantyMonths, w.ExpiryDate, w.EffectiveStatus(today))));
            var keepId = _selectedWarranty?.Id;
            _warrantyGrid.ItemsSource = null;
            _warrantyGrid.ItemsSource = _warranties;
            var keep = _warranties.FirstOrDefault(w => w.Id == keepId);
            if (keep is not null)
                SelectGridRow(_warrantyGrid, keep);
            else
                SelectFirstGridRow(_warrantyGrid);
            _statusBar.Text = Tf("Warranty.StatusLine", _warranties.Count);
        }
        catch (Exception ex) { Report(ex, "WarrantyWin.RefreshWarranties"); }
    }

    private void FindWarrantyRow(string query, bool bySerial)
    {
        var q = query.Trim();
        if (q.Length == 0)
            return;
        var row = _warranties.FirstOrDefault(w => string.Equals(
            bySerial ? w.SerialNo : w.SourceDocNo, q, StringComparison.OrdinalIgnoreCase))
            ?? _warranties.FirstOrDefault(w => (bySerial ? w.SerialNo : w.SourceDocNo)
                .Contains(q, StringComparison.OrdinalIgnoreCase));
        if (row is not null)
            SelectGridRow(_warrantyGrid, row);
        else
            _statusBar.Text = Tf("Warranty.StatusLine", 0);
    }

    private void OnWarrantySelected()
    {
        _selectedWarranty = null;
        if (_warrantyGrid.SelectedItem is WarrantyRow row && _service is not null)
            _selectedWarranty = _service.GetWarranty(CurrentCompanyCode, row.Id);
        RefreshClaims();
    }

    private void RegisterFromInvoice()
    {
        try
        {
            if (_service is null) throw new InvalidOperationException(T("Warranty.ServiceUnavailable"));
            EnsureManage();
            var docNo = NullIfBlank(_invoiceNo.Text) ?? throw new InvalidOperationException(T("Warranty.InvoiceRequired"));
            var months = ParseInt(_defaultMonths.Text);
            var result = _service.RegisterFromDocument(CurrentCompanyCode, null, docNo, months,
                NullIfBlank(_terms.Text), CurrentUserId);
            _statusBar.Text = Tf("Warranty.RegisteredStatus", result.Registered, result.Skipped);
            RefreshWarranties();
        }
        catch (Exception ex) { Report(ex, "WarrantyWin.RegisterFromInvoice"); }
    }

    private void RegisterManual()
    {
        try
        {
            if (_service is null) throw new InvalidOperationException(T("Warranty.ServiceUnavailable"));
            EnsureManage();
            var serialNo = NullIfBlank(_serialNo.Text) ?? throw new InvalidOperationException(T("Warranty.SerialRequired"));
            var warranty = _service.RegisterManual(CurrentCompanyCode, serialNo, ParseInt(_manualMonths.Text),
                NullIfBlank(_terms.Text), CurrentUserId);
            _statusBar.Text = Tf("Warranty.ManualRegisteredStatus", warranty.SerialNo, warranty.ExpiryDate);
            RefreshWarranties();
        }
        catch (Exception ex) { Report(ex, "WarrantyWin.RegisterManual"); }
    }

    private void VoidSelected()
    {
        try
        {
            if (_service is null || _selectedWarranty is null)
                throw new InvalidOperationException(T("Warranty.SelectWarranty"));
            EnsureManage();
            _service.VoidWarranty(CurrentCompanyCode, _selectedWarranty.Id, CurrentUserId);
            RefreshWarranties();
        }
        catch (Exception ex) { Report(ex, "WarrantyWin.VoidSelected"); }
    }

    // ------------------------------------------------------------------
    // Claims
    // ------------------------------------------------------------------
    private void RefreshClaims()
    {
        try
        {
            if (_service is null || _selectedWarranty is null)
            {
                _claims.Clear();
                _claimGrid.ItemsSource = null;
                _claimGrid.ItemsSource = _claims;
                return;
            }
            var keepClaimId = (_claimGrid.SelectedItem as WarrantyClaimRecord)?.Id;
            var rows = _service.ListClaims(CurrentCompanyCode, _selectedWarranty.Id);
            _claims.Clear();
            _claims.AddRange(rows);
            _claimGrid.ItemsSource = null;
            _claimGrid.ItemsSource = _claims;
            var keepClaim = _claims.FirstOrDefault(c => c.Id == keepClaimId)
                ?? _claims.LastOrDefault();
            if (keepClaim is not null)
                SelectGridRow(_claimGrid, keepClaim);
            RefreshParts();
        }
        catch (Exception ex) { Report(ex, "WarrantyWin.RefreshClaims"); }
    }

    private void FileClaim()
    {
        try
        {
            if (_service is null || _selectedWarranty is null)
                throw new InvalidOperationException(T("Warranty.SelectWarranty"));
            EnsureManage();
            var issue = NullIfBlank(_claimIssue.Text) ?? throw new InvalidOperationException(T("Warranty.IssueRequired"));
            var date = _claimDate.SelectedDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                ?? throw new InvalidOperationException(T("Warranty.ClaimDateRequired"));
            _service.FileClaim(CurrentCompanyCode, _selectedWarranty.Id, issue, date, CurrentUserId);
            _statusBar.Text = T("Warranty.ClaimFiled");
            RefreshClaims();
        }
        catch (Exception ex) { Report(ex, "WarrantyWin.FileClaim"); }
    }

    private void DecideClaim(bool approve)
    {
        try
        {
            if (_service is null || _selectedWarranty is null || _claimGrid.SelectedItem is not WarrantyClaimRecord claim)
                throw new InvalidOperationException(T("Warranty.SelectClaim"));
            EnsureManage();
            var action = approve ? _claimAction.SelectedItem as string ?? WarrantyClaimActions.Repair : null;
            long? rmaId = null;
            if (approve && action == WarrantyClaimActions.Return)
            {
                // The RMA is created FIRST, through the returns
                // machinery, so the claim can link a real request; the
                // claim decision then records the link atomically.
                rmaId = CreateClaimRma(claim);
            }
            var replacementSerial = approve && action == WarrantyClaimActions.Replace
                ? NullIfBlank(_replacementSerial.Text)
                    ?? throw new InvalidOperationException(T("Warranty.ReplacementRequired"))
                : null;
            long? replacementWarehouse = null;
            if (approve && action == WarrantyClaimActions.Replace)
            {
                replacementWarehouse = SelectedWarehouse(_replacementWarehouse)?.WarehouseId
                    ?? throw new InvalidOperationException(T("Warranty.ReplacementRequired"));
            }
            var repairCost = 0m;
            string? repairAccount = null;
            if (approve && action == WarrantyClaimActions.Repair
                && !string.IsNullOrWhiteSpace(_repairCost.Text))
            {
                if (!decimal.TryParse(_repairCost.Text.Trim(), NumberStyles.Number,
                        CultureInfo.CurrentCulture, out repairCost)
                    && !decimal.TryParse(_repairCost.Text.Trim(), NumberStyles.Number,
                        CultureInfo.InvariantCulture, out repairCost))
                    throw new InvalidOperationException(T("Warranty.RepairCostInvalid"));
                if (repairCost < 0)
                    throw new InvalidOperationException(T("Warranty.RepairCostInvalid"));
                if (repairCost > 0)
                    repairAccount = NullIfBlank(_repairAccount.Text)
                        ?? throw new InvalidOperationException(T("Warranty.RepairAccountRequired"));
            }
            _service.DecideClaim(CurrentCompanyCode, claim.Id, approve, action,
                NullIfBlank(_claimNote.Text), CurrentUserId, rmaId,
                replacementSerialNo: replacementSerial,
                replacementWarehouseId: replacementWarehouse,
                repairCost: repairCost,
                repairCreditAccountCode: repairAccount,
                repairParts: approve && action == WarrantyClaimActions.Repair
                    ? _pendingParts.ToList() : null);
            _pendingParts.Clear();
            _statusBar.Text = T("Warranty.ClaimDecided");
            RefreshClaims();
            RefreshWarranties();
        }
        catch (Exception ex) { Report(ex, "WarrantyWin.DecideClaim"); }
    }

    private void LoadPartOptions()
    {
        if (_service is null) return;
        var material = SelectedMaterial();
        var partWarehouse = SelectedWarehouse(_partWarehouse);
        var replacementWarehouse = SelectedWarehouse(_replacementWarehouse);
        _partMaterial.ItemsSource = _service.ListPartMaterials(CurrentCompanyCode);
        var warehouses = _service.ListWarehouses(CurrentCompanyCode);
        _partWarehouse.ItemsSource = warehouses;
        _replacementWarehouse.ItemsSource = warehouses;
        if (material is not null)
            _partMaterial.SelectedItem = (_partMaterial.ItemsSource as IEnumerable<WarrantyPartMaterial>)
                ?.FirstOrDefault(m => m.MaterialId == material.MaterialId);
        if (partWarehouse is not null)
            _partWarehouse.SelectedItem = warehouses.FirstOrDefault(w => w.WarehouseId == partWarehouse.WarehouseId);
        if (replacementWarehouse is not null)
            _replacementWarehouse.SelectedItem = warehouses.FirstOrDefault(w => w.WarehouseId == replacementWarehouse.WarehouseId);
    }

    /// <summary>Typed partial material code/name resolves only on
    /// an exact or unique match; ambiguous text never silently
    /// takes the first material. A stale selection under edited
    /// text does not win over the typed text.</summary>
    private WarrantyPartMaterial? SelectedMaterial()
    {
        var text = _partMaterial.Text.Trim();
        if (_partMaterial.SelectedItem is WarrantyPartMaterial selected
            && (text.Length == 0
                || string.Equals(selected.Code, text, StringComparison.OrdinalIgnoreCase)
                || string.Equals(selected.ToString(), text, StringComparison.OrdinalIgnoreCase)))
            return selected;
        if (text.Length == 0) return null;
        var options = (_partMaterial.ItemsSource as IEnumerable<WarrantyPartMaterial>)
            ?.ToList() ?? new List<WarrantyPartMaterial>();
        var exact = options.FirstOrDefault(m =>
            string.Equals(m.Code, text, StringComparison.OrdinalIgnoreCase)
            || string.Equals(m.Name, text, StringComparison.OrdinalIgnoreCase)
            || string.Equals(m.ToString(), text, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact;
        var matches = options.Where(m =>
            m.Code.Contains(text, StringComparison.OrdinalIgnoreCase)
            || m.Name.Contains(text, StringComparison.OrdinalIgnoreCase)).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    private static WarrantyWarehouse? SelectedWarehouse(ComboBox combo)
    {
        var text = combo.Text.Trim();
        if (combo.SelectedItem is WarrantyWarehouse selected
            && (text.Length == 0
                || string.Equals(selected.Code, text, StringComparison.OrdinalIgnoreCase)
                || string.Equals(selected.ToString(), text, StringComparison.OrdinalIgnoreCase)))
            return selected;
        if (text.Length == 0) return null;
        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) && id > 0)
            return new WarrantyWarehouse(id, text, string.Empty);
        var options = (combo.ItemsSource as IEnumerable<WarrantyWarehouse>)
            ?.ToList() ?? new List<WarrantyWarehouse>();
        var exact = options.FirstOrDefault(w =>
            string.Equals(w.Code, text, StringComparison.OrdinalIgnoreCase)
            || string.Equals(w.Name, text, StringComparison.OrdinalIgnoreCase)
            || string.Equals(w.ToString(), text, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact;
        var matches = options.Where(w =>
            w.Code.Contains(text, StringComparison.OrdinalIgnoreCase)
            || w.Name.Contains(text, StringComparison.OrdinalIgnoreCase)).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    private long _partMaterialId;

    /// <summary>Part row-fill: choosing the part material fills
    /// the warehouse from the material card's default warehouse
    /// (a changed material refills it; the same material keeps a
    /// manual warehouse) and defaults the quantity to 1.</summary>
    private void FillPartWarehouse()
    {
        try
        {
            var material = SelectedMaterial();
            if (material is null)
                return;
            var changed = _partMaterialId != material.MaterialId;
            _partMaterialId = material.MaterialId;
            if (string.IsNullOrWhiteSpace(_partQty.Text)
                || _partQty.Text.Trim() == "0")
                _partQty.Text = "1";
            if (!changed && SelectedWarehouse(_partWarehouse) is not null)
                return;
            var card = MatRepo.LoadById(material.MaterialId, includeChildren: false);
            var code = card?.DefaultWarehouse?.Trim();
            if (string.IsNullOrWhiteSpace(code))
                return;
            var warehouse = (_partWarehouse.ItemsSource as IEnumerable<WarrantyWarehouse>)
                ?.FirstOrDefault(w => string.Equals(
                    w.Code, code, StringComparison.OrdinalIgnoreCase));
            if (warehouse is not null)
                _partWarehouse.SelectedItem = warehouse;
        }
        catch (Exception ex) { Report(ex, "WarrantyWin.FillPartWarehouse"); }
    }

    private void AddPendingPart()
    {
        try
        {
            EnsureManage();
            var material = SelectedMaterial()
                ?? throw new InvalidOperationException(T("Warranty.PartMaterialRequired"));
            var warehouse = SelectedWarehouse(_partWarehouse)
                ?? throw new InvalidOperationException(T("Warranty.PartWarehouseRequired"));
            if ((!decimal.TryParse(_partQty.Text.Trim(), NumberStyles.Number,
                    CultureInfo.CurrentCulture, out var qty)
                && !decimal.TryParse(_partQty.Text.Trim(), NumberStyles.Number,
                    CultureInfo.InvariantCulture, out qty)) || qty <= 0)
                throw new InvalidOperationException(T("Warranty.PartQtyInvalid"));
            _pendingParts.Add(new WarrantyRepairPart(
                material.MaterialId, warehouse.WarehouseId, qty, NullIfBlank(_partSerial.Text)));
            _partSerial.Clear();
            RefreshParts();
        }
        catch (Exception ex) { Report(ex, "WarrantyWin.AddPendingPart"); }
    }

    private void RemovePendingPart()
    {
        var index = _partsGrid.SelectedIndex;
        if (index < 0 || index >= _pendingParts.Count) return;
        _pendingParts.RemoveAt(index);
        RefreshParts();
    }

    /// <summary>Pending parts while the claim is undecided; the
    /// persisted issued lines (with cost) once it is decided.</summary>
    private void RefreshParts()
    {
        try
        {
            _partRows.Clear();
            if (_service is not null
                && _claimGrid.SelectedItem is WarrantyClaimRecord claim
                && claim.Decision != WarrantyClaimDecisions.Pending)
            {
                foreach (var part in _service.ListClaimParts(CurrentCompanyCode, claim.Id))
                    _partRows.Add(new PartRow(
                        string.IsNullOrWhiteSpace(part.MaterialName)
                            ? part.MaterialCode : $"{part.MaterialCode} — {part.MaterialName}",
                        part.WarehouseId.ToString(CultureInfo.InvariantCulture),
                        part.Qty, part.SerialNo,
                        part.TotalCost.ToString("0.00", CultureInfo.InvariantCulture)));
            }
            else
            {
                var materials = (_partMaterial.ItemsSource as IEnumerable<WarrantyPartMaterial>)
                    ?.ToDictionary(m => m.MaterialId);
                var warehouses = (_partWarehouse.ItemsSource as IEnumerable<WarrantyWarehouse>)
                    ?.ToDictionary(w => w.WarehouseId);
                foreach (var part in _pendingParts)
                    _partRows.Add(new PartRow(
                        materials is not null && materials.TryGetValue(part.MaterialId, out var m)
                            ? m.ToString() : part.MaterialId.ToString(CultureInfo.InvariantCulture),
                        warehouses is not null && warehouses.TryGetValue(part.WarehouseId, out var w)
                            ? w.ToString() : part.WarehouseId.ToString(CultureInfo.InvariantCulture),
                        part.Qty, part.SerialNo, string.Empty));
            }
            _partsGrid.ItemsSource = null;
            _partsGrid.ItemsSource = _partRows;
        }
        catch (Exception ex) { Report(ex, "WarrantyWin.RefreshParts"); }
    }

    /// <summary>Builds the RMA an approved Return claim creates: one
    /// line for the claimed serial's material (qty 1), sourced from the
    /// warranty's source invoice when it has one, reason DEFECTIVE
    /// (the W6 master code for a unit coming back faulty).</summary>
    private long CreateClaimRma(WarrantyClaimRecord claim)
    {
        var warranty = _selectedWarranty
            ?? throw new InvalidOperationException(T("Warranty.SelectWarranty"));
        var hasSource = warranty.SourceDocId is > 0 && !string.IsNullOrWhiteSpace(warranty.SourceDocNo);
        var lines = new List<SrtRepo.RmaLine>
        {
            new(0, warranty.MaterialId, warranty.MaterialCode,
                $"Warranty claim {claim.Id} — serial {warranty.SerialNo}", string.Empty, 1m, 0m)
        };
        return SrtRepo.CreateRma(
            warranty.PartyId, warranty.PartyName,
            hasSource ? "INV" : "NONE",
            hasSource ? warranty.SourceDocId : null,
            hasSource ? warranty.SourceDocNo : string.Empty,
            "DEFECTIVE",
            $"Warranty claim {claim.Id} on serial {warranty.SerialNo}: {claim.Issue}",
            lines, CurrentUserId);
    }

    // ------------------------------------------------------------------
    // Helpers (CommWin pattern)
    // ------------------------------------------------------------------
    private static void EnsureManage()
    {
        if (!AppHost.Permissions.Has(PermCat.Sales.WarrantyManage))
            throw new InvalidOperationException(T("Warranty.PermissionDenied"));
    }

    private void Report(Exception ex, string context)
    {
        AppHost.Errors.Report(ex is AppError appError ? appError.Code : ErrorCodes.WindowOperationFailed, ex, context);
        MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private void AddActionField(Panel panel, string key, Control control, double width)
    {
        var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        _labels.Add((label, key));
        panel.Children.Add(label);
        control.Width = width;
        control.Margin = new Thickness(0, 0, 2, 2);
        control.VerticalAlignment = VerticalAlignment.Center;
        panel.Children.Add(control);
    }

    private static Border BottomBar(params Button[] buttons)
    {
        var bar = new WrapPanel { Orientation = Orientation.Horizontal };
        FlowAlign.End(bar);
        foreach (var button in buttons) bar.Children.Add(button);
        var border = new Border
        {
            Child = bar,
            Padding = new Thickness(0, 8, 0, 0),
            Margin = new Thickness(0, 8, 0, 0),
            BorderThickness = new Thickness(0, 1, 0, 0)
        };
        border.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        return border;
    }

    private static void ConfigureGrid(DataGrid grid) => F2Ui.ConfigureGrid(grid);

    private DataGridTextColumn TextCol(string key, string path, double width, bool numeric = false)
    {
        var column = new DataGridTextColumn
        {
            Binding = new Binding(path),
            Width = new DataGridLength(width)
        };
        if (numeric)
            column.ElementStyle = TryFindResource("VisuDataGridNumericCellStyle") as Style ?? F2Ui.CenterAlignStyle;
        _headers.Add((column, key));
        return column;
    }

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

    private static int ParseInt(string? value)
        => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
}
