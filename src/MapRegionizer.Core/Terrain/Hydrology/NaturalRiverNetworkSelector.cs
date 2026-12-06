using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;
using static MapRegionizer.Core.Terrain.FlowAccumulationSolver;
using static MapRegionizer.Core.Terrain.HydrologyGridMath;
using static MapRegionizer.Core.Terrain.HydrologyTerrainRules;

namespace MapRegionizer.Core.Terrain;

/// <summary>
/// Extracts the visible river network directly from physical discharge accumulation
/// (climate-driven runoff minus arid transmission loss) using Montgomery-Dietrich
/// channel-initiation thresholding followed by topological leaf-twig pruning.
/// Replaces manual mountain slope quotas, forced long-river planners, and tributary injectors.
/// </summary>
internal sealed class NaturalRiverNetworkSelector
{
    internal byte[] SelectRiverCells(
        HydrologyGenerationContext context,
        double[] hydroSurface,
        double[] accumulation,
        int[] flowDirections,
        int[] basinIds,
        HashSet<int> allowedRiverBasins,
        int[] lakeIds,
        LandComponentMap landComponents,
        List<int>[] upstream)
    {
        var width = context.Width;
        var height = context.Height;
        var length = width * height;
        var riverCells = new byte[length];
        var options = context.Options;
        var gridTopology = context.GridTopology;

        if (options.RiverDensity <= 0.0 || options.TributaryDensity <= 0.0)
            return riverCells;

        var landCellCount = 0;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                if (IsRenderableRiverLand(new GridPoint(x, y), context.Mask, context.Topology, lakeIds))
                    landCellCount++;
            }
        }

        if (landCellCount == 0)
            return riverCells;

        // Global physical channel-initiation discharge scale, modulated by map land area and user density.
        var densityScale = Math.Max(0.15, options.RiverDensity) * Math.Clamp(Math.Sqrt(Math.Max(0.25, options.MajorRiverCountMultiplier)), 0.5, 2.0);
        var globalThreshold = Math.Clamp(Math.Sqrt(landCellCount) * 0.25, 10.0, 92.0) / densityScale;
        var componentThresholds = BuildComponentThresholds(context, accumulation, flowDirections, lakeIds, landComponents, globalThreshold);

        var tributaryScale = Math.Clamp(
            options.TributaryDensity * (0.72 + Math.Max(0.0, options.MajorRiverTributaryMultiplier) * 0.28),
            0.15,
            3.0);
        var tributaryInitiationFactor = Math.Sqrt(tributaryScale);

        // 1. Mark all channel cells exceeding local physical channel-initiation threshold
        //    and trace each active channel downstream to its receiving water body or terminal sink.
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                var pt = new GridPoint(x, y);
                if (flowDirections[idx] < 0 || !IsRenderableRiverLand(pt, context.Mask, context.Topology, lakeIds))
                    continue;
                if (!allowedRiverBasins.Contains(basinIds[idx]))
                    continue;

                var threshold = ComputeLocalInitiationThreshold(
                    idx,
                    pt,
                    context,
                    hydroSurface,
                    flowDirections,
                    landComponents,
                    componentThresholds,
                    globalThreshold,
                    tributaryInitiationFactor);

                if (accumulation[idx] < threshold)
                    continue;

                TraceChannelDownstream(
                    idx,
                    threshold,
                    context,
                    flowDirections,
                    accumulation,
                    basinIds,
                    allowedRiverBasins,
                    lakeIds,
                    riverCells);
            }
        }

        // 2. Ensure large inland seas keep their primary physical feeder river when a viable catchment exists.
        EnsureMajorInlandSeaInflows(
            context,
            flowDirections,
            accumulation,
            basinIds,
            allowedRiverBasins,
            lakeIds,
            riverCells,
            upstream,
            globalThreshold);

        // 3. Prune short noisy headwater leaf twigs and tiny low-discharge coastal stubs using pure tree topology.
        var minTributaryCells = Math.Clamp((int)Math.Round(5.0 / Math.Sqrt(tributaryScale)), 3, 12);
        var minStandaloneCells = Math.Clamp((int)Math.Round(Math.Sqrt(width * height) / 34.0) + 1, 6, 10);
        PruneShortTwigs(
            riverCells,
            flowDirections,
            accumulation,
            lakeIds,
            context.Mask,
            context.Topology,
            gridTopology,
            width,
            height,
            minTributaryCells,
            minStandaloneCells,
            globalThreshold);

        return riverCells;
    }

    private static double ComputeLocalInitiationThreshold(
        int index,
        GridPoint point,
        HydrologyGenerationContext context,
        double[] hydroSurface,
        int[] flowDirections,
        LandComponentMap landComponents,
        Dictionary<int, double> componentThresholds,
        double globalThreshold,
        double tributaryInitiationFactor)
    {
        var componentId = landComponents.ComponentIds[index];
        var baseThreshold = componentId > 0 && componentThresholds.TryGetValue(componentId, out var localThreshold)
            ? Math.Min(globalThreshold, localThreshold)
            : globalThreshold;

        // Montgomery-Dietrich slope contribution: steeper terrain initiates channels slightly earlier.
        var downstream = DownstreamIndex(index, flowDirections[index], context.GridTopology);
        var drop = downstream >= 0 ? Math.Max(0.0, hydroSurface[index] - hydroSurface[downstream]) : 0.0;
        var slopeBoost = 1.0 + 0.22 * Math.Sqrt(drop / 18.0);
        var threshold = baseThreshold / slopeBoost;

        var terrain = context.Elevation.GetTerrainClass(point);
        if (terrain is TerrainClassKind.Mountain or TerrainClassKind.Highland)
        {
            var mountainScale = Math.Clamp(context.Options.MountainRiverDensity * 1.45, 0.20, 2.5);
            threshold /= mountainScale;
        }
        else if (terrain == TerrainClassKind.DeltaCandidate)
        {
            threshold *= 0.80;
        }

        return Math.Max(2.5, threshold / tributaryInitiationFactor);
    }

    private static void TraceChannelDownstream(
        int start,
        double initiationThreshold,
        HydrologyGenerationContext context,
        int[] flowDirections,
        double[] accumulation,
        int[] basinIds,
        HashSet<int> allowedRiverBasins,
        int[] lakeIds,
        byte[] riverCells)
    {
        var width = context.Width;
        var gridTopology = context.GridTopology;
        var extinctionFloor = initiationThreshold * 0.20;
        var current = start;
        var guard = 0;

        while (current >= 0 && current < flowDirections.Length && guard++ < flowDirections.Length)
        {
            if (riverCells[current] != 0)
                break;

            var pt = new GridPoint(current % width, current / width);
            if (!IsRenderableRiverLand(pt, context.Mask, context.Topology, lakeIds))
                break;
            if (!allowedRiverBasins.Contains(basinIds[current]))
                break;

            // If an arid channel loses nearly all its discharge to evaporation, it ends naturally as a dry wash.
            if (current != start &&
                context.Climate is not null &&
                context.Climate.GetAridity(current) > 0.55 &&
                accumulation[current] < extinctionFloor)
            {
                break;
            }

            riverCells[current] = 1;
            var next = DownstreamIndex(current, flowDirections[current], gridTopology);
            if (next < 0)
                break;

            current = next;
        }
    }

    private static void EnsureMajorInlandSeaInflows(
        HydrologyGenerationContext context,
        int[] flowDirections,
        double[] accumulation,
        int[] basinIds,
        HashSet<int> allowedRiverBasins,
        int[] lakeIds,
        byte[] riverCells,
        List<int>[] upstream,
        double globalThreshold)
    {
        var width = context.Width;
        var height = context.Height;
        var gridTopology = context.GridTopology;
        int[]? upstreamDepths = null;

        foreach (var body in context.WaterSurfaces.Bodies
                     .Where(b => b.Kind == WaterBodyKind.InlandSea)
                     .OrderByDescending(b => b.CellCount))
        {
            var lakeId = body.Id.Value;
            if (HasVisibleLakeInflow(lakeId, riverCells, flowDirections, lakeIds, gridTopology))
                continue;

            upstreamDepths ??= BuildLongestUpstreamDepths(flowDirections, upstream, lakeIds, context.Mask, context.Topology, width, height, gridTopology);

            var bestMouth = -1;
            var bestScore = double.NegativeInfinity;
            for (var i = 0; i < flowDirections.Length; i++)
            {
                if (!allowedRiverBasins.Contains(basinIds[i]))
                    continue;
                var pt = new GridPoint(i % width, i / width);
                if (!IsRenderableRiverLand(pt, context.Mask, context.Topology, lakeIds))
                    continue;

                var downstream = DownstreamIndex(i, flowDirections[i], gridTopology);
                if (downstream < 0 || lakeIds[downstream] != lakeId)
                    continue;
                if (upstreamDepths[i] < 8 || accumulation[i] < globalThreshold * 0.22)
                    continue;

                var score = accumulation[i] * 2.0 + upstreamDepths[i] * 3.0;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestMouth = i;
                }
            }

            if (bestMouth < 0)
                continue;

            var path = BuildLongestUpstreamPath(bestMouth, upstream, upstreamDepths, accumulation, lakeIds, context.Mask, context.Topology, width, gridTopology);
            foreach (var cell in path)
            {
                if (lakeIds[cell] <= 0)
                    riverCells[cell] = 1;
            }
        }
    }

    private static bool HasVisibleLakeInflow(
        int lakeId,
        byte[] riverCells,
        int[] flowDirections,
        int[] lakeIds,
        IGridTopology gridTopology)
    {
        for (var i = 0; i < riverCells.Length; i++)
        {
            if (riverCells[i] == 0)
                continue;

            var downstream = DownstreamIndex(i, flowDirections[i], gridTopology);
            if (downstream >= 0 && lakeIds[downstream] == lakeId)
                return true;
        }

        return false;
    }

    private static void PruneShortTwigs(
        byte[] riverCells,
        int[] flowDirections,
        double[] accumulation,
        int[] lakeIds,
        MapMask mask,
        WaterBodyTopology topology,
        IGridTopology gridTopology,
        int width,
        int height,
        int minTributaryCells,
        int minStandaloneCells,
        double globalThreshold)
    {
        var length = riverCells.Length;

        for (var pass = 0; pass < 3; pass++)
        {
            var upstreamCount = new int[length];
            var downstreamCell = new int[length];
            Array.Fill(downstreamCell, -1);

            for (var i = 0; i < length; i++)
            {
                if (riverCells[i] == 0)
                    continue;

                var next = DownstreamIndex(i, flowDirections[i], gridTopology);
                if (next >= 0 && riverCells[next] != 0 && lakeIds[next] <= 0)
                {
                    downstreamCell[i] = next;
                    upstreamCount[next]++;
                }
            }

            var prunedAny = false;
            for (var head = 0; head < length; head++)
            {
                if (riverCells[head] == 0 || upstreamCount[head] != 0)
                    continue;

                // Walk down this unbranched Order-1 headwater chain until a confluence or terminal.
                var chain = new List<int>();
                var current = head;
                var endsAtConfluence = false;
                var guard = 0;

                while (current >= 0 && guard++ < length)
                {
                    chain.Add(current);
                    var next = downstreamCell[current];
                    if (next < 0)
                        break;

                    if (upstreamCount[next] >= 2)
                    {
                        endsAtConfluence = true;
                        break;
                    }

                    current = next;
                }

                var mouthCell = chain[^1];
                var mouthDischarge = accumulation[mouthCell];

                bool shouldPrune;
                if (endsAtConfluence)
                {
                    // Never prune the stronger trunk branch at a confluence; only prune short side twigs.
                    var confluence = downstreamCell[mouthCell];
                    var isStrongestInflow = true;
                    var confPoint = new GridPoint(confluence % width, confluence / width);
                    foreach (var n in gridTopology.GetNeighbors8(confPoint))
                    {
                        var nIdx = n.Y * width + n.X;
                        if (nIdx == mouthCell || riverCells[nIdx] == 0 || downstreamCell[nIdx] != confluence)
                            continue;

                        if (accumulation[nIdx] >= mouthDischarge)
                        {
                            isStrongestInflow = false;
                            break;
                        }
                    }

                    shouldPrune = !isStrongestInflow &&
                                  chain.Count < minTributaryCells &&
                                  mouthDischarge < globalThreshold * 2.2;
                }
                else
                {
                    shouldPrune = chain.Count < minStandaloneCells &&
                                  mouthDischarge < globalThreshold * 1.45;
                }

                if (!shouldPrune)
                    continue;

                foreach (var idx in chain)
                    riverCells[idx] = 0;
                prunedAny = true;
            }

            if (!prunedAny)
                break;
        }
    }

    private static Dictionary<int, double> BuildComponentThresholds(
        HydrologyGenerationContext context,
        double[] accumulation,
        int[] flowDirections,
        int[] lakeIds,
        LandComponentMap landComponents,
        double globalThreshold)
    {
        var valuesByComponent = new Dictionary<int, List<double>>();
        var width = context.Width;
        var height = context.Height;

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                var componentId = landComponents.ComponentIds[idx];
                if (componentId <= 0 || flowDirections[idx] < 0)
                    continue;
                if (!IsRenderableRiverLand(new GridPoint(x, y), context.Mask, context.Topology, lakeIds))
                    continue;

                if (!valuesByComponent.TryGetValue(componentId, out var list))
                {
                    list = [];
                    valuesByComponent[componentId] = list;
                }

                list.Add(accumulation[idx]);
            }
        }

        var thresholds = new Dictionary<int, double>();
        foreach (var component in landComponents.Components)
        {
            if (component.CellCount >= 2800)
                continue;
            if (!valuesByComponent.TryGetValue(component.Id, out var values) || values.Count == 0)
                continue;

            values.Sort();
            var percentile = component.CellCount switch
            {
                < 220 => 0.96,
                < 850 => 0.94,
                _ => 0.91
            };
            var local = PercentileSorted(values, percentile);
            thresholds[component.Id] = Math.Clamp(local, globalThreshold * 0.24, globalThreshold);
        }

        return thresholds;
    }
}
