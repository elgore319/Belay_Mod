using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace Belay.World
{
    /// <summary>
    /// Every shortcut stays shut until the team votes for it at a vote terminal. Before, a shortcut nobody had voted
    /// on opened for the whole team as soon as one player walked into its trigger, pulled its lever or blinked into
    /// its fissure. Now, while a shortcut is undecided (or voted down), each PC holds it shut with the level's own
    /// parts: the doors and hatches its trigger would open stay shut, the levers that fire it are jammed, a warp
    /// fissure that leads to it won't open, and where there's nothing to hold, the way into it is sealed with a
    /// plate dressed like the level's walls. Its generator won't build either. Picking the shortcut at a terminal
    /// lets it go. The main way on from a level (the Nest prison's Infested Labs exit, the way through the Body
    /// Cavity, a challenge's own start) is never voted on.
    /// </summary>
    internal static class ShortcutGate
    {
        private sealed class Hold
        {
            public UT_BranchGenerator Generator;
            public readonly List<UT_Door> Doors = new List<UT_Door>();
            public readonly List<Component> Movers = new List<Component>();
            public readonly List<CL_HoldLever> Levers = new List<CL_HoldLever>();
            public GameObject Seal;
        }

        private static readonly Dictionary<string, Hold> holds = new Dictionary<string, Hold>();
        private static readonly Dictionary<M_Level, UT_BranchGenerator[]> gensByLevel = new Dictionary<M_Level, UT_BranchGenerator[]>();
        private static readonly Dictionary<UT_BranchGenerator, bool> votable = new Dictionary<UT_BranchGenerator, bool>();
        private static readonly Dictionary<UT_BranchGenerator, List<Component>> firing = new Dictionary<UT_BranchGenerator, List<Component>>();
        private static readonly HashSet<string> refusedLogged = new HashSet<string>();
        private static float nextTick;

        /// <summary>
        /// Generators that are a level's main way on, by level name and generator name (null: any). The Nest prison
        /// has two either-or exits: walking into the Infested Labs is the normal way, the lever to the Hot Zone is the
        /// shortcut. The Body Cavity's generators carry on the Rotten Duct shortcut once the team has taken it.
        /// </summary>
        private static readonly (string level, string generator)[] MainWay =
        {
            ("Abyss_To_Nest_01_Prison", "Infested Labs Generator"),
            ("S3_BodyCavity_", null),
        };

        internal static void Clear()
        {
            foreach (string id in holds.Keys.ToList())
            {
                Release(id);
            }
            holds.Clear();
            gensByLevel.Clear();
            votable.Clear();
            firing.Clear();
            refusedLogged.Clear();
            heldFissures.Clear();
            fissureTargets.Clear();
            toRearm.Clear();
            nextTick = 0f;
        }

        /// <summary>Check the holds again at the next tick (a vote just ended).</summary>
        internal static void Soon()
        {
            nextTick = 0f;
        }

        // ---------------------------------------------------------------- What needs a vote

        private static M_Level LevelOf(UT_BranchGenerator g)
        {
            return g.currentLevel != null ? g.currentLevel : DiverLink.LevelOf(g);
        }

        /// <summary>A real shortcut the team votes on, not a level's main way on or a dev tool.</summary>
        internal static bool IsVotable(UT_BranchGenerator g)
        {
            if (g == null)
            {
                return false;
            }
            if (votable.TryGetValue(g, out bool known))
            {
                return known;
            }
            bool result = Decide(g);
            votable[g] = result;
            return result;
        }

        private static bool Decide(UT_BranchGenerator g)
        {
            M_Level level = LevelOf(g);
            string levelName = level != null ? level.name : "";
            string genName = g.name.Replace("(Clone)", "").Trim();
            if (levelName.StartsWith("CH_"))
            {
                return false; // a challenge's own map
            }
            for (Transform t = g.transform; t != null && (level == null || t != level.transform); t = t.parent)
            {
                if (t.name == "Dev") return false; // the game's own test triggers
            }
            foreach (var (lv, gen) in MainWay)
            {
                if (levelName.IndexOf(lv, System.StringComparison.Ordinal) >= 0 && (gen == null || genName == gen))
                {
                    return false;
                }
            }
            if (ShortcutSync.IsDiverLoader(g))
            {
                return true;
            }
            // Built as soon as its level switches on: that's the level's own way on, not a choice.
            if (level != null && FiringOf(g, level).Any(c => c is UT_EventOnActive))
            {
                return false;
            }
            return true;
        }

        private static List<Component> FiringOf(UT_BranchGenerator g, M_Level level)
        {
            if (!firing.TryGetValue(g, out var list))
            {
                list = level != null ? Wiring.FiringComponents(g, level) : new List<Component>();
                firing[g] = list;
            }
            return list;
        }

        // With no terminal to vote at, a shortcut stays open to whoever finds it.
        internal static bool Offered(UT_BranchGenerator g)
        {
            return ShortcutSync.IsDiverLoader(g) || VoteTerminal.CanOffer(LevelOf(g));
        }

        /// <summary>The team hasn't picked this shortcut: nobody has voted it through yet, or it was voted down.</summary>
        internal static bool Shut(string id)
        {
            return !ShortcutSync.Approved.Contains(id) && (!ShortcutSync.Opened.Contains(id) || ShortcutSync.VotedDown.Contains(id));
        }

        /// <summary>
        /// The team picked another either-or way out of this generator's level (the Nest prison's Hot Zone over its
        /// Infested Labs), so its main way on is shut.
        /// </summary>
        internal static bool PartnerPicked(UT_BranchGenerator g)
        {
            M_Level level = LevelOf(g);
            if (g == null || !g.deleteRootBranch || level == null)
            {
                return false;
            }
            foreach (UT_BranchGenerator other in GensIn(level))
            {
                if (other != null && other != g && other.deleteRootBranch && IsVotable(other) && ShortcutSync.Approved.Contains(ButtonSync.ObjectId(other)))
                {
                    return true;
                }
            }
            return false;
        }

        private static IEnumerable<UT_BranchGenerator> GensIn(M_Level level)
        {
            if (!gensByLevel.TryGetValue(level, out var gens))
            {
                gens = level.GetComponentsInChildren<UT_BranchGenerator>(true);
                gensByLevel[level] = gens;
            }
            foreach (UT_BranchGenerator g in gens)
            {
                if (g != null) yield return g;
            }
            // The Hadal diver leaves its level when it spawns, taking its shortcut generator with it.
            foreach (DEN_HadalDiver diver in DiverLink.DiversFrom(level))
            {
                foreach (UT_BranchGenerator g in diver.GetComponentsInChildren<UT_BranchGenerator>(true))
                {
                    yield return g;
                }
            }
        }

        /// <summary>Shortcuts in this level the team still has to vote on (for placing a vote terminal by them).</summary>
        internal static List<UT_BranchGenerator> UndecidedIn(M_Level level)
        {
            var list = new List<UT_BranchGenerator>();
            if (level == null)
            {
                return list;
            }
            foreach (UT_BranchGenerator g in GensIn(level))
            {
                string id = ButtonSync.ObjectId(g);
                if (IsVotable(g) && Shut(id) && !ShortcutSync.VotedDown.Contains(id))
                {
                    list.Add(g);
                }
            }
            return list;
        }

        // ---------------------------------------------------------------- Holding them shut

        internal static void Tick()
        {
            if (!ShortcutSync.Live || WorldLoader.instance == null || Time.unscaledTime < nextTick)
            {
                return;
            }
            nextTick = Time.unscaledTime + 1f;
            try
            {
                var seen = new HashSet<string>();
                var levels = new List<M_Level>();
                foreach (WorldLoader.BranchInfo branch in WorldLoader.instance.branchTracker ?? new List<WorldLoader.BranchInfo>())
                {
                    if (branch?.levelTracker == null) continue;
                    foreach (WorldLoader.LevelInfo info in branch.levelTracker)
                    {
                        M_Level level = info?.GetLevel();
                        if (level != null) levels.Add(level);
                    }
                }
                foreach (M_Level level in levels)
                {
                    foreach (UT_BranchGenerator g in GensIn(level))
                    {
                        string id = ButtonSync.ObjectId(g);
                        seen.Add(id);
                        if (IsVotable(g))
                        {
                            if (Shut(id) && Offered(g)) Ensure(id, g, sealOnly: false);
                        }
                        else if (PartnerPicked(g) && !ShortcutSync.Opened.Contains(id))
                        {
                            Ensure(id, g, sealOnly: true);
                        }
                    }
                }
                foreach (var pair in holds.ToList())
                {
                    string id = pair.Key;
                    bool gone = pair.Value.Generator == null;
                    UT_BranchGenerator held = pair.Value.Generator;
                    bool picked = IsVotable(held) && (!Shut(id) || (!ShortcutSync.VotedDown.Contains(id) && !Offered(held)));
                    if (picked || (gone && !seen.Contains(id)))
                    {
                        Release(id);
                    }
                }
                ReopenFissures();
                Rearm();
                gensByLevel.Keys.Where(l => l == null).ToList().ForEach(l => gensByLevel.Remove(l));
                votable.Keys.Where(g => g == null).ToList().ForEach(g => { votable.Remove(g); firing.Remove(g); });
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("Shortcut hold check failed: " + e.Message);
            }
        }

        /// <summary>Doors that actually close a way (not an apparition or other effect the game drives like a door).</summary>
        private static bool RealDoor(UT_Door d)
        {
            return d != null && d.name.IndexOf("Apparition", System.StringComparison.OrdinalIgnoreCase) < 0
                && d.transform.parent != null && d.transform.parent.name.IndexOf("Apparition", System.StringComparison.OrdinalIgnoreCase) < 0;
        }

        private static readonly HashSet<string> SharedContainers = new HashSet<string> { "Scripting", "Entities", "Props", "Dev" };

        /// <summary>Holds one shortcut shut on this PC (once).</summary>
        internal static void Ensure(string id, UT_BranchGenerator g, bool sealOnly)
        {
            if (g == null || (holds.TryGetValue(id, out Hold existing) && existing.Generator != null))
            {
                return;
            }
            M_Level level = LevelOf(g);
            var hold = new Hold { Generator = g };
            holds[id] = hold;
            try
            {
                if (!sealOnly && ShortcutSync.IsDiverLoader(g))
                {
                    // The lever that calls the Hadal diver jams, like it does in Iron Knuckle mode.
                    foreach (CL_HoldLever lever in ShortcutSync.DiverLevers(level))
                    {
                        if (!lever.locked)
                        {
                            lever.SetLocked(true);
                            hold.Levers.Add(lever);
                        }
                    }
                    Plugin.Log.LogInfo($"Holding a shortcut shut until the team votes for it: {id} (levers {hold.Levers.Count})");
                    return;
                }
                if (!sealOnly && level != null)
                {
                    foreach (Component c in FiringOf(g, level))
                    {
                        if (c is CL_HoldLever lever && !lever.locked)
                        {
                            lever.SetLocked(true);
                            hold.Levers.Add(lever);
                        }
                    }
                    HashSet<Component> chain = Wiring.ShortcutChain(g, level);
                    hold.Doors.AddRange(chain.OfType<UT_Door>().Where(RealDoor));
                    hold.Movers.AddRange(chain.Where(c => c is UT_PathMover || c is UT_Platform || c is UT_SimpleAnimatorController));
                    // Doors in the shortcut's own part of the level (not a shared folder like Scripting).
                    Transform root = ShortcutDoors.ShortcutRoot(g, level.transform);
                    if (root != g.transform && !SharedContainers.Contains(root.name))
                    {
                        foreach (UT_Door d in root.GetComponentsInChildren<UT_Door>(true))
                        {
                            if (RealDoor(d) && !hold.Doors.Contains(d) && !ShortcutDoors.AtExit(d, level)) hold.Doors.Add(d);
                        }
                    }
                    ShortcutDoors.Hold(hold.Doors, hold.Movers);
                }
                bool held = hold.Doors.Count > 0 || hold.Movers.Count > 0 || hold.Levers.Count > 0;
                // A fissure teleport has no way to seal; its fissure stays shut instead (FissurePatches).
                if (!held && !g.teleportPlayerIntoBranch && g.startTransform != null)
                {
                    hold.Seal = ShortcutSync.PlaceBarrier(g.startTransform, level, sealOnly ? "main" : "shortcut");
                }
                Plugin.Log.LogInfo($"Holding {(sealOnly ? "the main way (team picked the other way)" : "a shortcut")} shut until the team votes for it: {id}"
                    + $" (doors {hold.Doors.Count}, movers {hold.Movers.Count}, levers {hold.Levers.Count}, seal {(hold.Seal != null ? "yes" : "no")})");
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning($"Couldn't hold shortcut {id} shut: {e.Message}");
            }
        }

        private static void Release(string id)
        {
            if (!holds.TryGetValue(id, out Hold hold))
            {
                return;
            }
            holds.Remove(id);
            ShortcutDoors.Unhold(hold.Doors, hold.Movers);
            foreach (CL_HoldLever lever in hold.Levers)
            {
                if (lever != null) lever.SetLocked(false);
            }
            if (hold.Seal != null)
            {
                Object.Destroy(hold.Seal);
            }
            if (hold.Generator != null)
            {
                Plugin.Log.LogInfo("The team picked this shortcut, letting it go: " + id);
            }
        }

        /// <summary>
        /// Its generator fired (someone walked into its trigger) while the team hasn't picked it: nothing is built,
        /// and the trigger is re-armed so it works once the team votes for the shortcut.
        /// </summary>
        internal static void Refuse(UT_BranchGenerator g, string id)
        {
            if (refusedLogged.Add(id))
            {
                Plugin.Log.LogInfo("Kept a shortcut shut (the team hasn't voted for it): " + id);
            }
            // Re-armed once picked; re-arming now would refire its trigger every frame.
            if (g != null) toRearm.Add(g);
        }

        private static readonly HashSet<UT_BranchGenerator> toRearm = new HashSet<UT_BranchGenerator>();

        private static void Rearm()
        {
            if (toRearm.Count == 0)
            {
                return;
            }
            foreach (UT_BranchGenerator g in toRearm.ToList())
            {
                if (g == null)
                {
                    toRearm.Remove(g);
                    continue;
                }
                string id = ButtonSync.ObjectId(g);
                bool picked = IsVotable(g) ? !Shut(id) : !PartnerPicked(g);
                if (!picked || ShortcutSync.VotedDown.Contains(id))
                {
                    continue;
                }
                toRearm.Remove(g);
                foreach (Component c in FiringOf(g, LevelOf(g)))
                {
                    try
                    {
                        if (c is UT_TriggerZone zone) zone.Reset();
                        else if (c is UT_EventController events) events.ResetAllEventCounters();
                    }
                    catch (System.Exception e)
                    {
                        Plugin.Log.LogWarning($"Couldn't re-arm {c.name}: {e.Message}");
                    }
                }
            }
        }

        // ---------------------------------------------------------------- Warp fissures

        private static readonly Dictionary<ENV_WarpFissure, List<UT_BranchGenerator>> fissureTargets = new Dictionary<ENV_WarpFissure, List<UT_BranchGenerator>>();

        /// <summary>A warp fissure that leads into a shortcut the team hasn't picked (the Abyss's Lost Pier).</summary>
        internal static bool FissureShut(ENV_WarpFissure fissure)
        {
            if (fissure == null || !ShortcutSync.Live || ShortcutSync.Applying)
            {
                return false;
            }
            // The fissure's twins (same spot, drawn twice) share one way through.
            Transform group = fissure.transform.parent != null ? fissure.transform.parent : fissure.transform;
            foreach (ENV_WarpFissure f in group.GetComponentsInChildren<ENV_WarpFissure>(true))
            {
                if (f != fissure && Vector3.Distance(f.transform.position, fissure.transform.position) > 3f)
                {
                    continue; // another fissure in a shared folder, not a twin
                }
                foreach (UT_BranchGenerator g in TargetsOf(f))
                {
                    if (g != null && IsVotable(g) && Shut(ButtonSync.ObjectId(g)) && (ShortcutSync.VotedDown.Contains(ButtonSync.ObjectId(g)) || Offered(g)))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>Fissures someone tried to open while their shortcut was shut (true: opened, false: peeked).</summary>
        private static readonly Dictionary<ENV_WarpFissure, bool> heldFissures = new Dictionary<ENV_WarpFissure, bool>();

        internal static void HeldFissure(ENV_WarpFissure f, bool open)
        {
            heldFissures[f] = (heldFissures.TryGetValue(f, out bool was) && was) || open;
        }

        /// <summary>The team voted a fissure's shortcut through: it opens as far as someone tried to open it.</summary>
        private static void ReopenFissures()
        {
            if (heldFissures.Count == 0)
            {
                return;
            }
            foreach (var pair in heldFissures.ToList())
            {
                if (pair.Key == null)
                {
                    heldFissures.Remove(pair.Key);
                    continue;
                }
                if (FissureShut(pair.Key))
                {
                    continue;
                }
                heldFissures.Remove(pair.Key);
                if (pair.Value) pair.Key.OpenFissure();
                else pair.Key.PeekFissure();
                Plugin.Log.LogInfo("The team picked the fissure's shortcut, opening it: " + pair.Key.name);
            }
        }

        private static List<UT_BranchGenerator> TargetsOf(ENV_WarpFissure f)
        {
            if (!fissureTargets.TryGetValue(f, out var list))
            {
                list = Wiring.GeneratorsReached(f);
                fissureTargets[f] = list;
                if (fissureTargets.Count > 64)
                {
                    fissureTargets.Keys.Where(k => k == null).ToList().ForEach(k => fissureTargets.Remove(k));
                }
            }
            return list;
        }
    }

    [HarmonyPatch]
    internal static class FissurePatches
    {
        [HarmonyPatch(typeof(ENV_WarpFissure), nameof(ENV_WarpFissure.OpenFissure))]
        [HarmonyPrefix]
        private static bool Open(ENV_WarpFissure __instance)
        {
            if (!ShortcutGate.FissureShut(__instance)) return true;
            ShortcutGate.HeldFissure(__instance, open: true);
            return false;
        }

        [HarmonyPatch(typeof(ENV_WarpFissure), nameof(ENV_WarpFissure.PeekFissure))]
        [HarmonyPrefix]
        private static bool Peek(ENV_WarpFissure __instance)
        {
            if (!ShortcutGate.FissureShut(__instance)) return true;
            ShortcutGate.HeldFissure(__instance, open: false);
            return false;
        }

        [HarmonyPatch(typeof(ENV_WarpFissure), nameof(ENV_WarpFissure.OnBlinkTeleport))]
        [HarmonyPrefix]
        private static bool Blink(ENV_WarpFissure __instance) => !ShortcutGate.FissureShut(__instance);
    }
}
