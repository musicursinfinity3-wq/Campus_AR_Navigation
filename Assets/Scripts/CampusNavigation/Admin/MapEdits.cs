using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using CampusNavigation.Data;
using Unity.AI.Navigation;
using UnityEngine;
using UnityEngine.AI;

namespace CampusNavigation.Admin
{
    /// <summary>One changed blocked area in map_edits.json. Points are CampusModel-local metres (x = east, y = north),
    /// the same units as bsu_campus_selection.json.</summary>
    [Serializable]
    public class MapEditArea
    {
        public int index = -1;                                     // blockedAreas index in the APK's model; -1 = new area
        public string name = "";
        public bool deleted;
        public List<Vector2> points = new List<Vector2>();         // outline after the edit
        public List<Vector2> originalPoints = new List<Vector2>(); // outline in the APK's model before the edit (empty = new)
    }

    /// <summary>One changed (or new) building in map_edits.json. Same units as MapEditArea.</summary>
    [Serializable]
    public class MapEditBuilding
    {
        public string osmType = "";   // "way", "relation" or "custom"; "custom" for new ones
        public string osmId = "";     // new ones: "phone_..." (the Editor gives them a custom_N id on import)
        public bool isNew;
        public bool deleted;
        public string name = "";
        public float height;
        public List<Vector2> points = new List<Vector2>();
        public string originalName = "";
        public float originalHeight;
        public List<Vector2> originalPoints = new List<Vector2>();
    }

    /// <summary>One changed (or new) walkway or paved area in map_edits.json. Same units as MapEditArea.</summary>
    [Serializable]
    public class MapEditPath
    {
        public string source = "";    // "osm" (OpenStreetMap path), "extra" (traced walkway) or "area" (paved area)
        public string osmId = "";     // osm
        public int index = -1;        // extra / area: index in extraPaths / extraAreas in the APK's model
        public bool isNew;
        public bool deleted;
        public string name = "";
        public string kind = "";      // walkway kind (footway, ...)
        public float width;           // walkways (m)
        public List<Vector2> points = new List<Vector2>();   // walkway: centre line; paved area: outline
        public float originalWidth;
        public List<Vector2> originalPoints = new List<Vector2>();
    }

    [Serializable]
    public class MapEditFile
    {
        public int version = 3; // 2: buildings, 3: paths (older files have fewer lists and still load)
        public string time = "";
        public List<MapEditArea> blockedAreas = new List<MapEditArea>();
        public List<MapEditBuilding> buildings = new List<MapEditBuilding>();
        public List<MapEditPath> paths = new List<MapEditPath>();
    }

    /// <summary>Path = walkway (a centre line with a width), Paved = paved area (outline), Marker = entrance or QR sign.</summary>
    public enum MapShapeKind { Blocked, Building, Path, Paved, Marker }

    /// <summary>A blocked area or a building as the phone's Map Editor works on it (CampusModel-local outline).</summary>
    public class MapShapeState
    {
        public MapShapeKind kind;
        public int index = -1;          // blocked areas: blockedAreas index; -1 = new
        public string osmType = "";     // buildings
        public string osmId = "";
        public string name = "";
        public float height;            // buildings (m)
        public List<Vector2> points = new List<Vector2>();
        public bool deleted;
        public bool isNew;
        public bool locked;             // building made of several blocks: edit it in the Unity Editor
        public string pathSource = "";  // paths: "osm", "extra" or "area" (osmId or index says which one)
        public string pathKind = "";
        public float width;             // walkways (m)
        public string nodeId = "";      // markers: campus map node
        public bool isSign;             // markers: QR sign (else entrance)
        public float heading;           // QR signs: facing yaw in MapRoot space (degrees), as CampusNode.qrFacingEuler.y

        public bool IsLine => kind == MapShapeKind.Path;
        public int MinPoints => kind == MapShapeKind.Path ? 2 : kind == MapShapeKind.Marker ? 1 : 3;

        public MapShapeState Clone() => new MapShapeState
        {
            kind = kind, index = index, osmType = osmType, osmId = osmId, name = name, height = height,
            points = new List<Vector2>(points), deleted = deleted, isNew = isNew, locked = locked,
            pathSource = pathSource, pathKind = pathKind, width = width, nodeId = nodeId, isSign = isSign, heading = heading,
        };
    }

    /// <summary>
    /// Map edits made on the phone (Admin > Map Editor): blocked areas, buildings and paths. Saved to
    /// persistentDataPath/map_edits.json, applied to the campus model on this phone (CampusModel/Imported) and the
    /// NavMesh is rebuilt on the phone, so routes use the change at once. The Editor imports the same file into
    /// bsu_campus_selection.json (Campus Map Editor > Import Map Edits from Phone).
    /// Edits that no longer fit the model (already imported into a newer APK, or the map changed) are skipped.
    /// </summary>
    public static class MapEdits
    {
        public const string FileName = "map_edits.json";
        private const float BlockedHeight = 0.5f;   // same as OsmCampusImporter
        private const float MarkHeight = 0.04f;     // pathLift + 0.02 in OsmCampusImporter
        private const float MatchDistance = 1.0f;   // m: an edit's original outline must be this close to the model's
        private const float PathLift = 0.02f;       // OsmCampusImporter pathLift
        public const float DefaultBuildingHeight = 6f;
        public const float DefaultPathWidth = 2f;

        public static string FilePath => Path.Combine(Application.persistentDataPath, FileName);

        private class Baked
        {
            public MapShapeKind kind;
            public int index;
            public string osmType, osmId, name;
            public float height;
            public List<Vector2> ring;
            public bool locked;
            public GameObject main, mark;      // blocked: block + red mark; building: the block
            public Mesh mainMesh, markMesh;
            public bool mainActive, markActive;
            public string objectName;
            public CampusBuilding building;
            public string pathSource, pathKind;
            public float width, y;
            public List<GameObject> lanes = new List<GameObject>();   // centre lanes of a walkway (hidden once it changes)
            public List<bool> lanesActive = new List<bool>();

            public MapShapeState ToState() => new MapShapeState
            {
                kind = kind, index = index, osmType = osmType ?? "", osmId = osmId ?? "", name = name ?? "",
                height = height, points = new List<Vector2>(ring), locked = locked,
                pathSource = pathSource ?? "", pathKind = pathKind ?? "", width = width,
            };
        }

        private static readonly List<Baked> baked = new List<Baked>();
        private static readonly List<GameObject> created = new List<GameObject>();
        private static readonly HashSet<GameObject> managed = new HashSet<GameObject>();
        private static readonly List<MapShapeState> current = new List<MapShapeState>();
        private static bool captured;
        private static Transform mapRoot, model, blockedRoot, marksRoot, buildingsRoot, pathsRoot;
        private static NavMeshSurface surface;
        private static NavMeshData bakedData;
        private static Runner runner;
        private static bool rebuildQueued;

        public static Transform MapRoot => mapRoot;
        public static Transform Model => model;
        public static bool IsRebuilding { get; private set; }
        public static float RebuildProgress { get; private set; }
        public static string LastMessage { get; private set; } = "";
        public static int SkippedEdits { get; private set; }
        public static bool RoutesUseEdits => surface != null && bakedData != null && surface.navMeshData != bakedData;

        /// <summary>Fired on the main thread when a NavMesh rebuild finishes (ok = new NavMesh in use).</summary>
        public static event Action<bool> OnRebuilt;

        /// <summary>Building blocks and paths the Map Editor draws and edits itself (so it leaves them out of the background).</summary>
        public static bool IsManaged(GameObject go) => go != null && managed.Contains(go);

        // ------------------------------------------------------------------ startup

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Boot()
        {
            baked.Clear(); created.Clear(); current.Clear(); managed.Clear();
            captured = false; mapRoot = null; model = null; surface = null; bakedData = null; runner = null;
            IsRebuilding = false; rebuildQueued = false; SkippedEdits = 0; LastMessage = "";
            if (File.Exists(FilePath)) EnsureRunner(); // applies the saved edits in Start
        }

        private static Runner EnsureRunner()
        {
            if (runner == null)
            {
                GameObject go = new GameObject("Map Edits") { hideFlags = HideFlags.DontSave };
                runner = go.AddComponent<Runner>();
            }
            return runner;
        }

        private class Runner : MonoBehaviour
        {
            private IEnumerator Start()
            {
                yield return null; // let the scene's own Start run first (MapDataManager, CampusModelVisibility)
                if (!File.Exists(FilePath) || !EnsureCaptured()) yield break;
                int applied = ApplyFile(Load());
                Debug.Log($"[MapEdits] Startup: {applied} phone map edit(s) applied, {SkippedEdits} skipped.");
                if (applied > 0) Rebuild();
            }
        }

        // ------------------------------------------------------------------ reading the model

        /// <summary>Finds MapRoot/CampusModel and records the blocked areas and buildings as baked into the APK (once).</summary>
        public static bool EnsureCaptured()
        {
            if (captured && model != null) return true;
            baked.Clear();
            managed.Clear();
            GameObject rootGo = GameObject.Find("MapRoot");
            mapRoot = rootGo != null ? rootGo.transform : null;
            model = mapRoot != null ? mapRoot.Find("CampusModel") : null;
            if (model == null) { LastMessage = "No MapRoot/CampusModel in the scene."; return false; }
            surface = model.GetComponent<NavMeshSurface>();
            if (surface == null) surface = model.GetComponentInChildren<NavMeshSurface>(true);
            bakedData = surface != null ? surface.navMeshData : null;

            Transform imported = model.Find("Imported");
            blockedRoot = imported != null ? imported.Find("Blocked") : null;
            marksRoot = imported != null ? imported.Find("BlockedMarks") : null;
            buildingsRoot = imported != null ? imported.Find("Buildings") : null;
            pathsRoot = imported != null ? imported.Find("Paths") : null;
            Transform lanesRoot = imported != null ? imported.Find("CenterLanes") : null;
            int unreadable = 0;

            // ---- blocked areas: the red mark is a flat polygon whose vertices are the outline, in order
            var blocks = new Dictionary<int, GameObject>();
            if (blockedRoot != null)
                foreach (CampusPathInfo info in blockedRoot.GetComponentsInChildren<CampusPathInfo>(true))
                    if (info.source == CampusPathInfo.PathSource.BlockedArea && info.index >= 0) blocks[info.index] = info.gameObject;
            if (marksRoot != null)
            {
                foreach (CampusPathInfo info in marksRoot.GetComponentsInChildren<CampusPathInfo>(true))
                {
                    if (info.source != CampusPathInfo.PathSource.BlockedArea || info.index < 0) continue;
                    Mesh mesh = info.TryGetComponent(out MeshFilter mf) ? mf.sharedMesh : null;
                    if (mesh == null) continue;
                    if (!mesh.isReadable) { unreadable++; continue; }
                    var ring = new List<Vector2>();
                    foreach (Vector3 v in mesh.vertices)
                    {
                        Vector3 m = model.InverseTransformPoint(info.transform.TransformPoint(v));
                        ring.Add(new Vector2(m.x, m.z));
                    }
                    blocks.TryGetValue(info.index, out GameObject block);
                    baked.Add(new Baked
                    {
                        kind = MapShapeKind.Blocked,
                        index = info.index,
                        name = NameFromObject(info.gameObject.name),
                        ring = ring,
                        main = block,
                        mark = info.gameObject,
                        mainMesh = block != null && block.TryGetComponent(out MeshFilter bmf) ? bmf.sharedMesh : null,
                        markMesh = mesh,
                        mainActive = block != null && block.activeSelf,
                        markActive = info.gameObject.activeSelf,
                    });
                }
            }

            // ---- buildings: each block is a prism (OsmCampusImporter.BuildPrism): N roof corners, then 4 wall
            //      vertices per side, so the first N of the 5N vertices are the outline at roof height.
            if (buildingsRoot != null)
            {
                CampusBuilding[] all = buildingsRoot.GetComponentsInChildren<CampusBuilding>(true);
                var blocksPerBuilding = new Dictionary<string, int>();
                foreach (CampusBuilding cb in all)
                {
                    string key = cb.osmType + ":" + cb.osmId;
                    blocksPerBuilding[key] = blocksPerBuilding.TryGetValue(key, out int c) ? c + 1 : 1;
                }
                foreach (CampusBuilding cb in all)
                {
                    Mesh mesh = cb.TryGetComponent(out MeshFilter mf) ? mf.sharedMesh : null;
                    if (mesh == null) continue;
                    if (!mesh.isReadable) { unreadable++; continue; }
                    Vector3[] v = mesh.vertices;
                    if (v.Length < 15 || v.Length % 5 != 0) continue; // not a plain prism: stays a background shape
                    int n = v.Length / 5;
                    var ring = new List<Vector2>(n);
                    for (int i = 0; i < n; i++)
                    {
                        Vector3 m = model.InverseTransformPoint(cb.transform.TransformPoint(v[i]));
                        ring.Add(new Vector2(m.x, m.z));
                    }
                    float top = model.InverseTransformPoint(cb.transform.TransformPoint(v[0])).y;
                    float bottom = model.InverseTransformPoint(cb.transform.TransformPoint(v[n])).y;
                    baked.Add(new Baked
                    {
                        kind = MapShapeKind.Building,
                        osmType = cb.osmType ?? "",
                        osmId = cb.osmId ?? "",
                        name = cb.displayName ?? "",
                        height = Mathf.Max(0.5f, top - bottom),
                        ring = ring,
                        locked = blocksPerBuilding[cb.osmType + ":" + cb.osmId] > 1,
                        main = cb.gameObject,
                        mainMesh = mesh,
                        mainActive = cb.gameObject.activeSelf,
                        objectName = cb.gameObject.name,
                        building = cb,
                    });
                    managed.Add(cb.gameObject);
                }
            }
            // ---- paths: walkways are strips (OsmCampusImporter.BuildStrip: a left and a right vertex per point of the
            //      centre line), paved areas are flat polygons whose vertices are the outline
            var lanes = new Dictionary<string, List<GameObject>>();
            if (lanesRoot != null)
                foreach (CampusPathInfo info in lanesRoot.GetComponentsInChildren<CampusPathInfo>(true))
                {
                    string key = PathKey(info);
                    if (!lanes.TryGetValue(key, out List<GameObject> list)) lanes[key] = list = new List<GameObject>();
                    list.Add(info.gameObject);
                }
            if (pathsRoot != null)
            {
                foreach (CampusPathInfo info in pathsRoot.GetComponentsInChildren<CampusPathInfo>(true))
                {
                    if (info.isCenterLane || info.source == CampusPathInfo.PathSource.BlockedArea) continue;
                    Mesh mesh = info.TryGetComponent(out MeshFilter mf) ? mf.sharedMesh : null;
                    if (mesh == null) continue;
                    if (!mesh.isReadable) { unreadable++; continue; }
                    Vector3[] raw = mesh.vertices;
                    var v = new Vector3[raw.Length];
                    for (int i = 0; i < raw.Length; i++) v[i] = model.InverseTransformPoint(info.transform.TransformPoint(raw[i]));
                    bool paved = info.source == CampusPathInfo.PathSource.ExtraArea;
                    var pts = new List<Vector2>();
                    float width = 0f;
                    if (paved)
                    {
                        if (v.Length < 3) continue;
                        foreach (Vector3 p in v) pts.Add(new Vector2(p.x, p.z));
                    }
                    else
                    {
                        if (v.Length < 4 || v.Length % 2 != 0) continue;
                        for (int i = 0; i + 1 < v.Length; i += 2) pts.Add(new Vector2((v[i].x + v[i + 1].x) * 0.5f, (v[i].z + v[i + 1].z) * 0.5f));
                        width = new Vector2(v[0].x - v[1].x, v[0].z - v[1].z).magnitude; // the ends are not widened
                    }
                    lanes.TryGetValue(PathKey(info), out List<GameObject> myLanes);
                    var b = new Baked
                    {
                        kind = paved ? MapShapeKind.Paved : MapShapeKind.Path,
                        index = info.index,
                        osmId = info.osmId ?? "",
                        name = NameFromObject(info.gameObject.name),
                        ring = pts,
                        main = info.gameObject,
                        mainMesh = mesh,
                        mainActive = info.gameObject.activeSelf,
                        pathSource = SourceName(info.source),
                        pathKind = PathKindFromObject(info.gameObject.name),
                        width = width,
                        y = v[0].y,
                    };
                    if (myLanes != null)
                        foreach (GameObject lane in myLanes) { b.lanes.Add(lane); b.lanesActive.Add(lane.activeSelf); }
                    baked.Add(b);
                    managed.Add(info.gameObject);
                }
            }
            if (unreadable > 0) Debug.LogWarning($"[MapEdits] {unreadable} model mesh(es) can't be read on this phone; they are not editable.");

            ResetCurrent();
            captured = true;
            return true;
        }

        private static void ResetCurrent()
        {
            current.Clear();
            foreach (Baked b in baked) current.Add(b.ToState());
        }

        private static string SourceName(CampusPathInfo.PathSource s) =>
            s == CampusPathInfo.PathSource.OsmPath ? "osm" : s == CampusPathInfo.PathSource.ExtraArea ? "area" : "extra";

        private static string PathKey(CampusPathInfo info) => SourceName(info.source) + ":" + info.osmId + ":" + info.index;

        /// <summary>"Path footway 1234 (Name)" or "Path footway extra 3" -> "footway".</summary>
        private static string PathKindFromObject(string objectName)
        {
            string[] parts = objectName.Split(' ');
            return parts.Length >= 2 && parts[0] == "Path" ? parts[1] : "footway";
        }

        private static bool SamePath(Baked b, MapShapeState s) =>
            (b.kind == MapShapeKind.Path || b.kind == MapShapeKind.Paved) && b.pathSource == s.pathSource
            && (b.pathSource == "osm" ? b.osmId == s.osmId : b.index == s.index);

        /// <summary>"Blocked 3 (Flower bed)" -> "Flower bed".</summary>
        private static string NameFromObject(string objectName)
        {
            int a = objectName.IndexOf('('), b = objectName.LastIndexOf(')');
            return a >= 0 && b > a ? objectName.Substring(a + 1, b - a - 1) : "";
        }

        /// <summary>Copy of the shapes as the phone uses them now (APK model plus applied edits).</summary>
        public static List<MapShapeState> GetCurrentShapes()
        {
            var list = new List<MapShapeState>();
            if (!EnsureCaptured()) return list;
            foreach (MapShapeState s in current) list.Add(s.Clone());
            AddMarkers(list);
            return list;
        }

        // ------------------------------------------------------------------ markers (entrances and QR signs)

        /// <summary>Entrances and QR signs from the campus map, as they are now (moves are saved straight into it).</summary>
        private static void AddMarkers(List<MapShapeState> list)
        {
            CampusMapData map = MapDataManager.Instance != null ? MapDataManager.Instance.CurrentMap : null;
            if (map?.nodes == null || mapRoot == null) return;
            foreach (CampusNode n in map.nodes)
            {
                if (n.nodeType != NodeType.QRAnchor && n.nodeType != NodeType.Destination) continue;
                list.Add(new MapShapeState
                {
                    kind = MapShapeKind.Marker,
                    nodeId = n.id,
                    name = string.IsNullOrEmpty(n.label) ? n.id : n.label,
                    isSign = n.nodeType == NodeType.QRAnchor,
                    heading = n.qrFacingEuler.y,
                    points = new List<Vector2> { RootToModel2D(n.localPosition) },
                });
            }
        }

        public static Vector2 RootToModel2D(Vector3 rootLocal)
        {
            Vector3 m = model.InverseTransformPoint(mapRoot.TransformPoint(rootLocal));
            return new Vector2(m.x, m.z);
        }

        /// <summary>A QR sign's facing (yaw in MapRoot space) as a direction on the map (x = east, y = north).</summary>
        public static Vector2 HeadingToMapDir(float yaw)
        {
            float r = yaw * Mathf.Deg2Rad;
            Vector3 d = model.InverseTransformDirection(mapRoot.TransformDirection(new Vector3(Mathf.Sin(r), 0f, Mathf.Cos(r))));
            Vector2 v = new Vector2(d.x, d.z);
            return v.sqrMagnitude > 0.0001f ? v.normalized : Vector2.up;
        }

        public static float MapDirToHeading(Vector2 dir)
        {
            Vector3 d = mapRoot.InverseTransformDirection(model.TransformDirection(new Vector3(dir.x, 0f, dir.y)));
            return Mathf.DeltaAngle(0f, Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg);
        }

        /// <summary>
        /// Moves and turns the markers the Map Editor changed, saves the phone's campus map and writes each change to
        /// marker_fixes.json (the same file Fix Marker on Site writes; the Editor imports it with Import Marker Fixes
        /// from Phone). Returns the number of markers changed.
        /// </summary>
        public static int SaveMarkers(List<MapShapeState> shapes, out string error)
        {
            error = null;
            CampusMapData map = MapDataManager.Instance != null ? MapDataManager.Instance.CurrentMap : null;
            if (map?.nodes == null || !EnsureCaptured()) return 0;
            var changed = new List<(CampusNode node, string kind)>();
            foreach (MapShapeState s in shapes)
            {
                if (s.kind != MapShapeKind.Marker || s.points.Count == 0) continue;
                CampusNode n = map.nodes.Find(x => x.id == s.nodeId);
                if (n == null) continue;
                bool moved = Vector2.Distance(RootToModel2D(n.localPosition), s.points[0]) > 0.01f;
                bool turned = s.isSign && Mathf.Abs(Mathf.DeltaAngle(n.qrFacingEuler.y, s.heading)) > 0.1f;
                if (!moved && !turned) continue;
                if (moved)
                {
                    Vector3 root = mapRoot.InverseTransformPoint(model.TransformPoint(new Vector3(s.points[0].x, 0f, s.points[0].y)));
                    n.localPosition = new Vector3(root.x, n.localPosition.y, root.z); // keep the marker's height
                }
                if (turned) n.qrFacingEuler = new Vector3(0f, s.heading, 0f);
                changed.Add((n, s.isSign ? "QRSign" : "Entrance"));
            }
            if (changed.Count == 0) return 0;
            if (!MapDataManager.Instance.SaveMapSilently(map)) error = "The markers moved, but the phone's map could not be saved.";
            foreach (var (node, kind) in changed)
                if (!AdminToolsController.WriteMarkerFix(node, kind, out string e)) error = e;
            Debug.Log($"[MapEdits] {changed.Count} marker(s) moved or turned in the Map Editor.");
            return changed.Count;
        }

        // ------------------------------------------------------------------ file

        public static MapEditFile Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return new MapEditFile();
                MapEditFile f = JsonUtility.FromJson<MapEditFile>(File.ReadAllText(FilePath));
                if (f == null) return new MapEditFile();
                f.blockedAreas ??= new List<MapEditArea>();
                f.buildings ??= new List<MapEditBuilding>();
                f.paths ??= new List<MapEditPath>();
                return f;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[MapEdits] Could not read " + FileName + ": " + ex.Message);
                return new MapEditFile();
            }
        }

        /// <summary>
        /// Saves the Map Editor's shapes (only the ones that differ from the APK's model), applies them to the model
        /// on this phone and starts the NavMesh rebuild. Returns the number of changed shapes.
        /// </summary>
        public static int SaveAndApply(List<MapShapeState> shapes, out string error)
        {
            error = null;
            if (!EnsureCaptured()) { error = LastMessage; return 0; }
            var file = new MapEditFile { time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) };
            int newBuilding = 0;
            foreach (MapShapeState s in shapes)
            {
                if (s.kind == MapShapeKind.Blocked)
                {
                    if (s.isNew)
                    {
                        if (s.deleted || s.points.Count < 3) continue;
                        file.blockedAreas.Add(new MapEditArea { index = -1, name = s.name, points = new List<Vector2>(s.points) });
                        continue;
                    }
                    Baked b = baked.Find(x => x.kind == MapShapeKind.Blocked && x.index == s.index);
                    if (b == null || (!s.deleted && SameRing(s.points, b.ring))) continue;
                    file.blockedAreas.Add(new MapEditArea
                    {
                        index = s.index, name = s.name, deleted = s.deleted,
                        points = s.deleted ? new List<Vector2>() : new List<Vector2>(s.points),
                        originalPoints = new List<Vector2>(b.ring),
                    });
                }
                else if (s.kind == MapShapeKind.Path || s.kind == MapShapeKind.Paved)
                {
                    if (s.isNew)
                    {
                        if (s.deleted || s.points.Count < s.MinPoints) continue;
                        file.paths.Add(new MapEditPath
                        {
                            source = s.kind == MapShapeKind.Paved ? "area" : "extra", isNew = true, name = s.name,
                            kind = string.IsNullOrEmpty(s.pathKind) ? "footway" : s.pathKind, width = s.width,
                            points = new List<Vector2>(s.points),
                        });
                        continue;
                    }
                    Baked b = baked.Find(x => SamePath(x, s));
                    if (b == null) continue;
                    bool changed = s.deleted || !SameRing(s.points, b.ring) || Mathf.Abs(s.width - b.width) > 0.01f;
                    if (!changed) continue;
                    file.paths.Add(new MapEditPath
                    {
                        source = s.pathSource, osmId = s.osmId, index = s.index, deleted = s.deleted, name = s.name,
                        kind = s.pathKind, width = s.width,
                        points = s.deleted ? new List<Vector2>() : new List<Vector2>(s.points),
                        originalWidth = b.width, originalPoints = new List<Vector2>(b.ring),
                    });
                }
                else if (s.kind == MapShapeKind.Building)
                {
                    if (s.locked) continue;
                    if (s.isNew)
                    {
                        if (s.deleted || s.points.Count < 3) continue;
                        string id = string.IsNullOrEmpty(s.osmId) ? $"phone_{DateTime.Now:yyyyMMddHHmmss}_{++newBuilding}" : s.osmId;
                        s.osmId = id;
                        file.buildings.Add(new MapEditBuilding
                        {
                            osmType = "custom", osmId = id, isNew = true, name = s.name, height = s.height,
                            points = new List<Vector2>(s.points),
                        });
                        continue;
                    }
                    Baked b = baked.Find(x => x.kind == MapShapeKind.Building && !x.locked && x.osmType == s.osmType && x.osmId == s.osmId);
                    if (b == null) continue;
                    bool changed = s.deleted || !SameRing(s.points, b.ring) || (s.name ?? "") != (b.name ?? "")
                                   || Mathf.Abs(s.height - b.height) > 0.01f;
                    if (!changed) continue;
                    file.buildings.Add(new MapEditBuilding
                    {
                        osmType = s.osmType, osmId = s.osmId, deleted = s.deleted, name = s.name, height = s.height,
                        points = s.deleted ? new List<Vector2>() : new List<Vector2>(s.points),
                        originalName = b.name, originalHeight = b.height, originalPoints = new List<Vector2>(b.ring),
                    });
                }
            }
            int count = file.blockedAreas.Count + file.buildings.Count + file.paths.Count;
            try
            {
                if (count == 0) { if (File.Exists(FilePath)) File.Delete(FilePath); }
                else File.WriteAllText(FilePath, JsonUtility.ToJson(file, true));
            }
            catch (Exception ex)
            {
                error = "Could not save " + FileName + ": " + ex.Message;
                return 0;
            }
            if (count == 0)
            {
                ResetToApk(); // everything is back to the APK's shapes: use the APK's NavMesh again, no rebuild
                return 0;
            }
            ApplyFile(file);
            Rebuild();
            return count;
        }

        /// <summary>
        /// Re-reads map_edits.json after it was replaced (Share Map Edits > Load shared edits): applies it, or puts the
        /// APK's model back if there is none. Returns how many edits were applied (SkippedEdits: how many didn't fit).
        /// </summary>
        public static int ReloadFromFile()
        {
            if (!File.Exists(FilePath)) { ResetToApk(); return 0; }
            if (!EnsureCaptured()) return 0;
            int applied = ApplyFile(Load());
            Rebuild();
            return applied;
        }

        /// <summary>Deletes map_edits.json and puts the APK's model and NavMesh back.</summary>
        public static void ResetToApk()
        {
            try { if (File.Exists(FilePath)) File.Delete(FilePath); }
            catch (Exception ex) { Debug.LogWarning("[MapEdits] Could not delete " + FileName + ": " + ex.Message); }
            if (!EnsureCaptured()) return;
            RestoreModel();
            ResetCurrent();
            SkippedEdits = 0;
            if (surface != null && bakedData != null && surface.navMeshData != bakedData)
            {
                NavMeshData edited = surface.navMeshData;
                surface.RemoveData();
                surface.navMeshData = bakedData;
                surface.AddData();
                if (edited != null) UnityEngine.Object.Destroy(edited);
            }
            LastMessage = "Phone edits removed: the map and routes are back to this APK's.";
            OnRebuilt?.Invoke(true);
        }

        // ------------------------------------------------------------------ applying to the model

        /// <summary>Puts the APK's model back, then applies every edit that still fits. Returns how many were applied.</summary>
        private static int ApplyFile(MapEditFile file)
        {
            RestoreModel();
            ResetCurrent();
            SkippedEdits = 0;
            int applied = 0;

            foreach (MapEditArea e in file.blockedAreas)
            {
                if (e == null) continue;
                if (e.index < 0)
                {
                    if (e.deleted || e.points == null || e.points.Count < 3) continue;
                    if (AlreadyInModel(MapShapeKind.Blocked, e.points)) { SkippedEdits++; continue; }
                    CreateBlocked(e.name, e.points);
                    current.Add(new MapShapeState { kind = MapShapeKind.Blocked, index = -1, isNew = true, name = e.name ?? "", points = new List<Vector2>(e.points) });
                    applied++;
                    continue;
                }
                Baked area = baked.Find(b => b.kind == MapShapeKind.Blocked && b.index == e.index);
                if (area == null || !Matches(area.ring, e.originalPoints)) { SkippedEdits++; continue; }
                MapShapeState state = current.Find(s => s.kind == MapShapeKind.Blocked && s.index == e.index);
                if (e.deleted)
                {
                    if (area.main != null) area.main.SetActive(false);
                    if (area.mark != null) area.mark.SetActive(false);
                    if (state != null) state.deleted = true;
                }
                else
                {
                    if (e.points == null || e.points.Count < 3) { SkippedEdits++; continue; }
                    SetBlockedShape(area.main, area.mark, e.points);
                    if (state != null) state.points = new List<Vector2>(e.points);
                }
                applied++;
            }

            foreach (MapEditBuilding e in file.buildings)
            {
                if (e == null) continue;
                if (e.isNew)
                {
                    if (e.deleted || e.points == null || e.points.Count < 3) continue;
                    if (AlreadyInModel(MapShapeKind.Building, e.points)) { SkippedEdits++; continue; }
                    float h = e.height > 0f ? e.height : DefaultBuildingHeight;
                    CreateBuilding(e.osmId, e.name, e.points, h);
                    current.Add(new MapShapeState
                    {
                        kind = MapShapeKind.Building, osmType = "custom", osmId = e.osmId, isNew = true,
                        name = e.name ?? "", height = h, points = new List<Vector2>(e.points),
                    });
                    applied++;
                    continue;
                }
                Baked b = baked.Find(x => x.kind == MapShapeKind.Building && !x.locked && x.osmType == e.osmType && x.osmId == e.osmId);
                if (b == null || !Matches(b.ring, e.originalPoints)) { SkippedEdits++; continue; }
                MapShapeState state = current.Find(s => s.kind == MapShapeKind.Building && s.osmType == e.osmType && s.osmId == e.osmId);
                if (e.deleted)
                {
                    if (b.main != null) b.main.SetActive(false);
                    if (state != null) state.deleted = true;
                }
                else
                {
                    if (e.points == null || e.points.Count < 3) { SkippedEdits++; continue; }
                    float h = e.height > 0f ? e.height : b.height;
                    SetBuildingShape(b.main, e.points, h, e.name);
                    if (state != null) { state.points = new List<Vector2>(e.points); state.height = h; state.name = e.name ?? ""; }
                }
                applied++;
            }

            foreach (MapEditPath e in file.paths)
            {
                if (e == null) continue;
                bool paved = e.source == "area";
                MapShapeKind kind = paved ? MapShapeKind.Paved : MapShapeKind.Path;
                int min = paved ? 3 : 2;
                float w = e.width > 0f ? e.width : DefaultPathWidth;
                if (e.isNew)
                {
                    if (e.deleted || e.points == null || e.points.Count < min) continue;
                    if (AlreadyInModel(kind, e.points)) { SkippedEdits++; continue; }
                    CreatePath(paved, e.name, e.kind, e.points, w);
                    current.Add(new MapShapeState
                    {
                        kind = kind, isNew = true, pathSource = paved ? "area" : "extra", index = -1, name = e.name ?? "",
                        pathKind = e.kind ?? "footway", width = paved ? 0f : w, points = new List<Vector2>(e.points),
                    });
                    applied++;
                    continue;
                }
                var key = new MapShapeState { pathSource = e.source, osmId = e.osmId, index = e.index };
                Baked b = baked.Find(x => SamePath(x, key));
                if (b == null || !Matches(b.ring, e.originalPoints)) { SkippedEdits++; continue; }
                MapShapeState state = current.Find(s => (s.kind == MapShapeKind.Path || s.kind == MapShapeKind.Paved) && !s.isNew
                                                        && s.pathSource == e.source && (e.source == "osm" ? s.osmId == e.osmId : s.index == e.index));
                foreach (GameObject lane in b.lanes) if (lane != null) lane.SetActive(false);
                if (e.deleted)
                {
                    if (b.main != null) b.main.SetActive(false);
                    if (state != null) state.deleted = true;
                }
                else
                {
                    if (e.points == null || e.points.Count < min) { SkippedEdits++; continue; }
                    float width = paved ? 0f : (e.width > 0f ? e.width : b.width);
                    SetPathShape(b.main, paved, e.points, width, b.y);
                    if (state != null) { state.points = new List<Vector2>(e.points); state.width = width; }
                }
                applied++;
            }
            return applied;
        }

        private static bool Matches(List<Vector2> modelRing, List<Vector2> original)
        {
            return original != null && original.Count >= 3 && Vector2.Distance(Centroid(modelRing), Centroid(original)) <= MatchDistance;
        }

        /// <summary>A new shape that is already in this APK (imported in the Editor): same place and number of corners.</summary>
        private static bool AlreadyInModel(MapShapeKind kind, List<Vector2> pts)
        {
            Vector2 c = Centroid(pts);
            return baked.Exists(b => b.kind == kind && b.ring.Count == pts.Count && Vector2.Distance(Centroid(b.ring), c) < 0.5f);
        }

        private static void RestoreModel()
        {
            foreach (Baked b in baked)
            {
                if (b.main != null)
                {
                    if (b.main.TryGetComponent(out MeshFilter mf) && mf.sharedMesh != b.mainMesh) { DestroyRuntimeMesh(mf.sharedMesh); mf.sharedMesh = b.mainMesh; }
                    b.main.SetActive(b.mainActive);
                }
                if (b.mark != null)
                {
                    if (b.mark.TryGetComponent(out MeshFilter mf) && mf.sharedMesh != b.markMesh) { DestroyRuntimeMesh(mf.sharedMesh); mf.sharedMesh = b.markMesh; }
                    b.mark.SetActive(b.markActive);
                }
                if (b.building != null)
                {
                    b.building.displayName = b.name;
                    b.building.height = b.height;
                    b.building.gameObject.name = b.objectName;
                }
                for (int i = 0; i < b.lanes.Count; i++) if (b.lanes[i] != null) b.lanes[i].SetActive(b.lanesActive[i]);
            }
            foreach (GameObject go in created)
            {
                if (go == null) continue;
                managed.Remove(go);
                if (go.TryGetComponent(out MeshFilter mf)) DestroyRuntimeMesh(mf.sharedMesh);
                UnityEngine.Object.Destroy(go);
            }
            created.Clear();
        }

        private static void DestroyRuntimeMesh(Mesh m)
        {
            if (m != null && m.name.StartsWith("PhoneEdit_", StringComparison.Ordinal)) UnityEngine.Object.Destroy(m);
        }

        private static void SetBlockedShape(GameObject block, GameObject mark, List<Vector2> ring)
        {
            List<Vector2> cw = Clockwise(ring);
            if (block != null)
            {
                if (block.TryGetComponent(out MeshFilter mf)) { DestroyRuntimeMesh(mf.sharedMesh); mf.sharedMesh = BuildPrism(block.transform, cw, BlockedHeight, "PhoneEdit_Blocked"); }
                block.SetActive(true);
            }
            if (mark != null)
            {
                if (mark.TryGetComponent(out MeshFilter mf)) { DestroyRuntimeMesh(mf.sharedMesh); mf.sharedMesh = BuildFlat(mark.transform, cw, MarkHeight); }
                mark.SetActive(true);
            }
        }

        private static void SetBuildingShape(GameObject go, List<Vector2> ring, float height, string name)
        {
            if (go == null) return;
            if (go.TryGetComponent(out MeshFilter mf))
            {
                DestroyRuntimeMesh(mf.sharedMesh);
                mf.sharedMesh = BuildPrism(go.transform, Clockwise(ring), height, "PhoneEdit_Building");
            }
            if (go.TryGetComponent(out CampusBuilding cb))
            {
                cb.height = height;
                cb.displayName = name ?? "";
                go.name = string.IsNullOrEmpty(name) ? $"Building {cb.osmId}" : name;
            }
            go.SetActive(true);
        }

        private static Transform ImportedRoot()
        {
            Transform imported = model.Find("Imported");
            if (imported == null) { imported = new GameObject("Imported").transform; imported.SetParent(model, false); }
            return imported;
        }

        private static void CreateBlocked(string name, List<Vector2> ring)
        {
            Transform imported = ImportedRoot();
            if (blockedRoot == null) { blockedRoot = new GameObject("Blocked").transform; blockedRoot.SetParent(imported, false); }
            if (marksRoot == null)
            {
                marksRoot = new GameObject("BlockedMarks").transform;
                marksRoot.SetParent(imported, false);
                NavMeshModifier ignore = marksRoot.gameObject.AddComponent<NavMeshModifier>();
                ignore.ignoreFromBuild = true;
                ignore.applyToChildren = true;
            }
            string label = "Phone blocked area" + (string.IsNullOrEmpty(name) ? "" : $" ({name})");
            GameObject block = NewMeshObject(blockedRoot, label, SiblingRenderer(MapShapeKind.Blocked, false));
            GameObject mark = NewMeshObject(marksRoot, label, SiblingRenderer(MapShapeKind.Blocked, true));
            foreach (GameObject go in new[] { block, mark })
            {
                CampusPathInfo info = go.AddComponent<CampusPathInfo>();
                info.source = CampusPathInfo.PathSource.BlockedArea;
                info.index = -1;
            }
            created.Add(block);
            created.Add(mark);
            SetBlockedShape(block, mark, ring);
        }

        private static void CreateBuilding(string osmId, string name, List<Vector2> ring, float height)
        {
            if (buildingsRoot == null) { buildingsRoot = new GameObject("Buildings").transform; buildingsRoot.SetParent(ImportedRoot(), false); }
            GameObject go = NewMeshObject(buildingsRoot, "Building", SiblingRenderer(MapShapeKind.Building, false));
            CampusBuilding cb = go.AddComponent<CampusBuilding>();
            cb.osmType = "custom";
            cb.osmId = osmId ?? "";
            created.Add(go);
            managed.Add(go);
            SetBuildingShape(go, ring, height, name);
        }

        private static void SetPathShape(GameObject go, bool paved, List<Vector2> pts, float width, float y)
        {
            if (go == null) return;
            if (go.TryGetComponent(out MeshFilter mf))
            {
                DestroyRuntimeMesh(mf.sharedMesh);
                mf.sharedMesh = paved ? BuildFlat(go.transform, Clockwise(pts), y, "PhoneEdit_Paved")
                                      : BuildStrip(go.transform, pts, Mathf.Max(0.5f, width), y);
            }
            go.SetActive(true);
        }

        private static void CreatePath(bool paved, string name, string kind, List<Vector2> pts, float width)
        {
            if (pathsRoot == null) { pathsRoot = new GameObject("Paths").transform; pathsRoot.SetParent(ImportedRoot(), false); }
            string label = (paved ? "Area phone" : $"Path {(string.IsNullOrEmpty(kind) ? "footway" : kind)} phone")
                           + (string.IsNullOrEmpty(name) ? "" : $" ({name})");
            GameObject go = NewMeshObject(pathsRoot, label, SiblingRenderer(paved ? MapShapeKind.Paved : MapShapeKind.Path, false)
                                                             ?? SiblingRenderer(paved ? MapShapeKind.Path : MapShapeKind.Paved, false));
            CampusPathInfo info = go.AddComponent<CampusPathInfo>();
            info.source = paved ? CampusPathInfo.PathSource.ExtraArea : CampusPathInfo.PathSource.ExtraPath;
            info.index = -1;
            created.Add(go);
            managed.Add(go);
            SetPathShape(go, paved, pts, width, PathLift);
        }

        /// <summary>Material and on/off state of an existing block of the same kind (buildings: the occluder on the phone).</summary>
        private static MeshRenderer SiblingRenderer(MapShapeKind kind, bool mark)
        {
            foreach (Baked b in baked)
            {
                if (b.kind != kind) continue;
                GameObject go = mark ? b.mark : b.main;
                if (go != null && go.TryGetComponent(out MeshRenderer r)) return r;
            }
            return null;
        }

        private static GameObject NewMeshObject(Transform parent, string name, MeshRenderer like)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.layer = parent.gameObject.layer;
            go.AddComponent<MeshFilter>();
            MeshRenderer r = go.AddComponent<MeshRenderer>();
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            if (like != null) { r.sharedMaterials = like.sharedMaterials; r.enabled = like.enabled; }
            else r.enabled = false;
            return go;
        }

        // ------------------------------------------------------------------ meshes (same shapes as OsmCampusImporter)

        private static Vector3 ModelToObject(Transform obj, float x, float y, float z)
        {
            return obj.InverseTransformPoint(model.TransformPoint(new Vector3(x, y, z)));
        }

        private static Mesh BuildPrism(Transform obj, List<Vector2> ring, float height, string name)
        {
            var v = new List<Vector3>();
            var t = new List<int>();
            foreach (Vector2 p in ring) v.Add(ModelToObject(obj, p.x, height, p.y));
            t.AddRange(Triangulate(ring));
            for (int i = 0; i < ring.Count; i++)
            {
                Vector2 a = ring[i], b = ring[(i + 1) % ring.Count];
                int s = v.Count;
                v.Add(ModelToObject(obj, a.x, 0f, a.y));
                v.Add(ModelToObject(obj, a.x, height, a.y));
                v.Add(ModelToObject(obj, b.x, height, b.y));
                v.Add(ModelToObject(obj, b.x, 0f, b.y));
                t.Add(s); t.Add(s + 2); t.Add(s + 1);
                t.Add(s); t.Add(s + 3); t.Add(s + 2);
            }
            return MakeMesh(name, v, t);
        }

        private static Mesh BuildFlat(Transform obj, List<Vector2> ring, float y, string name = "PhoneEdit_BlockedMark")
        {
            var v = new List<Vector3>();
            foreach (Vector2 p in ring) v.Add(ModelToObject(obj, p.x, y, p.y));
            return MakeMesh(name, v, Triangulate(ring));
        }

        /// <summary>Walkway strip along a centre line (same as OsmCampusImporter.BuildStrip).</summary>
        private static Mesh BuildStrip(Transform obj, List<Vector2> line, float width, float y)
        {
            float half = width * 0.5f;
            var v = new List<Vector3>();
            var t = new List<int>();
            for (int i = 0; i < line.Count; i++)
            {
                Vector2 dirIn = i > 0 ? (line[i] - line[i - 1]).normalized : Vector2.zero;
                Vector2 dirOut = i < line.Count - 1 ? (line[i + 1] - line[i]).normalized : Vector2.zero;
                Vector2 dir = dirIn + dirOut;
                if (dir.sqrMagnitude < 1e-6f) dir = dirOut.sqrMagnitude > 0 ? dirOut : dirIn;
                dir.Normalize();
                Vector2 left = new Vector2(-dir.y, dir.x);
                Vector2 seg = dirOut.sqrMagnitude > 0 ? dirOut : dirIn;
                float cos = Vector2.Dot(left, new Vector2(-seg.y, seg.x));
                float scale = cos > 0.5f ? 1f / cos : 2f;
                Vector2 l = line[i] + left * half * scale;
                Vector2 r = line[i] - left * half * scale;
                v.Add(ModelToObject(obj, l.x, y, l.y));
                v.Add(ModelToObject(obj, r.x, y, r.y));
                if (i > 0)
                {
                    int L0 = (i - 1) * 2, R0 = L0 + 1, L1 = i * 2, R1 = L1 + 1;
                    t.Add(L0); t.Add(L1); t.Add(R1);
                    t.Add(L0); t.Add(R1); t.Add(R0);
                }
            }
            return MakeMesh("PhoneEdit_Path", v, t);
        }

        private static Mesh MakeMesh(string name, List<Vector3> v, List<int> t)
        {
            var m = new Mesh { name = name };
            m.SetVertices(v);
            m.SetTriangles(t, 0);
            m.RecalculateNormals();
            m.RecalculateBounds();
            return m; // readable (made in code), so the NavMesh rebuild can use it
        }

        // ------------------------------------------------------------------ NavMesh rebuild

        /// <summary>Rebuilds the NavMesh on the phone from the current model (async). A second call while it runs queues one more.</summary>
        public static void Rebuild()
        {
            if (!EnsureCaptured()) return;
            if (IsRebuilding) { rebuildQueued = true; return; }
            EnsureRunner().StartCoroutine(RebuildRoutine());
        }

        private static IEnumerator RebuildRoutine()
        {
            IsRebuilding = true;
            RebuildProgress = 0f;
            float started = Time.realtimeSinceStartup;
            bool ok = false;
            try
            {
                if (surface == null) { LastMessage = "No NavMesh Surface on CampusModel: routes not rebuilt."; yield break; }

                var sources = new List<NavMeshBuildSource>();
                Bounds bounds = CollectSources(sources, out int unreadable);
                if (unreadable > 0)
                {
                    LastMessage = $"{unreadable} model mesh(es) can't be read on this phone, so the routes were not rebuilt " +
                                  "(the APK's routes are still used). Tell Claude.";
                    Debug.LogWarning("[MapEdits] " + LastMessage);
                    yield break;
                }
                if (sources.Count == 0) { LastMessage = "Nothing to build the routes from: routes not rebuilt."; yield break; }

                NavMeshBuildSettings settings = surface.GetBuildSettings();
                // New data at the surface's own frame (sources are in surface space), so the APK's NavMesh stays
                // untouched until the new one is ready and can be put back with Reset.
                var data = new NavMeshData(settings.agentTypeID);
                AsyncOperation op = NavMeshBuilder.UpdateNavMeshDataAsync(data, settings, sources, bounds);
                if (op == null) { LastMessage = "The NavMesh rebuild could not start."; UnityEngine.Object.Destroy(data); yield break; }
                while (!op.isDone)
                {
                    RebuildProgress = op.progress;
                    yield return null;
                }

                NavMeshData previous = surface.navMeshData;
                surface.RemoveData();
                surface.navMeshData = data;
                surface.AddData();

                NavMeshTriangulation tri = NavMesh.CalculateTriangulation();
                if (tri.vertices == null || tri.vertices.Length == 0)
                {
                    surface.RemoveData();
                    surface.navMeshData = previous;
                    surface.AddData();
                    UnityEngine.Object.Destroy(data);
                    LastMessage = "The rebuilt NavMesh was empty, so the previous routes are kept. Tell Claude.";
                    Debug.LogWarning("[MapEdits] " + LastMessage);
                    yield break;
                }
                if (previous != null && previous != bakedData) UnityEngine.Object.Destroy(previous);

                float seconds = Time.realtimeSinceStartup - started;
                LastMessage = $"Routes rebuilt on this phone in {seconds:F1} s ({sources.Count} parts).";
                Debug.Log("[MapEdits] " + LastMessage);
                ok = true;
            }
            finally
            {
                IsRebuilding = false;
                RebuildProgress = 1f;
            }
            OnRebuilt?.Invoke(ok);
            if (rebuildQueued) { rebuildQueued = false; Rebuild(); }
        }

        /// <summary>
        /// Like the NavMesh Surface (Current Object Hierarchy, Render Meshes), but renderers turned off by
        /// CampusModelVisibility on the phone still count, and NavMesh Modifiers (ignore / area) are applied by hand.
        /// Sources and bounds are in the surface's space (position + rotation, no scale).
        /// </summary>
        private static Bounds CollectSources(List<NavMeshBuildSource> sources, out int unreadable)
        {
            unreadable = 0;
            Matrix4x4 worldToSurface = Matrix4x4.TRS(surface.transform.position, surface.transform.rotation, Vector3.one).inverse;
            Bounds result = default;
            bool init = false;
            foreach (MeshFilter mf in surface.GetComponentsInChildren<MeshFilter>(false))
            {
                Mesh mesh = mf.sharedMesh;
                if (mesh == null || mf.GetComponent<MeshRenderer>() == null) continue;
                if ((surface.layerMask & (1 << mf.gameObject.layer)) == 0) continue;
                if (!ResolveArea(mf.transform, out int area)) continue;
                if (!mesh.isReadable) { unreadable++; continue; }
                Matrix4x4 m = worldToSurface * mf.transform.localToWorldMatrix;
                sources.Add(new NavMeshBuildSource
                {
                    shape = NavMeshBuildSourceShape.Mesh,
                    sourceObject = mesh,
                    transform = m,
                    area = area,
                    component = mf,
                });
                Bounds b = TransformBounds(m, mesh.bounds);
                if (init) result.Encapsulate(b); else { result = b; init = true; }
            }
            result.Expand(0.1f);
            return result;
        }

        /// <summary>Nearest NavMesh Modifier on the object or a parent that applies to it. False = left out of the build.</summary>
        private static bool ResolveArea(Transform t, out int area)
        {
            area = surface.defaultArea;
            for (Transform p = t; p != null; p = p.parent)
            {
                NavMeshModifier mod = p.GetComponent<NavMeshModifier>();
                if (mod != null && mod.enabled && mod.AffectsAgentType(surface.agentTypeID) && (p == t || mod.applyToChildren))
                {
                    if (mod.ignoreFromBuild) return false;
                    if (mod.overrideArea) area = mod.area;
                    return true;
                }
                if (p == surface.transform) break;
            }
            return true;
        }

        private static Bounds TransformBounds(Matrix4x4 m, Bounds b)
        {
            Vector3 ax = Abs(m.MultiplyVector(Vector3.right)), ay = Abs(m.MultiplyVector(Vector3.up)), az = Abs(m.MultiplyVector(Vector3.forward));
            return new Bounds(m.MultiplyPoint(b.center), ax * b.size.x + ay * b.size.y + az * b.size.z);
        }

        private static Vector3 Abs(Vector3 v) => new Vector3(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));

        // ------------------------------------------------------------------ polygon helpers

        public static Vector2 Centroid(List<Vector2> pts)
        {
            if (pts == null || pts.Count == 0) return Vector2.zero;
            Vector2 s = Vector2.zero;
            foreach (Vector2 p in pts) s += p;
            return s / pts.Count;
        }

        public static bool SameRing(List<Vector2> a, List<Vector2> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++) if ((a[i] - b[i]).sqrMagnitude > 0.0001f) return false;
            return true;
        }

        public static float SignedArea(List<Vector2> p)
        {
            float a = 0f;
            for (int i = 0; i < p.Count; i++)
            {
                Vector2 u = p[i], v = p[(i + 1) % p.Count];
                a += u.x * v.y - v.x * u.y;
            }
            return a * 0.5f;
        }

        /// <summary>Clockwise seen from above (x = east, y = north), as the importer builds them.</summary>
        public static List<Vector2> Clockwise(List<Vector2> ring)
        {
            var r = new List<Vector2>(ring);
            if (r.Count > 1 && (r[0] - r[r.Count - 1]).sqrMagnitude < 0.0001f) r.RemoveAt(r.Count - 1);
            if (SignedArea(r) > 0f) r.Reverse();
            return r;
        }

        /// <summary>Ear clipping for a clockwise simple polygon; falls back to a fan if it gets stuck (same as the importer).</summary>
        public static List<int> Triangulate(List<Vector2> poly)
        {
            var result = new List<int>();
            var idx = new List<int>();
            for (int i = 0; i < poly.Count; i++) idx.Add(i);
            int guard = poly.Count * poly.Count + 10;
            while (idx.Count > 3 && guard-- > 0)
            {
                bool clipped = false;
                for (int i = 0; i < idx.Count; i++)
                {
                    int ia = idx[(i + idx.Count - 1) % idx.Count], ib = idx[i], ic = idx[(i + 1) % idx.Count];
                    Vector2 a = poly[ia], b = poly[ib], c = poly[ic];
                    if (Cross(a, b, c) >= 0f) continue;
                    bool inside = false;
                    for (int j = 0; j < idx.Count && !inside; j++)
                    {
                        int k = idx[j];
                        if (k == ia || k == ib || k == ic) continue;
                        inside = PointInTriangle(poly[k], a, b, c);
                    }
                    if (inside) continue;
                    result.Add(ia); result.Add(ib); result.Add(ic);
                    idx.RemoveAt(i);
                    clipped = true;
                    break;
                }
                if (!clipped) break;
            }
            if (idx.Count == 3) { result.Add(idx[0]); result.Add(idx[1]); result.Add(idx[2]); }
            else if (idx.Count > 3)
                for (int i = 1; i < idx.Count - 1; i++) { result.Add(idx[0]); result.Add(idx[i]); result.Add(idx[i + 1]); }
            return result;
        }

        private static float Cross(Vector2 a, Vector2 b, Vector2 c) => (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);

        private static bool PointInTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            float d1 = Cross(a, b, p), d2 = Cross(b, c, p), d3 = Cross(c, a, p);
            bool hasNeg = d1 < 0f || d2 < 0f || d3 < 0f;
            bool hasPos = d1 > 0f || d2 > 0f || d3 > 0f;
            return !(hasNeg && hasPos);
        }

        public static bool PointInPolygon(Vector2 p, List<Vector2> poly)
        {
            bool inside = false;
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
            {
                if ((poly[i].y > p.y) != (poly[j].y > p.y)
                    && p.x < (poly[j].x - poly[i].x) * (p.y - poly[i].y) / (poly[j].y - poly[i].y) + poly[i].x)
                    inside = !inside;
            }
            return inside;
        }
    }
}
