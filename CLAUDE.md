# Campus AR Navigation (Benguet State University)

Offline AR campus navigation, Android. Unity 6, URP, AR Foundation 6.5 + ARCore, C#, JsonUtility. No internet at runtime.

You (Claude Code) plan, implement, and review the C# changes directly. I run Unity, build the APK, do Inspector/scene work, and test on the device.

## Source of truth
- Read `PROGRESS.md` and `Assets/Plans/PLAN.md` before any task.
- Do not assume status, behavior, or missing code beyond what they and the source files show. Read the actual script before changing it.
- Do not edit `PLAN.md`, `PROGRESS.md`, or `DECISIONS.md` unless I ask.

## Design
- Campus map = graph of nodes/edges in `campus_map.json` (CampusNode, CampusEdge, CampusMapData), routed with A*.
- Node positions come from AR tracking: the ground point under the AR camera, stored in MapRoot-local meters (x = east, z = north). GPS and the compass are not used (removed 2026-11-10); the old lat/lon/origin fields in `CampusMapData` are kept only so older map files still load.
- Maps recorded this way use `mapVersion` 2.x (`CampusMapData.AR_RECORDED_MAP_VERSION`). 1.x maps placed walkway nodes from GPS and should be re-recorded.
- Breadcrumbs auto-drop every `nodeDropInterval` (3 m script default; 2 m set in the scene) of AR-tracked walking, kept close so corners aren't skipped. A new recording section with no chosen resume node auto-joins the nearest path node within `autoJoinRadius` (5 m default).
- Navigation ends at the building entrance. Floor and room are shown as text. No indoor routing.
- All nav content lives under the MapRoot transform. Never place waypoints in world space.
- MapRoot alignment comes only from wall-mounted QR/image markers via ARTrackedImageManager (position + heading); ARCore tracking keeps arrows in place between scans. Navigation, appending to a map, and Edit Map all require a QR scan (phone and Editor).
- An AR session reset (tracking lost, or app resumed) interrupts navigation; the destination is remembered and navigation resumes after the next QR scan.
- Marker heading = outward normal (`transform.up`) projected on the horizontal plane. Anchors stored in MapRoot-local space (`anchorVersion` 2, `qrFacingEuler` = (0, heading, 0)).
- Anchors are side spurs off the walkway graph. Routes never pass through them.
- Node distances go through `CampusMapData.CalculateNodeDistance` (horizontal distance in MapRoot-local space).

## Rules
- Keep `campus_map.json` backward compatible (new fields need safe defaults).
- No online services or cloud APIs.
- Edit C# scripts only. You can edit scenes, prefabs, `.asset` files, `campus_map.json`, or `.meta` files only if I ask you to.
- If a task needs Inspector wiring or scene changes, don't attempt them. List exactly what I must do myself (object, component, field, value).
- Implement only what I asked. No refactors, renames, or extra "improvements". Suggest them separately if worth it.
- If something is unclear or a needed file is missing, ask instead of guessing.
- You can't run Unity or the device, so don't claim something works. State uncertainty and flag anything that needs a device test.

## Key scripts (Assets/Scripts)
MapDataManager, CampusMapData, CampusNavigation/{Localization/QRAnchorRelocalizer, Admin/NodeRecorder, Admin/NodeEditor, Admin/AdminUIController, Data/CampusLocationDatabase, UI/ScreenAwake, Pathfinding/AStarPathfinder, Navigation/NavigationSessionManager, Navigation/UserNavigationUi, Visualizer/ARRouteVisualizer}

## Workflow
1. Read `PROGRESS.md`, `PLAN.md`, and the scripts involved.
2. For anything touching more than one script, give a short numbered plan (file + method per item) and wait for my OK.
3. Implement the agreed items.
4. Self-review the diff before reporting: wrong math (GPS→local, yaw/heading, MapRoot-local vs world), null checks, Unity lifecycle order, JSON backward compatibility, and the Rules above.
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
