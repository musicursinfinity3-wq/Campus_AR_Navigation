# Campus AR Navigation — Project Progress & Status

**Last Updated:** 2026-11-11  
**Project:** Campus AR Navigation (Benguet State University)  
**Target Platform:** Android (Unity 6 / URP / AR Foundation 6.5 + ARCore)

> "In code" means the feature exists in the scripts. It does not mean it has passed an on-campus field test. Field results go in section 4 once recorded.

---

## 1. What's in the Code

- **Core AR & Positioning**
  - AR Foundation + ARCore tracking (`SampleScene.unity`).
  - **Positioning is QR signs + AR tracking only.** GPS and the compass were removed on 2026-11-10 (`GpsRelocalizer` and `AndroidSensorManager` deleted); the app no longer requests location permission. Old lat/lon fields stay in `CampusMapData` only so older map files still load; nothing reads or writes them.

- **Map Data**
  - JSON load/save (`campus_map.json`) with `savedTimestamp`; the newer of the saved and bundled map is used.
  - Map format `2.0.0` (`AR_RECORDED_MAP_VERSION`) = nodes recorded from AR tracking. 1.x maps placed nodes from GPS and should be re-recorded.
  - Clear Map / `ResetToBundledMap()` reloads the bundled map immediately.
  - Node distance = horizontal distance in MapRoot-local space.

- **Admin Authoring Tool (`NodeRecorder`, `NodeEditor`, `AdminUIController`)**
  - Hidden Admin access: hold the BSU logo for 3 s, then enter a 4-digit PIN (`AdminAccessController`, `LongPressTrigger`). Lock requires the hold + PIN again.
  - **AR-tracked recording:** node position = ground point under the AR camera (`phoneHoldHeight` 1.4 m).
  - A fresh map starts immediately at the ground under the camera, facing the camera direction. Appending to an existing map requires a QR scan (phone and Editor).
  - Breadcrumbs auto-drop every `nodeDropInterval` of walking: **2 m in the scene** (3 m script default).
  - A new section with no chosen resume node auto-joins the nearest path node within 5 m (`autoJoinRadius`); otherwise the admin is warned.
  - Start/Finish dialogs with explicit node selection; Node Picker; Join Path confirm; Clear Map confirm. Auto-drop pauses while a dialog is open.
  - Mark Destination saves instantly at the AR-tracked position.
  - Link Junction (skips last 5 nodes / 3 graph hops) and Join Path (edge splitting, keeps `isAccessible` / `isStairs`).
  - QR anchors recorded from the tracked image pose as side spurs; A* never routes through them.
  - **Undo Last Dot** while recording (dots shown on the ground, newest yellow); breadcrumbs pause until Resume.
  - **Edit Map** (after a QR scan, not while recording): nearby dots within 40 m shown as spheres joined by lines; tap to select, then Move here, Delete, or Nudge (drag or 10 cm arrow buttons, limited to a 1.5 m ring). Undo, Save (rebuilds routing) and Cancel.
  - Autosave every 5 nodes and on app pause. Timed status messages in the Admin panel.

- **Relocalization (`QRAnchorRelocalizer`)**
  - QR snap with quality gates (tracking state, distance ≤ 1.5 m, viewing angle, multi-frame accumulation), best-candidate hysteresis (0.5 m), 12 s per-anchor cooldown, smoothed re-scans and a discrepancy gate.
  - Full reset on ARSession Tracking → Initializing (e.g. background/resume).
  - Scan hint: "Hold the phone about an arm's length from the sign."

- **Visitor Navigation (`NavigationSessionManager`, `UserNavigationUi`, `ARRouteVisualizer`)**
  - On a phone, navigation requires a QR sign scan first ("Scan a campus QR sign to start navigation.").
  - A* route from the nearest walkway node, AR arrows under MapRoot, passed arrows removed, remaining distance measured along the route.
  - Navigation banner shows the destination, office hours and remaining distance only (estimated walking time removed 2026-11-07).
  - Arrival when within 2.5 m of the destination node.
  - QR scan required in the Editor too (Editor auto-align shortcut removed 2026-11-11).
  - **Tracking loss (Step 15.1):** an AR session reset interrupts navigation; the scanner opens with "AR tracking was lost. Scan a nearby QR sign to continue to …" and the next QR scan resumes to the same destination. Movement hint shown on poor tracking.
  - **Power (Step 15.2):** screen stays on during navigation, recording and Edit Map (`ScreenAwake`); one-time low-battery warning below 15%.
  - **Navigation ends at the building entrance. Floor and room are shown as text. No indoor routing.**
  - Destination directory (`CampusLocationDatabase`): category, building, floor, room, aliases, office hours, optional exact node link. Search box + category tabs **All | Academic | Offices | Facilities** (renamed 2026-11-07; stored enum values kept). Arrival card shows building, floor and room.

- **Diagnostics (Editor / Development builds only)**
  - `NavTelemetryLogger`: CSV log per launch in `persistentDataPath/telemetry/` (GPS columns removed).
  - `DebugOverlay` and `QRDebugMenu`.

---

## 2. What's in Progress
- Physical QR sign validation outdoors (printed, wall-mounted, sunlight).
- Re-recording campus paths with the AR-tracked recorder (map format 2.x) and fixing dots with Edit Map.

---

## 3. What's Next (PLAN.md Phase 3)
1. **Step 9:** Pilot route (~300 m with 2–3 QR signs) and acceptance test using the telemetry CSV. This also decides QR sign spacing (DECISIONS suggests about every 100–150 m on long walkways).
2. **Step 15:** Done in code 2026-11-11; needs a device test.
3. **Step 10.4 (non-GPS parts):** Arrival on the last segment / walking past the end; remove the duplicate arrival check.
4. **Step 11:** Off-route detection, rerouting, "Turn around".
5. **Step 12:** Terrain-following arrows and stairs notice.
6. **Step 13:** 2D map fallback (needs a redesign without GPS).
7. **Step 16:** Log walk-test results; record new decisions.

Cancelled 2026-11-10 (GPS removed): Steps 2, 4.1–4.2, 5.4, 9.4, 10.1–10.3 and all GPS parts of other steps.

---

## 4. Field Test Results
- None recorded yet.

---

## 5. Known Bugs & Caveats
- **AR drift between QR scans:** with no GPS, nothing corrects drift until the next QR scan. Place signs at main junctions and along long walkways.
- **Old maps:** Maps with `mapVersion` 1.x placed walkway nodes from GPS and should be re-recorded.
- **Legacy anchors:** QR anchors with `anchorVersion == 0` used camera Euler angles and are flagged at startup. Re-record them with the current tool.
- **Admin PIN:** stored in the scene/build. It keeps casual users out, not someone who decompiles the APK.
