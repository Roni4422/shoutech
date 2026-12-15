using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using ShouTech.App.Services;

namespace ShouTech.App.Views;

public partial class FinStmtWin : BaseWin
{
    private sealed record Choice(string Value, string Display);

    private readonly AccRepo.AccRec _account;
    private string _accountType = string.Empty;
    private bool _loaded;
    private IReadOnlyList<FinancialStatementLine> _sfpLines = Array.Empty<FinancialStatementLine>();
    private IReadOnlyList<FinancialStatementLine> _plLines = Array.Empty<FinancialStatementLine>();
    private IReadOnlyList<FinancialStatementLine> _soceLines = Array.Empty<FinancialStatementLine>();

    public FinStmtWin(AccRepo.AccRec account)
    {
        _account = account ?? throw new ArgumentNullException(nameof(account));
        InitializeComponent();
        VisuId.ApplyWindow(this);
        TxtAccount.Text = $"{account.Code} - {account.Name}";
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            var accounts = await FinStmtRepo.ListAccountsAsync(CancellationToken.None);
            var selected = accounts.FirstOrDefault(x =>
                string.Equals(x.AccountId, _account.Id, StringComparison.OrdinalIgnoreCase));
            if (selected is null)
                throw new InvalidOperationException("The account is not available in the current company.");
            if (!selected.IsPostable)
                throw new InvalidOperationException("Only posting accounts can be classified.");

            _accountType = selected.AccountType;
            _sfpLines = await FinStmtRepo.ListLinesAsync("SFP", CancellationToken.None);
            _plLines = await FinStmtRepo.ListLinesAsync("PL", CancellationToken.None);
            _soceLines = await FinStmtRepo.ListLinesAsync("SOCE", CancellationToken.None);

            var sfp = await FinStmtRepo.ListAccountMappingsAsync("SFP", CancellationToken.None);
            var pl = await FinStmtRepo.ListAccountMappingsAsync("PL", CancellationToken.None);
            var soce = await FinStmtRepo.ListAccountMappingsAsync("SOCE", CancellationToken.None);
            var cash = await FinStmtRepo.ListCashFlowMappingsAsync(CancellationToken.None);
            var closing = await FinStmtRepo.ListClosingMappingsAsync(CancellationToken.None);

            SetLineOptions(CmbSfp, _sfpLines, sfp.FirstOrDefault(x => x.AccountId == _account.Id)?.LineCode);
            SetLineOptions(CmbPl, _plLines, pl.FirstOrDefault(x => x.AccountId == _account.Id)?.LineCode);
            SetLineOptions(CmbSoce, _soceLines, soce.FirstOrDefault(x => x.AccountId == _account.Id)?.LineCode);

            var cashMap = cash.FirstOrDefault(x => x.AccountId == _account.Id);
            SetOptions(CmbCashFlow, ActivityOptions(), cashMap?.ActivityCode);
            SetOptions(CmbCashMethod, new[]
            {
                new Choice("DIRECT", T("FinStmt.Direct")),
                new Choice("INDIRECT", T("FinStmt.Indirect"))
            }, cashMap?.MethodCode ?? "DIRECT");

            var closingMap = closing.FirstOrDefault(x => x.AccountId == _account.Id);
            SetOptions(CmbClosingRole, ClosingOptions(), closingMap?.ClosingRole);

            var type = _accountType.ToUpperInvariant();
            CmbSfp.IsEnabled = type is "ASSET" or "LIABILITY" or "EQUITY";
            CmbPl.IsEnabled = type is "REVENUE" or "EXPENSE";
            CmbSoce.IsEnabled = type == "EQUITY";
            var liquidityRole = (_account.AccountRole ?? string.Empty).ToUpperInvariant();
            CmbCashFlow.IsEnabled = liquidityRole is not ("CASH" or "BANK" or "PAYMENT_PROVIDER");
            CmbCashMethod.IsEnabled = CmbCashFlow.IsEnabled;
            CmbClosingRole.IsEnabled = type is "REVENUE" or "EXPENSE" or "EQUITY";
            _loaded = true;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "FinStmtWin.LoadAsync");
            MessageBox.Show(this, Tf("FinStmt.LoadFailed", ex.Message), T("FinStmt.Title"),
                MessageBoxButton.OK, MessageBoxImage.Error);
            Close();
        }
    }

    private void SetLineOptions(ComboBox combo, IReadOnlyList<FinancialStatementLine> lines, string? selected)
    {
        var choices = new List<Choice> { new(string.Empty, T("FinStmt.None")) };
        choices.AddRange(lines.Select(line =>
            new Choice(line.LineCode, $"{line.LineCode} - {T(line.LabelKey)}")));
        SetOptions(combo, choices, selected);
    }

    private static void SetOptions(ComboBox combo, IEnumerable<Choice> choices, string? selected)
    {
        combo.ItemsSource = choices.ToList();
        combo.DisplayMemberPath = nameof(Choice.Display);
        combo.SelectedValuePath = nameof(Choice.Value);
        combo.SelectedValue = selected ?? string.Empty;
    }

    private Choice[] ActivityOptions() =>
    [
        new(string.Empty, T("FinStmt.None")),
        new("OPERATING", T("FinStmt.Operating")),
        new("INVESTING", T("FinStmt.Investing")),
        new("FINANCING", T("FinStmt.Financing"))
    ];

    private Choice[] ClosingOptions() =>
    [
        new(string.Empty, T("FinStmt.None")),
        new("REVENUE", T("FinStmt.Revenue")),
        new("EXPENSE", T("FinStmt.Expense")),
        new("RETAINED_EARNINGS", T("FinStmt.RetainedEarnings")),
        new("OWNER_DISTRIBUTION", T("FinStmt.OwnerDistribution"))
    ];

    private static string Selected(ComboBox combo)
        => Convert.ToString(combo.SelectedValue, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!_loaded)
            return;

        try
        {
            await SaveStatementMappingAsync("SFP", Selected(CmbSfp));
            await SaveStatementMappingAsync("PL", Selected(CmbPl));
            await SaveStatementMappingAsync("SOCE", Selected(CmbSoce));

            var activity = Selected(CmbCashFlow);
            if (string.IsNullOrWhiteSpace(activity) || !CmbCashFlow.IsEnabled)
                await FinStmtRepo.RemoveCashFlowMappingAsync(_account.Id, CancellationToken.None);
            else
                await FinStmtRepo.SaveCashFlowMappingAsync(
                    _account.Id, activity, activity, Selected(CmbCashMethod), 1m, CancellationToken.None);

            var closingRole = Selected(CmbClosingRole);
            if (string.IsNullOrWhiteSpace(closingRole) || !CmbClosingRole.IsEnabled)
                await FinStmtRepo.RemoveClosingMappingAsync(_account.Id, CancellationToken.None);
            else
                await FinStmtRepo.SaveClosingMappingAsync(_account.Id, closingRole, CancellationToken.None);

            DialogResult = true;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "FinStmtWin.Save_Click");
            MessageBox.Show(this, Tf("FinStmt.SaveFailed", ex.Message), T("FinStmt.Title"),
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task SaveStatementMappingAsync(string statementCode, string lineCode)
    {
        var supported = statementCode switch
        {
            "SFP" => _accountType is "ASSET" or "LIABILITY" or "EQUITY",
            "PL" => _accountType is "REVENUE" or "EXPENSE",
            "SOCE" => _accountType == "EQUITY",
            _ => false
        };
        if (!supported)
            return;

        if (string.IsNullOrWhiteSpace(lineCode))
            await FinStmtRepo.RemoveAccountMappingAsync(_account.Id, statementCode, CancellationToken.None);
        else
            await FinStmtRepo.SaveAccountMappingAsync(
                _account.Id, statementCode, lineCode, 1m, false, CancellationToken.None);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    protected override void ApplyLocalizedText()
    {
        try
        {
            UiLoczr.ApplyToWindow(this);
            if (_loaded)
            {
                SetLineOptions(CmbSfp, _sfpLines, Selected(CmbSfp));
                SetLineOptions(CmbPl, _plLines, Selected(CmbPl));
                SetLineOptions(CmbSoce, _soceLines, Selected(CmbSoce));
                SetOptions(CmbCashFlow, ActivityOptions(), Selected(CmbCashFlow));
                SetOptions(CmbCashMethod, new[]
                {
                    new Choice("DIRECT", T("FinStmt.Direct")),
                    new Choice("INDIRECT", T("FinStmt.Indirect"))
                }, Selected(CmbCashMethod));
                SetOptions(CmbClosingRole, ClosingOptions(), Selected(CmbClosingRole));
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "FinStmtWin.ApplyLocalizedText");
        }
    }
}
