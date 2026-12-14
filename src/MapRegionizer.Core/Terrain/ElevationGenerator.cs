using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;

namespace MapRegionizer.Core.Terrain;

internal sealed class ElevationGenerator
{
    private readonly int _seed;
    private readonly TectonicFieldBuilder _tectonicFieldBuilder = new();
    private readonly CoastalFieldBuilder _coastalFieldBuilder = new();
    private readonly IsostaticBaseFieldBuilder _isostaticBaseFieldBuilder = new();
    private readonly OrogenReliefBuilder _orogenReliefBuilder = new();
    private readonly MountainFieldBuilder _mountainFieldBuilder = new();
    private readonly ExtensionalAndIntraplateBuilder _extensionalAndIntraplateBuilder = new();
    private readonly BasinFieldBuilder _basinFieldBuilder = new();
    private readonly ElevationComposer _elevationComposer;
    private readonly ErosionPass _erosionPass = new();
    private readonly TerrainClassifier _terrainClassifier = new();

    public ElevationGenerator(int seed)
    {
        _seed = seed;
        _elevationComposer = new ElevationComposer(new ElevationNoise(seed));
    }

    public ElevationMap Generate(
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
        MapSpatialContext? spatialContext = null)
    {
        var context = ElevationInput.Prepare(
            mask,
            crustFields,
            plateDomains,
            boundaries,
            orogenProvinces,
            riftProvinces,
            features,
            waterBodyTopology,
            options,
            topology,
            crustalArchitecture,
            tectonicHistory,
            sedimentaryBasins,
            spatialContext,
            _seed);

        var tectonicFields = _tectonicFieldBuilder.Build(context);
        var coastalFields = _coastalFieldBuilder.Build(context);
        var isostaticFields = _isostaticBaseFieldBuilder.Build(context, coastalFields);
        var orogenRelief = _orogenReliefBuilder.Build(context, isostaticFields);
        var mountainFields = _mountainFieldBuilder.Build(context, orogenRelief);
        var extensionalFields = _extensionalAndIntraplateBuilder.Build(context, isostaticFields, orogenRelief);
        var basinFields = _basinFieldBuilder.Build(context, tectonicFields, mountainFields, extensionalFields);

        var raw = _elevationComposer.Compose(
            context,
            isostaticFields,
            orogenRelief,
            extensionalFields,
            tectonicFields,
            coastalFields,
            mountainFields,
            basinFields);
        var eroded = _erosionPass.Apply(raw, context, tectonicFields, isostaticFields, orogenRelief, extensionalFields);
        _terrainClassifier.Classify(eroded, context, tectonicFields, basinFields, mountainFields);

        return ElevationMapFactory.CreateBaseTerrain(context, eroded);
    }
}
