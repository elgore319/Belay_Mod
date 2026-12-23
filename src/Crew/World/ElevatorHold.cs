using System.Collections.Generic;
using Crew.Net;
using Crew.Players;
using HarmonyLib;
using UnityEngine;

namespace Crew.World
{
    /// <summary>
    /// An interlude elevator with some of the team aboard won't leave until every living player is on, quietly.
    /// Empty elevators are never held. Every PC checks for its own copy. Covers UT_PathMover and UT_Platform.
    /// </summary>
    public class ElevatorHold : MonoBehaviour
    {
        public static ElevatorHold Instance { get; private set; }

        /// <summary>Set while Crew releases a held start, so the patches let it through.</summary>
        internal static bool Releasing;

        private const float AboardSlack = 1f;

        private readonly Dictionary<Component, System.Action> held = new Dictionary<Component, System.Action>();
        private readonly List<KeyValuePair<Component, System.Action>> scratch = new List<KeyValuePair<Component, System.Action>>();

        private void Awake()
        {
            Instance = this;
        }

        internal static bool Live => Instance != null && !Releasing && NetSession.InLobbyRun;

        /// <summary>Returns false (hold it) when this mover should wait for the team before starting.</summary>
        internal bool OnStart(Component mover, Transform car, System.Action start)
        {
            M_Level level = mover.GetComponentInParent<M_Level>();
            if (!InterludeGate.IsGatedRoom(level) || car == null)
            {
                return true;
            }
            if (!ShouldWait(level, car, out List<string> missing, out _))
            {
                held.Remove(mover);
                return true;
            }
            if (!held.ContainsKey(mover))
            {
                Plugin.Log.LogInfo($"Elevator held for {string.Join(", ", missing)}: {ButtonSync.ObjectId(mover)}");
            }
            held[mover] = start;
            return false;
        }

        /// <summary>True when someone is aboard but not every living player is.</summary>
        private static bool ShouldWait(M_Level level, Transform car, out List<string> missing, out bool anyoneAboard)
        {
            Bounds bounds;
            anyoneAboard = false;
            if (!CarBounds(car, out bounds))
            {
                missing = new List<string>();
                anyoneAboard = true; // can't tell who's aboard: don't keep it held on that
                return false;
            }
            System.Func<Vector3, bool> aboard = p => bounds.Contains(p);
            ENT_Player me = ENT_Player.playerObject;
            bool meAlive = me != null && !me.dead;
            bool meAboard = meAlive && aboard(me.transform.position);
            anyoneAboard = meAboard;
            foreach (RemotePlayer remote in PlayerSync.Instance.Remotes.Values)
            {
                if (remote != null && !remote.Latest.Dead && remote.Present && aboard(remote.LocalPosition))
                {
                    anyoneAboard = true;
                }
            }
            missing = InterludeGate.Missing(aboard, level);
            if (meAlive && !meAboard)
            {
                missing.Insert(0, "you");
            }
            return anyoneAboard && missing.Count > 0;
        }

        /// <summary>The space the car takes up: its solid colliders, a little bigger.</summary>
        private static bool CarBounds(Transform car, out Bounds bounds)
        {
            bounds = default;
            bool any = false;
            foreach (Collider c in car.GetComponentsInChildren<Collider>())
            {
                if (c == null || c.isTrigger || !c.enabled)
                {
                    continue;
                }
                if (!any)
                {
                    bounds = c.bounds;
                    any = true;
                }
                else
                {
                    bounds.Encapsulate(c.bounds);
                }
            }
            if (any)
            {
                bounds.Expand(AboardSlack * 2f);
                // Room to stand on the floor.
                bounds.Encapsulate(bounds.max + Vector3.up * 2f);
            }
            return any;
        }

        private void Update()
        {
            if (held.Count == 0)
            {
                return;
            }
            if (Instance == null || NetSession.Instance == null || !WorldSpace.Ready)
            {
                held.Clear();
                return;
            }
            if (!NetSession.Instance.InLobby)
            {
                // Out of the lobby (the host closed it, or we left): nobody to wait for, so a held elevator goes.
                ReleaseAll();
                return;
            }
            scratch.Clear();
            scratch.AddRange(held);
            foreach (var pair in scratch)
            {
                if (pair.Key == null)
                {
                    held.Remove(pair.Key);
                    continue;
                }
                Transform car = CarOf(pair.Key);
                bool anyoneAboard = false;
                if (car != null && ShouldWait(pair.Key.GetComponentInParent<M_Level>(), car, out List<string> missing, out anyoneAboard))
                {
                    continue;
                }
                if (car != null && !anyoneAboard)
                {
                    continue; // everyone stepped off: it waits for the team to board rather than leaving empty
                }
                held.Remove(pair.Key);
                Plugin.Log.LogInfo("Everyone's aboard, elevator going: " + ButtonSync.ObjectId(pair.Key));
                Releasing = true;
                try
                {
                    pair.Value();
                }
                finally
                {
                    Releasing = false;
                }
            }
        }

        private void ReleaseAll()
        {
            var starts = new List<KeyValuePair<Component, System.Action>>(held);
            held.Clear();
            foreach (var pair in starts)
            {
                if (pair.Key == null) continue;
                Releasing = true;
                try { pair.Value(); }
                catch (System.Exception e) { Plugin.Log.LogWarning("Couldn't start a held elevator: " + e.Message); }
                finally { Releasing = false; }
            }
        }

        /// <summary>The game stopped this mover itself: a start held from before mustn't run later.</summary>
        internal void Forget(Component mover)
        {
            held.Remove(mover);
        }

        internal static Transform CarOf(Component mover)
        {
            if (mover is UT_PathMover path) return path.moveObject;
            return mover.transform;
        }
    }

    [HarmonyPatch]
    internal static class ElevatorHoldPatches
    {
        [HarmonyPatch(typeof(UT_PathMover), nameof(UT_PathMover.StartMove))]
        [HarmonyPrefix]
        private static bool PathStart(UT_PathMover __instance)
        {
            if (!ElevatorHold.Live || __instance.active || __instance.loop)
            {
                return true;
            }
            UT_PathMover mover = __instance;
            return ElevatorHold.Instance.OnStart(mover, mover.moveObject, () => mover.StartMove());
        }

        [HarmonyPatch(typeof(UT_Platform), nameof(UT_Platform.SetMoveSpeed))]
        [HarmonyPrefix]
        private static bool PlatformSpeed(UT_Platform __instance, float m, float ___moveSpeed)
        {
            if (ElevatorHold.Live && Mathf.Approximately(m, 0f))
            {
                ElevatorHold.Instance.Forget(__instance);
            }
            if (!ElevatorHold.Live || Mathf.Approximately(m, 0f) || !Mathf.Approximately(___moveSpeed, 0f))
            {
                return true;
            }
            UT_Platform platform = __instance;
            return ElevatorHold.Instance.OnStart(platform, platform.transform, () => platform.SetMoveSpeed(m));
        }
    }
}
