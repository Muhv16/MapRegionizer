namespace MapRegionizer.Rendering;

public sealed class MapRenderOptions
{
    public float Scale { get; init; } = 1;
    public float BorderWidth { get; init; } = 2;
    public RgbaColor LandColor { get; init; } = RgbaColor.White;
    public RgbaColor WaterColor { get; init; } = RgbaColor.Blue;
    public RgbaColor RegionBorderColor { get; init; } = RgbaColor.Black;
}

public class TectonicPlateRenderOptions
{
    public float Scale { get; init; } = 1;
    public float PlateBoundaryWidth { get; init; } = 1;
    public int PlateIdDigitScale { get; init; } = 3;
    public RgbaColor LandColor { get; init; } = RgbaColor.White;
    public RgbaColor WaterColor { get; init; } = RgbaColor.DeepSkyBlue;
    public RgbaColor PlateBoundaryColor { get; init; } = RgbaColor.Red;
    public RgbaColor PlateIdColor { get; init; } = RgbaColor.Black;
    public RgbaColor PlateIdBackgroundColor { get; init; } = RenderingColor.FromRgba(255, 255, 255, 180);
}

public sealed class CrustRenderOptions : TectonicPlateRenderOptions
{
    public CrustRenderOptions()
    {
        PlateBoundaryColor = RenderingColor.FromRgb(190, 30, 42);
        PlateBoundaryWidth = 0.75f;
    }

    public bool DrawPlateBoundaries { get; init; }
    public int CrustSmoothingRadius { get; init; } = 1;
    public RgbaColor ContinentalColor { get; init; } = RenderingColor.FromRgb(213, 190, 142);
    public RgbaColor OceanicColor { get; init; } = RenderingColor.FromRgb(25, 93, 154);
    public RgbaColor ShelfColor { get; init; } = RenderingColor.FromRgb(83, 171, 185);
    public RgbaColor ArcColor { get; init; } = RenderingColor.FromRgb(225, 113, 74);
    public RgbaColor RiftColor { get; init; } = RenderingColor.FromRgb(202, 79, 132);
    public RgbaColor TerraneColor { get; init; } = RenderingColor.FromRgb(159, 139, 198);
    public RgbaColor UnknownColor { get; init; } = RgbaColor.DarkGray;
    public RgbaColor ShelfTintColor { get; init; } = RenderingColor.FromRgb(162, 224, 218);
    public RgbaColor SlopeTintColor { get; init; } = RenderingColor.FromRgb(49, 115, 158);
    public RgbaColor PassiveMarginTintColor { get; init; } = RenderingColor.FromRgb(128, 190, 151);
    public RgbaColor ActiveMarginTintColor { get; init; } = RenderingColor.FromRgb(232, 82, 77);
    public RgbaColor ShallowSeaTintColor { get; init; } = RenderingColor.FromRgb(99, 213, 224);
    public double CoastalZoneTintStrength { get; init; } = 0;
}

public sealed class ElevationRenderOptions : TectonicPlateRenderOptions
{
    public ElevationRenderOptions()
    {
        PlateBoundaryColor = RenderingColor.FromRgba(40, 30, 25, 120);
        PlateBoundaryWidth = 0.65f;
    }

    public bool DrawHillshade { get; init; } = true;
    public bool DrawPlateBoundaries { get; init; }
    public ElevationRenderMode Mode { get; init; } = ElevationRenderMode.FinalElevation;
    public double HillshadeStrength { get; init; } = 0.42;
    public double OceanHillshadeStrength { get; init; } = 0.035;
    public double HillshadeElevationScale { get; init; } = 3200;
    public double DeepOceanDepthMeters { get; init; } = -6500;
    public double SnowElevationMeters { get; init; } = 3200;
    public RgbaColor DeepWaterColor { get; init; } = RenderingColor.FromRgb(16, 53, 105);
    public RgbaColor ShelfWaterColor { get; init; } = RenderingColor.FromRgb(47, 133, 169);
    public RgbaColor ShallowWaterColor { get; init; } = RenderingColor.FromRgb(113, 198, 196);
    public RgbaColor LakeDepthColor { get; init; } = RenderingColor.FromRgb(27, 98, 136);
    public RgbaColor TectonicLakeDepthColor { get; init; } = RenderingColor.FromRgb(20, 81, 132);
    public RgbaColor VolcanicLakeDepthColor { get; init; } = RenderingColor.FromRgb(31, 88, 121);
    public double LakeDepthTintStrength { get; init; } = 0.26;
    public RgbaColor DeepChannelColor { get; init; } = RenderingColor.FromRgb(24, 78, 128);
    public RgbaColor ShallowBankColor { get; init; } = RenderingColor.FromRgb(136, 213, 194);
    public RgbaColor AbyssalBasinColor { get; init; } = RenderingColor.FromRgb(12, 43, 92);
    public RgbaColor SubmarineRidgeColor { get; init; } = RenderingColor.FromRgb(76, 168, 180);
    public RgbaColor TrenchColor { get; init; } = RenderingColor.FromRgb(8, 35, 82);
    public RgbaColor StraitDepthColor { get; init; } = RenderingColor.FromRgb(28, 105, 151);
    public RgbaColor InlandSeaDepthColor { get; init; } = RenderingColor.FromRgb(73, 166, 181);
    public RgbaColor BeachColor { get; init; } = RenderingColor.FromRgb(172, 202, 132);
    public RgbaColor LowlandColor { get; init; } = RenderingColor.FromRgb(96, 156, 88);
    public RgbaColor CoastalPlainColor { get; init; } = RenderingColor.FromRgb(137, 190, 117);
    public RgbaColor AlluvialPlainColor { get; init; } = RenderingColor.FromRgb(116, 168, 92);
    public RgbaColor InteriorLowlandColor { get; init; } = RenderingColor.FromRgb(91, 145, 83);
    public RgbaColor SedimentaryBasinColor { get; init; } = RenderingColor.FromRgb(151, 178, 116);
    public RgbaColor DryBasinColor { get; init; } = RenderingColor.FromRgb(174, 157, 105);
    public RgbaColor DeltaCandidateColor { get; init; } = RenderingColor.FromRgb(119, 198, 139);
    public RgbaColor DesertPlateauCandidateColor { get; init; } = RenderingColor.FromRgb(168, 151, 94);
    public RgbaColor HighlandColor { get; init; } = RenderingColor.FromRgb(116, 145, 80);
    public RgbaColor UplandColor { get; init; } = RenderingColor.FromRgb(160, 144, 86);
    public RgbaColor MountainColor { get; init; } = RenderingColor.FromRgb(126, 118, 111);
    public RgbaColor SnowColor { get; init; } = RenderingColor.FromRgb(238, 241, 235);
}

public sealed class RiverRenderOptions
{
    public float Scale { get; init; } = 1;
    public bool DrawDebugMarkers { get; init; }
    public double Opacity { get; init; } = 1.0;
    public double MinRiverWidth { get; init; } = 0.35;
    public double MaxRiverWidth { get; init; } = 3.2;
    public double WidthLowPercentile { get; init; } = 0.10;
    public double WidthHighPercentile { get; init; } = 0.98;
    public double WidthGamma { get; init; } = 1.7;
    public double OutletMarkerRadius { get; init; } = 1.6;
    public RgbaColor PlainRiverColor { get; init; } = RenderingColor.FromRgba(35, 113, 188, 180);
    public RgbaColor MountainRiverColor { get; init; } = RenderingColor.FromRgba(90, 183, 220, 180);
    public RgbaColor RiftRiverColor { get; init; } = RenderingColor.FromRgba(43, 104, 174, 180);
    public RgbaColor DeltaRiverColor { get; init; } = RenderingColor.FromRgba(42, 151, 177, 180);
    public RgbaColor EndorheicRiverColor { get; init; } = RenderingColor.FromRgba(58, 137, 163, 180);
    public RgbaColor DeltaColor { get; init; } = RenderingColor.FromRgba(61, 180, 166, 180);
    public RgbaColor MarshDeltaColor { get; init; } = RenderingColor.FromRgba(72, 170, 126, 180);
    public RgbaColor InlandDeltaColor { get; init; } = RenderingColor.FromRgba(85, 150, 142, 180);
    public RgbaColor OutletColor { get; init; } = RenderingColor.FromRgba(230, 247, 255, 160);
}

public sealed class ClimateRenderOptions
{
    public float Scale { get; init; } = 1;
    public ClimateRenderMode Mode { get; init; } = ClimateRenderMode.Biomes;
    public bool DrawHillshade { get; init; } = true;
    public bool DrawRivers { get; init; } = true;
    public bool DrawRiverValleyAccents { get; init; } = true;
    public double LandReliefBlend { get; init; } = 0.24;
    public double HighlandReliefBlend { get; init; } = 0.34;
    public double MountainReliefBlend { get; init; } = 0.52;
    public double PlateauReliefBlend { get; init; } = 0.42;
    public double BasinReliefBlend { get; init; } = 0.32;
    public double MountainTintStrength { get; init; } = 0.42;
    public double IceOverlayStrength { get; init; } = 0.84;
    public double SnowOverlayThreshold { get; init; } = 0.08;
    public double RiverValleyOverlayStrength { get; init; } = 0.22;
    public double RiverValleyOverlayThreshold { get; init; } = 0.48;
    public double RiverValleyOverlayGamma { get; init; } = 1.85;
    public double WetlandOverlayStrength { get; init; } = 0.42;
    public double BiomeHillshadeStrength { get; init; } = 0.48;
    public double BiomeBoundaryBlend { get; init; } = 0.16;
    public double BiomeCenterSaturationBoost { get; init; } = 1.16;
    public double BiomeCenterValueBoost { get; init; } = 0.015;
    public double TextureStrength { get; init; } = 0.12;
    public double DesertWarmthStrength { get; init; } = 0.20;
    public double DesertDuneStrength { get; init; } = 0.18;
    public double DesertRockStrength { get; init; } = 0.22;
    public double MinRiverWidth { get; init; } = 0.38;
    public double MaxRiverWidth { get; init; } = 2.25;
    public double RiverValleyAccentMinWidth { get; init; } = 0.45;
    public double RiverValleyAccentMaxWidth { get; init; } = 1.65;
    public double RiverValleyAccentGamma { get; init; } = 1.35;
    public double RiverWidthLowPercentile { get; init; } = 0.06;
    public double RiverWidthHighPercentile { get; init; } = 0.98;
    public double RiverWidthGamma { get; init; } = 1.55;
    public double PresentationRiverOpacity { get; init; } = 0.82;
    public ElevationRenderOptions Elevation { get; init; } = new()
    {
        DrawHillshade = true,
        HillshadeStrength = 0.50,
        OceanHillshadeStrength = 0.06
    };
    public RgbaColor OceanColor { get; init; } = RenderingColor.FromRgb(42, 113, 162);
    public RgbaColor TropicalRainforestColor { get; init; } = RenderingColor.FromRgb(20, 117, 63);
    public RgbaColor MonsoonForestColor { get; init; } = RenderingColor.FromRgb(58, 151, 77);
    public RgbaColor DryTropicalForestColor { get; init; } = RenderingColor.FromRgb(113, 166, 68);
    public RgbaColor TropicalSeasonalForestColor { get; init; } = RenderingColor.FromRgb(96, 163, 82);
    public RgbaColor SavannaColor { get; init; } = RenderingColor.FromRgb(190, 186, 54);
    public RgbaColor OpenWoodlandColor { get; init; } = RenderingColor.FromRgb(132, 168, 67);
    public RgbaColor HotDesertColor { get; init; } = RenderingColor.FromRgb(229, 161, 70);
    public RgbaColor SemiDesertColor { get; init; } = RenderingColor.FromRgb(224, 196, 119);
    public RgbaColor RockyDesertColor { get; init; } = RenderingColor.FromRgb(150, 126, 105);
    public RgbaColor SaltFlatColor { get; init; } = RenderingColor.FromRgb(218, 214, 188);
    public RgbaColor ColdDesertColor { get; init; } = RenderingColor.FromRgb(155, 158, 145);
    public RgbaColor SteppeColor { get; init; } = RenderingColor.FromRgb(197, 170, 66);
    public RgbaColor XericShrublandColor { get; init; } = RenderingColor.FromRgb(163, 146, 105);
    public RgbaColor MediterraneanShrublandColor { get; init; } = RenderingColor.FromRgb(101, 132, 61);
    public RgbaColor TemperateGrasslandColor { get; init; } = RenderingColor.FromRgb(139, 198, 84);
    public RgbaColor TemperateForestColor { get; init; } = RenderingColor.FromRgb(70, 143, 83);
    public RgbaColor TemperateRainforestColor { get; init; } = RenderingColor.FromRgb(40, 128, 106);
    public RgbaColor BorealForestColor { get; init; } = RenderingColor.FromRgb(61, 111, 86);
    public RgbaColor TundraColor { get; init; } = RenderingColor.FromRgb(151, 161, 133);
    public RgbaColor PolarDesertColor { get; init; } = RenderingColor.FromRgb(197, 201, 190);
    public RgbaColor IceColor { get; init; } = RenderingColor.FromRgb(235, 242, 243);
    public RgbaColor AlpineTundraColor { get; init; } = RenderingColor.FromRgb(144, 137, 126);
    public RgbaColor WetlandColor { get; init; } = RenderingColor.FromRgb(72, 143, 128);
    public RgbaColor FloodplainColor { get; init; } = RenderingColor.FromRgb(94, 163, 112);
    public RgbaColor MarshColor { get; init; } = RenderingColor.FromRgb(54, 137, 121);
    public RgbaColor MangroveColor { get; init; } = RenderingColor.FromRgb(25, 111, 87);
    public RgbaColor MontaneForestColor { get; init; } = RenderingColor.FromRgb(67, 126, 84);
    public RgbaColor CloudForestColor { get; init; } = RenderingColor.FromRgb(42, 130, 104);
    public RgbaColor SnowyMountainColor { get; init; } = RenderingColor.FromRgb(202, 210, 205);
    public RgbaColor VolcanicBadlandsColor { get; init; } = RenderingColor.FromRgb(121, 102, 91);
    public RgbaColor MountainColor { get; init; } = RenderingColor.FromRgb(128, 124, 112);
    public RgbaColor DryMountainColor { get; init; } = RenderingColor.FromRgb(158, 139, 106);
    public RgbaColor ColdMountainColor { get; init; } = RenderingColor.FromRgb(142, 145, 139);
    public RgbaColor RiverValleyOverlayColor { get; init; } = RenderingColor.FromRgb(62, 184, 104);
    public RgbaColor WetlandOverlayColor { get; init; } = RenderingColor.FromRgb(43, 139, 132);
    public RgbaColor RiverValleyAccentColor { get; init; } = RenderingColor.FromRgb(75, 214, 119);
    public RgbaColor RiverValleyMajorAccentColor { get; init; } = RenderingColor.FromRgb(67, 188, 169);
    public RgbaColor PresentationRiverColor { get; init; } = RenderingColor.FromRgb(36, 119, 205);
    public RgbaColor PresentationMountainRiverColor { get; init; } = RenderingColor.FromRgb(82, 184, 226);
    public RgbaColor PresentationDeltaRiverColor { get; init; } = RenderingColor.FromRgb(31, 158, 179);
    public RgbaColor DesertSunColor { get; init; } = RenderingColor.FromRgb(246, 188, 76);
    public RgbaColor DesertDuneColor { get; init; } = RenderingColor.FromRgb(255, 222, 130);
    public RgbaColor DesertRockColor { get; init; } = RenderingColor.FromRgb(111, 95, 88);
    public RgbaColor TextureLightColor { get; init; } = RenderingColor.FromRgb(255, 246, 198);
    public RgbaColor TextureDarkColor { get; init; } = RenderingColor.FromRgb(34, 50, 38);
    public RgbaColor WetlandTextureLightColor { get; init; } = RenderingColor.FromRgb(110, 192, 166);
    public RgbaColor WetlandTextureDarkColor { get; init; } = RenderingColor.FromRgb(22, 76, 91);
    public RgbaColor UnknownBiomeColor { get; init; } = RgbaColor.DarkGray;
    public RgbaColor ExtremeColdColor { get; init; } = RenderingColor.FromRgb(51, 85, 155);
    public RgbaColor ColdColor { get; init; } = RenderingColor.FromRgb(106, 169, 203);
    public RgbaColor CoolColor { get; init; } = RenderingColor.FromRgb(121, 177, 128);
    public RgbaColor WarmColor { get; init; } = RenderingColor.FromRgb(218, 180, 91);
    public RgbaColor HotColor { get; init; } = RenderingColor.FromRgb(191, 76, 58);
    public RgbaColor DryColor { get; init; } = RenderingColor.FromRgb(210, 184, 112);
    public RgbaColor WetColor { get; init; } = RenderingColor.FromRgb(42, 124, 112);
    public RgbaColor RainColor { get; init; } = RenderingColor.FromRgb(47, 116, 187);
    public RgbaColor LowSeasonalityColor { get; init; } = RenderingColor.FromRgb(82, 158, 153);
    public RgbaColor HighSeasonalityColor { get; init; } = RenderingColor.FromRgb(176, 91, 75);
    public RgbaColor LowHabitabilityColor { get; init; } = RenderingColor.FromRgb(70, 75, 78);
    public RgbaColor HighHabitabilityColor { get; init; } = RenderingColor.FromRgb(107, 184, 111);
    public RgbaColor LowAgricultureColor { get; init; } = RenderingColor.FromRgb(92, 83, 70);
    public RgbaColor HighAgricultureColor { get; init; } = RenderingColor.FromRgb(194, 187, 83);
    public RgbaColor NoIceColor { get; init; } = RenderingColor.FromRgb(58, 111, 134);
}

public sealed class TectonicFeatureRenderOptions : TectonicPlateRenderOptions
{
    public TectonicFeatureRenderOptions()
    {
        PlateBoundaryColor = RenderingColor.FromRgba(255, 80, 70, 150);
        PlateBoundaryWidth = 0.75f;
    }

    public TectonicFeatureRenderMode Mode { get; init; } = TectonicFeatureRenderMode.Summary;
    public bool DrawPlateBoundaries { get; init; }
    public int MaxConnectedFeatureStep { get; init; } = 6;
    public int MaxBoundaryDerivedPointMarkers { get; init; } = 1600;
    public int MaxBoundaryDerivedSummaryMarkers { get; init; } = 90;
    public int MaxHistoricalSummaryMarkers { get; init; } = 260;
    public int MaxHotspotSummaryMarkers { get; init; } = 1;
    public int MinBoundaryDerivedLinePoints { get; init; } = 24;
    public int MinHistoricalLinePoints { get; init; } = 8;
    public int MinOrogenLinePoints { get; init; } = 28;
    public double MinConnectedStepRatio { get; init; } = 0.75;
    public bool DrawFeatureFields { get; init; } = true;
    public double MinimumVisibleFieldStrength { get; init; } = 0.08;
    public double UpliftFieldThreshold { get; init; } = 0.42;
    public double SubsidenceFieldThreshold { get; init; } = 0.32;
    public double VolcanismFieldThreshold { get; init; } = 0.28;
    public double HeatFlowFieldThreshold { get; init; } = 0.34;
    public double SeismicityFieldThreshold { get; init; } = 0.68;
    public double FieldSaturation { get; init; } = 1.0;
    public double FieldGamma { get; init; } = 1.35;
    public double FieldIntensity { get; init; } = 0.34;
    public double SeismicityFieldIntensity { get; init; } = 0.12;
    public float FeatureWidth { get; init; } = 1.25f;
    public float MajorFeatureWidth { get; init; } = 1.75f;
    public float OrogenFeatureWidth { get; init; } = 1.1f;
    public float PointFeatureWidth { get; init; } = 3;
    public bool DrawUpliftFieldInSummary { get; init; } = false;
    public bool DrawSeismicityFieldInSummary { get; init; } = false;
    public RgbaColor BackgroundColor { get; init; } = RenderingColor.FromRgb(23, 36, 47);
    public RgbaColor UpliftColor { get; init; } = RenderingColor.FromRgb(226, 164, 72);
    public RgbaColor SubsidenceColor { get; init; } = RenderingColor.FromRgb(53, 113, 181);
    public RgbaColor VolcanismColor { get; init; } = RenderingColor.FromRgb(235, 69, 67);
    public RgbaColor SeismicityColor { get; init; } = RenderingColor.FromRgb(204, 176, 91);
    public RgbaColor HeatFlowColor { get; init; } = RenderingColor.FromRgb(213, 102, 183);
    public RgbaColor RidgeColor { get; init; } = RenderingColor.FromRgb(88, 214, 226);
    public RgbaColor TrenchColor { get; init; } = RenderingColor.FromRgb(35, 24, 30);
    public RgbaColor ArcColor { get; init; } = RenderingColor.FromRgb(255, 140, 74);
    public RgbaColor RiftColor { get; init; } = RenderingColor.FromRgb(241, 77, 143);
    public RgbaColor SutureColor { get; init; } = RenderingColor.FromRgb(126, 113, 88);
    public RgbaColor OrogenColor { get; init; } = RenderingColor.FromRgb(219, 158, 74);
    public RgbaColor CratonColor { get; init; } = RenderingColor.FromRgb(132, 176, 118);
    public RgbaColor PassiveMarginColor { get; init; } = RenderingColor.FromRgb(142, 206, 171);
    public RgbaColor HotspotColor { get; init; } = RenderingColor.FromRgb(255, 243, 119);
    public RgbaColor SedimentaryBasinColor { get; init; } = RenderingColor.FromRgb(77, 125, 151);
    public RgbaColor MicroplateColor { get; init; } = RenderingColor.FromRgb(255, 255, 255);
    public RgbaColor BackArcBasinColor { get; init; } = RenderingColor.FromRgb(83, 152, 213);
    public RgbaColor IslandColor { get; init; } = RgbaColor.White;
    public RgbaColor UnknownFeatureColor { get; init; } = RgbaColor.LightGray;
}

public sealed class MaritimeZoneRenderOptions
{
    public float Scale { get; init; } = 1;
    public float OceanBorderWidth { get; init; } = 1.5f;
    public float ZoneBorderWidth { get; init; } = 1.25f;
    public bool DrawOceanBorders { get; init; } = true;
    public bool DrawZoneBorders { get; init; } = true;
    public RgbaColor LandColor { get; init; } = RenderingColor.FromRgb(234, 229, 214);
    public RgbaColor InlandWaterColor { get; init; } = RenderingColor.FromRgb(105, 134, 152);
    public RgbaColor OceanColor { get; init; } = RenderingColor.FromRgb(24, 64, 118);
    public RgbaColor SeaColor { get; init; } = RenderingColor.FromRgb(49, 138, 182);
    public RgbaColor GulfColor { get; init; } = RenderingColor.FromRgb(88, 190, 190);
    public RgbaColor StraitColor { get; init; } = RenderingColor.FromRgb(232, 154, 62);
    public RgbaColor OceanBorderColor { get; init; } = RenderingColor.FromRgba(175, 208, 240, 175);
    public RgbaColor ZoneBorderColor { get; init; } = RenderingColor.FromRgba(245, 250, 255, 220);
    public RgbaColor CoastlineColor { get; init; } = RenderingColor.FromRgb(92, 86, 74);
}

public readonly record struct RiverWidthScale(double Low, double High);

public enum ClimateRenderMode
{
    Biomes,
    DebugBiomes,
    Temperature,
    Moisture,
    BiomeMoisture,
    Precipitation,
    Seasonality,
    Habitability,
    Agriculture,
    Ice
}

public enum ElevationRenderMode
{
    FinalElevation,
    BaseElevation,
    TectonicContribution,
    Roughness,
    ErosionMask,
    TerrainZones,
    MountainInfluence,
    BasinInfluence
}

public enum TectonicFeatureRenderMode
{
    Summary,
    Diagnostic
}
