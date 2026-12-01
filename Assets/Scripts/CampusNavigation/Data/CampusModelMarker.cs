using UnityEngine;

namespace CampusNavigation.Data
{
    /// <summary>
    /// A building entrance placed by hand in the 3D campus model (under MapRoot/CampusModel/Markers): a navigation
    /// destination. Campus Map Editor > Markers > Export Markers to Campus Map writes them into campus_map.json as
    /// Destination nodes in MapRoot-local metres (x = east, z = north, y = up), with their GPS position.
    /// Data only: it does nothing at runtime.
    /// </summary>
    [DisallowMultipleComponent]
    public class CampusModelMarker : MonoBehaviour
    {
        // Only entrances remain. Value 1 was QR Sign (removed 2026-12-02); a marker still set to it is skipped by the
        // export with a warning, so delete those objects.
        public enum MarkerKind
        {
            Entrance
        }

        [Tooltip("Entrance = a destination at a building door (placed on the ground, outside the wall).")]
        public MarkerKind kind = MarkerKind.Entrance;

        [Tooltip("Name shown in the destination list. Offices link to an entrance by this exact name " +
                 "(Location Database > Entrance Landmark).")]
        public string label = "";

        [Tooltip("Node ID written to the map. Filled in on the first export and kept, so office links by ID stay valid.")]
        public string nodeId = "";

        /// <summary>False for an old QR Sign marker (kind 1 in the scene file).</summary>
        public bool IsEntrance => kind == MarkerKind.Entrance;

        private void OnDrawGizmos()
        {
            Gizmos.color = IsEntrance ? new Color(0.1f, 0.8f, 0.2f) : new Color(1f, 0.2f, 0.2f);
            Vector3 p = transform.position;
            Gizmos.DrawLine(p, p + Vector3.up * 2.5f);
            Gizmos.DrawSphere(p + Vector3.up * 2.5f, 0.35f);
            Gizmos.DrawWireSphere(p, 0.5f);
#if UNITY_EDITOR
            string text = string.IsNullOrEmpty(label) ? "(entrance)" : label;
            if (!IsEntrance) text += "\n(old QR sign: delete)";
            UnityEditor.Handles.Label(p + Vector3.up * 3.0f, text);
#endif
        }
    }
}
