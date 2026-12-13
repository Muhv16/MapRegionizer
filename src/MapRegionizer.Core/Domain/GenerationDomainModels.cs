#pragma warning disable CS0618

namespace MapRegionizer.Core.Domain;

/// <summary>
/// A world-aligned, integer raster window.  Coordinates identify cells in the
/// stable world grid; the mask handed to legacy algorithms remains local to
/// the returned window.
/// </summary>
public readonly record struct GridWindow
{
    /// <summary>Creates a world-aligned integer raster window with positive dimensions.</summary>
    /// <param name="x">Inclusive western origin X coordinate in the world grid.</param>
    /// <param name="y">Inclusive northern origin Y coordinate in the world grid.</param>
    /// <param name="width">Positive width in cells.</param>
    /// <param name="height">Positive height in cells.</param>
    public GridWindow(int x, int y, int width, int height)
    {
        if (width <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "Window width must be greater than zero.");
        if (height <= 0)
            throw new ArgumentOutOfRangeException(nameof(height), "Window height must be greater than zero.");
        if ((long)x + width > int.MaxValue || (long)y + height > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(x), "Window coordinates overflow the integer world grid.");

        X = x;
        Y = y;
        Width = width;
        Height = height;
    }

    /// <summary>Gets the inclusive western origin X coordinate in the world grid.</summary>
    public int X { get; }
    /// <summary>Gets the inclusive northern origin Y coordinate in the world grid.</summary>
    public int Y { get; }
    /// <summary>Gets the window width in cells.</summary>
    public int Width { get; }
    /// <summary>Gets the window height in cells.</summary>
    public int Height { get; }
    /// <summary>Alias for <see cref="X"/>.</summary>
    public int OriginX => X;
    /// <summary>Alias for <see cref="Y"/>.</summary>
    public int OriginY => Y;
    /// <summary>Gets the exclusive eastern X bound (<see cref="X"/> + <see cref="Width"/>).</summary>
    public int MaxXExclusive => checked(X + Width);
    /// <summary>Gets the exclusive southern Y bound (<see cref="Y"/> + <see cref="Height"/>).</summary>
    public int MaxYExclusive => checked(Y + Height);
    /// <summary>Alias for <see cref="MaxXExclusive"/>.</summary>
    public int RightExclusive => MaxXExclusive;
    /// <summary>Alias for <see cref="MaxYExclusive"/>.</summary>
    public int BottomExclusive => MaxYExclusive;

    /// <summary>Returns whether world-grid cell (<paramref name="x"/>, <paramref name="y"/>) lies inside this window.</summary>
    /// <param name="x">World-grid X coordinate.</param>
    /// <param name="y">World-grid Y coordinate.</param>
    public bool Contains(int x, int y) => x >= X && x < MaxXExclusive && y >= Y && y < MaxYExclusive;
    /// <summary>Returns whether <paramref name="other"/> is completely contained within this window.</summary>
    /// <param name="other">Candidate sub-window.</param>
    public bool Contains(GridWindow other) =>
        other.X >= X && other.Y >= Y && other.MaxXExclusive <= MaxXExclusive && other.MaxYExclusive <= MaxYExclusive;

    /// <summary>Returns a new window expanded symmetrically on all four sides by <paramref name="halo"/> cells.</summary>
    /// <param name="halo">Non-negative halo width in cells.</param>
    public GridWindow Expand(int halo)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(halo);
        return new GridWindow(checked(X - halo), checked(Y - halo), checked(Width + halo * 2), checked(Height + halo * 2));
    }

    /// <summary>Returns a new window translated by (<paramref name="dx"/>, <paramref name="dy"/>) cells.</summary>
    /// <param name="dx">Horizontal offset in cells.</param>
    /// <param name="dy">Vertical offset in cells.</param>
    public GridWindow Offset(int dx, int dy) => new(checked(X + dx), checked(Y + dy), Width, Height);

    /// <summary>Creates a window anchored at (0, 0) with the given dimensions.</summary>
    /// <param name="width">Positive width in cells.</param>
    /// <param name="height">Positive height in cells.</param>
    public static GridWindow FromSize(int width, int height) => new(0, 0, width, height);

    /// <inheritdoc />
    public override string ToString() => $"[{X},{Y} .. {MaxXExclusive},{MaxYExclusive})";
}

/// <summary>Requested output domain.  It is deliberately not interchangeable with a working domain.</summary>
public sealed record RequestedDomain
{
    /// <summary>Creates a requested output domain for the specified world-aligned window.</summary>
    /// <param name="Window">Requested output grid window.</param>
    public RequestedDomain(GridWindow Window)
    {
        this.Window = Window;
    }

    /// <summary>Creates a requested output domain from explicit origin and size in world-grid cells.</summary>
    /// <param name="x">Inclusive western origin X coordinate.</param>
    /// <param name="y">Inclusive northern origin Y coordinate.</param>
    /// <param name="width">Positive width in cells.</param>
    /// <param name="height">Positive height in cells.</param>
    public RequestedDomain(int x, int y, int width, int height)
        : this(new GridWindow(x, y, width, height))
    {
    }

    /// <summary>Gets the underlying world-aligned grid window.</summary>
    public GridWindow Window { get; }
    /// <summary>Gets the inclusive western origin X coordinate.</summary>
    public int X => Window.X;
    /// <summary>Gets the inclusive northern origin Y coordinate.</summary>
    public int Y => Window.Y;
    /// <summary>Gets the width in cells.</summary>
    public int Width => Window.Width;
    /// <summary>Gets the height in cells.</summary>
    public int Height => Window.Height;

    /// <summary>Returns whether world-grid cell (<paramref name="x"/>, <paramref name="y"/>) lies inside this requested domain.</summary>
    /// <param name="x">World-grid X coordinate.</param>
    /// <param name="y">World-grid Y coordinate.</param>
    public bool Contains(int x, int y) => Window.Contains(x, y);
}

/// <summary>
/// Domain on which spatial stages execute.  A working domain must contain the
/// requested domain; its extra cells are intentionally removed only at the
/// final output boundary.
/// </summary>
public sealed record WorkingDomain
{
    /// <summary>Creates a working domain for the specified world-aligned window.</summary>
    /// <param name="Window">Working grid window.</param>
    public WorkingDomain(GridWindow Window)
    {
        this.Window = Window;
    }

    /// <summary>Creates a working domain from explicit origin and size in world-grid cells.</summary>
    /// <param name="x">Inclusive western origin X coordinate.</param>
    /// <param name="y">Inclusive northern origin Y coordinate.</param>
    /// <param name="width">Positive width in cells.</param>
    /// <param name="height">Positive height in cells.</param>
    public WorkingDomain(int x, int y, int width, int height)
        : this(new GridWindow(x, y, width, height))
    {
    }

    /// <summary>Gets the underlying world-aligned grid window.</summary>
    public GridWindow Window { get; }
    /// <summary>Gets the inclusive western origin X coordinate.</summary>
    public int X => Window.X;
    /// <summary>Gets the inclusive northern origin Y coordinate.</summary>
    public int Y => Window.Y;
    /// <summary>Gets the width in cells.</summary>
    public int Width => Window.Width;
    /// <summary>Gets the height in cells.</summary>
    public int Height => Window.Height;

    /// <summary>Returns the minimum symmetric halo margin in cells available around all four sides of <paramref name="requested"/>.</summary>
    /// <param name="requested">Requested output domain contained within this working domain.</param>
    public int HaloCells(RequestedDomain requested)
    {
        ArgumentNullException.ThrowIfNull(requested);
        if (!Contains(requested))
            throw new ArgumentException("Requested domain must be contained by the working domain.", nameof(requested));
        // A finite radius is safe only when every side of the requested
        // window has that much context.  Returning the smallest side margin
        // prevents an asymmetric working window from masquerading as a full
        // halo and leaving one interior edge under-supported.
        var left = requested.X - X;
        var right = Window.MaxXExclusive - requested.Window.MaxXExclusive;
        var top = requested.Y - Y;
        var bottom = Window.MaxYExclusive - requested.Window.MaxYExclusive;
        return Math.Min(Math.Min(left, right), Math.Min(top, bottom));
    }

    /// <summary>Returns whether this working domain completely contains <paramref name="requested"/>.</summary>
    /// <param name="requested">Requested output domain to test.</param>
    public bool Contains(RequestedDomain requested) => Window.Contains(requested.Window);

    /// <summary>Creates a working domain by expanding <paramref name="requested"/> symmetrically by <paramref name="finiteHaloCells"/> cells.</summary>
    /// <param name="requested">Requested output domain.</param>
    /// <param name="finiteHaloCells">Non-negative halo width in cells.</param>
    public static WorkingDomain ForRequested(RequestedDomain requested, int finiteHaloCells = 0)
    {
        ArgumentNullException.ThrowIfNull(requested);
        return new WorkingDomain(requested.Window.Expand(finiteHaloCells));
    }

    /// <summary>Returns the local (X, Y) offset of <paramref name="requested"/> relative to this working domain's origin.</summary>
    /// <param name="requested">Requested output domain contained within this working domain.</param>
    public (int X, int Y) OffsetOf(RequestedDomain requested)
    {
        ArgumentNullException.ThrowIfNull(requested);
        if (!Contains(requested))
            throw new ArgumentException("Requested domain must be contained by the working domain.", nameof(requested));
        return (requested.X - X, requested.Y - Y);
    }
}

/// <summary>
/// Describes how a generation request obtains world and boundary context.
/// Coverage remains an independent spatial option.
/// </summary>
public enum WorldContextMode
{
    /// <summary>Generates strictly within the supplied mask with no external world context.</summary>
    Isolated,
    /// <summary>Automatically expands a working halo and samples surrounding world context via an <see cref="IMapMaskSource"/>.</summary>
    Automatic,
    /// <summary>Uses caller-supplied world/mask and boundary contexts explicitly.</summary>
    Custom
}

/// <summary>
/// Obsolete compatibility enum for callers of the original request API.
/// <see cref="Legacy"/> is an adapter concern; new code should use
/// <see cref="WorldContextMode"/> and <see cref="LegacyCompatibilityProfile"/>
/// independently.
/// </summary>
[Obsolete("Use WorldContextMode. Legacy maps to Isolated plus legacy compatibility semantics.")]
public enum RegionalGenerationMode
{
    /// <summary>Obsolete legacy mode mapping to <see cref="WorldContextMode.Isolated"/> with legacy compatibility semantics.</summary>
    Legacy,
    /// <summary>Maps to <see cref="WorldContextMode.Isolated"/>.</summary>
    Isolated,
    /// <summary>Maps to <see cref="WorldContextMode.Automatic"/>.</summary>
    Automatic,
    /// <summary>
    /// The caller supplies the world/mask and boundary contexts explicitly.
    /// Core does not invent a custom context for this mode.
    /// </summary>
    Custom
}

/// <summary>Obsolete short alias retained for source compatibility.</summary>
[Obsolete("Use WorldContextMode. Legacy maps to Isolated plus legacy compatibility semantics.")]
public enum GenerationMode
{
    /// <summary>Alias for <see cref="RegionalGenerationMode.Legacy"/>.</summary>
    Legacy = RegionalGenerationMode.Legacy,
    /// <summary>Alias for <see cref="RegionalGenerationMode.Isolated"/>.</summary>
    Isolated = RegionalGenerationMode.Isolated,
    /// <summary>Alias for <see cref="RegionalGenerationMode.Automatic"/>.</summary>
    Automatic = RegionalGenerationMode.Automatic,
    /// <summary>Alias for <see cref="RegionalGenerationMode.Custom"/>.</summary>
    Custom = RegionalGenerationMode.Custom
}

/// <summary>Conversions used only at compatibility boundaries.</summary>
public static class WorldContextModeCompatibility
{
    /// <summary>Converts an obsolete <see cref="RegionalGenerationMode"/> to its canonical <see cref="WorldContextMode"/>.</summary>
    /// <param name="mode">Legacy regional generation mode.</param>
    public static WorldContextMode ToWorldContextMode(this RegionalGenerationMode mode) => mode switch
    {
        RegionalGenerationMode.Legacy => WorldContextMode.Isolated,
        RegionalGenerationMode.Isolated => WorldContextMode.Isolated,
        RegionalGenerationMode.Automatic => WorldContextMode.Automatic,
        RegionalGenerationMode.Custom => WorldContextMode.Custom,
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown generation mode.")
    };

    /// <summary>Converts an obsolete <see cref="GenerationMode"/> to its canonical <see cref="WorldContextMode"/>.</summary>
    /// <param name="mode">Legacy generation mode.</param>
    public static WorldContextMode ToWorldContextMode(this GenerationMode mode) => ((RegionalGenerationMode)mode).ToWorldContextMode();

    /// <summary>Projects a canonical <see cref="WorldContextMode"/> to the obsolete <see cref="RegionalGenerationMode"/>.</summary>
    /// <param name="mode">Canonical world-context mode.</param>
    public static RegionalGenerationMode ToRegionalGenerationMode(this WorldContextMode mode) => mode switch
    {
        WorldContextMode.Isolated => RegionalGenerationMode.Isolated,
        WorldContextMode.Automatic => RegionalGenerationMode.Automatic,
        WorldContextMode.Custom => RegionalGenerationMode.Custom,
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown world context mode.")
    };

    /// <summary>Projects a canonical <see cref="WorldContextMode"/> to the obsolete <see cref="GenerationMode"/>.</summary>
    /// <param name="mode">Canonical world-context mode.</param>
    public static GenerationMode ToGenerationMode(this WorldContextMode mode) => (GenerationMode)mode.ToRegionalGenerationMode();
}

/// <summary>Source for world-aligned mask windows used by automatic world-context generation.</summary>
public interface IMapMaskSource
{
    /// <summary>Returns a <see cref="MapMask"/> whose <see cref="MapMask.Window"/> matches <paramref name="window"/>.</summary>
    /// <param name="window">Requested world-aligned grid window.</param>
    MapMask GetMask(GridWindow window);
}

/// <summary>Adapter for callers that already have a deterministic window sampler.</summary>
public sealed class DelegateMapMaskSource : IMapMaskSource
{
    private readonly Func<GridWindow, MapMask> _getMask;

    /// <summary>Creates a mask source backed by the supplied window sampling delegate.</summary>
    /// <param name="getMask">Deterministic delegate returning a non-null <see cref="MapMask"/> matching the requested window.</param>
    public DelegateMapMaskSource(Func<GridWindow, MapMask> getMask)
    {
        _getMask = getMask ?? throw new ArgumentNullException(nameof(getMask));
    }

    /// <inheritdoc />
    public MapMask GetMask(GridWindow window)
    {
        var mask = _getMask(window) ?? throw new InvalidOperationException("The mask source returned null.");
        if (!mask.Window.Equals(window))
            throw new ArgumentException($"Mask source returned {mask.Window}; expected {window}.", nameof(window));
        return mask;
    }
}
