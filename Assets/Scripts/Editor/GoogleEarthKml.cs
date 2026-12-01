using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using CampusNavigation.Data;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace CampusNavigation.EditorTools
{
    /// <summary>
    /// Round trip with Google Earth (Campus Map Editor buttons):
    /// Export: buildings, walkways, paved and blocked areas (from the selection file and the OSM file) and the scene's
    /// entrance and QR sign markers as a KML in real latitude/longitude, using the selection's origin and the same
    /// flat projection the OSM importer uses (so it converts back exactly).
    /// Import: reads a KML edited in Google Earth (or My Maps), matches each shape back by its description (OSM id,
    /// node id) or by name and order, and makes Google Earth's positions the model's: building outlines become
    /// customOutline, changed OSM walkways are hidden and replaced by drawn paths (same width), drawn paths and paved
    /// / blocked areas get the new points, and markers move (height and QR facing kept: a KML point has no facing).
    /// Shows the change list first. After it: Save &amp; Import, Export Markers, save the scene.
    /// </summary>
    public static class GoogleEarthKml
    {
        private const string OsmFile = "Assets/Data/MapSource/BSU_map.osm";
        private const double MetresPerDegreeLat = 110540.0;        // same as OsmCampusImporter
        private const double MetresPerDegreeLonAtEquator = 111320.0;
        private const float SameWithin = 0.05f;                    // metres: smaller differences are "unchanged"

        // ------------------------------------------------------------------ projection

        private struct Projection
        {
            public double lat0, lon0, mLon;
            public Projection(SelectionOrigin o)
            {
                lat0 = o != null ? o.lat : 16.4519961;
                lon0 = o != null ? o.lon : 120.590634;
                mLon = Math.Cos(lat0 * Math.PI / 180.0) * MetresPerDegreeLonAtEquator;
            }
            public Vector2 ToLocal(double lon, double lat) =>
                new Vector2((float)((lon - lon0) * mLon), (float)((lat - lat0) * MetresPerDegreeLat));
            public string ToKml(float x, float z) =>
                string.Format(CultureInfo.InvariantCulture, "{0:F8},{1:F8},0", lon0 + x / mLon, lat0 + z / MetresPerDegreeLat);
        }

        // ------------------------------------------------------------------ OSM (for current building and path shapes)

        private class Osm
        {
            public readonly Dictionary<string, Vector2> nodes = new Dictionary<string, Vector2>();
            public readonly Dictionary<string, List<string>> ways = new Dictionary<string, List<string>>();

            public List<Vector2> Way(string id)
            {
                var pts = new List<Vector2>();
                if (id == null || !ways.TryGetValue(id, out List<string> refs)) return pts;
                foreach (string r in refs) if (nodes.TryGetValue(r, out Vector2 p)) pts.Add(p);
                return pts;
            }
        }

        private static Osm ReadOsm(Projection proj, out string error)
        {
            error = null;
            var osm = new Osm();
            string full = Path.GetFullPath(OsmFile);
            if (!File.Exists(full)) { error = "OSM file not found: " + OsmFile; return null; }
            try
            {
                using (XmlReader r = XmlReader.Create(full))
                {
                    List<string> way = null;
                    while (r.Read())
                    {
                        if (r.NodeType != XmlNodeType.Element) continue;
                        if (r.Name == "node")
                            osm.nodes[r.GetAttribute("id")] = proj.ToLocal(
                                double.Parse(r.GetAttribute("lon"), CultureInfo.InvariantCulture),
                                double.Parse(r.GetAttribute("lat"), CultureInfo.InvariantCulture));
                        else if (r.Name == "way") osm.ways[r.GetAttribute("id")] = way = new List<string>();
                        else if (r.Name == "nd" && way != null) way.Add(r.GetAttribute("ref"));
                        else if (r.Name == "relation") way = null;
                    }
                }
            }
            catch (Exception ex) { error = "Could not read the OSM file: " + ex.Message; return null; }
            return osm;
        }

        // ------------------------------------------------------------------ export

        internal static void Export(CampusSelection data)
        {
            if (data == null) return;
            var proj = new Projection(data.origin);
            Osm osm = ReadOsm(proj, out string error);
            if (osm == null) { EditorUtility.DisplayDialog("Export to Google Earth", error, "OK"); return; }
            string path = EditorUtility.SaveFilePanel("Export to Google Earth (KML)",
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "BSU Campus AR model", "kml");
            if (string.IsNullOrEmpty(path)) return;

            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<kml xmlns=\"http://www.opengis.net/kml/2.2\"><Document>")
              .Append("<name>BSU Campus AR model</name>")
              .Append($"<description>Campus model from the Unity project (origin {proj.lat0.ToString(CultureInfo.InvariantCulture)}, {proj.lon0.ToString(CultureInfo.InvariantCulture)}). Keep each shape's name and description: they match it back on import.</description>")
              .Append(Styles);

            sb.Append("<Folder><name>Buildings</name>");
            foreach (SelectionBuilding b in data.buildings)
            {
                if (b == null) continue;
                string name = string.IsNullOrEmpty(b.name) ? $"Building {b.osmId}" : b.name;
                if (b.customOutline != null && b.customOutline.Length >= 3)
                    Polygon(sb, proj, name, "Edited outline (Campus Map Editor)", "bldg", Points(b.customOutline));
                else
                    foreach (string w in (b.outerWayIds != null && b.outerWayIds.Length > 0) ? b.outerWayIds : new[] { b.osmId })
                    {
                        List<Vector2> ring = osm.Way(w);
                        if (ring.Count >= 3) Polygon(sb, proj, name, $"OSM {b.osmType} {b.osmId}", "bldg", ring);
                    }
            }
            sb.Append("</Folder><Folder><name>Walkways and paved areas</name>");
            foreach (SelectionPath p in data.paths)
            {
                if (p == null || p.hidden) continue;
                List<Vector2> line = osm.Way(p.osmId);
                if (line.Count >= 2)
                    Line(sb, proj, string.IsNullOrEmpty(p.name) ? $"{p.kind} {p.osmId}" : p.name,
                        $"OSM path {p.osmId}, width {F(p.width)} m", "path", line);
            }
            foreach (SelectionExtraPath p in data.extraPaths)
                if (p?.points != null && p.points.Length >= 2)
                    Line(sb, proj, string.IsNullOrEmpty(p.name) ? "Extra path" : p.name, $"width {F(p.width)} m (drawn)", "path", Points(p.points));
            foreach (SelectionExtraArea a in data.extraAreas)
                if (a?.points != null && a.points.Length >= 3)
                    Polygon(sb, proj, string.IsNullOrEmpty(a.name) ? "Paved area" : a.name, "Paved area", "paved", Points(a.points));
            sb.Append("</Folder><Folder><name>Blocked areas</name>");
            foreach (SelectionExtraArea a in data.blockedAreas)
                if (a?.points != null && a.points.Length >= 3)
                    Polygon(sb, proj, string.IsNullOrEmpty(a.name) ? "blocked area" : a.name, "Blocked area", "blocked", Points(a.points));
            sb.Append("</Folder><Folder><name>QR signs and entrances</name>");
            Transform root = MapRootTransform();
            foreach (CampusModelMarker m in SceneMarkers())
            {
                Vector3 p = root != null ? root.InverseTransformPoint(m.transform.position) : m.transform.position;
                bool sign = m.kind == CampusModelMarker.MarkerKind.QRSign;
                string label = string.IsNullOrEmpty(m.label) ? m.gameObject.name : m.label;
                sb.Append("<Placemark><name>").Append(Esc(label)).Append("</name><description>")
                  .Append(Esc($"{m.nodeId} ({(sign ? "QR sign" : "destination")})")).Append("</description><styleUrl>#")
                  .Append(sign ? "sign" : "dest").Append("</styleUrl><Point><coordinates>").Append(proj.ToKml(p.x, p.z))
                  .Append("</coordinates></Point></Placemark>");
            }
            sb.Append("</Folder></Document></kml>");
            try { File.WriteAllText(path, sb.ToString()); }
            catch (Exception ex) { EditorUtility.DisplayDialog("Export to Google Earth", "Could not save: " + ex.Message, "OK"); return; }
            EditorUtility.DisplayDialog("Export to Google Earth", "Saved:\n" + path +
                "\n\nOpen it in Google Earth (Projects > Import KML file), edit, then export it as KML and use Import from Google Earth.", "OK");
        }

        private const string Styles =
            "<Style id=\"bldg\"><LineStyle><color>ff0080ff</color><width>2</width></LineStyle><PolyStyle><color>660080ff</color></PolyStyle></Style>" +
            "<Style id=\"path\"><LineStyle><color>ff00ff40</color><width>3</width></LineStyle></Style>" +
            "<Style id=\"paved\"><LineStyle><color>ff00ff40</color><width>1</width></LineStyle><PolyStyle><color>5500ff40</color></PolyStyle></Style>" +
            "<Style id=\"blocked\"><LineStyle><color>ffff00ff</color><width>2</width></LineStyle><PolyStyle><color>55ff00ff</color></PolyStyle></Style>" +
            "<Style id=\"sign\"><IconStyle><Icon><href>http://maps.google.com/mapfiles/kml/paddle/blu-circle.png</href></Icon></IconStyle></Style>" +
            "<Style id=\"dest\"><IconStyle><Icon><href>http://maps.google.com/mapfiles/kml/paddle/grn-circle.png</href></Icon></IconStyle></Style>";

        private static void Polygon(StringBuilder sb, Projection proj, string name, string desc, string style, List<Vector2> ring)
        {
            sb.Append("<Placemark><name>").Append(Esc(name)).Append("</name><description>").Append(Esc(desc))
              .Append("</description><styleUrl>#").Append(style).Append("</styleUrl><Polygon><outerBoundaryIs><LinearRing><coordinates>");
            foreach (Vector2 p in ring) sb.Append(proj.ToKml(p.x, p.y)).Append(' ');
            sb.Append(proj.ToKml(ring[0].x, ring[0].y)).Append("</coordinates></LinearRing></outerBoundaryIs></Polygon></Placemark>");
        }

        private static void Line(StringBuilder sb, Projection proj, string name, string desc, string style, List<Vector2> line)
        {
            sb.Append("<Placemark><name>").Append(Esc(name)).Append("</name><description>").Append(Esc(desc))
              .Append("</description><styleUrl>#").Append(style).Append("</styleUrl><LineString><coordinates>");
            foreach (Vector2 p in line) sb.Append(proj.ToKml(p.x, p.y)).Append(' ');
            sb.Append("</coordinates></LineString></Placemark>");
        }

        // ------------------------------------------------------------------ import

        private class Placemark
        {
            public string name = "", desc = "", kind = ""; // kind: poly, line, point
            public List<Vector2> pts = new List<Vector2>();
            public bool used;
        }

        private class Change
        {
            public string what;          // shown in the list
            public Action apply;
        }

        internal static bool Import(CampusSelection data)
        {
            if (data == null) return false;
            string path = EditorUtility.OpenFilePanel("Import from Google Earth (KML)",
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "kml");
            if (string.IsNullOrEmpty(path)) return false;

            var proj = new Projection(data.origin);
            List<Placemark> marks = ReadKml(path, proj, out string error);
            if (marks == null) { EditorUtility.DisplayDialog("Import from Google Earth", error, "OK"); return false; }
            Osm osm = ReadOsm(proj, out error);
            if (osm == null) { EditorUtility.DisplayDialog("Import from Google Earth", error, "OK"); return false; }

            var changes = new List<Change>();
            var notes = new List<string>();
            var newExtraPaths = new List<SelectionExtraPath>();

            // Buildings: by OSM id in the description, or by name (edited outlines)
            var waySeen = new Dictionary<string, int>();
            foreach (SelectionBuilding b in data.buildings)
            {
                if (b == null) continue;
                string name = string.IsNullOrEmpty(b.name) ? $"Building {b.osmId}" : b.name;
                bool custom = b.customOutline != null && b.customOutline.Length >= 3;
                string[] wayIds = (b.outerWayIds != null && b.outerWayIds.Length > 0) ? b.outerWayIds : new[] { b.osmId };
                Placemark pm = custom
                    ? Take(marks, "poly", m => m.desc.StartsWith("Edited outline", StringComparison.Ordinal) && m.name == name)
                    : Take(marks, "poly", m => Regex.IsMatch(m.desc, $@"^OSM \w+ {Regex.Escape(b.osmId ?? "")}$"));
                if (pm == null) { notes.Add($"Building not in the file (kept): {name}"); continue; }
                if (!custom && wayIds.Length > 1)
                {
                    // Several outer rings: one customOutline can't hold them; take the rest and keep OSM
                    for (int i = 1; i < wayIds.Length; i++) Take(marks, "poly", m => Regex.IsMatch(m.desc, $@"^OSM \w+ {Regex.Escape(b.osmId ?? "")}$"));
                    notes.Add($"Building with several parts kept as it is: {name}");
                    continue;
                }
                List<Vector2> current = custom ? Points(b.customOutline) : osm.Way(wayIds[0]);
                List<Vector2> ring = Ring(pm.pts);
                if (ring.Count < 3 || SameShape(current, ring, true)) continue;
                SelectionBuilding target = b;
                changes.Add(new Change
                {
                    what = $"Building: {name} (moved/reshaped up to {F(MaxMove(current, ring, true))} m)",
                    apply = () => target.customOutline = ToPoints(ring),
                });
            }

            // OSM walkways: by id in the description ("OSM path 123, width 2 m") or by name and order
            foreach (SelectionPath p in data.paths)
            {
                if (p == null || p.hidden) continue;
                string name = string.IsNullOrEmpty(p.name) ? $"{p.kind} {p.osmId}" : p.name;
                Placemark pm = Take(marks, "line", m => m.desc.StartsWith($"OSM path {p.osmId},", StringComparison.Ordinal))
                               ?? Take(marks, "line", m => m.name == name && m.desc.StartsWith("width", StringComparison.Ordinal) && !m.desc.Contains("(drawn)"));
                if (pm == null) { notes.Add($"Walkway not in the file (kept): {name}"); continue; }
                List<Vector2> current = osm.Way(p.osmId);
                if (pm.pts.Count < 2 || SameShape(current, pm.pts, false)) continue;
                SelectionPath target = p;
                List<Vector2> line = pm.pts;
                changes.Add(new Change
                {
                    what = $"Walkway: {name} (up to {F(MaxMove(current, line, false))} m; OSM line hidden, drawn copy added)",
                    apply = () =>
                    {
                        target.hidden = true;
                        newExtraPaths.Add(new SelectionExtraPath { name = name, kind = target.kind, width = target.width, points = ToPoints(line) });
                    },
                });
            }

            // Drawn walkways, paved areas, blocked areas: by name and order
            foreach (SelectionExtraPath p in data.extraPaths)
            {
                if (p?.points == null) continue;
                string name = string.IsNullOrEmpty(p.name) ? "Extra path" : p.name;
                Placemark pm = Take(marks, "line", m => m.name == name);
                if (pm == null) { notes.Add($"Drawn walkway not in the file (kept): {name}"); continue; }
                List<Vector2> current = Points(p.points);
                if (pm.pts.Count < 2 || SameShape(current, pm.pts, false)) continue;
                SelectionExtraPath target = p;
                List<Vector2> line = pm.pts;
                changes.Add(new Change { what = $"Drawn walkway: {name} (up to {F(MaxMove(current, line, false))} m)", apply = () => target.points = ToPoints(line) });
            }
            AreaChanges(data.extraAreas, "Paved area", marks, changes, notes, a => string.IsNullOrEmpty(a.name) ? "Paved area" : a.name);
            AreaChanges(data.blockedAreas, "Blocked area", marks, changes, notes, a => string.IsNullOrEmpty(a.name) ? "blocked area" : a.name);

            // Markers: by node id in the description, or by label
            Transform root = MapRootTransform();
            var movedMarkers = new List<(CampusModelMarker marker, Vector3 local)>();
            foreach (CampusModelMarker m in SceneMarkers())
            {
                string label = string.IsNullOrEmpty(m.label) ? m.gameObject.name : m.label;
                Placemark pm = (!string.IsNullOrEmpty(m.nodeId) ? Take(marks, "point", x => x.desc.StartsWith(m.nodeId + " ", StringComparison.Ordinal)) : null)
                               ?? Take(marks, "point", x => x.name == label);
                if (pm == null || pm.pts.Count == 0) { notes.Add($"Marker not in the file (kept): {label}"); continue; }
                Vector3 local = root != null ? root.InverseTransformPoint(m.transform.position) : m.transform.position;
                Vector2 now = new Vector2(local.x, local.z), to = pm.pts[0];
                float d = Vector2.Distance(now, to);
                if (d < SameWithin) continue;
                CampusModelMarker target = m;
                Vector3 newLocal = new Vector3(to.x, local.y, to.y);
                bool sign = m.kind == CampusModelMarker.MarkerKind.QRSign;
                changes.Add(new Change
                {
                    what = $"{(sign ? "QR sign" : "Entrance")}: {label} ({F(d)} m)",
                    apply = () => movedMarkers.Add((target, newLocal)),
                });
            }

            foreach (Placemark pm in marks)
                if (!pm.used) notes.Add($"Not matched, skipped: {pm.name} ({pm.kind})");

            if (changes.Count == 0)
            {
                EditorUtility.DisplayDialog("Import from Google Earth", "No changes: everything already matches the file." +
                    (notes.Count > 0 ? "\n\n" + string.Join("\n", notes) : ""), "OK");
                return false;
            }

            var list = new StringBuilder();
            foreach (Change c in changes) list.AppendLine(c.what);
            if (notes.Count > 0) list.AppendLine().AppendLine("Notes:").AppendLine(string.Join("\n", notes));
            Debug.Log($"[GoogleEarthKml] Import plan from {path}:\n{list}");
            string shown = list.Length > 2500 ? list.ToString(0, 2500) + "\n… (full list in the Console)" : list.ToString();
            if (!EditorUtility.DisplayDialog("Import from Google Earth",
                    $"{changes.Count} change(s) from {Path.GetFileName(path)}:\n\n{shown}\nThe selection file is backed up to MapBackups/ when you Save & Import.",
                    "Apply", "Cancel"))
                return false;

            foreach (Change c in changes) c.apply();
            if (newExtraPaths.Count > 0)
            {
                var all = new List<SelectionExtraPath>(data.extraPaths);
                all.AddRange(newExtraPaths);
                data.extraPaths = all.ToArray();
            }
            if (movedMarkers.Count > 0)
            {
                Undo.SetCurrentGroupName("Import markers from Google Earth");
                foreach ((CampusModelMarker marker, Vector3 local) in movedMarkers)
                {
                    Undo.RecordObject(marker.transform, "Move marker");
                    marker.transform.position = root != null ? root.TransformPoint(local) : local;
                }
                EditorSceneManager.MarkSceneDirty(movedMarkers[0].marker.gameObject.scene);
            }
            string next = "Applied. Next: Save & Import (model)" + (movedMarkers.Count > 0 ? ", Export Markers, save the scene" : "") +
                          ", then rebuild the APK. Check moved QR signs on site (X-ray).";
            Debug.Log("[GoogleEarthKml] " + next);
            EditorUtility.DisplayDialog("Import from Google Earth", next, "OK");
            return true;
        }

        private static void AreaChanges(SelectionExtraArea[] areas, string kindName, List<Placemark> marks, List<Change> changes,
            List<string> notes, Func<SelectionExtraArea, string> nameOf)
        {
            if (areas == null) return;
            foreach (SelectionExtraArea a in areas)
            {
                if (a?.points == null) continue;
                string name = nameOf(a);
                Placemark pm = Take(marks, "poly", m => m.name == name && (m.desc == "" || m.desc == kindName));
                if (pm == null) { notes.Add($"{kindName} not in the file (kept): {name}"); continue; }
                List<Vector2> current = Points(a.points), ring = Ring(pm.pts);
                if (ring.Count < 3 || SameShape(current, ring, true)) continue;
                SelectionExtraArea target = a;
                changes.Add(new Change
                {
                    what = $"{kindName}: {name} (up to {F(MaxMove(current, ring, true))} m, area {F(Area(current))} -> {F(Area(ring))} m²)",
                    apply = () => target.points = ToPoints(ring),
                });
            }
        }

        private static Placemark Take(List<Placemark> marks, string kind, Func<Placemark, bool> match)
        {
            foreach (Placemark m in marks)
                if (!m.used && m.kind == kind && match(m)) { m.used = true; return m; }
            return null;
        }

        private static List<Placemark> ReadKml(string path, Projection proj, out string error)
        {
            error = null;
            var list = new List<Placemark>();
            try
            {
                var doc = new XmlDocument();
                doc.Load(path);
                var ns = new XmlNamespaceManager(doc.NameTable);
                ns.AddNamespace("k", "http://www.opengis.net/kml/2.2");
                XmlNodeList placemarks = doc.SelectNodes("//k:Placemark", ns);
                if (placemarks == null || placemarks.Count == 0) { error = "No shapes found in the file (is it a KML?)."; return null; }
                foreach (XmlNode node in placemarks)
                {
                    var pm = new Placemark
                    {
                        name = node.SelectSingleNode("k:name", ns)?.InnerText.Trim() ?? "",
                        desc = PlainText(node.SelectSingleNode("k:description", ns)?.InnerText ?? ""),
                    };
                    XmlNode coords;
                    if ((coords = node.SelectSingleNode(".//k:Polygon/k:outerBoundaryIs/k:LinearRing/k:coordinates", ns)) != null) pm.kind = "poly";
                    else if ((coords = node.SelectSingleNode(".//k:LineString/k:coordinates", ns)) != null) pm.kind = "line";
                    else if ((coords = node.SelectSingleNode(".//k:Point/k:coordinates", ns)) != null) pm.kind = "point";
                    else continue;
                    foreach (string t in coords.InnerText.Split((char[])null, StringSplitOptions.RemoveEmptyEntries))
                    {
                        string[] c = t.Split(',');
                        if (c.Length < 2) continue;
                        pm.pts.Add(proj.ToLocal(double.Parse(c[0], CultureInfo.InvariantCulture), double.Parse(c[1], CultureInfo.InvariantCulture)));
                    }
                    if (pm.pts.Count > 0) list.Add(pm);
                }
            }
            catch (Exception ex) { error = "Could not read the KML: " + ex.Message; return null; }
            return list;
        }

        /// <summary>Description as plain text (Google Earth may wrap it in HTML).</summary>
        private static string PlainText(string s)
        {
            s = Regex.Replace(s, "<br\\s*/?>", " ", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, "<[^>]+>", "");
            s = System.Net.WebUtility.HtmlDecode(s);
            return Regex.Replace(s, "\\s+", " ").Trim();
        }

        // ------------------------------------------------------------------ geometry helpers

        private static List<Vector2> Ring(List<Vector2> pts)
        {
            var ring = new List<Vector2>(pts);
            if (ring.Count > 1 && (ring[0] - ring[ring.Count - 1]).sqrMagnitude < 1e-4f) ring.RemoveAt(ring.Count - 1);
            return ring;
        }

        /// <summary>Same outline (any starting corner or direction): every corner of each lies on the other.</summary>
        private static bool SameShape(List<Vector2> a, List<Vector2> b, bool closed) =>
            a.Count > 0 && MaxMove(a, b, closed) < SameWithin;

        /// <summary>Farthest any corner of one shape is from the other shape's outline (both ways), metres.</summary>
        private static float MaxMove(List<Vector2> a, List<Vector2> b, bool closed)
        {
            if (a.Count == 0 || b.Count == 0) return float.MaxValue;
            float d = 0f;
            foreach (Vector2 p in a) d = Mathf.Max(d, DistanceToOutline(p, b, closed));
            foreach (Vector2 p in b) d = Mathf.Max(d, DistanceToOutline(p, a, closed));
            return d;
        }

        private static float DistanceToOutline(Vector2 p, List<Vector2> pts, bool closed)
        {
            if (pts.Count == 1) return Vector2.Distance(p, pts[0]);
            float best = float.MaxValue;
            int n = closed ? pts.Count : pts.Count - 1;
            for (int i = 0; i < n; i++)
            {
                Vector2 a = pts[i], b = pts[(i + 1) % pts.Count], ab = b - a;
                float t = ab.sqrMagnitude > 1e-8f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude) : 0f;
                best = Mathf.Min(best, Vector2.Distance(p, a + ab * t));
            }
            return best;
        }

        private static float Area(List<Vector2> r)
        {
            float s = 0f;
            for (int i = 0; i < r.Count; i++) { Vector2 a = r[i], b = r[(i + 1) % r.Count]; s += a.x * b.y - b.x * a.y; }
            return Mathf.Abs(s) * 0.5f;
        }

        private static List<Vector2> Points(SelectionPoint[] pts)
        {
            var list = new List<Vector2>();
            if (pts != null) foreach (SelectionPoint p in pts) if (p != null) list.Add(new Vector2(p.x, p.z));
            return list;
        }

        private static SelectionPoint[] ToPoints(List<Vector2> pts)
        {
            var arr = new SelectionPoint[pts.Count];
            for (int i = 0; i < pts.Count; i++) arr[i] = new SelectionPoint { x = (float)Math.Round(pts[i].x, 3), z = (float)Math.Round(pts[i].y, 3) };
            return arr;
        }

        private static Transform MapRootTransform()
        {
            GameObject go = GameObject.Find("MapRoot");
            return go != null ? go.transform : null;
        }

        private static List<CampusModelMarker> SceneMarkers()
        {
            var list = new List<CampusModelMarker>(UnityEngine.Object.FindObjectsByType<CampusModelMarker>(FindObjectsInactive.Include, FindObjectsSortMode.None));
            list.Sort((a, b) => string.CompareOrdinal(a.nodeId ?? a.name, b.nodeId ?? b.name));
            return list;
        }

        private static string F(float v) => v.ToString("0.#", CultureInfo.InvariantCulture);

        private static string Esc(string s) => System.Security.SecurityElement.Escape(s ?? "");
    }
}
