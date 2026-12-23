using System.Collections.Generic;
using Crew.Net;
using Crew.Players;
using HarmonyLib;
using UnityEngine;

namespace Crew.World
{
    internal static class LevelKeep
    {
        private const float KeepBelow = 40f;

        // At most this many levels kept past what the game would have destroyed
        private const int MaxExtraLevels = 30;

        // A teammate silent this long still has their levels kept: a destroyed level can't come back
        private const float SilenceKept = 60f;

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

        // Where in the current branch the game wants to stop destroying, trimmed so teammates' levels stay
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

        // This spot is past gate: in a later level of the same branch, or above everything built on this PC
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

namespace Crew.World
{
    [HarmonyPatch(typeof(WorldLoader), nameof(WorldLoader.UnloadPreviousLevels))]
    internal static class UnloadAfterBuildPatch
    {
        private static readonly AccessTools.FieldRef<WorldLoader, bool> Loading = AccessTools.FieldRefAccess<WorldLoader, bool>("loading");

        private static readonly System.Reflection.MethodInfo UnloadRange = AccessTools.Method(typeof(WorldLoader), "UnloadLevelRange");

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
            // Remember what the trigger meant now: the build sets the branch's current level to the first new level when it finishes, and counting from there would unload the level the player is standing in
            WorldLoader.BranchInfo branch = __instance.currentBranch;
            WorldLoader.LevelInfo level = branch?.currentLevel;
            if (branch == null || level == null)
            {
                return false;
            }
            if (waiting && waitingOn != __instance)
            {
                waiting = false;
            }
            if (waiting && pendingBranch == branch && pendingLevel != null)
            {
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
