# Maritime Zone Segmentation

MapRegionizer automatically segments oceanic water into named structural categories—**Oceans**, **Seas**, **Gulfs**, and **Straits**—purely from coastline geometry and generation spatial topology.

## Pipeline Position

Maritime zone generation runs as an independent coastline-driven branch immediately after `ClassifyWaterBodiesStage`:

```text
Mask
 -> Landmasses
 -> WaterBodies
 -> WaterBodyTopology
     -> MaritimeZones
```

Because `GenerateMaritimeZonesStage` depends only on `Mask`, `WaterBodyTopology`, and `SpatialContext`, it executes without requiring tectonics, elevation, hydrology, or climate generation, and is not invalidated when terrain or climate options change. Inland lakes and inland seas (`WaterBodyKind.InlandLake`, `WaterBodyKind.InlandSea`) remain excluded from `MaritimeZones`.

## Algorithm Overview

Segmentation is completely deterministic (no random stream is used) and operates in four phases:

1. **Clearance & Feature Transform (`MaritimeDistanceFieldBuilder`)**
   - Labels 4-connected barrier components (land plus enclosed inland water) and filters out micro-islets below `MinBarrierIslandAreaRatio` for macro-scale clearance computation only.
   - Traces closed coastline rings to assign $O(1)$ shoreline arc positions for same-landmass detour checks.
   - Computes an exact $O(W \cdot H)$ separable Euclidean distance transform (clearance radius $D(p)$) and nearest-barrier feature transform, honoring `CylindricalX` horizontal wrapping and spherical equirectangular latitude scaling ($\cos\varphi$).

2. **Opposite-Shore Strait Detection (`MaritimeStraitDetector`)**
   - Identifies medial-axis water cells where $2 \cdot D(p) \le W_{\text{straitMax}}$ and two neighboring nearest-shore vectors form an opposite-shore angle ($\ge 105^\circ$).
   - Accepts pairs on different barrier components (catching both inter-basin straits and island-channel cycles) as well as same-landmass pairs whose coastline arc-to-chord detour ratio exceeds `SameLandmassStraitDetourRatio`.
   - Sweeps shore-to-shore cross-sections from local throat minima and filters out dead-end narrow fjords using a 2-mouth open-water connectivity test.

3. **Persistence-Filtered Watershed & Classification (`MaritimeBasinSegmenter`)**
   - Runs a descending-clearance persistence watershed over remaining open oceanic water, merging lobes whose saddle-to-peak constriction ratio exceeds `BasinMergeConstrictionRatio` or whose area falls below `MinBasinAreaRatio`.
   - Estimates angular land enclosure via sphere-traced raycasting on $D(p)$ up to `EnclosureHorizonRatio`.
   - Builds the canonical maritime adjacency graph (`Connections`) and classifies non-strait basins into:
     - `Ocean`: large area share (`>= OceanMinAreaRatio`), wide clearance (`>= OceanMinClearanceRatio`), and open horizon (`<= OceanMaxEnclosure`);
     - `Gulf`: enclosed single-exit basin (`externalBasinDegree <= 1`, `areaRatio <= GulfMaxAreaRatio`, `meanEnclosure >= GulfMinEnclosure`);
     - `Sea`: all other semi-enclosed or inter-connected maritime basins.

4. **Shared-Arc Vector Polygonization (`MaritimePolygonizer`)**
   - Extracts canonical topological boundary arcs on the full-resolution grid so adjacent maritime zones share identical internal borders with pinned junction vertices.
   - Optionally smooths shared internal water-water arcs (`InternalBoundarySmoothingIterations` Chaikin passes with automatic fallback if a narrow pinch invalidates geometry) while keeping coastline arcs aligned with the source coastline.
   - Produces valid `Polygon` / `MultiPolygon` geometries in canonical `GridMapUnits` (cylindrical-wrapping oceans keep a single `MaritimeZoneId` with `WrapsCylindricalSeam = true`).

On very large maps (`max(Width, Height) > MaxAnalysisDimension`), topological analysis runs at an integer downsampled working scale and labels are propagated back to the full-resolution oceanic mask before vector polygonization.

## Domain Model

`MaritimeZoneMap` (exposed on `GeneratedMap.MaritimeZones` and `MapGenerationSession.MaritimeZones`) provides:

- O(1) raster lookup (`GetZoneId`, `GetKind`, `ZoneIdsSpan`, `ZoneKindsSpan`);
- `Zones` (`IReadOnlyList<MaritimeZone>`): canonical `MaritimeZoneId`, `MaritimeZoneKind` (`Ocean`, `Sea`, `Gulf`, `Strait`), dominant parent `WaterBodyId`, vector `Shape` (`Polygon` or `MultiPolygon`), `CellCount`, `AreaRatio`, `MaxClearanceCells`, `MeanEnclosure`, pole-of-inaccessibility `LabelPoint`, `WrapsCylindricalSeam`, and sorted `NeighborIds`;
- `Connections` (`IReadOnlyList<MaritimeZoneConnection>`): undirected adjacency edges with `BoundaryKind` (`OpenBoundary` or `StraitPassage`), `ThroatWidthCells`, and `WrapsCylindricalSeam`.

## Configuration (`MaritimeZoneGenerationOptions`)

| Option | Default | Purpose |
| --- | --- | --- |
| `MaxStraitWidthRatio` | `0.042` | Max strait width relative to $\sqrt{W \cdot H}$. |
| `SameLandmassStraitDetourRatio` | `4.0` | Min coastline-arc/chord ratio for same-landmass straits. |
| `StraitGrowthWidthMultiplier` | `1.55` | Max channel widening when growing a strait from its narrowest throat. |
| `MinBarrierIslandAreaRatio` | `0.0004` | Micro-island filter threshold (share of oceanic cells). |
| `BasinMergeConstrictionRatio` | `0.74` | Saddle/peak ratio above which adjacent basins merge. |
| `MinBasinAreaRatio` | `0.0035` | Min standalone sea/gulf area share of oceanic water. |
| `OceanMinAreaRatio` | `0.10` | Min oceanic area share for `Ocean`. |
| `OceanMinClearanceRatio` | `0.075` | Min peak clearance radius relative to $\sqrt{W \cdot H}$ for `Ocean`. |
| `OceanMaxEnclosure` | `0.56` | Max mean angular land enclosure for `Ocean`. |
| `GulfMaxAreaRatio` | `0.065` | Max oceanic area share for single-exit `Gulf`. |
| `GulfMinEnclosure` | `0.45` | Min mean angular land enclosure for `Gulf`. |
| `EnclosureHorizonRatio` | `0.18` | Ray horizon distance relative to $\sqrt{W \cdot H}$. |
| `MaxAnalysisDimension` | `1024` | Max working grid side for analysis (`0` = always full resolution). |
| `InternalBoundarySmoothingIterations` | `2` | Chaikin smoothing passes for shared internal water-water arcs. |

## Outputs

- **GeoJSON** (`maritime-zones.geojson`, `MaritimeZoneJsonWriter` / `GeoJsonMapWriter.WriteMaritimeZones`): `FeatureCollection` supporting `MapOutputOptions` (`GridMapUnits`, `GeographicLongitudeLatitude`, `WebMercator3857`) with per-zone properties, transformed `labelPoint`, top-level `connections`, and `spatialReference`.
- **Rendering** (`maritime-zones.png` / `.avif`, `MapImageRenderer.RenderMaritimeZones`): color-coded vector visualization distinguishing oceans, seas, gulfs, straits, inland water, and landmasses.
