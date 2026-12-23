using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Crew.Net;
using Crew.Players;
using HarmonyLib;
using Steamworks;
using UnityEngine;

namespace Crew.World
{
    public class DoorSync : MonoBehaviour
    {
        public const float DefaultCloseDelay = 1f;
        public const float MinCloseDelay = 0f;
        public const float MaxCloseDelay = 10f;
        private const float Waiting = float.MaxValue;

        public static DoorSync Instance { get; private set; }

        internal static bool Applying;
        internal static bool InDoorSelfUpdate;

        private readonly Dictionary<string, float> countdowns = new Dictionary<string, float>();
        private readonly Dictionary<string, UT_Door> doorCache = new Dictionary<string, UT_Door>();
        private readonly Dictionary<string, UT_TriggerZone> zoneCache = new Dictionary<string, UT_TriggerZone>();
        private static readonly Dictionary<UT_TriggerZone, bool> closeZones = new Dictionary<UT_TriggerZone, bool>();
        private readonly Dictionary<string, HashSet<SteamId>> passed = new Dictionary<string, HashSet<SteamId>>();
        private readonly HashSet<string> sentPass = new HashSet<string>();
        private readonly Dictionary<string, string> lastHeldFor = new Dictionary<string, string>();
        private const float PastHeight = 4f;
        internal const string ZonePrefix = "zone:";

        public float CloseDelay
        {
            get
            {
                string raw = NetSession.Instance.GetLobbyData(NetSession.KeyDoorDelay);
                return float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float delay)
                    ? Mathf.Clamp(delay, MinCloseDelay, MaxCloseDelay)
                    : DefaultCloseDelay;
            }
        }

        private void Awake()
        {
            Instance = this;
        }

        private void Start()
        {
            NetSession net = NetSession.Instance;
            net.On(PacketType.DoorOpen, (origin, r) => ApplyOpen(r.ReadString()));
            net.On(PacketType.DoorRequestClose, (origin, r) => HostPass(r.ReadString(), origin));
            net.OnLobbyChanged += NoteHostChange;
            net.On(PacketType.DoorCountdown, HandleCountdown);
            net.On(PacketType.DoorClose, HandleClose);
            net.OnLobbyChanged += () =>
            {
                if (!net.InLobby)
                {
                    ClearAll();
                }
            };
        }

        private void Update()
        {
            NetSession net = NetSession.Instance;
            if (!net.InLobby || countdowns.Count == 0)
            {
                return;
            }
            if (!WorldSpace.Ready)
            {
                ClearAll();
                return;
            }
            if (!net.IsHost)
            {
                return;
            }
            List<string> due = null;
            List<string> graceStarts = null;
            foreach (KeyValuePair<string, float> entry in countdowns)
            {
                if (!EveryonePassed(entry.Key))
                {
                    continue;
                }
                if (entry.Value == Waiting)
                {
                    (graceStarts ?? (graceStarts = new List<string>())).Add(entry.Key);
                }
                else if (Time.unscaledTime >= entry.Value)
                {
                    (due ?? (due = new List<string>())).Add(entry.Key);
                }
            }
            if (graceStarts != null)
            {
                foreach (string id in graceStarts)
                {
                    HostStartGrace(id);
                }
            }
            if (due == null)
            {
                return;
            }
            foreach (string id in due)
            {
                countdowns.Remove(id);
                net.Send(PacketType.DoorClose, w => w.Write(id));
                ApplyClose(id);
            }
        }

        private void ClearAll()
        {
            extrasRun.Clear();
            countdowns.Clear();
            passed.Clear();
            sentPass.Clear();
            lastHeldFor.Clear();
        }

        // Host: true once every living player has walked through this door's trigger or is well above it
        private bool EveryonePassed(string id)
        {
            passed.TryGetValue(id, out HashSet<SteamId> through);
            Component door = IsZone(id) ? (Component)FindZone(id, allowScan: false) : Find(id, allowScan: false);
            float pastY = door != null ? door.transform.position.y + PastHeight : float.MaxValue;
            var waiting = new List<string>();
            ENT_Player me = ENT_Player.playerObject;
            if (me != null && !me.dead && (through == null || !through.Contains(NetSession.LocalId)) && me.transform.position.y < pastY)
            {
                waiting.Add("you");
            }
            foreach (RemotePlayer remote in PlayerSync.Instance.Remotes.Values)
            {
                if (remote == null || remote.Latest.Dead || !remote.Present)
                {
                    continue;
                }
                if (NetSession.Instance.IsLocalBot(remote.SteamId))
                {
                    continue;
                }
                if ((through == null || !through.Contains(remote.SteamId)) && remote.LocalPosition.y < pastY)
                {
                    waiting.Add(remote.DisplayName);
                }
            }
            string list = string.Join(", ", waiting);
            if (!lastHeldFor.TryGetValue(id, out string before) || before != list)
            {
                lastHeldFor[id] = list;
                if (waiting.Count > 0)
                {
                    Plugin.Log.LogInfo($"Door held open for {list}: {id}");
                }
            }
            return waiting.Count == 0;
        }

        // Returns false when the game's own close must be held back
        internal bool OnLocalClose(UT_Door door)
        {
            if (!door.IsOpen())
            {
                return true;
            }
            string id = DoorId(door);
            if (ByPlayerControl(door))
            {
                // A lever, button or crank shut this door
                Forget(id);
                return true;
            }
            if (ZoneSync.Applying)
            {
                // A teammate's room sequence shut it, not this player walking through: hold it, but don't count this player as through
                Hold(id);
                return false;
            }
            LocalPass(id);
            return false;
        }

        internal static int ControlDepth;
        private static float lastControlTime = float.MinValue;
        private static Vector3 lastControlPos;
        private const float ControlWindow = 12f;
        private const float ControlRange = 20f;

        internal static void NoteControl(Component control)
        {
            if (control == null)
            {
                return;
            }
            lastControlTime = Time.time;
            lastControlPos = control.transform.position;
        }

        private static bool ByPlayerControl(UT_Door door)
        {
            if (ZoneSync.Applying)
            {
                return false;
            }
            if (ControlDepth > 0 || ButtonSync.Applying)
            {
                return true;
            }
            return Time.time - lastControlTime < ControlWindow
                && Vector3.Distance(((Component)door).transform.position, lastControlPos) < ControlRange;
        }

        internal bool OnLocalCloseZone(UT_TriggerZone zone, Transform who)
        {
            string id = ZoneId(zone);
            zoneCache[id] = zone;
            if (extrasRun.Add(zone) && !IsGooZone(zone))
            {
                RunPart(zone, who, entering: true);
            }
            LocalPass(id);
            return false;
        }

        private static readonly HashSet<UT_TriggerZone> gooZones = new HashSet<UT_TriggerZone>();

        internal static bool IsGooZone(UT_TriggerZone zone) => zone != null && IsCloseZone(zone) && gooZones.Contains(zone);

        private static bool IsGooTarget(Object target)
        {
            if (target is UT_GooController || target is DEN_DeathFloor || target is UT_GooTakeover || target is UT_GooSpeedZone)
            {
                return true;
            }
            if (target is GameObject go)
            {
                string n = go.name.ToLowerInvariant();
                return n.Contains("goo") || n.Contains("mass") || go.GetComponentInChildren<UT_GooTakeover>(true) != null
                    || go.GetComponentInChildren<UT_GooController>(true) != null;
            }
            return false;
        }

        private static readonly HashSet<UT_TriggerZone> extrasRun = new HashSet<UT_TriggerZone>();

        private static readonly string[] DoorWords = { "door", "bulkhead", "blast", "hatch", "vent", "gate", "shutter", "airlock" };

        private static bool IsDoorListener(Object target, string method)
        {
            if (target == null)
            {
                return true;
            }
            if (target is UT_Door || target is Animator)
            {
                return true;
            }
            if (target is M_Level || target is UT_WorldLoaderController || target is UT_BranchGenerator)
            {
                return false;
            }
            string m = (method ?? "").ToLowerInvariant();
            if (m.Contains("close") || m.Contains("shut") || m.Contains("lock"))
            {
                return true;
            }
            Transform t = target is Component c ? c.transform : target is GameObject g ? g.transform : null;
            for (int depth = 0; t != null && depth < 3; t = t.parent, depth++)
            {
                string n = t.name.ToLowerInvariant();
                foreach (string w in DoorWords)
                {
                    if (n.Contains(w)) return true;
                }
            }
            return false;
        }

        private static bool IsWorldListener(Object target)
        {
            return target is M_Level || target is UT_WorldLoaderController || target is UT_BranchGenerator;
        }

        private enum Part { Door, Unload, World, Other }

        private static Part PartOf(Object target, string method)
        {
            if (IsDoorListener(target, method))
            {
                return Part.Door;
            }
            if (IsWorldListener(target))
            {
                string m = (method ?? "").ToLowerInvariant();
                return m.Contains("unload") || m.Contains("delete") || m.Contains("clear") || m.Contains("restart") || m.Contains("sendtoworldloader")
                    ? Part.Unload : Part.World;
            }
            return Part.Other;
        }

        // Runs only the close zone listeners that fit this phase
        private static void RunPart(UT_TriggerZone zone, Transform who, bool entering, bool restDone = false, bool whole = false)
        {
            UnityEngine.Events.UnityEventBase ev = zone.onEnter;
            if (ev == null)
            {
                return;
            }
            var muted = new List<int>();
            var states = new List<UnityEngine.Events.UnityEventCallState>();
            int kept = 0;
            for (int i = 0; i < ev.GetPersistentEventCount(); i++)
            {
                Part part = PartOf(ev.GetPersistentTarget(i), ev.GetPersistentMethodName(i));
                bool run = whole ? (restDone || part == Part.Door || part == Part.Other)
                    : entering ? (part == Part.World || part == Part.Other)
                    : restDone ? (part == Part.Door || part == Part.Unload)
                    : (part == Part.Door || part == Part.Other);
                if (run)
                {
                    kept++;
                    continue;
                }
                muted.Add(i);
                states.Add(ev.GetPersistentListenerState(i));
                ev.SetPersistentListenerState(i, UnityEngine.Events.UnityEventCallState.Off);
            }
            if (kept == 0)
            {
                Restore(ev, muted, states);
                return;
            }
            if (entering)
            {
                Plugin.Log.LogInfo($"Running the rest of a door trigger now ({kept} of {ev.GetPersistentEventCount()}): {ButtonSync.ObjectId(zone)}");
            }
            try
            {
                if (!entering)
                {
                    ButtonSync.RunShared(() => zone.onEnter.Invoke(who), zone.onEnter);
                }
                else
                {
                    zone.onEnter.Invoke(who);
                }
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning($"A door trigger failed here ({ButtonSync.ObjectId(zone)}): {e.Message}");
            }
            finally
            {
                Restore(ev, muted, states);
            }
        }

        private static void Restore(UnityEngine.Events.UnityEventBase ev, List<int> muted, List<UnityEngine.Events.UnityEventCallState> states)
        {
            for (int k = 0; k < muted.Count; k++)
            {
                ev.SetPersistentListenerState(muted[k], states[k]);
            }
        }

        private void LocalPass(string id)
        {
            NetSession net = NetSession.Instance;
            if (sentPass.Add(id))
            {
                net.Send(PacketType.DoorRequestClose, w => w.Write(id));
            }
            HostPass(id, NetSession.LocalId);
        }

        private SteamId lastHost;

        private void NoteHostChange()
        {
            NetSession net = NetSession.Instance;
            SteamId host = net.InLobby ? net.HostId : default;
            if (host != lastHost && lastHost.Value != 0 && net.IsHost && countdowns.Count > 0)
            {
                Plugin.Log.LogInfo($"Took over as host: carrying on {countdowns.Count} held door(s)");
            }
            lastHost = host;
        }

        private void Forget(string id)
        {
            countdowns.Remove(id);
            passed.Remove(id);
            sentPass.Remove(id);
            lastHeldFor.Remove(id);
        }

        private void Hold(string id)
        {
            if (!countdowns.ContainsKey(id))
            {
                countdowns[id] = Waiting;
                if (IsZone(id)) FindZone(id); else Find(id);
            }
        }

        internal void OnLocalOpen(UT_Door door)
        {
            string id = DoorId(door);
            Forget(id);
            NetSession.Instance.Send(PacketType.DoorOpen, w => w.Write(id));
        }

        private void HostPass(string id, SteamId who)
        {
            if (!passed.TryGetValue(id, out HashSet<SteamId> through))
            {
                passed[id] = through = new HashSet<SteamId>();
            }
            through.Add(who);
            if (!countdowns.ContainsKey(id))
            {
                countdowns[id] = Waiting;
                if (IsZone(id)) FindZone(id); else Find(id);
            }
        }

        private void HostStartGrace(string id)
        {
            NetSession net = NetSession.Instance;
            if (!net.IsHost)
            {
                return;
            }
            float delay = IsZone(id) && IsGooZone(FindZone(id)) ? 0f : CloseDelay;
            countdowns[id] = Time.unscaledTime + delay;
            Plugin.Log.LogInfo($"Everyone is through, door closing in {delay:0.#} s: {id}");
            net.Send(PacketType.DoorCountdown, w =>
            {
                w.Write(id);
                w.Write(delay);
            });
        }

        private void HandleCountdown(SteamId origin, System.IO.BinaryReader reader)
        {
            string id = reader.ReadString();
            float delay = reader.ReadSingle();
            if (origin == NetSession.Instance.HostId)
            {
                countdowns[id] = Time.unscaledTime + delay;
                if (IsZone(id)) FindZone(id); else Find(id);
                Plugin.Log.LogInfo($"Everyone is through, door closing in {delay:0.#} s: {id}");
            }
        }

        private void HandleClose(SteamId origin, System.IO.BinaryReader reader)
        {
            string id = reader.ReadString();
            if (origin == NetSession.Instance.HostId)
            {
                countdowns.Remove(id);
                ApplyClose(id);
            }
        }

        private void ApplyOpen(string id)
        {
            Forget(id);
            UT_Door door = Find(id);
            if (door == null || LaserFields.IsField(door))
            {
                return;
            }
            Applying = true;
            try
            {
                door.Open();
            }
            finally
            {
                Applying = false;
            }
        }

        private void ApplyClose(string id)
        {
            passed.Remove(id);
            sentPass.Remove(id);
            lastHeldFor.Remove(id);
            if (IsZone(id))
            {
                FireZone(id);
                return;
            }
            UT_Door door = Find(id);
            if (door == null)
            {
                return;
            }
            Applying = true;
            try
            {
                door.Close();
            }
            finally
            {
                Applying = false;
            }
        }

        private void FireZone(string id)
        {
            UT_TriggerZone zone = FindZone(id);
            if (zone == null)
            {
                return;
            }
            var hasRun = Traverse.Create(zone).Field("hasRun");
            if (zone.runOnce && hasRun.GetValue<bool>())
            {
                return;
            }
            Collider c = zone.GetComponent<Collider>();
            ENT_Player player = ENT_Player.playerObject;
            bool inside = false;
            if (c != null && player != null)
            {
                Bounds b = c.bounds;
                b.Expand(1f);
                inside = b.Contains(player.transform.position);
            }
            Transform who = inside ? player.transform : zone.transform;
            Plugin.Log.LogInfo("Door shutting now: " + id);
            Applying = true;
            ZoneSync.Applying = true;
            ButtonSync.Applying = true;
            try
            {
                hasRun.SetValue(true);
                bool restDone = extrasRun.Contains(zone);
                RunPart(zone, who, entering: false, restDone: restDone, whole: IsGooZone(zone));
                if (!zone.runOnce)
                {
                    extrasRun.Remove(zone);
                }
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning($"Couldn't shut the door here ({id}): {e.Message}");
            }
            finally
            {
                Applying = false;
                ZoneSync.Applying = false;
                ButtonSync.Applying = false;
            }
        }

        private static bool IsZone(string id) => id.StartsWith(ZonePrefix, System.StringComparison.Ordinal);

        internal static string ZoneId(UT_TriggerZone zone) => ZonePrefix + ButtonSync.ObjectId(zone);

        private UT_TriggerZone FindZone(string id, bool allowScan = true)
        {
            if (zoneCache.TryGetValue(id, out UT_TriggerZone cached) && cached != null)
            {
                return cached;
            }
            if (!allowScan)
            {
                return null;
            }
            foreach (UT_TriggerZone zone in Object.FindObjectsByType<UT_TriggerZone>(FindObjectsSortMode.None))
            {
                if (zone != null && IsCloseZone(zone))
                {
                    string zoneId = ZoneId(zone);
                    zoneCache[zoneId] = zone;
                    if (zoneId == id)
                    {
                        return zone;
                    }
                }
            }
            return null;
        }

        internal static bool IsCloseZone(UT_TriggerZone zone)
        {
            if (closeZones.TryGetValue(zone, out bool known))
            {
                return known;
            }
            bool result = false;
            string name = zone.name.ToLowerInvariant();
            if (name.Contains("close") || name.Contains("shut"))
            {
                M_Level level = zone.GetComponentInParent<M_Level>();
                Transform stop = level != null ? level.transform : null;
                int depth = 0;
                for (Transform t = zone.transform; t != null && t != stop && depth < 4; t = t.parent, depth++)
                {
                    string n = t.name.ToLowerInvariant();
                    if (n.Contains("door") || n.Contains("bulkhead") || n.Contains("blast") || n.Contains("hatch"))
                    {
                        result = true;
                        break;
                    }
                }
            }
            var listeners = new StringBuilder();
            if (zone.onEnter != null)
            {
                for (int i = 0; i < zone.onEnter.GetPersistentEventCount(); i++)
                {
                    Object target = zone.onEnter.GetPersistentTarget(i);
                    string method = zone.onEnter.GetPersistentMethodName(i) ?? "";
                    listeners.Append(' ').Append(target != null ? target.GetType().Name + "(" + target.name + ")" : "null").Append('.').Append(method);
                    if (target is UT_Door && (method == nameof(UT_Door.Close) || method == nameof(UT_Door.Toggle)))
                    {
                        result = true;
                    }
                    if (IsGooTarget(target))
                    {
                        result = true;
                        gooZones.Add(zone);
                    }
                }
            }
            closeZones[zone] = result;
            if (result)
            {
                Plugin.Log.LogInfo($"Door close zone found: {ButtonSync.ObjectId(zone)} ->{listeners}");
            }
            return result;
        }

        private UT_Door Find(string id, bool allowScan = true)
        {
            if (doorCache.TryGetValue(id, out UT_Door cached) && cached != null)
            {
                return cached;
            }
            if (!allowScan)
            {
                return null;
            }
            foreach (UT_Door door in Object.FindObjectsByType<UT_Door>(FindObjectsSortMode.None))
            {
                string doorId = DoorId(door);
                doorCache[doorId] = door;
                if (doorId == id)
                {
                    return door;
                }
            }
            return null;
        }

        public static string DoorId(UT_Door door)
        {
            Transform t = ((Component)door).transform;
            M_Level level = t.GetComponentInParent<M_Level>();
            Transform root = level != null ? ((Component)level).transform : null;
            var path = new StringBuilder();
            Transform cursor = t;
            while (cursor != null && cursor != root)
            {
                path.Insert(0, "/" + cursor.GetSiblingIndex() + cursor.name);
                cursor = cursor.parent;
            }
            if (root == null)
            {
                return ((Component)door).gameObject.scene.name + path;
            }
            int height = Mathf.RoundToInt(WorldSpace.ToShared(root.position).y);
            return root.name + "@" + height + path;
        }
    }

    [HarmonyPatch(typeof(UT_Door))]
    internal static class DoorPatches
    {
        private static bool Synced =>
            !DoorSync.Applying && !DoorSync.InDoorSelfUpdate
            && NetSession.InLobbyRun;

        [HarmonyPatch("Start")]
        [HarmonyPrefix]
        private static void StartPrefix() => DoorSync.InDoorSelfUpdate = true;

        [HarmonyPatch("Start")]
        [HarmonyFinalizer]
        private static void StartFinalizer() => DoorSync.InDoorSelfUpdate = false;

        [HarmonyPatch("FixedUpdate")]
        [HarmonyPrefix]
        private static void FixedUpdatePrefix() => DoorSync.InDoorSelfUpdate = true;

        [HarmonyPatch("FixedUpdate")]
        [HarmonyFinalizer]
        private static void FixedUpdateFinalizer() => DoorSync.InDoorSelfUpdate = false;

        [HarmonyPatch(nameof(UT_Door.Close))]
        [HarmonyPrefix]
        private static bool Close(UT_Door __instance)
        {
            return !Synced || GantryCells.IsSlot(__instance) || DoorSync.Instance.OnLocalClose(__instance);
        }

        [HarmonyPatch(nameof(UT_Door.Open))]
        [HarmonyPrefix]
        private static void Open(UT_Door __instance, bool ___open)
        {
            if (Synced && !___open && !LaserFields.IsField(__instance) && !GantryCells.IsSlot(__instance))
            {
                DoorSync.Instance.OnLocalOpen(__instance);
            }
        }
    }

    [HarmonyPatch]
    internal static class DoorControlPatches
    {
        private static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(CL_Button), nameof(CL_Button.Interact), new System.Type[0]);
            yield return AccessTools.Method(typeof(CL_HoldButton), nameof(CL_HoldButton.Interact), new System.Type[0]);
            yield return AccessTools.Method(typeof(CL_HoldButton), "Stop");
            yield return AccessTools.Method(typeof(CL_HoldButton), nameof(CL_HoldButton.StopInteract));
            yield return AccessTools.Method(typeof(CL_HoldButton), nameof(CL_HoldButton.Update));
            yield return AccessTools.Method(typeof(CL_HoldLever), "ResolveSnapping");
            yield return AccessTools.Method(typeof(UT_HandTrigger), "OnTriggerEnter");
        }

        [HarmonyPrefix]
        private static void Prefix(Component __instance, System.Reflection.MethodBase __originalMethod, object[] __args)
        {
            DoorSync.ControlDepth++;
            string name = __originalMethod.Name;
            if (name == nameof(CL_HoldButton.Update) || name == "ResolveSnapping")
            {
                return;
            }
            if (__instance is UT_HandTrigger && !(__args != null && __args.Length > 0 && __args[0] is Collider other && IsHand(other)))
            {
                return;
            }
            DoorSync.NoteControl(__instance);
        }

        private static bool IsHand(Collider other)
        {
            ObjectTagger tagger = other != null ? other.GetComponent<ObjectTagger>() : null;
            return tagger != null && tagger.HasTag("PlayerHand");
        }

        [HarmonyFinalizer]
        private static void Finalizer()
        {
            DoorSync.ControlDepth = Mathf.Max(0, DoorSync.ControlDepth - 1);
        }
    }
}
