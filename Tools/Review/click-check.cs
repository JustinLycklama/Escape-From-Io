// Play-mode eval (#37/#39): does clicking select the tile the player sees under the cursor?
// For a grid of screen points in the current camera view, compares
//   - the game's pick: MapsManager.TileUnderRay, gated by MapContainer.HasCollidersAt (as PlayerBehaviour.SelectGameObject does),
//   - the old pick (before #39): Physics.Raycast against the per-tile box colliders, for comparison, and
//   - the visible tile: an independent fine ray-march against the real terrain surface (MapGenerator.GetHeightAt).
// Unexplored tiles aren't clickable by design, so points on them are counted separately, not as misses.
// Writes Screenshots/review/click-check-<name>.png: the view with points where the game's pick is wrong painted red, and
// revealed tiles that picked nothing painted cyan. Frame the camera first (e.g. with capture-views.cs views). Edit NAME / STEP.
using UnityEngine;
using System.IO;
using System.Linq;
using System.Collections.Generic;

const string NAME = "current";
const int STEP = 12;   // pixels between test points
const int WIDTH = 1600, HEIGHT = 900;

var cam = Camera.main;
var mm = Object.FindAnyObjectByType<MapsManager>();
var gen = Object.FindAnyObjectByType<MapGenerator>();
int terrainLayer = LayerMask.GetMask("TerrainBoxCollider");

(MapContainer c, int x, int y)? TileAt(Vector3 world) {
    MapCoordinate mc = MapCoordinate.FromWorldPosition(new WorldPosition(world));
    if (mc.mapContainer == null) return null;
    var layout = new LayoutCoordinate(mc);
    return (layout.mapContainer, layout.x, layout.y);
}

// Independent reference: fine ray-march against the visible surface
(MapContainer c, int x, int y)? VisibleTile(Ray ray) {
    for (float d = 0; d < 3000; d += 0.5f) {
        Vector3 p = ray.GetPoint(d);
        Vector3 local = mm.transform.InverseTransformPoint(p);
        if (!mm.mapContainers.Any(m => m.mapRect.Contains(new Vector2(local.x, local.z)))) continue;
        MapCoordinate mc = MapCoordinate.FromWorldPosition(new WorldPosition(p));
        float surface = gen.GetHeightAt(mc) * mc.mapContainer.transform.lossyScale.y;
        if (p.y <= surface) return TileAt(p);
    }
    return null;
}

(MapContainer c, int x, int y)? GamePick(Ray ray) {
    LayoutCoordinate? tile = mm.TileUnderRay(ray);
    if (!tile.HasValue || !tile.Value.mapContainer.HasCollidersAt(tile.Value)) return null;
    return (tile.Value.mapContainer, tile.Value.x, tile.Value.y);
}

(MapContainer c, int x, int y)? BoxPick(Ray ray) {
    if (!Physics.Raycast(ray, out RaycastHit hit, Mathf.Infinity, terrainLayer)) return null;
    var box = hit.collider as BoxCollider;
    if (box == null || hit.transform.GetComponent<MapContainer>() == null) return null;
    return TileAt(box.transform.TransformPoint(box.center));
}

bool Same((MapContainer c, int x, int y)? a, (MapContainer c, int x, int y)? b) =>
    a != null && b != null && a.Value.c == b.Value.c && a.Value.x == b.Value.x && a.Value.y == b.Value.y;

// Render the view (no HUD) to annotate
var rt = new RenderTexture(WIDTH, HEIGHT, 24);
cam.targetTexture = rt; cam.Render(); RenderTexture.active = rt;
var tex = new Texture2D(WIDTH, HEIGHT, TextureFormat.RGB24, false);
tex.ReadPixels(new Rect(0, 0, WIDTH, HEIGHT), 0, 0);
cam.targetTexture = null; RenderTexture.active = null;

int tested = 0, wrong = 0, missed = 0, unexplored = 0, boxWrong = 0;
var watch = System.Diagnostics.Stopwatch.StartNew();
int picks = 0;
for (int py = STEP / 2; py < HEIGHT; py += STEP) {
    for (int px = STEP / 2; px < WIDTH; px += STEP) {
        // The render texture matches the camera's aspect; map pixel -> viewport
        Ray ray = cam.ViewportPointToRay(new Vector3(px / (float)WIDTH, py / (float)HEIGHT, 0));
        var visible = VisibleTile(ray);
        if (visible == null) continue;
        var v = visible.Value;
        if (!v.c.HasCollidersAt(new LayoutCoordinate(v.x, v.y, v.c))) { unexplored++; continue; }
        tested++;
        watch.Start(); var picked = GamePick(ray); watch.Stop(); picks++;
        if (!Same(BoxPick(ray), visible)) boxWrong++;
        Color? mark = null;
        if (picked == null) { missed++; mark = Color.cyan; }
        else if (!Same(picked, visible)) { wrong++; mark = Color.red; }
        if (mark != null) for (int oy = -2; oy <= 2; oy++) for (int ox = -2; ox <= 2; ox++) tex.SetPixel(Mathf.Clamp(px + ox, 0, WIDTH - 1), Mathf.Clamp(py + oy, 0, HEIGHT - 1), mark.Value);
    }
}
tex.Apply();
Directory.CreateDirectory(System.IO.Path.Combine("Screenshots", "review"));
string file = System.IO.Path.Combine("Screenshots", "review", $"click-check-{NAME}.png");
File.WriteAllBytes(file, tex.EncodeToPNG());
Object.DestroyImmediate(tex); rt.Release(); Object.DestroyImmediate(rt);

float Pct(int n) => tested > 0 ? 100f * n / tested : 0;
return $"{NAME}: {tested} points on revealed terrain; game pick wrong {wrong} ({Pct(wrong):0.0}%), nothing {missed} ({Pct(missed):0.0}%); " +
       $"old box pick wrong {boxWrong} ({Pct(boxWrong):0.0}%); {unexplored} points on unexplored tiles (not clickable by design); " +
       $"{(picks > 0 ? watch.Elapsed.TotalMilliseconds / picks : 0):0.000} ms per pick -> {file}";
