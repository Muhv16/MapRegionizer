using MapRegionizer.Core.Domain;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Drawing.Processing;
using SixLabors.ImageSharp.PixelFormats;

namespace MapRegionizer.Rendering;

internal static class MaritimeZoneRenderer
{
    private static readonly (int Dr, int Dg, int Db)[] PaletteShifts =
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

        foreach (var zone in map.MaritimeZones.Zones)
        {
            var fillColor = ResolveZoneColor(zone, options);
            foreach (var polygon in zone.EnumeratePolygons())
                RenderingGeometry.FillPolygon(image, polygon, fillColor, options.Scale);
        }

        if (options.DrawZoneBorders && options.ZoneBorderWidth > 0)
        {
            var borderColor = options.ZoneBorderColor.ToImageSharpColor();
            foreach (var zone in map.MaritimeZones.Zones)
            {
                foreach (var polygon in zone.EnumeratePolygons())
                    DrawRingOutline(image, polygon.ExteriorRing.Coordinates, borderColor, options.ZoneBorderWidth, options.Scale);
            }
        }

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

        var shift = PaletteShifts[Math.Abs(zone.Id.Value - 1) % PaletteShifts.Length];
        return new RgbaColor(
            (byte)Math.Clamp(baseColor.R + shift.Dr, 0, 255),
            (byte)Math.Clamp(baseColor.G + shift.Dg, 0, 255),
            (byte)Math.Clamp(baseColor.B + shift.Db, 0, 255),
            baseColor.A);
    }
}
