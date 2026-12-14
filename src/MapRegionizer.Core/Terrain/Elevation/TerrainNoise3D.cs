using MapRegionizer.Core.Spatial;
using MapRegionizer.Core.Tectonics;

namespace MapRegionizer.Core.Terrain;

/// <summary>
/// Deterministic, strictly <c>[0, 1]</c>-bounded, physical-wavelength terrain noise generator.
/// Samples 3D geocentric coordinates on spherical worlds (eliminating antimeridian seams and polar stretching)
/// and horizontally periodic or open 2D coordinates on planar worlds. Supports fBm, domain-warped fBm,
/// Musgrave-style ridged multifractals, and curvilinear strike-aligned orogenic fold fabric.
/// </summary>
internal sealed class TerrainNoise3D
{
    private readonly int _seed;
    private readonly TerrainSpatialMetrics _metrics;
    private readonly bool _isCylindricalPlanar;

    public TerrainNoise3D(int seed, TerrainSpatialMetrics metrics)
    {
        ArgumentNullException.ThrowIfNull(metrics);
        _seed = seed;
        _metrics = metrics;
        _isCylindricalPlanar = !metrics.IsSpherical && metrics.Topology is CylindricalXTopology && metrics.Width > 0;
    }

    /// <summary>
    /// Samples smooth multi-octave fractal Brownian motion strictly in <c>[0, 1]</c> at physical wavelength
    /// <paramref name="wavelengthKm"/>.
    /// </summary>
    public double Fbm(
        int x,
        int y,
        double wavelengthKm,
        int salt,
        int octaves = 4,
        double lacunarity = 2.0,
        double persistence = 0.5)
    {
        var safeWavelength = Math.Max(1.0, wavelengthKm);
        var effectiveSeed = MixSeed(salt);
        if (_metrics.IsSpherical)
        {
            var unit = _metrics.GetUnitVector(x, y);
            var freq = _metrics.PlanetRadiusKm / safeWavelength;
            return TectonicNoise.Fbm3D(unit.X * freq, unit.Y * freq, unit.Z * freq, effectiveSeed, octaves, lacunarity, persistence);
        }

        var scaleCells = Math.Max(1.0, safeWavelength / _metrics.MeanCellKm);
        return TectonicNoise.Fbm2D(x, y, _metrics.Width, _metrics.Topology, scaleCells, effectiveSeed, octaves, lacunarity, persistence);
    }

    /// <summary>
    /// Samples domain-warped multi-octave fBm strictly in <c>[0, 1]</c> for organic continental swells,
    /// irregular basins, shields, and lobe-shaped coastal shelves.
    /// </summary>
    public double DomainWarpedFbm(
        int x,
        int y,
        double wavelengthKm,
        double warpWavelengthKm,
        double warpAmplitudeKm,
        int salt,
        int octaves = 4,
        double lacunarity = 2.0,
        double persistence = 0.5)
    {
        var safeWavelength = Math.Max(1.0, wavelengthKm);
        var safeWarpWave = Math.Max(1.0, warpWavelengthKm);
        var effectiveSeed = MixSeed(salt);

        if (_metrics.IsSpherical)
        {
            var unit = _metrics.GetUnitVector(x, y);
            var warpFreq = _metrics.PlanetRadiusKm / safeWarpWave;
            var warpAmpUnit = warpAmplitudeKm / Math.Max(1.0, _metrics.PlanetRadiusKm);

            var wx = (TectonicNoise.Fbm3D(unit.X * warpFreq, unit.Y * warpFreq, unit.Z * warpFreq, unchecked(effectiveSeed ^ 0x1A3B), 2) - 0.5) * 2.0;
            var wy = (TectonicNoise.Fbm3D(unit.X * warpFreq, unit.Y * warpFreq, unit.Z * warpFreq, unchecked(effectiveSeed ^ 0x2B4C), 2) - 0.5) * 2.0;
            var wz = (TectonicNoise.Fbm3D(unit.X * warpFreq, unit.Y * warpFreq, unit.Z * warpFreq, unchecked(effectiveSeed ^ 0x3C5D), 2) - 0.5) * 2.0;

            var freq = _metrics.PlanetRadiusKm / safeWavelength;
            return TectonicNoise.Fbm3D(
                (unit.X + wx * warpAmpUnit) * freq,
                (unit.Y + wy * warpAmpUnit) * freq,
                (unit.Z + wz * warpAmpUnit) * freq,
                effectiveSeed,
                octaves,
                lacunarity,
                persistence);
        }

        var scaleCells = Math.Max(1.0, safeWavelength / _metrics.MeanCellKm);
        var warpScaleCells = Math.Max(1.0, safeWarpWave / _metrics.MeanCellKm);
        var warpAmpCells = warpAmplitudeKm / _metrics.MeanCellKm;

        var dwx = (TectonicNoise.Fbm2D(x, y, _metrics.Width, _metrics.Topology, warpScaleCells, unchecked(effectiveSeed ^ 0x1A3B), 2) - 0.5) * 2.0 * warpAmpCells;
        var dwy = (TectonicNoise.Fbm2D(x, y, _metrics.Width, _metrics.Topology, warpScaleCells, unchecked(effectiveSeed ^ 0x2B4C), 2) - 0.5) * 2.0 * warpAmpCells;

        return SamplePlanarFbmContinuous(x + dwx, y + dwy, scaleCells, effectiveSeed, octaves, lacunarity, persistence);
    }

    /// <summary>
    /// Samples a Musgrave-style ridged multifractal field strictly in <c>[0, 1]</c>, producing crisp branching
    /// ridges, mountain crests, spurs, and incised drainage divides without seam or polar distortion.
    /// </summary>
    public double RidgedMultifractal(
        int x,
        int y,
        double wavelengthKm,
        int salt,
        int octaves = 4,
        double sharpness = 1.65,
        double lacunarity = 2.05,
        double gain = 2.0,
        double persistence = 0.52)
    {
        var safeWavelength = Math.Max(1.0, wavelengthKm);
        var effectiveSeed = MixSeed(salt);
        var safeSharpness = Math.Clamp(sharpness, 0.6, 4.0);

        if (_metrics.IsSpherical)
        {
            var unit = _metrics.GetUnitVector(x, y);
            var freq = _metrics.PlanetRadiusKm / safeWavelength;
            return SampleRidged3D(unit.X * freq, unit.Y * freq, unit.Z * freq, effectiveSeed, octaves, safeSharpness, lacunarity, gain, persistence);
        }

        var scaleCells = Math.Max(1.0, safeWavelength / _metrics.MeanCellKm);
        return SampleRidgedPlanar(x, y, scaleCells, effectiveSeed, octaves, safeSharpness, lacunarity, gain, persistence);
    }

    /// <summary>
    /// Samples domain-warped ridged multifractal noise strictly in <c>[0, 1]</c> for naturally curving mountain
    /// chains, rugged plateaus, and jagged massifs.
    /// </summary>
    public double DomainWarpedRidged(
        int x,
        int y,
        double wavelengthKm,
        double warpWavelengthKm,
        double warpAmplitudeKm,
        int salt,
        int octaves = 4,
        double sharpness = 1.65,
        double lacunarity = 2.05,
        double gain = 2.0,
        double persistence = 0.52)
    {
        var safeWavelength = Math.Max(1.0, wavelengthKm);
        var safeWarpWave = Math.Max(1.0, warpWavelengthKm);
        var effectiveSeed = MixSeed(salt);
        var safeSharpness = Math.Clamp(sharpness, 0.6, 4.0);

        if (_metrics.IsSpherical)
        {
            var unit = _metrics.GetUnitVector(x, y);
            var warpFreq = _metrics.PlanetRadiusKm / safeWarpWave;
            var warpAmpUnit = warpAmplitudeKm / Math.Max(1.0, _metrics.PlanetRadiusKm);

            var wx = (TectonicNoise.Fbm3D(unit.X * warpFreq, unit.Y * warpFreq, unit.Z * warpFreq, unchecked(effectiveSeed ^ 0x4D6E), 2) - 0.5) * 2.0;
            var wy = (TectonicNoise.Fbm3D(unit.X * warpFreq, unit.Y * warpFreq, unit.Z * warpFreq, unchecked(effectiveSeed ^ 0x5E7F), 2) - 0.5) * 2.0;
            var wz = (TectonicNoise.Fbm3D(unit.X * warpFreq, unit.Y * warpFreq, unit.Z * warpFreq, unchecked(effectiveSeed ^ 0x6F81), 2) - 0.5) * 2.0;

            var freq = _metrics.PlanetRadiusKm / safeWavelength;
            return SampleRidged3D(
                (unit.X + wx * warpAmpUnit) * freq,
                (unit.Y + wy * warpAmpUnit) * freq,
                (unit.Z + wz * warpAmpUnit) * freq,
                effectiveSeed,
                octaves,
                safeSharpness,
                lacunarity,
                gain,
                persistence);
        }

        var scaleCells = Math.Max(1.0, safeWavelength / _metrics.MeanCellKm);
        var warpScaleCells = Math.Max(1.0, safeWarpWave / _metrics.MeanCellKm);
        var warpAmpCells = warpAmplitudeKm / _metrics.MeanCellKm;

        var dwx = (TectonicNoise.Fbm2D(x, y, _metrics.Width, _metrics.Topology, warpScaleCells, unchecked(effectiveSeed ^ 0x4D6E), 2) - 0.5) * 2.0 * warpAmpCells;
        var dwy = (TectonicNoise.Fbm2D(x, y, _metrics.Width, _metrics.Topology, warpScaleCells, unchecked(effectiveSeed ^ 0x5E7F), 2) - 0.5) * 2.0 * warpAmpCells;

        return SampleRidgedPlanar(x + dwx, y + dwy, scaleCells, effectiveSeed, octaves, safeSharpness, lacunarity, gain, persistence);
    }

    /// <summary>
    /// Samples anisotropic strike-aligned fold-and-thrust ridge fabric in <c>[0, 1]</c> in an orogen's intrinsic
    /// curvilinear coordinates (<paramref name="alongStrikeKm"/> along the belt spine, <paramref name="crossStrikeKm"/>
    /// signed distance perpendicular to the spine). Produces naturally curved parallel sub-ranges and longitudinal valleys.
    /// </summary>
    public double AnisotropicFoldFabric(
        double alongStrikeKm,
        double crossStrikeKm,
        double strikeWavelengthKm,
        double crossWavelengthKm,
        int salt,
        int octaves = 3,
        double sharpness = 1.5)
    {
        var safeStrike = Math.Max(1.0, strikeWavelengthKm);
        var safeCross = Math.Max(1.0, crossWavelengthKm);
        var safeSharpness = Math.Clamp(sharpness, 0.6, 3.5);
        var effectiveSeed = MixSeed(salt);

        var uBase = alongStrikeKm / safeStrike;
        var vBase = crossStrikeKm / safeCross;

        // Gentle curvilinear domain warp so parallel thrust ridges weave organically along strike.
        var warpU = (TectonicNoise.ValueNoise2D(uBase * 0.65, vBase * 0.55, 0, unchecked(effectiveSeed ^ 0x71A3)) - 0.5) * 0.70;
        var warpV = (TectonicNoise.ValueNoise2D(uBase * 0.75 + 11.3, vBase * 0.45 - 7.1, 0, unchecked(effectiveSeed ^ 0x82B5)) - 0.5) * 0.85;

        var u = uBase + warpU;
        var v = vBase + warpV;

        var count = Math.Max(1, octaves);
        var sum = 0.0;
        var norm = 0.0;
        var amplitude = 1.0;
        var frequency = 1.0;
        var weight = 1.0;

        for (var i = 0; i < count; i++)
        {
            var raw = TectonicNoise.ValueNoise2D(u * frequency, v * frequency, 0, unchecked(effectiveSeed + i * 7919));
            var signed = raw * 2.0 - 1.0;
            var ridge = Math.Pow(Math.Clamp(1.0 - Math.Abs(signed), 0.0, 1.0), safeSharpness);
            var weighted = ridge * weight;
            sum += weighted * amplitude;
            norm += amplitude;
            weight = Math.Clamp(ridge * 1.85, 0.15, 1.0);
            amplitude *= 0.50;
            frequency *= 2.02;
        }

        return norm <= 0.0 ? 0.5 : Math.Clamp(sum / norm, 0.0, 1.0);
    }

    private static double SampleRidged3D(
        double x,
        double y,
        double z,
        int seed,
        int octaves,
        double sharpness,
        double lacunarity,
        double gain,
        double persistence)
    {
        var count = Math.Max(1, octaves);
        var sum = 0.0;
        var norm = 0.0;
        var amplitude = 1.0;
        var frequency = 1.0;
        var weight = 1.0;

        for (var i = 0; i < count; i++)
        {
            var raw = TectonicNoise.ValueNoise3D(x * frequency, y * frequency, z * frequency, unchecked(seed + i * 7919));
            var signed = raw * 2.0 - 1.0;
            var ridge = Math.Pow(Math.Clamp(1.0 - Math.Abs(signed), 0.0, 1.0), sharpness);
            var weighted = ridge * weight;
            sum += weighted * amplitude;
            norm += amplitude;
            weight = Math.Clamp(ridge * gain, 0.12, 1.0);
            amplitude *= persistence;
            frequency *= lacunarity;
        }

        return norm <= 0.0 ? 0.5 : Math.Clamp(sum / norm, 0.0, 1.0);
    }

    private double SamplePlanarFbmContinuous(
        double x,
        double y,
        double scaleCells,
        int seed,
        int octaves,
        double lacunarity,
        double persistence)
    {
        var count = Math.Max(1, octaves);
        var sum = 0.0;
        var norm = 0.0;
        var amplitude = 1.0;
        var currentScale = Math.Max(1.0, scaleCells);

        for (var i = 0; i < count; i++)
        {
            var periodX = _isCylindricalPlanar ? Math.Max(1, (int)Math.Round(_metrics.Width / currentScale)) : 0;
            var sampleX = _isCylindricalPlanar ? x * (periodX / (double)_metrics.Width) : x / currentScale;
            var sampleY = y / currentScale;

            sum += TectonicNoise.ValueNoise2D(sampleX, sampleY, periodX, unchecked(seed + i * 7919)) * amplitude;
            norm += amplitude;
            amplitude *= persistence;
            currentScale = Math.Max(1.0, currentScale / lacunarity);
        }

        return norm <= 0.0 ? 0.5 : Math.Clamp(sum / norm, 0.0, 1.0);
    }

    private double SampleRidgedPlanar(
        double x,
        double y,
        double scaleCells,
        int seed,
        int octaves,
        double sharpness,
        double lacunarity,
        double gain,
        double persistence)
    {
        var count = Math.Max(1, octaves);
        var sum = 0.0;
        var norm = 0.0;
        var amplitude = 1.0;
        var currentScale = Math.Max(1.0, scaleCells);
        var weight = 1.0;

        for (var i = 0; i < count; i++)
        {
            var periodX = _isCylindricalPlanar ? Math.Max(1, (int)Math.Round(_metrics.Width / currentScale)) : 0;
            var sampleX = _isCylindricalPlanar ? x * (periodX / (double)_metrics.Width) : x / currentScale;
            var sampleY = y / currentScale;

            var raw = TectonicNoise.ValueNoise2D(sampleX, sampleY, periodX, unchecked(seed + i * 7919));
            var signed = raw * 2.0 - 1.0;
            var ridge = Math.Pow(Math.Clamp(1.0 - Math.Abs(signed), 0.0, 1.0), sharpness);
            var weighted = ridge * weight;
            sum += weighted * amplitude;
            norm += amplitude;
            weight = Math.Clamp(ridge * gain, 0.12, 1.0);
            amplitude *= persistence;
            currentScale = Math.Max(1.0, currentScale / lacunarity);
        }

        return norm <= 0.0 ? 0.5 : Math.Clamp(sum / norm, 0.0, 1.0);
    }

    private int MixSeed(int salt)
    {
        unchecked
        {
            var hash = _seed * 397 ^ salt;
            hash ^= hash >> 16;
            hash *= 0x45d9f3b;
            hash ^= hash >> 16;
            return hash;
        }
    }
}
