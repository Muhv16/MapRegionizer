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
        int worldOriginY = 0)
    {
        ArgumentNullException.ThrowIfNull(spatialContext);
        var context = new HydrologyGenerationContext(mask, elevation, waterBodyTopology, generatedLakes, waterSurfaces, options, _seed, spatialContext.GridTopology, boundaryContext, worldOriginX, worldOriginY);
        var lakes = new LakeConnector(_seed);
        var erosion = new FluvialErosionSolver(_seed);
        var basins = new BasinDelineator();
        var rivers = new RiverNetworkExtractor(_seed, context.GridTopology);

        var initialHydroSurface = HydrologyMapAssembler.BuildHydroSurface(context.Mask, context.Elevation, context.Topology, context.GeneratedLakes);
        var lakeIds = HydrologyMapAssembler.BuildLakeIdRaster(context.Mask, context.Topology, context.GeneratedLakes);
        var landComponents = HydrologyMapAssembler.BuildLandComponents(context.Mask, context.GeneratedLakes, context.GridTopology);
        var lakeCells = LakeConnector.BuildLakeCells(context.Width, context.Height, lakeIds, context.WaterSurfaces);
        var outlets = lakes.BuildLakeOutlets(context.Mask, context.Elevation, context.Topology, context.WaterSurfaces, lakeCells, context.Options, context.GridTopology);
        var lakeNext = LakeConnector.BuildLakeRouting(context.Width, context.Height, lakeCells, outlets, context.GridTopology);
        var localRunoff = FlowAccumulationSolver.BuildLocalRunoff(context.Mask, context.Elevation, context.Topology, context.GeneratedLakes);

        // Identify genuine dry-basin endorheic sinks before Priority-Flood;
        // all other depressions are breached cleanly in O(N log N) by Priority-Flood.
        var endorheicSinks = erosion.FindEndorheicDrySinks(context, initialHydroSurface, lakeIds);

        // Coupled Priority-Flood + implicit Braun-Willett Stream Power fluvial erosion
        // builds dendritic valleys and a guaranteed-acyclic flow graph.
        var erosionResult = erosion.Simulate(
            context,
            initialHydroSurface,
            lakeIds,
            lakeNext,
            outlets,
            lakeCells,
            localRunoff,
            endorheicSinks);

        if (lakes.ForceLakeOutlets(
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
                context.GridTopology))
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
                erosionResult.JitterX,
                erosionResult.JitterY,
                endorheicSinks);
        }

        var hydroSurface = erosionResult.HydroSurface;
        var flowDir = erosionResult.FlowDirections;
        var acc = erosionResult.Accumulation;

        carvedElevation = options.AllowRiverCarving
            ? FluvialErosionSolver.BuildCarvedElevation(context.Elevation, context.Mask, hydroSurface, lakeIds)
            : null;
        var effectiveElevation = carvedElevation ?? context.Elevation;
        var effectiveContext = carvedElevation is null ? context : context with { Elevation = effectiveElevation };

        // Boundary contributions are injected once after the local flow graph
        // has stabilized, then propagated along the final downstream paths.
        ApplyIncomingBoundaryFlow(effectiveContext, flowDir, acc);
        var basinState = basins.Build(effectiveContext, flowDir, acc, lakeIds);
        var endorheicPolicies = BasinDelineator.BuildEndorheicRiverPolicies(basinState.Basins, effectiveContext.Elevation);
        var validEndorheicBasins = BasinDelineator.BuildValidEndorheicBasinSet(basinState.Basins, endorheicPolicies, options.MaxEndorheicBasins);
        var allowedRiverBasins = BasinDelineator.BuildAllowedRiverBasinSet(basinState.Basins, validEndorheicBasins);

        var w = effectiveContext.Width;
        var h = effectiveContext.Height;
        var upCache = BuildUpstreamLists(flowDir, w, h, effectiveContext.GridTopology);
        var upDepthCache = BuildLongestUpstreamDepths(flowDir, upCache, lakeIds, effectiveContext.Mask, effectiveContext.Topology, w, h, effectiveContext.GridTopology);

        var riverCells = rivers.SelectRiverCells(effectiveContext, acc, flowDir, basinState.BasinIds, allowedRiverBasins, lakeIds, landComponents, upCache);
        rivers.EnsureInlandSeaInflowRiverCells(effectiveContext, flowDir, acc, basinState.BasinIds, allowedRiverBasins, lakeIds, riverCells, upCache, upDepthCache);
        var forcedLongPaths = rivers.BuildForcedLongRiverPaths(effectiveContext, flowDir, acc, basinState.BasinIds, basinState.Basins, allowedRiverBasins, lakeIds, riverCells, upCache, upDepthCache);
        rivers.MarkForcedLongRiverCells(forcedLongPaths, riverCells, lakeIds);
        rivers.AddMajorRiverTributaryCells(effectiveContext, flowDir, acc, basinState.BasinIds, allowedRiverBasins, lakeIds, riverCells, forcedLongPaths, upCache, upDepthCache);

        var riverTopology = rivers.BuildTopology(flowDir, riverCells, lakeIds, w, h);
        RiverTopologyPlanarityResolver.ResolveCrossingEdges(riverTopology, effectiveContext.Mask, effectiveContext.Elevation, hydroSurface, acc, basinState.BasinIds, lakeIds);

        var mouths = new List<RiverMouth>();
        var riverSegments = rivers.Extract(effectiveContext, riverTopology, hydroSurface, flowDir, acc, basinState.BasinIds, lakeIds, landComponents, validEndorheicBasins, mouths, forcedLongPaths, outlets);
        riverSegments = rivers.FinalizeVisibleRivers(riverSegments, w, h, options.MaxEndorheicBasins, effectiveContext.GridTopology);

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
        riverSegments = rivers.FinalizeVisibleRivers(riverSegments, w, h, options.MaxEndorheicBasins, effectiveContext.GridTopology);
        riverSegments = ApplyExternalTargets(effectiveContext, riverSegments);

        mouths.Clear();
        mouths.AddRange(riverSegments
            .Where(river => !IsExternalTerminal(effectiveContext, river.DrainageTerminal))
            .Select(r => new RiverMouth(r.Id, r.Mouth, r.TargetKind, r.TargetId, r.MouthKind ?? RiverMouthKind.SimpleMouth, r.Discharge)));

        var finalRiverCells = HydrologyMapAssembler.BuildRiverCellRaster(w, h, riverSegments, effectiveContext.GridTopology);
        return HydrologyMapAssembler.Create(effectiveContext, hydroSurface, flowDir, acc, basinState.BasinIds, finalRiverCells, riverSegments, mouths, outlets, basinState.Basins);
    }

    private static void ApplyIncomingBoundaryFlow(HydrologyGenerationContext context, int[] flowDirections, double[] accumulation)
    {
        if (context.Boundary is null || context.Boundary is IsolatedHydrologyBoundaryContext)
            return;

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

                var current = y * context.Width + x;
                var remaining = contribution;
                var visited = new HashSet<int>();
                while (remaining > 0 && visited.Add(current))
                {
                    accumulation[current] += remaining;
                    var next = HydrologyGridMath.DownstreamIndex(current, flowDirections[current], context.GridTopology);
                    if (next < 0 || next == current)
                        break;
                    current = next;
                    remaining *= 0.995;
                }
            }
        }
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
            return target is null
                ? river
                : river with { TargetKind = target.Kind, TargetId = target.TargetId };
        }).ToList();
    }
}
