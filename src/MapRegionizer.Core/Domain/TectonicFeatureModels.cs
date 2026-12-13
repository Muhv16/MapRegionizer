namespace MapRegionizer.Core.Domain;

/// <summary>
/// Row-major (<c>y * Width + x</c>) tectonic scalar fields (uplift, subsidence, volcanism, seismicity, heat flow,
/// sediment supply) paired with discrete <see cref="TectonicFeature"/> and <see cref="TectonicIsland"/> lists.
/// </summary>
public sealed class TectonicFeatureMap
{
    private readonly double[] _uplift;
    private readonly double[] _subsidence;
    private readonly double[] _volcanism;
    private readonly double[] _seismicity;
    private readonly double[] _heatFlow;
    private readonly double[] _sedimentSupply;

    /// <summary>Grid width in cells.</summary>
    public int Width { get; }
    /// <summary>Grid height in cells.</summary>
    public int Height { get; }
    /// <summary>Discrete tectonic features (ridges, trenches, arcs, rifts, hotspots, orogens).</summary>
    public IReadOnlyList<TectonicFeature> Features { get; }
    /// <summary>Synthesized volcanic and tectonic islands.</summary>
    public IReadOnlyList<TectonicIsland> Islands { get; }

    /// <summary>Initializes a new <see cref="TectonicFeatureMap"/> from row-major scalar arrays of length <c>width * height</c>.</summary>
    public TectonicFeatureMap(
        int width,
        int height,
        IReadOnlyList<TectonicFeature> features,
        IReadOnlyList<TectonicIsland> islands,
        double[] uplift,
        double[] subsidence,
        double[] volcanism,
        double[] seismicity,
        double[] heatFlow,
        double[] sedimentSupply)
    {
        var expectedLength = width * height;
        CrustFieldMapValidateLength(uplift, expectedLength, nameof(uplift));
        CrustFieldMapValidateLength(subsidence, expectedLength, nameof(subsidence));
        CrustFieldMapValidateLength(volcanism, expectedLength, nameof(volcanism));
        CrustFieldMapValidateLength(seismicity, expectedLength, nameof(seismicity));
        CrustFieldMapValidateLength(heatFlow, expectedLength, nameof(heatFlow));
        CrustFieldMapValidateLength(sedimentSupply, expectedLength, nameof(sedimentSupply));

        Width = width;
        Height = height;
        Features = features;
        Islands = islands;
        _uplift = uplift;
        _subsidence = subsidence;
        _volcanism = volcanism;
        _seismicity = seismicity;
        _heatFlow = heatFlow;
        _sedimentSupply = sedimentSupply;
    }

    /// <summary>Returns tectonic uplift intensity at <c>(x, y)</c>.</summary>
    public double GetUplift(int x, int y) => _uplift[y * Width + x];

    /// <summary>Returns tectonic subsidence intensity at <c>(x, y)</c>.</summary>
    public double GetSubsidence(int x, int y) => _subsidence[y * Width + x];

    /// <summary>Returns volcanic activity intensity at <c>(x, y)</c>.</summary>
    public double GetVolcanism(int x, int y) => _volcanism[y * Width + x];

    /// <summary>Returns seismic activity intensity at <c>(x, y)</c>.</summary>
    public double GetSeismicity(int x, int y) => _seismicity[y * Width + x];

    /// <summary>Returns geothermal heat-flow intensity at <c>(x, y)</c>.</summary>
    public double GetHeatFlow(int x, int y) => _heatFlow[y * Width + x];

    /// <summary>Returns tectonic sediment-supply intensity at <c>(x, y)</c>.</summary>
    public double GetSedimentSupply(int x, int y) => _sedimentSupply[y * Width + x];

    /// <summary>Row-major span of uplift field values.</summary>
    public ReadOnlySpan<double> UpliftSpan => _uplift;
    /// <summary>Row-major span of subsidence field values.</summary>
    public ReadOnlySpan<double> SubsidenceSpan => _subsidence;
    /// <summary>Row-major span of volcanism field values.</summary>
    public ReadOnlySpan<double> VolcanismSpan => _volcanism;
    /// <summary>Row-major span of seismicity field values.</summary>
    public ReadOnlySpan<double> SeismicitySpan => _seismicity;
    /// <summary>Row-major span of heat-flow field values.</summary>
    public ReadOnlySpan<double> HeatFlowSpan => _heatFlow;
    /// <summary>Row-major span of sediment-supply field values.</summary>
    public ReadOnlySpan<double> SedimentSupplySpan => _sedimentSupply;

    private static void CrustFieldMapValidateLength<T>(T[] array, int expectedLength, string parameterName)
    {
        if (array.Length != expectedLength)
            throw new ArgumentException($"Array length must be {expectedLength}", parameterName);
    }
}

/// <summary>Discrete linear or point tectonic feature synthesized from plate boundaries or history.</summary>
/// <param name="Id">Unique feature identifier.</param>
/// <param name="Kind">Feature classification.</param>
/// <param name="Points">Grid cells belonging to the feature.</param>
/// <param name="Age">Feature age in Ma.</param>
/// <param name="Intensity">Normalized intensity.</param>
/// <param name="SourceSegmentId">Originating <see cref="PlateBoundarySegment.Id"/>, if derived from a boundary segment.</param>
public sealed record TectonicFeature(
    int Id,
    TectonicFeatureKind Kind,
    IReadOnlyList<GridPoint> Points,
    double Age,
    double Intensity,
    int? SourceSegmentId = null);

/// <summary>Synthesized volcanic or tectonic island marker.</summary>
/// <param name="Center">Island center grid cell.</param>
/// <param name="Kind">Geological island origin.</param>
/// <param name="Area">Estimated island area in grid cells.</param>
/// <param name="PlateId">Host tectonic plate identifier.</param>
public sealed record TectonicIsland(
    GridPoint Center,
    IslandKind Kind,
    double Area,
    TectonicPlateId PlateId);
