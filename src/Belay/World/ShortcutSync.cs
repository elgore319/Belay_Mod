using System.Collections.Generic;
using System.Linq;
using Belay.Net;
using Belay.Players;
using HarmonyLib;
using Steamworks;
using UnityEngine;

namespace Belay.World
{
    /// <summary>
    /// Shortcuts (UT_BranchGenerator) build a new map branch and close the normal path. That used to happen on one
    /// PC with an unseeded branch pick. In a lobby the team votes on each shortcut at a terminal (host runs it):
    /// sitting at a terminal queues a vote for every undecided shortcut up to the next terminal. Picking the
    /// shortcut approves it, so it opens on every PC with the same seeded branch; picking the normal path blocks
    /// it. A vote ends when everyone has voted or after VoteSeconds; the shortcut needs more votes than the normal
    /// path. Until the team votes a shortcut through, it's held shut on every PC (ShortcutGate).
    /// </summary>
    public class ShortcutSync : MonoBehaviour
    {
        public static ShortcutSync Instance { get; private set; }

        private const float VoteSeconds = 20f;
        /// <summary>Longer, so teammates have time to walk over to the vote terminal.</summary>
        private const float VoteTerminalSeconds = 40f;

        internal static bool Applying;

        /// <summary>Generators that have opened (or are opening) this run, or were voted down.</summary>
        internal static readonly HashSet<string> Opened = new HashSet<string>();
        /// <summary>Shortcuts the team voted to take at a terminal, not opened yet.</summary>
        internal static readonly HashSet<string> Approved = new HashSet<string>();
        /// <summary>Shortcuts the team voted down: they stay shut for the run (also in Opened, as decided).</summary>
        internal static readonly HashSet<string> VotedDown = new HashSet<string>();
        /// <summary>This PC's own votes, shown on the vote terminal and changeable until the vote ends.</summary>
        private static readonly Dictionary<string, bool> myVotes = new Dictionary<string, bool>();

        internal const int TerminalLookAhead = 12;

        internal enum Outcome : byte { Normal = 0, Open = 1, Approved = 2, NoVotes = 3 }

        private struct Pending
        {
            public SteamId Starter;
            public string Id;
            public bool AtTerminal;
            public bool AtVoteTerminal;
            public int Index, Total;
        }

        // Host: the running vote and the ones waiting behind it.
        private string voteId;
        private SteamId voteStarter;
        private Pending voteInfo;
        private readonly List<Pending> queue = new List<Pending>();
        /// <summary>Votes cast on a vote terminal for a shortcut whose team vote hasn't started yet.</summary>
        private readonly Dictionary<string, Dictionary<ulong, bool>> earlyVotes = new Dictionary<string, Dictionary<ulong, bool>>();
        /// <summary>Someone tried to open these while their vote was still running or queued.</summary>
        private readonly HashSet<string> wantsOpen = new HashSet<string>();
        private readonly HashSet<ulong> yes = new HashSet<ulong>();
        private readonly HashSet<ulong> no = new HashSet<ulong>();
        private float voteEnds;
        private float nextStateSend;

        // Everyone: what to draw.
        private bool showVote;
        private string shownId;
        private float shownEnds;
        private int runId;

        // Everyone: the running vote as the host last described it, so a new host can carry it on.
        private bool shownAtTerminal, shownAtVoteTerminal;
        private ulong shownStarter;
        private readonly HashSet<ulong> shownYesIds = new HashSet<ulong>();
        private readonly HashSet<ulong> shownNoIds = new HashSet<ulong>();
        private SteamId lastHost;

        private void Awake()
        {
            Instance = this;
        }

        private void Start()
        {
            NetSession net = NetSession.Instance;
            net.On(PacketType.ShortcutVoteRequest, (origin, r) =>
            {
                bool atTerminal = r.ReadBoolean();
                int count = r.ReadInt32();
                var ids = new List<string>();
                for (int i = 0; i < count && i < 64; i++) ids.Add(r.ReadString());
                HostRequest(origin, ids, atTerminal);
            });
            net.On(PacketType.ShortcutVote, (origin, r) => HostCount(origin, r.ReadString(), r.ReadBoolean()));
            net.OnPeerHello += CatchUp;
            net.On(PacketType.ShortcutVoteState, (origin, r) =>
            {
                if (origin != NetSession.Instance.HostId) return;
                ReadState(r);
            });
            net.On(PacketType.ShortcutResult, (origin, r) =>
            {
                if (origin != NetSession.Instance.HostId) return;
                string id = r.ReadString();
                var outcome = (Outcome)r.ReadByte();
                string starter = r.ReadString();
                Finish(id, outcome, starter);
            });
        }

        internal static bool Live => NetSession.InLobbyRun;

        // ---------------------------------------------------------------- Starting a vote

        /// <summary>A vote cast on a vote terminal: starts the team vote for that shortcut if none is running.</summary>
        internal void CastVote(string id, bool inFavour)
        {
            myVotes[id] = inFavour;
            Plugin.Log.LogInfo($"Voted for the {(inFavour ? "shortcut" : "normal path")}: {id}");
            NetSession net = NetSession.Instance;
            if (net.IsHost)
            {
                HostCount(NetSession.LocalId, id, inFavour);
            }
            else
            {
                net.Send(PacketType.ShortcutVote, w =>
                {
                    w.Write(id);
                    w.Write(inFavour);
                });
            }
        }

        /// <summary>How this PC's player voted on a shortcut that's still undecided.</summary>
        internal static bool MyVote(string id, out bool shortcut)
        {
            if (Instance != null && Instance.showVote && Instance.shownId == id)
            {
                ulong me = NetSession.LocalId.Value;
                if (Instance.shownYesIds.Contains(me)) { shortcut = true; return true; }
                if (Instance.shownNoIds.Contains(me)) { shortcut = false; return true; }
            }
            return myVotes.TryGetValue(id, out shortcut);
        }

        internal static bool IsDecided(string id, out bool shortcut)
        {
            // Approved, or opened by the team (not voted down) both mean the team takes the shortcut.
            shortcut = Approved.Contains(id) || Opened.Contains(id) && !VotedDown.Contains(id);
            return shortcut || Opened.Contains(id);
        }

        private void Ask(List<string> ids, bool atTerminal)
        {
            NetSession net = NetSession.Instance;
            if (net.IsHost)
            {
                HostRequest(NetSession.LocalId, ids, atTerminal);
            }
            else
            {
                net.Send(PacketType.ShortcutVoteRequest, w =>
                {
                    w.Write(atTerminal);
                    w.Write(ids.Count);
                    foreach (string id in ids) w.Write(id);
                });
            }
        }

        internal static M_Level LevelOf(OS_Manager os)
        {
            M_Level level = null;
            if (os != null && os.worldInterface != null)
            {
                level = os.worldInterface.GetComponentInParent<M_Level>(true);
            }
            if (level == null && os != null)
            {
                level = os.GetComponentInParent<M_Level>(true);
            }
            if (level == null && ENT_Player.playerObject != null)
            {
                level = WorldLoader.GetClosestLevelToPosition(ENT_Player.playerObject.transform.position)?.GetLevel();
            }
            return level;
        }

        /// <summary>
        /// The shortcuts this level's terminal decides: every one from here up to (not including) the next level
        /// with its own terminal, on the same branch.
        /// </summary>
        internal static List<string> ShortcutsAfter(M_Level level, bool includeDecided)
        {
            var ids = new List<string>();
            WorldLoader loader = WorldLoader.instance;
            if (loader == null || level == null)
            {
                return ids;
            }
            WorldLoader.BranchInfo branch = loader.GetBranchOfLevel(level) ?? loader.GetCurrentBranch();
            if (branch == null || branch.levelTracker == null)
            {
                return ids;
            }
            int start = branch.levelTracker.FindIndex(l => l != null && l.GetLevel() == level);
            if (start < 0)
            {
                return ids;
            }
            for (int i = start; i < branch.levelTracker.Count && i < start + TerminalLookAhead; i++)
            {
                M_Level l = branch.levelTracker[i]?.GetLevel();
                if (l == null)
                {
                    continue;
                }
                if (i > start && VoteTerminal.GameTerminalIn(l) != null)
                {
                    break; // the next terminal votes on its own shortcuts
                }
                var gens = new List<UT_BranchGenerator>(l.GetComponentsInChildren<UT_BranchGenerator>(true));
                // The Hadal diver leaves its level when it spawns, taking its shortcut generator with it.
                foreach (DEN_HadalDiver diver in DiverLink.DiversFrom(l))
                {
                    gens.AddRange(diver.GetComponentsInChildren<UT_BranchGenerator>(true));
                }
                foreach (UT_BranchGenerator g in gens)
                {
                    if (!ShortcutGate.IsVotable(g))
                    {
                        continue; // a level's main way on, not a shortcut
                    }
                    string id = ButtonSync.ObjectId(g);
                    if ((includeDecided || !IsDecided(id, out _)) && !ids.Contains(id))
                    {
                        ids.Add(id);
                    }
                }
            }
            return ids;
        }

        /// <summary>
        /// Who a vote waits for: living teammates (dead players can't reach a terminal). If everyone is dead,
        /// everyone counts.
        /// </summary>
        private List<SteamId> Voters()
        {
            List<SteamId> all = NetSession.Instance.MemberIds();
            List<SteamId> living = all.Where(id =>
            {
                if (id == NetSession.LocalId)
                {
                    return ENT_Player.playerObject == null || !ENT_Player.playerObject.dead;
                }
                // A teammate who left, or stopped sending (quit or crashed), no longer holds the vote up.
                return PlayerSync.Instance.Remotes.TryGetValue(id, out RemotePlayer remote) && remote != null && remote.Present && !remote.Latest.Dead;
            }).ToList();
            return living.Count > 0 ? living : all;
        }

        private bool Waiting(string id)
        {
            return voteId == id || queue.Any(p => p.Id == id);
        }

        private void HostRequest(SteamId starter, List<string> ids, bool atTerminal)
        {
            if (!NetSession.Instance.IsHost)
            {
                return;
            }
            var fresh = new List<string>();
            foreach (string id in ids)
            {
                if (Opened.Contains(id))
                {
                    continue;
                }
                if (!atTerminal)
                {
                    // Someone walked into a shortcut the team voted through (or a level's main way on). It must
                    // exist now (some are drops), so it opens for everyone and any vote on it is dropped.
                    CancelVote(id);
                    HostSend(id, Outcome.Open, NetSession.NameOf(starter));
                    continue;
                }
                else if (Approved.Contains(id) || Waiting(id))
                {
                    continue;
                }
                fresh.Add(id);
            }
            for (int i = 0; i < fresh.Count; i++)
            {
                queue.Add(new Pending { Starter = starter, Id = fresh[i], AtTerminal = atTerminal, Index = i + 1, Total = fresh.Count });
            }
            HostNext();
        }

        /// <summary>
        /// This PC became host mid-vote: continue that vote with the votes already cast. Queued shortcuts are
        /// asked again at the next terminal.
        /// </summary>
        private void TakeOverVote()
        {
            if (voteId != null || !showVote || string.IsNullOrEmpty(shownId) || IsDecided(shownId, out _))
            {
                return;
            }
            voteInfo = new Pending
            {
                Starter = new SteamId { Value = shownStarter },
                Id = shownId,
                AtTerminal = shownAtTerminal,
                AtVoteTerminal = shownAtVoteTerminal,
                Index = 1,
                Total = 1,
            };
            voteId = shownId;
            voteStarter = voteInfo.Starter;
            yes.Clear();
            no.Clear();
            yes.UnionWith(shownYesIds);
            no.UnionWith(shownNoIds);
            voteEnds = Mathf.Max(shownEnds, Time.unscaledTime + 5f);
            nextStateSend = 0f;
            Plugin.Log.LogInfo($"Took over as host: carrying on the shortcut vote ({yes.Count} yes, {no.Count} no): {voteId}");
        }

        private void CancelVote(string id)
        {
            queue.RemoveAll(p => p.Id == id);
            wantsOpen.Remove(id);
            earlyVotes.Remove(id);
            if (voteId == id)
            {
                voteId = null;
                HostNext();
            }
        }

        /// <summary>
        /// The local player walked into a shortcut the team picked (or a main way on): build it here now, then have the host open it for
        /// everyone (same seed).
        /// </summary>
        internal void OpenNow(UT_BranchGenerator generator)
        {
            string id = ButtonSync.ObjectId(generator);
            generatorCache[id] = generator;
            Plugin.Log.LogInfo("Walked into a shortcut, opening it for the team: " + id);
            string me = NetSession.NameOf(NetSession.LocalId);
            // Our player is right here, so build it now whatever happens with the team's copy.
            Open(id, me, force: true);
            if (NetSession.Instance.IsHost)
            {
                CancelVote(id);
                HostSend(id, Outcome.Open, me);
            }
            else
            {
                Ask(new List<string> { id }, false);
            }
        }

        internal void OpenHere(UT_BranchGenerator generator)
        {
            string id = ButtonSync.ObjectId(generator);
            generatorCache[id] = generator;
            Open(id, NetSession.NameOf(NetSession.LocalId), force: true);
        }

        private void HostNext()
        {
            if (voteId != null || queue.Count == 0)
            {
                return;
            }
            Pending p = queue[0];
            queue.RemoveAt(0);
            voteInfo = p;
            voteId = p.Id;
            voteStarter = p.Starter;
            yes.Clear();
            no.Clear();
            if (!p.AtTerminal)
            {
                yes.Add(p.Starter.Value);
            }
            if (earlyVotes.TryGetValue(p.Id, out var early))
            {
                foreach (var v in early) (v.Value ? yes : no).Add(v.Key);
                earlyVotes.Remove(p.Id);
            }
            voteEnds = Time.unscaledTime + (p.AtVoteTerminal ? VoteTerminalSeconds : VoteSeconds);
            nextStateSend = 0f;
            HostCheck();
        }

        private string Title(Pending p)
        {
            string who = NetSession.NameOf(p.Starter);
            if (!p.AtTerminal)
            {
                return $"{who} found a shortcut. Which way does the team go?";
            }
            if (p.AtVoteTerminal)
            {
                return $"{who} started a shortcut vote. Vote at the VOTE terminal: shortcut or normal path?";
            }
            string which = p.Total > 1 ? $"Shortcut {p.Index} of {p.Total} ahead" : "There's a shortcut ahead";
            return $"{who} is at a terminal. {which}: which way does the team go?";
        }

        /// <summary>Host: every shortcut decided this run, in order, for teammates who join later.</summary>
        private readonly List<(string id, Outcome outcome, string starter)> decided = new List<(string, Outcome, string)>();

        /// <summary>Host: someone joined (or rejoined) mid-run with a fresh map; tell them which shortcuts the team took.</summary>
        private void CatchUp(SteamId peer)
        {
            foreach (var (id, outcome, starter) in decided)
            {
                NetSession.Instance.SendTo(peer, PacketType.ShortcutResult, w =>
                {
                    w.Write(id);
                    w.Write((byte)outcome);
                    w.Write(starter);
                });
            }
            if (decided.Count > 0)
            {
                Plugin.Log.LogInfo($"Sent {decided.Count} shortcut decision(s) to a teammate who joined");
            }
        }

        private void HostSend(string id, Outcome outcome, string starter)
        {
            NetSession.Instance.Send(PacketType.ShortcutResult, w =>
            {
                w.Write(id);
                w.Write((byte)outcome);
                w.Write(starter);
            });
            Finish(id, outcome, starter);
        }

        private void HostCount(SteamId voter, string id, bool inFavour)
        {
            if (!NetSession.Instance.IsHost || IsDecided(id, out _))
            {
                return;
            }
            if (voteId != id)
            {
                // A vote from a vote terminal: hold it until this shortcut's team vote starts, and start
                // one if nobody has yet.
                if (!earlyVotes.TryGetValue(id, out var early))
                {
                    earlyVotes[id] = early = new Dictionary<ulong, bool>();
                }
                early[voter.Value] = inFavour;
                if (!Waiting(id))
                {
                    queue.Add(new Pending { Starter = voter, Id = id, AtTerminal = true, AtVoteTerminal = true, Index = 1, Total = 1 });
                }
                HostNext();
                return;
            }
            yes.Remove(voter.Value);
            no.Remove(voter.Value);
            (inFavour ? yes : no).Add(voter.Value);
            nextStateSend = 0f;
            HostCheck();
        }

        private void HostCheck()
        {
            if (voteId == null)
            {
                return;
            }
            List<SteamId> voters = Voters();
            int votes = voters.Count(v => yes.Contains(v.Value) || no.Contains(v.Value));
            bool done = votes >= voters.Count || Time.unscaledTime >= voteEnds;
            if (!done)
            {
                if (Time.unscaledTime >= nextStateSend)
                {
                    nextStateSend = Time.unscaledTime + 1f;
                    float left = voteEnds - Time.unscaledTime;
                    string title = Title(voteInfo);
                    int y = voters.Count(v => yes.Contains(v.Value));
                    int n = voters.Count(v => no.Contains(v.Value));
                    string id = voteId;
                    bool sendAtTerminal = voteInfo.AtTerminal;
                    bool atVoteTerminal = voteInfo.AtVoteTerminal;
                    ulong starterId = voteStarter.Value;
                    var yesIds = new List<ulong>(yes);
                    var noIds = new List<ulong>(no);
                    NetSession.Instance.Send(PacketType.ShortcutVoteState, w =>
                    {
                        w.Write(id);
                        w.Write(title);
                        w.Write(y);
                        w.Write(n);
                        w.Write(voters.Count);
                        w.Write(left);
                        w.Write(sendAtTerminal);
                        w.Write(atVoteTerminal);
                        w.Write(starterId);
                        w.Write(yesIds.Count);
                        foreach (ulong v in yesIds) w.Write(v);
                        w.Write(noIds.Count);
                        foreach (ulong v in noIds) w.Write(v);
                    });
                    ShowState(id, title, left);
                }
                return;
            }
            int yesCount = voters.Count(v => yes.Contains(v.Value));
            int noCount = voters.Count(v => no.Contains(v.Value));
            bool passed = yesCount > noCount;
            string finished = voteId;
            string starter = NetSession.NameOf(voteStarter);
            bool atTerminal = voteInfo.AtTerminal;
            voteId = null;
            Plugin.Log.LogInfo($"Shortcut vote {(passed ? "passed" : "failed")} ({yesCount} yes, {noCount} no): {finished}");
            // Nobody voted at all (everyone missed it): decide nothing. The shortcut stays open to a vote
            // later, at the next terminal visit or when someone tries to open it.
            Outcome outcome = yesCount == 0 && noCount == 0 ? Outcome.NoVotes
                : !passed ? Outcome.Normal
                : (atTerminal && !wantsOpen.Contains(finished)) ? Outcome.Approved
                : Outcome.Open;
            wantsOpen.Remove(finished);
            HostSend(finished, outcome, starter);
            HostNext();
        }

        // ---------------------------------------------------------------- Everyone

        private void ReadState(System.IO.BinaryReader r)
        {
            string id = r.ReadString();
            string title = r.ReadString();
            r.ReadInt32(); // yes, no and voter counts (unused here, kept for the packet format)
            r.ReadInt32();
            r.ReadInt32();
            float left = r.ReadSingle();
            shownAtTerminal = r.ReadBoolean();
            shownAtVoteTerminal = r.ReadBoolean();
            shownStarter = r.ReadUInt64();
            shownYesIds.Clear();
            shownNoIds.Clear();
            int yc = r.ReadInt32();
            for (int i = 0; i < yc && i < 64; i++) shownYesIds.Add(r.ReadUInt64());
            int nc = r.ReadInt32();
            for (int i = 0; i < nc && i < 64; i++) shownNoIds.Add(r.ReadUInt64());
            ShowState(id, title, left);
        }

        private void ShowState(string id, string title, float left)
        {
            if (!showVote || shownId != id)
            {
                Plugin.Log.LogInfo($"Showing shortcut vote: {title} ({id})");
            }
            showVote = true;
            shownId = id;
            shownEnds = Time.unscaledTime + left;
        }

        private void Finish(string id, Outcome outcome, string starter)
        {
            if (shownId == id)
            {
                showVote = false;
                shownId = null;
            }
            if (outcome == Outcome.NoVotes)
            {
                return;
            }
            // Every PC keeps the list, so whoever is host later can tell teammates who join.
            if (!decided.Exists(d => d.id == id && d.outcome == outcome))
            {
                decided.Add((id, outcome, starter));
            }
            myVotes.Remove(id);
            ShortcutGate.Soon();
            if (outcome == Outcome.Approved)
            {
                Approved.Add(id);
                VotedDown.Remove(id);
                UT_BranchGenerator approved = FindGenerator(id);
                if (approved != null) BlockNormalPath(approved);
                else lockLater[id] = false;
                return;
            }
            if (outcome == Outcome.Normal)
            {
                Opened.Add(id); // the vote is over: this shortcut stays shut for the run
                VotedDown.Add(id);
                Approved.Remove(id);
                UT_BranchGenerator g = FindGenerator(id);
                if (g != null) BlockShortcut(g);
                else lockLater[id] = true;
                return;
            }
            Open(id, starter);
        }

        private static readonly Dictionary<string, UT_BranchGenerator> generatorCache = new Dictionary<string, UT_BranchGenerator>();

        /// <summary>
        /// Shortcut generators saved from a Hadal diver that left without this PC's player (see KeepGenerator), by
        /// their id from while they were on it.
        /// </summary>
        private static readonly Dictionary<string, UT_BranchGenerator> kept = new Dictionary<string, UT_BranchGenerator>();

        /// <summary>
        /// The diver is about to destroy itself here (nobody boarded on this PC). Its shortcut generator is the only
        /// way to build the branch the team may ride into, so keep it, switched off, outside the diver.
        /// </summary>
        internal static void KeepGenerators(DEN_HadalDiver diver)
        {
            foreach (UT_BranchGenerator g in diver.GetComponentsInChildren<UT_BranchGenerator>(true))
            {
                string id = ButtonSync.ObjectId(g);
                if (BuiltHere.Contains(id))
                {
                    continue;
                }
                kept[id] = g;
                generatorCache[id] = g;
                DiverLink.Pin(g, id);
                if (g.startTransform != null && !g.startTransform.IsChildOf(g.transform))
                {
                    // Where the branch is built from goes with the diver otherwise: keep a copy of the spot.
                    var spot = new GameObject("Belay_DiverBranchStart").transform;
                    spot.SetPositionAndRotation(g.startTransform.position, g.startTransform.rotation);
                    spot.SetParent(g.transform, true);
                    g.startTransform = spot;
                }
                g.transform.SetParent(null, true);
                g.gameObject.SetActive(false);
                Plugin.Log.LogInfo("Kept the Hadal diver's shortcut loader after the diver left: " + id);
            }
        }

        private static UT_BranchGenerator FindGenerator(string id)
        {
            if (generatorCache.TryGetValue(id, out UT_BranchGenerator cached) && cached != null)
            {
                return cached;
            }
            if (kept.TryGetValue(id, out UT_BranchGenerator saved) && saved != null)
            {
                generatorCache[id] = saved;
                return saved;
            }
            UT_BranchGenerator found = FindGeneratorSlow(id);
            if (found != null)
            {
                generatorCache[id] = found;
            }
            return found;
        }

        private static UT_BranchGenerator FindGeneratorSlow(string id)
        {
            foreach (UT_BranchGenerator g in FindObjectsByType<UT_BranchGenerator>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (g != null && ButtonSync.ObjectId(g) == id)
                {
                    return g;
                }
            }
            return null;
        }

        /// <summary>
        /// Decided shortcuts whose level isn't built here yet, locked when it loads (true = shortcut side, false =
        /// normal path).
        /// </summary>
        private static readonly Dictionary<string, bool> lockLater = new Dictionary<string, bool>();

        /// <summary>The team chose the normal path: the shortcut stays held shut for the run (see ShortcutGate).</summary>
        private static void BlockShortcut(UT_BranchGenerator g)
        {
            ShortcutGate.Ensure(ButtonSync.ObjectId(g), g, sealOnly: false);
        }

        /// <summary>The levers in a level that call the Hadal diver.</summary>
        internal static List<CL_HoldLever> DiverLevers(M_Level level)
        {
            var found = new List<CL_HoldLever>();
            if (level == null)
            {
                return found;
            }
            foreach (CL_HoldLever lever in level.GetComponentsInChildren<CL_HoldLever>(true))
            {
                if (lever.snapPoints == null) continue;
                bool summons = false;
                foreach (CL_HoldLever.SnapPoint sp in lever.snapPoints)
                {
                    if (sp?.onEntered == null) continue;
                    for (int i = 0; i < sp.onEntered.GetPersistentEventCount() && !summons; i++)
                    {
                        Object target = sp.onEntered.GetPersistentTarget(i);
                        string name = target is Component c ? c.name : target is GameObject go ? go.name : "";
                        summons = name.IndexOf("Hadal", System.StringComparison.OrdinalIgnoreCase) >= 0;
                    }
                }
                if (summons)
                {
                    found.Add(lever);
                }
            }
            return found;
        }

        private void RetryLocks()
        {
            if (lockLater.Count == 0)
            {
                return;
            }
            foreach (var pair in new List<KeyValuePair<string, bool>>(lockLater))
            {
                generatorCache.Remove(pair.Key);
                UT_BranchGenerator g = FindGenerator(pair.Key);
                if (g == null)
                {
                    continue;
                }
                lockLater.Remove(pair.Key);
                if (pair.Value) BlockShortcut(g);
                else if (Approved.Contains(pair.Key)) BlockNormalPath(g);
            }
        }

        /// <summary>Generators whose normal path (the rest of their level) is already blocked.</summary>
        private static readonly HashSet<string> normalBlocked = new HashSet<string>();

        private static void BlockNormalPath(UT_BranchGenerator g)
        {
            M_Level from = g != null ? g.currentLevel : null;
            if (from == null || from.GetLevelExit() == null || !normalBlocked.Add(ButtonSync.ObjectId(g)))
            {
                return;
            }
            if (!ShortcutDoors.LockSide(g, shortcutSide: false))
            {
                PlaceBarrier(from.GetLevelExit(), from, "normal");
            }
        }

        private float nextPathCheck;

        /// <summary>
        /// Once the team picks a shortcut that hasn't opened yet, anyone who slips past the block up the normal
        /// path is put back below it.
        /// </summary>
        private void KeepOffNormalPath()
        {
            if (Approved.Count == 0 || Time.unscaledTime < nextPathCheck || WorldLoader.instance == null)
            {
                return;
            }
            nextPathCheck = Time.unscaledTime + 0.5f;
            ENT_Player player = ENT_Player.playerObject;
            if (player == null || player.dead || MapSync.LocalInChamber)
            {
                return;
            }
            WorldLoader.LevelInfo here = WorldLoader.GetClosestLevelToPosition(player.transform.position);
            if (here == null || here.GetLevel() == null)
            {
                return;
            }
            foreach (string id in Approved)
            {
                UT_BranchGenerator g = FindGenerator(id);
                M_Level from = g != null ? g.currentLevel : null;
                if (from == null || from.GetLevelExit() == null)
                {
                    continue;
                }
                if (IsDiverLoader(g) && Riding(player))
                {
                    continue; // the ride itself passes the levels above; it isn't the normal path
                }
                WorldLoader.BranchInfo branch = WorldLoader.instance.GetBranchOfLevel(from);
                if (branch == null || branch.levelTracker == null || here.branch != branch)
                {
                    continue;
                }
                int fromIndex = branch.levelTracker.FindIndex(l => l != null && l.GetLevel() == from);
                int hereIndex = branch.levelTracker.IndexOf(here);
                if (fromIndex >= 0 && hereIndex > fromIndex)
                {
                    Transform exit = from.GetLevelExit();
                    player.Teleport(exit.position - Vector3.up * 2f);
                    Plugin.Log.LogInfo("Kept off the normal path (team picked the shortcut): " + id);
                    return;
                }
            }
        }

        /// <summary>
        /// Only where nothing can be kept shut: seals the way with a solid plate across the spot's "up", dressed
        /// in the nearest wall's material and parented to the level. Same on every PC.
        /// </summary>
        internal static GameObject PlaceBarrier(Transform at, M_Level level, string what)
        {
            if (at == null)
            {
                return null;
            }
            GameObject wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            wall.name = "Belay_Seal_" + what;
            wall.transform.SetParent(level != null ? level.transform : at, true);
            wall.transform.position = at.position;
            wall.transform.rotation = at.rotation;
            wall.transform.localScale = Vector3.one;
            Vector3 lossy = wall.transform.lossyScale;
            wall.transform.localScale = new Vector3(6f / Mathf.Max(0.01f, Mathf.Abs(lossy.x)), 0.5f / Mathf.Max(0.01f, Mathf.Abs(lossy.y)), 6f / Mathf.Max(0.01f, Mathf.Abs(lossy.z)));
            Renderer r = wall.GetComponent<Renderer>();
            Material look = LevelMaterialNear(at.position, wall);
            if (r != null)
            {
                if (look != null)
                {
                    var m = new Material(look);
                    // A cube's faces are 0-1 in UV: tile the texture so it keeps roughly the level's scale.
                    if (m.HasProperty("_MainTex")) m.mainTextureScale = new Vector2(3f, 3f);
                    r.sharedMaterial = m;
                }
                else
                {
                    r.enabled = false; // nothing to dress it in: still blocks, just isn't drawn
                }
            }
            Plugin.Log.LogInfo($"Sealed the {what} path at {at.name}" + (look != null ? $" ({look.name})" : " (no material found)"));
            return wall;
        }

        /// <summary>The opaque material of the closest level surface around a spot.</summary>
        private static Material LevelMaterialNear(Vector3 at, GameObject self)
        {
            Vector3[] dirs = { Vector3.left, Vector3.right, Vector3.forward, Vector3.back, Vector3.down, Vector3.up };
            float best = float.MaxValue;
            Material found = null;
            foreach (Vector3 d in dirs)
            {
                foreach (RaycastHit hit in Physics.RaycastAll(at, d, 12f, ~0, QueryTriggerInteraction.Ignore))
                {
                    if (hit.collider == null || hit.collider.gameObject == self || hit.distance >= best) continue;
                    if (hit.collider.GetComponentInParent<ENT_Player>() != null || hit.collider.GetComponentInParent<Rigidbody>() != null) continue;
                    Renderer rend = hit.collider.GetComponent<Renderer>() ?? hit.collider.GetComponentInParent<Renderer>();
                    Material mat = rend != null ? rend.sharedMaterial : null;
                    if (mat == null || mat.renderQueue >= 2450) continue; // skip glass, decals and see-through bits
                    best = hit.distance;
                    found = mat;
                }
            }
            return found;
        }

        /// <summary>
        /// A fresh map has none of the locks the team's votes put on the old one: lock voted-down shortcuts and
        /// approved shortcuts' normal paths again as their levels load.
        /// </summary>
        private static void ReLockDecided()
        {
            foreach (string id in VotedDown)
            {
                lockLater[id] = true;
            }
            foreach (string id in Approved)
            {
                lockLater[id] = false;
            }
        }

        /// <summary>Opened branches this PC has actually built.</summary>
        internal static readonly HashSet<string> BuiltHere = new HashSet<string>();
        /// <summary>Opened by the team, but this PC's player isn't there yet.</summary>
        private static readonly Dictionary<string, string> deferred = new Dictionary<string, string>();

        /// <summary>Set while a branch is built, so the build is seeded from the shortcut, not from this PC's history.</summary>
        internal static int? BuildSeed;

        /// <summary>
        /// Whether to build a branch here now. Building switches the map over and can delete the levels behind,
        /// which used to drop teammates still on their way into the void. Now each PC builds once its own player
        /// (or the teammate it spectates) gets there.
        /// </summary>
        private static bool ReadyHere(UT_BranchGenerator g)
        {
            ENT_Player player = ENT_Player.playerObject;
            if (player == null || player.dead)
            {
                return true;
            }
            if (IsDiverLoader(g) && Riding(player))
            {
                // Still on this PC's own diver ride: building now would teleport them out of the slipway before
                // the portal at the top, skipping its exit (the world stayed hidden). Their own exit builds it.
                return false;
            }
            M_Level level = g.currentLevel != null ? g.currentLevel : g.GetComponentInParent<M_Level>();
            WorldLoader loader = WorldLoader.instance;
            M_Level current = loader != null ? loader.GetCurrentLevel()?.GetLevel() : null;
            // In the branch's own level (the game counts it as current and you're inside it), or right at
            // its trigger. Walking into the trigger builds it anyway; this is the fallback.
            if (level != null && current == level && WorldCatchUp.LevelAt(player.transform.position) == level)
            {
                return true;
            }
            return Vector3.Distance(player.transform.position, g.transform.position) < 12f;
        }

        private static bool IsMainWayOn(UT_BranchGenerator g) => g.deleteRootBranch || g.deleteRootLevelAfterTeleporting || g.teleportPlayerIntoBranch;

        /// <summary>
        /// Generators that replace the whole map from one level (deleteRootBranch) are either-or: the Nest's
        /// prison has one for the Infested Labs and one for the Hot Zone. Level key to the one the team took.
        /// </summary>
        private static readonly Dictionary<string, string> exclusiveTaken = new Dictionary<string, string>();
        /// <summary>Generators refused because the team already took the other way from their level.</summary>
        internal static readonly HashSet<string> Refused = new HashSet<string>();

        private static string ExclusiveKey(UT_BranchGenerator g)
        {
            if (g == null || !g.deleteRootBranch)
            {
                return null;
            }
            M_Level level = g.currentLevel != null ? g.currentLevel : g.GetComponentInParent<M_Level>();
            return level != null ? ButtonSync.ObjectId(level) : null;
        }

        /// <summary>True if the team already took another either-or way from this generator's level.</summary>
        internal static bool TakenByOther(UT_BranchGenerator g, string id)
        {
            string key = ExclusiveKey(g);
            if (key == null || !exclusiveTaken.TryGetValue(key, out string other) || other == id)
            {
                return false;
            }
            if (Refused.Add(id))
            {
                Plugin.Log.LogInfo($"The team already took another way from here ({other}); not opening {id}");
            }
            return true;
        }

        private static void Claim(UT_BranchGenerator g, string id)
        {
            string key = ExclusiveKey(g);
            if (key != null && !exclusiveTaken.ContainsKey(key))
            {
                exclusiveTaken[key] = id;
            }
        }

        private void Open(string id, string starter, bool force = false)
        {
            if (BuiltHere.Contains(id))
            {
                return;
            }
            UT_BranchGenerator first = FindGenerator(id);
            if (first != null)
            {
                if (TakenByOther(first, id))
                {
                    return;
                }
                Claim(first, id);
            }
            Opened.Add(id);
            Approved.Remove(id);
            UT_BranchGenerator g = FindGenerator(id);
            if (g != null)
            {
                if (!force && !ReadyHere(g))
                {
                    if (!deferred.ContainsKey(id))
                    {
                        Plugin.Log.LogInfo("The team opened a branch ahead of you; it builds here when you get there: " + id);
                    }
                    deferred[id] = starter;
                    if (IsDiver(g) && pulling.Add(id))
                    {
                        StartCoroutine(PullAlong(id, starter));
                    }
                    return;
                }
                deferred.Remove(id);
                BuiltHere.Add(id);
                if (!IsMainWayOn(g))
                {
                    // Block the normal way on, so nobody climbs into the part of the map the shortcut replaces.
                    BlockNormalPath(g);
                }
                if (!g.gameObject.activeInHierarchy && IsDiverLoader(g))
                {
                    // Switched off by its diver: Generate's branch switch runs as a coroutine, which needs it on.
                    DiverLink.Pin(g, id);
                    g.transform.SetParent(null, true);
                    g.gameObject.SetActive(true);
                }
                Applying = true;
                BuildSeed = Seed(id);
                try
                {
                    Random.InitState(Seed(id));
                    g.Generate();
                }
                catch (System.Exception e)
                {
                    Plugin.Log.LogWarning($"Couldn't open the shortcut here ({id}): {e.Message}");
                }
                finally
                {
                    Applying = false;
                    BuildSeed = null;
                }
                Plugin.Log.LogInfo("Shortcut opened for the team: " + id);
                return;
            }
            if (!notLoadedYet.ContainsKey(id))
            {
                Plugin.Log.LogWarning("The team opened a shortcut that isn't loaded here yet (opens when it loads): " + id);
            }
            notLoadedYet[id] = starter;
        }

        internal static bool IsDiver(UT_BranchGenerator g) => IsDiverLoader(g);

        /// <summary>The Hadal diver's shortcut loader, on the diver or kept after it left.</summary>
        internal static bool IsDiverLoader(UT_BranchGenerator g)
        {
            if (g == null) return false;
            if (g.GetComponentInParent<DEN_HadalDiver>(true) != null) return true;
            foreach (var pair in kept) if (pair.Value == g) return true;
            return g.branch != null && g.branch.Exists(b => b != null && b.name.IndexOf("HadalDiver", System.StringComparison.OrdinalIgnoreCase) >= 0);
        }

        /// <summary>Diver shortcuts this PC is waiting on to pull its player along.</summary>
        private static readonly HashSet<string> pulling = new HashSet<string>();

        /// <summary>Longest we wait for this PC's own diver ride to finish before pulling the player along.</summary>
        private const float RideGrace = 180f;

        /// <summary>
        /// The team rode the Hadal diver into its shortcut. A player still on their own copy of the ride gets there
        /// themselves; anyone who missed it (left behind, or back from a revive) is brought into the new branch,
        /// so the team isn't split between the shortcut and the normal path.
        /// </summary>
        private System.Collections.IEnumerator PullAlong(string id, string starter)
        {
            float start = Time.unscaledTime;
            int run = NetSession.Instance.CurrentRun.RunId;
            yield return new WaitForSecondsRealtime(4f);
            bool stillRiding = false;
            while (!BuiltHere.Contains(id) && Time.unscaledTime - start < RideGrace)
            {
                ENT_Player p = ENT_Player.playerObject;
                stillRiding = p != null && !p.dead && Riding(p);
                if (p != null && !p.dead && !stillRiding)
                {
                    break; // not on a diver: nothing will bring them there
                }
                yield return new WaitForSecondsRealtime(1f);
            }
            if (!NetSession.InLobbyRun || NetSession.Instance.CurrentRun.RunId != run)
            {
                pulling.Remove(id);
                yield break; // a new run started meanwhile: this ride belongs to the old one
            }
            if (!BuiltHere.Contains(id) && stillRiding)
            {
                // Still on their own ride after the grace: their own exit builds it. Pulling them out now would
                // skip the portal at the top (the world stayed hidden).
                pulling.Remove(id);
                Plugin.Log.LogWarning("Long Hadal diver ride; leaving the branch to this PC's own exit: " + id);
                yield break;
            }
            if (!BuiltHere.Contains(id))
            {
                UT_BranchGenerator g = FindGenerator(id);
                if (g == null)
                {
                    pulling.Remove(id);
                    Plugin.Log.LogWarning("Missed the team's Hadal diver ride, but the diver is gone here: " + id);
                    yield break;
                }
                if (!g.gameObject.activeInHierarchy)
                {
                    // The diver switched its branch loader off when nobody boarded here ('noboard').
                    DiverLink.Pin(g, id);
                    g.transform.SetParent(null, true);
                    g.gameObject.SetActive(true);
                }
                Plugin.Log.LogInfo("Missed the team's Hadal diver ride, building its branch here: " + id);
                Open(id, starter, force: true);
            }
            // Let the branch build and switch over, then put the player at its start if they're not in it.
            yield return new WaitForSecondsRealtime(0.6f);
            float wait = Time.unscaledTime;
            while (CL_GameManager.IsLoading() && Time.unscaledTime - wait < 30f)
            {
                yield return null;
            }
            yield return new WaitForSecondsRealtime(0.5f);
            pulling.Remove(id);
            ENT_Player player = ENT_Player.playerObject;
            WorldLoader loader = WorldLoader.instance;
            WorldLoader.BranchInfo branch = loader != null ? loader.currentBranch : null;
            if (player == null || player.dead || branch == null || branch.levelTracker == null || branch.levelTracker.Count == 0)
            {
                yield break;
            }
            if (Riding(player))
            {
                yield break; // their own diver built it and is still taking them up: the portal brings them in
            }
            WorldLoader.LevelInfo here = WorldLoader.GetClosestLevelToPosition(player.transform.position);
            if (here != null && here.branch == branch)
            {
                yield break; // already in the shortcut
            }
            M_Level first = branch.levelTracker[0]?.GetLevel();
            if (first == null)
            {
                yield break;
            }
            first.SetAsCurrentLevel();
            player.Teleport(first.GetSpawnPosition());
            Plugin.Log.LogInfo("Brought into the team's Hadal diver shortcut: " + id);
        }

        /// <summary>On (or right by) a Hadal diver that's still swimming here.</summary>
        private static bool Riding(ENT_Player p)
        {
            if (MapSync.LocalInChamber)
            {
                return true; // in the diver's slipway
            }
            foreach (DEN_HadalDiver d in FindObjectsByType<DEN_HadalDiver>(FindObjectsSortMode.None))
            {
                if (d == null) continue;
                foreach (DEN_HadalDiver_Segment seg in d.segments)
                {
                    if (seg != null && Vector3.Distance(seg.transform.position, p.transform.position) < 25f)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>
        /// This PC built a fresh map mid-run (its player restarted). The branches it had built are gone with the
        /// old map, so build them again when their generators load, or players come back to an empty void where
        /// the team is.
        /// </summary>
        internal static void OnWorldReload()
        {
            if (BuiltHere.Count == 0)
            {
                ReLockDecided();
                normalBlocked.Clear();
                generatorCache.Clear();
                return;
            }
            foreach (string id in BuiltHere)
            {
                if (!notLoadedYet.ContainsKey(id))
                {
                    notLoadedYet[id] = "";
                }
            }
            Plugin.Log.LogInfo($"New map here: rebuilding {BuiltHere.Count} branch(es) the team opened when they load");
            BuiltHere.Clear();
            ReLockDecided();
            normalBlocked.Clear();
            generatorCache.Clear();
        }

        /// <summary>Shortcuts the team opened before this PC had built that part of the map.</summary>
        private static readonly Dictionary<string, string> notLoadedYet = new Dictionary<string, string>();
        private float nextNotLoadedTry;

        private void RetryNotLoaded()
        {
            if ((notLoadedYet.Count == 0 && lockLater.Count == 0 && deferred.Count == 0) || Time.unscaledTime < nextNotLoadedTry)
            {
                return;
            }
            nextNotLoadedTry = Time.unscaledTime + 1f;
            RetryLocks();
            foreach (var pair in new List<KeyValuePair<string, string>>(deferred))
            {
                if (BuiltHere.Contains(pair.Key))
                {
                    deferred.Remove(pair.Key);
                    continue;
                }
                UT_BranchGenerator g = FindGenerator(pair.Key);
                if (g != null && ReadyHere(g))
                {
                    Plugin.Log.LogInfo("Reached a branch the team opened, building it here: " + pair.Key);
                    Open(pair.Key, pair.Value, force: true);
                }
            }
            foreach (var pair in new List<KeyValuePair<string, string>>(notLoadedYet))
            {
                if (BuiltHere.Contains(pair.Key) || deferred.ContainsKey(pair.Key))
                {
                    notLoadedYet.Remove(pair.Key);
                    continue;
                }
                generatorCache.Remove(pair.Key);
                if (FindGenerator(pair.Key) != null)
                {
                    notLoadedYet.Remove(pair.Key);
                    Plugin.Log.LogInfo("Caught up on a shortcut the team opened: " + pair.Key);
                    Open(pair.Key, pair.Value);
                }
            }
        }

        private float nextReportTry;

        private void Update()
        {
            if (Time.unscaledTime >= nextReportTry)
            {
                nextReportTry = Time.unscaledTime + 5f;
                try
                {
                    ShortcutDoors.WriteReportOnce();
                }
                catch (System.Exception e)
                {
                    Plugin.Log.LogWarning("Shortcut report failed: " + e.Message);
                    nextReportTry = float.MaxValue;
                }
            }
            NetSession net = NetSession.Instance;
            if (net == null || !net.InLobby)
            {
                showVote = false;
                voteId = null;
                queue.Clear();
                if (runId != int.MinValue)
                {
                    // Left mid-run: nothing stays held for a vote that won't come.
                    runId = int.MinValue;
                    ShortcutGate.Clear();
                    ShortcutDoors.Clear();
                }
                return;
            }
            if (runId != net.CurrentRun.RunId)
            {
                runId = net.CurrentRun.RunId;
                Opened.Clear();
                BuiltHere.Clear();
                decided.Clear();
                exclusiveTaken.Clear();
                Refused.Clear();
                deferred.Clear();
                ShortcutDoors.Clear();
                Approved.Clear();
                VotedDown.Clear();
                myVotes.Clear();
                ShortcutGate.Clear();
                normalBlocked.Clear();
                notLoadedYet.Clear();
                lockLater.Clear();
                pulling.Clear();
                kept.Clear();
                wantsOpen.Clear();
                queue.Clear();
                earlyVotes.Clear();
                showVote = false;
                voteId = null;
            }
            if (!net.IsHost && (voteId != null || queue.Count > 0 || earlyVotes.Count > 0))
            {
                // No longer host: the new host runs the votes. Leftovers here would be replayed with old counts
                // if this PC became host again.
                voteId = null;
                queue.Clear();
                earlyVotes.Clear();
                yes.Clear();
                no.Clear();
            }
            if (net.IsHost && lastHost.Value != 0 && lastHost != net.HostId)
            {
                TakeOverVote();
            }
            lastHost = net.HostId;
            if (net.IsHost)
            {
                HostCheck();
            }
            if (showVote && Time.unscaledTime > shownEnds + 5f)
            {
                showVote = false; // the host went quiet
            }
            ShortcutDoors.Tick();
            ShortcutGate.Tick();
            KeepOffNormalPath();
            RetryNotLoaded();
        }

        // No on-screen vote overlay: voting only happens at the SHORTCUT VOTE terminal.

        /// <summary>What the vote terminal calls a shortcut: its branch's name, e.g. "Hadal Diver", "Tangled Sink".</summary>
        internal static string DisplayName(string id)
        {
            UT_BranchGenerator g = FindGenerator(id);
            string raw = g != null && g.branch != null ? g.branch.Find(b => b != null)?.name : null;
            if (string.IsNullOrEmpty(raw))
            {
                return "Shortcut";
            }
            string n = raw.Replace("(Clone)", "");
            foreach (string cut in new[] { "BR_", "Shortcut_", "Campaign_Nest_", "Campaign_", "Habitation_", "CH_", "Endless_" })
            {
                if (n.StartsWith(cut)) n = n.Substring(cut.Length);
            }
            if (n.EndsWith("_Alt")) n = n.Substring(0, n.Length - 4);
            if (n == "HadalDiverExit") n = "HadalDiver";
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < n.Length; i++)
            {
                char c = n[i];
                if (c == '_') { sb.Append(' '); continue; }
                if (i > 0 && char.IsUpper(c) && char.IsLower(n[i - 1])) sb.Append(' ');
                sb.Append(c);
            }
            return sb.ToString().Trim();
        }

        internal static int Seed(string id)
        {
            unchecked
            {
                int h = NetSession.Instance.Seed * 31 + 0x5C;
                foreach (char c in id)
                {
                    h = h * 31 + c;
                }
                return h;
            }
        }
    }

    [HarmonyPatch(typeof(UT_BranchGenerator), nameof(UT_BranchGenerator.Generate))]
    internal static class ShortcutSyncPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(UT_BranchGenerator __instance)
        {
            if (!ShortcutSync.Live || WorldLoader.instance == null || ShortcutSync.Instance == null)
            {
                return true;
            }
            if (ShortcutSync.Applying)
            {
                return true;
            }
            string id = ButtonSync.ObjectId(__instance);
            if (ShortcutSync.TakenByOther(__instance, id))
            {
                // Someone already took the other way from this level (the Nest's prison has two).
                return false;
            }
            if (ShortcutSync.BuiltHere.Contains(id))
            {
                // Already built here: don't build a second branch.
                return false;
            }
            if (ShortcutSync.IsDiverLoader(__instance) && (ShortcutSync.VotedDown.Contains(id) || !ShortcutSync.Opened.Contains(id)))
            {
                // Someone is already riding the Hadal diver (its lever stays jammed unless the team voted for it, so this
                // only happens if it was called before): they must still come out somewhere.
                ShortcutSync.Instance.OpenNow(__instance);
                return false;
            }
            if (ShortcutSync.VotedDown.Contains(id))
            {
                // The team voted for the normal path: this shortcut stays shut.
                ShortcutGate.Refuse(__instance, id);
                return false;
            }
            if (ShortcutSync.Opened.Contains(id))
            {
                // The team opened it and our player just got here: build our copy.
                ShortcutSync.Instance.OpenHere(__instance);
                return false;
            }
            bool picked = ShortcutGate.IsVotable(__instance)
                ? ShortcutSync.Approved.Contains(id) || !ShortcutGate.Offered(__instance)
                : !ShortcutGate.PartnerPicked(__instance);
            if (!picked)
            {
                // Nobody has voted this shortcut through at a vote terminal (or the team picked the other way out
                // of here): nothing is built, for anyone.
                ShortcutGate.Refuse(__instance, id);
                return false;
            }
            ShortcutSync.Instance.OpenNow(__instance);
            return false;
        }
    }

    [HarmonyPatch(typeof(OS_Manager), nameof(OS_Manager.Activate))]
    internal static class ShortcutTerminalPatch
    {
        [HarmonyPostfix]
        private static void Postfix(OS_Manager __instance)
        {
            if (!ShortcutSync.Live || ShortcutSync.Instance == null || WorldLoader.instance == null || ENT_Player.playerObject == null
                || TerminalGuard.ReplayingTeammate)
            {
                return;
            }
            try
            {
                if (VoteTerminal.Is(__instance))
                {
                    VoteTerminal.Instance?.OnSatDown(__instance);
                }

            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("Couldn't check this terminal's shortcuts: " + e.Message);
            }
        }
    }
}
