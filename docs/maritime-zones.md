# Maritime Zone Segmentation

MapRegionizer automatically segments oceanic water using a **two-level hierarchical model** derived purely from coastline geometry and generation spatial topology:

- **Layer 1 — Ocean Basins (`Oceans`):** a complete 100% partition of oceanic water at macro continental scale (ignoring smaller islands and archipelagos).
- **Layer 2 — Nested Maritime Features (`SubZones`: `Sea`, `Gulf`, `Strait`):** a partial nested overlay inside ocean basins computed on the full coastline. Wide, low-enclosure pelagic waters remain uncovered as **open ocean** belonging solely to their parent ocean basin.

## Pipeline Position

Maritime zone generation runs as an independent coastline-driven branch immediately after `ClassifyWaterBodiesStage`:

```text
Mask
 -> Landmasses
 -> WaterBodies
 -> WaterBodyTopology
     -> MaritimeZones
```

Because `GenerateMaritimeZonesStage` depends only on `Mask`, `Landmasses`, `WaterBodyTopology`, and `SpatialContext`, it executes without requiring tectonics, elevation, hydrology, or climate generation, and is not invalidated when terrain or climate options change. Inland lakes and inland seas (`WaterBodyKind.InlandLake`, `WaterBodyKind.InlandSea`) remain excluded from `MaritimeZones`.

## Algorithm Overview

Segmentation is completely deterministic (no random stream is used) and executes in four phases:

1. **Clearance & Feature Transforms (`MaritimeDistanceFieldBuilder`)**
   - Builds a **full-coastline clearance field** (ignoring only micro-islets below `MinBarrierIslandAreaRatio`) with closed coastline ring arc-length indexing and exact $O(W \cdot H)$ separable Euclidean distance transform honoring `CylindricalX` wrapping and spherical equirectangular latitude scaling ($\cos\varphi$).
   - Builds a **macro-continent clearance field** retaining only landmasses above `OceanMinContinentAreaRatio` so smaller islands and island arcs do not fragment planetary ocean basins.

2. **Layer 1 — Macro Ocean Basin Segmentation (`MaritimeOceanSegmenter`)**
   - Runs a persistence-filtered descending-clearance watershed on the macro-continent clearance field using `OceanMergeConstrictionRatio` and `OceanMinAreaRatio`.
   - Partitions 100% of oceanic water into canonical macro `Ocean` basins and builds `OceanConnections`.

3. **Layer 2 — Nested Straits, Seas, and Gulfs (`MaritimeStraitDetector` + `MaritimeBasinSegmenter`)**
   - Detects narrow opposite-shore channels on the full coastline (different barrier components, including island-channel cycles, or same-landmass constrictions exceeding `SameLandmassStraitDetourRatio`), keeping channels atomic by splitting across barrier-pair transitions, bay-mouth shoreline jumps, and 3+-way junctions, carving widened multi-strait hubs into inner seas, and filtering out dead-end fjords via an iterative 2-mouth connectivity check.
   - Runs a persistence-filtered watershed on remaining open water (`BasinMergeConstrictionRatio`, `MinBasinAreaRatio`) while preserving smaller strait-bounded inner seas connecting multiple straits, and measures angular land enclosure via sphere-traced raycasting (`EnclosureHorizonRatio`).
   - Leaves wide or open basins (`areaRatio > SeaMaxAreaRatio`, `maxClearance > SeaMaxClearanceRatio * sqrt(W*H)` unless `enclosure >= SeaHighEnclosureOverride`, or `enclosure < SeaMinEnclosure`) uncovered as **Open Ocean**.
   - Runs a smoothed local-enclosure pass inside open ocean basins (`ShelteredBayMinEnclosure`) to carve concave bays and island-sheltered marginal seas whose perimeter is predominantly bounded by land/straits rather than open ocean, leaving straight or convex coastlines uncovered.
   - Promotes interior strait hubs (connecting exclusively $\ge 2$ straits or $\ge 3$ straits) into small inner `Sea` zones bounded by narrow exit `Strait` zones.
   - Classifies surviving single-exit, single-landmass enclosed basins as `Gulf` (`areaRatio <= GulfMaxAreaRatio`, `enclosure >= GulfMinEnclosure`, with optional `ParentSeaId`), keeping multi-exit or multi-landmass basins as `Sea`.
   - Assigns every sub-zone its dominant `ParentOceanId` and `ConnectedOceanIds`, and builds the effective navigation graph `Connections`.

4. **Coastline-Synchronized Shared-Arc Vector Polygonization (`MaritimePolygonizer` + `MaritimeCoastlineClipper`)**
   - Dilates Layer 1 (`Oceans`) and Layer 2 (`SubZones` + Open Ocean) labels into a narrow coastal land collar proportional to `ShapeExtractionOptions.SimplifyTolerance` so every simplified coastline shift is covered without bleeding into inland water.
   - Vectorizes Layer 1 and Layer 2 independently in $O(W \cdot H)$ via canonical shared boundary arcs with pinned junction vertices, smoothing internal water-water boundaries (including borders where seas, gulfs, or straits meet open ocean) with `InternalBoundarySmoothingIterations` Chaikin passes (with automatic fallback if a narrow pinch would invalidate geometry).
   - Clips both layers against the canonical simplified `Landmasses` and inland-water polygons so every oceanic coastline matches `Landmasses` with zero overlap and zero gap across both layers, reassigning or pruning any disconnected cross-peninsula slivers.
   - Produces valid `Polygon` / `MultiPolygon` geometries in canonical `GridMapUnits`.

On very large maps (`max(Width, Height) > MaxAnalysisDimension`), topological analysis runs at an integer downsampled working scale and labels are propagated back to the full-resolution oceanic mask before vector polygonization.

## Domain Model

`MaritimeZoneMap` (exposed on `GeneratedMap.MaritimeZones` and `MapGenerationSession.MaritimeZones`) provides:

- **Layer 1:** `Oceans`, `OceanConnections`, `GetOceanId`, `OceanIdsSpan` (100% coverage of oceanic cells).
- **Layer 2:** `SubZones` (`Sea`, `Gulf`, `Strait`), `GetSubZoneId`, `GetSubZoneKind`, `IsOpenOcean`, `SubZoneIdsSpan`, `SubZoneKindsSpan` (partial overlay; `null` on open ocean, land, and inland water).
- **Combined / Most-Specific Convenience:** `Zones` (`Oceans` followed by `SubZones`), `Connections`, `GetZoneId`, `GetKind`, `ZoneIdsSpan`, `ZoneKindsSpan` (returns sub-zone when present, otherwise ocean basin).
- Per-zone metadata on `MaritimeZone`: `Id`, `Kind`, `ParentOceanId`, `ParentSeaId`, `ConnectedOceanIds`, `WaterBodyId`, `Shape`, `CellCount`, `AreaRatio`, `MaxClearanceCells`, `MeanEnclosure`, pole-of-inaccessibility `LabelPoint`, `WrapsCylindricalSeam`, and `NeighborIds`.

## Configuration (`MaritimeZoneGenerationOptions`)

| Option | Default | Purpose |
| --- | --- | --- |
| `OceanMinContinentAreaRatio` | `0.012` | Min landmass area share of map cells to act as a Layer 1 continental barrier. |
| `OceanMergeConstrictionRatio` | `0.72` | Saddle/peak ratio above which macro ocean basins merge. |
| `OceanMinAreaRatio` | `0.09` | Min oceanic area share for a standalone macro ocean basin. |
| `MaxStraitWidthRatio` | `0.028` | Max strait width relative to $\sqrt{W \cdot H}$. |
| `SameLandmassStraitDetourRatio` | `4.0` | Min coastline-arc/chord ratio for same-landmass straits. |
| `MinBarrierIslandAreaRatio` | `0.0010` | Micro-island filter threshold for Layer 2 (share of oceanic cells). |
| `BasinMergeConstrictionRatio` | `0.74` | Saddle/peak ratio above which Layer 2 candidate basins merge. |
| `MinBasinAreaRatio` | `0.0035` | Min standalone sea/gulf area share of oceanic water. |
| `SeaMaxAreaRatio` | `0.09` | Max oceanic area share for a marginal sea (larger basins stay open ocean). |
| `SeaMaxClearanceRatio` | `0.088` | Max peak clearance radius relative to $\sqrt{W \cdot H}$ for a sea unless highly enclosed. |
| `SeaMinEnclosure` | `0.56` | Min mean angular land enclosure for a sea or gulf. |
| `SeaHighEnclosureOverride` | `0.72` | Enclosure threshold overriding `SeaMaxClearanceRatio` for strongly enclosed seas. |
| `GulfMaxAreaRatio` | `0.045` | Max oceanic area share for a single-exit `Gulf`. |
| `GulfMinEnclosure` | `0.55` | Min mean angular land enclosure for a `Gulf`. |
| `ShelteredBayMinEnclosure` | `0.62` | Min smoothed local enclosure (`[0.5, 1]`, `1` disables) to carve concave bays and marginal seas out of open ocean. |
| `EnclosureHorizonRatio` | `0.18` | Ray horizon distance relative to $\sqrt{W \cdot H}$. |
| `MaxAnalysisDimension` | `1024` | Max working grid side for analysis (`0` = always full resolution). |
| `InternalBoundarySmoothingIterations` | `2` | Chaikin smoothing passes for internal water-water arcs. |

## Outputs

- **GeoJSON** (`maritime-zones.geojson`, `MaritimeZoneJsonWriter` / `GeoJsonMapWriter.WriteMaritimeZones`): `FeatureCollection` supporting `MapOutputOptions` (`GridMapUnits`, `GeographicLongitudeLatitude`, `WebMercator3857`) with `layer` (`OceanBasin` or `MaritimeFeature`), `parentOceanId`, `parentSeaId`, `connectedOceanIds`, `labelPoint`, `neighborIds`, `oceanConnections`, `connections`, and `spatialReference`.
- **Rendering** (`maritime-zones.png` / `.avif`, `MapImageRenderer.RenderMaritimeZones`): layered vector visualization drawing macro ocean basins as the background water layer with subtle ocean boundaries, nested seas, gulfs, and straits overlaid on top, and landmasses above.
