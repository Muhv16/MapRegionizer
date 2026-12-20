# Region Geometry Contract

`RawRegions` is the canonical output of a selected region draft source. The source is either automatic generation or an externally supplied `RegionDraft`; it is never a final `MapRegion` list supplied directly by an editor. `Regions` is the editable final region set after boundary post-processing. Both data keys obey the same geometric contract.

An editor can run the session through `Landmasses`, call `MapGenerationSession.SetRegionDraft`, and then run the normal region branch. Replacing a draft invalidates `RawRegions`, `Regions`, and `RegionRaster`, but not tectonics, elevation, hydrology, or climate. Passing `null` selects the automatic source again.

## Invariants

For every valid map state:

- every region is a non-empty valid `Polygon`;
- each positive `RegionId` is unique; automatic generation assigns ids in deterministic landmass and polygon order, so the same input, options, and seed produce the same ids and geometry, including when only the region branch is run;
- every region references exactly one existing `LandmassId`;
- for each landmass, the union of its regions equals the landmass polygon within the coordinate-precision model;
- regions for the same landmass have no material area overlap and leave no material gaps;
- an internal border is stored by both neighbouring polygons with the same endpoint coordinates in reverse order;
- every unpaired region edge lies on the corresponding landmass boundary within the coordinate-precision model; therefore the exterior coastline, islands, and interior water holes are retained;
- no region extends beyond its landmass, so water belongs to no region;
- two regions are neighbours only if their boundary intersection has non-zero length. A vertex-only touch is not adjacency.

`DistortRegionBoundariesStage` must preserve all these invariants. It changes only shared internal borders; the landmass boundary is never distorted.

## Spatial reference and canonical coordinates

Region polygons are generated, canonicalized, edited, and validated only in
the canonical `GridMapUnits` space described by `GeneratedMap.SpatialReference`.
`UnitsPerCell` is the scale from continuous cell coordinates to that space;
the deprecated `PixelSize` name is only a compatibility alias. Geographic or
projected coordinates are output concerns and must be requested through an
adapter such as `GeoJsonMapWriter` with `MapOutputOptions`; they never
participate in shared-border detection, coverage validation, or distortion.

## Coordinate precision

Landmass and region topology uses one fixed precision: six decimal places (`1e-6` map units). Reverse-coordinate comparison, directed replacement lookup, adjacency, coverage checks, and validation all use this precision.

This is a topology rule, not a display preference. It prevents differences around `1e-10` from becoming artificial gaps, unmatched shared edges, or false non-neighbours. Source coast geometry remains the authoritative clipping boundary; all comparisons against it use the same precision model. All `Core` vector boolean overlays route through `GeometryOverlayOps` rather than calling legacy NTS `OverlayOp` directly: canonical region canonicalization, editing, manual-authoring validation, and contract checks use `OverlayNG` / `UnaryUnionNG` at `1e-6` snap-rounding precision (with `OverlayNGRobust` fallback), while pre-canonicalization generation stages, shape/maritime clipping, domain cropping, and projected/geographic CRS output clipping (`CoordinateTransformer`) use floating-first `OverlayNGRobust` so clipped and unclipped faces never introduce premature mixed-precision seams before canonicalization. Code that creates or edits a polygon must use `RegionGeometryPrecision` for coordinate and topology comparisons, and must validate the completed collection with `RegionGeometryContract.Validate` (or throw through `EnsureSatisfied`). The validator is deliberately explicit rather than an unconditional pipeline pass, because union validation of a large map is an expensive editing/save-time operation.

## Drafts, canonicalization, and diagnostics

`RegionDraft` intentionally permits a missing ID, an invalid geometry, an incomplete coverage, and a temporary overlap. It is not pipeline output. `RegionCoverageCanonicalizer` is the only Core API that can turn it into `RawRegions`; error diagnostics make the result ineligible for finalization. Diagnostics have stable machine-readable codes, severity, and, where applicable, a region and landmass ID.

Canonicalization performs only deterministic, unambiguous repairs:

- snap-rounding to the shared `1e-6` grid and removal of components that collapse on that grid;
- insertion of existing endpoints and segment crossings into both sides of a shared boundary, so different segmentation of the same edge becomes one shared edge sequence;
- clipping a valid polygon to its explicitly assigned landmass when that clipping yields exactly one non-empty polygon;
- merging a microscopic face into the neighbour with the longest shared edge (with ID as the deterministic tie-breaker).

It does not guess at a material overlap, gap, an invalid/self-intersecting ring, an unknown landmass, a non-finite coordinate, or clipping that produces multiple polygons. Those conditions are error diagnostics and the caller must ask the user to resolve them. A *gap* is landmass area absent from the union of its regions beyond area tolerance; an *overlap* is pairwise region intersection above that tolerance; a *sliver* is a face at or below `max(1, perimeter) * 1e-6` square map units. A point-only contact is neither an edge nor adjacency.

## Editable topology

`RegionTopology` is the Core representation used by an editor after a draft has been canonicalized. It exposes faces, shared vertices, and edges. An edge with one incident face is a coast edge; its vertices are protected. Moving an interior topology vertex emits a new draft and changes every incident face, never just one neighbouring polygon. The draft must still return through the canonicalizer, which is where invalid moves, coverage errors, and all repair diagnostics are reported.

## Region IDs

Positive, unique IDs supplied by a draft are retained. Missing IDs are allocated in draft order using the smallest available positive integer, making manual input deterministic. Normal vertex/edge edits retain face IDs. Split and merge policies are editor operations to be added later; until then they must supply already-valid IDs in the draft. `RegionRaster` consumes the final IDs unchanged.

## Physical Sizing and Optional Terrain-Guided Partitioning

Automatic land region partitioning (`GenerateRegionsStage`) supports two sizing modes and an optional terrain/hydrology-guided algorithm while preserving exact historical defaults:

- **Legacy map-unit area sizing (default):** when `RegionGenerationOptions.TargetDiameterKm` is `null` and `TerrainGuidance.Enabled` is `false`, landmasses are partitioned with the historical `TargetArea` (in `GridMapUnits²`) Voronoi workflow.
- **Physical kilometer diameter sizing:** when `RegionGenerationOptions.TargetDiameterKm` is specified (`> 0`), the target physical area is computed from the equal-area circle diameter $A_{\text{target}} = \frac{\pi}{4} D_{\text{km}}^2$ using `PhysicalGridMetrics` (`Spherical` latitude-weighted `AreaKm2` across `Equirectangular` and `WebMercator` grids, or conventional planar kilometer scaling). Both continuous Voronoi and terrain-guided partitioning respect this physical target, keeping region sizes consistent across latitudes.
- **Optional terrain- and river-guided partitioning (`RegionGenerationOptions.TerrainGuidance`):**
  - Disabled by default (`Enabled = false`), keeping full and regions-only default runs identical.
  - Uses `IConditionalDependencyStage` with `RegionTerrainDependencyMode.UseIfAvailable` by default: if `Elevation` and/or `Hydrology` are already populated and clean in `MapGenerationContext` (such as during `RunFull()`), `GenerateRegionsStage` consumes them; on regions-only runs or stripped pipelines without terrain stages, it never forces terrain generation and falls back cleanly to geometry-only partitioning with an informational `terrain-guidance-unavailable` diagnostic. Setting `DependencyMode = EnsureIfRegistered` auto-runs registered `Elevation`/`Hydrology` producers before regions while still falling back safely when no terrain producer exists in the pipeline. Whenever `TerrainGuidance.Enabled` is `true`, invalidating `Elevation` or `Hydrology` marks `RegionDraft` and downstream region data dirty.
  - Builds per-landmass physical edge-crossing barriers from final simulated `HydrologyMap.Rivers` polylines (`RiverWeight`, `MinRiverOrder`, `MajorRiversOnly`, applied strictly to inter-cell edges rather than river pixels), plain/foothill-to-mountain transitions (`MountainTransitionWeight`), mountain crests attenuated at passes (`RidgeWeight`), drainage-basin divides (`WatershedWeight`), and resolution-independent 3D organic noise (`OrganicNoiseStrength`).
  - Places area-weighted blue-noise seeds away from barriers, runs multi-source physical-kilometer cost-weighted Dijkstra (with optional `RelaxationIterations`), merges undersized faces and narrow (< 3-cell wide) sliver strips before vectorization (preferring non-river borders and crossing minor tributaries before major rivers), removes 1-cell boundary spikes/river orphans, polygonizes shared arcs once via `SharedArcGridPolygonizer`, locks river-following sub-arcs directly to `RiverSegment.Polyline` (`IsRiverLocked`, never Chaikin-smoothed) while applying `BoundarySmoothingIterations` only to land sub-arcs between pinned junctions and river anchor points, performs per-arc graduated smoothing fallback (Chaikin → gentle Laplacian → raw) on localized validation conflicts instead of reverting entire polygons to 90° staircases, and clips to `Landmass.Shape` while enforcing one valid `Polygon` per region.
  - If the raster grid is too coarse for the requested `TargetDiameterKm` (`< 1.5` base cells across), emits a `region-resolution-too-coarse` warning and falls back to continuous physical-km Voronoi partitioning.

## Boundary distortion safety

`DistortRegionBoundariesStage` accepts only canonical `RawRegions`. It validates the candidate result for every landmass with the same geometry contract used by drafts. `MaxOffset` is a strict upper bound on the distance an inserted boundary point can move (optionally specified in physical kilometers via `MaxOffsetKm`); a value of `0` preserves raw geometry exactly.

Two algorithms are available via `BoundaryDistortionOptions.Algorithm`:

- `Legacy` (default): historical per-segment curving with landmass-level deterministic reduction (`distortion-reduced`) and fallback (`distortion-reverted`).
- `Organic`: maximal shared-arc multi-octave perpendicular curving with adaptive offset capping for small micro-regions and per-arc topology fallback so a narrow peninsula never forces reverting an entire continent.

When `PreserveTerrainAlignedBorders` is `true` (default) and `RegionDraft` was generated with active terrain guidance, `DistortRegionBoundariesStage` preserves the already organic, river- and mountain-aligned boundaries rather than pulling them off natural features. The final `Regions` collection is always validated before it is exposed to rasterization or export.

## Portable editable GeoJSON

`RegionDraftGeoJson` is the portable, versioned authoring format; `regions.geojson` remains the unchanged final-output format. The document is a GeoJSON `FeatureCollection` with extension members `schemaVersion`, `spatialReference`, `bounds`, `maskFingerprint`, `landmassFingerprint`, and `applyBoundaryDistortion`. Each feature keeps `regionId`, `landmassId`, `origin`, geometry, and optional `name` and string `metadata`.

New documents use schema `2.0`. `spatialReference` is the complete canonical
generation descriptor: world model (including optional planet radius), grid
mapping, edge topology, geographic coverage, grid dimensions, `unitsPerCell`,
canonical coordinate space (`GridMapUnits`), projected-cell policy, and the
historical `LegacyCompatibilityProfile` when one applies. `projectionMode` may
still be emitted as an optional hint for older tools, but it is not part of the
v2 identity. Output coordinate choices are likewise absent from draft
compatibility: geographic and Web Mercator exports are views of the same
canonical draft.

The reader retains schema `1.0` compatibility. A v1 document still requires
its historical `projectionMode`, bounds/pixel size, logical source-mask
fingerprint, and landmass-geometry fingerprint. It is materialized through the
corresponding `LegacyCompatibilityProfile` (`Flat` and `Regional` keep their
historical cylindrical/full-coverage behavior) and can be rewritten as v2 via
`RegionDraftGeoJson.Write`. A failed compatibility check stops the import
before the draft is applied; transferring edits to a changed coastline is
deliberately a later explicit operation.

## Desktop editor

The desktop App opens manual editing in a separate large `RegionEditorWindow`, keeping the main generation workspace available behind it. The editor operates on `RegionTopology`/`RegionDraft`, not independent neighbouring polygons. A split uses two points as a direction: the editor extends that line and derives the actual cut from its intersections with the selected region boundary, so neither click has to land on the boundary. After the first point, the provisional line follows the cursor. Merge is deliberately two-step: select the retained region, press **Merge**, then select its neighbouring target. The editor also provides face rename, shared-vertex move, shared-edge vertex insertion, delete-with-reassignment to the first deterministic neighbour, undo/redo, structured diagnostics, optional distortion preview, and independent draft save/load.

There are two entry points in the Regions settings:

- **Open region editor** starts from automatic canonical `RawRegions`; the user may choose whether the completed draft will be distorted.
- **Edit visible result** starts from current final `Regions`, marks them `GeneratedAndEdited`, and forces distortion off, preventing a second pass over a user-confirmed outline.

Automatic region settings (`Seed`, target area/diameter in km, point multiplier, area limits, and terrain-guidance options) invalidate the automatic `RegionDraft` source, rather than only its canonical `RawRegions` result. The region generator and boundary-distortion stages use independent deterministic random streams, so running just the region branch produces the same automatic regions as a fresh map run with the same mask, options, and seed when terrain guidance is disabled. A draft applied from the editor remains the active source until the user selects **Return to automatic regions**; while it is active, automatic region settings do not overwrite the confirmed edit.

A background image is an editor-only visual layer. Its visibility, lock, opacity, scale, offset, and rotation are editor state and never alter the mask, landmasses, or portable draft document. Saving a draft also writes a `<draft>.editor.json` sidecar with these values and a relative background-image path when possible. When any landmass receives a `distortion-reverted` warning, the desktop App shows that the distortion settings are too strong and provides an expandable list of the affected landmasses.

## Validation

The Core test suite covers a deterministic map with a water hole and a separate island both before and after distortion. It verifies the full contract, deterministic ids/geometry for a fixed seed, the disabled-distortion path, and the point-touch adjacency rule.
