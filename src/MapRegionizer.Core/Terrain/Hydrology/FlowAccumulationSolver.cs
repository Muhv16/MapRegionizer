using MapRegionizer.Core.Climate;
using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Spatial;
using MapRegionizer.Core.Tectonics;
using static MapRegionizer.Core.Terrain.HydrologyGridMath;
using static MapRegionizer.Core.Terrain.HydrologyTerrainRules;

namespace MapRegionizer.Core.Terrain;

internal sealed class FlowAccumulationSolver
{
    private const double ExtremeAridEvaporationLengthKm = 1750.0;

    internal static double[] BuildLocalRunoff(
        MapMask mask,
        ElevationMap elevation,
        WaterBodyTopology topology,
        GeneratedLakeMap generatedLakes,
        ClimateRunoffEstimate? climate = null,
        HydrologyFastGrid? fastGrid = null)
    {
        var width = mask.Width;
        var height = mask.Height;
        var runoff = new double[width * height];
        var isLandMask = fastGrid?.IsLand;
        var isOceanMask = fastGrid?.IsOcean;
        var isSourceLandMask = fastGrid?.IsSourceLand;

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var index = row + x;
                var isOcean = isOceanMask is not null
                    ? isOceanMask[index]
                    : !mask.IsLand(new GridPoint(x, y)) && topology.IsOceanicWater(new GridPoint(x, y));
                if (isOcean)
                    continue;

                var isLand = isLandMask is not null ? isLandMask[index] : mask.IsLand(new GridPoint(x, y));
                var isGeneratedLake = isSourceLandMask is not null
                    ? isLand && !isSourceLandMask[index]
                    : generatedLakes.Contains(new GridPoint(x, y));

                if (elevation.HasWaterSurface(x, y) && !isGeneratedLake && !isLand)
                {
                    runoff[index] = climate is null
                        ? 0.25
                        : Math.Clamp(climate.Precipitation[index] * 0.45, 0.02, 0.45);
                    continue;
                }

                var heightMeters = Math.Max(0.0, elevation.GetBedElevation(x, y));
                var terrain = elevation.GetTerrainClass(x, y);
                var altitude = Math.Clamp(heightMeters / 2600.0, 0.0, 1.0);

                if (climate is not null)
                {
                    var physicalWetness = climate.GetPhysicalWetness(index);
                    var temperature = climate.MeanAnnualTemperature[index];
                    var aridity = climate.GetAridity(index);

                    var foothill = elevation.GetFoothillInfluence(x, y);
                    var basin = elevation.GetBasinInfluence(x, y);

                    // Steep wet catchments shed a larger fraction of precipitation as surface runoff;
                    // arid interiors lose most rainfall to evapotranspiration.
                    var runoffEfficiency = Math.Clamp(0.72 + altitude * 0.62 + foothill * 0.24 - basin * 0.10, 0.45, 1.55);
                    var effectiveRunoff = physicalWetness * 1.25 * runoffEfficiency * (1.0 - aridity * 0.62);

                    // Frozen polar interiors release less liquid runoff than temperate/alpine meltwater zones.
                    if (temperature < -12.0)
                        effectiveRunoff *= Math.Clamp(1.0 + (temperature + 12.0) / 24.0, 0.28, 1.0);

                    runoff[index] = Math.Clamp(effectiveRunoff, 0.02, 2.85);
                    continue;
                }

                var foothillFallback = elevation.GetFoothillInfluence(x, y) * 0.58;
                var pass = elevation.GetMountainPassPotential(x, y) * 0.42;
                var rough = Math.Clamp(1.0 - Math.Abs(elevation.GetRoughness(x, y) - 0.48) * 1.45, 0.12, 1.0) * 0.32;
                var basinEdge = elevation.GetBasinInfluence(x, y) * (terrain is TerrainClassKind.DryBasin ? -0.34 : 0.24);
                var ridgePenalty = elevation.GetRidgeContinuity(x, y) * (terrain == TerrainClassKind.Mountain ? 0.22 : 0.38);
                var terrainBonus = terrain switch
                {
                    TerrainClassKind.Mountain => 0.36,
                    TerrainClassKind.Highland => 0.24,
                    TerrainClassKind.AlluvialPlain => 0.16,
                    TerrainClassKind.DeltaCandidate => 0.18,
                    TerrainClassKind.DryBasin => -0.45,
                    TerrainClassKind.DesertPlateauCandidate => -0.22,
                    _ => 0.0
                };
                runoff[index] = Math.Clamp(0.42 + altitude * 0.78 + foothillFallback + pass + rough + basinEdge + terrainBonus - ridgePenalty, 0.04, 2.75);
            }
        }

        return runoff;
    }

    internal static double[] BuildTransmissionRetention(
        MapMask mask,
        int[] lakeIds,
        ClimateRunoffEstimate? climate,
        HydrologyFastGrid? fastGrid = null)
    {
        var width = mask.Width;
        var height = mask.Height;
        var length = width * height;
        var retention = new double[length];
        Array.Fill(retention, 1.0);
        if (climate is null)
            return retention;

        var isLandMask = fastGrid?.IsLand;
        var rows = fastGrid?.Metrics.Rows;
        var evapLengthKm = ExtremeAridEvaporationLengthKm * (fastGrid?.PlanetLengthScale ?? 1.0);

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            // Average D8 step length in physical km at this latitude row (cardinal + diagonal blend).
            var avgStepKm = rows is not null
                ? 0.5 * (rows[y].StepXKm + rows[y].StepYKm) * 1.12
                : 39.0;

            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                var isLand = isLandMask is not null ? isLandMask[idx] : mask.IsLand(new GridPoint(x, y));
                if (lakeIds[idx] > 0 || !isLand)
                    continue;

                // Resolution-invariant exponential evaporative transmission loss over physical km:
                // small desert washes dry out while major exotic rivers cross deserts consistently across grid sizes.
                // Floor at 0.96 guards ultra-coarse synthetic grids (> 75 km/cell) from single-step collapse.
                var aridity = climate.GetAridity(idx);
                if (aridity > 0.15)
                {
                    var aridIntensity = (aridity - 0.15) / 0.85;
                    retention[idx] = Math.Clamp(Math.Exp(-(avgStepKm * aridIntensity) / Math.Max(100.0, evapLengthKm)), 0.96, 1.0);
                }
            }
        }

        return retention;
    }

    /// <summary>
    /// Computes resolution-invariant area-weighted physical discharge in m^3/s along the current
    /// acyclic drainage graph (before river network thresholding) in O(N) topological order.
    /// </summary>
    internal static double[] ComputePhysicalDischargeM3PerSec(
        HydrologyGenerationContext context,
        int[] flowDirections,
        double[] localRunoff,
        double[] transmissionRetention,
        double[]? incomingBoundaryRunoff)
    {
        var fastGrid = context.GetFastGrid();
        var width = context.Width;
        var height = context.Height;
        var length = width * height;
        var leftX = fastGrid.LeftX;
        var rightX = fastGrid.RightX;
        var isOcean = fastGrid.IsOcean;
        var rows = fastGrid.Metrics.Rows;

        var downstream = new int[length];
        var indegree = new int[length];
        var discharge = new double[length];

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            var cellAreaKm2 = rows[y].AreaKm2;
            var runoffToQ = cellAreaKm2 * HydrologySpatialMetrics.SpecificRunoffM3PerSecPerKm2;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                if (!isOcean[idx])
                {
                    var runoff = localRunoff[idx];
                    if (incomingBoundaryRunoff is not null && incomingBoundaryRunoff[idx] > 0.0)
                        runoff += incomingBoundaryRunoff[idx];
                    discharge[idx] = Math.Max(0.0, runoff) * runoffToQ;
                }

                var next = DownstreamIndexFast(idx, flowDirections[idx], width, height, leftX, rightX);
                downstream[idx] = next;
                if (next >= 0 && next < length)
                    indegree[next]++;
            }
        }

        var queue = new Queue<int>();
        for (var i = 0; i < length; i++)
        {
            if (indegree[i] == 0)
                queue.Enqueue(i);
        }

        while (queue.Count > 0)
        {
            var u = queue.Dequeue();
            var v = downstream[u];
            if (v < 0 || v >= length)
                continue;

            discharge[v] += discharge[u] * transmissionRetention[u];
            indegree[v]--;
            if (indegree[v] == 0)
                queue.Enqueue(v);
        }

        return discharge;
    }

    internal static double[] AccumulateFlow(int[] flowDirections, double[] localRunoff, int width, int height, IGridTopology? topology = null)
    {
        topology ??= new CylindricalXTopology(width, height);
        BuildHorizontalNeighbors(width, topology, out var leftX, out var rightX);
        var length = flowDirections.Length;
        var indegree = new int[length];
        for (var index = 0; index < length; index++)
        {
            var downstream = DownstreamIndexFast(index, flowDirections[index], width, height, leftX, rightX);
            if (downstream >= 0)
                indegree[downstream]++;
        }

        var accumulation = localRunoff.ToArray();
        var queue = new Queue<int>();
        for (var index = 0; index < length; index++)
        {
            if (indegree[index] == 0)
                queue.Enqueue(index);
        }

        while (queue.Count > 0)
        {
            var index = queue.Dequeue();
            var downstream = DownstreamIndexFast(index, flowDirections[index], width, height, leftX, rightX);
            if (downstream < 0)
                continue;

            accumulation[downstream] += accumulation[index];
            indegree[downstream]--;
            if (indegree[downstream] == 0)
                queue.Enqueue(downstream);
        }

        return accumulation;
    }

    internal static UpstreamAdjacency BuildUpstreamAdjacency(int[] flowDirections, int width, int height, HydrologyFastGrid fastGrid) =>
        UpstreamAdjacency.BuildFromFlowDirections(flowDirections, width, height, fastGrid.LeftX, fastGrid.RightX);

    internal static int[] BuildLongestUpstreamDepths(
        int[] flowDirections,
        UpstreamAdjacency upstream,
        int[] lakeIds,
        HydrologyFastGrid fastGrid,
        out double[] upstreamLengthKm)
    {
        var width = fastGrid.Width;
        var height = fastGrid.Height;
        var length = flowDirections.Length;
        var leftX = fastGrid.LeftX;
        var rightX = fastGrid.RightX;
        var isLand = fastGrid.IsLand;
        var isOcean = fastGrid.IsOcean;
        var rows = fastGrid.Metrics.Rows;

        var depth = new int[length];
        upstreamLengthKm = new double[length];
        var remaining = new int[length];
        var queue = new Queue<int>();

        for (var index = 0; index < length; index++)
        {
            if (!isLand[index] || isOcean[index] || lakeIds[index] > 0)
                continue;

            var validUpstream = 0;
            foreach (var upstreamIndex in upstream.GetUpstream(index))
            {
                if (isLand[upstreamIndex] && !isOcean[upstreamIndex] && lakeIds[upstreamIndex] <= 0)
                    validUpstream++;
            }

            remaining[index] = validUpstream;
            depth[index] = 1;
            if (validUpstream == 0)
                queue.Enqueue(index);
        }

        while (queue.Count > 0)
        {
            var index = queue.Dequeue();
            var dir = flowDirections[index];
            var downstream = DownstreamIndexFast(index, dir, width, height, leftX, rightX);
            if (downstream < 0)
                continue;

            if (!isLand[downstream] || isOcean[downstream] || lakeIds[downstream] > 0)
                continue;

            var uy = index / width;
            var vy = downstream / width;
            var stepKm = TectonicSpatialMath.StepCostKm(rows, uy, vy, DirDx[dir], DirDy[dir]);
            var candidateLen = upstreamLengthKm[index] + stepKm;
            if (candidateLen > upstreamLengthKm[downstream])
                upstreamLengthKm[downstream] = candidateLen;

            var candidateDepth = depth[index] + 1;
            if (candidateDepth > depth[downstream])
                depth[downstream] = candidateDepth;

            remaining[downstream]--;
            if (remaining[downstream] == 0)
                queue.Enqueue(downstream);
        }

        return depth;
    }

    internal static List<int> BuildLongestUpstreamPath(
        int mouthIndex,
        UpstreamAdjacency upstream,
        int[] upstreamDepths,
        double[] primaryDischarge,
        int[] lakeIds,
        HydrologyFastGrid fastGrid)
    {
        var path = new List<int>();
        var current = mouthIndex;
        var seen = new HashSet<int>();
        var isLand = fastGrid.IsLand;
        var isOcean = fastGrid.IsOcean;

        while (current >= 0 && current < upstream.CellCount && seen.Add(current))
        {
            path.Add(current);
            var best = -1;
            var bestPrimary = double.NegativeInfinity;
            var bestSecondary = double.NegativeInfinity;

            foreach (var candidate in upstream.GetUpstream(current))
            {
                if (lakeIds[candidate] > 0 || !isLand[candidate] || isOcean[candidate])
                    continue;

                var primary = (double)upstreamDepths[candidate];
                var secondary = primaryDischarge[candidate];
                if (best < 0 ||
                    primary > bestPrimary ||
                    (primary == bestPrimary && secondary > bestSecondary) ||
                    (primary == bestPrimary && secondary == bestSecondary && candidate < best))
                {
                    best = candidate;
                    bestPrimary = primary;
                    bestSecondary = secondary;
                }
            }

            if (best < 0)
                break;

            current = best;
        }

        return path;
    }

    /// <summary>
    /// Selects the primary upstream branch strictly by physical drainage hierarchy
    /// (upstream length and accumulated discharge) with deterministic index tie-breaking.
    /// </summary>
    internal static int SelectPrimaryUpstream(
        IEnumerable<int> candidates,
        int[] upstreamDepths,
        double[] accumulation,
        bool preferDepth)
    {
        var best = -1;
        var bestPrimary = double.NegativeInfinity;
        var bestSecondary = double.NegativeInfinity;

        foreach (var candidate in candidates)
        {
            var primary = preferDepth ? upstreamDepths[candidate] : accumulation[candidate];
            var secondary = preferDepth ? accumulation[candidate] : upstreamDepths[candidate];

            if (best < 0 ||
                primary > bestPrimary ||
                (primary == bestPrimary && secondary > bestSecondary) ||
                (primary == bestPrimary && secondary == bestSecondary && candidate < best))
            {
                best = candidate;
                bestPrimary = primary;
                bestSecondary = secondary;
            }
        }

        return best;
    }

    internal static List<int>[] BuildUpstreamLists(int[] flowDirections, int width, int height, IGridTopology? topology = null)
    {
        topology ??= new CylindricalXTopology(width, height);
        BuildHorizontalNeighbors(width, topology, out var leftX, out var rightX);
        var upstream = Enumerable.Range(0, flowDirections.Length).Select(_ => new List<int>()).ToArray();
        for (var index = 0; index < flowDirections.Length; index++)
        {
            var downstream = DownstreamIndexFast(index, flowDirections[index], width, height, leftX, rightX);
            if (downstream >= 0 && downstream < flowDirections.Length)
                upstream[downstream].Add(index);
        }

        return upstream;
    }
}
