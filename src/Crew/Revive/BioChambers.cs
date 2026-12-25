using System.Collections;
using System.Collections.Generic;
using Crew.Net;
using Crew.Players;
using Crew.Players.Avatar;
using Crew.World;
using UnityEngine;

namespace Crew.Revive
{
    public class BioChamberMarker : MonoBehaviour
    {
        public M_Level Level;
        public Transform Door;
        public Light Lamp;
        public Material Glow;

        public Vector3 Spot => transform.position + Vector3.up * (BioChamberLook.FloorHeight + 0.05f);
    }

    public class BioChambers : MonoBehaviour
    {
        public static BioChambers Instance { get; private set; }

        private const float ScanInterval = 2f;

        private const float GrowSeconds = 2.4f;
        private const float OpenSeconds = 1.1f;
        private const float StayOpenSeconds = 6f;

        private static readonly Dictionary<M_Level, BioChamberMarker> placed = new Dictionary<M_Level, BioChamberMarker>();
        private static readonly HashSet<M_Level> noRoom = new HashSet<M_Level>();
        private static Mesh bodyMesh, doorMesh;
        private static Material[] materials;
        private static Material glassMaterial;
        private float nextScan;
        private int runId;

        private void Awake()
        {
            Instance = this;
        }

        internal static IEnumerable<BioChamberMarker> All()
        {
            foreach (BioChamberMarker m in placed.Values)
            {
                if (m != null) yield return m;
            }
        }

        internal static bool IsChamber(Collider c) => c != null && c.GetComponentInParent<BioChamberMarker>() != null;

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
                noRoom.Clear();
            }
            if (Time.unscaledTime < nextScan || WorldLoader.instance == null || !(ReviveSystem.TerminalsAreReviveStations || DevHooks.Placing))
            {
                return;
            }
            nextScan = Time.unscaledTime + ScanInterval;
            try
            {
                WorldLoader.BranchInfo branch = WorldLoader.instance.GetCurrentBranch();
                if (branch?.levelTracker == null)
                {
                    return;
                }
                foreach (WorldLoader.LevelInfo info in branch.levelTracker)
                {
                    M_Level level = info?.GetLevel();
                    if (level != null && level.gameObject.activeInHierarchy)
                    {
                        For(level);
                    }
                }
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("Biochamber scan failed: " + e.Message);
            }
        }

        internal static BioChamberMarker For(M_Level level)
        {
            if (level == null)
            {
                return null;
            }
            if (placed.TryGetValue(level, out BioChamberMarker m) && m != null)
            {
                return m;
            }
            if (noRoom.Contains(level) || !level.gameObject.activeInHierarchy)
            {
                return null;
            }
            OS_Computer_Interface terminal = VoteTerminal.GameTerminalIn(level);
            if (terminal == null)
            {
                return null;
            }
            VoteTerminal.EnsureFor(level);
            try
            {
                PlaceCheck.Scope = level;
                m = Place(level, terminal);
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("Couldn't place a biochamber in " + level.name + ": " + e.Message);
                m = null;
            }
            PlaceCheck.Scope = null;
            if (m == null)
            {
                noRoom.Add(level);
                return null;
            }
            placed[level] = m;
            return m;
        }

        internal static BioChamberMarker Replace(M_Level level)
        {
            if (level != null && placed.TryGetValue(level, out BioChamberMarker m))
            {
                if (m != null) Destroy(m.gameObject);
                placed.Remove(level);
            }
            noRoom.Remove(level);
            return For(level);
        }

        private static BioChamberMarker Place(M_Level level, OS_Computer_Interface terminal)
        {
            if (HandPlaced.TryGet(level, HandPlaced.Pod, out Vector3 handPos, out Quaternion handRot))
            {
                BioChamberMarker byHand = Build(handPos, handRot, level.transform);
                byHand.Level = level;
                Plugin.Log.LogInfo($"Placed a biochamber in {level.name} at the hand-picked spot");
                return byHand;
            }
            Vector3 stand = terminal.playerPosition != null ? terminal.playerPosition.position : terminal.transform.position;
            if (!Physics.Raycast(stand + Vector3.up * 0.6f, Vector3.down, out RaycastHit standHit, 3f, ~0, QueryTriggerInteraction.Ignore))
            {
                return null;
            }
            float floorY = standHit.point.y;
            Vector3 origin = new Vector3(stand.x, floorY, stand.z);

            if (AgainstWall(level, origin, floorY, out Vector3 spot, out Quaternion facing, out float wallDist, out string why))
            {
                BioChamberMarker onWall = Build(spot, facing, level.transform);
                onWall.Level = level;
                Plugin.Log.LogInfo($"Placed a biochamber against a wall in {level.name} at {spot} ({wallDist:0.0} m from the terminal{why})");
                return onWall;
            }

            Vector3 best = Vector3.zero;
            int bestHits = int.MaxValue;
            float bestDist = float.MaxValue;
            foreach (float dist in new[] { 2f, 2.6f, 3.2f, 3.9f, 4.6f })
            {
                for (int i = 0; i < 16; i++)
                {
                    float a = i * Mathf.PI * 2f / 16f;
                    Vector3 p = origin + new Vector3(Mathf.Sin(a), 0, Mathf.Cos(a)) * dist;
                    int hits = Blockers(p, floorY, out Vector3 floor);
                    if (hits < 100 && InTheWay(level, floor, Quaternion.LookRotation(Flat(origin - floor), Vector3.up)))
                    {
                        hits += 50;
                    }
                    if (hits < bestHits || (hits == bestHits && dist < bestDist))
                    {
                        best = floor;
                        bestHits = hits;
                        bestDist = dist;
                    }
                }
                if (bestHits == 0)
                {
                    break;
                }
            }
            if (bestHits > 0)
            {
                Plugin.Log.LogInfo($"No clear floor for a biochamber in {level.name}; revives there happen behind the reviver");
                return null;
            }
            Vector3 face = Vector3.ProjectOnPlane(origin - best, Vector3.up);
            Quaternion rotation = face.sqrMagnitude > 0.01f ? Quaternion.LookRotation(face.normalized, Vector3.up) : Quaternion.identity;
            BioChamberMarker marker = Build(best, rotation, level.transform);
            marker.Level = level;
            Plugin.Log.LogInfo($"Placed a biochamber in {level.name} at {best} ({bestDist:0.0} m from the terminal)");
            return marker;
        }

        private static Vector3 Flat(Vector3 v)
        {
            v = Vector3.ProjectOnPlane(v, Vector3.up);
            return v.sqrMagnitude > 0.0001f ? v.normalized : Vector3.forward;
        }

        private static bool InTheWay(M_Level level, Vector3 floor, Quaternion facing)
        {
            Vector3 step = floor + facing * new Vector3(0, 0, 1.15f);
            if (PlaceCheck.NearDoor(level, floor, 1.9f) || PlaceCheck.NearDoor(level, step, 1.3f))
            {
                return true;
            }
            return VoteTerminal.SeatIn(level, out Vector3 seat)
                && (new Vector2(seat.x - floor.x, seat.z - floor.z).magnitude < 1.5f || new Vector2(seat.x - step.x, seat.z - step.z).magnitude < 0.9f);
        }

        private static bool AgainstWall(M_Level level, Vector3 origin, float floorY, out Vector3 spot, out Quaternion facing, out float distance, out string why)
        {
            spot = Vector3.zero;
            facing = Quaternion.identity;
            distance = float.MaxValue;
            why = "";
            float bestScore = float.MaxValue;
            float bodyHalfY = (BioChamberLook.GlassTop + 0.3f - 0.08f) * 0.5f;
            Vector3 terminalEye = origin + Vector3.up * 1.3f;
            foreach (float ring in new[] { 1.2f, 2f, 2.8f, 3.6f, 4.4f, 5.2f, 6f, 7f })
            {
                for (int i = 0; i < 16; i++)
                {
                    float a = i * Mathf.PI * 2f / 16f;
                    Vector3 p = origin + new Vector3(Mathf.Sin(a), 0, Mathf.Cos(a)) * ring;
                    Vector3 eye = new Vector3(p.x, floorY + 1.3f, p.z);
                    RaycastHit wall = default;
                    bool found = false;
                    for (int j = 0; j < 16; j++)
                    {
                        float b = j * Mathf.PI * 2f / 16f;
                        Vector3 dir = new Vector3(Mathf.Sin(b), 0, Mathf.Cos(b));
                        if (Physics.Raycast(eye, dir, out RaycastHit hit, 1.8f, ~0, QueryTriggerInteraction.Ignore)
                            && hit.collider.attachedRigidbody == null && Mathf.Abs(hit.normal.y) < 0.25f
                            && (!found || hit.distance < wall.distance))
                        {
                            wall = hit;
                            found = true;
                        }
                    }
                    if (!found)
                    {
                        continue;
                    }
                    Vector3 n = Vector3.ProjectOnPlane(wall.normal, Vector3.up).normalized;
                    Vector3 c = new Vector3(wall.point.x, floorY, wall.point.z) + n * BioChamberLook.WallBack;
                    float d = Vector3.Distance(c, origin);
                    if (d < 1.5f || d > 7.5f)
                    {
                        continue;
                    }
                    if (Blockers(c, floorY, out Vector3 floor) >= 100)
                    {
                        continue;
                    }
                    Quaternion rot = Quaternion.LookRotation(n, Vector3.up);
                    bool flat = PlaceCheck.FlatWallBehind(floor, -n, rot * Vector3.right, 0.5f, BioChamberLook.WallBack + 0.6f, out float gap)
                        && Mathf.Abs(gap - BioChamberLook.WallBack) <= 0.3f;
                    if (flat)
                    {
                        floor -= n * (gap - BioChamberLook.WallBack);
                    }
                    if (InTheWay(level, floor, rot))
                    {
                        continue;
                    }
                    Vector3 body = floor + rot * new Vector3(0, 0.08f + bodyHalfY, 0.08f);
                    Vector3 step = floor + rot * new Vector3(0, 1.05f, 1.15f);
                    if (Overlaps(body, new Vector3(0.78f, bodyHalfY, 0.7f), rot) > 0
                        || Overlaps(step, new Vector3(0.4f, 0.9f, 0.3f), rot) > 0)
                    {
                        continue;
                    }
                    float score = Score(floor, rot, terminalEye, d, flat, out string note);
                    if (score < bestScore)
                    {
                        bestScore = score;
                        spot = floor;
                        facing = rot;
                        distance = d;
                        why = note;
                    }
                }
            }
            return bestScore < float.MaxValue;
        }

        // Lower is better: close to the terminal, in its room, tucked into a corner, out of corridors
        private static float Score(Vector3 floor, Quaternion rot, Vector3 terminalEye, float distance, bool flat, out string note)
        {
            Vector3 eye = floor + Vector3.up * 1.3f;
            Vector3 right = rot * Vector3.right;
            Vector3 front = rot * Vector3.forward;
            float score = distance * 0.6f;
            List<string> notes = new List<string>();
            if (!flat)
            {
                score += 1.5f;
                notes.Add("uneven wall");
            }
            Vector3 toEye = eye - terminalEye;
            if (Physics.Raycast(terminalEye, toEye.normalized, toEye.magnitude - 0.9f, ~0, QueryTriggerInteraction.Ignore))
            {
                score += 4f;
                notes.Add("out of sight of the terminal");
            }
            float left = Clear(eye, -right, 4f), rightSide = Clear(eye, right, 4f), ahead = Clear(eye + front * 0.6f, front, 6f);
            if (Mathf.Min(left, rightSide) < 1.3f)
            {
                score -= 2.5f;
                notes.Add("in a corner");
            }
            else if (ahead < 3.2f && left > 2.5f && rightSide > 2.5f)
            {
                score += 4f;
                notes.Add("in a corridor");
            }
            note = notes.Count > 0 ? ", " + string.Join(", ", notes) : "";
            return score;
        }

        private static float Clear(Vector3 from, Vector3 dir, float reach)
        {
            return Physics.Raycast(from, dir, out RaycastHit hit, reach, ~0, QueryTriggerInteraction.Ignore) ? hit.distance : reach;
        }

        // How many solid things a chamber at p would overlap, or many if there's no level floor there
        private static int Blockers(Vector3 p, float floorY, out Vector3 floor)
        {
            floor = p;
            if (!Physics.Raycast(new Vector3(p.x, floorY + 1f, p.z), Vector3.down, out RaycastHit hit, 1.6f, ~0, QueryTriggerInteraction.Ignore)
                || Mathf.Abs(hit.point.y - floorY) > 0.3f || Vector3.Angle(hit.normal, Vector3.up) > 10f)
            {
                return 100;
            }
            floor = hit.point;
            Vector3 half = new Vector3(0.8f, (BioChamberLook.GlassTop + 0.3f - 0.08f) * 0.5f, 0.8f);
            return Overlaps(floor + Vector3.up * (0.08f + half.y), half, Quaternion.identity);
        }

        private static int Overlaps(Vector3 center, Vector3 half, Quaternion rotation)
        {
            return PlaceCheck.Overlaps(center, half, rotation);
        }

        private static BioChamberMarker Build(Vector3 position, Quaternion rotation, Transform parent)
        {
            Prepare();
            GameObject root = new GameObject("Crew_BioChamber");
            root.transform.SetParent(parent, true);
            root.transform.SetPositionAndRotation(position, rotation);
            BioChamberMarker marker = root.AddComponent<BioChamberMarker>();

            GameObject body = new GameObject("Body");
            body.transform.SetParent(root.transform, false);
            body.AddComponent<MeshFilter>().sharedMesh = bodyMesh;
            Material[] bodyMaterials = (Material[])materials.Clone();
            marker.Glow = new Material(materials[BioChamberLook.GlowSlot]);
            bodyMaterials[BioChamberLook.GlowSlot] = marker.Glow;
            bodyMaterials[BioChamberLook.GlassSlot] = glassMaterial;
            body.AddComponent<MeshRenderer>().sharedMaterials = bodyMaterials;

            GameObject door = new GameObject("Door");
            door.transform.SetParent(root.transform, false);
            door.AddComponent<MeshFilter>().sharedMesh = doorMesh;
            Material[] doorMaterials = (Material[])bodyMaterials.Clone();
            door.AddComponent<MeshRenderer>().sharedMaterials = doorMaterials;
            marker.Door = door.transform;

            AddBox(root, new Vector3(0, BioChamberLook.FloorHeight * 0.5f, 0), new Vector3(1.4f, BioChamberLook.FloorHeight, 1.4f));
            AddBox(root, new Vector3(0, (BioChamberLook.FloorHeight + BioChamberLook.GlassTop) * 0.5f, -0.6f),
                new Vector3(1.2f, BioChamberLook.GlassTop - BioChamberLook.FloorHeight, 0.12f));
            AddBox(root, new Vector3(-0.6f, (BioChamberLook.FloorHeight + BioChamberLook.GlassTop) * 0.5f, -0.2f),
                new Vector3(0.12f, BioChamberLook.GlassTop - BioChamberLook.FloorHeight, 0.7f));
            AddBox(root, new Vector3(0.6f, (BioChamberLook.FloorHeight + BioChamberLook.GlassTop) * 0.5f, -0.2f),
                new Vector3(0.12f, BioChamberLook.GlassTop - BioChamberLook.FloorHeight, 0.7f));
            AddBox(root, new Vector3(0, BioChamberLook.GlassTop + 0.15f, 0), new Vector3(1.3f, 0.3f, 1.3f));
            AddBox(root, new Vector3(0.74f, 1.0f, 0.08f), new Vector3(0.16f, 0.55f, 0.3f));

            GameObject lampObject = new GameObject("Lamp");
            lampObject.transform.SetParent(root.transform, false);
            lampObject.transform.localPosition = new Vector3(0, BioChamberLook.GlassTop - 0.2f, 0);
            marker.Lamp = lampObject.AddComponent<Light>();
            marker.Lamp.type = LightType.Point;
            marker.Lamp.color = new Color(1f, 0.62f, 0.25f);
            marker.Lamp.range = 3f;
            marker.Lamp.intensity = 0.6f;
            marker.Lamp.shadows = LightShadows.None;
            return marker;
        }

        private static void AddBox(GameObject root, Vector3 center, Vector3 size)
        {
            BoxCollider box = root.AddComponent<BoxCollider>();
            box.center = center;
            box.size = size;
        }

        private static void Prepare()
        {
            if (bodyMesh != null)
            {
                return;
            }
            MeshKit kit = new MeshKit(BioChamberLook.SlotCount);
            BioChamberLook.BuildBody(kit);
            bodyMesh = kit.ToMesh("Crew_BioChamber");
            kit = new MeshKit(BioChamberLook.SlotCount);
            BioChamberLook.BuildDoor(kit, 0f);
            doorMesh = kit.ToMesh("Crew_BioChamberDoor");
            DontDestroyOnLoad(bodyMesh);
            DontDestroyOnLoad(doorMesh);
            materials = ClimberAvatar.MakeItemMaterials(BioChamberLook.Recipes(), BioChamberLook.SteelSlot);
            foreach (Material m in materials)
            {
                DontDestroyOnLoad(m);
            }
            Material glow = materials[BioChamberLook.GlowSlot];
            if (glow.HasProperty("_EmissionColor"))
            {
                glow.SetColor("_EmissionColor", Color.white);
            }
            glassMaterial = new Material(Shader.Find("Sprites/Default"))
            {
                name = "Crew_BioChamberGlass",
                color = new Color(0.62f, 0.8f, 0.72f, 0.22f),
                mainTexture = materials[BioChamberLook.GlassSlot].mainTexture,
            };
            DontDestroyOnLoad(glassMaterial);
        }

        internal static bool SpotFor(OS_Manager os, out Vector3 spot, out float yaw)
        {
            spot = Vector3.zero;
            yaw = float.NaN;
            BioChamberMarker m = For(ShortcutSync.LevelOf(os));
            if (m == null)
            {
                return false;
            }
            spot = m.Spot;
            yaw = m.transform.eulerAngles.y;
            return true;
        }

        internal static BioChamberMarker Adopt(Vector3 localSpot, float yaw)
        {
            BioChamberMarker m = At(localSpot);
            Quaternion rotation = Quaternion.Euler(0f, yaw, 0f);
            Vector3 root = localSpot - Vector3.up * (BioChamberLook.FloorHeight + 0.05f);
            if (m != null)
            {
                if (Mathf.Abs(Mathf.DeltaAngle(m.transform.eulerAngles.y, yaw)) > 1f || (m.Spot - localSpot).sqrMagnitude > 0.0025f)
                {
                    m.transform.SetPositionAndRotation(root, rotation);
                }
                return m;
            }
            M_Level level = WorldCatchUp.LevelAt(localSpot);
            if (level == null)
            {
                return null;
            }
            if (placed.TryGetValue(level, out m) && m != null)
            {
                m.transform.SetPositionAndRotation(root, rotation);
                Plugin.Log.LogInfo($"Moved the biochamber in {level.name} to {root} to match the reviver's");
                return m;
            }
            m = Build(root, rotation, level.transform);
            m.Level = level;
            placed[level] = m;
            noRoom.Remove(level);
            Plugin.Log.LogInfo($"Placed a biochamber in {level.name} at {root} to match the reviver's");
            return m;
        }

        internal static void StandIn(BioChamberMarker m, out Vector3 position, out Quaternion facing)
        {
            position = m.Spot + Vector3.up * 0.8f;
            facing = Quaternion.Euler(0f, m.transform.eulerAngles.y, 0f);
        }

        internal static BioChamberMarker At(Vector3 localSpot)
        {
            foreach (BioChamberMarker m in placed.Values)
            {
                if (m != null && (m.Spot - localSpot).sqrMagnitude < 1f)
                {
                    return m;
                }
            }
            M_Level level = WorldCatchUp.LevelAt(localSpot);
            BioChamberMarker placedNow = level != null ? For(level) : null;
            return placedNow != null && (placedNow.Spot - localSpot).sqrMagnitude < 1f ? placedNow : null;
        }

        internal static void Play(BioChamberMarker m)
        {
            if (m != null && Instance != null && running.Add(m))
            {
                Instance.StartCoroutine(RunOnce(m));
            }
        }

        private static readonly HashSet<BioChamberMarker> running = new HashSet<BioChamberMarker>();

        private static IEnumerator RunOnce(BioChamberMarker m)
        {
            try
            {
                yield return Run(m);
            }
            finally
            {
                running.Remove(m);
            }
        }

        private const float FillSeconds = 0.6f;
        private const float DrainSeconds = 0.7f;

        private static IEnumerator Run(BioChamberMarker m)
        {
            if (m == null)
            {
                yield break;
            }
            ChamberFx fx = ChamberFx.For(m);
            Color baseGlow = Color.white;
            Turn(m, 0f);
            fx.Sparks(18);
            fx.Sound(ReviveSounds.Hum, 0.6f);
            float start = Time.time;
            while (m != null && Time.time - start < GrowSeconds)
            {
                float t = (Time.time - start) / GrowSeconds;
                float tSec = Time.time - start;
                float level = Mathf.Min(Mathf.SmoothStep(0f, 1f, tSec / FillSeconds),
                    Mathf.SmoothStep(0f, 1f, (GrowSeconds - tSec) / DrainSeconds));
                fx.SetFluid(level);
                fx.Bubbles(level > 0.3f ? 0.06f : 0f);
                float flicker = Random.value < 0.06f ? 0.3f : 1f;
                float pulse = (1f + 2.5f * Mathf.Sin(t * Mathf.PI) * (0.75f + 0.25f * Mathf.Sin(Time.time * 18f))) * flicker;
                SetGlow(m, baseGlow * pulse, (0.6f + 2.4f * Mathf.Sin(t * Mathf.PI)) * flicker);
                yield return null;
            }
            if (m == null)
            {
                yield break;
            }
            fx.SetFluid(0f);
            SetGlow(m, baseGlow, 0.6f);
            fx.Steam(40);
            fx.Sound(ReviveSounds.Hiss, 0.8f);
            yield return Jolt(m);
            fx.Sound(ReviveSounds.Slide, 0.6f);
            yield return Swing(m, 0f, 1f);
            fx.Sound(ReviveSounds.Clunk, 0.6f);
            start = Time.time;
            float clearSince = -1f;
            while (m != null)
            {
                bool occupied = Occupied(m);
                if (occupied) clearSince = -1f;
                else if (clearSince < 0f) clearSince = Time.time;
                if (Time.time - start >= StayOpenSeconds && clearSince >= 0f && Time.time - clearSince >= 1f)
                {
                    break;
                }
                yield return null;
            }
            fx.Sound(ReviveSounds.Slide, 0.5f);
            yield return Swing(m, 1f, 0f);
            fx.Sound(ReviveSounds.Clunk, 0.7f);
            fx.Steam(10);
        }

        private static IEnumerator Jolt(BioChamberMarker m)
        {
            float start = Time.time;
            while (m != null && m.Door != null)
            {
                float t = (Time.time - start) / 0.35f;
                if (t >= 1f)
                {
                    m.Door.localPosition = Vector3.zero;
                    yield break;
                }
                m.Door.localPosition = Vector3.forward * (0.04f * Mathf.Sin(t * Mathf.PI)) + Random.insideUnitSphere * 0.004f;
                yield return null;
            }
        }

        private static bool Occupied(BioChamberMarker m)
        {
            Vector3 floor = m.transform.position;
            bool Inside(Vector3 p)
            {
                Vector3 local = m.transform.InverseTransformPoint(p);
                return new Vector2(local.x, local.z).magnitude < BioChamberLook.GlassRadius + 0.35f
                    && local.y > -0.5f && local.y < BioChamberLook.GlassTop + 0.5f;
            }
            if (ENT_Player.playerObject != null && !ENT_Player.playerObject.dead && Inside(ENT_Player.playerObject.transform.position))
            {
                return true;
            }
            if (PlayerSync.Instance == null)
            {
                return false;
            }
            foreach (RemotePlayer r in PlayerSync.Instance.Remotes.Values)
            {
                if (r != null && r.isActiveAndEnabled && !r.Latest.Dead && Inside(r.transform.position))
                {
                    return true;
                }
            }
            return false;
        }

        private static IEnumerator Swing(BioChamberMarker m, float from, float to)
        {
            float start = Time.time;
            while (m != null)
            {
                float t = Mathf.Clamp01((Time.time - start) / OpenSeconds);
                Turn(m, Mathf.SmoothStep(from, to, t));
                if (t >= 1f)
                {
                    yield break;
                }
                yield return null;
            }
        }

        private static void Turn(BioChamberMarker m, float open)
        {
            if (m != null && m.Door != null)
            {
                m.Door.localRotation = Quaternion.Euler(0, open * BioChamberLook.OpenAngle, 0);
            }
        }

        private static void SetGlow(BioChamberMarker m, Color emission, float lamp)
        {
            if (m == null)
            {
                return;
            }
            if (m.Glow != null && m.Glow.HasProperty("_EmissionColor"))
            {
                m.Glow.SetColor("_EmissionColor", emission);
            }
            if (m.Lamp != null)
            {
                m.Lamp.intensity = lamp;
            }
        }
    }
}
