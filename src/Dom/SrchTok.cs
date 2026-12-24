using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace ShouTech.Domain;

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
