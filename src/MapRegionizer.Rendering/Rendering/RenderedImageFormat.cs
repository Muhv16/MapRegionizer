namespace MapRegionizer.Rendering;

/// <summary>
/// Supported output image formats for rendered map artifacts.
/// </summary>
public enum RenderedImageFormat
{
    Png,
    Avif
}

/// <summary>
/// Encoding options for AVIF map image output.
/// </summary>
public sealed class AvifEncodeOptions
{
    public bool Lossless { get; init; }

    public int Quality { get; init; } = 80;

    public void Validate()
    {
        if (Quality is < 0 or > 100)
            throw new ArgumentOutOfRangeException(nameof(Quality), Quality, "AVIF quality must be between 0 and 100.");
    }
}
