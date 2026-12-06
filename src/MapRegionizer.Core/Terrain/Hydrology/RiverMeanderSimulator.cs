using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;
using static MapRegionizer.Core.Terrain.HydrologyGridMath;
using static MapRegionizer.Core.Terrain.HydrologyTerrainRules;

namespace MapRegionizer.Core.Terrain;

/// <summary>
/// Builds continuous, physically simulated river centerlines from canonical cell paths.
/// Replaces grid-step kinks and alternating bend points with:
/// 1) Sub-cell jittered center initialization and Taubin smoothing + valley-floor snapping;
/// 2) Howard-Knutson (1984) lateral meander migration whose wavelength scales with discharge
///    and whose mobility is physically gated by slope, terrain, and valley-wall confinement;
/// 3) Physical oxbow neck cutoffs and spatial-hash clearance against neighboring rivers.
/// </summary>
internal sealed class RiverMeanderSimulator
{
    private const double ResampleSpacing = 0.5;
    private const int MeanderIterations = 32;
    private const double HowardOmega = -1.0;
    private const double HowardGamma = 2.5;
    private const double BaseMigrationRate = 0.42;
    private const double MaxStepDisplacement = 0.24;
    private const double NeckCutoffDistance = 0.90;
    private const int NeckCutoffMinIndexGap = 6;
    private const double RiverClearanceDistance = 0.65;
    private const double ConfluenceExemptionRadius = 2.4;

    private readonly int _seed;
    private readonly IGridTopology _gridTopology;

    public RiverMeanderSimulator(int seed, IGridTopology gridTopology)
    {
        _seed = seed;
        _gridTopology = gridTopology;
    }

    internal List<RiverSegment> SimulateAll(
        IReadOnlyList<RiverSegment> rivers,
        MapMask mask,
        ElevationMap elevation,
        WaterBodyTopology topology,
        double[] hydroSurface,
        double[] accumulation,
        int[] lakeIds,
        double[] jitterX,
        double[] jitterY,
        HydrologyGenerationOptions options)
    {
        if (rivers.Count == 0)
            return [];

        var byId = rivers.ToDictionary(r => r.Id);
        var ordered = OrderParentsBeforeChildren(rivers);
        var simulatedPolylines = new Dictionary<int, List<MapPoint>>(rivers.Count);
        var clearanceGrid = new RiverClearanceGrid(mask.Width, mask.Height, _gridTopology);
        var resultById = new Dictionary<int, RiverSegment>(rivers.Count);

        foreach (var river in ordered)
        {
            MapPoint? confluenceAnchor = null;
            if (river.ParentRiverId.HasValue &&
                simulatedPolylines.TryGetValue(river.ParentRiverId.Value, out var parentPoly) &&
                parentPoly.Count > 0)
            {
                confluenceAnchor = FindNearestPointOnPolyline(
                    new MapPoint(river.Mouth.X + 0.5, river.Mouth.Y + 0.5),
                    parentPoly,
                    mask.Width);
            }

            var polyline = SimulateSingleRiver(
                river,
                confluenceAnchor,
                mask,
                elevation,
                topology,
                hydroSurface,
                accumulation,
                lakeIds,
                jitterX,
                jitterY,
                options,
                clearanceGrid);

            simulatedPolylines[river.Id] = polyline;
            clearanceGrid.AddRiver(river.Id, polyline);

            resultById[river.Id] = river with { Polyline = polyline };
        }

        // Preserve input ordering cleanly.
        return rivers.Select(r => resultById[r.Id]).ToList();
    }

    internal List<MapPoint> SimulateSingleRiver(
        RiverSegment river,
        MapPoint? confluenceAnchor,
        MapMask mask,
        ElevationMap elevation,
        WaterBodyTopology topology,
        double[] hydroSurface,
        double[] accumulation,
        int[] lakeIds,
        double[] jitterX,
        double[] jitterY,
        HydrologyGenerationOptions options,
        RiverClearanceGrid? clearanceGrid = null)
    {
        var cells = river.Cells;
        if (cells.Count == 0)
            return [];

        var width = mask.Width;
        var raw = BuildInitialUnwrappedCenterline(river, confluenceAnchor, width, jitterX, jitterY);
        if (raw.Count <= 2)
            return WrapPolyline(raw, width);

        // Try full physical meander strength, then damped fallback, then pure valley centerline
        // to guarantee every exported polyline is strictly self-simple.
        double[] scales = options.MeanderStrength > 0.001 ? [1.0, 0.4, 0.0] : [0.0];
        foreach (var scale in scales)
        {
            var candidate = RunSimulation(
                river,
                raw,
                mask,
                elevation,
                topology,
                hydroSurface,
                accumulation,
                lakeIds,
                options,
                scale,
                clearanceGrid);

            var wrapped = WrapPolyline(candidate, width);
            if (RiverPathGeometryValidator.IsSimplePolyline(wrapped, width, _gridTopology))
                return wrapped;
        }

        // Ultimate guaranteed-simple fallback: clean unwrapped cell centers.
        return WrapPolyline(raw, width);
    }

    private List<MapPoint> RunSimulation(
        RiverSegment river,
        List<MapPoint> rawUnwrapped,
        MapMask mask,
        ElevationMap elevation,
        WaterBodyTopology topology,
        double[] hydroSurface,
        double[] accumulation,
        int[] lakeIds,
        HydrologyGenerationOptions options,
        double meanderScale,
        RiverClearanceGrid? clearanceGrid)
    {
        var width = mask.Width;
        var height = mask.Height;
        var cells = river.Cells;
        var startAnchor = rawUnwrapped[0];
        var endAnchor = rawUnwrapped[^1];

        var curve = ResampleUniform(rawUnwrapped, ResampleSpacing);
        if (curve.Count < 4)
            return curve;

        // 1. Taubin smoothing + lateral valley-floor snapping to remove raw grid stair-stepping.
        SmoothAndSnapToValley(curve, river.Mouth, mask, topology, hydroSurface, lakeIds, width, height, passes: 4);

        // Build arc-parameterized reference baseline (initial valley centerline + floor elevations + discharge).
        var baseline = curve.ToList();
        var baselineFloors = new double[baseline.Count];
        for (var i = 0; i < baseline.Count; i++)
            baselineFloors[i] = SampleHydroSurface(baseline[i], hydroSurface, width, height);

        var cellDischarges = new double[cells.Count];
        for (var i = 0; i < cells.Count; i++)
        {
            var c = cells[i];
            var idx = c.Y * width + c.X;
            cellDischarges[i] = idx >= 0 && idx < accumulation.Length ? accumulation[idx] : river.Discharge;
        }

        var effectiveMeander = Math.Clamp(options.MeanderStrength * meanderScale, 0.0, 1.0);
        var totalArcLength = ComputeArcLength(curve);

        if (effectiveMeander > 0.005 && totalArcLength >= 4.0)
        {
            // 2. Subtle long-wavelength symmetry-breaking perturbation so flat straight reaches
            //    nucleate natural bends at the physical meander wavelength (never high-freq zigzags).
            ApplySmoothSeedPerturbation(
                curve,
                baseline,
                baselineFloors,
                cellDischarges,
                river,
                mask,
                elevation,
                topology,
                hydroSurface,
                lakeIds,
                effectiveMeander,
                clearanceGrid);

            // 3. Howard-Knutson (1984) lateral meander migration iterations.
            var iterations = Math.Clamp((int)Math.Round(MeanderIterations * (0.45 + effectiveMeander * 0.55)), 12, 34);
            var curvature = new double[curve.Count];
            var normalX = new double[curve.Count];
            var normalY = new double[curve.Count];
            var nextCurve = new List<MapPoint>(curve.Count);

            for (var iter = 0; iter < iterations; iter++)
            {
                var count = curve.Count;
                if (count < 5)
                    break;

                if (curvature.Length < count)
                {
                    curvature = new double[count];
                    normalX = new double[count];
                    normalY = new double[count];
                }

                ComputeGeometry(curve, curvature, normalX, normalY);

                nextCurve.Clear();
                nextCurve.Add(startAnchor);

                var weightedCurvature = 0.0;
                var weightNorm = 0.0;
                var maxShiftThisIter = 0.0;

                for (var i = 1; i < count - 1; i++)
                {
                    var u = i / (double)(count - 1);
                    var localQ = SampleProfile(cellDischarges, u);
                    var wavelength = MeanderWavelengthCells(localQ);
                    // Linear stability of Howard-Knutson (Omega = -1, Gamma = 2.5) requires
                    // alpha > sqrt(2/3) * (2*pi / L_w) ≈ 5.13 / L_w so bends near L_w grow
                    // while high-frequency grid noise (k >> alpha) remains strongly damped.
                    var alpha = 7.4 / wavelength;
                    var beta = Math.Exp(-alpha * ResampleSpacing);

                    // O(1) exact exponential upstream curvature kernel.
                    weightedCurvature = weightedCurvature * beta + curvature[i - 1] * beta;
                    weightNorm = weightNorm * beta + beta;
                    var upstreamAvg = weightNorm > 1e-9 ? weightedCurvature / weightNorm : 0.0;

                    var effectiveCurvature = HowardOmega * curvature[i] + HowardGamma * upstreamAvg;

                    var pt = curve[i];
                    var mobility = ComputeLocalMobility(
                        pt,
                        u,
                        totalArcLength,
                        elevation,
                        hydroSurface,
                        effectiveMeander,
                        width,
                        height,
                        out var plainness);

                    if (mobility <= 1e-4)
                    {
                        nextCurve.Add(pt);
                        continue;
                    }

                    // Since +normal points toward the center of curvature when kappa > 0,
                    // eroding the outer bank moves along -normal * effectiveCurvature.
                    // Multiply by wavelength * 0.42 to make effective curvature dimensionless
                    // so larger rivers with wider bends migrate at full scale, while high-freq
                    // kinks (R ≈ -kappa) remain self-damping.
                    var dimensionlessR = effectiveCurvature * (wavelength * 0.42);
                    var rawShift = -BaseMigrationRate * mobility * dimensionlessR;
                    rawShift = Math.Clamp(rawShift, -MaxStepDisplacement, MaxStepDisplacement);

                    var candidate = new MapPoint(
                        pt.X + normalX[i] * rawShift,
                        pt.Y + normalY[i] * rawShift);

                    candidate = ConstrainCandidate(
                        pt,
                        candidate,
                        u,
                        baseline,
                        baselineFloors,
                        wavelength,
                        plainness,
                        river.Id,
                        river.ParentRiverId,
                        endAnchor,
                        mask,
                        topology,
                        hydroSurface,
                        lakeIds,
                        clearanceGrid);

                    var moved = Dist(pt, candidate);
                    if (moved > maxShiftThisIter)
                        maxShiftThisIter = moved;

                    nextCurve.Add(candidate);
                }

                nextCurve.Add(endAnchor);

                // If mobility/confinement prevented meaningful migration (e.g. confined mountain canyon),
                // stop early so repeated resampling never artificially shrinks valley bends.
                if (maxShiftThisIter < 0.004)
                    break;

                curve.Clear();
                curve.AddRange(nextCurve);
                var hadCutoff = ApplyNeckCutoffs(curve);
                if (hadCutoff || NeedsResampling(curve, ResampleSpacing))
                    curve = ResampleUniform(curve, ResampleSpacing);
            }
        }

        // Final light curvature polish (2 passes) so vertices flow seamlessly including
        // after oxbow cutoffs, near confluence anchors, and entering water mouths.
        PolishCurve(curve, river.Mouth, mask, topology, lakeIds, width, height, passes: 2);

        // Mild collinearity thinning while preserving smooth curvature (~0.5-1.2 cell spacing).
        return ThinNearlyCollinear(curve, maxDeviation: 0.025, maxSegmentLength: 1.25);
    }

    private List<MapPoint> BuildInitialUnwrappedCenterline(
        RiverSegment river,
        MapPoint? confluenceAnchor,
        int width,
        double[] jitterX,
        double[] jitterY)
    {
        var cells = river.Cells;
        var raw = new List<MapPoint>(cells.Count + 1);

        for (var i = 0; i < cells.Count; i++)
        {
            var c = cells[i];
            var idx = c.Y * width + c.X;
            double px;
            double py;
            if (i == 0 || i == cells.Count - 1)
            {
                px = c.X + 0.5;
                py = c.Y + 0.5;
            }
            else
            {
                px = c.X + 0.5 + (idx >= 0 && idx < jitterX.Length ? jitterX[idx] : 0.0);
                py = c.Y + 0.5 + (idx >= 0 && idx < jitterY.Length ? jitterY[idx] : 0.0);
            }

            if (raw.Count == 0)
            {
                raw.Add(new MapPoint(px, py));
            }
            else
            {
                var prev = raw[^1];
                var dx = GridTopologyMath.WrappedDeltaX(_gridTopology, px - prev.X);
                raw.Add(new MapPoint(prev.X + dx, py));
            }
        }

        // Snap final mouth endpoint to exact confluence on parent river or exact terminal cell center.
        if (confluenceAnchor.HasValue && raw.Count >= 2)
        {
            var target = confluenceAnchor.Value;
            var prev = raw[^2];
            var dx = GridTopologyMath.WrappedDeltaX(_gridTopology, target.X - prev.X);
            var snapped = new MapPoint(prev.X + dx, target.Y);
            // Avoid a tiny hairpin back-step if the parent meandered right over the penultimate cell.
            if (raw.Count >= 3 && Dist(prev, snapped) < 0.45)
                raw.RemoveAt(raw.Count - 2);
            raw[^1] = snapped;
        }
        else if (river.Mouth != cells[^1] && raw.Count >= 1)
        {
            var mouthPt = new MapPoint(river.Mouth.X + 0.5, river.Mouth.Y + 0.5);
            var prev = raw[^1];
            var dx = GridTopologyMath.WrappedDeltaX(_gridTopology, mouthPt.X - prev.X);
            if (Math.Sqrt(dx * dx + (mouthPt.Y - prev.Y) * (mouthPt.Y - prev.Y)) > 0.05)
                raw.Add(new MapPoint(prev.X + dx, mouthPt.Y));
        }

        return raw;
    }

    private void SmoothAndSnapToValley(
        List<MapPoint> curve,
        GridPoint mouthCell,
        MapMask mask,
        WaterBodyTopology topology,
        double[] hydroSurface,
        int[] lakeIds,
        int width,
        int height,
        int passes)
    {
        var count = curve.Count;
        if (count < 3)
            return;

        var buffer = new MapPoint[count];
        for (var pass = 0; pass < passes; pass++)
        {
            // Taubin shrink step (lambda = 0.42) + subtle valley-floor lateral attraction.
            buffer[0] = curve[0];
            buffer[count - 1] = curve[count - 1];
            for (var i = 1; i < count - 1; i++)
            {
                var prev = curve[i - 1];
                var curr = curve[i];
                var next = curve[i + 1];

                var avgX = (prev.X + next.X) * 0.5;
                var avgY = (prev.Y + next.Y) * 0.5;
                var sx = curr.X + (avgX - curr.X) * 0.42;
                var sy = curr.Y + (avgY - curr.Y) * 0.42;

                // Gentle lateral nudge downhill along the carved valley gradient.
                var tx = next.X - prev.X;
                var ty = next.Y - prev.Y;
                var tLen = Math.Sqrt(tx * tx + ty * ty);
                if (tLen > 1e-6)
                {
                    var nx = -ty / tLen;
                    var ny = tx / tLen;
                    var (gx, gy) = SampleHydroGradient(curr, hydroSurface, width, height);
                    var lateralGrad = gx * nx + gy * ny;
                    var snap = Math.Clamp(-lateralGrad * 0.0045, -0.10, 0.10);
                    sx += nx * snap;
                    sy += ny * snap;
                }

                var cand = new MapPoint(sx, sy);
                var allowMouth = i >= count - 3;
                buffer[i] = IsOnRenderableLandOrMouth(cand, mouthCell, allowMouth, mask, topology, lakeIds, width, height) ? cand : curr;
            }

            for (var i = 1; i < count - 1; i++)
                curve[i] = buffer[i];

            // Taubin inflate step (mu = -0.36) preserves bend amplitude while eliminating high-freq corners.
            buffer[0] = curve[0];
            buffer[count - 1] = curve[count - 1];
            for (var i = 1; i < count - 1; i++)
            {
                var prev = curve[i - 1];
                var curr = curve[i];
                var next = curve[i + 1];
                var avgX = (prev.X + next.X) * 0.5;
                var avgY = (prev.Y + next.Y) * 0.5;
                var cand = new MapPoint(
                    curr.X - (avgX - curr.X) * 0.36,
                    curr.Y - (avgY - curr.Y) * 0.36);

                var allowMouth = i >= count - 3;
                buffer[i] = IsOnRenderableLandOrMouth(cand, mouthCell, allowMouth, mask, topology, lakeIds, width, height) ? cand : curr;
            }

            for (var i = 1; i < count - 1; i++)
                curve[i] = buffer[i];
        }
    }

    private void ApplySmoothSeedPerturbation(
        List<MapPoint> curve,
        List<MapPoint> baseline,
        double[] baselineFloors,
        double[] cellDischarges,
        RiverSegment river,
        MapMask mask,
        ElevationMap elevation,
        WaterBodyTopology topology,
        double[] hydroSurface,
        int[] lakeIds,
        double effectiveMeander,
        RiverClearanceGrid? clearanceGrid)
    {
        var count = curve.Count;
        if (count < 6)
            return;

        var width = mask.Width;
        var height = mask.Height;
        var totalLength = ComputeArcLength(curve);
        var riverSeed = unchecked(_seed ^ (river.Source.X * 73856093) ^ (river.Source.Y * 19349663) ^ 0x2F6E2B1);
        var endAnchor = curve[^1];

        var arc = 0.0;
        var perturbed = new MapPoint[count];
        perturbed[0] = curve[0];
        perturbed[count - 1] = curve[count - 1];

        for (var i = 1; i < count - 1; i++)
        {
            arc += Dist(curve[i - 1], curve[i]);
            var u = i / (double)(count - 1);
            var localQ = SampleProfile(cellDischarges, u);
            var wavelength = MeanderWavelengthCells(localQ);

            var pt = curve[i];
            var mobility = ComputeLocalMobility(
                pt,
                u,
                totalLength,
                elevation,
                hydroSurface,
                effectiveMeander,
                width,
                height,
                out var plainness);

            if (mobility <= 0.04)
            {
                perturbed[i] = pt;
                continue;
            }

            var prev = curve[i - 1];
            var next = curve[i + 1];
            var tx = next.X - prev.X;
            var ty = next.Y - prev.Y;
            var tLen = Math.Sqrt(tx * tx + ty * ty);
            if (tLen <= 1e-6)
            {
                perturbed[i] = pt;
                continue;
            }

            var nx = -ty / tLen;
            var ny = tx / tLen;

            // Smooth 1D value noise at the river's physical half-wavelength (never alternating per cell).
            var phase = arc / Math.Max(2.2, wavelength * 0.52);
            var wave = SmoothNoise1D(phase, riverSeed) * 0.72 + SmoothNoise1D(phase * 0.48 + 13.7, riverSeed + 97) * 0.28;
            var shift = wave * mobility * Math.Clamp(wavelength * 0.085, 0.35, 0.95);

            var cand = new MapPoint(pt.X + nx * shift, pt.Y + ny * shift);
            perturbed[i] = ConstrainCandidate(
                pt,
                cand,
                u,
                baseline,
                baselineFloors,
                wavelength,
                plainness,
                river.Id,
                river.ParentRiverId,
                endAnchor,
                mask,
                topology,
                hydroSurface,
                lakeIds,
                clearanceGrid);
        }

        for (var i = 1; i < count - 1; i++)
            curve[i] = perturbed[i];
    }

    private MapPoint ConstrainCandidate(
        MapPoint current,
        MapPoint candidate,
        double arcParam,
        List<MapPoint> baseline,
        double[] baselineFloors,
        double wavelength,
        double plainness,
        int riverId,
        int? parentRiverId,
        MapPoint endAnchor,
        MapMask mask,
        WaterBodyTopology topology,
        double[] hydroSurface,
        int[] lakeIds,
        RiverClearanceGrid? clearanceGrid)
    {
        var width = mask.Width;
        var height = mask.Height;

        // 1. Must stay inside map bounds and on renderable land.
        if (!IsOnRenderableLand(candidate, mask, topology, lakeIds, width, height))
            return current;

        // 2. Floodplain belt limit: keep lateral excursion proportional to wavelength & plainness.
        var basePt = SamplePoint(baseline, arcParam);
        var maxBelt = Math.Clamp(wavelength * 0.42 * (0.25 + plainness * 0.75), 0.85, 5.5);
        var beltDist = Dist(candidate, basePt);
        if (beltDist > maxBelt)
        {
            var currDist = Dist(current, basePt);
            if (beltDist > currDist)
            {
                var t = Math.Max(0.0, (maxBelt - currDist) / Math.Max(1e-6, beltDist - currDist));
                candidate = Lerp(current, candidate, t * 0.5);
            }
        }

        // 3. Valley confinement: damp and prevent climbing up valley walls.
        var floorZ = SampleProfile(baselineFloors, arcParam);
        var candZ = SampleHydroSurface(candidate, hydroSurface, width, height);
        var maxClimb = 8.0 + plainness * 26.0;
        var climb = candZ - floorZ;
        if (climb > maxClimb)
        {
            return current;
        }

        if (climb > maxClimb * 0.55)
        {
            var damp = Math.Clamp(1.0 - (climb - maxClimb * 0.55) / (maxClimb * 0.45), 0.0, 1.0);
            candidate = Lerp(current, candidate, damp);
        }

        // 4. Spatial clearance against already-simulated neighboring rivers.
        if (clearanceGrid is not null)
        {
            var nearConfluence = parentRiverId.HasValue && Dist(candidate, endAnchor) <= ConfluenceExemptionRadius;
            var exemptRiverId = nearConfluence ? parentRiverId : null;
            if (clearanceGrid.IsTooClose(candidate, riverId, exemptRiverId, RiverClearanceDistance))
                return current;
        }

        return candidate;
    }

    private double ComputeLocalMobility(
        MapPoint pt,
        double u,
        double totalArcLength,
        ElevationMap elevation,
        double[] hydroSurface,
        double effectiveMeander,
        int width,
        int height,
        out double plainness)
    {
        var (cx, cy) = ResolveCellCoords(pt, width, height);
        var terrain = elevation.GetTerrainClass(cx, cy);
        plainness = terrain switch
        {
            TerrainClassKind.AlluvialPlain => 1.0,
            TerrainClassKind.DeltaCandidate => 1.0,
            TerrainClassKind.InteriorLowland => 0.90,
            TerrainClassKind.CoastalPlain => 0.88,
            TerrainClassKind.SedimentaryBasin => 0.82,
            TerrainClassKind.DryBasin => 0.58,
            TerrainClassKind.Highland => 0.22,
            TerrainClassKind.Mountain => 0.04,
            _ => 0.12
        };

        var (gx, gy) = SampleHydroGradient(pt, hydroSurface, width, height);
        var slope = Math.Sqrt(gx * gx + gy * gy);
        var slopeMobility = 1.0 / (1.0 + (slope / 26.0) * (slope / 26.0));

        // Smoothly taper mobility to 0 near source and mouth/confluence (~2.2 cells).
        var distFromStart = u * totalArcLength;
        var distFromEnd = (1.0 - u) * totalArcLength;
        var endpointTaper = Math.Clamp(Math.Min(distFromStart, distFromEnd) / 2.2, 0.0, 1.0);
        endpointTaper = endpointTaper * endpointTaper * (3.0 - 2.0 * endpointTaper);

        return effectiveMeander * plainness * slopeMobility * endpointTaper;
    }

    private static double MeanderWavelengthCells(double discharge) =>
        Math.Clamp(4.0 + 0.52 * Math.Pow(Math.Max(1.0, discharge), 0.42), 4.6, 18.0);

    private static void ComputeGeometry(List<MapPoint> curve, double[] curvature, double[] normalX, double[] normalY)
    {
        var count = curve.Count;
        curvature[0] = 0.0;
        curvature[count - 1] = 0.0;
        normalX[0] = 0.0;
        normalY[0] = 0.0;
        normalX[count - 1] = 0.0;
        normalY[count - 1] = 0.0;

        for (var i = 1; i < count - 1; i++)
        {
            var prev = curve[i - 1];
            var curr = curve[i];
            var next = curve[i + 1];

            var ax = curr.X - prev.X;
            var ay = curr.Y - prev.Y;
            var bx = next.X - curr.X;
            var by = next.Y - curr.Y;
            var cx = next.X - prev.X;
            var cy = next.Y - prev.Y;

            var la = Math.Sqrt(ax * ax + ay * ay);
            var lb = Math.Sqrt(bx * bx + by * by);
            var lc = Math.Sqrt(cx * cx + cy * cy);

            if (la <= 1e-6 || lb <= 1e-6 || lc <= 1e-6)
            {
                curvature[i] = 0.0;
                normalX[i] = 0.0;
                normalY[i] = 0.0;
                continue;
            }

            // Unit tangent from prev -> next; left normal points toward center of curvature when cross > 0.
            var tx = cx / lc;
            var ty = cy / lc;
            normalX[i] = -ty;
            normalY[i] = tx;

            // Signed Menger curvature: 2 * cross(a, b) / (|a| * |b| * |c|).
            var cross = ax * by - ay * bx;
            curvature[i] = Math.Clamp(2.0 * cross / (la * lb * lc), -1.4, 1.4);
        }
    }

    private static bool ApplyNeckCutoffs(List<MapPoint> curve)
    {
        var anyCut = false;
        var cutoffSq = NeckCutoffDistance * NeckCutoffDistance;
        for (var pass = 0; pass < 4; pass++)
        {
            var cut = false;
            var count = curve.Count;
            if (count < NeckCutoffMinIndexGap + 3)
                break;

            for (var i = 1; i < count - NeckCutoffMinIndexGap - 1; i++)
            {
                var pi = curve[i];
                for (var j = i + NeckCutoffMinIndexGap; j < count - 1; j++)
                {
                    var pj = curve[j];
                    var dx = pj.X - pi.X;
                    var dy = pj.Y - pi.Y;
                    if (dx * dx + dy * dy >= cutoffSq)
                        continue;

                    // Splice out the pinched oxbow loop between i and j.
                    curve.RemoveRange(i + 1, j - i - 1);
                    cut = true;
                    anyCut = true;
                    break;
                }

                if (cut)
                    break;
            }

            if (!cut)
                break;
        }

        return anyCut;
    }

    private static bool NeedsResampling(List<MapPoint> curve, double spacing)
    {
        var minAllowedSq = (spacing * 0.62) * (spacing * 0.62);
        var maxAllowedSq = (spacing * 1.48) * (spacing * 1.48);
        for (var i = 0; i < curve.Count - 1; i++)
        {
            var dx = curve[i + 1].X - curve[i].X;
            var dy = curve[i + 1].Y - curve[i].Y;
            var dSq = dx * dx + dy * dy;
            if (dSq < minAllowedSq || dSq > maxAllowedSq)
                return true;
        }

        return false;
    }

    private void PolishCurve(
        List<MapPoint> curve,
        GridPoint mouthCell,
        MapMask mask,
        WaterBodyTopology topology,
        int[] lakeIds,
        int width,
        int height,
        int passes = 1)
    {
        var count = curve.Count;
        if (count < 3)
            return;

        var temp = new MapPoint[count];
        for (var pass = 0; pass < passes; pass++)
        {
            temp[0] = curve[0];
            temp[count - 1] = curve[count - 1];
            for (var i = 1; i < count - 1; i++)
            {
                var cand = new MapPoint(
                    curve[i - 1].X * 0.22 + curve[i].X * 0.56 + curve[i + 1].X * 0.22,
                    curve[i - 1].Y * 0.22 + curve[i].Y * 0.56 + curve[i + 1].Y * 0.22);
                var allowMouth = i >= count - 3;
                if (IsOnRenderableLandOrMouth(cand, mouthCell, allowMouth, mask, topology, lakeIds, width, height))
                {
                    temp[i] = cand;
                }
                else
                {
                    var half = Lerp(curve[i], cand, 0.5);
                    temp[i] = IsOnRenderableLandOrMouth(half, mouthCell, allowMouth, mask, topology, lakeIds, width, height) ? half : curve[i];
                }
            }

            for (var i = 1; i < count - 1; i++)
                curve[i] = temp[i];
        }
    }

    private static List<MapPoint> ResampleUniform(List<MapPoint> source, double spacing)
    {
        if (source.Count <= 2)
            return source.ToList();

        var totalLength = ComputeArcLength(source);
        if (totalLength <= spacing * 1.5)
            return [source[0], source[^1]];

        var segments = Math.Max(2, (int)Math.Round(totalLength / spacing));
        var step = totalLength / segments;

        var result = new List<MapPoint>(segments + 1) { source[0] };
        var srcIdx = 0;
        var segStartDist = 0.0;
        var segLen = Dist(source[0], source[1]);

        for (var k = 1; k < segments; k++)
        {
            var targetDist = k * step;
            while (srcIdx < source.Count - 2 && segStartDist + segLen < targetDist)
            {
                segStartDist += segLen;
                srcIdx++;
                segLen = Dist(source[srcIdx], source[srcIdx + 1]);
            }

            var t = segLen > 1e-9 ? Math.Clamp((targetDist - segStartDist) / segLen, 0.0, 1.0) : 0.0;
            result.Add(Lerp(source[srcIdx], source[srcIdx + 1], t));
        }

        result.Add(source[^1]);
        return result;
    }

    private static List<MapPoint> ThinNearlyCollinear(List<MapPoint> curve, double maxDeviation, double maxSegmentLength)
    {
        if (curve.Count <= 3)
            return curve;

        var result = new List<MapPoint>(curve.Count) { curve[0] };
        var lastKept = curve[0];
        var maxSegSq = maxSegmentLength * maxSegmentLength;

        for (var i = 1; i < curve.Count - 1; i++)
        {
            var curr = curve[i];
            var next = curve[i + 1];
            var dx = next.X - lastKept.X;
            var dy = next.Y - lastKept.Y;
            var lenSq = dx * dx + dy * dy;

            if (lenSq >= maxSegSq)
            {
                result.Add(curr);
                lastKept = curr;
                continue;
            }

            var dist = PointToSegmentDistance(curr, lastKept, next);
            if (dist >= maxDeviation)
            {
                result.Add(curr);
                lastKept = curr;
            }
        }

        result.Add(curve[^1]);
        return result;
    }

    private List<MapPoint> WrapPolyline(List<MapPoint> unwrapped, int width)
    {
        var result = new List<MapPoint>(unwrapped.Count);
        var isCylindrical = _gridTopology is CylindricalXTopology;

        foreach (var pt in unwrapped)
        {
            var x = pt.X;
            if (isCylindrical)
            {
                x %= width;
                if (x < 0.0)
                    x += width;
            }
            else
            {
                x = Math.Clamp(x, 0.0, width);
            }

            result.Add(new MapPoint(x, pt.Y));
        }

        return result;
    }

    private MapPoint FindNearestPointOnPolyline(MapPoint target, List<MapPoint> parentPoly, int width)
    {
        var best = parentPoly[0];
        var bestDistSq = double.PositiveInfinity;

        for (var i = 0; i < parentPoly.Count - 1; i++)
        {
            var a = parentPoly[i];
            var b = parentPoly[i + 1];
            if (_gridTopology is CylindricalXTopology && Math.Abs(b.X - a.X) > width * 0.5)
                continue;

            // Project target in local wrapped space relative to a.
            var tdx = GridTopologyMath.WrappedDeltaX(_gridTopology, target.X - a.X);
            var tdy = target.Y - a.Y;
            var sdx = b.X - a.X;
            var sdy = b.Y - a.Y;
            var lenSq = sdx * sdx + sdy * sdy;
            var t = lenSq > 1e-9 ? Math.Clamp((tdx * sdx + tdy * sdy) / lenSq, 0.0, 1.0) : 0.0;
            var projX = a.X + sdx * t;
            var projY = a.Y + sdy * t;
            var ex = tdx - sdx * t;
            var ey = tdy - sdy * t;
            var dSq = ex * ex + ey * ey;
            if (dSq < bestDistSq)
            {
                bestDistSq = dSq;
                best = new MapPoint(projX, projY);
            }
        }

        return best;
    }

    private static List<RiverSegment> OrderParentsBeforeChildren(IReadOnlyList<RiverSegment> rivers)
    {
        var byId = rivers.ToDictionary(r => r.Id);
        var depth = new Dictionary<int, int>(rivers.Count);

        int DepthOf(int id, HashSet<int> visiting)
        {
            if (depth.TryGetValue(id, out var cached))
                return cached;
            if (!visiting.Add(id))
                return 0;

            var parentId = byId[id].ParentRiverId;
            var d = parentId.HasValue && byId.ContainsKey(parentId.Value)
                ? 1 + DepthOf(parentId.Value, visiting)
                : 0;
            visiting.Remove(id);
            depth[id] = d;
            return d;
        }

        var visiting = new HashSet<int>();
        foreach (var r in rivers)
            DepthOf(r.Id, visiting);

        return rivers
            .OrderBy(r => depth[r.Id])
            .ThenByDescending(r => r.Discharge)
            .ThenBy(r => r.Id)
            .ToList();
    }

    private bool IsOnRenderableLandOrMouth(
        MapPoint pt,
        GridPoint mouthCell,
        bool allowMouthCell,
        MapMask mask,
        WaterBodyTopology topology,
        int[] lakeIds,
        int width,
        int height)
    {
        if (IsOnRenderableLand(pt, mask, topology, lakeIds, width, height))
            return true;
        if (!allowMouthCell)
            return false;
        if (pt.Y < 0.05 || pt.Y > height - 0.05)
            return false;
        if (_gridTopology is not CylindricalXTopology && (pt.X < 0.05 || pt.X > width - 0.05))
            return false;

        var (cx, cy) = ResolveCellCoords(pt, width, height);
        return cx == mouthCell.X && cy == mouthCell.Y;
    }

    private bool IsOnRenderableLand(
        MapPoint pt,
        MapMask mask,
        WaterBodyTopology topology,
        int[] lakeIds,
        int width,
        int height)
    {
        if (pt.Y < 0.05 || pt.Y > height - 0.05)
            return false;
        if (_gridTopology is not CylindricalXTopology && (pt.X < 0.05 || pt.X > width - 0.05))
            return false;

        var (cx, cy) = ResolveCellCoords(pt, width, height);
        return IsRenderableRiverLand(new GridPoint(cx, cy), mask, topology, lakeIds);
    }

    private double SampleHydroSurface(MapPoint pt, double[] hydroSurface, int width, int height)
    {
        var sx = pt.X - 0.5;
        var sy = Math.Clamp(pt.Y - 0.5, 0.0, height - 1.0001);
        var x0 = (int)Math.Floor(sx);
        var y0 = (int)Math.Floor(sy);
        var tx = sx - x0;
        var ty = sy - y0;
        var x1 = x0 + 1;
        var y1 = Math.Min(y0 + 1, height - 1);

        var ix0 = ResolveX(x0, width);
        var ix1 = ResolveX(x1, width);
        var iy0 = Math.Clamp(y0, 0, height - 1);
        var iy1 = Math.Clamp(y1, 0, height - 1);

        var h00 = hydroSurface[iy0 * width + ix0];
        var h10 = hydroSurface[iy0 * width + ix1];
        var h01 = hydroSurface[iy1 * width + ix0];
        var h11 = hydroSurface[iy1 * width + ix1];

        var top = h00 + (h10 - h00) * tx;
        var bottom = h01 + (h11 - h01) * tx;
        return top + (bottom - top) * ty;
    }

    private (double Gx, double Gy) SampleHydroGradient(MapPoint pt, double[] hydroSurface, int width, int height)
    {
        const double h = 0.5;
        var zx1 = SampleHydroSurface(new MapPoint(pt.X + h, pt.Y), hydroSurface, width, height);
        var zx0 = SampleHydroSurface(new MapPoint(pt.X - h, pt.Y), hydroSurface, width, height);
        var zy1 = SampleHydroSurface(new MapPoint(pt.X, pt.Y + h), hydroSurface, width, height);
        var zy0 = SampleHydroSurface(new MapPoint(pt.X, pt.Y - h), hydroSurface, width, height);
        return ((zx1 - zx0) / (2.0 * h), (zy1 - zy0) / (2.0 * h));
    }

    private (int X, int Y) ResolveCellCoords(MapPoint pt, int width, int height)
    {
        var rawX = (int)Math.Floor(pt.X);
        var rawY = (int)Math.Floor(pt.Y);
        return (ResolveX(rawX, width), Math.Clamp(rawY, 0, height - 1));
    }

    private int ResolveX(int x, int width)
    {
        if (_gridTopology is CylindricalXTopology)
        {
            var m = x % width;
            return m < 0 ? m + width : m;
        }

        return Math.Clamp(x, 0, width - 1);
    }

    private static double ComputeArcLength(List<MapPoint> points)
    {
        var total = 0.0;
        for (var i = 0; i < points.Count - 1; i++)
            total += Dist(points[i], points[i + 1]);
        return total;
    }

    private static double SampleProfile(double[] values, double u)
    {
        if (values.Length == 0)
            return 0.0;
        if (values.Length == 1)
            return values[0];

        var pos = Math.Clamp(u, 0.0, 1.0) * (values.Length - 1);
        var i0 = (int)Math.Floor(pos);
        var i1 = Math.Min(i0 + 1, values.Length - 1);
        var t = pos - i0;
        return values[i0] + (values[i1] - values[i0]) * t;
    }

    private static MapPoint SamplePoint(List<MapPoint> points, double u)
    {
        if (points.Count == 1)
            return points[0];

        var pos = Math.Clamp(u, 0.0, 1.0) * (points.Count - 1);
        var i0 = (int)Math.Floor(pos);
        var i1 = Math.Min(i0 + 1, points.Count - 1);
        var t = pos - i0;
        return Lerp(points[i0], points[i1], t);
    }

    private static double SmoothNoise1D(double x, int seed)
    {
        var i0 = (int)Math.Floor(x);
        var t = x - i0;
        t = t * t * (3.0 - 2.0 * t);
        var a = Hash01(i0, 0, seed);
        var b = Hash01(i0 + 1, 0, seed);
        return a + (b - a) * t;
    }

    private static MapPoint Lerp(MapPoint a, MapPoint b, double t) =>
        new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);

    private static double Dist(MapPoint a, MapPoint b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static double PointToSegmentDistance(MapPoint p, MapPoint a, MapPoint b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var lenSq = dx * dx + dy * dy;
        if (lenSq <= 1e-12)
            return Dist(p, a);

        var t = Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lenSq, 0.0, 1.0);
        var px = a.X + dx * t;
        var py = a.Y + dy * t;
        return Math.Sqrt((p.X - px) * (p.X - px) + (p.Y - py) * (p.Y - py));
    }

    /// <summary>
    /// Lightweight spatial hash of finalized river segments used to prevent
    /// meandering channels from encroaching on neighboring rivers.
    /// </summary>
    internal sealed class RiverClearanceGrid
    {
        private const int BucketSize = 4;

        private readonly int _width;
        private readonly int _height;
        private readonly int _cols;
        private readonly int _rows;
        private readonly IGridTopology _topology;
        private readonly Dictionary<int, List<StoredSegment>> _buckets = [];

        public RiverClearanceGrid(int width, int height, IGridTopology topology)
        {
            _width = width;
            _height = height;
            _cols = Math.Max(1, (width + BucketSize - 1) / BucketSize);
            _rows = Math.Max(1, (height + BucketSize - 1) / BucketSize);
            _topology = topology;
        }

        public void AddRiver(int riverId, IReadOnlyList<MapPoint> polyline)
        {
            var isCylindrical = _topology is CylindricalXTopology;
            for (var i = 0; i < polyline.Count - 1; i++)
            {
                var a = polyline[i];
                var b = polyline[i + 1];
                if (isCylindrical && Math.Abs(b.X - a.X) > _width * 0.5)
                    continue;

                var seg = new StoredSegment(riverId, a, b);
                var minBx = (int)Math.Floor(Math.Min(a.X, b.X) / BucketSize);
                var maxBx = (int)Math.Floor(Math.Max(a.X, b.X) / BucketSize);
                var minBy = Math.Clamp((int)Math.Floor(Math.Min(a.Y, b.Y) / BucketSize), 0, _rows - 1);
                var maxBy = Math.Clamp((int)Math.Floor(Math.Max(a.Y, b.Y) / BucketSize), 0, _rows - 1);

                for (var by = minBy; by <= maxBy; by++)
                {
                    for (var bx = minBx; bx <= maxBx; bx++)
                    {
                        var rbx = ResolveBucketX(bx);
                        var key = by * _cols + rbx;
                        if (!_buckets.TryGetValue(key, out var list))
                        {
                            list = [];
                            _buckets[key] = list;
                        }

                        list.Add(seg);
                    }
                }
            }
        }

        public bool IsTooClose(MapPoint unwrappedPoint, int selfRiverId, int? exemptRiverId, double minDistance)
        {
            var x = unwrappedPoint.X;
            if (_topology is CylindricalXTopology)
            {
                x %= _width;
                if (x < 0.0) x += _width;
            }

            var y = unwrappedPoint.Y;
            var minBx = (int)Math.Floor((x - minDistance) / BucketSize);
            var maxBx = (int)Math.Floor((x + minDistance) / BucketSize);
            var minBy = Math.Clamp((int)Math.Floor((y - minDistance) / BucketSize), 0, _rows - 1);
            var maxBy = Math.Clamp((int)Math.Floor((y + minDistance) / BucketSize), 0, _rows - 1);
            var minDistSq = minDistance * minDistance;
            var query = new MapPoint(x, y);

            for (var by = minBy; by <= maxBy; by++)
            {
                for (var bx = minBx; bx <= maxBx; bx++)
                {
                    var key = by * _cols + ResolveBucketX(bx);
                    if (!_buckets.TryGetValue(key, out var list))
                        continue;

                    foreach (var seg in list)
                    {
                        if (seg.RiverId == selfRiverId || (exemptRiverId.HasValue && seg.RiverId == exemptRiverId.Value))
                            continue;

                        // Compare in local wrapped coordinates around seg.A.
                        var dx = GridTopologyMath.WrappedDeltaX(_topology, query.X - seg.A.X);
                        var localP = new MapPoint(seg.A.X + dx, query.Y);
                        var d = PointToSegmentDistance(localP, seg.A, seg.B);
                        if (d * d < minDistSq)
                            return true;
                    }
                }
            }

            return false;
        }

        private int ResolveBucketX(int bx)
        {
            if (_topology is CylindricalXTopology)
            {
                var m = bx % _cols;
                return m < 0 ? m + _cols : m;
            }

            return Math.Clamp(bx, 0, _cols - 1);
        }

        private readonly record struct StoredSegment(int RiverId, MapPoint A, MapPoint B);
    }
}
