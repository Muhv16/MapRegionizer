namespace MapRegionizer.Core.Domain;

/// <summary>
/// Row-major (<c>y * Width + x</c>) rasters of crust types, coastal zones, geological event ages (in Ma;
/// <see cref="double.NaN"/> where an age is not applicable), tectonic provinces, physical crustal and lithospheric
/// thicknesses (in kilometers), magmatic associations, ophiolite suture intensities, and craton membership.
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
    private readonly byte[] _provinceKind;
    private readonly double[] _crustThicknessKm;
    private readonly double[] _lithosphereThicknessKm;
    private readonly byte[] _magmatismKind;
    private readonly double[] _magmatismIntensity;
    private readonly double[] _ophioliteIntensity;
    private readonly int[] _cratonId;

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
        double[] lastVolcanismAge,
        byte[]? provinceKind = null,
        double[]? crustThicknessKm = null,
        double[]? lithosphereThicknessKm = null,
        byte[]? magmatismKind = null,
        double[]? magmatismIntensity = null,
        double[]? ophioliteIntensity = null,
        int[]? cratonId = null)
    {
        var expectedLength = width * height;
        ValidateLength(crust, expectedLength, nameof(crust));
        ValidateLength(coastalZones, expectedLength, nameof(coastalZones));
        ValidateLength(oceanicAge, expectedLength, nameof(oceanicAge));
        ValidateLength(continentalAge, expectedLength, nameof(continentalAge));
        ValidateLength(lastRiftingAge, expectedLength, nameof(lastRiftingAge));
        ValidateLength(lastOrogenyAge, expectedLength, nameof(lastOrogenyAge));
        ValidateLength(lastVolcanismAge, expectedLength, nameof(lastVolcanismAge));

        provinceKind ??= new byte[expectedLength];
        crustThicknessKm ??= new double[expectedLength];
        lithosphereThicknessKm ??= new double[expectedLength];
        magmatismKind ??= new byte[expectedLength];
        magmatismIntensity ??= new double[expectedLength];
        ophioliteIntensity ??= new double[expectedLength];
        cratonId ??= new int[expectedLength];

        ValidateLength(provinceKind, expectedLength, nameof(provinceKind));
        ValidateLength(crustThicknessKm, expectedLength, nameof(crustThicknessKm));
        ValidateLength(lithosphereThicknessKm, expectedLength, nameof(lithosphereThicknessKm));
        ValidateLength(magmatismKind, expectedLength, nameof(magmatismKind));
        ValidateLength(magmatismIntensity, expectedLength, nameof(magmatismIntensity));
        ValidateLength(ophioliteIntensity, expectedLength, nameof(ophioliteIntensity));
        ValidateLength(cratonId, expectedLength, nameof(cratonId));

        Width = width;
        Height = height;
        _crust = crust;
        _coastalZones = coastalZones;
        _oceanicAge = oceanicAge;
        _continentalAge = continentalAge;
        _lastRiftingAge = lastRiftingAge;
        _lastOrogenyAge = lastOrogenyAge;
        _lastVolcanismAge = lastVolcanismAge;
        _provinceKind = provinceKind;
        _crustThicknessKm = crustThicknessKm;
        _lithosphereThicknessKm = lithosphereThicknessKm;
        _magmatismKind = magmatismKind;
        _magmatismIntensity = magmatismIntensity;
        _ophioliteIntensity = ophioliteIntensity;
        _cratonId = cratonId;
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

    /// <summary>Returns the authoritative <see cref="TectonicProvinceKind"/> at <c>(x, y)</c>.</summary>
    public TectonicProvinceKind GetProvinceKind(int x, int y) => (TectonicProvinceKind)_provinceKind[y * Width + x];

    /// <summary>Returns the authoritative <see cref="TectonicProvinceKind"/> at <paramref name="point"/>.</summary>
    public TectonicProvinceKind GetProvinceKind(GridPoint point) => GetProvinceKind(point.X, point.Y);

    /// <summary>Returns physical crustal thickness in kilometers at <c>(x, y)</c>.</summary>
    public double GetCrustThicknessKm(int x, int y) => _crustThicknessKm[y * Width + x];

    /// <summary>Returns physical crustal thickness in kilometers at <paramref name="point"/>.</summary>
    public double GetCrustThicknessKm(GridPoint point) => GetCrustThicknessKm(point.X, point.Y);

    /// <summary>Returns physical lithospheric thickness in kilometers at <c>(x, y)</c>.</summary>
    public double GetLithosphereThicknessKm(int x, int y) => _lithosphereThicknessKm[y * Width + x];

    /// <summary>Returns physical lithospheric thickness in kilometers at <paramref name="point"/>.</summary>
    public double GetLithosphereThicknessKm(GridPoint point) => GetLithosphereThicknessKm(point.X, point.Y);

    /// <summary>Returns the dominant <see cref="MagmatismKind"/> at <c>(x, y)</c>.</summary>
    public MagmatismKind GetMagmatismKind(int x, int y) => (MagmatismKind)_magmatismKind[y * Width + x];

    /// <summary>Returns the dominant <see cref="MagmatismKind"/> at <paramref name="point"/>.</summary>
    public MagmatismKind GetMagmatismKind(GridPoint point) => GetMagmatismKind(point.X, point.Y);

    /// <summary>Returns normalized magmatic intensity in <c>[0, 1]</c> at <c>(x, y)</c>.</summary>
    public double GetMagmatismIntensity(int x, int y) => _magmatismIntensity[y * Width + x];

    /// <summary>Returns normalized magmatic intensity in <c>[0, 1]</c> at <paramref name="point"/>.</summary>
    public double GetMagmatismIntensity(GridPoint point) => GetMagmatismIntensity(point.X, point.Y);

    /// <summary>Returns normalized ophiolite suture intensity in <c>[0, 1]</c> at <c>(x, y)</c>.</summary>
    public double GetOphioliteIntensity(int x, int y) => _ophioliteIntensity[y * Width + x];

    /// <summary>Returns normalized ophiolite suture intensity in <c>[0, 1]</c> at <paramref name="point"/>.</summary>
    public double GetOphioliteIntensity(GridPoint point) => GetOphioliteIntensity(point.X, point.Y);

    /// <summary>Returns the 1-based <see cref="CratonCore.Id"/> at <c>(x, y)</c>, or <c>0</c> outside cratons.</summary>
    public int GetCratonId(int x, int y) => _cratonId[y * Width + x];

    /// <summary>Returns the 1-based <see cref="CratonCore.Id"/> at <paramref name="point"/>, or <c>0</c> outside cratons.</summary>
    public int GetCratonId(GridPoint point) => GetCratonId(point.X, point.Y);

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
    /// <summary>Row-major span of raw <see cref="TectonicProvinceKind"/> byte values.</summary>
    public ReadOnlySpan<byte> ProvinceKindSpan => _provinceKind;
    /// <summary>Row-major span of physical crustal thickness values in kilometers.</summary>
    public ReadOnlySpan<double> CrustThicknessKmSpan => _crustThicknessKm;
    /// <summary>Row-major span of physical lithospheric thickness values in kilometers.</summary>
    public ReadOnlySpan<double> LithosphereThicknessKmSpan => _lithosphereThicknessKm;
    /// <summary>Row-major span of raw <see cref="MagmatismKind"/> byte values.</summary>
    public ReadOnlySpan<byte> MagmatismKindSpan => _magmatismKind;
    /// <summary>Row-major span of normalized magmatic intensity values in <c>[0, 1]</c>.</summary>
    public ReadOnlySpan<double> MagmatismIntensitySpan => _magmatismIntensity;
    /// <summary>Row-major span of normalized ophiolite suture intensity values in <c>[0, 1]</c>.</summary>
    public ReadOnlySpan<double> OphioliteIntensitySpan => _ophioliteIntensity;
    /// <summary>Row-major span of 1-based craton IDs (<c>0</c> outside cratons).</summary>
    public ReadOnlySpan<int> CratonIdSpan => _cratonId;

    private static void ValidateLength<T>(T[] array, int expectedLength, string parameterName)
    {
        if (array.Length != expectedLength)
            throw new ArgumentException($"Array length must be {expectedLength}", parameterName);
    }
}

/// <summary>Authoritative geological and tectonic province classification of a grid cell.</summary>
public enum TectonicProvinceKind : byte
{
    /// <summary>Deep abyssal oceanic plain away from spreading ridges, trenches, arcs, and plateaus.</summary>
    OceanicAbyssal = 0,
    /// <summary>Active oceanic mid-ocean spreading ridge axis and crest.</summary>
    MidOceanRidge = 1,
    /// <summary>Deep oceanic subduction trench trough.</summary>
    OceanicTrench = 2,
    /// <summary>Subduction-related oceanic island arc ridge.</summary>
    OceanicArc = 3,
    /// <summary>Thickened oceanic basaltic plateau formed by plume volcanism.</summary>
    OceanicPlateau = 4,
    /// <summary>Extensional oceanic back-arc basin behind a subduction arc.</summary>
    BackArcOceanic = 5,
    /// <summary>Tectonically quiet passive continental margin, shelf, or coastal prism.</summary>
    PassiveMarginShelf = 6,
    /// <summary>Tectonically active subduction or transform continental margin.</summary>
    ActiveMargin = 7,
    /// <summary>Exposed ancient crystalline craton shield with minimal sedimentary cover.</summary>
    CratonShield = 8,
    /// <summary>Stable ancient craton platform beneath thin-to-moderate sedimentary cover.</summary>
    CratonPlatform = 9,
    /// <summary>Archean or early Paleoproterozoic greenstone belt hosted inside an ancient craton.</summary>
    GreenstoneBelt = 10,
    /// <summary>Active Cenozoic/Alpine collisional, transpressional, or accretionary mountain belt.</summary>
    ActiveCollisionalOrogen = 11,
    /// <summary>Active Cenozoic/Alpine Andean/Cordilleran continental subduction magmatic-arc orogen.</summary>
    ActiveSubductionOrogen = 12,
    /// <summary>Pre-Alpine ancient fold belt (Mesozoic, Hercynian, Caledonian, Baikalian, or Precambrian), including reactivated sutures.</summary>
    AncientFoldBelt = 13,
    /// <summary>Ocean-closure ophiolite suture sliver preserved along a collisional or accretionary axis.</summary>
    OphioliteSuture = 14,
    /// <summary>Active continental extensional rift valley or diffuse rifting belt.</summary>
    ContinentalRift = 15,
    /// <summary>Ancient buried failed continental rift arm (aulacogen).</summary>
    Aulacogen = 16,
    /// <summary>Asymmetric flexural foreland sedimentary basin flanking an active or ancient fold belt.</summary>
    ForelandBasin = 17,
    /// <summary>Broad intracratonic platform sag sedimentary basin (syneclise).</summary>
    IntracratonicBasin = 18,
    /// <summary>Continental or marginal sedimentary basin in the back-arc region behind a subduction arc.</summary>
    BackArcBasin = 19,
    /// <summary>Localized sedimentary depression enclosed inside a wide fold belt.</summary>
    IntermontaneBasin = 20,
    /// <summary>Continental large igneous province (flood-basalt trap plateau).</summary>
    LargeIgneousProvince = 21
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
    /// <summary>Deep abyssal ocean (&lt;= -2200 m).</summary>
    DeepOcean,
    /// <summary>Shallow shelf sea and upper slope (-2200 m to 0 m).</summary>
    ShelfSea,
    /// <summary>Low-lying coastal plains (0 m to 180 m).</summary>
    CoastalLowland,
    /// <summary>Interior lowlands (180 m to 700 m).</summary>
    Lowland,
    /// <summary>Highlands, shields, plateaus, and foothills (700 m to 1800 m).</summary>
    Highland,
    /// <summary>Mountain ranges (1800 m to 4600 m).</summary>
    Mountain,
    /// <summary>Extreme high-altitude alpine peaks (&gt;= 4600 m).</summary>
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
