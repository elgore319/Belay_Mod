using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;

namespace Crew.Patches
{
    // The game numbers levels with one counter for the whole map
    internal static class BranchKeys
    {
        private class Salt
        {
            public int Value;
        }

        private static readonly ConditionalWeakTable<WorldLoader.BranchInfo, Salt> Salts = new ConditionalWeakTable<WorldLoader.BranchInfo, Salt>();
        private static readonly FieldInfo LevelIdsField = AccessTools.Field(typeof(WorldLoader.BranchInfo), "levelIDs");
        private static readonly FieldInfo BranchesField = AccessTools.Field(typeof(WorldLoader), "branches");
        private static readonly FieldInfo IdCounterField = AccessTools.Field(typeof(WorldLoader), "idCounter");
        private static readonly FieldInfo IdField = AccessTools.Field(typeof(WorldLoader.BranchInfo.LevelId), "id");

        internal static void Register(WorldLoader.BranchInfo branch, int salt)
        {
            if (branch == null) return;
            Salts.Remove(branch);
            Salts.Add(branch, new Salt { Value = salt });
        }

        internal static int SaltOf(WorldLoader.BranchInfo branch)
        {
            return branch != null && Salts.TryGetValue(branch, out Salt s) ? s.Value : 0;
        }

        internal static int CountOf(WorldLoader.BranchInfo branch)
        {
            return branch != null && LevelIdsField?.GetValue(branch) is ICollection ids ? ids.Count : 0;
        }

        internal static string BuildKey(WorldLoader.BranchInfo branch) => SaltOf(branch) + ":" + CountOf(branch);

        // The level being spawned right now: its branch's salt mixed with its place in that branch
        internal static int? SpawningLevelKey()
        {
            WorldLoader loader = WorldLoader.instance;
            if (loader == null || IdCounterField == null || BranchesField == null || IdField == null) return null;
            int id = (int)IdCounterField.GetValue(loader) - 1;
            if (!(BranchesField.GetValue(loader) is IEnumerable branches)) return null;
            foreach (object o in branches)
            {
                var branch = o as WorldLoader.BranchInfo;
                if (!(LevelIdsField.GetValue(branch) is IList ids) || ids.Count == 0) continue;
                object last = ids[ids.Count - 1];
                if (last != null && (int)IdField.GetValue(last) == id)
                {
                    unchecked
                    {
                        return SaltOf(branch) * 7919 + ids.Count - 1;
                    }
                }
            }
            return null;
        }
    }
}
