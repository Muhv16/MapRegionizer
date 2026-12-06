using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace MapRegionizer.Rendering;

/// <summary>
/// Backend-independent rendered map image backed by a tightly packed RGBA32 pixel buffer.
/// </summary>
public sealed class RenderedImage
{
    private readonly byte[] _rgba32Pixels;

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

    public int Width { get; }

    public int Height { get; }

    public int Stride => checked(Width * 4);

    public ReadOnlyMemory<byte> Rgba32Pixels => _rgba32Pixels;

    public ReadOnlySpan<byte> GetPixelBytes() => _rgba32Pixels;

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

    public void SaveAsPng(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        using var image = Image.LoadPixelData<Rgba32>(_rgba32Pixels, Width, Height);
        image.SaveAsPng(filePath);
    }

    public void SaveAsPng(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var image = Image.LoadPixelData<Rgba32>(_rgba32Pixels, Width, Height);
        image.SaveAsPng(stream);
    }

    public byte[] ToPngBytes()
    {
        using var stream = new MemoryStream();
        SaveAsPng(stream);
        return stream.ToArray();
    }

    public void SaveAsAvif(string filePath, AvifEncodeOptions? options = null)
    {
        ImageOutputWriter.SaveAsAvif(_rgba32Pixels, Width, Height, filePath, options);
    }

    public void SaveAsAvif(Stream stream, AvifEncodeOptions? options = null)
    {
        ImageOutputWriter.SaveAsAvif(_rgba32Pixels, Width, Height, stream, options);
    }

    public byte[] ToAvifBytes(AvifEncodeOptions? options = null)
    {
        using var stream = new MemoryStream();
        SaveAsAvif(stream, options);
        return stream.ToArray();
    }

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
