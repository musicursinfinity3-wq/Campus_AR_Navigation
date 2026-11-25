using System;
using System.Collections;
using System.Collections.Generic;
using CampusNavigation.Data;
using CampusNavigation.Localization;
using CampusNavigation.UI;
using UnityEngine;
using UnityEngine.XR.ARFoundation;

namespace CampusNavigation.Admin
{
    public class NodeRecorder : MonoBehaviour
    {
        public static NodeRecorder Instance { get; private set; }

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }
            Instance = this;
        }

        [Header("Recording Parameters")]
        [Tooltip("Distance in meters walked (measured by AR tracking) between auto-dropped breadcrumbs.")]
        [SerializeField]
        private float nodeDropInterval = 3.0f;
        public float NodeDropInterval => nodeDropInterval;

        [Tooltip("Height of marker center above ground, meters.")]
        [SerializeField] private float markerMountHeight = 1.4f;

        [Tooltip("Camera height above ground, meters, while the phone is held for recording. Nodes are placed this far below the camera.")]
        [SerializeField] private float phoneHoldHeight = 1.4f;

        /// <summary>Camera height above ground used to find the ground point under the phone.</summary>
        public float PhoneHoldHeight => phoneHoldHeight;

        [Tooltip("Mark Landmark places the landmark this many meters in front of the phone (along the ground, in the direction the phone faces), e.g. at the door you are facing. 0 = where you stand.")]
        [SerializeField]
        [Range(0f, 5f)]
        private float landmarkForwardOffset = 1.5f;

        // Graph-hygiene exclusions shared by LinkToNearestJunction and SplitNearestEdge
        private const int RECENT_NODE_EXCLUSION_COUNT = 5;
        private const int NEARBY_HOP_EXCLUSION = 3;
        // A final "end here" node closer than this to the last breadcrumb adds nothing
        private const float MIN_FINAL_NODE_DISTANCE = 1.0f;

        [Header("Graph Stitching Settings")]
        [Tooltip("Search radius in meters when manually linking to an existing nearby junction.")]
        [SerializeField]
        private float manualJunctionLinkRadius = 12.0f;

        [Tooltip("When a new recording session starts without a chosen resume node, its first node is joined to the nearest existing path node within this radius (meters).")]
        [SerializeField]
        private float autoJoinRadius = 5.0f;

        [Header("References")]
        [Tooltip("Reference to the AR Camera. If null, Camera.main is used.")]
        [SerializeField]
        private Transform arCameraTransform;

        [Tooltip("The parent container transform for navigation nodes (MapRoot). Coordinates will be recorded in MapRoot local space.")]
        [SerializeField]
        private Transform mapRoot;

        [Header("Visualization (Optional)")]
        [Tooltip("Visual prefab dropped at each node position during recording.")]
        [SerializeField]
        private GameObject nodeDebugMarkerPrefab;

        // Recording state
        public bool IsRecording { get; private set; }
        public bool IsDialogOpen { get; set; } // Flag to pause auto-drop while dialogs are open
        public int RecordedNodeCount => currentRecordedMap?.nodes.Count ?? 0;

        /// <summary>The node the next breadcrumb will connect from (null when not recording).</summary>
        public CampusNode LastRecordedNode => IsRecording ? lastRecordedNode : null;

        /// <summary>Marker prefab used for node visuals (NodeEditor reuses it).</summary>
        public GameObject NodeMarkerPrefab => nodeDebugMarkerPrefab;

        /// <summary>True after Undo Last Dot: no breadcrumbs drop until ResumeBreadcrumbs().</summary>
        public bool IsBreadcrumbPaused { get; private set; }

        /// <summary>True when Undo Last Dot can remove a node created in this recording session.</summary>
        public bool CanUndoLastNode =>
            IsRecording && undoStack.Count > 0
            && !string.IsNullOrEmpty(undoStack[undoStack.Count - 1].previousNodeId);

        // Nodes created this session, newest last, with the node each one was connected from.
        // Cleared at session start/stop and after Link Junction / Join Path (those change existing edges).
        private struct UndoEntry
        {
            public string nodeId;
            public string previousNodeId;
        }
        private readonly List<UndoEntry> undoStack = new List<UndoEntry>();
        public int RecordedEdgeCount => currentRecordedMap?.edges.Count ?? 0;
        public float DistanceToNextDrop { get; private set; }

        private CampusMapData currentRecordedMap;
        private int nodesSinceAutosave;
        private CampusNode lastRecordedNode;
        private List<GameObject> spawnedDebugMarkers = new List<GameObject>();

        // True while recording a fresh map: its frame was defined at Start (camera position/heading),
        // so anchors can be recorded before any QR scan.
        private bool isFreshMapSession;

        public event Action<CampusNode> OnNodeRecorded;
        public event Action<CampusEdge> OnEdgeRecorded;
        public event Action OnRecordingStateChanged;
        public event Action<string> OnRecordingError;

        private void Start()
        {
            if (arCameraTransform == null && Camera.main != null)
            {
                arCameraTransform = Camera.main.transform;
            }

            if (mapRoot == null)
            {
                GameObject rootGo = GameObject.Find("MapRoot");
                if (rootGo != null)
                    mapRoot = rootGo.transform;
            }
        }

        /// <summary>
        /// Starts a new recording session. 
        /// startNodeId: if provided, resumes recording from this existing node.
        /// </summary>
        public void StartRecording(string startNodeId = null, string mapName = "BSU_MainCampus_Map")
        {
            if (arCameraTransform == null && Camera.main != null)
            {
                arCameraTransform = Camera.main.transform;
            }

            if (mapRoot == null)
            {
                GameObject rootGo = GameObject.Find("MapRoot");
                if (rootGo != null)
                    mapRoot = rootGo.transform;
            }

            // Append to existing map if present, otherwise initialize fresh
            bool isAppending =
                MapDataManager.Instance != null
                && MapDataManager.Instance.CurrentMap != null
                && MapDataManager.Instance.CurrentMap.nodes.Count > 0;

            if (isAppending)
            {
                currentRecordedMap = MapDataManager.Instance.CurrentMap;
                isFreshMapSession = false;

                // QR anchors are side spurs; a breadcrumb chain must never start from one
                if (!string.IsNullOrEmpty(startNodeId))
                {
                    CampusNode requestedStart = currentRecordedMap.nodes.Find(n => n.id == startNodeId);
                    if (requestedStart != null && requestedStart.nodeType == NodeType.QRAnchor)
                    {
                        FailStart("Cannot start recording from a QR anchor node.");
                        return;
                    }
                }

                // Appending requires a QR scan: QR signs are the only way the phone knows where the map is,
                // so without one the new section would not line up with the existing path.
                bool isAligned = QRAnchorRelocalizer.Instance != null && QRAnchorRelocalizer.Instance.IsRelocalized;
                if (!isAligned)
                {
                    FailStart("Scan a campus QR code before adding to the map.");
                    return;
                }

                if (!CampusMapData.IsArRecordedMap(currentRecordedMap))
                {
                    string legacyMsg = "This map was recorded with an old GPS-based version of the app. New sections won't line up with it. " +
                        "Clear the map and re-record for accurate routes.";
                    Debug.LogWarning($"[NodeRecorder] {legacyMsg} (mapVersion={currentRecordedMap.mapVersion})");
                    OnRecordingError?.Invoke(legacyMsg);
                }

                Debug.Log($"[NodeRecorder] Appending to existing map with {currentRecordedMap.nodes.Count} nodes.");
            }
            else
            {
                // Fresh map setup: exempt from the QR alignment guard; the map's frame starts where the camera is.
                currentRecordedMap = new CampusMapData
                {
                    campusName = mapName,
                    mapVersion = CampusMapData.AR_RECORDED_MAP_VERSION,
                };

                // Start immediately: node positions come from AR tracking.
                BootstrapFinish();
                return;
            }

            lastRecordedNode = null;
            if (!string.IsNullOrEmpty(startNodeId))
            {
                lastRecordedNode = currentRecordedMap.nodes.Find(n => n.id == startNodeId);
                if (lastRecordedNode != null)
                {
                    Debug.Log($"[NodeRecorder] Resuming recording from existing node: {lastRecordedNode.label} ({lastRecordedNode.id})");
                }
            }

            ClearDebugMarkers();
            IsRecording = true;
            ScreenAwake.Acquire("recording"); // keep the screen on while walking a path
            nodesSinceAutosave = 0;
            ResetUndoHistory();
            Debug.Log("[NodeRecorder] Recording session started.");
            OnRecordingStateChanged?.Invoke();

            // If no start node specified and appending, record initial waypoint at current location
            // and join it to the nearest existing path node so the new section isn't a disconnected island.
            if (lastRecordedNode == null)
            {
                CampusNode joinTarget = null;
                if (isAppending && TryGetCameraGroundLocalPosition(out Vector3 startLocalPos))
                {
                    CampusNode nearest = FindNearestNonAnchorNode(startLocalPos);
                    if (nearest != null)
                    {
                        float joinDist = HorizontalDistance(nearest.localPosition, startLocalPos);
                        if (joinDist <= autoJoinRadius)
                        {
                            joinTarget = nearest;
                            Debug.Log($"<color=yellow>[NodeRecorder] Auto-joining new section to {nearest.label} ({nearest.id}), {joinDist:F1} m away.</color>");
                        }
                        else
                        {
                            string msg = $"New section is not connected: nearest path point is {joinDist:F0} m away (limit {autoJoinRadius:F0} m). " +
                                "Start recording from an existing point, or use Link to Junction later.";
                            Debug.LogWarning($"[NodeRecorder] {msg}");
                            OnRecordingError?.Invoke(msg);
                        }
                    }
                }

                // AddNodeToMap creates the edge from lastRecordedNode to the new node
                lastRecordedNode = joinTarget;
                RecordNode(NodeType.Waypoint, isAppending ? "Waypoint" : "Start Point");
            }
        }

        /// <summary>
        /// Reports a failed start: logs, raises OnRecordingError, and raises OnRecordingStateChanged
        /// so UI bound to IsRecording can resync (nothing started).
        /// </summary>
        private void FailStart(string message)
        {
            Debug.LogWarning($"[NodeRecorder] {message}");
            OnRecordingError?.Invoke(message);
            OnRecordingStateChanged?.Invoke();
        }

        /// <summary>
        /// Starts a fresh map right away. The map's frame starts at the ground under the camera, with its
        /// forward (+Z) axis along the direction the camera faces. QR anchors recorded in this session
        /// later restore this frame on any phone, so no GPS or compass is needed.
        /// </summary>
        private void BootstrapFinish()
        {
            if (currentRecordedMap == null) return;

            if (mapRoot != null && arCameraTransform != null)
            {
                float cameraYaw = arCameraTransform.eulerAngles.y;
                mapRoot.rotation = Quaternion.Euler(0f, cameraYaw, 0f);
                mapRoot.position = new Vector3(arCameraTransform.position.x,
                    arCameraTransform.position.y - phoneHoldHeight, arCameraTransform.position.z);

                MapDataManager.Instance?.SetCurrentMap(currentRecordedMap);
                Debug.Log("[NodeRecorder] Fresh map MapRoot initialized at the camera position and facing direction.");
            }

            isFreshMapSession = true;
            ClearDebugMarkers();
            IsRecording = true;
            ScreenAwake.Acquire("recording"); // keep the screen on while walking a path
            nodesSinceAutosave = 0;
            ResetUndoHistory();
            Debug.Log("[NodeRecorder] Fresh map recording session started.");
            OnRecordingStateChanged?.Invoke();

            RecordNode(NodeType.Waypoint, "Start Point");
        }

        private void Update()
        {
            if (!IsRecording || lastRecordedNode == null || IsDialogOpen || IsBreadcrumbPaused)
                return;

            // Distance walked since the last node, measured with AR tracking.
            if (TryGetCameraGroundLocalPosition(out Vector3 currentLocalPos))
            {
                DistanceToNextDrop = HorizontalDistance(lastRecordedNode.localPosition, currentLocalPos);
            }
            else
            {
                DistanceToNextDrop = 0f;
            }

            if (DistanceToNextDrop >= nodeDropInterval)
            {
                Debug.Log(
                    $"<color=green>[NodeRecorder] ★ AUTO-DROPPED BREADCRUMB</color> - Distance={DistanceToNextDrop:F1}m"
                );
                RecordNode(NodeType.Waypoint);
            }
        }

        /// <summary>
        /// Records a single node at current location.
        /// </summary>
        public CampusNode RecordNode(NodeType type, string label = null, string qrPayload = null)
        {
            if (!IsRecording)
            {
                Debug.LogWarning("[NodeRecorder] Cannot record node: Not in recording mode.");
                return null;
            }

            Vector3 derivedLocalPos = DeriveLocalPosition();

            CampusNode newNode = new CampusNode
            {
                id = NextNodeId(),
                label = string.IsNullOrEmpty(label) ? $"Node {currentRecordedMap.nodes.Count + 1}" : label,
                nodeType = type,
                recordedTimestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                localPosition = derivedLocalPos,
                qrPayload = qrPayload,
                qrFacingEuler = arCameraTransform != null ? arCameraTransform.eulerAngles : Vector3.zero,
            };

            AddNodeToMap(newNode);
            return newNode;
        }

        private string NextNodeId()
        {
            int maxId = 0;
            if (currentRecordedMap != null)
            {
                foreach (var node in currentRecordedMap.nodes)
                {
                    if (node.id.StartsWith("node_") && int.TryParse(node.id.Substring(5), out int id))
                    {
                        if (id > maxId) maxId = id;
                    }
                }
            }
            return $"node_{(maxId + 1):D4}";
        }

        /// <summary>
        /// Specifically records a QR Anchor node using an actively tracked image's pose.
        /// Heading and position are stored in MapRoot-local space.
        /// Connects as a spur to the nearest non-anchor node.
        /// </summary>
        public CampusNode RecordQRAnchor(string qrPayload, string label = null)
        {
            if (!IsRecording)
            {
                Debug.LogWarning("[NodeRecorder] Cannot record QR Anchor: Not recording.");
                return null;
            }

#if !UNITY_EDITOR
            // On device, MapRoot must be aligned or the anchor would be stored in the wrong frame:
            // either this is a fresh map (its frame started with this session) or a QR sign was scanned.
            // Skipped in the Editor so simulated recording keeps working.
            bool isAligned = isFreshMapSession
                || (QRAnchorRelocalizer.Instance != null && QRAnchorRelocalizer.Instance.IsRelocalized);
            if (!isAligned)
            {
                string alignMsg = "The map isn't lined up yet. Scan a campus QR code before recording an anchor.";
                Debug.LogWarning($"[NodeRecorder] {alignMsg}");
                OnRecordingError?.Invoke(alignMsg);
                return null;
            }
#endif

            if (mapRoot == null)
            {
                GameObject rootGo = GameObject.Find("MapRoot");
                if (rootGo != null) mapRoot = rootGo.transform;
            }

            if (arCameraTransform == null && Camera.main != null)
            {
                arCameraTransform = Camera.main.transform;
            }

            ARTrackedImageManager imageManager = FindFirstObjectByType<ARTrackedImageManager>();
            ARTrackedImage targetImage = null;

            if (imageManager != null)
            {
                // If payload is null, pick the closest actively tracked image
                if (string.IsNullOrEmpty(qrPayload))
                {
                    if (arCameraTransform == null)
                    {
                        Debug.LogWarning("[NodeRecorder] Cannot pick the closest tracked image: AR camera transform is null.");
                    }
                    else
                    {
                        float minDist = float.MaxValue;
                        foreach (var img in imageManager.trackables)
                        {
                            if (img.trackingState == UnityEngine.XR.ARSubsystems.TrackingState.Tracking)
                            {
                                float d = Vector3.Distance(arCameraTransform.position, img.transform.position);
                                if (d < minDist)
                                {
                                    minDist = d;
                                    targetImage = img;
                                }
                            }
                        }
                    }
                }
                else
                {
                    foreach (var img in imageManager.trackables)
                    {
                        if (img.trackingState == UnityEngine.XR.ARSubsystems.TrackingState.Tracking && img.referenceImage.name == qrPayload)
                        {
                            targetImage = img;
                            break;
                        }
                    }
                }
            }

            Vector3 localPos;
            float localHeading;

            // Prefer the scanner's steady reading (same quality gates as a visitor's scan: distance, angle,
            // slow turning, 1.5 s hold, consistent readings). An anchor recorded from a single angled frame
            // would shift every visitor who scans this sign.
            string wantedMarker = string.IsNullOrEmpty(qrPayload) && targetImage != null
                ? targetImage.referenceImage.name
                : qrPayload;
            QRAnchorRelocalizer scanner = QRAnchorRelocalizer.Instance;
            if (scanner != null
                && scanner.TryGetStableMeasurement(wantedMarker, out string measuredMarker, out Vector3 measuredWorldPos, out float measuredWorldHeading))
            {
                localPos = mapRoot != null ? mapRoot.InverseTransformPoint(measuredWorldPos) : measuredWorldPos;
                localHeading = mapRoot != null
                    ? Mathf.DeltaAngle(mapRoot.eulerAngles.y, measuredWorldHeading)
                    : measuredWorldHeading;
                if (string.IsNullOrEmpty(qrPayload))
                    qrPayload = measuredMarker;
                Debug.Log($"[NodeRecorder] QR anchor '{qrPayload}' recorded from a steady reading.");
            }
#if !UNITY_EDITOR
            else if (scanner != null)
            {
                string holdMsg = targetImage != null
                    ? $"Not steady yet. {scanner.ScanHint} Wait until it says \"Ready\", then press Record QR Anchor."
                    : "No QR code in view. Hold the phone straight in front of the QR code, about an arm's length away, and turn slowly.";
                Debug.LogWarning($"[NodeRecorder] {holdMsg}");
                OnRecordingError?.Invoke(holdMsg);
                return null;
            }
#endif
            else if (targetImage != null)
            {
                localPos = mapRoot != null ? mapRoot.InverseTransformPoint(targetImage.transform.position) : targetImage.transform.position;
                localHeading = CampusMapData.ComputeMarkerHeading(targetImage.transform, mapRoot, out bool isFlat);
                if (isFlat)
                {
                    Debug.LogWarning($"[NodeRecorder] Marker '{targetImage.referenceImage.name}' appears flat (normal nearly vertical). Using fallback top-edge heading.");
                }
                if (string.IsNullOrEmpty(qrPayload))
                {
                    qrPayload = targetImage.referenceImage.name;
                }
            }
            else
            {
#if UNITY_EDITOR
                // Editor-only simulation path: user simulates holding a marker directly in front of the camera.
                if (arCameraTransform == null && Camera.main != null) arCameraTransform = Camera.main.transform;
                if (arCameraTransform != null)
                {
                    Vector3 simMarkerPos = arCameraTransform.position + arCameraTransform.forward * 1.5f;
                    localPos = mapRoot != null ? mapRoot.InverseTransformPoint(simMarkerPos) : simMarkerPos;
                    Vector3 outwardNormalInMapRoot = mapRoot != null
                        ? mapRoot.InverseTransformDirection(-arCameraTransform.forward)
                        : -arCameraTransform.forward;
                    Vector3 proj = Vector3.ProjectOnPlane(outwardNormalInMapRoot, Vector3.up).normalized;
                    localHeading = Vector3.SignedAngle(Vector3.forward, proj, Vector3.up);
                    if (string.IsNullOrEmpty(qrPayload)) qrPayload = "DEBUG_QR_PAYLOAD";
                    Debug.LogWarning($"<color=yellow>[NodeRecorder] Editor Simulated QR Anchor recorded:</color> Payload='{qrPayload}', Facing outward toward camera (heading={localHeading:F1}°)");
                }
                else
                {
                    Debug.LogError("[NodeRecorder] Cannot simulate QR Anchor: Camera transform is null.");
                    return null;
                }
#else
                Debug.LogError("[NodeRecorder] FAILED TO RECORD QR ANCHOR: No actively tracked image found in camera view.");
                return null;
#endif
            }

            localPos.y = markerMountHeight;

            // One anchor node per marker image: a duplicate payload would make FindAnchorNode ambiguous at runtime
            if (currentRecordedMap.nodes.Exists(n => n.nodeType == NodeType.QRAnchor && n.qrPayload == qrPayload))
            {
                string dupMsg = $"An anchor for marker '{qrPayload}' already exists. Each marker can be recorded only once.";
                Debug.LogWarning($"[NodeRecorder] {dupMsg}");
                OnRecordingError?.Invoke(dupMsg);
                return null;
            }

            CampusNode newNode = new CampusNode
            {
                id = NextNodeId(),
                label = string.IsNullOrEmpty(label) ? $"QR_{qrPayload}" : label,
                nodeType = NodeType.QRAnchor,
                localPosition = localPos,
                qrPayload = qrPayload,
                qrFacingEuler = new Vector3(0f, localHeading, 0f),
                anchorVersion = CampusMapData.CURRENT_ANCHOR_VERSION,
                recordedTimestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            };

            // Spur Pattern: connect to nearest non-anchor node
            CampusNode nearest = FindNearestNonAnchorNode(newNode.localPosition);
            
            currentRecordedMap.nodes.Add(newNode);
            
            if (nearest != null)
            {
                float dx = newNode.localPosition.x - nearest.localPosition.x;
                float dz = newNode.localPosition.z - nearest.localPosition.z;
                float dist = Mathf.Sqrt(dx * dx + dz * dz);
                
                CampusEdge edge = new CampusEdge
                {
id = $"edge_{newNode.id}_{nearest.id}",
                    fromNodeId = newNode.id,
                    toNodeId = nearest.id,
                    distance = Mathf.Max(0.1f, dist),
                    isAccessible = true,
                    isStairs = false
                };
                currentRecordedMap.edges.Add(edge);
                OnEdgeRecorded?.Invoke(edge);
                Debug.Log($"[NodeRecorder] QR Anchor '{newNode.id}' connected as spur to '{nearest.id}' ({dist:F1}m)");
            }

            CountNodeForAutosave();
            Debug.Log($"<color=cyan>[NodeRecorder] ✓ RECORDED QR ANCHOR (v{newNode.anchorVersion}):</color> ID={newNode.id} | Payload='{newNode.qrPayload}' | LocalPos={newNode.localPosition}");
            OnNodeRecorded?.Invoke(newNode);
            
            // Anchor-Spur Pattern: QRAnchor must NOT become lastRecordedNode
            return newNode;
        }

        private CampusNode FindNearestNonAnchorNode(Vector3 localPos)
        {
            CampusNode nearest = null;
            float minDist = float.MaxValue;
            foreach (var node in currentRecordedMap.nodes)
            {
                if (node.nodeType == NodeType.QRAnchor) continue;
                
                float dx = localPos.x - node.localPosition.x;
                float dz = localPos.z - node.localPosition.z;
                float dSqr = dx * dx + dz * dz;
                
                if (dSqr < minDist)
                {
                    minDist = dSqr;
                    nearest = node;
                }
            }
return nearest;
        }

        /// <summary>
        /// Marks a destination (Office, Facility) instantly at the AR-tracked ground point under the camera.
        /// </summary>
        public void MarkDestination(string destinationName)
        {
            if (!IsRecording) return;
            RecordDestinationNode(NodeType.Destination, destinationName, null, null);
        }

        /// <summary>
        /// Helper: Creates a Destination node at the user's current position and links it to the provided anchor.
        /// </summary>
        public void MarkDestinationAtAnchor(string anchorId, string label)
        {
            if (!IsRecording) return;
            RecordDestinationNode(NodeType.Destination, label, null, anchorId);
        }

        /// <summary>
        /// Manually links the currently active node to the nearest existing node.
        /// Skips nodes within 3 graph hops or the last 5 recorded nodes.
        /// </summary>
        public bool LinkToNearestJunction(out string connectedNodeId, out float distance)
        {
            connectedNodeId = null;
            distance = 0f;

            if (currentRecordedMap == null || lastRecordedNode == null || currentRecordedMap.nodes.Count < 2)
                return false;

            CampusNode nearest = null;
            float minDistance = float.MaxValue;

            // Skip the last 5 recorded nodes and anything within 3 graph hops
            HashSet<string> excludedIds = GetRecentAndNearbyNodeIds();

            foreach (var node in currentRecordedMap.nodes)
            {
                if (excludedIds.Contains(node.id)) continue;

                // QR anchors are side spurs and must never become junction targets
                if (node.nodeType == NodeType.QRAnchor) continue;

                float dist = CampusMapData.CalculateNodeDistance(lastRecordedNode, node);

                if (dist < minDistance && dist <= manualJunctionLinkRadius)
                {
                    minDistance = dist;
                    nearest = node;
                }
            }

            if (nearest != null)
            {
                bool exists = currentRecordedMap.edges.Exists(e =>
                    (e.fromNodeId == lastRecordedNode.id && e.toNodeId == nearest.id) ||
                    (e.fromNodeId == nearest.id && e.toNodeId == lastRecordedNode.id)
                );

                if (!exists)
                {
                    float edgeDist = Mathf.Max(0.1f, minDistance);
                    CampusEdge edge = new CampusEdge
                    {
                        id = $"edge_{lastRecordedNode.id}_{nearest.id}",
                        fromNodeId = lastRecordedNode.id,
                        toNodeId = nearest.id,
                        distance = edgeDist,
                        isAccessible = true,
                        isStairs = false
                    };
                    currentRecordedMap.edges.Add(edge);
                    OnEdgeRecorded?.Invoke(edge);

                    connectedNodeId = nearest.id;
                    distance = edgeDist;
                    Debug.Log($"<color=yellow>[NodeRecorder] ✓ LINKED JUNCTION:</color> Connected {lastRecordedNode.id} to {nearest.id} ({edgeDist:F1}m)");
                    
                    // After manual link, continue from linked node
                    lastRecordedNode = nearest;
                    ClearUndoAfterGraphEdit("Link Junction");
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// True if this node is one of the just-recorded nodes (last 5, or within 3 graph hops of the
        /// current node), using the same rule as Link Junction. The Finish dialog must not suggest these.
        /// </summary>
        public bool IsRecentOrNearbyNode(string nodeId)
        {
            if (!IsRecording || string.IsNullOrEmpty(nodeId)) return false;
            return GetRecentAndNearbyNodeIds().Contains(nodeId);
        }

        // Finish dialog: a dot from this recording is only suggested when the admin really walked a loop
        private const float LOOP_MIN_WALKED_METERS = 20f;
        private const float LOOP_MIN_WALK_RATIO = 3f;

        // Distance walked along this recording when each of its dots was dropped (session dots only)
        private readonly Dictionary<string, float> sessionWalkedAt = new Dictionary<string, float>();
        private float sessionWalked;

        /// <summary>
        /// True if the Finish dialog must not suggest this node: it was recorded in this session and the
        /// admin did not walk a real loop back to it (walked at least LOOP_MIN_WALKED_METERS and at least
        /// LOOP_MIN_WALK_RATIO times the straight-line distance). Nodes from earlier recordings return false.
        /// </summary>
        public bool IsSessionNodeWithoutLoop(CampusNode node, Vector3 userLocalPos)
        {
            if (!IsRecording || node == null || lastRecordedNode == null) return false;
            if (!sessionWalkedAt.TryGetValue(node.id, out float walkedAtNode)) return false;

            float walkedSince = sessionWalked
                                + HorizontalDistance(lastRecordedNode.localPosition, userLocalPos)
                                - walkedAtNode;
            float straight = HorizontalDistance(node.localPosition, userLocalPos);
            bool isLoop = walkedSince >= LOOP_MIN_WALKED_METERS && walkedSince >= LOOP_MIN_WALK_RATIO * straight;
            return !isLoop;
        }

        private bool AreNodesConnected(string a, string b)
        {
            if (currentRecordedMap?.edges == null) return false;
            return currentRecordedMap.edges.Exists(e =>
                (e.fromNodeId == a && e.toNodeId == b) || (e.fromNodeId == b && e.toNodeId == a));
        }

        /// <summary>
        /// Node ids that must not be used as join/link targets: the last few recorded nodes plus
        /// everything within a few graph hops of lastRecordedNode.
        /// </summary>
        private HashSet<string> GetRecentAndNearbyNodeIds()
        {
            HashSet<string> excludedIds = new HashSet<string>();
            if (currentRecordedMap == null) return excludedIds;

            for (int i = currentRecordedMap.nodes.Count - 1;
                 i >= 0 && excludedIds.Count < RECENT_NODE_EXCLUSION_COUNT; i--)
            {
                CampusNode node = currentRecordedMap.nodes[i];
                if (node.nodeType == NodeType.QRAnchor) continue;
                excludedIds.Add(node.id);
            }

            if (lastRecordedNode != null)
            {
                foreach (var id in GetNodesWithinHops(lastRecordedNode.id, NEARBY_HOP_EXCLUSION))
                {
                    excludedIds.Add(id);
                }
            }

            return excludedIds;
        }

        private HashSet<string> GetNodesWithinHops(string startNodeId, int maxHops)
        {
            HashSet<string> visited = new HashSet<string> { startNodeId };
            List<string> currentLayer = new List<string> { startNodeId };

            for (int hop = 0; hop < maxHops; hop++)
            {
                List<string> nextLayer = new List<string>();
                foreach (var id in currentLayer)
                {
                    foreach (var edge in currentRecordedMap.edges)
                    {
                        string other = null;
                        if (edge.fromNodeId == id) other = edge.toNodeId;
                        else if (edge.toNodeId == id) other = edge.fromNodeId;

                        if (other != null && !visited.Contains(other))
                        {
                            visited.Add(other);
                            nextLayer.Add(other);
                        }
                    }
                }
                currentLayer = nextLayer;
                if (currentLayer.Count == 0) break;
            }
            return visited;
        }

        /// <summary>
        /// Saves a destination node at the AR-tracked ground point under the camera, optionally linked
        /// to a QR anchor (and to the nearest walkway node so A* can reach it).
        /// </summary>
        private void RecordDestinationNode(NodeType type, string label, string qrPayload, string linkToAnchorId)
        {
            if (!TryGetCameraGroundLocalPosition(out Vector3 standingLocalPos))
            {
                OnRecordingError?.Invoke("Camera not available; can't mark this point.");
                return;
            }

            Vector3 markedLocalPos = standingLocalPos;
            if (landmarkForwardOffset > 0f && TryGetCameraGroundForward(out Vector3 forwardWorld))
            {
                // Keep the walked path: drop a dot where the admin stands, then the landmark goes ahead of it
                if (lastRecordedNode != null
                    && HorizontalDistance(lastRecordedNode.localPosition, standingLocalPos) >= MIN_FINAL_NODE_DISTANCE)
                {
                    RecordNode(NodeType.Waypoint);
                }

                Vector3 aheadWorld = arCameraTransform.position - Vector3.up * phoneHoldHeight
                                     + forwardWorld * landmarkForwardOffset;
                markedLocalPos = mapRoot != null ? mapRoot.InverseTransformPoint(aheadWorld) : aheadWorld;
                Debug.Log($"[NodeRecorder] Landmark placed {landmarkForwardOffset:F1} m in front of the phone.");
            }

            CampusNode newNode = new CampusNode
            {
                id = NextNodeId(),
                label = string.IsNullOrEmpty(label) ? $"Node {currentRecordedMap.nodes.Count + 1}" : label,
                nodeType = type,
                recordedTimestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                localPosition = markedLocalPos,
                qrPayload = qrPayload,
                qrFacingEuler = arCameraTransform != null ? arCameraTransform.eulerAngles : Vector3.zero,
            };

            if (!string.IsNullOrEmpty(linkToAnchorId))
            {
                CampusNode anchor = currentRecordedMap.nodes.Find(n => n.id == linkToAnchorId);
                if (anchor == null)
                {
                    OnRecordingError?.Invoke("Anchor not found");
                    return;
                }

                // Find the walkway node BEFORE adding newNode, otherwise the destination would find itself.
                // Routing never passes through anchors, so this edge is what makes the destination reachable by A*.
                CampusNode walkwayNode = FindNearestNonAnchorNode(newNode.localPosition);

                currentRecordedMap.nodes.Add(newNode);

                float dx = newNode.localPosition.x - anchor.localPosition.x;
                float dz = newNode.localPosition.z - anchor.localPosition.z;
                float d = Mathf.Sqrt(dx * dx + dz * dz);

                CampusEdge edge = new CampusEdge {
                    id = $"edge_{newNode.id}_{linkToAnchorId}",
                    fromNodeId = newNode.id,
                    toNodeId = linkToAnchorId,
                    distance = Mathf.Max(0.1f, d),
                    isAccessible = true
                };
                currentRecordedMap.edges.Add(edge);
                OnEdgeRecorded?.Invoke(edge);

                if (walkwayNode != null)
                {
                    float wdx = newNode.localPosition.x - walkwayNode.localPosition.x;
                    float wdz = newNode.localPosition.z - walkwayNode.localPosition.z;
                    CampusEdge walkwayEdge = new CampusEdge {
                        id = $"edge_{newNode.id}_{walkwayNode.id}",
                        fromNodeId = newNode.id,
                        toNodeId = walkwayNode.id,
                        distance = Mathf.Max(0.1f, Mathf.Sqrt(wdx * wdx + wdz * wdz)),
                        isAccessible = true
                    };
                    currentRecordedMap.edges.Add(walkwayEdge);
                    OnEdgeRecorded?.Invoke(walkwayEdge);
                }
                else
                {
                    Debug.LogError(
                        $"[NodeRecorder] Destination '{newNode.label}' ({newNode.id}) has no walkway node to connect to. A* cannot reach it until it is linked to the path graph."
                    );
                }

                CountNodeForAutosave();
                OnNodeRecorded?.Invoke(newNode);
            }
            else
            {
                AddNodeToMap(newNode);
            }
        }

        /// <summary>
        /// Node position in MapRoot-local space: the AR-tracked ground point under the camera.
        /// </summary>
        private Vector3 DeriveLocalPosition()
        {
            if (TryGetCameraGroundLocalPosition(out Vector3 arLocalPos))
            {
                return arLocalPos;
            }

            Debug.LogWarning("[NodeRecorder] No AR camera available: node placed at the map origin.");
            return Vector3.zero;
        }

        /// <summary>
        /// The ground point directly under the AR camera, in MapRoot-local space.
        /// </summary>
        private bool TryGetCameraGroundLocalPosition(out Vector3 localPos)
        {
            localPos = Vector3.zero;
            if (arCameraTransform == null && Camera.main != null)
                arCameraTransform = Camera.main.transform;
            if (arCameraTransform == null)
                return false;

            Vector3 groundWorld = arCameraTransform.position - Vector3.up * phoneHoldHeight;
            localPos = mapRoot != null ? mapRoot.InverseTransformPoint(groundWorld) : groundWorld;
            return true;
        }

        /// <summary>
        /// The direction the phone faces, flattened onto the ground (world space, length 1).
        /// Tilting the phone up or down does not change it.
        /// </summary>
        private bool TryGetCameraGroundForward(out Vector3 forwardWorld)
        {
            forwardWorld = Vector3.zero;
            if (arCameraTransform == null) return false;

            Vector3 forward = arCameraTransform.forward;
            forward.y = 0f;
            if (forward.sqrMagnitude < 0.01f)
            {
                // Phone pointing almost straight down/up: its top edge shows where the user is facing
                forward = arCameraTransform.up;
                forward.y = 0f;
            }
            if (forward.sqrMagnitude < 0.0001f) return false;

            forwardWorld = forward.normalized;
            return true;
        }

        /// <summary>Horizontal (x/z) distance between two MapRoot-local points.</summary>
        private static float HorizontalDistance(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x;
            float dz = a.z - b.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        private void AddNodeToMap(CampusNode newNode)
        {
            currentRecordedMap.nodes.Add(newNode);

            // Connect to previous breadcrumb node
            if (lastRecordedNode != null)
            {
                float dx = newNode.localPosition.x - lastRecordedNode.localPosition.x;
                float dz = newNode.localPosition.z - lastRecordedNode.localPosition.z;
                float dist = Mathf.Sqrt(dx * dx + dz * dz);

                CampusEdge edge = new CampusEdge
                {
                    id = $"edge_{lastRecordedNode.id}_{newNode.id}",
                    fromNodeId = lastRecordedNode.id,
                    toNodeId = newNode.id,
                    distance = Mathf.Max(0.1f, dist),
                    isAccessible = true,
                    isStairs = false,
                };

                currentRecordedMap.edges.Add(edge);
                OnEdgeRecorded?.Invoke(edge);
            }

            if (IsRecording)
            {
                undoStack.Add(new UndoEntry { nodeId = newNode.id, previousNodeId = lastRecordedNode?.id });

                if (lastRecordedNode != null)
                    sessionWalked += HorizontalDistance(lastRecordedNode.localPosition, newNode.localPosition);
                sessionWalkedAt[newNode.id] = sessionWalked;
            }

            lastRecordedNode = newNode;
            CountNodeForAutosave();

            // NodeEditor draws every node on the ground; the old camera-height markers would duplicate them
            if (arCameraTransform != null && NodeEditor.Instance == null)
                SpawnDebugMarker(arCameraTransform.position);

            Debug.Log(
                $"<color=cyan>[NodeRecorder] ✓ RECORDED NODE: </color> ID={newNode.id} | Type={newNode.nodeType} | Label='{newNode.label}'"
            );
            OnNodeRecorded?.Invoke(newNode);
        }

        /// <summary>
        /// Removes the newest node recorded in this session (and its edges) and continues from the node
        /// it was connected from. Breadcrumbs pause until ResumeBreadcrumbs(), so the admin can walk back
        /// to that node first. The session's first node, earlier sessions, and anything before a
        /// Link Junction / Join Path cannot be undone.
        /// </summary>
        public bool UndoLastNode()
        {
            if (!IsRecording || currentRecordedMap == null) return false;
            if (undoStack.Count == 0)
            {
                OnRecordingError?.Invoke("Nothing to undo in this recording.");
                return false;
            }

            UndoEntry entry = undoStack[undoStack.Count - 1];
            if (string.IsNullOrEmpty(entry.previousNodeId))
            {
                OnRecordingError?.Invoke("The start point can't be undone. Stop and re-record instead.");
                return false;
            }

            CampusNode previous = currentRecordedMap.nodes.Find(n => n.id == entry.previousNodeId);
            if (previous == null)
            {
                undoStack.Clear();
                OnRecordingError?.Invoke("Undo history is out of date; nothing was removed.");
                return false;
            }

            undoStack.RemoveAt(undoStack.Count - 1);
            currentRecordedMap.nodes.RemoveAll(n => n.id == entry.nodeId);
            int removedEdges = currentRecordedMap.edges.RemoveAll(e => e.fromNodeId == entry.nodeId || e.toNodeId == entry.nodeId);
            if (nodesSinceAutosave > 0) nodesSinceAutosave--;

            lastRecordedNode = previous;
            sessionWalkedAt.Remove(entry.nodeId);
            sessionWalked = sessionWalkedAt.TryGetValue(previous.id, out float walkedAtPrevious) ? walkedAtPrevious : 0f;
            DistanceToNextDrop = 0f;
            IsBreadcrumbPaused = true;

            Debug.Log($"[NodeRecorder] Undo: removed {entry.nodeId} and {removedEdges} edge(s). Continuing from {previous.id}; breadcrumbs paused.");
            OnRecordingStateChanged?.Invoke();
            return true;
        }

        /// <summary>Resumes breadcrumb drops after an Undo.</summary>
        public void ResumeBreadcrumbs()
        {
            if (!IsBreadcrumbPaused) return;
            IsBreadcrumbPaused = false;
            Debug.Log("[NodeRecorder] Breadcrumbs resumed.");
            OnRecordingStateChanged?.Invoke();
        }

        private void ResetUndoHistory()
        {
            undoStack.Clear();
            sessionWalkedAt.Clear();
            sessionWalked = 0f;
            IsBreadcrumbPaused = false;
        }

        private void ClearUndoAfterGraphEdit(string action)
        {
            if (undoStack.Count > 0)
                Debug.Log($"[NodeRecorder] Undo history cleared after {action} (it changed existing edges).");
            undoStack.Clear();
        }

        /// <summary>
        /// Connects the last recorded node to any existing node by ID.
        /// </summary>
        public bool ConnectToExistingNode(string targetNodeId)
        {
            if (lastRecordedNode == null || currentRecordedMap == null)
                return false;

            CampusNode target = currentRecordedMap.nodes.Find(n => n.id == targetNodeId);
            if (target == null)
            {
                Debug.LogWarning($"[NodeRecorder] Target node {targetNodeId} not found in current map.");
                return false;
            }

            // Anchors are side spurs: a walkway edge into one would let routes pass through a calibration sign
            if (target.nodeType == NodeType.QRAnchor)
            {
                string msg = $"Cannot connect to QR anchor '{target.label}'. Anchors are side spurs, not path nodes.";
                Debug.LogWarning($"[NodeRecorder] {msg}");
                OnRecordingError?.Invoke(msg);
                return false;
            }

            if (target.id == lastRecordedNode.id)
            {
                Debug.LogWarning($"[NodeRecorder] Not connecting {target.id} to itself.");
                return false;
            }

            if (AreNodesConnected(lastRecordedNode.id, target.id))
            {
                Debug.Log($"[NodeRecorder] {lastRecordedNode.id} is already connected to {target.id}; no new edge added.");
                return true;
            }

            float dist = CampusMapData.CalculateNodeDistance(lastRecordedNode, target);
            if (dist < 0.1f) dist = 0.1f;

            CampusEdge branchEdge = new CampusEdge
            {
                id = $"edge_{lastRecordedNode.id}_{target.id}",
                fromNodeId = lastRecordedNode.id,
                toNodeId = target.id,
                distance = dist,
                isAccessible = true,
                isStairs = false,
            };

            currentRecordedMap.edges.Add(branchEdge);
            OnEdgeRecorded?.Invoke(branchEdge);
            Debug.Log($"[NodeRecorder] Connected {lastRecordedNode.id} to {target.id} (Distance: {dist:F2}m)");
            return true;
        }

        /// <summary>
        /// Finalizes and saves the recording.
        /// endNodeId: if provided, links the last recorded node to this existing node to finish the path.
        /// dropNodeAtCurrentPosition: if true (and no endNodeId), records one last node where the admin
        /// is standing, so the path reaches the exact stop point (e.g. a building entrance) instead of
        /// ending at the last breadcrumb, which can be up to nodeDropInterval behind.
        /// </summary>
        public bool StopAndSaveRecording(string endNodeId = null, bool dropNodeAtCurrentPosition = false)
        {
            if (!IsRecording)
                return false;

            if (!string.IsNullOrEmpty(endNodeId))
            {
                ConnectToExistingNode(endNodeId);
            }
            else if (dropNodeAtCurrentPosition && lastRecordedNode != null
                     && TryGetCameraGroundLocalPosition(out Vector3 stopLocalPos)
                     && HorizontalDistance(lastRecordedNode.localPosition, stopLocalPos) >= MIN_FINAL_NODE_DISTANCE)
            {
                RecordNode(NodeType.Waypoint);
            }

            IsRecording = false;
            ScreenAwake.Release("recording");
            isFreshMapSession = false;
            nodesSinceAutosave = 0;
            ResetUndoHistory();
            currentRecordedMap.savedTimestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            OnRecordingStateChanged?.Invoke();

            if (MapDataManager.Instance == null)
            {
                Debug.LogError("[NodeRecorder] MapDataManager instance not found. Cannot save map.");
                return false;
            }

            bool success = MapDataManager.Instance.SaveMapToPersistentData(currentRecordedMap);
            if (success)
            {
                Debug.Log(
                    $"[NodeRecorder] Successfully finalized and saved map '{currentRecordedMap.campusName}' with {currentRecordedMap.nodes.Count} nodes."
                );
            }
            return success;
        }

        /// <summary>
        /// Splits an existing edge at the current location.
        /// </summary>
        public bool SplitNearestEdge()
        {
            if (!IsRecording || lastRecordedNode == null) return false;
            if (arCameraTransform == null || mapRoot == null) return false;

            Vector3 userLocalPos = mapRoot.InverseTransformPoint(arCameraTransform.position);
            
            CampusEdge bestEdge = null;
            float minPerpDist = float.MaxValue;
            Vector3 splitPoint = Vector3.zero;
            float bestT = 0f;

            // Never split next to where we just recorded: last 5 nodes and anything within 3 hops
            HashSet<string> excludedIds = GetRecentAndNearbyNodeIds();

            foreach (var edge in currentRecordedMap.edges)
            {
                CampusNode a = currentRecordedMap.nodes.Find(n => n.id == edge.fromNodeId);
                CampusNode b = currentRecordedMap.nodes.Find(n => n.id == edge.toNodeId);
                if (a == null || b == null) continue;

                // Anchor spurs are not walkway edges: never split or join them
                if (a.nodeType == NodeType.QRAnchor || b.nodeType == NodeType.QRAnchor) continue;

                if (excludedIds.Contains(a.id) || excludedIds.Contains(b.id)) continue;

                // Horizontal projection for chord logic
                Vector3 pA = new Vector3(a.localPosition.x, 0f, a.localPosition.z);
                Vector3 pB = new Vector3(b.localPosition.x, 0f, b.localPosition.z);
                Vector3 pUser = new Vector3(userLocalPos.x, 0f, userLocalPos.z);
                
                Vector3 line = pB - pA;
                float len = line.magnitude;
                if (len < 0.1f) continue;
                Vector3 dir = line / len;
                Vector3 v = pUser - pA;
                float t = Vector3.Dot(v, dir);
                t = Mathf.Clamp(t, 0, len);
                Vector3 proj = pA + dir * t;
                float d = Vector3.Distance(pUser, proj);

                if (d < minPerpDist && d < 5.0f) // Within 5m of edge
                {
                    minPerpDist = d;
                    bestEdge = edge;
                    bestT = t;
                    // Reconstruct 3D split point by lerping original localPositions
                    splitPoint = Vector3.Lerp(a.localPosition, b.localPosition, t / len);
                }
            }

            if (bestEdge != null)
            {
                CampusNode nodeA = currentRecordedMap.nodes.Find(n => n.id == bestEdge.fromNodeId);
                CampusNode nodeB = currentRecordedMap.nodes.Find(n => n.id == bestEdge.toNodeId);
                
                // Endpoint reuse per PLAN 5.8
                CampusNode targetNode = null;
                float segmentLen = Vector3.Distance(new Vector3(nodeA.localPosition.x, 0f, nodeA.localPosition.z), 
                                                   new Vector3(nodeB.localPosition.x, 0f, nodeB.localPosition.z));
                
                if (bestT < 3.0f) targetNode = nodeA;
                else if (segmentLen - bestT < 3.0f) targetNode = nodeB;

                if (targetNode != null)
                {
                    // Never reuse an anchor, never link a node to itself, never duplicate an existing edge
                    if (targetNode.nodeType == NodeType.QRAnchor || targetNode == lastRecordedNode)
                    {
                        Debug.Log($"[NodeRecorder] Split/join skipped: endpoint {targetNode.id} is the current node or an anchor.");
                        return false;
                    }

                    bool edgeExists = currentRecordedMap.edges.Exists(e =>
                        (e.fromNodeId == lastRecordedNode.id && e.toNodeId == targetNode.id) ||
                        (e.fromNodeId == targetNode.id && e.toNodeId == lastRecordedNode.id)
                    );
                    if (edgeExists)
                    {
                        Debug.Log($"[NodeRecorder] Split/join skipped: {lastRecordedNode.id} is already connected to {targetNode.id}.");
                        return false;
                    }

                    float dx = lastRecordedNode.localPosition.x - targetNode.localPosition.x;
                    float dz = lastRecordedNode.localPosition.z - targetNode.localPosition.z;
                    float dist = Mathf.Sqrt(dx * dx + dz * dz);
                    
                    CampusEdge edge = new CampusEdge {
                        id = $"edge_{lastRecordedNode.id}_{targetNode.id}_{DateTime.Now.Ticks}",
                        fromNodeId = lastRecordedNode.id,
                        toNodeId = targetNode.id,
                        distance = Mathf.Max(0.1f, dist),
                        isAccessible = true
                    };
                    currentRecordedMap.edges.Add(edge);
                    lastRecordedNode = targetNode;
                    OnEdgeRecorded?.Invoke(edge);
                    Debug.Log($"[NodeRecorder] Reused endpoint {targetNode.id} instead of splitting.");
                    ClearUndoAfterGraphEdit("Join Path");
                    return true;
                }

                // Otherwise insert Intersection node
                CampusNode intersection = new CampusNode
                {
                    id = NextNodeId(),
                    label = "Intersection",
                    nodeType = NodeType.Intersection,
                    localPosition = splitPoint,
                    recordedTimestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                };
                currentRecordedMap.nodes.Add(intersection);

                // Create new edges with unique IDs
                string timestamp = DateTime.Now.Ticks.ToString();
                CampusEdge edgeAI = new CampusEdge {
                    id = $"edge_{nodeA.id}_{intersection.id}_{timestamp}",
                    fromNodeId = nodeA.id,
                    toNodeId = intersection.id,
                    distance = Vector3.Distance(new Vector3(nodeA.localPosition.x, 0, nodeA.localPosition.z), 
                                               new Vector3(splitPoint.x, 0, splitPoint.z)),
                    isAccessible = bestEdge.isAccessible,
                    isStairs = bestEdge.isStairs
                };
                CampusEdge edgeIB = new CampusEdge {
                    id = $"edge_{intersection.id}_{nodeB.id}_{timestamp}",
                    fromNodeId = intersection.id,
                    toNodeId = nodeB.id,
                    distance = Vector3.Distance(new Vector3(splitPoint.x, 0, splitPoint.z), 
                                               new Vector3(nodeB.localPosition.x, 0, nodeB.localPosition.z)),
                    isAccessible = bestEdge.isAccessible,
                    isStairs = bestEdge.isStairs
                };
                
                currentRecordedMap.edges.Remove(bestEdge);
                currentRecordedMap.edges.Add(edgeAI);
                currentRecordedMap.edges.Add(edgeIB);
                
                // Connect current recording to new junction
                float rdx = lastRecordedNode.localPosition.x - splitPoint.x;
                float rdz = lastRecordedNode.localPosition.z - splitPoint.z;
                CampusEdge recordingLink = new CampusEdge {
                    id = $"edge_{lastRecordedNode.id}_{intersection.id}_{timestamp}",
                    fromNodeId = lastRecordedNode.id,
                    toNodeId = intersection.id,
                    distance = Mathf.Max(0.1f, Mathf.Sqrt(rdx * rdx + rdz * rdz)),
                    isAccessible = true
                };
                currentRecordedMap.edges.Add(recordingLink);
                
                lastRecordedNode = intersection;
                CountNodeForAutosave();
                OnNodeRecorded?.Invoke(intersection);
                OnEdgeRecorded?.Invoke(edgeAI);
                OnEdgeRecorded?.Invoke(edgeIB);
                OnEdgeRecorded?.Invoke(recordingLink);
                
                Debug.Log($"[NodeRecorder] Split edge {bestEdge.id} and joined path at new Intersection {intersection.id}");
                ClearUndoAfterGraphEdit("Join Path");
                return true;
            }
            
            return false;
        }

        public void ClearRecordedMap()
        {
            nodesSinceAutosave = 0;
            if (currentRecordedMap != null)
            {
                currentRecordedMap.nodes.Clear();
                currentRecordedMap.edges.Clear();
            }
            lastRecordedNode = null;
            ClearDebugMarkers();

            if (MapDataManager.Instance != null && currentRecordedMap != null)
            {
                MapDataManager.Instance.SaveMapToPersistentData(currentRecordedMap);
            }

            Debug.Log("[NodeRecorder] Recorded map cleared.");
            OnRecordingStateChanged?.Invoke();
        }

        private void CountNodeForAutosave()
        {
            nodesSinceAutosave++;
            if (nodesSinceAutosave < 5) return;

            if (MapDataManager.Instance != null)
            {
                bool success = MapDataManager.Instance.SaveMapSilently(currentRecordedMap);
                Debug.Log($"[NodeRecorder] Five-node autosave: {currentRecordedMap.nodes.Count} nodes, success={success}.");
            }
            else
            {
                Debug.LogWarning($"[NodeRecorder] Autosave skipped: no MapDataManager ({currentRecordedMap.nodes.Count} nodes).");
            }
            nodesSinceAutosave = 0;
        }

        private void OnApplicationPause(bool pauseStatus)
        {
            if (!pauseStatus || !IsRecording || currentRecordedMap == null || currentRecordedMap.nodes.Count == 0)
                return;

            if (MapDataManager.Instance != null)
            {
                bool success = MapDataManager.Instance.SaveMapSilently(currentRecordedMap);
                Debug.Log($"[NodeRecorder] Pause autosave: {currentRecordedMap.nodes.Count} nodes, success={success}.");
            }
            else
            {
                Debug.LogWarning($"[NodeRecorder] Pause autosave skipped: no MapDataManager ({currentRecordedMap.nodes.Count} nodes).");
            }
        }

        private void SpawnDebugMarker(Vector3 worldPos)
{
            if (nodeDebugMarkerPrefab == null)
                return;
            GameObject marker = Instantiate(nodeDebugMarkerPrefab, worldPos, Quaternion.identity);
            if (mapRoot != null) marker.transform.SetParent(mapRoot);
            spawnedDebugMarkers.Add(marker);
        }

        private void ClearDebugMarkers()
        {
            foreach (var marker in spawnedDebugMarkers)
            {
                if (marker != null)
                    Destroy(marker);
            }
            spawnedDebugMarkers.Clear();
        }
    }
}
