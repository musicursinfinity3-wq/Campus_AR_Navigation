using System;
using System.Globalization;
using System.IO;
using System.Text;
using CampusNavigation.Data;
using CampusNavigation.Localization;
using CampusNavigation.Navigation;
using UnityEngine;
using UnityEngine.XR.ARFoundation;

namespace CampusNavigation.Diagnostics
{
    /// <summary>
    /// Field-test telemetry recorder (PLAN.md Step 9.1).
    /// Writes one CSV file per app launch to persistentDataPath/telemetry/ with a SAMPLE row every
    /// sampleIntervalSeconds and an EVENT row whenever a localization or navigation event fires.
    /// Active only in the Editor and Development Builds; in release builds this component does nothing.
    /// Read-only: it never changes MapRoot, navigation or relocalization state.
    /// </summary>
    public class NavTelemetryLogger : MonoBehaviour
    {
        // Serialized fields stay outside the #if so the serialized layout is identical in every build.
        [Header("Logging")]
        [Tooltip("Turn telemetry recording on/off (Editor and Development Builds only).")]
        [SerializeField] private bool loggingEnabled = true;

        [Tooltip("Seconds between SAMPLE rows.")]
        [SerializeField] private float sampleIntervalSeconds = 1.0f;

        [Tooltip("Seconds between disk flushes. The file is also flushed on pause/quit.")]
        [SerializeField] private float flushIntervalSeconds = 5.0f;

        [Header("Scene References (optional, auto-found)")]
        [SerializeField] private Transform arCameraTransform;
        [SerializeField] private Transform mapRoot;

        public bool LoggingEnabled => loggingEnabled;
        public float SampleIntervalSeconds => sampleIntervalSeconds;
        public float FlushIntervalSeconds => flushIntervalSeconds;

        /// <summary>Full path of the CSV being written (null if not recording).</summary>
        public string CurrentFilePath { get; private set; }

        /// <summary>Number of rows written to the current file (excluding header).</summary>
        public int RowCount { get; private set; }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        private const string HEADER =
            "time_s,clock,row_type,event,detail," +
            "cam_x,cam_y,cam_z,cam_yaw," +
            "maproot_x,maproot_y,maproot_z,maproot_yaw," +
            "ar_map_x,ar_map_z," +
            "ar_session_state,not_tracking_reason," +
            "qr_relocalized,active_anchor," +
            "navigating,dest_id,dest_label,segment_index,dist_to_route_m,remaining_m";

        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        private StreamWriter writer;
        private readonly StringBuilder sb = new StringBuilder(512);
        private float sampleTimer;
        private float flushTimer;

        // Instances we are subscribed to (so we unsubscribe from exactly these)
        private QRAnchorRelocalizer subscribedQr;
        private NavigationSessionManager subscribedNav;
        private MapDataManager subscribedMap;

        private void Start()
        {
            if (!loggingEnabled)
                return;

            if (arCameraTransform == null && Camera.main != null)
                arCameraTransform = Camera.main.transform;

            if (mapRoot == null)
            {
                GameObject rootGo = GameObject.Find("MapRoot");
                if (rootGo != null)
                    mapRoot = rootGo.transform;
            }

            OpenFile();
            TrySubscribe();
            WriteRow("EVENT", "LOGGER_START", $"interval={sampleIntervalSeconds.ToString("F2", Inv)}s");
        }

        private void Update()
        {
            if (writer == null)
                return;

            if (arCameraTransform == null && Camera.main != null)
                arCameraTransform = Camera.main.transform;

            // Singletons can appear late (or be recreated); subscribe whenever one is missing
            TrySubscribe();

            sampleTimer += Time.unscaledDeltaTime;
            if (sampleTimer >= Mathf.Max(0.1f, sampleIntervalSeconds))
            {
                sampleTimer = 0f;
                WriteRow("SAMPLE", "", "");
            }

            flushTimer += Time.unscaledDeltaTime;
            if (flushTimer >= Mathf.Max(1f, flushIntervalSeconds))
            {
                flushTimer = 0f;
                Flush();
            }
        }

        private void OnApplicationPause(bool paused)
        {
            if (writer == null)
                return;
            WriteRow("EVENT", paused ? "APP_PAUSE" : "APP_RESUME", "");
            Flush();
        }

        private void OnApplicationQuit()
        {
            if (writer == null)
                return;
            WriteRow("EVENT", "APP_QUIT", "");
            CloseFile();
        }

        private void OnDestroy()
        {
            Unsubscribe();
            CloseFile();
        }

        // ---------------------------------------------------------------- File handling

        private void OpenFile()
        {
            try
            {
                string dir = Path.Combine(Application.persistentDataPath, "telemetry");
                Directory.CreateDirectory(dir);
                string fileName = $"telemetry_{DateTime.Now.ToString("yyyyMMdd_HHmmss", Inv)}.csv";
                CurrentFilePath = Path.Combine(dir, fileName);

                writer = new StreamWriter(CurrentFilePath, false, new UTF8Encoding(false));
                writer.WriteLine(HEADER);
                writer.Flush();
                RowCount = 0;

                Debug.Log($"[NavTelemetryLogger] Recording telemetry to: {CurrentFilePath}");
            }
            catch (Exception e)
            {
                Debug.LogError($"[NavTelemetryLogger] Could not open telemetry file: {e.Message}");
                writer = null;
                CurrentFilePath = null;
            }
        }

        private void Flush()
        {
            if (writer == null)
                return;
            try
            {
                writer.Flush();
            }
            catch (Exception e)
            {
                Debug.LogError($"[NavTelemetryLogger] Flush failed, stopping telemetry: {e.Message}");
                CloseFile();
            }
        }

        private void CloseFile()
        {
            if (writer == null)
                return;
            try
            {
                writer.Flush();
                writer.Dispose();
            }
            catch (Exception)
            {
                // Ignore: we are shutting down
            }
            writer = null;
        }

        // ---------------------------------------------------------------- Event subscriptions

        private void TrySubscribe()
        {
            if (subscribedQr == null && QRAnchorRelocalizer.Instance != null)
            {
                subscribedQr = QRAnchorRelocalizer.Instance;
                subscribedQr.OnRelocalizedToAnchor += HandleQrSnap;
                subscribedQr.OnSuspiciousRelocalizationDetected += HandleQrSuspicious;
                subscribedQr.OnSessionReset += HandleSessionReset;
            }

            if (subscribedNav == null && NavigationSessionManager.Instance != null)
            {
                subscribedNav = NavigationSessionManager.Instance;
                subscribedNav.OnNavigationStarted += HandleNavStarted;
                subscribedNav.OnNavigationEnded += HandleNavEnded;
                subscribedNav.OnDestinationReached += HandleArrived;
                subscribedNav.OnNavigationFailed += HandleNavFailed;
            }

            if (subscribedMap == null && MapDataManager.Instance != null)
            {
                subscribedMap = MapDataManager.Instance;
                subscribedMap.OnMapLoaded += HandleMapLoaded;
            }
        }

        private void Unsubscribe()
        {
            if (subscribedQr != null)
            {
                subscribedQr.OnRelocalizedToAnchor -= HandleQrSnap;
                subscribedQr.OnSuspiciousRelocalizationDetected -= HandleQrSuspicious;
                subscribedQr.OnSessionReset -= HandleSessionReset;
                subscribedQr = null;
            }

            if (subscribedNav != null)
            {
                subscribedNav.OnNavigationStarted -= HandleNavStarted;
                subscribedNav.OnNavigationEnded -= HandleNavEnded;
                subscribedNav.OnDestinationReached -= HandleArrived;
                subscribedNav.OnNavigationFailed -= HandleNavFailed;
                subscribedNav = null;
            }

            if (subscribedMap != null)
            {
                subscribedMap.OnMapLoaded -= HandleMapLoaded;
                subscribedMap = null;
            }
        }

        private void HandleQrSnap(string anchorId) => WriteRow("EVENT", "QR_SNAP", anchorId);

        private void HandleQrSuspicious(QRAnchorRelocalizer.PendingRelocalization pending)
        {
            string anchorId = pending.anchorNode != null ? pending.anchorNode.id : "";
            WriteRow("EVENT", "QR_SUSPICIOUS",
                $"anchor={anchorId} dist={pending.horizontalDistanceDiscrepancy.ToString("F2", Inv)}m yaw={pending.yawDiscrepancyDegrees.ToString("F1", Inv)}");
        }

        private void HandleSessionReset() => WriteRow("EVENT", "SESSION_RESET", "");

        private void HandleNavStarted(CampusNode destination) =>
            WriteRow("EVENT", "NAV_START", destination != null ? $"{destination.id} {destination.label}" : "");

        private void HandleNavEnded() => WriteRow("EVENT", "NAV_ENDED", "");

        private void HandleArrived() => WriteRow("EVENT", "ARRIVED", "");

        private void HandleNavFailed(string message) => WriteRow("EVENT", "NAV_FAILED", message);

        private void HandleMapLoaded(CampusMapData map) =>
            WriteRow("EVENT", "MAP_LOADED", map != null ? $"nodes={map.nodes.Count} edges={map.edges.Count}" : "null");

        // ---------------------------------------------------------------- Row building

        private void WriteRow(string rowType, string eventName, string detail)
        {
            if (writer == null)
                return;

            try
            {
                sb.Length = 0;

                Append(Time.realtimeSinceStartup, "F2");
                Append(DateTime.Now.ToString("HH:mm:ss.fff", Inv));
                Append(rowType);
                Append(eventName);
                Append(detail);

                // AR camera (world space)
                if (arCameraTransform != null)
                {
                    Vector3 cam = arCameraTransform.position;
                    Append(cam.x, "F2");
                    Append(cam.y, "F2");
                    Append(cam.z, "F2");
                    Append(arCameraTransform.eulerAngles.y, "F1");
                }
                else
                {
                    AppendEmpty(4);
                }

                // MapRoot (world space)
                if (mapRoot != null)
                {
                    Vector3 root = mapRoot.position;
                    Append(root.x, "F2");
                    Append(root.y, "F2");
                    Append(root.z, "F2");
                    Append(mapRoot.eulerAngles.y, "F1");
                }
                else
                {
                    AppendEmpty(4);
                }

                // Where AR places the user on the map (MapRoot local metres)
                bool hasArMapPos = arCameraTransform != null && mapRoot != null;
                Vector3 arMapPos = hasArMapPos ? mapRoot.InverseTransformPoint(arCameraTransform.position) : Vector3.zero;
                if (hasArMapPos)
                {
                    Append(arMapPos.x, "F2");
                    Append(arMapPos.z, "F2");
                }
                else
                {
                    AppendEmpty(2);
                }

                // AR session
                Append(ARSession.state.ToString());
                Append(ARSession.notTrackingReason.ToString());

                // Alignment
                QRAnchorRelocalizer qr = QRAnchorRelocalizer.Instance;
                Append(qr != null && qr.IsRelocalized);
                Append(qr != null ? qr.ActiveAnchorId : "");

                // Navigation
                NavigationSessionManager nav = NavigationSessionManager.Instance;
                bool navigating = nav != null && nav.IsNavigating;
                Append(navigating);
                if (navigating && nav.CurrentDestination != null)
                {
                    Append(nav.CurrentDestination.id);
                    Append(nav.CurrentDestination.label);
                    Append(nav.RouteSegmentIndex.ToString(Inv));
                    if (float.IsNaN(nav.DistanceToRoute))
                        AppendEmpty(1);
                    else
                        Append(nav.DistanceToRoute, "F2");
                    Append(nav.RemainingDistance, "F1", last: true);
                }
                else
                {
                    AppendEmpty(5, last: true);
                }

                writer.WriteLine(sb.ToString());
                RowCount++;
            }
            catch (Exception e)
            {
                Debug.LogError($"[NavTelemetryLogger] Write failed, stopping telemetry: {e.Message}");
                CloseFile();
            }
        }

        private void Append(string value, bool last = false)
        {
            sb.Append(Csv(value));
            if (!last)
                sb.Append(',');
        }

        private void Append(float value, string format, bool last = false) =>
            Append(value.ToString(format, Inv), last);

        private void Append(double value, string format, bool last = false) =>
            Append(value.ToString(format, Inv), last);

        private void Append(bool value, bool last = false) => Append(value ? "1" : "0", last);

        private void AppendEmpty(int count, bool last = false)
        {
            for (int i = 0; i < count; i++)
            {
                bool isLast = last && i == count - 1;
                if (!isLast)
                    sb.Append(',');
            }
        }

        /// <summary>Quotes a CSV field if it contains a comma, quote or newline.</summary>
        private static string Csv(string value)
        {
            if (string.IsNullOrEmpty(value))
                return "";
            if (value.IndexOfAny(new[] { ',', '"', '\n', '\r' }) < 0)
                return value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
#endif
    }
}
