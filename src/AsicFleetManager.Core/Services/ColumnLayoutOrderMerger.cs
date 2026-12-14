namespace AsicFleetManager.Core.Services;

/// <summary>Merges the live order of available columns with saved positions of temporarily absent columns.</summary>
public static class ColumnLayoutOrderMerger
{
    public static Dictionary<string, int> Merge(
        IReadOnlyDictionary<string, int> savedOrder,
        IEnumerable<string> currentKeys)
    {
        ArgumentNullException.ThrowIfNull(savedOrder);
        ArgumentNullException.ThrowIfNull(currentKeys);

        var current = currentKeys.Distinct(StringComparer.Ordinal).ToArray();
        var currentSet = new HashSet<string>(current, StringComparer.Ordinal);
        var savedKeys = savedOrder
            .OrderBy(pair => pair.Value)
            .ThenBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => pair.Key)
            .ToArray();
        var missingBefore = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var missingTail = new List<string>();

        for (var savedIndex = 0; savedIndex < savedKeys.Length; savedIndex++)
        {
            var missingKey = savedKeys[savedIndex];
            if (currentSet.Contains(missingKey)) continue;
            var nextPresentKey = savedKeys.Skip(savedIndex + 1).FirstOrDefault(currentSet.Contains);
            if (nextPresentKey is null)
            {
                missingTail.Add(missingKey);
                continue;
            }
            if (!missingBefore.TryGetValue(nextPresentKey, out var group))
                missingBefore[nextPresentKey] = group = [];
            group.Add(missingKey);
        }

        var mergedKeys = new List<string>(current.Length + savedKeys.Length - currentSet.Count);
        foreach (var key in current)
        {
            if (missingBefore.TryGetValue(key, out var group)) mergedKeys.AddRange(group);
            mergedKeys.Add(key);
        }
        mergedKeys.AddRange(missingTail);

        return mergedKeys
            .Select((key, index) => (key, index))
            .ToDictionary(item => item.key, item => item.index, StringComparer.Ordinal);
    }
}
