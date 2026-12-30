using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using ShouTech.App.Configuration;
using ShouTech.App.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;

namespace ShouTech.App.Views;

/// <summary>
/// POS session window (Build POS 066): opens a session with the
/// counted opening float (POS.SESSION.OPEN), shows the open session
/// with its live Z figures, and closes it with the counted cash —
/// expected and variance are computed from the session's real tenders
/// by PosRepository, never typed, and the close journals the
/// over/short variance (and any closing-account transfer) as PCL.
/// A closed session selected below can be reopened
/// (POS.SESSION.REOPEN, mandatory reason), reversing that journal
/// and the session together. Past sessions are listed below.
/// Sessions are the program's only cash-close path: the legacy
/// day-close window was retired by owner decision (2026-11-24;
/// its expected formula counted the wrong documents). Its register
/// rows remain in pos_cash_closings as history.
/// </summary>
public sealed class PosSessionWin : BaseWin
{
    protected override string? ScheduleTintName => "Gorse";
    private readonly List<PosSession> _sessions = new();
    private readonly List<(TextBlock Label, string Key)> _labels = new();
    private readonly List<(DataGridColumn Column, string Key)> _headers = new();

    // Terminal picker (POS family P2): an editable combo fed by
    // the DEFINED terminals (PosTermWin / pos_terminals) — a
    // session opens on a defined terminal, not on free text.
    private readonly ComboBox _terminal = new() { IsEditable = true };
    private readonly TextBox _opening = new() { Text = "0" };
    private readonly TextBox _counted = new() { IsReadOnly = true };
    private readonly DataGrid _denomGrid = new();
    private readonly System.Collections.ObjectModel.ObservableCollection<PosCashDenomination> _denominations = new();
    private string? _denomTerminal;
    private readonly TextBox _expenseAmount = new() { Text = "0" };
    private readonly TextBox _expenseReason = new();
    private readonly TextBox _expenseRef = new();
    private readonly ComboBox _movementKind = new();
    private readonly TextBlock _openInfo = new();
    private readonly TextBlock _zInfo = new();
    private readonly DataGrid _grid = new();
    private readonly TextBlock _statusBar = new();
    private readonly Button _openButton = new();
    private readonly Button _closeSessionButton = new();
    private readonly Button _reopenButton = new();
    private readonly Button _paidOutButton = new();
    private readonly Button _xButton = new();
    private readonly Button _refreshButton = new();
    private readonly Button _closeButton = new();

    private PosSession? _open;

    public PosSessionWin()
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

        F2Ui.StyleButton(_openButton, "POS.SessionOpen");
        F2Ui.StyleButton(_closeSessionButton, "POS.SessionClose");
        F2Ui.StyleButton(_reopenButton, "POS.SessionReopen");
        F2Ui.StyleButton(_paidOutButton, "POS.PaidOut");
        F2Ui.StyleButton(_xButton, "POS.XReport");
        F2Ui.StyleButton(_refreshButton, "Common.Refresh");
        F2Ui.StyleButton(_closeButton, "Common.Close");
        _openButton.Click += async (_, _) => await OpenAsync();
        _closeSessionButton.Click += async (_, _) => await CloseSessionAsync();
        _reopenButton.Click += async (_, _) => await ReopenSessionAsync();
        _paidOutButton.Click += async (_, _) => await PaidOutAsync();
        _movementKind.SelectionChanged += (_, _) => ApplyMovementKindText();
        _xButton.Click += async (_, _) => await ShowXReportAsync();
        _refreshButton.Click += async (_, _) => await RefreshAsync();
        _closeButton.Click += (_, _) => Close();
        AttachEnterAction(_terminal, () => _ = RefreshAsync());
        root.Children.Add(F2Ui.BottomBar(_openButton, _closeSessionButton, _reopenButton, _xButton, _paidOutButton, _refreshButton, _closeButton));

        var content = new DockPanel();
        var form = F2Ui.CreateFormGrid(3);
        form.Margin = new Thickness(0, 0, 0, 4);
        F2Ui.AddField(_labels, form, 0, 0, "POS.Terminal", _terminal);
        F2Ui.AddField(_labels, form, 0, 1, "POS.OpeningCash", _opening);
        F2Ui.AddField(_labels, form, 0, 2, "POS.CountedCash", _counted);
        F2Ui.AddField(_labels, form, 1, 0, "POS.ExpenseAmount", _expenseAmount);
        F2Ui.AddField(_labels, form, 1, 1, "POS.ExpenseReason", _expenseReason);
        F2Ui.AddField(_labels, form, 1, 2, "POS.ExpenseRef", _expenseRef);
        F2Ui.AddField(_labels, form, 2, 0, "POS.DrawerMovementKind", _movementKind);
        DockPanel.SetDock(form, Dock.Top);
        content.Children.Add(form);

        var info = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        _openInfo.FontWeight = FontWeights.SemiBold;
        info.Children.Add(_openInfo);
        info.Children.Add(_zInfo);
        DockPanel.SetDock(info, Dock.Top);
        content.Children.Add(info);

        F2Ui.ConfigureGrid(_denomGrid);
        _denomGrid.ItemsSource = _denominations;
        _denomGrid.CanUserAddRows = true;
        _denomGrid.Columns.Add(F2Ui.TextCol(_headers, "POS.DenominationValue", nameof(PosCashDenomination.DenominationValue), 140, numeric: true));
        _denomGrid.Columns.Add(F2Ui.TextCol(_headers, "POS.DenominationQty", nameof(PosCashDenomination.Quantity), 110, numeric: true));
        _denomGrid.Columns.Add(F2Ui.TextCol(_headers, "POS.DenominationAmount", nameof(PosCashDenomination.Amount), 140, numeric: true));
        _denomGrid.IsReadOnly = false;
        foreach (var column in _denomGrid.Columns)
            column.IsReadOnly = (column as DataGridTextColumn)?.Binding is System.Windows.Data.Binding b
                && b.Path?.Path == nameof(PosCashDenomination.Amount);
        _denomGrid.CellEditEnding += (_, _) => Dispatcher.BeginInvoke(new Action(UpdateCountedTotal));
        _denomGrid.Height = 150;
        DockPanel.SetDock(_denomGrid, Dock.Top);
        content.Children.Add(_denomGrid);

        F2Ui.ConfigureGrid(_grid);
        _grid.IsReadOnly = true;
        _grid.Columns.Add(F2Ui.TextCol(_headers, "POS.SessionNo", nameof(PosSession.SessionNo), 120));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "POS.Terminal", nameof(PosSession.TerminalCode), 100));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "POS.Cashier", nameof(PosSession.Cashier), 130));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "POS.Col.Status", nameof(PosSession.Status), 80, center: true));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "POS.OpeningCash", nameof(PosSession.OpeningCash), 110, numeric: true));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "POS.ExpectedCash", nameof(PosSession.ExpectedCash), 110, numeric: true));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "POS.CountedCash", nameof(PosSession.CountedCash), 110, numeric: true));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "POS.Variance", nameof(PosSession.Variance), 100, numeric: true));
        content.Children.Add(_grid);

        root.Children.Add(content);
        Content = root;
        ApplyLocalizedText();
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("POS.SessionTitle");
        F2Ui.ApplyTexts(_labels, _headers, new[] { _openButton, _closeSessionButton, _reopenButton, _xButton, _paidOutButton, _refreshButton, _closeButton }, T);
        var kindIndex = _movementKind.SelectedIndex < 0 ? 0 : _movementKind.SelectedIndex;
        _movementKind.ItemsSource = new[] { T("POS.PaidOut"), T("POS.PaidIn") };
        _movementKind.SelectedIndex = kindIndex;
        ApplyMovementKindText();
        UpdateInfo();
    }

    private async Task RefreshAsync()
    {
        try
        {
            var service = AppHost.Pos;
            if (service is null) { _statusBar.Text = T("POS.ServiceUnavailable"); return; }
            var settings = await service.GetSettingsAsync(CurrentCompanyCode);
            var defined = PosTermRepo.LoadAll().FindAll(t => t.IsActive);
            _terminal.ItemsSource = defined.ConvertAll(t => t.Code);
            if (string.IsNullOrWhiteSpace(_terminal.Text))
                _terminal.Text = settings.DefaultTerminalCode
                    ?? (defined.Count > 0 ? defined[0].Code : "T1");
            _open = await service.GetOpenSessionAsync(CurrentCompanyCode, _terminal.Text.Trim());
            var rows = await service.GetSessionsAsync(CurrentCompanyCode);
            _sessions.Clear();
            _sessions.AddRange(rows);
            _grid.ItemsSource = null;
            _grid.ItemsSource = _sessions;
            var current = _open is not null
                ? _sessions.FirstOrDefault(s => s.Id == _open.Id)
                : null;
            if (current is not null)
                SelectGridRow(_grid, current);
            else
                SelectFirstGridRow(_grid);
            if (_open is not null)
            {
                // Blind count: the live line shows activity, not the
                // expected drawer figure; expected cash appears on
                // the X report (and as variance after the Z close).
                var x = await service.GetXReportAsync(CurrentCompanyCode, _open.Id);
                _zInfo.Text = $"{T("POS.XSummary")}: {x.SalesCount} · {F2Ui.Fmt(x.SalesTotal)} | {T("POS.ZPaidOuts")}: {F2Ui.Fmt(x.PaidOutsTotal)} | {T("POS.ZPaidIns")}: {F2Ui.Fmt(x.PaidInsTotal)}";
                if (!string.Equals(_denomTerminal, _open.TerminalCode, StringComparison.OrdinalIgnoreCase))
                {
                    _denomTerminal = _open.TerminalCode;
                    _denominations.Clear();
                    foreach (var value in await service.GetDenominationTemplateAsync(CurrentCompanyCode, _open.TerminalCode))
                        _denominations.Add(new PosCashDenomination { DenominationValue = value });
                    UpdateCountedTotal();
                }
            }
            else _zInfo.Text = string.Empty;
            UpdateInfo();
            _statusBar.Text = $"{_sessions.Count}";
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosSessionWin.RefreshAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void UpdateInfo()
    {
        _openInfo.Text = _open is null
            ? T("POS.NoOpenSession")
            : $"{T("POS.OpenSession")}: {_open.SessionNo} · {_open.TerminalCode} · {_open.Cashier} · {T("POS.OpeningCash")}: {F2Ui.Fmt(_open.OpeningCash)}";
        _openButton.IsEnabled = _open is null;
        _closeSessionButton.IsEnabled = _open is not null;
        _reopenButton.IsEnabled = _open is null;
        _xButton.IsEnabled = _open is not null;
        _paidOutButton.IsEnabled = _open is not null;
        _denomGrid.IsEnabled = _open is not null;
    }

    private void ApplyMovementKindText()
    {
        // One bottom button records either drawer movement; its
        // label follows the kind picker (OUT default, as before).
        _paidOutButton.Content = T(_movementKind.SelectedIndex == 1 ? "POS.PaidIn" : "POS.PaidOut");
    }

    /// <summary>Records a drawer paid-out against the open session
    /// (W9): POS.EXPENSE.MANAGE, a positive amount and a reason are
    /// required; the paid-out immediately reduces the session's
    /// expected cash (see the refreshed Z line).</summary>
    private async Task PaidOutAsync()
    {
        try
        {
            if (!AppHost.Permissions.Has(PermCat.Pos.ExpenseManage)) { ShowWarn("POS.PermissionDenied"); return; }
            var service = AppHost.Pos ?? throw new InvalidOperationException(T("POS.ServiceUnavailable"));
            if (_open is null) { ShowWarn("POS.NoOpenSession"); return; }
            var amount = F2Ui.ParseDecimal(_expenseAmount.Text);
            if (amount <= 0) { ShowWarn("POS.ExpenseNeedsAmount"); return; }
            if (string.IsNullOrWhiteSpace(_expenseReason.Text)) { ShowWarn("POS.ExpenseNeedsReason"); return; }
            var paidIn = _movementKind.SelectedIndex == 1;
            if (!AskConfirm(paidIn ? "POS.ConfirmPaidIn" : "POS.ConfirmPaidOut")) return;
            var expense = await service.RecordSessionDrawerMovementAsync(CurrentCompanyCode, _open.Id,
                paidIn ? PosDrawerMovementKinds.In : PosDrawerMovementKinds.Out, amount,
                _expenseReason.Text.Trim(), _expenseRef.Text.Trim(), CurrentUserId);
            _expenseAmount.Text = "0";
            _expenseReason.Clear();
            _expenseRef.Clear();
            _statusBar.Text = $"{T(paidIn ? "POS.PaidIn" : "POS.PaidOut")}: {expense.ExpenseNo} · {F2Ui.Fmt(expense.Amount)}";
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosSessionWin.PaidOutAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task OpenAsync()
    {
        try
        {
            if (!AppHost.Permissions.Has(PermCat.Pos.SessionOpen)) { ShowWarn("POS.PermissionDenied"); return; }
            var service = AppHost.Pos ?? throw new InvalidOperationException(T("POS.ServiceUnavailable"));

            // Defined-terminal enforcement (POS family P2): when
            // the company defines terminals, a session may open
            // only on a defined, active one — and only by a user
            // on its permitted list when a list is set. With no
            // definitions at all, the legacy free-code path stays
            // (the settings default), so existing installs do not
            // break before they define their first terminal.
            PosTermRepo.PosTermRec? terminal = null;
            var defined = PosTermRepo.LoadAll();
            if (defined.Count > 0)
            {
                terminal = defined.Find(t =>
                    string.Equals(t.Code, _terminal.Text.Trim(), StringComparison.OrdinalIgnoreCase) && t.IsActive);
                if (terminal is null) { ShowWarn("POS.TerminalNotDefined"); return; }
                var username = AppState.CurrentUser?.Username ?? CurrentUserDisplay;
                if (!PosTermRepo.IsUserPermitted(terminal, username)) { ShowWarn("POS.TerminalUserNotPermitted"); return; }
            }

            var settings = await service.GetSettingsAsync(CurrentCompanyCode);
            var warehouseId = await service.GetTerminalWarehouseIdAsync(CurrentCompanyCode, _terminal.Text.Trim())
                ?? settings.DefaultWarehouseId;
            if (warehouseId is null)
            {
                ShowWarn("POS.WarehouseRequired");
                return;
            }
            _open = await service.OpenSessionAsync(CurrentCompanyCode, _terminal.Text.Trim(), CurrentUserDisplay,
                warehouseId,
                string.IsNullOrWhiteSpace(terminal?.CurrencyCode) ? UsrPref.Load().CurrencyCode : terminal.CurrencyCode!.Trim(),
                F2Ui.ParseDecimal(_opening.Text), CurrentUserId);
            UpdateInfo();
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosSessionWin.OpenAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void UpdateCountedTotal()
    {
        _denomGrid.Items.Refresh();
        _counted.Text = PosCashCountMath.Total(_denominations).ToString("N2", System.Globalization.CultureInfo.CurrentCulture);
    }

    private async Task ShowXReportAsync()
    {
        try
        {
            var service = AppHost.Pos ?? throw new InvalidOperationException(T("POS.ServiceUnavailable"));
            if (_open is null) return;
            var x = await service.GetXReportAsync(CurrentCompanyCode, _open.Id);
            _zInfo.Text = $"{T("POS.XSummary")}: {x.SalesCount} · {F2Ui.Fmt(x.SalesTotal)} | {T("POS.ZPaidOuts")}: {F2Ui.Fmt(x.PaidOutsTotal)} | {T("POS.ZPaidIns")}: {F2Ui.Fmt(x.PaidInsTotal)} | {T("POS.ExpectedCash")}: {F2Ui.Fmt(x.ExpectedCash)}";
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosSessionWin.ShowXReportAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task CloseSessionAsync()
    {
        try
        {
            if (!AppHost.Permissions.Has(PermCat.Pos.SessionClose)) { ShowWarn("POS.PermissionDenied"); return; }
            var service = AppHost.Pos ?? throw new InvalidOperationException(T("POS.ServiceUnavailable"));
            if (_open is null) return;
            _denomGrid.CommitEdit();
            UpdateCountedTotal();
            if (!AskConfirm("POS.ConfirmCloseSession")) return;
            var z = await service.CloseSessionWithDenominationsAsync(CurrentCompanyCode, _open.Id,
                _denominations.Where(d => d.DenominationValue > 0).ToList(), CurrentUserId);
            _open = null;
            _zInfo.Text = $"{T("POS.ZSummary")}: {z.SalesCount} · {F2Ui.Fmt(z.SalesTotal)} | {T("POS.Variance")}: {F2Ui.Fmt(z.Variance ?? 0m)}";
            UpdateInfo();
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosSessionWin.CloseSessionAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>Reverses the selected closed session's close
    /// (POS.SESSION.REOPEN): mandatory reason, then the repository
    /// reverses the PCL journal and reopens the session atomically.</summary>
    private async Task ReopenSessionAsync()
    {
        try
        {
            if (!AppHost.Permissions.Has(PermCat.Pos.SessionReopen)) { ShowWarn("POS.PermissionDenied"); return; }
            var service = AppHost.Pos ?? throw new InvalidOperationException(T("POS.ServiceUnavailable"));
            if (_grid.SelectedItem is not PosSession selected
                || !string.Equals(selected.Status, PosSessionStatuses.Closed, StringComparison.Ordinal))
            { ShowWarn("POS.SelectClosedSession"); return; }
            var reason = PromptReason();
            if (string.IsNullOrWhiteSpace(reason)) return;
            var reopened = await service.ReopenSessionAsync(CurrentCompanyCode, selected.Id, reason, CurrentUserId);
            _terminal.Text = reopened.TerminalCode;
            _denomTerminal = null;
            _statusBar.Text = $"{T("POS.SessionReopened")}: {reopened.SessionNo}";
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosSessionWin.ReopenSessionAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>Minimal modal prompt for the mandatory reopen
    /// reason (AssetWin pattern); null/blank cancels.</summary>
    private string? PromptReason()
    {
        var dialog = new Window
        {
            Title = T("POS.SessionReopen"),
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
            Text = T("POS.ReopenReason"),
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
}
