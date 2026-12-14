namespace MapRegionizer.Core.Terrain;

internal sealed class CoastalFieldBuilder
{
    public CoastalFields Build(ElevationInput context)
    {
        var meanCellKm = context.Metrics.MeanCellKm;
        var extentKm = context.Metrics.CharacteristicExtentKm;
        var shelfFactor = Math.Max(0.0, context.Options.ShelfWidthFactor);

        var passiveShelfWidthKm = shelfFactor <= 0.0
            ? 0.0
            : ClampPhysicalKm(185.0 * shelfFactor, meanCellKm * 0.90, extentKm * 0.11);
        var activeShelfWidthKm = shelfFactor <= 0.0
            ? 0.0
            : ClampPhysicalKm(48.0 * shelfFactor, meanCellKm * 0.55, extentKm * 0.045);

        return new CoastalFields(
            context.ShelfWidth,
            context.InlandScale,
            context.DeepOceanScale,
            passiveShelfWidthKm,
            activeShelfWidthKm);
    }

    private static double ClampPhysicalKm(double desiredKm, double minKm, double maxKm)
    {
        var effectiveMax = Math.Max(minKm, maxKm);
        return Math.Clamp(desiredKm, minKm, effectiveMax);
    }
}

internal sealed record CoastalFields(
    double ShelfWidth,
    double InlandScale,
    double DeepOceanScale,
    double PassiveShelfWidthKm,
    double ActiveShelfWidthKm);
