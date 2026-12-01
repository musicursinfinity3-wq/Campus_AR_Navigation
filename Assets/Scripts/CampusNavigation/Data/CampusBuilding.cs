using UnityEngine;

namespace CampusNavigation.Data
{
    /// <summary>
    /// Marks one building block of the imported 3D campus model (Tools > Campus Nav > Import OSM Campus Model).
    /// Stores where the block came from so later steps (NavMesh, occlusion, entrances) can find buildings by name.
    /// Data only: no runtime behaviour.
    /// </summary>
    [DisallowMultipleComponent]
    public class CampusBuilding : MonoBehaviour
    {
        [Tooltip("Building name shown to people (official BSU name where known). Empty for unnamed buildings.")]
        public string displayName = "";

        [Tooltip("OpenStreetMap element type the outline came from: way or relation.")]
        public string osmType = "way";

        [Tooltip("OpenStreetMap ID of the outline (for re-importing and checking against the map).")]
        public string osmId = "";

        [Tooltip("Height of the block in metres (set by the importer).")]
        public float height = 4f;
    }
}
