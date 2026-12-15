using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using ShouTech.App.Services;
using ShouTech.App.Localization;
using ShouTech.Domain;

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

    internal FinStmtWin(AccRepo.AccRec account)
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
            _accountType = selected.AccountType;
            _sfpLines = await FinStmtRepo.ListLinesAsync("SFP", CancellationToken.None);
            _plLines = await FinStmtRepo.ListLinesAsync("PL", CancellationToken.None);
            _soceLines = await FinStmtRepo.ListLinesAsync("SOCE", CancellationToken.None);

            var sfp = await FinStmtRepo.ListAccountMappingsAsync("SFP", CancellationToken.None);
            var pl = await FinStmtRepo.ListAccountMappingsAsync("PL", CancellationToken.None);
            var soce = await FinStmtRepo.ListAccountMappingsAsync("SOCE", CancellationToken.None);
            var cash = await FinStmtRepo.ListCashFlowMappingsAsync(CancellationToken.None);
            var closing = await FinStmtRepo.ListClosingMappingsAsync(CancellationToken.None);

            var sfpMapping = sfp.FirstOrDefault(x => x.AccountId == _account.Id);
            var plMapping = pl.FirstOrDefault(x => x.AccountId == _account.Id);
            var soceMapping = soce.FirstOrDefault(x => x.AccountId == _account.Id);
            SetLineOptions(CmbSfp, "SFP", _sfpLines, sfpMapping?.LineCode);
            SetLineOptions(CmbPl, "PL", _plLines, plMapping?.LineCode);
            SetLineOptions(CmbSoce, "SOCE", _soceLines, soceMapping?.LineCode);
            ChkSfpDescendants.IsChecked = sfpMapping?.IncludeDescendants ?? false;
            ChkPlDescendants.IsChecked = plMapping?.IncludeDescendants ?? false;
            ChkSoceDescendants.IsChecked = soceMapping?.IncludeDescendants ?? false;

            var cashMap = cash.FirstOrDefault(x => x.AccountId == _account.Id);
            SetOptions(CmbCashFlow, ActivityOptions(), cashMap?.ActivityCode);
            SetOptions(CmbCashMethod, new[]
            {
                new Choice("DIRECT", T("FinStmt.Direct"))
            }, "DIRECT");
            CmbCashMethod.IsEnabled = false;

            var closingMap = closing.FirstOrDefault(x => x.AccountId == _account.Id);
            SetOptions(CmbClosingRole, ClosingOptions(), closingMap?.ClosingRole);

            var type = _accountType.ToUpperInvariant();
            CmbSfp.IsEnabled = type is "ASSET" or "LIABILITY" or "EQUITY";
            CmbPl.IsEnabled = type is "REVENUE" or "EXPENSE";
            CmbSoce.IsEnabled = type == "EQUITY";
            var liquidityRole = (_account.AccountRole ?? string.Empty).ToUpperInvariant();
            CmbCashFlow.IsEnabled = liquidityRole is not ("CASH" or "BANK" or "PAYMENT_PROVIDER");
            CmbCashMethod.IsEnabled = false;
            CmbClosingRole.IsEnabled = type is "REVENUE" or "EXPENSE" or "EQUITY";
            _loaded = true;
            CmbSfp.SelectionChanged += (_, _) => UpdateDescendantOptions();
            CmbPl.SelectionChanged += (_, _) => UpdateDescendantOptions();
            CmbSoce.SelectionChanged += (_, _) => UpdateDescendantOptions();
            UpdateDescendantOptions();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "FinStmtWin.LoadAsync");
            MessageBox.Show(this, Tf("FinStmt.LoadFailed", ex.Message), T("FinStmt.Title"),
                MessageBoxButton.OK, MessageBoxImage.Error);
            Close();
        }
    }

    private void SetLineOptions(ComboBox combo, string statementCode,
        IReadOnlyList<FinancialStatementLine> lines, string? selected)
    {
        var accountType = _accountType.ToUpperInvariant();
        var allowed = statementCode switch
        {
            "SFP" when accountType == "ASSET" => new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                { "CURRENT_ASSETS", "NONCURRENT_ASSETS" },
            "SFP" when accountType == "LIABILITY" => new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                { "CURRENT_LIABILITIES", "NONCURRENT_LIABILITIES" },
            "SFP" when accountType == "EQUITY" => new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                { "EQUITY" },
            "PL" when accountType == "REVENUE" => new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                { "REVENUE", "OPERATING", "INVESTING", "FINANCING", "DISCONTINUED_OPERATIONS" },
            "PL" when accountType == "EXPENSE" => new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                { "PURCHASES", "COST_OF_SALES", "OPERATING", "INVESTING", "FINANCING", "INCOME_TAX", "DISCONTINUED_OPERATIONS" },
            "SOCE" when accountType == "EQUITY" => new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                { "PROFIT_LOSS", "OTHER_COMPREHENSIVE_INCOME", "OWNER_CONTRIBUTIONS", "DISTRIBUTIONS", "OTHER_CHANGES" },
            _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        };
        var choices = new List<Choice> { new(string.Empty, T("FinStmt.None")) };
        choices.AddRange(lines.Where(line => allowed.Contains(line.LineCode)).Select(line =>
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

    private static Choice[] ActivityOptions() =>
    [
        new(string.Empty, T("FinStmt.None")),
        new("OPERATING", T("FinStmt.Operating")),
        new("INVESTING", T("FinStmt.Investing")),
        new("FINANCING", T("FinStmt.Financing"))
    ];

    private Choice[] ClosingOptions()
    {
        var type = _accountType.ToUpperInvariant();
        var choices = new List<Choice> { new(string.Empty, T("FinStmt.None")) };
        if (type == "REVENUE")
            choices.Add(new("REVENUE", T("FinStmt.Revenue")));
        else if (type == "EXPENSE")
            choices.Add(new("EXPENSE", T("FinStmt.Expense")));
        else if (type == "EQUITY")
        {
            choices.Add(new("RETAINED_EARNINGS", T("FinStmt.RetainedEarnings")));
            choices.Add(new("OWNER_DISTRIBUTION", T("FinStmt.OwnerDistribution")));
        }
        return choices.ToArray();
    }

    private static string Selected(ComboBox combo)
        => Convert.ToString(combo.SelectedValue, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!_loaded)
            return;

        try
        {
            await SaveStatementMappingAsync("SFP", Selected(CmbSfp), ChkSfpDescendants.IsChecked == true);
            await SaveStatementMappingAsync("PL", Selected(CmbPl), ChkPlDescendants.IsChecked == true);
            await SaveStatementMappingAsync("SOCE", Selected(CmbSoce), ChkSoceDescendants.IsChecked == true);

            var activity = Selected(CmbCashFlow);
            if (CmbCashFlow.IsEnabled)
            {
                if (string.IsNullOrWhiteSpace(activity))
                    await FinStmtRepo.RemoveCashFlowMappingAsync(_account.Id, CancellationToken.None);
                else
                    await FinStmtRepo.SaveCashFlowMappingAsync(
                        _account.Id, activity, activity, "DIRECT", 1m, CancellationToken.None);
            }

            var closingRole = Selected(CmbClosingRole);
            if (CmbClosingRole.IsEnabled)
            {
                if (string.IsNullOrWhiteSpace(closingRole))
                    await FinStmtRepo.RemoveClosingMappingAsync(_account.Id, CancellationToken.None);
                else
                    await FinStmtRepo.SaveClosingMappingAsync(_account.Id, closingRole, CancellationToken.None);
            }

            DialogResult = true;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "FinStmtWin.Save_Click");
            MessageBox.Show(this, Tf("FinStmt.SaveFailed", ex.Message), T("FinStmt.Title"),
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task SaveStatementMappingAsync(string statementCode, string lineCode, bool includeDescendants)
    {
        var supported = statementCode switch
        {
            "SFP" => _accountType.ToUpperInvariant() is "ASSET" or "LIABILITY" or "EQUITY",
            "PL" => _accountType.ToUpperInvariant() is "REVENUE" or "EXPENSE",
            "SOCE" => _accountType.Equals("EQUITY", StringComparison.OrdinalIgnoreCase),
            _ => false
        };
        if (!supported)
            return;

        if (string.IsNullOrWhiteSpace(lineCode))
            await FinStmtRepo.RemoveAccountMappingAsync(_account.Id, statementCode, CancellationToken.None);
        else
            await FinStmtRepo.SaveAccountMappingAsync(
                _account.Id, statementCode, lineCode, 1m, includeDescendants, CancellationToken.None);
    }

    private void UpdateDescendantOptions()
    {
        ChkSfpDescendants.IsEnabled = CmbSfp.IsEnabled && !string.IsNullOrWhiteSpace(Selected(CmbSfp));
        ChkPlDescendants.IsEnabled = CmbPl.IsEnabled && !string.IsNullOrWhiteSpace(Selected(CmbPl));
        ChkSoceDescendants.IsEnabled = CmbSoce.IsEnabled && !string.IsNullOrWhiteSpace(Selected(CmbSoce));
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    protected override void ApplyLocalizedText()
    {
        try
        {
            UiLoczr.ApplyToWindow(this);
            if (_loaded)
            {
                SetLineOptions(CmbSfp, "SFP", _sfpLines, Selected(CmbSfp));
                SetLineOptions(CmbPl, "PL", _plLines, Selected(CmbPl));
                SetLineOptions(CmbSoce, "SOCE", _soceLines, Selected(CmbSoce));
                SetOptions(CmbCashFlow, ActivityOptions(), Selected(CmbCashFlow));
                SetOptions(CmbCashMethod, new[]
                {
                    new Choice("DIRECT", T("FinStmt.Direct"))
                }, "DIRECT");
                SetOptions(CmbClosingRole, ClosingOptions(), Selected(CmbClosingRole));
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "FinStmtWin.ApplyLocalizedText");
        }
    }
}
