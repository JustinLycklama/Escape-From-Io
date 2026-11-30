using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.UI;
using System.Linq;
using System.Collections;

public interface PlayerBehaviourUpdateDelegate {
    void PauseStateUpdated(bool paused);
}

public interface HotkeyDelegate {
    void HotKeyPressed(KeyCode key);
}

public class PlayerBehaviour : MonoBehaviour {

    private int UI_Layer;

    private const float maxCameraMovementSpeed = 200;
    private const float minCameraMovementSpeed = 50;

    private const float maxCameraAutoPanSpeed = 2;
    private const float minCameraAutoPanSpeed = 0.5f;

    private const float maxCameraAutoPanDistance = 200;
    private const float minCameraAutoPanDistance = 5;

    private const float cameraPanUIAlpha = 0.4f;

    [SerializeField]
    private AnimationCurve cameraAutoPanCurve;

    private const float maxCameraZoomPosition = 350;
    private const float minCameraZoomPosition = 150;

    // Default framing (#44): the camera looks down at 50° and the intro ends at 300 up (75% of the zoom range). It used to end
    // fully zoomed out at 350 and 40°, where robots were tiny and mountains hid more of the tiles behind them.
    public const float cameraPitch = 50f;
    public const float startZoomPercent = 0.75f;

    private const float cameraRotateSpeed = 100;

    LayerMask terrainLayer;

    SettingsPanel settingsPanel;
    GraphicRaycaster graphicRaycaster;
    [SerializeField] private CanvasGroup ui_canvas = null;

    public bool gamePaused { get; private set; }
    private bool playerPausedState = false;
    private bool internalPauseState = false;

    List<PlayerBehaviourUpdateDelegate> delegateList = new List<PlayerBehaviourUpdateDelegate>();

    // Pan and Input Control
    [SerializeField]
    private PanControlsPanel panContolPanel = null;

    // Object selection
    private Ray lastRay;
    private RaycastHit? lastHit;

    bool mouseIsDownOverUI = false;

    private Vector3 cameraForward;
    private Vector3 cameraRight;

    private Rect? _boundary = null;
    private Rect boundary {
        get {
            if (_boundary != null) {
                return _boundary.Value;

            }

            MapsManager mapsManager = Script.Get<MapsManager>();
            Rect newBoundary = mapsManager.mapsBoundaries;

            newBoundary.x -= newBoundary.width / 2.0f;
            newBoundary.y -= newBoundary.height / 2.0f;

            newBoundary.width /= 2.0f;
            newBoundary.height /= 2.0f;

            newBoundary.x *= mapsManager.transform.localScale.x;
            newBoundary.y *= mapsManager.transform.localScale.z;

            newBoundary.width *= mapsManager.transform.localScale.x;
            newBoundary.height *= mapsManager.transform.localScale.z;

            newBoundary.y -= 200;
            newBoundary.height -= 200;

            _boundary = newBoundary;

            return newBoundary;
        }
        
    }

    private void Start() {
        settingsPanel = Script.Get<SettingsPanel>();
        graphicRaycaster = Script.Get<UIManager>().GetComponent<GraphicRaycaster>();

        UI_Layer = LayerMask.NameToLayer("UI");
        terrainLayer = ~LayerMask.NameToLayer("TerrainBoxCollider");

        panContolPanel.UpdateHintVisibility();

        Camera.main.transform.rotation = Quaternion.Euler(cameraPitch, 0, 0);   // before caching the pan directions

        cameraForward = Camera.main.transform.forward;
        cameraForward.y = 0f;
        cameraForward.Normalize();

        cameraRight = Camera.main.transform.right;
        cameraRight.y = 0f;
        cameraRight.Normalize();
    }


    void Update() {
        Keyboard keyboard = Keyboard.current;
        Mouse mouse = Mouse.current;

        if (keyboard != null) {
            HotkeyInput(keyboard);
        }

        KeyboardPanInput(keyboard);

        if (mouse == null) {
            return;
        }

        Vector2 mousePosition = mouse.position.ReadValue();

        bool cameraAction = MouseDragPanInput(mouse, mousePosition);

        bool mouseDown = mouse.leftButton.wasPressedThisFrame;
        bool mouseUp = mouse.leftButton.wasReleasedThisFrame;

        if (mouseIsDownOverUI) {
            if (mouseUp) {
                mouseIsDownOverUI = false;
            }

            return;
        }

        // We want as little as possible to be done here, first check to see if mouse down or up, and we are not over UI
        if(mouseDown && IsOverUI(mousePosition)) {
            mouseIsDownOverUI = true;
            return;
        }

        cameraAction |= CameraZoom(mouse, mousePosition);

        // If we are manually moving the camera while the auto pan is happening, stop auto pan
        if(cameraAction && panCameraRoutine != null) {
            StopCoroutine(panCameraRoutine);
        }

        if(mouseDown) {
            Ray ray = Camera.main.ScreenPointToRay(mousePosition);
            SelectGameObject(ray);
        }
    }

    /*
     * Input Checks
     * */

    public bool IsOverUI(Vector3 inputPosition) {
        PointerEventData ped = new PointerEventData(null);
        ped.position = inputPosition;
        
        List<RaycastResult> results = new List<RaycastResult>();
        graphicRaycaster.Raycast(ped, results);

        return results.Where(res => res.gameObject.layer == UI_Layer).Count() > 0;
    }

    private void HotkeyInput(Keyboard keyboard) {
        foreach(KeyCode vKey in hotKeyListMap.Keys.ToArray()) {
            // The tutorial only allows Escape (settings menu); no other hotkeys
            if (TutorialManager.isTutorial && vKey != KeyCode.Escape) {
                continue;
            }

            KeyControl key = KeyControlFor(keyboard, vKey);
            if (key != null && key.wasReleasedThisFrame) {
                foreach(HotkeyDelegate keyDelegate in hotKeyListMap[vKey].ToArray()) {
                    keyDelegate.HotKeyPressed(vKey);
                }
            }
        }

        if (!TutorialManager.isTutorial && keyboard.spaceKey.wasReleasedThisFrame) {
            SetPlayerPauseState(!gamePaused);
        }
    }

    // Hotkey registrations use KeyCode; map them to Input System keys (letters, Space, Escape, Tab, arrows, AlphaN -> DigitN)
    private static KeyControl KeyControlFor(Keyboard keyboard, KeyCode keyCode) {
        string name = keyCode.ToString();
        if (name.StartsWith("Alpha")) {
            name = "Digit" + name.Substring("Alpha".Length);
        }

        if (System.Enum.TryParse(name, out Key key) && key != Key.None) {
            return keyboard[key];
        }

        return null;
    }

    List<Vector3> panVectors = new List<Vector3>();
    private void KeyboardPanInput(Keyboard keyboard) {

        panVectors.Clear();

        if (keyboard != null) {
            if(keyboard.dKey.isPressed || keyboard.rightArrowKey.isPressed) {
                panVectors.Add(cameraRight * maxCameraMovementSpeed);
            }
            if(keyboard.aKey.isPressed || keyboard.leftArrowKey.isPressed) {
                panVectors.Add(-cameraRight * maxCameraMovementSpeed);
            }
            if(keyboard.sKey.isPressed || keyboard.downArrowKey.isPressed) {
                panVectors.Add(-cameraForward * maxCameraMovementSpeed);
            }
            if(keyboard.wKey.isPressed || keyboard.upArrowKey.isPressed) {
                panVectors.Add(cameraForward * maxCameraMovementSpeed);
            }
        }

        // If we are manually panning while auto pan is on, stop auto pan
        if(panVectors.Count > 0 && panCameraRoutine != null) {
            StopCoroutine(panCameraRoutine);
        }

        foreach(Vector3 vector in panVectors) {
            PanByVector(vector);
        }
    }

    // Middle-mouse drag pans the camera, grabbing the ground: the map follows the cursor. Returns true while dragging.
    private bool MouseDragPanInput(Mouse mouse, Vector2 mousePosition) {
        if (!mouse.middleButton.isPressed) {
            lastDragPosition = null;
            return false;
        }

        if (lastDragPosition.HasValue) {
            Vector2 delta = mousePosition - lastDragPosition.Value;
            Vector3 move = -(cameraRight * delta.x + cameraForward * delta.y) * dragPanWorldUnitsPerPixel;
            Vector3 anticipated = Camera.main.transform.position + move;

            if (IsPositionWithinBoundary(anticipated)) {
                Camera.main.transform.Translate(move, Space.World);
            }
        }

        lastDragPosition = mousePosition;
        return true;
    }

    private Vector2? lastDragPosition = null;
    private const float dragPanWorldUnitsPerPixel = 0.6f;

    // Returns true if zooming should interrupt an automatic camera pan
    private bool CameraZoom(Mouse mouse, Vector2 mousePosition) {
        float scroll = mouse.scroll.ReadValue().y;
        if (scroll == 0 || IsOverUI(mousePosition)) {
            return false;
        }

        // One wheel notch is +-120 on Windows (or +-1 when normalized); legacy code zoomed 10 units per notch
        float notches = Mathf.Abs(scroll) >= 10f ? scroll / 120f : scroll;
        Zoom(notches * 10f);

        return true;
    }

    // Enact motion on camera. Uses unscaled time so camera speed is independent of game speed and pause.
    private void PanByVector(Vector3 vector) {

        Vector3 translation = vector * Time.unscaledDeltaTime;
        Vector3 cameraAnticipatedLocation = Camera.main.transform.position + vector;

        if (IsPositionWithinBoundary(cameraAnticipatedLocation)) {
            Camera.main.transform.Translate(translation, Space.World);
        } else {
        }
    }

    private void PanToLocation(Vector3 position) {

        if(IsPositionWithinBoundary(position)) {
            Camera.main.transform.position = position;
        }
    }

    private void Zoom(float increment) {

        var cameraUp = Camera.main.transform.forward;
        cameraUp.Normalize();

        cameraUp *= increment;

        Vector3 translation = cameraUp * maxCameraMovementSpeed * Time.unscaledDeltaTime;
        Vector3 cameraAnticipatedLocation = Camera.main.transform.position + translation;

        if (IsPositionWithinBoundary(cameraAnticipatedLocation)) {
            Camera.main.transform.Translate(translation, Space.World);
        }
    }

    private bool IsPositionWithinBoundary(Vector3 position) {
        if (position.y >= minCameraZoomPosition && position.y <= maxCameraZoomPosition &&   // inclusive: a pan to full zoom (350) was refused
            position.x > boundary.x && position.x < boundary.width &&
            position.z > boundary.y && position.z < boundary.height) {
            return true;
        }

        return false;
    }

    private void SelectGameObject(Ray ray) {

        RaycastHit hit;

        lastRay = ray;
        SelectionManager selectionManager = Script.Get<SelectionManager>();

        // Select the tile whose visible surface is under the cursor (#39), if it's revealed. Picking by the box collider the
        // ray hit selected a neighbouring tile on slopes, because the boxes use an averaged height.
        LayoutCoordinate? tile = Script.Get<MapsManager>().TileUnderRay(ray);
        if(tile.HasValue && tile.Value.mapContainer.HasCollidersAt(tile.Value)) {
            selectionManager.SelectTerrain(tile.Value);
            return;
        }

        if(Physics.Raycast(ray, out hit, Mathf.Infinity, terrainLayer)) {
            lastHit = hit;

            //// Select a unit

            // Deselect everything when something other than terrain was clicked
            if(hit.transform.GetComponent<MapContainer>() == null) {
                selectionManager.RemoveSelection();
            }
        }
    }

    /*
     * Public
     * */

    public void PanCameraToTask(MasterGameTask masterGameTask) {
        GameTask firsGameTaskWithActionItem = null;

        foreach(GameTask gameTask in masterGameTask.childGameTasks) {
            if(gameTask.actionItem != null) {
                firsGameTaskWithActionItem = gameTask;
                break;
            }
        }

        if(firsGameTaskWithActionItem != null) {
            PanCameraToPosition(firsGameTaskWithActionItem.target.vector3);
        }
    }

    public void PanCameraToUnit(Unit unit) {
        if(unit != null) {
            PanCameraToPosition(unit.transform.position);
        }
    }


    private Vector3 GetCameraScenePositionForPan(Vector3 panToPosition, float? heightPercent = null) {
        float cameraHeight = Camera.main.transform.position.y;

        if(heightPercent.HasValue) {
            cameraHeight = Mathf.Lerp(minCameraZoomPosition, maxCameraZoomPosition, heightPercent.Value);
        }

        // Pull back so the camera looks straight at the target (#44): the pullback used to equal the height, which only
        // roughly centred the target at the old 40° pitch
        float CameraPullBack = -(cameraHeight - panToPosition.y) / Mathf.Tan(cameraPitch * Mathf.Deg2Rad);

        Vector3 newCameraPosition = panToPosition + new Vector3(0, 0, CameraPullBack);
        newCameraPosition.y = cameraHeight;

        return newCameraPosition;
    }

    public void PanCameraToPosition(Vector3 position, float? heightPercent = null, bool animated = true) {

        Vector3 newCameraPosition = GetCameraScenePositionForPan(position, heightPercent);

        if (animated) {
            if (panCameraRoutine != null) {
                StopCoroutine(panCameraRoutine);            
            }

            panCameraRoutine = StartCoroutine(PanCameraAnimated(newCameraPosition));
        } else {
            PanToLocation(newCameraPosition);
        }
    }

    private Coroutine panCameraRoutine;
    private IEnumerator PanCameraAnimated(Vector3 targetPosition) {

        Vector3 originalPosition = Camera.main.transform.position;
        float distance = Vector3.Distance(originalPosition, targetPosition);

        Vector3 direction = targetPosition - originalPosition;
        float totalDistance = 0;

        while(distance > minCameraAutoPanDistance) {
            float percentOfDistance = Mathf.InverseLerp(minCameraAutoPanDistance, maxCameraAutoPanDistance, distance);
            float cameraSpeed = Mathf.Lerp(minCameraAutoPanSpeed, maxCameraAutoPanSpeed, percentOfDistance);

            totalDistance += cameraSpeed * Time.deltaTime;

            if (totalDistance > 1) {
                totalDistance = 1;
            }

            PanToLocation(Vector3.Lerp(originalPosition, targetPosition, totalDistance));

            yield return null;

            distance = Vector3.Distance(Camera.main.transform.position, targetPosition);
        }
    }

    /*
     * Menu paused state if used when a non player has requested a pause. 
     * When we return from our 'internal' paused state, we return to the state the player had, which could also be paused
     * */
    public void SetInternalPause(bool paused) {
        internalPauseState = paused;
        EnactPauseUpdate();
    }

    public void SetPlayerPauseState(bool paused) {
        playerPausedState = paused;
        EnactPauseUpdate();
    }

    /*
     * Helpers
     * */

    private void EnactPauseUpdate() {
        bool oldPausedState = gamePaused;
        gamePaused = playerPausedState || internalPauseState;

        if(oldPausedState != gamePaused) {
            NotifyAllPlayerBehaviourUpdate();
        }
    }


    /*
     * HotkeyDelegate Interface
     * */

    private Dictionary<KeyCode, List<HotkeyDelegate>> hotKeyListMap = new Dictionary<KeyCode, List<HotkeyDelegate>>();

    public void AddHotKeyDelegate(KeyCode key, HotkeyDelegate keyDelegate) {
        if(!hotKeyListMap.ContainsKey(key)) {
            hotKeyListMap[key] = new List<HotkeyDelegate>();
        }

        List<HotkeyDelegate> list = hotKeyListMap[key];
        list.Add(keyDelegate);
    }
    
    public void RemoveHotKeyDelegate(HotkeyDelegate keyDelegate) {
        foreach(List<HotkeyDelegate> delegateList in hotKeyListMap.Values) {
            delegateList.Remove(keyDelegate);
        }
    }

    /*
     PlayerBehaviourUpdateDelegate Interface
    * */

    public void RegisterForPlayerBehaviourNotifications(PlayerBehaviourUpdateDelegate notificationDelegate) {
        delegateList.Add(notificationDelegate);

        notificationDelegate.PauseStateUpdated(gamePaused);
    }

    public void EndPlayerBehaviourNotifications(PlayerBehaviourUpdateDelegate notificationDelegate) {
        delegateList.Remove(notificationDelegate);
    }

    public void NotifyAllPlayerBehaviourUpdate() {
        foreach(PlayerBehaviourUpdateDelegate updateDelegate in delegateList) {
            updateDelegate.PauseStateUpdated(gamePaused);
        }
    }
}
