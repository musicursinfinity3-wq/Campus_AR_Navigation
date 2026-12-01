# Campus AR Navigation — Project Progress & Status

**Last Updated:** 2026-11-27  
**Project:** Campus AR Navigation (Benguet State University)  
**Target Platform:** Android (Unity 6 / URP / AR Foundation 6.5 + ARCore)

> "In code" means the feature exists in the scripts. It does not mean it has passed an on-campus field test. Field results go in section 4 once recorded.
>
> **2026-11-26: the app switched from walked, recorded paths (node graph + A*) to a 3D campus model + NavMesh** (see DECISIONS.md). The old approach is backed up in `Backups/Campus_AR_Navigation_backup_2026-11-26_before-NavMesh.zip` and the git branch `backup/2026-11-26-before-navmesh`.

---

## 1. What's in the Code

- **Core AR & Positioning**
  - AR Foundation + ARCore tracking (`SampleScene.unity`).
  - Positioning is QR signs + AR tracking only (GPS and compass removed 2026-11-10). QR signs are image markers (matched, not decoded), 20 cm wide in `CampusImageLibrary` (Specify Size on).
  - **Scan gates:** 0.3–1.0 m from the sign, at most 15° from straight on, whole sign inside the scan frame, phone turning slowly; the scan card says what to fix (closer, step back, step left/right, level, face straight, turn slowly).
  - **Faster scan (2026-11-27):** rolling 0.8 s window (at least 10 readings, within 4 cm and 5°); a bad frame pauses the scan instead of restarting it.

- **3D Campus Model (Editor, Tools > Campus Nav)**
  - `OsmCampusImporter` builds MapRoot/CampusModel from `Assets/Data/MapSource/BSU_map.osm` and `bsu_campus_selection.json`: buildings as blocks (official BSU names with short forms), flat paths and paved areas, one ground. Only academic buildings and offices are destinations (no labs). Not usable in Play mode.
  - Removed from the model: Halsema Highway (trunk) and the footbridge, Dangwa Gym, land west of the roadside catwalk, and two buildings deleted by the user.
  - Added by hand: the inner covered catwalk, the paved walkway to the Library, the paved parking in front of CIS.
  - **Campus Map Editor** (was Path Editor, renamed 2026-11-27): draw and edit walkways, paved areas, blocked areas and the ground outline (drag, add and remove points; move whole shapes with Step buttons); edit OSM paths; edit buildings (rename, height, delete, draw new, edit shape, reset to OSM); Save & Import. **Markers section** with the marker tools (the separate Markers menu is gone).
  - **Ground outline** (42 points): anything completely outside it is left out; items touching it are trimmed.
  - **Blocked areas** (e.g. flower beds): Not Walkable, 0.5 m invisible block plus a flat red mark, so arrows behind them stay visible.
  - NavMesh: baked automatically after import. All areas cost 1 (pure shortest). Grass/Path area split and centre lanes are off by default (they made routes bend).
  - **Test area** at the user's location: building "test", test sign `BSU_QR` and a test entrance (remove before the final build).

- **Markers and Map Data**
  - `CampusModelMarker` (Entrance / QR Sign) placed in the model; QR image picker in the marker's Inspector. Campus Map Editor > Markers: Add Entrance, Add QR Sign, Snap QR Sign to Nearest Wall, Assign QR Images, **Import Marker Fixes from Phone** (entrances and QR signs), **Export Markers to Campus Map** (validates, backs up, writes `StreamingAssets/campus_map.json`, map version 3.0.0).
  - **Several entrances per building:** entrance markers with the same label are one destination; the app routes to the closest door and switches doors only when another is clearly shorter (1 m).
  - The newer of the phone's saved map and the bundled map is used (`savedTimestamp`).

- **Routing and Navigation (`NavMeshRoutePlanner`, `NavigationSessionManager`, `UserNavigationUi`, `ARRouteVisualizer`)**
  - Route = NavMesh path from the camera to the entrance, straightened with line-of-sight checks; re-planned every frame with hysteresis (keeps the current route unless off it by 3 m, a new one is 1 m shorter, or the next corner can't be seen).
  - Navigation requires a QR scan (phone and Editor; use the Debug Menu's Simulate Scan in the Editor).
  - **Arrows:** smaller and evenly spaced (`arrowScale` 0.6, 3 chevrons per arrow, 0.25 gap), moving forward, shown up to 15 m ahead. Destination pin at the entrance.
  - **Arrow height (2026-11-27):** camera height minus Phone Hold Height (**1.85 m**, set on the Arrow Height Provider object in the scene); the lowest AR plane within 0.4 m of that is used when seen; plus the user offset (−50 to +50 cm, saved on the phone). The model's ground is not used.
  - **Arrow height slider** on the right edge while navigating (with Reset); same value as Admin > Arrow Height.
  - **Model hidden in the build** (`CampusModelVisibility`): buildings hide the arrows behind them (depth-only occlusion); ground and paths are not drawn. Visible in Editor Play mode.
  - **Arrival** within 1.5 m of an entrance: arrival card over the Start screen; the next trip needs a new QR scan. Floor and room shown as text; no indoor routing.
  - Destination directory (`CampusLocationDatabase`): offices route to their building's entrance; search + category tabs.
  - **Tracking loss:** an AR session reset interrupts navigation ("Oops, we lost your place"); the destination is kept and navigation resumes after a QR scan. Weak tracking for over 1 s shows "Move slowly and keep the camera pointed at the path." Screen stays on while navigating.

- **Admin (logo hold 3 s + PIN; `AdminAccessController`, `AdminUIController`, `AdminToolsController`)**
  - Tool buttons replace the old recording buttons; a tool's card is no longer covered by the Start panel, and Close returns to the previous screen.
  - **QR Sign Check:** after aligning with one sign, point at another to see how far off the map is; Realign; Save to log. Scan frame and angle meter shown.
  - **X-ray View:** the 3D buildings see-through over the camera, with entrance (green) and sign (blue) dots.
  - **Walk Test Log:** CSV every second plus quick notes, works in normal builds (`persistentDataPath/walktests/`).
  - **Fix Marker on Site:** set an entrance where you stand, or save a sign's measured position; scan frame, X-ray toggle and opacity; **Adjust sign** (turn 1°/5°, shift 5/20 cm left/right/away/closer/up/down, Cancel, Save). Saved on the phone and in `marker_fixes.json`.
  - **Arrow Height:** readout of the floor source and the offset; −5 cm / Reset / +5 cm.
  - **Undo Phone Fixes** (was Clear Map): deletes only the phone's saved map. Bypass Destination for testing. Lock.

- **Diagnostics (Editor / Development builds only)**
  - `NavTelemetryLogger`, `DebugOverlay`, `QRDebugMenu` (Simulate Scan; entrance scans are raised to eye height).

- **Removed 2026-11-27:** `NodeRecorder`, `NodeEditor`, `CampusUIStyler` (old UI builder), `UnusedAssetCleanup` (one-time tool, already run), `DevelopmentOnly`.

---

## 2. What's in Progress
- Device test of everything above (scan speed and gates, alignment, arrows, arrow height at 1.85 m with the slider at 0, occlusion, arrival rescan, tracking loss, Admin tools).
- Printing and posting the QR signs (20 cm wide); measuring their real mounting heights.

---

## 3. What's Next
1. Phone test on campus with the Walk Test Log on (PLAN Phase 4 verification list and Step 23.5).
2. Decide QR sign spacing from the drift seen between signs.
3. Later (user): Location Database entries; release build checks (Development Build off, Sprites/Default in Always Included Shaders, Admin PIN, app name and icon); remove the test area.
4. Manuscript update (separate chat, only when the user says so).

Dropped by the user (2026-11-27): in-app OpenStreetMap credit, 2D map fallback, re-tracing the Google-imagery walkways (see DECISIONS.md).

---

## 4. Field Test Results
- None recorded yet.

---

## 5. Known Bugs & Caveats
- **Nothing in section 1 since 2026-11-26 has been device-tested.**
- **Short tracking glitches** may stop navigation and ask for a rescan (AR Foundation may report brief limited tracking as a session restart). Check on the device; add a grace period if it happens.
- **AR drift between QR scans:** nothing corrects drift until the next scan. Place signs at main junctions and along long walkways.
- **Shorter scan window (0.8 s):** slightly fewer readings per scan; if far routes drift, raise Scan Window Seconds to 1.0.
- **Model accuracy:** OSM outlines can be 1–5 m off; some walkways were traced by hand from Google Maps imagery (terms-of-use concern, see DECISIONS.md).
- **No OpenStreetMap credit in the app** (user's decision); ODbL asks for one if the app is shared.
- **NavMesh routes** are close to shortest but not perfect; a rare bend may remain.
- **X-ray** uses the Sprites/Default shader; it must be in the build (Always Included Shaders) or X-ray says so.
- **Arrow height** needs AR Plane Manager on (Detection Mode Horizontal, Plane Prefab None). People who hold the phone much higher or lower need the slider.
- **Phone fixes** are overridden by a newer APK's map unless imported in the Editor and exported again.
- **Admin PIN:** stored in the scene/build. It keeps casual users out, not someone who decompiles the APK.
