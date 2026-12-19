namespace MapRegionizer.Rendering;

/// <summary>
/// Options controlling base map rendering (landmasses, water bodies, and region borders).
/// </summary>
public sealed class MapRenderOptions
{
    /// <summary>Output pixel scale factor applied to map bounds (default: <c>1</c>).</summary>
    public float Scale { get; init; } = 1;
    /// <summary>Stroke width of region borders in output pixels before scaling (default: <c>2</c>).</summary>
    public float BorderWidth { get; init; } = 2;
    /// <summary>Fill color for land polygons.</summary>
    public RgbaColor LandColor { get; init; } = RgbaColor.White;
    /// <summary>Fill color for water background and water bodies.</summary>
    public RgbaColor WaterColor { get; init; } = RgbaColor.Blue;
    /// <summary>Stroke color for region boundaries.</summary>
    public RgbaColor RegionBorderColor { get; init; } = RgbaColor.Black;
}

/// <summary>
/// Base options for rendering tectonic plate domains and overlays that optionally display plate boundaries.
/// </summary>
public class TectonicPlateRenderOptions
{
    /// <summary>Output pixel scale factor applied to map bounds (default: <c>1</c>).</summary>
    public float Scale { get; init; } = 1;
    /// <summary>Stroke width of plate boundary lines in pixels (default: <c>1</c>).</summary>
    public float PlateBoundaryWidth { get; init; } = 1;
    /// <summary>Integer scale multiplier for bitmap plate-ID digit labels (default: <c>3</c>).</summary>
    public int PlateIdDigitScale { get; init; } = 3;
    /// <summary>Base fill color for land pixels.</summary>
    public RgbaColor LandColor { get; init; } = RgbaColor.White;
    /// <summary>Base fill color for water pixels.</summary>
    public RgbaColor WaterColor { get; init; } = RgbaColor.DeepSkyBlue;
    /// <summary>Stroke color for tectonic plate boundaries.</summary>
    public RgbaColor PlateBoundaryColor { get; init; } = RgbaColor.Red;
    /// <summary>Foreground color for numeric plate ID labels.</summary>
    public RgbaColor PlateIdColor { get; init; } = RgbaColor.Black;
    /// <summary>Semi-transparent background color behind plate ID labels.</summary>
    public RgbaColor PlateIdBackgroundColor { get; init; } = RenderingColor.FromRgba(255, 255, 255, 180);
    /// <summary>Whether to color plate boundaries by kinematic <c>BoundaryMode</c> (subduction, collision, MOR, rift, transform).</summary>
    public bool ColorBoundariesByMode { get; init; }
    /// <summary>Whether to draw plate velocity arrows at plate centroids.</summary>
    public bool DrawVelocityArrows { get; init; }
    /// <summary>Pixel length scale multiplier for centroid plate velocity arrows (default: <c>20</c>).</summary>
    public float VelocityArrowScale { get; init; } = 20f;
    /// <summary>Stroke color for subduction plate boundaries when <see cref="ColorBoundariesByMode"/> is enabled.</summary>
    public RgbaColor SubductionBoundaryColor { get; init; } = RenderingColor.FromRgb(220, 42, 42);
    /// <summary>Stroke color for continental collision and transpressional boundaries when <see cref="ColorBoundariesByMode"/> is enabled.</summary>
    public RgbaColor CollisionBoundaryColor { get; init; } = RenderingColor.FromRgb(166, 30, 118);
    /// <summary>Stroke color for oceanic mid-ocean spreading ridges when <see cref="ColorBoundariesByMode"/> is enabled.</summary>
    public RgbaColor MidOceanRidgeBoundaryColor { get; init; } = RenderingColor.FromRgb(16, 174, 112);
    /// <summary>Stroke color for continental rifts and transtensional boundaries when <see cref="ColorBoundariesByMode"/> is enabled.</summary>
    public RgbaColor ContinentalRiftBoundaryColor { get; init; } = RenderingColor.FromRgb(236, 74, 152);
    /// <summary>Stroke color for transform boundaries when <see cref="ColorBoundariesByMode"/> is enabled.</summary>
    public RgbaColor TransformBoundaryColor { get; init; } = RenderingColor.FromRgb(230, 166, 34);
    /// <summary>Stroke color for back-arc spreading boundaries when <see cref="ColorBoundariesByMode"/> is enabled.</summary>
    public RgbaColor BackArcBoundaryColor { get; init; } = RenderingColor.FromRgb(74, 142, 232);
    /// <summary>Stroke color for passive or unclassified boundaries when <see cref="ColorBoundariesByMode"/> is enabled.</summary>
    public RgbaColor PassiveBoundaryColor { get; init; } = RenderingColor.FromRgb(126, 138, 150);
    /// <summary>Foreground stroke color for centroid plate velocity arrows.</summary>
    public RgbaColor VelocityArrowColor { get; init; } = RenderingColor.FromRgb(20, 30, 48);
    /// <summary>Contrast halo stroke color behind centroid plate velocity arrows.</summary>
    public RgbaColor VelocityArrowHaloColor { get; init; } = RenderingColor.FromRgba(255, 255, 255, 215);
}

/// <summary>
/// Options for rendering tectonic crust classifications and optional coastal-zone tinting.
/// </summary>
public sealed class CrustRenderOptions : TectonicPlateRenderOptions
{
    /// <summary>
    /// Initializes a new instance of <see cref="CrustRenderOptions"/> with crust-tuned boundary defaults.
    /// </summary>
    public CrustRenderOptions()
    {
        PlateBoundaryColor = RenderingColor.FromRgb(190, 30, 42);
        PlateBoundaryWidth = 0.75f;
    }

    /// <summary>Whether to overlay tectonic plate boundaries on the crust map.</summary>
    public bool DrawPlateBoundaries { get; init; }
    /// <summary>Neighborhood radius in cells used for visual smoothing of crust boundaries (default: <c>1</c>).</summary>
    public int CrustSmoothingRadius { get; init; } = 1;
    /// <summary>Color for continental crust cells.</summary>
    public RgbaColor ContinentalColor { get; init; } = RenderingColor.FromRgb(213, 190, 142);
    /// <summary>Color for oceanic crust cells.</summary>
    public RgbaColor OceanicColor { get; init; } = RenderingColor.FromRgb(25, 93, 154);
    /// <summary>Color for continental shelf crust cells.</summary>
    public RgbaColor ShelfColor { get; init; } = RenderingColor.FromRgb(83, 171, 185);
    /// <summary>Color for volcanic/island arc crust cells.</summary>
    public RgbaColor ArcColor { get; init; } = RenderingColor.FromRgb(225, 113, 74);
    /// <summary>Color for continental/oceanic rift crust cells.</summary>
    public RgbaColor RiftColor { get; init; } = RenderingColor.FromRgb(202, 79, 132);
    /// <summary>Color for accreted terrane crust cells.</summary>
    public RgbaColor TerraneColor { get; init; } = RenderingColor.FromRgb(159, 139, 198);
    /// <summary>Fallback color for unclassified crust cells.</summary>
    public RgbaColor UnknownColor { get; init; } = RgbaColor.DarkGray;
    /// <summary>Tint color for shelf coastal zones.</summary>
    public RgbaColor ShelfTintColor { get; init; } = RenderingColor.FromRgb(162, 224, 218);
    /// <summary>Tint color for continental slope coastal zones.</summary>
    public RgbaColor SlopeTintColor { get; init; } = RenderingColor.FromRgb(49, 115, 158);
    /// <summary>Tint color for passive margin coastal zones.</summary>
    public RgbaColor PassiveMarginTintColor { get; init; } = RenderingColor.FromRgb(128, 190, 151);
    /// <summary>Tint color for active margin coastal zones.</summary>
    public RgbaColor ActiveMarginTintColor { get; init; } = RenderingColor.FromRgb(232, 82, 77);
    /// <summary>Tint color for shallow sea coastal zones.</summary>
    public RgbaColor ShallowSeaTintColor { get; init; } = RenderingColor.FromRgb(99, 213, 224);
    /// <summary>Blend factor in <c>[0, 1]</c> for coastal zone tint overlays (default: <c>0</c>, disabled).</summary>
    public double CoastalZoneTintStrength { get; init; } = 0;
}

/// <summary>
/// Options for rendering hypsometric elevation, bathymetry, terrain classes, and hillshading.
/// </summary>
public sealed class ElevationRenderOptions : TectonicPlateRenderOptions
{
    /// <summary>
    /// Initializes a new instance of <see cref="ElevationRenderOptions"/> with subtle plate boundary defaults.
    /// </summary>
    public ElevationRenderOptions()
    {
        PlateBoundaryColor = RenderingColor.FromRgba(40, 30, 25, 120);
        PlateBoundaryWidth = 0.65f;
    }

    /// <summary>Whether to apply directional hillshading over relief (default: <see langword="true"/>).</summary>
    public bool DrawHillshade { get; init; } = true;
    /// <summary>Whether to overlay tectonic plate boundaries on the elevation map.</summary>
    public bool DrawPlateBoundaries { get; init; }
    /// <summary>Elevation field or diagnostic view to render (default: <see cref="ElevationRenderMode.FinalElevation"/>).</summary>
    public ElevationRenderMode Mode { get; init; } = ElevationRenderMode.FinalElevation;
    /// <summary>Land hillshade modulation strength in <c>[0, 1]</c> (default: <c>0.46</c>).</summary>
    public double HillshadeStrength { get; init; } = 0.46;
    /// <summary>Submarine/ocean hillshade modulation strength in <c>[0, 1]</c> (default: <c>0.13</c>).</summary>
    public double OceanHillshadeStrength { get; init; } = 0.13;
    /// <summary>Vertical elevation scale in meters used when computing hillshade surface normals (default: <c>3200</c>).</summary>
    public double HillshadeElevationScale { get; init; } = 3200;
    /// <summary>Reference depth in meters for the deepest ocean color stop (default: <c>-9000</c>).</summary>
    public double DeepOceanDepthMeters { get; init; } = -9000;
    /// <summary>Reference elevation in meters where snow color begins to dominate (default: <c>4600</c>).</summary>
    public double SnowElevationMeters { get; init; } = 4600;
    /// <summary>Color for deep ocean bathymetry.</summary>
    public RgbaColor DeepWaterColor { get; init; } = RenderingColor.FromRgb(15, 48, 96);
    /// <summary>Color for continental shelf sea depth.</summary>
    public RgbaColor ShelfWaterColor { get; init; } = RenderingColor.FromRgb(38, 94, 138);
    /// <summary>Color for shallow coastal water.</summary>
    public RgbaColor ShallowWaterColor { get; init; } = RenderingColor.FromRgb(66, 128, 162);
    /// <summary>Depth tint color for standard inland lakes.</summary>
    public RgbaColor LakeDepthColor { get; init; } = RenderingColor.FromRgb(27, 86, 128);
    /// <summary>Depth tint color for tectonic-origin lakes.</summary>
    public RgbaColor TectonicLakeDepthColor { get; init; } = RenderingColor.FromRgb(19, 72, 120);
    /// <summary>Depth tint color for volcanic-origin lakes.</summary>
    public RgbaColor VolcanicLakeDepthColor { get; init; } = RenderingColor.FromRgb(29, 79, 114);
    /// <summary>Blend strength in <c>[0, 1]</c> for lake depth tinting (default: <c>0.26</c>).</summary>
    public double LakeDepthTintStrength { get; init; } = 0.26;
    /// <summary>Color for deep submarine channels.</summary>
    public RgbaColor DeepChannelColor { get; init; } = RenderingColor.FromRgb(22, 68, 114);
    /// <summary>Color for shallow submarine banks.</summary>
    public RgbaColor ShallowBankColor { get; init; } = RenderingColor.FromRgb(78, 138, 166);
    /// <summary>Color for abyssal ocean basins.</summary>
    public RgbaColor AbyssalBasinColor { get; init; } = RenderingColor.FromRgb(12, 40, 86);
    /// <summary>Color for submarine mid-ocean ridges.</summary>
    public RgbaColor SubmarineRidgeColor { get; init; } = RenderingColor.FromRgb(48, 108, 148);
    /// <summary>Color for oceanic trenches.</summary>
    public RgbaColor TrenchColor { get; init; } = RenderingColor.FromRgb(8, 26, 64);
    /// <summary>Color for submarine straits.</summary>
    public RgbaColor StraitDepthColor { get; init; } = RenderingColor.FromRgb(30, 88, 132);
    /// <summary>Color for inland sea bathymetry.</summary>
    public RgbaColor InlandSeaDepthColor { get; init; } = RenderingColor.FromRgb(50, 112, 148);
    /// <summary>Color for coastal beach terrain.</summary>
    public RgbaColor BeachColor { get; init; } = RenderingColor.FromRgb(186, 206, 138);
    /// <summary>Base color for lowland elevation.</summary>
    public RgbaColor LowlandColor { get; init; } = RenderingColor.FromRgb(108, 162, 92);
    /// <summary>Color for coastal plains.</summary>
    public RgbaColor CoastalPlainColor { get; init; } = RenderingColor.FromRgb(138, 188, 114);
    /// <summary>Color for alluvial plains.</summary>
    public RgbaColor AlluvialPlainColor { get; init; } = RenderingColor.FromRgb(118, 170, 94);
    /// <summary>Color for interior lowlands.</summary>
    public RgbaColor InteriorLowlandColor { get; init; } = RenderingColor.FromRgb(98, 148, 86);
    /// <summary>Color for sedimentary basins.</summary>
    public RgbaColor SedimentaryBasinColor { get; init; } = RenderingColor.FromRgb(148, 174, 112);
    /// <summary>Color for arid/dry basins.</summary>
    public RgbaColor DryBasinColor { get; init; } = RenderingColor.FromRgb(182, 162, 108);
    /// <summary>Color for delta candidate lowlands.</summary>
    public RgbaColor DeltaCandidateColor { get; init; } = RenderingColor.FromRgb(116, 196, 136);
    /// <summary>Color for desert plateau candidates.</summary>
    public RgbaColor DesertPlateauCandidateColor { get; init; } = RenderingColor.FromRgb(178, 152, 96);
    /// <summary>Color for highland terrain.</summary>
    public RgbaColor HighlandColor { get; init; } = RenderingColor.FromRgb(148, 162, 94);
    /// <summary>Color for upland transition terrain.</summary>
    public RgbaColor UplandColor { get; init; } = RenderingColor.FromRgb(180, 148, 88);
    /// <summary>Color for mountain peaks and ridges.</summary>
    public RgbaColor MountainColor { get; init; } = RenderingColor.FromRgb(128, 106, 92);
    /// <summary>Color for high-altitude snow cover.</summary>
    public RgbaColor SnowColor { get; init; } = RenderingColor.FromRgb(240, 243, 240);
}

/// <summary>
/// Options for rendering river networks, deltas, and optional hydrology debug markers.
/// </summary>
public sealed class RiverRenderOptions
{
    /// <summary>Output pixel scale factor applied to map bounds (default: <c>1</c>).</summary>
    public float Scale { get; init; } = 1;
    /// <summary>Whether to draw diagnostic markers at river outlets and junctions.</summary>
    public bool DrawDebugMarkers { get; init; }
    /// <summary>Global opacity multiplier in <c>[0, 1]</c> for rendered river strokes (default: <c>1.0</c>).</summary>
    public double Opacity { get; init; } = 1.0;
    /// <summary>Minimum rendered river stroke width in pixels (default: <c>0.35</c>).</summary>
    public double MinRiverWidth { get; init; } = 0.35;
    /// <summary>Maximum rendered river stroke width in pixels (default: <c>3.2</c>).</summary>
    public double MaxRiverWidth { get; init; } = 3.2;
    /// <summary>Lower discharge percentile in <c>[0, 1]</c> mapped to <see cref="MinRiverWidth"/> (default: <c>0.10</c>).</summary>
    public double WidthLowPercentile { get; init; } = 0.10;
    /// <summary>Upper discharge percentile in <c>[0, 1]</c> mapped to <see cref="MaxRiverWidth"/> (default: <c>0.98</c>).</summary>
    public double WidthHighPercentile { get; init; } = 0.98;
    /// <summary>Gamma exponent shaping the discharge-to-width curve (default: <c>1.7</c>).</summary>
    public double WidthGamma { get; init; } = 1.7;
    /// <summary>Radius in pixels of debug outlet markers (default: <c>1.6</c>).</summary>
    public double OutletMarkerRadius { get; init; } = 1.6;
    /// <summary>Stroke color for lowland/plain rivers.</summary>
    public RgbaColor PlainRiverColor { get; init; } = RenderingColor.FromRgba(35, 113, 188, 180);
    /// <summary>Stroke color for mountain rivers.</summary>
    public RgbaColor MountainRiverColor { get; init; } = RenderingColor.FromRgba(90, 183, 220, 180);
    /// <summary>Stroke color for rift-valley rivers.</summary>
    public RgbaColor RiftRiverColor { get; init; } = RenderingColor.FromRgba(43, 104, 174, 180);
    /// <summary>Stroke color for river channels entering deltas.</summary>
    public RgbaColor DeltaRiverColor { get; init; } = RenderingColor.FromRgba(42, 151, 177, 180);
    /// <summary>Stroke color for endorheic rivers draining into closed basins.</summary>
    public RgbaColor EndorheicRiverColor { get; init; } = RenderingColor.FromRgba(58, 137, 163, 180);
    /// <summary>Color for standard coastal deltas.</summary>
    public RgbaColor DeltaColor { get; init; } = RenderingColor.FromRgba(61, 180, 166, 180);
    /// <summary>Color for marsh deltas.</summary>
    public RgbaColor MarshDeltaColor { get; init; } = RenderingColor.FromRgba(72, 170, 126, 180);
    /// <summary>Color for inland deltas.</summary>
    public RgbaColor InlandDeltaColor { get; init; } = RenderingColor.FromRgba(85, 150, 142, 180);
    /// <summary>Color for river outlet debug markers.</summary>
    public RgbaColor OutletColor { get; init; } = RenderingColor.FromRgba(230, 247, 255, 160);
}

/// <summary>
/// Options for rendering climate biomes, relief blending, river overlays, and climate diagnostic fields.
/// </summary>
public sealed class ClimateRenderOptions
{
    /// <summary>Output pixel scale factor applied to map bounds (default: <c>1</c>).</summary>
    public float Scale { get; init; } = 1;
    /// <summary>Climate visualization mode (default: <see cref="ClimateRenderMode.Biomes"/>).</summary>
    public ClimateRenderMode Mode { get; init; } = ClimateRenderMode.Biomes;
    /// <summary>Whether to apply hillshading to the climate layer (default: <see langword="true"/>).</summary>
    public bool DrawHillshade { get; init; } = true;
    /// <summary>Whether to overlay rivers on presentation biome maps (default: <see langword="true"/>).</summary>
    public bool DrawRivers { get; init; } = true;
    /// <summary>Whether to draw green valley accents along rivers (default: <see langword="true"/>).</summary>
    public bool DrawRiverValleyAccents { get; init; } = true;
    /// <summary>Relief shading blend strength for general land in <c>[0, 1]</c> (default: <c>0.24</c>).</summary>
    public double LandReliefBlend { get; init; } = 0.24;
    /// <summary>Relief shading blend strength for highlands in <c>[0, 1]</c> (default: <c>0.34</c>).</summary>
    public double HighlandReliefBlend { get; init; } = 0.34;
    /// <summary>Relief shading blend strength for mountains in <c>[0, 1]</c> (default: <c>0.52</c>).</summary>
    public double MountainReliefBlend { get; init; } = 0.52;
    /// <summary>Relief shading blend strength for plateaus in <c>[0, 1]</c> (default: <c>0.42</c>).</summary>
    public double PlateauReliefBlend { get; init; } = 0.42;
    /// <summary>Relief shading blend strength for basins in <c>[0, 1]</c> (default: <c>0.32</c>).</summary>
    public double BasinReliefBlend { get; init; } = 0.32;
    /// <summary>Strength of mountain rock tinting in <c>[0, 1]</c> (default: <c>0.42</c>).</summary>
    public double MountainTintStrength { get; init; } = 0.42;
    /// <summary>Strength of polar/alpine ice overlay in <c>[0, 1]</c> (default: <c>0.84</c>).</summary>
    public double IceOverlayStrength { get; init; } = 0.84;
    /// <summary>Minimum normalized snow overlay value required before tinting (default: <c>0.08</c>).</summary>
    public double SnowOverlayThreshold { get; init; } = 0.08;
    /// <summary>Blend strength of river-valley vegetation overlay in <c>[0, 1]</c> (default: <c>0.22</c>).</summary>
    public double RiverValleyOverlayStrength { get; init; } = 0.22;
    /// <summary>Minimum normalized river-valley influence required before applying the overlay (default: <c>0.48</c>).</summary>
    public double RiverValleyOverlayThreshold { get; init; } = 0.48;
    /// <summary>Gamma exponent shaping the river-valley overlay falloff (default: <c>1.85</c>).</summary>
    public double RiverValleyOverlayGamma { get; init; } = 1.85;
    /// <summary>Blend strength of wetland overlay in <c>[0, 1]</c> (default: <c>0.42</c>).</summary>
    public double WetlandOverlayStrength { get; init; } = 0.42;
    /// <summary>Hillshade strength applied to presentation biome shading (default: <c>0.48</c>).</summary>
    public double BiomeHillshadeStrength { get; init; } = 0.48;
    /// <summary>Blending factor across adjacent biome boundaries (default: <c>0.16</c>).</summary>
    public double BiomeBoundaryBlend { get; init; } = 0.16;
    /// <summary>Saturation multiplier for interior biome cores (default: <c>1.16</c>).</summary>
    public double BiomeCenterSaturationBoost { get; init; } = 1.16;
    /// <summary>Value/brightness offset for interior biome cores (default: <c>0.015</c>).</summary>
    public double BiomeCenterValueBoost { get; init; } = 0.015;
    /// <summary>Subtle micro-texture modulation strength in <c>[0, 1]</c> (default: <c>0.12</c>).</summary>
    public double TextureStrength { get; init; } = 0.12;
    /// <summary>Warmth tint strength applied to arid desert biomes (default: <c>0.20</c>).</summary>
    public double DesertWarmthStrength { get; init; } = 0.20;
    /// <summary>Dune highlight strength in sandy deserts (default: <c>0.18</c>).</summary>
    public double DesertDuneStrength { get; init; } = 0.18;
    /// <summary>Rock outcrop contrast strength in rocky deserts (default: <c>0.22</c>).</summary>
    public double DesertRockStrength { get; init; } = 0.22;
    /// <summary>Minimum presentation river width in pixels (default: <c>0.38</c>).</summary>
    public double MinRiverWidth { get; init; } = 0.38;
    /// <summary>Maximum presentation river width in pixels (default: <c>2.25</c>).</summary>
    public double MaxRiverWidth { get; init; } = 2.25;
    /// <summary>Minimum width in pixels of river-valley accent halos (default: <c>0.45</c>).</summary>
    public double RiverValleyAccentMinWidth { get; init; } = 0.45;
    /// <summary>Maximum width in pixels of river-valley accent halos (default: <c>1.65</c>).</summary>
    public double RiverValleyAccentMaxWidth { get; init; } = 1.65;
    /// <summary>Gamma exponent for river-valley accent width scaling (default: <c>1.35</c>).</summary>
    public double RiverValleyAccentGamma { get; init; } = 1.35;
    /// <summary>Lower discharge percentile mapped to <see cref="MinRiverWidth"/> (default: <c>0.06</c>).</summary>
    public double RiverWidthLowPercentile { get; init; } = 0.06;
    /// <summary>Upper discharge percentile mapped to <see cref="MaxRiverWidth"/> (default: <c>0.98</c>).</summary>
    public double RiverWidthHighPercentile { get; init; } = 0.98;
    /// <summary>Gamma exponent shaping presentation river width scaling (default: <c>1.55</c>).</summary>
    public double RiverWidthGamma { get; init; } = 1.55;
    /// <summary>Opacity in <c>[0, 1]</c> of rivers drawn on presentation biome maps (default: <c>0.82</c>).</summary>
    public double PresentationRiverOpacity { get; init; } = 0.82;
    /// <summary>Elevation rendering options used for underlying relief and bathymetry shading.</summary>
    public ElevationRenderOptions Elevation { get; init; } = new()
    {
        DrawHillshade = true,
        HillshadeStrength = 0.50,
        OceanHillshadeStrength = 0.06
    };
    /// <summary>Base color for ocean cells.</summary>
    public RgbaColor OceanColor { get; init; } = RenderingColor.FromRgb(42, 113, 162);
    /// <summary>Color for tropical rainforest biomes.</summary>
    public RgbaColor TropicalRainforestColor { get; init; } = RenderingColor.FromRgb(20, 117, 63);
    /// <summary>Color for monsoon forest biomes.</summary>
    public RgbaColor MonsoonForestColor { get; init; } = RenderingColor.FromRgb(58, 151, 77);
    /// <summary>Color for dry tropical forest biomes.</summary>
    public RgbaColor DryTropicalForestColor { get; init; } = RenderingColor.FromRgb(113, 166, 68);
    /// <summary>Color for tropical seasonal forest biomes.</summary>
    public RgbaColor TropicalSeasonalForestColor { get; init; } = RenderingColor.FromRgb(96, 163, 82);
    /// <summary>Color for savanna biomes.</summary>
    public RgbaColor SavannaColor { get; init; } = RenderingColor.FromRgb(190, 186, 54);
    /// <summary>Color for open woodland biomes.</summary>
    public RgbaColor OpenWoodlandColor { get; init; } = RenderingColor.FromRgb(132, 168, 67);
    /// <summary>Color for hot desert biomes.</summary>
    public RgbaColor HotDesertColor { get; init; } = RenderingColor.FromRgb(229, 161, 70);
    /// <summary>Color for semi-desert biomes.</summary>
    public RgbaColor SemiDesertColor { get; init; } = RenderingColor.FromRgb(224, 196, 119);
    /// <summary>Color for rocky desert biomes.</summary>
    public RgbaColor RockyDesertColor { get; init; } = RenderingColor.FromRgb(150, 126, 105);
    /// <summary>Color for salt flat biomes.</summary>
    public RgbaColor SaltFlatColor { get; init; } = RenderingColor.FromRgb(218, 214, 188);
    /// <summary>Color for cold desert biomes.</summary>
    public RgbaColor ColdDesertColor { get; init; } = RenderingColor.FromRgb(155, 158, 145);
    /// <summary>Color for steppe biomes.</summary>
    public RgbaColor SteppeColor { get; init; } = RenderingColor.FromRgb(197, 170, 66);
    /// <summary>Color for xeric shrubland biomes.</summary>
    public RgbaColor XericShrublandColor { get; init; } = RenderingColor.FromRgb(163, 146, 105);
    /// <summary>Color for Mediterranean shrubland biomes.</summary>
    public RgbaColor MediterraneanShrublandColor { get; init; } = RenderingColor.FromRgb(101, 132, 61);
    /// <summary>Color for temperate grassland biomes.</summary>
    public RgbaColor TemperateGrasslandColor { get; init; } = RenderingColor.FromRgb(139, 198, 84);
    /// <summary>Color for temperate forest biomes.</summary>
    public RgbaColor TemperateForestColor { get; init; } = RenderingColor.FromRgb(70, 143, 83);
    /// <summary>Color for temperate rainforest biomes.</summary>
    public RgbaColor TemperateRainforestColor { get; init; } = RenderingColor.FromRgb(40, 128, 106);
    /// <summary>Color for boreal forest (taiga) biomes.</summary>
    public RgbaColor BorealForestColor { get; init; } = RenderingColor.FromRgb(61, 111, 86);
    /// <summary>Color for tundra biomes.</summary>
    public RgbaColor TundraColor { get; init; } = RenderingColor.FromRgb(151, 161, 133);
    /// <summary>Color for polar desert biomes.</summary>
    public RgbaColor PolarDesertColor { get; init; } = RenderingColor.FromRgb(197, 201, 190);
    /// <summary>Color for ice sheets and glacial cover.</summary>
    public RgbaColor IceColor { get; init; } = RenderingColor.FromRgb(235, 242, 243);
    /// <summary>Color for alpine tundra biomes.</summary>
    public RgbaColor AlpineTundraColor { get; init; } = RenderingColor.FromRgb(144, 137, 126);
    /// <summary>Color for wetland biomes.</summary>
    public RgbaColor WetlandColor { get; init; } = RenderingColor.FromRgb(72, 143, 128);
    /// <summary>Color for floodplain biomes.</summary>
    public RgbaColor FloodplainColor { get; init; } = RenderingColor.FromRgb(94, 163, 112);
    /// <summary>Color for marsh biomes.</summary>
    public RgbaColor MarshColor { get; init; } = RenderingColor.FromRgb(54, 137, 121);
    /// <summary>Color for coastal mangrove biomes.</summary>
    public RgbaColor MangroveColor { get; init; } = RenderingColor.FromRgb(25, 111, 87);
    /// <summary>Color for montane forest biomes.</summary>
    public RgbaColor MontaneForestColor { get; init; } = RenderingColor.FromRgb(67, 126, 84);
    /// <summary>Color for cloud forest biomes.</summary>
    public RgbaColor CloudForestColor { get; init; } = RenderingColor.FromRgb(42, 130, 104);
    /// <summary>Color for snowy mountain biomes.</summary>
    public RgbaColor SnowyMountainColor { get; init; } = RenderingColor.FromRgb(202, 210, 205);
    /// <summary>Color for volcanic badlands biomes.</summary>
    public RgbaColor VolcanicBadlandsColor { get; init; } = RenderingColor.FromRgb(121, 102, 91);
    /// <summary>Tint color for general mountains.</summary>
    public RgbaColor MountainColor { get; init; } = RenderingColor.FromRgb(128, 124, 112);
    /// <summary>Tint color for arid mountains.</summary>
    public RgbaColor DryMountainColor { get; init; } = RenderingColor.FromRgb(158, 139, 106);
    /// <summary>Tint color for cold mountains.</summary>
    public RgbaColor ColdMountainColor { get; init; } = RenderingColor.FromRgb(142, 145, 139);
    /// <summary>Overlay color for river-valley vegetation influence.</summary>
    public RgbaColor RiverValleyOverlayColor { get; init; } = RenderingColor.FromRgb(62, 184, 104);
    /// <summary>Overlay color for wetland influence.</summary>
    public RgbaColor WetlandOverlayColor { get; init; } = RenderingColor.FromRgb(43, 139, 132);
    /// <summary>Accent color for minor river valleys.</summary>
    public RgbaColor RiverValleyAccentColor { get; init; } = RenderingColor.FromRgb(75, 214, 119);
    /// <summary>Accent color for major river valleys.</summary>
    public RgbaColor RiverValleyMajorAccentColor { get; init; } = RenderingColor.FromRgb(67, 188, 169);
    /// <summary>Stroke color for standard presentation rivers.</summary>
    public RgbaColor PresentationRiverColor { get; init; } = RenderingColor.FromRgb(36, 119, 205);
    /// <summary>Stroke color for mountain presentation rivers.</summary>
    public RgbaColor PresentationMountainRiverColor { get; init; } = RenderingColor.FromRgb(82, 184, 226);
    /// <summary>Stroke color for delta presentation rivers.</summary>
    public RgbaColor PresentationDeltaRiverColor { get; init; } = RenderingColor.FromRgb(31, 158, 179);
    /// <summary>Warm highlight color for sunlit desert tones.</summary>
    public RgbaColor DesertSunColor { get; init; } = RenderingColor.FromRgb(246, 188, 76);
    /// <summary>Highlight color for desert dune texture.</summary>
    public RgbaColor DesertDuneColor { get; init; } = RenderingColor.FromRgb(255, 222, 130);
    /// <summary>Shadow color for rocky desert outcrops.</summary>
    public RgbaColor DesertRockColor { get; init; } = RenderingColor.FromRgb(111, 95, 88);
    /// <summary>Light tone used for biome micro-texture modulation.</summary>
    public RgbaColor TextureLightColor { get; init; } = RenderingColor.FromRgb(255, 246, 198);
    /// <summary>Dark tone used for biome micro-texture modulation.</summary>
    public RgbaColor TextureDarkColor { get; init; } = RenderingColor.FromRgb(34, 50, 38);
    /// <summary>Light tone used for wetland micro-texture modulation.</summary>
    public RgbaColor WetlandTextureLightColor { get; init; } = RenderingColor.FromRgb(110, 192, 166);
    /// <summary>Dark tone used for wetland micro-texture modulation.</summary>
    public RgbaColor WetlandTextureDarkColor { get; init; } = RenderingColor.FromRgb(22, 76, 91);
    /// <summary>Fallback color for unknown biome values.</summary>
    public RgbaColor UnknownBiomeColor { get; init; } = RgbaColor.DarkGray;
    /// <summary>Color stop for extreme cold in <see cref="ClimateRenderMode.Temperature"/> mode.</summary>
    public RgbaColor ExtremeColdColor { get; init; } = RenderingColor.FromRgb(51, 85, 155);
    /// <summary>Color stop for cold temperatures.</summary>
    public RgbaColor ColdColor { get; init; } = RenderingColor.FromRgb(106, 169, 203);
    /// <summary>Color stop for cool temperatures.</summary>
    public RgbaColor CoolColor { get; init; } = RenderingColor.FromRgb(121, 177, 128);
    /// <summary>Color stop for warm temperatures.</summary>
    public RgbaColor WarmColor { get; init; } = RenderingColor.FromRgb(218, 180, 91);
    /// <summary>Color stop for hot temperatures.</summary>
    public RgbaColor HotColor { get; init; } = RenderingColor.FromRgb(191, 76, 58);
    /// <summary>Low-end color stop for dry cells in moisture/precipitation modes.</summary>
    public RgbaColor DryColor { get; init; } = RenderingColor.FromRgb(210, 184, 112);
    /// <summary>High-end color stop for wet cells in moisture modes.</summary>
    public RgbaColor WetColor { get; init; } = RenderingColor.FromRgb(42, 124, 112);
    /// <summary>High-end color stop for heavy rainfall in <see cref="ClimateRenderMode.Precipitation"/> mode.</summary>
    public RgbaColor RainColor { get; init; } = RenderingColor.FromRgb(47, 116, 187);
    /// <summary>Low-end color stop for <see cref="ClimateRenderMode.Seasonality"/> mode.</summary>
    public RgbaColor LowSeasonalityColor { get; init; } = RenderingColor.FromRgb(82, 158, 153);
    /// <summary>High-end color stop for <see cref="ClimateRenderMode.Seasonality"/> mode.</summary>
    public RgbaColor HighSeasonalityColor { get; init; } = RenderingColor.FromRgb(176, 91, 75);
    /// <summary>Low-end color stop for <see cref="ClimateRenderMode.Habitability"/> mode.</summary>
    public RgbaColor LowHabitabilityColor { get; init; } = RenderingColor.FromRgb(70, 75, 78);
    /// <summary>High-end color stop for <see cref="ClimateRenderMode.Habitability"/> mode.</summary>
    public RgbaColor HighHabitabilityColor { get; init; } = RenderingColor.FromRgb(107, 184, 111);
    /// <summary>Low-end color stop for <see cref="ClimateRenderMode.Agriculture"/> mode.</summary>
    public RgbaColor LowAgricultureColor { get; init; } = RenderingColor.FromRgb(92, 83, 70);
    /// <summary>High-end color stop for <see cref="ClimateRenderMode.Agriculture"/> mode.</summary>
    public RgbaColor HighAgricultureColor { get; init; } = RenderingColor.FromRgb(194, 187, 83);
    /// <summary>Background color for ice-free cells in <see cref="ClimateRenderMode.Ice"/> mode.</summary>
    public RgbaColor NoIceColor { get; init; } = RenderingColor.FromRgb(58, 111, 134);
    /// <summary>Muted ocean background color for ore-forming climate diagnostic modes.</summary>
    public RgbaColor DiagnosticOceanColor { get; init; } = RenderingColor.FromRgb(18, 40, 68);
    /// <summary>Muted land base color for ore-forming climate diagnostic modes.</summary>
    public RgbaColor DiagnosticLandBaseColor { get; init; } = RenderingColor.FromRgb(64, 68, 72);
    /// <summary>Mid-range color stop for <see cref="ClimateRenderMode.ChemicalWeathering"/> mode.</summary>
    public RgbaColor WeatheringMidColor { get; init; } = RenderingColor.FromRgb(214, 144, 52);
    /// <summary>High-end laterite/bauxite color stop for <see cref="ClimateRenderMode.ChemicalWeathering"/> mode.</summary>
    public RgbaColor WeatheringHighColor { get; init; } = RenderingColor.FromRgb(186, 46, 28);
    /// <summary>Mid-range gypsum/playa color stop for <see cref="ClimateRenderMode.EvaporitePotential"/> mode.</summary>
    public RgbaColor EvaporiteMidColor { get; init; } = RenderingColor.FromRgb(224, 184, 96);
    /// <summary>High-end salar/halite color stop for <see cref="ClimateRenderMode.EvaporitePotential"/> mode.</summary>
    public RgbaColor EvaporiteHighColor { get; init; } = RenderingColor.FromRgb(246, 248, 224);
    /// <summary>Mid-range shelf upwelling color stop for <see cref="ClimateRenderMode.CoastalUpwelling"/> mode.</summary>
    public RgbaColor UpwellingMidColor { get; init; } = RenderingColor.FromRgb(26, 158, 142);
    /// <summary>High-end phosphorite upwelling color stop for <see cref="ClimateRenderMode.CoastalUpwelling"/> mode.</summary>
    public RgbaColor UpwellingHighColor { get; init; } = RenderingColor.FromRgb(148, 244, 152);
}

/// <summary>
/// Options for rendering diagnostic alluvial sediment deposition and heavy-mineral placer transport (<c>hydrology-alluvial</c>).
/// </summary>
public sealed class HydrologyAlluvialRenderOptions
{
    /// <summary>Output pixel scale factor applied to map bounds (default: <c>1</c>).</summary>
    public float Scale { get; init; } = 1;
    /// <summary>Whether to apply subtle relief hillshading to the terrain base (default: <see langword="true"/>).</summary>
    public bool DrawHillshade { get; init; } = true;
    /// <summary>Whether to overlay semi-transparent river lines over alluvial corridors (default: <see langword="true"/>).</summary>
    public bool DrawRivers { get; init; } = true;
    /// <summary>Whether to draw subtle coastline outlines around landmasses (default: <see langword="true"/>).</summary>
    public bool DrawCoastlines { get; init; } = true;
    /// <summary>Opacity in <c>[0, 1]</c> of overlaid river lines (default: <c>0.55</c>).</summary>
    public double RiverOpacity { get; init; } = 0.55;
    /// <summary>Minimum normalized alluvial deposition index rendered over the relief base (default: <c>0.06</c>).</summary>
    public double MinVisibleAlluvialDeposition { get; init; } = 0.06;
    /// <summary>Minimum normalized heavy-mineral placer index rendered over the alluvial carpet (default: <c>0.06</c>).</summary>
    public double MinVisiblePlacerIntensity { get; init; } = 0.06;
    /// <summary>Muted ocean background color.</summary>
    public RgbaColor OceanColor { get; init; } = RenderingColor.FromRgb(16, 36, 62);
    /// <summary>Muted inland lake and inland-sea fill color.</summary>
    public RgbaColor InlandWaterColor { get; init; } = RenderingColor.FromRgb(28, 66, 98);
    /// <summary>Low-elevation muted terrain base color.</summary>
    public RgbaColor LandLowColor { get; init; } = RenderingColor.FromRgb(54, 58, 64);
    /// <summary>High-elevation muted terrain base color.</summary>
    public RgbaColor LandHighColor { get; init; } = RenderingColor.FromRgb(108, 102, 96);
    /// <summary>Subtle coastline outline color.</summary>
    public RgbaColor CoastlineColor { get; init; } = RenderingColor.FromRgba(18, 24, 34, 175);
    /// <summary>Warm sandy-ochre color for bulk alluvial clastic deposition.</summary>
    public RgbaColor AlluvialDepositionColor { get; init; } = RenderingColor.FromRgb(196, 148, 74);
    /// <summary>Gold color for precious/orogenic placers (Au, Pt/PGE, Cr).</summary>
    public RgbaColor PreciousOrogenicPlacerColor { get; init; } = RenderingColor.FromRgb(255, 206, 48);
    /// <summary>Magenta-violet color for granitic placers (Sn, W, monazite/REE).</summary>
    public RgbaColor GraniticPlacerColor { get; init; } = RenderingColor.FromRgb(228, 86, 214);
    /// <summary>Aqua-cyan color for durable heavy-mineral placers (diamonds, Ti-Zr).</summary>
    public RgbaColor DurableHeavyMineralPlacerColor { get; init; } = RenderingColor.FromRgb(56, 224, 236);
    /// <summary>River overlay stroke color.</summary>
    public RgbaColor RiverColor { get; init; } = RenderingColor.FromRgba(92, 168, 230, 175);
}

/// <summary>
/// Options for rendering tectonic features (ridges, trenches, arcs, rifts, orogens, hotspots) and underlying scalar fields.
/// </summary>
public sealed class TectonicFeatureRenderOptions : TectonicPlateRenderOptions
{
    /// <summary>
    /// Initializes a new instance of <see cref="TectonicFeatureRenderOptions"/> with feature-layer boundary defaults.
    /// </summary>
    public TectonicFeatureRenderOptions()
    {
        PlateBoundaryColor = RenderingColor.FromRgba(255, 80, 70, 150);
        PlateBoundaryWidth = 0.75f;
    }

    /// <summary>Feature visualization mode (default: <see cref="TectonicFeatureRenderMode.Summary"/>).</summary>
    public TectonicFeatureRenderMode Mode { get; init; } = TectonicFeatureRenderMode.Summary;
    /// <summary>Whether to overlay plate boundary lines.</summary>
    public bool DrawPlateBoundaries { get; init; }
    /// <summary>Maximum grid step distance used to connect adjacent feature points into polylines (default: <c>6</c>).</summary>
    public int MaxConnectedFeatureStep { get; init; } = 6;
    /// <summary>Maximum number of point markers drawn for boundary-derived features in diagnostic mode (default: <c>1600</c>).</summary>
    public int MaxBoundaryDerivedPointMarkers { get; init; } = 1600;
    /// <summary>Maximum number of summary markers drawn for boundary-derived features (default: <c>90</c>).</summary>
    public int MaxBoundaryDerivedSummaryMarkers { get; init; } = 90;
    /// <summary>Maximum number of summary markers drawn for historical features (default: <c>260</c>).</summary>
    public int MaxHistoricalSummaryMarkers { get; init; } = 260;
    /// <summary>Maximum number of summary markers drawn per hotspot (default: <c>1</c>).</summary>
    public int MaxHotspotSummaryMarkers { get; init; } = 1;
    /// <summary>Minimum number of points required to render a boundary-derived feature as a line (default: <c>24</c>).</summary>
    public int MinBoundaryDerivedLinePoints { get; init; } = 24;
    /// <summary>Minimum number of points required to render a historical feature as a line (default: <c>8</c>).</summary>
    public int MinHistoricalLinePoints { get; init; } = 8;
    /// <summary>Minimum number of points required to render an orogen feature as a line (default: <c>28</c>).</summary>
    public int MinOrogenLinePoints { get; init; } = 28;
    /// <summary>Minimum fraction of connected steps required to treat a point cloud as a continuous line (default: <c>0.75</c>).</summary>
    public double MinConnectedStepRatio { get; init; } = 0.75;
    /// <summary>Whether to render background tectonic scalar fields (default: <see langword="true"/>).</summary>
    public bool DrawFeatureFields { get; init; } = true;
    /// <summary>Global lower visibility threshold for scalar field overlays (default: <c>0.08</c>).</summary>
    public double MinimumVisibleFieldStrength { get; init; } = 0.08;
    /// <summary>Visibility threshold for the uplift scalar field (default: <c>0.42</c>).</summary>
    public double UpliftFieldThreshold { get; init; } = 0.42;
    /// <summary>Visibility threshold for the subsidence scalar field (default: <c>0.32</c>).</summary>
    public double SubsidenceFieldThreshold { get; init; } = 0.32;
    /// <summary>Visibility threshold for the volcanism scalar field (default: <c>0.28</c>).</summary>
    public double VolcanismFieldThreshold { get; init; } = 0.28;
    /// <summary>Visibility threshold for the heat-flow scalar field (default: <c>0.34</c>).</summary>
    public double HeatFlowFieldThreshold { get; init; } = 0.34;
    /// <summary>Visibility threshold for the seismicity scalar field (default: <c>0.68</c>).</summary>
    public double SeismicityFieldThreshold { get; init; } = 0.68;
    /// <summary>Saturation multiplier for scalar field tinting (default: <c>1.0</c>).</summary>
    public double FieldSaturation { get; init; } = 1.0;
    /// <summary>Gamma exponent applied to normalized scalar field intensities (default: <c>1.35</c>).</summary>
    public double FieldGamma { get; init; } = 1.35;
    /// <summary>Blend intensity for general tectonic scalar fields (default: <c>0.34</c>).</summary>
    public double FieldIntensity { get; init; } = 0.34;
    /// <summary>Blend intensity for the seismicity scalar field (default: <c>0.12</c>).</summary>
    public double SeismicityFieldIntensity { get; init; } = 0.12;
    /// <summary>Stroke width in pixels for standard linear features (default: <c>1.25</c>).</summary>
    public float FeatureWidth { get; init; } = 1.25f;
    /// <summary>Stroke width in pixels for major linear features such as trenches and ridges (default: <c>1.75</c>).</summary>
    public float MajorFeatureWidth { get; init; } = 1.75f;
    /// <summary>Stroke width in pixels for orogen feature lines (default: <c>1.1</c>).</summary>
    public float OrogenFeatureWidth { get; init; } = 1.1f;
    /// <summary>Marker diameter in pixels for point features such as hotspots (default: <c>3</c>).</summary>
    public float PointFeatureWidth { get; init; } = 3;
    /// <summary>Whether to display the uplift scalar field in <see cref="TectonicFeatureRenderMode.Summary"/> mode.</summary>
    public bool DrawUpliftFieldInSummary { get; init; } = false;
    /// <summary>Whether to display the seismicity scalar field in <see cref="TectonicFeatureRenderMode.Summary"/> mode.</summary>
    public bool DrawSeismicityFieldInSummary { get; init; } = false;
    /// <summary>Dark canvas background color behind tectonic features.</summary>
    public RgbaColor BackgroundColor { get; init; } = RenderingColor.FromRgb(23, 36, 47);
    /// <summary>Color for the uplift scalar field.</summary>
    public RgbaColor UpliftColor { get; init; } = RenderingColor.FromRgb(226, 164, 72);
    /// <summary>Color for the subsidence scalar field.</summary>
    public RgbaColor SubsidenceColor { get; init; } = RenderingColor.FromRgb(53, 113, 181);
    /// <summary>Color for the volcanism scalar field.</summary>
    public RgbaColor VolcanismColor { get; init; } = RenderingColor.FromRgb(235, 69, 67);
    /// <summary>Color for the seismicity scalar field.</summary>
    public RgbaColor SeismicityColor { get; init; } = RenderingColor.FromRgb(204, 176, 91);
    /// <summary>Color for the heat-flow scalar field.</summary>
    public RgbaColor HeatFlowColor { get; init; } = RenderingColor.FromRgb(213, 102, 183);
    /// <summary>Color for mid-ocean ridge features.</summary>
    public RgbaColor RidgeColor { get; init; } = RenderingColor.FromRgb(88, 214, 226);
    /// <summary>Color for oceanic trench features.</summary>
    public RgbaColor TrenchColor { get; init; } = RenderingColor.FromRgb(35, 24, 30);
    /// <summary>Color for volcanic/island arc features.</summary>
    public RgbaColor ArcColor { get; init; } = RenderingColor.FromRgb(255, 140, 74);
    /// <summary>Color for rift features.</summary>
    public RgbaColor RiftColor { get; init; } = RenderingColor.FromRgb(241, 77, 143);
    /// <summary>Color for suture zone features.</summary>
    public RgbaColor SutureColor { get; init; } = RenderingColor.FromRgb(126, 113, 88);
    /// <summary>Color for orogen belt features.</summary>
    public RgbaColor OrogenColor { get; init; } = RenderingColor.FromRgb(219, 158, 74);
    /// <summary>Color for craton features.</summary>
    public RgbaColor CratonColor { get; init; } = RenderingColor.FromRgb(132, 176, 118);
    /// <summary>Color for passive margin features.</summary>
    public RgbaColor PassiveMarginColor { get; init; } = RenderingColor.FromRgb(142, 206, 171);
    /// <summary>Color for mantle hotspot markers.</summary>
    public RgbaColor HotspotColor { get; init; } = RenderingColor.FromRgb(255, 243, 119);
    /// <summary>Color for sedimentary basin features.</summary>
    public RgbaColor SedimentaryBasinColor { get; init; } = RenderingColor.FromRgb(77, 125, 151);
    /// <summary>Color for microplate features.</summary>
    public RgbaColor MicroplateColor { get; init; } = RenderingColor.FromRgb(255, 255, 255);
    /// <summary>Color for back-arc basin features.</summary>
    public RgbaColor BackArcBasinColor { get; init; } = RenderingColor.FromRgb(83, 152, 213);
    /// <summary>Color for large igneous province features.</summary>
    public RgbaColor LargeIgneousProvinceColor { get; init; } = RenderingColor.FromRgb(152, 62, 46);
    /// <summary>Color for volcanic/tectonic island markers.</summary>
    public RgbaColor IslandColor { get; init; } = RgbaColor.White;
    /// <summary>Fallback color for unrecognized tectonic feature kinds.</summary>
    public RgbaColor UnknownFeatureColor { get; init; } = RgbaColor.LightGray;
}

/// <summary>
/// Options for rendering the authoritative tectonic/geological province map (<c>tectonic-provinces</c>).
/// </summary>
public sealed class TectonicProvincesRenderOptions : TectonicPlateRenderOptions
{
    /// <summary>
    /// Initializes a new instance of <see cref="TectonicProvincesRenderOptions"/> with geological map defaults.
    /// </summary>
    public TectonicProvincesRenderOptions()
    {
        PlateBoundaryColor = RenderingColor.FromRgba(44, 34, 38, 150);
        PlateBoundaryWidth = 0.75f;
    }

    /// <summary>Whether to draw subtle coastline outlines around landmasses (default: <see langword="true"/>).</summary>
    public bool DrawCoastlines { get; init; } = true;
    /// <summary>Whether to highlight thin ophiolite suture traces over fold belts (default: <see langword="true"/>).</summary>
    public bool DrawOphioliteSutures { get; init; } = true;
    /// <summary>Whether to overlay tectonic plate boundaries (default: <see langword="false"/>).</summary>
    public bool DrawPlateBoundaries { get; init; }
    /// <summary>Minimum ophiolite intensity in <c>[0, 1]</c> highlighted as a dark suture trace (default: <c>0.42</c>).</summary>
    public double OphioliteHighlightThreshold { get; init; } = 0.42;
    /// <summary>Stroke color for landmass coastlines.</summary>
    public RgbaColor CoastlineColor { get; init; } = RenderingColor.FromRgba(26, 30, 36, 175);
    /// <summary>Color for deep abyssal oceanic plains.</summary>
    public RgbaColor OceanicAbyssalColor { get; init; } = RenderingColor.FromRgb(24, 62, 108);
    /// <summary>Color for mid-ocean spreading ridges.</summary>
    public RgbaColor MidOceanRidgeColor { get; init; } = RenderingColor.FromRgb(64, 198, 214);
    /// <summary>Color for oceanic subduction trenches.</summary>
    public RgbaColor OceanicTrenchColor { get; init; } = RenderingColor.FromRgb(10, 26, 62);
    /// <summary>Color for oceanic island arcs.</summary>
    public RgbaColor OceanicArcColor { get; init; } = RenderingColor.FromRgb(238, 124, 68);
    /// <summary>Color for thickened oceanic plateaus.</summary>
    public RgbaColor OceanicPlateauColor { get; init; } = RenderingColor.FromRgb(74, 94, 138);
    /// <summary>Color for oceanic back-arc basins.</summary>
    public RgbaColor BackArcOceanicColor { get; init; } = RenderingColor.FromRgb(52, 128, 184);
    /// <summary>Color for submerged passive-margin shelves.</summary>
    public RgbaColor PassiveMarginShelfWaterColor { get; init; } = RenderingColor.FromRgb(116, 186, 202);
    /// <summary>Color for onshore passive-margin coastal plains.</summary>
    public RgbaColor PassiveMarginLandColor { get; init; } = RenderingColor.FromRgb(212, 214, 176);
    /// <summary>Color for active continental margin land strips.</summary>
    public RgbaColor ActiveMarginLandColor { get; init; } = RenderingColor.FromRgb(186, 126, 98);
    /// <summary>Color for nearshore active continental margin slopes/water.</summary>
    public RgbaColor ActiveMarginWaterColor { get; init; } = RenderingColor.FromRgb(58, 104, 136);
    /// <summary>Color for exposed ancient crystalline craton shields.</summary>
    public RgbaColor CratonShieldColor { get; init; } = RenderingColor.FromRgb(172, 74, 96);
    /// <summary>Color for sediment-covered craton platforms.</summary>
    public RgbaColor CratonPlatformColor { get; init; } = RenderingColor.FromRgb(228, 196, 186);
    /// <summary>Color for Archean greenstone belts inside cratons.</summary>
    public RgbaColor GreenstoneBeltColor { get; init; } = RenderingColor.FromRgb(34, 112, 68);
    /// <summary>Color for active Alpine collisional orogens.</summary>
    public RgbaColor ActiveCollisionalOrogenColor { get; init; } = RenderingColor.FromRgb(224, 64, 42);
    /// <summary>Color for active Alpine Andean/subduction-arc orogens.</summary>
    public RgbaColor ActiveSubductionOrogenColor { get; init; } = RenderingColor.FromRgb(242, 118, 44);
    /// <summary>Color for Mesozoic fold belts.</summary>
    public RgbaColor MesozoicFoldBeltColor { get; init; } = RenderingColor.FromRgb(234, 168, 56);
    /// <summary>Color for Hercynian / Variscan fold belts.</summary>
    public RgbaColor HercynianFoldBeltColor { get; init; } = RenderingColor.FromRgb(168, 114, 58);
    /// <summary>Color for Caledonian fold belts.</summary>
    public RgbaColor CaledonianFoldBeltColor { get; init; } = RenderingColor.FromRgb(146, 104, 172);
    /// <summary>Color for Baikalian / Pan-African fold belts.</summary>
    public RgbaColor BaikalianFoldBeltColor { get; init; } = RenderingColor.FromRgb(98, 124, 154);
    /// <summary>Color for Precambrian fold belts.</summary>
    public RgbaColor PrecambrianFoldBeltColor { get; init; } = RenderingColor.FromRgb(116, 92, 118);
    /// <summary>Color for ophiolite ocean-closure suture traces.</summary>
    public RgbaColor OphioliteSutureColor { get; init; } = RenderingColor.FromRgb(18, 56, 34);
    /// <summary>Color for active continental rifts.</summary>
    public RgbaColor ContinentalRiftColor { get; init; } = RenderingColor.FromRgb(204, 54, 146);
    /// <summary>Color for ancient buried failed rifts (aulacogens).</summary>
    public RgbaColor AulacogenColor { get; init; } = RenderingColor.FromRgb(152, 78, 138);
    /// <summary>Color for flexural foreland sedimentary basins.</summary>
    public RgbaColor ForelandBasinColor { get; init; } = RenderingColor.FromRgb(192, 212, 124);
    /// <summary>Color for intracratonic platform sag basins.</summary>
    public RgbaColor IntracratonicBasinColor { get; init; } = RenderingColor.FromRgb(226, 214, 150);
    /// <summary>Color for continental/marginal back-arc sedimentary basins.</summary>
    public RgbaColor BackArcBasinColor { get; init; } = RenderingColor.FromRgb(126, 186, 192);
    /// <summary>Color for intermontane sedimentary basins.</summary>
    public RgbaColor IntermontaneBasinColor { get; init; } = RenderingColor.FromRgb(234, 196, 132);
    /// <summary>Color for continental large igneous provinces (flood-basalt traps).</summary>
    public RgbaColor LargeIgneousProvinceColor { get; init; } = RenderingColor.FromRgb(104, 52, 42);
}

/// <summary>
/// Options for rendering the chronostratigraphic crust and last-orogeny age map (<c>tectonic-orogeny-age</c>).
/// </summary>
public sealed class TectonicOrogenyAgeRenderOptions : TectonicPlateRenderOptions
{
    /// <summary>
    /// Initializes a new instance of <see cref="TectonicOrogenyAgeRenderOptions"/> with age-map defaults.
    /// </summary>
    public TectonicOrogenyAgeRenderOptions()
    {
        PlateBoundaryColor = RenderingColor.FromRgba(34, 34, 38, 150);
        PlateBoundaryWidth = 0.75f;
    }

    /// <summary>Whether to draw subtle coastline outlines around landmasses (default: <see langword="true"/>).</summary>
    public bool DrawCoastlines { get; init; } = true;
    /// <summary>Whether to overlay tectonic plate boundaries (default: <see langword="false"/>).</summary>
    public bool DrawPlateBoundaries { get; init; }
    /// <summary>Darkening/desaturation blend toward ocean slate applied to submerged shelf basement (default: <c>0.26</c>).</summary>
    public double ShelfTintStrength { get; init; } = 0.26;
    /// <summary>Upper reference age in Ma for the oceanic crust color ramp (default: <c>220</c>).</summary>
    public double MaxOceanicAgeMa { get; init; } = 220.0;
    /// <summary>Upper reference age in Ma for the continental crust color ramp (default: <c>3600</c>).</summary>
    public double MaxContinentalAgeMa { get; init; } = 3600.0;
    /// <summary>Stroke color for landmass coastlines.</summary>
    public RgbaColor CoastlineColor { get; init; } = RenderingColor.FromRgba(26, 30, 36, 180);
    /// <summary>Tint blended into submerged continental shelves so coastlines stay distinct.</summary>
    public RgbaColor ShelfSlateTintColor { get; init; } = RenderingColor.FromRgb(34, 52, 76);
}

/// <summary>
/// Options for rendering genetic sedimentary basins, sediment column thickness, and thermal maturity windows (<c>tectonic-basins</c>).
/// </summary>
public sealed class TectonicBasinsRenderOptions : TectonicPlateRenderOptions
{
    /// <summary>
    /// Initializes a new instance of <see cref="TectonicBasinsRenderOptions"/> with basin-map defaults.
    /// </summary>
    public TectonicBasinsRenderOptions()
    {
        PlateBoundaryColor = RenderingColor.FromRgba(210, 215, 225, 110);
        PlateBoundaryWidth = 0.75f;
    }

    /// <summary>Whether to draw subtle coastline outlines around landmasses (default: <see langword="true"/>).</summary>
    public bool DrawCoastlines { get; init; } = true;
    /// <summary>Whether to overlay tectonic plate boundaries (default: <see langword="false"/>).</summary>
    public bool DrawPlateBoundaries { get; init; }
    /// <summary>Whether to draw thermal maturity contours for oil, gas, and overmature windows (default: <see langword="true"/>).</summary>
    public bool DrawThermalMaturityContours { get; init; } = true;
    /// <summary>Subtle interior tint strength for oil/gas/overmature thermal windows in <c>[0, 1]</c> (default: <c>0.08</c>).</summary>
    public double ThermalMaturityTintStrength { get; init; } = 0.08;
    /// <summary>Reference sediment column thickness in kilometers mapped to full basin color brightness (default: <c>10</c>).</summary>
    public double MaxThicknessReferenceKm { get; init; } = 10.0;
    /// <summary>Lower thermal maturity threshold of the oil window (default: <c>0.30</c>).</summary>
    public double OilWindowMinMaturity { get; init; } = 0.30;
    /// <summary>Lower thermal maturity threshold of the gas window (default: <c>0.65</c>).</summary>
    public double GasWindowMinMaturity { get; init; } = 0.65;
    /// <summary>Lower thermal maturity threshold of the overmature/anthracite zone (default: <c>0.88</c>).</summary>
    public double OvermatureMinMaturity { get; init; } = 0.88;
    /// <summary>Background color for non-basin oceanic water cells.</summary>
    public RgbaColor OceanBackgroundColor { get; init; } = RenderingColor.FromRgb(20, 34, 52);
    /// <summary>Background color for non-basin exposed crystalline shields.</summary>
    public RgbaColor ShieldBackgroundColor { get; init; } = RenderingColor.FromRgb(78, 62, 68);
    /// <summary>Background color for non-basin orogenic mountain belts.</summary>
    public RgbaColor OrogenBackgroundColor { get; init; } = RenderingColor.FromRgb(64, 58, 54);
    /// <summary>Background color for other non-basin land cells.</summary>
    public RgbaColor LandBackgroundColor { get; init; } = RenderingColor.FromRgb(52, 58, 62);
    /// <summary>Stroke color for landmass coastlines.</summary>
    public RgbaColor CoastlineColor { get; init; } = RenderingColor.FromRgba(200, 212, 224, 160);
    /// <summary>Hue color for passive continental margin sedimentary basins.</summary>
    public RgbaColor PassiveMarginBasinColor { get; init; } = RenderingColor.FromRgb(42, 180, 198);
    /// <summary>Hue color for flexural foreland sedimentary basins.</summary>
    public RgbaColor ForelandBasinColor { get; init; } = RenderingColor.FromRgb(144, 208, 68);
    /// <summary>Hue color for intracratonic platform sag basins.</summary>
    public RgbaColor IntracratonicSagBasinColor { get; init; } = RenderingColor.FromRgb(228, 194, 76);
    /// <summary>Hue color for active continental rift graben basins.</summary>
    public RgbaColor RiftGrabenBasinColor { get; init; } = RenderingColor.FromRgb(224, 72, 134);
    /// <summary>Hue color for ancient buried failed-rift (aulacogen) basins.</summary>
    public RgbaColor AulacogenBasinColor { get; init; } = RenderingColor.FromRgb(166, 88, 212);
    /// <summary>Hue color for back-arc sedimentary basins.</summary>
    public RgbaColor BackArcBasinColor { get; init; } = RenderingColor.FromRgb(74, 148, 234);
    /// <summary>Hue color for intermontane sedimentary basins.</summary>
    public RgbaColor IntermontaneBasinColor { get; init; } = RenderingColor.FromRgb(236, 148, 58);
    /// <summary>Contour highlight color for the oil thermal maturity window.</summary>
    public RgbaColor OilWindowContourColor { get; init; } = RenderingColor.FromRgb(255, 226, 78);
    /// <summary>Contour highlight color for the gas thermal maturity window.</summary>
    public RgbaColor GasWindowContourColor { get; init; } = RenderingColor.FromRgb(255, 82, 52);
    /// <summary>Contour highlight color for overmature/anthracite cores.</summary>
    public RgbaColor OvermatureContourColor { get; init; } = RenderingColor.FromRgb(250, 218, 255);
}

/// <summary>
/// Options for rendering lithospheric thickness, magmatic associations, mantle plume tracks, and LIPs (<c>tectonic-magmatism-lithosphere</c>).
/// </summary>
public sealed class TectonicMagmatismLithosphereRenderOptions : TectonicPlateRenderOptions
{
    /// <summary>
    /// Initializes a new instance of <see cref="TectonicMagmatismLithosphereRenderOptions"/> with lithosphere/magmatism defaults.
    /// </summary>
    public TectonicMagmatismLithosphereRenderOptions()
    {
        PlateBoundaryColor = RenderingColor.FromRgba(235, 240, 248, 110);
        PlateBoundaryWidth = 0.75f;
    }

    /// <summary>Whether to draw subtle coastline outlines around landmasses (default: <see langword="true"/>).</summary>
    public bool DrawCoastlines { get; init; } = true;
    /// <summary>Whether to overlay tectonic plate boundaries (default: <see langword="false"/>).</summary>
    public bool DrawPlateBoundaries { get; init; }
    /// <summary>Whether to highlight the thick cold cratonic keel contour (default: <see langword="true"/>).</summary>
    public bool DrawCratonKeelContour { get; init; } = true;
    /// <summary>Lithospheric thickness threshold in kilometers for highlighting cratonic keels (default: <c>160</c>).</summary>
    public double CratonKeelThresholdKm { get; init; } = 160.0;
    /// <summary>Whether to draw mantle plume tracks and active hotspot markers (default: <see langword="true"/>).</summary>
    public bool DrawPlumeTracks { get; init; } = true;
    /// <summary>Whether to draw compact markers for kimberlite fields, carbonatites, and LIP centers (default: <see langword="true"/>).</summary>
    public bool DrawLipMarkers { get; init; } = true;
    /// <summary>Minimum normalized magmatic intensity in <c>[0, 1]</c> blended over the lithosphere background (default: <c>0.06</c>).</summary>
    public double MinVisibleMagmatismIntensity { get; init; } = 0.06;
    /// <summary>Upper reference lithospheric thickness in kilometers for the background ramp (default: <c>245</c>).</summary>
    public double MaxLithosphereThicknessKm { get; init; } = 245.0;
    /// <summary>Stroke color for landmass coastlines.</summary>
    public RgbaColor CoastlineColor { get; init; } = RenderingColor.FromRgba(20, 24, 32, 180);
    /// <summary>Contour highlight color outlining cold cratonic keels (&gt;= <see cref="CratonKeelThresholdKm"/>).</summary>
    public RgbaColor CratonKeelContourColor { get; init; } = RenderingColor.FromRgb(220, 244, 255);
    /// <summary>Color for mid-ocean ridge basaltic (MORB) magmatism.</summary>
    public RgbaColor MidOceanRidgeMagmatismColor { get; init; } = RenderingColor.FromRgb(52, 212, 224);
    /// <summary>Color for oceanic hotspot (OIB) magmatism.</summary>
    public RgbaColor OceanHotspotMagmatismColor { get; init; } = RenderingColor.FromRgb(252, 218, 56);
    /// <summary>Color for subduction calc-alkaline arc magmatism.</summary>
    public RgbaColor CalcAlkalineArcMagmatismColor { get; init; } = RenderingColor.FromRgb(246, 98, 42);
    /// <summary>Color for collisional S-type felsic granitic magmatism.</summary>
    public RgbaColor FelsicCollisionMagmatismColor { get; init; } = RenderingColor.FromRgb(218, 72, 118);
    /// <summary>Color for continental rift tholeiitic/bimodal magmatism.</summary>
    public RgbaColor TholeiiticRiftMagmatismColor { get; init; } = RenderingColor.FromRgb(194, 68, 214);
    /// <summary>Color for continental and oceanic flood-basalt LIP trap magmatism.</summary>
    public RgbaColor FloodBasaltLipMagmatismColor { get; init; } = RenderingColor.FromRgb(176, 56, 36);
    /// <summary>Color for alkaline-carbonatite intrusive complexes.</summary>
    public RgbaColor AlkalineCarbonatiteMagmatismColor { get; init; } = RenderingColor.FromRgb(114, 232, 74);
    /// <summary>Color for cratonic kimberlite pipe fields.</summary>
    public RgbaColor KimberliteMagmatismColor { get; init; } = RenderingColor.FromRgb(255, 112, 244);
    /// <summary>Stroke color for mantle plume hotspot track lines.</summary>
    public RgbaColor PlumeTrackColor { get; init; } = RenderingColor.FromRgb(255, 224, 92);
    /// <summary>Marker fill color for present-day active mantle plume heads.</summary>
    public RgbaColor ActivePlumeHeadColor { get; init; } = RenderingColor.FromRgb(255, 252, 196);
}

/// <summary>
/// Options for rendering classified maritime zones (oceans, seas, gulfs, straits) and their borders.
/// </summary>
public sealed class MaritimeZoneRenderOptions
{
    /// <summary>Output pixel scale factor applied to map bounds (default: <c>1</c>).</summary>
    public float Scale { get; init; } = 1;
    /// <summary>Stroke width in pixels for borders separating distinct ocean basins (default: <c>1.5</c>).</summary>
    public float OceanBorderWidth { get; init; } = 1.5f;
    /// <summary>Stroke width in pixels for borders between maritime zones (default: <c>1.25</c>).</summary>
    public float ZoneBorderWidth { get; init; } = 1.25f;
    /// <summary>Whether to draw borders between ocean basins (default: <see langword="true"/>).</summary>
    public bool DrawOceanBorders { get; init; } = true;
    /// <summary>Whether to draw borders between individual maritime zones (default: <see langword="true"/>).</summary>
    public bool DrawZoneBorders { get; init; } = true;
    /// <summary>Fill color for land polygons.</summary>
    public RgbaColor LandColor { get; init; } = RenderingColor.FromRgb(234, 229, 214);
    /// <summary>Fill color for inland lakes and non-oceanic water bodies.</summary>
    public RgbaColor InlandWaterColor { get; init; } = RenderingColor.FromRgb(105, 134, 152);
    /// <summary>Fill color for open ocean zones.</summary>
    public RgbaColor OceanColor { get; init; } = RenderingColor.FromRgb(24, 64, 118);
    /// <summary>Fill color for marginal and regional seas.</summary>
    public RgbaColor SeaColor { get; init; } = RenderingColor.FromRgb(49, 138, 182);
    /// <summary>Fill color for gulfs and bays.</summary>
    public RgbaColor GulfColor { get; init; } = RenderingColor.FromRgb(88, 190, 190);
    /// <summary>Fill color for straits and narrow maritime passages.</summary>
    public RgbaColor StraitColor { get; init; } = RenderingColor.FromRgb(232, 154, 62);
    /// <summary>Stroke color for inter-ocean borders.</summary>
    public RgbaColor OceanBorderColor { get; init; } = RenderingColor.FromRgba(175, 208, 240, 175);
    /// <summary>Stroke color for maritime zone borders.</summary>
    public RgbaColor ZoneBorderColor { get; init; } = RenderingColor.FromRgba(245, 250, 255, 220);
    /// <summary>Stroke color for land-water coastlines.</summary>
    public RgbaColor CoastlineColor { get; init; } = RenderingColor.FromRgb(92, 86, 74);
}

/// <summary>
/// Discharge percentile bounds used to normalize rendered river widths.
/// </summary>
/// <param name="Low">Lower discharge bound mapped to minimum river width.</param>
/// <param name="High">Upper discharge bound mapped to maximum river width.</param>
public readonly record struct RiverWidthScale(double Low, double High);

/// <summary>
/// Selects which climate layer or diagnostic field is rendered by <see cref="MapImageRenderer.RenderClimate"/>.
/// </summary>
public enum ClimateRenderMode
{
    /// <summary>Presentation biome map with relief shading, overlays, and rivers.</summary>
    Biomes,
    /// <summary>Flat diagnostic biome map without presentation overlays.</summary>
    DebugBiomes,
    /// <summary>Mean annual temperature heatmap.</summary>
    Temperature,
    /// <summary>Effective soil/surface moisture heatmap.</summary>
    Moisture,
    /// <summary>Biome-adjusted moisture heatmap.</summary>
    BiomeMoisture,
    /// <summary>Annual precipitation heatmap.</summary>
    Precipitation,
    /// <summary>Temperature seasonality heatmap.</summary>
    Seasonality,
    /// <summary>Human habitability index heatmap.</summary>
    Habitability,
    /// <summary>Agricultural potential heatmap.</summary>
    Agriculture,
    /// <summary>Ice-sheet and glaciation score heatmap.</summary>
    Ice,
    /// <summary>Tropical chemical weathering (bauxite/laterite) ore-forming diagnostic map.</summary>
    ChemicalWeathering,
    /// <summary>Arid evaporite potential (Li-brine/B/K/Na/gypsum) ore-forming diagnostic map.</summary>
    EvaporitePotential,
    /// <summary>Subtropical western-margin coastal upwelling (marine phosphorite) diagnostic map.</summary>
    CoastalUpwelling
}

/// <summary>
/// Selects which elevation layer or diagnostic field is rendered by <see cref="MapImageRenderer.RenderElevation"/>.
/// </summary>
public enum ElevationRenderMode
{
    /// <summary>Final combined land elevation and ocean bathymetry.</summary>
    FinalElevation,
    /// <summary>Pre-tectonic base elevation field.</summary>
    BaseElevation,
    /// <summary>Tectonic uplift and subsidence contribution field.</summary>
    TectonicContribution,
    /// <summary>Terrain surface roughness field.</summary>
    Roughness,
    /// <summary>Erosion mask intensity field.</summary>
    ErosionMask,
    /// <summary>Discrete terrain zone classification map.</summary>
    TerrainZones,
    /// <summary>Mountain and foothill influence field.</summary>
    MountainInfluence,
    /// <summary>Sedimentary and topographic basin influence field.</summary>
    BasinInfluence
}

/// <summary>
/// Selects the level of detail rendered by <see cref="MapImageRenderer.RenderTectonicFeatures"/>.
/// </summary>
public enum TectonicFeatureRenderMode
{
    /// <summary>Cleaned cartographic summary of major tectonic features and key fields.</summary>
    Summary,
    /// <summary>Full diagnostic view including dense point markers and all scalar fields.</summary>
    Diagnostic
}
