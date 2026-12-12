namespace MapRegionizer.Core.Maritime;

internal static class MaritimeLabelMerger
{
    /// <summary>
    /// Adds a directed merge <paramref name="source"/> -&gt; root(<paramref name="target"/>) while
    /// preserving acyclicity of <paramref name="mergeMap"/>. If <paramref name="target"/> already
    /// resolves back to <paramref name="source"/>, no edge is added.
    /// </summary>
    public static bool TryAddMerge(Dictionary<int, int> mergeMap, int source, int target)
    {
        if (source == target || mergeMap.ContainsKey(source))
            return false;

        var root = target;
        while (mergeMap.TryGetValue(root, out var next))
        {
            if (next == source)
                return false;
            root = next;
        }

        if (root == source)
            return false;

        mergeMap[source] = root;
        return true;
    }

    public static void Apply(int[] labels, Dictionary<int, int> mergeMap)
    {
        if (mergeMap.Count == 0)
            return;

        for (var i = 0; i < labels.Length; i++)
        {
            var id = labels[i];
            if (id <= 0 || !mergeMap.TryGetValue(id, out var target))
                continue;

            while (mergeMap.TryGetValue(target, out var chained))
                target = chained;

            labels[i] = target;
        }
    }
}
