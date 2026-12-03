using UnityEngine;

namespace Belay.World
{
    /// <summary>
    /// Each PC builds the map as its own player climbs, and some levels pause building until you walk through a
    /// trigger. Spectators or dev teleports could end up where nothing was built ("No level found" on revive).
    /// This builds past those pauses until the spot is covered (the body must be at the map's top for the game to
    /// build).
    /// </summary>
    internal static class WorldCatchUp
    {
        /// <summary>Above the top of the map by more than this counts as "not built yet" (meters).</summary>
        private const float AboveSlack = 2f;

        private static M_Level lastNudged;

        /// <summary>The level whose bounds hold this spot, or null.</summary>
        internal static M_Level LevelAt(Vector3 worldPos)
        {
            M_Level best = null;
            float bestDist = float.MaxValue;
            foreach (M_Level level in Object.FindObjectsByType<M_Level>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (level == null) continue;
                Vector3 local = level.transform.worldToLocalMatrix.MultiplyPoint(worldPos);
                Bounds b = level.GetLocalBounds();
                b.Expand(4f);
                if (!b.Contains(local)) continue;
                float d = (b.center - local).sqrMagnitude;
                if (d < bestDist)
                {
                    bestDist = d;
                    best = level;
                }
            }
            return best;
        }

        /// <summary>The highest level built on the current path, or null.</summary>
        internal static M_Level TopLevel()
        {
            WorldLoader loader = WorldLoader.instance;
            WorldLoader.BranchInfo branch = loader != null ? loader.GetCurrentBranch() : null;
            if (branch == null || branch.levelTracker == null || branch.levelTracker.Count == 0)
            {
                return null;
            }
            for (int i = branch.levelTracker.Count - 1; i >= 0; i--)
            {
                M_Level level = branch.levelTracker[i]?.GetLevel();
                if (level != null)
                {
                    return level;
                }
            }
            return null;
        }

        internal static float TopOf(M_Level level)
        {
            Bounds b = level.GetLocalBounds();
            Matrix4x4 m = level.transform.localToWorldMatrix;
            float top = float.MinValue;
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = new Vector3(
                    (i & 1) == 0 ? b.min.x : b.max.x,
                    (i & 2) == 0 ? b.min.y : b.max.y,
                    (i & 4) == 0 ? b.min.z : b.max.z);
                top = Mathf.Max(top, m.MultiplyPoint(corner).y);
            }
            return top;
        }

        /// <summary>
        /// If this spot is above everything built and the top level is holding building back, let it continue.
        /// True when the spot is already covered.
        /// </summary>
        internal static bool Nudge(Vector3 worldPos)
        {
            if (LevelAt(worldPos) != null)
            {
                return true;
            }
            if (WorldLoader.instance == null || CL_GameManager.IsLoading())
            {
                return false;
            }
            M_Level top = TopLevel();
            if (top == null || worldPos.y < TopOf(top) + AboveSlack)
            {
                return false;
            }
            if (top.IsPausingGeneration())
            {
                if (lastNudged != top)
                {
                    lastNudged = top;
                    Plugin.Log.LogInfo("Building the map on past " + top.name + " to catch up with the team");
                }
                try
                {
                    top.ContinueGeneration();
                }
                catch (System.Exception e)
                {
                    Plugin.Log.LogWarning("Couldn't build the map on: " + e.Message);
                }
            }
            return false;
        }

        /// <summary>
        /// The spawn point of the built level (current branch) nearest this spot, or null. For when the spot itself
        /// has nothing built around it and never will on this PC.
        /// </summary>
        internal static Vector3? NearestBuiltSpot(Vector3 worldPos)
        {
            WorldLoader loader = WorldLoader.instance;
            WorldLoader.BranchInfo branch = loader != null ? loader.GetCurrentBranch() : null;
            if (branch == null || branch.levelTracker == null)
            {
                return null;
            }
            M_Level best = null;
            float bestDist = float.MaxValue;
            foreach (WorldLoader.LevelInfo info in branch.levelTracker)
            {
                M_Level level = info?.GetLevel();
                if (level == null) continue;
                Vector3 center = level.transform.localToWorldMatrix.MultiplyPoint(level.GetLocalBounds().center);
                float d = (center - worldPos).sqrMagnitude;
                if (d < bestDist)
                {
                    bestDist = d;
                    best = level;
                }
            }
            if (best == null)
            {
                return null;
            }
            if (!best.gameObject.activeSelf)
            {
                best.gameObject.SetActive(true);
            }
            return best.GetSpawnPosition();
        }

        /// <summary>A safe spot at the top of the map: the top level's exit, or else its spawn point.</summary>
        internal static Vector3? TopSpot()
        {
            M_Level top = TopLevel();
            if (top == null)
            {
                return null;
            }
            Transform exit = top.GetLevelExit();
            if (exit != null)
            {
                return exit.position + Vector3.up * 1f;
            }
            return top.GetSpawnPosition();
        }
    }
}
