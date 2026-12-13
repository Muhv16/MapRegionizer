namespace MapRegionizer.Core.Domain;

/// <summary>
/// Row-major (<c>y * Width + x</c>) rasters of crust types, coastal zones, and geological event ages (in Ma;
/// <see cref="double.NaN"/> where an age is not applicable).
/// </summary>
public sealed class CrustFieldMap
{
    private readonly byte[] _crust;
    private readonly byte[] _coastalZones;
    private readonly double[] _oceanicAge;
    private readonly double[] _continentalAge;
    private readonly double[] _lastRiftingAge;
    private readonly double[] _lastOrogenyAge;
    private readonly double[] _lastVolcanismAge;

    /// <summary>Grid width in cells.</summary>
    public int Width { get; }
    /// <summary>Grid height in cells.</summary>
    public int Height { get; }

    /// <summary>Initializes a new <see cref="CrustFieldMap"/> from row-major arrays of length <c>width * height</c>.</summary>
    public CrustFieldMap(
        int width,
        int height,
        byte[] crust,
        byte[] coastalZones,
        double[] oceanicAge,
        double[] continentalAge,
        double[] lastRiftingAge,
        double[] lastOrogenyAge,
        double[] lastVolcanismAge)
    {
        var expectedLength = width * height;
        ValidateLength(crust, expectedLength, nameof(crust));
        ValidateLength(coastalZones, expectedLength, nameof(coastalZones));
        ValidateLength(oceanicAge, expectedLength, nameof(oceanicAge));
        ValidateLength(continentalAge, expectedLength, nameof(continentalAge));
        ValidateLength(lastRiftingAge, expectedLength, nameof(lastRiftingAge));
        ValidateLength(lastOrogenyAge, expectedLength, nameof(lastOrogenyAge));
        ValidateLength(lastVolcanismAge, expectedLength, nameof(lastVolcanismAge));

        Width = width;
        Height = height;
        _crust = crust;
        _coastalZones = coastalZones;
        _oceanicAge = oceanicAge;
        _continentalAge = continentalAge;
        _lastRiftingAge = lastRiftingAge;
        _lastOrogenyAge = lastOrogenyAge;
        _lastVolcanismAge = lastVolcanismAge;
    }

    /// <summary>Returns the <see cref="CrustKind"/> at <c>(x, y)</c>.</summary>
    public CrustKind GetCrust(int x, int y) => (CrustKind)_crust[y * Width + x];

    /// <summary>Returns the <see cref="CrustKind"/> at <paramref name="point"/>.</summary>
    public CrustKind GetCrust(GridPoint point) => GetCrust(point.X, point.Y);

    /// <summary>Returns the <see cref="CoastalZoneKind"/> at <c>(x, y)</c>.</summary>
    public CoastalZoneKind GetCoastalZone(int x, int y) => (CoastalZoneKind)_coastalZones[y * Width + x];

    /// <summary>Returns the <see cref="CoastalZoneKind"/> at <paramref name="point"/>.</summary>
    public CoastalZoneKind GetCoastalZone(GridPoint point) => GetCoastalZone(point.X, point.Y);

    /// <summary>Returns the oceanic crust age in Ma at <c>(x, y)</c> (<see cref="double.NaN"/> for non-oceanic cells).</summary>
    public double GetOceanicAge(int x, int y) => _oceanicAge[y * Width + x];

    /// <summary>Returns the oceanic crust age in Ma at <paramref name="point"/>.</summary>
    public double GetOceanicAge(GridPoint point) => GetOceanicAge(point.X, point.Y);

    /// <summary>Returns the continental crust age in Ma at <c>(x, y)</c>.</summary>
    public double GetContinentalAge(int x, int y) => _continentalAge[y * Width + x];

    /// <summary>Returns the continental crust age in Ma at <paramref name="point"/>.</summary>
    public double GetContinentalAge(GridPoint point) => GetContinentalAge(point.X, point.Y);

    /// <summary>Returns the age in Ma since the last rifting event at <c>(x, y)</c>.</summary>
    public double GetLastRiftingAge(int x, int y) => _lastRiftingAge[y * Width + x];

    /// <summary>Returns the age in Ma since the last rifting event at <paramref name="point"/>.</summary>
    public double GetLastRiftingAge(GridPoint point) => GetLastRiftingAge(point.X, point.Y);

    /// <summary>Returns the age in Ma since the last orogeny event at <c>(x, y)</c>.</summary>
    public double GetLastOrogenyAge(int x, int y) => _lastOrogenyAge[y * Width + x];

    /// <summary>Returns the age in Ma since the last orogeny event at <paramref name="point"/>.</summary>
    public double GetLastOrogenyAge(GridPoint point) => GetLastOrogenyAge(point.X, point.Y);

    /// <summary>Returns the age in Ma since the last volcanism event at <c>(x, y)</c>.</summary>
    public double GetLastVolcanismAge(int x, int y) => _lastVolcanismAge[y * Width + x];

    /// <summary>Returns the age in Ma since the last volcanism event at <paramref name="point"/>.</summary>
    public double GetLastVolcanismAge(GridPoint point) => GetLastVolcanismAge(point.X, point.Y);

    /// <summary>Row-major span of raw <see cref="CrustKind"/> byte values.</summary>
    public ReadOnlySpan<byte> CrustSpan => _crust;
    /// <summary>Row-major span of raw <see cref="CoastalZoneKind"/> byte values.</summary>
    public ReadOnlySpan<byte> CoastalZoneSpan => _coastalZones;
    /// <summary>Row-major span of oceanic crust ages in Ma.</summary>
    public ReadOnlySpan<double> OceanicAgeSpan => _oceanicAge;
    /// <summary>Row-major span of continental crust ages in Ma.</summary>
    public ReadOnlySpan<double> ContinentalAgeSpan => _continentalAge;
    /// <summary>Row-major span of last-rifting ages in Ma.</summary>
    public ReadOnlySpan<double> LastRiftingAgeSpan => _lastRiftingAge;
    /// <summary>Row-major span of last-orogeny ages in Ma.</summary>
    public ReadOnlySpan<double> LastOrogenyAgeSpan => _lastOrogenyAge;
    /// <summary>Row-major span of last-volcanism ages in Ma.</summary>
    public ReadOnlySpan<double> LastVolcanismAgeSpan => _lastVolcanismAge;

    private static void ValidateLength<T>(T[] array, int expectedLength, string parameterName)
    {
        if (array.Length != expectedLength)
            throw new ArgumentException($"Array length must be {expectedLength}", parameterName);
    }
}

/// <summary>Dominant magmatic association of a tectonic province or igneous event.</summary>
public enum MagmatismKind : byte
{
    /// <summary>No significant magmatic association.</summary>
    None = 0,
    /// <summary>Mid-ocean ridge basaltic (MORB) spreading magmatism.</summary>
    MidOceanRidge = 1,
    /// <summary>Oceanic intraplate hotspot / ocean-island basalt (OIB) magmatism.</summary>
    OceanHotspot = 2,
    /// <summary>Subduction-related calc-alkaline volcanic and plutonic arc magmatism.</summary>
    CalcAlkalineArc = 3,
    /// <summary>Collisional crustal-anatexis (S-type felsic) granitic magmatism.</summary>
    FelsicCollision = 4,
    /// <summary>Extensional continental rift tholeiitic or bimodal magmatism.</summary>
    TholeiiticRift = 5,
    /// <summary>Continental or oceanic large igneous province flood-basalt trap magmatism.</summary>
    FloodBasaltLip = 6,
    /// <summary>Alkaline-carbonatite intrusive complex along craton rims or aulacogens.</summary>
    AlkalineCarbonatite = 7,
    /// <summary>Deep-mantle kimberlite or lamproite pipe field on thick cold cratonic keels.</summary>
    Kimberlite = 8
}

/// <summary>Geological crust classification of a grid cell.</summary>
public enum CrustKind
{
    /// <summary>Buoyant continental crust.</summary>
    Continental,
    /// <summary>Dense oceanic crust.</summary>
    Oceanic,
    /// <summary>Submerged continental shelf crust.</summary>
    Shelf,
    /// <summary>Volcanic or island arc crust.</summary>
    Arc,
    /// <summary>Thinned continental or oceanic rift crust.</summary>
    Rift,
    /// <summary>Accreted continental terrane crust.</summary>
    Terrane
}

/// <summary>Submarine and margin classification along continental-oceanic transitions.</summary>
public enum CoastalZoneKind
{
    /// <summary>Not part of a classified coastal transition zone.</summary>
    None,
    /// <summary>Submerged continental shelf.</summary>
    Shelf,
    /// <summary>Continental slope descending to abyssal depths.</summary>
    Slope,
    /// <summary>Tectonically quiet passive continental margin.</summary>
    PassiveMargin,
    /// <summary>Tectonically active subduction or transform margin.</summary>
    ActiveMargin,
    /// <summary>Shallow epicontinental sea.</summary>
    ShallowSea
}

/// <summary>Broad elevation band derived from <see cref="ElevationMap"/> values.</summary>
public enum ElevationZoneKind
{
    /// <summary>Deep abyssal ocean (&lt;= -3000 m).</summary>
    DeepOcean,
    /// <summary>Shallow shelf sea (-3000 m to 0 m).</summary>
    ShelfSea,
    /// <summary>Low-lying coastal plains (0 m to 180 m).</summary>
    CoastalLowland,
    /// <summary>Interior lowlands (180 m to 900 m).</summary>
    Lowland,
    /// <summary>Highlands and foothills (900 m to 2200 m).</summary>
    Highland,
    /// <summary>Mountain ranges (2200 m to 5200 m).</summary>
    Mountain,
    /// <summary>Extreme high-altitude peaks (&gt;= 5200 m).</summary>
    IceCapCandidate
}

/// <summary>Fine-grained geomorphic terrain class assigned to each cell in <see cref="ElevationMap"/>.</summary>
public enum TerrainClassKind
{
    /// <summary>Open ocean floor.</summary>
    Ocean,
    /// <summary>Continental shelf seabed.</summary>
    ShelfSea,
    /// <summary>Deep submarine channel.</summary>
    DeepChannel,
    /// <summary>Shallow submarine bank or shoal.</summary>
    ShallowBank,
    /// <summary>Deep abyssal ocean basin.</summary>
    AbyssalBasin,
    /// <summary>Submarine mid-ocean ridge.</summary>
    SubmarineRidge,
    /// <summary>Deep oceanic subduction trench.</summary>
    Trench,
    /// <summary>Submarine strait seabed.</summary>
    StraitDepth,
    /// <summary>Inland sea bathymetry.</summary>
    InlandSeaDepth,
    /// <summary>Coastal beach strip.</summary>
    Beach,
    /// <summary>Flat coastal plain.</summary>
    CoastalPlain,
    /// <summary>Fluvial alluvial plain.</summary>
    AlluvialPlain,
    /// <summary>General interior lowland.</summary>
    InteriorLowland,
    /// <summary>Low-lying sedimentary basin.</summary>
    SedimentaryBasin,
    /// <summary>Arid or endorheic dry basin.</summary>
    DryBasin,
    /// <summary>Low-slope coastal delta candidate.</summary>
    DeltaCandidate,
    /// <summary>Elevated arid plateau candidate.</summary>
    DesertPlateauCandidate,
    /// <summary>Highland terrain.</summary>
    Highland,
    /// <summary>Mountain terrain.</summary>
    Mountain
}
