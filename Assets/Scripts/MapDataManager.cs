using System;
using System.IO;
using CampusNavigation.Data;
using UnityEngine;
using UnityEngine.Networking;

namespace CampusNavigation.Data
{
    public class MapDataManager : MonoBehaviour
    {
        public static MapDataManager Instance { get; private set; }

        public const string MAP_FILE_NAME = "campus_map.json";

        public CampusMapData CurrentMap { get; private set; }

        /// <summary>True when the last load picked the bundled (StreamingAssets) map over a map recorded on this phone.</summary>
        public bool BundledMapOverrodePhoneMap { get; private set; }

        private static string FormatTimestamp(long unixMs)
        {
            if (unixMs <= 0) return "unknown time";
            return DateTimeOffset.FromUnixTimeMilliseconds(unixMs).ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        }

        public event Action<CampusMapData> OnMapLoaded;

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }
            Instance = this;
            DontDestroyOnLoad(gameObject);
        }

        private void Start()
        {
            LoadMap();
        }

        /// <summary>
        /// Saves a newly recorded map to the device's persistent storage.
        /// </summary>
        public bool SaveMapToPersistentData(CampusMapData mapData)
        {
            try
            {
                string path = Path.Combine(Application.persistentDataPath, MAP_FILE_NAME);
                mapData.savedTimestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                string json = JsonUtility.ToJson(mapData, true);
                File.WriteAllText(path, json);
#if UNITY_EDITOR
                // In the Editor, also automatically save directly into StreamingAssets
                // so your build APK always has the latest recorded map!
                string streamingDir = Application.streamingAssetsPath;
                if (!Directory.Exists(streamingDir))
                {
                    Directory.CreateDirectory(streamingDir);
                }
                string streamingPath = Path.Combine(streamingDir, MAP_FILE_NAME);
                File.WriteAllText(streamingPath, json);
                if (!Application.isPlaying)
                {
                    UnityEditor.AssetDatabase.Refresh();
                }
                Debug.Log(
                    $"[MapDataManager] Editor: Auto-synced map to StreamingAssets: {streamingPath}"
                );
#endif
                CurrentMap = mapData;
                OnMapLoaded?.Invoke(CurrentMap);
                Debug.Log($"[MapDataManager] Map saved successfully to: {path}");
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[MapDataManager] Failed to save map: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Saves recording progress without notifying listeners or changing the bundled map.
        /// </summary>
        public bool SaveMapSilently(CampusMapData mapData)
        {
            try
            {
                string path = Path.Combine(Application.persistentDataPath, MAP_FILE_NAME);
                mapData.savedTimestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                string json = JsonUtility.ToJson(mapData, true);
                File.WriteAllText(path, json);
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[MapDataManager] Failed to silently save map: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Deletes the persistent map and reloads StreamingAssets.
        /// In the Editor, saves also overwrite the bundled map, so Clear Map there also empties
        /// StreamingAssets/campus_map.json after backing it up to [project]/MapBackups/ (outside Assets,
        /// so backups never ship in the APK). On the phone the bundled map is never touched.
        /// </summary>
        public bool DeleteSavedMap()
        {
            try
            {
                string path = Path.Combine(Application.persistentDataPath, MAP_FILE_NAME);
                if (File.Exists(path))
                {
                    File.Delete(path);
                    Debug.Log($"[MapDataManager] Deleted map file at: {path}");
                }

#if UNITY_EDITOR
                // Editor saves also write the bundled map: back it up, then empty it so the map really clears
                string streamingPath = Path.Combine(Application.streamingAssetsPath, MAP_FILE_NAME);
                if (File.Exists(streamingPath))
                {
                    string projectRoot = Directory.GetParent(Application.dataPath).FullName;
                    string backupDir = Path.Combine(projectRoot, "MapBackups");
                    Directory.CreateDirectory(backupDir);
                    string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", System.Globalization.CultureInfo.InvariantCulture);
                    string backupPath = Path.Combine(backupDir, $"campus_map_{stamp}.json");
                    File.Copy(streamingPath, backupPath, true);

                    // Keep the file (and its .meta) but make it an empty map
                    CampusMapData emptyMap = new CampusMapData();
                    emptyMap.savedTimestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    File.WriteAllText(streamingPath, JsonUtility.ToJson(emptyMap, true));
                    Debug.Log($"[MapDataManager] Editor: bundled map backed up to {backupPath} and cleared.");
                }
#endif
                // Immediately revert to the bundled map in memory
                LoadMap();
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[MapDataManager] Failed to delete map: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Deletes the persistent map and reloads the bundled one from StreamingAssets.
        /// </summary>
        public void ResetToBundledMap()
        {
            DeleteSavedMap();
        }

        /// <summary>
        /// Loads both sources, preferring the bundled map only when strictly newer.
        /// Missing savedTimestamp fields default to zero for backward compatibility.
        /// </summary>
        public void LoadMap(Action<CampusMapData> onComplete = null)
        {
            string persistentPath = Path.Combine(Application.persistentDataPath, MAP_FILE_NAME);
            CampusMapData persistentMap = null;

            // 1. Check persistent data path first (e.g. updated map or recorded on-device)
            if (File.Exists(persistentPath))
            {
                try
                {
                    string json = File.ReadAllText(persistentPath);
                    persistentMap = JsonUtility.FromJson<CampusMapData>(json);
                    if (persistentMap == null)
                        Debug.LogWarning("[MapDataManager] Persistent map parsed as null, falling back to StreamingAssets.");
                }
                catch (Exception ex)
                {
                    Debug.LogWarning(
                        $"[MapDataManager] Persistent map load failed, falling back to StreamingAssets: {ex.Message}"
                    );
                }
            }

            // Always read the bundled map before choosing (asynchronous on Android APK).
            StartCoroutine(LoadFromStreamingAssetsCoroutine(onComplete, persistentMap));
        }

        public void SetCurrentMap(CampusMapData mapData)
        {
            CurrentMap = mapData;
            OnMapLoaded?.Invoke(CurrentMap);
        }

        private System.Collections.IEnumerator LoadFromStreamingAssetsCoroutine(
            Action<CampusMapData> onComplete,
            CampusMapData persistentMap
        )
        {
            string streamingPath = Path.Combine(Application.streamingAssetsPath, MAP_FILE_NAME);
            string json = "";

            if (streamingPath.Contains("://") || streamingPath.Contains(":///"))
            {
                // Android requires UnityWebRequest to read from compressed APK
                using (UnityWebRequest uwr = UnityWebRequest.Get(streamingPath))
                {
                    yield return uwr.SendWebRequest();
                    if (uwr.result == UnityWebRequest.Result.Success)
                    {
                        json = uwr.downloadHandler.text;
                    }
                    else
                    {
                        Debug.LogError($"[MapDataManager] StreamingAssets read error: {uwr.error}");
                    }
                }
            }
            else
            {
                // Standalone / iOS / Editor
                if (File.Exists(streamingPath))
                {
                    try
                    {
                        json = File.ReadAllText(streamingPath);
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning($"[MapDataManager] StreamingAssets read failed: {ex.Message}");
                    }
                }
            }

            CampusMapData bundledMap = null;
            if (!string.IsNullOrEmpty(json))
            {
                try
                {
                    bundledMap = JsonUtility.FromJson<CampusMapData>(json);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[MapDataManager] StreamingAssets map parse failed: {ex.Message}");
                }
            }

            long persistentTimestamp = persistentMap?.savedTimestamp ?? 0;
            long bundledTimestamp = bundledMap?.savedTimestamp ?? 0;
            string winningSource;
            if (bundledMap != null &&
                (persistentMap == null || bundledTimestamp > persistentTimestamp))
            {
                CurrentMap = bundledMap;
                winningSource = "StreamingAssets";
            }
            else if (persistentMap != null)
            {
                CurrentMap = persistentMap;
                winningSource = "persistentDataPath";
            }
            else
            {
                Debug.LogWarning(
                    "[MapDataManager] No usable map found in either source. Initializing blank map."
                );
                CurrentMap = new CampusMapData();
                winningSource = "blank map";
            }

            Debug.Log($"[MapDataManager] Map source selected: {winningSource}. " +
                $"persistent savedTimestamp={persistentTimestamp}, bundled savedTimestamp={bundledTimestamp}.");

            // Warn loudly when the map built into the app replaces a map recorded on this phone
            // (happens after reinstalling an APK whose bundled map was saved later in the Editor).
            BundledMapOverrodePhoneMap = winningSource == "StreamingAssets" && persistentMap != null;
            if (BundledMapOverrodePhoneMap)
            {
                Debug.LogWarning(
                    $"<color=orange>[MapDataManager] The map built into the app ({bundledMap.nodes.Count} nodes, saved {FormatTimestamp(bundledTimestamp)}) " +
                    $"is replacing the map recorded on this phone ({persistentMap.nodes.Count} nodes, saved {FormatTimestamp(persistentTimestamp)}) " +
                    "because it was saved more recently. If you meant to test your phone recording, record again or reset the bundled map.</color>"
                );
            }

            if (CurrentMap != null && CurrentMap.nodes.Count > 0 && !CampusMapData.IsArRecordedMap(CurrentMap))
            {
                Debug.LogWarning(
                    $"[MapDataManager] Loaded map uses the old GPS-based format (mapVersion={CurrentMap.mapVersion}). " +
                    "Routes may not match where you walked; re-record it."
                );
            }
            onComplete?.Invoke(CurrentMap);
            OnMapLoaded?.Invoke(CurrentMap);
        }
    }
}
