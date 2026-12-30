using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ShouTech.App.Configuration;
using ShouTech.App.Reporting.Invoices;
using ShouTech.App.Services;
using ShouTech.Domain.Entities;

using ShouTech.Domain;
namespace ShouTech.App.Views;

/// <summary>
/// POS payment window (the Total button): split-payment allocation
/// of one bill. The cashier types an amount and presses a payment
/// method (cash / K-Net / Visa / credit / any configured method) to
/// allocate it; pressing with no typed amount allocates the rest.
/// Allocated/remaining are shown live and OK (Complete) enables only
/// at exact balance (PosSplitAllocator, POS-1004); a credit
/// allocation requires the named customer PosWin resolved. Card
/// commission (per-method rate in Options) is previewed per
/// allocation; posting debits cash/bank net of commission and the
/// commission account. Posting goes through PosPosting.CompleteSale
/// and a posted sale prints its receipt through InvPrn.
/// </summary>
public sealed class PosCheckoutWin : BaseWin
{
    protected override string? ScheduleTintName => "Yarrow";
    private readonly InvDoc _doc;
    private readonly Guid? _sessionId;
    private readonly string? _sessionNo;
    private readonly string? _terminalCode;
    private readonly PosDiscountApproval? _discountApproval;
    private readonly TextBlock _docNo = new();
    private readonly TextBlock _date = new();
    private readonly TextBlock _customer = new();
    private readonly TextBlock _session = new();
    private readonly TextBlock _total = new() { FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(20), FontWeight = FontWeights.Bold };
    private readonly WrapPanel _methodPanel = new();
    private readonly StackPanel _allocationPanel = new();
    private readonly TextBox _allocateAmount = new();
    private readonly TextBlock _allocated = new();
    private readonly Dictionary<string, TextBox> _methodRefs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _savedRefs = new(StringComparer.OrdinalIgnoreCase);
    private readonly PosSplitAllocator _allocator;
    private int Decimals => _allocator.Decimals;
    private string Money(decimal value) => value.ToString("F" + Decimals, CultureInfo.InvariantCulture);
    private readonly List<PosPaymentMethod> _methods = new();
    private readonly TextBox _cashTendered = new() { Text = "0" };
    private readonly TextBox _pointsApplied = new() { Text = "0" };
    private readonly TextBlock _loyaltyInfo = new();
    private readonly Button _maxPoints = new();
    private TextBox? _keypadTarget;
    private PosSettings _settings = new();
    private decimal _loyaltyBalance;
    private string _defaultTender = "Cash";
    private readonly decimal? _initialCashTendered;
    private readonly TextBlock _change = new() { FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(16), FontWeight = FontWeights.Bold };
    private readonly TextBlock _remaining = new();
    private readonly Button _complete = new();
    private readonly Button _cancel = new();

    /// <summary>The posted document and its change, for the caller.</summary>
    public InvDoc? PostedDoc { get; private set; }
    public decimal ChangeDue { get; private set; }

    public PosCheckoutWin(InvDoc doc, Guid? sessionId, string? sessionNo, string defaultTender,
        PosDiscountApproval? discountApproval = null, decimal? initialCashTendered = null,
        string? terminalCode = null)
    {
        _doc = doc ?? throw new ArgumentNullException(nameof(doc));
        _sessionId = sessionId;
        _sessionNo = sessionNo;
        _terminalCode = terminalCode;
        _discountApproval = discountApproval;
        Width = 620;
        Height = 560;
        MinWidth = 540;
        // Honest content height after the 2026-11-20 compaction below is
        // ~374 DIP (see FIX_POSCHECKOUT_MINIMUM.md); 372 leaves the middle
        // band a few DIP of scroll at the minimum instead of clipping.
        // Must stay <= 684x384 (verify_screenfit.py cap).
        MinHeight = 372;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = false;
        _defaultTender = defaultTender;
        _allocator = new PosSplitAllocator(doc.GrandTotal,
            PosTenderMath.DecimalsForCurrency(doc.CurrencyCode), doc.PartyId is not null);
        _initialCashTendered = initialCashTendered;
        BuildUi();
        _complete.IsEnabled = false;
        Loaded += async (_, _) => await LoadCheckoutDataAsync();
        PreviewKeyDown += OnMethodShortcutKeyDown;
        UpdateTenderMath();
    }

    private void BuildUi()
    {
        var root = new Grid { Margin = new Thickness(10) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
        var title = new TextBlock { Text = T("POS.CheckoutTitle"), FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(16), FontWeight = FontWeights.SemiBold };
        title.Tag = "POS.CheckoutTitle";
        header.Children.Add(title);
        var document = CreateFormGrid(2);
        AddFormField(document, 0, 0, "Invoice.DocNo", _docNo);
        AddFormField(document, 0, 1, "Invoice.Date", _date);
        AddFormField(document, 1, 0, "Invoice.CustomerName", _customer);
        AddFormField(document, 1, 1, "POS.SessionNo", _session);
        header.Children.Add(document);
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        var content = new StackPanel();
        var totalPanel = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(8), Margin = new Thickness(0, 2, 0, 6) };
        totalPanel.SetResourceReference(Border.BackgroundProperty, "SurfaceSecondaryBrush");
        _total.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        totalPanel.Child = _total;
        content.Children.Add(totalPanel);

        var allocateGrid = CreateFormGrid(2);
        AddTenderField(allocateGrid, 0, 0, "POS.AllocateAmount", _allocateAmount);
        content.Children.Add(allocateGrid);
        var hint = new TextBlock { Text = T("POS.PressMethodHint"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 4) };
        hint.Tag = "POS.PressMethodHint";
        content.Children.Add(hint);
        content.Children.Add(_methodPanel);
        content.Children.Add(BuildKeypad());
        content.Children.Add(_allocationPanel);
        content.Children.Add(_allocated);
        var extras = CreateFormGrid(2);
        AddTenderField(extras, 0, 0, "POS.TenderCashGiven", _cashTendered);
        AddTenderField(extras, 0, 1, "POS.TenderPoints", _pointsApplied);
        content.Children.Add(extras);
        content.Children.Add(_loyaltyInfo);
        // Existing loyalty machinery, one press: redeem the maximum
        // this bill/customer allows (balance + redeem-% cap, L5).
        _maxPoints.Content = T("POS.LoyaltyMaxRedeem");
        _maxPoints.Tag = "POS.LoyaltyMaxRedeem";
        FlowAlign.Start(_maxPoints);
        _maxPoints.Margin = new Thickness(0, 2, 0, 2);
        _maxPoints.SetResourceReference(StyleProperty, "VisuButtonStyle");
        _maxPoints.IsEnabled = false;
        _maxPoints.Click += (_, _) =>
        {
            _pointsApplied.Text = Money(PosLoyaltyMath.MaxRedeemable(
                _doc.GrandTotal, _loyaltyBalance, _settings, Decimals));
            _allocateAmount.Focus();
            _allocateAmount.SelectAll();
        };
        content.Children.Add(_maxPoints);

        _change.Margin = new Thickness(0, 4, 0, 0);
        content.Children.Add(_change);
        content.Children.Add(_remaining);
        // The middle band scrolls vertically: at the 372 minimum the
        // compacted content is ~374 DIP, so a few DIP of font-metric
        // variance degrades to a tiny scroll instead of clipping, and
        // the Complete/Cancel buttons (row 2) stay visible regardless.
        var contentScroll = new ScrollViewer
        {
            Content = content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(contentScroll, 1);
        root.Children.Add(contentScroll);

        var actions = new StackPanel { Orientation = Orientation.Horizontal,  Margin = new Thickness(0, 6, 0, 0) };
        FlowAlign.End(actions);
        ConfigureButton(_cancel, "Common.Cancel");
        ConfigureButton(_complete, "POS.CompleteSale");
        _complete.MinWidth = ShouTech.App.Services.VisuId.PrimaryButtonMinWidth;
        _complete.SetResourceReference(StyleProperty, "PrimaryButtonStyle");
        _cancel.Click += (_, _) => Close();
        _complete.Click += (_, _) => CompleteSale();
        actions.Children.Add(_cancel);
        actions.Children.Add(_complete);
        Grid.SetRow(actions, 2);
        root.Children.Add(actions);

        Content = root;
        _docNo.Text = _doc.DocNo;
        _date.Text = _doc.DocDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        _customer.Text = string.IsNullOrWhiteSpace(_doc.PartyName) ? T("POS.WalkIn") : $"{_doc.PartyCode} {_doc.PartyName}".Trim();
        _session.Text = _sessionNo ?? T("POS.Sessionless");
        _total.Text = T("Invoice.Total") + ": " + Money(_doc.GrandTotal) + " " + _doc.CurrencyCode;
        _allocateAmount.Text = Money(_doc.GrandTotal);
        _allocateAmount.TextChanged += (_, _) => UpdateTenderMath();
        _cashTendered.TextChanged += (_, _) => UpdateTenderMath();
        foreach (var box in new[] { _allocateAmount, _cashTendered, _pointsApplied })
        {
            var captured = box;
            box.GotFocus += (_, _) => _keypadTarget = captured;
        }
        _keypadTarget = _allocateAmount;
        _pointsApplied.TextChanged += (_, _) =>
        {
            if (_allocator.Allocated == 0m)
                _allocateAmount.Text = Money(Math.Max(0m, _doc.GrandTotal - Parse(_pointsApplied)));
            UpdateTenderMath();
        };
    }

    private async System.Threading.Tasks.Task LoadCheckoutDataAsync()
    {
        try
        {
            var service = AppHost.Pos ?? throw new InvalidOperationException(T("POS.ServiceUnavailable"));
            _settings = await service.GetSettingsAsync(CurrentCompanyCode);
            var methods = await service.GetPosPaymentMethodsAsync(CurrentCompanyCode);
            _methods.Clear();
            _methods.AddRange(methods);
            if (_settings.LoyaltyEnabled && !string.IsNullOrWhiteSpace(_doc.PartyCode) && AppHost.Definitions is not null)
            {
                var accounts = await AppHost.Definitions.ListLoyaltyAccountsAsync(CurrentCompanyCode);
                _loyaltyBalance = accounts
                    .FirstOrDefault(a => string.Equals(a.PartyCode, _doc.PartyCode, StringComparison.OrdinalIgnoreCase))
                    ?.PointsBalance ?? 0m;
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosCheckoutWin.LoadCheckoutDataAsync");
            _settings = new PosSettings();
            _methods.Clear();
            _methods.Add(new PosPaymentMethod { Code = "CASH", NameEn = T("POS.Cash"), Kind = "Cash", SortOrder = 1 });
            _methods.Add(new PosPaymentMethod { Code = "KNET", NameEn = T("POS.KNet"), Kind = "Card", SortOrder = 2 });
            _methods.Add(new PosPaymentMethod { Code = "VISA", NameEn = "Visa", Kind = "Card", SortOrder = 3 });
            _methods.Add(new PosPaymentMethod { Code = PosPaymentMethodMath.CreditCode, NameEn = T("POS.OnAccount"), Kind = "Other", SortOrder = 4 });
        }
        BuildMethodRows();
        ApplyDefaultTender();
        _pointsApplied.IsEnabled = _settings.LoyaltyEnabled && _doc.PartyId is not null;
        _maxPoints.IsEnabled = _pointsApplied.IsEnabled;
        var maxRedeem = PosLoyaltyMath.MaxRedeemable(_doc.GrandTotal, _loyaltyBalance, _settings, Decimals);
        _loyaltyInfo.Text = _settings.LoyaltyEnabled
            ? $"{T("POS.LoyaltyBalance")}: {Money(_loyaltyBalance)} · {T("POS.LoyaltyMaxRedeem")}: {Money(maxRedeem)} · {T("POS.LoyaltyEarn")}: {Money(PosLoyaltyMath.EarnFor(_doc.GrandTotal, _settings, Decimals))}"
            : string.Empty;
        UpdateTenderMath();
    }

    /// <summary>Touch keypad (video till pattern, ShouTech
    /// surface): digits/./backspace/clear edit the focused amount
    /// box (allocate / cash given / points), % converts the typed
    /// percent of the invoice total into an amount, and Total (F6)
    /// settles the remainder on the default method or pays when
    /// already balanced. Buttons never take focus, so the amount
    /// box keeps the caret.</summary>
    private Grid BuildKeypad()
    {
        var keys = new[] { "7", "8", "9", "⌫", "4", "5", "6", "C", "1", "2", "3", "%", "0", ".", "00", "TOTAL" };
        var grid = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        for (var c = 0; c < 4; c++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (var r = 0; r < 4; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var i = 0; i < keys.Length; i++)
        {
            var key = keys[i];
            var button = new Button
            {
                Content = key == "TOTAL" ? T("Invoice.Total") + " (F6)" : key,
                MinHeight = 38, Margin = new Thickness(2), Focusable = false,
                FontWeight = key == "TOTAL" ? FontWeights.Bold : FontWeights.Normal
            };
            if (key == "TOTAL") button.Tag = "POS.TotalKey";
            button.SetResourceReference(StyleProperty, "VisuButtonStyle");
            button.Click += (_, _) => PressKeypad(key);
            Grid.SetColumn(button, i % 4);
            Grid.SetRow(button, i / 4);
            grid.Children.Add(button);
        }
        return grid;
    }

    private void PressKeypad(string key)
    {
        if (key == "TOTAL") { OnF6TotalKey(); return; }
        var target = _keypadTarget ?? _allocateAmount;
        if (key == "%")
        {
            // Percent of the invoice value -> amount in the box.
            target.Text = Money(PosDiscountMath.AmountFromPercent(
                _doc.GrandTotal, Parse(target), Decimals));
        }
        else if (key == "00")
        {
            target.Text = PosKeypadMath.Press(PosKeypadMath.Press(
                SelectedAll(target) ? string.Empty : target.Text, "0", Decimals), "0", Decimals);
        }
        else
        {
            var current = SelectedAll(target) && key is not ("⌫" or "C") ? string.Empty : target.Text;
            target.Text = PosKeypadMath.Press(current, key, Decimals);
        }
        target.Focus();
        target.CaretIndex = target.Text.Length;
        UpdateTenderMath();
    }

    private static bool SelectedAll(TextBox box)
        => box.Text.Length > 0 && box.SelectionLength == box.Text.Length;

    /// <summary>F6 Total: balanced -> pay (OK); otherwise allocate
    /// the whole remainder to the POS-selected default method, so
    /// one more F6/OK completes. Credit still needs the customer
    /// (allocator refusal surfaces, nothing allocates).</summary>
    protected override bool OnF6TotalKey()
    {
        var remaining = _allocator.Remaining - Parse(_pointsApplied);
        if (remaining == 0m)
        {
            if (_complete.IsEnabled) CompleteSale();
            return true;
        }
        var method = _methods.FirstOrDefault(m =>
                string.Equals(m.Code, _defaultTender, StringComparison.OrdinalIgnoreCase))
            ?? _methods.FirstOrDefault(m => m.TenderType == PosTenderTypes.Cash)
            ?? _methods.FirstOrDefault();
        if (method is null) return true;
        _allocateAmount.Text = Money(remaining);
        AllocateTo(method);
        return true;
    }

    private void BuildMethodRows()
    {
        _methodPanel.Children.Clear();
        foreach (var method in _methods)
        {
            var captured = method;
            var label = string.IsNullOrWhiteSpace(method.Shortcut)
                ? method.DisplayNameFor(AppHost.Localization.GetCurrentLanguage())
                : $"{method.DisplayNameFor(AppHost.Localization.GetCurrentLanguage())} ({method.Shortcut})";
            var button = new Button
            {
                Content = label, MinWidth = 120, MinHeight = 40,
                Margin = new Thickness(0, 2, 8, 2),
                // The method selected on the POS window is the
                // suggested first press (amount box holds the total).
                FontWeight = string.Equals(method.Code, _defaultTender, StringComparison.OrdinalIgnoreCase)
                    ? FontWeights.Bold : FontWeights.Normal
            };
            button.SetResourceReference(StyleProperty, "VisuButtonStyle");
            button.Click += (_, _) => AllocateTo(captured);
            _methodPanel.Children.Add(button);
        }
        RefreshAllocations();
    }

    /// <summary>One method press: allocate the typed amount (the
    /// whole remainder when the amount box is empty/zero), then show
    /// the new remainder ready for the next press. Refusals (over the
    /// remainder, credit without a customer) surface as the cataloged
    /// error and change nothing.</summary>
    private void AllocateTo(PosPaymentMethod method)
    {
        try
        {
            var typed = Parse(_allocateAmount);
            var points = Parse(_pointsApplied);
            if (typed > 0 && typed > _allocator.Remaining - points)
                throw new AppError(ErrorCodes.PosTenderMismatch,
                    $"Allocating {Money(typed)} to {method.Code} exceeds the remaining {Money(_allocator.Remaining - points)} of the {Money(_allocator.BillTotal)} bill.");
            if (typed == 0m && points > 0)
                _allocator.Allocate(method, _allocator.Remaining - points,
                    _methodRefs.TryGetValue(method.Code, out var existingRef) ? existingRef.Text : null);
            else
                _allocator.Allocate(method, typed,
                    _methodRefs.TryGetValue(method.Code, out var reference) ? reference.Text : null);
        }
        catch (AppError ex)
        {
            AppHost.Errors.Report(ex.Code, ex, "PosCheckoutWin.AllocateTo");
            MessageBox.Show(this, ex.Message, T("Common.Error"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var cashAllocated = _allocator.Allocations
            .Where(a => a.Method.TenderType == PosTenderTypes.Cash).Sum(a => a.Amount);
        if (Parse(_cashTendered) < cashAllocated)
            _cashTendered.Text = Money(cashAllocated);
        RefreshAllocations();
        var remaining = _allocator.Remaining - Parse(_pointsApplied);
        _allocateAmount.Text = remaining > 0 ? Money(remaining) : "0";
        _allocateAmount.Focus();
        _allocateAmount.SelectAll();
        UpdateTenderMath();
    }

    private void RefreshAllocations()
    {
        // Preserve typed card references across rebuilds.
        foreach (var (code, box) in _methodRefs.ToList())
            if (!string.IsNullOrWhiteSpace(box.Text)) _savedRefs[code] = box.Text;
        _allocationPanel.Children.Clear();
        _methodRefs.Clear();
        foreach (var (method, amount, _) in _allocator.Allocations)
        {
            var captured = method;
            var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var commission = _allocator.CommissionFor(method);
            var label = new TextBlock
            {
                Text = method.DisplayNameFor(AppHost.Localization.GetCurrentLanguage())
                    + (commission > 0
                        ? $"  ({T("POS.Commission")} {Money(commission)} · {Money(amount - commission)})"
                        : string.Empty),
                VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap
            };
            Grid.SetColumn(label, 0);
            row.Children.Add(label);
            var amountText = new TextBlock
            {
                Text = Money(amount) + " " + _doc.CurrencyCode,
                VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold
            };
            Grid.SetColumn(amountText, 1);
            row.Children.Add(amountText);
            if (method.RequiresReference)
            {
                var reference = new TextBox
                {
                    Margin = new Thickness(8, 0, 0, 0), ToolTip = T("POS.CardRef"),
                    Text = _savedRefs.TryGetValue(method.Code, out var saved) ? saved : string.Empty
                };
                Grid.SetColumn(reference, 2);
                row.Children.Add(reference);
                _methodRefs[method.Code] = reference;
            }
            var clear = new Button { Content = T("POS.ClearAllocation"), Margin = new Thickness(8, 0, 0, 0) };
            clear.SetResourceReference(StyleProperty, "VisuButtonStyle");
            clear.Click += (_, _) =>
            {
                _allocator.Clear(captured.Code);
                RefreshAllocations();
                _allocateAmount.Text = Money(Math.Max(0m, _allocator.Remaining - Parse(_pointsApplied)));
                UpdateTenderMath();
            };
            Grid.SetColumn(clear, 3);
            row.Children.Add(clear);
            _allocationPanel.Children.Add(row);
        }
    }

    private void ApplyDefaultTender()
    {
        // Nothing is pre-allocated: the amount box carries the full
        // total, so one press on the default method settles the bill,
        // while typing a part amount and pressing methods splits it.
        // Cash handed over at the till (layout keypad tendered box)
        // carries into the cash-given field so change is computed.
        if (_initialCashTendered is > 0)
            _cashTendered.Text = Money(_initialCashTendered.Value);
        _allocateAmount.Text = Money(_doc.GrandTotal);
        _allocateAmount.Focus();
        _allocateAmount.SelectAll();
    }

    private void OnMethodShortcutKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        foreach (var method in _methods)
        {
            if (string.IsNullOrWhiteSpace(method.Shortcut)) continue;
            if (!ShortcutMatches(method.Shortcut!, e)) continue;
            e.Handled = true;
            AllocateTo(method);
            return;
        }
    }

    internal static bool ShortcutMatches(string shortcut, System.Windows.Input.KeyEventArgs e)
    {
        var parts = shortcut.Split('+').Select(p => p.Trim()).ToArray();
        var keyPart = parts[^1];
        var needsCtrl = parts.Any(p => string.Equals(p, "Ctrl", StringComparison.OrdinalIgnoreCase));
        var ctrlDown = (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) != 0;
        if (needsCtrl != ctrlDown) return false;
        if (keyPart.Length == 1 && char.IsDigit(keyPart[0]))
        {
            var digit = keyPart[0] - '0';
            return e.Key == System.Windows.Input.Key.D0 + digit || e.Key == System.Windows.Input.Key.NumPad0 + digit;
        }
        return Enum.TryParse<System.Windows.Input.Key>(keyPart, ignoreCase: true, out var key) && e.Key == key;
    }

    private static void AddTenderField(Grid grid, int row, int pair, string labelKey, Control control)
    {
        AddFormField(grid, row, pair, labelKey, control);
    }

    private static void ConfigureButton(Button button, string key)
    {
        button.Content = T(key);
        button.Tag = key;
        button.MinWidth = ShouTech.App.Services.VisuId.ButtonMinWidth;
        button.Margin = new Thickness(8, 0, 0, 0);
        button.SetResourceReference(StyleProperty, "VisuButtonStyle");
    }

    // Western digits only, invariant: amounts never depend on the
    // shell language's separators.
    private static decimal Parse(TextBox box)
        => decimal.TryParse(box.Text, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) ? value : 0m;

    private List<PosTender> BuildTenders()
    {
        var tenders = new List<PosTender>();
        var cashTotal = _allocator.Allocations
            .Where(a => a.Method.TenderType == PosTenderTypes.Cash).Sum(a => a.Amount);
        var firstCash = true;
        foreach (var (method, amount, _) in _allocator.Allocations)
        {
            if (amount <= 0) continue;
            var tender = new PosTender
            {
                TenderType = method.TenderType, Amount = amount,
                PaymentMethodCode = method.Code,
                CardRef = _methodRefs.TryGetValue(method.Code, out var reference)
                    ? reference.Text.Trim()
                    : _savedRefs.TryGetValue(method.Code, out var saved) ? saved : null
            };
            if (method.TenderType == PosTenderTypes.Cash)
            {
                tender.TenderedAmount = firstCash
                    ? (Parse(_cashTendered) > 0 ? Parse(_cashTendered) : cashTotal)
                    : amount;
                firstCash = false;
            }
            tenders.Add(tender);
        }
        var points = Parse(_pointsApplied);
        if (points > 0)
            tenders.Add(new PosTender
            {
                TenderType = PosTenderTypes.Points, Amount = points,
                PaymentMethodCode = "POINTS", PointsAmount = points
            });
        return tenders;
    }

    private void UpdateTenderMath()
    {
        var points = Parse(_pointsApplied);
        var allocated = _allocator.Allocated + points;
        var cashApplied = _allocator.Allocations
            .Where(a => a.Method.TenderType == PosTenderTypes.Cash).Sum(a => a.Amount);
        var change = cashApplied > 0m ? Math.Max(0m, Parse(_cashTendered) - cashApplied) : 0m;
        ChangeDue = change;
        _change.Text = $"{T("POS.Change")}: {Money(change)} {_doc.CurrencyCode}";
        _allocated.Text = $"{T("POS.Allocated")}: {Money(allocated)} {_doc.CurrencyCode}";
        var remaining = _doc.GrandTotal - allocated;
        _remaining.Text = remaining == 0m
            ? T("POS.TendersBalanced")
            : $"{T("POS.TendersRemaining")}: {Money(remaining)} {_doc.CurrencyCode}";
        // OK only at exact balance (under- and over-allocation both
        // keep it disabled; posting re-validates regardless).
        if (_methods.Count > 0)
            _complete.IsEnabled = remaining == 0m;
    }

    private void CompleteSale()
    {
        if (_doc.Lines.Count == 0) { ShowWarn("Invoice.NeedLines"); return; }
        var tenders = BuildTenders();
        try
        {
            PosTenderMath.ValidateSaleTenders(_doc.GrandTotal, tenders, _doc.PartyId is not null, decimals: Decimals);
            var points = PosTenderMath.PointsApplied(tenders);
            if (points > 0)
                PosLoyaltyMath.ValidateRedeem(points, _doc.GrandTotal, _loyaltyBalance, _settings, Decimals);
            foreach (var tender in tenders.Where(t => t.TenderType != PosTenderTypes.Points && t.Amount > 0))
            {
                var method = _methods.FirstOrDefault(m => string.Equals(m.Code, tender.PaymentMethodCode, StringComparison.OrdinalIgnoreCase));
                if (method is { RequiresReference: true } && string.IsNullOrWhiteSpace(tender.CardRef))
                    throw new AppError(ErrorCodes.PosPaymentMethodInvalid,
                        $"Payment method '{method.Code}' requires a reference for this tender.", method.Code);
            }
        }
        catch (AppError ex)
        {
            AppHost.Errors.Report(ex.Code, ex, "PosCheckoutWin.CompleteSale");
            MessageBox.Show(this, ex.Message, T("Common.Error"), MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        if (!AskConfirm("POS.ConfirmSale")) return;

        _complete.IsEnabled = false;
        try
        {
            var posted = PosPosting.CompleteSale(_doc, _sessionId, tenders, CurrentUserId,
                doc => BatchSerialCaptureSvc.CaptureForPosting(doc, this));
            if (posted.Status != InvDocStatus.Posted)
            {
                // Batch/serial capture was cancelled; the draft stands.
                _complete.IsEnabled = true;
                return;
            }
            PostedDoc = posted;
            // W9: a supervisor-approved over-limit discount is
            // audited against the POSTED document (migration 104,
            // pos_discount_overrides). A failed audit write is
            // reported centrally; the sale itself already posted.
            if (_discountApproval is not null)
            {
                try
                {
                    PosDiscountGuard.RecordOverride("POS", posted.DocNo, posted.DocId, _discountApproval);
                }
                catch (Exception auditEx)
                {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, auditEx, "PosCheckoutWin.RecordDiscountOverride");
                }
            }
            ShowInfo("POS.SalePosted");
            var terminal = string.IsNullOrWhiteSpace(_terminalCode)
                ? null : PosTermRepo.FindByCode(_terminalCode);
            if (_settings.AutoPrintReceipt && (terminal?.AutoPrintReceipt ?? true))
            {
                try
                {
                    InvPrn.PrintPosReceipt(posted, tenders, ChangeDue, CurrentCompanyDisplay, _sessionNo, CurrentUserDisplay, _settings, terminal);
                }
                catch (Exception printEx)
                {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, printEx, "PosCheckoutWin.PrintReceipt");
                }
            }
            DialogResult = true;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, $"PosCheckoutWin.CompleteSale | DocNo={_doc.DocNo}");
            MessageBox.Show(this, ex.Message, T("Common.Error"), MessageBoxButton.OK, MessageBoxImage.Error);
            _complete.IsEnabled = true;
        }
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("POS.CheckoutTitle");
        RefreshLocalizedText(Content as DependencyObject);
        _total.Text = T("Invoice.Total") + ": " + Money(_doc.GrandTotal) + " " + _doc.CurrencyCode;
        _customer.Text = string.IsNullOrWhiteSpace(_doc.PartyName) ? T("POS.WalkIn") : $"{_doc.PartyCode} {_doc.PartyName}".Trim();
        _session.Text = _sessionNo ?? T("POS.Sessionless");
        UpdateTenderMath();
    }

    private static void RefreshLocalizedText(DependencyObject? parent)
    {
        if (parent is Button button && button.Tag is string buttonKey)
            button.Content = T(buttonKey);
        if (parent is TextBlock textBlock && textBlock.Tag is string textKey)
            textBlock.Text = T(textKey);
        if (parent == null) return;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            RefreshLocalizedText(VisualTreeHelper.GetChild(parent, i));
    }
}
