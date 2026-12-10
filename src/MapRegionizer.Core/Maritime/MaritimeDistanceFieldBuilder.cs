using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;

namespace MapRegionizer.Core.Maritime;

internal sealed class MaritimeDistanceField
{
    public MaritimeDistanceField(
        int width,
        int height,
        bool wrapX,
        bool[] isOceanic,
        double[] rowScaleX,
        int[] barrierComponentIds,
        int[] coastRingIds,
        int[] coastArcPos,
        int[] coastRingLengths,
        double[] clearance,
        int[] nearestBarrierCell,
        int oceanicCellCount)
    {
        Width = width;
        Height = height;
        WrapX = wrapX;
        IsOceanic = isOceanic;
        RowScaleX = rowScaleX;
        BarrierComponentIds = barrierComponentIds;
        CoastRingIds = coastRingIds;
        CoastArcPos = coastArcPos;
        CoastRingLengths = coastRingLengths;
        Clearance = clearance;
        NearestBarrierCell = nearestBarrierCell;
        OceanicCellCount = oceanicCellCount;
    }

    public int Width { get; }
    public int Height { get; }
    public bool WrapX { get; }
    public bool[] IsOceanic { get; }
    public double[] RowScaleX { get; }
    public int[] BarrierComponentIds { get; }
    public int[] CoastRingIds { get; }
    public int[] CoastArcPos { get; }
    public int[] CoastRingLengths { get; }
    public double[] Clearance { get; }
    public int[] NearestBarrierCell { get; }
    public int OceanicCellCount { get; }

    public double WrappedDeltaX(double dx)
    {
        if (!WrapX)
            return dx;

        var half = Width * 0.5;
        if (dx > half)
            return dx - Width;
        if (dx < -half)
            return dx + Width;
        return dx;
    }

    public double MetricDistance(int indexA, int indexB)
    {
        var ax = indexA % Width;
        var ay = indexA / Width;
        var bx = indexB % Width;
        var by = indexB / Width;
        var dx = WrappedDeltaX(bx - ax) * ((RowScaleX[ay] + RowScaleX[by]) * 0.5);
        var dy = by - ay;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    public double CoastArcDistance(int barrierIndexA, int barrierIndexB)
    {
        var ringA = CoastRingIds[barrierIndexA];
        var ringB = CoastRingIds[barrierIndexB];
        if (ringA <= 0 || ringB <= 0 || ringA != ringB)
            return double.PositiveInfinity;

        var length = CoastRingLengths[ringA];
        if (length <= 0)
            return double.PositiveInfinity;

        var diff = Math.Abs(CoastArcPos[barrierIndexA] - CoastArcPos[barrierIndexB]);
        return Math.Min(diff, length - diff);
    }
}

internal static class MaritimeDistanceFieldBuilder
{
    public static MaritimeDistanceField Build(
        int width,
        int height,
        bool[] isOceanic,
        bool wrapX,
        double[] rowScaleX,
        MaritimeZoneGenerationOptions options)
    {
        var length = width * height;
        var oceanicCount = 0;
        for (var i = 0; i < length; i++)
        {
            if (isOceanic[i])
                oceanicCount++;
        }

        var minBarrierCells = Math.Max(4, (int)Math.Round(oceanicCount * options.MinBarrierIslandAreaRatio));
        return BuildForMinBarrierCells(width, height, isOceanic, wrapX, rowScaleX, minBarrierCells, indexCoastRings: true);
    }

    public static MaritimeDistanceField BuildForMacroContinents(
        int width,
        int height,
        bool[] isOceanic,
        bool wrapX,
        double[] rowScaleX,
        MaritimeZoneGenerationOptions options)
    {
        var totalCells = width * height;
        var minContinentCells = Math.Max(16, (int)Math.Round(totalCells * options.OceanMinContinentAreaRatio));
        var field = BuildForMinBarrierCells(width, height, isOceanic, wrapX, rowScaleX, minContinentCells, indexCoastRings: false);

        // If no landmass met the macro-continent threshold (e.g. an archipelago-only map),
        // fall back to regular barrier filtering so ocean basins still respect island barriers.
        var hasBarrier = false;
        for (var i = 0; i < field.BarrierComponentIds.Length; i++)
        {
            if (field.BarrierComponentIds[i] > 0)
            {
                hasBarrier = true;
                break;
            }
        }

        if (!hasBarrier)
        {
            var fallbackMin = Math.Max(4, (int)Math.Round(field.OceanicCellCount * options.MinBarrierIslandAreaRatio));
            return BuildForMinBarrierCells(width, height, isOceanic, wrapX, rowScaleX, fallbackMin, indexCoastRings: false);
        }

        return field;
    }

    private static MaritimeDistanceField BuildForMinBarrierCells(
        int width,
        int height,
        bool[] isOceanic,
        bool wrapX,
        double[] rowScaleX,
        int minBarrierCells,
        bool indexCoastRings)
    {
        var length = width * height;
        var oceanicCount = 0;
        for (var i = 0; i < length; i++)
        {
            if (isOceanic[i])
                oceanicCount++;
        }

        var barrierComponentIds = LabelSignificantBarriers(width, height, isOceanic, wrapX, minBarrierCells);
        var (coastRingIds, coastArcPos, coastRingLengths) = indexCoastRings
            ? IndexCoastlineRings(width, height, barrierComponentIds, wrapX)
            : (new int[length], new int[length], new int[] { 0 });
        var (clearance, nearestBarrier) = ComputeExactDistanceAndFeatureTransform(width, height, barrierComponentIds, wrapX, rowScaleX);

        return new MaritimeDistanceField(
            width,
            height,
            wrapX,
            isOceanic,
            rowScaleX,
            barrierComponentIds,
            coastRingIds,
            coastArcPos,
            coastRingLengths,
            clearance,
            nearestBarrier,
            oceanicCount);
    }

    public static double[] BuildRowScaleX(MapSpatialContext spatialContext, int width, int height)
    {
        var scaleX = new double[height];
        var reference = spatialContext.SpatialReference;
        if (reference.WorldModel.Kind != WorldModelKind.Spherical ||
            reference.GridMapping != GridMappingKind.Equirectangular)
        {
            Array.Fill(scaleX, 1.0);
            return scaleX;
        }

        var lonPerCell = reference.Longitude.SpanDegrees / Math.Max(1, width);
        var latPerCell = reference.Coverage.LatitudeSpan / Math.Max(1, height);
        var aspect = latPerCell > 1e-9 ? lonPerCell / latPerCell : 1.0;

        for (var y = 0; y < height; y++)
        {
            var latDeg = reference.NorthLatitude - ((y + 0.5) / height) * reference.Coverage.LatitudeSpan;
            var cosLat = Math.Cos(latDeg * Math.PI / 180.0);
            scaleX[y] = Math.Clamp(cosLat * aspect, 0.2, 4.0);
        }

        return scaleX;
    }

    private static int[] LabelSignificantBarriers(int width, int height, bool[] isOceanic, bool wrapX, int minBarrierCells)
    {
        var length = width * height;
        var componentIds = new int[length];
        var nextId = 1;
        var queue = new int[length];
        var componentCells = new List<int>(256);
        var tail = 0;

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var start = row + x;
                if (isOceanic[start] || componentIds[start] != 0)
                    continue;

                componentCells.Clear();
                var head = 0;
                tail = 0;
                queue[tail++] = start;
                componentIds[start] = -1;

                while (head < tail)
                {
                    var current = queue[head++];
                    componentCells.Add(current);
                    var cx = current % width;
                    var cy = current / width;

                    TryEnqueue(cx - 1, cy);
                    TryEnqueue(cx + 1, cy);
                    TryEnqueue(cx, cy - 1);
                    TryEnqueue(cx, cy + 1);
                }

                var assignedId = componentCells.Count >= minBarrierCells ? nextId++ : -2;
                foreach (var cell in componentCells)
                    componentIds[cell] = assignedId;
            }
        }

        for (var i = 0; i < length; i++)
        {
            if (componentIds[i] < 0)
                componentIds[i] = 0;
        }

        return componentIds;

        void TryEnqueue(int nx, int ny)
        {
            if (ny < 0 || ny >= height)
                return;

            if (nx < 0 || nx >= width)
            {
                if (!wrapX)
                    return;

                nx = (nx % width + width) % width;
            }

            var next = ny * width + nx;
            if (isOceanic[next] || componentIds[next] != 0)
                return;

            componentIds[next] = -1;
            queue[tail++] = next;
        }
    }

    private static (int[] RingIds, int[] ArcPos, int[] RingLengths) IndexCoastlineRings(
        int width,
        int height,
        int[] barrierComponentIds,
        bool wrapX)
    {
        var length = width * height;
        var ringIds = new int[length];
        var arcPos = new int[length];

        // Directed boundary edges keep the barrier cell on the RIGHT side:
        // dir 0 = East (top edge of barrier), 1 = South (right edge), 2 = West (bottom edge), 3 = North (left edge).
        var vertexWidth = wrapX ? width : width + 1;
        var vertexHeight = height + 1;
        var edgePresent = new byte[vertexWidth * vertexHeight * 4];
        var edgeOwnerCell = new int[vertexWidth * vertexHeight * 4];

        bool IsBarrier(int x, int y)
        {
            if (y < 0 || y >= height)
                return false;
            if (x < 0 || x >= width)
            {
                if (!wrapX)
                    return false;
                x = (x % width + width) % width;
            }

            return barrierComponentIds[y * width + x] > 0;
        }

        int VertexIndex(int vx, int vy)
        {
            if (wrapX)
                vx = (vx % width + width) % width;
            return vy * vertexWidth + vx;
        }

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var cell = row + x;
                if (barrierComponentIds[cell] <= 0)
                    continue;

                if (!IsBarrier(x, y - 1))
                {
                    var slot = VertexIndex(x, y) * 4 + 0;
                    edgePresent[slot] = 1;
                    edgeOwnerCell[slot] = cell;
                }

                if (!IsBarrier(x + 1, y))
                {
                    var slot = VertexIndex(x + 1, y) * 4 + 1;
                    edgePresent[slot] = 1;
                    edgeOwnerCell[slot] = cell;
                }

                if (!IsBarrier(x, y + 1))
                {
                    var slot = VertexIndex(x + 1, y + 1) * 4 + 2;
                    edgePresent[slot] = 1;
                    edgeOwnerCell[slot] = cell;
                }

                if (!IsBarrier(x - 1, y))
                {
                    var slot = VertexIndex(x, y + 1) * 4 + 3;
                    edgePresent[slot] = 1;
                    edgeOwnerCell[slot] = cell;
                }
            }
        }

        var ringLengths = new List<int> { 0 };
        var visited = new byte[edgePresent.Length];
        var stepDx = new[] { 1, 0, -1, 0 };
        var stepDy = new[] { 0, 1, 0, -1 };

        for (var vy = 0; vy < vertexHeight; vy++)
        {
            for (var vx = 0; vx < vertexWidth; vx++)
            {
                var vIndex = vy * vertexWidth + vx;
                for (var startDir = 0; startDir < 4; startDir++)
                {
                    var startSlot = vIndex * 4 + startDir;
                    if (edgePresent[startSlot] == 0 || visited[startSlot] != 0)
                        continue;

                    var ringId = ringLengths.Count;
                    var cx = vx;
                    var cy = vy;
                    var dir = startDir;
                    var steps = 0;

                    while (true)
                    {
                        var slot = VertexIndex(cx, cy) * 4 + dir;
                        if (visited[slot] != 0)
                            break;

                        visited[slot] = 1;
                        var owner = edgeOwnerCell[slot];
                        if (ringIds[owner] == 0)
                        {
                            ringIds[owner] = ringId;
                            arcPos[owner] = steps;
                        }

                        steps++;
                        cx += stepDx[dir];
                        cy += stepDy[dir];
                        if (wrapX)
                            cx = (cx % width + width) % width;

                        // Turn right-most (barrier stays on right): right, straight, left, back.
                        var nextV = VertexIndex(cx, cy);
                        var nextDir = -1;
                        var turnOrder = (dir + 1) & 3;
                        for (var t = 0; t < 4; t++)
                        {
                            var cand = (turnOrder - t) & 3;
                            var candSlot = nextV * 4 + cand;
                            if (edgePresent[candSlot] != 0 && visited[candSlot] == 0)
                            {
                                nextDir = cand;
                                break;
                            }
                        }

                        if (nextDir < 0)
                            break;

                        dir = nextDir;
                    }

                    ringLengths.Add(steps);
                }
            }
        }

        return (ringIds, arcPos, ringLengths.ToArray());
    }

    private static (double[] Clearance, int[] NearestBarrier) ComputeExactDistanceAndFeatureTransform(
        int width,
        int height,
        int[] barrierComponentIds,
        bool wrapX,
        double[] rowScaleX)
    {
        var length = width * height;
        var colDist = new int[length];
        var colSrcY = new int[length];
        const int inf = 1_000_000_000;
        var hasAnyBarrier = false;

        // Pass 1: Vertical 1D EDT per column.
        for (var x = 0; x < width; x++)
        {
            var lastY = -1;
            for (var y = 0; y < height; y++)
            {
                var idx = y * width + x;
                if (barrierComponentIds[idx] > 0)
                {
                    hasAnyBarrier = true;
                    lastY = y;
                    colDist[idx] = 0;
                    colSrcY[idx] = y;
                }
                else if (lastY >= 0)
                {
                    colDist[idx] = y - lastY;
                    colSrcY[idx] = lastY;
                }
                else
                {
                    colDist[idx] = inf;
                    colSrcY[idx] = -1;
                }
            }

            var nextY = -1;
            for (var y = height - 1; y >= 0; y--)
            {
                var idx = y * width + x;
                if (barrierComponentIds[idx] > 0)
                {
                    nextY = y;
                }
                else if (nextY >= 0)
                {
                    var d = nextY - y;
                    if (d < colDist[idx])
                    {
                        colDist[idx] = d;
                        colSrcY[idx] = nextY;
                    }
                }
            }
        }

        var clearance = new double[length];
        var nearestBarrier = new int[length];
        if (!hasAnyBarrier)
        {
            var fallback = Math.Sqrt((double)width * height);
            Array.Fill(clearance, fallback);
            Array.Fill(nearestBarrier, -1);
            return (clearance, nearestBarrier);
        }

        // Pass 2: Horizontal Felzenszwalb-Huttenlocher exact parabola lower envelope per row.
        var pad = wrapX ? (width + 1) / 2 : 0;
        var totalLen = width + 2 * pad;
        var g = new double[totalLen];
        var v = new int[totalLen];
        var z = new double[totalLen + 1];

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            var s = rowScaleX[y];
            var s2 = s * s;

            for (var u = 0; u < totalLen; u++)
            {
                var sx = wrapX ? ((u - pad) % width + width) % width : u;
                var d = colDist[row + sx];
                g[u] = d >= inf ? double.PositiveInfinity : (double)d * d;
            }

            var k = -1;
            for (var u = 0; u < totalLen; u++)
            {
                if (double.IsPositiveInfinity(g[u]))
                    continue;

                if (k < 0)
                {
                    k = 0;
                    v[0] = u;
                    z[0] = double.NegativeInfinity;
                    z[1] = double.PositiveInfinity;
                    continue;
                }

                while (k >= 0)
                {
                    var vk = v[k];
                    var intersection = ((g[u] + s2 * u * u) - (g[vk] + s2 * vk * vk)) / (2.0 * s2 * (u - vk));
                    if (intersection <= z[k])
                    {
                        k--;
                    }
                    else
                    {
                        k++;
                        v[k] = u;
                        z[k] = intersection;
                        z[k + 1] = double.PositiveInfinity;
                        break;
                    }
                }

                if (k < 0)
                {
                    k = 0;
                    v[0] = u;
                    z[0] = double.NegativeInfinity;
                    z[1] = double.PositiveInfinity;
                }
            }

            var queryK = 0;
            for (var x = 0; x < width; x++)
            {
                var q = pad + x;
                while (z[queryK + 1] < q)
                    queryK++;

                var bestU = v[queryK];
                var bx = wrapX ? ((bestU - pad) % width + width) % width : bestU;
                var by = colSrcY[row + bx];
                var dx = q - bestU;
                var distSq = s2 * dx * dx + g[bestU];

                var idx = row + x;
                clearance[idx] = Math.Sqrt(Math.Max(0.0, distSq));
                nearestBarrier[idx] = by >= 0 ? by * width + bx : -1;
            }
        }

        return (clearance, nearestBarrier);
    }
}
