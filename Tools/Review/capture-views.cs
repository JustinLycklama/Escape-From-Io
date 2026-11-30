// Play-mode eval (#37): render the fixed visual-review views to Screenshots/review/seed-<seed>/<view>.png and <view>-grid.png.
// Views are placed relative to the spawn tile, so a fixed seed (Tools/Review/set-seed.cs) gives identical shots every run.
// Renders the main camera straight to a texture: terrain and units only, no HUD. The "-grid" copy overlays tile boundaries
// (the #34 grid lines) to judge which tile owns what. The "mined" view mutates the map, so it runs last.
// Run after Narrator.gameInitialized; takes ~10s. See VISUAL-REVIEW.md.
using UnityEngine;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;

const int WIDTH = 1600, HEIGHT = 900;
const bool MINE = true;   // false skips 10-mined, which mutates the map (for repeated A/B captures in one session)
if (!Object.FindAnyObjectByType<Narrator>().gameInitialized) return "game not initialized yet";

// A broken terrain shader silently falls back to white and the captures look "changed" (#40): refuse to capture
var terrainShader = UnityEditor.AssetDatabase.LoadAssetAtPath<Shader>("Assets/Map Generation/Shaders/TerrainSelectionMobile.shader");
var shaderErrors = UnityEditor.ShaderUtil.GetShaderMessages(terrainShader).Where(m => m.severity == UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error).ToArray();
if (shaderErrors.Length > 0) return "terrain shader has compile errors, not capturing:\n" + string.Join("\n", shaderErrors.Select(m => $"  line {m.line}: {m.message} [{m.platform}]"));

var gen = Object.FindAnyObjectByType<MapGenerator>();
var c = Object.FindAnyObjectByType<Constants>();
var mm = Object.FindAnyObjectByType<MapsManager>();
var pb = Object.FindAnyObjectByType<PlayerBehaviour>();
var selection = Object.FindAnyObjectByType<SelectionManager>();
var tm = Object.FindAnyObjectByType<TerrainManager>();
var containers = Object.FindObjectsByType<MapContainer>(FindObjectsSortMode.None);
int f = c.featuresPerLayoutPerAxis, W = c.layoutMapWidth, H = c.layoutMapHeight;
int tilesX = W * c.mapCountX, tilesY = H * c.mapCountY;
var cam = Camera.main;

string dir = System.IO.Path.Combine("Screenshots", "review", $"seed-{NoiseGenerator.seed}");
Directory.CreateDirectory(dir);
var log = new StringBuilder($"seed {NoiseGenerator.seed} -> {dir}\n");

var sp = gen.spawnCoordinate;
int sx = sp.mapContainer.mapX * W + sp.x, sy = sp.mapContainer.mapY * H + sp.y;
TerrainType T(int x, int y) => gen.GetTerrainAtAbsoluteXY(x, y);
bool InMap(int x, int y) => x >= 0 && y >= 0 && x < tilesX && y < tilesY;

MapContainer ContainerOf(int tileX, int tileY) => mm.mapContainers.First(m => m.mapX == tileX / W && m.mapY == tileY / H);
LayoutCoordinate Layout(int tileX, int tileY) => new LayoutCoordinate(tileX % W, tileY % H, ContainerOf(tileX, tileY));

// World position of a global continuous MapCoordinate (sample units); clamps into the container that owns it
Vector3 World(float globalX, float globalY) {
    int tileX = Mathf.Clamp(Mathf.FloorToInt(globalX / f), 0, tilesX - 1), tileY = Mathf.Clamp(Mathf.FloorToInt(globalY / f), 0, tilesY - 1);
    var cont = ContainerOf(tileX, tileY);
    return new WorldPosition(new MapCoordinate(globalX - cont.mapX * W * f, globalY - cont.mapY * H * f, cont)).vector3;
}
Vector3 TileCentre(int x, int y) => World(x * f + f / 2f, y * f + f / 2f);
Vector3 BoundaryMid(int x, int y, int dx, int dy) => World(x * f + f / 2f + dx * f / 2f, y * f + f / 2f + dy * f / 2f);

// Nearest tile (ring search from spawn) with a neighbour matching a predicate
(int x, int y, int dx, int dy)? FindPair(System.Func<TerrainType, TerrainType, bool> match) {
    for (int r = 0; r <= 10; r++)
        for (int y = sy - r; y <= sy + r; y++)
            for (int x = sx - r; x <= sx + r; x++) {
                if (Mathf.Max(Mathf.Abs(x - sx), Mathf.Abs(y - sy)) != r || !InMap(x, y)) continue;
                if (T(x, y).regionType == RegionType.Type.Unknown) continue;
                foreach (var (dx, dy) in new[] { (0, -1), (1, 0), (0, 1), (-1, 0) }) {
                    if (InMap(x + dx, y + dy) && match(T(x, y), T(x + dx, y + dy))) return (x, y, dx, dy);
                }
            }
    return null;
}

void Frame(Vector3 target, float heightPercent) {
    cam.transform.rotation = Quaternion.Euler(PlayerBehaviour.cameraPitch, 0, 0);   // the game's pitch (#44)
    pb.PanCameraToPosition(target, heightPercent, false);
}

void Render(string name) {
    var rt = new RenderTexture(WIDTH, HEIGHT, 24);
    cam.targetTexture = rt;
    cam.Render();
    RenderTexture.active = rt;
    var tex = new Texture2D(WIDTH, HEIGHT, TextureFormat.RGB24, false);
    tex.ReadPixels(new Rect(0, 0, WIDTH, HEIGHT), 0, 0);
    tex.Apply();
    cam.targetTexture = null;
    RenderTexture.active = null;
    File.WriteAllBytes(System.IO.Path.Combine(dir, name + ".png"), tex.EncodeToPNG());
    Object.DestroyImmediate(tex);
    rt.Release();
    Object.DestroyImmediate(rt);
}

void SetGrid(float alpha) {
    foreach (var cont in containers) cont.GetComponent<MeshRenderer>().sharedMaterial.SetColor("gridLineColor", new Color(0, 0, 0, alpha));
}

void Shoot(string name, string description) {
    SetGrid(0); Render(name);
    SetGrid(0.6f); Render(name + "-grid");
    SetGrid(0);
    log.AppendLine($"  {name}: {description}");
}

// 0: the game's starting framing (#44)
Frame(TileCentre(sx, sy), PlayerBehaviour.startZoomPercent); Shoot("00-default", "spawn at the default zoom");

// 1-3: spawn at three zoom levels
Frame(TileCentre(sx, sy), 0.5f); Shoot("01-overview", $"spawn ({sx},{sy}) {T(sx, sy).type}, wide");
Frame(TileCentre(sx, sy), 0.25f); Shoot("02-spawn", "spawn, medium");
Frame(TileCentre(sx, sy), 0.12f); Shoot("03-spawn-close", "spawn, close");

// 4-6: region boundaries
var foot = FindPair((a, b) => a.regionType == RegionType.Type.Land && b.regionType == RegionType.Type.Mountain);
if (foot is var (fx, fy, fdx, fdy)) { Frame(BoundaryMid(fx, fy, fdx, fdy), 0.1f); Shoot("04-mountain-foot", $"{T(fx, fy).type} ({fx},{fy}) next to {T(fx + fdx, fy + fdy).type}"); }
var bank = FindPair((a, b) => a.regionType == RegionType.Type.Land && b.regionType == RegionType.Type.Water);
if (bank is var (bx, by, bdx, bdy)) { Frame(BoundaryMid(bx, by, bdx, bdy), 0.1f); Shoot("05-water-bank", $"{T(bx, by).type} ({bx},{by}) next to water"); }
var ground = FindPair((a, b) => a.regionType == RegionType.Type.Land && b.regionType == RegionType.Type.Land && a.type != b.type);
if (ground is var (gx, gy, gdx, gdy)) { Frame(BoundaryMid(gx, gy, gdx, gdy), 0.1f); Shoot("06-ground-ground", $"{T(gx, gy).type} ({gx},{gy}) next to {T(gx + gdx, gy + gdy).type}"); }

// 7: nearest container seam with revealed tiles on both sides (x or y boundary between two map containers)
bool Known(int x, int y) => InMap(x, y) && T(x, y).regionType != RegionType.Type.Unknown;
(int x, int y, int dx, int dy)? seam = null;
for (int r = 0; r <= 10 && seam == null; r++)
    for (int y = sy - r; y <= sy + r && seam == null; y++)
        for (int x = sx - r; x <= sx + r && seam == null; x++) {
            if (Mathf.Max(Mathf.Abs(x - sx), Mathf.Abs(y - sy)) != r || !Known(x, y)) continue;
            if (x % W == 0 && Known(x - 1, y)) seam = (x, y, -1, 0);
            else if (y % H == 0 && Known(x, y - 1)) seam = (x, y, 0, -1);
        }
if (seam is var (cx, cy, cdx, cdy)) { Frame(BoundaryMid(cx, cy, cdx, cdy), 0.1f); Shoot("07-container-seam", $"container seam between ({cx},{cy}) and ({cx + cdx},{cy + cdy})"); }

// 8-9: selection on spawn, and on the ground tile beside the mountain (#38)
selection.SelectTerrain(Layout(sx, sy));
Frame(TileCentre(sx, sy), 0.12f); Shoot("08-selection-spawn", "spawn tile selected");
// Prefer a mountain to the side (left/right) of the selected tile: its slope then faces the camera side-on (#38)
var sideFoot = foot;   // fallback: whatever mountain foot was found
for (int r = 0; r <= 10; r++) {
    bool found = false;
    for (int y = sy - r; y <= sy + r && !found; y++)
        for (int x = sx - r; x <= sx + r && !found; x++) {
            if (Mathf.Max(Mathf.Abs(x - sx), Mathf.Abs(y - sy)) != r || !Known(x, y) || T(x, y).regionType != RegionType.Type.Land) continue;
            foreach (int dx in new[] { 1, -1 })
                if (InMap(x + dx, y) && T(x + dx, y).regionType == RegionType.Type.Mountain) { sideFoot = (x, y, dx, 0); found = true; break; }
        }
    if (found) break;
}
if (sideFoot is var (sfx, sfy, sfdx, sfdy)) {
    selection.SelectTerrain(Layout(sfx, sfy));
    Frame(BoundaryMid(sfx, sfy, sfdx, sfdy), 0.1f); Shoot("09-selection-mountain-foot", $"{T(sfx, sfy).type} ({sfx},{sfy}) selected, mountain beside it");
}
selection.RemoveSelection();

// 10: mine the nearest minable mountain with a mountain beside it (mutates the map: keep last)
var mine = FindPair((a, b) => a.regionType == RegionType.Type.Mountain && tm.CanTerriformTo(a) != null && b.regionType == RegionType.Type.Mountain);
if (MINE && mine is var (mx, my, _, _)) {
    var coordinate = Layout(mx, my);
    coordinate.mapContainer.map.TerraformAtLocation(coordinate, 1f, false);
    Frame(TileCentre(mx, my), 0.12f); Shoot("10-mined", $"mined ({mx},{my}) to {T(mx, my).type}");
}

return log.ToString();
