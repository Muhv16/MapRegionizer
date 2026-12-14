using MapRegionizer.Core.Domain;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace MapRegionizer.Rendering;

internal static class ElevationMapRenderer
{
    internal static void RenderElevationToFile(GeneratedMap map, string filePath, ElevationRenderOptions? options = null, AvifEncodeOptions? avifOptions = null)
    {
        using var image = RenderElevation(map, options);
        ImageOutputWriter.SaveToFile(image, filePath, avifOptions);
    }

    internal static Image<Rgba32> RenderElevation(GeneratedMap map, ElevationRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        var elevation = map.Elevation ?? throw new InvalidOperationException("The map does not contain elevation data.");

        options ??= new ElevationRenderOptions();

        var width = Math.Max(1, (int)Math.Ceiling(map.Bounds.Width * options.Scale));
        var height = Math.Max(1, (int)Math.Ceiling(map.Bounds.Height * options.Scale));
        var image = new Image<Rgba32>(width, height);
        var pixelSize = Math.Max(double.Epsilon, map.Bounds.UnitsPerCell * options.Scale);
        var hillshadeMetrics = options.DrawHillshade && options.Mode == ElevationRenderMode.FinalElevation
            ? HillshadeGridMetrics.Create(elevation.Width, elevation.Height, map.SpatialReference)
            : null;

        image.ProcessPixelRows(accessor =>
        {
            for (var y = 0; y < accessor.Height; y++)
            {
                var row = accessor.GetRowSpan(y);
                var sourceY = Math.Clamp((int)(y / pixelSize), 0, elevation.Height - 1);
                for (var x = 0; x < row.Length; x++)
                {
                    var sourceX = Math.Clamp((int)(x / pixelSize), 0, elevation.Width - 1);
                    var shade = hillshadeMetrics is not null
                        ? ComputeHillshade(elevation, sourceX, sourceY, options, hillshadeMetrics)
                        : 1.0;
                    row[x] = GetElevationColor(elevation, map.WaterSurfaces, map.WaterBodyTopology, sourceX, sourceY, shade, options);
                }
            }
        });

        if (options.DrawPlateBoundaries && map.TectonicPlates is not null)
            TectonicPlateRenderer.DrawPlateBoundaries(image, map.TectonicPlates, map.Bounds.UnitsPerCell, options);

        return image;
    }

    internal static void RenderElevationDebugToFiles(
        GeneratedMap map,
        string outputDirectory,
        string prefix = "elevation",
        ElevationRenderOptions? options = null,
        RiverRenderOptions? riverOptions = null,
        RenderedImageFormat format = RenderedImageFormat.Png,
        AvifEncodeOptions? avifOptions = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        Directory.CreateDirectory(outputDirectory);
        options ??= new ElevationRenderOptions();
        riverOptions ??= new RiverRenderOptions { Scale = options.Scale };
        var extension = ImageOutputWriter.GetFileExtension(format);

        var modes = new[]
        {
            (ElevationRenderMode.FinalElevation, "final"),
            (ElevationRenderMode.BaseElevation, "base"),
            (ElevationRenderMode.TectonicContribution, "tectonic"),
            (ElevationRenderMode.Roughness, "roughness"),
            (ElevationRenderMode.ErosionMask, "erosion"),
            (ElevationRenderMode.TerrainZones, "terrain-zones"),
            (ElevationRenderMode.MountainInfluence, "mountain"),
            (ElevationRenderMode.BasinInfluence, "basin")
        };

        foreach (var (mode, suffix) in modes)
            RenderElevationToFile(map, System.IO.Path.Combine(outputDirectory, $"{prefix}-{suffix}{extension}"), new ElevationRenderOptions
            {
                Scale = options.Scale,
                Mode = mode,
                DrawHillshade = options.DrawHillshade,
                DrawPlateBoundaries = options.DrawPlateBoundaries,
                PlateBoundaryWidth = options.PlateBoundaryWidth
            }, avifOptions);

        if (map.Hydrology is not null)
            RiverOverlayRenderer.RenderElevationRiversToFile(map, System.IO.Path.Combine(outputDirectory, $"{prefix}-rivers{extension}"), riverOptions, avifOptions);
    }

    internal static Rgba32 GetElevationColor(
        ElevationMap elevation,
        WaterSurfaceMap? waterSurfaces,
        WaterBodyTopology? waterBodyTopology,
        int x,
        int y,
        double shade,
        ElevationRenderOptions options)
    {
        return options.Mode switch
        {
            ElevationRenderMode.BaseElevation => ColorBlending.GetDivergingHeightColor(elevation.GetBaseElevation(x, y), -7500, 2000),
            ElevationRenderMode.TectonicContribution => ColorBlending.GetDivergingContributionColor(elevation.GetTectonicElevation(x, y), -1200, 3800),
            ElevationRenderMode.Roughness => ColorBlending.GetUnitColor(elevation.GetRoughness(x, y), RenderingColor.FromRgb(36, 73, 82), RenderingColor.FromRgb(226, 206, 142)),
            ElevationRenderMode.ErosionMask => ColorBlending.GetUnitColor(elevation.GetErosionMask(x, y), RenderingColor.FromRgb(40, 46, 73), RenderingColor.FromRgb(128, 219, 196)),
            ElevationRenderMode.TerrainZones => GetTerrainClassColor(elevation.GetTerrainClass(x, y), 1.0, options),
            ElevationRenderMode.MountainInfluence => GetMountainInfluenceColor(elevation, x, y),
            ElevationRenderMode.BasinInfluence => ColorBlending.GetUnitColor(elevation.GetBasinInfluence(x, y), RenderingColor.FromRgb(58, 93, 84), RenderingColor.FromRgb(207, 184, 108)),
            _ => GetFinalElevationColor(elevation, waterSurfaces, waterBodyTopology, x, y, shade, options)
        };
    }

    internal static Rgba32 GetFinalElevationColor(
        ElevationMap elevationMap,
        WaterSurfaceMap? waterSurfaces,
        WaterBodyTopology? waterBodyTopology,
        int x,
        int y,
        double shade,
        ElevationRenderOptions options)
    {
        var elevation = elevationMap.GetElevation(x, y);
        var hasWaterSurface = elevationMap.HasWaterSurface(x, y);
        var isWater = hasWaterSurface || elevation < 0.0;
        Rgba32 color;

        if (isWater)
        {
            var surface = hasWaterSurface ? elevationMap.GetWaterSurface(x, y) : 0.0;
            var bed = elevationMap.GetBedElevation(x, y);
            var depthMeters = surface <= 0 ? Math.Max(-bed, surface - bed) : Math.Max(0.0, surface - bed);
            var depthColor = GetContinuousOceanColor(depthMeters, options);
            var terrainColor = GetTerrainClassColor(elevationMap.GetTerrainClass(x, y), 1.0, options);
            color = ColorBlending.Blend(depthColor, terrainColor, 0.06);

            var bodyId = waterBodyTopology?.GetWaterBodyId(x, y);
            var body = bodyId.HasValue ? waterSurfaces?.GetBodySurface(bodyId.Value) : null;
            if (body?.Kind is WaterBodyKind.InlandLake or WaterBodyKind.InlandSea && body.MaxDepthMeters > 0)
            {
                var lakeDepth = Math.Clamp(depthMeters / Math.Max(1.0, body.MaxDepthMeters), 0, 1);
                var lakeShade = Math.Pow(lakeDepth, 0.78);
                var deepLakeColor = body.LakeOrigin switch
                {
                    LakeOriginKind.Tectonic => options.TectonicLakeDepthColor,
                    LakeOriginKind.VolcanicKarst => options.VolcanicLakeDepthColor,
                    _ => options.LakeDepthColor
                };
                color = ColorBlending.Blend(color, deepLakeColor.ToRgba32(), lakeShade * options.LakeDepthTintStrength);
            }
        }
        else
        {
            var terrainClass = elevationMap.GetTerrainClass(x, y);
            var terrainColor = GetTerrainClassColor(terrainClass, 1.0, options);
            var elevationColor = GetContinuousLandColor(elevation, options);
            var terrainWeight = terrainClass switch
            {
                TerrainClassKind.DesertPlateauCandidate => 0.24,
                TerrainClassKind.DryBasin => 0.24,
                TerrainClassKind.Beach => 0.22,
                TerrainClassKind.DeltaCandidate => 0.20,
                TerrainClassKind.SedimentaryBasin => 0.16,
                TerrainClassKind.AlluvialPlain => 0.14,
                TerrainClassKind.CoastalPlain => 0.14,
                TerrainClassKind.Highland => 0.12,
                TerrainClassKind.Mountain => 0.10,
                TerrainClassKind.InteriorLowland => 0.12,
                _ => 0.14
            };
            color = ColorBlending.Blend(elevationColor, terrainColor, terrainWeight);
        }

        var shadeStrength = isWater ? options.OceanHillshadeStrength : options.HillshadeStrength;
        return ColorBlending.ApplyShade(color, shade, shadeStrength);
    }

    internal static Rgba32 GetContinuousOceanColor(double depthMeters, ElevationRenderOptions options)
    {
        var maxDepth = Math.Max(1500.0, Math.Abs(options.DeepOceanDepthMeters));
        var scale = maxDepth / 9000.0;
        var nearshoreStop = 70.0 * scale;
        var shelfStop = 220.0 * scale;
        var slopeStop = 1400.0 * scale;
        var ridgeStop = 3400.0 * scale;
        var abyssStop = 5800.0 * scale;

        var shallow = options.ShallowWaterColor.ToRgba32();
        var shelf = options.ShelfWaterColor.ToRgba32();
        var innerShelf = ColorBlending.Blend(shallow, shelf, 0.36);
        var outerShelf = ColorBlending.Blend(shallow, shelf, 0.74);
        var deep = options.DeepWaterColor.ToRgba32();
        var midOcean = ColorBlending.Blend(shelf, deep, 0.56);
        var trench = options.TrenchColor.ToRgba32();

        if (depthMeters < nearshoreStop)
            return ColorBlending.Blend(shallow, innerShelf, Math.Clamp(depthMeters / Math.Max(1.0, nearshoreStop), 0.0, 1.0));
        if (depthMeters < shelfStop)
            return ColorBlending.Blend(innerShelf, outerShelf, Math.Clamp((depthMeters - nearshoreStop) / Math.Max(1.0, shelfStop - nearshoreStop), 0.0, 1.0));
        if (depthMeters < slopeStop)
            return ColorBlending.Blend(outerShelf, shelf, Math.Clamp((depthMeters - shelfStop) / Math.Max(1.0, slopeStop - shelfStop), 0.0, 1.0));
        if (depthMeters < ridgeStop)
            return ColorBlending.Blend(shelf, midOcean, Math.Clamp((depthMeters - slopeStop) / Math.Max(1.0, ridgeStop - slopeStop), 0.0, 1.0));
        if (depthMeters < abyssStop)
            return ColorBlending.Blend(midOcean, deep, Math.Clamp((depthMeters - ridgeStop) / Math.Max(1.0, abyssStop - ridgeStop), 0.0, 1.0));

        return ColorBlending.Blend(deep, trench, Math.Clamp((depthMeters - abyssStop) / Math.Max(1.0, maxDepth - abyssStop), 0.0, 1.0));
    }

    internal static Rgba32 GetContinuousLandColor(double elevation, ElevationRenderOptions options)
    {
        var snowPeak = Math.Max(3600.0, options.SnowElevationMeters);
        var snowStart = Math.Clamp(snowPeak * 0.78, 2800.0, snowPeak - 500.0);
        var snowFull = snowPeak + 750.0;

        var mountain = options.MountainColor.ToRgba32();
        var alpineRock = ColorBlending.Blend(mountain, new Rgba32(94, 84, 80, 255), 0.42);
        var snow = options.SnowColor.ToRgba32();

        if (elevation < 30.0)
            return ColorBlending.LerpColor(options.BeachColor, options.CoastalPlainColor, Math.Clamp(elevation / 30.0, 0.0, 1.0));
        if (elevation < 150.0)
            return ColorBlending.LerpColor(options.CoastalPlainColor, options.LowlandColor, Math.Clamp((elevation - 30.0) / 120.0, 0.0, 1.0));
        if (elevation < 450.0)
            return ColorBlending.LerpColor(options.LowlandColor, options.InteriorLowlandColor, Math.Clamp((elevation - 150.0) / 300.0, 0.0, 1.0));
        if (elevation < 900.0)
            return ColorBlending.LerpColor(options.InteriorLowlandColor, options.HighlandColor, Math.Clamp((elevation - 450.0) / 450.0, 0.0, 1.0));
        if (elevation < 1600.0)
            return ColorBlending.LerpColor(options.HighlandColor, options.UplandColor, Math.Clamp((elevation - 900.0) / 700.0, 0.0, 1.0));
        if (elevation < 2600.0)
            return ColorBlending.LerpColor(options.UplandColor, options.MountainColor, Math.Clamp((elevation - 1600.0) / 1000.0, 0.0, 1.0));
        if (elevation < snowStart)
            return ColorBlending.Blend(mountain, alpineRock, Math.Clamp((elevation - 2600.0) / Math.Max(1.0, snowStart - 2600.0), 0.0, 1.0));

        var snowT = Math.Clamp((elevation - snowStart) / Math.Max(1.0, snowFull - snowStart), 0.0, 1.0);
        // Smoothstep ramp keeps alpine ridges textured before snowfields fully dominate high summits.
        var smoothSnow = snowT * snowT * (3.0 - 2.0 * snowT);
        return ColorBlending.Blend(alpineRock, snow, smoothSnow);
    }

    internal static Rgba32 GetTerrainClassColor(TerrainClassKind terrainClass, double shade, ElevationRenderOptions options)
    {
        var color = terrainClass switch
        {
            TerrainClassKind.Ocean => options.DeepWaterColor.ToRgba32(),
            TerrainClassKind.ShelfSea => options.ShallowWaterColor.ToRgba32(),
            TerrainClassKind.DeepChannel => options.DeepChannelColor.ToRgba32(),
            TerrainClassKind.ShallowBank => options.ShallowBankColor.ToRgba32(),
            TerrainClassKind.AbyssalBasin => options.AbyssalBasinColor.ToRgba32(),
            TerrainClassKind.SubmarineRidge => options.SubmarineRidgeColor.ToRgba32(),
            TerrainClassKind.Trench => options.TrenchColor.ToRgba32(),
            TerrainClassKind.StraitDepth => options.StraitDepthColor.ToRgba32(),
            TerrainClassKind.InlandSeaDepth => options.InlandSeaDepthColor.ToRgba32(),
            TerrainClassKind.Beach => options.BeachColor.ToRgba32(),
            TerrainClassKind.CoastalPlain => options.CoastalPlainColor.ToRgba32(),
            TerrainClassKind.AlluvialPlain => options.AlluvialPlainColor.ToRgba32(),
            TerrainClassKind.InteriorLowland => options.InteriorLowlandColor.ToRgba32(),
            TerrainClassKind.SedimentaryBasin => options.SedimentaryBasinColor.ToRgba32(),
            TerrainClassKind.DryBasin => options.DryBasinColor.ToRgba32(),
            TerrainClassKind.DeltaCandidate => options.DeltaCandidateColor.ToRgba32(),
            TerrainClassKind.DesertPlateauCandidate => options.DesertPlateauCandidateColor.ToRgba32(),
            TerrainClassKind.Highland => options.HighlandColor.ToRgba32(),
            TerrainClassKind.Mountain => options.MountainColor.ToRgba32(),
            _ => options.LowlandColor.ToRgba32()
        };

        return ColorBlending.ApplyShade(color, shade, terrainClass is TerrainClassKind.Ocean or TerrainClassKind.ShelfSea ? options.OceanHillshadeStrength : options.HillshadeStrength);
    }

    internal static Rgba32 GetMountainInfluenceColor(ElevationMap elevation, int x, int y)
    {
        var ridge = elevation.GetRidgeContinuity(x, y);
        var foothill = elevation.GetFoothillInfluence(x, y);
        var pass = elevation.GetMountainPassPotential(x, y);
        var color = ColorBlending.Blend(RenderingColor.FromRgb(43, 74, 70).ToRgba32(), RenderingColor.FromRgb(116, 104, 91).ToRgba32(), foothill);
        color = ColorBlending.Blend(color, RenderingColor.FromRgb(226, 219, 197).ToRgba32(), ridge);
        return ColorBlending.Blend(color, RenderingColor.FromRgb(92, 168, 196).ToRgba32(), pass * 0.85);
    }

    internal static double ComputeHillshade(
        ElevationMap elevation,
        int x,
        int y,
        ElevationRenderOptions options,
        HillshadeGridMetrics? metrics = null)
    {
        metrics ??= HillshadeGridMetrics.Create(elevation.Width, elevation.Height, spatialReference: null);
        var width = elevation.Width;
        var height = elevation.Height;
        var wrapX = metrics.WrapX;
        var stepXKm = metrics.StepXKm[Math.Clamp(y, 0, height - 1)];
        var stepYKm = metrics.StepYKm;

        var centerIsWater = elevation.HasWaterSurface(x, y) || elevation.GetElevation(x, y) < 0.0;

        double Sample(int sx, int sy)
        {
            var rx = wrapX
                ? RenderingGeometry.WrapX(sx, width)
                : Math.Clamp(sx, 0, width - 1);
            var ry = Math.Clamp(sy, 0, height - 1);
            var neighborIsWater = elevation.HasWaterSurface(rx, ry) || elevation.GetElevation(rx, ry) < 0.0;

            if (centerIsWater)
                return neighborIsWater ? elevation.GetBedElevation(rx, ry) : 0.0;

            return !neighborIsWater ? elevation.GetElevation(rx, ry) : 0.0;
        }

        // Horn's 3x3 Sobel gradient in physical meters per kilometer (resolution-invariant).
        var nw = Sample(x - 1, y - 1);
        var n = Sample(x, y - 1);
        var ne = Sample(x + 1, y - 1);
        var w = Sample(x - 1, y);
        var e = Sample(x + 1, y);
        var sw = Sample(x - 1, y + 1);
        var s = Sample(x, y + 1);
        var se = Sample(x + 1, y + 1);

        var dzdxMetersPerKm = ((ne + 2.0 * e + se) - (nw + 2.0 * w + sw)) / (8.0 * stepXKm);
        var dzdyMetersPerKm = ((sw + 2.0 * s + se) - (nw + 2.0 * n + ne)) / (8.0 * stepYKm);

        var refSlopeMetersPerKm = Math.Max(1.0, options.HillshadeElevationScale / 220.0);
        var gx = dzdxMetersPerKm / refSlopeMetersPerKm;
        var gy = dzdyMetersPerKm / refSlopeMetersPerKm;

        // Northwest illumination (azimuth 315 deg, altitude 45 deg): L = (-0.5, -0.5, 0.7071).
        const double lightZ = 0.7071067811865476;
        var invNormalLen = 1.0 / Math.Sqrt(gx * gx + gy * gy + 1.0);
        var dot = (gx * 0.5 + gy * 0.5 + lightZ) * invNormalLen;
        return Math.Clamp(1.0 + (dot - lightZ) * 1.45, 0.42, 1.38);
    }

    internal sealed class HillshadeGridMetrics
    {
        private const double DefaultPlanetRadiusKm = 6371.0;
        private const double DegreesToRadians = Math.PI / 180.0;

        public double[] StepXKm { get; }
        public double StepYKm { get; }
        public bool WrapX { get; }

        private HillshadeGridMetrics(double[] stepXKm, double stepYKm, bool wrapX)
        {
            StepXKm = stepXKm;
            StepYKm = stepYKm;
            WrapX = wrapX;
        }

        public static HillshadeGridMetrics Create(int width, int height, MapSpatialReference? spatialReference)
        {
            var safeW = Math.Max(1, width);
            var safeH = Math.Max(1, height);
            var useRef = spatialReference is not null &&
                         spatialReference.GridWidth == safeW &&
                         spatialReference.GridHeight == safeH;
            var spherical = !useRef || spatialReference!.WorldModel.Kind == WorldModelKind.Spherical;
            var radiusKm = spherical && useRef
                ? (spatialReference!.WorldModel.PlanetRadiusKilometers ?? DefaultPlanetRadiusKm)
                : DefaultPlanetRadiusKm;
            var lonSpanDeg = useRef ? spatialReference!.LongitudeSpan : 360.0;
            var latSpanDeg = useRef ? spatialReference!.Coverage.LatitudeSpan : 180.0;
            var northLat = useRef ? spatialReference!.NorthLatitude : 90.0;
            var wrapX = !useRef || spatialReference!.Topology == GridTopologyKind.CylindricalX;

            var stepYKm = Math.Max(0.5, radiusKm * (latSpanDeg / safeH) * DegreesToRadians);
            var baseStepXKm = Math.Max(0.5, radiusKm * (lonSpanDeg / safeW) * DegreesToRadians);
            var stepXKm = new double[safeH];

            for (var y = 0; y < safeH; y++)
            {
                var latDeg = northLat - ((y + 0.5) / safeH) * latSpanDeg;
                var cosLat = spherical ? Math.Max(0.24, Math.Cos(latDeg * DegreesToRadians)) : 1.0;
                stepXKm[y] = Math.Max(0.5, baseStepXKm * cosLat);
            }

            return new HillshadeGridMetrics(stepXKm, stepYKm, wrapX);
        }
    }
}
