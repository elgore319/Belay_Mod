using System.Text;
using Belay.Net;
using Belay.Players;
using HarmonyLib;
using UnityEngine;

namespace Belay.World
{
    /// <summary>
    /// Level buttons are shared: a press happens on every PC. In interludes it needs the whole team inside (see
    /// InterludeGate). Buttons that buy things or act on the presser are left alone, since currency is never
    /// shared.
    /// </summary>
    public class ButtonSync : MonoBehaviour
    {
        public static ButtonSync Instance { get; private set; }

        /// <summary>Set while replaying someone else's press, so it isn't sent back or gated.</summary>
        internal static bool Applying;

        private void Awake()
        {
            Instance = this;
        }

        private void Start()
        {
            NetSession.Instance.On(PacketType.ButtonPress, (origin, r) => ApplyPress(r.ReadString()));
        }

        internal static bool Shareable(CL_Button button)
        {
            return button != null && button.activeEvent != null && Shareable(button, button.activeEvent);
        }

        /// <summary>
        /// True when this level object's events are safe to run on every PC: inside a level, and nothing buys or
        /// acts on the local player.
        /// </summary>
        internal static bool Shareable(Component owner, params UnityEngine.Events.UnityEventBase[] events)
        {
            M_Level level = DiverLink.LevelOf(owner); // a Hadal diver's controls count as its level's
            if (level == null || owner.GetComponentInParent<VoteTerminalMarker>() != null)
            {
                return false; // Belay's vote terminals are each player's own
            }
            if (owner.GetComponentInParent<DEN_HadalDiver>(true) != null)
            {
                // On the diver itself: each player rides their own copy, so its controls (like its zones) stay
                // local. Pressing one here must not run it on a teammate's diver mid-ride (its exit destroys it).
                return false;
            }
            // Personal machines (upgrade consoles, shops, vending) are recognised by their objects' names too.
            for (Transform t = owner.transform; t != null && t != level.transform; t = t.parent)
            {
                if (IsPersonal(t.name))
                {
                    return false;
                }
            }
            foreach (var ev in events)
            {
                if (ev == null) continue;
                for (int i = 0; i < ev.GetPersistentEventCount(); i++)
                {
                    Object target = ev.GetPersistentTarget(i);
                    string method = ev.GetPersistentMethodName(i) ?? "";
                    string type = target != null ? target.GetType().Name : "";
                    if (IsPersonal(type) || IsPersonal(method))
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        /// <summary>
        /// Listeners that act on the presser (terminal sit-down, camera takeovers, teleports, cursor, UI). Skipped
        /// on other PCs.
        /// </summary>
        internal static bool IsPresserOnly(string name)
        {
            string n = name.ToLowerInvariant();
            return n.StartsWith("os_") || n.StartsWith("app_") || n.Contains("computer") || n.Contains("terminal")
                || n.Contains("camera") || n.Contains("takeover") || n.Contains("teleport") || n.Contains("cursor")
                || n.Contains("player") || n.StartsWith("ui_") || n.Contains("uimanager") || n.Contains("dropHang".ToLowerInvariant());
        }

        /// <summary>Run a teammate's press with the presser-only listeners switched off for the moment.</summary>
        internal static void RunShared(System.Action press, params UnityEngine.Events.UnityEventBase[] events)
        {
            var muted = new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<UnityEngine.Events.UnityEventBase, int>>();
            var states = new System.Collections.Generic.List<UnityEngine.Events.UnityEventCallState>();
            foreach (var ev in events)
            {
                if (ev == null) continue;
                for (int i = 0; i < ev.GetPersistentEventCount(); i++)
                {
                    Object target = ev.GetPersistentTarget(i);
                    string type = target != null ? target.GetType().Name : "";
                    string method = ev.GetPersistentMethodName(i) ?? "";
                    if (IsPresserOnly(type) || IsPresserOnly(method))
                    {
                        muted.Add(new System.Collections.Generic.KeyValuePair<UnityEngine.Events.UnityEventBase, int>(ev, i));
                        states.Add(ev.GetPersistentListenerState(i));
                        ev.SetPersistentListenerState(i, UnityEngine.Events.UnityEventCallState.Off);
                    }
                }
            }
            try
            {
                press();
            }
            finally
            {
                for (int k = 0; k < muted.Count; k++)
                {
                    muted[k].Key.SetPersistentListenerState(muted[k].Value, states[k]);
                }
            }
        }

        private static bool IsPersonal(string name)
        {
            string n = name.ToLowerInvariant();
            return n.Contains("roach") || n.Contains("trader") || n.Contains("shop") || n.Contains("vend")
                || n.Contains("buy") || n.Contains("purchase") || n.Contains("currency") || n.Contains("inventory")
                || n.Contains("perk") || n.Contains("cosmetic") || n.Contains("upgrade")
                || n.Contains("_atm") || n.Contains("barter") || n.Contains("locker");
        }

        internal void Broadcast(CL_Button button)
        {
            string id = ObjectId(button);
            Plugin.Log.LogInfo("Button pressed: " + id);
            NetSession.Instance.Send(PacketType.ButtonPress, w => w.Write(id));
        }

        /// <summary>
        /// Presses on levels not loaded here yet are replayed when that level loads, so the room matches when you
        /// arrive.
        /// </summary>
        private static readonly System.Collections.Generic.Dictionary<string, float> missed = new System.Collections.Generic.Dictionary<string, float>();
        private float nextRetry;
        private int retryStamp;
        private float lastFullRetry;
        private const float MissedKeepSeconds = 900f;

        private void Update()
        {
            if (missed.Count == 0 || Time.unscaledTime < nextRetry)
            {
                return;
            }
            nextRetry = Time.unscaledTime + 1f;
            if (LoadGuard.Busy)
            {
                return; // keep what was missed until the map is built
            }
            if (NetSession.Instance == null || !NetSession.Instance.InLobby || !CL_GameManager.IsInGame())
            {
                missed.Clear();
                return;
            }
            if (!WorldSpace.Ready)
            {
                return;
            }
            // A missed press can only land once its level loads: skip the full button scan until one does
            // (with a slower pass anyway, for buttons that switch on later).
            if (!LevelStamp.Due(ref retryStamp, ref lastFullRetry, 5f))
            {
                return;
            }
            System.Collections.Generic.Dictionary<string, CL_Button> buttons = IdLookup.All<CL_Button>();
            foreach (var pair in new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, float>>(missed))
            {
                if (Time.unscaledTime - pair.Value > MissedKeepSeconds)
                {
                    missed.Remove(pair.Key);
                }
                else if (ApplyPress(pair.Key, catchingUp: true, buttons))
                {
                    missed.Remove(pair.Key);
                    Plugin.Log.LogInfo("Caught up on a teammate's earlier press: " + pair.Key);
                }
            }
        }

        private static bool ApplyPress(string id, bool catchingUp = false, System.Collections.Generic.Dictionary<string, CL_Button> buttons = null)
        {
            if (LoadGuard.Busy)
            {
                // Still building the map here: a press that starts a sequence now can hang the load.
                if (!missed.ContainsKey(id))
                {
                    Plugin.Log.LogInfo("Teammate pressed a button while the map is still loading here; pressing it after: " + id);
                    missed[id] = Time.unscaledTime;
                }
                return false;
            }
            CL_Button button = null;
            if (buttons != null)
            {
                buttons.TryGetValue(id, out button);
            }
            else
            {
                button = IdLookup.Find<CL_Button>(id);
            }
            if (button != null)
            {
                Applying = true;
                try
                {
                    var presses = Traverse.Create(button).Field("presses");
                    int before = presses.GetValue<int>();
                    RunShared(() => button.Interact(), button.activeEvent, (button as CL_ToggleButton)?.onEvent, (button as CL_ToggleButton)?.offEvent);
                    if (presses.GetValue<int>() == before)
                    {
                        // Our copy wasn't ready (still inactive, cooling down, or switched on by
                        // something only the presser did). The press happened, so run it anyway.
                        Plugin.Log.LogInfo("Forcing teammate's press on a button that wasn't ready here: " + id);
                        presses.SetValue(before + 1);
                        button.hasBeenPressed = true;
                        RunShared(() => button.activeEvent?.Invoke(), button.activeEvent);
                        AudioManager.PlaySound(button.pressSound, button.transform.position);
                    }
                }
                catch (System.Exception e)
                {
                    Plugin.Log.LogWarning($"Teammate's button press failed here ({id}): {e.Message}");
                }
                finally
                {
                    Applying = false;
                }
                return true;
            }
            if (!catchingUp)
            {
                Plugin.Log.LogInfo("Teammate pressed a button that isn't loaded here (will replay when it loads): " + id);
                missed[id] = Time.unscaledTime;
            }
            return false;
        }

        /// <summary>Same scheme as doors: level name, the level's shared height, then the sibling path inside it.</summary>
        internal static string ObjectId(Component c)
        {
            Transform t = c.transform;
            M_Level level = t.GetComponentInParent<M_Level>();
            if (level == null && DiverLink.StableId(c, out string diverId))
            {
                return diverId; // on a Hadal diver that left its level: same id as before it left
            }
            Transform root = level != null ? level.transform : null;
            // Built root first in one buffer (called for every object in a scan, so no per-step strings).
            chain.Clear();
            for (Transform cursor = t; cursor != null && cursor != root; cursor = cursor.parent)
            {
                chain.Add(cursor);
            }
            StringBuilder path = idBuilder;
            path.Clear();
            if (root == null)
            {
                path.Append(c.gameObject.scene.name);
            }
            else
            {
                path.Append(root.name).Append('@').Append(Mathf.RoundToInt(WorldSpace.ToShared(root.position).y));
            }
            for (int i = chain.Count - 1; i >= 0; i--)
            {
                Transform cursor = chain[i];
                path.Append('/');
                // A scene-root object's place among the roots differs per PC (things unparent themselves
                // at different times, like the Hadal diver), so roots go by name only.
                bool sceneRoot = root == null && cursor.parent == null;
                if (!sceneRoot)
                {
                    path.Append(cursor.GetSiblingIndex());
                }
                path.Append(cursor.name);
            }
            chain.Clear();
            return path.ToString();
        }

        private static readonly System.Collections.Generic.List<Transform> chain = new System.Collections.Generic.List<Transform>(32);
        private static readonly StringBuilder idBuilder = new StringBuilder(256);
    }

    [HarmonyPatch(typeof(CL_Button), nameof(CL_Button.Interact), new System.Type[0])]
    internal static class ButtonPressPatch
    {
        [HarmonyPrefix]
        private static void Prefix(CL_Button __instance, out int __state)
        {
            __state = Traverse.Create(__instance).Field("presses").GetValue<int>();
        }

        [HarmonyPostfix]
        private static void Postfix(CL_Button __instance, int __state)
        {
            if (ButtonSync.Applying || ButtonSync.Instance == null || NetSession.Instance == null || !NetSession.Instance.InLobby || !WorldSpace.Ready)
            {
                return;
            }
            int now = Traverse.Create(__instance).Field("presses").GetValue<int>();
            if (now <= __state)
            {
                return;
            }
            if (ButtonSync.Shareable(__instance))
            {
                ButtonSync.Instance.Broadcast(__instance);
            }
            else
            {
                Plugin.Log.LogInfo("Button kept local (personal or outside a level): " + ButtonSync.ObjectId(__instance));
            }
        }
    }
}
