using UnityEngine;

namespace CampusNavigation.Data
{
    /// <summary>
    /// A point placed by hand in the 3D campus model (under MapRoot/CampusModel/Markers):
    /// a building entrance (a navigation destination) or a wall-mounted QR sign (used to align the model).
    /// Tools > Campus Nav > Markers > Export Markers to Campus Map writes them into campus_map.json as
    /// Destination and QRAnchor nodes in MapRoot-local metres (x = east, z = north, y = up).
    /// Data only: it does nothing at runtime.
    /// </summary>
    [DisallowMultipleComponent]
    public class CampusModelMarker : MonoBehaviour
    {
        public enum MarkerKind
        {
            Entrance,
            QRSign
        }

        [Tooltip("Entrance = a destination at a building door (placed on the ground, outside the wall).\n" +
                 "QR Sign = a wall-mounted sign; its blue arrow (forward) must point out of the wall.")]
        public MarkerKind kind = MarkerKind.Entrance;

        [Tooltip("Name shown in the destination list (Entrance) or a short description (QR Sign). " +
                 "Offices link to an entrance by this exact name (Location Database > Entrance Landmark).")]
        public string label = "";

        [Tooltip("QR Sign only: the reference image name in CampusImageLibrary, e.g. BSU_QR_01.")]
        public string qrImageName = "";

        [Tooltip("Node ID written to the map. Filled in on the first export and kept, so office links by ID stay valid.")]
        public string nodeId = "";

        private void OnDrawGizmos()
        {
            if (kind == MarkerKind.Entrance)
            {
                Gizmos.color = new Color(0.1f, 0.8f, 0.2f);
                Vector3 p = transform.position;
                Gizmos.DrawLine(p, p + Vector3.up * 2.5f);
                Gizmos.DrawSphere(p + Vector3.up * 2.5f, 0.35f);
                Gizmos.DrawWireSphere(p, 0.5f);
            }
            else
            {
                Gizmos.color = new Color(0.2f, 0.45f, 1f);
                Matrix4x4 old = Gizmos.matrix;
                Gizmos.matrix = Matrix4x4.TRS(transform.position, transform.rotation, Vector3.one);
                Gizmos.DrawCube(Vector3.zero, new Vector3(0.2f, 0.2f, 0.01f));
                Gizmos.matrix = old;
                Gizmos.DrawLine(transform.position, transform.position + transform.forward * 1.0f);
                Gizmos.DrawSphere(transform.position + transform.forward * 1.0f, 0.08f);
            }
#if UNITY_EDITOR
            string text = string.IsNullOrEmpty(label) ? (kind == MarkerKind.Entrance ? "(entrance)" : "(QR sign)") : label;
            if (kind == MarkerKind.QRSign && !string.IsNullOrEmpty(qrImageName)) text += "\n" + qrImageName;
            UnityEditor.Handles.Label(transform.position + Vector3.up * (kind == MarkerKind.Entrance ? 3.0f : 0.4f), text);
#endif
        }
    }
}
