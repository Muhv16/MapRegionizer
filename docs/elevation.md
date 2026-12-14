# Elevation Generation

This document describes the first terrain-generation stage. The model is designed for strategy-game worlds: it favors readable, useful landforms over physical simulation, while keeping an earth-like relationship between tectonics, coastlines, mountains, shelves, and ocean basins.

## Pipeline Position

Elevation is generated as a standalone raster layer after tectonic feature fields:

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
 -> BaseTerrain
 -> GeneratedLakes
 -> Elevation
 -> WaterSurfaces
 -> Hydrology
```

`BaseTerrain` is the pre-hydrology terrain raster. `GenerateSmallLakesStage` can add small terrain-derived lake cells on top of this raster without changing the source mask, landmasses, or regions. `GenerateLakeLevelsStage` then turns base terrain plus user and generated lakes into final `Elevation` by applying local water surfaces, shoreline rim fixes, and lake-bed shaping. Final `Elevation` does not modify the land/water mask. By default, land cells stay above ocean sea level, ocean cells stay at or below sea level, and inland water cells receive a local water surface above sea level with a bed below that surface. `GenerateHydrologyStage` then builds a separate `HydrologyMap` with `HydroSurfaceMeters`, flow routing, drainage basins, and visible rivers. River and climate stages should depend on final terrain, water-surface data, and hydrology rasters, not on rendered terrain images. See [hydrology.md](hydrology.md) for lake-level and river-routing semantics.

All elevation and lake neighborhood/distance calculations consume the
generation `MapSpatialContext` topology. The default topology is cylindrical
only along X, matching the legacy raster algorithms; an explicitly regional
open topology does not infer a seam from longitude or from output format.
Canonical terrain and geometry remain in GridMapUnits, where
`UnitsPerCell` replaces the old `PixelSize` terminology.

## Domain Model

`ElevationMap` stores raster data with the same width and height as `MapMask`.

Main field:

- `ElevationMeters`: compatible final bed-height field in meters relative to sea level. On land it is exposed land elevation; under water it is the bed/bathymetry.
- `BedElevationMeters`: explicit ground elevation. This currently matches `ElevationMeters` and exists so future hydrology does not have to infer whether a water cell stores bed or surface.
- `WaterSurfaceMeters`: water level for water cells. Ocean is `0`, `OceanSea` is below `0`, and inland lakes/seas are above `0`. Land cells have no water surface.
- `WaterSurfaces`: per-water-body surface records. Inland lake/sea records include lake location, origin, profile, depth, centroid, shoreline relief, and tectonic/volcanic influence metadata.
- `HydrologyMap.HydroSurfaceMeters`: post-lake routing surface. It uses bed elevation on land, `0` for oceanic water, and water surface elevation for inland lakes and seas. It is intentionally outside `ElevationMap`.

Diagnostic fields:

- `BaseElevationMeters`: broad land/ocean shape derived from mask distance, shelf context, crust type, and coastal zone.
- `TectonicElevationMeters`: uplift, subsidence, ridge, rift, volcanic, passive-margin, and collision contribution.
- `Roughness`: local detail amplitude in `[0, 1]`.
- `ErosionMask`: final smoothing blend used by the erosion pass.
- `TerrainClass`: derived terrain class for rendering and future hydrology/climate use.
- `MountainPassPotential`: likelihood that a mountain-axis cell should behave as a pass or weak section rather than a wall.
- `RidgeContinuity`: strength and continuity of the skeletal mountain ridge network.
- `FoothillInfluence`: broad lower-relief belt around major orogens and massifs.
- `BasinInfluence`: broad low-relief basin signal used for plains, sedimentary basins, and dry basins.

`ElevationZoneKind` is a derived classification for exports and rendering:

- `DeepOcean` (`<= -2200 m`)
- `ShelfSea` (`-2200 m` to `0 m`)
- `CoastalLowland` (`0 m` to `180 m`)
- `Lowland` (`180 m` to `700 m`)
- `Highland` (`700 m` to `1800 m`)
- `Mountain` (`1800 m` to `4600 m`)
- `IceCapCandidate` (`>= 4600 m`)

The zone is not the source of truth. It is derived from final elevation.

`TerrainClassKind` is a more detailed derived terrain class. It is used by the default renderer and should be preferred by future river, erosion, and climate stages when they need lowland semantics:

- `Ocean`
- `ShelfSea`
- `DeepChannel`
- `ShallowBank`
- `AbyssalBasin`
- `SubmarineRidge`
- `Trench`
- `StraitDepth`
- `InlandSeaDepth`
- `Beach`
- `CoastalPlain`
- `AlluvialPlain`
- `InteriorLowland`
- `SedimentaryBasin`
- `DryBasin`
- `DeltaCandidate`
- `DesertPlateauCandidate`
- `Highland`
- `Mountain`

## Options

Elevation is configured through `ElevationGenerationOptions`.

- `ReliefScale`: global height multiplier.
- `Mountaininess`: scales collision, uplift, and mountain-building effects.
- `Erosion`: smoothing strength. Higher values soften broad terrain while preserving major ridges.
- `Roughness`: local noise/detail strength.
- `SeaDepthScale`: bathymetry multiplier.
- `ShelfWidthFactor`: terrain-specific shelf width scale.
- `VolcanismInfluence`: strength of volcanic islands, arcs, and seamount-like uplift.
- `SmallIslandReliefFactor`: relief multiplier for classified small islands. Default value reduces excessive volcanic and ridge relief on very small islands while allowing larger island landmasses to keep stronger mountains. Values near `1` also relax the small-island relief ceiling; lower values make the ceiling stricter.
- `RiftInfluence`: strength of rift valleys and back-arc lowering.
- `PlateauInfluence`: prominence multiplier for high orogenic and flood-basalt trap plateaus (default `1.0`).
- `AncientOrogenReliefFactor`: relief multiplier for eroded pre-Alpine ancient fold belts (default `1.0`).
- `GenerateSmallLakes`: enables small terrain-derived lakes after `BaseTerrain` generation. Enabled by default.
- `SmallLakeCountMultiplier`: scales the number of generated small lakes. `1` keeps default density; `0` suppresses generated lakes while leaving the stage available.
- `SmallLakeScatterMultiplier`: scales the extra budget for scattered standalone small lakes. `1` keeps default scatter density; `0` keeps clustered generation but disables the global standalone pass.
- `SmallLakeSizeMultiplier`: scales generated small-lake footprint area. `1` keeps default sizes; values above `1` make generated lakes larger.
- `PreserveMaskCoastline`: legacy compatibility option retained for existing callers; new terrain constraints are controlled by the more specific options below.
- `PreserveOceanCoastline`: keeps source land above ocean sea level and ocean water below sea level.
- `PreserveInlandWaterMask`: keeps source inland lakes and seas as water bodies.
- `AllowLakeExpansion`: reserved for later hydrology; current defaults keep lake masks stable.
- `AllowLakeDrainage`: reserved for later hydrology; current defaults keep lake masks stable.
- `MaxElevationMeters`: upper clamp for final terrain.
- `MinOceanDepthMeters`: lower clamp for final bathymetry (default `-9000` m to accommodate deep subduction trenches).
- `MinLandElevationMeters`: minimum final height for land when coastline preservation is enabled.
- `MaxSeaElevationMeters`: maximum final height for oceanic water when coastline preservation is enabled.
- `LakeSurfacePercentile`: shoreline elevation percentile used as the stable spill-point estimate.
- `MinLakeSurfaceMarginMeters` / `MaxLakeSurfaceMarginMeters`: margin subtracted from spill elevation.
- `MinLakeDepthMeters`, `MaxLakeDepthMeters`, `MaxRiftLakeDepthMeters`, `MaxInlandSeaDepthMeters`: lake and inland-sea depth bounds.
- `MountainLakeElevationMeters`, `PlateauLakeElevationMeters`, `MountainLakeReliefMeters`: thresholds used to classify lake location as mountain, plateau, or plain.
- `LakeTectonicFaultThreshold`, `LakeVolcanicInfluenceThreshold`, `PlainLakeKarstChance`: origin-classification controls for tectonic, volcanic/karst, glacial, and erosional lakes.
- `LakeDepthRandomnessMin` / `LakeDepthRandomnessMax`: deterministic per-lake depth variation around the profile's base depth.
- `LargeLakeDepressionMinCellCount`: minimum cell count for adding multiple local bottom depressions to large lakes.

## Generation Algorithm

Internally, base terrain generation is now orchestrated by the stable `ElevationGenerator.Generate(...)` facade. The facade does not own the terrain algorithm directly; it prepares an `ElevationInput` context, builds tectonic, coastal, mountain, and basin fields, composes raw terrain, applies erosion and constraints, classifies terrain, then creates the `BaseTerrain` `ElevationMap`. This keeps the public contract and pipeline position stable while allowing the elevation stage to be maintained as smaller focused classes.

The base-terrain workflow is:

```text
ElevationInput.Prepare
 -> TectonicFieldBuilder.Build
 -> CoastalFieldBuilder.Build
 -> IsostaticBaseFieldBuilder.Build
 -> OrogenReliefBuilder.Build
 -> MountainFieldBuilder.Build
 -> ExtensionalAndIntraplateBuilder.Build
 -> BasinFieldBuilder.Build
 -> ElevationComposer.Compose
 -> ErosionPass.Apply
 -> TerrainClassifier.Classify
 -> ElevationMapFactory.CreateBaseTerrain
```

`ElevationInput` owns shared dimensions, options, spatial/topology references, physical spatial metrics (`TerrainSpatialMetrics`), 3D spherical/planar procedural noise (`TerrainNoise3D`), tectonic architecture/history/basin layers (`CrustalArchitecture`, `TectonicHistory`, `SedimentaryBasins`), distance fields (in cells and kilometers), physical-km land enclosure, shelf width, and plate-domain lookup. `TectonicFieldBuilder` builds oceanic/passive boundary context and auxiliary feature rasters. `CoastalFieldBuilder` derives physical passive/active shelf width scales in kilometers. `IsostaticBaseFieldBuilder` synthesizes the physical isostatic continental base and continuous ocean bathymetry directly from crustal/lithospheric thickness, sedimentary basins, mantle plumes, large igneous provinces, oceanic crust age, mid-ocean ridges, subduction trenches, and volcanic arcs. `OrogenReliefBuilder` sculpts resolution-independent multi-age, style-aware mountain relief, high orogenic plateaus (Tibet / Altiplano), anisotropic fold-and-thrust ridges, transverse passes, foothills, and continental volcanic-arc cones directly from `OrogenProvinceMap` and `VolcanicArcPoints`. `MountainFieldBuilder` assembles canonical `RidgeContinuity`, `MountainPassPotential`, and `FoothillInfluence` rasters from `OrogenReliefFields`. `ExtensionalAndIntraplateBuilder` constructs physical-kilometer continental rift swells, asymmetric border-fault shoulders, deep graben valleys, Basin-and-Range horst-and-graben extension, buried aulacogen troughs, crystalline shield and Archean greenstone-belt micro-sculpting, active continental plume volcanic edifices, and flood-basalt escarpment protection. `BasinFieldBuilder` builds the authoritative `BasinInfluence` raster and per-kind basin leveling fields directly from `SedimentaryBasins`. `ElevationComposer` combines the isostatic base, orogenic relief, plateau floors, extensional/intraplate contributions, seam-free 3D procedural detail, soft high-altitude summit compression, kind-aware sedimentary basin shaping, residual bathymetric micro-structure, and physical-km island profiles. `ErosionPass` applies resolution-independent physical-kilometer diffusion (protecting orogenic crests, volcanic cones, rift border-fault escarpments, LIP rims, trenches, mid-ocean ridges, and oceanic arcs) and enforces coastline constraints without artificial interior-lowland lifting. `TerrainClassifier` assigns geological `TerrainClassKind` values directly from `CrustFields.ProvinceKind`, `SedimentaryBasins`, physical-km distances, and `TerrainNoise3D`. `ElevationMapFactory` creates the `BaseTerrain` map with bed elevation equal to terrain elevation and no water surfaces.

Lake-level shaping is intentionally not part of this base-terrain workflow. `GenerateSmallLakesStage` still runs after `BaseTerrain`, and `LakeLevelGenerator` inside `GenerateLakeLevelsStage` applies local water surfaces, shoreline rim fixes, and lake-bed shaping for both source water bodies and generated lakes.

### 1. Isostatic Base Shape and Ocean Bathymetry

`IsostaticBaseFieldBuilder` builds `BaseElevationMeters` using resolution-independent physical kilometer distances and seam-free 3D spherical/planar procedural noise (`TerrainNoise3D`):

- **Continental land base:** flexurally smoothed Airy isostasy from `CrustFields.CrustThicknessKm` (`T_ref = 36.5 km`, `h_ref = 235 m`, with concave root response above `46.5 km` so thickened Alpine roots form natural mountain pedestals and flexural coastal/enclosure attenuation above `42 km` so narrow peninsulas and strait islands cannot support unrealistic Himalayan roots) combined with Pratt lithospheric buoyancy from `LithosphereThicknessKm` (cold cratonic keels compensate thickened craton crust; hot thinned lithosphere adds buoyancy), `SedimentaryBasins` load adjustment (lowering `IntracratonicSag`, `Foreland`, `PassiveMargin`, and `Aulacogen` basins while preserving high `Intermontane` basin elevation), exposed `CratonShield` domes and rolling uplands, broad continental macro-watershed swells, young `PlumeTracks` thermal swells, and flat-topped stepped `ContinentalFloodBasalt` LIP trap plateaus (scaled by `PlateauInfluence`). A positive multiplicative coastal taper (using cell-center physical shoreline distance) transitions smoothly from shoreline height (`~16..38 m` on wide passive margins, `~38..100 m` on steep active margins) up to inland equilibrium so passive margins form natural coastal lowlands without collapsing into `1 m` beach rings.
- **Inland water:** uses land-like continental equilibrium during the base terrain pass and is shaped into a lake or inland-sea bed after local water surfaces are computed.
- **Oceanic bathymetry:** Parsons-Sclater / Stein-Stein thermal cooling from `CrustFields.OceanicAge` (`-2550 m` at `0 Ma` ridge crests cooling smoothly to `-5100..-5800 m` on old abyssal plains), spreading-rate-dependent mid-ocean ridge axial morphology (slow-spreading flanked axial rift valley vs. fast-spreading dome), deep asymmetric subduction trenches (`-5800..-8800 m` driven by `SubductingOceanicAge` and `Convergence`, deepest along the axis and `SubductingPlate` with a subtle seaward outer flexural rise), broad submarine volcanic arc ridges along `VolcanicArcPoints`, lobate flat-topped `OceanicPlateau` LIP rises (`-1650..-520 m`), age-progressive oceanic `PlumeTracks` seamount/guyot chains, and continuous domain-warped continental shelves (`-15..-210 m`, wider on passive margins and narrower on active margins, scaled by `ShelfWidthFactor`) descending along a smooth sigmoidal continental slope without discrete `CoastalZoneKind` rings. Semi-enclosed seas are softly shallowed using physical-km `LandEnclosure` while preserving active trenches.

### 2. Multi-Age Orogenic Relief and Tectonic Contribution

`OrogenReliefBuilder` builds mountain relief directly from each `OrogenProvince` (`Epoch`, `Style`, `Activity`, `ExhumationLevel`, `PeakCrustThicknessKm`, `OverridingPlate`, `ForelandDirection`, `IsReactivated`, `AxisPoints`) and continental `VolcanicArcPoints` using physical-kilometer distances (replacing legacy pixel boundary stamping and removing the old `<= 0.42` `RidgeContinuity` cap):

- **Epoch & style height hierarchy:** `Alpine Collisional` (Himalayan/Alpine crests ~`3600..7800 m` with soft glacial-buzzsaw/gravitational summit compression above `6100 m` to prevent flat `8500 m` clipping), `Alpine SubductionArc` (Andean/Cordilleran crests ~`3200..6500 m` plus spaced stratovolcanic cones along `VolcanicArcPoints`), `Alpine Transpressional` (en-echelon strike-slip ranges ~`2200..4800 m`), `IntraplateReactivated` (block-faulted Tian Shan / Altai horst-and-graben chains ~`2400..5200 m`), `Mesozoic` (`1400..3100 m`), `Hercynian` (Ural/Appalachian ridge-and-valley folds `900..2100 m`), `Caledonian` (broad Scandes/Highlands massifs `700..1650 m`), and `Baikalian`/`Precambrian` (`450..1050 m`). Pre-Alpine relief scales cleanly with `AncientOrogenReliefFactor`.
- **Curvilinear anisotropic structural fabric & coastal/strait axial plunge:** each province splits its `AxisPoints` into contiguous land-only runs across open-water straits/bays, builds local smoothed tangents, `ForelandDirection`-oriented normals, and arclength coordinates `(alongStrikeKm, signedCrossKm)` via bounded multi-source physical Dijkstra. Belts plunge smoothly in physical kilometers when approaching straits or coastlines (`~155 km` for subduction arcs, `~250 km` for collisional belts), and shoreline damping uses cell-center physical distance (`DistanceToWaterKm - 0.5 * stepKm`) with style-aware rise widths (`~115 km` for steep Andean `SubductionArc` coasts, `~125 km` for `Transpressional`, `~205 km` for `Alpine Collisional`) so active coasts still climb sharply without vertical beach cliffs or knife-sliced walls across straits. Cross-sections combine `TerrainNoise3D.AnisotropicFoldFabric` (parallel thrust ridges and longitudinal valleys) with 3D `DomainWarpedRidged` branching transverse spurs, lateral domain warping, and epoch-dependent along-strike massif segmentation (breaking ancient craton-rim sutures into natural ranges and eroded lowlands).
- **High orogenic plateaus:** wide `Alpine Collisional` belts with thick overriding crust (`CrustThicknessKm >= 54 km`) raise Tibet-style hinterland plateaus (`~2750..4200 m`) on the overriding side opposite `ForelandDirection`; shallow-slab `Alpine SubductionArc` belts raise Altiplano-style inland plateaus (`~2650..3850 m`), both scaled by `PlateauInfluence` without clipping taller marginal crests, and strictly gated to continental interiors by physical shoreline distance (`~120..280 km` collisional, `~95..230 km` subduction) and `LandEnclosure` so high plateaus never terminate directly on a coastline or narrow strait.
- **Natural passes, foothills, and crest protection:** irregular 3D `DomainWarpedFbm` transverse saddles carve realistic `35..48%` passes (`MountainPassPotential`), wide piedmont skirts populate `FoothillInfluence`, `RidgeContinuity` honestly spans all epochs for `Hydrology`, `Climate`, and `TerrainClassifier`, and `RidgeProtection` shields sharp crests and volcanic cones during `ErosionPass`.
- **Extensional rifts, shields, greenstone belts, and active plume edifices (`ExtensionalAndIntraplateBuilder`):**
  - `ContinentalRift`: broad asthenospheric thermal swell (`~+300..+650 m`), high asymmetric flexural footwall shoulders (steep inner border-fault scarp + gentle outer dip slope with alternating master-fault polarity across en-echelon segments, rising `~+650..+1550 m` above surrounding plains), and deep flat-floored en-echelon graben valleys (`-450..-1150 m` relative to the swell, guarded above the minimum land clamp to host elongated rift lakes and rivers);
  - `DiffuseExtension` (Basin & Range style): thermally uplifted extended plateau sculpted with strike-aligned `AnisotropicFoldFabric` horst ranges and intermontane graben valleys;
  - Continental `BackArcExtension` depressions and buried ancient `Aulacogen` troughs (`-70..-200 m` river corridors);
  - Exposed `CratonShield` crystalline hummocky micro-relief and resistant Archean `GreenstoneBelts` bedrock ridges;
  - Active continental `PlumeTracks` shield-volcano/caldera edifices and perimeter escarpment protection for rift border faults and stepped flood-basalt LIP tablelands. All rift amplitudes scale cleanly with `RiftInfluence`.

### 3. Authoritative Sedimentary Basins and Lowlands

`BasinFieldBuilder` reads `SedimentaryBasins` (`SedimentThicknessKm`, `BasinKind`, `BasinAgeMa`) directly (with a physical-km fallback only when `SedimentaryBasins` is absent) and computes a land-masked, physically feathered (`sigma ≈ 65 km`) `BasinInfluence` raster in `[0, 1]` that preserves narrow graben, aulacogen, and intermontane cores while fading edges smoothly across continental terrain.

`ElevationComposer.ApplySedimentaryBasins` shapes each genetic basin kind distinctly instead of flattening every basin to sea level:

- `PassiveMargin`: gently seaward-sloping coastal plains (`~20..190 m`) with reduced roughness;
- `Foreland`: flat flexural trough plains (`~100..350 m`) rising smoothly into piedmont aprons along foothill toes while sparing active mountain crests;
- `IntracratonicSag`: broad low-roughness cratonic lowlands (`~95..320 m`), clearly lower and smoother than exposed shields and surrounding platforms;
- `Aulacogen` and continental `BackArc`: smooth river-corridor lowlands;
- `RiftGraben`: preserves full extensional graben depression depth while lightly planing valley-floor roughness;
- `Intermontane`: levels trapped fold-belt depressions relative to the local physical-km smoothed mountain floor (`~500..2800 m` depending on host belt height) with sharply reduced roughness, forming high intermontane valleys and endorheic basin floors without ever dragging them down to lowland heights.

### 4. Resolution-Independent Island Profiles

Small landmasses use `TectonicIsland` classification coupled with physical `CrustalArchitecture.LandComponents` (`AreaKm2` and component ownership so island profiles never bleed onto neighboring continents) and physical-kilometer distances / `TerrainNoise3D`:

- `VolcanicArc`: stratovolcanic cones and axial ridges damped where continental `OrogenReliefBuilder` already raised a tall volcanic arc;
- `ShelfArchipelago`: low rolling coastal topography (sparing crossing fold belts) with continuous domain-warped shallow shoal banks off shore rather than hard circular discs;
- `Microcontinent`: organic domain-warped interior highlands and escarpments;
- `UpliftedRidge`: elongated strike-aligned axial ridges;
- `Hotspot`: shield-volcano peaks with an age-graded volcanic chain profile.

Island relief scales with `SmallIslandReliefFactor` blended smoothly as physical equivalent radius grows (`AreaKm2`-derived `islandSize`), preserving the soft small-island relief ceiling with local peak allowances consistently across grid resolutions.

### 5. Geological Terrain & Bathymetric Classification

`TerrainClassifier` classifies both land and ocean cells using physical-kilometer distances (`DistanceToLandKm`, `DistanceToWaterKm`, physical-km `LandEnclosure`), authoritative `CrustFields.ProvinceKind`, `CrustFields.OceanicAge`, `SedimentaryBasins` (`BasinKind`), and seam-free `TerrainNoise3D` (shared identically between `ElevationGenerator` and `LakeLevelGenerator`):

- **Land classes:**
  - `Beach`: strictly narrow low shoreline fringe (`< 42 m` immediately bordering water);
  - `DeltaCandidate` and `CoastalPlain`: low-lying passive-margin/aulacogen mouths (`< 125 m`) and coastal plains (`< 210 m`) within physical coastal belts;
  - `SedimentaryBasin`: `IntracratonicSag`, `Foreland`, `BackArc`, low `RiftGraben`, and inner `PassiveMargin` plains;
  - `AlluvialPlain`: piedmont foreland aprons and buried `Aulacogen` river corridors;
  - `DryBasin`: elevated `Intermontane` depressions, high active `RiftGraben` floors, and arid interior basins;
  - `DesertPlateauCandidate`: broad interior tablelands and continental `LargeIgneousProvince` flood-basalt plateaus (`780..2350 m`);
  - `Highland`: crystalline shields (`CratonShield`, `GreenstoneBelt`), ancient fold belts, foothills, rift shoulders, and elevated uplands (`>= 650 m`, or `>= 460 m` on upland provinces);
  - `Mountain`: pronounced fold-belt and alpine ranges (`>= 1800..2350 m`, or `>= 1150 m` where `RidgeContinuity >= 0.48`);
  - `InteriorLowland`: remaining craton platforms and gentle continental plains.
- **Oceanic bathymetry classes:**
  - `Trench`: `OceanicTrench` provinces and extreme depths (`< -5700 m`);
  - `SubmarineRidge`: `MidOceanRidge` spreading crests and submerged `OceanicArc` ridges;
  - `ShallowBank`: `OceanicPlateau` basaltic rises and shallow continental shelf banks;
  - `InlandSeaDepth` and `StraitDepth`: enclosed epicontinental seas and narrow inter-continental marine passages driven by physical-km `LandEnclosure`;
  - `DeepChannel`: `BackArcOceanic` troughs and submarine rift corridors (no synthetic random open-ocean blobs);
  - `ShelfSea`: continental shelves and upper slopes (`> -550 m` or shelf/passive-margin coastal zones);
  - `AbyssalBasin`: old deep abyssal ocean basins (`< -4650 m` or `OceanicAge > 105 Ma`);
  - `Ocean`: remaining mid-depth ocean floor and continental slope.

### 6. Generated Small Lakes

After `BaseTerrain` is available, the small-lake stage scans source land cells for low, flat local minima. Candidate cells must be local 3x3 depressions, have low 5x5 relief, avoid mountain/high-plateau terrain, and stay away from steep roughness, ridge, foothill, ocean, and existing-water edges. Existing inland lakes add a moderate satellite-lake influence in nearby lowlands, so small lakes can appear as compact companions around larger user-provided water bodies.

The stage groups eligible lowlands, then places a conservative mix of clusters, solitary lakes inside those lowlands, and standalone scattered lakes chosen from high-scoring candidates across the whole map. Cluster placement uses a coarse local grid-like selection and a shared area budget; local solitary lakes use larger spacing; scattered lakes reserve an even wider exclusion radius so they read as isolated basins. `SmallLakeCountMultiplier` scales body budgets and placement attempts, `SmallLakeScatterMultiplier` scales the standalone scatter pass, and `SmallLakeSizeMultiplier` scales footprint area budgets. Each generated lake receives a small oval, lightly noisy footprint and a local depth cap based on roughly `5..15%` of nearby relief, bounded by normal lake depth options. Generated lakes are hydrology-only: they contribute water surfaces, bed shaping, rendering, and `lakes.json`, but do not cut holes into exported landmass or region geometry.

### 7. Lake Levels

After the main terrain and ocean bathymetry passes, `LakeLevelGenerator` computes local water surfaces using `WaterBodyTopology`, `TerrainSpatialMetrics`, `SedimentaryBasins`, `RiftProvinces`, and `TerrainNoise3D` (removing legacy pixel boundary stamping and grid-size-dependent fault radii). The shoreline ring is all land adjacent to a lake; the spill point is estimated from the configured shoreline percentile, and the surface is set slightly below it. With the default preservation settings, shoreline cells below the rim are lifted to keep the original mask stable instead of expanding or draining the lake.

Before bed shaping, each user-provided inland lake/sea and generated small lake is measured in physical kilometers and square kilometers (`AreaKm2`, latitude-weighted covariance axes, physical fault corridor `~240 km` from both plate boundaries and active intraplate rift segments, and `RiftGraben` basin membership) and classified by location and origin:

- tectonic lakes become deep elongated troughs, preferentially aligned to local boundary or continental rift strike;
- glacial lakes become steep mountain bowls;
- erosional lakes become shallow lowland basins with Gaussian-like depth distribution;
- volcanic/karst lakes become compact cone-like basins and can be deep for their size.

Maximum depth is derived from physical area, origin, shoreline relief, tectonic/volcanic influence, and a deterministic `0.8..1.2` default depth coefficient. Lake-bed shaping uses physical-kilometer weighted shore distances and seam-free 3D noise; generated small lakes additionally clamp maximum depth to their local relief-derived cap. Large lakes can receive several local depressions so the bottom is not a single perfect basin. `InlandSea` bodies use broader sea-like depth ranges while still keeping a positive surface. Finally, `TerrainClassifier.ClassifyTerrain` reclassifies terrain using the identical physical-km rules and shared elevation seed.

### 8. Procedural Detail

Seam-free 3D spherical / periodic-2D physical-wavelength multi-octave noise (`TerrainNoise3D`) adds zero-mean local terrain variation without external dependencies or antimeridian seams. Noise amplitude is controlled by `Roughness`, local tectonic activity, crust type, LIP/trench roughness cues, and physical distance from the coastline, with coastal downward damping so low coastal plains are not pulled to the minimum land clamp. Ocean noise is lower than land noise and scales with `SeaDepthScale` so underwater relief remains cohesive.

### 9. Physical Diffusion Smoothing and Constraints

`ErosionPass` applies resolution-independent explicit 9-point physical-kilometer Laplacian diffusion (targeting constant physical smoothing lengths of `~48 km` on unprotected land and `~58 km` on unprotected abyssal ocean floor at default `Erosion = 0.35`, with per-row spherical `StepXKm`/`StepYKm` weights and CFL-bounded pass counts). Zero-flux Neumann boundary conditions keep land and water strictly separated across coastlines. Structural protection masks (`OrogenReliefFields.RidgeProtection`, `ExtensionalAndIntraplateFields.EscarpmentProtection`, plus oceanic trench, mid-ocean ridge, volcanic arc, and plateau-rim guards) preserve mountain ridges, volcanic cones, rift border-fault shoulders, flood-basalt escarpments, trenches, and spreading crests. Because the isostatic land base and positive coastal taper prevent coastal clamping artifacts directly, the legacy artificial interior-lowland lift is no longer used. The final pass clamps heights and, by default, re-enforces ocean coastline constraints without forcing inland lakes below zero.

## Exports and Rendering

`ElevationJsonWriter` writes compact run-length encoded rows. Summary export includes final elevation rows, derived zone rows, and terrain-class rows. Diagnostic export also includes bed elevation, water-surface elevation, base elevation, tectonic elevation, roughness, erosion mask, mountain-pass potential, ridge continuity, foothill influence, and basin influence rows. `LakeJsonWriter` writes `lakes.json`, a readable per-lake metadata export with classification, profile, surface, spill, margin, and maximum depth. `RiverJsonWriter` writes `rivers.json`, and `MapImageRenderer.RenderElevationRivers` writes `elevation-rivers.png`.

`MapImageRenderer.RenderElevation` renders a continuous hypsometric PNG with resolution-independent 3x3 Horn (Sobel) directional hillshading computed in physical meters per kilometer from `MapSpatialReference` (wrapping seamlessly across X on cylindrical topologies and clamping across coastlines to prevent false shoreline shadows). Both `ElevationMapRenderer` and `ClimateMapRenderer` share this physical hillshade. Ocean hillshade (`OceanHillshadeStrength = 0.13`) gently highlights mid-ocean ridges, trenches, plateaus, and seamount chains without overpowering continents (`HillshadeStrength = 0.46`). Ocean depth uses a six-stop bathymetric gradient (`0..-70..-220..-1400..-3400..-5800..-9000 m`) with a restrained coastal-blue shelf (`ShallowWaterColor = (66, 128, 162)`, `ShelfWaterColor = (38, 94, 138)`, `DeepWaterColor = (15, 48, 96)`, `TrenchColor = (8, 26, 64)`) down to `DeepOceanDepthMeters = -9000 m` so continental shelves integrate naturally with the ocean without a bright neon halo; inland lake depth adds a subtle per-lake depth tint normalized against that lake's maximum depth. Final land color is driven primarily by the smooth hypsometric elevation ramp (`0..150..450..900..1600..2600..3600..5350 m`, with `SnowElevationMeters = 4600 m` so snowfields crown genuine high alpine summits without washing out mid-elevation ranges) lightly tinted (`10..24%`) by derived `TerrainClassKind` for geological nuance without hard class borders. `ElevationRenderOptions.Mode` can switch the renderer to diagnostic modes. `elevation-rivers.png` is a presentation overlay: it draws generated dry-cell river paths as anti-aliased smoothed curves and extends visible segments only to their receiving water or confluence. Hydrology uses terrain class, basin influence, roughness, pass potential, and ridge continuity to route denser, less-linear river networks, but it still does not edit `ElevationMap`.

### `elevation.png`

Default legend:

- deep indigo / dark blue: oceanic trenches (`-5800..-9000 m`) and old abyssal ocean basins (`-3400..-5800 m`);
- medium ocean blue: lower slope, mid-ocean ridges, and volcanic arcs (`-1400..-3400 m`);
- muted coastal blue: shallow nearshore waters (`0..-70 m`), continental shelf (`-70..-220 m`), oceanic plateaus, and upper slope (`-220..-1400 m`);
- pale warm green: `Beach` (`< 42 m` immediately along shorelines);
- fresh green to rich lowland green: `CoastalPlain`, `DeltaCandidate`, `AlluvialPlain`, `SedimentaryBasin`, and `InteriorLowland` (`0..450 m`);
- olive-ochre: `Highland` terrain, crystalline shields, foothills, and ancient fold belts (`450..900 m`);
- warm sandy ochre to sienna: upper uplands, rift shoulders, trap plateaus, and ancient/Mesozoic ranges (`900..1600 m`);
- mountain brown to alpine slate rock: `Mountain` ranges (`1600..3600 m`);
- near-white: high alpine snow peaks, fading in smoothly above `~3600 m` and reaching full snow cover above `~4600..5350 m`;
- lighting: resolution-independent NW 3x3 Horn hillshade, stronger on land and subtle underwater.

Very low land is intentionally rendered as pale green rather than sand so players do not read ordinary lowlands as deserts. Moderate interior highlands are kept greenish in the default render. Brown and ochre tones are reserved for dry basins, desert plateau candidates, upper highlands, and ridge-driven mountains so ordinary playable continents do not read as continuous mountain country while major relief still remains visible.

Plate boundaries are not drawn by default on the elevation map. They can be enabled with `ElevationRenderOptions.DrawPlateBoundaries` for debugging.

The Avalonia app writes:

```text
elevation.png
elevation-final.png
elevation-base.png
elevation-tectonic.png
elevation-roughness.png
elevation-erosion.png
elevation-terrain-zones.png
elevation-mountain.png
elevation-basin.png
elevation-rivers.png
elevation.json
lakes.json
rivers.json
```

next to the existing region, tectonic, crust, and feature outputs.

Debug maps:

- `elevation-final.png`: default playable terrain view.
- `elevation-base.png`: mask/coast/crust-derived base shape.
- `elevation-tectonic.png`: tectonic contribution, with uplift and subsidence separated by color.
- `elevation-roughness.png`: final roughness field.
- `elevation-erosion.png`: smoothing blend used during erosion.
- `elevation-terrain-zones.png`: discrete `TerrainClassKind` colors.
- `elevation-mountain.png`: ridge continuity, foothills, and pass potential.
- `elevation-basin.png`: broad basin influence.
- `elevation-rivers.png`: final elevation with generated rivers drawn as smoothed presentation curves. Outlet and mouth markers are debug-only and are not drawn on the default presentation render.

## Known Constraints

- `BaseTerrain` smoothing (`ErosionPass`) is diffusive smoothing rather than hydraulic erosion; fluvial valley carving is applied during `GenerateHydrologyStage` when `HydrologyGenerationOptions.AllowRiverCarving` is enabled (the default), carving land valleys while preserving ocean coastlines and lake rims.
- Elevation preserves the mask by default, so generated terrain will not create new seas or land bridges.
- Below-zero water is no longer synonymous with all water. Only oceanic water is globally constrained below sea level; inland lakes and seas use local positive water surfaces.
- Diagnostic fields are generation aids. Climate and river stages should primarily use final elevation plus selected tectonic fields where needed.
