# Campus AR Navigation — Architectural Decision Records (ADR)

This file logs key architectural decisions, rationale ("Why"), and constraints. It prevents future development sessions from reopening settled questions or reversing critical patterns.

---

### 2026-03-31: Wall-Mounted Marker Orientation via Projected Normal
- **Decision:** Marker horizontal heading must be derived from the outward surface normal (`transform.up` in ARFoundation ARTrackedImage) projected onto the horizontal plane (`Vector3.ProjectOnPlane(up, Vector3.up)`). Recorded anchors store this heading and position in `MapRoot` local space; runtime detection computes it in world space.
- **Why:** In AR Foundation, `transform.up` points perpendicular to and out of the image surface. When a marker is mounted vertically on a wall or kiosk, its local up-vector is horizontal in world space. Evaluating `eulerAngles.y` directly produces large errors or 180° flips depending on minor roll or pitch tilts. Projecting the outward normal onto the horizontal plane provides an unambiguous, robust compass heading for the wall.
- **Flat Marker Fallback:** If the marker is mounted horizontally (ceiling/floor) such that the projected normal has near-zero magnitude, the system falls back to projecting the image's top edge (`transform.forward`) onto the horizontal plane and logs a warning.

---

### 2026-03-31: Multi-Frame Accumulation and Quality Gating — Superseded (see 2026-11-27 "QR Scan Gates and Rolling Window")
- **Decision:** QR anchor detections are quality-gated by:
  1. `TrackingState.Tracking` only (no `Limited` or `None`).
  2. Maximum camera distance ($\le 4.0\text{m}$).
  3. Maximum viewing incidence angle ($\le 60^\circ$ between the marker's outward normal and the marker-to-camera vector).
  4. Multi-frame accumulation over $0.75\text{s}$ (minimum 8 frames) using position averaging and circular-mean/variance of heading.
- **Why:** Single-frame camera estimates at extreme viewing angles or distances exhibit significant depth and orientation noise. Requiring a brief stable viewing window eliminates false snaps and single-frame visual pops.

---

### 2026-03-31: Smoothed Re-scans and Horizontal Discrepancy Gate
- **Decision:** The first anchor scan of a session applies an instant snap to `[MapRoot]`. All subsequent re-scans apply a smooth 0.5s interpolation (`Vector3.Lerp` / `Quaternion.Slerp`). If a re-scan introduces a discrepancy $> 10\text{m}$ horizontally (measured by comparing where the map expects that anchor vs where it was physically seen) or $> 30^\circ$ yaw, the snap is blocked and requires user confirmation.
- **Why:** A walking user scanning an intermediate checkpoint should experience a gentle drift correction rather than an abrupt visual jolt. Furthermore, if a marker is misidentified or tracked with severe multipath reflection, the discrepancy gate prevents teleporting the entire campus map away from the user. Measuring distance at the anchor rather than the `MapRoot` origin ensures that markers hundreds of meters from the campus origin do not trigger false positive translation warnings on minor yaw corrections.

---

### 2026-03-31: Hybrid Node Distance Calculation
- **Status:** Superseded 2026-11-26 by "Switch to a 3D Campus Model + NavMesh": there is no recorded node graph or on-site recording any more.
- **Status:** Superseded by the 2026-11-04 AR-tracked node recording decision. `CalculateNodeDistance` now returns horizontal distance in MapRoot-local space.
- **Decision:** Distance between nodes must be calculated via `CampusMapData.CalculateNodeDistance(a, b)` which checks if valid non-zero GPS coordinates exist. If coordinates are `0.0` (in-Editor simulation or indoor AR), it falls back to 3D Euclidean distance in `MapRoot` local space (`Vector3.Distance`).
- **Why:** When nodes had `lat: 0.0, lon: 0.0`, GPS distance returned `0.0m` regardless of physical separation. This caused phantom shortcut edges directly between distant nodes (e.g. Point C to Entrance with distance 0), completely breaking A* pathfinding routes.
- **Rule:** Never use pure `CalculateDistanceMeters(lat1, lon1, lat2, lon2)` without verifying that both nodes contain valid, non-zero coordinates.

---

### 2026-03-31: Session Resumption Without Redundant Start Points — Superseded
- **Status:** Superseded by the 2026-10-25 explicit recording endpoint confirmation decision.
- **Decision:** When resuming recording on an existing map within $3.5\text{m}$ of an existing node (e.g., Point B), `NodeRecorder` sets `lastRecordedNode = nearestNode` directly instead of instantiating a duplicate node labeled "Start Point".
- **Why:** Creating a new "Start Point" at the exact same coordinates as an existing destination caused duplicate zero-distance nodes, split graphs into disconnected segments, and caused A* to report "No path found".

---

### 2026-03-31: MapRoot as the Single Reference Transform
- **Decision:** All virtual navigation assets (nodes, lines, chevrons, destination pins) must be parented under `[MapRoot]`. Coordinates in `campus_map.json` are stored in `MapRoot` local space.
- **Why:** ARCore's internal coordinate origin starts wherever the camera boots up. By translating and rotating the single `[MapRoot]` transform, all campus AR assets instantly snap and align to the physical world without modifying individual waypoint transforms.

---

### 2026-03-30: Two-Tier Hybrid Positioning Architecture — Superseded
- **Status:** Superseded by 2026-11-10 GPS and Compass Removed (QR-only positioning). Earlier status: Partly superseded by the 2026-11-04 AR-tracked node recording decision and the 2026-11-07 no-GPS-wait recording decision. GPS is no longer the ground truth for node positions; it is still used at runtime for coarse alignment (GPS + compass snap, yaw correction), but not for aligning a recording session.
- **Decision:** Latitude/Longitude with Equirectangular (ENU) projection is the global ground truth across the 2km campus. ARCore Visual-Inertial Odometry (VIO) handles local frame-to-frame smooth rendering of the nearest 10–15m of path.
- **Why:** Pure VIO accumulates significant rotational and translational drift over a 2km outdoor campus with few high-contrast trackables. Pure GPS jitters by 3–8m frame-to-frame, which would cause AR arrows to shake and jump. The hybrid approach gives global geometric stability with smooth local visual tracking.

---

### 2026-03-30: Multi-Sample Averaging for Destinations & Anchors — Superseded
- **Status:** Superseded by the 2026-10-25 median GPS sampling decision.
- **Decision:** When recording landmarks/offices, the admin stops for 4 seconds while the app samples GPS fixes, discards fixes with `accuracy > 10m`, and computes the average.
- **Why:** Single-frame GPS fixes can be heavily skewed by multipath reflections near building walls. Averaging over several seconds filters high-frequency noise and stabilizes entrance coordinates.

---

### 2026-03-30: QR Anchors as Ground-Truth Resets
- **Decision:** Physical QR code signs stationed at building portals and campus gates act as instant centimeter-level calibration anchors for `[MapRoot]`.
- **Why:** Provides an instant fix on app startup (bypassing the 30–60s offline GPS cold-start delay) and resets accumulated VIO drift when entering buildings where GPS signals degrade.

---

---

### 2026-04-01: Anchor-Spur Pattern for QR Calibration
- **Status:** Superseded 2026-11-26: QR signs are no longer graph nodes; they are only used for alignment and are never part of a NavMesh route.
- **Decision:** QR Anchor nodes must be recorded as "spur" nodes that connect to the nearest non-anchor (walkway) node. A* pathfinding must never route users through a QR Anchor node.
- **Why:** Calibration markers are often off the main walking path (e.g., mounted on a building pillar). Routing the user directly onto the physical sign causes navigation confusion and redundant turns. The spur pattern allows the map to snap to the anchor's ground truth while keeping the navigation route on the actual sidewalk.

---

### 2026-04-01: GPS Yaw Stability chord-based Rejection — Superseded
- **Status:** Superseded by 2026-11-10 GPS and Compass Removed (GpsRelocalizer deleted).
- **Decision:** In-motion yaw corrections from GPS are rejected if the maximum perpendicular distance from any intermediate camera position to the start-end chord exceeds 15% of the chord length, or if VIO distance vs. GPS distance differs by > 30%.
- **Why:** Drift damping requires the user to walk in a roughly straight line to determine a reliable heading. If the user turns or weaves during the 15m movement window, the calculated bearing is invalid. The chord rejection ensures only stable walking windows contribute to yaw alignment.

---

---

### 2026-04-01: Map Deletion and Bundled Fallback — Superseded
- **Status:** Superseded by the 2026-10-25 immediate bundled map reload decision.
- **Decision:** The "Clear Map" function in the Admin UI deletes the user's persistent data file. On the next application restart, the system automatically falls back to the read-only bundled map stored in `StreamingAssets`.
- **Why:** To ensure the app is never in a broken state without a map. If an admin makes a mistake during survey, deleting the save allows them to revert to the factory-shipped campus map immediately.

---

### 2026-10-25: Explicit Recording Endpoint Confirmation
- **Status:** Superseded 2026-11-26 by "Switch to a 3D Campus Model + NavMesh": there is no recorded node graph or on-site recording any more.
- **Decision:** Silent 3.5m node reuse is removed. `StartRecording(startNodeId)` and `StopAndSaveRecording(endNodeId)` use explicit node IDs selected through admin confirmation dialogs.
- **Why:** Admins choose whether to reuse an existing node or create a new point, avoiding unintended graph connections.
- **Supersedes:** 2026-03-31 Session Resumption Without Redundant Start Points.

---

### 2026-10-25: Median GPS Sampling for Destinations and Anchors — Superseded
- **Status:** Superseded by the 2026-11-07 instant landmark decision. With an AR camera, Mark Destination and Mark Destination at Anchor save instantly at the AR-tracked position with the current GPS reading as metadata; the median GPS window runs only as a fallback when no AR camera exists.
- **Decision:** The destination/anchor-position sampling workflow uses a median over a 20–30 s window (25 s default) and requires at least 10 distinct GPS fixes, identified by `LastFixTimestamp`. Insufficient data aborts recording. This replaces the former 4 s averaging policy.
- **Scope:** `MarkDestination` and `MarkDestinationAtAnchor` use this GPS sampling workflow. `RecordQRAnchor` stores the tracked image pose and heading in MapRoot-local space.
- **Why:** Distinct fixes and a longer median window reduce the influence of GPS outliers near buildings.
- **Supersedes:** 2026-03-30 Multi-Sample Averaging for Destinations & Anchors.

---

### 2026-10-25: Immediate Bundled Map Reload and Editor Save Behavior
- **Status:** Updated 2026-11-26: the bundled map now comes only from Export Markers in the Editor. The Admin button is now "Undo Phone Fixes" and deletes only the phone's saved map (it never empties the bundled map, also in the Editor). `MapDataManager.DeleteSavedMap` still has the old Editor behaviour but nothing in the Admin UI calls it.
- **Decision:** Clear Map (`DeleteSavedMap`) deletes the persistent map file and immediately reloads the bundled map. No application restart is required. In the Editor, saves also overwrite the map in `StreamingAssets`.
- **Why:** Clearing a save restores the bundled map immediately. Editor saves also change the bundled baseline, so clearing persistent data does not recover an earlier bundled version.
- **Supersedes:** 2026-04-01 Map Deletion and Bundled Fallback.

---

### 2026-10-25: Destination Helper at an Anchor
- **Status:** Superseded 2026-11-26 by "Switch to a 3D Campus Model + NavMesh": there is no recorded node graph or on-site recording any more.
- **Status:** Updated by the 2026-11-04 AR-tracked node recording decision: the destination is placed at the AR-tracked position, not the averaged GPS position.
- **Decision:** `MarkDestinationAtAnchor(anchorId, label)` creates a Destination at the user's averaged GPS position, using the median sampling workflow. It links the destination to the specified anchor and to the nearest non-anchor walkway node so A* can reach it without routing through the anchor.
- **Why:** QR anchors remain calibration spurs while destinations remain reachable from the walkway graph.

---

### 2026-11-04: AR-Tracked Node Recording (GPS as Metadata)
- **Status:** Superseded 2026-11-26 by "Switch to a 3D Campus Model + NavMesh": there is no recorded node graph or on-site recording any more.
- **Decision:** `NodeRecorder` places every node (breadcrumbs, destinations, junctions) at the ground point under the AR camera, in MapRoot-local space. GPS lat/lon is stored on each node as metadata only. GPS-to-local conversion is used only when no AR camera exists, with a warning. Maps recorded this way are `mapVersion` 2.x (`AR_RECORDED_MAP_VERSION`); 1.x maps placed walkway nodes from GPS and should be re-recorded.
- **Why:** AR tracking is centimetre-level over the short distances between nodes, while phone GPS has metres of error near buildings and trees, which bent paths and cut corners.
- **Supersedes:** 2026-03-31 Hybrid Node Distance Calculation; partly supersedes 2026-03-30 Two-Tier Hybrid Positioning and 2026-10-25 Median GPS Sampling.

---

### 2026-11-04: Auto-Join Recording Sections and Closer Breadcrumb Spacing
- **Status:** Superseded 2026-11-26 by "Switch to a 3D Campus Model + NavMesh": there is no recorded node graph or on-site recording any more.
- **Decision:** When a recording session starts without a chosen resume node, its first node auto-joins the nearest existing path node within `autoJoinRadius` (5 m default); beyond that the admin is warned that the section is not connected. Breadcrumbs auto-drop every `nodeDropInterval` (3 m default) of AR-tracked walking.
- **Why:** Prevents disconnected "island" sections that A* cannot reach, and closer spacing keeps routes from skipping corners.

---

### 2026-11-04: Navigation Ends at the Building Entrance
- **Decision:** Routes end at the destination building's entrance. The floor and room of the office are shown as text. There is no indoor routing.
- **Why:** The system targets outdoor campus walkways; indoor positioning and floor plans are out of scope.

---

### 2026-11-07: Fresh Map Recording Starts Without a GPS Wait; Appending Requires a QR Scan
- **Status:** Superseded 2026-11-26 by "Switch to a 3D Campus Model + NavMesh": there is no recorded node graph or on-site recording any more.
- **Status:** GPS parts superseded by 2026-11-10 GPS and Compass Removed. Still in force: a fresh map starts immediately, and appending requires a QR scan (now in the Editor too).
- **Decision:** A fresh map starts recording immediately. Its GPS origin is taken from the current GPS reading at any accuracy, or left empty (`originLatitude == 0`) if the phone has no fix yet, and is metadata only. The MapRoot start pose still uses the current compass heading. On the phone, adding to an existing map requires a QR scan (`QRAnchorRelocalizer.IsRelocalized`); a GPS-only snap is no longer accepted as alignment for recording (the Editor still accepts it for testing). AR-recorded maps (2.x) may be appended to without a GPS origin; legacy 1.x maps still require one. `GpsRelocalizer` does not move MapRoot (no GPS snap, no in-motion yaw correction) while `NodeRecorder.IsRecording`, because nodes are stored in MapRoot-local space and a mid-walk rotation would bend the recorded path.
- **Why:** The app is used outdoors only, and on the phone navigation already requires a QR scan, after which GPS corrections are off. The 60 s wait for a 10 m GPS fix gave almost no benefit and blocked recording under trees and near buildings. A GPS-only alignment can be 5–15 m off, so a section appended that way would not line up with the existing AR-recorded path.
- **Supersedes:** The fresh-map GPS bootstrap wait and the "no GPS origin" append guard (PLAN.md Steps 5.1–5.2); partly supersedes 2026-03-30 Two-Tier Hybrid Positioning (GPS + compass snap is no longer used to align recording sessions).

---

### 2026-11-07: Landmarks Are Saved Instantly (No GPS Averaging)
- **Status:** Superseded 2026-11-26 by "Switch to a 3D Campus Model + NavMesh": there is no recorded node graph or on-site recording any more.
- **Status:** GPS parts superseded by 2026-11-10 GPS and Compass Removed (no GPS metadata is stored; the averaging fallback was deleted).
- **Decision:** `MarkDestination` and `MarkDestinationAtAnchor` save the node immediately at the AR-tracked ground point under the camera, storing the current GPS reading as metadata. The 25 s median GPS window (`SampleAndRecordRoutine`) runs only when no AR camera is available.
- **Why:** Since 2026-11-04 the node position comes from AR tracking, so the averaging only refined unused lat/lon metadata while the admin stood still for 25 s at every entrance.
- **Supersedes:** 2026-10-25 Median GPS Sampling for Destinations and Anchors (except as the no-AR-camera fallback).

---

### 2026-11-10: GPS and Compass Removed (QR-Only Positioning)
- **Decision:** The app no longer uses GPS or the compass. `GpsRelocalizer` and `AndroidSensorManager` are deleted, so the app no longer requests location permission. Position and direction come only from QR anchors (precise alignment of MapRoot) plus AR tracking (ARCore) between scans. A fresh map's frame starts at the ground under the camera, with +Z along the camera's facing direction at Start; anchors recorded in that session can be recorded before any QR scan. Appending to a map, Edit Map, and navigation all require a QR scan, in the Editor too. `NodeRecorder.PhoneHoldHeight` is the single phone-height setting. Node and map lat/lon/origin fields stay in `CampusMapData` only so older map files still load; nothing reads or writes them. The GPS debug panel and the GPS columns/events in the telemetry CSV were removed.
- **Why:** Field tests showed GPS and compass made paths and arrows messy. Phone GPS is often 5–15 m off on campus (buildings, trees, terrain) and phone compasses are typically 5–10° off (more near metal and buildings), while AR arrows on a walkway need about 1 m and a few degrees. Navigation already required a QR scan, after which GPS corrections were off, so GPS added risk without benefit.
- **Trade-off:** Without GPS the app cannot show any position before the first QR scan, and AR tracking drifts between scans. Mitigation: place QR signs at main junctions and about every 100–150 m on long walkways; users can re-scan any sign they pass.
- **Supersedes:** 2026-03-30 Two-Tier Hybrid Positioning; 2026-04-01 GPS Yaw Stability; the GPS parts of 2026-11-04, 2026-11-07 (both entries) and 2026-10-25 Median GPS Sampling. PLAN.md GPS/compass items are cancelled.
- **Manuscript:** Not yet updated. Sections that still describe GPS/compass as part of the system: Rapid Prototyping (Planning; Node Mapping), Scope and Delimitation, Information Requirements (node info; QR code reference info), System Architecture (AR Tracking Module; GPS and Compass Module; Figure 8), Conclusions.

---

### 2026-11-10: On-Device Map Editing (Edit Map) and Undo Last Dot
- **Status:** Superseded 2026-11-26 by "Switch to a 3D Campus Model + NavMesh": there is no recorded node graph or on-site recording any more.
- **Decision:** Admins can fix recorded paths on the phone. While recording, the dots show on the ground (newest yellow) and **Undo Last Dot** removes the newest dot of the session and pauses breadcrumbs until **Resume** (it cannot undo the session's start point, earlier sessions, or anything before a Link Junction / Join Path). **Edit Map** (after a QR scan; not while recording) shows nearby dots within 40 m as plain unlit spheres (grey path, green landmark, blue QR anchor, yellow selected) joined by lines. Tap a dot to select it, then: **Move here** (to the ground under the phone), **Delete** (middle dot: neighbours are re-joined; end dot: removed; landmark: asks first; junctions, dots with a QR anchor attached, and QR anchors: blocked), or **Nudge** (drag the dot, or arrow buttons at 10 cm per tap relative to the camera direction), limited to a 1.5 m ring around where the dot was when selected, with dragging refused beyond 8 m. Edge distances are recalculated after every change. **Undo** steps back one change (a burst of nudges on one dot is one step); **Save** writes the map and rebuilds routing; **Cancel** (or reopening Admin) discards all unsaved edits. MapRoot is not moved by anything else while editing.
- **Why:** Re-recording a whole section to fix one bad dot was slow. Walking to the right spot (Move here) is the most accurate fix; dragging alone is imprecise outdoors on a small screen, so it is limited to small corrections. Editing is only allowed after a QR scan so the dots are shown where the map really is.
- **Constraint:** Edit only near a QR sign that was just scanned; farther away, AR drift makes correct dots look wrong. Markers deliberately do not use XR template prefabs (their affordance components repaint them and add interaction).

---

### 2026-11-11: Navigation Needs a QR Scan in the Editor Too (Editor Shortcut Removed)
- **Decision:** `NavigationSessionManager.StartNavigation` no longer has an Editor-only auto-alignment that lined MapRoot up with the first path segment without a scan. The QR-scan requirement now applies everywhere; in the Editor, use the QR Debug Menu's Simulate Scan.
- **Why:** Testing is done live on the phone, and the Editor shortcut hid behaviour that differs from the device. Matches the 2026-11-10 decision text.

---

### 2026-11-11: Tracking Loss Resumes After a QR Re-Scan; Screen Stays On (PLAN Step 15)
- **Decision (15.1):** When the AR session resets (Tracking → Initializing, or the app returns from the background), `QRAnchorRelocalizer` calls `NavigationSessionManager.InterruptNavigation()` instead of `StopNavigation()`. Navigation still stops and the arrows are cleared (the alignment is no longer trusted), but the destination is remembered. The UI opens the scanner with "AR tracking was lost. Scan a nearby QR sign to continue to <destination>." The next accepted QR scan restarts navigation to the same destination. Cancel on the scan screen forgets it. While navigating, if ARCore reports excessive motion, too few features or too little light for more than 1 s, the status text shows "Move slowly and keep the camera pointed at the path."
- **Rejected option:** a grace period that hides the arrows and keeps the old alignment if tracking returns within a few seconds. ARCore may recover slightly off, which would put arrows in the wrong place, so a re-scan is always required.
- **Decision (15.2):** New static helper `ScreenAwake` keeps the screen on while navigating, recording, or in Edit Map, and restores the phone's setting when all are done. Navigation start shows a one-time warning when the battery is below 15% and not charging. Frame rate is not changed: the AR Session's Match Frame Rate is already on, so the app runs at the camera rate.
- **Not included:** the 2D map offer (Step 13 does not exist yet).

---

### 2026-11-25: Destination List Shows Offices; Each Routes to Its Building's Entrance Landmark
- **Decision:** The destination list now has two kinds of rows. (1) Every recorded landmark (a building entrance), under its own name. (2) Every Location Database entry with an entrance link (**Entrance Landmark**, the exact name of a recorded landmark, or **Node ID**, which wins if both are set), under the office's own name. Several offices can share one entrance. Tapping an office routes to its entrance landmark; the banner, "You've arrived!", the arrival card ("You've reached the <building> entrance" plus office, floor, room and hours) and resume after a tracking loss all use the picked office. An entry named like its own landmark is that landmark's details, not a second row. A landmark row only takes details from entries without an entrance link (exact name, then partial name), so an office's hours never show on its building's row. An entry whose link matches no recorded landmark is left out and logged as a warning. Navigation still ends at the building entrance; floor and room stay text only.
- **Why:** Freshmen and visitors search for the office they need, not the building. Recording one landmark per entrance keeps the map clean instead of placing several landmarks at the same door, and office changes are edited in the database without re-recording.
- **Changed:** `Node ID` on a Location Database entry used to attach that entry's details to the landmark's row; it now makes the entry its own office row (unless its name equals the landmark's). No existing entry used it.

---

### 2026-11-26: Switch to a 3D Campus Model + NavMesh Live Path (QR Codes for Alignment)
- **Decision:** Stop recording walkways on foot. The campus becomes a simple 3D model built in Unity from an OpenStreetMap export (`Assets/Data/MapSource/BSU_map.osm`): buildings as solid blocks from their real outlines (default 4 m tall), roads and footpaths as flat strips, one ground plane. The model lives under MapRoot (x = east, z = north, metres). Only the BSU side of Halsema Highway is kept; non-school and outside buildings were removed and official BSU names added (full name plus short form, following map.bsu.edu.ph). The approved list is `Assets/Data/MapSource/bsu_campus_selection.json`. **Correction (later on 2026-11-26):** some walkways (the inner covered catwalk, the Library walkway, the CIS parking) and some names were taken from Google Maps imagery and labels; see "Google Maps Imagery Used for Some Walkways" below. Planned at the time: Unity NavMesh baked on the model; the route is recalculated about twice a second from where the user stands, so it follows them if they leave the walkway; invisible building walls hide arrows behind buildings; QR signs are placed in the model on their walls and scanning one aligns the model (position + heading) as before. Navigation still ends at the building entrance; floor and room stay text only. Everything stays offline.
- **Why:** Recording every walkway on foot was slow, each recording carried its own drift, many possible routes made full coverage hard, and editing needed a QR scan on site. A model traced from map data has no recording drift, routes around obstacles automatically, and lets the user walk any way while the path follows.
- **Status (end of 2026-11-26):** Done in code. The node graph, A* routing and Admin path recording were removed (backup zip + branch `backup/2026-11-26-before-navmesh`). The route is re-planned every frame, not twice a second. Hiding arrows behind buildings is still to do. CLAUDE.md, AGENTS.md, PLAN.md and PROGRESS.md were updated; the manuscript is not yet updated.
- **Known limits:** Building outlines from OpenStreetMap can be 1 to 5 m off; entrances, tree patches, fences, slopes and stairs are not in the data and are added by hand after a site check. Courtyard buildings are imported as solid blocks. Data (c) OpenStreetMap contributors (ODbL): the app must credit them.

---

### 2026-11-26: NavMesh Routing Settings (Pure Shortest, Straightened, Live)
- **Decision:** All NavMesh areas cost 1, so the route is the shortest walkable one; it may cross grass where that is allowed. The importer no longer splits Grass/Path areas or adds centre lanes by default (toggles kept, off). `NavMeshRoutePlanner` takes Unity's NavMesh path and removes corners where a straight line is clear (NavMesh raycast, 0.25 m end tolerance because corners sit on the walkable edge). `NavigationSessionManager` re-plans every frame from the camera and keeps the current route unless the user is 3 m off it, a new one is 1 m shorter, or the next corner can't be seen.
- **Why:** The user wants straight lines that bend only at obstacles and no flicker. Different area costs and centre lanes cut the NavMesh into long thin triangles; Unity's search then picked a chain of triangles along the lanes, which straightening cannot fix. Lanes were only needed against edge-flipping, which the hysteresis now handles.
- **Trade-off:** NavMesh paths are close to shortest but not guaranteed; a rare bend may remain. A smarter planner (visibility graph) is the fallback if field tests show it matters.

---

### 2026-11-26: Path Editor, Blocked Areas and Ground Outline
- **Decision:** Walkways and areas are fixed in the Editor, not on the phone: Tools > Campus Nav > Path Editor edits `bsu_campus_selection.json` (draw walkways, paved areas, blocked areas and the ground outline; edit OSM paths; drag, add and remove points) and re-imports. Blocked areas (e.g. flower beds) are Not Walkable via a 0.5 m invisible block, drawn as a flat red mark so arrows behind them stay visible. The ground outline cuts off land: anything completely outside it is left out of the model and the NavMesh.
- **Why:** OSM data is incomplete (catwalks, parking, flower beds) and the Rect tool edits were lost on every import because the importer rebuilds the model.

---

### 2026-11-26: Google Maps Imagery Used for Some Walkways
- **Decision (recorded as fact):** The inner covered catwalk, the Library walkway, the CIS parking and some building names were placed by tracing Google Maps imagery and reading its labels, at the user's request, to match the real campus.
- **Concern:** Google Maps' terms do not allow deriving map data from its imagery. Before release, re-trace these from an allowed source (site measurements, own photos, OSM edits by the team, or BSU's own map) or get permission. OSM data needs the credit "© OpenStreetMap contributors" in the app.
- **Update 2026-11-27:** the user decided not to re-trace these walkways and not to add the in-app credit (see "Items Dropped" below). The concern above still applies if the app is published.

---

### 2026-11-26: Several Entrances per Building
- **Decision:** Entrance markers with the same label (case-insensitive) are one destination. Each door is still its own Destination node in `campus_map.json` (no new fields). The destination list shows the building once; navigation plans to every door at start and every 0.5 s, routes to the shortest, and switches doors only when another is more than 1 m shorter. Arriving at any door counts.
- **Why:** Many buildings can be entered from several sides; one fixed door made routes long.

---

### 2026-11-26: Admin Tools Replace On-Site Recording
- **Decision:** The Admin panel (logo hold + PIN, unchanged) now has: QR Sign Check (measure a sign against the aligned map, realign, log), X-ray View (see-through model + entrance/sign dots), Walk Test Log (CSV every second + notes, also in normal builds), Fix Marker on Site (set an entrance where you stand, or save a sign's measured position while aligned with a different sign) and Arrow Height. Tools draw a card at the bottom of the screen; scans run in measure-only mode (`QRAnchorRelocalizer.MeasureOnly`) so they don't move the map. Fixes are saved on the phone and in `marker_fixes.json`; Tools > Campus Nav > Markers > Import Marker Fixes from Phone moves the scene markers, then Export Markers puts them in the next APK. The old recording buttons are hidden at runtime; `NodeRecorder` and `NodeEditor` were emptied and are to be deleted.
- **Why:** With the model approach the admin's job on site is to check and correct alignment and markers, not to record paths. Fixes must flow back to the Editor, because a newer APK's bundled map replaces the phone's saved map.

---

### 2026-11-26: Arrow Height Follows the Real Floor (Option C) — Superseded (see 2026-11-27 "Arrow Height From the Camera")
- **Decision:** Arrows sit on the floor ARCore detects straight below the phone (horizontal planes, smoothed), else on the model's ground (MapRoot y = 0) after about 2 s without a floor, plus a manual offset (−0.5 to +0.5 m) set in Admin > Arrow Height and saved on the phone. A detected floor more than 1.5 m from the model's ground is ignored. Needs AR Plane Manager on (Detection Mode Horizontal).
- **Why:** The model is flat but the campus isn't (e.g. the raised catwalk); the user chose both sources plus a slider.
- **Limit:** the floor under the user is used for all visible arrows, so arrows far ahead on a different level may float or sink until the user gets there.

---

### 2026-11-27: QR Scan Gates and Rolling Window
- **Decision:** A sign is read only from 0.3 to 1.0 m, at most 15 degrees from straight on, with the whole sign inside the scan frame and the phone turning slowly; the scan card tells the user what to fix (closer, step back, step left/right, level, face straight, turn slowly). Readings are kept in a rolling 0.8 s window (at least 10); the map snaps as soon as the window agrees within 4 cm and 5 degrees. A frame that fails a gate is skipped; the scan restarts only after 0.4 s without readings. The scene values were reset by renaming the fields (`scanMaxAngleFromStraight`, `scanWindowSeconds`, `scanWindowMinSamples`).
- **Why:** Scans from a bad angle turned the whole map, and users don't know that. Requiring a straight-on scan fixes the cause; the rolling window keeps it quick (the old fixed 1.5 s hold restarted on every bad frame).
- **Trade-off:** fewer readings per scan; if far routes drift after field tests, raise Scan Window Seconds to 1.0.

---

### 2026-11-27: Arrival Requires a New QR Scan
- **Decision:** On arrival the app shows the arrival card over the Start screen and drops the alignment; the next trip starts with a QR scan.
- **Why:** After arriving, users lower the phone and go about their business, so tracking is likely lost; a fresh scan is safer than reusing a stale alignment.

---

### 2026-11-27: Arrow Height From the Camera
- **Decision:** Expected floor = camera height minus Phone Hold Height. The lowest AR plane within 0.4 m of that floor is used when seen; otherwise the camera estimate (followed at most 0.5 m/s, frozen while the phone points down more than 55 degrees). The estimate restarts when MapRoot moves. The model's ground is not used. A user offset (-0.5 to +0.5 m, saved on the phone) is set with the slider on the navigation screen or in Admin. `ArrowHeightProvider` is a scene object so Phone Hold Height is set in the Inspector (1.85 m, matching the user's field preference of -50 cm at 1.35 m).
- **Why:** The model is flat while the campus isn't, and the first plane hit could be a bag or bench top. Following the camera works on platforms and ramps at once.
- **Limit:** users who hold the phone much higher or lower need the slider.

---

### 2026-11-27: Model Hidden in the Build (Occlusion)
- **Decision:** `CampusModelVisibility` gives buildings a depth-only occlusion material (arrows behind them are hidden) and turns off the other renderers (ground, paths, areas). In Editor Play mode the model stays visible.
- **Why:** Only the arrows should be seen over the camera, and arrows must not show through buildings.

---

### 2026-11-27: Campus Map Editor (One Editor Window)
- **Decision:** The Path Editor was renamed Campus Map Editor and the marker tools (Add Entrance, Add QR Sign, Snap QR Sign to Nearest Wall, Assign QR Images, Import Marker Fixes from Phone, Export Markers to Campus Map) moved into its Markers section; the Tools > Campus Nav > Markers menu was removed. The window also edits buildings (rename, delete, draw new, edit shape, move) and is disabled in Play mode. The one-time tools `CampusUIStyler` and `UnusedAssetCleanup` and the `DevelopmentOnly` component were deleted.
- **Why:** One place for all map work; the old UI builder could rebuild the outdated "Map Recorder" admin layout.

---

### 2026-11-27: Items Dropped by the User
- **Decision:** Not done, at the user's decision: the in-app OpenStreetMap credit (PLAN 22.3), the 2D map fallback (PLAN Step 13), and re-tracing the walkways taken from Google Maps imagery.
- **Note:** OpenStreetMap's ODbL licence asks for a visible credit when the app is shared, and the Google concern above remains; both matter only if the app is published.

---

### 2026-11-27: Destination-First Automatic Positioning Not Adopted (Future Work)
- **Decision:** The adviser's idea (pick a destination with no scan; the app finds the user) is not built. Offline, only GPS is automatic and it is too coarse for AR arrows; exact automatic positioning needs a visual positioning system (Immersal, Vuforia Area Targets, MultiSet: paid or online for offline use; open-source stella_vslam / ORB-SLAM3: no Unity/Android integration). Related offline work (e.g. MDPI Electronics 2025, campus sign photo + compass; Lu et al. 2021, manual start) also relies on a one-time look at a sign. Kept as a recommendation for future work.
- **Why:** Out of scope and cost for the capstone; the QR scan already positions the user once per trip.

---

### 2026-12-01: Online Trial — NSDK 4.x VPS2 Instead of QR Alignment (branch `online-wps`, test only)
- **Status:** Trial. Not adopted yet; decided after the campus field test.
- **Decision:** On the `online-wps` branch (folder `Campus_AR_Navigation_Online`), test Niantic Spatial SDK (NSDK) 4.x VPS2 for positioning instead of QR scans: coarse geoposition (GPS + compass + AR tracking, the former Lightship WPS) plus universal localization (camera images + GPS sent to the cloud; no scanned site needed). The 3D campus model + NavMesh routing stays; MapRoot would be placed from latitude/longitude. The offline QR version stays unchanged on `main` (folder `Campus_AR_Navigation`).
- **Setup:** NSDK 4.1 from `https://github.com/nianticspatial/nsdk-library-upm.git` (needs AR Foundation 6.4.2+, officially Unity 6000.3.14f1; project is on 6000.3.17f1). XR provider for Android: "Niantic Spatial NSDK + Google ARCore". Signed in with a Scaniverse account (free plan: 20,000 credits/month, blocks instead of charging when used up). Online during use; breaks the "No online services or cloud APIs" rule in CLAUDE.md for this branch only.
- **Test tool:** `Assets/Scripts/GeoTest/GeoTestController.cs` in scene `GeoTest.unity` (package `com.bsu.geotest`): shows position, accuracy, heading and VPS2 state; places poles at entrance/sign lat/lng from `campus_map.json`; times settling (coarse, ≤5 m, ≤3 m); Mark button logs the error at real entrances; CSV in `files/geotest/`. Universal localization can be toggled to compare with GPS-only.
- **Why:** The user wants navigation without QR codes or markers and without heavy 3D modelling. Reference: NAvSU (Celda et al., GitHub karlcyrus/navsu-augmented-reality-navigation-system) used Lightship WPS + GPS + Dijkstra; its author reported 3–8 m (sometimes 15–20 m) first-trip offsets, 20–40+ s settling, heat jumps and 2–4 m stuck offsets (Niantic forum, 30 Apr 2026). VPS2 adds camera-based universal localization that WPS lacked.
- **Pass criteria (to confirm with the user):** poles settle near the real entrances within an acceptable distance and time in daylight on CE → CIS; credit use stays within the free plan.
- **If it fails:** test Google ARCore Geospatial API (GPS + Street View VPS, works with AR Foundation 6) on the same walk.
- **Not done yet:** QR scripts (`QRAnchorRelocalizer` and the 10 scripts that use it, `QRDebugMenu`, `ScanningLineAnimation`, `SignListSheet`, `SignInfoDrawer`) are kept until VPS2 is wired into the real app; then they are removed and the removals reported.

---

### 2026-12-01: Routing Option A Chosen for the Online Version (not built yet)
- **Decision:** Routes will follow the walkways drawn in the Campus Map Editor (A* on a walkway graph) instead of the pure-shortest NavMesh path: snap the user onto the walkway within the GPS error; a short NavMesh connector when off it; "Head to the nearest walkway" beyond about 25 m; a bigger agent radius.
- **Why:** The pure-shortest NavMesh path hugs building corners and cuts across open ground; the user wants people kept on walkways such as the covered catwalk, and a walkway route tolerates a few metres of GPS error better.
- **Status:** Planned (PLAN Phase 5, Step 25). Until it is built, routing is unchanged (NavMesh).

---

### 2026-12-02: QR System Removed from the Online Version
- **Decision:** In `Campus_AR_Navigation_Online` (branch `online-wps`) positioning is GPS/VPS only (`GeoMapAligner` + NSDK VPS2). Everything QR was removed, at the user's request, before the first field test.
- **Removed:** scripts `QRAnchorRelocalizer`, `QRDebugMenu`, `DebugOverlay`, `ScanningLineAnimation`, `SignListSheet`, `SignInfoDrawer`, `CampusModelMarkerEditor`; Admin QR Sign Check, Scan QR to Align, scan frame and sign Adjust; Map Editor Scan QR and sign turning; Editor Add QR Sign, Snap to Wall, Assign QR Images; `NodeType.QRAnchor` and the `qrPayload` / `qrFacingEuler` / `anchorVersion` fields; `CampusLocationDatabase` sign list; the 7 QR nodes in `campus_map.json`; QR images and `CampusImageLibrary`; packages `com.unity.ai.inference`, `com.unity.multiplayer.center`, `com.unity.learn.iet-framework`.
- **Changed:** Fix Marker on Site sets an entrance from GPS/VPS (lat/lon and accuracy saved; allowed at ±8 m or better). Walk logs and the telemetry log record alignment and GPS accuracy. Export Markers writes entrances with lat/lon and the GPS origin. `CampusMapData` lat/lon and origin are now used (no longer "legacy").
- **Kept:** glTFast (arrow models are .gltf); XR Interaction Toolkit (the scene's XR Origin (AR Rig) prefab comes from its samples; remove later with a new rig). Old map files with QR nodes still load; those nodes are ignored. `CampusModelMarker` keeps a one-value `MarkerKind` so old QR sign markers in a scene are skipped with a warning instead of exported as entrances.
- **Why:** The user wants the online approach to be the only one in this project, without leftover code or libraries; the QR version is backed up (folder `Campus_AR_Navigation`, GitHub main `56097a5`, backup branch and zip).
- **Supersedes:** in this folder only, the 2026-12-01 trial note "QR scripts are kept until VPS2 is wired in", and the CLAUDE.md rule "No online services or cloud APIs" (now: NSDK VPS2 only). The offline QR version's decisions are unchanged.
- **Device test:** none yet. Pass criteria proposed in PLAN Phase 5, still to be confirmed by the user.

