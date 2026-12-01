# Campus AR Navigation — Online version (Benguet State University)

Online AR campus navigation, Android. Unity 6, URP, AR Foundation 6.5 + ARCore, Niantic Spatial SDK (NSDK) 4.x VPS2, C#, JsonUtility. Needs internet (mobile data or Wi-Fi) while navigating.

This is the folder `C:\Users\kenha\Campus_AR_Navigation_Online` (git branch `online-wps`). The offline QR version is a separate folder (`C:\Users\kenha\Campus_AR_Navigation`, branch `main`) and is not touched from here.

You (Claude Code) plan, implement, and review the C# changes directly. I run Unity, build the APK, do Inspector/scene work, and test on the device.

## Source of truth
- Read `PROGRESS.md` and `Assets/Plans/PLAN.md` before any task.
- Do not assume status, behavior, or missing code beyond what they and the source files show. Read the actual script before changing it.
- Do not edit `PLAN.md`, `PROGRESS.md`, or `DECISIONS.md` unless I ask.

## Design (since 2026-12-02: GPS/VPS positioning, no QR; see DECISIONS.md)
- The campus is a simple 3D model under MapRoot/CampusModel, built in the Editor by `OsmCampusImporter` (Tools > Campus Nav) from `Assets/Data/MapSource/BSU_map.osm` plus the hand-edited selection file `bsu_campus_selection.json` (buildings, paths, extra paths/areas, blocked areas, optional ground outline, and the GPS origin). MapRoot-local metres: x = east, z = north, y = 0 is the model's ground.
- The selection file is edited with the Campus Map Editor (Tools > Campus Nav > Campus Map Editor; class `CampusPathEditor`): walkways, paved areas, blocked areas, the ground outline and buildings. Save & Import rebuilds the model and bakes the NavMesh. Not usable in Play mode. Its Markers section holds the entrance marker tools.
- **Positioning:** `GeoMapAligner` places MapRoot from the phone's geolocation (NSDK `ARVps2Manager`: GPS + compass + AR tracking, plus cloud "universal localization"). Lat/lon are converted to MapRoot metres with the map's origin (`originLatitude/originLongitude` in `campus_map.json`; 110540 m per degree of latitude, 111320 × cos(lat0) per degree of longitude, same as the importer).
  - First alignment waits for accuracy ≤ 5 m and heading ≤ 10° held for 3 s (relaxed to 8 m / 20° after 45 s).
  - Afterwards it self-corrects: every 1 s it moves MapRoot toward the newer estimate at no more than 0.5 m/s and 2°/s, ignores changes under 0.3 m / 1°, and freezes while accuracy is worse than 8 m / 20° (AR tracking holds the arrows). A weak-signal note shows after 30 s of poor signal.
  - Building occlusion is on only while accuracy ≤ 2 m.
  - No QR codes, image markers or ARTrackedImageManager. Nothing to scan.
- Routing: Unity NavMesh (AI Navigation) baked on CampusModel (Humanoid, radius 0.3, step 0.3). All areas cost 1. `NavMeshRoutePlanner` plans from the camera to the entrance and straightens the corners with NavMesh line-of-sight checks. (Planned next, not built: routes that follow the drawn walkways — see PLAN Phase 5.)
- `NavigationSessionManager` re-plans every frame with hysteresis and routes to the closest entrance of a building with several (same label). Navigation needs the map aligned (`GeoMapAligner.IsAligned`).
- Destinations = building entrances. Entrance markers (`CampusModelMarker`, kind Entrance) are placed in the model and written to `StreamingAssets/campus_map.json` by Campus Map Editor > Markers > Export Markers to Campus Map (map version 3.x: Destination nodes with localPosition and latitude/longitude, plus the GPS origin; no edges).
- Navigation ends at the building entrance. Floor and room are shown as text. No indoor routing.
- All nav content lives under the MapRoot transform. Never place waypoints in world space.
- An AR session reset (tracking lost, or app resumed) clears the alignment and interrupts navigation; the destination is remembered and navigation resumes after the map aligns again. Arriving also clears the alignment; it re-aligns by itself.
- Arrow height (`ArrowHeightProvider`, a scene object): expected floor = camera height minus Phone Hold Height (1.85 m in the scene); the lowest AR plane within 0.4 m of that is used if seen, else the camera estimate; plus the user offset (-0.5 to +0.5 m, saved on the phone). Needs AR Plane Manager on (Plane Prefab None).
- The 3D model is hidden in the build: buildings use a depth-only occlusion material (only while the position is precise); ground, paths and other parts are not drawn (`CampusModelVisibility`). In Editor Play mode the model stays visible.
- Admin (logo hold + PIN): Share Map Edits, X-ray View, Walk Test Log, Fix Marker on Site (GPS: stand at the door, Set here; allowed at ±8 m or better, best at ±3 m), Map Editor, Arrow Height (`AdminToolsController`). Fixes saved on the phone go back to the Editor with Campus Map Editor > Markers > Import Marker Fixes from Phone, then Export.
- NSDK account: Scaniverse free plan (20,000 credits/month; it blocks instead of charging). Use one account; don't switch accounts to get more credits.
- Map data from OpenStreetMap (ODbL); some walkways were traced from Google Maps imagery. The user decided (2026-11-27) not to add an in-app credit and not to re-trace; see DECISIONS.md.

## Rules
- Keep `campus_map.json` backward compatible (new fields need safe defaults).
- Online services allowed in this folder only: NSDK VPS2 (positioning). No other cloud APIs unless I approve them.
- Edit C# scripts only. You can edit scenes, prefabs, `.asset` files, `campus_map.json`, `manifest.json` or `.meta` files only if I ask you to.
- If a task needs Inspector wiring or scene changes, don't attempt them. List exactly what I must do myself (object, component, field, value).
- Implement only what I asked. No refactors, renames, or extra "improvements". Suggest them separately if worth it.
- If something is unclear or a needed file is missing, ask instead of guessing.
- You can't run Unity or the device, so don't claim something works. State uncertainty and flag anything that needs a device test.
- Compile check: the Unity DLLs are copied in `_UnityManaged` (not part of the build); compile against them plus `Library/ScriptAssemblies` before reporting.

## Key scripts (Assets/Scripts)
MapDataManager, CampusMapData, CampusNavigation/{Localization/GeoMapAligner, Pathfinding/NavMeshRoutePlanner, Navigation/NavigationSessionManager, Navigation/UserNavigationUi, Visualizer/ARRouteVisualizer, Visualizer/ArrowHeightProvider, Visualizer/CampusModelVisibility, Admin/AdminAccessController, Admin/AdminUIController, Admin/AdminToolsController, Admin/MapEditTool, Admin/MapEdits, Admin/AdminMiniMap, Admin/EditSharing, Admin/WalkLogData, Data/CampusLocationDatabase, Data/CampusModelMarker, Data/CampusPathInfo, Diagnostics/NavTelemetryLogger, UI/StatusCard, UI/ScreenAwake, UI/ArrowHeightControl}, GeoTest/GeoTestController (field test scene)
Editor: OsmCampusImporter, CampusSelectionData, CampusPathEditor (Campus Map Editor window), CampusModelMarkerTools, GoogleEarthKml, PhoneMapEditImporter

## Workflow
1. Read `PROGRESS.md`, `PLAN.md`, and the scripts involved.
2. For anything touching more than one script, give a short numbered plan (file + method per item) and wait for my OK.
3. Implement the agreed items.
4. Self-review the diff before reporting: wrong math (yaw/heading, lat/lon ↔ MapRoot metres, MapRoot-local vs world, NavMesh world-space queries), null checks, Unity lifecycle order, JSON backward compatibility, and the Rules above.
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
