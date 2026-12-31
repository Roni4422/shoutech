using System;

namespace ShouTech.App.Services;

/// <summary>
/// Central field-label formatting rules shared by every BaseWin form.
/// This helper is UI-free so the formatting contract can be tested
/// without creating a WPF window.
/// </summary>
public static class FldLbl
{
    public const double FormRowGap = 2;
    public const double FormLabelGap = 4;

    public static bool IsFieldLabelText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var trimmed = text.Trim();
        if (trimmed.Length > 60 || trimmed.Contains('\n'))
            return false;

        if (trimmed.Contains(':') &&
            !trimmed.EndsWith(':') &&
            !trimmed.EndsWith(" :", StringComparison.Ordinal))
            return false;

        var last = trimmed.TrimEnd(':', ' ', '：');
        return last.Length > 0 &&
               last[^1] is not ('.' or '?' or '!' or '…' or '%');
    }

    public static string WithColon(string? text, string? languageCode)
    {
        if (!IsFieldLabelText(text))
            return text ?? string.Empty;

        var core = text!.Trim().TrimEnd(':', ' ', '：');
        var french = languageCode?.StartsWith(
            "fr", StringComparison.OrdinalIgnoreCase) == true;
        return french ? core + " :" : core + ":";
    }
}
