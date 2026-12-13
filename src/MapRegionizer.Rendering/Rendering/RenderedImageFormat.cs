namespace MapRegionizer.Rendering;

/// <summary>
/// Supported output image formats for rendered map artifacts.
/// </summary>
public enum RenderedImageFormat
{
    /// <summary>Lossless PNG format (<c>.png</c>).</summary>
    Png,
    /// <summary>AV1 Image File Format (<c>.avif</c>).</summary>
    Avif
}

/// <summary>
/// Encoding options for AVIF map image output.
/// </summary>
public sealed class AvifEncodeOptions
{
    /// <summary>Whether to use lossless AVIF encoding (default: <see langword="false"/>).</summary>
    public bool Lossless { get; init; }

    /// <summary>AVIF lossy quality in <c>[0, 100]</c> (default: <c>80</c>).</summary>
    public int Quality { get; init; } = 80;

    /// <summary>
    /// Validates that <see cref="Quality"/> is within <c>[0, 100]</c>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <see cref="Quality"/> is outside <c>[0, 100]</c>.</exception>
    public void Validate()
    {
        if (Quality is < 0 or > 100)
            throw new ArgumentOutOfRangeException(nameof(Quality), Quality, "AVIF quality must be between 0 and 100.");
    }
}
