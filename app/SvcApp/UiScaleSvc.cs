using System;
using System.Globalization;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Controls.Ribbon;
using ShouTech.App.Configuration;
using ShouTech.Domain;

namespace ShouTech.App.Services;

/// <summary>Safe ancestor walk (owner defect 2026-12-25, SYS-0002):
/// right-clicking item text makes e.OriginalSource a Documents.Run,
/// which is a ContentElement, not a Visual — VisualTreeHelper.GetParent
/// throws on it. ContentElements climb the logical tree to their host
/// TextBlock, Visuals climb the visual tree, and a Visual with no
/// visual parent falls back to its logical parent. Every ancestor
/// walk in the program goes through here; direct
/// VisualTreeHelper.GetParent calls are banned by guard test.</summary>
public static class WpfTree
{
    public static DependencyObject? ParentOf(DependencyObject? node) => node switch
    {
        null => null,
        Visual or System.Windows.Media.Media3D.Visual3D =>
            VisualTreeHelper.GetParent(node) ?? LogicalTreeHelper.GetParent(node),
        _ => LogicalTreeHelper.GetParent(node)
    };

    /// <summary>Visual children, empty for non-visual nodes
    /// (RowDefinition, Run and other ContentElements reached via
    /// the logical tree): VisualTreeHelper.GetChildrenCount
    /// throws on them and aborted the whole scaling pass.</summary>
    public static IEnumerable<DependencyObject> VisualChildren(
        DependencyObject? node)
    {
        if (node is not (Visual or System.Windows.Media.Media3D.Visual3D))
            yield break;
        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
            yield return VisualTreeHelper.GetChild(node, i);
    }
}

public static class UiScaleMetrics
{
    public static double ClampFont(double value, double fallback = 11)
        => double.IsFinite(value) ? Math.Clamp(value, 10, 20) : fallback;

    // Owner central rule 2026-12-25 (final correction, supersedes
    // the brief 28/25): single-line fields are 24 in Arabic and
    // 22 in other languages at the 11pt base; table rows/headers
    // are 22 at the 11pt bold base in every language (owner
    // 2026-12-26, barcode-print grid),
    // growing dynamically with a larger font; UiScaleSvc also
    // measures the real text/font/language and takes the larger,
    // so taller glyphs grow the field instead of clipping.
    // Vertical padding stays zero so the whole height is text room.
    public const double ArabicFieldHeight = 24;
    public const double NonArabicFieldHeight = 22;

    public static double FieldHeight(double fontSize)
        => FieldHeight(fontSize, arabic: false);

    /// <summary>Table row height: 22 at the 11pt bold base in
    /// every language (owner 2026-12-26), growing with a larger
    /// grid font so text is never clipped.</summary>
    public const double GridRowBaseHeight = 22;

    public static double GridRowHeight(double fontSize)
        => GridRowHeight(fontSize, arabic: false);

    public static double GridRowHeight(double fontSize, bool arabic)
    {
        var font = ClampFont(fontSize);
        var dynamic = Math.Ceiling(GridRowBaseHeight
            + (font - 11) * (arabic ? 1.6 : 1.35));
        return Math.Max(dynamic, GridRowBaseHeight);
    }

    /// <summary>Table header height: same 22 base at 11pt bold
    /// as rows (owner 2026-12-26).</summary>
    public static double GridHeaderHeight(double fontSize, bool arabic)
        => GridRowHeight(fontSize, arabic);

    public static double MultilineFieldHeight(double fontSize)
        => Math.Clamp(Math.Max(36, FieldHeight(fontSize) + 14), 36, 80);

    public static double GridHeaderHeight(double fontSize)
        => GridRowHeight(fontSize, arabic: false);

    /// <summary>Menu-bar (ribbon tab caption) font. Default is
    /// ribbon + 3 (14 over an 11pt ribbon, owner 2026-12-25 — the
    /// menu bar read smaller than the ribbon), but an explicit
    /// Options -> Font menu-bar size wins exactly, smaller or
    /// larger (owner 2026-12-26: 14 read too large and could not
    /// be reduced alone from Options).</summary>
    public static double MenuBarFontSize(double ribbonFont, double? menuFont)
        => menuFont.HasValue
            ? ClampFont(menuFont.Value)
            : Math.Clamp(ClampFont(ribbonFont) + 3, 10, 20);

    public static double ButtonHeight(double fontSize, bool arabic = false)
        => FieldHeight(fontSize, arabic);

    /// <summary>Dynamic field height (owner 2026-12-25): suits the
    /// text inside, from font size and language — Arabic glyphs
    /// carry taller ascenders/descenders, so their line factor is
    /// larger. 24 Arabic / 22 other at 11pt, growing with the font;
    /// UiScaleSvc additionally measures the real font and takes
    /// the larger, so a taller font family grows the field too.
    /// This is a minimum: content may always grow past it.</summary>
    public static double FieldHeight(double fontSize, bool arabic)
    {
        var font = ClampFont(fontSize);
        var dynamic = arabic
            ? Math.Ceiling(ArabicFieldHeight + (font - 11) * 1.6)
            : Math.Ceiling(NonArabicFieldHeight + (font - 11) * 1.35);
        return Math.Max(dynamic,
            arabic ? ArabicFieldHeight : NonArabicFieldHeight);
    }
}

public static class UiScaleSvc
{
    // Real text measurement (owner 2026-12-25): field height suits
    // the text inside. A sample carrying the tallest Arabic and
    // Latin glyphs is measured in the control's own font family,
    // weight and size; the field minimum is that line height plus
    // its border, vertical padding and a small breathing room.
    // Cached per font/language so central passes stay cheap.
    private static readonly Dictionary<string, double> MeasureCache = new();

    private const string ArabicSample =
        "\u0623\u0625\u0622\u0627\u0628\u0629\u062C\u062D\u062E\u062F\u0630\u0631\u0632\u0633\u0634\u0635\u0636\u0637\u0638\u0639\u063A\u0641\u0642\u0643\u0644\u0645\u0646\u0647\u0648\u064A\u0629\u0624\u0626\u0621 AgjpqyQ0123456789";
    private const string LatinSample = "AgjpqyQ\u00C7\u011E\u0130\u015E0123456789";

    public static double MeasuredTextHeight(
        Control control, double fontSize, bool arabic, double breathing)
    {
        var extra = breathing
            + control.Padding.Top + control.Padding.Bottom
            + control.BorderThickness.Top + control.BorderThickness.Bottom;
        return MeasuredTextHeight(control.FontFamily, control.FontStyle,
            control.FontWeight, control.FontStretch, fontSize, arabic, extra);
    }

    public static double MeasuredTextHeight(
        FontFamily? family, FontStyle style, FontWeight weight,
        FontStretch stretch, double fontSize, bool arabic, double breathing)
    {
        var font = UiScaleMetrics.ClampFont(fontSize);
        var key = string.Join("|", family?.Source ?? "", style, weight,
            stretch, font, arabic, breathing);
        lock (MeasureCache)
        {
            if (MeasureCache.TryGetValue(key, out var cached))
                return cached;
        }
        double measured;
        try
        {
            var typeface = new Typeface(
                family ?? new FontFamily("Segoe UI"), style, weight, stretch);
            var text = new FormattedText(
                arabic ? ArabicSample : LatinSample,
                CultureInfo.GetCultureInfo(arabic ? "ar" : "en"),
                arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                typeface, font, Brushes.Black, 1.0);
            measured = Math.Ceiling(text.Height + breathing);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex,
                "UiScaleSvc.MeasuredTextHeight");
            measured = UiScaleMetrics.FieldHeight(font, arabic);
        }
        var result = Math.Clamp(measured, 20, 72);
        lock (MeasureCache)
            MeasureCache[key] = result;
        return result;
    }

    public static void ApplyToAllOpenWindows(UsrPref preferences)
    {
        var app = System.Windows.Application.Current;
        if (app == null)
            return;

        foreach (Window window in app.Windows)
            ApplyWindow(window, preferences);
    }

    public static void ApplyWindow(Window window)
    {
        if (window == null || IsPosTouchWindow(window))
            return;

        try
        {
            ApplyWindow(window, UsrPref.Load());
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "UiScaleSvc.LoadPreferences");
            ApplyWindow(window, new UsrPref());
        }
    }

    public static void ApplyWindow(Window window, UsrPref preferences)
    {
        if (window == null || preferences == null || IsPosTouchWindow(window))
            return;

        try
        {
            var sizes = preferences.FontSizes ?? new UiFontSizes();
            var arabic = ShellContext.LanguageCode.StartsWith(
                "ar", StringComparison.OrdinalIgnoreCase);
            var global = UiScaleMetrics.ClampFont(preferences.FontSize);
            // The menu-bar captions bind DynamicResource
            // MenuFontSize (ShRibn/MWin styles); publish the
            // effective preference centrally so every caption —
            // including tabs created after this pass — follows
            // Options -> Font at once, not the theme default 14.
            var menuBarFont = UiScaleMetrics.MenuBarFontSize(
                sizes.GetValue(UiFontScope.Ribbon, global), sizes.Menus);
            var appResources = System.Windows.Application.Current?.Resources;
            if (appResources != null)
                appResources["MenuFontSize"] = menuBarFont;
            // Stage 11: startup dialogs (company/login/language) stay
            // compact Al-Ameen-like at the 11pt base scale so fields
            // and buttons are fully visible on small screens/scaling;
            // a larger Options font still governs working windows.
            if (window.GetType().Name is "ComWin" or "LogWin" or "Lang")
                global = Math.Min(global, 11);
            window.FontSize = global;
            if (!string.IsNullOrWhiteSpace(preferences.FontFamily))
                window.FontFamily = new FontFamily(preferences.FontFamily);

            var pending = new Stack<DependencyObject>();
            var seen = new HashSet<DependencyObject>();
            pending.Push(window);
            while (pending.Count > 0)
            {
                var node = pending.Pop();
                if (!seen.Add(node))
                    continue;
                var parent = WpfTree.ParentOf(node);
                if (node is FrameworkElement owner && owner.ContextMenu is ContextMenu contextMenu)
                    ApplyMenuItems(contextMenu.Items, sizes.GetValue(UiFontScope.Menus, global));

                if (node is DataGrid grid)
                {
                    var gridFont = sizes.GetValue(UiFontScope.GridCells, global);
                    grid.FontSize = gridFont;
                    grid.RowHeight = double.NaN;
                    // Exact central table metric: rows 22 at the
                    // 11pt bold base, scaling with the grid font.
                    grid.MinRowHeight =
                        UiScaleMetrics.GridRowHeight(gridFont, arabic);
                    grid.ColumnHeaderHeight = double.NaN;
                }
                else if (node is DataGridColumnHeader header)
                {
                    var headerFont = sizes.GetValue(UiFontScope.GridHeaders, global);
                    header.FontSize = headerFont;
                    header.Padding = new Thickness(3, 0, 3, 0);
                    header.MinHeight =
                        UiScaleMetrics.GridHeaderHeight(headerFont, arabic);
                }
                else if (node is FrameworkElement element)
                {
                    ApplyElement(element, parent, sizes, global, arabic);
                }

                // Logical + visual: fields on unselected tabs
                // have no visual tree yet, but their measured
                // height (24 Arabic / 22 other at 11pt, dynamic
                // with font/language) must be set before the tab
                // is first shown, not after. Combo/list/tree
                // items and menus are data, not fields; a grid's
                // visual children still walk so its column
                // headers get the same measured height.
                if (node is not (ComboBox or ListBox or TreeView
                    or Menu or ContextMenu))
                {
                    if (node is not DataGrid)
                        foreach (var child in
                            LogicalTreeHelper.GetChildren(node))
                            if (child is DependencyObject dependency)
                                pending.Push(dependency);
                    foreach (var visualChild in WpfTree.VisualChildren(node))
                        pending.Push(visualChild);
                }
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "UiScaleSvc.ApplyWindow");
        }
    }

    private static void ApplyElement(
        FrameworkElement element,
        DependencyObject? parent,
        UiFontSizes sizes,
        double global,
        bool arabic)
    {
        if (element is Window)
            return;

        if (element is Ribbon or ToolBar)
        {
            element.SetValue(Control.FontSizeProperty, sizes.GetValue(UiFontScope.Ribbon, global));
            return;
        }

        if (IsInsideRibbon(element) || IsInsideToolBar(element))
        {
            var ribbonFont = sizes.GetValue(UiFontScope.Ribbon, global);
            // Menu-bar captions (ribbon tab headers and their text)
            // keep the larger menu font; flattening every ribbon
            // element to the command font made the menu bar smaller
            // than the ribbon (owner 2026-12-25).
            if (element is RibbonTabHeader or RibbonTab
                || FindAncestorRibbonTabHeader(element) != null)
            {
                var menuFont = UiScaleMetrics.MenuBarFontSize(
                    ribbonFont, sizes.Menus);
                if (element is Control menuControl)
                    menuControl.FontSize = menuFont;
                else if (element is TextBlock menuText)
                    menuText.FontSize = menuFont;
                return;
            }
            if (element is ButtonBase ribbonButton &&
                element is not CheckBox && element is not RadioButton)
            {
                ribbonButton.FontSize = ribbonFont;
                ribbonButton.MinHeight = UiScaleMetrics.ButtonHeight(ribbonFont, arabic);
                ribbonButton.Padding = new Thickness(5, 1, 5, 1);
            }
            else if (element is Control ribbonControl)
                ribbonControl.FontSize = ribbonFont;
            else if (element is TextBlock ribbonText)
                ribbonText.FontSize = ribbonFont;
            return;
        }

        if (element is DataGridCell cell)
        {
            var grid = FindAncestorDataGrid(cell);
            var font = grid?.FontSize ?? sizes.GetValue(UiFontScope.GridCells, global);
            cell.FontSize = font;
            cell.Padding = new Thickness(2, 0, 2, 0);
            return;
        }

        var parentGrid = FindAncestorDataGrid(element);
        if (parentGrid != null &&
            (element is TextBox or ComboBox or DatePicker or PasswordBox))
        {
            if (element is Control gridEditor)
            {
                gridEditor.FontSize = parentGrid.FontSize;
                gridEditor.Padding = new Thickness(1, 0, 1, 0);
            }
            element.Height = parentGrid.MinRowHeight;
            element.MinHeight = UiScaleMetrics.GridRowHeight(parentGrid.FontSize, arabic);
            element.Margin = new Thickness(0);
            return;
        }

        if (element is TextBox or ComboBox or DatePicker or PasswordBox)
        {
            var scopedFont = sizes.GetValue(UiFontScope.Fields, global);
            // A deliberately larger field font (grand total) keeps
            // its size and drives a taller dynamic height.
            var font = element is Control sized
                && sized.FontWeight.ToOpenTypeWeight()
                    >= FontWeights.SemiBold.ToOpenTypeWeight()
                ? Math.Max(scopedFont, UiScaleMetrics.ClampFont(sized.FontSize, scopedFont))
                : scopedFont;
            if (element is Control field)
            {
                field.FontSize = font;
                field.Padding = new Thickness(2, 0, 2, 0);
                field.VerticalContentAlignment = VerticalAlignment.Center;
            }
            var multiline = element is TextBox textBox && textBox.AcceptsReturn;
            if (multiline)
            {
                var floor = UiScaleMetrics.FieldHeight(font, arabic) + 18;
                var currentHeight = double.IsFinite(element.Height) ? element.Height : floor;
                element.MinHeight = floor;
                element.Height = Math.Max(currentHeight, floor);
            }
            else if (element is Control measured)
            {
                // Dynamic minimum measured from the real font and
                // language (owner 2026-12-25), exact so a language
                // or font change re-suits the height both ways.
                // No fixed Height: content grows past the minimum.
                element.ClearValue(FrameworkElement.HeightProperty);
                element.MinHeight = Math.Max(
                    UiScaleMetrics.FieldHeight(font, arabic),
                    MeasuredTextHeight(measured, font, arabic, breathing: 2));
            }
            element.Margin = TightVerticalMargin(element.Margin);
            return;
        }

        if (element is Label formLabel && IsFieldLabel(formLabel, parent))
        {
            formLabel.FontSize = sizes.GetValue(UiFontScope.FieldLabels, global);
            formLabel.VerticalAlignment = VerticalAlignment.Center;
            formLabel.VerticalContentAlignment = VerticalAlignment.Center;
            formLabel.MinHeight = Math.Max(
                UiScaleMetrics.FieldHeight(
                    sizes.GetValue(UiFontScope.FieldLabels, global), arabic),
                MeasuredTextHeight(formLabel,
                    sizes.GetValue(UiFontScope.FieldLabels, global), arabic, breathing: 2));
            formLabel.Margin = new Thickness(2, 0, 2, 0);
            return;
        }

        if (element is TextBlock label && IsFieldLabel(label, parent))
        {
            label.FontSize = sizes.GetValue(UiFontScope.FieldLabels, global);
            label.VerticalAlignment = VerticalAlignment.Center;
            label.MinHeight = Math.Max(
                UiScaleMetrics.FieldHeight(
                    sizes.GetValue(UiFontScope.FieldLabels, global), arabic),
                MeasuredTextHeight(label.FontFamily, label.FontStyle,
                    label.FontWeight, label.FontStretch,
                    sizes.GetValue(UiFontScope.FieldLabels, global), arabic, breathing: 2));
            label.Margin = new Thickness(2, 0, 2, 0);
            return;
        }

        if (element is ButtonBase button && element is not CheckBox && element is not RadioButton)
        {
            // Fixed-size image buttons (the floating recycle bin)
            // keep their declared bounds; forcing the compact text
            // button height clipped the bin image to its top strip.
            if (string.Equals(element.Tag as string, "FixedSizeButton", StringComparison.Ordinal))
                return;
            // Never crush declared geometry: local Height/Padding here
            // beat every style and clipped wrapped Arabic card text
            // (DatWin top buttons, owner 2026-12-18). Scale sets the
            // font and a MinHeight floor only; content grows taller.
            if (button.TemplatedParent != null)
                return;
            var font = sizes.GetValue(UiFontScope.Buttons, global);
            button.FontSize = font;
            button.Margin = TightVerticalMargin(button.Margin);
            button.MinHeight = Math.Max(
                double.IsFinite(button.MinHeight) ? button.MinHeight : 0,
                Math.Max(UiScaleMetrics.ButtonHeight(font, arabic),
                    MeasuredTextHeight(button, font, arabic, breathing: 2)));
            return;
        }

        if (element is MenuItem menuItem)
        {
            menuItem.FontSize = sizes.GetValue(UiFontScope.Menus, global);
            menuItem.Padding = new Thickness(6, 2, 6, 2);
            return;
        }

        if (element is StatusBar statusBar)
        {
            statusBar.FontSize = sizes.GetValue(UiFontScope.StatusBar, global);
            return;
        }

        if (element is TextBlock textBlock)
        {
            var columnHeader = FindAncestorColumnHeader(textBlock);
            if (columnHeader != null)
            {
                textBlock.FontSize = columnHeader.FontSize;
                return;
            }

            var dataGrid = FindAncestorDataGrid(textBlock);
            if (dataGrid != null)
            {
                textBlock.FontSize = dataGrid.FontSize;
                return;
            }
            if (IsInsideStatusBar(textBlock))
            {
                textBlock.FontSize = sizes.GetValue(UiFontScope.StatusBar, global);
                return;
            }
            // Display text (flip-clock digits, splash/heading numerals)
            // keeps its designed size: flattening it to the body font
            // made the MWin clock weak and clipped (Stage 11 defect).
            if (textBlock.FontSize >= 18 && textBlock.FontSize > global)
                return;
            if (textBlock.Name.Contains("Title", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(textBlock.Tag as string, "WindowTitle", StringComparison.Ordinal))
            {
                textBlock.FontSize = sizes.GetValue(UiFontScope.WindowTitles, global);
                return;
            }

            textBlock.FontSize = global;
            return;
        }

        if (element is Control generalControl)
            generalControl.FontSize = global;
    }

    private static void ApplyMenuItems(ItemCollection items, double fontSize)
    {
        foreach (var item in items)
        {
            if (item is not MenuItem menuItem)
                continue;

            menuItem.FontSize = fontSize;
            menuItem.Padding = new Thickness(6, 2, 6, 2);
            ApplyMenuItems(menuItem.Items, fontSize);
        }
    }

    private static bool IsFieldLabel(FrameworkElement label, DependencyObject? parent)
    {
        if (parent is not Grid grid)
            return false;

        var row = Grid.GetRow(label);
        var column = Grid.GetColumn(label);
        return grid.Children.OfType<UIElement>().Any(candidate =>
            !ReferenceEquals(candidate, label) &&
            Grid.GetRow(candidate) == row &&
            Grid.GetColumn(candidate) > column &&
            ContainsField(candidate));
    }

    private static bool ContainsField(DependencyObject root)
    {
        if (root is TextBox or ComboBox or DatePicker or PasswordBox)
            return true;

        foreach (var child in WpfTree.VisualChildren(root))
            if (ContainsField(child))
                return true;
        return false;
    }

    private static DataGridColumnHeader? FindAncestorColumnHeader(DependencyObject node)
    {
        for (var current = WpfTree.ParentOf(node); current != null;
             current = WpfTree.ParentOf(current))
            if (current is DataGridColumnHeader header)
                return header;
        return null;
    }

    private static DataGrid? FindAncestorDataGrid(DependencyObject node)
    {
        for (var current = WpfTree.ParentOf(node); current != null;
             current = WpfTree.ParentOf(current))
            if (current is DataGrid grid)
                return grid;
        return null;
    }

    private static RibbonTabHeader? FindAncestorRibbonTabHeader(DependencyObject node)
    {
        static DependencyObject? ParentOf(DependencyObject n) =>
            n is Visual
                ? VisualTreeHelper.GetParent(n) ?? LogicalTreeHelper.GetParent(n)
                : LogicalTreeHelper.GetParent(n);
        for (var current = ParentOf(node); current != null;
             current = ParentOf(current))
            if (current is RibbonTabHeader header)
                return header;
        return null;
    }

    private static bool IsInsideRibbon(DependencyObject node)
    {
        for (var current = WpfTree.ParentOf(node); current != null;
             current = WpfTree.ParentOf(current))
            if (current is Ribbon)
                return true;
        return false;
    }

    private static bool IsInsideToolBar(DependencyObject node)
    {
        for (var current = WpfTree.ParentOf(node); current != null;
             current = WpfTree.ParentOf(current))
            if (current is ToolBar)
                return true;
        return false;
    }

    private static bool IsInsideStatusBar(DependencyObject node)
    {
        for (var current = WpfTree.ParentOf(node); current != null;
             current = WpfTree.ParentOf(current))
            if (current is StatusBar)
                return true;
        return false;
    }

    private static Thickness TightVerticalMargin(Thickness current)
        => new(current.Left, 1, current.Right, 1);

    private static bool IsPosTouchWindow(Window window)
        => window.GetType().Name is "PosWin" or "PosCheckoutWin";
}
