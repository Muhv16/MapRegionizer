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
    /// <summary>Renders the base land/water and region-boundary map directly to an ImageSharp <see cref="Image{Rgba32}"/>.</summary>
    public static Image<Rgba32> Render(GeneratedMap map, MapRenderOptions? options = null)
        => BasicMapRenderer.Render(map, options);

    /// <summary>Renders tectonic plates and boundaries directly to an ImageSharp <see cref="Image{Rgba32}"/>.</summary>
    public static Image<Rgba32> RenderTectonicPlates(GeneratedMap map, TectonicPlateRenderOptions? options = null)
        => TectonicPlateRenderer.RenderTectonicPlates(map, options);

    /// <summary>Renders tectonic crust types directly to an ImageSharp <see cref="Image{Rgba32}"/>.</summary>
    public static Image<Rgba32> RenderCrust(GeneratedMap map, CrustRenderOptions? options = null)
        => CrustRenderer.RenderCrust(map, options);

    /// <summary>Renders tectonic features and scalar fields directly to an ImageSharp <see cref="Image{Rgba32}"/>.</summary>
    public static Image<Rgba32> RenderTectonicFeatures(GeneratedMap map, TectonicFeatureRenderOptions? options = null)
        => TectonicFeatureRenderer.RenderTectonicFeatures(map, options);

    /// <summary>Renders tectonic provinces directly to an ImageSharp <see cref="Image{Rgba32}"/>.</summary>
    public static Image<Rgba32> RenderTectonicProvinces(GeneratedMap map, TectonicProvincesRenderOptions? options = null)
        => TectonicDiagnosticRenderer.RenderTectonicProvinces(map, options);

    /// <summary>Renders crust and last-orogeny ages directly to an ImageSharp <see cref="Image{Rgba32}"/>.</summary>
    public static Image<Rgba32> RenderTectonicOrogenyAge(GeneratedMap map, TectonicOrogenyAgeRenderOptions? options = null)
        => TectonicDiagnosticRenderer.RenderTectonicOrogenyAge(map, options);

    /// <summary>Renders sedimentary basins and thermal maturity contours directly to an ImageSharp <see cref="Image{Rgba32}"/>.</summary>
    public static Image<Rgba32> RenderTectonicBasins(GeneratedMap map, TectonicBasinsRenderOptions? options = null)
        => TectonicDiagnosticRenderer.RenderTectonicBasins(map, options);

    /// <summary>Renders lithospheric thickness, magmatic associations, and plume tracks directly to an ImageSharp <see cref="Image{Rgba32}"/>.</summary>
    public static Image<Rgba32> RenderTectonicMagmatismLithosphere(GeneratedMap map, TectonicMagmatismLithosphereRenderOptions? options = null)
        => TectonicDiagnosticRenderer.RenderTectonicMagmatismLithosphere(map, options);

    /// <summary>Renders elevation and bathymetry directly to an ImageSharp <see cref="Image{Rgba32}"/>.</summary>
    public static Image<Rgba32> RenderElevation(GeneratedMap map, ElevationRenderOptions? options = null)
        => ElevationMapRenderer.RenderElevation(map, options);

    /// <summary>Renders the river network overlay directly to an ImageSharp <see cref="Image{Rgba32}"/>.</summary>
    public static Image<Rgba32> RenderElevationRivers(GeneratedMap map, RiverRenderOptions? options = null)
        => RiverOverlayRenderer.RenderElevationRivers(map, options);

    /// <summary>Renders diagnostic alluvial deposition and heavy-mineral placer transport directly to an ImageSharp <see cref="Image{Rgba32}"/>.</summary>
    public static Image<Rgba32> RenderHydrologyAlluvial(GeneratedMap map, HydrologyAlluvialRenderOptions? options = null)
        => HydrologyAlluvialRenderer.RenderHydrologyAlluvial(map, options);

    /// <summary>Renders climate biomes or diagnostic climate fields directly to an ImageSharp <see cref="Image{Rgba32}"/>.</summary>
    public static Image<Rgba32> RenderClimate(GeneratedMap map, ClimateRenderOptions? options = null)
        => ClimateMapRenderer.RenderClimate(map, options);
}
