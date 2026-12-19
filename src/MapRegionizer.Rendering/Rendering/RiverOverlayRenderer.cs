using MapRegionizer.Core.Domain;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Drawing.Processing;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace MapRegionizer.Rendering;

internal static class RiverOverlayRenderer
{
    internal static void RenderElevationRiversToFile(GeneratedMap map, string filePath, RiverRenderOptions? options = null, AvifEncodeOptions? avifOptions = null)
    {
        using var image = RenderElevationRivers(map, options);
        ImageOutputWriter.SaveToFile(image, filePath, avifOptions);
    }

    internal static Image<Rgba32> RenderElevationRivers(GeneratedMap map, RiverRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        if (map.Hydrology is null)
            throw new InvalidOperationException("The map does not contain hydrology data.");

        options ??= new RiverRenderOptions();
        var image = ElevationMapRenderer.RenderElevation(map, new ElevationRenderOptions
        {
            Scale = options.Scale,
            Mode = ElevationRenderMode.FinalElevation,
            DrawHillshade = true
        });

        DrawRivers(image, map.Hydrology, map.Bounds.UnitsPerCell, options);
        return image;
    }

    internal static void DrawRivers(Image<Rgba32> image, HydrologyMap hydrology, double pixelSize, RiverRenderOptions options)
    {
        var widthScale = RiverRendering.BuildRiverWidthScale(hydrology.Rivers, options);
        foreach (var river in hydrology.Rivers.OrderBy(r => r.Discharge))
        {
            if (river.Polyline.Count < 2)
                continue;

            var color = ApplyRiverOpacity(GetRiverColor(river, options), options);
            var width = RiverRendering.GetRiverWidth(river, options, widthScale);
            var taperDryEndorheicTail = !river.ParentRiverId.HasValue &&
                                        river.TargetKind == DrainageTargetKind.EndorheicDryBasin;
            RenderingGeometry.Paint(image, canvas =>
            {
                var runs = RiverRendering.BuildRiverRenderRuns(river.Polyline, hydrology.Width, pixelSize, options.Scale);
                for (var runIndex = 0; runIndex < runs.Count; runIndex++)
                {
                    var run = runs[runIndex];
                    if (taperDryEndorheicTail && runIndex == runs.Count - 1 && run.Length >= 5)
                    {
                        DrawTaperedDryBasinRun(canvas, color, width, run);
                    }
                    else
                    {
                        RenderingGeometry.DrawLine(canvas, color, width, run);
                    }
                }
            }, antialias: true);

            if (options.DrawDebugMarkers && river.MouthKind is RiverMouthKind.Delta or RiverMouthKind.MarshDelta or RiverMouthKind.InlandDelta)
                DrawMouthMarker(image, river, pixelSize, options);
        }

        if (options.DrawDebugMarkers)
        {
            foreach (var outlet in hydrology.LakeOutlets.Where(o => o.HasOutlet && o.OutletCell.HasValue))
                TectonicFeatureRenderer.DrawPointMarker(image, outlet.OutletCell!.Value, pixelSize, Math.Max(1, (int)Math.Round(options.OutletMarkerRadius)), options.OutletColor, options.Scale);
        }
    }

    private static void DrawTaperedDryBasinRun(DrawingCanvas canvas, RgbaColor color, float width, PointF[] run)
    {
        var split0 = Math.Max(1, (int)Math.Floor(run.Length * 0.76));
        var split1 = Math.Max(split0 + 1, (int)Math.Floor(run.Length * 0.88));
        var split2 = Math.Max(split1 + 1, (int)Math.Floor(run.Length * 0.95));
        split1 = Math.Min(split1, run.Length - 1);
        split2 = Math.Min(split2, run.Length - 1);

        if (split0 >= 1)
            RenderingGeometry.DrawLine(canvas, color, width, run[..(split0 + 1)]);
        if (split1 > split0)
            RenderingGeometry.DrawLine(canvas, ScaleAlpha(color, 0.84), Math.Max(0.35f, width * 0.76f), run[split0..(split1 + 1)]);
        if (split2 > split1)
            RenderingGeometry.DrawLine(canvas, ScaleAlpha(color, 0.64), Math.Max(0.30f, width * 0.54f), run[split1..(split2 + 1)]);
        if (run.Length - 1 > split2)
            RenderingGeometry.DrawLine(canvas, ScaleAlpha(color, 0.44), Math.Max(0.25f, width * 0.36f), run[split2..]);
    }

    private static RgbaColor ScaleAlpha(RgbaColor color, double factor) =>
        new(color.R, color.G, color.B, (byte)Math.Clamp((int)Math.Round(color.A * factor), 0, 255));

    internal static void DrawMouthMarker(Image<Rgba32> image, RiverSegment river, double pixelSize, RiverRenderOptions options)
    {
        var radius = Math.Clamp((int)Math.Round(options.MaxRiverWidth + 1.0), 2, 6);
        var color = river.MouthKind switch
        {
            RiverMouthKind.MarshDelta => options.MarshDeltaColor,
            RiverMouthKind.InlandDelta => options.InlandDeltaColor,
            _ => options.DeltaColor
        };
        color = ApplyRiverOpacity(color, options);
        TectonicFeatureRenderer.DrawPointMarker(image, river.Mouth, pixelSize, radius, color, options.Scale);
    }

    internal static RgbaColor GetRiverColor(RiverSegment river, RiverRenderOptions options) => river.Kind switch
    {
        RiverKind.Mountain => options.MountainRiverColor,
        RiverKind.Rift => options.RiftRiverColor,
        RiverKind.Deltaic => options.DeltaRiverColor,
        RiverKind.Endorheic => options.EndorheicRiverColor,
        _ => options.PlainRiverColor
    };

    internal static RgbaColor ApplyRiverOpacity(RgbaColor color, RiverRenderOptions options)
    {
        if (options.Opacity >= 0.999)
            return color;

        var alpha = (byte)Math.Clamp((int)Math.Round(color.A * Math.Clamp(options.Opacity, 0.0, 1.0)), 0, 255);
        return new RgbaColor(color.R, color.G, color.B, alpha);
    }

    internal static void DrawRiverValleyAccents(Image<Rgba32> image, HydrologyMap hydrology, double pixelSize, ClimateRenderOptions options)
    {
        var widthScale = RiverRendering.BuildRiverWidthScale(hydrology.Rivers, new RiverRenderOptions
        {
            WidthLowPercentile = options.RiverWidthLowPercentile,
            WidthHighPercentile = options.RiverWidthHighPercentile,
            WidthGamma = options.RiverWidthGamma,
            MinRiverWidth = options.RiverValleyAccentMinWidth,
            MaxRiverWidth = options.RiverValleyAccentMaxWidth
        });

        foreach (var river in hydrology.Rivers.OrderBy(r => r.Discharge))
        {
            if (river.Polyline.Count < 2)
                continue;

            var normalized = Math.Clamp((river.Discharge - widthScale.Low) / Math.Max(0.0001, widthScale.High - widthScale.Low), 0, 1);
            normalized = Math.Pow(normalized, options.RiverValleyAccentGamma);
            var width = (float)((options.RiverValleyAccentMinWidth + (options.RiverValleyAccentMaxWidth - options.RiverValleyAccentMinWidth) * normalized) * RiverRendering.GetRiverStrokeScale(options.Scale));
            var color = Color.FromPixel(ColorBlending.Blend(options.RiverValleyAccentColor.ToRgba32(), options.RiverValleyMajorAccentColor.ToRgba32(), normalized));
            RenderingGeometry.Paint(image, canvas =>
            {
                foreach (var run in RiverRendering.BuildRiverRenderRuns(river.Polyline, hydrology.Width, pixelSize, options.Scale))
                    RenderingGeometry.DrawLine(canvas, color, width, run);
            }, antialias: true);
        }
    }
}
