using System;
using System.Collections.Generic;
using CampusNavigation.Data;
using CampusNavigation.UI;
using UnityEngine;
using UnityEngine.Rendering;

namespace CampusNavigation.Admin
{
    /// <summary>
    /// Shows map nodes as markers on the ground (under MapRoot), joined by lines, while the admin is
    /// recording and in Edit Map mode. In Edit Map the admin can select a dot (tap), Move here,
    /// Delete, Undo, and Save or Cancel. Nothing is written to disk until Save.
    /// Positions come straight from CampusNode.localPosition, so markers follow MapRoot alignment.
    /// </summary>
    public class NodeEditor : MonoBehaviour
    {
        public static NodeEditor Instance { get; private set; }

        [Header("Visuals")]
        [Tooltip("Optional custom marker. Leave empty (recommended) to use plain spheres with one unlit colour per dot type. " +
                 "A custom prefab must not repaint itself (e.g. XR affordance/interactable prefabs), or selection colours won't show.")]
        [SerializeField] private GameObject markerPrefab;

        [Tooltip("Optional material for the lines between nodes. If empty, a plain unlit material in Line Color is used.")]
        [SerializeField] private Material lineMaterial;

        [Tooltip("Only nodes within this horizontal distance (meters) of the camera are shown.")]
        [SerializeField] private float showRadius = 40f;

        [Tooltip("Maximum number of node markers shown at once (nearest first).")]
        [SerializeField] private int maxMarkers = 200;

        [Tooltip("Seconds between visual refreshes.")]
        [SerializeField] private float refreshInterval = 0.5f;

        [SerializeField] private float lineWidth = 0.04f;

        [Tooltip("Diameter (meters) of the plain sphere markers.")]
        [SerializeField] private float fallbackMarkerSize = 0.25f;

        [Tooltip("Markers and lines are lifted this far (meters) above the node so they don't sink into the ground.")]
        [SerializeField] private float heightOffset = 0.05f;

        [Header("Colors")]
        [SerializeField] private Color waypointColor = new Color(0.78f, 0.78f, 0.80f, 1f);
        [SerializeField] private Color destinationColor = new Color(0.20f, 0.80f, 0.30f, 1f);
        [SerializeField] private Color anchorColor = new Color(0.20f, 0.50f, 1.00f, 1f);
        [SerializeField] private Color lastDotColor = new Color(1.00f, 0.85f, 0.10f, 1f);
        [SerializeField] private Color selectedColor = new Color(1.00f, 0.85f, 0.10f, 1f);
        [SerializeField] private Color lineColor = new Color(1f, 1f, 1f, 0.85f);

        [Header("References (optional, found automatically)")]
        [SerializeField] private Transform mapRoot;
        [SerializeField] private Transform arCameraTransform;
        [SerializeField] private NodeRecorder recorder;

        /// <summary>True while Edit Map mode is open.</summary>
        public bool IsEditing { get; private set; }

        /// <summary>Raised when Edit Map mode closes (Save, Cancel/Discard, or ExitEditMode()).</summary>
        public event Action OnEditModeExited;

        private Transform visualsRoot;
        private readonly List<GameObject> markerPool = new List<GameObject>();
        private readonly List<Renderer[]> markerRenderers = new List<Renderer[]>();
        private readonly List<LineRenderer> linePool = new List<LineRenderer>();
        private readonly List<KeyValuePair<CampusNode, float>> candidates = new List<KeyValuePair<CampusNode, float>>();
        private readonly Dictionary<string, CampusNode> nodeById = new Dictionary<string, CampusNode>();
        private readonly HashSet<string> shownIds = new HashSet<string>();
        private MaterialPropertyBlock propertyBlock;
        private readonly Dictionary<Color, Material> colorMaterials = new Dictionary<Color, Material>();
        private readonly List<bool> markerIsPlain = new List<bool>();
        private float refreshTimer;
        private bool visualsShown;

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(this);
                return;
            }
            Instance = this;
            propertyBlock = new MaterialPropertyBlock();
        }

        private void OnDestroy()
        {
            if (Instance == this)
                Instance = null;
            if (IsEditing)
                ScreenAwake.Release("editmap");
            if (visualsRoot != null)
                Destroy(visualsRoot.gameObject);
            foreach (Material m in colorMaterials.Values)
                if (m != null) Destroy(m);
            colorMaterials.Clear();
            DestroyToolbarTextures();
        }

        private void Update()
        {
            bool show = IsEditing || (ResolveRecorder() != null && recorder.IsRecording);
            if (!show)
            {
                if (visualsShown) HideAll();
                return;
            }

            refreshTimer -= Time.unscaledDeltaTime;
            if (visualsShown && refreshTimer > 0f)
                return;

            refreshTimer = refreshInterval;
            RefreshVisuals();
        }

        // ---------- Edit Map mode ----------

        private const float PICK_RADIUS_PIXELS = 70f;     // at 1080-wide reference; scaled with the screen
        private const float FAR_MOVE_WARNING_METERS = 10f;
        private const float DEFAULT_PHONE_HOLD_HEIGHT = 1.4f; // used only if no NodeRecorder exists

        // Nudge (Phase 3): small fixes by dragging the selected dot or tapping arrow buttons
        private const float NUDGE_STEP_METERS = 0.10f;        // per arrow tap
        private const float NUDGE_MAX_RADIUS_METERS = 1.5f;   // ring around where the dot was when selected
        private const float DRAG_MAX_DISTANCE_METERS = 8f;    // farther away, a tiny finger move is a big jump
        private const float DRAG_START_PIXELS = 20f;          // reference px (scaled); less than this is a tap

        private enum EditActionType { Move, Delete }

        /// <summary>One undoable edit. Everything needed to put the map back exactly.</summary>
        private class EditAction
        {
            public EditActionType type;
            public string nodeId;
            // Move
            public Vector3 oldPosition;
            public Dictionary<string, float> oldEdgeDistances;
            // Delete
            public CampusNode removedNode;
            public int removedNodeIndex;
            public List<KeyValuePair<int, CampusEdge>> removedEdges; // (original index, edge)
            public CampusEdge addedEdge;
        }

        private readonly List<EditAction> editActions = new List<EditAction>();
        private CampusMapData editingMap;
        private string selectedNodeId;
        private string editStatus = "";
        private bool confirmDeleteLandmark;
        private bool confirmDiscard;
        private readonly List<CampusNode> shownNodes = new List<CampusNode>();

        // Nudge state
        private string nudgeNodeId;
        private Vector3 nudgeOrigin;              // dot position when it was selected (centre of the ring)
        private EditAction activeNudgeAction;     // arrow taps/drags on the same selection merge into one Undo step
        private bool pointerDown;
        private bool pointerMoved;
        private Vector2 pointerDownPos;
        private bool dragging;
        private Vector3 dragStartHitLocal;
        private Vector3 dragStartNodePos;
        private LineRenderer nudgeRing;

        /// <summary>True when Edit Map has changes that have not been saved.</summary>
        public bool HasUnsavedChanges => IsEditing && editActions.Count > 0;

        /// <summary>Opens Edit Map mode. Not allowed while recording.</summary>
        public bool EnterEditMode()
        {
            if (ResolveRecorder() != null && recorder.IsRecording)
            {
                Debug.LogWarning("[NodeEditor] Stop recording before opening Edit Map.");
                return false;
            }

            CampusMapData map = MapDataManager.Instance != null ? MapDataManager.Instance.CurrentMap : null;
            if (map == null || map.nodes == null)
            {
                Debug.LogWarning("[NodeEditor] No map loaded.");
                return false;
            }

            IsEditing = true;
            ScreenAwake.Acquire("editmap"); // keep the screen on while fixing dots
            editingMap = map;
            editActions.Clear();
            selectedNodeId = null;
            confirmDeleteLandmark = false;
            confirmDiscard = false;
            editStatus = "Tap a dot to select it.";
            pointerDown = false;
            dragging = false;
            ResetNudge();
            refreshTimer = 0f; // refresh on the next frame
            Debug.Log("[NodeEditor] Edit Map opened.");
            return true;
        }

        /// <summary>
        /// Closes Edit Map mode. Unsaved changes are discarded (the map goes back to how it was when
        /// Edit Map opened). Raises OnEditModeExited.
        /// </summary>
        public void ExitEditMode()
        {
            if (!IsEditing) return;

            if (editActions.Count > 0)
            {
                int count = editActions.Count;
                while (editActions.Count > 0) UndoLastEdit(silent: true);
                Debug.Log($"[NodeEditor] Edit Map closed without saving: {count} change(s) discarded.");
            }
            CloseEditMode();
        }

        private void SaveAndExit()
        {
            int count = editActions.Count;
            if (count > 0 && MapDataManager.Instance != null && editingMap != null)
            {
                if (!MapDataManager.Instance.SaveMapToPersistentData(editingMap))
                {
                    editStatus = "Save failed. Your changes are still here; try again.";
                    return;
                }
                // Rebuild routing (A*) and QR validation with the edited map
                MapDataManager.Instance.SetCurrentMap(editingMap);
                Debug.Log($"[NodeEditor] Saved {count} change(s).");
            }
            editActions.Clear();
            CloseEditMode();
        }

        private void CloseEditMode()
        {
            IsEditing = false;
            ScreenAwake.Release("editmap");
            editingMap = null;
            selectedNodeId = null;
            confirmDeleteLandmark = false;
            confirmDiscard = false;
            HideAll();
            OnEditModeExited?.Invoke();
        }

        private CampusNode SelectedNode =>
            string.IsNullOrEmpty(selectedNodeId) || editingMap == null
                ? null
                : editingMap.nodes.Find(n => n.id == selectedNodeId);

        /// <summary>Selects the shown dot nearest to a screen point (pixels, top-left origin), or clears the selection.</summary>
        private void SelectAtScreenPoint(Vector2 screenPoint, float pickRadiusPixels)
        {
            Camera cam = arCameraTransform != null ? arCameraTransform.GetComponent<Camera>() : Camera.main;
            if (cam == null || mapRoot == null) return;

            CampusNode best = null;
            float bestDist = pickRadiusPixels;
            foreach (CampusNode node in shownNodes)
            {
                Vector3 world = mapRoot.TransformPoint(node.localPosition + Vector3.up * heightOffset);
                Vector3 sp = cam.WorldToScreenPoint(world);
                if (sp.z <= 0f) continue; // behind the camera
                Vector2 guiPoint = new Vector2(sp.x, Screen.height - sp.y);
                float d = Vector2.Distance(guiPoint, screenPoint);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = node;
                }
            }

            if (best != null)
            {
                selectedNodeId = best.id;
                editStatus = DescribeSelection(best)
                    + (best.nodeType == NodeType.QRAnchor ? "" : "\nSmall fix: drag the dot, or use the arrows (10 cm per tap).");
            }
            else
            {
                selectedNodeId = null;
                editStatus = "No dot there. Tap closer to a dot.";
            }
            confirmDeleteLandmark = false;
            ResetNudge();
            refreshTimer = 0f;
        }

        private string DescribeSelection(CampusNode node)
        {
            string kind = node.nodeType == NodeType.Destination ? "Landmark"
                        : node.nodeType == NodeType.QRAnchor ? "QR anchor"
                        : node.nodeType == NodeType.Intersection ? "Junction dot"
                        : "Path dot";
            string distance = TryGetCameraGroundLocalPosition(out Vector3 here)
                ? $" · {HorizontalDistance(here, node.localPosition):F1} m from you"
                : "";
            return $"{kind}{distance}";
        }

        // ----- Move here -----

        private void MoveSelectedHere()
        {
            CampusNode node = SelectedNode;
            if (node == null) return;

            if (node.nodeType == NodeType.QRAnchor)
            {
                editStatus = "QR anchors can't be moved here. Re-record them with Record QR Anchor.";
                return;
            }
            if (!TryGetCameraGroundLocalPosition(out Vector3 here))
            {
                editStatus = "Camera not available; can't move.";
                return;
            }

            float moved = HorizontalDistance(node.localPosition, here);
            EditAction action = new EditAction
            {
                type = EditActionType.Move,
                nodeId = node.id,
                oldPosition = node.localPosition,
                oldEdgeDistances = new Dictionary<string, float>(),
            };

            node.localPosition = here;
            foreach (CampusEdge edge in editingMap.edges)
            {
                if (edge.fromNodeId != node.id && edge.toNodeId != node.id) continue;
                action.oldEdgeDistances[edge.id] = edge.distance;
                RecalculateEdgeDistance(edge);
            }

            editActions.Add(action);
            editStatus = moved > FAR_MOVE_WARNING_METERS
                ? $"Moved {moved:F1} m. That's far: check it was the right dot (Undo if not)."
                : $"Moved {moved:F1} m.";
            ResetNudge(); // the ring re-centres on the new spot
            refreshTimer = 0f;
        }

        // ----- Delete -----

        private void RequestDeleteSelected()
        {
            CampusNode node = SelectedNode;
            if (node == null) return;

            if (!CanDelete(node, out string reason))
            {
                editStatus = reason;
                return;
            }

            if (node.nodeType == NodeType.Destination)
            {
                confirmDeleteLandmark = true; // confirmed in the toolbar
                return;
            }
            DeleteNode(node);
        }

        private bool CanDelete(CampusNode node, out string reason)
        {
            reason = null;
            if (node.nodeType == NodeType.QRAnchor)
            {
                reason = "QR anchors can't be deleted here. Re-record them with Record QR Anchor.";
                return false;
            }

            GetNeighbors(node.id, out List<CampusNode> walkway, out List<CampusNode> anchors);
            if (anchors.Count > 0)
            {
                reason = "A QR anchor is attached to this dot. Use Move here instead.";
                return false;
            }
            if (walkway.Count >= 3)
            {
                reason = $"This is a junction ({walkway.Count} paths meet). Deleting it would split them. Use Move here instead.";
                return false;
            }
            return true;
        }

        private void DeleteNode(CampusNode node)
        {
            GetNeighbors(node.id, out List<CampusNode> walkway, out _);

            EditAction action = new EditAction
            {
                type = EditActionType.Delete,
                nodeId = node.id,
                removedNode = node,
                removedNodeIndex = editingMap.nodes.IndexOf(node),
                removedEdges = new List<KeyValuePair<int, CampusEdge>>(),
            };

            // Remove its edges (remember their positions for Undo)
            for (int i = 0; i < editingMap.edges.Count; i++)
            {
                CampusEdge e = editingMap.edges[i];
                if (e.fromNodeId == node.id || e.toNodeId == node.id)
                    action.removedEdges.Add(new KeyValuePair<int, CampusEdge>(i, e));
            }
            for (int i = action.removedEdges.Count - 1; i >= 0; i--)
                editingMap.edges.RemoveAt(action.removedEdges[i].Key);
            editingMap.nodes.RemoveAt(action.removedNodeIndex);

            // A dot in the middle of a path: join its two neighbours so the path stays connected
            if (walkway.Count == 2 && !AreConnected(walkway[0].id, walkway[1].id))
            {
                bool accessible = true, stairs = false;
                foreach (var pair in action.removedEdges)
                {
                    accessible &= pair.Value.isAccessible;
                    stairs |= pair.Value.isStairs;
                }
                CampusEdge joined = new CampusEdge
                {
                    id = $"edge_{walkway[0].id}_{walkway[1].id}_{DateTime.Now.Ticks}",
                    fromNodeId = walkway[0].id,
                    toNodeId = walkway[1].id,
                    isAccessible = accessible,
                    isStairs = stairs,
                };
                RecalculateEdgeDistance(joined);
                editingMap.edges.Add(joined);
                action.addedEdge = joined;
            }

            editActions.Add(action);
            selectedNodeId = null;
            confirmDeleteLandmark = false;
            ResetNudge();
            editStatus = action.addedEdge != null
                ? $"Deleted {node.label}. Its two neighbours are now connected."
                : $"Deleted {node.label}.";
            refreshTimer = 0f;
        }

        // ----- Undo -----

        private void UndoLastEdit(bool silent = false)
        {
            if (editActions.Count == 0 || editingMap == null) return;
            EditAction action = editActions[editActions.Count - 1];
            editActions.RemoveAt(editActions.Count - 1);

            if (action.type == EditActionType.Move)
            {
                CampusNode node = editingMap.nodes.Find(n => n.id == action.nodeId);
                if (node != null) node.localPosition = action.oldPosition;
                foreach (CampusEdge edge in editingMap.edges)
                {
                    if (action.oldEdgeDistances.TryGetValue(edge.id, out float oldDistance))
                        edge.distance = oldDistance;
                }
                if (!silent) editStatus = "Undid move.";
            }
            else
            {
                if (action.addedEdge != null) editingMap.edges.Remove(action.addedEdge);
                int nodeIndex = Mathf.Clamp(action.removedNodeIndex, 0, editingMap.nodes.Count);
                editingMap.nodes.Insert(nodeIndex, action.removedNode);
                foreach (var pair in action.removedEdges) // ascending original indices
                    editingMap.edges.Insert(Mathf.Clamp(pair.Key, 0, editingMap.edges.Count), pair.Value);
                if (!silent) editStatus = $"Restored {action.removedNode.label}.";
            }
            ResetNudge();
            refreshTimer = 0f;
        }

        // ----- Nudge (drag + arrows) -----

        /// <summary>Re-centres the nudge ring on the selected dot and starts a new Undo step for the next nudge.</summary>
        private void ResetNudge()
        {
            activeNudgeAction = null;
            CampusNode node = SelectedNode;
            nudgeNodeId = node?.id;
            nudgeOrigin = node != null ? node.localPosition : Vector3.zero;
        }

        private bool CanNudge(CampusNode node) => node != null && node.nodeType != NodeType.QRAnchor;

        /// <summary>Starts (or continues) the Undo step for nudging this dot.</summary>
        private void BeginNudgeAction(CampusNode node)
        {
            if (nudgeNodeId != node.id) ResetNudge();

            bool continuing = activeNudgeAction != null
                              && activeNudgeAction.nodeId == node.id
                              && editActions.Count > 0
                              && editActions[editActions.Count - 1] == activeNudgeAction;
            if (continuing) return;

            EditAction action = new EditAction
            {
                type = EditActionType.Move,
                nodeId = node.id,
                oldPosition = node.localPosition,
                oldEdgeDistances = new Dictionary<string, float>(),
            };
            foreach (CampusEdge edge in editingMap.edges)
            {
                if (edge.fromNodeId == node.id || edge.toNodeId == node.id)
                    action.oldEdgeDistances[edge.id] = edge.distance;
            }
            editActions.Add(action);
            activeNudgeAction = action;
        }

        /// <summary>Moves the dot to a new ground position (height unchanged), kept inside the nudge ring.</summary>
        private void ApplyNudgePosition(CampusNode node, Vector3 desiredLocal)
        {
            Vector3 offset = desiredLocal - nudgeOrigin;
            offset.y = 0f;
            if (offset.magnitude > NUDGE_MAX_RADIUS_METERS)
                offset = offset.normalized * NUDGE_MAX_RADIUS_METERS;

            node.localPosition = new Vector3(nudgeOrigin.x + offset.x, node.localPosition.y, nudgeOrigin.z + offset.z);
            foreach (CampusEdge edge in editingMap.edges)
            {
                if (edge.fromNodeId == node.id || edge.toNodeId == node.id)
                    RecalculateEdgeDistance(edge);
            }

            bool atLimit = offset.magnitude >= NUDGE_MAX_RADIUS_METERS - 0.001f;
            editStatus = atLimit
                ? $"Nudged {offset.magnitude:F2} m (limit). For bigger moves, walk there and use Move here."
                : $"Nudged {offset.magnitude:F2} m from where it was.";
            refreshTimer = 0f;
        }

        /// <summary>Arrow buttons: 0 = left, 1 = forward, 2 = back, 3 = right, relative to where the camera faces.</summary>
        private void NudgeByArrow(int direction)
        {
            CampusNode node = SelectedNode;
            if (!CanNudge(node) || !ResolveReferences()) return;

            Vector3 forward = arCameraTransform.forward;
            forward.y = 0f;
            if (forward.sqrMagnitude < 1e-4f)
            {
                // Phone pointing straight down/up: use the camera's up vector as "forward"
                forward = arCameraTransform.up;
                forward.y = 0f;
            }
            if (forward.sqrMagnitude < 1e-4f) return;
            forward.Normalize();
            Vector3 right = Vector3.Cross(Vector3.up, forward);

            Vector3 worldStep;
            switch (direction)
            {
                case 0: worldStep = -right; break;
                case 1: worldStep = forward; break;
                case 2: worldStep = -forward; break;
                default: worldStep = right; break;
            }

            Vector3 localStep = mapRoot.InverseTransformDirection(worldStep);
            localStep.y = 0f;
            localStep = localStep.normalized * NUDGE_STEP_METERS;

            BeginNudgeAction(node);
            ApplyNudgePosition(node, node.localPosition + localStep);
        }

        private bool TryBeginDrag(Vector2 screenPoint)
        {
            CampusNode node = SelectedNode;
            if (!CanNudge(node) || !ResolveReferences()) return false;

            if (TryGetCameraGroundLocalPosition(out Vector3 here))
            {
                float distance = HorizontalDistance(here, node.localPosition);
                if (distance > DRAG_MAX_DISTANCE_METERS)
                {
                    editStatus = $"Walk closer to drag (within {DRAG_MAX_DISTANCE_METERS:F0} m). You're {distance:F0} m away.";
                    return false;
                }
            }

            float planeY = mapRoot.TransformPoint(node.localPosition).y;
            if (!TryRaycastGround(screenPoint, planeY, out Vector3 hitWorld)) return false;

            dragStartHitLocal = mapRoot.InverseTransformPoint(hitWorld);
            dragStartNodePos = node.localPosition;
            BeginNudgeAction(node);
            return true;
        }

        private void UpdateDrag(Vector2 screenPoint)
        {
            CampusNode node = SelectedNode;
            if (node == null) { dragging = false; return; }

            float planeY = mapRoot.TransformPoint(dragStartNodePos).y;
            if (!TryRaycastGround(screenPoint, planeY, out Vector3 hitWorld)) return;

            // Relative drag: the dot moves by as much as the finger's ground point moved
            Vector3 hitLocal = mapRoot.InverseTransformPoint(hitWorld);
            ApplyNudgePosition(node, dragStartNodePos + (hitLocal - dragStartHitLocal));
        }

        /// <summary>Where a screen point (pixels, top-left origin) hits a horizontal plane at world height planeY.</summary>
        private bool TryRaycastGround(Vector2 screenPoint, float planeY, out Vector3 hitWorld)
        {
            hitWorld = Vector3.zero;
            Camera cam = arCameraTransform != null ? arCameraTransform.GetComponent<Camera>() : Camera.main;
            if (cam == null) return false;

            Ray ray = cam.ScreenPointToRay(new Vector3(screenPoint.x, Screen.height - screenPoint.y, 0f));
            Plane ground = new Plane(Vector3.up, new Vector3(0f, planeY, 0f));
            if (!ground.Raycast(ray, out float enter) || enter <= 0f || enter > 50f)
                return false; // pointing at the sky, or too far to be useful

            hitWorld = ray.GetPoint(enter);
            return true;
        }

        private void UpdateNudgeRing()
        {
            CampusNode node = IsEditing ? SelectedNode : null;
            bool show = CanNudge(node) && nudgeNodeId == node.id && visualsRoot != null;
            if (!show)
            {
                if (nudgeRing != null && nudgeRing.gameObject.activeSelf) nudgeRing.gameObject.SetActive(false);
                return;
            }

            const int segments = 48;
            if (nudgeRing == null)
            {
                GameObject go = new GameObject("NudgeRing");
                go.transform.SetParent(visualsRoot, false);
                nudgeRing = go.AddComponent<LineRenderer>();
                nudgeRing.useWorldSpace = false;
                nudgeRing.loop = true;
                nudgeRing.positionCount = segments;
                nudgeRing.startWidth = nudgeRing.endWidth = lineWidth * 0.75f;
                nudgeRing.shadowCastingMode = ShadowCastingMode.Off;
                nudgeRing.receiveShadows = false;
                nudgeRing.sharedMaterial = GetColorMaterial(selectedColor);
            }

            for (int i = 0; i < segments; i++)
            {
                float a = i * Mathf.PI * 2f / segments;
                nudgeRing.SetPosition(i, nudgeOrigin + new Vector3(Mathf.Cos(a) * NUDGE_MAX_RADIUS_METERS, heightOffset, Mathf.Sin(a) * NUDGE_MAX_RADIUS_METERS));
            }
            if (!nudgeRing.gameObject.activeSelf) nudgeRing.gameObject.SetActive(true);
        }

        // ----- Helpers -----

        private void GetNeighbors(string nodeId, out List<CampusNode> walkway, out List<CampusNode> anchors)
        {
            walkway = new List<CampusNode>();
            anchors = new List<CampusNode>();
            foreach (CampusEdge e in editingMap.edges)
            {
                string otherId = e.fromNodeId == nodeId ? e.toNodeId : (e.toNodeId == nodeId ? e.fromNodeId : null);
                if (otherId == null) continue;
                CampusNode other = editingMap.nodes.Find(n => n.id == otherId);
                if (other == null) continue;
                if (other.nodeType == NodeType.QRAnchor) { if (!anchors.Contains(other)) anchors.Add(other); }
                else if (!walkway.Contains(other)) walkway.Add(other);
            }
        }

        private bool AreConnected(string a, string b)
        {
            return editingMap.edges.Exists(e =>
                (e.fromNodeId == a && e.toNodeId == b) || (e.fromNodeId == b && e.toNodeId == a));
        }

        private void RecalculateEdgeDistance(CampusEdge edge)
        {
            CampusNode from = editingMap.nodes.Find(n => n.id == edge.fromNodeId);
            CampusNode to = editingMap.nodes.Find(n => n.id == edge.toNodeId);
            if (from == null || to == null) return;
            edge.distance = Mathf.Max(0.1f, CampusMapData.CalculateNodeDistance(from, to));
        }

        /// <summary>Ground point under the AR camera in MapRoot-local space (same rule as recording).</summary>
        private bool TryGetCameraGroundLocalPosition(out Vector3 localPos)
        {
            localPos = Vector3.zero;
            if (!ResolveReferences()) return false;
            // Same phone height as recording, so "Move here" places a dot exactly where recording would
            float holdHeight = recorder != null ? recorder.PhoneHoldHeight : DEFAULT_PHONE_HOLD_HEIGHT;
            Vector3 groundWorld = arCameraTransform.position - Vector3.up * holdHeight;
            localPos = mapRoot.InverseTransformPoint(groundWorld);
            return true;
        }

        private static float HorizontalDistance(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x;
            float dz = a.z - b.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        // ---------- Visuals ----------

        private NodeRecorder ResolveRecorder()
        {
            if (recorder == null)
                recorder = NodeRecorder.Instance != null ? NodeRecorder.Instance : FindFirstObjectByType<NodeRecorder>();
            return recorder;
        }

        private bool ResolveReferences()
        {
            ResolveRecorder();
            if (mapRoot == null)
            {
                GameObject rootGo = GameObject.Find("MapRoot");
                if (rootGo != null) mapRoot = rootGo.transform;
            }
            if (arCameraTransform == null && Camera.main != null)
                arCameraTransform = Camera.main.transform;
            return mapRoot != null && arCameraTransform != null;
        }

        private void RefreshVisuals()
        {
            CampusMapData map = MapDataManager.Instance != null ? MapDataManager.Instance.CurrentMap : null;
            if (!ResolveReferences() || map == null || map.nodes == null)
            {
                if (visualsShown) HideAll();
                return;
            }

            EnsureVisualsRoot();

            // Nearest nodes within the radius (horizontal distance in MapRoot-local space)
            Vector3 camLocal = mapRoot.InverseTransformPoint(arCameraTransform.position);
            candidates.Clear();
            nodeById.Clear();
            foreach (CampusNode node in map.nodes)
            {
                if (node == null || string.IsNullOrEmpty(node.id)) continue;
                nodeById[node.id] = node;

                float dx = node.localPosition.x - camLocal.x;
                float dz = node.localPosition.z - camLocal.z;
                float d = Mathf.Sqrt(dx * dx + dz * dz);
                if (d <= showRadius)
                    candidates.Add(new KeyValuePair<CampusNode, float>(node, d));
            }
            candidates.Sort((a, b) => a.Value.CompareTo(b.Value));

            CampusNode lastDot = recorder != null ? recorder.LastRecordedNode : null;

            int count = Mathf.Min(candidates.Count, Mathf.Max(0, maxMarkers));
            shownIds.Clear();
            shownNodes.Clear();
            for (int i = 0; i < count; i++)
            {
                CampusNode node = candidates[i].Key;
                GameObject marker = GetMarker(i);
                marker.transform.localPosition = node.localPosition + Vector3.up * heightOffset;
                if (!marker.activeSelf) marker.SetActive(true);
                ApplyMarkerColor(i, ColorFor(node, lastDot));
                shownIds.Add(node.id);
                shownNodes.Add(node);
            }
            for (int i = count; i < markerPool.Count; i++)
            {
                if (markerPool[i] != null && markerPool[i].activeSelf) markerPool[i].SetActive(false);
            }

            // Lines for edges that touch a shown node
            int lineCount = 0;
            int maxLines = Mathf.Max(0, maxMarkers) * 2;
            if (map.edges != null)
            {
                foreach (CampusEdge edge in map.edges)
                {
                    if (lineCount >= maxLines) break;
                    if (edge == null) continue;
                    if (!shownIds.Contains(edge.fromNodeId) && !shownIds.Contains(edge.toNodeId)) continue;
                    if (!nodeById.TryGetValue(edge.fromNodeId, out CampusNode from)) continue;
                    if (!nodeById.TryGetValue(edge.toNodeId, out CampusNode to)) continue;

                    LineRenderer line = GetLine(lineCount);
                    line.SetPosition(0, from.localPosition + Vector3.up * heightOffset);
                    line.SetPosition(1, to.localPosition + Vector3.up * heightOffset);
                    if (!line.gameObject.activeSelf) line.gameObject.SetActive(true);
                    lineCount++;
                }
            }
            for (int i = lineCount; i < linePool.Count; i++)
            {
                if (linePool[i] != null && linePool[i].gameObject.activeSelf) linePool[i].gameObject.SetActive(false);
            }

            UpdateNudgeRing();
            visualsShown = true;
        }

        private Color ColorFor(CampusNode node, CampusNode lastDot)
        {
            if (IsEditing && node.id == selectedNodeId) return selectedColor;
            if (lastDot != null && node.id == lastDot.id) return lastDotColor;
            switch (node.nodeType)
            {
                case NodeType.Destination: return destinationColor;
                case NodeType.QRAnchor: return anchorColor;
                default: return waypointColor;
            }
        }

        private void EnsureVisualsRoot()
        {
            if (visualsRoot != null && visualsRoot.parent == mapRoot) return;

            if (visualsRoot != null) Destroy(visualsRoot.gameObject);
            markerPool.Clear();
            markerRenderers.Clear();
            markerIsPlain.Clear();
            linePool.Clear();
            nudgeRing = null; // destroyed with the old root

            GameObject root = new GameObject("NodeEditorVisuals");
            visualsRoot = root.transform;
            visualsRoot.SetParent(mapRoot, false);
            visualsRoot.localPosition = Vector3.zero;
            visualsRoot.localRotation = Quaternion.identity;
            visualsRoot.localScale = Vector3.one;
        }

        private GameObject GetMarker(int index)
        {
            while (markerPool.Count <= index)
            {
                markerPool.Add(null);
                markerRenderers.Add(null);
                markerIsPlain.Add(true);
            }

            if (markerPool[index] == null)
            {
                GameObject marker;
                bool plain = markerPrefab == null;
                if (!plain)
                {
                    marker = Instantiate(markerPrefab, visualsRoot);
                }
                else
                {
                    // Plain sphere: no collider, no interaction; its colour comes from its material
                    marker = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                    Collider col = marker.GetComponent<Collider>();
                    if (col != null) Destroy(col);
                    marker.transform.SetParent(visualsRoot, false);
                    marker.transform.localScale = Vector3.one * fallbackMarkerSize;
                    marker.GetComponent<Renderer>().sharedMaterial = GetColorMaterial(waypointColor);
                }
                markerIsPlain[index] = plain;
                marker.name = "NodeMarker";
                marker.transform.localRotation = Quaternion.identity;

                Renderer[] renderers = marker.GetComponentsInChildren<Renderer>(true);
                foreach (Renderer r in renderers)
                {
                    r.shadowCastingMode = ShadowCastingMode.Off;
                    r.receiveShadows = false;
                }

                markerPool[index] = marker;
                markerRenderers[index] = renderers;
            }
            return markerPool[index];
        }

        private LineRenderer GetLine(int index)
        {
            while (linePool.Count <= index)
                linePool.Add(null);

            if (linePool[index] == null)
            {
                GameObject go = new GameObject("NodeLink");
                go.transform.SetParent(visualsRoot, false);
                LineRenderer line = go.AddComponent<LineRenderer>();
                line.useWorldSpace = false;
                line.positionCount = 2;
                line.startWidth = line.endWidth = lineWidth;
                line.numCapVertices = 2;
                line.shadowCastingMode = ShadowCastingMode.Off;
                line.receiveShadows = false;
                line.sharedMaterial = lineMaterial != null ? lineMaterial : GetColorMaterial(lineColor);
                line.startColor = line.endColor = lineColor;
                linePool[index] = line;
            }
            return linePool[index];
        }

        /// <summary>
        /// Colours a marker. Plain spheres swap to the shared unlit material for that colour (nothing can
        /// override it); custom prefabs get a MaterialPropertyBlock instead.
        /// </summary>
        private void ApplyMarkerColor(int index, Color color)
        {
            Renderer[] renderers = markerRenderers[index];
            if (renderers == null) return;
            if (markerIsPlain[index])
            {
                Material mat = GetColorMaterial(color);
                foreach (Renderer r in renderers)
                    if (r != null && r.sharedMaterial != mat) r.sharedMaterial = mat;
            }
            else
            {
                SetColor(renderers, color);
            }
        }

        /// <summary>One unlit material per colour, shared by all markers/lines of that colour.</summary>
        private Material GetColorMaterial(Color color)
        {
            if (colorMaterials.TryGetValue(color, out Material cached) && cached != null)
                return cached;

            // URP Unlit if it is in the build; Sprites/Default is always included as a fallback
            Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null) shader = Shader.Find("Sprites/Default");
            if (shader == null)
            {
                Debug.LogWarning("[NodeEditor] No unlit shader found for node markers.");
                shader = Shader.Find("Hidden/InternalErrorShader");
            }

            Material mat = new Material(shader) { name = $"NodeEditor_{ColorUtility.ToHtmlStringRGB(color)}" };
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", color);
            colorMaterials[color] = mat;
            return mat;
        }

        private void SetColor(Renderer[] renderers, Color color)
        {
            if (renderers == null) return;
            if (propertyBlock == null) propertyBlock = new MaterialPropertyBlock();
            foreach (Renderer r in renderers)
            {
                if (r == null) continue;
                r.GetPropertyBlock(propertyBlock);
                propertyBlock.SetColor("_BaseColor", color); // URP Lit/Unlit
                propertyBlock.SetColor("_Color", color);     // Built-in / Sprites
                r.SetPropertyBlock(propertyBlock);
            }
        }

        private void HideAll()
        {
            foreach (GameObject marker in markerPool)
                if (marker != null && marker.activeSelf) marker.SetActive(false);
            foreach (LineRenderer line in linePool)
                if (line != null && line.gameObject.activeSelf) line.gameObject.SetActive(false);
            if (nudgeRing != null && nudgeRing.gameObject.activeSelf) nudgeRing.gameObject.SetActive(false);
            visualsShown = false;
            shownNodes.Clear();
        }

        // ---------- Edit Map toolbar (IMGUI) ----------

        private const float TB_MARGIN = 32f;
        private const float TB_PADDING = 32f;
        private const float TB_BUTTON_HEIGHT = 100f;
        private const float TB_GAP = 16f;

        private bool toolbarStylesReady;
        private GUIStyle toolbarCardStyle, toolbarTitleStyle, toolbarTextStyle;
        private GUIStyle tbPrimaryStyle, tbSecondaryStyle, tbDestructiveStyle, tbCancelStyle;
        private Texture2D toolbarCardTex, tbPrimaryTex, tbPrimaryPressedTex, tbSecondaryTex, tbSecondaryPressedTex;

        private void OnGUI()
        {
            if (!IsEditing) return;

            EnsureToolbarStyles();

            float scale = Mathf.Max(1f, Screen.width / 1080f);
            float sw = Screen.width / scale;
            float sh = Screen.height / scale;
            float bottomInset = Screen.safeArea.yMin / scale; // Screen.safeArea is bottom-origin

            CampusNode selected = SelectedNode;
            if (selected == null) selectedNodeId = null;

            // ----- Layout (reference units) -----
            float cardW = Mathf.Min(sw - 2f * TB_MARGIN, 960f);
            float innerW = cardW - 2f * TB_PADDING;

            string title;
            string text = editStatus;
            int rows; // button rows
            if (confirmDiscard)
            {
                title = "Discard changes?";
                text = $"{editActions.Count} unsaved change{(editActions.Count == 1 ? "" : "s")} will be lost.";
                rows = 1;
            }
            else if (confirmDeleteLandmark && selected != null)
            {
                title = $"Delete landmark '{selected.label}'?";
                text = "Its directory entry will no longer have a map point. Undo is available until you save.";
                rows = 1;
            }
            else
            {
                title = selected != null ? selected.label : "Edit Map";
                if (selected != null) text = editStatus;
                rows = selected != null ? 3 : 1;
            }

            float titleH = toolbarTitleStyle.CalcHeight(new GUIContent(title), innerW);
            float textH = string.IsNullOrEmpty(text) ? 0f : toolbarTextStyle.CalcHeight(new GUIContent(text), innerW);
            float cardH = TB_PADDING + titleH + (textH > 0f ? 10f + textH : 0f) + 24f
                          + rows * TB_BUTTON_HEIGHT + (rows - 1) * TB_GAP + TB_PADDING;
            Rect card = new Rect((sw - cardW) * 0.5f, sh - bottomInset - TB_MARGIN - cardH, cardW, cardH);

            // ----- Touches on the camera view (screen pixels, before the matrix) -----
            // Tap = select a dot. Drag with a dot selected = nudge it.
            Event e = Event.current;
            if (!confirmDiscard && !confirmDeleteLandmark)
            {
                Rect cardPixels = new Rect(card.x * scale, card.y * scale, card.width * scale, card.height * scale);
                switch (e.type)
                {
                    case EventType.MouseDown:
                        if (!cardPixels.Contains(e.mousePosition))
                        {
                            pointerDown = true;
                            pointerMoved = false;
                            dragging = false;
                            pointerDownPos = e.mousePosition;
                            e.Use();
                        }
                        break;

                    case EventType.MouseDrag:
                        if (pointerDown)
                        {
                            if (!pointerMoved && Vector2.Distance(e.mousePosition, pointerDownPos) > DRAG_START_PIXELS * scale)
                            {
                                pointerMoved = true;
                                dragging = TryBeginDrag(pointerDownPos);
                            }
                            if (dragging) UpdateDrag(e.mousePosition);
                            e.Use();
                        }
                        break;

                    case EventType.MouseUp:
                        if (pointerDown)
                        {
                            pointerDown = false;
                            if (!pointerMoved)
                                SelectAtScreenPoint(pointerDownPos, PICK_RADIUS_PIXELS * scale);
                            dragging = false;
                            e.Use();
                        }
                        break;
                }
            }

            Matrix4x4 origMatrix = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));

            GUI.Box(card, GUIContent.none, toolbarCardStyle);
            float x = card.x + TB_PADDING;
            float y = card.y + TB_PADDING;
            GUI.Label(new Rect(x, y, innerW, titleH), title, toolbarTitleStyle);
            y += titleH;
            if (textH > 0f)
            {
                y += 10f;
                GUI.Label(new Rect(x, y, innerW, textH), text, toolbarTextStyle);
                y += textH;
            }
            y += 24f;

            bool closed = false;
            if (confirmDiscard)
            {
                int c = ButtonRow(x, y, innerW,
                    ("Discard", tbDestructiveStyle, true),
                    ("Keep editing", tbCancelStyle, true));
                if (c == 0) { confirmDiscard = false; ExitEditMode(); closed = true; }
                else if (c == 1) confirmDiscard = false;
            }
            else if (confirmDeleteLandmark && selected != null)
            {
                int c = ButtonRow(x, y, innerW,
                    ("Delete", tbDestructiveStyle, true),
                    ("Cancel", tbCancelStyle, true));
                if (c == 0) DeleteNode(selected);
                else if (c == 1) confirmDeleteLandmark = false;
            }
            else
            {
                if (selected != null)
                {
                    bool isAnchor = selected.nodeType == NodeType.QRAnchor;
                    int c = ButtonRow(x, y, innerW,
                        ("Move here", tbSecondaryStyle, !isAnchor),
                        ("Delete", tbDestructiveStyle, !isAnchor),
                        ("Deselect", tbCancelStyle, true));
                    if (c == 0) MoveSelectedHere();
                    else if (c == 1) RequestDeleteSelected();
                    else if (c == 2) { selectedNodeId = null; editStatus = "Tap a dot to select it."; ResetNudge(); refreshTimer = 0f; }
                    y += TB_BUTTON_HEIGHT + TB_GAP;

                    // Nudge arrows: 10 cm per tap, relative to the direction the phone faces
                    int a = ButtonRow(x, y, innerW,
                        ("\u25C4 Left", tbSecondaryStyle, !isAnchor),
                        ("\u25B2 Fwd", tbSecondaryStyle, !isAnchor),
                        ("\u25BC Back", tbSecondaryStyle, !isAnchor),
                        ("Right \u25BA", tbSecondaryStyle, !isAnchor));
                    if (a >= 0 && SelectedNode != null) NudgeByArrow(a);
                    y += TB_BUTTON_HEIGHT + TB_GAP;
                }

                int b = ButtonRow(x, y, innerW,
                    ("Undo", tbSecondaryStyle, editActions.Count > 0),
                    ("Cancel", tbCancelStyle, true),
                    (editActions.Count > 0 ? "Save" : "Done", tbPrimaryStyle, true));
                if (b == 0) UndoLastEdit();
                else if (b == 1)
                {
                    if (editActions.Count > 0) confirmDiscard = true;
                    else { ExitEditMode(); closed = true; }
                }
                else if (b == 2) { SaveAndExit(); closed = !IsEditing; }
            }

            GUI.matrix = origMatrix;
            if (closed) return;
        }

        /// <summary>Draws buttons side by side across the given width. Returns the index tapped, or -1.</summary>
        private int ButtonRow(float x, float y, float width, params (string label, GUIStyle style, bool enabled)[] buttons)
        {
            int clicked = -1;
            float w = (width - (buttons.Length - 1) * TB_GAP) / buttons.Length;
            bool wasEnabled = GUI.enabled;
            for (int i = 0; i < buttons.Length; i++)
            {
                GUI.enabled = wasEnabled && buttons[i].enabled;
                Color oldColor = GUI.color;
                if (!buttons[i].enabled) GUI.color = new Color(1f, 1f, 1f, 0.4f);
                if (GUI.Button(new Rect(x + i * (w + TB_GAP), y, w, TB_BUTTON_HEIGHT), buttons[i].label, buttons[i].style))
                    clicked = i;
                GUI.color = oldColor;
            }
            GUI.enabled = wasEnabled;
            return clicked;
        }

        private void EnsureToolbarStyles()
        {
            if (toolbarStylesReady && toolbarCardTex != null) return;

            toolbarCardTex = MakeRoundedTexture(new Color32(0x1C, 0x1C, 0x1E, 0xF2), 36);
            tbPrimaryTex = MakeRoundedTexture(new Color32(0x2E, 0x7D, 0x32, 0xFF), 24);
            tbPrimaryPressedTex = MakeRoundedTexture(new Color32(0x1F, 0x5E, 0x22, 0xFF), 24);
            tbSecondaryTex = MakeRoundedTexture(new Color32(0x3A, 0x3A, 0x3C, 0xFF), 24);
            tbSecondaryPressedTex = MakeRoundedTexture(new Color32(0x2A, 0x2A, 0x2C, 0xFF), 24);

            toolbarCardStyle = new GUIStyle { border = new RectOffset(36, 36, 36, 36) };
            toolbarCardStyle.normal.background = toolbarCardTex;

            toolbarTitleStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 40, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, wordWrap = true,
            };
            toolbarTitleStyle.normal.textColor = Color.white;

            toolbarTextStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 30, alignment = TextAnchor.MiddleCenter, wordWrap = true, richText = false,
            };
            toolbarTextStyle.normal.textColor = new Color32(0xD1, 0xD1, 0xD6, 0xFF);

            tbPrimaryStyle = MakeButtonStyle(tbPrimaryTex, tbPrimaryPressedTex, Color.white, FontStyle.Bold);
            tbSecondaryStyle = MakeButtonStyle(tbSecondaryTex, tbSecondaryPressedTex, Color.white, FontStyle.Normal);
            tbDestructiveStyle = MakeButtonStyle(tbSecondaryTex, tbSecondaryPressedTex, new Color32(0xFF, 0x45, 0x3A, 0xFF), FontStyle.Bold);
            tbCancelStyle = MakeButtonStyle(null, tbSecondaryPressedTex, new Color32(0xD1, 0xD1, 0xD6, 0xFF), FontStyle.Normal);

            toolbarStylesReady = true;
        }

        private static GUIStyle MakeButtonStyle(Texture2D normal, Texture2D pressed, Color textColor, FontStyle fontStyle)
        {
            GUIStyle style = new GUIStyle
            {
                fontSize = 32,
                fontStyle = fontStyle,
                alignment = TextAnchor.MiddleCenter,
                wordWrap = false,
                clipping = TextClipping.Clip,
                padding = new RectOffset(12, 12, 0, 0),
                border = new RectOffset(24, 24, 24, 24),
            };
            style.normal.background = style.hover.background = style.focused.background = normal;
            style.active.background = pressed;
            style.normal.textColor = style.hover.textColor = style.focused.textColor = style.active.textColor = textColor;
            return style;
        }

        /// <summary>Rounded-rectangle texture for 9-slice drawing (GUIStyle.border = radius).</summary>
        private static Texture2D MakeRoundedTexture(Color color, int radius)
        {
            int size = radius * 2 + 2;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave,
            };
            Color[] pixels = new Color[size * size];
            for (int py = 0; py < size; py++)
            {
                for (int px = 0; px < size; px++)
                {
                    float cx = px < radius ? radius - 0.5f : (px >= size - radius ? size - radius - 0.5f : px + 0.5f);
                    float cy = py < radius ? radius - 0.5f : (py >= size - radius ? size - radius - 0.5f : py + 0.5f);
                    float d = Vector2.Distance(new Vector2(px + 0.5f, py + 0.5f), new Vector2(cx, cy));
                    float alpha = Mathf.Clamp01(radius - d + 0.5f);
                    pixels[py * size + px] = new Color(color.r, color.g, color.b, color.a * alpha);
                }
            }
            tex.SetPixels(pixels);
            tex.Apply();
            return tex;
        }

        private void DestroyToolbarTextures()
        {
            Texture2D[] textures = { toolbarCardTex, tbPrimaryTex, tbPrimaryPressedTex, tbSecondaryTex, tbSecondaryPressedTex };
            foreach (Texture2D tex in textures)
            {
                if (tex != null) Destroy(tex);
            }
            toolbarStylesReady = false;
        }
    }
}
