namespace MapRegionizer.Rendering;

/// <summary>
/// Backend-independent 32-bit RGBA color used by rendering options and neutral image buffers.
/// </summary>
public readonly record struct RgbaColor(byte R, byte G, byte B, byte A = 255)
{
    public static RgbaColor Transparent => new(0, 0, 0, 0);
    public static RgbaColor Black => new(0, 0, 0, 255);
    public static RgbaColor White => new(255, 255, 255, 255);
    public static RgbaColor Blue => new(0, 0, 255, 255);
    public static RgbaColor DeepSkyBlue => new(0, 191, 255, 255);
    public static RgbaColor Red => new(255, 0, 0, 255);
    public static RgbaColor DarkGray => new(169, 169, 169, 255);
    public static RgbaColor LightGray => new(211, 211, 211, 255);

    public static RgbaColor FromRgb(byte red, byte green, byte blue) => new(red, green, blue, 255);

    public static RgbaColor FromRgba(byte red, byte green, byte blue, byte alpha) => new(red, green, blue, alpha);
}
