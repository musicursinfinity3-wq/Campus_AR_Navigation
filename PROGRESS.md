# Campus AR Navigation — Online version: Progress & Status

**Last Updated:** 2026-12-02  
**Project:** Campus AR Navigation (Benguet State University), online version (folder `Campus_AR_Navigation_Online`, branch `online-wps`)  
**Target Platform:** Android (Unity 6 / URP / AR Foundation 6.5 + ARCore / Niantic Spatial SDK 4.x VPS2)

> "In code" means the feature exists in the scripts. It does not mean it has passed an on-campus field test. Field results go in section 4 once recorded.
>
> **2026-12-02: this folder is GPS/VPS only. The QR system was removed** (see DECISIONS.md). The offline QR version is unchanged in `C:\Users\kenha\Campus_AR_Navigation` (branch `main`, GitHub main `56097a5`), with the earlier backups (branch `backup/2026-11-26-before-navmesh` and the zip).

---

## 1. What's in the Code

- **Positioning (`GeoMapAligner`, NSDK `ARVps2Manager`)**
  - MapRoot placed from the phone's latitude/longitude and heading (GPS + compass + AR tracking, plus cloud universal localization). Lat/lon ↔ MapRoot metres with the origin in `campus_map.json`.
  - First alignment: accuracy ≤ 5 m and heading ≤ 10° held for 3 s (relaxed to 8 m / 20° after 45 s).
  - Self-correction every 1 s: capped at 0.5 m/s and 2°/s, ignores < 0.3 m / 1°, frozen while accuracy is worse than 8 m / 20°; weak-signal note after 30 s.
  - Building occlusion only while accuracy ≤ 2 m. Requests the location permission.
  - AR session reset or app resume: alignment cleared, navigation interrupted and resumed after the next alignment. Arrival also clears the alignment (it re-aligns by itself).
  - Positioning panel ("Finding your position…") replaces the scan screen; "Update my position" replaces "Scan another QR code".

- **3D Campus Model (Editor, Tools > Campus Nav)** — unchanged from the offline version
  - `OsmCampusImporter` + Campus Map Editor (walkways, paved/blocked areas, ground outline, buildings, Save & Import, NavMesh bake).
  - **Test area** (building "test" and its entrance) still in the model: remove before the final build.

- **Markers and Map Data**
  - `CampusModelMarker`: entrances only. Campus Map Editor > Markers: Add Entrance Marker, Import Marker Fixes from Phone (entrances; shows GPS accuracy), Export Markers to Campus Map (entrances + latitude/longitude + GPS origin; warns if the origin is missing; skips old QR sign markers with a warning).
  - `campus_map.json`: 27 entrances, origin 16.4519961, 120.590634. QR fields and nodes removed; older map files still load (leftover QR nodes are ignored).
  - Google Earth export/import: entrances only.

- **Routing and Navigation** — same as the offline version (NavMesh, live re-planning with hysteresis, several doors per building, arrows, arrow-height slider, arrival card, floor/room text). Starting navigation needs `GeoMapAligner.IsAligned`.

- **Admin (logo hold + PIN)**
  - Share Map Edits, X-ray View (entrance dots only, alignment/accuracy line), Walk Test Log (columns `aligned`, `gps_accuracy_m`; "Map aligned (GPS/VPS ±x m)" events; summary counts alignments), Fix Marker on Site (GPS), Map Editor (entrances only; no Scan QR), Arrow Height (hidden from the list), mini map ("Finding your position…" until aligned), Undo Phone Fixes, Lock.
  - **Fix Marker on Site (GPS):** pick an entrance, stand at the door, Set here → MapRoot position from GPS/VPS, lat/lon and accuracy saved; Set here allowed at ±8 m or better (green at ±3 m).
  - Removed: QR Sign Check, Scan QR to Align, scan frame, sign Adjust/Turn.

- **Diagnostics:** `NavTelemetryLogger` (logs `aligned`, `geo_accuracy_m`, ALIGNED events). `GeoTest` scene + `GeoTestController` (VPS2 state, accuracy, entrance poles, settle timers, CSV).

- **Removed 2026-12-02:** `QRAnchorRelocalizer`, `QRDebugMenu`, `DebugOverlay`, `ScanningLineAnimation`, `SignListSheet`, `SignInfoDrawer`, `CampusModelMarkerEditor`; QR node type and fields; QR images and `CampusImageLibrary`; packages `com.unity.ai.inference`, `com.unity.multiplayer.center`, `com.unity.learn.iet-framework`. Kept on purpose: glTFast (arrow models are .gltf), XR Interaction Toolkit (the scene's XR Origin (AR Rig) prefab comes from its samples).

---

## 2. What's in Progress
- Scene wiring for the online app (user): AR Vps2 Manager, Geo Map Aligner, UserNavigationUI `aligner`, Rescan Button → ShowPositioningPanel, remove QR objects and ARTrackedImageManager.
- Daylight field test CE → CIS with the GeoTest scene and the real app (Walk Test Log on).

---

## 3. What's Next
1. Field test; confirm the pass criteria (PLAN Phase 5).
2. Option A routing: routes follow the drawn walkways (PLAN Phase 5, Step 25).
3. Later: walk-track overlay in the Campus Map Editor (Admin walk logs only); online office data + admin page; GeoJSON export; replace the XRI-based XR Origin so XRI can be removed.
4. Manuscript update (separate chat, only when the user says so): the manuscript still describes offline QR positioning.

---

## 4. Field Test Results
- None recorded yet.

---

## 5. Known Bugs & Caveats
- **Nothing online has been device-tested.** All of section 1's positioning is untested on campus.
- **Needs internet** while navigating; no signal = no universal localization (GPS-only, coarser).
- **GPS/VPS error:** expected a few metres; NAvSU's author reported 3–8 m (sometimes 15–20 m) first-trip offsets with the older WPS. The arrows may sit off the walkway until the position improves.
- **Credits:** free Scaniverse plan, 20,000 credits/month (a VPS query costs 12); use stops when they run out.
- **XR Interaction Toolkit** is still in the project only because of the XR Origin (AR Rig) prefab.
- **Model accuracy:** OSM outlines can be 1–5 m off; some walkways traced from Google Maps imagery (see DECISIONS.md). No OpenStreetMap credit in the app (user's decision).
- **Admin PIN** is stored in the build.
