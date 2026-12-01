using UnityEngine;

namespace CampusNavigation.Visualizer
{
    /// <summary>
    /// On MapRoot/CampusModel (added by the OSM importer). When the app runs, the 3D campus model must not show
    /// over the camera, but buildings should still hide the arrows behind them:
    ///   - renderers under Imported/Buildings get an occlusion material (invisible, writes depth only, drawn
    ///     before everything else), so arrows and the pin behind a building are hidden like in real life;
    ///   - every other renderer in the model (ground, paths, paved areas, blocked areas and their red marks,
    ///     centre lanes) is turned off, so it neither shows nor hides anything.
    /// The baked NavMesh is not affected. Admin > X-ray View saves and restores this state.
    /// </summary>
    public class CampusModelVisibility : MonoBehaviour
    {
        private const string BuildingsPath = "Imported/Buildings";

        [Tooltip("Invisible material that only writes depth (AR/Occlusion from the AR template). Set by the importer.")]
        [SerializeField] private Material occlusionMaterial;

        [Tooltip("Keep the model visible in the Editor's Play mode (for testing on the PC). Phone builds always hide it.")]
        [SerializeField] private bool showModelInEditorPlayMode = true;

        private static CampusModelVisibility instance;
        private readonly System.Collections.Generic.List<Renderer> buildingOccluders = new System.Collections.Generic.List<Renderer>();

        /// <summary>
        /// Online version: GeoMapAligner turns building occlusion off while the GPS/VPS2 position is not precise,
        /// so a map that is a few metres off can't hide arrows that are really on the walkway.
        /// </summary>
        public static void SetBuildingOcclusion(bool on)
        {
            if (instance == null) return;
            foreach (Renderer r in instance.buildingOccluders)
                if (r != null) r.enabled = on;
        }

        /// <summary>Set by the importer.</summary>
        public Material OcclusionMaterial
        {
            get => occlusionMaterial;
            set => occlusionMaterial = value;
        }

        private void Awake()
        {
            instance = this;
#if UNITY_EDITOR
            if (showModelInEditorPlayMode) return;
#endif
            Apply();
        }

        private void Apply()
        {
            Material occluder = occlusionMaterial;
            if (occluder == null)
            {
                Shader shader = Shader.Find("AR/Occlusion");
                if (shader != null) occluder = new Material(shader) { name = "Campus Building Occluder (runtime)" };
            }
            if (occluder == null)
                Debug.LogWarning("[CampusModelVisibility] No occlusion material: buildings are hidden but won't hide arrows behind them. " +
                                 "Run the OSM import again (it assigns OcclusionMaterial).");

            Transform buildings = transform.Find(BuildingsPath);
            int occluders = 0, hidden = 0;
            foreach (Renderer r in GetComponentsInChildren<Renderer>(true))
            {
                bool isBuilding = buildings != null && r.transform.IsChildOf(buildings);
                if (isBuilding && occluder != null)
                {
                    Material[] mats = new Material[Mathf.Max(1, r.sharedMaterials.Length)];
                    for (int i = 0; i < mats.Length; i++) mats[i] = occluder;
                    r.sharedMaterials = mats;
                    r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    r.receiveShadows = false;
                    r.enabled = true;
                    buildingOccluders.Add(r);
                    occluders++;
                }
                else
                {
                    r.enabled = false;
                    hidden++;
                }
            }
            Debug.Log($"[CampusModelVisibility] Model hidden: {occluders} building occluders, {hidden} renderers off.");
        }
    }
}
