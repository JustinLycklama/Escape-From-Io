// Editor eval (#46): GameScene post-processing (Post Processing v2, built-in pipeline). Safe to re-run.
// - Profile asset Assets/Game Management/GamePostProcessing.asset: mild colour grading, ambient occlusion, a little bloom.
// - A PostProcessLayer on the main camera (its own AA off: MSAA 4x is on in Quality settings).
// - A global PostProcessVolume ("Post Processing") on the Default layer using the profile.
// Edit the constants and re-run to retune. Out of play mode only (saves the scene).
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.PostProcessing;

const string profilePath = "Assets/Game Management/GamePostProcessing.asset";
const float AO_INTENSITY = 0.6f;       // MSVO: scale-independent, which suits the large world units (a tile is ~100)
const float BLOOM_INTENSITY = 0.5f;
const float BLOOM_THRESHOLD = 1.1f;    // HDR: only highlights brighter than white (the water sheen, #45) bloom
const float CONTRAST = 8f;             // colour grading, -100..100
const float SATURATION = 6f;

var scene = EditorSceneManager.OpenScene("Assets/Scenes/GameScene.unity", OpenSceneMode.Single);

// Profile
var profile = AssetDatabase.LoadAssetAtPath<PostProcessProfile>(profilePath);
if (profile == null) {
    profile = ScriptableObject.CreateInstance<PostProcessProfile>();
    AssetDatabase.CreateAsset(profile, profilePath);
}
T Setting<T>() where T : PostProcessEffectSettings {
    var s = profile.GetSetting<T>();
    if (s == null) { s = profile.AddSettings<T>(); AssetDatabase.AddObjectToAsset(s, profile); }
    s.enabled.Override(true);
    s.active = true;   // A/B scripts toggle this, and it persists on the asset
    return s;
}
var ao = Setting<AmbientOcclusion>();
ao.mode.Override(AmbientOcclusionMode.MultiScaleVolumetricObscurance);
ao.intensity.Override(AO_INTENSITY);
ao.thicknessModifier.Override(1f);
ao.color.Override(Color.black);

var bloom = Setting<Bloom>();
bloom.intensity.Override(BLOOM_INTENSITY);
bloom.threshold.Override(BLOOM_THRESHOLD);
bloom.softKnee.Override(0.5f);

var grading = Setting<ColorGrading>();
grading.gradingMode.Override(GradingMode.LowDefinitionRange);
grading.contrast.Override(CONTRAST);
grading.saturation.Override(SATURATION);
EditorUtility.SetDirty(profile);
foreach (var s in profile.settings) EditorUtility.SetDirty(s);

// Camera layer
var cam = Camera.main;
var layer = cam.GetComponent<PostProcessLayer>();
if (layer == null) layer = cam.gameObject.AddComponent<PostProcessLayer>();
layer.Init(AssetDatabase.LoadAssetAtPath<PostProcessResources>("Packages/com.unity.postprocessing/PostProcessing/PostProcessResources.asset"));
layer.volumeTrigger = cam.transform;
layer.volumeLayer = 1 << LayerMask.NameToLayer("Default");
layer.antialiasingMode = PostProcessLayer.Antialiasing.None;
EditorUtility.SetDirty(layer);

// Global volume
var volumeGo = GameObject.Find("Post Processing");
if (volumeGo == null) volumeGo = new GameObject("Post Processing");
volumeGo.layer = LayerMask.NameToLayer("Default");
var volume = volumeGo.GetComponent<PostProcessVolume>();
if (volume == null) volume = volumeGo.AddComponent<PostProcessVolume>();
volume.isGlobal = true;
volume.sharedProfile = profile;
volume.priority = 0;
EditorUtility.SetDirty(volume);

AssetDatabase.SaveAssets();
EditorSceneManager.MarkSceneDirty(scene);
EditorSceneManager.SaveScene(scene);
return $"profile {profilePath}: AO {AO_INTENSITY}, bloom {BLOOM_INTENSITY} @ {BLOOM_THRESHOLD}, contrast {CONTRAST}, saturation {SATURATION}; layer on {cam.name}; volume '{volumeGo.name}'";
