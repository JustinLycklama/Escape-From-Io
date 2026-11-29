// Editor eval (#37): fix the map seed for every play session, for visual review. Edit SEED and run with the editor out of
// play mode. SEED = 0 clears it (fresh random maps again). MapGenerator.Awake logs "using review seed N" while it's set.
using UnityEditor;

const int SEED = 1001;
EditorPrefs.SetInt(MapGenerator.ReviewSeedKey, SEED);
return SEED == 0 ? "review seed cleared: maps are random again" : $"review seed set to {SEED}";
