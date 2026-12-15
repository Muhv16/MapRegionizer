using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;
using MapRegionizer.Core.Tectonics;
using MapRegionizer.Core.Terrain;

namespace MapRegionizer.Core.Climate;

/// <summary>Generates deterministic temperature, moisture, precipitation, biome, and habitability fields from terrain and hydrology inputs.</summary>
public sealed class ClimateGenerator
{
    private const double DefaultPlanetRadiusKm = 6371.0;
    private const double PrecipitationRateDisplayScale = 1.45;
    private const double OceanSaturationScale = 0.92;
    private const double OceanRechargeRate = 0.72;
    private const double LandEvaporationRateScale = 1.45;
    private const double LandEvapotranspirationRecycling = 0.28;

    private readonly int _seed;

    /// <summary>Initializes a new <see cref="ClimateGenerator"/> with a deterministic seed.</summary>
    /// <param name="seed">Seed used for deterministic physical-scale climate noise.</param>
    public ClimateGenerator(int seed)
    {
        _seed = seed;
    }

    /// <summary>
    /// Computes pre-hydrology temperature, precipitation, moisture, and rain-shadow fields
    /// (without river-corridor feedback) so hydrology runoff, arid transmission loss,
    /// lake outlet balance, and endorheic basins are driven by real climate physics.
    /// </summary>
    internal ClimateRunoffEstimate EstimatePreHydrologyClimate(
        MapMask mask,
        ElevationMap elevation,
        WaterBodyTopology waterBodyTopology,
        WaterSurfaceMap waterSurfaces,
        MapSpatialContext spatialContext,
        ClimateGenerationOptions options,
        IClimateBoundaryContext? boundaryContext = null,
        int worldOriginX = 0,
        int worldOriginY = 0)
    {
        ArgumentNullException.ThrowIfNull(mask);
        ArgumentNullException.ThrowIfNull(elevation);
        ArgumentNullException.ThrowIfNull(waterBodyTopology);
        ArgumentNullException.ThrowIfNull(waterSurfaces);
        ArgumentNullException.ThrowIfNull(spatialContext);
        ArgumentNullException.ThrowIfNull(options);

        var width = elevation.Width;
        var height = elevation.Height;
        var length = width * height;
        var topology = spatialContext.GridTopology;
        var metrics = TerrainSpatialMetrics.Create(width, height, spatialContext, topology);
        var scales = ClimatePhysicalScales.Create(metrics, options);
        BuildHorizontalNeighbors(width, topology, out var leftX, out var rightX);

        var signedLatitudes = BuildSignedLatitudes(spatialContext, height, out var latitudeNormByRow);

        var water = BuildWaterMask(elevation);
        var surfaceElevation = BuildAtmosphericSurfaceElevation(elevation, water);
        var largeWater = BuildLargeWaterMask(elevation, waterBodyTopology, waterSurfaces, metrics, scales);
        var maxWaterDistanceKm = Math.Max(scales.ContinentalityDistanceKm, scales.MonsoonOceanDistanceKm) * 1.15;
        var distanceToLargeWaterKm = ComputeWeightedDistanceKm(largeWater, metrics, leftX, rightX, maxWaterDistanceKm);
        var coastMask = BuildCoastMask(width, height, water, leftX, rightX);
        var distanceToCoastKm = ComputeWeightedDistanceKm(coastMask, metrics, leftX, rightX, scales.MonsoonInteriorRampKm * 1.35);
        var zeroRiverInfluence = new double[length];

        var latitudeNorm = new double[length];
        var meanAnnualTemperature = new double[length];
        var summerTemperature = new double[length];
        var winterTemperature = new double[length];
        var seasonality = new double[length];
        var atmosphericMoisture = new double[length];
        var precipitation = new double[length];
        var moisture = new double[length];
        var rainShadow = new double[length];
        var monsoonInfluence = new double[length];

#pragma warning disable CS0618
        var legacyLatitudeMargin = spatialContext.SpatialReference.LegacyCompatibility == LegacyCompatibilityProfile.None
            ? 0.0
            : options.PolarLatitudeMargin;
#pragma warning restore CS0618

        BuildTemperatureFields(
            elevation,
            water,
            surfaceElevation,
            distanceToLargeWaterKm,
            latitudeNormByRow,
            latitudeNorm,
            meanAnnualTemperature,
            summerTemperature,
            winterTemperature,
            seasonality,
            options,
            scales,
            legacyLatitudeMargin);

        BuildMoistureFields(
            elevation,
            water,
            largeWater,
            surfaceElevation,
            distanceToLargeWaterKm,
            zeroRiverInfluence,
            meanAnnualTemperature,
            signedLatitudes,
            metrics,
            scales,
            leftX,
            rightX,
            atmosphericMoisture,
            precipitation,
            rainShadow,
            options,
            boundaryContext,
            worldOriginX,
            worldOriginY);

        ApplyContinentalityAndMonsoons(
            elevation,
            water,
            largeWater,
            distanceToLargeWaterKm,
            distanceToCoastKm,
            zeroRiverInfluence,
            latitudeNorm,
            meanAnnualTemperature,
            summerTemperature,
            winterTemperature,
            seasonality,
            atmosphericMoisture,
            precipitation,
            moisture,
            rainShadow,
            monsoonInfluence,
            signedLatitudes,
            metrics,
            scales,
            options);

        SmoothClampedField(moisture, metrics, scales.MoistureSmoothSigmaKm, 0.0, 1.0);
        SmoothClampedField(precipitation, metrics, scales.PrecipitationSmoothSigmaKm, 0.0, 1.6);

        var biomeMoisture = new double[length];
        BuildBiomeMoisture(
            elevation,
            water,
            distanceToLargeWaterKm,
            zeroRiverInfluence,
            meanAnnualTemperature,
            precipitation,
            moisture,
            rainShadow,
            biomeMoisture,
            scales);

        return new ClimateRunoffEstimate(precipitation, moisture, biomeMoisture, meanAnnualTemperature, rainShadow);
    }

    /// <summary>Legacy overload using the default cylindrical/equirectangular spatial context.</summary>
    /// <param name="mask">Source land mask whose dimensions must match <paramref name="elevation"/>.</param>
    /// <param name="elevation">Elevation and terrain-class raster.</param>
    /// <param name="waterBodyTopology">Water body classification and identifiers.</param>
    /// <param name="waterSurfaces">Water body surface metadata used to distinguish large water bodies.</param>
    /// <param name="hydrology">Hydrology raster providing river influence and river mouths.</param>
    /// <param name="options">Climate physics and classification parameters.</param>
    /// <returns>The generated <see cref="ClimateMap"/>.</returns>
    public ClimateMap Generate(
        MapMask mask,
        ElevationMap elevation,
        WaterBodyTopology waterBodyTopology,
        WaterSurfaceMap waterSurfaces,
        HydrologyMap hydrology,
        ClimateGenerationOptions options)
    {
        ArgumentNullException.ThrowIfNull(mask);
        return Generate(
            mask,
            elevation,
            waterBodyTopology,
            waterSurfaces,
            hydrology,
            MapSpatialContext.Create(mask.Width, mask.Height, MapSpatialOptions.LegacyDefault()),
            options);
    }

    /// <summary>Generates full climate fields, biome classifications, and habitability/agriculture scores for the given spatial context.</summary>
    /// <param name="mask">Source land mask whose dimensions must match <paramref name="elevation"/>.</param>
    /// <param name="elevation">Elevation and terrain-class raster.</param>
    /// <param name="waterBodyTopology">Water body classification and identifiers.</param>
    /// <param name="waterSurfaces">Water body surface metadata used to distinguish large water bodies.</param>
    /// <param name="hydrology">Hydrology raster providing river influence and river mouths.</param>
    /// <param name="spatialContext">Spatial context supplying row latitudes and grid topology; dimensions must match <paramref name="elevation"/>.</param>
    /// <param name="options">Climate physics and classification parameters.</param>
    /// <param name="boundaryContext">Optional boundary provider supplying upwind moisture, elevation, and water influence for regional windows.</param>
    /// <param name="worldOriginX">World-grid X origin of the window passed to <paramref name="boundaryContext"/>.</param>
    /// <param name="worldOriginY">World-grid Y origin of the window passed to <paramref name="boundaryContext"/>.</param>
    /// <param name="crustFields">Optional tectonic crust/province/magmatism field map used for ore-forming indices and volcanic badlands.</param>
    /// <param name="sedimentaryBasins">Optional genetic sedimentary basin map used for evaporite basin trapping and salt flats.</param>
    /// <returns>The generated <see cref="ClimateMap"/>.</returns>
    public ClimateMap Generate(
        MapMask mask,
        ElevationMap elevation,
        WaterBodyTopology waterBodyTopology,
        WaterSurfaceMap waterSurfaces,
        HydrologyMap hydrology,
        MapSpatialContext spatialContext,
        ClimateGenerationOptions options,
        IClimateBoundaryContext? boundaryContext = null,
        int worldOriginX = 0,
        int worldOriginY = 0,
        CrustFieldMap? crustFields = null,
        SedimentaryBasinMap? sedimentaryBasins = null)
    {
        ArgumentNullException.ThrowIfNull(mask);
        ArgumentNullException.ThrowIfNull(elevation);
        ArgumentNullException.ThrowIfNull(waterBodyTopology);
        ArgumentNullException.ThrowIfNull(waterSurfaces);
        ArgumentNullException.ThrowIfNull(hydrology);
        ArgumentNullException.ThrowIfNull(spatialContext);
        ArgumentNullException.ThrowIfNull(options);

        var width = elevation.Width;
        var height = elevation.Height;
        if (mask.Width != width || mask.Height != height)
            throw new ArgumentException("Mask and elevation dimensions must match.", nameof(mask));
        if (spatialContext.SpatialReference.GridWidth != width || spatialContext.SpatialReference.GridHeight != height)
            throw new ArgumentException("Spatial context dimensions must match elevation dimensions.", nameof(spatialContext));

        var topology = spatialContext.GridTopology;
        var metrics = TerrainSpatialMetrics.Create(width, height, spatialContext, topology);
        var scales = ClimatePhysicalScales.Create(metrics, options);
        BuildHorizontalNeighbors(width, topology, out var leftX, out var rightX);

        var signedLatitudes = BuildSignedLatitudes(spatialContext, height, out var latitudeNormByRow);

        var length = width * height;
        var water = BuildWaterMask(elevation);
        var surfaceElevation = BuildAtmosphericSurfaceElevation(elevation, water);
        var largeWater = BuildLargeWaterMask(elevation, waterBodyTopology, waterSurfaces, metrics, scales);
        var maxWaterDistanceKm = Math.Max(scales.ContinentalityDistanceKm, scales.MonsoonOceanDistanceKm) * 1.15;
        var distanceToLargeWaterKm = ComputeWeightedDistanceKm(largeWater, metrics, leftX, rightX, maxWaterDistanceKm);
        var coastMask = BuildCoastMask(width, height, water, leftX, rightX);
        var distanceToCoastKm = ComputeWeightedDistanceKm(coastMask, metrics, leftX, rightX, scales.MonsoonInteriorRampKm * 1.35);
        var riverInfluence = BuildRiverInfluence(hydrology, metrics, scales, leftX, rightX);

        var latitudeNorm = new double[length];
        var meanAnnualTemperature = new double[length];
        var summerTemperature = new double[length];
        var winterTemperature = new double[length];
        var seasonality = new double[length];
        var atmosphericMoisture = new double[length];
        var precipitation = new double[length];
        var moisture = new double[length];
        var biomeMoisture = new double[length];
        var rainShadow = new double[length];
        var monsoonInfluence = new double[length];
        var riverValleyInfluence = new double[length];
        var wetlandInfluence = new double[length];
        var snowOverlay = new double[length];
        var mountainOverlay = new double[length];
        var iceScore = new double[length];
        var habitability = new double[length];
        var agriculturalPotential = new double[length];
        var climateClasses = new byte[length];
        var biomes = new byte[length];

        // This is the one legacy compatibility read. New spatial profiles
        // deliberately do not consult the deprecated climate-local margin.
#pragma warning disable CS0618
        var legacyLatitudeMargin = spatialContext.SpatialReference.LegacyCompatibility == LegacyCompatibilityProfile.None
            ? 0.0
            : options.PolarLatitudeMargin;
#pragma warning restore CS0618

        BuildTemperatureFields(
            elevation,
            water,
            surfaceElevation,
            distanceToLargeWaterKm,
            latitudeNormByRow,
            latitudeNorm,
            meanAnnualTemperature,
            summerTemperature,
            winterTemperature,
            seasonality,
            options,
            scales,
            legacyLatitudeMargin);

        BuildMoistureFields(
            elevation,
            water,
            largeWater,
            surfaceElevation,
            distanceToLargeWaterKm,
            riverInfluence,
            meanAnnualTemperature,
            signedLatitudes,
            metrics,
            scales,
            leftX,
            rightX,
            atmosphericMoisture,
            precipitation,
            rainShadow,
            options,
            boundaryContext,
            worldOriginX,
            worldOriginY);

        ApplyContinentalityAndMonsoons(
            elevation,
            water,
            largeWater,
            distanceToLargeWaterKm,
            distanceToCoastKm,
            riverInfluence,
            latitudeNorm,
            meanAnnualTemperature,
            summerTemperature,
            winterTemperature,
            seasonality,
            atmosphericMoisture,
            precipitation,
            moisture,
            rainShadow,
            monsoonInfluence,
            signedLatitudes,
            metrics,
            scales,
            options);

        SmoothClampedField(moisture, metrics, scales.MoistureSmoothSigmaKm, 0.0, 1.0);
        SmoothClampedField(precipitation, metrics, scales.PrecipitationSmoothSigmaKm, 0.0, 1.6);

        BuildBiomeMoisture(
            elevation,
            water,
            distanceToLargeWaterKm,
            riverInfluence,
            meanAnnualTemperature,
            precipitation,
            moisture,
            rainShadow,
            biomeMoisture,
            scales);

        BuildOverlayFields(
            elevation,
            water,
            distanceToLargeWaterKm,
            riverInfluence,
            meanAnnualTemperature,
            summerTemperature,
            precipitation,
            biomeMoisture,
            riverValleyInfluence,
            wetlandInfluence,
            snowOverlay,
            mountainOverlay,
            options,
            scales);

        BuildIceScoreField(
            elevation,
            water,
            summerTemperature,
            precipitation,
            snowOverlay,
            iceScore,
            options);

        var oreIndices = ClimateOreIndicesBuilder.Build(
            mask,
            elevation,
            waterBodyTopology,
            hydrology,
            water,
            meanAnnualTemperature,
            summerTemperature,
            winterTemperature,
            precipitation,
            moisture,
            rainShadow,
            monsoonInfluence,
            riverInfluence,
            wetlandInfluence,
            iceScore,
            distanceToCoastKm,
            signedLatitudes,
            metrics,
            leftX,
            rightX,
            scales.PlanetLengthScale,
            crustFields,
            sedimentaryBasins);

        ClassifyClimate(
            elevation,
            water,
            riverInfluence,
            wetlandInfluence,
            snowOverlay,
            mountainOverlay,
            latitudeNorm,
            meanAnnualTemperature,
            summerTemperature,
            winterTemperature,
            seasonality,
            precipitation,
            moisture,
            biomeMoisture,
            monsoonInfluence,
            iceScore,
            oreIndices,
            crustFields,
            sedimentaryBasins,
            habitability,
            agriculturalPotential,
            climateClasses,
            biomes,
            options);

        return new ClimateMap(
            width,
            height,
            latitudeNorm,
            meanAnnualTemperature,
            summerTemperature,
            winterTemperature,
            seasonality,
            atmosphericMoisture,
            precipitation,
            moisture,
            biomeMoisture,
            rainShadow,
            monsoonInfluence,
            riverValleyInfluence,
            wetlandInfluence,
            snowOverlay,
            mountainOverlay,
            iceScore,
            habitability,
            agriculturalPotential,
            climateClasses,
            biomes,
            oreIndices.ChemicalWeathering,
            oreIndices.EvaporitePotential,
            oreIndices.CoastalUpwelling);
    }

    private static double[] BuildSignedLatitudes(MapSpatialContext spatialContext, int rowCount, out double[] latitudeNormByRow)
    {
        var signed = new double[rowCount];
        latitudeNormByRow = new double[rowCount];
        for (var y = 0; y < rowCount; y++)
        {
            var geographic = spatialContext.GridToGeographic(new GridCoordinate(0.5, y + 0.5));
            signed[y] = Math.Clamp(geographic.LatitudeDegrees / 90.0, -1.0, 1.0);
            latitudeNormByRow[y] = Math.Clamp(Math.Abs(signed[y]), 0.0, 1.0);
        }

        return signed;
    }

    private static void BuildHorizontalNeighbors(int width, IGridTopology topology, out int[] leftX, out int[] rightX)
    {
        leftX = new int[width];
        rightX = new int[width];
        for (var x = 0; x < width; x++)
        {
            leftX[x] = topology.TryResolve(new GridPoint(x, 0), -1, 0, out var left) ? left.X : -1;
            rightX[x] = topology.TryResolve(new GridPoint(x, 0), 1, 0, out var right) ? right.X : -1;
        }
    }

    private static bool[] BuildWaterMask(ElevationMap elevation)
    {
        var width = elevation.Width;
        var height = elevation.Height;
        var result = new bool[width * height];
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
                result[row + x] = elevation.HasWaterSurface(x, y);
        }

        return result;
    }

    /// <summary>
    /// Computes the atmospheric surface elevation seen by air parcels: sea level (0 m) on oceans and shelves,
    /// positive lake surface height on elevated inland lakes, and non-negative exposed land elevation on land.
    /// Prevents submarine trenches and continental slopes from generating fictitious oceanic orographic rain.
    /// </summary>
    private static double[] BuildAtmosphericSurfaceElevation(ElevationMap elevation, bool[] water)
    {
        var width = elevation.Width;
        var height = elevation.Height;
        var surface = new double[width * height];
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                if (water[idx])
                {
                    var waterSurface = elevation.GetWaterSurface(x, y);
                    surface[idx] = double.IsFinite(waterSurface) && waterSurface > 0.0 ? waterSurface : 0.0;
                }
                else
                {
                    surface[idx] = Math.Max(0.0, elevation.GetElevation(x, y));
                }
            }
        }

        return surface;
    }

    private static bool[] BuildLargeWaterMask(
        ElevationMap elevation,
        WaterBodyTopology waterBodyTopology,
        WaterSurfaceMap waterSurfaces,
        TerrainSpatialMetrics metrics,
        ClimatePhysicalScales scales)
    {
        var width = elevation.Width;
        var height = elevation.Height;
        var bodyAreaKm2 = new Dictionary<int, double>();

        for (var y = 0; y < height; y++)
        {
            var cellAreaKm2 = metrics.Rows[y].AreaKm2;
            for (var x = 0; x < width; x++)
            {
                if (!elevation.HasWaterSurface(x, y))
                    continue;

                var bodyId = waterBodyTopology.GetWaterBodyId(x, y);
                if (!bodyId.HasValue)
                    continue;

                bodyAreaKm2[bodyId.Value.Value] = bodyAreaKm2.GetValueOrDefault(bodyId.Value.Value) + cellAreaKm2;
            }
        }

        var result = new bool[width * height];
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                if (!elevation.HasWaterSurface(x, y))
                    continue;

                var kind = waterBodyTopology.GetKind(x, y);
                var bodyId = waterBodyTopology.GetWaterBodyId(x, y);
                var body = bodyId.HasValue ? waterSurfaces.GetBodySurface(bodyId.Value) : null;
                var areaKm2 = bodyId.HasValue ? bodyAreaKm2.GetValueOrDefault(bodyId.Value.Value) : 0.0;
                var isLargeBody = body is not null &&
                    (body.Kind is WaterBodyKind.Ocean or WaterBodyKind.OceanSea or WaterBodyKind.InlandSea ||
                     areaKm2 >= scales.LargeLakeMinAreaKm2);
                var isLargeKind = kind.HasValue && kind.Value is WaterBodyKind.Ocean or WaterBodyKind.OceanSea or WaterBodyKind.InlandSea;
                result[row + x] = isLargeKind || isLargeBody;
            }
        }

        return result;
    }

    private static bool[] BuildCoastMask(int width, int height, bool[] water, int[] leftX, int[] rightX)
    {
        var coast = new bool[water.Length];
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            var upRow = (y - 1) * width;
            var downRow = (y + 1) * width;
            for (var x = 0; x < width; x++)
            {
                var index = row + x;
                if (water[index])
                    continue;

                var lx = leftX[x];
                var rx = rightX[x];
                if ((lx >= 0 && water[row + lx]) ||
                    (rx >= 0 && water[row + rx]) ||
                    (y > 0 && water[upRow + x]) ||
                    (y + 1 < height && water[downRow + x]))
                {
                    coast[index] = true;
                }
            }
        }

        return coast;
    }

    /// <summary>
    /// Fast, topology-aware physical-kilometer multi-source Dijkstra that seeds only frontier source cells
    /// (skipping interior ocean cells whose neighbors are all already zero-distance sources).
    /// </summary>
    private static double[] ComputeWeightedDistanceKm(
        bool[] sources,
        TerrainSpatialMetrics metrics,
        int[] leftX,
        int[] rightX,
        double maxDistanceKm)
    {
        var width = metrics.Width;
        var height = metrics.Height;
        var length = width * height;
        var rows = metrics.Rows;
        var distance = new double[length];
        Array.Fill(distance, double.PositiveInfinity);

        var queue = new PriorityQueue<int, double>();
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            var upRow = (y - 1) * width;
            var downRow = (y + 1) * width;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                if (!sources[idx])
                    continue;

                distance[idx] = 0.0;

                var lx = leftX[x];
                var rx = rightX[x];
                var touchesNonSource =
                    (lx >= 0 && !sources[row + lx]) ||
                    (rx >= 0 && !sources[row + rx]) ||
                    (y > 0 && (!sources[upRow + x] || (lx >= 0 && !sources[upRow + lx]) || (rx >= 0 && !sources[upRow + rx]))) ||
                    (y + 1 < height && (!sources[downRow + x] || (lx >= 0 && !sources[downRow + lx]) || (rx >= 0 && !sources[downRow + rx])));

                if (touchesNonSource)
                    queue.Enqueue(idx, 0.0);
            }
        }

        while (queue.Count > 0)
        {
            queue.TryDequeue(out var currentIdx, out var curDist);
            if (curDist > distance[currentIdx] + 1e-9)
                continue;

            var cy = currentIdx / width;
            var cx = currentIdx - cy * width;
            var row = cy * width;
            var stepX = rows[cy].StepXKm;
            var lx = leftX[cx];
            var rx = rightX[cx];

            if (lx >= 0)
                TryRelaxDistance(row + lx, curDist + stepX, maxDistanceKm, distance, queue);
            if (rx >= 0)
                TryRelaxDistance(row + rx, curDist + stepX, maxDistanceKm, distance, queue);

            if (cy > 0)
            {
                var ny = cy - 1;
                var nRow = ny * width;
                var dyKm = 0.5 * (rows[cy].StepYKm + rows[ny].StepYKm);
                var dxKm = 0.5 * (stepX + rows[ny].StepXKm);
                var diagKm = Math.Sqrt(dxKm * dxKm + dyKm * dyKm);

                TryRelaxDistance(nRow + cx, curDist + dyKm, maxDistanceKm, distance, queue);
                if (lx >= 0)
                    TryRelaxDistance(nRow + lx, curDist + diagKm, maxDistanceKm, distance, queue);
                if (rx >= 0)
                    TryRelaxDistance(nRow + rx, curDist + diagKm, maxDistanceKm, distance, queue);
            }

            if (cy + 1 < height)
            {
                var ny = cy + 1;
                var nRow = ny * width;
                var dyKm = 0.5 * (rows[cy].StepYKm + rows[ny].StepYKm);
                var dxKm = 0.5 * (stepX + rows[ny].StepXKm);
                var diagKm = Math.Sqrt(dxKm * dxKm + dyKm * dyKm);

                TryRelaxDistance(nRow + cx, curDist + dyKm, maxDistanceKm, distance, queue);
                if (lx >= 0)
                    TryRelaxDistance(nRow + lx, curDist + diagKm, maxDistanceKm, distance, queue);
                if (rx >= 0)
                    TryRelaxDistance(nRow + rx, curDist + diagKm, maxDistanceKm, distance, queue);
            }
        }

        return distance;
    }

    private static void TryRelaxDistance(
        int neighborIdx,
        double nextDist,
        double maxDistanceKm,
        double[] distance,
        PriorityQueue<int, double> queue)
    {
        if (nextDist > maxDistanceKm || nextDist >= distance[neighborIdx] - 1e-9)
            return;

        distance[neighborIdx] = nextDist;
        queue.Enqueue(neighborIdx, nextDist);
    }

    private static double[] BuildRiverInfluence(
        HydrologyMap hydrology,
        TerrainSpatialMetrics metrics,
        ClimatePhysicalScales scales,
        int[] leftX,
        int[] rightX)
    {
        var width = hydrology.Width;
        var height = hydrology.Height;
        var length = width * height;
        var result = new double[length];
        var rows = metrics.Rows;

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            var areaScale = rows[y].AreaKm2 / 1000.0;
            for (var x = 0; x < width; x++)
            {
                if (!hydrology.IsRiverCell(x, y))
                    continue;

                // Convert cell-based accumulation to physical km^2-equivalent drainage so river
                // greening strength is consistent across resolutions.
                var accumulation = hydrology.GetFlowAccumulation(x, y) * Math.Max(0.05, areaScale);
                result[row + x] = Math.Clamp(Math.Log10(accumulation + 1.0) / 3.35, 0.18, 1.0);
            }
        }

        foreach (var mouth in hydrology.Mouths)
        {
            var mouthStrength = mouth.Kind is RiverMouthKind.Delta or RiverMouthKind.MarshDelta or RiverMouthKind.InlandDelta ? 0.95 : 0.55;
            AddInfluenceKm(result, mouth.Cell, mouthStrength, scales.MouthInfluenceRadiusKm, metrics);
        }

        // Physical-kilometer exponential corridor propagation (max-priority Dijkstra).
        var queue = new PriorityQueue<int, double>();
        for (var i = 0; i < length; i++)
        {
            if (result[i] > 0.04)
                queue.Enqueue(i, -result[i]);
        }

        var invDecayKm = 1.0 / Math.Max(1.0, scales.RiverInfluenceDecayKm);
        while (queue.Count > 0)
        {
            queue.TryDequeue(out var currentIdx, out var negValue);
            var currentVal = -negValue;
            if (currentVal < result[currentIdx] - 1e-6 || currentVal <= 0.05)
                continue;

            var cy = currentIdx / width;
            var cx = currentIdx - cy * width;
            var row = cy * width;
            var stepX = rows[cy].StepXKm;
            var lx = leftX[cx];
            var rx = rightX[cx];

            var decayX = Math.Exp(-stepX * invDecayKm);
            if (lx >= 0)
                TryRelaxRiverInfluence(row + lx, currentVal * decayX, result, queue);
            if (rx >= 0)
                TryRelaxRiverInfluence(row + rx, currentVal * decayX, result, queue);

            if (cy > 0)
            {
                var ny = cy - 1;
                var nRow = ny * width;
                var dyKm = 0.5 * (rows[cy].StepYKm + rows[ny].StepYKm);
                var dxKm = 0.5 * (stepX + rows[ny].StepXKm);
                var decayY = Math.Exp(-dyKm * invDecayKm);
                var decayDiag = Math.Exp(-Math.Sqrt(dxKm * dxKm + dyKm * dyKm) * invDecayKm);

                TryRelaxRiverInfluence(nRow + cx, currentVal * decayY, result, queue);
                if (lx >= 0)
                    TryRelaxRiverInfluence(nRow + lx, currentVal * decayDiag, result, queue);
                if (rx >= 0)
                    TryRelaxRiverInfluence(nRow + rx, currentVal * decayDiag, result, queue);
            }

            if (cy + 1 < height)
            {
                var ny = cy + 1;
                var nRow = ny * width;
                var dyKm = 0.5 * (rows[cy].StepYKm + rows[ny].StepYKm);
                var dxKm = 0.5 * (stepX + rows[ny].StepXKm);
                var decayY = Math.Exp(-dyKm * invDecayKm);
                var decayDiag = Math.Exp(-Math.Sqrt(dxKm * dxKm + dyKm * dyKm) * invDecayKm);

                TryRelaxRiverInfluence(nRow + cx, currentVal * decayY, result, queue);
                if (lx >= 0)
                    TryRelaxRiverInfluence(nRow + lx, currentVal * decayDiag, result, queue);
                if (rx >= 0)
                    TryRelaxRiverInfluence(nRow + rx, currentVal * decayDiag, result, queue);
            }
        }

        return result;
    }

    private static void TryRelaxRiverInfluence(
        int neighborIdx,
        double candidate,
        double[] field,
        PriorityQueue<int, double> queue)
    {
        if (candidate <= 0.04 || candidate <= field[neighborIdx] + 1e-4)
            return;

        field[neighborIdx] = candidate;
        queue.Enqueue(neighborIdx, -candidate);
    }

    private static void AddInfluenceKm(
        double[] field,
        GridPoint center,
        double value,
        double radiusKm,
        TerrainSpatialMetrics metrics)
    {
        if (radiusKm <= 0.0)
            return;

        var width = metrics.Width;
        var height = metrics.Height;
        var topology = metrics.Topology;
        var radiusY = metrics.KmToCellsY(radiusKm, center.Y);
        var radiusX = metrics.KmToCellsX(center.Y, radiusKm);
        var centerRow = metrics.Rows[Math.Clamp(center.Y, 0, height - 1)];

        for (var dy = -radiusY; dy <= radiusY; dy++)
        {
            var y = center.Y + dy;
            if (y < 0 || y >= height)
                continue;

            var dyKm = dy * centerRow.StepYKm;
            var rowStepXKm = metrics.Rows[y].StepXKm;
            for (var dx = -radiusX; dx <= radiusX; dx++)
            {
                var dxKm = dx * rowStepXKm;
                var distKm = Math.Sqrt(dxKm * dxKm + dyKm * dyKm);
                if (distKm > radiusKm)
                    continue;

                if (!topology.TryResolve(center, dx, dy, out var point))
                    continue;

                var index = point.Y * width + point.X;
                var falloff = Math.Clamp(1.0 - distKm / (radiusKm + Math.Max(1.0, metrics.MeanCellKm)), 0.0, 1.0);
                field[index] = Math.Max(field[index], value * falloff);
            }
        }
    }

    private static void BuildTemperatureFields(
        ElevationMap elevation,
        bool[] water,
        double[] surfaceElevation,
        double[] distanceToLargeWaterKm,
        double[] latitudeNormByRow,
        double[] latitudeNorm,
        double[] meanAnnualTemperature,
        double[] summerTemperature,
        double[] winterTemperature,
        double[] seasonality,
        ClimateGenerationOptions options,
        ClimatePhysicalScales scales,
        double legacyLatitudeMargin)
    {
        var width = elevation.Width;
        var height = elevation.Height;
        // Geographic latitude is supplied by SpatialContext. The deprecated
        // margin remains only as a compatibility scaling for legacy defaults;
        // new spatial configurations use their declared latitude coverage.
        var maxLatitudeNorm = 1.0 - legacyLatitudeMargin;

        for (var y = 0; y < height; y++)
        {
            var rowLatitude = Math.Clamp(latitudeNormByRow[y] * maxLatitudeNorm, 0.0, 1.0);
            var latitudeCooling = Math.Pow(rowLatitude, options.LatitudeCurveExponent) * options.PoleCoolingCelsius;
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var index = row + x;
                var terrainClass = elevation.GetTerrainClass(x, y);
                var continentalityRaw = NormalizeDistanceKm(distanceToLargeWaterKm[index], scales.ContinentalityDistanceKm);
                var continentality = Math.Pow(continentalityRaw, 1.35);
                var temp = options.EquatorTemperatureCelsius - latitudeCooling;
                var exposedElevation = surfaceElevation[index];
                temp -= exposedElevation * options.LapseRateCelsiusPerMeter;
                temp += GetTerrainTemperatureModifier(terrainClass);

                if (water[index])
                {
                    var waterRefTemp = options.EquatorTemperatureCelsius - latitudeCooling * 0.75 - exposedElevation * options.LapseRateCelsiusPerMeter;
                    temp = temp * 0.86 + waterRefTemp * 0.14;
                }

                var localSeasonality = options.BaseSeasonalityCelsius +
                    rowLatitude * options.LatitudeSeasonalityCelsius +
                    continentality * options.ContinentalSeasonalityCelsius;
                if (water[index])
                    localSeasonality *= 0.38;

                latitudeNorm[index] = rowLatitude;
                seasonality[index] = localSeasonality;
                meanAnnualTemperature[index] = temp;
                summerTemperature[index] = temp + localSeasonality * 0.5 + continentality * options.ContinentalSummerBoostCelsius;
                winterTemperature[index] = temp - localSeasonality * 0.5 - continentality * options.ContinentalWinterPenaltyCelsius;
            }
        }
    }

    private static double GetTerrainTemperatureModifier(TerrainClassKind terrainClass) => terrainClass switch
    {
        TerrainClassKind.Mountain => -1.8,
        TerrainClassKind.Highland => -0.7,
        TerrainClassKind.DryBasin => 1.0,
        TerrainClassKind.DesertPlateauCandidate => 1.4,
        TerrainClassKind.SedimentaryBasin => 0.4,
        TerrainClassKind.CoastalPlain => 0.25,
        TerrainClassKind.AlluvialPlain => 0.15,
        _ => 0
    };

    private void BuildMoistureFields(
        ElevationMap elevation,
        bool[] water,
        bool[] largeWater,
        double[] surfaceElevation,
        double[] distanceToLargeWaterKm,
        double[] riverInfluence,
        double[] meanAnnualTemperature,
        double[] signedLatitudes,
        TerrainSpatialMetrics metrics,
        ClimatePhysicalScales scales,
        int[] leftX,
        int[] rightX,
        double[] atmosphericMoisture,
        double[] precipitation,
        double[] rainShadow,
        ClimateGenerationOptions options,
        IClimateBoundaryContext? boundaryContext,
        int worldOriginX,
        int worldOriginY)
    {
        var width = elevation.Width;
        var height = elevation.Height;
        var length = width * height;
        var isCylindricalX = metrics.Topology is CylindricalXTopology;

        // Precompute smooth planetary wind-belt weights and zonal vertical-motion factors per row.
        var wEastToWest = new double[height];
        var wWestToEast = new double[height];
        var meridionalDrift = new double[height];
        var beltPrecipFactor = new double[height];
        var subtropicalSink = new double[height];
        var boundaryLatDegrees = new double[height];

        for (var y = 0; y < height; y++)
        {
            var latDeg = signedLatitudes[y] * 90.0;
            boundaryLatDegrees[y] = latDeg;
            ComputeWindBeltParameters(
                latDeg,
                out wEastToWest[y],
                out wWestToEast[y],
                out meridionalDrift[y],
                out var itcz,
                out var subtropicalSubsidence,
                out var stormtrack);
            beltPrecipFactor[y] = Math.Clamp(1.0 + itcz * 0.56 - subtropicalSubsidence * 0.52 + stormtrack * 0.58, 0.34, 1.75);
            subtropicalSink[y] = subtropicalSubsidence;
        }

        // Precompute per-cell local evaporation rate and mountain enhancement once across both passes/directions.
        var localEvapRate = new double[length];
        var localExtraSink = new double[length];
        var mountainFactor = new double[length];
        var temperatureFactor = new double[length];
        var terrainDryness = new double[length];
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            var rowSubtropSink = subtropicalSink[y] * 0.24;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                ComputeLocalMoistureExchange(
                    idx,
                    water,
                    largeWater,
                    distanceToLargeWaterKm,
                    riverInfluence,
                    meanAnnualTemperature,
                    options,
                    scales,
                    out localEvapRate[idx],
                    out var waterRechargeRate);
                localExtraSink[idx] = water[idx] ? waterRechargeRate : rowSubtropSink;

                var terrainClass = elevation.GetTerrainClass(x, y);
                var mFactor = terrainClass == TerrainClassKind.Mountain ? 0.38 :
                    terrainClass == TerrainClassKind.Highland ? 0.18 : 0.0;
                mFactor += elevation.GetRidgeContinuity(x, y) * 0.32 + elevation.GetFoothillInfluence(x, y) * 0.16;
                mountainFactor[idx] = mFactor;
                // Gentle condensation efficiency curve (vapor supply already scales with temperature via warmth).
                temperatureFactor[idx] = Math.Clamp((meanAnnualTemperature[idx] + 22.0) / 48.0, 0.26, 1.12);
                terrainDryness[idx] = water[idx] ? 0.0 : GetTerrainDryness(terrainClass);
            }
        }

        // Per-direction working buffers. Running 2 passes yields:
        // (1) exact periodic continuation across the X=0/W seam on CylindricalXTopology,
        // (2) symmetric north/south meridional moisture exchange in Pass 1 for both hemispheres,
        // (3) seamless C1 blending across subtropical (30 deg) and subpolar (60 deg) transitions.
        var outE2W = new double[length];
        var moistE2W = new double[length];
        var precipE2W = new double[length];
        var shadowE2W = new double[length];

        var outW2E = new double[length];
        var moistW2E = new double[length];
        var precipW2E = new double[length];
        var shadowW2E = new double[length];

        var blendedOutgoing = new double[length];

        // Light physical-km lateral diffusion of rain shadows and atmospheric moisture prevents
        // 1-row horizontal streaks behind sharp coastal promontories and isolated mountain peaks.
        var kLoss = -Math.Log(Math.Clamp(options.MoistureRetention, 0.05, 0.995)) * 0.55;
        var invRefStepKm = 1.0 / Math.Max(1.0, scales.AdvectionReferenceStepKm);

        for (var pass = 0; pass < 2; pass++)
        {
            var useMeridional = pass > 0;
            for (var y = 0; y < height; y++)
            {
                var wE = wEastToWest[y];
                var wW = wWestToEast[y];
                var row = y * width;
                var stepKm = Math.Max(1.0, metrics.Rows[y].StepXKm);
                var dTau = stepKm * invRefStepKm;
                var latDeg = boundaryLatDegrees[y];
                var beltFactor = beltPrecipFactor[y];
                var drift = meridionalDrift[y];
                var vertY = Math.Clamp(y - Math.Sign(drift), 0, height - 1);
                var vertRow = vertY * width;
                var upRow = Math.Max(0, y - 1) * width;
                var downRow = Math.Min(height - 1, y + 1) * width;
                var meridionalRate = useMeridional ? Math.Abs(drift) * 0.45 : 0.0;
                var lateralEddyRate = useMeridional ? 0.55 : 0.0;

                if (wE > 1e-6)
                {
                    AdvectRow(
                        y,
                        row,
                        vertRow,
                        upRow,
                        downRow,
                        width,
                        step: -1,
                        pass,
                        isCylindricalX,
                        stepKm,
                        dTau,
                        kLoss,
                        beltFactor,
                        meridionalRate,
                        lateralEddyRate,
                        latDeg,
                        leftX,
                        rightX,
                        water,
                        largeWater,
                        surfaceElevation,
                        localEvapRate,
                        localExtraSink,
                        mountainFactor,
                        temperatureFactor,
                        terrainDryness,
                        blendedOutgoing,
                        outE2W,
                        moistE2W,
                        precipE2W,
                        shadowE2W,
                        options,
                        scales,
                        boundaryContext,
                        worldOriginX,
                        worldOriginY);
                }

                if (wW > 1e-6)
                {
                    AdvectRow(
                        y,
                        row,
                        vertRow,
                        upRow,
                        downRow,
                        width,
                        step: 1,
                        pass,
                        isCylindricalX,
                        stepKm,
                        dTau,
                        kLoss,
                        beltFactor,
                        meridionalRate,
                        lateralEddyRate,
                        latDeg,
                        leftX,
                        rightX,
                        water,
                        largeWater,
                        surfaceElevation,
                        localEvapRate,
                        localExtraSink,
                        mountainFactor,
                        temperatureFactor,
                        terrainDryness,
                        blendedOutgoing,
                        outW2E,
                        moistW2E,
                        precipW2E,
                        shadowW2E,
                        options,
                        scales,
                        boundaryContext,
                        worldOriginX,
                        worldOriginY);
                }
            }

            if (pass == 0)
            {
                for (var y = 0; y < height; y++)
                {
                    var wE = wEastToWest[y];
                    var wW = wWestToEast[y];
                    var row = y * width;
                    for (var x = 0; x < width; x++)
                    {
                        var idx = row + x;
                        blendedOutgoing[idx] = outE2W[idx] * wE + outW2E[idx] * wW;
                    }
                }

                // Light physical-km lateral mixing of pass-0 outgoing moisture removes isolated 1-row streaks.
                SmoothClampedField(blendedOutgoing, metrics, scales.PrecipitationSmoothSigmaKm * 1.15, 0.0, 1.5);
            }
            else
            {
                for (var y = 0; y < height; y++)
                {
                    var wE = wEastToWest[y];
                    var wW = wWestToEast[y];
                    var row = y * width;
                    for (var x = 0; x < width; x++)
                    {
                        var idx = row + x;
                        atmosphericMoisture[idx] = Math.Clamp(moistE2W[idx] * wE + moistW2E[idx] * wW, 0.0, 1.8);
                        precipitation[idx] = Math.Clamp(precipE2W[idx] * wE + precipW2E[idx] * wW, 0.0, 1.4);
                        rainShadow[idx] = Math.Clamp(shadowE2W[idx] * wE + shadowW2E[idx] * wW, 0.0, 1.0);
                    }
                }
            }
        }

        SmoothClampedField(rainShadow, metrics, scales.MoistureSmoothSigmaKm * 0.95, 0.0, 1.0);
        SmoothClampedField(atmosphericMoisture, metrics, scales.PrecipitationSmoothSigmaKm * 0.90, 0.0, 1.8);
        AddPhysicalClimateNoise(precipitation, metrics, scales, amplitude: 0.032);
    }

    private static void AdvectRow(
        int y,
        int row,
        int vertRow,
        int upRow,
        int downRow,
        int width,
        int step,
        int pass,
        bool isCylindricalX,
        double stepKm,
        double dTau,
        double kLoss,
        double beltFactor,
        double meridionalRate,
        double lateralEddyRate,
        double latitudeDegrees,
        int[] leftX,
        int[] rightX,
        bool[] water,
        bool[] largeWater,
        double[] surfaceElevation,
        double[] localEvapRate,
        double[] localExtraSink,
        double[] mountainFactor,
        double[] temperatureFactor,
        double[] terrainDryness,
        double[] meridionalSource,
        double[] outgoing,
        double[] atmosphericMoisture,
        double[] precipitation,
        double[] rainShadow,
        ClimateGenerationOptions options,
        ClimatePhysicalScales scales,
        IClimateBoundaryContext? boundaryContext,
        int worldOriginX,
        int worldOriginY)
    {
        var start = step > 0 ? 0 : width - 1;
        var end = step > 0 ? width : -1;
        var boundaryX = step > 0 ? worldOriginX - 1 : worldOriginX + width;

        double previous;
        double prevShadow;
        if (pass > 0 && isCylindricalX)
        {
            var wrapIdx = row + (step > 0 ? width - 1 : 0);
            previous = outgoing[wrapIdx];
            prevShadow = rainShadow[wrapIdx];
        }
        else
        {
            previous = boundaryContext?.GetIncomingMoisture(boundaryX, worldOriginY + y, latitudeDegrees) ?? 0.0;
            if (!double.IsFinite(previous) || previous < 0.0)
                throw new ArgumentException("Climate boundary returned a non-finite or negative incoming moisture value.", nameof(boundaryContext));
            prevShadow = 0.0;
        }

        var landShadowDecay = Math.Exp(-stepKm / scales.RainShadowDecayKm);
        var oceanShadowDecay = Math.Exp(-stepKm / scales.OceanRainShadowDecayKm);
        var upwindTable = step > 0 ? leftX : rightX;
        var sweepCount = pass == 0 && isCylindricalX ? 2 : 1;

        for (var sweep = 0; sweep < sweepCount; sweep++)
        {
            for (var x = start; x != end; x += step)
            {
                var idx = row + x;
                var upwindX = upwindTable[x];
                var hasUpwindCell = upwindX >= 0;
                var externalWater = false;
                var upwindSurface = surfaceElevation[idx];

                if (hasUpwindCell)
                {
                    upwindSurface = surfaceElevation[row + upwindX];
                }
                else if (boundaryContext is not null)
                {
                    var externalX = worldOriginX + x - step;
                    var externalY = worldOriginY + y;
                    externalWater = boundaryContext.GetExternalWaterInfluence(externalX, externalY);
                    var externalElevation = boundaryContext.GetExternalElevation(externalX, externalY);
                    if (!double.IsFinite(externalElevation))
                        externalElevation = 0.0;
                    upwindSurface = externalWater ? 0.0 : Math.Max(0.0, externalElevation);
                }

                var mIn = previous + (externalWater ? options.OceanEvaporation * 0.18 : 0.0);
                var kRain = options.BaseRainfallEfficiency * temperatureFactor[idx] * beltFactor;
                // On land, partial evapotranspiration recycling slows net atmospheric depletion;
                // over water, fast marine boundary-layer recharge drives air toward saturation.
                var kRainNet = water[idx] ? kRain : kRain * (1.0 - LandEvapotranspirationRecycling);
                var kTotal = kLoss + kRainNet + localExtraSink[idx] + meridionalRate + lateralEddyRate;
                var lateralAvg = lateralEddyRate > 0.0
                    ? 0.5 * (meridionalSource[upRow + x] + meridionalSource[downRow + x])
                    : 0.0;
                var eTotal = localEvapRate[idx] +
                    (meridionalRate > 0.0 ? meridionalRate * meridionalSource[vertRow + x] : 0.0) +
                    lateralEddyRate * lateralAvg;

                // Exact exponential integrator of dM/dtau = eTotal - kTotal * M over dTau.
                // Yields strictly resolution-invariant equilibrium and penetration distance across grid sizes.
                var u = kTotal * dTau;
                double mOut;
                double mAvg;
                if (u <= 1e-4)
                {
                    var avgFactor = 1.0 - 0.5 * u + (u * u) / 6.0;
                    mOut = mIn * (1.0 - u + 0.5 * u * u) + eTotal * dTau * avgFactor;
                    mAvg = mIn * avgFactor + eTotal * dTau * 0.5;
                }
                else
                {
                    var alpha = Math.Exp(-u);
                    var mEq = eTotal / kTotal;
                    mOut = mIn * alpha + mEq * (1.0 - alpha);
                    mAvg = mEq + (mIn - mEq) * ((1.0 - alpha) / u);
                }

                mAvg = Math.Max(0.0, mAvg);
                mOut = Math.Max(0.0, mOut);

                var dz = surfaceElevation[idx] - upwindSurface;
                var mFactor = mountainFactor[idx];

                var orographicRain = 0.0;
                if (dz > 0.0)
                {
                    var oroStrengthEff = options.OrographicStrength * (1.0 + 0.55 * mFactor);
                    var oroRemovalFraction = 1.0 - Math.Exp(-(dz / 1800.0) * oroStrengthEff);
                    var slopeMPerKm = dz / Math.Max(8.0, stepKm);
                    orographicRain = mAvg * Math.Tanh((slopeMPerKm / 14.0) * oroStrengthEff) * 0.78;
                    mOut *= 1.0 - oroRemovalFraction * 0.85;
                }

                var descentDrying = 0.0;
                if (dz < 0.0)
                {
                    var descentMeters = -dz;
                    descentDrying = (descentMeters / 1650.0) * options.DescentDrying * (1.0 + 0.50 * mFactor);
                    mOut *= Math.Exp(-descentDrying * 0.45);
                }

                var shadowDecay = largeWater[idx] ? oceanShadowDecay : landShadowDecay;
                var terrainShadow = terrainDryness[idx] * 0.30 * (1.0 - shadowDecay);
                var shadow = Math.Clamp(prevShadow * shadowDecay + descentDrying + terrainShadow, 0.0, 1.0);

                var baseRain = kRain * mAvg * PrecipitationRateDisplayScale;
                var rain = Math.Clamp((baseRain + orographicRain) * (1.0 - shadow * 0.42), 0.0, 1.4);

                atmosphericMoisture[idx] = Math.Clamp(mAvg, 0.0, 1.8);
                precipitation[idx] = rain;
                rainShadow[idx] = shadow;
                outgoing[idx] = Math.Clamp(mOut, 0.0, 1.5);
                previous = outgoing[idx];
                prevShadow = shadow;
            }
        }
    }

    private static void ComputeLocalMoistureExchange(
        int index,
        bool[] water,
        bool[] largeWater,
        double[] distanceToLargeWaterKm,
        double[] riverInfluence,
        double[] meanAnnualTemperature,
        ClimateGenerationOptions options,
        ClimatePhysicalScales scales,
        out double evapRate,
        out double waterRechargeRate)
    {
        var warmth = Math.Clamp((meanAnnualTemperature[index] + 8.0) / 38.0, 0.08, 1.18);
        var vaporWarmth = Math.Pow(warmth, 0.72);
        if (largeWater[index])
        {
            var saturation = Math.Clamp(options.OceanEvaporation * vaporWarmth * OceanSaturationScale, 0.0, 1.55);
            waterRechargeRate = OceanRechargeRate;
            evapRate = saturation * (OceanRechargeRate + 0.32);
            return;
        }

        if (water[index])
        {
            var saturation = Math.Clamp(options.LakeEvaporation * vaporWarmth * OceanSaturationScale, 0.0, 1.15);
            waterRechargeRate = OceanRechargeRate * 0.55;
            evapRate = saturation * (waterRechargeRate + 0.25);
            return;
        }

        waterRechargeRate = 0.0;
        var coastalEvaporation = Math.Max(0.0, 1.0 - distanceToLargeWaterKm[index] / scales.CoastalEvaporationKm) * 0.095;
        evapRate = (options.LandEvapotranspiration + riverInfluence[index] * 0.08 + coastalEvaporation) * vaporWarmth * LandEvaporationRateScale;
    }

    private static double GetTerrainDryness(TerrainClassKind terrainClass) => terrainClass switch
    {
        TerrainClassKind.DryBasin => 0.55,
        TerrainClassKind.DesertPlateauCandidate => 0.62,
        TerrainClassKind.Mountain => 0.20,
        TerrainClassKind.Highland => 0.14,
        _ => 0
    };

    private static void ApplyContinentalityAndMonsoons(
        ElevationMap elevation,
        bool[] water,
        bool[] largeWater,
        double[] distanceToLargeWaterKm,
        double[] distanceToCoastKm,
        double[] riverInfluence,
        double[] latitudeNorm,
        double[] meanAnnualTemperature,
        double[] summerTemperature,
        double[] winterTemperature,
        double[] seasonality,
        double[] atmosphericMoisture,
        double[] precipitation,
        double[] moisture,
        double[] rainShadow,
        double[] monsoonInfluence,
        double[] signedLatitudes,
        TerrainSpatialMetrics metrics,
        ClimatePhysicalScales scales,
        ClimateGenerationOptions options)
    {
        var width = elevation.Width;
        var height = elevation.Height;

        // First compute raw monsoon exposure on land, then smooth laterally in physical km so
        // 1-pixel coastal indentations do not cast horizontal streaks into continental interiors.
        for (var y = 0; y < height; y++)
        {
            var signedLatitude = signedLatitudes[y] * 90.0;
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var index = row + x;
                if (water[index])
                {
                    monsoonInfluence[index] = 0.0;
                    continue;
                }

                var tropicalBand = Math.Clamp((0.62 - latitudeNorm[index]) / 0.28, 0.0, 1.0);
                var warmOceanNearby = Math.Max(0.0, 1.0 - distanceToLargeWaterKm[index] / scales.MonsoonOceanDistanceKm) *
                    Math.Clamp((summerTemperature[index] - 16.0) / 12.0, 0.0, 1.0);
                var exposure = ComputeCoastalMonsoonExposureKm(x, y, signedLatitude, largeWater, scales.MonsoonCoastProbeKm, metrics);
                var interior = Math.Clamp(distanceToCoastKm[index] / scales.MonsoonInteriorRampKm, 0.25, 1.0);
                monsoonInfluence[index] = Math.Clamp(warmOceanNearby * tropicalBand * exposure * interior, 0.0, 1.0);
            }
        }

        SmoothClampedField(monsoonInfluence, metrics, scales.MoistureSmoothSigmaKm * 1.10, 0.0, 1.0);

        for (var y = 0; y < height; y++)
        {
            var signedLatitude = signedLatitudes[y] * 90.0;
            var absLat = Math.Abs(signedLatitude);
            var subtropicalSubsidence = Math.Exp(-Math.Pow((absLat - 26.0) / 8.5, 2.0));
            var row = y * width;

            for (var x = 0; x < width; x++)
            {
                var index = row + x;
                var continentality = NormalizeDistanceKm(distanceToLargeWaterKm[index], scales.ContinentalityDistanceKm);
                var monsoon = water[index] ? 0.0 : monsoonInfluence[index];
                monsoonInfluence[index] = monsoon;

                precipitation[index] = Math.Clamp(precipitation[index] + monsoon * options.MonsoonRainStrength, 0.0, 1.6);
                seasonality[index] += monsoon * 5.0;
                summerTemperature[index] += monsoon * 0.9;
                winterTemperature[index] -= monsoon * options.DrySeasonStrength * 2.0;

                var coastalHumidityRaw = Math.Max(0.0, 1.0 - distanceToLargeWaterKm[index] / scales.ContinentalityDistanceKm);
                var coastalHumidity = Math.Sqrt(coastalHumidityRaw);

                // Subtropical descending high-pressure air and leeward rain shadows suppress coastal
                // maritime humidity (creating dry western margins like Atacama/Namib/Sahara while keeping
                // eastern monsoon margins green).
                var coastalDamp = water[index]
                    ? 1.0
                    : Math.Clamp(1.0 - subtropicalSubsidence * (1.0 - monsoon) * 0.62 - rainShadow[index] * 0.50, 0.20, 1.0);
                var subtropicalLandDrying = water[index]
                    ? 0.0
                    : subtropicalSubsidence * (1.0 - monsoon * 0.80) * (0.05 + 0.13 * continentality);

                var localMoisture = precipitation[index] * 0.66 +
                    Math.Clamp(atmosphericMoisture[index], 0.0, 1.0) * 0.24 +
                    coastalHumidity * coastalDamp * 0.22 -
                    continentality * options.ContinentalDrying -
                    subtropicalLandDrying -
                    rainShadow[index] * 0.18 +
                    riverInfluence[index] * options.RiverMoistureBonus;

                if (water[index])
                    localMoisture = Math.Max(localMoisture, largeWater[index] ? 0.82 : 0.62);

                moisture[index] = Math.Clamp(localMoisture, 0.0, 1.0);
            }
        }
    }

    private static double ComputeCoastalMonsoonExposureKm(
        int x,
        int y,
        double signedLatitude,
        bool[] largeWater,
        double probeKm,
        TerrainSpatialMetrics metrics)
    {
        if (probeKm <= 0.0)
            return 0.65;

        var eastWater = DirectionalWaterProximityKm(x, y, dx: 1, dy: 0, largeWater, probeKm, metrics);
        var equatorDy = signedLatitude >= 0.0 ? 1 : -1;
        var equatorWater = DirectionalWaterProximityKm(x, y, dx: 0, dy: equatorDy, largeWater, probeKm, metrics);
        var general = Math.Max(eastWater, equatorWater);
        return Math.Clamp(0.35 + general * 0.75, 0.0, 1.0);
    }

    private static double DirectionalWaterProximityKm(
        int x,
        int y,
        int dx,
        int dy,
        bool[] water,
        double maxDistanceKm,
        TerrainSpatialMetrics metrics)
    {
        var width = metrics.Width;
        var height = metrics.Height;
        var topology = metrics.Topology;
        var rows = metrics.Rows;

        var step = 1;
        var accumulatedKm = 0.0;
        var prevY = y;
        var origin = new GridPoint(x, y);

        while (true)
        {
            if (!topology.TryResolve(origin, dx * step, dy * step, out var point))
                break;

            var stepKm = dy == 0
                ? rows[y].StepXKm
                : 0.5 * (rows[prevY].StepYKm + rows[point.Y].StepYKm);
            accumulatedKm += stepKm;
            prevY = point.Y;

            if (step > 1 && accumulatedKm > maxDistanceKm)
                break;

            if (water[point.Y * width + point.X])
            {
                var centerDistKm = Math.Max(0.0, accumulatedKm - 0.5 * stepKm);
                return Math.Clamp(1.0 - centerDistKm / Math.Max(stepKm, maxDistanceKm), 0.0, 1.0);
            }

            if (accumulatedKm >= maxDistanceKm)
                break;

            step++;
            if (step > width + height)
                break;
        }

        return 0.0;
    }

    private static void BuildBiomeMoisture(
        ElevationMap elevation,
        bool[] water,
        double[] distanceToLargeWaterKm,
        double[] riverInfluence,
        double[] meanAnnualTemperature,
        double[] precipitation,
        double[] moisture,
        double[] rainShadow,
        double[] biomeMoisture,
        ClimatePhysicalScales scales)
    {
        Array.Copy(moisture, biomeMoisture, moisture.Length);
        NormalizeLandMoistureByBand(elevation, water, meanAnnualTemperature, biomeMoisture);

        var width = elevation.Width;
        var height = elevation.Height;
        var coastalScaleKm = Math.Max(1.0, scales.ContinentalityDistanceKm * 0.78);
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var index = row + x;
                if (water[index])
                    continue;

                var coastalWetness = Math.Max(0.0, 1.0 - distanceToLargeWaterKm[index] / coastalScaleKm) *
                    (1.0 - rainShadow[index] * 0.55);
                var windwardWetness = Math.Clamp(precipitation[index] * 0.28 - rainShadow[index] * 0.14, -0.10, 0.24);
                var physicalWetnessGate = Math.Clamp((moisture[index] - 0.10) / 0.30, 0.0, 1.0);
                var riverBiomeBonus = riverInfluence[index] * (0.06 + physicalWetnessGate * 0.10);
                var terrain = elevation.GetTerrainClass(x, y);
                var basinPenalty = terrain is TerrainClassKind.DryBasin or TerrainClassKind.DesertPlateauCandidate ? 0.09 : 0.0;
                biomeMoisture[index] = Math.Clamp(
                    biomeMoisture[index] * 0.64 +
                    moisture[index] * 0.28 +
                    coastalWetness * 0.12 +
                    windwardWetness +
                    riverBiomeBonus -
                    basinPenalty,
                    0.0,
                    1.0);
            }
        }
    }

    private static void NormalizeLandMoistureByBand(ElevationMap elevation, bool[] water, double[] meanAnnualTemperature, double[] biomeMoisture)
    {
        var stats = new[] { new TemperatureBandStats(), new TemperatureBandStats(), new TemperatureBandStats(), new TemperatureBandStats() };
        for (var index = 0; index < biomeMoisture.Length; index++)
        {
            if (water[index])
                continue;

            var band = GetTemperatureBand(meanAnnualTemperature[index]);
            stats[band].Values.Add(biomeMoisture[index]);
        }

        var width = elevation.Width;
        for (var band = 0; band < stats.Length; band++)
            stats[band].Prepare();

        for (var y = 0; y < elevation.Height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var index = row + x;
                if (water[index])
                    continue;

                var band = GetTemperatureBand(meanAnnualTemperature[index]);
                var bandStats = stats[band];
                var normalized = bandStats.Normalize(biomeMoisture[index]);

                // Keep physical aridity legible: soften band stretching (32% vs legacy 58%) and
                // damp upward stretching when an entire temperature band is genuinely arid.
                var stretchWeight = 0.32 * bandStats.HumidityStretchFactor;
                biomeMoisture[index] = Math.Clamp(biomeMoisture[index] * (1.0 - stretchWeight) + normalized * stretchWeight, 0.0, 1.0);
            }
        }
    }

    private static void BuildOverlayFields(
        ElevationMap elevation,
        bool[] water,
        double[] distanceToLargeWaterKm,
        double[] riverInfluence,
        double[] meanAnnualTemperature,
        double[] summerTemperature,
        double[] precipitation,
        double[] biomeMoisture,
        double[] riverValleyInfluence,
        double[] wetlandInfluence,
        double[] snowOverlay,
        double[] mountainOverlay,
        ClimateGenerationOptions options,
        ClimatePhysicalScales scales)
    {
        var width = elevation.Width;
        var height = elevation.Height;
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var index = row + x;
                if (water[index])
                    continue;

                var terrain = elevation.GetTerrainClass(x, y);
                var elevationMeters = elevation.GetElevation(x, y);
                var ridge = elevation.GetRidgeContinuity(x, y);
                var foothill = elevation.GetFoothillInfluence(x, y);
                var lowland = 1.0 - Math.Clamp((elevationMeters - 120.0) / 520.0, 0.0, 1.0);
                var lakeLowland = Math.Max(0.0, 1.0 - distanceToLargeWaterKm[index] / scales.LakeLowlandDistanceKm) * lowland;
                var warmWaterEdge = lakeLowland * Math.Clamp((meanAnnualTemperature[index] - 12.0) / 12.0, 0.0, 1.0);
                var river = Math.Pow(Math.Clamp(riverInfluence[index], 0.0, 1.0), 0.72);
                riverValleyInfluence[index] = Math.Clamp(river * (0.42 + lowland * 0.42) + warmWaterEdge * 0.22, 0.0, 1.0);

                var wetness = biomeMoisture[index];
                wetlandInfluence[index] = Math.Clamp(
                    riverValleyInfluence[index] * Math.Clamp((wetness - 0.42) / 0.34, 0.0, 1.0) +
                    lakeLowland * Math.Clamp((wetness - 0.34) / 0.38, 0.0, 1.0) +
                    precipitation[index] * lowland * 0.18,
                    0.0,
                    1.0);

                var mountainSignal = Math.Clamp(ridge * 0.68 + foothill * 0.30 + Math.Clamp((elevationMeters - 1350.0) / 2450.0, 0.0, 1.0), 0.0, 1.0);
                mountainOverlay[index] = mountainSignal;

                // Snow requires both freezing/near-freezing summers and moisture supply so dry high plateaus
                // (e.g. Tibet / Altiplano) stay ColdDesert/AlpineTundra instead of artificial solid glaciers.
                var freezingSummer = Math.Clamp((options.SnowMeltThresholdCelsius + 3.0 - summerTemperature[index]) / 10.5, 0.0, 1.0);
                var highAlpineFactor = Math.Clamp((elevationMeters - 2600.0) / 2600.0, 0.0, 1.0) * freezingSummer;
                var precipSupply = Math.Clamp(precipitation[index] / Math.Max(0.14, options.SnowPrecipitationScale * 0.78), 0.0, 1.0);
                var dryPlateauFactor = terrain is TerrainClassKind.DesertPlateauCandidate or TerrainClassKind.DryBasin ? 0.42 : 1.0;

                var snow = (freezingSummer * 0.62 + highAlpineFactor * 0.38) * (0.16 + 0.84 * precipSupply) * dryPlateauFactor;
                if (terrain == TerrainClassKind.Mountain && summerTemperature[index] < options.SnowMeltThresholdCelsius + 2.0)
                    snow = Math.Max(snow, freezingSummer * (0.24 + 0.76 * precipSupply) * 0.86);

                snowOverlay[index] = Math.Clamp(snow * Math.Clamp(mountainSignal * 1.15 + 0.22, 0.0, 1.0), 0.0, 1.0);
            }
        }
    }

    private static void BuildIceScoreField(
        ElevationMap elevation,
        bool[] water,
        double[] summerTemperature,
        double[] precipitation,
        double[] snowOverlay,
        double[] iceScore,
        ClimateGenerationOptions options)
    {
        var width = elevation.Width;
        var height = elevation.Height;
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var index = row + x;
                if (water[index])
                    continue;

                var summer = summerTemperature[index];
                var rain = precipitation[index];
                var terrain = elevation.GetTerrainClass(x, y);
                var coldness = Math.Clamp((options.SnowMeltThresholdCelsius - summer) / 14.0, 0.0, 1.0);
                var snowAvailability = Math.Clamp(rain / options.SnowPrecipitationScale, 0.0, 1.0);
                var localIce = Math.Max(coldness * (0.28 + snowAvailability * 0.72), snowOverlay[index] * 0.72);
                if (terrain == TerrainClassKind.Mountain && summer < options.SnowMeltThresholdCelsius + 2.5)
                    localIce = Math.Max(localIce, Math.Clamp((options.SnowMeltThresholdCelsius + 2.5 - summer) / 9.5 * (0.22 + snowAvailability * 0.78), 0.0, 1.0));
                if (terrain is TerrainClassKind.DesertPlateauCandidate or TerrainClassKind.DryBasin && rain < options.SnowPrecipitationScale * 0.35)
                    localIce *= 0.55;

                iceScore[index] = Math.Clamp(localIce, 0.0, 1.0);
            }
        }
    }

    private static void ClassifyClimate(
        ElevationMap elevation,
        bool[] water,
        double[] riverInfluence,
        double[] wetlandInfluence,
        double[] snowOverlay,
        double[] mountainOverlay,
        double[] latitudeNorm,
        double[] meanAnnualTemperature,
        double[] summerTemperature,
        double[] winterTemperature,
        double[] seasonality,
        double[] precipitation,
        double[] moisture,
        double[] biomeMoisture,
        double[] monsoonInfluence,
        double[] iceScore,
        ClimateOreIndicesResult oreIndices,
        CrustFieldMap? crustFields,
        SedimentaryBasinMap? sedimentaryBasins,
        double[] habitability,
        double[] agriculturalPotential,
        byte[] climateClasses,
        byte[] biomes,
        ClimateGenerationOptions options)
    {
        var width = elevation.Width;
        var height = elevation.Height;
        var evaporitePotential = oreIndices.EvaporitePotential;
        var landSlopeMPerKm = oreIndices.LandSlopeMPerKm;
        var isEndorheicLand = oreIndices.IsEndorheicLand;

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var index = row + x;
                if (water[index])
                {
                    climateClasses[index] = (byte)ClimateClassKind.Ocean;
                    biomes[index] = (byte)BiomeKind.Ocean;
                    moisture[index] = Math.Max(moisture[index], 0.84);
                    habitability[index] = 0;
                    agriculturalPotential[index] = 0;
                    continue;
                }

                var meanTemp = meanAnnualTemperature[index];
                var summer = summerTemperature[index];
                var winter = winterTemperature[index];
                var wetness = biomeMoisture[index];
                var rain = precipitation[index];
                var elevationMeters = elevation.GetElevation(x, y);
                var terrain = elevation.GetTerrainClass(x, y);
                var localIce = iceScore[index];
                var (climateClass, biome) = ClassifyCell(
                    meanTemp,
                    summer,
                    winter,
                    wetness,
                    rain,
                    seasonality[index],
                    monsoonInfluence[index],
                    localIce,
                    elevationMeters,
                    mountainOverlay[index]);
                if (wetlandInfluence[index] > 0.72 && localIce < 0.20)
                    biome = meanTemp > 20 && latitudeNorm[index] < 0.42 ? BiomeKind.Mangrove : BiomeKind.Marsh;
                else if (wetlandInfluence[index] > 0.48 && localIce < 0.18)
                    biome = BiomeKind.Floodplain;
                else if (riverInfluence[index] > 0.58 && wetness > 0.32 && localIce < 0.16)
                    biome = BiomeKind.Floodplain;
                else if (snowOverlay[index] > 0.65 && mountainOverlay[index] > 0.42)
                    biome = BiomeKind.SnowyMountain;

                // Activate SaltFlat on the floor of strongly evaporitic arid endorheic basins and
                // hyper-arid tectonic playas (including high-altitude Andean/Qaidam salars).
                var evap = evaporitePotential[index];
                var slopeMPerKm = landSlopeMPerKm[index];
                var sedKind = sedimentaryBasins?.GetBasinKind(x, y) ?? SedimentaryBasinKind.None;
                var isProtectedWetOrIce = biome is BiomeKind.IceSheet or BiomeKind.SnowyMountain or BiomeKind.Mangrove or BiomeKind.Marsh or BiomeKind.Floodplain;
                if (!isProtectedWetOrIce && localIce < 0.22 && evap >= 0.58)
                {
                    var isEndorheicSalar = isEndorheicLand[index] &&
                                           evap >= 0.60 &&
                                           slopeMPerKm < 2.8 &&
                                           wetness < 0.26;
                    var isAridTectonicPlaya = evap >= 0.66 &&
                                              slopeMPerKm < 1.8 &&
                                              wetness < 0.20 &&
                                              (terrain == TerrainClassKind.DryBasin ||
                                               sedKind is SedimentaryBasinKind.Intermontane or SedimentaryBasinKind.RiftGraben);
                    if (isEndorheicSalar || isAridTectonicPlaya)
                    {
                        biome = BiomeKind.SaltFlat;
                        climateClass = meanTemp >= 17.0 ? ClimateClassKind.HotArid : ClimateClassKind.SemiArid;
                    }
                }

                // Activate VolcanicBadlands on young active magmatic centers (arcs, rifts, hotspots, young traps)
                // in arid, cold, or high-altitude barren settings where dense forest does not cover lava fields.
                if (!isProtectedWetOrIce && biome != BiomeKind.SaltFlat && localIce < 0.38 && wetlandInfluence[index] < 0.35 && riverInfluence[index] < 0.55)
                {
                    var isYoungVolcanic = false;
                    if (crustFields is not null)
                    {
                        var magKind = crustFields.GetMagmatismKind(x, y);
                        var magInt = crustFields.GetMagmatismIntensity(x, y);
                        var volcAge = crustFields.GetLastVolcanismAge(x, y);
                        var isVolcanicStyle = magKind is MagmatismKind.CalcAlkalineArc or
                            MagmatismKind.OceanHotspot or
                            MagmatismKind.TholeiiticRift or
                            MagmatismKind.FloodBasaltLip;
                        isYoungVolcanic = isVolcanicStyle &&
                                          magInt >= 0.45 &&
                                          double.IsFinite(volcAge) &&
                                          volcAge <= 32.0;
                    }

                    if (isYoungVolcanic)
                    {
                        var isBarrenEnough = wetness < 0.24 ||
                                             (wetness < 0.35 && (elevationMeters >= 450.0 || elevation.GetRoughness(x, y) >= 0.45)) ||
                                             (summer < 10.5 && wetness < 0.48) ||
                                             (elevationMeters >= 2100.0 && wetness < 0.44);
                        if (isBarrenEnough)
                            biome = BiomeKind.VolcanicBadlands;
                    }
                }

                climateClasses[index] = (byte)climateClass;
                biomes[index] = (byte)biome;

                var temperatureComfort = 1.0 - Math.Clamp(Math.Abs(meanTemp - 15.0) / 26.0, 0.0, 1.0);
                var moistureComfort = 1.0 - Math.Clamp(Math.Abs(wetness - 0.52) / 0.52, 0.0, 1.0);
                var elevationPenalty = Math.Clamp((elevationMeters - 1800.0) / 2800.0, 0.0, 1.0);
                var icePenalty = Math.Clamp(localIce * 1.2, 0.0, 1.0);
                var riverBonus = riverInfluence[index] * 0.22;
                var localHabitability = Math.Clamp(temperatureComfort * 0.48 + moistureComfort * 0.38 + riverBonus - elevationPenalty * 0.28 - icePenalty * 0.55, 0.0, 1.0);

                var agricultureTemp = 1.0 - Math.Clamp(Math.Abs(meanTemp - 18.0) / 24.0, 0.0, 1.0);
                var agricultureWetness = wetness < 0.36 ? wetness / 0.36 : 1.0 - Math.Clamp((wetness - 0.78) / 0.22, 0.0, 1.0) * 0.28;
                var localAgriculture = Math.Clamp(
                    agricultureTemp * 0.36 +
                    agricultureWetness * 0.46 +
                    riverInfluence[index] * options.RiverAgricultureBonus -
                    elevationPenalty * 0.34 -
                    icePenalty * 0.72,
                    0.0,
                    1.0);

                if (biome == BiomeKind.SaltFlat)
                {
                    localHabitability *= 0.45;
                    localAgriculture *= 0.25;
                }
                else if (biome == BiomeKind.VolcanicBadlands)
                {
                    localHabitability *= 0.55;
                    localAgriculture *= 0.35;
                }

                habitability[index] = localHabitability;
                agriculturalPotential[index] = localAgriculture;
            }
        }

        ApplySoftBiomeTargets(
            elevation,
            water,
            latitudeNorm,
            meanAnnualTemperature,
            biomeMoisture,
            riverInfluence,
            wetlandInfluence,
            snowOverlay,
            mountainOverlay,
            climateClasses,
            biomes);
    }

    private static (ClimateClassKind ClimateClass, BiomeKind Biome) ClassifyCell(
        double meanTemp,
        double summerTemp,
        double winterTemp,
        double moisture,
        double precipitation,
        double seasonality,
        double monsoon,
        double iceScore,
        double elevationMeters,
        double mountainOverlay)
    {
        if (iceScore > 0.80)
            return (ClimateClassKind.IceCap, BiomeKind.IceSheet);
        if (mountainOverlay > 0.58 && iceScore > 0.44)
            return (ClimateClassKind.Alpine, BiomeKind.SnowyMountain);
        if (summerTemp < 5.0)
            return moisture < 0.22
                ? (ClimateClassKind.PolarDesert, BiomeKind.PolarDesert)
                : (ClimateClassKind.Tundra, BiomeKind.Tundra);
        if (elevationMeters > 2600 && summerTemp < 10.5)
        {
            if (moisture < 0.16)
                return (ClimateClassKind.SemiArid, BiomeKind.ColdDesert);
            if (moisture < 0.24 && summerTemp >= 6.0)
                return (ClimateClassKind.SemiArid, BiomeKind.Steppe);
            return (ClimateClassKind.Alpine, BiomeKind.AlpineTundra);
        }

        if (moisture < 0.09)
            return meanTemp >= 17.0 ? (ClimateClassKind.HotArid, BiomeKind.RockyDesert) : (ClimateClassKind.SemiArid, BiomeKind.ColdDesert);
        if (moisture < 0.16)
            return meanTemp >= 17.0 ? (ClimateClassKind.HotArid, BiomeKind.HotDesert) : (ClimateClassKind.SemiArid, BiomeKind.ColdDesert);
        if (moisture < 0.22)
            return (ClimateClassKind.SemiArid, meanTemp >= 14.0 ? BiomeKind.SemiDesert : BiomeKind.Steppe);
        if (moisture < 0.29)
            return (ClimateClassKind.SemiArid, meanTemp >= 14.0 ? BiomeKind.XericShrubland : BiomeKind.Steppe);

        if (meanTemp >= 22.0)
        {
            if (moisture > 0.66)
                return (ClimateClassKind.TropicalWet, BiomeKind.TropicalRainforest);
            if (monsoon > 0.34 || precipitation > 0.52)
                return (ClimateClassKind.TropicalSeasonal, BiomeKind.MonsoonForest);
            if (moisture > 0.48)
                return (ClimateClassKind.TropicalSeasonal, BiomeKind.TropicalSeasonalForest);
            if (moisture > 0.36)
                return (ClimateClassKind.TropicalSeasonal, BiomeKind.DryTropicalForest);
            return (ClimateClassKind.TropicalSeasonal, BiomeKind.Savanna);
        }

        if (meanTemp >= 12.0)
        {
            if (moisture > 0.70)
                return mountainOverlay > 0.52 ? (ClimateClassKind.TemperateWet, BiomeKind.CloudForest) : (ClimateClassKind.TemperateWet, BiomeKind.TemperateRainforest);
            if (moisture > 0.38)
                return mountainOverlay > 0.48 ? (ClimateClassKind.WarmTemperate, BiomeKind.MontaneForest) : (ClimateClassKind.WarmTemperate, BiomeKind.TemperateForest);
            if (moisture > 0.30)
                return (ClimateClassKind.WarmTemperate, BiomeKind.OpenWoodland);
            if (seasonality > 18.0 || winterTemp < -3.0)
                return (ClimateClassKind.Continental, BiomeKind.TemperateGrassland);
            return (ClimateClassKind.WarmTemperate, BiomeKind.MediterraneanShrubland);
        }

        if (meanTemp >= 3.0)
        {
            if (moisture > 0.50)
                return mountainOverlay > 0.52
                    ? (ClimateClassKind.Alpine, BiomeKind.MontaneForest)
                    : winterTemp < -8.0 ? (ClimateClassKind.Boreal, BiomeKind.BorealForest) : (ClimateClassKind.TemperateWet, BiomeKind.TemperateForest);
            return (ClimateClassKind.Continental, BiomeKind.TemperateGrassland);
        }

        if (moisture > 0.35)
            return (ClimateClassKind.Boreal, BiomeKind.BorealForest);

        return (ClimateClassKind.Tundra, BiomeKind.Tundra);
    }

    private static void ApplySoftBiomeTargets(
        ElevationMap elevation,
        bool[] water,
        double[] latitudeNorm,
        double[] meanAnnualTemperature,
        double[] biomeMoisture,
        double[] riverInfluence,
        double[] wetlandInfluence,
        double[] snowOverlay,
        double[] mountainOverlay,
        byte[] climateClasses,
        byte[] biomes)
    {
        var landCount = water.Count(isWater => !isWater);
        if (landCount == 0)
            return;

        EnsureMinimumBiome(
            BiomeKind.Marsh,
            Math.Max(24, (int)Math.Round(landCount * 0.006)),
            BuildCandidates(elevation, water, index =>
            {
                var warmEnough = meanAnnualTemperature[index] > -2.0;
                var score = wetlandInfluence[index] * 1.15 + riverInfluence[index] * 0.22 + biomeMoisture[index] * 0.22;
                return warmEnough && wetlandInfluence[index] > 0.24 ? score : -1.0;
            }),
            climateClasses,
            biomes,
            index => meanAnnualTemperature[index] >= 20.0 && latitudeNorm[index] < 0.42 ? BiomeKind.Mangrove : wetlandInfluence[index] > 0.66 ? BiomeKind.Marsh : BiomeKind.Floodplain,
            index => meanAnnualTemperature[index] >= 20.0 ? ClimateClassKind.TropicalWet : ClimateClassKind.TemperateWet);

        var tropicalLand = CountLandWhere(water, meanAnnualTemperature, value => value >= 22.0);
        EnsureMinimumBiome(
            BiomeKind.TropicalRainforest,
            Math.Max(0, (int)Math.Round(tropicalLand * 0.045)),
            BuildCandidates(elevation, water, index =>
            {
                if (meanAnnualTemperature[index] < 22.0 || biomeMoisture[index] < 0.48)
                    return -1.0;

                return biomeMoisture[index] * 0.90 + wetlandInfluence[index] * 0.18 - mountainOverlay[index] * 0.10;
            }),
            climateClasses,
            biomes,
            _ => BiomeKind.TropicalRainforest,
            _ => ClimateClassKind.TropicalWet);

        var temperateWetLand = CountLandWhere(water, meanAnnualTemperature, value => value is >= 5.0 and < 22.0);
        EnsureMinimumBiome(
            BiomeKind.TemperateRainforest,
            Math.Max(0, (int)Math.Round(temperateWetLand * 0.025)),
            BuildCandidates(elevation, water, index =>
            {
                if (meanAnnualTemperature[index] < 5.0 || meanAnnualTemperature[index] >= 22.0 || biomeMoisture[index] < 0.50)
                    return -1.0;

                return biomeMoisture[index] * 0.86 + mountainOverlay[index] * 0.14 + wetlandInfluence[index] * 0.10;
            }),
            climateClasses,
            biomes,
            index => mountainOverlay[index] > 0.52 ? BiomeKind.CloudForest : BiomeKind.TemperateRainforest,
            _ => ClimateClassKind.TemperateWet);

        EnsureMinimumBiome(
            BiomeKind.SnowyMountain,
            Math.Max(0, (int)Math.Round(landCount * 0.004)),
            BuildCandidates(elevation, water, index =>
            {
                var score = snowOverlay[index] * 0.78 + mountainOverlay[index] * 0.42;
                return score > 0.48 && snowOverlay[index] > 0.25 ? score : -1.0;
            }),
            climateClasses,
            biomes,
            _ => BiomeKind.SnowyMountain,
            _ => ClimateClassKind.Alpine);

        LimitMediterraneanShare(elevation, water, meanAnnualTemperature, biomeMoisture, mountainOverlay, climateClasses, biomes, landCount);
    }

    private static IReadOnlyList<ClimateCandidate> BuildCandidates(ElevationMap elevation, bool[] water, Func<int, double> score)
    {
        var candidates = new List<ClimateCandidate>();
        var width = elevation.Width;
        var height = elevation.Height;
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var index = row + x;
                if (water[index])
                    continue;

                var value = score(index);
                if (value > 0)
                    candidates.Add(new ClimateCandidate(index, value));
            }
        }

        candidates.Sort((a, b) =>
        {
            var cmp = b.Score.CompareTo(a.Score);
            return cmp != 0 ? cmp : a.Index.CompareTo(b.Index);
        });
        return candidates;
    }

    private static void EnsureMinimumBiome(
        BiomeKind countedBiome,
        int targetCount,
        IReadOnlyList<ClimateCandidate> candidates,
        byte[] climateClasses,
        byte[] biomes,
        Func<int, BiomeKind> chooseBiome,
        Func<int, ClimateClassKind> chooseClimateClass)
    {
        if (targetCount <= 0)
            return;

        var current = biomes.Count(value => (BiomeKind)value == countedBiome);
        if (countedBiome == BiomeKind.Marsh)
            current += biomes.Count(value => (BiomeKind)value is BiomeKind.Floodplain or BiomeKind.Mangrove or BiomeKind.Wetland);
        if (current >= targetCount)
            return;

        var needed = targetCount - current;
        foreach (var candidate in candidates)
        {
            var currentBiome = (BiomeKind)biomes[candidate.Index];
            if (currentBiome is BiomeKind.Ocean or BiomeKind.IceSheet or BiomeKind.SnowyMountain or BiomeKind.SaltFlat or BiomeKind.VolcanicBadlands)
                continue;

            biomes[candidate.Index] = (byte)chooseBiome(candidate.Index);
            climateClasses[candidate.Index] = (byte)chooseClimateClass(candidate.Index);
            needed--;
            if (needed <= 0)
                break;
        }
    }

    private static void LimitMediterraneanShare(
        ElevationMap elevation,
        bool[] water,
        double[] meanAnnualTemperature,
        double[] biomeMoisture,
        double[] mountainOverlay,
        byte[] climateClasses,
        byte[] biomes,
        int landCount)
    {
        var maxMediterranean = Math.Max(1, (int)Math.Round(landCount * 0.045));
        var mediterranean = new List<ClimateCandidate>();
        for (var index = 0; index < biomes.Length; index++)
        {
            if (water[index] || (BiomeKind)biomes[index] != BiomeKind.MediterraneanShrubland)
                continue;

            var keepScore = 1.0 - Math.Abs(biomeMoisture[index] - 0.33) + Math.Clamp((20.0 - meanAnnualTemperature[index]) / 16.0, 0.0, 0.25);
            mediterranean.Add(new ClimateCandidate(index, keepScore));
        }

        if (mediterranean.Count <= maxMediterranean)
            return;

        mediterranean.Sort((a, b) =>
        {
            var cmp = a.Score.CompareTo(b.Score);
            return cmp != 0 ? cmp : a.Index.CompareTo(b.Index);
        });
        var convertCount = mediterranean.Count - maxMediterranean;
        for (var i = 0; i < convertCount; i++)
        {
            var index = mediterranean[i].Index;
            var replacement = biomeMoisture[index] < 0.30
                ? BiomeKind.XericShrubland
                : mountainOverlay[index] > 0.42 ? BiomeKind.OpenWoodland : BiomeKind.TemperateGrassland;
            biomes[index] = (byte)replacement;
            climateClasses[index] = (byte)(replacement == BiomeKind.TemperateGrassland ? ClimateClassKind.Continental : ClimateClassKind.WarmTemperate);
        }
    }

    private static int CountLandWhere(bool[] water, double[] values, Func<double, bool> predicate)
    {
        var count = 0;
        for (var index = 0; index < values.Length; index++)
        {
            if (!water[index] && predicate(values[index]))
                count++;
        }

        return count;
    }

    private static void ComputeWindBeltParameters(
        double latitudeDegrees,
        out double eastToWestWeight,
        out double westToEastWeight,
        out double meridionalDrift,
        out double itczBoost,
        out double subtropicalSubsidence,
        out double stormtrackBoost)
    {
        var absLat = Math.Clamp(Math.Abs(latitudeDegrees), 0.0, 90.0);
        var signLat = latitudeDegrees >= 0.0 ? 1.0 : -1.0;

        // Smooth C1 transitions across subtropical horse latitudes (~30 deg) and subpolar front (~60 deg)
        // eliminate horizontal seams while reflecting seasonal wind-belt migration.
        var westerliesIn = SmoothStep(21.0, 39.0, absLat);
        var polarIn = SmoothStep(51.0, 69.0, absLat);
        westToEastWeight = westerliesIn * (1.0 - polarIn);
        eastToWestWeight = 1.0 - westToEastWeight;

        // Meridional drift in grid-Y (+Y = South): Hadley equatorward, Ferrel poleward, Polar equatorward.
        var hadley = (1.0 - westerliesIn) * 0.24;
        var ferrel = westToEastWeight * -0.14;
        var polar = polarIn * 0.16;
        meridionalDrift = signLat * (hadley + ferrel + polar);

        itczBoost = Math.Exp(-Math.Pow(absLat / 11.5, 2.0));
        subtropicalSubsidence = Math.Exp(-Math.Pow((absLat - 26.0) / 8.5, 2.0));
        stormtrackBoost = Math.Exp(-Math.Pow((absLat - 51.0) / 10.0, 2.0));
    }

    private void AddPhysicalClimateNoise(
        double[] values,
        TerrainSpatialMetrics metrics,
        ClimatePhysicalScales scales,
        double amplitude)
    {
        if (amplitude <= 0.0)
            return;

        var noise = new TerrainNoise3D(_seed, metrics);
        var width = metrics.Width;
        var height = metrics.Height;
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                var sample = noise.Fbm(x, y, scales.NoiseWavelengthKm, salt: 0x3C71, octaves: 3);
                values[idx] = Math.Clamp(values[idx] + (sample - 0.5) * amplitude, 0.0, 1.6);
            }
        }
    }

    private static void SmoothClampedField(
        double[] values,
        TerrainSpatialMetrics metrics,
        double sigmaKm,
        double minVal,
        double maxVal)
    {
        if (sigmaKm <= 0.0)
            return;

        var smoothed = metrics.SmoothFieldPhysicalKm(values, sigmaKm, passes: 2);
        for (var i = 0; i < values.Length; i++)
            values[i] = Math.Clamp(smoothed[i], minVal, maxVal);
    }

    private static double NormalizeDistanceKm(double distanceKm, double maxDistanceKm)
    {
        if (!double.IsFinite(distanceKm))
            return 1.0;

        return Math.Clamp(distanceKm / Math.Max(1.0, maxDistanceKm), 0.0, 1.0);
    }

    private static double SmoothStep(double edge0, double edge1, double x)
    {
        if (edge1 <= edge0)
            return x >= edge1 ? 1.0 : 0.0;

        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0.0, 1.0);
        return t * t * (3.0 - 2.0 * t);
    }

    private static int GetTemperatureBand(double meanAnnualTemperature)
    {
        if (meanAnnualTemperature >= 22.0)
            return 0;
        if (meanAnnualTemperature >= 12.0)
            return 1;
        if (meanAnnualTemperature >= 3.0)
            return 2;

        return 3;
    }

    private readonly record struct ClimateCandidate(int Index, double Score);

    private readonly record struct ClimatePhysicalScales(
        double PlanetLengthScale,
        double ContinentalityDistanceKm,
        double LargeLakeMinAreaKm2,
        double MonsoonOceanDistanceKm,
        double MonsoonCoastProbeKm,
        double MonsoonInteriorRampKm,
        double CoastalEvaporationKm,
        double RiverInfluenceDecayKm,
        double MouthInfluenceRadiusKm,
        double LakeLowlandDistanceKm,
        double AdvectionReferenceStepKm,
        double RainShadowDecayKm,
        double OceanRainShadowDecayKm,
        double MoistureSmoothSigmaKm,
        double PrecipitationSmoothSigmaKm,
        double NoiseWavelengthKm)
    {
        public static ClimatePhysicalScales Create(TerrainSpatialMetrics metrics, ClimateGenerationOptions options)
        {
            var lengthScale = Math.Clamp(metrics.PlanetRadiusKm / DefaultPlanetRadiusKm, 0.25, 2.5);
            var areaScale = lengthScale * lengthScale;
            var continentalityKm = Math.Max(150.0, 3100.0 * (options.ContinentalityDistanceCells / 96.0) * lengthScale);
            var largeLakeAreaKm2 = options.LargeLakeMinCellCount <= 0
                ? 0.0
                : 80_000.0 * (options.LargeLakeMinCellCount / 220.0) * areaScale;
            var monsoonOceanKm = Math.Max(100.0, 1150.0 * (options.MonsoonOceanDistanceCells / 30.0) * lengthScale);
            var monsoonProbeKm = options.MonsoonCoastProbeCells <= 0
                ? 0.0
                : 420.0 * (options.MonsoonCoastProbeCells / 10.0) * lengthScale;

            return new ClimatePhysicalScales(
                PlanetLengthScale: lengthScale,
                ContinentalityDistanceKm: continentalityKm,
                LargeLakeMinAreaKm2: largeLakeAreaKm2,
                MonsoonOceanDistanceKm: monsoonOceanKm,
                MonsoonCoastProbeKm: monsoonProbeKm,
                MonsoonInteriorRampKm: 450.0 * lengthScale,
                CoastalEvaporationKm: 460.0 * lengthScale,
                RiverInfluenceDecayKm: 75.0 * lengthScale,
                MouthInfluenceRadiusKm: 135.0 * lengthScale,
                LakeLowlandDistanceKm: 240.0 * lengthScale,
                AdvectionReferenceStepKm: 680.0 * lengthScale,
                RainShadowDecayKm: 560.0 * lengthScale,
                OceanRainShadowDecayKm: 220.0 * lengthScale,
                MoistureSmoothSigmaKm: 72.0 * lengthScale,
                PrecipitationSmoothSigmaKm: 52.0 * lengthScale,
                NoiseWavelengthKm: Math.Max(metrics.MeanCellKm * 4.0, 320.0 * lengthScale));
        }
    }

    private sealed class TemperatureBandStats
    {
        private double _low;
        private double _high;

        public List<double> Values { get; } = [];
        public double HumidityStretchFactor { get; private set; } = 1.0;

        public void Prepare()
        {
            if (Values.Count == 0)
            {
                _low = 0;
                _high = 1;
                HumidityStretchFactor = 1.0;
                return;
            }

            Values.Sort();
            _low = Percentile(Values, 0.08);
            _high = Percentile(Values, 0.92);
            var median = Percentile(Values, 0.50);
            HumidityStretchFactor = Math.Clamp((median - 0.06) / 0.24, 0.15, 1.0);
            if (_high <= _low + 0.001)
            {
                _low = Values[0];
                _high = Values[^1] + 0.001;
            }
        }

        public double Normalize(double value)
        {
            var normalized = Math.Clamp((value - _low) / Math.Max(0.001, _high - _low), 0.0, 1.0);
            return Math.Clamp(0.08 + Math.Pow(normalized, 0.85) * 0.82, 0.0, 1.0);
        }

        private static double Percentile(IReadOnlyList<double> sortedValues, double percentile)
        {
            if (sortedValues.Count == 0)
                return 0;
            if (sortedValues.Count == 1)
                return sortedValues[0];

            var position = Math.Clamp(percentile, 0.0, 1.0) * (sortedValues.Count - 1);
            var lower = (int)Math.Floor(position);
            var upper = (int)Math.Ceiling(position);
            if (lower == upper)
                return sortedValues[lower];

            return sortedValues[lower] + (sortedValues[upper] - sortedValues[lower]) * (position - lower);
        }
    }
}

internal sealed record ClimateRunoffEstimate(
    double[] Precipitation,
    double[] Moisture,
    double[] BiomeMoisture,
    double[] MeanAnnualTemperature,
    double[] RainShadow)
{
    internal double GetPotentialEvapotranspiration(int index) =>
        Math.Clamp((MeanAnnualTemperature[index] + 8.0) / 42.0, 0.05, 1.0);

    internal double GetPhysicalWetness(int index) =>
        Math.Clamp(Precipitation[index] * 1.65 + Moisture[index] * 0.95, 0.0, 1.35);

    internal double GetAridity(int index)
    {
        // Driven by un-normalized physical Precipitation and Moisture (not band-normalized BiomeMoisture)
        // so globally arid vs humid worlds produce genuinely different water balances.
        var physicalWetness = GetPhysicalWetness(index);
        var dryness = Math.Clamp((0.55 - physicalWetness) / 0.55, 0.0, 1.0);
        var warmth = Math.Clamp((MeanAnnualTemperature[index] + 4.0) / 30.0, 0.12, 1.0);
        return Math.Clamp(dryness * (0.45 + warmth * 0.55) + RainShadow[index] * 0.18 * dryness, 0.0, 1.0);
    }
}
