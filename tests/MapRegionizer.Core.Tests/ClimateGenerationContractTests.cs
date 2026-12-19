using System.Globalization;
using System.Text.Json;
using MapRegionizer.Core.Climate;
using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Generation;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;
using MapRegionizer.GeoJson;
using MapRegionizer.Rendering;
using MapRegionizer.Rendering.ImageSharp;
using MapRegionizer.Runner;
using NetTopologySuite.Geometries;
using Xunit;

namespace MapRegionizer.Core.Tests;

public sealed class ClimateGenerationContractTests
{
    [Fact]
    public void ChemicalWeatheringIndexPeaksOnWarmHumidPlainsAndDropsInDesertsTundraAndSteepMountains()
    {
        const int width = 96;
        const int height = 64;
        const int length = width * height;
        var land = new HashSet<GridPoint>();
        var bed = new double[length];
        var classes = new byte[length];
        var crust = new byte[length];
        var coastal = new byte[length];
        var province = new byte[length];

        // Global continent spanning equator to subpolar north:
        // - Equatorial east coast (y = 28..35, x = 52..66): flat warm humid craton shield -> high ChemicalWeathering.
        // - Steep equatorial mountain spine (y = 28..35, x = 44..48): 4600 m steep ridge -> low ChemicalWeathering.
        // - Subtropical leeward interior (y = 20..25, x = 22..36): rain-shadow dry basin behind eastern ridge -> near zero.
        // - High-latitude northern lowland (y = 4..9, x = 32..62): cold polar/tundra lowland -> near zero.
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var idx = y * width + x;
                var isContinent = y >= 4 && y <= 38 && x >= 18 && x <= 68;
                if (!isContinent)
                {
                    bed[idx] = -2500.0;
                    classes[idx] = (byte)TerrainClassKind.Ocean;
                    crust[idx] = (byte)CrustKind.Oceanic;
                    continue;
                }

                land.Add(new GridPoint(x, y));
                crust[idx] = (byte)CrustKind.Continental;
                coastal[idx] = x <= 20 || x >= 66 ? (byte)CoastalZoneKind.PassiveMargin : (byte)CoastalZoneKind.None;

                if (x >= 44 && x <= 48 && y >= 16 && y <= 36)
                {
                    // Steep high mountain wall blocking easterly trades into the subtropical interior.
                    var distFromCrest = Math.Abs(x - 46);
                    bed[idx] = distFromCrest == 0 ? 4800.0 : distFromCrest == 1 ? 3000.0 : 1200.0;
                    classes[idx] = (byte)(bed[idx] >= 1800.0 ? TerrainClassKind.Mountain : TerrainClassKind.Highland);
                    province[idx] = (byte)TectonicProvinceKind.ActiveCollisionalOrogen;
                }
                else if (y >= 19 && y <= 26 && x >= 22 && x <= 40)
                {
                    bed[idx] = 160.0;
                    classes[idx] = (byte)TerrainClassKind.DryBasin;
                    province[idx] = (byte)TectonicProvinceKind.IntracratonicBasin;
                }
                else
                {
                    bed[idx] = 80.0;
                    classes[idx] = (byte)TerrainClassKind.InteriorLowland;
                    province[idx] = (byte)TectonicProvinceKind.CratonShield;
                }
            }
        }

        var mask = new MapMask(width, height, land);
        var spatial = MapSpatialContext.Create(width, height, MapSpatialOptions.LegacyDefault());
        var (elevation, waterTopology, waterSurfaces, hydrology) = BuildSyntheticInputs(mask, bed, classes);
        var crustFields = BuildCrustFields(width, height, crust, coastal, province);

        var generator = new ClimateGenerator(42);
        var climate = generator.Generate(
            mask,
            elevation,
            waterTopology,
            waterSurfaces,
            hydrology,
            spatial,
            new ClimateGenerationOptions(),
            crustFields: crustFields);

        Assert.True(climate.HasOreFormingIndices);
        Assert.Equal(length, climate.ChemicalWeatheringSpan.Length);

        // Ocean cells must be strictly zero.
        Assert.Equal(0.0, climate.GetChemicalWeathering(2, 30));

        var tropicalHumidPlain = MeanInBox(climate.GetChemicalWeathering, 63, 68, 29, 34);
        var tropicalSteepMountain = MeanInBox(climate.GetChemicalWeathering, 45, 47, 29, 34);
        var subtropicalDryInterior = MeanInBox(climate.GetChemicalWeathering, 26, 36, 20, 25);
        var polarTundraLowland = MeanInBox(climate.GetChemicalWeathering, 34, 60, 5, 8);

        Assert.True(
            tropicalHumidPlain >= 0.55,
            $"Expected high chemical weathering on warm humid shield plain, got {tropicalHumidPlain:F3}.");
        Assert.True(
            tropicalSteepMountain < tropicalHumidPlain * 0.45,
            $"Expected steep mountain slope weathering ({tropicalSteepMountain:F3}) to be much lower than flat tropical plain ({tropicalHumidPlain:F3}).");
        Assert.True(
            subtropicalDryInterior < 0.20,
            $"Expected low weathering in dry rain-shadow interior, got {subtropicalDryInterior:F3}.");
        Assert.True(
            polarTundraLowland < 0.05,
            $"Expected near-zero weathering in cold polar lowland, got {polarTundraLowland:F3}.");
    }

    [Fact]
    public void EvaporitePotentialIndexPeaksInAridEndorheicAndIntermontaneBasinsAndActivatesSaltFlat()
    {
        const int width = 96;
        const int height = 64;
        const int length = width * height;
        var land = new HashSet<GridPoint>();
        var bed = new double[length];
        var classes = new byte[length];
        var crust = new byte[length];
        var coastal = new byte[length];
        var province = new byte[length];
        var basinIds = new int[length];
        var sedBasinIds = new int[length];
        var sedBasinKinds = new byte[length];
        var sedThickness = new double[length];
        var sedAge = Enumerable.Repeat(double.NaN, length).ToArray();
        var sedMaturity = new double[length];

        // Subtropical continent (y = 14..32, ~15..45 deg N) with a high eastern barrier (x = 58..64)
        // casting a strong trade-wind rain shadow onto a flat endorheic intermontane floor (x = 32..46, y = 18..26),
        // contrasted with a wet windward eastern coastal plain (x = 68..76, y = 24..31).
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var idx = y * width + x;
                var isContinent = y >= 14 && y <= 34 && x >= 22 && x <= 78;
                if (!isContinent)
                {
                    bed[idx] = -2200.0;
                    classes[idx] = (byte)TerrainClassKind.Ocean;
                    crust[idx] = (byte)CrustKind.Oceanic;
                    continue;
                }

                land.Add(new GridPoint(x, y));
                crust[idx] = (byte)CrustKind.Continental;
                coastal[idx] = x <= 24 || x >= 76 ? (byte)CoastalZoneKind.PassiveMargin : (byte)CoastalZoneKind.None;

                if (x >= 57 && x <= 64)
                {
                    var crestDist = Math.Abs(x - 60);
                    bed[idx] = 4200.0 - crestDist * 700.0;
                    classes[idx] = (byte)TerrainClassKind.Mountain;
                    province[idx] = (byte)TectonicProvinceKind.ActiveCollisionalOrogen;
                    basinIds[idx] = 2;
                }
                else if (x >= 32 && x <= 48 && y >= 18 && y <= 26)
                {
                    // Flat arid endorheic intermontane basin floor (Tarim / Salar de Uyuni analog).
                    bed[idx] = 220.0;
                    classes[idx] = (byte)TerrainClassKind.DryBasin;
                    province[idx] = (byte)TectonicProvinceKind.IntermontaneBasin;
                    basinIds[idx] = 1;
                    sedBasinIds[idx] = 1;
                    sedBasinKinds[idx] = (byte)SedimentaryBasinKind.Intermontane;
                    sedThickness[idx] = 3.5;
                }
                else if (x >= 66)
                {
                    bed[idx] = 60.0;
                    classes[idx] = (byte)TerrainClassKind.CoastalPlain;
                    province[idx] = (byte)TectonicProvinceKind.PassiveMarginShelf;
                    basinIds[idx] = 2;
                }
                else
                {
                    bed[idx] = 380.0;
                    classes[idx] = (byte)TerrainClassKind.InteriorLowland;
                    province[idx] = (byte)TectonicProvinceKind.CratonPlatform;
                    basinIds[idx] = 2;
                }
            }
        }

        var mask = new MapMask(width, height, land);
        var spatial = MapSpatialContext.Create(width, height, MapSpatialOptions.LegacyDefault());
        var basins = new List<DrainageBasin>
        {
            new(1, DrainageTargetKind.EndorheicDryBasin, null, new GridPoint(40, 22), 153, 25.0),
            new(2, DrainageTargetKind.Ocean, 1, new GridPoint(78, 28), 600, 300.0)
        };
        var (elevation, waterTopology, waterSurfaces, hydrology) = BuildSyntheticInputs(mask, bed, classes, basinIds, basins);
        var crustFields = BuildCrustFields(width, height, crust, coastal, province);
        var sedMap = new SedimentaryBasinMap(width, height, [], sedBasinIds, sedBasinKinds, sedThickness, sedAge, sedMaturity);

        var generator = new ClimateGenerator(42);
        var climate = generator.Generate(
            mask,
            elevation,
            waterTopology,
            waterSurfaces,
            hydrology,
            spatial,
            new ClimateGenerationOptions(),
            crustFields: crustFields,
            sedimentaryBasins: sedMap);

        Assert.Equal(0.0, climate.GetEvaporitePotential(4, 22));

        var endorheicEvap = MeanInBox(climate.GetEvaporitePotential, 34, 46, 19, 25);
        var humidCoastEvap = MeanInBox(climate.GetEvaporitePotential, 68, 76, 26, 32);

        Assert.True(
            endorheicEvap >= 0.58,
            $"Expected high evaporite potential on arid endorheic basin floor, got {endorheicEvap:F3}.");
        Assert.True(
            humidCoastEvap < 0.08,
            $"Expected near-zero evaporite potential on humid windward coast, got {humidCoastEvap:F3}.");

        var saltFlatCells = 0;
        for (var y = 18; y <= 26; y++)
        {
            for (var x = 32; x <= 48; x++)
            {
                if (climate.GetBiome(x, y) == BiomeKind.SaltFlat)
                    saltFlatCells++;
            }
        }

        Assert.True(saltFlatCells > 0, "Expected BiomeKind.SaltFlat to activate on the arid endorheic basin floor.");

        // Verify regional cropping preserves all three ore-forming indices cleanly.
        var cropWindow = new GridWindow(30, 16, 22, 14);
        var cropContext = new MapGenerationContext(
            mask,
            new MapGenerationOptions { Seed = 42 },
            new GeometryFactory(),
            randomSeed: 42,
            new RequestedDomain(cropWindow),
            new WorkingDomain(new GridWindow(0, 0, width, height)),
            WorldContextMode.Isolated);
        cropContext.Climate = climate;
        var cropped = cropContext.ToGeneratedMap().Climate;

        Assert.NotNull(cropped);
        Assert.True(cropped!.HasOreFormingIndices);
        Assert.Equal(cropWindow.Width, cropped.Width);
        Assert.Equal(cropWindow.Height, cropped.Height);
        Assert.Equal(climate.GetEvaporitePotential(40, 22), cropped.GetEvaporitePotential(10, 6));
        Assert.Equal(climate.GetChemicalWeathering(40, 22), cropped.GetChemicalWeathering(10, 6));
        Assert.Equal(climate.GetCoastalUpwelling(40, 22), cropped.GetCoastalUpwelling(10, 6));
    }

    [Fact]
    public void CoastalUpwellingIndexPeaksOnSubtropicalWesternShelvesAndVanishesOnEasternShelvesAndDeepOcean()
    {
        const int width = 200;
        const int height = 100;
        const int length = width * height;
        var land = new HashSet<GridPoint>();
        var bed = new double[length];
        var classes = new byte[length];
        var crust = new byte[length];
        var coastal = new byte[length];
        var province = new byte[length];

        // Meridional continent spanning x = 76..124 from ~65 deg N to ~65 deg S, flanked on BOTH west and east
        // by identical 2-cell (~340 km) continental shelves (-160 m) dropping into -3800 m abyssal ocean.
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var idx = y * width + x;
                var inLatBand = y >= 13 && y <= 86;
                if (inLatBand && x >= 76 && x <= 124)
                {
                    land.Add(new GridPoint(x, y));
                    bed[idx] = 120.0;
                    classes[idx] = (byte)TerrainClassKind.InteriorLowland;
                    crust[idx] = (byte)CrustKind.Continental;
                    coastal[idx] = x <= 78 || x >= 122 ? (byte)CoastalZoneKind.PassiveMargin : (byte)CoastalZoneKind.None;
                    province[idx] = (byte)TectonicProvinceKind.CratonPlatform;
                }
                else if (inLatBand && ((x >= 74 && x <= 75) || (x >= 125 && x <= 126)))
                {
                    bed[idx] = -160.0;
                    classes[idx] = (byte)TerrainClassKind.ShelfSea;
                    crust[idx] = (byte)CrustKind.Shelf;
                    coastal[idx] = (byte)CoastalZoneKind.Shelf;
                    province[idx] = (byte)TectonicProvinceKind.PassiveMarginShelf;
                }
                else
                {
                    bed[idx] = -3800.0;
                    classes[idx] = (byte)TerrainClassKind.AbyssalBasin;
                    crust[idx] = (byte)CrustKind.Oceanic;
                    coastal[idx] = (byte)CoastalZoneKind.None;
                    province[idx] = (byte)TectonicProvinceKind.OceanicAbyssal;
                }
            }
        }

        var mask = new MapMask(width, height, land);
        var spatial = MapSpatialContext.Create(width, height, MapSpatialOptions.LegacyDefault());
        var (elevation, waterTopology, waterSurfaces, hydrology) = BuildSyntheticInputs(mask, bed, classes);
        var crustFields = BuildCrustFields(width, height, crust, coastal, province);

        var climate = new ClimateGenerator(42).Generate(
            mask,
            elevation,
            waterTopology,
            waterSurfaces,
            hydrology,
            spatial,
            new ClimateGenerationOptions(),
            crustFields: crustFields);

        // Subtropical rows (~18..30 deg N -> y = 33..39 on 100-row global grid).
        var westSubtropicalShelf = MeanInBox(climate.GetCoastalUpwelling, 74, 75, 33, 39);
        var eastSubtropicalShelf = MeanInBox(climate.GetCoastalUpwelling, 125, 126, 33, 39);
        var highLatWestShelf = MeanInBox(climate.GetCoastalUpwelling, 74, 75, 15, 20);
        var deepAbyssalOcean = MeanInBox(climate.GetCoastalUpwelling, 20, 45, 33, 39);
        var continentalLand = MeanInBox(climate.GetCoastalUpwelling, 82, 118, 33, 39);

        Assert.True(
            westSubtropicalShelf >= 0.65,
            $"Expected strong Ekman upwelling on subtropical western continental shelf (land to east), got {westSubtropicalShelf:F3}.");
        Assert.True(
            eastSubtropicalShelf <= 0.05,
            $"Expected negligible upwelling on subtropical eastern continental shelf (land to west), got {eastSubtropicalShelf:F3}.");
        Assert.True(
            highLatWestShelf <= 0.05,
            $"Expected negligible upwelling on high-latitude westerly shelf, got {highLatWestShelf:F3}.");
        Assert.Equal(0.0, deepAbyssalOcean);
        Assert.Equal(0.0, continentalLand);
    }

    [Fact]
    public void VolcanicBadlandsActivatesOnYoungAridVolcanicCentersAndNotInRainforestsOrAncientTraps()
    {
        const int width = 96;
        const int height = 64;
        const int length = width * height;
        var land = new HashSet<GridPoint>();
        var bed = new double[length];
        var classes = new byte[length];
        var crust = new byte[length];
        var coastal = new byte[length];
        var province = new byte[length];
        var magKind = new byte[length];
        var magIntensity = new double[length];
        var lastVolcAge = Enumerable.Repeat(double.NaN, length).ToArray();

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var idx = y * width + x;
                var isContinent = y >= 14 && y <= 38 && x >= 20 && x <= 74;
                if (!isContinent)
                {
                    bed[idx] = -2400.0;
                    classes[idx] = (byte)TerrainClassKind.Ocean;
                    crust[idx] = (byte)CrustKind.Oceanic;
                    continue;
                }

                land.Add(new GridPoint(x, y));
                crust[idx] = (byte)CrustKind.Continental;
                coastal[idx] = x <= 22 || x >= 72 ? (byte)CoastalZoneKind.PassiveMargin : (byte)CoastalZoneKind.None;

                if (x >= 54 && x <= 60 && y >= 16 && y <= 28)
                {
                    // Eastern mountain barrier creating an arid interior behind it.
                    bed[idx] = 3900.0 - Math.Abs(x - 57) * 650.0;
                    classes[idx] = (byte)TerrainClassKind.Mountain;
                    province[idx] = (byte)TectonicProvinceKind.ActiveCollisionalOrogen;
                }
                else
                {
                    bed[idx] = 350.0;
                    classes[idx] = (byte)(x < 50 && y <= 27 ? TerrainClassKind.DryBasin : TerrainClassKind.InteriorLowland);
                    province[idx] = (byte)TectonicProvinceKind.CratonPlatform;
                }

                // 1. Young active volcanic arc/rift center in the arid rain-shadow interior (x = 34..40, y = 20..24).
                if (x >= 34 && x <= 40 && y >= 20 && y <= 24)
                {
                    magKind[idx] = (byte)MagmatismKind.CalcAlkalineArc;
                    magIntensity[idx] = 0.85;
                    lastVolcAge[idx] = 6.0;
                }
                // 2. Ancient Paleozoic flood basalt in the same arid interior (x = 24..30, y = 20..24) -> too old.
                else if (x >= 24 && x <= 30 && y >= 20 && y <= 24)
                {
                    magKind[idx] = (byte)MagmatismKind.FloodBasaltLip;
                    magIntensity[idx] = 0.85;
                    lastVolcAge[idx] = 240.0;
                }
                // 3. Young active volcanic center right on the wet equatorial east coast (x = 71..74, y = 30..34) -> lush forest covers it.
                else if (x >= 71 && x <= 74 && y >= 30 && y <= 34)
                {
                    bed[idx] = 90.0;
                    magKind[idx] = (byte)MagmatismKind.CalcAlkalineArc;
                    magIntensity[idx] = 0.85;
                    lastVolcAge[idx] = 6.0;
                }
            }
        }

        var mask = new MapMask(width, height, land);
        var spatial = MapSpatialContext.Create(width, height, MapSpatialOptions.LegacyDefault());
        var (elevation, waterTopology, waterSurfaces, hydrology) = BuildSyntheticInputs(mask, bed, classes);
        var crustFields = BuildCrustFields(width, height, crust, coastal, province, magKind, magIntensity, lastVolcAge);

        var first = new ClimateGenerator(42).Generate(
            mask,
            elevation,
            waterTopology,
            waterSurfaces,
            hydrology,
            spatial,
            new ClimateGenerationOptions(),
            crustFields: crustFields);
        var second = new ClimateGenerator(42).Generate(
            mask,
            elevation,
            waterTopology,
            waterSurfaces,
            hydrology,
            spatial,
            new ClimateGenerationOptions(),
            crustFields: crustFields);

        // Strict determinism across all new diagnostic rasters and biomes.
        Assert.Equal(first.BiomeSpan.ToArray(), second.BiomeSpan.ToArray());
        Assert.Equal(first.ChemicalWeatheringSpan.ToArray(), second.ChemicalWeatheringSpan.ToArray());
        Assert.Equal(first.EvaporitePotentialSpan.ToArray(), second.EvaporitePotentialSpan.ToArray());
        Assert.Equal(first.CoastalUpwellingSpan.ToArray(), second.CoastalUpwellingSpan.ToArray());

        var aridYoungVolcCount = CountBiomeInBox(first, BiomeKind.VolcanicBadlands, 34, 40, 20, 24);
        var aridAncientTrapCount = CountBiomeInBox(first, BiomeKind.VolcanicBadlands, 24, 30, 20, 24);
        var wetEquatorialVolcCount = CountBiomeInBox(first, BiomeKind.VolcanicBadlands, 71, 74, 30, 34);

        Assert.True(aridYoungVolcCount > 0, "Expected BiomeKind.VolcanicBadlands on young arid active volcanic center.");
        Assert.Equal(0, aridAncientTrapCount);
        Assert.Equal(0, wetEquatorialVolcCount);
    }

    [Fact]
    public void ClimateJsonWriterDiagnosticModeExportsOreFormingIndicesAndSummaryAggregates()
    {
        var mask = CreateContinentMask(80, 48);
        var session = MapGenerationSession.Create(mask, new MapGenerationOptions { Seed = 42 });
        session.RunUntil(MapDataKeys.Climate);
        var climate = session.Climate!;
        Assert.True(climate.HasOreFormingIndices);

        using var summaryDoc = JsonDocument.Parse(ClimateJsonWriter.Write(climate, new ClimateJsonExportOptions { Mode = ClimateJsonExportMode.Summary }));
        var summaryRoot = summaryDoc.RootElement;
        var summaryBlock = summaryRoot.GetProperty("Summary");
        Assert.True(summaryBlock.TryGetProperty("MaxChemicalWeathering", out _));
        Assert.True(summaryBlock.TryGetProperty("MaxEvaporitePotential", out _));
        Assert.True(summaryBlock.TryGetProperty("MaxCoastalUpwelling", out _));
        Assert.True(summaryBlock.TryGetProperty("HighChemicalWeatheringCellCount", out _));
        Assert.True(summaryBlock.TryGetProperty("HighEvaporitePotentialCellCount", out _));
        Assert.True(summaryBlock.TryGetProperty("HighCoastalUpwellingCellCount", out _));
        Assert.False(summaryRoot.TryGetProperty("ChemicalWeatheringRows", out _));
        Assert.False(summaryRoot.TryGetProperty("EvaporitePotentialRows", out _));
        Assert.False(summaryRoot.TryGetProperty("CoastalUpwellingRows", out _));

        using var diagnosticDoc = JsonDocument.Parse(ClimateJsonWriter.Write(climate, new ClimateJsonExportOptions { Mode = ClimateJsonExportMode.Diagnostic }));
        var diagRoot = diagnosticDoc.RootElement;
        foreach (var field in new[] { "ChemicalWeatheringRows", "EvaporitePotentialRows", "CoastalUpwellingRows" })
        {
            var rows = diagRoot.GetProperty(field);
            Assert.Equal(climate.Height, rows.GetArrayLength());
            foreach (var row in rows.EnumerateArray())
            {
                var decodedWidth = row.GetString()!
                    .Split(',')
                    .Sum(token => int.Parse(token[(token.IndexOf('x') + 1)..], CultureInfo.InvariantCulture));
                Assert.Equal(climate.Width, decodedWidth);
            }
        }
    }

    [Fact]
    public void DetailedHydrologyAndClimateDiagnosticMapsRenderAndWireThroughArtifactWriter()
    {
        var mask = CreateContinentMask(80, 48);
        var options = new MapGenerationOptions { Seed = 42 };
        var session = MapGenerationSession.Create(mask, options);
        session.RunFull();
        var map = session.CurrentMap;

        // Verify all 3 new climate diagnostic render modes produce full-size RGBA images.
        foreach (var mode in new[]
                 {
                     ClimateRenderMode.ChemicalWeathering,
                     ClimateRenderMode.EvaporitePotential,
                     ClimateRenderMode.CoastalUpwelling
                 })
        {
            var rendered = MapImageRenderer.RenderClimate(map, new ClimateRenderOptions { Mode = mode, DrawRivers = false });
            Assert.Equal(mask.Width, rendered.Width);
            Assert.Equal(mask.Height, rendered.Height);
            Assert.Equal(mask.Width * mask.Height * 4, rendered.GetPixelBytes().Length);
        }

        // Verify neutral and ImageSharp alluvial renderers produce bit-identical pixels.
        var alluvialOptions = new HydrologyAlluvialRenderOptions { Scale = 1 };
        var neutralAlluvial = MapImageRenderer.RenderHydrologyAlluvial(map, alluvialOptions);
        using var directAlluvial = MapImageSharpRenderer.RenderHydrologyAlluvial(map, alluvialOptions);
        var roundTripped = directAlluvial.ToRenderedImage();
        Assert.Equal(directAlluvial.Width, neutralAlluvial.Width);
        Assert.Equal(directAlluvial.Height, neutralAlluvial.Height);
        Assert.True(neutralAlluvial.GetPixelBytes().SequenceEqual(roundTripped.GetPixelBytes()));

        // Verify MapGenerationArtifactWriter gates detailed hydrology/climate maps properly.
        var tempRoot = Path.Combine(Path.GetTempPath(), $"mapregionizer-stage5-{Guid.NewGuid():N}");
        try
        {
            var defaultOut = Path.Combine(tempRoot, "default");
            var detailedOut = Path.Combine(tempRoot, "detailed");

            var defaultResult = MapGenerationArtifactWriter.Write(
                map,
                Path.Combine(tempRoot, "mask.png"),
                defaultOut,
                options);
            Assert.Null(defaultResult.Artifacts.HydrologyAlluvialImage);
            Assert.Null(defaultResult.Artifacts.ClimateWeatheringImage);
            Assert.Null(defaultResult.Artifacts.ClimateEvaporiteImage);
            Assert.Null(defaultResult.Artifacts.ClimateUpwellingImage);
            Assert.Equal(false, defaultResult.Summary.Options.DetailedHydrologyClimateMaps);

            var detailedResult = MapGenerationArtifactWriter.Write(
                map,
                Path.Combine(tempRoot, "mask.png"),
                detailedOut,
                options,
                climateJsonMode: ClimateJsonExportMode.Diagnostic,
                renderOptions: new MapArtifactRenderOptions { ExportDetailedHydrologyAndClimateMaps = true });
            Assert.NotNull(detailedResult.Artifacts.HydrologyAlluvialImage);
            Assert.NotNull(detailedResult.Artifacts.ClimateWeatheringImage);
            Assert.NotNull(detailedResult.Artifacts.ClimateEvaporiteImage);
            Assert.NotNull(detailedResult.Artifacts.ClimateUpwellingImage);
            Assert.True(File.Exists(detailedResult.Artifacts.HydrologyAlluvialImage));
            Assert.True(File.Exists(detailedResult.Artifacts.ClimateWeatheringImage));
            Assert.True(File.Exists(detailedResult.Artifacts.ClimateEvaporiteImage));
            Assert.True(File.Exists(detailedResult.Artifacts.ClimateUpwellingImage));
            Assert.Equal(true, detailedResult.Summary.Options.DetailedHydrologyClimateMaps);

            using var riversJson = JsonDocument.Parse(File.ReadAllText(detailedResult.Artifacts.RiversJson!));
            Assert.True(riversJson.RootElement.TryGetProperty("AlluvialDepositionRows", out _));
            using var climateJson = JsonDocument.Parse(File.ReadAllText(detailedResult.Artifacts.ClimateJson!));
            Assert.True(climateJson.RootElement.TryGetProperty("ChemicalWeatheringRows", out _));

            var avifPaths = MapGenerationArtifactWriter.BuildArtifactPaths(
                detailedOut,
                map,
                RenderedImageFormat.Avif,
                exportDetailedHydrologyAndClimateMaps: true);
            Assert.EndsWith(".avif", avifPaths.HydrologyAlluvialImage!, StringComparison.Ordinal);
            Assert.EndsWith(".avif", avifPaths.ClimateWeatheringImage!, StringComparison.Ordinal);
            Assert.EndsWith(".avif", avifPaths.ClimateEvaporiteImage!, StringComparison.Ordinal);
            Assert.EndsWith(".avif", avifPaths.ClimateUpwellingImage!, StringComparison.Ordinal);

            // Auto-enabling rules on MapGenerationRunOptions.
            var runOptions = new MapGenerationRunOptions();
            Assert.False(runOptions.ToRequestOptions().RenderOptions.ExportDetailedHydrologyAndClimateMaps);
            runOptions.ClimateJsonMode = ClimateJsonExportMode.Diagnostic;
            Assert.True(runOptions.ToRequestOptions().RenderOptions.ExportDetailedHydrologyAndClimateMaps);
            runOptions.DetailedHydrologyClimateMaps = false;
            Assert.False(runOptions.ToRequestOptions().RenderOptions.ExportDetailedHydrologyAndClimateMaps);
            runOptions.ClimateJsonMode = ClimateJsonExportMode.Summary;
            runOptions.DetailedHydrologyClimateMaps = null;
            runOptions.Debug = true;
            Assert.True(runOptions.ToRequestOptions().RenderOptions.ExportDetailedHydrologyAndClimateMaps);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    private static MapMask CreateContinentMask(int width, int height)
    {
        var land = new HashSet<GridPoint>();
        var cx = width * 0.5;
        var cy = height * 0.5;
        var rx = width * 0.36;
        var ry = height * 0.36;

        for (var y = 3; y < height - 3; y++)
        {
            for (var x = 3; x < width - 3; x++)
            {
                var nx = (x - cx) / rx;
                var ny = (y - cy) / ry;
                var wobble = Math.Sin(x * 0.14) * 0.12 + Math.Cos(y * 0.17) * 0.10;
                if (nx * nx + ny * ny <= 1.0 + wobble)
                    land.Add(new GridPoint(x, y));
            }
        }

        return new MapMask(width, height, land);
    }

    private static (ElevationMap Elevation, WaterBodyTopology Topology, WaterSurfaceMap Surfaces, HydrologyMap Hydrology) BuildSyntheticInputs(
        MapMask mask,
        double[] bed,
        byte[] classes,
        int[]? basinIds = null,
        IReadOnlyList<DrainageBasin>? basins = null)
    {
        var width = mask.Width;
        var height = mask.Height;
        var length = width * height;
        var waterIds = new int[length];
        var waterKinds = new byte[length];
        var waterSurface = Enumerable.Repeat(double.NaN, length).ToArray();
        var oceanCount = 0;

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var idx = y * width + x;
                if (!mask.IsLand(new GridPoint(x, y)))
                {
                    waterIds[idx] = 1;
                    waterKinds[idx] = (byte)WaterBodyKind.Ocean;
                    waterSurface[idx] = 0.0;
                    oceanCount++;
                }
            }
        }

        var waterSurfaces = new WaterSurfaceMap(width, height, waterSurface, []);
        var waterTopology = new WaterBodyTopology(
            width,
            height,
            waterIds,
            waterKinds,
            [new WaterBodyClassification(new WaterBodyId(1), WaterBodyKind.Ocean, oceanCount, true, oceanCount / (double)length)]);
        var elevation = new ElevationMap(
            width,
            height,
            bed.ToArray(),
            bed.ToArray(),
            new double[length],
            new double[length],
            new double[length],
            classes.ToArray(),
            new double[length],
            new double[length],
            new double[length],
            new double[length],
            bed.ToArray(),
            waterSurface,
            waterSurfaces);
        var hydrology = new HydrologyMap(
            width,
            height,
            bed.Select(v => Math.Max(0.0, v)).ToArray(),
            Enumerable.Repeat(-1, length).ToArray(),
            new double[length],
            basinIds ?? new int[length],
            new byte[length],
            [],
            [],
            [],
            basins ?? []);

        return (elevation, waterTopology, waterSurfaces, hydrology);
    }

    private static CrustFieldMap BuildCrustFields(
        int width,
        int height,
        byte[] crust,
        byte[] coastal,
        byte[] province,
        byte[]? magKind = null,
        double[]? magIntensity = null,
        double[]? lastVolcanismAge = null)
    {
        var length = width * height;
        var nanAges = Enumerable.Repeat(double.NaN, length).ToArray();
        return new CrustFieldMap(
            width,
            height,
            crust,
            coastal,
            nanAges,
            nanAges,
            nanAges,
            nanAges,
            lastVolcanismAge ?? nanAges,
            provinceKind: province,
            magmatismKind: magKind,
            magmatismIntensity: magIntensity);
    }

    private static double MeanInBox(Func<int, int, double> getter, int x0, int x1, int y0, int y1)
    {
        var sum = 0.0;
        var count = 0;
        for (var y = y0; y <= y1; y++)
        {
            for (var x = x0; x <= x1; x++)
            {
                sum += getter(x, y);
                count++;
            }
        }

        return count == 0 ? 0.0 : sum / count;
    }

    private static int CountBiomeInBox(ClimateMap climate, BiomeKind biome, int x0, int x1, int y0, int y1)
    {
        var count = 0;
        for (var y = y0; y <= y1; y++)
        {
            for (var x = x0; x <= x1; x++)
            {
                if (climate.GetBiome(x, y) == biome)
                    count++;
            }
        }

        return count;
    }
}
