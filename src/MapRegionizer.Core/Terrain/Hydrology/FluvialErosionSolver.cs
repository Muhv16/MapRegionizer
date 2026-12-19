using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;
using static MapRegionizer.Core.Terrain.HydrologyGridMath;

namespace MapRegionizer.Core.Terrain;

/// <summary>
/// Simulates coupled fluvial valley incision (implicit Braun-Willett Stream Power Law)
/// and valley-widening hillslope diffusion over iterative Priority-Flood drainage passes,
/// guided by physical tectonic bedrock erodibility (shields, LIP traps, orogens, sedimentary basins,
/// active rifts, and aulacogens) in resolution-independent kilometer units.
/// </summary>
internal sealed class FluvialErosionSolver
{
    private const int ErosionIterations = 10;
    private const int ProjectionIteration = 7;
    private const double AreaExponentM = 0.45;
    private const double BaseErosionDt = 0.085;
    private const double HillslopeDiffusivity = 0.18;
    private const double MaxValleyCarveMeters = 520.0;
    private const double MinCarvedLandMeters = 1.0;
    private const double ReferenceCellAreaKm2 = 1000.0;
    private const double ReferenceStepKm = 31.6227766;

    private readonly int _seed;
    private readonly PriorityFloodFlowSolver _priorityFlood;

    public FluvialErosionSolver(int seed)
    {
        _seed = seed;
        _priorityFlood = new PriorityFloodFlowSolver(seed);
    }

    internal FluvialErosionResult Simulate(
        HydrologyGenerationContext context,
        double[] initialHydroSurface,
        int[] lakeIds,
        int[] lakeNext,
        IReadOnlyList<LakeOutlet> outlets,
        Dictionary<int, List<GridPoint>> lakeCells,
        double[] localRunoff,
        double[] transmissionRetention,
        IReadOnlySet<int> endorheicSinks)
    {
        var fastGrid = context.GetFastGrid();
        var width = context.Width;
        var height = context.Height;
        var length = width * height;
        var gridTopology = context.GridTopology;
        var leftX = fastGrid.LeftX;
        var rightX = fastGrid.RightX;
        var isLand = fastGrid.IsLand;
        var metrics = fastGrid.Metrics;
        var rows = metrics.Rows;
        var refCellAreaKm2 = ReferenceCellAreaKm2 * fastGrid.PlanetAreaScale;
        var refStepKm = ReferenceStepKm * fastGrid.PlanetLengthScale;

        BuildJitteredCenters(width, height, context.WorldOriginX, context.WorldOriginY, out var jitterX, out var jitterY);
        var erodibility = BuildErodibilityField(context, fastGrid, lakeIds);
        var minFloor = BuildLandElevationFloor(context, fastGrid, initialHydroSurface, lakeIds);
        var maxCarve = BuildMaxCarveBudget(context, fastGrid, initialHydroSurface, minFloor, lakeIds);
        var zWork = BuildInitialErosionSurface(context, fastGrid, initialHydroSurface, minFloor, lakeIds);

        var zTemp = new double[length];
        var accumulation = new double[length];
        PriorityFloodResult flood = null!;

        // Scale hillslope diffusion sub-steps mildly with physical grid resolution so valley width stays consistent.
        var diffusionSubSteps = metrics.MeanCellKm < 22.0 * fastGrid.PlanetLengthScale ? 2 : 1;
        var effectiveDiffusivity = Math.Clamp(
            HillslopeDiffusivity * Math.Pow(ReferenceStepKm * fastGrid.PlanetLengthScale / Math.Max(10.0, metrics.MeanCellKm), 0.72) / diffusionSubSteps,
            0.09,
            0.34);

        for (var iter = 0; iter < ErosionIterations; iter++)
        {
            // Before the final polishing iterations, clamp zWork back below initialHydroSurface
            // so the resulting surface contains only true carved valleys (no residual upward strata bumps).
            if (iter == ProjectionIteration)
            {
                for (var i = 0; i < length; i++)
                {
                    if (lakeIds[i] <= 0 && zWork[i] > initialHydroSurface[i])
                        zWork[i] = initialHydroSurface[i];
                }
            }

            flood = _priorityFlood.Solve(
                context.Mask,
                context.Elevation,
                context.Topology,
                context.GeneratedLakes,
                zWork,
                lakeIds,
                lakeNext,
                outlets,
                lakeCells,
                context.Options,
                gridTopology,
                jitterX,
                jitterY,
                context.Boundary,
                context.WorldOriginX,
                context.WorldOriginY,
                endorheicSinks,
                fastGrid);

            AccumulateFromPopOrder(flood.FlowDirections, flood.PopOrder, flood.PopCount, localRunoff, transmissionRetention, accumulation, width, height, leftX, rightX);

            // Implicit Braun-Willett Stream Power incision along downstream-before-upstream popOrder
            // normalized to physical drainage area (km^2) and physical step length (km).
            for (var p = 0; p < flood.PopCount; p++)
            {
                var u = flood.PopOrder[p];
                if (lakeIds[u] > 0 || maxCarve[u] <= 0.0)
                    continue;

                var dir = flood.FlowDirections[u];
                if (dir < 0)
                    continue;

                var v = DownstreamIndexFast(u, dir, width, height, leftX, rightX);
                if (v < 0)
                    continue;

                var zu = zWork[u];
                var zv = zWork[v];
                if (zu <= zv)
                    continue;

                var uy = u / width;
                var vy = v / width;
                var dy = DirDy[dir];
                var jdx = DirDx[dir] + (jitterX[v] - jitterX[u]);
                var jdy = dy + (jitterY[v] - jitterY[u]);
                var stepXKm = dy == 0 ? rows[uy].StepXKm : 0.5 * (rows[uy].StepXKm + rows[vy].StepXKm);
                var stepYKm = dy == 0 ? rows[uy].StepYKm : 0.5 * (rows[uy].StepYKm + rows[vy].StepYKm);
                var distKm = Math.Max(1.0, Math.Sqrt((jdx * stepXKm) * (jdx * stepXKm) + (jdy * stepYKm) * (jdy * stepYKm)));
                var distNorm = Math.Max(0.18, distKm / refStepKm);

                var physAcc = Math.Max(0.25, accumulation[u] * (rows[uy].AreaKm2 / refCellAreaKm2));
                var areaTerm = Math.Pow(physAcc, AreaExponentM);
                var coeff = BaseErosionDt * erodibility[u] * areaTerm / distNorm;
                var zIncised = (zu + coeff * zv) / (1.0 + coeff);

                var floor = Math.Max(minFloor[u], initialHydroSurface[u] - maxCarve[u]);
                zWork[u] = Math.Max(floor, zIncised);
            }

            // Downward-biased hillslope diffusion widens incised canyons into V-shaped valleys
            // so adjacent parallel streams are captured into a dendritic watershed on the next pass.
            for (var s = 0; s < diffusionSubSteps; s++)
            {
                ApplyHillslopeDiffusion(
                    context,
                    fastGrid,
                    zWork,
                    zTemp,
                    initialHydroSurface,
                    minFloor,
                    maxCarve,
                    lakeIds,
                    effectiveDiffusivity);
                (zWork, zTemp) = (zTemp, zWork);
            }
        }

        // Clamp final land elevations cleanly to [minFloor, initialHydroSurface] (pure valley incision).
        var finalHydroSurface = new double[length];
        for (var i = 0; i < length; i++)
        {
            if (lakeIds[i] > 0 || !isLand[i])
            {
                finalHydroSurface[i] = initialHydroSurface[i];
                continue;
            }

            var floor = Math.Max(minFloor[i], initialHydroSurface[i] - maxCarve[i]);
            finalHydroSurface[i] = Math.Clamp(zWork[i], floor, initialHydroSurface[i]);
        }

        // Final Priority-Flood + accumulation directly on the carved hydroSurface.
        flood = _priorityFlood.Solve(
            context.Mask,
            context.Elevation,
            context.Topology,
            context.GeneratedLakes,
            finalHydroSurface,
            lakeIds,
            lakeNext,
            outlets,
            lakeCells,
            context.Options,
            gridTopology,
            jitterX,
            jitterY,
            context.Boundary,
            context.WorldOriginX,
            context.WorldOriginY,
            endorheicSinks,
            fastGrid);

        AccumulateFromPopOrder(flood.FlowDirections, flood.PopOrder, flood.PopCount, localRunoff, transmissionRetention, accumulation, width, height, leftX, rightX);

        return new FluvialErosionResult(
            finalHydroSurface,
            flood.EffectiveHeight,
            flood.FlowDirections,
            accumulation,
            jitterX,
            jitterY);
    }

    internal FluvialErosionResult ReSolveFlowOnly(
        HydrologyGenerationContext context,
        double[] hydroSurface,
        int[] lakeIds,
        int[] lakeNext,
        IReadOnlyList<LakeOutlet> outlets,
        Dictionary<int, List<GridPoint>> lakeCells,
        double[] localRunoff,
        double[] transmissionRetention,
        double[] jitterX,
        double[] jitterY,
        IReadOnlySet<int> endorheicSinks)
    {
        var fastGrid = context.GetFastGrid();
        var flood = _priorityFlood.Solve(
            context.Mask,
            context.Elevation,
            context.Topology,
            context.GeneratedLakes,
            hydroSurface,
            lakeIds,
            lakeNext,
            outlets,
            lakeCells,
            context.Options,
            context.GridTopology,
            jitterX,
            jitterY,
            context.Boundary,
            context.WorldOriginX,
            context.WorldOriginY,
            endorheicSinks,
            fastGrid);

        var accumulation = new double[hydroSurface.Length];
        AccumulateFromPopOrder(
            flood.FlowDirections,
            flood.PopOrder,
            flood.PopCount,
            localRunoff,
            transmissionRetention,
            accumulation,
            context.Width,
            context.Height,
            fastGrid.LeftX,
            fastGrid.RightX);

        return new FluvialErosionResult(
            hydroSurface,
            flood.EffectiveHeight,
            flood.FlowDirections,
            accumulation,
            jitterX,
            jitterY);
    }

    internal HashSet<int> FindEndorheicDrySinks(
        HydrologyGenerationContext context,
        double[] hydroSurface,
        int[] lakeIds) =>
        _priorityFlood.FindEndorheicDrySinks(
            context.Mask,
            context.Elevation,
            context.Topology,
            context.GeneratedLakes,
            hydroSurface,
            lakeIds,
            context.Options,
            context.GridTopology,
            context.Climate,
            context.GetFastGrid(),
            context.SedimentaryBasins,
            context.RiftProvinces);

    internal List<int> FindEndorheicDrySinkCandidates(
        HydrologyGenerationContext context,
        double[] hydroSurface,
        int[] lakeIds)
    {
        var maxBasins = context.Options.MaxEndorheicBasins;
        if (maxBasins <= 0)
            return [];

        var candidatePool = Math.Clamp(maxBasins * 4, maxBasins, Math.Max(maxBasins, 16));
        return _priorityFlood.FindEndorheicDrySinkCandidates(
            context.Mask,
            context.Elevation,
            context.Topology,
            context.GeneratedLakes,
            hydroSurface,
            lakeIds,
            context.Options,
            context.GridTopology,
            context.Climate,
            context.GetFastGrid(),
            context.SedimentaryBasins,
            context.RiftProvinces,
            maxCandidates: candidatePool);
    }

    /// <summary>
    /// Validates candidate lakeless endorheic sinks against physical arid-playa evaporative capacity before fluvial erosion.
    /// Any depression whose captured catchment area or arriving physical discharge exceeds what an arid playa / inland delta
    /// can evaporate without forming a large sea naturally fills and overflows exorheically to the ocean.
    /// </summary>
    internal HashSet<int> FilterEndorheicDrySinksByWaterBalance(
        HydrologyGenerationContext context,
        double[] initialHydroSurface,
        int[] lakeIds,
        int[] lakeNext,
        IReadOnlyList<LakeOutlet> outlets,
        Dictionary<int, List<GridPoint>> lakeCells,
        double[] localRunoff,
        double[] transmissionRetention,
        IReadOnlyList<int> candidates)
    {
        var maxBasins = context.Options.MaxEndorheicBasins;
        if (candidates.Count == 0 || maxBasins <= 0)
            return [];

        var fastGrid = context.GetFastGrid();
        BuildJitteredCenters(context.Width, context.Height, context.WorldOriginX, context.WorldOriginY, out var jitterX, out var jitterY);
        var active = new HashSet<int>(candidates);

        // Iteratively breach overflowing sinks; removing one overflowing sink can redirect flow into
        // a neighboring sink and overflow it too, so re-solve until every surviving sink is balanced.
        for (var guard = 0; guard < candidates.Count && active.Count > 0; guard++)
        {
            var flood = _priorityFlood.Solve(
                context.Mask,
                context.Elevation,
                context.Topology,
                context.GeneratedLakes,
                initialHydroSurface,
                lakeIds,
                lakeNext,
                outlets,
                lakeCells,
                context.Options,
                context.GridTopology,
                jitterX,
                jitterY,
                context.Boundary,
                context.WorldOriginX,
                context.WorldOriginY,
                active,
                fastGrid);

            var overflowed = DetectOverflowingSinks(
                context,
                fastGrid,
                flood.FlowDirections,
                flood.PopOrder,
                flood.PopCount,
                localRunoff,
                transmissionRetention,
                active,
                toleranceMultiplier: 1.0);

            if (overflowed.Count == 0)
                break;

            foreach (var sink in overflowed)
                active.Remove(sink);
        }

        if (active.Count <= maxBasins)
            return active;

        // Keep the top-ranked surviving candidates up to MaxEndorheicBasins, then re-verify
        // that dropping excess candidates did not enlarge a remaining sink above its evaporative cap.
        var trimmed = new HashSet<int>();
        foreach (var candidate in candidates)
        {
            if (active.Contains(candidate))
            {
                trimmed.Add(candidate);
                if (trimmed.Count >= maxBasins)
                    break;
            }
        }

        for (var guard = 0; guard < trimmed.Count && trimmed.Count > 0; guard++)
        {
            var flood = _priorityFlood.Solve(
                context.Mask,
                context.Elevation,
                context.Topology,
                context.GeneratedLakes,
                initialHydroSurface,
                lakeIds,
                lakeNext,
                outlets,
                lakeCells,
                context.Options,
                context.GridTopology,
                jitterX,
                jitterY,
                context.Boundary,
                context.WorldOriginX,
                context.WorldOriginY,
                trimmed,
                fastGrid);

            var overflowed = DetectOverflowingSinks(
                context,
                fastGrid,
                flood.FlowDirections,
                flood.PopOrder,
                flood.PopCount,
                localRunoff,
                transmissionRetention,
                trimmed,
                toleranceMultiplier: 1.0);

            if (overflowed.Count == 0)
                break;

            foreach (var sink in overflowed)
                trimmed.Remove(sink);
        }

        return trimmed;
    }

    /// <summary>
    /// Post-erosion safety check verifying that fluvial valley capture did not enlarge a dry endorheic sink
    /// past its physical evaporative capacity.
    /// </summary>
    internal List<int> FindOverflowingEndorheicSinks(
        HydrologyGenerationContext context,
        int[] flowDirections,
        double[] localRunoff,
        double[] transmissionRetention,
        IReadOnlySet<int> endorheicSinks,
        double toleranceMultiplier = 1.25)
    {
        if (endorheicSinks.Count == 0)
            return [];

        var fastGrid = context.GetFastGrid();
        var length = flowDirections.Length;
        var width = context.Width;
        var height = context.Height;
        var leftX = fastGrid.LeftX;
        var rightX = fastGrid.RightX;

        // Build exact topological pop order (downstream before upstream) from flowDirections.
        var indegree = new int[length];
        var downstream = new int[length];
        for (var i = 0; i < length; i++)
        {
            var next = DownstreamIndexFast(i, flowDirections[i], width, height, leftX, rightX);
            downstream[i] = next;
            if (next >= 0 && next < length)
                indegree[next]++;
        }

        var upstreamOrder = new int[length];
        var queue = new Queue<int>();
        for (var i = 0; i < length; i++)
        {
            if (indegree[i] == 0)
                queue.Enqueue(i);
        }

        var count = 0;
        while (queue.Count > 0)
        {
            var u = queue.Dequeue();
            upstreamOrder[count++] = u;
            var v = downstream[u];
            if (v >= 0 && v < length && --indegree[v] == 0)
                queue.Enqueue(v);
        }

        // Reverse upstream-first order into downstream-before-upstream popOrder for DetectOverflowingSinks.
        Array.Reverse(upstreamOrder, 0, count);
        return DetectOverflowingSinks(
            context,
            fastGrid,
            flowDirections,
            upstreamOrder,
            count,
            localRunoff,
            transmissionRetention,
            endorheicSinks,
            toleranceMultiplier);
    }

    private static List<int> DetectOverflowingSinks(
        HydrologyGenerationContext context,
        HydrologyFastGrid fastGrid,
        int[] flowDirections,
        int[] popOrder,
        int popCount,
        double[] localRunoff,
        double[] transmissionRetention,
        IReadOnlySet<int> activeSinks,
        double toleranceMultiplier)
    {
        var width = context.Width;
        var height = context.Height;
        var length = width * height;
        var leftX = fastGrid.LeftX;
        var rightX = fastGrid.RightX;
        var isOcean = fastGrid.IsOcean;
        var rows = fastGrid.Metrics.Rows;
        var climate = context.Climate;
        var areaScale = Math.Max(0.05, fastGrid.PlanetAreaScale);

        var areaKm2 = new double[length];
        var dischargeQ = new double[length];
        var weightedAridity = climate is not null ? new double[length] : null;

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            var cellArea = rows[y].AreaKm2;
            var runoffToQ = cellArea * HydrologySpatialMetrics.SpecificRunoffM3PerSecPerKm2;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                if (isOcean[idx])
                    continue;

                areaKm2[idx] = cellArea;
                dischargeQ[idx] = Math.Max(0.0, localRunoff[idx]) * runoffToQ;
                if (weightedAridity is not null)
                    weightedAridity[idx] = cellArea * climate!.GetAridity(idx);
            }
        }

        for (var i = popCount - 1; i >= 0; i--)
        {
            var u = popOrder[i];
            var dir = flowDirections[u];
            if (dir < 0)
                continue;

            var v = DownstreamIndexFast(u, dir, width, height, leftX, rightX);
            if (v < 0 || v >= length)
                continue;

            areaKm2[v] += areaKm2[u];
            dischargeQ[v] += dischargeQ[u] * transmissionRetention[u];
            if (weightedAridity is not null)
                weightedAridity[v] += weightedAridity[u];
        }

        var overflowed = new List<int>();
        foreach (var sink in activeSinks)
        {
            var basinArea = areaKm2[sink];
            var sinkQ = dischargeQ[sink];
            var sinkAridity = climate?.GetAridity(sink) ?? 0.55;
            var sinkWetness = climate?.GetPhysicalWetness(sink) ?? 0.25;
            var meanBasinAridity = weightedAridity is not null && basinArea > 1e-6
                ? weightedAridity[sink] / basinArea
                : sinkAridity;

            // Physical evaporative ceiling for a lakeless arid playa / inland delta (Tarim / Okavango / Helmand / Lake Eyre scale):
            // larger or wetter catchments fill their depression to the rim and breach exorheically to the ocean.
            var maxDryAreaKm2 = (950_000.0 + 1_350_000.0 * sinkAridity) * areaScale * toleranceMultiplier;
            var maxDryDischargeQ = (550.0 + 1_950.0 * Math.Pow(Math.Clamp(sinkAridity, 0.0, 1.0), 1.5)) * areaScale * toleranceMultiplier;
            var humidCatchmentOverflow = climate is not null &&
                                         sinkQ > 750.0 * areaScale * toleranceMultiplier &&
                                         meanBasinAridity < 0.32;
            var nonAridSinkOverflow = climate is not null && (sinkWetness > 0.36 || sinkAridity < 0.34);

            if (basinArea > maxDryAreaKm2 || sinkQ > maxDryDischargeQ || humidCatchmentOverflow || nonAridSinkOverflow)
                overflowed.Add(sink);
        }

        return overflowed;
    }

    internal static ElevationMap BuildCarvedElevation(
        ElevationMap original,
        MapMask mask,
        double[] carvedHydroSurface,
        int[] lakeIds,
        bool[]? isLandMask = null)
    {
        var width = original.Width;
        var height = original.Height;
        var elevationMeters = original.ElevationMetersSpan.ToArray();
        var bedElevationMeters = original.BedElevationMetersSpan.ToArray();
        var erosionMask = original.ErosionMaskSpan.ToArray();

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                var isLand = isLandMask is not null ? isLandMask[idx] : mask.IsLand(new GridPoint(x, y));
                if (lakeIds[idx] > 0 || !isLand || original.HasWaterSurface(x, y))
                    continue;

                var originalHeight = elevationMeters[idx];
                var carved = Math.Min(originalHeight, carvedHydroSurface[idx]);
                var incision = Math.Max(0.0, originalHeight - carved);
                if (incision <= 1e-6)
                    continue;

                elevationMeters[idx] = carved;
                bedElevationMeters[idx] = carved;
                erosionMask[idx] = Math.Clamp(Math.Max(erosionMask[idx], incision / 220.0), 0.0, 1.0);
            }
        }

        return new ElevationMap(
            original.Width,
            original.Height,
            elevationMeters,
            original.BaseElevationMetersSpan.ToArray(),
            original.TectonicElevationMetersSpan.ToArray(),
            original.RoughnessSpan.ToArray(),
            erosionMask,
            original.TerrainClassSpan.ToArray(),
            original.MountainPassPotentialSpan.ToArray(),
            original.RidgeContinuitySpan.ToArray(),
            original.FoothillInfluenceSpan.ToArray(),
            original.BasinInfluenceSpan.ToArray(),
            bedElevationMeters,
            original.WaterSurfaceMetersSpan.ToArray(),
            original.WaterSurfaces);
    }

    private void BuildJitteredCenters(
        int width,
        int height,
        int worldOriginX,
        int worldOriginY,
        out double[] jitterX,
        out double[] jitterY)
    {
        var length = width * height;
        jitterX = new double[length];
        jitterY = new double[length];

        for (var y = 0; y < height; y++)
        {
            var wy = worldOriginY + y;
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var wx = worldOriginX + x;
                var idx = row + x;
                jitterX[idx] = Hash01(wx, wy, _seed + 8101) * 0.28;
                jitterY[idx] = Hash01(wx, wy, _seed + 8111) * 0.28;
            }
        }
    }

    /// <summary>
    /// Builds physical bedrock erodibility in km-scale: crystalline shields, greenstone belts,
    /// basaltic LIP traps, and ophiolites strongly resist incision, whereas thick sedimentary basins,
    /// active rift grabens, and ancient aulacogens erode readily and capture major drainage corridors.
    /// </summary>
    private double[] BuildErodibilityField(HydrologyGenerationContext context, HydrologyFastGrid fastGrid, int[] lakeIds)
    {
        var width = context.Width;
        var height = context.Height;
        var erodibility = new double[width * height];
        var isLand = fastGrid.IsLand;
        var lengthScale = fastGrid.PlanetLengthScale;
        var noise = new TerrainNoise3D(_seed, fastGrid.Metrics);

        var crustFields = context.CrustFields;
        var sedBasins = context.SedimentaryBasins;
        var riftProvinces = context.RiftProvinces;
        var orogenProvinces = context.OrogenProvinces;

        var lithoWaveKm = Math.Max(fastGrid.Metrics.MeanCellKm * 6.0, 420.0 * lengthScale);
        var warpWaveKm = Math.Max(fastGrid.Metrics.MeanCellKm * 11.0, 760.0 * lengthScale);
        var warpAmpKm = Math.Max(fastGrid.Metrics.MeanCellKm * 3.5, 250.0 * lengthScale);

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                if (!isLand[idx] || lakeIds[idx] > 0)
                    continue;

                var lithology = noise.DomainWarpedFbm(x, y, lithoWaveKm, warpWaveKm, warpAmpKm, salt: 0x2027, octaves: 3);
                var pass = context.Elevation.GetMountainPassPotential(x, y);
                var basin = context.Elevation.GetBasinInfluence(x, y);
                var ridgeCore = Math.Max(0.0, context.Elevation.GetRidgeContinuity(x, y) - pass * 0.5);

                double rockFactor;
                if (crustFields is not null)
                {
                    var province = crustFields.GetProvinceKind(x, y);
                    var baseRock = province switch
                    {
                        TectonicProvinceKind.GreenstoneBelt => 0.34,
                        TectonicProvinceKind.CratonShield => 0.38,
                        TectonicProvinceKind.LargeIgneousProvince => 0.40,
                        TectonicProvinceKind.OphioliteSuture => 0.42,
                        TectonicProvinceKind.ActiveCollisionalOrogen => 0.62,
                        TectonicProvinceKind.ActiveSubductionOrogen => 0.66,
                        TectonicProvinceKind.AncientFoldBelt => 0.70,
                        TectonicProvinceKind.ActiveMargin => 0.74,
                        TectonicProvinceKind.CratonPlatform => 0.82,
                        TectonicProvinceKind.PassiveMarginShelf => 1.24,
                        TectonicProvinceKind.IntracratonicBasin => 1.30,
                        TectonicProvinceKind.IntermontaneBasin => 1.32,
                        TectonicProvinceKind.BackArcBasin => 1.36,
                        TectonicProvinceKind.ForelandBasin => 1.40,
                        TectonicProvinceKind.Aulacogen => 1.62,
                        TectonicProvinceKind.ContinentalRift => 1.76,
                        _ => 0.92
                    };

                    var ophiolite = crustFields.GetOphioliteIntensity(x, y);
                    if (ophiolite > 0.05)
                        baseRock *= 1.0 - Math.Clamp(ophiolite, 0.0, 1.0) * 0.28;

                    var magKind = crustFields.GetMagmatismKind(x, y);
                    var magIntensity = crustFields.GetMagmatismIntensity(x, y);
                    if (magIntensity > 0.05 && magKind is MagmatismKind.FloodBasaltLip or MagmatismKind.CalcAlkalineArc or MagmatismKind.FelsicCollision)
                        baseRock *= 1.0 - Math.Clamp(magIntensity, 0.0, 1.0) * 0.22;

                    if (sedBasins is not null)
                    {
                        var sedKind = sedBasins.GetBasinKind(x, y);
                        var thicknessKm = sedBasins.GetSedimentThicknessKm(x, y);
                        if (sedKind != SedimentaryBasinKind.None && thicknessKm > 0.2)
                        {
                            var coverFactor = Math.Clamp(thicknessKm / 6.0, 0.0, 1.0);
                            var kindSoftening = sedKind is SedimentaryBasinKind.RiftGraben or SedimentaryBasinKind.Aulacogen
                                ? 0.24
                                : sedKind is SedimentaryBasinKind.Foreland or SedimentaryBasinKind.PassiveMargin or SedimentaryBasinKind.BackArc
                                    ? 0.16
                                    : 0.10;
                            baseRock *= 1.0 + coverFactor * (0.18 + kindSoftening);
                        }
                    }

                    if (riftProvinces is not null)
                    {
                        var graben = riftProvinces.GetGrabenMask(x, y);
                        var riftAxis = riftProvinces.GetRiftAxis(x, y);
                        var shoulder = riftProvinces.GetShoulderUpliftMask(x, y);
                        baseRock *= 1.0 + graben * 0.42 + riftAxis * 0.28 - shoulder * 0.14;
                    }

                    if (orogenProvinces is not null)
                    {
                        var exhumation = orogenProvinces.GetExhumationLevel(x, y);
                        if (exhumation > 0.25)
                            baseRock *= 1.0 - (exhumation - 0.25) * 0.22;
                    }

                    // Smooth natural physical-km heterogeneity within each geological province.
                    rockFactor = baseRock * (0.74 + lithology * 0.52);
                }
                else
                {
                    rockFactor = 0.28 + lithology * 1.65;
                }

                var terrainClass = context.Elevation.GetTerrainClass(x, y);
                var alluvialBoost = terrainClass is TerrainClassKind.AlluvialPlain or TerrainClassKind.DeltaCandidate or TerrainClassKind.CoastalPlain ? 0.15 : 0.0;
                var terrainFactor = Math.Clamp(1.0 + pass * 0.55 + basin * 0.25 + alluvialBoost - ridgeCore * 0.40, 0.45, 1.80);

                erodibility[idx] = Math.Clamp(rockFactor * terrainFactor, 0.24, 2.55);
            }
        }

        return erodibility;
    }

    private static double[] BuildLandElevationFloor(
        HydrologyGenerationContext context,
        HydrologyFastGrid fastGrid,
        double[] initialHydroSurface,
        int[] lakeIds)
    {
        var width = context.Width;
        var height = context.Height;
        var isLand = fastGrid.IsLand;
        var leftX = fastGrid.LeftX;
        var rightX = fastGrid.RightX;
        var floor = new double[width * height];

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                if (!isLand[idx] || lakeIds[idx] > 0)
                {
                    floor[idx] = initialHydroSurface[idx];
                    continue;
                }

                var minAllowed = Math.Min(initialHydroSurface[idx], MinCarvedLandMeters);
                for (var dir = 0; dir < 8; dir++)
                {
                    if (!TryStepFast(x, y, dir, width, height, leftX, rightX, out var nx, out var ny))
                        continue;

                    var nIdx = ny * width + nx;
                    if (lakeIds[nIdx] > 0)
                    {
                        // Never carve a lake shoreline rim below the adjacent lake's water surface.
                        minAllowed = Math.Max(minAllowed, initialHydroSurface[nIdx] + 0.5);
                    }
                }

                floor[idx] = Math.Min(initialHydroSurface[idx], minAllowed);
            }
        }

        return floor;
    }

    private static double[] BuildMaxCarveBudget(
        HydrologyGenerationContext context,
        HydrologyFastGrid fastGrid,
        double[] initialHydroSurface,
        double[] minFloor,
        int[] lakeIds)
    {
        var width = context.Width;
        var height = context.Height;
        var isLand = fastGrid.IsLand;
        var budget = new double[width * height];

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                if (!isLand[idx] || lakeIds[idx] > 0)
                    continue;

                var available = Math.Max(0.0, initialHydroSurface[idx] - minFloor[idx]);
                if (available <= 0.0)
                    continue;

                // Deep V-shaped valley incision in mountains and highlands; shallow floodplain shaping on flat plains
                // so alluvial rivers retain broad floodplains instead of carving artificial slot canyons.
                var terrain = context.Elevation.GetTerrainClass(x, y);
                var (carveRatio, carveCap) = terrain switch
                {
                    TerrainClassKind.Mountain => (0.48, MaxValleyCarveMeters),
                    TerrainClassKind.Highland => (0.40, 320.0),
                    TerrainClassKind.DryBasin or TerrainClassKind.DesertPlateauCandidate => (0.28, 120.0),
                    TerrainClassKind.SedimentaryBasin or TerrainClassKind.InteriorLowland => (0.18, 45.0),
                    _ => (0.12, 22.0)
                };
                budget[idx] = Math.Min(carveCap, available * carveRatio);
            }
        }

        return budget;
    }

    private double[] BuildInitialErosionSurface(
        HydrologyGenerationContext context,
        HydrologyFastGrid fastGrid,
        double[] initialHydroSurface,
        double[] minFloor,
        int[] lakeIds)
    {
        var width = context.Width;
        var height = context.Height;
        var isLand = fastGrid.IsLand;
        var leftX = fastGrid.LeftX;
        var rightX = fastGrid.RightX;
        var rows = fastGrid.Metrics.Rows;
        var lengthScale = fastGrid.PlanetLengthScale;
        var noise = new TerrainNoise3D(_seed, fastGrid.Metrics);
        var riftProvinces = context.RiftProvinces;

        var surface = initialHydroSurface.ToArray();
        var spurWaveKm = Math.Max(fastGrid.Metrics.MeanCellKm * 5.0, 320.0 * lengthScale);
        var warpWaveKm = Math.Max(fastGrid.Metrics.MeanCellKm * 10.0, 680.0 * lengthScale);
        var warpAmpKm = Math.Max(fastGrid.Metrics.MeanCellKm * 3.0, 210.0 * lengthScale);

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            var localStepKm = Math.Max(4.0, 0.5 * (rows[y].StepXKm + rows[y].StepYKm));
            var stepRatio = Math.Clamp(36.0 * lengthScale / localStepKm, 0.75, 2.4);

            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                if (!isLand[idx] || lakeIds[idx] > 0)
                    continue;

                // Keep immediate water shorelines locked so coastal elevations stay clean.
                var adjacentWater = false;
                var minN = initialHydroSurface[idx];
                var maxN = initialHydroSurface[idx];
                for (var dir = 0; dir < 8; dir++)
                {
                    if (!TryStepFast(x, y, dir, width, height, leftX, rightX, out var nx, out var ny))
                        continue;

                    var nIdx = ny * width + nx;
                    if (!isLand[nIdx] || lakeIds[nIdx] > 0)
                    {
                        adjacentWater = true;
                        break;
                    }

                    var nh = initialHydroSurface[nIdx];
                    if (nh < minN) minN = nh;
                    if (nh > maxN) maxN = nh;
                }

                if (adjacentWater)
                    continue;

                var localRelief = maxN - minN;
                var effectiveRelief = localRelief * stepRatio;
                var spurSignal = noise.DomainWarpedFbm(x, y, spurWaveKm, warpWaveKm, warpAmpKm, salt: 0x20F1, octaves: 3) - 0.5;

                // Cross-slope physical-km structural strata heterogeneity gives fluvial erosion realistic
                // bedrock spurs and fractures to incise around instead of cutting straight cones.
                var amplitude = Math.Clamp(effectiveRelief * 0.72 + 4.2, 3.2, 78.0);
                var riftBias = riftProvinces is not null ? riftProvinces.GetGrabenMask(x, y) * 14.0 : 0.0;
                surface[idx] = Math.Max(minFloor[idx], initialHydroSurface[idx] + spurSignal * amplitude - riftBias);
            }
        }

        return surface;
    }

    private static void ApplyHillslopeDiffusion(
        HydrologyGenerationContext context,
        HydrologyFastGrid fastGrid,
        double[] source,
        double[] target,
        double[] initialHydroSurface,
        double[] minFloor,
        double[] maxCarve,
        int[] lakeIds,
        double baseDiffusivity)
    {
        var width = context.Width;
        var height = context.Height;
        var isLand = fastGrid.IsLand;
        var leftX = fastGrid.LeftX;
        var rightX = fastGrid.RightX;

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                if (lakeIds[idx] > 0 || maxCarve[idx] <= 0.0 || !isLand[idx])
                {
                    target[idx] = source[idx];
                    continue;
                }

                var center = source[idx];
                var sum = 0.0;
                var weightSum = 0.0;
                var hasLower = false;

                for (var dir = 0; dir < 8; dir++)
                {
                    if (!TryStepFast(x, y, dir, width, height, leftX, rightX, out var nx, out var ny))
                        continue;

                    var nIdx = ny * width + nx;
                    if (!isLand[nIdx] || lakeIds[nIdx] > 0)
                        continue;

                    var w = (dir & 1) != 0 ? 0.7071 : 1.0;
                    var nh = source[nIdx];
                    if (nh < center)
                        hasLower = true;

                    sum += nh * w;
                    weightSum += w;
                }

                if (!hasLower || weightSum <= 0.0)
                {
                    target[idx] = center;
                    continue;
                }

                var average = sum / weightSum;
                if (average >= center)
                {
                    target[idx] = center;
                    continue;
                }

                // Protect solid ridge crests slightly more than soft valley walls.
                var ridgeCore = Math.Max(0.0, context.Elevation.GetRidgeContinuity(x, y) - context.Elevation.GetMountainPassPotential(x, y) * 0.5);
                var diffusivity = baseDiffusivity * (1.0 - ridgeCore * 0.55);
                var diffused = center + (average - center) * diffusivity;
                var floor = Math.Max(minFloor[idx], initialHydroSurface[idx] - maxCarve[idx]);
                target[idx] = Math.Max(floor, diffused);
            }
        }
    }

    private static void AccumulateFromPopOrder(
        int[] flowDirections,
        int[] popOrder,
        int popCount,
        double[] localRunoff,
        double[] transmissionRetention,
        double[] accumulation,
        int width,
        int height,
        int[] leftX,
        int[] rightX)
    {
        Array.Copy(localRunoff, accumulation, localRunoff.Length);

        for (var i = popCount - 1; i >= 0; i--)
        {
            var u = popOrder[i];
            var dir = flowDirections[u];
            if (dir < 0)
                continue;

            var v = DownstreamIndexFast(u, dir, width, height, leftX, rightX);
            if (v >= 0)
                accumulation[v] += accumulation[u] * transmissionRetention[u];
        }
    }
}

internal sealed record FluvialErosionResult(
    double[] HydroSurface,
    double[] EffectiveHydroSurface,
    int[] FlowDirections,
    double[] Accumulation,
    double[] JitterX,
    double[] JitterY);
