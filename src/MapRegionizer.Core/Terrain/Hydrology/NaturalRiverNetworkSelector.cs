using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;
using MapRegionizer.Core.Tectonics;
using static MapRegionizer.Core.Terrain.FlowAccumulationSolver;
using static MapRegionizer.Core.Terrain.HydrologyGridMath;
using static MapRegionizer.Core.Terrain.HydrologyTerrainRules;

namespace MapRegionizer.Core.Terrain;

/// <summary>
/// Extracts the visible river network directly from area-weighted physical discharge (m^3/s,
/// climate-driven runoff minus physical-km arid transmission loss) using Montgomery-Dietrich
/// channel-initiation thresholding followed by hysteresis headwater tracing and km-scale leaf-twig pruning.
/// </summary>
internal sealed class NaturalRiverNetworkSelector
{
    private const double PhysicalDischargeScaleFactor = 0.115;
    private const double ReferenceTributaryLengthKm = 190.0;
    private const double ReferenceStandaloneLengthKm = 290.0;
    private const double ReferenceInlandSeaFeederKm = 280.0;

    internal byte[] SelectRiverCells(
        HydrologyGenerationContext context,
        double[] hydroSurface,
        double[] physicalDischarge,
        int[] flowDirections,
        int[] basinIds,
        HashSet<int> allowedRiverBasins,
        int[] lakeIds,
        LandComponentMap landComponents,
        UpstreamAdjacency upstream)
    {
        var fastGrid = context.GetFastGrid();
        var width = context.Width;
        var height = context.Height;
        var length = width * height;
        var riverCells = new byte[length];
        var options = context.Options;
        var isLand = fastGrid.IsLand;
        var isOcean = fastGrid.IsOcean;
        var leftX = fastGrid.LeftX;
        var rightX = fastGrid.RightX;
        var rows = fastGrid.Metrics.Rows;
        var lengthScale = fastGrid.PlanetLengthScale;
        var areaScale = fastGrid.PlanetAreaScale;

        if (options.RiverDensity <= 0.0 || options.TributaryDensity <= 0.0)
            return riverCells;

        var landCellCount = 0;
        var totalLandAreaKm2 = 0.0;
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            var cellAreaKm2 = rows[y].AreaKm2;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                if (isLand[idx] && !isOcean[idx] && lakeIds[idx] <= 0)
                {
                    landCellCount++;
                    totalLandAreaKm2 += cellAreaKm2;
                }
            }
        }

        if (landCellCount == 0 || totalLandAreaKm2 <= 0.0)
            return riverCells;

        var meanLandCellAreaKm2 = totalLandAreaKm2 / landCellCount;
        var meanLandCellQ = meanLandCellAreaKm2 * HydrologySpatialMetrics.SpecificRunoffM3PerSecPerKm2;

        // Global physical channel-initiation threshold in m^3/s:
        // - High-res & standard maps (400x200..4096x2048) lock onto the physical continental scale sqrt(A_land_km2) * 0.115
        //   without any cell-count saturation cap, preventing river explosion at high resolution.
        // - Very coarse grids (e.g. 64x32..112x64) respect a Nyquist grid-resolvability floor so single giant cells
        //   never flood the landmass.
        var densityScale = Math.Max(0.15, options.RiverDensity) * Math.Clamp(Math.Sqrt(Math.Max(0.25, options.MajorRiverCountMultiplier)), 0.5, 2.0);
        var physThresholdQ = Math.Sqrt(totalLandAreaKm2) * PhysicalDischargeScaleFactor;
        var nyquistCells = Math.Clamp(Math.Sqrt(landCellCount) * 0.25, 8.0, 16.0);
        var gridFloorQ = meanLandCellQ * nyquistCells;
        var globalThreshold = Math.Max(physThresholdQ, gridFloorQ) / densityScale;
        var minLocalThresholdQ = Math.Max(meanLandCellQ * 2.5, globalThreshold * 0.04);

        var componentThresholds = BuildComponentThresholds(
            context,
            fastGrid,
            physicalDischarge,
            flowDirections,
            lakeIds,
            landComponents,
            globalThreshold,
            areaScale);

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
                if (flowDirections[idx] < 0 || !isLand[idx] || isOcean[idx] || lakeIds[idx] > 0)
                    continue;
                if (!allowedRiverBasins.Contains(basinIds[idx]))
                    continue;

                var threshold = ComputeLocalInitiationThreshold(
                    idx,
                    x,
                    y,
                    context,
                    fastGrid,
                    hydroSurface,
                    flowDirections,
                    landComponents,
                    componentThresholds,
                    globalThreshold,
                    minLocalThresholdQ,
                    tributaryInitiationFactor);

                if (physicalDischarge[idx] < threshold)
                    continue;

                TraceChannelDownstream(
                    idx,
                    threshold,
                    context,
                    fastGrid,
                    flowDirections,
                    physicalDischarge,
                    basinIds,
                    allowedRiverBasins,
                    lakeIds,
                    riverCells);
            }
        }

        // 2. Ensure large inland seas keep their primary physical feeder river when a viable catchment exists.
        var upstreamDepths = BuildLongestUpstreamDepths(
            flowDirections,
            upstream,
            lakeIds,
            fastGrid,
            out var upstreamLengthKm);

        var minInlandSeaCells = 8;
        var minInlandSeaLengthKm = ReferenceInlandSeaFeederKm * lengthScale;
        EnsureMajorInlandSeaInflows(
            context,
            fastGrid,
            flowDirections,
            physicalDischarge,
            basinIds,
            allowedRiverBasins,
            lakeIds,
            riverCells,
            upstream,
            upstreamDepths,
            upstreamLengthKm,
            globalThreshold,
            minInlandSeaCells,
            minInlandSeaLengthKm);

        // 3. Two-threshold hysteresis: activate significant tributaries entering confirmed trunks
        //    and trace every confirmed headwater tip upstream to its physical source (respecting open lakes)
        //    so major rivers start in uplands/divides rather than abruptly mid-plain.
        var minTributaryCells = Math.Clamp((int)Math.Round(5.0 / Math.Sqrt(tributaryScale)), 3, 12);
        var minTributaryLengthKm = (ReferenceTributaryLengthKm * lengthScale) / Math.Sqrt(tributaryScale);
        var minStandaloneCells = Math.Clamp((int)Math.Round(Math.Sqrt(width * height) / 34.0) + 1, 6, 10);
        var minStandaloneLengthKm = ReferenceStandaloneLengthKm * lengthScale;

        var densityFloorScale = Math.Clamp(Math.Sqrt(Math.Max(0.35, options.RiverDensity)), 0.6, 1.8);
        var baseHeadwaterFloor = Math.Max(
            globalThreshold * 0.11,
            Math.Min(globalThreshold * 0.45, meanLandCellQ * 2.1 / densityFloorScale));
        var minHeadwaterFloorQ = Math.Max(meanLandCellQ * 1.6, baseHeadwaterFloor * 0.35);

        ExtendHeadwatersUpstream(
            context,
            fastGrid,
            hydroSurface,
            flowDirections,
            physicalDischarge,
            basinIds,
            allowedRiverBasins,
            lakeIds,
            upstream,
            upstreamDepths,
            riverCells,
            baseHeadwaterFloor,
            minHeadwaterFloorQ);

        if (ActivateMajorTributaryJunctions(
                context,
                fastGrid,
                hydroSurface,
                flowDirections,
                physicalDischarge,
                basinIds,
                allowedRiverBasins,
                lakeIds,
                landComponents,
                componentThresholds,
                upstreamDepths,
                upstreamLengthKm,
                riverCells,
                globalThreshold,
                minLocalThresholdQ,
                tributaryInitiationFactor,
                minTributaryCells,
                minTributaryLengthKm))
        {
            ExtendHeadwatersUpstream(
                context,
                fastGrid,
                hydroSurface,
                flowDirections,
                physicalDischarge,
                basinIds,
                allowedRiverBasins,
                lakeIds,
                upstream,
                upstreamDepths,
                riverCells,
                baseHeadwaterFloor,
                minHeadwaterFloorQ);
        }

        // 4. Prune short noisy headwater leaf twigs and tiny low-discharge coastal stubs using physical length (km).
        PruneShortTwigs(
            riverCells,
            flowDirections,
            physicalDischarge,
            lakeIds,
            upstream,
            fastGrid,
            minTributaryCells,
            minTributaryLengthKm,
            minStandaloneCells,
            minStandaloneLengthKm,
            globalThreshold);

        return riverCells;
    }

    private static double ComputeLocalInitiationThreshold(
        int index,
        int x,
        int y,
        HydrologyGenerationContext context,
        HydrologyFastGrid fastGrid,
        double[] hydroSurface,
        int[] flowDirections,
        LandComponentMap landComponents,
        Dictionary<int, double> componentThresholds,
        double globalThreshold,
        double minLocalThresholdQ,
        double tributaryInitiationFactor)
    {
        var componentId = landComponents.ComponentIds[index];
        var baseThreshold = componentId > 0 && componentThresholds.TryGetValue(componentId, out var localThreshold)
            ? Math.Min(globalThreshold, localThreshold)
            : globalThreshold;

        // Montgomery-Dietrich physical slope contribution (m/km): steeper terrain initiates channels slightly earlier.
        var dir = flowDirections[index];
        var downstream = DownstreamIndexFast(index, dir, fastGrid.Width, fastGrid.Height, fastGrid.LeftX, fastGrid.RightX);
        var slopeMPerKm = 0.0;
        if (downstream >= 0)
        {
            var drop = Math.Max(0.0, hydroSurface[index] - hydroSurface[downstream]);
            if (drop > 0.0)
            {
                var ny = downstream / fastGrid.Width;
                var stepKm = Math.Max(1.0, TectonicSpatialMath.StepCostKm(fastGrid.Metrics.Rows, y, ny, DirDx[dir], DirDy[dir]));
                slopeMPerKm = drop / stepKm;
            }
        }

        var slopeBoost = 1.0 + 0.22 * Math.Sqrt(slopeMPerKm / 0.50);
        var threshold = baseThreshold / slopeBoost;

        var terrain = context.Elevation.GetTerrainClass(x, y);
        if (terrain is TerrainClassKind.Mountain or TerrainClassKind.Highland)
        {
            var mountainScale = Math.Clamp(context.Options.MountainRiverDensity * 1.45, 0.20, 2.5);
            threshold /= mountainScale;
        }
        else if (terrain == TerrainClassKind.DeltaCandidate)
        {
            threshold *= 0.80;
        }

        return Math.Max(minLocalThresholdQ, threshold / tributaryInitiationFactor);
    }

    private static void TraceChannelDownstream(
        int start,
        double initiationThreshold,
        HydrologyGenerationContext context,
        HydrologyFastGrid fastGrid,
        int[] flowDirections,
        double[] physicalDischarge,
        int[] basinIds,
        HashSet<int> allowedRiverBasins,
        int[] lakeIds,
        byte[] riverCells)
    {
        var width = fastGrid.Width;
        var height = fastGrid.Height;
        var leftX = fastGrid.LeftX;
        var rightX = fastGrid.RightX;
        var isLand = fastGrid.IsLand;
        var isOcean = fastGrid.IsOcean;
        var extinctionFloor = initiationThreshold * 0.20;
        var current = start;
        var guard = 0;

        while (current >= 0 && current < flowDirections.Length && guard++ < flowDirections.Length)
        {
            if (riverCells[current] != 0)
                break;

            if (!isLand[current] || isOcean[current] || lakeIds[current] > 0)
                break;
            if (!allowedRiverBasins.Contains(basinIds[current]))
                break;

            // If an arid channel loses nearly all its discharge to evaporation, it ends naturally as a dry wash.
            if (current != start &&
                context.Climate is not null &&
                context.Climate.GetAridity(current) > 0.55 &&
                physicalDischarge[current] < extinctionFloor)
            {
                break;
            }

            riverCells[current] = 1;
            var next = DownstreamIndexFast(current, flowDirections[current], width, height, leftX, rightX);
            if (next < 0)
                break;

            current = next;
        }
    }

    private static void EnsureMajorInlandSeaInflows(
        HydrologyGenerationContext context,
        HydrologyFastGrid fastGrid,
        int[] flowDirections,
        double[] physicalDischarge,
        int[] basinIds,
        HashSet<int> allowedRiverBasins,
        int[] lakeIds,
        byte[] riverCells,
        UpstreamAdjacency upstream,
        int[] upstreamDepths,
        double[] upstreamLengthKm,
        double globalThreshold,
        int minInlandSeaCells,
        double minInlandSeaLengthKm)
    {
        var width = fastGrid.Width;
        var height = fastGrid.Height;
        var leftX = fastGrid.LeftX;
        var rightX = fastGrid.RightX;
        var isLand = fastGrid.IsLand;
        var isOcean = fastGrid.IsOcean;

        foreach (var body in context.WaterSurfaces.Bodies
                     .Where(b => b.Kind == WaterBodyKind.InlandSea)
                     .OrderByDescending(b => b.CellCount))
        {
            var lakeId = body.Id.Value;
            if (HasVisibleLakeInflow(lakeId, riverCells, flowDirections, lakeIds, width, height, leftX, rightX))
                continue;

            var bestMouth = -1;
            var bestScore = double.NegativeInfinity;
            for (var i = 0; i < flowDirections.Length; i++)
            {
                if (!allowedRiverBasins.Contains(basinIds[i]))
                    continue;
                if (!isLand[i] || isOcean[i] || lakeIds[i] > 0)
                    continue;

                var downstream = DownstreamIndexFast(i, flowDirections[i], width, height, leftX, rightX);
                if (downstream < 0 || lakeIds[downstream] != lakeId)
                    continue;
                if (upstreamDepths[i] < minInlandSeaCells || upstreamLengthKm[i] < minInlandSeaLengthKm || physicalDischarge[i] < globalThreshold * 0.22)
                    continue;

                var score = physicalDischarge[i] * 2.0 + upstreamLengthKm[i] * 3.0;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestMouth = i;
                }
            }

            if (bestMouth < 0)
                continue;

            var path = BuildLongestUpstreamPath(bestMouth, upstream, upstreamDepths, physicalDischarge, lakeIds, fastGrid);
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
        int width,
        int height,
        int[] leftX,
        int[] rightX)
    {
        for (var i = 0; i < riverCells.Length; i++)
        {
            if (riverCells[i] == 0)
                continue;

            var downstream = DownstreamIndexFast(i, flowDirections[i], width, height, leftX, rightX);
            if (downstream >= 0 && lakeIds[downstream] == lakeId)
                return true;
        }

        return false;
    }

    private static void ExtendHeadwatersUpstream(
        HydrologyGenerationContext context,
        HydrologyFastGrid fastGrid,
        double[] hydroSurface,
        int[] flowDirections,
        double[] physicalDischarge,
        int[] basinIds,
        HashSet<int> allowedRiverBasins,
        int[] lakeIds,
        UpstreamAdjacency upstream,
        int[] upstreamDepths,
        byte[] riverCells,
        double baseHeadwaterFloor,
        double minHeadwaterFloorQ)
    {
        var width = fastGrid.Width;
        var isLand = fastGrid.IsLand;
        var isOcean = fastGrid.IsOcean;
        var rows = fastGrid.Metrics.Rows;
        var length = riverCells.Length;

        var tips = new List<int>();
        for (var i = 0; i < length; i++)
        {
            if (riverCells[i] == 0)
                continue;

            var hasUpstreamRiver = false;
            foreach (var prev in upstream.GetUpstream(i))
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
            var cmp = physicalDischarge[b].CompareTo(physicalDischarge[a]);
            return cmp != 0 ? cmp : a.CompareTo(b);
        });

        foreach (var tip in tips)
        {
            var current = tip;
            var guard = 0;
            while (current >= 0 && guard++ < length)
            {
                var next = -1;
                var bestPrimary = double.NegativeInfinity;
                var bestSecondary = double.NegativeInfinity;
                foreach (var candidate in upstream.GetUpstream(current))
                {
                    if (riverCells[candidate] != 0 || lakeIds[candidate] > 0)
                        continue;
                    if (!allowedRiverBasins.Contains(basinIds[candidate]))
                        continue;
                    if (!isLand[candidate] || isOcean[candidate])
                        continue;

                    var primary = physicalDischarge[candidate];
                    var secondary = (double)upstreamDepths[candidate];
                    if (next < 0 ||
                        primary > bestPrimary ||
                        (primary == bestPrimary && secondary > bestSecondary) ||
                        (primary == bestPrimary && secondary == bestSecondary && candidate < next))
                    {
                        next = candidate;
                        bestPrimary = primary;
                        bestSecondary = secondary;
                    }
                }

                if (next < 0)
                    break;

                // Stop at open-lake outlets when the lake supplies more discharge than any land stream,
                // keeping lake-fed rivers rooted at their lake outlet (SourceLakeId).
                var incomingLakeFlow = ComputeIncomingLakeFlow(current, upstream, physicalDischarge, lakeIds);
                if (incomingLakeFlow > physicalDischarge[next])
                    break;

                var drop = Math.Max(0.0, hydroSurface[next] - hydroSurface[current]);
                var slopeMPerKm = 0.0;
                if (drop > 0.0)
                {
                    var dir = flowDirections[next];
                    if ((uint)dir < 8u)
                    {
                        var stepKm = Math.Max(1.0, TectonicSpatialMath.StepCostKm(rows, next / width, current / width, DirDx[dir], DirDy[dir]));
                        slopeMPerKm = drop / stepKm;
                    }
                }

                var slopeBoost = 1.0 + 0.25 * Math.Sqrt(slopeMPerKm / 0.50);
                var localFloor = Math.Max(minHeadwaterFloorQ, baseHeadwaterFloor / slopeBoost);

                if (context.Climate is not null)
                {
                    var aridity = context.Climate.GetAridity(next);
                    if (aridity > 0.55)
                        localFloor *= 1.0 + (aridity - 0.55) / 0.45 * 1.4;
                }

                if (physicalDischarge[next] < localFloor)
                    break;

                riverCells[next] = 1;
                current = next;
            }
        }
    }

    private static bool ActivateMajorTributaryJunctions(
        HydrologyGenerationContext context,
        HydrologyFastGrid fastGrid,
        double[] hydroSurface,
        int[] flowDirections,
        double[] physicalDischarge,
        int[] basinIds,
        HashSet<int> allowedRiverBasins,
        int[] lakeIds,
        LandComponentMap landComponents,
        Dictionary<int, double> componentThresholds,
        int[] upstreamDepths,
        double[] upstreamLengthKm,
        byte[] riverCells,
        double globalThreshold,
        double minLocalThresholdQ,
        double tributaryInitiationFactor,
        int minTributaryCells,
        double minTributaryLengthKm)
    {
        var width = fastGrid.Width;
        var height = fastGrid.Height;
        var leftX = fastGrid.LeftX;
        var rightX = fastGrid.RightX;
        var isLand = fastGrid.IsLand;
        var isOcean = fastGrid.IsOcean;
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
                if (upstreamDepths[idx] < minTributaryCells || upstreamLengthKm[idx] < minTributaryLengthKm)
                    continue;
                if (!isLand[idx] || isOcean[idx])
                    continue;

                var downstream = DownstreamIndexFast(idx, flowDirections[idx], width, height, leftX, rightX);
                if (downstream < 0 || riverCells[downstream] == 0 || lakeIds[downstream] > 0)
                    continue;

                var localThreshold = ComputeLocalInitiationThreshold(
                    idx,
                    x,
                    y,
                    context,
                    fastGrid,
                    hydroSurface,
                    flowDirections,
                    landComponents,
                    componentThresholds,
                    globalThreshold,
                    minLocalThresholdQ,
                    tributaryInitiationFactor);
                var tributaryThreshold = Math.Max(minLocalThresholdQ * 1.3, localThreshold * 0.45);
                if (context.Climate is not null && context.Climate.GetAridity(idx) > 0.60)
                    tributaryThreshold *= 1.25;

                if (physicalDischarge[idx] >= tributaryThreshold)
                    candidates.Add(idx);
            }
        }

        if (candidates.Count == 0)
            return false;

        candidates.Sort((a, b) =>
        {
            var cmp = physicalDischarge[b].CompareTo(physicalDischarge[a]);
            return cmp != 0 ? cmp : a.CompareTo(b);
        });

        foreach (var idx in candidates)
            riverCells[idx] = 1;

        return true;
    }

    private static double ComputeIncomingLakeFlow(
        int cellIndex,
        UpstreamAdjacency upstream,
        double[] physicalDischarge,
        int[] lakeIds)
    {
        var total = 0.0;
        foreach (var prev in upstream.GetUpstream(cellIndex))
        {
            if (lakeIds[prev] > 0)
                total += physicalDischarge[prev];
        }

        return total;
    }

    private static void PruneShortTwigs(
        byte[] riverCells,
        int[] flowDirections,
        double[] physicalDischarge,
        int[] lakeIds,
        UpstreamAdjacency upstream,
        HydrologyFastGrid fastGrid,
        int minTributaryCells,
        double minTributaryLengthKm,
        int minStandaloneCells,
        double minStandaloneLengthKm,
        double globalThreshold)
    {
        var width = fastGrid.Width;
        var height = fastGrid.Height;
        var leftX = fastGrid.LeftX;
        var rightX = fastGrid.RightX;
        var rows = fastGrid.Metrics.Rows;
        var length = riverCells.Length;
        var upstreamCount = new int[length];
        var downstreamCell = new int[length];

        for (var pass = 0; pass < 3; pass++)
        {
            Array.Clear(upstreamCount);
            Array.Fill(downstreamCell, -1);

            for (var i = 0; i < length; i++)
            {
                if (riverCells[i] == 0)
                    continue;

                var next = DownstreamIndexFast(i, flowDirections[i], width, height, leftX, rightX);
                if (next >= 0 && riverCells[next] != 0 && lakeIds[next] <= 0)
                {
                    downstreamCell[i] = next;
                    upstreamCount[next]++;
                }
            }

            var prunedAny = false;
            var chain = new List<int>();
            for (var head = 0; head < length; head++)
            {
                if (riverCells[head] == 0 || upstreamCount[head] != 0)
                    continue;
                if (ComputeIncomingLakeFlow(head, upstream, physicalDischarge, lakeIds) > 0.0)
                    continue;

                // Walk down this unbranched Order-1 headwater chain until a confluence or terminal,
                // measuring its true physical length in kilometers.
                chain.Clear();
                var current = head;
                var chainLengthKm = 0.0;
                var endsAtConfluence = false;
                var guard = 0;

                while (current >= 0 && guard++ < length)
                {
                    chain.Add(current);
                    var next = downstreamCell[current];
                    if (next < 0)
                        break;

                    var dir = flowDirections[current];
                    if ((uint)dir < 8u)
                        chainLengthKm += TectonicSpatialMath.StepCostKm(rows, current / width, next / width, DirDx[dir], DirDy[dir]);

                    if (upstreamCount[next] >= 2)
                    {
                        endsAtConfluence = true;
                        break;
                    }

                    current = next;
                }

                var mouthCell = chain[^1];
                var mouthDischarge = physicalDischarge[mouthCell];

                bool shouldPrune;
                if (endsAtConfluence)
                {
                    // Never prune the stronger trunk branch at a confluence; only prune short side twigs.
                    var confluence = downstreamCell[mouthCell];
                    var isStrongestInflow = true;
                    var cy = confluence / width;
                    var cx = confluence - cy * width;
                    for (var dir = 0; dir < 8; dir++)
                    {
                        if (!TryStepFast(cx, cy, dir, width, height, leftX, rightX, out var nx, out var ny))
                            continue;

                        var nIdx = ny * width + nx;
                        if (nIdx == mouthCell || riverCells[nIdx] == 0 || downstreamCell[nIdx] != confluence)
                            continue;

                        if (physicalDischarge[nIdx] >= mouthDischarge)
                        {
                            isStrongestInflow = false;
                            break;
                        }
                    }

                    shouldPrune = !isStrongestInflow &&
                                  (chain.Count < minTributaryCells || chainLengthKm < minTributaryLengthKm) &&
                                  mouthDischarge < globalThreshold * 2.2;
                }
                else
                {
                    shouldPrune = (chain.Count < minStandaloneCells || chainLengthKm < minStandaloneLengthKm) &&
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
        HydrologyFastGrid fastGrid,
        double[] physicalDischarge,
        int[] flowDirections,
        int[] lakeIds,
        LandComponentMap landComponents,
        double globalThreshold,
        double areaScale)
    {
        var valuesByComponent = new Dictionary<int, List<double>>();
        var width = fastGrid.Width;
        var height = fastGrid.Height;
        var isLand = fastGrid.IsLand;
        var isOcean = fastGrid.IsOcean;

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                var componentId = landComponents.ComponentIds[idx];
                if (componentId <= 0 || flowDirections[idx] < 0)
                    continue;
                if (!isLand[idx] || isOcean[idx] || lakeIds[idx] > 0)
                    continue;

                if (!valuesByComponent.TryGetValue(componentId, out var list))
                {
                    list = [];
                    valuesByComponent[componentId] = list;
                }

                list.Add(physicalDischarge[idx]);
            }
        }

        var thresholds = new Dictionary<int, double>();
        foreach (var component in landComponents.Components)
        {
            var normalizedAreaKm2 = component.AreaKm2 > 0.0
                ? component.AreaKm2 / Math.Max(0.05, areaScale)
                : component.CellCount * 1000.0;
            if (normalizedAreaKm2 >= 2_800_000.0)
                continue;
            if (!valuesByComponent.TryGetValue(component.Id, out var values) || values.Count == 0)
                continue;

            values.Sort();
            var percentile = normalizedAreaKm2 switch
            {
                < 220_000.0 => 0.96,
                < 850_000.0 => 0.94,
                _ => 0.91
            };
            var local = PercentileSorted(values, percentile);
            thresholds[component.Id] = Math.Clamp(local, globalThreshold * 0.24, globalThreshold);
        }

        return thresholds;
    }
}
