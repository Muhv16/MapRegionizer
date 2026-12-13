using MapRegionizer.Core.Domain;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace MapRegionizer.Rendering;

/// <summary>
/// Decodes raster images and raw RGBA32 buffers into <see cref="MapMask"/> instances.
/// Pixels with <c>R &gt;= 250</c>, <c>G &gt;= 250</c>, <c>B &gt;= 250</c>, and <c>A &gt; 0</c> (near-white opaque
/// pixels) are treated as land; all other pixels are treated as water.
/// </summary>
public static class ImageMaskReader
{
    /// <summary>
    /// Reads an image file into a <see cref="MapMask"/> with origin <c>(0, 0)</c>.
    /// </summary>
    /// <param name="filePath">Path to the mask image file.</param>
    /// <returns>The decoded land/water mask.</returns>
    public static MapMask Read(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        using var image = Image.Load<Rgba32>(filePath);
        return ReadImageSharp(image);
    }

    /// <summary>
    /// Reads an image mask and assigns it a world-grid origin while preserving
    /// the image's local cell coordinates. A <see cref="MapMask"/> stores
    /// points relative to its window; this adapter is the single boundary where
    /// a file-local image becomes a world-aligned request window.
    /// </summary>
    public static MapMask ReadAt(string filePath, int originX, int originY)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        using var image = Image.Load<Rgba32>(filePath);
        return ReadImageSharpAt(image, originX, originY);
    }

    /// <summary>
    /// Reads an encoded image stream into a <see cref="MapMask"/> with origin <c>(0, 0)</c>.
    /// </summary>
    /// <param name="stream">Readable stream containing an encoded image (for example, PNG).</param>
    /// <returns>The decoded land/water mask.</returns>
    public static MapMask Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var image = Image.Load<Rgba32>(stream);
        return ReadImageSharp(image);
    }

    /// <summary>Reads an encoded image stream into a world-aligned window.</summary>
    public static MapMask ReadAt(Stream stream, int originX, int originY)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var image = Image.Load<Rgba32>(stream);
        return ReadImageSharpAt(image, originX, originY);
    }

    /// <summary>
    /// Reads a tightly packed RGBA32 pixel buffer (<c>width * height * 4</c> bytes) into a <see cref="MapMask"/>
    /// with origin <c>(0, 0)</c>.
    /// </summary>
    /// <param name="width">Image width in pixels (must be &gt; 0).</param>
    /// <param name="height">Image height in pixels (must be &gt; 0).</param>
    /// <param name="rgba32Pixels">Tightly packed RGBA32 pixel bytes in row-major order.</param>
    /// <returns>The decoded land/water mask.</returns>
    public static MapMask ReadRgba32(int width, int height, ReadOnlySpan<byte> rgba32Pixels)
    {
        ValidateRgba32Buffer(width, height, rgba32Pixels);
        return new MapMask(width, height, ReadLandPoints(width, height, rgba32Pixels));
    }

    /// <summary>Reads a raw RGBA32 pixel buffer into a world-aligned window.</summary>
    public static MapMask ReadRgba32At(int width, int height, ReadOnlySpan<byte> rgba32Pixels, int originX, int originY)
    {
        ValidateRgba32Buffer(width, height, rgba32Pixels);
        return new MapMask(
            new GridWindow(originX, originY, width, height),
            ReadLandPoints(width, height, rgba32Pixels));
    }

    internal static MapMask ReadImageSharp(Image<Rgba32> image)
    {
        ArgumentNullException.ThrowIfNull(image);
        return new MapMask(image.Width, image.Height, ReadLandPoints(image));
    }

    internal static MapMask ReadImageSharpAt(Image<Rgba32> image, int originX, int originY)
    {
        ArgumentNullException.ThrowIfNull(image);
        return new MapMask(
            new GridWindow(originX, originY, image.Width, image.Height),
            ReadLandPoints(image));
    }

    private static void ValidateRgba32Buffer(int width, int height, ReadOnlySpan<byte> rgba32Pixels)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var expectedLength = checked(width * height * 4);
        if (rgba32Pixels.Length != expectedLength)
        {
            throw new ArgumentException(
                $"Expected {expectedLength} bytes for a {width}x{height} RGBA32 image, got {rgba32Pixels.Length}.",
                nameof(rgba32Pixels));
        }
    }

    private static HashSet<GridPoint> ReadLandPoints(int width, int height, ReadOnlySpan<byte> rgba32Pixels)
    {
        var landPoints = new HashSet<GridPoint>();
        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width * 4;
            for (var x = 0; x < width; x++)
            {
                var offset = rowOffset + x * 4;
                if (IsLandPixel(rgba32Pixels[offset], rgba32Pixels[offset + 1], rgba32Pixels[offset + 2], rgba32Pixels[offset + 3]))
                    landPoints.Add(new GridPoint(x, y));
            }
        }

        return landPoints;
    }

    private static HashSet<GridPoint> ReadLandPoints(Image<Rgba32> image)
    {
        var landPoints = new HashSet<GridPoint>();
        image.ProcessPixelRows(accessor =>
        {
            for (var y = 0; y < accessor.Height; y++)
            {
                var row = accessor.GetRowSpan(y);
                for (var x = 0; x < row.Length; x++)
                {
                    var pixel = row[x];
                    if (IsLandPixel(pixel.R, pixel.G, pixel.B, pixel.A))
                        landPoints.Add(new GridPoint(x, y));
                }
            }
        });

        return landPoints;
    }

    private static bool IsLandPixel(byte r, byte g, byte b, byte a) =>
        r >= 250 && g >= 250 && b >= 250 && a > 0;
}
