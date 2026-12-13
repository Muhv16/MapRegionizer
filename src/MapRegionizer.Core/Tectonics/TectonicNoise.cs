using MapRegionizer.Core.Climate;
using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Spatial;

namespace MapRegionizer.Core.Tectonics;

/// <summary>
/// Deterministic, strictly <c>[0, 1]</c>-bounded hash and smooth noise helpers for tectonic stages.
/// Supports seam-free 3D spherical fBm on <see cref="WorldModelKind.Spherical"/> grids and
/// horizontally periodic 2D fBm on <see cref="CylindricalXTopology"/> planar grids.
/// </summary>
internal static class TectonicNoise
{
    /// <summary>Deterministic hash strictly in <c>[0, 1]</c>.</summary>
    internal static double Hash01(int x, int y, int seed) =>
        StableHash.Unit(seed, x, y, 0x2F6E);

    /// <summary>Deterministic 3D lattice hash strictly in <c>[0, 1]</c>.</summary>
    internal static double Hash01(int x, int y, int z, int seed)
    {
        unchecked
        {
            uint value = 2166136261u;
            value = (value ^ (uint)seed) * 16777619u;
            value = (value ^ (uint)x) * 16777619u;
            value = (value ^ (uint)y) * 16777619u;
            value = (value ^ (uint)z) * 16777619u;
            value ^= value >> 16;
            value *= 0x7feb352du;
            value ^= value >> 15;
            value *= 0x846ca68bu;
            value ^= value >> 16;
            return value / (double)uint.MaxValue;
        }
    }

    internal static double SmoothStep(double t)
    {
        var clamped = Math.Clamp(t, 0.0, 1.0);
        return clamped * clamped * (3.0 - 2.0 * clamped);
    }

    internal static double Lerp(double a, double b, double t) => a + (b - a) * t;

    /// <summary>
    /// Smooth 2D value noise strictly in <c>[0, 1]</c> that wraps seamlessly across X when
    /// <paramref name="topology"/> is <see cref="CylindricalXTopology"/>.
    /// </summary>
    internal static double SmoothNoise2D(
        int x,
        int y,
        int width,
        IGridTopology? topology,
        int seed,
        double scaleCells)
    {
        var safeScale = Math.Max(1.0, scaleCells);
        var isCylindrical = topology is CylindricalXTopology && width > 0;
        var periodX = isCylindrical ? Math.Max(1, (int)Math.Round(width / safeScale)) : 0;

        var sampleX = isCylindrical
            ? x * (periodX / (double)width)
            : x / safeScale;
        var sampleY = y / safeScale;

        return ValueNoise2D(sampleX, sampleY, periodX, seed);
    }

    /// <summary>
    /// Smooth 2D value noise strictly in <c>[0, 1]</c> with optional integer horizontal period.
    /// </summary>
    internal static double ValueNoise2D(double x, double y, int periodX, int seed)
    {
        var x0 = (int)Math.Floor(x);
        var y0 = (int)Math.Floor(y);
        var tx = SmoothStep(x - x0);
        var ty = SmoothStep(y - y0);

        var x1 = x0 + 1;
        if (periodX > 0)
        {
            x0 = PositiveMod(x0, periodX);
            x1 = PositiveMod(x1, periodX);
        }

        var a = Hash01(x0, y0, seed);
        var b = Hash01(x1, y0, seed);
        var c = Hash01(x0, y0 + 1, seed);
        var d = Hash01(x1, y0 + 1, seed);
        return Math.Clamp(Lerp(Lerp(a, b, tx), Lerp(c, d, tx), ty), 0.0, 1.0);
    }

    /// <summary>Smooth 3D trilinear value noise strictly in <c>[0, 1]</c>.</summary>
    internal static double ValueNoise3D(double x, double y, double z, int seed)
    {
        var x0 = (int)Math.Floor(x);
        var y0 = (int)Math.Floor(y);
        var z0 = (int)Math.Floor(z);
        var tx = SmoothStep(x - x0);
        var ty = SmoothStep(y - y0);
        var tz = SmoothStep(z - z0);

        var c000 = Hash01(x0, y0, z0, seed);
        var c100 = Hash01(x0 + 1, y0, z0, seed);
        var c010 = Hash01(x0, y0 + 1, z0, seed);
        var c110 = Hash01(x0 + 1, y0 + 1, z0, seed);
        var c001 = Hash01(x0, y0, z0 + 1, seed);
        var c101 = Hash01(x0 + 1, y0, z0 + 1, seed);
        var c011 = Hash01(x0, y0 + 1, z0 + 1, seed);
        var c111 = Hash01(x0 + 1, y0 + 1, z0 + 1, seed);

        var x00 = Lerp(c000, c100, tx);
        var x10 = Lerp(c010, c110, tx);
        var x01 = Lerp(c001, c101, tx);
        var x11 = Lerp(c011, c111, tx);
        var y0v = Lerp(x00, x10, ty);
        var y1v = Lerp(x01, x11, ty);
        return Math.Clamp(Lerp(y0v, y1v, tz), 0.0, 1.0);
    }

    /// <summary>Normalized 3D fractal Brownian motion strictly in <c>[0, 1]</c>.</summary>
    internal static double Fbm3D(
        double x,
        double y,
        double z,
        int seed,
        int octaves = 3,
        double lacunarity = 2.0,
        double persistence = 0.5)
    {
        var count = Math.Max(1, octaves);
        var sum = 0.0;
        var norm = 0.0;
        var amplitude = 1.0;
        var frequency = 1.0;

        for (var i = 0; i < count; i++)
        {
            sum += ValueNoise3D(x * frequency, y * frequency, z * frequency, unchecked(seed + i * 7919)) * amplitude;
            norm += amplitude;
            amplitude *= persistence;
            frequency *= lacunarity;
        }

        return norm <= 0.0 ? 0.5 : Math.Clamp(sum / norm, 0.0, 1.0);
    }

    /// <summary>Normalized 2D fractal Brownian motion strictly in <c>[0, 1]</c> with optional periodic X wrapping.</summary>
    internal static double Fbm2D(
        int x,
        int y,
        int width,
        IGridTopology? topology,
        double scaleCells,
        int seed,
        int octaves = 3,
        double lacunarity = 2.0,
        double persistence = 0.5)
    {
        var count = Math.Max(1, octaves);
        var sum = 0.0;
        var norm = 0.0;
        var amplitude = 1.0;
        var currentScale = Math.Max(1.0, scaleCells);

        for (var i = 0; i < count; i++)
        {
            sum += SmoothNoise2D(x, y, width, topology, unchecked(seed + i * 7919), currentScale) * amplitude;
            norm += amplitude;
            amplitude *= persistence;
            currentScale = Math.Max(1.0, currentScale / lacunarity);
        }

        return norm <= 0.0 ? 0.5 : Math.Clamp(sum / norm, 0.0, 1.0);
    }

    /// <summary>
    /// Samples a seam-free physical-wavelength fBm field strictly in <c>[0, 1]</c>.
    /// Uses 3D geocentric coordinates on <see cref="WorldModelKind.Spherical"/> worlds so there are no
    /// antimeridian seams or polar stretching, and periodic/open 2D fBm on <see cref="WorldModelKind.Planar"/> worlds.
    /// </summary>
    internal static double SamplePhysicalField(
        MapSpatialContext? spatialContext,
        int width,
        int height,
        int x,
        int y,
        double wavelengthKm,
        int seed,
        int octaves = 3)
    {
        var safeWavelength = Math.Max(1.0, wavelengthKm);
        if (TectonicSpatialMath.IsSpherical(spatialContext))
        {
            var radiusKm = TectonicSpatialMath.ResolvePlanetRadiusKm(spatialContext);
            var unit = TectonicSpatialMath.CellToUnitVector(spatialContext, width, height, x, y);
            var frequency = radiusKm / safeWavelength;
            return Fbm3D(unit.X * frequency, unit.Y * frequency, unit.Z * frequency, seed, octaves);
        }

        var topology = spatialContext?.GridTopology;
        var rows = TectonicSpatialMath.BuildRowMetrics(spatialContext, width, height);
        var stepKm = Math.Max(1e-3, Math.Sqrt(rows[0].AreaKm2));
        var scaleCells = Math.Max(1.0, safeWavelength / stepKm);
        return Fbm2D(x, y, width, topology, scaleCells, seed, octaves);
    }

    /// <summary>
    /// Precomputed-row overload of <see cref="SamplePhysicalField(MapSpatialContext?, int, int, int, int, double, int, int)"/> for inner raster loops.
    /// </summary>
    internal static double SamplePhysicalField(
        MapSpatialContext? spatialContext,
        IGridTopology topology,
        CellMetricRow[] rows,
        int width,
        int height,
        int x,
        int y,
        double wavelengthKm,
        int seed,
        int octaves = 3)
    {
        var safeWavelength = Math.Max(1.0, wavelengthKm);
        if (TectonicSpatialMath.IsSpherical(spatialContext))
        {
            var radiusKm = TectonicSpatialMath.ResolvePlanetRadiusKm(spatialContext);
            var unit = TectonicSpatialMath.CellToUnitVector(spatialContext, width, height, x, y);
            var frequency = radiusKm / safeWavelength;
            return Fbm3D(unit.X * frequency, unit.Y * frequency, unit.Z * frequency, seed, octaves);
        }

        var stepKm = Math.Max(1e-3, Math.Sqrt(rows[0].AreaKm2));
        var scaleCells = Math.Max(1.0, safeWavelength / stepKm);
        return Fbm2D(x, y, width, topology, scaleCells, seed, octaves);
    }

    private static int PositiveMod(int value, int period)
    {
        var remainder = value % period;
        return remainder < 0 ? remainder + period : remainder;
    }
}
