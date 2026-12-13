using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;

namespace MapRegionizer.Core.Tectonics;

/// <summary>Shared chronological helpers mapping geological ages to orogenic epochs and erosional exhumation depths.</summary>
internal static class TectonicChronology
{
    internal static OrogenicEpoch EpochFromAge(double ageMa)
    {
        if (!double.IsFinite(ageMa) || ageMa < 0.0)
            return OrogenicEpoch.None;
        if (ageMa <= 66.0)
            return OrogenicEpoch.Alpine;
        if (ageMa <= 250.0)
            return OrogenicEpoch.Mesozoic;
        if (ageMa <= 400.0)
            return OrogenicEpoch.Hercynian;
        if (ageMa <= 540.0)
            return OrogenicEpoch.Caledonian;
        if (ageMa <= 1000.0)
            return OrogenicEpoch.Baikalian;
        return OrogenicEpoch.Precambrian;
    }

    /// <summary>
    /// Computes strictly monotonic erosional exhumation depth in <c>[0.05, 1.0]</c> as a piecewise-linear
    /// function of belt formation age in Ma.
    /// </summary>
    internal static double ComputeExhumationLevel(double ageMa)
    {
        if (!double.IsFinite(ageMa) || ageMa <= 0.0)
            return 0.05;
        if (ageMa <= 66.0)
            return TectonicNoise.Lerp(0.05, 0.25, ageMa / 66.0);
        if (ageMa <= 250.0)
            return TectonicNoise.Lerp(0.25, 0.50, (ageMa - 66.0) / 184.0);
        if (ageMa <= 400.0)
            return TectonicNoise.Lerp(0.50, 0.72, (ageMa - 250.0) / 150.0);
        if (ageMa <= 540.0)
            return TectonicNoise.Lerp(0.72, 0.85, (ageMa - 400.0) / 140.0);
        if (ageMa <= 1000.0)
            return TectonicNoise.Lerp(0.85, 0.95, (ageMa - 540.0) / 460.0);
        return TectonicNoise.Lerp(0.95, 1.00, Math.Clamp((ageMa - 1000.0) / 1500.0, 0.0, 1.0));
    }

    internal static (double MinMa, double MaxMa) EpochAgeRange(OrogenicEpoch epoch) => epoch switch
    {
        OrogenicEpoch.Alpine => (2.0, 62.0),
        OrogenicEpoch.Mesozoic => (75.0, 240.0),
        OrogenicEpoch.Hercynian => (260.0, 390.0),
        OrogenicEpoch.Caledonian => (410.0, 530.0),
        OrogenicEpoch.Baikalian => (560.0, 960.0),
        OrogenicEpoch.Precambrian => (1050.0, 1750.0),
        _ => (0.0, 0.0)
    };

    internal static double ReliefDecayForAge(double ageMa)
    {
        if (!double.IsFinite(ageMa) || ageMa <= 0.0)
            return 1.0;
        if (ageMa <= 66.0)
            return TectonicNoise.Lerp(1.00, 0.82, ageMa / 66.0);
        if (ageMa <= 250.0)
            return TectonicNoise.Lerp(0.70, 0.48, (ageMa - 66.0) / 184.0);
        if (ageMa <= 400.0)
            return TectonicNoise.Lerp(0.48, 0.31, (ageMa - 250.0) / 150.0);
        if (ageMa <= 540.0)
            return TectonicNoise.Lerp(0.31, 0.22, (ageMa - 400.0) / 140.0);
        if (ageMa <= 1000.0)
            return TectonicNoise.Lerp(0.22, 0.14, (ageMa - 540.0) / 460.0);
        return TectonicNoise.Lerp(0.14, 0.08, Math.Clamp((ageMa - 1000.0) / 1500.0, 0.0, 1.0));
    }
}

/// <summary>
/// Builds a geologically consistent Wilson-cycle continental and mantle history from
/// <see cref="CrustalArchitectureMap"/>, <see cref="PlateDomainMap"/>, and <see cref="TectonicBoundaryMap"/>:
/// dated cratons and Archean greenstone belts, multi-epoch inter-cratonic and accretionary paleo-sutures
/// with outward-younging age gradients, passive-margin aulacogens, Euler-pole-integrated mantle plume tracks,
/// and continental/oceanic large igneous provinces, kimberlites, and alkaline-carbonatite complexes.
/// </summary>
internal sealed class TectonicHistoryGenerator
{
    private const double ReferencePlateSpeedKmPerMa = 50.0; // 1.0 normalized velocity ≈ 5 cm/yr = 50 km/Ma
    private const double KimberliteMinLithosphereKm = 160.0;

    private readonly Random _random;

    public TectonicHistoryGenerator(Random random)
    {
        ArgumentNullException.ThrowIfNull(random);
        _random = random;
    }

    public TectonicHistory Generate(
        MapMask mask,
        CrustalArchitectureMap architecture,
        PlateDomainMap plateDomains,
        TectonicBoundaryMap boundaries,
        MapSpatialContext? spatialContext,
        TectonicPlateGenerationOptions options,
        int spatialNoiseSeed,
        IReadOnlyList<GridPoint>? worldHotspots = null)
    {
        ArgumentNullException.ThrowIfNull(mask);
        ArgumentNullException.ThrowIfNull(architecture);
        ArgumentNullException.ThrowIfNull(plateDomains);
        ArgumentNullException.ThrowIfNull(boundaries);
        ArgumentNullException.ThrowIfNull(options);

        var width = mask.Width;
        var height = mask.Height;
        var topology = spatialContext?.GridTopology ?? new CylindricalXTopology(width, height);
        var rows = TectonicSpatialMath.BuildRowMetrics(spatialContext, width, height);
        var totalAreaKm2 = TectonicSpatialMath.ComputeTotalAreaKm2(rows, width);
        var meanCellKm = Math.Max(1e-3, Math.Sqrt(totalAreaKm2 / Math.Max(1, width * height)));
        var characteristicExtentKm = Math.Max(meanCellKm * 2.0, TectonicSpatialMath.ComputeCharacteristicExtentKm(rows, width));
        var profile = ResolveProfileParameters(options);

        var lineaments = new List<TectonicLineament>();
        var events = new List<TectonicEvent>();
        var nextLineamentId = 1;
        var nextEventId = 1;

        // 1. Cratons & Archean greenstone belts directly from CrustalArchitecture.
        var cratonCenters = new List<GridPoint>(architecture.Cratons.Count);
        var greenstoneBelts = new List<GreenstoneBeltTrace>();
        var nextGreenstoneId = 1;

        foreach (var craton in architecture.Cratons)
        {
            cratonCenters.Add(craton.Center);
            var radiusCells = Math.Max(2.0, Math.Sqrt(Math.Max(1.0, craton.CellCount)) * 0.55);
            lineaments.Add(new TectonicLineament(
                nextLineamentId++,
                TectonicFeatureKind.Craton,
                [craton.Center],
                craton.FormationAgeMa,
                0.75));
            events.Add(new TectonicEvent(
                nextEventId++,
                TectonicEventKind.CratonStabilization,
                craton.Center,
                craton.FormationAgeMa,
                radiusCells,
                0.75));

            BuildGreenstoneBeltsForCraton(
                mask,
                architecture,
                spatialContext,
                topology,
                rows,
                craton,
                meanCellKm,
                profile,
                spatialNoiseSeed,
                greenstoneBelts,
                ref nextGreenstoneId);
        }

        // 2. Synchronize active boundary lineaments (ridges, trenches, arcs, active rifts) and events
        //    strictly from real plate boundary segments rather than synthetic meridians.
        AppendActiveBoundaryHistory(
            boundaries,
            width,
            height,
            lineaments,
            events,
            ref nextLineamentId,
            ref nextEventId);

        // 3. Wilson-cycle dating of inter-cratonic sutures and outward-younging accretionary fold belts.
        var datedSutures = BuildDatedSuturesAndAccretionBelts(
            mask,
            architecture,
            topology,
            rows,
            meanCellKm,
            options,
            profile,
            spatialNoiseSeed,
            lineaments,
            events,
            ref nextLineamentId,
            ref nextEventId);

        // 4. Ancient aulacogens (failed arms) extending inland from concave passive-margin embayments.
        var aulacogens = BuildAncientAulacogens(
            mask,
            architecture,
            boundaries,
            spatialContext,
            topology,
            rows,
            meanCellKm,
            characteristicExtentKm,
            options,
            profile,
            spatialNoiseSeed,
            lineaments,
            events,
            ref nextLineamentId,
            ref nextEventId);

        // 5. Mantle plumes and Euler-pole-integrated age-progressive volcanic tracks.
        var plumeTracks = BuildMantlePlumeTracks(
            mask,
            plateDomains,
            boundaries,
            spatialContext,
            topology,
            rows,
            meanCellKm,
            characteristicExtentKm,
            options,
            worldHotspots,
            lineaments,
            events,
            ref nextLineamentId,
            ref nextEventId);

        var hotspots = plumeTracks.Select(track => track.ActiveCenter).ToArray();

        // 6. Large igneous provinces: continental traps, oceanic plateaus, kimberlite fields (>160 km keel),
        //    and alkaline-carbonatite complexes along craton rims & aulacogens.
        var largeIgneousProvinces = BuildLargeIgneousProvinces(
            mask,
            architecture,
            boundaries,
            datedSutures,
            aulacogens,
            plumeTracks,
            spatialContext,
            topology,
            rows,
            meanCellKm,
            characteristicExtentKm,
            options,
            profile,
            events,
            ref nextEventId);

        return new TectonicHistory(
            width,
            height,
            lineaments,
            events,
            cratonCenters,
            hotspots,
            plumeTracks,
            largeIgneousProvinces,
            datedSutures,
            greenstoneBelts,
            aulacogens);
    }

    private void BuildGreenstoneBeltsForCraton(
        MapMask mask,
        CrustalArchitectureMap architecture,
        MapSpatialContext? spatialContext,
        IGridTopology topology,
        CellMetricRow[] rows,
        CratonCore craton,
        double meanCellKm,
        ProfileParameters profile,
        int spatialNoiseSeed,
        List<GreenstoneBeltTrace> output,
        ref int nextGreenstoneId)
    {
        // Archean and earliest Paleoproterozoic cratons host deformed greenstone belts inside their crystalline cores.
        if (craton.FormationAgeMa < 2150.0 || craton.CellCount < 16)
            return;

        var candidates = new List<(GridPoint Point, double Score)>();
        var shieldPreferred = new List<GridPoint>();
        for (var y = 0; y < mask.Height; y++)
        {
            for (var x = 0; x < mask.Width; x++)
            {
                if (architecture.GetCratonId(x, y) != craton.Id)
                    continue;

                var point = new GridPoint(x, y);
                if (!mask.IsLand(point))
                    continue;

                var exposure = architecture.GetCratonShieldExposure(x, y);
                if (exposure >= 0.45)
                    shieldPreferred.Add(point);
                candidates.Add((point, exposure));
            }
        }

        if (candidates.Count < 8)
            return;

        var beltCount = Math.Clamp((int)Math.Round((1.0 + craton.CellCount / 180.0) * profile.GreenstoneIntensity), 1, 3);
        var targetLengthCells = Math.Clamp((int)Math.Round(Math.Sqrt(craton.CellCount) * 0.55), 4, 24);
        var minSpacingKm = Math.Max(meanCellKm * 3.0, Math.Sqrt(Math.Max(1.0, craton.AreaKm2)) * 0.28);
        var pool = shieldPreferred.Count >= 6 ? shieldPreferred : candidates.Select(c => c.Point).ToList();
        var usedStarts = new List<GridPoint>(beltCount);

        for (var b = 0; b < beltCount; b++)
        {
            GridPoint? start = null;
            for (var attempt = 0; attempt < 24; attempt++)
            {
                var pick = pool[_random.Next(pool.Count)];
                var tooClose = false;
                foreach (var existing in usedStarts)
                {
                    if (TectonicSpatialMath.PhysicalDistanceKm(spatialContext, topology, rows, mask.Width, mask.Height, pick, existing) < minSpacingKm)
                    {
                        tooClose = true;
                        break;
                    }
                }

                if (!tooClose)
                {
                    start = pick;
                    break;
                }
            }

            if (start is null)
                continue;

            usedStarts.Add(start.Value);
            var initialAngle = _random.NextDouble() * Math.PI * 2.0;
            var points = TraceCurvedPathInsideDomain(
                mask,
                spatialContext,
                topology,
                rows,
                start.Value,
                initialAngle,
                targetLengthCells,
                meanCellKm,
                unchecked(spatialNoiseSeed ^ (craton.Id * 4219) ^ (b * 997)),
                point => mask.IsLand(point) && architecture.GetCratonId(point) == craton.Id);

            if (points.Count < 3)
                continue;

            var ageMa = Math.Clamp(craton.FormationAgeMa + (_random.NextDouble() - 0.35) * 320.0, 2450.0, 3650.0);
            var intensity = Math.Clamp((0.55 + _random.NextDouble() * 0.40) * profile.GreenstoneIntensity, 0.25, 1.0);
            output.Add(new GreenstoneBeltTrace(nextGreenstoneId++, craton.Id, points, ageMa, intensity));
        }
    }

    private void AppendActiveBoundaryHistory(
        TectonicBoundaryMap boundaries,
        int width,
        int height,
        List<TectonicLineament> lineaments,
        List<TectonicEvent> events,
        ref int nextLineamentId,
        ref int nextEventId)
    {
        var baseRadius = Math.Max(2.0, Math.Max(width, height) * 0.08);

        foreach (var segment in boundaries.Segments)
        {
            if (segment.Points.Count == 0)
                continue;

            var midpoint = segment.Points[segment.Points.Count / 2];
            var activity = Math.Clamp(segment.Activity, 0.15, 1.35);

            switch (segment.BoundaryMode)
            {
                case BoundaryMode.MidOceanRidge:
                    {
                        var age = _random.NextDouble() * 12.0;
                        lineaments.Add(new TectonicLineament(nextLineamentId++, TectonicFeatureKind.Ridge, segment.Points, age, Math.Clamp(activity, 0.45, 1.0)));
                        events.Add(new TectonicEvent(nextEventId++, TectonicEventKind.OceanOpening, midpoint, 15.0 + _random.NextDouble() * 120.0, baseRadius * 1.4, Math.Clamp(activity, 0.45, 1.0)));
                        break;
                    }
                case BoundaryMode.OceanContinentSubduction:
                case BoundaryMode.OceanOceanSubduction:
                case BoundaryMode.ObliqueSubduction:
                    {
                        var trenchAge = 5.0 + _random.NextDouble() * 55.0;
                        lineaments.Add(new TectonicLineament(nextLineamentId++, TectonicFeatureKind.Trench, segment.Points, trenchAge, Math.Clamp(activity, 0.50, 1.0)));
                        if (segment.VolcanicArcPoints is { Count: > 0 } arcPoints)
                        {
                            var arcAge = _random.NextDouble() * 35.0;
                            lineaments.Add(new TectonicLineament(nextLineamentId++, TectonicFeatureKind.Arc, arcPoints, arcAge, Math.Clamp(activity * 0.85, 0.45, 1.0)));
                        }

                        events.Add(new TectonicEvent(nextEventId++, TectonicEventKind.OceanClosing, midpoint, trenchAge, baseRadius * 1.2, Math.Clamp(activity, 0.50, 1.0)));
                        break;
                    }
                case BoundaryMode.ContinentContinentCollision:
                case BoundaryMode.Transpression:
                case BoundaryMode.AccretionaryBoundary:
                    {
                        var orogenyAge = 5.0 + _random.NextDouble() * 52.0;
                        events.Add(new TectonicEvent(nextEventId++, TectonicEventKind.Orogeny, midpoint, orogenyAge, baseRadius * 1.15, Math.Clamp(activity, 0.50, 1.0)));
                        break;
                    }
                case BoundaryMode.ContinentalRift:
                case BoundaryMode.Transtension:
                    {
                        var riftAge = _random.NextDouble() * 28.0;
                        lineaments.Add(new TectonicLineament(nextLineamentId++, TectonicFeatureKind.Rift, segment.Points, riftAge, Math.Clamp(activity * 0.90, 0.35, 1.0)));
                        events.Add(new TectonicEvent(nextEventId++, TectonicEventKind.ContinentalRifting, midpoint, riftAge, baseRadius * 0.9, Math.Clamp(activity * 0.85, 0.35, 1.0)));
                        break;
                    }
                case BoundaryMode.BackArcSpreading:
                    {
                        var backArcAge = _random.NextDouble() * 30.0;
                        events.Add(new TectonicEvent(nextEventId++, TectonicEventKind.ContinentalRifting, midpoint, backArcAge, baseRadius * 0.8, Math.Clamp(activity * 0.70, 0.30, 0.95)));
                        break;
                    }
            }
        }
    }

    private List<DatedPaleoSuture> BuildDatedSuturesAndAccretionBelts(
        MapMask mask,
        CrustalArchitectureMap architecture,
        IGridTopology topology,
        CellMetricRow[] rows,
        double meanCellKm,
        TectonicPlateGenerationOptions options,
        ProfileParameters profile,
        int spatialNoiseSeed,
        List<TectonicLineament> lineaments,
        List<TectonicEvent> events,
        ref int nextLineamentId,
        ref int nextEventId)
    {
        var result = new List<DatedPaleoSuture>();
        var effectiveDensity = options.AncientFoldBeltDensity * profile.AncientDensityScale;
        if (effectiveDensity <= 1e-6 || architecture.PaleoSutures.Count == 0)
            return result;

        var cratonById = architecture.Cratons.ToDictionary(c => c.Id);
        var nextDatedId = 1;

        // Partition architecture sutures into inter-cratonic collisional sutures and craton-to-margin accretion sutures.
        var interCratonic = architecture.PaleoSutures
            .Where(s => s.IsInterCratonic && s.Points.Count >= 3)
            .OrderByDescending(s => s.Points.Count)
            .ThenBy(s => s.Id)
            .ToArray();
        var marginSutures = architecture.PaleoSutures
            .Where(s => !s.IsInterCratonic && s.Points.Count >= 3)
            .OrderByDescending(s => s.Points.Count)
            .ThenBy(s => s.Id)
            .ToArray();

        // Build diverse Wilson-cycle epoch schedule so a major continent spans multiple ancient orogenic eras.
        var interEpochPool = BuildEpochSchedule(isInterCratonic: true, options.HistoryDepth, profile.EpochAgeBias);
        var marginEpochPool = BuildEpochSchedule(isInterCratonic: false, options.HistoryDepth, profile.EpochAgeBias);

        // Track youngest inner suture age per margin block to enforce outward-younging accretion gradients.
        var marginBlockInnerAge = new Dictionary<int, double>();

        for (var i = 0; i < interCratonic.Length; i++)
        {
            var suture = interCratonic[i];
            if (effectiveDensity < 1.0 && i > 0 && _random.NextDouble() > effectiveDensity)
                continue;

            var epoch = interEpochPool[i % interEpochPool.Length];
            // Deep sutures between two ancient Archean cratons bias slightly older.
            if (cratonById.TryGetValue(suture.BlockA, out var cA) &&
                cratonById.TryGetValue(suture.BlockB, out var cB) &&
                Math.Min(cA.FormationAgeMa, cB.FormationAgeMa) > 2900.0 &&
                epoch == OrogenicEpoch.Mesozoic &&
                options.HistoryDepth >= 0.45)
            {
                epoch = OrogenicEpoch.Hercynian;
            }

            var ageMa = SampleAgeInEpoch(epoch, options.HistoryDepth);
            var actualEpoch = TectonicChronology.EpochFromAge(ageMa);
            var intensity = Math.Clamp((0.55 + _random.NextDouble() * 0.35) * Math.Clamp(effectiveDensity, 0.4, 1.35), 0.25, 1.0);
            var lineamentIntensity = Math.Clamp(intensity * TectonicChronology.ReliefDecayForAge(ageMa), 0.08, 0.70);
            var lineamentId = nextLineamentId++;

            lineaments.Add(new TectonicLineament(lineamentId, TectonicFeatureKind.Suture, suture.Points, ageMa, lineamentIntensity));
            events.Add(new TectonicEvent(
                nextEventId++,
                TectonicEventKind.Orogeny,
                suture.Points[suture.Points.Count / 2],
                ageMa,
                Math.Max(2.0, suture.Points.Count * 0.35),
                intensity));

            result.Add(new DatedPaleoSuture(
                nextDatedId++,
                suture.Id,
                suture.Points,
                actualEpoch,
                OrogenStyle.Collisional,
                ageMa,
                IsInterCratonic: true,
                intensity,
                lineamentId));
        }

        // Measure the width and size of each outer margin block so narrow rifted craton edges never turn into
        // fake 360° concentric coastal fold belts; only genuinely wide accretionary margins host ancient arc belts.
        var marginBlockStats = ComputeMarginBlockStats(mask, architecture, topology, rows);
        var minMarginSpanKm = Math.Max(meanCellKm * 2.5, 220.0);
        var qualifyingMarginSutures = marginSutures
            .Where(s => marginBlockStats.TryGetValue(s.BlockB, out var st) && st.CellCount >= 10 && st.MaxSpanKm >= minMarginSpanKm)
            .OrderByDescending(s => marginBlockStats[s.BlockB].MaxSpanKm * Math.Sqrt(Math.Max(1, s.Points.Count)))
            .ThenBy(s => s.Id)
            .ToArray();
        var marginKeepFraction = Math.Clamp(0.58 * effectiveDensity, 0.0, 0.92);
        var keptMarginCount = 0;

        for (var i = 0; i < qualifyingMarginSutures.Length; i++)
        {
            var suture = qualifyingMarginSutures[i];
            var keepRoll = TectonicNoise.Hash01(suture.BlockA, suture.BlockB, unchecked(spatialNoiseSeed ^ 0x4E11));
            var mustKeepFirst = keptMarginCount == 0 && i == 0 && effectiveDensity >= 0.45;
            if (!mustKeepFirst && keepRoll > marginKeepFraction)
                continue;

            var beltPoints = TrimClosedPerimeterRing(suture.Points, topology, unchecked(spatialNoiseSeed ^ (suture.Id * 313)));
            if (beltPoints.Count < 3)
                continue;

            var epoch = marginEpochPool[keptMarginCount % marginEpochPool.Length];
            var ageMa = SampleAgeInEpoch(epoch, options.HistoryDepth);
            var actualEpoch = TectonicChronology.EpochFromAge(ageMa);
            var style = actualEpoch == OrogenicEpoch.Mesozoic && _random.NextDouble() < 0.35
                ? OrogenStyle.SubductionArc
                : OrogenStyle.Accretionary;
            var intensity = Math.Clamp((0.45 + _random.NextDouble() * 0.35) * Math.Clamp(effectiveDensity, 0.4, 1.35), 0.22, 0.95);
            var lineamentIntensity = Math.Clamp(intensity * TectonicChronology.ReliefDecayForAge(ageMa), 0.08, 0.65);
            var lineamentId = nextLineamentId++;

            lineaments.Add(new TectonicLineament(lineamentId, TectonicFeatureKind.Orogen, beltPoints, ageMa, lineamentIntensity));
            events.Add(new TectonicEvent(
                nextEventId++,
                TectonicEventKind.TerraneAccretion,
                beltPoints[beltPoints.Count / 2],
                ageMa,
                Math.Max(2.0, beltPoints.Count * 0.30),
                intensity));

            result.Add(new DatedPaleoSuture(
                nextDatedId++,
                suture.Id,
                beltPoints,
                actualEpoch,
                style,
                ageMa,
                IsInterCratonic: false,
                intensity,
                lineamentId));

            var marginBlockId = suture.BlockB;
            if (!marginBlockInnerAge.TryGetValue(marginBlockId, out var existingAge) || ageMa < existingAge)
                marginBlockInnerAge[marginBlockId] = ageMa;

            keptMarginCount++;
        }

        // Generate outer younger accretionary belts inside wide continental margin blocks to reproduce
        // the Earth-like craton-to-ocean younging gradient (e.g., Caledonian -> Hercynian -> Mesozoic).
        if (marginBlockInnerAge.Count > 0 && effectiveDensity >= 0.45)
        {
            BuildOuterAccretionBelts(
                mask,
                architecture,
                topology,
                rows,
                meanCellKm,
                marginBlockInnerAge,
                options,
                effectiveDensity,
                spatialNoiseSeed,
                result,
                lineaments,
                events,
                ref nextDatedId,
                ref nextLineamentId,
                ref nextEventId);
        }

        return result;
    }

    private void BuildOuterAccretionBelts(
        MapMask mask,
        CrustalArchitectureMap architecture,
        IGridTopology topology,
        CellMetricRow[] rows,
        double meanCellKm,
        Dictionary<int, double> marginBlockInnerAge,
        TectonicPlateGenerationOptions options,
        double effectiveDensity,
        int spatialNoiseSeed,
        List<DatedPaleoSuture> datedSutures,
        List<TectonicLineament> lineaments,
        List<TectonicEvent> events,
        ref int nextDatedId,
        ref int nextLineamentId,
        ref int nextEventId)
    {
        var width = mask.Width;
        var height = mask.Height;
        var length = width * height;

        // Compute geodesic distance in km from cratons across continental margin blocks.
        var distFromCratonKm = TectonicSpatialMath.ComputeWeightedDistanceKm(
            width,
            height,
            topology,
            rows,
            idx => architecture.GetCratonId(idx % width, idx / width) > 0);

        var blockCells = new Dictionary<int, List<int>>();
        for (var idx = 0; idx < length; idx++)
        {
            var blockId = architecture.GetContinentalBlockId(idx % width, idx / width);
            if (!marginBlockInnerAge.ContainsKey(blockId))
                continue;

            if (!blockCells.TryGetValue(blockId, out var list))
            {
                list = [];
                blockCells[blockId] = list;
            }

            list.Add(idx);
        }

        var minWidthKm = Math.Max(meanCellKm * 4.8, 460.0);
        var outerSelectThreshold = Math.Clamp(0.45 * effectiveDensity, 0.0, 0.85);
        foreach (var (blockId, cells) in blockCells.OrderBy(kv => kv.Key))
        {
            if (cells.Count < 42)
                continue;

            var innerAgeMa = marginBlockInnerAge[blockId];
            if (innerAgeMa <= 150.0)
                continue;

            if (TectonicNoise.Hash01(blockId, cells.Count, unchecked(spatialNoiseSeed ^ 0x5B29)) > outerSelectThreshold)
                continue;

            // Find the mid-margin contour where dCraton / (dCraton + dOcean) crosses ~0.52.
            var maxMarginSpanKm = 0.0;
            var contourPoints = new List<GridPoint>();
            foreach (var idx in cells)
            {
                var x = idx % width;
                var y = idx / width;
                var point = new GridPoint(x, y);
                if (!mask.IsLand(point))
                    continue;

                var dCraton = distFromCratonKm[idx];
                var dOcean = architecture.GetDistanceToWaterKm(x, y);
                if (!double.IsFinite(dCraton) || dCraton <= 0.0)
                    continue;

                var span = dCraton + dOcean;
                if (span > maxMarginSpanKm)
                    maxMarginSpanKm = span;

                var ratio = dCraton / Math.Max(1e-3, span);
                if (ratio < 0.44 || ratio > 0.62)
                    continue;

                // Select thin ridge along ratio ≈ 0.52 by requiring a neighbor on the opposite side of 0.52.
                var hasInner = false;
                var hasOuter = false;
                foreach (var (dx, dy) in TectonicSpatialMath.CardinalOffsets)
                {
                    if (!topology.TryResolve(point, dx, dy, out var neighbor))
                        continue;

                    var nIdx = neighbor.Y * width + neighbor.X;
                    if (architecture.GetContinentalBlockId(neighbor) != blockId)
                        continue;

                    var ndC = distFromCratonKm[nIdx];
                    var ndO = architecture.GetDistanceToWaterKm(neighbor);
                    if (!double.IsFinite(ndC))
                        continue;

                    var nRatio = ndC / Math.Max(1e-3, ndC + ndO);
                    if (nRatio <= 0.52)
                        hasInner = true;
                    if (nRatio > 0.52)
                        hasOuter = true;
                }

                if (hasInner && hasOuter)
                    contourPoints.Add(point);
            }

            if (maxMarginSpanKm < minWidthKm || contourPoints.Count < 4)
                continue;

            var components = ExtractOrderedComponents(contourPoints, topology, minCount: 4);
            if (components.Count == 0)
                continue;

            var outerAxis = components[0];
            // Strictly younger than the inner craton-margin suture: at least 1 epoch younger.
            var outerAgeMa = ComputeYoungerOuterAge(innerAgeMa, options.HistoryDepth, unchecked(spatialNoiseSeed ^ (blockId * 2713)));
            var outerEpoch = TectonicChronology.EpochFromAge(outerAgeMa);
            var outerStyle = outerEpoch == OrogenicEpoch.Mesozoic && _random.NextDouble() < 0.45
                ? OrogenStyle.SubductionArc
                : OrogenStyle.Accretionary;
            var intensity = Math.Clamp((0.42 + _random.NextDouble() * 0.30) * Math.Clamp(effectiveDensity, 0.4, 1.25), 0.22, 0.90);
            var lineamentIntensity = Math.Clamp(intensity * TectonicChronology.ReliefDecayForAge(outerAgeMa), 0.08, 0.60);
            var lineamentId = nextLineamentId++;

            lineaments.Add(new TectonicLineament(lineamentId, TectonicFeatureKind.Orogen, outerAxis, outerAgeMa, lineamentIntensity));
            events.Add(new TectonicEvent(
                nextEventId++,
                TectonicEventKind.TerraneAccretion,
                outerAxis[outerAxis.Count / 2],
                outerAgeMa,
                Math.Max(2.0, outerAxis.Count * 0.28),
                intensity));

            datedSutures.Add(new DatedPaleoSuture(
                nextDatedId++,
                SourceArchitectureSutureId: null,
                outerAxis,
                outerEpoch,
                outerStyle,
                outerAgeMa,
                IsInterCratonic: false,
                intensity,
                lineamentId));
        }
    }

    private List<AncientAulacogen> BuildAncientAulacogens(
        MapMask mask,
        CrustalArchitectureMap architecture,
        TectonicBoundaryMap boundaries,
        MapSpatialContext? spatialContext,
        IGridTopology topology,
        CellMetricRow[] rows,
        double meanCellKm,
        double characteristicExtentKm,
        TectonicPlateGenerationOptions options,
        ProfileParameters profile,
        int spatialNoiseSeed,
        List<TectonicLineament> lineaments,
        List<TectonicEvent> events,
        ref int nextLineamentId,
        ref int nextEventId)
    {
        var result = new List<AncientAulacogen>();
        if (options.RiftChance <= 1e-6)
            return result;

        var majorContinents = architecture.LandComponents.Where(c => c.IsMajorContinent).ToArray();
        if (majorContinents.Length == 0)
            return result;

        var width = mask.Width;
        var height = mask.Height;
        var majorIds = majorContinents.Select(c => c.Id).ToHashSet();

        // Mark active convergent margin zones so aulacogens seed preferentially at passive-margin embayments.
        var activeBoundaryMask = new bool[width * height];
        foreach (var seg in boundaries.Segments)
        {
            if (seg.BoundaryMode is BoundaryMode.OceanContinentSubduction or BoundaryMode.OceanOceanSubduction or
                BoundaryMode.ObliqueSubduction or BoundaryMode.ContinentContinentCollision or BoundaryMode.Transpression)
            {
                foreach (var p in seg.Points)
                    activeBoundaryMask[p.Y * width + p.X] = true;
            }
        }

        var distToActiveKm = TectonicSpatialMath.ComputeWeightedDistanceKm(
            width,
            height,
            topology,
            rows,
            idx => activeBoundaryMask[idx],
            maxDistanceKm: Math.Max(meanCellKm * 6.0, 500.0));

        var probeRadius = Math.Clamp(Math.Min(width, height) / 18, 2, 6);
        var activeExcludeKm = Math.Max(meanCellKm * 2.5, 280.0);
        var embaymentCandidates = new List<(GridPoint Point, int ComponentId, double Score)>();

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var idx = y * width + x;
                var compId = architecture.GetLandComponentId(x, y);
                if (compId <= 0 || !majorIds.Contains(compId))
                    continue;

                var point = new GridPoint(x, y);
                if (!mask.IsLand(point))
                    continue;

                // Must sit on the oceanic coast (passive margin, not inland lake).
                var touchesOcean = false;
                foreach (var (dx, dy) in TectonicSpatialMath.CardinalOffsets)
                {
                    if (!topology.TryResolve(point, dx, dy, out var neighbor))
                        continue;

                    var baseDom = architecture.GetBaseDomain(neighbor);
                    if (baseDom is BaseCrustalDomainKind.DeepOcean or BaseCrustalDomainKind.ContinentalSlope or BaseCrustalDomainKind.ContinentalShelf)
                    {
                        touchesOcean = true;
                        break;
                    }
                }

                if (!touchesOcean || distToActiveKm[idx] < activeExcludeKm)
                    continue;

                // Concave bay embayments have a higher share of surrounding land than headlands.
                var landCount = 0;
                var totalCount = 0;
                for (var dy = -probeRadius; dy <= probeRadius; dy++)
                {
                    for (var dx = -probeRadius; dx <= probeRadius; dx++)
                    {
                        if (dx * dx + dy * dy > probeRadius * probeRadius)
                            continue;
                        if (!topology.TryResolve(point, dx, dy, out var sample))
                            continue;

                        totalCount++;
                        if (mask.IsLand(sample) && architecture.GetLandComponentId(sample) == compId)
                            landCount++;
                    }
                }

                if (totalCount == 0)
                    continue;

                var landShare = landCount / (double)totalCount;
                if (landShare < 0.50)
                    continue;

                var noise = TectonicNoise.Hash01(x, y, unchecked(spatialNoiseSeed ^ 0x7A21));
                var score = landShare * (0.85 + noise * 0.30);
                embaymentCandidates.Add((point, compId, score));
            }
        }

        if (embaymentCandidates.Count == 0)
            return result;

        embaymentCandidates.Sort((a, b) =>
        {
            var cmp = b.Score.CompareTo(a.Score);
            if (cmp != 0)
                return cmp;
            cmp = a.Point.Y.CompareTo(b.Point.Y);
            return cmp != 0 ? cmp : a.Point.X.CompareTo(b.Point.X);
        });

        var targetCount = Math.Clamp((int)Math.Round((1.0 + majorContinents.Length * 0.75) * (0.55 + options.RiftChance * 0.90)), 1, 5);
        var minSpacingKm = Math.Max(meanCellKm * 6.0, characteristicExtentKm * 0.14);
        var selectedStarts = new List<(GridPoint Point, int ComponentId)>();

        foreach (var candidate in embaymentCandidates)
        {
            if (selectedStarts.Count >= targetCount)
                break;

            var tooClose = false;
            foreach (var existing in selectedStarts)
            {
                if (TectonicSpatialMath.PhysicalDistanceKm(spatialContext, topology, rows, width, height, candidate.Point, existing.Point) < minSpacingKm)
                {
                    tooClose = true;
                    break;
                }
            }

            if (!tooClose)
                selectedStarts.Add((candidate.Point, candidate.ComponentId));
        }

        var nextAulacogenId = 1;
        foreach (var (start, compId) in selectedStarts)
        {
            var minTargetKm = meanCellKm * 4.0;
            var maxTargetKm = Math.Max(minTargetKm, characteristicExtentKm * 0.24);
            var targetKm = Math.Clamp(350.0 + _random.NextDouble() * 750.0, minTargetKm, maxTargetKm);
            var points = TraceInlandAulacogen(
                mask,
                architecture,
                spatialContext,
                topology,
                rows,
                start,
                compId,
                targetKm,
                meanCellKm,
                unchecked(spatialNoiseSeed ^ (nextAulacogenId * 5381) ^ 0x91A3));

            if (points.Count < 4)
                continue;

            var ageBase = 150.0 + _random.NextDouble() * (350.0 + 700.0 * Math.Clamp(options.HistoryDepth + profile.EpochAgeBias * 0.35, 0.15, 1.0));
            var ageMa = Math.Clamp(ageBase, 150.0, 1200.0);
            var widthKm = 55.0 + _random.NextDouble() * 85.0;
            var intensity = Math.Clamp(0.45 + _random.NextDouble() * 0.35, 0.35, 0.85);
            var lineamentId = nextLineamentId++;

            lineaments.Add(new TectonicLineament(lineamentId, TectonicFeatureKind.Rift, points, ageMa, intensity * 0.65));
            events.Add(new TectonicEvent(
                nextEventId++,
                TectonicEventKind.ContinentalRifting,
                points[points.Count / 2],
                ageMa,
                Math.Max(2.0, widthKm / meanCellKm),
                intensity * 0.70));

            result.Add(new AncientAulacogen(nextAulacogenId++, points, ageMa, widthKm, intensity, lineamentId));
        }

        return result;
    }

    private List<MantlePlumeTrack> BuildMantlePlumeTracks(
        MapMask mask,
        PlateDomainMap plateDomains,
        TectonicBoundaryMap boundaries,
        MapSpatialContext? spatialContext,
        IGridTopology topology,
        CellMetricRow[] rows,
        double meanCellKm,
        double characteristicExtentKm,
        TectonicPlateGenerationOptions options,
        IReadOnlyList<GridPoint>? worldHotspots,
        List<TectonicLineament> lineaments,
        List<TectonicEvent> events,
        ref int nextLineamentId,
        ref int nextEventId)
    {
        var width = mask.Width;
        var height = mask.Height;
        var centers = SelectHotspotCenters(width, height, spatialContext, topology, rows, characteristicExtentKm, options, worldHotspots);
        var tracks = new List<MantlePlumeTrack>(centers.Count);
        if (centers.Count == 0)
            return tracks;

        var plateById = plateDomains.Domains.ToDictionary(d => d.Id);
        var trenchCells = new bool[width * height];
        foreach (var seg in boundaries.Segments)
        {
            if (seg.Kind == BoundarySegmentKind.Subduction)
            {
                foreach (var p in seg.Points)
                {
                    trenchCells[p.Y * width + p.X] = true;
                    // Mark immediate 4-neighbors so a diagonal plume integration step cannot tunnel over a 1-cell trench.
                    foreach (var (dx, dy) in TectonicSpatialMath.CardinalOffsets)
                    {
                        if (topology.TryResolve(p, dx, dy, out var neighbor))
                            trenchCells[neighbor.Y * width + neighbor.X] = true;
                    }
                }
            }
        }

        var useSpherical = options.UseSphericalKinematics && TectonicSpatialMath.IsSpherical(spatialContext);
        var planetRadiusKm = TectonicSpatialMath.ResolvePlanetRadiusKm(spatialContext);
        var nextTrackId = 1;

        foreach (var center in centers)
        {
            var plateId = plateDomains.GetPlate(center);
            if (!plateById.TryGetValue(plateId, out var plate))
                plate = plateDomains.Domains.Count > 0 ? plateDomains.Domains[0] : null;

            var maxAgeMa = Math.Clamp((55.0 + _random.NextDouble() * 85.0) * (0.50 + 0.50 * options.HistoryDepth), 35.0, 150.0);
            var (trackPoints, trackAgesMa) = plate is null
                ? (new List<GridPoint> { center }, new List<double> { 0.0 })
                : TracePlumeTrackAlongPlateKinematics(
                    center,
                    plate,
                    plateDomains,
                    trenchCells,
                    spatialContext,
                    topology,
                    rows,
                    width,
                    height,
                    planetRadiusKm,
                    maxAgeMa,
                    useSpherical);

            var intensity = Math.Clamp(0.55 + _random.NextDouble() * 0.45, 0.45, 1.0);
            tracks.Add(new MantlePlumeTrack(nextTrackId++, center, plate?.Id ?? plateId, trackPoints, trackAgesMa, intensity));

            var maxTrackAge = trackAgesMa.Count > 0 ? trackAgesMa[^1] : 0.0;
            lineaments.Add(new TectonicLineament(nextLineamentId++, TectonicFeatureKind.Hotspot, trackPoints, maxTrackAge, intensity));
            events.Add(new TectonicEvent(
                nextEventId++,
                TectonicEventKind.Volcanism,
                center,
                0.0,
                Math.Max(2.0, Math.Min(width, height) * 0.04),
                intensity));
        }

        return tracks;
    }

    private List<GridPoint> SelectHotspotCenters(
        int width,
        int height,
        MapSpatialContext? spatialContext,
        IGridTopology topology,
        CellMetricRow[] rows,
        double characteristicExtentKm,
        TectonicPlateGenerationOptions options,
        IReadOnlyList<GridPoint>? worldHotspots)
    {
        if (worldHotspots is not null)
        {
            return worldHotspots
                .Where(p => p.X >= 0 && p.X < width && p.Y >= 0 && p.Y < height)
                .Distinct()
                .ToList();
        }

        var count = options.HotspotCount ?? Math.Clamp((int)Math.Round(Math.Sqrt(width * height) / 36.0), 1, 8);
        if (count <= 0)
            return [];

        // Sample rows proportionally to physical row area so hotspots do not crowd near poles on spherical worlds.
        var cumulativeRowArea = new double[height];
        var totalArea = 0.0;
        for (var y = 0; y < height; y++)
        {
            totalArea += rows[y].AreaKm2;
            cumulativeRowArea[y] = totalArea;
        }

        var minSpacingKm = characteristicExtentKm * 0.14;
        var selected = new List<GridPoint>(count);
        for (var i = 0; i < count; i++)
        {
            GridPoint? picked = null;
            for (var attempt = 0; attempt < 32; attempt++)
            {
                var target = _random.NextDouble() * totalArea;
                var y = Array.BinarySearch(cumulativeRowArea, target);
                if (y < 0)
                    y = ~y;
                y = Math.Clamp(y, 0, height - 1);
                var x = _random.Next(width);
                var candidate = new GridPoint(x, y);

                var spacingRequired = attempt < 20 ? minSpacingKm : minSpacingKm * 0.45;
                var tooClose = false;
                foreach (var existing in selected)
                {
                    if (TectonicSpatialMath.PhysicalDistanceKm(spatialContext, topology, rows, width, height, candidate, existing) < spacingRequired)
                    {
                        tooClose = true;
                        break;
                    }
                }

                if (!tooClose)
                {
                    picked = candidate;
                    break;
                }
            }

            if (picked is not null)
                selected.Add(picked.Value);
        }

        return selected;
    }

    private static (List<GridPoint> Points, List<double> AgesMa) TracePlumeTrackAlongPlateKinematics(
        GridPoint activeCenter,
        PlateDomain plate,
        PlateDomainMap plateDomains,
        bool[] trenchCells,
        MapSpatialContext? spatialContext,
        IGridTopology topology,
        CellMetricRow[] rows,
        int width,
        int height,
        double planetRadiusKm,
        double maxAgeMa,
        bool useSpherical)
    {
        var points = new List<GridPoint> { activeCenter };
        var ages = new List<double> { 0.0 };
        var visited = new HashSet<GridPoint> { activeCenter };

        // Evaluate local velocity at active center to choose a fine integration time step (~0.45 cells/step).
        var initialVelocity = TectonicSpatialMath.EvaluatePlateVelocity(plate, spatialContext, width, height, activeCenter.X, activeCenter.Y, useSpherical);
        var initialSpeed = Math.Sqrt(initialVelocity.X * initialVelocity.X + initialVelocity.Y * initialVelocity.Y);
        var initialSpeedKmPerMa = initialSpeed * ReferencePlateSpeedKmPerMa;
        if (initialSpeedKmPerMa < 1.5)
            return (points, ages);

        var localCellKm = Math.Max(1e-3, Math.Min(rows[activeCenter.Y].StepXKm, rows[activeCenter.Y].StepYKm));
        var dtMa = Math.Clamp(0.45 * localCellKm / initialSpeedKmPerMa, 0.20, 4.0);
        var maxSteps = Math.Clamp((int)Math.Ceiling(maxAgeMa / dtMa), 1, Math.Max(32, Math.Max(width, height) * 2));
        var maxTrackCells = Math.Max(6, Math.Min(width, height) / 2);

        var offPlateCells = 0;
        var currentTimeMa = 0.0;

        if (useSpherical && plate.EulerPole is { } pole && Math.Abs(pole.AngularVelocity) > 1e-6)
        {
            // Ancient volcanoes formed over the stationary mantle plume were carried forward in the direction
            // of rigid plate rotation (+omega * age). Integrating with +angle produces the exact age-progressive track.
            var axis = new UnitVector3(pole.AxisX, pole.AxisY, pole.AxisZ).Normalized();
            var omegaRadPerMa = pole.AngularVelocity * (ReferencePlateSpeedKmPerMa / Math.Max(100.0, planetRadiusKm));
            var stepAngleRad = omegaRadPerMa * dtMa;
            var pos = TectonicSpatialMath.CellToUnitVector(spatialContext, width, height, activeCenter.X, activeCenter.Y);

            for (var step = 1; step <= maxSteps && points.Count < maxTrackCells; step++)
            {
                currentTimeMa = step * dtMa;
                if (currentTimeMa > maxAgeMa)
                    break;

                pos = TectonicSpatialMath.RotateAroundAxis(pos, axis, stepAngleRad);
                if (!TectonicSpatialMath.TryUnitVectorToCell(pos, spatialContext, topology, width, height, out var cell))
                    break;

                if (!TryAppendTrackCell(cell, currentTimeMa, plate.Id, plateDomains, trenchCells, width, points, ages, visited, ref offPlateCells))
                    break;
            }
        }
        else
        {
            var fx = activeCenter.X + 0.5;
            var fy = activeCenter.Y + 0.5;
            var vxKmPerMa = plate.Motion.X * ReferencePlateSpeedKmPerMa;
            var vyKmPerMa = plate.Motion.Y * ReferencePlateSpeedKmPerMa;

            for (var step = 1; step <= maxSteps && points.Count < maxTrackCells; step++)
            {
                currentTimeMa = step * dtMa;
                if (currentTimeMa > maxAgeMa)
                    break;

                var rowIdx = Math.Clamp((int)Math.Floor(fy), 0, height - 1);
                fx += (vxKmPerMa * dtMa) / Math.Max(1e-3, rows[rowIdx].StepXKm);
                fy += (vyKmPerMa * dtMa) / Math.Max(1e-3, rows[rowIdx].StepYKm);

                var iy = (int)Math.Floor(fy);
                if (iy < 0 || iy >= height)
                    break;

                var ix = (int)Math.Floor(fx);
                if (topology is CylindricalXTopology)
                    ix = GridTopologyMath.NormalizeX(topology, ix);
                else if (ix < 0 || ix >= width)
                    break;

                var cell = new GridPoint(ix, iy);
                if (!TryAppendTrackCell(cell, currentTimeMa, plate.Id, plateDomains, trenchCells, width, points, ages, visited, ref offPlateCells))
                    break;
            }
        }

        return (points, ages);
    }

    private static bool TryAppendTrackCell(
        GridPoint cell,
        double ageMa,
        TectonicPlateId homePlateId,
        PlateDomainMap plateDomains,
        bool[] trenchCells,
        int width,
        List<GridPoint> points,
        List<double> ages,
        HashSet<GridPoint> visited,
        ref int offPlateCells)
    {
        if (cell == points[^1])
            return true;

        // Subducted oceanic lithosphere and plate boundaries terminate older parts of a hotspot chain cleanly.
        if (trenchCells[cell.Y * width + cell.X])
            return false;

        if (plateDomains.GetPlate(cell) != homePlateId)
            return false;

        offPlateCells = 0;

        if (!visited.Add(cell))
            return true;

        points.Add(cell);
        ages.Add(ageMa);
        return true;
    }

    private List<LargeIgneousProvince> BuildLargeIgneousProvinces(
        MapMask mask,
        CrustalArchitectureMap architecture,
        TectonicBoundaryMap boundaries,
        List<DatedPaleoSuture> datedSutures,
        List<AncientAulacogen> aulacogens,
        List<MantlePlumeTrack> plumeTracks,
        MapSpatialContext? spatialContext,
        IGridTopology topology,
        CellMetricRow[] rows,
        double meanCellKm,
        double characteristicExtentKm,
        TectonicPlateGenerationOptions options,
        ProfileParameters profile,
        List<TectonicEvent> events,
        ref int nextEventId)
    {
        var result = new List<LargeIgneousProvince>();
        if (options.LargeIgneousProvinceCount == 0)
            return result;

        var width = mask.Width;
        var height = mask.Height;
        var majorContinents = architecture.LandComponents.Where(c => c.IsMajorContinent).ToArray();
        var hasDeepOcean = false;
        for (var i = 0; i < architecture.BaseDomainSpan.Length; i++)
        {
            if (architecture.BaseDomainSpan[i] == (byte)BaseCrustalDomainKind.DeepOcean)
            {
                hasDeepOcean = true;
                break;
            }
        }

        var thickCratons = architecture.Cratons
            .Where(c => c.LithosphereThicknessKm > KimberliteMinLithosphereKm && c.CellCount > 0)
            .OrderByDescending(c => c.LithosphereThicknessKm)
            .ThenBy(c => c.Id)
            .ToArray();

        int targetContinentalTraps;
        int targetOceanicPlateaus;
        int targetKimberlites;
        int targetAlkaline;

        if (options.LargeIgneousProvinceCount is { } explicitTotal)
        {
            // Distribute explicit count proportionally across geologically available settings.
            targetContinentalTraps = majorContinents.Length > 0 ? Math.Max(1, (int)Math.Round(explicitTotal * 0.35)) : 0;
            targetOceanicPlateaus = hasDeepOcean ? (int)Math.Round(explicitTotal * 0.25) : 0;
            targetKimberlites = thickCratons.Length > 0 ? (int)Math.Round(explicitTotal * 0.20) : 0;
            targetAlkaline = majorContinents.Length > 0 ? Math.Max(0, explicitTotal - targetContinentalTraps - targetOceanicPlateaus - targetKimberlites) : 0;
        }
        else
        {
            targetContinentalTraps = majorContinents.Length > 0
                ? Math.Clamp((int)Math.Round((0.8 + majorContinents.Length * 0.75) * profile.LipDensityScale), 1, 4)
                : 0;
            targetOceanicPlateaus = hasDeepOcean
                ? Math.Clamp((int)Math.Round(1.8 * profile.LipDensityScale), 1, 4)
                : 0;
            targetKimberlites = thickCratons.Length > 0
                ? Math.Clamp((int)Math.Round(thickCratons.Length * 0.65 * (profile.EpochAgeBias >= 0 ? 1.25 : 0.90)), 1, 4)
                : 0;
            targetAlkaline = (datedSutures.Count > 0 || aulacogens.Count > 0)
                ? Math.Clamp((int)Math.Round((1.0 + aulacogens.Count * 0.6 + majorContinents.Length * 0.4) * profile.LipDensityScale), 1, 4)
                : 0;
        }

        var minSpacingKm = Math.Max(meanCellKm * 4.0, characteristicExtentKm * 0.08);
        var nextLipId = 1;
        var maxTotal = options.LargeIgneousProvinceCount ?? int.MaxValue;

        // A. Continental flood basalt traps (anchored near older continental plume ends, rifts, aulacogens, or craton margins).
        var trapCandidates = new List<GridPoint>();
        foreach (var track in plumeTracks)
        {
            var oldEnd = track.TrackPoints[^1];
            if (mask.IsLand(oldEnd))
                trapCandidates.Add(oldEnd);
        }

        foreach (var aulacogen in aulacogens)
            trapCandidates.Add(aulacogen.Points[aulacogen.Points.Count / 2]);
        foreach (var seg in boundaries.Segments.Where(s => s.BoundaryMode is BoundaryMode.ContinentalRift or BoundaryMode.Transtension))
        {
            var p = seg.Points[seg.Points.Count / 2];
            if (mask.IsLand(p))
                trapCandidates.Add(p);
        }

        foreach (var craton in architecture.Cratons)
            trapCandidates.Add(craton.Center);
        foreach (var comp in majorContinents)
            trapCandidates.Add(comp.RepresentativeCell);

        PlaceLipsFromCandidates(
            trapCandidates,
            targetContinentalTraps,
            LargeIgneousProvinceKind.ContinentalFloodBasalt,
            MagmatismKind.FloodBasaltLip,
            isContinental: true,
            minAgeMa: 55.0,
            maxAgeMa: 360.0 * (0.55 + 0.45 * options.HistoryDepth),
            minRadiusKm: 320.0,
            maxRadiusKm: 680.0,
            spatialContext,
            topology,
            rows,
            width,
            height,
            meanCellKm,
            minSpacingKm,
            maxTotal,
            result,
            events,
            ref nextLipId,
            ref nextEventId);

        // B. Oceanic plateaus (thickened basaltic plateaus in deep oceans / older ends of oceanic plume tracks).
        var oceanCandidates = new List<GridPoint>();
        foreach (var track in plumeTracks)
        {
            var oldEnd = track.TrackPoints[^1];
            if (architecture.GetBaseDomain(oldEnd) == BaseCrustalDomainKind.DeepOcean)
                oceanCandidates.Add(oldEnd);
        }

        if (hasDeepOcean)
        {
            var stride = Math.Max(1, Math.Min(width, height) / 14);
            for (var y = stride / 2; y < height; y += stride)
            {
                for (var x = stride / 2; x < width; x += stride)
                {
                    if (architecture.GetBaseDomain(x, y) == BaseCrustalDomainKind.DeepOcean)
                        oceanCandidates.Add(new GridPoint(x, y));
                }
            }
        }

        PlaceLipsFromCandidates(
            oceanCandidates,
            targetOceanicPlateaus,
            LargeIgneousProvinceKind.OceanicPlateau,
            MagmatismKind.FloodBasaltLip,
            isContinental: false,
            minAgeMa: 35.0,
            maxAgeMa: 165.0,
            minRadiusKm: 280.0,
            maxRadiusKm: 620.0,
            spatialContext,
            topology,
            rows,
            width,
            height,
            meanCellKm,
            minSpacingKm,
            maxTotal,
            result,
            events,
            ref nextLipId,
            ref nextEventId);

        // C. Kimberlite fields strictly inside thick cold craton keels (Clifford's rule: lithosphere > 160 km).
        var kimberliteCandidates = new List<GridPoint>();
        foreach (var craton in thickCratons)
        {
            // Prefer interior craton cells (including shield and thin-platform zones).
            var interiorCells = new List<GridPoint>();
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    if (architecture.GetCratonId(x, y) == craton.Id && mask.IsLand(new GridPoint(x, y)))
                        interiorCells.Add(new GridPoint(x, y));
                }
            }

            if (interiorCells.Count > 0)
            {
                kimberliteCandidates.Add(craton.Center);
                kimberliteCandidates.Add(interiorCells[_random.Next(interiorCells.Count)]);
            }
        }

        PlaceLipsFromCandidates(
            kimberliteCandidates,
            targetKimberlites,
            LargeIgneousProvinceKind.KimberliteField,
            MagmatismKind.Kimberlite,
            isContinental: true,
            minAgeMa: 75.0,
            maxAgeMa: 1200.0 * (0.45 + 0.55 * options.HistoryDepth),
            minRadiusKm: 75.0,
            maxRadiusKm: 210.0,
            spatialContext,
            topology,
            rows,
            width,
            height,
            meanCellKm,
            minSpacingKm * 0.7,
            maxTotal,
            result,
            events,
            ref nextLipId,
            ref nextEventId);

        // D. Alkaline-carbonatite complexes along craton rims, dated sutures, and ancient aulacogens.
        var alkalineCandidates = new List<GridPoint>();
        foreach (var aulacogen in aulacogens)
        {
            alkalineCandidates.Add(aulacogen.Points[aulacogen.Points.Count / 3]);
            alkalineCandidates.Add(aulacogen.Points[(aulacogen.Points.Count * 2) / 3]);
        }

        foreach (var suture in datedSutures)
        {
            var pt = suture.Points[suture.Points.Count / 2];
            if (mask.IsLand(pt))
                alkalineCandidates.Add(pt);
        }

        PlaceLipsFromCandidates(
            alkalineCandidates,
            targetAlkaline,
            LargeIgneousProvinceKind.AlkalineCarbonatiteComplex,
            MagmatismKind.AlkalineCarbonatite,
            isContinental: true,
            minAgeMa: 90.0,
            maxAgeMa: 1100.0 * (0.45 + 0.55 * options.HistoryDepth),
            minRadiusKm: 65.0,
            maxRadiusKm: 175.0,
            spatialContext,
            topology,
            rows,
            width,
            height,
            meanCellKm,
            minSpacingKm * 0.65,
            maxTotal,
            result,
            events,
            ref nextLipId,
            ref nextEventId);

        return result;
    }

    private void PlaceLipsFromCandidates(
        List<GridPoint> candidates,
        int targetCount,
        LargeIgneousProvinceKind kind,
        MagmatismKind magmatismKind,
        bool isContinental,
        double minAgeMa,
        double maxAgeMa,
        double minRadiusKm,
        double maxRadiusKm,
        MapSpatialContext? spatialContext,
        IGridTopology topology,
        CellMetricRow[] rows,
        int width,
        int height,
        double meanCellKm,
        double minSpacingKm,
        int maxTotal,
        List<LargeIgneousProvince> output,
        List<TectonicEvent> events,
        ref int nextLipId,
        ref int nextEventId)
    {
        if (targetCount <= 0 || candidates.Count == 0 || output.Count >= maxTotal)
            return;

        // Deterministic Fisher-Yates shuffle using stage random stream.
        for (var i = candidates.Count - 1; i > 0; i--)
        {
            var j = _random.Next(i + 1);
            (candidates[i], candidates[j]) = (candidates[j], candidates[i]);
        }

        var placed = 0;
        var effectiveMaxAge = Math.Max(minAgeMa + 10.0, maxAgeMa);

        foreach (var center in candidates)
        {
            if (placed >= targetCount || output.Count >= maxTotal)
                break;

            var tooClose = false;
            foreach (var existing in output)
            {
                if (TectonicSpatialMath.PhysicalDistanceKm(spatialContext, topology, rows, width, height, center, existing.Center) < minSpacingKm)
                {
                    tooClose = true;
                    break;
                }
            }

            if (tooClose)
                continue;

            var ageMa = minAgeMa + _random.NextDouble() * (effectiveMaxAge - minAgeMa);
            var radiusKm = minRadiusKm + _random.NextDouble() * (maxRadiusKm - minRadiusKm);
            var intensity = Math.Clamp(0.58 + _random.NextDouble() * 0.42, 0.45, 1.0);

            output.Add(new LargeIgneousProvince(
                nextLipId++,
                center,
                ageMa,
                radiusKm,
                isContinental,
                kind,
                magmatismKind,
                intensity));

            events.Add(new TectonicEvent(
                nextEventId++,
                TectonicEventKind.Volcanism,
                center,
                ageMa,
                Math.Max(1.5, radiusKm / meanCellKm),
                intensity));

            placed++;
        }
    }

    private List<GridPoint> TraceInlandAulacogen(
        MapMask mask,
        CrustalArchitectureMap architecture,
        MapSpatialContext? spatialContext,
        IGridTopology topology,
        CellMetricRow[] rows,
        GridPoint start,
        int componentId,
        double targetKm,
        double meanCellKm,
        int noiseSeed)
    {
        var points = new List<GridPoint> { start };
        var visited = new HashSet<GridPoint> { start };
        var traveledKm = 0.0;
        var maxSteps = Math.Clamp((int)Math.Ceiling(targetKm / Math.Max(1e-3, meanCellKm)) + 6, 6, Math.Max(6, Math.Max(mask.Width, mask.Height)));
        var current = start;
        var prevDx = 0.0;
        var prevDy = 0.0;

        for (var step = 0; step < maxSteps && traveledKm < targetKm; step++)
        {
            var currentDepth = architecture.GetDistanceToWaterKm(current);
            var bestScore = double.NegativeInfinity;
            GridPoint? bestNext = null;
            var bestStepKm = 0.0;

            foreach (var (dx, dy) in TectonicSpatialMath.EightOffsets)
            {
                if (!topology.TryResolve(current, dx, dy, out var neighbor))
                    continue;
                if (visited.Contains(neighbor) || !mask.IsLand(neighbor) || architecture.GetLandComponentId(neighbor) != componentId)
                    continue;

                var stepKm = TectonicSpatialMath.StepCostKm(rows, current.Y, neighbor.Y, dx, dy);
                var depthGain = (architecture.GetDistanceToWaterKm(neighbor) - currentDepth) / Math.Max(1e-3, stepKm);
                var dirLen = Math.Sqrt(dx * dx + dy * dy);
                var ux = dx / dirLen;
                var uy = dy / dirLen;
                var inertia = step == 0 ? 0.0 : ux * prevDx + uy * prevDy;

                // Reject sharp reversals.
                if (step > 0 && inertia < -0.20)
                    continue;

                var wobble = TectonicNoise.SamplePhysicalField(
                    spatialContext,
                    topology,
                    rows,
                    mask.Width,
                    mask.Height,
                    neighbor.X,
                    neighbor.Y,
                    Math.Max(meanCellKm * 6.0, targetKm * 0.45),
                    noiseSeed,
                    octaves: 2);

                // Prefer advancing inland while smoothly curving; slightly favor craton rims over deep craton cores.
                var cratonPenalty = architecture.GetCratonId(neighbor) > 0 ? -0.18 : 0.12;
                var score = depthGain * 0.95 + inertia * 0.55 + (wobble - 0.5) * 0.45 + cratonPenalty;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestNext = neighbor;
                    bestStepKm = stepKm;
                }
            }

            if (bestNext is null)
                break;

            var ndx = GridTopologyMath.WrappedDeltaX(topology, bestNext.Value.X - current.X);
            var ndy = bestNext.Value.Y - current.Y;
            var len = Math.Sqrt(ndx * ndx + ndy * ndy);
            if (len > 1e-6)
            {
                prevDx = ndx / len;
                prevDy = ndy / len;
            }

            current = bestNext.Value;
            visited.Add(current);
            points.Add(current);
            traveledKm += bestStepKm;
        }

        return points;
    }

    private static List<GridPoint> TraceCurvedPathInsideDomain(
        MapMask mask,
        MapSpatialContext? spatialContext,
        IGridTopology topology,
        CellMetricRow[] rows,
        GridPoint start,
        double initialAngle,
        int targetSteps,
        double meanCellKm,
        int noiseSeed,
        Func<GridPoint, bool> canEnter)
    {
        var points = new List<GridPoint> { start };
        var visited = new HashSet<GridPoint> { start };
        var fx = start.X + 0.5;
        var fy = start.Y + 0.5;
        var angle = initialAngle;
        var wavelengthKm = Math.Max(meanCellKm * 5.0, targetSteps * meanCellKm * 0.65);

        for (var step = 0; step < targetSteps * 2 && points.Count < targetSteps; step++)
        {
            var cx = Math.Clamp((int)Math.Floor(fx), 0, mask.Width - 1);
            var cy = Math.Clamp((int)Math.Floor(fy), 0, mask.Height - 1);
            var turnNoise = TectonicNoise.SamplePhysicalField(
                spatialContext,
                topology,
                rows,
                mask.Width,
                mask.Height,
                cx,
                cy,
                wavelengthKm,
                noiseSeed,
                octaves: 2);
            angle += (turnNoise - 0.5) * 0.55;

            fx += Math.Cos(angle) * 0.75;
            fy += Math.Sin(angle) * 0.75;

            var ny = (int)Math.Floor(fy);
            if (ny < 0 || ny >= mask.Height)
                break;

            var nx = (int)Math.Floor(fx);
            if (topology is CylindricalXTopology)
                nx = GridTopologyMath.NormalizeX(topology, nx);
            else if (nx < 0 || nx >= mask.Width)
                break;

            var next = new GridPoint(nx, ny);
            if (!canEnter(next))
                break;

            if (visited.Add(next))
                points.Add(next);
        }

        return points;
    }

    private OrogenicEpoch[] BuildEpochSchedule(bool isInterCratonic, double historyDepth, double epochAgeBias)
    {
        var shift = epochAgeBias + (historyDepth - 0.8) * 0.55;
        if (isInterCratonic)
        {
            if (shift >= 0.25)
            {
                return
                [
                    OrogenicEpoch.Baikalian,
                    OrogenicEpoch.Caledonian,
                    OrogenicEpoch.Precambrian,
                    OrogenicEpoch.Hercynian,
                    OrogenicEpoch.Baikalian
                ];
            }

            if (shift <= -0.25)
            {
                return
                [
                    OrogenicEpoch.Hercynian,
                    OrogenicEpoch.Mesozoic,
                    OrogenicEpoch.Caledonian,
                    OrogenicEpoch.Hercynian,
                    OrogenicEpoch.Baikalian
                ];
            }

            return
            [
                OrogenicEpoch.Hercynian,
                OrogenicEpoch.Caledonian,
                OrogenicEpoch.Baikalian,
                OrogenicEpoch.Mesozoic,
                OrogenicEpoch.Precambrian
            ];
        }

        // Accretionary margin sutures trend slightly younger than interior inter-cratonic collisions.
        if (shift >= 0.25)
        {
            return
            [
                OrogenicEpoch.Caledonian,
                OrogenicEpoch.Baikalian,
                OrogenicEpoch.Hercynian,
                OrogenicEpoch.Caledonian
            ];
        }

        if (shift <= -0.25)
        {
            return
            [
                OrogenicEpoch.Mesozoic,
                OrogenicEpoch.Hercynian,
                OrogenicEpoch.Mesozoic,
                OrogenicEpoch.Caledonian
            ];
        }

        return
        [
            OrogenicEpoch.Hercynian,
            OrogenicEpoch.Mesozoic,
            OrogenicEpoch.Caledonian,
            OrogenicEpoch.Baikalian
        ];
    }

    private double SampleAgeInEpoch(OrogenicEpoch epoch, double historyDepth)
    {
        var (minMa, maxMa) = TectonicChronology.EpochAgeRange(epoch);
        if (maxMa <= minMa)
            return minMa;

        var u = _random.NextDouble();
        if (epoch == OrogenicEpoch.Precambrian)
            maxMa = TectonicNoise.Lerp(1200.0, 1750.0, Math.Clamp(historyDepth, 0.0, 1.0));

        return minMa + u * Math.Max(5.0, maxMa - minMa);
    }

    private static double ComputeYoungerOuterAge(double innerAgeMa, double historyDepth, int seed)
    {
        var u = TectonicNoise.Hash01(seed, (int)Math.Round(innerAgeMa), 0x3F1);
        OrogenicEpoch outerEpoch;
        if (innerAgeMa > 540.0)
            outerEpoch = u < 0.55 ? OrogenicEpoch.Caledonian : OrogenicEpoch.Hercynian;
        else if (innerAgeMa > 400.0)
            outerEpoch = u < 0.65 ? OrogenicEpoch.Hercynian : OrogenicEpoch.Mesozoic;
        else if (innerAgeMa > 250.0)
            outerEpoch = OrogenicEpoch.Mesozoic;
        else
            outerEpoch = OrogenicEpoch.Mesozoic;

        var (minMa, maxMa) = TectonicChronology.EpochAgeRange(outerEpoch);
        var upper = Math.Min(maxMa, innerAgeMa - 45.0);
        if (upper <= minMa)
            return Math.Max(70.0, innerAgeMa * 0.58);

        var t = TectonicNoise.Hash01(seed + 17, (int)Math.Round(historyDepth * 100.0), 0x3F7);
        return minMa + t * (upper - minMa);
    }

    private static List<IReadOnlyList<GridPoint>> ExtractOrderedComponents(List<GridPoint> points, IGridTopology topology, int minCount)
    {
        var remaining = new HashSet<GridPoint>(points);
        var components = new List<IReadOnlyList<GridPoint>>();

        while (remaining.Count > 0)
        {
            var seed = remaining.OrderBy(p => p.Y).ThenBy(p => p.X).First();
            var cluster = new List<GridPoint>();
            var queue = new Queue<GridPoint>();
            remaining.Remove(seed);
            queue.Enqueue(seed);

            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                cluster.Add(current);
                foreach (var (dx, dy) in TectonicSpatialMath.EightOffsets)
                {
                    if (topology.TryResolve(current, dx, dy, out var neighbor) && remaining.Remove(neighbor))
                        queue.Enqueue(neighbor);
                }
            }

            if (cluster.Count >= minCount)
                components.Add(OrderPolyline(cluster, topology));
        }

        components.Sort((a, b) => b.Count.CompareTo(a.Count));
        return components;
    }

    private static IReadOnlyList<GridPoint> OrderPolyline(List<GridPoint> points, IGridTopology topology)
    {
        if (points.Count <= 2)
            return points.OrderBy(p => p.Y).ThenBy(p => p.X).ToArray();

        var remaining = new HashSet<GridPoint>(points);
        var start = points
            .OrderBy(p => CountNeighbors8(p, remaining, topology))
            .ThenBy(p => p.Y)
            .ThenBy(p => p.X)
            .First();

        var ordered = new List<GridPoint>(points.Count) { start };
        remaining.Remove(start);

        while (remaining.Count > 0)
        {
            var current = ordered[^1];
            GridPoint next = default;
            var bestDistSq = double.PositiveInfinity;
            var found = false;

            foreach (var candidate in remaining)
            {
                var dx = GridTopologyMath.WrappedDeltaX(topology, candidate.X - current.X);
                var dy = candidate.Y - current.Y;
                var distSq = dx * dx + dy * dy;
                if (distSq < bestDistSq ||
                    (found && Math.Abs(distSq - bestDistSq) <= 1e-12 && (candidate.Y < next.Y || (candidate.Y == next.Y && candidate.X < next.X))))
                {
                    bestDistSq = distSq;
                    next = candidate;
                    found = true;
                }
            }

            ordered.Add(next);
            remaining.Remove(next);
        }

        return ordered;
    }

    private static int CountNeighbors8(GridPoint point, HashSet<GridPoint> set, IGridTopology topology)
    {
        var count = 0;
        foreach (var (dx, dy) in TectonicSpatialMath.EightOffsets)
        {
            if (topology.TryResolve(point, dx, dy, out var neighbor) && set.Contains(neighbor))
                count++;
        }

        return count;
    }

    private static Dictionary<int, (int CellCount, double MaxSpanKm)> ComputeMarginBlockStats(
        MapMask mask,
        CrustalArchitectureMap architecture,
        IGridTopology topology,
        CellMetricRow[] rows)
    {
        var width = mask.Width;
        var height = mask.Height;
        var distFromCratonKm = TectonicSpatialMath.ComputeWeightedDistanceKm(
            width,
            height,
            topology,
            rows,
            idx => architecture.GetCratonId(idx % width, idx / width) > 0);

        var stats = new Dictionary<int, (int CellCount, double MaxSpanKm)>();
        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var pt = new GridPoint(x, y);
                if (!mask.IsLand(pt) || architecture.GetCratonId(x, y) > 0)
                    continue;

                var blockId = architecture.GetContinentalBlockId(x, y);
                if (blockId <= 0)
                    continue;

                var dCraton = distFromCratonKm[rowOffset + x];
                var dOcean = architecture.GetDistanceToWaterKm(x, y);
                var spanKm = double.IsFinite(dCraton) ? dCraton + dOcean : dOcean;

                if (stats.TryGetValue(blockId, out var existing))
                    stats[blockId] = (existing.CellCount + 1, Math.Max(existing.MaxSpanKm, spanKm));
                else
                    stats[blockId] = (1, spanKm);
            }
        }

        return stats;
    }

    private static IReadOnlyList<GridPoint> TrimClosedPerimeterRing(
        IReadOnlyList<GridPoint> points,
        IGridTopology topology,
        int seed)
    {
        if (points.Count < 14)
            return points;

        var first = points[0];
        var last = points[^1];
        var dx = GridTopologyMath.WrappedDeltaX(topology, last.X - first.X);
        var dy = last.Y - first.Y;
        var endGapSq = dx * dx + dy * dy;

        // If a craton-to-margin suture closes nearly 360° around a craton, keep an authentic finite arcuate sector
        // (~45%..65% of the loop) instead of a closed concentric ring.
        if (endGapSq > 16.0)
            return points;

        var keepRatio = 0.45 + TectonicNoise.Hash01(first.X, last.Y, seed) * 0.20;
        var keepCount = Math.Clamp((int)Math.Round(points.Count * keepRatio), 4, points.Count - 4);
        var startOffset = (int)Math.Floor(TectonicNoise.Hash01(last.X, first.Y, seed ^ 0x135) * points.Count);
        var arc = new GridPoint[keepCount];
        for (var i = 0; i < keepCount; i++)
            arc[i] = points[(startOffset + i) % points.Count];
        return arc;
    }

    private static ProfileParameters ResolveProfileParameters(TectonicPlateGenerationOptions options) => options.PlanetProfile switch
    {
        TectonicPlanetProfile.YoungActive => new ProfileParameters(
            EpochAgeBias: -0.35,
            AncientDensityScale: 0.78,
            LipDensityScale: 1.35,
            GreenstoneIntensity: 0.72),
        TectonicPlanetProfile.AncientCratonic => new ProfileParameters(
            EpochAgeBias: +0.40,
            AncientDensityScale: 1.25,
            LipDensityScale: 0.88,
            GreenstoneIntensity: 1.25),
        _ => new ProfileParameters(
            EpochAgeBias: 0.0,
            AncientDensityScale: 1.0,
            LipDensityScale: 1.0,
            GreenstoneIntensity: 1.0)
    };

    private readonly record struct ProfileParameters(
        double EpochAgeBias,
        double AncientDensityScale,
        double LipDensityScale,
        double GreenstoneIntensity);
}
