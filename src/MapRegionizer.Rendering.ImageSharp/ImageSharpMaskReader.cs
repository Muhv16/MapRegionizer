using MapRegionizer.Core.Domain;
using MapRegionizer.Rendering;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace MapRegionizer.Rendering.ImageSharp;

/// <summary>
/// Direct SixLabors.ImageSharp v4 mask reader helpers for in-memory <see cref="Image{Rgba32}"/> instances.
/// </summary>
public static class ImageSharpMaskReader
{
    public static MapMask Read(Image<Rgba32> image)
        => ImageMaskReader.ReadImageSharp(image);

    public static MapMask ReadAt(Image<Rgba32> image, int originX, int originY)
        => ImageMaskReader.ReadImageSharpAt(image, originX, originY);
}
