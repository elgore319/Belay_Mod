using System.Collections.Generic;
using System.IO;
using Crew.Net;
using Crew.Players;
using HarmonyLib;
using Steamworks;
using UnityEngine;

namespace Crew.World
{
    public class GantryCells : MonoBehaviour
    {
        internal static bool Applying;

        private static readonly Dictionary<UT_Door, bool> slots = new Dictionary<UT_Door, bool>();

        private void Start()
        {
            NetSession.Instance.On(PacketType.GantryCellTaken, HandleTaken);
        }

        // The drone's lever pops its power cells by closing these; the lever pull itself is already shared
        internal static bool IsSlot(UT_Door door)
        {
            if (door == null)
            {
                return false;
            }
            if (slots.TryGetValue(door, out bool known))
            {
                return known;
            }
            DEN_GantryTurret g = door.GetComponentInParent<DEN_GantryTurret>(true);
            bool result = g != null && g.batterySlots != null && g.batterySlots.Contains(door);
            if (slots.Count > 512)
            {
                slots.Clear();
            }
            slots[door] = result;
            return result;
        }

        internal static void ShareTaken(DEN_GantryTurret g)
        {
            NetSession net = NetSession.Instance;
            if (Applying || g == null || net == null || !net.InLobby || !WorldSpace.Ready || EnemySync.Instance == null)
            {
                return;
            }
            string kind = EnemySync.KindOf(g);
            Vector3 spawn = EnemySync.Instance.SpawnOf(g);
            Vector3 now = WorldSpace.ToShared(g.transform.position);
            net.Send(PacketType.GantryCellTaken, w =>
            {
                w.Write(kind);
                w.WriteVector(spawn);
                w.WriteVector(now);
            });
            Plugin.Log.LogInfo("Took a power cell from a gantry drone: " + kind);
        }

        private static void HandleTaken(SteamId origin, BinaryReader r)
        {
            string kind = r.ReadString();
            Vector3 spawn = r.ReadVector();
            Vector3 now = r.ReadVector();
            if (origin == NetSession.LocalId || !WorldSpace.Ready || EnemySync.Instance == null)
            {
                return;
            }
            if (!(EnemySync.Instance.Find(kind, spawn, now) is DEN_GantryTurret g) || g.dead)
            {
                Plugin.Log.LogInfo("Teammate took a power cell from a gantry drone that isn't here: " + kind);
                return;
            }
            Applying = true;
            try
            {
                g.OnRemoveBattery();
                Plugin.Log.LogInfo("Teammate took a power cell from a gantry drone: " + kind);
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("Couldn't apply a teammate's power cell grab: " + e.Message);
            }
            finally
            {
                Applying = false;
            }
        }

        [HarmonyPatch(typeof(DEN_GantryTurret), nameof(DEN_GantryTurret.OnRemoveBattery))]
        private static class TakenPatch
        {
            private static void Postfix(DEN_GantryTurret __instance)
            {
                try
                {
                    ShareTaken(__instance);
                }
                catch (System.Exception e)
                {
                    Plugin.Log.LogWarning("Power cell grab not shared: " + e.Message);
                }
            }
        }
    }
}
