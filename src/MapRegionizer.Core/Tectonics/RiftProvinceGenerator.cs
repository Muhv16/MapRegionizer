using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;

namespace MapRegionizer.Core.Tectonics;

/// <summary>
/// Synthesizes extensional rift provinces in physical kilometers from three geological sources:
/// (1) active <see cref="BoundaryMode.ContinentalRift"/> and <see cref="BoundaryMode.Transtension"/> plate boundaries
/// with crustal-thickness-scaled en-echelon grabens,
/// (2) active <see cref="BoundaryMode.BackArcSpreading"/> boundaries and steep-slab subduction back-arc zones behind
/// <see cref="PlateBoundarySegment.VolcanicArcPoints"/> on <see cref="PlateBoundarySegment.OverridingPlate"/>, and
/// (3) ancient failed rift arms (<see cref="AncientAulacogen"/>) preserved inside continental interiors with decayed
/// shoulders and moderate residual heat flow.
/// </summary>
internal sealed class RiftProvinceGenerator
{
    private const double BackArcMinSlabDipDegrees = 42.0;

    public RiftProvinceMap Generate(
        MapMask mask,
        CrustalArchitectureMap architecture,
        PlateDomainMap plateDomains,
        TectonicHistory history,
        TectonicBoundaryMap boundaries,
        MapSpatialContext? spatialContext,
        TectonicPlateGenerationOptions options,
        int spatialNoiseSeed)
    {
        ArgumentNullException.ThrowIfNull(mask);
        ArgumentNullException.ThrowIfNull(architecture);
        ArgumentNullException.ThrowIfNull(plateDomains);
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(boundaries);
        ArgumentNullException.ThrowIfNull(options);

        var width = mask.Width;
        var height = mask.Height;
        var length = width * height;
        var topology = spatialContext?.GridTopology ?? new CylindricalXTopology(width, height);
        var rows = TectonicSpatialMath.BuildRowMetrics(spatialContext, width, height);
        var totalAreaKm2 = TectonicSpatialMath.ComputeTotalAreaKm2(rows, width);
        var meanCellKm = Math.Max(1e-3, Math.Sqrt(totalAreaKm2 / Math.Max(1, length)));
        var characteristicExtentKm = Math.Max(meanCellKm * 2.0, TectonicSpatialMath.ComputeCharacteristicExtentKm(rows, width));
        var minRunCells = Math.Clamp(Math.Min(width, height) / 20, 2, 4);

        var influence = new double[length];
        var axis = new double[length];
        var graben = new double[length];
        var shoulders = new double[length];
        var heatFlow = new double[length];
        var breakup = new double[length];

        var provinces = new List<RiftProvince>();
        var nextId = 1;
        var activityScale = Math.Clamp(options.Activity, 0.25, 2.0);

        // Source 1: Active continental rift and transtensional plate boundary segments.
        foreach (var segment in boundaries.Segments)
        {
            if (segment.BoundaryMode is not (BoundaryMode.ContinentalRift or BoundaryMode.Transtension))
                continue;

            var runs = ExtractContinentalOrShelfRuns(mask, architecture, segment.Points, topology, minRunCells);
            var kind = segment.BoundaryMode == BoundaryMode.Transtension
                ? RiftProvinceKind.DiffuseExtension
                : RiftProvinceKind.ContinentalRift;

            for (var runIdx = 0; runIdx < runs.Count; runIdx++)
            {
                var run = runs[runIdx];
                var seed = unchecked(spatialNoiseSeed ^ (segment.Id * 4871) ^ (runIdx * 977) ^ 0x31A7);
                var spreadingBoost = segment.SpreadingRate.HasValue
                    ? Math.Clamp(0.75 + segment.SpreadingRate.Value * 0.45, 0.70, 1.25)
                    : 1.0;
                var segActivity = Math.Clamp(segment.Activity * activityScale * spreadingBoost, 0.20, 1.30);
                var meanCrustKm = ComputeMeanPreRiftCrustThicknessKm(architecture, run);
                var cratonResistance = ComputeCratonResistanceFactor(architecture, run, segActivity);
                var effectiveActivity = Math.Clamp(segActivity * cratonResistance, 0.18, 1.25);

                var ageMa = Math.Clamp(
                    1.5 + (1.0 - Math.Min(1.0, effectiveActivity)) * 12.0 + TectonicNoise.Hash01(segment.Id, runIdx, seed) * 14.0,
                    0.5,
                    28.0);
                var baseHalfWidthKm = ComputeActiveHalfWidthKm(kind, meanCrustKm, effectiveActivity, meanCellKm, characteristicExtentKm);
                var meanScore = Math.Clamp(
                    (kind == RiftProvinceKind.ContinentalRift ? 0.72 : 0.62) + effectiveActivity * 0.20,
                    0.42,
                    1.0);

                var builtSegments = BuildEnEchelonSegments(
                    mask,
                    architecture,
                    topology,
                    rows,
                    run,
                    kind,
                    baseHalfWidthKm,
                    effectiveActivity,
                    meanCellKm,
                    characteristicExtentKm,
                    seed);
                if (builtSegments.Count == 0)
                    continue;

                var province = new RiftProvince(
                    nextId++,
                    kind,
                    run,
                    builtSegments.Select(s => s.Record).ToArray(),
                    ageMa,
                    effectiveActivity,
                    meanScore,
                    baseHalfWidthKm / meanCellKm,
                    SourceLineamentId: null,
                    SourceBoundarySegmentId: segment.Id);

                provinces.Add(province);
                StampProvince(
                    mask,
                    plateDomains,
                    restrictedPlate: null,
                    spatialContext,
                    topology,
                    rows,
                    meanCellKm,
                    province,
                    builtSegments,
                    spatialNoiseSeed,
                    influence,
                    axis,
                    graben,
                    shoulders,
                    heatFlow,
                    breakup);
            }
        }

        // Source 2a: Explicit BackArcSpreading boundary segments (if present).
        foreach (var segment in boundaries.Segments)
        {
            if (segment.BoundaryMode != BoundaryMode.BackArcSpreading)
                continue;

            var runs = DeduplicateRuns(segment.Points, minRunCells);
            for (var runIdx = 0; runIdx < runs.Count; runIdx++)
            {
                var run = runs[runIdx];
                var seed = unchecked(spatialNoiseSeed ^ (segment.Id * 5237) ^ (runIdx * 829) ^ 0x32B9);
                var segActivity = Math.Clamp(segment.Activity * activityScale, 0.20, 1.20);
                var ageMa = Math.Clamp(2.0 + TectonicNoise.Hash01(segment.Id, runIdx, seed) * 28.0, 1.0, 35.0);
                var baseHalfWidthKm = ClampPhysicalKm(
                    105.0 + segActivity * 65.0,
                    meanCellKm * 1.4,
                    Math.Min(230.0, characteristicExtentKm * 0.11));
                var meanScore = Math.Clamp(0.56 + segActivity * 0.22, 0.40, 0.92);

                var builtSegments = BuildEnEchelonSegments(
                    mask,
                    architecture,
                    topology,
                    rows,
                    run,
                    RiftProvinceKind.BackArcExtension,
                    baseHalfWidthKm,
                    segActivity,
                    meanCellKm,
                    characteristicExtentKm,
                    seed);
                if (builtSegments.Count == 0)
                    continue;

                var province = new RiftProvince(
                    nextId++,
                    RiftProvinceKind.BackArcExtension,
                    run,
                    builtSegments.Select(s => s.Record).ToArray(),
                    ageMa,
                    segActivity,
                    meanScore,
                    baseHalfWidthKm / meanCellKm,
                    SourceLineamentId: null,
                    SourceBoundarySegmentId: segment.Id);

                provinces.Add(province);
                StampProvince(
                    mask,
                    plateDomains,
                    restrictedPlate: null,
                    spatialContext,
                    topology,
                    rows,
                    meanCellKm,
                    province,
                    builtSegments,
                    spatialNoiseSeed,
                    influence,
                    axis,
                    graben,
                    shoulders,
                    heatFlow,
                    breakup);
            }
        }

        // Source 2b: Steep-slab subduction back-arc extension projected behind VolcanicArcPoints on OverridingPlate.
        foreach (var segment in boundaries.Segments)
        {
            if (segment.BoundaryMode is not (BoundaryMode.OceanOceanSubduction or BoundaryMode.OceanContinentSubduction or BoundaryMode.ObliqueSubduction))
                continue;
            if (segment.OverridingPlate is not { } overridingPlate)
                continue;
            if (segment.VolcanicArcPoints is not { Count: >= 2 } arcPoints || segment.Points.Count < 2)
                continue;

            var slabDip = segment.SlabDipDegrees ?? 38.0;
            if (slabDip < BackArcMinSlabDipDegrees)
                continue;

            var segActivity = Math.Clamp(segment.Activity * activityScale, 0.0, 1.35);
            if (segActivity < 0.25)
                continue;

            var steepness = Math.Clamp((slabDip - BackArcMinSlabDipDegrees) / 30.0, 0.0, 1.0);
            var backArcRuns = BuildBackArcAxes(
                architecture,
                plateDomains,
                topology,
                rows,
                width,
                height,
                segment.Points,
                arcPoints,
                overridingPlate,
                steepness,
                minRunCells);

            for (var runIdx = 0; runIdx < backArcRuns.Count; runIdx++)
            {
                var run = backArcRuns[runIdx];
                var seed = unchecked(spatialNoiseSeed ^ (segment.Id * 5717) ^ (runIdx * 919) ^ 0x33D1);
                var backArcActivity = Math.Clamp(segActivity * (0.48 + steepness * 0.48), 0.22, 1.05);
                var ageMa = Math.Clamp(3.0 + (1.0 - steepness) * 14.0 + TectonicNoise.Hash01(segment.Id, runIdx, seed) * 18.0, 2.0, 38.0);
                var baseHalfWidthKm = ClampPhysicalKm(
                    95.0 + steepness * 85.0 + backArcActivity * 35.0,
                    meanCellKm * 1.4,
                    Math.Min(230.0, characteristicExtentKm * 0.11));
                var meanScore = Math.Clamp(0.50 + steepness * 0.26 + backArcActivity * 0.14, 0.38, 0.90);

                var builtSegments = BuildEnEchelonSegments(
                    mask,
                    architecture,
                    topology,
                    rows,
                    run,
                    RiftProvinceKind.BackArcExtension,
                    baseHalfWidthKm,
                    backArcActivity,
                    meanCellKm,
                    characteristicExtentKm,
                    seed);
                if (builtSegments.Count == 0)
                    continue;

                var province = new RiftProvince(
                    nextId++,
                    RiftProvinceKind.BackArcExtension,
                    run,
                    builtSegments.Select(s => s.Record).ToArray(),
                    ageMa,
                    backArcActivity,
                    meanScore,
                    baseHalfWidthKm / meanCellKm,
                    SourceLineamentId: null,
                    SourceBoundarySegmentId: segment.Id);

                provinces.Add(province);
                StampProvince(
                    mask,
                    plateDomains,
                    restrictedPlate: overridingPlate,
                    spatialContext,
                    topology,
                    rows,
                    meanCellKm,
                    province,
                    builtSegments,
                    spatialNoiseSeed,
                    influence,
                    axis,
                    graben,
                    shoulders,
                    heatFlow,
                    breakup);
            }
        }

        // Source 3: Ancient failed continental rift arms (aulacogens) from TectonicHistory.
        var aulacogenCandidates = ResolveAulacogenCandidates(history);
        foreach (var aulacogen in aulacogenCandidates)
        {
            var runs = ExtractContinentalOrShelfRuns(mask, architecture, aulacogen.Points, topology, minRunCells);
            for (var runIdx = 0; runIdx < runs.Count; runIdx++)
            {
                var run = runs[runIdx];
                var seed = unchecked(spatialNoiseSeed ^ (aulacogen.Id * 6299) ^ (runIdx * 761) ^ 0x34F3);
                var ageMa = Math.Clamp(aulacogen.AgeMa, 80.0, 1500.0);
                var agePreservation = 1.0 / (1.0 + ageMa / 420.0);
                var activity = Math.Clamp(aulacogen.Intensity * (0.45 + 0.45 * agePreservation), 0.18, 0.85);
                var baseHalfWidthKm = ClampPhysicalKm(
                    aulacogen.WidthKm,
                    meanCellKm * 1.15,
                    Math.Min(160.0, characteristicExtentKm * 0.09));
                var meanScore = Math.Clamp(0.46 + aulacogen.Intensity * 0.34, 0.35, 0.85);

                var builtSegments = BuildEnEchelonSegments(
                    mask,
                    architecture,
                    topology,
                    rows,
                    run,
                    RiftProvinceKind.Aulacogen,
                    baseHalfWidthKm,
                    activity,
                    meanCellKm,
                    characteristicExtentKm,
                    seed);
                if (builtSegments.Count == 0)
                    continue;

                var province = new RiftProvince(
                    nextId++,
                    RiftProvinceKind.Aulacogen,
                    run,
                    builtSegments.Select(s => s.Record).ToArray(),
                    ageMa,
                    activity,
                    meanScore,
                    baseHalfWidthKm / meanCellKm,
                    SourceLineamentId: aulacogen.SourceLineamentId,
                    SourceBoundarySegmentId: null);

                provinces.Add(province);
                StampProvince(
                    mask,
                    plateDomains,
                    restrictedPlate: null,
                    spatialContext,
                    topology,
                    rows,
                    meanCellKm,
                    province,
                    builtSegments,
                    spatialNoiseSeed,
                    influence,
                    axis,
                    graben,
                    shoulders,
                    heatFlow,
                    breakup);
            }
        }

        return new RiftProvinceMap(width, height, provinces, influence, axis, graben, shoulders, heatFlow, breakup);
    }

    private static IReadOnlyList<AncientAulacogen> ResolveAulacogenCandidates(TectonicHistory history)
    {
        if (history.Aulacogens is not null)
            return history.Aulacogens;

        // Compatibility fallback only when a synthetic/legacy TectonicHistory does not populate Aulacogens.
        var fallback = new List<AncientAulacogen>();
        var nextId = 1;
        foreach (var lineament in history.Lineaments)
        {
            if (lineament.Kind == TectonicFeatureKind.Rift && lineament.Age >= 80.0 && lineament.Points.Count >= 3)
                fallback.Add(new AncientAulacogen(nextId++, lineament.Points, lineament.Age, 85.0, lineament.Intensity, lineament.Id));
        }

        return fallback;
    }

    private static List<IReadOnlyList<GridPoint>> ExtractContinentalOrShelfRuns(
        MapMask mask,
        CrustalArchitectureMap architecture,
        IReadOnlyList<GridPoint> points,
        IGridTopology topology,
        int minRunCells)
    {
        var runs = new List<IReadOnlyList<GridPoint>>();
        var current = new List<GridPoint>();

        foreach (var point in points)
        {
            var dom = architecture.GetBaseDomain(point);
            var valid = mask.IsLand(point) ||
                        dom is BaseCrustalDomainKind.Craton or BaseCrustalDomainKind.ContinentalMargin or
                        BaseCrustalDomainKind.InlandWater or BaseCrustalDomainKind.ContinentalShelf;

            if (valid)
            {
                if (current.Count > 0)
                {
                    var prev = current[^1];
                    var dx = Math.Abs(GridTopologyMath.WrappedDeltaX(topology, point.X - prev.X));
                    var dy = Math.Abs(point.Y - prev.Y);
                    if (Math.Max(dx, dy) > 3)
                        FlushRun(runs, current, minRunCells);
                }

                if (current.Count == 0 || current[^1] != point)
                    current.Add(point);
            }
            else
            {
                FlushRun(runs, current, minRunCells);
            }
        }

        FlushRun(runs, current, minRunCells);
        return runs;
    }

    private static List<IReadOnlyList<GridPoint>> DeduplicateRuns(IReadOnlyList<GridPoint> points, int minRunCells)
    {
        var dedup = new List<GridPoint>(points.Count);
        foreach (var pt in points)
        {
            if (dedup.Count == 0 || dedup[^1] != pt)
                dedup.Add(pt);
        }

        return dedup.Count >= minRunCells ? [dedup.ToArray()] : [];
    }

    private static List<IReadOnlyList<GridPoint>> BuildBackArcAxes(
        CrustalArchitectureMap architecture,
        PlateDomainMap plateDomains,
        IGridTopology topology,
        CellMetricRow[] rows,
        int width,
        int height,
        IReadOnlyList<GridPoint> trenchPoints,
        IReadOnlyList<GridPoint> arcPoints,
        TectonicPlateId overridingPlate,
        double steepness,
        int minRunCells)
    {
        var count = arcPoints.Count;
        if (count < minRunCells)
            return [];

        var backArcOffsetKm = TectonicNoise.Lerp(110.0, 245.0, steepness);
        var maxOffsetCells = Math.Max(2.5, Math.Min(width, height) * 0.11);
        ReadOnlySpan<double> backtrackFractions = [1.0, 0.75, 0.50];

        // Pass 1: Compute raw away-from-trench unit vectors for each overriding-plate arc point.
        var rawDirX = new double[count];
        var rawDirY = new double[count];
        var validDir = new bool[count];

        for (var i = 0; i < count; i++)
        {
            var arcPt = arcPoints[i];
            if (plateDomains.GetPlate(arcPt) != overridingPlate)
                continue;

            var approxIdx = (int)Math.Round(i * (trenchPoints.Count - 1.0) / Math.Max(1.0, count - 1.0));
            var winStart = Math.Max(0, approxIdx - 8);
            var winEnd = Math.Min(trenchPoints.Count - 1, approxIdx + 8);
            var bestDistSq = double.PositiveInfinity;
            var bestTrench = trenchPoints[Math.Clamp(approxIdx, 0, trenchPoints.Count - 1)];

            for (var t = winStart; t <= winEnd; t++)
            {
                var tp = trenchPoints[t];
                var dtx = GridTopologyMath.WrappedDeltaX(topology, arcPt.X - tp.X) * rows[arcPt.Y].StepXKm;
                var dty = (arcPt.Y - tp.Y) * rows[arcPt.Y].StepYKm;
                var d2 = dtx * dtx + dty * dty;
                if (d2 < bestDistSq)
                {
                    bestDistSq = d2;
                    bestTrench = tp;
                }
            }

            var awayXKm = GridTopologyMath.WrappedDeltaX(topology, arcPt.X - bestTrench.X) * rows[arcPt.Y].StepXKm;
            var awayYKm = (arcPt.Y - bestTrench.Y) * rows[arcPt.Y].StepYKm;
            var awayLen = Math.Sqrt(awayXKm * awayXKm + awayYKm * awayYKm);
            if (awayLen <= 1e-6)
                continue;

            rawDirX[i] = awayXKm / awayLen;
            rawDirY[i] = awayYKm / awayLen;
            validDir[i] = true;
        }

        // Pass 2: Smooth projected back-arc offset vectors along the arc polyline (7-point triangular kernel)
        // so discrete 1-2 cell trench-to-arc quantization never causes perpendicular zig-zags or bristles.
        var projected = new GridPoint?[count];
        for (var i = 0; i < count; i++)
        {
            if (!validDir[i])
                continue;

            var sx = 0.0;
            var sy = 0.0;
            var wSum = 0.0;
            for (var r = -3; r <= 3; r++)
            {
                var j = Math.Clamp(i + r, 0, count - 1);
                if (!validDir[j])
                    continue;
                var w = 4 - Math.Abs(r);
                sx += rawDirX[j] * w;
                sy += rawDirY[j] * w;
                wSum += w;
            }

            var sLen = Math.Sqrt(sx * sx + sy * sy);
            if (wSum <= 0.0 || sLen <= 1e-6)
                continue;

            var dirX = sx / sLen;
            var dirY = sy / sLen;
            var arcPt = arcPoints[i];
            var row = rows[arcPt.Y];
            var rawDx = (dirX * backArcOffsetKm) / Math.Max(1e-3, row.StepXKm);
            var rawDy = (dirY * backArcOffsetKm) / Math.Max(1e-3, row.StepYKm);
            var rawCells = Math.Sqrt(rawDx * rawDx + rawDy * rawDy);
            var clampedCells = Math.Clamp(rawCells, 1.2, maxOffsetCells);
            var scale = rawCells > 1e-6 ? clampedCells / rawCells : 1.0;

            foreach (var frac in backtrackFractions)
            {
                var stepX = (int)Math.Round(rawDx * scale * frac);
                var stepY = (int)Math.Round(rawDy * scale * frac);
                if (!topology.TryResolve(arcPt, stepX, stepY, out var candidate))
                    continue;
                if (plateDomains.GetPlate(candidate) != overridingPlate)
                    continue;

                // Rigid deep cratonic interiors resist back-arc spreading.
                if (architecture.GetCratonId(candidate) > 0 && architecture.GetDistanceToWaterKm(candidate) > 420.0)
                    continue;

                projected[i] = candidate;
                break;
            }
        }

        // Pass 3: Split projected points into spatially continuous raw chains, then smooth unwrapped coordinates
        // along each chain so the resulting back-arc axis runs smoothly parallel to the volcanic arc.
        var rawRuns = new List<List<GridPoint>>();
        var rawCurrent = new List<GridPoint>();
        for (var i = 0; i < count; i++)
        {
            if (projected[i] is { } cell)
            {
                if (rawCurrent.Count > 0)
                {
                    var prev = rawCurrent[^1];
                    var jumpX = Math.Abs(GridTopologyMath.WrappedDeltaX(topology, cell.X - prev.X));
                    var jumpY = Math.Abs(cell.Y - prev.Y);
                    if (Math.Max(jumpX, jumpY) > 4)
                    {
                        if (rawCurrent.Count >= minRunCells)
                            rawRuns.Add(rawCurrent);
                        rawCurrent = [];
                    }
                }

                if (rawCurrent.Count == 0 || rawCurrent[^1] != cell)
                    rawCurrent.Add(cell);
            }
            else if (rawCurrent.Count > 0)
            {
                if (rawCurrent.Count >= minRunCells)
                    rawRuns.Add(rawCurrent);
                rawCurrent = [];
            }
        }

        if (rawCurrent.Count >= minRunCells)
            rawRuns.Add(rawCurrent);

        var runs = new List<IReadOnlyList<GridPoint>>();
        foreach (var rawRun in rawRuns)
        {
            var n = rawRun.Count;
            var ux = new double[n];
            var uy = new double[n];
            ux[0] = rawRun[0].X;
            uy[0] = rawRun[0].Y;
            for (var i = 1; i < n; i++)
            {
                ux[i] = ux[i - 1] + GridTopologyMath.WrappedDeltaX(topology, rawRun[i].X - rawRun[i - 1].X);
                uy[i] = rawRun[i].Y;
            }

            var current = new List<GridPoint>(n);
            for (var i = 0; i < n; i++)
            {
                var sumX = 0.0;
                var sumY = 0.0;
                var wSum = 0.0;
                for (var r = -2; r <= 2; r++)
                {
                    var j = Math.Clamp(i + r, 0, n - 1);
                    var w = 3 - Math.Abs(r);
                    sumX += ux[j] * w;
                    sumY += uy[j] * w;
                    wSum += w;
                }

                var sx = (int)Math.Round(sumX / wSum);
                var sy = Math.Clamp((int)Math.Round(sumY / wSum), 0, height - 1);
                var normX = topology is CylindricalXTopology
                    ? GridTopologyMath.NormalizeX(topology, sx)
                    : Math.Clamp(sx, 0, width - 1);
                var smoothedCell = new GridPoint(normX, sy);
                if (plateDomains.GetPlate(smoothedCell) != overridingPlate)
                    smoothedCell = rawRun[i];

                if (current.Count > 0)
                {
                    var prev = current[^1];
                    if (prev == smoothedCell)
                        continue;

                    // Drop tiny 1-2 cell backward zig-zags so en-echelon segments never fold back on themselves.
                    if (current.Count >= 2)
                    {
                        var anchor = current[Math.Max(0, current.Count - 4)];
                        var trendX = GridTopologyMath.WrappedDeltaX(topology, prev.X - anchor.X);
                        var trendY = prev.Y - anchor.Y;
                        var stepX = GridTopologyMath.WrappedDeltaX(topology, smoothedCell.X - prev.X);
                        var stepY = smoothedCell.Y - prev.Y;
                        if (trendX * stepX + trendY * stepY < 0 && Math.Max(Math.Abs(stepX), Math.Abs(stepY)) <= 2)
                            continue;
                    }
                }

                current.Add(smoothedCell);
            }

            FlushRun(runs, current, minRunCells);
        }

        return runs;
    }

    private static double ComputeMeanPreRiftCrustThicknessKm(CrustalArchitectureMap architecture, IReadOnlyList<GridPoint> run)
    {
        var sum = 0.0;
        for (var i = 0; i < run.Count; i++)
            sum += EstimatePreRiftCrustThicknessKm(architecture, run[i]);
        return run.Count == 0 ? 36.0 : sum / run.Count;
    }

    private static double EstimatePreRiftCrustThicknessKm(CrustalArchitectureMap architecture, GridPoint point)
    {
        return architecture.GetBaseDomain(point) switch
        {
            BaseCrustalDomainKind.Craton => 43.0,
            BaseCrustalDomainKind.ContinentalMargin => 36.0,
            BaseCrustalDomainKind.InlandWater => 35.0,
            BaseCrustalDomainKind.ContinentalShelf => 28.0,
            BaseCrustalDomainKind.ContinentalSlope => 20.0,
            _ => 14.0
        };
    }

    private static double ComputeCratonResistanceFactor(CrustalArchitectureMap architecture, IReadOnlyList<GridPoint> run, double activity)
    {
        if (run.Count == 0)
            return 1.0;

        var cratonCells = 0;
        for (var i = 0; i < run.Count; i++)
        {
            if (architecture.GetCratonId(run[i]) > 0)
                cratonCells++;
        }

        var cratonFraction = cratonCells / (double)run.Count;
        // Thick cold cratons modestly dampen weak extension, while strong plate divergence breaks through.
        var dampening = Math.Clamp(0.28 - Math.Max(0.0, activity - 0.6) * 0.25, 0.05, 0.28);
        return 1.0 - cratonFraction * dampening;
    }

    private static double ComputeActiveHalfWidthKm(
        RiftProvinceKind kind,
        double meanCrustThicknessKm,
        double activity,
        double meanCellKm,
        double characteristicExtentKm)
    {
        if (kind == RiftProvinceKind.DiffuseExtension)
        {
            var desired = meanCrustThicknessKm * (2.05 + activity * 0.95);
            return ClampPhysicalKm(desired, meanCellKm * 1.35, Math.Min(185.0, characteristicExtentKm * 0.10));
        }

        // Classic continental rift valley + border shoulders scale physically with crustal thickness (~50..125 km half-width).
        var riftDesired = meanCrustThicknessKm * (1.45 + activity * 0.72);
        return ClampPhysicalKm(riftDesired, meanCellKm * 1.15, Math.Min(135.0, characteristicExtentKm * 0.08));
    }

    private static List<PhysicalRiftSegment> BuildEnEchelonSegments(
        MapMask mask,
        CrustalArchitectureMap architecture,
        IGridTopology topology,
        CellMetricRow[] rows,
        IReadOnlyList<GridPoint> run,
        RiftProvinceKind kind,
        double baseHalfWidthKm,
        double activity,
        double meanCellKm,
        double characteristicExtentKm,
        int seed)
    {
        var result = new List<PhysicalRiftSegment>();
        if (run.Count == 0)
            return result;

        // Precompute cumulative physical arc length in km along the ordered axis.
        var arcKm = new double[run.Count];
        for (var i = 1; i < run.Count; i++)
        {
            var prev = run[i - 1];
            var cur = run[i];
            var dx = GridTopologyMath.WrappedDeltaX(topology, cur.X - prev.X);
            var dy = cur.Y - prev.Y;
            var stepX = 0.5 * (rows[prev.Y].StepXKm + rows[cur.Y].StepXKm);
            var stepY = 0.5 * (rows[prev.Y].StepYKm + rows[cur.Y].StepYKm);
            arcKm[i] = arcKm[i - 1] + Math.Sqrt(dx * dx * stepX * stepX + dy * dy * stepY * stepY);
        }

        var totalLengthKm = arcKm[^1];
        var cursorIdx = 0;
        var segmentOrdinal = 0;

        while (cursorIdx < run.Count)
        {
            var point = run[cursorIdx];
            var localCrustKm = Math.Max(22.0, EstimatePreRiftCrustThicknessKm(architecture, point));
            var hLen = TectonicNoise.Hash01(point.X, point.Y, unchecked(seed + segmentOrdinal * 131 + 17));
            var hWid = TectonicNoise.Hash01(point.X, point.Y, unchecked(seed + segmentOrdinal * 137 + 29));
            var hOff = TectonicNoise.Hash01(point.X, point.Y, unchecked(seed + segmentOrdinal * 149 + 41));
            var hAng = TectonicNoise.Hash01(point.X, point.Y, unchecked(seed + segmentOrdinal * 157 + 53));
            var hStr = TectonicNoise.Hash01(point.X, point.Y, unchecked(seed + segmentOrdinal * 163 + 67));
            var hBr = TectonicNoise.Hash01(point.X, point.Y, unchecked(seed + segmentOrdinal * 173 + 79));

            var (lengthKm, halfWidthKm, maxObliquityDeg, lateralFactor, branchChance) = kind switch
            {
                RiftProvinceKind.BackArcExtension => (
                    ClampPhysicalKm(Math.Max(220.0 + hLen * 220.0, baseHalfWidthKm * 2.4), meanCellKm * 2.6, Math.Min(520.0, characteristicExtentKm * 0.22)),
                    ClampPhysicalKm(baseHalfWidthKm * (0.72 + hWid * 0.36), meanCellKm * 1.25, Math.Min(175.0, characteristicExtentKm * 0.09)),
                    10.0,
                    0.20,
                    0.04),
                RiftProvinceKind.DiffuseExtension => (
                    ClampPhysicalKm(localCrustKm * (3.6 + hLen * 2.5), meanCellKm * 1.8, Math.Min(310.0, characteristicExtentKm * 0.14)),
                    ClampPhysicalKm(baseHalfWidthKm * (0.75 + hWid * 0.58), meanCellKm * 1.25, Math.Min(210.0, characteristicExtentKm * 0.11)),
                    30.0,
                    0.55,
                    0.22),
                RiftProvinceKind.Aulacogen => (
                    ClampPhysicalKm(baseHalfWidthKm * (2.5 + hLen * 1.5), meanCellKm * 1.8, Math.Min(340.0, characteristicExtentKm * 0.15)),
                    ClampPhysicalKm(baseHalfWidthKm * (0.80 + hWid * 0.40), meanCellKm * 1.15, Math.Min(175.0, characteristicExtentKm * 0.095)),
                    16.0,
                    0.30,
                    0.12),
                _ => (
                    ClampPhysicalKm(localCrustKm * (4.1 + hLen * 2.7), meanCellKm * 2.0, Math.Min(360.0, characteristicExtentKm * 0.16)),
                    ClampPhysicalKm(baseHalfWidthKm * (0.78 + hWid * 0.48), meanCellKm * 1.15, Math.Min(155.0, characteristicExtentKm * 0.09)),
                    22.0,
                    0.42,
                    0.18)
            };

            // Ensure every rift segment is elongated along strike rather than wider across strike.
            lengthKm = Math.Max(lengthKm, halfWidthKm * 2.1);

            // Center the segment halfway along its physical span when possible.
            var midArcKm = arcKm[cursorIdx] + Math.Min(lengthKm * 0.5, Math.Max(0.0, totalLengthKm - arcKm[cursorIdx]) * 0.5);
            var centerIdx = FindArcIndex(arcKm, cursorIdx, midArcKm);
            var centerAnchor = run[centerIdx];

            var tangent = ComputePhysicalTangent(run, centerIdx, topology, rows);
            var normal = new GridVector(-tangent.Y, tangent.X);

            // Natural en-echelon strike obliquity and step-over offset (bounded on coarse grids so troughs stay continuous).
            var sideSign = (segmentOrdinal & 1) == 0 ? 1.0 : -1.0;
            var coarseDamp = Math.Clamp((halfWidthKm - meanCellKm * 0.9) / Math.Max(1e-3, meanCellKm * 0.9), 0.30, 1.0);
            var offsetKm = (sideSign * 0.30 + (hOff * 2.0 - 1.0) * 0.50) * halfWidthKm * lateralFactor * coarseDamp;
            var obliquityRad = ((hAng * 2.0 - 1.0) * maxObliquityDeg) * (Math.PI / 180.0);
            var direction = Normalize(Rotate(tangent, obliquityRad));
            var center = OffsetPhysicalPoint(mask, topology, rows, centerAnchor, normal.X * offsetKm, normal.Y * offsetKm);
            var strength = Math.Clamp(activity * (0.72 + hStr * 0.42), 0.14, 1.25);

            var localStepKm = Math.Max(1e-3, Math.Sqrt(rows[center.Y].AreaKm2));
            var mainRecord = new RiftProvinceSegment(
                center,
                direction,
                lengthKm / localStepKm,
                halfWidthKm / localStepKm,
                strength,
                IsFailedArm: false);
            result.Add(new PhysicalRiftSegment(mainRecord, lengthKm, halfWidthKm));

            // Optional short splay / failed-arm branch off the main graben.
            if (hBr < branchChance)
            {
                var branchSide = TectonicNoise.Hash01(point.X, point.Y, unchecked(seed + segmentOrdinal * 181 + 83)) < 0.5 ? -1.0 : 1.0;
                var branchAngle = branchSide * (0.62 + TectonicNoise.Hash01(point.X, point.Y, unchecked(seed + segmentOrdinal * 191 + 89)) * 0.52);
                var branchDir = Normalize(Rotate(direction, branchAngle));
                var branchLenKm = Math.Max(meanCellKm * 1.4, lengthKm * 0.48);
                var branchHalfWidthKm = Math.Max(meanCellKm * 0.9, halfWidthKm * 0.62);
                var branchShiftKm = halfWidthKm * 0.85;
                var branchCenter = OffsetPhysicalPoint(mask, topology, rows, center, branchDir.X * branchShiftKm, branchDir.Y * branchShiftKm);
                var branchStepKm = Math.Max(1e-3, Math.Sqrt(rows[branchCenter.Y].AreaKm2));
                var branchRecord = new RiftProvinceSegment(
                    branchCenter,
                    branchDir,
                    branchLenKm / branchStepKm,
                    branchHalfWidthKm / branchStepKm,
                    strength * 0.54,
                    IsFailedArm: true);
                result.Add(new PhysicalRiftSegment(branchRecord, branchLenKm, branchHalfWidthKm));
            }

            // Advance along the axis so adjacent segments overlap smoothly en-echelon without notched comb gaps.
            var advanceFactor = kind == RiftProvinceKind.BackArcExtension ? 0.56 : 0.70;
            var gapKm = kind == RiftProvinceKind.BackArcExtension
                ? 0.0
                : halfWidthKm * (0.14 + TectonicNoise.Hash01(point.X, point.Y, unchecked(seed + segmentOrdinal * 197 + 97)) * 0.22);
            var targetNextArcKm = arcKm[cursorIdx] + Math.Max(meanCellKm * 1.6, lengthKm * advanceFactor + gapKm);
            var nextIdx = FindArcIndex(arcKm, cursorIdx + 1, targetNextArcKm);
            if (nextIdx <= cursorIdx)
                nextIdx = cursorIdx + 1;
            if (nextIdx >= run.Count - 1 && arcKm[^1] - arcKm[cursorIdx] <= lengthKm * 0.95)
                break;

            cursorIdx = nextIdx;
            segmentOrdinal++;
        }

        return result;
    }

    private static void StampProvince(
        MapMask mask,
        PlateDomainMap plateDomains,
        TectonicPlateId? restrictedPlate,
        MapSpatialContext? spatialContext,
        IGridTopology topology,
        CellMetricRow[] rows,
        double meanCellKm,
        RiftProvince province,
        List<PhysicalRiftSegment> segments,
        int spatialNoiseSeed,
        double[] riftInfluence,
        double[] riftAxis,
        double[] grabenMask,
        double[] shoulderUpliftMask,
        double[] heatFlowMask,
        double[] breakupMask)
    {
        PhysicalRiftSegment? previousMain = null;

        for (var i = 0; i < segments.Count; i++)
        {
            var seg = segments[i];
            StampSegment(
                mask,
                plateDomains,
                restrictedPlate,
                spatialContext,
                topology,
                rows,
                meanCellKm,
                province,
                seg,
                spatialNoiseSeed,
                riftInfluence,
                riftAxis,
                grabenMask,
                shoulderUpliftMask,
                heatFlowMask,
                breakupMask);

            if (seg.Record.IsFailedArm)
                continue;

            if (previousMain is { } prev)
            {
                StampTransferZone(
                    mask,
                    plateDomains,
                    restrictedPlate,
                    spatialContext,
                    topology,
                    rows,
                    meanCellKm,
                    province,
                    prev,
                    seg,
                    spatialNoiseSeed,
                    riftInfluence,
                    grabenMask,
                    heatFlowMask,
                    breakupMask);
            }

            previousMain = seg;
        }
    }

    private static void StampSegment(
        MapMask mask,
        PlateDomainMap plateDomains,
        TectonicPlateId? restrictedPlate,
        MapSpatialContext? spatialContext,
        IGridTopology topology,
        CellMetricRow[] rows,
        double meanCellKm,
        RiftProvince province,
        PhysicalRiftSegment segment,
        int spatialNoiseSeed,
        double[] riftInfluence,
        double[] riftAxis,
        double[] grabenMask,
        double[] shoulderUpliftMask,
        double[] heatFlowMask,
        double[] breakupMask)
    {
        var width = mask.Width;
        var height = mask.Height;
        var rec = segment.Record;
        var halfLengthKm = Math.Max(meanCellKm, segment.LengthKm * 0.5);
        var halfWidthKm = Math.Max(meanCellKm, segment.HalfWidthKm);
        var kind = province.Kind;

        // Age-dependent thermal and shoulder decay for ancient failed rifts (aulacogens).
        var aulacogenDecay = kind == RiftProvinceKind.Aulacogen
            ? 1.0 / (1.0 + Math.Max(0.0, province.Age) / 380.0)
            : 1.0;

        var heatHalfWidthKm = halfWidthKm * (kind == RiftProvinceKind.BackArcExtension ? 1.40 : kind == RiftProvinceKind.Aulacogen ? 1.45 : 1.75);
        var heatHalfLengthKm = Math.Max(halfLengthKm * 1.18, heatHalfWidthKm * 1.05);
        var grabenHalfWidthKm = Math.Max(
            meanCellKm * 0.85,
            halfWidthKm * (kind == RiftProvinceKind.BackArcExtension ? 0.62 : kind == RiftProvinceKind.Aulacogen ? 0.56 : 0.48));
        var heatStrength = kind switch
        {
            RiftProvinceKind.BackArcExtension => 0.78,
            RiftProvinceKind.Aulacogen => 0.22 + 0.24 * aulacogenDecay,
            RiftProvinceKind.DiffuseExtension => 0.76,
            _ => 0.92
        };
        var grabenStrength = kind switch
        {
            RiftProvinceKind.BackArcExtension => 0.30,
            RiftProvinceKind.Aulacogen => rec.IsFailedArm ? 0.30 : 0.55,
            RiftProvinceKind.DiffuseExtension => rec.IsFailedArm ? 0.40 : 0.72,
            _ => rec.IsFailedArm ? 0.45 : 0.95
        };
        var shoulderStrength = kind switch
        {
            RiftProvinceKind.BackArcExtension => 0.22,
            RiftProvinceKind.Aulacogen => 0.14 * aulacogenDecay,
            RiftProvinceKind.DiffuseExtension => 0.48,
            _ => 0.80
        };
        var breakupStrength = kind == RiftProvinceKind.Aulacogen ? 0.18 : 1.0;

        var maxReachKm = Math.Max(heatHalfLengthKm, heatHalfWidthKm) * 1.08;
        var centerRow = rows[rec.Center.Y];
        var radiusY = Math.Clamp((int)Math.Ceiling(maxReachKm / Math.Max(1e-3, centerRow.StepYKm)), 1, Math.Max(2, height / 3));
        var radiusX = Math.Clamp((int)Math.Ceiling(maxReachKm / Math.Max(meanCellKm * 0.25, centerRow.StepXKm)), 1, Math.Max(2, width / 3));
        var normal = new GridVector(-rec.Direction.Y, rec.Direction.X);
        var patchWavelengthKm = Math.Max(meanCellKm * 3.5, halfWidthKm * 1.8);
        var patchSeed = unchecked(spatialNoiseSeed ^ (province.Id * 7919) ^ 0x41B3);

        for (var dy = -radiusY; dy <= radiusY; dy++)
        {
            for (var dx = -radiusX; dx <= radiusX; dx++)
            {
                if (!topology.TryResolve(rec.Center, dx, dy, out var point))
                    continue;
                if (restrictedPlate is { } plate && plateDomains.GetPlate(point) != plate)
                    continue;

                var rowMetric = rows[point.Y];
                var dxKm = dx * 0.5 * (centerRow.StepXKm + rowMetric.StepXKm);
                var dyKm = dy * 0.5 * (centerRow.StepYKm + rowMetric.StepYKm);
                var alongKm = dxKm * rec.Direction.X + dyKm * rec.Direction.Y;
                var acrossKm = dxKm * normal.X + dyKm * normal.Y;

                var axial = SmoothFalloff(Math.Abs(alongKm) / halfLengthKm);
                var cross = SmoothFalloff(Math.Abs(acrossKm) / halfWidthKm);
                var heatNormDist = Math.Sqrt(
                    (alongKm / heatHalfLengthKm) * (alongKm / heatHalfLengthKm) +
                    (acrossKm / heatHalfWidthKm) * (acrossKm / heatHalfWidthKm));
                var broadFalloff = SmoothFalloff(heatNormDist);
                if (broadFalloff <= 0.0 && (axial <= 0.0 || cross <= 0.0))
                    continue;

                var index = point.Y * width + point.X;
                var patchNoise = TectonicNoise.SamplePhysicalField(
                    spatialContext,
                    topology,
                    rows,
                    width,
                    height,
                    point.X,
                    point.Y,
                    patchWavelengthKm,
                    patchSeed,
                    octaves: 2);
                var localGate = patchNoise < 0.20 ? 0.58 + patchNoise * 1.15 : 0.78 + patchNoise * 0.28;
                var localInfluence = axial * cross * rec.Strength * localGate;
                var broadInfluence = broadFalloff * rec.Strength * (0.76 + patchNoise * 0.28);

                var centerTrough = SmoothFalloff(Math.Abs(acrossKm) / grabenHalfWidthKm);
                var shoulderPeakKm = halfWidthKm * 0.86;
                var shoulderBandKm = Math.Max(halfWidthKm * 0.46, meanCellKm * 0.72);
                var shoulderProfile = SmoothFalloff(Math.Abs(Math.Abs(acrossKm) - shoulderPeakKm) / shoulderBandKm) * axial * rec.Strength * (rec.IsFailedArm ? 0.45 : 1.0);

                riftInfluence[index] = Math.Max(riftInfluence[index], Math.Max(localInfluence, broadInfluence * 0.42));
                grabenMask[index] = Math.Max(grabenMask[index], localInfluence * centerTrough * grabenStrength);
                shoulderUpliftMask[index] = Math.Max(shoulderUpliftMask[index], shoulderProfile * shoulderStrength);
                heatFlowMask[index] = Math.Max(heatFlowMask[index], broadInfluence * heatStrength);
                breakupMask[index] = Math.Max(breakupMask[index], localInfluence * breakupStrength * Math.Clamp(0.32 - patchNoise, 0.0, 0.32) / 0.32);

                if (Math.Abs(acrossKm) <= Math.Max(meanCellKm * 0.75, halfWidthKm * 0.16) && Math.Abs(alongKm) <= halfLengthKm)
                    riftAxis[index] = Math.Max(riftAxis[index], axial * rec.Strength);
            }
        }
    }

    private static void StampTransferZone(
        MapMask mask,
        PlateDomainMap plateDomains,
        TectonicPlateId? restrictedPlate,
        MapSpatialContext? spatialContext,
        IGridTopology topology,
        CellMetricRow[] rows,
        double meanCellKm,
        RiftProvince province,
        PhysicalRiftSegment first,
        PhysicalRiftSegment second,
        int spatialNoiseSeed,
        double[] riftInfluence,
        double[] grabenMask,
        double[] heatFlowMask,
        double[] breakupMask)
    {
        var width = mask.Width;
        var height = mask.Height;
        var c1 = first.Record.Center;
        var c2 = second.Record.Center;
        var dxCells = GridTopologyMath.WrappedDeltaX(topology, c2.X - c1.X);
        var dyCells = c2.Y - c1.Y;
        var avgStepX = 0.5 * (rows[c1.Y].StepXKm + rows[c2.Y].StepXKm);
        var avgStepY = 0.5 * (rows[c1.Y].StepYKm + rows[c2.Y].StepYKm);
        var dxKm = dxCells * avgStepX;
        var dyKm = dyCells * avgStepY;
        var distKm = Math.Sqrt(dxKm * dxKm + dyKm * dyKm);
        var maxLinkKm = Math.Max(first.LengthKm, second.LengthKm) * 1.45;
        if (distKm <= meanCellKm || distKm > maxLinkKm)
            return;

        var dir = new GridVector(dxKm / distKm, dyKm / distKm);
        var normal = new GridVector(-dir.Y, dir.X);
        var midCenter = OffsetPhysicalPoint(mask, topology, rows, c1, dxKm * 0.5, dyKm * 0.5);
        var halfLengthKm = Math.Max(meanCellKm, distKm * 0.55);
        var halfWidthKm = Math.Max(meanCellKm * 0.95, Math.Min(first.HalfWidthKm, second.HalfWidthKm) * 0.65);
        var transferStrength = Math.Min(first.Record.Strength, second.Record.Strength) * (province.Kind switch
        {
            RiftProvinceKind.BackArcExtension => 0.34,
            RiftProvinceKind.Aulacogen => 0.36,
            _ => 0.56
        });

        var maxReachKm = Math.Max(halfLengthKm, halfWidthKm) * 1.15;
        var midRow = rows[midCenter.Y];
        var radiusY = Math.Clamp((int)Math.Ceiling(maxReachKm / Math.Max(1e-3, midRow.StepYKm)), 1, Math.Max(2, height / 4));
        var radiusX = Math.Clamp((int)Math.Ceiling(maxReachKm / Math.Max(meanCellKm * 0.25, midRow.StepXKm)), 1, Math.Max(2, width / 4));
        var noiseSeed = unchecked(spatialNoiseSeed ^ (province.Id * 8291) ^ 0x42C7);

        for (var dy = -radiusY; dy <= radiusY; dy++)
        {
            for (var dx = -radiusX; dx <= radiusX; dx++)
            {
                if (!topology.TryResolve(midCenter, dx, dy, out var point))
                    continue;
                if (restrictedPlate is { } plate && plateDomains.GetPlate(point) != plate)
                    continue;

                var rowMetric = rows[point.Y];
                var localDxKm = dx * 0.5 * (midRow.StepXKm + rowMetric.StepXKm);
                var localDyKm = dy * 0.5 * (midRow.StepYKm + rowMetric.StepYKm);
                var alongKm = localDxKm * dir.X + localDyKm * dir.Y;
                var acrossKm = localDxKm * normal.X + localDyKm * normal.Y;
                var falloff = SmoothFalloff(Math.Abs(alongKm) / halfLengthKm) * SmoothFalloff(Math.Abs(acrossKm) / halfWidthKm);
                if (falloff <= 0.0)
                    continue;

                var value = falloff * transferStrength;
                var index = point.Y * width + point.X;
                var noise = TectonicNoise.SamplePhysicalField(
                    spatialContext,
                    topology,
                    rows,
                    width,
                    height,
                    point.X,
                    point.Y,
                    Math.Max(meanCellKm * 4.0, halfWidthKm * 2.0),
                    noiseSeed,
                    octaves: 2);

                riftInfluence[index] = Math.Max(riftInfluence[index], value * 0.60);
                grabenMask[index] = Math.Max(grabenMask[index], value * (province.Kind == RiftProvinceKind.BackArcExtension ? 0.22 : 0.52));
                heatFlowMask[index] = Math.Max(heatFlowMask[index], value * (province.Kind == RiftProvinceKind.Aulacogen ? 0.26 : 0.62));
                breakupMask[index] = Math.Max(breakupMask[index], value * (province.Kind == RiftProvinceKind.Aulacogen ? 0.14 : 0.42 + noise * 0.28));
            }
        }
    }

    private static int FindArcIndex(double[] arcKm, int startIdx, double targetKm)
    {
        for (var i = Math.Min(startIdx, arcKm.Length - 1); i < arcKm.Length; i++)
        {
            if (arcKm[i] >= targetKm)
                return i;
        }

        return arcKm.Length - 1;
    }

    private static GridVector ComputePhysicalTangent(
        IReadOnlyList<GridPoint> points,
        int index,
        IGridTopology topology,
        CellMetricRow[] rows)
    {
        if (points.Count < 2)
            return new GridVector(1.0, 0.0);

        var halfSpan = Math.Clamp(points.Count / 5, 2, 6);
        var prev = points[Math.Max(0, index - halfSpan)];
        var next = points[Math.Min(points.Count - 1, index + halfSpan)];
        if (prev == next)
        {
            prev = points[Math.Max(0, index - 1)];
            next = points[Math.Min(points.Count - 1, index + 1)];
        }

        var dxCells = GridTopologyMath.WrappedDeltaX(topology, next.X - prev.X);
        var dyCells = next.Y - prev.Y;
        var stepX = 0.5 * (rows[prev.Y].StepXKm + rows[next.Y].StepXKm);
        var stepY = 0.5 * (rows[prev.Y].StepYKm + rows[next.Y].StepYKm);
        return Normalize(new GridVector(dxCells * stepX, dyCells * stepY));
    }

    private static GridPoint OffsetPhysicalPoint(
        MapMask mask,
        IGridTopology topology,
        CellMetricRow[] rows,
        GridPoint origin,
        double offsetXKm,
        double offsetYKm)
    {
        var row = rows[origin.Y];
        var dx = (int)Math.Round(offsetXKm / Math.Max(1e-3, row.StepXKm));
        var dy = (int)Math.Round(offsetYKm / Math.Max(1e-3, row.StepYKm));
        if (topology.TryResolve(origin, dx, dy, out var resolved))
            return resolved;

        var clampedY = Math.Clamp(origin.Y + dy, 0, mask.Height - 1);
        var clampedX = topology is CylindricalXTopology
            ? GridTopologyMath.NormalizeX(topology, origin.X + dx)
            : Math.Clamp(origin.X + dx, 0, mask.Width - 1);
        return new GridPoint(clampedX, clampedY);
    }

    private static void FlushRun(List<IReadOnlyList<GridPoint>> runs, List<GridPoint> current, int minRunCells)
    {
        if (current.Count >= minRunCells)
            runs.Add(current.ToArray());
        current.Clear();
    }

    private static double ClampPhysicalKm(double desiredKm, double minKm, double maxKm)
    {
        var effectiveMax = Math.Max(minKm, maxKm);
        return Math.Clamp(desiredKm, minKm, effectiveMax);
    }

    private static double SmoothFalloff(double normalizedDistance) =>
        TectonicNoise.SmoothStep(1.0 - Math.Clamp(normalizedDistance, 0.0, 1.0));

    private static GridVector Rotate(GridVector vector, double radians)
    {
        var cos = Math.Cos(radians);
        var sin = Math.Sin(radians);
        return new GridVector(vector.X * cos - vector.Y * sin, vector.X * sin + vector.Y * cos);
    }

    private static GridVector Normalize(GridVector vector)
    {
        var length = Math.Sqrt(vector.X * vector.X + vector.Y * vector.Y);
        return length <= 1e-9 ? new GridVector(1.0, 0.0) : new GridVector(vector.X / length, vector.Y / length);
    }

    private readonly record struct PhysicalRiftSegment(RiftProvinceSegment Record, double LengthKm, double HalfWidthKm);
}
