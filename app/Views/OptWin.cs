using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ShouTech.App.Configuration;
using ShouTech.App.Reporting.Invoices;
using ShouTech.App.Services;
using ShouTech.Domain;
using ShouTech.Infra;

namespace ShouTech.App.Views;

/// <summary>
/// Options window (services phase B1): the Al-Ameen-style single
/// options surface over the per-user preferences (UsrPref) that were
/// previously scattered across the shell menus and startup dialogs.
/// Every field edits the stored preference and persists through
/// UsrPref.Save(); language and accent additionally apply live
/// through the same entry points the shell uses
/// (App.SetApplicationLanguage / AppHost.Visual.SetAccent).
/// The remaining settings take effect through the app's existing
/// read points (startup, window creation, behavior checks).
///
/// The Tools.Options ribbon key routes here; the POS cash-drawer
/// options keep their own window, opened from this window's POS
/// section. The product's visual identity is Light-only (AppHost),
/// so no theme choice is offered — nothing is faked.
/// </summary>
public sealed class OptWin : BaseWin
{
    private static readonly string[] SearchLanguages = { "en", "ar", "fr", "tr" };
    private readonly List<(TextBlock Label, string Key)> _labels = new();
    private readonly List<(TextBlock Label, string Key, string ScopeKey)> _sectionLabels = new();
    private readonly TextBlock _statusBar = new();
    private readonly Button _saveButton = new();
    private readonly Button _posButton = new();
    private readonly Button _approvalButton = new();
    private readonly Button _posDefineButton = new();
    // POS section (L4/L5): company POS behaviours + loyalty rates.
    private readonly CheckBox _chkPosSessionless = new();
    private readonly TextBox _txtPosTerminal = new();
    private readonly TextBox _txtPosWarehouse = new();
    private readonly TextBox _txtPosHeldLimit = new();
    private readonly TextBox _txtPosReturnsWindow = new();
    private readonly CheckBox _chkPosAutoPrint = new();
    private readonly TextBox _txtPosReceiptWidth = new();
    private readonly TextBox _txtPosMarginRight = new();
    private readonly TextBox _txtPosMarginLeft = new();
    private readonly TextBox _txtPosMarginTop = new();
    private readonly TextBox _txtPosReceiptHeader = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 44 };
    private readonly TextBox _txtPosReceiptFooter = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 44 };
    private readonly CheckBox _chkPosLoyaltyEnabled = new();
    private readonly TextBox _txtPosEarnPct = new();
    private readonly TextBox _txtPosRedeemPct = new();
    private readonly TextBox _txtPosMinPoints = new();
    private int _posSection = -1;
    private bool _posLoaded;
    private bool _posCanManage;
    private readonly Button _closeButton = new();
    private readonly Button _resetPositionsButton = new();
    private readonly Button _resetLayoutsButton = new();
    private readonly Button _resetAllButton = new();

    private readonly ComboBox _cmbLang = new();
    private readonly TextBox _txtCurrency = new();
    private readonly ComboBox _cmbAppearance = new();
    private readonly TextBox _txtFontSize = new();
    private readonly ComboBox _cmbDateFormat = new();
    private readonly TextBox _txtAutoSave = new();
    private readonly TextBox _txtAutoLock = new();

    // Font section (OPTWIN_SECTIONS §3.1): family picker + size +
    // live preview rendered in the chosen typography.
    private readonly ComboBox _cmbFontFamily = new();
    private readonly ComboBox _cmbFontScope = new();
    // Dedicated menu-bar size (owner 2026-12-26): the ribbon tab
    // captions alone, reducible below the 14 default. Stored in
    // FontSizes.Menus; unset means the ribbon+3 default.
    private readonly TextBox _txtMenuFontSize = new();
    private double _loadedMenuFontSize;
    private bool _menuFontExplicit;
    private readonly TextBlock _fontPreviewMenu = new();
    private UiFontScope _activeFontScope = UiFontScope.Application;
    private bool _loadingFontScope;
    private bool _loadingAppearance;
    private readonly ComboBoxItem _fontDefaultItem = new();
    private readonly TextBlock _fontPreviewHead = new();
    private readonly TextBlock _fontPreviewBody = new();
    private readonly TextBlock _fontPreviewSmall = new();

    // Numbers, date & time section (§3.2): the digit split and
    // display rules behind NumFmt, with a live sample rendered by
    // the real formatter core from the edited (unsaved) values.
    private readonly TextBox _txtQtyDecimals = new();
    private readonly TextBox _txtPriceDecimals = new();
    private readonly CheckBox _chkGroupThousands = new();
    private readonly CheckBox _chkShowZeros = new();
    private readonly CheckBox _chkRoundDisplay = new();
    private readonly ComboBox _cmbTimeFormat = new();
    private readonly TextBlock _lblNumSample = new();

    private readonly CheckBox _chkCompact = new();
    private readonly CheckBox _chkToolBar = new();
    private readonly CheckBox _chkStatusBar = new();
    private readonly CheckBox _chkAnimations = new();
    private readonly CheckBox _chkConfirmExit = new();
    private readonly CheckBox _chkConfirmDelete = new();
    private readonly CheckBox _chkAutoComplete = new();
    private readonly CheckBox _chkAutoFocus = new();
    private readonly CheckBox _chkToolTips = new();
    private readonly CheckBox _chkAutoOpenCompany = new();
    private readonly CheckBox _chkSkipSplash = new();

    // Class rail (SVC1): one section body visible at a time,
    // Phenix Options model (rail + body + bottom buttons).
    private readonly ListBox _rail = new();
    private readonly Grid _bodyHost = new();
    private readonly TextBox _settingsSearch = new();
    private readonly TextBlock _settingsSearchLabel = new();
    private readonly List<(string Key, int Section)> _searchEntries = new();
    private readonly List<UIElement> _sectionPanels = new();
    private readonly List<string> _sectionKeys = new();
    private readonly TextBlock _lblLastBackup = new();
    private readonly TextBlock _lblBackupWarn = new();
    private readonly Button _btnBackup = new();
    private int _backupSection = -1;

    // Numbering section: per-series prefix and start value for future numbers.
    // Counters are continuous and never use leading-zero padding.
    private readonly DataGrid _numGrid = new();
    private readonly TextBlock _numHint = new();
    private readonly ObservableCollection<NumRowVm> _numRows = new();
    private int _numberingSection = -1;

    // Printing section (§3.3): company print settings (print_settings,
    // migration 125) + the company logo + per-user copy counts. The
    // logo is staged in memory and written on Save, like every other
    // field in this window.
    private readonly CheckBox _chkHdrName = new();
    private readonly CheckBox _chkHdrAddress = new();
    private readonly CheckBox _chkHdrPhone = new();
    private readonly CheckBox _chkHdrMobile = new();
    private readonly CheckBox _chkHdrEmail = new();
    private readonly CheckBox _chkHdrWebsite = new();
    private readonly CheckBox _chkHdrLicense = new();
    private readonly CheckBox _chkHdrTax = new();
    private readonly TextBox _txtHeaderText = new();
    private readonly CheckBox _chkPrevBalance = new();
    private readonly CheckBox _chkCurrBalance = new();
    private readonly CheckBox _chkUserOnInvoice = new();
    private readonly ComboBox _cmbPrinter = new();
    private readonly ComboBoxItem _printerDefaultItem = new();
    private readonly TextBox _txtInvoiceCopies = new();
    private readonly TextBox _txtVoucherCopies = new();
    private readonly Image _imgLogo = new();
    private readonly Button _btnLogoPick = new();
    private readonly Button _btnLogoClear = new();
    private readonly Button _btnTestPage = new();
    private int _printingSection = -1;
    private bool _printingLoaded;
    private byte[]? _logoStaged;
    private string? _logoStagedMedia;
    private bool _logoDirty;

    // Barcode section (§3.4): the composite scale-label template
    // (barcode_templates, migration 126). Three named segment rows
    // (code / weight integer / weight fraction) + a live test field
    // that runs the real parser — our layout, not a copy of the
    // benchmark's free segment grid.
    private readonly CheckBox _chkBcdActive = new();
    private readonly CheckBox _chkBcdPriceMode = new();
    private readonly CheckBox _chkBcdCheckDigit = new();
    private readonly TextBox _txtBcdPrefix = new();
    private readonly TextBox _txtBcdTotal = new();
    private readonly TextBox _txtBcdCodeStart = new();
    private readonly TextBox _txtBcdCodeLen = new();
    private readonly TextBox _txtBcdIntStart = new();
    private readonly TextBox _txtBcdIntLen = new();
    private readonly TextBox _txtBcdFracStart = new();
    private readonly TextBox _txtBcdFracLen = new();
    private readonly TextBox _txtBcdTest = new();
    private readonly TextBlock _lblBcdTestResult = new();
    private int _barcodeSection = -1;
    private bool _barcodeLoaded;

    // Fiscal section (docs/PERIOD_CLOSE_STUDY.md SS7): the fiscal-period
    // activation control. The store is fiscal_years itself — the checkbox
    // mirrors the latest year's period_end_activation (default ON,
    // migration 127) and the two fields show its bounds. Unchecking is
    // not a saved preference: it is the deliberate audited roll-forward
    // (OperationsService.DeactivatePeriodEndAndRollForwardAsync), gated
    // on ACC.FISCAL.ROLL_FORWARD like RolloverWin.
    private readonly CheckBox _chkFiscalActivation = new();
    private readonly TextBox _txtFiscalStart = new();
    private readonly TextBox _txtFiscalEnd = new();
    private readonly TextBlock _lblFiscalNote = new();
    private int _fiscalSection = -1;
    private bool _fiscalBinding;

    // Taxes section (Ultimate 11.18): the Options door to company
    // taxation. It edits the same company_tax_settings row the one
    // Tax Settings window (TaxSetupWin) manages — enable/disable,
    // country/system and registration number — and opens that window
    // for tax definitions and rates. No second settings store, no
    // %local% copy; disabling never deletes posted tax data.
    private readonly CheckBox _chkTaxEnabled = new();
    private readonly TextBox _txtTaxCountry = new();
    private readonly TextBox _txtTaxScheme = new();
    private readonly TextBox _txtTaxRegistration = new();
    private readonly TextBlock _lblTaxNote = new();
    private readonly Button _btnTaxSetup = new();
    private int _taxSection = -1;
    private bool _taxLoaded;
    private bool _taxCanManage;
    private TaxSvc.TaxSettingsRec? _taxLoadedSettings;

    // Warnings section (ALAMEEN_OPTIONS_STUDY): per-user confirm
    // toggles evaluated by WarnEval at the entry windows.
    private readonly CheckBox _chkWarnSave = new();
    private readonly CheckBox _chkWarnEdit = new();
    private readonly CheckBox _chkWarnCancel = new();
    private readonly CheckBox _chkWarnPayment = new();
    private readonly CheckBox _chkWarnBelowMin = new();
    private readonly CheckBox _chkWarnAboveMax = new();
    private readonly CheckBox _chkWarnOrderLimit = new();
    private readonly CheckBox _chkWarnWarehouseEmpty = new();
    private readonly CheckBox _chkWarnNegativeStock = new();
    private readonly CheckBox _chkWarnDupItem = new();
    private readonly CheckBox _chkWarnDupAccount = new();
    private readonly CheckBox _chkWarnCostCenter = new();
    private readonly CheckBox _chkWarnEquivRate = new();
    private readonly CheckBox _chkWarnDateBeforeToday = new();
    private readonly CheckBox _chkWarnNoNarration = new();

    // Display additions + defaults (same study).
    private readonly CheckBox _chkProgressWindow = new();
    private readonly CheckBox _chkHijriDate = new();
    private readonly CheckBox _chkSearchWordBeginnings = new();
    private readonly CheckBox _chkShowClosingAccounts = new();
    private readonly CheckBox _chkDistinguishCustomers = new();
    private readonly CheckBox _chkClearStatement = new();
    private readonly CheckBox _chkCardCodeIncrement = new();
    private readonly CheckBox _chkCardBarcodeIncrement = new();
    private readonly ComboBox _cmbPriceBasis = new();
    private readonly TextBox _txtEquivDecimals = new();
    private readonly ComboBox _cmbThousandsChar = new();
    private readonly CheckBox _chkZeroAsSymbol = new();
    private readonly TextBox _txtZeroSymbol = new();

    // Company file options (company_options, migration 144):
    // operations lock + per-line requirements + file rules.
    private readonly TextBox _txtOpsLockDate = new();
    private readonly TextBox _txtOpsLockGrace = new();
    private readonly CheckBox _chkOpsLockManager = new();
    private readonly CheckBox _chkReqWarehouse = new();
    private readonly CheckBox _chkReqExpiry = new();
    private readonly CheckBox _chkReqClass = new();
    private readonly CheckBox _chkReqCostCenter = new();
    private readonly CheckBox _chkAllowDupMatName = new();
    private readonly CheckBox _chkExpiryFifo = new();
    private readonly CheckBox _chkGroupInvoices = new();
    private readonly CheckBox _chkRestorePriceUnit = new();
    private readonly CheckBox _chkScalePriceUnit = new();
    // Manufacturing scrap policy (migration 161): each company
    // chooses the method its country's law/practice requires.
    private readonly ComboBox _cmbScrapPolicy = new();
    private readonly TextBox _txtScrapAllowancePct = new();
    private readonly TextBox _txtScrapAccount = new();
    private readonly TextBox _txtScrapWarehouse = new();
    // Company entry defaults (migration 162): applied to every
    // new invoice; blank keeps the program/user default.
    private readonly TextBox _txtDefWarehouse = new();
    private readonly TextBox _txtPosSyncUrl = new();
    // Document retention policy (migration 170): days, 0 = off.
    private readonly TextBox _txtDocRetentionDays = new();
    private readonly TextBox _txtDocArchiveAfterDays = new();
    private readonly TextBox _txtDefCurrency = new() { IsReadOnly = true }; // company currency, not an option (2.11)
    private readonly ComboBox _cmbDefPayment = new();
    private readonly TextBox _txtDefDueDays = new();
    private readonly TextBox _txtDefSalesRep = new();
    private readonly TextBox _txtDefCostCenter = new();
    private int _companySection = -1;
    private bool _companyLoaded;

    // Sales approval toggles (Stage 2 sales): company policy flags
    // sau_sales_settings.require_approval (via OrderService) and
    // srt_return_settings.approval_required (via SrtRepo, preserving
    // the loaded inspection threshold). Same loaded-flag discipline
    // as the POS section; gated on SYS.SETTINGS.UPDATE.
    private readonly CheckBox _chkSalesApproval = new();
    private readonly CheckBox _chkReturnApproval = new();
    private bool _approvalLoaded;
    private bool _approvalCanManage;
    private Guid _approvalCompanyId;
    private decimal? _returnInspectionThreshold;

    private UsrPref _pref = UsrPref.Load();

    public OptWin()
    {
        Width = 760;
        Height = 620;
        MinWidth = 620;
        MinHeight = 360;
        BuildUi();
        LoadFields();
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12) };
        root.Children.Add(F2Ui.StatusBar(_statusBar));

        F2Ui.StyleButton(_saveButton, "Common.Save");
        F2Ui.StyleButton(_closeButton, "Common.Close");
        _saveButton.Click += (_, _) => Save();
        _closeButton.Click += (_, _) => Close();
        root.Children.Add(F2Ui.BottomBar(_saveButton, _closeButton));

        // ---- General ------------------------------------------------
        var general = BeginSection("Options.General", "Options.ScopePersonal");
        AddField(general, "Options.Language", _cmbLang);
        // Language names follow the LangVM convention (Latin script),
        // keeping source files English-only per the catalog rule.
        _cmbLang.Items.Add(new ComboBoxItem { Content = "English", Tag = "en" });
        _cmbLang.Items.Add(new ComboBoxItem { Content = "Arabic", Tag = "ar" });
        _cmbLang.Items.Add(new ComboBoxItem { Content = "Français", Tag = "fr" });
        _cmbLang.Items.Add(new ComboBoxItem { Content = "Türkçe", Tag = "tr" });
        AddField(general, "Options.Currency", _txtCurrency);

        // ---- Appearance ---------------------------------------------
        var appearance = BeginSection("Options.Appearance", "Options.ScopePersonal");
        // One appearance combo (owner 2026-12-30): the default
        // appearance (the current light blue-gray slate), Dark
        // (multi-level, VS Code style), and the seven color themes.
        // Choosing one previews instantly on every open window
        // through the central VisuId resources and persists as the
        // user preference in the database. Themes live here in
        // Options/Appearance only: never on the main window, never
        // on the item card.
        AddField(appearance, "Options.Appearance", _cmbAppearance);
        _cmbAppearance.Items.Add(new ComboBoxItem { Tag = "default" });
        _cmbAppearance.Items.Add(new ComboBoxItem { Tag = "dark" });
        foreach (var accent in VisuId.AvailableAccents)
            _cmbAppearance.Items.Add(new ComboBoxItem { Tag = accent.Key });
        _cmbAppearance.SelectionChanged += (_, _) => ApplyAppearanceChoice();
        AddCheck(appearance, _chkCompact, "Options.CompactMode");
        AddCheck(appearance, _chkToolBar, "Options.ShowToolBar");
        AddCheck(appearance, _chkStatusBar, "Options.ShowStatusBar");
        AddCheck(appearance, _chkAnimations, "Options.EnableAnimations");
        AddCheck(appearance, _chkProgressWindow, "Options.ShowProgressWindow");
        AddCheck(appearance, _chkHijriDate, "Options.ShowHijriDate");
        AddCheck(appearance, _chkSearchWordBeginnings, "Options.SearchWordBeginnings");
        AddCheck(appearance, _chkShowClosingAccounts, "Options.ShowClosingAccounts");
        AddCheck(appearance, _chkDistinguishCustomers, "Options.DistinguishCustomers");
        AddCheck(appearance, _chkClearStatement, "Options.ClearStatementAfterSave");
        AddCheck(appearance, _chkCardCodeIncrement, "Options.CardCodeIncrement");
        AddCheck(appearance, _chkCardBarcodeIncrement, "Options.CardBarcodeIncrement");

        // ---- Fonts, inside the same Appearance section (owner
        // 2026-12-30: dark + colors + themes + fonts under the one
        // "Appearance" item; no separate Font section) --------------
        // The family/size pair is consumed by the ONE central point
        // (VisuId.ApplyShellVisualProperties) for every window; the
        // preview card renders the sample lines in the edited
        // typography before anything is saved.
        var font = appearance;
        _fontDefaultItem.Tag = string.Empty;
        _cmbFontFamily.Items.Add(_fontDefaultItem);
        foreach (var family in Fonts.SystemFontFamilies
                     .Select(f => f.Source)
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase))
            _cmbFontFamily.Items.Add(new ComboBoxItem { Content = family, Tag = family });
        AddField(font, "Options.FontFamily", _cmbFontFamily);
        // Menus is excluded from the scope list: it has its own
        // dedicated menu-bar field below, so one value never has
        // two competing controls.
        foreach (var scope in Enum.GetValues<UiFontScope>())
            if (scope != UiFontScope.Menus)
                _cmbFontScope.Items.Add(new ComboBoxItem { Tag = scope.ToString() });
        AddField(font, "Options.FontScopeLabel", _cmbFontScope);
        AddField(font, "Options.FontSize", _txtFontSize);
        AddField(font, "Options.MenuFontSize", _txtMenuFontSize);
        _cmbFontScope.SelectionChanged += (_, _) => OnFontScopeChanged();
        var fontPreview = new Border
        {
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 6, 0, 2)
        };
        fontPreview.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        fontPreview.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        var fontPreviewStack = new StackPanel();
        _fontPreviewHead.FontWeight = FontWeights.SemiBold;
        _fontPreviewBody.Margin = new Thickness(0, 4, 0, 0);
        _fontPreviewSmall.Margin = new Thickness(0, 2, 0, 0);
        _fontPreviewSmall.Opacity = 0.75;
        _fontPreviewMenu.FontWeight = FontWeights.SemiBold;
        _fontPreviewMenu.Margin = new Thickness(0);
        fontPreviewStack.Children.Add(_fontPreviewMenu);
        fontPreviewStack.Children.Add(_fontPreviewHead);
        fontPreviewStack.Children.Add(_fontPreviewBody);
        fontPreviewStack.Children.Add(_fontPreviewSmall);
        fontPreview.Child = fontPreviewStack;
        var fontPreviewRow = font.RowDefinitions.Count;
        font.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(fontPreview, fontPreviewRow);
        Grid.SetColumn(fontPreview, 1);
        font.Children.Add(fontPreview);
        _cmbFontFamily.SelectionChanged += (_, _) => RefreshFontPreview();
        _txtFontSize.TextChanged += (_, _) => RefreshFontPreview();
        _txtMenuFontSize.TextChanged += (_, _) => RefreshFontPreview();

        // ---- Numbers, date & time (§3.2) ------------------------------
        var numbers = BeginSection("Options.NumbersSection", "Options.ScopePersonal");
        AddField(numbers, "Options.QtyDecimals", _txtQtyDecimals);
        AddField(numbers, "Options.PriceDecimals", _txtPriceDecimals);
        AddField(numbers, "Options.EquivDecimals", _txtEquivDecimals);
        AddCheck(numbers, _chkGroupThousands, "Options.GroupThousands");
        AddField(numbers, "Options.ThousandsChar", _cmbThousandsChar);
        foreach (var sep in new[] { ",", ".", " ", "'" })
            _cmbThousandsChar.Items.Add(new ComboBoxItem { Content = sep, Tag = sep });
        AddCheck(numbers, _chkShowZeros, "Options.ShowTrailingZeros");
        AddCheck(numbers, _chkZeroAsSymbol, "Options.ZeroAsSymbol");
        AddField(numbers, "Options.ZeroSymbol", _txtZeroSymbol);
        AddCheck(numbers, _chkRoundDisplay, "Options.RoundDisplay");
        AddField(numbers, "Options.DateFormat", _cmbDateFormat);
        foreach (var fmt in new[] { "dd/MM/yyyy", "yyyy-MM-dd", "MM/dd/yyyy", "dd.MM.yyyy" })
            _cmbDateFormat.Items.Add(new ComboBoxItem { Content = fmt, Tag = fmt });
        AddField(numbers, "Options.TimeFormat", _cmbTimeFormat);
        foreach (var fmt in new[] { "HH:mm", "h:mm tt", "hh:mm tt", "H:mm" })
            _cmbTimeFormat.Items.Add(new ComboBoxItem { Content = fmt, Tag = fmt });
        AddReadout(numbers, _lblNumSample);
        _txtQtyDecimals.TextChanged += (_, _) => RefreshNumSample();
        _txtPriceDecimals.TextChanged += (_, _) => RefreshNumSample();
        _chkGroupThousands.Checked += (_, _) => RefreshNumSample();
        _chkGroupThousands.Unchecked += (_, _) => RefreshNumSample();
        _chkShowZeros.Checked += (_, _) => RefreshNumSample();
        _chkShowZeros.Unchecked += (_, _) => RefreshNumSample();
        _chkRoundDisplay.Checked += (_, _) => RefreshNumSample();
        _chkRoundDisplay.Unchecked += (_, _) => RefreshNumSample();
        _cmbDateFormat.SelectionChanged += (_, _) => RefreshNumSample();
        _cmbTimeFormat.SelectionChanged += (_, _) => RefreshNumSample();

        // ---- Behavior -----------------------------------------------
        var behavior = BeginSection("Options.Behavior", "Options.ScopePersonal");
        AddCheck(behavior, _chkConfirmExit, "Options.ConfirmOnExit");
        AddCheck(behavior, _chkConfirmDelete, "Options.ConfirmOnDelete");
        AddCheck(behavior, _chkAutoComplete, "Options.EnableAutoComplete");
        AddCheck(behavior, _chkAutoFocus, "Options.AutoFocusFirstField");
        AddCheck(behavior, _chkToolTips, "Options.ShowToolTips");
        AddField(behavior, "Options.AutoSaveInterval", _txtAutoSave);

        // ---- Warnings -----------------------------------------------
        var warnings = BeginSection("Options.WarningsSection", "Options.ScopePersonal");
        AddCheck(warnings, _chkWarnSave, "Options.WarnConfirmSave");
        AddCheck(warnings, _chkWarnEdit, "Options.WarnConfirmEdit");
        AddCheck(warnings, _chkWarnCancel, "Options.WarnConfirmCancel");
        AddCheck(warnings, _chkWarnPayment, "Options.WarnPaymentExceedsDebt");
        AddCheck(warnings, _chkWarnBelowMin, "Options.WarnBelowMinimum");
        AddCheck(warnings, _chkWarnAboveMax, "Options.WarnAboveMaximum");
        AddCheck(warnings, _chkWarnOrderLimit, "Options.WarnOrderLimit");
        AddCheck(warnings, _chkWarnWarehouseEmpty, "Options.WarnWarehouseEmpty");
        AddCheck(warnings, _chkWarnNegativeStock, "Options.WarnNegativeStock");
        AddCheck(warnings, _chkWarnDupItem, "Options.WarnDuplicateItem");
        AddCheck(warnings, _chkWarnDupAccount, "Options.WarnDuplicateAccount");
        AddCheck(warnings, _chkWarnCostCenter, "Options.WarnCostCenterImbalance");
        AddCheck(warnings, _chkWarnEquivRate, "Options.WarnEquivRateChange");
        AddCheck(warnings, _chkWarnDateBeforeToday, "Options.WarnDateBeforeToday");
        AddCheck(warnings, _chkWarnNoNarration, "Options.WarnNoNarration");

        // ---- Default values -----------------------------------------
        var defaults = BeginSection("Options.DefaultsSection", "Options.ScopePersonal");
        AddField(defaults, "Options.PriceBasis", _cmbPriceBasis);
        foreach (var basis in new[] { "Middle", "Max", "LastPurchase" })
            _cmbPriceBasis.Items.Add(new ComboBoxItem { Content = basis, Tag = basis });

        // ---- Company file options -----------------------------------
        var company = BeginSection("Options.CompanySection", "Options.ScopeCompany");
        _companySection = _sectionKeys.Count - 1;
        AddField(company, "Options.OpsLockDate", _txtOpsLockDate);
        AddField(company, "Options.OpsLockGrace", _txtOpsLockGrace);
        AddCheck(company, _chkOpsLockManager, "Options.OpsLockEnforceManager");
        AddCheck(company, _chkReqWarehouse, "Options.RequireWarehouseLine");
        AddCheck(company, _chkReqExpiry, "Options.RequireExpiryLine");
        AddCheck(company, _chkReqClass, "Options.RequireClassLine");
        AddCheck(company, _chkReqCostCenter, "Options.RequireCostCenterLine");
        AddCheck(company, _chkAllowDupMatName, "Options.AllowDuplicateItemName");
        AddCheck(company, _chkExpiryFifo, "Options.ExpiryFifo");
        AddCheck(company, _chkGroupInvoices, "Options.GroupInvoicesByType");
        AddCheck(company, _chkRestorePriceUnit, "Options.RestorePriceOnUnitChange");
        AddCheck(company, _chkScalePriceUnit, "Options.ScalePriceOnUnitChange");
        AddField(company, "Options.ScrapPolicy", _cmbScrapPolicy);
        foreach (var mode in new[] { "Absorb", "Expense", "Warehouse", "AllowanceExpense", "AllowanceWarehouse" })
            _cmbScrapPolicy.Items.Add(new ComboBoxItem { Content = mode, Tag = mode });
        AddField(company, "Options.ScrapAllowancePct", _txtScrapAllowancePct);
        AddField(company, "Options.ScrapExpenseAccount", _txtScrapAccount);
        AddField(company, "Options.ScrapWarehouse", _txtScrapWarehouse);
        AddField(company, "Options.DefaultWarehouse", _txtDefWarehouse);
        AddField(company, "Options.DefaultCurrency", _txtDefCurrency);
        AddField(company, "Options.DefaultPayment", _cmbDefPayment);
        foreach (var kind in new[] { "", "Cash", "Credit", "Checks" })
            _cmbDefPayment.Items.Add(new ComboBoxItem { Content = kind, Tag = kind });
        AddField(company, "Options.DefaultDueDays", _txtDefDueDays);
        AddField(company, "Options.DefaultSalesRep", _txtDefSalesRep);
        AddField(company, "Options.DefaultCostCenter", _txtDefCostCenter);
        AddField(company, "Options.PosSyncUrl", _txtPosSyncUrl);
        AddField(company, "Options.DocRetentionDays", _txtDocRetentionDays);
        AddField(company, "Options.DocArchiveAfterDays", _txtDocArchiveAfterDays);
        AddCheck(company, _chkSalesApproval, "Options.SalesApprovalRequired");
        AddCheck(company, _chkReturnApproval, "Options.ReturnApprovalRequired");
        // Unified approval engine (migration 176): policies, inbox and
        // delegations live in ApprWin; policies are off until enabled.
        F2Ui.StyleButton(_approvalButton, "Options.ApprovalPolicies");
        _approvalButton.Click += (_, _) =>
        {
            ShouTech.App.Services.WindowActivator.ShowModeless(new ApprWin(), this);
        };
        AddField(company, "Options.ApprovalPolicies", _approvalButton);

        // ---- Session & startup --------------------------------------
        var session = BeginSection("Options.Session", "Options.ScopePersonal");
        AddCheck(session, _chkAutoOpenCompany, "Options.AutoOpenLastCompany");
        AddCheck(session, _chkSkipSplash, "Options.SkipSplash");
        AddField(session, "Options.AutoLock", _txtAutoLock);

        // ---- Point of sale ------------------------------------------
        var pos = BeginSection("Options.PosSection", "Options.ScopeCompany");
        _posSection = _sectionPanels.Count - 1;
        AddCheck(pos, _chkPosSessionless, "Options.PosAllowSessionless");
        AddField(pos, "Options.PosDefaultTerminal", _txtPosTerminal);
        AddField(pos, "Options.PosDefaultWarehouse", _txtPosWarehouse);
        AddField(pos, "Options.PosHeldBillsLimit", _txtPosHeldLimit);
        AddField(pos, "Options.PosReturnsWindowDays", _txtPosReturnsWindow);
        AddCheck(pos, _chkPosAutoPrint, "Options.PosAutoPrintReceipt");
        AddField(pos, "Options.PosReceiptWidth", _txtPosReceiptWidth);
        AddField(pos, "Options.PosReceiptMarginRight", _txtPosMarginRight);
        AddField(pos, "Options.PosReceiptMarginLeft", _txtPosMarginLeft);
        AddField(pos, "Options.PosReceiptMarginTop", _txtPosMarginTop);
        AddField(pos, "Options.PosReceiptHeader", _txtPosReceiptHeader);
        AddField(pos, "Options.PosReceiptFooter", _txtPosReceiptFooter);
        AddCheck(pos, _chkPosLoyaltyEnabled, "Options.PosLoyaltyEnabled");
        AddField(pos, "Options.PosLoyaltyEarnPct", _txtPosEarnPct);
        AddField(pos, "Options.PosLoyaltyRedeemPct", _txtPosRedeemPct);
        AddField(pos, "Options.PosLoyaltyMinPoints", _txtPosMinPoints);
        F2Ui.StyleButton(_posButton, "Options.PosDevices");
        FlowAlign.Start(_posButton);
        _posButton.Click += (_, _) =>
        {
            ShouTech.App.Services.WindowActivator.ShowModeless(new CashDrawerOptionsWin(), this);
        };
        pos.Children.Add(_posButton);
        F2Ui.StyleButton(_posDefineButton, "Options.PosDefineTerminal");
        FlowAlign.Start(_posDefineButton);
        _posDefineButton.Click += (_, _) =>
        {
            ShouTech.App.Services.WindowActivator.ShowModeless(new PosTermWin(), this);
        };
        pos.Children.Add(_posDefineButton);

        // ---- Window layouts (per-user window state) ------------------
        // Reset clears USER-scoped state only (positions / grid
        // layouts / everything); company defaults and other users
        // are untouched. Open windows re-save their state on close.
        var layouts = BeginSection("Options.LayoutsSection", "Options.ScopePersonal");
        F2Ui.StyleButton(_resetPositionsButton, "Options.ResetPositions");
        F2Ui.StyleButton(_resetLayoutsButton, "Options.ResetLayouts");
        F2Ui.StyleButton(_resetAllButton, "Options.ResetAllLayouts");
        _resetPositionsButton.Click += (_, _) => ResetLayouts(WinPref.ResetKind.Geometry);
        _resetLayoutsButton.Click += (_, _) => ResetLayouts(WinPref.ResetKind.Layouts);
        _resetAllButton.Click += (_, _) => ResetLayouts(WinPref.ResetKind.All);
        var layoutButtons = new StackPanel { Orientation = Orientation.Horizontal };
        layoutButtons.Children.Add(_resetPositionsButton);
        layoutButtons.Children.Add(_resetLayoutsButton);
        layoutButtons.Children.Add(_resetAllButton);
        Grid.SetColumn(layoutButtons, 1);
        layouts.Children.Add(layoutButtons);

        // ---- Printing (§3.3) ------------------------------------------
        // Grouped cards in spirit: paper identity (logo + header
        // fields + header text), then invoice behaviour (balances,
        // user line), then the workstation's printer + copy counts.
        var printing = BeginSection("Options.PrintingSection", "Options.ScopeCompany");
        _printingSection = _sectionPanels.Count - 1;
        var logoRow = printing.RowDefinitions.Count;
        printing.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var logoPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 3) };
        _imgLogo.Height = 54;
        _imgLogo.MaxWidth = 180;
        _imgLogo.Margin = new Thickness(0, 0, 10, 0);
        logoPanel.Children.Add(_imgLogo);
        F2Ui.StyleButton(_btnLogoPick, "Options.PrintLogoPick");
        F2Ui.StyleButton(_btnLogoClear, "Options.PrintLogoClear");
        _btnLogoPick.Click += (_, _) => PickLogo();
        _btnLogoClear.Click += (_, _) =>
        {
            _logoStaged = null;
            _logoStagedMedia = null;
            _logoDirty = true;
            _imgLogo.Source = null;
        };
        logoPanel.Children.Add(_btnLogoPick);
        logoPanel.Children.Add(_btnLogoClear);
        Grid.SetRow(logoPanel, logoRow);
        Grid.SetColumn(logoPanel, 1);
        printing.Children.Add(logoPanel);
        AddCheck(printing, _chkHdrName, "Options.PrintHeaderName");
        AddCheck(printing, _chkHdrAddress, "Options.PrintHeaderAddress");
        AddCheck(printing, _chkHdrPhone, "Options.PrintHeaderPhone");
        AddCheck(printing, _chkHdrMobile, "Options.PrintHeaderMobile");
        AddCheck(printing, _chkHdrEmail, "Options.PrintHeaderEmail");
        AddCheck(printing, _chkHdrWebsite, "Options.PrintHeaderWebsite");
        AddCheck(printing, _chkHdrLicense, "Options.PrintHeaderLicense");
        AddCheck(printing, _chkHdrTax, "Options.PrintHeaderTaxNumber");
        AddField(printing, "Options.PrintHeaderText", _txtHeaderText);
        AddCheck(printing, _chkPrevBalance, "Options.PrintPreviousBalance");
        AddCheck(printing, _chkCurrBalance, "Options.PrintCurrentBalance");
        AddCheck(printing, _chkUserOnInvoice, "Options.PrintUserOnInvoice");
        _printerDefaultItem.Tag = string.Empty;
        _cmbPrinter.Items.Add(_printerDefaultItem);
        foreach (var printer in CashDrawerService.GetInstalledPrinters())
            _cmbPrinter.Items.Add(new ComboBoxItem { Content = printer, Tag = printer });
        AddField(printing, "Options.PrintDefaultPrinter", _cmbPrinter);
        AddField(printing, "Options.PrintInvoiceCopies", _txtInvoiceCopies);
        AddField(printing, "Options.PrintVoucherCopies", _txtVoucherCopies);
        F2Ui.StyleButton(_btnTestPage, "Options.PrintTestPage");
        FlowAlign.Start(_btnTestPage);
        _btnTestPage.Click += (_, _) => PrintTestPage();
        var testRow = printing.RowDefinitions.Count;
        printing.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_btnTestPage, testRow);
        Grid.SetColumn(_btnTestPage, 1);
        printing.Children.Add(_btnTestPage);

        // ---- Barcode (§3.4) ------------------------------------------
        var barcode = BeginSection("Options.BarcodeSection", "Options.ScopeCompany");
        _barcodeSection = _sectionPanels.Count - 1;
        AddCheck(barcode, _chkBcdActive, "Options.BcdActive");
        AddCheck(barcode, _chkBcdPriceMode, "Options.BcdPriceMode");
        AddCheck(barcode, _chkBcdCheckDigit, "Options.BcdCheckDigit");
        AddField(barcode, "Options.BcdPrefix", _txtBcdPrefix);
        AddField(barcode, "Options.BcdTotalLength", _txtBcdTotal);
        AddSegmentRow(barcode, "Options.BcdCodeSegment", _txtBcdCodeStart, _txtBcdCodeLen);
        AddSegmentRow(barcode, "Options.BcdWeightIntSegment", _txtBcdIntStart, _txtBcdIntLen);
        AddSegmentRow(barcode, "Options.BcdWeightFracSegment", _txtBcdFracStart, _txtBcdFracLen);
        AddField(barcode, "Options.BcdTestLabel", _txtBcdTest);
        AddReadout(barcode, _lblBcdTestResult);
        foreach (var box in new[]
                 {
                     _txtBcdPrefix, _txtBcdTotal, _txtBcdCodeStart, _txtBcdCodeLen,
                     _txtBcdIntStart, _txtBcdIntLen, _txtBcdFracStart, _txtBcdFracLen, _txtBcdTest
                 })
            box.TextChanged += (_, _) => UpdateBcdTest();

        // ---- Backup (SVC1) -------------------------------------------
        // Readout is DERIVED from the real backup list (newest
        // file's write time) so it cannot drift from reality; the
        // staleness warning adopts the Phenix dashboard pattern
        // (warn when the last backup is older than 7 days).
        var backup = BeginSection("Options.BackupSection", "Options.ScopeCompany");
        _backupSection = _sectionPanels.Count - 1;
        AddReadout(backup, _lblLastBackup);
        AddReadout(backup, _lblBackupWarn);
        _lblBackupWarn.FontWeight = FontWeights.SemiBold;
        F2Ui.StyleButton(_btnBackup, "Options.OpenBackup");
        FlowAlign.Start(_btnBackup);
        _btnBackup.Click += (_, _) =>
        {
            // Exclusive (Man 2026-12-30): backup closes other
            // windows and blocks new ones while it works.
            ShouTech.App.Services.WindowActivator.ShowModeless(new BkpWin(), this, RefreshBackupInfo);
        };
        var backupRow = backup.RowDefinitions.Count;
        backup.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_btnBackup, backupRow);
        Grid.SetColumn(_btnBackup, 1);
        backup.Children.Add(_btnBackup);

        // ---- Numbering (per-series configuration) -------------------
        var numbering = BeginSection("Options.NumberingSection", "Options.ScopeCompany");
        _numberingSection = _sectionPanels.Count - 1;
        AddReadout(numbering, _numHint);
        BuildNumberingGrid();
        var numRow = numbering.RowDefinitions.Count;
        numbering.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_numGrid, numRow);
        Grid.SetColumn(_numGrid, 1);
        numbering.Children.Add(_numGrid);

        // ---- Fiscal period (activation control, study SS7) ----------
        var fiscal = BeginSection("Options.FiscalSection", "Options.ScopeCompany");
        _fiscalSection = _sectionPanels.Count - 1;
        AddReadout(fiscal, _lblFiscalNote);
        AddCheck(fiscal, _chkFiscalActivation, "Options.FiscalActivation");
        _txtFiscalStart.IsReadOnly = true;
        _txtFiscalEnd.IsReadOnly = true;
        AddField(fiscal, "Options.FiscalStart", _txtFiscalStart);
        AddField(fiscal, "Options.FiscalEnd", _txtFiscalEnd);
        _chkFiscalActivation.Unchecked += async (_, _) => await OnFiscalDeactivatedAsync();

        // ---- Taxes (Ultimate 11.18) --------------------------------
        var taxes = BeginSection("Options.TaxesSection", "Options.ScopeCompany");
        _taxSection = _sectionPanels.Count - 1;
        AddReadout(taxes, _lblTaxNote);
        AddCheck(taxes, _chkTaxEnabled, "Options.TaxEnabled");
        AddField(taxes, "Options.TaxCountry", _txtTaxCountry);
        AddField(taxes, "Options.TaxScheme", _txtTaxScheme);
        AddField(taxes, "Options.TaxRegistration", _txtTaxRegistration);
        F2Ui.StyleButton(_btnTaxSetup, "Options.OpenTaxSettings");
        FlowAlign.Start(_btnTaxSetup);
        _btnTaxSetup.Click += (_, _) =>
            ShouTech.App.Services.WindowActivator.ShowModeless(new TaxSetupWin(), this, LoadTaxes);
        var taxRow = taxes.RowDefinitions.Count;
        taxes.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_btnTaxSetup, taxRow);
        Grid.SetColumn(_btnTaxSetup, 1);
        taxes.Children.Add(_btnTaxSetup);
        _txtTaxCountry.TextChanged += (_, _) => RefreshTaxNote();

        // Windows Settings / Visual Studio pattern (Microsoft phase
        // 2026-12-09): search settings by section or field label in
        // any of the four languages; matching sections stay in the
        // rail and the first match opens. Original ShouTech layout.
        var searchPanel = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        _settingsSearchLabel.Margin = new Thickness(0, 0, 8, 0);
        _settingsSearchLabel.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(_settingsSearchLabel, Dock.Left);
        searchPanel.Children.Add(_settingsSearchLabel);
        _settingsSearch.MinWidth = 260;
        _settingsSearch.TextChanged += (_, _) => FilterSettings();
        _settingsSearch.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (System.Windows.Input.Key.Enter or System.Windows.Input.Key.Return)) return;
            e.Handled = true;
            FilterSettings();
            if (_rail.SelectedItem is ListBoxItem match)
            {
                _rail.ScrollIntoView(match);
                match.Focus();
            }
        };
        searchPanel.Children.Add(_settingsSearch);
        DockPanel.SetDock(searchPanel, Dock.Top);
        root.Children.Add(searchPanel);

        // Rail + body host (rail on the start side; mirrors in RTL).
        var middle = new Grid();
        middle.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
        middle.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _rail.SelectionChanged += (_, _) => ShowSection(_rail.SelectedIndex);
        Grid.SetColumn(_rail, 0);
        middle.Children.Add(_rail);
        Grid.SetColumn(_bodyHost, 1);
        middle.Children.Add(_bodyHost);
        root.Children.Add(middle);
        ShowSection(0);

        Content = root;
        ApplyLocalizedText();
    }

    private static void AddReadout(Grid grid, TextBlock block)
    {
        var row = grid.RowDefinitions.Count;
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        block.Margin = new Thickness(0, 4, 0, 4);
        block.TextWrapping = TextWrapping.Wrap;
        Grid.SetRow(block, row);
        Grid.SetColumn(block, 1);
        grid.Children.Add(block);
    }

    private void FilterSettings()
    {
        var query = _settingsSearch.Text.Trim();
        if (query.Length == 0)
        {
            foreach (var item in _rail.Items.OfType<ListBoxItem>())
                item.Visibility = Visibility.Visible;
            return;
        }

        bool Matches(string key) =>
            key.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            SearchLanguages.Any(lang =>
                AppHost.Localization.GetString(key, lang, string.Empty)
                    .Contains(query, StringComparison.CurrentCultureIgnoreCase));

        var firstMatch = -1;
        for (var i = 0; i < _sectionKeys.Count && i < _rail.Items.Count; i++)
        {
            var section = i;
            var match = Matches(_sectionKeys[i]) ||
                _searchEntries.Any(entry => entry.Section == section && Matches(entry.Key));
            if (_rail.Items[i] is ListBoxItem item)
                item.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
            if (match && firstMatch < 0)
                firstMatch = i;
        }

        if (firstMatch >= 0)
            ShowSection(firstMatch);
        else
            _statusBar.Text = T("Options.SearchNoResults");
    }

    private void ShowSection(int index)
    {
        if (index < 0 || index >= _sectionPanels.Count)
            index = 0;
        for (var i = 0; i < _sectionPanels.Count; i++)
            _sectionPanels[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
        if (_rail.SelectedIndex != index)
            _rail.SelectedIndex = index;
        if (index == _backupSection)
            RefreshBackupInfo();
        if (index == _numberingSection)
            LoadNumbering();
        if (index == _printingSection)
            LoadPrinting();
        if (index == _barcodeSection)
            LoadBarcode();
        if (index == _fiscalSection)
            LoadFiscal();
        if (index == _taxSection)
            LoadTaxes();
        if (index == _posSection)
            LoadPos();
        if (index == _companySection)
        {
            LoadCompanyOptions();
            LoadApproval();
        }
    }

    private void LoadCompanyOptions()
    {
        if (_companyLoaded) return;
        _companyLoaded = true;
        var options = CoOptSvc.Load();
        _txtOpsLockDate.Text = options.OpsLockDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty;
        _txtOpsLockGrace.Text = options.OpsLockGraceDays.ToString(CultureInfo.InvariantCulture);
        _chkOpsLockManager.IsChecked = options.OpsLockEnforceManager;
        _chkReqWarehouse.IsChecked = options.RequireWarehousePerLine;
        _chkReqExpiry.IsChecked = options.RequireExpiryPerLine;
        _chkReqClass.IsChecked = options.RequireClassPerLine;
        _chkReqCostCenter.IsChecked = options.RequireCostCenterPerLine;
        _chkAllowDupMatName.IsChecked = options.AllowDuplicateItemName;
        _chkExpiryFifo.IsChecked = options.ExpiryFifo;
        _chkGroupInvoices.IsChecked = options.GroupInvoicesByType;
        _chkRestorePriceUnit.IsChecked = options.RestorePriceOnUnitChange;
        _chkScalePriceUnit.IsChecked = options.ScalePriceByFactorOnUnitChange;
        SelectByTag(_cmbScrapPolicy, options.ScrapPolicyMode);
        _txtScrapAllowancePct.Text = options.ScrapNormalAllowancePct.ToString(CultureInfo.InvariantCulture);
        _txtScrapAccount.Text = options.ScrapExpenseAccountCode ?? string.Empty;
        _txtScrapWarehouse.Text = options.ScrapWarehouseCode ?? string.Empty;
        _txtDefWarehouse.Text = options.DefaultWarehouseName ?? string.Empty;
        _txtDefCurrency.Text = options.DefaultCurrencyCode ?? string.Empty;
        SelectByTag(_cmbDefPayment, options.DefaultPaymentKind ?? string.Empty);
        _txtDefDueDays.Text = options.DefaultDueDays.ToString(CultureInfo.InvariantCulture);
        _txtDefSalesRep.Text = options.DefaultSalesRepName ?? string.Empty;
        _txtDefCostCenter.Text = options.DefaultCostCenter ?? string.Empty;
        _txtPosSyncUrl.Text = options.PosSyncUrl ?? string.Empty;
        _txtDocRetentionDays.Text = options.DocRetentionDays.ToString(CultureInfo.InvariantCulture);
        _txtDocArchiveAfterDays.Text = options.DocArchiveAfterDays.ToString(CultureInfo.InvariantCulture);
    }

    private bool SaveCompanyOptions()
    {
        if (!_companyLoaded) return true;
        DateOnly? lockDate = null;
        var lockText = _txtOpsLockDate.Text.Trim();
        if (lockText.Length > 0)
        {
            if (!DateOnly.TryParseExact(lockText, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var parsed))
            {
                MessageBox.Show(this, Tf("Options.InvalidNumber", T("Options.OpsLockDate")), Title,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                _txtOpsLockDate.Focus();
                return false;
            }
            lockDate = parsed;
        }
        if (!TryInt(_txtOpsLockGrace, "Options.OpsLockGrace", out var grace))
            return false;
        if (!TryInt(_txtDefDueDays, "Options.DefaultDueDays", out var dueDays) || dueDays < 0)
        {
            MessageBox.Show(this, Tf("Options.InvalidNumber", T("Options.DefaultDueDays")), Title,
                MessageBoxButton.OK, MessageBoxImage.Warning);
            _txtDefDueDays.Focus();
            return false;
        }
        if (!TryDecimal(_txtScrapAllowancePct, "Options.ScrapAllowancePct", out var scrapPct)
            || scrapPct is < 0 or > 100)
        {
            MessageBox.Show(this, Tf("Options.InvalidNumber", T("Options.ScrapAllowancePct")), Title,
                MessageBoxButton.OK, MessageBoxImage.Warning);
            _txtScrapAllowancePct.Focus();
            return false;
        }
        if (!TryInt(_txtDocRetentionDays, "Options.DocRetentionDays", out var retentionDays)
            || retentionDays < 0)
        {
            MessageBox.Show(this, Tf("Options.InvalidNumber", T("Options.DocRetentionDays")), Title,
                MessageBoxButton.OK, MessageBoxImage.Warning);
            _txtDocRetentionDays.Focus();
            return false;
        }
        if (!TryInt(_txtDocArchiveAfterDays, "Options.DocArchiveAfterDays", out var archiveAfterDays)
            || archiveAfterDays < 0)
        {
            MessageBox.Show(this, Tf("Options.InvalidNumber", T("Options.DocArchiveAfterDays")), Title,
                MessageBoxButton.OK, MessageBoxImage.Warning);
            _txtDocArchiveAfterDays.Focus();
            return false;
        }
        var options = new ShouTech.Domain.CompanyOptions(
            lockDate,
            Math.Clamp(grace, 0, 365),
            _chkOpsLockManager.IsChecked == true,
            _chkReqWarehouse.IsChecked == true,
            _chkReqExpiry.IsChecked == true,
            _chkReqClass.IsChecked == true,
            _chkReqCostCenter.IsChecked == true,
            _chkAllowDupMatName.IsChecked == true,
            _chkExpiryFifo.IsChecked == true,
            _chkGroupInvoices.IsChecked == true,
            _chkRestorePriceUnit.IsChecked == true,
            _chkScalePriceUnit.IsChecked == true,
            SelectedTag(_cmbScrapPolicy),
            scrapPct,
            string.IsNullOrWhiteSpace(_txtScrapAccount.Text) ? null : _txtScrapAccount.Text.Trim(),
            string.IsNullOrWhiteSpace(_txtScrapWarehouse.Text) ? null : _txtScrapWarehouse.Text.Trim(),
            string.IsNullOrWhiteSpace(_txtDefWarehouse.Text) ? null : _txtDefWarehouse.Text.Trim(),
            string.IsNullOrWhiteSpace(_txtDefCurrency.Text) ? null : _txtDefCurrency.Text.Trim().ToUpperInvariant(),
            SelectedTag(_cmbDefPayment),
            dueDays,
            string.IsNullOrWhiteSpace(_txtDefSalesRep.Text) ? null : _txtDefSalesRep.Text.Trim(),
            string.IsNullOrWhiteSpace(_txtDefCostCenter.Text) ? null : _txtDefCostCenter.Text.Trim(),
            string.IsNullOrWhiteSpace(_txtPosSyncUrl.Text) ? null : _txtPosSyncUrl.Text.Trim(),
            retentionDays,
            archiveAfterDays);
        try
        {
            CoOptSvc.Save(options, AppState.CurrentUser?.Username ?? Environment.UserName);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "OptWin.SaveCompanyOptions");
            MessageBox.Show(this, T("Options.CompanySaveFailed"), Title,
                MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        return true;
    }

    private async void LoadApproval()
    {
        if (_approvalLoaded) return;
        try
        {
            _approvalCanManage = AppHost.Permissions.Has(PermCat.System.SettingsUpdate);
            var orders = AppHost.Orders ?? throw new InvalidOperationException(T("Options.CompanySaveFailed"));
            if (AppHost.JournalStore is null)
                throw new InvalidOperationException(T("Options.CompanySaveFailed"));
            _approvalCompanyId = await AppHost.JournalStore.ResolveCompanyIdAsync(CurrentCompanyCode);
            _chkSalesApproval.IsChecked = await orders.IsSalesApprovalRequiredAsync(_approvalCompanyId);
            var returnSettings = SrtRepo.GetSettings();
            _chkReturnApproval.IsChecked = returnSettings.ApprovalRequired;
            _returnInspectionThreshold = returnSettings.InspectionAmountThreshold;
            _chkSalesApproval.IsEnabled = _approvalCanManage;
            _chkReturnApproval.IsEnabled = _approvalCanManage;
            _approvalLoaded = true;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "OptWin.LoadApproval");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task<bool> SaveApprovalAsync()
    {
        if (!_approvalLoaded || !_approvalCanManage) return true;
        try
        {
            var orders = AppHost.Orders ?? throw new InvalidOperationException(T("Options.CompanySaveFailed"));
            var actor = AppState.CurrentUser?.Username ?? Environment.UserName;
            await orders.SetSalesApprovalRequiredAsync(
                _approvalCompanyId, _chkSalesApproval.IsChecked == true, actor);
            // Preserve the inspection threshold: this window edits
            // only the approval flag of the return settings row.
            SrtRepo.SaveSettings(
                new SrtRepo.SrtSettings(_chkReturnApproval.IsChecked == true, _returnInspectionThreshold),
                actor);
            return true;
        }
        catch (AppError ex)
        {
            AppHost.Errors.Report(ex.Code, ex, "OptWin.SaveApprovalAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "OptWin.SaveApprovalAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    private async void LoadPos()
    {
        if (_posLoaded) return;
        _posLoaded = true;
        try
        {
            _posCanManage = AppHost.Permissions.Has(PermCat.Pos.TerminalManage)
                || AppHost.Permissions.Has(PermCat.System.SettingsUpdate);
            var service = AppHost.Pos ?? throw new InvalidOperationException(T("POS.ServiceUnavailable"));
            var settings = await service.GetSettingsAsync(CurrentCompanyCode);
            _chkPosSessionless.IsChecked = settings.AllowSessionless;
            _txtPosTerminal.Text = settings.DefaultTerminalCode ?? string.Empty;
            _txtPosWarehouse.Text = settings.DefaultWarehouseId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            _txtPosHeldLimit.Text = settings.HeldBillsLimit.ToString(CultureInfo.InvariantCulture);
            _txtPosReturnsWindow.Text = settings.ReturnsWindowDays.ToString(CultureInfo.InvariantCulture);
            _chkPosAutoPrint.IsChecked = settings.AutoPrintReceipt;
            _txtPosReceiptWidth.Text = settings.ReceiptWidthMm.ToString(CultureInfo.InvariantCulture);
            _txtPosMarginRight.Text = settings.ReceiptMarginRightMm.ToString(CultureInfo.InvariantCulture);
            _txtPosMarginLeft.Text = settings.ReceiptMarginLeftMm.ToString(CultureInfo.InvariantCulture);
            _txtPosMarginTop.Text = settings.ReceiptMarginTopMm.ToString(CultureInfo.InvariantCulture);
            _txtPosReceiptHeader.Text = settings.ReceiptHeaderText ?? string.Empty;
            _txtPosReceiptFooter.Text = settings.ReceiptFooterText ?? string.Empty;
            _chkPosLoyaltyEnabled.IsChecked = settings.LoyaltyEnabled;
            _txtPosEarnPct.Text = settings.LoyaltyEarnPct.ToString(CultureInfo.InvariantCulture);
            _txtPosRedeemPct.Text = settings.LoyaltyRedeemPct.ToString(CultureInfo.InvariantCulture);
            _txtPosMinPoints.Text = settings.LoyaltyMinPoints.ToString(CultureInfo.InvariantCulture);
            foreach (var control in PosControls())
                control.IsEnabled = _posCanManage;
            _posDefineButton.IsEnabled = _posCanManage;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "OptWin.LoadPos");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private Control[] PosControls() => new Control[]
    {
        _chkPosSessionless, _txtPosTerminal, _txtPosWarehouse, _txtPosHeldLimit, _txtPosReturnsWindow,
        _chkPosAutoPrint, _txtPosReceiptWidth, _txtPosMarginRight, _txtPosMarginLeft, _txtPosMarginTop,
        _txtPosReceiptHeader, _txtPosReceiptFooter, _chkPosLoyaltyEnabled, _txtPosEarnPct, _txtPosRedeemPct, _txtPosMinPoints
    };

    private async Task<bool> SavePosAsync()
    {
        if (!_posLoaded || !_posCanManage) return true;
        if (!TryInt(_txtPosHeldLimit, "Options.PosHeldBillsLimit", out var heldLimit) ||
            !TryInt(_txtPosReturnsWindow, "Options.PosReturnsWindowDays", out var returnsWindow) ||
            !TryInt(_txtPosReceiptWidth, "Options.PosReceiptWidth", out var receiptWidth) ||
            !TryInt(_txtPosMarginRight, "Options.PosReceiptMarginRight", out var marginRight) ||
            !TryInt(_txtPosMarginLeft, "Options.PosReceiptMarginLeft", out var marginLeft) ||
            !TryInt(_txtPosMarginTop, "Options.PosReceiptMarginTop", out var marginTop) ||
            !TryDecimal(_txtPosEarnPct, "Options.PosLoyaltyEarnPct", out var earnPct) ||
            !TryDecimal(_txtPosRedeemPct, "Options.PosLoyaltyRedeemPct", out var redeemPct) ||
            !TryDecimal(_txtPosMinPoints, "Options.PosLoyaltyMinPoints", out var minPoints))
            return false;
        int? warehouseId = null;
        if (!string.IsNullOrWhiteSpace(_txtPosWarehouse.Text))
        {
            if (!TryInt(_txtPosWarehouse, "Options.PosDefaultWarehouse", out var parsedWarehouse))
                return false;
            warehouseId = parsedWarehouse;
        }
        try
        {
            var service = AppHost.Pos ?? throw new InvalidOperationException(T("POS.ServiceUnavailable"));
            await service.SaveSettingsAsync(CurrentCompanyCode, new ShouTech.Domain.Entities.PosSettings
            {
                AllowSessionless = _chkPosSessionless.IsChecked == true,
                DefaultTerminalCode = string.IsNullOrWhiteSpace(_txtPosTerminal.Text) ? null : _txtPosTerminal.Text.Trim(),
                DefaultWarehouseId = warehouseId,
                HeldBillsLimit = heldLimit,
                ReturnsWindowDays = returnsWindow,
                AutoPrintReceipt = _chkPosAutoPrint.IsChecked == true,
                ReceiptWidthMm = receiptWidth,
                ReceiptMarginRightMm = marginRight,
                ReceiptMarginLeftMm = marginLeft,
                ReceiptMarginTopMm = marginTop,
                ReceiptHeaderText = string.IsNullOrWhiteSpace(_txtPosReceiptHeader.Text) ? null : _txtPosReceiptHeader.Text.Trim(),
                ReceiptFooterText = string.IsNullOrWhiteSpace(_txtPosReceiptFooter.Text) ? null : _txtPosReceiptFooter.Text.Trim(),
                LoyaltyEnabled = _chkPosLoyaltyEnabled.IsChecked == true,
                LoyaltyEarnPct = earnPct,
                LoyaltyRedeemPct = redeemPct,
                LoyaltyMinPoints = minPoints
            }, CurrentUserId);
            return true;
        }
        catch (AppError ex)
        {
            AppHost.Errors.Report(ex.Code, ex, "OptWin.SavePosAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "OptWin.SavePosAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    private bool TryDecimal(TextBox box, string labelKey, out decimal value)
    {
        if (decimal.TryParse(box.Text, NumberStyles.Number, CultureInfo.InvariantCulture, out value) ||
            decimal.TryParse(box.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out value))
            return true;
        MessageBox.Show(this, Tf("Options.InvalidNumber", T(labelKey)), Title,
            MessageBoxButton.OK, MessageBoxImage.Warning);
        box.Focus();
        return false;
    }

    private void LoadTaxes()
    {
        _taxLoaded = true;
        _taxCanManage = AppHost.Permissions.Has(PermCat.Accounting.TaxManage);
        try
        {
            _taxLoadedSettings = TaxSvc.LoadSettings();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "OptWin.LoadTaxes");
            _taxLoadedSettings = null;
        }
        _chkTaxEnabled.IsChecked = _taxLoadedSettings?.Enabled == true;
        _txtTaxCountry.Text = _taxLoadedSettings?.CountryCode ?? string.Empty;
        _txtTaxScheme.Text = _taxLoadedSettings?.Scheme ?? string.Empty;
        _txtTaxRegistration.Text = _taxLoadedSettings?.RegistrationNumber ?? string.Empty;
        foreach (var control in new Control[] { _chkTaxEnabled, _txtTaxCountry, _txtTaxScheme, _txtTaxRegistration })
            control.IsEnabled = _taxCanManage;
        RefreshTaxNote();
    }

    /// <summary>Country pack summary from the reviewed Gulf catalog:
    /// a Kuwait/Qatar company is told plainly no VAT is in force, so
    /// no Saudi zakat/ZATCA concept can appear as its own (11.3).</summary>
    private void RefreshTaxNote()
    {
        var code = _txtTaxCountry.Text.Trim().ToUpperInvariant();
        _lblTaxNote.Text = GulfTaxLawCatalog.TryGet(code, out var profile)
            ? $"{profile.Authority} — {profile.VatReturnPeriod} {profile.EInvoicing}"
            : T("Options.TaxNote");
    }

    private bool SaveTaxes()
    {
        if (!_taxLoaded || !_taxCanManage) return true;
        var country = _txtTaxCountry.Text.Trim().ToUpperInvariant();
        var enabled = _chkTaxEnabled.IsChecked == true;
        var scheme = _txtTaxScheme.Text.Trim();
        var registration = _txtTaxRegistration.Text.Trim();
        var loaded = _taxLoadedSettings;
        if (loaded is not null
            && string.Equals(loaded.CountryCode, country, StringComparison.OrdinalIgnoreCase)
            && loaded.Enabled == enabled
            && string.Equals(loaded.Scheme, scheme, StringComparison.Ordinal)
            && string.Equals(loaded.RegistrationNumber, registration, StringComparison.Ordinal))
            return true;
        if (country.Length == 0)
        {
            if (!enabled && loaded is null) return true;
            MessageBox.Show(this, T("Options.TaxCountryRequired"), Title,
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        try
        {
            TaxSvc.SetTaxEnabled(country, enabled, scheme, registration);
            _taxLoadedSettings = new TaxSvc.TaxSettingsRec(country, enabled, scheme, registration);
            return true;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "OptWin.SaveTaxes");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    private async void LoadFiscal()
    {
        _lblFiscalNote.Text = T("Options.FiscalNote");
        try
        {
            if (AppHost.Operations is not { } operations)
            {
                _chkFiscalActivation.IsEnabled = false;
                return;
            }
            var years = await operations.GetFiscalYearsAsync(CurrentCompanyCode);
            _fiscalBinding = true;
            if (years.Count == 0)
            {
                _chkFiscalActivation.IsChecked = true;
                _chkFiscalActivation.IsEnabled = false;
                _txtFiscalStart.Text = string.Empty;
                _txtFiscalEnd.Text = string.Empty;
            }
            else
            {
                var last = years[years.Count - 1];
                _chkFiscalActivation.IsChecked = last.PeriodEndActivation;
                _chkFiscalActivation.IsEnabled = AppHost.Permissions.Has(PermCat.System.FiscalRollForward);
                _txtFiscalStart.Text = last.StartDate;
                _txtFiscalEnd.Text = last.EndDate;
            }
            _fiscalBinding = false;
        }
        catch (Exception ex)
        {
            _fiscalBinding = false;
            ReportWindowError(ex);
        }
    }

    private async Task OnFiscalDeactivatedAsync()
    {
        if (_fiscalBinding)
            return;
        // Deactivation is the deliberate roll-forward act (study SS7):
        // permission-gated (audited denial via PermServ.Require) and
        // confirmed; LoadFiscal in finally re-reads the store, which
        // re-arms the checkbox whenever the act did not complete.
        try
        {
            if (!AppHost.Permissions.Require(PermCat.System.FiscalRollForward, docKind: "FISCAL_YEAR"))
            {
                ShowWarn("Options.FiscalPermissionDenied");
                return;
            }
            if (!DlgSvc.ConfirmWarning(this, T("Options.FiscalConfirmRoll"), Title))
                return;
            if (AppHost.Operations is not { } operations)
                throw new InvalidOperationException(T("Options.FiscalServiceUnavailable"));
            await operations.DeactivatePeriodEndAndRollForwardAsync(CurrentCompanyCode, CurrentUserId);
            ShowInfo("Options.FiscalRolledOk");
        }
        catch (AppError ex)
        {
            AppHost.Errors.Report(ex.Code, ex, "OptWin.FiscalDeactivate");
            var info = AppHost.Errors.Resolve(ex.Code, ex.Args.ToArray());
            MessageBox.Show(this, info.Message, T("Common.Error"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "OptWin.FiscalDeactivate");
            MessageBox.Show(this, ex.Message, T("Common.Error"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            LoadFiscal();
        }
    }

    private void LoadPrinting()
    {
        if (_printingLoaded)
            return;
        _printingLoaded = true;
        try
        {
            var settings = PrintSetSvc.Load();
            _chkHdrName.IsChecked = settings.HeaderName;
            _chkHdrAddress.IsChecked = settings.HeaderAddress;
            _chkHdrPhone.IsChecked = settings.HeaderPhone;
            _chkHdrMobile.IsChecked = settings.HeaderMobile;
            _chkHdrEmail.IsChecked = settings.HeaderEmail;
            _chkHdrWebsite.IsChecked = settings.HeaderWebsite;
            _chkHdrLicense.IsChecked = settings.HeaderLicense;
            _chkHdrTax.IsChecked = settings.HeaderTaxNumber;
            _txtHeaderText.Text = settings.HeaderText ?? string.Empty;
            _chkPrevBalance.IsChecked = settings.PrintPreviousBalance;
            _chkCurrBalance.IsChecked = settings.PrintCurrentBalance;
            _chkUserOnInvoice.IsChecked = settings.PrintUserOnInvoice;
            SelectByTag(_cmbPrinter, settings.DefaultPrinter ?? string.Empty);
            _logoStaged = PrintSetSvc.LoadLogo()?.Data;
            _logoDirty = false;
            ShowLogoPreview();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "OptWin.LoadPrinting");
        }
        _txtInvoiceCopies.Text = _pref.PrintInvoiceCopies.ToString(CultureInfo.InvariantCulture);
        _txtVoucherCopies.Text = _pref.PrintVoucherCopies.ToString(CultureInfo.InvariantCulture);
    }

    private void ShowLogoPreview()
    {
        if (_logoStaged is not { Length: > 0 } bytes)
        {
            _imgLogo.Source = null;
            return;
        }
        try
        {
            var bitmap = new System.Windows.Media.Imaging.BitmapImage();
            using (var stream = new System.IO.MemoryStream(bytes))
            {
                bitmap.BeginInit();
                bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bitmap.StreamSource = stream;
                bitmap.EndInit();
            }
            bitmap.Freeze();
            _imgLogo.Source = bitmap;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "OptWin.ShowLogoPreview");
            _imgLogo.Source = null;
        }
    }

    private void PickLogo()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Images (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg",
            CheckFileExists = true
        };
        if (dlg.ShowDialog(this) != true)
            return;
        try
        {
            var bytes = System.IO.File.ReadAllBytes(dlg.FileName);
            if (bytes.Length > 2 * 1024 * 1024)
            {
                MessageBox.Show(this, T("Options.PrintLogoTooLarge"), Title,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            var ext = System.IO.Path.GetExtension(dlg.FileName).ToLowerInvariant();
            _logoStagedMedia = ext switch
            {
                ".png" => "image/png",
                ".jpg" or ".jpeg" => "image/jpeg",
                _ => null
            };
            if (_logoStagedMedia is null)
            {
                MessageBox.Show(this, T("Options.PrintLogoInvalid"), Title,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            _logoStaged = bytes;
            _logoDirty = true;
            ShowLogoPreview();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "OptWin.PickLogo");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private bool SavePrinting()
    {
        if (!_printingLoaded)
            return true;
        try
        {
            var actor = AppState.CurrentUser?.Username ?? "anonymous";
            PrintSetSvc.Save(new PrintSetSvc.PrintSettingsRec(
                _chkHdrName.IsChecked == true,
                _chkHdrAddress.IsChecked == true,
                _chkHdrPhone.IsChecked == true,
                _chkHdrMobile.IsChecked == true,
                _chkHdrEmail.IsChecked == true,
                _chkHdrWebsite.IsChecked == true,
                _chkHdrLicense.IsChecked == true,
                _chkHdrTax.IsChecked == true,
                _txtHeaderText.Text,
                _chkPrevBalance.IsChecked == true,
                _chkCurrBalance.IsChecked == true,
                _chkUserOnInvoice.IsChecked == true,
                SelectedTag(_cmbPrinter)), actor);
            if (_logoDirty)
            {
                if (_logoStaged is { Length: > 0 })
                    PrintSetSvc.SaveLogo(_logoStaged, _logoStagedMedia);
                else
                    PrintSetSvc.ClearLogo();
                _logoDirty = false;
            }
            return true;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "OptWin.SavePrinting");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    /// <summary>One barcode segment row: the segment's label in the
    /// label column, then Start/Length number boxes side by side —
    /// positions are read off the printed label left to right.</summary>
    private void AddSegmentRow(Grid grid, string key, TextBox startBox, TextBox lengthBox)
    {
        var row = grid.RowDefinitions.Count;
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var label = new TextBlock
        {
            Tag = key,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 1, 2, 1)
        };
        _labels.Add((label, key));
        _searchEntries.Add((key, Math.Max(0, _sectionKeys.Count - 1)));
        Grid.SetRow(label, row);
        Grid.SetColumn(label, 0);
        grid.Children.Add(label);

        var startLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        _labels.Add((startLabel, "Options.BcdStart"));
        var lengthLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 6, 0) };
        _labels.Add((lengthLabel, "Options.BcdLength"));
        startBox.Width = 56;
        lengthBox.Width = 56;
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 3) };
        panel.Children.Add(startLabel);
        panel.Children.Add(startBox);
        panel.Children.Add(lengthLabel);
        panel.Children.Add(lengthBox);
        Grid.SetRow(panel, row);
        Grid.SetColumn(panel, 1);
        grid.Children.Add(panel);
    }

    private void LoadBarcode()
    {
        if (_barcodeLoaded)
            return;
        _barcodeLoaded = true;
        try
        {
            var row = BcdTplSvc.LoadRow();
            _chkBcdActive.IsChecked = row?.Active ?? false;
            _chkBcdPriceMode.IsChecked = row?.Template.Mode == "Price";
            _chkBcdCheckDigit.IsChecked = row?.Template.CheckDigit ?? false;
            if (row is { } stored)
            {
                _txtBcdPrefix.Text = stored.Template.Prefix;
                _txtBcdTotal.Text = stored.Template.TotalLength.ToString(CultureInfo.InvariantCulture);
                _txtBcdCodeStart.Text = stored.Template.CodeStart.ToString(CultureInfo.InvariantCulture);
                _txtBcdCodeLen.Text = stored.Template.CodeLength.ToString(CultureInfo.InvariantCulture);
                _txtBcdIntStart.Text = stored.Template.WeightIntStart.ToString(CultureInfo.InvariantCulture);
                _txtBcdIntLen.Text = stored.Template.WeightIntLength.ToString(CultureInfo.InvariantCulture);
                _txtBcdFracStart.Text = stored.Template.WeightFracStart.ToString(CultureInfo.InvariantCulture);
                _txtBcdFracLen.Text = stored.Template.WeightFracLength.ToString(CultureInfo.InvariantCulture);
            }
            else
            {
                // Editor defaults = the standard scale-label layout;
                // nothing parses until a prefix is set and the
                // template is activated and saved.
                _txtBcdTotal.Text = "13";
                _txtBcdCodeStart.Text = "3";
                _txtBcdCodeLen.Text = "4";
                _txtBcdIntStart.Text = "7";
                _txtBcdIntLen.Text = "2";
                _txtBcdFracStart.Text = "9";
                _txtBcdFracLen.Text = "3";
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "OptWin.LoadBarcode");
        }
        UpdateBcdTest();
    }

    private bool TryBuildBarcodeTemplate(out BarcodeTemplate template)
    {
        template = null!;
        if (!int.TryParse(_txtBcdTotal.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var total) ||
            !int.TryParse(_txtBcdCodeStart.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var cs) ||
            !int.TryParse(_txtBcdCodeLen.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var cl) ||
            !int.TryParse(_txtBcdIntStart.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ws) ||
            !int.TryParse(_txtBcdIntLen.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var wl) ||
            !int.TryParse(_txtBcdFracStart.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var fs) ||
            !int.TryParse(_txtBcdFracLen.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var fl))
            return false;
        template = new BarcodeTemplate(_txtBcdPrefix.Text.Trim(), total, cs, cl, ws, wl, fs, fl, _chkBcdPriceMode.IsChecked == true ? "Price" : "Weight", _chkBcdCheckDigit.IsChecked == true);
        return template.IsValid(out _);
    }

    private bool SaveBarcode()
    {
        if (!_barcodeLoaded)
            return true;
        try
        {
            var actor = AppState.CurrentUser?.Username ?? "anonymous";
            if (_txtBcdPrefix.Text.Trim().Length == 0)
                return BcdTplSvc.Save(null, false, actor);
            if (!TryBuildBarcodeTemplate(out var template))
            {
                MessageBox.Show(this, T("Options.BcdInvalid"), Title,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                ShowSection(_barcodeSection);
                return false;
            }
            return BcdTplSvc.Save(template, _chkBcdActive.IsChecked == true, actor);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "OptWin.SaveBarcode");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    /// <summary>The live test runs the REAL parser over the unsaved
    /// field values, so what the owner sees here is exactly what the
    /// POS scan box and the invoice grid will do with the label.</summary>
    private void UpdateBcdTest()
    {
        var sample = _txtBcdTest.Text.Trim();
        if (sample.Length == 0 || !TryBuildBarcodeTemplate(out var template))
        {
            _lblBcdTestResult.Text = string.Empty;
            return;
        }
        _lblBcdTestResult.Text = template.TryParse(sample, out var code, out var weight)
            ? Tf("Options.BcdTestResult", code, weight.ToString("0.###", CultureInfo.InvariantCulture))
            : T("Options.BcdTestNoMatch");
    }

    /// <summary>Prints a sample document through the REAL invoice
    /// pipeline, so the governed header/logo/balances are seen
    /// exactly as customers will see them.</summary>
    private void PrintTestPage()
    {
        try
        {
            var doc = new InvDoc
            {
                Kind = InvDocKind.SalesInvoice,
                DocNo = "TEST-0001",
                DocDate = AppClock.Today,
                CurrencyCode = _pref.CurrencyCode,
                PartyCode = "TEST",
                PartyName = T("Options.PrintTestParty"),
                PostedBy = AppState.CurrentUser?.Username
            };
            doc.Lines.Add(new InvLine
            {
                LineNo = 1,
                ItemCode = "TEST",
                Description = T("Options.PrintTestItem"),
                Unit = "pcs",
                Qty = 2m,
                UnitPrice = 25.5m
            });
            InvPrn.Print(doc, CurrentCompanyDisplay);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "OptWin.PrintTestPage");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>One editable row of the Numbering grid.</summary>
    private sealed class NumRowVm
    {
        public string Key { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Prefix { get; set; } = string.Empty;
        public long StartValue { get; set; }
        public long CurrentValue { get; set; }
    }

    private void BuildNumberingGrid()
    {
        _numGrid.AutoGenerateColumns = false;
        _numGrid.CanUserAddRows = false;
        _numGrid.CanUserDeleteRows = false;
        _numGrid.Height = 320;
        _numGrid.ItemsSource = _numRows;
        _numGrid.Columns.Add(new DataGridTextColumn { Binding = new System.Windows.Data.Binding(nameof(NumRowVm.Name)) { Mode = System.Windows.Data.BindingMode.OneWay }, Width = 170, IsReadOnly = true });
        _numGrid.Columns.Add(new DataGridTextColumn { Binding = new System.Windows.Data.Binding(nameof(NumRowVm.Prefix)), Width = 70 });
        _numGrid.Columns.Add(new DataGridTextColumn { Binding = new System.Windows.Data.Binding(nameof(NumRowVm.StartValue)), Width = 80 });
        _numGrid.Columns.Add(new DataGridTextColumn { Binding = new System.Windows.Data.Binding(nameof(NumRowVm.CurrentValue)) { Mode = System.Windows.Data.BindingMode.OneWay }, Width = 80, IsReadOnly = true });
    }

    private void LoadNumbering()
    {
        _numHint.Text = T("Numbering.Hint");
        var headers = new[] { "Numbering.Series", "Numbering.Prefix", "Numbering.StartValue", "Numbering.CurrentValue" };
        for (var i = 0; i < headers.Length && i < _numGrid.Columns.Count; i++)
            _numGrid.Columns[i].Header = T(headers[i]);
        _numRows.Clear();
        try
        {
            foreach (var row in AppHost.Numbering?.LoadSeries(AppState.CurrentCompanyCode ?? string.Empty) ?? new List<SeqSvc.SeriesRow>())
                _numRows.Add(new NumRowVm
                {
                    Key = row.Key,
                    Name = T(row.NameKey),
                    Prefix = row.Prefix,
                    StartValue = row.StartValue,
                    CurrentValue = row.CurrentValue
                });
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "OptWin.LoadNumbering");
        }
    }

    private bool SaveNumbering()
    {
        if (_numRows.Count == 0)
            return true;
        try
        {
            var actor = AppState.CurrentUser?.Username ?? "anonymous";
            var numbering = AppHost.Numbering
                ?? throw new AppError(ErrorCodes.NumberingAllocationFailed,
                    "A company database must be connected before saving numbering configuration.");
            numbering.SaveSeries(
                _numRows.Select(r => new SeqSvc.SeriesRow(r.Key, string.Empty, r.Prefix, 1, false, r.StartValue, r.CurrentValue)),
                actor, AppState.CurrentCompanyCode ?? string.Empty);
            return true;
        }
        catch (AppError ex)
        {
            AppHost.Errors.Report(ex.Code, ex, "OptWin.SaveNumbering");
            var info = AppHost.Errors.Resolve(ex.Code, ex.Args.ToArray());
            MessageBox.Show(this, info.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "OptWin.SaveNumbering");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    private void RefreshBackupInfo()
    {
        try
        {
            var company = AppState.CurrentCompanyCode ?? string.Empty;
            var files = string.IsNullOrWhiteSpace(company)
                ? new List<BkpFileInfo>()
                : AppHost.Backup.ListBackups(company);
            if (files.Count == 0)
            {
                _lblLastBackup.Text = T("Options.BackupNever");
                _lblBackupWarn.Visibility = Visibility.Collapsed;
                return;
            }
            var newest = files[0].LastWriteUtc;
            foreach (var f in files)
                if (f.LastWriteUtc > newest)
                    newest = f.LastWriteUtc;
            var days = (int)Math.Floor((AppClock.UtcNow - newest).TotalDays);
            _lblLastBackup.Text = Tf("Options.BackupLastDays",
                newest.ToLocalTime().ToString("d", CultureInfo.CurrentCulture),
                days.ToString(CultureInfo.InvariantCulture));
            _lblBackupWarn.Text = T("Options.BackupStale");
            _lblBackupWarn.Visibility = days > 7 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "OptWin.RefreshBackupInfo");
            _lblLastBackup.Text = T("Options.BackupNever");
            _lblBackupWarn.Visibility = Visibility.Collapsed;
        }
    }

    protected override void OnRestoreWindowState()
    {
        if (int.TryParse(PrefGet("Section"), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var idx))
            ShowSection(idx);
    }

    protected override void OnSaveWindowState()
    {
        PrefSet("Section", _rail.SelectedIndex.ToString(CultureInfo.InvariantCulture));
    }

    private Grid BeginSection(string key, string scopeKey)
    {
        var header = new TextBlock
        {
            FontWeight = FontWeights.SemiBold,
            FontSize = 14,
            Margin = new Thickness(0, 10, 0, 6)
        };
        _sectionLabels.Add((header, key, scopeKey));

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var panel = new StackPanel { Margin = new Thickness(8, 0, 4, 0) };
        panel.Children.Add(header);
        panel.Children.Add(grid);
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = panel,
            Visibility = Visibility.Collapsed
        };
        _sectionPanels.Add(scroll);
        _bodyHost.Children.Add(scroll);
        _sectionKeys.Add(key);
        _rail.Items.Add(new ListBoxItem());
        return grid;
    }

    private void AddField(Grid grid, string key, FrameworkElement control)
    {
        var row = grid.RowDefinitions.Count;
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var label = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 1, 2, 1)
        };
        _labels.Add((label, key));
        Grid.SetRow(label, row);
        Grid.SetColumn(label, 0);
        grid.Children.Add(label);

        control.Margin = new Thickness(0, 1, 0, 1);
        FlowAlign.Start(control);
        control.MinWidth = 220;
        Grid.SetRow(control, row);
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
    }

    private void AddCheck(Grid grid, CheckBox check, string key)
    {
        var row = grid.RowDefinitions.Count;
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        check.Margin = new Thickness(0, 4, 0, 4);
        // The check's own content carries the label; ApplyLocalizedText
        // sets it from the key.
        _checkKeys[check] = key;
        _searchEntries.Add((key, Math.Max(0, _sectionKeys.Count - 1)));
        Grid.SetRow(check, row);
        Grid.SetColumn(check, 1);
        grid.Children.Add(check);
    }

    private readonly Dictionary<CheckBox, string> _checkKeys = new();

    private string CurrentAppearanceChoice() =>
        string.Equals(VisuId.NormalizeTheme(_pref.Theme), VisuId.ThemeDark,
            StringComparison.OrdinalIgnoreCase)
            ? "dark"
            : string.IsNullOrWhiteSpace(_pref.AccentColor) ||
              string.Equals(_pref.AccentColor, "slate", StringComparison.OrdinalIgnoreCase)
                ? "default"
                : _pref.AccentColor.ToLowerInvariant();

    private void ApplyAppearanceChoice()
    {
        // Loading the stored choice must not re-apply or persist
        // it: opening Options changes nothing by itself.
        if (_loadingAppearance)
            return;
        var choice = SelectedTag(_cmbAppearance);
        if (string.IsNullOrWhiteSpace(choice))
            return;
        if (choice == "dark")
        {
            AppHost.Visual.SetTheme(VisuId.ThemeDark);
            _pref.Theme = VisuId.ThemeDark;
        }
        else
        {
            var accent = choice == "default" ? "slate" : choice;
            AppHost.Visual.SetTheme(VisuId.ThemeLight);
            AppHost.Visual.SetAccent(accent);
            _pref.Theme = VisuId.ThemeLight;
            _pref.AccentColor = accent;
        }
    }

    private void LoadFields()
    {
        _pref = UsrPref.Load();
        SelectByTag(_cmbLang, string.IsNullOrWhiteSpace(_pref.Lang) ? "en" : _pref.Lang);
        _txtCurrency.Text = _pref.CurrencyCode;
        _loadingAppearance = true;
        SelectByTag(_cmbAppearance, CurrentAppearanceChoice());
        _loadingAppearance = false;
        SelectByTag(_cmbFontFamily, _pref.FontFamily ?? string.Empty);
        _loadingFontScope = true;
        SelectByTag(_cmbFontScope, UiFontScope.Application.ToString());
        _activeFontScope = UiFontScope.Application;
        _txtFontSize.Text = _pref.FontSize.ToString("0", CultureInfo.InvariantCulture);
        _loadingFontScope = false;
        _menuFontExplicit = _pref.FontSizes?.Menus.HasValue == true;
        _loadedMenuFontSize = UiScaleMetrics.MenuBarFontSize(
            _pref.FontSizes?.GetValue(UiFontScope.Ribbon, _pref.FontSize)
                ?? _pref.FontSize,
            _pref.FontSizes?.Menus);
        _txtMenuFontSize.Text =
            _loadedMenuFontSize.ToString("0", CultureInfo.InvariantCulture);
        _txtQtyDecimals.Text = _pref.QtyDecimalPlaces.ToString(CultureInfo.InvariantCulture);
        _txtPriceDecimals.Text = _pref.PriceDecimalPlaces.ToString(CultureInfo.InvariantCulture);
        _chkGroupThousands.IsChecked = _pref.GroupThousands;
        _chkShowZeros.IsChecked = _pref.ShowTrailingZeros;
        _chkRoundDisplay.IsChecked = _pref.RoundDisplay;
        SelectByTag(_cmbDateFormat, _pref.DateFormat);
        SelectByTag(_cmbTimeFormat, _pref.TimeFormat);
        _txtAutoSave.Text = _pref.AutoSaveIntervalMinutes.ToString(CultureInfo.InvariantCulture);
        _txtAutoLock.Text = _pref.AutoLockMinutes.ToString(CultureInfo.InvariantCulture);

        _chkCompact.IsChecked = _pref.CompactMode;
        _chkToolBar.IsChecked = _pref.ShowToolBar;
        _chkStatusBar.IsChecked = _pref.ShowStatusBar;
        _chkAnimations.IsChecked = _pref.EnableAnimations;
        _chkConfirmExit.IsChecked = _pref.ConfirmOnExit;
        _chkConfirmDelete.IsChecked = _pref.ConfirmOnDelete;
        _chkAutoComplete.IsChecked = _pref.EnableAutoComplete;
        _chkAutoFocus.IsChecked = _pref.AutoFocusFirstField;
        _chkToolTips.IsChecked = _pref.ShowToolTips;
        _chkAutoOpenCompany.IsChecked = _pref.AutoOpenLastCompany;
        _chkSkipSplash.IsChecked = _pref.SkipSplash;
        _chkWarnSave.IsChecked = _pref.WarnConfirmSave;
        _chkWarnEdit.IsChecked = _pref.WarnConfirmEdit;
        _chkWarnCancel.IsChecked = _pref.WarnConfirmCancel;
        _chkWarnPayment.IsChecked = _pref.WarnPaymentExceedsDebt;
        _chkWarnBelowMin.IsChecked = _pref.WarnStockBelowMin;
        _chkWarnAboveMax.IsChecked = _pref.WarnStockAboveMax;
        _chkWarnOrderLimit.IsChecked = _pref.WarnStockBelowReorder;
        _chkWarnWarehouseEmpty.IsChecked = _pref.WarnWarehouseEmpty;
        _chkWarnNegativeStock.IsChecked = _pref.WarnNegativeStock;
        _chkWarnDupItem.IsChecked = _pref.WarnDuplicateItem;
        _chkWarnDupAccount.IsChecked = _pref.WarnDuplicateAccount;
        _chkWarnCostCenter.IsChecked = _pref.WarnCostCenterImbalance;
        _chkWarnEquivRate.IsChecked = _pref.WarnEquivRateOnDateChange;
        _chkWarnDateBeforeToday.IsChecked = _pref.WarnDateBeforeToday;
        _chkWarnNoNarration.IsChecked = _pref.WarnAccountNoNarration;
        _chkProgressWindow.IsChecked = _pref.ShowProgressWindow;
        _chkHijriDate.IsChecked = _pref.ShowHijriDate;
        _chkSearchWordBeginnings.IsChecked = _pref.SearchByWordBeginnings;
        _chkShowClosingAccounts.IsChecked = _pref.ShowClosingAccounts;
        _chkDistinguishCustomers.IsChecked = _pref.DistinguishCustomerAccounts;
        _chkClearStatement.IsChecked = _pref.ClearStatementAfterSave;
        _chkCardCodeIncrement.IsChecked = _pref.CardCodeIncrement;
        _chkCardBarcodeIncrement.IsChecked = _pref.CardBarcodeIncrement;
        SelectByTag(_cmbPriceBasis, _pref.DefaultPriceBasis);
        _txtEquivDecimals.Text = _pref.EquivDecimalPlaces.ToString(CultureInfo.InvariantCulture);
        SelectByTag(_cmbThousandsChar, _pref.ThousandsChar);
        _chkZeroAsSymbol.IsChecked = _pref.ZeroAsSymbol;
        _txtZeroSymbol.Text = _pref.ZeroSymbol;
        RefreshFontPreview();
        RefreshNumSample();
    }

    private void OnFontScopeChanged()
    {
        if (_loadingFontScope)
            return;

        StoreActiveFontSize();
        var tag = SelectedTag(_cmbFontScope);
        if (!Enum.TryParse(tag, out UiFontScope nextScope))
            nextScope = UiFontScope.Application;

        _activeFontScope = nextScope;
        var value = nextScope == UiFontScope.Application
            ? _pref.FontSize
            : _pref.FontSizes?.GetValue(nextScope, _pref.FontSize) ?? _pref.FontSize;
        _loadingFontScope = true;
        _txtFontSize.Text = value.ToString("0", CultureInfo.InvariantCulture);
        _loadingFontScope = false;
        RefreshFontPreview();
    }

    private void StoreActiveFontSize()
    {
        if (!double.TryParse(_txtFontSize.Text, NumberStyles.Float,
                CultureInfo.InvariantCulture, out var value))
            return;

        value = Math.Clamp(value, 10, 20);
        if (_activeFontScope == UiFontScope.Application)
        {
            if (Math.Abs(value - _pref.FontSize) > 0.01)
            {
                _pref.FontSize = value;
                _pref.FontSizes = new UiFontSizes();
            }
        }
        else
        {
            _pref.FontSizes ??= new UiFontSizes();
            var current = _pref.FontSizes.GetValue(_activeFontScope, _pref.FontSize);
            if (Math.Abs(value - current) > 0.01)
                _pref.FontSizes.SetValue(_activeFontScope, value);
        }
    }

    /// <summary>Renders the Font preview card in the edited (unsaved)
    /// family/size — the same values VisuId will apply to every
    /// window on save.</summary>
    private void RefreshFontPreview()
    {
        var familyName = SelectedTag(_cmbFontFamily);
        FontFamily family;
        if (!string.IsNullOrWhiteSpace(familyName))
        {
            family = new FontFamily(familyName);
        }
        else
        {
            family = TryFindResource("ApplicationFontFamily") as FontFamily
                ?? new FontFamily("Segoe UI");
        }
        var size = double.TryParse(_txtFontSize.Text, NumberStyles.Float,
            CultureInfo.InvariantCulture, out var parsed)
            ? Math.Clamp(parsed, 10, 20)
            : _pref.FontSize;
        foreach (var block in new[] { _fontPreviewMenu, _fontPreviewHead, _fontPreviewBody, _fontPreviewSmall })
            block.FontFamily = family;
        _fontPreviewMenu.FontSize =
            double.TryParse(_txtMenuFontSize.Text, NumberStyles.Float,
                CultureInfo.InvariantCulture, out var menuParsed)
                ? Math.Clamp(menuParsed, 10, 20)
                : _loadedMenuFontSize;
        _fontPreviewHead.FontSize = size + 5;
        _fontPreviewBody.FontSize = size;
        _fontPreviewSmall.FontSize = Math.Max(size - 2, 8);
    }

    /// <summary>Renders the Numbers live sample through the REAL
    /// formatter core with the edited (unsaved) settings, so what
    /// the user sees is exactly what the program will print.</summary>
    private void RefreshNumSample()
    {
        var qtyDigits = TryParseDigits(_txtQtyDecimals.Text, _pref.QtyDecimalPlaces);
        var priceDigits = TryParseDigits(_txtPriceDecimals.Text, _pref.PriceDecimalPlaces);
        var settings = new NumFmtSettings(
            qtyDigits,
            priceDigits,
            _chkGroupThousands.IsChecked == true,
            _chkShowZeros.IsChecked == true,
            _chkRoundDisplay.IsChecked == true,
            SelectedTag(_cmbDateFormat),
            SelectedTag(_cmbTimeFormat),
            TryParseDigits(_txtEquivDecimals.Text, _pref.EquivDecimalPlaces),
            SelectedTag(_cmbThousandsChar),
            _chkZeroAsSymbol.IsChecked == true,
            string.IsNullOrWhiteSpace(_txtZeroSymbol.Text) ? "—" : _txtZeroSymbol.Text.Trim());
        var sampleMoment = new DateTime(2026, 2, 3, 14, 5, 0);
        _lblNumSample.Text = Tf("Options.NumSample",
            NumFmt.FormatValue(12345.6789m, qtyDigits, settings),
            NumFmt.FormatValue(9876.543m, priceDigits, settings),
            NumFmt.FormatDate(sampleMoment, settings.DatePattern),
            NumFmt.FormatTimeOfDay(sampleMoment, settings.TimePattern));
    }

    private static int TryParseDigits(string text, int fallback) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)
            ? Math.Clamp(v, 0, 4)
            : fallback;

    private static void SelectByTag(ComboBox combo, string tag)
    {
        foreach (var item in combo.Items)
        {
            if (item is ComboBoxItem ci &&
                string.Equals(ci.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = ci;
                return;
            }
        }
        if (combo.Items.Count > 0)
            combo.SelectedIndex = 0;
    }

    private static string SelectedTag(ComboBox combo) =>
        (combo.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty;

    private async void Save()
    {
        if (!TryInt(_txtFontSize, "Options.FontSize", out var fontSize) ||
            !TryInt(_txtMenuFontSize, "Options.MenuFontSize", out var menuFontSize) ||
            !TryInt(_txtQtyDecimals, "Options.QtyDecimals", out var qtyDecimals) ||
            !TryInt(_txtPriceDecimals, "Options.PriceDecimals", out var priceDecimals) ||
            !TryInt(_txtAutoSave, "Options.AutoSaveInterval", out var autoSave) ||
            !TryInt(_txtAutoLock, "Options.AutoLock", out var autoLock))
            return;
        var invoiceCopies = _pref.PrintInvoiceCopies;
        var voucherCopies = _pref.PrintVoucherCopies;
        if (_printingLoaded &&
            (!TryInt(_txtInvoiceCopies, "Options.PrintInvoiceCopies", out invoiceCopies) ||
             !TryInt(_txtVoucherCopies, "Options.PrintVoucherCopies", out voucherCopies)))
            return;

        // Numbering configuration validates and persists first: an
        // invalid series row aborts the whole save (NUM-8302).
        _numGrid.CommitEdit();
        if (!SaveNumbering())
            return;
        // Print settings + logo persist with the same all-or-nothing
        // discipline.
        if (!SavePrinting())
            return;
        if (!SaveBarcode())
            return;
        if (!SaveCompanyOptions())
            return;
        if (!SaveTaxes())
            return;
        if (!await SavePosAsync())
            return;
        if (!await SaveApprovalAsync())
            return;
        _pref.PrintInvoiceCopies = Math.Clamp(invoiceCopies, 1, 9);
        _pref.PrintVoucherCopies = Math.Clamp(voucherCopies, 1, 9);

        var oldLang = _pref.Lang;
        var oldAccent = _pref.AccentColor;
        var oldTheme = _pref.Theme;

        _pref.Lang = SelectedTag(_cmbLang);
        _pref.LangSet = true;
        _pref.CurrencyCode = string.IsNullOrWhiteSpace(_txtCurrency.Text)
            ? _pref.CurrencyCode : _txtCurrency.Text.Trim().ToUpperInvariant();
        // Appearance was already applied and persisted instantly by
        // ApplyAppearanceChoice; keep _pref in step with the combo.
        var appearanceChoice = SelectedTag(_cmbAppearance);
        if (appearanceChoice == "dark")
            _pref.Theme = VisuId.ThemeDark;
        else if (!string.IsNullOrWhiteSpace(appearanceChoice))
        {
            _pref.Theme = VisuId.ThemeLight;
            _pref.AccentColor = appearanceChoice == "default" ? "slate" : appearanceChoice;
        }
        _pref.FontFamily = SelectedTag(_cmbFontFamily);
        _pref.FontSizes ??= new UiFontSizes();
        if (_activeFontScope == UiFontScope.Application)
        {
            var nextFontSize = Math.Clamp(fontSize, 10, 20);
            if (Math.Abs(nextFontSize - _pref.FontSize) > 0.01)
                _pref.FontSizes = new UiFontSizes();
            _pref.FontSize = nextFontSize;
        }
        else
            _pref.FontSizes.SetValue(_activeFontScope, fontSize);
        // Menu-bar size: persist when the user changed it or had
        // already chosen one explicitly (an application-size reset
        // above must not silently drop that choice); untouched
        // default stays unset so it keeps following ribbon + 3.
        if (_menuFontExplicit ||
            Math.Abs(menuFontSize - _loadedMenuFontSize) > 0.01)
        {
            _pref.FontSizes.SetValue(UiFontScope.Menus, menuFontSize);
            _menuFontExplicit = true;
            _loadedMenuFontSize = Math.Clamp(menuFontSize, 10, 20);
        }
        _pref.QtyDecimalPlaces = Math.Clamp(qtyDecimals, 0, 4);
        _pref.PriceDecimalPlaces = Math.Clamp(priceDecimals, 0, 4);
        _pref.GroupThousands = _chkGroupThousands.IsChecked == true;
        _pref.ShowTrailingZeros = _chkShowZeros.IsChecked == true;
        _pref.RoundDisplay = _chkRoundDisplay.IsChecked == true;
        _pref.DateFormat = SelectedTag(_cmbDateFormat);
        _pref.TimeFormat = SelectedTag(_cmbTimeFormat);
        _pref.AutoSaveIntervalMinutes = Math.Max(0, autoSave);
        _pref.AutoLockMinutes = Math.Max(0, autoLock);

        _pref.CompactMode = _chkCompact.IsChecked == true;
        _pref.ShowToolBar = _chkToolBar.IsChecked == true;
        _pref.ShowStatusBar = _chkStatusBar.IsChecked == true;
        _pref.EnableAnimations = _chkAnimations.IsChecked == true;
        _pref.ConfirmOnExit = _chkConfirmExit.IsChecked == true;
        _pref.ConfirmOnDelete = _chkConfirmDelete.IsChecked == true;
        _pref.EnableAutoComplete = _chkAutoComplete.IsChecked == true;
        _pref.AutoFocusFirstField = _chkAutoFocus.IsChecked == true;
        _pref.ShowToolTips = _chkToolTips.IsChecked == true;
        _pref.AutoOpenLastCompany = _chkAutoOpenCompany.IsChecked == true;
        _pref.SkipSplash = _chkSkipSplash.IsChecked == true;
        _pref.WarnConfirmSave = _chkWarnSave.IsChecked == true;
        _pref.WarnConfirmEdit = _chkWarnEdit.IsChecked == true;
        _pref.WarnConfirmCancel = _chkWarnCancel.IsChecked == true;
        _pref.WarnPaymentExceedsDebt = _chkWarnPayment.IsChecked == true;
        _pref.WarnStockBelowMin = _chkWarnBelowMin.IsChecked == true;
        _pref.WarnStockAboveMax = _chkWarnAboveMax.IsChecked == true;
        _pref.WarnStockBelowReorder = _chkWarnOrderLimit.IsChecked == true;
        _pref.WarnWarehouseEmpty = _chkWarnWarehouseEmpty.IsChecked == true;
        _pref.WarnNegativeStock = _chkWarnNegativeStock.IsChecked == true;
        _pref.WarnDuplicateItem = _chkWarnDupItem.IsChecked == true;
        _pref.WarnDuplicateAccount = _chkWarnDupAccount.IsChecked == true;
        _pref.WarnCostCenterImbalance = _chkWarnCostCenter.IsChecked == true;
        _pref.WarnEquivRateOnDateChange = _chkWarnEquivRate.IsChecked == true;
        _pref.WarnDateBeforeToday = _chkWarnDateBeforeToday.IsChecked == true;
        _pref.WarnAccountNoNarration = _chkWarnNoNarration.IsChecked == true;
        _pref.ShowProgressWindow = _chkProgressWindow.IsChecked == true;
        _pref.ShowHijriDate = _chkHijriDate.IsChecked == true;
        _pref.SearchByWordBeginnings = _chkSearchWordBeginnings.IsChecked == true;
        _pref.ShowClosingAccounts = _chkShowClosingAccounts.IsChecked == true;
        _pref.DistinguishCustomerAccounts = _chkDistinguishCustomers.IsChecked == true;
        _pref.ClearStatementAfterSave = _chkClearStatement.IsChecked == true;
        _pref.CardCodeIncrement = _chkCardCodeIncrement.IsChecked == true;
        _pref.CardBarcodeIncrement = _chkCardBarcodeIncrement.IsChecked == true;
        _pref.DefaultPriceBasis = SelectedTag(_cmbPriceBasis);
        _pref.EquivDecimalPlaces = TryParseDigits(_txtEquivDecimals.Text, _pref.EquivDecimalPlaces);
        _pref.ThousandsChar = SelectedTag(_cmbThousandsChar);
        _pref.ZeroAsSymbol = _chkZeroAsSymbol.IsChecked == true;
        _pref.ZeroSymbol = string.IsNullOrWhiteSpace(_txtZeroSymbol.Text) ? "—" : _txtZeroSymbol.Text.Trim();

        try
        {
            _pref.Save();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "OptWin.Save");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        // Live-apply the settings with established shell appliers.
        if (!string.Equals(oldAccent, _pref.AccentColor, StringComparison.OrdinalIgnoreCase))
            AppHost.Visual.SetAccent(_pref.AccentColor);
        if (!string.Equals(oldTheme, _pref.Theme, StringComparison.OrdinalIgnoreCase))
            AppHost.Visual.SetTheme(_pref.Theme);
        if (!string.Equals(oldLang, _pref.Lang, StringComparison.OrdinalIgnoreCase))
            // The ONE central language switch: sets the app language
            // code, culture, string catalog, and re-mirrors every open
            // window. Calling Localization.SetLanguage directly here
            // switched the strings but left direction resolving the
            // stale startup code (invoice header stayed LTR in Arabic).
            App.SetApplicationLanguage(_pref.Lang);

        // Number formats take effect program-wide at once: every
        // consumer reads NumFmt.Current (§3.2).
        NumFmt.Current = _pref.ToNumFmtSettings();
        SearchMatch.CurrentWordBeginnings = _pref.SearchByWordBeginnings;

        // Apply compact, per-area typography to every open window.
        try
        {
            UiScaleSvc.ApplyToAllOpenWindows(_pref);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "OptWin.Save.ApplyFont");
        }

        _statusBar.Text = T("Options.Saved");
    }

    private void ResetLayouts(WinPref.ResetKind kind)
    {
        if (!DlgSvc.ConfirmDestructive(this, T("Options.ResetConfirm"), Title, "Common.Reset", "Reset"))
            return;
        var company = AppState.CurrentCompanyCode ?? "no-company";
        var user = AppState.CurrentUser?.Username ?? "anonymous";
        WinPref.ResetUserState(company, user, kind);
        _statusBar.Text = T("Options.LayoutsReset");
    }

    private bool TryInt(TextBox box, string labelKey, out int value)
    {
        if (int.TryParse(box.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) ||
            int.TryParse(box.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out value))
            return true;
        MessageBox.Show(this, Tf("Options.InvalidNumber", T(labelKey)), Title,
            MessageBoxButton.OK, MessageBoxImage.Warning);
        box.Focus();
        return false;
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("Options.Title");
        _settingsSearchLabel.Text = T("Options.SearchSettings");
        AutomationProperties.SetName(_settingsSearch, T("Options.SearchSettings"));
        F2Ui.ApplyTexts(_labels, new List<(DataGridColumn, string)>(),
            new[] { _saveButton, _posButton, _approvalButton, _closeButton, _resetPositionsButton, _resetLayoutsButton, _resetAllButton, _btnBackup, _btnLogoPick, _btnLogoClear, _btnTestPage }, T);
        _printerDefaultItem.Content = T("Options.PrintSystemDefault");
        for (var i = 0; i < _sectionKeys.Count && i < _rail.Items.Count; i++)
            if (_rail.Items[i] is ListBoxItem item)
                item.Content = T(_sectionKeys[i]);
        foreach (var (label, key, scopeKey) in _sectionLabels)
            label.Text = $"{T(key)}  ·  {T(scopeKey)}";
        _fontDefaultItem.Content = T("Options.FontThemeDefault");
        foreach (var item in _cmbAppearance.Items.OfType<ComboBoxItem>())
            item.Content = T("Options.AppearanceChoice." + item.Tag);
        foreach (var item in _cmbFontScope.Items.OfType<ComboBoxItem>())
            item.Content = T("Options.FontScope." + item.Tag);
        _fontPreviewMenu.Text = T("Options.FontPreviewText");
        _fontPreviewHead.Text = T("Options.FontPreviewText");
        _fontPreviewBody.Text = T("Options.FontPreviewText");
        _fontPreviewSmall.Text = T("Options.FontPreviewText");
        RefreshNumSample();
        foreach (var item in _cmbPriceBasis.Items)
            if (item is ComboBoxItem basisItem)
                basisItem.Content = T("Options.PriceBasis." + basisItem.Tag);
        foreach (var item in _cmbScrapPolicy.Items)
            if (item is ComboBoxItem scrapItem)
                scrapItem.Content = T("Options.ScrapPolicy." + scrapItem.Tag);
        foreach (var item in _cmbDefPayment.Items)
            if (item is ComboBoxItem paymentItem)
                paymentItem.Content = T("Options.DefaultPayment." +
                    (string.IsNullOrEmpty(paymentItem.Tag as string) ? "Program" : paymentItem.Tag));
        foreach (var (check, key) in _checkKeys)
            check.Content = T(key);
    }
}
