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
    /// <summary>Decodes an in-memory ImageSharp <see cref="Image{Rgba32}"/> into a <see cref="MapMask"/> with origin <c>(0, 0)</c>.</summary>
    public static MapMask Read(Image<Rgba32> image)
        => ImageMaskReader.ReadImageSharp(image);

    /// <summary>Decodes an in-memory ImageSharp <see cref="Image{Rgba32}"/> into a <see cref="MapMask"/> aligned at world-grid origin <c>(originX, originY)</c>.</summary>
    public static MapMask ReadAt(Image<Rgba32> image, int originX, int originY)
        => ImageMaskReader.ReadImageSharpAt(image, originX, originY);
}
