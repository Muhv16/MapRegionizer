using MapRegionizer.Core.Domain;

namespace MapRegionizer.Core.Options;

/// <summary>Target coordinate system used when exporting or presenting generated geometry.</summary>
public enum OutputCoordinateSystem
{
    /// <summary>Canonical generation-space grid map units (unprojected, identity transform).</summary>
    GridMapUnits,
    /// <summary>Geographic longitude/latitude degrees (WGS84 / EPSG:4326-style).</summary>
    GeographicLongitudeLatitude,
    /// <summary>Compatibility name for the EPSG:3857 output.</summary>
    WebMercator,
    /// <summary>Spherical Web Mercator meters (EPSG:3857).</summary>
    WebMercator3857
}

/// <summary>How output projection handles geographic latitudes outside its domain.</summary>
public enum LatitudeOverflowPolicy
{
    /// <summary>Throw an exception when geometry exceeds the projection's valid latitude range.</summary>
    Reject,
    /// <summary>Clamp or clip geometry to the projection's valid latitude limits.</summary>
    Clip
}

/// <summary>How output geometry handles antimeridian-crossing paths.</summary>
public enum AntimeridianOutputPolicy
{
    /// <summary>Keep legacy geographic coordinates unwrapped; split projected output.</summary>
    Auto,
    /// <summary>Keep each path continuous in an unwrapped world.</summary>
    Unwrap,
    /// <summary>Cut geometry at world seams and normalize each output part.</summary>
    Split
}

/// <summary>Presentation/export coordinates. It never participates in generation.</summary>
public sealed record MapOutputOptions
{
    /// <summary>Target coordinate system for exported geometries. Defaults to <see cref="OutputCoordinateSystem.GridMapUnits"/>.</summary>
    public OutputCoordinateSystem CoordinateSystem { get; init; } = OutputCoordinateSystem.GridMapUnits;
    /// <summary>Policy applied when geographic latitudes fall outside the target projection's valid range. Defaults to <see cref="LatitudeOverflowPolicy.Reject"/>.</summary>
    public LatitudeOverflowPolicy LatitudeOverflowPolicy { get; init; } = LatitudeOverflowPolicy.Reject;
    /// <summary>Policy applied to paths crossing the antimeridian seam. Defaults to <see cref="AntimeridianOutputPolicy.Auto"/>.</summary>
    public AntimeridianOutputPolicy AntimeridianPolicy { get; init; } = AntimeridianOutputPolicy.Auto;

    /// <summary>
    /// Enables adaptive subdivision before a nonlinear projected transform.
    /// This is an output-copy policy and never affects generated data.
    /// </summary>
    public bool EnableAdaptiveDensification { get; init; } = true;

    /// <summary>Maximum projected midpoint deviation in output coordinate units.</summary>
    public double ProjectionErrorTolerance { get; init; } = 1.0;

    /// <summary>Maximum recursive subdivision depth for one source segment.</summary>
    public int MaxDensificationDepth { get; init; } = 12;

    /// <summary>Segments shorter than this projected length are not subdivided.</summary>
    public double MinDensificationSegmentLength { get; init; } = 0.01;

    // Friendly aliases for callers that use the shorter terminology.
    /// <summary>Alias for <see cref="EnableAdaptiveDensification"/>.</summary>
    public bool DensifyProjectedGeometry
    {
        get => EnableAdaptiveDensification;
        init => EnableAdaptiveDensification = value;
    }

    /// <summary>Alias for <see cref="ProjectionErrorTolerance"/>.</summary>
    public double DensificationTolerance
    {
        get => ProjectionErrorTolerance;
        init => ProjectionErrorTolerance = value;
    }

    /// <summary>Validates enum values and numeric bounds (<see cref="ProjectionErrorTolerance"/> &gt; 0, <see cref="MaxDensificationDepth"/> in [0, 24], <see cref="MinDensificationSegmentLength"/> &gt;= 0).</summary>
    public void Validate()
    {
        if (!Enum.IsDefined(CoordinateSystem))
            throw new ArgumentOutOfRangeException(nameof(CoordinateSystem), "Unknown output coordinate system.");
        if (!Enum.IsDefined(LatitudeOverflowPolicy))
            throw new ArgumentOutOfRangeException(nameof(LatitudeOverflowPolicy), "Unknown latitude overflow policy.");
        if (!Enum.IsDefined(AntimeridianPolicy))
            throw new ArgumentOutOfRangeException(nameof(AntimeridianPolicy), "Unknown antimeridian output policy.");
        if (!double.IsFinite(ProjectionErrorTolerance) || ProjectionErrorTolerance <= 0)
            throw new ArgumentOutOfRangeException(nameof(ProjectionErrorTolerance), "Projection error tolerance must be finite and greater than zero.");
        if (MaxDensificationDepth < 0 || MaxDensificationDepth > 24)
            throw new ArgumentOutOfRangeException(nameof(MaxDensificationDepth), "Densification depth must be between 0 and 24.");
        if (!double.IsFinite(MinDensificationSegmentLength) || MinDensificationSegmentLength < 0)
            throw new ArgumentOutOfRangeException(nameof(MinDensificationSegmentLength), "Minimum densification segment length must be finite and non-negative.");
    }
}
