using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;

namespace MapRegionizer.Core.Terrain;

internal sealed class LakeLevelGenerator
{
    public ElevationMap Generate(
        MapMask mask,
        ElevationMap baseTerrain,
        CrustFieldMap crustFields,
        TectonicBoundaryMap boundaries,
        RiftProvinceMap riftProvinces,
        TectonicFeatureMap features,
        WaterBodyTopology waterBodyTopology,
        GeneratedLakeMap generatedLakes,
        ElevationGenerationOptions options,
        IGridTopology? topology = null,
        CrustalArchitectureMap? crustalArchitecture = null,
        OrogenProvinceMap? orogenProvinces = null,
        SedimentaryBasinMap? sedimentaryBasins = null,
        MapSpatialContext? spatialContext = null,
        int seed = 0)
    {
        topology ??= spatialContext?.GridTopology ?? new CylindricalXTopology(mask.Width, mask.Height);
        var metrics = TerrainSpatialMetrics.Create(mask.Width, mask.Height, spatialContext, topology);
        var noise3D = new TerrainNoise3D(seed, metrics);

        var length = mask.Width * mask.Height;
        var elevation = baseTerrain.ElevationMetersSpan.ToArray();
        var baseElevation = baseTerrain.BaseElevationMetersSpan.ToArray();
        var tectonicElevation = baseTerrain.TectonicElevationMetersSpan.ToArray();
        var roughness = baseTerrain.RoughnessSpan.ToArray();
        var erosionMask = baseTerrain.ErosionMaskSpan.ToArray();
        var terrainClasses = baseTerrain.TerrainClassSpan.ToArray();
        var mountainPassPotential = baseTerrain.MountainPassPotentialSpan.ToArray();
        var ridgeContinuity = baseTerrain.RidgeContinuitySpan.ToArray();
        var foothillInfluence = baseTerrain.FoothillInfluenceSpan.ToArray();
        var basinInfluence = baseTerrain.BasinInfluenceSpan.ToArray();
        var waterSurface = Enumerable.Repeat(double.NaN, length).ToArray();

        var distanceToLandKm = crustalArchitecture is not null
            ? crustalArchitecture.DistanceToLandKmSpan.ToArray()
            : metrics.ComputeDistanceKm(mask, sourceIsLand: true);
        var distanceToWaterKm = crustalArchitecture is not null
            ? crustalArchitecture.DistanceToWaterKmSpan.ToArray()
            : metrics.ComputeDistanceKm(mask, sourceIsLand: false);
        var landEnclosure = metrics.BuildLandEnclosureFieldKm(mask, sigmaKm: 320.0);

        var volcanism = ElevationSignalMath.BuildTerrainSignal(features, features.GetVolcanism, 4, 0.13, 1.15, topology);
        var heatFlow = ElevationSignalMath.BuildTerrainSignal(features, features.GetHeatFlow, 8, 0.22, 1.4, topology);
        var sedimentSupply = ElevationSignalMath.BuildTerrainSignal(features, features.GetSedimentSupply, 7, 0.24, 1.35, topology);
        var riftProvince = ElevationSignalMath.BuildRiftProvinceSignal(riftProvinces, riftProvinces.GetRiftInfluence, 5, 0.035, 0.92, topology);
        var riftGraben = ElevationSignalMath.BuildRiftProvinceSignal(riftProvinces, riftProvinces.GetGrabenMask, 2, 0.05, 1.04, topology);

        _ = orogenProvinces;

        var waterSurfaces = ApplyWaterSurfaceLevels(
            mask,
            waterBodyTopology,
            generatedLakes,
            boundaries,
            riftProvinces,
            sedimentaryBasins,
            elevation,
            waterSurface,
            riftProvince,
            riftGraben,
            volcanism,
            heatFlow,
            ridgeContinuity,
            foothillInfluence,
            roughness,
            options,
            metrics,
            noise3D);

        Array.Clear(terrainClasses);
        TerrainClassifier.ClassifyTerrain(
            mask,
            crustFields,
            sedimentaryBasins,
            metrics,
            noise3D,
            elevation,
            roughness,
            distanceToLandKm,
            distanceToWaterKm,
            landEnclosure,
            sedimentSupply,
            heatFlow,
            basinInfluence,
            foothillInfluence,
            ridgeContinuity,
            ridgeMask: null,
            subductionMask: null,
            riftProvince,
            riftGraben,
            terrainClasses);

        return new ElevationMap(
            mask.Width,
            mask.Height,
            elevation,
            baseElevation,
            tectonicElevation,
            roughness,
            erosionMask,
            terrainClasses,
            mountainPassPotential,
            ridgeContinuity,
            foothillInfluence,
            basinInfluence,
            elevation.ToArray(),
            waterSurface,
            waterSurfaces);
    }

    private static WaterSurfaceMap ApplyWaterSurfaceLevels(
        MapMask mask,
        WaterBodyTopology waterBodyTopology,
        GeneratedLakeMap generatedLakes,
        TectonicBoundaryMap boundaries,
        RiftProvinceMap riftProvinces,
        SedimentaryBasinMap? sedimentaryBasins,
        double[] elevation,
        double[] waterSurface,
        double[] riftProvince,
        double[] riftGraben,
        double[] volcanism,
        double[] heatFlow,
        double[] ridgeContinuity,
        double[] foothillInfluence,
        double[] roughness,
        ElevationGenerationOptions options,
        TerrainSpatialMetrics metrics,
        TerrainNoise3D noise3D)
    {
        var topology = metrics.Topology;
        var faultContext = BuildLakeFaultContext(boundaries, riftProvinces, metrics);
        var bodyCells = new Dictionary<int, List<GridPoint>>();
        var generatedBodies = generatedLakes.Bodies.ToDictionary(b => b.Id.Value);
        bool IsHydrologyWater(GridPoint point) => !mask.IsLand(point) || generatedLakes.Contains(point);

        for (var y = 0; y < mask.Height; y++)
        {
            for (var x = 0; x < mask.Width; x++)
            {
                if (mask.IsLand(new GridPoint(x, y)))
                    continue;

                var id = waterBodyTopology.GetWaterBodyId(x, y)?.Value ?? 1;
                if (!bodyCells.TryGetValue(id, out var cells))
                {
                    cells = [];
                    bodyCells[id] = cells;
                }

                cells.Add(new GridPoint(x, y));
            }
        }

        foreach (var generated in generatedLakes.Bodies)
        {
            if (!bodyCells.TryGetValue(generated.Id.Value, out var cells))
            {
                cells = [];
                bodyCells[generated.Id.Value] = cells;
            }

            cells.AddRange(generated.Cells);
        }

        var surfaces = new List<WaterBodySurface>();
        foreach (var (idValue, cells) in bodyCells)
        {
            var id = new WaterBodyId(idValue);
            var generatedBody = generatedBodies.GetValueOrDefault(idValue);
            var classification = waterBodyTopology.GetClassification(id);
            var kind = generatedBody is not null ? WaterBodyKind.InlandLake : classification?.Kind ?? WaterBodyKind.Ocean;
            var shoreline = FindShoreline(mask, cells, IsHydrologyWater, topology);
            var lakeMetrics = ComputeLakeMetrics(
                id,
                kind,
                cells,
                shoreline,
                elevation,
                riftProvince,
                riftGraben,
                volcanism,
                heatFlow,
                ridgeContinuity,
                foothillInfluence,
                roughness,
                sedimentaryBasins,
                faultContext,
                mask.Width,
                options,
                metrics);
            var margin = ComputeLakeSurfaceMargin(lakeMetrics.AreaKm2, metrics.TotalAreaKm2, options);
            var spillElevation = shoreline.Count > 0
                ? Percentile(shoreline.Select(p => elevation[p.Y * mask.Width + p.X]).ToList(), options.LakeSurfacePercentile)
                : options.MinLandElevationMeters + margin;

            var surface = kind switch
            {
                WaterBodyKind.Ocean => 0.0,
                WaterBodyKind.OceanSea => Math.Min(options.MaxSeaElevationMeters, -1.0),
                _ => Math.Max(options.MinLandElevationMeters, spillElevation - margin)
            };

            var maxDepth = kind is WaterBodyKind.InlandLake or WaterBodyKind.InlandSea
                ? ComputeLakeMaxDepth(lakeMetrics, options)
                : Math.Max(0.0, surface - cells.Min(p => elevation[p.Y * mask.Width + p.X]));
            if (generatedBody is not null)
                maxDepth = Math.Min(maxDepth, Math.Max(options.MinLakeDepthMeters, generatedBody.MaxDepthMeters));

            foreach (var cell in cells)
                waterSurface[cell.Y * mask.Width + cell.X] = surface;

            if (kind is WaterBodyKind.InlandLake or WaterBodyKind.InlandSea)
            {
                if (options.PreserveInlandWaterMask || !options.AllowLakeExpansion)
                    LiftShorelineRim(mask, shoreline, elevation, surface + margin, IsHydrologyWater);

                ShapeLakeBed(mask, cells, elevation, surface, maxDepth, lakeMetrics, options, metrics, noise3D);
            }

            surfaces.Add(new WaterBodySurface(
                id,
                kind,
                surface,
                spillElevation,
                margin,
                maxDepth,
                shoreline.Count,
                cells.Count,
                lakeMetrics.Centroid,
                lakeMetrics.Location,
                lakeMetrics.Origin,
                lakeMetrics.Profile,
                lakeMetrics.MeanShorelineElevationMeters,
                lakeMetrics.ShorelineReliefMeters,
                lakeMetrics.TectonicInfluence,
                lakeMetrics.VolcanicInfluence));
        }

        return new WaterSurfaceMap(mask.Width, mask.Height, waterSurface, surfaces);
    }

    private static LakeFaultContext BuildLakeFaultContext(
        TectonicBoundaryMap boundaries,
        RiftProvinceMap riftProvinces,
        TerrainSpatialMetrics metrics)
    {
        var width = metrics.Width;
        var height = metrics.Height;
        var topology = metrics.Topology;
        var rows = metrics.Rows;
        var influence = new double[width * height];
        var axisX = new double[width * height];
        var axisY = new double[width * height];

        // Resolution-independent physical fault influence corridor (~240 km half-width).
        var faultRadiusKm = Math.Clamp(240.0, metrics.MeanCellKm * 1.4, Math.Max(metrics.MeanCellKm * 2.0, metrics.CharacteristicExtentKm * 0.045));

        foreach (var segment in boundaries.Segments)
        {
            if (segment.Points.Count == 0)
                continue;

            var direction = ComputeSegmentDirection(segment.Points, metrics);
            var modeWeight = segment.BoundaryMode switch
            {
                BoundaryMode.ContinentalRift or BoundaryMode.Transtension => 1.0,
                BoundaryMode.PureTransform or BoundaryMode.Transpression => 0.86,
                BoundaryMode.ObliqueSubduction or BoundaryMode.OceanContinentSubduction or BoundaryMode.OceanOceanSubduction => 0.74,
                BoundaryMode.ContinentContinentCollision => 0.66,
                _ => 0.48
            };
            var strength = Math.Clamp((0.35 + segment.Activity * 0.75) * modeWeight, 0, 1);

            foreach (var point in segment.Points)
            {
                StampFaultPoint(point, direction, strength, faultRadiusKm, metrics, topology, width, influence, axisX, axisY);
            }
        }

        // Also stamp active intraplate continental rift segments so rift-graben lakes inherit exact rift strike and fault strength.
        foreach (var province in riftProvinces.Provinces)
        {
            if (province.Kind is not (RiftProvinceKind.ContinentalRift or RiftProvinceKind.DiffuseExtension or RiftProvinceKind.BackArcExtension))
                continue;

            var modeWeight = province.Kind == RiftProvinceKind.ContinentalRift ? 1.0 : 0.78;
            foreach (var seg in province.Segments)
            {
                if ((uint)seg.Center.X >= (uint)width || (uint)seg.Center.Y >= (uint)height)
                    continue;

                var localStepKm = Math.Max(1e-3, Math.Sqrt(rows[seg.Center.Y].AreaKm2));
                var segRadiusKm = Math.Clamp(Math.Max(faultRadiusKm * 0.85, seg.Width * localStepKm * 1.4), metrics.MeanCellKm * 1.3, faultRadiusKm * 1.45);
                var strength = Math.Clamp((0.40 + province.Activity * 0.55) * Math.Clamp(seg.Strength, 0.2, 1.2) * modeWeight, 0.0, 1.0);
                var dirLen = Math.Sqrt(seg.Direction.X * seg.Direction.X + seg.Direction.Y * seg.Direction.Y);
                var dir = dirLen > 1e-4
                    ? new GridVector(seg.Direction.X / dirLen, seg.Direction.Y / dirLen)
                    : new GridVector(1, 0);

                StampFaultPoint(seg.Center, dir, strength, segRadiusKm, metrics, topology, width, influence, axisX, axisY);
            }
        }

        return new LakeFaultContext(influence, axisX, axisY);
    }

    private static void StampFaultPoint(
        GridPoint center,
        GridVector direction,
        double strength,
        double radiusKm,
        TerrainSpatialMetrics metrics,
        IGridTopology topology,
        int width,
        double[] influence,
        double[] axisX,
        double[] axisY)
    {
        var radiusY = Math.Min(24, metrics.KmToCellsY(radiusKm, center.Y));
        var radiusX = Math.Min(24, metrics.KmToCellsX(center.Y, radiusKm));
        var invRadiusKm = 1.0 / Math.Max(1e-3, radiusKm);

        for (var dy = -radiusY; dy <= radiusY; dy++)
        {
            for (var dx = -radiusX; dx <= radiusX; dx++)
            {
                if (!topology.TryResolve(center, dx, dy, out var stamped))
                    continue;

                var distKm = metrics.DistanceKm(center, stamped);
                if (distKm > radiusKm)
                    continue;

                var falloff = Math.Clamp(1.0 - distKm * invRadiusKm, 0.0, 1.0);
                var value = strength * SmoothStep(falloff);
                var index = stamped.Y * width + stamped.X;
                if (value <= influence[index])
                    continue;

                influence[index] = value;
                axisX[index] = direction.X;
                axisY[index] = direction.Y;
            }
        }
    }

    private static GridVector ComputeSegmentDirection(IReadOnlyList<GridPoint> points, TerrainSpatialMetrics metrics)
    {
        if (points.Count < 2)
            return new GridVector(1, 0);

        var first = points[0];
        var last = points[^1];
        var midY = Math.Clamp((first.Y + last.Y) / 2, 0, metrics.Height - 1);
        var row = metrics.Rows[midY];
        var dxKm = GridTopologyMath.WrappedDeltaX(metrics.Topology, last.X - first.X) * row.StepXKm;
        var dyKm = (last.Y - first.Y) * row.StepYKm;
        var length = Math.Sqrt(dxKm * dxKm + dyKm * dyKm);
        return length <= 0.0001 ? new GridVector(1, 0) : new GridVector(dxKm / length, dyKm / length);
    }

    private static LakeMetrics ComputeLakeMetrics(
        WaterBodyId id,
        WaterBodyKind kind,
        IReadOnlyList<GridPoint> cells,
        IReadOnlyList<GridPoint> shoreline,
        double[] elevation,
        double[] riftProvince,
        double[] riftGraben,
        double[] volcanism,
        double[] heatFlow,
        double[] ridgeContinuity,
        double[] foothillInfluence,
        double[] roughness,
        SedimentaryBasinMap? sedimentaryBasins,
        LakeFaultContext faultContext,
        int width,
        ElevationGenerationOptions options,
        TerrainSpatialMetrics metrics)
    {
        var centroid = ComputeCentroid(cells, metrics);
        var meanShoreline = shoreline.Count > 0
            ? shoreline.Select(p => elevation[p.Y * width + p.X]).Average()
            : cells.Select(p => elevation[p.Y * width + p.X]).DefaultIfEmpty(options.MinLandElevationMeters).Average();
        var sortedShoreline = shoreline.Select(p => elevation[p.Y * width + p.X]).Order().ToList();
        var relief = sortedShoreline.Count >= 2
            ? PercentileSorted(sortedShoreline, 0.84) - PercentileSorted(sortedShoreline, 0.16)
            : 0.0;
        var avgRift = AverageCellSignal(cells, riftProvince, width);
        var avgGraben = AverageCellSignal(cells, riftGraben, width);
        if (sedimentaryBasins is not null && cells.Count > 0)
        {
            var grabenCells = 0;
            foreach (var cell in cells)
            {
                if (sedimentaryBasins.GetBasinKind(cell.X, cell.Y) == SedimentaryBasinKind.RiftGraben)
                    grabenCells++;
            }

            var grabenShare = grabenCells / (double)cells.Count;
            avgGraben = Math.Max(avgGraben, grabenShare * 0.90);
        }

        var avgVolcanism = AverageCellSignal(cells, volcanism, width);
        var avgHeatFlow = AverageCellSignal(cells, heatFlow, width);
        var avgRidge = AverageCellSignal(shoreline.Count > 0 ? shoreline : cells, ridgeContinuity, width);
        var avgFoothill = AverageCellSignal(shoreline.Count > 0 ? shoreline : cells, foothillInfluence, width);
        var avgRoughness = AverageCellSignal(shoreline.Count > 0 ? shoreline : cells, roughness, width);
        var faultInfluence = AverageCellSignal(cells, faultContext.Influence, width);
        var tectonicInfluence = Math.Clamp(faultInfluence * 0.75 + avgRift * 0.45 + avgGraben * 0.65, 0, 1);
        var volcanicInfluence = Math.Clamp(avgVolcanism * 0.68 + avgHeatFlow * 0.32, 0, 1);
        var shape = ComputeLakeShape(cells, centroid, metrics);

        var mountainSignal = Math.Clamp(avgRidge * 0.64 + avgFoothill * 0.44 + avgRoughness * 0.36, 0, 1);
        var location = ClassifyLakeLocation(meanShoreline, relief, mountainSignal, volcanicInfluence, options);
        var random = HashUnit(id.Value, cells.Count, 2701);
        var origin = ClassifyLakeOrigin(location, tectonicInfluence, volcanicInfluence, relief, shape.Roundness, shape.AreaKm2, random, options);
        var profile = origin switch
        {
            LakeOriginKind.Tectonic => LakeProfileKind.TectonicTrough,
            LakeOriginKind.VolcanicKarst => LakeProfileKind.VolcanicCone,
            LakeOriginKind.Glacial => LakeProfileKind.MountainBowl,
            _ => location == LakeLocationKind.Mountain ? LakeProfileKind.MountainBowl : LakeProfileKind.PlainGaussian
        };

        var axis = ComputeMeanAxis(cells, faultContext, width);
        if (Math.Abs(axis.X) + Math.Abs(axis.Y) <= 0.0001)
            axis = shape.Axis;

        return new LakeMetrics(
            id,
            kind,
            cells.Count,
            shape.AreaKm2,
            centroid,
            location,
            origin,
            profile,
            meanShoreline,
            Math.Max(0.0, relief),
            tectonicInfluence,
            volcanicInfluence,
            avgRift,
            avgGraben,
            shape.SizeNormalized,
            shape.Roundness,
            shape.Elongation,
            axis,
            Lerp(options.LakeDepthRandomnessMin, options.LakeDepthRandomnessMax, HashUnit(id.Value, cells.Count, 2711)));
    }

    private static LakeLocationKind ClassifyLakeLocation(
        double meanShorelineElevation,
        double shorelineRelief,
        double mountainSignal,
        double volcanicInfluence,
        ElevationGenerationOptions options)
    {
        var isHigh = meanShorelineElevation >= options.PlateauLakeElevationMeters;
        var isSteep = shorelineRelief >= options.MountainLakeReliefMeters || mountainSignal >= 0.42;

        if (isHigh && !isSteep)
            return LakeLocationKind.Plateau;

        if (meanShorelineElevation >= options.MountainLakeElevationMeters && (isSteep || mountainSignal >= 0.28))
            return LakeLocationKind.Mountain;

        if (isHigh || (volcanicInfluence >= options.LakeVolcanicInfluenceThreshold * 0.75 && meanShorelineElevation >= options.MountainLakeElevationMeters))
            return LakeLocationKind.Plateau;

        return LakeLocationKind.Plain;
    }

    private static LakeOriginKind ClassifyLakeOrigin(
        LakeLocationKind location,
        double tectonicInfluence,
        double volcanicInfluence,
        double shorelineRelief,
        double roundness,
        double areaKm2,
        double random,
        ElevationGenerationOptions options)
    {
        if (tectonicInfluence >= options.LakeTectonicFaultThreshold)
            return LakeOriginKind.Tectonic;

        if (volcanicInfluence >= options.LakeVolcanicInfluenceThreshold && (roundness > 0.38 || areaKm2 < 45000.0))
            return LakeOriginKind.VolcanicKarst;

        if (location == LakeLocationKind.Mountain && shorelineRelief >= options.MountainLakeReliefMeters * 0.72)
            return LakeOriginKind.Glacial;

        if (location == LakeLocationKind.Plateau && volcanicInfluence >= options.LakeVolcanicInfluenceThreshold * 0.68 && roundness > 0.30)
            return LakeOriginKind.VolcanicKarst;

        if (location == LakeLocationKind.Plain && roundness > 0.56 && random < options.PlainLakeKarstChance)
            return LakeOriginKind.VolcanicKarst;

        return LakeOriginKind.Erosional;
    }

    private static LakeShapeMetrics ComputeLakeShape(IReadOnlyList<GridPoint> cells, GridPoint centroid, TerrainSpatialMetrics metrics)
    {
        if (cells.Count == 0)
            return new LakeShapeMetrics(0, 0, 0, 1, new GridVector(1, 0));

        var rows = metrics.Rows;
        var topology = metrics.Topology;
        if (cells.Count == 1)
        {
            var singleArea = rows[cells[0].Y].AreaKm2;
            var singleSize = Math.Clamp(Math.Sqrt(singleArea) / 650.0, 0, 1);
            return new LakeShapeMetrics(singleArea, singleSize, 1.0, 1.0, new GridVector(1, 0));
        }

        var totalAreaKm2 = 0.0;
        var xx = 0.0;
        var yy = 0.0;
        var xy = 0.0;
        foreach (var cell in cells)
        {
            var row = rows[cell.Y];
            var cellArea = row.AreaKm2;
            var dxKm = GridTopologyMath.WrappedDeltaX(topology, cell.X - centroid.X) * row.StepXKm;
            var dyKm = (cell.Y - centroid.Y) * row.StepYKm;
            totalAreaKm2 += cellArea;
            xx += dxKm * dxKm * cellArea;
            yy += dyKm * dyKm * cellArea;
            xy += dxKm * dyKm * cellArea;
        }

        var invArea = 1.0 / Math.Max(1e-6, totalAreaKm2);
        xx *= invArea;
        yy *= invArea;
        xy *= invArea;
        var trace = xx + yy;
        var determinant = xx * yy - xy * xy;
        var root = Math.Sqrt(Math.Max(0.0, trace * trace * 0.25 - determinant));
        var major = Math.Max(1e-3, trace * 0.5 + root);
        var minor = Math.Max(1e-3, trace * 0.5 - root);
        var angle = 0.5 * Math.Atan2(2 * xy, xx - yy);
        var elongation = Math.Sqrt(major / minor);
        var radiusEquivalentKm = Math.Sqrt(totalAreaKm2 / Math.PI);
        var roundness = Math.Clamp(1.0 / Math.Max(1.0, elongation) * Math.Clamp(radiusEquivalentKm / Math.Sqrt(major), 0.2, 1.2), 0, 1);
        var sizeNormalized = Math.Clamp(Math.Sqrt(totalAreaKm2) / 650.0, 0, 1);
        var axis = new GridVector(Math.Cos(angle), Math.Sin(angle));
        return new LakeShapeMetrics(totalAreaKm2, sizeNormalized, roundness, elongation, axis);
    }

    private static GridPoint ComputeCentroid(IReadOnlyList<GridPoint> cells, TerrainSpatialMetrics metrics)
    {
        if (cells.Count == 0)
            return new GridPoint(0, 0);

        var topology = metrics.Topology;
        var anchor = cells[0];
        var sumDx = 0.0;
        var sumY = 0.0;
        foreach (var cell in cells)
        {
            sumDx += GridTopologyMath.WrappedDeltaX(topology, cell.X - anchor.X);
            sumY += cell.Y;
        }

        var rawX = anchor.X + (int)Math.Round(sumDx / cells.Count);
        var y = Math.Clamp((int)Math.Round(sumY / cells.Count), 0, metrics.Height - 1);
        if (topology.TryResolve(new GridPoint(0, y), rawX, 0, out var resolved))
            return resolved;

        return new GridPoint(Math.Clamp(rawX, 0, metrics.Width - 1), y);
    }

    private static GridVector ComputeMeanAxis(IReadOnlyList<GridPoint> cells, LakeFaultContext faultContext, int width)
    {
        var x = 0.0;
        var y = 0.0;
        foreach (var cell in cells)
        {
            var index = cell.Y * width + cell.X;
            x += faultContext.AxisX[index];
            y += faultContext.AxisY[index];
        }

        var length = Math.Sqrt(x * x + y * y);
        return length <= 0.0001 ? new GridVector(0, 0) : new GridVector(x / length, y / length);
    }

    private static double AverageCellSignal(IReadOnlyList<GridPoint> cells, double[] values, int width)
    {
        if (cells.Count == 0)
            return 0;

        var sum = 0.0;
        foreach (var cell in cells)
            sum += values[cell.Y * width + cell.X];

        return sum / cells.Count;
    }

    private static List<GridPoint> FindShoreline(
        MapMask mask,
        IReadOnlyList<GridPoint> waterCells,
        Func<GridPoint, bool> isHydrologyWater,
        IGridTopology topology)
    {
        var shoreline = new HashSet<GridPoint>();
        foreach (var cell in waterCells)
        {
            foreach (var neighbor in topology.GetNeighbors4(cell))
            {
                if (!isHydrologyWater(neighbor))
                    shoreline.Add(neighbor);
            }
        }

        return shoreline.ToList();
    }

    private static void LiftShorelineRim(
        MapMask mask,
        IReadOnlyList<GridPoint> shoreline,
        double[] elevation,
        double rimFloor,
        Func<GridPoint, bool> isHydrologyWater)
    {
        foreach (var point in shoreline)
        {
            if (isHydrologyWater(point))
                continue;

            var index = point.Y * mask.Width + point.X;
            elevation[index] = Math.Max(elevation[index], rimFloor);
        }
    }

    private static void ShapeLakeBed(
        MapMask mask,
        IReadOnlyList<GridPoint> waterCells,
        double[] elevation,
        double surface,
        double maxDepth,
        LakeMetrics lakeMetrics,
        ElevationGenerationOptions options,
        TerrainSpatialMetrics metrics,
        TerrainNoise3D noise3D)
    {
        if (waterCells.Count == 0)
            return;

        var topology = metrics.Topology;
        var rows = metrics.Rows;
        var waterSet = waterCells.ToHashSet();
        var distancesKm = waterCells.ToDictionary(p => p, _ => double.PositiveInfinity);
        var queue = new PriorityQueue<GridPoint, double>();

        foreach (var cell in waterCells)
        {
            if (topology.GetNeighbors4(cell).Any(n => !waterSet.Contains(n)))
            {
                distancesKm[cell] = 0.0;
                queue.Enqueue(cell, 0.0);
            }
        }

        if (queue.Count == 0)
        {
            foreach (var cell in waterCells)
            {
                var d = metrics.DistanceKm(cell, lakeMetrics.Centroid);
                distancesKm[cell] = d;
                queue.Enqueue(cell, d);
            }
        }

        while (queue.TryDequeue(out var current, out var currentDistance))
        {
            if (currentDistance > distancesKm[current] + 1e-6)
                continue;

            var stepXKm = rows[current.Y].StepXKm;
            var stepYKm = rows[current.Y].StepYKm;
            foreach (var neighbor in topology.GetNeighbors4(current))
            {
                if (!waterSet.Contains(neighbor))
                    continue;

                var stepKm = neighbor.Y == current.Y ? stepXKm : stepYKm;
                var next = currentDistance + stepKm;
                if (next >= distancesKm[neighbor] - 1e-6)
                    continue;

                distancesKm[neighbor] = next;
                queue.Enqueue(neighbor, next);
            }
        }

        var maxDistanceKm = Math.Max(metrics.MeanCellKm, distancesKm.Values.Where(d => !double.IsInfinity(d)).DefaultIfEmpty(metrics.MeanCellKm).Max());
        var basins = BuildLakeDepressionBasins(waterCells, lakeMetrics, maxDistanceKm, metrics, options);
        foreach (var cell in waterCells)
        {
            var index = cell.Y * mask.Width + cell.X;
            var normalized = Math.Clamp(distancesKm[cell] / maxDistanceKm, 0, 1);
            var profile = ComputeLakeDepthProfile(cell, normalized, maxDistanceKm, lakeMetrics, metrics);
            profile = Math.Clamp(profile + ComputeLakeDepressionBoost(cell, basins, metrics), 0, 1);
            var noiseScale = lakeMetrics.Profile switch
            {
                LakeProfileKind.VolcanicCone => 0.035,
                LakeProfileKind.TectonicTrough => 0.055,
                LakeProfileKind.PlainGaussian => 0.075,
                _ => 0.065
            };
            var noise = (noise3D.Fbm(cell.X, cell.Y, wavelengthKm: 260.0, salt: 0x2609, octaves: 2) - 0.5) * maxDepth * noiseScale * Math.Clamp(normalized, 0.15, 1.0);
            var depth = Math.Clamp(options.MinLakeDepthMeters + (maxDepth - options.MinLakeDepthMeters) * profile + noise, options.MinLakeDepthMeters, maxDepth);
            elevation[index] = surface - depth;
        }
    }

    private static double ComputeLakeDepthProfile(
        GridPoint cell,
        double normalizedShoreDistance,
        double maxShoreDistanceKm,
        LakeMetrics lakeMetrics,
        TerrainSpatialMetrics metrics)
    {
        var n = Math.Clamp(normalizedShoreDistance, 0, 1);
        return lakeMetrics.Profile switch
        {
            LakeProfileKind.MountainBowl => 1.0 - Math.Exp(-3.1 * Math.Pow(n, 0.82)),
            LakeProfileKind.PlainGaussian => 1.0 - Math.Exp(-2.35 * n * n),
            LakeProfileKind.VolcanicCone => Math.Pow(n, 0.92),
            LakeProfileKind.TectonicTrough => ComputeTectonicTroughProfile(cell, n, maxShoreDistanceKm, lakeMetrics, metrics),
            _ => SmoothStep(n)
        };
    }

    private static double ComputeTectonicTroughProfile(
        GridPoint cell,
        double normalizedShoreDistance,
        double maxShoreDistanceKm,
        LakeMetrics lakeMetrics,
        TerrainSpatialMetrics metrics)
    {
        var row = metrics.Rows[cell.Y];
        var dxKm = GridTopologyMath.WrappedDeltaX(metrics.Topology, cell.X - lakeMetrics.Centroid.X) * row.StepXKm;
        var dyKm = (cell.Y - lakeMetrics.Centroid.Y) * row.StepYKm;
        var axisX = lakeMetrics.Axis.X;
        var axisY = lakeMetrics.Axis.Y;
        var sideKm = Math.Abs(dxKm * -axisY + dyKm * axisX);
        var trough = 1.0 - Math.Clamp(sideKm / Math.Max(metrics.MeanCellKm, maxShoreDistanceKm * 0.42), 0, 1);
        return Math.Clamp(0.38 + normalizedShoreDistance * 0.46 + trough * 0.36, 0, 1);
    }

    private static IReadOnlyList<LakeDepressionBasin> BuildLakeDepressionBasins(
        IReadOnlyList<GridPoint> waterCells,
        LakeMetrics lakeMetrics,
        double maxShoreDistanceKm,
        TerrainSpatialMetrics metrics,
        ElevationGenerationOptions options)
    {
        if (options.LargeLakeDepressionMinCellCount <= 0 || waterCells.Count < options.LargeLakeDepressionMinCellCount)
            return [];

        var count = Math.Clamp(waterCells.Count / Math.Max(1, options.LargeLakeDepressionMinCellCount), 1, 4);
        var basins = new List<LakeDepressionBasin>(count);
        for (var index = 0; index < count; index++)
        {
            var pick = (int)Math.Floor(HashUnit(lakeMetrics.Id.Value, index, 2729) * waterCells.Count);
            var center = waterCells[Math.Clamp(pick, 0, waterCells.Count - 1)];
            var radiusKm = Math.Max(metrics.MeanCellKm * 1.5, maxShoreDistanceKm * Lerp(0.18, 0.34, HashUnit(lakeMetrics.Id.Value, index, 2731)));
            var strength = Lerp(0.08, 0.20, HashUnit(lakeMetrics.Id.Value, index, 2737));
            basins.Add(new LakeDepressionBasin(center, radiusKm, strength));
        }

        return basins;
    }

    private static double ComputeLakeDepressionBoost(GridPoint cell, IReadOnlyList<LakeDepressionBasin> basins, TerrainSpatialMetrics metrics)
    {
        var boost = 0.0;
        foreach (var basin in basins)
        {
            var distanceKm = metrics.DistanceKm(cell, basin.Center);
            var influence = Math.Clamp(1.0 - distanceKm / Math.Max(1e-3, basin.RadiusKm), 0, 1);
            boost += influence * influence * basin.Strength;
        }

        return boost;
    }

    private static double ComputeLakeSurfaceMargin(double areaKm2, double totalAreaKm2, ElevationGenerationOptions options)
    {
        var size = Math.Clamp(Math.Sqrt(areaKm2 / Math.Max(1.0, totalAreaKm2)) * 4.0, 0, 1);
        return Lerp(options.MinLakeSurfaceMarginMeters, options.MaxLakeSurfaceMarginMeters, size);
    }

    private static double ComputeLakeMaxDepth(LakeMetrics metrics, ElevationGenerationOptions options)
    {
        var size = metrics.SizeNormalized;
        var relief = metrics.ShorelineReliefMeters;
        var tectonic = metrics.TectonicInfluence;
        var volcanic = metrics.VolcanicInfluence;

        if (metrics.Kind == WaterBodyKind.InlandSea)
        {
            var inlandSeaCap = metrics.Origin == LakeOriginKind.Tectonic
                ? Math.Max(options.MaxInlandSeaDepthMeters, options.MaxRiftLakeDepthMeters)
                : options.MaxInlandSeaDepthMeters;
            var inlandSeaDepth = Lerp(20.0, inlandSeaCap, Math.Pow(size, 0.72)) + tectonic * 90.0 + relief * 0.025;
            return Math.Clamp(inlandSeaDepth * metrics.DepthRandomness, 20.0, inlandSeaCap);
        }

        if (metrics.AreaKm2 <= 2500.0 && metrics.CellCount <= 6)
        {
            var pond = Lerp(1.0, 8.0, Math.Clamp(metrics.AreaKm2 / 2500.0, 0, 1));
            return Math.Clamp(pond, options.MinLakeDepthMeters, Math.Min(8.0, options.MaxLakeDepthMeters));
        }

        var depth = metrics.Origin switch
        {
            LakeOriginKind.Tectonic => Lerp(18.0, options.MaxRiftLakeDepthMeters, Math.Pow(size, 0.86)) + tectonic * 140.0 + relief * 0.045,
            LakeOriginKind.Glacial => Lerp(9.0, options.MaxLakeDepthMeters * 1.35, Math.Pow(size, 0.78)) + relief * 0.075,
            LakeOriginKind.VolcanicKarst => Lerp(14.0, options.MaxLakeDepthMeters * 1.55, Math.Pow(size, 0.58)) + volcanic * 95.0,
            _ => Lerp(3.0, options.MaxLakeDepthMeters * 0.62, Math.Pow(size, 0.76)) + relief * 0.018
        };

        var cap = metrics.Origin switch
        {
            LakeOriginKind.Tectonic => options.MaxRiftLakeDepthMeters,
            LakeOriginKind.Glacial => Math.Min(options.MaxRiftLakeDepthMeters * 0.62, options.MaxLakeDepthMeters * 1.55),
            LakeOriginKind.VolcanicKarst => Math.Min(options.MaxRiftLakeDepthMeters * 0.70, options.MaxLakeDepthMeters * 2.2),
            _ => options.MaxLakeDepthMeters
        };

        return Math.Clamp(depth * metrics.DepthRandomness, options.MinLakeDepthMeters, cap);
    }

    private static double Percentile(IReadOnlyList<double> values, double percentile)
    {
        if (values.Count == 0)
            return 0;

        var sorted = values.Order().ToList();
        return PercentileSorted(sorted, percentile);
    }

    private static double PercentileSorted(IReadOnlyList<double> sortedValues, double percentile)
    {
        if (sortedValues.Count == 0)
            return 0;
        if (sortedValues.Count == 1)
            return sortedValues[0];

        var position = Math.Clamp(percentile, 0, 1) * (sortedValues.Count - 1);
        var lower = (int)Math.Floor(position);
        var upper = (int)Math.Ceiling(position);
        if (lower == upper)
            return sortedValues[lower];

        return Lerp(sortedValues[lower], sortedValues[upper], position - lower);
    }

    private static double SmoothStep(double t) => t * t * (3.0 - 2.0 * t);

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;

    private static double Hash01(int x, int y, int seed)
    {
        unchecked
        {
            var value = x * 73856093 ^ y * 19349663 ^ seed * 83492791;
            value = (value << 13) ^ value;
            return 1.0 - ((value * (value * value * 15731 + 789221) + 1376312589) & 0x7fffffff) / 1073741824.0;
        }
    }

    private static double HashUnit(int x, int y, int seed) => Math.Clamp((Hash01(x, y, seed) + 1.0) * 0.5, 0, 1);

    private sealed record LakeFaultContext(double[] Influence, double[] AxisX, double[] AxisY);

    private sealed record LakeShapeMetrics(double AreaKm2, double SizeNormalized, double Roundness, double Elongation, GridVector Axis);

    private sealed record LakeDepressionBasin(GridPoint Center, double RadiusKm, double Strength);

    private sealed record LakeMetrics(
        WaterBodyId Id,
        WaterBodyKind Kind,
        int CellCount,
        double AreaKm2,
        GridPoint Centroid,
        LakeLocationKind Location,
        LakeOriginKind Origin,
        LakeProfileKind Profile,
        double MeanShorelineElevationMeters,
        double ShorelineReliefMeters,
        double TectonicInfluence,
        double VolcanicInfluence,
        double RiftInfluence,
        double GrabenInfluence,
        double SizeNormalized,
        double Roundness,
        double Elongation,
        GridVector Axis,
        double DepthRandomness);
}
