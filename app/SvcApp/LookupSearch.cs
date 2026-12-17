using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace ShouTech.App.Services;

/// <summary>
/// Shared, culture-aware matching rules for lookup fields and search grids.
/// Search is accent-insensitive for Arabic diacritics and tolerant of common
/// Arabic alef/ya variants without changing the stored display text.
/// </summary>
public static class LookupSearch
{
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var source = value.Trim().Normalize(NormalizationForm.FormD);
        var result = new StringBuilder(source.Length);
        var pendingSpace = false;

        foreach (var ch in source)
        {
            var unicodeClass = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (unicodeClass is UnicodeCategory.NonSpacingMark
                or UnicodeCategory.SpacingCombiningMark
                or UnicodeCategory.EnclosingMark
                || ch == '\u0640')
                continue;

            // Arabic-Indic and Eastern Arabic digits fold to Western
            // digits: stored codes/barcodes are Western (owner rule),
            // so a search typed with Arabic digits must still match.
            var normalized = ch switch
            {
                '\u0622' or '\u0623' or '\u0625' or '\u0671' => '\u0627',
                '\u0649' => '\u064A',
                >= '\u0660' and <= '\u0669' => (char)('0' + (ch - '\u0660')),
                >= '\u06F0' and <= '\u06F9' => (char)('0' + (ch - '\u06F0')),
                _ => char.ToLowerInvariant(ch)
            };

            if (char.IsWhiteSpace(normalized))
            {
                pendingSpace = result.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                result.Append(' ');
                pendingSpace = false;
            }

            result.Append(normalized);
        }

        return result.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>
    /// Returns a relevance score; zero means no match. Exact values rank
    /// above prefixes, and prefixes above interior/token matches.
    /// </summary>
    public static int MatchScore(string? searchableText, string? query, string? code = null)
    {
        var normalizedQuery = Normalize(query);
        if (normalizedQuery.Length == 0)
            return 1;

        var normalizedText = Normalize(searchableText);
        if (normalizedText.Length == 0)
            return 0;

        var normalizedCode = Normalize(code);
        if (normalizedCode.Length > 0)
        {
            if (string.Equals(normalizedCode, normalizedQuery, StringComparison.Ordinal))
                return 1000;
            if (normalizedCode.StartsWith(normalizedQuery, StringComparison.Ordinal))
                return 900;
        }

        if (string.Equals(normalizedText, normalizedQuery, StringComparison.Ordinal))
            return 850;
        if (normalizedText.StartsWith(normalizedQuery, StringComparison.Ordinal))
            return 800;
        if (normalizedText.Contains(" " + normalizedQuery, StringComparison.Ordinal))
            return 700;
        if (normalizedText.Contains(normalizedQuery, StringComparison.Ordinal))
            return 600;

        var tokens = normalizedQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
            return 0;

        var textTokens = normalizedText.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var matched = 0;
        foreach (var token in tokens)
        {
            if (textTokens.Any(candidate => candidate.StartsWith(token, StringComparison.Ordinal)))
                matched++;
            else if (normalizedText.Contains(token, StringComparison.Ordinal))
                matched++;
            else
                return 0;
        }

        return matched == tokens.Length ? 500 + matched : 0;
    }

    /// <summary>Contextual-search decision for a designated lookup
    /// field or grid cell (Al-Ameen pattern): an exact or unique
    /// partial match is placed in place; no match or several matches
    /// open the field's own search window, which knows the entity
    /// and database column it searches.</summary>
    public enum ResolutionKind { None, Exact, UniquePartial, Ambiguous }

    public sealed record Resolution<T>(
        ResolutionKind Kind, T? Match, IReadOnlyList<T> Candidates);

    public static Resolution<T> Resolve<T>(
        IEnumerable<T> source,
        string? query,
        Func<T, string?> searchableText,
        Func<T, string?>? code = null)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(searchableText);
        var items = source.ToList();
        var needle = Normalize(query);
        if (needle.Length == 0)
            return new Resolution<T>(ResolutionKind.None, null, Array.Empty<T>());

        var exact = items.Where(item =>
            Normalize(code?.Invoke(item)) == needle
            || Normalize(searchableText(item)) == needle).ToList();
        if (exact.Count == 1)
            return new Resolution<T>(ResolutionKind.Exact, exact[0], exact);
        if (exact.Count > 1)
            return new Resolution<T>(ResolutionKind.Ambiguous, null, exact);

        var partial = Rank(items, needle, searchableText, code);
        return partial.Count switch
        {
            1 => new Resolution<T>(ResolutionKind.UniquePartial, partial[0], partial),
            > 1 => new Resolution<T>(ResolutionKind.Ambiguous, null, partial),
            _ => new Resolution<T>(ResolutionKind.None, null, partial),
        };
    }

    public static IReadOnlyList<T> Rank<T>(
        IEnumerable<T> source,
        string? query,
        Func<T, string?> searchableText,
        Func<T, string?>? code = null,
        int? take = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(searchableText);
        if (take is <= 0)
            return Array.Empty<T>();

        var normalizedQuery = Normalize(query);
        if (normalizedQuery.Length == 0)
            return take.HasValue ? source.Take(take.Value).ToArray() : source.ToArray();

        var ranked = source
            .Select((item, index) => new
            {
                Item = item,
                Index = index,
                Score = MatchScore(searchableText(item), normalizedQuery, code?.Invoke(item))
            })
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Index);

        if (take.HasValue)
            ranked = ranked.Take(take.Value).OrderByDescending(x => x.Score).ThenBy(x => x.Index);

        return ranked.Select(x => x.Item).ToArray();
    }
}
