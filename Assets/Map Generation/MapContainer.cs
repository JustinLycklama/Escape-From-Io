using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public class MapContainerNeighbours {
    public MapContainer topMap, bottomMap, leftMap, rightMap;
    public MapContainer topLeftMap, topRightMap, bottomLeftMap, bottomRightMap;
}

public class MapContainer : MonoBehaviour, SelectionManagerDelegate, StatusEffectUpdateDelegate, IntervalActionDelegate {
    public Map map;

    public int mapX, mapY; // Virtual position within the maps manager
    public Rect mapRect; // World position within the Maps Manager

    public MapContainerNeighbours neighbours = new MapContainerNeighbours();

    MeshFilter cachedMeshFilter;
    MeshFilter meshFilter {
        get {
            if(cachedMeshFilter == null) {
                cachedMeshFilter = GetComponent<MeshFilter>();
            }

            return cachedMeshFilter;
        }
    }

    MeshRenderer cachedMeshRenderer;
    public MeshRenderer meshRenderer {
        get {
            if (cachedMeshRenderer == null) {
                cachedMeshRenderer = GetComponent<MeshRenderer>();
            }

            return cachedMeshRenderer;
        }
    }

    float[] textureIndexList;

    // Colliders
    const float colliderHighMultiplier = 2f;
    const int numCollidersPerTilePerAxis = 3;
    List<int> colliderIndexList = new List<int> { 2, 5, 9 };

    public bool isBuildingBoxColliders = false;
    BoxCollider[,][,] boxColliderArray;

    LayerMask boxColliderLayer;

    // Reveal (#47): when tiles come into sight, the terrain shader shows them as Unknown until a front spreading from where
    // sight opened passes over them. Per tile of the 7x7 layout (with overhang): the front's radius in world units (-1 = not
    // revealing) and its origin (world x, z). Neighbour containers mirror the radius on their overhang ring.
    public const float revealDuration = 3f;
    float[] revealRadius;
    Vector4[] revealOrigin;

    // Behaviours
    Constants constants;
    MapsManager mapsManager;
    MapGenerator mapGenerator;

    SelectionManager selectionManager;
    BuildingManager buildingManager;
    GameResourceManager gameResourceManager;
    PlayerBehaviour playerBehaviour;

    // Constants
    int featuresWidthPerMap;
    int featuresHeightPerMap;

    private void Awake() {
        constants = Script.Get<Constants>();
        mapsManager = Script.Get<MapsManager>();
        mapGenerator = Script.Get<MapGenerator>();

        selectionManager = Script.Get<SelectionManager>();
        buildingManager = Script.Get<BuildingManager>();
        gameResourceManager = Script.Get<GameResourceManager>();
        playerBehaviour = Script.Get<PlayerBehaviour>();

        selectionManager.RegisterForNotifications(this);
        boxColliderLayer = LayerMask.NameToLayer("TerrainBoxCollider");

        featuresWidthPerMap = constants.layoutMapWidth * constants.featuresPerLayoutPerAxis;
        featuresHeightPerMap = constants.layoutMapHeight * constants.featuresPerLayoutPerAxis;

        int mapWidthWithOverhang = constants.layoutMapWidth + 2;
        int mapHeightWithOverhang = constants.layoutMapHeight + 2;

        // -1 = no tile (overhang at the world edge); the terrain shader skips it when blending
        textureIndexList = new float[mapWidthWithOverhang * mapHeightWithOverhang];
        for(int i = 0; i < textureIndexList.Length; i++) {
            textureIndexList[i] = -1;
        }

        revealRadius = new float[mapWidthWithOverhang * mapHeightWithOverhang];
        revealOrigin = new Vector4[mapWidthWithOverhang * mapHeightWithOverhang];
        for(int i = 0; i < revealRadius.Length; i++) {
            revealRadius[i] = -1;
        }

        gameObject.isStatic = true;
    }

    private void OnDestroy() {
        try {
            selectionManager.EndNotifications(this);
            buildingManager.EndStatusEffectNotifications(this);
        } catch(NullReferenceException) {}
    }

    /*
     * Public 
     * */

    public override bool Equals(object obj) {
        var container = obj as MapContainer;
        return container != null &&
               base.Equals(obj) &&
               mapX == container.mapX &&
               mapY == container.mapY;
    }

    public override int GetHashCode() {
        var hashCode = -820503359;
        hashCode = hashCode * -1521134295 + base.GetHashCode();
        hashCode = hashCode * -1521134295 + mapX.GetHashCode();
        hashCode = hashCode * -1521134295 + mapY.GetHashCode();
        return hashCode;
    }

    public void SetMapPosition(int mapX, int mapY, Rect mapRect) {
        this.mapX = mapX;
        this.mapY = mapY;
        this.mapRect = mapRect;

        buildingManager.RegisterForStatusEffectNotifications(this);
    }

    public void setMap(Map map, bool withColliders = true) {

        if (this.map != null) {
            RemoveBoxColliders();
        }        

        this.map = map;
        map.mapContainer = this;

        map.CreateAllActionableItemOverrides();
        gameResourceManager.RegisterMapForMinerals(map);

        DrawMesh();

        if (withColliders == true) {
            Constants constants = Script.Get<Constants>();

            int width = map.mapWidth / map.featuresPerLayoutPerAxis;
            int height = map.mapHeight / map.featuresPerLayoutPerAxis;

            boxColliderArray = new BoxCollider[width, height][,];

            // Box colliders are created as tiles are revealed (StatusEffectMapUpdated)
            //StartCoroutine(AddBoxColliders());
        }

        SetupMaterialShader();

        map.transform.SetParent(this.transform, true);
        SetMapActive(false);
    }

    public void SetMapActive(bool state) {
        map.gameObject.SetActive(state);
    }

    public void DrawMesh() {
        Constants constants = Script.Get<Constants>();
        int f = constants.featuresPerLayoutPerAxis;

        Vector3[] normals = MeshGenerator.CalculateNormals(map.meshData, Script.Get<MapGenerator>().GetFinalNoiseMap(),
            mapX * constants.layoutMapWidth * f, mapY * constants.layoutMapHeight * f, transform.lossyScale, f);

        meshFilter.sharedMesh = map.meshData.FinalizeMesh(normals);
        meshRenderer.sharedMaterial.mainTexture = map.meshTexture;
    }

    public void UpdateMapOverhang() {
        Constants constants = Script.Get<Constants>();
        int f = constants.featuresPerLayoutPerAxis;
        MeshGenerator.UpdateMeshOverhang(map.meshData, Script.Get<MapGenerator>().GetFinalNoiseMap(),
            mapX * constants.layoutMapWidth * f, mapY * constants.layoutMapHeight * f);

        UpdateMaterialOverhangTextures();
        DrawMesh();
    }

    /*
    * IntervalActionDelegate Interface
    * */

    bool canCreateBox;
    public void PerformIntervalAction() {
        canCreateBox = true;
    }

    /*
     * Box Colliders
     * */

    private IEnumerator CreateBoxCollidersAtCoordinate(LayoutCoordinate layoutCoordinate, Action ended) {
        Constants constants = Script.Get<Constants>();

        if(boxColliderArray == null) {
            yield break;
        }

        int width = map.mapWidth / map.featuresPerLayoutPerAxis;
        int height = map.mapHeight / map.featuresPerLayoutPerAxis;

        float layoutSquareSizeX = map.featuresPerLayoutPerAxis;
        float layoutSquareSizeY = map.featuresPerLayoutPerAxis;

        float boxSizeX = layoutSquareSizeX / numCollidersPerTilePerAxis;
        float boxSizeY = layoutSquareSizeY / numCollidersPerTilePerAxis;

        float halfTotalWidth = layoutSquareSizeX * width / 2f;
        float halfTotalHeight = layoutSquareSizeY * height / 2f;

        int x = layoutCoordinate.x;
        int y = height - 1 - layoutCoordinate.y;

        float xPos = (x * layoutSquareSizeX - halfTotalWidth);
        float yPos = (y * layoutSquareSizeY - halfTotalHeight);

        // Sign up for IntervalActions
        IntervalActionPipeline pipeline = Script.Get<IntervalActionPipeline>();
        pipeline.Add(this);

        MapCoordinate[,] mapCoordinates = MapCoordinate.MapCoordinatesFromLayoutCoordinate(layoutCoordinate);

        Dictionary<MapCoordinate, float> cachedHeights = CacheHightsAround(layoutCoordinate);

        for(int w = 0; w < numCollidersPerTilePerAxis; w++) {
            for(int h = 0; h < numCollidersPerTilePerAxis; h++) {

                yield return new WaitUntil(delegate {
                    return canCreateBox;
                });

                canCreateBox = false;

                if(boxColliderArray[x, y] == null) {
                    boxColliderArray[x, y] = new BoxCollider[numCollidersPerTilePerAxis, numCollidersPerTilePerAxis];
                }

                if(boxColliderArray[x, y][w, h] != null) {
                    continue;
                }

                int sampleW = colliderIndexList[w];
                int sampleH = colliderIndexList[h];

                int realWorldH = constants.featuresPerLayoutPerAxis - 1 - sampleH;

                MapCoordinate mapCoordinate = mapCoordinates[sampleW, realWorldH];

                BoxCollider boxCollider = gameObject.AddComponent(typeof(BoxCollider)) as BoxCollider;

                boxCollider.gameObject.layer = boxColliderLayer;

                float wPos = (w * boxSizeX) + boxSizeX / 2f;
                float hPos = (h * boxSizeY) + boxSizeY / 2f;

                boxCollider.center = new Vector3(xPos + wPos, 0, yPos + hPos);
                boxCollider.size = new Vector3(boxSizeX, GetHeightAround(mapCoordinate, 5, cachedHeights) * colliderHighMultiplier, boxSizeY);

                boxColliderArray[x, y][w, h] = boxCollider;
            }
        }

        pipeline.Remove(this);
        ended();
    }

    private void RemoveBoxColliders() {
        if(boxColliderArray != null) {
            int width = boxColliderArray.GetLength(0);
            int height = boxColliderArray.GetLength(1);

            for(int x = 0; x < width; x++) {
                for(int y = 0; y < height; y++) {                    

                    foreach(BoxCollider collider in boxColliderArray[x, y]) {
                        DestroyImmediate(collider);
                    }
                }
            }
        } else {
            BoxCollider[] colliders = GetComponents<BoxCollider>();
            foreach(BoxCollider collider in colliders) {
                DestroyImmediate(collider);
            }
        }       
    }
    
    // True once a tile is revealed and has its colliders: that's what makes a tile clickable (#39)
    public bool HasCollidersAt(LayoutCoordinate layoutCoordinate) {
        if(boxColliderArray == null) {
            return false;
        }

        int y = (map.mapHeight / map.featuresPerLayoutPerAxis) - 1 - layoutCoordinate.y;
        return boxColliderArray[layoutCoordinate.x, y] != null;
    }

    public void ResizeBoxColliderAt(LayoutCoordinate layoutCoordinate) {

        if (boxColliderArray == null) {
            return;
        }

        MapCoordinate[,] mapCoordinates = MapCoordinate.MapCoordinatesFromLayoutCoordinate(layoutCoordinate);
        Dictionary<MapCoordinate, float> cachedHeights = CacheHightsAround(layoutCoordinate);
    
        int x = layoutCoordinate.x;
        int y = (map.mapHeight / map.featuresPerLayoutPerAxis) - 1 - layoutCoordinate.y;

        if (boxColliderArray[x, y] == null) {
            return;
        }

        for(int w = 0; w < numCollidersPerTilePerAxis; w++) {
            for(int h = 0; h < numCollidersPerTilePerAxis; h++) {

                BoxCollider boxCollider = boxColliderArray[x, y][w, h];

                if (boxCollider == null) {
                    continue;
                }

                int sampleW = colliderIndexList[w];
                int sampleH = colliderIndexList[h];

                int realWorldH = constants.featuresPerLayoutPerAxis - 1 - sampleH;

                MapCoordinate mapCoordinate = mapCoordinates[sampleW, realWorldH];

                boxCollider.size = new Vector3(boxCollider.size.x, GetHeightAround(mapCoordinate, 5, cachedHeights) * colliderHighMultiplier, boxCollider.size.z);
                boxColliderArray[x, y][w, h] = boxCollider;
            }
        }
    }

    private Dictionary<MapCoordinate, float> CacheHightsAround(LayoutCoordinate layoutCoordinate) {
        Dictionary<MapCoordinate, float> cachedHeights = new Dictionary<MapCoordinate, float>();

        foreach(MapCoordinate mapCoordinate in MapCoordinate.MapCoordinatesFromLayoutCoordinate(layoutCoordinate)) {
            cachedHeights[mapCoordinate] = mapCoordinate.mapContainer.map.getHeightAt(mapCoordinate);
        }

        return cachedHeights;
    }

    private float GetHeightAround(MapCoordinate mapCoordinate, int radius, Dictionary<MapCoordinate, float> cachedHeights) {
        float heightTotal = 0;        

        for(int x = - radius; x <= radius; x++) {
            for(int y = -radius; y <= radius; y++) {
                heightTotal += cachedHeights[mapCoordinate];
            }
        }

        int diameter = radius * 2 + 1;

        return heightTotal / (diameter * diameter);
    }

    /*
     * Textures and Overhang Updates
     * */

    private void UpdateMaterialOverhangTextures() {

        Constants constants = Script.Get<Constants>();
        Material mapMaterial = GetComponent<MeshRenderer>().sharedMaterial;

        TextureGenerator texGen = Script.Get<TextureGenerator>();

        int mapWidthWithOverhang = constants.layoutMapWidth + 2;
        int mapHeightWithOverhang = constants.layoutMapHeight + 2;

        // Left side

        // Left edge
        int x = 0;
        int y = 0;

        for(y = 0; y < constants.layoutMapHeight + 2; y++) {

            if(y == 0 && neighbours.topLeftMap != null) {
                LayoutCoordinate coordinate = new LayoutCoordinate(constants.layoutMapWidth - 1, constants.layoutMapHeight - 1, neighbours.topLeftMap);

                TerrainType terrain = neighbours.topLeftMap.map.GetTerrainAt(coordinate);
                textureIndexList[y * mapWidthWithOverhang] = texGen.RegionTypeTextureIndex(terrain);
            }

            if(y > 0 && y < constants.layoutMapHeight + 1 && neighbours.leftMap != null) {
                LayoutCoordinate coordinate = new LayoutCoordinate(constants.layoutMapWidth - 1, (y - 1), neighbours.leftMap);

                TerrainType terrain = neighbours.leftMap.map.GetTerrainAt(coordinate);
                textureIndexList[y * mapWidthWithOverhang] = texGen.RegionTypeTextureIndex(terrain);
            }

            if(y == constants.layoutMapHeight + 1 && neighbours.bottomLeftMap != null) {
                LayoutCoordinate coordinate = new LayoutCoordinate(constants.layoutMapWidth - 1, 0, neighbours.bottomLeftMap);

                TerrainType terrain = neighbours.bottomLeftMap.map.GetTerrainAt(coordinate);
                textureIndexList[y * mapWidthWithOverhang] = texGen.RegionTypeTextureIndex(terrain);
            }
        }

        // Right edge
        x = mapWidthWithOverhang - 1;

        for(y = 0; y < constants.layoutMapHeight + 2; y++) {
            if(y == 0 && neighbours.topRightMap != null) {
                LayoutCoordinate coordinate = new LayoutCoordinate(0, constants.layoutMapHeight - 1, neighbours.topRightMap);

                TerrainType terrain = neighbours.topRightMap.map.GetTerrainAt(coordinate);
                textureIndexList[y * mapWidthWithOverhang + x] = texGen.RegionTypeTextureIndex(terrain);
            }

            if(y > 0 && y < constants.layoutMapHeight + 1 && neighbours.rightMap != null) {
                LayoutCoordinate coordinate = new LayoutCoordinate(0, y - 1, neighbours.rightMap);

                TerrainType terrain = neighbours.rightMap.map.GetTerrainAt(coordinate);
                textureIndexList[y * mapWidthWithOverhang + x] = texGen.RegionTypeTextureIndex(terrain);
            }

            if(y == constants.layoutMapHeight + 1 && neighbours.bottomRightMap != null) {
                LayoutCoordinate coordinate = new LayoutCoordinate(0, 0, neighbours.bottomRightMap);

                if(neighbours.bottomRightMap.map == null) {
                }

                TerrainType terrain = neighbours.bottomRightMap.map.GetTerrainAt(coordinate);
                textureIndexList[y * mapWidthWithOverhang + x] = texGen.RegionTypeTextureIndex(terrain);
            }

        }

        // Top 
        y = 0;

        for(x = 1; x < constants.layoutMapWidth + 1; x++) {
            if(neighbours.topMap != null) {
                LayoutCoordinate coordinate = new LayoutCoordinate(x - 1, constants.layoutMapHeight - 1, neighbours.topMap);

                TerrainType terrain = neighbours.topMap.map.GetTerrainAt(coordinate);
                textureIndexList[y * mapWidthWithOverhang + x] = texGen.RegionTypeTextureIndex(terrain);
            }
        }
        
        //Bottom
        y = mapHeightWithOverhang - 1;

        for(x = 1; x < mapWidthWithOverhang - 1; x++) {
            if(neighbours.bottomMap != null) {
                LayoutCoordinate coordinate = new LayoutCoordinate(x - 1, 0, neighbours.bottomMap);

                TerrainType terrain = neighbours.bottomMap.map.GetTerrainAt(coordinate);
                textureIndexList[y * mapWidthWithOverhang + x] = texGen.RegionTypeTextureIndex(terrain);
            }
        }


        mapMaterial.SetFloatArray("layoutTextures", textureIndexList);
        SyncFogMaterial();
    }

    // Tile grid lines on the terrain (#34). Alpha is the strength (0 = off); use white (1, 1, 1, a) for light lines. Width in pixels.
    static readonly Color tileGridLineColor = new Color(0f, 0f, 0f, 0f);   // off (#36); 0.45 alpha gave visible dark lines
    const float tileGridLineWidth = 1.25f;

    private float[] isActionAtIndex = new float[10 * 10];
    public void SetupMaterialShader() {
        Constants constants = Script.Get<Constants>();
        Material mapMaterial = GetComponent<MeshRenderer>().sharedMaterial;

        mapMaterial.SetFloat("tileSize", constants.featuresPerLayoutPerAxis);

        int mapWidthWithOverhang = constants.layoutMapWidth + 2;
        int mapHeightWithOverhang = constants.layoutMapHeight + 2;

        mapMaterial.SetFloat("mapLayoutWidth", mapWidthWithOverhang);
        mapMaterial.SetFloat("mapLayoutHeight", mapHeightWithOverhang);


        mapMaterial.SetVector("mapLayout", new Vector2(mapWidthWithOverhang, mapHeightWithOverhang));

        float mapXOffsetLow = 0 - (constants.layoutMapWidth * constants.featuresPerLayoutPerAxis / 2f);
        float mapXOffsetHigh = constants.layoutMapWidth - (constants.layoutMapWidth * constants.featuresPerLayoutPerAxis / 2f);

        float mapYOffsetLow = 0 - (constants.layoutMapHeight * constants.featuresPerLayoutPerAxis / 2f);
        float mapYOffsetHigh = constants.layoutMapHeight - (constants.layoutMapHeight * constants.featuresPerLayoutPerAxis / 2f);

        mapMaterial.SetVector("mapOffset", new Vector4(mapXOffsetLow, mapXOffsetHigh, mapYOffsetLow, mapYOffsetHigh));

        TextureGenerator texGen = Script.Get<TextureGenerator>();

        UpdateShaderTerrainTextures();

        mapMaterial.SetFloatArray("indexPriority", texGen.TexturePriorityList());
        mapMaterial.SetFloatArray("indexScale", texGen.TextureScaleList());

        texGen.HeightBandLists(out float[] heightLow, out float[] heightHigh);
        mapMaterial.SetFloatArray("heightLow", heightLow);
        mapMaterial.SetFloatArray("heightHigh", heightHigh);

        mapMaterial.SetFloat("waterTextureIndex", texGen.WaterTextureIndex());   // #45
        mapMaterial.SetFloat("unknownTextureIndex", texGen.UnknownTextureIndex());   // #47

        // The fog overlay's scalars (#24). Uniforms that aren't material properties can't be read back, so set them here;
        // its arrays are copied by SyncFogMaterial.
        Material fogMaterial = FogMaterial();
        if(fogMaterial != null) {
            fogMaterial.SetFloat("tileSize", constants.featuresPerLayoutPerAxis);
            fogMaterial.SetVector("mapLayout", new Vector2(mapWidthWithOverhang, mapHeightWithOverhang));
            fogMaterial.SetVector("mapOffset", new Vector4(mapXOffsetLow, mapXOffsetHigh, mapYOffsetLow, mapYOffsetHigh));
            fogMaterial.SetFloat("unknownTextureIndex", texGen.UnknownTextureIndex());
        }

        PushReveal();   // also syncs the fog material's arrays

        mapMaterial.SetColor("gridLineColor", tileGridLineColor);
        mapMaterial.SetFloat("gridLineWidth", tileGridLineWidth);
        
        for(int x = 0; x < mapWidthWithOverhang; x++) {
            for(int y = 0; y < mapHeightWithOverhang; y++) {
                isActionAtIndex[y * mapWidthWithOverhang + x] = 0;
            }
        }

        mapMaterial.SetFloatArray("actionAtIndex", isActionAtIndex);

        Texture2DArray texturesArray = texGen.TextureArray();
        mapMaterial.SetTexture("baseTextures", texturesArray);

        Texture2DArray bumpArray = texGen.BumpMapArray();
        mapMaterial.SetTexture("bumpMapTextures", bumpArray);
    }

    public void UpdateShaderTerrainTextures() {
        Constants constants = Script.Get<Constants>();
        Material mapMaterial = GetComponent<MeshRenderer>().sharedMaterial;

        int mapWidthWithOverhang = constants.layoutMapWidth + 2;
        int mapHeightWithOverhang = constants.layoutMapHeight + 2;

        TextureGenerator texGen = Script.Get<TextureGenerator>();

        for(int y = 0; y < mapHeightWithOverhang; y++) {
            for(int x = 0; x < mapWidthWithOverhang; x++) {

                if(x == 0 || x == mapWidthWithOverhang - 1 || y == 0 || y == mapHeightWithOverhang - 1) {
                    continue;
                }

                LayoutCoordinate layoutCoordinate = new LayoutCoordinate(x - 1, y - 1, this);
                TerrainType terrain = map.GetTerrainAt(layoutCoordinate);

                textureIndexList[y * mapWidthWithOverhang + x] = texGen.RegionTypeTextureIndex(terrain);
            }
        }

        mapMaterial.SetFloatArray("layoutTextures", textureIndexList);
        SyncFogMaterial();
    }

    public void UpdateNeibourOverhangsForCoordinate(LayoutCoordinate coordinate) {
        int layoutWidth = constants.layoutMapWidth;
        int layoutHeight = constants.layoutMapHeight;

        // Update neibour overhang
        if(coordinate.x == layoutWidth - 1) {

            if(coordinate.y == 0) {
                if(neighbours.topRightMap != null) {
                    neighbours.topRightMap.UpdateMapOverhang();
                }
            } else if(coordinate.y == layoutHeight - 1) {
                if(neighbours.bottomRightMap != null) {
                    neighbours.bottomRightMap.UpdateMapOverhang();
                }
            }

            if(neighbours.rightMap != null) {
                neighbours.rightMap.UpdateMapOverhang();
            }
        }

        if(coordinate.y == layoutHeight - 1 && neighbours.bottomMap != null) {
            neighbours.bottomMap.UpdateMapOverhang();
        }

        // Left/top neighbours: their right/bottom overhang textures show our edge tiles (#26),
        // and their edge normals are computed from our heights (#25)
        if(coordinate.x == 0) {
            if(coordinate.y == 0 && neighbours.topLeftMap != null) {
                neighbours.topLeftMap.UpdateMapOverhang();
            } else if(coordinate.y == layoutHeight - 1 && neighbours.bottomLeftMap != null) {
                neighbours.bottomLeftMap.UpdateMapOverhang();
            }

            if(neighbours.leftMap != null) {
                neighbours.leftMap.UpdateMapOverhang();
            }
        }

        if(coordinate.y == 0 && neighbours.topMap != null) {
            neighbours.topMap.UpdateMapOverhang();
        }
    }

    /*
     * SelectionManagerDelegate Interface
     * */

    public void NotifyUpdateSelection(Selection selection) {
        Material mapMaterial = meshRenderer.material;

        if(selection != null && selection.selectionType == Selection.SelectionType.Terrain && selection.coordinate.mapContainer == this) {
            mapMaterial.SetFloat("hasSelection", 1);
            mapMaterial.SetVector("selection", new Vector2(selection.coordinate.x, selection.coordinate.y));
        } else {
            mapMaterial.SetFloat("hasSelection", 0);
            mapMaterial.SetVector("selection", new Vector2(-1, -1));
        }
    }

    public void NotifyUpdateActionAt(LayoutCoordinate layoutCoordinate) {
        Constants constants = Script.Get<Constants>();
        Material mapMaterial = GetComponent<MeshRenderer>().sharedMaterial;

        int mapWidthWithOverhang = constants.layoutMapWidth + 2;
        int mapHeightWithOverhang = constants.layoutMapHeight + 2;


        isActionAtIndex[((layoutCoordinate.y + 1) * mapWidthWithOverhang) + layoutCoordinate.x + 1] = map.associatedTasksCoordinateMap[layoutCoordinate.x, layoutCoordinate.y] == null ? 0f : 1f;
        mapMaterial.SetFloatArray("actionAtIndex", isActionAtIndex);
    }

    /*
     * StatusEffectUpdateDelegate Interface
     * */

    public void StatusEffectMapUpdated(BuildingEffectStatus[,] statusMap, List<KeyValuePair<int, int>> effectedIndicies) {

        int width = constants.layoutMapWidth;
        int height = constants.layoutMapHeight;

        List<KeyValuePair<LayoutCoordinate, TerrainType>> revealedTiles = new List<KeyValuePair<LayoutCoordinate, TerrainType>>();

        foreach(KeyValuePair<int, int> index in effectedIndicies) {
            int sampleX = index.Key;
            int sampleY = index.Value;

            int x = sampleX - (mapX * width);
            int y = sampleY - (mapY * height);

            if(x < 0 || x >= width || y < 0 || y >= height) {
                continue;
            }

            if((statusMap[sampleX, sampleY] & BuildingEffectStatus.Light) == BuildingEffectStatus.Light) {

                // TODO: Test if we need this?
                //if(gameObject.activeInHierarchy == false) { gameObject.SetActive(true); }

                // Terraform to known terrain type
                LayoutCoordinate coordinate = new LayoutCoordinate(x, y, this);
                TerrainType terrainType = mapGenerator.KnownTerrainTypeAtIndex(sampleX, sampleY);

                TerraformTarget terraformTarget = new TerraformTarget(coordinate, terrainType);
                terraformTarget.percentage = 1.0f;

                // Terraform to the original terrain type, data only (the last param): heights are already final (#28), so
                // nothing visible changes until RevealTiles updates the textures
                map.TerraformHeightMap(terraformTarget, true);

                revealedTiles.Add(new KeyValuePair<LayoutCoordinate, TerrainType>(coordinate, terrainType));
            }
        }

        if(revealedTiles.Count == 0) {
            return;
        }

        // Colliders make the tiles clickable (#39). They're built a few per frame and don't hold up the reveal (#47).
        int collidersBeingBuilt = 0;
        isBuildingBoxColliders = true;
        foreach(KeyValuePair<LayoutCoordinate, TerrainType> tile in revealedTiles) {
            collidersBeingBuilt++;
            StartCoroutine(CreateBoxCollidersAtCoordinate(tile.Key, () => {
                collidersBeingBuilt--;
                if(collidersBeingBuilt <= 0) {
                    isBuildingBoxColliders = false;
                }
            }));
        }

        // Every container receives the same global list, and each works out the front from all of it (not just its own
        // tiles), so the fronts of neighbouring containers line up into one
        List<Vector2> allCentres = new List<Vector2>();
        foreach(KeyValuePair<int, int> index in effectedIndicies) {
            if((statusMap[index.Key, index.Value] & BuildingEffectStatus.Light) != BuildingEffectStatus.Light) {
                continue;
            }

            MapContainer container = mapsManager.mapContainers.Find(m => m.mapX == index.Key / width && m.mapY == index.Value / height);
            if(container == null) {
                continue;
            }

            Vector3 centre = new WorldPosition(new MapCoordinate(new LayoutCoordinate(index.Key % width, index.Value % height, container))).vector3;
            allCentres.Add(new Vector2(centre.x, centre.z));
        }

        // The front spreads from where sight opened (the mined tile, the new tower), else from the middle of what's revealed
        Vector2 origin = Vector2.zero;
        if(buildingManager.sightChangeOrigin.HasValue) {
            Vector3 o = buildingManager.sightChangeOrigin.Value;
            origin = new Vector2(o.x, o.z);
        } else {
            foreach(Vector2 centre in allCentres) {
                origin += centre / allCentres.Count;
            }
        }

        // It starts where the nearest revealed tile begins and ends past the farthest corner
        float half = constants.featuresPerLayoutPerAxis * transform.lossyScale.x / 2f;
        float nearest = float.MaxValue, farthest = 0;
        foreach(Vector2 centre in allCentres) {
            Vector2 offset = new Vector2(Mathf.Abs(centre.x - origin.x), Mathf.Abs(centre.y - origin.y));
            nearest = Mathf.Min(nearest, Vector2.Max(offset - Vector2.one * half, Vector2.zero).magnitude);
            farthest = Mathf.Max(farthest, (offset + Vector2.one * half).magnitude);
        }

        StartCoroutine(RevealTiles(revealedTiles, origin, nearest, farthest + revealOvershoot));
    }

    /*
     * Reveal (#47)
     * */

    // Noise reach, line and trail in the terrain shader (revealNoiseReach + 4 x revealLineWidth + 2 x revealTrailLength): the
    // front must travel this far past the farthest corner before the last pixel is revealed and its glow has faded
    const float revealOvershoot = 45f + 10f + 40f;

    private IEnumerator RevealTiles(List<KeyValuePair<LayoutCoordinate, TerrainType>> tiles, Vector2 origin, float startRadius, float endRadius) {

        // Show them as Unknown first, then swap in the real textures underneath
        SetRevealRadius(tiles, startRadius, origin);

        // A frame later, so the texture update's own sight recalculation doesn't run inside this notification
        yield return null;

        UpdateMapOverhang();   // redraws; refreshes the overhang ring too (#35)
        foreach(KeyValuePair<LayoutCoordinate, TerrainType> tile in tiles) {
            map.UpdateTerrainAtLocation(tile.Key, tile.Value);
            UpdateNeibourOverhangsForCoordinate(tile.Key);
        }

        float progress = 0;
        while(progress < 1) {
            yield return null;

            if(playerBehaviour.gamePaused) {
                continue;
            }

            // If we are not even displaying this map, don't bother with the animation
            if(!map.gameObject.activeSelf) {
                progress = 1;
            }

            progress = Mathf.Min(1, progress + Time.deltaTime / revealDuration);

            // Constant speed: an ease out did all the visible spreading in the first third (#47)
            SetRevealRadius(tiles, Mathf.Lerp(startRadius, endRadius, progress), origin);
        }

        SetRevealRadius(tiles, -1, origin);
    }

    // Sets the front on these tiles, here and on the overhang ring of the neighbouring containers
    private void SetRevealRadius(List<KeyValuePair<LayoutCoordinate, TerrainType>> tiles, float radius, Vector2 origin) {
        MapContainer[] containers = { this, neighbours.topMap, neighbours.bottomMap, neighbours.leftMap, neighbours.rightMap,
            neighbours.topLeftMap, neighbours.topRightMap, neighbours.bottomLeftMap, neighbours.bottomRightMap };

        foreach(MapContainer container in containers) {
            if(container == null) {
                continue;
            }

            bool changed = false;
            foreach(KeyValuePair<LayoutCoordinate, TerrainType> tile in tiles) {
                int globalX = mapX * constants.layoutMapWidth + tile.Key.x;
                int globalY = mapY * constants.layoutMapHeight + tile.Key.y;
                changed |= container.SetRevealAt(globalX, globalY, radius, origin);
            }

            if(changed) {
                container.PushReveal();
            }
        }
    }

    // False if the tile isn't in this container or its overhang ring
    private bool SetRevealAt(int globalX, int globalY, float radius, Vector2 origin) {
        int x = globalX - mapX * constants.layoutMapWidth;
        int y = globalY - mapY * constants.layoutMapHeight;

        if(x < -1 || x > constants.layoutMapWidth || y < -1 || y > constants.layoutMapHeight) {
            return false;
        }

        int index = (y + 1) * (constants.layoutMapWidth + 2) + x + 1;
        revealRadius[index] = radius;
        revealOrigin[index] = new Vector4(origin.x, origin.y, 0, 0);
        return true;
    }

    private void PushReveal() {
        Material mapMaterial = meshRenderer.sharedMaterial;
        mapMaterial.SetFloatArray("revealRadius", revealRadius);
        mapMaterial.SetVectorArray("revealOrigin", revealOrigin);
        SyncFogMaterial();
    }

    /*
     * Fog of war (#24)
     * */

    // The fog overlay (the renderer's second material, TerrainFog.shader) blends the same tiles as the terrain, so it reads the
    // uniforms in TerrainCommon.cginc. The arrays are copied from the terrain material whenever one of them changes; the
    // scalars are set in SetupMaterialShader.
    static readonly string[] fogSharedFloatArrays = { "layoutTextures", "indexPriority", "heightLow", "heightHigh", "revealRadius" };

    private Material FogMaterial() {
        Material[] materials = meshRenderer.sharedMaterials;
        return materials.Length > 1 ? materials[1] : null;
    }

    private void SyncFogMaterial() {
        Material fog = FogMaterial();
        if(fog == null) {
            return;
        }

        Material terrain = meshRenderer.sharedMaterial;
        foreach(string name in fogSharedFloatArrays) {
            float[] values = terrain.GetFloatArray(name);
            if(values != null) {
                fog.SetFloatArray(name, values);
            }
        }
        Vector4[] origins = terrain.GetVectorArray("revealOrigin");
        if(origins != null) {
            fog.SetVectorArray("revealOrigin", origins);
        }
    }
}
