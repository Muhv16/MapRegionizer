using MapRegionizer.Core.Climate;
using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Options;
using MapRegionizer.Core.Spatial;

namespace MapRegionizer.Core.Tectonics;

/// <summary>Stable latent identity of one automatic tectonic world.</summary>
/// <param name="Id">Positive 1-based tectonic plate identifier.</param>
/// <param name="ObjectSeed">Deterministic per-plate seed derived from the world seed.</param>
/// <param name="WorldSeedPoint">Seed coordinate of the plate on the latent <see cref="TectonicWorldContext.WorldWidth"/> × <see cref="TectonicWorldContext.WorldHeight"/> lattice.</param>
/// <param name="Motion">Plate drift velocity vector in latent grid units at <paramref name="WorldSeedPoint"/>.</param>
/// <param name="Kind">Crustal classification (continental, oceanic, or mixed).</param>
/// <param name="Activity">Relative tectonic activity factor.</param>
/// <param name="Density">Relative lithospheric density factor.</param>
/// <param name="Thickness">Relative crustal thickness factor.</param>
/// <param name="MeanOceanicAge">Mean oceanic crust age in millions of years, or <see langword="null"/> for continental plates.</param>
/// <param name="IsMicroplate"><see langword="true"/> if this plate represents a microplate.</param>
/// <param name="EulerPole">Optional geocentric Euler pole describing rigid-body spherical rotation.</param>
public sealed record TectonicWorldPlate(
    TectonicPlateId Id,
    int ObjectSeed,
    GridPoint WorldSeedPoint,
    GridVector Motion,
    TectonicPlateKind Kind,
    double Activity,
    double Density,
    double Thickness,
    double? MeanOceanicAge,
    bool IsMicroplate = false,
    EulerPole? EulerPole = null);

/// <summary>A world-scale tectonic linear feature (such as a ridge or rift) defined in latent world coordinates.</summary>
/// <param name="Id">Deterministic identifier of the lineament.</param>
/// <param name="Kind">Tectonic feature classification.</param>
/// <param name="WorldPoints">Ordered lattice coordinates tracing the lineament in latent world space.</param>
/// <param name="Age">Feature age in millions of years.</param>
/// <param name="Intensity">Normalized tectonic intensity factor.</param>
public sealed record TectonicWorldLineament(
    int Id,
    TectonicFeatureKind Kind,
    IReadOnlyList<GridPoint> WorldPoints,
    double Age,
    double Intensity);

/// <summary>
/// A deterministic world-coordinate source for automatic tectonics using spherical domain-warped plate
/// partitioning and balanced geocentric Euler poles. Sampling any crop or full window preserves plate
/// identity and object seeds strictly.
/// </summary>
public sealed class TectonicWorldContext
{
    /// <summary>Width of the fixed cylindrical latent world lattice in cells.</summary>
    public const int WorldWidth = 4096;
    /// <summary>Height of the fixed cylindrical latent world lattice in cells.</summary>
    public const int WorldHeight = 2048;

    private static readonly IGridTopology WorldTopology = new CylindricalXTopology(WorldWidth, WorldHeight);
    private readonly IReadOnlyList<TectonicWorldPlate> _plates;
    private readonly UnitVector3[] _plateSeedVectors;
    private readonly double _warpAmplitude;
    private readonly double _warpFrequency;

    private TectonicWorldContext(
        int worldSeed,
        IReadOnlyList<TectonicWorldPlate> plates,
        UnitVector3[] plateSeedVectors,
        double warpAmplitude,
        double warpFrequency,
        IReadOnlyList<GridPoint> hotspots,
        IReadOnlyList<TectonicWorldLineament> lineaments,
        IReadOnlyList<TectonicWorldLineament> riftSystems)
    {
        WorldSeed = worldSeed;
        _plates = plates;
        _plateSeedVectors = plateSeedVectors;
        _warpAmplitude = warpAmplitude;
        _warpFrequency = warpFrequency;
        Hotspots = hotspots;
        MacroLineaments = lineaments;
        RiftSystems = riftSystems;
    }

    /// <summary>Initializes a deterministic latent tectonic world from <paramref name="worldSeed"/> and <paramref name="options"/>.</summary>
    /// <param name="worldSeed">Seed controlling all latent plate, hotspot, and lineament generation.</param>
    /// <param name="options">Tectonic generation options supplying plate and hotspot counts.</param>
    public TectonicWorldContext(int worldSeed, TectonicPlateGenerationOptions options)
    {
        var generated = Create(worldSeed, options);
        WorldSeed = generated.WorldSeed;
        _plates = generated._plates;
        _plateSeedVectors = generated._plateSeedVectors;
        _warpAmplitude = generated._warpAmplitude;
        _warpFrequency = generated._warpFrequency;
        Hotspots = generated.Hotspots;
        MacroLineaments = generated.MacroLineaments;
        RiftSystems = generated.RiftSystems;
    }

    /// <summary>Gets the seed used to generate this latent tectonic world.</summary>
    public int WorldSeed { get; }
    /// <summary>Gets the latent tectonic plates in deterministic identifier order.</summary>
    public IReadOnlyList<TectonicWorldPlate> Plates => _plates;
    /// <summary>Gets the mantle hotspot coordinates in latent world space.</summary>
    public IReadOnlyList<GridPoint> Hotspots { get; }
    /// <summary>Gets the macro-scale ridge lineaments in latent world space.</summary>
    public IReadOnlyList<TectonicWorldLineament> MacroLineaments { get; }
    /// <summary>Gets the continental rift lineaments in latent world space.</summary>
    public IReadOnlyList<TectonicWorldLineament> RiftSystems { get; }
    /// <summary>Gets the number of latent plates in this world.</summary>
    public int PlateCount => _plates.Count;

    /// <summary>Creates a deterministic <see cref="TectonicWorldContext"/> for the specified seed and options.</summary>
    /// <param name="worldSeed">Seed controlling latent world generation.</param>
    /// <param name="options">Tectonic generation options supplying plate and hotspot counts.</param>
    /// <returns>A newly created <see cref="TectonicWorldContext"/>.</returns>
    public static TectonicWorldContext Create(int worldSeed, TectonicPlateGenerationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var plateCount = Math.Clamp(options.PlateCount ?? 12, 1, 128);
        var seedVectors = new UnitVector3[plateCount];
        var seedPoints = new GridPoint[plateCount];
        var seedGeo = new (double LonDeg, double LatDeg)[plateCount];
        var rawOmegas = new UnitVector3[plateCount];
        var kinds = new TectonicPlateKind[plateCount];

        // 1. Place plate seeds using equal-area spherical sampling with golden-angle longitude stratification
        //    plus deterministic jitter so plates cover the globe evenly without polar crowding.
        const double goldenAngleDeg = 137.50776405003785;
        var baseLonOffset = StableHash.Unit(worldSeed, 0, 0, 0x4F1) * 360.0;
        var contThreshold = Math.Clamp(options.ContinentalSeedRatio * 0.85, 0.0, 0.90);
        var mixedThreshold = Math.Clamp(contThreshold + 0.28, contThreshold, 0.96);

        for (var i = 0; i < plateCount; i++)
        {
            var bandMin = -0.90 + (1.80 * i) / plateCount;
            var bandMax = -0.90 + (1.80 * (i + 1)) / plateCount;
            var sinLat = Math.Clamp(bandMin + StableHash.Unit(worldSeed, i, 0, 0x502) * (bandMax - bandMin), -0.92, 0.92);
            var latDeg = Math.Asin(sinLat) * (180.0 / Math.PI);
            var lonJitter = (StableHash.Unit(worldSeed, i, 0, 0x501) - 0.5) * (360.0 / Math.Max(3.0, Math.Sqrt(plateCount)));
            var lonDeg = NormalizeLongitudeDeg(baseLonOffset + i * goldenAngleDeg + lonJitter);

            var x = Math.Clamp((int)Math.Floor(((lonDeg + 180.0) / 360.0) * WorldWidth), 0, WorldWidth - 1);
            var y = Math.Clamp((int)Math.Floor(((90.0 - latDeg) / 180.0) * WorldHeight), 0, WorldHeight - 1);
            seedPoints[i] = new GridPoint(x, y);
            seedGeo[i] = (lonDeg, latDeg);
            seedVectors[i] = TectonicSpatialMath.GeoToUnitVector(lonDeg, latDeg);

            var kindRoll = StableHash.Unit(worldSeed, i, 0, 0x505);
            kinds[i] = kindRoll < contThreshold
                ? TectonicPlateKind.Continental
                : kindRoll > mixedThreshold
                    ? TectonicPlateKind.Oceanic
                    : TectonicPlateKind.Mixed;

            // Sample Euler pole axis on the sphere avoiding near-collinearity with the plate seed vector.
            var uZ = 2.0 * StableHash.Unit(worldSeed, i, 0, 0x503) - 1.0;
            var r = Math.Sqrt(Math.Max(0.0, 1.0 - uZ * uZ));
            var phi = StableHash.Unit(worldSeed, i, 0, 0x50B) * Math.PI * 2.0;
            var axis = new UnitVector3(r * Math.Cos(phi), r * Math.Sin(phi), uZ).Normalized();
            if (Math.Abs(axis.Dot(seedVectors[i])) > 0.84)
            {
                var fallback = Math.Abs(seedVectors[i].Z) < 0.8 ? new UnitVector3(0, 0, 1) : new UnitVector3(1, 0, 0);
                axis = seedVectors[i].Cross(fallback).Normalized();
            }

            var speed = kinds[i] switch
            {
                TectonicPlateKind.Oceanic => 0.78 + StableHash.Unit(worldSeed, i, 0, 0x504) * 0.65,
                TectonicPlateKind.Continental => 0.40 + StableHash.Unit(worldSeed, i, 0, 0x504) * 0.55,
                _ => 0.55 + StableHash.Unit(worldSeed, i, 0, 0x504) * 0.65
            };
            rawOmegas[i] = axis * speed;
        }

        // Balance net lithosphere angular momentum when multiple plates exist.
        if (plateCount >= 2)
        {
            var meanOmega = new UnitVector3(0, 0, 0);
            for (var i = 0; i < plateCount; i++)
                meanOmega += rawOmegas[i] * (1.0 / plateCount);
            for (var i = 0; i < plateCount; i++)
            {
                var balanced = rawOmegas[i] - meanOmega * 0.80;
                if (balanced.Cross(seedVectors[i]).Length < 0.25)
                {
                    var fallback = Math.Abs(seedVectors[i].Z) < 0.8 ? new UnitVector3(0, 0, 1) : new UnitVector3(1, 0, 0);
                    balanced = seedVectors[i].Cross(fallback).Normalized() * 0.55;
                }

                rawOmegas[i] = balanced;
            }
        }

        var plates = new List<TectonicWorldPlate>(plateCount);
        for (var i = 0; i < plateCount; i++)
        {
            var kind = kinds[i];
            var pole = TectonicSpatialMath.ToEulerPole(rawOmegas[i]);
            var motion = TectonicSpatialMath.EvaluateEulerVelocity(pole, seedGeo[i].LonDeg, seedGeo[i].LatDeg);

            plates.Add(new TectonicWorldPlate(
                new TectonicPlateId(i + 1),
                StableHash.Int32(worldSeed, i, 0, 0x506),
                seedPoints[i],
                motion,
                kind,
                0.65 + StableHash.Unit(worldSeed, i, 0, 0x507) * 0.7,
                kind == TectonicPlateKind.Oceanic ? 1.0 + StableHash.Unit(worldSeed, i, 0, 0x508) * 0.2 : 0.7 + StableHash.Unit(worldSeed, i, 0, 0x508) * 0.3,
                kind == TectonicPlateKind.Oceanic ? 0.45 + StableHash.Unit(worldSeed, i, 0, 0x509) * 0.25 : 0.75 + StableHash.Unit(worldSeed, i, 0, 0x509) * 0.4,
                kind == TectonicPlateKind.Continental ? null : 20.0 + StableHash.Unit(worldSeed, i, 0, 0x50A) * 180.0,
                IsMicroplate: false,
                EulerPole: pole));
        }

        var hotspotCount = Math.Clamp(options.HotspotCount ?? 6, 0, 64);
        var hotspots = Enumerable.Range(0, hotspotCount)
            .Select(i =>
            {
                var sinLat = (StableHash.Unit(worldSeed, i, 0, 0x602) * 2.0 - 1.0) * 0.86;
                var latDeg = Math.Asin(sinLat) * (180.0 / Math.PI);
                var lonDeg = StableHash.Unit(worldSeed, i, 0, 0x601) * 360.0 - 180.0;
                var hx = Math.Clamp((int)Math.Floor(((lonDeg + 180.0) / 360.0) * WorldWidth), 0, WorldWidth - 1);
                var hy = Math.Clamp((int)Math.Floor(((90.0 - latDeg) / 180.0) * WorldHeight), 0, WorldHeight - 1);
                return new GridPoint(hx, hy);
            })
            .ToArray();

        var warpAmplitude = Math.Clamp(options.BoundaryNoise * 0.14, 0.0, 0.22);
        var effectiveScale = options.BoundaryNoiseScale <= 1e-6 ? 2.0 : options.BoundaryNoiseScale;
        var warpFrequency = Math.Clamp(36.0 / effectiveScale, 2.2, 18.0);

        var lineaments = BuildLineaments(worldSeed, 0x700, TectonicFeatureKind.Ridge, Math.Max(1, plateCount / 3));
        var rifts = BuildLineaments(worldSeed, 0x710, TectonicFeatureKind.Rift, Math.Max(1, plateCount / 5));
        return new TectonicWorldContext(worldSeed, plates, seedVectors, warpAmplitude, warpFrequency, hotspots, lineaments, rifts);
    }

    /// <summary>
    /// Samples the nearest spherical domain-warped latent plate at the given world lattice coordinate using
    /// cylindrical X wrapping. Output depends exclusively on world coordinates, <see cref="WorldSeed"/>, and options.
    /// </summary>
    /// <param name="worldX">Latent world X coordinate (wrapped modulo <see cref="WorldWidth"/>).</param>
    /// <param name="worldY">Latent world Y coordinate (clamped to <c>[0, WorldHeight - 1]</c>).</param>
    /// <returns>The identifier of the owning <see cref="TectonicWorldPlate"/> (ties broken by lowest ID).</returns>
    public TectonicPlateId SamplePlateId(int worldX, int worldY)
    {
        var x = GridTopologyMath.NormalizeX(WorldTopology, worldX);
        var y = Math.Clamp(worldY, 0, WorldHeight - 1);
        var p = WorldCellToUnitVector(x, y);

        if (_warpAmplitude > 1e-6)
        {
            var fx = p.X * _warpFrequency;
            var fy = p.Y * _warpFrequency;
            var fz = p.Z * _warpFrequency;
            var wx = TectonicNoise.Fbm3D(fx, fy, fz, seed: WorldSeed + 0x201, octaves: 3) * 2.0 - 1.0;
            var wy = TectonicNoise.Fbm3D(fx + 19.3, fy - 7.1, fz + 11.7, seed: WorldSeed + 0x202, octaves: 3) * 2.0 - 1.0;
            var wz = TectonicNoise.Fbm3D(fx - 13.7, fy + 23.9, fz - 5.3, seed: WorldSeed + 0x203, octaves: 3) * 2.0 - 1.0;
            p = (p + new UnitVector3(wx, wy, wz) * _warpAmplitude).Normalized();
        }

        var bestIndex = 0;
        var bestDot = double.NegativeInfinity;
        for (var i = 0; i < _plateSeedVectors.Length; i++)
        {
            var dot = p.Dot(_plateSeedVectors[i]);
            if (dot > bestDot || (dot.Equals(bestDot) && _plates[i].Id.Value < _plates[bestIndex].Id.Value))
            {
                bestDot = dot;
                bestIndex = i;
            }
        }

        return _plates[bestIndex].Id;
    }

    /// <summary>Samples the nearest spherical domain-warped latent plate at the given world lattice point.</summary>
    /// <param name="worldPoint">Latent world lattice point.</param>
    /// <returns>The identifier of the owning <see cref="TectonicWorldPlate"/>.</returns>
    public TectonicPlateId SamplePlateId(GridPoint worldPoint) => SamplePlateId(worldPoint.X, worldPoint.Y);

    /// <summary>Projects latent world lineaments, hotspots, cratons, and derived events into the local coordinates of <paramref name="window"/>.</summary>
    /// <param name="window">Latent world grid window to project into.</param>
    /// <returns>A <see cref="TectonicHistory"/> in window-local coordinates.</returns>
    public TectonicHistory CreateHistory(GridWindow window)
    {
        var lineaments = MacroLineaments.Concat(RiftSystems)
            .Select(lineament => ProjectLineament(lineament, window))
            .Where(lineament => lineament.Points.Count > 0)
            .ToArray();
        var hotspots = Hotspots
            .Where(point => window.Contains(point.X, point.Y))
            .Select(point => new GridPoint(point.X - window.X, point.Y - window.Y))
            .ToArray();
        var cratons = _plates
            .Where(plate => plate.Kind == TectonicPlateKind.Continental && window.Contains(plate.WorldSeedPoint.X, plate.WorldSeedPoint.Y))
            .Select(plate => new GridPoint(plate.WorldSeedPoint.X - window.X, plate.WorldSeedPoint.Y - window.Y))
            .ToArray();
        var events = lineaments
            .Select((lineament, index) => new TectonicEvent(index + 1, EventFor(lineament.Kind), lineament.Points[lineament.Points.Count / 2], lineament.Age, Math.Max(window.Width, window.Height) * 0.08, lineament.Intensity))
            .ToArray();
        return new TectonicHistory(window.Width, window.Height, lineaments, events, cratons, hotspots);
    }

    private static UnitVector3 WorldCellToUnitVector(int x, int y)
    {
        var lonDeg = -180.0 + ((x + 0.5) / WorldWidth) * 360.0;
        var latDeg = 90.0 - ((y + 0.5) / WorldHeight) * 180.0;
        return TectonicSpatialMath.GeoToUnitVector(lonDeg, latDeg);
    }

    private static double NormalizeLongitudeDeg(double lonDeg)
    {
        var normalized = ((lonDeg + 180.0) % 360.0 + 360.0) % 360.0 - 180.0;
        return normalized;
    }

    private static IReadOnlyList<TectonicWorldLineament> BuildLineaments(int seed, int salt, TectonicFeatureKind kind, int count)
    {
        var result = new List<TectonicWorldLineament>(count);
        for (var i = 0; i < count; i++)
        {
            var startX = (int)(StableHash.Hash(seed, i, 0, salt) % WorldWidth);
            var amplitude = 40 + (int)(StableHash.Hash(seed, i, 0, salt + 1) % 240);
            var points = Enumerable.Range(0, 48)
                .Select(step => new GridPoint(
                    GridTopologyMath.NormalizeX(
                        WorldTopology,
                        startX + (int)Math.Round(Math.Sin(step * 0.32 + StableHash.Unit(seed, i, 0, salt + 2) * 6.2) * amplitude)),
                    Math.Clamp((int)((step + 0.5) * WorldHeight / 48.0), 0, WorldHeight - 1)))
                .Distinct()
                .ToArray();
            result.Add(new TectonicWorldLineament(i + 1 + salt * 100, kind, points, StableHash.Unit(seed, i, 0, salt + 3) * 2400.0, 0.45 + StableHash.Unit(seed, i, 0, salt + 4) * 0.55));
        }

        return result;
    }

    private static TectonicLineament ProjectLineament(TectonicWorldLineament lineament, GridWindow window)
    {
        var points = lineament.WorldPoints
            .Where(point => window.Contains(point.X, point.Y))
            .Select(point => new GridPoint(point.X - window.X, point.Y - window.Y))
            .ToArray();
        return new TectonicLineament(lineament.Id, lineament.Kind, points, lineament.Age, lineament.Intensity);
    }

    private static TectonicEventKind EventFor(TectonicFeatureKind kind) => kind switch
    {
        TectonicFeatureKind.Ridge => TectonicEventKind.OceanOpening,
        TectonicFeatureKind.Rift => TectonicEventKind.ContinentalRifting,
        TectonicFeatureKind.Trench => TectonicEventKind.OceanClosing,
        _ => TectonicEventKind.Volcanism
    };
}
