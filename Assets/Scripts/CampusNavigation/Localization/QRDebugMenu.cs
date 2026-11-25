using System.Collections.Generic;
using CampusNavigation.Data;
using CampusNavigation.Localization;
using CampusNavigation.Pathfinding;
using CampusNavigation.Admin;
using UnityEngine;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
using CampusNavigation.Diagnostics;
#endif

public class QRDebugMenu : MonoBehaviour
{
    [SerializeField]
    private bool showDebugMenu = true;

    #if UNITY_EDITOR || DEVELOPMENT_BUILD
        private const int NodesPerPage = 6;
        private int page;
        private int pendingPage = -1;
        private readonly List<CampusNode> scanTargets = new List<CampusNode>();

        /// <summary>True when the debug menu is allowed (Inspector: Show Debug Menu).</summary>
        public bool DebugMenuEnabled => showDebugMenu;

        /// <summary>Debug menu content, drawn by CampusNavigation.Diagnostics.DebugOverlay ("Menu" button).</summary>
        public void DrawDebugPanel()
        {
            // Apply a page change from the previous pass (changing what is drawn mid-pass breaks IMGUI layout)
            if (pendingPage >= 0 && Event.current.type == EventType.Layout)
            {
                page = pendingPage;
                pendingPage = -1;
            }

            DebugOverlay.Header("AR Navigation Debug");

            // Relocalization status
            bool isReloc = QRAnchorRelocalizer.Instance != null && QRAnchorRelocalizer.Instance.IsRelocalized;
            string status = isReloc
                ? $"<color=#4CD964>\u2713 RELOCALIZED ({QRAnchorRelocalizer.Instance.ActiveAnchorId})</color>"
                : "<color=#FF6B6B>\u2717 NOT RELOCALIZED</color>";
            DebugOverlay.Line(status);

            if (DebugOverlay.ActionButton("Reset Relocalization"))
            {
                QRAnchorRelocalizer.Instance?.ResetRelocalization();
            }

            // Recording actions
            var recorder = CampusNavigation.Admin.NodeRecorder.Instance;
            if (recorder != null && recorder.IsRecording)
            {
                GUILayout.Space(8f);
                DebugOverlay.Line("<b>Recording controls</b>");
                if (DebugOverlay.ActionButton("Simulate Record QR Anchor"))
                {
                    recorder.RecordQRAnchor("DEBUG_QR_PAYLOAD", "Debug Anchor");
                }
            }

            GUILayout.Space(8f);
            DebugOverlay.Line("<b>Simulate QR scan at node:</b>");

            if (MapDataManager.Instance?.CurrentMap?.nodes == null)
            {
                DebugOverlay.Line("No map loaded.");
                return;
            }

            scanTargets.Clear();
            foreach (var node in MapDataManager.Instance.CurrentMap.nodes)
            {
                if (node.nodeType == NodeType.Destination || node.nodeType == NodeType.QRAnchor)
                    scanTargets.Add(node);
            }

            if (scanTargets.Count == 0)
            {
                DebugOverlay.Line("No destinations or QR anchors in the map yet.");
                return;
            }

            // Paged list (touch-friendly; no scrolling needed)
            int pages = (scanTargets.Count + NodesPerPage - 1) / NodesPerPage;
            page = Mathf.Clamp(page, 0, pages - 1);
            int first = page * NodesPerPage;
            int last = Mathf.Min(first + NodesPerPage, scanTargets.Count);
            for (int i = first; i < last; i++)
            {
                if (DebugOverlay.ActionButton($"Scan: {scanTargets[i].label}"))
                {
                    SimulateScan(scanTargets[i]);
                }
            }

            if (pages > 1)
            {
                GUILayout.BeginHorizontal();
                if (DebugOverlay.ActionButton("< Prev") && page > 0)
                {
                    pendingPage = page - 1;
                }
                DebugOverlay.Line($"  {page + 1} / {pages}  ");
                if (DebugOverlay.ActionButton("Next >") && page < pages - 1)
                {
                    pendingPage = page + 1;
                }
                GUILayout.EndHorizontal();
            }
        }

        private void SimulateScan(CampusNode node)
        {
            if (QRAnchorRelocalizer.Instance != null && Camera.main != null && MapDataManager.Instance?.CurrentMap != null)
            {
                Transform cam = Camera.main.transform;
                var map = MapDataManager.Instance.CurrentMap;

                // Find the direction the path leaves this node towards the first neighbor
                float pathYaw = node.qrFacingEuler.y;
            
                // Find neighbors from the edge list
                CampusEdge neighborEdge = map.edges.Find(e => e.fromNodeId == node.id || e.toNodeId == node.id);
                if (neighborEdge != null)
                {
                    string otherId = neighborEdge.fromNodeId == node.id ? neighborEdge.toNodeId : neighborEdge.fromNodeId;
                    CampusNode otherNode = map.nodes.Find(n => n.id == otherId);
                    if (otherNode != null)
                    {
                        Vector3 toNext = (otherNode.localPosition - node.localPosition).normalized;
                        if (toNext.sqrMagnitude > 0.001f)
                        {
                            pathYaw = Mathf.Atan2(toNext.x, toNext.z) * Mathf.Rad2Deg;
                        }
                    }
                }

                // Create a temporary orientation facing the path heading
                CampusNode alignedNode = new CampusNode
                {
                    id = node.id,
                    label = node.label,
                    localPosition = node.localPosition,
                    qrFacingEuler = new Vector3(0f, pathYaw, 0f)
                };

                Debug.Log($"[Debug] Simulating scan at: {node.label} (Aligning forward towards first neighbor)");
                QRAnchorRelocalizer.Instance.RelocalizeMapRoot(cam, alignedNode);
            }
        }
    #endif
}
