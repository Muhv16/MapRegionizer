using MapRegionizer.Core.Domain;

namespace MapRegionizer.Core.Climate;

/// <summary>
/// Values supplied by the surrounding world at a regional boundary.  The
/// interface is intentionally analytical-friendly and does not expose raster
/// implementation details, so a coarse world climate can be plugged in
/// without coupling it to a particular coverage kind.
/// </summary>
public interface IClimateBoundaryContext
{
    /// <summary>Returns the incoming atmospheric moisture advected across the upwind window boundary.</summary>
    /// <param name="worldX">World-grid X coordinate of the exterior boundary cell.</param>
    /// <param name="worldY">World-grid Y coordinate of the exterior boundary cell.</param>
    /// <param name="latitudeDegrees">Geographic latitude of the row in degrees (<c>[-90, 90]</c>).</param>
    /// <returns>Finite, non-negative incoming moisture value (typically in <c>[0, 1]</c>).</returns>
    double GetIncomingMoisture(int worldX, int worldY, double latitudeDegrees);
    /// <summary>Returns the terrain elevation in meters for an exterior upwind cell used to compute boundary slope.</summary>
    /// <param name="worldX">World-grid X coordinate outside the window.</param>
    /// <param name="worldY">World-grid Y coordinate outside the window.</param>
    /// <returns>External elevation in meters.</returns>
    double GetExternalElevation(int worldX, int worldY) => 0.0;
    /// <summary>Returns whether an exterior upwind cell supplies oceanic or large-water evaporation influence.</summary>
    /// <param name="worldX">World-grid X coordinate outside the window.</param>
    /// <param name="worldY">World-grid Y coordinate outside the window.</param>
    /// <returns><see langword="true"/> if exterior water contributes moisture at the boundary; otherwise <see langword="false"/>.</returns>
    bool GetExternalWaterInfluence(int worldX, int worldY) => false;
}

/// <summary>Explicit isolated policy: a local raster starts each upwind row dry.</summary>
public sealed class IsolatedClimateBoundaryContext : IClimateBoundaryContext
{
    /// <summary>Gets the shared singleton instance of <see cref="IsolatedClimateBoundaryContext"/>.</summary>
    public static IsolatedClimateBoundaryContext Instance { get; } = new();

    private IsolatedClimateBoundaryContext()
    {
    }

    /// <inheritdoc />
    public double GetIncomingMoisture(int worldX, int worldY, double latitudeDegrees) => 0.0;
}

/// <summary>
/// Deterministic analytical world boundary.  It provides non-zero incoming
/// moisture for automatic world-context requests while remaining independent of
/// raster dimensions and iteration order.
/// </summary>
public sealed class AnalyticalClimateBoundaryContext : IClimateBoundaryContext
{
    /// <summary>Initializes an analytical climate boundary seeded by <paramref name="worldSeed"/>.</summary>
    /// <param name="worldSeed">Deterministic world seed.</param>
    public AnalyticalClimateBoundaryContext(int worldSeed)
    {
        WorldSeed = worldSeed;
    }

    /// <summary>Gets the deterministic world seed used to evaluate boundary fields.</summary>
    public int WorldSeed { get; }

    /// <inheritdoc />
    public double GetIncomingMoisture(int worldX, int worldY, double latitudeDegrees)
    {
        var variation = StableHash.Unit(WorldSeed, worldX, worldY, 0xC11A);
        var latitudeFactor = 1.0 - Math.Clamp(Math.Abs(latitudeDegrees) / 90.0, 0.0, 1.0) * 0.32;
        return Math.Clamp((0.34 + variation * 0.46) * latitudeFactor, 0.0, 1.0);
    }

    /// <inheritdoc />
    public double GetExternalElevation(int worldX, int worldY) =>
        (StableHash.Unit(WorldSeed, worldX, worldY, 0xE1E) - 0.5) * 1200.0;

    /// <inheritdoc />
    public bool GetExternalWaterInfluence(int worldX, int worldY) =>
        StableHash.Unit(WorldSeed, worldX / 8, worldY / 8, 0xA7E) > 0.58;
}

/// <summary>World-level climate identity and its boundary provider.</summary>
public sealed record ClimateWorldContext
{
    /// <summary>Initializes a <see cref="ClimateWorldContext"/> with an optional explicit boundary provider.</summary>
    /// <param name="worldSeed">Deterministic world seed.</param>
    /// <param name="boundary">Optional boundary provider; defaults to <see cref="AnalyticalClimateBoundaryContext"/> when <see langword="null"/>.</param>
    public ClimateWorldContext(int worldSeed, IClimateBoundaryContext? boundary = null)
    {
        WorldSeed = worldSeed;
        Boundary = boundary ?? new AnalyticalClimateBoundaryContext(worldSeed);
    }

    /// <summary>Gets the deterministic world seed.</summary>
    public int WorldSeed { get; }
    /// <summary>Gets the boundary context supplying exterior climate conditions.</summary>
    public IClimateBoundaryContext Boundary { get; }

    /// <summary>Creates a <see cref="ClimateWorldContext"/> matching the requested <see cref="WorldContextMode"/>.</summary>
    /// <param name="worldSeed">Deterministic world seed.</param>
    /// <param name="mode">World-context mode determining the default boundary when <paramref name="boundary"/> is <see langword="null"/>.</param>
    /// <param name="boundary">Explicit boundary provider; required when <paramref name="mode"/> is <see cref="WorldContextMode.Custom"/>.</param>
    /// <returns>A configured <see cref="ClimateWorldContext"/>.</returns>
    public static ClimateWorldContext Create(int worldSeed, WorldContextMode mode, IClimateBoundaryContext? boundary = null)
    {
        if (boundary is not null)
            return new ClimateWorldContext(worldSeed, boundary);

        return mode switch
        {
            WorldContextMode.Isolated => new ClimateWorldContext(worldSeed, IsolatedClimateBoundaryContext.Instance),
            WorldContextMode.Automatic => new ClimateWorldContext(worldSeed, new AnalyticalClimateBoundaryContext(worldSeed)),
            WorldContextMode.Custom => throw new ArgumentException(
                "Custom world context requires an explicit climate boundary context.",
                nameof(boundary)),
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown world context mode.")
        };
    }

    /// <summary>Creates a <see cref="ClimateWorldContext"/> using the legacy <see cref="RegionalGenerationMode"/> enum.</summary>
    /// <param name="worldSeed">Deterministic world seed.</param>
    /// <param name="mode">Legacy regional generation mode.</param>
    /// <param name="boundary">Optional explicit boundary provider.</param>
    /// <returns>A configured <see cref="ClimateWorldContext"/>.</returns>
    [Obsolete("Use WorldContextMode.")]
    public static ClimateWorldContext Create(int worldSeed, RegionalGenerationMode mode, IClimateBoundaryContext? boundary = null)
    {
        if (boundary is not null)
            return Create(worldSeed, mode.ToWorldContextMode(), boundary);

        // Preserve the old adapter's permissive Custom behavior. The
        // canonical overload requires an explicit custom boundary, while the
        // obsolete API historically fell back to the analytical provider.
        return mode switch
        {
            RegionalGenerationMode.Legacy or RegionalGenerationMode.Isolated =>
                Create(worldSeed, WorldContextMode.Isolated),
            RegionalGenerationMode.Automatic or RegionalGenerationMode.Custom =>
                Create(worldSeed, WorldContextMode.Automatic),
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown generation mode.")
        };
    }
}

internal static class StableHash
{
    public static uint Hash(int seed, int x, int y, int salt)
    {
        unchecked
        {
            uint value = 2166136261u;
            value = (value ^ (uint)seed) * 16777619u;
            value = (value ^ (uint)x) * 16777619u;
            value = (value ^ (uint)y) * 16777619u;
            value = (value ^ (uint)salt) * 16777619u;
            value ^= value >> 16;
            value *= 0x7feb352d;
            value ^= value >> 15;
            value *= 0x846ca68b;
            value ^= value >> 16;
            return value;
        }
    }

    public static double Unit(int seed, int x, int y, int salt) => Hash(seed, x, y, salt) / (double)uint.MaxValue;

    public static int Int32(int seed, int x, int y, int salt) => unchecked((int)Hash(seed, x, y, salt));
}
