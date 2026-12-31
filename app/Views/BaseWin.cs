using System;
using System.Collections.Generic;
using System.Linq;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Ribbon;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using ShouTech.App.Services;
using ShouTech.App.Configuration;
using ShouTech.App.Localization;
using WpfApp = System.Windows.Application;

using ShouTech.Domain;
namespace ShouTech.App.Views;

/// <summary>
/// The main ERP shell uses RibbonWindow, so it shares the same shell-context
/// contract through this specialized root while remaining in the BaseWin source.
/// </summary>
public abstract class ShellRibbonWin : RibbonWindow
{
    protected ShellRibbonWin()
    {
        ShellContext.ApplyToWindow(this);
    }
}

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
public abstract class BaseWin : Window
{
    private readonly HashSet<DataGrid> _fillManagedGrids = new();
    private readonly bool _applyWorkWindowBehavior;
    private bool _geometryWired;
    private bool _firstPlacementApplied;
    private EventHandler? _langHandler;

    /// <summary>Stable key used to store per-user geometry. Defaults to the class name.</summary>
    protected virtual string PrefKey => GetType().Name;

    /// <summary>
    /// Name of this window's schedule tint from the central palette in
    /// Themes/VisuId.xaml (the "ScheduleTint{Name}Brush" tokens), or null to
    /// keep the default table tint. When set, every schedule (DataGrid) in
    /// the window alternates its white rows with this tint, applied centrally
    /// on load by overriding the TableAlternateRowBrush resource for this
    /// window only. Each schedule-bearing window claims its own tint so a
    /// window is recognizable by its schedule color alone.
    /// </summary>
    protected virtual string? ScheduleTintName => null;

    /// <summary>
    /// Button-minimum rule (owner directive 2026-12-01): a window's
    /// bottom action bar carries at most six visible buttons. A
    /// window may declare its essential action keys here (full
    /// localization keys); declared keys stay visible ahead of the
    /// central priority ranking, and the rest move into the bar's
    /// overflow ("More") menu without losing any function.
    /// </summary>
    protected virtual string[]? EssentialActionKeys => null;

    /// <summary>
    /// Exempts the window from the button-minimum pass. Reserved for
    /// surfaces whose buttons ARE the interface (the POS touch
    /// screen); every exemption is listed with its reason in
    /// docs/BUTTON_MINIMUM_STUDY.md.
    /// </summary>
    protected virtual bool ButtonMinimumExempt => false;

    /// <summary>Allows tall work windows to use the full available work area.</summary>
    protected virtual bool WorkAreaCapExempt => false;

    /// <summary>Opens report surfaces maximized while retaining normal window controls.</summary>
    protected virtual bool OpenMaximized => false;

    /// <summary>When false, geometry persistence is skipped (e.g. modal dialogs).</summary>
    protected virtual bool PersistGeometry => true;

    protected BaseWin(bool applyWorkWindowBehavior = true)
    {
        _applyWorkWindowBehavior = applyWorkWindowBehavior;
        ShellContext.ApplyToWindow(this);

        // Startup and transient windows use the same central base but do not
        // inherit work-window ownership, shortcuts, grid automation or geometry.
        if (!applyWorkWindowBehavior)
        {
            Loaded += OnShellLoaded;
            Closed += OnShellClosed;
            return;
        }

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

        var focused = Keyboard.FocusedElement as DependencyObject;
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        if (!shift)
        {
            // F1 searches in data-entry contexts. A lookup field opens its
            // own entity search; a grid opens its grid search. Shift+F1
            // keeps the conventional help command available.
            if (ContextualSearchRegistry.TryOpen(focused))
            {
                e.Handled = true;
                return;
            }
            if (IsFocusWithinGrid(focused))
                return;

            if (focused is TextBoxBase or ComboBox or DatePicker or PasswordBox)
            {
                e.Handled = true;
                OpenWindowSearch();
                return;
            }
        }

        e.Handled = true;
        try
        {
            var help = new HelpWin(HelpTopicKey) { Owner = this };
            help.ShowDialog();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "BaseWin.F1Help");
        }
    }

    private static bool IsFocusWithinGrid(DependencyObject? focused)
    {
        for (var node = focused; node is not null;
             node = VisualTreeHelper.GetParent(node) ?? LogicalTreeHelper.GetParent(node))
        {
            if (node is DataGrid)
                return true;
        }
        return false;
    }

    /// <summary>
    /// F9 — the global Information Window (INFO_WINDOW_STUDY): opens
    /// InfoWin on this window's current selection when the window
    /// implements IInfoContextProvider; otherwise reopens it on the
    /// last published selection, and with no selection anywhere it
    /// opens on its localized empty state. InfoWin and HelpWin are
    /// excluded (InfoWin is the surface itself; HelpWin is modal
    /// reading material, not a data window).
    /// </summary>
    private void OnInfoPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.F9 || e.IsRepeat || this is InfoWin || this is HelpWin)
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
    /// Program shortcuts: Ctrl+J journal voucher, Ctrl+F11 account
    /// chart, F5 customer card, F7 material card, Shift+F7 warehouse
    /// card, Shift+F5 material group card, Alt+X exit (honors
    /// ConfirmOnExit at the shell). F11 remains the shared maximize /
    /// restore command from VisuId. F1 field search, Shift+F1 help,
    /// F3 quick search and F9 information follow the contextual contract.
    /// </summary>
    private void OnShortcutPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.IsRepeat || this is HelpWin) return;
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var focused = Keyboard.FocusedElement as DependencyObject;
        try
        {
            if (ctrl && key == Key.F && !alt)
            {
                // Field/table search priority (Microsoft phase
                // 2026-12-09): Ctrl+F in any window opens the first
                // schedule's search, or focuses the window's search
                // field when it has no schedule.
                e.Handled = true;
                OpenWindowSearch();
            }
            else if (key == Key.F3 && !shift && !ctrl && !alt)
            {
                if (ContextualSearchRegistry.TryOpen(focused))
                {
                    e.Handled = true;
                }
                else if (!IsFocusWithinGrid(focused))
                {
                    e.Handled = true;
                    OpenWindowSearch();
                }
            }
            else if (key == Key.F6 && !ctrl && !alt)
            {
                // Outlook/Windows region navigation (Microsoft phase
                // 2026-12-09): F6 cycles the window's major regions,
                // Shift+F6 reverses. Tab order inside a region is
                // unchanged.
                e.Handled = true;
                FocusNextRegion(shift);
            }
            else if (alt && key == Key.X)
            {
                e.Handled = true;
                (WpfApp.Current.MainWindow as Window)?.Close();
            }
            else if (shift && key == Key.F3 && ContextualSearchRegistry.TryOpen(focused))
            {
                e.Handled = true;
            }
            else if (shift && key == Key.F3 && IsFocusWithinGrid(focused))
            {
                // Let the grid search handler move to the previous match.
                return;
            }
            else if (shift && key == Key.F3 && this is not OptWin)
            {
                e.Handled = true;
                new OptWin { Owner = this }.ShowDialog();
            }
            else if (ctrl && key == Key.F11 && this is not CoaWin)
            {
                e.Handled = true;
                new CoaWin { Owner = this }.Show();
            }
            else if (ctrl && key == Key.J && !shift && !alt && this is not JrnWin)
            {
                e.Handled = true;
                AppHost.ResolveCompanyService<JrnWin>().Show();
            }
            else if (shift && key == Key.F5 && this is not ItemsGroupWin)
            {
                e.Handled = true;
                new ItemsGroupWin { Owner = this }.Show();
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
                 node = VisualTreeHelper.GetParent(node) ?? LogicalTreeHelper.GetParent(node))
            {
                if (node is FrameworkElement fe)
                {
                    element ??= fe;
                    if (fe.ContextMenu != null || fe is DataGrid or TreeView)
                        return;
                }
            }
            element ??= this;
            var menu = new ContextMenu { FlowDirection = FlowDirection };
            AutomationProperties.SetName(menu, Title);
            void Add(string key, Action action, bool enabled = true)
            {
                var item = new MenuItem { Header = T(key), IsEnabled = enabled };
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
            var textBox = FindAncestor<TextBox>(e.OriginalSource as DependencyObject);
            var combo = FindAncestor<ComboBox>(e.OriginalSource as DependencyObject);
            var list = FindAncestor<ListBox>(e.OriginalSource as DependencyObject);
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
            Add("Common.Search", OpenWindowSearch);
            if (this is not OptWin)
                Add("Options.Title", () => new OptWin { Owner = this }.ShowDialog());
            if (this is not HelpWin && AppHost.Permissions.Has(PermCat.Help.View))
                Add("Menu.Help", () => new HelpWin(HelpTopicKey) { Owner = this }.ShowDialog());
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

    private static TElement? FindAncestor<TElement>(DependencyObject? node)
        where TElement : DependencyObject
    {
        for (var current = node; current != null;
             current = VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current))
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
    protected virtual void ApplyLocalizedText()
    {
    }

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

    /// <summary>Two-pixel vertical spacing below independent form rows.</summary>
    protected static readonly Thickness FormFieldMargin = new(0, 0, 0, 2);

    /// <summary>Compact label alignment within each field row.</summary>
    protected static readonly Thickness FormLabelMargin = new(2, 0, 2, 0);

    /// <summary>
    /// Creates the one shared column grid of a form: <paramref name="pairs"/>
    /// repetitions of (label column = FormLabelWidth, field column = *).
    /// </summary>
    protected static Grid CreateFormGrid(int pairs)
    {
        var grid = new Grid { Tag = "SharedFormGrid" };
        for (var i = 0; i < pairs; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(VisuId.FormLabelWidth) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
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
            Text = T(key),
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
            Text = T(key),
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
    /// in every form carries the compact height (FieldHeight = 24) from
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
        // The new-record preview occupies the virtual slot immediately
        // after the last saved record. Moving forward from that slot must
        // not jump backwards to the last saved record.
        if (currentIndex >= recordCount && offset > 0) return recordCount;
        return Math.Clamp(currentIndex + offset, 0, recordCount - 1);
    }

    /// <summary>
    /// Builds the shared record-number strip for data-entry windows.
    /// The number is flanked by first, previous 10, previous 1,
    /// next 1, next 10, and last controls. Navigation and typed-number
    /// lookup are delegated to the owning window; this class owns the UI contract.
    /// </summary>
    protected StackPanel CreateRecordNumberBar(
        TextBox numberBox,
        Action<int> navigate,
        Func<string, Task<bool>> fetchByNumber,
        Func<string> currentNumber)
    {
        ArgumentNullException.ThrowIfNull(numberBox);
        ArgumentNullException.ThrowIfNull(navigate);

        numberBox.SetResourceReference(WidthProperty, "RecordNumberFieldWidth");
        numberBox.SetResourceReference(MinWidthProperty, "RecordNumberFieldWidth");
        numberBox.SetResourceReference(HeightProperty, "RecordNumberFieldHeight");
        numberBox.SetResourceReference(MinHeightProperty, "RecordNumberFieldHeight");
        numberBox.SetResourceReference(MaxHeightProperty, "RecordNumberFieldHeight");
        numberBox.Margin = new Thickness(0, 1, 0, 1);
        numberBox.TextAlignment = TextAlignment.Center;
        ApplyFieldStyle(numberBox);
        AttachSerialSearch(numberBox, fetchByNumber, currentNumber);
        numberBox.PreviewKeyDown += (_, e) =>
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            var modifiers = Keyboard.Modifiers;
            var offset = (modifiers, key) switch
            {
                (ModifierKeys.Control | ModifierKeys.Shift, Key.Up) => int.MinValue,
                (ModifierKeys.Control | ModifierKeys.Shift, Key.Down) => int.MaxValue,
                (ModifierKeys.Control, Key.Up) => -1,
                (ModifierKeys.Control, Key.Down) => 1,
                (ModifierKeys.Alt, Key.PageUp) => -10,
                (ModifierKeys.Alt, Key.PageDown) => 10,
                _ => 0
            };
            if (offset == 0)
                return;

            e.Handled = true;
            navigate(offset);
        };

        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0),
            Tag = "RecordNavigationBar"
        };
        FlowAlign.Start(bar);

        var label = new TextBlock
        {
            Text = T("RecordNavigation.Number"),
            Tag = "RecordNavigation.Number",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 4, 0)
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        bar.Children.Add(label);

        static Button MakeButton(string key, int delta, Action<int> onNavigate)
        {
            var button = new Button
            {
                Tag = key,
                ToolTip = T(key),
                Focusable = true,
                // Record navigation remains mouse-accessible. Tab moves
                // through data fields and the grid before the action bar;
                // Ctrl+Arrow and Alt+PageUp/Down provide keyboard access
                // to these auxiliary navigation commands.
                IsTabStop = false
            };
            button.SetResourceReference(StyleProperty, "RecordNavButtonStyle");
            System.Windows.Automation.AutomationProperties.SetName(button, T(key));
            button.Click += (_, _) => onNavigate(delta);
            return button;
        }

        // Each window owns its own numbering source and sequence.
        // Sentinels navigate to the first/last record; +/-1 and +/-10 are relative.
        bar.Children.Add(MakeButton("Common.First", int.MinValue, navigate));
        bar.Children.Add(MakeButton("RecordNavigation.PreviousTen", -10, navigate));
        bar.Children.Add(MakeButton("RecordNavigation.PreviousOne", -1, navigate));
        bar.Children.Add(numberBox);
        bar.Children.Add(MakeButton("RecordNavigation.NextOne", 1, navigate));
        bar.Children.Add(MakeButton("RecordNavigation.NextTen", 10, navigate));
        bar.Children.Add(MakeButton("Common.Last", int.MaxValue, navigate));
        return bar;
    }

    /// <summary>Creates the shared action bar used by cards, definitions, and group windows.</summary>
    protected static Border CreateStandardActionBar(params Button[] buttons)
    {
        ArgumentNullException.ThrowIfNull(buttons);

        var toolbar = new WrapPanel();
        FlowAlign.End(toolbar);
        foreach (var button in buttons)
        {
            if (button is not null)
                toolbar.Children.Add(button);
        }

        var actionBar = new Border
        {
            Child = toolbar,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 8, 0, 0),
            Margin = new Thickness(0, 8, 0, 0)
        };
        actionBar.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        return actionBar;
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

        // Navigation strips belong to the form edge opposite the active
        // reading direction; do not leave them stranded at the physical left
        // when the window switches to an RTL language.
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
        panel.FlowDirection = FlowDirection;
        FlowAlign.Start(panel);

        foreach (UIElement child in panel.Children)
        {
            if (child is TextBlock label &&
                string.Equals(label.Tag as string, "RecordNavigation.Number", StringComparison.Ordinal))
            {
                label.Margin = FlowDirection == FlowDirection.RightToLeft
                    ? new Thickness(4, 0, 0, 0)
                    : new Thickness(0, 0, 4, 0);
            }
        }
    }

    private static void ApplyFormGridSpacing(Grid grid)
    {
        foreach (UIElement child in grid.Children)
        {
            if (child is FrameworkElement element)
                element.Margin = new Thickness(0, 0, 0, 2);
        }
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
        pending.Push(this);

        while (pending.Count > 0)
        {
            var current = pending.Pop();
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

            var childCount = VisualTreeHelper.GetChildrenCount(current);
            for (var i = childCount - 1; i >= 0; i--)
                pending.Push(VisualTreeHelper.GetChild(current, i));
        }
    }

    /// <summary>
    /// Applies the compact-field contract centrally: single-line
    /// inputs use FieldHeight and FieldFontSize; independent vertical
    /// form rows keep a 2px gap; horizontal lookup/composite controls
    /// have no extra vertical margin. The height is set as a resource
    /// reference so window-local styles cannot override the compact
    /// height; multi-line fields keep MultilineFieldHeight. Plain text
    /// follows the owner's type scale. Schedule editors keep DataGrid
    /// metrics, and the POS touch surface keeps deliberate touch sizing.
    /// </summary>
    private void ApplyFieldLabelContract()
    {
        if (IsPosTouchSurface())
            return;

        try
        {
            var language = ShellContext.GetLanguageCode(this) ?? App.CurrentLanguageCode;
            var pending = new Stack<(DependencyObject Node, bool InsideDataGrid)>();
            var seen = new HashSet<DependencyObject>();
            pending.Push((this, false));

            while (pending.Count > 0)
            {
                var (current, insideDataGrid) = pending.Pop();
                if (!seen.Add(current))
                    continue;

                var childInsideDataGrid = insideDataGrid || current is DataGrid;
                if (!insideDataGrid)
                {
                    if (current is Grid grid && grid.TemplatedParent is null)
                        ApplyGridFieldLabels(grid, language);
                    else if (current is Panel panel && panel.TemplatedParent is null)
                        ApplyPanelFieldLabels(panel, language,
                            panel is StackPanel stack && stack.Orientation == Orientation.Horizontal
                            || panel is WrapPanel);
                }

                for (var i = VisualTreeHelper.GetChildrenCount(current) - 1; i >= 0; i--)
                    pending.Push((VisualTreeHelper.GetChild(current, i), childInsideDataGrid));
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex,
                GetType().Name + ".ApplyFieldLabelContract");
        }
    }

    private void ApplyGridFieldLabels(Grid grid, string language)
    {
        foreach (UIElement child in grid.Children)
        {
            if (child is not FrameworkElement label ||
                child is not (TextBlock or Label) ||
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
                TreatFieldLabel(label, language, side: true);
        }
    }

    private void ApplyPanelFieldLabels(Panel panel, string language, bool side)
    {
        for (var i = 0; i + 1 < panel.Children.Count; i++)
        {
            if (panel.Children[i] is not FrameworkElement label ||
                label is not (TextBlock or Label) ||
                !ContainsInput(panel.Children[i + 1]))
                continue;

            TreatFieldLabel(label, language, side);
        }
    }

    private void TreatFieldLabel(FrameworkElement label, string language, bool side)
    {
        switch (label)
        {
            case TextBlock textBlock:
                if (textBlock.FontSize > 12.5 ||
                    IsSymbolFont(textBlock.FontFamily) ||
                    !FldLbl.IsFieldLabelText(textBlock.Text))
                    return;
                textBlock.Text = FldLbl.WithColon(textBlock.Text, language);
                textBlock.TextAlignment = FlowDirection == FlowDirection.RightToLeft
                    ? TextAlignment.Left
                    : TextAlignment.Right;
                break;

            case Label control:
                if (control.FontSize > 12.5 ||
                    control.Content is not string text ||
                    !FldLbl.IsFieldLabelText(text))
                    return;
                control.Content = FldLbl.WithColon(text, language);
                control.HorizontalContentAlignment = FlowDirection == FlowDirection.RightToLeft
                    ? HorizontalAlignment.Left
                    : HorizontalAlignment.Right;
                control.Padding = new Thickness(0);
                break;

            default:
                return;
        }

        label.Width = double.NaN;
        label.MinWidth = 0;
        label.MaxWidth = double.PositiveInfinity;
        label.VerticalAlignment = VerticalAlignment.Center;
        label.Margin = side
            ? FlowDirection == FlowDirection.RightToLeft
                ? new Thickness(FldLbl.FormLabelGap, 0, 0, 0)
                : new Thickness(0, 0, FldLbl.FormLabelGap, 0)
            : new Thickness(0, 0, 0, FldLbl.FormRowGap);
    }

    private void HookTabLabelRefresh()
    {
        foreach (var tabs in FindVisualChildren<TabControl>(this))
        {
            tabs.SelectionChanged -= OnTabSelectionChanged;
            tabs.SelectionChanged += OnTabSelectionChanged;
        }
    }

    private void OnTabSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(sender, e.OriginalSource))
            return;

        Dispatcher.BeginInvoke(
            new Action(ApplyFieldLabelContract),
            System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void ApplyCompactFields()
    {
        if (IsPosTouchSurface())
            return;

        var pending = new Stack<(DependencyObject Node, bool InsideDataGrid)>();
        pending.Push((this, false));
        while (pending.Count > 0)
        {
            var (current, insideDataGrid) = pending.Pop();
            var childInsideDataGrid = insideDataGrid || current is DataGrid;

            // Preserve container margins and padding: they separate major
            // sections and the grid from its header/footer. Only the
            // individual input controls below receive the compact 2px
            // row gap, so nested panels cannot collapse section spacing.

            if (!insideDataGrid &&
                current is FrameworkElement element &&
                element.TemplatedParent == null &&
                IsCompactField(element))
            {
                // Keep horizontal composites tight, but preserve the 2px
                // vertical rhythm between independent controls in stacked
                // panels and in multi-row form grids.
                element.Margin = IsHorizontalFieldComposite(element)
                    ? new Thickness(0)
                    : new Thickness(0, 0, 0, 2);
                element.ClearValue(FrameworkElement.MinHeightProperty);
                element.ClearValue(FrameworkElement.MaxHeightProperty);
                var multiline = element is TextBox textBox && textBox.AcceptsReturn;
                element.SetResourceReference(FrameworkElement.HeightProperty,
                    multiline ? "MultilineFieldHeight" : "FieldHeight");
                var grandTotal = element.Style is not null &&
                    ReferenceEquals(element.Style, TryFindResource("VisuGrandTotalStyle"));
                element.SetResourceReference(Control.FontSizeProperty,
                    grandTotal ? "TitleFontSize" : "FieldFontSize");
                if (element is Control control)
                    control.Padding = element is DatePicker
                        ? new Thickness(3, 0, 1, 0)
                        : new Thickness(3, 0, 3, 0);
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

            var childCount = VisualTreeHelper.GetChildrenCount(current);
            for (var i = childCount - 1; i >= 0; i--)
                pending.Push((VisualTreeHelper.GetChild(current, i), childInsideDataGrid));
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

    private static bool IsHorizontalFieldComposite(FrameworkElement element)
    {
        var parent = VisualTreeHelper.GetParent(element);
        if (parent is StackPanel stack)
            return stack.Orientation == Orientation.Horizontal;

        if (parent is not Grid grid)
            return false;

        var row = Grid.GetRow(element);
        return !grid.Children.Cast<UIElement>().Any(sibling =>
            !ReferenceEquals(sibling, element) &&
            Grid.GetRow(sibling) != row &&
            ContainsField(sibling));
    }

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
        pending.Push(node);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            var count = VisualTreeHelper.GetChildrenCount(current);
            for (var i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(current, i);
                if (child is TextBox or ComboBox or DatePicker or PasswordBox or CheckBox or RadioButton)
                    return true;
                pending.Push(child);
            }
        }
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
                or Slider or PasswordBox)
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

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        OperationStatusContext.ActivateWindow(this);
    }

    /// <summary>
    /// Publishes the immutable UTC occurrence time of the record currently
    /// displayed by this window. Call after loading/navigating a saved record
    /// and after a successful save. Pass null for a new unsaved record.
    /// </summary>
    protected void SetStatusOperationTime(DateTimeOffset? occurredAtUtc, string? eventName = null)
    {
        OperationStatusContext.Publish(this, occurredAtUtc, eventName);
    }

    /// <summary>
    /// Convenience overload for legacy entity audit fields stored as UTC
    /// DateTime values. Unspecified database values are interpreted as UTC;
    /// local values are normalized to UTC before publication.
    /// </summary>
    protected void SetStatusOperationTime(DateTime? occurredAtUtc, string? eventName = null)
    {
        if (!occurredAtUtc.HasValue)
        {
            OperationStatusContext.Publish(this, null, eventName);
            return;
        }

        var value = occurredAtUtc.Value;
        var utc = value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
        };
        OperationStatusContext.Publish(this, new DateTimeOffset(utc), eventName);
    }

    private void OnShellLoaded(object sender, RoutedEventArgs e)
    {
        ApplyFlowDirection();
        UiScaleSvc.ApplyWindow(this);
        UiLoczr.ApplyToWindow(this);
        ApplyLocalizedText();
        HookLanguageChanged();
    }

    private void OnShellClosed(object? sender, EventArgs e)
    {
        OperationStatusContext.ReleaseWindow(this);
        if (Owner != null)
            WindowActivator.RestoreOwnerAfterClose(this);
        if (LocSvc != null && _langHandler != null)
            LocSvc.LanguageChanged -= _langHandler;
        _langHandler = null;
    }

    private void OnBaseLoaded(object sender, RoutedEventArgs e)
    {
        var loadTimer = System.Diagnostics.Stopwatch.StartNew();
        LogWindowLifecycle("LoadedStart", 0);
        ApplyBehaviorPreferences();
        ApplyBackdropKind();
        ApplyFlowDirection();
        ApplyFormLabelStyles();
        ApplyCompactFields();
        UiScaleSvc.ApplyWindow(this);
        ApplyScheduleTint();
        AttachGridSearch(this);
        ApplyLocalizedText();
        ApplyFieldLabelContract();
        HookTabLabelRefresh();
        ApplyAutomationNames(this);
        ContextualSearchAutoWire.AttachWindow(this);
        ApplyPrimaryButtonConvention();
        ApplyMainButtonStates(CollectMainButtons());
        EnsureBottomCloseBar();
        ApplyButtonMinimum();
        HookLanguageChanged();
        // Give every work window a predictable first insertion point.
        // The normal WPF Tab sequence then continues through the form,
        // the grid, trailing fields, and command buttons.
        Dispatcher.BeginInvoke(new Action(FocusFirstEntryControl),
            System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        // Owner rule (2026-11-24): a saved user geometry WINS — the
        // 50% work-area cap is the FIRST-OPEN default only, so the
        // clamp runs solely when no saved geometry was restored.
        if (!_firstPlacementApplied)
        {
            _firstPlacementApplied = true;
            if (!_geometryRestored)
                ClampToWorkArea();
        }
        loadTimer.Stop();
        LogWindowLifecycle("LoadedComplete", loadTimer.ElapsedMilliseconds);
    }

    private void LogWindowLifecycle(string stage, long elapsedMs)
    {
        try
        {
            AppHost.Logging?.LogLifecycle(
                "WindowLifecycle",
                $"Window={GetType().Name}; Stage={stage}; ElapsedMs={elapsedMs}");
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(
                ErrorCodes.NonFatalInternalFailure,
                ex,
                "BaseWin.LogWindowLifecycle");
        }
    }

    private void FocusFirstEntryControl()
    {
        if (!IsLoaded || !IsVisible)
            return;

        // A focusable chrome button or a template element is not the
        // user's first data-entry position. Preserve focus only when an
        // actual input already owns it (for example, the user interacted
        // while the window was finishing its Loaded sequence).
        if (Keyboard.FocusedElement is Control focusedInput &&
            focusedInput.IsKeyboardFocusWithin &&
            (focusedInput is TextBoxBase or ComboBox or DatePicker or PasswordBox))
            return;

        var candidates = new List<Control>();
        void Walk(DependencyObject node)
        {
            if (node is Control control && control.IsVisible && control.IsEnabled
                && control.Focusable && control.IsTabStop
                && (control is TextBoxBase || control is ComboBox
                    || control is DatePicker || control is PasswordBox))
                candidates.Add(control);

            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                Walk(VisualTreeHelper.GetChild(node, i));
        }

        Walk(this);
        (double Y, double X) PositionOf(Control control)
        {
            try
            {
                var point = control.TransformToAncestor(this).Transform(new Point(0, 0));
                return (point.Y, point.X);
            }
            catch (InvalidOperationException)
            {
                // Popup-owned or not-yet-connected controls sort after the
                // normal window form; they must not steal the initial caret.
                return (double.MaxValue, double.MaxValue);
            }
        }

        var first = candidates
            .OrderBy(control => KeyboardNavigation.GetTabIndex(control))
            .ThenBy(control => PositionOf(control).Y)
            .ThenBy(control =>
            {
                var x = PositionOf(control).X;
                return FlowDirection == FlowDirection.RightToLeft ? -x : x;
            })
            .FirstOrDefault();
        if (first is not null)
        {
            first.Focus();
            Keyboard.Focus(first);
            return;
        }

        var fallback = FirstFocusable(this);
        fallback?.Focus();
        if (fallback is not null)
            Keyboard.Focus(fallback);
    }

    private void AttachGridSearch(DependencyObject root)
    {
        var grids = new List<DataGrid>();
        var seen = new HashSet<DataGrid>();
        CollectGrids(root, grids, seen, visual: true);
        CollectGrids(root, grids, seen, visual: false);
        for (var ordinal = 0; ordinal < grids.Count; ordinal++)
            AttachTableGrid(grids[ordinal], ordinal);
    }

    internal void AttachDynamicGridLayout(DataGrid grid)
    {
        if (this is RptBase)
            return;

        var grids = new List<DataGrid>();
        var seen = new HashSet<DataGrid>();
        CollectGrids(this, grids, seen, visual: true);
        CollectGrids(this, grids, seen, visual: false);
        var ordinal = grids.IndexOf(grid);
        GridLayoutBehavior.Attach(grid, this, ordinal >= 0 ? ordinal : grids.Count);
    }

    /// <summary>Applies the shared keyboard, search, layout, and editing
    /// contract to every grid, including grids on unselected tabs.</summary>
    protected void AttachTableGrid(DataGrid grid, int ordinal)
    {
        if (grid.ReadLocalValue(DataGrid.SelectionUnitProperty) == DependencyProperty.UnsetValue)
            grid.SelectionUnit = grid.IsReadOnly
                ? DataGridSelectionUnit.FullRow
                : DataGridSelectionUnit.Cell;
        if (grid.ReadLocalValue(DataGrid.SelectionModeProperty) == DependencyProperty.UnsetValue)
            grid.SelectionMode = grid.IsReadOnly
                ? DataGridSelectionMode.Single
                : DataGridSelectionMode.Extended;
        if (grid.AlternationCount == 0)
            grid.AlternationCount = 2;

        GridSearchBehavior.Attach(grid,
            $"{CurrentCompanyCode}/{AppState.CurrentUser?.Username ?? "anonymous"}/{GetType().Name}-Grid{ordinal}");

        // Report grids already persist visibility, order, and width by
        // report column key in RptBase. Applying the generic ordinal-based
        // layout as well can restore stale visibility from an unrelated
        // grid and leave a report showing only one column.
        grid.HorizontalAlignment = HorizontalAlignment.Stretch;
        // Every BaseWin table receives the same in-cell focus cue. Keep an
        // explicitly supplied window/grid style authoritative; only supply
        // the shared cell template when the grid has no effective cell style.
        if (grid.CellStyle is null)
            grid.SetResourceReference(DataGrid.CellStyleProperty, "VisuDataGridCellStyle");
        if (this is not RptBase)
            GridLayoutBehavior.Attach(grid, this, ordinal);

        ShouTech.App.Interaction.DataGridTableBehavior.SetEnableCellInteraction(grid, true);
        ShouTech.App.Interaction.DataGridTableBehavior.SetEnableStandardContextMenu(grid, true);
        GridSortBehavior.Attach(grid);

        if (grid.ReadLocalValue(DataGrid.EnableRowVirtualizationProperty) == DependencyProperty.UnsetValue)
            grid.EnableRowVirtualization = true;
        if (grid.ReadLocalValue(DataGrid.EnableColumnVirtualizationProperty) == DependencyProperty.UnsetValue)
            grid.EnableColumnVirtualization = true;
        VirtualizingPanel.SetIsVirtualizing(grid, true);
        VirtualizingPanel.SetVirtualizationMode(grid, VirtualizationMode.Recycling);
        ScrollViewer.SetCanContentScroll(grid, true);

        if (_fillManagedGrids.Add(grid))
        {
            grid.SizeChanged += OnGridSizeChanged;
            grid.Loaded += OnGridFillLoaded;
        }
        if (grid.IsLoaded)
            grid.Dispatcher.BeginInvoke(new Action(() => EnsureGridFillColumn(grid)),
                System.Windows.Threading.DispatcherPriority.Loaded);

        grid.PreparingCellForEdit -= OnGridPreparingCellForEdit;
        grid.PreparingCellForEdit += OnGridPreparingCellForEdit;
    }

    private void OnGridFillLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is DataGrid grid)
            grid.Dispatcher.BeginInvoke(
                new Action(() => EnsureGridFillColumn(grid)),
                System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void OnGridSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is DataGrid grid && e.WidthChanged)
            EnsureGridFillColumn(grid);
    }

    private sealed class GridFillMinState
    {
        public double DesignedMinWidth { get; set; }
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<
        DataGridColumn, GridFillMinState> GridFillMinimums = new();

    internal static double ResolveGridFillMinWidth(double designedMinWidth, double availableShare)
        => Math.Min(Math.Max(60, designedMinWidth), Math.Max(60, availableShare));

    /// <summary>
    /// Keeps a readable column flexible while preserving its designed minimum
    /// across repeated narrow/wide window resizes. The prior implementation
    /// only lowered MinWidth, so a narrow resize permanently ratcheted the
    /// column minimum down even after the window became wide again.
    /// </summary>
    private static void EnsureGridFillColumn(DataGrid grid)
    {
        try
        {
            if (grid.ActualWidth <= 0 || grid.Columns.Count == 0)
                return;

            var visible = grid.Columns
                .Where(column => column.Visibility == Visibility.Visible)
                .ToList();
            if (visible.Count == 0)
                return;

            var starColumns = visible
                .Where(column => column.Width.UnitType == DataGridLengthUnitType.Star)
                .ToList();

            if (starColumns.Count == 0)
            {
                var occupiedWidth = visible.Sum(column =>
                    column.Width.UnitType == DataGridLengthUnitType.Pixel
                    && double.IsFinite(column.Width.Value)
                        ? column.Width.Value
                        : column.ActualWidth);
                if (occupiedWidth >= GridViewportWidth(grid) - 2)
                    return;

                var fillColumn = visible
                    .Where(column => column is not DataGridCheckBoxColumn)
                    .OrderByDescending(IsReadableGridColumn)
                    .ThenByDescending(column => Math.Max(
                        column.ActualWidth,
                        column.Width.UnitType == DataGridLengthUnitType.Pixel
                            ? column.Width.Value : 0))
                    .FirstOrDefault();
                if (fillColumn is null)
                    return;

                var declaredWidth = fillColumn.Width.UnitType == DataGridLengthUnitType.Pixel
                                    && double.IsFinite(fillColumn.Width.Value)
                    ? fillColumn.Width.Value
                    : 120;
                var designedMin = Math.Max(fillColumn.MinWidth,
                    Math.Clamp(declaredWidth, 120, 180));
                GridFillMinimums.GetValue(fillColumn, static _ => new GridFillMinState()).DesignedMinWidth = designedMin;
                fillColumn.Width = new DataGridLength(1, DataGridLengthUnitType.Star);
                starColumns.Add(fillColumn);
            }

            foreach (var column in starColumns)
            {
                var state = GridFillMinimums.GetValue(column, static _ => new GridFillMinState());
                if (state.DesignedMinWidth <= 0)
                    state.DesignedMinWidth = Math.Max(column.MinWidth, 120);
            }

            var viewport = GridViewportWidth(grid);
            var fixedWidth = visible
                .Where(column => column.Width.UnitType != DataGridLengthUnitType.Star)
                .Sum(column => column.Width.UnitType == DataGridLengthUnitType.Pixel
                               && double.IsFinite(column.Width.Value)
                    ? column.Width.Value
                    : column.ActualWidth);
            var totalWeight = starColumns.Sum(column => Math.Max(0.1, column.Width.Value));
            var remainingWidth = Math.Max(0, viewport - fixedWidth);

            foreach (var column in starColumns)
            {
                var share = remainingWidth * Math.Max(0.1, column.Width.Value) / totalWeight;
                var designed = GridFillMinimums.GetValue(column, static _ => new GridFillMinState()).DesignedMinWidth;
                column.MinWidth = ResolveGridFillMinWidth(designed, share);
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex,
                "BaseWin.EnsureGridFillColumn");
        }
    }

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

        var rowHeaderWidth = grid.HeadersVisibility is
                DataGridHeadersVisibility.All or DataGridHeadersVisibility.Row
            ? grid.RowHeaderWidth
            : 0;
        return Math.Max(0, grid.ActualWidth - rowHeaderWidth
            - SystemParameters.VerticalScrollBarWidth);
    }

    private static bool IsReadableGridColumn(DataGridColumn column)
    {
        var identity = (column.SortMemberPath ?? string.Empty) + " "
            + (column.Header?.ToString() ?? string.Empty);
        return identity.Contains("Name", StringComparison.OrdinalIgnoreCase)
            || identity.Contains("Description", StringComparison.OrdinalIgnoreCase)
            || identity.Contains("Statement", StringComparison.OrdinalIgnoreCase)
            || identity.Contains("Item", StringComparison.OrdinalIgnoreCase)
            || identity.Contains("Account", StringComparison.OrdinalIgnoreCase)
            || identity.Contains("Customer", StringComparison.OrdinalIgnoreCase)
            || identity.Contains("Supplier", StringComparison.OrdinalIgnoreCase)
            || identity.Contains("Warehouse", StringComparison.OrdinalIgnoreCase);
    }

    private void OnGridPreparingCellForEdit(
        object? sender, DataGridPreparingCellForEditEventArgs e)
    {
        if (sender is not DataGrid grid)
            return;
        try
        {
            ContextualSearchAutoWire.AttachGridCell(this, grid, e);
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
            return;
        }

        if (visual)
        {
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
                CollectGrids(VisualTreeHelper.GetChild(root, index), grids, seen, visual: true);
        }
        else
        {
            foreach (var child in LogicalTreeHelper.GetChildren(root))
                if (child is DependencyObject dependency)
                    CollectGrids(dependency, grids, seen, visual: false);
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
    // transient-window material Windows 11 itself uses for dialogs,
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
    // ACCENTED-PRIMARY CONVENTION (docs/WINDOW_PROPORTIONS.md §2.2)
    //
    // The primary action of a window's bottom command bar carries the
    // central accent treatment (VisuAccentButtonStyle +
    // PrimaryButtonMinWidth); every other action stays on the plain
    // button style. Windows used to apply this by hand, so most bars
    // shipped with no primary distinction at all (acceptance sweep,
    // visual audits: "no primary-button distinction anywhere").
    //
    // The convention is now applied centrally, here, from the one
    // signal every button already carries: its localization key
    // (LocProps.Key in XAML, or the Tag the code-built StyleButton
    // helpers store the key in). Priority: a Post action outranks a
    // Save action (posting is the culminating act of a document
    // window); at most ONE button per window is accented. A window
    // that already accents a button itself (DatWin's Start, WhsWin's
    // Post, …) is respected untouched.
    // ================================================================

    private static readonly string[] PrimaryKeySegments = { "Post", "Save" };

    private readonly HashSet<Button> _stateHookedButtons = new();
    private readonly HashSet<Button> _stateStyledButtons = new();

    private static string? MainVerbForSegment(string? segment) => segment switch
    {
        "New" or "Add" or "Create" => "New",
        "Edit" or "Modify" => "Edit",
        "AddNew" => "New",
        "Delete" or "DeleteToBin" or "Remove" or "Purge" => "Delete",
        "Preview" or "PrintPreview" => "Preview",
        "Save" or "Post" => "Save",
        _ when segment is not null && segment.StartsWith("Edit", StringComparison.Ordinal) => "Edit",
        _ when segment is not null && segment.StartsWith("Save", StringComparison.Ordinal) => "Save",
        _ when segment is not null && segment.EndsWith("Post", StringComparison.Ordinal) => "Save",
        _ => null
    };

    private List<Button> CollectMainButtons()
    {
        var buttons = new List<Button>();
        CollectButtons(this, buttons);
        return buttons;
    }

    private void ApplyMainButtonStates(IEnumerable<Button> buttons)
    {
        var list = buttons.ToList();
        var saveEnabled = list.Any(button =>
            MainVerbForSegment(PrimarySegment(button)) == "Save" && button.IsEnabled);

        foreach (var button in list)
        {
            var verb = MainVerbForSegment(PrimarySegment(button));
            if (verb is null)
                continue;

            if (_stateHookedButtons.Add(button))
                button.IsEnabledChanged += (_, _) => ApplyMainButtonStates(CollectMainButtons());

            var accentStyle = TryFindResource("VisuAccentButtonStyle") as Style;
            var dangerStyle = TryFindResource("VisuDangerButtonStyle") as Style;
            if (!_stateStyledButtons.Contains(button) &&
                ((accentStyle is not null && StyleChainContains(button.Style, accentStyle)) ||
                 (dangerStyle is not null && StyleChainContains(button.Style, dangerStyle))))
                continue;

            var styleKey = verb switch
            {
                "Save" when button.IsEnabled => "VisuAccentButtonStyle",
                "Edit" when saveEnabled => "VisuAccentButtonStyle",
                "Delete" when button.IsEnabled => "VisuDangerButtonStyle",
                _ => "VisuButtonStyle"
            };
            button.SetResourceReference(StyleProperty, styleKey);
            _stateStyledButtons.Add(button);
        }
    }

    private void ApplyPrimaryButtonConvention()
    {
        try
        {
            var buttons = new List<Button>();
            CollectButtons(this, buttons);
            if (buttons.Count == 0)
                return;

            if (TryFindResource("VisuAccentButtonStyle") is not Style accentStyle)
                return;
            var primaryStyle = TryFindResource("PrimaryButtonStyle") as Style;

            // Respect a window's own accent choice.
            foreach (var button in buttons)
            {
                if (StyleChainContains(button.Style, accentStyle) ||
                    (primaryStyle != null && StyleChainContains(button.Style, primaryStyle)))
                    return;
            }

            foreach (var segment in PrimaryKeySegments)
            {
                var candidate = buttons.FirstOrDefault(b => PrimarySegment(b) == segment);
                if (candidate == null)
                    continue;
                candidate.SetResourceReference(StyleProperty, "VisuAccentButtonStyle");
                if (candidate.MinWidth < VisuId.PrimaryButtonMinWidth)
                    candidate.MinWidth = VisuId.PrimaryButtonMinWidth;
                return;
            }
        }
        catch (Exception exPrimary)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exPrimary, "BaseWin.ApplyPrimaryButtonConvention");
        }
    }

    private static string? PrimarySegment(Button button)
    {
        var key = LocProps.GetKey(button) ?? button.Tag as string;
        if (string.IsNullOrWhiteSpace(key))
        {
            // Buttons named BtnNew/BtnClose must count as existing
            // main actions even when their text is assigned in code.
            var name = button.Name;
            if (name.StartsWith("Btn", StringComparison.Ordinal) && name.Length > 3)
                return name[3..];
            return null;
        }
        var dot = key.LastIndexOf('.');
        return dot >= 0 ? key[(dot + 1)..] : key;
    }

    private static bool StyleChainContains(Style? style, Style target)
    {
        for (var current = style; current != null; current = current.BasedOn)
        {
            if (ReferenceEquals(current, target))
                return true;
        }
        return false;
    }

    private static void CollectButtons(DependencyObject root, List<Button> into)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is not DependencyObject node)
                continue;
            if (node is Button button)
                into.Add(button);
            CollectButtons(node, into);
        }
    }

    // ================================================================
    // BUTTON-MINIMUM CONVENTION (owner directive 2026-12-01,
    // docs/BUTTON_MINIMUM_STUDY.md)
    //
    // A window's action bar carries at most six visible buttons:
    // the essential verbs stay visible and every secondary action
    // moves into one overflow ("More") menu in the same bar. No
    // function is lost — overflow entries invoke the original
    // buttons, so handlers, permissions (enabled state), and
    // visibility rules behave exactly as before. Field and grid
    // affordances (record-navigation arrows, the column chooser,
    // search icons) are not action buttons and never count.
    // ================================================================

    private const int MaxVisibleActionButtons = 6;

    private static readonly string[] EssentialSegmentPriority =
    {
        "Post", "Save", "New", "Add", "Create", "Delete", "Print",
        "Collect", "Approve", "Close", "Cancel", "OK", "Refresh",
        "Search", "Edit", "Open"
    };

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
                // Escape closes a window; it must never trigger an OK/save action.
                if (!buttons.Any(button => button.IsCancel)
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

                var actionBar = new StackPanel
                {
                    Orientation = Orientation.Horizontal
                };
                FlowAlign.End(actionBar);
                actionBar.Children.Add(close);

                var footer = new Border
                {
                    Child = actionBar,
                    BorderThickness = new Thickness(0, 1, 0, 0),
                    Padding = new Thickness(8, 6, 8, 6)
                };
                footer.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
                footer.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");

                var root = new Grid();
                root.RowDefinitions.Add(new RowDefinition
                {
                    Height = new GridLength(1, GridUnitType.Star)
                });
                root.RowDefinitions.Add(new RowDefinition
                {
                    Height = GridLength.Auto
                });
                Grid.SetRow(content, 0);
                Grid.SetRow(footer, 1);
                root.Children.Add(content);
                root.Children.Add(footer);
                Content = root;
            }
            finally
            {
                _ensuringCloseBar = false;
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(
                ErrorCodes.WindowOperationFailed,
                ex,
                "BaseWin.EnsureBottomCloseBar");
        }
    }

    private static bool IsCloseAction(Button button)
    {
        if (button.Visibility != Visibility.Visible)
            return false;

        var segment = PrimarySegment(button);
        if (segment is "Close" or "Cancel" or "OK")
            return true;

        return button.Name is "BtnClose" or "CloseBtn" or "BtnCancel" or "BtnOk";
    }

    private void MinimizePanel(Panel panel)
    {
        var actions = new List<Button>();
        foreach (var child in panel.Children)
        {
            if (child is Button button && IsActionButton(button))
                actions.Add(button);
        }
        if (actions.Count <= MaxVisibleActionButtons)
            return;

        var declared = EssentialActionKeys;
        var ranked = actions
            .OrderBy(b => EssentialRank(b, declared))
            .ThenBy(b => actions.IndexOf(b))
            .ToList();
        // Five essentials stay visible; the sixth visible slot is
        // the overflow button itself.
        var keep = new HashSet<Button>(ranked.Take(MaxVisibleActionButtons - 1));
        var overflow = actions.Where(b => !keep.Contains(b)).ToList();
        if (overflow.Count == 0)
            return;

        var more = new Button
        {
            Content = T("Common.More"),
            Tag = "Common.More",
            MinWidth = VisuId.ButtonMinWidth,
            MinHeight = VisuId.ControlHeight,
            Margin = new Thickness(8, 0, 0, 0),
            Padding = new Thickness(14, 0, 14, 0)
        };
        more.SetResourceReference(StyleProperty, "VisuButtonStyle");

        var entries = new List<(Button, MenuItem)>();
        var menu = new ContextMenu { FlowDirection = FlowDirection };
        foreach (var source in overflow)
        {
            var item = new MenuItem
            {
                Header = source.Content as string ?? ActionKey(source) ?? string.Empty,
                ToolTip = source.ToolTip
            };
            var captured = source;
            item.Click += (_, _) => InvokeOverflowAction(captured);
            menu.Items.Add(item);
            entries.Add((source, item));
        }
        menu.Opened += (_, _) => RefreshOverflowEntries(entries);
        more.ContextMenu = menu;
        more.Click += (_, _) =>
        {
            menu.PlacementTarget = more;
            menu.IsOpen = true;
        };

        foreach (var source in overflow)
            panel.Children.Remove(source);
        panel.Children.Add(more);
        _overflowMenus.Add((more, entries));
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
            if (source.Content is string text)
                item.Header = text;
        }
    }

    private void RelocalizeOverflowMenus()
    {
        foreach (var (more, entries) in _overflowMenus)
        {
            more.Content = T("Common.More");
            RefreshOverflowEntries(entries);
        }
    }

    private static int EssentialRank(Button button, string[]? declared)
    {
        var key = ActionKey(button);
        if (key == null)
            return int.MaxValue;
        if (declared != null)
        {
            var declaredIndex = Array.IndexOf(declared, key);
            if (declaredIndex >= 0)
                return declaredIndex;
        }
        var segment = PrimarySegment(button);
        var index = segment == null ? -1 : Array.IndexOf(EssentialSegmentPriority, segment);
        return index >= 0 ? 100 + index : 1000;
    }

    private static string? ActionKey(Button button)
        => LocProps.GetKey(button) ?? button.Tag as string;

    private static bool IsActionButton(Button button)
    {
        var key = ActionKey(button);
        if (string.IsNullOrWhiteSpace(key))
            return false;
        // Field/grid affordances, never action-bar verbs: record
        // navigation arrows, the column chooser, and search icons.
        if (key.StartsWith("RecordNavigation.", StringComparison.Ordinal))
            return false;
        if (key is "Common.First" or "Common.Last" or "Common.Columns" or "Common.More")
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

    /// <summary>
    /// First-open placement for ordinary work windows: preserve the
    /// window's declared width, center it horizontally over the shell,
    /// and use the vertical workspace between the shell ribbon and its
    /// first status bar. A saved per-user geometry remains an explicit
    /// user override and is not replaced by this default.
    /// </summary>
    private void ClampToWorkArea()
    {
        try
        {
            if (WindowState != WindowState.Normal)
                return;

            var width = ActualWidth > 0 ? ActualWidth : Width;
            if (!double.IsFinite(width) || width <= 0)
                width = Math.Max(MinWidth, 800);

            if (Owner is Window owner &&
                owner.IsVisible &&
                TryGetShellWorkspace(owner, out var centerX, out var workspaceTop, out var workspaceHeight))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Height = Math.Max(MinHeight, workspaceHeight);
                Left = centerX - (width / 2.0);
                Top = workspaceTop;
                return;
            }

            // Defensive fallback for a work window opened before the shell
            // visual tree is available. Keep its width and center it on the
            // current work area; normal ribbon-launched windows use the
            // measured shell workspace above.
            var area = SystemParameters.WorkArea;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Height = Math.Max(MinHeight, area.Height);
            Left = area.Left + ((area.Width - width) / 2.0);
            Top = area.Top;
        }
        catch (Exception exClamp)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exClamp, "BaseWin.ClampToWorkArea");
        }
    }

    private static bool TryGetShellWorkspace(
        Window owner,
        out double centerX,
        out double workspaceTop,
        out double workspaceHeight)
    {
        centerX = 0;
        workspaceTop = 0;
        workspaceHeight = 0;

        var ribbon = FindVisualChildren<FrameworkElement>(owner)
            .FirstOrDefault(element => element.Name == "RibbonControl");
        var statusBar = FindVisualChildren<FrameworkElement>(owner)
            .FirstOrDefault(element => element.Name == "MainStatusBar");
        if (ribbon is null || statusBar is null ||
            ribbon.ActualHeight <= 0 || owner.ActualWidth <= 0)
            return false;

        try
        {
            var ribbonBottomInOwner = ribbon.TransformToAncestor(owner)
                .Transform(new Point(0, ribbon.ActualHeight));
            var statusTopInOwner = statusBar.TransformToAncestor(owner)
                .Transform(new Point(0, 0));
            var ownerCenterInOwner = new Point(owner.ActualWidth / 2.0, 0);

            var fromDevice = PresentationSource.FromVisual(owner)?
                .CompositionTarget?.TransformFromDevice ?? Matrix.Identity;

            var ribbonBottomOnScreen = fromDevice.Transform(owner.PointToScreen(ribbonBottomInOwner));
            var statusTopOnScreen = fromDevice.Transform(owner.PointToScreen(statusTopInOwner));
            var ownerCenterOnScreen = fromDevice.Transform(owner.PointToScreen(ownerCenterInOwner));

            var availableHeight = statusTopOnScreen.Y - ribbonBottomOnScreen.Y;
            if (!double.IsFinite(availableHeight) || availableHeight <= 0)
                return false;

            centerX = ownerCenterOnScreen.X;
            workspaceTop = ribbonBottomOnScreen.Y;
            workspaceHeight = availableHeight;
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// Applies the window's claimed schedule tint (see
    /// <see cref="ScheduleTintName"/>) by overriding the alternate-row brush
    /// in this window's own resources. Every DataGrid in the window resolves
    /// TableAlternateRowBrush through DynamicResource, so all of the window's
    /// schedules share the tint and no other window is affected.
    /// </summary>
    private void ApplyScheduleTint()
    {
        try
        {
            if (ScheduleTintName is { Length: > 0 } name &&
                TryFindResource($"ScheduleTint{name}Brush") is Brush tint)
            {
                Resources["TableAlternateRowBrush"] = tint;
                ShouTech.App.Interaction.DataGridTableBehavior.RefreshScheduleFills(this);
            }
        }
        catch (Exception exTint)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exTint, "BaseWin.ApplyScheduleTint");
        }
    }

    private void HookLanguageChanged()
    {
        var loc = LocSvc;
        if (loc == null || _langHandler != null)
            return;

        _langHandler = (_, _) => Dispatcher.BeginInvoke(new Action(() =>
        {
            ApplyFlowDirection();
            if (!_applyWorkWindowBehavior)
                UiLoczr.ApplyToWindow(this);
            ApplyFormLabelStyles();
            ApplyCompactFields();
            UiScaleSvc.ApplyWindow(this);
            ApplyLocalizedText();
            ApplyFieldLabelContract();
            ApplyAutomationNames(this);
            RelocalizeOverflowMenus();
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
        if (!_applyWorkWindowBehavior || _geometryWired || !PersistGeometry)
            return;

        _geometryWired = true;
        _geometryRestored = WinPref.RestoreGeometry(this, GeometryScope());
        if (OpenMaximized)
        {
            ResizeMode = System.Windows.ResizeMode.CanResize;
            WindowState = System.Windows.WindowState.Maximized;
        }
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
        OperationStatusContext.ReleaseWindow(this);

        // Child forms must return activation to the shell instead of leaving
        // the entire ERP window group behind unrelated desktop applications.
        WindowActivator.RestoreOwnerAfterClose(this);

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
