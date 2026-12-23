using System;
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

public static class UiScaleMetrics
{
    public static double ClampFont(double value, double fallback = 11)
        => double.IsFinite(value) ? Math.Clamp(value, 10, 20) : fallback;

    public static double FieldHeight(double fontSize)
        => Math.Clamp(Math.Ceiling(ClampFont(fontSize) * 1.35 + 7.15), 20, 35);

    public static double GridRowHeight(double fontSize)
        => Math.Clamp(Math.Ceiling(ClampFont(fontSize) * 1.25 + 6.25), 18, 32);

    /// <summary>Arabic grid rows/editors are 22 (owner 2026-12-18),
    /// never the 20 the 11pt formula yields; a larger user font
    /// still grows the row past 22.</summary>
    public static double GridRowHeight(double fontSize, bool arabic)
        => arabic ? Math.Max(22, GridRowHeight(fontSize)) : GridRowHeight(fontSize);

    public static double MultilineFieldHeight(double fontSize)
        => Math.Clamp(Math.Max(36, FieldHeight(fontSize) + 14), 36, 80);

    public static double GridHeaderHeight(double fontSize)
        => Math.Clamp(Math.Ceiling(ClampFont(fontSize) * 1.35 + 7.15), 20, 35);

    /// <summary>Owner central rule 2026-12-23: fields/buttons
    /// very close vertically, height only fits the text — Arabic
    /// 24, non-Arabic 22 at the 11pt base, scaling with a larger
    /// user font. Never an enlarged fixed height.</summary>
    public static double ButtonHeight(double fontSize, bool arabic = false)
        => Math.Clamp((arabic ? 24 : 22) * ClampFont(fontSize) / 11.0, 22, 44);

    public static double FieldHeight(double fontSize, bool arabic)
        => arabic
            ? Math.Max(24, FieldHeight(fontSize))
            : Math.Max(22, FieldHeight(fontSize));
}

public static class UiScaleSvc
{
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
            pending.Push(window);
            while (pending.Count > 0)
            {
                var node = pending.Pop();
                var parent = VisualTreeHelper.GetParent(node);
                if (node is FrameworkElement owner && owner.ContextMenu is ContextMenu contextMenu)
                    ApplyMenuItems(contextMenu.Items, sizes.GetValue(UiFontScope.Menus, global));

                if (node is DataGrid grid)
                {
                    var gridFont = sizes.GetValue(UiFontScope.GridCells, global);
                    grid.FontSize = gridFont;
                    grid.RowHeight = double.NaN;
                    grid.MinRowHeight = UiScaleMetrics.GridRowHeight(gridFont, arabic);
                    grid.ColumnHeaderHeight = double.NaN;
                }
                else if (node is DataGridColumnHeader header)
                {
                    var headerFont = sizes.GetValue(UiFontScope.GridHeaders, global);
                    header.FontSize = headerFont;
                    header.Padding = new Thickness(3, 0, 3, 0);
                    header.MinHeight = UiScaleMetrics.GridHeaderHeight(headerFont);
                }
                else if (node is FrameworkElement element)
                {
                    ApplyElement(element, parent, sizes, global, arabic);
                }

                var count = VisualTreeHelper.GetChildrenCount(node);
                for (var i = count - 1; i >= 0; i--)
                    pending.Push(VisualTreeHelper.GetChild(node, i));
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
            var font = sizes.GetValue(UiFontScope.Fields, global);
            if (element is Control field)
            {
                field.FontSize = font;
                field.Padding = new Thickness(2, 0, 2, 0);
            }
            var multiline = element is TextBox textBox && textBox.AcceptsReturn;
            if (multiline)
            {
                var currentHeight = double.IsFinite(element.Height) ? element.Height : 36;
                element.Height = Math.Max(currentHeight, UiScaleMetrics.MultilineFieldHeight(font));
            }
            else
            {
                // Floor only: stamping local Height=22 defeated the
                // Arabic FieldHeight=24 window token and clipped
                // Arabic text (owner 2026-12-18).
                element.MinHeight = Math.Max(
                    double.IsFinite(element.MinHeight) ? element.MinHeight : 0,
                    UiScaleMetrics.FieldHeight(font, arabic));
            }
            element.Margin = TightVerticalMargin(element.Margin);
            return;
        }

        if (element is Label formLabel && IsFieldLabel(formLabel, parent))
        {
            formLabel.FontSize = sizes.GetValue(UiFontScope.FieldLabels, global);
            formLabel.Margin = new Thickness(2, 1, 2, 1);
            return;
        }

        if (element is TextBlock label && IsFieldLabel(label, parent))
        {
            label.FontSize = sizes.GetValue(UiFontScope.FieldLabels, global);
            label.Margin = new Thickness(2, 1, 2, 1);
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
                UiScaleMetrics.ButtonHeight(font, arabic));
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

        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
            if (ContainsField(VisualTreeHelper.GetChild(root, i)))
                return true;
        return false;
    }

    private static DataGridColumnHeader? FindAncestorColumnHeader(DependencyObject node)
    {
        for (var current = VisualTreeHelper.GetParent(node); current != null;
             current = VisualTreeHelper.GetParent(current))
            if (current is DataGridColumnHeader header)
                return header;
        return null;
    }

    private static DataGrid? FindAncestorDataGrid(DependencyObject node)
    {
        for (var current = VisualTreeHelper.GetParent(node); current != null;
             current = VisualTreeHelper.GetParent(current))
            if (current is DataGrid grid)
                return grid;
        return null;
    }

    private static bool IsInsideRibbon(DependencyObject node)
    {
        for (var current = VisualTreeHelper.GetParent(node); current != null;
             current = VisualTreeHelper.GetParent(current))
            if (current is Ribbon)
                return true;
        return false;
    }

    private static bool IsInsideToolBar(DependencyObject node)
    {
        for (var current = VisualTreeHelper.GetParent(node); current != null;
             current = VisualTreeHelper.GetParent(current))
            if (current is ToolBar)
                return true;
        return false;
    }

    private static bool IsInsideStatusBar(DependencyObject node)
    {
        for (var current = VisualTreeHelper.GetParent(node); current != null;
             current = VisualTreeHelper.GetParent(current))
            if (current is StatusBar)
                return true;
        return false;
    }

    private static Thickness TightVerticalMargin(Thickness current)
        => new(current.Left, 1, current.Right, 1);

    private static bool IsPosTouchWindow(Window window)
        => window.GetType().Name is "PosWin" or "PosCheckoutWin";
}
