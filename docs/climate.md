# Climate Generation

Climate is generated as a raster stage after hydrology. The model is intentionally heuristic: it is designed to produce readable strategy-map climate belts, wet coasts, dry interiors, rain shadows, river corridors, polar ice, highland snow, and biome output without requiring a full atmospheric simulation.

## Pipeline Position

```text
Elevation
 -> WaterSurfaces
 -> ClimateWorldContext
 -> Hydrology (uses pre-hydrology climate precipitation/moisture/temperature estimate)
 -> Climate (full climate with river corridors, wetlands, biomes)
```

`GenerateClimateStage` depends on final terrain, water-body classification, water-surface metadata, hydrology, and tectonic crust/sedimentary basin layers (`CrustFields`, `SedimentaryBasins`, optional in standalone `ClimateGenerator.Generate(...)` calls). It produces `ClimateMap`, which is exposed on `GeneratedMap.Climate` and `MapGenerationSession.Climate`. Before `GenerateClimateStage`, `GenerateHydrologyStage` invokes `ClimateGenerator.EstimatePreHydrologyClimate` (without river-corridor feedback) so river runoff, arid evaporation loss, lake outlets, and endorheic basins align with the world's physical precipitation, wind belts, and rain shadows.

## Domain Model

`ClimateMap` has the same raster size as `ElevationMap`.

Primary fields:

- `MeanAnnualTemperature`
- `SummerTemperature`
- `WinterTemperature`
- `Seasonality`
- `AtmosphericMoisture`
- `Precipitation`
- `Moisture`

Derived fields:

- `ClimateClass`
- `Biome`
- `Habitability`
- `AgriculturalPotential`
- `RainShadow`
- `MonsoonInfluence`
- `IceScore`
- `LatitudeNorm`

Optional ore-forming climate diagnostic indices (`HasOreFormingIndices`, normalized to `[0, 1]`, returning `0.0` / empty spans when constructed without them, preserved across regional cropping):

- `ChemicalWeathering` — tropical/subtropical lateritization and bauxite/lateritic Ni–Co weathering intensity on ice-free, warm, humid/monsoonal, low-gradient land (`m/km` physical slope stability, gently boosted on stable shields, LIPs, and ophiolites, damped in anoxic wetlands and steep mountains).
- `EvaporitePotential` — continental and coastal sabkha evaporite accumulation (Li-brines, B, K potash, Na halite, gypsum) combining physical aridity (warmth, rain shadow, low physical precipitation/moisture) with hydrological closure (`Hydrology.Basins` endorheic dry sinks and closed lakes/inland seas), structural depressions (`Intermontane`, `RiftGraben`, `DryBasin`), and hyper-arid warm coastal sabkhas.
- `CoastalUpwelling` — subtropical/tropical western-margin Ekman upwelling (`|lat| ~ 8°–38°`, oceanic shelf and upper slope `-10..-850 m` with land within `~150–460 km` east and open ocean west) identifying marine shelf phosphorite belts and nutrient-rich coasts.

`LatitudeNorm` is derived from `MapSpatialContext.GridToGeographic` at each
cell center, so it follows the configured `MapSpatialOptions.Coverage` rather
than assuming that every raster spans a whole world. For legacy projection
profiles, the deprecated `ClimateGenerationOptions.PolarLatitudeMargin` keeps
the historical 0.05 edge scaling; new spatial configurations use their
declared latitude coverage directly.

With `GridMappingKind.WebMercator`, rows are spaced linearly in projected
Mercator Y and `GridToGeographic` applies inverse Mercator. Consequently,
latitude spacing is denser near the configured Mercator limits and wider near
the equator; climate uses that geographic latitude for both temperature and
wind instead of deriving latitude from the local row number. This does not
change the raster sampling metric used by the other climate fields. Web
Mercator coverage must stay within ±85.0511287798066°; set
`PreserveProjectedCellAspectRatio = false` when a non-square projected raster
is intentional.

## Temperature

Base temperature follows a curved latitude model:

```text
baseTemp = EquatorTemperatureCelsius
         - pow(latitudeNorm, LatitudeCurveExponent) * PoleCoolingCelsius
```

Defaults:

```text
EquatorTemperatureCelsius = 28
PoleCoolingCelsius = 55
LatitudeCurveExponent = 1.35
LapseRateCelsiusPerMeter = 0.0056
```

Land temperature is cooled by elevation (using sea level `0 m` on oceans/shelves and positive surface elevation on elevated inland lakes and land):

```text
temp -= surfaceElevationMeters * LapseRateCelsiusPerMeter
```

Terrain classes then add small local modifiers. Mountains and highlands cool the cell; dry basins and desert plateau candidates warm it slightly. Large water bodies reduce seasonality, while inland distance increases seasonal range:

```text
seasonality = BaseSeasonality
            + latitudeNorm * LatitudeSeasonality
            + continentality * ContinentalSeasonality

summerTemp += continentality * ContinentalSummerBoost
winterTemp -= continentality * ContinentalWinterPenalty
```

`continentality` is computed from spherical physical-kilometer distance (weighted Dijkstra via `TerrainSpatialMetrics`, ~`3100 km` full-strength reference scaled by `ContinentalityDistanceCells / 96` and planet radius) to ocean, ocean-sea, inland sea, or large lakes (`~80,000 km²` reference scaled by `LargeLakeMinCellCount / 220`).

## Moisture And Winds

The generator builds moisture from sources and a resolution-invariant physical-kilometer wind march rather than pure pixel-scale noise.

Large sources:

- ocean;
- ocean seas;
- inland seas;
- large lakes (by physical area in km²).

Local sources:

- smaller lakes;
- visible rivers (physical km²-equivalent drainage with ~`75 km` exponential corridor spread);
- deltas and river mouths;
- land evapotranspiration and partial precipitation recycling in warm cells.

Prevailing planetary circulation uses smooth $C^1$ transitions across the subtropical horse latitudes (`21°–39°`) and subpolar fronts (`51°–69°`), blending easterly trade winds, mid-latitude westerlies, and polar easterlies with symmetric meridional drift and lateral eddy mixing so no hard horizontal wind seams form at `±30°` or `±60°`. Zonal vertical-motion belts modulate rainfall and drying: equatorial ITCZ ascent (`|lat| < ~12°`), subtropical high-pressure subsidence (`|lat| ~ 18°–36°`), and mid-latitude stormtracks (`~42°–62°`).

Advection uses an exact exponential integrator normalized to physical step distance (`StepXKm` vs a `680 km` reference length) and executes two passes so global `CylindricalXTopology` grids wrap seamlessly across `X = 0 / W - 1` while open regional windows strictly honor `IClimateBoundaryContext`. Fine precipitation variation uses seamless 3D spherical `TerrainNoise3D` instead of per-cell `Random`.

## Orography And Rain Shadow

Orographic rainfall and leeward descent drying are evaluated strictly on the **atmospheric surface elevation** (`0 m` over oceans and continental shelves, positive surface height over mountain lakes, exposed elevation on land), so submarine trenches and continental slopes never generate fictitious oceanic rainfall or rain shadows.

- Windward climbs remove moisture multiplicatively (`1 - exp(-dz / 1800 * strength)`) and emit precipitation intensity proportional to physical slope (`m/km`), keeping moisture depletion and windward rainfall consistent across grid resolutions.
- Leeward descent builds `RainShadow`, which decays exponentially in physical kilometers (`~560 km` over land, `~220 km` over large water) and is laterally smoothed in km to prevent single-row horizontal streaks behind isolated peaks. Dry terrain classes (`DryBasin`, `DesertPlateauCandidate`) add a smaller local drying signal.

## Continental Drying

Interior land becomes drier even without mountains:

```text
moisture -= distanceToLargeWater * ContinentalDrying
```

Rivers and deltas add local moisture and a stronger agriculture bonus, but they do not fully erase global aridity. This is intended to create fertile corridors through dry biomes instead of turning every river basin into forest.

## Monsoons

`MonsoonInfluence` is an additional tropical/subtropical seasonal layer. It is strongest where warm large water is nearby, the cell is on land, there is nearby continental interior, and the coast has eastward or equator-facing water exposure.

Effects:

```text
precipitation += monsoon * MonsoonRainStrength
seasonality += monsoon
winterTemp -= monsoon * DrySeasonStrength
```

This helps produce savannas, monsoon forests, wet tropical coasts, and dry-winter/wet-summer climates.

## Snow And Ice

Ice is not temperature-only. The stage combines cold summer temperatures with snow availability:

```text
coldness = clamp((SnowMeltThresholdCelsius - summerTemp) / 14)
snowAvailability = clamp(precipitation / SnowPrecipitationScale)
iceScore = coldness * (0.32 + snowAvailability * 0.68)
```

This allows:

- wet glaciated coasts;
- dry polar deserts;
- snowy mountain chains;
- cold but low-snow plateaus.

## Classification

`ClimateClassKind` is a broad climate class:

- `Ocean`
- `TropicalWet`
- `TropicalSeasonal`
- `HotArid`
- `SemiArid`
- `WarmTemperate`
- `TemperateWet`
- `Continental`
- `Boreal`
- `Tundra`
- `PolarDesert`
- `IceCap`
- `Alpine`

`BiomeKind` is meant for map rendering:

- `Ocean`
- `TropicalRainforest`
- `MonsoonForest`
- `DryTropicalForest`
- `TropicalSeasonalForest`
- `Savanna`
- `OpenWoodland`
- `HotDesert`
- `SemiDesert`
- `RockyDesert`
- `SaltFlat`
- `ColdDesert`
- `Steppe`
- `XericShrubland`
- `MediterraneanShrubland`
- `TemperateGrassland`
- `TemperateForest`
- `TemperateRainforest`
- `BorealForest`
- `Tundra`
- `PolarDesert`
- `IceSheet`
- `AlpineTundra`
- `Wetland`
- `Floodplain`
- `Marsh`
- `Mangrove`
- `MontaneForest`
- `CloudForest`
- `SnowyMountain`
- `VolcanicBadlands`

Habitability and agriculture are normalized `0..1` fields. Habitability favors moderate temperature, moderate moisture, rivers, and lower elevations. Agriculture favors warm temperatures, sufficient but not excessive moisture, and river corridors more strongly than biome moisture.

`Moisture` remains the physical moisture field. `BiomeMoisture` is a presentation/classification field that applies a softened, aridity-gated land band normalization (`<= 32%` blend) plus coastal, windward, and river-valley adjustments so globally arid worlds stay visibly arid while preserving biome contrast. Snow overlays and mountain ice require both cold summers and snowfall supply, allowing dry high plateaus (Tibet/Altiplano analogs) to classify as `ColdDesert`, `Steppe`, or `AlpineTundra` rather than solid glaciers.

Special geological/arid biomes are activated directly from physical climate and tectonic fields (and protected from soft-target overwrites):

- `SaltFlat` is assigned on low-gradient arid endorheic basin floors and hyper-arid `DryBasin` / `Intermontane` / `RiftGraben` playas with high `EvaporitePotential` (including cool high-altitude salars such as Salar de Uyuni), reducing local habitability and agricultural potential.
- `VolcanicBadlands` is assigned on young active volcanic centers (`CrustFields` arc, hotspot, rift, or young flood-basalt magmatism with `LastVolcanismAge <= 32 Ma` and strong intensity) in arid, cold, or high-altitude barren settings where dense vegetation does not blanket fresh lava fields.

Overlay fields are not base biomes:

- `RiverValleyInfluence`: green corridor signal along rivers and deltas.
- `WetlandInfluence`: marsh/floodplain/lake-lowland signal.
- `SnowOverlay`: snow tint for cold mountains and high-latitude ice.
- `MountainOverlay`: rocky/highland tint and relief emphasis.

These overlays let a desert remain `HotDesert` while still showing a Nile-like river corridor, or let a forested range show snowy summits without erasing the underlying forest biome.

## Options

Climate options live in `ClimateGenerationOptions`.

Important controls:

- `PolarLatitudeMargin` (deprecated legacy compatibility control; use spatial latitude coverage)
- `EquatorTemperatureCelsius`
- `PoleCoolingCelsius`
- `LatitudeCurveExponent`
- `LapseRateCelsiusPerMeter`
- `ContinentalityDistanceCells`
- `ContinentalDrying`
- `OrographicStrength`
- `DescentDrying`
- `RiverMoistureBonus`
- `RiverAgricultureBonus`
- `MonsoonRainStrength`
- `DrySeasonStrength`
- `SnowMeltThresholdCelsius`
- `SnowPrecipitationScale`

The CLI exposes the main latitude and temperature controls:

```text
--climate-polar-latitude-margin
--climate-equator-temperature
--climate-pole-cooling
--climate-lapse-rate
--climate-json-mode
```

## Rendering And Export

Artifact export writes:

```text
climate-biomes-debug.png
climate-biomes-presentation.png
climate-temperature.png
climate-moisture.png
climate-precipitation.png
climate-habitability.png
climate-agriculture.png
climate-ice.png
climate-weathering.png (when detailed hydrology/climate diagnostic maps are enabled)
climate-evaporite.png (when detailed hydrology/climate diagnostic maps are enabled)
climate-upwelling.png (when detailed hydrology/climate diagnostic maps are enabled)
climate.json
```

`climate-biomes-debug.png` is a flat class mask. `climate-biomes-presentation.png` is the game-facing map. Water uses the final elevation renderer so oceans, seas, and lakes keep bathymetry and lake-depth tone. Land blends biome color with final terrain color, hillshade, ridge/foothill influence, mountain tint, river-valley tint, wetland tint, texture, and snow overlay. Visible hydrology rivers are drawn over the biome-relief map so the layer can be used directly as a strategy-game world map. When detailed diagnostic maps are enabled (`ExportDetailedHydrologyAndClimateMaps`, `--detailed-hydrology-climate-maps`, `--detailed-diagnostic-maps`, `--climate-json-mode Diagnostic`, or `--debug`), `ClimateRenderMode.ChemicalWeathering`, `EvaporitePotential`, and `CoastalUpwelling` additionally render hillshaded ore-forming diagnostic maps.

The presentation palette deliberately separates transitional dry biomes by value and saturation: grassland is brighter green, steppe is golden, savanna is yellow-green, Mediterranean shrubland is darker olive, xeric shrubland is gray-ochre, semi-desert is pale sand, rocky desert is gray-brown, hot desert is warmer orange, and cold desert is cooler gray. Desert biomes also receive dune/rock texture modifiers so large arid regions read as strategic obstacles rather than generic tan land.

Biome edges are lightly blended with neighboring biome colors, while uninterrupted biome interiors get a small saturation/value lift. River-valley accents are rendered separately from broad floodplain data: floodplain and wetland biomes may occupy lowlands, but the presentation layer draws a thinner, brighter green/blue-green accent directly along river polylines based on discharge.

`climate.json` includes compact run-length encoded rows for climate class, biome, mean annual temperature, physical moisture, biome moisture, habitability, and agricultural potential, along with summary statistics (including ore-forming maxima and high-index cell counts `MaxChemicalWeathering`, `MaxEvaporitePotential`, `MaxCoastalUpwelling`, `HighChemicalWeatheringCellCount`, `HighEvaporitePotentialCellCount`, and `HighCoastalUpwellingCellCount` when populated). Diagnostic mode adds summer and winter temperature, seasonality, latitude, atmospheric moisture, precipitation, rain shadow, monsoon influence, river-valley influence, wetland influence, snow overlay, mountain overlay, ice score, and `[0, 1000]`-quantized `ChemicalWeatheringRows`, `EvaporitePotentialRows`, and `CoastalUpwellingRows`.

## Regional boundary contract

Climate forcing always uses the latitude supplied by the session's immutable
`MapSpatialContext`; it does not infer latitude from a local row number. An
automatic world-context request supplies an `IClimateBoundaryContext` through its
`ClimateWorldContext`. The upwind edge is initialized from
`GetIncomingMoisture(worldX, worldY, latitudeDegrees)`, then moisture is
advected across the working window, so a requested crop does not silently
reset every upwind row to zero. Providers may also expose external elevation
and water influence for the first upwind sample. These values affect the
boundary slope/evaporation calculation only; they do not replace the local
elevation raster.

`IsolatedClimateBoundaryContext` is the explicit compatibility policy for
legacy and isolated requests: it contributes no incoming moisture and no
external water/elevation. `AnalyticalClimateBoundaryContext` is deterministic
for a `WorldSeed` and is the default for automatic requests. A coarse global
climate implementation can satisfy the same interface without introducing a
separate regional climate generator.
