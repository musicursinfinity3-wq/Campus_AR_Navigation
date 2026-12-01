using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using CampusNavigation.Admin;
using UnityEditor;
using UnityEngine;

namespace CampusNavigation.EditorTools
{
    /// <summary>
    /// Campus Map Editor > Import Map Edits from Phone: reads map_edits.json saved by Admin > Map Editor on the phone
    /// (copied to the PC with Walk Test Log > Copy logs to Documents) and applies its blocked-area and building
    /// and path changes to the selection data in the Campus Map Editor. Nothing is written until you click Save &amp; Import there.
    /// Blocked areas are found by where their original outline was (not only by number), so it still works if areas
    /// were added or removed in the Editor since the APK was built. Buildings are found by their OSM type and ID.
    /// </summary>
    internal static class PhoneMapEditImporter
    {
        private const float MatchDistance = 1.0f; // m between the phone's original outline centre and the file's
        private const float SameNewDistance = 0.5f;

        /// <summary>Returns true if the data was changed.</summary>
        public static bool Apply(CampusSelection data)
        {
            if (data == null) return false;
            string startDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), LogExporter.ExportFolderName);
            if (!Directory.Exists(startDir)) startDir = "";
            string path = EditorUtility.OpenFilePanel("Map edits from the phone (" + MapEdits.FileName + ")", startDir, "json");
            if (string.IsNullOrEmpty(path)) return false;

            MapEditFile file;
            try { file = JsonUtility.FromJson<MapEditFile>(File.ReadAllText(path)); }
            catch (Exception ex)
            {
                EditorUtility.DisplayDialog("Import Map Edits", "Could not read the file:\n" + ex.Message, "OK");
                return false;
            }
            if (file == null) { EditorUtility.DisplayDialog("Import Map Edits", "The file is empty.", "OK"); return false; }
            file.blockedAreas ??= new List<MapEditArea>();
            file.buildings ??= new List<MapEditBuilding>();
            file.paths ??= new List<MapEditPath>();
            if (file.blockedAreas.Count == 0 && file.buildings.Count == 0 && file.paths.Count == 0)
            {
                EditorUtility.DisplayDialog("Import Map Edits", "The file has no changes.", "OK");
                return false;
            }
            data.blockedAreas ??= new SelectionExtraArea[0];
            data.buildings ??= new SelectionBuilding[0];
            data.paths ??= new SelectionPath[0];
            data.extraPaths ??= new SelectionExtraPath[0];
            data.extraAreas ??= new SelectionExtraArea[0];

            var report = new StringBuilder();
            int skipped = 0;

            // ---- plan: blocked areas
            var reshape = new List<(int target, MapEditArea edit)>();
            var remove = new List<int>();
            var add = new List<MapEditArea>();
            var used = new HashSet<int>();
            foreach (MapEditArea e in file.blockedAreas)
            {
                if (e == null) continue;
                string title = e.index >= 0 ? $"Blocked {e.index + 1}" : "New blocked area";
                if (!string.IsNullOrEmpty(e.name)) title += $" ({e.name})";

                if (e.index < 0)
                {
                    if (e.deleted || e.points == null || e.points.Count < 3) continue;
                    Vector2 c = MapEdits.Centroid(e.points);
                    bool exists = false;
                    foreach (SelectionExtraArea ba in data.blockedAreas)
                        if (ba?.points != null && Vector2.Distance(Centroid(ba.points), c) < SameNewDistance) exists = true;
                    if (exists) { report.AppendLine($"• {title}: already in the map, skipped"); skipped++; continue; }
                    add.Add(e);
                    report.AppendLine($"• {title}: added ({e.points.Count} corners)");
                    continue;
                }

                int target = FindArea(data, e, used);
                if (target < 0)
                {
                    report.AppendLine($"• {title}: its original shape is not in the map any more (already imported, or changed in the Editor), skipped");
                    skipped++;
                    continue;
                }
                used.Add(target);
                if (e.deleted)
                {
                    remove.Add(target);
                    report.AppendLine($"• {title}: deleted" + (target != e.index ? $" (now Blocked {target + 1})" : ""));
                }
                else if (e.points != null && e.points.Count >= 3)
                {
                    reshape.Add((target, e));
                    report.AppendLine($"• {title}: new shape, {e.points.Count} corners" + (target != e.index ? $" (now Blocked {target + 1})" : ""));
                }
            }

            // ---- plan: buildings
            var bChange = new List<(SelectionBuilding target, MapEditBuilding edit)>();
            var bRemove = new List<SelectionBuilding>();
            var bAdd = new List<MapEditBuilding>();
            foreach (MapEditBuilding e in file.buildings)
            {
                if (e == null) continue;
                string title = string.IsNullOrEmpty(e.name) ? (string.IsNullOrEmpty(e.originalName) ? $"Building {e.osmId}" : e.originalName) : e.name;
                if (e.isNew)
                {
                    if (e.deleted || e.points == null || e.points.Count < 3) continue;
                    Vector2 c = MapEdits.Centroid(e.points);
                    bool exists = Array.Exists(data.buildings, b => b?.customOutline != null && b.customOutline.Length >= 3
                                                                   && Vector2.Distance(Centroid(b.customOutline), c) < SameNewDistance);
                    if (exists) { report.AppendLine($"• New building {title}: already in the map, skipped"); skipped++; continue; }
                    bAdd.Add(e);
                    report.AppendLine($"• New building {title}: added ({e.points.Count} corners, {e.height:0.#} m)");
                    continue;
                }
                SelectionBuilding target = Array.Find(data.buildings, b => b != null && (b.osmType ?? "way") == (e.osmType ?? "way") && b.osmId == e.osmId);
                if (target == null)
                {
                    report.AppendLine($"• Building {title}: not in the map any more, skipped");
                    skipped++;
                    continue;
                }
                if (e.deleted)
                {
                    bRemove.Add(target);
                    report.AppendLine($"• Building {title}: deleted");
                    continue;
                }
                var what = new List<string>();
                if (e.points != null && e.points.Count >= 3 && !MapEdits.SameRing(e.points, e.originalPoints ?? new List<Vector2>())) what.Add($"new shape ({e.points.Count} corners)");
                if ((e.name ?? "") != (e.originalName ?? "")) what.Add($"renamed to \"{e.name}\"");
                if (Mathf.Abs(e.height - e.originalHeight) > 0.01f) what.Add($"height {e.height:0.#} m");
                if (what.Count == 0) continue;
                bChange.Add((target, e));
                report.AppendLine($"• Building {title}: {string.Join(", ", what)}");
            }

            // ---- plan: paths. An OpenStreetMap walkway's shape comes from the OSM file, so a new shape hides it and adds
            //      your own walkway (extraPaths) in its place; its width and deletion go on the OSM entry itself.
            var osmHide = new List<SelectionPath>();
            var osmWidth = new List<(SelectionPath target, float width)>();
            var extraReshape = new List<(int target, MapEditPath edit)>();
            var extraRemove = new List<int>();
            var areaReshape = new List<(int target, MapEditPath edit)>();
            var areaRemove = new List<int>();
            var addPaths = new List<MapEditPath>();   // new walkways, and replacements for reshaped OSM walkways
            var addAreas = new List<MapEditPath>();
            var usedExtra = new HashSet<int>();
            var usedArea = new HashSet<int>();
            foreach (MapEditPath e in file.paths)
            {
                if (e == null) continue;
                bool area = e.source == "area";
                string title = e.isNew ? (area ? "New paved area" : "New walkway")
                    : e.source == "osm" ? $"Walkway {e.osmId}" : area ? $"Paved area {e.index + 1}" : $"Walkway extra {e.index + 1}";
                if (!string.IsNullOrEmpty(e.name)) title += $" ({e.name})";
                int min = area ? 3 : 2;

                if (e.isNew)
                {
                    if (e.deleted || e.points == null || e.points.Count < min) continue;
                    Vector2 c = MapEdits.Centroid(e.points);
                    bool exists = area
                        ? Array.Exists(data.extraAreas, x => x?.points != null && Vector2.Distance(Centroid(x.points), c) < SameNewDistance)
                        : Array.Exists(data.extraPaths, x => x?.points != null && Vector2.Distance(LineCentre(x.points), c) < SameNewDistance);
                    if (exists) { report.AppendLine($"• {title}: already in the map, skipped"); skipped++; continue; }
                    (area ? addAreas : addPaths).Add(e);
                    report.AppendLine($"• {title}: added ({e.points.Count} points" + (area ? ")" : $", {e.width:0.#} m wide)"));
                    continue;
                }

                bool shapeChanged = e.points != null && e.points.Count >= min && !MapEdits.SameRing(e.points, e.originalPoints ?? new List<Vector2>());
                bool widthChanged = !area && Mathf.Abs(e.width - e.originalWidth) > 0.01f;

                if (e.source == "osm")
                {
                    SelectionPath target = Array.Find(data.paths, x => x != null && x.osmId == e.osmId && !x.hidden);
                    if (target == null) { report.AppendLine($"• {title}: not in the map any more (or already hidden), skipped"); skipped++; continue; }
                    if (e.deleted) { osmHide.Add(target); report.AppendLine($"• {title}: hidden (deleted on the phone)"); }
                    else if (shapeChanged)
                    {
                        osmHide.Add(target);
                        e.kind = string.IsNullOrEmpty(e.kind) ? target.kind : e.kind;
                        if (string.IsNullOrEmpty(e.name)) e.name = target.name;
                        addPaths.Add(e);
                        report.AppendLine($"• {title}: new shape: OSM walkway hidden, replaced by your own walkway ({e.points.Count} points, {e.width:0.#} m)");
                    }
                    else if (widthChanged) { osmWidth.Add((target, e.width)); report.AppendLine($"• {title}: width {e.width:0.#} m"); }
                    continue;
                }

                int found = area ? FindByCentre(data.extraAreas, e, usedArea, true) : FindExtraPath(data.extraPaths, e, usedExtra);
                if (found < 0)
                {
                    report.AppendLine($"• {title}: its original shape is not in the map any more (already imported, or changed in the Editor), skipped");
                    skipped++;
                    continue;
                }
                (area ? usedArea : usedExtra).Add(found);
                if (e.deleted)
                {
                    (area ? areaRemove : extraRemove).Add(found);
                    report.AppendLine($"• {title}: deleted");
                }
                else if (shapeChanged || widthChanged)
                {
                    (area ? areaReshape : extraReshape).Add((found, e));
                    report.AppendLine($"• {title}: " + (shapeChanged ? $"new shape ({e.points.Count} points)" : "") +
                                      (shapeChanged && widthChanged ? ", " : "") + (widthChanged ? $"width {e.width:0.#} m" : ""));
                }
            }

            int changes = reshape.Count + remove.Count + add.Count + bChange.Count + bRemove.Count + bAdd.Count
                          + osmHide.Count + osmWidth.Count + extraReshape.Count + extraRemove.Count + areaReshape.Count
                          + areaRemove.Count + addAreas.Count + addPaths.FindAll(x => x.isNew).Count;
            if (changes == 0)
            {
                EditorUtility.DisplayDialog("Import Map Edits", "Nothing to apply:\n\n" + report, "OK");
                return false;
            }
            string question = $"Phone edits from {file.time}:\n\n{report}\nApply {changes} change(s)? " +
                              "Then click Save & Import to rebuild the model and the NavMesh.";
            if (!EditorUtility.DisplayDialog("Import Map Edits", question, "Apply", "Cancel")) return false;

            // ---- apply blocked areas: reshape first, then deletes from the highest index, then adds
            foreach (var (target, edit) in reshape) data.blockedAreas[target].points = ToSelection(edit.points);
            remove.Sort();
            var areas = new List<SelectionExtraArea>(data.blockedAreas);
            for (int i = remove.Count - 1; i >= 0; i--) areas.RemoveAt(remove[i]);
            foreach (MapEditArea e in add)
                areas.Add(new SelectionExtraArea { name = string.IsNullOrEmpty(e.name) ? "Phone edit" : e.name, points = ToSelection(e.points) });
            data.blockedAreas = areas.ToArray();

            // ---- apply buildings
            foreach (var (target, e) in bChange)
            {
                if (e.points != null && e.points.Count >= 3 && !MapEdits.SameRing(e.points, e.originalPoints ?? new List<Vector2>()))
                    target.customOutline = ToSelection(e.points);
                if ((e.name ?? "") != (e.originalName ?? "")) target.name = e.name ?? "";
                if (Mathf.Abs(e.height - e.originalHeight) > 0.01f) target.height = e.height;
            }
            var buildings = new List<SelectionBuilding>(data.buildings);
            foreach (SelectionBuilding b in bRemove) buildings.Remove(b);
            foreach (MapEditBuilding e in bAdd)
            {
                buildings.Add(new SelectionBuilding
                {
                    osmType = "custom",
                    osmId = NextCustomBuildingId(buildings),
                    outerWayIds = new string[0],
                    name = e.name ?? "",
                    height = e.height > 0f ? e.height : 0f,
                    customOutline = ToSelection(e.points),
                });
            }
            data.buildings = buildings.ToArray();

            // ---- apply paths
            foreach (SelectionPath p in osmHide) p.hidden = true;
            foreach (var (target, width) in osmWidth) target.width = width;
            foreach (var (target, e) in extraReshape)
            {
                if (e.points != null && e.points.Count >= 2) data.extraPaths[target].points = ToSelection(e.points);
                if (e.width > 0f) data.extraPaths[target].width = e.width;
            }
            foreach (var (target, e) in areaReshape)
                if (e.points != null && e.points.Count >= 3) data.extraAreas[target].points = ToSelection(e.points);
            var extraList = new List<SelectionExtraPath>(data.extraPaths);
            extraRemove.Sort();
            for (int i = extraRemove.Count - 1; i >= 0; i--) extraList.RemoveAt(extraRemove[i]);
            foreach (MapEditPath e in addPaths)
                extraList.Add(new SelectionExtraPath
                {
                    name = e.name ?? "",
                    kind = string.IsNullOrEmpty(e.kind) ? "footway" : e.kind,
                    width = e.width > 0f ? e.width : MapEdits.DefaultPathWidth,
                    points = ToSelection(e.points),
                });
            data.extraPaths = extraList.ToArray();
            var areaList = new List<SelectionExtraArea>(data.extraAreas);
            areaRemove.Sort();
            for (int i = areaRemove.Count - 1; i >= 0; i--) areaList.RemoveAt(areaRemove[i]);
            foreach (MapEditPath e in addAreas)
                areaList.Add(new SelectionExtraArea { name = string.IsNullOrEmpty(e.name) ? "Phone edit" : e.name, points = ToSelection(e.points) });
            data.extraAreas = areaList.ToArray();

            Debug.Log($"[PhoneMapEditImporter] Applied {changes} change(s) from {path} ({skipped} skipped). " +
                      "Click Save & Import in the Campus Map Editor.");
            return true;
        }

        /// <summary>Same numbering as the Campus Map Editor's drawn buildings (custom_1, custom_2, ...).</summary>
        private static string NextCustomBuildingId(List<SelectionBuilding> buildings)
        {
            int max = 0;
            foreach (SelectionBuilding b in buildings)
                if (b?.osmId != null && b.osmId.StartsWith("custom_") && int.TryParse(b.osmId.Substring(7), out int k)) max = Mathf.Max(max, k);
            return "custom_" + (max + 1);
        }

        /// <summary>The traced walkway whose centre line matches the edit's original one: the same number first, else the nearest.</summary>
        private static int FindExtraPath(SelectionExtraPath[] list, MapEditPath e, HashSet<int> used)
        {
            if (e.originalPoints == null || e.originalPoints.Count < 2) return -1;
            Vector2 c = MapEdits.Centroid(e.originalPoints);
            if (e.index >= 0 && e.index < list.Length && !used.Contains(e.index) && Vector2.Distance(LineCentre(list[e.index].points), c) < MatchDistance)
                return e.index;
            int best = -1;
            float bestD = MatchDistance;
            for (int i = 0; i < list.Length; i++)
            {
                if (used.Contains(i)) continue;
                float d = Vector2.Distance(LineCentre(list[i].points), c);
                if (d < bestD) { bestD = d; best = i; }
            }
            return best;
        }

        /// <summary>The paved area whose outline matches the edit's original one: the same number first, else the nearest.</summary>
        private static int FindByCentre(SelectionExtraArea[] list, MapEditPath e, HashSet<int> used, bool closed)
        {
            if (e.originalPoints == null || e.originalPoints.Count < 3) return -1;
            Vector2 c = MapEdits.Centroid(e.originalPoints);
            if (e.index >= 0 && e.index < list.Length && !used.Contains(e.index) && Vector2.Distance(Centroid(list[e.index].points), c) < MatchDistance)
                return e.index;
            int best = -1;
            float bestD = MatchDistance;
            for (int i = 0; i < list.Length; i++)
            {
                if (used.Contains(i)) continue;
                float d = Vector2.Distance(Centroid(list[i].points), c);
                if (d < bestD) { bestD = d; best = i; }
            }
            return best;
        }

        /// <summary>Average of a walkway's points (the phone uses the same, with repeated points already removed).</summary>
        private static Vector2 LineCentre(SelectionPoint[] pts)
        {
            if (pts == null || pts.Length == 0) return new Vector2(float.MaxValue, float.MaxValue);
            Vector2 s = Vector2.zero;
            int n = 0;
            for (int i = 0; i < pts.Length; i++)
            {
                if (i > 0 && Mathf.Abs(pts[i].x - pts[i - 1].x) < 0.01f && Mathf.Abs(pts[i].z - pts[i - 1].z) < 0.01f) continue;
                s += new Vector2(pts[i].x, pts[i].z);
                n++;
            }
            return s / Mathf.Max(1, n);
        }

        /// <summary>The blocked area whose outline matches the edit's original outline: the same number first, else the nearest.</summary>
        private static int FindArea(CampusSelection data, MapEditArea e, HashSet<int> used)
        {
            if (e.originalPoints == null || e.originalPoints.Count < 3) return -1;
            Vector2 c = MapEdits.Centroid(e.originalPoints);
            if (e.index < data.blockedAreas.Length && !used.Contains(e.index)
                && Vector2.Distance(Centroid(data.blockedAreas[e.index].points), c) < MatchDistance) return e.index;
            int best = -1;
            float bestD = MatchDistance;
            for (int i = 0; i < data.blockedAreas.Length; i++)
            {
                if (used.Contains(i)) continue;
                float d = Vector2.Distance(Centroid(data.blockedAreas[i].points), c);
                if (d < bestD) { bestD = d; best = i; }
            }
            return best;
        }

        private static Vector2 Centroid(SelectionPoint[] pts)
        {
            if (pts == null || pts.Length == 0) return new Vector2(float.MaxValue, float.MaxValue);
            // Ignore a repeated closing point so the centre matches the phone's (which has none)
            int n = pts.Length;
            if (n > 1 && Mathf.Abs(pts[0].x - pts[n - 1].x) < 0.01f && Mathf.Abs(pts[0].z - pts[n - 1].z) < 0.01f) n--;
            Vector2 s = Vector2.zero;
            for (int i = 0; i < n; i++) s += new Vector2(pts[i].x, pts[i].z);
            return s / n;
        }

        private static SelectionPoint[] ToSelection(List<Vector2> pts)
        {
            var r = new SelectionPoint[pts.Count];
            for (int i = 0; i < pts.Count; i++) r[i] = new SelectionPoint { x = (float)Math.Round(pts[i].x, 3), z = (float)Math.Round(pts[i].y, 3) };
            return r;
        }
    }
}
