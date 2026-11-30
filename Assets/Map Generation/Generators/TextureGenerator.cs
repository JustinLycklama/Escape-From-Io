using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

public class TextureGenerator : MonoBehaviour {

    const int textureSize = 512;
    const TextureFormat textureFormat = TextureFormat.RGB565;

    public Texture2D TextureFromColorMap(Color[] colorMap, int width, int height) {
        Texture2D texture = new Texture2D(width, height);

        texture.SetPixels(colorMap);
        texture.filterMode = FilterMode.Point;
        texture.wrapMode = TextureWrapMode.Clamp;
        texture.Apply();

        return texture;
    }

    public Texture2D TextureFromNoiseMap(float[,] map) {
        int width = map.GetLength(0);
        int height = map.GetLength(1);

        Color[] colorMap = new Color[width * height];
        for(int y = 0; y < height; y++) {
            for(int x = 0; x < width; x++) {
                colorMap[y * width + x] = Color.Lerp(Color.black, Color.white, map[x, y]);
            }
        }

        return TextureFromColorMap(colorMap, width, height);
    }

    // Anisotropic filtering for the terrain arrays (#37 phase 4): steep slopes and far ground are seen at grazing angles, and at
    // the default level 1 their textures smeared. Quality settings use per-texture aniso, so it has to be set here.
    const int terrainAnisoLevel = 8;

    private Texture2DArray textureArray;
    private void GenerateTextureArray() {
        TerrainManager terrainManager = Script.Get<TerrainManager>();
        textureArray = new Texture2DArray(textureSize, textureSize, terrainManager.terrainTypes.Length, textureFormat, true);
        for(int i = 0; i < terrainManager.terrainTypes.Length; i++) {
            textureArray.SetPixels(terrainManager.terrainTypes[i].texture.GetPixels(), i);
        }
        textureArray.anisoLevel = terrainAnisoLevel;
        textureArray.Apply();
    }

    public Texture2DArray TextureArray() {
        if (textureArray == null) {
            GenerateTextureArray();
        }

        return textureArray;
    }

    private Texture2DArray bumpMapArray;
    private void GenerateBumpMapArray() {
        TerrainManager terrainManager = Script.Get<TerrainManager>();
        bumpMapArray = new Texture2DArray(textureSize, textureSize, terrainManager.terrainTypes.Length, textureFormat, true);
        for(int i = 0; i < terrainManager.terrainTypes.Length; i++) {
            bumpMapArray.SetPixels(terrainManager.terrainTypes[i].bumpMap.GetPixels(), i);
        }
        bumpMapArray.anisoLevel = terrainAnisoLevel;
        bumpMapArray.Apply();
    }

    public Texture2DArray BumpMapArray() {
        if(bumpMapArray == null) {
            GenerateBumpMapArray();
        }

        return bumpMapArray;
    }

    public int RegionTypeTextureIndex(TerrainType terrainType) {
        TerrainManager terrainManager = Script.Get<TerrainManager>();


        for(int i = 0; i < terrainManager.terrainTypes.Length; i++) {
            if(terrainManager.terrainTypes[i] == terrainType) {
                return i;
            }
        }

        return -1;        
    }

    // Texture index of the water terrain type, for the terrain shader's water look (#45); -1 if there is none
    public int WaterTextureIndex() {
        return RegionTextureIndex(RegionType.Type.Water);
    }

    // Texture index of the Unknown terrain type: the look a tile has until the reveal front passes it (#47)
    public int UnknownTextureIndex() {
        return RegionTextureIndex(RegionType.Type.Unknown);
    }

    private int RegionTextureIndex(RegionType.Type regionType) {
        TerrainManager terrainManager = Script.Get<TerrainManager>();
        for(int i = 0; i < terrainManager.terrainTypes.Length; i++) {
            if(terrainManager.terrainTypes[i].regionType == regionType) {
                return i;
            }
        }
        return -1;
    }

    public float[] TexturePriorityList() {
        TerrainManager terrainManager = Script.Get<TerrainManager>();

        float[] priorityList = new float[terrainManager.terrainTypes.Length];

        for(int i = 0; i < terrainManager.terrainTypes.Length; i++) {
            priorityList[i] = terrainManager.terrainTypes[i].priority;
        }

        return priorityList;
    }

    // Height band per texture index for the terrain shader, in normalized height (#31). Regions stack Water < Land < Mountain;
    // the boundary between a region and the one above sits just above the lower region's plateau, so water stops at the water
    // surface, ground covers its plateau and banks, and rock starts where a cliff rises above the ground. Unknown has no band.
    const float regionBoundaryMargin = 0.01f;   // normalized; 1 world unit at the (10, 100, 10) container scale

    public void HeightBandLists(out float[] low, out float[] high) {
        TerrainManager terrainManager = Script.Get<TerrainManager>();
        MapGenerator mapGenerator = Script.Get<MapGenerator>();

        List<RegionType> regions = terrainManager.regionTypeMap.Values
            .Where(r => r.type != RegionType.Type.Unknown)
            .OrderBy(r => r.noiseBase)
            .ToList();

        Dictionary<RegionType.Type, Vector2> bands = new Dictionary<RegionType.Type, Vector2>();
        for(int i = 0; i < regions.Count; i++) {
            float bandLow = -1f;
            float bandHigh = 2f;

            if(i > 0) {
                RegionType below = regions[i - 1];
                bandLow = mapGenerator.NormalizedHeight(below.plateauAtBase ? below.noiseBase : below.noiseMax) + regionBoundaryMargin;
            }

            if(i < regions.Count - 1) {
                RegionType region = regions[i];
                bandHigh = mapGenerator.NormalizedHeight(region.plateauAtBase ? region.noiseBase : region.noiseMax) + regionBoundaryMargin;
            }

            bands[regions[i].type] = new Vector2(bandLow, bandHigh);
        }

        low = new float[terrainManager.terrainTypes.Length];
        high = new float[terrainManager.terrainTypes.Length];

        for(int i = 0; i < terrainManager.terrainTypes.Length; i++) {
            Vector2 band = bands.TryGetValue(terrainManager.terrainTypes[i].regionType, out Vector2 b) ? b : new Vector2(-1f, 2f);
            low[i] = band.x;
            high[i] = band.y;
        }
    }

    public float[] TextureScaleList() {
        TerrainManager terrainManager = Script.Get<TerrainManager>();

        float[] priorityList = new float[terrainManager.terrainTypes.Length];

        for(int i = 0; i < terrainManager.terrainTypes.Length; i++) {
            priorityList[i] = terrainManager.terrainTypes[i].textureScale;
        }

        return priorityList;
    }
}
