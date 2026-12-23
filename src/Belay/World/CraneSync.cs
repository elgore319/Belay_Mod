using System.Collections.Generic;
using System.IO;
using Belay.Net;
using Belay.Players;
using HarmonyLib;
using Steamworks;
using UnityEngine;

namespace Belay.World
{
    // Pier cranes and the antenna: the player at the controls sends where it points and how far its tether is reeled,
    // so replayed button holds don't drift apart on each PC.
    public class CraneSync : MonoBehaviour
    {
        private const float SendInterval = 0.1f;
        private const float KeepDriving = 1f;
        private const float FollowFor = 1.5f;

        private static readonly AccessTools.FieldRef<VEH_Crane, float> CurAngle = AccessTools.FieldRefAccess<VEH_Crane, float>("curAngle");
        private static readonly AccessTools.FieldRef<VEH_Crane, float> CurTurn = AccessTools.FieldRefAccess<VEH_Crane, float>("curTurn");
        private static readonly AccessTools.FieldRef<VEH_Crane, float> CurReel = AccessTools.FieldRefAccess<VEH_Crane, float>("curReel");
        private static readonly AccessTools.FieldRef<VEH_Crane, float> TurnVelocity = AccessTools.FieldRefAccess<VEH_Crane, float>("turnVelocity");
        private static readonly AccessTools.FieldRef<VEH_Crane, float> TetherTarget = AccessTools.FieldRefAccess<VEH_Crane, float>("tetherDistanceTarget");
        private static readonly AccessTools.FieldRef<VEH_Crane, Quaternion> StartRot = AccessTools.FieldRefAccess<VEH_Crane, Quaternion>("startRot");

        private sealed class Remote
        {
            public float Angle, Tether, At;
        }

        // Cranes this PC's player drives, and when they last moved.
        private static readonly Dictionary<VEH_Crane, float> driving = new Dictionary<VEH_Crane, float>();
        private static readonly Dictionary<VEH_Crane, Remote> following = new Dictionary<VEH_Crane, Remote>();
        private float nextSend;

        internal static bool Live => NetSession.InLobbyRun;

        private void Start()
        {
            NetSession.Instance.On(PacketType.CraneState, Handle);
        }

        // Set while this player's own hand presses or lets go of a hold button (not a teammate's replay).
        internal static bool LocalPress;

        internal static void LocalInput(VEH_Crane crane)
        {
            if (crane != null && (LocalPress || driving.ContainsKey(crane)))
            {
                driving[crane] = Time.unscaledTime;
                following.Remove(crane);
            }
        }

        private void Update()
        {
            if (!Live)
            {
                driving.Clear();
                following.Clear();
                return;
            }
            if (driving.Count == 0 || Time.unscaledTime < nextSend)
            {
                return;
            }
            nextSend = Time.unscaledTime + SendInterval;
            var done = new List<VEH_Crane>();
            foreach (var pair in new List<KeyValuePair<VEH_Crane, float>>(driving))
            {
                VEH_Crane crane = pair.Key;
                if (crane == null)
                {
                    done.Add(crane);
                    continue;
                }
                bool moving = CurTurn(crane) != 0f || CurReel(crane) != 0f || Mathf.Abs(TurnVelocity(crane)) > 0.01f;
                if (moving)
                {
                    driving[crane] = Time.unscaledTime;
                }
                else if (Time.unscaledTime - pair.Value > KeepDriving)
                {
                    done.Add(crane);
                }
                string id = ButtonSync.ObjectId(crane);
                float angle = CurAngle(crane), tether = TetherTarget(crane);
                bool last = done.Contains(crane);
                NetSession.Instance.Send(PacketType.CraneState, w =>
                {
                    w.Write(id);
                    w.Write(angle);
                    w.Write(tether);
                }, reliable: last);
            }
            foreach (VEH_Crane c in done)
            {
                driving.Remove(c);
            }
        }

        private static void Handle(SteamId origin, BinaryReader r)
        {
            string id = r.ReadString();
            float angle = r.ReadSingle();
            float tether = r.ReadSingle();
            if (origin == NetSession.LocalId || !WorldSpace.Ready)
            {
                return;
            }
            VEH_Crane crane = IdLookup.Find<VEH_Crane>(id);
            if (crane == null || driving.ContainsKey(crane))
            {
                return; // not built here, or this player is at its controls too
            }
            if (!following.TryGetValue(crane, out Remote remote))
            {
                remote = new Remote();
                following[crane] = remote;
            }
            remote.Angle = angle;
            remote.Tether = tether;
            remote.At = Time.unscaledTime;
        }

        // After the crane's own Update: ease toward the driver's angle and reel.
        internal static void Follow(VEH_Crane crane)
        {
            if (!following.TryGetValue(crane, out Remote remote))
            {
                return;
            }
            bool fresh = Time.unscaledTime - remote.At < FollowFor;
            float k = fresh ? Mathf.Clamp01(Time.deltaTime * 8f) : 1f;
            float angle = Mathf.Lerp(CurAngle(crane), remote.Angle, k);
            float tether = Mathf.Lerp(TetherTarget(crane), remote.Tether, k);
            CurAngle(crane) = angle;
            TetherTarget(crane) = tether;
            crane.transform.localRotation = StartRot(crane) * Quaternion.Euler(0f, 0f, angle);
            if (crane.tether != null)
            {
                crane.tether.minDistance = tether;
                crane.tether.maxDistance = tether;
            }
            if (!fresh)
            {
                // Held where the driver left it while replayed holds still say it's moving.
                TurnVelocity(crane) = 0f;
                if (CurTurn(crane) == 0f && CurReel(crane) == 0f) following.Remove(crane);
            }
        }
    }

    [HarmonyPatch(typeof(VEH_Crane))]
    internal static class CranePatches
    {
        [HarmonyPatch(typeof(CL_HoldButton), nameof(CL_HoldButton.Interact), new[] { typeof(Clickable.InteractionInfo) })]
        [HarmonyPrefix]
        private static void PressStart() => CraneSync.LocalPress = true;

        [HarmonyPatch(typeof(CL_HoldButton), nameof(CL_HoldButton.Interact), new[] { typeof(Clickable.InteractionInfo) })]
        [HarmonyFinalizer]
        private static void PressEnd() => CraneSync.LocalPress = false;

        [HarmonyPatch(typeof(CL_HoldButton), nameof(CL_HoldButton.StopInteract))]
        [HarmonyPrefix]
        private static void LetGoStart() => CraneSync.LocalPress = true;

        [HarmonyPatch(typeof(CL_HoldButton), nameof(CL_HoldButton.StopInteract))]
        [HarmonyFinalizer]
        private static void LetGoEnd() => CraneSync.LocalPress = false;

        [HarmonyPatch(nameof(VEH_Crane.SetTurn))]
        [HarmonyPrefix]
        private static void Turn(VEH_Crane __instance)
        {
            if (CraneSync.Live && !ButtonSync.Applying) CraneSync.LocalInput(__instance);
        }

        [HarmonyPatch(nameof(VEH_Crane.SetReel))]
        [HarmonyPrefix]
        private static void Reel(VEH_Crane __instance)
        {
            if (CraneSync.Live && !ButtonSync.Applying) CraneSync.LocalInput(__instance);
        }

        [HarmonyPatch("Update")]
        [HarmonyPostfix]
        private static void Update(VEH_Crane __instance)
        {
            if (CraneSync.Live) CraneSync.Follow(__instance);
        }
    }
}
