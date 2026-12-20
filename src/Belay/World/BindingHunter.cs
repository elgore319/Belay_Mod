using System.Collections.Generic;
using System.IO;
using Belay.Net;
using Belay.Players;
using HarmonyLib;
using Steamworks;
using UnityEngine;

namespace Belay.World
{
    /// <summary>
    /// The binding that sets the Hunter on you for the whole run (PerkModule_Hunted). Its Hunter used to exist only
    /// on the wearer's PC. Now the wearer's PC still runs it exactly like the game does, and streams it to everyone
    /// else, who see a copy that follows it. A copy only hurts or catches a player who wears that binding too; for
    /// everyone else it's harmless to touch. The normal Hunter (spawned by levels, run by the host) is left as it was:
    /// binding Hunters are kept out of its sync, its retargeting and the level's "spawn or teleport the Hunter" event.
    /// </summary>
    public class BindingHunter : MonoBehaviour
    {
        public static BindingHunter Instance { get; private set; }

        private const float SendInterval = 0.1f;
        private const float GoneAfter = 2.5f;

        /// <summary>Binding Hunters this PC runs for its own player.</summary>
        private static readonly HashSet<DEN_Hunter> Mine = new HashSet<DEN_Hunter>();

        /// <summary>Copies of teammates' binding Hunters.</summary>
        private static readonly HashSet<DEN_Hunter> Copies = new HashSet<DEN_Hunter>();

        private static float lastWornTick = -100f;
        private static string wornPerkId = "";

        private static bool Live => NetSession.InLobbyRun;

        /// <summary>A Hunter brought by the binding (this PC's own, or a copy of a teammate's).</summary>
        internal static bool Is(GameEntity e) => e is DEN_Hunter h && (Mine.Contains(h) || Copies.Contains(h));

        internal static bool IsCopy(GameEntity e) => e is DEN_Hunter h && Copies.Contains(h);

        /// <summary>This PC's player wears the binding right now.</summary>
        internal static bool LocalWears => Time.unscaledTime - lastWornTick < 1f;

        private readonly Dictionary<DEN_Hunter, int> netIds = new Dictionary<DEN_Hunter, int>();
        private int nextNetId = 1;
        private float nextSend;

        private class Copy
        {
            public ulong Owner;
            public int Id;
            public DEN_Hunter Hunter;
            public Rigidbody Body;
            public Vector3 Pos;
            public Quaternion Rot;
            public float Health;
            public float LastHeard;
            public float NextSpawnTry;
            public bool Placed;
            /// <summary>The wearer's Hunter is frozen by their level: it can't catch anyone.</summary>
            public bool Frozen;
        }

        private readonly Dictionary<(ulong, int), Copy> copies = new Dictionary<(ulong, int), Copy>();
        private readonly Dictionary<string, DEN_Hunter> prefabs = new Dictionary<string, DEN_Hunter>();
        private int runId;

        private void Awake()
        {
            Instance = this;
        }

        private void Start()
        {
            NetSession.Instance.On(PacketType.BindingHunters, HandleStates);
            NetSession.Instance.On(PacketType.BindingHunterHit, HandleHit);
        }

        private void Update()
        {
            NetSession net = NetSession.Instance;
            if (net != null && net.InLobby && runId != net.CurrentRun.RunId)
            {
                runId = net.CurrentRun.RunId;
                RemoveAllCopies();
                netIds.Clear();
            }
            Mine.RemoveWhere(h => h == null);
            if (!Live)
            {
                RemoveAllCopies();
                return;
            }
            if (Time.unscaledTime >= nextSend)
            {
                try { SendMine(); } catch (System.Exception e) { Plugin.Log.LogWarning("Binding Hunter: " + e.Message); }
            }
            try { CheckCopies(); } catch (System.Exception e) { Plugin.Log.LogWarning("Binding Hunter copies: " + e.Message); }
        }

        // ---------------------------------------------------------------- The wearer's PC

        /// <summary>Called after the binding's own Update: note that this player wears it, and which Hunter is its.</summary>
        internal static void AfterPerkUpdate(PerkModule_Hunted module, Denizen spawned)
        {
            lastWornTick = Time.unscaledTime;
            Perk perk = PerkOf(module);
            if (perk != null && !string.IsNullOrEmpty(perk.id))
            {
                wornPerkId = perk.id;
            }
            if (spawned is DEN_Hunter hunter && !hunter.dead && Mine.Add(hunter))
            {
                Plugin.Log.LogInfo("The binding's Hunter is after this player");
            }
        }

        private static readonly AccessTools.FieldRef<PerkModule, Perk> PerkField = AccessTools.FieldRefAccess<PerkModule, Perk>("perk");

        private static Perk PerkOf(PerkModule module)
        {
            try { return PerkField(module); } catch { return null; }
        }

        private void SendMine()
        {
            nextSend = Time.unscaledTime + SendInterval;
            if (Mine.Count == 0 || !WorldSpace.Ready)
            {
                return;
            }
            var list = new List<DEN_Hunter>();
            foreach (DEN_Hunter h in Mine)
            {
                if (h != null && !h.dead && h.isActiveAndEnabled) list.Add(h);
            }
            if (list.Count == 0)
            {
                return;
            }
            NetSession.Instance.Send(PacketType.BindingHunters, w =>
            {
                w.Write((byte)list.Count);
                foreach (DEN_Hunter h in list)
                {
                    if (!netIds.TryGetValue(h, out int id))
                    {
                        id = nextNetId++;
                        netIds[h] = id;
                    }
                    w.Write(id);
                    w.Write(wornPerkId ?? "");
                    w.Write(EnemySync.KindOf(h));
                    w.WriteVector(WorldSpace.ToShared(h.transform.position));
                    Quaternion r = h.transform.rotation;
                    w.Write(r.x); w.Write(r.y); w.Write(r.z); w.Write(r.w);
                    w.Write(h.health);
                }
                // Trailing (older versions stop reading before it): which of them are frozen by the level.
                foreach (DEN_Hunter h in list)
                {
                    w.Write(Frozen(h));
                }
            }, reliable: false);
        }

        /// <summary>A teammate hit their copy of this PC's binding Hunter: it takes the hit here.</summary>
        private void HandleHit(SteamId origin, BinaryReader r)
        {
            ulong owner = r.ReadUInt64();
            int id = r.ReadInt32();
            float amount = r.ReadSingle();
            string tag = r.ReadString();
            if (!Live || origin == NetSession.LocalId || owner != NetSession.LocalId.Value)
            {
                return;
            }
            foreach (var pair in netIds)
            {
                if (pair.Value != id || pair.Key == null || pair.Key.dead)
                {
                    continue;
                }
                EnemySync.Applying = true;
                try
                {
                    pair.Key.Damage(RebuildHit(amount, tag));
                }
                catch (System.Exception e)
                {
                    Plugin.Log.LogWarning("Couldn't hit the binding Hunter here: " + e.Message);
                }
                finally
                {
                    EnemySync.Applying = false;
                }
                return;
            }
        }

        private const string TagSeparator = "\u001f";

        private static Damageable.DamageInfo RebuildHit(float amount, string packed)
        {
            if (packed == null || !packed.Contains(TagSeparator))
            {
                return Damageable.DamageInfo.CreateDamageInfo(amount, packed ?? "");
            }
            string[] parts = packed.Split(new[] { TagSeparator }, System.StringSplitOptions.None);
            var info = Damageable.DamageInfo.CreateDamageInfo(amount, parts[0]);
            info.tags.Clear();
            for (int i = 1; i < parts.Length; i++)
            {
                if (!string.IsNullOrEmpty(parts[i])) info.tags.Add(parts[i]);
            }
            return info;
        }

        // ---------------------------------------------------------------- Everyone else

        private void HandleStates(SteamId origin, BinaryReader r)
        {
            if (origin == NetSession.LocalId || !Live)
            {
                return;
            }
            int count = r.ReadByte();
            var heard = new List<Copy>(count);
            for (int i = 0; i < count; i++)
            {
                int id = r.ReadInt32();
                string perkId = r.ReadString();
                string kindName = r.ReadString();
                Vector3 pos = r.ReadVector();
                Quaternion rot = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                float health = r.ReadSingle();
                if (!WorldSpace.Ready)
                {
                    continue;
                }
                var key = (origin.Value, id);
                if (!copies.TryGetValue(key, out Copy c))
                {
                    c = new Copy { Owner = origin.Value, Id = id };
                    copies[key] = c;
                }
                c.Pos = pos;
                c.Rot = rot;
                c.Health = health;
                c.LastHeard = Time.unscaledTime;
                heard.Add(c);
                if ((c.Hunter == null || c.Hunter.dead) && Time.unscaledTime >= c.NextSpawnTry)
                {
                    c.NextSpawnTry = Time.unscaledTime + 5f;
                    MakeCopy(c, perkId, kindName);
                }
            }
            bool flags = r.BaseStream.Position + heard.Count <= r.BaseStream.Length;
            for (int i = 0; i < heard.Count; i++)
            {
                heard[i].Frozen = flags && r.ReadBoolean();
            }
        }

        private static readonly AccessTools.FieldRef<DEN_Hunter, bool> FrozenField = AccessTools.FieldRefAccess<DEN_Hunter, bool>("frozen");

        internal static bool Frozen(DEN_Hunter h)
        {
            try { return FrozenField(h); } catch { return false; }
        }

        private static readonly List<UT_Hunter_Controller> controllers = new List<UT_Hunter_Controller>();
        private static float nextControllerScan;

        /// <summary>
        /// This PC's level keeps Hunters off the player here (a safety room, or a freeze or door block that
        /// would hold a Hunter at this spot). A copy isn't one of this PC's Hunters, so the level can't push it
        /// away: it just mustn't catch anyone there.
        /// </summary>
        internal static bool SafeHere(Vector3 player, Vector3 hunter)
        {
            if (Time.unscaledTime >= nextControllerScan)
            {
                nextControllerScan = Time.unscaledTime + 1f;
                controllers.Clear();
                controllers.AddRange(FindObjectsByType<UT_Hunter_Controller>(FindObjectsSortMode.None));
            }
            foreach (UT_Hunter_Controller c in controllers)
            {
                if (c == null || !c.active || !c.isActiveAndEnabled)
                {
                    continue;
                }
                Vector3 at = c.transform.position;
                float r = c.hunterActivationRadius;
                switch (c.currentCommand)
                {
                    case UT_Hunter_Controller.HunterCommand.safety:
                        if ((player - at).sqrMagnitude < r * r) return true;
                        break;
                    case UT_Hunter_Controller.HunterCommand.freeze:
                    case UT_Hunter_Controller.HunterCommand.doorBlock:
                        if ((hunter - at).sqrMagnitude <= r * r) return true;
                        break;
                }
            }
            return false;
        }

        private void MakeCopy(Copy c, string perkId, string kindName)
        {
            DEN_Hunter prefab = FindPrefab(perkId, kindName);
            if (prefab == null)
            {
                Plugin.Log.LogWarning("A teammate's binding Hunter isn't loaded here, so it can't be shown");
                return;
            }
            try
            {
                Vector3 at = WorldSpace.ToLocal(c.Pos);
                DEN_Hunter h = Instantiate(prefab, at, c.Rot);
                Copies.Add(h); // before its Start, so the enemy sync never counts it
                c.Hunter = h;
                c.Body = h.GetComponent<Rigidbody>();
                if (c.Body != null) c.Body.isKinematic = true;
                c.Placed = false;
                Plugin.Log.LogInfo("Showing " + NetSession.NameOf(new SteamId { Value = c.Owner }) + "'s binding Hunter here");
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("Couldn't show a teammate's binding Hunter: " + e.Message);
            }
        }

        private DEN_Hunter FindPrefab(string perkId, string kindName)
        {
            string key = perkId + "|" + kindName;
            if (prefabs.TryGetValue(key, out DEN_Hunter cached) && cached != null)
            {
                return cached;
            }
            DEN_Hunter found = null;
            // The binding itself names its Hunter.
            if (!string.IsNullOrEmpty(perkId))
            {
                try
                {
                    Perk perk = CL_AssetManager.GetPerkAsset(perkId);
                    if (perk != null && perk.modules != null)
                    {
                        foreach (PerkModule m in perk.modules)
                        {
                            if (m is PerkModule_Hunted hunted && hunted.huntEntity is DEN_Hunter h)
                            {
                                found = h;
                                break;
                            }
                        }
                    }
                }
                catch (System.Exception e)
                {
                    Plugin.Log.LogWarning("Couldn't look up the binding " + perkId + ": " + e.Message);
                }
            }
            if (found == null)
            {
                DEN_Hunter fallback = null;
                foreach (Object o in Resources.FindObjectsOfTypeAll(typeof(DEN_Hunter)))
                {
                    if (!(o is DEN_Hunter h) || h.gameObject.scene.IsValid())
                    {
                        continue; // something in the world, not a prefab
                    }
                    if (EnemySync.KindOf(h) == kindName)
                    {
                        found = h;
                        break;
                    }
                    fallback = fallback ?? h;
                }
                found = found ?? fallback;
            }
            if (found != null)
            {
                prefabs[key] = found;
            }
            return found;
        }

        private void CheckCopies()
        {
            if (copies.Count == 0)
            {
                return;
            }
            List<(ulong, int)> done = null;
            foreach (var pair in copies)
            {
                if (Time.unscaledTime - pair.Value.LastHeard > GoneAfter)
                {
                    RemoveCopy(pair.Value);
                    (done ??= new List<(ulong, int)>()).Add(pair.Key);
                }
            }
            if (done != null)
            {
                foreach (var key in done) copies.Remove(key);
            }
        }

        private void LateUpdate()
        {
            if (copies.Count == 0 || !Live)
            {
                return;
            }
            float k = 1f - Mathf.Exp(-15f * Mathf.Max(Time.deltaTime, 0.0001f));
            ENT_Player me = ENT_Player.playerObject;
            bool wears = LocalWears;
            foreach (Copy c in copies.Values)
            {
                DEN_Hunter h = c.Hunter;
                if (h == null || h.dead)
                {
                    continue;
                }
                try
                {
                    if (c.Body != null && !c.Body.isKinematic) c.Body.isKinematic = true;
                    Transform t = h.transform;
                    Vector3 target = WorldSpace.ToLocal(c.Pos);
                    bool snap = !c.Placed || (t.position - target).sqrMagnitude > 64f;
                    Vector3 pos = snap ? target : Vector3.Lerp(t.position, target, k);
                    Quaternion rot = snap ? c.Rot : Quaternion.Slerp(t.rotation, c.Rot, k);
                    t.SetPositionAndRotation(pos, rot);
                    if (c.Body != null)
                    {
                        c.Body.position = pos;
                        c.Body.rotation = rot;
                    }
                    h.health = Mathf.Min(c.Health, h.maxHealth);
                    if (snap && c.Placed) h.ResetSegments();
                    c.Placed = true;
                    // Only a player with the binding can be caught by it.
                    if (wears && !c.Frozen && me != null && !me.dead && Vector3.Distance(me.transform.position, pos) < 2f
                        && !SafeHere(me.transform.position, pos))
                    {
                        me.Kill(h.objectType);
                    }
                }
                catch (System.Exception e)
                {
                    Plugin.Log.LogWarning("Couldn't move a teammate's binding Hunter: " + e.Message);
                    RemoveCopy(c);
                }
            }
        }

        private static void RemoveCopy(Copy c)
        {
            DEN_Hunter h = c.Hunter;
            c.Hunter = null;
            if (h == null)
            {
                return;
            }
            Copies.Remove(h);
            Destroy(h.gameObject);
        }

        private void RemoveAllCopies()
        {
            if (copies.Count == 0)
            {
                return;
            }
            foreach (Copy c in copies.Values) RemoveCopy(c);
            copies.Clear();
        }

        // ---------------------------------------------------------------- Called from the patches

        private static readonly AccessTools.FieldRef<DEN_Hunter, bool> IsPrimary = AccessTools.FieldRefAccess<DEN_Hunter, bool>("isPrimary");

        /// <summary>
        /// A copy isn't one of this PC's Hunters: the level's Hunter events and screen effect ignore it, and the
        /// normal Hunter still spawns here as it would without it.
        /// </summary>
        internal static void AfterStart(DEN_Hunter h)
        {
            if (!Copies.Contains(h))
            {
                return;
            }
            DEN_Hunter.activeHunters?.Remove(h);
            IsPrimary(h) = false;
            if (h.screenEffectRoot != null && h.screenEffectRoot != h.gameObject)
            {
                h.screenEffectRoot.SetActive(false);
            }
        }

        /// <summary>This PC's player hit a copy: send the hit to the wearer's PC, where the real one is.</summary>
        internal static void OnCopyHit(DEN_Hunter h, Damageable.DamageInfo info)
        {
            if (Instance == null || !Live || EnemySync.Applying || info == null)
            {
                return;
            }
            ENT_Player player = ENT_Player.playerObject;
            bool fromMe = player != null && (info.sourceEntity == player
                || (info.sourceObject != null && info.sourceObject == player.gameObject) || info.HasTag("player"));
            if (!fromMe)
            {
                return;
            }
            foreach (Copy c in Instance.copies.Values)
            {
                if (c.Hunter != h)
                {
                    continue;
                }
                // The hit's type and every tag (multipliers, fire and buffs read later tags), in the one string the
                // packet has always carried.
                var parts = new List<string> { info.type ?? "" };
                if (info.tags != null) parts.AddRange(info.tags);
                string tag = string.Join(TagSeparator, parts);
                NetSession.Instance.Send(PacketType.BindingHunterHit, w =>
                {
                    w.Write(c.Owner);
                    w.Write(c.Id);
                    w.Write(info.amount);
                    w.Write(tag ?? "");
                });
                return;
            }
        }

        private static readonly List<DEN_Hunter> hiddenFromLevel = new List<DEN_Hunter>();

        /// <summary>The level's "spawn the Hunter, or move the one there is" only looks at normal Hunters.</summary>
        internal static void HideFromLevel()
        {
            hiddenFromLevel.Clear();
            if (!Live || DEN_Hunter.activeHunters == null)
            {
                return;
            }
            foreach (DEN_Hunter h in DEN_Hunter.activeHunters)
            {
                if (h != null && Is(h)) hiddenFromLevel.Add(h);
            }
            foreach (DEN_Hunter h in hiddenFromLevel) DEN_Hunter.activeHunters.Remove(h);
        }

        internal static void ShowToLevel()
        {
            if (hiddenFromLevel.Count == 0)
            {
                return;
            }
            foreach (DEN_Hunter h in hiddenFromLevel)
            {
                if (h != null && !DEN_Hunter.activeHunters.Contains(h)) DEN_Hunter.activeHunters.Add(h);
            }
            hiddenFromLevel.Clear();
        }
    }

    [HarmonyPatch]
    internal static class BindingHunterPatches
    {
        private static readonly AccessTools.FieldRef<PerkModule_Hunted, Denizen> Spawned = AccessTools.FieldRefAccess<PerkModule_Hunted, Denizen>("spawnedEntity");

        [HarmonyPatch(typeof(PerkModule_Hunted), nameof(PerkModule_Hunted.Update))]
        [HarmonyPostfix]
        private static void PerkUpdate(PerkModule_Hunted __instance)
        {
            try { BindingHunter.AfterPerkUpdate(__instance, Spawned(__instance)); }
            catch (System.Exception e) { Plugin.Log.LogWarning("Binding Hunter perk: " + e.Message); }
        }

        [HarmonyPatch(typeof(DEN_Hunter), nameof(DEN_Hunter.Start))]
        [HarmonyPostfix]
        private static void HunterStart(DEN_Hunter __instance)
        {
            try { BindingHunter.AfterStart(__instance); }
            catch (System.Exception e) { Plugin.Log.LogWarning("Binding Hunter start: " + e.Message); }
        }

        // A copy follows the wearer's Hunter and doesn't chase anyone itself.
        [HarmonyPatch(typeof(DEN_Hunter), "Movement")]
        [HarmonyPrefix]
        private static bool CopyMovement(DEN_Hunter __instance) => !BindingHunter.IsCopy(__instance);

        [HarmonyPatch(typeof(DEN_Hunter), "TrackPlayerPosition")]
        [HarmonyPrefix]
        private static bool CopyTrack(DEN_Hunter __instance) => !BindingHunter.IsCopy(__instance);

        /// <summary>Touching a copy only hurts a player who wears the binding.</summary>
        [HarmonyPatch(typeof(DEN_Hunter), "TargetCollisionCheck")]
        [HarmonyPrefix]
        private static bool CopyContact(DEN_Hunter __instance) => !BindingHunter.IsCopy(__instance) || BindingHunter.LocalWears;

        [HarmonyPatch(typeof(DEN_Hunter), nameof(DEN_Hunter.Damage))]
        [HarmonyPrefix]
        private static void CopyHit(DEN_Hunter __instance, Damageable.DamageInfo info)
        {
            if (!BindingHunter.IsCopy(__instance))
            {
                return;
            }
            try { BindingHunter.OnCopyHit(__instance, info); }
            catch (System.Exception e) { Plugin.Log.LogWarning("Binding Hunter hit: " + e.Message); }
        }

        [HarmonyPatch(typeof(UT_Hunter_Controller), nameof(UT_Hunter_Controller.SpawnOrTeleportHunters))]
        [HarmonyPrefix]
        private static void LevelHunterBefore() => BindingHunter.HideFromLevel();

        [HarmonyPatch(typeof(UT_Hunter_Controller), nameof(UT_Hunter_Controller.SpawnOrTeleportHunters))]
        [HarmonyFinalizer]
        private static void LevelHunterAfter() => BindingHunter.ShowToLevel();
    }
}
