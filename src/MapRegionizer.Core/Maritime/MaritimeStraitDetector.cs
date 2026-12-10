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

    private sealed class AxisGroupMeta
    {
        public int Id { get; init; }
        public List<int> Axis { get; } = [];
        public double MinThroatD { get; set; }
        public bool DiffBarriers { get; set; }
        public int Comp1 { get; init; }
        public int Comp2 { get; init; }
    }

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
        var maxStraitHalfWidth = Math.Max(2.0, options.MaxStraitWidthRatio * charScale * 0.5);
        var minCoastArcForSameLandmass = Math.Max(8.0, maxStraitHalfWidth * 2.5);

        // Step 1: Identify medial-axis strait cells with two opposite shores and record their barrier pair.
        var isAxis = new bool[length];
        var axisB1 = new int[length];
        var axisB2 = new int[length];
        var axisComp1 = new int[length];
        var axisComp2 = new int[length];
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
                var bestComp2 = 0;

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
                        bestComp2 = comp2;
                    }
                }

                if (bestB2 >= 0)
                {
                    isAxis[p] = true;
                    if (comp1 < bestComp2 || (comp1 == bestComp2 && b1 < bestB2))
                    {
                        axisB1[p] = b1;
                        axisB2[p] = bestB2;
                        axisComp1[p] = comp1;
                        axisComp2[p] = bestComp2;
                    }
                    else
                    {
                        axisB1[p] = bestB2;
                        axisB2[p] = b1;
                        axisComp1[p] = bestComp2;
                        axisComp2[p] = comp1;
                    }

                    axisCells.Add(p);
                }
            }
        }

        if (axisCells.Count == 0)
            return (straitIds, []);

        // Step 2: Group contiguous medial-axis channels that share the same barrier pair AND continuous
        // shorelines (do not cross barrier-pair transitions or jump across bay mouths at T-junctions).
        var axisGroup = new int[length];
        var nextGroupId = 1;
        var groups = new Dictionary<int, AxisGroupMeta>();
        var bfsQueue = new Queue<int>();

        foreach (var seed in axisCells)
        {
            if (axisGroup[seed] != 0)
                continue;

            var groupId = nextGroupId++;
            var meta = new AxisGroupMeta
            {
                Id = groupId,
                MinThroatD = field.Clearance[seed],
                DiffBarriers = axisComp1[seed] != axisComp2[seed],
                Comp1 = axisComp1[seed],
                Comp2 = axisComp2[seed]
            };

            axisGroup[seed] = groupId;
            bfsQueue.Enqueue(seed);

            while (bfsQueue.Count > 0)
            {
                var curr = bfsQueue.Dequeue();
                meta.Axis.Add(curr);
                if (field.Clearance[curr] < meta.MinThroatD)
                    meta.MinThroatD = field.Clearance[curr];

                var cx = curr % width;
                var cy = curr / width;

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

                        // Do not merge across barrier-pair transitions (different pairs of landmasses/islands).
                        if (axisComp1[next] != meta.Comp1 || axisComp2[next] != meta.Comp2)
                            continue;

                        // Do not merge across a T-junction where a shoreline jumps across a bay/inlet mouth.
                        if (!AreShoresContinuous(field, curr, next, axisB1, axisB2, axisComp1, axisComp2, maxStraitHalfWidth))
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

            groups[groupId] = meta;
        }

        // Step 3: Fill each strait solidly from shore to shore using multi-source clearance-bounded flood.
        var provisionalIds = new int[length];
        var bestDist = new double[length];
        var sourceAllowance = new double[length];
        var sourceClearanceLimit = new double[length];
        Array.Fill(bestDist, double.PositiveInfinity);

        var floodQueue = new PriorityQueue<int, double>();
        foreach (var meta in groups.Values.OrderBy(m => m.Id))
        {
            foreach (var a in meta.Axis)
            {
                var d = field.Clearance[a];
                provisionalIds[a] = meta.Id;
                bestDist[a] = 0.0;
                sourceAllowance[a] = d + 1.25;
                sourceClearanceLimit[a] = Math.Min(
                    maxStraitHalfWidth * 1.06,
                    Math.Max(d * 1.10 + 0.75, d + 1.15));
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

        // Merge only touching provisional straits that represent the same continuous channel
        // (identical barrier pair and continuous shorelines across the contact), never across junctions.
        MergeCompatibleTouchingStraits(field, provisionalIds, groups, axisB1, axisB2, axisComp1, axisComp2, maxStraitHalfWidth);

        var minBasinCells = Math.Max(8, (int)Math.Round(field.OceanicCellCount * options.MinBasinAreaRatio));
        var minInnerSeaCells = Math.Max(16, (int)Math.Round(minBasinCells * 0.25));
        var minPocketCells = Math.Max(8, (int)Math.Round(minBasinCells * 0.35));
        var minStraitCells = Math.Max(4, (int)Math.Round(field.OceanicCellCount * 0.00045));

        // Absorb tiny coastal-islet strait slivers into an adjacent larger strait sharing a barrier landmass.
        AbsorbTinyTouchingStraitFragments(field, provisionalIds, groups, minStraitCells);

        // Step 3b: Carve widened interior hubs out of multi-strait clusters so archipelagic hubs
        // become small inner seas bounded by narrow exit straits.
        CarveWidenedStraitHubs(field, provisionalIds, groups, ref nextGroupId, maxStraitHalfWidth, minInnerSeaCells, minStraitCells);

        // Step 3c: If any single provisional strait still forms a 3+-way junction (3+ significant mouths),
        // split it into atomic branches radiating from each mouth so every strait is an elementary passage.
        SplitMultiMouthJunctionStraits(field, provisionalIds, groups, ref nextGroupId, minPocketCells, minStraitCells);

        // Step 4: Validate each candidate strait with iterative 2-mouth open-water / neighbor-strait test.
        var (openCompId, openCompSizes) = LabelNonStraitComponents(field, provisionalIds);
        var groupCells = CollectGroupCells(provisionalIds);
        var active = new HashSet<int>();
        foreach (var (gid, cells) in groupCells)
        {
            if (cells.Count >= minStraitCells)
                active.Add(gid);
        }

        // Iteratively drop candidates with fewer than 2 significant mouths so dead-end fjords
        // cannot mutually validate each other.
        bool removedAny;
        do
        {
            removedAny = false;
            foreach (var gid in active.Order().ToList())
            {
                var mouths = CollectSignificantMouths(
                    field,
                    gid,
                    groupCells[gid],
                    provisionalIds,
                    openCompId,
                    openCompSizes,
                    active,
                    minPocketCells);

                if (mouths.Count < 2)
                {
                    active.Remove(gid);
                    removedAny = true;
                }
            }
        }
        while (removedAny);

        var accepted = new List<StraitCandidate>();
        var nextFinalId = 1;
        foreach (var gid in active.Order())
        {
            var cells = groupCells[gid];
            var finalId = nextFinalId++;
            foreach (var cell in cells)
                straitIds[cell] = finalId;

            var meta = groups[gid];
            accepted.Add(new StraitCandidate(
                finalId,
                cells,
                Math.Max(1.0, meta.MinThroatD * 2.0),
                meta.DiffBarriers));
        }

        // Step 5: Fill only tiny dead-end slivers trapped inside a SINGLE strait.
        // Preserve larger pockets or pockets connecting >= 2 distinct straits so they can form inner seas!
        FillStraitEnclosedSlivers(field, straitIds, accepted, minPocketCells, minInnerSeaCells);

        return (straitIds, accepted);
    }

    private static bool AreShoresContinuous(
        MaritimeDistanceField field,
        int curr,
        int next,
        int[] axisB1,
        int[] axisB2,
        int[] axisComp1,
        int[] axisComp2,
        double maxStraitHalfWidth)
    {
        var u1 = axisB1[curr];
        var u2 = axisB2[curr];
        var v1 = axisB1[next];
        var v2 = axisB2[next];
        var uc1 = axisComp1[curr];
        var uc2 = axisComp2[curr];
        var vc1 = axisComp1[next];
        var vc2 = axisComp2[next];

        var directValid = uc1 == vc1 && uc2 == vc2 &&
                          !ShoreJumped(field, u1, v1, maxStraitHalfWidth) &&
                          !ShoreJumped(field, u2, v2, maxStraitHalfWidth);
        if (directValid)
            return true;

        if (uc1 == vc2 && uc2 == vc1)
        {
            return !ShoreJumped(field, u1, v2, maxStraitHalfWidth) &&
                   !ShoreJumped(field, u2, v1, maxStraitHalfWidth);
        }

        return false;
    }

    private static bool ShoreJumped(MaritimeDistanceField field, int bA, int bB, double maxStraitHalfWidth)
    {
        if (bA == bB)
            return false;

        var arc = field.CoastArcDistance(bA, bB);
        var maxSmoothArc = Math.Max(18.0, maxStraitHalfWidth * 3.0);
        if (arc <= maxSmoothArc)
            return false;

        var chord = Math.Max(1.0, field.MetricDistance(bA, bB));
        return arc / chord >= 2.2;
    }

    private static void MergeCompatibleTouchingStraits(
        MaritimeDistanceField field,
        int[] provisionalIds,
        Dictionary<int, AxisGroupMeta> groups,
        int[] axisB1,
        int[] axisB2,
        int[] axisComp1,
        int[] axisComp2,
        double maxStraitHalfWidth)
    {
        if (groups.Count <= 1)
            return;

        // Precompute representative axis cell per group nearest to each contact via direct axis checks.
        var maxId = groups.Keys.Max();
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

        // Collect all touching pairs of provisional strait IDs with identical barrier pairs.
        var touchingPairs = new HashSet<(int A, int B)>();
        var width = field.Width;
        var height = field.Height;

        void CheckEdge(int g1, int g2)
        {
            if (g1 <= 0 || g2 <= 0 || g1 == g2)
                return;

            var m1 = groups[g1];
            var m2 = groups[g2];
            if (m1.Comp1 != m2.Comp1 || m1.Comp2 != m2.Comp2)
                return;

            var key = g1 < g2 ? (g1, g2) : (g2, g1);
            touchingPairs.Add(key);
        }

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                var g1 = provisionalIds[idx];
                if (g1 <= 0)
                    continue;

                if (x + 1 < width)
                    CheckEdge(g1, provisionalIds[idx + 1]);
                else if (field.WrapX)
                    CheckEdge(g1, provisionalIds[row]);

                if (y + 1 < height)
                    CheckEdge(g1, provisionalIds[idx + width]);
            }
        }

        // For each candidate pair with the same barrier pair, verify their closest axis cells do not
        // jump across a bay/peninsula mouth before merging.
        foreach (var (g1, g2) in touchingPairs.OrderBy(p => p.A).ThenBy(p => p.B))
        {
            var m1 = groups[g1];
            var m2 = groups[g2];
            if (AreAxisGroupsShoreCompatible(field, m1.Axis, m2.Axis, axisB1, axisB2, axisComp1, axisComp2, maxStraitHalfWidth))
                Union(g1, g2);
        }

        var mergedMinD = new Dictionary<int, double>();
        var mergedDiff = new Dictionary<int, bool>();
        foreach (var g in groups.Values)
        {
            var root = Find(g.Id);
            if (!mergedMinD.TryGetValue(root, out var existingD) || g.MinThroatD < existingD)
                mergedMinD[root] = g.MinThroatD;
            mergedDiff[root] = mergedDiff.GetValueOrDefault(root) || g.DiffBarriers;
        }

        foreach (var g in groups.Values)
        {
            var root = Find(g.Id);
            if (root == g.Id)
            {
                g.MinThroatD = mergedMinD[root];
                g.DiffBarriers = mergedDiff[root];
            }
        }

        for (var i = 0; i < provisionalIds.Length; i++)
        {
            var g = provisionalIds[i];
            if (g > 0)
                provisionalIds[i] = Find(g);
        }
    }

    private static bool AreAxisGroupsShoreCompatible(
        MaritimeDistanceField field,
        List<int> axisA,
        List<int> axisB,
        int[] axisB1,
        int[] axisB2,
        int[] axisComp1,
        int[] axisComp2,
        double maxStraitHalfWidth)
    {
        if (axisA.Count == 0 || axisB.Count == 0)
            return false;

        // Subsample long axes to keep pairwise distance search O(1) per pair.
        var stepA = Math.Max(1, axisA.Count / 32);
        var stepB = Math.Max(1, axisB.Count / 32);
        var bestDist = double.PositiveInfinity;
        var bestA = axisA[0];
        var bestB = axisB[0];

        for (var i = 0; i < axisA.Count; i += stepA)
        {
            var a = axisA[i];
            for (var j = 0; j < axisB.Count; j += stepB)
            {
                var b = axisB[j];
                var d = field.MetricDistance(a, b);
                if (d < bestDist)
                {
                    bestDist = d;
                    bestA = a;
                    bestB = b;
                }
            }
        }

        if (bestDist > maxStraitHalfWidth * 2.4)
            return false;

        return AreShoresContinuous(field, bestA, bestB, axisB1, axisB2, axisComp1, axisComp2, maxStraitHalfWidth);
    }

    private static void AbsorbTinyTouchingStraitFragments(
        MaritimeDistanceField field,
        int[] provisionalIds,
        Dictionary<int, AxisGroupMeta> groups,
        int minStraitCells)
    {
        var width = field.Width;
        var height = field.Height;
        var length = width * height;

        while (true)
        {
            var counts = new Dictionary<int, int>();
            for (var i = 0; i < length; i++)
            {
                var gid = provisionalIds[i];
                if (gid > 0)
                    counts[gid] = counts.GetValueOrDefault(gid) + 1;
            }

            var tinyIds = counts
                .Where(p => p.Value < minStraitCells)
                .OrderBy(p => p.Value)
                .ThenBy(p => p.Key)
                .Select(p => p.Key)
                .ToList();

            if (tinyIds.Count == 0)
                break;

            var contacts = new Dictionary<int, Dictionary<int, int>>(tinyIds.Count);
            foreach (var tid in tinyIds)
                contacts[tid] = [];

            for (var y = 0; y < height; y++)
            {
                var row = y * width;
                for (var x = 0; x < width; x++)
                {
                    var idx = row + x;
                    var g = provisionalIds[idx];
                    if (g <= 0 || !contacts.TryGetValue(g, out var map))
                        continue;

                    foreach (var (dx, dy) in Offsets4)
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

                        var ng = provisionalIds[ny * width + nx];
                        if (ng > 0 && ng != g)
                            map[ng] = map.GetValueOrDefault(ng) + 1;
                    }
                }
            }

            var mergeMap = new Dictionary<int, int>();
            foreach (var tid in tinyIds)
            {
                var map = contacts[tid];
                if (map.Count == 0)
                    continue;

                var tm = groups[tid];
                var bestTarget = map
                    .Where(p =>
                    {
                        var nm = groups[p.Key];
                        return tm.Comp1 == nm.Comp1 || tm.Comp1 == nm.Comp2 ||
                               tm.Comp2 == nm.Comp1 || tm.Comp2 == nm.Comp2;
                    })
                    .OrderByDescending(p => p.Value)
                    .ThenByDescending(p => counts.GetValueOrDefault(p.Key))
                    .ThenBy(p => p.Key)
                    .Select(p => p.Key)
                    .FirstOrDefault();

                if (bestTarget <= 0)
                    continue;

                while (mergeMap.TryGetValue(bestTarget, out var chained) && chained != tid)
                    bestTarget = chained;

                if (bestTarget != tid)
                    mergeMap[tid] = bestTarget;
            }

            if (mergeMap.Count == 0)
                break;

            for (var i = 0; i < length; i++)
            {
                var g = provisionalIds[i];
                if (g > 0 && mergeMap.TryGetValue(g, out var target))
                {
                    while (mergeMap.TryGetValue(target, out var chained))
                        target = chained;
                    provisionalIds[i] = target;
                }
            }
        }
    }

    private static void CarveWidenedStraitHubs(
        MaritimeDistanceField field,
        int[] provisionalIds,
        Dictionary<int, AxisGroupMeta> groups,
        ref int nextGroupId,
        double maxStraitHalfWidth,
        int minInnerSeaCells,
        int minStraitCells)
    {
        var width = field.Width;
        var height = field.Height;
        var length = width * height;
        var visited = new bool[length];
        var queue = new Queue<int>();

        for (var i = 0; i < length; i++)
        {
            if (provisionalIds[i] <= 0 || visited[i])
                continue;

            var clusterCells = new List<int>();
            var clusterGids = new HashSet<int>();
            var peakCell = i;
            var peakD = field.Clearance[i];

            visited[i] = true;
            queue.Enqueue(i);
            while (queue.Count > 0)
            {
                var curr = queue.Dequeue();
                clusterCells.Add(curr);
                clusterGids.Add(provisionalIds[curr]);
                if (field.Clearance[curr] > peakD)
                {
                    peakD = field.Clearance[curr];
                    peakCell = curr;
                }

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
                    if (provisionalIds[next] > 0 && !visited[next])
                    {
                        visited[next] = true;
                        queue.Enqueue(next);
                    }
                }
            }

            // Only carve hubs inside multi-strait clusters with a clear interior widening.
            if (clusterGids.Count < 2 || clusterCells.Count < minInnerSeaCells + minStraitCells * 2)
                continue;

            var minArmThroat = double.PositiveInfinity;
            foreach (var gid in clusterGids)
            {
                if (groups.TryGetValue(gid, out var meta) && meta.MinThroatD < minArmThroat)
                    minArmThroat = meta.MinThroatD;
            }

            if (peakD < Math.Max(4.5, maxStraitHalfWidth * 0.55) || peakD < minArmThroat * 1.45)
                continue;

            var clusterSet = new HashSet<int>(clusterCells);
            var coreCut = Math.Max(minArmThroat * 1.35, peakD * 0.62);

            // Step A: Flood the widened hub core around the clearance peak.
            var hubCore = new List<int>();
            var inCore = new HashSet<int> { peakCell };
            var coreQueue = new Queue<int>();
            coreQueue.Enqueue(peakCell);

            while (coreQueue.Count > 0)
            {
                var curr = coreQueue.Dequeue();
                hubCore.Add(curr);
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
                    if (clusterSet.Contains(next) && field.Clearance[next] >= coreCut && inCore.Add(next))
                        coreQueue.Enqueue(next);
                }
            }

            // Step B: Sweep from the hub core to the adjacent shorelines (shore-to-shore cross-section),
            // staying strictly inside clusterCells and bounded by each core cell's local clearance.
            var hubDist = new Dictionary<int, double>(hubCore.Count * 4);
            var hubAllow = new Dictionary<int, double>(hubCore.Count * 4);
            var pq = new PriorityQueue<int, double>();
            foreach (var c in hubCore)
            {
                hubDist[c] = 0.0;
                hubAllow[c] = field.Clearance[c] + 1.0;
                pq.Enqueue(c, 0.0);
            }

            while (pq.TryDequeue(out var curr, out var currDist))
            {
                if (currDist > hubDist[curr] + 1e-9)
                    continue;

                var allow = hubAllow[curr];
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
                    if (!clusterSet.Contains(next))
                        continue;

                    var step = Math.Sqrt((dx * sx) * (dx * sx) + dy * dy);
                    var nd = currDist + step;
                    if (nd > allow)
                        continue;

                    if (!hubDist.TryGetValue(next, out var prev) || nd + 1e-9 < prev)
                    {
                        hubDist[next] = nd;
                        hubAllow[next] = allow;
                        pq.Enqueue(next, nd);
                    }
                }
            }

            if (hubDist.Count < minInnerSeaCells)
                continue;

            // Step C: Verify carving out the hub leaves >= 2 valid strait arms around it.
            var remainingVisited = new HashSet<int>();
            var remainingArms = new List<List<int>>();
            var remQueue = new Queue<int>();

            foreach (var c in clusterCells)
            {
                if (hubDist.ContainsKey(c) || !remainingVisited.Add(c))
                    continue;

                var arm = new List<int>();
                remQueue.Enqueue(c);
                while (remQueue.Count > 0)
                {
                    var curr = remQueue.Dequeue();
                    arm.Add(curr);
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
                        if (clusterSet.Contains(next) && !hubDist.ContainsKey(next) && remainingVisited.Add(next))
                            remQueue.Enqueue(next);
                    }
                }

                if (arm.Count >= minStraitCells)
                    remainingArms.Add(arm);
            }

            if (remainingArms.Count < 2)
                continue;

            // Commit the carved hub back to non-strait water so MaritimeBasinSegmenter forms a small inner sea.
            foreach (var c in hubDist.Keys)
                provisionalIds[c] = 0;

            // Ensure each disconnected surviving arm gets its own distinct provisional strait ID.
            foreach (var arm in remainingArms)
            {
                var dominantGid = arm
                    .GroupBy(c => provisionalIds[c])
                    .OrderByDescending(g => g.Count())
                    .ThenBy(g => g.Key)
                    .First().Key;

                var parentMeta = groups[dominantGid];
                var newId = nextGroupId++;
                var minD = double.PositiveInfinity;
                foreach (var c in arm)
                {
                    provisionalIds[c] = newId;
                    if (field.Clearance[c] < minD)
                        minD = field.Clearance[c];
                }

                groups[newId] = new AxisGroupMeta
                {
                    Id = newId,
                    MinThroatD = double.IsFinite(minD) ? minD : parentMeta.MinThroatD,
                    DiffBarriers = parentMeta.DiffBarriers,
                    Comp1 = parentMeta.Comp1,
                    Comp2 = parentMeta.Comp2
                };
            }
        }
    }

    private static void SplitMultiMouthJunctionStraits(
        MaritimeDistanceField field,
        int[] provisionalIds,
        Dictionary<int, AxisGroupMeta> groups,
        ref int nextGroupId,
        int minPocketCells,
        int minStraitCells)
    {
        var width = field.Width;
        var height = field.Height;
        var (openCompId, openCompSizes) = LabelNonStraitComponents(field, provisionalIds);
        var groupCells = CollectGroupCells(provisionalIds);
        var allGroups = groupCells.Keys.ToHashSet();

        foreach (var (gid, cells) in groupCells.OrderBy(p => p.Key).ToList())
        {
            if (cells.Count < minStraitCells * 2)
                continue;

            var mouths = CollectSignificantMouths(
                field,
                gid,
                cells,
                provisionalIds,
                openCompId,
                openCompSizes,
                allGroups,
                minPocketCells);

            if (mouths.Count < 3)
                continue;

            // Multi-source geodesic partition from each mouth inside the strait body splits a
            // 3+-way junction cleanly into atomic arms meeting at the junction.
            var cellSet = new HashSet<int>(cells);
            var branchOf = new Dictionary<int, int>(cells.Count);
            var distOf = new Dictionary<int, double>(cells.Count);
            var pq = new PriorityQueue<(int Cell, int Branch), double>();

            for (var mIdx = 0; mIdx < mouths.Count; mIdx++)
            {
                var branchId = mIdx + 1;
                foreach (var bCell in mouths[mIdx])
                {
                    var bx = bCell % width;
                    var by = bCell / width;
                    foreach (var (dx, dy) in Offsets4)
                    {
                        var ny = by + dy;
                        if (ny < 0 || ny >= height)
                            continue;
                        var nx = bx + dx;
                        if (nx < 0 || nx >= width)
                        {
                            if (!field.WrapX)
                                continue;
                            nx = (nx % width + width) % width;
                        }

                        var inside = ny * width + nx;
                        if (!cellSet.Contains(inside))
                            continue;

                        if (!distOf.ContainsKey(inside))
                        {
                            distOf[inside] = 0.0;
                            branchOf[inside] = branchId;
                            pq.Enqueue((inside, branchId), 0.0);
                        }
                    }
                }
            }

            while (pq.TryDequeue(out var item, out var currDist))
            {
                if (currDist > distOf[item.Cell] + 1e-9)
                    continue;

                var cx = item.Cell % width;
                var cy = item.Cell / width;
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
                    if (!cellSet.Contains(next))
                        continue;

                    var step = Math.Sqrt((dx * sx) * (dx * sx) + dy * dy);
                    var nd = currDist + step;
                    if (!distOf.TryGetValue(next, out var prev) || nd + 1e-9 < prev)
                    {
                        distOf[next] = nd;
                        branchOf[next] = item.Branch;
                        pq.Enqueue((next, item.Branch), nd);
                    }
                }
            }

            var branchBuckets = new Dictionary<int, List<int>>();
            foreach (var cell in cells)
            {
                if (!branchOf.TryGetValue(cell, out var b))
                    continue;
                if (!branchBuckets.TryGetValue(b, out var list))
                {
                    list = [];
                    branchBuckets[b] = list;
                }

                list.Add(cell);
            }

            var validBranches = branchBuckets.Where(p => p.Value.Count >= minStraitCells).ToList();
            if (validBranches.Count < 2)
                continue;

            var parentMeta = groups[gid];
            var first = true;
            foreach (var (_, bCells) in validBranches.OrderBy(p => p.Key))
            {
                var targetId = first ? gid : nextGroupId++;
                first = false;

                var minD = double.PositiveInfinity;
                foreach (var c in bCells)
                {
                    provisionalIds[c] = targetId;
                    if (field.Clearance[c] < minD)
                        minD = field.Clearance[c];
                }

                if (targetId != gid)
                {
                    groups[targetId] = new AxisGroupMeta
                    {
                        Id = targetId,
                        MinThroatD = double.IsFinite(minD) ? minD : parentMeta.MinThroatD,
                        DiffBarriers = parentMeta.DiffBarriers,
                        Comp1 = parentMeta.Comp1,
                        Comp2 = parentMeta.Comp2
                    };
                }
                else if (double.IsFinite(minD))
                {
                    parentMeta.MinThroatD = minD;
                }
            }

            // Reassign any tiny unassigned/dropped branch cells back to the nearest surviving branch.
            foreach (var cell in cells)
            {
                if (branchOf.TryGetValue(cell, out var b) && branchBuckets[b].Count < minStraitCells)
                    provisionalIds[cell] = gid;
            }
        }
    }

    private static (int[] OpenCompId, List<int> OpenCompSizes) LabelNonStraitComponents(
        MaritimeDistanceField field,
        int[] provisionalIds)
    {
        var width = field.Width;
        var height = field.Height;
        var length = width * height;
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

        return (openCompId, openCompSizes);
    }

    private static Dictionary<int, List<int>> CollectGroupCells(int[] provisionalIds)
    {
        var groupCells = new Dictionary<int, List<int>>();
        for (var i = 0; i < provisionalIds.Length; i++)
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

        return groupCells;
    }

    private static List<List<int>> CollectSignificantMouths(
        MaritimeDistanceField field,
        int gid,
        List<int> cells,
        int[] provisionalIds,
        int[] openCompId,
        List<int> openCompSizes,
        HashSet<int> validStraits,
        int minPocketCells)
    {
        var width = field.Width;
        var height = field.Height;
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
            return [];

        var rawMouths = CountDistinctMouths(field, boundaryCells);
        var significant = new List<List<int>>();

        foreach (var mouth in rawMouths)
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

                var sid = provisionalIds[bCell];
                if (sid > 0 && sid != gid && validStraits.Contains(sid))
                {
                    touchesSignificant = true;
                    break;
                }
            }

            if (touchesSignificant)
                significant.Add(mouth);
        }

        return significant;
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

    private static void FillStraitEnclosedSlivers(
        MaritimeDistanceField field,
        int[] straitIds,
        List<StraitCandidate> accepted,
        int maxSingleStraitSliverCells,
        int minInnerSeaCells)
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

            if (adjacentStraitCounts.Count == 0)
                continue;

            // Preserve pockets connecting >= 2 distinct straits if they are large enough to be a small inner sea.
            var maxAbsorbCells = adjacentStraitCounts.Count >= 2
                ? minInnerSeaCells
                : maxSingleStraitSliverCells;

            if (pocket.Count < maxAbsorbCells)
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
