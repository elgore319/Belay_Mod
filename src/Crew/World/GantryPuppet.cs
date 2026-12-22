using Crew.Net;
using HarmonyLib;
using UnityEngine;

namespace Crew.World
{
    // The gantry drone in the stress test rooms is a big solid thing players climb on
    [HarmonyPatch(typeof(DEN_GantryTurret), nameof(DEN_GantryTurret.Update))]
    internal static class GantryPuppet
    {
        private static void Prefix(DEN_GantryTurret __instance, out (bool held, Vector3 pos, Quaternion rot) __state)
        {
            __state = default;
            if (__instance == null || !NetSession.InLobbyRun || NetSession.Instance.IsHost || EnemyMotion.Instance == null
                || !EnemyMotion.Instance.IsFollowed(__instance))
            {
                return;
            }
            Transform t = __instance.transform;
            __state = (true, t.position, t.rotation);
        }

        private static void Postfix(DEN_GantryTurret __instance, (bool held, Vector3 pos, Quaternion rot) __state)
        {
            if (!__state.held || __instance == null)
            {
                return;
            }
            Transform t = __instance.transform;
            t.SetPositionAndRotation(__state.pos, __state.rot);
        }
    }
}
