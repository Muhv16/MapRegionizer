namespace MapRegionizer.Core.Domain;

/// <summary>
/// Row-major (<c>y * Width + x</c>) plate-ID grid paired with <see cref="PlateDomain"/> descriptors.
/// </summary>
public sealed class PlateDomainMap
{
    private readonly short[] _plates;

    /// <summary>Grid width in cells.</summary>
    public int Width { get; }
    /// <summary>Grid height in cells.</summary>
    public int Height { get; }
    /// <summary>All partitioned plate domains.</summary>
    public IReadOnlyList<PlateDomain> Domains { get; }

    /// <summary>Initializes a new <see cref="PlateDomainMap"/> from a row-major plate-ID array of length <c>width * height</c>.</summary>
    public PlateDomainMap(int width, int height, short[] plates, IReadOnlyList<PlateDomain> domains)
    {
        if (plates.Length != width * height)
            throw new ArgumentException($"Plates array length must be {width * height}", nameof(plates));

        Width = width;
        Height = height;
        _plates = plates;
        Domains = domains;
    }

    /// <summary>Returns the <see cref="TectonicPlateId"/> at <c>(x, y)</c>.</summary>
    public TectonicPlateId GetPlate(int x, int y) => new(_plates[y * Width + x]);

    /// <summary>Returns the <see cref="TectonicPlateId"/> at <paramref name="point"/>.</summary>
    public TectonicPlateId GetPlate(GridPoint point) => GetPlate(point.X, point.Y);

    /// <summary>Row-major span of raw plate IDs.</summary>
    public ReadOnlySpan<short> PlatesSpan => _plates;
}

/// <summary>Physical and kinematic descriptor of a single tectonic plate domain.</summary>
/// <param name="Id">Unique plate identifier.</param>
/// <param name="Kind">Predominant crust kind.</param>
/// <param name="PointCount">Number of grid cells in the domain.</param>
/// <param name="Centroid">Representative grid centroid.</param>
/// <param name="Motion">2D plate velocity vector.</param>
/// <param name="Activity">Normalized tectonic activity level.</param>
/// <param name="Density">Relative lithospheric density.</param>
/// <param name="Thickness">Relative lithospheric thickness.</param>
/// <param name="MeanOceanicAge">Mean oceanic crust age in Ma, if applicable.</param>
/// <param name="IsMicroplate">Whether the domain is classified as a microplate.</param>
/// <param name="EulerPole">Optional geocentric Euler pole describing rigid-body spherical rotation.</param>
public sealed record PlateDomain(
    TectonicPlateId Id,
    TectonicPlateKind Kind,
    int PointCount,
    GridPoint Centroid,
    GridVector Motion,
    double Activity,
    double Density,
    double Thickness,
    double? MeanOceanicAge,
    bool IsMicroplate,
    EulerPole? EulerPole = null);

/// <summary>
/// Row-major (<c>y * Width + x</c>) orogenic mountain-belt scalar fields paired with <see cref="OrogenProvince"/> entries.
/// </summary>
public sealed class OrogenProvinceMap
{
    private readonly double[] _influence;
    private readonly double[] _strength;
    private readonly double[] _axis;

    /// <summary>Grid width in cells.</summary>
    public int Width { get; }
    /// <summary>Grid height in cells.</summary>
    public int Height { get; }
    /// <summary>Synthesized orogenic mountain-belt provinces.</summary>
    public IReadOnlyList<OrogenProvince> Provinces { get; }

    /// <summary>Initializes a new <see cref="OrogenProvinceMap"/> from row-major arrays of length <c>width * height</c>.</summary>
    public OrogenProvinceMap(
        int width,
        int height,
        IReadOnlyList<OrogenProvince> provinces,
        double[] influence,
        double[] strength,
        double[] axis)
    {
        var expectedLength = width * height;
        CrustFieldMapValidateLength(influence, expectedLength, nameof(influence));
        CrustFieldMapValidateLength(strength, expectedLength, nameof(strength));
        CrustFieldMapValidateLength(axis, expectedLength, nameof(axis));

        Width = width;
        Height = height;
        Provinces = provinces;
        _influence = influence;
        _strength = strength;
        _axis = axis;
    }

    /// <summary>Returns orogenic belt influence at <c>(x, y)</c>.</summary>
    public double GetInfluence(int x, int y) => _influence[y * Width + x];

    /// <summary>Returns orogenic uplift strength at <c>(x, y)</c>.</summary>
    public double GetStrength(int x, int y) => _strength[y * Width + x];

    /// <summary>Returns proximity to the orogen spine/axis at <c>(x, y)</c>.</summary>
    public double GetAxis(int x, int y) => _axis[y * Width + x];

    /// <summary>Row-major span of orogenic influence values.</summary>
    public ReadOnlySpan<double> InfluenceSpan => _influence;
    /// <summary>Row-major span of orogenic strength values.</summary>
    public ReadOnlySpan<double> StrengthSpan => _strength;
    /// <summary>Row-major span of orogenic axis proximity values.</summary>
    public ReadOnlySpan<double> AxisSpan => _axis;

    private static void CrustFieldMapValidateLength<T>(T[] array, int expectedLength, string parameterName)
    {
        if (array.Length != expectedLength)
            throw new ArgumentException($"Array length must be {expectedLength}", parameterName);
    }
}

/// <summary>Metadata for a single orogenic mountain-belt province.</summary>
/// <param name="Id">Unique province identifier.</param>
/// <param name="AxisPoints">Grid points tracing the orogen spine.</param>
/// <param name="Age">Age in Ma.</param>
/// <param name="Activity">Normalized activity level.</param>
/// <param name="MeanScore">Mean orogenic intensity score.</param>
/// <param name="BaseWidth">Characteristic half-width in grid cells.</param>
/// <param name="SourceLineamentId">Originating historical lineament ID, if any.</param>
/// <param name="SourceBoundarySegmentId">Originating plate boundary segment ID, if any.</param>
public sealed record OrogenProvince(
    int Id,
    IReadOnlyList<GridPoint> AxisPoints,
    double Age,
    double Activity,
    double MeanScore,
    double BaseWidth,
    int? SourceLineamentId = null,
    int? SourceBoundarySegmentId = null);

/// <summary>
/// Row-major (<c>y * Width + x</c>) rift scalar fields (graben, shoulder uplift, heat flow, breakup masks) paired with
/// <see cref="RiftProvince"/> entries.
/// </summary>
public sealed class RiftProvinceMap
{
    private readonly double[] _riftInfluence;
    private readonly double[] _riftAxis;
    private readonly double[] _grabenMask;
    private readonly double[] _shoulderUpliftMask;
    private readonly double[] _heatFlowMask;
    private readonly double[] _breakupMask;

    /// <summary>Grid width in cells.</summary>
    public int Width { get; }
    /// <summary>Grid height in cells.</summary>
    public int Height { get; }
    /// <summary>Synthesized rift provinces.</summary>
    public IReadOnlyList<RiftProvince> Provinces { get; }

    /// <summary>Initializes a new <see cref="RiftProvinceMap"/> from row-major arrays of length <c>width * height</c>.</summary>
    public RiftProvinceMap(
        int width,
        int height,
        IReadOnlyList<RiftProvince> provinces,
        double[] riftInfluence,
        double[] riftAxis,
        double[] grabenMask,
        double[] shoulderUpliftMask,
        double[] heatFlowMask,
        double[] breakupMask)
    {
        var expectedLength = width * height;
        ValidateLength(riftInfluence, expectedLength, nameof(riftInfluence));
        ValidateLength(riftAxis, expectedLength, nameof(riftAxis));
        ValidateLength(grabenMask, expectedLength, nameof(grabenMask));
        ValidateLength(shoulderUpliftMask, expectedLength, nameof(shoulderUpliftMask));
        ValidateLength(heatFlowMask, expectedLength, nameof(heatFlowMask));
        ValidateLength(breakupMask, expectedLength, nameof(breakupMask));

        Width = width;
        Height = height;
        Provinces = provinces;
        _riftInfluence = riftInfluence;
        _riftAxis = riftAxis;
        _grabenMask = grabenMask;
        _shoulderUpliftMask = shoulderUpliftMask;
        _heatFlowMask = heatFlowMask;
        _breakupMask = breakupMask;
    }

    /// <summary>Returns overall rift influence at <c>(x, y)</c>.</summary>
    public double GetRiftInfluence(int x, int y) => _riftInfluence[y * Width + x];

    /// <summary>Returns proximity to the rift axis at <c>(x, y)</c>.</summary>
    public double GetRiftAxis(int x, int y) => _riftAxis[y * Width + x];

    /// <summary>Returns central graben subsidence mask intensity at <c>(x, y)</c>.</summary>
    public double GetGrabenMask(int x, int y) => _grabenMask[y * Width + x];

    /// <summary>Returns rift flank/shoulder uplift mask intensity at <c>(x, y)</c>.</summary>
    public double GetShoulderUpliftMask(int x, int y) => _shoulderUpliftMask[y * Width + x];

    /// <summary>Returns rift geothermal heat-flow mask intensity at <c>(x, y)</c>.</summary>
    public double GetHeatFlowMask(int x, int y) => _heatFlowMask[y * Width + x];

    /// <summary>Returns incipient continental breakup mask intensity at <c>(x, y)</c>.</summary>
    public double GetBreakupMask(int x, int y) => _breakupMask[y * Width + x];

    /// <summary>Row-major span of rift influence values.</summary>
    public ReadOnlySpan<double> RiftInfluenceSpan => _riftInfluence;
    /// <summary>Row-major span of rift axis proximity values.</summary>
    public ReadOnlySpan<double> RiftAxisSpan => _riftAxis;
    /// <summary>Row-major span of graben subsidence mask values.</summary>
    public ReadOnlySpan<double> GrabenMaskSpan => _grabenMask;
    /// <summary>Row-major span of shoulder uplift mask values.</summary>
    public ReadOnlySpan<double> ShoulderUpliftMaskSpan => _shoulderUpliftMask;
    /// <summary>Row-major span of heat-flow mask values.</summary>
    public ReadOnlySpan<double> HeatFlowMaskSpan => _heatFlowMask;
    /// <summary>Row-major span of breakup mask values.</summary>
    public ReadOnlySpan<double> BreakupMaskSpan => _breakupMask;

    private static void ValidateLength<T>(T[] array, int expectedLength, string parameterName)
    {
        if (array.Length != expectedLength)
            throw new ArgumentException($"Array length must be {expectedLength}", parameterName);
    }
}

/// <summary>Metadata for a single extensional rift province.</summary>
/// <param name="Id">Unique province identifier.</param>
/// <param name="Kind">Extensional tectonic setting.</param>
/// <param name="AxisPoints">Grid cells along the rift axis.</param>
/// <param name="Segments">Constituent rift segments including any failed arms (aulacogens).</param>
/// <param name="Age">Age in Ma.</param>
/// <param name="Activity">Normalized activity level.</param>
/// <param name="MeanScore">Mean rift intensity score.</param>
/// <param name="BaseWidth">Characteristic half-width in grid cells.</param>
/// <param name="SourceLineamentId">Originating historical lineament ID, if any.</param>
/// <param name="SourceBoundarySegmentId">Originating plate boundary segment ID, if any.</param>
public sealed record RiftProvince(
    int Id,
    RiftProvinceKind Kind,
    IReadOnlyList<GridPoint> AxisPoints,
    IReadOnlyList<RiftProvinceSegment> Segments,
    double Age,
    double Activity,
    double MeanScore,
    double BaseWidth,
    int? SourceLineamentId = null,
    int? SourceBoundarySegmentId = null);

/// <summary>Oriented segment of a <see cref="RiftProvince"/>.</summary>
/// <param name="Center">Center grid cell of the segment.</param>
/// <param name="Direction">Unit direction vector along the rift segment.</param>
/// <param name="Length">Segment length in grid cells.</param>
/// <param name="Width">Segment width in grid cells.</param>
/// <param name="Strength">Normalized extensional strength.</param>
/// <param name="IsFailedArm">Whether this segment is a failed rift arm (aulacogen).</param>
public sealed record RiftProvinceSegment(
    GridPoint Center,
    GridVector Direction,
    double Length,
    double Width,
    double Strength,
    bool IsFailedArm);

/// <summary>Tectonic setting of a <see cref="RiftProvince"/>.</summary>
public enum RiftProvinceKind
{
    /// <summary>Intracontinental rift valley.</summary>
    ContinentalRift,
    /// <summary>Extensional back-arc basin behind a subduction arc.</summary>
    BackArcExtension,
    /// <summary>Broad diffuse crustal extension (basin-and-range style).</summary>
    DiffuseExtension
}
