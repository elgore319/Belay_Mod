using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace Crew.World
{
    internal static class ShortcutGate
    {
        private sealed class Hold
        {
            public UT_BranchGenerator Generator;
            public readonly List<UT_Door> Doors = new List<UT_Door>();
            public readonly List<Component> Movers = new List<Component>();
            public readonly List<CL_HoldLever> Levers = new List<CL_HoldLever>();
            public readonly List<UT_Door> Closes = new List<UT_Door>();
            public readonly List<GameObject> Blockers = new List<GameObject>();
            public GameObject Seal;
        }

        private static readonly HashSet<GameObject> mayShow = new HashSet<GameObject>();
        private static readonly List<UT_Door> reopen = new List<UT_Door>();
        private static int reopenFrame;

        private static readonly Dictionary<string, Hold> holds = new Dictionary<string, Hold>();
        private static readonly Dictionary<M_Level, UT_BranchGenerator[]> gensByLevel = new Dictionary<M_Level, UT_BranchGenerator[]>();
        private static readonly Dictionary<UT_BranchGenerator, bool> votable = new Dictionary<UT_BranchGenerator, bool>();
        private static readonly Dictionary<UT_BranchGenerator, List<Component>> firing = new Dictionary<UT_BranchGenerator, List<Component>>();
        private static readonly HashSet<string> refusedLogged = new HashSet<string>();
        private static float nextTick;

        private static readonly (string level, string generator)[] MainWay =
        {
            ("Abyss_To_Nest_01_Prison", "Infested Labs Generator"),
            ("Abyss_To_Nest_01_Prison", "Hot Zone Generator"),
            ("S3_BodyCavity_", null),
            ("M5_Nest_I4_Skip_To_", null),
            ("M3_Habitation_Lab_", "Ladder Branch Generator"),
            ("M4_Abyss_Endless_Start_", null),
        };

        internal static void Clear()
        {
            foreach (string id in holds.Keys.ToList())
            {
                Release(id);
            }
            holds.Clear();
            reported.Clear();
            foreach (string id in mainHolds.Keys.ToList())
            {
                LetMainWayGo(id);
            }
            gensByLevel.Clear();
            votable.Clear();
            firing.Clear();
            refusedLogged.Clear();
            heldFissures.Clear();
            fissureTargets.Clear();
            toRearm.Clear();
            mayShow.Clear();
            reopen.Clear();
            nextTick = 0f;
        }

        internal static void LetShow(GameObject blocker)
        {
            if (blocker != null) mayShow.Add(blocker);
        }

        private static void UndoRefused()
        {
            if (reopen.Count > 0 && Time.frameCount > reopenFrame)
            {
                foreach (UT_Door d in reopen)
                {
                    try
                    {
                        if (d != null && d.isActiveAndEnabled) d.Open();
                    }
                    catch (System.Exception e)
                    {
                        Plugin.Log.LogWarning($"Couldn't reopen {d.name}: {e.Message}");
                    }
                }
                reopen.Clear();
            }
            foreach (KeyValuePair<string, Hold> pair in holds)
            {
                if (!Shut(pair.Key)) continue;
                foreach (GameObject b in pair.Value.Blockers)
                {
                    if (b != null && b.activeSelf && !mayShow.Contains(b))
                    {
                        b.SetActive(false);
                        Plugin.Log.LogInfo("Kept the main way open (its shortcut is still shut): " + b.name);
                    }
                }
            }
        }

        internal static void Soon()
        {
            nextTick = 0f;
        }

        private static M_Level LevelOf(UT_BranchGenerator g)
        {
            return g.currentLevel != null ? g.currentLevel : DiverLink.LevelOf(g);
        }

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
                return false;
            }
            for (Transform t = g.transform; t != null && (level == null || t != level.transform); t = t.parent)
            {
                if (t.name == "Dev") return false; // the game's own test triggers
            }
            foreach ((string lv, string gen) in MainWay)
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
            if (level != null && FiringOf(g, level).Any(c => c is UT_EventOnActive))
            {
                return false;
            }
            return true;
        }

        private static List<Component> FiringOf(UT_BranchGenerator g, M_Level level)
        {
            if (!firing.TryGetValue(g, out List<Component> list))
            {
                list = level != null ? Wiring.FiringComponents(g, level) : new List<Component>();
                firing[g] = list;
            }
            return list;
        }

        internal static bool Offered(UT_BranchGenerator g)
        {
            return ShortcutSync.IsDiverLoader(g) || VoteTerminal.CanOffer(LevelOf(g));
        }

        internal static bool Shut(string id)
        {
            return !ShortcutSync.Approved.Contains(id) && (!ShortcutSync.Opened.Contains(id) || ShortcutSync.VotedDown.Contains(id));
        }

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
            if (!gensByLevel.TryGetValue(level, out UT_BranchGenerator[] gens))
            {
                gens = level.GetComponentsInChildren<UT_BranchGenerator>(true);
                gensByLevel[level] = gens;
            }
            foreach (UT_BranchGenerator g in gens)
            {
                if (g != null) yield return g;
            }
            foreach (DEN_HadalDiver diver in DiverLink.DiversFrom(level))
            {
                foreach (UT_BranchGenerator g in diver.GetComponentsInChildren<UT_BranchGenerator>(true))
                {
                    yield return g;
                }
            }
        }

        internal static bool KeypadShutIn(M_Level level)
        {
            return level != null && GensIn(level).Any(g => IsVotable(g) && Offered(g) && !ShortcutSync.Approved.Contains(ButtonSync.ObjectId(g)));
        }

        internal static List<UT_BranchGenerator> UndecidedIn(M_Level level)
        {
            List<UT_BranchGenerator> list = new List<UT_BranchGenerator>();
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

        internal static void Tick()
        {
            if (ShortcutSync.Live && holds.Count > 0)
            {
                UndoRefused();
            }
            if (!ShortcutSync.Live || WorldLoader.instance == null || Time.unscaledTime < nextTick)
            {
                return;
            }
            nextTick = Time.unscaledTime + 1f;
            try
            {
                HashSet<string> seen = new HashSet<string>();
                List<M_Level> levels = new List<M_Level>();
                List<WorldLoader.BranchInfo> branches = new List<WorldLoader.BranchInfo>(WorldLoader.instance.branchTracker ?? new List<WorldLoader.BranchInfo>());
                WorldLoader.BranchInfo current = WorldLoader.instance.GetCurrentBranch();
                if (current != null && !branches.Contains(current)) branches.Add(current);
                foreach (WorldLoader.BranchInfo branch in branches)
                {
                    if (branch?.levelTracker == null) continue;
                    foreach (WorldLoader.LevelInfo info in branch.levelTracker)
                    {
                        M_Level level = info?.GetLevel();
                        if (level != null && !levels.Contains(level)) levels.Add(level);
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
                            else if (reported.Add(id)) Plugin.Log.LogInfo($"Shortcut not held: {id} (shut {Shut(id)}, offered {Offered(g)})");
                            bool mainShut = !ShortcutSync.VotedDown.Contains(id) && ((Shut(id) && Offered(g)) || ShortcutSync.Approved.Contains(id));
                            if (mainShut && MainShutUntilVote.Contains(RoomName(level))) HoldMainWay(id, level);
                            else LetMainWayGo(id);
                        }
                        else if (PartnerPicked(g) && !ShortcutSync.Opened.Contains(id))
                        {
                            Ensure(id, g, sealOnly: true);
                        }
                    }
                }
                foreach (KeyValuePair<string, Hold> pair in holds.ToList())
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
                foreach (string id in mainHolds.Keys.Where(k => !seen.Contains(k)).ToList())
                {
                    LetMainWayGo(id);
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

        private static bool RealDoor(UT_Door d)
        {
            return d != null && d.name.IndexOf("Apparition", System.StringComparison.OrdinalIgnoreCase) < 0
                && d.transform.parent != null && d.transform.parent.name.IndexOf("Apparition", System.StringComparison.OrdinalIgnoreCase) < 0;
        }

        // The coded door into the shortcut room, so nobody gets shut in there when the team picks the main way
        private static readonly HashSet<string> FirstDoorRooms = new HashSet<string> { "M1_Silos_Cold_Intro_01", "M1_Silos_Intro_01", "M1_Intro_01", "Campaign_Interlude_Silo_To_Pipeworks_01" };

        private static readonly HashSet<string> reported = new HashSet<string>();

        // Rooms where the main way stays shut until the vote, and for good if the team takes the shortcut
        private static readonly HashSet<string> MainShutUntilVote = new HashSet<string> { "M1_Silos_Cold_Intro_01", "M1_Silos_Intro_01", "M1_Intro_01" };

        private static readonly Dictionary<string, (List<UT_Door> doors, GameObject seal)> mainHolds = new Dictionary<string, (List<UT_Door>, GameObject)>();

        private static string RoomName(M_Level level) => level != null ? level.name.Replace("(Clone)", "").Trim() : "";

        // The round hatch over the exit is the next level's SiloDoor, so look for it again until it's loaded
        private static void HoldMainWay(string id, M_Level level)
        {
            Transform exit = level != null ? level.GetLevelExit() : null;
            if (exit == null)
            {
                return;
            }
            if (!mainHolds.TryGetValue(id, out (List<UT_Door> doors, GameObject seal) h))
            {
                h = (new List<UT_Door>(), null);
                mainHolds[id] = h;
                mainHatches[id] = new List<UT_SimpleAnimatorController>();
                Plugin.Log.LogInfo($"Holding the main way in {level.name} shut until the team votes: {id}");
            }
            List<UT_SimpleAnimatorController> hatches = mainHatches[id];
            foreach (UT_SimpleAnimatorController a in Object.FindObjectsByType<UT_SimpleAnimatorController>(FindObjectsSortMode.None))
            {
                if (a == null || hatches.Contains(a) || !a.name.StartsWith("SiloDoor") || (a.transform.position - exit.position).sqrMagnitude > MainHatchReach * MainHatchReach) continue;
                hatches.Add(a);
                HeldHatches.Add(a);
                Plugin.Log.LogInfo($"Holding the main hatch shut: {a.transform.parent?.name}/{a.name}");
            }
            foreach (UT_SimpleAnimatorController a in hatches)
            {
                if (a != null && !shutHatches.Contains(a) && a.isActiveAndEnabled) SetHatch(a, shut: true);
            }
        }

        private const float MainHatchReach = 6f;

        // Only the hatch's "locked out" trigger, which sets the mass on anyone below it; its close trigger works as normal
        internal static bool UnderHeldHatch(Component zone) => zone != null && zone.name.StartsWith(LockedOutTrigger)
            && HeldHatches.Any(h => h != null && zone.transform.IsChildOf(h.transform));

        private const string LockedOutTrigger = "FailuretoAscendTrigger";
        internal static readonly HashSet<UT_SimpleAnimatorController> HeldHatches = new HashSet<UT_SimpleAnimatorController>();
        private static readonly HashSet<UT_SimpleAnimatorController> shutHatches = new HashSet<UT_SimpleAnimatorController>();
        private static readonly Dictionary<string, List<UT_SimpleAnimatorController>> mainHatches = new Dictionary<string, List<UT_SimpleAnimatorController>>();

        private static readonly AccessTools.FieldRef<UT_SimpleAnimatorController, Animator> HatchAnimator = AccessTools.FieldRefAccess<UT_SimpleAnimatorController, Animator>("animator");
        internal static readonly Dictionary<UT_SimpleAnimatorController, float> ReopenedHatches = new Dictionary<UT_SimpleAnimatorController, float>();

        // These hatches never reopen in the game, so play the close backwards with its sound
        private static void ReopenHatch(UT_SimpleAnimatorController a)
        {
            shutHatches.Remove(a);
            Animator anim = HatchAnimator(a) ?? a.GetComponentInChildren<Animator>();
            if (anim == null || !a.isActiveAndEnabled)
            {
                SetHatch(a, shut: false);
                return;
            }
            // Our shut set off the hatch's slam and locked-out pieces; put them back as they were before it closed
            foreach (Transform t in a.GetComponentsInChildren<Transform>(true))
            {
                if (t.name.StartsWith(LockedOutTrigger) || t.name.StartsWith("DamageZone")) t.gameObject.SetActive(false);
            }
            a.StartCoroutine(PlayBackwards(a, anim));
            AudioSource sound = a.GetComponent<AudioSource>();
            if (sound != null && sound.clip != null)
            {
                // Just the latch at the end of the close sound, not the warning beeps
                sound.Play();
                sound.time = Mathf.Min(LatchSoundAt, sound.clip.length - 0.1f);
            }
            Plugin.Log.LogInfo("Reopened the main hatch: " + a.name);
        }

        private const float LatchSoundAt = 2.6f;

        private static IEnumerator PlayBackwards(UT_SimpleAnimatorController a, Animator anim)
        {
            AnimatorStateInfo state = anim.GetCurrentAnimatorStateInfo(0);
            float length = Mathf.Max(0.5f, state.length);
            ReopenedHatches[a] = anim.speed;
            anim.SetBool("close", false);
            anim.speed = 0f;
            for (float t = 1f; t > 0f; t -= Time.deltaTime / length)
            {
                if (anim == null) yield break;
                anim.Play(state.fullPathHash, 0, t);
                anim.Update(0f);
                yield return null;
            }
            if (anim != null)
            {
                anim.Play(state.fullPathHash, 0, 0f);
                anim.Update(0f);
            }
        }

        private static void SetHatch(UT_SimpleAnimatorController a, bool shut)
        {
            bool held = HeldHatches.Remove(a);
            DoorSync.Applying = true;
            try
            {
                a.SetAnimatorBool(shut ? "close:true" : "close:false");
                if (shut) shutHatches.Add(a);
                else shutHatches.Remove(a);
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("Couldn't move the main hatch: " + e.Message);
            }
            finally
            {
                DoorSync.Applying = false;
                if (held) HeldHatches.Add(a);
            }
        }

        private static void LetMainWayGo(string id)
        {
            if (!mainHolds.TryGetValue(id, out (List<UT_Door> doors, GameObject seal) h))
            {
                return;
            }
            mainHolds.Remove(id);
            if (mainHatches.TryGetValue(id, out List<UT_SimpleAnimatorController> hatches))
            {
                mainHatches.Remove(id);
                foreach (UT_SimpleAnimatorController a in hatches)
                {
                    HeldHatches.Remove(a);
                    if (a != null && shutHatches.Contains(a) && ShortcutSync.VotedDown.Contains(id)) ReopenHatch(a);
                }
            }
            ShortcutDoors.Unhold(h.doors, new Component[0]);
            if (h.seal != null) Object.Destroy(h.seal);
            DoorSync.Applying = true;
            try
            {
                foreach (UT_Door d in h.doors)
                {
                    if (d != null && d.isActiveAndEnabled && !ShortcutDoors.IsLocked(d) && ShortcutSync.VotedDown.Contains(id)) d.Open();
                }
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("Couldn't reopen the main hatch: " + e.Message);
            }
            finally
            {
                DoorSync.Applying = false;
            }
        }

        private static readonly HashSet<string> SharedContainers = new HashSet<string> { "Scripting", "Entities", "Props", "Dev" };

        internal static void Ensure(string id, UT_BranchGenerator g, bool sealOnly)
        {
            if (g == null || (holds.TryGetValue(id, out Hold existing) && existing.Generator != null))
            {
                return;
            }
            M_Level level = LevelOf(g);
            Hold hold = new Hold { Generator = g };
            holds[id] = hold;
            try
            {
                if (!sealOnly && ShortcutSync.IsDiverLoader(g))
                {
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
                    Wiring.SideEffects(g, level, hold.Closes, hold.Blockers);
                    HashSet<Component> chain = Wiring.ShortcutChain(g, level);
                    hold.Doors.AddRange(chain.OfType<UT_Door>().Where(RealDoor));
                    hold.Movers.AddRange(chain.Where(c => c is UT_PathMover || c is UT_Platform || c is UT_SimpleAnimatorController));
                    if (FirstDoorRooms.Contains(RoomName(level)))
                    {
                        foreach (UT_Door first in level.GetComponentsInChildren<UT_Door>(true))
                        {
                            if (first.transform.parent != null && first.transform.parent.name == "Door_Vent_01" && !hold.Doors.Contains(first)) hold.Doors.Add(first);
                        }
                    }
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

        internal static void Refuse(UT_BranchGenerator g, string id)
        {
            if (refusedLogged.Add(id))
            {
                Plugin.Log.LogInfo("Kept a shortcut shut (the team hasn't voted for it): " + id);
            }
            // Re-armed once picked; re-arming now would refire its trigger every frame
            if (g != null) toRearm.Add(g);
            if (holds.TryGetValue(id, out Hold hold))
            {
                foreach (UT_Door d in hold.Closes)
                {
                    bool open;
                    try { open = d != null && ShortcutDoors.DoorAmount(d) > 0.5f; } catch { open = false; }
                    if (open && !reopen.Contains(d)) reopen.Add(d);
                }
                reopenFrame = Time.frameCount;
            }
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

        private static readonly Dictionary<ENV_WarpFissure, List<UT_BranchGenerator>> fissureTargets = new Dictionary<ENV_WarpFissure, List<UT_BranchGenerator>>();

        internal static bool FissureShut(ENV_WarpFissure fissure)
        {
            if (fissure == null || !ShortcutSync.Live || ShortcutSync.Applying)
            {
                return false;
            }
            Transform group = fissure.transform.parent != null ? fissure.transform.parent : fissure.transform;
            foreach (ENV_WarpFissure f in group.GetComponentsInChildren<ENV_WarpFissure>(true))
            {
                if (f != fissure && Vector3.Distance(f.transform.position, fissure.transform.position) > 3f)
                {
                    continue;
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

        private static readonly Dictionary<ENV_WarpFissure, bool> heldFissures = new Dictionary<ENV_WarpFissure, bool>();

        internal static void HeldFissure(ENV_WarpFissure f, bool open)
        {
            heldFissures[f] = (heldFissures.TryGetValue(f, out bool was) && was) || open;
        }

        private static void ReopenFissures()
        {
            if (heldFissures.Count == 0)
            {
                return;
            }
            foreach (KeyValuePair<ENV_WarpFissure, bool> pair in heldFissures.ToList())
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
            if (!fissureTargets.TryGetValue(f, out List<UT_BranchGenerator> list))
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
