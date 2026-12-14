using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;

namespace MapRegionizer.Core.Terrain;

internal sealed record ElevationInput(
    MapMask Mask,
    CrustFieldMap CrustFields,
    PlateDomainMap PlateDomains,
    TectonicBoundaryMap Boundaries,
    OrogenProvinceMap OrogenProvinces,
    RiftProvinceMap RiftProvinces,
    TectonicFeatureMap Features,
    WaterBodyTopology? WaterBodyTopology,
    ElevationGenerationOptions Options,
    int Length,
    double[] DistanceToLand,
    double[] DistanceToWater,
    double[] DistanceToLandKm,
    double[] DistanceToWaterKm,
    double[] LandEnclosure,
    IReadOnlyDictionary<int, PlateDomain> Domains,
    double ShelfWidth,
    double InlandScale,
    double DeepOceanScale,
    IGridTopology GridTopology,
    TerrainSpatialMetrics Metrics,
    TerrainNoise3D Noise3D,
    CrustalArchitectureMap? CrustalArchitecture = null,
    TectonicHistory? TectonicHistory = null,
    SedimentaryBasinMap? SedimentaryBasins = null,
    MapSpatialContext? SpatialContext = null)
{
    public static ElevationInput Prepare(
        MapMask mask,
        CrustFieldMap crustFields,
        PlateDomainMap plateDomains,
        TectonicBoundaryMap boundaries,
        OrogenProvinceMap orogenProvinces,
        RiftProvinceMap riftProvinces,
        TectonicFeatureMap features,
        WaterBodyTopology? waterBodyTopology,
        ElevationGenerationOptions options,
        IGridTopology? topology = null,
        CrustalArchitectureMap? crustalArchitecture = null,
        TectonicHistory? tectonicHistory = null,
        SedimentaryBasinMap? sedimentaryBasins = null,
        MapSpatialContext? spatialContext = null,
        int seed = 0)
    {
        var effectiveTopology = topology ?? spatialContext?.GridTopology ?? new CylindricalXTopology(mask.Width, mask.Height);
        var metrics = TerrainSpatialMetrics.Create(mask.Width, mask.Height, spatialContext, effectiveTopology);
        var noise3D = new TerrainNoise3D(seed, metrics);
        var minDimension = Math.Max(1, Math.Min(mask.Width, mask.Height));

        var distanceToLandKm = crustalArchitecture is not null
            ? crustalArchitecture.DistanceToLandKmSpan.ToArray()
            : metrics.ComputeDistanceKm(mask, sourceIsLand: true);
        var distanceToWaterKm = crustalArchitecture is not null
            ? crustalArchitecture.DistanceToWaterKmSpan.ToArray()
            : metrics.ComputeDistanceKm(mask, sourceIsLand: false);

        return new ElevationInput(
            mask,
            crustFields,
            plateDomains,
            boundaries,
            orogenProvinces,
            riftProvinces,
            features,
            waterBodyTopology,
            options,
            mask.Width * mask.Height,
            ElevationGridMath.ComputeDistance(mask, sourceIsLand: true, effectiveTopology),
            ElevationGridMath.ComputeDistance(mask, sourceIsLand: false, effectiveTopology),
            distanceToLandKm,
            distanceToWaterKm,
            ElevationGridMath.BuildLandEnclosureField(mask, effectiveTopology),
            plateDomains.Domains.ToDictionary(d => d.Id.Value),
            Math.Max(2.0, minDimension * 0.035 * options.ShelfWidthFactor),
            Math.Max(4.0, minDimension * 0.16),
            Math.Max(5.0, minDimension * 0.24),
            effectiveTopology,
            metrics,
            noise3D,
            crustalArchitecture,
            tectonicHistory,
            sedimentaryBasins,
            spatialContext);
    }
}
