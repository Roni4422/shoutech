using System;
using System.Globalization;
using System.Text;
using System.Linq;
using System.Collections.Generic;

namespace ShouTech.Domain;

/// <summary>
/// The program-wide number/date/time display settings governed by
/// Options -> Numbers, date &amp; time (OPTWIN_SECTIONS §3.2). Pure
/// data: the app layer builds it from UsrPref and installs it as
/// <see cref="NumFmt.Current"/> at startup and on every Options
/// save, so every consumer formats identically — the Options window
/// controls the whole program's figures, not one window's.
/// </summary>
public sealed record NumFmtSettings(
 int QtyDigits,
 int PriceDigits,
 bool GroupThousands,
 bool ShowTrailingZeros,
 bool RoundDisplay,
 string DatePattern,
 string TimePattern,
 int EquivDigits = 5,
 string ThousandsChar = ",",
 bool ZeroAsSymbol = false,
 string ZeroSymbol = "—")
{
 /// <summary>Built-in defaults — identical to the UsrPref
 /// defaults, so behaviour before any Options save follows the
 /// owner's evidenced Options defaults (qty 3, price 3, grouped,
 /// zeros shown, rounded, dd/MM/yyyy, h:mm tt — the states
 /// visible in the owner's reference screenshots; defaults
 /// ruling 2026-11-24).</summary>
 public static NumFmtSettings Defaults { get; } = new(
 QtyDigits: 3,
 PriceDigits: 3,
 GroupThousands: true,
 ShowTrailingZeros: true,
 RoundDisplay: true,
 DatePattern: "dd/MM/yyyy",
 TimePattern: "h:mm tt");
}

/// <summary>
/// Central display formatter. Every printed or shown quantity,
/// price, money amount, percent, date and time of day goes through
/// here with <see cref="Current"/>; explicit-settings overloads
/// exist for the Options live sample and for headless proofs.
/// Culture is always invariant — Western digits are mandatory
/// program-wide (UsrPref.NumberFormat). Amounts stored or posted
/// are never touched: this governs DISPLAY precision only.
/// </summary>
public static class NumFmt
{
 private static NumFmtSettings _current = NumFmtSettings.Defaults;

 /// <summary>The live settings. The app layer replaces this from
 /// UsrPref at startup and on Options save; it is never read from
 /// disk here, so headless consumers (harnesses, print pipeline)
 /// see a stable, testable value.</summary>
 public static NumFmtSettings Current
 {
 get => _current;
 set => _current = value ?? NumFmtSettings.Defaults;
 }

 // ---------------------------------------------------------------
 // Pure cores (explicit settings — the testable surface)
 // ---------------------------------------------------------------

 /// <summary>Formats a value with an explicit digit count and
 /// the settings' grouping / trailing-zero / rounding rules.
 /// Rounding on = round half away from zero to the shown digits;
 /// off = truncate toward zero (the value is shown, never
 /// rounded up).</summary>
 public static string FormatValue(decimal value, int digits, NumFmtSettings settings)
 {
 ArgumentNullException.ThrowIfNull(settings);
 digits = Math.Clamp(digits, 0, 6);
 var v = value;
 if (digits <= 6)
 {
 var factor = 1m;
 for (var i = 0; i < digits; i++) factor *= 10m;
 v = settings.RoundDisplay
 ? Math.Round(v, digits, MidpointRounding.AwayFromZero)
 : Math.Truncate(v * factor) / factor;
 }

 if (v == 0 && settings.ZeroAsSymbol &&
 !string.IsNullOrEmpty(settings.ZeroSymbol))
 return settings.ZeroSymbol;

 var intPart = settings.GroupThousands ? "#,##0" : "0";
 string format;
 if (digits == 0)
 format = intPart;
 else if (settings.ShowTrailingZeros)
 format = intPart + "." + new string('0', digits);
 else
 // Keep at least one fractional digit, trim the rest.
 format = intPart + ".0" + new string('#', digits - 1);
 var text = v.ToString(format, CultureInfo.InvariantCulture);
 // The thousands character is governed by Options -> Numbers
 // (Al-Ameen ); the invariant comma is the
 // grouping placeholder replaced here.
 if (settings.GroupThousands &&
 !string.IsNullOrEmpty(settings.ThousandsChar) &&
 settings.ThousandsChar != ",")
 text = text.Replace(",", settings.ThousandsChar);
 return text;
 }

 public static string FormatDate(DateTime value, string pattern) =>
 value.ToString(string.IsNullOrWhiteSpace(pattern) ? "dd/MM/yyyy" : pattern,
 CultureInfo.InvariantCulture);

 public static string FormatTimeOfDay(DateTime value, string pattern) =>
 value.ToString(string.IsNullOrWhiteSpace(pattern) ? "HH:mm" : pattern,
 CultureInfo.InvariantCulture);

 // ---------------------------------------------------------------
 // Live wrappers (governed by Current)
 // ---------------------------------------------------------------

 public static string FormatQty(decimal value) =>
 FormatValue(value, Current.QtyDigits, Current);

 public static string FormatPrice(decimal value) =>
 FormatValue(value, Current.PriceDigits, Current);

 /// <summary>Money amounts use the price digit count — one
 /// precision for every amount the program prints or shows.</summary>
 public static string FormatMoney(decimal value) =>
 FormatValue(value, Current.PriceDigits, Current);

 /// <summary>Percentages show one fractional digit through the
 /// same grouping/zero/rounding rules.</summary>
 public static string FormatPercent(decimal value) =>
 FormatValue(value, 1, Current);

 /// <summary>Equivalence/exchange rates use their own digit
 /// count (Al-Ameen 5), governed by Options ->
 /// Numbers.</summary>
 public static string FormatRate(decimal value) =>
 FormatValue(value, Current.EquivDigits, Current);

 public static string FormatDate(DateTime value) =>
 FormatDate(value, Current.DatePattern);

 public static string FormatTimeOfDay(DateTime value) =>
 FormatTimeOfDay(value, Current.TimePattern);
}

/// <summary>
/// Central multi-part search matching for every search field and
/// entry-table cell. A query is split into parts and every part
/// must match somewhere in the text, in any order: typing the
/// parts "عما 160 30" (Arabic-Indic digits fold to Western) finds
/// "رخام عماني فاتح طول 160*30 2سم". Dimension separators
/// (*, x, ×, -, /) and letter/digit joins (2سم, 5kg) split into
/// parts on both sides, so "160*30", "160x30" and "160 30" are
/// the same query. Arabic diacritics/tatweel are dropped and
/// alef/ya variants folded; stored display text never changes.
/// SQL callers use <see cref="Tokens"/> with one LIKE predicate
/// per token ANDed together (each token may match any column).
/// </summary>
public static class SrchTok
{
    public static string Normalize(string? value)
        => string.Join(" ", Tokens(value));

    public static IReadOnlyList<string> Tokens(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return Array.Empty<string>();
        var source = value.Trim().Normalize(NormalizationForm.FormD);
        var tokens = new List<string>();
        var current = new StringBuilder();
        var currentIsDigit = false;

        void Flush()
        {
            if (current.Length == 0)
                return;
            tokens.Add(current.ToString().Normalize(NormalizationForm.FormC));
            current.Clear();
        }

        foreach (var ch in source)
        {
            var unicodeClass = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (unicodeClass is UnicodeCategory.NonSpacingMark
                or UnicodeCategory.SpacingCombiningMark
                or UnicodeCategory.EnclosingMark
                || ch == '\u0640')
                continue;
            var normalized = ch switch
            {
                '\u0622' or '\u0623' or '\u0625' or '\u0671' => '\u0627',
                '\u0649' => '\u064A',
                >= '\u0660' and <= '\u0669' => (char)('0' + (ch - '\u0660')),
                >= '\u06F0' and <= '\u06F9' => (char)('0' + (ch - '\u06F0')),
                _ => char.ToLowerInvariant(ch)
            };
            if (!char.IsLetterOrDigit(normalized))
            {
                Flush();
                continue;
            }
            var isDigit = char.IsDigit(normalized);
            if (current.Length > 0 && isDigit != currentIsDigit)
                Flush();
            currentIsDigit = isDigit;
            current.Append(normalized);
        }
        Flush();
        // "160x30" is the dimension separator, not a search part.
        for (var i = tokens.Count - 2; i >= 1; i--)
        {
            if (tokens[i] == "x"
                && tokens[i - 1].All(char.IsDigit)
                && tokens[i + 1].All(char.IsDigit))
                tokens.RemoveAt(i);
        }
        return tokens;
    }

    /// <summary>Relevance score; zero means no match. Exact code
    /// first, then exact/prefix phrase, then all-parts matches
    /// scored per part: exact part above part prefix above
    /// interior fragment, so "160 30" ranks the 160*30 item
    /// above one merely containing those digit fragments.</summary>
    public static int MatchScore(string? searchableText, string? query, string? code = null)
    {
        var queryTokens = Tokens(query);
        if (queryTokens.Count == 0)
            return 1;
        var normalizedQuery = string.Join(" ", queryTokens);
        var normalizedCode = Normalize(code);
        if (normalizedCode.Length > 0)
        {
            if (normalizedCode == normalizedQuery)
                return 1000;
            if (normalizedCode.StartsWith(normalizedQuery, StringComparison.Ordinal))
                return 900;
        }
        var textTokens = Tokens(searchableText);
        if (textTokens.Count == 0)
            return 0;
        var normalizedText = string.Join(" ", textTokens);
        if (normalizedText == normalizedQuery)
            return 850;
        if (normalizedText.StartsWith(normalizedQuery, StringComparison.Ordinal))
            return 800;
        if (normalizedText.Contains(" " + normalizedQuery, StringComparison.Ordinal))
            return 700;

        var score = 500;
        foreach (var token in queryTokens)
        {
            if (textTokens.Any(candidate => candidate == token))
                score += 30;
            else if (textTokens.Any(candidate =>
                         candidate.StartsWith(token, StringComparison.Ordinal)))
                score += 20;
            else if (normalizedText.Contains(token, StringComparison.Ordinal))
                score += 10;
            else
                return 0;
        }
        // Shorter names are the closer match at equal part score.
        return score - Math.Min(textTokens.Count, 20);
    }

    public static string EscapeLike(string value)
        => value.Replace("\\", "\\\\", StringComparison.Ordinal)
                .Replace("%", "\\%", StringComparison.Ordinal)
                .Replace("_", "\\_", StringComparison.Ordinal);
}
