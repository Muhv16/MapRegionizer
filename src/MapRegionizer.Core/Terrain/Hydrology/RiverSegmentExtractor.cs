using MapRegionizer.Core.Climate;
using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;
using static MapRegionizer.Core.Terrain.FlowAccumulationSolver;
using static MapRegionizer.Core.Terrain.HydrologyGridMath;
using static MapRegionizer.Core.Terrain.HydrologyRenderRules;
using static MapRegionizer.Core.Terrain.HydrologyTerrainRules;

namespace MapRegionizer.Core.Terrain;

internal sealed class RiverSegmentExtractor
{
    public RiverSegmentExtractor(IGridTopology? gridTopology = null)
    {
        GridTopology = gridTopology;
    }

    internal IGridTopology? GridTopology { get; }

    internal static List<RiverSegment> FinalizeVisibleRivers(
        IReadOnlyList<RiverSegment> rivers,
        int width,
        int height,
        int maxEndorheicCount = int.MaxValue) =>
        FinalizeVisibleRivers(rivers, width, height, maxEndorheicCount, new CylindricalXTopology(width, height));

    internal static List<RiverSegment> FinalizeVisibleRivers(
        IReadOnlyList<RiverSegment> rivers,
        int width,
        int height,
        int maxEndorheicCount,
        IGridTopology gridTopology,
        double[]? hydroSurface = null,
        MapSpatialContext? spatialContext = null,
        HydrologyCatchmentRasters? catchmentRasters = null,
        MapMask? mask = null,
        int[]? lakeIds = null)
    {
        ArgumentNullException.ThrowIfNull(gridTopology);
        if (rivers.Count == 0)
            return [];

        var accepted = rivers
            .OrderByDescending(r => r.Discharge)
            .ThenByDescending(r => r.Cells.Count)
            .ThenBy(r => r.Id)
            .ToList();

        // 1. Build explicit parent links strictly from topological ParentRiverId (never geometric proximity).
        //    Drop mid-land tributaries whose parent was removed (e.g., by crossing repair),
        //    while clearing ParentRiverId if a river reaches its own terminal directly.
        accepted = PruneOrphanedTributaries(accepted, out var parentById);

        // 2. Guarantee an acyclic parent forest via deterministic 3-color cycle detection.
        EnsureAcyclicParentGraph(accepted, parentById);

        // 3. Apply endorheic cap by complete root river systems so no endorheic root is detached from its tributaries.
        if (maxEndorheicCount < int.MaxValue && accepted.Count > 0)
        {
            var acceptedById = accepted.ToDictionary(r => r.Id);
            var rootById = ComputeRootById(accepted, parentById);
            var endorheicRootIds = accepted
                .Where(r => !parentById[r.Id].HasValue && r.Kind == RiverKind.Endorheic)
                .OrderByDescending(r => r.Discharge)
                .ThenBy(r => r.Id)
                .Select(r => r.Id)
                .ToList();

            if (endorheicRootIds.Count > maxEndorheicCount)
            {
                var keepRoots = endorheicRootIds.Take(maxEndorheicCount).ToHashSet();
                accepted = accepted
                    .Where(r =>
                    {
                        var rootId = rootById[r.Id];
                        return acceptedById[rootId].Kind != RiverKind.Endorheic || keepRoots.Contains(rootId);
                    })
                    .ToList();
                var survivingIds = accepted.Select(r => r.Id).ToHashSet();
                foreach (var key in parentById.Keys.Where(id => !survivingIds.Contains(id)).ToList())
                    parentById.Remove(key);
            }
        }

        if (accepted.Count == 0)
            return [];

        // 4. Propagate basin-level target metadata and Variant A mouth semantics in topological (root-before-child) order.
        var byId = accepted.ToDictionary(r => r.Id);
        var childrenById = accepted.ToDictionary(r => r.Id, _ => new List<int>());
        foreach (var river in accepted)
        {
            var parentId = parentById[river.Id];
            if (parentId.HasValue && childrenById.TryGetValue(parentId.Value, out var children))
                children.Add(river.Id);
        }

        var topoOrder = BuildTopologicalRootBeforeChildOrder(accepted, parentById, childrenById);
        var normalizedById = new Dictionary<int, RiverSegment>(accepted.Count);
        var tributarySideById = new Dictionary<int, RiverTributarySide?>();
        var confluenceRatioById = new Dictionary<int, double>();

        foreach (var id in topoOrder)
        {
            var river = byId[id];
            var parentId = parentById[id];
            if (parentId.HasValue && normalizedById.TryGetValue(parentId.Value, out var parent))
            {
                var side = DetermineTributarySide(river, parent, gridTopology, out var confluenceRatio);
                tributarySideById[id] = side;
                confluenceRatioById[id] = confluenceRatio;
                normalizedById[id] = river with
                {
                    DrainageTerminal = parent.DrainageTerminal,
                    TargetKind = parent.TargetKind,
                    TargetId = parent.TargetId,
                    TargetMaritimeZoneId = parent.TargetMaritimeZoneId,
                    MouthKind = null,
                    ParentRiverId = parent.Id,
                    TributarySide = side
                };
            }
            else
            {
                tributarySideById[id] = null;
                confluenceRatioById[id] = 0.0;
                normalizedById[id] = river with
                {
                    MouthKind = river.MouthKind ?? RiverMouthKind.SimpleMouth,
                    ParentRiverId = null,
                    TributarySide = null
                };
            }
        }

        // Order each parent's tributaries deterministically from source to mouth along the parent river.
        foreach (var (parentId, children) in childrenById)
        {
            children.Sort((a, b) =>
            {
                var ratioCmp = confluenceRatioById.GetValueOrDefault(a).CompareTo(confluenceRatioById.GetValueOrDefault(b));
                if (ratioCmp != 0)
                    return ratioCmp;
                var dischargeCmp = normalizedById[b].Discharge.CompareTo(normalizedById[a].Discharge);
                return dischargeCmp != 0 ? dischargeCmp : a.CompareTo(b);
            });
        }

        // 5. Compute Strahler order on the guaranteed-acyclic forest.
        var orderById = new Dictionary<int, int>(accepted.Count);
        int ComputeStrahlerOrder(int id)
        {
            if (orderById.TryGetValue(id, out var cached))
                return cached;

            var children = childrenById[id];
            if (children.Count == 0)
                return orderById[id] = 1;

            var childOrders = children.Select(ComputeStrahlerOrder).OrderDescending().ToList();
            var max = childOrders[0];
            var order = childOrders.Count(o => o == max) >= 2 ? max + 1 : max;
            return orderById[id] = Math.Clamp(order, 1, 9);
        }

        foreach (var id in topoOrder)
            ComputeStrahlerOrder(id);

        // 6. Resolve exact catchment area, cell count, and spherically integrated physical discharge
        //    at each river's gauge cell, rolling up any crossing-repaired confluence whose cell does not
        //    already flow into its parent in EffectiveDownstream.
        var gaugeIndexById = new Dictionary<int, int>(accepted.Count);
        var catchmentAreaById = new Dictionary<int, double>(accepted.Count);
        var catchmentCellsById = new Dictionary<int, int>(accepted.Count);
        var physicalDischargeById = new Dictionary<int, double?>(accepted.Count);

        foreach (var id in topoOrder)
        {
            var river = normalizedById[id];
            if (catchmentRasters is not null && river.Cells.Count > 0)
            {
                var gaugeIdx = ResolveGaugeCellIndex(river, width, height, mask, lakeIds);
                gaugeIndexById[id] = gaugeIdx;
                catchmentAreaById[id] = catchmentRasters.CatchmentAreaKm2[gaugeIdx];
                catchmentCellsById[id] = catchmentRasters.CatchmentCellCounts[gaugeIdx];
                physicalDischargeById[id] = catchmentRasters.PhysicalDischargeM3PerSec[gaugeIdx];
            }
            else
            {
                gaugeIndexById[id] = -1;
                catchmentAreaById[id] = river.CatchmentAreaKm2;
                catchmentCellsById[id] = river.CatchmentCellCount;
                physicalDischargeById[id] = null;
            }
        }

        if (catchmentRasters is not null)
        {
            // Bottom-up pass (children before parents) to roll up any residual crossing-repaired confluence
            // whose gauge cell was not already upstream of its parent's gauge cell.
            for (var i = topoOrder.Count - 1; i >= 0; i--)
            {
                var childId = topoOrder[i];
                var parentId = parentById.GetValueOrDefault(childId);
                if (!parentId.HasValue || !gaugeIndexById.TryGetValue(parentId.Value, out var parentGauge))
                    continue;

                var childGauge = gaugeIndexById[childId];
                if (childGauge < 0 || parentGauge < 0)
                    continue;

                if (!FlowsInto(catchmentRasters.EffectiveDownstream, childGauge, parentGauge))
                {
                    catchmentAreaById[parentId.Value] += catchmentAreaById[childId];
                    catchmentCellsById[parentId.Value] += catchmentCellsById[childId];
                    if (physicalDischargeById[parentId.Value].HasValue && physicalDischargeById[childId].HasValue)
                        physicalDischargeById[parentId.Value] = physicalDischargeById[parentId.Value]!.Value + physicalDischargeById[childId]!.Value;
                }
            }
        }

        var maxDischarge = Math.Max(1.0, accepted.Max(r => r.Discharge));
        var maxLength = Math.Max(1, accepted.Max(r => r.Cells.Count));
        var shortLimit = Math.Clamp((int)Math.Round(Math.Sqrt(width * height) / 34.0), 5, 8);
        var metrics = spatialContext is not null ? TerrainSpatialMetrics.Create(width, height, spatialContext, gridTopology) : null;
        var lengthScale = metrics is not null ? Math.Clamp(metrics.PlanetRadiusKm / HydrologySpatialMetrics.DefaultPlanetRadiusKm, 0.25, 2.5) : 1.0;
        var areaScale = lengthScale * lengthScale;
        var shortLimitKm = metrics is not null ? 260.0 * lengthScale : 0.0;
        var majorDischargeFloorQ = metrics is not null
            ? Math.Max(2200.0 * areaScale, (metrics.TotalAreaKm2 / Math.Max(1, width * height)) * HydrologySpatialMetrics.SpecificRunoffM3PerSecPerKm2 * 12.0)
            : 0.0;

        return normalizedById.Values
            .Select(r =>
            {
                var order = orderById.GetValueOrDefault(r.Id, 1);
                var rank = Math.Clamp(
                    Math.Sqrt(r.Discharge / maxDischarge) * 0.62 +
                    Math.Sqrt(r.Cells.Count / (double)maxLength) * 0.24 +
                    Math.Clamp(order / 4.0, 0.0, 1.0) * 0.14,
                    0.0,
                    1.0);
                var physicalDischarge = physicalDischargeById.GetValueOrDefault(r.Id);
                bool isMajor;
                if (metrics is not null && physicalDischarge.HasValue)
                {
                    var riverLengthKm = ComputeCellPathLengthKm(r.Cells, metrics);
                    var meanSlopeMPerKm = riverLengthKm > 1e-3
                        ? Math.Max(0.0, r.SourceElevationMeters - r.MouthElevationMeters) / riverLengthKm
                        : 0.0;
                    isMajor = (physicalDischarge.Value >= majorDischargeFloorQ &&
                               r.Cells.Count > shortLimit &&
                               riverLengthKm > shortLimitKm &&
                               !(meanSlopeMPerKm > 0.50 && physicalDischarge.Value < majorDischargeFloorQ * 1.35)) ||
                              order >= 3 ||
                              rank >= 0.68;
                }
                else
                {
                    isMajor = r.Discharge >= 180.0 && r.Cells.Count > shortLimit && !(r.MeanSlope > 16.0 && r.Discharge < 240.0) || order >= 3 || rank >= 0.68;
                }

                var sourceElevation = hydroSurface is not null
                    ? SampleHydroElevation(hydroSurface, width, height, r.Source)
                    : r.SourceElevationMeters;
                var mouthElevation = hydroSurface is not null
                    ? SampleHydroElevation(hydroSurface, width, height, r.Mouth)
                    : r.MouthElevationMeters;
                var (estimatedWidth, estimatedDepth) = RiverChannelGeometryEstimator.Estimate(
                    r,
                    spatialContext,
                    width,
                    height,
                    physicalDischarge);
                return r with
                {
                    Order = order,
                    IsMajor = isMajor,
                    VisibleRank = Math.Round(rank, 4),
                    ParentRiverId = parentById.GetValueOrDefault(r.Id),
                    TributaryIds = childrenById.GetValueOrDefault(r.Id) ?? [],
                    TributarySide = tributarySideById.GetValueOrDefault(r.Id),
                    SourceElevationMeters = sourceElevation,
                    MouthElevationMeters = mouthElevation,
                    EstimatedWidthMeters = estimatedWidth,
                    EstimatedDepthMeters = estimatedDepth,
                    CatchmentAreaKm2 = Math.Round(catchmentAreaById.GetValueOrDefault(r.Id, r.CatchmentAreaKm2), 2),
                    CatchmentCellCount = catchmentCellsById.GetValueOrDefault(r.Id, r.CatchmentCellCount)
                };
            })
            .OrderByDescending(r => r.Discharge)
            .ThenBy(r => r.Id)
            .ToList();
    }

    internal List<RiverSegment> ExtractRivers(
        MapMask mask,
        ElevationMap elevation,
        WaterBodyTopology topology,
        WaterSurfaceMap waterSurfaces,
        RiverTopologyGraph riverTopology,
        double[] hydroSurface,
        int[] flowDirections,
        double[] accumulation,
        int[] basinIds,
        int[] lakeIds,
        LandComponentMap landComponents,
        HashSet<int> validEndorheicBasins,
        HydrologyGenerationOptions options,
        List<RiverMouth> mouths,
        IReadOnlyList<LakeOutlet> outlets,
        MaritimeZoneMap? maritimeZones = null,
        HydrologyCatchmentRasters? catchmentRasters = null,
        HydrologyFastGrid? fastGrid = null,
        AlluvialTransportResult? alluvialTransport = null,
        CrustFieldMap? crustFields = null,
        RiftProvinceMap? riftProvinces = null,
        SedimentaryBasinMap? sedimentaryBasins = null,
        ClimateRunoffEstimate? climate = null)
    {
        var width = mask.Width;
        var height = mask.Height;
        var upstream = riverTopology.BuildUpstreamAdjacency();
        var upstreamDepths = riverTopology.BuildLongestUpstreamDepths(upstream);
        var metrics = fastGrid?.Metrics;
        var lengthScale = fastGrid?.PlanetLengthScale ?? 1.0;
        var areaScale = fastGrid?.PlanetAreaScale ?? 1.0;
        var dynamicShortLimitKm = metrics is not null ? 240.0 * lengthScale : 0.0;
        var minEndorheicLengthKm = metrics is not null ? 260.0 * lengthScale : 0.0;
        var shortDischargeFloorQ = metrics is not null
            ? Math.Max(1150.0 * areaScale, (metrics.TotalAreaKm2 / Math.Max(1, width * height)) * HydrologySpatialMetrics.SpecificRunoffM3PerSecPerKm2 * 6.0)
            : 0.0;
        var mouthsByTerminal = Enumerable.Range(0, riverTopology.CellsSpan.Length)
            .Where(riverTopology.Contains)
            .Where(i => riverTopology.GetDownstream(i) < 0)
            .OrderByDescending(i => accumulation[i])
            .ThenByDescending(i => upstreamDepths[i])
            .ToList();

        // Track the exact owning RiverSegment.Id per cell (0 = unclaimed) so every tributary
        // binds topologically to the river it actually flows into.
        var cellOwnerRiverId = new int[riverTopology.CellsSpan.Length];
        var rivers = new List<RiverSegment>();
        var riversById = new Dictionary<int, RiverSegment>();
        var maxRivers = Math.Clamp((int)Math.Round(Math.Sqrt(width * height) * 2.35 *
                                                    Math.Max(0.25, options.MajorRiverCountMultiplier) *
                                                    (1.0 + Math.Max(0.0, options.MajorRiverTributaryMultiplier) * 0.35)), 48, 2400);
        var componentCounts = new Dictionary<int, int>();
        var componentById = landComponents.Components.ToDictionary(c => c.Id);
        var nextRiverId = 1;
        var outletLakeIds = outlets.Where(o => o.HasOutlet).Select(o => o.LakeId.Value).ToHashSet();

        foreach (var mouthIndex in mouthsByTerminal)
            TryAddRiverFromMouth(mouthIndex, isTributary: false);

        var addedTributary = true;
        while (addedTributary && rivers.Count < maxRivers)
        {
            addedTributary = false;
            var tributaryMouths = Enumerable.Range(0, riverTopology.CellsSpan.Length)
                .Where(i => riverTopology.Contains(i) && cellOwnerRiverId[i] == 0)
                .Where(i =>
                {
                    var downstream = riverTopology.GetDownstream(i);
                    return downstream >= 0 && cellOwnerRiverId[downstream] > 0;
                })
                .OrderByDescending(i => accumulation[i])
                .ThenByDescending(i => upstreamDepths[i])
                .ToList();

            foreach (var mouthIndex in tributaryMouths)
                addedTributary |= TryAddRiverFromMouth(mouthIndex, isTributary: true);
        }

        var remainingBranches = Enumerable.Range(0, riverTopology.CellsSpan.Length)
            .Where(i => riverTopology.Contains(i) && cellOwnerRiverId[i] == 0)
            .Where(i => HasImmediateRenderableOutlet(i, riverTopology, flowDirections, lakeIds, mask, topology, cellOwnerRiverId, width, height, riverTopology.GridTopology) ||
                        upstreamDepths[i] >= 6)
            .OrderByDescending(i => accumulation[i])
            .ThenByDescending(i => upstreamDepths[i])
            .ToList();
        foreach (var mouthIndex in remainingBranches)
        {
            if (rivers.Count >= maxRivers)
                break;
            TryAddRiverFromMouth(mouthIndex, isTributary: true);
        }

        return rivers
            .OrderByDescending(r => r.Discharge)
            .ThenBy(r => r.Id)
            .ToList();

        bool TryAddRiverFromMouth(int mouthIndex, bool isTributary)
        {
            if (rivers.Count >= maxRivers || cellOwnerRiverId[mouthIndex] > 0)
                return false;

            var minSourceAccumulation = Math.Clamp(accumulation[mouthIndex] * (isTributary ? 0.005 : 0.002), 1.5, 4.0);
            var path = BuildMainstemPath(
                mouthIndex,
                upstream,
                upstreamDepths,
                accumulation,
                cellOwnerRiverId,
                riverTopology,
                lakeIds,
                minSourceAccumulation,
                width,
                preferDepth: false,
                riverTopology.GridTopology,
                flowDirections);
            if (path.Count == 0)
                return false;

            path.Reverse();
            var cells = path.Select(i => new GridPoint(i % width, i / width)).ToList();
            var source = cells[0];
            var dryMouthCell = cells[^1];
            var topologyDownstream = riverTopology.GetDownstream(mouthIndex);
            var segmentOutletIndex = FindSegmentOutletIndex(mouthIndex, riverTopology, flowDirections, lakeIds, mask, topology, cellOwnerRiverId, width, height, riverTopology.GridTopology);
            var segmentOutlet = new GridPoint(segmentOutletIndex % width, segmentOutletIndex / width);
            if (segmentOutletIndex != mouthIndex)
            {
                if (segmentOutletIndex == topologyDownstream)
                {
                    // Single planar step in RiverTopologyGraph (including planarity-redirected confluences).
                    cells.Add(segmentOutlet);
                }
                else
                {
                    var current = mouthIndex;
                    var guard = 0;
                    while (current != segmentOutletIndex && guard++ < flowDirections.Length)
                    {
                        var downstream = DownstreamIndex(current, flowDirections[current], riverTopology.GridTopology);
                        if (downstream < 0 || downstream == current)
                            break;
                        current = downstream;
                        cells.Add(new GridPoint(current % width, current / width));
                    }
                }

                dryMouthCell = cells[^1];
            }

            var segmentEndsInWater = segmentOutletIndex != mouthIndex && IsWaterTarget(segmentOutlet, mask, topology, lakeIds);
            var ownerAtOutlet = segmentOutletIndex != mouthIndex && !segmentEndsInWater
                ? cellOwnerRiverId[segmentOutletIndex]
                : 0;
            var segmentEndsInConfluence = ownerAtOutlet > 0;
            int? parentRiverId = segmentEndsInConfluence ? ownerAtOutlet : null;

            GridPoint terminal;
            TargetRef target;
            bool targetIsClosedLake;
            MaritimeZoneId? targetMaritimeZoneId;
            if (parentRiverId.HasValue && riversById.TryGetValue(parentRiverId.Value, out var parentRiver))
            {
                terminal = parentRiver.DrainageTerminal;
                target = new TargetRef(parentRiver.TargetKind, parentRiver.TargetId);
                targetIsClosedLake = parentRiver.Kind == RiverKind.Endorheic &&
                                     parentRiver.TargetKind is DrainageTargetKind.Lake or DrainageTargetKind.InlandSea;
                targetMaritimeZoneId = parentRiver.TargetMaritimeZoneId;
            }
            else
            {
                var terminalIndex = FindMouthTargetIndex(mouthIndex, flowDirections, lakeIds, mask, topology, width, height, riverTopology.GridTopology);
                terminal = new GridPoint(terminalIndex % width, terminalIndex / width);
                target = ResolveTarget(terminal, mask, topology, waterSurfaces, lakeIds);
                targetIsClosedLake = IsClosedLakeTarget(target, outletLakeIds);
                targetMaritimeZoneId = ResolveTargetMaritimeZoneId(target.Kind, terminal, maritimeZones, riverTopology.GridTopology);
            }

            if (target.Kind == DrainageTargetKind.EndorheicDryBasin &&
                !validEndorheicBasins.Contains(basinIds[mouthIndex]))
                return false;

            var preliminarySourceLakeId = ResolveSourceLakeId(source, flowDirections, accumulation, lakeIds, outlets, width, riverTopology.GridTopology);
            var pathLengthKm = metrics is not null ? ComputeCellPathLengthKm(cells, metrics) : 0.0;
            var minLength = target.Kind == DrainageTargetKind.EndorheicDryBasin ? 8 : 12;
            var tooShortEndorheic = metrics is not null
                ? pathLengthKm < minEndorheicLengthKm
                : cells.Count < minLength;
            if (tooShortEndorheic && target.Kind == DrainageTargetKind.EndorheicDryBasin && !EndsInWater(dryMouthCell, mask, topology, lakeIds))
                return false;
            if (isTributary && cells.Count < 4 && !segmentEndsInWater && !preliminarySourceLakeId.HasValue)
                return false;
            var mouthPhysicalQ = catchmentRasters?.PhysicalDischargeM3PerSec[mouthIndex];
            if (cells.Count < 3 && segmentEndsInWater &&
                (mouthPhysicalQ.HasValue ? mouthPhysicalQ.Value < shortDischargeFloorQ * 0.70 : accumulation[mouthIndex] < 60.0) &&
                !preliminarySourceLakeId.HasValue)
                return false;
            if (cells.Count < 3 && !segmentEndsInWater && !segmentEndsInConfluence && !preliminarySourceLakeId.HasValue)
                return false;
            if (cells.Count <= 2 && Distance(source, segmentOutlet, riverTopology.GridTopology) > 2.25)
                return false;
            var dynamicShortLimit = Math.Clamp((int)Math.Round(Math.Sqrt(width * height) / 38.0), 4, 8);
            if (metrics is not null && mouthPhysicalQ.HasValue)
            {
                if ((cells.Count <= dynamicShortLimit || pathLengthKm <= dynamicShortLimitKm) &&
                    mouthPhysicalQ.Value < shortDischargeFloorQ &&
                    !segmentEndsInConfluence &&
                    !preliminarySourceLakeId.HasValue)
                {
                    return false;
                }
            }
            else
            {
                if (cells.Count <= dynamicShortLimit && accumulation[mouthIndex] < 85.0 && !segmentEndsInConfluence && !preliminarySourceLakeId.HasValue)
                    return false;
            }

            var discharge = accumulation[mouthIndex];
            if (!RiverPathGeometryValidator.IsSimpleCellPath(cells, width, riverTopology.GridTopology))
                cells = RemoveDuplicateCells(cells);

            if (cells.Count < 2 || !RiverPathGeometryValidator.IsSimpleCellPath(cells, width, riverTopology.GridTopology))
                return false;

            source = cells[0];
            dryMouthCell = cells[^1];
            var postCleanupTooShortEndorheic = metrics is not null
                ? ComputeCellPathLengthKm(cells, metrics) < minEndorheicLengthKm
                : cells.Count < minLength;
            if (target.Kind == DrainageTargetKind.EndorheicDryBasin && postCleanupTooShortEndorheic && !EndsInWater(dryMouthCell, mask, topology, lakeIds))
                return false;

            var componentId = landComponents.ComponentIds[source.Y * width + source.X];
            if (!CanAddRiverForComponent(componentId, componentById, componentCounts, options, areaScale))
                return false;

            var meanSlope = ComputeMeanSlopeFromHydro(hydroSurface, width, cells, terminal, target.Kind);
            var gaugeCell = segmentEndsInWater && cells.Count >= 2 ? cells[^2] : cells[^1];
            var gaugeIdx = Math.Clamp(gaugeCell.Y, 0, height - 1) * width + Math.Clamp(gaugeCell.X, 0, width - 1);
            var riverLengthKm = metrics is not null ? ComputeCellPathLengthKm(cells, metrics) : 0.0;
            var meanSlopeMPerKm = metrics is not null && riverLengthKm > 1e-3
                ? Math.Max(0.0, hydroSurface[source.Y * width + source.X] - (target.Kind == DrainageTargetKind.Ocean ? 0.0 : hydroSurface[terminal.Y * width + terminal.X])) / riverLengthKm
                : 0.0;
            var lowerCourseSlopeMPerKm = metrics is not null
                ? ComputeLowerCourseSlopeMPerKm(hydroSurface, width, cells, terminal, target.Kind, metrics, lengthScale)
                : 0.0;
            var gaugePhysicalQ = catchmentRasters is not null ? catchmentRasters.PhysicalDischargeM3PerSec[gaugeIdx] : mouthPhysicalQ;
            var mouthSedimentLoad = alluvialTransport is not null ? alluvialTransport.SedimentFlux[gaugeIdx] : 0.0;
            var mouthAlluvialDeposition = alluvialTransport is not null ? alluvialTransport.AlluvialDepositionIndex[gaugeIdx] : 0.0;

            var kind = ClassifyRiver(
                elevation,
                cells,
                segmentEndsInWater,
                target.Kind,
                targetIsClosedLake,
                discharge,
                meanSlope,
                meanSlopeMPerKm,
                lowerCourseSlopeMPerKm,
                gaugePhysicalQ,
                metrics,
                areaScale,
                crustFields,
                riftProvinces,
                sedimentaryBasins);
            RiverMouthKind? mouthKind = parentRiverId.HasValue
                ? null
                : ClassifyMouth(
                    elevation,
                    gaugeCell,
                    terminal,
                    target.Kind,
                    discharge,
                    meanSlope,
                    lowerCourseSlopeMPerKm,
                    gaugePhysicalQ,
                    mouthSedimentLoad,
                    mouthAlluvialDeposition,
                    options,
                    fastGrid,
                    crustFields,
                    sedimentaryBasins,
                    climate);
            var riverMouth = segmentOutlet;
            var sourceLakeId = ResolveSourceLakeId(source, flowDirections, accumulation, lakeIds, outlets, width, riverTopology.GridTopology);
            var sourceElevation = SampleHydroElevation(hydroSurface, width, height, source);
            var mouthElevation = SampleHydroElevation(hydroSurface, width, height, riverMouth);
            var initialPolyline = cells.Select(c => new MapPoint(c.X + 0.5, c.Y + 0.5)).ToList();
            var riverId = nextRiverId++;
            var river = new RiverSegment(
                riverId,
                cells,
                initialPolyline,
                source,
                riverMouth,
                terminal,
                componentId <= 0 ? null : componentId,
                target.Kind,
                target.TargetId,
                Math.Round(discharge, 3),
                Math.Round((double)cells.Count, 2),
                Math.Round(meanSlope, 5),
                kind,
                mouthKind,
                ParentRiverId: parentRiverId,
                TargetMaritimeZoneId: targetMaritimeZoneId,
                SourceLakeId: sourceLakeId,
                SourceElevationMeters: sourceElevation,
                MouthElevationMeters: mouthElevation,
                CatchmentAreaKm2: catchmentRasters is not null ? Math.Round(catchmentRasters.CatchmentAreaKm2[mouthIndex], 2) : 0.0,
                CatchmentCellCount: catchmentRasters is not null ? catchmentRasters.CatchmentCellCounts[mouthIndex] : 0);

            foreach (var index in path)
                cellOwnerRiverId[index] = riverId;
            if (componentId > 0)
                componentCounts[componentId] = componentCounts.GetValueOrDefault(componentId) + 1;

            rivers.Add(river);
            riversById[riverId] = river;
            if (!parentRiverId.HasValue)
                mouths.Add(new RiverMouth(river.Id, riverMouth, target.Kind, target.TargetId, mouthKind ?? RiverMouthKind.SimpleMouth, river.Discharge, targetMaritimeZoneId));
            return true;
        }
    }

    internal static MaritimeZoneId? ResolveTargetMaritimeZoneId(
        DrainageTargetKind targetKind,
        GridPoint terminal,
        MaritimeZoneMap? maritimeZones,
        IGridTopology gridTopology)
    {
        if (maritimeZones is null || targetKind != DrainageTargetKind.Ocean)
            return null;

        var x = Math.Clamp(terminal.X, 0, maritimeZones.Width - 1);
        var y = Math.Clamp(terminal.Y, 0, maritimeZones.Height - 1);
        var direct = maritimeZones.GetZoneId(x, y);
        if (direct.HasValue)
            return direct;

        var point = new GridPoint(x, y);
        MaritimeZoneId? best = null;
        foreach (var neighbor in gridTopology.GetNeighbors4(point))
        {
            var zoneId = maritimeZones.GetZoneId(neighbor);
            if (zoneId.HasValue && (!best.HasValue || zoneId.Value.Value < best.Value.Value))
                best = zoneId;
        }

        if (best.HasValue)
            return best;

        foreach (var neighbor in gridTopology.GetNeighbors8(point))
        {
            var zoneId = maritimeZones.GetZoneId(neighbor);
            if (zoneId.HasValue && (!best.HasValue || zoneId.Value.Value < best.Value.Value))
                best = zoneId;
        }

        return best;
    }

    internal static WaterBodyId? ResolveSourceLakeId(
        GridPoint source,
        int[] flowDirections,
        double[] accumulation,
        int[] lakeIds,
        IReadOnlyList<LakeOutlet> outlets,
        int width,
        IGridTopology gridTopology)
    {
        var sourceIndex = source.Y * width + source.X;
        var bestLakeId = 0;
        var bestAcc = double.NegativeInfinity;

        foreach (var neighbor in gridTopology.GetNeighbors8(source))
        {
            var neighborIndex = neighbor.Y * width + neighbor.X;
            var lakeId = lakeIds[neighborIndex];
            if (lakeId <= 0)
                continue;

            var downstream = DownstreamIndex(neighborIndex, flowDirections[neighborIndex], gridTopology);
            if (downstream != sourceIndex)
                continue;

            var acc = accumulation[neighborIndex];
            if (acc > bestAcc + 1e-6 || (Math.Abs(acc - bestAcc) <= 1e-6 && (bestLakeId == 0 || lakeId < bestLakeId)))
            {
                bestAcc = acc;
                bestLakeId = lakeId;
            }
        }

        if (bestLakeId > 0)
            return new WaterBodyId(bestLakeId);

        WaterBodyId? matchedOutlet = null;
        foreach (var outlet in outlets)
        {
            if (!outlet.HasOutlet)
                continue;
            if (outlet.OutletCell == source || outlet.DownstreamCell == source)
            {
                if (!matchedOutlet.HasValue || outlet.LakeId.Value < matchedOutlet.Value.Value)
                    matchedOutlet = outlet.LakeId;
            }
        }

        return matchedOutlet;
    }

    internal static RiverTributarySide DetermineTributarySide(
        RiverSegment child,
        RiverSegment parent,
        IGridTopology gridTopology,
        out double confluenceArcRatio)
    {
        confluenceArcRatio = 0.0;
        var bestSin = 0.0;

        if (parent.Polyline.Count >= 2 && child.Polyline.Count >= 2)
        {
            var parentUnwrapped = UnwrapPolylineForward(parent.Polyline, gridTopology, out var parentArc, out var parentLen);
            var projection = ProjectPointOntoUnwrappedPolyline(child.Polyline[^1], parentUnwrapped, parentArc, gridTopology);
            confluenceArcRatio = parentLen > 1e-6 ? Math.Clamp(projection.ArcPosition / parentLen, 0.0, 1.0) : 0.0;

            var childUnwrapped = UnwrapPolylineBackwardFromAnchor(child.Polyline, projection.Point, gridTopology, out var childBackArc, out var childLen);

            ReadOnlySpan<double> radii = [2.5, 4.5, 8.0, 1.2];
            foreach (var r in radii)
            {
                var pBefore = SampleAlongArc(parentUnwrapped, parentArc, Math.Max(0.0, projection.ArcPosition - r));
                var pAfter = SampleAlongArc(parentUnwrapped, parentArc, Math.Min(parentLen, projection.ArcPosition + r));
                var tx = pAfter.X - pBefore.X;
                var ty = pAfter.Y - pBefore.Y;

                var tUp = SampleAlongArc(childUnwrapped, childBackArc, Math.Min(childLen, r));
                var ux = tUp.X - projection.Point.X;
                var uy = tUp.Y - projection.Point.Y;

                var tLen = Math.Sqrt(tx * tx + ty * ty);
                var uLen = Math.Sqrt(ux * ux + uy * uy);
                if (tLen <= 1e-6 || uLen <= 1e-6)
                    continue;

                // In screen/grid coordinates (+X east, +Y south):
                // cross(parentDownstream, tributaryUpstreamFromConfluence) < 0 => Left bank; > 0 => Right bank.
                var sinTheta = (tx * uy - ty * ux) / (tLen * uLen);
                if (Math.Abs(sinTheta) > Math.Abs(bestSin))
                    bestSin = sinTheta;
                if (Math.Abs(sinTheta) >= 0.08)
                    return sinTheta < 0.0 ? RiverTributarySide.Left : RiverTributarySide.Right;
            }
        }

        // Fallback to canonical cell paths if the local confluence polylines are nearly collinear.
        if (parent.Cells.Count >= 2 && child.Cells.Count >= 2)
        {
            var parentIdx = FindNearestCellIndex(parent.Cells, child.Mouth, gridTopology);
            if (parent.Polyline.Count < 2)
                confluenceArcRatio = parentIdx / (double)Math.Max(1, parent.Cells.Count - 1);

            ReadOnlySpan<int> cellRadii = [2, 4, 8, 1];
            foreach (var r in cellRadii)
            {
                var beforeIdx = Math.Max(0, parentIdx - r);
                var afterIdx = Math.Min(parent.Cells.Count - 1, parentIdx + r);
                var tx = GridTopologyMath.WrappedDeltaX(gridTopology, parent.Cells[afterIdx].X - parent.Cells[beforeIdx].X);
                var ty = (double)(parent.Cells[afterIdx].Y - parent.Cells[beforeIdx].Y);

                var childUpIdx = Math.Max(0, child.Cells.Count - 1 - r);
                var anchorCell = parent.Cells[parentIdx];
                var ux = GridTopologyMath.WrappedDeltaX(gridTopology, child.Cells[childUpIdx].X - anchorCell.X);
                var uy = (double)(child.Cells[childUpIdx].Y - anchorCell.Y);

                var tLen = Math.Sqrt(tx * tx + ty * ty);
                var uLen = Math.Sqrt(ux * ux + uy * uy);
                if (tLen <= 1e-6 || uLen <= 1e-6)
                    continue;

                var sinTheta = (tx * uy - ty * ux) / (tLen * uLen);
                if (Math.Abs(sinTheta) > Math.Abs(bestSin))
                    bestSin = sinTheta;
                if (Math.Abs(sinTheta) >= 0.08)
                    return sinTheta < 0.0 ? RiverTributarySide.Left : RiverTributarySide.Right;
            }
        }

        return bestSin <= 0.0 ? RiverTributarySide.Left : RiverTributarySide.Right;
    }

    private static List<RiverSegment> PruneOrphanedTributaries(
        List<RiverSegment> rivers,
        out Dictionary<int, int?> parentById)
    {
        var current = rivers.ToList();
        parentById = new Dictionary<int, int?>(current.Count);

        while (true)
        {
            var byId = current.ToDictionary(r => r.Id);
            var next = new List<RiverSegment>(current.Count);
            parentById.Clear();
            var removedAny = false;

            foreach (var river in current)
            {
                if (!river.ParentRiverId.HasValue)
                {
                    parentById[river.Id] = null;
                    next.Add(river);
                    continue;
                }

                var parentId = river.ParentRiverId.Value;
                if (parentId == river.Id)
                {
                    parentById[river.Id] = null;
                    next.Add(river with { ParentRiverId = null });
                    continue;
                }

                if (byId.ContainsKey(parentId))
                {
                    parentById[river.Id] = parentId;
                    next.Add(river);
                    continue;
                }

                // Parent was removed earlier (e.g., short crossing stub). Keep only if this river
                // actually terminates at its own water/dry-basin terminal; otherwise drop cleanly.
                if (river.Mouth == river.DrainageTerminal)
                {
                    parentById[river.Id] = null;
                    next.Add(river with { ParentRiverId = null });
                }
                else
                {
                    removedAny = true;
                }
            }

            current = next;
            if (!removedAny)
                break;
        }

        return current;
    }

    private static void EnsureAcyclicParentGraph(
        IReadOnlyList<RiverSegment> rivers,
        Dictionary<int, int?> parentById)
    {
        var byId = rivers.ToDictionary(r => r.Id);
        var orderedIds = rivers.Select(r => r.Id).OrderBy(id => id).ToList();

        while (true)
        {
            var state = new Dictionary<int, byte>(rivers.Count);
            var brokeCycle = false;

            foreach (var startId in orderedIds)
            {
                if (state.GetValueOrDefault(startId) != 0)
                    continue;

                var stack = new List<int>();
                var stackIndex = new Dictionary<int, int>();
                var current = (int?)startId;

                while (current.HasValue && byId.ContainsKey(current.Value))
                {
                    var node = current.Value;
                    var nodeState = state.GetValueOrDefault(node);
                    if (nodeState == 2)
                        break;

                    if (nodeState == 1 && stackIndex.TryGetValue(node, out var cycleStart))
                    {
                        var cycleNodes = stack.Skip(cycleStart).ToList();
                        var weakest = cycleNodes
                            .OrderBy(id => byId[id].Discharge)
                            .ThenByDescending(id => id)
                            .First();
                        parentById[weakest] = null;
                        brokeCycle = true;
                        break;
                    }

                    state[node] = 1;
                    stackIndex[node] = stack.Count;
                    stack.Add(node);
                    current = parentById.GetValueOrDefault(node);
                }

                foreach (var visitedNode in stack)
                    state[visitedNode] = 2;

                if (brokeCycle)
                    break;
            }

            if (!brokeCycle)
                break;
        }
    }

    private static Dictionary<int, int> ComputeRootById(
        IReadOnlyList<RiverSegment> rivers,
        Dictionary<int, int?> parentById)
    {
        var rootById = new Dictionary<int, int>(rivers.Count);
        foreach (var river in rivers)
        {
            var curr = river.Id;
            var guard = 0;
            while (parentById.TryGetValue(curr, out var parent) && parent.HasValue && guard++ < rivers.Count)
                curr = parent.Value;
            rootById[river.Id] = curr;
        }

        return rootById;
    }

    private static List<int> BuildTopologicalRootBeforeChildOrder(
        IReadOnlyList<RiverSegment> rivers,
        Dictionary<int, int?> parentById,
        Dictionary<int, List<int>> childrenById)
    {
        var ordered = new List<int>(rivers.Count);
        var queue = new Queue<int>(
            rivers
                .Where(r => !parentById.GetValueOrDefault(r.Id).HasValue)
                .OrderBy(r => r.Id)
                .Select(r => r.Id));
        var visited = new HashSet<int>();

        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            if (!visited.Add(id))
                continue;
            ordered.Add(id);

            if (!childrenById.TryGetValue(id, out var children))
                continue;
            foreach (var childId in children.OrderBy(c => c))
                queue.Enqueue(childId);
        }

        foreach (var river in rivers.OrderBy(r => r.Id))
        {
            if (visited.Add(river.Id))
                ordered.Add(river.Id);
        }

        return ordered;
    }

    private static double SampleHydroElevation(double[] hydroSurface, int width, int height, GridPoint point)
    {
        var x = Math.Clamp(point.X, 0, width - 1);
        var y = Math.Clamp(point.Y, 0, height - 1);
        return Math.Round(hydroSurface[y * width + x], 2);
    }

    private static int ResolveGaugeCellIndex(
        RiverSegment river,
        int width,
        int height,
        MapMask? mask,
        int[]? lakeIds)
    {
        var last = river.Cells[^1];
        var lastX = Math.Clamp(last.X, 0, width - 1);
        var lastY = Math.Clamp(last.Y, 0, height - 1);
        var lastIdx = lastY * width + lastX;

        var lastIsConfluenceOrWater = river.ParentRiverId.HasValue ||
            (mask is not null && !mask.IsLand(new GridPoint(lastX, lastY))) ||
            (lakeIds is not null && lakeIds[lastIdx] > 0);

        if (lastIsConfluenceOrWater && river.Cells.Count >= 2)
        {
            var prev = river.Cells[^2];
            return Math.Clamp(prev.Y, 0, height - 1) * width + Math.Clamp(prev.X, 0, width - 1);
        }

        return lastIdx;
    }

    private static bool FlowsInto(int[] effectiveDownstream, int startIndex, int targetIndex)
    {
        var current = startIndex;
        var guard = 0;
        while (current >= 0 && guard++ < effectiveDownstream.Length)
        {
            if (current == targetIndex)
                return true;
            current = effectiveDownstream[current];
        }

        return false;
    }

    private static List<MapPoint> UnwrapPolylineForward(
        IReadOnlyList<MapPoint> polyline,
        IGridTopology gridTopology,
        out double[] cumulativeArc,
        out double totalLength)
    {
        var unwrapped = new List<MapPoint>(polyline.Count) { polyline[0] };
        cumulativeArc = new double[polyline.Count];
        totalLength = 0.0;
        for (var i = 1; i < polyline.Count; i++)
        {
            var prev = unwrapped[i - 1];
            var dx = GridTopologyMath.WrappedDeltaX(gridTopology, polyline[i].X - prev.X);
            var dy = polyline[i].Y - prev.Y;
            var next = new MapPoint(prev.X + dx, polyline[i].Y);
            unwrapped.Add(next);
            totalLength += Math.Sqrt(dx * dx + dy * dy);
            cumulativeArc[i] = totalLength;
        }

        return unwrapped;
    }

    private static List<MapPoint> UnwrapPolylineBackwardFromAnchor(
        IReadOnlyList<MapPoint> polyline,
        MapPoint anchorAtMouth,
        IGridTopology gridTopology,
        out double[] backwardArc,
        out double totalLength)
    {
        var count = polyline.Count;
        // Result index 0 is the mouth (at anchorAtMouth), increasing upstream toward the source.
        var reversed = new List<MapPoint>(count) { anchorAtMouth };
        backwardArc = new double[count];
        totalLength = 0.0;

        for (var i = count - 2; i >= 0; i--)
        {
            var dx = GridTopologyMath.WrappedDeltaX(gridTopology, polyline[i].X - polyline[i + 1].X);
            var dy = polyline[i].Y - polyline[i + 1].Y;
            var prev = reversed[^1];
            reversed.Add(new MapPoint(prev.X + dx, prev.Y + dy));
            totalLength += Math.Sqrt(dx * dx + dy * dy);
            backwardArc[reversed.Count - 1] = totalLength;
        }

        return reversed;
    }

    private static (MapPoint Point, double ArcPosition) ProjectPointOntoUnwrappedPolyline(
        MapPoint target,
        List<MapPoint> unwrapped,
        double[] cumulativeArc,
        IGridTopology gridTopology)
    {
        var bestPoint = unwrapped[0];
        var bestArc = 0.0;
        var bestDistSq = double.PositiveInfinity;

        for (var i = 0; i < unwrapped.Count - 1; i++)
        {
            var a = unwrapped[i];
            var b = unwrapped[i + 1];
            var targetX = a.X + GridTopologyMath.WrappedDeltaX(gridTopology, target.X - a.X);
            var targetY = target.Y;

            var abx = b.X - a.X;
            var aby = b.Y - a.Y;
            var lenSq = abx * abx + aby * aby;
            var t = lenSq <= 1e-12
                ? 0.0
                : Math.Clamp(((targetX - a.X) * abx + (targetY - a.Y) * aby) / lenSq, 0.0, 1.0);
            var px = a.X + abx * t;
            var py = a.Y + aby * t;
            var dx = targetX - px;
            var dy = targetY - py;
            var distSq = dx * dx + dy * dy;
            if (distSq < bestDistSq)
            {
                bestDistSq = distSq;
                bestPoint = new MapPoint(px, py);
                bestArc = cumulativeArc[i] + Math.Sqrt(lenSq) * t;
            }
        }

        return (bestPoint, bestArc);
    }

    private static MapPoint SampleAlongArc(List<MapPoint> points, double[] cumulativeArc, double targetArc)
    {
        if (points.Count == 0)
            return default;
        if (points.Count == 1 || targetArc <= 0.0)
            return points[0];
        if (targetArc >= cumulativeArc[^1])
            return points[^1];

        var lo = 0;
        var hi = cumulativeArc.Length - 1;
        while (lo + 1 < hi)
        {
            var mid = (lo + hi) >> 1;
            if (cumulativeArc[mid] <= targetArc)
                lo = mid;
            else
                hi = mid;
        }

        var span = cumulativeArc[hi] - cumulativeArc[lo];
        var t = span <= 1e-12 ? 0.0 : (targetArc - cumulativeArc[lo]) / span;
        return new MapPoint(
            points[lo].X + (points[hi].X - points[lo].X) * t,
            points[lo].Y + (points[hi].Y - points[lo].Y) * t);
    }

    private static int FindNearestCellIndex(IReadOnlyList<GridPoint> cells, GridPoint target, IGridTopology gridTopology)
    {
        var bestIdx = 0;
        var bestDist = double.PositiveInfinity;
        for (var i = 0; i < cells.Count; i++)
        {
            var d = Distance(cells[i], target, gridTopology);
            if (d < bestDist)
            {
                bestDist = d;
                bestIdx = i;
            }
        }

        return bestIdx;
    }

    internal static bool HasImmediateRenderableOutlet(
        int mouthIndex,
        RiverTopologyGraph riverTopology,
        int[] flowDirections,
        int[] lakeIds,
        MapMask mask,
        WaterBodyTopology topology,
        int[] cellOwnerRiverId,
        int width,
        int height,
        IGridTopology? gridTopology = null)
    {
        gridTopology ??= new CylindricalXTopology(width, height);
        var topologyDownstream = riverTopology.GetDownstream(mouthIndex);
        if (topologyDownstream >= 0)
            return cellOwnerRiverId[topologyDownstream] > 0;

        var downstream = DownstreamIndex(mouthIndex, flowDirections[mouthIndex], gridTopology);
        if (downstream < 0)
            return true;

        var downstreamPoint = new GridPoint(downstream % width, downstream / width);
        return IsWaterTarget(downstreamPoint, mask, topology, lakeIds) || cellOwnerRiverId[downstream] > 0;
    }

    internal static int FindSegmentOutletIndex(
        int mouthIndex,
        RiverTopologyGraph riverTopology,
        int[] flowDirections,
        int[] lakeIds,
        MapMask mask,
        WaterBodyTopology topology,
        int[] cellOwnerRiverId,
        int width,
        int height,
        IGridTopology? gridTopology = null)
    {
        // Stop at the first confluence with an already-extracted river, or at the first water cell.
        // Tributaries must terminate at their confluence rather than duplicating the parent trunk.
        gridTopology ??= new CylindricalXTopology(width, height);

        var topologyDownstream = riverTopology.GetDownstream(mouthIndex);
        if (topologyDownstream >= 0 && cellOwnerRiverId[topologyDownstream] > 0)
            return topologyDownstream;

        var current = mouthIndex;
        var guard = 0;
        while (guard++ < flowDirections.Length)
        {
            var dir = flowDirections[current];
            if (dir < 0 || dir >= 8)
                break;

            var downstream = DownstreamIndex(current, dir, gridTopology);
            if (downstream < 0)
                break;

            var downstreamPoint = new GridPoint(downstream % width, downstream / width);
            if (IsWaterTarget(downstreamPoint, mask, topology, lakeIds))
                return downstream;

            if (cellOwnerRiverId[downstream] > 0)
                return downstream;

            current = downstream;
        }

        return mouthIndex;
    }

    internal static List<int> BuildMainstemPath(
        int mouthIndex,
        UpstreamAdjacency upstream,
        int[] upstreamDepths,
        double[] accumulation,
        int[] cellOwnerRiverId,
        RiverTopologyGraph riverTopology,
        int[] lakeIds,
        double minSourceAccumulation,
        int width,
        bool preferDepth,
        IGridTopology? gridTopology = null,
        int[]? flowDirections = null)
    {
        var path = new List<int>();
        var current = mouthIndex;
        var guard = 0;
        var cellCount = upstream.CellCount;
        while (current >= 0 && current < cellCount && guard++ < cellCount)
        {
            if (cellOwnerRiverId[current] > 0 && current != mouthIndex)
                break;

            path.Add(current);
            var next = -1;
            var bestPrimary = double.NegativeInfinity;
            var bestSecondary = double.NegativeInfinity;
            foreach (var candidate in upstream.GetUpstream(current))
            {
                if (cellOwnerRiverId[candidate] != 0 || !riverTopology.Contains(candidate) || lakeIds[candidate] > 0)
                    continue;
                if (accumulation[candidate] < minSourceAccumulation)
                    continue;

                var primary = preferDepth ? upstreamDepths[candidate] : accumulation[candidate];
                var secondary = preferDepth ? accumulation[candidate] : upstreamDepths[candidate];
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

            // If an open lake discharges more water into this cell than any land tributary,
            // the lake is the true primary source of this mainstem; smaller land streams remain tributaries.
            if (flowDirections is not null && gridTopology is not null)
            {
                var incomingLakeFlow = ComputeIncomingLakeFlow(current, flowDirections, accumulation, lakeIds, width, gridTopology);
                if (incomingLakeFlow > accumulation[next])
                    break;
            }

            current = next;
        }

        return path;
    }

    private static double ComputeIncomingLakeFlow(
        int cellIndex,
        int[] flowDirections,
        double[] accumulation,
        int[] lakeIds,
        int width,
        IGridTopology gridTopology)
    {
        var point = new GridPoint(cellIndex % width, cellIndex / width);
        var total = 0.0;
        foreach (var neighbor in gridTopology.GetNeighbors8(point))
        {
            var neighborIndex = neighbor.Y * width + neighbor.X;
            if (lakeIds[neighborIndex] <= 0)
                continue;

            var downstream = DownstreamIndex(neighborIndex, flowDirections[neighborIndex], gridTopology);
            if (downstream == cellIndex)
                total += accumulation[neighborIndex];
        }

        return total;
    }

    internal static bool CanAddRiverForComponent(
        int componentId,
        Dictionary<int, LandComponent> componentById,
        Dictionary<int, int> componentCounts,
        HydrologyGenerationOptions options,
        double planetAreaScale = 1.0)
    {
        if (componentId <= 0 || !componentById.TryGetValue(componentId, out var component))
            return true;

        // Scale landmass river quota by physical area (km^2 normalized to Earth scale) instead of pixel count
        // so islands and continents receive consistent river counts across resolutions.
        var normalizedAreaKm2 = component.AreaKm2 > 0.0
            ? component.AreaKm2 / Math.Max(0.05, planetAreaScale)
            : component.CellCount * 1000.0;

        var cap = normalizedAreaKm2 switch
        {
            < 160_000.0 => 1,
            < 750_000.0 => 6,
            < 2_400_000.0 => 14,
            < 9_000_000.0 => 32,
            _ => Math.Clamp(18 + (int)(normalizedAreaKm2 / 1_400_000.0), 48, 120)
        };
        var densityCapFactor = Math.Clamp(Math.Sqrt(Math.Max(0.25, options.RiverDensity)), 0.5, 2.2);
        cap = Math.Max(1, (int)Math.Round(cap * densityCapFactor * (1.0 + Math.Max(0.0, options.MajorRiverTributaryMultiplier) * 0.35)));

        return componentCounts.GetValueOrDefault(componentId) < cap;
    }

    private static double ComputeCellPathLengthKm(IReadOnlyList<GridPoint> cells, TerrainSpatialMetrics metrics)
    {
        if (cells.Count < 2)
            return 0.0;

        var totalKm = 0.0;
        for (var i = 1; i < cells.Count; i++)
            totalKm += metrics.DistanceKm(cells[i - 1], cells[i]);
        return totalKm;
    }

    internal static bool IsClosedLakeTarget(TargetRef target, HashSet<int> outletLakeIds) =>
        target.Kind is DrainageTargetKind.Lake or DrainageTargetKind.InlandSea &&
        (!target.TargetId.HasValue || !outletLakeIds.Contains(target.TargetId.Value));

    private static double ComputeLowerCourseSlopeMPerKm(
        double[] hydroSurface,
        int width,
        IReadOnlyList<GridPoint> cells,
        GridPoint terminal,
        DrainageTargetKind targetKind,
        TerrainSpatialMetrics metrics,
        double planetLengthScale)
    {
        if (cells.Count < 2)
            return 0.0;

        var targetWindowKm = 220.0 * planetLengthScale;
        var endPos = cells.Count - 1;
        var accumKm = 0.0;
        var startPos = endPos;

        for (var i = endPos; i >= 1; i--)
        {
            accumKm += metrics.DistanceKm(cells[i - 1], cells[i]);
            startPos = i - 1;
            if (accumKm >= targetWindowKm)
                break;
        }

        if (accumKm <= 1e-3)
            return 0.0;

        var zStart = hydroSurface[cells[startPos].Y * width + cells[startPos].X];
        var zEnd = targetKind == DrainageTargetKind.Ocean
            ? 0.0
            : hydroSurface[terminal.Y * width + terminal.X];
        return Math.Max(0.0, zStart - zEnd) / accumKm;
    }

    internal static RiverKind ClassifyRiver(
        ElevationMap elevation,
        IReadOnlyList<GridPoint> cells,
        bool segmentEndsInWater,
        DrainageTargetKind targetKind,
        bool targetIsClosedLake,
        double discharge,
        double meanSlope,
        double meanSlopeMPerKm,
        double lowerCourseSlopeMPerKm,
        double? physicalDischargeM3PerSec,
        TerrainSpatialMetrics? metrics,
        double planetAreaScale,
        CrustFieldMap? crustFields,
        RiftProvinceMap? riftProvinces,
        SedimentaryBasinMap? sedimentaryBasins)
    {
        if (targetKind == DrainageTargetKind.EndorheicDryBasin || targetIsClosedLake)
            return RiverKind.Endorheic;

        var landCount = segmentEndsInWater && cells.Count >= 2 ? cells.Count - 1 : cells.Count;
        if (landCount <= 0)
            return RiverKind.Plain;

        var mountainWeightSum = 0.0;
        var deltaCellCount = 0;
        var riftScoreSum = 0.0;
        var strongRiftCells = 0;
        var hasTectonicContext = crustFields is not null || riftProvinces is not null || sedimentaryBasins is not null;

        for (var i = 0; i < landCount; i++)
        {
            var p = cells[i];
            var tc = elevation.GetTerrainClass(p);
            if (tc == TerrainClassKind.Mountain)
                mountainWeightSum += 1.0;
            else if (tc == TerrainClassKind.Highland)
                mountainWeightSum += 0.72;
            else if (tc == TerrainClassKind.DeltaCandidate)
                deltaCellCount++;

            if (!hasTectonicContext)
                continue;

            var province = crustFields?.GetProvinceKind(p) ?? TectonicProvinceKind.OceanicAbyssal;
            var sedKind = sedimentaryBasins?.GetBasinKind(p) ?? SedimentaryBasinKind.None;
            var isRiftProvinceOrBasin = province is TectonicProvinceKind.ContinentalRift or TectonicProvinceKind.Aulacogen ||
                                        sedKind is SedimentaryBasinKind.RiftGraben or SedimentaryBasinKind.Aulacogen;
            var isBackArcOnly = !isRiftProvinceOrBasin &&
                                (province == TectonicProvinceKind.BackArcBasin || sedKind == SedimentaryBasinKind.BackArc);

            if (isBackArcOnly)
                continue;

            var graben = riftProvinces?.GetGrabenMask(p.X, p.Y) ?? 0.0;
            var riftAxis = riftProvinces?.GetRiftAxis(p.X, p.Y) ?? 0.0;
            var riftInfluence = riftProvinces?.GetRiftInfluence(p.X, p.Y) ?? 0.0;

            if (isRiftProvinceOrBasin || graben >= 0.24 || riftAxis >= 0.28)
            {
                riftScoreSum += 1.0;
                strongRiftCells++;
            }
            else if (riftInfluence >= 0.42)
            {
                riftScoreSum += 0.65;
            }
        }

        var mountainFraction = mountainWeightSum / landCount;
        var deltaFraction = deltaCellCount / (double)landCount;
        var gaugeCell = cells[landCount - 1];
        var gaugeIsDelta = elevation.GetTerrainClass(gaugeCell) == TerrainClassKind.DeltaCandidate;

        // Genuine coastal/deltaic distributary plain rivers (mostly flat deltaic terrain with substantial flow).
        if (gaugeIsDelta && deltaFraction >= 0.30 && mountainFraction < 0.20)
        {
            var hasFlow = physicalDischargeM3PerSec.HasValue
                ? physicalDischargeM3PerSec.Value >= 1800.0 * planetAreaScale && lowerCourseSlopeMPerKm < 0.85
                : discharge > 120.0;
            if (hasFlow)
                return RiverKind.Deltaic;
        }

        // Tectonic rift / aulacogen axial rivers (Rhine, Jordan, Rio Grande, Zambezi, Benue, Volga/Dnieper corridors).
        if (hasTectonicContext)
        {
            var riftFraction = riftScoreSum / landCount;
            var isUltraSteepAlpine = metrics is not null
                ? mountainFraction >= 0.78 && meanSlopeMPerKm > 7.5
                : mountainFraction >= 0.78 && meanSlope > 24.0;
            if (!isUltraSteepAlpine &&
                ((riftFraction >= 0.22 && strongRiftCells >= 2) ||
                 (riftFraction >= 0.42 && strongRiftCells >= 1 && landCount >= 2)))
            {
                return RiverKind.Rift;
            }
        }

        // Physical-slope (m/km) + mountain/highland terrain classification.
        if (metrics is not null)
        {
            if (mountainFraction >= 0.46 ||
                (meanSlopeMPerKm >= 3.2 && mountainFraction >= 0.22) ||
                meanSlopeMPerKm >= 5.5)
            {
                return RiverKind.Mountain;
            }
        }
        else if (mountainFraction > 0.45 || meanSlope > 16.0)
        {
            return RiverKind.Mountain;
        }

        if (!hasTectonicContext)
        {
            var riftish = 0.0;
            for (var i = 0; i < landCount; i++)
                riftish += elevation.GetBasinInfluence(cells[i]) * 0.45 + elevation.GetFoothillInfluence(cells[i]) * 0.20;
            riftish /= landCount;
            if (riftish > 0.46 && discharge > 65.0)
                return RiverKind.Rift;
        }

        return RiverKind.Plain;
    }

    internal static RiverMouthKind ClassifyMouth(
        ElevationMap elevation,
        GridPoint gaugeCell,
        GridPoint terminal,
        DrainageTargetKind targetKind,
        double discharge,
        double meanSlope,
        double lowerCourseSlopeMPerKm,
        double? physicalDischargeM3PerSec,
        double mouthSedimentLoad,
        double mouthAlluvialDeposition,
        HydrologyGenerationOptions options,
        HydrologyFastGrid? fastGrid,
        CrustFieldMap? crustFields,
        SedimentaryBasinMap? sedimentaryBasins,
        ClimateRunoffEstimate? climate)
    {
        var gx = Math.Clamp(gaugeCell.X, 0, elevation.Width - 1);
        var gy = Math.Clamp(gaugeCell.Y, 0, elevation.Height - 1);
        var tx = Math.Clamp(terminal.X, 0, elevation.Width - 1);
        var ty = Math.Clamp(terminal.Y, 0, elevation.Height - 1);

        if (fastGrid is null || !physicalDischargeM3PerSec.HasValue)
        {
            if (targetKind is DrainageTargetKind.Lake or DrainageTargetKind.InlandSea or DrainageTargetKind.EndorheicDryBasin)
                return discharge > 90 && meanSlope < 8.0 ? RiverMouthKind.InlandDelta : RiverMouthKind.SimpleMouth;

            var legacyTerrain = elevation.GetTerrainClass(gx, gy);
            var legacyScore = (legacyTerrain == TerrainClassKind.DeltaCandidate ? 0.45 : 0.0)
                              + Math.Clamp(discharge / 320.0, 0, 0.55)
                              + (meanSlope < 4.5 ? 0.22 : 0.0)
                              + options.DeltaFrequency * 0.12;
            if (legacyScore >= 0.82)
                return legacyTerrain == TerrainClassKind.DeltaCandidate && meanSlope < 2.8 ? RiverMouthKind.MarshDelta : RiverMouthKind.Delta;
            return meanSlope > 8.0 ? RiverMouthKind.Estuary : RiverMouthKind.SimpleMouth;
        }

        var areaScale = Math.Max(0.05, fastGrid.PlanetAreaScale);
        var qPhys = Math.Max(0.0, physicalDischargeM3PerSec.Value);
        var qNorm = Math.Clamp(Math.Log10(1.0 + qPhys / (1200.0 * areaScale)) / 1.75, 0.0, 1.0);
        var sedNorm = Math.Clamp(Math.Log10(1.0 + Math.Max(0.0, mouthSedimentLoad) / (280.0 * areaScale)) / 2.15, 0.0, 1.0);
        var sedPerQ = Math.Max(0.0, mouthSedimentLoad) / Math.Max(100.0 * areaScale, qPhys);

        // Inland targets: high-sediment low-gradient inflows into lakes, inland seas, and dry basins form inland deltas.
        if (targetKind is DrainageTargetKind.Lake or DrainageTargetKind.InlandSea or DrainageTargetKind.EndorheicDryBasin)
        {
            if (targetKind == DrainageTargetKind.EndorheicDryBasin)
            {
                return (sedNorm >= 0.20 || qNorm >= 0.24 || mouthAlluvialDeposition >= 0.35) && lowerCourseSlopeMPerKm < 3.2
                    ? RiverMouthKind.InlandDelta
                    : RiverMouthKind.SimpleMouth;
            }

            return (sedNorm >= 0.28 || (qNorm >= 0.34 && sedNorm >= 0.16) || mouthAlluvialDeposition >= 0.42) && lowerCourseSlopeMPerKm < 2.2
                ? RiverMouthKind.InlandDelta
                : RiverMouthKind.SimpleMouth;
        }

        // Oceanic targets: use lower-course physical slope (m/km over last ~220 km), physical sediment delivery,
        // sediment-to-discharge ratio, coastal landform on the land gauge cell, offshore shelf bathymetry,
        // and passive vs. active tectonic margin.
        var gaugeTerrain = elevation.GetTerrainClass(gx, gy);
        var offshoreBed = elevation.GetBedElevation(tx, ty);
        var absLatDeg = Math.Abs(fastGrid.Metrics.Rows[gy].LatitudeRad) * (180.0 / Math.PI);

        var termZone = crustFields?.GetCoastalZone(tx, ty) ?? CoastalZoneKind.None;
        var gaugeZone = crustFields?.GetCoastalZone(gx, gy) ?? CoastalZoneKind.None;
        var gaugeProvince = crustFields?.GetProvinceKind(gx, gy) ?? TectonicProvinceKind.OceanicAbyssal;
        var gaugeSedKind = sedimentaryBasins?.GetBasinKind(gx, gy) ?? SedimentaryBasinKind.None;

        var isActiveMargin = termZone == CoastalZoneKind.ActiveMargin ||
                             gaugeZone == CoastalZoneKind.ActiveMargin ||
                             gaugeProvince is TectonicProvinceKind.ActiveMargin or
                                 TectonicProvinceKind.ActiveSubductionOrogen or
                                 TectonicProvinceKind.ActiveCollisionalOrogen;

        var isPassiveShelf = !isActiveMargin &&
                             (termZone is CoastalZoneKind.PassiveMargin or CoastalZoneKind.Shelf or CoastalZoneKind.ShallowSea ||
                              gaugeZone is CoastalZoneKind.PassiveMargin or CoastalZoneKind.Shelf ||
                              gaugeProvince is TectonicProvinceKind.PassiveMarginShelf or
                                  TectonicProvinceKind.ForelandBasin or
                                  TectonicProvinceKind.Aulacogen ||
                              gaugeSedKind is SedimentaryBasinKind.PassiveMargin or
                                  SedimentaryBasinKind.Aulacogen or
                                  SedimentaryBasinKind.Foreland);

        var isHardShieldCoast = gaugeProvince is TectonicProvinceKind.CratonShield or
                                    TectonicProvinceKind.GreenstoneBelt or
                                    TectonicProvinceKind.LargeIgneousProvince or
                                    TectonicProvinceKind.AncientFoldBelt;

        var isHighLatFjordCoast = absLatDeg >= 52.0 && (isHardShieldCoast || lowerCourseSlopeMPerKm >= 1.25 || qPhys >= 1200.0 * areaScale);

        var slopeBonus = lowerCourseSlopeMPerKm < 0.72 ? 0.16
            : lowerCourseSlopeMPerKm < 1.15 ? 0.08
            : lowerCourseSlopeMPerKm < 1.50 ? -0.02
            : -0.24;

        var landformBonus = gaugeTerrain switch
        {
            TerrainClassKind.DeltaCandidate => 0.10,
            TerrainClassKind.AlluvialPlain or TerrainClassKind.CoastalPlain or TerrainClassKind.Beach or TerrainClassKind.SedimentaryBasin => 0.04,
            TerrainClassKind.Mountain or TerrainClassKind.Highland => -0.22,
            _ => 0.0
        };

        var marginBonus = (isPassiveShelf ? 0.08 : 0.0)
                          + (isActiveMargin ? -0.34 : 0.0)
                          + (isHardShieldCoast ? -0.14 : 0.0)
                          + (isHighLatFjordCoast ? -0.30 : 0.0)
                          + (offshoreBed >= -60.0 ? 0.05 : offshoreBed <= -140.0 ? -0.14 : 0.0);

        var sedimentRichnessBonus = sedPerQ >= 0.22 ? 0.08
            : sedPerQ < 0.09 ? -0.12
            : 0.0;

        var deltaFrequencyShift = (options.DeltaFrequency - 0.8) * 0.30;
        var deltaScore = sedNorm * 0.42
                         + qNorm * 0.28
                         + mouthAlluvialDeposition * 0.14
                         + slopeBonus
                         + landformBonus
                         + marginBonus
                         + sedimentRichnessBonus
                         + deltaFrequencyShift;

        if (options.DeltaFrequency > 0.0 &&
            deltaScore >= 0.62 &&
            lowerCourseSlopeMPerKm < 1.55 &&
            qPhys >= 1500.0 * areaScale &&
            sedNorm >= 0.22)
        {
            var coastalWetness = climate is not null ? climate.Moisture[gy * elevation.Width + gx] : 0.45;
            var isMarshDelta = lowerCourseSlopeMPerKm < 0.78 &&
                               absLatDeg < 46.0 &&
                               coastalWetness >= 0.44 &&
                               (mouthAlluvialDeposition >= 0.62 || (gaugeTerrain == TerrainClassKind.DeltaCandidate && qNorm >= 0.66));
            return isMarshDelta ? RiverMouthKind.MarshDelta : RiverMouthKind.Delta;
        }

        if ((isActiveMargin && lowerCourseSlopeMPerKm >= 0.85) ||
            isHighLatFjordCoast ||
            lowerCourseSlopeMPerKm >= 1.75 ||
            (isHardShieldCoast && lowerCourseSlopeMPerKm >= 1.20) ||
            (qPhys >= 4000.0 * areaScale && (sedPerQ < 0.14 || offshoreBed <= -95.0 || lowerCourseSlopeMPerKm >= 1.20)))
        {
            return RiverMouthKind.Estuary;
        }

        return RiverMouthKind.SimpleMouth;
    }

    internal static double ComputeMeanSlopeFromHydro(double[] hydroSurface, int width, IReadOnlyList<GridPoint> cells, GridPoint terminal, DrainageTargetKind targetKind)
    {
        if (cells.Count < 2)
            return 0;

        var source = hydroSurface[cells[0].Y * width + cells[0].X];
        var mouth = targetKind == DrainageTargetKind.Ocean
            ? 0.0
            : hydroSurface[terminal.Y * width + terminal.X];
        return Math.Max(0.0, source - mouth) / Math.Max(1, cells.Count - 1);
    }

    private static List<GridPoint> RemoveDuplicateCells(IReadOnlyList<GridPoint> cells)
    {
        var result = cells.ToList();
        for (var pass = 0; pass < 16; pass++)
        {
            if (!RiverPathGeometryValidator.TryFindDuplicateCellLoop(result, out var loop) || loop.LastIndex <= loop.FirstIndex)
                break;

            result.RemoveRange(loop.FirstIndex + 1, loop.LastIndex - loop.FirstIndex);
        }

        return result;
    }

    internal static bool EndsInWater(GridPoint point, MapMask mask, WaterBodyTopology topology, int[] lakeIds)
    {
        var index = point.Y * mask.Width + point.X;
        if (lakeIds[index] > 0)
            return true;
        return !mask.IsLand(point) && topology.GetKind(point) is (WaterBodyKind.Ocean or WaterBodyKind.OceanSea);
    }

    internal static TargetRef ResolveTarget(GridPoint terminal, MapMask mask, WaterBodyTopology topology, WaterSurfaceMap waterSurfaces, int[] lakeIds)
    {
        var x = Math.Clamp(terminal.X, 0, mask.Width - 1);
        var y = Math.Clamp(terminal.Y, 0, mask.Height - 1);
        var point = new GridPoint(x, y);
        var lakeId = lakeIds[y * mask.Width + x];
        if (lakeId > 0)
        {
            var body = waterSurfaces.GetBodySurface(new WaterBodyId(lakeId));
            return new TargetRef(body?.Kind == WaterBodyKind.InlandSea ? DrainageTargetKind.InlandSea : DrainageTargetKind.Lake, lakeId);
        }

        if (!mask.IsLand(point) && topology.IsOceanicWater(point))
            return new TargetRef(DrainageTargetKind.Ocean, topology.GetWaterBodyId(point)?.Value);

        return new TargetRef(DrainageTargetKind.EndorheicDryBasin, null);
    }

    internal static int FindMouthTargetIndex(
        int mouthIndex,
        int[] flowDirections,
        int[] lakeIds,
        MapMask mask,
        WaterBodyTopology topology,
        int width,
        int height,
        IGridTopology? gridTopology = null)
    {
        gridTopology ??= new CylindricalXTopology(width, height);
        var downstream = DownstreamIndex(mouthIndex, flowDirections[mouthIndex], gridTopology);
        if (downstream < 0)
            return mouthIndex;

        var downstreamPoint = new GridPoint(downstream % width, downstream / width);
        if (IsWaterTarget(downstreamPoint, mask, topology, lakeIds))
            return downstream;

        var current = downstream;
        var guard = 0;
        while (guard++ < flowDirections.Length)
        {
            var point = new GridPoint(current % width, current / width);
            if (IsWaterTarget(point, mask, topology, lakeIds))
                return current;

            downstream = DownstreamIndex(current, flowDirections[current], gridTopology);
            if (downstream < 0)
                return current;
            current = downstream;
        }

        return current;
    }
}
