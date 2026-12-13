namespace MapRegionizer.Core.Options;

/// <summary>
/// Legacy projection mode retained for backward compatibility with older configs and v1 drafts.
/// New code should configure <see cref="MapGenerationOptions.Spatial"/> directly.
/// </summary>
[Obsolete("Use MapGenerationOptions.Spatial. Projection mode is retained only for legacy compatibility.")]
public enum MapProjectionMode
{
    /// <summary>Global equirectangular world map with cylindrical X wrapping.</summary>
    EquirectangularWorld,
    /// <summary>Flat planar map without horizontal wrapping.</summary>
    Flat,
    /// <summary>Regional map extent without horizontal wrapping.</summary>
    Regional
}
