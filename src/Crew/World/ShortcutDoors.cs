using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using BepInEx;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;

namespace Crew.World
{
    internal static class ShortcutDoors
    {
        private const float ExitRadius = 15f;
        private const float StartRadius = 8f;

        private static readonly HashSet<UT_Door> locked = new HashSet<UT_Door>();
        private static readonly HashSet<Component> lockedMovers = new HashSet<Component>();

        // Several holds can claim one door; the side locks never let go
        private static readonly Dictionary<Object, int> holdCount = new Dictionary<Object, int>();
        private static readonly HashSet<Object> sideLocked = new HashSet<Object>();

        internal static void Clear()
        {
            locked.Clear();
            lockedMovers.Clear();
            holdCount.Clear();
            sideLocked.Clear();
            toShow.Clear();
        }

        internal static bool IsLocked(UT_Door door) => door != null && locked.Contains(door);

        internal static void Hold(IEnumerable<UT_Door> doors, IEnumerable<Component> movers)
        {
            foreach (UT_Door d in doors) if (d != null && Claim(d)) locked.Add(d);
            foreach (Component m in movers) if (m != null && Claim(m)) lockedMovers.Add(m);
        }

        private static bool Claim(Object o)
        {
            holdCount[o] = holdCount.TryGetValue(o, out int n) ? n + 1 : 1;
            return true;
        }

        private static bool LetGo(Object o)
        {
            if (holdCount.TryGetValue(o, out int n) && n > 1)
            {
                holdCount[o] = n - 1;
                return false;
            }
            holdCount.Remove(o);
            return !sideLocked.Contains(o);
        }

        internal static void Unhold(IEnumerable<UT_Door> doors, IEnumerable<Component> movers)
        {
            foreach (UT_Door d in doors) if (d != null && LetGo(d)) locked.Remove(d);
            foreach (Component m in movers) if (m != null && LetGo(m)) lockedMovers.Remove(m);
        }

        internal static bool IsLocked(Component mover) => mover != null && lockedMovers.Contains(mover);

        // Don't swing a door shut on someone standing in it
        private const float ClearOfDoor = 3f;
        private static float nextTick;
        private static readonly AccessTools.FieldRef<UT_Door, bool> DoorIsOpen = AccessTools.FieldRefAccess<UT_Door, bool>("open");
        internal static readonly AccessTools.FieldRef<UT_Door, float> DoorAmount = AccessTools.FieldRefAccess<UT_Door, float>("lerpAmount");

        internal static void Tick()
        {
            if ((locked.Count == 0 && toShow.Count == 0) || Time.unscaledTime < nextTick)
            {
                return;
            }
            nextTick = Time.unscaledTime + 0.25f;
            ShowWhenClear();
            locked.RemoveWhere(d => d == null);
            foreach (UT_Door d in locked)
            {
                bool open;
                try { open = DoorIsOpen(d); } catch { continue; }
                if (!open || !d.isActiveAndEnabled || SomeoneNear(DoorPoint(d.transform)))
                {
                    continue;
                }
                DoorSync.Applying = true;
                try
                {
                    d.Close();
                    Plugin.Log.LogInfo("Shut a locked door that was standing open: " + d.name);
                }
                catch (System.Exception e)
                {
                    Plugin.Log.LogWarning($"Couldn't shut locked door {d.name}: {e.Message}");
                }
                finally
                {
                    DoorSync.Applying = false;
                }
            }
        }

        private static bool SomeoneNear(Vector3 pos)
        {
            float r2 = ClearOfDoor * ClearOfDoor;
            ENT_Player me = ENT_Player.playerObject;
            if (me != null && !me.dead && (me.transform.position - pos).sqrMagnitude < r2)
            {
                return true;
            }
            if (Players.PlayerSync.Instance != null)
            {
                foreach (Players.RemotePlayer remote in Players.PlayerSync.Instance.Remotes.Values)
                {
                    if (remote != null && !remote.Latest.Dead && (remote.LocalPosition - pos).sqrMagnitude < r2)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static bool NameHas(Transform t, Transform stop, params string[] words)
        {
            for (Transform c = t; c != null && c != stop; c = c.parent)
            {
                string n = c.name.ToLowerInvariant();
                foreach (string w in words)
                {
                    if (n.Contains(w)) return true;
                }
            }
            return false;
        }

        internal static Transform ShortcutRoot(UT_BranchGenerator g, Transform levelRoot)
        {
            Transform t = g.transform;
            while (t.parent != null && t.parent != levelRoot)
            {
                // Don't climb into a shared container: everything in the level's scripting would count as the shortcut's
                string up = t.parent.name.ToLowerInvariant();
                if (up.Contains("scripting") || up.Contains("generators"))
                {
                    return t;
                }
                t = t.parent;
            }
            return t.parent == levelRoot ? t : g.transform;
        }

        private static bool IsMover(Component c) => c is UT_PathMover || c is UT_Platform || c is UT_SimpleAnimatorController;

        internal sealed class Sides
        {
            public readonly List<UT_Door> ShortcutDoors = new List<UT_Door>();
            public readonly List<Component> ShortcutMovers = new List<Component>();
            public readonly List<UT_Door> MainDoors = new List<UT_Door>();
            public readonly List<Component> MainMovers = new List<Component>();
            public bool HasShortcutSide => ShortcutDoors.Count > 0 || ShortcutMovers.Count > 0;
            public bool HasMainSide => MainDoors.Count > 0 || MainMovers.Count > 0;
        }

        internal static bool AtExit(UT_Door d, M_Level level)
        {
            Transform exit = level != null ? level.GetLevelExit() : null;
            return d != null && exit != null && Vector3.Distance(DoorPoint(d.transform), exit.position) < ExitRadius * 2f;
        }

        internal static Sides Analyze(UT_BranchGenerator g, M_Level level)
        {
            Sides sides = new Sides();
            if (g == null || level == null)
            {
                return sides;
            }
            Transform levelRoot = level.transform;
            Transform root = ShortcutRoot(g, levelRoot);
            Transform start = g.startTransform != null ? g.startTransform : g.transform;
            Transform exit = level.GetLevelExit();
            HashSet<Component> chain = Wiring.ShortcutChain(g, level);

            UT_Door[] all = level.GetComponentsInChildren<UT_Door>(true);
            foreach (UT_Door d in all)
            {
                Transform t = d.transform;
                if (chain.Contains(d) || t.IsChildOf(root) || Vector3.Distance(t.position, start.position) < StartRadius)
                {
                    sides.ShortcutDoors.Add(d);
                }
            }
            sides.ShortcutMovers.AddRange(chain.Where(IsMover));

            HashSet<Component> onShortcut = new HashSet<Component>(sides.ShortcutDoors);
            onShortcut.UnionWith(sides.ShortcutMovers);
            List<UT_Door> rest = all.Where(d => !onShortcut.Contains(d)).ToList();
            sides.MainDoors.AddRange(rest.Where(d => NameHas(d.transform, levelRoot, "elevator", "lift")
                && (exit == null || Vector3.Distance(DoorPoint(d.transform), exit.position) < ExitRadius * 2f)));
            if (sides.MainDoors.Count == 0 && exit != null)
            {
                sides.MainDoors.AddRange(rest.Where(d => Vector3.Distance(d.transform.position, exit.position) < ExitRadius));
            }
            // And the lifts at the exit don't go
            if (exit != null)
            {
                foreach (Component m in level.GetComponentsInChildren<UT_PathMover>(true).Cast<Component>()
                    .Concat(level.GetComponentsInChildren<UT_Platform>(true)))
                {
                    if (onShortcut.Contains(m) || ((m as UT_PathMover)?.loop ?? false))
                    {
                        continue;
                    }
                    Transform car = m is UT_PathMover pm && pm.moveObject != null ? pm.moveObject : m.transform;
                    if (Vector3.Distance(car.position, exit.position) < ExitRadius)
                    {
                        sides.MainMovers.Add(m);
                    }
                }
            }
            return sides;
        }

        internal static Vector3 DoorPoint(Transform t)
        {
            bool any = false;
            Bounds b = new Bounds(t.position, Vector3.zero);
            foreach (Renderer r in t.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null || r.bounds.size.sqrMagnitude < 0.0001f) continue;
                if (!any) { b = r.bounds; any = true; }
                else b.Encapsulate(r.bounds);
            }
            return any ? b.center : t.position;
        }

        private static readonly Dictionary<string, string[]> HeldShut = new Dictionary<string, string[]>
        {
            ["Campaign_Interlude_Silo_To_Pipeworks_01"] = new[]
            {
                "Scripting/Elevator/Elevator_Fakeout/Door_Elevator_01.01",
                "Scripting/Elevator/Elevator_Fakeout/Door_Grate_01",
            },
            ["M3_Habitation_Shaft_Intro"] = new[]
            {
                "M3_Shaft_Intro/Level_Hull/Rollup_Door_Big",
            },
        };

        private static bool HoldShutByName(M_Level level)
        {
            string name = level.name.Replace("(Clone)", "").Trim();
            if (!HeldShut.TryGetValue(name, out string[] paths))
            {
                return false;
            }
            bool any = false;
            foreach (string path in paths)
            {
                Transform t = level.transform.Find(path);
                if (t == null)
                {
                    Plugin.Log.LogWarning($"Main path door not found in {level.name}: {path}");
                    continue;
                }
                UT_Door door = t.GetComponent<UT_Door>();
                if (door != null)
                {
                    locked.Add(door);
                    sideLocked.Add(door);
                }
                else if (t.GetComponent<HoldShut>() == null)
                {
                    t.gameObject.AddComponent<HoldShut>();
                }
                any = true;
                Plugin.Log.LogInfo($"Holding the main path door shut in {level.name}: {path}");
            }
            return any;
        }

        private static readonly HashSet<GameObject> toShow = new HashSet<GameObject>();

        private static bool ShowGameBlockers(UT_BranchGenerator g, M_Level level)
        {
            List<UT_Door> closes = new List<UT_Door>();
            List<GameObject> blockers = new List<GameObject>();
            Wiring.SideEffects(g, level, closes, blockers);
            foreach (GameObject b in blockers)
            {
                ShortcutGate.LetShow(b);
                toShow.Add(b);
                Plugin.Log.LogInfo($"Closing the main way with the level's own blocker in {level.name}: {b.name}");
            }
            return blockers.Count > 0;
        }

        private static void ShowWhenClear()
        {
            if (toShow.Count == 0)
            {
                return;
            }
            toShow.RemoveWhere(b => b == null || b.activeSelf);
            foreach (GameObject b in toShow.ToList())
            {
                Bounds area = new Bounds(b.transform.position, Vector3.zero);
                foreach (Renderer r in b.GetComponentsInChildren<Renderer>(true)) area.Encapsulate(r.bounds);
                area.Expand(1.5f);
                if (SomeoneIn(area))
                {
                    continue;
                }
                b.SetActive(true);
                toShow.Remove(b);
            }
        }

        private static bool SomeoneIn(Bounds area)
        {
            ENT_Player me = ENT_Player.playerObject;
            if (me != null && !me.dead && area.Contains(me.transform.position))
            {
                return true;
            }
            if (Players.PlayerSync.Instance != null)
            {
                foreach (Players.RemotePlayer remote in Players.PlayerSync.Instance.Remotes.Values)
                {
                    if (remote != null && !remote.Latest.Dead && area.Contains(remote.LocalPosition))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        internal static bool LockSide(UT_BranchGenerator g, bool shortcutSide)
        {
            M_Level level = g != null ? (g.currentLevel ?? g.GetComponentInParent<M_Level>()) : null;
            if (!shortcutSide && level != null)
            {
                bool byName = HoldShutByName(level);
                bool byGame = ShowGameBlockers(g, level);
                if (byName || byGame)
                {
                    return true;
                }
            }
            Sides sides = Analyze(g, level);
            List<UT_Door> doors = shortcutSide ? sides.ShortcutDoors : sides.MainDoors;
            List<Component> movers = shortcutSide ? sides.ShortcutMovers : sides.MainMovers;
            if (doors.Count == 0 && movers.Count == 0)
            {
                return false;
            }
            foreach (UT_Door d in doors)
            {
                locked.Add(d);
                sideLocked.Add(d);
            }
            foreach (Component m in movers)
            {
                lockedMovers.Add(m);
                sideLocked.Add(m);
            }
            Plugin.Log.LogInfo($"Locked the {(shortcutSide ? "shortcut" : "main path")} in {level.name}: doors [{string.Join(", ", doors.Select(d => d.name))}], movers [{string.Join(", ", movers.Select(m => m.GetType().Name + ":" + m.name))}]");
            return true;
        }

        private static bool reportWritten;

        internal static void WriteReportOnce()
        {
            if (reportWritten)
            {
                return;
            }
            List<M_Level> levels = new List<M_Level>();
            try
            {
                System.Collections.IList holders = Traverse.Create(typeof(CL_AssetManager)).Field("databases").GetValue<System.Collections.IList>();
                if (holders == null)
                {
                    return; // the game hasn't loaded its asset lists yet
                }
                foreach (object h in holders)
                {
                    WKAssetDatabase db = Traverse.Create(h).Field("database").GetValue<WKAssetDatabase>();
                    if (db?.levelAssets == null) continue;
                    foreach (M_Level.LevelAssetHolder la in db.levelAssets)
                    {
                        if (la?.level != null && !levels.Contains(la.level)) levels.Add(la.level);
                    }
                }
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("Shortcut report: couldn't read the level list: " + e.Message);
                reportWritten = true;
                return;
            }
            if (levels.Count == 0)
            {
                return;
            }
            reportWritten = true;
            StringBuilder sb = new StringBuilder();
            StringBuilder noDoor = new StringBuilder();
            int count = 0;
            foreach (M_Level level in levels.OrderBy(l => l.name))
            {
                UT_BranchGenerator[] gens;
                try { gens = level.GetComponentsInChildren<UT_BranchGenerator>(true); }
                catch { continue; }
                foreach (UT_BranchGenerator g in gens)
                {
                    count++;
                    Sides sides = Analyze(g, level);
                    List<UT_Door> sd = sides.ShortcutDoors;
                    List<UT_Door> md = sides.MainDoors;
                    Transform exit = level.GetLevelExit();
                    string branches = g.branch != null ? string.Join(", ", g.branch.Where(b => b != null).Select(b => b.name)) : "";
                    sb.AppendLine($"{level.name} / {Path(g.transform, level.transform)}  -> {branches}");
                    sb.AppendLine("  shortcut side doors: " + (sd.Count > 0 ? string.Join(", ", sd.Select(d => Path(d.transform, level.transform))) : "NONE"));
                    sb.AppendLine("  main path doors:     " + (md.Count > 0 ? string.Join(", ", md.Select(d => Path(d.transform, level.transform))) : "NONE"));
                    sb.AppendLine("  shortcut side movers: " + (sides.ShortcutMovers.Count > 0 ? string.Join(", ", sides.ShortcutMovers.Select(m => m.GetType().Name + " " + Path(m.transform, level.transform))) : "NONE"));
                    sb.AppendLine("  main path movers:     " + (sides.MainMovers.Count > 0 ? string.Join(", ", sides.MainMovers.Select(m => m.GetType().Name + " " + Path(m.transform, level.transform))) : "NONE"));
                    foreach (string w in Wiring.Describe(g, level))
                    {
                        sb.AppendLine("    fired by " + w);
                    }
                    foreach (UT_Door d in level.GetComponentsInChildren<UT_Door>(true))
                    {
                        float toExit = exit != null ? Vector3.Distance(d.transform.position, exit.position) : -1f;
                        sb.AppendLine($"    door {Path(d.transform, level.transform)} ({toExit:0} m from exit)");
                    }
                    foreach (UT_SimpleAnimatorController a in level.GetComponentsInChildren<UT_SimpleAnimatorController>(true))
                    {
                        float toExit = exit != null ? Vector3.Distance(DoorPoint(a.transform), exit.position) : -1f;
                        sb.AppendLine($"    animated {Path(a.transform, level.transform)} ({toExit:0} m from exit)");
                    }
                    if (!sides.HasShortcutSide || !sides.HasMainSide)
                    {
                        noDoor.AppendLine($"{level.name} / {Path(g.transform, level.transform)}: shortcut side {(sides.HasShortcutSide ? "lockable" : "NOTHING TO LOCK")}, main path {(sides.HasMainSide ? "lockable" : "NOTHING TO LOCK")}");
                    }
                }
            }
            string dir = System.IO.Path.Combine(Paths.CachePath, "Crew");
            Directory.CreateDirectory(dir);
            string file = System.IO.Path.Combine(dir, "shortcut-report.txt");
            File.WriteAllText(file, $"Crew {Plugin.Version}: {count} shortcuts in {levels.Count} levels\n\nNOTHING TO LOCK (sealed with a wall plate instead):\n{noDoor}\nDETAILS:\n{sb}");
            Plugin.Log.LogInfo($"Wrote the shortcut report ({count} shortcuts): {file}");
        }

        private static string Path(Transform t, Transform stop)
        {
            List<string> parts = new List<string>();
            for (Transform c = t; c != null && c != stop; c = c.parent) parts.Insert(0, c.name);
            return string.Join("/", parts);
        }
    }

    internal static class Wiring
    {
        private const int Hops = 2;

        private static readonly Dictionary<System.Type, List<FieldInfo>> eventFields = new Dictionary<System.Type, List<FieldInfo>>();
        private static readonly Dictionary<System.Type, List<FieldInfo>> nestedFields = new Dictionary<System.Type, List<FieldInfo>>();

        private static readonly HashSet<string> OpeningCalls = new HashSet<string>
        {
            nameof(UT_Door.Open), nameof(UT_Door.AddOpenAmount),
            nameof(UT_PathMover.StartMove), nameof(UT_Platform.SetMoveSpeed),
            nameof(UT_SimpleAnimatorController.SetAnimatorBool),
        };

        private static bool Lockable(Component c) => c is UT_Door || c is UT_PathMover || c is UT_Platform || c is UT_SimpleAnimatorController;

        private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private static List<FieldInfo> EventFields(System.Type t)
        {
            if (!eventFields.TryGetValue(t, out List<FieldInfo> list))
            {
                list = new List<FieldInfo>();
                for (System.Type c = t; c != null && c != typeof(MonoBehaviour); c = c.BaseType)
                {
                    foreach (FieldInfo f in c.GetFields(Fields | BindingFlags.DeclaredOnly))
                    {
                        if (typeof(UnityEventBase).IsAssignableFrom(f.FieldType)) list.Add(f);
                    }
                }
                eventFields[t] = list;
            }
            return list;
        }

        private static List<FieldInfo> NestedFields(System.Type t)
        {
            if (!nestedFields.TryGetValue(t, out List<FieldInfo> list))
            {
                list = new List<FieldInfo>();
                for (System.Type c = t; c != null && c != typeof(MonoBehaviour); c = c.BaseType)
                {
                    foreach (FieldInfo f in c.GetFields(Fields | BindingFlags.DeclaredOnly))
                    {
                        System.Type e = f.FieldType.IsArray ? f.FieldType.GetElementType()
                            : f.FieldType.IsGenericType && f.FieldType.GetGenericTypeDefinition() == typeof(List<>) ? f.FieldType.GetGenericArguments()[0]
                            : (!f.FieldType.IsPrimitive && f.FieldType.IsClass && !typeof(Object).IsAssignableFrom(f.FieldType)
                               && f.FieldType != typeof(string) && !typeof(UnityEventBase).IsAssignableFrom(f.FieldType)) ? f.FieldType : null;
                        if (e != null && e.IsClass && !typeof(Object).IsAssignableFrom(e) && e != typeof(string) && EventFields(e).Count > 0)
                        {
                            list.Add(f);
                        }
                    }
                }
                nestedFields[t] = list;
            }
            return list;
        }

        internal static IEnumerable<UnityEventBase> EventsOf(object owner)
        {
            if (owner == null) yield break;
            System.Type t = owner.GetType();
            foreach (FieldInfo f in EventFields(t))
            {
                if (f.GetValue(owner) is UnityEventBase ev) yield return ev;
            }
            foreach (FieldInfo f in NestedFields(t))
            {
                object v = f.GetValue(owner);
                if (v is System.Collections.IEnumerable items && !(v is string))
                {
                    foreach (object item in items)
                    {
                        if (item == null) continue;
                        foreach (FieldInfo inner in EventFields(item.GetType()))
                        {
                            if (inner.GetValue(item) is UnityEventBase ev) yield return ev;
                        }
                    }
                }
                else if (v != null)
                {
                    foreach (FieldInfo inner in EventFields(v.GetType()))
                    {
                        if (inner.GetValue(v) is UnityEventBase ev) yield return ev;
                    }
                }
            }
        }

        private struct Call
        {
            public Component Target;
            public string Method;
            public bool Opening;
        }

        private static object ArgumentsOf(UnityEventBase ev, int i)
        {
            try
            {
                System.Collections.IList calls = Traverse.Create(ev).Field("m_PersistentCalls").Field("m_Calls").GetValue<System.Collections.IList>();
                return calls != null && i < calls.Count ? Traverse.Create(calls[i]).Field("m_Arguments").GetValue() : null;
            }
            catch
            {
                return null;
            }
        }

        private static bool IsOpening(string method, object args)
        {
            if (!OpeningCalls.Contains(method)) return false;
            Traverse a = args != null ? Traverse.Create(args) : null;
            switch (method)
            {
                case nameof(UT_SimpleAnimatorController.SetAnimatorBool):
                    string s = a?.Field("m_StringArgument").GetValue<string>() ?? "";
                    return !s.EndsWith(":false", System.StringComparison.OrdinalIgnoreCase);
                case nameof(UT_Platform.SetMoveSpeed):
                    return a == null || !Mathf.Approximately(a.Field("m_FloatArgument").GetValue<float>(), 0f);
                case nameof(UT_Door.AddOpenAmount):
                    return a == null || a.Field("m_FloatArgument").GetValue<float>() > 0f;
                default:
                    return true;
            }
        }

        private static IEnumerable<Call> Calls(UnityEventBase ev)
        {
            int n;
            try { n = ev.GetPersistentEventCount(); }
            catch { yield break; }
            for (int i = 0; i < n; i++)
            {
                Object target = ev.GetPersistentTarget(i);
                string method = ev.GetPersistentMethodName(i);
                bool opening = OpeningCalls.Contains(method) && IsOpening(method, ArgumentsOf(ev, i));
                if (target is Component c)
                {
                    yield return new Call { Target = c, Method = method, Opening = opening };
                }
                else if (target is GameObject go && method != "SetActive")
                {
                    foreach (Component part in go.GetComponents<Component>())
                    {
                        if (part != null) yield return new Call { Target = part, Method = method, Opening = opening };
                    }
                }
            }
        }

        private static bool FiresGenerator(UnityEventBase ev, UT_BranchGenerator g)
        {
            foreach (Call call in Calls(ev))
            {
                if (call.Target == g && call.Method == nameof(UT_BranchGenerator.Generate)) return true;
            }
            return false;
        }

        private static List<KeyValuePair<Component, UnityEventBase>> Firing(UT_BranchGenerator g, M_Level level)
        {
            List<KeyValuePair<Component, UnityEventBase>> found = new List<KeyValuePair<Component, UnityEventBase>>();
            foreach (MonoBehaviour mb in level.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb == null || mb == g) continue;
                foreach (UnityEventBase ev in EventsOf(mb))
                {
                    if (FiresGenerator(ev, g)) found.Add(new KeyValuePair<Component, UnityEventBase>(mb, ev));
                }
            }
            return found;
        }

        internal static HashSet<Component> ShortcutChain(UT_BranchGenerator g, M_Level level)
        {
            HashSet<Component> chain = new HashSet<Component>();
            if (g == null || level == null)
            {
                return chain;
            }
            try
            {
                HashSet<Component> visited = new HashSet<Component> { g };
                List<UnityEventBase> frontier = new List<UnityEventBase>(Firing(g, level).Select(p => p.Value));
                for (int hop = 0; hop <= Hops && frontier.Count > 0; hop++)
                {
                    List<UnityEventBase> next = new List<UnityEventBase>();
                    foreach (UnityEventBase ev in frontier)
                    {
                        foreach (Call call in Calls(ev))
                        {
                            Component c = call.Target;
                            bool opening = call.Opening;
                            if (Lockable(c) && !opening)
                            {
                                continue;
                            }
                            if (Lockable(c) && opening)
                            {
                                chain.Add(c);
                            }
                            if (visited.Add(c) && c is MonoBehaviour)
                            {
                                next.AddRange(EventsOf(c));
                            }
                        }
                    }
                    frontier = next;
                }
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("Couldn't follow a shortcut's wiring: " + e.Message);
            }
            return chain;
        }

        internal static void SideEffects(UT_BranchGenerator g, M_Level level, List<UT_Door> closes, List<GameObject> blockers)
        {
            if (g == null || level == null)
            {
                return;
            }
            try
            {
                foreach (KeyValuePair<Component, UnityEventBase> p in Firing(g, level))
                {
                    UnityEventBase ev = p.Value;
                    int n = ev.GetPersistentEventCount();
                    for (int i = 0; i < n; i++)
                    {
                        Object target = ev.GetPersistentTarget(i);
                        string method = ev.GetPersistentMethodName(i);
                        if (method == nameof(UT_Door.Close) && target is UT_Door d && !closes.Contains(d))
                        {
                            closes.Add(d);
                        }
                        else if (method == "SetActive" && target is GameObject go && go.name.IndexOf("Blocker", System.StringComparison.OrdinalIgnoreCase) >= 0
                            && go.GetComponentInChildren<Collider>(true) != null && !blockers.Contains(go))
                        {
                            blockers.Add(go);
                        }
                    }
                }
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("Couldn't read what a shortcut shuts: " + e.Message);
            }
        }

        internal static List<Component> FiringComponents(UT_BranchGenerator g, M_Level level)
        {
            List<Component> list = new List<Component>();
            try
            {
                foreach (KeyValuePair<Component, UnityEventBase> p in Firing(g, level))
                {
                    if (!list.Contains(p.Key)) list.Add(p.Key);
                }
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("Couldn't read what fires a shortcut: " + e.Message);
            }
            return list;
        }

        internal static List<UT_BranchGenerator> GeneratorsReached(Component from)
        {
            List<UT_BranchGenerator> found = new List<UT_BranchGenerator>();
            try
            {
                HashSet<Component> visited = new HashSet<Component> { from };
                List<UnityEventBase> frontier = new List<UnityEventBase>(EventsOf(from));
                for (int hop = 0; hop <= Hops && frontier.Count > 0; hop++)
                {
                    List<UnityEventBase> next = new List<UnityEventBase>();
                    foreach (UnityEventBase ev in frontier)
                    {
                        foreach (Call call in Calls(ev))
                        {
                            if (call.Target is UT_BranchGenerator g && call.Method == nameof(UT_BranchGenerator.Generate))
                            {
                                if (!found.Contains(g)) found.Add(g);
                            }
                            else if (visited.Add(call.Target) && call.Target is MonoBehaviour)
                            {
                                next.AddRange(EventsOf(call.Target));
                            }
                        }
                    }
                    frontier = next;
                }
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("Couldn't follow a fissure's wiring: " + e.Message);
            }
            return found;
        }

        internal static IEnumerable<string> Describe(UT_BranchGenerator g, M_Level level)
        {
            List<KeyValuePair<Component, UnityEventBase>> firing;
            try { firing = Firing(g, level); }
            catch { yield break; }
            foreach (KeyValuePair<Component, UnityEventBase> p in firing)
            {
                yield return p.Key.GetType().Name + " " + p.Key.name;
            }
        }
    }

    [HarmonyPatch]
    internal static class ShortcutLockPatches
    {
        [HarmonyPatch(typeof(UT_Door), nameof(UT_Door.Open))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static bool DoorOpen(UT_Door __instance) => !ShortcutDoors.IsLocked(__instance);

        // Cranked and hand-pushed doors open bit by bit: a locked one won't budge
        [HarmonyPatch(typeof(UT_Door), nameof(UT_Door.AddOpenAmount))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static bool DoorPush(UT_Door __instance, float amount) => amount <= 0f || !ShortcutDoors.IsLocked(__instance);

        // Doors set straight to an open amount can't open further either
        [HarmonyPatch(typeof(UT_Door), nameof(UT_Door.SetOpenAmount))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static bool DoorSet(UT_Door __instance, float amount)
        {
            if (!ShortcutDoors.IsLocked(__instance))
            {
                return true;
            }
            try { return amount <= ShortcutDoors.DoorAmount(__instance); } catch { return false; }
        }

        // Code terminals wait for the vote, or a code typed early is spent on a door that can't open
        [HarmonyPatch(typeof(App_Unlocker), "InputKey")]
        [HarmonyPatch(typeof(App_Unlocker), "CheckPassword")]
        [HarmonyPatch(typeof(App_Unlocker), "CheckAuthorize")]
        [HarmonyPatch(typeof(App_Unlocker), "Unlock")]
        [HarmonyPrefix]
        private static bool CodeTerminal(App_Unlocker __instance) => !WaitsForVote(__instance);

        // Code entry waits while a shortcut vote is open in its room; the vote terminal itself is ours
        internal static bool WaitsForVote(Component terminal)
        {
            if (terminal == null || terminal.GetComponentsInParent<Transform>(true).Any(t => t.name.StartsWith("Crew_VoteTerminal"))) return false;
            // A terminal's screen isn't always parented under its level, so fall back to where the player stands
            M_Level level = terminal.GetComponentInParent<M_Level>();
            if (level == null && ENT_Player.playerObject != null) level = WorldCatchUp.LevelAt(ENT_Player.playerObject.transform.position);
            if (!ShortcutGate.UndecidedIn(level).Any(ShortcutGate.Offered)) return false;
            if (refusedIn.Add(level.name)) Plugin.Log.LogInfo("The code keypad waits for the shortcut vote in " + level.name);
            return true;
        }

        private static readonly HashSet<string> refusedIn = new HashSet<string>();

        // Only the keypad beside the coded vent door, not every console in the room
        internal static bool KeypadWaits(OS_Computer_Interface computer)
        {
            M_Level level = computer != null ? computer.GetComponentInParent<M_Level>() : null;
            if (level == null) return false;
            Vector3 at = computer.transform.position;
            bool byCodedDoor = level.GetComponentsInChildren<UT_Door>(true)
                .Any(d => d.transform.parent != null && d.transform.parent.name == "Door_Vent_01" && (d.transform.position - at).sqrMagnitude < KeypadReach * KeypadReach);
            return byCodedDoor && WaitsForVote(computer);
        }

        private const float KeypadReach = 6f;

        [HarmonyPatch(typeof(UT_PathMover), nameof(UT_PathMover.StartMove))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static bool PathStart(UT_PathMover __instance) => !ShortcutDoors.IsLocked(__instance);

        [HarmonyPatch(typeof(UT_Platform), nameof(UT_Platform.SetMoveSpeed))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static bool PlatformSpeed(UT_Platform __instance, float m) => Mathf.Approximately(m, 0f) || !ShortcutDoors.IsLocked(__instance);

        [HarmonyPatch(typeof(UT_SimpleAnimatorController), nameof(UT_SimpleAnimatorController.SetAnimatorBool))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static bool Animate(UT_SimpleAnimatorController __instance, string s)
        {
            // A hatch we reopened by hand plays its next close at normal speed
            if (ShortcutGate.ReopenedHatches.TryGetValue(__instance, out float speed))
            {
                ShortcutGate.ReopenedHatches.Remove(__instance);
                Animator anim = __instance.GetComponentInChildren<Animator>();
                if (anim != null) anim.speed = speed;
            }
            // A held hatch only opens by "close:false"
            if (s != null && ShortcutGate.HeldHatches.Contains(__instance)) return !s.Equals("close:false", System.StringComparison.OrdinalIgnoreCase);
            return s == null || s.EndsWith(":false", System.StringComparison.OrdinalIgnoreCase) || !ShortcutDoors.IsLocked(__instance);
        }
    }

    [DefaultExecutionOrder(10000)]
    internal class HoldShut : MonoBehaviour
    {
        private Transform[] parts;
        private Vector3[] positions;
        private Quaternion[] rotations;
        private Vector3[] scales;

        private void Awake()
        {
            parts = GetComponentsInChildren<Transform>(true);
            positions = parts.Select(p => p.localPosition).ToArray();
            rotations = parts.Select(p => p.localRotation).ToArray();
            scales = parts.Select(p => p.localScale).ToArray();
            foreach (MeshFilter mf in GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf.GetComponent<Collider>() == null && mf.sharedMesh != null)
                {
                    BoxCollider box = mf.gameObject.AddComponent<BoxCollider>();
                    box.center = mf.sharedMesh.bounds.center;
                    box.size = mf.sharedMesh.bounds.size;
                }
            }
        }

        private void LateUpdate()
        {
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i] == null) continue;
                parts[i].localPosition = positions[i];
                parts[i].localRotation = rotations[i];
                parts[i].localScale = scales[i];
            }
        }
    }
}
