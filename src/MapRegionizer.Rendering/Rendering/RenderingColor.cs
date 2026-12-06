using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace MapRegionizer.Rendering;

internal static class RenderingColor
{
    internal static RgbaColor FromRgb(byte red, byte green, byte blue) =>
        RgbaColor.FromRgb(red, green, blue);

    internal static RgbaColor FromRgba(byte red, byte green, byte blue, byte alpha) =>
        RgbaColor.FromRgba(red, green, blue, alpha);

    internal static Rgba32 ToRgba32(this RgbaColor color) =>
        new(color.R, color.G, color.B, color.A);

    internal static Color ToImageSharpColor(this RgbaColor color) =>
        Color.FromPixel(new Rgba32(color.R, color.G, color.B, color.A));
}
