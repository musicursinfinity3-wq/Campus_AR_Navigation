# Campus AR Navigation — Architectural Decision Records (ADR)

This file logs key architectural decisions, rationale ("Why"), and constraints. It prevents future development sessions from reopening settled questions or reversing critical patterns.

---

### 2026-03-31: Wall-Mounted Marker Orientation via Projected Normal
- **Decision:** Marker horizontal heading must be derived from the outward surface normal (`transform.up` in ARFoundation ARTrackedImage) projected onto the horizontal plane (`Vector3.ProjectOnPlane(up, Vector3.up)`). Recorded anchors store this heading and position in `MapRoot` local space; runtime detection computes it in world space.
- **Why:** In AR Foundation, `transform.up` points perpendicular to and out of the image surface. When a marker is mounted vertically on a wall or kiosk, its local up-vector is horizontal in world space. Evaluating `eulerAngles.y` directly produces large errors or 180° flips depending on minor roll or pitch tilts. Projecting the outward normal onto the horizontal plane provides an unambiguous, robust compass heading for the wall.
- **Flat Marker Fallback:** If the marker is mounted horizontally (ceiling/floor) such that the projected normal has near-zero magnitude, the system falls back to projecting the image's top edge (`transform.forward`) onto the horizontal plane and logs a warning.

---

### 2026-03-31: Multi-Frame Accumulation and Quality Gating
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
- **Decision:** Clear Map (`DeleteSavedMap`) deletes the persistent map file and immediately reloads the bundled map. No application restart is required. In the Editor, saves also overwrite the map in `StreamingAssets`.
- **Why:** Clearing a save restores the bundled map immediately. Editor saves also change the bundled baseline, so clearing persistent data does not recover an earlier bundled version.
- **Supersedes:** 2026-04-01 Map Deletion and Bundled Fallback.

---

### 2026-10-25: Destination Helper at an Anchor
- **Status:** Updated by the 2026-11-04 AR-tracked node recording decision: the destination is placed at the AR-tracked position, not the averaged GPS position.
- **Decision:** `MarkDestinationAtAnchor(anchorId, label)` creates a Destination at the user's averaged GPS position, using the median sampling workflow. It links the destination to the specified anchor and to the nearest non-anchor walkway node so A* can reach it without routing through the anchor.
- **Why:** QR anchors remain calibration spurs while destinations remain reachable from the walkway graph.

---

### 2026-11-04: AR-Tracked Node Recording (GPS as Metadata)
- **Decision:** `NodeRecorder` places every node (breadcrumbs, destinations, junctions) at the ground point under the AR camera, in MapRoot-local space. GPS lat/lon is stored on each node as metadata only. GPS-to-local conversion is used only when no AR camera exists, with a warning. Maps recorded this way are `mapVersion` 2.x (`AR_RECORDED_MAP_VERSION`); 1.x maps placed walkway nodes from GPS and should be re-recorded.
- **Why:** AR tracking is centimetre-level over the short distances between nodes, while phone GPS has metres of error near buildings and trees, which bent paths and cut corners.
- **Supersedes:** 2026-03-31 Hybrid Node Distance Calculation; partly supersedes 2026-03-30 Two-Tier Hybrid Positioning and 2026-10-25 Median GPS Sampling.

---

### 2026-11-04: Auto-Join Recording Sections and Closer Breadcrumb Spacing
- **Decision:** When a recording session starts without a chosen resume node, its first node auto-joins the nearest existing path node within `autoJoinRadius` (5 m default); beyond that the admin is warned that the section is not connected. Breadcrumbs auto-drop every `nodeDropInterval` (3 m default) of AR-tracked walking.
- **Why:** Prevents disconnected "island" sections that A* cannot reach, and closer spacing keeps routes from skipping corners.

---

### 2026-11-04: Navigation Ends at the Building Entrance
- **Decision:** Routes end at the destination building's entrance. The floor and room of the office are shown as text. There is no indoor routing.
- **Why:** The system targets outdoor campus walkways; indoor positioning and floor plans are out of scope.

---

### 2026-11-07: Fresh Map Recording Starts Without a GPS Wait; Appending Requires a QR Scan
- **Status:** GPS parts superseded by 2026-11-10 GPS and Compass Removed. Still in force: a fresh map starts immediately, and appending requires a QR scan (now in the Editor too).
- **Decision:** A fresh map starts recording immediately. Its GPS origin is taken from the current GPS reading at any accuracy, or left empty (`originLatitude == 0`) if the phone has no fix yet, and is metadata only. The MapRoot start pose still uses the current compass heading. On the phone, adding to an existing map requires a QR scan (`QRAnchorRelocalizer.IsRelocalized`); a GPS-only snap is no longer accepted as alignment for recording (the Editor still accepts it for testing). AR-recorded maps (2.x) may be appended to without a GPS origin; legacy 1.x maps still require one. `GpsRelocalizer` does not move MapRoot (no GPS snap, no in-motion yaw correction) while `NodeRecorder.IsRecording`, because nodes are stored in MapRoot-local space and a mid-walk rotation would bend the recorded path.
- **Why:** The app is used outdoors only, and on the phone navigation already requires a QR scan, after which GPS corrections are off. The 60 s wait for a 10 m GPS fix gave almost no benefit and blocked recording under trees and near buildings. A GPS-only alignment can be 5–15 m off, so a section appended that way would not line up with the existing AR-recorded path.
- **Supersedes:** The fresh-map GPS bootstrap wait and the "no GPS origin" append guard (PLAN.md Steps 5.1–5.2); partly supersedes 2026-03-30 Two-Tier Hybrid Positioning (GPS + compass snap is no longer used to align recording sessions).

---

### 2026-11-07: Landmarks Are Saved Instantly (No GPS Averaging)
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

