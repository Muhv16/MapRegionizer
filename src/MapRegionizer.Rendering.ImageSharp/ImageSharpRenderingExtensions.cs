using MapRegionizer.Rendering;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace MapRegionizer.Rendering.ImageSharp;

/// <summary>
/// Conversions between backend-independent rendering types and SixLabors.ImageSharp v4 types.
/// </summary>
public static class ImageSharpRenderingExtensions
{
    /// <summary>Copies a backend-independent <see cref="RenderedImage"/> into a new ImageSharp <see cref="Image{Rgba32}"/>.</summary>
    public static Image<Rgba32> ToImageSharp(this RenderedImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        return Image.LoadPixelData<Rgba32>(image.GetPixelBytes(), image.Width, image.Height);
    }

    /// <summary>Copies an ImageSharp <see cref="Image{Rgba32}"/> into a backend-independent <see cref="RenderedImage"/>.</summary>
    public static RenderedImage ToRenderedImage(this Image<Rgba32> image)
        => RenderedImage.FromImageSharp(image);

    /// <summary>Converts an <see cref="RgbaColor"/> to an ImageSharp <see cref="Rgba32"/> pixel.</summary>
    public static Rgba32 ToRgba32(this RgbaColor color)
        => new(color.R, color.G, color.B, color.A);

    /// <summary>Converts an <see cref="RgbaColor"/> to an ImageSharp <see cref="Color"/>.</summary>
    public static Color ToImageSharpColor(this RgbaColor color)
        => Color.FromPixel(color.ToRgba32());

    /// <summary>Converts an ImageSharp <see cref="Rgba32"/> pixel to an <see cref="RgbaColor"/>.</summary>
    public static RgbaColor ToRgbaColor(this Rgba32 pixel)
        => new(pixel.R, pixel.G, pixel.B, pixel.A);

    /// <summary>Converts an ImageSharp <see cref="Color"/> to an <see cref="RgbaColor"/>.</summary>
    public static RgbaColor ToRgbaColor(this Color color)
        => color.ToPixel<Rgba32>().ToRgbaColor();
}
