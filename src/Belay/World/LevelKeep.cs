using System.Collections.Generic;
using Belay.Net;
using Belay.Players;
using HarmonyLib;
using UnityEngine;

namespace Belay.World
{
    /// <summary>
    /// Each PC destroys the levels well below its own player whenever it builds more map (WorldLoader keeps five
    /// behind the current one, and ten after a reload). A destroyed level can't come back. In a lobby that left
    /// teammates further down standing over nothing on the leader's PC, and a revive or spectate down there put
    /// the leader into the void. This keeps every level a living teammate is in (and the stretch just below
    /// them) until they've climbed on, up to a limit so a teammate left far behind can't hold the whole map.
    /// </summary>
    internal static class LevelKeep
    {
        /// <summary>Also keep levels whose top is this far below the lowest teammate (meters).</summary>
        private const float KeepBelow = 40f;

        /// <summary>At most this many levels kept past what the game would have destroyed.</summary>
        private const int MaxExtraLevels = 30;

        /// <summary>
        /// A teammate silent this long (a load or network hitch) still has their levels kept: a destroyed level
        /// can't come back. Same as the wait before the run is called over.
        /// </summary>
        private const float SilenceKept = 60f;

        /// <summary>The lowest living teammate, local space, or null. One in a chamber counts where they'll come back out.</summary>
        internal static float? LowestTeammateY()
        {
            if (PlayerSync.Instance == null)
            {
                return null;
            }
            float? lowest = null;
            foreach (RemotePlayer remote in PlayerSync.Instance.Remotes.Values)
            {
                if (remote == null || remote.Latest.Dead || Time.unscaledTime - remote.LastReceived > SilenceKept)
                {
                    continue;
                }
                float y = remote.LocalPosition.y;
                if (MapSync.InChamber(remote.SteamId))
                {
                    if (!MapSync.ChamberExit(remote.SteamId, out Vector3 exit))
                    {
                        continue;
                    }
                    y = exit.y;
                }
                if (!lowest.HasValue || y < lowest.Value)
                {
                    lowest = y;
                }
            }
            return lowest;
        }

        /// <summary>
        /// Where in the current branch the game wants to stop destroying (exclusive), trimmed so teammates' levels
        /// stay. Returns <paramref name="end"/> unchanged when nobody needs them.
        /// </summary>
        internal static int KeepFrom(List<WorldLoader.LevelInfo> tracker, int start, int end)
        {
            if (!NetSession.InLobbyRun || tracker == null || end <= start)
            {
                return end;
            }
            float? lowest = LowestTeammateY();
            if (!lowest.HasValue)
            {
                return end;
            }
            int keepFrom = end;
            for (int i = start; i < end && i < tracker.Count; i++)
            {
                M_Level level = tracker[i]?.GetLevel();
                if (level == null)
                {
                    continue;
                }
                if (WorldCatchUp.TopOf(level) >= lowest.Value - KeepBelow)
                {
                    keepFrom = i;
                    break;
                }
            }
            return Mathf.Max(keepFrom, end - MaxExtraLevels, start);
        }

        // ---------------------------------------------------------------- Who has gone on

        /// <summary>
        /// This spot is past <paramref name="gate"/>: in a later level of the same branch (and out of the gate's
        /// own room), or above everything built on this PC. A teammate there has already come through, so the
        /// gate shouldn't wait for them. Teammates in a separate room (the shop) never count as gone on.
        /// </summary>
        internal static bool GoneOn(M_Level gate, RemotePlayer remote, System.Func<Vector3, bool> inGateRoom)
        {
            if (gate == null || remote == null || MapSync.InChamber(remote.SteamId))
            {
                return false;
            }
            Vector3 pos = remote.LocalPosition;
            if (inGateRoom != null && inGateRoom(pos))
            {
                return false;
            }
            WorldLoader loader = WorldLoader.instance;
            WorldLoader.BranchInfo branch = loader != null ? loader.GetCurrentBranch() : null;
            List<WorldLoader.LevelInfo> tracker = branch?.levelTracker;
            if (tracker == null || tracker.Count == 0)
            {
                return false;
            }
            int gateIndex = -1;
            int bestIndex = -1;
            float bestDist = float.MaxValue;
            M_Level top = null;
            for (int i = 0; i < tracker.Count; i++)
            {
                M_Level level = tracker[i]?.GetLevel();
                if (level == null)
                {
                    continue;
                }
                top = level;
                if (level == gate)
                {
                    gateIndex = i;
                }
                Vector3 local = level.transform.worldToLocalMatrix.MultiplyPoint(pos);
                Bounds b = level.GetLocalBounds();
                b.Expand(4f);
                if (!b.Contains(local))
                {
                    continue;
                }
                float d = (b.center - local).sqrMagnitude;
                if (d < bestDist)
                {
                    bestDist = d;
                    bestIndex = i;
                }
            }
            if (gateIndex < 0)
            {
                return false;
            }
            if (bestIndex >= 0)
            {
                return bestIndex > gateIndex;
            }
            // In no level built here: past the top of the map means they climbed on ahead of this PC's building.
            // Only on the main climb: in a branch (a shortcut, the Hadal) the old way can lie above it, and
            // someone still back there hasn't gone on.
            return branch.parentLevel == null && top != null && pos.y > WorldCatchUp.TopOf(top) + 2f;
        }
    }

    [HarmonyPatch(typeof(WorldLoader), "UnloadLevelRange")]
    internal static class LevelKeepPatch
    {
        [HarmonyPrefix]
        private static void Prefix(WorldLoader __instance, int start, ref int end)
        {
            try
            {
                List<WorldLoader.LevelInfo> tracker = __instance.GetCurrentBranch()?.levelTracker;
                int keep = LevelKeep.KeepFrom(tracker, start, end);
                if (keep < end)
                {
                    Plugin.Log.LogInfo($"Keeping {end - keep} level(s) below for teammates still down there");
                    end = keep;
                }
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("Couldn't check teammates before unloading levels: " + e.Message);
            }
        }
    }
}

namespace Belay.World
{
    /// <summary>
    /// A segment end (e.g. Habitation's lab ending) resumes building the next stretch and unloads the old one from
    /// the same trigger. In a lobby the unloading waits until everyone is through the door, so it could land while
    /// the next stretch was still being built. The builder had counted the levels when it started and indexed
    /// past the end of the shortened list: it threw, never finished, and the game sat on LOADING for good. Unloading
    /// now waits until the build is done.
    /// </summary>
    [HarmonyPatch(typeof(WorldLoader), nameof(WorldLoader.UnloadPreviousLevels))]
    internal static class UnloadAfterBuildPatch
    {
        private static readonly AccessTools.FieldRef<WorldLoader, bool> Loading = AccessTools.FieldRefAccess<WorldLoader, bool>("loading");

        private static readonly System.Reflection.MethodInfo UnloadRange = AccessTools.Method(typeof(WorldLoader), "UnloadLevelRange");

        /// <summary>The unload waiting for the build: its branch, the level it counts from, and how far back to keep.</summary>
        private static WorldLoader.BranchInfo pendingBranch;
        private static WorldLoader.LevelInfo pendingLevel;
        private static int pendingOffset;
        private static bool waiting;
        private static WorldLoader waitingOn;

        [HarmonyPrefix]
        private static bool Prefix(WorldLoader __instance, int offset)
        {
            if (__instance == null || !Loading(__instance))
            {
                return true;
            }
            // Remember what the trigger meant now: the build sets the branch's current level to the first new
            // level when it finishes, and counting from there would unload the level the player is standing in.
            WorldLoader.BranchInfo branch = __instance.currentBranch;
            WorldLoader.LevelInfo level = branch?.currentLevel;
            if (branch == null || level == null)
            {
                return false;
            }
            if (waiting && waitingOn != __instance)
            {
                waiting = false; // the old map's loader is gone, and its wait with it
            }
            if (waiting && pendingBranch == branch && pendingLevel != null)
            {
                // Several triggers while one build runs: keep the one that unloads the least.
                int had = branch.levelTracker.IndexOf(pendingLevel) - pendingOffset;
                int now = branch.levelTracker.IndexOf(level) - offset;
                if (now < had)
                {
                    pendingLevel = level;
                    pendingOffset = offset;
                }
                return false;
            }
            pendingBranch = branch;
            pendingLevel = level;
            pendingOffset = offset;
            if (!waiting)
            {
                waiting = true;
                waitingOn = __instance;
                Plugin.Log.LogInfo("Unloading the old levels once the next stretch has finished building");
                __instance.StartCoroutine(AfterBuild(__instance));
            }
            return false;
        }

        private static System.Collections.IEnumerator AfterBuild(WorldLoader loader)
        {
            float giveUp = Time.unscaledTime + 120f;
            while (loader != null && Loading(loader) && Time.unscaledTime < giveUp)
            {
                yield return null;
            }
            waiting = false;
            WorldLoader.BranchInfo branch = pendingBranch;
            WorldLoader.LevelInfo level = pendingLevel;
            int offset = pendingOffset;
            pendingBranch = null;
            pendingLevel = null;
            if (loader == null || Loading(loader) || branch == null || level == null)
            {
                yield break;
            }
            if (loader.currentBranch != branch)
            {
                Plugin.Log.LogInfo("Skipped a waiting unload: the map switched branches meanwhile");
                yield break;
            }
            int end = branch.levelTracker.IndexOf(level) - offset;
            if (end >= 0)
            {
                UnloadRange.Invoke(loader, new object[] { 0, end });
            }
        }
    }
}
