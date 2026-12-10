using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace ShouTech.App.Services;

/// <summary>
/// Scroll-to-bottom acceptance gate for the shipped license
/// agreement (owner directive 2026-12-10). Pure logic shared by the
/// in-program EULA viewer and its tests; the installer implements
/// the same rule against the license memo's scroll position.
/// The canonical text is the shipped EULA.txt beside the program —
/// the same file the installer license page shows.
/// </summary>
public static class EulaGate
{
    /// <summary>Separator line between the English and Arabic halves
    /// of the shipped bilingual text.</summary>
    public const string LanguageSeparator =
        "----------------------------------------------------------------";

    /// <summary>
    /// True when the reader has reached the bottom: the visible
    /// viewport ends at (or within <paramref name="tolerance"/> of)
    /// the end of the content, or the whole content fits inside the
    /// viewport so there is nothing to scroll. Non-finite or empty
    /// measurements never count as reached, so a not-yet-laid-out
    /// viewer cannot enable Agree.
    /// </summary>
    public static bool IsAtBottom(
        double verticalOffset, double viewportHeight, double extentHeight,
        double tolerance = 2.0)
    {
        if (!double.IsFinite(verticalOffset) ||
            !double.IsFinite(viewportHeight) ||
            !double.IsFinite(extentHeight) ||
            viewportHeight <= 0 || extentHeight <= 0)
            return false;
        if (extentHeight <= viewportHeight + tolerance)
            return true;
        return verticalOffset + viewportHeight >= extentHeight - tolerance;
    }

    /// <summary>Path of the shipped EULA.txt, or null when absent.</summary>
    public static string? ResolveEulaPath(string baseDirectory)
    {
        if (string.IsNullOrWhiteSpace(baseDirectory))
            return null;
        var path = Path.Combine(baseDirectory, "EULA.txt");
        return File.Exists(path) ? path : null;
    }

    /// <summary>
    /// Orders the bilingual text for the reader: Arabic half first
    /// for an Arabic UI, English half first otherwise. The full text
    /// is always shown; only the order changes. Text without the
    /// separator is returned unchanged.
    /// </summary>
    public static string OrderForLanguage(string text, bool arabicFirst)
    {
        if (string.IsNullOrEmpty(text))
            return text ?? string.Empty;
        var index = text.IndexOf(LanguageSeparator, StringComparison.Ordinal);
        if (index < 0)
            return text;
        var first = text[..index].TrimEnd();
        var second = text[(index + LanguageSeparator.Length)..].TrimStart('\r', '\n');
        if (!arabicFirst || second.Length == 0)
            return text;
        return second.TrimEnd() + Environment.NewLine + Environment.NewLine +
               LanguageSeparator + Environment.NewLine + Environment.NewLine +
               first + Environment.NewLine;
    }

    /// <summary>SHA-256 of the exact agreement text, lower-case hex.
    /// Recorded on Agree so the accepted text is identifiable even
    /// after a later version ships.</summary>
    public static string TextHash(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text ?? string.Empty);
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }
}
