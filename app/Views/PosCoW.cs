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
/// POS checkout (Build POS 066): split-tender settlement of one bill.
/// Cash (applied + handed-over, change computed), card, and on-account
/// tenders combine freely; the applied amounts must equal the bill
/// total exactly (PosTenderMath, POS-1004) and on-account requires the
/// named customer PosWin resolved (its credit guard runs inside
/// InvRepo.Post). Posting goes through PosPosting.CompleteSale — the
/// verified InvRepo path with the session context — and a posted sale
/// prints its receipt through InvPrn.PrintPosReceipt.
/// </summary>
public sealed class PosCheckoutWin : BaseWin
{
    protected override string? ScheduleTintName => "Yarrow";
    private readonly InvDoc _doc;
    private readonly Guid? _sessionId;
    private readonly string? _sessionNo;
    private readonly PosDiscountApproval? _discountApproval;
    private readonly string? _receiptPrinterName;
    private readonly TextBlock _docNo = new();
    private readonly TextBlock _date = new();
    private readonly TextBlock _customer = new();
    private readonly TextBlock _session = new();
    private readonly TextBlock _total = new() { FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(20), FontWeight = FontWeights.Bold };
    private readonly StackPanel _methodPanel = new();
    private readonly Dictionary<string, TextBox> _methodAmounts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TextBox> _methodRefs = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<PosPaymentMethod> _methods = new();
    private readonly TextBox _cashTendered = new() { Text = "0" };
    private readonly TextBox _entryAmount = new() { Text = "0", MinWidth = 130, Height = 32 };
    private readonly Dictionary<string, TextBlock> _methodDisplays = new(StringComparer.OrdinalIgnoreCase);
    private readonly TextBox _pointsApplied = new() { Text = "0" };
    private readonly TextBlock _loyaltyInfo = new();
    private PosSettings _settings = new();
    private decimal _loyaltyBalance;
    private string _defaultTender = "Cash";
    private readonly TextBlock _change = new() { FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(16), FontWeight = FontWeights.Bold };
    private readonly TextBlock _remaining = new();
    private readonly Button _complete = new();
    private readonly Button _cancel = new();

    /// <summary>The posted document and its change, for the caller.</summary>
    public InvDoc? PostedDoc { get; private set; }
    public decimal ChangeDue { get; private set; }

    public PosCheckoutWin(InvDoc doc, Guid? sessionId, string? sessionNo, string defaultTender,
        PosDiscountApproval? discountApproval = null, string? receiptPrinterName = null)
    {
        _doc = doc ?? throw new ArgumentNullException(nameof(doc));
        _sessionId = sessionId;
        _sessionNo = sessionNo;
        _discountApproval = discountApproval;
        _receiptPrinterName = string.IsNullOrWhiteSpace(receiptPrinterName) ? null : receiptPrinterName.Trim();
        Width = 620;
        Height = 560;
        MinWidth = 540;
        // Honest content height after the 2026-11-20 compaction below is
        // ~374 DIP (see FIX_POSCHECKOUT_MINIMUM.md); 372 leaves the middle
        // band a few DIP of scroll at the minimum instead of clipping.
        // Must stay <= 684x384 (verify_screenfit.py cap).
        MinHeight = 372;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        _defaultTender = defaultTender;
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

        content.Children.Add(_methodPanel);
        var extras = CreateFormGrid(2);
        AddTenderField(extras, 0, 0, "POS.TenderAmount", _entryAmount);
        AddTenderField(extras, 0, 1, "POS.TenderPoints", _pointsApplied);
        content.Children.Add(extras);
        content.Children.Add(_loyaltyInfo);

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
        _total.Text = T("Invoice.Total") + ": " + CompanyNumberFormat.FormatMoney(_doc.GrandTotal, CultureInfo.CurrentCulture) + " " + _doc.CurrencyCode;
        _pointsApplied.TextChanged += (_, _) => UpdateTenderMath();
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
            _methods.Add(new PosPaymentMethod { Code = "VISA", NameEn = T("POS.Card"), Kind = "Card", SortOrder = 2 });
            _methods.Add(new PosPaymentMethod { Code = PosPaymentMethodMath.CreditCode, NameEn = T("POS.OnAccount"), Kind = "Other", SortOrder = 3 });
        }
        BuildMethodRows();
        ApplyDefaultTender();
        _pointsApplied.IsEnabled = _settings.LoyaltyEnabled && _doc.PartyId is not null;
        var maxRedeem = PosLoyaltyMath.MaxRedeemable(_doc.GrandTotal, _loyaltyBalance, _settings);
        _loyaltyInfo.Text = _settings.LoyaltyEnabled
            ? $"{T("POS.LoyaltyBalance")}: {_loyaltyBalance:N2} · {T("POS.LoyaltyMaxRedeem")}: {maxRedeem:N2} · {T("POS.LoyaltyEarn")}: {PosLoyaltyMath.EarnFor(_doc.GrandTotal, _settings):N2}"
            : string.Empty;
        _complete.IsEnabled = true;
        UpdateTenderMath();
    }

    private void BuildMethodRows()
    {
        _methodPanel.Children.Clear();
        _methodAmounts.Clear();
        _methodRefs.Clear();
        _methodDisplays.Clear();
        foreach (var method in _methods)
        {
            var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var amount = new TextBox { Text = "0", Visibility = Visibility.Collapsed };
            _methodAmounts[method.Code] = amount;
            var display = new TextBlock
            {
                Text = "0.000",
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap
            };
            _methodDisplays[method.Code] = display;
            var button = new Button
            {
                Content = string.IsNullOrWhiteSpace(method.Shortcut)
                    ? method.DisplayNameFor(AppHost.Localization.GetCurrentLanguage())
                    : $"{method.DisplayNameFor(AppHost.Localization.GetCurrentLanguage())} ({method.Shortcut})",
                MinHeight = 38,
                Margin = new Thickness(0, 0, 8, 0)
            };
            button.SetResourceReference(StyleProperty, "VisuButtonStyle");
            button.Click += (_, _) => ApplyEnteredAmount(method);
            Grid.SetColumn(button, 0);
            row.Children.Add(button);
            Grid.SetColumn(display, 1);
            row.Children.Add(display);
            if (method.RequiresReference)
            {
                var reference = new TextBox { Margin = new Thickness(8, 0, 0, 0), ToolTip = T("POS.CardRef") };
                Grid.SetColumn(reference, 2);
                row.Children.Add(reference);
                _methodRefs[method.Code] = reference;
            }
            _methodPanel.Children.Add(row);
        }
    }

    private void ApplyDefaultTender()
    {
        _entryAmount.Text = CompanyNumberFormat.FormatMoney(_doc.GrandTotal, CultureInfo.CurrentCulture);
        _entryAmount.SelectAll();
        _entryAmount.Focus();
    }

    private void ApplyEnteredAmount(PosPaymentMethod method)
    {
        var entered = Parse(_entryAmount);
        if (entered <= 0m)
        {
            _entryAmount.Focus();
            _entryAmount.SelectAll();
            return;
        }

        var alreadyApplied = _methods.Sum(m => Parse(_methodAmounts[m.Code])) + Parse(_pointsApplied);
        var remaining = PosTenderMath.Round(_doc.GrandTotal - alreadyApplied);
        if (remaining <= 0m)
        {
            ShowWarn("POS.TendersBalanced");
            return;
        }
        if (method.TenderType == PosTenderTypes.OnAccount && _doc.PartyId is null)
        {
            ShowWarn("POS.OnAccountNeedsCustomer");
            return;
        }

        var applied = method.TenderType == PosTenderTypes.Cash ? Math.Min(entered, remaining) : entered;
        if (applied > remaining)
        {
            MessageBox.Show(this, T("POS.TenderExceedsRemaining"), T("Common.Warning"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var amountBox = _methodAmounts[method.Code];
        var updated = PosTenderMath.Round(Parse(amountBox) + applied);
        amountBox.Text = CompanyNumberFormat.FormatMoney(updated, CultureInfo.CurrentCulture);
        if (method.TenderType == PosTenderTypes.Cash)
            _cashTendered.Text = CompanyNumberFormat.FormatMoney(Parse(_cashTendered) + entered, CultureInfo.CurrentCulture);
        if (_methodDisplays.TryGetValue(method.Code, out var display))
            display.Text = CompanyNumberFormat.FormatMoney(updated, CultureInfo.CurrentCulture);
        _entryAmount.Text = "0";
        UpdateTenderMath();
        _entryAmount.Focus();
        _entryAmount.SelectAll();
    }

    private void OnMethodShortcutKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        foreach (var method in _methods)
        {
            if (string.IsNullOrWhiteSpace(method.Shortcut)) continue;
            if (!ShortcutMatches(method.Shortcut!, e)) continue;
            e.Handled = true;
            var alreadyApplied = _methods.Sum(m => Parse(_methodAmounts[m.Code])) + Parse(_pointsApplied);
            var remaining = Math.Max(0m, _doc.GrandTotal - alreadyApplied);
            _entryAmount.Text = CompanyNumberFormat.FormatMoney(remaining, CultureInfo.CurrentCulture);
            ApplyEnteredAmount(method);
            return;
        }
    }

    internal static bool ShortcutMatches(string shortcut, System.Windows.Input.KeyEventArgs e)
    {
        var parts = shortcut.Split('+').Select(p => p.Trim()).ToArray();
        var keyPart = parts[^1];
        var needsCtrl = parts.Any(p => string.Equals(p, "Ctrl", StringComparison.OrdinalIgnoreCase));
        var expectedModifiers = needsCtrl
            ? System.Windows.Input.ModifierKeys.Control
            : System.Windows.Input.ModifierKeys.None;
        if (System.Windows.Input.Keyboard.Modifiers != expectedModifiers) return false;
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

    private static decimal Parse(TextBox box)
        => decimal.TryParse(box.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out var value) ? value : 0m;

    private List<PosTender> BuildTenders()
    {
        var tenders = new List<PosTender>();
        var cashTotal = _methods.Where(m => m.TenderType == PosTenderTypes.Cash).Sum(m => Parse(_methodAmounts[m.Code]));
        var firstCash = true;
        foreach (var method in _methods)
        {
            var amount = Parse(_methodAmounts[method.Code]);
            if (amount <= 0) continue;
            var tender = new PosTender
            {
                TenderType = method.TenderType, Amount = amount,
                PaymentMethodCode = method.Code,
                CardRef = _methodRefs.TryGetValue(method.Code, out var reference) ? reference.Text.Trim() : null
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
        var applied = _methods.Sum(m => _methodAmounts.TryGetValue(m.Code, out var box) ? Parse(box) : 0m) + Parse(_pointsApplied);
        var cashApplied = _methods.Where(m => m.TenderType == PosTenderTypes.Cash)
            .Sum(m => _methodAmounts.TryGetValue(m.Code, out var box) ? Parse(box) : 0m);
        var change = Math.Max(0m, Parse(_cashTendered) - cashApplied);
        ChangeDue = change;
        _change.Text = $"{T("POS.Change")}: {change:N2} {_doc.CurrencyCode}";
        foreach (var method in _methods)
        {
            if (!_methodDisplays.TryGetValue(method.Code, out var display)) continue;
            var amount = Parse(_methodAmounts[method.Code]);
            var commission = PosPaymentMethodMath.CommissionFor(method, amount);
            var net = amount - commission;
            display.Text = commission > 0m
                ? $"{CompanyNumberFormat.FormatMoney(amount, CultureInfo.CurrentCulture)}\n{T("POS.Commission")}: {CompanyNumberFormat.FormatMoney(commission, CultureInfo.CurrentCulture)} · {T("POS.NetSettlement")}: {CompanyNumberFormat.FormatMoney(net, CultureInfo.CurrentCulture)}"
                : CompanyNumberFormat.FormatMoney(amount, CultureInfo.CurrentCulture);
        }
        var remaining = _doc.GrandTotal - applied;
        _remaining.Text = remaining == 0m
            ? T("POS.TendersBalanced")
            : $"{T("POS.TendersRemaining")}: {remaining:N2} {_doc.CurrencyCode}";
    }

    private void CompleteSale()
    {
        if (_doc.Lines.Count == 0) { ShowWarn("Invoice.NeedLines"); return; }
        var tenders = BuildTenders();
        try
        {
            PosTenderMath.ValidateSaleTenders(_doc.GrandTotal, tenders, _doc.PartyId is not null);
            var points = PosTenderMath.PointsApplied(tenders);
            if (points > 0)
                PosLoyaltyMath.ValidateRedeem(points, _doc.GrandTotal, _loyaltyBalance, _settings);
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
            // The successful post is the point of no return. Close the
            // checkout first so the POS can clear the completed bill and
            // accept the next customer immediately. Receipt printing is
            // then dispatched on the UI thread using this posted snapshot;
            // the company barcode option decides whether the printer
            // selection dialog is shown or the configured printer is used.
            var silentPrint = UsrPref.Load().IsPosSilentPrintEnabled(CurrentCompanyCode);
            var receiptTenders = tenders.ToArray();
            var receiptChange = ChangeDue;
            var receiptCompany = CurrentCompanyDisplay;
            var receiptSession = _sessionNo;
            var receiptCashier = CurrentUserDisplay;
            var receiptSettings = _settings;
            var receiptPrinter = _receiptPrinterName;

            DialogResult = true;
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher is null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                return;

            dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Normal,
                new Action(() =>
                {
                    try
                    {
                        InvPrn.PrintPosReceipt(
                            posted, receiptTenders, receiptChange, receiptCompany,
                            receiptSession, receiptCashier, receiptSettings,
                            showDialog: !silentPrint, preferredPrinter: receiptPrinter);
                    }
                    catch (Exception printEx)
                    {
                        AppHost.Errors.Report(
                            ErrorCodes.WindowOperationFailed, printEx,
                            $"PosCheckoutWin.PrintReceipt | DocNo={posted.DocNo}");
                    }
                }));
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
        _total.Text = T("Invoice.Total") + ": " + CompanyNumberFormat.FormatMoney(_doc.GrandTotal, CultureInfo.CurrentCulture) + " " + _doc.CurrencyCode;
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
