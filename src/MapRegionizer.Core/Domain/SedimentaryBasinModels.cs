namespace MapRegionizer.Core.Domain;

/// <summary>Genetic tectonic classification of a sedimentary basin.</summary>
public enum SedimentaryBasinKind : byte
{
    /// <summary>No sedimentary basin present (e.g., abyssal oceanic floor, exposed crystalline shield, or active alpine ridge crest).</summary>
    None = 0,
    /// <summary>Passive continental margin shelf, slope, and coastal prism basin (typically 2..12 km thick).</summary>
    PassiveMargin = 1,
    /// <summary>Asymmetric flexural foreland trough flanking a collisional or subduction orogen (typically 2..8 km thick).</summary>
    Foreland = 2,
    /// <summary>Broad, gently subsiding intracratonic sag basin on a craton platform outside exposed shields (typically 1..5 km thick).</summary>
    IntracratonicSag = 3,
    /// <summary>Narrow, deep high-heat-flow extensional graben basin along an active continental rift (typically 3..10 km thick).</summary>
    RiftGraben = 4,
    /// <summary>Deep buried failed-rift trough (aulacogen) extending inland from a passive margin (typically 3..10 km thick).</summary>
    Aulacogen = 5,
    /// <summary>High-heat-flow sedimentary basin in the back-arc region behind a subduction volcanic arc (typically 2..7 km thick).</summary>
    BackArc = 6,
    /// <summary>Localized intramontane sedimentary depression trapped within a broad fold belt (typically 1..4 km thick).</summary>
    Intermontane = 7
}

/// <summary>Summary metadata for a single connected sedimentary basin province.</summary>
/// <param name="Id">Unique 1-based basin identifier.</param>
/// <param name="Kind">Genetic tectonic classification of the basin.</param>
/// <param name="AgeMa">Thickness-weighted mean depositional age of the basin in Ma.</param>
/// <param name="MaxSedimentThicknessKm">Maximum sedimentary column thickness inside the basin in kilometers.</param>
/// <param name="MeanThermalMaturity">Mean Lopatin-style thermal maturity index in <c>[0, 1]</c>.</param>
/// <param name="CellCount">Number of grid cells assigned to this basin.</param>
/// <param name="Centroid">Representative grid cell guaranteed to lie within the basin.</param>
/// <param name="RelatedOrogenId">Associated <see cref="OrogenProvince.Id"/> for foreland or intermontane basins, if any.</param>
/// <param name="RelatedRiftId">Associated <see cref="RiftProvince.Id"/> for rift-graben, aulacogen, or back-arc basins, if any.</param>
public sealed record SedimentaryBasin(
    int Id,
    SedimentaryBasinKind Kind,
    double AgeMa,
    double MaxSedimentThicknessKm,
    double MeanThermalMaturity,
    int CellCount,
    GridPoint Centroid,
    int? RelatedOrogenId = null,
    int? RelatedRiftId = null);

/// <summary>
/// Row-major (<c>y * Width + x</c>) sedimentary basin layer storing basin identity, genetic kind,
/// sediment column thickness in kilometers, depositional age in Ma, and thermal maturity in <c>[0, 1]</c>
/// (<c>0..0.3</c> immature/lignite, <c>0.3..0.65</c> oil window, <c>0.65..0.88</c> gas window, <c>&gt;0.88</c> overmature/anthracite).
/// </summary>
public sealed class SedimentaryBasinMap
{
    private readonly int[] _basinId;
    private readonly byte[] _basinKind;
    private readonly double[] _sedimentThicknessKm;
    private readonly double[] _basinAgeMa;
    private readonly double[] _thermalMaturity;

    /// <summary>Grid width in cells.</summary>
    public int Width { get; }
    /// <summary>Grid height in cells.</summary>
    public int Height { get; }
    /// <summary>All connected sedimentary basin provinces on the grid.</summary>
    public IReadOnlyList<SedimentaryBasin> Basins { get; }

    /// <summary>Initializes a new <see cref="SedimentaryBasinMap"/> from validated row-major rasters.</summary>
    public SedimentaryBasinMap(
        int width,
        int height,
        IReadOnlyList<SedimentaryBasin> basins,
        int[] basinId,
        byte[] basinKind,
        double[] sedimentThicknessKm,
        double[] basinAgeMa,
        double[] thermalMaturity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentNullException.ThrowIfNull(basins);

        var expectedLength = width * height;
        ValidateLength(basinId, expectedLength, nameof(basinId));
        ValidateLength(basinKind, expectedLength, nameof(basinKind));
        ValidateLength(sedimentThicknessKm, expectedLength, nameof(sedimentThicknessKm));
        ValidateLength(basinAgeMa, expectedLength, nameof(basinAgeMa));
        ValidateLength(thermalMaturity, expectedLength, nameof(thermalMaturity));

        Width = width;
        Height = height;
        Basins = basins;
        _basinId = basinId;
        _basinKind = basinKind;
        _sedimentThicknessKm = sedimentThicknessKm;
        _basinAgeMa = basinAgeMa;
        _thermalMaturity = thermalMaturity;
    }

    /// <summary>Returns the 1-based <see cref="SedimentaryBasin.Id"/> at <c>(x, y)</c>, or <c>0</c> outside basins.</summary>
    public int GetBasinId(int x, int y) => _basinId[y * Width + x];
    /// <summary>Returns the 1-based <see cref="SedimentaryBasin.Id"/> at <paramref name="point"/>, or <c>0</c> outside basins.</summary>
    public int GetBasinId(GridPoint point) => GetBasinId(point.X, point.Y);

    /// <summary>Returns the <see cref="SedimentaryBasinKind"/> at <c>(x, y)</c>.</summary>
    public SedimentaryBasinKind GetBasinKind(int x, int y) => (SedimentaryBasinKind)_basinKind[y * Width + x];
    /// <summary>Returns the <see cref="SedimentaryBasinKind"/> at <paramref name="point"/>.</summary>
    public SedimentaryBasinKind GetBasinKind(GridPoint point) => GetBasinKind(point.X, point.Y);

    /// <summary>Returns sediment column thickness in kilometers at <c>(x, y)</c>.</summary>
    public double GetSedimentThicknessKm(int x, int y) => _sedimentThicknessKm[y * Width + x];
    /// <summary>Returns sediment column thickness in kilometers at <paramref name="point"/>.</summary>
    public double GetSedimentThicknessKm(GridPoint point) => GetSedimentThicknessKm(point.X, point.Y);

    /// <summary>Returns basin depositional age in Ma at <c>(x, y)</c>, or <see cref="double.NaN"/> outside basins.</summary>
    public double GetBasinAgeMa(int x, int y) => _basinAgeMa[y * Width + x];
    /// <summary>Returns basin depositional age in Ma at <paramref name="point"/>, or <see cref="double.NaN"/> outside basins.</summary>
    public double GetBasinAgeMa(GridPoint point) => GetBasinAgeMa(point.X, point.Y);

    /// <summary>Returns normalized thermal maturity in <c>[0, 1]</c> at <c>(x, y)</c>.</summary>
    public double GetThermalMaturity(int x, int y) => _thermalMaturity[y * Width + x];
    /// <summary>Returns normalized thermal maturity in <c>[0, 1]</c> at <paramref name="point"/>.</summary>
    public double GetThermalMaturity(GridPoint point) => GetThermalMaturity(point.X, point.Y);

    /// <summary>Row-major span of 1-based sedimentary basin IDs (<c>0</c> outside basins).</summary>
    public ReadOnlySpan<int> BasinIdSpan => _basinId;
    /// <summary>Row-major span of raw <see cref="SedimentaryBasinKind"/> byte values.</summary>
    public ReadOnlySpan<byte> BasinKindSpan => _basinKind;
    /// <summary>Row-major span of sediment column thicknesses in kilometers.</summary>
    public ReadOnlySpan<double> SedimentThicknessKmSpan => _sedimentThicknessKm;
    /// <summary>Row-major span of basin depositional ages in Ma (<see cref="double.NaN"/> outside basins).</summary>
    public ReadOnlySpan<double> BasinAgeMaSpan => _basinAgeMa;
    /// <summary>Row-major span of normalized thermal maturity values in <c>[0, 1]</c>.</summary>
    public ReadOnlySpan<double> ThermalMaturitySpan => _thermalMaturity;

    private static void ValidateLength<T>(T[] array, int expectedLength, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(array, parameterName);
        if (array.Length != expectedLength)
            throw new ArgumentException($"Array length must be {expectedLength}.", parameterName);
    }
}
