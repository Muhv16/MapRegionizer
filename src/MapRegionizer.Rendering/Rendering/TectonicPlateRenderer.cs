using System.Globalization;
using MapRegionizer.Core.Domain;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Drawing;
using SixLabors.ImageSharp.Drawing.Processing;

namespace MapRegionizer.Rendering;

internal static class TectonicPlateRenderer
{
    internal static void RenderTectonicPlatesToFile(GeneratedMap map, string filePath, TectonicPlateRenderOptions? options = null, AvifEncodeOptions? avifOptions = null)
    {
        using var image = RenderTectonicPlates(map, options);
        ImageOutputWriter.SaveToFile(image, filePath, avifOptions);
    }

    internal static Image<Rgba32> RenderTectonicPlates(GeneratedMap map, TectonicPlateRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        if (map.TectonicPlates is null)
            throw new InvalidOperationException("The map does not contain tectonic plate data.");

        options ??= new TectonicPlateRenderOptions();

        var width = Math.Max(1, (int)Math.Ceiling(map.Bounds.Width * options.Scale));
        var height = Math.Max(1, (int)Math.Ceiling(map.Bounds.Height * options.Scale));
        var image = new Image<Rgba32>(width, height);

        foreach (var water in map.WaterBodies)
            RenderingGeometry.FillPolygon(image, water.Shape, options.WaterColor, options.Scale);

        foreach (var landmass in map.Landmasses)
            RenderingGeometry.FillPolygon(image, landmass.Shape, options.LandColor, options.Scale);

        DrawPlateBoundaries(image, map.TectonicPlates, map.Bounds.UnitsPerCell, options);
        if (options.DrawVelocityArrows)
            DrawVelocityArrows(image, map.TectonicPlates, map.Bounds.UnitsPerCell, options);
        DrawPlateIds(image, map.TectonicPlates, map.Bounds.UnitsPerCell, options);

        return image;
    }

    internal static void DrawPlateBoundaries(Image<Rgba32> image, TectonicPlateMap tectonics, double pixelSize, TectonicPlateRenderOptions options)
    {
        var baseColor = options.ColorBoundariesByMode ? options.PassiveBoundaryColor : options.PlateBoundaryColor;
        var baseWidth = options.ColorBoundariesByMode
            ? Math.Max(0.75f, options.PlateBoundaryWidth * 0.75f)
            : options.PlateBoundaryWidth;

        RenderingGeometry.Paint(image, canvas =>
        {
            for (var y = 0; y < tectonics.Height; y++)
            {
                for (var x = 0; x < tectonics.Width; x++)
                {
                    var currentPlate = tectonics.Raster.GetPlate(x, y);
                    var right = new GridPoint(x + 1 == tectonics.Width ? 0 : x + 1, y);

                    if (tectonics.Raster.GetPlate(right) != currentPlate)
                    {
                        if (x == tectonics.Width - 1)
                        {
                            DrawScaledLine(canvas, 0, y * pixelSize, 0, (y + 1) * pixelSize, baseColor, baseWidth, options.Scale);
                            DrawScaledLine(canvas, tectonics.Width * pixelSize, y * pixelSize, tectonics.Width * pixelSize, (y + 1) * pixelSize, baseColor, baseWidth, options.Scale);
                        }
                        else
                        {
                            var xPos = (x + 1) * pixelSize;
                            DrawScaledLine(canvas, xPos, y * pixelSize, xPos, (y + 1) * pixelSize, baseColor, baseWidth, options.Scale);
                        }
                    }

                    if (y == tectonics.Height - 1)
                        continue;

                    var down = new GridPoint(x, y + 1);
                    if (tectonics.Raster.GetPlate(down) == currentPlate)
                        continue;

                    var yPos = (y + 1) * pixelSize;
                    DrawScaledLine(canvas, x * pixelSize, yPos, (x + 1) * pixelSize, yPos, baseColor, baseWidth, options.Scale);
                }
            }

            if (options.ColorBoundariesByMode && tectonics.BoundaryMap is { } boundaryMap)
            {
                var modeWidth = Math.Max(1.5f, options.PlateBoundaryWidth * 1.6f);
                foreach (var segment in boundaryMap.Segments)
                {
                    if (segment.Points.Count < 2)
                        continue;

                    var color = GetBoundaryModeColor(segment.BoundaryMode, options);
                    for (var i = 1; i < segment.Points.Count; i++)
                    {
                        var previous = segment.Points[i - 1];
                        var current = segment.Points[i];
                        if (!CanConnectBoundaryPoints(previous, current))
                            continue;

                        RenderingGeometry.DrawLine(
                            canvas,
                            color,
                            modeWidth,
                            RenderingGeometry.ToPixelCenter(previous, pixelSize, options.Scale),
                            RenderingGeometry.ToPixelCenter(current, pixelSize, options.Scale));
                    }
                }
            }
        });
    }

    internal static void DrawVelocityArrows(Image<Rgba32> image, TectonicPlateMap tectonics, double pixelSize, TectonicPlateRenderOptions options)
    {
        var scale = Math.Max(0.25f, options.Scale);
        var shaftWidth = Math.Max(1.4f, 1.5f * scale);
        var haloWidth = shaftWidth + Math.Max(1.6f, 1.8f * scale);
        var minVisibleLength = 10f * scale;
        var maxVisibleLength = 26f * scale;
        var headLength = Math.Max(4.5f, 5.2f * scale);
        var digitScale = Math.Max(1, options.PlateIdDigitScale);

        RenderingGeometry.Paint(image, canvas =>
        {
            foreach (var plate in tectonics.Plates)
            {
                if (plate.PointCount == 0)
                    continue;

                var speed = Math.Sqrt(plate.Motion.X * plate.Motion.X + plate.Motion.Y * plate.Motion.Y);
                if (speed < 0.02)
                    continue;

                var dirX = (float)(plate.Motion.X / speed);
                var dirY = (float)(plate.Motion.Y / speed);

                var labelLength = plate.Id.Value.ToString(CultureInfo.InvariantCulture).Length;
                var badgeHalfW = ((labelLength * 3 + Math.Max(0, labelLength - 1) + 2) * digitScale) * 0.5f;
                var badgeHalfH = (7 * digitScale) * 0.5f;
                var clearanceX = MathF.Abs(dirX) > 1e-4f ? badgeHalfW / MathF.Abs(dirX) : float.PositiveInfinity;
                var clearanceY = MathF.Abs(dirY) > 1e-4f ? badgeHalfH / MathF.Abs(dirY) : float.PositiveInfinity;
                var badgeClearance = MathF.Min(clearanceX, clearanceY);

                var visibleLength = Math.Clamp((float)(speed * options.VelocityArrowScale * scale), minVisibleLength, maxVisibleLength);
                var center = RenderingGeometry.ToPixelCenter(plate.Centroid, pixelSize, options.Scale);
                var start = new PointF(center.X + dirX * (badgeClearance * 0.55f), center.Y + dirY * (badgeClearance * 0.55f));
                var tip = new PointF(center.X + dirX * (badgeClearance + visibleLength), center.Y + dirY * (badgeClearance + visibleLength));

                var backX = -dirX;
                var backY = -dirY;
                var perpX = -dirY;
                var perpY = dirX;
                var wingA = new PointF(
                    tip.X + (backX * headLength) + (perpX * headLength * 0.55f),
                    tip.Y + (backY * headLength) + (perpY * headLength * 0.55f));
                var wingB = new PointF(
                    tip.X + (backX * headLength) - (perpX * headLength * 0.55f),
                    tip.Y + (backY * headLength) - (perpY * headLength * 0.55f));

                RenderingGeometry.DrawLine(canvas, options.VelocityArrowHaloColor, haloWidth, start, tip);
                RenderingGeometry.DrawLine(canvas, options.VelocityArrowHaloColor, haloWidth, wingA, tip, wingB);

                RenderingGeometry.DrawLine(canvas, options.VelocityArrowColor, shaftWidth, start, tip);
                RenderingGeometry.DrawLine(canvas, options.VelocityArrowColor, shaftWidth, wingA, tip, wingB);
            }
        });
    }

    private static void DrawScaledLine(DrawingCanvas canvas, double x1, double y1, double x2, double y2, RgbaColor color, float width, float scale)
    {
        RenderingGeometry.DrawLine(
            canvas,
            color,
            width,
            new PointF((float)(x1 * scale), (float)(y1 * scale)),
            new PointF((float)(x2 * scale), (float)(y2 * scale)));
    }

    private static bool CanConnectBoundaryPoints(GridPoint previous, GridPoint current)
    {
        var dx = Math.Abs(previous.X - current.X);
        var dy = Math.Abs(previous.Y - current.Y);
        return Math.Max(dx, dy) <= 4;
    }

    private static RgbaColor GetBoundaryModeColor(BoundaryMode mode, TectonicPlateRenderOptions options) => mode switch
    {
        BoundaryMode.OceanContinentSubduction or
        BoundaryMode.OceanOceanSubduction or
        BoundaryMode.ObliqueSubduction => options.SubductionBoundaryColor,
        BoundaryMode.ContinentContinentCollision or
        BoundaryMode.Transpression or
        BoundaryMode.AccretionaryBoundary => options.CollisionBoundaryColor,
        BoundaryMode.MidOceanRidge => options.MidOceanRidgeBoundaryColor,
        BoundaryMode.ContinentalRift or
        BoundaryMode.Transtension => options.ContinentalRiftBoundaryColor,
        BoundaryMode.PureTransform or
        BoundaryMode.DiffuseIntraplateBoundary => options.TransformBoundaryColor,
        BoundaryMode.BackArcSpreading => options.BackArcBoundaryColor,
        _ => options.PassiveBoundaryColor
    };

    internal static void DrawPlateIds(Image<Rgba32> image, TectonicPlateMap tectonics, double pixelSize, TectonicPlateRenderOptions options)
    {
        foreach (var plate in tectonics.Plates)
        {
            if (plate.PointCount == 0)
                continue;

            var centerX = (plate.Centroid.X + 0.5) * pixelSize * options.Scale;
            var centerY = (plate.Centroid.Y + 0.5) * pixelSize * options.Scale;
            DrawDigits(image, plate.Id.Value.ToString(CultureInfo.InvariantCulture), (int)Math.Round(centerX), (int)Math.Round(centerY), options);
        }
    }

    internal static void DrawDigits(Image<Rgba32> image, string text, int centerX, int centerY, TectonicPlateRenderOptions options)
    {
        var scale = Math.Max(1, options.PlateIdDigitScale);
        var digitWidth = 3 * scale;
        var digitHeight = 5 * scale;
        var spacing = scale;
        var totalWidth = text.Length * digitWidth + Math.Max(0, text.Length - 1) * spacing;
        var startX = centerX - totalWidth / 2;
        var startY = centerY - digitHeight / 2;

        RenderingGeometry.Paint(image, canvas =>
        {
            RenderingGeometry.FillRectangle(
                canvas,
                options.PlateIdBackgroundColor,
                new RectangleF(startX - scale, startY - scale, totalWidth + scale * 2, digitHeight + scale * 2));

            for (var index = 0; index < text.Length; index++)
                DrawDigit(canvas, text[index], startX + index * (digitWidth + spacing), startY, scale, options.PlateIdColor);
        });
    }

    internal static void DrawDigit(DrawingCanvas canvas, char digit, int x, int y, int scale, RgbaColor color)
    {
        var pattern = digit switch
        {
            '0' => new[] { "111", "101", "101", "101", "111" },
            '1' => new[] { "010", "110", "010", "010", "111" },
            '2' => new[] { "111", "001", "111", "100", "111" },
            '3' => new[] { "111", "001", "111", "001", "111" },
            '4' => new[] { "101", "101", "111", "001", "001" },
            '5' => new[] { "111", "100", "111", "001", "111" },
            '6' => new[] { "111", "100", "111", "101", "111" },
            '7' => new[] { "111", "001", "010", "010", "010" },
            '8' => new[] { "111", "101", "111", "101", "111" },
            '9' => new[] { "111", "101", "111", "001", "111" },
            _ => new[] { "000", "000", "000", "000", "000" }
        };

        for (var row = 0; row < pattern.Length; row++)
        {
            for (var column = 0; column < pattern[row].Length; column++)
            {
                if (pattern[row][column] != '1')
                    continue;

                RenderingGeometry.FillRectangle(canvas, color, new RectangleF(x + column * scale, y + row * scale, scale, scale));
            }
        }
    }
}
