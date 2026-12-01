using UnityEngine;

namespace CampusNavigation.Data
{
    /// <summary>
    /// Added by the OSM importer to each path, centre lane, paved area and blocked area it builds, so the
    /// Path Editor (Tools > Campus Nav > Path Editor) knows which entry of the selection file an object came from.
    /// Data only: it does nothing at runtime.
    /// </summary>
    [DisallowMultipleComponent]
    public class CampusPathInfo : MonoBehaviour
    {
        public enum PathSource
        {
            OsmPath,
            ExtraPath,
            ExtraArea,
            BlockedArea
        }

        public PathSource source;

        [Tooltip("OpenStreetMap way ID (OsmPath only).")]
        public string osmId = "";

        [Tooltip("Index in extraPaths / extraAreas / blockedAreas of the selection file at import time.")]
        public int index = -1;

        [Tooltip("True on the narrow centre lane of a walkway.")]
        public bool isCenterLane;
    }
}
