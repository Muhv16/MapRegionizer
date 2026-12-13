namespace MapRegionizer.Rendering;

/// <summary>
/// Backend-independent 32-bit RGBA color used by rendering options and neutral image buffers.
/// </summary>
/// <param name="R">Red channel in <c>[0, 255]</c>.</param>
/// <param name="G">Green channel in <c>[0, 255]</c>.</param>
/// <param name="B">Blue channel in <c>[0, 255]</c>.</param>
/// <param name="A">Alpha channel in <c>[0, 255]</c> (default: <c>255</c>, opaque).</param>
public readonly record struct RgbaColor(byte R, byte G, byte B, byte A = 255)
{
    /// <summary>Fully transparent black (<c>rgba(0, 0, 0, 0)</c>).</summary>
    public static RgbaColor Transparent => new(0, 0, 0, 0);
    /// <summary>Opaque black (<c>rgb(0, 0, 0)</c>).</summary>
    public static RgbaColor Black => new(0, 0, 0, 255);
    /// <summary>Opaque white (<c>rgb(255, 255, 255)</c>).</summary>
    public static RgbaColor White => new(255, 255, 255, 255);
    /// <summary>Opaque blue (<c>rgb(0, 0, 255)</c>).</summary>
    public static RgbaColor Blue => new(0, 0, 255, 255);
    /// <summary>Opaque deep sky blue (<c>rgb(0, 191, 255)</c>).</summary>
    public static RgbaColor DeepSkyBlue => new(0, 191, 255, 255);
    /// <summary>Opaque red (<c>rgb(255, 0, 0)</c>).</summary>
    public static RgbaColor Red => new(255, 0, 0, 255);
    /// <summary>Opaque dark gray (<c>rgb(169, 169, 169)</c>).</summary>
    public static RgbaColor DarkGray => new(169, 169, 169, 255);
    /// <summary>Opaque light gray (<c>rgb(211, 211, 211)</c>).</summary>
    public static RgbaColor LightGray => new(211, 211, 211, 255);

    /// <summary>Creates an opaque <see cref="RgbaColor"/> from RGB channels.</summary>
    public static RgbaColor FromRgb(byte red, byte green, byte blue) => new(red, green, blue, 255);

    /// <summary>Creates an <see cref="RgbaColor"/> from RGBA channels.</summary>
    public static RgbaColor FromRgba(byte red, byte green, byte blue, byte alpha) => new(red, green, blue, alpha);
}
