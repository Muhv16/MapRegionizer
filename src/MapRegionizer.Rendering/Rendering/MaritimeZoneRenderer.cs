using MapRegionizer.Core.Domain;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Drawing.Processing;
using SixLabors.ImageSharp.PixelFormats;

namespace MapRegionizer.Rendering;

internal static class MaritimeZoneRenderer
{
    private static readonly (int Dr, int Dg, int Db)[] OceanShifts =
    [
        (0, 0, 0),
        (-10, 14, 18),
        (12, -6, 16),
        (-8, -10, 22),
        (14, 12, -8),
        (-12, 16, 4)
    ];

    private static readonly (int Dr, int Dg, int Db)[] SubZoneShifts =
    [
        (0, 0, 0),
        (-14, 10, 18),
        (16, -8, 14),
        (-10, -14, 22),
        (20, 14, -10),
        (-18, 16, -6),
        (12, -16, -12),
        (-8, 20, 12)
    ];

    internal static void RenderMaritimeZonesToFile(
        GeneratedMap map,
        string filePath,
        MaritimeZoneRenderOptions? options = null,
        AvifEncodeOptions? avifOptions = null)
    {
        using var image = RenderMaritimeZones(map, options);
        ImageOutputWriter.SaveToFile(image, filePath, avifOptions);
    }

    internal static Image<Rgba32> RenderMaritimeZones(
        GeneratedMap map,
        MaritimeZoneRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        if (map.MaritimeZones is null)
            throw new InvalidOperationException("The map does not contain maritime zone data.");

        options ??= new MaritimeZoneRenderOptions();
        var width = Math.Max(1, (int)Math.Ceiling(map.Bounds.Width * options.Scale));
        var height = Math.Max(1, (int)Math.Ceiling(map.Bounds.Height * options.Scale));
        var bg = options.InlandWaterColor;
        var image = new Image<Rgba32>(width, height, new Rgba32(bg.R, bg.G, bg.B, bg.A));

        // Layer 1: Macro Ocean basins (100% oceanic partition).
        foreach (var ocean in map.MaritimeZones.Oceans)
        {
            var fillColor = ResolveZoneColor(ocean, options);
            foreach (var polygon in ocean.EnumeratePolygons())
                RenderingGeometry.FillPolygon(image, polygon, fillColor, options.Scale);
        }

        if (options.DrawOceanBorders && options.OceanBorderWidth > 0)
        {
            var oceanBorderColor = options.OceanBorderColor.ToImageSharpColor();
            foreach (var ocean in map.MaritimeZones.Oceans)
            {
                foreach (var polygon in ocean.EnumeratePolygons())
                    DrawRingOutline(image, polygon.ExteriorRing.Coordinates, oceanBorderColor, options.OceanBorderWidth, options.Scale);
            }
        }

        // Layer 2: Nested Seas, Gulfs, and Straits overlaid on top of their parent oceans.
        foreach (var subZone in map.MaritimeZones.SubZones)
        {
            var fillColor = ResolveZoneColor(subZone, options);
            foreach (var polygon in subZone.EnumeratePolygons())
                RenderingGeometry.FillPolygon(image, polygon, fillColor, options.Scale);
        }

        if (options.DrawZoneBorders && options.ZoneBorderWidth > 0)
        {
            var borderColor = options.ZoneBorderColor.ToImageSharpColor();
            foreach (var subZone in map.MaritimeZones.SubZones)
            {
                foreach (var polygon in subZone.EnumeratePolygons())
                    DrawRingOutline(image, polygon.ExteriorRing.Coordinates, borderColor, options.ZoneBorderWidth, options.Scale);
            }
        }

        // Landmasses and crisp coastline outlines on top.
        var coastColor = options.CoastlineColor.ToImageSharpColor();
        var coastWidth = Math.Max(0.75f, options.Scale * 0.6f);
        foreach (var landmass in map.Landmasses)
        {
            RenderingGeometry.FillPolygon(image, landmass.Shape, options.LandColor, options.Scale);
            DrawRingOutline(image, landmass.Shape.ExteriorRing.Coordinates, coastColor, coastWidth, options.Scale);
            foreach (var hole in landmass.Shape.InteriorRings)
                DrawRingOutline(image, hole.Coordinates, coastColor, coastWidth, options.Scale);
        }

        return image;
    }

    private static void DrawRingOutline(
        Image<Rgba32> image,
        NetTopologySuite.Geometries.Coordinate[] coordinates,
        Color color,
        float width,
        float scale)
    {
        if (coordinates.Length < 2)
            return;

        var points = new PointF[coordinates.Length];
        for (var i = 0; i < coordinates.Length; i++)
            points[i] = new PointF((float)(coordinates[i].X * scale), (float)(coordinates[i].Y * scale));

        RenderingGeometry.Paint(
            image,
            canvas => canvas.DrawLine(Pens.Solid(color, width), points),
            antialias: true);
    }

    private static RgbaColor ResolveZoneColor(MaritimeZone zone, MaritimeZoneRenderOptions options)
    {
        var baseColor = zone.Kind switch
        {
            MaritimeZoneKind.Ocean => options.OceanColor,
            MaritimeZoneKind.Sea => options.SeaColor,
            MaritimeZoneKind.Gulf => options.GulfColor,
            MaritimeZoneKind.Strait => options.StraitColor,
            _ => options.SeaColor
        };

        var shifts = zone.Kind == MaritimeZoneKind.Ocean ? OceanShifts : SubZoneShifts;
        var shift = shifts[Math.Abs(zone.Id.Value - 1) % shifts.Length];
        return new RgbaColor(
            (byte)Math.Clamp(baseColor.R + shift.Dr, 0, 255),
            (byte)Math.Clamp(baseColor.G + shift.Dg, 0, 255),
            (byte)Math.Clamp(baseColor.B + shift.Db, 0, 255),
            baseColor.A);
    }
}
