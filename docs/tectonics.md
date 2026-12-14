# Tectonics Generation

This document describes the current procedural tectonics pipeline: domain models, options, generation stages, exports, and diagnostic map legends.

The implementation is a procedural geology model, not a physical plate simulation through time. It generates a consistent set of geological traces, local crust fields, plate domains, segmented boundaries, and downstream feature fields.

## Pipeline Position

The default tectonic pipeline is layered:

```text
Mask
 -> Landmasses
 -> WaterBodies
 -> WaterBodyTopology
 -> CrustalArchitecture
 -> PlateDomains
 -> TectonicBoundaries
 -> TectonicHistory
 -> OrogenProvinces
 -> RiftProvinces
 -> SedimentaryBasins
 -> CrustFields
 -> TectonicFeatures
 -> TectonicPlates
```

`TectonicPlates` is the compatibility view consumed by existing code and export tools. The richer downstream data lives inside it as optional layer references:

- `CrustalArchitecture`
- `History`
- `CrustFields`
- `PlateDomains`
- `BoundaryMap`
- `OrogenProvinces`
- `RiftProvinces`
- `SedimentaryBasins`
- `Features`

`RawRegions` and `Regions` do not depend on tectonics, so region regeneration can remain fast and independent.

## Spatial semantics

Tectonic stages receive the session's immutable `MapSpatialContext`. Neighbor
queries and wrapped distances come from its `GridTopology`: `CylindricalXTopology`
wraps seamlessly across the `x = 0` / `x = Width - 1` seam while keeping poles
open, whereas `OpenRectangularTopology` keeps all four edges open without wrapping.
Physical surface distances, areas, and 3D Euler-pole kinematics use
`TectonicSpatialMath` (latitude-weighted spherical geometry on `WorldModelKind.Spherical`
worlds when `UseSphericalKinematics` is enabled, or uniform planar geometry on
`WorldModelKind.Planar` worlds). Output coordinate choices (`MapOutputOptions`)
remain strictly separate and do not alter tectonic generation. Width-only helper
overloads are retained solely as legacy adapters for callers outside the pipeline.

## Domain Models

Main tectonic domain types:

- `CrustalArchitectureMap`: physical-kilometer macro-crustal structure extracted directly from the input mask before plate partitioning. Stores spherical/planar distances to land and oceanic water (`DistanceToLandKm`, `DistanceToWaterKm`), oceanic medial-axis ridge scores (`OceanMedialAxisScore`), primary `BaseCrustalDomainKind` shelves/slopes/cratons/inland water, connected `ContinentalComponent` metadata with physical areas, interior `CratonCore` records placed only on major continents, smooth crystalline shield vs platform cover exposure (`CratonShieldExposure`, `IsCratonShield`, `IsCratonPlatform`), continental crustal block IDs, and inter-cratonic / accretionary `PaleoSutureCandidate` polylines.
- `TectonicHistory`: Wilson-cycle continental and mantle chronology built from `CrustalArchitecture`, `PlateDomains`, and `TectonicBoundaries`. Contains synchronized `TectonicLineament` and `TectonicEvent` records, craton centers, Archean `GreenstoneBeltTrace` polylines, Wilson-cycle `DatedPaleoSuture` belts, passive-margin `AncientAulacogen` arms, Euler-pole-integrated `MantlePlumeTrack` chains with monotonic `TrackAgesMa`, and `LargeIgneousProvince` records (continental flood-basalt traps, oceanic plateaus, cratonic `KimberliteField` provinces on keels > 160 km, and `AlkalineCarbonatiteComplex` bodies).
- `CrustFieldMap`: authoritative final raster synthesis of crust type (`CrustKind`), coastal zone (`CoastalZoneKind`), MOR-derived oceanic age (`0..220 Ma`), spatially coherent continental domain age (`>= 0 Ma`), synchronized event ages (`LastRiftingAge`, `LastOrogenyAge`, `LastVolcanismAge`), authoritative `TectonicProvinceKind`, physical crustal and lithospheric thicknesses (`CrustThicknessKm`, `LithosphereThicknessKm`), dominant `MagmatismKind` and `MagmatismIntensity`, `OphioliteIntensity`, and `CratonId`.
- `PlateDomainMap`: raster plate id assignment plus `PlateDomain` metadata, including centroid velocity `Motion`, optional geocentric `EulerPole` for rigid-body spherical rotation, and mean oceanic-crust age where available. It is the primary plate-domain layer before compatibility assembly.
- `TectonicBoundaryMap`: local segmented boundary model. Contains `PlateBoundarySegment` records with continuously ordered polyline `Points`, local type, precise `BoundaryMode`, segment activity, motion metrics, oceanic-age metadata, `OverridingPlate`, `SlabDipDegrees`, `SpreadingRate`, and overriding-plate `VolcanicArcPoints`.
- `OrogenProvinceMap`: rasterized multi-age fold-belt layer synthesizing active collisional/transpressional/accretionary belts, Andean `SubductionArc` belts anchored on `VolcanicArcPoints`, and ancient Wilson-cycle fold belts (with optional `IntraplateReactivated` rejuvenation). Stores enriched `OrogenProvince` metadata (`Style`, `Epoch`, `Age`, `ExhumationLevel`, `PeakCrustThicknessKm`, `HasOphioliteSuture`, `SuturePoints`, `OverridingPlate`, `ForelandDirection`, `IsReactivated`) plus `Influence`, `Strength`, `Axis`, `ProvinceId`, `AgeMa`, `Epoch`, `Style`, `ExhumationLevel`, and `OphioliteSuture` rasters.
- `RiftProvinceMap`: rasterized extensional province layer generated in physical kilometers from active `ContinentalRift` / `Transtension` plate boundaries, explicit `BackArcSpreading` and steep-slab subduction back-arc zones, and ancient failed-rift `Aulacogen` arms from `TectonicHistory`. Stores province metadata (`RiftProvinceKind`: `ContinentalRift`, `BackArcExtension`, `DiffuseExtension`, `Aulacogen`) plus `RiftInfluence`, diagnostic `RiftAxis`, `GrabenMask`, `ShoulderUpliftMask`, `HeatFlowMask`, and `BreakupMask` rasters.
- `SedimentaryBasinMap`: genetic sedimentary basin layer storing connected `SedimentaryBasin` descriptors (`Id`, `Kind`, `AgeMa`, `MaxSedimentThicknessKm`, `MeanThermalMaturity`, `CellCount`, `Centroid`, `RelatedOrogenId`, `RelatedRiftId`) and row-major `BasinId`, `BasinKind`, `SedimentThicknessKm`, `BasinAgeMa`, and Lopatin-style `ThermalMaturity` (`[0, 1]`) rasters across all seven basin classes (`PassiveMargin`, `Foreland`, `IntracratonicSag`, `RiftGraben`, `Aulacogen`, `BackArc`, `Intermontane`).
- `TectonicFeatureMap`: derived downstream feature layer. Contains explicit `TectonicFeature` records, classified `TectonicIsland` records, and raster fields for uplift, subsidence, volcanism, seismicity, heat flow, and sediment supply.
- `TectonicPlateMap`: compatibility aggregate. Contains plate metadata, legacy aggregate boundaries, plate/crust raster, and references to all rich tectonic layers.

Important enums:

- `BaseCrustalDomainKind`: `DeepOcean`, `ContinentalSlope`, `ContinentalShelf`, `InlandWater`, `ContinentalMargin`, `Craton`.
- `OrogenicEpoch`: `None`, `Precambrian` (`> 1000 Ma`), `Baikalian` (`540..1000 Ma`), `Caledonian` (`400..540 Ma`), `Hercynian` (`250..400 Ma`), `Mesozoic` (`66..250 Ma`), `Alpine` (`0..66 Ma`).
- `OrogenStyle`: `None`, `Collisional`, `SubductionArc`, `Accretionary`, `Transpressional`, `IntraplateReactivated`.
- `RiftProvinceKind`: `ContinentalRift`, `BackArcExtension`, `DiffuseExtension`, `Aulacogen`.
- `SedimentaryBasinKind`: `None`, `PassiveMargin`, `Foreland`, `IntracratonicSag`, `RiftGraben`, `Aulacogen`, `BackArc`, `Intermontane`.
- `TectonicProvinceKind`: authoritative 22-class geological province classification (`OceanicAbyssal`, `MidOceanRidge`, `OceanicTrench`, `OceanicArc`, `OceanicPlateau`, `BackArcOceanic`, `PassiveMarginShelf`, `ActiveMargin`, `CratonShield`, `CratonPlatform`, `GreenstoneBelt`, `ActiveCollisionalOrogen`, `ActiveSubductionOrogen`, `AncientFoldBelt`, `OphioliteSuture`, `ContinentalRift`, `Aulacogen`, `ForelandBasin`, `IntracratonicBasin`, `BackArcBasin`, `IntermontaneBasin`, `LargeIgneousProvince`).
- `MagmatismKind`: `None`, `MidOceanRidge`, `OceanHotspot`, `CalcAlkalineArc`, `FelsicCollision`, `TholeiiticRift`, `FloodBasaltLip`, `AlkalineCarbonatite`, `Kimberlite`.
- `LargeIgneousProvinceKind`: `ContinentalFloodBasalt`, `OceanicPlateau`, `AlkalineCarbonatiteComplex`, `KimberliteField`.
- `TectonicPlanetProfile`: `EarthLike`, `YoungActive`, `AncientCratonic`, `Custom`.
- `CrustKind`: `Continental`, `Oceanic`, `Shelf`, `Arc`, `Rift`, `Terrane`.
- `CoastalZoneKind`: `None`, `Shelf`, `Slope`, `PassiveMargin`, `ActiveMargin`, `ShallowSea`.
- `TectonicFeatureKind`: `Ridge`, `Trench`, `Arc`, `Rift`, `Suture`, `Orogen`, `Craton`, `PassiveMargin`, `Hotspot`, `SedimentaryBasin`, `Microplate`, `BackArcBasin`, `LargeIgneousProvince`.
- `BoundarySegmentKind`: `Subduction`, `Collision`, `ContinentalRift`, `MidOceanRidge`, `Transform`, `BackArcBasin`, `PassiveMargin`.
- `BoundaryMode`: precise boundary behavior. Values are `PureTransform`, `Transpression`, `Transtension`, `ObliqueSubduction`, `MidOceanRidge`, `ContinentalRift`, `OceanOceanSubduction`, `OceanContinentSubduction`, `ContinentContinentCollision`, `PassiveMargin`, `DiffuseIntraplateBoundary`, `AccretionaryBoundary`, `BackArcSpreading`, `MixedSegmentBoundary`.
- `IslandKind`: `VolcanicArc`, `Hotspot`, `Microcontinent`, `UpliftedRidge`, `ShelfArchipelago`.

## Options

Tectonics is configured through `TectonicPlateGenerationOptions`.

- `PlateCount`: explicit total major plate count. If omitted, it is estimated from map size and `EarthLikeFactor`.
- `ContinentalSeedRatio`: target share of major plate seeds anchored on continental cratons/landmasses versus deep oceanic basins (`[0, 1]`).
- `BoundaryNoise`: amplitude of smooth physical domain-warping noise applied to plate boundaries (`[0, 1]`).
- `BoundaryNoiseScale`: spatial wavelength of smooth plate-boundary noise in grid cells (`>= 0`).
- `LandWaterTransitionPenalty`: cost penalty when a plate seed expands into a mismatched crust context. Higher values keep continental/oceanic domains more coherent.
- `Activity`: global motion/activity scale used by plate metadata and boundary classification.
- `EarthLikeFactor`: realism/coherence knob. Higher values increase structured behavior such as stronger lineament barriers and extra smoothing.
- `HistoryDepth`: scales geological ages, especially continental ages and old event traces.
- `MicroplateRatio`: target share of additional microplate candidates relative to major plate count.
- `MinMicroplateAreaRatio` / `MaxMicroplateAreaRatio`: bounded area range for valid microplates.
- `MinBoundarySegmentLength`: short boundary segments below this length are merged into nearby dominant segments.
- `ActiveMarginRatio`: controls how many active-margin trench/arc systems are seeded along coasts.
- `ShelfWidthFactor`: scales generated shelf and coastal-zone width.
- `HotspotCount`: explicit hotspot count. If omitted, it is estimated from map size.
- `RiftChance`: probability of generating continental rift systems.
- `ValidateGeometry`: enables post-validation for plate domains.
- `MaxValidationCycles`: maximum plate-domain cleanup passes.
- `MinPlateSize` / `MinPlateSizeRatio`: lower bound for non-microplate domains before merging.
- `UseSphericalKinematics`: enables spherical surface metrics and 3D Euler-pole kinematics on `WorldModelKind.Spherical` worlds (default: `true`).
- `PlanetProfile`: macro-geological planetary profile (`EarthLike`, `YoungActive`, `AncientCratonic`, `Custom`; default: `EarthLike`).
- `CratonCoverageFactor`: target area share of major continents occupied by ancient craton cores in `[0, 1]` (default: `0.55`).
- `ShieldExposureRatio`: target area share of craton domains exposed as crystalline shields versus sediment-covered platforms in `[0, 1]` (default: `0.35`).
- `AncientFoldBeltDensity`: density and preservation multiplier for pre-Alpine ancient fold belts (`>= 0`, default: `1.0`).
- `SedimentaryBasinDepthFactor`: thickness multiplier applied to synthesized sedimentary basins (`>= 0`, default: `1.0`).
- `LargeIgneousProvinceCount`: explicit target count of large igneous provinces and intraplate complexes (`>= 0`), or `null` for automatic sizing.

Rendering options for tectonic images live in `MapRegionizer.Rendering` (exposed through `MapImageRenderer` and `MapImageSharpRenderer`):

- `TectonicPlateRenderOptions`: plate layout, plate boundaries (optionally color-coded by `BoundaryMode` via `ColorBoundariesByMode`), plate IDs, and optional centroid plate velocity arrows (`DrawVelocityArrows`, enabled automatically in detailed tectonic export mode).
- `CrustRenderOptions`: color palette, plate-boundary visibility, crust majority smoothing, optional coastal-zone tint.
- `TectonicFeatureRenderOptions`: summary/diagnostic mode, feature filtering, field thresholds, colors (including `LargeIgneousProvinceColor`), and line/marker styling.
- `TectonicFeatureRenderMode.Summary`: default readable view. Hides noisy raw diagnostic layers.
- `TectonicFeatureRenderMode.Diagnostic`: full view for debugging; can show raw lineaments and raw raster fields.
- `TectonicProvincesRenderOptions`: authoritative geological/tectonic province map palette (`tectonic-provinces`), fold-belt epoch colors, ophiolite suture highlights, and coastline/plate-boundary overlays.
- `TectonicOrogenyAgeRenderOptions`: chronostratigraphic land basement/orogeny age ramp (`0..3600 Ma`) paired with seafloor spreading age ramp (`0..220 Ma`) (`tectonic-orogeny-age`).
- `TectonicBasinsRenderOptions`: genetic sedimentary basin palette, sediment column thickness brightness scaling, and oil/gas/overmature thermal maturity contours (`tectonic-basins`).
- `TectonicMagmatismLithosphereRenderOptions`: lithospheric thickness background highlighting cold cratonic keels (`>= 160 km`), `MagmatismKind` overlays, mantle plume tracks, and kimberlite/carbonatite markers (`tectonic-magmatism-lithosphere`).

## Generation Algorithm

### 0. Crustal Architecture

`CrustalArchitectureGenerator` extracts macro-crustal structure directly from the input mask in physical kilometers before plate partitioning:

- spherical latitude-weighted (`cos(lat)`) or planar uniform Dijkstra computes `DistanceToLandKm` and `DistanceToWaterKm`, treating inland lakes from `WaterBodyTopology` as continental rather than oceanic;
- physical shelves and continental slopes are modulated by seam-free 3D spherical (or periodic-X planar) fBm noise (`TectonicNoise`) scaled by `ShelfWidthFactor`;
- `OceanMedialAxisScore` detects multi-scale ridges of `DistanceToLandKm` across oceanic basins, locating natural ocean-basin midlines without synthetic meridians;
- connected land components are measured in physical square kilometers; only major continents receive interior `CratonCore` nuclei (guaranteed on land, never on tiny islands);
- domain-warped geodesic partitioning with per-craton anisotropy and continent-scale rifted-vs-accretionary sector modulation carves organic craton domains (`CratonCoverageFactor`) and asymmetric continental margins—allowing cratons and truncated sutures to reach rifted passive coasts directly while preserving broad accretionary margins elsewhere—and extracts ordered inter-cratonic and craton-to-margin `PaleoSutureCandidate` polylines;
- inside each continent's craton domains, a low-frequency 3D spherical field combined with a per-craton isostatic tilt separates exposed crystalline shields (`CratonShieldExposure >= 0.5`) from sediment-covered platforms (`< 0.5`) at the area quantile `ShieldExposureRatio`.

### 1. Tectonic History

`TectonicHistoryGenerator` synthesizes a Wilson-cycle geological history directly from `CrustalArchitecture`, `PlateDomains`, and `TectonicBoundaries` (without synthetic meridians or random arc clouds):

- craton nuclei are taken from `CrustalArchitecture.Cratons` (`1600..3800 Ma`), and ancient Archean/early-Paleoproterozoic cores receive curved interior `GreenstoneBeltTrace` lineaments preferring shield-exposed basement;
- active boundary traces (`Ridge`, `Trench`, `Arc` from `VolcanicArcPoints`, and active `Rift`) and corresponding `TectonicEvent` records are synchronized directly with `TectonicBoundaries`;
- inter-cratonic `PaleoSutures` are dated across multiple Wilson-cycle epochs (`Precambrian`, `Baikalian`, `Caledonian`, `Hercynian`, `Mesozoic`, biased by `PlanetProfile` and `HistoryDepth`) as ancient `Collisional` belts, while selective wide accretionary margin sutures (excluding narrow rifted craton-edge slivers and trimmed into finite open arcs rather than closed 360° loops) and wide outer margins form `Accretionary` / `SubductionArc` belts with an outward-younging age gradient from craton interior to ocean coast;
- concave passive-margin embayments seed ancient failed rift arms (`AncientAulacogen`, `150..1200 Ma`) traced inland along increasing ocean distance;
- mantle hotspots (`MantlePlumeTrack`) are integrated forward along rigid plate drift (`EulerPole` via Rodrigues rotation on spherical worlds or `Motion` on planar worlds) so ancient volcanoes carried away by the plate form curved tracks with strictly monotonic `TrackAgesMa` that terminate strictly at their home plate boundary and subduction trenches;
- `LargeIgneousProvince` bodies place continental flood-basalt traps, oceanic plateaus, cratonic `KimberliteField` provinces strictly on thick cold keels (`LithosphereThicknessKm > 160 km`), and `AlkalineCarbonatiteComplex` intrusions along craton rims and aulacogens.

### 2. Crust Fields (Authoritative Final Synthesis)

`CrustFieldGenerator` executes after `OrogenProvinces`, `RiftProvinces`, and `SedimentaryBasins`, synthesizing all crustal, lithospheric, age, magmatic, and province rasters into one mutually consistent layer:

- **Oceanic age (`0..220 Ma`):** spreading-rate-weighted spherical/physical Dijkstra propagated from actual `MidOceanRidge` and `BackArcSpreading` segments without crossing convergent subduction trenches (with `OceanMedialAxisScore` fallback if a basin lacks a spreading ridge), `NaN` on continental and shelf crust.
- **Continental age (`>= 0 Ma`, zero pixel white noise):** coherent geological domains combining craton formation ages (`1600..3800 Ma` with Archean `GreenstoneBeltTrace` cores), multi-age `OrogenProvinceMap.AgeMa` fold belts, active magmatic arcs (`0..66 Ma`), and smooth outward-younging accretionary margins and shelves, with gentle domain-boundary diffusion only.
- **Event ages:** `LastOrogenyAge` directly from `OrogenProvinceMap.AgeMa`; `LastRiftingAge` from active `RiftProvinceMap` provinces, `Aulacogen` arms, and `PassiveMargin` / `RiftGraben` / `Aulacogen` basins; `LastVolcanismAge` from `MidOceanRidge`, `VolcanicArcPoints`, active rifts, `MantlePlumeTrack.TrackAgesMa`, `LargeIgneousProvinces`, and arc fold belts.
- **Crust & coastal zones:** `CoastalZoneKind.ActiveMargin` is placed strictly along real subduction, collisional, or transform margins (never in deep abyssal oceans); `Shelf`, `Slope`, and `ShallowSea` come directly from `CrustalArchitecture` physical shelf distances modulated by 3D spherical noise (never corrupted by open-ocean rifts); `CrustKind` classifies `Continental`, `Oceanic`, `Shelf`, `Arc` (around `VolcanicArcPoints`), `Rift` (active rift/aulacogen axes), and `Terrane` (ophiolite/accretionary belts).
- **Physical thicknesses:** `CrustThicknessKm` (`6..12 km` abyssal ocean, `18..32 km` oceanic plateaus/arcs, `18..34 km` shelves, `35..42 km` normal continents, `45..76 km` Airy-thickened orogenic roots, `21..30 km` thinned active rifts) and `LithosphereThicknessKm` (`10..20 km` MOR crest cooling to `80..105 km` old ocean, `55..90 km` active rifts/arcs, `85..135 km` young orogens, `162..250 km` cold cratonic keels).
- **Magmatism, ophiolites, and provinces:** `MagmatismKind` + `MagmatismIntensity` distinguish `MidOceanRidge`, `OceanHotspot`, `CalcAlkalineArc`, `FelsicCollision`, `TholeiiticRift`, `FloodBasaltLip`, `AlkalineCarbonatite`, and `Kimberlite` (strictly on cratonic keels `>= 160 km`); `OphioliteIntensity` mirrors `OrogenProvinceMap.OphioliteSuture`; `CratonId` mirrors `CrustalArchitecture.CratonId`; and priority classification assigns every cell an authoritative `TectonicProvinceKind`.

### 3. Plate Domains and Kinematics

`PlateDomainGenerator` partitions the globe directly from `Mask`, `CrustalArchitecture`, and `SpatialContext` (without depending on synthetic `TectonicHistory` or `CrustFields`):

Major plate assignment:

- major plate seeds respect `ContinentalSeedRatio`: continental seeds anchor first on `CratonCore` nuclei and major continents, while oceanic seeds are placed in deep ocean basins away from `OceanMedialAxisScore` ridges with physical-kilometer separation;
- 8-neighbor spherical/physical-km priority flood fill grows plate domains over smooth domain-warped fields scaled by `BoundaryNoiseScale` and `BoundaryNoise` (zero X-seam or polar distortion); asymmetric passive-margin costs allow continental seeds to expand across passive shelves into adjacent ocean basins up to mid-ocean ridges (forming Earth-like composite `Mixed` plates) while keeping pure oceanic seeds from invading continents and preserving sharp trenches along active margins;
- `OceanMedialAxisScore`, broad coherent active-margin coastal sectors (`ActiveMarginRatio`), and activated inter-cratonic `PaleoSutures` act as soft boundary attractors, alongside `LandWaterTransitionPenalty`;
- each plate centroid (`ResolveInteriorCentroid`, also preserved wrap-aware across cropping in `GeneratedMapCropper`) is guaranteed to lie strictly inside its own plate domain with boundary clearance.

Rigid-body kinematics:

- on spherical worlds (`UseSphericalKinematics && WorldModelKind.Spherical`), each plate receives a geocentric 3D `EulerPole` (`AxisX`, `AxisY`, `AxisZ`, `AngularVelocity`) plus centroid `Motion` evaluated from `omega × p`; on planar worlds, 2D `Motion` vectors are solved directly (`EulerPole = null`);
- deterministic coordinate-descent optimization over plate adjacencies aligns `OceanMedialAxisScore` boundaries toward divergence (Mid-Ocean Ridges) and selected active continental slopes toward convergence (subduction), while penalizing net global lithosphere super-rotation.

Post-kinematics microplates and validation:

- microplates are carved after primary plate kinematics at triple junctions and strong convergent margins (excluding ancient craton cores), with clamped anisotropy (`aspect >= 1.1`) and host-derived perturbed Euler poles;
- `ValidateAndFixPlateDomains` merges detached fragments and invalid microplates in deterministic plate-ID order.

In `Automatic`/`Custom` world-context modes, `TectonicWorldContext` uses equal-area spherical plate seeds with 3D spherical domain warping (`BoundaryNoise`, `BoundaryNoiseScale`) and balanced geocentric `EulerPole` vectors so overlapping regional windows preserve plate identity bit-for-bit.

### 4. Tectonic Boundaries

`TectonicBoundaryGenerator` extracts directed dual boundary edges (cracks) per adjacent plate pair `(PlateA < PlateB)` and traces ordered connected polylines seamlessly across cylindrical X seams:

- physical tangents and outward normals `nAB` are smoothed along each traced polyline using an odd triangular window in physical kilometers (accounting for `cos(lat)`), eliminating 45° staircase bias;
- local relative velocity `vB - vA` is evaluated at each edge midpoint directly from plate `EulerPole`s (or planar `Motion`) and projected onto the smoothed tangent/normal to obtain `Convergence`, `Divergence`, and `Shear`;
- every divergent oceanic-oceanic boundary is classified as `MidOceanRidge` (recording `SpreadingRate`);
- oceanic-continental and oceanic-oceanic convergence becomes `OceanContinentSubduction`, `OceanOceanSubduction`, or `ObliqueSubduction`; continental convergence becomes `ContinentContinentCollision` or `Transpression`; continental divergence becomes `ContinentalRift` or `Transtension`; shear-dominated boundaries become `PureTransform`;
- oceanic crust age is estimated via trench-blocking spherical weighted Dijkstra from actual `MidOceanRidge` segments (with ocean medial-axis fallback) to resolve ocean-ocean subduction polarity (`SubductingPlate`, `OverridingPlate`, `SubductingOceanicAge`), while inward physical margin probing across continental slopes (`~820 km`) and plate-kind tie-breaking ensure pure oceanic plates subduct beneath adjacent continental/mixed margins rather than inverting polarity;
- subduction segments compute `SlabDipDegrees` (`15°..75°`) from subducting slab age and convergence rate and project a smoothed ordered `VolcanicArcPoints` axis strictly onto `OverridingPlate` at physical arc-trench distance `115 km / tan(SlabDip)`;
- isolated mode blips are smoothed along each polyline and short runs (`< MinBoundarySegmentLength`) are merged wrap-aware into adjacent segments while preserving continuous `Points` ordering.

### 5. Orogen Provinces

`OrogenProvinceGenerator` builds multi-age fold-belt provinces in physical kilometers from three geological sources without synthetic proximity cutoffs or random gap-dropping:

- **Active collisional, transpressional, and accretionary belts (`Alpine`, `0..66 Ma`):** derived from `ContinentContinentCollision`, `Transpression`, and `AccretionaryBoundary` segments. Collisional belts feature thick roots (`55..75 km`), an asymmetric high-plateau profile skewed onto the less-rigid overriding plate, low erosional exhumation (`0.05..0.25`), and discontinuous ophiolite suture slivers (`OphioliteSuture`) along the closure axis.
- **Active subduction-arc belts (`Alpine`, `0..66 Ma`, Andean/Cordilleran style):** derived from `OceanContinentSubduction` and `ObliqueSubduction` segments anchored on `VolcanicArcPoints` strictly on `OverridingPlate` (with resolution-independent physical-km coastal-shelf projection and gentle inland offset so active continental margins form inland Cordilleran chains across all grid resolutions). Belt width scales inversely with `SlabDipDegrees` (flat slabs produce broad inland Cordilleran belts; steep slabs produce narrow coastal chains) with crustal thickness `45..65 km`.
- **Ancient Wilson-cycle fold belts (`Mesozoic`, `Hercynian`, `Caledonian`, `Baikalian`, `Precambrian`):** derived from `TectonicHistory.DatedSutures` (inter-cratonic collisional sutures and accretionary belts) and preserved deep inside continental interiors regardless of modern plate-boundary distance. Ancient Paleozoic/Mesozoic sutures located within far-field compressional reach (`~260..2500 km`) of a strong modern collision can undergo `IntraplateReactivated` rejuvenation (Tian Shan / Altai style), regaining relief and crustal thickness while retaining their ancient basement age and high exhumation depth.

Erosional `ExhumationLevel` increases strictly monotonically with belt `Age` (`Alpine: 0.05..0.25`, `Mesozoic: 0.25..0.50`, `Hercynian: 0.50..0.72`, `Caledonian: 0.72..0.85`, `Baikalian: 0.85..0.95`, `Precambrian: 0.95..1.00`), while relief `Strength` decays with age unless reactivated. Rasterization writes `Influence`, `Strength`, `Axis`, `ProvinceId`, `AgeMa`, `Epoch`, `Style`, `ExhumationLevel`, and `OphioliteSuture` using 3D spherical / periodic-X physical fields, resolving overlapping belts in favor of the younger/stronger tectonic event.

### 6. Rift Provinces

`RiftProvinceGenerator` builds extensional provinces in physical kilometers directly from `CrustalArchitecture`, `PlateDomains`, `TectonicHistory`, and `TectonicBoundaries` (without depending on `CrustFields` or linearity-degradation hacks):

- **Active continental rifts and transtensional belts:** derived directly from `ContinentalRift` (`RiftProvinceKind.ContinentalRift`) and `Transtension` (`RiftProvinceKind.DiffuseExtension`) plate boundary segments crossing continental or shelf crust. En-echelon graben segment length and half-width scale physically with local pre-rift crustal thickness (`CrustalArchitecture`), with thick craton cores mildly dampening weak extension.
- **Back-arc extension (`RiftProvinceKind.BackArcExtension`):** derived from explicit `BackArcSpreading` boundary segments and from steep-slab subduction zones (`SlabDipDegrees >= 42°`) projected along smoothed away-from-trench axes behind `VolcanicArcPoints` and restricted strictly to `OverridingPlate` (avoiding deep interior cratons). Produces coherent strike-elongated thermal/subsidence troughs with weak shoulder uplift.
- **Ancient failed rift arms (`RiftProvinceKind.Aulacogen`):** derived from `TectonicHistory.Aulacogens` (`150..1200 Ma`). Preserves buried graben troughs and moderate residual heat flow while strongly decaying rift shoulder uplift with age.

Each province is decomposed into naturally offset en-echelon `RiftProvinceSegment` lenses plus optional short failed-arm splays and inter-segment transfer zones, stamped in physical kilometers (`cos(lat)`-aware) with 3D spherical / periodic-X fBm modulation into `RiftInfluence`, `RiftAxis`, `GrabenMask`, `ShoulderUpliftMask`, `HeatFlowMask`, and `BreakupMask`.

The elevation and lake-level passes consume `CrustalArchitecture`, `TectonicHistory`, `OrogenProvinces`, `RiftProvinces`, `SedimentaryBasins`, and `CrustFields` directly in physical kilometers. For lakes, `LakeLevelGenerator` builds a physical `~240 km` fault influence and strike-axis field from both plate boundaries and active intraplate rift segments, reinforced by rift-province masks and `SedimentaryBasinKind.RiftGraben` membership. Lakes above the configured tectonic threshold are classified as tectonic and receive deeper, elongated trough profiles aligned to the local fault or rift strike. Volcanism and heat-flow fields similarly contribute to volcanic/karst lake classification.

### 7. Sedimentary Basins

`SedimentaryBasinGenerator` synthesizes all seven genetic sedimentary basin classes (`SedimentaryBasinKind`) in physical kilometers with thickness scaled by `SedimentaryBasinDepthFactor`:

- **`PassiveMargin` (`2..12 km`):** thick shelf-break, upper-slope, and coastal-plain sediment prisms along margins distant from active subduction, collision, or transform boundaries, modulated by 3D spherical depocenter noise.
- **`Foreland` (`2..8 km`):** asymmetric flexural foredeeps flanking both active (`Alpine`) and ancient (`Mesozoic`, `Hercynian`, `Caledonian`, `Baikalian`, `Precambrian`) fold belts along `OrogenProvince.ForelandDirection`, peaking near the thrust front and tapering smoothly onto the craton (`RelatedOrogenId`).
- **`IntracratonicSag` (`1..5 km`):** broad, cool Paleozoic/Proterozoic syneclises (`250..1200 Ma`) restricted strictly to sediment-covered craton platforms (`IsCratonPlatform`) outside exposed crystalline shields and outside active Alpine/reactivated mountain ridges.
- **`RiftGraben` and `Aulacogen` (`3..10 km`):** narrow, deep extensional troughs linked to active `ContinentalRift`/`DiffuseExtension` and ancient `Aulacogen` rift provinces (`RelatedRiftId`).
- **`BackArc` (`2..7 km`):** high-heat-flow sedimentary basins behind subduction volcanic arcs (`BackArcExtension` provinces and submerged marginal back-arc shelves strictly on `OverridingPlate`), attenuated by terrigenous sediment supply so continental-margin back-arc seas accumulate thick fill while remote open-ocean troughs (`> 680 km` from land) stay thin pelagic crust.
- **`Intermontane` (`1..4 km`):** localized sedimentary pockets trapped inside interior saddles of broad fold belts away from sharp ridge axes (`RelatedOrogenId`).

Exposed crystalline craton shields (`IsCratonShield`) are protected from basin burial and preserve only a minimal cover veneer (`< 0.5 km`), while sharp active Alpine ridge crests remain free of sedimentary basins. Each basin cell receives a depositional age (`BasinAgeMa`) and a Lopatin-style time-temperature `ThermalMaturity` index in `[0, 1]` (`0..0.3` immature/lignite, `0.3..0.65` oil window, `0.65..0.88` gas window, `> 0.88` overmature/anthracite) derived from burial depth, tectonic geothermal gradient (plus rift/LIP heat anomalies), and basin age.

### 8. Tectonic Features

`TectonicFeatureGenerator` synthesizes discrete `TectonicFeature` records, physically classified `TectonicIsland` markers, and mutually consistent downstream scalar fields (`Uplift`, `Subsidence`, `Volcanism`, `Seismicity`, `HeatFlow`, `SedimentSupply`) without synthetic lineament duplication or pixel-stacking bias:

- explicit `TectonicFeature` records are published from authoritative layers: `Craton`, `Microplate`, boundary-derived `Ridge`/`Trench`/`Orogen`/`Rift`/`BackArcBasin`/`PassiveMargin`/`Suture`, overriding-plate `Arc` axes (`VolcanicArcPoints`), `Orogen` and ophiolite `Suture` belts, `Rift`/`BackArcBasin` provinces, `SedimentaryBasin` centers, `Hotspot` plume tracks, and `LargeIgneousProvince` centers;
- boundary signals are stamped via resolution-independent physical-kilometer max-envelope kernels so volcanism sits strictly on overriding `VolcanicArcPoints` (never inside the cold trench), trenches carry subduction subsidence/seismicity, and MORs carry ridge heat flow and volcanism;
- `OrogenProvinceMap` contributes age- and style-aware uplift, seismicity, and active-arc volcanism/heat (strong in `Alpine` and `IntraplateReactivated` belts, gently age-decayed and seismically quiet in ancient eroded belts);
- `RiftProvinceMap` contributes graben subsidence, shoulder uplift, heat flow, breakup seismicity, and extensional volcanism;
- `SedimentaryBasinMap` drives genetic basin subsidence, sediment supply, and back-arc/rift geothermal heat flow scaled by `SedimentThicknessKm`;
- `MantlePlumeTrack`s and `LargeIgneousProvinces` stamp age-decayed volcanic/thermal patches and residual flood-basalt/oceanic-plateau uplift;
- small landmasses (excluding craton-bearing major continents) are physically classified in `ClassifyIslands` by real physical proximity to `VolcanicArcPoints` (`VolcanicArc`), `MantlePlumeTrack`s / `OceanicPlateau`s (`Hotspot`), `MidOceanRidge` boundaries (`UpliftedRidge`), continental shelves bordering major continents (`ShelfArchipelago`), or isolated deep-ocean continental blocks (`Microcontinent`).

### 9. Compatibility Assembly

`TectonicPlateAssembler` builds the existing `TectonicPlateMap` view:

- copies plate-domain metadata into `TectonicPlate` records and populates `MeanOceanicAge` from the authoritative `CrustFieldMap.OceanicAgeSpan` raster;
- groups boundary segments into legacy `PlateBoundary` records;
- maps local boundary modes to legacy `PlateBoundaryKind` while preserving aggregate `BoundaryMode`;
- stores segment ids in aggregate boundaries to avoid duplicating point clouds in compact exports;
- attaches history, crust, domain, boundary, orogen-province, rift-province, sedimentary-basin, and feature layers to the final map.

## Exports

`TectonicPlateJsonWriter` supports multiple export modes:

- `Summary`: default runtime-friendly JSON. Keeps plates (including optional `EulerPole`), aggregate boundaries, boundary segment metadata (`OverridingPlate`, `SlabDipDegrees`, `SpreadingRate`), compact raster rows, compact age encodings, enriched `OrogenProvinces` metadata (`Style`, `Epoch`, `ExhumationLevel`, `PeakCrustThicknessKm`, `HasOphioliteSuture`, `IsReactivated`), `SedimentaryBasins` summaries, `Cratons`, compact `PlumeTracks` summaries (`PointCount`, `MaxAgeMa`), `LargeIgneousProvinces`, feature metadata, and islands without dense diagnostic rasters or large point-cloud duplication.
- `CompactDiagnostic`: keeps diagnostic meaning with compact JSON and no duplicated aggregate point lists. Adds quantized RLE rasters for `ProvinceKindRows`, `CrustThicknessKmRows`, `LithosphereThicknessKmRows`, `MagmatismKindRows`, `MagmatismIntensityRows`, `OphioliteIntensityRows`, orogen `EpochRows`/`StyleRows`/`ExhumationLevelRows`/`OphioliteSutureRows`/`AgeMaRows`, rift province rasters, sedimentary basin `BasinKindRows`/`SedimentThicknessKmRows`/`ThermalMaturityRows`/`BasinAgeMaRows`, boundary `VolcanicArcPoints`, and plume `TrackPoints`/`TrackAgesMa`.
- `Diagnostic`: full debug export with finer-grained age, thickness, and scalar RLE rasters plus all feature/segment points, orogen `AxisPoints` and `SuturePoints`, rift province axes/segments, and breakup masks.

Age and thickness rasters are quantized and encoded compactly in RLE format. Plate and boundary age summaries are exported as nullable numbers; unknown values are omitted instead of writing `NaN`.

## Output Map Legends

By default (`Summary` mode), the pipeline writes three base tectonic images next to `tectonic-plates.json`: `tectonic-plates`, `tectonic-crust`, and `tectonic-features`.

When detailed tectonic map export is enabled (`MapArtifactRenderOptions.ExportDetailedTectonicMaps`, CLI `--detailed-tectonic-maps` / `--tectonic-detail`, or automatically when `--tectonic-json-mode` is not `Summary` or `--debug` is set unless explicitly disabled), `tectonic-plates` adds velocity arrows and boundary-mode colors, and four additional diagnostic geological maps are written (`tectonic-provinces`, `tectonic-orogeny-age`, `tectonic-basins`, and `tectonic-magmatism-lithosphere`).

### `tectonic-plates.png`

- white: land
- blue: water
- red lines (default mode): plate boundaries
- color-coded boundaries (detailed mode): red = subduction, purple-magenta = collision/transpression/accretion, emerald-teal = mid-ocean spreading ridge, bright pink = continental rift/transtension, amber-gold = transform, sky-blue = back-arc spreading, slate-gray = passive
- dark arrows with white halo (detailed mode): plate velocity direction and relative speed emerging from each plate centroid
- black labels on pale background: plate ids

### `tectonic-crust.png`

- dark blue: oceanic crust
- sand: continental crust
- cyan/teal: shelf crust
- orange-red: arc crust
- pink: rift crust
- purple: terrane crust
- thin red lines: plate boundaries

The renderer uses a small majority filter by default so isolated single-cell crust noise does not dominate the map. Coastal-zone tint is available through options but disabled by default in the readable view.

### `tectonic-features.png`

Default mode is `Summary`.

Background:

- dark background: no visible summary-level tectonic field;
- blue tint: strong subsidence / basin influence;
- red-orange tint: strong volcanism;
- pink-purple tint: strong heat flow / rift-province influence;
- uplift and seismicity raw fields are disabled by default in summary because they carry dense line-shaped diagnostic traces. They remain available in `Diagnostic` mode or by enabling `DrawUpliftFieldInSummary` / `DrawSeismicityFieldInSummary`.

Line and marker overlays:

- cyan lines: ridges / spreading systems;
- dark lines: trenches / subduction systems;
- orange lines: volcanic arcs;
- pink/blue rift and back-arc axes plus plate-boundary overlays are hidden in summary mode; use `Diagnostic` mode to inspect `RiftAxis` and raw rift/back-arc feature traces;
- white markers or short lines: microplates;
- bright point markers: hotspots and classified island features.

Hidden from summary line rendering:

- sutures;
- orogens;
- cratons;
- passive margins;
- sedimentary basins;
- short or disconnected boundary-derived fragments.

Those layers are still present in domain data and JSON. They are hidden or converted to background/diagnostic data because drawing them directly creates unreadable line noise.

### `tectonic-provinces.png` (detailed mode)

Authoritative geological/tectonic province overview covering all 22 `TectonicProvinceKind` classes:

- dark rose/burgundy: exposed ancient crystalline craton shields (`CratonShield`);
- pale beige-rose: sediment-covered craton platforms (`CratonPlatform`);
- dark emerald green: Archean greenstone belts (`GreenstoneBelt`);
- vivid red-orange / bright orange: active Alpine collisional and Andean subduction-arc orogens;
- epoch-coded ancient fold belts: yellow-orange (`Mesozoic`), ochre-brown (`Hercynian`), violet-lilac (`Caledonian`), blue-grey (`Baikalian`), muted slate-plum (`Precambrian`);
- thin dark green/black traces: ophiolite ocean-closure sutures (`OphioliteSuture` / high `OphioliteIntensity`);
- pale yellow-green, sandy yellow, soft teal, and warm sand: `ForelandBasin`, `IntracratonicBasin`, `BackArcBasin`, and `IntermontaneBasin`;
- bright magenta / muted plum: active `ContinentalRift` and buried `Aulacogen` arms;
- dark maroon-brown: continental flood-basalt traps (`LargeIgneousProvince`);
- oceanic provinces: deep slate-blue (`OceanicAbyssal`), bright cyan (`MidOceanRidge`), deep navy (`OceanicTrench`), coral-orange (`OceanicArc`), plum-blue (`OceanicPlateau`), cerulean (`BackArcOceanic`), turquoise (`PassiveMarginShelf`).

### `tectonic-orogeny-age.png` (detailed mode)

Chronostratigraphic crust and last-orogeny age map:

- ocean floor (`0..220 Ma`): red at active mid-ocean ridges grading through orange, yellow, turquoise, and blue to deep indigo-violet at the oldest abyssal basins and trenches;
- land (`0..3600 Ma`): scarlet-orange (Alpine `0..66 Ma`) -> golden yellow (`Mesozoic`) -> olive-ochre (`Hercynian`) -> teal (`Caledonian`) -> steel-blue (`Baikalian`) -> lavender (`Precambrian` fold belts) -> dusty rose and deep wine-burgundy (`1800..3600 Ma` Archean/Paleoproterozoic craton cores);
- submerged continental shelves: same basement age scale subtly darkened toward slate-blue to preserve coastline legibility.

### `tectonic-basins.png` (detailed mode)

Genetic sedimentary basin map over a dark-neutral basement canvas (dark slate ocean, muted rose shields, dark brown fold belts):

- hue encodes `SedimentaryBasinKind`: cyan (`PassiveMargin`), lime-green (`Foreland`), golden-sand (`IntracratonicSag`), coral-magenta (`RiftGraben`), orchid-violet (`Aulacogen`), cobalt-blue (`BackArc`), tangerine (`Intermontane`);
- brightness and saturation scale with `SedimentThicknessKm` (deepest depocenters glow brightest);
- thermal maturity contour rings mark hydrocarbon windows: warm gold (`0.30..0.65` oil window), orange-red (`0.65..0.88` gas window), and pale lavender-white (`>= 0.88` overmature/anthracite).

### `tectonic-magmatism-lithosphere.png` (detailed mode)

Lithospheric thickness, magmatic associations, mantle plume tracks, and intraplate complexes:

- background graded by `LithosphereThicknessKm` from warm dark brown-slate at thin hot MORs (`10..45 km`) through dark steel-blue (`95..145 km`) to frosty pale ice-blue (`160..245+ km`) with a crisp light-cyan contour outlining thick cold cratonic keels (`>= 160 km`);
- magmatic overlays: turquoise (`MidOceanRidge`), gold (`OceanHotspot`), orange-red (`CalcAlkalineArc`), rose-crimson (`FelsicCollision`), violet-magenta (`TholeiiticRift`), rust-brown (`FloodBasaltLip`), bright lime-green (`AlkalineCarbonatite`), and electric pink-magenta (`Kimberlite`);
- overlays: golden polylines with bright square active heads trace `MantlePlumeTrack` drift; pink and lime diamonds mark `KimberliteField` and `AlkalineCarbonatiteComplex` centers.

## Known Constraints

- The model is procedural geology calibrated to Earth-like tectonics rather than a time-stepping mantle convection simulation.
- Raw `uplift` and `seismicity` rasters are useful for terrain, hazard, and mineral-deposit generation, but they are intentionally hidden from default summary feature rendering (`TectonicFeatureRenderMode.Summary`) to avoid visual clutter.
- Microplates are intentionally bounded in size and validated aggressively so degenerate or isolated 1-cell fragments are merged into adjacent plates.
- Both `CylindricalX` (global periodic X) and `OpenRectangular` (regional non-wrapping) topologies, as well as `Spherical` and `Planar` world models, are supported natively across all tectonic stages.

## Automatic world-context identity

`TectonicWorldContext` is the deterministic source for automatic world-context
generation. It is created from `MapGenerationOptions.WorldSeed`, stores stable
plate IDs, motions, hotspots, macro lineaments, and rift systems, and is
sampled using world-aligned coordinates from `WorkingDomain`. The latent
world has a fixed sampling lattice; requested width, height, crop, and local
iteration order therefore cannot change object identity or plate assignment.
The local `PlateDomainMap` and history layers are projections of that context.

The legacy MapMask adapter and the isolated world-context mode deliberately
retain the existing local simulation path and compatibility random stream.
This distinction is intentional: an isolated request is reproducible as a
standalone map, whereas an automatic request is a window into a seeded world
and should agree with a same-resolution full-world sample on overlap.
