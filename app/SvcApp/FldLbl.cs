using System;

namespace ShouTech.App.Services;

/// <summary>
/// Field/label density contract (Man 2026-12-30), pure and
/// WPF-free so the Linux test job can prove it: exactly 2px
/// vertically between field rows, the field name beside its
/// field with one small fixed horizontal gap ending in a colon,
/// label columns measured from the longest actually visible
/// label. BaseWin's central pass is the only consumer that
/// touches controls; windows never declare their own spacing.
/// </summary>
public static class FldLbl
{
    // Field/label density (Man 2026-12-30): exactly 2px vertically
    // between field rows (vertical only, never a horizontal rule),
    // the field name beside its field with one small fixed
    // horizontal gap, ending in a colon. These are the one central
    // numbers; windows never declare their own row/label spacing.
    public const double FormRowGap = 2;
    public const double FormLabelGap = 4;

    /// <summary>Label column width for a form group: the longest
    /// actually visible label plus the fixed label gap. No floor:
    /// a 72px minimum under a 30px label is exactly the wasted
    /// space that pushed names away from their fields. The cap
    /// only stops a pathological label from eating the field
    /// column; such a label wraps inside the column instead of
    /// clipping.</summary>
    public static double LabelColumnWidth(double longestVisibleLabelWidth)
        => Math.Clamp(
            Math.Ceiling(Math.Max(0, longestVisibleLabelWidth))
                + FormLabelGap,
            FormLabelGap, 200);

    /// <summary>True when a text reads as a field name that takes
    /// the colon: short, one line, not a sentence/prompt/value.
    /// Headings, hints, statuses and totals-with-values are not
    /// field names and never gain a colon.</summary>
    public static bool IsFieldLabelText(string? text)
{
        if (string.IsNullOrWhiteSpace(text))
            return false;
        var trimmed = text.Trim();
        if (trimmed.Length > 60 ||
            trimmed.Contains('\n') ||
            trimmed.Contains(':') && !trimmed.EndsWith(':') &&
            !trimmed.EndsWith(" :", StringComparison.Ordinal))
            return false;
        var last = trimmed.TrimEnd(':', ' ', '：');
        return last.Length > 0 &&
               last[^1] is not ('.' or '?' or '!' or '…' or '%');
}

/// <summary>The one colon formatter for field labels in all
/// four languages: colon at the very end of the text, French
/// with its typographic space before it (the Fr catalog
/// already writes "Note :"), idempotent — an existing colon,
/// repeated colons or trailing spaces never double.</summary>
public static string WithColon(string? text, string? languageCode)
{
    if (!IsFieldLabelText(text))
        return text ?? string.Empty;
    var core = text!.Trim().TrimEnd(':', ' ', '：');
    var french = languageCode is not null &&
        languageCode.StartsWith("fr", StringComparison.OrdinalIgnoreCase);
    return french ? core + " :" : core + ":";
}
}
