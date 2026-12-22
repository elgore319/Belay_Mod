using System.Collections.Generic;
using System.IO;
using Belay.Net;
using Belay.Players;
using DarkMachine.AI;
using HarmonyLib;
using Steamworks;
using UnityEngine;

namespace Belay.World
{
    /// <summary>
    /// The host runs enemies: it streams nearby moving enemies about 10 times a second and other PCs hold their
    /// copy there (each copy still attacks on its own PC). On the host, enemies pick the nearest visible player,
    /// not just the host.
    /// </summary>
    public class EnemyMotion : MonoBehaviour
    {
        public static EnemyMotion Instance { get; private set; }

        private const float SendInterval = 0.1f;
        private const float FullRefresh = 1f;
        private const float Range = 100f;
        private const int MaxPerPacket = 40;
        private const int PerPacket = 10;
        private const float FollowTimeout = 1.5f;

        // Host
        private readonly Dictionary<AIGameEntity, int> netIds = new Dictionary<AIGameEntity, int>();
        private readonly Dictionary<AIGameEntity, (Vector3 pos, Quaternion rot, float time)> lastSent = new Dictionary<AIGameEntity, (Vector3, Quaternion, float)>();
        private int nextNetId = 1;
        private float nextSend;

        // Clients
        private class Follow
        {
            public AIGameEntity Enemy;
            public Rigidbody Body;
            public bool MadeKinematic;
            public Vector3 TargetShared;
            public Quaternion TargetRot;
            public float LastHeard;
            public float NextFind;
            /// <summary>Where this PC last put its copy. Smoothing starts here, not from wherever the game's own
            /// AI moved the copy this frame, so a copy that chases this PC's player can't creep off the host's
            /// spot (and shove climbers with a body nobody sees).</summary>
            public bool HasShown;
            public Vector3 ShownShared;
            public Quaternion ShownRot;
            public int Misses;
        }

        private readonly Dictionary<long, Follow> follows = new Dictionary<long, Follow>();

        /// <summary>Every enemy this PC holds where another PC says it is, for cheap per-physics-step checks.</summary>
        private static readonly HashSet<AIGameEntity> followed = new HashSet<AIGameEntity>();

        // Owners: a few creatures are tied to "the player" (vent hand, phage, tracker), so the host hands each to
        // the nearest living player's PC, which runs and streams it. The host runs the rest.
        private const float OwnerEvery = 0.5f;
        private const float OwnerSwitchMargin = 5f;
        private const float OwnerMinHold = 3f;
        private readonly Dictionary<AIGameEntity, ulong> owners = new Dictionary<AIGameEntity, ulong>();
        private readonly Dictionary<AIGameEntity, float> ownerSince = new Dictionary<AIGameEntity, float>();
        private float nextOwnerCheck;

        internal static bool Owned(AIGameEntity e) => e is DEN_VentThing || e is DEN_Phage || e is DEN_Tracker;

        /// <summary>True when this PC runs (and streams) this enemy.</summary>
        internal bool RunsHere(AIGameEntity e)
        {
            if (owners.TryGetValue(e, out ulong owner) && owner != 0)
            {
                return owner == NetSession.LocalId.Value;
            }
            return NetSession.Instance.IsHost;
        }
        private int runId;

        private void Awake()
        {
            Instance = this;
        }

        private void Start()
        {
            NetSession.Instance.On(PacketType.EnemyStates, HandleStates);
            NetSession.Instance.On(PacketType.EnemyOwner, HandleOwner);
        }

        private static bool Live => NetSession.InLobbyRun && EnemySync.Instance != null;

        private void Update()
        {
            NetSession net = NetSession.Instance;
            if (net != null && net.InLobby && runId != net.CurrentRun.RunId)
            {
                runId = net.CurrentRun.RunId;
                ReleaseAll();
                netIds.Clear();
                lastSent.Clear();
                owners.Clear();
                ownerSince.Clear();
            }
            if (!Live)
            {
                ReleaseAll();
                return;
            }
            if (net.IsHost && Time.unscaledTime >= nextOwnerCheck)
            {
                nextOwnerCheck = Time.unscaledTime + OwnerEvery;
                try { AssignOwners(); } catch (System.Exception e) { Plugin.Log.LogWarning("Enemy owners: " + e.Message); }
            }
            if (Time.unscaledTime >= nextSend)
            {
                nextSend = Time.unscaledTime + SendInterval;
                SendStates();
            }
        }

        // ---------------------------------------------------------------- Host

        private static List<Vector3> PlayerSpots()
        {
            var spots = new List<Vector3>();
            if (ENT_Player.playerObject != null)
            {
                spots.Add(ENT_Player.playerObject.transform.position);
            }
            foreach (RemotePlayer remote in PlayerSync.Instance.Remotes.Values)
            {
                if (remote != null)
                {
                    spots.Add(remote.LocalPosition);
                }
            }
            return spots;
        }

        private void SendStates()
        {
            List<Vector3> players = PlayerSpots();
            var batch = new List<(AIGameEntity e, float d)>();
            foreach (AIGameEntity e in EnemySync.Instance.Known())
            {
                if (!e.gameObject.activeInHierarchy || EnemyTargets.Personal(e) || CreatureSync.Handles(e) || !RunsHere(e))
                {
                    continue;
                }
                float nearest = float.MaxValue;
                foreach (Vector3 p in players)
                {
                    nearest = Mathf.Min(nearest, (p - e.transform.position).sqrMagnitude);
                }
                if (nearest > Range * Range)
                {
                    continue;
                }
                Vector3 pos = e.transform.position;
                Quaternion rot = e.transform.rotation;
                if (lastSent.TryGetValue(e, out var last) && Time.unscaledTime - last.time < FullRefresh
                    && (last.pos - pos).sqrMagnitude < 0.0004f && Quaternion.Angle(last.rot, rot) < 1f)
                {
                    continue; // hasn't moved: nothing to say (barnacles, turrets, sleepers)
                }
                batch.Add((e, nearest));
            }
            if (batch.Count == 0)
            {
                return;
            }
            batch.Sort((a, b) => a.d.CompareTo(b.d));
            int total = Mathf.Min(batch.Count, MaxPerPacket);
            // Small packets: unreliable Steam packets must stay under about 1200 bytes.
            for (int start = 0; start < total; start += PerPacket)
            {
                SendChunk(batch, start, Mathf.Min(PerPacket, total - start));
            }
        }

        private void SendChunk(List<(AIGameEntity e, float d)> batch, int start, int count)
        {
            NetSession.Instance.Send(PacketType.EnemyStates, w =>
            {
                w.Write((byte)count);
                for (int i = start; i < start + count; i++)
                {
                    AIGameEntity e = batch[i].e;
                    if (!netIds.TryGetValue(e, out int id))
                    {
                        id = nextNetId++;
                        netIds[e] = id;
                    }
                    Vector3 pos = e.transform.position;
                    Quaternion rot = e.transform.rotation;
                    lastSent[e] = (pos, rot, Time.unscaledTime);
                    w.Write(id);
                    w.Write(EnemySync.KindOf(e));
                    w.WriteVector(EnemySync.Instance.SpawnOf(e));
                    w.WriteVector(WorldSpace.ToShared(pos));
                    w.Write(rot.x); w.Write(rot.y); w.Write(rot.z); w.Write(rot.w);
                }
            }, reliable: false);
        }

        /// <summary>
        /// Host only: after an enemy picks a target, swap to a visible teammate if one is closer than the host.
        /// </summary>
        internal static void ConsiderTeammates(AITargetComponent component, Vector3 pos, float radius, AISightComponent sight, Transform self)
        {
            if (!Live || !NetSession.Instance.IsHost || component == null)
            {
                return;
            }
            ENT_Player player = ENT_Player.playerObject;
            Transform current = component.target.targetTransform;
            bool currentIsHost = current != null && player != null && (current == player.transform || current.IsChildOf(player.transform));
            if (current != null && !currentIsHost)
            {
                return; // chasing something else entirely (an item, another creature): leave it
            }
            float best = current != null ? Vector3.Distance(pos, current.position) : radius;
            RemoteBody pick = null;
            foreach (RemoteBody body in RemoteBody.All)
            {
                if (body == null || body.Owner == null || body.Owner.Latest.Dead || !body.Collider.enabled)
                {
                    continue;
                }
                float d = Vector3.Distance(pos, body.transform.position);
                if (d >= best)
                {
                    continue;
                }
                if (sight != null && !sight.CanSeeTarget(body.transform, checkMemory: true))
                {
                    continue;
                }
                best = d;
                pick = body;
            }
            if (pick == null)
            {
                return;
            }
            bool had = component.HasTarget();
            component.target.targetTransform = pick.transform;
            component.target.targetTagger = pick.GetComponent<ObjectTagger>();
            component.target.targetEntity = null;
            if (!had)
            {
                component._OnTargetFound?.Invoke();
            }
        }

        // ---------------------------------------------------------------- Clients

        // ---------------------------------------------------------------- Owners

        private void AssignOwners()
        {
            foreach (AIGameEntity e in EnemySync.Instance.Known())
            {
                if (!Owned(e) || !e.gameObject.activeInHierarchy)
                {
                    continue;
                }
                Vector3 pos = e.transform.position;
                ulong current = owners.TryGetValue(e, out ulong o) ? o : NetSession.LocalId.Value;
                float currentDist = float.MaxValue;
                ulong best = current;
                float bestDist = float.MaxValue;
                ENT_Player me = ENT_Player.playerObject;
                void Consider(ulong id, Vector3 at)
                {
                    float d = Vector3.Distance(pos, at);
                    if (id == current) currentDist = d;
                    if (d < bestDist) { bestDist = d; best = id; }
                }
                if (me != null && !me.dead) Consider(NetSession.LocalId.Value, me.transform.position);
                foreach (RemotePlayer remote in PlayerSync.Instance.Remotes.Values)
                {
                    if (remote != null && !remote.Latest.Dead && !remote.Ghost && Time.unscaledTime - remote.LastReceived <= 3f && !NetSession.Instance.IsLocalBot(remote.SteamId))
                    {
                        Consider(remote.SteamId.Value, remote.LocalPosition);
                    }
                }
                if (bestDist == float.MaxValue && current != NetSession.LocalId.Value)
                {
                    // Whoever ran it left or died and nobody else is around: the host takes it back, so it
                    // doesn't freeze on every PC waiting for a player who's gone.
                    best = NetSession.LocalId.Value;
                }
                else if (best == current || bestDist == float.MaxValue)
                {
                    if (!owners.ContainsKey(e)) owners[e] = current;
                    continue;
                }
                if (VentHandSync.Holding(e))
                {
                    continue; // never hand it over while it's holding someone
                }
                bool held = ownerSince.TryGetValue(e, out float since) && Time.unscaledTime - since < OwnerMinHold;
                if (currentDist != float.MaxValue && (held || bestDist > currentDist - OwnerSwitchMargin))
                {
                    continue; // the current one is about as close, or only just took over
                }
                SetOwner(e, best);
                ulong pick = best;
                Vector3 spawn = EnemySync.Instance.SpawnOf(e);
                Vector3 now = WorldSpace.ToShared(pos);
                string kind = EnemySync.KindOf(e);
                NetSession.Instance.Send(PacketType.EnemyOwner, w =>
                {
                    w.Write(kind);
                    w.WriteVector(spawn);
                    w.WriteVector(now);
                    w.Write(pick);
                });
            }
        }

        private void SetOwner(AIGameEntity e, ulong owner)
        {
            owners[e] = owner;
            ownerSince[e] = Time.unscaledTime;
            Plugin.Log.LogInfo($"{EnemySync.KindOf(e)} is now run by {(owner == NetSession.LocalId.Value ? "this PC" : NetSession.NameOf(new SteamId { Value = owner }))}");
            if (owner == NetSession.LocalId.Value)
            {
                // It's ours now: stop copying it and let our own copy act.
                foreach (Follow f in follows.Values)
                {
                    if (f.Enemy == e) Release(f);
                }
            }
        }

        private void HandleOwner(SteamId origin, BinaryReader r)
        {
            string kind = r.ReadString();
            Vector3 spawn = r.ReadVector();
            Vector3 now = r.ReadVector();
            ulong owner = r.ReadUInt64();
            if (origin != NetSession.Instance.HostId || NetSession.Instance.IsHost || !Live)
            {
                return;
            }
            AIGameEntity e = EnemySync.Instance.Find(kind, spawn, now);
            if (e != null && !e.dead)
            {
                SetOwner(e, owner);
            }
        }

        // ---------------------------------------------------------------- Copying

        private void HandleStates(SteamId origin, BinaryReader r)
        {
            if (origin == NetSession.LocalId || !Live)
            {
                return;
            }
            // The host sends everything it runs; a teammate only sends the creatures it was handed.
            bool fromHost = origin == NetSession.Instance.HostId;
            int count = r.ReadByte();
            for (int i = 0; i < count; i++)
            {
                int rawId = r.ReadInt32();
                string kind = r.ReadString();
                Vector3 spawn = r.ReadVector();
                Vector3 now = r.ReadVector();
                var rot = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                long id = ((long)(origin.Value & 0xFFFFFFFF) << 32) | (uint)rawId;
                if (!follows.TryGetValue(id, out Follow f))
                {
                    f = new Follow();
                    follows[id] = f;
                }
                if (f.Enemy != null && (RunsHere(f.Enemy) || (!fromHost && (!owners.TryGetValue(f.Enemy, out ulong ow) || ow != origin.Value))))
                {
                    continue; // we run it ourselves, or this sender doesn't
                }
                if (f.Enemy == null)
                {
                    if (Time.unscaledTime < f.NextFind)
                    {
                        continue;
                    }
                    // A miss scans every enemy in the scene. In the Nest the host streams many enemies this PC
                    // never built, so back off on repeated misses and spread the retries over frames instead of
                    // rescanning for all of them in the same frame every 2 seconds.
                    f.NextFind = Time.unscaledTime + Mathf.Min(2f * (1 << Mathf.Min(f.Misses, 3)), 10f) + Random.value;
                    AIGameEntity found = EnemySync.Instance.Find(kind, spawn, now);
                    if (found == null || found.dead || IsFollowed(found) || CreatureSync.Handles(found))
                    {
                        f.Misses++;
                        continue;
                    }
                    f.Misses = 0;
                    f.Enemy = found;
                    f.Body = found.GetComponent<Rigidbody>();
                    followed.Add(found);
                    Plugin.Log.LogInfo($"Following {(fromHost ? "the host's" : NetSession.NameOf(origin) + "'s")} {kind}");
                }
                f.TargetShared = now;
                f.TargetRot = rot;
                f.LastHeard = Time.unscaledTime;
            }
        }

        /// <summary>True when this PC holds its copy of this enemy where another PC says it is.</summary>
        internal bool IsFollowed(AIGameEntity e) => e != null && followed.Contains(e);

        /// <summary>
        /// True when this PC's copy of this enemy is being held where another PC says it is, so its own flying
        /// code should stay out of the way (see <see cref="FollowedFlierPatches"/>).
        /// </summary>
        internal static bool Held(Component c) => followed.Count > 0 && c is AIGameEntity e && followed.Contains(e);

        private void LateUpdate()
        {
            if (follows.Count == 0 || !Live)
            {
                return;
            }
            float dt = Mathf.Max(Time.deltaTime, 0.0001f);
            List<long> done = null;
            foreach (var pair in follows)
            {
                Follow f = pair.Value;
                if (f.Enemy == null)
                {
                    if (Time.unscaledTime - f.LastHeard > 10f)
                    {
                        (done ?? (done = new List<long>())).Add(pair.Key);
                    }
                    continue;
                }
                if (f.Enemy.dead || Time.unscaledTime - f.LastHeard > FollowTimeout || RunsHere(f.Enemy))
                {
                    Release(f);
                    (done ?? (done = new List<long>())).Add(pair.Key);
                    continue;
                }
                followed.Add(f.Enemy);
                if (f.Body != null && !f.Body.isKinematic)
                {
                    f.Body.isKinematic = true;
                    f.MadeKinematic = true;
                }
                Transform t = f.Enemy.transform;
                Vector3 target = WorldSpace.ToLocal(f.TargetShared);
                Vector3 from = f.HasShown ? WorldSpace.ToLocal(f.ShownShared) : t.position;
                Quaternion fromRot = f.HasShown ? f.ShownRot : t.rotation;
                Vector3 pos = (from - target).sqrMagnitude > 64f ? target : Vector3.Lerp(from, target, 1f - Mathf.Exp(-15f * dt));
                Quaternion rot = Quaternion.Slerp(fromRot, f.TargetRot, 1f - Mathf.Exp(-15f * dt));
                t.SetPositionAndRotation(pos, rot);
                f.HasShown = true;
                f.ShownShared = WorldSpace.ToShared(pos);
                f.ShownRot = rot;
                if (f.Body != null)
                {
                    f.Body.position = pos;
                    f.Body.rotation = rot;
                }
            }
            if (done != null)
            {
                foreach (long id in done)
                {
                    follows.Remove(id);
                }
            }
        }

        private static void Release(Follow f)
        {
            if (!ReferenceEquals(f.Enemy, null))
            {
                followed.Remove(f.Enemy);
            }
            if (f.Body != null && f.MadeKinematic)
            {
                f.Body.isKinematic = false;
            }
            f.MadeKinematic = false;
        }

        private void ReleaseAll()
        {
            foreach (Follow f in follows.Values)
            {
                Release(f);
            }
            follows.Clear();
            followed.Clear();
        }
    }

    [HarmonyPatch(typeof(AITargetComponent), nameof(AITargetComponent.CheckForTarget))]
    internal static class EnemyTargetPatch
    {
        [HarmonyPostfix]
        private static void Postfix(AITargetComponent __instance, Vector3 pos, float scanRadius, AISightComponent sightComponent, Transform self)
        {
            try
            {
                EnemyMotion.ConsiderTeammates(__instance, pos, scanRadius, sightComponent, self);
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("Couldn't point an enemy at a teammate: " + e.Message);
            }
        }
    }
}
