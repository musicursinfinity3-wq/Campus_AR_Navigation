using System;
using System.Collections.Generic;
using UnityEngine;

namespace CampusNavigation.Data
{
    /// <summary>
    /// Type of node in the campus network.
    /// </summary>
    public enum NodeType
    {
        Waypoint,       // Standard breadcrumb node along a sidewalk
        Intersection,   // Fork or junction where paths split/join
        Destination,    // Notable landmark (e.g., "Library", "Cafeteria", "Room 101")
        QRAnchor        // Physical calibration point with an attached QR code
    }

    [Serializable]
    public class CampusNode
    {
        public string id;               // Unique ID: e.g. "node_001" or "qr_hall_a"
        public string label;            // Human-readable name (e.g. "Science Hall Entrance")
        public NodeType nodeType;       // Classification of the node
        
        // Position in meters in MapRoot-local space (AR-tracked; +Z = the direction the camera faced
        // when the map was started). This is the only position the app uses.
        public Vector3 localPosition;

        // Legacy GPS metadata (GPS was removed 2026-11-10). Kept only so older map files still load;
        // the app no longer reads or writes these fields.
        public double latitude;
        public double longitude;
        public float altitude;
        public float horizontalAccuracy;
        public int sampleCount;

        public long recordedTimestamp;     // Unix timestamp (ms) when node was recorded

        // QR Anchor data (populated only if nodeType == NodeType.QRAnchor)
        public string qrPayload;        // Decoded string / Reference image name
        public Vector3 qrFacingEuler;   // Expected orientation/yaw (y component stores horizontal heading in degrees)
        public int anchorVersion = 0;   // 0 = legacy (camera Euler yaw), 2 = wall-normal projected in MapRoot space
    }

    [Serializable]
    public class CampusEdge
    {
        public string id;               // e.g. "edge_001_002"
        public string fromNodeId;
        public string toNodeId;
        public float distance;          // Distance in meters (edge weight for A*)
        public bool isAccessible;       // Wheelchair / ramp accessible
        public bool isStairs;           // Mark if path involves stairs
    }

    [Serializable]
    public class CampusMapData
    {
        public string mapVersion = "1.0.0";
        public string campusName = "Main Campus";
        public long savedTimestamp;     // Unix timestamp (ms) set on every save
        
        // Legacy GPS origin (GPS was removed 2026-11-10). Kept only so older map files still load; unused.
        public double originLatitude;
        public double originLongitude;
        public float originAltitude;

        public List<CampusNode> nodes = new List<CampusNode>();
        public List<CampusEdge> edges = new List<CampusEdge>();

        /// <summary>
        /// Current QR anchor convention version for wall-mounted image markers.
        /// Version 2 stores heading and position in MapRoot-local space using projected wall normals.
        /// </summary>
        public const int CURRENT_ANCHOR_VERSION = 2;

        /// <summary>
        /// Computes the horizontal facing heading in degrees [-180, 180] from a marker's outward normal.
        /// If mapRoot is null, calculates in World Space (used at runtime on detected markers).
        /// If mapRoot is provided, calculates in MapRoot Local Space (used at recording time).
        /// </summary>
        public static float ComputeMarkerHeading(Transform markerTransform, Transform mapRoot, out bool isFlat)
        {
            isFlat = false;
            if (markerTransform == null)
                return 0f;

            // In ARFoundation ARTrackedImage, transform.up points perpendicular OUT of the image surface.
            Vector3 outwardNormal = markerTransform.up;
            Vector3 topEdge = markerTransform.forward;

            Vector3 referenceNormal;
            Vector3 referenceTop;
            Vector3 upAxis;
            Vector3 forwardRef;

            if (mapRoot != null)
            {
                // In MapRoot local space
                referenceNormal = mapRoot.InverseTransformDirection(outwardNormal);
                referenceTop = mapRoot.InverseTransformDirection(topEdge);
                upAxis = Vector3.up;
                forwardRef = Vector3.forward;
            }
            else
            {
                // In World Space
                referenceNormal = outwardNormal;
                referenceTop = topEdge;
                upAxis = Vector3.up;
                forwardRef = Vector3.forward;
            }

            Vector3 projected = Vector3.ProjectOnPlane(referenceNormal, upAxis);
            if (projected.sqrMagnitude < 0.01f)
            {
                // Marker lies flat (normal is nearly vertical)
                isFlat = true;
                Vector3 projectedTop = Vector3.ProjectOnPlane(referenceTop, upAxis);
                if (projectedTop.sqrMagnitude < 0.001f)
                {
                    return 0f;
                }
                projected = projectedTop.normalized;
            }
            else
            {
                projected.Normalize();
            }

            return Vector3.SignedAngle(forwardRef, projected, upAxis);
        }

        /// <summary>
        /// Validates QR anchors in the map. Logs warnings for any legacy (v0) anchors.
        /// </summary>
        public static bool ValidateMapAnchors(CampusMapData mapData, out int legacyCount)
        {
            legacyCount = 0;
            if (mapData == null || mapData.nodes == null)
                return true;

            foreach (var node in mapData.nodes)
            {
                if (node.nodeType == NodeType.QRAnchor && node.anchorVersion < CURRENT_ANCHOR_VERSION)
                {
                    legacyCount++;
                    Debug.LogWarning(
                        $"<color=yellow>[CampusMapData] LEGACY QR ANCHOR DETECTED:</color> '{node.label}' ({node.id}, payload: '{node.qrPayload}') was recorded with legacy convention (v{node.anchorVersion}). " +
                        $"It cannot be used for wall-normal relocalization until re-recorded with v{CURRENT_ANCHOR_VERSION}."
                    );
                }
            }

            return legacyCount == 0;
        }

        /// <summary>
        /// Distance in meters between two nodes, measured horizontally on their MapRoot-local positions
        /// (AR-tracked, same frame A* and the AR route use). GPS is not used: its metres of error
        /// would give edge weights that don't match the drawn path.
        /// </summary>
        public static float CalculateNodeDistance(CampusNode a, CampusNode b)
        {
            if (a == null || b == null) return float.MaxValue;

            float dx = a.localPosition.x - b.localPosition.x;
            float dz = a.localPosition.z - b.localPosition.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        /// <summary>
        /// Map format written by the AR-tracked recorder. Maps with an older version (1.x) placed
        /// walkway nodes from GPS and should be re-recorded.
        /// </summary>
        public const string AR_RECORDED_MAP_VERSION = "2.0.0";

        /// <summary>True if node positions in this map were recorded from AR tracking (format 2.x or later).</summary>
        public static bool IsArRecordedMap(CampusMapData mapData)
        {
            if (mapData == null || string.IsNullOrEmpty(mapData.mapVersion)) return false;
            string major = mapData.mapVersion.Split('.')[0];
            return int.TryParse(major, out int m) && m >= 2;
        }
    }
}