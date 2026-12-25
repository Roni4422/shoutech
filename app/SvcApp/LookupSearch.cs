// Lookup search matching and directory-tree hierarchy helpers.
// Merged 2026-12-25 (architecture/file-budget stage): LookupSearch.cs, TreeHierarchy.cs.
// Types, namespaces and behaviour are unchanged; sections keep their former file names.
using System;
using System.Collections.Generic;
using System.Linq;
using ShouTech.Domain;

// ========== LookupSearch.cs ==========
namespace ShouTech.App.Services
{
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
}

// ========== TreeHierarchy.cs ==========
namespace ShouTech.App.Services
{
/// <summary>
/// Builds a safe parent-link forest for directory trees. Invalid parent
/// references and cycle-closing edges are left unattached so every group
/// remains reachable from a root node.
/// </summary>
public static class TreeHierarchy
{
    /// <summary>
    /// Ascending code order for class/item trees: numeric
    /// runs compare by value (2 before 10), Arabic-Indic digits in
    /// stored codes sort as their Western equivalents, and text
    /// runs compare case-insensitively.
    /// </summary>
    public static IComparer<string?> CodeComparer { get; } =
        Comparer<string?>.Create(CompareCodes);

    public static int CompareCodes(string? left, string? right)
    {
        var a = LangDirSv.WesternDigits(left?.Trim());
        var b = LangDirSv.WesternDigits(right?.Trim());
        if (a.Length == 0 || b.Length == 0)
            return a.Length.CompareTo(b.Length);

        // Pure numeric codes first (1, 2, 10), then composite
        // numeric codes (01-2, 01-10), then letter-led codes.
        var rank = CodeRank(a).CompareTo(CodeRank(b));
        if (rank != 0) return rank;

        var i = 0;
        var j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
            {
                var startA = i;
                var startB = j;
                while (i < a.Length && char.IsDigit(a[i])) i++;
                while (j < b.Length && char.IsDigit(b[j])) j++;
                var numberA = a[startA..i].TrimStart('0');
                var numberB = b[startB..j].TrimStart('0');
                var byLength = numberA.Length.CompareTo(numberB.Length);
                if (byLength != 0) return byLength;
                var byValue = string.CompareOrdinal(numberA, numberB);
                if (byValue != 0) return byValue;
                continue;
            }

            var byChar = char.ToUpperInvariant(a[i])
                .CompareTo(char.ToUpperInvariant(b[j]));
            if (byChar != 0) return byChar;
            i++;
            j++;
        }

        var byRemaining = (a.Length - i).CompareTo(b.Length - j);
        return byRemaining != 0
            ? byRemaining
            : string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
    }

    private static int CodeRank(string code) =>
        code.All(char.IsDigit) ? 0 : char.IsDigit(code[0]) ? 1 : 2;

    public static HashSet<string> GetNestedCodes(
        IEnumerable<(string Code, string? ParentCode)> groups)
    {
        ArgumentNullException.ThrowIfNull(groups);

        var source = groups
            .Where(group => !string.IsNullOrWhiteSpace(group.Code))
            .Select(group => (Code: group.Code.Trim(), ParentCode: group.ParentCode?.Trim()))
            .OrderBy(group => group.Code, StringComparer.OrdinalIgnoreCase)
            .ThenBy(group => group.Code, StringComparer.Ordinal)
            .ToArray();

        var knownCodes = source
            .Select(group => group.Code)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var linkedParents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var nested = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var group in source)
        {
            var parentCode = group.ParentCode;
            if (string.IsNullOrWhiteSpace(parentCode)
                || !knownCodes.Contains(parentCode)
                || string.Equals(group.Code, parentCode, StringComparison.OrdinalIgnoreCase))
                continue;

            var ancestor = parentCode;
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var createsCycle = false;

            while (!string.IsNullOrWhiteSpace(ancestor) && visited.Add(ancestor))
            {
                if (string.Equals(ancestor, group.Code, StringComparison.OrdinalIgnoreCase))
                {
                    createsCycle = true;
                    break;
                }

                if (!linkedParents.TryGetValue(ancestor, out var nextAncestor))
                    break;

                ancestor = nextAncestor;
            }

            if (createsCycle)
                continue;

            linkedParents[group.Code] = parentCode;
            nested.Add(group.Code);
        }

        return nested;
    }
}
}
