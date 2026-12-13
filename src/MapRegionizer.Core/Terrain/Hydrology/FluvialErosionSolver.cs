using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;
using static MapRegionizer.Core.Terrain.HydrologyGridMath;
using static MapRegionizer.Core.Terrain.HydrologyTerrainRules;

namespace MapRegionizer.Core.Terrain;

/// <summary>
/// Simulates coupled fluvial valley incision (implicit Braun-Willett Stream Power Law)
/// and valley-widening hillslope diffusion over iterative Priority-Flood drainage passes.
/// Produces carved dendritic valleys, breaks mountain straight-line artifacts, and
/// returns the final globally acyclic flow graph and drainage accumulation.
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
        var width = context.Width;
        var height = context.Height;
        var length = width * height;
        var gridTopology = context.GridTopology;

        BuildJitteredCenters(width, height, context.WorldOriginX, context.WorldOriginY, out var jitterX, out var jitterY);
        var erodibility = BuildErodibilityField(context, lakeIds);
        var minFloor = BuildLandElevationFloor(context, initialHydroSurface, lakeIds);
        var maxCarve = BuildMaxCarveBudget(context, initialHydroSurface, minFloor, lakeIds);
        var zWork = BuildInitialErosionSurface(context, initialHydroSurface, minFloor, lakeIds);

        var zTemp = new double[length];
        var accumulation = new double[length];
        PriorityFloodResult flood = null!;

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
                endorheicSinks);

            AccumulateFromPopOrder(flood.FlowDirections, flood.PopOrder, flood.PopCount, localRunoff, transmissionRetention, accumulation, gridTopology);

            // Implicit Braun-Willett Stream Power incision along downstream-before-upstream popOrder.
            for (var p = 0; p < flood.PopCount; p++)
            {
                var u = flood.PopOrder[p];
                if (lakeIds[u] > 0 || maxCarve[u] <= 0.0)
                    continue;

                var dir = flood.FlowDirections[u];
                if (dir < 0)
                    continue;

                var v = DownstreamIndex(u, dir, gridTopology);
                if (v < 0)
                    continue;

                var zu = zWork[u];
                var zv = zWork[v];
                if (zu <= zv)
                    continue;

                var ptU = new GridPoint(u % width, u / width);
                var ptV = new GridPoint(v % width, v / width);
                var dist = PriorityFloodFlowSolver.JitteredDistance(ptU, ptV, u, v, jitterX, jitterY, gridTopology);

                var areaTerm = Math.Pow(Math.Max(0.25, accumulation[u]), AreaExponentM);
                var coeff = BaseErosionDt * erodibility[u] * areaTerm / dist;
                var zIncised = (zu + coeff * zv) / (1.0 + coeff);

                var floor = Math.Max(minFloor[u], initialHydroSurface[u] - maxCarve[u]);
                zWork[u] = Math.Max(floor, zIncised);
            }

            // Downward-biased hillslope diffusion widens incised canyons into V-shaped valleys
            // so adjacent parallel streams are captured into a dendritic watershed on the next pass.
            ApplyHillslopeDiffusion(
                context,
                zWork,
                zTemp,
                initialHydroSurface,
                minFloor,
                maxCarve,
                lakeIds,
                gridTopology);

            (zWork, zTemp) = (zTemp, zWork);
        }

        // Clamp final land elevations cleanly to [minFloor, initialHydroSurface] (pure valley incision).
        var finalHydroSurface = new double[length];
        for (var i = 0; i < length; i++)
        {
            if (lakeIds[i] > 0 || !context.Mask.IsLand(new GridPoint(i % width, i / width)))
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
            endorheicSinks);

        AccumulateFromPopOrder(flood.FlowDirections, flood.PopOrder, flood.PopCount, localRunoff, transmissionRetention, accumulation, gridTopology);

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
            endorheicSinks);

        var accumulation = new double[hydroSurface.Length];
        AccumulateFromPopOrder(flood.FlowDirections, flood.PopOrder, flood.PopCount, localRunoff, transmissionRetention, accumulation, context.GridTopology);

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
            context.Climate);

    internal static ElevationMap BuildCarvedElevation(
        ElevationMap original,
        MapMask mask,
        double[] carvedHydroSurface,
        int[] lakeIds)
    {
        var length = original.Width * original.Height;
        var elevationMeters = original.ElevationMetersSpan.ToArray();
        var bedElevationMeters = original.BedElevationMetersSpan.ToArray();
        var erosionMask = original.ErosionMaskSpan.ToArray();

        for (var y = 0; y < original.Height; y++)
        {
            var row = y * original.Width;
            for (var x = 0; x < original.Width; x++)
            {
                var idx = row + x;
                if (lakeIds[idx] > 0 || !mask.IsLand(new GridPoint(x, y)) || original.HasWaterSurface(x, y))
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

    private double[] BuildErodibilityField(HydrologyGenerationContext context, int[] lakeIds)
    {
        var width = context.Width;
        var height = context.Height;
        var erodibility = new double[width * height];

        for (var y = 0; y < height; y++)
        {
            var wy = context.WorldOriginY + y;
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                var pt = new GridPoint(x, y);
                if (!context.Mask.IsLand(pt) || lakeIds[idx] > 0)
                    continue;

                var wx = context.WorldOriginX + x;
                var warpX = (SmoothNoise(wx + 19, wy - 13, _seed + 8209, 24.0) - 0.5) * 14.0;
                var warpY = (SmoothNoise(wx - 29, wy + 31, _seed + 8219, 24.0) - 0.5) * 14.0;
                var lithoFine = SmoothNoise(wx + warpX, wy + warpY, _seed + 8231, 11.0);
                var lithoBroad = SmoothNoise(wx + warpX * 0.6, wy + warpY * 0.6, _seed + 8243, 28.0);
                var lithology = lithoFine * 0.62 + lithoBroad * 0.38;

                // Harder bedrock resists incision; fractured/soft strata erode faster.
                var rockFactor = 0.28 + lithology * 1.65;
                var pass = context.Elevation.GetMountainPassPotential(pt);
                var basin = context.Elevation.GetBasinInfluence(pt);
                var ridgeCore = Math.Max(0.0, context.Elevation.GetRidgeContinuity(pt) - pass * 0.5);
                var terrainFactor = Math.Clamp(1.0 + pass * 0.55 + basin * 0.25 - ridgeCore * 0.42, 0.45, 1.75);

                erodibility[idx] = rockFactor * terrainFactor;
            }
        }

        return erodibility;
    }

    private static double[] BuildLandElevationFloor(
        HydrologyGenerationContext context,
        double[] initialHydroSurface,
        int[] lakeIds)
    {
        var width = context.Width;
        var height = context.Height;
        var floor = new double[width * height];

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                var pt = new GridPoint(x, y);
                if (!context.Mask.IsLand(pt) || lakeIds[idx] > 0)
                {
                    floor[idx] = initialHydroSurface[idx];
                    continue;
                }

                var minAllowed = Math.Min(initialHydroSurface[idx], MinCarvedLandMeters);
                foreach (var neighbor in context.GridTopology.GetNeighbors8(pt))
                {
                    var nIdx = neighbor.Y * width + neighbor.X;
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
        double[] initialHydroSurface,
        double[] minFloor,
        int[] lakeIds)
    {
        var width = context.Width;
        var height = context.Height;
        var budget = new double[width * height];

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                var pt = new GridPoint(x, y);
                if (!context.Mask.IsLand(pt) || lakeIds[idx] > 0)
                    continue;

                var available = Math.Max(0.0, initialHydroSurface[idx] - minFloor[idx]);
                if (available <= 0.0)
                    continue;

                // Deep V-shaped valley incision in mountains and highlands; shallow floodplain shaping on flat plains
                // so alluvial rivers retain broad floodplains instead of carving artificial slot canyons.
                var terrain = context.Elevation.GetTerrainClass(pt);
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
        double[] initialHydroSurface,
        double[] minFloor,
        int[] lakeIds)
    {
        var width = context.Width;
        var height = context.Height;
        var surface = initialHydroSurface.ToArray();

        for (var y = 0; y < height; y++)
        {
            var wy = context.WorldOriginY + y;
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                var pt = new GridPoint(x, y);
                if (!context.Mask.IsLand(pt) || lakeIds[idx] > 0)
                    continue;

                // Keep immediate water shorelines locked so coastal elevations stay clean.
                var adjacentWater = false;
                var minN = initialHydroSurface[idx];
                var maxN = initialHydroSurface[idx];
                foreach (var neighbor in context.GridTopology.GetNeighbors8(pt))
                {
                    var nIdx = neighbor.Y * width + neighbor.X;
                    if (!context.Mask.IsLand(neighbor) || lakeIds[nIdx] > 0)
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
                var wx = context.WorldOriginX + x;
                var warpX = (SmoothNoise(wx + 41, wy - 17, _seed + 8419, 20.0) - 0.5) * 9.0;
                var warpY = (SmoothNoise(wx - 23, wy + 37, _seed + 8423, 20.0) - 0.5) * 9.0;
                var spurFine = SmoothNoise(wx + warpX, wy + warpY, _seed + 8431, 8.5) - 0.5;
                var spurMid = SmoothNoise(wx + warpX * 0.5, wy + warpY * 0.5, _seed + 8443, 18.0) - 0.5;
                var spurSignal = spurFine * 0.60 + spurMid * 0.40;

                // Cross-slope structural strata heterogeneity gives fluvial erosion realistic
                // bedrock spurs and fractures to incise around instead of cutting straight cones.
                var amplitude = Math.Clamp(localRelief * 0.85 + 5.5, 4.0, 95.0);
                surface[idx] = Math.Max(minFloor[idx], initialHydroSurface[idx] + spurSignal * amplitude);
            }
        }

        return surface;
    }

    private static void ApplyHillslopeDiffusion(
        HydrologyGenerationContext context,
        double[] source,
        double[] target,
        double[] initialHydroSurface,
        double[] minFloor,
        double[] maxCarve,
        int[] lakeIds,
        IGridTopology gridTopology)
    {
        var width = context.Width;
        var height = context.Height;

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                var pt = new GridPoint(x, y);
                if (lakeIds[idx] > 0 || maxCarve[idx] <= 0.0 || !context.Mask.IsLand(pt))
                {
                    target[idx] = source[idx];
                    continue;
                }

                var center = source[idx];
                var sum = 0.0;
                var weightSum = 0.0;
                var hasLower = false;

                for (var dir = 0; dir < Directions.Length; dir++)
                {
                    var moved = Move(pt, dir, gridTopology);
                    if (!moved.HasValue)
                        continue;

                    var n = moved.Value;
                    var nIdx = n.Y * width + n.X;
                    if (!context.Mask.IsLand(n) || lakeIds[nIdx] > 0)
                        continue;

                    var w = Directions[dir].Dx != 0 && Directions[dir].Dy != 0 ? 0.7071 : 1.0;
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
                var ridgeCore = Math.Max(0.0, context.Elevation.GetRidgeContinuity(pt) - context.Elevation.GetMountainPassPotential(pt) * 0.5);
                var diffusivity = HillslopeDiffusivity * (1.0 - ridgeCore * 0.55);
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
        IGridTopology gridTopology)
    {
        Array.Copy(localRunoff, accumulation, localRunoff.Length);

        for (var i = popCount - 1; i >= 0; i--)
        {
            var u = popOrder[i];
            var dir = flowDirections[u];
            if (dir < 0)
                continue;

            var v = DownstreamIndex(u, dir, gridTopology);
            if (v >= 0)
                accumulation[v] += accumulation[u] * transmissionRetention[u];
        }
    }

    private static double SmoothNoise(double x, double y, int seed, double scale)
    {
        var sx = x / Math.Max(1.0, scale);
        var sy = y / Math.Max(1.0, scale);
        var x0 = (int)Math.Floor(sx);
        var y0 = (int)Math.Floor(sy);
        var tx = sx - x0;
        var ty = sy - y0;
        tx = tx * tx * (3.0 - 2.0 * tx);
        ty = ty * ty * (3.0 - 2.0 * ty);

        var a = Hash01(x0, y0, seed);
        var b = Hash01(x0 + 1, y0, seed);
        var c = Hash01(x0, y0 + 1, seed);
        var d = Hash01(x0 + 1, y0 + 1, seed);
        var top = a + (b - a) * tx;
        var bottom = c + (d - c) * tx;
        return Math.Clamp(((top + (bottom - top) * ty) + 1.0) * 0.5, 0.0, 1.0);
    }
}

internal sealed record FluvialErosionResult(
    double[] HydroSurface,
    double[] EffectiveHydroSurface,
    int[] FlowDirections,
    double[] Accumulation,
    double[] JitterX,
    double[] JitterY);
