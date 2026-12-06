using System;
using System.Collections.Generic;
using System.Linq;

namespace ShouTech.App.Services;

/// <summary>
/// Creates stable, unique preference keys for grid columns whose bindings
/// may legitimately point to the same property.
/// </summary>
public static class GridColumnKeys
{
    public static IReadOnlyList<string> MakeUnique(IEnumerable<string> baseKeys)
    {
        ArgumentNullException.ThrowIfNull(baseKeys);
        var normalized = baseKeys
            .Select(value => string.IsNullOrWhiteSpace(value) ? "Column" : value.Trim())
            .ToArray();
        var reserved = new HashSet<string>(normalized, StringComparer.Ordinal);
        var used = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>(normalized.Length);

        foreach (var key in normalized)
        {
            if (used.Add(key))
            {
                result.Add(key);
                continue;
            }

            var suffix = 2;
            string candidate;
            do
            {
                candidate = $"{key}#{suffix++}";
            }
            while (reserved.Contains(candidate) || !used.Add(candidate));

            result.Add(candidate);
        }

        return result;
    }
}
