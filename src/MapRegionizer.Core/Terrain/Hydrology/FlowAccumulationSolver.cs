using MapRegionizer.Core.Climate;
using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Spatial;
using static MapRegionizer.Core.Terrain.HydrologyGridMath;
using static MapRegionizer.Core.Terrain.HydrologyTerrainRules;

namespace MapRegionizer.Core.Terrain;

internal sealed class FlowAccumulationSolver
{
    internal static double[] BuildLocalRunoff(
        MapMask mask,
        ElevationMap elevation,
        WaterBodyTopology topology,
        GeneratedLakeMap generatedLakes,
        ClimateRunoffEstimate? climate = null)
    {
        var runoff = new double[mask.Width * mask.Height];
        for (var y = 0; y < mask.Height; y++)
        {
            for (var x = 0; x < mask.Width; x++)
            {
                var point = new GridPoint(x, y);
                var index = y * mask.Width + x;
                if (!mask.IsLand(point) && topology.IsOceanicWater(point))
                    continue;

                if (elevation.HasWaterSurface(point) && !generatedLakes.Contains(point) && !mask.IsLand(point))
                {
                    runoff[index] = climate is null
                        ? 0.25
                        : Math.Clamp(climate.Precipitation[index] * 0.45, 0.02, 0.45);
                    continue;
                }

                var height = Math.Max(0.0, elevation.GetBedElevation(point));
                var terrain = elevation.GetTerrainClass(point);
                var altitude = Math.Clamp(height / 2600.0, 0, 1);

                if (climate is not null)
                {
                    var physicalWetness = climate.GetPhysicalWetness(index);
                    var temperature = climate.MeanAnnualTemperature[index];
                    var aridity = climate.GetAridity(index);

                    var foothill = elevation.GetFoothillInfluence(point);
                    var basin = elevation.GetBasinInfluence(point);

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

                var foothillFallback = elevation.GetFoothillInfluence(point) * 0.58;
                var pass = elevation.GetMountainPassPotential(point) * 0.42;
                var rough = Math.Clamp(1.0 - Math.Abs(elevation.GetRoughness(point) - 0.48) * 1.45, 0.12, 1.0) * 0.32;
                var basinEdge = elevation.GetBasinInfluence(point) * (terrain is TerrainClassKind.DryBasin ? -0.34 : 0.24);
                var ridgePenalty = elevation.GetRidgeContinuity(point) * (terrain == TerrainClassKind.Mountain ? 0.22 : 0.38);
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
        ClimateRunoffEstimate? climate)
    {
        var length = mask.Width * mask.Height;
        var retention = new double[length];
        Array.Fill(retention, 1.0);
        if (climate is null)
            return retention;

        for (var y = 0; y < mask.Height; y++)
        {
            var row = y * mask.Width;
            for (var x = 0; x < mask.Width; x++)
            {
                var idx = row + x;
                if (lakeIds[idx] > 0 || !mask.IsLand(new GridPoint(x, y)))
                    continue;

                // Channels crossing hot arid belts experience gradual evaporative transmission loss
                // (~2.4%/cell in extreme desert, 0% in humid climates).
                var aridity = climate.GetAridity(idx);
                if (aridity > 0.15)
                    retention[idx] = 1.0 - (aridity - 0.15) / 0.85 * 0.024;
            }
        }

        return retention;
    }

    internal static double[] AccumulateFlow(int[] flowDirections, double[] localRunoff, int width, int height, IGridTopology? topology = null)
    {
        topology ??= new CylindricalXTopology(width, height);
        var length = flowDirections.Length;
        var indegree = new int[length];
        for (var index = 0; index < length; index++)
        {
            var downstream = DownstreamIndex(index, flowDirections[index], topology);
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
            var downstream = DownstreamIndex(index, flowDirections[index], topology);
            if (downstream < 0)
                continue;

            accumulation[downstream] += accumulation[index];
            indegree[downstream]--;
            if (indegree[downstream] == 0)
                queue.Enqueue(downstream);
        }

        return accumulation;
    }

    internal static int[] BuildLongestUpstreamDepths(
        int[] flowDirections,
        List<int>[] upstream,
        int[] lakeIds,
        MapMask mask,
        WaterBodyTopology topology,
        int width,
        int height,
        IGridTopology? gridTopology = null)
    {
        gridTopology ??= new CylindricalXTopology(width, height);
        var depth = new int[flowDirections.Length];
        var remaining = new int[flowDirections.Length];
        var queue = new Queue<int>();
        for (var index = 0; index < flowDirections.Length; index++)
        {
            var point = new GridPoint(index % width, index / width);
            if (!IsRenderableRiverLand(point, mask, topology, lakeIds))
                continue;

            var validUpstream = 0;
            foreach (var upstreamIndex in upstream[index])
            {
                var upstreamPoint = new GridPoint(upstreamIndex % width, upstreamIndex / width);
                if (IsRenderableRiverLand(upstreamPoint, mask, topology, lakeIds))
                    validUpstream++;
            }

            remaining[index] = validUpstream;
            if (validUpstream == 0)
                queue.Enqueue(index);
            depth[index] = 1;
        }

        while (queue.Count > 0)
        {
            var index = queue.Dequeue();
            var downstream = DownstreamIndex(index, flowDirections[index], gridTopology);
            if (downstream < 0)
                continue;

            var downstreamPoint = new GridPoint(downstream % width, downstream / width);
            if (!IsRenderableRiverLand(downstreamPoint, mask, topology, lakeIds))
                continue;

            depth[downstream] = Math.Max(depth[downstream], depth[index] + 1);
            remaining[downstream]--;
            if (remaining[downstream] == 0)
                queue.Enqueue(downstream);
        }

        return depth;
    }

    internal static bool IsLongRiverMouthCandidate(
        int index,
        int[] flowDirections,
        byte[] riverCells,
        int[] basinIds,
        Dictionary<int, DrainageBasin> basinById,
        HashSet<int> allowedRiverBasins,
        int[] lakeIds,
        MapMask mask,
        WaterBodyTopology topology,
        int width,
        int height,
        IGridTopology? gridTopology = null)
    {
        gridTopology ??= new CylindricalXTopology(width, height);
        var point = new GridPoint(index % width, index / width);
        if (!IsRenderableRiverLand(point, mask, topology, lakeIds) || !allowedRiverBasins.Contains(basinIds[index]))
            return false;
        if (!basinById.TryGetValue(basinIds[index], out var basin) ||
            basin.TargetKind is DrainageTargetKind.EndorheicDryBasin)
            return false;

        var downstream = DownstreamIndex(index, flowDirections[index], gridTopology);
        if (downstream < 0)
            return false;

        var downstreamPoint = new GridPoint(downstream % width, downstream / width);
        if (IsWaterTarget(downstreamPoint, mask, topology, lakeIds))
            return true;

        return riverCells[index] != 0 && riverCells[downstream] == 0;
    }

    internal static List<int> BuildLongestUpstreamPath(
        int mouthIndex,
        List<int>[] upstream,
        int[] upstreamDepths,
        double[] accumulation,
        int[] lakeIds,
        MapMask mask,
        WaterBodyTopology topology,
        int width,
        IGridTopology? gridTopology = null)
    {
        var path = new List<int>();
        var current = mouthIndex;
        var seen = new HashSet<int>();
        while (current >= 0 && current < upstream.Length && seen.Add(current))
        {
            path.Add(current);
            var next = SelectPrimaryUpstream(
                upstream[current]
                    .Where(i => lakeIds[i] <= 0)
                    .Where(i =>
                    {
                        var point = new GridPoint(i % width, i / width);
                        return IsRenderableRiverLand(point, mask, topology, lakeIds);
                    }),
                upstreamDepths,
                accumulation,
                preferDepth: true);

            if (next < 0)
                break;

            current = next;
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
        var upstream = Enumerable.Range(0, flowDirections.Length).Select(_ => new List<int>()).ToArray();
        for (var index = 0; index < flowDirections.Length; index++)
        {
            var downstream = DownstreamIndex(index, flowDirections[index], topology ?? new CylindricalXTopology(width, height));
            if (downstream >= 0 && downstream < flowDirections.Length)
                upstream[downstream].Add(index);
        }

        return upstream;
    }
}
