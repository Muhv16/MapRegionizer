namespace MapRegionizer.Core.Terrain;

internal sealed class MountainFieldBuilder
{
    public MountainFields Build(ElevationInput context, OrogenReliefFields orogenRelief)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(orogenRelief);

        // Assemble canonical mountain network rasters directly from multi-age OrogenReliefFields
        // so Hydrology, Climate, and TerrainClassifier see ALL mountain chains (Alpine, Reactivated,
        // Mesozoic, Hercynian, Caledonian, Baikalian) without the legacy <= 0.42 cap.
        var length = context.Length;
        var ridgeContinuity = new double[length];
        var mountainPassPotential = new double[length];
        var foothillInfluence = new double[length];

        for (var i = 0; i < length; i++)
        {
            var ridge = Math.Clamp(orogenRelief.RidgeContinuity[i], 0.0, 1.0);
            var pass = Math.Clamp(orogenRelief.MountainPassPotential[i], 0.0, 1.0);
            var foothill = Math.Clamp(orogenRelief.FoothillInfluence[i], 0.0, 1.0);

            // Suppress pass potential where an intersecting major ridge spine dominates.
            if (ridge > 0.72)
                pass *= Math.Clamp(1.0 - (ridge - 0.72) / 0.28, 0.25, 1.0);

            ridgeContinuity[i] = ridge;
            mountainPassPotential[i] = pass;
            foothillInfluence[i] = foothill;
        }

        return new MountainFields(ridgeContinuity, mountainPassPotential, foothillInfluence);
    }
}
