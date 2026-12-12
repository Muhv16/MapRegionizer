using MapRegionizer.Core.Domain;
using MapRegionizer.Core.Spatial;

namespace MapRegionizer.Core.Terrain;

/// <summary>
/// Estimates characteristic channel width and mean depth (in meters) at a river segment's mouth
/// using downstream hydraulic geometry (Leopold &amp; Maddock 1953; Moody &amp; Troutman 2002)
/// coupled with Manning-style slope confinement and geomorphic valley modifiers.
/// Physical discharge and cell scale are derived from <see cref="HydrologySpatialMetrics"/>
/// so estimates remain scale-consistent across latitudes, grid resolutions, and PlanetRadius units.
/// </summary>
internal static class RiverChannelGeometryEstimator
{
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
        int gridHeight,
        double? physicalDischargeM3PerSec = null)
    {
        var (cellAreaKm2, cellLengthMeters) = HydrologySpatialMetrics.ComputeCellMetrics(
            river.Mouth,
            spatialContext,
            gridWidth,
            gridHeight);
        var dischargeM3PerSec = physicalDischargeM3PerSec is > 0.0
            ? Math.Max(0.05, physicalDischargeM3PerSec.Value)
            : Math.Max(0.05, river.Discharge * cellAreaKm2 * HydrologySpatialMetrics.SpecificRunoffM3PerSecPerKm2);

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
        int gridHeight) =>
        HydrologySpatialMetrics.ComputeCellMetrics(cell, spatialContext, gridWidth, gridHeight);
}
