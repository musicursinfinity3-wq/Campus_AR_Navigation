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
        Destination     // Building entrance (a navigation destination)
        // 3 was QRAnchor (QR signs, removed 2026-12-02 with the switch to GPS/VPS). Old map files that still
        // have nodeType 3 load fine: those nodes are simply ignored (nothing looks for that value).
    }

    [Serializable]
    public class CampusNode
    {
        public string id;               // Unique ID: e.g. "node_001"
        public string label;            // Human-readable name (e.g. "Science Hall Entrance")
        public NodeType nodeType;       // Classification of the node
        
        // Position in metres in MapRoot-local space (x = east, z = north, y = up). Routing and the arrows use this.
        public Vector3 localPosition;

        // GPS position of the node (WGS84). Written by the Editor export and by Fix Marker on Site (GPS);
        // GeoMapAligner converts between this and localPosition with the map's origin (originLatitude/Longitude).
        public double latitude;
        public double longitude;
        public float altitude;
        public float horizontalAccuracy;
        public int sampleCount;

        public long recordedTimestamp;     // Unix timestamp (ms) when node was recorded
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
        
        // GPS origin of MapRoot-local (0, 0, 0): GeoMapAligner places the map with it (x = east, z = north).
        public double originLatitude;
        public double originLongitude;
        public float originAltitude;

        public List<CampusNode> nodes = new List<CampusNode>();
        public List<CampusEdge> edges = new List<CampusEdge>();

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