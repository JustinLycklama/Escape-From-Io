// Editor eval (#27): GameScene light rig. A higher, warm sun; a cool fill light from the opposite side (no shadows,
// vertex/SH, so it costs nothing per pixel); and a sky/equator/ground (Trilight) ambient instead of one flat colour.
// Slopes facing away from the sun used to get only the flat ambient and read as black. Safe to re-run.
//
// #41 shadows: the sun casts soft shadows. It was front-lit from behind the camera (330°), which hid every cast shadow behind
// its mountain; side light from the east (240°, 50° up) shows them. The world boundary hologram and the fog-of-war cubes
// don't cast or receive (the boundary box shadowed the whole map). Shadow distance 1100 covers the whole view at any zoom
// (camera 150-350 up, far plane 1050), and Standalone builds default to Very High like the editor (was Very Low).
// Measured cost: about +0.1-0.2 ms median frame time at 1920x1080.
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

var scene = EditorSceneManager.OpenScene("Assets/Scenes/GameScene.unity", OpenSceneMode.Single);

var sun = GameObject.Find("Directional Light").GetComponent<Light>();
sun.lightmapBakeType = LightmapBakeType.Realtime;   // was Baked, with no baked lighting in the project
sun.transform.rotation = Quaternion.Euler(50, 240, 0);   // #41: was (60, 330), front light from behind the camera
sun.shadows = LightShadows.Soft;
sun.shadowStrength = 1f;
sun.intensity = 0.8f;
sun.color = new Color(1f, 0.96f, 0.9f);
EditorUtility.SetDirty(sun); EditorUtility.SetDirty(sun.transform);

var fillGo = GameObject.Find("Fill Light");
if (fillGo == null) {
    fillGo = new GameObject("Fill Light");
    fillGo.transform.SetParent(sun.transform.parent, false);
    fillGo.AddComponent<Light>();
}
var fill = fillGo.GetComponent<Light>();
fill.type = LightType.Directional;
fill.lightmapBakeType = LightmapBakeType.Realtime;
fill.renderMode = LightRenderMode.ForceVertex;
fill.shadows = LightShadows.None;
fill.transform.rotation = Quaternion.Euler(30, 60, 0);   // opposite the sun
fill.intensity = 0.45f;
fill.color = new Color(0.72f, 0.8f, 1f);
EditorUtility.SetDirty(fill); EditorUtility.SetDirty(fillGo.transform);

RenderSettings.ambientMode = AmbientMode.Trilight;
RenderSettings.ambientSkyColor = new Color(0.56f, 0.60f, 0.70f);
RenderSettings.ambientEquatorColor = new Color(0.42f, 0.44f, 0.50f);
RenderSettings.ambientGroundColor = new Color(0.26f, 0.25f, 0.27f);

// #41: things that must not cast shadows
foreach (var r in GameObject.Find("WorldBoundary").GetComponentsInChildren<Renderer>(true)) { r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false; EditorUtility.SetDirty(r); }
const string fogPath = "Assets/Map Generation/FogOfWarPrefab.prefab";
var fog = PrefabUtility.LoadPrefabContents(fogPath);
foreach (var r in fog.GetComponentsInChildren<Renderer>(true)) { r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false; }
PrefabUtility.SaveAsPrefabAsset(fog, fogPath);
PrefabUtility.UnloadPrefabContents(fog);

// #41: shadow distance on every level with shadows, and Very High as the Standalone default
var quality = new SerializedObject(AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/QualitySettings.asset")[0]);
var levels = quality.FindProperty("m_QualitySettings");
int veryHigh = -1;
for (int i = 0; i < levels.arraySize; i++) {
    var level = levels.GetArrayElementAtIndex(i);
    if (level.FindPropertyRelative("name").stringValue == "Very High") veryHigh = i;
    if (level.FindPropertyRelative("shadows").intValue > 0) level.FindPropertyRelative("shadowDistance").floatValue = 1100;
}
var defaults = quality.FindProperty("m_PerPlatformDefaultQuality");
for (int i = 0; i < defaults.arraySize; i++) {
    var pair = defaults.GetArrayElementAtIndex(i);
    if (pair.FindPropertyRelative("first").stringValue == "Standalone") pair.FindPropertyRelative("second").intValue = veryHigh;
}
quality.ApplyModifiedPropertiesWithoutUndo();
AssetDatabase.SaveAssets();

EditorSceneManager.MarkSceneDirty(scene);
EditorSceneManager.SaveScene(scene);
return $"sun {sun.transform.eulerAngles} I={sun.intensity} shadows={sun.shadows}; fill {fill.transform.eulerAngles} I={fill.intensity}; ambient={RenderSettings.ambientMode}; Standalone default = level {veryHigh}";
