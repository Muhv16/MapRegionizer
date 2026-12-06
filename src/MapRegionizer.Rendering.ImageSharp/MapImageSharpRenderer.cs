using MapRegionizer.Core.Domain;
using MapRegionizer.Rendering;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace MapRegionizer.Rendering.ImageSharp;

/// <summary>
/// Direct SixLabors.ImageSharp v4 rendering facade for consumers that already depend on ImageSharp.
/// </summary>
public static class MapImageSharpRenderer
{
    public static Image<Rgba32> Render(GeneratedMap map, MapRenderOptions? options = null)
        => BasicMapRenderer.Render(map, options);

    public static Image<Rgba32> RenderTectonicPlates(GeneratedMap map, TectonicPlateRenderOptions? options = null)
        => TectonicPlateRenderer.RenderTectonicPlates(map, options);

    public static Image<Rgba32> RenderCrust(GeneratedMap map, CrustRenderOptions? options = null)
        => CrustRenderer.RenderCrust(map, options);

    public static Image<Rgba32> RenderTectonicFeatures(GeneratedMap map, TectonicFeatureRenderOptions? options = null)
        => TectonicFeatureRenderer.RenderTectonicFeatures(map, options);

    public static Image<Rgba32> RenderElevation(GeneratedMap map, ElevationRenderOptions? options = null)
        => ElevationMapRenderer.RenderElevation(map, options);

    public static Image<Rgba32> RenderElevationRivers(GeneratedMap map, RiverRenderOptions? options = null)
        => RiverOverlayRenderer.RenderElevationRivers(map, options);

    public static Image<Rgba32> RenderClimate(GeneratedMap map, ClimateRenderOptions? options = null)
        => ClimateMapRenderer.RenderClimate(map, options);
}
