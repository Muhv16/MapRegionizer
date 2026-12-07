using MapRegionizer.Core.Options;

namespace MapRegionizer.Core.Maritime;

internal sealed record StraitCandidate(
    int TempId,
    IReadOnlyList<int> Cells,
    double MinThroatWidthCells,
    bool SeparatesDifferentBarriers);

internal static class MaritimeStraitDetector
{
    private const double OppositeShoreMaxCosine = -0.25881904510252074; // cos(105 deg)

    private static readonly (int Dx, int Dy)[] Offsets8 =
    [
        (-1, -1), (0, -1), (1, -1),
        (-1, 0),           (1, 0),
        (-1, 1),  (0, 1),  (1, 1)
    ];

    private static readonly (int Dx, int Dy)[] Offsets4 =
    [
        (-1, 0), (1, 0), (0, -1), (0, 1)
    ];

    public static (int[] StraitIds, IReadOnlyList<StraitCandidate> Straits) Detect(
        MaritimeDistanceField field,
        MaritimeZoneGenerationOptions options)
    {
        var width = field.Width;
        var height = field.Height;
        var length = width * height;
        var straitIds = new int[length];

        if (field.OceanicCellCount == 0)
            return (straitIds, []);

        var charScale = Math.Sqrt((double)width * height);
        var maxStraitHalfWidth = Math.Max(1.5, options.MaxStraitWidthRatio * charScale * 0.5);
        var minCoastArcForSameLandmass = Math.Max(8.0, maxStraitHalfWidth * 2.5);

        // Step 1: Identify medial-axis strait cells with two opposite shores.
        var isAxis = new bool[length];
        var axisSeparatesBarriers = new bool[length];
        var axisCells = new List<int>();

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            var sx = field.RowScaleX[y];
            for (var x = 0; x < width; x++)
            {
                var p = row + x;
                if (!field.IsOceanic[p])
                    continue;

                var d = field.Clearance[p];
                if (d <= 0 || d > maxStraitHalfWidth)
                    continue;

                var b1 = field.NearestBarrierCell[p];
                if (b1 < 0)
                    continue;

                var b1x = b1 % width;
                var b1y = b1 / width;
                var v1x = field.WrappedDeltaX(b1x - x) * sx;
                var v1y = (double)(b1y - y);
                var len1 = Math.Sqrt(v1x * v1x + v1y * v1y);
                if (len1 < 1e-6)
                    continue;

                var comp1 = field.BarrierComponentIds[b1];
                var bestCos = double.PositiveInfinity;
                var bestB2 = -1;
                var bestDiffComp = false;

                foreach (var (dx, dy) in Offsets8)
                {
                    var ny = y + dy;
                    if (ny < 0 || ny >= height)
                        continue;

                    var nx = x + dx;
                    if (nx < 0 || nx >= width)
                    {
                        if (!field.WrapX)
                            continue;
                        nx = (nx % width + width) % width;
                    }

                    var n = ny * width + nx;
                    int b2;
                    if (field.BarrierComponentIds[n] > 0)
                        b2 = n;
                    else if (field.IsOceanic[n])
                        b2 = field.NearestBarrierCell[n];
                    else
                        continue;

                    if (b2 < 0 || b2 == b1)
                        continue;

                    var b2x = b2 % width;
                    var b2y = b2 / width;
                    var v2x = field.WrappedDeltaX(b2x - x) * sx;
                    var v2y = (double)(b2y - y);
                    var len2 = Math.Sqrt(v2x * v2x + v2y * v2y);
                    if (len2 < 1e-6)
                        continue;

                    var cos = (v1x * v2x + v1y * v2y) / (len1 * len2);
                    if (cos > OppositeShoreMaxCosine)
                        continue;

                    var comp2 = field.BarrierComponentIds[b2];
                    var diffComp = comp1 != comp2;
                    if (!diffComp)
                    {
                        var chord = field.MetricDistance(b1, b2);
                        if (chord < 1.0)
                            continue;

                        var coastDist = field.CoastArcDistance(b1, b2);
                        if (coastDist < minCoastArcForSameLandmass)
                            continue;

                        if (coastDist / chord < options.SameLandmassStraitDetourRatio)
                            continue;
                    }

                    if (cos < bestCos)
                    {
                        bestCos = cos;
                        bestB2 = b2;
                        bestDiffComp = diffComp;
                    }
                }

                if (bestB2 >= 0)
                {
                    isAxis[p] = true;
                    axisSeparatesBarriers[p] = bestDiffComp;
                    axisCells.Add(p);
                }
            }
        }

        if (axisCells.Count == 0)
            return (straitIds, []);

        // Step 2: Group contiguous medial-axis channels (bridging 1-cell discrete skeleton gaps).
        var axisGroup = new int[length];
        var nextGroupId = 1;
        var groups = new List<(int Id, List<int> Axis, double MinThroatD, bool DiffBarriers)>();
        var bfsQueue = new Queue<int>();

        foreach (var seed in axisCells)
        {
            if (axisGroup[seed] != 0)
                continue;

            var groupId = nextGroupId++;
            var members = new List<int>();
            var minThroatD = field.Clearance[seed];
            var diffBarriers = axisSeparatesBarriers[seed];

            axisGroup[seed] = groupId;
            bfsQueue.Enqueue(seed);

            while (bfsQueue.Count > 0)
            {
                var curr = bfsQueue.Dequeue();
                members.Add(curr);
                if (field.Clearance[curr] < minThroatD)
                    minThroatD = field.Clearance[curr];
                if (axisSeparatesBarriers[curr])
                    diffBarriers = true;

                var cx = curr % width;
                var cy = curr / width;

                // Connect axis cells within Chebyshev radius 2 (if the step stays inside narrow water).
                for (var dy = -2; dy <= 2; dy++)
                {
                    var ny = cy + dy;
                    if (ny < 0 || ny >= height)
                        continue;

                    for (var dx = -2; dx <= 2; dx++)
                    {
                        if (dx == 0 && dy == 0)
                            continue;

                        var nx = cx + dx;
                        if (nx < 0 || nx >= width)
                        {
                            if (!field.WrapX)
                                continue;
                            nx = (nx % width + width) % width;
                        }

                        var next = ny * width + nx;
                        if (!isAxis[next] || axisGroup[next] != 0)
                            continue;

                        // If jumping 2 cells, verify midpoint is narrow oceanic water (not across land).
                        if (Math.Abs(dx) == 2 || Math.Abs(dy) == 2)
                        {
                            var midY = cy + dy / 2;
                            var midX = cx + dx / 2;
                            if (field.WrapX)
                                midX = (midX % width + width) % width;
                            if (midX < 0 || midX >= width || midY < 0 || midY >= height)
                                continue;

                            var mid = midY * width + midX;
                            if (!field.IsOceanic[mid] || field.Clearance[mid] > maxStraitHalfWidth)
                                continue;
                        }

                        axisGroup[next] = groupId;
                        bfsQueue.Enqueue(next);
                    }
                }
            }

            groups.Add((groupId, members, minThroatD, diffBarriers));
        }

        // Step 3: Fill each strait solidly from shore to shore using multi-source clearance-bounded flood.
        // Every axis cell sweeps its full local clearance disk, preventing triangular gaps between spokes.
        var provisionalIds = new int[length];
        var bestDist = new double[length];
        var sourceAllowance = new double[length];
        var sourceClearanceLimit = new double[length];
        Array.Fill(bestDist, double.PositiveInfinity);

        var floodQueue = new PriorityQueue<int, double>();
        foreach (var group in groups)
        {
            foreach (var a in group.Axis)
            {
                var d = field.Clearance[a];
                provisionalIds[a] = group.Id;
                bestDist[a] = 0.0;
                sourceAllowance[a] = d + 1.25;
                sourceClearanceLimit[a] = Math.Min(
                    maxStraitHalfWidth * 1.08,
                    Math.Max(d * 1.12 + 0.75, d + 1.25));
                floodQueue.Enqueue(a, 0.0);
            }
        }

        while (floodQueue.TryDequeue(out var curr, out var currDist))
        {
            if (currDist > bestDist[curr] + 1e-9)
                continue;

            var gid = provisionalIds[curr];
            var allow = sourceAllowance[curr];
            var clearanceLimit = sourceClearanceLimit[curr];
            var cx = curr % width;
            var cy = curr / width;
            var sx = field.RowScaleX[cy];

            foreach (var (dx, dy) in Offsets8)
            {
                var ny = cy + dy;
                if (ny < 0 || ny >= height)
                    continue;

                var nx = cx + dx;
                if (nx < 0 || nx >= width)
                {
                    if (!field.WrapX)
                        continue;
                    nx = (nx % width + width) % width;
                }

                var next = ny * width + nx;
                if (!field.IsOceanic[next])
                    continue;

                var step = Math.Sqrt((dx * sx) * (dx * sx) + dy * dy);
                var nextDist = currDist + step;
                if (nextDist > allow)
                    continue;

                // Stop cleanly at the strait mouth where water opens wider than the channel.
                if (field.Clearance[next] > clearanceLimit)
                    continue;

                if (nextDist + 1e-9 < bestDist[next])
                {
                    bestDist[next] = nextDist;
                    provisionalIds[next] = gid;
                    sourceAllowance[next] = allow;
                    sourceClearanceLimit[next] = clearanceLimit;
                    floodQueue.Enqueue(next, nextDist);
                }
            }
        }

        // Merge any 4-connected provisional strait bodies that touch each other so channels stay unified.
        MergeTouchingProvisionalStraits(field, provisionalIds, groups);

        var groupCells = new Dictionary<int, List<int>>();
        for (var i = 0; i < length; i++)
        {
            var gid = provisionalIds[i];
            if (gid <= 0)
                continue;

            if (!groupCells.TryGetValue(gid, out var list))
            {
                list = [];
                groupCells[gid] = list;
            }

            list.Add(i);
        }

        // Step 4: Validate each candidate strait with the 2-mouth open-water test and pocket size check.
        var openCompId = new int[length];
        var openCompSizes = new List<int> { 0 };
        var compQueue = new Queue<int>();

        for (var i = 0; i < length; i++)
        {
            if (!field.IsOceanic[i] || provisionalIds[i] != 0 || openCompId[i] != 0)
                continue;

            var cid = openCompSizes.Count;
            var size = 0;
            openCompId[i] = cid;
            compQueue.Enqueue(i);

            while (compQueue.Count > 0)
            {
                var curr = compQueue.Dequeue();
                size++;
                var cx = curr % width;
                var cy = curr / width;

                foreach (var (dx, dy) in Offsets4)
                {
                    var ny = cy + dy;
                    if (ny < 0 || ny >= height)
                        continue;

                    var nx = cx + dx;
                    if (nx < 0 || nx >= width)
                    {
                        if (!field.WrapX)
                            continue;
                        nx = (nx % width + width) % width;
                    }

                    var next = ny * width + nx;
                    if (!field.IsOceanic[next] || provisionalIds[next] != 0 || openCompId[next] != 0)
                        continue;

                    openCompId[next] = cid;
                    compQueue.Enqueue(next);
                }
            }

            openCompSizes.Add(size);
        }

        var minPocketCells = Math.Max(8, (int)Math.Round(field.OceanicCellCount * options.MinBasinAreaRatio * 0.45));
        var minStraitCells = Math.Max(4, (int)Math.Round(field.OceanicCellCount * 0.00015));
        var groupMeta = groups.ToDictionary(g => g.Id);
        var accepted = new List<StraitCandidate>();
        var nextFinalId = 1;

        foreach (var (gid, cells) in groupCells.OrderBy(p => p.Key))
        {
            if (cells.Count < minStraitCells)
                continue;

            var boundaryCells = new HashSet<int>();
            foreach (var cell in cells)
            {
                var cx = cell % width;
                var cy = cell / width;
                foreach (var (dx, dy) in Offsets4)
                {
                    var ny = cy + dy;
                    if (ny < 0 || ny >= height)
                        continue;

                    var nx = cx + dx;
                    if (nx < 0 || nx >= width)
                    {
                        if (!field.WrapX)
                            continue;
                        nx = (nx % width + width) % width;
                    }

                    var next = ny * width + nx;
                    if (field.IsOceanic[next] && provisionalIds[next] != gid)
                        boundaryCells.Add(next);
                }
            }

            if (boundaryCells.Count < 2)
                continue;

            var mouths = CountDistinctMouths(field, boundaryCells);
            if (mouths.Count < 2)
                continue;

            var significantMouths = 0;
            foreach (var mouth in mouths)
            {
                var touchesSignificant = false;
                foreach (var bCell in mouth)
                {
                    var oc = openCompId[bCell];
                    if (oc > 0 && openCompSizes[oc] >= minPocketCells)
                    {
                        touchesSignificant = true;
                        break;
                    }

                    if (provisionalIds[bCell] > 0)
                    {
                        touchesSignificant = true;
                        break;
                    }
                }

                if (touchesSignificant)
                    significantMouths++;
            }

            if (significantMouths < 2)
                continue;

            var finalId = nextFinalId++;
            foreach (var cell in cells)
                straitIds[cell] = finalId;

            var meta = groupMeta[gid];
            accepted.Add(new StraitCandidate(
                finalId,
                cells,
                Math.Max(1.0, meta.MinThroatD * 2.0),
                meta.DiffBarriers));
        }

        // Fill any tiny enclosed coastal pockets trapped strictly inside an accepted strait.
        FillStraitEnclosedPockets(field, straitIds, accepted, minPocketCells);

        return (straitIds, accepted);
    }

    private static void MergeTouchingProvisionalStraits(
        MaritimeDistanceField field,
        int[] provisionalIds,
        List<(int Id, List<int> Axis, double MinThroatD, bool DiffBarriers)> groups)
    {
        if (groups.Count <= 1)
            return;

        var maxId = groups.Max(g => g.Id);
        var parent = new int[maxId + 1];
        for (var i = 0; i <= maxId; i++)
            parent[i] = i;

        int Find(int a)
        {
            while (parent[a] != a)
            {
                parent[a] = parent[parent[a]];
                a = parent[a];
            }

            return a;
        }

        void Union(int a, int b)
        {
            var ra = Find(a);
            var rb = Find(b);
            if (ra == rb)
                return;
            if (ra < rb)
                parent[rb] = ra;
            else
                parent[ra] = rb;
        }

        var width = field.Width;
        var height = field.Height;
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                var g1 = provisionalIds[idx];
                if (g1 <= 0)
                    continue;

                var nx = x + 1;
                if (nx < width)
                {
                    var g2 = provisionalIds[idx + 1];
                    if (g2 > 0 && g2 != g1)
                        Union(g1, g2);
                }
                else if (field.WrapX)
                {
                    var g2 = provisionalIds[row];
                    if (g2 > 0 && g2 != g1)
                        Union(g1, g2);
                }

                if (y + 1 < height)
                {
                    var g2 = provisionalIds[idx + width];
                    if (g2 > 0 && g2 != g1)
                        Union(g1, g2);
                }
            }
        }

        var mergedMinD = new Dictionary<int, double>();
        var mergedDiff = new Dictionary<int, bool>();
        foreach (var g in groups)
        {
            var root = Find(g.Id);
            if (!mergedMinD.TryGetValue(root, out var existingD) || g.MinThroatD < existingD)
                mergedMinD[root] = g.MinThroatD;
            mergedDiff[root] = mergedDiff.GetValueOrDefault(root) || g.DiffBarriers;
        }

        for (var i = 0; i < groups.Count; i++)
        {
            var g = groups[i];
            var root = Find(g.Id);
            if (root == g.Id)
                groups[i] = (g.Id, g.Axis, mergedMinD[root], mergedDiff[root]);
        }

        for (var i = 0; i < provisionalIds.Length; i++)
        {
            var g = provisionalIds[i];
            if (g > 0)
                provisionalIds[i] = Find(g);
        }
    }

    private static List<List<int>> CountDistinctMouths(MaritimeDistanceField field, HashSet<int> boundaryCells)
    {
        var width = field.Width;
        var height = field.Height;
        var visited = new HashSet<int>();
        var mouths = new List<List<int>>();
        var queue = new Queue<int>();

        foreach (var start in boundaryCells.Order())
        {
            if (!visited.Add(start))
                continue;

            var mouth = new List<int>();
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                var curr = queue.Dequeue();
                mouth.Add(curr);
                var cx = curr % width;
                var cy = curr / width;

                foreach (var (dx, dy) in Offsets8)
                {
                    var ny = cy + dy;
                    if (ny < 0 || ny >= height)
                        continue;

                    var nx = cx + dx;
                    if (nx < 0 || nx >= width)
                    {
                        if (!field.WrapX)
                            continue;
                        nx = (nx % width + width) % width;
                    }

                    var next = ny * width + nx;
                    if (boundaryCells.Contains(next) && visited.Add(next))
                        queue.Enqueue(next);
                }
            }

            mouths.Add(mouth);
        }

        return mouths;
    }

    private static void FillStraitEnclosedPockets(
        MaritimeDistanceField field,
        int[] straitIds,
        List<StraitCandidate> accepted,
        int maxPocketCells)
    {
        if (accepted.Count == 0)
            return;

        var width = field.Width;
        var height = field.Height;
        var length = width * height;
        var visited = new bool[length];
        var byId = accepted.ToDictionary(s => s.TempId, s => new List<int>(s.Cells));
        var queue = new Queue<int>();
        var pocket = new List<int>();

        for (var i = 0; i < length; i++)
        {
            if (!field.IsOceanic[i] || straitIds[i] != 0 || visited[i])
                continue;

            pocket.Clear();
            var adjacentStraitCounts = new Dictionary<int, int>();
            visited[i] = true;
            queue.Enqueue(i);

            while (queue.Count > 0)
            {
                var curr = queue.Dequeue();
                pocket.Add(curr);
                var cx = curr % width;
                var cy = curr / width;

                foreach (var (dx, dy) in Offsets4)
                {
                    var ny = cy + dy;
                    if (ny < 0 || ny >= height)
                        continue;

                    var nx = cx + dx;
                    if (nx < 0 || nx >= width)
                    {
                        if (!field.WrapX)
                            continue;
                        nx = (nx % width + width) % width;
                    }

                    var n = ny * width + nx;
                    if (!field.IsOceanic[n])
                        continue;

                    var sid = straitIds[n];
                    if (sid > 0)
                    {
                        adjacentStraitCounts[sid] = adjacentStraitCounts.GetValueOrDefault(sid) + 1;
                    }
                    else if (!visited[n])
                    {
                        visited[n] = true;
                        queue.Enqueue(n);
                    }
                }
            }

            if (pocket.Count < maxPocketCells && adjacentStraitCounts.Count > 0)
            {
                var target = adjacentStraitCounts
                    .OrderByDescending(p => p.Value)
                    .ThenBy(p => p.Key)
                    .First().Key;

                foreach (var cell in pocket)
                {
                    straitIds[cell] = target;
                    byId[target].Add(cell);
                }
            }
        }

        for (var i = 0; i < accepted.Count; i++)
        {
            var s = accepted[i];
            accepted[i] = s with { Cells = byId[s.TempId] };
        }
    }
}
