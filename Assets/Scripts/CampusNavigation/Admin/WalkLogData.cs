using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace CampusNavigation.Admin
{
    /// <summary>
    /// One walk log (walktests/walk_*.csv from Admin > Walk Log) read back for the Map Editor's "Walks" view:
    /// where the phone was on the map while walking (only after a QR scan; before that the position means
    /// nothing), split into pieces at each new scan or tracking reset so jumps aren't drawn as a path, with how far
    /// it was from the arrow route at each point, and the events (scans, start, arrival, tapped arrival, resets).
    /// Positions are CampusModel-local 2D, like the Map Editor's shapes.
    /// </summary>
    public class WalkLogData
    {
        public struct Sample
        {
            public Vector2 pos;
            public float offRoute; // metres from the arrow route; NaN when not navigating
        }

        public enum EventKind { Scan, Start, Arrived, ArrivedTapped, Reset, Other }

        public struct WalkEvent
        {
            public Vector2 pos;
            public EventKind kind;
            public string text;
            public string clock;
        }

        public string FilePath;
        public string Title;          // "30 Nov 14:05 · CTE · Arrived"
        public string Destination = "";
        public string Result = "";
        public float WalkedMetres;
        public readonly List<List<Sample>> Pieces = new List<List<Sample>>();
        public readonly List<WalkEvent> Events = new List<WalkEvent>();

        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>The walk logs on this phone, newest first.</summary>
        public static List<string> PhoneLogs()
        {
            var list = new List<string>();
            string dir = Path.Combine(Application.persistentDataPath, "walktests");
            if (!Directory.Exists(dir)) return list;
            foreach (string f in Directory.GetFiles(dir, "walk_*.csv")) list.Add(f);
            list.Sort((a, b) => string.CompareOrdinal(Path.GetFileName(b), Path.GetFileName(a)));
            return list;
        }

        /// <summary>Reads a walk log. Null (with a reason) if it isn't one or has no positions after a scan.</summary>
        public static WalkLogData Load(string path, out string error)
        {
            error = null;
            string[] lines;
            try { lines = File.ReadAllLines(path); }
            catch (Exception ex) { error = "Could not read the file: " + ex.Message; return null; }
            if (lines.Length < 2 || !lines[0].StartsWith("time_s,clock,row,note,x,z", StringComparison.Ordinal))
            {
                error = "That isn't a walk log (made with Admin > Walk Log).";
                return null;
            }
            string[] head = SplitCsv(lines[0]);
            int iClock = Array.IndexOf(head, "clock"), iRow = Array.IndexOf(head, "row"), iNote = Array.IndexOf(head, "note"),
                iX = Array.IndexOf(head, "x"), iZ = Array.IndexOf(head, "z"), iRel = Array.IndexOf(head, "relocalized"),
                iAligned = Array.IndexOf(head, "aligned_with"), iDest = Array.IndexOf(head, "destination"),
                iOff = Array.IndexOf(head, "off_route_m");

            var walk = new WalkLogData { FilePath = path };
            List<Sample> piece = null;
            string lastAligned = null;
            Vector2? last = null;
            for (int li = 1; li < lines.Length; li++)
            {
                string[] c = SplitCsv(lines[li]);
                if (c.Length <= Math.Max(iZ, iRel)) continue;
                string row = Get(c, iRow), note = Get(c, iNote);
                bool aligned = Get(c, iRel) == "1";
                string alignedWith = Get(c, iAligned);
                bool hasPos = TryF(Get(c, iX), out float x) & TryF(Get(c, iZ), out float z);
                Vector2 pos = hasPos ? MapEdits.RootToModel2D(new Vector3(x, 0f, z)) : Vector2.zero;
                string dest = Get(c, iDest);
                if (!string.IsNullOrEmpty(dest)) walk.Destination = dest;

                if (row == "EVENT" && !string.IsNullOrEmpty(note))
                {
                    EventKind kind = Kind(note);
                    if (kind == EventKind.Arrived || kind == EventKind.ArrivedTapped
                        || note.StartsWith("Navigation failed", StringComparison.Ordinal))
                        walk.Result = note;
                    if (note.StartsWith("Navigation started to ", StringComparison.Ordinal))
                        walk.Destination = note.Substring("Navigation started to ".Length);
                    if (kind != EventKind.Other && aligned && hasPos)
                        walk.Events.Add(new WalkEvent { pos = pos, kind = kind, text = note, clock = Get(c, iClock) });
                    if (kind == EventKind.Reset || kind == EventKind.Scan) { piece = null; last = null; } // new alignment: break the line
                }

                if (row != "SAMPLE" || !aligned || !hasPos) { if (!aligned) { piece = null; last = null; } continue; }
                if (alignedWith != lastAligned) { piece = null; last = null; lastAligned = alignedWith; }
                if (last.HasValue && Vector2.Distance(last.Value, pos) > 15f) piece = null; // a jump, not a step
                if (piece == null) { piece = new List<Sample>(); walk.Pieces.Add(piece); }
                if (last.HasValue && piece.Count > 0) walk.WalkedMetres += Vector2.Distance(last.Value, pos);
                piece.Add(new Sample { pos = pos, offRoute = TryF(Get(c, iOff), out float off) ? off : float.NaN });
                last = pos;
            }
            walk.Pieces.RemoveAll(p => p.Count < 2);
            if (walk.Pieces.Count == 0 && walk.Events.Count == 0)
            {
                error = "No positions after a QR scan in that log.";
                return null;
            }

            string when = Path.GetFileNameWithoutExtension(path);
            if (DateTime.TryParseExact(when.Replace("walk_", ""), "yyyyMMdd_HHmmss", Inv, DateTimeStyles.None, out DateTime t))
                when = t.ToString("d MMM HH:mm", Inv);
            walk.Title = when + (walk.Destination.Length > 0 ? " · " + walk.Destination : "")
                         + (walk.Result.Length > 0 ? " · " + walk.Result : "") + $" · {walk.WalkedMetres:0} m";
            return walk;
        }

        private static EventKind Kind(string note)
        {
            if (note.StartsWith("Map aligned with", StringComparison.Ordinal)) return EventKind.Scan;
            if (note.StartsWith("Navigation started", StringComparison.Ordinal)) return EventKind.Start;
            if (note.StartsWith("Arrived (tapped", StringComparison.Ordinal)) return EventKind.ArrivedTapped;
            if (note.StartsWith("Arrived", StringComparison.Ordinal)) return EventKind.Arrived;
            if (note.StartsWith("AR tracking reset", StringComparison.Ordinal)) return EventKind.Reset;
            return EventKind.Other;
        }

        private static string Get(string[] c, int i) => i >= 0 && i < c.Length ? c[i] : "";

        private static bool TryF(string s, out float v) =>
            float.TryParse(s, NumberStyles.Float, Inv, out v) && !float.IsNaN(v);

        /// <summary>One CSV line (fields may be in quotes with "" for a quote).</summary>
        private static string[] SplitCsv(string line)
        {
            var fields = new List<string>();
            var cur = new System.Text.StringBuilder();
            bool quoted = false;
            for (int i = 0; i < line.Length; i++)
            {
                char ch = line[i];
                if (quoted)
                {
                    if (ch == '"' && i + 1 < line.Length && line[i + 1] == '"') { cur.Append('"'); i++; }
                    else if (ch == '"') quoted = false;
                    else cur.Append(ch);
                }
                else if (ch == '"') quoted = true;
                else if (ch == ',') { fields.Add(cur.ToString()); cur.Clear(); }
                else cur.Append(ch);
            }
            fields.Add(cur.ToString());
            return fields.ToArray();
        }
    }
}
