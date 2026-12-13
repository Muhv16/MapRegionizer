using MapRegionizer.Core.Domain;

namespace MapRegionizer.Rendering;

/// <summary>
/// File-backed world mask source for automatic world-context requests. The image is loaded
/// once and each requested/working window is returned as a local mask while
/// retaining its world-grid origin. This adapter deliberately contains no
/// generation or projection policy.
/// </summary>
public sealed class ImageMapMaskSource : IMapMaskSource
{
    private readonly MapMask _worldMask;

    /// <summary>
    /// Loads a world land/water mask image from disk once so sub-windows can be cropped on demand.
    /// </summary>
    /// <param name="filePath">Path to the world mask image file.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="filePath"/> is empty or whitespace.</exception>
    /// <exception cref="FileNotFoundException">Thrown when <paramref name="filePath"/> does not exist.</exception>
    public ImageMapMaskSource(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        if (!File.Exists(filePath))
            throw new FileNotFoundException("World mask file was not found.", filePath);

        FilePath = filePath;
        _worldMask = ImageMaskReader.Read(filePath);
    }

    /// <summary>Gets the source image file path.</summary>
    public string FilePath { get; }
    /// <inheritdoc />
    public GridWindow WorldWindow => _worldMask.Window;

    /// <inheritdoc />
    public MapMask GetMask(GridWindow window)
    {
        if (!_worldMask.Window.Contains(window))
        {
            throw new ArgumentException(
                $"World mask {_worldMask.Window} does not cover requested working window {window}.",
                nameof(window));
        }

        return _worldMask.Crop(window);
    }
}
