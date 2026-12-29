using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Globalization;
using System.Collections.Generic;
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
    private readonly DataGrid _grid = new() { AutoGenerateColumns = false, CanUserAddRows = false, HeadersVisibility = DataGridHeadersVisibility.Column, SelectionMode = DataGridSelectionMode.Single, SelectionUnit = DataGridSelectionUnit.FullRow };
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
    private string? _receiptPrinterName;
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
    private readonly TextBlock _discountLabel = new() { FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(13), Foreground = Muted };
    private readonly WrapPanel _productStrip = new() { Orientation = Orientation.Horizontal };
    private readonly Border _productCard = new() { Background = ShouTech.App.Services.VisuId.ResolveBrushResource("SurfaceBrush", "#FFFFFF"), BorderBrush = PosBorderBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(10), Margin = new Thickness(0, 0, 0, 14), Visibility = Visibility.Collapsed, MaxHeight = 190 };
    private char? _shortcutCommand;
    private string _shortcutDigits = string.Empty;
    private readonly TextBlock _shortcutHint = new() { FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(12), Foreground = Muted };
    private readonly TextBlock _statusUser = new() { FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(12), Foreground = Muted };
    private readonly TextBlock _statusCompany = new() { FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(12), Foreground = Muted };
    private readonly TextBlock _statusDatabase = new() { FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(12), Foreground = Muted };
    private readonly TextBlock _statusClock = new() { FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(12), Foreground = Muted };
    private readonly DispatcherTimer _clockTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private string _clockFormat = "yyyy-MM-dd HH:mm:ss";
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
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        var userPreferences = UsrPref.Load();
        _clockFormat = $"{userPreferences.DateFormat} {userPreferences.TimeFormat}";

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
        _clockTimer.Tick += (_, _) => _statusClock.Text = DateTime.Now.ToString(_clockFormat, CultureInfo.CurrentCulture);
        _clockTimer.Start();
        Closed += (_, _) => _clockTimer.Stop();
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
            var digit = KeyToDigit(e.Key);
            if (digit.HasValue) { _shortcutDigits += digit.Value; UpdateShortcutHint(); e.Handled = true; return; }
            if (e.Key is Key.OemPeriod or Key.Decimal)
            {
                if (!_shortcutDigits.Contains('.')) _shortcutDigits += '.';
                UpdateShortcutHint(); e.Handled = true; return;
            }
            // Do not let unrelated keys accidentally alter the selected line.
            return;
        }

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

        // Slash opens the unit chooser immediately. Asterisk and plus start numeric commands.
        if (e.Key == Key.Oem2 && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true; OpenUnitChooser(); return;
        }
        if ((e.Key == Key.Multiply || (e.Key == Key.D8 && Keyboard.Modifiers == ModifierKeys.Shift)) && _grid.SelectedItem is PosLine)
        {
            StartShortcutCommand('*'); e.Handled = true; return;
        }
        if ((e.Key == Key.Add || e.Key == Key.OemPlus && Keyboard.Modifiers == ModifierKeys.Shift) && _grid.SelectedItem is PosLine)
        {
            StartShortcutCommand('+'); e.Handled = true; return;
        }

        if (e.Key == Key.F2) { _scan.Focus(); _scan.SelectAll(); e.Handled = true; }
        else if (e.Key == Key.Delete && _grid.SelectedItem is PosLine selected)
        {
            LogPosActivity("POS_LINE_REMOVED",
                $"Action=RemoveSelectedLine; MaterialId={selected.MaterialId}; MaterialCode={selected.Code}; MaterialName={selected.Name}; Unit={selected.Unit}; Quantity={selected.Qty}; UnitPrice={selected.Price}; CustomerCode={_partyCode}; Reason=DeleteKey");
            _cart.Remove(selected);
            UpdateTotals();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _cart.Count > 0)
        {
            if (DlgSvc.ConfirmDestructive(this, Local("ClearSaleConfirm", "Clear all items from this sale?"), Local("ClearSale", "Clear sale"), "Common.Clear", "Clear"))
            { _cart.Clear(); _cartKey = PosPosting.NewIdempotencyKey(); UpdateTotals(); }
            e.Handled = true;
        }
        else if (e.Key == Key.F12) { Checkout(); e.Handled = true; }
        else if (e.Key == Key.Add && Keyboard.Modifiers == ModifierKeys.Control) { ChangeSelectedQty(1); e.Handled = true; }
        else if (e.Key == Key.Subtract && Keyboard.Modifiers == ModifierKeys.Control) { ChangeSelectedQty(-1); e.Handled = true; }
    }

    private void BuildUi()
    {
        var root = new Grid { Margin = new Thickness(18) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Header: brand, clear instructions, and barcode-first workflow.
        var header = new Border { Background = ShouTech.App.Services.VisuId.ResolveBrushResource("SurfaceBrush", "#FFFFFF"), BorderBrush = PosBorderBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(18), Margin = new Thickness(0, 0, 0, 14) };
        var headerGrid = new Grid();
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Step 12: brand sizes to content so the scan field keeps room at the minimum width
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var brand = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        brand.Children.Add(new TextBlock { Text = "SHOUTECH", FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(22), FontWeight = FontWeights.ExtraBold, Foreground = Ink });
        brand.Children.Add(new TextBlock { Text = "POINT OF SALE", FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(11), FontWeight = FontWeights.Bold, Foreground = Teal, Margin = new Thickness(1, 1, 0, 0) });
        Grid.SetColumn(brand, 0); headerGrid.Children.Add(brand);

        _scan.ToolTip = Local("ScanTip", "Scan barcode or enter item code or name, then press Enter (F2 to focus)");
        _scan.KeyDown += (_, e) => { if (e.Key == Key.Enter) { AddScannedItem(); e.Handled = true; } };
        var scanPanel = new Grid { VerticalAlignment = VerticalAlignment.Center };
        scanPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        scanPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        scanPanel.Children.Add(_scan);
        var add = MakeButton("Add item", Teal, ShouTech.App.Services.VisuId.ResolveBrushResource("TextOnDarkBrush", "#FFFFFF"), 112, 48);
        add.Margin = new Thickness(8, 0, 0, 0); add.Click += (_, _) => AddScannedItem(); Grid.SetColumn(add, 1); scanPanel.Children.Add(add);
        Grid.SetColumn(scanPanel, 1); headerGrid.Children.Add(scanPanel);

        var shortcut = new StackPanel { Margin = new Thickness(18, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        FlowAlign.End(shortcut);
        FlowAlign.End(_sessionLabel);
        shortcut.Children.Add(_sessionLabel);
        var readyLabel = new TextBlock { Text = "READY TO SCAN", FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(11), FontWeight = FontWeights.Bold, Foreground = Teal };
        FlowAlign.End(readyLabel);
        shortcut.Children.Add(readyLabel);
        shortcut.Children.Add(new TextBlock { Text = "F2 Scan   ·   F12 Checkout", FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(12), Foreground = Muted, Margin = new Thickness(0, 5, 0, 0) });
        Grid.SetColumn(shortcut, 2); headerGrid.Children.Add(shortcut);
        header.Child = headerGrid; Grid.SetRow(header, 0); root.Children.Add(header);

        var commandBar = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        var barcodeButton = MakeButton("Print barcode", ShouTech.App.Services.VisuId.ResolveBrushResource("PosButtonBackgroundBrush", "#F4F7F8"), Ink, double.NaN, 38);
        var drawerButton = MakeButton("Open cash drawer", ShouTech.App.Services.VisuId.ResolveBrushResource("PosButtonBackgroundBrush", "#F4F7F8"), Ink, double.NaN, 38);
        var customerButton = MakeButton("Select customer", ShouTech.App.Services.VisuId.ResolveBrushResource("PosButtonBackgroundBrush", "#F4F7F8"), Ink, double.NaN, 38);
        var returnButton = MakeButton(TaskCaption(ShouTech.Domain.Entities.PosTaskOperations.PosReturn), ShouTech.App.Services.VisuId.ResolveBrushResource("PosButtonBackgroundBrush", "#F4F7F8"), Ink, double.NaN, 38);
        var invoiceButton = MakeButton("Find POS invoice", ShouTech.App.Services.VisuId.ResolveBrushResource("PosButtonBackgroundBrush", "#F4F7F8"), Ink, double.NaN, 38);
        foreach (var button in new[] { barcodeButton, drawerButton, customerButton, returnButton, invoiceButton })
            button.Margin = new Thickness(0, 0, 6, 0);
        barcodeButton.Click += (_, _) =>
        {
            LogPosActivity(SecurityAuditLog.PosActivityBarcodeOpened, "Action=OpenBarcodeTool");
            new BarWin { Owner = this }.ShowDialog();
        };
        drawerButton.Click += (_, _) =>
        {
            var opened = CashDrawerService.TryOpenDrawer(out var message);
            LogPosActivity(SecurityAuditLog.PosActivityDrawerOpened, $"Action=OpenCashDrawer; Success={opened}; Message={message}");
            SetStatus(message, !opened);
        };
        customerButton.Click += (_, _) => ContextSearch.Party(
            this,
            ShouTech.Domain.Entities.PartyKinds.Customer,
            _customerCode.Text,
            party =>
            {
                _customerCode.Text = party.Code;
                ResolveCustomer();
                LogPosActivity(SecurityAuditLog.PosActivityCustomerSelected,
                    $"Action=SelectCustomer; PartyId={_partyId}; PartyCode={_partyCode}; PartyName={_partyName}");
                PublishInfoSelection();
            });
        returnButton.Click += (_, _) =>
        {
            LogPosActivity(SecurityAuditLog.PosActivityReturnOpened, "Action=OpenPOSReturn");
            OpenReturn();
        };
        invoiceButton.Click += (_, _) =>
        {
            var mainWindow = Owner as MWin ??
                System.Windows.Application.Current?.Windows.OfType<MWin>()
                    .Where(window => window.IsLoaded && window.IsVisible)
                    .OrderByDescending(window => window.IsActive)
                    .FirstOrDefault();
            LogPosActivity(SecurityAuditLog.PosActivityInvoiceLookupOpened,
                $"Action=OpenInvoiceHistory; ManagerShellAvailable={mainWindow is { IsLoaded: true, IsVisible: true }}");
            new PosInvoiceLookupWin(mainWindow) { Owner = this }.ShowDialog();
        };
        Grid.SetRow(commandBar, 1);
        foreach (var button in new[] { barcodeButton, drawerButton, customerButton, returnButton, invoiceButton })
            commandBar.Children.Add(button);
        root.Children.Add(commandBar);

        // Touch product strip (Build POS 066): product buttons built
        // from the materials' own data; shown for browsing and for
        // name-search results, hidden while scanning.
        _productCard.Child = new ScrollViewer { Content = _productStrip, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetRow(_productCard, 2); root.Children.Add(_productCard);

        // Main work area: fast editable cart on the left, always-visible totals on the right.
        var body = new Grid();
        // Step 12: star split (was a fixed 320-DIP summary rail) — the
        // rail keeps its designed ~1/4 share at any width, MinWidth 250.
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 250 });
        var cartCard = new Border { Background = ShouTech.App.Services.VisuId.ResolveBrushResource("SurfaceBrush", "#FFFFFF"), BorderBrush = PosBorderBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(14), Margin = new Thickness(0, 0, 14, 0) };
        var cartLayout = new Grid();
        cartLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        cartLayout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var cartHeader = new Grid { Margin = new Thickness(2, 0, 2, 12) };
        cartHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cartHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var cartTitle = new StackPanel();
        cartTitle.Children.Add(new TextBlock { Text = "Current sale", FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(20), FontWeight = FontWeights.Bold, Foreground = Ink });
        cartTitle.Children.Add(_count);
        Grid.SetColumn(cartTitle, 0); cartHeader.Children.Add(cartTitle);
        var remove = MakeButton("Remove selected", ShouTech.App.Services.VisuId.ResolveBrushResource("PosRemoveBackgroundBrush", "#EEF3F5"), Ink, 142, 38);
        remove.Click += (_, _) =>
        {
            if (!AppHost.Permissions.Has(PermCat.Pos.ItemDelete))
            { SetStatus(Local("StatusItemDeleteDenied", "Removing a cart line needs the POS item-delete permission."), true); return; }
            if (_grid.SelectedItem is PosLine line) { _cart.Remove(line); UpdateTotals(); }
            _scan.Focus();
        };
        // The Phenix information-window button: opens the global
        // Information Window on the selected cart line's material,
        // with this sale's customer + pending quantities as context
        // (projected balance). Same surface as F9 everywhere else.
        var infoButton = MakeButton(ShouTech.App.Localization.Loc.Get("InfoWin.Title", "Information"), ShouTech.App.Services.VisuId.ResolveBrushResource("PosRemoveBackgroundBrush", "#EEF3F5"), Ink, 142, 38);
        infoButton.Margin = new Thickness(8, 0, 0, 0);
        infoButton.Click += (_, _) =>
        {
            if (CurrentInfoRef is { } reference)
                InfoWin.ShowFor(reference, CurrentInfoContext, this);
            else
                InfoWin.ShowLast(this);
        };
        var cartActions = new StackPanel { Orientation = Orientation.Horizontal };
        cartActions.Children.Add(remove);
        cartActions.Children.Add(infoButton);
        Grid.SetColumn(cartActions, 1); cartHeader.Children.Add(cartActions);
        Grid.SetRow(cartHeader, 0); cartLayout.Children.Add(cartHeader);

        _grid.ItemsSource = _cart;
        _grid.CanUserReorderColumns = false;
        _grid.SetResourceReference(StyleProperty, "VisuDataGridStyle");
        GridEngine.ApplyStandard(_grid);
        _grid.SetResourceReference(DataGrid.ColumnHeaderStyleProperty, "VisuDataGridHeaderStyle");
        _grid.SetResourceReference(DataGrid.RowStyleProperty, "VisuDataGridRowStyle");
        _grid.SetResourceReference(DataGrid.CellStyleProperty, "VisuDataGridCellStyle");
        var numericStyle = TryFindResource("VisuDataGridNumericCellStyle") as Style ?? F2Ui.CenterAlignStyle;
        _grid.Columns.Add(new DataGridTextColumn { Header = "BARCODE", Binding = new System.Windows.Data.Binding(nameof(PosLine.Code)), IsReadOnly = true, Width = 110 });
        _grid.Columns.Add(new DataGridTextColumn { Header = "PRODUCT", Binding = new System.Windows.Data.Binding(nameof(PosLine.Name)), IsReadOnly = true, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "STOCK", Binding = new System.Windows.Data.Binding(nameof(PosLine.AvailableQty)) { StringFormat = "N3", TargetNullValue = "—" }, IsReadOnly = true, Width = 78, ElementStyle = numericStyle });
        // Manual quantity edits are the sensitive override; scanning
        // still increments. Without POS.QUANTITY.OVERRIDE the column
        // is read-only.
        _grid.Columns.Add(new DataGridTextColumn { Header = "QTY", Binding = new System.Windows.Data.Binding(nameof(PosLine.Qty)) { UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged, StringFormat = "N3" }, IsReadOnly = !AppHost.Permissions.Has(PermCat.Pos.QuantityOverride), Width = 76, ElementStyle = numericStyle });
        _grid.Columns.Add(new DataGridTextColumn { Header = "PRICE", Binding = new System.Windows.Data.Binding(nameof(PosLine.Price)) { StringFormat = "N2" }, IsReadOnly = true, Width = 90, ElementStyle = numericStyle });
        _grid.Columns.Add(new DataGridTextColumn { Header = "DISC %", Binding = new System.Windows.Data.Binding(nameof(PosLine.DiscountPct)) { UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged, StringFormat = "N2" }, Width = 70, ElementStyle = numericStyle });
        _grid.Columns.Add(new DataGridTextColumn { Header = "TAX", Binding = new System.Windows.Data.Binding(nameof(PosLine.TaxAmount)) { StringFormat = "N2" }, IsReadOnly = true, Width = 80, ElementStyle = numericStyle });
        _grid.Columns.Add(new DataGridTextColumn { Header = "LINE TOTAL", Binding = new System.Windows.Data.Binding(nameof(PosLine.Total)) { StringFormat = "N2" }, IsReadOnly = true, Width = 100, ElementStyle = numericStyle });
        _grid.CellEditEnding += (_, e) => Dispatcher.BeginInvoke(new Action(() =>
        {
            if (e.Row.Item is PosLine edited)
            {
                if (e.Column.DisplayIndex == 5)
                    edited.ManualDiscountPct = edited.DiscountPct;
                if (e.Column.DisplayIndex is 3 or 5)
                    ApplyResolvedPricing(edited);
            }
            ClampDiscountValues();
            UpdateTotals();
        }));
        _grid.CurrentCellChanged += (_, _) => UpdateTotals();
        _grid.SelectionChanged += (_, _) => PublishInfoSelection();
        Grid.SetRow(_grid, 1); cartLayout.Children.Add(_grid);
        cartCard.Child = cartLayout; Grid.SetColumn(cartCard, 0); body.Children.Add(cartCard);

        var summary = new Border { Background = ShouTech.App.Services.VisuId.ResolveBrushResource("SurfaceBrush", "#FFFFFF"), BorderBrush = PosBorderBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(18) };
        var summaryLayout = new Grid();
        summaryLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        summaryLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        summaryLayout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        summaryLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var summaryTitle = new StackPanel { Margin = new Thickness(0, 0, 0, 18) };
        summaryTitle.Children.Add(new TextBlock { Text = "Order summary", FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(20), FontWeight = FontWeights.Bold, Foreground = Ink });
        summaryTitle.Children.Add(new TextBlock { Text = "Review totals before checkout", FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(12), Foreground = Muted, Margin = new Thickness(0, 4, 0, 0) });
        Grid.SetRow(summaryTitle, 0); summaryLayout.Children.Add(summaryTitle);

        var totals = new StackPanel();
        totals.Children.Add(TotalRow("Subtotal", _subtotal));
        totals.Children.Add(TotalRow("Tax", _tax));
        // Bill discount (Build POS 066): an absolute amount flowing
        // into the document's stored discount_amount — the step-5
        // stored totals carry it through GL, ledger and credit guard.
        var discountRow = new DockPanel { Margin = new Thickness(0, 0, 0, 11) };
        _discountLabel.Text = "Bill discount";
        _discountLabel.VerticalAlignment = VerticalAlignment.Center;
        discountRow.Children.Add(_discountLabel);
        FlowAlign.End(_billDiscount);
        _billDiscount.LostFocus += (_, _) => { ClampDiscountValues(); UpdateTotals(); };
        discountRow.Children.Add(_billDiscount);
        totals.Children.Add(discountRow);
        // Customer (Build POS 066): walk-in by default; a code resolves
        // on LostFocus exactly like the invoice party pattern, and the
        // named party is what checkout's on-account tender and the
        // step-4 credit guard see.
        var customerTitle = new TextBlock { Text = "CUSTOMER", FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(11), FontWeight = FontWeights.Bold, Foreground = Teal, Margin = new Thickness(0, 4, 0, 6) };
        totals.Children.Add(customerTitle);
        _customerCode.ToolTip = Local("CustomerCodeTip", "Customer code (blank = walk-in)");
        _customerCode.LostFocus += (_, _) => { ResolveCustomer(); PublishInfoSelection(); };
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
        totals.Children.Add(_customerCode);
        totals.Children.Add(_customerName);
        var rule = new Border { Height = 1, Background = PosBorderBrush, Margin = new Thickness(0, 13, 0, 13) }; totals.Children.Add(rule);
        var totalPanel = new Border { Background = Ink, CornerRadius = new CornerRadius(10), Padding = new Thickness(15, 14, 15, 15) };
        var totalLayout = new StackPanel();
        totalLayout.Children.Add(new TextBlock { Text = "TOTAL DUE", FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(11), FontWeight = FontWeights.Bold, Foreground = ShouTech.App.Services.VisuId.ResolveBrushResource("PosTotalLabelBrush", "#B9D4DC") });
        totalLayout.Children.Add(_total);
        totalLayout.Children.Add(_totalWords);
        totalPanel.Child = totalLayout; totals.Children.Add(totalPanel);

        var payTitle = new TextBlock { Text = "PAYMENT METHOD", FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(11), FontWeight = FontWeights.Bold, Foreground = Teal, Margin = new Thickness(0, 15, 0, 8) };
        totals.Children.Add(payTitle);
        _payGrid.ColumnDefinitions.Add(new ColumnDefinition()); _payGrid.ColumnDefinitions.Add(new ColumnDefinition());
        totals.Children.Add(_payGrid);
        BuildPaymentButtons(FallbackPaymentMethods());
        Grid.SetRow(totals, 1); summaryLayout.Children.Add(totals);

        var note = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 14, 0, 14) };
        note.Children.Add(new TextBlock { Text = "CASHIER SHORTCUTS", FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(11), FontWeight = FontWeights.Bold, Foreground = Teal });
        note.Children.Add(new TextBlock { Text = "F2  Focus barcode field\n/  Choose item unit\n* number + Enter  Set selected quantity\n+ number + Enter  Set selected unit price\nDelete  Remove selected line\nEsc  Clear current sale", FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(12), Foreground = Muted, LineHeight = 23, Margin = new Thickness(0, 7, 0, 0) });
        note.Children.Add(_shortcutHint);
        Grid.SetRow(note, 2); summaryLayout.Children.Add(note);

        BuildTaskRail(DefaultTerminalTasks());
        _status.Margin = new Thickness(0, 12, 0, 0); _actionsPanel.Children.Add(_status);
        Grid.SetRow(_actionsPanel, 3); summaryLayout.Children.Add(_actionsPanel);
        summary.Child = new ScrollViewer { Content = summaryLayout, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }; Grid.SetColumn(summary, 1); body.Children.Add(summary); // Step 12: rail scrolls at small heights instead of clipping the checkout actions

        Grid.SetRow(body, 3); root.Children.Add(body);

        var statusBar = new Border { Background = ShouTech.App.Services.VisuId.ResolveBrushResource("SurfaceBrush", "#FFFFFF"), BorderBrush = PosBorderBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 12, 0, 0) };
        var statusGrid = new Grid();
        statusGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        statusGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.5, GridUnitType.Star) });
        statusGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.5, GridUnitType.Star) });
        statusGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_statusUser, 0); statusGrid.Children.Add(_statusUser);
        Grid.SetColumn(_statusCompany, 1); statusGrid.Children.Add(_statusCompany);
        Grid.SetColumn(_statusDatabase, 2); statusGrid.Children.Add(_statusDatabase);
        Grid.SetColumn(_statusClock, 3); statusGrid.Children.Add(_statusClock);
        statusBar.Child = statusGrid; Grid.SetRow(statusBar, 4); root.Children.Add(statusBar);
        Content = root;
        UpdateTotals();
        ApplyLocalizedText();
    }

    private static List<ShouTech.Domain.Entities.PosPaymentMethod> FallbackPaymentMethods() => new()
    {
        new() { Code = "CASH", NameEn = "Cash", Kind = "Cash", SortOrder = 1 },
        new() { Code = "VISA", NameEn = "Visa", Kind = "Card", SortOrder = 2 },
        new() { Code = ShouTech.Domain.Entities.PosPaymentMethodMath.CreditCode, NameEn = "On account", Kind = "Other", SortOrder = 3 }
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
            var button = MakeButton(method.DisplayNameFor(AppHost.Localization.GetCurrentLanguage()), ShouTech.App.Services.VisuId.ResolveBrushResource("PosButtonBackgroundBrush", "#F4F7F8"), Ink, double.NaN, 42);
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
        var previousMethod = _selectedPaymentMethod;
        _selectedPaymentMethod = method.Code;
        UpdatePaymentButtons();
        SaveCartDraft();
        if (!string.Equals(previousMethod, method.Code, StringComparison.OrdinalIgnoreCase))
            LogPosActivity("POS_PAYMENT_METHOD_SELECTED",
                $"Action=SelectPaymentMethod; PreviousMethod={previousMethod}; NewMethod={method.Code}; CustomerCode={_partyCode}; CartTotal={_cart.Sum(line => line.LineTotal)}");
        // The drawer opens when a cash sale completes, not when
        // the Cash button is merely selected.
        SetStatus($"Payment method selected: {method.DisplayNameFor(AppHost.Localization.GetCurrentLanguage())}.");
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
        var statusIndex = _actionsPanel.Children.IndexOf(_status);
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
                    Margin = new Thickness(0, 6, 0, 4)
                });
            }
            _actionsPanel.Children.Add(MakeTaskButton(task));
        }
        if (statusIndex >= 0)
            _actionsPanel.Children.Add(_status);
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
        var caption = TaskCaption(task.OperationKey);
        var shortcut = string.IsNullOrWhiteSpace(task.Shortcut)
            ? (isCheckout ? "F12" : null)
            : task.Shortcut.Trim();
        var button = MakeButton(caption, background, foreground, double.NaN, isCheckout ? 54 : isClear ? 42 : 38);
        if (shortcut is not null)
        {
            var content = new StackPanel
            {
                Orientation = Orientation.Vertical,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            content.Children.Add(new TextBlock
            {
                Text = caption,
                FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(isCheckout ? 15 : 13),
                FontWeight = isCheckout ? FontWeights.Bold : FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            });
            content.Children.Add(new TextBlock
            {
                Text = shortcut,
                FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(10),
                FontWeight = FontWeights.SemiBold,
                Opacity = 0.78,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 2, 0, 0)
            });
            button.Content = content;
            button.ToolTip = $"{caption} ({shortcut})";
        }
        if (isCheckout)
        {
            button.FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(17);
            button.FontWeight = FontWeights.Bold;
            button.ToolTip ??= Local("ReviewCheckout", "F12 — review the selected payment method and complete this POS sale.");
        }
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Center;
        button.Margin = new Thickness(0, 0, 0, isCheckout ? 0 : 7);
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
        ShouTech.Domain.Entities.PosTaskOperations.Barcode => Local("PrintBarcode", "Print barcode"),
        ShouTech.Domain.Entities.PosTaskOperations.OpenDrawer => Local("OpenDrawer", "Open cash drawer"),
        ShouTech.Domain.Entities.PosTaskOperations.Customer => Local("SelectCustomer", "Select customer"),
        ShouTech.Domain.Entities.PosTaskOperations.InvoiceLookup => Local("FindPosInvoice", "Find POS invoice"),
        _ => operationKey
    };

    private void RunTask(string operationKey)
    {
        switch (operationKey)
        {
            case ShouTech.Domain.Entities.PosTaskOperations.Products: _ = ToggleProductsAsync(); break;
            case ShouTech.Domain.Entities.PosTaskOperations.Session:
                var win = new PosSessionWin { Owner = this }; win.ShowDialog(); _ = InitSessionAsync(); break;
            case ShouTech.Domain.Entities.PosTaskOperations.HoldBill: _ = HoldBillAsync(); break;
            case ShouTech.Domain.Entities.PosTaskOperations.RecallHeld: _ = RecallHeldAsync(); break;
            case ShouTech.Domain.Entities.PosTaskOperations.PosReturn: OpenReturn(); break;
            case ShouTech.Domain.Entities.PosTaskOperations.ClearSale: ClearSale(); break;
            case ShouTech.Domain.Entities.PosTaskOperations.Checkout: Checkout(); break;
            case ShouTech.Domain.Entities.PosTaskOperations.Barcode:
                LogPosActivity(SecurityAuditLog.PosActivityBarcodeOpened, "Action=OpenBarcodeTool; Source=TaskMenu");
                new BarWin { Owner = this }.ShowDialog();
                break;
            case ShouTech.Domain.Entities.PosTaskOperations.OpenDrawer:
                var opened = CashDrawerService.TryOpenDrawer(out var drawerMessage);
                LogPosActivity(SecurityAuditLog.PosActivityDrawerOpened, $"Action=OpenCashDrawer; Source=TaskMenu; Success={opened}; Message={drawerMessage}");
                SetStatus(drawerMessage, !opened);
                break;
            case ShouTech.Domain.Entities.PosTaskOperations.Customer:
                ContextSearch.Party(this, ShouTech.Domain.Entities.PartyKinds.Customer, _customerCode.Text, party =>
                {
                    _customerCode.Text = party.Code;
                    ResolveCustomer();
                    LogPosActivity(SecurityAuditLog.PosActivityCustomerSelected,
                        $"Action=SelectCustomer; Source=TaskMenu; PartyId={_partyId}; PartyCode={_partyCode}; PartyName={_partyName}");
                    PublishInfoSelection();
                });
                break;
            case ShouTech.Domain.Entities.PosTaskOperations.InvoiceLookup:
                var mainWindow = Owner as MWin ??
                    System.Windows.Application.Current?.Windows.OfType<MWin>()
                        .Where(window => window.IsLoaded && window.IsVisible)
                        .OrderByDescending(window => window.IsActive)
                        .FirstOrDefault();
                LogPosActivity(SecurityAuditLog.PosActivityInvoiceLookupOpened,
                    $"Action=OpenInvoiceHistory; Source=TaskMenu; ManagerShellAvailable={mainWindow is { IsLoaded: true, IsVisible: true }}");
                new PosInvoiceLookupWin(mainWindow) { Owner = this }.ShowDialog();
                break;
        }
    }

    private static StackPanel TotalRow(string label, TextBlock value)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 11) };
        row.Children.Add(new TextBlock { Text = label, FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(15), Foreground = Muted, VerticalAlignment = VerticalAlignment.Center });
        FlowAlign.End(value); row.Children.Add(value);
        return new StackPanel { Children = { row } };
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
        // embedded-weight barcode into material code + weight; the
        // weight becomes the line quantity instead of 1.
        var (code, scanQty, embeddedTotal) = TaxSvc.ParseScan(rawCode);
        var qtyDelta = scanQty ?? 1m;
        var taxProgram = TaxSvc.GetDefaultProgramCode();
        var match = TaxSvc.MatchMaterial(code, taxProgram, DateTime.Today);
        (long? Id, string Name, decimal Price, string Unit, decimal TaxRate)? material;
        try
        {
            material = match is { Kind: TaxSvc.MaterialMatchKind.Exact or TaxSvc.MaterialMatchKind.UniquePartial }
                ? (match.Id, match.Name, match.Price, match.Unit, match.TaxRate)
                : TaxSvc.ResolveMaterial(code, taxProgram, DateTime.Today);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosWin.AddScannedItem");
            LogPosEvent($"Material lookup exception. Company='{AppState.CurrentCompanyCode ?? ""}', Query='{code}', Error='{ex.GetType().Name}: {ex.Message}'.");
            _scan.Clear(); _scan.Focus(); return;
        }
        if (material is null)
        {
            // Search-by-name fallback (Build POS 066): the scan box is
            // also the search box — a miss on exact resolution runs the
            // contains-search and offers the matches as product buttons.
            LogPosEvent($"Material lookup miss. Company='{AppState.CurrentCompanyCode ?? ""}', Query='{code}'.");
            LogPosActivity(SecurityAuditLog.PosActivityItemLookupMiss, $"Action=ItemLookupMiss; Query={code}");
            _ = ShowSearchResultsAsync(code);
            _scan.Focus(); return;
        }
        // Merge by material + unit (Build POS 066): the sweep found
        // the old merge keyed on the TYPED STRING, so scanning by name
        // after scanning by code duplicated the line, and re-scanning
        // after a unit change incremented the old unit's line.
        var existing = _cart.FirstOrDefault(x => x.MaterialId == material.Value.Id
            && string.Equals(x.Unit, material.Value.Unit, StringComparison.OrdinalIgnoreCase));
        var previousQuantity = existing?.Qty ?? 0m;
        decimal? previousUnitPrice = existing?.Price;
        if (existing is not null)
        {
            existing.Qty += qtyDelta;
            ApplyResolvedPricing(existing);
        }
        else
        {
            // W7a: the till consults the ONE price resolver too
            // (walk-in sale: no party, so customer-specific rules fall
            // through to the price list / material card) — the card
            // price from ResolveMaterial is only the fallback.
            var resolution = TaxSvc.ResolveSalesPrice(_partyCode, material.Value.Id, code, qtyDelta, material.Value.Unit);
            var tax = match is { Kind: TaxSvc.MaterialMatchKind.Exact or TaxSvc.MaterialMatchKind.UniquePartial }
                ? (Rate: match.TaxRate, Code: match.TaxCode, CalculationMode: match.TaxCalculationMode)
                : TaxSvc.ResolveRateForMaterial(material.Value.TaxRate, taxProgram, DateTime.Today);
            existing = new PosLine { MaterialId = material.Value.Id, Code = code, Name = material.Value.Name, Unit = material.Value.Unit, Price = resolution is not null && resolution.Price > 0 ? resolution.Price : material.Value.Price, DiscountPct = resolution?.DiscountPct ?? 0m, AutoPromotionDiscountPct = resolution?.DiscountPct ?? 0m, TaxRate = tax.Rate, TaxCode = tax.Code, TaxCalculationMode = tax.CalculationMode, Qty = qtyDelta };
            _cart.Add(existing);
        }
        if (embeddedTotal is decimal printedTotal)
        { existing.Price = printedTotal; existing.DiscountPct = 0m; }
        _scan.Clear(); UpdateTotals(); SetStatus($"Added {material.Value.Name} to the sale.");
        LogPosActivity(SecurityAuditLog.PosActivityItemAdded,
            $"Action=AddScannedItem; MaterialId={material.Value.Id}; MaterialCode={code}; MaterialName={material.Value.Name}; Unit={material.Value.Unit}; QuantityDelta={qtyDelta}; PreviousQuantity={previousQuantity}; NewQuantity={existing.Qty}; PreviousUnitPrice={previousUnitPrice?.ToString(CultureInfo.InvariantCulture) ?? ""}; NewUnitPrice={existing.Price.ToString(CultureInfo.InvariantCulture)}; EmbeddedScaleTotal={embeddedTotal?.ToString(CultureInfo.InvariantCulture) ?? ""}; CustomerCode={_partyCode}");
        _scan.Focus();
        _ = RefreshLineStockAsync(existing, material.Value.Id, code);
    }

    private async System.Threading.Tasks.Task RefreshLineStockAsync(PosLine line, long? materialId, string lookup)
    {
        try
        {
            if (materialId is not long id) return;
            var service = AppHost.Pos;
            if (service is null) return;
            var products = await service.SearchProductsAsync(CurrentCompanyCode, lookup, _activeWarehouseId, 12);
            var product = products.FirstOrDefault(x => x.MaterialId == id);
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
        => decimal.TryParse(_billDiscount.Text, System.Globalization.NumberStyles.Number, CultureInfo.CurrentCulture, out var value) && value > 0 ? value : 0m;

    private void UpdateTotals()
    {
        var currency = _session?.CurrencyCode ?? UsrPref.Load().CurrencyCode;
        var subtotal = _cart.Sum(x => x.Subtotal);
        var tax = _cart.Sum(x => x.TaxAmount);
        var total = subtotal - BillDiscountValue() + tax;
        if (total < 0) total = 0;
        _subtotal.Text = $"{subtotal:N2} {currency}";
        _tax.Text = $"{tax:N2} {currency}";
        _total.Text = $"{total:N2} {currency}";
        // Live amount-in-words under the total (Phenix POS renders the
        // tafqeet as the bill is built). NumWords is the program's one
        // amount-in-words engine — the same wording the printed
        // documents carry (English legal wording by design).
        _totalWords.Text = _cart.Count == 0
            ? string.Empty
            : $"{ShouTech.App.Localization.Loc.Get("InfoWin.TotalWords", "Total in words")}: {NumWords.ToWords(total, currency)}";
        _count.Text = $"{_cart.Count} line(s)  ·  {_cart.Sum(x => x.Qty):N3} item(s)";
        if (_cart.Count == 0) SetStatus("Scan a barcode or enter an item code or name to begin.");
        PublishInfoSelection();
        SaveCartDraft();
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
                _session?.CurrencyCode ?? UsrPref.Load().CurrencyCode, BillDiscountValue(), _selectedPaymentMethod,
                _cart.Select(x => new PosCartDraftLine(
                    x.MaterialId, x.Code, x.Name, x.Unit, x.Qty, x.Price,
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
                    MaterialId = line.MaterialId, Code = line.MaterialCode, Name = line.Description,
                    Unit = line.Unit, Qty = line.Qty, Price = line.UnitPrice,
                    DiscountPct = line.DiscountPct, TaxRate = line.TaxRate,
                    TaxCode = line.TaxCode, TaxCalculationMode = line.TaxCalculationMode
                });
            _cartKey = draft.IdempotencyKey;
            _partyId = draft.PartyId; _partyCode = draft.PartyCode; _partyName = draft.PartyName;
            _customerCode.Text = _partyCode; _customerName.Text = _partyName;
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
    // The selected cart line's material, in the context of THIS sale:
    // the attached customer (last-price-to-this-customer), the active
    // warehouse, and the cart's pending-out quantity for the material
    // converted to base units through the card's unit equivalents —
    // the projected balance Phenix shows. When any line's unit cannot
    // be resolved to an equivalent, the projection is omitted rather
    // than approximated.

    public InfoRef? CurrentInfoRef
        => _grid.SelectedItem is PosLine line && line.MaterialId is > 0
            ? new InfoRef(InfoKind.Material, Id: line.MaterialId)
            : null;

    public InfoContext? CurrentInfoContext
    {
        get
        {
            decimal? pendingOut = null;
            if (_grid.SelectedItem is PosLine selected && selected.MaterialId is > 0)
            {
                var total = 0m;
                var resolved = true;
                foreach (var line in _cart)
                {
                    if (line.MaterialId != selected.MaterialId)
                        continue;
                    var factor = UnitFactor(selected.MaterialId.Value, line.Unit);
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

    /// <summary>Base-unit equivalent of one unit of the material
    /// (the units grid's equivalent relative to the FIRST unit), or null
    /// when the unit name is not on the card.</summary>
    private static decimal? UnitFactor(long materialId, string unit)
    {
        if (string.IsNullOrWhiteSpace(unit))
            return 1m;
        var material = MatRepo.LoadById(materialId, false);
        if (material is null)
            return null;
        (string? Name, decimal Factor)[] units =
        {
            (material.Unit1, material.Unit1Factor),
            (material.Unit2, material.Unit2Factor),
            (material.Unit3, material.Unit3Factor),
            (material.Unit4, material.Unit4Factor),
            (material.Unit5, material.Unit5Factor),
            (material.DefaultUnit, 1m)
        };
        foreach (var (name, factor) in units)
        {
            if (!string.IsNullOrWhiteSpace(name)
                && string.Equals(name.Trim(), unit.Trim(), StringComparison.OrdinalIgnoreCase))
                return factor <= 0m ? 1m : factor;
        }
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
            _terminal = _definedTerminalCode ?? settings.DefaultTerminalCode ?? "T1";
            // A terminal can override the company default receipt printer.
            // If its configured printer is unavailable, PrintSetSvc falls
            // back to the company default without interrupting posting.
            _receiptPrinterName = PosTermRepo.FindByCode(_terminal)?.PrinterName;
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
            BuildPaymentButtons(await service.GetPosPaymentMethodsAsync(CurrentCompanyCode));
            BuildTaskRail(await service.GetTerminalTasksAsync(CurrentCompanyCode, _terminal, CurrentUserId));
            _touch = await service.GetTerminalTouchAsync(CurrentCompanyCode, _terminal);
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
        if (line.MaterialId is not long materialId || materialId <= 0
            || string.IsNullOrWhiteSpace(line.Code) || line.Qty <= 0)
            return;
        // Keep the v3 pricing contract; POS group-channel and mixed-cart
        // evaluation are handled in the dedicated promotion-engine phase.
        var resolution = TaxSvc.ResolveSalesPrice(_partyCode, materialId, line.Code, line.Qty, line.Unit);
        line.AutoPromotionDiscountPct = resolution?.DiscountPct ?? 0m;
        if (resolution is not null && line.Price <= 0 && resolution.Price > 0)
            line.Price = resolution.Price;
        line.DiscountPct = Math.Max(line.ManualDiscountPct, line.AutoPromotionDiscountPct);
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
            WindowStartupLocation = WindowStartupLocation.CenterOwner, FlowDirection = FlowDirection,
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

    private async System.Threading.Tasks.Task ShowProductsAsync(string? term)
    {
        _productSearchTerm = term;
        try
        {
            var service = AppHost.Pos;
            if (service is null) return;
            var products = await service.SearchProductsAsync(CurrentCompanyCode, term, _activeWarehouseId, 48);
            _productStrip.Children.Clear();
            foreach (var product in products)
            {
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
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosWin.ShowProductsAsync");
        }
    }

    private void AddProduct(ShouTech.Domain.Entities.PosProduct product)
    {
        var line = _cart.FirstOrDefault(x => x.MaterialId == product.MaterialId
            && string.Equals(x.Unit, product.Unit, StringComparison.OrdinalIgnoreCase));
        var previousQuantity = line?.Qty ?? 0m;
        decimal? previousUnitPrice = line?.Price;
        if (line is not null)
        {
            line.Qty += 1;
            line.AvailableQty = product.SellableQty;
            ApplyResolvedPricing(line);
        }
        else
        {
            // W7a: same resolver consultation as the scan path.
            var resolution = TaxSvc.ResolveSalesPrice(_partyCode, product.MaterialId, product.Code, 1, product.Unit);
            var tax = TaxSvc.ResolveRateForMaterial(product.TaxRate, TaxSvc.GetDefaultProgramCode(), DateTime.Today);
            line = new PosLine
            {
                MaterialId = product.MaterialId,
                Code = product.Code,
                Name = product.Name,
                Unit = product.Unit,
                Price = resolution is not null && resolution.Price > 0 ? resolution.Price : product.Price,
                DiscountPct = resolution?.DiscountPct ?? 0m,
                AutoPromotionDiscountPct = resolution?.DiscountPct ?? 0m,
                TaxRate = tax.Rate,
                TaxCode = tax.Code,
                TaxCalculationMode = tax.CalculationMode,
                Qty = 1,
                AvailableQty = product.SellableQty
            };
            _cart.Add(line);
        }

        UpdateTotals();
        SetStatus($"Added {product.Name} to the sale.");
        LogPosActivity(SecurityAuditLog.PosActivityItemAdded,
            $"Action=AddTouchProduct; MaterialId={line.MaterialId}; MaterialCode={line.Code}; MaterialName={line.Name}; Unit={line.Unit}; PreviousQuantity={previousQuantity}; NewQuantity={line.Qty}; PreviousUnitPrice={previousUnitPrice?.ToString(CultureInfo.InvariantCulture) ?? ""}; NewUnitPrice={line.Price.ToString(CultureInfo.InvariantCulture)}; CustomerCode={_partyCode}");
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
                CurrencyCode = UsrPref.Load().CurrencyCode,
                BillDiscount = BillDiscountValue(),
                Lines = _cart.Select(x => new ShouTech.Domain.Entities.PosHeldLine
                {
                    MaterialId = x.MaterialId, MaterialCode = x.Code, Description = x.Name, Unit = x.Unit,
                    Qty = x.Qty, UnitPrice = x.Price, DiscountPct = x.DiscountPct, TaxRate = x.TaxRate
                }).ToList()
            };
            var held = await service.HoldBillAsync(CurrentCompanyCode, bill, CurrentUserId);
            _cart.Clear();
            _cartKey = PosPosting.NewIdempotencyKey();
            _billDiscount.Text = "0";
            UpdateTotals();
            SetStatus($"{Local("StatusBillHeld", "Bill held")}: {held.HeldNo}");
            LogPosActivity(SecurityAuditLog.PosActivityBillHeld,
                $"Action=HoldBill; HeldId={held.Id}; HeldNo={held.HeldNo}; LineCount={held.Lines.Count}; GrandTotal={held.GrandTotal}; PartyCode={held.PartyCode}");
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
            var dlg = new Window { Title = Local("RecallTitle", "Recall held bill"), Width = 640, Height = 400, MinWidth = 480, MinHeight = 300, Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, FlowDirection = FlowDirection, Background = ShouTech.App.Services.VisuId.ResolveBrushResource("SurfaceBrush", "#FFFFFF") };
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
                        var tax = TaxSvc.ResolveRateForMaterial(line.TaxRate, TaxSvc.GetDefaultProgramCode(), DateTime.Today);
                        _cart.Add(new PosLine { MaterialId = line.MaterialId, Code = line.MaterialCode ?? string.Empty, Name = line.Description, Unit = line.Unit ?? string.Empty, Qty = line.Qty, Price = line.UnitPrice, DiscountPct = line.DiscountPct, ManualDiscountPct = line.DiscountPct, TaxRate = tax.Rate, TaxCode = tax.Code, TaxCalculationMode = tax.CalculationMode });
                    }
                    _billDiscount.Text = recalled.BillDiscount.ToString(CultureInfo.InvariantCulture);
                    _partyId = recalled.PartyId; _partyCode = recalled.PartyCode ?? string.Empty; _partyName = recalled.PartyName ?? string.Empty;
                    _customerCode.Text = _partyCode; _customerName.Text = _partyName;
                    UpdateTotals();
                    SetStatus($"{Local("StatusBillRecalled", "Bill recalled")}: {recalled.HeldNo}");
                    LogPosActivity(SecurityAuditLog.PosActivityBillRecalled,
                        $"Action=RecallHeldBill; HeldId={recalled.Id}; HeldNo={recalled.HeldNo}; LineCount={recalled.Lines.Count}; GrandTotal={recalled.GrandTotal}; PartyCode={recalled.PartyCode}");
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
        var win = new PosReturnWin(_session?.Id) { Owner = this };
        win.ShowDialog();
        _scan.Focus();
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
        _shortcutHint.Text = command == '*' ? "Quantity: type a number, then Enter (Esc to cancel)." : "Unit price: type a number, then Enter (Esc to cancel).";
        _scan.Focus();
    }

    private void UpdateShortcutHint() => _shortcutHint.Text = $"{_shortcutCommand}{_shortcutDigits}  — press Enter to apply, Esc to cancel";

    private void ApplyShortcutCommand()
    {
        var command = _shortcutCommand;
        _shortcutCommand = null;
        var raw = _shortcutDigits;
        _shortcutDigits = string.Empty;
        _shortcutHint.Text = string.Empty;
        if (_grid.SelectedItem is not PosLine line)
        { SetStatus("Select a material line first.", true); return; }
        if (!decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) || value < 0 || (command == '*' && value <= 0))
        { SetStatus("Enter a valid positive quantity or non-negative price.", true); return; }
        var previousQuantity = line.Qty;
        var previousUnitPrice = line.Price;
        if (command == '*') line.Qty = value;
        else if (command == '+')
        {
            // Price edits are an override (Build POS 066): the till's
            // price comes from the material card unless the cashier
            // holds POS.PRICE.OVERRIDE.
            if (!AppHost.Permissions.Has(PermCat.Pos.PriceOverride))
            { SetStatus(Local("StatusPriceDenied", "Price changes need the POS price override permission."), true); _scan.Focus(); return; }
            line.Price = value;
        }
        _grid.Items.Refresh();
        UpdateTotals();
        LogPosActivity(command == '*' ? "POS_LINE_QUANTITY_CHANGED" : "POS_LINE_PRICE_OVERRIDDEN",
            $"Action={(command == '*' ? "SetQuantity" : "OverrideUnitPrice")}; MaterialId={line.MaterialId}; MaterialCode={line.Code}; MaterialName={line.Name}; Unit={line.Unit}; PreviousQuantity={previousQuantity}; NewQuantity={line.Qty}; PreviousUnitPrice={previousUnitPrice.ToString(CultureInfo.InvariantCulture)}; NewUnitPrice={line.Price.ToString(CultureInfo.InvariantCulture)}; CustomerCode={_partyCode}");
        SetStatus(command == '*' ? $"Quantity set to {value} for {line.Name}." : $"Unit price set to {value:N2} for {line.Name}.");
        _grid.SelectedItem = line;
        _scan.Focus();
    }

    private void OpenUnitChooser()
    {
        if (_grid.SelectedItem is not PosLine line)
        { SetStatus("Select a material line first.", true); return; }
        if (line.MaterialId is not long materialId)
        { SetStatus("The selected material has no valid identifier.", true); return; }

        try
        {
            var material = MatRepo.LoadById(materialId);
            var units = new System.Collections.Generic.List<MatUnitRow>();
            if (!string.IsNullOrWhiteSpace(material?.UnitsJson))
                units = JsonSerializer.Deserialize<System.Collections.Generic.List<MatUnitRow>>(material.UnitsJson) ?? new();
            if (units.Count == 0 && material != null)
            {
                void AddLegacy(string? name, decimal factor, decimal price, string? barcode)
                {
                    if (!string.IsNullOrWhiteSpace(name)) units.Add(new MatUnitRow { LineNo = units.Count + 1, UnitName = name, Factor = factor > 0 ? factor : 1m, PriceSale = price > 0 ? price : null, Barcode = barcode ?? string.Empty });
                }
                AddLegacy(material.Unit1, material.Unit1Factor, material.PriceRetail, material.Unit1Barcode);
                AddLegacy(material.Unit2, material.Unit2Factor, 0, material.Unit2Barcode);
                AddLegacy(material.Unit3, material.Unit3Factor, 0, material.Unit3Barcode);
                AddLegacy(material.Unit4, material.Unit4Factor, 0, material.Unit4Barcode);
                AddLegacy(material.Unit5, material.Unit5Factor, 0, material.Unit5Barcode);
            }
            units = units.Where(u => !string.IsNullOrWhiteSpace(u.UnitName)).ToList();
            if (units.Count == 0)
            { SetStatus("No units are configured for this material.", true); return; }

            var dlg = new Window { Title = Local("UnitChooserTitle", "Choose material unit"), Width = 520, Height = 360, MinWidth = 420, MinHeight = 260, Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.CanResize, Background = ShouTech.App.Services.VisuId.ResolveBrushResource("SurfaceBrush", "#FFFFFF"), FlowDirection = FlowDirection };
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
            dlg.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter && grid.SelectedItem is MatUnitRow chosen) { ApplyChosenUnit(line, chosen); dlg.DialogResult = true; dlg.Close(); e.Handled = true; } };
            dlg.ShowDialog();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosWin.OpenUnitChooser");
            LogPosEvent($"Unit chooser failed for material '{line.Code}': {ex.GetType().Name}: {ex.Message}");
            SetStatus("Unable to load units for the selected material. See application log.", true);
        }
    }

    private void ApplyChosenUnit(PosLine line, MatUnitRow unit)
    {
        var previousUnit = line.Unit;
        var previousPrice = line.Price;
        line.Unit = unit.UnitName;
        if (unit.PriceSale.HasValue && unit.PriceSale.Value >= 0) line.Price = unit.PriceSale.Value;
        _grid.Items.Refresh();
        UpdateTotals();
        LogPosActivity("POS_LINE_UNIT_CHANGED",
            $"Action=ChangeUnit; MaterialId={line.MaterialId}; MaterialCode={line.Code}; MaterialName={line.Name}; PreviousUnit={previousUnit}; NewUnit={line.Unit}; PreviousUnitPrice={previousPrice.ToString(CultureInfo.InvariantCulture)}; NewUnitPrice={line.Price.ToString(CultureInfo.InvariantCulture)}; CustomerCode={_partyCode}");
        SetStatus($"Unit '{unit.UnitName}' selected for {line.Name}.");
        _scan.Focus();
    }

    private void LogPosActivity(string eventType, string details)
    {
        try
        {
            var occurredAt = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture);
            var payload = $"ActionContext=POS; Company={CurrentCompanyCode}; Terminal={_terminal}; Session={_session?.SessionNo ?? "session-less"}; SessionId={_session?.Id.ToString("D") ?? ""}; User={CurrentUserId}; Device={Environment.MachineName}; OccurredAt={occurredAt}; {details}";
            if (payload.Length > 3500)
                payload = payload[..3500];
            SecurityAuditLog.Write(CurrentCompanyCode, null, CurrentUserId, eventType, payload);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PosWin.LogPosActivity");
        }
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
            File.AppendAllText(logFile, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [POS] {message}{Environment.NewLine}");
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
            ["Print barcode"] = Local("PrintBarcode", "Print barcode"), ["Open cash drawer"] = Local("OpenDrawer", "Open cash drawer"),
            ["Select customer"] = Local("SelectCustomer", "Select customer"), ["Find POS invoice"] = Local("BrowseInvoices", "Find POS invoice"),
            ["F2 Scan   ·   F12 Checkout"] = Local("Hotkeys", "F2 Scan   ·   F12 Checkout"),
            ["Add item"] = Local("AddItem", "Add item"), ["Current sale"] = Local("CurrentSale", "Current sale"),
            ["Remove selected"] = Local("RemoveSelected", "Remove selected"), ["BARCODE"] = Local("Barcode", "BARCODE"),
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
            ["F2  Focus barcode field\n/  Choose item unit\n* number + Enter  Set selected quantity\n+ number + Enter  Set selected unit price\nDelete  Remove selected line\nEsc  Clear current sale"] = Local("ShortcutDetails", "F2  Focus barcode field\n/  Choose item unit\n* number + Enter  Set selected quantity\n+ number + Enter  Set selected unit price\nDelete  Remove selected line\nEsc  Clear current sale")
        };
        LocalizeTree(Content as DependencyObject, map);
        BuildTaskRail(_terminalTasks.Count > 0 ? _terminalTasks : DefaultTerminalTasks());
        UpdatePaymentButtons();
        _grid.FlowDirection = FlowDirection;
        _scan.ToolTip = Local("ScanTip", "Scan barcode or enter item code or name, then press Enter (F2 to focus)");
        RefreshContextStatus();
    }

    private static string Local(string key, string fallback)
    {
        var value = T("POS." + key);
        return string.IsNullOrWhiteSpace(value) || value == "POS." + key ? fallback : value;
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
        _statusClock.Text = DateTime.Now.ToString(_clockFormat, CultureInfo.CurrentCulture);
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
        if (_grid.SelectedItem is not PosLine line) return;
        var previousQuantity = line.Qty;
        var next = line.Qty + delta;
        if (next <= 0)
        {
            LogPosActivity("POS_LINE_REMOVED",
                $"Action=RemoveSelectedLine; MaterialId={line.MaterialId}; MaterialCode={line.Code}; MaterialName={line.Name}; Unit={line.Unit}; PreviousQuantity={previousQuantity}; UnitPrice={line.Price}; CustomerCode={_partyCode}; Reason=QuantityDecrement");
            _cart.Remove(line);
        }
        else
        {
            line.Qty = next;
            LogPosActivity("POS_LINE_QUANTITY_CHANGED",
                $"Action=AdjustQuantity; MaterialId={line.MaterialId}; MaterialCode={line.Code}; MaterialName={line.Name}; Unit={line.Unit}; PreviousQuantity={previousQuantity}; NewQuantity={line.Qty}; UnitPrice={line.Price}; CustomerCode={_partyCode}");
        }
        UpdateTotals();
    }

    private void ClearSale()
    {
        if (_cart.Count == 0) return;
        if (DlgSvc.ConfirmDestructive(this, Local("ClearSaleConfirm", "Clear all items from this sale?"), Local("ClearSale", "Clear sale"), "Common.Clear", "Clear"))
        {
            var lineCount = _cart.Count;
            var total = _cart.Sum(line => line.LineTotal);
            LogPosActivity(SecurityAuditLog.PosActivitySaleCleared,
                $"Action=ClearSale; LineCount={lineCount}; CartTotal={total}; CustomerCode={_partyCode}");
            _cart.Clear(); _cartKey = PosPosting.NewIdempotencyKey(); UpdateTotals(); SetStatus("Sale cleared.");
        }
        _scan.Focus();
    }

    private void SetStatus(string message, bool error = false)
    {
        var localized = message switch
        {
            "Scan a barcode or enter an item code or name to begin." => Local("StatusScanPrompt", message),
            "Select a material line first." => Local("StatusSelectLine", message),
            "No units are configured for this material." => Local("StatusNoUnits", message),
            "Unable to load units for the selected material. See application log." => Local("StatusUnitError", message),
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
        // Re-evaluate scheduled promotions at checkout, not only when the
        // cashier last changed a cart line; a held cart may cross expiry.
        RepriceCart();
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
        var saleKind = TerminalSaleKind();
        var taxProgram = TaxSvc.GetDefaultProgramCode();
        var doc = new InvDoc
        {
            Kind = saleKind,
            DocNo = InvRepo.NextDocNo(saleKind),
            DocDate = DateTime.Today,
            PartyId = _partyId,
            PartyCode = _partyCode,
            PartyName = _partyName,
            WarehouseId = warehouseId,
            CurrencyCode = _session?.CurrencyCode ?? UsrPref.Load().CurrencyCode,
            TaxProgramCode = taxProgram,
            TaxCode = TaxSvc.GetDefaultCode(taxProgram, DateTime.Today),
            DefaultTaxRate = TaxSvc.GetDefaultRate(taxProgram, DateTime.Today),
            LinesDiscountAmount = BillDiscountValue(),
            PosIdempotencyKey = _cartKey,
            Notes = $"POS sale {DateTime.Now:yyyy-MM-dd HH:mm:ss}; user: {CurrentUserDisplay}; company: {CurrentCompanyDisplay} ({AppState.CurrentCompanyCode ?? ""}); session: {sessionNo ?? "session-less"}; terminal: {_terminal}.",
            Lines = _cart.Select((x, i) => new InvLine
            {
                LineNo = i + 1, MaterialId = x.MaterialId, MaterialCode = x.Code, Description = x.Name,
                Unit = x.Unit, Qty = x.Qty, UnitPrice = x.Price, DiscountPct = x.DiscountPct,
                TaxRate = x.TaxRate,
                TaxCode = !string.IsNullOrWhiteSpace(x.TaxCode) ? x.TaxCode : TaxSvc.GetCodeForRate(x.TaxRate, taxProgram, DateTime.Today),
                TaxCalculationMode = x.TaxCalculationMode,
                WarehouseId = warehouseId
            }).ToList()
        };
        var checkout = new PosCheckoutWin(doc, sessionId, sessionNo, _selectedPaymentMethod,
            discountApproval, _receiptPrinterName)
        {
            Owner = Owner ?? this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        if (checkout.ShowDialog() == true)
        {
            if (checkout.PostedDoc is { } posted)
                LogPosActivity(SecurityAuditLog.PosActivitySalePosted,
                    $"Action=SalePosted; DocId={posted.DocId}; DocNo={posted.DocNo}; DocKind={posted.Kind}; GrandTotal={posted.GrandTotal}; Currency={posted.CurrencyCode}; PartyCode={posted.PartyCode}; LineCount={posted.Lines.Count}; SessionId={sessionId}; SessionNo={sessionNo}; Discount={doc.LinesDiscountAmount}");
            if (_paymentMethods.Any(method =>
                    method.Code.Equals(_selectedPaymentMethod, StringComparison.OrdinalIgnoreCase) &&
                    method.TenderType == ShouTech.Domain.Entities.PosTenderTypes.Cash))
                CashDrawerService.TryOpenDrawer(out _);

            ResetForNextSale();
            SetStatus(Local("StatusSalePosted", "POS sale posted."));
        }
    }

    private void ResetForNextSale()
    {
        // A completed invoice must never leak its customer, discounts,
        // scanned text, product filter, or tender choice into the next
        // transaction. The terminal/session/company context stays live.
        _cart.Clear();
        _cartKey = PosPosting.NewIdempotencyKey();
        _customerCode.Clear();
        _partyId = null;
        _partyCode = string.Empty;
        _partyName = string.Empty;
        _customerName.Text = Local("WalkIn", "Walk-in");
        _billDiscount.Text = "0";
        _scan.Clear();
        _productSearchTerm = null;
        _productStrip.Children.Clear();
        _productCard.Visibility = Visibility.Collapsed;
        _grid.SelectedItem = null;

        _selectedPaymentMethod =
            _paymentMethods.FirstOrDefault(method =>
                method.TenderType == ShouTech.Domain.Entities.PosTenderTypes.Cash)?.Code
            ?? _paymentMethods.FirstOrDefault()?.Code
            ?? "CASH";
        UpdatePaymentButtons();
        UpdateTotals();
        _scan.Focus();
    }

    private sealed class PosLine
    {
        public long? MaterialId { get; set; }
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
        private decimal EnteredAmount => Qty * Price * (1m - DiscountPct / 100m);
        public decimal Subtotal => TaxRate > 0 && string.Equals(TaxCalculationMode, "Inclusive", StringComparison.OrdinalIgnoreCase)
            ? EnteredAmount / (1m + TaxRate / 100m)
            : EnteredAmount;
        public decimal TaxAmount => TaxRate > 0 && string.Equals(TaxCalculationMode, "Inclusive", StringComparison.OrdinalIgnoreCase)
            ? EnteredAmount - Subtotal
            : Subtotal * TaxRate / 100m;
        public decimal Total => Subtotal + TaxAmount;
        public decimal LineTotal => Total;
    }
}
