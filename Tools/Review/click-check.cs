// Play-mode eval (#37/#38): does clicking select the tile the player sees under the cursor?
// For a grid of screen points in the current camera view, compares
//   - the game's pick: Physics.Raycast against the per-tile box colliders (as PlayerBehaviour.SelectGameObject does), and
//   - the visible tile: the first point where the ray goes below the real terrain surface (MapGenerator.GetHeightAt).
// Writes Screenshots/review/click-check-<name>.png: the view with mismatched points painted red (game picked a different
// tile) and cyan (game picked nothing). Frame the camera first (e.g. with capture-views.cs views). Edit NAME / STEP.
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

// Ray-march against the visible surface
(MapContainer c, int x, int y)? VisibleTile(Ray ray) {
    float step = 2f;
    Vector3 previous = ray.origin;
    for (float d = 0; d < 3000; d += step) {
        Vector3 p = ray.GetPoint(d);
        MapCoordinate mc = MapCoordinate.FromWorldPosition(new WorldPosition(p));
        if (mc.mapContainer == null || mc.mapContainer.map == null) { previous = p; continue; }
        float surface = gen.GetHeightAt(mc) * mc.mapContainer.transform.lossyScale.y;
        if (p.y <= surface) return TileAt(p);
        previous = p;
    }
    return null;
}

(MapContainer c, int x, int y)? GamePick(Ray ray) {
    if (!Physics.Raycast(ray, out RaycastHit hit, Mathf.Infinity, terrainLayer)) return null;
    var box = hit.collider as BoxCollider;
    if (box == null || hit.transform.GetComponent<MapContainer>() == null) return null;
    return TileAt(box.transform.TransformPoint(box.center));
}

// Render the view (no HUD) to annotate
var rt = new RenderTexture(WIDTH, HEIGHT, 24);
cam.targetTexture = rt; cam.Render(); RenderTexture.active = rt;
var tex = new Texture2D(WIDTH, HEIGHT, TextureFormat.RGB24, false);
tex.ReadPixels(new Rect(0, 0, WIDTH, HEIGHT), 0, 0);
cam.targetTexture = null; RenderTexture.active = null;

int tested = 0, wrong = 0, missed = 0;
for (int py = STEP / 2; py < HEIGHT; py += STEP) {
    for (int px = STEP / 2; px < WIDTH; px += STEP) {
        // The render texture matches the camera's aspect; map pixel -> viewport
        Ray ray = cam.ViewportPointToRay(new Vector3(px / (float)WIDTH, py / (float)HEIGHT, 0));
        var visible = VisibleTile(ray);
        if (visible == null) continue;
        tested++;
        var picked = GamePick(ray);
        Color? mark = null;
        if (picked == null) { missed++; mark = Color.cyan; }
        else if (picked.Value.c != visible.Value.c || picked.Value.x != visible.Value.x || picked.Value.y != visible.Value.y) { wrong++; mark = Color.red; }
        if (mark != null) for (int oy = -2; oy <= 2; oy++) for (int ox = -2; ox <= 2; ox++) tex.SetPixel(Mathf.Clamp(px + ox, 0, WIDTH - 1), Mathf.Clamp(py + oy, 0, HEIGHT - 1), mark.Value);
    }
}
tex.Apply();
Directory.CreateDirectory(System.IO.Path.Combine("Screenshots", "review"));
string file = System.IO.Path.Combine("Screenshots", "review", $"click-check-{NAME}.png");
File.WriteAllBytes(file, tex.EncodeToPNG());
Object.DestroyImmediate(tex); rt.Release(); Object.DestroyImmediate(rt);

int colliders = Object.FindObjectsByType<MapContainer>(FindObjectsSortMode.None).Sum(c => c.GetComponents<BoxCollider>().Length);
return $"{NAME}: {tested} points on terrain, {wrong} pick a different tile ({(tested > 0 ? 100f * wrong / tested : 0):0.0}%), {missed} pick nothing ({(tested > 0 ? 100f * missed / tested : 0):0.0}%); {colliders} box colliders -> {file}";
