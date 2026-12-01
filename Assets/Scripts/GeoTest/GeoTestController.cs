using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using CampusNavigation.Data;
using NianticSpatial.NSDK.AR.VPS2;
using NianticSpatial.NSDK.AR.XRSubsystems;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.Networking;
#if UNITY_ANDROID
using UnityEngine.Android;
#endif

namespace CampusNavigation.GeoTest
{
    /// <summary>
    /// Field test for NSDK 4.x VPS2 geopositioning (no QR, no scanned site).
    /// Shows the phone's geolocation, places a pole at every entrance and sign in campus_map.json
    /// using its latitude/longitude, and logs a CSV so drift and settling time can be compared
    /// with universal (camera/cloud) localization on and off.
    /// Self-contained: uses OnGUI, so the scene needs no Canvas.
    /// </summary>
    public class GeoTestController : MonoBehaviour
    {
        [Header("References")]
        [Tooltip("The ARVps2Manager on the XR Origin.")]
        [SerializeField] private ARVps2Manager vps2;

        [Header("Markers")]
        [Tooltip("Only markers within this distance (m) of the phone are shown.")]
        [SerializeField] private float showWithinMeters = 150f;
        [Tooltip("How often (s) marker poses are recomputed from the latest VPS2 estimate.")]
        [SerializeField] private float replaceIntervalSeconds = 1f;
        [Tooltip("Pole bottom, in metres below the phone (roughly ground level when the phone is at chest height).")]
        [SerializeField] private float poleBottomBelowPhone = 1.4f;
        [SerializeField] private float poleHeight = 4f;

        [Header("Logging")]
        [SerializeField] private float logIntervalSeconds = 1f;

        private XROrigin origin;
        private readonly List<CampusNode> nodes = new List<CampusNode>();
        private readonly Dictionary<string, GameObject> poles = new Dictionary<string, GameObject>();
        private readonly List<Transform> labels = new List<Transform>();
        private Font labelFont;

        private XRVps2Geolocation geo;
        private bool geoOk;
        private float startTime;
        private float firstCoarseAt = -1f, firstUnder5At = -1f, firstUnder3At = -1f;
        private float nextReplace, nextLog;
        private string mapStatus = "Loading map...";
        private string logPath;
        private StreamWriter log;
        private string lastNote = "";
        private GUIStyle label, button;

        private void Start()
        {
            startTime = Time.time;
            origin = FindFirstObjectByType<XROrigin>();
            if (vps2 == null) vps2 = FindFirstObjectByType<ARVps2Manager>();

            labelFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

#if UNITY_ANDROID
            if (!Permission.HasUserAuthorizedPermission(Permission.FineLocation))
                Permission.RequestUserPermission(Permission.FineLocation);
#endif
            // NSDK reads GPS/compass itself ("Sensors" data source); starting Unity's services too is harmless
            // and makes sure location is running.
            Input.location.Start(1f, 0.5f);
            Input.compass.enabled = true;

            OpenLog();
            StartCoroutine(LoadMap());
        }

        private IEnumerator LoadMap()
        {
            string path = Path.Combine(Application.streamingAssetsPath, "campus_map.json");
            string json = null;
            if (path.Contains("://"))
            {
                using (var req = UnityWebRequest.Get(path))
                {
                    yield return req.SendWebRequest();
                    if (req.result == UnityWebRequest.Result.Success) json = req.downloadHandler.text;
                    else mapStatus = "Map load failed: " + req.error;
                }
            }
            else if (File.Exists(path)) json = File.ReadAllText(path);
            else mapStatus = "campus_map.json not found";

            if (string.IsNullOrEmpty(json)) yield break;
            var map = JsonUtility.FromJson<CampusMapData>(json);
            if (map?.nodes == null) { mapStatus = "Map parse failed"; yield break; }

            foreach (var n in map.nodes)
            {
                bool wanted = n.nodeType == NodeType.Destination || n.nodeType == NodeType.QRAnchor;
                if (wanted && (n.latitude != 0 || n.longitude != 0)) nodes.Add(n);
            }
            mapStatus = $"{nodes.Count} markers loaded";
        }

        private void Update()
        {
            geoOk = vps2 != null && vps2.TryGetDeviceGeolocation(out geo);
            bool tracking = geoOk && geo.TrackingState != Vps2TrackingState.Unavailable;
            float t = Time.time - startTime;

            if (tracking)
            {
                if (firstCoarseAt < 0) firstCoarseAt = t;
                if (firstUnder5At < 0 && geo.HorizontalAccuracy > 0 && geo.HorizontalAccuracy <= 5f) firstUnder5At = t;
                if (firstUnder3At < 0 && geo.HorizontalAccuracy > 0 && geo.HorizontalAccuracy <= 3f) firstUnder3At = t;
            }

            if (Time.time >= nextReplace)
            {
                nextReplace = Time.time + replaceIntervalSeconds;
                PlacePoles(tracking);
            }

            if (Time.time >= nextLog)
            {
                nextLog = Time.time + logIntervalSeconds;
                WriteRow("auto");
            }
        }

        private void PlacePoles(bool tracking)
        {
            if (!tracking || nodes.Count == 0 || vps2 == null) { SetAllPoles(false); return; }
            if (!vps2.TryGetLatestLocalization(out var loc)) { SetAllPoles(false); return; }

            double devLat = geo.Geolocation.Latitude, devLon = geo.Geolocation.Longitude;
            double devAlt = geo.Geolocation.Altitude;

            foreach (var n in nodes)
            {
                bool near = DistanceMeters(devLat, devLon, n.latitude, n.longitude) <= showWithinMeters;
                GameObject pole = GetPole(n);
                if (!near) { pole.SetActive(false); continue; }

                // Map altitudes are 0, so use the phone's altitude: the pole lands at the marker's
                // lat/lng at phone height and is shifted down to roughly ground level.
                if (!vps2.TryGetPose(loc, n.latitude, n.longitude, devAlt, Quaternion.identity, out var p))
                {
                    pole.SetActive(false);
                    continue;
                }

                // VPS2 poses are in AR session space; convert to world through the XR Origin.
                Vector3 pos = p.Pose.position;
                if (origin != null && origin.TrackablesParent != null)
                    pos = origin.TrackablesParent.TransformPoint(pos);

                pole.transform.position = new Vector3(pos.x, pos.y - poleBottomBelowPhone + poleHeight * 0.5f, pos.z);
                pole.SetActive(true);
            }
        }

        private void SetAllPoles(bool on)
        {
            foreach (var p in poles.Values) if (p != null) p.SetActive(on);
        }

        private GameObject GetPole(CampusNode n)
        {
            if (poles.TryGetValue(n.id, out var existing) && existing != null) return existing;

            var root = new GameObject("GeoPole_" + n.id);
            var cyl = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            Destroy(cyl.GetComponent<Collider>());
            cyl.transform.SetParent(root.transform, false);
            cyl.transform.localScale = new Vector3(0.2f, poleHeight * 0.5f, 0.2f);
            // Tint the primitive's own (URP Lit) material so no extra shader has to be included in the build.
            var mat = cyl.GetComponent<Renderer>().material;
            Color c = n.nodeType == NodeType.QRAnchor ? new Color(0.2f, 0.5f, 1f) : new Color(0.1f, 0.85f, 0.3f);
            mat.color = c;
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", c);

            var textGo = new GameObject("Label");
            textGo.transform.SetParent(root.transform, false);
            textGo.transform.localPosition = new Vector3(0f, poleHeight * 0.5f + 0.4f, 0f);
            var tm = textGo.AddComponent<TextMesh>();
            if (labelFont != null)
            {
                tm.font = labelFont;
                textGo.GetComponent<MeshRenderer>().sharedMaterial = labelFont.material;
            }
            tm.text = n.label;
            tm.characterSize = 0.12f;
            tm.fontSize = 48;
            tm.anchor = TextAnchor.MiddleCenter;
            tm.color = Color.white;
            labels.Add(textGo.transform);

            root.SetActive(false);
            poles[n.id] = root;
            return root;
        }

        private static double DistanceMeters(double lat1, double lon1, double lat2, double lon2)
        {
            const double R = 6371000.0;
            double dLat = (lat2 - lat1) * Mathf.Deg2Rad, dLon = (lon2 - lon1) * Mathf.Deg2Rad;
            double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                       Math.Cos(lat1 * Mathf.Deg2Rad) * Math.Cos(lat2 * Mathf.Deg2Rad) *
                       Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
            return 2 * R * Math.Asin(Math.Sqrt(a));
        }

        private CampusNode Nearest(out double dist)
        {
            dist = double.MaxValue;
            CampusNode best = null;
            if (!geoOk || geo.TrackingState == Vps2TrackingState.Unavailable) return null;
            foreach (var n in nodes)
            {
                double d = DistanceMeters(geo.Geolocation.Latitude, geo.Geolocation.Longitude, n.latitude, n.longitude);
                if (d < dist) { dist = d; best = n; }
            }
            return best;
        }

        // ---------- Logging ----------

        private void OpenLog()
        {
            try
            {
                string dir = Path.Combine(Application.persistentDataPath, "geotest");
                Directory.CreateDirectory(dir);
                logPath = Path.Combine(dir, "geotest_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".csv");
                log = new StreamWriter(logPath, false, Encoding.UTF8) { AutoFlush = true };
                log.WriteLine("time_s,kind,state,universal_on,lat,lon,alt,h_acc_m,heading_deg,heading_acc_deg,nearest_marker,nearest_dist_m,note");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[GeoTest] Could not open log: " + e.Message);
            }
        }

        private void WriteRow(string kind, string note = "")
        {
            if (log == null) return;
            var inv = CultureInfo.InvariantCulture;
            var near = Nearest(out double d);
            bool tracking = geoOk && geo.TrackingState != Vps2TrackingState.Unavailable;
            string row = string.Join(",",
                (Time.time - startTime).ToString("F1", inv),
                kind,
                geoOk ? geo.TrackingState.ToString() : "NoSubsystem",
                vps2 != null && vps2.UniversalLocalizationEnabled ? "1" : "0",
                tracking ? geo.Geolocation.Latitude.ToString("F7", inv) : "",
                tracking ? geo.Geolocation.Longitude.ToString("F7", inv) : "",
                tracking ? geo.Geolocation.Altitude.ToString("F1", inv) : "",
                tracking ? geo.HorizontalAccuracy.ToString("F1", inv) : "",
                tracking ? geo.Geolocation.Heading.ToString("F1", inv) : "",
                tracking ? geo.HeadingAccuracy.ToString("F1", inv) : "",
                near != null ? Csv(near.label) : "",
                near != null ? d.ToString("F1", inv) : "",
                Csv(note));
            log.WriteLine(row);
        }

        private static string Csv(string s) => "\"" + (s ?? "").Replace("\"", "'") + "\"";

        private void OnDestroy()
        {
            log?.Dispose();
            log = null;
        }

        // ---------- On-screen panel ----------

        private void OnGUI()
        {
            float scale = Screen.width / 1080f;
            if (label == null)
            {
                label = new GUIStyle(GUI.skin.label) { wordWrap = true };
                button = new GUIStyle(GUI.skin.button);
            }
            label.fontSize = Mathf.RoundToInt(34 * scale);
            button.fontSize = Mathf.RoundToInt(34 * scale);

            float pad = 24 * scale, w = Screen.width - pad * 2;
            GUI.color = new Color(0, 0, 0, 0.55f);
            GUI.DrawTexture(new Rect(0, 0, Screen.width, 560 * scale), Texture2D.whiteTexture);
            GUI.color = Color.white;

            var sb = new StringBuilder();
            bool tracking = geoOk && geo.TrackingState != Vps2TrackingState.Unavailable;
            sb.AppendLine($"VPS2: {(geoOk ? geo.TrackingState.ToString() : "not running")}   Universal: {(vps2 != null && vps2.UniversalLocalizationEnabled ? "ON" : "OFF")}");
            if (tracking)
            {
                sb.AppendLine($"Lat {geo.Geolocation.Latitude:F6}  Lon {geo.Geolocation.Longitude:F6}");
                sb.AppendLine($"Accuracy ±{geo.HorizontalAccuracy:F1} m   Heading {geo.Geolocation.Heading:F0}° (±{geo.HeadingAccuracy:F0}°)");
                var near = Nearest(out double d);
                if (near != null) sb.AppendLine($"Nearest: {near.label}  {d:F1} m");
            }
            else sb.AppendLine("Waiting for position... walk a few steps and pan the camera.");
            sb.AppendLine($"Settled: coarse {Fmt(firstCoarseAt)}  ≤5 m {Fmt(firstUnder5At)}  ≤3 m {Fmt(firstUnder3At)}");
            sb.AppendLine(mapStatus + (lastNote.Length > 0 ? "   Last mark: " + lastNote : ""));
            GUI.Label(new Rect(pad, pad, w, 520 * scale), sb.ToString(), label);

            float bh = 120 * scale, by = Screen.height - bh - pad - 60 * scale, bw = (w - pad * 2) / 3f;
            if (GUI.Button(new Rect(pad, by, bw, bh), "Universal\n" + (vps2 != null && vps2.UniversalLocalizationEnabled ? "turn OFF" : "turn ON"), button) && vps2 != null)
            {
                vps2.UniversalLocalizationEnabled = !vps2.UniversalLocalizationEnabled;
                WriteRow("toggle", "universal " + (vps2.UniversalLocalizationEnabled ? "on" : "off"));
            }
            if (GUI.Button(new Rect(pad * 2 + bw, by, bw, bh), "Mark: I'm AT\nnearest pole", button))
            {
                var near = Nearest(out double d);
                lastNote = near != null ? $"{near.label} ({d:F1} m)" : "no position";
                WriteRow("mark", "standing at " + (near != null ? near.label : "?"));
            }
            if (GUI.Button(new Rect(pad * 3 + bw * 2, by, bw, bh), "Reset\ntimers", button))
            {
                startTime = Time.time;
                firstCoarseAt = firstUnder5At = firstUnder3At = -1f;
                WriteRow("reset");
            }
            GUI.Label(new Rect(pad, Screen.height - 60 * scale, w, 60 * scale), "Log: " + (logPath ?? "not open"), label);
        }

        private void LateUpdate()
        {
            var cam = Camera.main;
            if (cam == null) return;
            foreach (var t in labels)
                if (t != null && t.gameObject.activeInHierarchy)
                    t.rotation = Quaternion.LookRotation(t.position - cam.transform.position);
        }

        private static string Fmt(float t) => t < 0 ? "--" : t.ToString("F0") + " s";
    }
}
