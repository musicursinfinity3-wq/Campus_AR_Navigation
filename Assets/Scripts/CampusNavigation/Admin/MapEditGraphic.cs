using System;
using UnityEngine;
using UnityEngine.UI;

namespace CampusNavigation.Admin
{
    /// <summary>
    /// Full-screen uGUI graphic for the Map Editor's map. The editor fills its mesh in screen pixels
    /// (origin bottom-left, same as touch input) through <see cref="Populate"/>; uGUI keeps that orientation on
    /// every device, unlike GL drawing inside OnGUI. Created in code by MapEditTool; no scene setup.
    /// </summary>
    [RequireComponent(typeof(CanvasRenderer))] // Graphic itself doesn't add it; without it nothing is drawn
    public class MapEditGraphic : MaskableGraphic
    {
        public Action<VertexHelper> Populate;

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            Populate?.Invoke(vh);
        }
    }
}
