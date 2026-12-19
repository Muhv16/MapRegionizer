# Hydrology

This document records hydrology-facing terrain semantics. The current implementation covers water-body classification, generated small lakes, lake levels, lake origin/profile metadata, lake-bed shaping, hydro-surface generation, river routing, drainage basins, river mouths, and river exports.

## Elevation Concepts

Terrain generation separates three related concepts:

- `BedElevationMeters`: ground elevation. On land this is the exposed land surface; under water this is the lake or sea floor.
- `WaterSurfaceMeters`: water level. Ocean water uses `0`, ocean-sea water uses a value below `0`, and inland lakes/seas use a value above `0`.
- `HydroSurfaceMeters`: generated routing surface for moving water. It is `BedElevationMeters` on land, `0` on ocean/ocean-sea cells, and `WaterSurfaceMeters` on inland lake/sea cells.

`HydroSurfaceMeters` is stored in `HydrologyMap`, not in `ElevationMap`, so river routing can use lake surfaces without changing the terrain/bed model.

## Water Body Classes

`ClassifyWaterBodiesStage` runs after `ExtractWaterBodiesStage` and produces `WaterBodyTopology`.

Current classes:

- `Ocean`: water connected to the outside sea or global ocean through the source mask edge. Surface is `0`.
- `OceanSea`: a very large closed sea that is not topologically connected to the ocean, or an `InlandSea`-sized body separated from the ocean by only a very small land distance. Surface is below `0`.
- `InlandLake`: a closed inland water body. Surface is above `0`.
- `InlandSea`: a large inland lake or enclosed sea. Surface is above `0`, but depth shaping uses larger, sea-like ranges.

The classifier uses raster water components from the mask, then associates them with extracted water-body polygons. Edge-connected water is `Ocean`. Closed water above `OceanSeaMinAreaRatio` is `OceanSea`. Closed water above `InlandSeaMinAreaRatio` is normally `InlandSea`, but it is promoted to `OceanSea` when it is within `OceanSeaNearOceanMaxDistanceCells` grid cells of edge-connected ocean water. The rest is `InlandLake`.

## Lake Levels

The elevation generator first builds pre-hydrology terrain and bathymetry as `BaseTerrain`. Inland water cells are treated as basin cells rather than as global sea, so they are not clamped by `MaxSeaElevationMeters`. `GenerateSmallLakesStage` may then add small generated lake cells on source land. `GenerateLakeLevelsStage` applies lake surfaces for both source-mask lakes and generated lakes, then writes the final `Elevation` plus `WaterSurfaces`.

For each inland lake, inland sea, or generated small lake:

1. Find shoreline cells: land cells adjacent to lake cells.
2. Estimate the spill point from shoreline elevations using `LakeSurfacePercentile` instead of a single minimum cell.
3. Classify the lake by location and origin.
4. Set `lakeSurface = spillElevation - margin`.
5. Lift shoreline rim cells below `lakeSurface + margin` when the inland-water mask is preserved.
6. Shape the lake bed as `lakeSurface - depth`, with depth increasing from shore toward the center according to the selected profile.

Lake location classes:

- `Mountain`: high or steep lakes in mountain belts, valleys, and rugged foothills.
- `Plain`: low-relief lowland lakes.
- `Plateau`: high basins with gentler local relief, including volcanic plateau settings.

Lake origin classes:

- `Tectonic`: lakes influenced by active boundary/fault, rift, or graben signals. These receive deeper, elongated trough profiles aligned to the local tectonic axis where available.
- `Glacial`: steep mountain lakes without dominant tectonic or volcanic signal. These receive steep-sided bowl profiles.
- `Erosional`: default lowland lakes. These are shallower and use smooth Gaussian-like profiles.
- `VolcanicKarst`: volcanic or small round karst-like basins. These use compact cone-like profiles and can be deep relative to area.

`WaterBodySurface` stores per-body lake metadata alongside the existing level fields: cell count, centroid, location, origin, profile, mean shoreline elevation, shoreline relief, tectonic influence, volcanic influence, and maximum depth. Ocean and ocean-sea records may leave lake-specific metadata unset.

## Generated Small Lakes

Generated small lakes are enabled by `ElevationGenerationOptions.GenerateSmallLakes`, which defaults to `true`. They are produced after `BaseTerrain` and before lake-level shaping. `SmallLakeCountMultiplier` scales the overall generated lake budget and placement attempts; `SmallLakeScatterMultiplier` scales the extra budget for standalone lakes scattered across separate suitable depressions; `SmallLakeSizeMultiplier` scales generated footprint area. Count and scatter multipliers default to `1`; the core footprint-size multiplier defaults to `0.25`.

The generator only considers source land cells. It looks for lowland local minima with low 5x5 relief, rejects high mountains and plateaus, avoids rough/ridged/foothill terrain, and keeps a minimum gap from oceans and existing water. Existing large inland lakes add a nearby satellite-lake bias so lowlands around user-provided lakes can gain smaller companion basins.

Placement is intentionally conservative:

- clusters are local and share a small area budget within one eligible lowland;
- solitary lakes inside an eligible lowland use larger spacing;
- scattered standalone lakes are selected from high-scoring candidates across the whole map and reserve a wider exclusion radius so they read as isolated basins rather than lake clusters;
- lake footprints are small noisy ovals;
- generated lake depth is capped by roughly `5..15%` of local relief and by the normal lake depth bounds.

Generated lakes are hydrology-only. They appear in final elevation, rendered images, `WaterSurfaces`, and `lakes.json`, but they do not alter `MapMask`, `Landmasses`, `Regions`, or `water-bodies.geojson`.

Current defaults preserve the source mask:

```text
PreserveOceanCoastline = true
PreserveInlandWaterMask = true
AllowLakeExpansion = false
AllowLakeDrainage = false
```

`AllowLakeExpansion` and `AllowLakeDrainage` remain reserved for later lake-mask edits. The current implementation keeps the mask stable and fixes small shoreline inconsistencies by lifting the rim.

## Rivers

`GenerateHydrologyStage` runs after `GenerateMaritimeZonesStage`, `GenerateLakeLevelsStage`, and `GenerateClimateWorldContextStage`, and produces `HydrologyMap`. It consumes `Elevation`, `WaterSurfaces`, `WaterBodyTopology`, `MaritimeZones`, generated lake footprints, optional tectonic layers (`CrustFields`, `SedimentaryBasins`, `OrogenProvinces`, `RiftProvinces`, `TectonicHistory` populated by the default pipeline), and climate options/boundary context (for pre-hydrology precipitation and evaporation estimates).

Internally, hydrology generation is split behind the stable `HydrologyGenerator.Generate(...)` facade. Stage implementation files live under `Terrain/Hydrology`: `HydrologyMapAssembler` prepares shared rasters and creates the final `HydrologyMap`; `LakeConnector` resolves inland lake/sea cells, climate-aware outlets, and lake routing; `PriorityFloodFlowSolver` builds a globally acyclic drainage graph and topological order using Barnes/Lindsay Priority-Flood with deterministic sub-cell jittered center distances; `FluvialErosionSolver` runs coupled implicit Braun-Willett Stream Power fluvial incision and valley-widening hillslope diffusion over a smooth domain-warped lithology/erodibility field; `BasinDelineator` owns basin classification and endorheic policies; `AlluvialTransportAnalyzer` performs a single deterministic O(N) upstream-to-downstream source-to-sink sediment and heavy-mineral placer transport pass; `RiverNetworkExtractor` coordinates `NaturalRiverNetworkSelector`, `RiverTopologyGraph`, `RiverTopologyPlanarityResolver`, `RiverSegmentExtractor`, `RiverMeanderSimulator`, and `VisibleRiverCrossingRepairer`. Shared grid math, terrain rules, render rules, and generation state live in small internal helper types so these blocks can be exercised independently without changing the public hydrology API.

The stage first builds `HydroSurfaceMeters`:

```text
land: BedElevationMeters
ocean / ocean sea: 0
inland lake / inland sea / generated lake: WaterSurfaceMeters
```

It then selects lake outlets. Each inland lake or inland sea gets a shoreline candidate list, scored by shoreline height, local outward route cost, ridge/roughness penalties, basin/pass biases, lake origin, lake size, and deterministic noise. Tectonic, glacial, and erosional lakes are more likely to drain; volcanic/karst lakes and dry-basin plain lakes are more likely to remain endorheic. Large lakes may receive many incoming rivers but still expose one main outlet.

Drainage routing and valley shaping are solved jointly by `PriorityFloodFlowSolver` and `FluvialErosionSolver`:

- Genuine dry-basin endorheic sinks (up to `MaxEndorheicBasins`, gated by `EndorheicBasinChance`) are detected on genuinely arid depressions (`aridity >= 0.34`, `physicalWetness <= 0.34`) before flooding with physical-kilometer spacing (`~450 km` separation, `~220 km` coastal buffer) and priority for natural tectonic traps (`SedimentaryBasinKind.Intermontane`, `RiftGraben`, `IntracratonicSag`, and active rift grabens). Before fluvial erosion begins, candidate lakeless dry sinks undergo an iterative Priority-Flood water-balance check (`FilterEndorheicDrySinksByWaterBalance`): any depression whose captured catchment area or arriving physical discharge exceeds arid playa/inland-delta evaporative capacity (or drains a predominantly humid watershed) naturally fills and breaches exorheically to the ocean, with a post-erosion safety verification catching any sink enlarged by fluvial stream capture. All non-sink depressions are breached cleanly in a single O(N log N) Priority-Flood pass seeded only from coastal ocean cells, closed lakes, surviving endorheic sinks, and external outflow boundaries (interior ocean cells bypass the heap).
- Sub-cell deterministic jittered center distances break D8 axis/diagonal locking without artificial straight-run penalties or A* re-routing, and Priority-Flood guarantees a cycle-free drainage graph whose pop order is an exact downstream-before-upstream topological order.
- Coupled implicit Braun-Willett Stream Power incision (`A_km2^m * S`, `m = 0.45`, normalized to physical cell area and step length in km) and downward-biased hillslope diffusion run over a tectonic bedrock erodibility field combining `CrustFields`, `SedimentaryBasins`, `RiftProvinces`, `OrogenProvinces`, and seamless 3D `TerrainNoise3D`: hard crystalline shields, greenstone belts, basaltic LIP traps, and ophiolites resist incision (`0.34–0.52`), whereas thick sedimentary basins, active rift grabens, and ancient aulacogens erode readily (`1.24–1.76+`) to form natural structural river corridors. Deep V-shaped valleys carve into mountains and highlands while flat alluvial plains receive shallow floodplain shaping.
- When `AllowRiverCarving` is enabled (the default), pure downward valley incision is written back into `ElevationMap` land elevations while preserving ocean cells, coastlines (`>= 1 m`), and lake rims/surfaces. Pre-hydrology elevation is retained on `MapGenerationContext` so regenerating hydrology is strictly idempotent.

Lakes without outlets remain terminal drainage targets unless a shallow non-inland-sea lake receives many significant inflows; in that case a forced outlet is placed on shoreline far from the inflow cluster and Priority-Flood re-solves drainage cleanly. `LakeOutletInflowForceMultiplier` scales the inflow-count threshold for this forced outlet.

Mainstem and tributary upstream traversal follows true physical drainage hierarchy (accumulated discharge primary, `upstreamDepths` tie-breaker, while preserving open-lake outflows) rather than heuristic straightness penalties. Canonical visible river paths (`RiverSegment.Cells`) are extracted directly from the planar `RiverTopologyGraph` while tracking the exact owning `RiverSegment.Id` per cell, so tributaries bind topologically to the exact river they flow into (rather than matching by geometric proximity) and terminate cleanly at their first confluence instead of duplicating the parent trunk. Source and mouth elevation metadata (`SourceElevationMeters`, `MouthElevationMeters`) are sampled from the Priority-Flood hydrologically conditioned surface (`EffectiveHeight`) so rivers remain monotonically non-increasing from source to mouth even when breaching local depressions.

Continuous render polylines (`RiverSegment.Polyline`) are then built in parent-before-child order by `RiverMeanderSimulator`:

1. Raw cell centerlines are unwrapped across cylindrical X seams, resampled uniformly, Taubin-smoothed, and gently snapped toward the carved valley floor.
2. Tributary endpoints attach directly to the exact simulated point on their parent river's polyline.
3. Howard-Knutson (1984) lateral meander migration evolves smooth, asymmetric bends using an O(1) exponential upstream curvature kernel whose wavelength scales with local discharge (`Q^0.42`) and whose local mobility is physically gated by terrain plainness, local slope, and `MeanderStrength`.
4. Valley-wall confinement, floodplain-belt limits, land-mask bounds, spatial-hash clearance against neighboring rivers, and physical oxbow neck cutoffs keep every exported polyline self-simple and free of sharp sawtooth spikes.

This cleanly separates stable drainage accounting from continuous channel geometry: `flowDirections` and `HydroSurfaceMeters` drive accumulation and basin logic, `RiverSegment.Cells` stores the planar integer channel path, and `RiverSegment.Polyline` stores the physically simulated continuous channel curve.

Local runoff and water balance are driven by a pre-hydrology climate pass (`ClimateGenerator.EstimatePreHydrologyClimate`), reusing the climate stage's wind-marched physical `Precipitation`, `Moisture`, `MeanAnnualTemperature`, and `RainShadow` fields (without river-corridor feedback):

- Wet windward mountain slopes and humid lowlands generate high surface runoff; rain shadows, continental deserts, and frozen polar interiors generate low runoff.
- Channels crossing arid regions experience resolution-invariant exponential evaporative transmission loss over physical step length in km (`BuildTransmissionRetention`, ~`1750 km` characteristic length in extreme desert), allowing small desert washes to die out naturally while large exotic rivers originating in wet highlands cross deserts consistently across grid resolutions.
- Lake outlet probability and endorheic dry-basin selection incorporate local physical wetness and aridity, so humid lakes naturally drain while arid interior basins and lakes remain endorheic.

Visible river cells are selected directly from area-weighted physical discharge ($\text{m}^3/\text{s}$) by `NaturalRiverNetworkSelector` over a compact CSR upstream adjacency graph (`UpstreamAdjacency`) using two-threshold hysteresis on Montgomery-Dietrich channel initiation:

- A primary physical discharge threshold (`sqrt(A_land_km2) * 0.115` with a coarse-grid Nyquist floor, modulated by physical slope in `m/km`, `RiverDensity`, `MajorRiverCountMultiplier`, `MountainRiverDensity`, and `TributaryDensity`) and per-landmass thresholds/quotas keyed to physical landmass `AreaKm2` keep river counts and lengths consistent across resolutions (`512×256`, `1024×512`, `2048×1024`).
- Confirmed river and tributary tips are then traced upstream along the dominant physical flow branch down to a lower headwater-continuation floor (stopping at open-lake outlets when incoming lake discharge exceeds land inflow, and tightening in hyper-arid zones), so major rivers originate naturally in uplands and watershed divides rather than abruptly mid-plain.
- Topological leaf-twig pruning then removes short Order-1 noise stubs below physical tributary/standalone length minimums (`~190 km` / `~290 km`) while preserving natural dendritic watersheds and primary `InlandSea` inflows.

The selected visible river cells are materialized as `RiverTopologyGraph` (integer cells plus one downstream cell per visible cell). `RiverTopologyPlanarityResolver` scans each 2x2 cell for opposing diagonal edges and redirects the weaker edge into the stronger edge as a confluence (avoiding cycles), ensuring a planar drainage graph.

After extraction, `RiverSegmentExtractor.FinalizeVisibleRivers` validates and normalizes the topological parent/tributary forest (eliminating any orphaned stubs or cycles via deterministic 3-color DFS, capping endorheic basins by complete root river systems, propagating basin targets from roots to tributaries, sorting `TributaryIds` from source to mouth along each parent, and computing Strahler network order, `IsMajor`, `VisibleRank`, `TributarySide`, `SourceElevationMeters`, `MouthElevationMeters`, `EstimatedWidthMeters`, and `EstimatedDepthMeters`). `RiverMeanderSimulator` then evolves the continuous `Polyline` curves in parent-before-child order, `VisibleRiverCrossingRepairer` runs as a final safety guard (with explicit cycle-prevention when converting any residual crossing into a confluence), and a final `FinalizeVisibleRivers` pass refreshes `TributarySide` against the smooth simulated curves along with elevations and channel dimensions.

Extracted `RiverSegment` records include canonical dry-land cells, a smoothed render polyline, source, segment mouth, drainage terminal, source and mouth elevations (`SourceElevationMeters`, `MouthElevationMeters`), estimated mouth channel width and mean depth (`EstimatedWidthMeters`, `EstimatedDepthMeters`), native total catchment area (`CatchmentAreaKm2`, `CatchmentCellCount`), discharge, length, mean slope (`MeanSlope` in meters per grid cell for hydraulic-geometry compatibility), target basin (`TargetKind`, `TargetId`, and `TargetMaritimeZoneId` for oceanic targets), optional `SourceLakeId` for rivers originating from a lake outlet, river kind, mouth kind, order, major flag, visible rank, parent river id, tributary side (`RiverTributarySide.Left` or `RiverTributarySide.Right` when looking downstream along the parent river), and tributary ids. `CatchmentAreaKm2` and `CatchmentCellCount` are accumulated in $O(N)$ over the planarity-resolved acyclic drainage graph using exact spherical zone-segment cell areas ($R_{\mathrm{km}}^2 \Delta\lambda |\sin\varphi_N - \sin\varphi_S|$ from `MapSpatialContext`, using `PlanetRadiusKilometers` and defaulting to `6371 km` when `PlanetRadius` is omitted; `WorldModelDescriptor.SphericalMeters(...)` is converted automatically). Catchments include all upstream land and inland lake/inland-sea surface cells (so rivers originating at open lakes include the lake and its full upstream watershed) with zero double counting across tributaries; `DrainageBasin.AreaKm2` records physical basin area in $\text{km}^2$. Channel dimensions are computed by `RiverChannelGeometryEstimator` using downstream hydraulic geometry ($W \propto Q^{0.50}$, $D \propto Q^{0.38}$) from spherically area-weighted physical discharge integrated over the full upstream watershed, modulated by Manning-style physical bed slope confinement, `RiverKind`, and `MouthKind`. `RiverSegment.Mouth` and `rivers.json.Rivers[].Mouth` are the end of the visible segment: receiving water, dry-basin endpoint, or confluence with an already extracted downstream segment. `DrainageTerminal` records the final ocean/lake/dry-basin target downstream, and `TargetMaritimeZoneId` records the most-specific `MaritimeZoneId` (`Sea`, `Gulf`, `Strait`, or `Ocean` basin) at oceanic drainage terminals (also exported on `RiverMouth` and `DrainageBasin`). Tributaries (`ParentRiverId != null`) end at river confluences rather than coastal/lake mouths, so their `MouthKind` is `null` and `HydrologyMap.Mouths` publishes only non-tributary rivers emptying directly into an ocean, lake, inland sea, or dry basin.

### Alluvial Transport, Placer Provenance, and Geological Classification

After the planarity-resolved drainage graph and physical discharge rasters are assembled, `AlluvialTransportAnalyzer` runs a single deterministic $O(N)$ upstream-to-downstream source-to-sink pass over `EffectiveDownstream`:

- **Bulk clastic transport and `AlluvialDepositionIndex` (`[0, 1]`):** Local sediment production scales with physical bed slope (`m/km`), runoff, fluvial valley incision, and tectonic denudation yield (highest on young collisional/subduction orogens, lowest on hard shields). Sediment is routed downstream against stream transport capacity ($K \cdot Q_{\mathrm{phys}}^{0.65} \cdot S_{\mathrm{m/km}}^{0.95}$); where flux exceeds capacity (piedmont fans, foreland/intermontane basins, floodplains, arid evaporative reaches, lake inflows, and coastal deltas), excess load settles over physical relaxation lengths in km while fine washload reaches coastal mouths (`MouthSedimentLoad`). A bounded same-basin lowland floodplain spread (`~42 km`) keeps valley widths consistent across resolutions without crossing drainage divides.
- **Heavy-mineral placer provenance indices (`[0, 1]`):** Three geologically sourced channels track mechanical transport, hydraulic sorting at breaks-in-slope, lake trapping, and physical-km decay:
  - `PreciousOrogenicPlacerIndex` *(Au, Pt/PGE, Cr)*: sourced from `GreenstoneBelt`, `OrogenProvinces`, `OphioliteIntensity`/`OphioliteSuture`, and volcanic-plutonic arcs (`L_decay ~ 300 km`).
  - `GraniticPlacerIndex` *(Sn, W, monazite/REE)*: sourced from exhumed collisional/granitic fold belts (`ExhumationLevel`), `FelsicCollision`/`AlkalineCarbonatite` magmatism, and `CratonShield` basement (`L_decay ~ 450 km`).
  - `DurableHeavyMineralPlacerIndex` *(diamonds, Ti–Zr ilmenite/rutile/zircon)*: sourced from `CratonShield`, `KimberliteField`/`AlkalineCarbonatiteComplex`, and ancient exhumed fold belts (`L_decay ~ 1150 km`, reaching major trunk valleys, passive-margin deltas, and coastal beaches).
- All four rasters are exposed as optional backwards-compatible diagnostic layers on `HydrologyMap` (`HasAlluvialTransportRasters`, `GetAlluvialDeposition`, `GetPreciousOrogenicPlacer`, `GetGraniticPlacer`, `GetDurableHeavyMineralPlacer`, and corresponding spans, returning `0.0` / empty spans when absent) and preserved across regional cropping in `GeneratedMapCropper`.

River and mouth classification is physically and geologically grounded:

- **River kinds (`RiverKind`):** `Endorheic` for dry-basin and closed-lake inflows (lakes with outlets receive normal river classification while retaining a lake drainage target); `Deltaic` for predominantly delta-plain coastal distributaries; `Rift` for channels aligned with real tectonic `ContinentalRift` / `Aulacogen` provinces, `RiftGraben` / `Aulacogen` sedimentary basins, or `RiftProvinces` graben/axis corridors (falling back to basin/foothill heuristics only when no tectonic layers are supplied); `Mountain` from physical channel slope (`m/km`) and mountain/highland terrain fraction; `Plain` otherwise.
- **Mouth kinds (`RiverMouthKind`):** Evaluated at the last land gauge cell and ocean/inland terminal using lower-course physical slope over the final `~220 km` (rather than whole-river mountain-to-sea slope), physical discharge ($\text{m}^3/\text{s}$), `MouthSedimentLoad`, sediment-to-discharge ratio, offshore shelf depth, latitude, and tectonic margin style (`CrustFields` / `SedimentaryBasins`). High-discharge, sediment-rich rivers with gentle lower courses on passive shelves form `Delta` or humid low-gradient `MarshDelta`; active subduction margins, high-latitude glaciated/shield coasts, steeper drowned valleys, and large clear low-sediment mouths form `Estuary`; high-sediment gentle inflows into lakes, inland seas, and dry basins form `InlandDelta`; smaller moderate coastal rivers remain `SimpleMouth`.

Current river options live in `HydrologyGenerationOptions`:

- `RiverDensity` (default `1`)
- `MountainRiverDensity` (default `0.58`)
- `MaxMountainSourcesPerCluster` (default `0`, automatic)
- `MinMountainSourceSpacing` (default `0`, automatic)
- `MajorRiverCountMultiplier`
- `LongRiverCountMultiplier`
- `TributaryDensity` (default `1`)
- `MajorRiverTributaryMultiplier`
- `LakeOutletInflowForceMultiplier`
- `EndorheicBasinChance`
- `MaxEndorheicBasins` (default `3`, caps total endorheic rivers — both dry-basin and closed-lake — to this many per map; the strongest by discharge are kept)
- `DeltaFrequency`
- `MeanderStrength`
- `LakeOutletStrictness`
- `PreserveCoastline`
- `AllowRiverCarving` (default `true`)

When `AllowRiverCarving` is `true`, fluvial valley incision from `FluvialErosionSolver` is applied to land bed elevations in `ElevationMap` (recording normalized valley incision in `ErosionMask`) without altering ocean cells, lake surfaces, `MapMask`, landmasses, regions, or coastlines. Setting `AllowRiverCarving` to `false` still runs fluvial erosion on the internal `HydroSurfaceMeters` routing field while leaving `ElevationMap` untouched.

## Lake Export

Generated artifacts include `lakes.json` when lake-surface data is available. It exports one record per inland lake or inland sea with surface elevation, spill elevation, margin, maximum depth, shoreline metrics, classification, and profile metadata.

Generated artifacts include `rivers.json` when hydrology data is available. It exports summary river statistics (including alluvial and placer aggregates `MaxAlluvialDeposition`, `ActiveAlluvialCellCount`, `MaxPreciousOrogenicPlacer`, `MaxGraniticPlacer`, `MaxDurableHeavyMineralPlacer`, and `HighPlacerCellCount` when alluvial rasters are populated), quality diagnostics, river segments, canonical cell paths, render polylines, mouths, lake outlets, and drainage basins. Diagnostic rasters can be added through `RiverJsonExportOptions.IncludeDiagnosticRasters`, which appends RLE rows for `HydroSurfaceRows`, `FlowAccumulationRows`, `DrainageBasinRows`, plus `[0, 1000]`-quantized `AlluvialDepositionRows`, `PreciousOrogenicPlacerRows`, `GraniticPlacerRows`, and `DurableHeavyMineralPlacerRows`; callers can opt out of `Cells` for a compact export, while the default river JSON includes both canonical `Cells` and visual `Polyline`.

The `RiverSegment.Polyline` is a render geometry in continuous grid-cell
coordinates: the top-left cell center is `(0.5, 0.5)` and a one-cell step is
one grid unit. It is deliberately not a second geographic representation. The
explicit `RiverJsonWriter.Write(GeneratedMap, MapOutputOptions, ...)` overload
first scales these fractional cell coordinates by `SpatialReference.UnitsPerCell`
and then applies the requested output transform. The same writer adds the full
`spatialReference` descriptor (grid dimensions, units, world model, coverage,
longitude interval, mapping, topology, canonical space, and output space) to
the transformed document; it also records the legacy compatibility profile
when one is active. The legacy overloads keep their existing grid-unit
JSON contract.

The explicit overload also supports `WebMercator3857`. It records the latitude
overflow, antimeridian, and adaptive-densification policies in
`spatialReference`; `LatitudeOverflowPolicy.Reject` is the default and
`Clip` is available for source maps that include polar rows. Projected river
paths are copied and may be split into `PolylineParts` at the antimeridian;
the first `Polyline` entry remains the first continuous part for compatibility.
No hydrology raster, canonical cell path, or source `RiverSegment.Polyline` is
modified by export.

## Regional boundary contract

`IHydrologyBoundaryContext` makes regional drainage semantics explicit. It can
provide incoming flow at a world-aligned edge cell, an external downstream
target (`Ocean`, `Lake`, `InlandSea`, or `EndorheicDryBasin`), external
elevation, and external water influence. Incoming flow is injected before
visible river selection and propagated along the stabilized local flow graph,
so it contributes to downstream accumulation rather than only to the edge
cell. External elevation and water are consulted when classifying a terminal;
they are never converted into synthetic local runoff.

`IsolatedHydrologyBoundaryContext` keeps the legacy policy: no incoming flow
and no outside target, so an open edge may be a local terminal. Automatic
world-context requests can use the deterministic table adapter or a coarse-world
provider. During the final requested-domain crop, a river with cells inside
the request is retained even when its source or drainage terminal lies
outside; only a mouth explicitly represented inside the requested domain is
published as a local mouth. This prevents a requested edge from manufacturing
a false source or mouth while still allowing rivers to enter and leave the
region.

The `Quality` block reports straight-run count and maximum run length, short-river count using a scale-dependent 5..8 cell limit, detached-river count, confluence count, mean tributaries per major river, endorheic river count, maximum alternating zig-zag run, mean curvature, sharp turns, backtrack-like turns, `CrossingRiverEdgeCount` for opposing visible diagonal D8 edges in 2x2 cells, and `PolylineCrossingCount` for remaining substantial crossings or invalid vertex touches between exported render polylines, including parent/child pairs whose child line does not terminate at the contact. It also reports per-river self-geometry diagnostics (`SelfCrossingRiverCount`, `SelfCrossingPolylineCount`, `DuplicateRiverCellCount`) and river-hierarchy integrity diagnostics (`ParentRiverCycleCount`, `InvalidParentLinkCount`, `AsymmetricTributaryLinkCount`). `Summary.EndorheicRiverCount` is the count of exported rivers whose `Kind` is `Endorheic`. Separate summary counters report lake inflow rivers, closed-lake rivers, open-lake rivers, and dry-basin rivers so closed lakes and dry basins no longer have to be inferred from one overloaded count. `Summary.MajorRiverCount` uses the exported `IsMajor` classification so tiny creeks and steep low-discharge streams do not inflate the major-river total.

`elevation-rivers.png` renders `elevation-final.png` with presentation river overlays only. River width is percentile-scaled by discharge, color reflects river kind, genuine `EndorheicDryBasin` rivers gently taper and fade into their terminal arid playa/inland delta, and debug markers for outlets or mouths are hidden unless `RiverRenderOptions.DrawDebugMarkers` is enabled. The renderer samples river polylines into anti-aliased Catmull-Rom-like curves, while preserving wrap breaks so world-edge rivers do not draw across the full image.

When detailed hydrology/climate diagnostic maps are enabled (`MapArtifactRenderOptions.ExportDetailedHydrologyAndClimateMaps`, `--detailed-hydrology-climate-maps`, `--detailed-diagnostic-maps`, `--climate-json-mode Diagnostic`, or `--debug`), artifact export also writes `hydrology-alluvial.png` via `MapImageRenderer.RenderHydrologyAlluvial` (`HydrologyAlluvialRenderOptions`), combining hillshaded terrain, warm ochre alluvial deposition, and three color-coded heavy-mineral placer channels (gold precious/orogenic, magenta granitic, cyan durable shield/heavy-mineral) beneath semi-transparent river centerlines.
