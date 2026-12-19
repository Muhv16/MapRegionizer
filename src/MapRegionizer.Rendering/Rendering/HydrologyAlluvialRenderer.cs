using MapRegionizer.Core.Domain;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace MapRegionizer.Rendering;

internal static class HydrologyAlluvialRenderer
{
    internal static void RenderHydrologyAlluvialToFile(
        GeneratedMap map,
        string filePath,
        HydrologyAlluvialRenderOptions? options = null,
        AvifEncodeOptions? avifOptions = null)
    {
        using var image = RenderHydrologyAlluvial(map, options);
        ImageOutputWriter.SaveToFile(image, filePath, avifOptions);
    }

    internal static Image<Rgba32> RenderHydrologyAlluvial(
        GeneratedMap map,
        HydrologyAlluvialRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        var hydrology = map.Hydrology ?? throw new InvalidOperationException("The map does not contain hydrology data.");

        options ??= new HydrologyAlluvialRenderOptions();
        var elevation = map.Elevation;
        var waterTopology = map.WaterBodyTopology;

        var width = Math.Max(1, (int)Math.Ceiling(map.Bounds.Width * options.Scale));
        var height = Math.Max(1, (int)Math.Ceiling(map.Bounds.Height * options.Scale));
        var image = new Image<Rgba32>(width, height);
        var pixelSize = Math.Max(double.Epsilon, map.Bounds.UnitsPerCell * options.Scale);
        var elevationOptions = new ElevationRenderOptions { DrawHillshade = options.DrawHillshade };
        var hillshadeMetrics = options.DrawHillshade && elevation is not null
            ? ElevationMapRenderer.HillshadeGridMetrics.Create(elevation.Width, elevation.Height, map.SpatialReference)
            : null;

        var oceanColor = options.OceanColor.ToRgba32();
        var inlandWaterColor = options.InlandWaterColor.ToRgba32();
        var landLowColor = options.LandLowColor.ToRgba32();
        var landHighColor = options.LandHighColor.ToRgba32();
        var alluvialColor = options.AlluvialDepositionColor.ToRgba32();
        var preciousColor = options.PreciousOrogenicPlacerColor.ToRgba32();
        var graniticColor = options.GraniticPlacerColor.ToRgba32();
        var durableColor = options.DurableHeavyMineralPlacerColor.ToRgba32();

        var minAlluvial = Math.Clamp(options.MinVisibleAlluvialDeposition, 0.0, 0.99);
        var minPlacer = Math.Clamp(options.MinVisiblePlacerIntensity, 0.0, 0.99);
        var hasRasters = hydrology.HasAlluvialTransportRasters;

        image.ProcessPixelRows(accessor =>
        {
            for (var y = 0; y < accessor.Height; y++)
            {
                var row = accessor.GetRowSpan(y);
                var sy = Math.Clamp((int)(y / pixelSize), 0, hydrology.Height - 1);
                for (var x = 0; x < row.Length; x++)
                {
                    var sx = Math.Clamp((int)(x / pixelSize), 0, hydrology.Width - 1);
                    if (IsWaterCell(elevation, waterTopology, sx, sy, out var isInlandWater, out var elevMeters))
                    {
                        if (isInlandWater)
                        {
                            row[x] = inlandWaterColor;
                        }
                        else
                        {
                            var shelf = Math.Clamp(1.0 - Math.Abs(Math.Min(0.0, elevMeters)) / 1800.0, 0.0, 1.0);
                            row[x] = ColorBlending.Blend(oceanColor, inlandWaterColor, shelf * 0.34);
                        }

                        continue;
                    }

                    var elevNorm = Math.Clamp(Math.Max(0.0, elevMeters) / 4200.0, 0.0, 1.0);
                    var color = ColorBlending.Blend(landLowColor, landHighColor, elevNorm);
                    var shade = hillshadeMetrics is not null && elevation is not null
                        ? ElevationMapRenderer.ComputeHillshade(elevation, Math.Min(sx, elevation.Width - 1), Math.Min(sy, elevation.Height - 1), elevationOptions, hillshadeMetrics)
                        : 1.0;
                    color = ColorBlending.ApplyShade(color, shade, 0.38);

                    if (hasRasters)
                    {
                        var alluvial = Math.Clamp(hydrology.GetAlluvialDeposition(sx, sy), 0.0, 1.0);
                        if (alluvial > minAlluvial)
                        {
                            var alluvialT = (alluvial - minAlluvial) / (1.0 - minAlluvial);
                            var alluvialStrength = Math.Clamp(0.18 + Math.Pow(alluvialT, 0.78) * 0.56, 0.0, 0.74);
                            color = ColorBlending.Blend(color, alluvialColor, alluvialStrength);
                        }

                        var precious = Math.Clamp(hydrology.GetPreciousOrogenicPlacer(sx, sy), 0.0, 1.0);
                        var granitic = Math.Clamp(hydrology.GetGraniticPlacer(sx, sy), 0.0, 1.0);
                        var durable = Math.Clamp(hydrology.GetDurableHeavyMineralPlacer(sx, sy), 0.0, 1.0);
                        var maxPlacer = Math.Max(precious, Math.Max(granitic, durable));

                        if (maxPlacer > minPlacer)
                        {
                            var wP = precious > minPlacer ? Math.Pow(precious, 1.25) : 0.0;
                            var wG = granitic > minPlacer ? Math.Pow(granitic, 1.25) : 0.0;
                            var wD = durable > minPlacer ? Math.Pow(durable, 1.25) : 0.0;
                            var wSum = wP + wG + wD;
                            if (wSum > 1e-9)
                            {
                                var r = (byte)Math.Clamp((int)Math.Round((preciousColor.R * wP + graniticColor.R * wG + durableColor.R * wD) / wSum), 0, 255);
                                var g = (byte)Math.Clamp((int)Math.Round((preciousColor.G * wP + graniticColor.G * wG + durableColor.G * wD) / wSum), 0, 255);
                                var b = (byte)Math.Clamp((int)Math.Round((preciousColor.B * wP + graniticColor.B * wG + durableColor.B * wD) / wSum), 0, 255);
                                var placerT = (maxPlacer - minPlacer) / (1.0 - minPlacer);
                                var placerStrength = Math.Clamp(0.28 + Math.Pow(placerT, 0.70) * 0.68, 0.0, 0.96);
                                color = ColorBlending.Blend(color, new Rgba32(r, g, b, 255), placerStrength);
                            }
                        }
                    }

                    row[x] = ColorBlending.ApplyShade(color, shade, 0.16);
                }
            }
        });

        if (options.DrawCoastlines && map.Landmasses.Count > 0)
        {
            var outlineWidth = Math.Max(0.75f, 0.75f * options.Scale);
            foreach (var landmass in map.Landmasses)
                RenderingGeometry.DrawPolygonBoundary(image, landmass.Shape, options.CoastlineColor, outlineWidth, options.Scale);
        }

        if (options.DrawRivers && hydrology.Rivers.Count > 0)
        {
            RiverOverlayRenderer.DrawRivers(image, hydrology, map.Bounds.UnitsPerCell, new RiverRenderOptions
            {
                Scale = options.Scale,
                Opacity = Math.Clamp(options.RiverOpacity, 0.0, 1.0),
                MinRiverWidth = 0.35,
                MaxRiverWidth = 2.0,
                PlainRiverColor = options.RiverColor,
                MountainRiverColor = options.RiverColor,
                RiftRiverColor = options.RiverColor,
                DeltaRiverColor = options.RiverColor,
                EndorheicRiverColor = options.RiverColor
            });
        }

        return image;
    }

    private static bool IsWaterCell(
        ElevationMap? elevation,
        WaterBodyTopology? waterTopology,
        int x,
        int y,
        out bool isInlandWater,
        out double elevationMeters)
    {
        isInlandWater = false;
        elevationMeters = 0.0;
        if (elevation is null)
        {
            if (waterTopology is null)
                return false;

            var kind = waterTopology.GetKind(Math.Min(x, waterTopology.Width - 1), Math.Min(y, waterTopology.Height - 1));
            isInlandWater = kind is WaterBodyKind.InlandLake or WaterBodyKind.InlandSea;
            return kind.HasValue;
        }

        var sx = Math.Min(x, elevation.Width - 1);
        var sy = Math.Min(y, elevation.Height - 1);
        elevationMeters = elevation.GetBedElevation(sx, sy);
        if (!elevation.HasWaterSurface(sx, sy))
            return false;

        if (waterTopology is not null)
        {
            var kind = waterTopology.GetKind(Math.Min(x, waterTopology.Width - 1), Math.Min(y, waterTopology.Height - 1));
            isInlandWater = kind is WaterBodyKind.InlandLake or WaterBodyKind.InlandSea;
        }
        else if (elevation.GetWaterSurface(sx, sy) > 0.0)
        {
            isInlandWater = true;
        }

        return true;
    }
}
