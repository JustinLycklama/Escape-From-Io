# Visual review (#37)

How to capture the same views of the same map before and after a visual change, and what phase 1 found.

## Tools (`Tools/Review/`)

| Script | When | What it does |
|---|---|---|
| `set-seed.cs` | Editor, out of play mode | Fixes the map seed for every play session (stored in EditorPrefs, read by `MapGenerator.Awake`). Edit `SEED`; 0 clears it. The console logs `using review seed N` while it's set. |
| `capture-views.cs` | Play mode, after `Narrator.gameInitialized` | Renders 10 fixed views (no HUD) to `Screenshots/review/seed-<N>/`, each plain and with tile grid lines (`-grid`). |
| `click-check.cs` | Play mode, camera framed | Compares the tile the game selects on click with the tile visible under the cursor, over a grid of screen points. Writes an annotated image: red = wrong tile, cyan = nothing picked. |
| `reveal-sequence.cs` | Play mode, fresh session | Mines the nearest mountain that opens sight onto unexplored tiles, then renders a frame every 0.1 s for 3.6 s to `Screenshots/review/reveal-<N>/` with a `timeline.txt` of the reveal front. Mutates the map; on seed 1001 it mines (12,11) and reveals (13,11) and (13,12). |

**Reference seeds:** 1001, 2002 and 3003. Views are placed relative to the spawn tile, so they stay the same across runs and across code
changes that don't alter generation:

0. `00-default`: the game's starting framing (`PlayerBehaviour.startZoomPercent`, added in #44)
1. `01-overview`, `02-spawn`, `03-spawn-close`: spawn at three zoom levels
2. `04-mountain-foot`, `05-water-bank`, `06-ground-ground`: the nearest region boundary of each kind (`06` only where one exists)
3. `07-container-seam`: the nearest map-container boundary with revealed tiles on both sides
4. `08-selection-spawn`, `09-selection-mountain-foot`: the spawn tile selected, and a ground tile beside a mountain selected
5. `10-mined`: the nearest minable mountain mined out. This mutates the map, so it's always captured last.

**Determinism check:** the same seed in two play sessions gives identical terrain. Pixel differences are 0.1–0.7%, all in the area of the
robots, which move. `Map.PlaceMineralsAroundLocation` uses `UnityEngine.Random`, so the review seed also seeds that.

**Workflow for a visual change:**
1. Capture the three seeds before the change.
2. Make the change.
3. Capture again.
4. Compare the same files.
Contact sheets: stitch with `System.Drawing` (see LEARNINGS.md). Clear the seed (`SEED = 0`) when done, or every play session gets the same map.

## Phase 1 findings (2026-11-29, master at `30e84c7`)

Judged on all three seeds, with and without grid lines.

| # | Finding | Evidence | Phase |
|---|---|---|---|
| F1 | **Tints and textures spread across tile boundaries (#38).** The selection tint fades about a tenth of a tile into the neighbours, onto ground and up mountain slopes. Every tile's texture does the same, so a tile's look isn't confined to the tile. Cause: tints are blended per tile with the same weights as the textures (`blendFalloff` 0.07, #36). The height bands (#31) also let a lower tile's texture win on the foot of a higher tile's slope. | `09-selection-mountain-foot` on all seeds; `08` on 2002/3003 | 3, 4 |
| F2 | **Clicks select the wrong tile on slopes.** 4–5% of points on visible terrain pick a different tile than the one under the cursor, clustered on mountain slopes and the tiles in front of them. Clicks are tested against 3×3 boxes per tile whose height is an average, not the real surface. | `click-check-spawn-*.png` (1001, zoom 0.5/0.25/0.12) | 3 |
| F3 | **No click target on unexplored terrain.** 5–19% of terrain points (rising with zoom-out) pick nothing. These are unexplored tiles, which have no colliders until revealed. That's probably intended, but worth confirming. | cyan in `click-check-*` | 3 |
| F4 | **Mountains read as blocks on the tile grid.** Every mountain region boundary is a straight, steep wall along tile lines. Walls between two mountain tiles show faint creases at the boundary. | `01`–`03` on 3003, `02` on 1001 | 2 |
| F5 | **Water edges.** Banks are straight (as intended), but a pale rim shows along water edges where the ground's height-band fade meets the water. | `05-water-bank` on 2002/3003 | 4 |
| F6 | **No shadows.** The sun casts none, so form comes only from shading. Mountains look flat from the default camera, and robots and buildings float. | all views | 5 |
| F7 | **Unexplored area is flat black** with a soft vignette edge (#24). | `01-overview`, `07` on all seeds | 6 |
| ✓ | **Container seams are invisible.** | `07-container-seam` on all seeds | — |
| ✓ | **Mined pits are clean.** The pit is square and the neighbours ease down to it. | `10-mined` on all seeds | — |

**Proposed target look (to agree before phase 2):**
- **Tiles own their area.** Texture and tints are decided by the tile the point belongs to. Any cross-fade happens only inside a narrow band at the boundary, and never on a slope that belongs to another tile.
- **Selection** is the owning tile only, with a crisp or slightly soft edge inside it. Clicking anywhere on a tile's visible surface, slopes included, selects that tile.
- **Water** is flat with a straight edge and no rim.
- **Mountains:** decide whether region walls stay tile-aligned blocks (clear gameplay readability) or get rougher silhouettes *within* their own tile.
- **Shadows on** (sun), at a distance that covers the default camera.

**Decisions (2026-11-29):**
- F3: unexplored tiles not being clickable is **intended**. #39 only covers wrong picks on explored terrain.
- F4: tile-aligned mountain blocks are **intended**. #42 is closed, and phase 2 has no generation work. The faint creases between two
  mountain tiles are a shading detail for phase 4.
- F6: shadows are wanted **if they're cheap**. #41 has to measure the frame cost and keep it low.
- F7: the unexplored area becomes a proper **fog of war**: covered, not just black. That's a later style decision (#24) and stays after #37.

## Phase 3

- **#38 tile ownership (2026-11-29):** the owning tile's texture is no longer height-masked, the neighbour cross-fade is narrowed
  (`blendFalloff` 0.07 → 0.03), and selection and action tints apply to the owning tile only. Compared on all three seeds
  (`04`, `05`, `08`, `09`): the tint stays inside its tile, mountain slopes show rock to their foot, and ground textures no longer bleed
  into each other. The pale water rim (F5) is mostly gone as a side effect.
- **#39 surface picking (2026-11-29):** clicks pick the tile from the real surface (`MapsManager.TileUnderRay`), gated by
  `MapContainer.HasCollidersAt`. `click-check.cs` on seed 1001 at zoom 0.5 / 0.25 / 0.12: wrong picks 4.6 / 5.3 / 4.8% → 0.2 / 0.2 / 0.1%,
  all within a pixel of a tile boundary or silhouette. About 0.1 ms per click. `click-check.cs` now reports both the game pick and the old box pick.

## Phase 4

- **#40 shader seams (2026-11-29):** compared on all three seeds against the post-#38 captures. About 1% of pixels change, all at tile
  boundaries and on steep faces.
  - **Dashed lines on tile boundaries** (thin, one pixel, on flat ground and mountains): wrong mips from texture samples inside
    per-pixel branches. Fixed with explicit gradients.
  - **Hard-edged facet patches on mountains** (the F4 "creases"): triplanar projection switching axis between triangles. Fixed by
    blending in the smooth normal where it agrees with the face. A steep facet facing away from the sun still reads slightly darker,
    which is lighting (phase 5).
  - **Smeared textures at grazing angles:** anisotropic filtering 8 on the terrain arrays.
  - **Pale water rim (F5):** mostly gone since #38; what's left is the small bank face between ground and water, which is geometry.
- **Not a bug:** black holes behind freshly mined tiles are tiles being *revealed* (Unknown → real type at the end of the fog animation).
  Render at least ~15 s after mining, or they look broken (#43).
- **Found for phase 5:** `QualitySettings` makes **Very Low** (index 0) the default for Standalone builds; the editor runs Very High.
  A built game would look worse than every review capture. Noted on #41.

## Phase 5

- **#41 shadows (2026-11-29):** the sun casts soft shadows (2 cascades, High resolution, distance 1100). Compared on all three seeds:
  mountains shadow the ground and neighbouring slopes, and robots have contact shadows instead of floating.
  - The sun moved from 330° (behind the camera, which hid every cast shadow behind its mountain) to 240° (side light from the east), 50° up.
    The fill light stays opposite. A/B of 330 / 240 / 60 / 150 in one session: 240 reads best; 60 and 150 darken the faces toward the camera.
  - `WorldBoundary` (a 2520-unit hologram box) shadowed the entire map, and the fog cubes cast too. Both are off now.
  - **Cost** (1920×1080, default camera, vsync off, 300 frames): median 1.9–2.0 ms without shadows, 2.1–2.2 ms with any setup.
    Hard vs soft, and 2 vs 4 cascades, made no measurable or visible difference.
  - Peaks shadowing a flatter mountain wall behind them read as soft dark blobs. They're real shadows, not resolution artifacts (unchanged with 4 cascades or Very High resolution).
  - Standalone builds now default to Very High, so a build matches these captures.

## Phase 6

- **#44 camera framing (2026-11-29):** the game starts 300 up at a 50° pitch (was 350 and 40°), picked from an A/B of four framings
  in the Game view. All review views now use the game's pitch, so **captures from before #44 aren't comparable** with later ones;
  the post-#44 captures are the new baseline. Click picking at the new angle: 0.1% wrong (seed 1001, default view).
- **#45 water (2026-11-29):** water tiles get a broad sun highlight on a scrolling ripple (BlinnPhong, land at Gloss 0). Four
  highlight strengths were compared on seed 2002 (`05`, `00`); 0.1 / 0.8 reads as wet without turning milky. A pixel diff against the
  post-#44 captures changes only water tiles and the moving robots.
- **#46 post-processing (2026-11-29):** Post Processing v2 with ambient occlusion (MSVO 0.6), mild colour grading and a little bloom.
  A/B in one session (off / AO / grading / all): AO grounds cliff bases and robots, grading adds a little contrast, and bloom only
  touches the water sheen. Cost about +0.6–0.8 ms median at 1080p. The post-#46 captures are the current reference set.

## After #37: the reveal transition (#47)

- **Findings (2026-11-30, seed 1001, `reveal-sequence.cs`):** after mining, nothing visible happened for ~1 s (a black fog faded in
  over already-black tiles, gated on collider building), then the new terrain poked through the fog mesh in polygonal shards (the fog
  used the old uniform sample spacing, the terrain is tile-aligned since #35), the fog covered a strip of the mined tile, the dissolve
  edge was invisible, and every revealed tile left its fog GameObject behind (`Destroy` on the component). Heights don't change on a
  reveal (#28), so only the texture needs to.
- **Change:** no fog mesh. The terrain shader shows a revealing tile as Unknown until a noisy front passes, with a cyan line on the
  front. It spreads from where sight opened (the mined tile, the new building) at constant speed over 3 s, starts the moment sight
  opens, and holds while paused. The opening reveal uses the same path and spreads out from the ship.
- **Checked:** mining reveal and opening reveal filmed frame by frame; one front across container seams (each container used to time
  its own, which split the opening into two fronts); pause holds the radius; revealed tiles get colliders; no fog objects remain.
- **Fog of war (#24, 2026-11-30):** unexplored tiles are a dark blue-grey drifting haze instead of black (seed 1001, `Screenshots/review/fog-24/`).
  A first version drew it as emission in the terrain shader: post-processing ambient occlusion still traced the hidden mountains
  through it (confirmed by re-rendering with the PostProcessLayer off). It's now a transparent overlay material, drawn after AO.
  Brightness picked from two levels; the brighter one (light 0.18/0.205/0.25) breaks up the black without competing with explored
  terrain. The explored reference views are unchanged; the reveal front still reads over the fog. Cost about +0.35 ms.
  Cloud size then cut from 260 to 40 world units (about a third of a tile) to match the terrain's small scale, with slightly
  faster drift; the finer noise layers are rotated so the value noise's square grid doesn't show.
