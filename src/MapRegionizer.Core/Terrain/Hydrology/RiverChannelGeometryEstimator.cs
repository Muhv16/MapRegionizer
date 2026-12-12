using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Spatial;

namespace MapRegionizer.Core.Terrain;

/// <summary>
/// Estimates characteristic channel width and mean depth (in meters) at a river segment's mouth
/// using downstream hydraulic geometry (Leopold &amp; Maddock 1953; Moody &amp; Troutman 2002)
/// coupled with Manning-style slope confinement and geomorphic valley modifiers.
/// Physical cell area is derived from <see cref="MapSpatialContext"/> so estimates remain
/// scale-consistent across grid resolutions and regional/global coverages.
/// </summary>
internal static class RiverChannelGeometryEstimator
{
    private const double DefaultPlanetRadiusKm = 6371.0;

    // Specific runoff calibration: 1.0 unit of dimensionless cell runoff corresponds to
    // ~0.014 m^3/(s*km^2) (~440 mm/yr). At typical temperate localRunoff ~0.65, this yields
    // ~0.0091 m^3/(s*km^2) (~287 mm/yr), matching Earth's mean continental runoff.
    private const double SpecificRunoffM3PerSecPerKm2 = 0.014;

    // Empirical mean-annual downstream hydraulic geometry: W = 4.6 * Q^0.50, D = 0.34 * Q^0.38.
    private const double WidthCoefficient = 4.6;
    private const double WidthExponent = 0.50;
    private const double DepthCoefficient = 0.34;
    private const double DepthExponent = 0.38;

    private const double ReferenceSlope = 1e-4;
    private const double MinWidthMeters = 1.0;
    private const double MaxWidthMeters = 25000.0;
    private const double MinDepthMeters = 0.2;
    private const double MaxDepthMeters = 120.0;

    internal static (double WidthMeters, double DepthMeters) Estimate(
        RiverSegment river,
        MapSpatialContext? spatialContext,
        int gridWidth,
        int gridHeight)
    {
        var (cellAreaKm2, cellLengthMeters) = ComputeCellMetrics(river.Mouth, spatialContext, gridWidth, gridHeight);
        var dischargeM3PerSec = Math.Max(0.05, river.Discharge * cellAreaKm2 * SpecificRunoffM3PerSecPerKm2);

        var baseWidth = WidthCoefficient * Math.Pow(dischargeM3PerSec, WidthExponent);
        var baseDepth = DepthCoefficient * Math.Pow(dischargeM3PerSec, DepthExponent);

        // Steeper bed slopes accelerate flow (Manning's equation), shrinking cross-sectional area,
        // particularly channel width in confined valleys.
        var physicalSlope = Math.Max(0.0, river.MeanSlope) / Math.Max(1.0, cellLengthMeters);
        var slopeRatio = Math.Clamp(physicalSlope / ReferenceSlope, 0.15, 25.0);
        var slopeWidthFactor = Math.Pow(slopeRatio, -0.14);
        var slopeDepthFactor = Math.Pow(slopeRatio, -0.06);

        var (kindWidthFactor, kindDepthFactor) = river.Kind switch
        {
            RiverKind.Mountain => (0.78, 0.90),
            RiverKind.Rift => (0.88, 1.08),
            RiverKind.Deltaic => (1.25, 0.88),
            RiverKind.Endorheic => (0.85, 0.80),
            _ => (1.0, 1.0)
        };

        var (mouthWidthFactor, mouthDepthFactor) = river.MouthKind switch
        {
            RiverMouthKind.Estuary => (1.18, 1.12),
            RiverMouthKind.Delta => (1.15, 0.92),
            RiverMouthKind.MarshDelta => (1.22, 0.88),
            RiverMouthKind.InlandDelta => (1.10, 0.90),
            _ => (1.0, 1.0)
        };

        var width = Math.Clamp(
            baseWidth * slopeWidthFactor * kindWidthFactor * mouthWidthFactor,
            MinWidthMeters,
            MaxWidthMeters);
        var depth = Math.Clamp(
            baseDepth * slopeDepthFactor * kindDepthFactor * mouthDepthFactor,
            MinDepthMeters,
            MaxDepthMeters);

        // Natural open channels retain a width-to-depth ratio of at least 2:1.
        if (width < depth * 2.0)
            width = Math.Min(MaxWidthMeters, depth * 2.0);

        return (Math.Round(width, 2), Math.Round(depth, 2));
    }

    internal static (double CellAreaKm2, double CellLengthMeters) ComputeCellMetrics(
        GridPoint cell,
        MapSpatialContext? spatialContext,
        int gridWidth,
        int gridHeight)
    {
        var safeWidth = Math.Max(1, gridWidth);
        var safeHeight = Math.Max(1, gridHeight);

        if (spatialContext is null)
        {
            // Fallback: equirectangular Earth-sized grid when no explicit spatial context is supplied.
            var latDeg = 90.0 - (Math.Clamp(cell.Y, 0, safeHeight - 1) + 0.5) / safeHeight * 180.0;
            var dLonRad = (360.0 / safeWidth) * Math.PI / 180.0;
            var dLatRad = (180.0 / safeHeight) * Math.PI / 180.0;
            var cosLat = Math.Max(0.08, Math.Cos(latDeg * Math.PI / 180.0));
            var dxKm = DefaultPlanetRadiusKm * cosLat * dLonRad;
            var dyKm = DefaultPlanetRadiusKm * dLatRad;
            var areaKm2 = Math.Max(1e-4, dxKm * dyKm);
            return (areaKm2, Math.Sqrt(areaKm2) * 1000.0);
        }

        var reference = spatialContext.SpatialReference;
        var radiusKm = reference.WorldModel.Kind == WorldModelKind.Spherical
            ? (reference.WorldModel.PlanetRadius ?? DefaultPlanetRadiusKm)
            : DefaultPlanetRadiusKm;

        var clampedX = Math.Clamp(cell.X, 0, reference.GridWidth - 1);
        var clampedY = Math.Clamp(cell.Y, 0, reference.GridHeight - 1);

        var centerGeo = spatialContext.GridToGeographic(new GridCoordinate(clampedX + 0.5, clampedY + 0.5));
        var northGeo = spatialContext.GridToGeographic(new GridCoordinate(clampedX + 0.5, clampedY));
        var southGeo = spatialContext.GridToGeographic(new GridCoordinate(clampedX + 0.5, clampedY + 1.0));

        var dLonRadMapped = (reference.Longitude.SpanDegrees / reference.GridWidth) * Math.PI / 180.0;
        var dLatRadMapped = Math.Abs(northGeo.LatitudeDegrees - southGeo.LatitudeDegrees) * Math.PI / 180.0;
        if (dLatRadMapped <= 1e-12)
            dLatRadMapped = (reference.Coverage.LatitudeSpan / reference.GridHeight) * Math.PI / 180.0;

        var cosCenterLat = Math.Max(0.08, Math.Cos(centerGeo.LatitudeDegrees * Math.PI / 180.0));
        var dxKmMapped = radiusKm * cosCenterLat * dLonRadMapped;
        var dyKmMapped = radiusKm * dLatRadMapped;
        var mappedAreaKm2 = Math.Max(1e-4, dxKmMapped * dyKmMapped);
        return (mappedAreaKm2, Math.Sqrt(mappedAreaKm2) * 1000.0);
    }
}
