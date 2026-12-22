using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace Crew.World
{
    // A flying enemy this PC copies from another PC is held kinematic where that PC says it is
    internal static class FollowedFlierPatches
    {
        private static bool Skip(Component c) => !EnemyMotion.Held(c);

        [HarmonyPatch]
        private static class BasicFlierMovement
        {
            private static MethodBase target;

            private static bool Prepare()
            {
                target = AccessTools.Method(typeof(DenizenMovement_BasicFlier), "Movement");
                if (target == null) Plugin.Log.LogWarning("Flier movement not found; held fliers keep flying themselves");
                return target != null;
            }

            private static MethodBase TargetMethod() => target;

            private static readonly AccessTools.FieldRef<DenizenMovementModule, GameEntity> Ent =
                AccessTools.FieldRefAccess<DenizenMovementModule, GameEntity>("ent");

            private static bool Prefix(DenizenMovement_BasicFlier __instance) => Skip(Ent(__instance));
        }

        [HarmonyPatch]
        private static class BloodbugFly
        {
            private static MethodBase target;

            private static bool Prepare()
            {
                target = AccessTools.Method(typeof(DEN_Bloodbug), "Fly");
                return target != null;
            }

            private static MethodBase TargetMethod() => target;

            private static bool Prefix(DEN_Bloodbug __instance) => Skip(__instance);
        }

        [HarmonyPatch]
        private static class BloodbugCrawl
        {
            private static MethodBase target;

            private static bool Prepare()
            {
                target = AccessTools.Method(typeof(DEN_Bloodbug), "Crawl");
                return target != null;
            }

            private static MethodBase TargetMethod() => target;

            private static bool Prefix(DEN_Bloodbug __instance) => Skip(__instance);
        }

        [HarmonyPatch]
        private static class BloodbugBanking
        {
            private static MethodBase target;

            private static bool Prepare()
            {
                target = AccessTools.Method(typeof(DEN_Bloodbug), "ApplyBankingRotation");
                return target != null;
            }

            private static MethodBase TargetMethod() => target;

            private static bool Prefix(DEN_Bloodbug __instance) => Skip(__instance);
        }

        [HarmonyPatch]
        private static class DroneFly
        {
            private static MethodBase target;

            private static bool Prepare()
            {
                target = AccessTools.Method(typeof(DEN_Drone), "Fly");
                return target != null;
            }

            private static MethodBase TargetMethod() => target;

            private static bool Prefix(DEN_Drone __instance) => Skip(__instance);
        }

        [HarmonyPatch]
        private static class DroneBanking
        {
            private static MethodBase target;

            private static bool Prepare()
            {
                target = AccessTools.Method(typeof(DEN_Drone), "ApplyBankingRotation");
                return target != null;
            }

            private static MethodBase TargetMethod() => target;

            private static bool Prefix(DEN_Drone __instance) => Skip(__instance);
        }
    }
}
