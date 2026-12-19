using MapRegionizer.Core.Climate;
using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;
using static MapRegionizer.Core.Terrain.FlowAccumulationSolver;

namespace MapRegionizer.Core.Terrain;

internal sealed class HydrologyGenerator
{
    private readonly int _seed;

    public HydrologyGenerator(int seed)
    {
        _seed = seed;
    }

    public HydrologyMap Generate(
        MapMask mask,
        ElevationMap elevation,
        WaterBodyTopology waterBodyTopology,
        GeneratedLakeMap generatedLakes,
        WaterSurfaceMap waterSurfaces,
        HydrologyGenerationOptions options)
    {
        ArgumentNullException.ThrowIfNull(mask);
        return Generate(
            mask,
            elevation,
            waterBodyTopology,
            generatedLakes,
            waterSurfaces,
            MapSpatialContext.Create(mask.Width, mask.Height, MapSpatialOptions.LegacyDefault()),
            options,
            out _);
    }

    public HydrologyMap Generate(
        MapMask mask,
        ElevationMap elevation,
        WaterBodyTopology waterBodyTopology,
        GeneratedLakeMap generatedLakes,
        WaterSurfaceMap waterSurfaces,
        MapSpatialContext spatialContext,
        HydrologyGenerationOptions options,
        IHydrologyBoundaryContext? boundaryContext = null,
        int worldOriginX = 0,
        int worldOriginY = 0) =>
        Generate(
            mask,
            elevation,
            waterBodyTopology,
            generatedLakes,
            waterSurfaces,
            spatialContext,
            options,
            out _,
            boundaryContext,
            worldOriginX,
            worldOriginY);

    public HydrologyMap Generate(
        MapMask mask,
        ElevationMap elevation,
        WaterBodyTopology waterBodyTopology,
        GeneratedLakeMap generatedLakes,
        WaterSurfaceMap waterSurfaces,
        MapSpatialContext spatialContext,
        HydrologyGenerationOptions options,
        out ElevationMap? carvedElevation,
        IHydrologyBoundaryContext? boundaryContext = null,
        int worldOriginX = 0,
        int worldOriginY = 0,
        ClimateRunoffEstimate? climate = null,
        MaritimeZoneMap? maritimeZones = null,
        CrustFieldMap? crustFields = null,
        SedimentaryBasinMap? sedimentaryBasins = null,
        OrogenProvinceMap? orogenProvinces = null,
        RiftProvinceMap? riftProvinces = null,
        TectonicHistory? tectonicHistory = null)
    {
        ArgumentNullException.ThrowIfNull(spatialContext);
        var fastGrid = HydrologyFastGrid.Create(mask, waterBodyTopology, generatedLakes, spatialContext, spatialContext.GridTopology);
        var context = new HydrologyGenerationContext(
            mask,
            elevation,
            waterBodyTopology,
            generatedLakes,
            waterSurfaces,
            options,
            _seed,
            spatialContext.GridTopology,
            boundaryContext,
            worldOriginX,
            worldOriginY,
            climate,
            maritimeZones,
            spatialContext,
            crustFields,
            sedimentaryBasins,
            orogenProvinces,
            riftProvinces,
            tectonicHistory,
            fastGrid);

        var lakes = new LakeConnector(_seed);
        var erosion = new FluvialErosionSolver(_seed);
        var basins = new BasinDelineator();
        var rivers = new RiverNetworkExtractor(_seed, context.GridTopology);

        var initialHydroSurface = HydrologyMapAssembler.BuildHydroSurface(context.Mask, context.Elevation, context.Topology, context.GeneratedLakes);
        var lakeIds = HydrologyMapAssembler.BuildLakeIdRaster(context.Mask, context.Topology, context.GeneratedLakes);
        var landComponents = HydrologyMapAssembler.BuildLandComponents(context.Mask, context.GeneratedLakes, context.GridTopology, fastGrid);
        var lakeCells = LakeConnector.BuildLakeCells(context.Width, context.Height, lakeIds, context.WaterSurfaces);
        var outlets = lakes.BuildLakeOutlets(context.Mask, context.Elevation, context.Topology, context.WaterSurfaces, lakeCells, context.Options, context.GridTopology, climate);
        var lakeNext = LakeConnector.BuildLakeRouting(context.Width, context.Height, lakeCells, outlets, context.GridTopology);
        var localRunoff = FlowAccumulationSolver.BuildLocalRunoff(context.Mask, context.Elevation, context.Topology, context.GeneratedLakes, climate, fastGrid);
        var transmissionRetention = FlowAccumulationSolver.BuildTransmissionRetention(context.Mask, lakeIds, climate, fastGrid);

        // Identify genuine arid/dry-basin endorheic sinks (favoring arid intermontane, rift-graben,
        // and intracratonic sag basins) and validate physical water balance before fluvial erosion:
        // depressions whose captured watershed exceeds arid-playa evaporative capacity overflow to the ocean.
        var endorheicCandidates = erosion.FindEndorheicDrySinkCandidates(context, initialHydroSurface, lakeIds);
        var endorheicSinks = erosion.FilterEndorheicDrySinksByWaterBalance(
            context,
            initialHydroSurface,
            lakeIds,
            lakeNext,
            outlets,
            lakeCells,
            localRunoff,
            transmissionRetention,
            endorheicCandidates);

        // Coupled Priority-Flood + implicit Braun-Willett Stream Power fluvial erosion
        // guided by tectonic bedrock erodibility builds dendritic valleys and a guaranteed-acyclic flow graph.
        var erosionResult = erosion.Simulate(
            context,
            initialHydroSurface,
            lakeIds,
            lakeNext,
            outlets,
            lakeCells,
            localRunoff,
            transmissionRetention,
            endorheicSinks);

        var needsReSolve = lakes.ForceLakeOutlets(
            context.Mask,
            context.Elevation,
            context.Topology,
            context.WaterSurfaces,
            lakeCells,
            lakeIds,
            erosionResult.FlowDirections,
            erosionResult.Accumulation,
            outlets,
            context.Options,
            context.GridTopology);

        if (endorheicSinks.Count > 0)
        {
            var postErosionOverflows = erosion.FindOverflowingEndorheicSinks(
                context,
                erosionResult.FlowDirections,
                localRunoff,
                transmissionRetention,
                endorheicSinks,
                toleranceMultiplier: 1.25);
            if (postErosionOverflows.Count > 0)
            {
                foreach (var sink in postErosionOverflows)
                    endorheicSinks.Remove(sink);
                needsReSolve = true;
            }
        }

        if (needsReSolve)
        {
            lakeNext = LakeConnector.BuildLakeRouting(context.Width, context.Height, lakeCells, outlets, context.GridTopology);
            erosionResult = erosion.ReSolveFlowOnly(
                context,
                erosionResult.HydroSurface,
                lakeIds,
                lakeNext,
                outlets,
                lakeCells,
                localRunoff,
                transmissionRetention,
                erosionResult.JitterX,
                erosionResult.JitterY,
                endorheicSinks);
        }

        var hydroSurface = erosionResult.HydroSurface;
        var effectiveHydroSurface = erosionResult.EffectiveHydroSurface;
        var flowDir = erosionResult.FlowDirections;
        var acc = erosionResult.Accumulation;

        carvedElevation = options.AllowRiverCarving
            ? FluvialErosionSolver.BuildCarvedElevation(context.Elevation, context.Mask, hydroSurface, lakeIds, fastGrid.IsLand)
            : null;
        var effectiveElevation = carvedElevation ?? context.Elevation;
        var effectiveContext = carvedElevation is null ? context : context with { Elevation = effectiveElevation };

        // Boundary contributions are injected once after the local flow graph
        // has stabilized, then propagated along the final downstream paths.
        var incomingBoundaryRunoff = ApplyIncomingBoundaryFlow(effectiveContext, flowDir, acc, transmissionRetention);
        var basinState = basins.Build(effectiveContext, flowDir, acc, lakeIds);
        var endorheicPolicies = BasinDelineator.BuildEndorheicRiverPolicies(basinState.Basins, effectiveContext.Elevation);
        var validEndorheicBasins = BasinDelineator.BuildValidEndorheicBasinSet(basinState.Basins, endorheicPolicies, options.MaxEndorheicBasins);
        var allowedRiverBasins = BasinDelineator.BuildAllowedRiverBasinSet(basinState.Basins, validEndorheicBasins);

        var w = effectiveContext.Width;
        var h = effectiveContext.Height;
        var upCache = BuildUpstreamAdjacency(flowDir, w, h, fastGrid);
        var physicalDischarge = ComputePhysicalDischargeM3PerSec(effectiveContext, flowDir, localRunoff, transmissionRetention, incomingBoundaryRunoff);

        // Resolution-invariant physical discharge thresholding (m^3/s) with hysteresis headwater tracing & km-scale twig pruning.
        var riverCells = rivers.SelectRiverCells(
            effectiveContext,
            hydroSurface,
            physicalDischarge,
            flowDir,
            basinState.BasinIds,
            allowedRiverBasins,
            lakeIds,
            landComponents,
            upCache);

        var riverTopology = rivers.BuildTopology(flowDir, riverCells, lakeIds, w, h);
        RiverTopologyPlanarityResolver.ResolveCrossingEdges(riverTopology, effectiveContext.Mask, effectiveContext.Elevation, effectiveHydroSurface, acc, basinState.BasinIds, lakeIds);

        // Compute exact O(N) spherical catchment area, cell count, and area-weighted physical discharge
        // over the planarity-resolved drainage graph (including land and upstream open-lake surfaces).
        var catchmentRasters = HydrologySpatialMetrics.ComputeCatchmentRasters(
            effectiveContext,
            flowDir,
            riverTopology,
            localRunoff,
            transmissionRetention,
            lakeIds,
            incomingBoundaryRunoff);

        // Single O(N) upstream-to-downstream source-to-sink alluvial sediment & heavy-mineral placer pass.
        var alluvialTransport = AlluvialTransportAnalyzer.Analyze(
            effectiveContext,
            initialHydroSurface,
            hydroSurface,
            localRunoff,
            transmissionRetention,
            basinState.BasinIds,
            lakeIds,
            catchmentRasters);

        var mouths = new List<RiverMouth>();
        var riverSegments = rivers.Extract(effectiveContext, riverTopology, effectiveHydroSurface, flowDir, acc, basinState.BasinIds, lakeIds, landComponents, validEndorheicBasins, mouths, outlets, catchmentRasters, alluvialTransport);
        riverSegments = rivers.FinalizeVisibleRivers(riverSegments, w, h, options.MaxEndorheicBasins, effectiveContext.GridTopology, effectiveHydroSurface, effectiveContext.SpatialContext, catchmentRasters, effectiveContext.Mask, lakeIds);

        // Simulate physically grounded continuous river centerlines (valley snapping + Howard-Knutson meanders)
        // in parent-before-child order so tributaries attach cleanly to simulated parent curves.
        riverSegments = rivers.SimulateMeanders(
            effectiveContext,
            riverSegments,
            hydroSurface,
            acc,
            lakeIds,
            erosionResult.JitterX,
            erosionResult.JitterY);

        riverSegments = rivers.ResolveVisibleCrossings(riverSegments, w, effectiveContext.GridTopology);
        riverSegments = rivers.FinalizeVisibleRivers(riverSegments, w, h, options.MaxEndorheicBasins, effectiveContext.GridTopology, effectiveHydroSurface, effectiveContext.SpatialContext, catchmentRasters, effectiveContext.Mask, lakeIds);
        riverSegments = ApplyExternalTargets(effectiveContext, riverSegments);

        mouths.Clear();
        mouths.AddRange(riverSegments
            .Where(river => !river.ParentRiverId.HasValue && !IsExternalTerminal(effectiveContext, river.DrainageTerminal))
            .Select(r => new RiverMouth(
                r.Id,
                r.Mouth,
                r.TargetKind,
                r.TargetId,
                r.MouthKind ?? RiverMouthKind.SimpleMouth,
                r.Discharge,
                r.TargetMaritimeZoneId)));

        var finalRiverCells = HydrologyMapAssembler.BuildRiverCellRaster(w, h, riverSegments, effectiveContext.GridTopology);
        return HydrologyMapAssembler.Create(effectiveContext, hydroSurface, flowDir, acc, basinState.BasinIds, finalRiverCells, riverSegments, mouths, outlets, basinState.Basins, alluvialTransport);
    }

    private static double[]? ApplyIncomingBoundaryFlow(
        HydrologyGenerationContext context,
        int[] flowDirections,
        double[] accumulation,
        double[] transmissionRetention)
    {
        if (context.Boundary is null || context.Boundary is IsolatedHydrologyBoundaryContext)
            return null;

        var fastGrid = context.GetFastGrid();
        var leftX = fastGrid.LeftX;
        var rightX = fastGrid.RightX;
        double[]? boundaryInjections = null;

        for (var y = 0; y < context.Height; y++)
        {
            for (var x = 0; x < context.Width; x++)
            {
                if (!GridTopologyMath.IsOpenBoundary(context.GridTopology, new GridPoint(x, y)))
                    continue;
                var worldX = context.WorldOriginX + x;
                var worldY = context.WorldOriginY + y;
                var incoming = context.Boundary.GetIncomingFlow(worldX, worldY);
                var contribution = incoming;
                if (!double.IsFinite(contribution) || contribution <= 0)
                    continue;

                var start = y * context.Width + x;
                boundaryInjections ??= new double[flowDirections.Length];
                boundaryInjections[start] += contribution;

                var current = start;
                var remaining = contribution;
                var visited = new HashSet<int>();
                while (remaining > 0 && visited.Add(current))
                {
                    accumulation[current] += remaining;
                    var next = HydrologyGridMath.DownstreamIndexFast(current, flowDirections[current], context.Width, context.Height, leftX, rightX);
                    if (next < 0 || next == current)
                        break;
                    remaining *= Math.Min(0.995, transmissionRetention[current]);
                    current = next;
                }
            }
        }

        return boundaryInjections;
    }

    private static bool IsExternalTerminal(HydrologyGenerationContext context, GridPoint terminal)
    {
        if (context.Boundary is null || context.Boundary is IsolatedHydrologyBoundaryContext)
            return false;

        if (!GridTopologyMath.IsOpenBoundary(context.GridTopology, terminal))
            return false;

        var worldX = context.WorldOriginX + terminal.X;
        var worldY = context.WorldOriginY + terminal.Y;
        var target = context.Boundary.GetExternalDownstreamTarget(worldX, worldY);
        if (target is not null || context.Boundary.GetExternalWaterInfluence(worldX, worldY))
            return true;

        var externalElevation = context.Boundary.GetExternalElevation(worldX, worldY);
        var localElevation = context.Elevation.GetElevation(terminal.X, terminal.Y);
        return context.Boundary.TreatUnspecifiedBoundaryAsExternal &&
               double.IsFinite(externalElevation) && localElevation > externalElevation;
    }

    private static List<RiverSegment> ApplyExternalTargets(
        HydrologyGenerationContext context,
        List<RiverSegment> rivers)
    {
        if (context.Boundary is null || context.Boundary is IsolatedHydrologyBoundaryContext)
            return rivers;

        return rivers.Select(river =>
        {
            var terminal = river.DrainageTerminal;
            if (!GridTopologyMath.IsOpenBoundary(context.GridTopology, terminal))
                return river;

            var target = context.Boundary.GetExternalDownstreamTarget(
                context.WorldOriginX + terminal.X,
                context.WorldOriginY + terminal.Y);
            if (target is null)
                return river;

            var maritimeZoneId = RiverSegmentExtractor.ResolveTargetMaritimeZoneId(
                target.Kind,
                terminal,
                context.MaritimeZones,
                context.GridTopology);
            return river with
            {
                TargetKind = target.Kind,
                TargetId = target.TargetId,
                TargetMaritimeZoneId = maritimeZoneId
            };
        }).ToList();
    }
}
