using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using Belay.Net;
using HarmonyLib;

namespace Belay.Patches
{
    /// <summary>
    /// The winter update's Daily mode picks its gamemode and starting loadout from the current UTC date. Players
    /// who start a few seconds apart around midnight UTC could get different ones. The host's start time rides
    /// along with the run (as an extra run setting, which older versions ignore), and every PC reads the date
    /// from it instead of its own clock.
    /// </summary>
    [HarmonyPatch(typeof(M_Gamemode_Daily), nameof(M_Gamemode_Daily.SetupRandomAttributes))]
    internal static class DailySync
    {
        private const string Tag = "daily:";

        /// <summary>Host: the time this Daily run starts, as a run setting, or null if this isn't a Daily.</summary>
        internal static string HostCode(M_Gamemode mode)
        {
            return mode is M_Gamemode_Daily ? Tag + DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture) : null;
        }

        /// <summary>The run's Daily time from the host, or this PC's clock.</summary>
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
