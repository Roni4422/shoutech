using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using ShouTech.App.Configuration;
using ShouTech.App.Localization;
using ShouTech.App.Services;
using ShouTech.Domain;

namespace ShouTech.App.Views;

/// <summary>
/// The account card body shared by the standalone AccCard window and
/// the chart-of-accounts window (one-window chart + card,
/// docs/COA_ONE_WINDOW_STUDY.md). Hosts own their action buttons and
/// navigation; this panel owns the fields, validation, lifecycle
/// guards, and persistence through AccRepo. Every field shown here
/// persists through AccRepo.Save — there are no UI-only fields.
/// Balances come from the loaded record (computed by AccRepo from
/// posted journal lines); a host may override the displayed totals
/// with <see cref="SetBalances"/> (the chart aggregates a group
/// account's descendants).
/// </summary>
internal partial class AccCardPanel : UserControl
{
    private bool _isNew;
    private bool _isEditing;
    private bool _readOnlyMode;
    private AccRepo.AccRec? _current;
    private string _snapshot = string.Empty;

    public AccCardPanel()
    {
        InitializeComponent();
        RefreshLists();
        Clear();
    }

    public AccRepo.AccRec? Current => _current;
    public bool IsNew => _isNew;
    public bool IsEditing => _isEditing;

    /// <summary>True when the panel holds unsaved edits.</summary>
    public bool IsDirty => _isEditing && !string.Equals(Snapshot(), _snapshot, StringComparison.Ordinal);

    public event EventHandler? Saved;
    public event EventHandler? Deleted;
    public event EventHandler? RecordChanged;

    public InfoRef? CurrentInfoRef
        => _current is { } record
            ? new InfoRef(InfoKind.Account, GuidId: record.Id, Code: record.Code)
            : null;

    private Window? OwnerWindow => Window.GetWindow(this);

    private static string T(string key) => Loc.Get(key, key);

    private static readonly ConcurrentDictionary<string, CompositeFormat> Formats = new();

    private static string Tf(string key, params object?[] args)
    {
        var format = Formats.GetOrAdd(T(key), static value => CompositeFormat.Parse(value));
        return string.Format(CultureInfo.CurrentCulture, format, args);
    }

    private void ShowMsg(string message, string title, MessageBoxImage image)
    {
        if (image == MessageBoxImage.Warning) DlgSvc.Warning(OwnerWindow, message, title);
        else if (image == MessageBoxImage.Information) DlgSvc.Info(OwnerWindow, message, title);
        else DlgSvc.Error(OwnerWindow, message, title);
    }

    private MessageBoxResult AskMsg(string message, string title, MessageBoxImage image)
        => DlgSvc.ConfirmWarning(OwnerWindow, message, title)
            ? MessageBoxResult.Yes
            : MessageBoxResult.No;

    /// <summary>One combo option: canonical stored value + localized display.</summary>
    private sealed class AccOption
    {
        public AccOption(string value, string display) { Value = value; Display = display; }
        public string Value { get; }
        public string Display { get; }
        public override string ToString() => Display;
    }

    private static AccOption[] Options(params (string Value, string Key)[] items)
        => items.Select(x => new AccOption(x.Value, T(x.Key))).ToArray();

    private static string? SelectedValue(ComboBox combo)
        => (combo.SelectedItem as AccOption)?.Value;

    private static void SelectValue(ComboBox combo, string? value)
    {
        combo.SelectedItem = combo.Items.Cast<object>()
            .FirstOrDefault(x => x is AccOption o && string.Equals(o.Value, value, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Rebuilds the account pickers (parent/closing) and option lists from the database.</summary>
    public void RefreshLists()
    {
        var rows = AccRepo.LoadAll();
        var parent = SelectedParentCode();
        var closing = SelectedClosingCode();
        var parentItems = rows
            .Where(x => string.Equals(x.PostingMode, "Summary", StringComparison.OrdinalIgnoreCase)
                && !IsFinalAccount(x)
                && !string.Equals(x.SystemRole, "SYSTEM_ROOT_CLOSING", StringComparison.OrdinalIgnoreCase)
                && (string.Equals(x.Status, "Active", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(x.Code, parent, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(x => x.Code, StringComparer.Ordinal)
            .Select(x => x.Code + " - " + x.Name)
            .ToList();
        var closingItems = rows
            .Where(x => IsFinalAccount(x)
                && (string.Equals(x.Status, "Active", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(x.Code, closing, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(x => x.Code, StringComparer.Ordinal)
            .Select(x => x.Code + " - " + x.Name)
            .ToList();
        CmbParent.ItemsSource = parentItems;
        CmbClosing.ItemsSource = closingItems;
        SelectParent(parent);
        SelectClosing(closing);
        var companyCurrency = UsrPref.Load().CurrencyCode;
        CmbCurrency.ItemsSource = string.IsNullOrWhiteSpace(companyCurrency)
            ? new List<string>()
            : new List<string> { companyCurrency };
        RefreshOptionLists();
    }

    private void RefreshOptionLists()
    {
        var status = SelectedValue(CmbStatus);
        var risk = SelectedValue(CmbRisk);
        var posting = SelectedValue(CmbPostingMode);
        var cost = SelectedValue(CmbCostCenter);
        var warning = SelectedValue(CmbWarningSide);
        var side = SelectedValue(CmbAccountSide);
        var accountRole = SelectedValue(CmbAccountRole);
        CmbStatus.ItemsSource = Options(("Active", "AccCard.StatusActive"), ("Disabled", "AccCard.StatusDisabled"));
        CmbRisk.ItemsSource = Options(("Low", "AccCard.RiskLow"), ("Medium", "AccCard.RiskMedium"), ("High", "AccCard.RiskHigh"));
        CmbPostingMode.ItemsSource = Options(("Postable", "AccCard.PostingPostable"), ("Summary", "AccCard.PostingSummary"));
        CmbCostCenter.ItemsSource = Options(("Unspecified", "AccCard.CostUnspecified"), ("Required", "AccCard.CostRequiredOption"), ("Optional", "AccCard.CostOptional"));
        CmbWarningSide.ItemsSource = Options(("NONE", "AccCard.WarningNone"), ("DEBIT", "AccCard.Debit"), ("CREDIT", "AccCard.Credit"));
        CmbAccountSide.ItemsSource = Options(("DEBIT", "AccCard.Debit"), ("CREDIT", "AccCard.Credit"), ("BOTH", "AccCard.SideBoth"));
        CmbAccountRole.ItemsSource = Options(
            (string.Empty, "AccCard.RoleNone"),
            ("CASH", "AccCard.RoleCash"),
            ("BANK", "AccCard.RoleBank"),
            ("PAYMENT_PROVIDER", "AccCard.RolePaymentProvider"),
            ("CUSTOMER", "AccCard.RoleCustomer"),
            ("SUPPLIER", "AccCard.RoleSupplier"),
            ("INVENTORY", "AccCard.RoleInventory"),
            ("ASSET", "AccCard.RoleAsset"),
            ("EQUITY", "AccCard.RoleEquity"),
            ("LIABILITY", "AccCard.RoleLiability"),
            ("REVENUE", "AccCard.RoleRevenue"),
            ("EXPENSE", "AccCard.RoleExpense"),
            ("SALES_REVENUE", "AccCard.RoleSalesRevenue"),
            ("SALES_RETURNS", "AccCard.RoleSalesReturns"),
            ("SALES_DISCOUNTS", "AccCard.RoleSalesDiscounts"),
            ("OTHER_INCOME", "AccCard.RoleOtherIncome"),
            ("COGS", "AccCard.RoleCogs"),
            ("PURCHASES", "AccCard.RolePurchases"),
            ("PURCHASE_RETURNS", "AccCard.RolePurchaseReturns"),
            ("PURCHASE_DISCOUNTS", "AccCard.RolePurchaseDiscounts"),
            ("PURCHASE_PRICE_VARIANCE", "AccCard.RolePurchasePriceVariance"),
            ("FOREIGN_EXCHANGE_LOSSES", "AccCard.RoleForeignExchangeLosses"),
            ("DEPRECIATION_EXPENSE", "AccCard.RoleDepreciationExpense"),
            ("SUPPLIER_ADVANCES", "AccCard.RoleSupplierAdvances"),
            ("WORK_IN_PROGRESS", "AccCard.RoleWorkInProgress"),
            ("FINISHED_GOODS", "AccCard.RoleFinishedGoods"),
            ("APPLIED_MANUFACTURING_OVERHEAD", "AccCard.RoleAppliedManufacturingOverhead"),
            ("MANUFACTURING_VARIANCE", "AccCard.RoleManufacturingVariance"));
        if (status != null) SelectValue(CmbStatus, status);
        if (risk != null) SelectValue(CmbRisk, risk);
        if (posting != null) SelectValue(CmbPostingMode, posting);
        if (cost != null) SelectValue(CmbCostCenter, cost);
        if (warning != null) SelectValue(CmbWarningSide, warning);
        if (side != null) SelectValue(CmbAccountSide, side);
        if (accountRole != null) SelectValue(CmbAccountRole, accountRole);
    }

    /// <summary>Relocalizes the code-built option lists after a language switch.</summary>
    public void ApplyLanguage()
    {
        RefreshOptionLists();
        UpdateRiskIndicator();
    }

    /// <summary>Picker hosts force view-only: editing entry points become no-ops.</summary>
    public void SetReadOnlyMode(bool readOnly)
    {
        _readOnlyMode = readOnly;
        if (readOnly)
        {
            _isEditing = false;
            SetFieldsEditable(false);
            _snapshot = Snapshot();
        }
    }

    /// <summary>Loads an existing account in view mode, or a blank new account when null.</summary>
    public void LoadAccount(AccRepo.AccRec? record, string? parentCode = null)
    {
        _current = record;
        _isNew = record is null;
        _isEditing = record is null && !_readOnlyMode;
        RefreshLists();
        LoadRecord(parentCode);
        SetFieldsEditable(_isEditing);
        UpdateRiskIndicator();
        _snapshot = Snapshot();
        RecordChanged?.Invoke(this, EventArgs.Empty);
    }

    public void NewAccount(string? parentCode)
    {
        if (_readOnlyMode) return;
        LoadAccount(null, parentCode);
        TxtNameAr.Focus();
    }

    /// <summary>Blank read-only card (no selection).</summary>
    public void Clear()
    {
        _current = null;
        _isNew = false;
        _isEditing = false;
        TxtCode.Clear();
        TxtNameAr.Clear();
        TxtNameEn.Clear();
        TxtDescription.Clear();
        TxtTaxRate.Text = "0";
        TxtEstBudget.Text = "0";
        TxtParity.Text = "1.00000";
        CmbCurrency.Text = string.Empty;
        DtReconcile.SelectedDate = null;
        SelectParent(null);
        SelectClosing(null);
        SelectValue(CmbStatus, "Active");
        SelectValue(CmbRisk, "Low");
        SelectValue(CmbPostingMode, "Postable");
        SelectValue(CmbCostCenter, "Unspecified");
        SelectValue(CmbWarningSide, "NONE");
        SelectValue(CmbAccountSide, "BOTH");
        SelectValue(CmbAccountRole, string.Empty);
        foreach (var check in new[] { ChkReconcile, ChkTaxable, ChkForeign, ChkCostRequired, ChkBudget, ChkDefault })
            check.IsChecked = false;
        SetBalances(0, 0);
        SetFieldsEditable(false);
        UpdateRiskIndicator();
        _snapshot = Snapshot();
        RecordChanged?.Invoke(this, EventArgs.Empty);
    }

    public void FocusName() => TxtNameAr.Focus();

    /// <summary>Overrides the displayed debit/credit totals (balance = debit − credit).</summary>
    public void SetBalances(decimal debit, decimal credit)
    {
        TxtDebit.Text = debit.ToString("N2", CultureInfo.InvariantCulture);
        TxtCredit.Text = credit.ToString("N2", CultureInfo.InvariantCulture);
        TxtBalance.Text = (debit - credit).ToString("N2", CultureInfo.InvariantCulture);
    }

    private void SetFieldsEditable(bool editable)
    {
        foreach (var box in new[] { TxtNameAr, TxtNameEn, TxtDescription, TxtTaxRate, TxtEstBudget, TxtParity })
            box.IsReadOnly = !editable;
        foreach (var combo in new[] { CmbParent, CmbStatus, CmbRisk, CmbPostingMode, CmbCostCenter, CmbClosing, CmbWarningSide, CmbAccountSide, CmbAccountRole, CmbCurrency })
            combo.IsEnabled = editable;
        foreach (var check in new[] { ChkReconcile, ChkTaxable, ChkForeign, ChkCostRequired, ChkBudget, ChkDefault })
            check.IsEnabled = editable;
        DtReconcile.IsEnabled = editable;
        TxtCode.IsReadOnly = !editable;
    }

    private void LoadRecord(string? parentCode)
    {
        if (_current is null)
        {
            TxtCode.Clear();
            TxtNameAr.Clear();
            TxtNameEn.Clear();
            TxtDescription.Clear();
            TxtTaxRate.Text = "0";
            SelectValue(CmbStatus, "Active");
            SelectValue(CmbRisk, "Low");
            SelectValue(CmbPostingMode, "Postable");
            SelectValue(CmbCostCenter, "Unspecified");
            ChkReconcile.IsChecked = false;
            ChkTaxable.IsChecked = false;
            ChkForeign.IsChecked = false;
            ChkCostRequired.IsChecked = false;
            ChkBudget.IsChecked = false;
            ChkDefault.IsChecked = false;
            SelectClosing(null);
            SelectValue(CmbWarningSide, "NONE");
            SelectValue(CmbAccountSide, "BOTH");
            SelectValue(CmbAccountRole, string.Empty);
            TxtEstBudget.Text = "0";
            CmbCurrency.Text = UsrPref.Load().CurrencyCode;
            TxtParity.Text = "1.00000";
            DtReconcile.SelectedDate = null;
            SetBalances(0, 0);
            SelectParent(parentCode);
            if (!string.IsNullOrWhiteSpace(parentCode))
            {
                GenerateNextCode(parentCode);
                SelectClosing(FinalAccountForParent(parentCode));
            }
            return;
        }

        TxtCode.Text = _current.Code;
        TxtNameAr.Text = _current.Name;
        TxtNameEn.Text = _current.NameEn;
        SelectParent(_current.ParentCode);
        SelectValue(CmbStatus, _current.Status);
        SelectValue(CmbRisk, _current.Risk);
        SelectValue(CmbPostingMode, _current.PostingMode);
        SelectValue(CmbCostCenter, _current.CostCenter);
        ChkReconcile.IsChecked = _current.Reconcile;
        ChkTaxable.IsChecked = _current.Taxable;
        ChkForeign.IsChecked = _current.ForeignCurrency;
        ChkCostRequired.IsChecked = _current.CostRequired;
        ChkBudget.IsChecked = _current.Budget;
        ChkDefault.IsChecked = _current.IsDefault;
        TxtTaxRate.Text = _current.TaxRate.ToString(CultureInfo.InvariantCulture);
        SelectClosing(_current.ClosingCode);
        SelectValue(CmbWarningSide, _current.WarningSide);
        SelectValue(CmbAccountSide, _current.AccountSide);
        SelectValue(CmbAccountRole, _current.AccountRole);
        TxtEstBudget.Text = _current.EstimatedBudget.ToString(CultureInfo.InvariantCulture);
        CmbCurrency.Text = _current.CurrencyCode ?? string.Empty;
        TxtParity.Text = _current.ExchangeParity.ToString("0.00000", CultureInfo.InvariantCulture);
        DtReconcile.SelectedDate = DateTime.TryParse(_current.ReconciliationDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var recDate)
            ? recDate
            : null;
        TxtDescription.Text = _current.Description;
        SetBalances(_current.Debit, _current.Credit);
    }

    private string Snapshot() => string.Join("\u001f",
        TxtCode.Text, TxtNameAr.Text, TxtNameEn.Text, TxtDescription.Text,
        TxtTaxRate.Text, TxtEstBudget.Text, TxtParity.Text, CmbCurrency.Text,
        SelectedValue(CmbStatus), SelectedValue(CmbRisk), SelectedValue(CmbPostingMode),
        SelectedValue(CmbCostCenter), SelectedValue(CmbWarningSide), SelectedValue(CmbAccountSide),
        SelectedValue(CmbAccountRole),
        SelectedParentCode(), SelectedClosingCode(),
        ChkReconcile.IsChecked, ChkTaxable.IsChecked, ChkForeign.IsChecked,
        ChkCostRequired.IsChecked, ChkBudget.IsChecked, ChkDefault.IsChecked,
        DtReconcile.SelectedDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    private static bool IsFinalAccount(AccRepo.AccRec account)
        => account.SystemRole?.StartsWith("SYSTEM_CLOSING_", StringComparison.OrdinalIgnoreCase) == true
            && string.Equals(account.PostingMode, "Summary", StringComparison.OrdinalIgnoreCase);

    private static string? FinalAccountForParent(string parentCode)
    {
        var finalCode = AccRepo.FindByCode(parentCode)?.ClosingCode;
        return string.IsNullOrWhiteSpace(finalCode)
            ? AccRepo.SuggestFinalAccountCode(parentCode)
            : finalCode;
    }

    private void SelectParent(string? parentCode)
    {
        if (string.IsNullOrWhiteSpace(parentCode)) { CmbParent.SelectedIndex = -1; return; }
        var match = CmbParent.Items.Cast<object>().FirstOrDefault(x => x.ToString()?.StartsWith(parentCode + " -", StringComparison.OrdinalIgnoreCase) == true);
        CmbParent.SelectedItem = match;
    }

    private string? SelectedParentCode()
    {
        var text = CmbParent.SelectedItem?.ToString();
        if (string.IsNullOrWhiteSpace(text)) return null;
        var dash = text.IndexOf(" -", StringComparison.Ordinal);
        return dash > 0 ? text[..dash].Trim() : text.Trim();
    }

    private void SelectClosing(string? closingCode)
    {
        if (string.IsNullOrWhiteSpace(closingCode)) { CmbClosing.SelectedIndex = -1; return; }
        var match = CmbClosing.Items.Cast<object>().FirstOrDefault(x => x.ToString()?.StartsWith(closingCode + " -", StringComparison.OrdinalIgnoreCase) == true);
        CmbClosing.SelectedItem = match;
    }

    private string? SelectedClosingCode()
    {
        var text = CmbClosing.SelectedItem?.ToString();
        if (string.IsNullOrWhiteSpace(text)) return null;
        var dash = text.IndexOf(" -", StringComparison.Ordinal);
        return dash > 0 ? text[..dash].Trim() : text.Trim();
    }

    private void CmbParent_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized || !_isNew) return;
        var parent = SelectedParentCode();
        if (!string.IsNullOrWhiteSpace(parent))
        {
            GenerateNextCode(parent);
            SelectClosing(FinalAccountForParent(parent));
        }
        else
        {
            TxtCode.Clear();
            SelectClosing(null);
        }
    }

    private void GenerateNextCode(string parentCode)
    {
        try { TxtCode.Text = AccRepo.NextChildCode(parentCode); }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AccCardPanel.GenerateNextCode");
            ShowMsg(ex.Message, T("AccCard.AccountNumberingTitle"), MessageBoxImage.Warning);
        }
    }

    private void CmbRisk_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsInitialized) UpdateRiskIndicator();
    }

    private void UpdateRiskIndicator()
    {
        if (RiskIndicator == null || CmbRisk.SelectedItem == null) return;
        var risk = SelectedValue(CmbRisk) ?? "Low";
        RiskIndicator.Fill = risk switch
        {
            "Medium" => VisuId.ResolveBrushResource("InfoBrush", "#2878B5"),
            "High" => VisuId.ResolveBrushResource("ErrorBrush", "#C0392B"),
            _ => VisuId.ResolveBrushResource("SuccessBrush", "#198754")
        };
        var bg = TryGetBrushColor("BackgroundBrush");
        var dark = bg.HasValue && bg.Value.R * 299 + bg.Value.G * 587 + bg.Value.B * 114 < 128000;
        RiskIndicator.Effect = dark ? new DropShadowEffect { Color = Colors.White, BlurRadius = 5, ShadowDepth = 0, Opacity = 0.7 } : null;
    }

    private Color? TryGetBrushColor(string key) => TryFindResource(key) is SolidColorBrush b ? b.Color : null;

    public void BeginEdit()
    {
        if (_readOnlyMode) return;
        _isEditing = true;
        SetFieldsEditable(true);
        _snapshot = Snapshot();
        TxtNameAr.Focus();
    }

    /// <summary>Validates and persists the card. Returns true when saved.</summary>
    public bool Save()
    {
        if (_readOnlyMode) return false;
        if (!_isNew && !_isEditing)
        {
            ShowMsg(T("AccCard.MsgEditFirst"), T("AccountCard"), MessageBoxImage.Information);
            return false;
        }

        var code = TxtCode.Text.Trim();
        var nameAr = TxtNameAr.Text.Trim();
        if (code.Length == 0 || nameAr.Length == 0)
        {
            ShowMsg(T("AccCard.MsgMissingData"), T("AccCard.MissingDataTitle"), MessageBoxImage.Warning);
            return false;
        }

        if (code.Any(c => !char.IsDigit(c)))
        {
            ShowMsg(T("AccCard.MsgDigitsOnly"), T("AccCard.AccountNumberTitle"), MessageBoxImage.Warning);
            return false;
        }

        var parent = SelectedParentCode();
        if (parent != null && code == parent)
        {
            ShowMsg(T("AccCard.MsgOwnParent"), T("AccCard.AccountNumberTitle"), MessageBoxImage.Warning);
            return false;
        }

        if (parent != null && !code.StartsWith(parent, StringComparison.OrdinalIgnoreCase))
        {
            ShowMsg(Tf("AccCard.MsgMustStartWithParent", parent), T("AccCard.AccountNumberTitle"), MessageBoxImage.Warning);
            return false;
        }

        if (!decimal.TryParse(TxtTaxRate.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var taxRate) || taxRate < 0 || taxRate > 100)
        {
            ShowMsg(T("AccCard.MsgTaxRange"), T("AccCard.TaxRateTitle"), MessageBoxImage.Warning);
            return false;
        }

        if (!decimal.TryParse(TxtEstBudget.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var estBudget) || estBudget < 0)
        {
            ShowMsg(T("AccCard.MsgTaxRange"), T("AccCard.EstimatedBudget"), MessageBoxImage.Warning);
            return false;
        }

        if (!decimal.TryParse(TxtParity.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parity) || parity <= 0)
        {
            ShowMsg(T("AccCard.MsgTaxRange"), T("AccCard.ExchangeParity"), MessageBoxImage.Warning);
            return false;
        }

        var closing = SelectedClosingCode();
        if (closing != null && code == closing)
        {
            ShowMsg(T("AccCard.MsgOwnParent"), T("AccCard.ClosingAccount"), MessageBoxImage.Warning);
            return false;
        }
        var postingMode = SelectedValue(CmbPostingMode) ?? "Postable";
        if (string.Equals(postingMode, "Postable", StringComparison.OrdinalIgnoreCase)
            && CmbClosing.Items.Count > 0
            && string.IsNullOrWhiteSpace(closing))
        {
            ShowMsg(T("AccCard.MsgClosingRequired"), T("AccCard.ClosingAccount"), MessageBoxImage.Warning);
            return false;
        }

        var value = new AccRepo.AccRec(
            _current?.Id ?? string.Empty, code, parent, nameAr, TxtNameEn.Text.Trim(),
            SelectedValue(CmbPostingMode) ?? "Postable",
            SelectedValue(CmbStatus) ?? "Active", SelectedValue(CmbRisk) ?? "Low",
            SelectedValue(CmbCostCenter) ?? "Unspecified", ChkReconcile.IsChecked == true,
            ChkTaxable.IsChecked == true, ChkForeign.IsChecked == true, ChkCostRequired.IsChecked == true,
            ChkBudget.IsChecked == true, ChkDefault.IsChecked == true, taxRate, TxtDescription.Text.Trim(),
            ParseAmount(TxtBalance.Text), ParseAmount(TxtDebit.Text), ParseAmount(TxtCredit.Text),
            ClosingCode: closing,
            WarningSide: SelectedValue(CmbWarningSide) ?? "NONE",
            AccountSide: SelectedValue(CmbAccountSide) ?? "BOTH",
            EstimatedBudget: estBudget,
            CurrencyCode: string.IsNullOrWhiteSpace(CmbCurrency.Text) ? null : CmbCurrency.Text.Trim(),
            ExchangeParity: parity,
            ReconciliationDate: DtReconcile.SelectedDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            AccountRole: SelectedValue(CmbAccountRole) ?? string.Empty);

        var codeChanged = _current != null && !string.Equals(_current.Code, code, StringComparison.OrdinalIgnoreCase);
        var renumber = false;
        if (codeChanged && AccRepo.HasChildren(_current!.Code))
            renumber = AskMsg(Tf("AccCard.MsgRenumber", _current.Code, code), T("AccCard.RenumberTitle"), MessageBoxImage.Question) == MessageBoxResult.Yes;

        try
        {
            var id = AccRepo.Save(_current, value, renumber);
            _current = AccRepo.FindById(id);
            _isNew = false;
            _isEditing = false;
            SetFieldsEditable(false);
            if (_current != null)
                SetBalances(_current.Debit, _current.Credit);
            _snapshot = Snapshot();
            Saved?.Invoke(this, EventArgs.Empty);
            RecordChanged?.Invoke(this, EventArgs.Empty);
            ShowMsg(T("AccCard.MsgSaved"), "ShouTech ERP", MessageBoxImage.Information);
            return true;
        }
        catch (Exception ex)
        {
            AppHost.Logging?.LogError("AccountCard", $"Failed to save account | AccountCode={code}", ex);
            ShowMsg(Tf("AccCard.MsgSaveFailed", ex.Message), T("AccCard.SaveAccountTitle"), MessageBoxImage.Error);
            return false;
        }
    }

    private static decimal ParseAmount(string text) => decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : 0;

    public void Disable()
    {
        if (_readOnlyMode || _current == null) return;

        try
        {
            var guard = AccRepo.CheckLifecycle(_current);
            if (!guard.CanDisable)
            {
                ShowMsg(Tf("AccCard.MsgCannotDisable", string.Join(Environment.NewLine, guard.Reasons.Select(x => "• " + x))),
                    T("AccCard.DisableTitle"), MessageBoxImage.Warning);
                return;
            }

            if (AskMsg(T("AccCard.MsgConfirmDisable"), T("AccCard.DisableTitle"), MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            SelectValue(CmbStatus, "Disabled");
            _isEditing = true;
            SetFieldsEditable(true);
            Save();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AccCardPanel.Disable");
            ShowMsg(Tf("AccCard.MsgDisableFailed", ex.Message), T("AccCard.DisableTitle"), MessageBoxImage.Error);
        }
    }

    /// <summary>Soft-deletes the account into the recycle bin. Returns true when deleted.</summary>
    public bool Delete()
    {
        if (_readOnlyMode) return false;
        if (_current == null)
        {
            ShowMsg(T("Common.SelectRecord"), T("AccountCard"), MessageBoxImage.Information);
            return false;
        }

        try
        {
            var guard = AccRepo.CheckLifecycle(_current);
            if (!guard.CanDelete)
            {
                ShowMsg(Tf("AccCard.MsgCannotDelete", string.Join(Environment.NewLine, guard.Reasons.Select(x => "• " + x))),
                    T("AccCard.DeleteTitle"), MessageBoxImage.Warning);
                return false;
            }

            if (AskMsg(Tf("AccCard.MsgConfirmDelete", _current.Code, _current.Name), T("AccCard.ConfirmDeleteTitle"), MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return false;

            AccRepo.Delete(_current);
            Deleted?.Invoke(this, EventArgs.Empty);
            RecordChanged?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AccCardPanel.Delete");
            ShowMsg(Tf("AccCard.MsgDeleteFailed", ex.Message), T("AccCard.DeleteTitle"), MessageBoxImage.Error);
            return false;
        }
    }
}
