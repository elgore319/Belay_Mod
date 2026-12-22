using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using Crew.Net;
using HarmonyLib;

namespace Crew.Patches
{
    // The winter update's Daily mode picks its gamemode and starting loadout from the current UTC date
    [HarmonyPatch(typeof(M_Gamemode_Daily), nameof(M_Gamemode_Daily.SetupRandomAttributes))]
    internal static class DailySync
    {
        private const string Tag = "daily:";

        internal static string HostCode(M_Gamemode mode)
        {
            return mode is M_Gamemode_Daily ? Tag + DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture) : null;
        }

        private static DateTime Now()
        {
            NetSession net = NetSession.Instance;
            List<string> settings = net != null && net.InLobby ? net.CurrentRun.Settings : null;
            if (settings != null)
            {
                foreach (string s in settings)
                {
                    if (s.StartsWith(Tag, StringComparison.Ordinal)
                        && long.TryParse(s.Substring(Tag.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out long ticks))
                    {
                        return new DateTime(ticks, DateTimeKind.Utc);
                    }
                }
            }
            return DateTime.UtcNow;
        }

        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo utcNow = AccessTools.PropertyGetter(typeof(DateTime), nameof(DateTime.UtcNow));
            MethodInfo now = AccessTools.Method(typeof(DailySync), nameof(Now));
            foreach (CodeInstruction ins in instructions)
            {
                if (ins.Calls(utcNow))
                {
                    ins.operand = now;
                }
                yield return ins;
            }
        }
    }
}
