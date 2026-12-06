using MapRegionizer.Rendering;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace MapRegionizer.Rendering.ImageSharp;

/// <summary>
/// Conversions between backend-independent rendering types and SixLabors.ImageSharp v4 types.
/// </summary>
public static class ImageSharpRenderingExtensions
{
    public static Image<Rgba32> ToImageSharp(this RenderedImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        return Image.LoadPixelData<Rgba32>(image.GetPixelBytes(), image.Width, image.Height);
    }

    public static RenderedImage ToRenderedImage(this Image<Rgba32> image)
        => RenderedImage.FromImageSharp(image);

    public static Rgba32 ToRgba32(this RgbaColor color)
        => new(color.R, color.G, color.B, color.A);

    public static Color ToImageSharpColor(this RgbaColor color)
        => Color.FromPixel(color.ToRgba32());

    public static RgbaColor ToRgbaColor(this Rgba32 pixel)
        => new(pixel.R, pixel.G, pixel.B, pixel.A);

    public static RgbaColor ToRgbaColor(this Color color)
        => color.ToPixel<Rgba32>().ToRgbaColor();
}
