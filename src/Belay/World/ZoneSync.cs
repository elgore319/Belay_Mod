using System.Collections.Generic;
using Belay.Net;
using Belay.Players;
using HarmonyLib;
using UnityEngine;

namespace Belay.World
{
    /// <summary>
    /// Scripted sequences in gated rooms (e.g. the Habitation elevator ride) start from one-shot trigger zones.
    /// Now such a zone waits until every living teammate is in the room and then fires on every PC. Listeners that
    /// act on the presser (camera, teleport, terminal) stay local. A few team-wide zones out in the levels (the
    /// Abyss nuclear failsafe) fire on every PC as soon as anyone walks in.
    /// </summary>
    public class ZoneSync : MonoBehaviour
    {
        public static ZoneSync Instance { get; private set; }

        private readonly Dictionary<UT_TriggerZone, Transform> waiting = new Dictionary<UT_TriggerZone, Transform>();
        private readonly List<KeyValuePair<UT_TriggerZone, Transform>> scratch = new List<KeyValuePair<UT_TriggerZone, Transform>>();

        internal static readonly AccessTools.FieldRef<UT_TriggerZone, bool> ZoneHasRun = AccessTools.FieldRefAccess<UT_TriggerZone, bool>("hasRun");

        internal static bool Applying;

        private void Awake()
        {
            Instance = this;
        }

        private void Start()
        {
            NetSession.Instance.On(PacketType.ZoneEntered, (origin, r) => Apply(r.ReadString()));
        }

        internal static bool Live => NetSession.InLobbyRun && !Applying;

        internal static bool Shared(UT_TriggerZone zone, out M_Level level)
        {
            level = DiverLink.LevelOf(zone);
            // The Hadal diver's zones (pull to the tail, enter the dive, exit) carry each player on their own ride:
            // sharing them marked them used on teammates' PCs without pulling anyone, which left them behind.
            return zone != null && zone.runOnce && !DiverLink.OnDiver(zone) && (InterludeGate.IsGatedRoom(level) || TeamSequence(zone));
        }

        /// <summary>Level zones whose sequence everyone sees: (zone name, level name prefix).</summary>
        private static readonly (string zone, string level)[] TeamSequences =
        {
            ("Nuke Trigger", "M4_Abyss"), // the Abyss nuclear failsafe
        };

        /// <summary>A one-shot level zone that starts a sequence for the whole team, right away.</summary>
        internal static bool TeamSequence(UT_TriggerZone zone)
        {
            if (zone == null || !zone.runOnce)
            {
                return false;
            }
            M_Level level = DiverLink.LevelOf(zone);
            string levelName = level != null ? level.name : "";
            foreach (var (zoneName, levelPrefix) in TeamSequences)
            {
                if (zone.name == zoneName && levelName.StartsWith(levelPrefix))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>The local player walked in. Returns false to hold the zone until the team is here.</summary>
        internal bool LocalEnter(UT_TriggerZone zone, Transform who, M_Level level)
        {
            if (TeamSequence(zone) && !InterludeGate.IsGatedRoom(level))
            {
                Broadcast(zone); // no waiting: it starts for everyone now
                return true;
            }
            List<string> missing = MissingFor(zone, level, out string where);
            if (missing.Count > 0)
            {
                waiting[zone] = who;
                // Waits quietly: no text on screen.
                return false;
            }
            waiting.Remove(zone);
            Broadcast(zone);
            return true;
        }

        /// <summary>
        /// Who the zone waits for: a door zone nobody, an elevator zone everyone standing in it, anything else the
        /// whole room.
        /// </summary>
        private static List<string> MissingFor(UT_TriggerZone zone, M_Level level, out string where)
        {
            InterludeGate.GateKind kind = InterludeGate.Classify(zone, level, zone.onEnter);
            if (kind == InterludeGate.GateKind.Free)
            {
                where = "the door";
                return new List<string>();
            }
            if (kind == InterludeGate.GateKind.Elevator)
            {
                where = "the elevator";
                Collider c = zone.GetComponent<Collider>();
                if (c != null)
                {
                    Bounds b = c.bounds;
                    b.Expand(3f);
                    return InterludeGate.Missing(p => b.Contains(p), level);
                }
            }
            where = "the room";
            return InterludeGate.Missing(level);
        }

        private void Broadcast(UT_TriggerZone zone)
        {
            string id = ButtonSync.ObjectId(zone);
            Plugin.Log.LogInfo("Room sequence started: " + id);
            NetSession.Instance.Send(PacketType.ZoneEntered, w => w.Write(id));
        }

        private void Update()
        {
            RetryMissed();
            if (waiting.Count == 0 || !Live)
            {
                if (!Live) waiting.Clear();
                return;
            }
            scratch.Clear();
            scratch.AddRange(waiting);
            foreach (var pair in scratch)
            {
                UT_TriggerZone zone = pair.Key;
                if (zone == null || !Shared(zone, out M_Level level) || ZoneHasRun(zone))
                {
                    waiting.Remove(zone);
                    continue;
                }
                if (!LocalStillInside(zone))
                {
                    waiting.Remove(zone);
                    continue;
                }
                if (MissingFor(zone, level, out _).Count == 0)
                {
                    waiting.Remove(zone);
                    Broadcast(zone);
                    Fire(zone, pair.Value);
                }
            }
        }

        private static bool LocalStillInside(UT_TriggerZone zone)
        {
            Collider c = zone.GetComponent<Collider>();
            ENT_Player player = ENT_Player.playerObject;
            if (c == null || player == null)
            {
                return false;
            }
            Bounds b = c.bounds;
            b.Expand(2f);
            return b.Contains(player.transform.position);
        }

        private static void Fire(UT_TriggerZone zone, Transform who)
        {
            ZoneHasRun(zone) = true;
            zone.onEnter?.Invoke(who != null ? who : zone.transform);
        }

        private static Dictionary<string, UT_TriggerZone> ZonesById()
        {
            var map = new Dictionary<string, UT_TriggerZone>();
            foreach (UT_TriggerZone zone in FindObjectsByType<UT_TriggerZone>(FindObjectsSortMode.None))
            {
                if (zone != null)
                {
                    string id = ButtonSync.ObjectId(zone);
                    if (!map.ContainsKey(id))
                    {
                        map[id] = zone;
                    }
                }
            }
            return map;
        }

        private bool Apply(string id, bool catchingUp = false, Dictionary<string, UT_TriggerZone> zones = null)
        {
            // Retrying missed sequences passes one shared lookup instead of scanning every zone per id.
            if (LoadGuard.Busy)
            {
                // Still building the map here: starting it now can hang the load. Replay it once the build is done.
                if (!missed.ContainsKey(id))
                {
                    Plugin.Log.LogInfo("Teammate started a sequence while the map is still loading here; starting it after: " + id);
                    missed[id] = Time.unscaledTime;
                }
                return false;
            }
            UT_TriggerZone zone = null;
            if (zones != null) zones.TryGetValue(id, out zone);
            else zone = IdLookup.Find<UT_TriggerZone>(id);
            if (zone != null)
            {
                if (ZoneHasRun(zone))
                {
                    return true;
                }
                waiting.Remove(zone);
                // Pass our own player only if we're standing in the zone too; otherwise the zone itself,
                // so nothing grabs a player who isn't there.
                Transform who = LocalStillInside(zone) ? ENT_Player.playerObject.transform : zone.transform;
                Applying = true;
                ButtonSync.Applying = true;
                try
                {
                    ZoneHasRun(zone) = true;
                    ButtonSync.RunShared(() => zone.onEnter?.Invoke(who), zone.onEnter);
                    Plugin.Log.LogInfo("Teammate started a room sequence: " + id);
                }
                catch (System.Exception e)
                {
                    Plugin.Log.LogWarning($"Teammate's room sequence failed here ({id}): {e.Message}");
                }
                finally
                {
                    Applying = false;
                    ButtonSync.Applying = false;
                }
                return true;
            }
            if (!catchingUp)
            {
                Plugin.Log.LogInfo("Teammate started a room sequence that isn't loaded here (will replay when it loads): " + id);
                missed[id] = Time.unscaledTime;
            }
            return false;
        }

        /// <summary>Room sequences that started before this level loaded here: replayed once it does.</summary>
        private readonly Dictionary<string, float> missed = new Dictionary<string, float>();
        private float nextRetry;
        private int retryStamp;
        private float lastFullRetry;

        private void RetryMissed()
        {
            if (missed.Count == 0 || Time.unscaledTime < nextRetry)
            {
                return;
            }
            nextRetry = Time.unscaledTime + 1f;
            if (LoadGuard.Busy)
            {
                return; // keep what was missed until the map is built
            }
            if (NetSession.Instance == null || !NetSession.Instance.InLobby || !CL_GameManager.IsInGame())
            {
                missed.Clear();
                return;
            }
            if (!WorldSpace.Ready)
            {
                return;
            }
            if (LoadGuard.Busy)
            {
                return;
            }
            // Only worth a full zone scan once something new has loaded (or now and then, for zones that switch on later).
            if (!LevelStamp.Due(ref retryStamp, ref lastFullRetry, 5f))
            {
                return;
            }
            Dictionary<string, UT_TriggerZone> zones = ZonesById();
            foreach (var pair in new List<KeyValuePair<string, float>>(missed))
            {
                if (Time.unscaledTime - pair.Value > 900f)
                {
                    missed.Remove(pair.Key);
                }
                else if (Apply(pair.Key, catchingUp: true, zones))
                {
                    missed.Remove(pair.Key);
                    Plugin.Log.LogInfo("Caught up on a teammate's earlier room sequence: " + pair.Key);
                }
            }
        }
    }

    [HarmonyPatch(typeof(UT_TriggerZone), "OnTriggerEnter")]
    internal static class ZoneSyncPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(UT_TriggerZone __instance, Collider other)
        {
            if (!ZoneSync.Live || ZoneSync.Instance == null || other == null || DoorSync.Applying)
            {
                return true;
            }
            bool closeZone = DoorSync.Instance != null && DoorSync.IsCloseZone(__instance);
            M_Level level = null;
            if (!closeZone && !ZoneSync.Shared(__instance, out level))
            {
                return true;
            }
            ENT_Player player = ENT_Player.playerObject;
            if (player == null || other.GetComponentInParent<ENT_Player>() != player)
            {
                return true; // not our player (items, creatures): leave it to the game
            }
            if (__instance.runOnce && ZoneSync.ZoneHasRun(__instance))
            {
                return true;
            }
            // Same test the zone itself makes, so we only act when it would really fire.
            ObjectTagger tagger = other.GetComponent<ObjectTagger>();
            if (tagger == null || !tagger.HasTagInList(__instance.entityTags)
                || (__instance.ignoreTags != null && __instance.ignoreTags.Length > 0 && tagger.HasTagInList(__instance.ignoreTags)))
            {
                return true;
            }
            if (closeZone)
            {
                // A door's close trigger: start the team's countdown instead of shutting it now.
                return DoorSync.Instance.OnLocalCloseZone(__instance, other.transform);
            }
            return ZoneSync.Instance.LocalEnter(__instance, other.transform, level);
        }
    }
}
