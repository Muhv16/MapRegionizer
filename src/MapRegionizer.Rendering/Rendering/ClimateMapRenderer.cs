using MapRegionizer.Core.Domain;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace MapRegionizer.Rendering;

internal static class ClimateMapRenderer
{
    internal static void RenderClimateToFile(GeneratedMap map, string filePath, ClimateRenderOptions? options = null, AvifEncodeOptions? avifOptions = null)
    {
        using var image = RenderClimate(map, options);
        ImageOutputWriter.SaveToFile(image, filePath, avifOptions);
    }

    internal static Image<Rgba32> RenderClimate(GeneratedMap map, ClimateRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        var climate = map.Climate ?? throw new InvalidOperationException("The map does not contain climate data.");

        options ??= new ClimateRenderOptions();
        var elevation = map.Elevation;
        var width = Math.Max(1, (int)Math.Ceiling(map.Bounds.Width * options.Scale));
        var height = Math.Max(1, (int)Math.Ceiling(map.Bounds.Height * options.Scale));
        var image = new Image<Rgba32>(width, height);
        var pixelSize = Math.Max(double.Epsilon, map.Bounds.UnitsPerCell * options.Scale);
        var elevationOptions = options.Elevation;
        var hillshadeMetrics = options.DrawHillshade && elevation is not null &&
            options.Mode is ClimateRenderMode.Biomes or
                ClimateRenderMode.ChemicalWeathering or
                ClimateRenderMode.EvaporitePotential or
                ClimateRenderMode.CoastalUpwelling
            ? ElevationMapRenderer.HillshadeGridMetrics.Create(elevation.Width, elevation.Height, map.SpatialReference)
            : null;

        image.ProcessPixelRows(accessor =>
        {
            for (var y = 0; y < accessor.Height; y++)
            {
                var row = accessor.GetRowSpan(y);
                var sourceY = Math.Clamp((int)(y / pixelSize), 0, climate.Height - 1);
                for (var x = 0; x < row.Length; x++)
                {
                    var sourceX = Math.Clamp((int)(x / pixelSize), 0, climate.Width - 1);
                    var shade = hillshadeMetrics is not null && elevation is not null
                        ? ElevationMapRenderer.ComputeHillshade(elevation, Math.Min(sourceX, elevation.Width - 1), Math.Min(sourceY, elevation.Height - 1), elevationOptions, hillshadeMetrics)
                        : 1.0;
                    row[x] = GetClimateColor(map, climate, sourceX, sourceY, shade, options);
                }
            }
        });

        if (options.Mode == ClimateRenderMode.Biomes && map.Hydrology is not null)
        {
            if (options.DrawRiverValleyAccents)
                RiverOverlayRenderer.DrawRiverValleyAccents(image, map.Hydrology, map.Bounds.UnitsPerCell, options);

            if (!options.DrawRivers)
                return image;

            RiverOverlayRenderer.DrawRivers(image, map.Hydrology, map.Bounds.UnitsPerCell, new RiverRenderOptions
            {
                Scale = options.Scale,
                Opacity = options.PresentationRiverOpacity
            });
        }

        return image;
    }

    internal static Rgba32 GetClimateColor(GeneratedMap map, ClimateMap climate, int x, int y, double shade, ClimateRenderOptions options)
    {
        return options.Mode switch
        {
            ClimateRenderMode.DebugBiomes => GetBiomeColor(climate.GetBiome(x, y), options),
            ClimateRenderMode.Temperature => GetTemperatureColor(climate.GetMeanAnnualTemperature(x, y), options),
            ClimateRenderMode.Moisture => ColorBlending.GetUnitColor(climate.GetMoisture(x, y), options.DryColor, options.WetColor),
            ClimateRenderMode.BiomeMoisture => ColorBlending.GetUnitColor(climate.GetBiomeMoisture(x, y), options.DryColor, options.WetColor),
            ClimateRenderMode.Precipitation => ColorBlending.GetUnitColor(climate.GetPrecipitation(x, y), options.DryColor, options.RainColor),
            ClimateRenderMode.Seasonality => ColorBlending.GetUnitColor(Math.Clamp(climate.GetSeasonality(x, y) / 36.0, 0, 1), options.LowSeasonalityColor, options.HighSeasonalityColor),
            ClimateRenderMode.Habitability => ColorBlending.GetUnitColor(climate.GetHabitability(x, y), options.LowHabitabilityColor, options.HighHabitabilityColor),
            ClimateRenderMode.Agriculture => ColorBlending.GetUnitColor(climate.GetAgriculturalPotential(x, y), options.LowAgricultureColor, options.HighAgricultureColor),
            ClimateRenderMode.Ice => ColorBlending.GetUnitColor(climate.GetIceScore(x, y), options.NoIceColor, options.IceColor),
            ClimateRenderMode.ChemicalWeathering => GetChemicalWeatheringColor(map, climate, x, y, shade, options),
            ClimateRenderMode.EvaporitePotential => GetEvaporitePotentialColor(map, climate, x, y, shade, options),
            ClimateRenderMode.CoastalUpwelling => GetCoastalUpwellingColor(map, climate, x, y, shade, options),
            _ => GetBiomeReliefColor(map, climate, x, y, shade, options)
        };
    }

    internal static Rgba32 GetChemicalWeatheringColor(GeneratedMap map, ClimateMap climate, int x, int y, double shade, ClimateRenderOptions options)
    {
        var isWater = IsDiagnosticWater(map, climate, x, y, out var isInlandLake, out var elevMeters);
        if (isWater)
            return GetDiagnosticWaterColor(options, isInlandLake, elevMeters);

        var baseColor = GetDiagnosticLandBaseColor(options, elevMeters, shade);
        var value = Math.Clamp(climate.GetChemicalWeathering(x, y), 0.0, 1.0);
        if (value <= 0.03)
            return baseColor;

        var ramp = value < 0.48
            ? ColorBlending.LerpColor(options.DiagnosticLandBaseColor, options.WeatheringMidColor, value / 0.48)
            : ColorBlending.LerpColor(options.WeatheringMidColor, options.WeatheringHighColor, (value - 0.48) / 0.52);
        var blend = Math.Clamp(0.28 + Math.Pow(value, 0.78) * 0.72, 0.0, 1.0);
        return ColorBlending.ApplyShade(ColorBlending.Blend(baseColor, ramp, blend), shade, 0.28);
    }

    internal static Rgba32 GetEvaporitePotentialColor(GeneratedMap map, ClimateMap climate, int x, int y, double shade, ClimateRenderOptions options)
    {
        var isWater = IsDiagnosticWater(map, climate, x, y, out var isInlandLake, out var elevMeters);
        if (isWater)
            return GetDiagnosticWaterColor(options, isInlandLake, elevMeters);

        var baseColor = GetDiagnosticLandBaseColor(options, elevMeters, shade);
        var value = Math.Clamp(climate.GetEvaporitePotential(x, y), 0.0, 1.0);
        if (value <= 0.03)
            return baseColor;

        var ramp = value < 0.45
            ? ColorBlending.LerpColor(options.DiagnosticLandBaseColor, options.EvaporiteMidColor, value / 0.45)
            : ColorBlending.LerpColor(options.EvaporiteMidColor, options.EvaporiteHighColor, (value - 0.45) / 0.55);
        var blend = Math.Clamp(0.32 + Math.Pow(value, 0.72) * 0.68, 0.0, 1.0);
        return ColorBlending.ApplyShade(ColorBlending.Blend(baseColor, ramp, blend), shade, 0.24);
    }

    internal static Rgba32 GetCoastalUpwellingColor(GeneratedMap map, ClimateMap climate, int x, int y, double shade, ClimateRenderOptions options)
    {
        var isWater = IsDiagnosticWater(map, climate, x, y, out var isInlandLake, out var elevMeters);
        if (!isWater)
            return GetDiagnosticLandBaseColor(options, elevMeters, shade);

        var waterBase = GetDiagnosticWaterColor(options, isInlandLake, elevMeters);
        var value = Math.Clamp(climate.GetCoastalUpwelling(x, y), 0.0, 1.0);
        if (value <= 0.02)
            return waterBase;

        var ramp = value < 0.48
            ? ColorBlending.LerpColor(options.DiagnosticOceanColor, options.UpwellingMidColor, value / 0.48)
            : ColorBlending.LerpColor(options.UpwellingMidColor, options.UpwellingHighColor, (value - 0.48) / 0.52);
        var blend = Math.Clamp(0.35 + Math.Pow(value, 0.70) * 0.65, 0.0, 1.0);
        return ColorBlending.Blend(waterBase, ramp, blend);
    }

    private static bool IsDiagnosticWater(GeneratedMap map, ClimateMap climate, int x, int y, out bool isInlandLake, out double elevationMeters)
    {
        isInlandLake = false;
        elevationMeters = 0.0;
        var elevation = map.Elevation;
        if (elevation is null)
            return climate.GetBiome(x, y) == BiomeKind.Ocean;

        var sx = Math.Min(x, elevation.Width - 1);
        var sy = Math.Min(y, elevation.Height - 1);
        elevationMeters = elevation.GetBedElevation(sx, sy);
        if (!elevation.HasWaterSurface(sx, sy) && climate.GetBiome(x, y) != BiomeKind.Ocean)
            return false;

        if (map.WaterBodyTopology is not null)
        {
            var kind = map.WaterBodyTopology.GetKind(sx, sy);
            isInlandLake = kind is WaterBodyKind.InlandLake or WaterBodyKind.InlandSea;
        }
        else if (elevation.GetWaterSurface(sx, sy) > 0.0)
        {
            isInlandLake = true;
        }

        return true;
    }

    private static Rgba32 GetDiagnosticWaterColor(ClimateRenderOptions options, bool isInlandLake, double bedElevationMeters)
    {
        var ocean = options.DiagnosticOceanColor.ToRgba32();
        if (isInlandLake)
            return ColorBlending.Blend(ocean, new Rgba32(46, 98, 134, 255), 0.55);

        // Subtle shelf brightening so continental shelves remain visible behind coastal upwelling and land indices.
        var shelfFactor = Math.Clamp(1.0 - Math.Abs(Math.Min(0.0, bedElevationMeters)) / 1800.0, 0.0, 1.0);
        return ColorBlending.Blend(ocean, new Rgba32(34, 72, 108, 255), shelfFactor * 0.36);
    }

    private static Rgba32 GetDiagnosticLandBaseColor(ClimateRenderOptions options, double elevationMeters, double shade)
    {
        var elevNorm = Math.Clamp(Math.Max(0.0, elevationMeters) / 4200.0, 0.0, 1.0);
        var baseLand = ColorBlending.Blend(options.DiagnosticLandBaseColor.ToRgba32(), new Rgba32(118, 114, 108, 255), elevNorm * 0.55);
        return ColorBlending.ApplyShade(baseLand, shade, 0.34);
    }

    internal static Rgba32 GetBiomeReliefColor(GeneratedMap map, ClimateMap climate, int x, int y, double shade, ClimateRenderOptions options)
    {
        var biome = climate.GetBiome(x, y);
        var elevation = map.Elevation;
        if (elevation is null)
            return GetBiomeColor(biome, options);

        var sourceX = Math.Min(x, elevation.Width - 1);
        var sourceY = Math.Min(y, elevation.Height - 1);
        var elevationOptions = options.Elevation;
        if (elevation.HasWaterSurface(sourceX, sourceY) || biome == BiomeKind.Ocean)
            return ElevationMapRenderer.GetFinalElevationColor(elevation, map.WaterSurfaces, map.WaterBodyTopology, sourceX, sourceY, shade, elevationOptions);

        var biomeColor = GetBoundaryAwareBiomeColor(climate, x, y, options);
        biomeColor = ApplyBiomeTexture(biomeColor, biome, x, y, climate, options);
        var terrainColor = ElevationMapRenderer.GetFinalElevationColor(elevation, map.WaterSurfaces, map.WaterBodyTopology, sourceX, sourceY, 1.0, elevationOptions);
        var terrainClass = elevation.GetTerrainClass(sourceX, sourceY);
        var reliefBlend = terrainClass switch
        {
            TerrainClassKind.Mountain => options.MountainReliefBlend,
            TerrainClassKind.Highland => options.HighlandReliefBlend,
            TerrainClassKind.DesertPlateauCandidate => options.PlateauReliefBlend,
            TerrainClassKind.DryBasin => options.BasinReliefBlend,
            _ => options.LandReliefBlend
        };

        var color = ColorBlending.Blend(biomeColor, terrainColor, reliefBlend);
        var ridge = elevation.GetRidgeContinuity(sourceX, sourceY);
        var foothill = elevation.GetFoothillInfluence(sourceX, sourceY);
        var mountainOverlay = climate.GetMountainOverlay(x, y);
        if (ridge > 0.18 || terrainClass == TerrainClassKind.Mountain || mountainOverlay > 0.34)
            color = ColorBlending.Blend(color, GetBiomeMountainTint(biome, options), Math.Clamp(0.16 + Math.Max(ridge, mountainOverlay) * 0.36, 0, options.MountainTintStrength));
        else if (foothill > 0.15)
            color = ColorBlending.Blend(color, terrainColor, Math.Clamp(foothill * 0.18, 0, 0.2));

        if (IsDesertBiome(biome))
            color = ApplyDesertPresentationModifiers(color, biome, x, y, options);

        var river = Math.Pow(climate.GetRiverValleyInfluence(x, y), options.RiverValleyOverlayGamma);
        if (river > options.RiverValleyOverlayThreshold)
            color = ColorBlending.Blend(color, options.RiverValleyOverlayColor.ToRgba32(), Math.Clamp((river - options.RiverValleyOverlayThreshold) / (1.0 - options.RiverValleyOverlayThreshold) * options.RiverValleyOverlayStrength, 0, options.RiverValleyOverlayStrength));

        var wetland = climate.GetWetlandInfluence(x, y);
        if (wetland > 0.12)
            color = ColorBlending.Blend(color, options.WetlandOverlayColor.ToRgba32(), Math.Clamp((wetland - 0.12) / 0.88 * options.WetlandOverlayStrength, 0, options.WetlandOverlayStrength));

        var snow = Math.Max(climate.GetSnowOverlay(x, y), climate.GetIceScore(x, y) * 0.72);
        if (snow > options.SnowOverlayThreshold)
            color = ColorBlending.Blend(color, options.IceColor.ToRgba32(), Math.Clamp((snow - options.SnowOverlayThreshold) / (1.0 - options.SnowOverlayThreshold) * options.IceOverlayStrength, 0, options.IceOverlayStrength));

        return ColorBlending.ApplyShade(color, shade, options.BiomeHillshadeStrength);
    }

    internal static Rgba32 GetBoundaryAwareBiomeColor(ClimateMap climate, int x, int y, ClimateRenderOptions options)
    {
        var center = climate.GetBiome(x, y);
        var color = GetBiomeColor(center, options);
        var neighborColor = new Rgba32(0, 0, 0, 255);
        var neighborCount = 0;

        for (var dy = -1; dy <= 1; dy++)
        {
            var yy = y + dy;
            if (yy < 0 || yy >= climate.Height)
                continue;

            for (var dx = -1; dx <= 1; dx++)
            {
                if (dx == 0 && dy == 0)
                    continue;

                var xx = RenderingGeometry.WrapX(x + dx, climate.Width);
                var neighbor = climate.GetBiome(xx, yy);
                if (neighbor == center)
                    continue;

                neighborColor = ColorBlending.Blend(neighborColor, GetBiomeColor(neighbor, options), 1.0 / (neighborCount + 1));
                neighborCount++;
            }
        }

        if (neighborCount == 0)
            return ColorBlending.BoostSaturation(color, options.BiomeCenterSaturationBoost, options.BiomeCenterValueBoost);

        var boundaryAmount = Math.Clamp((neighborCount - 1.0) / 7.0 * options.BiomeBoundaryBlend, 0, options.BiomeBoundaryBlend);
        return ColorBlending.Blend(color, neighborColor, boundaryAmount);
    }

    internal static Rgba32 ApplyBiomeTexture(Rgba32 color, BiomeKind biome, int x, int y, ClimateMap climate, ClimateRenderOptions options)
    {
        if (options.TextureStrength <= 0 || biome == BiomeKind.Ocean)
            return color;

        var fine = ColorBlending.HashNoise(x, y, 17);
        var broad = ColorBlending.HashNoise(x / 7, y / 7, 53);
        var value = biome switch
        {
            BiomeKind.TropicalRainforest or BiomeKind.TemperateRainforest or BiomeKind.BorealForest => fine * 0.65 + broad * 0.35 - 0.55,
            BiomeKind.Savanna => broad * 0.75 + fine * 0.25 - 0.42,
            BiomeKind.OpenWoodland => broad * 0.68 + fine * 0.32 - 0.48,
            BiomeKind.HotDesert or BiomeKind.SemiDesert => broad * 0.78 + fine * 0.22 - 0.34,
            BiomeKind.RockyDesert => broad * 0.46 + fine * 0.54 - 0.42,
            BiomeKind.Tundra or BiomeKind.PolarDesert => fine * 0.35 + broad * 0.65 - 0.50,
            BiomeKind.Marsh or BiomeKind.Floodplain or BiomeKind.Mangrove => fine - 0.42,
            _ => fine * 0.45 + broad * 0.55 - 0.50
        };

        var strength = Math.Clamp(Math.Abs(value) * options.TextureStrength, 0, options.TextureStrength);
        var target = value >= 0
            ? options.TextureLightColor.ToRgba32()
            : options.TextureDarkColor.ToRgba32();
        if (biome is BiomeKind.Marsh or BiomeKind.Floodplain or BiomeKind.Mangrove)
            target = value >= 0 ? options.WetlandTextureLightColor.ToRgba32() : options.WetlandTextureDarkColor.ToRgba32();

        return ColorBlending.Blend(color, target, strength);
    }

    internal static Rgba32 ApplyDesertPresentationModifiers(Rgba32 color, BiomeKind biome, int x, int y, ClimateRenderOptions options)
    {
        var broad = ColorBlending.HashNoise(x / 9, y / 9, 211);
        var streak = ColorBlending.HashNoise((x + y) / 11, (x - y) / 11, 307);
        var rocky = ColorBlending.HashNoise(x / 3, y / 3, 401);
        var warmAmount = Math.Clamp((broad - 0.28) * options.DesertWarmthStrength, 0, options.DesertWarmthStrength);
        var result = ColorBlending.Blend(color, options.DesertSunColor.ToRgba32(), warmAmount);

        if (biome is BiomeKind.RockyDesert or BiomeKind.ColdDesert)
            result = ColorBlending.Blend(result, options.DesertRockColor.ToRgba32(), Math.Clamp((rocky - 0.35) * options.DesertRockStrength, 0, options.DesertRockStrength));
        else
            result = ColorBlending.Blend(result, options.DesertDuneColor.ToRgba32(), Math.Clamp((streak - 0.38) * options.DesertDuneStrength, 0, options.DesertDuneStrength));

        return result;
    }

    internal static bool IsDesertBiome(BiomeKind biome) => biome is
        BiomeKind.HotDesert or
        BiomeKind.SemiDesert or
        BiomeKind.RockyDesert or
        BiomeKind.ColdDesert or
        BiomeKind.SaltFlat;

    internal static Rgba32 GetBiomeMountainTint(BiomeKind biome, ClimateRenderOptions options)
    {
        return biome switch
        {
            BiomeKind.HotDesert or BiomeKind.ColdDesert => options.DryMountainColor.ToRgba32(),
            BiomeKind.Tundra or BiomeKind.AlpineTundra or BiomeKind.PolarDesert => options.ColdMountainColor.ToRgba32(),
            BiomeKind.IceSheet => options.IceColor.ToRgba32(),
            _ => options.MountainColor.ToRgba32()
        };
    }

    internal static Rgba32 GetTemperatureColor(double temperature, ClimateRenderOptions options)
    {
        if (temperature < -10)
            return ColorBlending.LerpColor(options.ExtremeColdColor, options.ColdColor, Math.Clamp((temperature + 35.0) / 25.0, 0, 1));
        if (temperature < 8)
            return ColorBlending.LerpColor(options.ColdColor, options.CoolColor, Math.Clamp((temperature + 10.0) / 18.0, 0, 1));
        if (temperature < 22)
            return ColorBlending.LerpColor(options.CoolColor, options.WarmColor, Math.Clamp((temperature - 8.0) / 14.0, 0, 1));

        return ColorBlending.LerpColor(options.WarmColor, options.HotColor, Math.Clamp((temperature - 22.0) / 18.0, 0, 1));
    }

    internal static Rgba32 GetBiomeColor(BiomeKind biome, ClimateRenderOptions options)
    {
        return biome switch
        {
            BiomeKind.Ocean => options.OceanColor.ToRgba32(),
            BiomeKind.TropicalRainforest => options.TropicalRainforestColor.ToRgba32(),
            BiomeKind.MonsoonForest => options.MonsoonForestColor.ToRgba32(),
            BiomeKind.DryTropicalForest => options.DryTropicalForestColor.ToRgba32(),
            BiomeKind.TropicalSeasonalForest => options.TropicalSeasonalForestColor.ToRgba32(),
            BiomeKind.Savanna => options.SavannaColor.ToRgba32(),
            BiomeKind.OpenWoodland => options.OpenWoodlandColor.ToRgba32(),
            BiomeKind.HotDesert => options.HotDesertColor.ToRgba32(),
            BiomeKind.SemiDesert => options.SemiDesertColor.ToRgba32(),
            BiomeKind.RockyDesert => options.RockyDesertColor.ToRgba32(),
            BiomeKind.SaltFlat => options.SaltFlatColor.ToRgba32(),
            BiomeKind.ColdDesert => options.ColdDesertColor.ToRgba32(),
            BiomeKind.Steppe => options.SteppeColor.ToRgba32(),
            BiomeKind.XericShrubland => options.XericShrublandColor.ToRgba32(),
            BiomeKind.MediterraneanShrubland => options.MediterraneanShrublandColor.ToRgba32(),
            BiomeKind.TemperateGrassland => options.TemperateGrasslandColor.ToRgba32(),
            BiomeKind.TemperateForest => options.TemperateForestColor.ToRgba32(),
            BiomeKind.TemperateRainforest => options.TemperateRainforestColor.ToRgba32(),
            BiomeKind.BorealForest => options.BorealForestColor.ToRgba32(),
            BiomeKind.Tundra => options.TundraColor.ToRgba32(),
            BiomeKind.PolarDesert => options.PolarDesertColor.ToRgba32(),
            BiomeKind.IceSheet => options.IceColor.ToRgba32(),
            BiomeKind.AlpineTundra => options.AlpineTundraColor.ToRgba32(),
            BiomeKind.Wetland => options.WetlandColor.ToRgba32(),
            BiomeKind.Floodplain => options.FloodplainColor.ToRgba32(),
            BiomeKind.Marsh => options.MarshColor.ToRgba32(),
            BiomeKind.Mangrove => options.MangroveColor.ToRgba32(),
            BiomeKind.MontaneForest => options.MontaneForestColor.ToRgba32(),
            BiomeKind.CloudForest => options.CloudForestColor.ToRgba32(),
            BiomeKind.SnowyMountain => options.SnowyMountainColor.ToRgba32(),
            BiomeKind.VolcanicBadlands => options.VolcanicBadlandsColor.ToRgba32(),
            _ => options.UnknownBiomeColor.ToRgba32()
        };
    }
}
