# Agent Generation Pipeline

Use `MapRegionizer.Cli` when an AI agent or script needs to generate map artifacts without opening the Avalonia UI.

## Generate Artifacts

```powershell
dotnet run --project src\MapRegionizer.Cli -- generate `
  --mask artifacts\test-source\s1.png `
  --out artifacts\agent-run `
  --seed 42
```

The output directory contains:

```text
result.png
tectonic-plates.png
tectonic-crust.png
tectonic-features.png
tectonic-provinces.png (when detailed tectonic maps are enabled)
tectonic-orogeny-age.png (when detailed tectonic maps are enabled)
tectonic-basins.png (when detailed tectonic maps are enabled)
tectonic-magmatism-lithosphere.png (when detailed tectonic maps are enabled)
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
hydrology-alluvial.png (when detailed hydrology/climate diagnostic maps are enabled)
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
regions.geojson
region-draft.geojson (when requested)
landmasses.geojson
water-bodies.geojson
maritime-zones.png
maritime-zones.geojson
map-package.json
tectonic-plates.json
elevation.json
lakes.json
rivers.json
summary.json
```

`lakes.json` records inland lake and inland-sea classification, profile, surface, spill, margin, shoreline metrics, tectonic/volcanic influence, and maximum depth. `rivers.json` records river summaries, visible river segments, lake outlets, mouths, and drainage basins. `summary.json` records the input mask, generation options, output paths, entity counts, calibrated elevation range (typically `-9000..8500 m` across deep oceanic trenches and alpine peaks), and river statistics. `map-package.json` is the portable geometry package described in [`map-package.md`](map-package.md). Prefer setting `--seed` for agent checks so repeated runs are comparable. Elevation-specific options such as `MinOceanDepthMeters` (default `-9000`), `PlateauInfluence` (default `1.0`), and `AncientOrogenReliefFactor` (default `1.0`) can be configured via `--config <json>` under `Elevation`.

## Editable region drafts

Export the generated canonical layout to the versioned editable format:

```powershell
dotnet run --project src\MapRegionizer.Cli -- generate `
  --mask samples\mask\small-continent.png --out artifacts\draft-export `
  --seed 42 --write-region-draft artifacts\draft-export\region-draft.geojson
```

Import it in a compatible session. The draft's stored distortion setting is used unless overridden explicitly:

```powershell
dotnet run --project src\MapRegionizer.Cli -- generate `
  --mask samples\mask\small-continent.png --out artifacts\draft-import `
  --seed 42 --region-draft artifacts\draft-export\region-draft.geojson `
  --region-distortion false
```

Import checks the canonical spatial descriptor (world model, coverage, grid
mapping, topology, dimensions, and units), mask fingerprint, and landmass
fingerprint before applying the draft. `region-draft.geojson` is written as
schema `2.0`; the reader still accepts schema `1.0` and derives its historical
`LegacyCompatibilityProfile` before a subsequent write migrates it. Output
coordinate choices are not part of this identity. `regions.geojson` remains
the final compatibility export; `region-draft.geojson` is for saving and
re-editing.

## Verification

Run the repository verification script from the repository root. It configures the local .NET CLI home and uses the SDK pinned in `global.json`, so agents do not need to reconstruct the command sequence or environment variables.

```powershell
./scripts/verify.ps1
```

The default and `-Full` modes restore, verify formatting, build, test, generate the deterministic sample (`seed 42`), and validate its `summary.json`.

```powershell
./scripts/verify.ps1 -Fast        # restore, format, build, test
./scripts/verify.ps1 -Full        # complete verification (the default)
./scripts/verify.ps1 -Generation  # generate and validate only
```

`.dotnet-home` is a local tool/runtime cache and should not be committed.

## Local NuGet Packages

Pack the five library projects (`Core`, `GeoJson`, `Rendering`, `Rendering.ImageSharp`, and `Runner`) with an auto-incrementing prerelease suffix into `artifacts/packages`:

```powershell
./scripts/pack-local.ps1                         # e.g. 0.2.0-dev.2 (Debug, reads VersionPrefix from Directory.Build.props)
./scripts/pack-local.ps1 -Label local            # custom prerelease label (0.2.0-local.N)
./scripts/pack-local.ps1 -KeepLast 3             # prune older prerelease packages for the same prefix/label
./scripts/pack-local.ps1 -Zip                    # also update artifacts/packages/packages.zip
./scripts/pack-local.ps1 -Stable                 # pack release version without suffix (Release, e.g. 0.2.0)
./scripts/pack-local.ps1 -Configuration Release  # explicit build configuration override
./scripts/pack-local.ps1 -OutputDir ..\feed      # write directly to another local NuGet feed folder
```

The next suffix number is computed as `max(state, outputDir, nugetCaches) + 1`, where `state` is persisted in `artifacts/packages/.pack-state.json` and NuGet global caches are inspected to avoid stale-cache collisions even after cleaning `artifacts/packages`. Using the dot-separated SemVer 2.0 format (`0.2.0-dev.N`) allows consumer projects to reference `Version="0.2.0-dev.*"` and pull the newest local build on `dotnet restore`.

## Useful Options

```text
--mask, --input, -m <path>       Source mask image (required)
--out, --output, -o <directory>  Output artifact directory (required)
--config <json>                  Load MapGenerationRunOptions JSON before CLI overrides
--seed <int>                     Deterministic generation seed
--pixel-size <number>            Pixel size in map units. Default: 1
--units-per-cell <number>        Canonical GridMapUnits scale (new spatial mode)
--world-model spherical|planar
--coverage global|regional       Geographic extent kind
--grid-mapping equirectangular|web-mercator
--topology open|cylindrical      World edge semantics
--world-context isolated|automatic|custom  World/boundary context policy
--generation-mode legacy|automatic|isolated|custom  Obsolete compatibility alias
--world-mask <path>              World-aligned mask for Automatic/Custom context
--requested-origin-x <int>       World-grid X origin of the selected mask
--requested-origin-y <int>       World-grid Y origin of the selected mask
--working-halo <int>              Extra cells requested around the selected mask
--west <degrees> --east <degrees>
--south <degrees> --north <degrees>  Regional extent; west/east may cross 180°
--output-coordinates grid|geographic|web-mercator
--output-latitude-overflow reject|clip
--output-antimeridian auto|unwrap|split
--target-area <uint>
--target-diameter-km <number>            # optional target mean region diameter in km (overrides --target-area)
--points-multiplier <number>
--min-area-ratio <number>
--max-area-ratio <number>
--region-terrain-guidance <bool>         # default false; align borders to rivers and mountain transitions
--region-terrain-dependency <mode>       # UseIfAvailable (default) or EnsureIfRegistered
--region-river-weight <number>           # default 1
--region-min-river-order <int>           # default 1
--region-major-rivers-only <bool>        # default false
--region-snap-rivers <bool>              # default true
--region-mountain-weight <number>        # default 0.85
--region-ridge-weight <number>           # default 0.5
--region-watershed-weight <number>       # default 0.15
--region-organic-noise <0..1>            # default 0.25
--region-relaxation <0..5>               # default 1
--region-boundary-smoothing <0..4>       # default 2
--simplify-tolerance <number>
--boundary-algorithm Legacy|Organic      # default Legacy
--boundary-detail <number>
--max-offset <number>
--max-offset-km <number>                 # optional boundary max offset in km (overrides --max-offset)
--min-line-length-to-curve <number>
--preserve-terrain-borders <bool>        # default true
--projection equirectangular-world|flat|regional
--maritime-ocean-min-continent-area-ratio <number>
--maritime-ocean-merge-ratio <0..1>
--maritime-ocean-min-area-ratio <number>
--maritime-max-strait-width-ratio <number>
--maritime-strait-detour-ratio <number>
--maritime-basin-merge-ratio <0..1>
--maritime-min-basin-area-ratio <number>
--maritime-sea-max-area-ratio <number>
--maritime-sea-min-enclosure <0..1>
--maritime-gulf-max-area-ratio <number>
--maritime-sheltered-bay-min-enclosure <0.5..1>
--maritime-max-analysis-dimension <int>
--plate-count <int>
--hotspot-count <int>
--tectonic-profile EarthLike|YoungActive|AncientCratonic|Custom  # default EarthLike
--tectonic-spherical-kinematics <bool>   # default true
--tectonic-craton-coverage <0..1>        # default 0.55
--tectonic-shield-ratio <0..1>           # default 0.35
--tectonic-fold-belt-density <number>    # default 1
--tectonic-basin-depth <number>          # default 1
--tectonic-lip-count <int>               # default automatic
--detailed-tectonic-maps [bool]          # alias --tectonic-detail; auto-on when --tectonic-json-mode != Summary or --debug
--detailed-hydrology-climate-maps [bool] # alias --detailed-climate-maps; auto-on when --climate-json-mode Diagnostic or --debug
--detailed-diagnostic-maps [bool]        # alias --detailed-maps; toggles both detailed tectonic and hydrology/climate diagnostic maps
--generate-small-lakes <bool>
--small-lake-count-multiplier <number>
--small-lake-scatter-multiplier <number>
--small-lake-size-multiplier <number>
--river-density <number>                 # default 1
--mountain-river-density <number>        # default 0.58
--max-mountain-sources-per-cluster <int> # default 0, automatic
--min-mountain-source-spacing <int>      # default 0, automatic
--major-river-count-multiplier <number>
--long-river-count-multiplier <number>
--tributary-density <number>             # default 1
--major-river-tributary-multiplier <number>
--lake-outlet-inflow-force-multiplier <number>
--endorheic-basin-chance <0..1>
--max-endorheic-basins <int>             # default 3
--delta-frequency <number>
--meander-strength <0..1>
--lake-outlet-strictness <0..1>
--preserve-river-coastline <bool>
--allow-river-carving <bool>
--climate-polar-latitude-margin <0..1>   # default 0.05
--climate-equator-temperature <celsius>  # default 28
--climate-pole-cooling <celsius>         # default 55
--climate-lapse-rate <celsius/meter>     # default 0.0045
--tectonic-json-mode Summary|CompactDiagnostic|Diagnostic
--elevation-json-mode Summary|Diagnostic
--climate-json-mode Summary|Diagnostic
--image-format Png|Avif                  # default Png
--avif-quality <0..100>                  # default 80 (lossy AVIF)
--avif-lossless <bool>                   # default false
--debug                          # print per-stage & per-phase memory diagnostics (stderr)
```

## Debug Memory Diagnostics

Pass `--debug` to print per-stage and per-phase managed-heap and working-set deltas to stderr:

```powershell
dotnet run --project src\MapRegionizer.Cli -- generate `
  --mask artifacts\test-source\s1.png `
  --out artifacts\agent-run `
  --seed 42 `
  --debug
```

Output (stderr):

```
[MEM] baseline             |      +0,0M managed,     +0,0M WS  | total:    0,1M /   17,7M
[MEM] load mask            |      +3,1M managed,    +15,7M WS  | total:    3,2M /   35,1M
[MEM] Stage  1/18: extractLandmasses              |      +0,2M managed,    +13,7M WS  | total:    3,3M /   49,7M
...
[MEM] Stage  5/18: generateCrustFields            |     +32,8M managed,    +41,9M WS  | total:   41,2M /  129,4M
...
[MEM] Stage 11/18: generateElevation              |     +69,5M managed,   +389,0M WS  | total:  206,3M /  569,3M
[MEM] Stage 13/18: generateLakeLevels             |     +69,5M managed,    +27,4M WS  | total:  279,0M /  596,7M
[MEM] Stage 14/18: generateHydrology              |     +43,7M managed,   +358,4M WS  | total:  322,7M /  955,2M
[MEM] Stage 15/18: generateClimate                |    +114,1M managed,    +25,2M WS  | total:  436,7M /  980,4M
...
[MEM] generation           |    +363,7M managed,   +685,1M WS  | total:  366,8M /  720,1M
[MEM] artifacts            |     +17,9M managed,   -174,4M WS  | total:  384,7M /  545,8M
```

- **managed** — bytes allocated on the .NET managed heap (`GC.GetTotalMemory`). Persistent growth here indicates objects held across stages.
- **WS** — process working set (`Environment.WorkingSet`). OS-managed; negative values mean pages were trimmed/reclaimed.
- **total** — cumulative managed / WS after the stage. Use this to identify the peak memory footprint.
- **Phases**: `load mask` (image I/O), `generation` (the default generation pipeline), `artifacts` (image rendering + JSON/GeoJSON writes).

The most allocation-heavy stages are a good place to start optimising. On the `s1.png` smoke case at default resolution, `generateClimate`, `generateElevation`, `generateLakeLevels`, and `generateHydrology` typically account for the bulk of managed allocations.

The Avalonia client uses the same `MapGenerationRunner`, so CLI checks exercise the same generation and export path as the UI button.

Hydrology adds a post-elevation pass and can make full generation noticeably slower. For smoke tests, verify at minimum that `elevation-rivers.png`, `rivers.json`, and `summary.json` exist and that `summary.json` includes non-null `RiverCount`, `MajorRiverCount`, `EndorheicBasinCount`, and `DeltaCount`. For river-routing changes, also inspect `rivers.json`: river `Cells` should be present as canonical integer paths, river polylines should end at `Mouth`, child river polylines should terminate where they meet the parent river, short segments should not jump to a distant final outlet, `DrainageTerminal` should be present for each river, `Quality.CrossingRiverEdgeCount` and `Quality.PolylineCrossingCount` should be `0`, and at least a few rivers should exceed the long-river threshold on normal world-sized masks when `--long-river-count-multiplier` is above `0`. On the `s1.png` seed `42` smoke case, default hydrology should produce a broad network rather than a handful of outlet stubs; a useful check is roughly `60..120` rivers with most lengths at or above `6` cells.
