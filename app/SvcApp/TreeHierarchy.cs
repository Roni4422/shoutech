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
