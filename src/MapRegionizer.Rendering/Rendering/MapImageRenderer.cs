using MapRegionizer.Core.Domain;

namespace MapRegionizer.Rendering;

/// <summary>
/// High-level facade for rendering <see cref="GeneratedMap"/> layers to files or backend-independent
/// <see cref="RenderedImage"/> buffers.
/// </summary>
/// <remarks>
/// <para>
/// File-writing methods infer the output format from the destination path extension (for example, <c>.png</c> or
/// <c>.avif</c>). When encoding AVIF, optional <see cref="AvifEncodeOptions"/> control quality and encoding speed.
/// </para>
/// <para>
/// Layer-specific methods require the corresponding optional data to be populated on <see cref="GeneratedMap"/>
/// (for example, <see cref="GeneratedMap.TectonicPlates"/>, <see cref="GeneratedMap.Elevation"/>,
/// <see cref="GeneratedMap.Hydrology"/>, <see cref="GeneratedMap.Climate"/>, or
/// <see cref="GeneratedMap.MaritimeZones"/>).
/// </para>
/// </remarks>
public static class MapImageRenderer
{
    /// <summary>
    /// Renders the base land/water and region-boundary map to an image file.
    /// </summary>
    /// <param name="map">The generated map containing landmasses, water bodies, and regions.</param>
    /// <param name="filePath">Destination file path; the extension determines the image format.</param>
    /// <param name="options">Optional styling and scale settings. Defaults are used when <see langword="null"/>.</param>
    /// <param name="avifOptions">Optional AVIF encoder settings used when saving as <c>.avif</c>.</param>
    public static void RenderToFile(GeneratedMap map, string filePath, MapRenderOptions? options = null, AvifEncodeOptions? avifOptions = null)
        => BasicMapRenderer.RenderToFile(map, filePath, options, avifOptions);

    /// <summary>
    /// Renders the base land/water and region-boundary map into an in-memory <see cref="RenderedImage"/>.
    /// </summary>
    /// <param name="map">The generated map containing landmasses, water bodies, and regions.</param>
    /// <param name="options">Optional styling and scale settings. Defaults are used when <see langword="null"/>.</param>
    /// <returns>An RGBA8888 rendered image of the map.</returns>
    public static RenderedImage Render(GeneratedMap map, MapRenderOptions? options = null)
    {
        using var image = BasicMapRenderer.Render(map, options);
        return RenderedImage.FromImageSharp(image);
    }

    /// <summary>
    /// Renders tectonic plate domains, plate boundaries, and plate ID labels to an image file.
    /// </summary>
    /// <param name="map">The generated map with <see cref="GeneratedMap.TectonicPlates"/> populated.</param>
    /// <param name="filePath">Destination file path; the extension determines the image format.</param>
    /// <param name="options">Optional styling and scale settings. Defaults are used when <see langword="null"/>.</param>
    /// <param name="avifOptions">Optional AVIF encoder settings used when saving as <c>.avif</c>.</param>
    public static void RenderTectonicPlatesToFile(GeneratedMap map, string filePath, TectonicPlateRenderOptions? options = null, AvifEncodeOptions? avifOptions = null)
        => TectonicPlateRenderer.RenderTectonicPlatesToFile(map, filePath, options, avifOptions);

    /// <summary>
    /// Renders tectonic plate domains, plate boundaries, and plate ID labels into an in-memory <see cref="RenderedImage"/>.
    /// </summary>
    /// <param name="map">The generated map with <see cref="GeneratedMap.TectonicPlates"/> populated.</param>
    /// <param name="options">Optional styling and scale settings. Defaults are used when <see langword="null"/>.</param>
    /// <returns>An RGBA8888 rendered image of the tectonic plate layer.</returns>
    public static RenderedImage RenderTectonicPlates(GeneratedMap map, TectonicPlateRenderOptions? options = null)
    {
        using var image = TectonicPlateRenderer.RenderTectonicPlates(map, options);
        return RenderedImage.FromImageSharp(image);
    }

    /// <summary>
    /// Renders tectonic crust types and optional coastal zone tints to an image file.
    /// </summary>
    /// <param name="map">The generated map with <see cref="GeneratedMap.TectonicPlates"/> populated.</param>
    /// <param name="filePath">Destination file path; the extension determines the image format.</param>
    /// <param name="options">Optional crust palette and boundary settings. Defaults are used when <see langword="null"/>.</param>
    /// <param name="avifOptions">Optional AVIF encoder settings used when saving as <c>.avif</c>.</param>
    public static void RenderCrustToFile(GeneratedMap map, string filePath, CrustRenderOptions? options = null, AvifEncodeOptions? avifOptions = null)
        => CrustRenderer.RenderCrustToFile(map, filePath, options, avifOptions);

    /// <summary>
    /// Renders tectonic crust types and optional coastal zone tints into an in-memory <see cref="RenderedImage"/>.
    /// </summary>
    /// <param name="map">The generated map with <see cref="GeneratedMap.TectonicPlates"/> populated.</param>
    /// <param name="options">Optional crust palette and boundary settings. Defaults are used when <see langword="null"/>.</param>
    /// <returns>An RGBA8888 rendered image of the crust layer.</returns>
    public static RenderedImage RenderCrust(GeneratedMap map, CrustRenderOptions? options = null)
    {
        using var image = CrustRenderer.RenderCrust(map, options);
        return RenderedImage.FromImageSharp(image);
    }

    /// <summary>
    /// Renders tectonic features (ridges, trenches, arcs, rifts, orogens, hotspots) and scalar fields to an image file.
    /// </summary>
    /// <param name="map">The generated map with <see cref="GeneratedMap.TectonicPlates"/> populated.</param>
    /// <param name="filePath">Destination file path; the extension determines the image format.</param>
    /// <param name="options">Optional feature rendering mode, thresholds, and palette. Defaults are used when <see langword="null"/>.</param>
    /// <param name="avifOptions">Optional AVIF encoder settings used when saving as <c>.avif</c>.</param>
    public static void RenderTectonicFeaturesToFile(GeneratedMap map, string filePath, TectonicFeatureRenderOptions? options = null, AvifEncodeOptions? avifOptions = null)
        => TectonicFeatureRenderer.RenderTectonicFeaturesToFile(map, filePath, options, avifOptions);

    /// <summary>
    /// Renders tectonic features and scalar fields into an in-memory <see cref="RenderedImage"/>.
    /// </summary>
    /// <param name="map">The generated map with <see cref="GeneratedMap.TectonicPlates"/> populated.</param>
    /// <param name="options">Optional feature rendering mode, thresholds, and palette. Defaults are used when <see langword="null"/>.</param>
    /// <returns>An RGBA8888 rendered image of the tectonic feature layer.</returns>
    public static RenderedImage RenderTectonicFeatures(GeneratedMap map, TectonicFeatureRenderOptions? options = null)
    {
        using var image = TectonicFeatureRenderer.RenderTectonicFeatures(map, options);
        return RenderedImage.FromImageSharp(image);
    }

    /// <summary>
    /// Renders the authoritative geological/tectonic province map (craton shields, platforms, greenstone belts,
    /// epoch-colored fold belts, ophiolite sutures, sedimentary basins, rifts, LIPs, ridges, and trenches) to an image file.
    /// </summary>
    /// <param name="map">The generated map with <see cref="GeneratedMap.TectonicPlates"/> and crust fields populated.</param>
    /// <param name="filePath">Destination file path; the extension determines the image format.</param>
    /// <param name="options">Optional province palette and overlay settings. Defaults are used when <see langword="null"/>.</param>
    /// <param name="avifOptions">Optional AVIF encoder settings used when saving as <c>.avif</c>.</param>
    public static void RenderTectonicProvincesToFile(GeneratedMap map, string filePath, TectonicProvincesRenderOptions? options = null, AvifEncodeOptions? avifOptions = null)
        => TectonicDiagnosticRenderer.RenderTectonicProvincesToFile(map, filePath, options, avifOptions);

    /// <summary>
    /// Renders the authoritative geological/tectonic province map into an in-memory <see cref="RenderedImage"/>.
    /// </summary>
    /// <param name="map">The generated map with <see cref="GeneratedMap.TectonicPlates"/> and crust fields populated.</param>
    /// <param name="options">Optional province palette and overlay settings. Defaults are used when <see langword="null"/>.</param>
    /// <returns>An RGBA8888 rendered image of tectonic provinces.</returns>
    public static RenderedImage RenderTectonicProvinces(GeneratedMap map, TectonicProvincesRenderOptions? options = null)
    {
        using var image = TectonicDiagnosticRenderer.RenderTectonicProvinces(map, options);
        return RenderedImage.FromImageSharp(image);
    }

    /// <summary>
    /// Renders the chronostratigraphic crust and last-orogeny age map (land basement/orogeny age and seafloor spreading age) to an image file.
    /// </summary>
    /// <param name="map">The generated map with <see cref="GeneratedMap.TectonicPlates"/> and crust fields populated.</param>
    /// <param name="filePath">Destination file path; the extension determines the image format.</param>
    /// <param name="options">Optional age-ramp and overlay settings. Defaults are used when <see langword="null"/>.</param>
    /// <param name="avifOptions">Optional AVIF encoder settings used when saving as <c>.avif</c>.</param>
    public static void RenderTectonicOrogenyAgeToFile(GeneratedMap map, string filePath, TectonicOrogenyAgeRenderOptions? options = null, AvifEncodeOptions? avifOptions = null)
        => TectonicDiagnosticRenderer.RenderTectonicOrogenyAgeToFile(map, filePath, options, avifOptions);

    /// <summary>
    /// Renders the chronostratigraphic crust and last-orogeny age map into an in-memory <see cref="RenderedImage"/>.
    /// </summary>
    /// <param name="map">The generated map with <see cref="GeneratedMap.TectonicPlates"/> and crust fields populated.</param>
    /// <param name="options">Optional age-ramp and overlay settings. Defaults are used when <see langword="null"/>.</param>
    /// <returns>An RGBA8888 rendered image of crust and orogeny ages.</returns>
    public static RenderedImage RenderTectonicOrogenyAge(GeneratedMap map, TectonicOrogenyAgeRenderOptions? options = null)
    {
        using var image = TectonicDiagnosticRenderer.RenderTectonicOrogenyAge(map, options);
        return RenderedImage.FromImageSharp(image);
    }

    /// <summary>
    /// Renders genetic sedimentary basins, sediment thickness intensity, and oil/gas thermal maturity contours to an image file.
    /// </summary>
    /// <param name="map">The generated map with <see cref="GeneratedMap.TectonicPlates"/> and sedimentary basins populated.</param>
    /// <param name="filePath">Destination file path; the extension determines the image format.</param>
    /// <param name="options">Optional basin palette, thickness scaling, and maturity contour settings. Defaults are used when <see langword="null"/>.</param>
    /// <param name="avifOptions">Optional AVIF encoder settings used when saving as <c>.avif</c>.</param>
    public static void RenderTectonicBasinsToFile(GeneratedMap map, string filePath, TectonicBasinsRenderOptions? options = null, AvifEncodeOptions? avifOptions = null)
        => TectonicDiagnosticRenderer.RenderTectonicBasinsToFile(map, filePath, options, avifOptions);

    /// <summary>
    /// Renders genetic sedimentary basins, sediment thickness, and thermal maturity contours into an in-memory <see cref="RenderedImage"/>.
    /// </summary>
    /// <param name="map">The generated map with <see cref="GeneratedMap.TectonicPlates"/> and sedimentary basins populated.</param>
    /// <param name="options">Optional basin palette, thickness scaling, and maturity contour settings. Defaults are used when <see langword="null"/>.</param>
    /// <returns>An RGBA8888 rendered image of sedimentary basins.</returns>
    public static RenderedImage RenderTectonicBasins(GeneratedMap map, TectonicBasinsRenderOptions? options = null)
    {
        using var image = TectonicDiagnosticRenderer.RenderTectonicBasins(map, options);
        return RenderedImage.FromImageSharp(image);
    }

    /// <summary>
    /// Renders lithospheric thickness, cratonic keels, magmatic associations, mantle plume tracks, and LIP markers to an image file.
    /// </summary>
    /// <param name="map">The generated map with <see cref="GeneratedMap.TectonicPlates"/> and crust fields populated.</param>
    /// <param name="filePath">Destination file path; the extension determines the image format.</param>
    /// <param name="options">Optional lithosphere ramp, magmatism palette, and overlay settings. Defaults are used when <see langword="null"/>.</param>
    /// <param name="avifOptions">Optional AVIF encoder settings used when saving as <c>.avif</c>.</param>
    public static void RenderTectonicMagmatismLithosphereToFile(GeneratedMap map, string filePath, TectonicMagmatismLithosphereRenderOptions? options = null, AvifEncodeOptions? avifOptions = null)
        => TectonicDiagnosticRenderer.RenderTectonicMagmatismLithosphereToFile(map, filePath, options, avifOptions);

    /// <summary>
    /// Renders lithospheric thickness, magmatic associations, and plume tracks into an in-memory <see cref="RenderedImage"/>.
    /// </summary>
    /// <param name="map">The generated map with <see cref="GeneratedMap.TectonicPlates"/> and crust fields populated.</param>
    /// <param name="options">Optional lithosphere ramp, magmatism palette, and overlay settings. Defaults are used when <see langword="null"/>.</param>
    /// <returns>An RGBA8888 rendered image of magmatism and lithospheric thickness.</returns>
    public static RenderedImage RenderTectonicMagmatismLithosphere(GeneratedMap map, TectonicMagmatismLithosphereRenderOptions? options = null)
    {
        using var image = TectonicDiagnosticRenderer.RenderTectonicMagmatismLithosphere(map, options);
        return RenderedImage.FromImageSharp(image);
    }

    /// <summary>
    /// Renders elevation, bathymetry, and optional hillshading to an image file.
    /// </summary>
    /// <param name="map">The generated map with <see cref="GeneratedMap.Elevation"/> populated.</param>
    /// <param name="filePath">Destination file path; the extension determines the image format.</param>
    /// <param name="options">Optional elevation mode, hillshade, and hypsometric tint settings. Defaults are used when <see langword="null"/>.</param>
    /// <param name="avifOptions">Optional AVIF encoder settings used when saving as <c>.avif</c>.</param>
    public static void RenderElevationToFile(GeneratedMap map, string filePath, ElevationRenderOptions? options = null, AvifEncodeOptions? avifOptions = null)
        => ElevationMapRenderer.RenderElevationToFile(map, filePath, options, avifOptions);

    /// <summary>
    /// Renders elevation, bathymetry, and optional hillshading into an in-memory <see cref="RenderedImage"/>.
    /// </summary>
    /// <param name="map">The generated map with <see cref="GeneratedMap.Elevation"/> populated.</param>
    /// <param name="options">Optional elevation mode, hillshade, and hypsometric tint settings. Defaults are used when <see langword="null"/>.</param>
    /// <returns>An RGBA8888 rendered image of the elevation layer.</returns>
    public static RenderedImage RenderElevation(GeneratedMap map, ElevationRenderOptions? options = null)
    {
        using var image = ElevationMapRenderer.RenderElevation(map, options);
        return RenderedImage.FromImageSharp(image);
    }

    /// <summary>
    /// Renders the river network overlay (rivers, deltas, and optional debug markers) to an image file.
    /// </summary>
    /// <param name="map">The generated map with <see cref="GeneratedMap.Hydrology"/> populated.</param>
    /// <param name="filePath">Destination file path; the extension determines the image format.</param>
    /// <param name="options">Optional river width scaling, opacity, and palette settings. Defaults are used when <see langword="null"/>.</param>
    /// <param name="avifOptions">Optional AVIF encoder settings used when saving as <c>.avif</c>.</param>
    public static void RenderElevationRiversToFile(GeneratedMap map, string filePath, RiverRenderOptions? options = null, AvifEncodeOptions? avifOptions = null)
        => RiverOverlayRenderer.RenderElevationRiversToFile(map, filePath, options, avifOptions);

    /// <summary>
    /// Renders the river network overlay into an in-memory <see cref="RenderedImage"/>.
    /// </summary>
    /// <param name="map">The generated map with <see cref="GeneratedMap.Hydrology"/> populated.</param>
    /// <param name="options">Optional river width scaling, opacity, and palette settings. Defaults are used when <see langword="null"/>.</param>
    /// <returns>An RGBA8888 rendered image of the river overlay.</returns>
    public static RenderedImage RenderElevationRivers(GeneratedMap map, RiverRenderOptions? options = null)
    {
        using var image = RiverOverlayRenderer.RenderElevationRivers(map, options);
        return RenderedImage.FromImageSharp(image);
    }

    /// <summary>
    /// Renders diagnostic alluvial sediment deposition and heavy-mineral placer transport channels to an image file.
    /// </summary>
    /// <param name="map">The generated map with <see cref="GeneratedMap.Hydrology"/> populated.</param>
    /// <param name="filePath">Destination file path; the extension determines the image format.</param>
    /// <param name="options">Optional alluvial and placer palette, hillshade, and river overlay settings. Defaults are used when <see langword="null"/>.</param>
    /// <param name="avifOptions">Optional AVIF encoder settings used when saving as <c>.avif</c>.</param>
    public static void RenderHydrologyAlluvialToFile(GeneratedMap map, string filePath, HydrologyAlluvialRenderOptions? options = null, AvifEncodeOptions? avifOptions = null)
        => HydrologyAlluvialRenderer.RenderHydrologyAlluvialToFile(map, filePath, options, avifOptions);

    /// <summary>
    /// Renders diagnostic alluvial sediment deposition and heavy-mineral placer transport channels into an in-memory <see cref="RenderedImage"/>.
    /// </summary>
    /// <param name="map">The generated map with <see cref="GeneratedMap.Hydrology"/> populated.</param>
    /// <param name="options">Optional alluvial and placer palette, hillshade, and river overlay settings. Defaults are used when <see langword="null"/>.</param>
    /// <returns>An RGBA8888 rendered image of alluvial deposition and placer transport.</returns>
    public static RenderedImage RenderHydrologyAlluvial(GeneratedMap map, HydrologyAlluvialRenderOptions? options = null)
    {
        using var image = HydrologyAlluvialRenderer.RenderHydrologyAlluvial(map, options);
        return RenderedImage.FromImageSharp(image);
    }

    /// <summary>
    /// Renders climate biomes or climate diagnostic fields (temperature, moisture, precipitation, habitability, agriculture, ice) to an image file.
    /// </summary>
    /// <param name="map">The generated map with <see cref="GeneratedMap.Climate"/> populated.</param>
    /// <param name="filePath">Destination file path; the extension determines the image format.</param>
    /// <param name="options">Optional climate render mode, relief blending, river overlay, and palette settings. Defaults are used when <see langword="null"/>.</param>
    /// <param name="avifOptions">Optional AVIF encoder settings used when saving as <c>.avif</c>.</param>
    public static void RenderClimateToFile(GeneratedMap map, string filePath, ClimateRenderOptions? options = null, AvifEncodeOptions? avifOptions = null)
        => ClimateMapRenderer.RenderClimateToFile(map, filePath, options, avifOptions);

    /// <summary>
    /// Renders climate biomes or climate diagnostic fields into an in-memory <see cref="RenderedImage"/>.
    /// </summary>
    /// <param name="map">The generated map with <see cref="GeneratedMap.Climate"/> populated.</param>
    /// <param name="options">Optional climate render mode, relief blending, river overlay, and palette settings. Defaults are used when <see langword="null"/>.</param>
    /// <returns>An RGBA8888 rendered image of the climate layer.</returns>
    public static RenderedImage RenderClimate(GeneratedMap map, ClimateRenderOptions? options = null)
    {
        using var image = ClimateMapRenderer.RenderClimate(map, options);
        return RenderedImage.FromImageSharp(image);
    }

    /// <summary>
    /// Renders classified maritime zones (oceans, seas, gulfs, straits) and their borders to an image file.
    /// </summary>
    /// <param name="map">The generated map with <see cref="GeneratedMap.MaritimeZones"/> populated.</param>
    /// <param name="filePath">Destination file path; the extension determines the image format.</param>
    /// <param name="options">Optional maritime zone palette and border settings. Defaults are used when <see langword="null"/>.</param>
    /// <param name="avifOptions">Optional AVIF encoder settings used when saving as <c>.avif</c>.</param>
    public static void RenderMaritimeZonesToFile(GeneratedMap map, string filePath, MaritimeZoneRenderOptions? options = null, AvifEncodeOptions? avifOptions = null)
        => MaritimeZoneRenderer.RenderMaritimeZonesToFile(map, filePath, options, avifOptions);

    /// <summary>
    /// Renders classified maritime zones into an in-memory <see cref="RenderedImage"/>.
    /// </summary>
    /// <param name="map">The generated map with <see cref="GeneratedMap.MaritimeZones"/> populated.</param>
    /// <param name="options">Optional maritime zone palette and border settings. Defaults are used when <see langword="null"/>.</param>
    /// <returns>An RGBA8888 rendered image of the maritime zones layer.</returns>
    public static RenderedImage RenderMaritimeZones(GeneratedMap map, MaritimeZoneRenderOptions? options = null)
    {
        using var image = MaritimeZoneRenderer.RenderMaritimeZones(map, options);
        return RenderedImage.FromImageSharp(image);
    }

    /// <summary>
    /// Renders the full suite of elevation diagnostic images (final, base, tectonic, roughness, erosion, terrain zones,
    /// mountain influence, basin influence, and rivers when hydrology is present) into a directory.
    /// </summary>
    /// <param name="map">The generated map with <see cref="GeneratedMap.Elevation"/> populated.</param>
    /// <param name="outputDirectory">Directory where diagnostic image files are written.</param>
    /// <param name="prefix">Filename prefix prepended to each diagnostic layer suffix (default: <c>"elevation"</c>).</param>
    /// <param name="options">Optional base elevation rendering settings. Defaults are used when <see langword="null"/>.</param>
    /// <param name="riverOptions">Optional river overlay settings when hydrology data is present.</param>
    /// <param name="format">Output image format (PNG or AVIF).</param>
    /// <param name="avifOptions">Optional AVIF encoder settings used when <paramref name="format"/> is <see cref="RenderedImageFormat.Avif"/>.</param>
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
