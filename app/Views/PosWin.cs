using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Globalization;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Data.Common;
using ShouTech.App.Reporting.Invoices;
using ShouTech.App.Services;
using ShouTech.App.Configuration;

using ShouTech.Domain;
namespace ShouTech.App.Views;

/// <summary>Retail cashier workspace. Final invoice posting remains in the existing invoice workflow.</summary>
public sealed class PosWin : BaseWin, IInfoContextProvider
{
    protected override string? ScheduleTintName => "Peach";

    // POS standalone session (Man, 2026-12-01): opened directly
    // from login for a POS-only user, with no MWin shell. Geometry
    // persists under its own key so the standalone till never
    // inherits the ribbon-opened window's 50% child size.
    private readonly bool _standalone;
    // POS is a full-workspace cashier surface, not a resizable child form.
    // Ignore old saved geometry so every launch opens maximized consistently.
    protected override bool PersistGeometry => false;

    // Touch surface: the till's buttons are the interface itself, so
    // the button-minimum pass does not apply (justified exception,
    // docs/BUTTON_MINIMUM_STUDY.md).
    protected override bool ButtonMinimumExempt => true;

    // Direct entry (standalone) confines the session to this till:
    // BaseWin swallows the shell-escape shortcuts/context items.
    protected override bool ShellShortcutsConfined => _standalone;

    // F6 Total (video till pattern) is handled in this window's
    // PreviewKeyDown (it must win over configured payment
    // shortcuts) and RegionCycleKeyEnabled is off below, so the
    // BaseWin F6 handler never double-fires Checkout.
    private static readonly Brush Ink = ShouTech.App.Services.VisuId.ResolveBrushResource("PosInkBrush", "#172B3A");
    private static readonly Brush Muted = ShouTech.App.Services.VisuId.ResolveBrushResource("PosMutedBrush", "#687985");
    private static readonly Brush Teal = ShouTech.App.Services.VisuId.ResolveBrushResource("PosTealBrush", "#087F8C");
    private static readonly Brush Canvas = ShouTech.App.Services.VisuId.ResolveBrushResource("PosCanvasBrush", "#F3F6F8");
    private static readonly Brush PosBorderBrush = ShouTech.App.Services.VisuId.ResolveBrushResource("PosBorderBrush", "#DCE5EA");
    private readonly TextBox _scan = new()
    {
        MinWidth = 180,
        FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(20),
        Height = 48,
        Padding = new Thickness(2, 0, 2, 0),
        VerticalContentAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.NoWrap,
        AcceptsReturn = false,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden
    };
    private readonly ObservableCollection<PosLine> _cart = new();
    private readonly DataGrid _grid = new() { AutoGenerateColumns = false, CanUserAddRows = false, HeadersVisibility = DataGridHeadersVisibility.All, SelectionMode = DataGridSelectionMode.Single, SelectionUnit = DataGridSelectionUnit.FullRow };
    private readonly TextBlock _subtotal = new() { FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(16), Foreground = Ink };
    private readonly TextBlock _tax = new() { FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(16), Foreground = Ink };
    private readonly TextBlock _total = new() { FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(30), FontWeight = FontWeights.Bold, Foreground = ShouTech.App.Services.VisuId.ResolveBrushResource("TextOnDarkBrush", "#FFFFFF") };
    private readonly TextBlock _count = new() { FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(13), Foreground = Muted };
    private readonly TextBlock _totalWords = new() { FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(12), Foreground = ShouTech.App.Services.VisuId.ResolveBrushResource("PosTotalLabelBrush", "#B9D4DC"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock _status = new() { FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(13), TextWrapping = TextWrapping.Wrap, Foreground = Muted };
    private readonly System.Collections.Generic.Dictionary<string, Button> _paymentButtons = new(StringComparer.OrdinalIgnoreCase);
    private string _selectedPaymentMethod = "CASH";
    private readonly Grid _payGrid = new();
    private readonly StackPanel _actionsPanel = new();
    private readonly List<ShouTech.Domain.Entities.PosPaymentMethod> _paymentMethods = new();
    private readonly List<ShouTech.Domain.Entities.PosTerminalTask> _terminalTasks = new();
    private ShouTech.Domain.Entities.PosTerminalTouch _touch = new();
    // Build POS 066: the open session this till sells against, the
    // terminal it runs on, the attached customer (walk-in when null),
    // the bill discount, and the touch product strip.
    private ShouTech.Domain.Entities.PosSession? _session;
    private string _terminal = "T1";
    private readonly string? _definedTerminalCode;
    private int? _activeWarehouseId;
    private string? _productSearchTerm;
    private long? _partyId;
    private string _partyCode = string.Empty;
    private string _partyName = string.Empty;
    private readonly TextBlock _sessionLabel = new() { FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(12), FontWeight = FontWeights.Bold, Foreground = Muted };
    private readonly TextBox _customerCode = new() { MinWidth = 110, Height = 34 };
    private readonly TextBlock _customerName = new() { FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(12), Foreground = Muted, TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _billDiscount = new() { Text = "0", Width = 90, Height = 32 };
    private readonly WrapPanel _productStrip = new() { Orientation = Orientation.Horizontal };
    private readonly Border _productCard = new() { Background = ShouTech.App.Services.VisuId.ResolveBrushResource("SurfaceBrush", "#FFFFFF"), BorderBrush = PosBorderBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(10), Margin = new Thickness(0, 0, 0, 14), Visibility = Visibility.Collapsed, MaxHeight = 190 };
    private char? _shortcutCommand;
    private string _shortcutDigits = string.Empty;
    private readonly TextBlock _shortcutHint = new() { FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(12), Foreground = Muted };
    private readonly Button _closeButton = new();
    private readonly TextBlock _statusUser = new() { FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(12), Foreground = Muted };
    private readonly TextBlock _statusCompany = new() { FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(12), Foreground = Muted };
    private readonly TextBlock _statusDatabase = new() { FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(12), Foreground = Muted };
    private readonly TextBlock _statusClock = new() { FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(12), Foreground = Muted };
    private readonly DispatcherTimer _clockTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Dictionary<DataGridColumn, string> _columnOriginalHeaders = new();
    // Cart draft recovery + sale idempotency (migration 159): one
    // checkout-attempt key per cart, persisted with the cart draft
    // on every change and restored on reopen, so a crash mid-sale
    // neither loses the cart nor can post it twice. _draftReady
    // stays false until session init + restore have run, so the
    // build/restore passes never overwrite the saved draft.
    private string _cartKey = PosPosting.NewIdempotencyKey();
    private bool _draftReady;
    private bool _draftSaveFailed;
    private bool _draftPersisted;
    // POS layout (2026-12-17) surface state.
    private readonly TextBlock _companyPos = new();
    private readonly TextBlock _invoiceNo = new();
    private readonly TextBlock _totalQty = new();
    private readonly TextBlock _lineDiscountTotal = new();
    private readonly TextBlock _linesTotal = new();
    private readonly TextBlock _customerPrompt = new();
    private readonly TextBlock _currencyRate = new();
    private readonly TextBlock _repLabel = new();
    private readonly TextBox _tenderBox = new();
    private readonly TextBlock _changePreview = new();
    private Button _totalButton = new();
    private TextBox? _keypadTarget;
    private string _salesRepName = string.Empty;
    private readonly TextBlock _customerMeta = new() { FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(12), FontWeight = FontWeights.Bold, Foreground = Teal, TextWrapping = TextWrapping.Wrap };
    private ShouTech.Domain.Entities.PosSettings _settings = new();
    private decimal _pointsBalance;
    private decimal _customerBalance;
    private bool _protectionEnabled = true;
    private int _protectionAutoLockMinutes;
    private bool _protectionRaised;
    // Monotonic idle tracking: changing the device clock
    // can neither trigger nor defeat the protection screen.
    private long _lastActivityMs = AppClock.MonotonicMs;
    private Button? _protectionButton;
    private Grid? _customerRow;
    private DockPanel? _discountRow;
    private Button? _chooseRepButton;
    private List<string> _assignedItems = new();
    private long? _lastPostedDocId;
    private PosCdW? _customerDisplay;
    private Dictionary<string, string>? _taxNames;

    // F6 is the till Total key (owner screenshot), not region
    // cycling; BaseWin leaves the key to this window.
    protected override bool RegionCycleKeyEnabled => false;

    // Man 2026-12-30: POS has its own operator shortcuts
    // (+ price, * quantity, / unit); the left-hand program
    // action map does not apply at the till.
    protected override bool WindowActionShortcutsEnabled => false;

    // Declared Enter-contract exception (Man 2026-12-30): at
    // the till Enter adds the scanned item / confirms a
    // +price, *quantity, /unit operator command; it never
    // advances a form field.
    protected override bool EnterContractEnabled => false;


    public PosWin(bool standalone = false, string? terminalCode = null)
    {
        _standalone = standalone;
        _definedTerminalCode = string.IsNullOrWhiteSpace(terminalCode) ? null : terminalCode.Trim();
        if (_definedTerminalCode is not null) _terminal = _definedTerminalCode;
        Title = "ShouTech | " + Local("Subtitle", "Point of Sale");
        Width = 1360; Height = 820; MinWidth = 660; MinHeight = 360;
        Background = Canvas;
        WindowState = WindowState.Maximized;
        if (_standalone)
        {
            // The till IS the session window: always use the full
            // work area, with no owner and no shell behind it.
            Owner = null;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Closing += OnStandaloneClosing;
            Closed += OnStandaloneClosed;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        BuildUi();
        PreviewKeyDown += HandleHotkeys;
        Loaded += async (_, _) =>
        {
            RefreshContextStatus();
            await InitSessionAsync();
            RestoreCartDraft();
            _draftReady = true;
            _scan.Focus();
        };
        PreviewKeyDown += (_, _) => _lastActivityMs = AppClock.MonotonicMs;
        PreviewMouseDown += (_, _) => _lastActivityMs = AppClock.MonotonicMs;
        _clockTimer.Tick += (_, _) =>
        {
            _statusClock.Text = AppClock.LocalNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture);
            if (_protectionEnabled && _protectionAutoLockMinutes > 0 && !_protectionRaised
                && AppClock.MonotonicMs - _lastActivityMs >= _protectionAutoLockMinutes * 60_000L)
                ProtectionScreenCmd();
        };
        _clockTimer.Start();
        Closed += (_, _) => _clockTimer.Stop();
        Closed += (_, _) => _customerDisplay?.Close();
    }

    private bool _standaloneLogout;

    private void OnStandaloneClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_cart.Count > 0 &&
            !DlgSvc.Confirm(this, Local("StandaloneCloseConfirm", "There is an unfinished sale. Close the POS and return to login?"), Title))
        {
            e.Cancel = true;
            return;
        }
        _standaloneLogout = true;
        // Keep the process alive across the close so the login
        // window can take over as the main window (cashier switch
        // without restarting the program).
        System.Windows.Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
    }

    private async void OnStandaloneClosed(object? sender, EventArgs e)
    {
        if (!_standaloneLogout) return;
        try
        {
            await AppHost.Auth.LogoutAsync();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosWin.OnStandaloneClosed.Logout");
        }
        var login = new LogWin();
        System.Windows.Application.Current.MainWindow = login;
        System.Windows.Application.Current.ShutdownMode = ShutdownMode.OnMainWindowClose;
        login.Show();
        login.Activate();
    }

    private void HandleHotkeys(object sender, KeyEventArgs e)
    {
        // Once a command prefix is entered, capture the following number until Enter.
        if (_shortcutCommand.HasValue)
        {
            if (e.Key == Key.Enter)
            {
                ApplyShortcutCommand(); e.Handled = true; return;
            }
            if (e.Key == Key.Escape)
            {
                _shortcutCommand = null; _shortcutDigits = string.Empty;
                _shortcutHint.Text = string.Empty; e.Handled = true; return;
            }
            if (e.Key == Key.Back)
            {
                if (_shortcutDigits.Length > 0) _shortcutDigits = _shortcutDigits[..^1];
                UpdateShortcutHint(); e.Handled = true; return;
            }
            // Man 2026-12-30: "//number" selects the unit; the
            // second slash is part of the command, not a digit.
            // "/number" stays as an alias.
            if (_shortcutCommand == '/' && _shortcutDigits.Length == 0
                && (e.Key == Key.Oem2 || e.Key == Key.Divide))
            { UpdateShortcutHint(); e.Handled = true; return; }
            var digit = KeyToDigit(e.Key);
            if (digit.HasValue) { _shortcutDigits += digit.Value; UpdateShortcutHint(); e.Handled = true; return; }
            if (e.Key is Key.OemPeriod or Key.Decimal or Key.OemComma)
            {
                if (!_shortcutDigits.Contains('.')) _shortcutDigits += '.';
                UpdateShortcutHint(); e.Handled = true; return;
            }
            // While an operator command is being typed, every other
            // key is swallowed: it must not fall through to another
            // shortcut or into the scan box mid-command.
            e.Handled = true;
            return;
        }

        // F6 is the Total key: it wins over a configured payment
        // shortcut on F6 (the seeded Cash F6 predates the Total
        // key; reassign it in payment methods if wanted).
        if (e.Key == Key.F6 && Keyboard.Modifiers == ModifierKeys.None)
        { Checkout(); e.Handled = true; return; }

        // Configured shortcuts (L6 tasks, L7 payment methods) win
        // over the built-in keys, except the reserved F1/F2/F9/F12
        // handled by BaseWin and below.
        foreach (var task in _terminalTasks.Where(t => t.IsVisible && !string.IsNullOrWhiteSpace(t.Shortcut)))
        {
            if (!PosCheckoutWin.ShortcutMatches(task.Shortcut!, e)) continue;
            e.Handled = true;
            RunTask(task.OperationKey);
            return;
        }
        foreach (var method in _paymentMethods.Where(m => !string.IsNullOrWhiteSpace(m.Shortcut)))
        {
            if (!PosCheckoutWin.ShortcutMatches(method.Shortcut!, e)) continue;
            e.Handled = true;
            SelectPaymentMethod(method);
            return;
        }

        // While the cashier is typing in a text field, the editing
        // keys belong to the text: Delete removes a character (not
        // the cart line) and Esc clears the typed text first (not
        // the whole sale). With the field empty both keep their
        // till meaning below. Likewise '/' '+' '*' typed after
        // text are characters — notably the '*' of a quantity
        // prefix ("3*barcode", see TaxSvc.TryParseQuantityPrefix),
        // which must reach the scan box instead of starting the
        // set-quantity command for the selected line.
        var editingText = Keyboard.FocusedElement is TextBox { Text.Length: > 0 } typedBox ? typedBox : null;
        if (editingText is not null)
        {
            if (e.Key == Key.Escape)
            {
                editingText.Clear(); e.Handled = true; return;
            }
            if (e.Key is Key.Delete or Key.Oem2 or Key.Divide or Key.Multiply or Key.Add or Key.OemPlus
                || (e.Key == Key.D8 && Keyboard.Modifiers == ModifierKeys.Shift)
                || (e.Key == Key.OemPlus && Keyboard.Modifiers == ModifierKeys.Shift))
                return;
        }

        // Operator commands (Man 2026-12-30): "+number" sets the
        // current line's sale price, "*number" its quantity,
        // "/number" selects its unit by number ("/" then Enter
        // alone opens the unit list). Main keyboard and numeric
        // pad alike; plain "=" counts as "+" because the till
        // operator key must not need Shift, and the scan box is
        // empty here so no typed text is stolen.
        if ((e.Key == Key.Oem2 || e.Key == Key.Divide) &&
            Keyboard.Modifiers == ModifierKeys.None &&
            _grid.SelectedItem is PosLine)
        {
            StartShortcutCommand('/'); e.Handled = true; return;
        }
        if ((e.Key == Key.Multiply || (e.Key == Key.D8 && Keyboard.Modifiers == ModifierKeys.Shift)) && _grid.SelectedItem is PosLine)
        {
            EditQtyCmd(); e.Handled = true; return;
        }
        if ((e.Key == Key.Add || e.Key == Key.OemPlus) && _grid.SelectedItem is PosLine)
        {
            EditPriceCmd(); e.Handled = true; return;
        }

        if (e.Key == Key.F2) { _scan.Focus(); _scan.SelectAll(); e.Handled = true; }
        else if (e.Key == Key.Delete && _grid.SelectedItem is PosLine)
        { CancelItemCmd(); e.Handled = true; }
        else if (e.Key == Key.Escape && _cart.Count > 0)
        { ClearSale(); e.Handled = true; }
        else if (e.Key == Key.F12) { Checkout(); e.Handled = true; }
        else if (e.Key == Key.Add && Keyboard.Modifiers == ModifierKeys.Control) { ChangeSelectedQty(1); e.Handled = true; }
        else if (e.Key == Key.Subtract && Keyboard.Modifiers == ModifierKeys.Control) { ChangeSelectedQty(-1); e.Handled = true; }
    }

    // POS layout (owner screenshot reference, 2026-12-17): the
    // till follows the classic two-command-column structure —
    // header (company-POS + invoice number), item table with
    // the two-column command panel at the reading start (right in
    // Arabic, mirrored in LTR by the whole-window FlowDirection),
    // and a fixed bottom zone (command stack, customer/payment,
    // numeric keypad, totals) that never scrolls away. Identity is
    // ShouTech's own: central Win11 Fluent/Mica styles and the
    // blue-gray slate POS brushes, no benchmark branding/colours.
    private readonly List<Action> _localizedActions = new();

    private TextBlock Lbl(string key, string fallback, double size = 13,
        bool bold = false, Brush? brush = null)
    {
        var block = new TextBlock
        {
            Text = Local(key, fallback),
            FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(size),
            FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
            Foreground = brush ?? Ink,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        _localizedActions.Add(() => block.Text = Local(key, fallback));
        return block;
    }

    private Button CmdButton(string key, string fallback, Action handler,
        bool sensitive = false, double height = 44)
    {
        var button = MakeButton(Local(key, fallback),
            sensitive
                ? ShouTech.App.Services.VisuId.ResolveBrushResource("PosClearBackgroundBrush", "#FFF0F0")
                : ShouTech.App.Services.VisuId.ResolveBrushResource("PosButtonBackgroundBrush", "#F4F7F8"),
            sensitive
                ? ShouTech.App.Services.VisuId.ResolveBrushResource("PosClearForegroundBrush", "#A33232")
                : Ink,
            double.NaN, height);
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(13);
        button.Padding = new Thickness(6, 4, 6, 4);
        button.Click += (_, _) => handler();
        _localizedActions.Add(() => button.Content = Local(key, fallback));
        return button;
    }

    private void BuildUi()
    {
        var root = new Grid { Margin = new Thickness(12) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // header
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // product strip
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // table + side commands
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // bottom zone (totals always visible)
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // task rail + status
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // status bar

        // ---- Header: brand, company-POS, invoice number, session;
        // second row is the barcode-first scan entry.
        var header = new Border { Background = Ink, BorderBrush = Ink, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 0, 10) };
        var headerLayout = new StackPanel();
        var headerGrid = new Grid();
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var brand = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        brand.Children.Add(new TextBlock { Text = "SHOUTECH", FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(18), FontWeight = FontWeights.ExtraBold, Foreground = ShouTech.App.Services.VisuId.ResolveBrushResource("TextOnDarkBrush", "#FFFFFF") });
        brand.Children.Add(new TextBlock { Text = "POINT OF SALE", FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(10), FontWeight = FontWeights.Bold, Foreground = Teal, Margin = new Thickness(1, 1, 0, 0) });
        Grid.SetColumn(brand, 0); headerGrid.Children.Add(brand);

        _companyPos.FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(20);
        _companyPos.FontWeight = FontWeights.Bold;
        _companyPos.Foreground = ShouTech.App.Services.VisuId.ResolveBrushResource("TextOnDarkBrush", "#FFFFFF");
        _companyPos.HorizontalAlignment = HorizontalAlignment.Center;
        _companyPos.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_companyPos, 1); headerGrid.Children.Add(_companyPos);

        var invoiceBox = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        FlowAlign.End(invoiceBox);
        var invoiceRow = new StackPanel { Orientation = Orientation.Horizontal };
        invoiceRow.Children.Add(Lbl("InvoiceNo", "Invoice no", 13, bold: true, brush: ShouTech.App.Services.VisuId.ResolveBrushResource("PosTotalLabelBrush", "#B9D4DC")));
        _invoiceNo.FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(18);
        _invoiceNo.FontWeight = FontWeights.Bold;
        _invoiceNo.Foreground = ShouTech.App.Services.VisuId.ResolveBrushResource("TextOnDarkBrush", "#FFFFFF");
        _invoiceNo.Margin = new Thickness(8, 0, 0, 0);
        invoiceRow.Children.Add(_invoiceNo);
        invoiceBox.Children.Add(invoiceRow);
        FlowAlign.End(_sessionLabel);
        _sessionLabel.Foreground = ShouTech.App.Services.VisuId.ResolveBrushResource("PosTotalLabelBrush", "#B9D4DC");
        invoiceBox.Children.Add(_sessionLabel);
        Grid.SetColumn(invoiceBox, 2); headerGrid.Children.Add(invoiceBox);
        headerLayout.Children.Add(headerGrid);

        _scan.ToolTip = Local("ScanTip", "Scan barcode or enter item code or name, then press Enter (F2 to focus). Tip: 3*code adds 3 at once");
        _scan.KeyDown += (_, e) => { if (e.Key == Key.Enter) { AddScannedItem(); e.Handled = true; } };
        TrackKeypadTarget(_scan);
        var scanPanel = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        scanPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        scanPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        scanPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        scanPanel.Children.Add(_scan);
        var add = MakeButton("Add item", Teal, ShouTech.App.Services.VisuId.ResolveBrushResource("TextOnDarkBrush", "#FFFFFF"), 112, 48);
        add.Margin = new Thickness(8, 0, 0, 0); add.Click += (_, _) => AddScannedItem(); Grid.SetColumn(add, 1); scanPanel.Children.Add(add);
        var ready = new StackPanel { Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var readyLabel = new TextBlock { Text = "READY TO SCAN", FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(11), FontWeight = FontWeights.Bold, Foreground = Teal };
        FlowAlign.End(readyLabel);
        ready.Children.Add(readyLabel);
        ready.Children.Add(new TextBlock { Text = "F2 Scan   ·   3*code = qty 3   ·   F6 Total   ·   F12 Checkout", FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(12), Foreground = ShouTech.App.Services.VisuId.ResolveBrushResource("PosTotalLabelBrush", "#B9D4DC"), Margin = new Thickness(0, 4, 0, 0) });
        Grid.SetColumn(ready, 2); scanPanel.Children.Add(ready);
        headerLayout.Children.Add(scanPanel);
        header.Child = headerLayout; Grid.SetRow(header, 0); root.Children.Add(header);

        // Touch product strip: product buttons built from the
        // items' own data; shown for browsing, name-search
        // results and the service screen, hidden while scanning.
        _productCard.Child = new ScrollViewer { Content = _productStrip, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetRow(_productCard, 1); root.Children.Add(_productCard);

        // ---- Body: two-column command panel + item table.
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(304) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var sideCard = new Border { Background = ShouTech.App.Services.VisuId.ResolveBrushResource("SurfaceBrush", "#FFFFFF"), BorderBrush = PosBorderBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(8), Margin = new Thickness(0, 0, 10, 0) };
        var sidePanel = new StackPanel();
        (string GroupKey, string GroupFallback,
            (string Key, string Fallback, Action Handler, bool Sensitive)[] Commands)[] sideGroups =
        {
            ("CmdGroupSale", "Sale", new[]
            {
                ("CmdInvoiceDiscount", "Invoice discount", (Action)InvoiceDiscountCmd, false),
                ("CmdEditQty", "Edit quantity", (Action)EditQtyCmd, false),
                ("CmdPriceCheck", "Price check", (Action)PriceCheckCmd, false),
                ("CmdAdvancedSearch", "Advanced item search", (Action)AdvancedSearchCmd, false),
                ("CmdServiceScreen", "Service screen", (Action)ServiceScreenCmd, false),
                ("CmdSalesReturn", "Sales return", (Action)OpenReturn, false),
                ("CmdCancelInvoice", "Cancel invoice", (Action)CancelInvoiceCmd, true),
                ("CmdCloseCashbox", "Close cashbox", (Action)CloseCashboxCmd, true),
            }),
            ("CmdGroupCustomer", "Customer & user", new[]
            {
                ("CmdAddCustomer", "Add customer", (Action)AddCustomerCmd, false),
                ("CmdPrintPrevious", "Print previous invoice", (Action)PrintPreviousCmd, false),
                ("CmdInfoWindow", "Information window", (Action)InfoWindowCmd, false),
                ("CmdSwitchUser", "Switch user", (Action)SwitchUserCmd, false),
            }),
            ("CmdGroupTools", "Tools", new[]
            {
                ("CmdOpenDrawer", "Open drawer", (Action)OpenDrawerCmd, true),
                ("CmdPrintBarcode", "Print barcode", (Action)PrintBarcodeCmd, false),
                ("CmdItemMovement", "Item movement", (Action)ItemMovementCmd, false),
                ("CmdItemCard", "Item card", (Action)ItemCardCmd, false),
                ("CmdClassCard", "Class card", (Action)ClassCardCmd, false),
                ("CmdProtectionScreen", "Protection screen", (Action)ProtectionScreenCmd, true),
            }),
        };
        foreach (var (groupKey, groupFallback, commands) in sideGroups)
        {
            var groupLabel = Lbl(groupKey, groupFallback, 11, bold: true, brush: Teal);
            groupLabel.Margin = new Thickness(2, sidePanel.Children.Count == 0 ? 0 : 10, 0, 6);
            sidePanel.Children.Add(groupLabel);
            var groupGrid = new Grid();
            groupGrid.ColumnDefinitions.Add(new ColumnDefinition());
            groupGrid.ColumnDefinitions.Add(new ColumnDefinition());
            for (var i = 0; i < commands.Length; i++)
            {
                var (key, fallback, handler, sensitive) = commands[i];
                while (groupGrid.RowDefinitions.Count <= i / 2)
                    groupGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var button = CmdButton(key, fallback, handler, sensitive);
                if (key == "CmdProtectionScreen") _protectionButton = button;
                button.Margin = new Thickness(i % 2 == 0 ? 0 : 3, i < 2 ? 0 : 6, i % 2 == 0 ? 3 : 0, 0);
                Grid.SetColumn(button, i % 2); Grid.SetRow(button, i / 2);
                groupGrid.Children.Add(button);
            }
            sidePanel.Children.Add(groupGrid);
        }
        sideCard.Child = new ScrollViewer { Content = sidePanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetColumn(sideCard, 0); body.Children.Add(sideCard);

        var cartCard = new Border { Background = ShouTech.App.Services.VisuId.ResolveBrushResource("SurfaceBrush", "#FFFFFF"), BorderBrush = PosBorderBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(12) };
        var cartLayout = new Grid();
        cartLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        cartLayout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var cartHeader = new Grid { Margin = new Thickness(2, 0, 2, 8) };
        cartHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cartHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var cartTitle = new StackPanel { Orientation = Orientation.Horizontal };
        cartTitle.Children.Add(new TextBlock { Text = "Current sale", FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(18), FontWeight = FontWeights.Bold, Foreground = Ink });
        _count.Margin = new Thickness(12, 0, 0, 0);
        _count.VerticalAlignment = VerticalAlignment.Center;
        cartTitle.Children.Add(_count);
        Grid.SetColumn(cartTitle, 0); cartHeader.Children.Add(cartTitle);
        cartHeader.Children.Add(_shortcutHint);
        Grid.SetColumn(_shortcutHint, 1);
        Grid.SetRow(cartHeader, 0); cartLayout.Children.Add(cartHeader);

        _grid.ItemsSource = _cart;
        _grid.CanUserReorderColumns = false;
        _grid.SetResourceReference(StyleProperty, "VisuDataGridStyle");
        GridEngine.ApplyStandard(_grid);
        _grid.SetResourceReference(DataGrid.ColumnHeaderStyleProperty, "VisuDataGridHeaderStyle");
        _grid.SetResourceReference(DataGrid.RowStyleProperty, "VisuDataGridRowStyle");
        _grid.SetResourceReference(DataGrid.CellStyleProperty, "VisuDataGridCellStyle");
        var numericStyle = TryFindResource("VisuDataGridNumericCellStyle") as Style ?? F2Ui.CenterAlignStyle;
        // Screenshot column structure: # / item code / item
        // / qty / unit / unit price / total, with the line discount
        // and tax the posting engine needs kept visible between
        // price and total. Stock lives in price check / info.
        _grid.Columns.Add(new DataGridTextColumn { Header = "#", Binding = new System.Windows.Data.Binding(nameof(PosLine.LineNo)), IsReadOnly = true, Width = 40, ElementStyle = numericStyle });
        _grid.Columns.Add(new DataGridTextColumn { Header = "CODE", Binding = new System.Windows.Data.Binding(nameof(PosLine.Code)), IsReadOnly = true, Width = 110 });
        _grid.Columns.Add(new DataGridTextColumn { Header = "PRODUCT", Binding = new System.Windows.Data.Binding(nameof(PosLine.Name)), IsReadOnly = true, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        // Manual quantity edits are the sensitive override; scanning
        // still increments. Without POS.QUANTITY.OVERRIDE the column
        // is read-only.
        _grid.Columns.Add(new DataGridTextColumn { Header = "QTY", Binding = new System.Windows.Data.Binding(nameof(PosLine.Qty)) { UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged, StringFormat = "N3" }, IsReadOnly = !AppHost.Permissions.Has(PermCat.Pos.QuantityOverride), Width = 76, ElementStyle = numericStyle });
        _grid.Columns.Add(new DataGridTextColumn { Header = "UNIT", Binding = new System.Windows.Data.Binding(nameof(PosLine.Unit)), IsReadOnly = true, Width = 72 });
        _grid.Columns.Add(new DataGridTextColumn { Header = "PRICE", Binding = new System.Windows.Data.Binding(nameof(PosLine.Price)) { StringFormat = "N2" }, IsReadOnly = true, Width = 90, ElementStyle = numericStyle });
        _grid.Columns.Add(new DataGridTextColumn { Header = "DISC %", Binding = new System.Windows.Data.Binding(nameof(PosLine.DiscountPct)) { UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged, StringFormat = "N2" }, Width = 70, ElementStyle = numericStyle });
        _grid.Columns.Add(new DataGridTextColumn { Header = "TAX", Binding = new System.Windows.Data.Binding(nameof(PosLine.TaxAmount)) { StringFormat = "N2" }, IsReadOnly = true, Width = 80, ElementStyle = numericStyle });
        _grid.Columns.Add(new DataGridTextColumn { Header = "LINE TOTAL", Binding = new System.Windows.Data.Binding(nameof(PosLine.Total)) { StringFormat = "N2" }, IsReadOnly = true, Width = 104, ElementStyle = numericStyle });
        _grid.CellEditEnding += (_, e) => Dispatcher.BeginInvoke(new Action(() =>
        {
            if (e.Row.Item is PosLine edited)
            {
                if (e.Column.DisplayIndex == 6)
                    edited.ManualDiscountPct = edited.DiscountPct;
                if (e.Column.DisplayIndex is 3 or 6)
                    ApplyResolvedPricing(edited);
            }
            ClampDiscountValues();
            UpdateTotals();
        }));
        _grid.CurrentCellChanged += (_, _) => UpdateTotals();
        _grid.SelectionChanged += (_, _) => PublishInfoSelection();
        Grid.SetRow(_grid, 1); cartLayout.Children.Add(_grid);
        cartCard.Child = cartLayout; Grid.SetColumn(cartCard, 1); body.Children.Add(cartCard);
        Grid.SetRow(body, 2); root.Children.Add(body);

        // ---- Bottom zone: command stack | customer+payment |
        // keypad | totals. Fixed height row: totals and the Total
        // key stay visible at any window height (the table shrinks).
        var bottom = new Border { Background = ShouTech.App.Services.VisuId.ResolveBrushResource("SurfaceBrush", "#FFFFFF"), BorderBrush = PosBorderBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(10), Margin = new Thickness(0, 10, 0, 0) };
        var bottomGrid = new Grid();
        bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(186) });
        bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 270 });
        bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(252) });
        bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(296) });

        var bottomCommands = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
        (string Key, string Fallback, Action Handler, bool Sensitive)[] stackCommands =
        {
            ("CmdChooseCustomer", "Choose customer", ChooseCustomerCmd, false),
            ("CmdChooseRep", "Choose rep", ChooseRepCmd, false),
            ("CmdSwitchItem", "Switch item", SwitchItemCmd, false),
            ("CmdGiftInvoice", "Print gift invoice", GiftInvoiceCmd, false),
            ("CmdCancelItem", "Cancel item", CancelItemCmd, true),
        };
        foreach (var (key, fallback, handler, sensitive) in stackCommands)
        {
            var button = CmdButton(key, fallback, handler, sensitive, height: 40);
            if (key == "CmdChooseRep") _chooseRepButton = button;
            button.Margin = new Thickness(0, 0, 0, 6);
            bottomCommands.Children.Add(button);
        }
        Grid.SetColumn(bottomCommands, 0); bottomGrid.Children.Add(bottomCommands);

        // Customer prompt + currency/rate + payment methods +
        // tendered amount + Total (F6).
        var payCluster = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
        _customerPrompt.FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(14);
        _customerPrompt.FontWeight = FontWeights.Bold;
        _customerPrompt.Foreground = Teal;
        payCluster.Children.Add(_customerPrompt);
        var customerRow = _customerRow = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        customerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        customerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _customerCode.ToolTip = Local("CustomerCodeTip", "Customer code (blank = walk-in)");
        _customerCode.LostFocus += (_, _) => { ResolveCustomer(); PublishInfoSelection(); };
        TrackKeypadTarget(_customerCode);
        customerRow.Children.Add(_customerCode);
        _customerName.Margin = new Thickness(8, 0, 0, 0);
        _customerName.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_customerName, 1); customerRow.Children.Add(_customerName);
        payCluster.Children.Add(customerRow);
        _customerMeta.Margin = new Thickness(0, 2, 0, 0);
        payCluster.Children.Add(_customerMeta);
        WireCustomerLookup();
        var metaRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 6) };
        _currencyRate.FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(13);
        _currencyRate.FontWeight = FontWeights.Bold;
        _currencyRate.Foreground = Ink;
        metaRow.Children.Add(_currencyRate);
        _repLabel.FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(12);
        _repLabel.Foreground = Muted;
        _repLabel.Margin = new Thickness(14, 0, 0, 0);
        metaRow.Children.Add(_repLabel);
        payCluster.Children.Add(metaRow);
        _payGrid.ColumnDefinitions.Add(new ColumnDefinition()); _payGrid.ColumnDefinitions.Add(new ColumnDefinition());
        payCluster.Children.Add(_payGrid);
        BuildPaymentButtons(FallbackPaymentMethods());
        var tenderRow = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        tenderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        tenderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        tenderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tenderRow.Children.Add(Lbl("Tendered", "Tendered", 13, bold: true, brush: Muted));
        _tenderBox.Text = "0";
        _tenderBox.Height = 38;
        _tenderBox.FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(16);
        _tenderBox.Margin = new Thickness(8, 0, 0, 0);
        _tenderBox.TextChanged += (_, _) => UpdateTenderPreview();
        TrackKeypadTarget(_tenderBox);
        Grid.SetColumn(_tenderBox, 1); tenderRow.Children.Add(_tenderBox);
        _changePreview.FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(14);
        _changePreview.FontWeight = FontWeights.Bold;
        _changePreview.Foreground = Teal;
        _changePreview.Margin = new Thickness(10, 0, 0, 0);
        _changePreview.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_changePreview, 2); tenderRow.Children.Add(_changePreview);
        payCluster.Children.Add(tenderRow);
        _totalButton = MakeButton(Local("TotalF6", "Total  F6"), Teal,
            ShouTech.App.Services.VisuId.ResolveBrushResource("TextOnDarkBrush", "#FFFFFF"), double.NaN, 48);
        _totalButton.HorizontalAlignment = HorizontalAlignment.Stretch;
        _totalButton.FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(17);
        _totalButton.FontWeight = FontWeights.Bold;
        _totalButton.Margin = new Thickness(0, 8, 0, 0);
        _totalButton.ToolTip = Local("ReviewCheckout", "F12 — review the selected payment method and complete this POS sale.");
        _totalButton.Click += (_, _) => Checkout();
        _localizedActions.Add(() => _totalButton.Content = Local("TotalF6", "Total  F6"));
        payCluster.Children.Add(_totalButton);
        Grid.SetColumn(payCluster, 1); bottomGrid.Children.Add(payCluster);

        // Numeric keypad: 7-9/C, 4-6/CA, 1-3/ENT, 0/00/./ENT.
        // Keys write into the last focused entry (scan, customer,
        // invoice discount, tendered); ENT acts on that entry.
        var keypad = new Grid { Margin = new Thickness(0, 0, 10, 0) };
        for (var c = 0; c < 4; c++) keypad.ColumnDefinitions.Add(new ColumnDefinition());
        for (var r = 0; r < 4; r++) keypad.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        string[,] keys = { { "7", "8", "9", "C" }, { "4", "5", "6", "CA" }, { "1", "2", "3", "ENT" }, { "0", "00", ".", "" } };
        for (var r = 0; r < 4; r++)
            for (var c = 0; c < 4; c++)
            {
                var key = keys[r, c];
                if (key.Length == 0) continue;
                var isEnt = key == "ENT";
                var isClear = key is "C" or "CA";
                var button = MakeButton(key,
                    isEnt ? Teal
                        : isClear ? ShouTech.App.Services.VisuId.ResolveBrushResource("PosClearBackgroundBrush", "#FFF0F0")
                        : ShouTech.App.Services.VisuId.ResolveBrushResource("PosButtonBackgroundBrush", "#F4F7F8"),
                    isEnt ? ShouTech.App.Services.VisuId.ResolveBrushResource("TextOnDarkBrush", "#FFFFFF")
                        : isClear ? ShouTech.App.Services.VisuId.ResolveBrushResource("PosClearForegroundBrush", "#A33232") : Ink,
                    double.NaN, isEnt ? 98 : 46);
                button.HorizontalAlignment = HorizontalAlignment.Stretch;
                button.FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(16);
                button.FontWeight = FontWeights.Bold;
                button.Margin = new Thickness(c == 0 ? 0 : 3, r == 0 ? 0 : 6, c == 3 ? 0 : 3, 0);
                var captured = key;
                button.Click += (_, _) => KeypadPress(captured);
                if (isEnt) Grid.SetRowSpan(button, 2);
                Grid.SetColumn(button, c); Grid.SetRow(button, r);
                keypad.Children.Add(button);
            }
        Grid.SetColumn(keypad, 2); bottomGrid.Children.Add(keypad);

        // Totals block: total qty, line discount, invoice discount
        // (editable), lines total, tax, big total + amount in words.
        var totals = new StackPanel();
        totals.Children.Add(TotalRow2("TotalQty", "Total quantity", _totalQty));
        totals.Children.Add(TotalRow2("LineDiscount", "Line discount", _lineDiscountTotal));
        var discountRow = _discountRow = new DockPanel { Margin = new Thickness(0, 0, 0, 7) };
        discountRow.Children.Add(Lbl("BillDiscount", "Bill discount", 14, brush: Muted));
        FlowAlign.End(_billDiscount);
        _billDiscount.Height = 30;
        _billDiscount.LostFocus += (_, _) => { ClampDiscountValues(); UpdateTotals(); };
        TrackKeypadTarget(_billDiscount);
        discountRow.Children.Add(_billDiscount);
        var percentButton = MakeButton("%",
            ShouTech.App.Services.VisuId.ResolveBrushResource("PosButtonBackgroundBrush", "#F4F7F8"), Ink, 40, 30);
        percentButton.Margin = new Thickness(6, 0, 0, 0);
        percentButton.ToolTip = Local("DiscountPercentTip", "Treat the typed discount as a percent of the invoice value");
        percentButton.Click += (_, _) => ApplyDiscountPercent();
        _localizedActions.Add(() => percentButton.ToolTip =
            Local("DiscountPercentTip", "Treat the typed discount as a percent of the invoice value"));
        FlowAlign.End(percentButton);
        discountRow.Children.Add(percentButton);
        totals.Children.Add(discountRow);
        totals.Children.Add(TotalRow2("LinesTotal", "Lines total", _linesTotal));
        totals.Children.Add(TotalRow2("Tax", "Tax", _tax));
        var totalPanel = new Border { Background = Ink, CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 10, 14, 12), Margin = new Thickness(0, 2, 0, 0) };
        var totalLayout = new StackPanel();
        totalLayout.Children.Add(new TextBlock { Text = "TOTAL DUE", FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(11), FontWeight = FontWeights.Bold, Foreground = ShouTech.App.Services.VisuId.ResolveBrushResource("PosTotalLabelBrush", "#B9D4DC") });
        totalLayout.Children.Add(_total);
        totalLayout.Children.Add(_totalWords);
        totalPanel.Child = totalLayout; totals.Children.Add(totalPanel);
        Grid.SetColumn(totals, 3); bottomGrid.Children.Add(totals);

        bottom.Child = bottomGrid; Grid.SetRow(bottom, 3); root.Children.Add(bottom);

        // ---- Configured task rail (terminal tasks, L6) as the
        // small-command cluster + live status line.
        _actionsPanel.Orientation = Orientation.Horizontal;
        BuildTaskRail(DefaultTerminalTasks());
        var railRow = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        railRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        railRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var noteScroll = new ScrollViewer { Content = _actionsPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
        railRow.Children.Add(noteScroll);
        _status.Margin = new Thickness(14, 0, 0, 0);
        _status.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_status, 1); railRow.Children.Add(_status);
        Grid.SetRow(railRow, 4); root.Children.Add(railRow);

        // ---- Status bar: user / company / database / date-time /
        // close (action buttons at the bottom, layout rule).
        _closeButton.Content = T("Common.Close");
        _closeButton.Tag = "POS.CloseButton";
        _closeButton.MinWidth = 90;
        _closeButton.Height = 34;
        _closeButton.Margin = new Thickness(12, 0, 0, 0);
        _closeButton.Click += (_, _) => Close();
        var statusBar = new Border { Background = ShouTech.App.Services.VisuId.ResolveBrushResource("SurfaceBrush", "#FFFFFF"), BorderBrush = PosBorderBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 8, 0, 0) };
        var statusGrid = new Grid();
        statusGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        statusGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.5, GridUnitType.Star) });
        statusGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.5, GridUnitType.Star) });
        statusGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        statusGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_statusUser, 0); statusGrid.Children.Add(_statusUser);
        Grid.SetColumn(_statusCompany, 1); statusGrid.Children.Add(_statusCompany);
        Grid.SetColumn(_statusDatabase, 2); statusGrid.Children.Add(_statusDatabase);
        Grid.SetColumn(_statusClock, 3); statusGrid.Children.Add(_statusClock);
        Grid.SetColumn(_closeButton, 4); statusGrid.Children.Add(_closeButton);
        statusBar.Child = statusGrid; Grid.SetRow(statusBar, 5); root.Children.Add(statusBar);
        Content = root;
        UpdateTotals();
        ApplyLocalizedText();
    }

    private StackPanel TotalRow2(string key, string fallback, TextBlock value)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 7) };
        row.Children.Add(Lbl(key, fallback, 14, brush: Muted));
        value.FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(15);
        value.Foreground = Ink;
        FlowAlign.End(value); row.Children.Add(value);
        return new StackPanel { Children = { row } };
    }

    private void TrackKeypadTarget(TextBox box)
        => box.GotKeyboardFocus += (_, _) => _keypadTarget = box;

    /// <summary>Customer lookup wiring (Build POS 066): code
    /// resolves on LostFocus exactly like the invoice party pattern,
    /// with the terminal customer-group scope applied to search.</summary>
    private void WireCustomerLookup()
    {
        _ = new LookupSuggest<ShouTech.Domain.Entities.Party>(
            _customerCode,
            async query =>
            {
                if (!AppHost.Permissions.Has(PermCat.Customers.View))
                    return Array.Empty<ShouTech.Domain.Entities.Party>();
                var service = AppHost.MasterCards;
                if (service is null)
                    return Array.Empty<ShouTech.Domain.Entities.Party>();
                var rows = await service.SearchPartiesAsync(
                    AppState.CurrentCompanyCode ?? string.Empty,
                    ShouTech.Domain.Entities.PartyKinds.Customer,
                    query);
                var terminal = PosTermRepo.FindByCode(_terminal);
                if (string.IsNullOrWhiteSpace(terminal?.CustomerGroupCode))
                    return rows;
                return rows.Where(p =>
                    string.Equals(p.Code, terminal.DefaultCustomerCode, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(PosTermRepo.PartyGroupCodeOf(p.Code), terminal.CustomerGroupCode, StringComparison.OrdinalIgnoreCase))
                    .ToList();
            },
            party =>
            {
                var name = string.Equals(App.CurrentLanguageCode, "ar", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(party.NameAr) ? party.NameAr : party.NameEn;
                return $"{name}  |  {party.Code}  |  {party.Phone}";
            },
            party =>
            {
                _customerCode.Text = party.Code;
                ResolveCustomer();
                PublishInfoSelection();
            },
            query => ContextSearch.Party(
                this,
                ShouTech.Domain.Entities.PartyKinds.Customer,
                query,
                party =>
                {
                    _customerCode.Text = party.Code;
                    ResolveCustomer();
                    PublishInfoSelection();
                }));
    }

    // ---- Command panel / bottom stack / keypad (POS layout,
    // 2026-12-17). Every command runs a real action; sensitive
    // ones are permission-gated and say so in the status line
    // instead of failing silently. Child windows are modal and
    // owned by the till, and BaseWin confinement is inherited
    // through the owner chain, so standalone direct entry stays
    // confined to the POS session.

    private bool RequirePos(string permission, string deniedKey, string deniedFallback)
    {
        if (AppHost.Permissions.Has(permission)) return true;
        SetStatus(Local(deniedKey, deniedFallback), true);
        _scan.Focus();
        return false;
    }

    private void InvoiceDiscountCmd()
    {
        _keypadTarget = _billDiscount;
        _billDiscount.Focus();
        _billDiscount.SelectAll();
        SetStatus(Local("StatusInvoiceDiscount", "Type the invoice discount amount, then ENT."));
    }

    private void CancelInvoiceCmd() => ClearSale();

    private void OpenDrawerCmd()
    {
        // No-sale drawer kick: manager right (POS.DRAWER.OPEN,
        // migration 189). The automatic kick after a cash sale is
        // not gated by it.
        if (!RequirePos(PermCat.Pos.DrawerOpen, "StatusDrawerDenied",
                "Opening the drawer needs the POS drawer permission."))
            return;
        var termDef = PosTermRepo.FindByCode(_terminal);
        var ok = CashDrawerService.TryOpenDrawer(
            termDef?.DrawerName ?? termDef?.PrinterName, out var message);
        LogPosEvent($"Drawer opened from command panel by '{CurrentUserDisplay}' on terminal '{_terminal}': {(ok ? "ok" : message)}.");
        RecordActivity(ShouTech.Domain.Entities.PosActivityTypes.DrawerOpened,
            null, "NoSale", ok ? "Opened" : message, CartTotal());
        SetStatus(message, !ok);
        _scan.Focus();
    }

    private void AddCustomerCmd()
    {
        if (!RequirePos(PermCat.Customers.Create, "StatusAddCustomerDenied",
                "Adding a customer needs the customer-create permission."))
            return;
        ShouTech.App.Services.WindowActivator.ShowModeless(new CstCard(), this, () => _scan.Focus());
    }

    private void PrintPreviousCmd()
    {
        // Session sales with reprint: an ordinary cashier sees own
        // bills, a manager (POS.INVOICE.CORRECT) all of them — the
        // scoping lives in PosSalesWin, preselected to the last
        // bill this till posted.
        ShouTech.App.Services.WindowActivator.ShowModeless(new PosSalesWin(_lastPostedDocId), this, () => _scan.Focus());
    }

    private void InfoWindowCmd()
    {
        if (CurrentInfoRef is { } reference)
            InfoWin.ShowFor(reference, CurrentInfoContext, this);
        else
            InfoWin.ShowLast(this);
    }

    private void SwitchUserCmd()
    {
        if (_standalone)
        {
            // Closing the standalone till logs out and returns to
            // the login window (unfinished-sale confirmation runs
            // on Closing); the next cashier signs in there.
            Close();
            return;
        }
        if (DlgSvc.Confirm(this,
                Local("SwitchUserConfirm", "Close the POS and return to the main window to switch user?"), Title))
            Close();
    }

    private void PriceCheckCmd()
    {
        var dlg = new Window
        {
            Title = Local("CmdPriceCheck", "Price check"), Width = 520, Height = 340,
            MinWidth = 440, MinHeight = 280, Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            FlowDirection = FlowDirection,
            Background = ShouTech.App.Services.VisuId.ResolveBrushResource("SurfaceBrush", "#FFFFFF")
        };
        var layout = new DockPanel { Margin = new Thickness(14) };
        // Plain label, not Lbl: a dialog must not register a
        // permanent localization action on the till.
        var prompt = new TextBlock { Text = Local("PriceCheckPrompt", "Scan or type a item code or name:"), FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(14), FontWeight = FontWeights.Bold, Foreground = Ink, TextWrapping = TextWrapping.Wrap };
        DockPanel.SetDock(prompt, Dock.Top); layout.Children.Add(prompt);
        var box = new TextBox { Height = 40, FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(16), Margin = new Thickness(0, 8, 0, 8), Text = _scan.Text.Trim() };
        DockPanel.SetDock(box, Dock.Top); layout.Children.Add(box);
        var result = new TextBlock { FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(15), TextWrapping = TextWrapping.Wrap, Foreground = Ink };
        layout.Children.Add(result);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        FlowAlign.End(buttons);
        DockPanel.SetDock(buttons, Dock.Bottom);
        var check = MakeButton(Local("CmdPriceCheck", "Price check"), Teal,
            ShouTech.App.Services.VisuId.ResolveBrushResource("TextOnDarkBrush", "#FFFFFF"), 130, 38);
        var close = MakeButton(Local("Cancel", "Cancel"),
            ShouTech.App.Services.VisuId.ResolveBrushResource("PosRemoveBackgroundBrush", "#EEF3F5"), Ink, 90, 38);
        close.Margin = new Thickness(8, 0, 0, 0);
        close.Click += (_, _) => dlg.Close();
        buttons.Children.Add(check); buttons.Children.Add(close);
        layout.Children.Add(buttons);
        dlg.Content = layout;

        async void Lookup()
        {
            var query = box.Text.Trim();
            if (query.Length == 0) return;
            try
            {
                var (code, _, _) = TaxSvc.ParseScan(query);
                var item = TaxSvc.ResolveItem(code, TaxSvc.GetDefaultProgramCode(), AppClock.Today);
                if (item is null)
                {
                    result.Text = Local("PriceCheckNotFound", "Item not found.");
                    return;
                }
                var resolution = TaxSvc.ResolveSalesPrice(_partyCode, item.Value.Id, code, 1m, item.Value.Unit);
                var price = resolution is not null && resolution.Price > 0 ? resolution.Price : item.Value.Price;
                var currency = CoCcy.Pick(_session?.CurrencyCode);
                var lines = new List<string>
                {
                    item.Value.Name,
                    $"{Local("Barcode", "CODE")}: {code}",
                    $"{Local("UnitPrice", "Unit price")}: {price:N2} {currency} / {item.Value.Unit}",
                    $"{Local("Tax", "Tax")}: {item.Value.TaxRate:N2}%"
                };
                if (resolution?.DiscountPct > 0)
                    lines.Add($"{Local("DiscPct", "DISC %")}: {resolution.DiscountPct:N2}%");
                var service = AppHost.Pos;
                if (service is not null && item.Value.Id is long id)
                {
                    var products = await service.SearchProductsAsync(CurrentCompanyCode, code, _activeWarehouseId, 12);
                    var product = products.FirstOrDefault(x => x.ItemId == id);
                    if (product is not null)
                        lines.Add(product.IsService
                            ? Local("ServiceItem", "Service item (no stock).")
                            : $"{Local("StockAvailable", "Available")}: {product.SellableQty:N3}");
                }
                result.Text = string.Join(Environment.NewLine, lines);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosWin.PriceCheckCmd");
                result.Text = ex.Message;
            }
        }
        check.Click += (_, _) => Lookup();
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Lookup(); e.Handled = true; } };
        dlg.Loaded += (_, _) => { box.Focus(); box.SelectAll(); if (box.Text.Length > 0) Lookup(); };
        dlg.ShowDialog();
        _scan.Focus();
    }

    private void EditQtyCmd()
    {
        if (_grid.SelectedItem is not PosLine)
        { SetStatus(Local("StatusSelectLine", "Select an item line first."), true); return; }
        if (!RequirePos(PermCat.Pos.QuantityOverride, "StatusQtyDenied",
                "Changing quantity needs the POS quantity override permission."))
            return;
        StartShortcutCommand('*');
    }

    private void EditPriceCmd()
    {
        if (_grid.SelectedItem is not PosLine)
        { SetStatus(Local("StatusSelectLine", "Select an item line first."), true); return; }
        // Permission is checked BEFORE the number is typed, like
        // quantity: a cashier without POS.PRICE.OVERRIDE never
        // enters a price command that cannot apply.
        if (!RequirePos(PermCat.Pos.PriceOverride, "StatusPriceDenied",
                "Price changes need the POS price override permission."))
            return;
        StartShortcutCommand('+');
    }

    private bool _servicesOnly;

    private void ServiceScreenCmd()
    {
        if (_productCard.Visibility == Visibility.Visible && _servicesOnly)
        {
            _productCard.Visibility = Visibility.Collapsed;
            _servicesOnly = false;
            _scan.Focus();
            return;
        }
        _ = ShowProductsAsync(null, servicesOnly: true);
    }

    private void AdvancedSearchCmd()
    {
        ContextSearch.Item(this, _scan.Text.Trim(), picked =>
        {
            foreach (var item in picked)
                AddItemByCode(item.Code);
        });
        _scan.Focus();
    }

    private void CloseCashboxCmd()
    {
        if (!RequirePos(PermCat.Pos.SessionClose, "StatusCloseCashboxDenied",
                "Closing the cashbox needs the POS session-close permission."))
            return;
        if (_cart.Count > 0)
        {
            SetStatus(Local("StatusCloseCashboxCart",
                "Finish or hold the current sale before closing the cashbox."), true);
            return;
        }
        ShouTech.App.Services.WindowActivator.ShowModeless(new PosSessionWin(), this, () =>
        {
            _ = InitSessionAsync();
            _scan.Focus();
        });
    }

    private void PrintBarcodeCmd()
    {
        ShouTech.App.Services.WindowActivator.ShowModeless(new BarWin
        {
            PreferredPrinter = PosTermRepo.FindByCode(_terminal)?.BarcodePrinterName
        }, this, () => _scan.Focus());
    }

    private void ItemMovementCmd()
    {
        ShouTech.App.Services.WindowActivator.ShowModeless(new ShouTech.App.Views.Reports.MatMoveWin(), this, () => _scan.Focus());
    }

    private void ItemCardCmd()
    {
        var card = new MatCard { Owner = this };
        if (_grid.SelectedItem is PosLine { ItemId: long id } && id > 0)
            card.OpenItem(id);
        ShouTech.App.Services.WindowActivator.ShowModeless(card, this, () => _scan.Focus());
    }

    private void ClassCardCmd()
    {
        // Class (class) card, modal and owned by the till so
        // standalone confinement is inherited.
        ShouTech.App.Services.WindowActivator.ShowModeless(new ClsWin(), this, () => _scan.Focus());
    }

    /// <summary>Protection screen (owner POS video): covers the
    /// till while the cashier is away; only the signed-in user's
    /// own password lifts it (verified through the real login
    /// path), or switch user to hand the till over. The sale in
    /// progress stays untouched underneath.</summary>
    private void ProtectionScreenCmd()
    {
        if (!_protectionEnabled || _protectionRaised) return;
        _protectionRaised = true;
        try { ProtectionScreenCore(); }
        finally { _protectionRaised = false; _lastActivityMs = AppClock.MonotonicMs; }
    }

    private void ProtectionScreenCore()
    {
        var unlocked = false;
        var switching = false;
        var dlg = new Window
        {
            Title = Local("ProtectionTitle", "Protection screen"),
            Owner = this,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            WindowState = WindowState.Maximized,
            ShowInTaskbar = false,
            FlowDirection = FlowDirection,
            Background = Ink
        };
        var panel = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Width = 420
        };
        panel.Children.Add(new TextBlock
        {
            Text = "SHOUTECH",
            FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(28),
            FontWeight = FontWeights.ExtraBold,
            Foreground = ShouTech.App.Services.VisuId.ResolveBrushResource("TextOnDarkBrush", "#FFFFFF"),
            HorizontalAlignment = HorizontalAlignment.Center
        });
        panel.Children.Add(new TextBlock
        {
            Text = Local("ProtectionPrompt", "The till is protected. Enter your password to continue."),
            FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(15),
            Foreground = ShouTech.App.Services.VisuId.ResolveBrushResource("PosTotalLabelBrush", "#B9D4DC"),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 14, 0, 18)
        });
        var password = new PasswordBox { Height = 44, FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(18) };
        panel.Children.Add(password);
        var error = new TextBlock
        {
            FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(13),
            Foreground = ShouTech.App.Services.VisuId.ResolveBrushResource("PosClearForegroundBrush", "#A33232"),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 10, 0, 0)
        };
        panel.Children.Add(error);
        var unlock = MakeButton(Local("ProtectionUnlock", "Unlock"), Teal,
            ShouTech.App.Services.VisuId.ResolveBrushResource("TextOnDarkBrush", "#FFFFFF"), double.NaN, 48);
        unlock.HorizontalAlignment = HorizontalAlignment.Stretch;
        unlock.Margin = new Thickness(0, 14, 0, 0);
        panel.Children.Add(unlock);
        var switchUser = MakeButton(Local("CmdSwitchUser", "Switch user"),
            ShouTech.App.Services.VisuId.ResolveBrushResource("PosButtonBackgroundBrush", "#F4F7F8"), Ink, double.NaN, 40);
        switchUser.HorizontalAlignment = HorizontalAlignment.Stretch;
        switchUser.Margin = new Thickness(0, 8, 0, 0);
        panel.Children.Add(switchUser);
        dlg.Content = panel;

        async void TryUnlock()
        {
            if (password.Password.Length == 0) return;
            unlock.IsEnabled = false;
            try
            {
                var result = await AppHost.Auth.LoginAsync(CurrentUserId, password.Password);
                if (result.Success && string.Equals(result.User?.Username, CurrentUserId, StringComparison.OrdinalIgnoreCase))
                {
                    unlocked = true;
                    LogPosEvent($"Protection screen lifted by '{CurrentUserDisplay}' on terminal '{_terminal}'.");
                    dlg.Close();
                    return;
                }
                error.Text = Local("ProtectionWrong", "Wrong password. The till stays protected.");
                LogPosEvent($"Protection screen: wrong password for '{CurrentUserDisplay}' on terminal '{_terminal}'.");
                password.Clear();
                password.Focus();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosWin.ProtectionScreenCmd");
                error.Text = ex.Message;
            }
            finally { unlock.IsEnabled = true; }
        }
        unlock.Click += (_, _) => TryUnlock();
        password.KeyDown += (_, e) => { if (e.Key == Key.Enter) { TryUnlock(); e.Handled = true; } };
        switchUser.Click += (_, _) => { switching = true; dlg.Close(); };
        dlg.Closing += (_, e) => { if (!unlocked && !switching) e.Cancel = true; };
        LogPosEvent($"Protection screen raised by '{CurrentUserDisplay}' on terminal '{_terminal}'.");
        dlg.Loaded += (_, _) => password.Focus();
        dlg.ShowDialog();
        if (switching) { SwitchUserCmd(); return; }
        _scan.Focus();
    }

    /// <summary>Invoice discount as a percent of the invoice
    /// value (owner POS video): type the percent on the keypad or
    /// keyboard in the discount entry, press %, and the entry
    /// becomes the computed discount amount.</summary>
    private void ApplyDiscountPercent()
    {
        if (!decimal.TryParse(_billDiscount.Text, NumberStyles.Number,
                CultureInfo.CurrentCulture, out var percent) || percent <= 0)
        {
            _keypadTarget = _billDiscount;
            _billDiscount.Focus();
            _billDiscount.SelectAll();
            SetStatus(Local("StatusInvoiceDiscount", "Type the invoice discount amount, then ENT."));
            return;
        }
        if (percent > 100) percent = 100;
        var invoiceValue = _cart.Sum(x => x.Subtotal) + _cart.Sum(x => x.TaxAmount);
        var currency = CoCcy.Pick(_session?.CurrencyCode);
        var amount = ShouTech.Domain.Entities.PosDiscountMath.AmountFromPercent(
            invoiceValue, percent,
            ShouTech.Domain.Entities.PosTenderMath.DecimalsForCurrency(currency));
        _billDiscount.Text = amount.ToString(CultureInfo.InvariantCulture);
        ClampDiscountValues();
        UpdateTotals();
        SetStatus(Local("StatusDiscountPercent", "Invoice discount {0}% = {1}.")
            .Replace("{0}", percent.ToString("N2", CultureInfo.CurrentCulture), StringComparison.Ordinal)
            .Replace("{1}", amount.ToString("N2", CultureInfo.CurrentCulture), StringComparison.Ordinal));
        _keypadTarget = _tenderBox;
        _tenderBox.Focus();
        _tenderBox.SelectAll();
    }

    /// <summary>Customer balance + loyalty points under the
    /// customer entry (owner POS video), refreshed when the
    /// customer resolves; earn preview rides UpdateTotals.</summary>
    private async System.Threading.Tasks.Task RefreshCustomerMetaAsync()
    {
        var code = _partyCode;
        var partyId = _partyId;
        if (partyId is not > 0 || code.Length == 0)
        {
            _pointsBalance = 0m;
            _customerMeta.Text = string.Empty;
            return;
        }
        try
        {
            var balance = PrintSetSvc.PartyBalances(
                ShouTech.Domain.Entities.PartyKinds.Customer, partyId.Value, string.Empty, 0).Current;
            _pointsBalance = 0m;
            if (_settings.LoyaltyEnabled && AppHost.Definitions is not null)
            {
                var accounts = await AppHost.Definitions.ListLoyaltyAccountsAsync(CurrentCompanyCode);
                _pointsBalance = accounts.FirstOrDefault(a =>
                    string.Equals(a.PartyCode, code, StringComparison.OrdinalIgnoreCase))?.PointsBalance ?? 0m;
            }
            if (!string.Equals(_partyCode, code, StringComparison.OrdinalIgnoreCase))
                return;
            _customerBalance = balance;
            RenderCustomerMeta(CartTotal());
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosWin.RefreshCustomerMetaAsync");
        }
    }

    private void RenderCustomerMeta(decimal total)
    {
        if (_partyId is not > 0)
        {
            _customerMeta.Text = string.Empty;
            return;
        }
        var text = $"{Local("Balance", "Balance")}: {_customerBalance:N2}";
        if (_settings.LoyaltyEnabled)
        {
            text += $" · {Local("LoyaltyBalance", "Loyalty balance")}: {_pointsBalance:N2}";
            if (total > 0)
                text += $" · {Local("LoyaltyEarn", "Points to earn")}: " +
                    $"{ShouTech.Domain.Entities.PosLoyaltyMath.EarnFor(total, _settings):N2}";
        }
        _customerMeta.Text = text;
    }

    private void ChooseCustomerCmd()
    {
        ContextSearch.Party(this, ShouTech.Domain.Entities.PartyKinds.Customer,
            _customerCode.Text.Trim(), party =>
            {
                _customerCode.Text = party.Code;
                ResolveCustomer();
                PublishInfoSelection();
            });
        _scan.Focus();
    }

    private void ChooseRepCmd()
    {
        var pick = PickWin.ShowPicker(this, Local("CmdChooseRep", "Choose rep"),
            CardStore.LoadSalesReps(), string.Empty);
        if (pick is null) { _scan.Focus(); return; }
        _salesRepName = pick.Name;
        UpdateRepLabel();
        SetStatus($"{Local("SalesRep", "Sales rep")}: {_salesRepName}");
        _scan.Focus();
    }

    private void UpdateRepLabel()
        => _repLabel.Text = string.IsNullOrWhiteSpace(_salesRepName)
            ? string.Empty
            : $"{Local("SalesRep", "Sales rep")}: {_salesRepName}";

    private void SwitchItemCmd()
    {
        if (_grid.SelectedItem is not PosLine line)
        { SetStatus("Select a item line first.", true); return; }
        ContextSearch.Item(this, string.Empty, picked =>
        {
            if (picked.Count == 0) return;
            var item = picked[0];
            var resolved = TaxSvc.ResolveItem(item.Code,
                TaxSvc.GetDefaultProgramCode(), AppClock.Today);
            if (resolved is null)
            {
                SetStatus(Local("PriceCheckNotFound", "Item not found."), true);
                return;
            }
            // Same quantity, new item: price/discount/tax are
            // re-resolved for the replacement, never carried over.
            line.ItemId = resolved.Value.Id;
            line.Code = item.Code;
            line.Name = resolved.Value.Name;
            line.Unit = resolved.Value.Unit;
            line.Price = resolved.Value.Price;
            line.DiscountPct = 0m;
            line.ManualDiscountPct = 0m;
            line.AutoPromotionDiscountPct = 0m;
            var tax = TaxSvc.ResolveRateForItem(resolved.Value.TaxRate,
                TaxSvc.GetDefaultProgramCode(), AppClock.Today);
            line.TaxRate = tax.Rate; line.TaxCode = tax.Code;
            line.TaxCalculationMode = tax.CalculationMode;
            line.AvailableQty = null;
            ApplyResolvedPricing(line);
            _grid.Items.Refresh();
            UpdateTotals();
            SelectGridRow(_grid, line);
            SetStatus($"{Local("CmdSwitchItem", "Switch item")}: {line.Name}");
        });
        _scan.Focus();
    }

    private void GiftInvoiceCmd()
    {
        try
        {
            InvDoc? doc = null;
            if (_cart.Count > 0)
                doc = BuildCurrentDoc(InvRepo.PreviewDocNo(TerminalSaleKind()));
            else if (_lastPostedDocId is long id)
                doc = InvRepo.Load(id, TerminalSaleKind());
            if (doc is null)
            {
                SetStatus(Local("StatusGiftEmpty",
                    "Add items or complete a sale before printing a gift invoice."), true);
                return;
            }
            InvPrn.PrintGiftReceipt(doc, CurrentCompanyDisplay, _session?.SessionNo, CurrentUserDisplay,
                terminal: PosTermRepo.FindByCode(_terminal));
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosWin.GiftInvoiceCmd");
            SetStatus(ex.Message, true);
        }
        _scan.Focus();
    }

    private void CancelItemCmd()
    {
        if (!RequirePos(PermCat.Pos.ItemDelete, "StatusItemDeleteDenied",
                "Removing a cart line needs the POS item-delete permission."))
            return;
        if (_grid.SelectedItem is PosLine line)
        {
            var totalBefore = CartTotal();
            var before = $"{line.Qty} x {line.Price} ({line.Unit})";
            _cart.Remove(line);
            UpdateTotals();
            RecordActivity(ShouTech.Domain.Entities.PosActivityTypes.LineVoid,
                line, before, null, totalBefore);
        }
        else
            SetStatus("Select a item line first.", true);
        _scan.Focus();
    }

    /// <summary>Adds one item by code through the same scan
    /// path (merge, price resolver, unit priority), used by the
    /// advanced item search.</summary>
    private void AddItemByCode(string code)
    {
        if (string.IsNullOrWhiteSpace(code)) return;
        _scan.Text = code.Trim();
        AddScannedItem();
    }

    private decimal TenderedValue()
        => decimal.TryParse(_tenderBox.Text, NumberStyles.Number,
            CultureInfo.CurrentCulture, out var value) && value > 0 ? value : 0m;

    private void UpdateTenderPreview()
    {
        var total = CartTotal();
        var tendered = TenderedValue();
        _changePreview.Text = tendered > total && total > 0
            ? $"{Local("Change", "Change")}: {tendered - total:N2}"
            : string.Empty;
    }

    private decimal CartTotal()
    {
        var total = _cart.Sum(x => x.Subtotal) - BillDiscountValue()
            + _cart.Sum(x => x.TaxAmount);
        return total < 0 ? 0m : total;
    }

    /// <summary>Keypad entry: digits/./00 write into the last
    /// focused entry (tendered by default); C clears that entry;
    /// CA cancels the invoice (permission-gated, confirmed); ENT
    /// acts on the entry — scan adds, discount applies, tendered
    /// or customer opens Total/checkout. While a */+ shortcut
    /// command is open the keypad feeds its number instead.</summary>
    private void KeypadPress(string key)
    {
        if (_shortcutCommand.HasValue)
        {
            if (key == "ENT") { ApplyShortcutCommand(); return; }
            if (key == "C" || key == "CA")
            {
                _shortcutCommand = null; _shortcutDigits = string.Empty;
                _shortcutHint.Text = string.Empty;
                return;
            }
            if (key == "." && _shortcutDigits.Contains('.')) return;
            _shortcutDigits += key;
            UpdateShortcutHint();
            return;
        }
        if (key == "CA") { CancelInvoiceCmd(); return; }
        var target = _keypadTarget ?? _tenderBox;
        if (key == "C")
        {
            target.Clear();
            target.Focus();
            return;
        }
        if (key == "ENT")
        {
            if (target == _scan) AddScannedItem();
            else if (target == _billDiscount)
            {
                ClampDiscountValues(); UpdateTotals();
                _keypadTarget = _tenderBox;
                _tenderBox.Focus(); _tenderBox.SelectAll();
            }
            else if (target == _customerCode)
            {
                ResolveCustomer(); PublishInfoSelection();
                _scan.Focus();
            }
            else Checkout();
            return;
        }
        if (key == "." && target.Text.Contains('.')) return;
        target.Text = target.Text == "0" && key != "." ? key : target.Text + key;
        target.CaretIndex = target.Text.Length;
        target.Focus();
    }

    private void RefreshInvoiceNo()
    {
        try
        {
            _invoiceNo.Text = InvRepo.PreviewDocNo(TerminalSaleKind());
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosWin.RefreshInvoiceNo");
            _invoiceNo.Text = string.Empty;
        }
        _companyPos.Text = $"{CurrentCompanyDisplay} — POS";
    }

    // Fallback only when no payment methods are configured: the
    // classic till tender set (cash / on account / card / K-Net /
    // Visa-Mastercard). Configured methods (migration 189 seeds
    // KNET + CARD globally) always win.
    private static List<ShouTech.Domain.Entities.PosPaymentMethod> FallbackPaymentMethods() => new()
    {
        new() { Code = "CASH", NameEn = "Cash", Kind = "Cash", SortOrder = 1 },
        new() { Code = ShouTech.Domain.Entities.PosPaymentMethodMath.CreditCode, NameEn = "On account", Kind = "Other", SortOrder = 2 },
        new() { Code = "CARD", NameEn = "Credit card", Kind = "Card", SortOrder = 3 },
        new() { Code = "KNET", NameEn = "K-Net", Kind = "Card", SortOrder = 4 },
        new() { Code = "VISA", NameEn = "Visa / Mastercard", Kind = "Card", SortOrder = 5 }
    };

    private static List<ShouTech.Domain.Entities.PosTerminalTask> DefaultTerminalTasks() =>
        ShouTech.Domain.Entities.PosTaskOperations.All
            .Select((op, i) => new ShouTech.Domain.Entities.PosTerminalTask { OperationKey = op, SortOrder = (i + 1) * 10 })
            .ToList();

    private void BuildPaymentButtons(IReadOnlyList<ShouTech.Domain.Entities.PosPaymentMethod> methods)
    {
        _paymentMethods.Clear();
        _paymentMethods.AddRange(methods);
        _paymentButtons.Clear();
        _payGrid.Children.Clear();
        _payGrid.RowDefinitions.Clear();
        if (!_paymentMethods.Any(m => string.Equals(m.Code, _selectedPaymentMethod, StringComparison.OrdinalIgnoreCase)))
            _selectedPaymentMethod = _paymentMethods.FirstOrDefault(m => m.TenderType == ShouTech.Domain.Entities.PosTenderTypes.Cash)?.Code
                ?? _paymentMethods.FirstOrDefault()?.Code ?? "CASH";
        for (var i = 0; i < _paymentMethods.Count; i++)
        {
            var method = _paymentMethods[i];
            var column = i % 2;
            var row = i / 2;
            while (_payGrid.RowDefinitions.Count <= row)
                _payGrid.RowDefinitions.Add(new RowDefinition());
            var button = MakeButton(method.DisplayNameFor(AppHost.Localization.GetCurrentLanguage()), ShouTech.App.Services.VisuId.ResolveBrushResource("PosButtonBackgroundBrush", "#F4F7F8"), Ink, double.NaN, 36);
            button.Margin = new Thickness(column == 0 ? 0 : 5, row == 0 ? 0 : 5, column == 0 ? 5 : 0, 0);
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.ToolTip = string.IsNullOrWhiteSpace(method.Shortcut)
                ? method.DisplayNameFor(AppHost.Localization.GetCurrentLanguage())
                : $"{method.DisplayNameFor(AppHost.Localization.GetCurrentLanguage())} ({method.Shortcut})";
            var captured = method;
            button.Click += (_, _) => SelectPaymentMethod(captured);
            _paymentButtons[method.Code] = button;
            Grid.SetColumn(button, column); Grid.SetRow(button, row); _payGrid.Children.Add(button);
        }
        UpdatePaymentButtons();
    }

    private void SelectPaymentMethod(ShouTech.Domain.Entities.PosPaymentMethod method)
    {
        _selectedPaymentMethod = method.Code;
        UpdatePaymentButtons();
        SaveCartDraft();
        // The drawer opens when a cash sale completes, not when
        // the Cash button is merely selected.
        SetStatus($"Payment method selected: {method.DisplayNameFor(AppHost.Localization.GetCurrentLanguage())}.");
        _scan.Focus();
    }

    private void UpdatePaymentButtons()
    {
        foreach (var method in _paymentMethods)
        {
            if (!_paymentButtons.TryGetValue(method.Code, out var button)) continue;
            var selected = method.Code.Equals(_selectedPaymentMethod, StringComparison.OrdinalIgnoreCase);
            button.Background = selected ? Teal : ShouTech.App.Services.VisuId.ResolveBrushResource("PosButtonBackgroundBrush", "#F4F7F8");
            button.Foreground = selected ? ShouTech.App.Services.VisuId.ResolveBrushResource("TextOnDarkBrush", "#FFFFFF") : Ink;
            button.BorderThickness = selected ? new Thickness(2) : new Thickness(0);
            button.BorderBrush = selected ? ShouTech.App.Services.VisuId.ResolveBrushResource("PosTealDarkBrush", "#075E66") : Brushes.Transparent;
            button.Content = selected ? $"✓  {method.DisplayNameFor(AppHost.Localization.GetCurrentLanguage())}" : method.DisplayNameFor(AppHost.Localization.GetCurrentLanguage());
        }
    }

    private void BuildTaskRail(IReadOnlyList<ShouTech.Domain.Entities.PosTerminalTask> tasks)
    {
        _terminalTasks.Clear();
        _terminalTasks.AddRange(tasks);
        _actionsPanel.Children.Clear();
        string? currentGroup = null;
        foreach (var task in tasks.Where(t => t.IsVisible).OrderBy(t => t.SortOrder).ThenBy(t => t.OperationKey, StringComparer.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(task.GroupKey) && !string.Equals(task.GroupKey, currentGroup, StringComparison.OrdinalIgnoreCase))
            {
                currentGroup = task.GroupKey;
                _actionsPanel.Children.Add(new TextBlock
                {
                    Text = currentGroup.ToUpperInvariant(),
                    FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(11),
                    FontWeight = FontWeights.Bold, Foreground = Teal,
                    Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center
                });
            }
            _actionsPanel.Children.Add(MakeTaskButton(task));
        }
    }

    private Button MakeTaskButton(ShouTech.Domain.Entities.PosTerminalTask task)
    {
        var isCheckout = task.OperationKey == ShouTech.Domain.Entities.PosTaskOperations.Checkout;
        var isClear = task.OperationKey == ShouTech.Domain.Entities.PosTaskOperations.ClearSale;
        var background = ParseTaskBrush(task.Colour)
            ?? (isCheckout ? Teal
                : isClear ? ShouTech.App.Services.VisuId.ResolveBrushResource("PosClearBackgroundBrush", "#FFF0F0")
                : ShouTech.App.Services.VisuId.ResolveBrushResource("PosRemoveBackgroundBrush", "#EEF3F5"));
        var foreground = isCheckout
            ? ShouTech.App.Services.VisuId.ResolveBrushResource("TextOnDarkBrush", "#FFFFFF")
            : isClear ? ShouTech.App.Services.VisuId.ResolveBrushResource("PosClearForegroundBrush", "#A33232") : Ink;
        var button = MakeButton(TaskCaption(task.OperationKey), background, foreground, double.NaN, isCheckout ? 40 : 34);
        if (isCheckout)
        {
            button.FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(15);
            button.FontWeight = FontWeights.Bold;
            button.ToolTip = Local("ReviewCheckout", "F12 — review the selected payment method and complete this POS sale.");
        }
        button.Margin = new Thickness(0, 0, 7, 0);
        button.Click += (_, _) => RunTask(task.OperationKey);
        return button;
    }

    private static SolidColorBrush? ParseTaskBrush(string? colour)
    {
        if (string.IsNullOrWhiteSpace(colour)) return null;
        try
        {
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString(colour.Trim()));
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, $"PosWin.ParseTaskBrush | Colour={colour.Trim()}");
            return null;
        }
    }

    private static string TaskCaption(string operationKey) => operationKey switch
    {
        ShouTech.Domain.Entities.PosTaskOperations.Products => Local("Products", "Products"),
        ShouTech.Domain.Entities.PosTaskOperations.Session => Local("Session", "Session"),
        ShouTech.Domain.Entities.PosTaskOperations.HoldBill => Local("HoldBill", "Hold bill"),
        ShouTech.Domain.Entities.PosTaskOperations.RecallHeld => Local("RecallHeld", "Recall held"),
        ShouTech.Domain.Entities.PosTaskOperations.PosReturn => Local("PosReturn", "POS return"),
        ShouTech.Domain.Entities.PosTaskOperations.ClearSale => Local("ClearSale", "Clear sale"),
        ShouTech.Domain.Entities.PosTaskOperations.Checkout => Local("ReviewCheckout", "Review and complete sale  →"),
        _ => operationKey
    };

    private void RunTask(string operationKey)
    {
        switch (operationKey)
        {
            case ShouTech.Domain.Entities.PosTaskOperations.Products: _ = ToggleProductsAsync(); break;
            case ShouTech.Domain.Entities.PosTaskOperations.Session:
                ShouTech.App.Services.WindowActivator.ShowModeless(new PosSessionWin(), this, () => _ = InitSessionAsync()); break;
            case ShouTech.Domain.Entities.PosTaskOperations.HoldBill: _ = HoldBillAsync(); break;
            case ShouTech.Domain.Entities.PosTaskOperations.RecallHeld: _ = RecallHeldAsync(); break;
            case ShouTech.Domain.Entities.PosTaskOperations.PosReturn: OpenReturn(); break;
            case ShouTech.Domain.Entities.PosTaskOperations.ClearSale: ClearSale(); break;
            case ShouTech.Domain.Entities.PosTaskOperations.Checkout: Checkout(); break;
        }
    }

    private static Button MakeButton(string text, Brush background, Brush foreground, double width, double height)
    {
        var button = new Button { Content = text, Background = background, Foreground = foreground, BorderThickness = new Thickness(0), Padding = new Thickness(13, 7, 13, 7), Height = height, FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(14), FontWeight = FontWeights.SemiBold, Cursor = Cursors.Hand };
        if (!double.IsNaN(width)) button.Width = width;
        return button;
    }

    private void AddScannedItem()
    {
        var rawCode = _scan.Text.Trim();
        if (rawCode.Length == 0) return;
        // Composite scale labels (§3.4): the pre-pass splits an
        // embedded-weight barcode into item code + weight; the
        // weight becomes the line quantity instead of 1.
        var (code, scanQty, embeddedTotal) = TaxSvc.ParseScan(rawCode);
        var qtyDelta = scanQty ?? 1m;
        var taxProgram = TaxSvc.GetDefaultProgramCode();
        var match = TaxSvc.MatchItem(code, taxProgram, AppClock.Today);
        (long? Id, string Name, decimal Price, string Unit, decimal TaxRate)? item;
        try
        {
            item = match is { Kind: TaxSvc.ItemMatchKind.Exact or TaxSvc.ItemMatchKind.UniquePartial }
                ? (match.Id, match.Name, match.Price, match.Unit, match.TaxRate)
                : TaxSvc.ResolveItem(code, taxProgram, AppClock.Today);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosWin.AddScannedItem");
            LogPosEvent($"Item lookup exception. Company='{AppState.CurrentCompanyCode ?? ""}', Query='{code}', Error='{ex.GetType().Name}: {ex.Message}'.");
            _scan.Clear(); _scan.Focus(); return;
        }
        if (item is not null && item.Value.Id is long scannedId)
        {
            // Basic-unit priority (Man 2026-12-24): POS defaults
            // to the unit marked Sale/Both on the card; the
            // cashier can change it in the unit chooser, where
            // every unit remains listed. A scanned unit barcode
            // identifies its own unit (the box stays the box,
            // with its own price) and is never overridden.
            var priorityUnit = SalePriorityUnit(scannedId, code, item.Value.Unit);
            if (!string.IsNullOrWhiteSpace(priorityUnit))
                item = (item.Value.Id, item.Value.Name,
                    item.Value.Price, priorityUnit, item.Value.TaxRate);
        }
        if (item is null)
        {
            // Search-by-name fallback (Build POS 066): the scan box is
            // also the search box — a miss on exact resolution runs the
            // contains-search and offers the matches as product buttons.
            LogPosEvent($"Item lookup miss. Company='{AppState.CurrentCompanyCode ?? ""}', Query='{code}'.");
            _ = ShowSearchResultsAsync(code);
            _scan.Focus(); return;
        }
        // Merge by item + unit (Build POS 066): the sweep found
        // the old merge keyed on the TYPED STRING, so scanning by name
        // after scanning by code duplicated the line, and re-scanning
        // after a unit change incremented the old unit's line.
        var existing = _cart.FirstOrDefault(x => x.ItemId == item.Value.Id
            && string.Equals(x.Unit, item.Value.Unit, StringComparison.OrdinalIgnoreCase)
            && (embeddedTotal is null || x.Price == embeddedTotal.Value));
        if (existing is not null)
        {
            existing.Qty += qtyDelta;
            ApplyResolvedPricing(existing);
        }
        else
        {
            // W7a: the till consults the ONE price resolver too
            // (walk-in sale: no party, so customer-specific rules fall
            // through to the price list / item card) — the card
            // price from ResolveItem is only the fallback.
            var resolution = TaxSvc.ResolveSalesPrice(_partyCode, item.Value.Id, code, qtyDelta, item.Value.Unit);
            var tax = match is { Kind: TaxSvc.ItemMatchKind.Exact or TaxSvc.ItemMatchKind.UniquePartial }
                ? (Rate: match.TaxRate, Code: match.TaxCode, CalculationMode: match.TaxCalculationMode)
                : TaxSvc.ResolveRateForItem(item.Value.TaxRate, taxProgram, AppClock.Today);
            existing = new PosLine { ItemId = item.Value.Id, Code = match is { Kind: TaxSvc.ItemMatchKind.Exact or TaxSvc.ItemMatchKind.UniquePartial } ? match.Code : code, Name = item.Value.Name, Unit = item.Value.Unit, Price = embeddedTotal ?? (resolution is not null && resolution.Price > 0 ? resolution.Price : item.Value.Price), DiscountPct = resolution?.DiscountPct ?? 0m, AutoPromotionDiscountPct = resolution?.DiscountPct ?? 0m, TaxRate = tax.Rate, TaxCode = tax.Code, TaxCalculationMode = tax.CalculationMode, Qty = qtyDelta };
            _cart.Add(existing);
            ApplyResolvedPricing(existing);
        }
        if (embeddedTotal is decimal printedTotal)
        {
            existing.Price = printedTotal;
            existing.DiscountPct = 0m;
            existing.ManualDiscountPct = 0m;
            existing.AutoPromotionDiscountPct = 0m;
        }
        _scan.Clear(); UpdateTotals(); SetStatus($"Added {item.Value.Name} to the sale.");
        SelectGridRow(_grid, existing);
        _scan.Focus();
        _ = RefreshLineStockAsync(existing, item.Value.Id, code);
    }

    private async System.Threading.Tasks.Task RefreshLineStockAsync(PosLine line, long? itemId, string lookup)
    {
        try
        {
            if (itemId is not long id) return;
            var service = AppHost.Pos;
            if (service is null) return;
            var products = await service.SearchProductsAsync(CurrentCompanyCode, lookup, _activeWarehouseId, 12);
            var product = products.FirstOrDefault(x => x.ItemId == id);
            if (product is null) return;
            line.AvailableQty = product.SellableQty;
            _grid.Items.Refresh();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosWin.RefreshLineStockAsync");
        }
    }

    private decimal BillDiscountValue()
    {
        var text = _billDiscount.Text.Trim();
        var percent = text.EndsWith('%');
        if (!decimal.TryParse(text.TrimEnd('%').Trim(),
                System.Globalization.NumberStyles.Number, CultureInfo.InvariantCulture, out var value)
            || value <= 0)
            return 0m;
        if (!percent) return value;
        var invoiceValue = _cart.Sum(x => x.Subtotal) + _cart.Sum(x => x.TaxAmount);
        var currency = CoCcy.Pick(_session?.CurrencyCode);
        return ShouTech.Domain.Entities.PosDiscountMath.AmountFromPercent(
            invoiceValue, value,
            ShouTech.Domain.Entities.PosTenderMath.DecimalsForCurrency(currency));
    }


    private void ResetBillDiscount() => _billDiscount.Text = "0";

    private void UpdateTotals()
    {
        var currency = CoCcy.Pick(_session?.CurrencyCode);
        var subtotal = _cart.Sum(x => x.Subtotal);
        var tax = _cart.Sum(x => x.TaxAmount);
        var total = subtotal - BillDiscountValue() + tax;
        if (total < 0) total = 0;
        var renumbered = false;
        for (var i = 0; i < _cart.Count; i++)
            if (_cart[i].LineNo != i + 1) { _cart[i].LineNo = i + 1; renumbered = true; }
        if (renumbered) _grid.Items.Refresh();
        _subtotal.Text = $"{subtotal:N2} {currency}";
        var taxBreakdown = TaxBreakdownText(currency);
        _tax.Text = taxBreakdown.Length == 0
            ? $"{tax:N2} {currency}"
            : $"{tax:N2} {currency}\n{taxBreakdown}";
        _total.Text = $"{total:N2} {currency}";
        _totalQty.Text = $"{_cart.Sum(x => x.Qty):N3}";
        _lineDiscountTotal.Text =
            $"{_cart.Sum(x => x.Qty * x.Price * x.DiscountPct / 100m):N2} {currency}";
        _linesTotal.Text = $"{subtotal + tax:N2} {currency}";
        _customerPrompt.Text = _partyId is > 0
            ? $"{Local("Customer", "Customer")}: {_partyName}"
            : Local("SelectCustomerPrompt", "Please select the customer");
        _currencyRate.Text = $"{currency} / 1.000";
        RenderCustomerMeta(total);
        UpdateTenderPreview();
        // Live amount-in-words under the total (Phenix POS renders the
        // tafqeet as the bill is built). NumWords is the program's one
        // amount-in-words engine — the same wording the printed
        // documents carry (English legal wording by design).
        _totalWords.Text = _cart.Count == 0
            ? string.Empty
            : $"{ShouTech.App.Localization.Loc.Get("InfoWin.TotalWords", "Total in words")}: {NumWords.ToWords(total, currency)}";
        _count.Text = $"{_cart.Count} line(s)  ·  {_cart.Sum(x => x.Qty):N3} item(s)";
        if (_cart.Count == 0) SetStatus("Scan a barcode or enter an item code or name to begin.");
        UpdateCustomerDisplay(total, currency);
        PublishInfoSelection();
        SaveCartDraft();
    }

    /// <summary>Named per-tax breakdown of the live cart
    /// (plan 11.23): each tax with its name, code, rate, taxable
    /// base and amount, grouped by PosTaxBreakdown so cashier
    /// screen and customer display render identical figures.
    /// Names resolve once from the tax code catalog; an unknown
    /// code shows as itself, never as an unnamed lump.</summary>
    private IReadOnlyList<ShouTech.Domain.Entities.PosTaxLine> CartTaxBreakdown()
        => ShouTech.Domain.Entities.PosTaxBreakdown.Group(_cart.Select(x =>
            (x.TaxCode, x.TaxRate, x.TaxCalculationMode,
             x.Subtotal, x.TaxAmount)));

    private string TaxDisplayName(string code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return Local("Tax", "Tax");
        _taxNames ??= TaxSvc.LoadCodes()
            .GroupBy(c => c.Code, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Name,
                StringComparer.OrdinalIgnoreCase);
        return _taxNames.TryGetValue(code, out var name)
            && !string.IsNullOrWhiteSpace(name) ? name : code;
    }

    private string TaxBreakdownText(string currency) =>
        string.Join("\n", CartTaxBreakdown().Select(t =>
            $"{TaxDisplayName(t.Code)} ({t.Code} {t.Rate:N2}%): " +
            $"{t.Base:N2} -> {t.Amount:N2} {currency}"));

    /// <summary>Customer display consumer: opened once when the
    /// terminal definition enables it, then mirrors the live cart
    /// (lines + total, welcome text when empty).</summary>
    private void UpdateCustomerDisplay(decimal total, string currency)
    {
        try
        {
            var termDef = PosTermRepo.FindByCode(_terminal);
            if (termDef is not { CustomerDisplayEnabled: true })
            {
                _customerDisplay?.Close();
                _customerDisplay = null;
                return;
            }
            if (_customerDisplay is null)
            {
                _customerDisplay = new PosCdW(Local("CustomerDisplay", "Customer display"));
                _customerDisplay.Closed += (_, _) => _customerDisplay = null;
                _customerDisplay.PlaceOnCustomerScreen();
                _customerDisplay.Show();
            }
            var lines = string.Join("\n", _cart.Select(x =>
                $"{x.Name}  x{x.Qty:N3}  {x.Total:N2}"));
            if (_cart.Count > 0)
            {
                // The customer sees the same named taxes and
                // discount the cashier sees, not only a total.
                var summary = new List<string>
                {
                    $"{Local("Subtotal", "Subtotal")}: {_cart.Sum(x => x.Subtotal):N2} {currency}"
                };
                var billDiscount = BillDiscountValue();
                if (billDiscount > 0)
                    summary.Add($"{Local("BillDiscount", "Bill discount")}: -{billDiscount:N2} {currency}");
                var breakdown = TaxBreakdownText(currency);
                if (breakdown.Length > 0) summary.Add(breakdown);
                lines += "\n" + string.Join("\n", summary);
            }
            _customerDisplay.ShowCart(
                _cart.Count == 0
                    ? termDef.CustomerDisplayText ?? CurrentCompanyDisplay
                    : CurrentCompanyDisplay,
                lines,
                $"{total:N2} {currency}");
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosWin.UpdateCustomerDisplay");
        }
    }

    /// <summary>Persists the live cart (migration 159) so reopening
    /// the till restores this sale with its idempotency key. An
    /// empty cart clears the draft. A persistence failure is
    /// reported centrally once per window and never blocks selling:
    /// the in-memory cart and the posting idempotency key still
    /// protect this attempt; only crash recovery is degraded.</summary>
    private void SaveCartDraft()
    {
        if (!_draftReady) return;
        try
        {
            if (_cart.Count == 0)
            {
                if (!_draftPersisted) return;
                PosCartDraftStore.Clear(_terminal, CurrentUserId);
                _draftPersisted = false;
                return;
            }
            PosCartDraftStore.Save(_terminal, CurrentUserId, new PosCartDraft(
                _cartKey, _partyId, _partyCode, _partyName,
                CoCcy.Code(), BillDiscountValue(), _selectedPaymentMethod,
                _cart.Select(x => new PosCartDraftLine(
                    x.ItemId, x.Code, x.Name, x.Unit, x.Qty, x.Price,
                    x.DiscountPct, x.TaxRate, x.TaxCode, x.TaxCalculationMode)).ToList()));
            _draftPersisted = true;
        }
        catch (Exception ex)
        {
            if (_draftSaveFailed) return;
            _draftSaveFailed = true;
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosWin.SaveCartDraft");
        }
    }

    /// <summary>Restores the persisted cart draft (migration 159)
    /// on open: same lines, customer, bill discount, payment method
    /// and — critically — the same idempotency key, so completing a
    /// cart that was interrupted after posting returns the original
    /// sale instead of posting a second one.</summary>
    private void RestoreCartDraft()
    {
        try
        {
            if (_cart.Count > 0) return;
            var draft = PosCartDraftStore.Load(_terminal, CurrentUserId);
            if (draft is null) return;
            _draftPersisted = true;
            foreach (var line in draft.Lines)
                _cart.Add(new PosLine
                {
                    ItemId = line.ItemId, Code = line.ItemCode, Name = line.Description,
                    Unit = line.Unit, Qty = line.Qty, Price = line.UnitPrice,
                    DiscountPct = line.DiscountPct, TaxRate = line.TaxRate,
                    TaxCode = line.TaxCode, TaxCalculationMode = line.TaxCalculationMode
                });
            _cartKey = draft.IdempotencyKey;
            _partyId = draft.PartyId; _partyCode = draft.PartyCode; _partyName = draft.PartyName;
            _customerCode.Text = _partyCode; _customerName.Text = _partyName;
            ResetBillDiscount();
            _billDiscount.Text = draft.BillDiscount.ToString(CultureInfo.InvariantCulture);
            if (!string.IsNullOrWhiteSpace(draft.PaymentMethodCode)
                && _paymentMethods.Any(m => string.Equals(m.Code, draft.PaymentMethodCode, StringComparison.OrdinalIgnoreCase)))
            {
                _selectedPaymentMethod = draft.PaymentMethodCode;
                UpdatePaymentButtons();
            }
            UpdateTotals();
            SetStatus(Local("StatusCartRestored", "Unfinished sale restored."));
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosWin.RestoreCartDraft");
        }
    }

    // ---- Global Information Window provider (INFO_WINDOW_STUDY) ----
    // The selected cart line's item, in the context of THIS sale:
    // the attached customer (last-price-to-this-customer), the active
    // warehouse, and the cart's pending-out quantity for the item
    // converted to base units through the card's unit equivalents —
    // the projected balance Phenix shows. When any line's unit cannot
    // be resolved to an equivalent, the projection is omitted rather
    // than approximated.

    public InfoRef? CurrentInfoRef
        => _grid.SelectedItem is PosLine line && line.ItemId is > 0
            ? new InfoRef(InfoKind.Item, Id: line.ItemId)
            : null;

    public InfoContext? CurrentInfoContext
    {
        get
        {
            decimal? pendingOut = null;
            if (_grid.SelectedItem is PosLine selected && selected.ItemId is > 0)
            {
                var total = 0m;
                var resolved = true;
                foreach (var line in _cart)
                {
                    if (line.ItemId != selected.ItemId)
                        continue;
                    var factor = UnitFactor(selected.ItemId.Value, line.Unit);
                    if (factor is null) { resolved = false; break; }
                    total += line.Qty * factor.Value;
                }
                if (resolved && total != 0m)
                    pendingOut = total;
            }
            return new InfoContext(
                PartyLedgerId: _partyId,
                PartyKind: _partyId is > 0 ? "C" : null,
                WarehouseId: _activeWarehouseId,
                PendingOutQty: pendingOut);
        }
    }

    /// <summary>Base-unit equivalent of one unit of the item
    /// (the units grid's equivalent relative to the FIRST unit), or null
    /// when the unit name is not on the card.</summary>
    private static decimal? UnitFactor(long itemId, string unit)
    {
        if (string.IsNullOrWhiteSpace(unit))
            return 1m;
        var item = MatRepo.LoadById(itemId, false);
        if (item is null)
            return null;
        // Unlimited units (owner 2026-12-18): unit 20 resolves
        // exactly like unit 2.
        foreach (var row in MatRepo.UnitsOf(item))
        {
            if (string.Equals(row.UnitName.Trim(), unit.Trim(), StringComparison.OrdinalIgnoreCase))
                return row.Factor is > 0m ? row.Factor.Value : 1m;
        }
        if (!string.IsNullOrWhiteSpace(item.DefaultUnit)
            && string.Equals(item.DefaultUnit.Trim(), unit.Trim(), StringComparison.OrdinalIgnoreCase))
            return 1m;
        return null;
    }

    // ---- Build POS 066: session, customer, products, hold/recall, return ----

    private async System.Threading.Tasks.Task InitSessionAsync()
    {
        try
        {
            var service = AppHost.Pos;
            if (service is null) { _sessionLabel.Text = Local("NoSession", "NO SESSION"); return; }
            var settings = await service.GetSettingsAsync(CurrentCompanyCode);
            _settings = settings;
            _terminal = _definedTerminalCode ?? settings.DefaultTerminalCode ?? "T1";
            _session = await service.GetOpenSessionAsync(CurrentCompanyCode, _terminal);
            var terminalWarehouseId = await service.GetTerminalWarehouseIdAsync(CurrentCompanyCode, _terminal);
            _activeWarehouseId = _session?.WarehouseId ?? terminalWarehouseId ?? settings.DefaultWarehouseId;
            _sessionLabel.Text = _session is null
                ? $"{Local("NoSession", "NO SESSION")} · {_terminal}"
                : $"{_session.SessionNo} · {_terminal} · {_session.Cashier}";
            if (_session is null && !settings.AllowSessionless)
                SetStatus(Local("StatusOpenSessionFirst", "Open a POS session before selling (Session button)."), true);
            // L6/L7 terminal surface: payment buttons from the
            // POS-enabled methods, the task rail and the touch
            // settings from this terminal's configuration.
            RefreshInvoiceNo();
            BuildPaymentButtons(await service.GetPosPaymentMethodsAsync(CurrentCompanyCode));
            BuildTaskRail(await service.GetTerminalTasksAsync(CurrentCompanyCode, _terminal, CurrentUserId));
            _touch = await service.GetTerminalTouchAsync(CurrentCompanyCode, _terminal);
            // Touch/field options + customized assortment from the
            // terminal definition (migration 191).
            _assignedItems = PosTermRepo.LoadTerminalItems(_terminal);
            if (_customerRow is not null)
                _customerRow.Visibility = _touch.ShowCustomerField ? Visibility.Visible : Visibility.Collapsed;
            _customerMeta.Visibility = _touch.ShowCustomerField ? Visibility.Visible : Visibility.Collapsed;
            _repLabel.Visibility = _touch.ShowRepField ? Visibility.Visible : Visibility.Collapsed;
            if (_chooseRepButton is not null)
                _chooseRepButton.Visibility = _touch.ShowRepField ? Visibility.Visible : Visibility.Collapsed;
            if (_discountRow is not null)
                _discountRow.Visibility = _touch.ShowDiscountField ? Visibility.Visible : Visibility.Collapsed;
            if (!_touch.TouchEnabled)
                _productCard.Visibility = Visibility.Collapsed;
            // Protection-screen options from the terminal
            // definition (migration 190): disabled hides the
            // command; auto-lock minutes raise it when idle.
            var terminalDef = PosTermRepo.FindByCode(_terminal);
            _protectionEnabled = terminalDef?.ProtectionEnabled ?? true;
            _protectionAutoLockMinutes = terminalDef?.ProtectionAutoLockMinutes ?? 0;
            if (_protectionButton is not null)
                _protectionButton.Visibility = _protectionEnabled ? Visibility.Visible : Visibility.Collapsed;
            _lastActivityMs = AppClock.MonotonicMs;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosWin.InitSessionAsync");
        }
    }

    /// <summary>The document kind this terminal's sales post as
    /// (P4 binding): SAL when the terminal definition binds the
    /// sales-invoice type, otherwise the POS sale kind.</summary>
    private InvDocKind TerminalSaleKind()
    {
        try
        {
            var terminal = PosTermRepo.FindByCode(_terminal);
            return string.Equals(terminal?.SalesDocKind, "SAL", StringComparison.OrdinalIgnoreCase)
                ? InvDocKind.SalesInvoice
                : InvDocKind.PosSale;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosWin.TerminalSaleKind");
            return InvDocKind.PosSale;
        }
    }

    private void ResolveCustomer()
    {
        var code = _customerCode.Text.Trim();
        if (code.Length == 0)
        {
            _partyId = null; _partyCode = string.Empty; _partyName = string.Empty;
            _customerName.Text = Local("WalkIn", "Walk-in");
            _ = RefreshCustomerMetaAsync();
            RepriceCart();
            SaveCartDraft();
            return;
        }
        (long? Id, string Name)? found;
        try
        {
            found = TaxSvc.ResolveParty(code, customer: true);
        }
        catch (InvalidOperationException ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosWin.ResolveCustomer");
            // W1: blacklisted customer — clear rejection at POS too.
            _partyId = null; _partyCode = string.Empty; _partyName = string.Empty;
            _customerName.Text = ex.Message;
            RepriceCart();
            return;
        }
        if (found is null)
        {
            _partyId = null; _partyCode = string.Empty; _partyName = string.Empty;
            _customerName.Text = Local("CustomerNotFoundShort", "Customer not found");
            RepriceCart();
            return;
        }
        // Terminal customer-group scope (P4): when the terminal
        // definition scopes a customer group, a typed customer
        // outside it is not accepted at this till (the terminal's
        // own default customer is exempt).
        try
        {
            var terminal = PosTermRepo.FindByCode(_terminal);
            if (!string.IsNullOrWhiteSpace(terminal?.CustomerGroupCode)
                && !string.Equals(code, terminal.DefaultCustomerCode, StringComparison.OrdinalIgnoreCase))
            {
                var group = PosTermRepo.PartyGroupCodeOf(code);
                if (!string.Equals(group, terminal.CustomerGroupCode, StringComparison.OrdinalIgnoreCase))
                {
                    _partyId = null; _partyCode = string.Empty; _partyName = string.Empty;
                    _customerName.Text = Local("CustomerOutsideTerminalGroup", "This customer is outside the terminal's customer group.");
                    RepriceCart();
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosWin.ResolveCustomerGroupScope");
            _partyId = null; _partyCode = string.Empty; _partyName = string.Empty;
            _customerName.Text = Local("CustomerOutsideTerminalGroup", "This customer is outside the terminal's customer group.");
            RepriceCart();
            return;
        }
        _partyId = found.Value.Id; _partyCode = code; _partyName = found.Value.Name;
        _customerName.Text = found.Value.Name;
        _ = RefreshCustomerMetaAsync();
        RepriceCart();
        SaveCartDraft();
    }

    /// <summary>Edit-time hygiene only (W9): out-of-range discount
    /// percentages are clamped while typing. AUTHORITY is no longer
    /// decided here — the numeric cashier limit + supervisor override
    /// gate runs at checkout (PosDiscountMath / PosDiscountGuard,
    /// migration 104), so a cashier may enter a discount and have a
    /// supervisor approve it, instead of the value being silently
    /// zeroed (the pre-W9 behaviour).</summary>
    private void RepriceCart()
    {
        foreach (var line in _cart)
            ApplyResolvedPricing(line);
        ClampDiscountValues();
        UpdateTotals();
    }

    private void ClampDiscountValues()
    {
        foreach (var line in _cart)
            if (line.DiscountPct < 0 || line.DiscountPct > 100) line.DiscountPct = 0;
        _grid.Items.Refresh();
    }

    private void ApplyResolvedPricing(PosLine line)
    {
        if (line.ItemId is not long itemId || itemId <= 0
            || string.IsNullOrWhiteSpace(line.Code) || line.Qty <= 0)
            return;
        var resolution = TaxSvc.ResolveSalesPrice(_partyCode, itemId, line.Code, line.Qty, line.Unit,
            channel: "POS",
            documentLines: _cart.Where(x => x.ItemId is > 0)
                .Select(x => (x.ItemId!.Value, x.Qty)).ToList());
        line.AutoPromotionDiscountPct = resolution?.DiscountPct ?? 0m;
        if (!line.PriceManual && resolution is not null && line.Price <= 0 && resolution.Price > 0)
            line.Price = resolution.Price;
        line.DiscountPct = resolution?.PromotionExclusive == true ? line.AutoPromotionDiscountPct : Math.Max(line.ManualDiscountPct, line.AutoPromotionDiscountPct);
    }

    /// <summary>The W9 discount-authority gate, run at checkout:
    /// measures the cart's discount (PosDiscountMath), resolves the
    /// cashier's ceiling (0 without POS.DISCOUNT.OVERRIDE, else the
    /// configured numeric limit, else uncapped), and — when the
    /// discount exceeds the ceiling — asks a supervisor to approve.
    /// Returns the approval to audit after posting, or null when no
    /// approval is needed. Blocked = true when the cashier must not
    /// proceed (over the ceiling, no supervisor approval).</summary>
    private async System.Threading.Tasks.Task<(PosDiscountApproval? Approval, bool Blocked)> DiscountGateAsync()
    {
        var measurement = ShouTech.Domain.Entities.PosDiscountMath.Measure(
            _cart.Select(x => (x.Qty, x.Price,
                x.ManualDiscountPct > x.AutoPromotionDiscountPct ? x.ManualDiscountPct : 0m)), BillDiscountValue());
        if (!measurement.HasDiscount) return (null, false);
        decimal? limit = null;
        var service = AppHost.Pos;
        if (service is not null)
            limit = await service.GetDiscountLimitPctAsync(CurrentCompanyCode, CurrentUserId);
        var ceiling = ShouTech.Domain.Entities.PosDiscountMath.Ceiling(
            AppHost.Permissions.Has(PermCat.Pos.DiscountOverride), limit);
        if (!ShouTech.Domain.Entities.PosDiscountMath.RequiresOverride(measurement, ceiling)) return (null, false);
        var supervisor = AskSupervisorOverride(measurement, ceiling);
        if (supervisor is null)
        {
            SetStatus(Local("StatusDiscountLimitBlocked", "The discount exceeds your limit and no supervisor approved it."), true);
            return (null, true);
        }
        return (new PosDiscountApproval(CurrentUserId, supervisor, ceiling, measurement), false);
    }

    /// <summary>The supervisor approval prompt: the supervisor's own
    /// username + password, verified by PosDiscountGuard (their
    /// credentials are checked, never stored; the till session does
    /// not change hands). Returns the supervisor's username.</summary>
    private string? AskSupervisorOverride(ShouTech.Domain.Entities.PosDiscountMath.Measurement measurement, decimal ceiling)
    {
        var dlg = new Window
        {
            Title = Local("SupervisorTitle", "Supervisor approval"), Width = 460, Height = 300,
            MinWidth = 420, MinHeight = 280, Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, FlowDirection = FlowDirection,
            Background = ShouTech.App.Services.VisuId.ResolveBrushResource("SurfaceBrush", "#FFFFFF")
        };
        var layout = new StackPanel { Margin = new Thickness(16) };
        layout.Children.Add(new TextBlock
        {
            Text = $"{Local("SupervisorExplain", "This discount exceeds the cashier limit.")}\n{Local("Discount", "Discount")}: {measurement.BindingPct:N2}% · {Local("Limit", "Limit")}: {ceiling:N2}%",
            TextWrapping = TextWrapping.Wrap, Foreground = Ink, Margin = new Thickness(0, 0, 0, 12)
        });
        var userBox = new TextBox { Height = 34, Margin = new Thickness(0, 0, 0, 8) };
        var passBox = new PasswordBox { Height = 34, Margin = new Thickness(0, 0, 0, 12) };
        layout.Children.Add(new TextBlock { Text = Local("SupervisorUser", "Supervisor user"), Foreground = Muted });
        layout.Children.Add(userBox);
        layout.Children.Add(new TextBlock { Text = Local("SupervisorPassword", "Supervisor password"), Foreground = Muted });
        layout.Children.Add(passBox);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        FlowAlign.End(buttons);
        var ok = MakeButton(Local("Approve", "Approve"), Teal, ShouTech.App.Services.VisuId.ResolveBrushResource("TextOnDarkBrush", "#FFFFFF"), 110, 38);
        var cancel = MakeButton(Local("Cancel", "Cancel"), ShouTech.App.Services.VisuId.ResolveBrushResource("PosRemoveBackgroundBrush", "#EEF3F5"), Ink, 90, 38);
        cancel.Margin = new Thickness(8, 0, 0, 0);
        string? approvedBy = null;
        cancel.Click += (_, _) => dlg.Close();
        ok.Click += (_, _) =>
        {
            try
            {
                if (PosDiscountGuard.VerifySupervisor(userBox.Text.Trim(), passBox.Password))
                {
                    approvedBy = userBox.Text.Trim();
                    dlg.DialogResult = true;
                    dlg.Close();
                }
                else
                    SetStatus(Local("StatusSupervisorDenied", "Supervisor approval failed: the user is not authorized or the password is wrong."), true);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosWin.AskSupervisorOverride");
                SetStatus(ex.Message, true);
            }
        };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        layout.Children.Add(buttons);
        dlg.Content = layout;
        dlg.ShowDialog();
        return approvedBy;
    }

    private async System.Threading.Tasks.Task ToggleProductsAsync()
    {
        if (_productCard.Visibility == Visibility.Visible)
        {
            _productCard.Visibility = Visibility.Collapsed;
            return;
        }
        await ShowProductsAsync(null);
    }

    private async System.Threading.Tasks.Task ShowSearchResultsAsync(string term)
    {
        await ShowProductsAsync(term);
        SetStatus(Local("StatusPickProduct", "Pick the product from the results, or scan its barcode."));
    }

    private async System.Threading.Tasks.Task ShowProductsAsync(string? term, bool servicesOnly = false)
    {
        if (!_touch.TouchEnabled)
        {
            _productCard.Visibility = Visibility.Collapsed;
            return;
        }
        _productSearchTerm = term;
        _servicesOnly = servicesOnly;
        try
        {
            var service = AppHost.Pos;
            if (service is null) return;
            var found = await service.SearchProductsAsync(CurrentCompanyCode, term, _activeWarehouseId, servicesOnly ? 200 : 48);
            var products = servicesOnly ? found.Where(x => x.IsService).Take(48).ToList() : found.ToList();
            // Customized assortment: the browse strip shows only
            // the items assigned to this point; typed search
            // still reaches the whole catalog.
            if (string.IsNullOrWhiteSpace(term) && !servicesOnly && _assignedItems.Count > 0)
                products = products
                    .Where(x => _assignedItems.Contains(x.Code, StringComparer.OrdinalIgnoreCase))
                    .OrderBy(x => _assignedItems.FindIndex(c =>
                        string.Equals(c, x.Code, StringComparison.OrdinalIgnoreCase)))
                    .ToList();
            if (_touch.ShowItemGroups)
                products = products
                    .OrderBy(x => x.GroupCode ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(x => x.Code, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            if (servicesOnly && products.Count == 0)
                SetStatus(Local("StatusNoServices", "No service items are defined."), true);
            _productStrip.Children.Clear();
            string? currentGroup = null;
            foreach (var product in products)
            {
                if (_touch.ShowItemGroups
                    && !string.Equals(currentGroup, product.GroupCode ?? string.Empty, StringComparison.OrdinalIgnoreCase))
                {
                    currentGroup = product.GroupCode ?? string.Empty;
                    _productStrip.Children.Add(new Border
                    {
                        Background = Ink,
                        CornerRadius = new CornerRadius(6),
                        Padding = new Thickness(10, 6, 10, 6),
                        Margin = new Thickness(0, 0, 8, 8),
                        Child = new TextBlock
                        {
                            Text = currentGroup.Length == 0 ? Local("Products", "Products") : currentGroup,
                            FontWeight = FontWeights.Bold,
                            Foreground = ShouTech.App.Services.VisuId.ResolveBrushResource("TextOnDarkBrush", "#FFFFFF")
                        }
                    });
                }
                var content = new StackPanel { Width = Math.Max(60, _touch.ProductButtonWidth - 8) };
                if (_touch.ShowProductImages && !string.IsNullOrWhiteSpace(product.ImagePath) && System.IO.File.Exists(product.ImagePath))
                {
                    try
                    {
                        var image = new System.Windows.Media.Imaging.BitmapImage(new Uri(product.ImagePath));
                        content.Children.Add(new Image { Source = image, Height = 44, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 0, 4) });
                    }
                    catch (Exception exImg)
                    {
                        AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exImg, "PosWin.ShowProductsAsync.Image");
                    }
                }
                content.Children.Add(new TextBlock { Text = product.Name, FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(12), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                content.Children.Add(new TextBlock { Text = $"{product.Price:N2}", FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(12), Foreground = Muted });
                if (_touch.ShowProductStock)
                {
                    content.Children.Add(new TextBlock { Text = $"{Local("StockOnHand", "On hand")}: {product.OnHandQty:N3}  |  {Local("StockReserved", "Reserved")}: {product.ReservedQty:N3}", FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(10), Foreground = Muted, TextWrapping = TextWrapping.Wrap });
                    content.Children.Add(new TextBlock { Text = $"{Local("StockAvailable", "Available")}: {product.SellableQty:N3}", FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(11), FontWeight = FontWeights.Bold, Foreground = product.SellableQty > 0 ? Teal : Brushes.IndianRed });
                }
                var button = MakeButton("", ShouTech.App.Services.VisuId.ResolveBrushResource("PosButtonBackgroundBrush", "#F4F7F8"), Ink, _touch.ProductButtonWidth, _touch.ProductButtonHeight);
                button.Content = content;
                button.Margin = new Thickness(0, 0, 8, 8);
                var captured = product;
                button.Click += (_, _) => AddProduct(captured);
                _productStrip.Children.Add(button);
            }
            _productCard.Visibility = products.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (products.Count >= 48)
                SetStatus(Local("ProductsCapped", "Showing the first 48 products — type part of the name or scan the barcode to narrow the list."));
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosWin.ShowProductsAsync");
        }
    }

    private void AddProduct(ShouTech.Domain.Entities.PosProduct product)
    {
        var existing = _cart.FirstOrDefault(x => x.ItemId == product.ItemId
            && string.Equals(x.Unit, product.Unit, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            existing.Qty += 1;
            existing.AvailableQty = product.SellableQty;
            ApplyResolvedPricing(existing);
        }
        else
        {
            // W7a: same resolver consultation as the scan path.
            var resolution = TaxSvc.ResolveSalesPrice(_partyCode, product.ItemId, product.Code, 1, product.Unit);
            var tax = TaxSvc.ResolveRateForItem(product.TaxRate, TaxSvc.GetDefaultProgramCode(), AppClock.Today);
            existing = new PosLine { ItemId = product.ItemId, Code = product.Code, Name = product.Name, Unit = product.Unit, Price = resolution is not null && resolution.Price > 0 ? resolution.Price : product.Price, DiscountPct = resolution?.DiscountPct ?? 0m, AutoPromotionDiscountPct = resolution?.DiscountPct ?? 0m, TaxRate = tax.Rate, TaxCode = tax.Code, TaxCalculationMode = tax.CalculationMode, Qty = 1, AvailableQty = product.SellableQty };
            _cart.Add(existing);
            ApplyResolvedPricing(existing);
        }
        UpdateTotals();
        SelectGridRow(_grid, existing);
        SetStatus($"Added {product.Name} to the sale.");
        _scan.Focus();
    }

    private async System.Threading.Tasks.Task HoldBillAsync()
    {
        try
        {
            if (!AppHost.Permissions.Has(PermCat.Pos.HoldManage)) { SetStatus(Local("StatusHoldDenied", "Holding bills needs the POS hold permission."), true); return; }
            if (_cart.Count == 0) { SetStatus("Add at least one item before continuing.", true); return; }
            var service = AppHost.Pos ?? throw new InvalidOperationException(Local("ServiceUnavailable", "POS service unavailable."));
            var bill = new ShouTech.Domain.Entities.PosHeldBill
            {
                SessionId = _session?.Id,
                Cashier = CurrentUserDisplay,
                PartyId = _partyId, PartyCode = _partyCode, PartyName = _partyName,
                CurrencyCode = CoCcy.Code(),
                BillDiscount = BillDiscountValue(),
                Lines = _cart.Select(x => new ShouTech.Domain.Entities.PosHeldLine
                {
                    ItemId = x.ItemId, ItemCode = x.Code, Description = x.Name, Unit = x.Unit,
                    Qty = x.Qty, UnitPrice = x.Price, DiscountPct = x.DiscountPct, TaxRate = x.TaxRate
                }).ToList()
            };
            var held = await service.HoldBillAsync(CurrentCompanyCode, bill, CurrentUserId);
            _cart.Clear();
            _cartKey = PosPosting.NewIdempotencyKey();
            ResetBillDiscount();
            UpdateTotals();
            SetStatus($"{Local("StatusBillHeld", "Bill held")}: {held.HeldNo}");
            _scan.Focus();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosWin.HoldBillAsync");
            SetStatus(ex.Message, true);
        }
    }

    private async System.Threading.Tasks.Task RecallHeldAsync()
    {
        try
        {
            if (!AppHost.Permissions.Has(PermCat.Pos.HoldManage)) { SetStatus(Local("StatusHoldDenied", "Holding bills needs the POS hold permission."), true); return; }
            var service = AppHost.Pos ?? throw new InvalidOperationException(Local("ServiceUnavailable", "POS service unavailable."));
            var held = await service.GetHeldBillsAsync(CurrentCompanyCode);
            if (held.Count == 0) { SetStatus(Local("StatusNoHeldBills", "No held bills.")); return; }
            var dlg = new Window { Title = Local("RecallTitle", "Recall held bill"), Width = 640, Height = 400, MinWidth = 480, MinHeight = 300, Owner = this, WindowStartupLocation = WindowStartupLocation.CenterScreen, FlowDirection = FlowDirection, Background = ShouTech.App.Services.VisuId.ResolveBrushResource("SurfaceBrush", "#FFFFFF") };
            var layout = new DockPanel { Margin = new Thickness(12) };
            var grid = new DataGrid { AutoGenerateColumns = false, CanUserAddRows = false, IsReadOnly = true, ItemsSource = held, Margin = new Thickness(0, 0, 0, 10) };
            GridEngine.ApplyStandard(grid);
            var numericStyle = TryFindResource("VisuDataGridNumericCellStyle") as Style ?? F2Ui.CenterAlignStyle;
            grid.Columns.Add(new DataGridTextColumn { Header = Local("HeldNo", "Held no"), Binding = new System.Windows.Data.Binding(nameof(ShouTech.Domain.Entities.PosHeldBill.HeldNo)), Width = 120 });
            grid.Columns.Add(new DataGridTextColumn { Header = Local("HeldCustomer", "Customer"), Binding = new System.Windows.Data.Binding(nameof(ShouTech.Domain.Entities.PosHeldBill.PartyName)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            grid.Columns.Add(new DataGridTextColumn { Header = Local("HeldTotal", "Total"), Binding = new System.Windows.Data.Binding(nameof(ShouTech.Domain.Entities.PosHeldBill.GrandTotal)) { StringFormat = "N2" }, Width = 110, ElementStyle = numericStyle });
            layout.Children.Add(grid);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            FlowAlign.End(buttons);
            DockPanel.SetDock(buttons, Dock.Bottom);
            var ok = MakeButton(Local("Recall", "Recall"), Teal, ShouTech.App.Services.VisuId.ResolveBrushResource("TextOnDarkBrush", "#FFFFFF"), 100, 38);
            var cancel = MakeButton(Local("Cancel", "Cancel"), ShouTech.App.Services.VisuId.ResolveBrushResource("PosRemoveBackgroundBrush", "#EEF3F5"), Ink, 90, 38);
            cancel.Margin = new Thickness(8, 0, 0, 0);
            cancel.Click += (_, _) => dlg.Close();
            ok.Click += async (_, _) =>
            {
                if (grid.SelectedItem is not ShouTech.Domain.Entities.PosHeldBill chosen) return;
                if (_cart.Count > 0 && !DlgSvc.ConfirmWarning(this, Local("RecallReplaceCart", "Recalling this bill replaces the current cart. Continue?"), Title))
                    return;
                try
                {
                    var recalled = await service.RecallHeldBillAsync(CurrentCompanyCode, chosen.Id, CurrentUserId);
                    _cart.Clear();
                    _cartKey = PosPosting.NewIdempotencyKey();
                    foreach (var line in recalled.Lines)
                    {
                        var tax = TaxSvc.ResolveRateForItem(line.TaxRate, TaxSvc.GetDefaultProgramCode(), AppClock.Today);
                        _cart.Add(new PosLine { ItemId = line.ItemId, Code = line.ItemCode ?? string.Empty, Name = line.Description, Unit = line.Unit ?? string.Empty, Qty = line.Qty, Price = line.UnitPrice, DiscountPct = line.DiscountPct, ManualDiscountPct = line.DiscountPct, TaxRate = tax.Rate, TaxCode = tax.Code, TaxCalculationMode = tax.CalculationMode });
                    }
                    ResetBillDiscount();
                    _billDiscount.Text = recalled.BillDiscount.ToString(CultureInfo.InvariantCulture);
                    _partyId = recalled.PartyId; _partyCode = recalled.PartyCode ?? string.Empty; _partyName = recalled.PartyName ?? string.Empty;
                    _customerCode.Text = _partyCode; _customerName.Text = _partyName;
                    UpdateTotals();
                    SetStatus($"{Local("StatusBillRecalled", "Bill recalled")}: {recalled.HeldNo}");
                    dlg.DialogResult = true; dlg.Close();
                }
                catch (Exception ex)
                {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosWin.RecallHeldAsync");
                    MessageBox.Show(dlg, ex.Message, dlg.Title, MessageBoxButton.OK, MessageBoxImage.Error);
                }
            };
            buttons.Children.Add(ok); buttons.Children.Add(cancel);
            layout.Children.Add(buttons);
            dlg.Content = layout;
            dlg.ShowDialog();
            _scan.Focus();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosWin.RecallHeldAsync");
            SetStatus(ex.Message, true);
        }
    }

    private void OpenReturn()
    {
        ShouTech.App.Services.WindowActivator.ShowModeless(new PosReturnWin(_session?.Id), this, () => _scan.Focus());
    }

    private static int? KeyToDigit(Key key)
    {
        var code = (int)key;
        var d0 = (int)Key.D0;
        var n0 = (int)Key.NumPad0;
        if (code >= d0 && code <= d0 + 9) return code - d0;
        if (code >= n0 && code <= n0 + 9) return code - n0;
        return null;
    }

    private void StartShortcutCommand(char command)
    {
        _shortcutCommand = command;
        _shortcutDigits = string.Empty;
        _shortcutHint.Text = command switch
        {
            '*' => Local("HintQtyCommand",
                "Quantity: type a number, then Enter (Esc to cancel)."),
            '/' => Local("HintUnitCommand",
                "Unit: type the unit number, then Enter — Enter alone opens the unit list (Esc to cancel)."),
            _ => Local("HintPriceCommand",
                "Unit price: type a number, then Enter (Esc to cancel).")
        };
        _scan.Focus();
    }

    private void UpdateShortcutHint() => _shortcutHint.Text =
        $"{_shortcutCommand}{_shortcutDigits}  — " +
        Local("HintOperatorApply", "press Enter to apply, Esc to cancel");

    private void ApplyShortcutCommand()
    {
        var command = _shortcutCommand;
        _shortcutCommand = null;
        var raw = _shortcutDigits;
        _shortcutDigits = string.Empty;
        _shortcutHint.Text = string.Empty;
        if (_grid.SelectedItem is not PosLine line)
        { SetStatus(Local("StatusSelectLine", "Select an item line first."), true); return; }
        // "/" then Enter with no number opens the unit list.
        if (command == '/' && raw.Length == 0)
        { OpenUnitChooser(); return; }
        if (command is not ('*' or '+' or '/') ||
            !ShouTech.App.Interaction.PosOperator.TryValue(
                command.Value, raw, out var value))
        {
            SetStatus(Local("StatusOperatorInvalid",
                "Enter a valid positive quantity, non-negative price, or unit number."), true);
            _scan.Focus();
            return;
        }
        var totalBefore = CartTotal();
        var qtyBefore = line.Qty;
        var priceBefore = line.Price;
        if (command == '*')
        {
            if (!AppHost.Permissions.Has(PermCat.Pos.QuantityOverride))
            { SetStatus(Local("StatusQtyDenied", "Changing quantity needs the POS quantity override permission."), true); _scan.Focus(); return; }
            line.Qty = value;
        }
        else if (command == '+')
        {
            // Price edits are an override: the till's price comes
            // from the item card unless the cashier holds
            // POS.PRICE.OVERRIDE (checked again here in case the
            // session changed while typing).
            if (!AppHost.Permissions.Has(PermCat.Pos.PriceOverride))
            { SetStatus(Local("StatusPriceDenied", "Price changes need the POS price override permission."), true); _scan.Focus(); return; }
            line.Price = value;
            line.PriceManual = true; // free (0) or paid service price stays
        }
        else
        {
            // Unit by number in the item's own unit list.
            var units = UnitsForLine(line);
            var index = (int)value - 1;
            if (index < 0 || index >= units.Count)
            {
                SetStatus(LocalF("StatusUnitNumberInvalid",
                    "This item has {0} unit(s); choose a number between 1 and {0}.",
                    units.Count), true);
                _scan.Focus();
                return;
            }
            ApplyChosenUnit(line, units[index]);
            return;
        }
        _grid.Items.Refresh();
        ClampDiscountValues();
        UpdateTotals();
        RecordActivity(command == '*'
                ? ShouTech.Domain.Entities.PosActivityTypes.QuantityChange
                : ShouTech.Domain.Entities.PosActivityTypes.PriceChange,
            line,
            (command == '*' ? qtyBefore : priceBefore).ToString(CultureInfo.InvariantCulture),
            value.ToString(CultureInfo.InvariantCulture), totalBefore);
        SetStatus(command == '*'
            ? LocalF("StatusQtySet", "Quantity set to {0} for {1}.", value, line.Name)
            : LocalF("StatusPriceSet", "Unit price set to {0:N2} for {1}.", value, line.Name));
        _grid.SelectedItem = line;
        _scan.Focus();
    }

    /// <summary>The item's units from the one central list
    /// (MatRepo.UnitsOf merges the mirror barcode/price columns
    /// into units_json), so the till never misses a unit the
    /// item card shows.</summary>
    private static List<MatUnitRow> UnitsForLine(PosLine line)
    {
        if (line.ItemId is not long itemId)
            return new List<MatUnitRow>();
        var item = MatRepo.LoadById(itemId);
        return item is null
            ? new List<MatUnitRow>()
            : MatRepo.UnitsOf(item)
                .Where(u => !string.IsNullOrWhiteSpace(u.UnitName))
                .ToList();
    }

    // Default POS unit: the card sales unit, else its default
    // unit; every unit stays choosable in the unit chooser.
    private static string? SalePriorityUnit(long itemId, string scannedCode,
        string matchedUnit)
    {
        var item = MatRepo.LoadById(itemId);
        if (item is null)
            return null;
        // Scanned/typed unit barcode: that unit (and its price,
        // already on the match) wins over the basic-unit
        // default.
        var barcodeUnit = MatRepo.UnitsOf(item).FirstOrDefault(unit =>
            string.Equals(unit.Barcode?.Trim(), scannedCode.Trim(),
                StringComparison.OrdinalIgnoreCase));
        if (barcodeUnit is not null
            && string.Equals(barcodeUnit.UnitName.Trim(), matchedUnit?.Trim(),
                StringComparison.OrdinalIgnoreCase))
            return null;
        return MatRepo.MarkedUnit(item, salesSide: true)
            ?? (!string.IsNullOrWhiteSpace(item.SalesUnit)
                ? item.SalesUnit
                : item.DefaultUnit);
    }

    private void OpenUnitChooser()
    {
        if (_grid.SelectedItem is not PosLine line)
        { SetStatus(Local("StatusSelectLine", "Select an item line first."), true); return; }
        if (line.ItemId is not long)
        { SetStatus(Local("StatusNoItemId", "The selected item has no valid identifier."), true); return; }

        try
        {
            // Every unit stays choosable here, from the central
            // unit list the item card itself reads.
            var units = UnitsForLine(line);
            if (units.Count == 0)
            { SetStatus(Local("StatusNoUnits", "No units are configured for this item."), true); return; }

            var dlg = new Window { Title = Local("UnitChooserTitle", "Choose item unit"), Width = 520, Height = 360, MinWidth = 420, MinHeight = 260, Owner = this, WindowStartupLocation = WindowStartupLocation.CenterScreen, ResizeMode = ResizeMode.CanResize, Background = ShouTech.App.Services.VisuId.ResolveBrushResource("SurfaceBrush", "#FFFFFF"), FlowDirection = FlowDirection };
            var layout = new DockPanel { Margin = new Thickness(14) };
            var prompt = new TextBlock { Text = $"{Local("ChooseUnitFor", "Select a unit for")} {line.Name}", FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(15), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10) };
            DockPanel.SetDock(prompt, Dock.Top); layout.Children.Add(prompt);
            var grid = new DataGrid { AutoGenerateColumns = false, CanUserAddRows = false, IsReadOnly = true, ItemsSource = units, Margin = new Thickness(0, 0, 0, 10) };
            GridEngine.ApplyStandard(grid);
            var numericStyle = TryFindResource("VisuDataGridNumericCellStyle") as Style ?? F2Ui.CenterAlignStyle;
            grid.Columns.Add(new DataGridTextColumn { Header = Local("Unit", "Unit"), Binding = new System.Windows.Data.Binding(nameof(MatUnitRow.UnitName)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            grid.Columns.Add(new DataGridTextColumn { Header = Local("Equivalent", "Equivalent"), Binding = new System.Windows.Data.Binding(nameof(MatUnitRow.Factor)) { StringFormat = "N3" }, Width = 110, ElementStyle = numericStyle });
            grid.Columns.Add(new DataGridTextColumn { Header = Local("UnitPrice", "Unit price"), Binding = new System.Windows.Data.Binding(nameof(MatUnitRow.PriceSale)) { StringFormat = "N2" }, Width = 110, ElementStyle = numericStyle });
            grid.MouseDoubleClick += (_, _) => { if (grid.SelectedItem is MatUnitRow chosen) { ApplyChosenUnit(line, chosen); dlg.DialogResult = true; dlg.Close(); } };
            DockPanel.SetDock(grid, Dock.Top); layout.Children.Add(grid);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            FlowAlign.End(buttons);
            var ok = MakeButton(Local("UseUnit", "Use unit"), Teal, ShouTech.App.Services.VisuId.ResolveBrushResource("TextOnDarkBrush", "#FFFFFF"), 100, 36);
            ok.Click += (_, _) => { if (grid.SelectedItem is MatUnitRow chosen) { ApplyChosenUnit(line, chosen); dlg.DialogResult = true; dlg.Close(); } };
            var cancel = MakeButton(Local("Cancel", "Cancel"), ShouTech.App.Services.VisuId.ResolveBrushResource("PosRemoveBackgroundBrush", "#EEF3F5"), Ink, 90, 36); cancel.Margin = new Thickness(8, 0, 0, 0); cancel.Click += (_, _) => dlg.Close();
            buttons.Children.Add(ok); buttons.Children.Add(cancel); DockPanel.SetDock(buttons, Dock.Bottom); layout.Children.Add(buttons);
            dlg.Content = layout;
            grid.SelectedIndex = Math.Max(0, units.FindIndex(u => string.Equals(u.UnitName, line.Unit, StringComparison.OrdinalIgnoreCase)));
            ok.IsDefault = true; cancel.IsCancel = true;
            dlg.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape) { dlg.Close(); e.Handled = true; }
                else if (e.Key == Key.Enter
                    && Keyboard.FocusedElement is not Button
                    && grid.SelectedItem is MatUnitRow chosen)
                { ApplyChosenUnit(line, chosen); dlg.DialogResult = true; dlg.Close(); e.Handled = true; }
            };
            dlg.ShowDialog();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosWin.OpenUnitChooser");
            LogPosEvent($"Unit chooser failed for item '{line.Code}': {ex.GetType().Name}: {ex.Message}");
            SetStatus(Local("StatusUnitsLoadFailed", "Unable to load units for the selected item. See application log."), true);
        }
    }

    private void ApplyChosenUnit(PosLine line, MatUnitRow unit)
    {
        var totalBefore = CartTotal();
        var unitBefore = line.Unit;
        line.Unit = unit.UnitName;
        // Changing the unit takes that unit's own card price; a
        // manual "+" price belonged to the previous unit, so it
        // does not silently carry over.
        if (unit.PriceSale.HasValue && unit.PriceSale.Value >= 0)
        {
            line.Price = unit.PriceSale.Value;
            line.PriceManual = false;
        }
        _grid.Items.Refresh();
        ClampDiscountValues();
        UpdateTotals();
        RecordActivity(ShouTech.Domain.Entities.PosActivityTypes.UnitChange,
            line, unitBefore, line.Unit, totalBefore);
        SetStatus(LocalF("StatusUnitSelected",
            "Unit '{0}' selected for {1}.", unit.UnitName, line.Name));
        _grid.SelectedItem = line;
        _scan.Focus();
    }

    private static void LogPosEvent(string message)
    {
        try
        {
            var logFile =
                AppHost.Logging?.LogFilePath ??
                Path.Combine(
                    LogServ.ResolveLogDirectory(),
                    LogServ.OperationalLogFileName);
            Directory.CreateDirectory(Path.GetDirectoryName(logFile)!);
            File.AppendAllText(logFile, $"[{AppClock.LocalNow:yyyy-MM-dd HH:mm:ss.fff}] [POS] {message}{Environment.NewLine}");
        }
        catch (Exception exL466)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL466, "PosWin.LogPosEvent");
        }
    }

    protected override void ApplyLocalizedText()
    {
        Title = Local("Title", "ShouTech | Point of Sale");
        // The cashier UI is built in code, so localize its visual text nodes and grid headers
        // whenever the active language changes; BaseWin applies RTL/LTR to the whole window.
        var map = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["POINT OF SALE"] = Local("Subtitle", "POINT OF SALE"), ["READY TO SCAN"] = Local("Ready", "READY TO SCAN"),
            ["F2 Scan   ·   3*code = qty 3   ·   F6 Total   ·   F12 Checkout"] = Local("Hotkeys", "F2 Scan   ·   3*code = qty 3   ·   F6 Total   ·   F12 Checkout"),
            ["Add item"] = Local("AddItem", "Add item"), ["Current sale"] = Local("CurrentSale", "Current sale"),
            ["Remove selected"] = Local("RemoveSelected", "Remove selected"), ["CODE"] = Local("Code", "CODE"), ["UNIT"] = Local("Unit", "UNIT"),
            ["PRODUCT"] = Local("Product", "PRODUCT"), ["STOCK"] = Local("Stock", "STOCK"), ["QTY"] = Local("Qty", "QTY"), ["PRICE"] = Local("Price", "PRICE"),
            ["TAX"] = Local("Tax", "TAX"), ["LINE TOTAL"] = Local("LineTotal", "LINE TOTAL"),
            ["Order summary"] = Local("OrderSummary", "Order summary"), ["Review totals before checkout"] = Local("ReviewTotals", "Review totals before checkout"),
            ["Subtotal"] = Local("Subtotal", "Subtotal"), ["Tax"] = Local("Tax", "Tax"), ["TOTAL DUE"] = Local("TotalDue", "TOTAL DUE"),
            ["PAYMENT METHOD"] = Local("PaymentMethod", "PAYMENT METHOD"), ["CASHIER SHORTCUTS"] = Local("Shortcuts", "CASHIER SHORTCUTS"),
            ["Clear sale"] = Local("ClearSale", "Clear sale"), ["Review and complete sale  →"] = Local("ReviewCheckout", "Review and complete sale  →"),
            ["Cash"] = Local("Cash", "Cash"), ["Credit"] = Local("Credit", "Credit"), ["K-Net"] = Local("KNet", "K-Net"), ["Visa"] = Local("Visa", "Visa"),
            ["DISC %"] = Local("DiscPct", "DISC %"), ["Bill discount"] = Local("BillDiscount", "Bill discount"), ["CUSTOMER"] = Local("Customer", "CUSTOMER"),
            ["Products"] = Local("Products", "Products"), ["Session"] = Local("Session", "Session"), ["Hold bill"] = Local("HoldBill", "Hold bill"),
            ["Recall held"] = Local("RecallHeld", "Recall held"), ["POS return"] = Local("ReturnButton", "POS return"),
            ["F2  Focus barcode field\n3*code + Enter  Add 3 of an item (any quantity)\n/  Choose item unit\n* number + Enter  Set selected quantity\n+ number + Enter  Set selected unit price\nF6  Total / split payment\nDelete  Remove selected line\nEsc  Clear typed text, then current sale"] = Local("ShortcutDetails", "F2  Focus barcode field\n3*code + Enter  Add 3 of an item (any quantity)\n/  Choose item unit\n* number + Enter  Set selected quantity\n+ number + Enter  Set selected unit price\nF6  Total / split payment\nDelete  Remove selected line\nEsc  Clear typed text, then current sale")
        };
        LocalizeTree(Content as DependencyObject, map);
        foreach (var apply in _localizedActions) apply();
        UpdateRepLabel();
        UpdateTotals();
        _closeButton.Content = T("Common.Close");
        BuildTaskRail(_terminalTasks.Count > 0 ? _terminalTasks : DefaultTerminalTasks());
        UpdatePaymentButtons();
        _grid.FlowDirection = FlowDirection;
        _scan.ToolTip = Local("ScanTip", "Scan barcode or enter item code or name, then press Enter (F2 to focus). Tip: 3*code adds 3 at once");
        RefreshContextStatus();
    }

    private static string Local(string key, string fallback)
    {
        var value = T("POS." + key);
        return string.IsNullOrWhiteSpace(value) || value == "POS." + key ? fallback : value;
    }

    private static readonly ConcurrentDictionary<string, CompositeFormat>
        LocalFormats = new();

    private static string LocalF(string key, string fallback,
        params object?[] args)
    {
        var format = LocalFormats.GetOrAdd(Local(key, fallback),
            static value => CompositeFormat.Parse(value));
        return string.Format(CultureInfo.CurrentCulture, format, args);
    }

    private void LocalizeTree(DependencyObject? node, Dictionary<string, string> map)
    {
        if (node == null) return;
        if (node is TextBlock tb)
        {
            if (tb.Tag is not string original) { original = tb.Text; tb.Tag = original; }
            if (map.TryGetValue(original, out var translated)) tb.Text = translated;
        }
        if (node is Button b && b != null && b.Content is string content)
        {
            if (b.Tag is not string original) { original = content; b.Tag = original; }
            if (map.TryGetValue(original, out var translated)) b.Content = translated;
        }
        if (node is DataGrid dg)
            foreach (var col in dg.Columns)
            {
                if (!_columnOriginalHeaders.TryGetValue(col, out var header)) { header = Convert.ToString(col.Header, CultureInfo.InvariantCulture) ?? string.Empty; _columnOriginalHeaders[col] = header; }
                if (map.TryGetValue(header, out var translated)) col.Header = translated;
            }
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) LocalizeTree(VisualTreeHelper.GetChild(node, i), map);
    }

    private void RefreshContextStatus()
    {
        _statusUser.Text = $"{Local("StatusUser", "User")}: {CurrentUserDisplay}";
        _statusCompany.Text = $"{Local("StatusCompany", "Company")}: {CurrentCompanyDisplay} ({AppState.CurrentCompanyCode ?? "-"})";
        _statusDatabase.Text = $"{Local("StatusDatabase", "Database")}: {GetDatabaseDisplayName()}";
        _statusClock.Text = AppClock.LocalNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture);
    }

    private static string GetDatabaseDisplayName()
    {
        try
        {
            var cs = DatabaseRuntime.GetConnectionString();
            if (string.IsNullOrWhiteSpace(cs)) return "-";
            var builder = new DbConnectionStringBuilder { ConnectionString = cs };
            foreach (var key in new[] { "Data Source", "DataSource", "Filename", "Host", "Server", "Initial Catalog", "Database" })
                if (builder.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(Convert.ToString(value, CultureInfo.InvariantCulture)))
                    return Convert.ToString(value, CultureInfo.InvariantCulture) ?? "-";
            return DatabaseRuntime.GetProvider();
        }
        catch (Exception exL548) {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL548, "PosWin.GetDatabaseDisplayName"); return DatabaseRuntime.GetProvider(); }
    }

    private void ChangeSelectedQty(int delta)
    {
        if (!AppHost.Permissions.Has(PermCat.Pos.QuantityOverride))
        { SetStatus(Local("StatusQtyDenied", "Changing quantity needs the POS quantity override permission."), true); return; }
        if (_grid.SelectedItem is not PosLine line) return;
        var next = line.Qty + delta;
        if (next <= 0) { _cart.Remove(line); }
        else line.Qty = next;
        UpdateTotals();
    }

    /// <summary>Cancel invoice / clear sale: discarding a built
    /// sale is manager work (POS.INVOICE.DELETE, or the manager
    /// correction right) — an ordinary cashier holds the bill or
    /// calls a manager instead of silently voiding it. The reset
    /// clears lines, discount, customer, rep and tender together.</summary>
    /// <summary>POS activity audit (migration 220): records one
    /// sensitive till event with before/after values and the cart
    /// totals around it. Recording never blocks selling; a failed
    /// write is reported centrally, never silent.</summary>
    private void RecordActivity(string eventType, PosLine? line,
        string? before, string? after, decimal totalBefore, string? docNo = null)
    {
        var service = AppHost.Pos;
        if (service is null) return;
        var activity = new ShouTech.Domain.Entities.PosActivityEvent
        {
            SessionId = _session?.Id.ToString("D"),
            SessionNo = _session?.SessionNo,
            TerminalCode = _terminal,
            UserId = CurrentUserId,
            EventType = eventType,
            CartKey = _cartKey,
            DocNo = docNo,
            ItemCode = line?.Code,
            ItemName = line?.Name,
            BeforeValue = before,
            AfterValue = after,
            TotalBefore = totalBefore,
            TotalAfter = CartTotal()
        };
        _ = RecordActivityAsync(service, CurrentCompanyCode, activity);
    }

    private static async System.Threading.Tasks.Task RecordActivityAsync(
        ShouTech.Application.Services.PosService service, string companyCode,
        ShouTech.Domain.Entities.PosActivityEvent activity)
    {
        try
        {
            await service.RecordActivityAsync(companyCode, activity);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex,
                "PosWin.RecordActivity");
        }
    }

    /// <summary>One reset for every sale end (posted or cleared):
    /// cart, discount, tender, customer, sales rep, payment method
    /// and customer balances all return to walk-in defaults, so
    /// nothing of the previous customer leaks into the next sale.</summary>
    private void ResetSaleState()
    {
        _cart.Clear();
        _cartKey = PosPosting.NewIdempotencyKey();
        _billDiscount.Text = "0";
        _tenderBox.Text = "0";
        _partyId = null; _partyCode = string.Empty; _partyName = string.Empty;
        _customerCode.Text = string.Empty; _customerName.Text = string.Empty;
        _customerMeta.Text = string.Empty;
        _customerBalance = 0m; _pointsBalance = 0m;
        _salesRepName = string.Empty; UpdateRepLabel();
        _selectedPaymentMethod = _paymentMethods
            .FirstOrDefault(m => m.TenderType == ShouTech.Domain.Entities.PosTenderTypes.Cash)?.Code
            ?? "CASH";
        BuildPaymentButtons(_paymentMethods.ToList());
        UpdateTotals();
    }

    private void ClearSale()
    {
        if (_cart.Count == 0 && BillDiscountValue() == 0) return;
        if (!AppHost.Permissions.Has(PermCat.Pos.InvoiceDelete)
            && !AppHost.Permissions.Has(PermCat.Pos.InvoiceCorrect))
        {
            SetStatus(Local("StatusCancelInvoiceDenied",
                "Cancelling an invoice needs the manager permission."), true);
            _scan.Focus();
            return;
        }
        if (DlgSvc.ConfirmDestructive(this, Local("ClearSaleConfirm", "Clear all items from this sale?"), Local("ClearSale", "Clear sale"), "Common.Clear", "Clear"))
        {
            var totalBefore = CartTotal();
            var linesBefore = _cart.Count;
            ResetSaleState();
            RecordActivity(ShouTech.Domain.Entities.PosActivityTypes.SaleCleared,
                null, $"{linesBefore} line(s)", "0 line(s)", totalBefore);
            SetStatus(Local("StatusSaleCleared", "Sale cleared."));
        }
        _scan.Focus();
    }

    private void SetStatus(string message, bool error = false)
    {
        var localized = message switch
        {
            "Scan a barcode or enter an item code or name to begin." => Local("StatusScanPrompt", message),
            "Select a item line first." => Local("StatusSelectLine", message),
            "No units are configured for this item." => Local("StatusNoUnits", message),
            "Unable to load units for the selected item. See application log." => Local("StatusUnitError", message),
            "Add at least one item before continuing." => Local("StatusEmptySale", message),
            _ => message
        };
        _status.Text = localized;
        _status.Foreground = error ? Brushes.Firebrick : Muted;
    }

    private async void Checkout()
    {
        // PERM L5: completing a sale is the DOC.POS.POST action
        // (generic fallback POS.INVOICE.CREATE); the denial is
        // audited through RequireDoc's AccessDenied event.
        if (!AppHost.Permissions.RequireDoc(PermCat.Documents.PosPost, PermCat.Pos.InvoiceCreate, "SALES", "POS"))
        { SetStatus(Local("StatusPostDenied", "Completing a sale needs the POS post permission."), true); return; }
        _grid.CommitEdit(DataGridEditingUnit.Cell, true);
        _grid.CommitEdit(DataGridEditingUnit.Row, true);
        if (_cart.Count == 0) { SetStatus("Add at least one item before continuing.", true); _scan.Focus(); return; }
        var invalid = _cart.FirstOrDefault(x => x.Qty <= 0 || x.Price < 0 || x.TaxRate < 0 || x.DiscountPct < 0 || x.DiscountPct > 100);
        if (invalid is not null)
        {
            SetStatus($"Check quantity, price, or tax for '{invalid.Name}'. Quantity must be greater than zero.", true);
            _grid.SelectedItem = invalid; _grid.ScrollIntoView(invalid); _grid.Focus(); return;
        }
        ClampDiscountValues();
        ResolveCustomer();
        if (_customerCode.Text.Trim().Length > 0 && _partyId is null)
        { SetStatus(Local("CustomerNotFoundShort", "Customer not found"), true); return; }

        // Discount-authority gate (W9, migration 104): the numeric
        // cashier limit binds here; above it a supervisor must have
        // approved, and the approval is audited by PosCheckoutWin
        // once the sale it approved has posted.
        PosDiscountApproval? discountApproval = null;
        try
        {
            var gate = await DiscountGateAsync();
            if (gate.Blocked) { _scan.Focus(); return; }
            discountApproval = gate.Approval;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosWin.Checkout.DiscountGate");
            SetStatus(ex.Message, true);
            return;
        }

        // Session gate (Build POS 066): the sale belongs to the open
        // session; without one, only an explicitly enabled session-less
        // mode + the bypass permission lets it through (PosService
        // throws POS-1001 / POS-1010 otherwise, and InvRepo re-checks
        // inside the posting transaction).
        Guid? sessionId = _session?.Id;
        string? sessionNo = _session?.SessionNo;
        if (_session is null)
        {
            try
            {
                var service = AppHost.Pos ?? throw new InvalidOperationException(Local("ServiceUnavailable", "POS service unavailable."));
                var allowed = await service.RequireSessionForSaleAsync(CurrentCompanyCode, _terminal,
                    AppHost.Permissions.Has(PermCat.Pos.SessionBypass));
                sessionId = allowed?.Id; sessionNo = allowed?.SessionNo;
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.PosNoOpenSession, ex, "PosWin.Checkout.SessionGate");
                SetStatus(ex.Message, true);
                return;
            }
        }

        if (_activeWarehouseId is not int warehouseId)
        {
            SetStatus(Local("WarehouseRequired", "Configure a warehouse for this POS terminal before selling."), true);
            return;
        }
        var doc = BuildCurrentDoc(InvRepo.NextDocNo(TerminalSaleKind()), warehouseId, sessionNo);
        var checkout = new PosCheckoutWin(doc, sessionId, sessionNo, _selectedPaymentMethod, discountApproval,
            initialCashTendered: TenderedValue() > 0 ? TenderedValue() : null,
            terminalCode: _terminal)
        {
            Owner = Owner ?? this,
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        if (checkout.ShowDialog() == true)
        {
            var termDef = PosTermRepo.FindByCode(_terminal);
            string? drawerFailure = null;
            if (_selectedPaymentMethod.Equals("Cash", StringComparison.OrdinalIgnoreCase)
                && (termDef?.OpenDrawerOnCash ?? true))
            {
                var kicked = CashDrawerService.TryOpenDrawer(
                    termDef?.DrawerName ?? termDef?.PrinterName,
                    out var kickMessage);
                RecordActivity(
                    ShouTech.Domain.Entities.PosActivityTypes.DrawerOpened,
                    null, "CashSale",
                    kicked ? "Opened" : kickMessage, CartTotal(),
                    checkout.PostedDoc?.DocNo);
                if (!kicked) drawerFailure = kickMessage;
            }
            _lastPostedDocId = checkout.PostedDoc?.DocId;
            var postedTotal = CartTotal();
            var postedDocNo = checkout.PostedDoc?.DocNo;
            var changeDue = checkout.ChangeDue;
            ResetSaleState();
            // Customer display keeps the posted total and change
            // until the next sale's first line replaces it.
            if (_customerDisplay is not null)
                _customerDisplay.ShowCart(
                    CurrentCompanyDisplay,
                    changeDue > 0
                        ? $"{Local("Change", "Change")}: {changeDue:N2}"
                        : string.Empty,
                    $"{postedTotal:N2} {CoCcy.Pick(_session?.CurrencyCode)}");
            RecordActivity(ShouTech.Domain.Entities.PosActivityTypes.SalePosted,
                null, null, postedDocNo, postedTotal, postedDocNo);
            RefreshInvoiceNo();
            // A failed drawer kick stays visible; it is never
            // overwritten by the posted-sale message.
            if (drawerFailure is not null)
                SetStatus(drawerFailure, true);
            else
                SetStatus(Local("StatusSalePosted", "POS sale posted."));
            if (_productCard.Visibility == Visibility.Visible)
                await ShowProductsAsync(_productSearchTerm);
            _scan.Focus();
        }
    }


    /// <summary>Builds the sale document from the live cart: the
    /// one construction checkout posts and the gift print renders,
    /// so both always describe the same sale. Checkout allocates
    /// the real number; gift print previews it without allocating.</summary>
    private InvDoc BuildCurrentDoc(string docNo, int? warehouseId = null, string? sessionNo = null)
    {
        var saleKind = TerminalSaleKind();
        var taxProgram = TaxSvc.GetDefaultProgramCode();
        return new InvDoc
        {
            Kind = saleKind,
            DocNo = docNo,
            DocDate = AppClock.Today,
            PartyId = _partyId,
            PartyCode = _partyCode,
            PartyName = _partyName,
            SalesRepName = _salesRepName,
            WarehouseId = warehouseId ?? _activeWarehouseId ?? 0,
            CurrencyCode = _session?.CurrencyCode
                ?? PosTermRepo.FindByCode(_terminal)?.CurrencyCode
                ?? CoCcy.Code(),
            TaxProgramCode = taxProgram,
            TaxCode = TaxSvc.GetDefaultCode(taxProgram, AppClock.Today),
            DefaultTaxRate = TaxSvc.GetDefaultRate(taxProgram, AppClock.Today),
            LinesDiscountAmount = BillDiscountValue(),
            PosIdempotencyKey = _cartKey,
            Notes = $"POS sale {AppClock.LocalNow:yyyy-MM-dd HH:mm:ss}; user: {CurrentUserDisplay}; company: {CurrentCompanyDisplay} ({AppState.CurrentCompanyCode ?? ""}); session: {sessionNo ?? _session?.SessionNo ?? "session-less"}; terminal: {_terminal}.",
            Lines = _cart.Select((x, i) => new InvLine
            {
                LineNo = i + 1, ItemId = x.ItemId, ItemCode = x.Code, Description = x.Name,
                Unit = x.Unit, Qty = x.Qty, UnitPrice = x.Price, DiscountPct = x.DiscountPct,
                TaxRate = x.TaxRate,
                TaxCode = !string.IsNullOrWhiteSpace(x.TaxCode) ? x.TaxCode : TaxSvc.GetCodeForRate(x.TaxRate, taxProgram, AppClock.Today),
                TaxCalculationMode = x.TaxCalculationMode,
                WarehouseId = warehouseId ?? _activeWarehouseId ?? 0
            }).ToList()
        };
    }

    private sealed class PosLine
    {
        public int LineNo { get; set; }
        public long? ItemId { get; set; }
        public string Code { get; set; } = "";
        public string Name { get; set; } = "";
        public string Unit { get; set; } = "";
        public decimal Qty { get; set; }
        public decimal Price { get; set; }
        public decimal DiscountPct { get; set; }
        public decimal ManualDiscountPct { get; set; }
        public decimal AutoPromotionDiscountPct { get; set; }
        public decimal TaxRate { get; set; }
        public string TaxCode { get; set; } = "";
        public string TaxCalculationMode { get; set; } = "Exclusive";
        public decimal? AvailableQty { get; set; }
        public bool PriceManual { get; set; }
        private decimal EnteredAmount => Qty * Price * (1m - DiscountPct / 100m);
        public decimal Subtotal => TaxRate > 0 && string.Equals(TaxCalculationMode, "Inclusive", StringComparison.OrdinalIgnoreCase)
            ? EnteredAmount / (1m + TaxRate / 100m)
            : EnteredAmount;
        public decimal TaxAmount => TaxRate > 0 && string.Equals(TaxCalculationMode, "Inclusive", StringComparison.OrdinalIgnoreCase)
            ? EnteredAmount - Subtotal
            : Subtotal * TaxRate / 100m;
        public decimal Total => Subtotal + TaxAmount;
    }
}
