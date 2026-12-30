// Number/date formatting and date segments.
// Merged 2026-12-25 (architecture/file-budget stage): NumFmt.cs, DateSeg.cs.
// Types, namespaces and behaviour are unchanged; sections keep their former file names.
using System;
using System.Globalization;
using System.Text;
using System.Linq;
using System.Collections.Generic;

// ========== NumFmt.cs ==========
namespace ShouTech.Domain
{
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

    /// <summary>Canonical search tokens with the small set of
    /// Arabic transliterations users actually type for Latin-named
    /// accounts/methods (Man 2026-12-30, Al-Ameen video: typing
    /// «كي نت» completed the KNET account at once). Both the query
    /// and the stored text canonicalize, so «كي نت» finds KNET and
    /// KNET finds «كي نت»; no other guessing.</summary>
    public static IReadOnlyList<string> CanonicalTokens(string? value)
    {
        var tokens = Tokens(value);
        var result = new List<string>(tokens.Count);
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i] == "كي" && i + 1 < tokens.Count && tokens[i + 1] == "نت")
            {
                result.Add("knet");
                i++;
                continue;
            }
            result.Add(tokens[i] switch
            {
                "كينت" => "knet",
                "فيزا" => "visa",
                "كاش" => "cash",
                "ماستركارد" => "mastercard",
                var token => token
            });
        }
        return result;
    }

    /// <summary>Relevance score; zero means no match. Exact code
    /// first, then exact/prefix phrase, then all-parts matches
    /// scored per part: exact part above part prefix above
    /// interior fragment, so "160 30" ranks the 160*30 item
    /// above one merely containing those digit fragments.</summary>
    public static int MatchScore(string? searchableText, string? query, string? code = null)
    {
        var queryTokens = CanonicalTokens(query);
        if (queryTokens.Count == 0)
            return 1;
        var normalizedQuery = string.Join(" ", queryTokens);
        var normalizedCode = string.Join(" ", CanonicalTokens(code));
        if (normalizedCode.Length > 0)
        {
            if (normalizedCode == normalizedQuery)
                return 1000;
            if (normalizedCode.StartsWith(normalizedQuery, StringComparison.Ordinal))
                return 900;
        }
        var textTokens = CanonicalTokens(searchableText);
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
}

// ========== DateSeg.cs ==========
namespace ShouTech.Domain
{
/// <summary>The three numeric segments of a date field.</summary>
public enum DateSegKind
{
    Day,
    Month,
    Year,
}

/// <summary>One numeric segment's span inside displayed date text.</summary>
public readonly record struct DateSegSpan(DateSegKind Kind, int Start, int Length)
{
    /// <summary>Exclusive end index (start + length).</summary>
    public int End => Start + Length;
}

/// <summary>
/// Pure segmented-date arithmetic for keyboard date control
/// (owner directive 2026-12-02: arrow keys control the date when
/// focus is in a date field). No UI types: the app layer maps
/// key events onto these operations, so the segment rules are
/// provable headlessly.
///
/// Rules (the standard segmented-date pattern):
///  - Segments follow the token order of the effective date
///    pattern (dd/MM/yyyy, yyyy-MM-dd, MM/dd/yyyy, dd.MM.yyyy,
///    M/d/yyyy, ...).
///  - Stepping a segment rolls over naturally (31 Jan + 1 day =
///    1 Feb) and clamps where the target month is shorter
///    (31 Jan + 1 month = 28/29 Feb; 29 Feb + 1 year = 28 Feb).
///  - Left/Right move between segments; under RTL the visual
///    direction mirrors, so the logical index moves the other
///    way for the same physical key.
/// </summary>
public static class DateSeg
{
    private static readonly DateSegKind[] FallbackOrder =
        { DateSegKind.Day, DateSegKind.Month, DateSegKind.Year };

    /// <summary>
    /// The segment kinds in display order for a .NET date pattern.
    /// Quoted literals are ignored; weekday/month-name tokens
    /// (ddd, MMMM, ...) are not numeric segments. Falls back to
    /// day/month/year when the pattern does not name exactly one
    /// numeric day, month and year.
    /// </summary>
    public static IReadOnlyList<DateSegKind> Order(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
            return FallbackOrder;

        var order = new List<DateSegKind>(3);
        var i = 0;
        while (i < pattern.Length)
        {
            var c = pattern[i];
            if (c == '\'')
            {
                // Quoted literal; '' is an escaped quote.
                i++;
                while (i < pattern.Length)
                {
                    if (pattern[i] == '\'')
                    {
                        if (i + 1 < pattern.Length && pattern[i + 1] == '\'')
                        {
                            i += 2;
                            continue;
                        }
                        i++;
                        break;
                    }
                    i++;
                }
                continue;
            }

            if (c is 'd' or 'M' or 'y')
            {
                var start = i;
                while (i < pattern.Length && pattern[i] == c)
                    i++;
                var run = i - start;
                var kind = c switch
                {
                    'd' when run <= 2 => DateSegKind.Day,
                    'M' when run <= 2 => DateSegKind.Month,
                    'y' => DateSegKind.Year,
                    _ => (DateSegKind?)null,
                };
                if (kind is { } k && !order.Contains(k))
                    order.Add(k);
                continue;
            }

            i++;
        }

        return order.Count == 3 ? order : FallbackOrder;
    }

    /// <summary>
    /// The numeric segment spans of displayed date text under a
    /// pattern, in display order. Empty when the text does not
    /// carry exactly three digit groups.
    /// </summary>
    public static IReadOnlyList<DateSegSpan> Spans(string? text, string? pattern)
    {
        if (string.IsNullOrEmpty(text))
            return Array.Empty<DateSegSpan>();

        var groups = new List<(int Start, int Length)>(3);
        var i = 0;
        while (i < text.Length)
        {
            if (!char.IsDigit(text[i]))
            {
                i++;
                continue;
            }
            var start = i;
            while (i < text.Length && char.IsDigit(text[i]))
                i++;
            groups.Add((start, i - start));
        }

        var order = Order(pattern);
        if (groups.Count != order.Count)
            return Array.Empty<DateSegSpan>();

        var spans = new List<DateSegSpan>(groups.Count);
        for (var g = 0; g < groups.Count; g++)
            spans.Add(new DateSegSpan(order[g], groups[g].Start, groups[g].Length));
        return spans;
    }

    /// <summary>
    /// Index of the segment a caret position belongs to: the
    /// first segment whose end is at or after the caret, so a
    /// caret on a separator belongs to the following segment and
    /// a caret just after a segment's digits stays on it.
    /// -1 when the text has no segments.
    /// </summary>
    public static int IndexAtCaret(string? text, int caretIndex, string? pattern)
    {
        var spans = Spans(text, pattern);
        if (spans.Count == 0)
            return -1;

        var caret = Math.Clamp(caretIndex, 0, text!.Length);
        for (var s = 0; s < spans.Count; s++)
        {
            if (caret <= spans[s].End)
                return s;
        }
        return spans.Count - 1;
    }

    /// <summary>
    /// Steps one segment by a signed amount with rollover and
    /// clamping (DateTime.AddMonths/AddYears clamp to the last
    /// valid day). Stepping past the representable range leaves
    /// the value unchanged instead of throwing.
    /// </summary>
    public static DateTime Step(DateTime value, DateSegKind kind, int delta)
    {
        if (delta == 0)
            return value;
        try
        {
            return kind switch
            {
                DateSegKind.Day => value.AddDays(delta),
                DateSegKind.Month => value.AddMonths(delta),
                _ => value.AddYears(delta),
            };
        }
        catch (ArgumentOutOfRangeException)
        {
            return value;
        }
    }

    /// <summary>
    /// Moves a segment index for a Left/Right key. The visual
    /// direction is +1 for Right and -1 for Left; under RTL the
    /// logical index moves the opposite way so the highlight
    /// travels toward the visually adjacent segment. Movement
    /// stops at both ends (no wrap).
    /// </summary>
    public static int MoveIndex(int currentIndex, int visualDirection, bool isRtl, int segmentCount = 3)
    {
        if (segmentCount <= 0)
            return -1;
        var logicalDelta = isRtl ? -visualDirection : visualDirection;
        var next = currentIndex + Math.Sign(logicalDelta);
        return Math.Clamp(next, 0, segmentCount - 1);
    }

    /// <summary>
    /// Strictly parses displayed date text under a pattern's
    /// token order. Two-digit years follow the .NET pivot
    /// (00-49 = 2000s, 50-99 = 1900s).
    /// </summary>
    public static bool TryParseDisplayed(string? text, string? pattern, out DateTime value)
    {
        value = default;
        if (!TryReadGroups(text, pattern, out var day, out var month, out var year))
            return false;
        if (month is < 1 or > 12 || year is < 1 or > 9999)
            return false;
        if (day < 1 || day > DateTime.DaysInMonth(year, month))
            return false;
        value = new DateTime(year, month, day);
        return true;
    }

    /// <summary>
    /// Parses displayed text, clamping out-of-range groups into a
    /// valid date (month 13 becomes December, 31 Feb becomes
    /// 28/29 Feb) so arrow stepping can always start from what
    /// the user typed. Returns the fallback when the text carries
    /// no usable digit groups.
    /// </summary>
    public static DateTime ParseOrClamp(string? text, string? pattern, DateTime fallback)
    {
        if (!TryReadGroups(text, pattern, out var day, out var month, out var year))
            return fallback;
        year = Math.Clamp(year, 1, 9999);
        month = Math.Clamp(month, 1, 12);
        day = Math.Clamp(day, 1, DateTime.DaysInMonth(year, month));
        return new DateTime(year, month, day);
    }

    /// <summary>Formats a date with a pattern, invariant digits.</summary>
    public static string Format(DateTime value, string? pattern) =>
        value.ToString(
            string.IsNullOrWhiteSpace(pattern) ? "dd/MM/yyyy" : pattern,
            CultureInfo.InvariantCulture);

    private static bool TryReadGroups(
        string? text, string? pattern, out int day, out int month, out int year)
    {
        day = month = year = 0;
        var spans = Spans(text, pattern);
        if (spans.Count != 3)
            return false;

        foreach (var span in spans)
        {
            var slice = text!.AsSpan(span.Start, span.Length);
            if (!int.TryParse(slice, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
                return false;
            switch (span.Kind)
            {
                case DateSegKind.Day:
                    day = n;
                    break;
                case DateSegKind.Month:
                    month = n;
                    break;
                default:
                    year = span.Length <= 2 ? (n <= 49 ? 2000 + n : 1900 + n) : n;
                    break;
            }
        }
        return true;
    }
}
// ========== AppClock.cs ==========
/// <summary>One observation of the device wall clock against the
/// persisted high-water mark. EffectiveUtc never moves backwards:
/// a rolled-back clock evaluates at the high-water mark (plus
/// monotonic elapsed time in the same boot), so backdating the
/// device buys no trial, license, lockout or audit time.</summary>
public readonly record struct ClockObservation(
    DateTimeOffset WallUtc,
    DateTimeOffset EffectiveUtc,
    DateTimeOffset HighWaterUtc,
    long MonotonicMs,
    bool RollbackSuspected,
    bool ForwardJumpSuspected)
{
    public bool Suspicious => RollbackSuspected || ForwardJumpSuspected;
}

/// <summary>
/// The one program clock (Man 2026-12-25: date, time and UTC are
/// the same time everywhere, protected from tampering).
///
/// Contract:
/// - Instants are UTC. Storage, audit, license, trial, lockout,
///   sync signatures and expiry comparisons use UTC only.
/// - Business dates are calendar dates in the COMPANY time zone,
///   derived once from the same UTC instant. Every window therefore
///   agrees on "today" even when the device zone differs, and a
///   UTC conversion can never move an invoice to another day.
/// - Display converts the same instant to the company zone; the
///   UTC value is shown beside it where the distinction matters.
/// - Durations and inactivity use the monotonic clock, never the
///   wall clock, so changing the device time cannot stretch or
///   shrink a timeout.
/// - The persisted high-water mark (LastSeenStore) is observed at
///   startup and on every entitlement refresh. EffectiveUtc is
///   max(wall, high-water + same-boot monotonic elapsed) once the
///   rollback exceeds the tolerance for ordinary NTP corrections.
///
/// Honest limit: an offline desktop cannot prove true time. This
/// makes rollback useless and tampering evident; signed server
/// time (license/check-in/branch receiver) remains the authority
/// whenever the program is online.
/// </summary>
public static class AppClock
{
    /// <summary>Ordinary NTP/manual corrections inside this window
    /// are not treated as tampering.</summary>
    public static readonly TimeSpan RollbackTolerance = TimeSpan.FromMinutes(10);

    private static readonly object Gate = new();
    private static TimeProvider _provider = TimeProvider.System;
    private static TimeZoneInfo _businessZone = TimeZoneInfo.Local;
    private static string _businessZoneId = TimeZoneInfo.Local.Id;
    private static DateTimeOffset? _highWaterUtc;
    private static long _anchorMonotonicMs;
    private static DateTimeOffset _anchorWallUtc;
    private static bool _anchored;

    /// <summary>Test seam: replace the wall/monotonic source.
    /// Production code never calls this.</summary>
    public static void ConfigureForTests(TimeProvider? provider, TimeZoneInfo? zone = null)
    {
        lock (Gate)
        {
            _provider = provider ?? TimeProvider.System;
            if (zone is not null)
            {
                _businessZone = zone;
                _businessZoneId = zone.Id;
            }
            _highWaterUtc = null;
            _anchored = false;
        }
    }

    public static TimeZoneInfo BusinessZone { get { lock (Gate) return _businessZone; } }
    public static string BusinessZoneId { get { lock (Gate) return _businessZoneId; } }

    /// <summary>Sets the company zone from an IANA id
    /// (Asia/Kuwait), a Windows id (Arab Standard Time), a country
    /// code (KW) or a country name (Kuwait). Empty/invalid keeps
    /// the device zone and returns false — never a silent wrong
    /// zone such as the old decorative Asia/Damascus default.</summary>
    public static bool ConfigureBusinessZone(string? zoneOrCountry)
    {
        var zone = ResolveZone(zoneOrCountry);
        lock (Gate)
        {
            if (zone is null)
            {
                _businessZone = TimeZoneInfo.Local;
                _businessZoneId = TimeZoneInfo.Local.Id;
                return false;
            }
            _businessZone = zone;
            _businessZoneId = zone.Id;
            return true;
        }
    }

    public static TimeZoneInfo? ResolveZone(string? zoneOrCountry)
    {
        if (string.IsNullOrWhiteSpace(zoneOrCountry))
            return null;
        var value = zoneOrCountry.Trim();
        if (CountryZones.TryGetValue(value, out var iana))
            value = iana;
        return TimeZoneInfo.TryFindSystemTimeZoneById(value, out var zone)
            ? zone
            : null;
    }

    /// <summary>IANA zone per supported country. Multi-zone
    /// countries are deliberately absent: their company must name
    /// a zone explicitly instead of the program guessing.</summary>
    private static readonly Dictionary<string, string> CountryZones =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["KW"] = "Asia/Kuwait", ["Kuwait"] = "Asia/Kuwait",
            ["SA"] = "Asia/Riyadh", ["Saudi Arabia"] = "Asia/Riyadh",
            ["AE"] = "Asia/Dubai", ["UAE"] = "Asia/Dubai",
            ["United Arab Emirates"] = "Asia/Dubai",
            ["QA"] = "Asia/Qatar", ["Qatar"] = "Asia/Qatar",
            ["BH"] = "Asia/Bahrain", ["Bahrain"] = "Asia/Bahrain",
            ["OM"] = "Asia/Muscat", ["Oman"] = "Asia/Muscat",
            ["SY"] = "Asia/Damascus", ["Syria"] = "Asia/Damascus",
            ["JO"] = "Asia/Amman", ["Jordan"] = "Asia/Amman",
            ["LB"] = "Asia/Beirut", ["Lebanon"] = "Asia/Beirut",
            ["IQ"] = "Asia/Baghdad", ["Iraq"] = "Asia/Baghdad",
            ["EG"] = "Africa/Cairo", ["Egypt"] = "Africa/Cairo",
            ["YE"] = "Asia/Aden", ["Yemen"] = "Asia/Aden",
            ["PS"] = "Asia/Hebron", ["Palestine"] = "Asia/Hebron",
            ["TR"] = "Europe/Istanbul", ["Turkey"] = "Europe/Istanbul",
            ["MA"] = "Africa/Casablanca", ["Morocco"] = "Africa/Casablanca",
            ["TN"] = "Africa/Tunis", ["Tunisia"] = "Africa/Tunis",
            ["DZ"] = "Africa/Algiers", ["Algeria"] = "Africa/Algiers",
            ["LY"] = "Africa/Tripoli", ["Libya"] = "Africa/Tripoli",
            ["SD"] = "Africa/Khartoum", ["Sudan"] = "Africa/Khartoum",
        };

    private static TimeProvider Provider { get { lock (Gate) return _provider; } }

    /// <summary>Raw device wall clock as UTC. Use EffectiveUtc for
    /// anything an attacker gains by rolling the clock back.</summary>
    public static DateTimeOffset WallUtcNow => Provider.GetUtcNow();

    /// <summary>Monotonic milliseconds since boot. Never settable
    /// by the user; resets only on reboot.</summary>
    public static long MonotonicMs => Environment.TickCount64;

    /// <summary>Observes the wall clock against a persisted
    /// high-water mark and anchors this process. Call at startup
    /// and whenever a trusted source (signed server time) arrives.</summary>
    public static ClockObservation Observe(DateTimeOffset? persistedHighWaterUtc = null)
    {
        var wall = WallUtcNow;
        var mono = MonotonicMs;
        lock (Gate)
        {
            if (persistedHighWaterUtc is { } persisted &&
                (_highWaterUtc is null || persisted > _highWaterUtc))
                _highWaterUtc = persisted;

            var observation = Evaluate(wall, mono, _highWaterUtc,
                _anchored ? _anchorWallUtc : null,
                _anchored ? _anchorMonotonicMs : null);
            if (observation.HighWaterUtc > (_highWaterUtc ?? DateTimeOffset.MinValue))
                _highWaterUtc = observation.HighWaterUtc;
            _anchorWallUtc = wall;
            _anchorMonotonicMs = mono;
            _anchored = true;
            return observation;
        }
    }

    /// <summary>Pure guard evaluation — the testable core.
    /// Same-boot monotonic elapsed time floors the effective
    /// instant; after a reboot (monotonic went backwards) only
    /// the persisted high-water mark floors it.</summary>
    public static ClockObservation Evaluate(
        DateTimeOffset wallUtc,
        long monotonicMs,
        DateTimeOffset? highWaterUtc,
        DateTimeOffset? anchorWallUtc = null,
        long? anchorMonotonicMs = null)
    {
        var wall = wallUtc.ToUniversalTime();
        var high = highWaterUtc?.ToUniversalTime();
        var rollback = high is { } h && wall < h - RollbackTolerance;

        var floor = high ?? wall;
        if (anchorWallUtc is { } anchor && anchorMonotonicMs is { } anchorMs &&
            monotonicMs >= anchorMs)
        {
            // Time that provably passed in this boot, whatever the
            // wall clock now claims.
            var proven = anchor.ToUniversalTime() +
                         TimeSpan.FromMilliseconds(monotonicMs - anchorMs);
            if (proven > floor)
                floor = proven;
        }

        var effective = rollback ? floor : (wall > floor ? wall : floor);
        var newHigh = high is { } old && old > effective ? old : effective;

        // A forward jump inside one boot: wall advanced far beyond
        // monotonic elapsed. First observation after boot cannot
        // prove it (the device may simply have been off), so it is
        // recorded as the new high-water mark, not an accusation.
        var forward = false;
        if (anchorWallUtc is { } a && anchorMonotonicMs is { } am &&
            monotonicMs >= am)
        {
            var expected = a.ToUniversalTime() +
                           TimeSpan.FromMilliseconds(monotonicMs - am);
            forward = wall > expected + RollbackTolerance;
        }

        return new ClockObservation(wall, effective, newHigh,
            monotonicMs, rollback, forward);
    }

    /// <summary>Trusted now for license/trial/lockout/audit:
    /// never earlier than the observed high-water mark.</summary>
    public static DateTimeOffset EffectiveUtcNow
    {
        get
        {
            var wall = WallUtcNow;
            lock (Gate)
            {
                if (_highWaterUtc is not { } high)
                    return wall;
                var floor = high;
                if (_anchored && MonotonicMs >= _anchorMonotonicMs)
                {
                    var proven = _anchorWallUtc +
                        TimeSpan.FromMilliseconds(MonotonicMs - _anchorMonotonicMs);
                    if (proven > floor)
                        floor = proven;
                }
                return wall < high - RollbackTolerance ? floor
                    : wall > floor ? wall : floor;
            }
        }
    }

    public static DateTime UtcNow => EffectiveUtcNow.UtcDateTime;
    public static DateTimeOffset UtcNowOffset => EffectiveUtcNow;

    /// <summary>The same instant in the company zone.</summary>
    public static DateTimeOffset LocalNowOffset =>
        TimeZoneInfo.ConvertTime(EffectiveUtcNow, BusinessZone);

    public static DateTime LocalNow =>
        DateTime.SpecifyKind(LocalNowOffset.DateTime, DateTimeKind.Local);

    /// <summary>Company calendar date — every window's "today".</summary>
    public static DateOnly BusinessDate =>
        DateOnly.FromDateTime(LocalNowOffset.DateTime);

    public static DateTime Today => LocalNow.Date;

    public static DateTimeOffset ToBusiness(DateTimeOffset utc) =>
        TimeZoneInfo.ConvertTime(utc.ToUniversalTime(), BusinessZone);

    /// <summary>Canonical storage text for an instant: ISO-8601
    /// UTC with Z, identical in SQLite TEXT and PostgreSQL
    /// timestamptz round-trips.</summary>
    public static string FormatUtc(DateTimeOffset utc) =>
        utc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.ffffffZ",
            CultureInfo.InvariantCulture);

    public static string FormatUtc(DateTime utc) =>
        FormatUtc(new DateTimeOffset(
            DateTime.SpecifyKind(utc, DateTimeKind.Utc)));

    /// <summary>Parses a stored instant. Legacy text without an
    /// offset is UTC by the storage contract — never local.</summary>
    public static bool TryParseUtc(string? text, out DateTimeOffset utc)
    {
        utc = default;
        if (string.IsNullOrWhiteSpace(text))
            return false;
        if (!DateTimeOffset.TryParse(text.Trim(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsed))
            return false;
        utc = parsed.ToUniversalTime();
        return true;
    }
}

}
