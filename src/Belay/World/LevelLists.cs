using System.Collections.Generic;
using System.IO;
using Belay.Net;
using HarmonyLib;
using Steamworks;
using UnityEngine;

namespace Belay.World
{
    /// <summary>
    /// Each PC picks the next stretch of levels itself when its player gets near. The pick reads more than the
    /// seed: per-player stats and lifetime totals, run flags set by things only one player did, difficulty,
    /// best climb distance, and each region's own leftover level pool. So areas like the Nest could come out as
    /// different tilesets on different PCs.
    ///
    /// The terrain a stretch gets is decided by whoever builds it first, and every other PC builds exactly that.
    /// The host keeps the order: a teammate about to build a stretch nobody has built yet asks the host first and
    /// waits for the answer (a fraction of a second), so two players reaching the same spot together can't each
    /// pick their own. Builds are keyed by the build's seed, its place in its map branch and how many times the
    /// map was rebuilt this run, which every PC shares. Disk-save reloads are shared the same way.
    /// </summary>
    public class LevelLists : MonoBehaviour
    {
        public static LevelLists Instance { get; private set; }

        internal class Entry
        {
            public string Level;
            public string Region;
            public string Subregion;
            public bool Pausing;
        }

        /// <summary>The build running its first step right now (when the generator makes its list).</summary>
        internal class BuildContext
        {
            public string Key;
            public List<Entry> Team;
            public List<Entry> Raw;
            public int Depth;
        }

        internal static BuildContext Current;

        /// <summary>How long a build waits for the host before going ahead with this PC's own pick.</summary>
        private const float AskTimeout = 3f;
        /// <summary>How long the host holds a stretch for the teammate it let pick it.</summary>
        private const float GrantTimeout = 5f;

        private readonly Dictionary<string, List<Entry>> picks = new Dictionary<string, List<Entry>>();
        private readonly Dictionary<string, float> pickedAt = new Dictionary<string, float>();
        /// <summary>Host: stretches a teammate is picking right now, and when the host said go.</summary>
        private readonly Dictionary<string, KeyValuePair<SteamId, float>> claims = new Dictionary<string, KeyValuePair<SteamId, float>>();
        /// <summary>Client: stretches the host said this PC picks.</summary>
        private readonly HashSet<string> granted = new HashSet<string>();
        private int runId;

        /// <summary>Times the whole map was rebuilt this run (disk reloads); part of every build key.</summary>
        internal static int Epoch;

        /// <summary>Lobby key: "runId:epoch", the host's rebuild count for the current run.</summary>
        internal const string KeyEpoch = "belay_epoch";

        /// <summary>
        /// The rebuild count a fresh map starts at: 0 at the start of a run, or the team's count for a teammate
        /// joining (or rejoining) a run that was already rebuilt by a disk reload.
        /// </summary>
        internal static int TeamEpoch()
        {
            NetSession net = NetSession.Instance;
            if (net == null || !net.InLobby || net.IsHost)
            {
                return 0;
            }
            string raw = net.GetLobbyData(KeyEpoch);
            int colon = raw != null ? raw.IndexOf(':') : -1;
            if (colon > 0 && int.TryParse(raw.Substring(0, colon), out int run) && run == net.CurrentRun.RunId
                && int.TryParse(raw.Substring(colon + 1), out int epoch) && epoch > 0)
            {
                return epoch;
            }
            return 0;
        }

        private void Awake()
        {
            Instance = this;
        }

        private void Start()
        {
            NetSession.Instance.On(PacketType.LevelList, HandleList);
            NetSession.Instance.On(PacketType.LevelClaim, HandleClaim);
            NetSession.Instance.On(PacketType.LevelGrant, HandleGrant);
            NetSession.Instance.OnPeerHello += CatchUp;
        }

        private void Update()
        {
            NetSession net = NetSession.Instance;
            if (net != null && net.InLobby && runId != net.CurrentRun.RunId)
            {
                runId = net.CurrentRun.RunId;
                // Keys carry the run's seed, so old picks can't be mistaken for new ones. Keep anything from the
                // last few seconds: the new run's first picks can arrive before this PC sees the new run.
                float cutoff = Time.unscaledTime - 15f;
                var old = new List<string>();
                foreach (KeyValuePair<string, float> pair in pickedAt)
                {
                    if (pair.Value < cutoff) old.Add(pair.Key);
                }
                foreach (string key in old)
                {
                    picks.Remove(key);
                    pickedAt.Remove(key);
                }
                claims.Clear();
                granted.Clear();
            }
        }

        private void Store(string key, List<Entry> list)
        {
            picks[key] = list;
            pickedAt[key] = Time.unscaledTime;
        }

        /// <summary>
        /// Host: someone joined (or rejoined) mid-run with a fresh map. Send them every stretch picked so far, so
        /// they build the same levels as the team instead of picking their own.
        /// </summary>
        private void CatchUp(SteamId peer)
        {
            if (picks.Count == 0 || !NetSession.Instance.IsHost)
            {
                return;
            }
            foreach (KeyValuePair<string, List<Entry>> pair in picks)
            {
                SendList(peer, pair.Key, pair.Value);
            }
            Plugin.Log.LogInfo($"Sent {picks.Count} level pick(s) to a teammate who joined");
        }

        private static void SendList(SteamId? to, string key, List<Entry> mine)
        {
            System.Action<BinaryWriter> payload = w =>
            {
                w.Write(key);
                w.Write(mine.Count);
                foreach (Entry e in mine)
                {
                    w.Write(e.Level);
                    w.Write(e.Region);
                    w.Write(e.Subregion);
                    w.Write(e.Pausing);
                }
            };
            if (to.HasValue) NetSession.Instance.SendTo(to.Value, PacketType.LevelList, payload);
            else NetSession.Instance.Send(PacketType.LevelList, payload);
        }

        internal static bool Active
        {
            get
            {
                NetSession net = NetSession.Instance;
                return Instance != null && net != null && net.InLobby && net.Seed != 0;
            }
        }

        private void HandleList(SteamId origin, BinaryReader r)
        {
            string key = r.ReadString();
            int n = r.ReadInt32();
            var list = new List<Entry>(n);
            for (int i = 0; i < n; i++)
            {
                list.Add(new Entry { Level = r.ReadString(), Region = r.ReadString(), Subregion = r.ReadString(), Pausing = r.ReadBoolean() });
            }
            if (origin == NetSession.LocalId)
            {
                return;
            }
            NetSession net = NetSession.Instance;
            if (net.IsHost)
            {
                // A teammate built a stretch. The first pick the host hears of stands; pass it on to everyone.
                if (picks.TryGetValue(key, out List<Entry> first))
                {
                    if (!SameEntries(first, list))
                    {
                        Plugin.Log.LogWarning($"A teammate built {key} with different levels than the team's; sending them the team's");
                        SendList(origin, key, first);
                    }
                    return;
                }
                Store(key, list);
                claims.Remove(key);
                SendList(null, key, list);
                Plugin.Log.LogInfo($"Teammate picked {n} levels for build {key}; shared with the team");
                return;
            }
            // From the host, whose word is final.
            if (picks.TryGetValue(key, out List<Entry> had) && SameEntries(had, list))
            {
                return;
            }
            if (had != null)
            {
                Plugin.Log.LogWarning($"Build {key}: the team's levels differ from this PC's; using the team's from now on");
            }
            Store(key, list);
            Plugin.Log.LogInfo($"Team picked {n} levels for build {key}; building the same here when we get there");
        }

        /// <summary>Host: a teammate is about to build a stretch and asks who picks it.</summary>
        private void HandleClaim(SteamId origin, BinaryReader r)
        {
            string key = r.ReadString();
            if (!NetSession.Instance.IsHost)
            {
                return;
            }
            if (picks.TryGetValue(key, out List<Entry> team))
            {
                SendList(origin, key, team);
                return;
            }
            if (claims.TryGetValue(key, out KeyValuePair<SteamId, float> claim) && claim.Key != origin
                && Time.unscaledTime - claim.Value < GrantTimeout)
            {
                return; // someone else is picking it; everyone gets their pick when it comes in
            }
            claims[key] = new KeyValuePair<SteamId, float>(origin, Time.unscaledTime);
            NetSession.Instance.SendTo(origin, PacketType.LevelGrant, w => w.Write(key));
        }

        private void HandleGrant(SteamId origin, BinaryReader r)
        {
            string key = r.ReadString();
            if (origin == NetSession.Instance.HostId)
            {
                granted.Add(key);
            }
        }

        /// <summary>True while this PC should hold off building the stretch.</summary>
        private bool MustWait(string key)
        {
            if (picks.ContainsKey(key))
            {
                return false;
            }
            NetSession net = NetSession.Instance;
            if (net == null || !net.InLobby)
            {
                return false;
            }
            if (net.IsHost)
            {
                return claims.TryGetValue(key, out KeyValuePair<SteamId, float> claim) && Time.unscaledTime - claim.Value < GrantTimeout;
            }
            return !granted.Contains(key);
        }

        private static readonly AccessTools.FieldRef<WorldLoader, bool> LoadingField = AccessTools.FieldRefAccess<WorldLoader, bool>("loading");
        private static readonly AccessTools.FieldRef<WorldLoader, int> SeedField = AccessTools.FieldRefAccess<WorldLoader, int>("seed");

        /// <summary>
        /// Wraps one build: waits until it's known who picks this stretch, then runs the game's build with the
        /// team's list swapped in (or shares this PC's pick if it's first).
        /// </summary>
        internal System.Collections.IEnumerator Run(System.Collections.IEnumerator inner, string key, WorldLoader loader)
        {
            int seed = SeedField(loader);
            if (MustWait(key))
            {
                // Looks like a build in progress to the game, so it doesn't start this stretch twice meanwhile,
                // and to anything waiting for the load (a disk reload) so it doesn't go ahead early.
                LoadingField(loader) = true;
                WorldLoader.isLoaded = false;
                NetSession net = NetSession.Instance;
                if (!net.IsHost)
                {
                    net.SendTo(net.HostId, PacketType.LevelClaim, w => w.Write(key));
                }
                // The host holds a stretch for the teammate it let pick it for the whole grant, so it doesn't build
                // its own pick while that teammate's is on the way.
                float giveUp = Time.unscaledTime + (net.IsHost ? GrantTimeout : AskTimeout);
                while (MustWait(key) && Time.unscaledTime < giveUp && loader != null)
                {
                    yield return null;
                }
                if (loader == null)
                {
                    yield break;
                }
                if (MustWait(key))
                {
                    Plugin.Log.LogWarning($"No answer from the host about build {key}; building this PC's own pick");
                }
                SeedField(loader) = seed; // another build may have run meanwhile
            }
            granted.Remove(key);
            picks.TryGetValue(key, out List<Entry> team);
            var ctx = new BuildContext { Key = key, Team = team };
            bool more;
            Current = ctx;
            try
            {
                more = inner.MoveNext();
            }
            finally
            {
                Current = null;
            }
            if (ctx.Team == null && ctx.Raw != null && !picks.ContainsKey(key))
            {
                Store(key, ctx.Raw);
                SendList(null, key, ctx.Raw);
                if (NetSession.Instance.IsHost) claims.Remove(key);
            }
            while (more)
            {
                yield return inner.Current;
                more = inner.MoveNext();
            }
        }

        /// <summary>The generator just made a list for the running build: note it, or swap in the team's.</summary>
        internal static void OnList(BuildContext ctx, ref List<M_Level.LevelAssetHolder> list)
        {
            if (list == null)
            {
                return;
            }
            if (ctx.Team != null)
            {
                List<M_Level.LevelAssetHolder> built = Build(ctx.Team, list);
                if (built == null)
                {
                    Plugin.Log.LogWarning($"Couldn't build the team's levels for build {ctx.Key}; keeping this PC's own");
                    return;
                }
                if (!Same(ctx.Team, list))
                {
                    Plugin.Log.LogInfo($"Build {ctx.Key}: this PC picked {Names(list)}; using the team's {Names(built)}");
                }
                list = built;
                return;
            }
            // Copied now: a disk reload edits the list in place after this. The last list made is the one used.
            var mine = new List<Entry>(list.Count);
            foreach (M_Level.LevelAssetHolder h in list)
            {
                if (h == null) continue;
                mine.Add(new Entry
                {
                    Level = h.id ?? "",
                    Region = h.region != null ? h.region.name : "",
                    Subregion = h.subregion != null ? h.subregion.name : "",
                    Pausing = h.isPausingGeneration,
                });
            }
            ctx.Raw = mine;
        }

        private static bool SameEntries(List<Entry> a, List<Entry> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
            {
                if (!string.Equals(a[i].Level, b[i].Level, System.StringComparison.OrdinalIgnoreCase)
                    || a[i].Region != b[i].Region || a[i].Subregion != b[i].Subregion) return false;
            }
            return true;
        }

        private static bool Same(List<Entry> team, List<M_Level.LevelAssetHolder> list)
        {
            if (team.Count != list.Count) return false;
            for (int i = 0; i < team.Count; i++)
            {
                if (list[i] == null || !string.Equals(list[i].id, team[i].Level, System.StringComparison.OrdinalIgnoreCase)) return false;
            }
            return true;
        }

        private static string Names(List<M_Level.LevelAssetHolder> list)
        {
            var names = new List<string>();
            foreach (M_Level.LevelAssetHolder h in list) names.Add(h?.id ?? "?");
            return string.Join(", ", names);
        }

        /// <summary>
        /// The team's list as this PC's level holders: the same holder objects the generator uses where it can
        /// (this PC's own pick, then the subregion's level lists), else the game's level database.
        /// </summary>
        private static List<M_Level.LevelAssetHolder> Build(List<Entry> team, List<M_Level.LevelAssetHolder> own)
        {
            var spare = new List<M_Level.LevelAssetHolder>(own);
            var result = new List<M_Level.LevelAssetHolder>(team.Count);
            foreach (Entry e in team)
            {
                M_Region region = string.IsNullOrEmpty(e.Region) ? null : CL_AssetManager.GetRegionAsset(e.Region);
                M_Subregion sub = string.IsNullOrEmpty(e.Subregion) ? null : CL_AssetManager.GetSubregionAsset(e.Subregion);
                M_Level.LevelAssetHolder h = TakeMatch(spare, e.Level) ?? FromSubregion(sub, e.Level) ?? CL_AssetManager.GetLevelAsset(e.Level);
                if (h == null)
                {
                    Plugin.Log.LogWarning("Level " + e.Level + " isn't in this game's level list");
                    return null;
                }
                if (region != null) h.region = region;
                if (sub != null) h.subregion = sub;
                h.isPausingGeneration = e.Pausing;
                result.Add(h);
            }
            return result;
        }

        private static M_Level.LevelAssetHolder TakeMatch(List<M_Level.LevelAssetHolder> list, string id)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] != null && string.Equals(list[i].id, id, System.StringComparison.OrdinalIgnoreCase))
                {
                    M_Level.LevelAssetHolder h = list[i];
                    list.RemoveAt(i);
                    return h;
                }
            }
            return null;
        }

        private static M_Level.LevelAssetHolder FromSubregion(M_Subregion sub, string id)
        {
            if (sub == null) return null;
            M_Level.LevelAssetHolder h = Match(sub.startLevelReferences, id) ?? Match(sub.endLevelReferences, id); // the game moved a subregion's levels into its level groups
            if (h != null || sub.levelGroups == null) return h;
            foreach (M_Subregion.LevelGroup g in sub.levelGroups)
            {
                h = Match(g?.levelReferences, id);
                if (h != null) return h;
            }
            return null;
        }

        private static M_Level.LevelAssetHolder Match(List<M_Level.LevelAssetHolder> list, string id)
        {
            if (list == null) return null;
            foreach (M_Level.LevelAssetHolder h in list)
            {
                if (h != null && string.Equals(h.id, id, System.StringComparison.OrdinalIgnoreCase)) return h;
            }
            return null;
        }
    }

    [HarmonyPatch]
    internal static class LevelListPatches
    {
        /// <summary>
        /// Every build in a lobby run goes through LevelLists.Run. Runs after the seed patch. Builds from a
        /// paused list (the rest of a stretch the team already picked) or from an explicit level list are left
        /// alone: they don't pick anything new.
        /// </summary>
        [HarmonyPatch(typeof(WorldLoader), "GenerateLevels")]
        [HarmonyPostfix]
        private static void Wrap(WorldLoader __instance, WorldLoader.BranchInfo branch, WorldLoader.GenerationParameters genParams, int ___seed, ref System.Collections.IEnumerator __result)
        {
            if (!LevelLists.Active || ___seed == -1 || branch == null || __result == null)
            {
                return;
            }
            if (PausedIds(branch) is System.Collections.ICollection paused && paused.Count > 0)
            {
                return;
            }
            string key;
            if (genParams != null && genParams.generationType == WorldLoader.GenerationParameters.GenerationType.saveLoad && genParams.saveLevels != null && genParams.saveLevels.Count > 0)
            {
                key = ___seed + "|save|" + SaveName(genParams);
            }
            else if (genParams != null && genParams.generationType == WorldLoader.GenerationParameters.GenerationType.generateUntilFound && genParams.preloadLevels != null && genParams.preloadLevels.Count > 0)
            {
                key = ___seed + "|find|" + SaveName(genParams);
            }
            else if (genParams != null && genParams.generationType == WorldLoader.GenerationParameters.GenerationType.replace && genParams.preloadLevels != null)
            {
                return;
            }
            else
            {
                key = ___seed + "|e" + LevelLists.Epoch + "|" + Patches.BranchKeys.BuildKey(branch);
            }
            __result = LevelLists.Instance.Run(__result, key, __instance);
        }

        private static string SaveName(WorldLoader.GenerationParameters genParams)
        {
            var names = new List<string>();
            if (genParams.saveLevels != null)
            {
                foreach (WorldLoader.BranchInfo.LevelId id in genParams.saveLevels) names.Add(id?.level ?? "?");
            }
            if (genParams.preloadLevels != null)
            {
                foreach (M_Level.LevelAssetHolder h in genParams.preloadLevels) names.Add(h?.id ?? "?");
            }
            return string.Join(",", names) + "|e" + LevelLists.Epoch;
        }

        /// <summary>The whole map is about to be rebuilt (a disk reload): later builds get fresh keys.</summary>
        [HarmonyPatch(typeof(WorldLoader), nameof(WorldLoader.RestartGenerationFromLevelList))]
        [HarmonyPrefix]
        private static void Rebuilt()
        {
            if (LevelLists.Active)
            {
                LevelLists.Epoch++;
                NetSession net = NetSession.Instance;
                if (net.IsHost)
                {
                    // Someone joining later starts a fresh map: they need the rebuild count to match the team's keys.
                    net.SetLobbyData(LevelLists.KeyEpoch, net.CurrentRun.RunId + ":" + LevelLists.Epoch);
                }
            }
        }

        [HarmonyPatch(typeof(WorldLoader), nameof(WorldLoader.Initialize))]
        [HarmonyPrefix]
        private static void NewWorld()
        {
            LevelLists.Epoch = LevelLists.TeamEpoch();
        }

        private static readonly System.Reflection.FieldInfo PausedField = AccessTools.Field(typeof(WorldLoader.BranchInfo), "pausedLevelIDs");

        private static object PausedIds(WorldLoader.BranchInfo branch) => PausedField?.GetValue(branch);

        [HarmonyPatch(typeof(M_Gamemode), nameof(M_Gamemode.GetGenerationList))]
        [HarmonyPrefix]
        private static void GamemodeEnter() => Enter();

        [HarmonyPatch(typeof(M_Gamemode), nameof(M_Gamemode.GetGenerationList))]
        [HarmonyPostfix]
        private static void GamemodeList(ref List<M_Level.LevelAssetHolder> __result) => Take(ref __result);

        [HarmonyPatch(typeof(M_GenerationBranch), nameof(M_GenerationBranch.GetGenerationList))]
        [HarmonyPrefix]
        private static void BranchEnter() => Enter();

        [HarmonyPatch(typeof(M_GenerationBranch), nameof(M_GenerationBranch.GetGenerationList))]
        [HarmonyPostfix]
        private static void BranchList(ref List<M_Level.LevelAssetHolder> __result) => Take(ref __result);

        private static void Enter()
        {
            if (LevelLists.Current != null) LevelLists.Current.Depth++;
        }

        private static void Take(ref List<M_Level.LevelAssetHolder> list)
        {
            LevelLists.BuildContext ctx = LevelLists.Current;
            if (ctx == null)
            {
                return;
            }
            if (--ctx.Depth > 0)
            {
                return; // a list made inside another generator's list; only the outer one is used
            }
            ctx.Depth = 0;
            try
            {
                LevelLists.OnList(ctx, ref list);
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("Sharing the level pick failed: " + e.Message);
            }
        }
    }
}
