using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;

namespace MapRegionizer.Core.Tectonics;

/// <summary>
/// Synthesizes discrete <see cref="TectonicFeature"/> records, physically classified <see cref="TectonicIsland"/>
/// markers, and mutually consistent downstream scalar fields (<c>Uplift</c>, <c>Subsidence</c>, <c>Volcanism</c>,
/// <c>Seismicity</c>, <c>HeatFlow</c>, <c>SedimentSupply</c>) from real boundaries, multi-age fold belts,
/// extensional rifts, sedimentary basins, mantle plumes, large igneous provinces, and <see cref="CrustFieldMap"/>.
/// </summary>
internal sealed class TectonicFeatureGenerator
{
    private const double MaxScalarFieldValue = 2.5;

    public TectonicFeatureMap Generate(
        MapMask mask,
        CrustalArchitectureMap architecture,
        TectonicHistory history,
        CrustFieldMap crustFields,
        PlateDomainMap plateDomains,
        TectonicBoundaryMap boundaries,
        OrogenProvinceMap orogenProvinces,
        RiftProvinceMap riftProvinces,
        SedimentaryBasinMap sedimentaryBasins,
        IReadOnlyList<Landmass> landmasses,
        MapSpatialContext? spatialContext,
        TectonicPlateGenerationOptions options)
    {
        ArgumentNullException.ThrowIfNull(mask);
        ArgumentNullException.ThrowIfNull(architecture);
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(crustFields);
        ArgumentNullException.ThrowIfNull(plateDomains);
        ArgumentNullException.ThrowIfNull(boundaries);
        ArgumentNullException.ThrowIfNull(orogenProvinces);
        ArgumentNullException.ThrowIfNull(riftProvinces);
        ArgumentNullException.ThrowIfNull(sedimentaryBasins);
        ArgumentNullException.ThrowIfNull(landmasses);
        ArgumentNullException.ThrowIfNull(options);

        var width = mask.Width;
        var height = mask.Height;
        var length = width * height;
        var topology = spatialContext?.GridTopology ?? new CylindricalXTopology(width, height);
        var rows = TectonicSpatialMath.BuildRowMetrics(spatialContext, width, height);
        var totalAreaKm2 = TectonicSpatialMath.ComputeTotalAreaKm2(rows, width);
        var meanCellKm = Math.Max(1e-3, Math.Sqrt(totalAreaKm2 / Math.Max(1, length)));
        var characteristicExtentKm = Math.Max(meanCellKm * 2.0, TectonicSpatialMath.ComputeCharacteristicExtentKm(rows, width));

        var uplift = new double[length];
        var subsidence = new double[length];
        var volcanism = new double[length];
        var seismicity = new double[length];
        var heatFlow = new double[length];
        var sedimentSupply = new double[length];
        var features = new List<TectonicFeature>();
        var nextId = 1;

        // 1. Publish structured TectonicFeature records from authoritative layers (zero synthetic lineament duplication).
        foreach (var craton in architecture.Cratons)
        {
            features.Add(new TectonicFeature(nextId++, TectonicFeatureKind.Craton, [craton.Center], craton.FormationAgeMa, 0.75));
        }

        foreach (var domain in plateDomains.Domains)
        {
            if (domain.IsMicroplate)
                features.Add(new TectonicFeature(nextId++, TectonicFeatureKind.Microplate, [domain.Centroid], 0.0, domain.Activity));
        }

        foreach (var segment in boundaries.Segments)
        {
            var kind = ToFeatureKind(segment.BoundaryMode);
            features.Add(new TectonicFeature(nextId++, kind, segment.Points, 0.0, segment.Activity, segment.Id));

            if (segment.VolcanicArcPoints is { Count: > 0 } arcPoints)
            {
                // Keep SourceSegmentId = null so summary renderers draw overriding-plate volcanic arcs cleanly.
                features.Add(new TectonicFeature(
                    nextId++,
                    TectonicFeatureKind.Arc,
                    arcPoints,
                    0.0,
                    Math.Clamp(segment.Activity * 0.90, 0.35, 1.0),
                    SourceSegmentId: null));
            }
        }

        foreach (var province in orogenProvinces.Provinces)
        {
            features.Add(new TectonicFeature(nextId++, TectonicFeatureKind.Orogen, province.AxisPoints, province.Age, province.Activity, province.SourceBoundarySegmentId));
            if (province.HasOphioliteSuture && province.SuturePoints is { Count: > 0 } suturePoints)
            {
                features.Add(new TectonicFeature(
                    nextId++,
                    TectonicFeatureKind.Suture,
                    suturePoints,
                    province.Age,
                    Math.Clamp(province.Activity * 0.80, 0.25, 1.0),
                    province.SourceBoundarySegmentId));
            }
        }

        foreach (var province in riftProvinces.Provinces)
        {
            var kind = province.Kind == RiftProvinceKind.BackArcExtension
                ? TectonicFeatureKind.BackArcBasin
                : TectonicFeatureKind.Rift;
            var points = province.Segments.Count > 0
                ? province.Segments.Select(s => s.Center).ToArray()
                : province.AxisPoints;
            features.Add(new TectonicFeature(nextId++, kind, points, province.Age, province.Activity, province.SourceBoundarySegmentId));
        }

        foreach (var basin in sedimentaryBasins.Basins)
        {
            var intensity = Math.Clamp(basin.MaxSedimentThicknessKm / 10.0, 0.15, 1.0);
            features.Add(new TectonicFeature(nextId++, TectonicFeatureKind.SedimentaryBasin, [basin.Centroid], basin.AgeMa, intensity));
        }

        if (history.PlumeTracks is { Count: > 0 } plumeTracks)
        {
            foreach (var track in plumeTracks)
            {
                var trackPoints = track.TrackPoints.Count > 0 ? track.TrackPoints : [track.ActiveCenter];
                features.Add(new TectonicFeature(nextId++, TectonicFeatureKind.Hotspot, trackPoints, 0.0, track.Intensity));
            }
        }
        else
        {
            foreach (var lineament in history.Lineaments.Where(l => l.Kind == TectonicFeatureKind.Hotspot && l.Points.Count > 0))
                features.Add(new TectonicFeature(nextId++, TectonicFeatureKind.Hotspot, lineament.Points, lineament.Age, lineament.Intensity));
        }

        if (history.LargeIgneousProvinces is { Count: > 0 } lips)
        {
            foreach (var lip in lips)
                features.Add(new TectonicFeature(nextId++, TectonicFeatureKind.LargeIgneousProvince, [lip.Center], lip.AgeMa, lip.Intensity));
        }

        // 2. Stamp physical-km boundary signals (trench subsidence/seismicity, overriding volcanic arcs, MOR heat/volcanism, collision/transform seismicity).
        StampBoundarySignals(
            width,
            height,
            topology,
            rows,
            plateDomains,
            boundaries,
            meanCellKm,
            characteristicExtentKm,
            uplift,
            subsidence,
            volcanism,
            seismicity,
            heatFlow,
            sedimentSupply);

        // 3. Stamp multi-age, style-aware orogen province signals (Alpine strong vs ancient age-decayed vs reactivated).
        StampOrogenProvinces(width, height, orogenProvinces, uplift, volcanism, seismicity, heatFlow);

        // 4. Stamp extensional rift province signals (active rifts, back-arc extension, decayed aulacogens).
        StampRiftProvinces(mask, riftProvinces, uplift, subsidence, volcanism, seismicity, heatFlow, sedimentSupply);

        // 5. Stamp genetic sedimentary basin subsidence, sediment supply, and geothermal heat flow.
        StampSedimentaryBasins(width, height, sedimentaryBasins, subsidence, heatFlow, sedimentSupply);

        // 6. Stamp mantle plume tracks and large igneous provinces (age-decayed volcanism/heat + plateau uplift).
        StampPlumesAndLips(
            width,
            height,
            topology,
            rows,
            history,
            meanCellKm,
            characteristicExtentKm,
            uplift,
            volcanism,
            heatFlow);

        // 7. Apply gentle crustal & coastal background baselines and clamp to finite non-negative bounds.
        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                var coastalZone = crustFields.GetCoastalZone(x, y);
                if (coastalZone is CoastalZoneKind.Shelf or CoastalZoneKind.Slope or CoastalZoneKind.PassiveMargin)
                {
                    subsidence[idx] += 0.12;
                    sedimentSupply[idx] += 0.18;
                }

                if (crustFields.GetCrust(x, y) == CrustKind.Rift)
                {
                    heatFlow[idx] += 0.06;
                    subsidence[idx] += 0.04;
                }

                if (crustFields.GetProvinceKind(x, y) == TectonicProvinceKind.CratonShield)
                {
                    uplift[idx] += 0.06;
                }

                uplift[idx] = ClampField(uplift[idx]);
                subsidence[idx] = ClampField(subsidence[idx]);
                volcanism[idx] = ClampField(volcanism[idx]);
                seismicity[idx] = ClampField(seismicity[idx]);
                heatFlow[idx] = ClampField(heatFlow[idx]);
                sedimentSupply[idx] = ClampField(sedimentSupply[idx]);
            }
        }

        // 8. Physically classify small landmasses (VolcanicArc, Hotspot, UpliftedRidge, ShelfArchipelago, Microcontinent).
        var islands = ClassifyIslands(
            mask,
            landmasses,
            architecture,
            history,
            crustFields,
            plateDomains,
            boundaries,
            volcanism,
            topology,
            rows,
            meanCellKm,
            options);

        return new TectonicFeatureMap(
            width,
            height,
            features,
            islands,
            uplift,
            subsidence,
            volcanism,
            seismicity,
            heatFlow,
            sedimentSupply);
    }

    private static void StampBoundarySignals(
        int width,
        int height,
        IGridTopology topology,
        CellMetricRow[] rows,
        PlateDomainMap plateDomains,
        TectonicBoundaryMap boundaries,
        double meanCellKm,
        double characteristicExtentKm,
        double[] uplift,
        double[] subsidence,
        double[] volcanism,
        double[] seismicity,
        double[] heatFlow,
        double[] sedimentSupply)
    {
        var length = width * height;
        var morRadiusKm = ClampPhysicalKm(175.0, meanCellKm * 1.15, Math.Min(320.0, characteristicExtentKm * 0.09));
        var trenchRadiusKm = ClampPhysicalKm(135.0, meanCellKm * 1.05, Math.Min(260.0, characteristicExtentKm * 0.08));
        var arcRadiusKm = ClampPhysicalKm(155.0, meanCellKm * 1.15, Math.Min(290.0, characteristicExtentKm * 0.09));
        var faultRadiusKm = ClampPhysicalKm(130.0, meanCellKm * 1.05, Math.Min(240.0, characteristicExtentKm * 0.07));

        // Use per-mechanism max-envelope rasters so dense boundary polylines never stack arbitrarily by pixel count.
        var morField = new double[length];
        var trenchField = new double[length];
        var obliqueTrenchField = new double[length];
        var arcField = new double[length];
        var collisionField = new double[length];
        var transformField = new double[length];
        var extensionalBoundaryField = new double[length];
        var passiveBoundaryField = new double[length];

        foreach (var segment in boundaries.Segments)
        {
            var strength = Math.Clamp(segment.Activity, 0.20, 1.35);
            switch (segment.BoundaryMode)
            {
                case BoundaryMode.MidOceanRidge:
                    StampPolylineMax(segment.Points, morRadiusKm, strength, width, height, topology, rows, morField);
                    break;
                case BoundaryMode.OceanOceanSubduction:
                case BoundaryMode.OceanContinentSubduction:
                    StampPolylineMax(segment.Points, trenchRadiusKm, strength, width, height, topology, rows, trenchField);
                    if (segment.VolcanicArcPoints is { Count: > 0 } arcPoints)
                        StampPolylineMax(arcPoints, arcRadiusKm, strength, width, height, topology, rows, arcField, plateDomains, segment.OverridingPlate);
                    break;
                case BoundaryMode.ObliqueSubduction:
                case BoundaryMode.AccretionaryBoundary:
                    StampPolylineMax(segment.Points, trenchRadiusKm, strength, width, height, topology, rows, trenchField);
                    StampPolylineMax(segment.Points, trenchRadiusKm, strength, width, height, topology, rows, obliqueTrenchField);
                    if (segment.VolcanicArcPoints is { Count: > 0 } obliqueArcPoints)
                        StampPolylineMax(obliqueArcPoints, arcRadiusKm, strength * 0.90, width, height, topology, rows, arcField, plateDomains, segment.OverridingPlate);
                    break;
                case BoundaryMode.ContinentContinentCollision:
                case BoundaryMode.Transpression:
                    StampPolylineMax(segment.Points, faultRadiusKm, strength, width, height, topology, rows, collisionField);
                    break;
                case BoundaryMode.ContinentalRift:
                case BoundaryMode.Transtension:
                case BoundaryMode.BackArcSpreading:
                    StampPolylineMax(segment.Points, faultRadiusKm, strength, width, height, topology, rows, extensionalBoundaryField);
                    break;
                case BoundaryMode.PassiveMargin:
                    StampPolylineMax(segment.Points, faultRadiusKm, strength, width, height, topology, rows, passiveBoundaryField);
                    break;
                case BoundaryMode.PureTransform:
                case BoundaryMode.DiffuseIntraplateBoundary:
                case BoundaryMode.MixedSegmentBoundary:
                    StampPolylineMax(segment.Points, faultRadiusKm, strength, width, height, topology, rows, transformField);
                    break;
            }
        }

        for (var i = 0; i < length; i++)
        {
            if (morField[i] > 0.0)
            {
                var v = morField[i];
                uplift[i] += 0.28 * v;
                heatFlow[i] += 1.05 * v;
                volcanism[i] += 0.56 * v;
                seismicity[i] += 0.62 * v;
            }

            if (trenchField[i] > 0.0)
            {
                var v = trenchField[i];
                subsidence[i] += 0.95 * v;
                seismicity[i] += 1.15 * v;
            }

            if (obliqueTrenchField[i] > 0.0)
            {
                uplift[i] += 0.20 * obliqueTrenchField[i];
            }

            if (arcField[i] > 0.0)
            {
                var v = arcField[i];
                volcanism[i] += 1.05 * v;
                heatFlow[i] += 0.54 * v;
                uplift[i] += 0.34 * v;
                seismicity[i] += 0.42 * v;
            }

            if (collisionField[i] > 0.0)
            {
                var v = collisionField[i];
                uplift[i] += 0.26 * v;
                seismicity[i] += 1.05 * v;
            }

            if (transformField[i] > 0.0)
            {
                var v = transformField[i];
                seismicity[i] += 0.85 * v;
                uplift[i] += 0.09 * v;
            }

            if (extensionalBoundaryField[i] > 0.0)
            {
                seismicity[i] += 0.48 * extensionalBoundaryField[i];
            }

            if (passiveBoundaryField[i] > 0.0)
            {
                var v = passiveBoundaryField[i];
                sedimentSupply[i] += 0.26 * v;
                subsidence[i] += 0.14 * v;
            }
        }
    }

    private static void StampOrogenProvinces(
        int width,
        int height,
        OrogenProvinceMap provinces,
        double[] uplift,
        double[] volcanism,
        double[] seismicity,
        double[] heatFlow)
    {
        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                var influence = provinces.GetInfluence(x, y);
                var strength = provinces.GetStrength(x, y);
                if (influence <= 0.0 && strength <= 0.0)
                    continue;

                var axis = provinces.GetAxis(x, y);
                var epoch = provinces.GetEpoch(x, y);
                var style = provinces.GetStyle(x, y);

                if (epoch == OrogenicEpoch.Alpine)
                {
                    uplift[idx] += strength * 0.72 + influence * 0.18;
                    seismicity[idx] += axis * 0.32 + strength * 0.18;
                    if (style == OrogenStyle.SubductionArc)
                    {
                        volcanism[idx] += axis * 0.32 + influence * 0.14;
                        heatFlow[idx] += influence * 0.24;
                    }
                    else if (style == OrogenStyle.Collisional)
                    {
                        heatFlow[idx] += axis * 0.16;
                    }
                }
                else if (style == OrogenStyle.IntraplateReactivated)
                {
                    uplift[idx] += strength * 0.58 + influence * 0.14;
                    seismicity[idx] += axis * 0.26 + strength * 0.12;
                }
                else
                {
                    // Ancient eroded fold belts (Urals, Appalachians, Caledonides): gentle age-decayed residual relief, very low seismicity.
                    uplift[idx] += strength * 0.48 + influence * 0.08;
                    seismicity[idx] += axis * 0.03;
                }
            }
        }
    }

    private static void StampRiftProvinces(
        MapMask mask,
        RiftProvinceMap provinces,
        double[] uplift,
        double[] subsidence,
        double[] volcanism,
        double[] seismicity,
        double[] heatFlow,
        double[] sedimentSupply)
    {
        var width = mask.Width;
        var height = mask.Height;
        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                var influence = provinces.GetRiftInfluence(x, y);
                var graben = provinces.GetGrabenMask(x, y);
                var shoulder = provinces.GetShoulderUpliftMask(x, y);
                var heat = provinces.GetHeatFlowMask(x, y);
                var breakup = provinces.GetBreakupMask(x, y);
                if (influence <= 0.0 && graben <= 0.0 && shoulder <= 0.0 && heat <= 0.0)
                    continue;

                subsidence[idx] += graben * 0.72 + influence * 0.16;
                uplift[idx] += shoulder * 0.34;
                heatFlow[idx] += heat * 0.68;
                volcanism[idx] += heat * 0.20;
                seismicity[idx] += breakup * 0.20 + graben * 0.12;
                sedimentSupply[idx] += graben * (mask.IsLand(new GridPoint(x, y)) ? 0.16 : 0.06);
            }
        }
    }

    private static void StampSedimentaryBasins(
        int width,
        int height,
        SedimentaryBasinMap basins,
        double[] subsidence,
        double[] heatFlow,
        double[] sedimentSupply)
    {
        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                var kind = basins.GetBasinKind(x, y);
                if (kind == SedimentaryBasinKind.None)
                    continue;

                var thicknessKm = basins.GetSedimentThicknessKm(x, y);
                if (thicknessKm <= 0.05)
                    continue;

                var norm = Math.Clamp(thicknessKm / 10.0, 0.0, 1.2);
                var (subWeight, sedWeight, heatWeight) = kind switch
                {
                    SedimentaryBasinKind.PassiveMargin => (0.34, 0.62, 0.04),
                    SedimentaryBasinKind.Foreland => (0.44, 0.68, 0.04),
                    SedimentaryBasinKind.IntracratonicSag => (0.28, 0.48, 0.0),
                    SedimentaryBasinKind.RiftGraben => (0.36, 0.56, 0.18),
                    SedimentaryBasinKind.Aulacogen => (0.42, 0.58, 0.08),
                    SedimentaryBasinKind.BackArc => (0.46, 0.58, 0.24),
                    SedimentaryBasinKind.Intermontane => (0.26, 0.52, 0.04),
                    _ => (0.0, 0.0, 0.0)
                };

                subsidence[idx] += norm * subWeight;
                sedimentSupply[idx] += norm * sedWeight;
                if (heatWeight > 0.0)
                    heatFlow[idx] += norm * heatWeight;
            }
        }
    }

    private static void StampPlumesAndLips(
        int width,
        int height,
        IGridTopology topology,
        CellMetricRow[] rows,
        TectonicHistory history,
        double meanCellKm,
        double characteristicExtentKm,
        double[] uplift,
        double[] volcanism,
        double[] heatFlow)
    {
        var length = width * height;
        var plumeVolc = new double[length];
        var plumeHeat = new double[length];
        var plumeUplift = new double[length];

        if (history.PlumeTracks is { Count: > 0 } tracks)
        {
            foreach (var track in tracks)
            {
                var count = Math.Min(track.TrackPoints.Count, track.TrackAgesMa.Count);
                for (var k = 0; k < count; k++)
                {
                    var pt = track.TrackPoints[k];
                    var ageMa = Math.Max(0.0, track.TrackAgesMa[k]);
                    var ageDecay = Math.Exp(-ageMa / 55.0);
                    if (ageDecay < 0.08)
                        continue;

                    var radiusKm = ClampPhysicalKm(
                        ageMa <= 15.0 ? 185.0 : 125.0,
                        meanCellKm * 1.05,
                        Math.Min(340.0, characteristicExtentKm * 0.10));
                    var strength = Math.Clamp(track.Intensity, 0.30, 1.25) * ageDecay;
                    StampDiscMax(pt, radiusKm, strength * 0.92, width, height, topology, rows, plumeVolc);
                    StampDiscMax(pt, radiusKm, strength * 0.55, width, height, topology, rows, plumeHeat);
                    StampDiscMax(pt, radiusKm, strength * 0.28, width, height, topology, rows, plumeUplift);
                }
            }
        }
        else
        {
            foreach (var lineament in history.Lineaments.Where(l => l.Kind == TectonicFeatureKind.Hotspot && l.Points.Count > 0))
            {
                var radiusKm = ClampPhysicalKm(160.0, meanCellKm * 1.05, Math.Min(300.0, characteristicExtentKm * 0.09));
                var center = lineament.Points[0];
                var strength = Math.Clamp(lineament.Intensity, 0.30, 1.2);
                StampDiscMax(center, radiusKm, strength * 0.85, width, height, topology, rows, plumeVolc);
                StampDiscMax(center, radiusKm, strength * 0.45, width, height, topology, rows, plumeHeat);
                StampDiscMax(center, radiusKm, strength * 0.24, width, height, topology, rows, plumeUplift);
            }
        }

        if (history.LargeIgneousProvinces is { Count: > 0 } lips)
        {
            foreach (var lip in lips)
            {
                var radiusKm = ClampPhysicalKm(lip.RadiusKm, meanCellKm * 1.10, Math.Min(650.0, characteristicExtentKm * 0.16));
                var ageDecay = Math.Exp(-Math.Max(0.0, lip.AgeMa) / 55.0);
                var intensity = Math.Clamp(lip.Intensity, 0.35, 1.25);

                if (ageDecay >= 0.10)
                {
                    StampDiscMax(lip.Center, radiusKm, intensity * ageDecay * 0.62, width, height, topology, rows, plumeVolc);
                    StampDiscMax(lip.Center, radiusKm, intensity * ageDecay * 0.42, width, height, topology, rows, plumeHeat);
                }

                if (lip.Kind is LargeIgneousProvinceKind.ContinentalFloodBasalt or LargeIgneousProvinceKind.OceanicPlateau)
                {
                    var plateauRelief = intensity * (0.10 + 0.18 * ageDecay);
                    StampDiscMax(lip.Center, radiusKm, plateauRelief, width, height, topology, rows, plumeUplift);
                }
            }
        }

        for (var i = 0; i < length; i++)
        {
            volcanism[i] += plumeVolc[i];
            heatFlow[i] += plumeHeat[i];
            uplift[i] += plumeUplift[i];
        }
    }

    private static IReadOnlyList<TectonicIsland> ClassifyIslands(
        MapMask mask,
        IReadOnlyList<Landmass> landmasses,
        CrustalArchitectureMap architecture,
        TectonicHistory history,
        CrustFieldMap crustFields,
        PlateDomainMap plateDomains,
        TectonicBoundaryMap boundaries,
        double[] volcanism,
        IGridTopology topology,
        CellMetricRow[] rows,
        double meanCellKm,
        TectonicPlateGenerationOptions options)
    {
        var width = mask.Width;
        var height = mask.Height;
        var length = width * height;
        var maxArea = Math.Max(8.0, width * height * 0.01);

        var candidateLandmasses = landmasses
            .Where(l => l.Shape.Area <= maxArea)
            .ToArray();
        if (candidateLandmasses.Length == 0)
            return [];

        var cratonLandCompIds = architecture.Cratons
            .Select(c => c.LandComponentId)
            .ToHashSet();
        var compById = architecture.LandComponents.ToDictionary(c => c.Id);
        var landCompSpan = architecture.LandComponentIdSpan;

        // Identify major landmasses (area > maxArea or craton-bearing) so we can detect continental-shelf archipelagos.
        var majorComponentIds = new HashSet<int>(cratonLandCompIds);
        foreach (var comp in architecture.LandComponents)
        {
            if (comp.IsMajorContinent || comp.CellCount > maxArea)
                majorComponentIds.Add(comp.Id);
        }

        var majorLandMask = new bool[length];
        var anyMajor = false;
        for (var i = 0; i < length; i++)
        {
            var cid = landCompSpan[i];
            if (cid > 0 && majorComponentIds.Contains(cid))
            {
                majorLandMask[i] = true;
                anyMajor = true;
            }
        }

        var arcMaxKm = Math.Max(meanCellKm * 1.45, 240.0);
        var plumeMaxKm = Math.Max(meanCellKm * 1.50, 280.0);
        var ridgeMaxKm = Math.Max(meanCellKm * 1.35, 220.0);
        var shelfMaxKm = Math.Max(meanCellKm * 2.20, 420.0 * Math.Clamp(options.ShelfWidthFactor, 0.5, 2.0));

        var distToArcKm = ComputeDistanceToPointsKm(
            width, height, topology, rows,
            boundaries.Segments.Where(s => s.VolcanicArcPoints is { Count: > 0 }).SelectMany(s => s.VolcanicArcPoints!),
            maxDistanceKm: arcMaxKm * 1.4);

        var distToTrenchKm = ComputeDistanceToPointsKm(
            width, height, topology, rows,
            boundaries.Segments
                .Where(s => s.BoundaryMode is BoundaryMode.OceanOceanSubduction or BoundaryMode.OceanContinentSubduction or BoundaryMode.ObliqueSubduction or BoundaryMode.AccretionaryBoundary)
                .SelectMany(s => s.Points),
            maxDistanceKm: Math.Max(arcMaxKm, meanCellKm * 2.5));

        var distToMorKm = ComputeDistanceToPointsKm(
            width, height, topology, rows,
            boundaries.Segments
                .Where(s => s.BoundaryMode == BoundaryMode.MidOceanRidge)
                .SelectMany(s => s.Points),
            maxDistanceKm: ridgeMaxKm * 1.4);

        var plumePoints = new List<GridPoint>();
        if (history.PlumeTracks is { Count: > 0 } plumeTracks)
        {
            foreach (var track in plumeTracks)
                plumePoints.AddRange(track.TrackPoints);
        }
        else
        {
            plumePoints.AddRange(history.Hotspots);
        }

        if (history.LargeIgneousProvinces is { Count: > 0 } lips)
        {
            foreach (var lip in lips)
            {
                if (lip.Kind == LargeIgneousProvinceKind.OceanicPlateau)
                    plumePoints.Add(lip.Center);
            }
        }

        var distToPlumeKm = ComputeDistanceToPointsKm(
            width, height, topology, rows,
            plumePoints,
            maxDistanceKm: plumeMaxKm * 1.4);

        var distToMajorContinentKm = anyMajor
            ? TectonicSpatialMath.ComputeWeightedDistanceKm(width, height, topology, rows, i => majorLandMask[i], maxDistanceKm: shelfMaxKm * 1.3)
            : Fill(length, double.PositiveInfinity);

        // Index land cells by component ID so each island evaluates all its own cells cleanly without full-grid scans.
        var cellsByComponent = new Dictionary<int, List<GridPoint>>();
        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var cid = landCompSpan[rowOffset + x];
                if (cid <= 0 || majorComponentIds.Contains(cid))
                    continue;

                if (!cellsByComponent.TryGetValue(cid, out var list))
                {
                    list = [];
                    cellsByComponent[cid] = list;
                }

                list.Add(new GridPoint(x, y));
            }
        }

        var baseDomains = architecture.BaseDomainSpan;
        var islands = new List<TectonicIsland>(candidateLandmasses.Length);

        foreach (var landmass in candidateLandmasses)
        {
            var centerCoordinate = landmass.Shape.Centroid.Coordinate;
            var center = new GridPoint(
                Math.Clamp((int)Math.Round(centerCoordinate.X), 0, width - 1),
                Math.Clamp((int)Math.Round(centerCoordinate.Y), 0, height - 1));

            // Snap center onto an actual land cell of the island if the polygon centroid fell in a bay.
            if (!mask.IsLand(center))
            {
                center = FindNearestLandCell(mask, center, topology) ?? center;
            }

            var compId = landCompSpan[center.Y * width + center.X];
            if (compId > 0 && cratonLandCompIds.Contains(compId))
                continue;

            var islandCells = compId > 0 && cellsByComponent.TryGetValue(compId, out var foundCells) && foundCells.Count > 0
                ? (IReadOnlyList<GridPoint>)foundCells
                : [center];

            var minArcKm = double.PositiveInfinity;
            var minPlumeKm = double.PositiveInfinity;
            var minMorKm = double.PositiveInfinity;
            var minTrenchKm = double.PositiveInfinity;
            var minMajorKm = double.PositiveInfinity;
            var hasArcCrust = false;
            var hasHotspotMagma = false;
            var hasMorMagma = false;
            var maxVolc = 0.0;
            var adjacentWaterCells = 0;
            var shelfOrShallowWaterCells = 0;

            foreach (var cell in islandCells)
            {
                var idx = cell.Y * width + cell.X;
                if (distToArcKm[idx] < minArcKm) minArcKm = distToArcKm[idx];
                if (distToPlumeKm[idx] < minPlumeKm) minPlumeKm = distToPlumeKm[idx];
                if (distToMorKm[idx] < minMorKm) minMorKm = distToMorKm[idx];
                if (distToTrenchKm[idx] < minTrenchKm) minTrenchKm = distToTrenchKm[idx];
                if (distToMajorContinentKm[idx] < minMajorKm) minMajorKm = distToMajorContinentKm[idx];

                var cKind = crustFields.GetCrust(cell);
                var pKind = crustFields.GetProvinceKind(cell);
                var mKind = crustFields.GetMagmatismKind(cell);

                if (cKind == CrustKind.Arc || pKind == TectonicProvinceKind.OceanicArc || mKind == MagmatismKind.CalcAlkalineArc)
                    hasArcCrust = true;
                if (mKind == MagmatismKind.OceanHotspot || pKind == TectonicProvinceKind.OceanicPlateau)
                    hasHotspotMagma = true;
                if (mKind == MagmatismKind.MidOceanRidge || pKind == TectonicProvinceKind.MidOceanRidge)
                    hasMorMagma = true;
                if (volcanism[idx] > maxVolc)
                    maxVolc = volcanism[idx];

                foreach (var (dx, dy) in TectonicSpatialMath.EightOffsets)
                {
                    if (!topology.TryResolve(cell, dx, dy, out var neighbor))
                        continue;

                    if (mask.IsLand(neighbor))
                        continue;

                    var nIdx = neighbor.Y * width + neighbor.X;
                    var nDom = (BaseCrustalDomainKind)baseDomains[nIdx];
                    if (nDom == BaseCrustalDomainKind.InlandWater)
                        continue;

                    adjacentWaterCells++;
                    var nCoastal = crustFields.GetCoastalZone(neighbor);
                    if (nDom is BaseCrustalDomainKind.ContinentalShelf or BaseCrustalDomainKind.ContinentalSlope ||
                        nCoastal is CoastalZoneKind.Shelf or CoastalZoneKind.ShallowSea)
                    {
                        shelfOrShallowWaterCells++;
                    }
                }
            }

            var shelfFraction = adjacentWaterCells > 0
                ? shelfOrShallowWaterCells / (double)adjacentWaterCells
                : 0.0;

            IslandKind kind;
            if (minArcKm <= arcMaxKm || hasArcCrust)
            {
                kind = IslandKind.VolcanicArc;
            }
            else if (minPlumeKm <= plumeMaxKm || hasHotspotMagma || (shelfFraction < 0.35 && maxVolc >= 0.45))
            {
                kind = IslandKind.Hotspot;
            }
            else if (minMorKm <= ridgeMaxKm || hasMorMagma)
            {
                kind = IslandKind.UpliftedRidge;
            }
            else if (anyMajor &&
                     minMajorKm <= shelfMaxKm &&
                     minTrenchKm > meanCellKm * 1.1 &&
                     shelfFraction >= 0.45 &&
                     landmass.Shape.Area <= maxArea * 0.75)
            {
                kind = IslandKind.ShelfArchipelago;
            }
            else
            {
                kind = IslandKind.Microcontinent;
            }

            islands.Add(new TectonicIsland(center, kind, landmass.Shape.Area, plateDomains.GetPlate(center)));
        }

        return islands;
    }

    private static GridPoint? FindNearestLandCell(MapMask mask, GridPoint start, IGridTopology topology)
    {
        for (var r = 1; r <= 4; r++)
        {
            for (var dy = -r; dy <= r; dy++)
            {
                for (var dx = -r; dx <= r; dx++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r)
                        continue;

                    if (topology.TryResolve(start, dx, dy, out var candidate) && mask.IsLand(candidate))
                        return candidate;
                }
            }
        }

        return null;
    }

    private static double[] ComputeDistanceToPointsKm(
        int width,
        int height,
        IGridTopology topology,
        CellMetricRow[] rows,
        IEnumerable<GridPoint> points,
        double maxDistanceKm)
    {
        var length = width * height;
        var mask = new bool[length];
        var any = false;
        foreach (var pt in points)
        {
            if (pt.X < 0 || pt.X >= width || pt.Y < 0 || pt.Y >= height)
                continue;

            mask[pt.Y * width + pt.X] = true;
            any = true;
        }

        if (!any)
            return Fill(length, double.PositiveInfinity);

        return TectonicSpatialMath.ComputeWeightedDistanceKm(width, height, topology, rows, i => mask[i], maxDistanceKm);
    }

    private static void StampPolylineMax(
        IReadOnlyList<GridPoint> points,
        double radiusKm,
        double value,
        int width,
        int height,
        IGridTopology topology,
        CellMetricRow[] rows,
        double[] target,
        PlateDomainMap? plateDomains = null,
        TectonicPlateId? restrictToPlate = null)
    {
        if (points.Count == 0 || value <= 0.0 || radiusKm <= 0.0)
            return;

        foreach (var pt in points)
            StampDiscMax(pt, radiusKm, value, width, height, topology, rows, target, plateDomains, restrictToPlate);
    }

    private static void StampDiscMax(
        GridPoint center,
        double radiusKm,
        double value,
        int width,
        int height,
        IGridTopology topology,
        CellMetricRow[] rows,
        double[] target,
        PlateDomainMap? plateDomains = null,
        TectonicPlateId? restrictToPlate = null)
    {
        if (value <= 0.0 || radiusKm <= 0.0)
            return;

        var stepX = Math.Max(1e-3, rows[center.Y].StepXKm);
        var stepY = Math.Max(1e-3, rows[center.Y].StepYKm);
        var radiusX = Math.Min(width / 2, Math.Max(1, (int)Math.Ceiling(radiusKm / stepX)));
        var radiusY = Math.Max(1, (int)Math.Ceiling(radiusKm / stepY));

        for (var dy = -radiusY; dy <= radiusY; dy++)
        {
            for (var dx = -radiusX; dx <= radiusX; dx++)
            {
                if (!topology.TryResolve(center, dx, dy, out var pt))
                    continue;
                if (restrictToPlate.HasValue && plateDomains is not null && plateDomains.GetPlate(pt) != restrictToPlate.Value)
                    continue;

                var dKm = Math.Sqrt(dx * dx * stepX * stepX + dy * dy * stepY * stepY);
                if (dKm > radiusKm)
                    continue;

                var falloff = TectonicNoise.SmoothStep(1.0 - dKm / radiusKm);
                var v = value * falloff;
                var idx = pt.Y * width + pt.X;
                if (v > target[idx])
                    target[idx] = v;
            }
        }
    }

    private static TectonicFeatureKind ToFeatureKind(BoundaryMode mode) => mode switch
    {
        BoundaryMode.OceanOceanSubduction or
        BoundaryMode.OceanContinentSubduction or
        BoundaryMode.ObliqueSubduction or
        BoundaryMode.AccretionaryBoundary => TectonicFeatureKind.Trench,
        BoundaryMode.ContinentContinentCollision or
        BoundaryMode.Transpression => TectonicFeatureKind.Orogen,
        BoundaryMode.ContinentalRift or
        BoundaryMode.Transtension => TectonicFeatureKind.Rift,
        BoundaryMode.MidOceanRidge => TectonicFeatureKind.Ridge,
        BoundaryMode.BackArcSpreading => TectonicFeatureKind.BackArcBasin,
        BoundaryMode.PassiveMargin => TectonicFeatureKind.PassiveMargin,
        _ => TectonicFeatureKind.Suture
    };

    private static double ClampPhysicalKm(double desiredKm, double minKm, double maxKm)
    {
        var effectiveMax = Math.Max(minKm, maxKm);
        return Math.Clamp(desiredKm, minKm, effectiveMax);
    }

    private static double ClampField(double value) =>
        double.IsFinite(value) ? Math.Clamp(value, 0.0, MaxScalarFieldValue) : 0.0;

    private static double[] Fill(int length, double value)
    {
        var result = new double[length];
        Array.Fill(result, value);
        return result;
    }
}
