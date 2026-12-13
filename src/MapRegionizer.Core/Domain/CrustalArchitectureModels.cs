namespace MapRegionizer.Core.Domain;

/// <summary>Primary macro-crustal domain inferred from the input land/water mask before plate partitioning.</summary>
public enum BaseCrustalDomainKind : byte
{
    /// <summary>Deep oceanic basin outside the continental slope.</summary>
    DeepOcean = 0,
    /// <summary>Continental slope descending from the shelf to deep oceanic crust.</summary>
    ContinentalSlope = 1,
    /// <summary>Submerged continental shelf bordering land.</summary>
    ContinentalShelf = 2,
    /// <summary>Inland lake or sea resting on continental crust.</summary>
    InlandWater = 3,
    /// <summary>Accretionary or marginal continental crust outside ancient craton cores.</summary>
    ContinentalMargin = 4,
    /// <summary>Ancient stabilized continental craton domain.</summary>
    Craton = 5
}

/// <summary>Connected continental or island land component with physical surface area.</summary>
/// <param name="Id">Unique 1-based component identifier.</param>
/// <param name="RepresentativeCell">Deepest-interior land cell guaranteed to lie on land.</param>
/// <param name="CellCount">Number of grid cells belonging to the component.</param>
/// <param name="AreaKm2">Physical surface area of the component in square kilometers.</param>
/// <param name="IsMajorContinent">Whether the component is large enough to host ancient craton cores.</param>
public sealed record ContinentalComponent(
    int Id,
    GridPoint RepresentativeCell,
    int CellCount,
    double AreaKm2,
    bool IsMajorContinent);

/// <summary>Ancient continental craton nucleus placed within a major continent.</summary>
/// <param name="Id">Unique 1-based craton identifier.</param>
/// <param name="LandComponentId">Owning <see cref="ContinentalComponent.Id"/>.</param>
/// <param name="Center">Interior land grid cell marking the craton nucleus.</param>
/// <param name="AreaKm2">Physical area of the stabilized craton domain in square kilometers.</param>
/// <param name="CellCount">Number of grid cells assigned to this craton.</param>
/// <param name="FormationAgeMa">Characteristic formation age in millions of years (Archean to Paleoproterozoic).</param>
/// <param name="LithosphereThicknessKm">Characteristic cold lithospheric keel thickness in kilometers.</param>
/// <param name="IsShieldDominant">Whether exposed crystalline shield dominates over platform sedimentary cover.</param>
public sealed record CratonCore(
    int Id,
    int LandComponentId,
    GridPoint Center,
    double AreaKm2,
    int CellCount,
    double FormationAgeMa,
    double LithosphereThicknessKm,
    bool IsShieldDominant);

/// <summary>Candidate ancient suture or accretion boundary between adjacent continental crustal blocks.</summary>
/// <param name="Id">Unique 1-based suture candidate identifier.</param>
/// <param name="BlockA">First continental block identifier (lower ID).</param>
/// <param name="BlockB">Second continental block identifier (higher ID).</param>
/// <param name="IsInterCratonic"><see langword="true"/> when both adjacent blocks are craton cores; <see langword="false"/> for craton-to-margin accretion sutures.</param>
/// <param name="Points">Ordered grid cells tracing the suture boundary.</param>
public sealed record PaleoSutureCandidate(
    int Id,
    int BlockA,
    int BlockB,
    bool IsInterCratonic,
    IReadOnlyList<GridPoint> Points);

/// <summary>
/// Row-major (<c>y * Width + x</c>) macro-crustal architecture extracted from the input mask in physical
/// kilometers: distances to land/ocean, oceanic medial axes, physical shelves, craton cores, continental
/// blocks, and candidate ancient sutures.
/// </summary>
public sealed class CrustalArchitectureMap
{
    private readonly double[] _distanceToLandKm;
    private readonly double[] _distanceToWaterKm;
    private readonly double[] _oceanMedialAxisScore;
    private readonly byte[] _baseDomain;
    private readonly int[] _landComponentId;
    private readonly int[] _cratonId;
    private readonly int[] _continentalBlockId;
    private readonly double[] _cratonShieldExposure;

    /// <summary>Grid width in cells.</summary>
    public int Width { get; }
    /// <summary>Grid height in cells.</summary>
    public int Height { get; }
    /// <summary>Classified connected continental and island land components.</summary>
    public IReadOnlyList<ContinentalComponent> LandComponents { get; }
    /// <summary>Ancient craton cores distributed inside major continents.</summary>
    public IReadOnlyList<CratonCore> Cratons { get; }
    /// <summary>Candidate inter-cratonic and accretionary paleo-sutures.</summary>
    public IReadOnlyList<PaleoSutureCandidate> PaleoSutures { get; }

    /// <summary>Initializes a new <see cref="CrustalArchitectureMap"/> from validated row-major rasters.</summary>
    public CrustalArchitectureMap(
        int width,
        int height,
        IReadOnlyList<ContinentalComponent> landComponents,
        IReadOnlyList<CratonCore> cratons,
        IReadOnlyList<PaleoSutureCandidate> paleoSutures,
        double[] distanceToLandKm,
        double[] distanceToWaterKm,
        double[] oceanMedialAxisScore,
        byte[] baseDomain,
        int[] landComponentId,
        int[] cratonId,
        int[] continentalBlockId,
        double[]? cratonShieldExposure = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentNullException.ThrowIfNull(landComponents);
        ArgumentNullException.ThrowIfNull(cratons);
        ArgumentNullException.ThrowIfNull(paleoSutures);

        var expectedLength = width * height;
        ValidateLength(distanceToLandKm, expectedLength, nameof(distanceToLandKm));
        ValidateLength(distanceToWaterKm, expectedLength, nameof(distanceToWaterKm));
        ValidateLength(oceanMedialAxisScore, expectedLength, nameof(oceanMedialAxisScore));
        ValidateLength(baseDomain, expectedLength, nameof(baseDomain));
        ValidateLength(landComponentId, expectedLength, nameof(landComponentId));
        ValidateLength(cratonId, expectedLength, nameof(cratonId));
        ValidateLength(continentalBlockId, expectedLength, nameof(continentalBlockId));
        cratonShieldExposure ??= new double[expectedLength];
        ValidateLength(cratonShieldExposure, expectedLength, nameof(cratonShieldExposure));

        Width = width;
        Height = height;
        LandComponents = landComponents;
        Cratons = cratons;
        PaleoSutures = paleoSutures;
        _distanceToLandKm = distanceToLandKm;
        _distanceToWaterKm = distanceToWaterKm;
        _oceanMedialAxisScore = oceanMedialAxisScore;
        _baseDomain = baseDomain;
        _landComponentId = landComponentId;
        _cratonId = cratonId;
        _continentalBlockId = continentalBlockId;
        _cratonShieldExposure = cratonShieldExposure;
    }

    /// <summary>Returns physical distance in kilometers from the nearest continental/land cell at <c>(x, y)</c>.</summary>
    public double GetDistanceToLandKm(int x, int y) => _distanceToLandKm[y * Width + x];
    /// <summary>Returns physical distance in kilometers from the nearest continental/land cell at <paramref name="point"/>.</summary>
    public double GetDistanceToLandKm(GridPoint point) => GetDistanceToLandKm(point.X, point.Y);

    /// <summary>Returns physical distance in kilometers from the nearest oceanic water cell at <c>(x, y)</c>.</summary>
    public double GetDistanceToWaterKm(int x, int y) => _distanceToWaterKm[y * Width + x];
    /// <summary>Returns physical distance in kilometers from the nearest oceanic water cell at <paramref name="point"/>.</summary>
    public double GetDistanceToWaterKm(GridPoint point) => GetDistanceToWaterKm(point.X, point.Y);

    /// <summary>Returns oceanic medial-axis ridge prominence in <c>[0, 1]</c> at <c>(x, y)</c>.</summary>
    public double GetOceanMedialAxisScore(int x, int y) => _oceanMedialAxisScore[y * Width + x];
    /// <summary>Returns oceanic medial-axis ridge prominence in <c>[0, 1]</c> at <paramref name="point"/>.</summary>
    public double GetOceanMedialAxisScore(GridPoint point) => GetOceanMedialAxisScore(point.X, point.Y);

    /// <summary>Returns the primary <see cref="BaseCrustalDomainKind"/> at <c>(x, y)</c>.</summary>
    public BaseCrustalDomainKind GetBaseDomain(int x, int y) => (BaseCrustalDomainKind)_baseDomain[y * Width + x];
    /// <summary>Returns the primary <see cref="BaseCrustalDomainKind"/> at <paramref name="point"/>.</summary>
    public BaseCrustalDomainKind GetBaseDomain(GridPoint point) => GetBaseDomain(point.X, point.Y);

    /// <summary>Returns the 1-based <see cref="ContinentalComponent.Id"/> at <c>(x, y)</c>, or <c>0</c> on oceanic water.</summary>
    public int GetLandComponentId(int x, int y) => _landComponentId[y * Width + x];
    /// <summary>Returns the 1-based <see cref="ContinentalComponent.Id"/> at <paramref name="point"/>, or <c>0</c> on oceanic water.</summary>
    public int GetLandComponentId(GridPoint point) => GetLandComponentId(point.X, point.Y);

    /// <summary>Returns the 1-based <see cref="CratonCore.Id"/> at <c>(x, y)</c>, or <c>0</c> outside cratons.</summary>
    public int GetCratonId(int x, int y) => _cratonId[y * Width + x];
    /// <summary>Returns the 1-based <see cref="CratonCore.Id"/> at <paramref name="point"/>, or <c>0</c> outside cratons.</summary>
    public int GetCratonId(GridPoint point) => GetCratonId(point.X, point.Y);

    /// <summary>Returns the 1-based continental crustal block ID at <c>(x, y)</c>, or <c>0</c> on oceanic water.</summary>
    public int GetContinentalBlockId(int x, int y) => _continentalBlockId[y * Width + x];
    /// <summary>Returns the 1-based continental crustal block ID at <paramref name="point"/>, or <c>0</c> on oceanic water.</summary>
    public int GetContinentalBlockId(GridPoint point) => GetContinentalBlockId(point.X, point.Y);

    /// <summary>Returns normalized crystalline shield exposure in <c>[0, 1]</c> at <c>(x, y)</c> (<c>&gt;= 0.5</c> denotes exposed shield within a craton; <c>0</c> outside cratons).</summary>
    public double GetCratonShieldExposure(int x, int y) => _cratonShieldExposure[y * Width + x];
    /// <summary>Returns normalized crystalline shield exposure in <c>[0, 1]</c> at <paramref name="point"/>.</summary>
    public double GetCratonShieldExposure(GridPoint point) => GetCratonShieldExposure(point.X, point.Y);

    /// <summary>Returns <see langword="true"/> when <c>(x, y)</c> belongs to an exposed crystalline craton shield.</summary>
    public bool IsCratonShield(int x, int y)
    {
        var idx = y * Width + x;
        return _cratonId[idx] > 0 && _cratonShieldExposure[idx] >= 0.5;
    }

    /// <summary>Returns <see langword="true"/> when <paramref name="point"/> belongs to an exposed crystalline craton shield.</summary>
    public bool IsCratonShield(GridPoint point) => IsCratonShield(point.X, point.Y);

    /// <summary>Returns <see langword="true"/> when <c>(x, y)</c> belongs to a sediment-covered craton platform.</summary>
    public bool IsCratonPlatform(int x, int y)
    {
        var idx = y * Width + x;
        return _cratonId[idx] > 0 && _cratonShieldExposure[idx] < 0.5;
    }

    /// <summary>Returns <see langword="true"/> when <paramref name="point"/> belongs to a sediment-covered craton platform.</summary>
    public bool IsCratonPlatform(GridPoint point) => IsCratonPlatform(point.X, point.Y);

    /// <summary>Row-major span of physical distances to land in kilometers.</summary>
    public ReadOnlySpan<double> DistanceToLandKmSpan => _distanceToLandKm;
    /// <summary>Row-major span of physical distances to oceanic water in kilometers.</summary>
    public ReadOnlySpan<double> DistanceToWaterKmSpan => _distanceToWaterKm;
    /// <summary>Row-major span of oceanic medial-axis ridge scores in <c>[0, 1]</c>.</summary>
    public ReadOnlySpan<double> OceanMedialAxisScoreSpan => _oceanMedialAxisScore;
    /// <summary>Row-major span of raw <see cref="BaseCrustalDomainKind"/> byte values.</summary>
    public ReadOnlySpan<byte> BaseDomainSpan => _baseDomain;
    /// <summary>Row-major span of land-component IDs.</summary>
    public ReadOnlySpan<int> LandComponentIdSpan => _landComponentId;
    /// <summary>Row-major span of craton IDs.</summary>
    public ReadOnlySpan<int> CratonIdSpan => _cratonId;
    /// <summary>Row-major span of continental crustal block IDs.</summary>
    public ReadOnlySpan<int> ContinentalBlockIdSpan => _continentalBlockId;
    /// <summary>Row-major span of normalized craton shield exposure values in <c>[0, 1]</c>.</summary>
    public ReadOnlySpan<double> CratonShieldExposureSpan => _cratonShieldExposure;

    private static void ValidateLength<T>(T[] array, int expectedLength, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(array, parameterName);
        if (array.Length != expectedLength)
            throw new ArgumentException($"Array length must be {expectedLength}.", parameterName);
    }
}
