using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

namespace CampusNavigation.Pathfinding
{
    /// <summary>
    /// Finds a walkable route on the campus NavMesh (baked on MapRoot/CampusModel).
    /// The NavMesh Surface follows CampusModel when MapRoot moves after a QR scan, so the queries run in
    /// world space; the input and output points are MapRoot-local (x = east, z = north, y = 0 on the ground).
    /// </summary>
    public static class NavMeshRoutePlanner
    {
        /// <summary>Gap (m) under which an extra point at the user or the entrance is not added.</summary>
        private const float JoinTolerance = 0.3f;

        /// <summary>A straight-line check may touch the walkable edge this close (m) to its end and still pass.</summary>
        private const float EndTolerance = 0.25f;

        private static readonly NavMeshPath Path = new NavMeshPath();
        private static readonly List<Vector3> Corners = new List<Vector3>();

        /// <summary>
        /// Plans a route from <paramref name="fromLocal"/> (the user) to <paramref name="toLocal"/> (the entrance).
        /// On success, <paramref name="routeLocal"/> holds the corners from the user to the entrance (MapRoot-local,
        /// y = 0) and <paramref name="length"/> the horizontal route length. <paramref name="offMeshDistance"/> is
        /// how far the user stands from the nearest walkable point.
        /// </summary>
        public static bool TryPlan(Transform mapRoot, Vector3 fromLocal, Vector3 toLocal, float maxOffMeshDistance,
            float maxEntranceDistance, List<Vector3> routeLocal, out float length, out float offMeshDistance, out string error)
        {
            routeLocal.Clear();
            length = 0f;
            offMeshDistance = float.NaN;
            error = null;

            Vector3 fromGround = new Vector3(fromLocal.x, 0f, fromLocal.z);
            Vector3 toGround = new Vector3(toLocal.x, 0f, toLocal.z);
            Vector3 fromWorld = ToWorld(mapRoot, fromGround);
            Vector3 toWorld = ToWorld(mapRoot, toGround);

            if (!NavMesh.SamplePosition(fromWorld, out NavMeshHit startHit, Mathf.Max(1f, maxOffMeshDistance), NavMesh.AllAreas))
            {
                error = $"You are more than {maxOffMeshDistance:F0} m from any walkable campus area. Walk toward the campus and scan a QR code again.";
                return false;
            }
            offMeshDistance = HorizontalDistance(fromWorld, startHit.position);

            if (!NavMesh.SamplePosition(toWorld, out NavMeshHit endHit, Mathf.Max(0.5f, maxEntranceDistance), NavMesh.AllAreas))
            {
                error = "This entrance is not on a walkable area of the campus map. It needs to be moved in the model.";
                return false;
            }

            if (!NavMesh.CalculatePath(startHit.position, endHit.position, NavMesh.AllAreas, Path)
                || Path.status != NavMeshPathStatus.PathComplete
                || Path.corners.Length == 0)
            {
                error = "No walkable route was found to this destination.";
                return false;
            }

            // Straighten: Unity's path follows the chain of NavMesh triangles it searched, which can add small
            // bends where the triangles are cut (e.g. at walkway edges). Skip every corner that has a clear
            // straight line past it, so the route only bends where a building or blocked area is in the way.
            Corners.Clear();
            Corners.AddRange(Path.corners);
            Straighten(Corners);

            if (offMeshDistance > JoinTolerance) routeLocal.Add(fromGround);
            foreach (Vector3 c in Corners)
            {
                Vector3 l = ToLocal(mapRoot, c);
                routeLocal.Add(new Vector3(l.x, 0f, l.z));
            }
            if (HorizontalDistance(routeLocal[routeLocal.Count - 1], toGround) > JoinTolerance) routeLocal.Add(toGround);
            if (routeLocal.Count == 1) routeLocal.Add(toGround);

            for (int i = 0; i < routeLocal.Count - 1; i++)
                length += HorizontalDistance(routeLocal[i], routeLocal[i + 1]);
            return true;
        }

        /// <summary>
        /// True if a person can walk in a straight line between two MapRoot-local ground points
        /// (nothing not-walkable in between on the NavMesh).
        /// </summary>
        public static bool HasLineOfSight(Transform mapRoot, Vector3 aLocal, Vector3 bLocal)
        {
            Vector3 a = ToWorld(mapRoot, new Vector3(aLocal.x, 0f, aLocal.z));
            Vector3 b = ToWorld(mapRoot, new Vector3(bLocal.x, 0f, bLocal.z));
            if (!NavMesh.SamplePosition(a, out NavMeshHit ha, 2f, NavMesh.AllAreas)) return false;
            if (!NavMesh.SamplePosition(b, out NavMeshHit hb, 2f, NavMesh.AllAreas)) return false;
            return Clear(ha.position, hb.position);
        }

        /// <summary>
        /// Clear straight walk on the NavMesh from a to b. Route corners lie exactly on the edge of the walkable
        /// area (next to a building or blocked area), so a ray that only touches the edge at its very end
        /// still counts as clear.
        /// </summary>
        private static bool Clear(Vector3 a, Vector3 b)
        {
            if (!NavMesh.Raycast(a, b, out NavMeshHit hit, NavMesh.AllAreas)) return true;
            float total = HorizontalDistance(a, b);
            return hit.distance >= total - EndTolerance;
        }

        /// <summary>Greedy line-of-sight smoothing of world-space path corners (keeps first and last).</summary>
        private static void Straighten(List<Vector3> pts)
        {
            if (pts.Count < 3) return;
            int write = 1;
            int i = 0;
            while (i < pts.Count - 1)
            {
                int j = pts.Count - 1;
                while (j > i + 1 && !Clear(pts[i], pts[j])) j--;
                pts[write++] = pts[j];
                i = j;
            }
            pts.RemoveRange(write, pts.Count - write);
        }

        private static Vector3 ToWorld(Transform mapRoot, Vector3 local) =>
            mapRoot != null ? mapRoot.TransformPoint(local) : local;

        private static Vector3 ToLocal(Transform mapRoot, Vector3 world) =>
            mapRoot != null ? mapRoot.InverseTransformPoint(world) : world;

        private static float HorizontalDistance(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x, dz = a.z - b.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }
    }
}
