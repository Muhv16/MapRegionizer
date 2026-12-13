using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace MapRegionizer.Rendering;

/// <summary>
/// Backend-independent rendered map image backed by a tightly packed RGBA32 pixel buffer.
/// </summary>
public sealed class RenderedImage
{
    private readonly byte[] _rgba32Pixels;

    /// <summary>
    /// Initializes a new <see cref="RenderedImage"/> from a tightly packed RGBA32 byte buffer.
    /// </summary>
    /// <param name="width">Image width in pixels (must be &gt; 0).</param>
    /// <param name="height">Image height in pixels (must be &gt; 0).</param>
    /// <param name="rgba32Pixels">Row-major RGBA32 pixel buffer whose length equals <c>width * height * 4</c>.</param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="width"/> or <paramref name="height"/> is &lt;= 0.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="rgba32Pixels"/> does not match <c>width * height * 4</c>.</exception>
    public RenderedImage(int width, int height, byte[] rgba32Pixels)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentNullException.ThrowIfNull(rgba32Pixels);

        var expectedLength = checked(width * height * 4);
        if (rgba32Pixels.Length != expectedLength)
        {
            throw new ArgumentException(
                $"Expected {expectedLength} bytes for a {width}x{height} RGBA32 image, got {rgba32Pixels.Length}.",
                nameof(rgba32Pixels));
        }

        Width = width;
        Height = height;
        _rgba32Pixels = rgba32Pixels;
    }

    /// <summary>Gets the image width in pixels.</summary>
    public int Width { get; }

    /// <summary>Gets the image height in pixels.</summary>
    public int Height { get; }

    /// <summary>Gets the row stride in bytes (<c>Width * 4</c>).</summary>
    public int Stride => checked(Width * 4);

    /// <summary>Gets read-only memory over the packed RGBA32 pixel buffer.</summary>
    public ReadOnlyMemory<byte> Rgba32Pixels => _rgba32Pixels;

    /// <summary>Returns a read-only span over the packed RGBA32 pixel buffer.</summary>
    public ReadOnlySpan<byte> GetPixelBytes() => _rgba32Pixels;

    /// <summary>
    /// Reads the pixel color at <c>(x, y)</c> where <c>(0, 0)</c> is the top-left corner.
    /// </summary>
    /// <param name="x">Zero-based column index in <c>[0, Width)</c>.</param>
    /// <param name="y">Zero-based row index in <c>[0, Height)</c>.</param>
    /// <returns>The <see cref="RgbaColor"/> at the requested coordinates.</returns>
    public RgbaColor GetPixel(int x, int y)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(x);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(x, Width);
        ArgumentOutOfRangeException.ThrowIfNegative(y);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(y, Height);

        var offset = (y * Width + x) * 4;
        return new RgbaColor(
            _rgba32Pixels[offset],
            _rgba32Pixels[offset + 1],
            _rgba32Pixels[offset + 2],
            _rgba32Pixels[offset + 3]);
    }

    /// <summary>Encodes and writes the image as a PNG file.</summary>
    /// <param name="filePath">Destination PNG file path.</param>
    public void SaveAsPng(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        using var image = Image.LoadPixelData<Rgba32>(_rgba32Pixels, Width, Height);
        image.SaveAsPng(filePath);
    }

    /// <summary>Encodes and writes the image as PNG bytes to <paramref name="stream"/>.</summary>
    /// <param name="stream">Writable destination stream.</param>
    public void SaveAsPng(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var image = Image.LoadPixelData<Rgba32>(_rgba32Pixels, Width, Height);
        image.SaveAsPng(stream);
    }

    /// <summary>Encodes the image to an in-memory PNG byte array.</summary>
    /// <returns>The PNG-encoded bytes.</returns>
    public byte[] ToPngBytes()
    {
        using var stream = new MemoryStream();
        SaveAsPng(stream);
        return stream.ToArray();
    }

    /// <summary>Encodes and writes the image as an AVIF file.</summary>
    /// <param name="filePath">Destination AVIF file path.</param>
    /// <param name="options">Optional AVIF encoder settings.</param>
    public void SaveAsAvif(string filePath, AvifEncodeOptions? options = null)
    {
        ImageOutputWriter.SaveAsAvif(_rgba32Pixels, Width, Height, filePath, options);
    }

    /// <summary>Encodes and writes the image as AVIF bytes to <paramref name="stream"/>.</summary>
    /// <param name="stream">Writable destination stream.</param>
    /// <param name="options">Optional AVIF encoder settings.</param>
    public void SaveAsAvif(Stream stream, AvifEncodeOptions? options = null)
    {
        ImageOutputWriter.SaveAsAvif(_rgba32Pixels, Width, Height, stream, options);
    }

    /// <summary>Encodes the image to an in-memory AVIF byte array.</summary>
    /// <param name="options">Optional AVIF encoder settings.</param>
    /// <returns>The AVIF-encoded bytes.</returns>
    public byte[] ToAvifBytes(AvifEncodeOptions? options = null)
    {
        using var stream = new MemoryStream();
        SaveAsAvif(stream, options);
        return stream.ToArray();
    }

    /// <summary>
    /// Saves the image to <paramref name="filePath"/> using an explicit <paramref name="format"/> or inferring it from
    /// the file extension (<c>.png</c> or <c>.avif</c>).
    /// </summary>
    /// <param name="filePath">Destination file path.</param>
    /// <param name="format">Optional explicit output format; inferred from extension when <see langword="null"/>.</param>
    /// <param name="avifOptions">Optional AVIF encoder settings used when saving as AVIF.</param>
    public void Save(string filePath, RenderedImageFormat? format = null, AvifEncodeOptions? avifOptions = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var targetFormat = format ?? ImageOutputWriter.InferFormatFromPath(filePath);
        switch (targetFormat)
        {
            case RenderedImageFormat.Png:
                SaveAsPng(filePath);
                break;
            case RenderedImageFormat.Avif:
                SaveAsAvif(filePath, avifOptions);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(format), targetFormat, "Unsupported rendered image format.");
        }
    }

    internal static RenderedImage FromImageSharp(Image<Rgba32> image)
    {
        ArgumentNullException.ThrowIfNull(image);

        var pixels = new byte[checked(image.Width * image.Height * 4)];
        image.CopyPixelDataTo(pixels);
        return new RenderedImage(image.Width, image.Height, pixels);
    }
}
