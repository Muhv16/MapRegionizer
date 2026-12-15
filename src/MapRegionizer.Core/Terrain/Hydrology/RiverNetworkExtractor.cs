using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Spatial;

namespace MapRegionizer.Core.Terrain;

internal sealed class RiverNetworkExtractor
{
    private readonly NaturalRiverNetworkSelector _networkSelector;
    private readonly RiverSegmentExtractor _segmentExtractor;
    private readonly RiverMeanderSimulator _meanderSimulator;
    private readonly IGridTopology _gridTopology;

    public RiverNetworkExtractor(int seed, IGridTopology? gridTopology = null)
    {
        _gridTopology = gridTopology ?? new CylindricalXTopology(1, 1);
        _networkSelector = new NaturalRiverNetworkSelector();
        _segmentExtractor = new RiverSegmentExtractor(gridTopology);
        _meanderSimulator = new RiverMeanderSimulator(seed, _gridTopology);
    }

    public byte[] SelectRiverCells(
        HydrologyGenerationContext context,
        double[] hydroSurface,
        double[] physicalDischarge,
        int[] flowDirections,
        int[] basinIds,
        HashSet<int> allowedRiverBasins,
        int[] lakeIds,
        LandComponentMap landComponents,
        UpstreamAdjacency upstream) =>
        _networkSelector.SelectRiverCells(context, hydroSurface, physicalDischarge, flowDirections, basinIds, allowedRiverBasins, lakeIds, landComponents, upstream);

    public RiverTopologyGraph BuildTopology(int[] flowDirections, byte[] riverCells, int[] lakeIds, int width, int height) =>
        RiverTopologyGraph.Build(width, height, flowDirections, riverCells, lakeIds, _segmentExtractor.GridTopology);

    public List<RiverSegment> Extract(
        HydrologyGenerationContext context,
        RiverTopologyGraph topologyGraph,
        double[] hydroSurface,
        int[] flowDirections,
        double[] accumulation,
        int[] basinIds,
        int[] lakeIds,
        LandComponentMap landComponents,
        HashSet<int> validEndorheicBasins,
        List<RiverMouth> mouths,
        IReadOnlyList<LakeOutlet> outlets,
        HydrologyCatchmentRasters? catchmentRasters = null,
        AlluvialTransportResult? alluvialTransport = null) =>
        _segmentExtractor.ExtractRivers(
            context.Mask,
            context.Elevation,
            context.Topology,
            context.WaterSurfaces,
            topologyGraph,
            hydroSurface,
            flowDirections,
            accumulation,
            basinIds,
            lakeIds,
            landComponents,
            validEndorheicBasins,
            context.Options,
            mouths,
            outlets,
            context.MaritimeZones,
            catchmentRasters,
            context.GetFastGrid(),
            alluvialTransport,
            context.CrustFields,
            context.RiftProvinces,
            context.SedimentaryBasins,
            context.Climate);

    public List<RiverSegment> SimulateMeanders(
        HydrologyGenerationContext context,
        IReadOnlyList<RiverSegment> rivers,
        double[] hydroSurface,
        double[] accumulation,
        int[] lakeIds,
        double[] jitterX,
        double[] jitterY) =>
        _meanderSimulator.SimulateAll(
            rivers,
            context.Mask,
            context.Elevation,
            context.Topology,
            hydroSurface,
            accumulation,
            lakeIds,
            jitterX,
            jitterY,
            context.Options);

    public List<RiverSegment> FinalizeVisibleRivers(IReadOnlyList<RiverSegment> rivers, int width, int height, int maxEndorheicCount = int.MaxValue) =>
        FinalizeVisibleRivers(rivers, width, height, maxEndorheicCount, _segmentExtractor.GridTopology);

    public List<RiverSegment> FinalizeVisibleRivers(
        IReadOnlyList<RiverSegment> rivers,
        int width,
        int height,
        int maxEndorheicCount,
        IGridTopology? gridTopology,
        double[]? hydroSurface = null,
        MapSpatialContext? spatialContext = null,
        HydrologyCatchmentRasters? catchmentRasters = null,
        MapMask? mask = null,
        int[]? lakeIds = null) =>
        RiverSegmentExtractor.FinalizeVisibleRivers(
            rivers,
            width,
            height,
            maxEndorheicCount,
            gridTopology ?? new CylindricalXTopology(width, height),
            hydroSurface,
            spatialContext,
            catchmentRasters,
            mask,
            lakeIds);

    public List<RiverSegment> ResolveVisibleCrossings(IReadOnlyList<RiverSegment> rivers, int width) =>
        ResolveVisibleCrossings(rivers, width, _segmentExtractor.GridTopology);

    public List<RiverSegment> ResolveVisibleCrossings(IReadOnlyList<RiverSegment> rivers, int width, IGridTopology? gridTopology) =>
        VisibleRiverCrossingRepairer.ResolvePolylineCrossings(
            rivers,
            width,
            gridTopology ?? new CylindricalXTopology(width, Math.Max(1, rivers.SelectMany(r => r.Cells).Select(c => c.Y).DefaultIfEmpty().Max() + 1)));
}
