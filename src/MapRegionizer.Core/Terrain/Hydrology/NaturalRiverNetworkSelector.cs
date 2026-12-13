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

        // 3. Two-threshold hysteresis: activate significant tributaries entering confirmed trunks
        //    and trace every confirmed headwater tip upstream to its physical source (respecting open lakes)
        //    so major rivers start in uplands/divides rather than abruptly mid-plain.
        var minTributaryCells = Math.Clamp((int)Math.Round(5.0 / Math.Sqrt(tributaryScale)), 3, 12);
        var minStandaloneCells = Math.Clamp((int)Math.Round(Math.Sqrt(width * height) / 34.0) + 1, 6, 10);
        var upstreamDepths = BuildLongestUpstreamDepths(
            flowDirections,
            upstream,
            lakeIds,
            context.Mask,
            context.Topology,
            width,
            height,
            gridTopology);
        var densityFloorScale = Math.Clamp(Math.Sqrt(Math.Max(0.35, options.RiverDensity)), 0.6, 1.8);
        var baseHeadwaterFloor = Math.Clamp(globalThreshold * 0.11, 2.2 / densityFloorScale, 8.5 / densityFloorScale);

        ExtendHeadwatersUpstream(
            context,
            hydroSurface,
            flowDirections,
            accumulation,
            basinIds,
            allowedRiverBasins,
            lakeIds,
            upstream,
            upstreamDepths,
            riverCells,
            baseHeadwaterFloor);

        if (ActivateMajorTributaryJunctions(
                context,
                hydroSurface,
                flowDirections,
                accumulation,
                basinIds,
                allowedRiverBasins,
                lakeIds,
                landComponents,
                componentThresholds,
                upstreamDepths,
                riverCells,
                globalThreshold,
                tributaryInitiationFactor,
                minTributaryCells))
        {
            ExtendHeadwatersUpstream(
                context,
                hydroSurface,
                flowDirections,
                accumulation,
                basinIds,
                allowedRiverBasins,
                lakeIds,
                upstream,
                upstreamDepths,
                riverCells,
                baseHeadwaterFloor);
        }

        // 4. Prune short noisy headwater leaf twigs and tiny low-discharge coastal stubs using pure tree topology.
        PruneShortTwigs(
            riverCells,
            flowDirections,
            accumulation,
            lakeIds,
            upstream,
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

    private static void ExtendHeadwatersUpstream(
        HydrologyGenerationContext context,
        double[] hydroSurface,
        int[] flowDirections,
        double[] accumulation,
        int[] basinIds,
        HashSet<int> allowedRiverBasins,
        int[] lakeIds,
        List<int>[] upstream,
        int[] upstreamDepths,
        byte[] riverCells,
        double baseHeadwaterFloor)
    {
        var width = context.Width;
        var gridTopology = context.GridTopology;
        var length = riverCells.Length;

        var tips = new List<int>();
        for (var i = 0; i < length; i++)
        {
            if (riverCells[i] == 0)
                continue;

            var hasUpstreamRiver = false;
            foreach (var prev in upstream[i])
            {
                if (riverCells[prev] != 0)
                {
                    hasUpstreamRiver = true;
                    break;
                }
            }

            if (!hasUpstreamRiver)
                tips.Add(i);
        }

        tips.Sort((a, b) =>
        {
            var cmp = accumulation[b].CompareTo(accumulation[a]);
            return cmp != 0 ? cmp : a.CompareTo(b);
        });

        foreach (var tip in tips)
        {
            var current = tip;
            var guard = 0;
            while (current >= 0 && guard++ < length)
            {
                var next = SelectPrimaryUpstream(
                    upstream[current]
                        .Where(i => riverCells[i] == 0 && lakeIds[i] <= 0)
                        .Where(i => allowedRiverBasins.Contains(basinIds[i]))
                        .Where(i => IsRenderableRiverLand(new GridPoint(i % width, i / width), context.Mask, context.Topology, lakeIds)),
                    upstreamDepths,
                    accumulation,
                    preferDepth: false);
                if (next < 0)
                    break;

                // Stop at open-lake outlets when the lake supplies more discharge than any land stream,
                // keeping lake-fed rivers rooted at their lake outlet (SourceLakeId).
                var incomingLakeFlow = ComputeIncomingLakeFlow(current, upstream, accumulation, lakeIds);
                if (incomingLakeFlow > accumulation[next])
                    break;

                var drop = Math.Max(0.0, hydroSurface[next] - hydroSurface[current]);
                var slopeBoost = 1.0 + 0.25 * Math.Sqrt(drop / 18.0);
                var localFloor = Math.Max(1.8, baseHeadwaterFloor / slopeBoost);

                if (context.Climate is not null)
                {
                    var aridity = context.Climate.GetAridity(next);
                    if (aridity > 0.55)
                        localFloor *= 1.0 + (aridity - 0.55) / 0.45 * 1.4;
                }

                if (accumulation[next] < localFloor)
                    break;

                riverCells[next] = 1;
                current = next;
            }
        }
    }

    private static bool ActivateMajorTributaryJunctions(
        HydrologyGenerationContext context,
        double[] hydroSurface,
        int[] flowDirections,
        double[] accumulation,
        int[] basinIds,
        HashSet<int> allowedRiverBasins,
        int[] lakeIds,
        LandComponentMap landComponents,
        Dictionary<int, double> componentThresholds,
        int[] upstreamDepths,
        byte[] riverCells,
        double globalThreshold,
        double tributaryInitiationFactor,
        int minTributaryCells)
    {
        var width = context.Width;
        var height = context.Height;
        var gridTopology = context.GridTopology;
        var candidates = new List<int>();

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                if (riverCells[idx] != 0 || flowDirections[idx] < 0 || lakeIds[idx] > 0)
                    continue;
                if (!allowedRiverBasins.Contains(basinIds[idx]))
                    continue;
                if (upstreamDepths[idx] < minTributaryCells)
                    continue;

                var pt = new GridPoint(x, y);
                if (!IsRenderableRiverLand(pt, context.Mask, context.Topology, lakeIds))
                    continue;

                var downstream = DownstreamIndex(idx, flowDirections[idx], gridTopology);
                if (downstream < 0 || riverCells[downstream] == 0 || lakeIds[downstream] > 0)
                    continue;

                var localThreshold = ComputeLocalInitiationThreshold(
                    idx,
                    pt,
                    context,
                    hydroSurface,
                    flowDirections,
                    landComponents,
                    componentThresholds,
                    globalThreshold,
                    tributaryInitiationFactor);
                var tributaryThreshold = Math.Max(3.5, localThreshold * 0.45);
                if (context.Climate is not null && context.Climate.GetAridity(idx) > 0.60)
                    tributaryThreshold *= 1.25;

                if (accumulation[idx] >= tributaryThreshold)
                    candidates.Add(idx);
            }
        }

        if (candidates.Count == 0)
            return false;

        candidates.Sort((a, b) =>
        {
            var cmp = accumulation[b].CompareTo(accumulation[a]);
            return cmp != 0 ? cmp : a.CompareTo(b);
        });

        foreach (var idx in candidates)
            riverCells[idx] = 1;

        return true;
    }

    private static double ComputeIncomingLakeFlow(
        int cellIndex,
        List<int>[] upstream,
        double[] accumulation,
        int[] lakeIds)
    {
        var total = 0.0;
        foreach (var prev in upstream[cellIndex])
        {
            if (lakeIds[prev] > 0)
                total += accumulation[prev];
        }

        return total;
    }

    private static void PruneShortTwigs(
        byte[] riverCells,
        int[] flowDirections,
        double[] accumulation,
        int[] lakeIds,
        List<int>[] upstream,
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
                if (ComputeIncomingLakeFlow(head, upstream, accumulation, lakeIds) > 0.0)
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
