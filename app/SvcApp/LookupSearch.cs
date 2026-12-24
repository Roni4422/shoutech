using System;
using System.Collections.Generic;
using System.Linq;
using ShouTech.Domain;

namespace ShouTech.App.Services;

/// <summary>
/// Shared, culture-aware matching rules for lookup fields and search grids.
/// Search is accent-insensitive for Arabic diacritics and tolerant of common
/// Arabic alef/ya variants without changing the stored display text.
/// </summary>
public static class LookupSearch
{
    public static string Normalize(string? value) => SrchTok.Normalize(value);

    /// <summary>
    /// Returns a relevance score; zero means no match. Multi-part
    /// queries match part by part in any order (SrchTok): typing
    /// parts of a name plus its dimensions brings the item.
    /// </summary>
    public static int MatchScore(string? searchableText, string? query, string? code = null)
        => SrchTok.MatchScore(searchableText, query, code);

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
