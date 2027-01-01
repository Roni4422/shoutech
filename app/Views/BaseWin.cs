using System;
using System.Collections.Generic;
using System.Linq;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Specialized;
using System.Globalization;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using ShouTech.App.Services;
using ShouTech.App.Configuration;
using ShouTech.App.Localization;
using WpfApp = System.Windows.Application;

using ShouTech.Domain;
namespace ShouTech.App.Views;

/// <summary>
/// Mandatory abstract base class for every secondary window in ShouTech ERP.
///
/// Enforces the shell contract automatically for all derived windows:
///   1. Language        - re-localizes live when the shell language changes.
///   2. Flow direction  - RTL/LTR derived from the active language.
///   3. Central theme   - background/foreground resolve through DynamicResource.
///   4. User preferences- window geometry is persisted per user + company.
///   5. Context         - current company and current user are one property away.
///
/// Derived windows must override <see cref="ApplyLocalizedText"/> and route every
/// user-visible string through <see cref="T(string)"/>. No literal UI text is
/// allowed in any derived window.
/// </summary>
public abstract class BaseWin : Window, IUnsavedWork
{
    private bool _geometryWired;
    private EventHandler? _langHandler;

    /// <summary>Stable key used to store per-user geometry. Defaults to the class name.</summary>
    protected virtual string PrefKey => GetType().Name;

    /// <summary>
    /// Legacy per-window schedule tint name. Man 2026-12-24: rows
    /// are ONE color with white everywhere (white + the single
    /// central TableAlternateRowBrush zebra tint), so this is
    /// ignored centrally; only the row the user selects by mouse
    /// click is highlighted, in the distinct selection color.
    /// </summary>
    protected virtual string? ScheduleTintName => null;

    /// <summary>
    /// Essential actions of a tool/dialog window (full
    /// localization keys) stay visible; undeclared extras move
    /// to the action bar's right-click menu without losing any
    /// function. Entry/report/card windows follow the contract
    /// verbs instead (Man 2026-12-25).
    /// </summary>
    protected virtual string[]? EssentialActionKeys => null;

    /// <summary>Document working date (Man 2026-12-26): an invoice or
    /// voucher window opens on today; once the user changes its date,
    /// New — and the fresh document opened after Save — keeps that
    /// chosen date instead of jumping back to today. A cleared field
    /// falls back to today, the opening default.</summary>
    protected static DateTime PreservedDocumentDate(DatePicker datePicker)
        => (datePicker.SelectedDate ?? AppClock.Today).Date;

    /// <summary>
    /// Exempts the window from the button-minimum pass. Reserved for
    /// surfaces whose buttons ARE the interface (the POS touch
    /// screen); every exemption is listed with its reason in
    /// docs/BUTTON_MINIMUM_STUDY.md.
    /// </summary>
    protected virtual bool ButtonMinimumExempt => false;

    /// <summary>Close-only action bar (owner directive 2026-12-18,
    /// items directory): the window's bottom bar carries ONLY
    /// Close because every operation happens in the card window the
    /// directory opens (right-mouse menu), so the central six-main-
    /// buttons pass must not re-add New/Edit/Delete/Preview/Save or
    /// the Design button here. The bottom-close guarantee and the
    /// button-minimum overflow cap still apply.</summary>
    protected virtual bool CloseOnlyActionBar => false;

    /// <summary>Report windows carry only Preview / Print / Close
    /// as visible buttons (Man 2026-12-25). Entry windows and
    /// cards carry New / Edit / Delete / Cancel / Close, with
    /// Save replacing Edit inside the new/edit flow; invoices,
    /// vouchers and other printable entry documents add Preview
    /// and Print. RptBase sets this; a read-only report/list
    /// window outside RptBase overrides it.</summary>
    protected virtual bool IsReportWindow => false;

    /// <summary>Whole-program button contract (Man 2026-12-25).
    /// Auto classifies from the window family and the actions it
    /// really provides, so tool/dialog windows never grow fake
    /// New/Edit/Delete buttons. A window may state its kind
    /// explicitly when its name/actions would misclassify it.</summary>
    protected enum WindowButtonKind
    {
        Auto,
        Entry,
        PrintableEntry,
        Card,
        Report,
        Tool
    }

    protected virtual WindowButtonKind ButtonKind => WindowButtonKind.Auto;

    /// <summary>Card windows (owner 2026-12-18): item card, class
    /// card, customer card and other cards do NOT print — no
    /// Preview/Print/Design buttons there. Preview/Print belong
    /// to windows with tables / printable documents (invoices,
    /// vouchers, reports, schedules). Cards keep their main
    /// buttons without Preview (Class Card five buttons).</summary>
    protected virtual bool IsCardWindow => IsCardWindowName(GetType().Name);

    /// <summary>Card registry (owner 2026-12-18): the material-group
    /// and payment-method windows are cards although their names do
    /// not say Card; JobCardWin is a job/order window with a table,
    /// not a card, although its name does. Pure seam for tests.</summary>
    internal static bool IsCardWindowName(string? name) => name switch
    {
        null or "" or "JobCardWin" => false,
        "MatGroupWin" or "PayMethWin" or "ClsWin" or "CatWin" or "WhsWin" => true,
        _ => name.Contains("Card", StringComparison.Ordinal)
    };

    /// <summary>Segments a card never shows: Preview*, Print* and
    /// Design* (PrintPreview/PrintDesign twins included, not only
    /// the exact verbs). Pure seam for tests.</summary>
    internal static bool IsCardHiddenSegment(string? segment) =>
        segment is not null
        && (segment.StartsWith("Preview", StringComparison.Ordinal)
            || segment.StartsWith("Print", StringComparison.Ordinal)
            || segment.StartsWith("Design", StringComparison.Ordinal));

    internal static readonly string[] CardButtonVerbs =
        { "New", "Edit", "Delete", "Cancel", "Close" };

    /// <summary>Legacy marker: report windows show no visible
    /// Refresh button (Man 2026-12-25); refresh runs from filter
    /// Enter/change and the grid right-click menu.</summary>
    protected virtual bool HasTopRefresh => false;

    /// <summary>The print-design target bound to this window
    /// (owner 2026-12-18: the designer works with EVERY window;
    /// each window type designs its own report/invoice/card with
    /// its own design-file extension). Default: the mapped
    /// window-type target, or a derived per-window target.</summary>
    protected virtual PrnTgt PrintDesignTarget => PrnTgts.ForWindow(GetType().Name);

    /// <summary>False only for the designer window itself and
    /// surfaces that are not printable documents.</summary>
    protected virtual bool HasPrintDesign => true;

    /// <summary>The five entry buttons, in Man's order. Save is
    /// deliberately absent: it replaces Edit while a new/edit
    /// flow is active instead of expanding the row.</summary>
    internal static readonly string[] MainButtonVerbs =
        { "New", "Edit", "Delete", "Cancel", "Close" };

    /// <summary>Invoices/vouchers/printable entry documents:
    /// the five entry buttons plus Preview and Print, Close last
    /// as in reports.</summary>
    internal static readonly string[] PrintableButtonVerbs =
        { "New", "Edit", "Delete", "Cancel", "Preview", "Print", "Close" };

    internal static readonly string[] ReportButtonVerbs =
        { "Preview", "Print", "Close" };

    /// <summary>Owner 2026-12-23: in most windows the More
    /// button is replaced by Print; pressing Print
    /// opens a small window asking whether to print, with exactly
    /// three buttons Print / Design / Close. Cards never print
    /// (owner 2026-12-18), and the designer itself has no print
    /// design. Cards and tools never keep a More button either:
    /// secondary actions move to right-click. Pure seam.</summary>
    internal static readonly string[] PrintDialogButtons =
        { "Print", "Design", "Close" };

    internal static bool ShouldReplaceMoreWithPrint(
        bool isCardWindow, bool hasPrintDesign, bool closeOnlyActionBar) =>
        !isCardWindow && hasPrintDesign && !closeOnlyActionBar;

    /// <summary>Maps an action-key segment to the main verb it
    /// fulfils (Add fulfils New, Post fulfils Save, ...), or null.
    /// Pure seam for tests.</summary>
    internal static string? MainVerbForSegment(string? segment) => segment switch
    {
        "New" or "Add" or "Create" => "New",
        // EditItem / EditCard etc. are the Edit verb
        // (owner 2026-12-18: MatCard Edit looked dead because the
        // central pass injected a second, unwired Edit).
        // Open is NOT Edit: PurchaseAttachments.Open became the
        // invoice Edit button under the old synonym (audit
        // 2026-12-25). AddLine/AddRow are secondary row actions,
        // not the window's New.
        "Edit" or "Modify" => "Edit",
        _ when segment is not null && segment.StartsWith("Edit", StringComparison.Ordinal) => "Edit",
        "AddNew" => "New",
        "Delete" or "DeleteToBin" or "Remove" or "Purge" => "Delete",
        "Preview" or "PrintPreview" => "Preview",
        "Save" or "Post" => "Save",
        // SaveDesign / SaveCard etc. are the Save verb (same
        // duplicate-injection defect as EditItem above).
        _ when segment is not null && segment.StartsWith("Save", StringComparison.Ordinal) => "Save",
        // StockCountPost etc. fulfil Save (owner 2026-12-18: the
        // count window grew a duplicate injected Save bar).
        _ when segment is not null && segment.EndsWith("Post", StringComparison.Ordinal) => "Save",
        "Close" => "Close",
        "Cancel" => "Cancel",
        "Print" => "Print",
        "Refresh" => "Refresh",
        // Invoice recurring actions (Alt+س/ل/خ): only fire when
        // the window really carries that button.
        _ when segment is not null &&
            segment.StartsWith("Installment", StringComparison.Ordinal)
            => "Installments",
        "Collect" or "PayMethodsButton" => "Collect",
        "Discount" => "Discount",
        _ => null
    };

    /// <summary>Exempts the window from the 50% work-area first-open
    /// cap. Reserved for wide/tall working surfaces the owner asked
    /// to open large (chart of accounts, 2026-12-16: "COA small";
    /// items directory tall, 2026-12-18). The window is still
    /// trimmed to the work area and pulled inside it at first open;
    /// free resize/maximize afterwards, saved geometry still wins.</summary>
    protected virtual bool WorkAreaCapExempt => false;

    /// <summary>Opens filling the FULL bounds of the main (owner)
    /// window (owner 2026-12-18, Warehouse Inventory: «كامل حدود
    /// النافذة الرئيسية»). Applied on every open, so a saved smaller
    /// geometry never shrinks it back; free resize/maximize after
    /// opening still works. Without an owner it fills the work area.</summary>
    protected virtual bool OpenFullOwnerBounds => false;

    /// <summary>When false, geometry persistence is skipped (e.g. modal dialogs).</summary>
    protected virtual bool PersistGeometry => true;

    /// <summary>Standalone POS confinement (Man, 2026-12-09): when
    /// true this window IS the whole session (direct POS entry, no
    /// main window), so the program-wide shortcuts and context-menu
    /// items that open other program windows (Options, journal,
    /// chart, cards) are swallowed instead of escaping the till.
    /// In-window keys (search, F6 regions, Ctrl+W/Alt+X close back
    /// to login, F1 help, F9 information) keep working.</summary>
    protected virtual bool ShellShortcutsConfined => false;

    /// <summary>POS Total key (video/Phenix till pattern, ShouTech
    /// identity): a till window may claim plain F6 as its Total /
    /// payment key instead of region cycling. Returning true marks
    /// the key handled; Shift+F6 always keeps region cycling, and
    /// every non-till window keeps the Outlook F6 behaviour.</summary>
    protected virtual bool OnF6TotalKey() => false;
    /// <summary>Confinement is inherited through the owner chain
    /// (POS layout, 2026-12-17): a modal child opened from the
    /// standalone till (item card, barcode printing, movement
    /// report, customer card) is still inside the till session, so
    /// its shell-escape chords and Options context item stay
    /// swallowed exactly as on the till itself. Owner is assigned
    /// after construction, so this is evaluated at event time.</summary>
    protected bool EffectiveShellConfined
    {
        get
        {
            for (Window? window = this; window is BaseWin baseWin; window = window.Owner)
                if (baseWin.ShellShortcutsConfined)
                    return true;
            return false;
        }
    }

    /// <summary>F6 region cycling (Microsoft phase). A window whose
    /// F6 has a stronger domain meaning (the POS Total key,
    /// 2026-12-17) opts out here so the central handler does not
    /// swallow the key before the window's own handler runs.</summary>
    protected virtual bool RegionCycleKeyEnabled => true;

    /// <summary>Man 2026-12-30: program action shortcuts are
    /// Alt + Arabic letter on the left of the keyboard
    /// (ShouTech's own map: Alt+ف save, Alt+ط print, Alt+ت edit;
    /// full map in WindowShortcuts) and invoke this window's own
    /// buttons, so permissions and enabled state govern exactly
    /// as a click does. Recognized by physical key, so the chord
    /// survives switching Arabic/English layout. POS opts out:
    /// the till has its own operator keys (+ price, * quantity,
    /// / unit).</summary>
    protected virtual bool WindowActionShortcutsEnabled => true;

    /// <summary>Man 2026-12-30: arrows and Enter behave as ONE
    /// contract in every window (KeyContract): Enter commits the
    /// field and advances in Tab order, Shift+Enter/Up retreat,
    /// Down advances; Enter never saves or closes a document by
    /// itself. Declared exceptions opt out here and are named in
    /// the contract: POS (scan box, +/*// operators) and report
    /// windows (Enter executes the read-only report). Short modal
    /// dialogs and login/company/language are plain Windows with
    /// a safe IsDefault button and never reach this handler.</summary>
    protected virtual bool EnterContractEnabled => true;

    protected BaseWin()
    {
        // Direction FIRST, before the derived constructor builds any
        // content: layout code that reads FlowDirection while building
        // (form-grid margins, navigation glyphs, alignment choices)
        // must already see the live language direction, or an Arabic
        // window is assembled left-to-right and only partly mirrors
        // when Loaded re-applies it. OnBaseLoaded still re-applies the
        // full context (spacing/nav fixups) once the tree exists.
        ShellContext.ApplyToWindow(this);

        // Windows 11 DWM chrome (rounded corners + Mica) for every
        // secondary window; best effort, no-op where unsupported.
        Win11Chrome.Apply(this);

        // Central theme: brushes resolve through the application resource dictionaries
        // so any theme or accent change propagates without code behind.
        SetResourceReference(BackgroundProperty, "BackgroundBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        SetResourceReference(FontFamilyProperty, "ApplicationFontFamily");
        SetResourceReference(FontSizeProperty, "ApplicationFontSize");

        // Set owner to main window if available and not self
        if (WpfApp.Current?.MainWindow != null && WpfApp.Current.MainWindow != this)
        {
            try
            {
                Owner = WpfApp.Current.MainWindow;
            }
            catch (Exception exL53)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL53, "BaseWin.BaseWin");
                // Window owner assignment should never block window initialization
            }
        }

        // Central window treatment (new look, full windows):
        // every BaseWin window receives the central window
        // template, chrome commands and compact-field pass from
        // VisuId.ApplyWindow, so no window family keeps a
        // pre-refresh chrome. A window-local Style set later by
        // the derived constructor still wins.
        try
        {
            VisuId.ApplyWindow(this);
        }
        catch (Exception exApply)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exApply, "BaseWin.ApplyWindow");
            // Central styling must never block window creation.
        }

        PreviewKeyDown += OnHelpPreviewKeyDown;
        PreviewKeyDown += OnInfoPreviewKeyDown;
        KeyDown += OnInfoKeyDown;
        PreviewKeyDown += OnTabPreviewKeyDown;
        // Arrows in the tunnel (a text box would otherwise eat
        // Up/Down as caret moves); Enter on the bubble, so a
        // field's own semantic Enter handler (load this invoice,
        // ask, pick) runs first and the contract only advances
        // when nobody claimed the key.
        PreviewKeyDown += OnEnterContractPreviewKeyDown;
        KeyDown += OnEnterContractPreviewKeyDown;
        PreviewKeyDown += OnShortcutPreviewKeyDown;
        ContextMenuOpening += OnCentralContextMenuOpening;
        Loaded += OnBaseLoaded;
        Closed += OnBaseClosed;
    }

    /// <summary>
    /// The window's F1 help topic key (owner help decision
    /// 2026-11-24): by convention the window's class name; a window
    /// overrides this only when its topic deliberately differs.
    /// The audit's topic-key column is the enforcement mechanism —
    /// every window has a key, and the commercial-phase help index
    /// maps each key to its topic, index entry and keywords.
    /// </summary>
    public virtual string HelpTopicKey => GetType().Name;

    private void OnHelpPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.F1 || e.IsRepeat || this is HelpWin)
            return;

        e.Handled = true;
        try
        {
            var help = new HelpWin(HelpTopicKey) { Owner = this };
            ShouTech.App.Services.WindowActivator.ShowModeless(help, this);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "BaseWin.F1Help");
        }
    }

    /// <summary>
    /// F9 — the global Information Window (INFO_WINDOW_STUDY): opens
    /// InfoWin on this window's current selection when the window
    /// implements IInfoContextProvider; otherwise reopens it on the
    /// last published selection, and with no selection anywhere it
    /// opens on its localized empty state. InfoWin and HelpWin are
    /// excluded (InfoWin is the surface itself; HelpWin is modal
    /// reading item, not a data window).
    /// </summary>
    private void OnInfoPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.F9 || e.IsRepeat || this is InfoWin || this is HelpWin)
            return;

        // A designated lookup field owns F9 (its contextual search).
        if (ContextualSearchRegistry.TryOpen(Keyboard.FocusedElement as DependencyObject))
        {
            e.Handled = true;
            return;
        }
        // Otherwise F9 is NOT swallowed here: the tunnel continues
        // to the focused field/cell, whose own F9 handler (barcode
        // item pick, report item filter, grid editor) must
        // run first. Only when nobody handled it does the bubble
        // handler below open the Information window.
    }

    private void OnInfoKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.F9 || e.IsRepeat || e.Handled
            || this is InfoWin || this is HelpWin)
            return;

        e.Handled = true;
        try
        {
            if (this is IInfoContextProvider provider && provider.CurrentInfoRef is { } reference)
                InfoWin.ShowFor(reference, provider.CurrentInfoContext, this);
            else
                InfoWin.ShowLast(this);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "BaseWin.F9Info");
        }
    }

    /// <summary>
    /// Program shortcuts (Options -> Shortcuts map): Shift+F3
    /// Options, F11 journal voucher, Ctrl+F11 account chart, F5
    /// customer card, F7 item card, Shift+F7 warehouse card,
    /// Shift+F5 items group card, Alt+X exit (honors
    /// ConfirmOnExit at the shell). F1 help, F3 quick search and
    /// F9 information keep their established meanings.
    /// </summary>
    private void OnShortcutPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.IsRepeat || this is HelpWin) return;
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        try
        {
            if (TryWindowActionShortcut(ctrl, alt, shift, key))
            {
                e.Handled = true;
                return;
            }
            if (ctrl && key == Key.F && !alt)
            {
                // Field/table search priority (Microsoft phase
                // 2026-12-09): Ctrl+F in any window opens the first
                // schedule's search, or focuses the window's search
                // field when it has no schedule.
                e.Handled = true;
                OpenWindowSearch();
            }
            else if (key == Key.F6 && !ctrl && !alt && RegionCycleKeyEnabled)
            {
                // Till windows claim plain F6 as Total/payment
                // (OnF6TotalKey); otherwise Outlook/Windows region
                // navigation (Microsoft phase 2026-12-09): F6 cycles
                // the window's major regions, Shift+F6 reverses.
                e.Handled = true;
                if (shift || !OnF6TotalKey())
                    FocusNextRegion(shift);
            }
            else if (ctrl && key == Key.W && !alt)
            {
                // Windows/Office window-close chord; OnClosing still
                // runs, so the dirty-cancel confirmation is honored.
                e.Handled = true;
                Close();
            }
            else if (alt && key == Key.X)
            {
                e.Handled = true;
                // A modal child of the standalone till must not
                // close the session window behind it; on the till
                // itself Alt+X still closes back to login.
                if (!EffectiveShellConfined || ShellShortcutsConfined)
                    (WpfApp.Current.MainWindow as Window)?.Close();
            }
            else if (key == Key.F3 && !shift && !ctrl && !alt)
            {
                // F3 quick search (established meaning): same central
                // table/field search as Ctrl+F, from anywhere in the
                // window, not only when focus is already in a grid.
                e.Handled = true;
                OpenWindowSearch();
            }
            else if (EffectiveShellConfined
                     && ((shift && key == Key.F3) || key == Key.F11
                         || key == Key.F5 || key == Key.F7))
            {
                // Direct POS entry opens ONLY the POS: swallow the
                // shell-escape chords (Options/journal/chart/cards).
                e.Handled = true;
            }
            else if (shift && key == Key.F3 && this is not OptWin)
            {
                e.Handled = true;
                ShouTech.App.Services.WindowActivator.ShowModeless(new OptWin(), this);
            }
            else if (ctrl && key == Key.F11 && this is not CoaWin)
            {
                e.Handled = true;
                new CoaWin { Owner = this }.Show();
            }
            else if (key == Key.F11 && !shift && !ctrl && this is not JrnWin)
            {
                e.Handled = true;
                AppHost.ResolveCompanyService<JrnWin>().Show();
            }
            else if (shift && key == Key.F5 && this is not MatGroupWin)
            {
                e.Handled = true;
                new MatGroupWin { Owner = this }.Show();
            }
            else if (key == Key.F5 && !shift && !ctrl && this is not CstCard)
            {
                e.Handled = true;
                new CstCard { Owner = this }.Show();
            }
            else if (shift && key == Key.F7 && this is not WhsWin)
            {
                e.Handled = true;
                new WhsWin { Owner = this }.Show();
            }
            else if (key == Key.F7 && !shift && !ctrl && this is not MatCard)
            {
                e.Handled = true;
                new MatCard { Owner = this }.Show();
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "BaseWin.Shortcut");
        }
    }


    /// <summary>
    /// Man 2026-12-30: Tab moves field to field at WINDOW level.
    /// Reaching a grid lands on its first cell only; the next Tab
    /// leaves the grid for the fields/buttons below it (Shift+Tab
    /// reverses). Moving inside the grid is the arrows' and
    /// Enter's job, never Tab's. Field-to-field Tab outside grids
    /// keeps the native WPF order; only grid entry/exit is
    /// intercepted here, centrally for every window including
    /// late-created grids and tab pages. A multi-line editor that
    /// accepts Tab keeps it as text.
    /// </summary>
    private void OnTabPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key switch
        {
            Key.ImeProcessed => e.ImeProcessedKey,
            Key.System => e.SystemKey,
            _ => e.Key
        };
        if (key != Key.Tab || e.IsRepeat)
            return;
        var modifiers = Keyboard.Modifiers;
        if ((modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0)
            return;
        if (Keyboard.FocusedElement is TextBoxBase { AcceptsTab: true })
            return;
        try
        {
            var reverse = (modifiers & ModifierKeys.Shift) != 0;
            var stops = WindowTabStops();
            if (stops.Count == 0)
                return;
            var focused = Keyboard.FocusedElement as DependencyObject;
            var grid = AncestorDataGrid(focused);
            if (grid != null)
            {
                var at = stops.IndexOf(grid);
                if (at < 0)
                    return;
                var target = stops[
                    (at + (reverse ? -1 : 1) + stops.Count) % stops.Count];
                e.Handled = true;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    // A failed commit (unconvertible number,
                    // unresolved search cell) keeps the user in
                    // the cell, exactly as Enter does.
                    if (!grid.IsReadOnly &&
                        (!grid.CommitEdit(DataGridEditingUnit.Cell, true) ||
                         !grid.CommitEdit(DataGridEditingUnit.Row, true)))
                        return;
                    FocusTabStop(target);
                }), System.Windows.Threading.DispatcherPriority.Input);
                return;
            }
            var index = TabStopIndexOf(stops, focused);
            if (index < 0)
                return;
            var next = stops[
                (index + (reverse ? -1 : 1) + stops.Count) % stops.Count];
            if (next is DataGrid nextGrid)
            {
                e.Handled = true;
                Dispatcher.BeginInvoke(new Action(() =>
                    ShouTech.App.Interaction.DataGridTableBehavior
                        .FocusFirstCell(nextGrid)),
                    System.Windows.Threading.DispatcherPriority.Input);
            }
            // Otherwise native WPF Tab order moves field to field.
        }
        catch (Exception exTab)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed,
                exTab, "BaseWin.TabNavigation");
        }
    }

    /// <summary>Window tab stops in WPF order (explicit TabIndex
    /// first, then tree order), with every grid counting as ONE
    /// stop: its cells are reached by arrows/Enter, not Tab.
    /// Hidden, disabled and non-tab-stop elements never appear.</summary>
    private List<UIElement> WindowTabStops()
    {
        var stops = new List<UIElement>();
        void Walk(DependencyObject node)
        {
            if (node is DataGrid grid)
            {
                if (grid.IsVisible && grid.IsEnabled && grid.Focusable &&
                    grid.IsTabStop)
                    stops.Add(grid);
                return;
            }
            if (node is UIElement element && node is not Window &&
                element.Focusable && element.IsEnabled && element.IsVisible &&
                (element is not Control control || control.IsTabStop))
                stops.Add(element);
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                Walk(VisualTreeHelper.GetChild(node, i));
        }
        Walk(this);
        return stops
            .Select((element, order) => (element, order,
                index: KeyboardNavigation.GetTabIndex(element)))
            .OrderBy(stop => stop.index == int.MaxValue ? 1 : 0)
            .ThenBy(stop => stop.index)
            .ThenBy(stop => stop.order)
            .Select(stop => stop.element)
            .ToList();
    }

    private static int TabStopIndexOf(
        List<UIElement> stops, DependencyObject? focused)
    {
        for (var node = focused; node != null;
             node = WpfTree.ParentOf(node))
            if (node is UIElement element && stops.IndexOf(element) is var at
                && at >= 0)
                return at;
        return -1;
    }

    private static DataGrid? AncestorDataGrid(DependencyObject? node)
    {
        for (var current = node; current != null && current is not Window;
             current = WpfTree.ParentOf(current))
            if (current is DataGrid grid)
                return grid;
        return null;
    }

    private static void FocusTabStop(UIElement target)
    {
        if (target is DataGrid grid)
        {
            ShouTech.App.Interaction.DataGridTableBehavior
                .FocusFirstCell(grid);
            return;
        }
        target.Focus();
        Keyboard.Focus(target);
        if (target is TextBox box)
            box.SelectAll();
    }

    /// <summary>
    /// Man 2026-12-30, the unified arrows+Enter contract
    /// (KeyContract) executed centrally for every window,
    /// including late-created fields and tab pages: Enter in an
    /// ordinary field commits its binding and moves to the next
    /// field in the same logical order Tab uses (a grid is the
    /// next stop's first cell); Shift+Enter and Up move back,
    /// Down moves forward. A binding/validation failure keeps
    /// the user in the field — Enter never advances past an
    /// invalid value, and never saves or closes the document.
    /// Search fields, grids, lists, trees, tabs, buttons,
    /// multi-line text and open popups keep their declared
    /// context behaviour in their owning handler.
    /// </summary>
    private void OnEnterContractPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!EnterContractEnabled || e.IsRepeat)
            return;
        var key = e.Key switch
        {
            Key.ImeProcessed => e.ImeProcessedKey,
            Key.System => e.SystemKey,
            _ => e.Key
        };
        if (key is not (Key.Enter or Key.Return or Key.Up or Key.Down))
            return;
        // Phase split (see registration): arrows tunnel, Enter
        // bubbles after local semantic handlers.
        if (e.RoutedEvent == PreviewKeyDownEvent
            && key is Key.Enter or Key.Return
            && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
            return;
        // Shift+Enter is previous-field in every field context:
        // it tunnels here first so a local semantic Enter handler
        // (search/fetch/open) never fires on Shift+Enter.
        if (e.RoutedEvent == KeyDownEvent
            && key is Key.Up or Key.Down)
            return;
        if (e.Handled)
            return;
        var modifiers = Keyboard.Modifiers;
        var shift = (modifiers & ModifierKeys.Shift) != 0;
        var ctrl = (modifiers & ModifierKeys.Control) != 0;
        var alt = (modifiers & ModifierKeys.Alt) != 0;
        if (ctrl || alt)
            return;
        try
        {
            var focused = Keyboard.FocusedElement as DependencyObject;
            if (focused == null || AncestorDataGrid(focused) != null)
                return; // grid engine / report drill owns the key
            var context = EnterContextOf(focused);
            var action = ShouTech.App.Interaction.KeyContract.Decide(
                context,
                key is Key.Enter or Key.Return ? "Enter" : key.ToString(),
                shift, ctrl, alt);
            switch (action)
            {
                case ShouTech.App.Interaction.KeyContract.Action.Advance:
                    e.Handled = true;
                    AdvanceFieldFrom(focused, +1);
                    break;
                case ShouTech.App.Interaction.KeyContract.Action.Retreat:
                    e.Handled = true;
                    AdvanceFieldFrom(focused, -1);
                    break;
                case ShouTech.App.Interaction.KeyContract.Action.AcceptAndAdvance:
                    // Let the open popup accept its highlighted
                    // choice natively first; advance only if focus
                    // stayed on the same control afterwards.
                    var stay = focused;
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (Keyboard.FocusedElement is DependencyObject now
                            && (ReferenceEquals(now, stay) ||
                                IsDescendantOf(now, stay)))
                            AdvanceFieldFrom(stay, +1);
                    }), System.Windows.Threading.DispatcherPriority.Input);
                    break;
                // OpenSuggestions and Yield belong to the owning
                // search/native handler further down the tunnel.
            }
        }
        catch (Exception exEnter)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed,
                exEnter, "BaseWin.EnterContract");
        }
    }

    private static ShouTech.App.Interaction.KeyContract.Context
        EnterContextOf(DependencyObject focused)
    {
        for (var node = focused; node != null && node is not Window;
             node = WpfTree.ParentOf(node))
        {
            switch (node)
            {
                case TextBox { AcceptsReturn: true }:
                    return ShouTech.App.Interaction.KeyContract
                        .Context.MultiLine;
                case DatePicker { IsDropDownOpen: true }:
                case ComboBox { IsDropDownOpen: true }:
                    return ShouTech.App.Interaction.KeyContract
                        .Context.ComboOpen;
                case DatePicker:
                    return ShouTech.App.Interaction.KeyContract
                        .Context.DateField;
                case ComboBox:
                    return ShouTech.App.Interaction.KeyContract
                        .Context.ComboClosed;
                case TextBox textBox:
                    return ContextualSearchRegistry.OwnsEnter(textBox) ||
                           ContextualSearchRegistry.IsRegistered(textBox)
                        ? ShouTech.App.Interaction.KeyContract
                            .Context.SearchField
                        : ShouTech.App.Interaction.KeyContract
                            .Context.Field;
                case PasswordBox:
                    return ShouTech.App.Interaction.KeyContract
                        .Context.Field;
                case CheckBox:
                case RadioButton:
                    return ShouTech.App.Interaction.KeyContract
                        .Context.CheckOrRadio;
                case Button:
                    return ShouTech.App.Interaction.KeyContract
                        .Context.Button;
                case ListBox:
                case TreeView:
                case TabControl:
                    return ShouTech.App.Interaction.KeyContract
                        .Context.ListOrTree;
            }
        }
        return ShouTech.App.Interaction.KeyContract.Context.ListOrTree;
    }

    /// <summary>Commits the focused field's binding, then moves
    /// focus one stop in Tab order (wrapping like Tab; a grid
    /// stop lands on its first editable cell). A validation
    /// error keeps the user in the field with the value selected
    /// for correction. Also called by the search-suggestion
    /// control after a chosen/unique match is placed, so a
    /// search field continues the same entry flow.</summary>
    internal void AdvanceFieldFrom(DependencyObject from, int direction)
    {
        if (!CommitFieldBinding(from))
            return;
        var stops = WindowTabStops();
        if (stops.Count == 0)
            return;
        var index = TabStopIndexOf(stops, from);
        if (index < 0)
            return;
        var target = stops[
            (index + direction + stops.Count) % stops.Count];
        Dispatcher.BeginInvoke(new Action(() =>
            FocusTabStop(target)),
            System.Windows.Threading.DispatcherPriority.Input);
    }

    /// <summary>Pushes the field's edited value through its
    /// binding now (Enter commits, it does not wait for focus
    /// loss). Returns false when validation rejects the value:
    /// the user stays in the field, exactly as a failed grid
    /// commit keeps the user in the cell.</summary>
    private static bool CommitFieldBinding(DependencyObject focused)
    {
        DependencyObject? field = null;
        DependencyProperty? property = null;
        for (var node = focused; node != null && node is not Window;
             node = WpfTree.ParentOf(node))
        {
            switch (node)
            {
                case TextBox:
                    field = node;
                    property = TextBox.TextProperty;
                    break;
                case ComboBox combo:
                    field = node;
                    property = combo.IsEditable
                        ? ComboBox.TextProperty
                        : Selector.SelectedItemProperty;
                    break;
                case DatePicker:
                    field = node;
                    property = DatePicker.SelectedDateProperty;
                    break;
                case CheckBox:
                case RadioButton:
                    field = node;
                    property = ToggleButton.IsCheckedProperty;
                    break;
            }
            if (field != null)
                break;
        }
        if (field == null || property == null)
            return true;
        BindingOperations.GetBindingExpression(field, property)
            ?.UpdateSource();
        if (!Validation.GetHasError(field))
            return true;
        if (field is TextBox box)
            box.SelectAll();
        return false;
    }

    /// <summary>Alt+Arabic action shortcut (WindowShortcuts map):
    /// invokes this window's own button for the verb — the same
    /// handler, permission and enabled state as a click. A
    /// disabled or absent action swallows the chord and does
    /// nothing; it never bypasses the button. Search opens the
    /// central window search; Close falls back to closing the
    /// window when it carries no Close button of its own.</summary>
    private bool TryWindowActionShortcut(
        bool ctrl, bool alt, bool shift, Key key)
    {
        if (!WindowActionShortcutsEnabled || this is HelpWin)
            return false;
        var action = ShouTech.App.Interaction.WindowShortcuts.ActionFor(
            ctrl, alt, shift, key.ToString());
        if (action == null)
            return false;
        if (action == "Search")
        {
            OpenWindowSearch();
            return true;
        }
        if (action == "Save" && _editCarrierShowsSave &&
            _hiddenSaveButton is { IsEnabled: true } hiddenSave)
        {
            InvokeOverflowAction(hiddenSave);
            Dispatcher.BeginInvoke(new Action(SyncEditCarrier),
                System.Windows.Threading.DispatcherPriority.Background);
            return true;
        }
        var candidates = new List<Button>();
        CollectButtons(this, candidates);
        foreach (var (_, entries) in _overflowMenus)
            foreach (var (source, _) in entries)
                if (!candidates.Contains(source))
                    candidates.Add(source);
        var matches = candidates
            .Where(b => MainVerbForSegment(PrimarySegment(b)) == action)
            .ToList();
        // While the Edit button carries Save, Alt+ت must not
        // press it (that would save); Edit is unavailable then.
        if (action == "Edit" && _editCarrierShowsSave)
            matches.RemoveAll(b => ReferenceEquals(b, _editCarrierButton));
        var button = matches.FirstOrDefault(
                b => b.IsVisible && b.IsEnabled)
            ?? matches.FirstOrDefault(b => b.IsEnabled);
        if (button != null)
            InvokeOverflowAction(button);
        else if (action == "Close")
            Close();
        return true;
    }

    private readonly Dictionary<Button, string?> _shortcutTipBase = new();

    /// <summary>Shows each action button's Alt+Arabic shortcut in
    /// its tooltip, in the active language, so the map is
    /// discoverable on the button itself.</summary>
    private void ApplyShortcutToolTips()
    {
        if (!WindowActionShortcutsEnabled)
            return;
        try
        {
            var buttons = new List<Button>();
            CollectButtons(this, buttons);
            foreach (var button in buttons)
            {
                var verb = ReferenceEquals(button, _editCarrierButton) &&
                           _editCarrierShowsSave
                    ? "Save"
                    : MainVerbForSegment(PrimarySegment(button));
                var gesture = ShouTech.App.Interaction.WindowShortcuts
                    .GestureFor(verb);
                if (gesture == null)
                    continue;
                if (!_shortcutTipBase.TryGetValue(button, out var baseTip))
                {
                    baseTip = button.ToolTip as string;
                    _shortcutTipBase[button] = baseTip;
                }
                var label = ButtonLabelText(button) ??
                            AutomationProperties.GetName(button);
                button.ToolTip = string.IsNullOrWhiteSpace(baseTip)
                    ? string.IsNullOrWhiteSpace(label)
                        ? gesture
                        : $"{label} ({gesture})"
                    : $"{baseTip} ({gesture})";
            }
        }
        catch (Exception exTip)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed,
                exTip, "BaseWin.ApplyShortcutToolTips");
        }
    }

    // Phenix-10 right-mouse pattern (2026-12-09): Info Window /
    // properties on top for the selected item, then actions fitting
    // the clicked field/list/window. Central menu for ALL BaseWin
    // windows; own menus preserved, no dead items, RTL/LTR follows
    // window, ContextMenu key/Shift+F10 same path.
    private void OnCentralContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        try
        {
            FrameworkElement? element = null;
            for (var node = e.OriginalSource as DependencyObject;
                 node != null && node != this;
                 node = WpfTree.ParentOf(node))
            {
                if (node is FrameworkElement fe)
                {
                    element ??= fe;
                    // Defer only to a real own menu; a bare grid/tree
                    // without one still gets the central menu.
                    if (fe.ContextMenu != null)
                        return;
                }
            }
            element ??= this;
            var menu = new ContextMenu { FlowDirection = FlowDirection };
            AutomationProperties.SetName(menu, Title);
            void Add(string key, Action action, bool enabled = true)
            {
                // No dead entries (Man 2026-12-24): a field action
                // that cannot run now does not appear greyed.
                if (!enabled) return;
                var item = new MenuItem { Header = T(key) };
                AutomationProperties.SetName(item, T(key));
                item.Click += (_, _) =>
                {
                    try { action(); }
                    catch (Exception ex) { AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "BaseWin.ContextMenu"); }
                };
                menu.Items.Add(item);
            }
            void AddSeparator()
            {
                if (menu.Items.Count > 0 && menu.Items[^1] is not Separator)
                    menu.Items.Add(new Separator());
            }
            var hasInfo = (this is IInfoContextProvider provider && provider.CurrentInfoRef != null)
                || InfoContextHub.LastRef != null;
            // Item Movement (owner 2026-12-18): right-mouse
            // anywhere a item is the current selection opens
            // حركة مادة preset to that item, centrally.
            var moveRef = this is IInfoContextProvider moveProvider
                ? moveProvider.CurrentInfoRef
                : InfoContextHub.LastRef;
            var moveCode = Reports.MatMoveEntry.ResolveCode(moveRef);
            if (moveCode != null)
            {
                Add("Inventory.ItemMovement",
                    () => Reports.MatMoveEntry.Open(this, moveCode));
                AddSeparator();
            }
            if (hasInfo)
            {
                Add("Context.Information", () =>
                {
                    if (this is IInfoContextProvider p && p.CurrentInfoRef is { } reference)
                        InfoWin.ShowFor(reference, p.CurrentInfoContext, this);
                    else
                        InfoWin.ShowLast(this);
                });
                AddSeparator();
            }
            // Fields outside tables (Man 2026-12-24) get their own
            // set, different from table cells: a lookup field offers
            // its entity search, a date field today/clear, a text
            // field cut/copy/paste/select-all/clear.
            var datePicker = FindAncestor<DatePicker>(e.OriginalSource as DependencyObject);
            var textBox = datePicker == null
                ? FindAncestor<TextBox>(e.OriginalSource as DependencyObject)
                : null;
            var combo = FindAncestor<ComboBox>(e.OriginalSource as DependencyObject);
            var list = FindAncestor<ListBox>(e.OriginalSource as DependencyObject);
            DependencyObject? lookupField = null;
            for (var node = e.OriginalSource as DependencyObject;
                 node != null && node != this;
                 node = WpfTree.ParentOf(node))
            {
                if (ContextualSearchRegistry.IsRegistered(node))
                {
                    lookupField = node;
                    break;
                }
            }
            if (lookupField != null)
            {
                var field = lookupField;
                Add("Common.Search", () => ContextualSearchRegistry.TryOpen(field));
                AddSeparator();
            }
            if (datePicker != null)
            {
                var editableDate = datePicker.IsEnabled;
                Add("Common.Today", () => datePicker.SelectedDate = AppClock.Today,
                    editableDate);
                Add("Context.Clear", () => datePicker.SelectedDate = null,
                    editableDate && datePicker.SelectedDate != null);
                AddSeparator();
            }
            if (textBox != null)
            {
                var editable = !textBox.IsReadOnly && textBox.IsEnabled;
                Add("Context.Cut", () => textBox.Cut(), editable && textBox.SelectionLength > 0);
                Add("Context.Copy", () => textBox.Copy(), textBox.SelectionLength > 0);
                Add("Context.Paste", () => textBox.Paste(), editable && Clipboard.ContainsText());
                Add("Common.SelectAll", () => { textBox.Focus(); textBox.SelectAll(); }, textBox.Text.Length > 0);
                Add("Context.Clear", () => { textBox.Clear(); textBox.Focus(); }, editable && textBox.Text.Length > 0);
                AddSeparator();
            }
            else if (combo != null)
            {
                Add("Context.Copy", () => { if (!string.IsNullOrEmpty(combo.Text)) Clipboard.SetText(combo.Text); },
                    !string.IsNullOrEmpty(combo.Text));
                Add("Context.Paste", () => { if (Clipboard.ContainsText()) combo.Text = Clipboard.GetText().Trim(); },
                    combo.IsEditable && combo.IsEnabled && Clipboard.ContainsText());
                AddSeparator();
            }
            else if (list != null)
            {
                Add("Context.Copy", () =>
                {
                    var text = list.SelectedItem?.ToString();
                    if (!string.IsNullOrEmpty(text)) Clipboard.SetText(text);
                }, list.SelectedItem != null);
                Add("Common.SelectAll", () => list.SelectAll(),
                    list.Items.Count > 0 && list.SelectionMode != SelectionMode.Single);
                AddSeparator();
            }
            if (lookupField == null)
                Add("Common.Search", OpenWindowSearch);
            if (this is not OptWin && !EffectiveShellConfined)
                Add("Options.Title", () => ShouTech.App.Services.WindowActivator.ShowModeless(new OptWin(), this));
            if (this is not HelpWin && AppHost.Permissions.Has(PermCat.Help.View))
                Add("Menu.Help", () => ShouTech.App.Services.WindowActivator.ShowModeless(new HelpWin(HelpTopicKey), this));
            if (menu.Items.Count == 0) return;
            element.ContextMenu = menu;
            menu.PlacementTarget = element;
            menu.IsOpen = true;
            e.Handled = true;
            menu.Closed += (_, _) =>
            {
                if (ReferenceEquals(element.ContextMenu, menu)) element.ContextMenu = null;
            };
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "BaseWin.ContextMenuOpening");
        }
    }

    protected static TElement? FindAncestor<TElement>(DependencyObject? node)
        where TElement : DependencyObject
    {
        for (var current = node; current != null;
             current = WpfTree.ParentOf(current))
        {
            if (current is TElement match) return match;
            if (current is Window) return null;
        }
        return null;
    }

    private void OpenWindowSearch()
    {
        var grids = new List<DataGrid>();
        var boxes = new List<TextBox>();
        void Walk(DependencyObject node)
        {
            if (node is DataGrid grid && grid.IsVisible)
                grids.Add(grid);
            if (node is TextBox box && box.IsVisible && box.IsEnabled && !box.IsReadOnly)
                boxes.Add(box);
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                Walk(VisualTreeHelper.GetChild(node, i));
        }
        Walk(this);
        var focusedGrid = grids.FirstOrDefault(g => g.IsKeyboardFocusWithin);
        if (focusedGrid != null)
        {
            GridSearchBehavior.OpenSearch(focusedGrid);
            return;
        }
        var searchBox = boxes.FirstOrDefault(box =>
            (AutomationProperties.GetName(box)?.Contains(
                T("Common.Search"), StringComparison.CurrentCultureIgnoreCase) ?? false) ||
            box.Name.Contains("Search", StringComparison.OrdinalIgnoreCase));
        if (searchBox != null)
        {
            searchBox.Focus();
            searchBox.SelectAll();
            return;
        }
        if (grids.Count > 0)
        {
            grids[0].Focus();
            GridSearchBehavior.OpenSearch(grids[0]);
            return;
        }
        if (boxes.Count > 0)
        {
            boxes[0].Focus();
            boxes[0].SelectAll();
        }
    }

    private void FocusNextRegion(bool reverse)
    {
        if (Content is not DependencyObject content)
            return;
        var regions = new List<UIElement>();
        IEnumerable<DependencyObject> roots = content is Panel panel
            ? panel.Children.OfType<DependencyObject>()
            : new[] { content };
        foreach (var root in roots)
        {
            var first = FirstFocusable(root);
            if (first != null && !regions.Contains(first))
                regions.Add(first);
        }
        if (regions.Count == 0)
            return;
        var focused = Keyboard.FocusedElement as DependencyObject;
        var current = -1;
        for (var i = 0; i < regions.Count; i++)
        {
            if (focused != null && IsDescendantOf(focused, regions[i]))
            {
                current = i;
                break;
            }
        }
        var next = current < 0
            ? 0
            : (current + (reverse ? -1 : 1) + regions.Count) % regions.Count;
        regions[next].Focus();
        Keyboard.Focus(regions[next]);
    }

    private static UIElement? FirstFocusable(DependencyObject root)
    {
        var pending = new Stack<DependencyObject>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (current is UIElement element &&
                element.Focusable && element.IsEnabled && element.IsVisible &&
                current is not Window)
                return element;
            var children = LogicalTreeHelper.GetChildren(current)
                .OfType<DependencyObject>().ToList();
            for (var i = children.Count - 1; i >= 0; i--)
                pending.Push(children[i]);
        }
        return null;
    }

    private static bool IsDescendantOf(DependencyObject node, DependencyObject ancestor)
    {
        for (DependencyObject? current = node; current != null;
             current = LogicalTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, ancestor))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Publishes this window's current selection's current selection to the information
    /// hub (a visible InfoWin in Follow mode tracks it live). Windows
    /// implementing IInfoContextProvider call this whenever their
    /// selection changes.
    /// </summary>
    protected void PublishInfoSelection()
    {
        if (this is IInfoContextProvider provider)
            InfoContextHub.Publish(provider.CurrentInfoRef, provider.CurrentInfoContext);
    }

    /// <summary>Localization service owned by the application shell.</summary>
    protected static ILocSvc? LocSvc => (WpfApp.Current as App)?.Localization;

    /// <summary>Translates a resource key using the active language.</summary>
    protected static string T(string key) => LocSvc?.GetString(key) ?? key;

    // CA1863: cache CompositeFormat instances for repeatedly used
    // localized format patterns (the BinWin/BcdGenWin pattern, held
    // centrally here so every window formats the same way).
    private static readonly ConcurrentDictionary<string, CompositeFormat> CompositeFormats = new();

    /// <summary>
    /// Translates a resource key and formats it with the supplied
    /// arguments in the current culture — the one sanctioned way to
    /// build a localized message with placeholders.
    /// </summary>
    protected static string Tf(string key, params object?[] args)
    {
        var format = CompositeFormats.GetOrAdd(T(key), static value => CompositeFormat.Parse(value));
        return string.Format(CultureInfo.CurrentCulture, format, args);
    }

    /// <summary>
    /// The one sanctioned way for a window to surface a caught
    /// failure (all-sections upgrade Batch 1): the failure is
    /// reported through the central error catalog first — the
    /// AppError code when the exception carries one, otherwise
    /// WindowOperationFailed — so every window error leaves a
    /// catalog-coded log line, then the dialog shows the coded
    /// catalog message (message, hint, error number) for an
    /// AppError or the exception's message otherwise. A catch that
    /// shows a raw MessageBox without this report is a defect;
    /// tools/audit_error_reporting.py enforces it.
    /// </summary>
    protected void ReportWindowError(Exception ex, MessageBoxImage image = MessageBoxImage.Error)
    {
        AppHost.Errors.Report(
            ex is AppError appError ? appError.Code : ErrorCodes.WindowOperationFailed,
            ex, GetType().Name);
        if (ex is AppError coded)
        {
            var info = AppHost.Errors.Resolve(coded.Code, coded.Args.ToArray());
            var body = info.Message;
            if (!string.IsNullOrWhiteSpace(info.Hint))
                body += $"{Environment.NewLine}{Environment.NewLine}{info.Hint}";
            body += $"{Environment.NewLine}{Environment.NewLine}(Error {info.Code})";
            ShowByImage(body, T("Common.Error"), image);
            return;
        }
        ShowByImage(ex.Message, Title, image);
    }

    private void ShowByImage(string message, string title, MessageBoxImage image)
    {
        if (image == MessageBoxImage.Warning) DlgSvc.Warning(this, message, title);
        else if (image == MessageBoxImage.Information) DlgSvc.Info(this, message, title);
        else DlgSvc.Error(this, message, title);
    }

    /// <summary>Localized caption of the active company (empty before login).</summary>
    protected static string CurrentCompanyDisplay => AppState.CurrentCompanyDisplayName;

    /// <summary>Display name of the currently authenticated user.</summary>
    protected static string CurrentUserDisplay => AppState.CurrentUser?.FullName ?? string.Empty;

    /// <summary>Active company code for database connection context.</summary>
    protected static string CurrentCompanyCode => AppState.CurrentCompanyCode ?? string.Empty;

    /// <summary>Active database provider (sqlite or postgresql).</summary>
    protected static string CurrentDatabaseProvider =>
        DatabaseRuntime.IsPostgreSql() ? "postgresql" : "sqlite";

    /// <summary>Active user ID for audit and context purposes.</summary>
    protected static string CurrentUserId => AppState.CurrentUser?.Username ?? string.Empty;

    /// <summary>
    /// Applies every user-visible string of the window. Called once on load and
    /// again automatically whenever the shell language changes at runtime.
    /// </summary>
    protected abstract void ApplyLocalizedText();

    // ================================================================
    // FORM PROPORTIONS — the Phenix layout rule (docs/WINDOW_PROPORTIONS.md)
    //
    // Every form is ONE shared column grid: a fixed side-label column
    // beside each field column, field columns star-sized. Field edges
    // therefore align vertically across ALL rows of the form, a row
    // with fewer fields subdivides the same total width by column
    // spans (full / half / third / quarter), and every group in the
    // window repeats the same span scheme. Labels sit BESIDE their
    // field — never above it. Under RTL the grid mirrors as a whole,
    // so the label stays beside its field.
    //
    // Build a form with CreateFormGrid(pairs) where "pairs" is the
    // largest number of label+field pairs in any row, then place each
    // field with AddFormField. Fields carry NO Width/Height of their
    // own: height comes from the central field styles (FieldHeight =
    // 22) and width from the column they sit in.
    //
    // Side labels created here carry the central VisuTextBlockLabelStyle
    // (Themes/VisuId.xaml), which owns the label contract: text aligns
    // to the reading-start edge of the label column — the edge adjacent
    // to the field — resolved from the window's FlowDirection by the
    // style's triggers, in LTR and RTL alike. Do not re-derive label
    // alignment in a window; that is how MatCard's local copy inverted
    // RTL and pushed Arabic labels to the far edge of their columns.
    // ================================================================

    /// <summary>Man 2026-12-30 density: exactly 2px vertically
    /// below every form field row (vertical only). One central
    /// number (FldLbl.FormRowGap); no window declares its
    /// own row spacing.</summary>
    protected static readonly Thickness FormFieldMargin =
        new(0, 0, 0, FldLbl.FormRowGap);

    /// <summary>Label beside its field: one small fixed horizontal
    /// gap on the logical end side (the field side; mirrors in
    /// RTL) plus the same 2px row gap below. The colon itself is
    /// appended centrally by ApplyFieldLabelContract.</summary>
    protected static readonly Thickness FormLabelMargin =
        new(0, 0, FldLbl.FormLabelGap, FldLbl.FormRowGap);

    /// <summary>
    /// Creates the one shared column grid of a form: <paramref name="pairs"/>
    /// repetitions of (label column = FormLabelWidth, field column = *).
    /// </summary>
    protected static Grid CreateFormGrid(int pairs)
        => CreateFormGrid(Enumerable.Repeat(1.0, pairs).ToArray());

    /// <summary>Proportional variant: each pair's field column
    /// carries its own star weight, so a currency/rate field is
    /// narrow and a memo wide instead of every field stretching
    /// to the same width (Man 2026-12-25, journal header).</summary>
    protected static Grid CreateFormGrid(params double[] fieldWeights)
    {
        var grid = new Grid { Tag = "SharedFormGrid" };
        foreach (var weight in fieldWeights)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(VisuId.FormLabelWidth) });
            grid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(Math.Max(0.2, weight), GridUnitType.Star)
            });
        }
        return grid;
    }

    /// <summary>
    /// Places a side label (localized by <paramref name="key"/>, re-localized
    /// by the windows' Tag tree-walk) and its field into the form grid.
    /// <paramref name="spanPairs"/> &gt; 1 makes the field span that many
    /// pairs, so a wide field (name, address, memo) still ends exactly on
    /// the shared column edges of the rows above and below it.
    /// </summary>
    protected static void AddFormField(Grid grid, int row, int pair, string key, UIElement control, int spanPairs = 1)
    {
        EnsureFormRow(grid, row);
        var label = new TextBlock
        {
            Text = FldLbl.WithColon(T(key), ShellContext.LanguageCode),
            Tag = key,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = FormLabelMargin
        };
        label.SetResourceReference(StyleProperty, "VisuTextBlockLabelStyle");
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        Grid.SetRow(label, row);
        Grid.SetColumn(label, pair * 2);
        grid.Children.Add(label);
        PlaceFormControl(grid, row, pair, control, spanPairs);
    }

    /// <summary>
    /// List-registered variant of
    /// <see cref="AddFormField(Grid, int, int, string, UIElement, int)"/> for
    /// windows that localize through a label registry (the ProjWin pattern):
    /// the side label is added to <paramref name="labels"/> so the window's
    /// ApplyLocalizedText can set its text from the key, exactly as the old
    /// per-window Labeled helpers did.
    /// </summary>
    protected static void AddFormField(
        List<(TextBlock Label, string Key)> labels,
        Grid grid, int row, int pair, string key, UIElement control, int spanPairs = 1)
    {
        EnsureFormRow(grid, row);
        var label = new TextBlock
        {
            Text = FldLbl.WithColon(T(key), ShellContext.LanguageCode),
            Tag = key,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = FormLabelMargin
        };
        label.SetResourceReference(StyleProperty, "VisuTextBlockLabelStyle");
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        labels.Add((label, key));
        Grid.SetRow(label, row);
        Grid.SetColumn(label, pair * 2);
        grid.Children.Add(label);
        PlaceFormControl(grid, row, pair, control, spanPairs);
    }

    /// <summary>
    /// Places a control that carries its own caption (a CheckBox) or needs
    /// no label into the field cell of the form grid, leaving the label
    /// cell empty so the column edges stay aligned.
    /// </summary>
    protected static void AddFormElement(Grid grid, int row, int pair, UIElement control, int spanPairs = 1)
    {
        EnsureFormRow(grid, row);
        PlaceFormControl(grid, row, pair, control, spanPairs);
    }

    private static void EnsureFormRow(Grid grid, int row)
    {
        while (grid.RowDefinitions.Count <= row)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
    }

    private static void PlaceFormControl(Grid grid, int row, int pair, UIElement control, int spanPairs)
    {
        ApplyFieldStyle(control);
        if (control is FrameworkElement fe)
        {
            fe.Margin = FormFieldMargin;
            if (control is CheckBox or RadioButton)
                fe.VerticalAlignment = VerticalAlignment.Center;
        }
        Grid.SetRow(control, row);
        Grid.SetColumn(control, pair * 2 + 1);
        if (spanPairs > 1)
            Grid.SetColumnSpan(control, spanPairs * 2 - 1);
        grid.Children.Add(control);
    }

    /// <summary>
    /// Applies the central input style for the control type, so every field
    /// in every form carries the dynamic minimum height (FieldHeight token) from
    /// the theme instead of a local size.
    /// </summary>
    protected static void ApplyFieldStyle(UIElement control)
    {
        switch (control)
        {
            case TextBox textBox:
                textBox.SetResourceReference(StyleProperty, "VisuTextBoxStyle");
                break;
            case ComboBox comboBox:
                comboBox.SetResourceReference(StyleProperty, "VisuComboBoxStyle");
                // Issue 40 classification: a combo bound to records
                // (DisplayMemberPath/SelectedValuePath) is an entity
                // picker, not a fixed choice — it must search in
                // place by typing, never force scroll-only picking.
                // Fixed-choice combos (status/type/format lists of
                // plain strings) stay non-editable dropdowns.
                if (!string.IsNullOrEmpty(comboBox.DisplayMemberPath) ||
                    !string.IsNullOrEmpty(comboBox.SelectedValuePath))
                {
                    comboBox.IsEditable = true;
                    comboBox.IsTextSearchEnabled = true;
                    if (!string.IsNullOrEmpty(comboBox.DisplayMemberPath))
                        System.Windows.Controls.TextSearch.SetTextPath(
                            comboBox, comboBox.DisplayMemberPath);
                }
                break;
            case DatePicker datePicker:
                datePicker.SetResourceReference(StyleProperty, "Win11DatePickerStyle");
                break;
            case PasswordBox passwordBox:
                passwordBox.SetResourceReference(StyleProperty, "VisuPasswordBoxStyle");
                break;
            // A composite field host (lookup field = textbox + search
            // button, currency + equivalence, doc-number strip) carries
            // the real inputs inside it: style every descendant input
            // so wrapped fields carry the central compact field style.
            case Panel panel:
                foreach (UIElement child in panel.Children)
                    ApplyFieldStyle(child);
                break;
            case ContentControl contentControl when contentControl.Content is UIElement content:
                ApplyFieldStyle(content);
                break;
            case Decorator decorator when decorator.Child != null:
                ApplyFieldStyle(decorator.Child);
                break;
        }
    }

    /// <summary>
    /// The serial/auto-number field in every entry window is a search
    /// field only: typing another number fetches the matching saved
    /// record, while the stored number itself can never be edited
    /// through this box. Enter and leaving the field both fetch. A
    /// failed or cancelled fetch restores the current record number,
    /// or the last-number-plus-one preview on a new record. Digits are
    /// normalized to Western 0-9 before searching and display.
    /// </summary>
    protected void AttachSerialSearch(
        TextBox numberBox,
        Func<string, Task<bool>> fetchByNumber,
        Func<string> currentNumber)
    {
        ArgumentNullException.ThrowIfNull(numberBox);
        ArgumentNullException.ThrowIfNull(fetchByNumber);
        ArgumentNullException.ThrowIfNull(currentNumber);
        if (string.Equals(numberBox.Tag as string, "SerialSearch", StringComparison.Ordinal))
            return;

        numberBox.Tag = "SerialSearch";
        numberBox.IsReadOnly = false;
        numberBox.Focusable = true;
        numberBox.IsTabStop = true;
        numberBox.TextAlignment = TextAlignment.Center;

        async Task FetchTypedAsync()
        {
            var typed = LangDirSv.WesternDigits(numberBox.Text?.Trim());
            var current = LangDirSv.WesternDigits(currentNumber()?.Trim());
            if (typed.Length == 0 ||
                string.Equals(typed, current, StringComparison.OrdinalIgnoreCase))
            {
                numberBox.Text = current;
                return;
            }

            numberBox.Text = typed;
            var fetched = false;
            try
            {
                fetched = await fetchByNumber(typed);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(
                    ErrorCodes.NavigationFailed, ex,
                    $"{GetType().Name}.SerialSearch");
            }

            if (!fetched)
                numberBox.Text = LangDirSv.WesternDigits(currentNumber()?.Trim());
        }

        numberBox.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Return))
                return;
            e.Handled = true;
            _ = FetchTypedAsync();
        };
        numberBox.LostFocus += (_, _) => _ = FetchTypedAsync();
    }

    /// <summary>
    /// Owner search rule (2026-12-16): pressing Enter in a search /
    /// lookup field runs the search (or opens the search window) —
    /// the side button is never the only way. PreviewKeyDown so a
    /// dialog's default button cannot steal the Enter first.
    /// </summary>
    protected static void AttachEnterAction(Control field, Action action)
    {
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(action);
        field.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Return) || e.IsRepeat)
                return;
            // A combo box uses Enter to commit its drop-down choice;
            // only run the action when the drop-down is closed.
            if (field is ComboBox { IsDropDownOpen: true })
                return;
            e.Handled = true;
            action();
        };
    }

    /// <summary>
    /// Owner search rule (2026-12-16): choosing / finding a record
    /// moves to its table row and highlights it (the central
    /// TableSelectedBrush row/cell styles carry the colour). Sets
    /// the selected item, the current cell and scrolls the row into
    /// view without stealing keyboard focus from the search field.
    /// </summary>
    protected static void SelectGridRow(DataGrid grid, object? item)
    {
        if (item is null)
            return;
        grid.SelectedItem = item;
        if (grid.Columns.Count > 0)
            grid.CurrentCell = new DataGridCellInfo(item, grid.Columns[0]);
        grid.ScrollIntoView(item);
    }

    /// <summary>Selects the first real row of a grid, if any.</summary>
    protected static void SelectFirstGridRow(DataGrid grid)
    {
        foreach (var item in grid.Items)
        {
            if (item is null || item == CollectionView.NewItemPlaceholder)
                continue;
            SelectGridRow(grid, item);
            return;
        }
    }

    /// <summary>Next serial preview: last saved number plus one.</summary>
    internal static long ResolveNextSerialNumber(IEnumerable<long> savedNumbers)
    {
        ArgumentNullException.ThrowIfNull(savedNumbers);
        var last = 0L;
        foreach (var number in savedNumbers)
            if (number > last)
                last = number;
        return last == long.MaxValue ? last : last + 1;
    }

    /// <summary>
    /// Shared arrow target. A new record sits one position past the
    /// last saved record, so Previous reaches the last record and
    /// Next has nowhere further to go.
    /// </summary>
    internal static int ResolveSerialNavigationTarget(
        int currentIndex, int recordCount, int offset)
    {
        if (recordCount <= 0) return -1;
        if (offset == int.MinValue) return 0;
        if (offset == int.MaxValue) return recordCount - 1;
        // The blank new record sits at index recordCount; Next from
        // there stays on the new record instead of jumping back.
        if (currentIndex >= recordCount && offset > 0) return recordCount;
        return Math.Clamp(currentIndex + offset, 0, recordCount - 1);
    }

    /// <summary>
    /// Builds the shared compact record-number strip for data-entry windows.
    /// The whole serial group sits at the END of the reading direction
    /// (physical right in LTR, physical left in RTL) through the central
    /// FlowAlign.End binding. Navigation and typed-number fetch are
    /// delegated to the owning window; this class owns the UI contract.
    /// </summary>
    protected StackPanel CreateRecordNumberBar(
        TextBox numberBox,
        Action<int> navigate,
        Func<string, Task<bool>> fetchByNumber,
        Func<string> currentNumber,
        bool includeLabel = true)
    {
        ArgumentNullException.ThrowIfNull(numberBox);
        ArgumentNullException.ThrowIfNull(navigate);

        numberBox.Width = 80;
        numberBox.MinWidth = 80;
        numberBox.SetResourceReference(HeightProperty, "FieldHeight");
        numberBox.Margin = new Thickness(2, 0, 2, 0);
        numberBox.TextAlignment = TextAlignment.Center;
        ApplyFieldStyle(numberBox);
        AttachSerialSearch(numberBox, fetchByNumber, currentNumber);

        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0),
            Tag = "RecordNavigationBar"
        };
        FlowAlign.SetLtrContent(bar, true);
        FlowAlign.End(bar);
        if (includeLabel)
        {
            var label = new TextBlock
            {
                Text = T("RecordNavigation.Number"),
                Tag = "RecordNavigation.Number",
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.NoWrap,
                Margin = new Thickness(0, 0, 4, 0)
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            bar.Children.Add(label);
        }
        // One central order in every window: first, previous 10,
        // previous, number, next, next 10, last, physically
        // left-to-right in every language (see
        // ApplyRecordNavigationBar).
        bar.Children.Add(CreateNavArrowButton(int.MinValue, navigate));
        bar.Children.Add(CreateNavArrowButton(-10, navigate));
        bar.Children.Add(CreateNavArrowButton(-1, navigate));
        bar.Children.Add(numberBox);
        bar.Children.Add(CreateNavArrowButton(1, navigate));
        bar.Children.Add(CreateNavArrowButton(10, navigate));
        bar.Children.Add(CreateNavArrowButton(int.MaxValue, navigate));
        return bar;
    }

    /// <summary>
    /// Index of the loaded card record in code order, or one past the
    /// last record (the blank new record) when nothing saved is loaded
    /// or the loaded record no longer exists in the list.
    /// </summary>
    internal static int ResolveCardSerialIndex<T>(
        IReadOnlyList<T> rows, Guid? loadedId, Func<T, Guid> idOf)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(idOf);
        if (loadedId is Guid id)
            for (var i = 0; i < rows.Count; i++)
                if (idOf(rows[i]) == id)
                    return i;
        return rows.Count;
    }

    /// <summary>
    /// Typed serial search for code-keyed cards: a one-based position
    /// in code order wins first (the serial the bar displays), then an
    /// exact record code, so typing either fetches the record.
    /// Returns -1 when nothing matches.
    /// </summary>
    internal static int FindCardSerialIndex<T>(
        IReadOnlyList<T> rows, string typed, Func<T, string> codeOf)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(codeOf);
        var text = LangDirSv.WesternDigits(typed?.Trim());
        if (int.TryParse(text, NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var number)
            && number >= 1 && number <= rows.Count)
            return number - 1;
        for (var i = 0; i < rows.Count; i++)
            if (string.Equals(LangDirSv.WesternDigits(codeOf(rows[i])?.Trim()),
                    text, StringComparison.OrdinalIgnoreCase))
                return i;
        return -1;
    }

    /// <summary>
    /// Serial navigator for code-built master cards whose identity is
    /// a user code, not a stored numeric serial (customer/supplier,
    /// bank, cost center, currency, sales rep — the account card's
    /// model): the serial is the record's one-based position in code
    /// order, a new card previews last position + 1, typing a
    /// position or an exact code fetches that record, and the arrows
    /// walk the same list. The bar itself is the central
    /// <see cref="CreateRecordNumberBar"/> strip (search-only box,
    /// first/prev-10/prev/next/next-10/last, group pinned to the
    /// reading-direction end); the serial box is never read on save,
    /// so the card's own code field stays the persisted identity.
    /// The owning card supplies the row list, identity/code accessors,
    /// its loaded id, and how to show a row; call
    /// <see cref="CardSerialNavigator{T}.RefreshAsync"/> after New,
    /// Load, Save, and Delete so the preview stays truthful.
    /// </summary>
    protected CardSerialNavigator<T> CreateCardNavigator<T>(
        Func<Task<IReadOnlyList<T>>> loadRows,
        Func<T, Guid> idOf,
        Func<T, string> codeOf,
        Func<Guid?> loadedId,
        Func<T, Task> showRow)
        => new(this, loadRows, idOf, codeOf, loadedId, showRow);

    protected sealed class CardSerialNavigator<T>
    {
        private readonly BaseWin _owner;
        private readonly Func<Task<IReadOnlyList<T>>> _loadRows;
        private readonly Func<T, Guid> _idOf;
        private readonly Func<T, string> _codeOf;
        private readonly Func<Guid?> _loadedId;
        private readonly Func<T, Task> _showRow;
        private readonly TextBox _serialBox = new();
        private string _currentSerial = string.Empty;
        private int _refreshSeq;

        internal CardSerialNavigator(
            BaseWin owner,
            Func<Task<IReadOnlyList<T>>> loadRows,
            Func<T, Guid> idOf,
            Func<T, string> codeOf,
            Func<Guid?> loadedId,
            Func<T, Task> showRow)
        {
            _owner = owner ?? throw new ArgumentNullException(nameof(owner));
            _loadRows = loadRows ?? throw new ArgumentNullException(nameof(loadRows));
            _idOf = idOf ?? throw new ArgumentNullException(nameof(idOf));
            _codeOf = codeOf ?? throw new ArgumentNullException(nameof(codeOf));
            _loadedId = loadedId ?? throw new ArgumentNullException(nameof(loadedId));
            _showRow = showRow ?? throw new ArgumentNullException(nameof(showRow));
            Bar = _owner.CreateRecordNumberBar(
                _serialBox,
                offset => { _ = NavigateAsync(offset); },
                FetchTypedAsync,
                () => _currentSerial);
            Bar.Margin = new Thickness(0, 0, 0, 4);
        }

        /// <summary>The central record-number strip to dock at the top
        /// of the card, above the form.</summary>
        public StackPanel Bar { get; }

        /// <summary>Recomputes the displayed serial from the saved
        /// list: the loaded record's position, or last + 1 on a new
        /// card. Failures are catalog-reported and leave the previous
        /// serial in place rather than fabricating a number.</summary>
        public async Task RefreshAsync()
        {
            var seq = ++_refreshSeq;
            try
            {
                var rows = await _loadRows();
                if (seq != _refreshSeq)
                    return;
                var index = ResolveCardSerialIndex(rows, _loadedId(), _idOf);
                _currentSerial = index < rows.Count
                    ? (index + 1).ToString(CultureInfo.InvariantCulture)
                    : ResolveNextSerialNumber(
                            Enumerable.Range(1, rows.Count).Select(x => (long)x))
                        .ToString(CultureInfo.InvariantCulture);
                _serialBox.Text = _currentSerial;
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NavigationFailed, ex,
                    $"{_owner.GetType().Name}.CardNavigator.Refresh");
            }
        }

        private async Task NavigateAsync(int offset)
        {
            try
            {
                var rows = await _loadRows();
                if (rows.Count == 0)
                {
                    await RefreshAsync();
                    return;
                }
                var index = ResolveCardSerialIndex(rows, _loadedId(), _idOf);
                var target = ResolveSerialNavigationTarget(index, rows.Count, offset);
                // Next from the blank new record (target == count)
                // stays on the new card; landing on the loaded
                // record itself only re-syncs the serial.
                if (target >= 0 && target < rows.Count
                    && _loadedId() != _idOf(rows[target]))
                    await _showRow(rows[target]);
                await RefreshAsync();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NavigationFailed, ex,
                    $"{_owner.GetType().Name}.CardNavigator.Navigate");
                _serialBox.Text = _currentSerial;
            }
        }

        private async Task<bool> FetchTypedAsync(string typed)
        {
            try
            {
                var rows = await _loadRows();
                var index = FindCardSerialIndex(rows, typed, _codeOf);
                if (index < 0)
                {
                    AppHost.Errors.Report(ErrorCodes.NavigationFailed,
                        new InvalidOperationException(
                            $"No card record carries number {typed}."),
                        $"{_owner.GetType().Name}.CardNavigator.FetchTyped");
                    DlgSvc.Warning(_owner, T("RecordNavigation.NotFound"),
                        T("RecordNavigation.Title"));
                    return false;
                }
                if (_loadedId() != _idOf(rows[index]))
                    await _showRow(rows[index]);
                await RefreshAsync();
                return true;
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NavigationFailed, ex,
                    $"{_owner.GetType().Name}.CardNavigator.FetchTyped");
                return false;
            }
        }
    }

    /// <summary>The one navigation-arrow shape for every window:
    /// central NavChevron geometries (single = step 1, double =
    /// step 10, chevron-with-bar = first/last), 22px button,
    /// mirrored with the window direction.</summary>
    protected static Button CreateNavArrowButton(int offset, Action<int> navigate)
    {
        var button = new Button { Tag = NavArrowKey(offset), Focusable = true };
        StyleNavArrowButton(button, offset);
        button.Click += (_, _) => navigate(offset);
        return button;
    }

    internal static string NavArrowKey(int offset) => offset switch
    {
        int.MinValue => "Common.First",
        -10 => "RecordNavigation.PreviousTen",
        -1 => "RecordNavigation.PreviousOne",
        1 => "RecordNavigation.NextOne",
        10 => "RecordNavigation.NextTen",
        int.MaxValue => "Common.Last",
        _ => "RecordNavigation.Title"
    };

    internal static int? NavArrowOffset(string? key) => key switch
    {
        "Common.First" => int.MinValue,
        "RecordNavigation.PreviousTen" => -10,
        "RecordNavigation.PreviousOne" or "Common.Prev" => -1,
        "RecordNavigation.NextOne" or "Common.Next" => 1,
        "RecordNavigation.NextTen" => 10,
        "Common.Last" => int.MaxValue,
        _ => null
    };

    /// <summary>Restyles any navigation button (central bar, XAML
    /// card, invoice strip) to the shared arrow shape for the
    /// current direction. Idempotent; safe on every language switch.</summary>
    protected static void StyleNavArrowButton(Button button, int offset)
    {
        var key = NavArrowKey(offset);
        button.Tag = key;
        button.Width = 26;
        button.MinWidth = 26;
        button.SetResourceReference(FrameworkElement.HeightProperty, "ControlHeight");
        button.SetResourceReference(FrameworkElement.MinHeightProperty, "ControlHeight");
        button.Padding = new Thickness(0);
        button.Margin = new Thickness(1, 0, 1, 0);
        button.ToolTip = T(key);
        button.SetResourceReference(StyleProperty, "VisuButtonStyle");
        AutomationProperties.SetName(button, T(key));

        var path = new System.Windows.Shapes.Path
        {
            Width = 14,
            Height = 14,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        path.SetResourceReference(System.Windows.Shapes.Path.DataProperty,
            offset is int.MinValue or int.MaxValue ? "NavChevronBar"
            : Math.Abs(offset) == 10 ? "NavChevronDouble"
            : "NavChevronSingle");
        path.SetBinding(System.Windows.Shapes.Shape.FillProperty, new Binding("Foreground")
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Button), 1)
        });
        // Geometries point right. Record-navigation arrows keep
        // their physical meaning in every language (previous/first
        // point left, next/last point right, as in Al-Ameen/Phenix):
        // mirroring the chevrons with RTL made ClsWin/MatCard arrows
        // read opposite to the record movement (owner defect).
        // Only the strip's position mirrors (reading-direction end).
        var pointRight = offset > 0;
        path.RenderTransformOrigin = new Point(0.5, 0.5);
        path.RenderTransform = pointRight ? Transform.Identity : new ScaleTransform(-1, 1);
        button.Content = path;
    }

    /// <summary>Applies RTL/LTR according to the active language code.</summary>
    protected void ApplyFlowDirection()
    {
        // Single central mechanism: ShellContext applies the shell's live
        // context (direction via LangDirSv, which covers ar/he/fa/ur/...,
        // plus the context stamps), resolved at call time from the central
        // holders. Do not re-derive direction here — a local "ar"-only
        // check would silently override the service for any other RTL
        // language.
        ShellContext.ApplyToWindow(this);

        // Navigation strips belong at the END of the reading direction
        // (right in LTR, left in RTL); ApplyRecordNavigationBar pins
        // them centrally on every direction/language switch.
        var pending = new Stack<DependencyObject>();
        pending.Push(this);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (current is DataGrid dataGrid)
            {
                // DataGrid styles may set an explicit LTR direction for
                // numeric columns. The containing form's active direction
                // must win so headers, cells, and column order follow RTL.
                dataGrid.FlowDirection = FlowDirection;
            }
            else if (current is StackPanel panel &&
                     string.Equals(panel.Tag as string, "RecordNavigationBar", StringComparison.Ordinal))
            {
                ApplyRecordNavigationBar(panel);
            }
            else if (current is Button navButton &&
                     NavArrowOffset(navButton.Tag as string) is int navOffset)
            {
                StyleNavArrowButton(navButton, navOffset);
            }
            else if (current is Grid formGrid &&
                     string.Equals(formGrid.Tag as string, "SharedFormGrid", StringComparison.Ordinal))
            {
                ApplyFormGridSpacing(formGrid);
            }

            var count = VisualTreeHelper.GetChildrenCount(current);
            for (var index = count - 1; index >= 0; index--)
                pending.Push(VisualTreeHelper.GetChild(current, index));
        }

        // Text sticks to the reading-start edge in the same pass
        // that flips the window direction (central VisuId binding;
        // re-runs here on every live language switch).
        VisuId.ApplyTextAlignment(this);
    }

    private void ApplyRecordNavigationBar(StackPanel panel)
    {
        // Physical left-to-right strip in every language: first,
        // previous, number, next, last. Mirroring the strip itself
        // reversed the arrows against their movement; the strip as
        // a whole still pins to the reading-direction end below.
        FlowAlign.SetLtrContent(panel, true);
        // Serial group at reading-direction END in every window:
        // right in LTR, left in RTL, live on language switch.
        FlowAlign.End(panel);

        // Shared order even where XAML declared next-10 before
        // next: label, first, previous 10, previous, number,
        // next, next 10, last.
        var children = panel.Children.Cast<UIElement>().ToList();
        int Rank(UIElement child) => child switch
        {
            TextBlock => 0,
            Button button when NavArrowOffset(button.Tag as string) is int offset =>
                offset switch
                {
                    int.MinValue => 1,
                    -10 => 2,
                    -1 => 3,
                    1 => 5,
                    10 => 6,
                    int.MaxValue => 7,
                    _ => 8
                },
            TextBox => 4,
            _ => 8
        };
        var ordered = children.OrderBy(Rank).ToList();
        if (!children.SequenceEqual(ordered))
        {
            panel.Children.Clear();
            foreach (var child in ordered)
                panel.Children.Add(child);
        }
        foreach (var child in ordered)
        {
            if (child is Button button &&
                NavArrowOffset(button.Tag as string) is int offset)
                StyleNavArrowButton(button, offset);
            else if (child is TextBlock label &&
                     string.Equals(label.Tag as string, "RecordNavigation.Number", StringComparison.Ordinal))
            {
                label.Text = T("RecordNavigation.Number");
                label.Margin = new Thickness(0, 0, 4, 0);
            }
        }
    }

    private static void ApplyFormGridSpacing(Grid grid)
    {
        foreach (UIElement child in grid.Children)
        {
            if (child is not FrameworkElement element)
                continue;
            // Label cells (even columns) keep the fixed 4px gap to
            // their field; wiping every margin to (0,0,0,2) made
            // label text touch the field while the column floor
            // pushed short labels away from the start edge
            // (Man 2026-12-30: name beside its field, neither far
            // nor touching). Both sides carry the 2px row gap.
            var isLabelCell = Grid.GetColumn(element) % 2 == 0 &&
                              element is TextBlock or Label;
            element.Margin = isLabelCell ? FormLabelMargin : FormFieldMargin;
        }
    }

    /// <summary>Children for the central form passes: logical
    /// AND visual, deduplicated by the caller's seen set. The
    /// visual tree alone misses every field on an unselected tab
    /// (a TabControl realizes only the selected tab), so those
    /// header fields missed compact height/font, label style and
    /// proportional measurement and appeared in a different size
    /// when the tab was finally opened (Man 2026-12-25
    /// residual). Item containers, combo items, menus and the
    /// ribbon are pruned: their content is template/item data,
    /// never form fields, and a realized grid can hold thousands
    /// of rows.</summary>
    private static IEnumerable<DependencyObject> FormTreeChildren(
        DependencyObject current)
    {
        if (current is DataGrid or TreeView or ListBox or ComboBox
            or Menu or System.Windows.Controls.ContextMenu
            or System.Windows.Controls.Ribbon.Ribbon
            or ToolBar)
            yield break;
        if (current is FrameworkElement or FrameworkContentElement)
            foreach (var child in LogicalTreeHelper.GetChildren(current))
                if (child is DependencyObject dependency)
                    yield return dependency;
        // The logical tree can contain non-visual DependencyObjects
        // such as Grid RowDefinition and ColumnDefinition. VisualTreeHelper
        // accepts only Visual/Visual3D nodes, so never pass a logical-only
        // node to it. Keep both traversals: logical children cover
        // unselected tabs while visual children cover realized templates.
        if (current is not Visual && current is not System.Windows.Media.Media3D.Visual3D)
            yield break;

        var visualCount = VisualTreeHelper.GetChildrenCount(current);
        for (var i = 0; i < visualCount; i++)
            yield return VisualTreeHelper.GetChild(current, i);
    }

    /// <summary>
    /// Applies the shared RTL-aware form-label style to XAML and code-built
    /// label/field pairs that have not declared a more specific style.
    /// A label is recognized only when it shares a Grid row with an input
    /// control in a later column; headings and report text are left untouched.
    /// </summary>
    private void ApplyFormLabelStyles()
    {
        var pending = new Stack<DependencyObject>();
        var seen = new HashSet<DependencyObject>();
        pending.Push(this);

        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (!seen.Add(current))
                continue;
            if (current is Grid grid)
            {
                foreach (UIElement child in grid.Children)
                {
                    if (child is not TextBlock label ||
                        label.Style is not null ||
                        Grid.GetColumnSpan(label) != 1)
                        continue;

                    var row = Grid.GetRow(label);
                    var column = Grid.GetColumn(label);
                    var hasAdjacentInput = grid.Children.Cast<UIElement>().Any(candidate =>
                        !ReferenceEquals(candidate, label) &&
                        Grid.GetRow(candidate) == row &&
                        Grid.GetColumn(candidate) > column &&
                        ContainsInput(candidate));

                    if (hasAdjacentInput)
                        label.SetResourceReference(StyleProperty, "VisuTextBlockLabelStyle");
                }
            }

            foreach (var child in FormTreeChildren(current))
                pending.Push(child);
        }
    }


    /// <summary>
    /// Field/label density contract (Man 2026-12-30), one central
    /// pass for every BaseWin/RptBase window: a field name sits
    /// beside its field with the fixed 4px horizontal gap, ends
    /// with one colon in all four languages, field rows are
    /// separated by exactly 2px vertically, and field sections
    /// (Border/GroupBox padding, root margin, fixed form-row
    /// heights) shrink to their content so the table, not the
    /// header/totals framing, owns the window. A label is only
    /// treated when it is provably paired with an input: same
    /// Grid row with an input in a later column, or immediately
    /// before a single-input sibling in a panel. Headings, hints,
    /// statuses, suffix labels after a field and totals carrying
    /// values are never touched. Runs after localization and
    /// compact-field passes, before proportion measurement, on
    /// load, language switch and late tab realization.
    /// </summary>
    private void ApplyFieldLabelContract()
    {
        if (IsPosTouchSurface())
            return;
        try
        {
            var language = ShellContext.LanguageCode;
            if (Content is FrameworkElement rootElement)
                rootElement.Margin = new Thickness(
                    Math.Min(rootElement.Margin.Left, 6),
                    Math.Min(rootElement.Margin.Top, 6),
                    Math.Min(rootElement.Margin.Right, 6),
                    Math.Min(rootElement.Margin.Bottom, 6));

            var pending = new Stack<DependencyObject>();
            var seen = new HashSet<DependencyObject>();
            pending.Push(this);
            while (pending.Count > 0)
            {
                var current = pending.Pop();
                if (!seen.Add(current))
                    continue;
                switch (current)
                {
                    case Grid grid when grid.TemplatedParent == null:
                        ApplyGridLabelContract(grid, language);
                        break;
                    case StackPanel stack when stack.TemplatedParent == null:
                        ApplyPanelLabelContract(stack, language,
                            stack.Orientation == Orientation.Horizontal);
                        break;
                    case WrapPanel wrap when wrap.TemplatedParent == null:
                        ApplyPanelLabelContract(wrap, language, side: true);
                        break;
                    case Border border when border.TemplatedParent == null
                                            && ContainsField(border):
                        border.Padding = CapSectionPadding(border.Padding);
                        break;
                    case GroupBox group when group.TemplatedParent == null
                                             && ContainsField(group):
                        group.Padding = CapSectionPadding(group.Padding);
                        break;
                }
                foreach (var child in FormTreeChildren(current))
                    pending.Push(child);
            }
        }
        catch (Exception exLabel)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed,
                exLabel, GetType().Name + ".ApplyFieldLabelContract");
        }
    }

    private static Thickness CapSectionPadding(Thickness padding) => new(
        Math.Min(padding.Left, 6), Math.Min(padding.Top, 4),
        Math.Min(padding.Right, 6), Math.Min(padding.Bottom, 4));

    private static void ApplyGridLabelContract(Grid grid, string language)
    {
        foreach (UIElement child in grid.Children)
        {
            if (child is not (TextBlock or Label) ||
                Grid.GetColumnSpan(child) != 1)
                continue;
            var row = Grid.GetRow(child);
            var column = Grid.GetColumn(child);
            var paired = grid.Children.Cast<UIElement>().Any(candidate =>
                !ReferenceEquals(candidate, child) &&
                Grid.GetRow(candidate) == row &&
                Grid.GetColumn(candidate) > column &&
                ContainsInput(candidate));
            if (paired)
                TreatFieldLabel((FrameworkElement)child, language, side: true);
        }
        // A fixed form-row height taller than field + 2px is
        // vertical spread between field rows: shrink it to
        // content. Section/table/chart rows (tall, or holding a
        // table/tree/canvas/tab) keep their declared height.
        for (var row = 0; row < grid.RowDefinitions.Count; row++)
        {
            var definition = grid.RowDefinitions[row];
            if (!definition.Height.IsAbsolute ||
                definition.Height.Value <= VisuId.FieldHeight + FldLbl.FormRowGap ||
                definition.Height.Value >= 60)
                continue;
            var inRow = grid.Children.Cast<UIElement>()
                .Where(c => Grid.GetRow(c) == row)
                .ToList();
            if (inRow.Any(ContainsInput) &&
                !inRow.Any(c => ContainsOutsideTabs(c, typeof(DataGrid)) ||
                                ContainsOutsideTabs(c, typeof(TreeView)) ||
                                ContainsOutsideTabs(c, typeof(Canvas)) ||
                                ContainsOutsideTabs(c, typeof(TabControl))))
                definition.Height = GridLength.Auto;
        }
    }

    private static void ApplyPanelLabelContract(Panel panel, string language, bool side)
    {
        for (var i = 0; i + 1 < panel.Children.Count; i++)
        {
            if (panel.Children[i] is not FrameworkElement label ||
                label is not (TextBlock or Label) ||
                panel.Children[i + 1] is not FrameworkElement next ||
                CountInputs(next, 2) != 1)
                continue;
            TreatFieldLabel(label, language, side);
        }
    }

    private static int CountInputs(DependencyObject node, int limit)
    {
        var count = 0;
        var pending = new Stack<DependencyObject>();
        var seen = new HashSet<DependencyObject>();
        pending.Push(node);
        while (pending.Count > 0 && count < limit)
        {
            var current = pending.Pop();
            if (!seen.Add(current))
                continue;
            if (current is TextBox or ComboBox or DatePicker or PasswordBox)
                count++;
            foreach (var child in FormTreeChildren(current))
                pending.Push(child);
        }
        return count;
    }

    private static void TreatFieldLabel(
        FrameworkElement label, string language, bool side)
    {
        switch (label)
        {
            case TextBlock textBlock:
                if (textBlock.FontSize > 12.5 ||
                    IsSymbolFont(textBlock.FontFamily) ||
                    !FldLbl.IsFieldLabelText(textBlock.Text))
                    return;
                textBlock.Text =
                    FldLbl.WithColon(textBlock.Text, language);
                if (side)
                    // Logical end = the field side in LTR and RTL
                    // alike; a start-aligned local style is exactly
                    // how a name ended up far from its field.
                    textBlock.TextAlignment = TextAlignment.Right;
                break;
            case Label control:
                if (control.FontSize > 12.5 ||
                    control.Content is not string text ||
                    !FldLbl.IsFieldLabelText(text))
                    return;
                control.Content =
                    FldLbl.WithColon(text, language);
                if (side)
                    control.HorizontalContentAlignment =
                        HorizontalAlignment.Right;
                control.Padding = new Thickness(0);
                break;
            default:
                return;
        }
        // A fixed/minimum label width wider than its column (or a
        // cap narrower than the text) separates name and field or
        // clips the name; the column measurement owns the width.
        label.Width = double.NaN;
        label.MinWidth = 0;
        label.MaxWidth = double.PositiveInfinity;
        label.Margin = side
            ? FormLabelMargin
            : new Thickness(0, 0, 0, FldLbl.FormRowGap);
        if (side)
            label.VerticalAlignment = VerticalAlignment.Center;
    }

    /// <summary>
    /// Applies the compact-field contract centrally: every field
    /// carries the central FieldHeight and FieldFontSize with tight
    /// inside padding and no margins around fields or their labels.
    /// The height is set as a resource reference on the field itself
    /// so window-local styles that still name a taller height (the
    /// pre-contract ControlHeight copies) cannot escape the compact
    /// height; multi-line fields keep MultilineFieldHeight. Plain
    /// text follows the owner's type scale: content at
    /// ContentFontSize, titles/headings at TitleFontSize. Schedule
    /// editors keep the DataGrid metrics, and the POS touch surface
    /// keeps its deliberate touch sizing.
    /// </summary>
    private void ApplyCompactFields()
    {
        if (IsPosTouchSurface())
            return;

        var pending = new Stack<(DependencyObject Node, bool InsideDataGrid)>();
        var seen = new HashSet<DependencyObject>();
        pending.Push((this, false));
        while (pending.Count > 0)
        {
            var (current, insideDataGrid) = pending.Pop();
            if (!seen.Add(current))
                continue;
            var childInsideDataGrid = insideDataGrid || current is DataGrid;

            if (!insideDataGrid && current is Panel panel &&
                !string.Equals(panel.Tag as string, "SharedFormGrid", StringComparison.Ordinal) &&
                !string.Equals(panel.Tag as string, "RecordNavigationBar", StringComparison.Ordinal) &&
                PanelContainsField(panel))
            {
                foreach (UIElement child in panel.Children)
                {
                    if (child is FrameworkElement childElement && childElement.TemplatedParent == null)
                    {
                        var m = childElement.Margin;
                        childElement.Margin = new Thickness(
                            m.Left > 0 ? 2 : 0,
                            0,
                            m.Right > 0 ? 2 : 0,
                            0);
                    }
                }
            }

            if (!insideDataGrid &&
                current is FrameworkElement element &&
                element.TemplatedParent == null &&
                IsCompactField(element))
            {
                var isCompositeChild = WpfTree.ParentOf(element) is Panel parentPanel &&
                    !string.Equals(parentPanel.Tag as string, "SharedFormGrid", StringComparison.Ordinal) &&
                    parentPanel.Children.Count > 1;
                element.Margin = isCompositeChild ? new Thickness(0) : new Thickness(0, 0, 0, 2);
                element.ClearValue(FrameworkElement.MaxHeightProperty);
                var multiline = element is TextBox textBox && textBox.AcceptsReturn;
                // Dynamic height (owner 2026-12-25): the token is a
                // minimum only; UiScaleSvc then measures the real
                // font/language and content may grow past it. A
                // fixed Height clipped Arabic text at 24/22.
                if (multiline)
                    element.SetResourceReference(FrameworkElement.HeightProperty,
                        "MultilineFieldHeight");
                else
                    element.ClearValue(FrameworkElement.HeightProperty);
                element.SetResourceReference(FrameworkElement.MinHeightProperty,
                    multiline ? "MultilineFieldHeight" : "FieldHeight");
                var grandTotal = element.Style is not null &&
                    ReferenceEquals(element.Style, TryFindResource("VisuGrandTotalStyle"));
                element.SetResourceReference(Control.FontSizeProperty,
                    grandTotal ? "TitleFontSize" : "FieldFontSize");
                if (element is Control control)
                {
                    control.Padding = element is DatePicker
                        ? new Thickness(3, 0, 1, 0)
                        : new Thickness(3, 0, 3, 0);
                    // Field colors come only from central theme
                    // files (Man 2026-12-23/25): a local hard
                    // background/foreground/border in one window
                    // is exactly the inconsistency he kept
                    // meeting. Grand-total emphasis keeps its
                    // central style; everything else takes the
                    // central field style for its type.
                    if (!grandTotal)
                    {
                        ApplyFieldStyle(control);
                        control.ClearValue(Control.BackgroundProperty);
                        control.ClearValue(Control.ForegroundProperty);
                        control.ClearValue(Control.BorderBrushProperty);
                    }
                }
            }
            else if (!insideDataGrid &&
                current is FrameworkElement textElement &&
                textElement.TemplatedParent == null &&
                (textElement is CheckBox or RadioButton))
            {
                textElement.SetResourceReference(Control.FontSizeProperty, "FieldFontSize");
            }
            else if (!insideDataGrid &&
                current is TextBlock textBlock &&
                textBlock.TemplatedParent == null &&
                !IsSymbolFont(textBlock.FontFamily))
            {
                ApplyTypeScale(textBlock);
            }
            else if (!insideDataGrid &&
                current is Label label &&
                label.TemplatedParent == null &&
                !IsSymbolFont(label.FontFamily))
            {
                ApplyTypeScale(label);
            }

            foreach (var child in FormTreeChildren(current))
                pending.Push((child, childInsideDataGrid));
        }
    }

    /// <summary>
    /// Owner type scale (2026-12-02): app content at 11, titles at
    /// 13. A text element already at or below the content size is
    /// left alone; anything larger resolves to the title size when
    /// it reads as a heading (semibold/bold or display-sized) and
    /// to the content size otherwise.
    /// </summary>
    private static void ApplyTypeScale(FrameworkElement element)
    {
        var size = element is TextBlock textBlock ? textBlock.FontSize : ((Label)element).FontSize;
        var weight = element is TextBlock tb ? tb.FontWeight : ((Label)element).FontWeight;
        if (size <= 11)
            return;
        var heading = weight >= FontWeights.SemiBold || size >= 15;
        element.SetResourceReference(TextBlock.FontSizeProperty,
            heading ? "TitleFontSize" : "ContentFontSize");
    }

    private static bool IsSymbolFont(FontFamily? family)
    {
        var source = family?.Source ?? string.Empty;
        return source.Contains("Symbol", StringComparison.OrdinalIgnoreCase) ||
               source.Contains("MDL2", StringComparison.OrdinalIgnoreCase);
    }

    private bool IsPosTouchSurface() =>
        string.Equals(GetType().Name, "PosWin", StringComparison.Ordinal);

    private static bool IsCompactField(FrameworkElement element) =>
        element is TextBox or ComboBox or DatePicker or PasswordBox;

    private static bool PanelContainsField(Panel panel)
    {
        foreach (UIElement child in panel.Children)
        {
            if (ContainsField(child))
                return true;
        }
        return false;
    }

    /// <summary>
    /// True when the element is an input control or a wrapper (lookup
    /// host grid, currency composite) containing one. Form labels
    /// beside wrapped fields are still form labels — recognizing
    /// only direct inputs left the invoice header's lookup labels
    /// without the central direction-aware label style.
    /// </summary>
    private static bool ContainsInput(DependencyObject node)
    {
        if (node is TextBox or ComboBox or DatePicker or PasswordBox or CheckBox or RadioButton)
            return true;

        var pending = new Stack<DependencyObject>();
        var seen = new HashSet<DependencyObject>();
        pending.Push(node);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (!seen.Add(current))
                continue;
            // Logical children too: a wrapper on an unselected
            // tab has no visual children yet, but its field is
            // still a form field for proportion measurement.
            foreach (var child in FormTreeChildren(current))
            {
                if (child is TextBox or ComboBox or DatePicker or PasswordBox or CheckBox or RadioButton)
                    return true;
                pending.Push(child);
            }
        }
        return false;
    }

    private static bool ContainsTable(DependencyObject node)
    {
        if (node is DataGrid or TreeView or ListBox)
            return true;
        foreach (var child in LogicalTreeHelper.GetChildren(node))
            if (child is DependencyObject dependency && ContainsTable(dependency))
                return true;
        return false;
    }

    private static bool ContainsField(DependencyObject node)
    {
        if (node is DataGrid)
            return false;
        if (node is FrameworkElement element && element.TemplatedParent == null && IsCompactField(element))
            return true;
        if (node is Panel panel)
            return PanelContainsField(panel);
        if (node is ContentControl contentControl && contentControl.Content is DependencyObject content)
            return ContainsField(content);
        if (node is Decorator decorator && decorator.Child != null)
            return ContainsField(decorator.Child);
        return false;
    }

    /// <summary>
    /// Whole-program header/form proportions (Man 2026-12-25:
    /// fields at the top of every window proportional and
    /// consistent, never a chaotic mix of large and small).
    /// Shared form grids get ONE label-column width measured
    /// from the longest visible label in this window/language
    /// (clamped, so a short label does not waste a wide column
    /// and a long Arabic label is not clipped), and their field
    /// cells stretch to the star column instead of keeping a
    /// local fixed width. Plain label+field grids that bypassed
    /// CreateFormGrid are normalized the same way: label columns
    /// measured, field columns star-sized in proportion to the
    /// widths the window declared. Horizontal filter/header
    /// panels keep compact code/rate fields but let name/combo
    /// fields fit their longest choice. Layouts that are not
    /// forms (directories beside cards, designers, POS, grids,
    /// splitters) are deliberately untouched.
    /// </summary>
    private void ApplyFormProportions()
    {
        if (IsPosTouchSurface())
            return;
        try
        {
            var grids = new List<Grid>();
            var panels = new List<Panel>();
            CollectLayoutNodes(this, grids, panels,
                new HashSet<DependencyObject>());

            var shared = grids.Where(g =>
                string.Equals(g.Tag as string, "SharedFormGrid",
                    StringComparison.Ordinal)).ToList();
            // Label column measured per form group (grids sharing
            // one parent form one group, so stacked header grids
            // keep aligned field edges; a filter card or tab with
            // short labels no longer inherits the widest label of
            // another section). Only actually visible labels
            // count, and there is no width floor: the column is
            // the longest visible label (colon included, the
            // contract pass ran first) plus the fixed 4px gap
            // (Man 2026-12-30).
            foreach (var group in shared.GroupBy(
                         g => WpfTree.ParentOf(g) ?? (DependencyObject)g))
            {
                var widths = group
                    .SelectMany(g => g.Children.OfType<TextBlock>())
                    .Where(IsFormLabel)
                    .Select(MeasureTextWidth)
                    .ToList();
                if (widths.Count == 0)
                    continue;
                var labelWidth =
                    FldLbl.LabelColumnWidth(widths.Max());
                foreach (var grid in group)
                {
                    for (var column = 0;
                         column < grid.ColumnDefinitions.Count;
                         column += 2)
                    {
                        var definition = grid.ColumnDefinitions[column];
                        definition.Width = new GridLength(labelWidth);
                        definition.MinWidth =
                            Math.Min(definition.MinWidth, labelWidth);
                        if (double.IsFinite(definition.MaxWidth) &&
                            definition.MaxWidth < labelWidth)
                            definition.MaxWidth = labelWidth;
                    }
                    foreach (UIElement child in grid.Children)
                    {
                        if (child is not FrameworkElement element ||
                            Grid.GetColumn(element) % 2 == 0)
                            continue;
                        StretchFormField(element);
                    }
                }
            }

            foreach (var grid in grids.Where(g => !shared.Contains(g)))
                NormalizePlainFormGrid(grid);

            foreach (var panel in panels)
                NormalizeHeaderPanel(panel);
        }
        catch (Exception exForm)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed,
                exForm, GetType().Name + ".ApplyFormProportions");
        }
    }

    private static void CollectLayoutNodes(
        DependencyObject root, List<Grid> grids, List<Panel> panels,
        HashSet<DependencyObject> seen)
    {
        if (!seen.Add(root) || root is DataGrid or TreeView or ListBox)
            return;
        if (root is Grid grid && grid.TemplatedParent == null)
            grids.Add(grid);
        else if (root is Panel panel && panel.TemplatedParent == null)
            panels.Add(panel);
        foreach (var child in LogicalTreeHelper.GetChildren(root))
            if (child is DependencyObject dependency)
                CollectLayoutNodes(dependency, grids, panels, seen);
        // XAML tab contents and template-free visual children are
        // not always in the logical tree before selection.
        var visualCount = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < visualCount; i++)
            CollectLayoutNodes(VisualTreeHelper.GetChild(root, i),
                grids, panels, seen);
    }

    private static bool IsFormLabel(TextBlock label) =>
        label.TemplatedParent == null &&
        label.Visibility == Visibility.Visible &&
        !string.IsNullOrWhiteSpace(label.Text) &&
        !IsSymbolFont(label.FontFamily);

    private double MeasureTextWidth(TextBlock label)
    {
        var formatted = new FormattedText(label.Text,
            CultureInfo.CurrentUICulture, FlowDirection,
            new Typeface(label.FontFamily, label.FontStyle,
                label.FontWeight, label.FontStretch),
            Math.Max(11, label.FontSize), Brushes.Black, 1.0);
        return formatted.Width;
    }

    private static void StretchFormField(FrameworkElement element)
    {
        if (element is CheckBox or RadioButton or Button)
            return;
        element.HorizontalAlignment = HorizontalAlignment.Stretch;
        if (double.IsFinite(element.Width))
            element.Width = double.NaN;
        if (element.MinWidth > 260)
            element.MinWidth = 260;
        if (double.IsFinite(element.MaxWidth) && element.MaxWidth < 120)
            element.MaxWidth = double.PositiveInfinity;
        // Fields fit their content, never stretch absurdly
        // across a wide window (Man 2026-12-30).
        if (element is TextBox or ComboBox or PasswordBox
            && (!double.IsFinite(element.MaxWidth)
                || element.MaxWidth > 480))
            element.MaxWidth = 480;
    }

    private void NormalizePlainFormGrid(Grid grid)
    {
        var columns = grid.ColumnDefinitions.Count;
        if (columns is < 2 or > 8 || grid.Children.Count < 4)
            return;
        // A layout grid whose sections contain tables is not a
        // form grid (Man 2026-12-26, Items Groups): treating its
        // two section columns as label/field columns rewrote the
        // star proportions and shrank a section below its
        // content minimum. That is guarded per column below —
        // a column holding a table/tree/list/canvas/tab/splitter
        // section is never rewritten — instead of bailing out on
        // the whole grid, which left card windows with a lines
        // grid below (MatCard 136px, WhsWin 108px label columns)
        // with unmeasured, far-away labels (Man 2026-12-30).
        var labels = grid.Children.OfType<TextBlock>()
            .Where(IsFormLabel).ToList();
        var fields = grid.Children.Cast<UIElement>()
            .Where(ContainsInput).ToList();
        if (labels.Count < 2 || fields.Count < 3)
            return;

        for (var column = 0; column < columns; column++)
        {
            var inColumn = grid.Children.Cast<UIElement>()
                .Where(child => Grid.GetColumn(child) == column &&
                                Grid.GetColumnSpan(child) == 1)
                .ToList();
            if (inColumn.Count == 0)
                continue;
            var definition = grid.ColumnDefinitions[column];
            var labelCount = inColumn.OfType<TextBlock>()
                .Count(IsFormLabel);
            var fieldCount = inColumn.Count(ContainsInput);
            var sectionColumn = inColumn.Any(child =>
                child is DataGrid or TreeView or ListBox or TabControl
                    or GridSplitter or Canvas or GroupBox ||
                ContainsTable(child));
            if (sectionColumn)
                continue;
            if (labelCount > 0 && fieldCount == 0)
            {
                var width = FldLbl.LabelColumnWidth(
                    inColumn.OfType<TextBlock>().Where(IsFormLabel)
                        .Select(MeasureTextWidth).Max());
                definition.Width = new GridLength(width);
                definition.MinWidth = Math.Min(definition.MinWidth, width);
                if (double.IsFinite(definition.MaxWidth) &&
                    definition.MaxWidth < width)
                    definition.MaxWidth = width;
            }
            else if (fieldCount > 0)
            {
                var declared = definition.Width.IsAbsolute &&
                               double.IsFinite(definition.Width.Value)
                    ? definition.Width.Value
                    : definition.ActualWidth;
                // A narrow declared field (currency, rate, code)
                // stays narrow; a wide one becomes a proportional
                // star column so the header stretches and shrinks
                // with the window instead of leaving a void.
                if (declared > 96)
                    definition.Width = new GridLength(
                        Math.Clamp(declared / 140, 0.7, 3),
                        GridUnitType.Star);
                foreach (var field in inColumn.OfType<FrameworkElement>())
                    StretchFormField(field);
            }
        }
    }

    private void NormalizeHeaderPanel(Panel panel)
    {
        if (panel is not StackPanel { Orientation: Orientation.Horizontal }
            and not WrapPanel)
            return;
        if (string.Equals(panel.Tag as string, "RecordNavigationBar",
                StringComparison.Ordinal))
            return;
        var fields = panel.Children.Cast<UIElement>()
            .Where(child => child is TextBox or ComboBox or DatePicker
                            or PasswordBox)
            .OfType<FrameworkElement>()
            .ToList();
        if (fields.Count < 2)
            return;
        foreach (var field in fields)
        {
            // Compact declared fields (code, currency, rate,
            // quantity) keep their fit; wider fields fit their
            // content/choices instead of a stale fixed width.
            if (double.IsFinite(field.Width) && field.Width <= 96)
                continue;
            var fit = field switch
            {
                ComboBox combo => ComboFitWidth(combo),
                DatePicker => 118,
                _ => Math.Clamp(field.MinWidth, 96, 220)
            };
            field.Width = double.NaN;
            field.MinWidth = Math.Clamp(fit, 84, 260);
        }
    }

    private double ComboFitWidth(ComboBox combo)
    {
        var widest = 96d;
        foreach (var item in combo.Items)
        {
            var text = item switch
            {
                ComboBoxItem comboItem => comboItem.Content?.ToString(),
                _ => item?.ToString()
            };
            if (string.IsNullOrWhiteSpace(text))
                continue;
            var formatted = new FormattedText(text,
                CultureInfo.CurrentUICulture, FlowDirection,
                new Typeface(combo.FontFamily, combo.FontStyle,
                    combo.FontWeight, combo.FontStretch),
                Math.Max(11, combo.FontSize), Brushes.Black, 1.0);
            widest = Math.Max(widest, formatted.Width + 34);
        }
        return widest;
    }

    /// <summary>Options behavior consumers (OptWin control-center
    /// rule): tooltips, status bars, first-field focus, window
    /// animation, and periodic window-state autosave all follow the
    /// saved user preferences.</summary>
    private void ApplyBehaviorPreferences()
    {
        var pref = UsrPref.Load();
        System.Windows.Controls.ToolTipService.SetIsEnabled(this, pref.ShowToolTips);
        if (!pref.ShowStatusBar)
        {
            foreach (var bar in FindVisualChildren<System.Windows.Controls.Primitives.StatusBar>(this))
                bar.Visibility = Visibility.Collapsed;
        }
        if (pref.AutoFocusFirstField)
        {
            var first = FindVisualChildren<System.Windows.Controls.TextBox>(this)
                .FirstOrDefault(x => x.IsEnabled && x.Visibility == Visibility.Visible && !x.IsReadOnly);
            first?.Focus();
        }
        if (pref.EnableAnimations)
        {
            var fade = new System.Windows.Media.Animation.DoubleAnimation(0.85, 1.0,
                new Duration(TimeSpan.FromMilliseconds(160)));
            BeginAnimation(OpacityProperty, fade);
        }
        if (pref.AutoSaveIntervalMinutes > 0)
        {
            var timer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMinutes(pref.AutoSaveIntervalMinutes)
            };
            timer.Tick += (_, _) =>
            {
                try { OnSaveWindowState(); }
                catch (Exception ex) { AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "BaseWin.AutoSave"); }
            };
            timer.Start();
            Closed += (_, _) => timer.Stop();
        }
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        var pending = new Stack<DependencyObject>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (current is T match && !ReferenceEquals(current, root))
                yield return match;
            var childCount = VisualTreeHelper.GetChildrenCount(current);
            for (var i = childCount - 1; i >= 0; i--)
                pending.Push(VisualTreeHelper.GetChild(current, i));
        }
    }

    private static readonly DependencyProperty GeneratedAutomationNameProperty =
        DependencyProperty.RegisterAttached(
            "GeneratedAutomationName",
            typeof(string),
            typeof(BaseWin),
            new PropertyMetadata(null));

    private static readonly DependencyProperty AutomationHookedProperty =
        DependencyProperty.RegisterAttached(
            "AutomationHooked",
            typeof(bool),
            typeof(BaseWin),
            new PropertyMetadata(false));

    private static void OnAutomationElementLoaded(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is DependencyObject element)
            ApplyAutomationNamesCore(element);
    }

    /// <summary>
    /// Supplies a localized UI Automation name for actionable controls that
    /// do not already expose one. Explicit names are preserved; generated
    /// names are refreshed after language changes.
    /// </summary>
    public static void ApplyAutomationNames(DependencyObject root)
    {
        if (root == null)
            return;

        if (root is UIElement ui &&
            !(bool)ui.GetValue(AutomationHookedProperty))
        {
            ui.SetValue(AutomationHookedProperty, true);
            ui.AddHandler(
                FrameworkElement.LoadedEvent,
                new RoutedEventHandler(OnAutomationElementLoaded),
                true);
        }

        ApplyAutomationNamesCore(root);
    }

    private static void ApplyAutomationNamesCore(DependencyObject root)
    {
        var pending = new Stack<DependencyObject>();
        var visited = new HashSet<DependencyObject>();
        pending.Push(root);

        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (!visited.Add(current))
                continue;

            // Windows/VS/Excel accessibility pattern (Microsoft phase
            // 2026-12-09): every actionable/input control exposes a
            // localized UI Automation name, not only buttons/menus.
            if (current is ButtonBase or MenuItem or TextBoxBase or ComboBox
                or DatePicker or ListBox or TreeView or DataGrid or TabControl
                or Slider or PasswordBox or CheckBox or RadioButton
                or ToggleButton or ListView)
            {
                var existing = AutomationProperties.GetName(current);
                var generated = current.GetValue(GeneratedAutomationNameProperty) as string;
                if (string.IsNullOrWhiteSpace(existing) ||
                    (!string.IsNullOrWhiteSpace(generated) &&
                     string.Equals(existing, generated, StringComparison.Ordinal)))
                {
                    var key = LocProps.GetKey((FrameworkElement)current);
                    var next = !string.IsNullOrWhiteSpace(key)
                        ? T(key)
                        : current switch
                        {
                            ButtonBase button => ReadAutomationText(button.Content),
                            MenuItem item => ReadAutomationText(item.Header),
                            TabControl tabs => ReadAutomationText(
                                (tabs.SelectedItem as TabItem)?.Header),
                            _ => null
                        };

                    if (string.IsNullOrWhiteSpace(next))
                        next = NearbyLabelText(current);
                    if (string.IsNullOrWhiteSpace(next))
                        next = ReadAutomationText(ToolTipService.GetToolTip(current));

                    if (!string.IsNullOrWhiteSpace(next))
                    {
                        AutomationProperties.SetName(current, next.Trim());
                        current.SetValue(GeneratedAutomationNameProperty, next.Trim());
                    }
                    var help = ReadAutomationText(ToolTipService.GetToolTip(current));
                    if (!string.IsNullOrWhiteSpace(help) &&
                        string.IsNullOrWhiteSpace(AutomationProperties.GetHelpText(current)) &&
                        !string.Equals(help.Trim(), AutomationProperties.GetName(current), StringComparison.Ordinal))
                        AutomationProperties.SetHelpText(current, help.Trim());
                }
            }

            foreach (var child in LogicalTreeHelper.GetChildren(current))
            {
                if (child is DependencyObject node)
                    pending.Push(node);
            }
        }
    }

    private static string? NearbyLabelText(DependencyObject current)
    {
        if (current is not FrameworkElement element)
            return null;
        var parent = LogicalTreeHelper.GetParent(element);
        if (parent is Grid grid)
        {
            var row = Grid.GetRow(element);
            var column = Grid.GetColumn(element);
            foreach (var sibling in grid.Children.OfType<TextBlock>())
            {
                if (Grid.GetRow(sibling) == row && Grid.GetColumn(sibling) < column &&
                    !string.IsNullOrWhiteSpace(sibling.Text))
                    return sibling.Text;
            }
        }
        if (parent is Panel panel)
        {
            var index = panel.Children.IndexOf(element);
            for (var i = index - 1; i >= 0; i--)
            {
                if (panel.Children[i] is TextBlock label &&
                    !string.IsNullOrWhiteSpace(label.Text))
                    return label.Text;
            }
        }
        return null;
    }

    private static string? ReadAutomationText(object? value) => value switch
    {
        string text => text,
        AccessText access => access.Text,
        TextBlock block => block.Text,
        _ => null
    };

    private bool _centralPassQueued;

    private void OnBaseLoaded(object sender, RoutedEventArgs e)
    {
        // Man 2026-12-25: every ribbon window appeared gray /
        // inactive for about a second, then activated. Cause: the
        // whole central pass (many full visual+logical tree walks:
        // compact fields, UI scale, grid attach, automation names,
        // contextual-search wiring, button passes) ran synchronously
        // inside Loaded, before first render/activation could be
        // processed, so Windows showed the frame inactive while the
        // UI thread was busy. Fix centrally: only what the first
        // paint needs to be correct runs now (direction, localized
        // text, geometry, language hook); the heavy tree-walk
        // passes are queued at Background priority in slices, after
        // the window has rendered and activated, so it opens active
        // immediately and each slice yields to input/render.
        // Central pass must never take the window down: a throw in
        // any step is catalog-reported and the window still opens.
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            ApplyBehaviorPreferences();
            ApplyBackdropKind();
            ApplyFlowDirection();
            ApplyLocalizedText();
            // Grid-dominant rows before first paint, so the table
            // is already the largest section when the window shows.
            ApplyGridDominantLayout();
            HookLanguageChanged();
            // Family opening-size contract (Man 2026-12-30):
            // cards about half the work-area width; a saved
            // oversized geometry is clamped on open, a saved
            // narrower size kept. Full-bounds windows open at
            // the main window's full bounds every time.
            if (OpenFullOwnerBounds)
                FitOwnerBounds();
            else
                ClampToWorkArea();
            // Man 2026-12-30: every window opens in the middle of
            // the screen regardless of the main window's place.
            // Saved size/state survive; saved position does not.
            if (WindowState == WindowState.Normal)
                WindowCentering.CenterOnScreen(this);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex,
                GetType().Name + ".OnBaseLoaded");
        }
        LogOpenTiming("first-paint", started);
        QueueCentralPassSlices();
    }

    private void LogOpenTiming(string phase, long started)
    {
        try
        {
            var ms = System.Diagnostics.Stopwatch
                .GetElapsedTime(started).TotalMilliseconds;
            if (ms >= 50)
                AppHost.Logging?.LogLifecycle("WindowOpenTiming",
                    $"{GetType().Name} {phase} {ms:0}ms");
        }
        catch (Exception exLog)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed,
                exLog, GetType().Name + ".LogOpenTiming");
        }
    }

    /// <summary>Heavy central tree-walk passes, deferred past first
    /// render/activation and sliced so no single slice can gray the
    /// window again. Order matches the old synchronous pass; no
    /// derived window reads these results inside its own Loaded
    /// handler (audited 2026-12-25), and Background priority runs
    /// before idle, so the window is fully wired moments after it
    /// appears active. A closed window skips remaining slices.</summary>
    private void QueueCentralPassSlices()
    {
        if (_centralPassQueued)
            return;
        _centralPassQueued = true;
        var slices = new Action[]
        {
            () =>
            {
                // ApplyGridDominantLayout already ran pre-paint in
                // OnBaseLoaded; repeating the full-tree pass here
                // was pure settle delay (Man 2026-12-31).
                ApplyFormLabelStyles();
                ApplyCompactFields();
                ApplyFieldLabelContract();
                ApplyFormProportions();
                UiScaleSvc.ApplyWindow(this);
                ApplyScheduleTint();
            },
            () =>
            {
                AttachGridSearch(this);
                ApplyAutomationNames(this);
                // Contextual search in EVERY window: designated
                // lookup fields (customer/item/account/...) that
                // the window did not wire itself get the central
                // F9/Enter behaviour.
                ContextualSearchAutoWire.AttachWindow(this);
            },
            () =>
            {
                NormalizeButtonColors();
                EnsureMainButtons();
                EnsureBottomCloseBar();
                ApplyButtonMinimum();
                // Sizing/state last: only now do the contract
                // buttons, right-click overflow and a central
                // Close exist in their final panels. There is
                // never a visible More button (Man 2026-12-25).
                ApplyButtonSizing();
                ApplyMainButtonStates(CollectMainButtons());
                ApplyShortcutToolTips();
                FocusFirstFieldIfUnfocused();
            }
        };
        // Yesterday's responsiveness restored (Man live
        // 2026-12-31 20:24: yesterday fast, today freezes).
        // Commit 25b187b40 changed these slices to ONE
        // dispatcher turn; that blocks input (move/close/
        // minimize) for the whole settle. Sliced Background
        // turns yield to input between slices — the window
        // stays movable/closable while it settles, exactly as
        // yesterday. Each slice stays individually timed.
        var settleStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        var index = 0;
        void RunSlice()
        {
            if (!IsLoaded || index >= slices.Length)
                return;
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                slices[index]();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(
                    ErrorCodes.WindowOperationFailed, ex,
                    GetType().Name + ".OnBaseLoaded.Deferred");
            }
            LogOpenTiming($"slice{index}", started);
            index++;
            if (index < slices.Length)
                Dispatcher.BeginInvoke(
                    System.Windows.Threading.DispatcherPriority.Background,
                    new Action(RunSlice));
            else
                LogOpenTiming("settle-total", settleStarted);
        }
        Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Background,
            new Action(RunSlice));
    }
    /// <summary>Places the window exactly over its owner's bounds
    /// (the main window), or over the work area when ownerless.</summary>
    private void FitOwnerBounds()
    {
        try
        {
            WindowState = WindowState.Normal;
            // Size follows the owner/work area; POSITION is the
            // screen centre (Man 2026-12-30), applied by the caller.
            if (Owner is { } owner && owner.ActualWidth > 0 && owner.ActualHeight > 0)
            {
                Width = Math.Max(MinWidth, owner.ActualWidth);
                Height = Math.Max(MinHeight, owner.ActualHeight);
            }
            else
            {
                var area = SystemParameters.WorkArea;
                Width = Math.Max(MinWidth, area.Width);
                Height = Math.Max(MinHeight, area.Height);
            }
        }
        catch (Exception exFit)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exFit, "BaseWin.FitOwnerBounds");
        }
    }

    // Grids whose first real row has already been highlighted once
    // (owner rule 2026-12-16: a table opens with its current row
    // coloured, never with no row chosen). Once per grid only, so a
    // later New/Clear (SelectedItem = null) or a refresh after Save
    // never yanks the editor back to the first row.
    private readonly HashSet<DataGrid> _initialRowSelectionDone = new();
    private readonly List<(DataGrid Grid, NotifyCollectionChangedEventHandler Handler)> _initialRowHandlers = new();

    private void AttachInitialRowSelection(DataGrid grid)
    {
        if (_initialRowHandlers.Any(h => ReferenceEquals(h.Grid, grid)))
            return;
        NotifyCollectionChangedEventHandler handler = (_, _) => QueueInitialRowSelection(grid);
        ((INotifyCollectionChanged)grid.Items).CollectionChanged += handler;
        _initialRowHandlers.Add((grid, handler));
        QueueInitialRowSelection(grid);
    }

    private void QueueInitialRowSelection(DataGrid grid)
    {
        if (_initialRowSelectionDone.Contains(grid))
            return;
        // Deferred: the window's own Loaded/refresh code runs after
        // the central pass and may set its own selection (saved row,
        // preselected document); that choice must win.
        grid.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_initialRowSelectionDone.Contains(grid))
                return;
            if (grid.SelectedItem is not null)
            {
                _initialRowSelectionDone.Add(grid);
                return;
            }
            foreach (var item in grid.Items)
            {
                if (item is null || item == CollectionView.NewItemPlaceholder)
                    continue;
                _initialRowSelectionDone.Add(grid);
                SelectGridRow(grid, item);
                return;
            }
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    // Late-created grids (Man 2026-12-25 residual): a table built
    // after its window loaded — tab content realized on selection,
    // a dialog sub-grid, a board rebuilt on refresh — never met
    // the one-time AttachGridSearch tree walk, so it kept only
    // the style switches and missed stretch/fill-column, entry
    // shape, document tint, layout persistence, initial-row
    // highlight and contextual first-cell search. One class
    // handler for every DataGrid Loaded in the program routes
    // each grid to its owning BaseWin exactly once, whenever it
    // is created; re-Loaded (tab switch back) only refreshes the
    // shape/fill, which late columns may have disturbed.
    static BaseWin()
    {
        EventManager.RegisterClassHandler(typeof(DataGrid),
            FrameworkElement.LoadedEvent,
            new RoutedEventHandler(OnAnyGridLoaded), true);
        // A tab realized after the central pass (late content)
        // gets the same field measurement as every other tab;
        // unselected tabs are already measured through the
        // logical tree in the central passes themselves.
        EventManager.RegisterClassHandler(typeof(TabControl),
            System.Windows.Controls.Primitives.Selector
                .SelectionChangedEvent,
            new SelectionChangedEventHandler(OnAnyTabSelected), true);
    }

    private readonly HashSet<DataGrid> _attachedGrids = new();
    private readonly HashSet<DataGrid> _gridShapeQueued = new();
    private readonly HashSet<object> _measuredTabContents = new();

    private static void OnAnyGridLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not DataGrid grid ||
            Window.GetWindow(grid) is not BaseWin owner)
            return;
        try
        {
            if (owner._attachedGrids.Contains(grid))
                owner.QueueGridShape(grid);
            else
                owner.AttachTableGrid(grid, owner.StableGridOrdinal(grid));
        }
        catch (Exception exLate)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed,
                exLate, owner.GetType().Name + ".LateGridAttach");
        }
    }

    private static void OnAnyTabSelected(object sender,
        SelectionChangedEventArgs e)
    {
        if (sender is not TabControl tabs ||
            Window.GetWindow(tabs) is not BaseWin owner ||
            tabs.SelectedItem is not TabItem { Content: { } content } ||
            !owner._measuredTabContents.Add(content))
            return;
        // Deferred past realization: the newly shown tab's fields
        // and grids exist in the visual tree only now. Grids also
        // arrive through OnAnyGridLoaded; fields need this pass
        // when the tab content itself was created late.
        owner.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!owner.IsLoaded)
                return;
            owner.ApplyFormLabelStyles();
            owner.ApplyCompactFields();
            owner.ApplyFieldLabelContract();
            owner.ApplyFormProportions();
            UiScaleSvc.ApplyWindow(owner);
            owner.AttachGridSearch(owner);
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>Coalesced shape/fill refresh for a grid whose
    /// columns arrived or changed after attach (report
    /// definitions, late tab columns): the name-search column
    /// first, fill column, and ancestors must hold for the
    /// columns the grid has NOW, not only at first attach.</summary>
    private void QueueGridShape(DataGrid grid)
    {
        if (!_gridShapeQueued.Add(grid))
            return;
        grid.Dispatcher.BeginInvoke(new Action(() =>
        {
            _gridShapeQueued.Remove(grid);
            EnforceEntryTableShape(grid);
            ApplyCentralDocumentTint(grid);
            NormalizeGridAncestors(grid);
            EnsureGridFillColumn(grid);
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>Every grid of this window in ONE deterministic
    /// order: logical tree first (structure order, unselected
    /// tabs included, independent of which tab is selected or
    /// which grid happened to Load first), then any visual-only
    /// remainder. The ordinal is the grid's persisted identity
    /// (layout/search preferences), so it must never depend on
    /// Loaded order — a late tab grid attaching with
    /// count-at-the-time shifted identities between sessions and
    /// applied one table's saved layout to another.</summary>
    private List<DataGrid> OrderedGrids()
    {
        var grids = new List<DataGrid>();
        var seen = new HashSet<DataGrid>();
        CollectGrids(this, grids, seen, visual: false);
        CollectGrids(this, grids, seen, visual: true);
        return grids;
    }

    private int StableGridOrdinal(DataGrid grid)
    {
        var index = OrderedGrids().IndexOf(grid);
        return index >= 0 ? index : _attachedGrids.Count;
    }

    private void AttachGridSearch(DependencyObject root)
    {
        // Visual tree alone misses grids on unselected tabs (a
        // TabControl realizes only the selected tab), so those tables
        // never got Ctrl+F search, layout persistence, or the Excel
        // cell contract. Walk the logical tree as well and attach to
        // every distinct grid exactly once, in encounter order.
        if (!ReferenceEquals(root, this))
        {
            var grids = new List<DataGrid>();
            var seen = new HashSet<DataGrid>();
            CollectGrids(root, grids, seen, visual: false);
            CollectGrids(root, grids, seen, visual: true);
            foreach (var grid in grids)
                AttachTableGrid(grid, StableGridOrdinal(grid));
            return;
        }
        var ordered = OrderedGrids();
        for (var ordinal = 0; ordinal < ordered.Count; ordinal++)
            AttachTableGrid(ordered[ordinal], ordinal);
    }

    /// <summary>Central table contract for one grid: search, layout
    /// persistence, Excel cell interaction, context menu, sort,
    /// virtualization, initial-row highlight, contextual cell
    /// search, and the selection contract (read-only tables select
    /// the whole row so it visibly changes color; editable tables
    /// select cells) when the window did not choose its own.
    /// Windows that create a table after Loaded (CRM pipeline
    /// board) call this so their tables are not second-class.</summary>
    protected void AttachTableGrid(DataGrid grid, int ordinal)
    {
            if (!_attachedGrids.Add(grid))
            {
                QueueGridShape(grid);
                return;
            }
            // Columns built after attach re-run the shape pass.
            grid.Columns.CollectionChanged -= OnGridColumnsChanged;
            grid.Columns.CollectionChanged += OnGridColumnsChanged;
            // Selection contract for grids whose window never called
            // GridEngine.ApplyStandard (audit 2026-12-17: 17 grids).
            ShouTech.App.Interaction.DataGridTableBehavior
                .EnsureCentralStyles(grid);
            ShouTech.App.Interaction.DataGridTableBehavior
                .NormalizeSelectionContract(grid);
            if (grid.AlternationCount == 0)
                grid.AlternationCount = 2;
            GridSearchBehavior.Attach(grid,
                $"{CurrentCompanyCode}/{AppState.CurrentUser?.Username ?? "anonymous"}/{GetType().Name}-Grid{ordinal}");
            GridLayoutBehavior.Attach(grid, this, ordinal);
            // Every grid gets the Excel cell contract + standard
            // right-click menu centrally, not only windows that call
            // GridEngine.ApplyStandard (neighbour audit 2026-12-16).
            ShouTech.App.Interaction.DataGridTableBehavior.SetEnableCellInteraction(grid, true);
            ShouTech.App.Interaction.DataGridTableBehavior.SetEnableStandardContextMenu(grid, true);
            // Right-mouse family (Man 2026-12-24): invoice / voucher /
            // card / report / picker tables each get their own cell
            // set from the one central mechanism; a grid whose window
            // already chose a family keeps its choice.
            if (grid.ReadLocalValue(
                    ShouTech.App.Interaction.DataGridTableBehavior.ContextFamilyProperty) ==
                DependencyProperty.UnsetValue)
                ShouTech.App.Interaction.DataGridTableBehavior.SetContextFamily(
                    grid,
                    ShouTech.App.Interaction.DataGridTableBehavior.FamilyForWindow(this));
            GridSortBehavior.Attach(grid);
            // Whole-program table contract (Man 2026-12-25, after
            // the same defect in window after window): every
            // table fills its area, carries the service
            // row-number column, and shows banded numbered empty
            // rows instead of an inactive void. Only an explicit
            // local ShowRowNumbers=false opts out of numbering.
            grid.HorizontalAlignment = HorizontalAlignment.Stretch;
            grid.VerticalAlignment = VerticalAlignment.Stretch;
            if (double.IsFinite(grid.Width))
                grid.Width = double.NaN;
            if (double.IsFinite(grid.Height))
                grid.Height = double.NaN;
            // A height/width cap freezes the table while the
            // window resizes (Man 2026-12-30).
            grid.MaxWidth = double.PositiveInfinity;
            grid.MaxHeight = double.PositiveInfinity;
            if (grid.ReadLocalValue(
                    ShouTech.App.Interaction.DataGridTableBehavior
                        .ShowRowNumbersProperty) == DependencyProperty.UnsetValue)
                ShouTech.App.Interaction.DataGridTableBehavior
                    .SetShowRowNumbers(grid, true);
            ShouTech.App.Interaction.DataGridTableBehavior
                .SetEnableScheduleFill(grid, true);
            EnforceEntryTableShape(grid);
            ApplyCentralDocumentTint(grid);
            NormalizeGridAncestors(grid);
            EnsureGridFillColumn(grid);
            grid.Loaded -= OnGridLoadedFillColumn;
            grid.Loaded += OnGridLoadedFillColumn;
            grid.SizeChanged -= OnGridSizeFillColumn;
            grid.SizeChanged += OnGridSizeFillColumn;
            // Recycling virtualization for every schedule, not only
            // GridEngine windows: long warehouse/report grids must
            // scroll without realizing every row.
            if (grid.ReadLocalValue(DataGrid.EnableRowVirtualizationProperty) ==
                    DependencyProperty.UnsetValue)
                grid.EnableRowVirtualization = true;
            if (grid.ReadLocalValue(DataGrid.EnableColumnVirtualizationProperty) ==
                    DependencyProperty.UnsetValue)
                grid.EnableColumnVirtualization = true;
            VirtualizingPanel.SetIsVirtualizing(grid, true);
            VirtualizingPanel.SetVirtualizationMode(grid, VirtualizationMode.Recycling);
            ScrollViewer.SetCanContentScroll(grid, true);
            // Scrollbar contract (Man 2026-12-30): Auto both ways
            // centrally — the star fill prevents the horizontal
            // bar in the normal range, genuine overflow stays
            // reachable, no local Disabled can strand columns.
            ScrollViewer.SetHorizontalScrollBarVisibility(
                grid, ScrollBarVisibility.Auto);
            ScrollViewer.SetVerticalScrollBarVisibility(
                grid, ScrollBarVisibility.Auto);
            AttachInitialRowSelection(grid);
            // Designated schedule cells (account/item/party/
            // warehouse columns) get contextual search centrally;
            // a window's own cell wiring registers first and wins.
            grid.PreparingCellForEdit -= OnGridPreparingCellForEdit;
            grid.PreparingCellForEdit += OnGridPreparingCellForEdit;
    }

    private void OnGridColumnsChanged(object? sender,
        NotifyCollectionChangedEventArgs e)
    {
        // Sender is the column collection, not the grid: find the
        // attached grid that owns it (few grids per window).
        foreach (var grid in _attachedGrids)
            if (ReferenceEquals(grid.Columns, sender))
            {
                QueueGridShape(grid);
                return;
            }
    }

    private void OnGridLoadedFillColumn(object sender, RoutedEventArgs e)
    {
        if (sender is DataGrid grid)
            // After layout restore (which rewrites saved widths
            // and order) the entry-table shape and the fill
            // column must still hold.
            grid.Dispatcher.BeginInvoke(
                new Action(() =>
                {
                    EnforceEntryTableShape(grid);
                    EnsureGridFillColumn(grid);
                }),
                System.Windows.Threading.DispatcherPriority.Background);
    }

    // Bound, combo and template columns alike (template via
    // ClipboardContentBinding/SortMemberPath): a name column
    // built as a template is still the name-search column.
    private static string? ColumnPath(DataGridColumn column)
        => GridSearchBehavior.ColumnPath(column)?.Split('.')[^1];

    private static bool IsNameSearchColumn(DataGridColumn column)
        => ColumnPath(column) is "Description" or "Name"
            or "ItemName" or "ItemDescription" or "MaterialName"
            or "AccountName" or "PartyName" or "CustomerName"
            or "SupplierName" or "EmployeeName";

    /// <summary>Entry-table shape, centrally for every window
    /// (Man 2026-12-25, whole-program grid audit — the same
    /// defect in window after window for two months): the first
    /// data column after the service row-number column is the
    /// Name search column. Generated windows put LineNo / ItemId
    /// / code first and the name later (sometimes read-only, so
    /// the first cell could not search at all). In an editable
    /// grid: internal line-number/id columns hide (the service
    /// numbering column already numbers the rows), the
    /// name-search column moves first and becomes editable so
    /// typing part of a name searches and fills the row.
    /// Read-only report grids are untouched: their first column
    /// is whatever the report means.</summary>
    private static void EnforceEntryTableShape(DataGrid grid)
    {
        try
        {
            if (grid.IsReadOnly || grid.Columns.Count == 0)
                return;
            foreach (var column in grid.Columns)
                if (ColumnPath(column) is "LineNo" or "LineId"
                        or "ItemId" or "SourceLineNo")
                    column.Visibility = Visibility.Collapsed;
            var name = grid.Columns
                .Where(c => c.Visibility == Visibility.Visible
                    && IsNameSearchColumn(c))
                .OrderBy(c => c.DisplayIndex)
                .FirstOrDefault();
            if (name is null)
                return;
            // A name column beside a code column is a search
            // cell, not a display: make it writable (the search
            // fills the code). A lone Name with only a Code
            // sibling is a definition card's identity — it is
            // already writable there and stays as designed.
            var siblings = grid.Columns
                .Select(ColumnPath)
                .Where(p => p is not null)
                .ToHashSet(StringComparer.Ordinal);
            // Returns/POS-exchange lines bind the item code as
            // plain Code beside Unit (sales/purchase returns):
            // Description beside Code+Unit is the item name
            // search. Name beside Code+Unit is NOT (POS/QC/
            // barcode definitions keep their identity name).
            var codeSibling = siblings.Contains("ItemCode")
                || siblings.Contains("AccountCode")
                || siblings.Contains("PartyCode")
                || siblings.Contains("CustomerCode")
                || siblings.Contains("SupplierCode")
                || (ColumnPath(name) == "Description"
                    && siblings.Contains("Code")
                    && siblings.Contains("Unit"));
            if (name.IsReadOnly && codeSibling)
                name.IsReadOnly = false;
            // Name-first is the default shape, not a cage: once
            // the user saved their own column order (header drag
            // / reorder dialog), reopening or switching tabs must
            // not force the name back to front and re-save over
            // their choice (issue 40 audit).
            // A declared numbering column stays before the name
            // column (reading-start strip, Man 2026-12-26 Items
            // Groups): name-first means first DATA column.
            var firstDataIndex = grid.Columns
                .OrderBy(c => c.DisplayIndex)
                .FirstOrDefault() is { } first
                && ColumnPath(first) is "Number" or "RowNumber"
                ? 1 : 0;
            if (name.DisplayIndex != firstDataIndex
                && !GridLayoutBehavior.HasSavedLayout(grid))
                name.DisplayIndex = firstDataIndex;
        }
        catch (Exception exShape)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed,
                exShape, "BaseWin.EnforceEntryTableShape");
        }
    }

    private void OnGridSizeFillColumn(object sender, SizeChangedEventArgs e)
    {
        if (sender is DataGrid grid && e.WidthChanged)
            EnsureGridFillColumn(grid);
    }

    // Designed MinWidth of star/fill columns, captured before the
    // first narrow-window pass lowers the effective minimum, so
    // widening restores it instead of ratcheting down to 60.
    private static readonly System.Runtime.CompilerServices
        .ConditionalWeakTable<DataGrid,
            Dictionary<DataGridColumn, double>> _fillDesignedMin = new();

    /// <summary>A table never begins mid-window or leaves half
    /// its area empty (Man 2026-12-25/30): one fill column always
    /// exists — the name/statement column first, else the widest
    /// uncapped column — as a star, even when fixed columns
    /// currently overflow, so resizing is continuous in both
    /// directions with no pop-in. The effective minimum is
    /// recomputed every pass from the true viewport (template
    /// ScrollViewer, so the vertical bar and row-number gutter
    /// are already excluded): narrow windows lower it toward 60
    /// so numbering and the first column stay at the reading
    /// start, wide windows restore the designed minimum.</summary>
    private static void EnsureGridFillColumn(DataGrid grid)
    {
        try
        {
            if (grid.ActualWidth <= 0 || grid.Columns.Count == 0)
                return;
            var visible = grid.Columns
                .Where(c => c.Visibility == Visibility.Visible)
                .ToList();
            if (visible.Count == 0)
                return;
            var designed = _fillDesignedMin.GetOrCreateValue(grid);
            var starColumns = visible
                .Where(c => c.Width.UnitType ==
                    DataGridLengthUnitType.Star)
                .ToList();
            if (starColumns.Count == 0)
            {
                var fill = visible
                    .Where(c => c is not DataGridCheckBoxColumn
                        && c.MaxWidth >= 400)
                    .OrderByDescending(c =>
                        IsNameSearchColumn(c) || IsNameLikeColumn(c))
                    .ThenByDescending(c => Math.Max(c.ActualWidth,
                        c.Width.UnitType == DataGridLengthUnitType.Pixel
                            ? c.Width.Value : 0))
                    .FirstOrDefault()
                    ?? visible.FirstOrDefault(
                        c => c is not DataGridCheckBoxColumn);
                if (fill is null)
                    return;
                var declared = fill.Width.UnitType ==
                               DataGridLengthUnitType.Pixel &&
                               double.IsFinite(fill.Width.Value)
                    ? fill.Width.Value
                    : 120;
                if (!designed.ContainsKey(fill))
                    designed[fill] = Math.Max(fill.MinWidth,
                        Math.Clamp(declared, 120, 180));
                fill.Width = new DataGridLength(
                    1, DataGridLengthUnitType.Star);
                starColumns = new List<DataGridColumn> { fill };
            }
            foreach (var star in starColumns)
                if (!designed.ContainsKey(star))
                    designed[star] = Math.Max(star.MinWidth, 120);
            var viewport = GridViewportWidth(grid);
            var fixedOnly = visible
                .Where(c => c.Width.UnitType !=
                    DataGridLengthUnitType.Star)
                .Sum(c => c.Width.UnitType ==
                            DataGridLengthUnitType.Pixel &&
                        double.IsFinite(c.Width.Value)
                    ? c.Width.Value
                    : c.ActualWidth);
            var room = viewport - fixedOnly;
            var totalWeight = starColumns.Sum(
                c => Math.Max(0.1, c.Width.Value));
            foreach (var star in starColumns)
            {
                var share = room
                    * Math.Max(0.1, star.Width.Value) / totalWeight;
                star.MinWidth = Math.Min(designed[star],
                    Math.Max(60, share));
            }
            // Numbering gutter grows with the row count so 5-6
            // digit numbers never clip at bold 11.
            if (grid.HeadersVisibility is
                    DataGridHeadersVisibility.All
                    or DataGridHeadersVisibility.Row)
            {
                // Computed number-only width (Man 2026-12-30),
                // plus audit check space only while audited
                // rows exist — never the old fixed 38 floor.
                ShouTech.App.Interaction.DataGridTableBehavior
                    .ApplyRowHeaderWidth(grid);
            }
        }
        catch (Exception exFill)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed,
                exFill, "BaseWin.EnsureGridFillColumn");
        }
    }

    /// <summary>True columns viewport: the template ScrollViewer
    /// already excludes row header, vertical scrollbar and
    /// border. Falls back to ActualWidth minus gutter/bar.</summary>
    private static double GridViewportWidth(DataGrid grid)
    {
        var pending = new Stack<DependencyObject>();
        pending.Push(grid);
        while (pending.Count > 0)
        {
            var node = pending.Pop();
            if (node is ScrollViewer scroll
                && !ReferenceEquals(node, grid)
                && scroll.ViewportWidth > 0)
                return scroll.ViewportWidth;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                pending.Push(VisualTreeHelper.GetChild(node, i));
        }
        var headerWidth = grid.HeadersVisibility is
                DataGridHeadersVisibility.All
                or DataGridHeadersVisibility.Row
            ? grid.RowHeaderWidth
            : 0;
        return Math.Max(0, grid.ActualWidth - headerWidth
            - SystemParameters.VerticalScrollBarWidth);
    }

    private static bool IsNameLikeColumn(DataGridColumn column)
    {
        var identity = (column.SortMemberPath ?? string.Empty) + " " +
                       (column.Header?.ToString() ?? string.Empty);
        return identity.Contains("Name", StringComparison.OrdinalIgnoreCase) ||
               identity.Contains("Statement", StringComparison.OrdinalIgnoreCase) ||
               identity.Contains("Description", StringComparison.OrdinalIgnoreCase) ||
               identity.Contains("Item", StringComparison.OrdinalIgnoreCase) ||
               identity.Contains("Account", StringComparison.OrdinalIgnoreCase) ||
               identity.Contains("Customer", StringComparison.OrdinalIgnoreCase) ||
               identity.Contains("Supplier", StringComparison.OrdinalIgnoreCase) ||
               identity.Contains("Warehouse", StringComparison.OrdinalIgnoreCase) ||
               identity.Contains("الاسم", StringComparison.Ordinal) ||
               identity.Contains("البيان", StringComparison.Ordinal) ||
               identity.Contains("المادة", StringComparison.Ordinal) ||
               identity.Contains("الحساب", StringComparison.Ordinal);
    }

    /// <summary>Document-type table color centrally for the
    /// order/receipt/payment/settlement families that used the
    /// generic zebra (Man 2026-12-24: each document type its
    /// own clearly contrasting color). Invoice/journal/cash/
    /// cheque windows choose their exact kind themselves.</summary>
    private void ApplyCentralDocumentTint(DataGrid grid)
    {
        var kind = GetType().Name switch
        {
            "OrdWin" or "PurchaseRequisitionWin"
                or "SupplierQuotationEntryWin" => "Order",
            "SalesDeliveryWin" => "SalesInvoice",
            "SalesReturnWin" => "SalesReturn",
            "PurchaseReturnWin" or "PurchaseReceiptReturnWin"
                => "PurchaseReturn",
            "PayRecWin" => "ReceiptVoucher",
            "InvPayWin" => "PaymentVoucher",
            "SetlWin" => "Voucher",
            "JobCardWin" => "Order",
            _ => null
        };
        if (kind != null)
            grid.SetResourceReference(
                DataGrid.AlternatingRowBackgroundProperty,
                GridEngine.DocumentTintKey(kind));
    }

    /// <summary>
    /// Grid resize contract (Man 2026-12-30): a table expands and
    /// shrinks with its window and never begins mid-window. The
    /// whole ancestor chain is normalized, not only the root:
    /// every ancestor stretches to its section edge (reading-start
    /// in RTL and LTR alike), fixed sizes and height/width caps on
    /// the chain are cleared, a Grid track holding a table becomes
    /// the star track (several table rows share the remaining
    /// height; header/totals star bands shrink to content), a
    /// DockPanel table host becomes the filling last child, a
    /// StackPanel holding tables becomes a Grid whose table rows
    /// are star (a stack measures children at desired height, so
    /// the table could never grow), and a ScrollViewer host pins
    /// its content minimum to the viewport so the table fills a
    /// large window yet scrolls on a small one. Splitter layouts
    /// keep their proportions; tree/list/canvas/tab shares keep
    /// theirs. Declared fixed-purpose exceptions: none — a table
    /// that must stay small is a design defect under this rule.
    /// </summary>
    private static readonly System.Runtime.CompilerServices
        .ConditionalWeakTable<ScrollViewer, object> _scrollFillHooked = new();
    private static readonly System.Runtime.CompilerServices
        .ConditionalWeakTable<StackPanel, object> _stackFillHooked = new();

    private static void NormalizeGridAncestors(DataGrid grid)
    {
        try
        {
            DependencyObject? current = grid;
            while (current != null && current is not Window)
            {
                var parent = WpfTree.ParentOf(current);
                if (parent == null)
                    break;
                if (current is FrameworkElement element &&
                    element.TemplatedParent == null)
                {
                    element.HorizontalAlignment =
                        HorizontalAlignment.Stretch;
                    element.VerticalAlignment =
                        VerticalAlignment.Stretch;
                    // A fixed size or cap anywhere on the chain
                    // (grid MaxHeight=140, host Height=260, ...)
                    // freezes the table while the window resizes.
                    if (double.IsFinite(element.Width))
                        element.Width = double.NaN;
                    if (double.IsFinite(element.Height))
                        element.Height = double.NaN;
                    element.MaxWidth = double.PositiveInfinity;
                    element.MaxHeight = double.PositiveInfinity;
                    if (parent is Grid host)
                        NormalizeGridTracks(host);
                    else if (parent is DockPanel dock)
                        MakeDockFill(dock, element);
                    else if (parent is StackPanel stack)
                    {
                        var replaced = TransformStackToGrid(stack);
                        if (replaced != null)
                        {
                            current = replaced;
                            continue;
                        }
                        HookStackFill(stack);
                    }
                    else if (parent is ScrollViewer scroll)
                        HookScrollFill(scroll);
                }
                current = parent;
            }
        }
        catch (Exception exAnc)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed,
                exAnc, "BaseWin.NormalizeGridAncestors");
        }
    }

    /// <summary>Every track holding a table becomes star; empty
    /// star tracks before it (the spacer that made the table
    /// begin mid-window) collapse to Auto; non-table star rows
    /// shrink to content unless they hold a tree/list/canvas/tab
    /// share. Table columns become star so the table fills its
    /// section width from the reading-start edge.</summary>
    private static void NormalizeGridTracks(Grid host)
    {
        if (host.Children.Cast<UIElement>().Any(c => c is GridSplitter))
            return;
        var gridRows = new HashSet<int>();
        var keepRows = new HashSet<int>();
        var gridCols = new HashSet<int>();
        var occupiedRows = new HashSet<int>();
        var occupiedCols = new HashSet<int>();
        foreach (UIElement child in host.Children)
        {
            if (child.Visibility == Visibility.Collapsed)
                continue;
            var row = Grid.GetRow(child);
            var col = Grid.GetColumn(child);
            for (var r = row; r < row + Math.Max(1, Grid.GetRowSpan(child)); r++)
            {
                occupiedRows.Add(r);
                if (ContainsOutsideTabs(child, typeof(DataGrid)))
                    gridRows.Add(r);
                else if (ContainsOutsideTabs(child, typeof(TreeView))
                         || ContainsOutsideTabs(child, typeof(ListBox))
                         || ContainsOutsideTabs(child, typeof(Canvas))
                         || ContainsOutsideTabs(child, typeof(TabControl)))
                    keepRows.Add(r);
            }
            for (var c = col; c < col + Math.Max(1, Grid.GetColumnSpan(child)); c++)
            {
                occupiedCols.Add(c);
                if (ContainsOutsideTabs(child, typeof(DataGrid)))
                    gridCols.Add(c);
            }
        }
        if (gridRows.Count == 0 && gridCols.Count == 0)
            return;
        for (var i = 0; i < host.RowDefinitions.Count; i++)
        {
            var def = host.RowDefinitions[i];
            if (gridRows.Contains(i))
            {
                var weight = def.Height.IsStar
                    ? Math.Max(0.5, def.Height.Value)
                    : def.Height.IsAbsolute
                        ? Math.Clamp(def.Height.Value / 300.0, 0.5, 2.0)
                        : 1.0;
                def.Height = new GridLength(weight, GridUnitType.Star);
                if (def.MinHeight < 120)
                    def.MinHeight = 120;
                if (def.MinHeight > 240)
                    def.MinHeight = 240;
                def.MaxHeight = double.PositiveInfinity;
            }
            else if (def.Height.IsStar
                     && (!occupiedRows.Contains(i)
                         || !keepRows.Contains(i)))
            {
                def.Height = GridLength.Auto;
                // A scrolling header/totals band is capped so it
                // can never squeeze the table away when small.
                if (host.Children.Cast<UIElement>().Any(c =>
                        Grid.GetRow(c) == i
                        && ContainsOutsideTabs(c, typeof(ScrollViewer)))
                    && def.MaxHeight > 300)
                    def.MaxHeight = 300;
            }
        }
        for (var i = 0; i < host.ColumnDefinitions.Count; i++)
        {
            var def = host.ColumnDefinitions[i];
            if (gridCols.Contains(i))
            {
                var weight = def.Width.IsStar
                    ? Math.Max(0.5, def.Width.Value)
                    : def.Width.IsAbsolute
                        ? Math.Clamp(def.Width.Value / 400.0, 0.5, 2.0)
                        : 1.0;
                def.Width = new GridLength(weight, GridUnitType.Star);
                if (def.MinWidth > 240)
                    def.MinWidth = 240;
                def.MaxWidth = double.PositiveInfinity;
            }
            else if (def.Width.IsStar && !occupiedCols.Contains(i))
                def.Width = GridLength.Auto;
        }
    }

    /// <summary>A docked table host keeps its declared size; the
    /// filling last child takes every remaining pixel. Move the
    /// table host last (docked siblings keep their edges).</summary>
    private static void MakeDockFill(DockPanel dock, FrameworkElement element)
    {
        if (!dock.LastChildFill
            || dock.Children.Count < 2
            || ReferenceEquals(dock.Children[^1], element))
            return;
        dock.Children.Remove(element);
        dock.Children.Add(element);
    }

    /// <summary>A StackPanel measures children at desired size:
    /// a table inside can never expand with the window. Replace
    /// an unnamed stack holding tables with a Grid — table rows
    /// star (min 120), everything else Auto — preserving order,
    /// margins and attached placement. Named stacks keep their
    /// identity (code may add children later) and get the
    /// size-distribution hook instead.</summary>
    private static Grid? TransformStackToGrid(StackPanel stack)
    {
        if (!string.IsNullOrEmpty(stack.Name)
            || stack.Children.Count < 2
            || stack.Children.Cast<UIElement>()
                .Any(c => c is GridSplitter)
            || !stack.Children.Cast<UIElement>().Any(c =>
                ContainsOutsideTabs(c, typeof(DataGrid))))
            return null;
        var vertical = stack.Orientation == Orientation.Vertical;
        var grid = new Grid
        {
            Margin = stack.Margin,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            FlowDirection = stack.FlowDirection,
            Visibility = stack.Visibility,
            IsEnabled = stack.IsEnabled,
            Background = stack.Background,
            Tag = stack.Tag
        };
        var children = stack.Children.Cast<UIElement>().ToList();
        foreach (var child in children)
        {
            var isTable = ContainsOutsideTabs(child, typeof(DataGrid));
            if (vertical)
                grid.RowDefinitions.Add(isTable
                    ? new RowDefinition
                    {
                        Height = new GridLength(1, GridUnitType.Star),
                        MinHeight = 120
                    }
                    : new RowDefinition { Height = GridLength.Auto });
            else
                grid.ColumnDefinitions.Add(isTable
                    ? new ColumnDefinition
                    {
                        Width = new GridLength(1, GridUnitType.Star),
                        MinWidth = 160
                    }
                    : new ColumnDefinition { Width = GridLength.Auto });
        }
        stack.Children.Clear();
        for (var i = 0; i < children.Count; i++)
        {
            if (vertical)
                Grid.SetRow(children[i], i);
            else
                Grid.SetColumn(children[i], i);
            if (children[i] is FrameworkElement fe)
            {
                fe.HorizontalAlignment = HorizontalAlignment.Stretch;
                if (vertical
                    && ContainsOutsideTabs(fe, typeof(DataGrid)))
                    fe.VerticalAlignment = VerticalAlignment.Stretch;
            }
            grid.Children.Add(children[i]);
        }
        // Attached placement of the stack itself moves to the grid.
        Grid.SetRow(grid, Grid.GetRow(stack));
        Grid.SetColumn(grid, Grid.GetColumn(stack));
        Grid.SetRowSpan(grid, Grid.GetRowSpan(stack));
        Grid.SetColumnSpan(grid, Grid.GetColumnSpan(stack));
        DockPanel.SetDock(grid, DockPanel.GetDock(stack));
        var parent = WpfTree.ParentOf(stack);
        switch (parent)
        {
            case Panel panel:
                var index = panel.Children.IndexOf(stack);
                if (index < 0)
                    return null;
                panel.Children.RemoveAt(index);
                panel.Children.Insert(index, grid);
                return grid;
            case Border border:
                border.Child = grid;
                return grid;
            case ScrollViewer scroll:
                scroll.Content = grid;
                return grid;
            case ContentControl content:
                content.Content = grid;
                return grid;
            case Decorator decorator:
                decorator.Child = grid;
                return grid;
            default:
                // Unknown host: put the children back untouched.
                grid.Children.Clear();
                foreach (var child in children)
                    stack.Children.Add(child);
                return null;
        }
    }

    /// <summary>Named stack fallback: distribute the stack's
    /// extra height (window enlarged) to its table children and
    /// take it back first when the window shrinks, floor 120, so
    /// fields and buttons never disappear before the table.</summary>
    private static void HookStackFill(StackPanel stack)
    {
        if (_stackFillHooked.TryGetValue(stack, out _))
            return;
        _stackFillHooked.Add(stack, new object());
        var bases = new Dictionary<UIElement, double>();
        var busy = false;
        stack.SizeChanged += (_, _) =>
        {
            if (busy || stack.ActualHeight <= 0)
                return;
            busy = true;
            try
            {
                var vertical =
                    stack.Orientation == Orientation.Vertical;
                var available = vertical
                    ? stack.ActualHeight
                    : stack.ActualWidth;
                double Base(UIElement c)
                {
                    if (!bases.TryGetValue(c, out var b))
                    {
                        b = vertical
                            ? Math.Max(c.DesiredSize.Height,
                                (c as FrameworkElement)?.ActualHeight ?? 0)
                            : Math.Max(c.DesiredSize.Width,
                                (c as FrameworkElement)?.ActualWidth ?? 0);
                        bases[c] = b;
                    }
                    return b;
                }
                var tables = stack.Children.Cast<UIElement>()
                    .Where(c => c.Visibility != Visibility.Collapsed
                        && ContainsOutsideTabs(c, typeof(DataGrid)))
                    .ToList();
                if (tables.Count == 0)
                    return;
                var others = stack.Children.Cast<UIElement>()
                    .Where(c => c.Visibility != Visibility.Collapsed
                        && !tables.Contains(c))
                    .Sum(c => Base(c)
                        + (c is FrameworkElement fe
                            ? vertical
                                ? fe.Margin.Top + fe.Margin.Bottom
                                : fe.Margin.Left + fe.Margin.Right
                            : 0));
                var tableMargins = tables.Sum(c =>
                    c is FrameworkElement fe
                        ? vertical
                            ? fe.Margin.Top + fe.Margin.Bottom
                            : fe.Margin.Left + fe.Margin.Right
                        : 0);
                var share = Math.Max(vertical ? 120 : 160,
                    (available - others - tableMargins)
                    / tables.Count);
                foreach (var table in tables)
                    if (table is FrameworkElement fe)
                    {
                        if (vertical)
                            fe.Height = share;
                        else
                            fe.Width = share;
                    }
            }
            catch (Exception exStack)
            {
                AppHost.Errors.Report(
                    ErrorCodes.WindowOperationFailed, exStack,
                    "BaseWin.HookStackFill");
            }
            finally
            {
                busy = false;
            }
        };
    }

    /// <summary>Inside a ScrollViewer content is measured with
    /// infinite height, so a star table row collapses to desired
    /// size. Pin the content minimum to the viewport: large
    /// window, table fills; small window, content scrolls.</summary>
    private static void HookScrollFill(ScrollViewer scroll)
    {
        if (_scrollFillHooked.TryGetValue(scroll, out _))
            return;
        _scrollFillHooked.Add(scroll, new object());
        void Apply()
        {
            if (scroll.Content is FrameworkElement content)
            {
                if (scroll.ViewportHeight > 0)
                    content.MinHeight = scroll.ViewportHeight;
                if (scroll.ViewportWidth > 0)
                    content.MinWidth = scroll.ViewportWidth;
            }
        }
        scroll.SizeChanged += (_, _) => Apply();
        scroll.Loaded += (_, _) => Apply();
        Apply();
    }

    private void OnGridPreparingCellForEdit(
        object? sender, DataGridPreparingCellForEditEventArgs e)
    {
        try
        {
            ContextualSearchAutoWire.AttachGridCell(this, (DataGrid)sender!, e);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex,
                $"{GetType().Name}.ContextualSearchGridCell");
        }
    }

    private static void CollectGrids(
        DependencyObject root, List<DataGrid> grids, HashSet<DataGrid> seen, bool visual)
    {
        if (root is DataGrid grid)
        {
            if (seen.Add(grid))
                grids.Add(grid);
            return; // never walk a grid's realized rows/cells
        }

        if (visual)
        {
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
                CollectGrids(VisualTreeHelper.GetChild(root, index), grids, seen, visual);
        }
        else
        {
            foreach (var child in LogicalTreeHelper.GetChildren(root))
                if (child is DependencyObject dependency)
                    CollectGrids(dependency, grids, seen, visual);
        }
    }

    /// <summary>True when WinPref restored a saved geometry for
    /// this window (see OnSourceInitialized).</summary>
    private bool _geometryRestored;

    /// <summary>
    /// Geometry restore happens here, not in the constructor or at
    /// Loaded: the platform guidance is to restore inside
    /// OnSourceInitialized — restoring earlier misplaces maximized
    /// windows on multi-monitor setups.
    /// </summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        WireGeometryPersistence();
    }

    /// <summary>Hook for derived windows to restore their own
    /// persisted state (pane widths, selected tab, expanded
    /// sections) via PrefGet — called right after the geometry
    /// restore, whether or not a geometry record existed.</summary>
    protected virtual void OnRestoreWindowState()
    {
    }

    /// <summary>Hook for derived windows to persist their own
    /// state via PrefSet — called on Closing, before the geometry
    /// save.</summary>
    protected virtual void OnSaveWindowState()
    {
    }

    /// <summary>Reads one of this window's named state values from
    /// the per-user store (company defaults underneath).</summary>
    protected string? PrefGet(string key) => WinPref.LoadValue(GeometryScope(), key);

    /// <summary>Saves one of this window's named state values to
    /// the per-user store.</summary>
    protected void PrefSet(string key, string value) => WinPref.SaveValue(GeometryScope(), key, value);

    // Windows 11 backdrop layering: the shell window keeps the full
    // Mica backdrop (the central WindowBackdropKind token); secondary
    // windows — everything the shell owns — use Mica Alt, the flatter
    // transient-window item Windows 11 itself uses for dialogs,
    // so the shell reads as the surface behind its tools. Best effort:
    // Win11Chrome no-ops where the DWM backdrop is unsupported.
    private void ApplyBackdropKind()
    {
        Win11Chrome.SetBackdrop(
            this,
            Owner != null
                ? Win11Chrome.BackdropKind.MicaAlt
                : Win11Chrome.ResolveBackdropKind());
    }

    // ================================================================
    // BUTTON CONTRACT + ONE BUTTON COLOR (Man 2026-12-23/25)
    //
    // Reports: Preview / Print / Close only. Cards and entry
    // windows: New / Edit / Delete / Cancel / Close, with Save
    // replacing Edit in the new/edit flow. Invoices, vouchers
    // and printable entry documents add Preview and Print.
    // Tool/dialog windows keep their real essential actions and
    // Close; they never grow fake entry buttons. Secondary
    // actions live on right-click — there is no More button.
    // Button colors come only from central theme files: every
    // button one color, only Delete near-red.
    // ================================================================

    /// <summary>Printable entry documents by window type: the
    /// invoice/voucher/order families Man named for Preview and
    /// Print. Pure seam for tests.</summary>
    internal static bool IsPrintableEntryWindowName(string? name) => name is
        "InvoiceWin" or "JrnWin" or "CashJournalWin" or "CshWin" or
        "ChqWin" or "OrdWin" or "SetlWin" or "InvPayWin" or
        "PayRecWin" or "SalesDeliveryWin" or "SalesReturnWin" or
        "PurchaseReturnWin" or "PurchaseReceiptReturnWin" or
        "SupplierQuotationEntryWin" or "JobCardWin";

    private WindowButtonKind ResolveButtonKind(List<Button> buttons)
    {
        if (ButtonKind != WindowButtonKind.Auto)
            return ButtonKind;
        if (IsReportWindow)
            return WindowButtonKind.Report;
        if (IsCardWindow)
            return WindowButtonKind.Card;
        if (IsPrintableEntryWindowName(GetType().Name))
            return WindowButtonKind.PrintableEntry;
        var verbs = buttons
            .Where(b => b.Visibility == Visibility.Visible)
            .Select(b => MainVerbForSegment(PrimarySegment(b)))
            .Where(v => v != null)
            .ToHashSet(StringComparer.Ordinal);
        var entrySignals = verbs.Count(v =>
            v is "New" or "Edit" or "Delete" or "Save");
        var declaredEntry = (EssentialActionKeys ?? Array.Empty<string>())
            .Select(key => MainVerbForSegment(
                key[(key.LastIndexOf('.') + 1)..]))
            .Count(v => v is "New" or "Edit" or "Delete" or "Save");
        return entrySignals + declaredEntry >= 2
            ? WindowButtonKind.Entry
            : WindowButtonKind.Tool;
    }

    private static string[] ContractVerbs(WindowButtonKind kind) => kind switch
    {
        WindowButtonKind.Report => ReportButtonVerbs,
        WindowButtonKind.Card => CardButtonVerbs,
        WindowButtonKind.PrintableEntry => PrintableButtonVerbs,
        WindowButtonKind.Entry => MainButtonVerbs,
        _ => Array.Empty<string>()
    };

    private void NormalizeButtonColors()
    {
        if (ButtonMinimumExempt)
            return;
        try
        {
            var buttons = new List<Button>();
            CollectButtons(this, buttons);
            foreach (var button in buttons)
            {
                if (button.TemplatedParent != null ||
                    IsFixedAffordanceButton(button))
                    continue;
                var verb = MainVerbForSegment(PrimarySegment(button));
                button.SetResourceReference(StyleProperty,
                    verb == "Delete"
                        ? "VisuDangerButtonStyle"
                        : "VisuButtonStyle");
                button.ClearValue(Control.BackgroundProperty);
                button.ClearValue(Control.ForegroundProperty);
                button.ClearValue(Control.BorderBrushProperty);
                if (button.MinWidth > 0 && verb != null)
                    button.MinWidth = 0;
            }
        }
        catch (Exception exColor)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed,
                exColor, "BaseWin.NormalizeButtonColors");
        }
    }

    private static bool IsFixedAffordanceButton(Button button)
    {
        if (string.Equals(button.Tag as string, "FixedSizeButton",
                StringComparison.Ordinal))
            return true;
        var key = ActionKey(button);
        if (key != null && key.StartsWith("RecordNavigation.",
                StringComparison.Ordinal))
            return true;
        // Icon/glyph squares and designer color swatches are the
        // interface itself, not action-bar buttons.
        return double.IsFinite(button.Width) && button.Width <= 48 &&
               !IsSizableButtonText(ButtonLabelText(button),
                   PrimarySegment(button));
    }

    private static string? PrimarySegment(Button button)
    {
        var key = LocProps.GetKey(button) ?? button.Tag as string;
        if (string.IsNullOrWhiteSpace(key))
        {
            // Owner defect 2026-12-18: windows whose buttons carry
            // no localization key (content set in code, e.g.
            // warehouse card BtnNew/BtnClose) were invisible to the
            // six-button pass, which injected a duplicate bar.
            // Fall back to the button name: BtnNew -> New.
            var name = button.Name;
            if (name.StartsWith("Btn", StringComparison.Ordinal) && name.Length > 3)
                return name[3..];
            // Code-set content (dialogs): match the localized
            // verb text so OK/Cancel dialogs are recognized.
            if (button.Content is string text && text.Length > 0)
                foreach (var verb in new[] { "OK", "Cancel", "Close", "New", "Edit",
                             "Delete", "Preview", "Save", "Refresh", "Print" })
                    if (string.Equals(text, T("Common." + verb), StringComparison.Ordinal))
                        return verb;
            return null;
        }
        var dot = key.LastIndexOf('.');
        return dot >= 0 ? key[(dot + 1)..] : key;
    }

    private static void CollectButtons(DependencyObject root, List<Button> into)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is not DependencyObject node)
                continue;
            if (node is Button button)
                into.Add(button);
            if (node is DataGrid or TreeView or ListBox)
                continue;
            CollectButtons(node, into);
        }
    }

    // ================================================================
    // GUARANTEED BOTTOM CLOSE (all-menus audit 2026-12-16)
    //
    // Owner live-run finding: some windows (every RptBase report,
    // BarWin, BcdDesWin, JrnWin, ...) shipped with no Close button
    // and no basic bottom bar. Microsoft dialog/window guidance:
    // every window carries a visible, reachable close affordance in
    // its bottom command area, Esc cancels modal windows, and the
    // caption X is never the only way out. Centrally: if no button
    // already closes/cancels the window, one localized Close button
    // joins the bottom-most action panel; a window with no action
    // panel gets a bottom command bar wrapped under its content.
    // ================================================================

    /// <summary>True for an action key whose verb closes the window
    /// (Common.Close, Common.Cancel, ...). Pure seam for tests.</summary>
    internal static bool IsCloseActionKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return false;
        var dot = key.LastIndexOf('.');
        var segment = dot >= 0 ? key[(dot + 1)..] : key;
        return segment is "Close" or "Cancel";
    }

    // Microsoft form guidance: a window opens with keyboard focus on
    // its first input, not nowhere (Tab then starts mid-form). Only
    // when nothing claimed focus yet, so windows that focus a field
    // or grid themselves in their own Loaded handler still win --
    // theirs runs after this base handler.
    private void FocusFirstFieldIfUnfocused()
    {
        try
        {
            if (Keyboard.FocusedElement is FrameworkElement focused
                && focused != this && IsDescendantOf(focused, this))
                return;
            if (Content is not DependencyObject content)
                return;
            UIElement? first = null;
            var pending = new Stack<DependencyObject>();
            pending.Push(content);
            while (pending.Count > 0 && first == null)
            {
                var current = pending.Pop();
                if (current is TextBoxBase or ComboBox or DatePicker
                        or DataGrid or PasswordBox
                    && current is UIElement input
                    && input.Focusable && input.IsEnabled && input.IsVisible)
                    first = input;
                else
                {
                    var children = LogicalTreeHelper.GetChildren(current)
                        .OfType<DependencyObject>().ToList();
                    for (var i = children.Count - 1; i >= 0; i--)
                        pending.Push(children[i]);
                }
            }
            first?.Focus();
            if (first is TextBox box)
                box.SelectAll();
        }
        catch (Exception exFocus)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed,
                exFocus, "BaseWin.FocusFirstFieldIfUnfocused");
        }
    }

    // ================================================================
    // BUTTON CONTRACT (Man 2026-12-25, docs/BUTTON_MINIMUM_STUDY.md)
    //
    // The contract buttons stay visible and every secondary
    // action moves to the bar's right-click menu. No More
    // button exists. No function is lost — entries invoke the original
    // buttons, so handlers, permissions (enabled state), and
    // visibility rules behave exactly as before. Field and grid
    // affordances (record-navigation arrows, the column chooser,
    // search icons) are not action buttons and never count.
    // ================================================================

    // Contract buttons stay visible; secondary actions overflow
    // to right-click. There is never a visible More button.

    private readonly List<(Button More, List<(Button Source, MenuItem Item)> Entries)> _overflowMenus = new();

    private void ApplyButtonMinimum()
    {
        try
        {
            if (ButtonMinimumExempt)
                return;
            var panels = new List<Panel>();
            CollectPanels(this, panels);
            foreach (var panel in panels)
                MinimizePanel(panel);
        }
        catch (Exception exMin)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exMin, "BaseWin.ApplyButtonMinimum");
        }
    }


    // ================================================================
    // BOTTOM CLOSE-BAR GUARANTEE (owner defect 2026-12-16: warehouse
    // menu windows "almost all do not work, no close/basic buttons,
    // chaos"). Button-minimum only capped bars that already existed;
    // a window that shipped without a Close/Cancel button (every
    // RptBase report, item directory, barcode create/design, ...)
    // stayed without one. Centrally: if no visible Close/Cancel/OK
    // action exists anywhere in the window, wrap the content and add
    // a bottom command bar carrying Close (Esc = IsCancel). Windows
    // that already have one keep theirs untouched, except Esc is
    // wired to it when nothing else claims IsCancel. Exempt:
    // surfaces whose buttons ARE the interface
    // (ButtonMinimumExempt, e.g. POS touch screen).
    // ================================================================

    // ================================================================
    // MAIN BUTTONS GUARANTEE (Man 2026-12-25)
    //
    // Entry windows and cards carry New / Edit / Delete / Cancel /
    // Close, Save replacing Edit in the new/edit flow; invoices
    // and vouchers add Preview/Print; reports only Preview/Print/
    // Close; tools keep their real actions. A verb the
    // window already provides under a synonym (Add, Post, Open,
    // Remove) gets a main button invoking that very action, so no
    // function is duplicated or lost; a verb with no underlying
    // action gets a real central fallback where one exists (Edit
    // focuses/begins editing, Preview opens a visual preview,
    // Delete removes the selected editable grid row after
    // confirmation, New adds a grid row) and is disabled with an
    // explanatory tooltip where none exists (Save/New on a window
    // with nothing to save or create) -- never a dead-looking
    // enabled button. Secondary actions overflow to right-click.
    // ================================================================

    private readonly List<(Button Button, string Key)> _centralMainButtons = new();
    private bool _ensuringMainButtons;

    private static object MainButtonContent(string key)
    {
        if (key != "Common.Refresh")
            return T(key);
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(new TextBlock
        {
            Text = "\uE72C",
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        panel.Children.Add(new TextBlock
        {
            Text = T(key),
            VerticalAlignment = VerticalAlignment.Center
        });
        return panel;
    }

    private Button CreateMainButton(string verb, Button? synonym)
    {
        var key = "Common." + verb;
        var button = new Button
        {
            Content = MainButtonContent(key),
            Tag = key,
            MinHeight = VisuId.ControlHeight,
            Margin = new Thickness(8, 0, 0, 0),
        };
        button.SetResourceReference(StyleProperty,
            verb == "Delete" ? "VisuDangerButtonStyle" : "VisuButtonStyle");
        AutomationProperties.SetName(button, T(key));
        if (synonym != null)
        {
            var target = synonym;
            // Owner defect 2026-12-23: Save did not work in most
            // Warehouse windows — the central twin stayed enabled
            // while its real Save target was disabled (RaiseEvent
            // on a disabled button is a no-op), or vice versa.
            // Mirror the target state live.
            button.IsEnabled = target.IsEnabled;
            target.IsEnabledChanged += (_, _) => button.IsEnabled = target.IsEnabled;
            button.Click += (_, _) => InvokeOverflowAction(target);
        }
        else
        {
            switch (verb)
            {
                case "Close":
                    button.IsCancel = true;
                    button.Click += (_, _) => Close();
                    break;
                case "Preview":
                    button.Click += (_, _) => ShowWindowPreview();
                    break;
                case "Print":
                    button.Click += (sender, _) =>
                        ShowPrintOrDesignDialog((Button)sender,
                            OpenPrintPreview);
                    break;
                case "Edit":
                    button.Click += (_, _) => BeginCentralEdit();
                    break;
                case "Delete":
                    button.Click += (_, _) => DeleteSelectedGridRow();
                    break;
                case "Cancel":
                    button.Click += (_, _) => CancelCentralEdit();
                    break;
                case "New" when FindAddableGrid() != null:
                    button.Click += (_, _) => AddGridRow();
                    break;
                case "Refresh":
                    // No Refresh action of its own: never borrow the
                    // Search button (searching is not re-querying);
                    // a disabled button with the reason, like Save.
                    button.IsEnabled = false;
                    button.ToolTip = T("Common.OperationUnavailable");
                    break;
                default:
                    button.IsEnabled = false;
                    button.ToolTip = T("Common.OperationUnavailable");
                    break;
            }
        }
        _centralMainButtons.Add((button, key));
        return button;
    }

    private List<DataGrid> AllGrids()
    {
        var grids = new List<DataGrid>();
        CollectGrids(this, grids, new HashSet<DataGrid>(), visual: true);
        CollectGrids(this, grids, new HashSet<DataGrid>(), visual: false);
        return grids;
    }

    private DataGrid? FindAddableGrid()
        => AllGrids().FirstOrDefault(g => g.CanUserAddRows && !g.IsReadOnly
            && EditableView(g)?.CanAddNew == true);

    private static System.ComponentModel.IEditableCollectionView? EditableView(DataGrid grid)
        => grid.ItemsSource == null
            ? null
            : CollectionViewSource.GetDefaultView(grid.ItemsSource)
                as System.ComponentModel.IEditableCollectionView;

    private void AddGridRow()
    {
        try
        {
            var grid = FindAddableGrid();
            if (grid == null)
            {
                ShowInfo("Common.OperationUnavailable");
                return;
            }
            var view = EditableView(grid)!;
            var item = view.AddNew();
            view.CommitNew();
            grid.SelectedItem = item;
            grid.ScrollIntoView(item);
            grid.Focus();
            if (grid.Columns.Count > 0)
                grid.CurrentCell = new DataGridCellInfo(item, grid.Columns[0]);
            grid.BeginEdit();
        }
        catch (Exception exNew)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exNew, "BaseWin.AddGridRow");
            ShowInfo("Common.OperationUnavailable");
        }
    }

    private void BeginCentralEdit()
    {
        try
        {
            var grid = AllGrids().FirstOrDefault(g => g.SelectedItem != null)
                       ?? AllGrids().FirstOrDefault();
            if (grid?.SelectedItem != null && !grid.IsReadOnly)
            {
                grid.Focus();
                if (grid.CurrentCell.Item == null && grid.Columns.Count > 0)
                    grid.CurrentCell = new DataGridCellInfo(grid.SelectedItem, grid.Columns[0]);
                grid.BeginEdit();
                return;
            }
            FocusFirstInput();
        }
        catch (Exception exEdit)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exEdit, "BaseWin.BeginCentralEdit");
        }
    }

    private void FocusFirstInput()
    {
        if (Content is not DependencyObject content)
            return;
        var pending = new Stack<DependencyObject>();
        pending.Push(content);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (current is TextBoxBase or ComboBox or DatePicker or PasswordBox
                && current is UIElement input
                && input.Focusable && input.IsEnabled && input.IsVisible)
            {
                input.Focus();
                if (input is TextBox box)
                    box.SelectAll();
                return;
            }
            var children = LogicalTreeHelper.GetChildren(current)
                .OfType<DependencyObject>().ToList();
            for (var i = children.Count - 1; i >= 0; i--)
                pending.Push(children[i]);
        }
    }

    private void DeleteSelectedGridRow()
    {
        try
        {
            var grid = AllGrids().FirstOrDefault(g => g.SelectedItem != null);
            if (grid?.SelectedItem == null)
            {
                ShowInfo("Common.SelectRecord");
                return;
            }
            if (grid.IsReadOnly || !grid.CanUserDeleteRows)
            {
                ShowInfo("Common.OperationUnavailable");
                return;
            }
            if (!DlgSvc.ConfirmDestructive(this, T("Common.ConfirmDelete"), T("Common.Confirm")))
                return;
            var item = grid.SelectedItem;
            if (grid.ItemsSource is IList list)
                list.Remove(item);
            else
                grid.Items.Remove(item);
        }
        catch (Exception exDelete)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exDelete, "BaseWin.DeleteSelectedGridRow");
            ShowInfo("Common.OperationUnavailable");
        }
    }

    /// <summary>Central Cancel fallback for an entry window
    /// with no Cancel action of its own: abandon the grid edit
    /// in progress, clear the dirty flag and return focus to
    /// the first field. It never closes the window — Close is
    /// its own button in the five.</summary>
    private void CancelCentralEdit()
    {
        try
        {
            foreach (var grid in AllGrids().Where(g => !g.IsReadOnly))
            {
                grid.CancelEdit(DataGridEditingUnit.Cell);
                grid.CancelEdit(DataGridEditingUnit.Row);
            }
            WarnDirty = false;
            RestoreEditButton();
            FocusFirstInput();
        }
        catch (Exception exCancel)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed,
                exCancel, "BaseWin.CancelCentralEdit");
        }
    }

    // Save-in-edit-flow (Man 2026-12-25): the window's own
    // Save/Post button is hidden and the Edit button carries
    // its label and action while a new/edit flow is active, so
    // the row stays at five (seven printable) buttons. The
    // original handlers, permissions and enabled state are the
    // window's own — only the visible carrier changes.
    private Button? _editCarrierButton;
    private Button? _hiddenSaveButton;
    private object? _editCarrierContent;
    private bool _editCarrierShowsSave;

    private void WireSaveIntoEditFlow(List<Button> buttons)
    {
        var save = buttons.FirstOrDefault(b =>
            MainVerbForSegment(PrimarySegment(b)) == "Save" &&
            b.Visibility == Visibility.Visible);
        var edit = buttons.FirstOrDefault(b =>
            MainVerbForSegment(PrimarySegment(b)) == "Edit" &&
            b.Visibility == Visibility.Visible);
        if (save == null || edit == null || ReferenceEquals(save, edit))
            return;
        if (_hiddenSaveButton != null)
            return;
        _hiddenSaveButton = save;
        _editCarrierButton = edit;
        _editCarrierContent = edit.Content;
        save.Visibility = Visibility.Collapsed;
        save.IsEnabledChanged += (_, _) => SyncEditCarrier();
        edit.AddHandler(PreviewMouseLeftButtonDownEvent,
            new MouseButtonEventHandler((_, e) =>
            {
                if (!_editCarrierShowsSave || !edit.IsEnabled)
                    return;
                e.Handled = true;
                InvokeOverflowAction(save);
                Dispatcher.BeginInvoke(new Action(SyncEditCarrier),
                    System.Windows.Threading.DispatcherPriority.Background);
            }), true);
        edit.PreviewKeyDown += (_, e) =>
        {
            if (!_editCarrierShowsSave || !edit.IsEnabled ||
                e.Key is not (Key.Enter or Key.Space))
                return;
            e.Handled = true;
            InvokeOverflowAction(save);
            Dispatcher.BeginInvoke(new Action(SyncEditCarrier),
                System.Windows.Threading.DispatcherPriority.Background);
        };
        // New/Edit start the flow; Cancel ends it. Their own
        // handlers run first (Click), then the carrier syncs
        // from the Save button's enabled state.
        foreach (var starter in buttons.Where(b =>
                     MainVerbForSegment(PrimarySegment(b)) is
                         "New" or "Edit" or "Cancel"))
            starter.Click += (_, _) => Dispatcher.BeginInvoke(
                new Action(SyncEditCarrier),
                System.Windows.Threading.DispatcherPriority.Background);
        SyncEditCarrier();
    }

    private void SyncEditCarrier()
    {
        if (_editCarrierButton == null || _hiddenSaveButton == null)
            return;
        var showSave = _hiddenSaveButton.IsEnabled;
        _editCarrierShowsSave = showSave;
        if (showSave)
        {
            _editCarrierButton.Content = _hiddenSaveButton.Content;
            AutomationProperties.SetName(_editCarrierButton,
                ButtonLabelText(_hiddenSaveButton) ?? T("Common.Save"));
            _editCarrierButton.IsEnabled = true;
        }
        else
        {
            RestoreEditButton();
        }
        ApplyButtonSizing();
        ApplyShortcutToolTips();
    }

    private void RestoreEditButton()
    {
        if (_editCarrierButton == null)
            return;
        _editCarrierShowsSave = false;
        _editCarrierButton.Content = _editCarrierContent;
        AutomationProperties.SetName(_editCarrierButton,
            ButtonLabelText(_editCarrierButton) ?? T("Common.Edit"));
    }

    /// <summary>Visual print preview of the window itself: the
    /// current content rendered into a paged preview window with
    /// Print and Close, for windows without their own preview.</summary>
    /// <summary>Prints the window content through the print
    /// dialog, applying this window type's designed page setup
    /// (default design) when one is stored.</summary>
    private readonly HashSet<Button> _printDialogHooked = new();
    private readonly HashSet<Button> _convertedMoreButtons = new();

    /// <summary>Owner 2026-12-23: pressing Print opens a small
    /// window asking the user whether to print, with three buttons
    /// Print / Design / Close. Print opens the
    /// preview window to prepare printing (paper, design choice,
    /// copies, then print from there), Design opens the report designer for THIS window type, Close cancels.</summary>
    protected void ShowPrintOrDesignDialog(Button anchor, Action printAction)
    {
        try
        {
            var question = new TextBlock
            {
                Text = T("Common.PrintQuestion"),
                Margin = new Thickness(12, 12, 12, 8),
                TextWrapping = TextWrapping.Wrap
            };
            var bar = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(12, 0, 12, 12)
            };
            FlowAlign.End(bar);
            var root = new StackPanel();
            root.Children.Add(question);
            root.Children.Add(bar);
            var dialog = new Window
            {
                Title = T("Common.Print"),
                Owner = this,
                FlowDirection = FlowDirection,
                SizeToContent = SizeToContent.WidthAndHeight,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ShowInTaskbar = false,
                Content = root
            };
            dialog.SetResourceReference(BackgroundProperty, "SurfaceBrush");
            foreach (var verb in PrintDialogButtons)
            {
                var captured = verb;
                var button = new Button
                {
                    Content = T("Common." + captured),
                    Tag = "Common." + captured,
                    MinHeight = VisuId.ControlHeight,
                    Margin = new Thickness(8, 0, 0, 0),
                    Padding = new Thickness(14, 1, 14, 1),
                    IsCancel = captured == "Close",
                    IsDefault = captured == "Print"
                };
                button.SetResourceReference(StyleProperty, "VisuButtonStyle");
                AutomationProperties.SetName(button, T("Common." + captured));
                button.Click += (_, _) =>
                {
                    dialog.Close();
                    if (captured == "Print")
                        printAction();
                    else if (captured == "Design")
                        OpenPrintDesigner();
                };
                bar.Children.Add(button);
            }
            dialog.ShowDialog();
        }
        catch (Exception exDialog)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed,
                exDialog, "BaseWin.ShowPrintOrDesignDialog");
            ShowInfo("Common.OperationUnavailable");
        }
    }

    /// <summary>Owner 2026-12-23: every window's own Print button
    /// (reports, invoices, settlement, ...) opens the same small
    /// Print/Design/Close window first; choosing Print opens the
    /// preview window to prepare printing. A window's own More button becomes Print; its
    /// former menu stays reachable by right-click so no secondary
    /// action is lost. Cards and the designer are untouched.</summary>
    /// <summary>Print choice in the small dialog (owner
    /// 2026-12-23): open the preview window to prepare printing --
    /// the window's own Preview when it has one (reports/invoices
    /// build their real document there), otherwise the central
    /// Office-like preview with paper/design/copies.</summary>
    private void OpenPrintPreview()
    {
        var buttons = new List<Button>();
        CollectButtons(this, buttons);
        var preview = buttons.FirstOrDefault(b =>
            b.Visibility == Visibility.Visible && b.IsEnabled
            && PrimarySegment(b) == "Preview");
        if (preview != null)
            InvokeOverflowAction(preview);
        else
            ShowWindowPreview();
    }

    private void HookPrintAndMoreButtons(List<Button> buttons)
    {
        // Print/Design dialog only where Print belongs:
        // reports, printable entry documents, and tools that
        // carry their own Print. Entry windows and cards never
        // grow a Print button from a former More button.
        if (CloseOnlyActionBar || !HasPrintDesign ||
            _resolvedButtonKind is WindowButtonKind.Card or
                WindowButtonKind.Entry)
            return;
        foreach (var button in buttons.Where(b =>
                     b.Visibility == Visibility.Visible
                     && PrimarySegment(b) is "Print" or "More"))
        {
            if (!_printDialogHooked.Add(button))
                continue;
            var captured = button;
            if (PrimarySegment(button) == "More")
            {
                _convertedMoreButtons.Add(button);
                button.Content = T("Common.Print");
                button.Tag = "Common.Print";
                AutomationProperties.SetName(button, T("Common.Print"));
                _centralMainButtons.Add((button, "Common.Print"));
                // Right-click keeps the former More menu.
                button.ContextMenuOpening += (_, e) =>
                {
                    e.Handled = true;
                    InvokeOverflowAction(captured);
                };
            }
            button.AddHandler(PreviewMouseLeftButtonDownEvent,
                new MouseButtonEventHandler((_, e) =>
                {
                    if (!captured.IsEnabled)
                        return;
                    e.Handled = true;
                    ShowPrintOrDesignDialog(captured, OpenPrintPreview);
                }), true);
            button.PreviewKeyDown += (_, e) =>
            {
                if (!captured.IsEnabled
                    || e.Key is not (Key.Enter or Key.Space))
                    return;
                e.Handled = true;
                ShowPrintOrDesignDialog(captured, OpenPrintPreview);
            };
        }
    }

    /// <summary>Print-button dropdown (owner 2026-12-18): lists
    /// the designs made for THIS window type by name — shipped
    /// ready design, user folder designs and saved company
    /// designs, default first — and prints with the chosen one.
    /// Another window type's designs are never listed.</summary>
    protected void ShowPrintDesignMenu(
        Button anchor, PrnTgt target, Action<PageSetup?> printWith)
    {
        DesignFolderSvc.EnsureSeeded();
        var menu = new ContextMenu { FlowDirection = FlowDirection };
        var header = new MenuItem
        {
            Header = T("PrintDesigner.ChooseDesign"),
            IsEnabled = false
        };
        menu.Items.Add(header);
        var defaultItem = new MenuItem { Header = T("PrintDesigner.DefaultDesign") };
        defaultItem.Click += (_, _) => printWith(null);
        menu.Items.Add(defaultItem);
        foreach (var saved in PrintSetSvc.ListTargetDesigns(target.Key))
        {
            var captured = saved;
            var item = new MenuItem
            {
                Header = captured.IsDefault
                    ? captured.Name + " (" + T("PrintDesigner.DefaultDesign") + ")"
                    : captured.Name
            };
            item.Click += (_, _) => printWith(captured.Setup);
            menu.Items.Add(item);
        }
        foreach (var file in DesignFolderSvc.ListDesigns(target))
        {
            var captured = file;
            var item = new MenuItem { Header = captured.Name };
            item.Click += (_, _) =>
                printWith(DesignFolderSvc.LoadSetupForPrint(target, captured.Path));
            menu.Items.Add(item);
        }
        menu.PlacementTarget = anchor;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void PrintWindowContent(PageSetup? chosenDesign = null)
    {
        try
        {
            if (Content is not FrameworkElement content)
                return;
            var dialog = new PrintDialog();
            PrintSetSvc.ApplyDefaultPrinter(dialog);
            if (chosenDesign is not null)
                PrintSetSvc.ApplyPageSetup(dialog, chosenDesign);
            else
                PrintSetSvc.ApplyTargetPageSetup(dialog, PrintDesignTarget.Key);
            if (dialog.ShowDialog() == true)
                ShouTech.App.Services.PrintSetSvc.PrintElement(dialog, content, Title);
        }
        catch (Exception exPrint)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exPrint, "BaseWin.PrintWindowContent");
            ShowInfo("Common.OperationUnavailable");
        }
    }

    /// <summary>Opens the unified designer bound to THIS window's
    /// type/dataset, preselecting its target (own extension).</summary>
    protected void OpenPrintDesigner()
    {
        var designer = new PrnDesWin(PrintDesignTarget) { Owner = this };
        ShouTech.App.Services.WindowActivator.ShowModeless(designer, this);
    }

    /// <summary>Owner 2026-12-18: Preview (زر معاينة) in every
    /// window containing a table / printable content opens an
    /// Office-like print-preview: page as it will print, page
    /// setup (paper, orientation, margins), zoom, page
    /// navigation, design selection, copies, printer via the
    /// standard print dialog, then Print. Central in BaseWin so
    /// invoices, vouchers, reports and every printable window
    /// share it; windows with their own Preview keep theirs.</summary>
    private void ShowWindowPreview()
    {
        try
        {
            if (Content is not FrameworkElement content)
                return;
            var setup = PrintSetSvc.LoadTargetPageSetup(PrintDesignTarget.Key)
                ?? PageSetup.Default();
            var viewer = new DocumentViewer();
            var paperBox = new ComboBox { MinWidth = 90, Margin = new Thickness(4, 0, 0, 0) };
            foreach (var paper in new[]
                     {
                         PageSetup.PaperA4, PageSetup.PaperA5, PageSetup.PaperA3,
                         PageSetup.PaperLetter, PageSetup.PaperLegal,
                         PageSetup.PaperThermal80, PageSetup.PaperThermal58
                     })
                paperBox.Items.Add(paper);
            paperBox.SelectedItem = paperBox.Items.Contains(setup.PaperKey)
                ? setup.PaperKey : PageSetup.PaperA4;
            var landscapeBox = new CheckBox
            {
                Content = T("PrintPreview.Landscape"),
                IsChecked = setup.Landscape,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            var marginBox = new TextBox
            {
                Text = setup.MarginTopMm.ToString("0", CultureInfo.InvariantCulture),
                Width = 44, Margin = new Thickness(4, 0, 0, 0),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            var copiesBox = new TextBox
            {
                Text = Math.Max(1, setup.Copies).ToString(CultureInfo.InvariantCulture),
                Width = 40, Margin = new Thickness(4, 0, 0, 0),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            var designBox = new ComboBox { MinWidth = 130, Margin = new Thickness(4, 0, 0, 0) };
            designBox.Items.Add(T("PrintDesigner.DefaultDesign"));
            DesignFolderSvc.EnsureSeeded();
            foreach (var saved in PrintSetSvc.ListTargetDesigns(PrintDesignTarget.Key))
                designBox.Items.Add(saved.Name);
            foreach (var file in DesignFolderSvc.ListDesigns(PrintDesignTarget))
                designBox.Items.Add(file.Name);
            designBox.SelectedIndex = 0;

            FixedDocument BuildDocument()
            {
                var landscape = landscapeBox.IsChecked == true;
                var widthMm = landscape ? setup.HeightMm : setup.WidthMm;
                var heightMm = landscape ? setup.WidthMm : setup.HeightMm;
                var marginMm = double.TryParse(marginBox.Text,
                    NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed)
                    ? Math.Clamp(parsed, 0, 50) : 10;
                const double dipPerMm = 96.0 / 25.4;
                var page = new FixedPage
                {
                    Width = widthMm * dipPerMm,
                    Height = heightMm * dipPerMm,
                    Background = Brushes.White
                };
                var snapshot = new System.Windows.Shapes.Rectangle
                {
                    Width = Math.Max(10, (widthMm - 2 * marginMm) * dipPerMm),
                    Height = Math.Max(10, (heightMm - 2 * marginMm) * dipPerMm),
                    Fill = new VisualBrush(content) { Stretch = Stretch.Uniform }
                };
                FixedPage.SetLeft(snapshot, marginMm * dipPerMm);
                FixedPage.SetTop(snapshot, marginMm * dipPerMm);
                page.Children.Add(snapshot);
                // Page numbering on every printed page (owner
                // 2026-12-18), Western digits, preview shows it.
                var footer = new TextBlock
                {
                    Text = "1 / 1",
                    FontSize = 10,
                    Foreground = Brushes.Gray
                };
                FixedPage.SetLeft(footer, (widthMm / 2 - 10) * dipPerMm);
                FixedPage.SetTop(footer, (heightMm - Math.Max(4, marginMm / 2)) * dipPerMm);
                page.Children.Add(footer);
                var document = new FixedDocument();
                document.Pages.Add(new PageContent { Child = page });
                return document;
            }
            void Refresh() => viewer.Document = BuildDocument();
            paperBox.SelectionChanged += (_, _) =>
            {
                if (paperBox.SelectedItem is string paper)
                {
                    var fresh = PageSetup.ForPaper(paper);
                    setup.PaperKey = fresh.PaperKey;
                    setup.WidthMm = fresh.WidthMm;
                    setup.HeightMm = fresh.HeightMm;
                    Refresh();
                }
            };
            landscapeBox.Click += (_, _) => Refresh();
            marginBox.LostFocus += (_, _) => Refresh();
            designBox.SelectionChanged += (_, _) =>
            {
                var name = designBox.SelectedItem as string;
                var saved = PrintSetSvc.ListTargetDesigns(PrintDesignTarget.Key)
                    .FirstOrDefault(d => d.Name == name);
                var file = DesignFolderSvc.ListDesigns(PrintDesignTarget)
                    .FirstOrDefault(f => f.Name == name);
                var chosen = saved?.Setup
                    ?? (file == null ? null
                        : DesignFolderSvc.LoadSetupForPrint(PrintDesignTarget, file.Path));
                if (chosen != null)
                {
                    setup = chosen;
                    landscapeBox.IsChecked = setup.Landscape;
                    marginBox.Text = setup.MarginTopMm.ToString("0", CultureInfo.InvariantCulture);
                    copiesBox.Text = Math.Max(1, setup.Copies)
                        .ToString(CultureInfo.InvariantCulture);
                    if (paperBox.Items.Contains(setup.PaperKey))
                        paperBox.SelectedItem = setup.PaperKey;
                }
                Refresh();
            };

            Button ToolButton(string text, Action click)
            {
                var button = new Button
                {
                    Content = text,
                    MinWidth = 36,
                    Margin = new Thickness(4, 0, 0, 0),
                    Padding = new Thickness(8, 2, 8, 2)
                };
                button.SetResourceReference(StyleProperty, "VisuButtonStyle");
                button.Click += (_, _) => click();
                return button;
            }
            TextBlock Label(string key) => new()
            {
                Text = T(key),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            var print = ToolButton(T("Common.Print"), () =>
            {
                setup.Landscape = landscapeBox.IsChecked == true;
                if (double.TryParse(marginBox.Text, NumberStyles.Number,
                        CultureInfo.InvariantCulture, out var margin))
                    setup.MarginTopMm = setup.MarginBottomMm =
                        setup.MarginLeftMm = setup.MarginRightMm =
                            Math.Clamp(margin, 0, 50);
                setup.Copies = int.TryParse(copiesBox.Text, out var copies)
                    ? Math.Clamp(copies, 1, 99) : 1;
                var dialog = new PrintDialog();
                PrintSetSvc.ApplyDefaultPrinter(dialog);
                PrintSetSvc.ApplyPageSetup(dialog, setup);
                if (dialog.ShowDialog() == true)
                {
                    // Ticket carries Copies unless separate jobs;
                    // looping Copies on top would square the count.
                    var jobs = setup.SeparateJobPerCopy ? setup.Copies : 1;
                    for (var i = 0; i < jobs; i++)
                        dialog.PrintDocument(BuildDocument().DocumentPaginator, Title);
                }
            });
            print.Tag = "Common.Print";
            var bar = new WrapPanel { Margin = new Thickness(4) };
            bar.Children.Add(Label("PrintPreview.Paper"));
            bar.Children.Add(paperBox);
            bar.Children.Add(landscapeBox);
            bar.Children.Add(Label("PrintPreview.MarginMm"));
            bar.Children.Add(marginBox);
            bar.Children.Add(Label("PrintDesigner.ChooseDesign"));
            bar.Children.Add(designBox);
            bar.Children.Add(Label("PrintPreview.Copies"));
            bar.Children.Add(copiesBox);
            bar.Children.Add(ToolButton("-", () => viewer.Zoom = Math.Max(10, viewer.Zoom - 10)));
            bar.Children.Add(ToolButton("+", () => viewer.Zoom = Math.Min(400, viewer.Zoom + 10)));
            bar.Children.Add(ToolButton("<", () =>
            {
                if (viewer.MasterPageNumber > 1)
                    viewer.GoToPage(viewer.MasterPageNumber - 1);
            }));
            bar.Children.Add(ToolButton(">", () =>
            {
                if (viewer.MasterPageNumber < viewer.PageCount)
                    viewer.GoToPage(viewer.MasterPageNumber + 1);
            }));
            bar.Children.Add(print);
            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Grid.SetRow(bar, 0);
            Grid.SetRow(viewer, 1);
            root.Children.Add(bar);
            root.Children.Add(viewer);
            Refresh();
            var preview = new Window
            {
                Title = Title + " - " + T("Common.Preview"),
                Owner = this,
                Width = Math.Min(1100, Math.Max(700, ActualWidth + 40)),
                Height = Math.Min(900, Math.Max(600, ActualHeight + 80)),
                FlowDirection = FlowDirection,
                Content = root
            };
            var close = ToolButton(T("Common.Close"), () => preview.Close());
            close.IsCancel = true;
            bar.Children.Add(close);
            preview.ShowDialog();
        }
        catch (Exception exPreview)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exPreview, "BaseWin.ShowWindowPreview");
            ShowInfo("Common.OperationUnavailable");
        }
    }

    private Panel? FindActionPanel()
    {
        var panels = new List<Panel>();
        CollectPanels(this, panels);
        Panel? best = null;
        var bestScore = 0;
        foreach (var panel in panels)
        {
            var actions = panel.Children.OfType<Button>().Where(IsActionButton).ToList();
            if (actions.Count == 0)
                continue;
            var score = actions.Count
                + (actions.Any(b => MainVerbForSegment(PrimarySegment(b))
                    is "Close" or "Cancel" or "Save") ? 10 : 0);
            if (score >= bestScore)
            {
                bestScore = score;
                best = panel;
            }
        }
        return bestScore >= 2 ? best : null;
    }

    /// <summary>State feedback (owner 2026-12-18): Edit/Save
    /// must visibly change color with mode. Save enabled (unsaved
    /// editing) = accent; Edit while Save is enabled (editing
    /// active) = accent even though Edit itself is disabled;
    /// Delete enabled = danger; disabled = neutral muted.
    /// Colors come only from the central theme styles.</summary>
    private readonly HashSet<Button> _stateHookedButtons = new();
    private void ApplyMainButtonStates(IEnumerable<Button> buttons)
    {
        if (ButtonMinimumExempt)
            return;
        // Man 2026-12-23/25: only Delete is a different
        // near-red color; every other button — Save and Edit
        // included — is the one central button color. State is
        // carried by the Edit->Save label swap and by enabled
        // state, never by a second button color.
        foreach (var button in buttons)
        {
            var verb = MainVerbForSegment(PrimarySegment(button));
            if (verb is null) continue;
            if (_stateHookedButtons.Add(button))
                button.IsEnabledChanged += (_, _) =>
                    ApplyMainButtonStates(CollectMainButtons());
            button.SetResourceReference(StyleProperty,
                verb == "Delete"
                    ? "VisuDangerButtonStyle"
                    : "VisuButtonStyle");
        }
    }

    private List<Button> CollectMainButtons()
    {
        var buttons = new List<Button>();
        CollectButtons(this, buttons);
        return buttons;
    }

    /// <summary>Owner 2026-12-18: button size fits the text inside,
    /// not bigger, not smaller, and buttons in a row are as equal as
    /// possible — equal MinWidth from the AVERAGE label length in
    /// the row (not the longest), plus central padding (14+14). A
    /// longer label still displays fully: Width stays auto so only
    /// that button grows, text is never clipped, in every language.
    /// Icon/nav/glyph and fixed small buttons are excluded (their
    /// declared geometry is the design); Design/More/Close and the
    /// icon+word Refresh are included. Runs after the overflow pass
    /// and again on every language change.</summary>
    private void ApplyButtonSizing()
    {
        if (ButtonMinimumExempt)
            return;
        try
        {
            var buttons = new List<Button>();
            CollectButtons(this, buttons);
            foreach (var row in buttons
                         .Where(b => b.Visibility == Visibility.Visible
                                     && b.Parent != null
                                     && IsSizableButton(b))
                         .GroupBy(b => b.Parent))
            {
                var widths = row.Select(b =>
                {
                    var text = ButtonLabelText(b) ?? string.Empty;
                    var formatted = new FormattedText(text,
                        CultureInfo.CurrentUICulture, FlowDirection,
                        new Typeface(b.FontFamily, b.FontStyle,
                            b.FontWeight, b.FontStretch),
                        b.FontSize, Brushes.Black, 1.0);
                    return formatted.Width;
                }).ToList();
                if (widths.Count == 0)
                    continue;
                var average = widths.Average();
                foreach (var actionButton in row)
                    actionButton.MinWidth = average + 28;
            }
        }
        catch (Exception exSize)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exSize, "BaseWin.ApplyButtonSizing");
        }
    }

    private static bool IsSizableButton(Button button)
    {
        if (string.Equals(button.Tag as string, "FixedSizeButton", StringComparison.Ordinal))
            return false;
        // Fixed small geometry (nav arrows 22, icon squares 32,
        // lookup buttons): declared size is the design.
        if (double.IsFinite(button.Width) && button.Width <= 48)
            return false;
        var key = ActionKey(button);
        if (key != null && key.StartsWith("RecordNavigation.", StringComparison.Ordinal))
            return false;
        return IsSizableButtonText(ButtonLabelText(button), PrimarySegment(button));
    }

    /// <summary>Pure seam: a label worth sizing to — real words, not
    /// a glyph/icon caption and not a record-navigation verb.</summary>
    internal static bool IsSizableButtonText(string? text, string? segment)
    {
        if (segment is "First" or "Last" or "Prev" or "Previous" or "Next")
            return false;
        var label = text?.Trim();
        if (string.IsNullOrEmpty(label))
            return false;
        // Glyph captions (+, -, <, >, MDL2 private-use, chevrons)
        // carry no letters/digits worth averaging into a row.
        return label.Any(char.IsLetterOrDigit)
               && !label.All(c => c is >= '\uE000' and <= '\uF8FF');
    }

    /// <summary>Visible label of a button: plain string, AccessText,
    /// TextBlock, or the word inside an icon+word stack (Refresh);
    /// glyph runs are dropped. Null for icon-only content.</summary>
    private static string? ButtonLabelText(Button button)
    {
        var parts = new List<string>();
        void Walk(object? content)
        {
            switch (content)
            {
                case string text:
                    parts.Add(text);
                    break;
                case AccessText access:
                    parts.Add(access.Text);
                    break;
                case TextBlock block:
                    if (!IsSymbolFont(block.FontFamily))
                        parts.Add(block.Text);
                    break;
                case Panel panel:
                    foreach (var child in panel.Children)
                        Walk(child);
                    break;
            }
        }
        Walk(button.Content);
        var label = string.Join(" ", parts.Where(p => !string.IsNullOrWhiteSpace(p))).Trim();
        return label.Length == 0 ? null : label;
    }

    private WindowButtonKind _resolvedButtonKind = WindowButtonKind.Auto;

    private void EnsureMainButtons()
    {
        if (_ensuringMainButtons || ButtonMinimumExempt || CloseOnlyActionBar)
            return;
        try
        {
            _ensuringMainButtons = true;
            var buttons = new List<Button>();
            CollectButtons(this, buttons);
            _resolvedButtonKind = ResolveButtonKind(buttons);
            var kind = _resolvedButtonKind;
            var verbs = ContractVerbs(kind);

            if (kind == WindowButtonKind.Card)
                foreach (var cardButton in buttons.Where(b =>
                             IsCardHiddenSegment(PrimarySegment(b))))
                    cardButton.Visibility = Visibility.Collapsed;

            // Tool/dialog windows keep their real actions. No
            // fake New/Edit/Delete row is injected into About,
            // Options, designers or OK/Cancel dialogs; Close is
            // guaranteed by EnsureBottomCloseBar and secondary
            // actions overflow to right-click in MinimizePanel.
            if (kind == WindowButtonKind.Tool)
            {
                HookPrintAndMoreButtons(buttons);
                return;
            }

            var missing = new List<Button>();
            foreach (var verb in verbs)
            {
                if (buttons.Any(b => PrimarySegment(b) == verb &&
                                     b.Visibility == Visibility.Visible))
                    continue;
                var synonym = buttons.FirstOrDefault(b =>
                    MainVerbForSegment(PrimarySegment(b)) == verb &&
                    PrimarySegment(b) != verb &&
                    b.Visibility == Visibility.Visible);
                // EditItem/DeleteToBin already ARE the verb under
                // a longer name: reuse that button instead of
                // adding a twin beside it.
                if (synonym != null &&
                    (PrimarySegment(synonym)?.StartsWith(
                        verb, StringComparison.Ordinal) ?? false))
                    continue;
                missing.Add(CreateMainButton(verb, synonym));
            }

            HookPrintAndMoreButtons(buttons);
            var panel = FindActionPanel();
            var allButtons = buttons.Concat(missing).ToList();
            if (panel != null)
            {
                // Action buttons at the bottom (Man): contract
                // buttons a window placed in a header/editor
                // panel move into the bottom action panel.
                foreach (var button in allButtons.Where(b =>
                             b.Visibility == Visibility.Visible &&
                             verbs.Contains(
                                 MainVerbForSegment(PrimarySegment(b)) ??
                                 string.Empty) &&
                             b.Parent is Panel parent &&
                             !ReferenceEquals(parent, panel)))
                {
                    ((Panel)button.Parent).Children.Remove(button);
                    panel.Children.Add(button);
                }
                foreach (var button in missing.Where(b =>
                             b.Parent == null))
                    panel.Children.Add(button);
                ReorderMainButtons(panel, verbs);
            }
            else if (missing.Count > 0)
            {
                if (Content is not UIElement content)
                    return;
                Content = null;
                var root = new Grid();
                root.RowDefinitions.Add(new RowDefinition
                    { Height = new GridLength(1, GridUnitType.Star) });
                root.RowDefinitions.Add(new RowDefinition
                    { Height = GridLength.Auto });
                Grid.SetRow(content, 0);
                root.Children.Add(content);
                var bar = new WrapPanel
                    { Orientation = Orientation.Horizontal };
                FlowAlign.End(bar);
                foreach (var button in missing)
                    bar.Children.Add(button);
                var host = new Border
                {
                    Child = bar,
                    BorderThickness = new Thickness(0, 1, 0, 0),
                    Padding = new Thickness(8, 6, 8, 6)
                };
                host.SetResourceReference(
                    Border.BorderBrushProperty, "BorderBrush");
                host.SetResourceReference(
                    Border.BackgroundProperty, "SurfaceBrush");
                Grid.SetRow(host, 1);
                root.Children.Add(host);
                Content = root;
            }

            if (kind is WindowButtonKind.Entry or
                WindowButtonKind.PrintableEntry or
                WindowButtonKind.Card)
                WireSaveIntoEditFlow(allButtons);
            ApplyMainButtonStates(allButtons);
        }
        catch (Exception exMain)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed,
                exMain, "BaseWin.EnsureMainButtons");
        }
        finally
        {
            _ensuringMainButtons = false;
        }
    }

    private static void ReorderMainButtons(Panel panel, string[] verbs)
    {
        var children = panel.Children.Cast<UIElement>().ToList();
        var ordered = new List<UIElement>();
        foreach (var verb in verbs)
        {
            var main = children.OfType<Button>().FirstOrDefault(b =>
                           PrimarySegment(b) == verb &&
                           !ordered.Contains(b))
                       ?? children.OfType<Button>().FirstOrDefault(b =>
                           MainVerbForSegment(PrimarySegment(b)) == verb &&
                           !ordered.Contains(b));
            if (main != null)
                ordered.Add(main);
        }
        ordered.AddRange(children.Where(c => !ordered.Contains(c)));
        panel.Children.Clear();
        foreach (var child in ordered)
            panel.Children.Add(child);
    }

    private Button? _centralCloseButton;
    private bool _ensuringCloseBar;

    private void EnsureBottomCloseBar()
    {
        if (_ensuringCloseBar || ButtonMinimumExempt)
            return;
        try
        {
            var buttons = new List<Button>();
            CollectButtons(this, buttons);
            var existing = buttons.FirstOrDefault(IsCloseAction);
            if (existing != null)
            {
                // Esc only ever closes: never wire it to an OK
                // button, whose click may save/confirm.
                if (!buttons.Any(b => b.IsCancel)
                    && PrimarySegment(existing) is "Close" or "Cancel")
                    existing.IsCancel = true;
                return;
            }
            if (Content is not UIElement content)
                return;

            _ensuringCloseBar = true;
            try
            {
                Content = null;
                var close = new Button
                {
                    Content = T("Common.Close"),
                    Tag = "Common.Close",
                            MinHeight = VisuId.ControlHeight,
                    IsCancel = true
                };
                close.SetResourceReference(StyleProperty, "VisuButtonStyle");
                close.Click += (_, _) => Close();
                _centralCloseButton = close;

                var bar = new StackPanel { Orientation = Orientation.Horizontal };
                FlowAlign.End(bar);
                bar.Children.Add(close);
                var host = new Border
                {
                    Child = bar,
                    BorderThickness = new Thickness(0, 1, 0, 0),
                    Padding = new Thickness(8, 6, 8, 6)
                };
                host.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
                host.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");

                var root = new Grid();
                root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetRow(content, 0);
                Grid.SetRow(host, 1);
                root.Children.Add(content);
                root.Children.Add(host);
                Content = root;
            }
            finally
            {
                _ensuringCloseBar = false;
            }
        }
        catch (Exception exClose)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exClose, "BaseWin.EnsureBottomCloseBar");
        }
    }

    private static bool IsCloseAction(Button button)
    {
        if (button.Visibility != Visibility.Visible)
            return false;
        var segment = PrimarySegment(button);
        if (segment is "Close" or "Cancel" or "OK")
            return true;
        // Code-built windows that never stored a key: fall back to
        // the control name every card family already uses.
        return button.Name is "BtnClose" or "CloseBtn" or "BtnCancel" or "BtnOk";
    }

    private void MinimizePanel(Panel panel)
    {
        var actions = panel.Children.OfType<Button>()
            .Where(b => b.Visibility == Visibility.Visible &&
                        IsActionButton(b))
            .ToList();
        if (actions.Count == 0)
            return;
        var kind = _resolvedButtonKind == WindowButtonKind.Auto
            ? ResolveButtonKind(actions)
            : _resolvedButtonKind;
        var verbs = ContractVerbs(kind);
        var declared = EssentialActionKeys ?? Array.Empty<string>();
        var keep = new HashSet<Button>();
        if (CloseOnlyActionBar)
        {
            var close = actions.FirstOrDefault(b =>
                MainVerbForSegment(PrimarySegment(b)) == "Close");
            if (close != null)
                keep.Add(close);
        }
        else if (kind == WindowButtonKind.Tool)
        {
            // A tool/dialog keeps its real essential actions and
            // Close; only undeclared extras and any More button
            // overflow to right-click.
            foreach (var button in actions.Where(b =>
                         PrimarySegment(b) != "More" &&
                         (declared.Length == 0 ||
                          declared.Contains(ActionKey(b) ?? string.Empty) ||
                          MainVerbForSegment(PrimarySegment(b)) is
                              "Close" or "Cancel" or "Save" ||
                          PrimarySegment(b) == "OK")))
                keep.Add(button);
        }
        else
        {
            foreach (var verb in verbs)
            {
                var main = actions.FirstOrDefault(b =>
                               PrimarySegment(b) == verb)
                           ?? actions.FirstOrDefault(b =>
                               MainVerbForSegment(PrimarySegment(b)) == verb);
                if (main != null)
                    keep.Add(main);
            }
            // A Save with no Edit carrier (WireSaveIntoEditFlow
            // could not fold it) stays visible: losing Save is
            // never an acceptable price for the button count.
            var save = actions.FirstOrDefault(b =>
                MainVerbForSegment(PrimarySegment(b)) == "Save");
            if (save != null && _hiddenSaveButton == null)
                keep.Add(save);
        }
        var overflow = actions.Where(b => !keep.Contains(b)).ToList();
        if (overflow.Count == 0 || keep.Count == 0)
            return;

        // Man 2026-12-25: always delete the More button.
        // Secondary actions live on the right-click menu of the
        // action bar itself (anchored on Close, else the last
        // kept button), invoking the original buttons so
        // handlers, permissions and enabled state are unchanged.
        var anchor = actions.LastOrDefault(b => keep.Contains(b) &&
                         MainVerbForSegment(PrimarySegment(b)) == "Close")
                     ?? actions.Last(b => keep.Contains(b));
        var entries = new List<(Button, MenuItem)>();
        var menu = anchor.ContextMenu ??
                   new ContextMenu { FlowDirection = FlowDirection };
        if (menu.Items.Count > 0)
            menu.Items.Add(new Separator());
        foreach (var source in overflow)
        {
            var item = new MenuItem
            {
                Header = ButtonLabelText(source) ??
                         ActionKey(source) ?? string.Empty,
                ToolTip = source.ToolTip
            };
            var captured = source;
            item.Click += (_, _) => InvokeOverflowAction(captured);
            menu.Items.Add(item);
            entries.Add((source, item));
        }
        menu.Opened += (_, _) => RefreshOverflowEntries(entries);
        anchor.ContextMenu = menu;
        foreach (var source in overflow)
            panel.Children.Remove(source);
        _overflowMenus.Add((anchor, entries));
    }

    private static void InvokeOverflowAction(Button source)
    {
        if (source.Command is { } command)
        {
            if (command.CanExecute(source.CommandParameter))
                command.Execute(source.CommandParameter);
            return;
        }
        source.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, source));
    }

    private static void RefreshOverflowEntries(List<(Button Source, MenuItem Item)> entries)
    {
        foreach (var (source, item) in entries)
        {
            item.IsEnabled = source.IsEnabled;
            item.Visibility = source.Visibility;
            if (ButtonLabelText(source) is { } text)
                item.Header = text;
        }
    }

    private void RelocalizeOverflowMenus()
    {
        foreach (var (_, entries) in _overflowMenus)
            RefreshOverflowEntries(entries);
    }

    private static string? ActionKey(Button button)
        => LocProps.GetKey(button) ?? button.Tag as string;

    private static bool IsActionButton(Button button)
    {
        var key = ActionKey(button);
        if (string.IsNullOrWhiteSpace(key))
            return false;
        // Field/grid affordances, never action-bar verbs: record
        // navigation arrows and search icons. Columns IS an action:
        // on a report it overflows into More, leaving only
        // Preview/Print/Close/More visible (owner 2026-12-18).
        if (key.StartsWith("RecordNavigation.", StringComparison.Ordinal))
            return false;
        if (key is "Common.First" or "Common.Last")
            return false;
        return true;
    }

    private static void CollectPanels(DependencyObject root, List<Panel> into)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is not DependencyObject node)
                continue;
            if (node is DataGrid)
                continue;
            if (node is Panel panel && IsHorizontalActionPanel(panel))
                into.Add(panel);
            CollectPanels(node, into);
        }
    }

    private static bool IsHorizontalActionPanel(Panel panel)
        => panel is WrapPanel
           || (panel is StackPanel stack && stack.Orientation == Orientation.Horizontal);

    // Opening proportions live in WindowOpenPolicy.OpeningSize
    // (Man 2026-12-30 photo acceptance): cards about 50% of the
    // work-area width, grid windows wider for the table, every
    // family capped; saved oversized geometry clamped on open.

    /// <summary>Opening floor for grid work windows (Man
    /// 2026-12-30): the table is the largest section at open.</summary>
    internal const double GridWindowWidthFraction = 0.78;
    internal const double GridWindowHeightFraction = 0.84;

    private bool? _gridDominant;

    /// <summary>A persisted work window carrying a table (invoice,
    /// voucher, report, entry list): its grid must dominate the
    /// opening layout. Short dialogs (no geometry persistence) and
    /// the POS touch surface keep their own sizing.</summary>
    private bool IsGridDominantWindow()
    {
        if (_gridDominant is { } cached)
            return cached;
        // A card carrying a small tab grid (item-card units,
        // Man 2026-12-30 photo) is a card, not a grid work
        // window: the 84% floor made every card near-fullscreen.
        // The dominating table must sit outside tab pages.
        var result = PersistGeometry && !IsPosTouchSurface()
                     && !IsCardWindow
                     && Content is DependencyObject content
                     && ContainsOutsideTabs(content, typeof(DataGrid));
        _gridDominant = result;
        return result;
    }

    /// <summary>
    /// Man 2026-12-30: the top and bottom sections took a large
    /// share of the window and the table stayed small. Centrally:
    /// in a multi-row root grid, the row holding the table is the
    /// ONLY star row — header/totals/action rows shrink to their
    /// content (Auto) and the table takes every remaining pixel.
    /// Only the unambiguous shape is rewritten: exactly one root
    /// row contains a DataGrid and no root row hosts a TabControl
    /// (tabbed windows keep their declared split). Field heights
    /// and button sizes are untouched; sections keep their fields,
    /// they only stop stretching.
    /// </summary>
    private void ApplyGridDominantLayout()
    {
        try
        {
            if (!IsGridDominantWindow())
                return;
            // Oversized root framing is section bulk too: cap it so
            // the table, not the margin, owns the window edge.
            if (Content is FrameworkElement rootElement)
                rootElement.Margin = new Thickness(
                    Math.Min(rootElement.Margin.Left, 6),
                    Math.Min(rootElement.Margin.Top, 6),
                    Math.Min(rootElement.Margin.Right, 6),
                    Math.Min(rootElement.Margin.Bottom, 6));
            // Candidate layout grids: the root grid itself, or the
            // filling body grid of a DockPanel root (the voucher /
            // order family shape). Master-detail grids with more
            // than one table row keep their declared split.
            var candidates = new List<Grid>();
            if (Content is Grid rootGrid)
                candidates.Add(rootGrid);
            else if (Content is DockPanel dock)
                candidates.AddRange(dock.Children.OfType<Grid>());
            foreach (var grid in candidates)
                ApplyGridDominantRows(grid);
        }
        catch (Exception exLayout)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed,
                exLayout, "BaseWin.ApplyGridDominantLayout");
        }
    }

    private static void ApplyGridDominantRows(Grid root)
    {
        if (root.RowDefinitions.Count < 2)
            return;
        var gridRows = new HashSet<int>();
        var scrollRows = new HashSet<int>();
        foreach (UIElement child in root.Children)
        {
            if (Grid.GetRowSpan(child) > 1
                || ContainsOutsideTabs(child, typeof(TabControl))
                || ContainsOutsideTabs(child, typeof(GridSplitter)))
                return;
            var row = Grid.GetRow(child);
            if (ContainsOutsideTabs(child, typeof(DataGrid)))
                gridRows.Add(row);
            else if (ContainsOutsideTabs(child, typeof(Canvas))
                     || ContainsOutsideTabs(child, typeof(TreeView))
                     || ContainsOutsideTabs(child, typeof(ListBox)))
                return; // preview/tree rows keep their declared share
            if (ContainsOutsideTabs(child, typeof(ScrollViewer)))
                scrollRows.Add(row);
        }
        if (gridRows.Count != 1)
            return;
        var gridRow = gridRows.First();
        for (var i = 0; i < root.RowDefinitions.Count; i++)
        {
            if (i == gridRow)
            {
                root.RowDefinitions[i].Height =
                    new GridLength(1, GridUnitType.Star);
                if (root.RowDefinitions[i].MinHeight < 120)
                    root.RowDefinitions[i].MinHeight = 120;
            }
            else if (root.RowDefinitions[i].Height.IsStar)
            {
                // Only star sections shrink to content; a declared
                // fixed band (chart/preview) keeps its size. A
                // scrolling header/totals band is capped so it can
                // never squeeze the table away on a small window.
                root.RowDefinitions[i].Height = GridLength.Auto;
                if (scrollRows.Contains(i)
                    && root.RowDefinitions[i].MaxHeight > 300)
                    root.RowDefinitions[i].MaxHeight = 300;
            }
        }
    }

    private static bool ContainsOutsideTabs(DependencyObject root, Type sought)
    {
        if (sought.IsInstanceOfType(root))
            return true;
        if (root is TabControl)
            return false;
        foreach (var child in LogicalTreeHelper.GetChildren(root))
            if (child is DependencyObject dependency
                && ContainsOutsideTabs(dependency, sought))
                return true;
        return false;
    }

    /// <summary>Declared-minimum caps (screen-fit contract,
    /// tools/verify_screenfit.py): at 1366x768 the 50% cap is
    /// 684x384, so no child window may declare a minimum above
    /// it — a larger minimum floors the clamp and defeats the
    /// cap. Enforced centrally in ClampToWorkArea so a future
    /// window cannot reintroduce the MsgWin 680x420 failure
    /// (Windows CI run 51842305687) even if the static harness
    /// misses its declaration shape; content taller than the
    /// minimum scrolls, per the program-wide layout rule.</summary>
    internal const double ScreenFitMinWidthCap = 684;
    internal const double ScreenFitMinHeightCap = 384;

    /// <summary>Family opening-size contract enforced at load
    /// (WindowOpenPolicy.OpeningSize). Load-time only: no
    /// MaxWidth/MaxHeight is set, so the user can resize larger
    /// or maximize freely afterwards; the next open clamps an
    /// oversized saved size back to the family cap.</summary>
    private void ClampToWorkArea()
    {
        try
        {
            var family = WorkAreaCapExempt || OpenFullOwnerBounds
                ? WindowOpenPolicy.SizeFamily.Exempt
                : IsCardWindow
                    ? WindowOpenPolicy.SizeFamily.Card
                    : IsGridDominantWindow()
                        ? WindowOpenPolicy.SizeFamily.Grid
                        : WindowOpenPolicy.SizeFamily.Entry;
            // A card/entry window saved maximized (the old
            // near-fullscreen defect) reopens normal at the
            // family size; grid/exempt windows keep maximized.
            if (WindowState == WindowState.Maximized
                && family is WindowOpenPolicy.SizeFamily.Card
                    or WindowOpenPolicy.SizeFamily.Entry)
                WindowState = WindowState.Normal;
            if (WindowState != WindowState.Normal)
                return;

            var area = SystemParameters.WorkArea;
            if (family != WindowOpenPolicy.SizeFamily.Exempt)
            {
                if (MinWidth > ScreenFitMinWidthCap)
                    MinWidth = ScreenFitMinWidthCap;
                if (MinHeight > ScreenFitMinHeightCap)
                    MinHeight = ScreenFitMinHeightCap;
            }
            // One opening-size contract per family
            // (WindowOpenPolicy.OpeningSize): cards about half
            // the work-area width, height to content near-full;
            // grid windows wide for the table, capped; saved
            // oversized geometry clamped to the same caps, a
            // saved narrower size kept. Free resize/maximize
            // after opening is untouched.
            var (width, height) = WindowOpenPolicy.OpeningSize(
                family, Width, Height, area.Width, area.Height,
                MinWidth, MinHeight, _geometryRestored);
            Width = width;
            Height = height;
            // Position is owned by WindowCentering (screen centre,
            // Man 2026-12-30); no pull toward the old place here.
        }
        catch (Exception exClamp)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exClamp, "BaseWin.ClampToWorkArea");
        }
    }

    /// <summary>
    /// One zebra tint program-wide (Man 2026-12-24); the legacy
    /// per-window tint name is ignored.
    /// </summary>
    private void ApplyScheduleTint()
    {
        // Man 2026-12-24: one zebra tint program-wide (white +
        // TableAlternateRowBrush). Per-window tints are not applied.
        _ = ScheduleTintName;
    }

    private void HookLanguageChanged()
    {
        var loc = LocSvc;
        if (loc == null || _langHandler != null)
            return;

        _langHandler = (_, _) => Dispatcher.BeginInvoke(new Action(() =>
        {
            ApplyFlowDirection();
            // Localized text FIRST: windows that rebuild their
            // filters/fields in ApplyLocalizedText (reports)
            // must not escape the compact/proportion/scale
            // passes with the newly built controls.
            ApplyLocalizedText();
            ApplyFormLabelStyles();
            ApplyCompactFields();
            ApplyFieldLabelContract();
            ApplyFormProportions();
            UiScaleSvc.ApplyWindow(this);
            NormalizeButtonColors();
            ApplyAutomationNames(this);
            RelocalizeOverflowMenus();
            foreach (var (button, key) in _centralMainButtons)
            {
                button.Content = MainButtonContent(key);
                AutomationProperties.SetName(button, T(key));
            }
            if (_centralCloseButton != null)
            {
                _centralCloseButton.Content = T("Common.Close");
                AutomationProperties.SetName(_centralCloseButton, T("Common.Close"));
            }
            if (_editCarrierButton != null && !_editCarrierShowsSave)
                _editCarrierContent = _editCarrierButton.Content;
            SyncEditCarrier();
            // Labels changed length with the language: re-average
            // row widths and re-apply button state colors.
            ApplyButtonSizing();
            ApplyMainButtonStates(CollectMainButtons());
            ApplyShortcutToolTips();
            OnLanguageChanged();
        }));
        loc.LanguageChanged += _langHandler;
    }

    /// <summary>Optional hook for derived windows after a live language switch.</summary>
    protected virtual void OnLanguageChanged()
    {
    }

    private void WireGeometryPersistence()
    {
        if (_geometryWired || !PersistGeometry)
            return;

        _geometryWired = true;
        _geometryRestored = WinPref.RestoreGeometry(this, GeometryScope());
        Closing += OnGeometryClosing;
        try
        {
            OnRestoreWindowState();
        }
        catch (Exception exState)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exState, "BaseWin.OnRestoreWindowState");
        }
    }

    private void OnGeometryClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        try
        {
            OnSaveWindowState();
            WinPref.SaveGeometry(this, GeometryScope());
        }
        catch (Exception exL152)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL152, "BaseWin.OnGeometryClosing");
            // Geometry persistence must never block a window from closing.
        }
    }

    private string GeometryScope()
    {
        var user = AppState.CurrentUser?.Username ?? "anonymous";
        var company = AppState.CurrentCompanyCode ?? "no-company";
        return $"{company}/{user}/{PrefKey}";
    }

    private void OnBaseClosed(object? sender, EventArgs e)
    {
        // Child forms must return activation to the shell instead of leaving
        // the entire ERP window group behind unrelated desktop applications.
        WindowActivator.RestoreOwnerAfterClose(this);

        foreach (var (grid, handler) in _initialRowHandlers)
            ((INotifyCollectionChanged)grid.Items).CollectionChanged -= handler;
        _initialRowHandlers.Clear();

        if (LocSvc != null && _langHandler != null)
            LocSvc.LanguageChanged -= _langHandler;
        _langHandler = null;
    }

    /// <summary>Shows a localized information message box owned by this window.</summary>
    protected void ShowInfo(string messageKey)
        => DlgSvc.Info(this, T(messageKey), T("Common.Info"));

    /// <summary>Shows a localized warning message box owned by this window.</summary>
    protected void ShowWarn(string messageKey)
        => DlgSvc.Warning(this, T(messageKey), T("Common.Warning"));

    /// <summary>Shows a localized error message box owned by this window.</summary>
    protected void ShowError(string messageKey)
        => DlgSvc.Error(this, T(messageKey), T("Common.Error"));

    /// <summary>Error dialog carrying the catalog code and the real
    /// reason (owner 2026-12-18: a bare "failed to load" hides the
    /// cause; the dialog must name it).</summary>
    protected void ShowError(string messageKey, Exception ex)
    {
        var code = ex is ShouTech.Domain.AppError app ? app.Code : ErrorCodes.WindowOperationFailed;
        var reason = ex;
        while (reason.InnerException is not null) reason = reason.InnerException;
        DlgSvc.Error(this, $"{T(messageKey)}\n[{code}] {reason.Message}", T("Common.Error"));
    }

    /// <summary>Asks a localized yes/no question; returns true on Yes.</summary>
    protected bool AskConfirm(string messageKey)
    {
        // ConfirmOnDelete governs delete confirmations: when the user
        // turned it off, delete prompts are skipped (the recycle bin
        // still makes every delete recoverable).
        if (!UsrPref.Load().ConfirmOnDelete
            && messageKey.Contains("Delete", StringComparison.OrdinalIgnoreCase))
            return true;
        return messageKey.Contains("Delete", StringComparison.OrdinalIgnoreCase)
            ? DlgSvc.ConfirmDestructive(this, T(messageKey), T("Common.Confirm"))
            : DlgSvc.Confirm(this, T(messageKey), T("Common.Confirm"));
    }

    /// <summary>Unsaved-input flag for the Options -> Warnings
    /// cancel confirmation: entry windows set it on edit and
    /// clear it after save/post/load.</summary>
    protected bool WarnDirty { get; set; }

    /// <summary>Exclusive-gate view of unsaved input (Man
    /// 2026-12-30): company creation / backup close other windows
    /// first, but never silently discard this window's edits.</summary>
    public bool HasUnsavedWork => WarnDirty;

    public void AcceptDiscard() => WarnDirty = false;

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (WarnDirty && UsrPref.Load().ToWarnSettings().ConfirmCancel
            && !DlgSvc.ConfirmDestructive(this, T("Warn.ConfirmCancel"), T("Common.Confirm"),
                "Common.Discard", "Discard"))
        {
            e.Cancel = true;
            return;
        }
        base.OnClosing(e);
    }

    /// <summary>Options -> Warnings save/edit confirmation: asks
    /// only when the matching toggle is on (WarnConfirmSave for a
    /// new document, WarnConfirmEdit for an existing one).</summary>
    protected bool ConfirmSaveGate(bool isEdit)
    {
        var settings = UsrPref.Load().ToWarnSettings();
        if (!ShouTech.Domain.WarnEval.ShouldConfirmSave(settings, isEdit))
            return true;
        return DlgSvc.Confirm(this,
            T(isEdit ? "Warn.ConfirmEdit" : "Warn.ConfirmSave"),
            T("Common.Confirm"));
    }

    /// <summary>Shows evaluated warnings (WarnEval hits) as one
    /// confirm dialog; returns true when there are none or the
    /// user chooses to continue. Entry windows stay simple — the
    /// depth lives in OptWin.</summary>
    protected bool ConfirmWarnings(IReadOnlyList<ShouTech.Domain.WarnHit> hits)
    {
        if (hits.Count == 0) return true;
        var body = string.Join(Environment.NewLine,
            hits.Select(h => "• " + Tf(h.Kind, h.Args)));
        return DlgSvc.ConfirmWarning(this, body + Environment.NewLine + Environment.NewLine + T("Warn.ContinueAnyway"), T("Common.Warning"));
    }

    /// <summary>Shows hard requirement hits (company file
    /// options) and stops the operation.</summary>
    protected void ShowRequirements(IReadOnlyList<ShouTech.Domain.WarnHit> hits)
    {
        if (hits.Count == 0) return;
        var body = string.Join(Environment.NewLine,
            hits.Select(h => "• " + Tf(h.Kind, h.Args)));
        DlgSvc.Warning(this, body, T("Common.Warning"));
    }

    /// <summary>
    /// Formats an integer using Western digits (0-9) only.
    /// Use for all card codes, document numbers, and quantities shown in code fields.
    /// </summary>
    protected static string FormatWestern(long value)
        => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Formats a position label as "current / total" with Western digits.
    /// </summary>
    protected static string FormatPosition(int index1Based, int total)
        => index1Based.ToString(System.Globalization.CultureInfo.InvariantCulture)
         + " / "
         + total.ToString(System.Globalization.CultureInfo.InvariantCulture);



}
