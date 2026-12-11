using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using ShouTech.App.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Infrastructure;

namespace ShouTech.App.Views;

/// <summary>
/// Unified approval window (migration 176): pending inbox with
/// approve/reject, per-kind policy editor (amount tiers, sequential
/// steps, escalation/expiry), time-boxed delegations, and a submit
/// form for documents whose window has no submit button yet. All rules
/// live in ApprSvc; this window only collects input and passes the
/// shell permission check into the service, which enforces it.
/// Opened from Options beside the sales-approval toggle.
/// </summary>
public sealed class ApprWin : BaseWin
{
    protected override string? ScheduleTintName => "Peach";

    private readonly List<(TextBlock Label, string Key)> _labels = new();
    private readonly List<(DataGridColumn Column, string Key)> _headers = new();
    private readonly TabControl _tabs = new();
    private readonly TabItem _inboxTab = new();
    private readonly TabItem _policyTab = new();
    private readonly TabItem _delegateTab = new();
    private readonly TabItem _submitTab = new();
    private readonly TextBlock _statusBar = new();
    private readonly Button _refreshButton = new();
    private readonly Button _closeButton = new();

    // Inbox
    private readonly DataGrid _inboxGrid = new();
    private readonly TextBox _reasonBox = new();
    private readonly Button _approveButton = new();
    private readonly Button _rejectButton = new();
    private readonly Button _escalateButton = new();

    // Policy
    private readonly ComboBox _kindBox = new();
    private readonly CheckBox _enabledBox = new();
    private readonly TextBox _escalationBox = new();
    private readonly TextBox _expiryBox = new();
    private readonly DataGrid _stepsGrid = new();
    private readonly ObservableCollection<StepRow> _steps = new();
    private readonly Button _addStepButton = new();
    private readonly Button _removeStepButton = new();
    private readonly Button _savePolicyButton = new();
    private List<ApprPolicy> _policies = new();

    // Delegations
    private readonly DataGrid _delegateGrid = new();
    private readonly TextBox _delegatorBox = new();
    private readonly TextBox _delegateBox = new();
    private readonly ComboBox _delegateKindBox = new();
    private readonly DatePicker _delegateFrom = new();
    private readonly DatePicker _delegateTo = new();
    private readonly Button _addDelegateButton = new();
    private readonly Button _revokeDelegateButton = new();

    // Submit
    private readonly ComboBox _submitKindBox = new();
    private readonly TextBox _submitDocKeyBox = new();
    private readonly TextBox _submitDocNoBox = new();
    private readonly TextBox _submitAmountBox = new();
    private readonly TextBox _submitCreatorBox = new();
    private readonly Button _submitButton = new();

    public sealed class StepRow
    {
        public int StepNo { get; set; }
        public decimal MinAmount { get; set; }
        public string MaxAmount { get; set; } = string.Empty;
        public string ApproverUser { get; set; } = string.Empty;
        public string RoleCode { get; set; } = string.Empty;
        public string PermissionCode { get; set; } = string.Empty;
    }

    private static string Company => AppState.CurrentCompanyCode ?? string.Empty;
    private static string Actor => AppState.CurrentUser?.Username ?? Environment.UserName;
    private static string Provider => DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";

    public ApprWin()
    {
        Width = 980;
        Height = 620;
        MinWidth = 660;
        MinHeight = 360;
        BuildUi();
        Loaded += async (_, _) => await RefreshAsync();
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12) };
        root.Children.Add(F2Ui.StatusBar(_statusBar));
        F2Ui.StyleButton(_refreshButton, "Common.Refresh");
        F2Ui.StyleButton(_closeButton, "Common.Close");
        _refreshButton.Click += async (_, _) => await RefreshAsync();
        _closeButton.Click += (_, _) => Close();
        root.Children.Add(F2Ui.BottomBar(_refreshButton, _closeButton));

        foreach (var kind in ApprKinds.All)
        {
            _kindBox.Items.Add(kind);
            _submitKindBox.Items.Add(kind);
            _delegateKindBox.Items.Add(kind);
        }
        _delegateKindBox.Items.Insert(0, string.Empty);
        _kindBox.SelectedIndex = 0;
        _submitKindBox.SelectedIndex = 0;
        _delegateKindBox.SelectedIndex = 0;
        _kindBox.SelectionChanged += (_, _) => ShowPolicy();

        // ---- Inbox ---------------------------------------------------
        var inbox = new DockPanel();
        var inboxForm = F2Ui.CreateFormGrid(2);
        F2Ui.AddField(_labels, inboxForm, 0, 0, "Approval.Reason", _reasonBox);
        DockPanel.SetDock(inboxForm, Dock.Top);
        inbox.Children.Add(inboxForm);
        F2Ui.ConfigureGrid(_inboxGrid);
        _inboxGrid.Columns.Add(F2Ui.TextCol(_headers, "Approval.Kind", nameof(ApprRequest.DocKind), 80, center: true));
        _inboxGrid.Columns.Add(F2Ui.TextCol(_headers, "Approval.Document", nameof(ApprRequest.DocNo), 160));
        _inboxGrid.Columns.Add(F2Ui.TextCol(_headers, "Approval.Amount", nameof(ApprRequest.Amount), 120, numeric: true));
        _inboxGrid.Columns.Add(F2Ui.TextCol(_headers, "Approval.Step", nameof(ApprRequest.CurrentStep), 70, center: true));
        _inboxGrid.Columns.Add(F2Ui.TextCol(_headers, "Approval.Submitter", nameof(ApprRequest.Submitter), 130));
        _inboxGrid.Columns.Add(F2Ui.TextCol(_headers, "Approval.DueAt", nameof(ApprRequest.DueAt), 170));
        _inboxGrid.Columns.Add(F2Ui.TextCol(_headers, "Approval.Escalated", nameof(ApprRequest.Escalated), 90, center: true));
        inbox.Children.Add(_inboxGrid);
        F2Ui.StyleButton(_approveButton, "Approval.Approve");
        F2Ui.StyleButton(_rejectButton, "Approval.Reject");
        F2Ui.StyleButton(_escalateButton, "Approval.EscalateOverdue");
        _approveButton.Click += async (_, _) => await DecideAsync(true);
        _rejectButton.Click += async (_, _) => await DecideAsync(false);
        _escalateButton.Click += async (_, _) => await EscalateAsync();
        var inboxButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        FlowAlign.End(inboxButtons);
        inboxButtons.Children.Add(_escalateButton);
        inboxButtons.Children.Add(_rejectButton);
        inboxButtons.Children.Add(_approveButton);
        DockPanel.SetDock(inboxButtons, Dock.Bottom);
        inbox.Children.Add(inboxButtons);
        _inboxTab.Content = inbox;
        _tabs.Items.Add(_inboxTab);

        // ---- Policy --------------------------------------------------
        var policy = new DockPanel();
        var policyForm = F2Ui.CreateFormGrid(2);
        F2Ui.AddField(_labels, policyForm, 0, 0, "Approval.Kind", _kindBox);
        F2Ui.AddElement(policyForm, 0, 1, _enabledBox);
        F2Ui.AddField(_labels, policyForm, 1, 0, "Approval.EscalationHours", _escalationBox);
        F2Ui.AddField(_labels, policyForm, 1, 1, "Approval.ExpiryHours", _expiryBox);
        DockPanel.SetDock(policyForm, Dock.Top);
        policy.Children.Add(policyForm);
        F2Ui.ConfigureGrid(_stepsGrid);
        _stepsGrid.IsReadOnly = false;
        _stepsGrid.CanUserAddRows = false;
        _stepsGrid.Columns.Add(F2Ui.TextCol(_headers, "Approval.Step", nameof(StepRow.StepNo), 60, center: true));
        _stepsGrid.Columns.Add(F2Ui.TextCol(_headers, "Approval.MinAmount", nameof(StepRow.MinAmount), 120, numeric: true));
        _stepsGrid.Columns.Add(F2Ui.TextCol(_headers, "Approval.MaxAmount", nameof(StepRow.MaxAmount), 120, numeric: true));
        _stepsGrid.Columns.Add(F2Ui.TextCol(_headers, "Approval.Approver", nameof(StepRow.ApproverUser), 150));
        _stepsGrid.Columns.Add(F2Ui.TextCol(_headers, "Approval.Role", nameof(StepRow.RoleCode), 150));
        _stepsGrid.Columns.Add(F2Ui.TextCol(_headers, "Approval.Permission", nameof(StepRow.PermissionCode), 200));
        _stepsGrid.ItemsSource = _steps;
        policy.Children.Add(_stepsGrid);
        F2Ui.StyleButton(_addStepButton, "Approval.AddStep");
        F2Ui.StyleButton(_removeStepButton, "Approval.RemoveStep");
        F2Ui.StyleButton(_savePolicyButton, "Common.Save");
        _addStepButton.Click += (_, _) => _steps.Add(new StepRow { StepNo = _steps.Count + 1 });
        _removeStepButton.Click += (_, _) =>
        {
            if (_stepsGrid.SelectedItem is StepRow row) _steps.Remove(row);
            RenumberSteps();
        };
        _savePolicyButton.Click += async (_, _) => await SavePolicyAsync();
        var policyButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        FlowAlign.End(policyButtons);
        policyButtons.Children.Add(_addStepButton);
        policyButtons.Children.Add(_removeStepButton);
        policyButtons.Children.Add(_savePolicyButton);
        DockPanel.SetDock(policyButtons, Dock.Bottom);
        policy.Children.Add(policyButtons);
        _policyTab.Content = policy;
        _tabs.Items.Add(_policyTab);

        // ---- Delegations ---------------------------------------------
        var delegations = new DockPanel();
        var delegateForm = F2Ui.CreateFormGrid(2);
        F2Ui.AddField(_labels, delegateForm, 0, 0, "Approval.Delegator", _delegatorBox);
        F2Ui.AddField(_labels, delegateForm, 0, 1, "Approval.Delegate", _delegateBox);
        F2Ui.AddField(_labels, delegateForm, 1, 0, "Approval.Kind", _delegateKindBox);
        F2Ui.AddField(_labels, delegateForm, 1, 1, "Approval.ValidFrom", _delegateFrom);
        F2Ui.AddField(_labels, delegateForm, 2, 0, "Approval.ValidTo", _delegateTo);
        DockPanel.SetDock(delegateForm, Dock.Top);
        delegations.Children.Add(delegateForm);
        F2Ui.ConfigureGrid(_delegateGrid);
        _delegateGrid.Columns.Add(F2Ui.TextCol(_headers, "Approval.Delegator", nameof(ApprDelegation.Delegator), 150));
        _delegateGrid.Columns.Add(F2Ui.TextCol(_headers, "Approval.Delegate", nameof(ApprDelegation.DelegateUser), 150));
        _delegateGrid.Columns.Add(F2Ui.TextCol(_headers, "Approval.Kind", nameof(ApprDelegation.DocKind), 80, center: true));
        _delegateGrid.Columns.Add(F2Ui.TextCol(_headers, "Approval.ValidFrom", nameof(ApprDelegation.ValidFrom), 170));
        _delegateGrid.Columns.Add(F2Ui.TextCol(_headers, "Approval.ValidTo", nameof(ApprDelegation.ValidTo), 170));
        _delegateGrid.Columns.Add(F2Ui.TextCol(_headers, "Approval.Active", nameof(ApprDelegation.IsActive), 80, center: true));
        delegations.Children.Add(_delegateGrid);
        F2Ui.StyleButton(_addDelegateButton, "Approval.AddDelegation");
        F2Ui.StyleButton(_revokeDelegateButton, "Approval.RevokeDelegation");
        _addDelegateButton.Click += async (_, _) => await AddDelegationAsync();
        _revokeDelegateButton.Click += async (_, _) => await RevokeDelegationAsync();
        var delegateButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        FlowAlign.End(delegateButtons);
        delegateButtons.Children.Add(_revokeDelegateButton);
        delegateButtons.Children.Add(_addDelegateButton);
        DockPanel.SetDock(delegateButtons, Dock.Bottom);
        delegations.Children.Add(delegateButtons);
        _delegateTab.Content = delegations;
        _tabs.Items.Add(_delegateTab);

        // ---- Submit ----------------------------------------------------
        var submit = new DockPanel();
        var submitForm = F2Ui.CreateFormGrid(2);
        F2Ui.AddField(_labels, submitForm, 0, 0, "Approval.Kind", _submitKindBox);
        F2Ui.AddField(_labels, submitForm, 0, 1, "Approval.DocKey", _submitDocKeyBox);
        F2Ui.AddField(_labels, submitForm, 1, 0, "Approval.Document", _submitDocNoBox);
        F2Ui.AddField(_labels, submitForm, 1, 1, "Approval.Amount", _submitAmountBox);
        F2Ui.AddField(_labels, submitForm, 2, 0, "Approval.Creator", _submitCreatorBox);
        DockPanel.SetDock(submitForm, Dock.Top);
        submit.Children.Add(submitForm);
        F2Ui.StyleButton(_submitButton, "Approval.Submit");
        _submitButton.Click += async (_, _) => await SubmitAsync();
        var submitButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        FlowAlign.End(submitButtons);
        submitButtons.Children.Add(_submitButton);
        DockPanel.SetDock(submitButtons, Dock.Bottom);
        submit.Children.Add(submitButtons);
        _submitTab.Content = submit;
        _tabs.Items.Add(_submitTab);

        root.Children.Add(_tabs);
        Content = root;
        ApplyLocalizedText();
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("Approval.Title");
        _inboxTab.Header = T("Approval.Inbox");
        _policyTab.Header = T("Approval.Policies");
        _delegateTab.Header = T("Approval.Delegations");
        _submitTab.Header = T("Approval.SubmitTab");
        _enabledBox.Content = T("Approval.Enabled");
        F2Ui.ApplyTexts(_labels, _headers, new[]
        {
            _refreshButton, _closeButton, _approveButton, _rejectButton, _escalateButton,
            _addStepButton, _removeStepButton, _savePolicyButton,
            _addDelegateButton, _revokeDelegateButton, _submitButton,
        }, T);
    }

    private static string ConnectionString()
        => DatabaseRuntime.GetConnectionString()
           ?? throw new InvalidOperationException(T("Approval.NoDatabase"));

    private async Task RefreshAsync()
    {
        try
        {
            if (!AppHost.Permissions.Has(ApprPerms.View) && !AppHost.Permissions.Has(ApprPerms.Decide))
            {
                _statusBar.Text = T("Approval.PermissionDenied");
                return;
            }
            var cs = ConnectionString();
            var (pending, policies, delegations) = await ApprSvc.InTransactionAsync(
                Provider, cs, async (connection, transaction) =>
                {
                    var p = await ApprSvc.ListPendingAsync(connection, transaction, Provider, Company);
                    var pol = await ApprSvc.ListPoliciesAsync(connection, transaction, Provider, Company);
                    var del = await ApprSvc.ListDelegationsAsync(connection, transaction, Provider, Company);
                    return (p, pol, del);
                });
            _inboxGrid.ItemsSource = pending;
            _policies = policies.ToList();
            _delegateGrid.ItemsSource = delegations;
            ShowPolicy();
            _statusBar.Text = Tf("Approval.PendingCount", pending.Count);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "ApprWin.Refresh");
            _statusBar.Text = ex.Message;
        }
    }

    private void ShowPolicy()
    {
        var kind = _kindBox.SelectedItem as string ?? ApprKinds.PurchaseInvoice;
        var policy = _policies.FirstOrDefault(p => p.DocKind == kind);
        _enabledBox.IsChecked = policy?.IsEnabled ?? false;
        _escalationBox.Text = (policy?.EscalationHours ?? 0).ToString(CultureInfo.InvariantCulture);
        _expiryBox.Text = (policy?.ExpiryHours ?? 0).ToString(CultureInfo.InvariantCulture);
        _steps.Clear();
        if (policy is not null)
            foreach (var step in policy.Steps)
                _steps.Add(new StepRow
                {
                    StepNo = step.StepNo,
                    MinAmount = step.MinAmount,
                    MaxAmount = step.MaxAmount?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                    ApproverUser = step.ApproverUser ?? string.Empty,
                    RoleCode = step.RoleCode ?? string.Empty,
                    PermissionCode = step.PermissionCode ?? string.Empty,
                });
    }

    private void RenumberSteps()
    {
        for (var i = 0; i < _steps.Count; i++) _steps[i].StepNo = i + 1;
        _stepsGrid.Items.Refresh();
    }

    private async Task DecideAsync(bool approve)
    {
        if (_inboxGrid.SelectedItem is not ApprRequest request)
        {
            _statusBar.Text = T("Approval.SelectRequest");
            return;
        }
        try
        {
            var result = await ApprSvc.InTransactionAsync(Provider, ConnectionString(),
                (connection, transaction) => ApprSvc.DecideAsync(
                    connection, transaction, Provider, request.RequestId, Actor,
                    approve, _reasonBox.Text, AppHost.Permissions.Has));
            _statusBar.Text = Tf("Approval.Decided", result.Status);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "ApprWin.Decide");
            _statusBar.Text = ex.Message;
        }
    }

    private async Task EscalateAsync()
    {
        try
        {
            var count = await ApprSvc.InTransactionAsync(Provider, ConnectionString(),
                (connection, transaction) => ApprSvc.EscalateOverdueAsync(
                    connection, transaction, Provider, Company, Actor));
            _statusBar.Text = Tf("Approval.EscalatedCount", count);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "ApprWin.Escalate");
            _statusBar.Text = ex.Message;
        }
    }

    private async Task SavePolicyAsync()
    {
        try
        {
            _stepsGrid.CommitEdit(DataGridEditingUnit.Row, true);
            RenumberSteps();
            var steps = _steps.Select(row => new ApprStep(
                row.StepNo, row.MinAmount,
                string.IsNullOrWhiteSpace(row.MaxAmount) ? null : F2Ui.ParseDecimal(row.MaxAmount),
                F2Ui.NullIfBlank(row.ApproverUser),
                F2Ui.NullIfBlank(row.RoleCode),
                F2Ui.NullIfBlank(row.PermissionCode))).ToList();
            var kind = _kindBox.SelectedItem as string ?? ApprKinds.PurchaseInvoice;
            await ApprSvc.InTransactionAsync(Provider, ConnectionString(),
                (connection, transaction) => ApprSvc.SavePolicyAsync(
                    connection, transaction, Provider, Company, kind,
                    _enabledBox.IsChecked == true,
                    int.Parse(_escalationBox.Text.Trim(), CultureInfo.InvariantCulture),
                    int.Parse(_expiryBox.Text.Trim(), CultureInfo.InvariantCulture),
                    steps, Actor, AppHost.Permissions.Has));
            _statusBar.Text = T("Approval.PolicySaved");
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "ApprWin.SavePolicy");
            _statusBar.Text = ex.Message;
        }
    }

    private async Task AddDelegationAsync()
    {
        try
        {
            var from = (_delegateFrom.SelectedDate ?? DateTime.Today).ToUniversalTime();
            var to = ((_delegateTo.SelectedDate ?? DateTime.Today.AddDays(7)).AddDays(1)).ToUniversalTime();
            var kind = _delegateKindBox.SelectedItem as string;
            await ApprSvc.InTransactionAsync(Provider, ConnectionString(),
                (connection, transaction) => ApprSvc.SaveDelegationAsync(
                    connection, transaction, Provider, Company,
                    _delegatorBox.Text, _delegateBox.Text,
                    string.IsNullOrWhiteSpace(kind) ? null : kind,
                    from, to, Actor, AppHost.Permissions.Has));
            _statusBar.Text = T("Approval.DelegationSaved");
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "ApprWin.AddDelegation");
            _statusBar.Text = ex.Message;
        }
    }

    private async Task RevokeDelegationAsync()
    {
        if (_delegateGrid.SelectedItem is not ApprDelegation delegation)
        {
            _statusBar.Text = T("Approval.SelectDelegation");
            return;
        }
        try
        {
            await ApprSvc.InTransactionAsync(Provider, ConnectionString(),
                async (connection, transaction) =>
                {
                    await ApprSvc.RevokeDelegationAsync(connection, transaction, Provider,
                        delegation.DelegationId, Actor, AppHost.Permissions.Has);
                    return true;
                });
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "ApprWin.RevokeDelegation");
            _statusBar.Text = ex.Message;
        }
    }

    private async Task SubmitAsync()
    {
        try
        {
            var kind = _submitKindBox.SelectedItem as string ?? ApprKinds.PurchaseInvoice;
            var result = await ApprSvc.InTransactionAsync(Provider, ConnectionString(),
                (connection, transaction) => ApprSvc.SubmitAsync(
                    connection, transaction, Provider, Company, kind,
                    _submitDocKeyBox.Text.Trim(), _submitDocNoBox.Text.Trim(),
                    F2Ui.ParseDecimal(_submitAmountBox.Text), string.Empty,
                    Actor, _submitCreatorBox.Text.Trim()));
            _statusBar.Text = Tf("Approval.Submitted", result.Status, result.TotalSteps);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "ApprWin.Submit");
            _statusBar.Text = ex.Message;
        }
    }
}
