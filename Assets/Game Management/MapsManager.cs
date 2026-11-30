using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using System.Linq;

public interface TerrainUpdateDelegate {
    void NotifyTerrainUpdate(LayoutCoordinate layoutCoordinate);
}

public class MapsManager : MonoBehaviour {

    public GameObject mapBoundaryObject;

    [HideInInspector]
    public int horizontalMapCount;
    [HideInInspector]
    public int verticalMapCount;

    [HideInInspector]
    public Rect mapsBoundaries;

    [HideInInspector]
    public List<MapContainer> mapContainers;

    [HideInInspector]
    public MapContainer[,] mapContainer2d;

    private List<MapContainer> activeContainers;

    List<TerrainUpdateDelegate> terrainUpdateDelegates;

    void Awake() {
        mapContainers = new List<MapContainer>();
        activeContainers = new List<MapContainer>();
        terrainUpdateDelegates = new List<TerrainUpdateDelegate>();
    }
   
    // Manage Visible Maps
    IEnumerator UpdateVisibleMaps() {
        while(true) {
            yield return new WaitForSeconds(0.25f);

            Plane[] planes = GeometryUtility.CalculateFrustumPlanes(Camera.main);

            foreach(MapContainer container in mapContainers) {

                bool enabled = true;

                // If we are building box colliders, we cannot disable this object
                if(!container.isBuildingBoxColliders) {
                    enabled = GeometryUtility.TestPlanesAABB(planes, container.meshRenderer.bounds);
                }

                if(enabled && !activeContainers.Contains(container)) {

                    container.SetMapActive(true);
                    activeContainers.Add(container);
                } else if(!enabled && activeContainers.Contains(container)) {
                    container.SetMapActive(false);
                    activeContainers.Remove(container);
                }
            }
        }
    }

    public bool initialized { get; private set; } = false;
    public void InitializeMaps(int horizontalMaps, int verticalMaps) {
        Constants constants = Tag.Narrator.GetGameObject().GetComponent<Constants>();

        horizontalMapCount = horizontalMaps;
        verticalMapCount = verticalMaps;

        int mapWidth = constants.mapWidth;
        int mapHeight = constants.mapHeight;

        mapsBoundaries = new Rect(Vector2.zero, new Vector2(mapWidth * horizontalMapCount, mapHeight * verticalMapCount));

        mapContainers.Clear();
        mapContainer2d = new MapContainer[horizontalMaps, verticalMaps];

        float mapBoundaryHeight = 5;

        mapBoundaryObject.transform.localPosition = new Vector3(mapBoundaryObject.transform.localPosition.x, (mapBoundaryHeight /2.0f) * transform.localScale.y - 1, mapBoundaryObject.transform.localPosition.z);
        mapBoundaryObject.transform.localScale = new Vector3((mapWidth * horizontalMapCount + 2) * transform.localScale.x, mapBoundaryHeight * transform.localScale.y, (mapWidth * horizontalMapCount + 2) * transform.localScale.z);

        float mapEdgeX = mapsBoundaries.x - (mapsBoundaries.width / 2f);
        float mapEdgeY = mapsBoundaries.y - (mapsBoundaries.height / 2f);

        for(int x = 0; x < horizontalMaps; x++) {
            for(int y = 0; y < verticalMaps; y++) {
                // We need to create a Map Rect in MAPS MANAGER SPACE
                Vector2 mapPoint = new Vector2(mapEdgeX + (mapWidth * x), mapEdgeY + (mapHeight * (verticalMaps - 1 - y)));
                Rect mapRect = new Rect(mapPoint, new Vector2(mapWidth, mapHeight));

                GameObject mapContainerObject = new GameObject("Map Container " + x + ", " + y);
                MapContainer mapContainer = mapContainerObject.AddComponent<MapContainer>();

                MeshRenderer renderer = mapContainerObject.AddComponent<MeshRenderer>();
                mapContainerObject.AddComponent<MeshFilter>();

                // The terrain, and the fog of war drawn over it in the transparent queue (#24, see TerrainFog.shader)
                renderer.sharedMaterials = new Material[] {
                    new Material(Shader.Find("Custom/TerrainSelectionMobile")),
                    new Material(Shader.Find("Custom/TerrainFog"))
                };

                mapContainer.SetMapPosition(x, y, mapRect);

                Vector3 MapsManagerSpacePosition = new Vector3(mapPoint.x + (mapWidth / 2f), 0, mapPoint.y + (mapHeight / 2f));
                mapContainerObject.transform.position = transform.TransformPoint(MapsManagerSpacePosition);
                mapContainerObject.transform.localScale = transform.localScale;

                mapContainerObject.transform.SetParent(this.transform, true);

                mapContainer2d[x, y] = mapContainer;
                mapContainers.Add(mapContainer);
            }
        }

        // Second pass to setup map neibours
        for(int x = 0; x < horizontalMaps; x++) {
            for(int y = 0; y < verticalMaps; y++) {
                if (x > 0) {
                    mapContainer2d[x, y].neighbours.leftMap = mapContainer2d[x - 1, y];
                }

                if(x < horizontalMaps - 1) {
                    mapContainer2d[x, y].neighbours.rightMap = mapContainer2d[x + 1, y];
                }

                if (y > 0) {
                    mapContainer2d[x, y].neighbours.topMap = mapContainer2d[x, y - 1];

                    if(x > 0) {
                        mapContainer2d[x, y].neighbours.topLeftMap = mapContainer2d[x - 1, y - 1];
                    }

                    if(x < horizontalMaps - 1) {
                        mapContainer2d[x, y].neighbours.topRightMap = mapContainer2d[x + 1, y - 1];
                    }
                }

                if(y < verticalMaps - 1) {
                    mapContainer2d[x, y].neighbours.bottomMap = mapContainer2d[x, y + 1];

                    if(x > 0) {
                        mapContainer2d[x, y].neighbours.bottomLeftMap = mapContainer2d[x - 1, y + 1];
                    }

                    if(x < horizontalMaps - 1) {
                        mapContainer2d[x, y].neighbours.bottomRightMap = mapContainer2d[x + 1, y + 1];
                    }
                }
            }
        }

        initialized = true;
        StartCoroutine(UpdateVisibleMaps());
    }

    public bool AnyBoxColliderBeingBuilt() {
        return mapContainers.Where(c => c.isBuildingBoxColliders).Count() > 0;
    }

    public void AddTerrainUpdateDelegate(TerrainUpdateDelegate updateDelegate) {
        terrainUpdateDelegates.Add(updateDelegate);
    }

    public void RemoveTerrainUpdateDelegate(TerrainUpdateDelegate updateDelegate) {
        terrainUpdateDelegates.Remove(updateDelegate);
    }

    public void NotifyTerrainUpdateDelegates(LayoutCoordinate layoutCoordinate) {
        // Notify all users of path finding grid about ubdate
        foreach(TerrainUpdateDelegate updateDelegate in terrainUpdateDelegates) {
            updateDelegate.NotifyTerrainUpdate(layoutCoordinate);
        }
    }

    public float GetHeightAt(MapCoordinate mapCoordinate) {
        return mapCoordinate.mapContainer.map.getHeightAt(mapCoordinate);
    }

    public TerrainType GetTerrainAt(LayoutCoordinate layoutCoordinate) {
        return layoutCoordinate.mapContainer.map.GetTerrainAt(layoutCoordinate);
    }

    public Material GetMaterialForMap(LayoutCoordinate layoutCoordinate) {
        return layoutCoordinate.mapContainer.GetComponent<MeshRenderer>().material;
    }



    // MAP STRUCTS
    //public PathGridCoordinate PathGridCoordinateFromWorld(WorldPosition worldPosition) {

    public PathGridCoordinate PathGridCoordinateFromMapCoordinate(MapCoordinate mapCoordinate) {
        Constants constants = Tag.Narrator.GetGameObject().GetComponent<Constants>();

        float nodesPerMapWidth = (constants.nodesPerLayoutPerAxis * constants.layoutMapWidth);
        float nodesPerMapHeight = (constants.nodesPerLayoutPerAxis * constants.layoutMapHeight);

        float mapSpecificGridX = mapCoordinate.x / constants.featuresPerLayoutPerAxis * constants.nodesPerLayoutPerAxis;
        float mapSpecificGridY = mapCoordinate.y / constants.featuresPerLayoutPerAxis * constants.nodesPerLayoutPerAxis;

        mapSpecificGridX += mapCoordinate.mapContainer.mapX * nodesPerMapWidth;
        mapSpecificGridY += mapCoordinate.mapContainer.mapY * nodesPerMapHeight;

        return new PathGridCoordinate(mapSpecificGridX, mapSpecificGridY);
    }

    public MapCoordinate MapCoordinateFromPathGridCoordinate(PathGridCoordinate pathGridCoordinate) {
        Constants constants = Script.Get<Constants>();

        float mapCoordinateX = (pathGridCoordinate.x / constants.nodesPerLayoutPerAxis) * constants.featuresPerLayoutPerAxis;// - (mapsBoundaries.width / 2f);
        float mapCoordinateY = (pathGridCoordinate.y / constants.nodesPerLayoutPerAxis) * constants.featuresPerLayoutPerAxis;// + (mapsBoundaries.height / 2f);

        // This map coordinate doesn't take in to account the padding we want. For example:
        // given 10 features per layout and 3 nodes per layout, the center node (1 / 3 * 10) is at 3.33, and the last node it at 6. 
        // To center this, we should add padding of half of the node width.
        float nodeWidth = (constants.featuresPerLayoutPerAxis / constants.nodesPerLayoutPerAxis) / 2f;

        mapCoordinateX += nodeWidth;
        mapCoordinateY += nodeWidth;

        // If we are on Map (0,0) then the mapCoordinateX and Y are fine, but if we are on a different Map we have to scale the CoordinateX and Y relative to that map
        mapCoordinateX = mapCoordinateX % (constants.featuresPerLayoutPerAxis * constants.layoutMapWidth);
        mapCoordinateY = mapCoordinateY % (constants.featuresPerLayoutPerAxis * constants.layoutMapHeight);

        int mapContainerX = Mathf.FloorToInt(pathGridCoordinate.x / (constants.nodesPerLayoutPerAxis * constants.layoutMapWidth));
        int mapContainerY = Mathf.FloorToInt(pathGridCoordinate.y / (constants.nodesPerLayoutPerAxis * constants.layoutMapHeight));

        MapContainer mapContainer = mapContainer2d[mapContainerX, mapContainerY];

        return new MapCoordinate(mapCoordinateX, mapCoordinateY, mapContainer);

        // ----

        //// We do not know the coordinates for the map we are looking at right now, so we can't create a map coordinate
        ////Vector3 positionWorldSpace = transform.TransformPoint(currentPointObjectSpace);

        //// Now we create a mapCoordinate to figure out the height

        //// And we can finally send back the correct world position with height


        // --------------------

        // At this point we do not know the height yet, we do not know what map we are dealing with
        //Vector3 currentPointObjectSpace = new Vector3(x, mapContainer.map.getHeightAt(mapCoordinate), y);

        //// Do the calculation again with the correct height

    }

    public MapCoordinate MapCoordinateFromWorld(WorldPosition worldPosition) {
        Constants constants = Tag.Narrator.GetGameObject().GetComponent<Constants>();
        Vector3 localPosition = transform.InverseTransformPoint(worldPosition.vector3);
        Vector2 localPoint = new Vector2(localPosition.x, localPosition.z);

        MapContainer map = MapContainerForPoint(localPoint);

        Vector3 mapPosition = map.transform.InverseTransformPoint(worldPosition.vector3);

        float x = mapPosition.x + constants.mapWidth / 2f;
        float y = -mapPosition.z + constants.mapHeight / 2f;

        return new MapCoordinate(x, y, map);
    }

    // The tile whose visible surface a ray meets first (#39), or null if it misses the map. The per-tile box colliders use an
    // averaged height, so on slopes they picked the tile in front of or behind the one under the cursor. This marches the ray
    // through the terrain's height range against the real surface (MapGenerator.GetHeightAt, which matches the mesh) and
    // refines the crossing by bisection. Doesn't check whether the tile is revealed: see MapContainer.HasCollidersAt.
    public LayoutCoordinate? TileUnderRay(Ray ray) {
        if(mapContainers.Count == 0 || ray.direction.y >= 0) {
            return null;
        }

        MapGenerator mapGenerator = Script.Get<MapGenerator>();
        Transform containerTransform = mapContainers[0].transform;
        float bottom = containerTransform.position.y;
        float top = bottom + containerTransform.lossyScale.y;   // heights are normalized 0..1 in mesh space

        // Height of the point above the surface; positive (keep marching) off the map
        float AboveSurface(Vector3 point) {
            Vector3 local = transform.InverseTransformPoint(point);
            if(MapContainerForPoint(new Vector2(local.x, local.z)) == null) {
                return 1;
            }

            MapCoordinate coordinate = MapCoordinateFromWorld(new WorldPosition(point));
            return point.y - (bottom + mapGenerator.GetHeightAt(coordinate) * containerTransform.lossyScale.y);
        }

        const float step = 2f;   // world units; a height sample is 10 apart
        float start = Mathf.Max(0, (top - ray.origin.y) / ray.direction.y);
        float end = (bottom - ray.origin.y) / ray.direction.y;

        for(float distance = start; distance <= end + step; distance += step) {
            if(AboveSurface(ray.GetPoint(distance)) > 0) {
                continue;
            }

            float above = Mathf.Max(start, distance - step), below = distance;
            for(int i = 0; i < 10; i++) {
                float middle = (above + below) / 2f;
                if(AboveSurface(ray.GetPoint(middle)) > 0) { above = middle; } else { below = middle; }
            }

            Vector3 hit = ray.GetPoint(below);
            Vector3 local = transform.InverseTransformPoint(hit);
            if(MapContainerForPoint(new Vector2(local.x, local.z)) == null) {
                return null;
            }

            return new LayoutCoordinate(MapCoordinateFromWorld(new WorldPosition(hit)));
        }

        return null;
    }

    // Vector2 Point is in MapsManager Space, i.e the CONTAINER for all Map Objects, right before World Space
    private MapContainer MapContainerForPoint(Vector2 point) {
        Constants constants = Tag.Narrator.GetGameObject().GetComponent<Constants>();

        MapContainer map = null;
        for(int mapX = 0; mapX < horizontalMapCount; mapX++) {
            for(int mapY = 0; mapY < verticalMapCount; mapY++) {
                MapContainer mapContainer = mapContainer2d[mapX, mapY];

                if(mapContainer.mapRect.Contains(point)) {
                    return mapContainer2d[mapX, mapY];
                }
            }
        }

        for(int mapX = 0; mapX < horizontalMapCount; mapX++) {
            for(int mapY = 0; mapY < verticalMapCount; mapY++) {
                MapContainer mapContainer = mapContainer2d[mapX, mapY];

                if(mapContainer.mapRect.Contains(point)) {
                    return mapContainer2d[mapX, mapY];
                }
            }
        }

        return map;
    }

}
