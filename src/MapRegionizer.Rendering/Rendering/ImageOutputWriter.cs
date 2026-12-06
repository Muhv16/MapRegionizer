using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using ManagedAvifCompression = Meziantou.Framework.Imaging.Formats.AvifCompression;
using ManagedAvifEncoder = Meziantou.Framework.Imaging.Formats.AvifEncoder;
using ManagedImage = Meziantou.Framework.Imaging.Image;
using ManagedPixelFormat = Meziantou.Framework.Imaging.PixelFormat;

namespace MapRegionizer.Rendering;

internal static class ImageOutputWriter
{
    internal static RenderedImageFormat InferFormatFromPath(string filePath)
    {
        return string.Equals(Path.GetExtension(filePath), ".avif", StringComparison.OrdinalIgnoreCase)
            ? RenderedImageFormat.Avif
            : RenderedImageFormat.Png;
    }

    internal static string GetFileExtension(RenderedImageFormat format) => format switch
    {
        RenderedImageFormat.Png => ".png",
        RenderedImageFormat.Avif => ".avif",
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unsupported rendered image format.")
    };

    internal static void SaveToFile(Image<Rgba32> image, string filePath, AvifEncodeOptions? avifOptions = null)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        if (InferFormatFromPath(filePath) == RenderedImageFormat.Avif)
        {
            var pixels = new byte[checked(image.Width * image.Height * 4)];
            image.CopyPixelDataTo(pixels);
            SaveAsAvif(pixels, image.Width, image.Height, filePath, avifOptions);
            return;
        }

        image.SaveAsPng(filePath);
    }

    internal static void SaveAsAvif(byte[] rgba32Pixels, int width, int height, string filePath, AvifEncodeOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var encoder = CreateAvifEncoder(options);
        using var managedImage = ManagedImage.WrapMemory(ManagedPixelFormat.Rgba32, rgba32Pixels, width, height, checked(width * 4));
        managedImage.Save(filePath, encoder);
    }

    internal static void SaveAsAvif(byte[] rgba32Pixels, int width, int height, Stream stream, AvifEncodeOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var encoder = CreateAvifEncoder(options);
        using var managedImage = ManagedImage.WrapMemory(ManagedPixelFormat.Rgba32, rgba32Pixels, width, height, checked(width * 4));
        managedImage.Save(stream, encoder);
    }

    private static ManagedAvifEncoder CreateAvifEncoder(AvifEncodeOptions? options)
    {
        options ??= new AvifEncodeOptions();
        options.Validate();

        return new ManagedAvifEncoder
        {
            Compression = options.Lossless ? ManagedAvifCompression.Lossless : ManagedAvifCompression.Lossy,
            Quality = options.Quality
        };
    }
}
