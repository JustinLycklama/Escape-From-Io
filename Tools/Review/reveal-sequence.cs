// Play-mode eval (#47): record the reveal that follows mining out a mountain, frame by frame.
// Picks the nearest revealed, minable mountain whose removal lights new tiles (it tries candidates until one does), frames
// the camera between it and the newly lit tiles, mines it, then renders a frame every STEP seconds for DURATION seconds
// into Screenshots/review/reveal-<seed>/, logging the fog objects' state at each frame. Mutates the map: run on a fresh session.
using UnityEngine;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections;
using System.Collections.Generic;

const float STEP = 0.1f;          // seconds between frames (game time is unscaled here)
const float DURATION = 3.6f;
const float HEIGHT_PERCENT = 0.14f;
const int WIDTH = 1280, HEIGHT = 720;

if (!Object.FindAnyObjectByType<Narrator>().gameInitialized) return "game not initialized yet";
var gen = Object.FindAnyObjectByType<MapGenerator>();
var c = Object.FindAnyObjectByType<Constants>();
var mm = Object.FindAnyObjectByType<MapsManager>();
var pb = Object.FindAnyObjectByType<PlayerBehaviour>();
var tm = Object.FindAnyObjectByType<TerrainManager>();
var bm = Object.FindAnyObjectByType<BuildingManager>();
int f = c.featuresPerLayoutPerAxis, W = c.layoutMapWidth, H = c.layoutMapHeight;
int tilesX = W * c.mapCountX, tilesY = H * c.mapCountY;
var cam = Camera.main;

string dir = System.IO.Path.Combine("Screenshots", "review", $"reveal-{NoiseGenerator.seed}");
Directory.CreateDirectory(dir);
foreach (var old in Directory.GetFiles(dir, "*.png")) File.Delete(old);
var log = new StringBuilder($"seed {NoiseGenerator.seed} -> {dir}\n");

var sp = gen.spawnCoordinate;
int sx = sp.mapContainer.mapX * W + sp.x, sy = sp.mapContainer.mapY * H + sp.y;
TerrainType T(int x, int y) => gen.GetTerrainAtAbsoluteXY(x, y);
bool InMap(int x, int y) => x >= 0 && y >= 0 && x < tilesX && y < tilesY;
bool Lit(int x, int y) => (bm.StatusAtAbsoluteLocation(x, y) & BuildingEffectStatus.Light) == BuildingEffectStatus.Light;
MapContainer ContainerOf(int x, int y) => mm.mapContainers.First(m => m.mapX == x / W && m.mapY == y / H);
LayoutCoordinate Layout(int x, int y) => new LayoutCoordinate(x % W, y % H, ContainerOf(x, y));
Vector3 World(float gx, float gy) {
    int tx = Mathf.Clamp(Mathf.FloorToInt(gx / f), 0, tilesX - 1), ty = Mathf.Clamp(Mathf.FloorToInt(gy / f), 0, tilesY - 1);
    var cont = ContainerOf(tx, ty);
    return new WorldPosition(new MapCoordinate(gx - cont.mapX * W * f, gy - cont.mapY * H * f, cont)).vector3;
}

// Candidates: revealed minable mountains next to an unexplored tile, nearest to spawn first
var candidates = new List<(int x, int y)>();
for (int r = 0; r <= 12; r++)
    for (int y = sy - r; y <= sy + r; y++)
        for (int x = sx - r; x <= sx + r; x++) {
            if (Mathf.Max(Mathf.Abs(x - sx), Mathf.Abs(y - sy)) != r || !InMap(x, y) || !Lit(x, y)) continue;
            if (T(x, y).regionType != RegionType.Type.Mountain || tm.CanTerriformTo(T(x, y)) == null) continue;
            if (new[] { (0, 1), (1, 0), (0, -1), (-1, 0) }.Any(d => InMap(x + d.Item1, y + d.Item2) && !Lit(x + d.Item1, y + d.Item2)))
                candidates.Add((x, y));
        }
if (candidates.Count == 0) return "no minable mountain borders unexplored ground near spawn";

bool[,] before = new bool[tilesX, tilesY];
for (int x = 0; x < tilesX; x++) for (int y = 0; y < tilesY; y++) before[x, y] = Lit(x, y);

// Trying a candidate mines it (synchronous data + sight update); the fog animation starts next frame. Only the last one is filmed,
// so frame each candidate first, measure what it lights, and stop at the first that lights anything.
(int x, int y) picked = (-1, -1);
var newlyLit = new List<(int x, int y)>();
float mineMs = 0;
foreach (var cand in candidates.Take(6)) {
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var lc = Layout(cand.x, cand.y);
    lc.mapContainer.map.TerraformAtLocation(lc, 1f, false);
    mineMs = (float)sw.Elapsed.TotalMilliseconds;
    newlyLit.Clear();
    for (int x = 0; x < tilesX; x++) for (int y = 0; y < tilesY; y++) if (!before[x, y] && Lit(x, y)) newlyLit.Add((x, y));
    log.AppendLine($"mined ({cand.x},{cand.y}) -> {T(cand.x, cand.y).type} in {mineMs:0} ms, lit {newlyLit.Count} new tiles");
    for (int x = 0; x < tilesX; x++) for (int y = 0; y < tilesY; y++) before[x, y] = Lit(x, y);
    if (newlyLit.Count > 0) { picked = cand; break; }
}
if (picked.x < 0) return log.Append("no candidate revealed anything").ToString();

// Frame between the mined tile and the centroid of what it revealed
float gcx = (picked.x + 0.5f) * f, gcy = (picked.y + 0.5f) * f;
float rcx = (float)newlyLit.Average(t => t.x + 0.5) * f, rcy = (float)newlyLit.Average(t => t.y + 0.5) * f;
var target = World((gcx + rcx) / 2, (gcy + rcy) / 2);
cam.transform.rotation = Quaternion.Euler(PlayerBehaviour.cameraPitch, 0, 0);
pb.PanCameraToPosition(target, HEIGHT_PERCENT, false);
log.AppendLine($"revealed: {string.Join(" ", newlyLit.Select(t => $"({t.x},{t.y}){T(t.x, t.y).type}"))}");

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

// The reveal front (#47): radius on the first revealed tile, read back from its container's material
string FogState() {
    var t = newlyLit[0];
    var cont = ContainerOf(t.x, t.y);
    var radii = cont.GetComponent<MeshRenderer>().sharedMaterial.GetFloatArray("revealRadius");
    float r = radii == null ? -1 : radii[(t.y % H + 1) * (W + 2) + t.x % W + 1];
    int fogObjects = Object.FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None).Count(m => m.name.StartsWith("Fog "));
    return $"front radius {r:0} on ({t.x},{t.y}), {fogObjects} old fog objects";
}

var timeline = new StringBuilder();
float start = Time.time;
string revealedTypes() => string.Join(",", newlyLit.Select(t => T(t.x, t.y).regionType.ToString()[0]));
IEnumerator Film() {
    int i = 0;
    float next = 0;
    while (Time.time - start <= DURATION) {
        yield return new WaitForEndOfFrame();
        float t = Time.time - start;
        if (t < next) continue;
        next += STEP;
        string name = $"f{i++:000}-{t * 1000:0000}ms";
        Render(name);
        timeline.AppendLine($"{name}: {FogState()}; revealed tile types {revealedTypes()}");
    }
    // Long after: does anything linger?
    yield return new WaitForSeconds(2f);
    Render("zz-after-5s");
    timeline.AppendLine($"after 5.6 s: {FogState()}");
    File.WriteAllText(System.IO.Path.Combine(dir, "timeline.txt"), log.ToString() + timeline.ToString());
}
pb.StartCoroutine(Film());
return log.AppendLine("filming; timeline.txt is written when done (~6 s)").ToString();
