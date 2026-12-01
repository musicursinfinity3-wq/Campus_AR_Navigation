# Campus AR Navigation (Benguet State University)

Offline AR campus navigation, Android. Unity 6, URP, AR Foundation 6.5 + ARCore, C#, JsonUtility. No internet at runtime.

You (Claude Code) plan, implement, and review the C# changes directly. I run Unity, build the APK, do Inspector/scene work, and test on the device.

## Source of truth
- Read `PROGRESS.md` and `Assets/Plans/PLAN.md` before any task.
- Do not assume status, behavior, or missing code beyond what they and the source files show. Read the actual script before changing it.
- Do not edit `PLAN.md`, `PROGRESS.md`, or `DECISIONS.md` unless I ask.

## Design (since 2026-11-26: 3D campus model + NavMesh; see DECISIONS.md)
- The campus is a simple 3D model under MapRoot/CampusModel, built in the Editor by `OsmCampusImporter` (Tools > Campus Nav) from `Assets/Data/MapSource/BSU_map.osm` plus the hand-edited selection file `bsu_campus_selection.json` (buildings, paths, extra paths/areas, blocked areas, optional ground outline). MapRoot-local metres: x = east, z = north, y = 0 is the model's ground.
- The selection file is edited with the Campus Map Editor (Tools > Campus Nav > Campus Map Editor; class `CampusPathEditor`): draw/edit walkways, paved areas, blocked areas (Not Walkable, flat red mark, arrows stay visible), the ground outline (land outside it is left out) and buildings (rename, delete, draw new, edit shape, move). Save & Import rebuilds the model and bakes the NavMesh. Not usable in Play mode. Its Markers section holds the marker tools (there is no separate Markers menu since 2026-11-27).
- Routing: Unity NavMesh (AI Navigation) baked on CampusModel (Humanoid, radius 0.3, step 0.3). All areas cost 1 (pure shortest). No Grass/Path area split and no centre lanes by default (they cut the NavMesh into thin triangles that bend routes). `NavMeshRoutePlanner` plans from the camera to the entrance and straightens the corners with NavMesh line-of-sight checks.
- `NavigationSessionManager` re-plans every frame, keeps the current route unless a new one is clearly better (hysteresis), and for a building with several entrances (same label) routes to the closest one.
- Destinations = building entrances. Entrance and QR sign markers (`CampusModelMarker`) are placed in the model and written to `StreamingAssets/campus_map.json` by Campus Map Editor > Markers > Export Markers to Campus Map (map version 3.x: Destination and QRAnchor nodes, no edges). The A* node graph and on-site path recording are gone.
- Navigation ends at the building entrance. Floor and room are shown as text. No indoor routing.
- All nav content lives under the MapRoot transform. Never place waypoints in world space.
- MapRoot alignment comes only from wall-mounted QR/image markers via ARTrackedImageManager (position + heading; images are matched, not decoded); ARCore tracking keeps arrows in place between scans. Navigation requires a QR scan (phone and Editor). GPS and the compass are not used.
- QR scan gates (`QRAnchorRelocalizer`): 0.3-1.0 m from the sign, at most 15 degrees from straight on, whole sign inside the scan frame, phone turning slowly. Readings are kept in a rolling 0.8 s window (at least 10) and the map snaps as soon as they agree within 4 cm and 5 degrees; a bad frame is skipped, not a reset.
- An AR session reset (tracking lost, or app resumed) interrupts navigation; the destination is remembered and navigation resumes after the next QR scan. Arriving also ends the alignment: the next trip needs a new QR scan.
- Marker heading = outward normal (`transform.up`) projected on the horizontal plane. Anchors stored in MapRoot-local space (`anchorVersion` 2, `qrFacingEuler` = (0, heading, 0)); the node's y is the sign's mounting height.
- QR signs are not destinations and are not part of routing.
- Arrow height (`ArrowHeightProvider`, a scene object so its fields show in the Inspector): expected floor = camera height minus Phone Hold Height (1.85 m in the scene); the lowest AR plane within 0.4 m of that is used if seen, else the camera estimate; plus the user offset (-0.5 to +0.5 m, saved on the phone) from the in-app slider while navigating or Admin > Arrow Height. The model's ground is not used. Needs AR Plane Manager on (Plane Prefab None).
- The 3D model is hidden in the build: buildings use a depth-only occlusion material so arrows behind them are hidden; ground, paths and other parts are not drawn (`CampusModelVisibility`). In Editor Play mode the model stays visible.
- Admin (logo hold + PIN): QR Sign Check, X-ray View, Walk Test Log, Fix Marker on Site (with scan frame, X-ray toggle and Adjust sign), Arrow Height (`AdminToolsController`). Fixes saved on the phone go back to the Editor with Campus Map Editor > Markers > Import Marker Fixes from Phone, then Export.
- Map data from OpenStreetMap (ODbL); some walkways were traced from Google Maps imagery. The user decided (2026-11-27) not to add an in-app credit and not to re-trace; see DECISIONS.md.

## Rules
- Keep `campus_map.json` backward compatible (new fields need safe defaults).
- No online services or cloud APIs.
- Edit C# scripts only. You can edit scenes, prefabs, `.asset` files, `campus_map.json`, or `.meta` files only if I ask you to.
- If a task needs Inspector wiring or scene changes, don't attempt them. List exactly what I must do myself (object, component, field, value).
- Implement only what I asked. No refactors, renames, or extra "improvements". Suggest them separately if worth it.
- If something is unclear or a needed file is missing, ask instead of guessing.
- You can't run Unity or the device, so don't claim something works. State uncertainty and flag anything that needs a device test.

## Key scripts (Assets/Scripts)
MapDataManager, CampusMapData, CampusNavigation/{Localization/QRAnchorRelocalizer, Localization/QRDebugMenu, Pathfinding/NavMeshRoutePlanner, Navigation/NavigationSessionManager, Navigation/UserNavigationUi, Visualizer/ARRouteVisualizer, Visualizer/ArrowHeightProvider, Admin/AdminAccessController, Admin/AdminUIController, Admin/AdminToolsController, Data/CampusLocationDatabase, Data/CampusModelMarker, Data/CampusPathInfo, UI/ScreenAwake, UI/ArrowHeightControl, Visualizer/CampusModelVisibility}
Editor: OsmCampusImporter, CampusSelectionData, CampusPathEditor (Campus Map Editor window), CampusModelMarkerTools, CampusModelMarkerEditor

## Workflow
1. Read `PROGRESS.md`, `PLAN.md`, and the scripts involved.
2. For anything touching more than one script, give a short numbered plan (file + method per item) and wait for my OK.
3. Implement the agreed items.
4. Self-review the diff before reporting: wrong math (yaw/heading, MapRoot-local vs world, NavMesh world-space queries), null checks, Unity lifecycle order, JSON backward compatibility, and the Rules above.
5. Stop. Don't start the next item or phase.

## When you finish a task
1. Summary of changed files (`git diff --stat`), with the methods changed in each.
2. Inspector/scene steps I must do manually.
3. Anything uncertain or needing a device test, plus what to check in the Unity Console.
4. The next PLAN.md step, in one line (don't start it).

## "Review changes"
When I say "review changes" (e.g. after I edit code myself):
1. Read `PLAN.md` and `PROGRESS.md`, then `git diff` (or `changes.diff`). Review only changed lines.
2. For each PLAN.md item the changes claim to implement: Done / Partial / Missing / Wrong.
3. List problems first, each with file, method, and why. Flag device-test items.
4. Don't edit files during the review. Offer to apply the fixes; apply them only when I say so.
5. If nothing needs fixing, say "No changes needed" and name the next PLAN.md step.
