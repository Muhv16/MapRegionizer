namespace MapRegionizer.Core.Domain;

/// <summary>
/// Row-major (<c>y * Width + x</c>) rasters of land elevation and ocean bathymetry (in meters), terrain classes,
/// roughness/erosion masks, and optional lake water surfaces.
/// </summary>
public sealed class ElevationMap
{
    private readonly double[] _elevationMeters;
    private readonly double[] _bedElevationMeters;
    private readonly double[] _waterSurfaceMeters;
    private readonly double[] _baseElevationMeters;
    private readonly double[] _tectonicElevationMeters;
    private readonly double[] _roughness;
    private readonly double[] _erosionMask;
    private readonly byte[] _terrainClasses;
    private readonly double[] _mountainPassPotential;
    private readonly double[] _ridgeContinuity;
    private readonly double[] _foothillInfluence;
    private readonly double[] _basinInfluence;

    /// <summary>Grid width in cells.</summary>
    public int Width { get; }
    /// <summary>Grid height in cells.</summary>
    public int Height { get; }

    /// <summary>Initializes a new <see cref="ElevationMap"/> from row-major arrays of length <c>width * height</c>.</summary>
    public ElevationMap(
        int width,
        int height,
        double[] elevationMeters,
        double[] baseElevationMeters,
        double[] tectonicElevationMeters,
        double[] roughness,
        double[] erosionMask,
        byte[] terrainClasses,
        double[] mountainPassPotential,
        double[] ridgeContinuity,
        double[] foothillInfluence,
        double[] basinInfluence,
        double[]? bedElevationMeters = null,
        double[]? waterSurfaceMeters = null,
        WaterSurfaceMap? waterSurfaces = null)
    {
        var expectedLength = width * height;
        ValidateLength(elevationMeters, expectedLength, nameof(elevationMeters));
        bedElevationMeters ??= elevationMeters.ToArray();
        waterSurfaceMeters ??= Enumerable.Repeat(double.NaN, expectedLength).ToArray();
        ValidateLength(bedElevationMeters, expectedLength, nameof(bedElevationMeters));
        ValidateLength(waterSurfaceMeters, expectedLength, nameof(waterSurfaceMeters));
        ValidateLength(baseElevationMeters, expectedLength, nameof(baseElevationMeters));
        ValidateLength(tectonicElevationMeters, expectedLength, nameof(tectonicElevationMeters));
        ValidateLength(roughness, expectedLength, nameof(roughness));
        ValidateLength(erosionMask, expectedLength, nameof(erosionMask));
        ValidateLength(terrainClasses, expectedLength, nameof(terrainClasses));
        ValidateLength(mountainPassPotential, expectedLength, nameof(mountainPassPotential));
        ValidateLength(ridgeContinuity, expectedLength, nameof(ridgeContinuity));
        ValidateLength(foothillInfluence, expectedLength, nameof(foothillInfluence));
        ValidateLength(basinInfluence, expectedLength, nameof(basinInfluence));

        Width = width;
        Height = height;
        _elevationMeters = elevationMeters;
        _bedElevationMeters = bedElevationMeters;
        _waterSurfaceMeters = waterSurfaceMeters;
        _baseElevationMeters = baseElevationMeters;
        _tectonicElevationMeters = tectonicElevationMeters;
        _roughness = roughness;
        _erosionMask = erosionMask;
        _terrainClasses = terrainClasses;
        _mountainPassPotential = mountainPassPotential;
        _ridgeContinuity = ridgeContinuity;
        _foothillInfluence = foothillInfluence;
        _basinInfluence = basinInfluence;
        WaterSurfaces = waterSurfaces;
    }

    /// <summary>Optional resolved lake and inland sea water-surface map attached to this elevation grid.</summary>
    public WaterSurfaceMap? WaterSurfaces { get; }

    /// <summary>Returns the final surface elevation in meters at <c>(x, y)</c> (negative below sea level).</summary>
    public double GetElevation(int x, int y) => _elevationMeters[y * Width + x];

    /// <summary>Returns the final surface elevation in meters at <paramref name="point"/>.</summary>
    public double GetElevation(GridPoint point) => GetElevation(point.X, point.Y);

    /// <summary>Returns the underlying bed/bathymetric elevation in meters at <c>(x, y)</c> (below lake surfaces).</summary>
    public double GetBedElevation(int x, int y) => _bedElevationMeters[y * Width + x];

    /// <summary>Returns the underlying bed elevation in meters at <paramref name="point"/>.</summary>
    public double GetBedElevation(GridPoint point) => GetBedElevation(point.X, point.Y);

    /// <summary>Returns the water surface elevation in meters at <c>(x, y)</c>, or <see cref="double.NaN"/> for dry cells.</summary>
    public double GetWaterSurface(int x, int y) => _waterSurfaceMeters[y * Width + x];

    /// <summary>Returns the water surface elevation in meters at <paramref name="point"/>, or <see cref="double.NaN"/>.</summary>
    public double GetWaterSurface(GridPoint point) => GetWaterSurface(point.X, point.Y);

    /// <summary>Returns <see langword="true"/> if <c>(x, y)</c> has a finite water surface elevation.</summary>
    public bool HasWaterSurface(int x, int y) => !double.IsNaN(GetWaterSurface(x, y));

    /// <summary>Returns <see langword="true"/> if <paramref name="point"/> has a finite water surface elevation.</summary>
    public bool HasWaterSurface(GridPoint point) => HasWaterSurface(point.X, point.Y);

    /// <summary>Returns the pre-tectonic base elevation in meters at <c>(x, y)</c>.</summary>
    public double GetBaseElevation(int x, int y) => _baseElevationMeters[y * Width + x];

    /// <summary>Returns the pre-tectonic base elevation in meters at <paramref name="point"/>.</summary>
    public double GetBaseElevation(GridPoint point) => GetBaseElevation(point.X, point.Y);

    /// <summary>Returns the tectonic uplift/subsidence contribution in meters at <c>(x, y)</c>.</summary>
    public double GetTectonicElevation(int x, int y) => _tectonicElevationMeters[y * Width + x];

    /// <summary>Returns the tectonic elevation contribution in meters at <paramref name="point"/>.</summary>
    public double GetTectonicElevation(GridPoint point) => GetTectonicElevation(point.X, point.Y);

    /// <summary>Returns normalized surface roughness in <c>[0, 1]</c> at <c>(x, y)</c>.</summary>
    public double GetRoughness(int x, int y) => _roughness[y * Width + x];

    /// <summary>Returns normalized surface roughness in <c>[0, 1]</c> at <paramref name="point"/>.</summary>
    public double GetRoughness(GridPoint point) => GetRoughness(point.X, point.Y);

    /// <summary>Returns normalized erosion intensity in <c>[0, 1]</c> at <c>(x, y)</c>.</summary>
    public double GetErosionMask(int x, int y) => _erosionMask[y * Width + x];

    /// <summary>Returns normalized erosion intensity in <c>[0, 1]</c> at <paramref name="point"/>.</summary>
    public double GetErosionMask(GridPoint point) => GetErosionMask(point.X, point.Y);

    /// <summary>Returns the <see cref="TerrainClassKind"/> at <c>(x, y)</c>.</summary>
    public TerrainClassKind GetTerrainClass(int x, int y) => (TerrainClassKind)_terrainClasses[y * Width + x];

    /// <summary>Returns the <see cref="TerrainClassKind"/> at <paramref name="point"/>.</summary>
    public TerrainClassKind GetTerrainClass(GridPoint point) => GetTerrainClass(point.X, point.Y);

    /// <summary>Returns normalized mountain-pass potential in <c>[0, 1]</c> at <c>(x, y)</c>.</summary>
    public double GetMountainPassPotential(int x, int y) => _mountainPassPotential[y * Width + x];

    /// <summary>Returns normalized mountain-pass potential in <c>[0, 1]</c> at <paramref name="point"/>.</summary>
    public double GetMountainPassPotential(GridPoint point) => GetMountainPassPotential(point.X, point.Y);

    /// <summary>Returns normalized ridge continuity in <c>[0, 1]</c> at <c>(x, y)</c>.</summary>
    public double GetRidgeContinuity(int x, int y) => _ridgeContinuity[y * Width + x];

    /// <summary>Returns normalized ridge continuity in <c>[0, 1]</c> at <paramref name="point"/>.</summary>
    public double GetRidgeContinuity(GridPoint point) => GetRidgeContinuity(point.X, point.Y);

    /// <summary>Returns normalized foothill influence in <c>[0, 1]</c> at <c>(x, y)</c>.</summary>
    public double GetFoothillInfluence(int x, int y) => _foothillInfluence[y * Width + x];

    /// <summary>Returns normalized foothill influence in <c>[0, 1]</c> at <paramref name="point"/>.</summary>
    public double GetFoothillInfluence(GridPoint point) => GetFoothillInfluence(point.X, point.Y);

    /// <summary>Returns normalized basin influence in <c>[0, 1]</c> at <c>(x, y)</c>.</summary>
    public double GetBasinInfluence(int x, int y) => _basinInfluence[y * Width + x];

    /// <summary>Returns normalized basin influence in <c>[0, 1]</c> at <paramref name="point"/>.</summary>
    public double GetBasinInfluence(GridPoint point) => GetBasinInfluence(point.X, point.Y);

    /// <summary>Classifies <c>(x, y)</c> into a broad <see cref="ElevationZoneKind"/> band.</summary>
    public ElevationZoneKind GetZone(int x, int y)
    {
        if (HasWaterSurface(x, y))
            return GetBedElevation(x, y) <= -3000 ? ElevationZoneKind.DeepOcean : ElevationZoneKind.ShelfSea;

        var elevation = GetElevation(x, y);
        return elevation switch
        {
            <= -3000 => ElevationZoneKind.DeepOcean,
            < 0 => ElevationZoneKind.ShelfSea,
            < 180 => ElevationZoneKind.CoastalLowland,
            < 900 => ElevationZoneKind.Lowland,
            < 2200 => ElevationZoneKind.Highland,
            < 5200 => ElevationZoneKind.Mountain,
            _ => ElevationZoneKind.IceCapCandidate
        };
    }

    /// <summary>Classifies <paramref name="point"/> into a broad <see cref="ElevationZoneKind"/> band.</summary>
    public ElevationZoneKind GetZone(GridPoint point) => GetZone(point.X, point.Y);

    /// <summary>Row-major span of final surface elevations in meters.</summary>
    public ReadOnlySpan<double> ElevationMetersSpan => _elevationMeters;
    /// <summary>Row-major span of bed elevations in meters.</summary>
    public ReadOnlySpan<double> BedElevationMetersSpan => _bedElevationMeters;
    /// <summary>Row-major span of water surface elevations in meters (<see cref="double.NaN"/> for dry cells).</summary>
    public ReadOnlySpan<double> WaterSurfaceMetersSpan => _waterSurfaceMeters;
    /// <summary>Row-major span of pre-tectonic base elevations in meters.</summary>
    public ReadOnlySpan<double> BaseElevationMetersSpan => _baseElevationMeters;
    /// <summary>Row-major span of tectonic elevation contributions in meters.</summary>
    public ReadOnlySpan<double> TectonicElevationMetersSpan => _tectonicElevationMeters;
    /// <summary>Row-major span of roughness values in <c>[0, 1]</c>.</summary>
    public ReadOnlySpan<double> RoughnessSpan => _roughness;
    /// <summary>Row-major span of erosion mask values in <c>[0, 1]</c>.</summary>
    public ReadOnlySpan<double> ErosionMaskSpan => _erosionMask;
    /// <summary>Row-major span of raw <see cref="TerrainClassKind"/> byte values.</summary>
    public ReadOnlySpan<byte> TerrainClassSpan => _terrainClasses;
    /// <summary>Row-major span of mountain-pass potential values in <c>[0, 1]</c>.</summary>
    public ReadOnlySpan<double> MountainPassPotentialSpan => _mountainPassPotential;
    /// <summary>Row-major span of ridge continuity values in <c>[0, 1]</c>.</summary>
    public ReadOnlySpan<double> RidgeContinuitySpan => _ridgeContinuity;
    /// <summary>Row-major span of foothill influence values in <c>[0, 1]</c>.</summary>
    public ReadOnlySpan<double> FoothillInfluenceSpan => _foothillInfluence;
    /// <summary>Row-major span of basin influence values in <c>[0, 1]</c>.</summary>
    public ReadOnlySpan<double> BasinInfluenceSpan => _basinInfluence;

    private static void ValidateLength<T>(T[] array, int expectedLength, string parameterName)
    {
        if (array.Length != expectedLength)
            throw new ArgumentException($"Array length must be {expectedLength}", parameterName);
    }
}
