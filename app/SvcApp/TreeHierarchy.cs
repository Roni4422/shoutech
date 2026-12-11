using System;
using System.Collections.Generic;
using System.Linq;

namespace ShouTech.App.Services;

/// <summary>
/// Builds a safe parent-link forest for directory trees. Invalid parent
/// references and cycle-closing edges are left unattached so every group
/// remains reachable from a root node.
/// </summary>
public static class TreeHierarchy
{
    /// <summary>
    /// Ascending code order for category/material trees: numeric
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

        // Standalone numeric codes are the top-level sequence. Keep them
        // ahead of hierarchical codes such as 01-2, then apply natural
        // numeric ordering within each family.
        var leftNumeric = a.All(char.IsDigit);
        var rightNumeric = b.All(char.IsDigit);
        if (leftNumeric != rightNumeric)
            return leftNumeric ? -1 : 1;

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
