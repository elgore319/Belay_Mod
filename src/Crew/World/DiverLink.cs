using System.Collections.Generic;
using Crew.Net;
using HarmonyLib;
using UnityEngine;

namespace Crew.World
{
    // The Hadal diver unparents itself from its level when it spawns so it outlives the level on the way down
    internal static class DiverLink
    {
        private static readonly Dictionary<DEN_HadalDiver, M_Level> homes = new Dictionary<DEN_HadalDiver, M_Level>();
        private static readonly Dictionary<DEN_HadalDiver, string> ids = new Dictionary<DEN_HadalDiver, string>();

        internal static void Remember(DEN_HadalDiver diver)
        {
            if (diver == null)
            {
                return;
            }
            M_Level level = diver.GetComponentInParent<M_Level>(true);
            if (level != null)
            {
                homes[diver] = level;
                ids[diver] = ButtonSync.ObjectId(diver);
            }
        }

        // Ids of things on a diver that left its level, built the same way as while it was in it, so a vote cast before the diver came and the shortcut it opens later name the same shortcut
        private static readonly Dictionary<Component, string> pinned = new Dictionary<Component, string>();

        internal static void Pin(Component c, string id)
        {
            if (c != null && !string.IsNullOrEmpty(id))
            {
                pinned[c] = id;
            }
        }

        internal static bool StableId(Component c, out string id)
        {
            id = null;
            if (c != null && pinned.Count > 0 && pinned.TryGetValue(c, out id))
            {
                return true;
            }
            if (ids.Count == 0 || c == null)
            {
                return false;
            }
            DEN_HadalDiver diver = c.GetComponentInParent<DEN_HadalDiver>(true);
            if (diver == null || diver.transform.parent != null || !ids.TryGetValue(diver, out string prefix))
            {
                return false;
            }
            var chain = new List<Transform>();
            for (Transform t = c.transform; t != null && t != diver.transform; t = t.parent)
            {
                chain.Add(t);
            }
            var sb = new System.Text.StringBuilder(prefix);
            for (int i = chain.Count - 1; i >= 0; i--)
            {
                sb.Append('/').Append(chain[i].GetSiblingIndex()).Append(chain[i].name);
            }
            id = sb.ToString();
            return true;
        }

        internal static bool OnDiver(Component c)
        {
            for (Transform t = c != null ? c.transform : null; t != null; t = t.parent)
            {
                if (t.GetComponent<M_Level>() != null)
                {
                    return false;
                }
                if (t.name.IndexOf("HadalDiver", System.StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        internal static M_Level LevelOf(Component c)
        {
            if (c == null)
            {
                return null;
            }
            M_Level level = c.GetComponentInParent<M_Level>(true);
            if (level != null)
            {
                return level;
            }
            DEN_HadalDiver diver = c.GetComponentInParent<DEN_HadalDiver>(true);
            if (diver != null && homes.TryGetValue(diver, out M_Level home) && home != null)
            {
                return home;
            }
            return null;
        }

        internal static IEnumerable<DEN_HadalDiver> DiversFrom(M_Level level)
        {
            if (level == null || homes.Count == 0)
            {
                yield break;
            }
            var dead = new List<DEN_HadalDiver>();
            foreach (var pair in homes)
            {
                if (pair.Key == null || pair.Value == null)
                {
                    dead.Add(pair.Key);
                    continue;
                }
                if (pair.Value == level && pair.Key.transform.parent == null)
                {
                    yield return pair.Key;
                }
            }
            foreach (DEN_HadalDiver d in dead)
            {
                homes.Remove(d);
                ids.Remove(d);
            }
        }
    }

    [HarmonyPatch(typeof(DEN_HadalDiver), "Start")]
    internal static class DiverLinkPatch
    {
        [HarmonyPrefix]
        private static void Prefix(DEN_HadalDiver __instance)
        {
            DiverLink.Remember(__instance);
        }
    }

    [HarmonyPatch(typeof(DEN_HadalDiver), nameof(DEN_HadalDiver.DestroyDiver))]
    internal static class DiverKeepLoaderPatch
    {
        [HarmonyPrefix]
        private static void Prefix(DEN_HadalDiver __instance)
        {
            if (NetSession.InLobbyRun && __instance != null)
            {
                ShortcutSync.KeepGenerators(__instance);
            }
        }
    }

    [HarmonyPatch(typeof(UT_BranchGenerator), nameof(UT_BranchGenerator.MovePlayerIntoBranch))]
    internal static class BranchMoveGuardPatch
    {
        private static readonly AccessTools.FieldRef<UT_BranchGenerator, M_GenerationBranch> Selected =
            AccessTools.FieldRefAccess<UT_BranchGenerator, M_GenerationBranch>("selectedBranch");

        [HarmonyPrefix]
        private static bool Prefix(UT_BranchGenerator __instance)
        {
            return Selected(__instance) != null;
        }
    }
}
