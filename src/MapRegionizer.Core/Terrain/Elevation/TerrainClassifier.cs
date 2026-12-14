using MapRegionizer.Core.Domain;

namespace MapRegionizer.Core.Terrain;

internal sealed class TerrainClassifier
{
    public void Classify(
        ElevationRasterSet rasters,
        ElevationInput context,
        TectonicFields tectonicFields,
        BasinFields basinFields,
        MountainFields mountainFields)
    {
        ClassifyTerrain(
            context.Mask,
            context.CrustFields,
            context.SedimentaryBasins,
            context.Metrics,
            context.Noise3D,
            rasters.Elevation,
            rasters.Roughness,
            context.DistanceToLandKm,
            context.DistanceToWaterKm,
            context.LandEnclosure,
            tectonicFields.SedimentSupply,
            tectonicFields.HeatFlow,
            basinFields.BasinInfluence,
            mountainFields.FoothillInfluence,
            mountainFields.RidgeContinuity,
            tectonicFields.RidgeMask,
            tectonicFields.SubductionMask,
            tectonicFields.RiftProvince,
            tectonicFields.RiftGraben,
            rasters.TerrainClasses);
    }

    internal static void ClassifyTerrain(
        MapMask mask,
        CrustFieldMap crustFields,
        SedimentaryBasinMap? sedimentaryBasins,
        TerrainSpatialMetrics metrics,
        TerrainNoise3D noise3D,
        double[] elevation,
        double[] roughness,
        double[] distanceToLandKm,
        double[] distanceToWaterKm,
        double[] landEnclosure,
        double[] sedimentSupply,
        double[] heatFlow,
        double[] basinInfluence,
        double[] foothillInfluence,
        double[] ridgeContinuity,
        double[]? ridgeMask,
        double[]? subductionMask,
        double[] riftProvince,
        double[] riftGraben,
        byte[] terrainClasses)
    {
        var width = mask.Width;
        var height = mask.Height;
        var rows = metrics.Rows;

        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            // Scale-consistent shoreline bands using local row step so equatorial coastlines are never skipped.
            var rowCellKm = Math.Max(rows[y].StepXKm, rows[y].StepYKm);
            var beachMaxDistKm = Math.Max(65.0, rowCellKm * 1.12);
            var deltaMaxDistKm = Math.Max(140.0, rowCellKm * 1.65);
            var coastalPlainMaxDistKm = Math.Max(240.0, rowCellKm * 2.50);

            for (var x = 0; x < width; x++)
            {
                var point = new GridPoint(x, y);
                var index = rowOffset + x;
                var province = crustFields.GetProvinceKind(x, y);
                var value = elevation[index];

                if (!mask.IsLand(point))
                {
                    var ridgeSignal = ridgeMask is not null ? ridgeMask[index] : 0.0;
                    var subductionSignal = subductionMask is not null ? subductionMask[index] : 0.0;
                    terrainClasses[index] = (byte)ClassifyBathymetry(
                        crustFields,
                        province,
                        noise3D,
                        value,
                        x,
                        y,
                        distanceToLandKm[index],
                        landEnclosure[index],
                        ridgeSignal,
                        subductionSignal,
                        riftProvince[index] * 0.42 + riftGraben[index] * 0.72);
                    continue;
                }

                var distToWaterKm = double.IsFinite(distanceToWaterKm[index]) ? distanceToWaterKm[index] : 10000.0;
                var sedKind = sedimentaryBasins is not null ? sedimentaryBasins.GetBasinKind(x, y) : SedimentaryBasinKind.None;
                var sediment = sedimentSupply[index];
                var basin = basinInfluence[index];
                var foothill = foothillInfluence[index];
                var ridge = ridgeContinuity[index];
                var rough = roughness[index];
                _ = heatFlow[index];

                var terrainClass = ClassifyLandCell(
                    x,
                    y,
                    value,
                    distToWaterKm,
                    beachMaxDistKm,
                    deltaMaxDistKm,
                    coastalPlainMaxDistKm,
                    province,
                    sedKind,
                    sediment,
                    basin,
                    foothill,
                    ridge,
                    rough,
                    noise3D);

                terrainClasses[index] = (byte)terrainClass;
                roughness[index] = AdjustRoughnessForTerrainClass(rough, terrainClass, ridge);
            }
        }
    }

    private static TerrainClassKind ClassifyLandCell(
        int x,
        int y,
        double value,
        double distToWaterKm,
        double beachMaxDistKm,
        double deltaMaxDistKm,
        double coastalPlainMaxDistKm,
        TectonicProvinceKind province,
        SedimentaryBasinKind sedKind,
        double sediment,
        double basin,
        double foothill,
        double ridge,
        double rough,
        TerrainNoise3D noise3D)
    {
        // 1. Narrow shoreline fringe (low coastal strip immediately bordering water).
        if (value < 42.0 && distToWaterKm <= beachMaxDistKm)
            return TerrainClassKind.Beach;

        // 2. Alpine, Andean, and prominent fold-belt mountains.
        if (value >= 2350.0)
            return TerrainClassKind.Mountain;

        if (value >= 1800.0 && (ridge >= 0.24 || rough >= 0.42 || sedKind != SedimentaryBasinKind.Intermontane))
            return TerrainClassKind.Mountain;

        if (value >= 1150.0 && ridge >= 0.48)
            return TerrainClassKind.Mountain;

        // 3. Elevated intermontane depressions and high active rift graben floors (Tarim / Altiplano / East African troughs).
        if ((sedKind == SedimentaryBasinKind.Intermontane || province == TectonicProvinceKind.IntermontaneBasin) &&
            value < 2250.0 && ridge < 0.44)
        {
            return TerrainClassKind.DryBasin;
        }

        if (sedKind == SedimentaryBasinKind.RiftGraben && ridge < 0.38)
        {
            if (value >= 650.0 && value < 1250.0)
                return TerrainClassKind.DryBasin;

            if (value < 650.0)
                return TerrainClassKind.SedimentaryBasin;
        }

        // 4. Broad elevated plateaus and continental flood-basalt LIP tablelands.
        if (value >= 780.0 && value < 2350.0 && distToWaterKm > 160.0 && ridge < 0.38 && rough < 0.60)
        {
            if (province == TectonicProvinceKind.LargeIgneousProvince)
                return TerrainClassKind.DesertPlateauCandidate;

            if (basin < 0.55 && noise3D.Fbm(x, y, wavelengthKm: 1500.0, salt: 0x4107, octaves: 2) > 0.54)
                return TerrainClassKind.DesertPlateauCandidate;
        }

        // 5. Highlands: foothills, shields, greenstone ridges, ancient fold belts, rift shoulders, and elevated uplands.
        if (value >= 650.0)
            return TerrainClassKind.Highland;

        if (value >= 460.0 &&
            (foothill >= 0.26 ||
             ridge >= 0.28 ||
             province is TectonicProvinceKind.CratonShield
                 or TectonicProvinceKind.GreenstoneBelt
                 or TectonicProvinceKind.AncientFoldBelt
                 or TectonicProvinceKind.LargeIgneousProvince
                 or TectonicProvinceKind.ContinentalRift))
        {
            return TerrainClassKind.Highland;
        }

        // 6. Low coastal deltas and coastal plains.
        if (value < 125.0 && distToWaterKm <= deltaMaxDistKm &&
            (sedKind is SedimentaryBasinKind.PassiveMargin or SedimentaryBasinKind.Aulacogen or SedimentaryBasinKind.Foreland ||
             sediment > 0.24 ||
             basin > 0.34))
        {
            return TerrainClassKind.DeltaCandidate;
        }

        if (value < 210.0 && distToWaterKm <= coastalPlainMaxDistKm)
            return TerrainClassKind.CoastalPlain;

        // 7. Interior dry basins (endorheic arid depressions inside continents).
        if (value < 860.0 && distToWaterKm > 300.0 && basin > 0.34 && sediment < 0.56 &&
            noise3D.Fbm(x, y, wavelengthKm: 1800.0, salt: 0x4101, octaves: 2) > 0.56)
        {
            return TerrainClassKind.DryBasin;
        }

        // 8. Alluvial piedmont plains and ancient aulacogen river corridors.
        if (foothill > 0.16 && (sedKind == SedimentaryBasinKind.Foreland || basin > 0.18 || sediment > 0.12))
            return TerrainClassKind.AlluvialPlain;

        if (sedKind == SedimentaryBasinKind.Aulacogen && value < 440.0)
            return TerrainClassKind.AlluvialPlain;

        // 9. Sedimentary basins (intracratonic sags, foreland troughs, back-arc basins, inner passive margins).
        if (value < 580.0 &&
            (sedKind is SedimentaryBasinKind.IntracratonicSag or SedimentaryBasinKind.Foreland or SedimentaryBasinKind.BackArc ||
             (sedKind == SedimentaryBasinKind.PassiveMargin && distToWaterKm > 180.0) ||
             basin > 0.36))
        {
            return TerrainClassKind.SedimentaryBasin;
        }

        // 10. Remaining craton platforms and interior plains.
        return TerrainClassKind.InteriorLowland;
    }

    internal static TerrainClassKind ClassifyBathymetry(
        CrustFieldMap crustFields,
        TectonicProvinceKind province,
        TerrainNoise3D noise3D,
        double elevation,
        int x,
        int y,
        double distanceToLandKm,
        double enclosure,
        double ridge,
        double subduction,
        double rift)
    {
        var coastal = crustFields.GetCoastalZone(x, y);
        var oceanicAge = crustFields.GetOceanicAge(x, y);
        var distKm = double.IsFinite(distanceToLandKm) ? distanceToLandKm : 10000.0;

        // 1. Deep oceanic subduction trenches.
        if ((province == TectonicProvinceKind.OceanicTrench && elevation < -4600.0) ||
            elevation < -5700.0 ||
            (subduction > 0.42 && elevation < -4200.0))
        {
            return TerrainClassKind.Trench;
        }

        // 2. Mid-ocean spreading ridges and submerged volcanic island arcs.
        if ((province == TectonicProvinceKind.MidOceanRidge && elevation > -3600.0) ||
            (province == TectonicProvinceKind.OceanicArc && elevation < -80.0 && elevation > -3400.0) ||
            (ridge > 0.40 && elevation > -3200.0 && distKm > 160.0))
        {
            return TerrainClassKind.SubmarineRidge;
        }

        // 3. Oceanic basalt plateaus and shallow continental shelf banks.
        if (province == TectonicProvinceKind.OceanicPlateau && elevation > -2800.0)
            return TerrainClassKind.ShallowBank;

        if (elevation > -180.0 && distKm <= 340.0 &&
            noise3D.Fbm(x, y, wavelengthKm: 420.0, salt: 0x5107, octaves: 2) > 0.62)
        {
            return TerrainClassKind.ShallowBank;
        }

        // 4. Enclosed epicontinental / inland seas and narrow marine straits.
        if (enclosure > 0.58 && distKm <= 480.0 && elevation > -2800.0)
            return TerrainClassKind.InlandSeaDepth;

        if (enclosure > 0.40 && distKm <= 260.0 && elevation < -250.0 && elevation > -3600.0)
            return TerrainClassKind.StraitDepth;

        // 5. Back-arc troughs and submarine extensional/fracture channels.
        if ((province == TectonicProvinceKind.BackArcOceanic && elevation < -2200.0) ||
            (rift > 0.42 && elevation < -1400.0))
        {
            return TerrainClassKind.DeepChannel;
        }

        // 6. Continental shelves and upper slopes.
        if (elevation > -550.0 ||
            (coastal is CoastalZoneKind.Shelf or CoastalZoneKind.ShallowSea && elevation > -900.0) ||
            (province == TectonicProvinceKind.PassiveMarginShelf && elevation > -1100.0))
        {
            return TerrainClassKind.ShelfSea;
        }

        // 7. Old deep abyssal ocean basins.
        if (elevation < -4650.0 ||
            (double.IsFinite(oceanicAge) && oceanicAge > 105.0 && elevation < -4400.0))
        {
            return TerrainClassKind.AbyssalBasin;
        }

        return TerrainClassKind.Ocean;
    }

    internal static double AdjustRoughnessForTerrainClass(double roughness, TerrainClassKind terrainClass, double ridgeContinuity)
    {
        var target = terrainClass switch
        {
            TerrainClassKind.Beach => 0.06,
            TerrainClassKind.CoastalPlain => 0.13,
            TerrainClassKind.AlluvialPlain => 0.16,
            TerrainClassKind.InteriorLowland => 0.18,
            TerrainClassKind.SedimentaryBasin => 0.11,
            TerrainClassKind.DryBasin => 0.19,
            TerrainClassKind.DeltaCandidate => 0.09,
            TerrainClassKind.DesertPlateauCandidate => 0.24,
            TerrainClassKind.Highland => 0.36,
            TerrainClassKind.Mountain => 0.58 + ridgeContinuity * 0.26,
            _ => roughness
        };

        return Math.Clamp(roughness * 0.58 + target * 0.42, 0.03, 1.0);
    }
}
