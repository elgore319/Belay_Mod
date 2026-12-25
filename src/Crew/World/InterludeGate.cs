using System.Collections.Generic;
using System.Linq;
using Crew.Net;
using Crew.Players;
using HarmonyLib;
using UnityEngine;

namespace Crew.World
{
    internal static class InterludeGate
    {
        private const float BoundsSlack = 2f;

        public static int MissingInCurrentRoom
        {
            get
            {
                if (!InLobbyRun || WorldLoader.instance == null || WorldLoader.instance.GetCurrentLevel() == null)
                {
                    return 0;
                }
                M_Level level = WorldLoader.instance.GetCurrentLevel().GetLevel();
                return IsGatedRoom(level) ? Missing(level).Count : 0;
            }
        }

        private static bool InLobbyRun => NetSession.InLobbyRun;

        public static bool IsGatedRoom(M_Level level)
        {
            return level != null && (level.safeArea || level.name.ToLowerInvariant().Contains("interlude"));
        }

        internal static bool InGatedRoom(Vector3 worldPos)
        {
            M_Level level = WorldCatchUp.LevelAt(worldPos);
            return IsGatedRoom(level) && Inside(level, worldPos);
        }

        internal static bool InRoom(M_Level level, Vector3 worldPos)
        {
            return level != null && WorldCatchUp.LevelAt(worldPos) == level && Inside(level, worldPos);
        }

        private static bool Inside(M_Level level, Vector3 worldPos)
        {
            Vector3 local = level.transform.worldToLocalMatrix.MultiplyPoint(worldPos);
            Bounds b = level.GetLocalBounds();
            b.Expand(BoundsSlack * 2f);
            return b.Contains(local);
        }

        internal static List<string> Missing(M_Level level)
        {
            return Missing(p => Inside(level, p), level);
        }

        internal static List<string> Missing(System.Func<Vector3, bool> there, M_Level gate = null)
        {
            List<string> missing = new List<string>();
            foreach (RemotePlayer remote in PlayerSync.Instance.Remotes.Values)
            {
                if (remote == null || remote.Latest.Dead || !remote.Present)
                {
                    continue;
                }
                if (NetSession.Instance.IsLocalBot(remote.SteamId))
                {
                    if (ENT_Player.playerObject != null && there(ENT_Player.playerObject.transform.position))
                    {
                        DevHooks.BringBotAlong?.Invoke(remote.SteamId, there);
                    }
                    continue;
                }
                if (!there(remote.LocalPosition) && !LevelKeep.GoneOn(gate, remote, p => Inside(gate, p)))
                {
                    missing.Add(remote.DisplayName);
                }
            }
            return missing;
        }

        internal enum GateKind { Free, Room, Elevator, Gathered }

        private static readonly Dictionary<int, GateKind> kinds = new Dictionary<int, GateKind>();
        private static readonly HashSet<int> wayOn = new HashSet<int>();
        private static readonly HashSet<int> tramWay = new HashSet<int>();

        private const float ElevatorReach = 8f;

        private const float GatherReach = 15f;

        // Doors and hatches never wait
        internal static GateKind Classify(Component control, M_Level level, params UnityEngine.Events.UnityEventBase[] events)
        {
            int key = control.GetInstanceID();
            if (kinds.TryGetValue(key, out GateKind kind))
            {
                return kind;
            }
            List<string> words = new List<string>();
            AddPath(words, control.transform, level, 4);
            foreach (UnityEngine.Events.UnityEventBase ev in events)
            {
                if (ev == null) continue;
                for (int i = 0; i < ev.GetPersistentEventCount(); i++)
                {
                    Object target = ev.GetPersistentTarget(i);
                    words.Add(ev.GetPersistentMethodName(i) ?? "");
                    if (target == null) continue;
                    words.Add(target.GetType().Name);
                    if (target is Component c) AddPath(words, c.transform, level, 3);
                    else if (target is GameObject g) AddPath(words, g.transform, level, 3);
                }
            }
            string all = string.Join(" ", words).ToLowerInvariant();
            if (GathersTeam(all, level))
            {
                kind = GateKind.Gathered;
            }
            else if (all.Contains("elevator") || all.Contains("lift"))
            {
                kind = GateKind.Elevator;
            }
            else if (SealsOrMovesMass(all))
            {
                kind = GateKind.Room;
            }
            else if (all.Contains("door") || all.Contains("hatch") || all.Contains("shutter") || all.Contains("airlock"))
            {
                kind = GateKind.Free;
            }
            else if (IsPersonalOrTerminal(control, all, events))
            {
                // Terminals, vendors, upgrade consoles: each player's own
                kind = GateKind.Free;
            }
            else
            {
                kind = GateKind.Room;
            }
            kinds[key] = kind;
            bool inArea = all.Contains("tram") || all.Contains("hadal");
            // A tram out of an interlude room is that room's way on
            bool tramOut = all.Contains("tram") && !all.Contains("hadal") && IsGatedRoom(level) && kind != GateKind.Free;
            if (((kind == GateKind.Elevator || kind == GateKind.Gathered) && !inArea) || tramOut)
            {
                wayOn.Add(key);
            }
            if (tramOut)
            {
                tramWay.Add(key);
            }
            Plugin.Log.LogInfo($"Interlude control {ButtonSync.ObjectId(control)}: {kind} ({all})");
            return kind;
        }

        private static bool GathersTeam(string all, M_Level level)
        {
            string levelName = level != null ? level.name.ToLowerInvariant() : "";
            return levelName.Contains("pier_entrance") || all.Contains("hadal") || all.Contains("diver") || all.Contains("tram_interfacility");
        }

        private static bool IsGatheringControl(Component control, M_Level level)
        {
            return Classify(control, level, EventsOf(control)) == GateKind.Gathered;
        }

        private static bool IsPersonalOrTerminal(Component control, string all, UnityEngine.Events.UnityEventBase[] events)
        {
            return !ButtonSync.Shareable(control, events)
                || all.Contains("os_computer") || all.Contains("activatecomputer") || all.Contains("keyboard")
                || all.Contains("terminal");
        }

        private static bool Above(M_Level level, Vector3 worldPos)
        {
            Vector3 local = level.transform.worldToLocalMatrix.MultiplyPoint(worldPos);
            Bounds b = level.GetLocalBounds();
            return local.y > b.max.y + BoundsSlack;
        }

        private static bool SealsOrMovesMass(string all)
        {
            return all.Contains("close") || all.Contains("shut") || all.Contains("seal") || all.Contains("lockdown")
                || all.Contains("goo") || all.Contains("deathfloor") || all.Contains("death floor");
        }

        private static void AddPath(List<string> words, Transform t, M_Level level, int depth)
        {
            for (int i = 0; t != null && i < depth && (level == null || t != level.transform); i++, t = t.parent)
            {
                words.Add(t.name);
            }
        }

        private static UnityEngine.Events.UnityEventBase[] EventsOf(Component control)
        {
            if (control is CL_Button b) return new UnityEngine.Events.UnityEventBase[] { b.activeEvent };
            if (control is CL_HoldLever lever && lever.snapPoints != null)
            {
                List<UnityEngine.Events.UnityEventBase> list = new List<UnityEngine.Events.UnityEventBase> { lever.activeEvent, lever.stopEvent, lever.finishEvent, lever.failEvent };
                foreach (CL_HoldLever.SnapPoint sp in lever.snapPoints)
                {
                    if (sp != null) { list.Add(sp.onEntered); list.Add(sp.onExited); }
                }
                return list.ToArray();
            }
            if (control is CL_HoldButton h) return new UnityEngine.Events.UnityEventBase[] { h.activeEvent, h.stopEvent, h.finishEvent, h.failEvent };
            return new UnityEngine.Events.UnityEventBase[0];
        }

        internal static bool HasWayOn(M_Level level)
        {
            if (level == null)
            {
                return false;
            }
            foreach (Component c in level.GetComponentsInChildren<CL_Button>(true).Cast<Component>().Concat(level.GetComponentsInChildren<CL_HoldButton>(true)))
            {
                if (c == null || c.GetComponentInParent<VoteTerminalMarker>() != null)
                {
                    continue;
                }
                Classify(c, level, EventsOf(c));
                if (wayOn.Contains(c.GetInstanceID()))
                {
                    return true;
                }
            }
            return false;
        }

        public static bool Blocked(Component control, bool notify)
        {
            if (!InLobbyRun || control == null || ButtonSync.Applying)
            {
                return false;
            }
            M_Level level = DiverLink.LevelOf(control);
            if (!IsGatedRoom(level) && !(control is CL_Button || control is CL_HoldButton ? IsGatheringControl(control, level) : false))
            {
                return false;
            }
            GateKind kind = Classify(control, level, EventsOf(control));
            if (kind == GateKind.Free)
            {
                return false;
            }
            if (wayOn.Contains(control.GetInstanceID()) && AreaVote.Holds(level))
            {
                return true;
            }
            // The team took this room's shortcut, so the tram on is shut
            if (tramWay.Contains(control.GetInstanceID()) && ShortcutSync.ApprovedIn(level))
            {
                return true;
            }
            Vector3 at = control.transform.position;
            float reach = kind == GateKind.Elevator ? ElevatorReach : GatherReach;
            List<string> missing = kind == GateKind.Room
                ? Missing(p => Inside(level, p) || Above(level, p), level)
                : Missing(p => (p - at).sqrMagnitude <= reach * reach, level);
            if (missing.Count == 0)
            {
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch]
    internal static class InterludeGatePatches
    {
        [HarmonyPatch(typeof(CL_Button), nameof(CL_Button.CanInteract), new[] { typeof(Interaction) })]
        [HarmonyPostfix]
        private static void ButtonCanInteract(CL_Button __instance, ref bool __result)
        {
            if (__result && InterludeGate.Blocked(__instance, notify: false)) __result = false;
        }

        [HarmonyPatch(typeof(CL_Button), nameof(CL_Button.CanInteract), new System.Type[0])]
        [HarmonyPostfix]
        private static void ButtonCanInteractNoArgs(CL_Button __instance, ref bool __result)
        {
            if (__result && InterludeGate.Blocked(__instance, notify: false)) __result = false;
        }

        [HarmonyPatch(typeof(CL_HoldButton), nameof(CL_HoldButton.CanInteract), new[] { typeof(Interaction) })]
        [HarmonyPostfix]
        private static void HoldCanInteract(CL_HoldButton __instance, ref bool __result)
        {
            if (__result && InterludeGate.Blocked(__instance, notify: false)) __result = false;
        }

        [HarmonyPatch(typeof(CL_Button), nameof(CL_Button.Interact), new System.Type[0])]
        [HarmonyPrefix]
        private static bool ButtonInteract(CL_Button __instance) => !InterludeGate.Blocked(__instance, notify: true);

        [HarmonyPatch(typeof(CL_Button), nameof(CL_Button.Interact), new[] { typeof(Clickable.InteractionInfo) })]
        [HarmonyPrefix]
        private static bool ButtonInteractInfo(CL_Button __instance) => !InterludeGate.Blocked(__instance, notify: true);

        [HarmonyPatch(typeof(CL_HoldButton), nameof(CL_HoldButton.Interact), new System.Type[0])]
        [HarmonyPrefix]
        private static bool HoldInteract(CL_HoldButton __instance) => !InterludeGate.Blocked(__instance, notify: true);

        [HarmonyPatch(typeof(CL_HoldButton), nameof(CL_HoldButton.Interact), new[] { typeof(Clickable.InteractionInfo) })]
        [HarmonyPrefix]
        private static bool HoldInteractInfo(CL_HoldButton __instance) => !InterludeGate.Blocked(__instance, notify: true);
    }
}
