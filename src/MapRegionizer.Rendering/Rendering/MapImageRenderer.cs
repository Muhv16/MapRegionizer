using MapRegionizer.Core.Domain;

namespace MapRegionizer.Rendering;

public static class MapImageRenderer
{
    public static void RenderToFile(GeneratedMap map, string filePath, MapRenderOptions? options = null, AvifEncodeOptions? avifOptions = null)
        => BasicMapRenderer.RenderToFile(map, filePath, options, avifOptions);

    public static RenderedImage Render(GeneratedMap map, MapRenderOptions? options = null)
    {
        using var image = BasicMapRenderer.Render(map, options);
        return RenderedImage.FromImageSharp(image);
    }

    public static void RenderTectonicPlatesToFile(GeneratedMap map, string filePath, TectonicPlateRenderOptions? options = null, AvifEncodeOptions? avifOptions = null)
        => TectonicPlateRenderer.RenderTectonicPlatesToFile(map, filePath, options, avifOptions);

    public static RenderedImage RenderTectonicPlates(GeneratedMap map, TectonicPlateRenderOptions? options = null)
    {
        using var image = TectonicPlateRenderer.RenderTectonicPlates(map, options);
        return RenderedImage.FromImageSharp(image);
    }

    public static void RenderCrustToFile(GeneratedMap map, string filePath, CrustRenderOptions? options = null, AvifEncodeOptions? avifOptions = null)
        => CrustRenderer.RenderCrustToFile(map, filePath, options, avifOptions);

    public static RenderedImage RenderCrust(GeneratedMap map, CrustRenderOptions? options = null)
    {
        using var image = CrustRenderer.RenderCrust(map, options);
        return RenderedImage.FromImageSharp(image);
    }

    public static void RenderTectonicFeaturesToFile(GeneratedMap map, string filePath, TectonicFeatureRenderOptions? options = null, AvifEncodeOptions? avifOptions = null)
        => TectonicFeatureRenderer.RenderTectonicFeaturesToFile(map, filePath, options, avifOptions);

    public static RenderedImage RenderTectonicFeatures(GeneratedMap map, TectonicFeatureRenderOptions? options = null)
    {
        using var image = TectonicFeatureRenderer.RenderTectonicFeatures(map, options);
        return RenderedImage.FromImageSharp(image);
    }

    public static void RenderElevationToFile(GeneratedMap map, string filePath, ElevationRenderOptions? options = null, AvifEncodeOptions? avifOptions = null)
        => ElevationMapRenderer.RenderElevationToFile(map, filePath, options, avifOptions);

    public static RenderedImage RenderElevation(GeneratedMap map, ElevationRenderOptions? options = null)
    {
        using var image = ElevationMapRenderer.RenderElevation(map, options);
        return RenderedImage.FromImageSharp(image);
    }

    public static void RenderElevationRiversToFile(GeneratedMap map, string filePath, RiverRenderOptions? options = null, AvifEncodeOptions? avifOptions = null)
        => RiverOverlayRenderer.RenderElevationRiversToFile(map, filePath, options, avifOptions);

    public static RenderedImage RenderElevationRivers(GeneratedMap map, RiverRenderOptions? options = null)
    {
        using var image = RiverOverlayRenderer.RenderElevationRivers(map, options);
        return RenderedImage.FromImageSharp(image);
    }

    public static void RenderClimateToFile(GeneratedMap map, string filePath, ClimateRenderOptions? options = null, AvifEncodeOptions? avifOptions = null)
        => ClimateMapRenderer.RenderClimateToFile(map, filePath, options, avifOptions);

    public static RenderedImage RenderClimate(GeneratedMap map, ClimateRenderOptions? options = null)
    {
        using var image = ClimateMapRenderer.RenderClimate(map, options);
        return RenderedImage.FromImageSharp(image);
    }

    public static void RenderMaritimeZonesToFile(GeneratedMap map, string filePath, MaritimeZoneRenderOptions? options = null, AvifEncodeOptions? avifOptions = null)
        => MaritimeZoneRenderer.RenderMaritimeZonesToFile(map, filePath, options, avifOptions);

    public static RenderedImage RenderMaritimeZones(GeneratedMap map, MaritimeZoneRenderOptions? options = null)
    {
        using var image = MaritimeZoneRenderer.RenderMaritimeZones(map, options);
        return RenderedImage.FromImageSharp(image);
    }

    public static void RenderElevationDebugToFiles(
        GeneratedMap map,
        string outputDirectory,
        string prefix = "elevation",
        ElevationRenderOptions? options = null,
        RiverRenderOptions? riverOptions = null,
        RenderedImageFormat format = RenderedImageFormat.Png,
        AvifEncodeOptions? avifOptions = null)
        => ElevationMapRenderer.RenderElevationDebugToFiles(map, outputDirectory, prefix, options, riverOptions, format, avifOptions);
}
