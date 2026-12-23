using System.Collections.Generic;
using Crew.Net;
using HarmonyLib;
using UnityEngine;

namespace Crew.World
{
    /// <summary>
    /// Other level controls, shared like buttons (see ButtonSync): hold buttons and cranks run their events on
    /// every PC; lever angles stream and each PC hits the same snap points; one-shot hand triggers fire for
    /// everyone. Controls that buy or act on your own player stay local.
    /// </summary>
    public class InteractionSync : MonoBehaviour
    {
        public static InteractionSync Instance { get; private set; }

        internal enum HoldKind : byte { Start = 0, Stop = 1, Fail = 2, Finish = 3 }

        private const float LeverSendInterval = 0.1f;

        private readonly HashSet<CL_HoldLever> heldLevers = new HashSet<CL_HoldLever>();
        private readonly Dictionary<CL_HoldLever, float> lastSentAngle = new Dictionary<CL_HoldLever, float>();
        private readonly Dictionary<string, Component> lookup = new Dictionary<string, Component>();
        private float nextLeverSend;

        private static readonly AccessTools.FieldRef<CL_HoldLever, float> LeverAngle = AccessTools.FieldRefAccess<CL_HoldLever, float>("currentAngle");
        internal static readonly AccessTools.FieldRef<CL_HoldLever, bool> LeverRanThisFrame = AccessTools.FieldRefAccess<CL_HoldLever, bool>("hasRunForAFrame");
        internal static readonly AccessTools.FieldRef<UT_HandTrigger, bool> HandHasRun = AccessTools.FieldRefAccess<UT_HandTrigger, bool>("hasRun");

        private void Awake()
        {
            Instance = this;
        }

        private void Start()
        {
            NetSession.Instance.On(PacketType.HoldInteract, (origin, r) => ApplyHold(r.ReadString(), (HoldKind)r.ReadByte()));
            NetSession.Instance.On(PacketType.LeverAngle, (origin, r) => ApplyLever(r.ReadString(), r.ReadSingle()));
            NetSession.Instance.On(PacketType.HandTouch, (origin, r) => ApplyHandTouch(r.ReadString()));
            NetSession.Instance.On(PacketType.LeverSnap, (origin, r) => ApplyLeverSnap(r.ReadString(), r.ReadInt32(), true));
        }

        internal static bool Live => Instance != null && NetSession.InLobbyRun && !ButtonSync.Applying;

        // ---------------------------------------------------------------- Sending

        internal static bool Shareable(CL_HoldButton b)
        {
            return ButtonSync.Shareable(b, b.activeEvent, b.stopEvent, b.finishEvent, b.failEvent);
        }

        internal void SendHold(CL_HoldButton b, HoldKind kind)
        {
            string id = ButtonSync.ObjectId(b);
            if (!Shareable(b))
            {
                Plugin.Log.LogInfo($"Hold control kept local ({kind}): {id}");
                return;
            }
            Plugin.Log.LogInfo($"Hold control {kind}: {id}");
            NetSession.Instance.Send(PacketType.HoldInteract, w =>
            {
                w.Write(id);
                w.Write((byte)kind);
            });
            if (b is CL_HoldLever lever)
            {
                if (kind == HoldKind.Start)
                {
                    heldLevers.Add(lever);
                }
                else
                {
                    SendLever(lever);
                    heldLevers.Remove(lever);
                }
            }
        }

        internal void SendHandTouch(UT_HandTrigger trigger)
        {
            string id = ButtonSync.ObjectId(trigger);
            if (!ButtonSync.Shareable(trigger, trigger.onEnter))
            {
                Plugin.Log.LogInfo("Hand trigger kept local: " + id);
                return;
            }
            Plugin.Log.LogInfo("Hand trigger: " + id);
            NetSession.Instance.Send(PacketType.HandTouch, w => w.Write(id));
        }

        /// <summary>Set while a teammate's lever snap is replayed here, so it isn't sent back.</summary>
        internal static bool ApplyingSnap;

        /// <summary>
        /// The local player pulled a lever into one of its snap points. Streaming the angle alone wasn't enough:
        /// a lever that springs back to its nearest snap when nobody holds it (the Hadal diver's summon lever)
        /// never reached the snap on teammates' PCs, so its event only ran for the puller.
        /// </summary>
        internal void SendLeverSnap(CL_HoldLever lever, int index)
        {
            string id = ButtonSync.ObjectId(lever);
            if (!ButtonSync.Shareable(lever, lever.snapPoints[index].onEntered))
            {
                Plugin.Log.LogInfo($"Lever snap kept local ({index}): {id}");
                return;
            }
            Plugin.Log.LogInfo($"Lever snap {index}: {id}");
            waitingSnaps.Remove(id); // our pull is newer than a teammate's that was waiting
            NetSession.Instance.Send(PacketType.LeverSnap, w =>
            {
                w.Write(id);
                w.Write(index);
            });
        }

        // Teammates' lever pulls that couldn't land yet (lever not loaded or switched off, map building, in this
        // player's hand): tried again for a while, so the lever's event still runs here.
        private readonly Dictionary<string, (int index, float until)> waitingSnaps = new Dictionary<string, (int, float)>();
        private float nextSnapRetry;
        private int snapsRun;
        private const float SnapWait = 120f;

        private void RetrySnaps()
        {
            if (waitingSnaps.Count == 0 || Time.unscaledTime < nextSnapRetry)
            {
                return;
            }
            nextSnapRetry = Time.unscaledTime + 1f;
            int run = NetSession.Instance != null && NetSession.Instance.InLobby ? NetSession.Instance.CurrentRun.RunId : 0;
            if (run != snapsRun)
            {
                snapsRun = run;
                waitingSnaps.Clear(); // the last run's pulls don't belong to this one
                return;
            }
            if (!Live || LoadGuard.Busy)
            {
                return;
            }
            foreach (var pair in new List<KeyValuePair<string, (int index, float until)>>(waitingSnaps))
            {
                waitingSnaps.Remove(pair.Key);
                if (Time.unscaledTime < pair.Value.until)
                {
                    ApplyLeverSnap(pair.Key, pair.Value.index, false, pair.Value.until);
                }
            }
        }

        private void WaitSnap(string id, int index, float until)
        {
            if (waitingSnaps.Count == 0 && NetSession.Instance != null && NetSession.Instance.InLobby)
            {
                snapsRun = NetSession.Instance.CurrentRun.RunId;
            }
            waitingSnaps[id] = (index, until > 0f ? until : Time.unscaledTime + SnapWait);
        }

        private static bool InHand(CL_HoldLever lever)
        {
            return Traverse.Create(lever).Field("hands").GetValue<System.Collections.IList>()?.Count > 0;
        }

        private void ApplyLeverSnap(string id, int index, bool fresh, float until = 0f)
        {
            if (LoadGuard.Busy)
            {
                // Running the lever's event while the map builds can hang the load.
                WaitSnap(id, index, until);
                return;
            }
            CL_HoldLever lever = IdLookup.Find<CL_HoldLever>(id, FindObjectsInactive.Include);
            if (lever == null || lever.snapPoints == null || index < 0 || index >= lever.snapPoints.Length || !lever.gameObject.activeInHierarchy)
            {
                if (fresh)
                {
                    Plugin.Log.LogInfo($"Teammate pulled a lever that isn't loaded here ({index}): {id}");
                }
                if (lever == null || lever.snapPoints == null || index >= 0 && index < lever.snapPoints.Length)
                {
                    WaitSnap(id, index, until);
                }
                return;
            }
            CL_HoldLever.SnapPoint snap = lever.snapPoints[index];
            if (snap.isActive)
            {
                return; // already there
            }
            if (heldLevers.Contains(lever) || InHand(lever))
            {
                // This player has it in hand: their own pull decides, as with streamed angles. Try again after.
                WaitSnap(id, index, until);
                return;
            }
            if (lever.locked)
            {
                Plugin.Log.LogInfo($"Teammate pulled a lever that's jammed here ({index}): {id}");
                return;
            }
            ApplyingSnap = true;
            ButtonSync.Applying = true;
            try
            {
                foreach (CL_HoldLever.SnapPoint other in lever.snapPoints)
                {
                    if (other != null && other != snap && other.isActive)
                    {
                        other.isActive = false;
                        if (other.inactiveMaterial != null) other.SetMaterial(other.inactiveMaterial);
                        // Leaving that position runs its exit event here too, as it did for the puller.
                        AudioManager.PlaySound(other.exitSound, lever.transform.position);
                        CL_HoldLever.SnapPoint left = other;
                        ButtonSync.RunShared(() => left.onExited?.Invoke(), left.onExited);
                    }
                }
                snap.isActive = true;
                lever.ForceAngle(snap.angle);
                AudioManager.PlaySound(snap.enterSound, lever.transform.position);
                if (snap.activeMaterial != null) snap.SetMaterial(snap.activeMaterial);
                ButtonSync.RunShared(() => snap.onEntered?.Invoke(), snap.onEntered);
                if (snap.lockOnEnter)
                {
                    lever.SetLocked(true);
                }
                Plugin.Log.LogInfo($"Teammate pulled a lever ({index}): {id}");
            }
            catch (System.Exception e)
            {
                // Not left marked as there, or every later pull of it would be skipped as "already there".
                snap.isActive = false;
                Plugin.Log.LogWarning($"Teammate's lever pull failed here ({id}, {index}): {e.Message}");
            }
            finally
            {
                ApplyingSnap = false;
                ButtonSync.Applying = false;
            }
        }

        private void SendLever(CL_HoldLever lever)
        {
            if (lever == null)
            {
                return;
            }
            float angle = LeverAngle(lever);
            lastSentAngle[lever] = angle;
            string id = ButtonSync.ObjectId(lever);
            NetSession.Instance.Send(PacketType.LeverAngle, w =>
            {
                w.Write(id);
                w.Write(angle);
            });
        }

        private void Update()
        {
            RetrySnaps();
            if (heldLevers.Count == 0 || Time.unscaledTime < nextLeverSend)
            {
                return;
            }
            nextLeverSend = Time.unscaledTime + LeverSendInterval;
            if (!Live)
            {
                heldLevers.Clear();
                return;
            }
            heldLevers.RemoveWhere(l => l == null);
            foreach (CL_HoldLever lever in heldLevers)
            {
                float angle = LeverAngle(lever);
                if (!lastSentAngle.TryGetValue(lever, out float last) || Mathf.Abs(last - angle) > 0.5f)
                {
                    SendLever(lever);
                }
            }
        }

        // ---------------------------------------------------------------- Receiving

        private T Find<T>(string id) where T : Component
        {
            if (lookup.TryGetValue(id, out Component c) && c is T cached && cached != null)
            {
                return cached;
            }
            foreach (T candidate in FindObjectsByType<T>(FindObjectsSortMode.None))
            {
                if (candidate != null && ButtonSync.ObjectId(candidate) == id)
                {
                    lookup[id] = candidate;
                    return candidate;
                }
            }
            return null;
        }

        private void ApplyHold(string id, HoldKind kind)
        {
            CL_HoldButton b = Find<CL_HoldButton>(id);
            if (b == null)
            {
                Plugin.Log.LogInfo($"Teammate used a hold control that isn't loaded here ({kind}): {id}");
                return;
            }
            DoorSync.NoteControl(b);
            ButtonSync.Applying = true;
            try
            {
                var t = Traverse.Create(b);
                switch (kind)
                {
                    case HoldKind.Start:
                        t.Field("presses").SetValue(t.Field("presses").GetValue<int>() + 1);
                        b.hasBeenPressed = true;
                        AudioManager.PlaySound(b.pressSound, b.transform.position, b.pressVolume);
                        ButtonSync.RunShared(() => b.activeEvent?.Invoke(), b.activeEvent);
                        break;
                    case HoldKind.Stop:
                        AudioManager.PlaySound(b.letgoSound, b.transform.position, b.pressVolume);
                        ButtonSync.RunShared(() => b.stopEvent?.Invoke(), b.stopEvent);
                        break;
                    case HoldKind.Fail:
                        ButtonSync.RunShared(() => b.failEvent?.Invoke(), b.failEvent);
                        if (b.resetOnStop) b.curValue = 0f;
                        break;
                    case HoldKind.Finish:
                        if (b.hasFinished) break;
                        b.hasFinished = true;
                        if (b.disableOnFinish) b.canUse = false;
                        b.curValue = b.maxValue;
                        b.progressEvent?.Invoke(b.curValue);
                        ButtonSync.RunShared(() => b.finishEvent?.Invoke(), b.finishEvent);
                        break;
                }
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning($"Teammate's hold control failed here ({id}, {kind}): {e.Message}");
            }
            finally
            {
                ButtonSync.Applying = false;
            }
        }

        private void ApplyLever(string id, float angle)
        {
            CL_HoldLever lever = Find<CL_HoldLever>(id);
            if (lever == null || lever.locked || heldLevers.Contains(lever))
            {
                return;
            }
            lever.SetTargetAngle(angle);
        }

        private void ApplyHandTouch(string id)
        {
            UT_HandTrigger trigger = Find<UT_HandTrigger>(id);
            if (trigger == null)
            {
                Plugin.Log.LogInfo("Teammate touched a hand trigger that isn't loaded here: " + id);
                return;
            }
            if (HandHasRun(trigger))
            {
                return;
            }
            ButtonSync.Applying = true;
            try
            {
                HandHasRun(trigger) = true;
                ButtonSync.RunShared(() => trigger.onEnter?.Invoke(trigger.transform), trigger.onEnter);
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning($"Teammate's hand trigger failed here ({id}): {e.Message}");
            }
            finally
            {
                ButtonSync.Applying = false;
            }
        }
    }

    [HarmonyPatch]
    internal static class InteractionSyncPatches
    {
        // Start of a hold: Interact() bumps presses when it actually starts.
        [HarmonyPatch(typeof(CL_HoldButton), nameof(CL_HoldButton.Interact), new System.Type[0])]
        [HarmonyPrefix]
        private static void HoldStartPrefix(CL_HoldButton __instance, out int __state)
        {
            __state = Traverse.Create(__instance).Field("presses").GetValue<int>();
        }

        [HarmonyPatch(typeof(CL_HoldButton), nameof(CL_HoldButton.Interact), new System.Type[0])]
        [HarmonyPostfix]
        private static void HoldStartPostfix(CL_HoldButton __instance, int __state)
        {
            if (InteractionSync.Live && Traverse.Create(__instance).Field("presses").GetValue<int>() > __state)
            {
                InteractionSync.Instance.SendHold(__instance, InteractionSync.HoldKind.Start);
            }
        }

        // Letting go (or finishing, which also stops).
        [HarmonyPatch(typeof(CL_HoldButton), "Stop")]
        [HarmonyPrefix]
        private static void StopPrefix(CL_HoldButton __instance, out bool __state)
        {
            __state = Traverse.Create(__instance).Field("holding").GetValue<bool>();
        }

        [HarmonyPatch(typeof(CL_HoldButton), "Stop")]
        [HarmonyPostfix]
        private static void StopPostfix(CL_HoldButton __instance, bool __state)
        {
            if (__state && InteractionSync.Live)
            {
                InteractionSync.Instance.SendHold(__instance, InteractionSync.HoldKind.Stop);
            }
        }

        // Releasing before the end fires failEvent.
        [HarmonyPatch(typeof(CL_HoldButton), nameof(CL_HoldButton.StopInteract))]
        [HarmonyPrefix]
        private static void StopInteractPrefix(CL_HoldButton __instance, out bool __state)
        {
            __state = __instance.curValue <= __instance.maxValue && !__instance.hasFinished;
        }

        [HarmonyPatch(typeof(CL_HoldButton), nameof(CL_HoldButton.StopInteract))]
        [HarmonyPostfix]
        private static void StopInteractPostfix(CL_HoldButton __instance, bool __state)
        {
            if (__state && __instance.holdUntil && InteractionSync.Live)
            {
                InteractionSync.Instance.SendHold(__instance, InteractionSync.HoldKind.Fail);
            }
        }

        // Finishing a hold happens in Update.
        [HarmonyPatch(typeof(CL_HoldButton), nameof(CL_HoldButton.Update))]
        [HarmonyPrefix]
        private static void UpdatePrefix(CL_HoldButton __instance, out bool __state)
        {
            __state = __instance.hasFinished;
        }

        [HarmonyPatch(typeof(CL_HoldButton), nameof(CL_HoldButton.Update))]
        [HarmonyPostfix]
        private static void UpdatePostfix(CL_HoldButton __instance, bool __state)
        {
            if (!__state && __instance.hasFinished && InteractionSync.Live)
            {
                InteractionSync.Instance.SendHold(__instance, InteractionSync.HoldKind.Finish);
            }
        }

        // A lever reaching a snap point while the local player holds it.
        [HarmonyPatch(typeof(CL_HoldLever.SnapPoint), nameof(CL_HoldLever.SnapPoint.OnEnterState))]
        [HarmonyPrefix]
        private static void SnapPrefix(CL_HoldLever.SnapPoint __instance, CL_HoldLever lever)
        {
            if (!InteractionSync.Live || InteractionSync.ApplyingSnap || lever == null || lever.snapPoints == null)
            {
                return;
            }
            if (Traverse.Create(lever).Field("hands").GetValue<System.Collections.IList>()?.Count > 0
                && InteractionSync.LeverRanThisFrame(lever))
            {
                int index = System.Array.IndexOf(lever.snapPoints, __instance);
                if (index >= 0)
                {
                    InteractionSync.Instance.SendLeverSnap(lever, index);
                }
            }
        }

        // One-shot hand triggers.
        [HarmonyPatch(typeof(UT_HandTrigger), "OnTriggerEnter")]
        [HarmonyPrefix]
        private static void HandPrefix(UT_HandTrigger __instance, out bool __state)
        {
            __state = __instance.runOnce && !InteractionSync.HandHasRun(__instance);
        }

        [HarmonyPatch(typeof(UT_HandTrigger), "OnTriggerEnter")]
        [HarmonyPostfix]
        private static void HandPostfix(UT_HandTrigger __instance, bool __state)
        {
            if (__state && InteractionSync.HandHasRun(__instance) && InteractionSync.Live)
            {
                InteractionSync.Instance.SendHandTouch(__instance);
            }
        }
    }
}
