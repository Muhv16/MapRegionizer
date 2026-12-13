using MapRegionizer.Core.Domain;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Drawing;
using SixLabors.ImageSharp.Drawing.Processing;
using SixLabors.ImageSharp.PixelFormats;

namespace MapRegionizer.Rendering;

internal static class TectonicDiagnosticRenderer
{
    internal static void RenderTectonicProvincesToFile(
        GeneratedMap map,
        string filePath,
        TectonicProvincesRenderOptions? options = null,
        AvifEncodeOptions? avifOptions = null)
    {
        using var image = RenderTectonicProvinces(map, options);
        ImageOutputWriter.SaveToFile(image, filePath, avifOptions);
    }

    internal static Image<Rgba32> RenderTectonicProvinces(
        GeneratedMap map,
        TectonicProvincesRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        var tectonics = map.TectonicPlates ?? throw new InvalidOperationException("The map does not contain tectonic plate data.");
        var crustFields = tectonics.CrustFields ?? throw new InvalidOperationException("The map does not contain crust field data.");

        options ??= new TectonicProvincesRenderOptions();
        var orogens = tectonics.OrogenProvinces;
        var architecture = tectonics.CrustalArchitecture;

        var width = Math.Max(1, (int)Math.Ceiling(map.Bounds.Width * options.Scale));
        var height = Math.Max(1, (int)Math.Ceiling(map.Bounds.Height * options.Scale));
        var image = new Image<Rgba32>(width, height);
        var pixelSize = Math.Max(double.Epsilon, map.Bounds.UnitsPerCell * options.Scale);

        image.ProcessPixelRows(accessor =>
        {
            for (var y = 0; y < accessor.Height; y++)
            {
                var row = accessor.GetRowSpan(y);
                var sy = Math.Clamp((int)(y / pixelSize), 0, crustFields.Height - 1);
                for (var x = 0; x < row.Length; x++)
                {
                    var sx = Math.Clamp((int)(x / pixelSize), 0, crustFields.Width - 1);
                    var province = crustFields.GetProvinceKind(sx, sy);
                    var isLand = IsLandCell(crustFields, architecture, sx, sy);
                    var color = GetProvinceColor(province, crustFields, orogens, sx, sy, isLand, options);

                    if (options.DrawOphioliteSutures)
                    {
                        var ophiolite = crustFields.GetOphioliteIntensity(sx, sy);
                        if (ophiolite >= options.OphioliteHighlightThreshold)
                        {
                            var strength = Math.Clamp(
                                (ophiolite - options.OphioliteHighlightThreshold) / Math.Max(0.05, 1.0 - options.OphioliteHighlightThreshold),
                                0.45,
                                1.0);
                            color = ColorBlending.Blend(color, options.OphioliteSutureColor.ToRgba32(), strength);
                        }
                    }

                    row[x] = color;
                }
            }
        });

        if (options.DrawCoastlines)
            DrawCoastlines(image, map, options.CoastlineColor, options.Scale);

        if (options.DrawPlateBoundaries)
            TectonicPlateRenderer.DrawPlateBoundaries(image, tectonics, map.Bounds.UnitsPerCell, options);

        return image;
    }

    internal static void RenderTectonicOrogenyAgeToFile(
        GeneratedMap map,
        string filePath,
        TectonicOrogenyAgeRenderOptions? options = null,
        AvifEncodeOptions? avifOptions = null)
    {
        using var image = RenderTectonicOrogenyAge(map, options);
        ImageOutputWriter.SaveToFile(image, filePath, avifOptions);
    }

    internal static Image<Rgba32> RenderTectonicOrogenyAge(
        GeneratedMap map,
        TectonicOrogenyAgeRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        var tectonics = map.TectonicPlates ?? throw new InvalidOperationException("The map does not contain tectonic plate data.");
        var crustFields = tectonics.CrustFields ?? throw new InvalidOperationException("The map does not contain crust field data.");

        options ??= new TectonicOrogenyAgeRenderOptions();
        var architecture = tectonics.CrustalArchitecture;
        var maxOceanicAge = Math.Max(1.0, options.MaxOceanicAgeMa);
        var maxContinentalAge = Math.Max(100.0, options.MaxContinentalAgeMa);

        var width = Math.Max(1, (int)Math.Ceiling(map.Bounds.Width * options.Scale));
        var height = Math.Max(1, (int)Math.Ceiling(map.Bounds.Height * options.Scale));
        var image = new Image<Rgba32>(width, height);
        var pixelSize = Math.Max(double.Epsilon, map.Bounds.UnitsPerCell * options.Scale);

        image.ProcessPixelRows(accessor =>
        {
            for (var y = 0; y < accessor.Height; y++)
            {
                var row = accessor.GetRowSpan(y);
                var sy = Math.Clamp((int)(y / pixelSize), 0, crustFields.Height - 1);
                for (var x = 0; x < row.Length; x++)
                {
                    var sx = Math.Clamp((int)(x / pixelSize), 0, crustFields.Width - 1);
                    var oceanicAge = crustFields.GetOceanicAge(sx, sy);

                    if (!double.IsNaN(oceanicAge))
                    {
                        row[x] = EvaluateOceanicAgeColor(oceanicAge / maxOceanicAge);
                        continue;
                    }

                    var lastOrogenyAge = crustFields.GetLastOrogenyAge(sx, sy);
                    var continentalAge = crustFields.GetContinentalAge(sx, sy);
                    var effectiveAge = !double.IsNaN(lastOrogenyAge)
                        ? lastOrogenyAge
                        : !double.IsNaN(continentalAge)
                            ? continentalAge
                            : 0.0;

                    var color = EvaluateContinentalAgeColor(effectiveAge, maxContinentalAge);
                    if (!IsLandCell(crustFields, architecture, sx, sy) && options.ShelfTintStrength > 0)
                        color = ColorBlending.Blend(color, options.ShelfSlateTintColor.ToRgba32(), options.ShelfTintStrength);

                    row[x] = color;
                }
            }
        });

        if (options.DrawCoastlines)
            DrawCoastlines(image, map, options.CoastlineColor, options.Scale);

        if (options.DrawPlateBoundaries)
            TectonicPlateRenderer.DrawPlateBoundaries(image, tectonics, map.Bounds.UnitsPerCell, options);

        return image;
    }

    internal static void RenderTectonicBasinsToFile(
        GeneratedMap map,
        string filePath,
        TectonicBasinsRenderOptions? options = null,
        AvifEncodeOptions? avifOptions = null)
    {
        using var image = RenderTectonicBasins(map, options);
        ImageOutputWriter.SaveToFile(image, filePath, avifOptions);
    }

    internal static Image<Rgba32> RenderTectonicBasins(
        GeneratedMap map,
        TectonicBasinsRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        var tectonics = map.TectonicPlates ?? throw new InvalidOperationException("The map does not contain tectonic plate data.");
        var basins = tectonics.SedimentaryBasins ?? throw new InvalidOperationException("The map does not contain sedimentary basin data.");

        options ??= new TectonicBasinsRenderOptions();
        var crustFields = tectonics.CrustFields;
        var architecture = tectonics.CrustalArchitecture;
        var maxThicknessKm = Math.Max(0.5, options.MaxThicknessReferenceKm);

        var width = Math.Max(1, (int)Math.Ceiling(map.Bounds.Width * options.Scale));
        var height = Math.Max(1, (int)Math.Ceiling(map.Bounds.Height * options.Scale));
        var image = new Image<Rgba32>(width, height);
        var pixelSize = Math.Max(double.Epsilon, map.Bounds.UnitsPerCell * options.Scale);

        image.ProcessPixelRows(accessor =>
        {
            for (var y = 0; y < accessor.Height; y++)
            {
                var row = accessor.GetRowSpan(y);
                var sy = Math.Clamp((int)(y / pixelSize), 0, basins.Height - 1);
                for (var x = 0; x < row.Length; x++)
                {
                    var sx = Math.Clamp((int)(x / pixelSize), 0, basins.Width - 1);
                    var kind = basins.GetBasinKind(sx, sy);

                    if (kind == SedimentaryBasinKind.None)
                    {
                        row[x] = GetBasinBackgroundColor(crustFields, architecture, sx, sy, options);
                        continue;
                    }

                    var baseHue = GetBasinKindColor(kind, options).ToRgba32();
                    var thicknessKm = Math.Max(0.0, basins.GetSedimentThicknessKm(sx, sy));
                    var thicknessNorm = Math.Clamp(thicknessKm / maxThicknessKm, 0.0, 1.0);
                    var luminanceBlend = 0.36 + 0.64 * Math.Pow(thicknessNorm, 0.72);
                    var neutralDark = options.OceanBackgroundColor.ToRgba32();
                    var color = ColorBlending.Blend(neutralDark, baseHue, luminanceBlend);

                    if (thicknessNorm > 0.72)
                    {
                        var coreHighlight = (thicknessNorm - 0.72) / 0.28 * 0.16;
                        color = ColorBlending.Blend(color, new Rgba32(255, 255, 245, 255), coreHighlight);
                    }

                    if (options.DrawThermalMaturityContours)
                    {
                        var maturity = basins.GetThermalMaturity(sx, sy);
                        var tier = GetMaturityTier(maturity, options);
                        if (tier > 0)
                        {
                            var tierColor = GetMaturityTierColor(tier, options).ToRgba32();
                            if (options.ThermalMaturityTintStrength > 0)
                                color = ColorBlending.Blend(color, tierColor, options.ThermalMaturityTintStrength * (0.65 + 0.35 * tier / 3.0));

                            if (IsMaturityContourBoundary(basins, sx, sy, tier, options))
                            {
                                var contourBlend = tier switch
                                {
                                    1 => 0.56,
                                    2 => 0.68,
                                    _ => 0.74
                                };
                                color = ColorBlending.Blend(color, tierColor, contourBlend);
                            }
                        }
                    }

                    row[x] = color;
                }
            }
        });

        if (options.DrawCoastlines)
            DrawCoastlines(image, map, options.CoastlineColor, options.Scale);

        if (options.DrawPlateBoundaries)
            TectonicPlateRenderer.DrawPlateBoundaries(image, tectonics, map.Bounds.UnitsPerCell, options);

        return image;
    }

    internal static void RenderTectonicMagmatismLithosphereToFile(
        GeneratedMap map,
        string filePath,
        TectonicMagmatismLithosphereRenderOptions? options = null,
        AvifEncodeOptions? avifOptions = null)
    {
        using var image = RenderTectonicMagmatismLithosphere(map, options);
        ImageOutputWriter.SaveToFile(image, filePath, avifOptions);
    }

    internal static Image<Rgba32> RenderTectonicMagmatismLithosphere(
        GeneratedMap map,
        TectonicMagmatismLithosphereRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        var tectonics = map.TectonicPlates ?? throw new InvalidOperationException("The map does not contain tectonic plate data.");
        var crustFields = tectonics.CrustFields ?? throw new InvalidOperationException("The map does not contain crust field data.");

        options ??= new TectonicMagmatismLithosphereRenderOptions();
        var maxLithosphereKm = Math.Max(180.0, options.MaxLithosphereThicknessKm);

        var width = Math.Max(1, (int)Math.Ceiling(map.Bounds.Width * options.Scale));
        var height = Math.Max(1, (int)Math.Ceiling(map.Bounds.Height * options.Scale));
        var image = new Image<Rgba32>(width, height);
        var pixelSize = Math.Max(double.Epsilon, map.Bounds.UnitsPerCell * options.Scale);

        image.ProcessPixelRows(accessor =>
        {
            for (var y = 0; y < accessor.Height; y++)
            {
                var row = accessor.GetRowSpan(y);
                var sy = Math.Clamp((int)(y / pixelSize), 0, crustFields.Height - 1);
                for (var x = 0; x < row.Length; x++)
                {
                    var sx = Math.Clamp((int)(x / pixelSize), 0, crustFields.Width - 1);
                    var lithosphereKm = crustFields.GetLithosphereThicknessKm(sx, sy);
                    var color = EvaluateLithosphereColor(lithosphereKm, options.CratonKeelThresholdKm, maxLithosphereKm);

                    if (options.DrawCratonKeelContour &&
                        lithosphereKm >= options.CratonKeelThresholdKm &&
                        IsLithosphereKeelBoundary(crustFields, sx, sy, options.CratonKeelThresholdKm))
                    {
                        color = ColorBlending.Blend(color, options.CratonKeelContourColor.ToRgba32(), 0.78);
                    }

                    var magmatism = crustFields.GetMagmatismKind(sx, sy);
                    var intensity = Math.Clamp(crustFields.GetMagmatismIntensity(sx, sy), 0.0, 1.0);
                    if (magmatism != MagmatismKind.None && intensity >= options.MinVisibleMagmatismIntensity)
                    {
                        var magColor = GetMagmatismColor(magmatism, options).ToRgba32();
                        var blend = magmatism is MagmatismKind.Kimberlite or MagmatismKind.AlkalineCarbonatite
                            ? Math.Clamp(0.68 + 0.30 * intensity, 0.0, 0.98)
                            : Math.Clamp(0.36 + 0.58 * Math.Pow(intensity, 0.68), 0.0, 0.94);
                        color = ColorBlending.Blend(color, magColor, blend);
                    }

                    row[x] = color;
                }
            }
        });

        if (options.DrawCoastlines)
            DrawCoastlines(image, map, options.CoastlineColor, options.Scale);

        if (options.DrawPlateBoundaries)
            TectonicPlateRenderer.DrawPlateBoundaries(image, tectonics, map.Bounds.UnitsPerCell, options);

        if (tectonics.History is { } history)
        {
            if (options.DrawPlumeTracks && history.PlumeTracks is { Count: > 0 } tracks)
                DrawPlumeTracks(image, tracks, map.Bounds.UnitsPerCell, options);

            if (options.DrawLipMarkers && history.LargeIgneousProvinces is { Count: > 0 } lips)
                DrawLipMarkers(image, lips, map.Bounds.UnitsPerCell, options);
        }

        return image;
    }

    private static Rgba32 GetProvinceColor(
        TectonicProvinceKind province,
        CrustFieldMap crustFields,
        OrogenProvinceMap? orogens,
        int x,
        int y,
        bool isLand,
        TectonicProvincesRenderOptions options)
    {
        switch (province)
        {
            case TectonicProvinceKind.OceanicAbyssal:
                {
                    var baseColor = options.OceanicAbyssalColor.ToRgba32();
                    var age = crustFields.GetOceanicAge(x, y);
                    if (!double.IsNaN(age))
                    {
                        var ageT = Math.Clamp(age / 220.0, 0.0, 1.0);
                        return ColorBlending.ApplyShade(baseColor, 1.08 - 0.16 * ageT, 0.7);
                    }

                    return baseColor;
                }
            case TectonicProvinceKind.MidOceanRidge:
                return options.MidOceanRidgeColor.ToRgba32();
            case TectonicProvinceKind.OceanicTrench:
                return options.OceanicTrenchColor.ToRgba32();
            case TectonicProvinceKind.OceanicArc:
                return options.OceanicArcColor.ToRgba32();
            case TectonicProvinceKind.OceanicPlateau:
                return options.OceanicPlateauColor.ToRgba32();
            case TectonicProvinceKind.BackArcOceanic:
                return options.BackArcOceanicColor.ToRgba32();
            case TectonicProvinceKind.PassiveMarginShelf:
                return (isLand ? options.PassiveMarginLandColor : options.PassiveMarginShelfWaterColor).ToRgba32();
            case TectonicProvinceKind.ActiveMargin:
                return (isLand ? options.ActiveMarginLandColor : options.ActiveMarginWaterColor).ToRgba32();
            case TectonicProvinceKind.CratonShield:
                return options.CratonShieldColor.ToRgba32();
            case TectonicProvinceKind.CratonPlatform:
                return options.CratonPlatformColor.ToRgba32();
            case TectonicProvinceKind.GreenstoneBelt:
                return options.GreenstoneBeltColor.ToRgba32();
            case TectonicProvinceKind.ActiveCollisionalOrogen:
                return options.ActiveCollisionalOrogenColor.ToRgba32();
            case TectonicProvinceKind.ActiveSubductionOrogen:
                return options.ActiveSubductionOrogenColor.ToRgba32();
            case TectonicProvinceKind.AncientFoldBelt:
                {
                    var epoch = orogens?.GetEpoch(x, y) ?? OrogenicEpoch.None;
                    if (epoch == OrogenicEpoch.None)
                    {
                        var fallbackAge = crustFields.GetLastOrogenyAge(x, y);
                        if (double.IsNaN(fallbackAge))
                            fallbackAge = crustFields.GetContinentalAge(x, y);
                        epoch = InferEpochFromAge(fallbackAge);
                    }

                    var color = epoch switch
                    {
                        OrogenicEpoch.Alpine => options.ActiveCollisionalOrogenColor.ToRgba32(),
                        OrogenicEpoch.Mesozoic => options.MesozoicFoldBeltColor.ToRgba32(),
                        OrogenicEpoch.Hercynian => options.HercynianFoldBeltColor.ToRgba32(),
                        OrogenicEpoch.Caledonian => options.CaledonianFoldBeltColor.ToRgba32(),
                        OrogenicEpoch.Baikalian => options.BaikalianFoldBeltColor.ToRgba32(),
                        OrogenicEpoch.Precambrian => options.PrecambrianFoldBeltColor.ToRgba32(),
                        _ => options.HercynianFoldBeltColor.ToRgba32()
                    };

                    if (orogens is not null && orogens.GetStyle(x, y) == OrogenStyle.IntraplateReactivated)
                        color = ColorBlending.Blend(color, options.ActiveCollisionalOrogenColor.ToRgba32(), 0.24);

                    return color;
                }
            case TectonicProvinceKind.OphioliteSuture:
                return options.OphioliteSutureColor.ToRgba32();
            case TectonicProvinceKind.ContinentalRift:
                return options.ContinentalRiftColor.ToRgba32();
            case TectonicProvinceKind.Aulacogen:
                return options.AulacogenColor.ToRgba32();
            case TectonicProvinceKind.ForelandBasin:
                return options.ForelandBasinColor.ToRgba32();
            case TectonicProvinceKind.IntracratonicBasin:
                return options.IntracratonicBasinColor.ToRgba32();
            case TectonicProvinceKind.BackArcBasin:
                return options.BackArcBasinColor.ToRgba32();
            case TectonicProvinceKind.IntermontaneBasin:
                return options.IntermontaneBasinColor.ToRgba32();
            case TectonicProvinceKind.LargeIgneousProvince:
                return options.LargeIgneousProvinceColor.ToRgba32();
            default:
                return options.OceanicAbyssalColor.ToRgba32();
        }
    }

    private static OrogenicEpoch InferEpochFromAge(double ageMa)
    {
        if (double.IsNaN(ageMa))
            return OrogenicEpoch.Hercynian;

        if (ageMa <= 66.0) return OrogenicEpoch.Alpine;
        if (ageMa <= 250.0) return OrogenicEpoch.Mesozoic;
        if (ageMa <= 400.0) return OrogenicEpoch.Hercynian;
        if (ageMa <= 540.0) return OrogenicEpoch.Caledonian;
        if (ageMa <= 1000.0) return OrogenicEpoch.Baikalian;
        return OrogenicEpoch.Precambrian;
    }

    private static Rgba32 EvaluateOceanicAgeColor(double normalizedAge)
    {
        var t = Math.Clamp(normalizedAge, 0.0, 1.0);
        return EvaluateGradient(
            t,
            (0.00, RenderingColor.FromRgb(216, 36, 38)),
            (0.16, RenderingColor.FromRgb(242, 138, 42)),
            (0.34, RenderingColor.FromRgb(238, 214, 68)),
            (0.54, RenderingColor.FromRgb(64, 184, 152)),
            (0.76, RenderingColor.FromRgb(42, 114, 198)),
            (1.00, RenderingColor.FromRgb(68, 44, 136)));
    }

    private static Rgba32 EvaluateContinentalAgeColor(double ageMa, double maxContinentalAgeMa)
    {
        var scaledAge = Math.Clamp(ageMa, 0.0, maxContinentalAgeMa) * (3600.0 / maxContinentalAgeMa);
        return EvaluateGradient(
            scaledAge,
            (0.0, RenderingColor.FromRgb(236, 72, 42)),
            (66.0, RenderingColor.FromRgb(244, 196, 62)),
            (250.0, RenderingColor.FromRgb(164, 178, 72)),
            (400.0, RenderingColor.FromRgb(72, 158, 126)),
            (540.0, RenderingColor.FromRgb(82, 124, 172)),
            (1000.0, RenderingColor.FromRgb(134, 98, 166)),
            (1800.0, RenderingColor.FromRgb(172, 92, 126)),
            (2500.0, RenderingColor.FromRgb(148, 52, 78)),
            (3600.0, RenderingColor.FromRgb(96, 26, 48)));
    }

    private static Rgba32 EvaluateLithosphereColor(double lithosphereKm, double cratonKeelThresholdKm, double maxLithosphereKm)
    {
        var clamped = Math.Clamp(lithosphereKm, 10.0, maxLithosphereKm);
        var keel = Math.Clamp(cratonKeelThresholdKm, 110.0, maxLithosphereKm - 10.0);
        return EvaluateGradient(
            clamped,
            (10.0, RenderingColor.FromRgb(84, 52, 44)),
            (45.0, RenderingColor.FromRgb(46, 56, 74)),
            (95.0, RenderingColor.FromRgb(54, 78, 108)),
            (keel - 15.0, RenderingColor.FromRgb(78, 108, 142)),
            (keel, RenderingColor.FromRgb(126, 168, 204)),
            (keel + 40.0, RenderingColor.FromRgb(166, 204, 232)),
            (maxLithosphereKm, RenderingColor.FromRgb(206, 232, 248)));
    }

    private static Rgba32 EvaluateGradient(double value, params (double Stop, RgbaColor Color)[] stops)
    {
        if (value <= stops[0].Stop)
            return stops[0].Color.ToRgba32();

        for (var i = 1; i < stops.Length; i++)
        {
            if (value <= stops[i].Stop)
            {
                var span = Math.Max(1e-9, stops[i].Stop - stops[i - 1].Stop);
                var amount = (value - stops[i - 1].Stop) / span;
                return ColorBlending.LerpColor(stops[i - 1].Color, stops[i].Color, amount);
            }
        }

        return stops[^1].Color.ToRgba32();
    }

    private static Rgba32 GetBasinBackgroundColor(
        CrustFieldMap? crustFields,
        CrustalArchitectureMap? architecture,
        int x,
        int y,
        TectonicBasinsRenderOptions options)
    {
        if (crustFields is not null)
        {
            var province = crustFields.GetProvinceKind(x, y);
            if (province is TectonicProvinceKind.CratonShield or TectonicProvinceKind.GreenstoneBelt)
                return options.ShieldBackgroundColor.ToRgba32();

            if (province is TectonicProvinceKind.ActiveCollisionalOrogen or
                TectonicProvinceKind.ActiveSubductionOrogen or
                TectonicProvinceKind.AncientFoldBelt or
                TectonicProvinceKind.OphioliteSuture)
                return options.OrogenBackgroundColor.ToRgba32();

            return IsLandCell(crustFields, architecture, x, y)
                ? options.LandBackgroundColor.ToRgba32()
                : options.OceanBackgroundColor.ToRgba32();
        }

        if (architecture is not null)
        {
            var domain = architecture.GetBaseDomain(x, y);
            return domain is BaseCrustalDomainKind.Craton or BaseCrustalDomainKind.ContinentalMargin
                ? options.LandBackgroundColor.ToRgba32()
                : options.OceanBackgroundColor.ToRgba32();
        }

        return options.OceanBackgroundColor.ToRgba32();
    }

    private static RgbaColor GetBasinKindColor(SedimentaryBasinKind kind, TectonicBasinsRenderOptions options) => kind switch
    {
        SedimentaryBasinKind.PassiveMargin => options.PassiveMarginBasinColor,
        SedimentaryBasinKind.Foreland => options.ForelandBasinColor,
        SedimentaryBasinKind.IntracratonicSag => options.IntracratonicSagBasinColor,
        SedimentaryBasinKind.RiftGraben => options.RiftGrabenBasinColor,
        SedimentaryBasinKind.Aulacogen => options.AulacogenBasinColor,
        SedimentaryBasinKind.BackArc => options.BackArcBasinColor,
        SedimentaryBasinKind.Intermontane => options.IntermontaneBasinColor,
        _ => options.LandBackgroundColor
    };

    private static int GetMaturityTier(double maturity, TectonicBasinsRenderOptions options)
    {
        if (maturity >= options.OvermatureMinMaturity)
            return 3;
        if (maturity >= options.GasWindowMinMaturity)
            return 2;
        if (maturity >= options.OilWindowMinMaturity)
            return 1;
        return 0;
    }

    private static RgbaColor GetMaturityTierColor(int tier, TectonicBasinsRenderOptions options) => tier switch
    {
        1 => options.OilWindowContourColor,
        2 => options.GasWindowContourColor,
        _ => options.OvermatureContourColor
    };

    private static bool IsMaturityContourBoundary(SedimentaryBasinMap basins, int x, int y, int tier, TectonicBasinsRenderOptions options)
    {
        if (x > 0 && GetMaturityTier(basins.GetThermalMaturity(x - 1, y), options) < tier)
            return true;
        if (x + 1 < basins.Width && GetMaturityTier(basins.GetThermalMaturity(x + 1, y), options) < tier)
            return true;
        if (y > 0 && GetMaturityTier(basins.GetThermalMaturity(x, y - 1), options) < tier)
            return true;
        if (y + 1 < basins.Height && GetMaturityTier(basins.GetThermalMaturity(x, y + 1), options) < tier)
            return true;
        return false;
    }

    private static bool IsLithosphereKeelBoundary(CrustFieldMap crustFields, int x, int y, double thresholdKm)
    {
        if (x > 0 && crustFields.GetLithosphereThicknessKm(x - 1, y) < thresholdKm)
            return true;
        if (x + 1 < crustFields.Width && crustFields.GetLithosphereThicknessKm(x + 1, y) < thresholdKm)
            return true;
        if (y > 0 && crustFields.GetLithosphereThicknessKm(x, y - 1) < thresholdKm)
            return true;
        if (y + 1 < crustFields.Height && crustFields.GetLithosphereThicknessKm(x, y + 1) < thresholdKm)
            return true;
        return false;
    }

    private static RgbaColor GetMagmatismColor(MagmatismKind kind, TectonicMagmatismLithosphereRenderOptions options) => kind switch
    {
        MagmatismKind.MidOceanRidge => options.MidOceanRidgeMagmatismColor,
        MagmatismKind.OceanHotspot => options.OceanHotspotMagmatismColor,
        MagmatismKind.CalcAlkalineArc => options.CalcAlkalineArcMagmatismColor,
        MagmatismKind.FelsicCollision => options.FelsicCollisionMagmatismColor,
        MagmatismKind.TholeiiticRift => options.TholeiiticRiftMagmatismColor,
        MagmatismKind.FloodBasaltLip => options.FloodBasaltLipMagmatismColor,
        MagmatismKind.AlkalineCarbonatite => options.AlkalineCarbonatiteMagmatismColor,
        MagmatismKind.Kimberlite => options.KimberliteMagmatismColor,
        _ => options.CratonKeelContourColor
    };

    private static bool IsLandCell(CrustFieldMap crustFields, CrustalArchitectureMap? architecture, int x, int y)
    {
        if (architecture is not null && x < architecture.Width && y < architecture.Height)
        {
            var domain = architecture.GetBaseDomain(x, y);
            return domain is BaseCrustalDomainKind.Craton or BaseCrustalDomainKind.ContinentalMargin;
        }

        var crust = crustFields.GetCrust(x, y);
        return crust is not (CrustKind.Oceanic or CrustKind.Shelf);
    }

    private static void DrawCoastlines(Image<Rgba32> image, GeneratedMap map, RgbaColor color, float scale)
    {
        if (map.Landmasses.Count == 0)
            return;

        var strokeWidth = Math.Max(0.85f, 1.0f * scale);
        var pen = Pens.Solid(color.ToImageSharpColor(), strokeWidth);
        RenderingGeometry.Paint(image, canvas =>
        {
            foreach (var landmass in map.Landmasses)
            {
                var path = RenderingGeometry.BuildPath(landmass.Shape, scale);
                canvas.Draw(pen, path);
            }
        }, antialias: false);
    }

    private static void DrawPlumeTracks(
        Image<Rgba32> image,
        IReadOnlyList<MantlePlumeTrack> tracks,
        double pixelSize,
        TectonicMagmatismLithosphereRenderOptions options)
    {
        var scale = Math.Max(0.25f, options.Scale);
        var trackWidth = Math.Max(1.4f, 1.5f * scale);
        var outlineWidth = trackWidth + Math.Max(1.4f, 1.5f * scale);
        var darkOutline = RenderingColor.FromRgba(16, 20, 28, 210);
        var headRadius = Math.Max(2.5f, 3.0f * scale);

        RenderingGeometry.Paint(image, canvas =>
        {
            foreach (var track in tracks)
            {
                if (track.TrackPoints.Count >= 2)
                {
                    for (var i = 1; i < track.TrackPoints.Count; i++)
                    {
                        var previous = track.TrackPoints[i - 1];
                        var current = track.TrackPoints[i];
                        var dx = Math.Abs(previous.X - current.X);
                        var dy = Math.Abs(previous.Y - current.Y);
                        if (Math.Max(dx, dy) > 8)
                            continue;

                        var p0 = RenderingGeometry.ToPixelCenter(previous, pixelSize, options.Scale);
                        var p1 = RenderingGeometry.ToPixelCenter(current, pixelSize, options.Scale);
                        RenderingGeometry.DrawLine(canvas, darkOutline, outlineWidth, p0, p1);
                        RenderingGeometry.DrawLine(canvas, options.PlumeTrackColor, trackWidth, p0, p1);
                    }
                }

                var head = RenderingGeometry.ToPixelCenter(track.ActiveCenter, pixelSize, options.Scale);
                var outer = headRadius + Math.Max(1.0f, scale);
                RenderingGeometry.FillRectangle(canvas, darkOutline, new RectangleF(head.X - outer, head.Y - outer, outer * 2f, outer * 2f));
                RenderingGeometry.FillRectangle(canvas, options.ActivePlumeHeadColor, new RectangleF(head.X - headRadius, head.Y - headRadius, headRadius * 2f, headRadius * 2f));
            }
        });
    }

    private static void DrawLipMarkers(
        Image<Rgba32> image,
        IReadOnlyList<LargeIgneousProvince> lips,
        double pixelSize,
        TectonicMagmatismLithosphereRenderOptions options)
    {
        var scale = Math.Max(0.25f, options.Scale);
        var darkOutline = RenderingColor.FromRgba(16, 20, 28, 220);

        RenderingGeometry.Paint(image, canvas =>
        {
            foreach (var lip in lips)
            {
                if (lip.Kind is not (LargeIgneousProvinceKind.KimberliteField or LargeIgneousProvinceKind.AlkalineCarbonatiteComplex))
                    continue;

                var center = RenderingGeometry.ToPixelCenter(lip.Center, pixelSize, options.Scale);
                var radius = Math.Max(2.6f, 3.0f * scale);
                var outer = radius + Math.Max(1.1f, 1.2f * scale);
                var fill = lip.Kind == LargeIgneousProvinceKind.KimberliteField
                    ? options.KimberliteMagmatismColor
                    : options.AlkalineCarbonatiteMagmatismColor;

                var outerDiamond = new Polygon(new LinearLineSegment(
                    new PointF(center.X, center.Y - outer),
                    new PointF(center.X + outer, center.Y),
                    new PointF(center.X, center.Y + outer),
                    new PointF(center.X - outer, center.Y)));
                var innerDiamond = new Polygon(new LinearLineSegment(
                    new PointF(center.X, center.Y - radius),
                    new PointF(center.X + radius, center.Y),
                    new PointF(center.X, center.Y + radius),
                    new PointF(center.X - radius, center.Y)));

                canvas.Fill(Brushes.Solid(darkOutline.ToImageSharpColor()), outerDiamond);
                canvas.Fill(Brushes.Solid(fill.ToImageSharpColor()), innerDiamond);
            }
        });
    }
}
