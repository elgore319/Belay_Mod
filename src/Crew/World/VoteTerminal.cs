using System.Collections;
using System.Collections.Generic;
using Crew.Net;
using UnityEngine;

namespace Crew.World
{
    public class VoteTerminalMarker : MonoBehaviour
    {
        public M_Level Level;
        public bool ByShortcut;

        public string Note = "";
    }

    public class VoteTerminal : MonoBehaviour
    {
        public static VoteTerminal Instance { get; private set; }

        private const float ScanInterval = 2f;

        private static readonly Dictionary<M_Level, VoteTerminalMarker> placed = new Dictionary<M_Level, VoteTerminalMarker>();
        private static OS_DiskData emptyDisk;
        private float nextScan;
        private int runId;

        private void Awake()
        {
            Instance = this;
        }

        internal static bool Is(OS_Manager os)
        {
            return os != null && os.worldInterface != null && os.worldInterface.GetComponentInParent<VoteTerminalMarker>() != null;
        }

        internal static List<(M_Level level, Vector3 seat)> AllPlaced()
        {
            List<(M_Level, Vector3)> list = new List<(M_Level, Vector3)>();
            foreach (KeyValuePair<M_Level, VoteTerminalMarker> pair in placed)
            {
                if (pair.Key == null || pair.Value == null)
                {
                    continue;
                }
                OS_Computer_Interface t = pair.Value.GetComponentInChildren<OS_Computer_Interface>(true);
                Vector3 seat = t != null && t.playerPosition != null ? t.playerPosition.position : pair.Value.transform.position + Vector3.up;
                list.Add((pair.Key, seat));
            }
            return list;
        }

        internal static bool HasFor(M_Level level)
        {
            return level != null && placed.TryGetValue(level, out VoteTerminalMarker m) && m != null;
        }

        internal static bool HasAreaVoteFor(M_Level level)
        {
            return level != null && placed.TryGetValue(level, out VoteTerminalMarker m) && m != null && !m.ByShortcut;
        }

        internal static bool SeatIn(M_Level level, out Vector3 seat)
        {
            seat = Vector3.zero;
            if (level == null || !placed.TryGetValue(level, out VoteTerminalMarker m) || m == null)
            {
                return false;
            }
            OS_Computer_Interface t = m.GetComponentInChildren<OS_Computer_Interface>(true);
            seat = t != null && t.playerPosition != null ? t.playerPosition.position : m.transform.position;
            return true;
        }

        internal static IEnumerable<VoteTerminalMarker> All()
        {
            foreach (VoteTerminalMarker m in placed.Values)
            {
                if (m != null) yield return m;
            }
        }

        internal static bool CanOffer(M_Level level)
        {
            if (level == null || HasFor(level) || (template != null && !noSpot.Contains(level) && GameTerminalIn(level) == null))
            {
                return true;
            }
            WorldLoader.BranchInfo branch = WorldLoader.instance != null ? WorldLoader.instance.GetBranchOfLevel(level) : null;
            int at = branch?.levelTracker != null ? branch.levelTracker.FindIndex(l => l != null && l.GetLevel() == level) : -1;
            if (at < 0)
            {
                return true;
            }
            for (int i = at; i >= 0 && i > at - ShortcutSync.TerminalLookAhead; i--)
            {
                M_Level l = branch.levelTracker[i]?.GetLevel();
                if (l != null && (HasFor(l) || (GameTerminalIn(l) != null && !NoVote(l) && HandPlaced.Has(l, HandPlaced.Vote))))
                {
                    return true;
                }
            }
            return false;
        }

        internal static OS_Computer_Interface GameTerminalIn(M_Level level)
        {
            if (terminalCache.TryGetValue(level, out (OS_Computer_Interface terminal, bool hadOne, float recheckAt) known))
            {
                if (known.terminal != null && known.terminal.gameObject.activeSelf)
                {
                    return known.terminal;
                }
                if (!known.hadOne && Time.unscaledTime < known.recheckAt)
                {
                    return null;
                }
            }
            // Switched-off consoles don't count, and a real terminal beats an item printer's console
            OS_Computer_Interface found = null;
            foreach (OS_Computer_Interface t in level.GetComponentsInChildren<OS_Computer_Interface>(true))
            {
                if (t == null || t.GetComponentInParent<VoteTerminalMarker>() != null || !SwitchedOn(t.transform, level.transform))
                {
                    continue;
                }
                if (!IsPrinter(t.transform, level.transform))
                {
                    found = t;
                    break;
                }
                if (found == null)
                {
                    found = t;
                }
            }
            if (terminalCache.Count > 256)
            {
                terminalCache.Clear();
            }
            terminalCache[level] = (found, found != null, Time.unscaledTime + 10f);
            return found;
        }

        private static bool SwitchedOn(Transform t, Transform levelRoot)
        {
            for (; t != null && t != levelRoot; t = t.parent)
            {
                if (!t.gameObject.activeSelf)
                {
                    return false;
                }
            }
            return true;
        }

        private static bool IsPrinter(Transform t, Transform levelRoot)
        {
            for (; t != null && t != levelRoot; t = t.parent)
            {
                if (t.name.StartsWith("Prop_ItemPrinter"))
                {
                    return true;
                }
            }
            return false;
        }

        private static readonly Dictionary<M_Level, (OS_Computer_Interface terminal, bool hadOne, float recheckAt)> terminalCache =
            new Dictionary<M_Level, (OS_Computer_Interface, bool, float)>();

        internal static void EnsureFor(M_Level level)
        {
            if (Instance == null || level == null || HasFor(level) || !ShortcutSync.Live || !level.gameObject.activeInHierarchy)
            {
                return;
            }
            OS_Computer_Interface anchor = GameTerminalIn(level);
            if (anchor == null || !Wants(level))
            {
                return;
            }
            Instance.Place(level, anchor);
        }

        internal static void Replace(M_Level level)
        {
            if (level != null && placed.TryGetValue(level, out VoteTerminalMarker m))
            {
                if (m != null) Destroy(m.gameObject);
                placed.Remove(level);
            }
            noSpot.Remove(level);
            EnsureFor(level);
        }

        // Rooms with a game terminal but no shortcut of their own; shortcuts past them get a terminal by the shortcut
        private static readonly HashSet<string> NoVoteRoom = new HashSet<string> { "M1_Silos_SafeArea_01" };

        private static bool NoVote(M_Level level)
        {
            return NoVoteRoom.Contains(level.name.Replace("(Clone)", "").Trim());
        }

        private static bool Wants(M_Level level)
        {
            if (NoVote(level))
            {
                return false;
            }
            if (DevHooks.Placing)
            {
                return true;
            }
            return HandPlaced.Has(level, HandPlaced.Vote)
                && (ShortcutSync.ShortcutsAfter(level, true).Count > 0 || (InterludeGate.IsGatedRoom(level) && InterludeGate.HasWayOn(level)));
        }

        private void Update()
        {
            NetSession net = NetSession.Instance;
            if (net == null || !net.InLobby)
            {
                return;
            }
            if (runId != net.CurrentRun.RunId)
            {
                runId = net.CurrentRun.RunId;
                placed.Clear();
                skipped.Clear();
                DropTemplate();
            }
            if (!ShortcutSync.Live || Time.unscaledTime < nextScan || WorldLoader.instance == null)
            {
                return;
            }
            nextScan = Time.unscaledTime + ScanInterval;
            try
            {
                Scan();
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("Vote terminal scan failed: " + e.Message);
            }
        }

        private void Scan()
        {
            WorldLoader.BranchInfo branch = WorldLoader.instance.GetCurrentBranch();
            if (branch == null || branch.levelTracker == null)
            {
                return;
            }
            foreach (WorldLoader.LevelInfo info in branch.levelTracker)
            {
                M_Level level = info?.GetLevel();
                if (level == null || !level.gameObject.activeInHierarchy|| HasFor(level))
                {
                    continue;
                }
                OS_Computer_Interface anchor = GameTerminalIn(level);
                if (anchor == null)
                {
                    List<UT_BranchGenerator> undecided = ShortcutGate.UndecidedIn(level);
                    if (undecided.Count > 0)
                    {
                        if (template == null) TemplateFromAsset();
                        PlaceStandalone(level, undecided);
                    }
                    continue;
                }
                if (template == null)
                {
                    CaptureTemplate(PropRoot(anchor, level), anchor);
                }
                if (!Wants(level))
                {
                    if (skipped.Add(level)) Plugin.Log.LogInfo($"No vote terminal in {level.name}: hand spot {HandPlaced.Has(level, HandPlaced.Vote)}, shortcuts ahead {ShortcutSync.ShortcutsAfter(level, true).Count}");
                    continue;
                }
                Place(level, anchor);
            }
        }

        private static Transform PropRoot(OS_Computer_Interface anchor, M_Level level)
        {
            Transform root = anchor.transform;
            for (Transform t = anchor.transform; t != null && t != level.transform; t = t.parent)
            {
                if (t.name.StartsWith("Prop_"))
                {
                    root = t;
                }
            }
            return root;
        }

        private static Bounds BoundsOf(Transform root)
        {
            bool any = false;
            Bounds b = new Bounds(root.position, Vector3.zero);
            foreach (Collider c in root.GetComponentsInChildren<Collider>())
            {
                if (c.isTrigger || !c.enabled) continue;
                if (!any) { b = c.bounds; any = true; }
                else b.Encapsulate(c.bounds);
            }
            if (!any)
            {
                foreach (Renderer r in root.GetComponentsInChildren<Renderer>())
                {
                    if (!any) { b = r.bounds; any = true; }
                    else b.Encapsulate(r.bounds);
                }
            }
            if (!any || b.size.sqrMagnitude < 0.01f) b = new Bounds(root.position + Vector3.up, new Vector3(1.2f, 2f, 1f));
            return b;
        }

        private struct Spot
        {
            public Vector3 Position;
            public Quaternion Rotation;
            public Vector3 Shift;
            public string What;
        }

        private static GameObject template;
        private static GameObject templateHolder;
        private static Vector3 templateMin, templateMax, templateSeat;
        private static readonly HashSet<M_Level> noSpot = new HashSet<M_Level>();
        private static readonly HashSet<M_Level> skipped = new HashSet<M_Level>();

        private static void DropTemplate()
        {
            if (templateHolder != null)
            {
                Destroy(templateHolder);
            }
            templateHolder = null;
            template = null;
            noSpot.Clear();
        }

        private static void CaptureTemplate(Transform root, OS_Computer_Interface anchor)
        {
            try
            {
                Bounds b = BoundsOf(root);
                Quaternion inv = Quaternion.Inverse(Quaternion.Euler(0f, root.eulerAngles.y, 0f));
                Vector3 min = Vector3.positiveInfinity, max = Vector3.negativeInfinity;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 corner = new Vector3((i & 1) == 0 ? b.min.x : b.max.x, (i & 2) == 0 ? b.min.y : b.max.y, (i & 4) == 0 ? b.min.z : b.max.z);
                    Vector3 local = inv * (corner - root.position);
                    min = Vector3.Min(min, local);
                    max = Vector3.Max(max, local);
                }
                Vector3 seat = anchor.playerPosition != null ? anchor.playerPosition.position : b.center + root.forward * 1f;
                templateSeat = inv * (seat - root.position);
                templateMin = min;
                templateMax = max;
                templateHolder = new GameObject("Crew_VoteTerminalTemplate");
                templateHolder.SetActive(false);
                DontDestroyOnLoad(templateHolder);
                template = Instantiate(root.gameObject, templateHolder.transform);
                template.name = root.name;
                template.transform.localRotation = inv * root.rotation;
                Plugin.Log.LogInfo($"Kept a copy of {root.name} to place vote terminals in levels without a terminal");
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("Couldn't keep a terminal copy for vote terminals: " + e.Message);
                DropTemplate();
            }
        }

        // Rooms whose terminal can stand in when a shortcut comes before any terminal this run (the very first level)
        private static readonly string[] TemplateRooms = { "M1_Silos_SafeArea_01", "Campaign_Interlude_Silo_To_Pipeworks_01" };
        private static float nextAssetTry;

        private static void TemplateFromAsset()
        {
            if (Time.unscaledTime < nextAssetTry)
            {
                return;
            }
            nextAssetTry = Time.unscaledTime + 10f;
            foreach (string room in TemplateRooms)
            {
                M_Level prefab = null;
                try
                {
                    prefab = CL_AssetManager.GetLevelAsset(room)?.level;
                }
                catch (System.Exception)
                {
                }
                if (prefab == null)
                {
                    continue;
                }
                foreach (OS_Computer_Interface t in prefab.GetComponentsInChildren<OS_Computer_Interface>(true))
                {
                    if (t == null || !SwitchedOn(t.transform, prefab.transform) || IsPrinter(t.transform, prefab.transform))
                    {
                        continue;
                    }
                    Transform root = PropRoot(t, prefab);
                    Quaternion yaw = Quaternion.Euler(0f, root.eulerAngles.y, 0f);
                    Matrix4x4 toRoot = Matrix4x4.TRS(root.position, yaw, Vector3.one).inverse;
                    Vector3 min = Vector3.positiveInfinity, max = Vector3.negativeInfinity;
                    foreach (MeshFilter mf in root.GetComponentsInChildren<MeshFilter>(true))
                    {
                        if (mf.sharedMesh == null) continue;
                        Bounds mb = mf.sharedMesh.bounds;
                        Matrix4x4 m = toRoot * mf.transform.localToWorldMatrix;
                        for (int i = 0; i < 8; i++)
                        {
                            Vector3 corner = m.MultiplyPoint3x4(new Vector3((i & 1) == 0 ? mb.min.x : mb.max.x, (i & 2) == 0 ? mb.min.y : mb.max.y, (i & 4) == 0 ? mb.min.z : mb.max.z));
                            min = Vector3.Min(min, corner);
                            max = Vector3.Max(max, corner);
                        }
                    }
                    if (float.IsInfinity(min.x))
                    {
                        continue;
                    }
                    templateMin = min;
                    templateMax = max;
                    templateSeat = t.playerPosition != null ? toRoot.MultiplyPoint3x4(t.playerPosition.position) : (min + max) * 0.5f + Vector3.forward;
                    templateHolder = new GameObject("Crew_VoteTerminalTemplate");
                    templateHolder.SetActive(false);
                    DontDestroyOnLoad(templateHolder);
                    template = Instantiate(root.gameObject, templateHolder.transform);
                    template.name = root.name;
                    template.transform.localPosition = Vector3.zero;
                    template.transform.localRotation = Quaternion.Inverse(yaw) * root.rotation;
                    Plugin.Log.LogInfo($"Kept a copy of {root.name} from {room} to place vote terminals before the first terminal");
                    return;
                }
            }
        }

        private void PlaceStandalone(M_Level level, List<UT_BranchGenerator> shortcuts)
        {
            if (template == null || noSpot.Contains(level))
            {
                return;
            }
            if (HandPlaced.TryGet(level, HandPlaced.Vote, out Vector3 handPos, out Quaternion handRot))
            {
                Spawn(level, template, handPos, handRot * Upright(template.transform), true, "by hand");
                Plugin.Log.LogInfo($"Placed a vote terminal in {level.name} at the hand-picked spot");
                return;
            }
            List<Vector3> centers = new List<Vector3>();
            foreach (UT_BranchGenerator g in shortcuts)
            {
                if (g != null && g.GetComponentInParent<M_Level>() == level) centers.Add(g.transform.position);
            }
            try
            {
                centers.Add(level.spawnPosition != null ? level.GetSpawnPosition()
                    : level.GetLevelEntrance() != null ? level.GetLevelEntrance().position + Vector3.up : level.transform.position);
            }
            catch
            {
            }
            Vector3 seatFlat = Vector3.ProjectOnPlane(templateSeat, Vector3.up);
            float seatYaw = seatFlat.sqrMagnitude > 0.001f ? Mathf.Atan2(seatFlat.x, seatFlat.z) * Mathf.Rad2Deg : 0f;
            bool found = false;
            Vector3 bestPos = Vector3.zero;
            Quaternion bestRot = Quaternion.identity;
            int bestHits = int.MaxValue;
            foreach (Vector3 center in centers)
            {
                foreach (float r in new[] { 2f, 3f, 4.5f })
                {
                    for (int a = 0; a < 8; a++)
                    {
                        float ang = a * 45f;
                        Vector3 dir = Quaternion.Euler(0f, ang, 0f) * Vector3.forward;
                        Vector3 probe = center + dir * r;
                        if (!Physics.Raycast(probe + Vector3.up * 1.5f, Vector3.down, out RaycastHit floor, 4f, ~0, QueryTriggerInteraction.Ignore))
                        {
                            continue;
                        }
                        if (Vector3.Angle(floor.normal, Vector3.up) > 20f || Counts(floor.collider, new HashSet<Collider>()) == false)
                        {
                            continue;
                        }
                        float face = Mathf.Atan2(-dir.x, -dir.z) * Mathf.Rad2Deg;
                        Quaternion rot = Quaternion.Euler(0f, face - seatYaw, 0f);
                        Vector3 pos = floor.point - Vector3.up * templateMin.y;
                        int hits = StandaloneBlockers(pos, rot);
                        if (hits < bestHits)
                        {
                            bestHits = hits;
                            bestPos = pos;
                            bestRot = rot;
                            found = true;
                        }
                        if (hits == 0) break;
                    }
                    if (bestHits == 0) break;
                }
                if (bestHits == 0) break;
            }
            if (!found || bestHits > 2)
            {
                noSpot.Add(level);
                Plugin.Log.LogWarning($"No spot for a vote terminal in {level.name} ({(found ? bestHits + " things in the way" : "no floor")}); its shortcut can be voted on at an earlier terminal");
                return;
            }
            Spawn(level, template, bestPos, bestRot * template.transform.localRotation, true, "");
            Plugin.Log.LogInfo($"Placed a vote terminal by the shortcut in {level.name} at {bestPos}" + (bestHits > 0 ? $" (touching {bestHits} things: no clear spot)" : ""));
        }

        private static int StandaloneBlockers(Vector3 pos, Quaternion rot)
        {
            HashSet<Collider> hit = new HashSet<Collider>();
            HashSet<Collider> none = new HashSet<Collider>();
            Vector3 mid = pos + rot * ((templateMin + templateMax) * 0.5f);
            Vector3 half = (templateMax - templateMin) * 0.5f;
            half = new Vector3(half.x * 0.8f, Mathf.Max(0.1f, half.y - 0.25f), half.z * 0.8f);
            foreach (Collider c in Physics.OverlapBox(mid + Vector3.up * 0.15f, half, rot, ~0, QueryTriggerInteraction.Ignore))
            {
                if (Counts(c, none)) hit.Add(c);
            }
            Vector3 seat = pos + rot * templateSeat;
            seat.y = pos.y + templateMin.y;
            foreach (Collider c in Physics.OverlapCapsule(seat + Vector3.up * 0.4f, seat + Vector3.up * 1.4f, 0.3f, ~0, QueryTriggerInteraction.Ignore))
            {
                if (Counts(c, none)) hit.Add(c);
            }
            Vector3 eye = seat + Vector3.up * 1.5f;
            Vector3 dir = mid + Vector3.up * 0.3f - eye;
            foreach (RaycastHit h in Physics.SphereCastAll(eye, 0.15f, dir.normalized, Mathf.Max(0.01f, dir.magnitude - 0.3f), ~0, QueryTriggerInteraction.Ignore))
            {
                if (Counts(h.collider, none)) hit.Add(h.collider);
            }
            int n = hit.Count;
            if (!Physics.Raycast(seat + Vector3.up * 0.5f, Vector3.down, 1.5f, ~0, QueryTriggerInteraction.Ignore))
            {
                n++;
            }
            return n;
        }

        // Rooms where the original scoring already found the right spot
        private static readonly HashSet<string> KeepFirstSpot = new HashSet<string> { "Campaign_Interlude_Silo_To_Pipeworks_01" };

        private void Place(M_Level level, OS_Computer_Interface anchor)
        {
            if (HandPlaced.TryGet(level, HandPlaced.Vote, out Vector3 handPos, out Quaternion handRot))
            {
                Transform source = PropRoot(anchor, level);
                Spawn(level, source.gameObject, handPos, handRot * Upright(source), false, "by hand");
                Plugin.Log.LogInfo($"Placed a vote terminal in {level.name} at the hand-picked spot");
                return;
            }
            bool keep = KeepFirstSpot.Contains(level.name);
            Transform root = PropRoot(anchor, level);
            Bounds bounds = BoundsOf(root);
            PlaceCheck.Scope = level;
            Vector3 right = Vector3.ProjectOnPlane(root.right, Vector3.up).normalized;
            Transform stand = anchor.playerPosition;
            if (stand != null)
            {
                Vector3 facing = Vector3.ProjectOnPlane(bounds.center - stand.position, Vector3.up);
                if (facing.sqrMagnitude > 0.01f)
                {
                    right = Vector3.Cross(Vector3.up, facing.normalized);
                }
            }
            if (right.sqrMagnitude < 0.01f) right = Vector3.right;
            Vector3 sideA = Vector3.ProjectOnPlane(root.right, Vector3.up).normalized;
            Vector3 sideB = Vector3.ProjectOnPlane(root.forward, Vector3.up).normalized;
            Vector3 side = Mathf.Abs(Vector3.Dot(sideA, right)) >= Mathf.Abs(Vector3.Dot(sideB, right)) ? sideA : sideB;
            if (side.sqrMagnitude > 0.01f)
            {
                right = Vector3.Dot(side, right) >= 0f ? side : -side;
            }
            float width = Mathf.Clamp(Mathf.Abs(bounds.size.x * right.x) + Mathf.Abs(bounds.size.z * right.z), 0.8f, 3f);
            Vector3 back = Vector3.Cross(right, Vector3.up).normalized;
            if (stand != null && Vector3.Dot(back, bounds.center - stand.position) < 0f) back = -back;
            Vector3 baseFoot = new Vector3(bounds.center.x, bounds.min.y, bounds.center.z);
            bool hadWall = PlaceCheck.FlatWallBehind(baseFoot, back, right, width * 0.35f, 2.5f, out float wallGap)
                || WallGap(baseFoot, back, out wallGap);
            float baseFloor = FloorY(baseFoot, out _) ?? bounds.min.y;
            HashSet<Collider> own = new HashSet<Collider>(root.GetComponentsInChildren<Collider>());
            Vector3? seatOff = stand != null ? stand.position - bounds.center : (Vector3?)null;
            Spot best = default;
            int bestScore = int.MaxValue;
            string bestWhy = "";
            foreach (float k in new[] { 1f, -1f, 1.15f, -1.15f, 1.35f, -1.35f, 1.6f, -1.6f, 2f, -2f, 2.5f, -2.5f })
            {
                foreach (float push in keep ? new[] { 0f } : new[] { 0f, 0.25f, 0.5f, 0.75f })
                {
                    Vector3 shift = right * (width + 0.25f) * k - back * push;
                    int score = Score(level, bounds, shift, own, seatOff, back, right, width, hadWall, wallGap, baseFloor, keep, out float lift, out string why);
                    if (push > 0f) score += 1;
                    if (score < bestScore)
                    {
                        shift += Vector3.up * lift;
                        best = new Spot { Position = root.position + shift, Rotation = root.rotation, Shift = shift, What = k > 0 ? "right of" : "left of" };
                        bestScore = score;
                        bestWhy = why;
                    }
                    if (score <= 1)
                    {
                        break;
                    }
                }
                if (bestScore <= 1)
                {
                    break;
                }
            }
            if (bestScore > 1 && !keep)
            {
                Quaternion turn = Quaternion.AngleAxis(180f, Vector3.up);
                Vector3? farSeat = seatOff != null ? turn * seatOff.Value : (Vector3?)null;
                int walls = 0;
                foreach (float lane in new[] { 0f, 2f, -2f, 4f, -4f })
                {
                    Vector3 from = new Vector3(bounds.center.x, baseFloor + 1.2f, bounds.center.z) + right * lane;
                    if (!FarWall(from, -back, back, out Vector3 hit))
                    {
                        continue;
                    }
                    walls++;
                    Vector3 farCenter = new Vector3(hit.x, bounds.center.y, hit.z) + back * wallGap;
                    foreach (float k in new[] { 0f, 0.5f, -0.5f, 1f, -1f })
                    {
                        Vector3 shift = farCenter - bounds.center - right * (width + 0.25f) * k;
                        int score = Score(level, bounds, shift, own, farSeat, -back, -right, width, hadWall, wallGap, baseFloor, false, out float lift, out string why);
                        if (score < bestScore)
                        {
                            shift += Vector3.up * lift;
                            Vector3 c = bounds.center + shift;
                            best = new Spot { Position = c + turn * (root.position - bounds.center), Rotation = turn * root.rotation, Shift = shift, What = "across the room from" };
                            bestScore = score;
                            bestWhy = why;
                        }
                        if (bestScore == 0) break;
                    }
                    if (bestScore == 0) break;
                }
                Plugin.Log.LogInfo($"Vote terminal in {level.name}: beside the terminal is cramped, tried {walls} spots on the wall across the room (best so far {best.What}, score {bestScore}: {bestWhy})");
            }
            PlaceCheck.Scope = null;
            Spawn(level, root.gameObject, best.Position, best.Rotation, false, bestScore <= 1 ? "clear" : bestWhy);
            Plugin.Log.LogInfo($"Placed a vote terminal {best.What} {root.name} in {level.name} at {best.Position}" + (bestScore > 1 ? $" (no fully clear spot: {bestWhy})" : ""));
        }

        private static Quaternion Upright(Transform t)
        {
            Vector3 e = t.eulerAngles;
            return Quaternion.Euler(e.x, 0f, e.z);
        }

        private static void Spawn(M_Level level, GameObject source, Vector3 position, Quaternion rotation, bool byShortcut, string note)
        {
            if (byShortcut)
            {
                source.SetActive(false);
            }
            GameObject copy = Instantiate(source, position, rotation, byShortcut ? level.transform : source.transform.parent);
            copy.name = "Crew_VoteTerminal";
            VoteTerminalMarker marker = copy.AddComponent<VoteTerminalMarker>();
            marker.Level = level;
            marker.ByShortcut = byShortcut;
            marker.Note = note;
            foreach (OS_Computer_Interface t in copy.GetComponentsInChildren<OS_Computer_Interface>(true))
            {
                t.computerID = "";
                t.desktopData = EmptyDisk();
            }
            copy.SetActive(true);
            Physics.SyncTransforms();
            MakeStandOut(copy, BoundsOf(copy.transform), Vector3.zero);
            placed[level] = marker;
        }

        private static int ViewBlockers(Bounds bounds, Vector3 seat, Vector3 shift, HashSet<Collider> own)
        {
            HashSet<Collider> hit = new HashSet<Collider>();
            foreach (Collider c in Physics.OverlapCapsule(seat + Vector3.up * 0.4f, seat + Vector3.up * 1.4f, 0.3f, ~0, QueryTriggerInteraction.Ignore))
            {
                if (Counts(c, own)) hit.Add(c);
            }
            Vector3 eye = seat + Vector3.up * 1.5f;
            Vector3 screen = bounds.center + shift + Vector3.up * 0.3f;
            Vector3 dir = screen - eye;
            foreach (RaycastHit h in Physics.SphereCastAll(eye, 0.15f, dir.normalized, dir.magnitude, ~0, QueryTriggerInteraction.Ignore))
            {
                if (Counts(h.collider, own)) hit.Add(h.collider);
            }
            return hit.Count;
        }

        private static bool Counts(Collider c, HashSet<Collider> own)
        {
            if (c == null || own.Contains(c) || c.attachedRigidbody != null)
            {
                return false;
            }
            if (ENT_Player.playerObject != null && c.transform.IsChildOf(ENT_Player.playerObject.transform))
            {
                return false;
            }
            return c.GetComponentInParent<Players.RemoteBody>() == null && c.GetComponentInParent<Players.RemotePlayer>() == null;
        }

        private static int Score(M_Level level, Bounds bounds, Vector3 shift, HashSet<Collider> own, Vector3? seatOff, Vector3 back,
            Vector3 right, float width, bool hadWall, float wallGap, float baseFloor, bool keep, out float lift, out string why)
        {
            int score = 0;
            List<string> reasons = new List<string>();
            lift = 0f;
            Vector3 foot = new Vector3(bounds.center.x, bounds.min.y, bounds.center.z) + shift;
            float? floor = FloorY(foot, out bool level0);
            if (floor == null)
            {
                score += 40;
                reasons.Add("no floor");
            }
            else if (Mathf.Abs(floor.Value - baseFloor) > 0.3f || !level0)
            {
                score += 20;
                reasons.Add("uneven floor");
            }
            else
            {
                lift = floor.Value - baseFloor;
            }
            Vector3 center = bounds.center + shift + Vector3.up * (lift + 0.15f);
            Vector3 half = new Vector3(bounds.extents.x * 0.85f, Mathf.Max(0.1f, bounds.extents.y - 0.2f), bounds.extents.z * 0.85f);
            int solid = PlaceCheck.Overlaps(center, half, Quaternion.identity, own);
            if (solid > 0)
            {
                score += (keep ? 10 : 25) * solid;
                reasons.Add($"{solid} things in the way");
            }
            int props = keep ? 0 : PlaceCheck.PropsOverlapping(level, new Bounds(center, half * 2f), null);
            if (props > 0)
            {
                score += 25 * props;
                reasons.Add($"{props} props in the way");
            }
            if (hadWall)
            {
                Vector3 newFoot = foot + Vector3.up * lift;
                bool flat = PlaceCheck.FlatWallBehind(newFoot, back, right, width * 0.35f, wallGap + 0.6f, out float gap);
                if ((!flat && !WallGap(newFoot, back, out gap)) || Mathf.Abs(gap - wallGap) > 0.15f)
                {
                    score += 5;
                    reasons.Add("not flush with the wall");
                }
            }
            if (seatOff != null)
            {
                Vector3 seat = bounds.center + seatOff.Value + shift + Vector3.up * lift;
                if (PlaceCheck.Overlaps(seat + Vector3.up * 0.25f, new Vector3(0.28f, 0.6f, 0.28f), Quaternion.identity, own) > 0)
                {
                    score += keep ? 8 : 15;
                    reasons.Add("no room to sit");
                }
                if (PlaceCheck.NearDoor(level, seat, 1.4f, !keep))
                {
                    score += keep ? 8 : 12;
                    reasons.Add("seat in a doorway");
                }
                int view = ViewBlockers(bounds, seat, shift + Vector3.up * lift, own);
                if (view > 0)
                {
                    score += (keep ? 6 : 30) * view;
                    reasons.Add("screen blocked");
                }
            }
            if (PlaceCheck.NearDoor(level, center, 1.6f, !keep))
            {
                score += keep ? 8 : 12;
                reasons.Add("in a doorway");
            }
            why = string.Join(", ", reasons);
            return score;
        }

        private static bool FarWall(Vector3 from, Vector3 dir, Vector3 facing, out Vector3 point)
        {
            point = Vector3.zero;
            RaycastHit[] hits = Physics.RaycastAll(from, dir, 25f, ~0, QueryTriggerInteraction.Ignore);
            System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
            foreach (RaycastHit h in hits)
            {
                if (h.collider == null || h.collider.attachedRigidbody != null || !PlaceCheck.Blocks(h.collider)) continue;
                if (h.collider.bounds.size.y < 2.5f || Vector3.Dot(h.normal, facing) < 0.8f) continue;
                if (h.distance < 4f) return false;
                point = h.point;
                return true;
            }
            return false;
        }

        private static float? FloorY(Vector3 foot, out bool level)
        {
            level = false;
            if (!Physics.Raycast(foot + Vector3.up * 0.5f, Vector3.down, out RaycastHit hit, 1.1f, ~0, QueryTriggerInteraction.Ignore))
            {
                return null;
            }
            level = Vector3.Angle(hit.normal, Vector3.up) < 8f;
            return hit.point.y;
        }

        private static bool WallGap(Vector3 foot, Vector3 back, out float gap)
        {
            gap = 0f;
            if (Physics.Raycast(foot + Vector3.up * 1f, back, out RaycastHit hit, 2.5f, ~0, QueryTriggerInteraction.Ignore) && PlaceCheck.Blocks(hit.collider))
            {
                gap = hit.distance;
                return true;
            }
            return false;
        }

        private static OS_DiskData EmptyDisk()
        {
            if (emptyDisk == null)
            {
                emptyDisk = ScriptableObject.CreateInstance<OS_DiskData>();
                emptyDisk.name = "Crew Vote";
                emptyDisk.diskName = "VOTE";
                emptyDisk.id = "crew-vote";
                emptyDisk.type = OS_DiskData.DiskDataType.standard;
                emptyDisk.files = new List<OS_Filesystem.FileInfo>();
                emptyDisk.diskDataSelectors = new List<OS_DiskData.DiskDataSelector>();
                emptyDisk.randomDisks = new List<OS_DiskData>();
            }
            return emptyDisk;
        }

        internal void OnSatDown(OS_Manager os)
        {
            StartCoroutine(ShowChoices(os));
        }

        private IEnumerator ShowChoices(OS_Manager os)
        {
            yield return new WaitForSecondsRealtime(0.6f);
            if (os == null || os.messageManager == null || !os.canControl)
            {
                yield break;
            }
            VoteTerminalMarker marker = os.worldInterface.GetComponentInParent<VoteTerminalMarker>();
            M_Level room = marker != null ? marker.Level : ShortcutSync.LevelOf(os);
            if (AreaVote.Holds(room))
            {
                string mine = AreaVote.Instance != null && AreaVote.Instance.MyVote(room, out bool moveOn)
                    ? $"\nYour vote: {(moveOn ? "MOVE ON" : "NOT YET")}. Pick again to change it."
                    : "";
                Show(os, "TEAM VOTE\n\nMove on to the next area?" + mine,
                    "Move on", () => { AreaVote.Instance?.Cast(room, true); AskShortcuts(os, room); },
                    "Not yet", () => { AreaVote.Instance?.Cast(room, false); AskShortcuts(os, room); });
                yield break;
            }
            AskShortcuts(os, room);
        }

        private void AskShortcuts(OS_Manager os, M_Level room)
        {
            if (os == null || os.messageManager == null || !os.canControl)
            {
                return;
            }
            List<string> all = ShortcutSync.ShortcutsAfter(room, true);
            List<string> open = all.FindAll(id => !ShortcutSync.IsDecided(id, out _));
            if (open.Count == 0)
            {
                string text = all.Count == 0
                    ? "SHORTCUT VOTE\n\nThere's no shortcut ahead to vote on yet."
                    : "SHORTCUT VOTE\n\nEvery shortcut ahead is decided:\n" + Decisions(all);
                if (all.Count == 0 && InterludeGate.IsGatedRoom(room))
                {
                    text = AreaVote.HasPassed(room) ? "TEAM VOTE\n\nThe team is moving on." : "TEAM VOTE\n\nVote sent.";
                }
                Show(os, text, "OK", null, null, null);
                return;
            }
            Ask(os, open, 0);
        }

        private static string Decisions(List<string> ids)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            for (int i = 0; i < ids.Count; i++)
            {
                ShortcutSync.IsDecided(ids[i], out bool shortcut);
                sb.Append($"{ShortcutSync.DisplayName(ids[i]).ToUpperInvariant()}: {(shortcut ? "team takes the shortcut" : "team takes the normal path")}\n");
            }
            return sb.ToString();
        }

        private void Ask(OS_Manager os, List<string> ids, int index)
        {
            if (os == null || !os.canControl)
            {
                return;
            }
            if (index >= ids.Count)
            {
                System.Text.StringBuilder sb = new System.Text.StringBuilder("SHORTCUT VOTE\n\nVote sent. Your votes:\n");
                foreach (string voted in ids)
                {
                    if (ShortcutSync.IsDecided(voted, out bool taken))
                    {
                        sb.Append($"{ShortcutSync.DisplayName(voted).ToUpperInvariant()}: team takes the {(taken ? "shortcut" : "normal path")}\n");
                    }
                    else if (ShortcutSync.MyVote(voted, out bool myPick))
                    {
                        sb.Append($"{ShortcutSync.DisplayName(voted).ToUpperInvariant()}: {(myPick ? "shortcut" : "normal path")}\n");
                    }
                }
                sb.Append("Sit down again to change a vote.");
                Show(os, sb.ToString(), "OK", null, null, null);
                return;
            }
            string id = ids[index];
            string which = ids.Count > 1 ? $"Shortcut {index + 1} of {ids.Count} ahead." : "There's a shortcut ahead.";
            string mine = ShortcutSync.MyVote(id, out bool shortcut)
                ? $"Your vote: {(shortcut ? "SHORTCUT" : "NORMAL PATH")}. Pick again to change it."
                : "You haven't voted on this one yet.";
            Show(os, $"SHORTCUT VOTE\n\n{which}\nShortcut: {ShortcutSync.DisplayName(id).ToUpperInvariant()}\n{mine}\nWhich way should the team go?",
                "Shortcut", () => { ShortcutSync.Instance?.CastVote(id, true); Ask(os, ids, index + 1); },
                "Normal path", () => { ShortcutSync.Instance?.CastVote(id, false); Ask(os, ids, index + 1); });
        }

        private static void Show(OS_Manager os, string text, string main, System.Action onMain, string other, System.Action onOther)
        {
            try
            {
                Message_Manager.Message_Packet packet = new Message_Manager.Message_Packet
                {
                    type = "default",
                    message = text,
                    closeText = main,
                    closeFunction = onMain,
                    screenPos = Vector2.zero,
                };
                if (onOther != null)
                {
                    packet.aText = other;
                    packet.optionAFunction = onOther;
                }
                os.messageManager.CreateMessage(packet);
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("Couldn't show the vote on the terminal: " + e.Message);
            }
        }

        private static readonly Color Amber = new Color(1f, 0.62f, 0.2f);

        private static void MakeStandOut(GameObject copy, Bounds bounds, Vector3 shift)
        {
            try
            {
                foreach (Renderer r in copy.GetComponentsInChildren<Renderer>(true))
                {
                    foreach (Material m in r.materials)
                    {
                        if (m == null) continue;
                        if (m.HasProperty("_Color")) m.color = Color.Lerp(m.color, m.color * Amber * 1.4f, 0.75f);
                        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", Color.Lerp(m.GetColor("_BaseColor"), Amber, 0.5f));
                        if (m.HasProperty("_EmissionColor"))
                        {
                            m.EnableKeyword("_EMISSION");
                            m.SetColor("_EmissionColor", Amber * 0.25f);
                        }
                    }
                }
                GameObject glow = new GameObject("Crew_VoteGlow");
                glow.transform.SetParent(copy.transform, false);
                glow.transform.position = bounds.center + shift + Vector3.up * (bounds.extents.y + 0.3f);
                Light light = glow.AddComponent<Light>();
                light.type = LightType.Point;
                light.color = Amber;
                light.range = 3.5f;
                light.intensity = 1.6f;
                light.shadows = LightShadows.None;
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("Couldn't tint the vote terminal: " + e.Message);
            }
        }
    }
}
