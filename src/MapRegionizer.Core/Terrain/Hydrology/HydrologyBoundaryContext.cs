using MapRegionizer.Core.Domain;

namespace MapRegionizer.Core.Terrain;

/// <summary>Boundary values needed when a drainage solve covers only a world window.</summary>
public interface IHydrologyBoundaryContext
{
    /// <summary>
    /// Whether an edge with no explicit downstream target is considered an
    /// outgoing world path. Isolated boundaries set this to false.
    /// </summary>
    bool TreatUnspecifiedBoundaryAsExternal => false;
    /// <summary>Returns external river or runoff inflow entering the window at the given world-grid cell.</summary>
    /// <param name="worldX">World-grid X coordinate of the boundary cell.</param>
    /// <param name="worldY">World-grid Y coordinate of the boundary cell.</param>
    /// <returns>Finite, non-negative incoming flow accumulation.</returns>
    double GetIncomingFlow(int worldX, int worldY) => 0.0;
    /// <summary>Returns an explicit downstream drainage target outside the window for the given world-grid cell, if any.</summary>
    /// <param name="worldX">World-grid X coordinate of the boundary cell.</param>
    /// <param name="worldY">World-grid Y coordinate of the boundary cell.</param>
    /// <returns>The external downstream target, or <see langword="null"/> if unspecified.</returns>
    HydrologyExternalTarget? GetExternalDownstreamTarget(int worldX, int worldY) => null;
    /// <summary>Returns the terrain elevation in meters for an exterior cell adjacent to the window boundary.</summary>
    /// <param name="worldX">World-grid X coordinate outside the window.</param>
    /// <param name="worldY">World-grid Y coordinate outside the window.</param>
    /// <returns>External elevation in meters.</returns>
    double GetExternalElevation(int worldX, int worldY) => 0.0;
    /// <summary>Returns whether an exterior cell adjacent to the window boundary acts as a water influence.</summary>
    /// <param name="worldX">World-grid X coordinate outside the window.</param>
    /// <param name="worldY">World-grid Y coordinate outside the window.</param>
    /// <returns><see langword="true"/> if exterior water influences this boundary cell; otherwise <see langword="false"/>.</returns>
    bool GetExternalWaterInfluence(int worldX, int worldY) => false;
}

/// <summary>Describes an explicit drainage sink or outlet located outside a regional hydrology window.</summary>
/// <param name="Kind">Classification of the external drainage target.</param>
/// <param name="TargetId">Optional identifier of the external water body or sink.</param>
/// <param name="ElevationMeters">Reference elevation of the external target in meters.</param>
public sealed record HydrologyExternalTarget(
    DrainageTargetKind Kind,
    int? TargetId = null,
    double ElevationMeters = 0.0);

/// <summary>Explicit local policy: requested edges are ordinary isolated terminals.</summary>
public sealed class IsolatedHydrologyBoundaryContext : IHydrologyBoundaryContext
{
    /// <summary>Gets the shared singleton instance of <see cref="IsolatedHydrologyBoundaryContext"/>.</summary>
    public static IsolatedHydrologyBoundaryContext Instance { get; } = new();

    private IsolatedHydrologyBoundaryContext()
    {
    }

    /// <inheritdoc />
    public double GetIncomingFlow(int worldX, int worldY) => 0.0;
    /// <inheritdoc />
    public HydrologyExternalTarget? GetExternalDownstreamTarget(int worldX, int worldY) => null;
    /// <inheritdoc />
    public double GetExternalElevation(int worldX, int worldY) => 0.0;
    /// <inheritdoc />
    public bool GetExternalWaterInfluence(int worldX, int worldY) => false;
}

/// <summary>
/// A small immutable boundary table useful for coarse-world adapters and
/// deterministic synthetic fixtures.  Missing cells use the neutral policy.
/// </summary>
public sealed class HydrologyBoundaryContext : IHydrologyBoundaryContext
{
    private readonly IReadOnlyDictionary<(int X, int Y), double> _incoming;
    private readonly IReadOnlyDictionary<(int X, int Y), HydrologyExternalTarget> _targets;
    private readonly IReadOnlyDictionary<(int X, int Y), double> _elevations;
    private readonly IReadOnlySet<(int X, int Y)> _water;
    /// <inheritdoc />
    public bool TreatUnspecifiedBoundaryAsExternal { get; }

    /// <summary>Initializes an immutable hydrology boundary table by copying the supplied lookup collections.</summary>
    /// <param name="incomingFlow">Optional map of world coordinates to finite, non-negative incoming flow values.</param>
    /// <param name="downstreamTargets">Optional map of world coordinates to explicit external downstream targets.</param>
    /// <param name="externalElevation">Optional map of world coordinates to external elevations in meters.</param>
    /// <param name="externalWater">Optional set of world coordinates exhibiting external water influence.</param>
    /// <param name="treatUnspecifiedBoundaryAsExternal">Whether unspecified edge cells drain out of the window.</param>
    public HydrologyBoundaryContext(
        IReadOnlyDictionary<(int X, int Y), double>? incomingFlow = null,
        IReadOnlyDictionary<(int X, int Y), HydrologyExternalTarget>? downstreamTargets = null,
        IReadOnlyDictionary<(int X, int Y), double>? externalElevation = null,
        IReadOnlySet<(int X, int Y)>? externalWater = null,
        bool treatUnspecifiedBoundaryAsExternal = true)
    {
        // Copy caller collections so the boundary snapshot remains immutable
        // for the lifetime of a generation request.
        _incoming = incomingFlow is null
            ? new Dictionary<(int X, int Y), double>()
            : new Dictionary<(int X, int Y), double>(incomingFlow);
        _targets = downstreamTargets is null
            ? new Dictionary<(int X, int Y), HydrologyExternalTarget>()
            : new Dictionary<(int X, int Y), HydrologyExternalTarget>(downstreamTargets);
        _elevations = externalElevation is null
            ? new Dictionary<(int X, int Y), double>()
            : new Dictionary<(int X, int Y), double>(externalElevation);
        _water = externalWater is null
            ? new HashSet<(int X, int Y)>()
            : new HashSet<(int X, int Y)>(externalWater);
        TreatUnspecifiedBoundaryAsExternal = treatUnspecifiedBoundaryAsExternal;
        if (_incoming.Any(pair => !double.IsFinite(pair.Value) || pair.Value < 0))
            throw new ArgumentException("Incoming flow values must be finite and non-negative.", nameof(incomingFlow));
    }

    /// <inheritdoc />
    public double GetIncomingFlow(int worldX, int worldY) =>
        _incoming.TryGetValue((worldX, worldY), out var value) ? value : 0.0;

    /// <inheritdoc />
    public HydrologyExternalTarget? GetExternalDownstreamTarget(int worldX, int worldY) =>
        _targets.TryGetValue((worldX, worldY), out var target) ? target : null;

    /// <inheritdoc />
    public double GetExternalElevation(int worldX, int worldY) =>
        _elevations.TryGetValue((worldX, worldY), out var value) ? value : 0.0;

    /// <inheritdoc />
    public bool GetExternalWaterInfluence(int worldX, int worldY) => _water.Contains((worldX, worldY));
}

/// <summary>Convenience provider that forwards a fixed external target to edge cells.</summary>
public sealed class WorkingDomainHydrologyBoundaryContext : IHydrologyBoundaryContext
{
    private readonly IHydrologyBoundaryContext _inner;

    /// <summary>Initializes a forwarding boundary context wrapping <paramref name="inner"/>.</summary>
    /// <param name="inner">Underlying hydrology boundary context to delegate calls to.</param>
    public WorkingDomainHydrologyBoundaryContext(IHydrologyBoundaryContext inner)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    }

    /// <inheritdoc />
    public bool TreatUnspecifiedBoundaryAsExternal => _inner.TreatUnspecifiedBoundaryAsExternal;

    /// <inheritdoc />
    public double GetIncomingFlow(int worldX, int worldY) => _inner.GetIncomingFlow(worldX, worldY);
    /// <inheritdoc />
    public HydrologyExternalTarget? GetExternalDownstreamTarget(int worldX, int worldY) => _inner.GetExternalDownstreamTarget(worldX, worldY);
    /// <inheritdoc />
    public double GetExternalElevation(int worldX, int worldY) => _inner.GetExternalElevation(worldX, worldY);
    /// <inheritdoc />
    public bool GetExternalWaterInfluence(int worldX, int worldY) => _inner.GetExternalWaterInfluence(worldX, worldY);
}
