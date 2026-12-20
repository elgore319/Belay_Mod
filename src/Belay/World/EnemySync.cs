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
    /// Shared enemies: hits add up across PCs and a death on one PC is a death on all. Enemies are matched by kind
    /// and spawn spot, falling back to the nearest of that kind near the hit. Roaches are left alone (they're your
    /// own money).
    /// </summary>
    public class EnemySync : MonoBehaviour
    {
        public static EnemySync Instance { get; private set; }

        internal static bool Applying;

        private class Entry
        {
            public AIGameEntity Enemy;
            public string Kind;
            public Vector3 SpawnShared;
        }

        private readonly Dictionary<AIGameEntity, Entry> entries = new Dictionary<AIGameEntity, Entry>();
        private int runId;

        private void Awake()
        {
            Instance = this;
        }

        private void Start()
        {
            NetSession.Instance.On(PacketType.EnemyHurt, HandleHurt);
            NetSession.Instance.On(PacketType.EnemyKilled, HandleKilled);
            NetSession.Instance.On(PacketType.EnemyHit, HandleHit);
        }

        internal static bool Live => Instance != null && NetSession.InLobbyRun && !Applying;

        private void Update()
        {
            NetSession net = NetSession.Instance;
            if (net != null && net.InLobby && runId != net.CurrentRun.RunId)
            {
                runId = net.CurrentRun.RunId;
                entries.Clear();
                killSent.Clear();
            }
        }

        internal static bool Tracked(GameEntity e) => e is AIGameEntity && !(e is DEN_Roach) && !BindingHunter.Is(e);

        internal static string KindOf(GameEntity e) => e.name.Replace("(Clone)", "").Trim();

        internal void Track(AIGameEntity enemy) => Register(enemy);

        /// <summary>Where this enemy spawned, in shared space.</summary>
        internal Vector3 SpawnOf(AIGameEntity enemy) => Register(enemy).SpawnShared;

        /// <summary>Every live enemy this PC knows about.</summary>
        internal IEnumerable<AIGameEntity> Known()
        {
            foreach (AIGameEntity e in entries.Keys)
            {
                if (e != null && !e.dead)
                {
                    yield return e;
                }
            }
        }

        private Entry Register(AIGameEntity enemy)
        {
            if (entries.TryGetValue(enemy, out Entry known))
            {
                return known;
            }
            var entry = new Entry { Enemy = enemy, Kind = KindOf(enemy), SpawnShared = WorldSpace.ToShared(enemy.transform.position) };
            entries[enemy] = entry;
            return entry;
        }

        /// <summary>The same enemy here: same kind, spawned at (nearly) the same spot, or else nearest to where it was.</summary>
        internal AIGameEntity Find(string kind, Vector3 spawnShared, Vector3 nowShared, bool allowDead = false)
        {
            AIGameEntity bySpawn = null, byNow = null;
            float bestSpawn = 2.5f, bestNow = 5f, bySpawnNow = float.MaxValue;
            var stale = new List<AIGameEntity>();
            foreach (var pair in entries)
            {
                Entry e = pair.Value;
                if (pair.Key == null)
                {
                    stale.Add(pair.Key);
                    continue;
                }
                // For a kill, a dead one still matches (the teammate's late kill is for it, not a live
                // neighbour); an alive one wins a tie. A thief that grabbed someone is hidden for good.
                if (e.Kind != kind || pair.Key.dead && !allowDead || !pair.Key.dead && !pair.Key.gameObject.activeSelf && pair.Key is DEN_Hopper_Thief)
                {
                    continue;
                }
                float dn = Vector3.Distance(WorldSpace.ToShared(pair.Key.transform.position), nowShared);
                float ds = Vector3.Distance(e.SpawnShared, spawnShared);
                if (pair.Key.dead)
                {
                    ds += 0.3f;
                    dn += 0.3f;
                }
                // Several from one spawner share a spawn spot: among those, the one nearest where it is now.
                if (ds < bestSpawn - 0.25f || Mathf.Abs(ds - bestSpawn) <= 0.25f && bySpawn != null && dn < bySpawnNow
                    || bySpawn == null && ds < bestSpawn)
                {
                    bestSpawn = Mathf.Min(ds, bestSpawn);
                    bySpawn = pair.Key;
                    bySpawnNow = dn;
                }
                if (dn < bestNow)
                {
                    bestNow = dn;
                    byNow = pair.Key;
                }
            }
            foreach (AIGameEntity s in stale)
            {
                entries.Remove(s);
            }
            if (bySpawn != null || byNow != null)
            {
                return bySpawn ?? byNow;
            }
            // Not tracked yet here: look through every enemy that's loaded.
            AIGameEntity best = null;
            float bestDist = 6f;
            foreach (AIGameEntity candidate in FindObjectsByType<AIGameEntity>(FindObjectsSortMode.None))
            {
                if (candidate == null || candidate.dead || !Tracked(candidate) || KindOf(candidate) != kind)
                {
                    continue;
                }
                Vector3 here = WorldSpace.ToShared(candidate.transform.position);
                float d = Mathf.Min(Vector3.Distance(here, spawnShared), Vector3.Distance(here, nowShared));
                if (entries.TryGetValue(candidate, out Entry known))
                {
                    d = Mathf.Min(d, Vector3.Distance(known.SpawnShared, spawnShared));
                }
                if (d < bestDist)
                {
                    bestDist = d;
                    best = candidate;
                }
            }
            if (best != null)
            {
                Register(best);
            }
            return best;
        }

        private static void WriteWho(BinaryWriter w, Entry e)
        {
            w.Write(e.Kind);
            w.WriteVector(e.SpawnShared);
            w.WriteVector(WorldSpace.ToShared(e.Enemy.transform.position));
        }

        // ---------------------------------------------------------------- Local events

        internal void OnLocalHurt(AIGameEntity enemy, float healthAfter)
        {
            Entry e = Register(enemy);
            NetSession.Instance.Send(PacketType.EnemyHurt, w =>
            {
                WriteWho(w, e);
                w.Write(healthAfter);
            });
        }

        // An override's Kill/Damage calls its base (also patched) while the enemy is still alive: send once.
        private readonly HashSet<AIGameEntity> killSent = new HashSet<AIGameEntity>();
        private Damageable.DamageInfo lastHitSent;

        internal void OnLocalKill(AIGameEntity enemy, string type)
        {
            if (enemy == null || !killSent.Add(enemy))
            {
                return;
            }
            Entry e = Register(enemy);
            Plugin.Log.LogInfo($"Enemy died here, sharing: {e.Kind}");
            NetSession.Instance.Send(PacketType.EnemyKilled, w =>
            {
                WriteWho(w, e);
                w.Write(type ?? "");
            });
        }

        /// <summary>
        /// Enemies whose hit does more than damage (turret knocked over, phage stunned, tracker scared, vent thing
        /// driven back, the Teeth and the Face driven off): the hit is replayed on every PC.
        /// </summary>
        internal void OnLocalHit(AIGameEntity enemy, Damageable.DamageInfo info)
        {
            if (ReferenceEquals(info, lastHitSent))
            {
                return; // the same hit passing down to the base class's Damage
            }
            lastHitSent = info;
            Entry e = Register(enemy);
            float amount = info.amount;
            string type = info.type ?? "";
            Vector3 at = WorldSpace.ToShared(info.position);
            NetSession.Instance.Send(PacketType.EnemyHit, w =>
            {
                WriteWho(w, e);
                w.Write(amount);
                w.Write(type);
                w.WriteVector(at);
            });
        }

        private void HandleHit(SteamId origin, BinaryReader r)
        {
            string kind = r.ReadString();
            Vector3 spawn = r.ReadVector();
            Vector3 now = r.ReadVector();
            float amount = r.ReadSingle();
            string type = r.ReadString();
            Vector3 at = r.ReadVector();
            if (!WorldSpace.Ready || origin == NetSession.LocalId)
            {
                return;
            }
            AIGameEntity enemy = Find(kind, spawn, now);
            if (enemy == null || enemy.dead)
            {
                return;
            }
            var info = new Damageable.DamageInfo
            {
                amount = amount,
                type = type,
                position = WorldSpace.ToLocal(at),
                tags = new List<string>(),
                // Something to run from: the hit's spot is the teammate, but the game wants an entity.
                sourceEntity = ENT_Player.playerObject,
            };
            Applying = true;
            try
            {
                enemy.Damage(info);
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning($"Couldn't replay a teammate's hit on {enemy.name}: {e.Message}");
            }
            finally
            {
                Applying = false;
            }
        }

        // ---------------------------------------------------------------- Teammates

        private void HandleHurt(SteamId origin, BinaryReader r)
        {
            string kind = r.ReadString();
            Vector3 spawn = r.ReadVector();
            Vector3 now = r.ReadVector();
            float health = r.ReadSingle();
            if (!WorldSpace.Ready || origin == NetSession.LocalId)
            {
                return;
            }
            AIGameEntity enemy = Find(kind, spawn, now);
            if (enemy == null || enemy.dead)
            {
                return;
            }
            var field = Traverse.Create(enemy).Field("health");
            float current = field.GetValue<float>();
            if (health < current)
            {
                field.SetValue(health);
            }
            if (health <= 0f)
            {
                KillHere(enemy, "belay-sync");
            }
        }

        private void HandleKilled(SteamId origin, BinaryReader r)
        {
            string kind = r.ReadString();
            Vector3 spawn = r.ReadVector();
            Vector3 now = r.ReadVector();
            string type = r.ReadString();
            if (!WorldSpace.Ready || origin == NetSession.LocalId)
            {
                return;
            }
            AIGameEntity enemy = Find(kind, spawn, now, allowDead: true);
            if (enemy == null)
            {
                Plugin.Log.LogInfo($"Teammate killed a {kind} that isn't here");
                return;
            }
            if (!enemy.dead)
            {
                Plugin.Log.LogInfo($"Teammate killed a {kind}");
                KillHere(enemy, string.IsNullOrEmpty(type) ? "belay-sync" : type);
            }
        }

        /// <summary>Kill type sent when a thief hopper grabbed a teammate: it's in their inventory now, so it just goes.</summary>
        internal const string ThiefTook = "belay-thief";

        private static void KillHere(AIGameEntity enemy, string type)
        {
            if (type == ThiefTook)
            {
                enemy.gameObject.SetActive(false);
                return;
            }
            Applying = true;
            try
            {
                enemy.Kill(type, null);
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning($"Couldn't kill {enemy.name} here: {e.Message}");
                enemy.gameObject.SetActive(false);
            }
            finally
            {
                Applying = false;
            }
        }
    }

    [HarmonyPatch]
    internal static class EnemySyncPatches
    {
        // Remember where each enemy spawned, before it moves.
        [HarmonyPatch(typeof(GameEntity), nameof(GameEntity.Start))]
        [HarmonyPrefix]
        private static void EntityStart(GameEntity __instance)
        {
            // Levels generated as the run loads start their enemies before the player exists, so this
            // doesn't wait for the world to be ready (the world offset is still zero then).
            if (EnemySync.Instance != null && !EnemySync.Applying && NetSession.Instance != null && NetSession.Instance.InLobby
                && EnemySync.Tracked(__instance))
            {
                EnemySync.Instance.Track((AIGameEntity)__instance);
            }
        }

        [HarmonyPatch(typeof(GameEntity), nameof(GameEntity.Damage))]
        [HarmonyPrefix]
        private static void DamagePrefix(GameEntity __instance, out float __state)
        {
            __state = __instance != null ? Traverse.Create(__instance).Field("health").GetValue<float>() : 0f;
        }

        /// <summary>Share hits the local player dealt; the kill itself goes out through Kill.</summary>
        [HarmonyPatch(typeof(GameEntity), nameof(GameEntity.Damage))]
        [HarmonyPostfix]
        private static void DamagePostfix(GameEntity __instance, Damageable.DamageInfo info, float __state)
        {
            if (!EnemySync.Live || !EnemySync.Tracked(__instance) || __instance.dead || info == null)
            {
                return;
            }
            ENT_Player player = ENT_Player.playerObject;
            bool fromMe = player != null && (info.sourceEntity == player
                || (info.sourceObject != null && info.sourceObject == player.gameObject) || info.HasTag("player"));
            float now = Traverse.Create(__instance).Field("health").GetValue<float>();
            if (fromMe && now < __state)
            {
                EnemySync.Instance.OnLocalHurt((AIGameEntity)__instance, now);
            }
        }

        // A few enemies override Kill without calling the base one, so they're patched too.
        [HarmonyPatch(typeof(GameEntity), nameof(GameEntity.Kill), new[] { typeof(string), typeof(Damageable.DamageInfo) })]
        [HarmonyPrefix]
        private static void KillPrefix(GameEntity __instance, string type)
        {
            if (EnemySync.Live && EnemySync.Tracked(__instance) && !__instance.dead)
            {
                try
                {
                    EnemySync.Instance.OnLocalKill((AIGameEntity)__instance, type);
                }
                catch (System.Exception e)
                {
                    Plugin.Log.LogWarning($"Enemy death not shared ({__instance.name}): {e.Message}");
                }
            }
        }
    }

    /// <summary>Enemies whose Damage doesn't go through GameEntity.Damage: their hits are replayed on every PC.</summary>
    [HarmonyPatch]
    internal static class EnemyHitOverridePatches
    {
        private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            var args = new[] { typeof(Damageable.DamageInfo) };
            yield return AccessTools.Method(typeof(DEN_Turret), nameof(DEN_Turret.Damage), args);
            yield return AccessTools.Method(typeof(DEN_Phage), nameof(DEN_Phage.Damage), args);
            yield return AccessTools.Method(typeof(DEN_Tracker), nameof(DEN_Tracker.Damage), args);
            yield return AccessTools.Method(typeof(DEN_VentThing), nameof(DEN_VentThing.Damage), args);
            yield return AccessTools.Method(typeof(DEN_Hunter), nameof(DEN_Hunter.Damage), args);
            yield return AccessTools.Method(typeof(DEN_Teeth), nameof(DEN_Teeth.Damage), args);
            yield return AccessTools.Method(typeof(DEN_Face), nameof(DEN_Face.Damage), args);
            // Core update: androids and drones (basic denizens), the gantry turret and the pseudopod.
            foreach (System.Type t in new[] { typeof(DEN_BasicDenizen), typeof(DEN_GantryTurret), typeof(DEN_Pseudopod) })
            {
                System.Reflection.MethodInfo m = AccessTools.DeclaredMethod(t, "Damage", args);
                if (m != null) yield return m;
            }
        }

        [HarmonyPrefix]
        private static void Prefix(GameEntity __instance, Damageable.DamageInfo info)
        {
            if (!EnemySync.Live || !EnemySync.Tracked(__instance) || __instance.dead || info == null)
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
            try
            {
                EnemySync.Instance.OnLocalHit((AIGameEntity)__instance, info);
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning($"Hit not shared ({__instance.name}): {e.Message}");
            }
        }
    }

    [HarmonyPatch]
    internal static class EnemyKillOverridePatches
    {
        private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            var args = new[] { typeof(string), typeof(Damageable.DamageInfo) };
            yield return AccessTools.Method(typeof(DEN_Bloodbug), nameof(DEN_Bloodbug.Kill), args);
            yield return AccessTools.Method(typeof(DEN_Mother), nameof(DEN_Mother.Kill), args);
            yield return AccessTools.Method(typeof(DEN_Turret), nameof(DEN_Turret.Kill), args);
            foreach (System.Type t in new[] { typeof(DEN_BasicDenizen), typeof(DEN_BasicDenizen_Flier), typeof(DEN_GantryTurret), typeof(DEN_Pseudopod) })
            {
                System.Reflection.MethodInfo m = AccessTools.DeclaredMethod(t, "Kill", args);
                if (m != null) yield return m;
            }
        }

        [HarmonyPrefix]
        private static void Prefix(GameEntity __instance, string type)
        {
            if (EnemySync.Live && EnemySync.Tracked(__instance) && !__instance.dead)
            {
                try
                {
                    EnemySync.Instance.OnLocalKill((AIGameEntity)__instance, type);
                }
                catch (System.Exception e)
                {
                    Plugin.Log.LogWarning($"Enemy death not shared ({__instance.name}): {e.Message}");
                }
            }
        }
    }

    /// <summary>
    /// The winter update's thief hopper jumps on a player and turns into an item in their inventory. Every PC has
    /// its own copy, so the others kept a live thief that could grab them too. When it grabs you, it's gone for
    /// everyone else.
    /// </summary>
    [HarmonyPatch(typeof(DEN_Hopper_Thief), nameof(DEN_Hopper_Thief.Attach))]
    internal static class ThiefHopperPatch
    {
        [HarmonyPostfix]
        private static void Postfix(DEN_Hopper_Thief __instance, GameEntity gameEntity)
        {
            if (!EnemySync.Live || gameEntity == null || gameEntity != ENT_Player.playerObject)
            {
                return;
            }
            try
            {
                EnemySync.Instance.OnLocalKill(__instance, EnemySync.ThiefTook);
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("Thief hopper grab not shared: " + e.Message);
            }
        }
    }
}
