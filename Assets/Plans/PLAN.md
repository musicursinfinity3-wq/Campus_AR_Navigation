# Hardened Navigation and Authoring Refinement Plan

> **2026-12-02 (online folder only): positioning switched to GPS/VPS (NSDK 4.x VPS2) and the QR system was removed (see DECISIONS.md and Phase 5 below).**
> In Phase 4, everything about QR signs is **superseded** in this folder: 19.1–19.4 (sign markers, images, printing), 21.2 QR Sign Check, 21.5 scan frame / Adjust sign, Step 23.1–23.3 (scan gates, scan window, rescan on arrival), and the Alignment / Sign Check verification items. The model, NavMesh, arrows, arrow height and the other Admin tools still apply. The offline QR version keeps its own PLAN.md.

## Phase 5: Online positioning (NSDK 4.x VPS2) (2026-12-01)

### Step 24: GPS/VPS alignment, QR removal
- [x] 24.1 NSDK 4.1 installed; XR provider "Niantic Spatial NSDK + Google ARCore"; Scaniverse sign-in (user).
- [x] 24.2 GeoTest scene + `GeoTestController` (VPS2 state, accuracy, entrance poles, settle timers, CSV).
- [x] 24.3 `GeoMapAligner`: lat/lon → MapRoot (origin from `campus_map.json`); first-alignment gate; smooth self-correction; freeze on weak signal; occlusion only when precise; session reset / resume handling.
- [x] 24.4 App flow: positioning panel instead of the scan screen; navigation needs `IsAligned`; arrival re-aligns by itself.
- [x] 24.5 QR system removed from all scripts (runtime and Editor), `campus_map.json` (7 QR nodes) and the QR assets; Fix Marker on Site converted to GPS; walk log and telemetry log alignment and accuracy.
- [x] 24.6 Packages trimmed: ai.inference, multiplayer.center, learn.iet-framework removed (glTFast and XRI kept: in use).
- [ ] 24.7 Scene wiring (user): AR Vps2 Manager, Geo Map Aligner, UserNavigationUI `aligner`, Rescan Button → ShowPositioningPanel, remove QR objects and ARTrackedImageManager; Build Settings (package `com.bsu.campusnav.online`).
- [ ] 24.8 Device test: daylight CE → CIS (GeoTest scene and the real app, Walk Test Log on).

### Step 25: Routing option A — follow the drawn walkways (chosen 2026-12-01, not built)
- [ ] 25.1 Route graph from the walkways drawn in the Campus Map Editor; A* on it.
- [ ] 25.2 Snap the user onto the walkway when within the GPS error.
- [ ] 25.3 Off the walkway: short NavMesh connector back onto it.
- [ ] 25.4 More than about 25 m from any walkway: "Head to the nearest walkway" instead of a route.
- [ ] 25.5 Bigger NavMesh agent radius so connectors keep clear of walls.
- [ ] 25.6 Device test: arrows stay on the walkway (catwalk) instead of cutting across.

### Later (agreed 2026-12-01)
- [ ] Walk-track overlay in the Campus Map Editor (from Admin walk logs only).
- [ ] Online office data + admin page.
- [ ] GeoJSON export (maybe).
- [ ] Replace the XRI-based XR Origin (AR Rig) so XR Interaction Toolkit can be removed.

### Verification & Testing (Phase 5) — pass criteria proposed, not yet confirmed by the user
- [ ] Position error at real entrances: median ≤ 3 m, max 5 m.
- [ ] First alignment: within ±5 m in 30 s in 4 of 5 starts.
- [ ] Heading within ±10°.
- [ ] No map jumps over 1 m while walking.
- [ ] Credits: ≤ 650 per 10 minutes of use.
- [ ] Fix Marker on Site: a GPS-fixed entrance survives a restart; Import Marker Fixes moves the scene marker.


> **2026-11-26: switched to a 3D campus model + NavMesh (see DECISIONS.md and Phase 4 below).**
> Phases 1–3 were written for the walked, recorded node graph with A*. Everything about recording (NodeRecorder, Edit Map, junctions, spurs, breadcrumbs), the node graph and A* is **superseded**: the code is removed and backed up (`Backups/..._before-NavMesh.zip`, branch `backup/2026-11-26-before-navmesh`). Still relevant from Phase 3: Step 9 (field baseline: now uses the Admin Walk Test Log), 11 (off-route: now handled by live NavMesh re-planning), 12 (arrow height: replaced by Phase 4 Step 20), 13 (2D map fallback: dropped 2026-11-27), 14 (directory), 15 (tracking loss and power).

## Phase 4: 3D Campus Model + NavMesh (2026-11-26)

### Step 17: Campus model
- [x] 17.1 **OSM import** (`OsmCampusImporter`): buildings, paths and ground under MapRoot/CampusModel from `BSU_map.osm` + `bsu_campus_selection.json`; official BSU names with short forms; only the BSU side of the highway; Dangwa Gym, the highway and the footbridge removed; ground cut 1.5 m west of the roadside catwalk.
- [x] 17.2 **Hand-added data**: inner covered catwalk, Library walkway, CIS parking.
- [x] 17.3 **Path Editor** (renamed **Campus Map Editor** 2026-11-27): draw/edit walkways, paved areas, blocked areas; edit OSM paths; add/remove points on blocked areas and the ground outline; move whole shapes; edit buildings (rename, delete, draw new, edit shape, reset to OSM); Save & Import (not in Play mode).
- [x] 17.4 **Blocked areas**: Not Walkable, low invisible block + flat red mark (arrows stay visible).
- [x] 17.5 **Ground outline**: land completely outside the drawn edge is left out; warns if a marker falls outside.
- [ ] 17.6 Site check: entrances, tree patches, fences, slopes and stairs added where they matter.

### Step 18: NavMesh routing
- [x] 18.1 NavMesh baked on CampusModel after import (Humanoid, radius 0.3, step 0.3).
- [x] 18.2 Pure shortest (all area costs 1); Grass/Path split and centre lanes off by default.
- [x] 18.3 `NavMeshRoutePlanner`: camera → entrance path, straightened with line-of-sight checks (end tolerance 0.25 m).
- [x] 18.4 `NavigationSessionManager`: re-plan every frame with hysteresis (reroute 3 m, switch margin 1 m, line of sight).
- [x] 18.5 Several entrances per building (same label): route to the closest; switch only when 1 m shorter.
- [ ] 18.6 Device test: no flicker, no bends on walkways, performance of per-frame planning.

### Step 19: Markers and map export
- [x] 19.1 Entrance and QR Sign markers in the model; Snap QR Sign to Nearest Wall; QR image picker in the marker Inspector. Marker tools moved into the Campus Map Editor (Markers section) 2026-11-27.
- [x] 19.2 Export Markers to Campus Map (map 3.0.0, validation, backups); Assign QR Images to Signs Without One.
- [x] 19.3 Import Marker Fixes from Phone (from Admin Fix Marker on Site; entrances and QR signs).
- [ ] 19.4 Print and post the signs; measure their real mounting heights.

### Step 20: Arrows
- [x] 20.1 Moving arrows (user's prefab) and chevron ribbon style.
- [x] 20.2 Arrow height: camera height minus Phone Hold Height (1.85 m, Arrow Height Provider object in the scene), the lowest AR plane within 0.4 m of that if seen, plus the user offset (in-app slider while navigating, and Admin). *(Replaced option C on 2026-11-27: the model's ground is no longer used)*
- [x] 20.3 Hide arrows behind buildings (depth-only occlusion material on buildings, never blocked areas); model, ground and paths invisible in the build (`CampusModelVisibility`).
- [x] 20.5 Smaller, evenly spaced arrows (`arrowScale` 0.6, 3 chevrons per arrow, 0.25 gap).
- [ ] 20.4 Device test: arrow height on the raised catwalk and slopes; Sprites/Default in the build.

### Step 21: Admin tools (PIN kept)
- [x] 21.1 Remove on-site recording (NodeRecorder, NodeEditor) and its Admin buttons (hidden at runtime).
- [x] 21.2 QR Sign Check, X-ray View, Walk Test Log, Fix Marker on Site, Arrow Height (`AdminToolsController`).
- [x] 21.3 Undo Phone Fixes (deletes only the phone's saved map).
- [x] 21.5 Scan frame and angle meter in Sign Check and Fix Marker; X-ray toggle and opacity in Fix Marker; Adjust sign (turn 1/5 degrees, shift 5/20 cm, Cancel/Save); tool card no longer covered by the Start panel.
- [ ] 21.4 Device test of every tool.

### Step 22: Clean-up and documentation
- [x] 22.1 Unused template assets and A* code removed (Tools > Campus Nav > Clean-up). 2026-11-27: the clean-up tool, `CampusUIStyler` (old UI builder) and `DevelopmentOnly` were deleted; `NodeRecorder` and `NodeEditor` deleted.
- [x] 22.2 CLAUDE.md, AGENTS.md, PLAN.md, PROGRESS.md, DECISIONS.md updated (2026-11-26, again 2026-11-27).
- [ ] ~~22.3~~ *(Dropped 2026-11-27 by the user)* OpenStreetMap credit in the app.
- [ ] 22.4 Manuscript update (only when the user says so; done in a separate chat).

### Step 23: Scanning and navigation flow (2026-11-27)
- [x] 23.1 Stricter scan gates with guidance: 0.3-1.0 m, at most 15 degrees from straight on, sign inside the scan frame, slow turning; step left/right, level, face straight hints.
- [x] 23.2 Faster scan: rolling 0.8 s window (at least 10 readings, within 4 cm and 5 degrees); a bad frame pauses instead of restarting.
- [x] 23.3 Arrival ends the alignment: arrival card over the Start screen, next trip needs a new QR scan.
- [x] 23.4 Visitor arrow-height slider (right edge, -50 to +50 cm, Reset) while navigating.
- [ ] 23.5 Device test of 23.1-23.4, plus: does a short tracking glitch (about 1 s) stop navigation? If yes, add a grace period.

### Later (user's list, 2026-11-27)
- [ ] Location Database entries (offices, floor/room, aliases; Registrar not linked yet).
- [ ] Release build checks: Development Build off, Sprites/Default in Always Included Shaders, Admin PIN, app name and icon.
- [ ] Remove the test area (building "test", test sign and entrance) before the final build.

### Verification & Testing (Phase 4)
- [ ] **Alignment**: scan a sign; X-ray buildings line up with the real ones within about 1 m.
- [ ] **Sign Check**: a second sign reads "Good" (under 0.5 m and 5°) after aligning with the first.
- [ ] **Route**: Outpost Gate sign → ICT: straight lines, bends only at obstacles, no flicker, routes around the flower beds.
- [ ] **Multi-door**: starting on different sides of a building picks the nearest door.
- [ ] **Arrow height**: arrows sit on the floor, including the raised catwalk.
- [ ] **Walk log**: CSV opens and shows samples, notes and events.
- [ ] **Fix marker**: a fixed entrance survives a restart; Import Marker Fixes moves the scene marker.

---


> **2026-11-10: GPS and compass were removed from the app (see DECISIONS.md, "GPS and Compass Removed").**
> All GPS/compass work in this plan is cancelled: Steps 2, 4, 5.4 and 10, item 9.4, and the GPS parts of 1.2, 1.3, 3.4, 3.5, 5.1, 5.2, 6.4, 8.3, 9.1, 9.3, 11.2 and 13 (no GPS dot in the 2D map). Positioning is QR anchors + AR tracking only.
>
> **2026-11-11 cleanup (Step 16.2):** items confirmed in the scripts are ticked `[x]`. Items that still need a phone or field test stay `[ ]`. Notes in *(italics)* say what changed since the item was written.

## Phase 1: Correctness & Hardening

### Step 1: Navigation Lifecycle & Debug Menu Safety
- [x] 1.1 **NavigationSessionManager**: Wrap auto-alignment fallback in `StartNavigation` with `#if UNITY_EDITOR`. *(Done. 2026-11-11: the Editor auto-align fallback was removed; a QR scan is required in the Editor too)*
- [x] 1.2 **NavigationSessionManager**: Block start on device if `!QRAnchorRelocalizer.Instance.IsRelocalized && (GpsRelocalizer.Instance == null || !GpsRelocalizer.Instance.HasPerformedInitialSnap)`. Fire `OnNavigationFailed("Scan a marker or wait for GPS")`. *(Done: the phone requires a QR scan ("Scan a campus QR sign to start navigation."). GPS part cancelled)*
- [x] 1.3 **NavigationSessionManager**: Null-guard `GpsRelocalizer.Instance` and `NavigationSessionManager.Instance` throughout. *(Done for NavigationSessionManager; GPS part cancelled)*
- [x] 1.4 **QRDebugMenu**: Wrap `OnGUI` and UI methods in `#if UNITY_EDITOR || DEVELOPMENT_BUILD`.
- [x] 1.5 **QRDebugMenu**: Update `SimulateScan` to find neighbor nodes via `edges` in `MapDataManager.Instance.CurrentMap` instead of simple array index.
- [x] 1.6 **AStarPathfinder**: Update `FindNearestNode` to exclude nodes of type `QRAnchor`.

### Step 2: GpsRelocalizer In-Motion & Alignment — Cancelled 2026-11-10 (GPS removed)
- [ ] 2.1 **In-Motion Gates**: Implement displacement gate `displacement >= Mathf.Max(15f, 3f * currentAccuracy)`. Require accuracy `< inMotionMaxAccuracyMeters` at both start and end of movement window.
- [ ] 2.2 **In-Motion Stability**: Reject if max perpendicular distance from recorded camera positions to chord > 15% of chord length, or if VIO/GPS distance difference > 30%.
- [ ] 2.3 **Yaw Math**: Use absolute headings `targetMapRootYaw = vioAngle - gpsAngle` with `mapRoot.RotateAround(camera.position, Vector3.up, delta)` clamped by `maxYawRateDegreesPerSec`.
- [ ] 2.4 **Compass Reliability**: Add debug readout showing `compass.trueHeading` vs `arCamera.eulerAngles.y`. If unstable (two readings 1s apart differ by > 10°), retry/wait instead of skipping permanently.
- [ ] 2.5 **State Hooks**: Implement `ResetRelocalizationState()` (full reset), `ClearInMotionTarget()` (clears target/resets tracking only), and `MarkExternallyAligned()`.

### Step 3: QR Relocalization Hardening
- [x] 3.1 **Best Candidate**: In `Update()`, process only the best candidate image per frame using hysteresis (keep current target unless another is 0.5m closer or current fails a gate: tracking state, distance, or viewing angle). Reset sample buffer when best candidate changes.
- [x] 3.2 **Sampling Optimization**: Remove sample processing from `trackablesChanged` event handlers (relying entirely on per-frame `Update` sampling). Keep `removed` handler for cleanup.
- [x] 3.3 **Cooldowns**: 12s per-anchor cooldown via `Dictionary`. `ResetRelocalization()` clears dictionary. Cooldown entry set on success AND on dismissal.
- [x] 3.4 **Synchronization**: `FinalizeAlignment` calls `GpsRelocalizer.Instance.ClearInMotionTarget()`. Fire `OnRelocalizedToAnchor` only on first snap or when marker identity changes. Null-guard `GpsRelocalizer.Instance`. *(Done: OnRelocalizedToAnchor fires only for a new anchor; GPS part cancelled)*
- [x] 3.5 **ARSession Reset**: Store `previousARSessionState`. Perform full reset (reloc, gps, stop navigation, clear cooldowns) specifically on `SessionTracking` -> `SessionInitializing`. Keep other safety resets.
- [x] 3.6 **Lambda Safety**: Store `OnMapLoaded` handler reference for reliable unsubscription.
- [x] 3.7 **Tracking Distance**: Set `maxTrackingDistance` default to 1.5m. Add on-screen scan guidance: "Hold the phone about an arm's length from the sign".
- **Dependencies**: Step 2.

### Step 4: Sensor Precision & Admin UI Timers — Cancelled 2026-11-10 (GPS removed)
- [ ] 4.1 **AndroidSensorManager**: Change `LastFixTimestamp` to `double`. Default `updateDistanceInMeters` to `0`.
- [ ] 4.2 **AndroidSensorManager**: In Editor simulation, advance timestamp every frame and add 0.05m jitter to position.
- [x] 4.3 **AdminUIController**: Implement a coroutine-based message timer so `statsText` results (e.g., "Linked") persist for 3s before reverting to telemetry. *(Done: timed status messages in AdminUIController; not GPS-related, so not cancelled)*

### Step 5: NodeRecorder: Authoring Logic Refinement
- [x] 5.1 **Recording Guards**: Block start if `Status != Ready`. Block appending to a legacy 1.x map if `originLatitude == 0` (AR-recorded 2.x maps don't need a GPS origin). On the phone, block appending unless a QR sign has been scanned (`QRAnchorRelocalizer.IsRelocalized`); a GPS-only snap is not accepted (Editor still accepts it for testing). Fresh maps are exempt. *(Updated 2026-11-07, see DECISIONS.md.)* *(Done for the QR-scan guard; GPS origin and status checks cancelled)*
- [x] 5.2 **Fresh Map Bootstrap**: Start immediately, with no GPS wait. Set `originLatitude/Longitude` from the current GPS reading as metadata (any accuracy; left at 0 if there is no fix yet). Initialize `MapRoot` (yaw = `camera - compass`, position = `camera`). Call `MarkExternallyAligned()`. Ensure map is visible to `GpsRelocalizer`. `GpsRelocalizer` does not move `MapRoot` (no snap, no yaw correction) while `NodeRecorder.IsRecording`. *(Updated 2026-11-07, see DECISIONS.md.)* *(Superseded 2026-11-10: a fresh map starts at the ground under the camera, facing the camera direction; no GPS or compass)*
- [x] 5.3 **API Update**: Change `StartRecording(string startNodeId = null)` and `StopAndSaveRecording(string endNodeId = null)`. Remove silent 3.5m node reuse.
- [ ] ~~5.4~~ *(Cancelled 2026-11-10: GPS removed)* **GPS Median Averaging**: Sample 20-30s window. Require `>= 10` distinct fixes (`LastFixTimestamp`). Store median. Abort with "Insufficient GPS data" if count not met.
- [x] 5.5 **ID Generation**: Implement `NextNodeId()` based on `max(numeric suffix) + 1`.
- [x] 5.6 **Spur Pattern**: `RecordQRAnchor` picks closest tracked image if payload `null`. Connect anchor spur to nearest non-anchor node by horizontal distance. A* must never route through an anchor node (exclude anchors from routing). `AdminUIController.RecordQRAnchorForCurrentSession` passes `null`.
- [x] 5.7 **Junction Linking**: Skip the last 5 recorded nodes and any node within 3 graph hops of `lastRecordedNode`.
- [x] 5.8 **SplitNearestEdge**: Implement logic to reuse endpoints within 3m or insert `Intersection` with lat/lon and new edge IDs. Preserve `isAccessible/isStairs`. Connect current recording and continue from junction.
- [x] 5.9 **Helpers**: `MarkDestinationAtAnchor` creates a node at user's current averaged position, linked to the anchor. Remove `MarkQRAnchor`. *(Done: destination is placed at the AR-tracked position; MarkQRAnchor removed)*
- **Dependencies**: Step 2, Step 4.

### Step 6: UI, Dialogs & Lifecycle
- [x] 6.1 **Authoring Dialogs**: Implement code-driven, phone-scaled dialogs for Start-Node selection, Node Picker, End-Existing, and Join-Path. Dialogs are admin-only.
- [x] 6.2 **UI Flow Protection**: No `ShowSearchPanel` mid-navigation. Pause auto-drop while any dialog is open.
- [x] 6.3 **HUD & Identity**: `UserNavigationUI` shows scanned anchor's real label lookup from map. Return to Start panel on session reset.
- [x] 6.4 **Status Feedback**: Subscribe to `OnNavigationEnded` to return to search/start panels. Show "Approximate Alignment" notice when only GPS snap is active. *(Done for OnNavigationEnded; the "Approximate Alignment" notice is cancelled (no GPS snap))*
- **Dependencies**: Step 3, Step 5.

### Step 7: Final Phase 1 Documentation
- [x] 7.1 **Graph Constraints**: Document anchor-spur-plus-destination pattern and MarkDestinationAtAnchor helper. Add `savedTimestamp` to `CampusMapData` (set on every save).
- [x] 7.2 **Progress Tracking**: Update `PROGRESS.md` and `DECISIONS.md` with Spur pattern, chord rejection, and the "Clear Map" restart note.

## Phase 2: Visuals & Persistence

- [x] 8.1 **Map Loading**: Compare `savedTimestamp`; prefer bundled map if newer.
- [x] 8.2 **Autosave**: Every 5 nodes and in `OnApplicationPause`. Must be silent (no `OnMapLoaded` event).
- [x] 8.3 **Ground Alignment**: Anchor nodes store `y = markerMountHeight`. GPS snap rule: `MapRoot.y = camera.y - phoneHoldHeight`. `groundYOffset = 0.02`. *(Done for markerMountHeight and phoneHoldHeight; GPS snap rule cancelled)*
- [x] 8.4 **Path Calculation**: `RemainingDistance` calculated along the full route path.
- [x] 8.5 **Visual Refinement**: `flatten arrows (y=0)`. Move `currentTargetIndex` by closest segment *ahead* of user. Permanent culling of passed arrows via `segmentIndex`.
- [x] 8.6 **Search Refinement**: `FindNearestNode` uses horizontal distance.
- [x] 8.7 **Map Management**: `ResetToBundledMap()` and update `DeleteSavedMap` warnings.

---

## Mapping Table (User Requirements to Steps)

| Requirement | Step(s) |
| :--- | :--- |
| GpsRelocalizer Gates (15m, 3x acc, Chord 15%, VIO/GPS 30%, start/end acc) | 2.1, 2.2 |
| Absolute Yaw & Max Rate Clamp | 2.3 |
| Compass retries & instability | 2.4 |
| QR Hysteresis / Best Candidate per frame (closest, 0.5m diff) | 3.1 |
| Remove sample processed from event handlers | 3.2 |
| 12s Cooldown (Success/Dismiss) & Reset cleanup | 3.3 |
| Gps Synchronization & Overwrite check | 3.4 |
| ARSession Reset Logic (Tracking -> Initializing) | 3.5 |
| GPS Median (10 distinct fixes, 20-30s, Abort message) | 5.4 |
| Node ID Numeric Suffix | 5.5 |
| StartRecording/StopAndSave API & Start/End Flow | 5.3, 5.5, 6.1 |
| Pause auto-drop for dialogs | 6.2 |
| SplitNearestEdge (new IDs, 3m reuse, flags, Join semantics) | 5.8 |
| LinkToNearestJunction (skip 5 nodes, 3 hops) | 5.7 |
| MarkDestinationAtAnchor / Remove MarkQRAnchor | 5.6, 5.9 |
| UserNavigationUI (No search panel while nav, real label, lifecycle) | 6.2, 6.3, 6.4 |
| Phase 2 (Timestamp, Autosave, Height rules, Route Progress, Culling) | 8.1 - 8.7 |

---

## Verification & Testing (Phase 1)
- [ ] **QR Cooldown**: Verify 12s lock. Verify `ResetRelocalization` clears cooldown for immediate rescan.
- [ ] **Multi-Marker**: Visible two markers; confirm hysteresis and best-candidate (0.5m logic).
- [ ] **Authoring Flow**: Verify Start-Node dialog and End-Existing logic. Verify auto-drop pauses.
- [ ] **Join/Split**: Verify edge splitting connects current recording and preserves path flow.
- [ ] **Graph Hops**: Junction link skips nodes within 3 graph hops.
- [ ] **Routing**: Confirm anchor spurs do not create route detours.
- [ ] **GPS Yaw**: *(Cancelled 2026-11-10: GPS/compass removed)* Straight 20m walk verify absolute yaw alignment.
- [ ] **Compass**: *(Cancelled 2026-11-10: GPS/compass removed)* Check debug readout against known direction on phone.
- [ ] **Nav Block**: Verify block message on device.
- [ ] **GPS Median**: *(Cancelled 2026-11-10: GPS/compass removed)* Verify median position logic with distinct timestamps.
- [ ] **Background/Resume**: Background/resume stops navigation and requires re-alignment.
- [ ] **New Map Alignment**: New map recorded on a phone lines up with a real walk.
- [ ] **Stale Yaw**: *(Cancelled 2026-11-10: GPS/compass removed)* No stale GPS yaw after a QR scan.
- [ ] **Node Uniqueness**: Node ID uniqueness.

---

## Phase 3: Field-Ready Navigation

### Step 9: Field Baseline & Telemetry (do first)
- [x] 9.1 **NavTelemetryLogger (new script)**: In `UNITY_EDITOR || DEVELOPMENT_BUILD` only, write a CSV log to `persistentDataPath` once per second with: time, GPS lat/lon/accuracy, compass heading + accuracy, camera position/yaw, MapRoot position/yaw, ARSession state, route segment index, distance to the route, and events (GPS snap, QR snap, yaw correction, arrival, off-route). *(Done; GPS/compass columns removed 2026-11-10)*
- [ ] 9.2 **Pilot route**: Record one real route of about 300 m (e.g. Main Gate → Admin → Library) with 2–3 QR anchors, then bundle it.
- [ ] 9.3 **Acceptance criteria** (the app's passing grade; record results in DECISIONS.md / PROGRESS.md):
  - Arrows stay within 3 m of the real walkway for ≥ 90% of telemetry readings (logged distance to route while physically walking on the path).
  - Arrival fires within 5 m of the destination building entrance.
  - ≥ 9 of 10 walks reach the destination without restarting the app (vary time of day: morning, noon, cloudy).
  - ~~Outdoors, the first GPS snap happens within 60 s of opening the app.~~ *(Cancelled 2026-11-10: GPS removed. Replace with: a QR scan aligns the map within a few seconds of pointing the phone at a sign.)*
- [ ] ~~9.4~~ *(Cancelled 2026-11-10: compass removed)* **Compass check**: With the phone held upright for AR, compare `CurrentHeading` against a known bearing (e.g. a straight walkway lined up on the map). If it's off by more than 15°, switch the first GPS snap to walking heading: GPS position only, and rotation comes from the first accepted 15 m straight walk or a QR scan. Navigation shows "Walk a few steps forward" until then.
- **Dependencies**: None. The results set the thresholds for Steps 10–12.

### Step 10: Continuous Alignment Correction (GpsRelocalizer) — Cancelled 2026-11-10 (GPS removed)
- [ ] 10.1 **Position drift correction**: While GPS accuracy is below `inMotionMaxAccuracyMeters`, compare the user's GPS position (`GPSToLocal`) with where AR places them on the map (`mapRoot.InverseTransformPoint(camera)`), horizontal distance only. Take the median of the last ~10 distinct fixes. Ignore offsets smaller than `max(2 m, accuracy)`. Otherwise slide MapRoot toward the corrected position at no more than `maxTranslateRateMetersPerSec` (default 0.3).
- [ ] 10.2 **QR grace window (replaces the TODO in `CheckInMotionDisplacement`)**: After a QR snap, pause GPS corrections for `qrGraceSeconds` (60) or `qrGraceMeters` (50 m walked), whichever ends later. After that, resume yaw correction and 10.1 position correction. Remove the permanent `IsRelocalized` skip.
- [ ] 10.3 **Alignment quality**: Expose `AlignmentQuality { Precise, Good, Approximate, Lost }`:
  - Precise = QR scan inside the grace window.
  - Good = GPS snap plus at least one accepted walking correction, with good accuracy.
  - Approximate = GPS snap only.
  - Lost = ARSession not tracking, or no GPS fix for more than 10 s.
- [ ] 10.4 **Arrival tolerance (NavigationSessionManager)**: Arrival fires when the user is on the last route segment and within `arrivalRadius`. Use 4 m by default and 6 m when alignment is Approximate. It also fires if the user has walked past the end of the last segment. Remove the duplicate arrival check in `ARRouteVisualizer`.
- **Dependencies**: Step 9.
- *Note (2026-11-11): 10.4 is not GPS-only. Its non-GPS parts are still open: arrival on the last segment within `arrivalRadius`, arrival when the user walks past the end, and removing the duplicate arrival check in `ARRouteVisualizer`. The 6 m "Approximate" radius is cancelled. Arrival is currently a plain 2.5 m check in NavigationSessionManager.*

### Step 11: Off-Route Detection & Rerouting (NavigationSessionManager)
- [ ] 11.1 **Segment search**: Search a window of 2 segments back to 5 ahead when finding the user's nearest point on the route, so the tracker can move backward. Share the same segment index with `ARRouteVisualizer` instead of computing it twice.
- [ ] 11.2 **Off-route**: *(GPS term cancelled: use a fixed distance, e.g. 8 m)* If the user is more than `max(8 m, 2 × GPS accuracy)` from the route for more than 5 s, fire an `OnOffRoute` event. The UI shows "Recalculating…".
- [ ] 11.3 **Reroute**: Run `FindNearestNode` from the current position, run A* to the same destination, then call `visualizer.DisplayRoute`. Allow at most one reroute every 10 s. If no path is found, the existing `OnNavigationFailed` message fires.
- [ ] 11.4 **Wrong direction**: If the user walks against the route direction for more than 5 s (camera movement compared with the segment direction), show "Turn around".
- **Dependencies**: Step 10.3.

### Step 12: Terrain-Following Arrows (NodeRecorder, ARRouteVisualizer, CampusMapData)
- [ ] 12.1 **New node fields**: `groundHeight` (float, default 0) and `hasGroundHeight` (bool, default false). Older maps keep loading as flat.
- [ ] 12.2 **Recording**: At each node, store `groundHeight` = camera height in MapRoot space minus `phoneHoldHeight`. This uses AR tracking for height only, never for horizontal position. It needs its own entry in DECISIONS.md.
- [ ] 12.3 **Runtime arrow height**: For each arrow within 8 m, raycast down with `ARRaycastManager` onto detected horizontal planes. Without a hit, interpolate `groundHeight` between the segment's two nodes. Without recorded heights, use the current flat height. Smooth changes in height so arrows don't pop.
- [ ] 12.4 **Stairs**: When the user is on an edge marked `isStairs`, show a stairs icon or "Stairs ahead" on the HUD.
- **Inspector (manual)**: Assign `ARRaycastManager` on ARRouteVisualizer. Set ARPlaneManager detection mode to Horizontal, and turn off plane visualizers in release builds.
- **Dependencies**: Step 9.

### Step 13: 2D Map Fallback (new MiniMapView script + UI) — Dropped 2026-11-27 (user's decision)
- *Note (2026-11-11): Step 13 needs a redesign before it is built. Without GPS there is no live position dot; the map can show the walkways, the route, the destination, and the last scanned QR sign (or the AR-tracked position after a scan).*
- [ ] 13.1 **Map panel** (uGUI with a custom line-drawing component, no new packages):
  - Draw all walkway edges, the active route, the destination pin, the user's GPS dot with an accuracy circle, and a heading cone.
  - Draw straight from lat/lon and the graph, so the map doesn't depend on AR alignment.
  - Support pan, pinch zoom, and a "Center on me" button.
- [ ] 13.2 **Map mode without a QR scan; AR arrows unlock after a scan**:
  - AR arrows require a QR scan (in place since 2026-11-03: `NavigationSessionManager.StartNavigation` refuses to start on the phone without one). GPS alone is too coarse for AR arrows.
  - Without a scan, a route can still be started in the 2D map (13.1) with the GPS dot, showing "Scan a QR sign to turn on AR arrows" (ideally with the nearest sign marked). `NavigationSessionManager` then allows a map-only route.
  - After a QR scan, AR arrows turn on automatically.
  - Add a map/AR toggle button to `ActiveNavPanel`.
  - When ARCore restarts after an interruption (e.g. a phone call), the AR alignment is gone: switch to the map automatically and show "AR paused. Scan a QR sign to turn arrows back on."
  - When alignment is `Lost`, or tracking has been limited for more than 5 s, offer the map: "AR unstable. Switch to map?".
- [ ] 13.3 *(Stretch)* **Background image**: A bundled campus image placed using the lat/lon of two of its corners.
- **Inspector (manual)**: Create the map panel under `[UI]` and wire the toggle button.
- **Dependencies**: Step 10.3.

### Step 14: Destination Directory (CampusLocationDatabase, UserNavigationUi)
- [x] 14.1 **Directory fields in `CampusLocationDatabase` (not the map file)**: `LocationInfo` gains `nodeId` (optional exact link to a map node), `category`, `building`, `floor`, `room`, `aliases` (comma-separated, e.g. "OSA, Student Affairs"). Defaults are empty. Categories: **Admin Office**, **College**, **Student Services**, **Facility**. Lookup by `nodeId` first, then by name. `campus_map.json` is unchanged. *(Done. Categories changed 2026-11-07 to Academic, Offices, Facilities (shown as All | Academic | Offices | Facilities); stored enum values kept)*
- [x] 14.2 **Data entry**: Office details are typed in the Unity Inspector on the Location Database asset, not on the phone. No admin UI changes.
- [x] 14.3 **Search panel**: A search box that filters by label, aliases and building, plus category tabs and a scrollable results list. This replaces the dropdown.
- [x] 14.4 **Arrival card**: For example, "You've reached the Administration Building entrance. Registrar: 2nd floor, Room 201." **Navigation ends at the building entrance. Floor and room are shown as text only. No indoor or floor-to-floor routing.**
- **Inspector (manual)**: Search box, category tabs and results list in `SearchPanel`, and the arrival card panel.
- **Dependencies**: None.

### Step 15: Tracking Loss & Power
- [x] 15.1 **Tracking loss**: When ARCore tracking is Limited or None for more than 2 s, hide the arrows and show "Move slowly and point at the ground". If it doesn't recover within 10 s, offer the 2D map. *(Done 2026-11-11, Option 1: tracking reset interrupts navigation and it resumes after a QR re-scan; movement hint shown. The 2D map offer waits for Step 13. Needs a device test)*
- [x] 15.2 **Power**: During navigation, set `Application.targetFrameRate = 30` and `Screen.sleepTimeout = NeverSleep`, then restore both when navigation ends. Show a warning when the battery is below 15% (`SystemInfo.batteryLevel`). *(Done 2026-11-11: screen stays on during navigation, recording and Edit Map; low-battery warning. targetFrameRate not set: AR Session Match Frame Rate already caps it. Needs a device test)*
- **Dependencies**: Step 13 (for the map offer).

### Step 16: Phase 3 Documentation
- [ ] 16.1 **DECISIONS.md**: Position drift correction and the QR grace window, recording ground height from AR tracking, the map fallback, navigation ending at building entrances (floor/room as text, no indoor routing), office categories, and the acceptance criteria.
- [ ] 16.2 **PLAN.md / PROGRESS.md**: Tick the Phase 1 and 2 items that are already in the code, and log the walk-test results. *(Ticking done 2026-11-11; walk-test results still to be logged after Step 9.)*

**Suggested order**: 9 → 10 → 11 → 13 → 14 → 12 → 15 → 16 (move 12 earlier if the pilot walk shows floating arrows on slopes).

---

## Mapping Table (Phase 3)

| Gap | Step(s) |
| :--- | :--- |
| No field data or pass criteria | 9 |
| Compass unreliable with phone upright | 9.4 |
| Position drift never corrected | 10.1 |
| GPS correction disabled after a QR scan | 10.2 |
| Arrival too early / never | 10.4 |
| No off-route / reroute | 11 |
| Arrows float or sink on slopes | 12 |
| No fallback when AR fails | 13, 15.1 |
| Dropdown doesn't scale, no floor/room info | 14 |
| Battery / screen sleep | 15.2 |

---

## Verification & Testing (Phase 3)
- [ ] **Pilot route**: Meets the 9.3 criteria (check with the telemetry CSV).
- [ ] **Drift**: A 300 m walk with no QR scans keeps arrows within 3 m of the walkway at the far end. *(Now tests AR tracking alone, since there is no GPS correction; result decides QR sign spacing)*
- [ ] **QR grace**: *(Cancelled 2026-11-10: GPS/compass removed)* After a QR scan, no GPS correction happens for 60 s or 50 m, then corrections resume.
- [ ] **Off-route**: Deliberately take a wrong turn. "Recalculating" appears within about 10 s, and the new route starts from your position.
- [ ] **Slope**: On a sloped path or near stairs, arrows sit on the ground within about 0.3 m.
- [ ] **Map fallback**: Cover the camera. Arrows hide and the map is offered. *(No GPS dot since 2026-11-10)*
- [ ] **Search**: Searching an alias ("OSA") finds the right office, and the arrival card shows floor and room.
- [ ] **Power**: Battery drop over a 20-minute navigation walk is recorded, and the screen doesn't sleep mid-route.
