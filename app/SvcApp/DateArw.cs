using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ShouTech.Domain;

namespace ShouTech.App.Services;

/// <summary>
/// Central keyboard-arrow date control (owner directive
/// 2026-12-02): when focus is in a date field, Up/Down step the
/// focused day/month/year segment and Left/Right move between
/// segments, mirrored under RTL. Registered once in App startup
/// as a DatePicker PreviewKeyDown class handler, so every date
/// field in every window inherits it — no per-window wiring.
///
/// Plain arrows only: Ctrl/Alt combinations and Shift+arrows
/// (text selection) keep their meanings, typing digits is
/// untouched, and an open calendar popup keeps its own arrow
/// handling. Segment arithmetic lives in
/// <see cref="DateSeg"/> (pure, headlessly proven).
/// </summary>
public static class DateArw
{
    public static void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        try
        {
            Handle(sender, e);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "DateArw.OnPreviewKeyDown");
        }
    }

    private static void Handle(object sender, KeyEventArgs e)
    {
        var key = e.Key switch
        {
            Key.ImeProcessed => e.ImeProcessedKey,
            Key.System => e.SystemKey,
            _ => e.Key,
        };
        if (key is not (Key.Left or Key.Right or Key.Up or Key.Down))
            return;

        var modifiers = Keyboard.Modifiers;
        if ((modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != 0)
            return;
        if ((modifiers & ModifierKeys.Shift) != 0)
            return;

        if (sender is not DatePicker picker || !picker.IsEnabled || picker.IsDropDownOpen)
            return;

        var textBox = FindTextBox(picker);
        if (textBox == null || textBox.IsReadOnly || !textBox.IsKeyboardFocused)
            return;

        var text = textBox.Text ?? string.Empty;
        var pattern = EffectivePattern(picker, text);
        var spans = DateSeg.Spans(text, pattern);
        var basis = textBox.SelectionLength > 0 ? textBox.SelectionStart : textBox.CaretIndex;
        var index = spans.Count == 3 ? DateSeg.IndexAtCaret(text, basis, pattern) : 0;
        if (index < 0)
            index = 0;

        if (key is Key.Left or Key.Right)
        {
            if (spans.Count != 3)
                return;
            var next = DateSeg.MoveIndex(
                index, key == Key.Right ? 1 : -1,
                picker.FlowDirection == FlowDirection.RightToLeft, spans.Count);
            SelectSegment(textBox, spans[next]);
            e.Handled = true;
            return;
        }

        var delta = key == Key.Up ? 1 : -1;
        DateTime newDate;
        if (picker.SelectedDate is { } selected)
        {
            var kind = spans.Count == 3 ? spans[index].Kind : DateSegKind.Day;
            newDate = DateSeg.Step(selected, kind, delta);
        }
        else if (string.IsNullOrWhiteSpace(text))
        {
            // First arrow on an empty field starts from today.
            newDate = AppClock.Today;
        }
        else
        {
            var kind = spans.Count == 3 ? spans[index].Kind : DateSegKind.Day;
            var baseDate = DateSeg.TryParseDisplayed(text, pattern, out var parsed)
                ? parsed
                : DateSeg.ParseOrClamp(text, pattern, AppClock.Today);
            newDate = DateSeg.Step(baseDate, kind, delta);
        }

        // SetCurrentValue preserves any binding on SelectedDate.
        picker.SetCurrentValue(DatePicker.SelectedDateProperty, newDate);

        var formatted = DateSeg.Format(newDate, pattern);
        if (textBox.Text != formatted && DateSeg.Spans(formatted, pattern).Count == 3)
            textBox.Text = formatted;

        var newSpans = DateSeg.Spans(textBox.Text, pattern);
        if (newSpans.Count == 3)
            SelectSegment(textBox, newSpans[Math.Clamp(index, 0, newSpans.Count - 1)]);

        // The picker may refresh its text after the value change;
        // re-assert the segment highlight once it settles.
        var capturedIndex = index;
        textBox.Dispatcher.BeginInvoke(new Action(() =>
        {
            var settled = DateSeg.Spans(textBox.Text, pattern);
            if (settled.Count == 3 && textBox.IsKeyboardFocused)
                SelectSegment(textBox, settled[Math.Clamp(capturedIndex, 0, settled.Count - 1)]);
        }), DispatcherPriority.Input);

        e.Handled = true;
    }

    /// <summary>
    /// The pattern the field is actually rendering with: the
    /// picker's language culture first, then the Options date
    /// format — whichever parses the shown text back to the
    /// selected date, so arrows always match what the user sees.
    /// </summary>
    private static string EffectivePattern(DatePicker picker, string text)
    {
        string? culturePattern = null;
        try
        {
            culturePattern = picker.Language?.GetSpecificCulture().DateTimeFormat.ShortDatePattern;
        }
        catch (CultureNotFoundException)
        {
            culturePattern = null;
        }

        var optionsPattern = NumFmt.Current.DatePattern;
        foreach (var candidate in new[] { culturePattern, optionsPattern })
        {
            if (string.IsNullOrWhiteSpace(candidate))
                continue;
            if (DateSeg.Spans(text, candidate).Count != 3)
                continue;
            if (picker.SelectedDate is { } selected)
            {
                if (DateSeg.TryParseDisplayed(text, candidate, out var parsed) &&
                    parsed.Date == selected.Date)
                    return candidate;
            }
            else if (DateSeg.TryParseDisplayed(text, candidate, out _))
            {
                return candidate;
            }
        }

        if (!string.IsNullOrWhiteSpace(culturePattern) &&
            DateSeg.Spans(text, culturePattern).Count == 3)
            return culturePattern;
        if (!string.IsNullOrWhiteSpace(optionsPattern))
            return optionsPattern;
        return culturePattern ?? "dd/MM/yyyy";
    }

    private static void SelectSegment(DatePickerTextBox textBox, DateSegSpan span)
    {
        textBox.Focus();
        textBox.Select(span.Start, span.Length);
    }

    private static DatePickerTextBox? FindTextBox(DatePicker picker)
    {
        if (picker.Template?.FindName("PART_TextBox", picker) is DatePickerTextBox part)
            return part;
        return FindDescendant<DatePickerTextBox>(picker);
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
                return match;
            if (FindDescendant<T>(child) is { } nested)
                return nested;
        }
        return null;
    }
}
