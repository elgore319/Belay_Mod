using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Crew.Net;
using UnityEngine;

namespace Crew.Dev
{
    internal class DevScript : MonoBehaviour
    {
        private string file;
        private string folder;
        private int errors;
        private string lastError;
        private bool running;
        private readonly HashSet<string> seen = new HashSet<string>();
        private readonly List<string> fresh = new List<string>();
        private readonly Dictionary<string, int> sinceFlush = new Dictionary<string, int>();

        private void FlushNew()
        {
            lock (seen)
            {
                foreach (string e in fresh)
                {
                    Say("  NEW ERROR: " + e);
                }
                fresh.Clear();
                foreach (KeyValuePair<string, int> e in sinceFlush)
                {
                    Say($"  {e.Value}x {e.Key}");
                }
                sinceFlush.Clear();
            }
        }

        private void Awake()
        {
            file = Path.Combine(BepInEx.Paths.ConfigPath, TestLink.LaunchedAsClient ? "Crew.devscript.client" : "Crew.devscript");
            if (File.Exists(file))
            {
                // Unattended runs start without focus, and the game pauses when it isn't in front
                Application.runInBackground = true;
            }
            Application.logMessageReceivedThreaded += (text, stack, type) =>
            {
                if ((type == LogType.Error || type == LogType.Exception) && !text.Contains("rich presence") && !text.StartsWith("LOCALIZATION ERROR"))
                {
                    errors++;
                    lock (seen)
                    {
                        string key = text.Length > 160 ? text.Substring(0, 160) : text;
                        sinceFlush.TryGetValue(key, out int count);
                        sinceFlush[key] = count + 1;
                        if (!seen.Contains(key) && seen.Count < 2000)
                        {
                            seen.Add(key);
                            fresh.Add(key + " | " + (stack.Length > 400 ? stack.Substring(0, 400) : stack).Replace("\n", " / "));
                        }
                    }
                    string full = text + " | " + stack;
                    lastError = full.Length > 900 ? full.Substring(0, 900) : full;
                }
            };
        }

        private void Update()
        {
            if (running || !File.Exists(file) || Time.unscaledTime < 8f || !AssetsReady())
            {
                return;
            }
            running = true;
            string[] lines = File.ReadAllLines(file);
            File.Move(file, file + "." + DateTime.Now.ToString("HHmmss") + ".done");
            folder = Path.Combine(BepInEx.Paths.BepInExRootPath, "CrewScript", DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss"));
            Directory.CreateDirectory(folder);
            StartCoroutine(Run(lines));
        }

        private static bool AssetsReady()
        {
            try
            {
                return CL_AssetManager.GetGamemodeAsset("GM_Level_Tester") != null;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static void Say(string s) => Plugin.Log.LogInfo("[Script] " + s);

        private IEnumerator Run(string[] lines)
        {
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#"))
                {
                    continue;
                }
                int before = errors;
                Say("> " + line);
                IEnumerator step = null;
                try
                {
                    step = Step(line);
                }
                catch (Exception e)
                {
                    Say("  failed: " + e);
                }
                if (step != null)
                {
                    yield return Drive(step);
                }
                if (errors > before)
                {
                    Say($"  {errors - before} error(s)");
                }
                FlushNew();
            }
            Say($"Script finished, {errors} error(s) in total");
            running = false;
        }

        private IEnumerator Drive(IEnumerator routine)
        {
            Stack<IEnumerator> stack = new Stack<IEnumerator>();
            stack.Push(routine);
            while (stack.Count > 0)
            {
                IEnumerator top = stack.Peek();
                bool more;
                try
                {
                    more = top.MoveNext();
                }
                catch (Exception e)
                {
                    Say("  failed: " + e);
                    yield break;
                }
                if (!more)
                {
                    stack.Pop();
                    continue;
                }
                if (top.Current is IEnumerator nested)
                {
                    stack.Push(nested);
                    continue;
                }
                yield return top.Current;
            }
        }

        private IEnumerator Step(string line)
        {
            int space = line.IndexOf(' ');
            string verb = space < 0 ? line : line.Substring(0, space);
            string arg = space < 0 ? "" : line.Substring(space + 1).Trim();
            switch (verb)
            {
                case "wait":
                    yield return new WaitForSecondsRealtime(float.Parse(arg, System.Globalization.CultureInfo.InvariantCulture));
                    break;
                case "log":
                    Say(arg);
                    break;
                case "host":
                    if (!NetSession.Instance.InLobby)
                    {
                        NetSession.Instance.HostLobby("Crew test", LobbyPrivacy.Private);
                    }
                    for (float t = 0; t < 20f && !NetSession.Instance.InLobby; t += 0.5f)
                    {
                        yield return new WaitForSecondsRealtime(0.5f);
                    }
                    Say("In lobby: " + NetSession.Instance.InLobby);
                    break;
                case "bot":
                    Say("Bot: " + (Bot.TestBot.Instance?.Spawn() != null));
                    break;
                case "botkill":
                    Bot.BotPlayer bot = Bot.TestBot.Instance?.Bots.FirstOrDefault();
                    if (bot != null)
                    {
                        Bot.TestBot.Instance.Kill(bot);
                    }
                    break;
                case "bothere":
                    Bot.BotPlayer b2 = Bot.TestBot.Instance?.Bots.FirstOrDefault();
                    if (b2 != null)
                    {
                        Bot.TestBot.Instance.TeleportToYou(b2);
                    }
                    break;
                case "level":
                    LoadLevel(arg);
                    yield return new WaitForSecondsRealtime(2f);
                    yield return WaitGame(60f);
                    break;
                case "waitgame":
                    yield return WaitGame(string.IsNullOrEmpty(arg) ? 60f : float.Parse(arg));
                    break;
                case "cmd":
                    Cmd(arg);
                    break;
                case "shot":
                    yield return Shot(arg);
                    break;
                case "tpto":
                    TeleportTo(arg);
                    yield return new WaitForSecondsRealtime(1f);
                    break;
                case "find":
                    Find(arg);
                    break;
                case "call":
                    Call(arg);
                    break;
                case "perks":
                    yield return Perks(arg);
                    break;
                case "items":
                    yield return Items(arg);
                    break;
                case "invoke":
                    Invoke(arg);
                    break;
                case "sweep":
                    yield return Sweep(arg);
                    break;
                case "levels":
                    WKAssetDatabase db = CL_AssetManager.GetFullCombinedAssetDatabase();
                    Say("levels: " + string.Join(" ", db.levelAssets.Where(l => l != null).Select(l => l.id)));
                    Say("entities: " + string.Join(" ", db.entityPrefabs.Concat(db.denizenPrefabs).Where(g => g != null).Select(g => g.name)));
                    break;
                case "client":
                    Bot.TestBot.Instance?.LaunchTestClient();
                    for (float t = 0; t < 90f && NetSession.Instance.MemberOrder().Count < 2; t += 1f)
                    {
                        yield return new WaitForSecondsRealtime(1f);
                    }
                    Say("Members: " + NetSession.Instance.MemberOrder().Count);
                    break;
                case "flag":
                    File.WriteAllText(Path.Combine(BepInEx.Paths.ConfigPath, "Crew.flag." + arg), "");
                    break;
                case "waitflag":
                    string flagFile = Path.Combine(BepInEx.Paths.ConfigPath, "Crew.flag." + arg);
                    float waited = 0f;
                    while (!File.Exists(flagFile) && waited < 240f)
                    {
                        yield return new WaitForSecondsRealtime(0.5f);
                        waited += 0.5f;
                    }
                    Say(File.Exists(flagFile) ? "Got flag " + arg : "Timed out waiting for flag " + arg);
                    break;
                case "clearflags":
                    foreach (string f in Directory.GetFiles(BepInEx.Paths.ConfigPath, "Crew.flag.*"))
                    {
                        File.Delete(f);
                    }
                    break;
                case "terminalrevive":
                    OS_Manager os = Resources.FindObjectsOfTypeAll<OS_Manager>().Where(m => m.gameObject.scene.IsValid() && !World.VoteTerminal.Is(m))
                        .OrderBy(m => ENT_Player.playerObject == null ? 0f : Vector3.Distance(m.transform.position, ENT_Player.playerObject.transform.position)).FirstOrDefault();
                    Say("Terminal revive at " + (os != null ? os.name : "none") + ": " + Revive.ReviveSystem.TerminalRevive(os));
                    break;
                case "die":
                    ENT_Player.playerObject.SetGodMode(false);
                    yield return null;
                    ENT_Player.playerObject.Kill(string.IsNullOrEmpty(arg) ? "test" : arg);
                    break;
                case "whoami":
                    ENT_Player me = ENT_Player.playerObject;
                    Say($"me: dead={me?.dead} pos={me?.transform.position} members={NetSession.Instance.MemberOrder().Count} host={NetSession.Instance.IsHost} level={CL_GameManager.IsInGame()}");
                    break;
                case "lobbyleave":
                    NetSession.Instance.LeaveLobby();
                    break;
                case "findtype":
                    FindType(arg);
                    break;
                case "vote":
                    Vote(arg);
                    break;
                case "lever":
                    Lever(arg);
                    yield return new WaitForSecondsRealtime(1f);
                    break;
                case "enter":
                    Enter(arg);
                    yield return new WaitForSecondsRealtime(2f);
                    break;
                case "leave":
                    World.MapSync.LeaveLocalChamber();
                    yield return new WaitForSecondsRealtime(2f);
                    break;
                case "team":
                    Team();
                    break;
                case "lookteam":
                    LookTeam(arg);
                    yield return new WaitForSecondsRealtime(0.5f);
                    break;
                case "world":
                    WorldReport();
                    break;
                case "quit":
                    Say("Quitting the game");
                    Application.Quit();
                    break;
                default:
                    Say("Unknown step " + verb);
                    break;
            }
        }

        private static string Where(Component c) => c.name + "@" + c.transform.position.ToString("F0") + (c.gameObject.activeInHierarchy ? "" : " (inactive)");

        private static IEnumerable<Component> OfType(string typeName, bool inactiveToo)
        {
            Type type = HarmonyLib.AccessTools.TypeByName(typeName);
            if (type == null)
            {
                return Enumerable.Empty<Component>();
            }
            return Resources.FindObjectsOfTypeAll(type).OfType<Component>()
                .Where(c => c != null && c.gameObject.scene.IsValid() && (inactiveToo || c.gameObject.activeInHierarchy));
        }

        // "findtype UT_ChamberLoader" lists every object with that component, loaded but inactive ones too
        private static void FindType(string typeName)
        {
            List<Component> hits = OfType(typeName, true).Take(40).ToList();
            Say($"findtype {typeName}: {hits.Count} " + string.Join(", ", hits.Select(h => World.ButtonSync.ObjectId(h) + " " + Where(h))));
        }

        // "vote Hadal yes" votes on every shortcut whose id contains the text
        private static void Vote(string arg)
        {
            string[] parts = arg.Split(' ');
            bool yes = parts.Length < 2 || parts[1] != "no";
            int n = 0;
            foreach (UT_BranchGenerator g in OfType("UT_BranchGenerator", true).OfType<UT_BranchGenerator>())
            {
                string id = World.ButtonSync.ObjectId(g);
                if (id.IndexOf(parts[0], StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }
                World.ShortcutSync.Instance?.CastVote(id, yes);
                Say($"Voted {(yes ? "shortcut" : "normal path")} on {id}");
                n++;
            }
            if (n == 0)
            {
                Say("No shortcut matches " + parts[0]);
            }
        }

        // "lever Prop_Lever_01_Flip 1" pulls the lever into a snap point the way a player's pull does
        private static void Lever(string arg)
        {
            string[] parts = arg.Split(' ');
            int index = parts.Length > 1 ? int.Parse(parts[1]) : 1;
            CL_HoldLever lever = OfType("CL_HoldLever", true).OfType<CL_HoldLever>()
                .FirstOrDefault(l => World.ButtonSync.ObjectId(l).IndexOf(parts[0], StringComparison.OrdinalIgnoreCase) >= 0);
            if (lever == null)
            {
                Say("No lever matches " + parts[0]);
                return;
            }
            string id = World.ButtonSync.ObjectId(lever);
            Say($"Lever {id}: active={lever.gameObject.activeInHierarchy} enabled={lever.enabled} locked={lever.locked} snaps={lever.snapPoints?.Length}");
            if (lever.locked || lever.snapPoints == null || index >= lever.snapPoints.Length)
            {
                return;
            }
            HarmonyLib.AccessTools.Method(typeof(World.InteractionSync), "ApplyLeverSnap")
                .Invoke(World.InteractionSync.Instance, new object[] { id, index, false, 0f });
            World.InteractionSync.Instance.SendLeverSnap(lever, index);
            Say($"Pulled into snap {index}: active now {lever.snapPoints[index].isActive}");
        }

        // "enter Bazaar" walks into the first room loader whose id contains the text
        private static void Enter(string part)
        {
            UT_ChamberLoader loader = OfType("UT_ChamberLoader", true).OfType<UT_ChamberLoader>()
                .Where(l => World.ButtonSync.ObjectId(l).IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderBy(l => ENT_Player.playerObject == null ? 0f : Vector3.Distance(l.transform.position, ENT_Player.playerObject.transform.position))
                .FirstOrDefault();
            if (loader == null)
            {
                Say("No room loader matches " + part);
                return;
            }
            loader.EnterChamber();
            Say($"Entered {World.ButtonSync.ObjectId(loader)}: in a room = {World.MapSync.LocalInChamber}");
        }

        private static void Team()
        {
            ENT_Player me = ENT_Player.playerObject;
            List<Players.RemotePlayer> remotes = Players.PlayerSync.Instance?.Remotes.Values.Where(r => r != null).ToList() ?? new List<Players.RemotePlayer>();
            Say($"team: me at {me?.transform.position.ToString("F1")} in room={World.MapSync.LocalInChamber}, {remotes.Count} teammate(s)");
            foreach (Players.RemotePlayer r in remotes)
            {
                bool shown = HarmonyLib.Traverse.Create(r).Field("wasVisible").GetValue<bool>();
                int lit = r.GetComponentsInChildren<Renderer>(false).Count(x => x.enabled);
                float d = me == null ? -1f : Vector3.Distance(me.transform.position, r.transform.position);
                Say($"  {NetSession.NameOf(r.SteamId)}: visible={shown} renderers on={lit} sameMap={World.MapSync.SameMap(r.SteamId)} theirRoom={World.MapSync.InChamber(r.SteamId)} dead={r.Latest.Dead} at {r.transform.position.ToString("F1")} dist {d:F1}");
            }
        }

        // "lookteam" turns to face the first teammate; "lookteam 3" also steps to 3 m from them
        private static void LookTeam(string arg)
        {
            ENT_Player me = ENT_Player.playerObject;
            Players.RemotePlayer r = Players.PlayerSync.Instance?.Remotes.Values.FirstOrDefault(x => x != null);
            if (me == null || r == null)
            {
                Say("No teammate to look at");
                return;
            }
            Vector3 target = r.transform.position + Vector3.up * 1f;
            Vector3 pos = me.transform.position;
            if (!string.IsNullOrEmpty(arg))
            {
                float dist = float.Parse(arg, System.Globalization.CultureInfo.InvariantCulture);
                Vector3 away = Vector3.ProjectOnPlane(pos - r.transform.position, Vector3.up).normalized;
                if (away == Vector3.zero) away = Vector3.forward;
                pos = r.transform.position + away * dist + Vector3.up * 0.5f;
            }
            Vector3 flat = Vector3.ProjectOnPlane(target - pos, Vector3.up);
            me.Teleport(pos, Quaternion.LookRotation(flat == Vector3.zero ? Vector3.forward : flat));
            Say($"Looking at {NetSession.NameOf(r.SteamId)} from {pos.ToString("F1")}");
        }

        // Every level piece loaded here, in height order, so host and client logs can be compared
        private static void WorldReport()
        {
            List<Component> levels = OfType("M_Level", false).OrderBy(l => l.transform.position.y).ToList();
            Say($"world: {levels.Count} level(s): " + string.Join(", ", levels.Select(l => l.name.Replace("(Clone)", "") + "@" + Players.WorldSpace.ToShared(l.transform.position).ToString("F0"))));
        }

        private IEnumerator Shot(string name)
        {
            yield return new WaitForEndOfFrame();
            Texture2D tex = new Texture2D(Screen.width, Screen.height, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, Screen.width, Screen.height), 0, 0);
            tex.Apply();
            File.WriteAllBytes(Path.Combine(folder, name + ".png"), PlacementPhotos.Png(tex));
            Destroy(tex);
        }

        private static void Cmd(string text)
        {
            if (CommandConsole.instance == null)
            {
                Say("No console");
                return;
            }
            CommandConsole.cheatsEnabled = true;
            CommandConsole.instance.ExecuteCommand(text, false);
        }

        private static IEnumerator WaitGame(float timeout)
        {
            float start = Time.unscaledTime;
            while (!(CL_GameManager.IsInGame() && ENT_Player.playerObject != null))
            {
                if (Time.unscaledTime - start > timeout)
                {
                    Say("Timed out waiting for the game");
                    yield break;
                }
                yield return new WaitForSecondsRealtime(0.5f);
            }
            yield return new WaitForSecondsRealtime(4f);
            ENT_Player.playerObject.SetGodMode(true);
            Say("In game at " + ENT_Player.playerObject.transform.position);
        }

        internal static bool LoadLevel(string name)
        {
            M_Gamemode tester = CL_AssetManager.GetGamemodeAsset("GM_Level_Tester");
            if (tester == null || CL_AssetManager.GetLevelAsset(name) == null)
            {
                Say("Can't load " + name);
                return false;
            }
            List<string> args = HarmonyLib.Traverse.Create(typeof(CL_GameManager)).Field("gamemodeArgs").GetValue<List<string>>();
            args?.Clear();
            args?.Add(name);
            CL_GameManager.gamemode = tester;
            Crew.Run.RunFlow.Instance?.HostStartingRun(tester);
            UnityEngine.SceneManagement.SceneManager.LoadScene(string.IsNullOrEmpty(tester.gamemodeScene) ? "Game-Main" : tester.gamemodeScene);
            return true;
        }

        private static void TeleportTo(string arg)
        {
            string[] parts = arg.Split(' ');
            GameObject target = FindObjects(parts[0]).FirstOrDefault();
            if (target == null || ENT_Player.playerObject == null)
            {
                Say("Nothing called " + parts[0]);
                return;
            }
            float forward = parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 2f;
            float up = parts.Length > 2 ? float.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture) : 1f;
            Transform t = target.transform;
            Vector3 flat = Vector3.ProjectOnPlane(t.forward, Vector3.up).normalized;
            if (flat == Vector3.zero)
            {
                flat = Vector3.forward;
            }
            Vector3 pos = t.position + flat * forward + Vector3.up * up;
            ENT_Player.playerObject.Teleport(pos, Quaternion.LookRotation(-flat));
            Say($"Teleported to {target.name} at {pos}");
        }

        private static IEnumerable<GameObject> FindObjects(string part)
        {
            return Resources.FindObjectsOfTypeAll<Transform>()
                .Where(t => t.gameObject.activeInHierarchy && t.gameObject.scene.IsValid() && t.name.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0)
                .Select(t => t.gameObject);
        }

        private static void Find(string part)
        {
            List<GameObject> hits = FindObjects(part).Take(30).ToList();
            Say($"find {part}: {hits.Count} " + string.Join(", ", hits.Select(h => h.name + "@" + h.transform.position.ToString("F0"))));
        }

        private static void Call(string what)
        {
            int dot = what.LastIndexOf('.');
            Type type = HarmonyLib.AccessTools.TypeByName(what.Substring(0, dot));
            System.Reflection.MethodInfo method = type == null ? null : HarmonyLib.AccessTools.Method(type, what.Substring(dot + 1));
            if (method == null)
            {
                Say("No method " + what);
                return;
            }
            object result = method.Invoke(null, null);
            Say("call " + what + " = " + result);
        }

        private static void Invoke(string arg)
        {
            string[] parts = arg.Split(' ');
            Type type = HarmonyLib.AccessTools.TypeByName(parts[0]);
            System.Reflection.MethodInfo method = type == null ? null : HarmonyLib.AccessTools.Method(type, parts[1], Type.EmptyTypes);
            if (method == null)
            {
                Say("No method " + arg);
                return;
            }
            int n = 0;
            foreach (Component c in Resources.FindObjectsOfTypeAll(type).OfType<Component>().Where(c => c.gameObject.activeInHierarchy && c.gameObject.scene.IsValid()))
            {
                method.Invoke(c, null);
                n++;
            }
            Say($"invoke {arg} on {n}");
        }

        private IEnumerator Sweep(string prefix)
        {
            List<string> names = CL_AssetManager.GetFullCombinedAssetDatabase().levelAssets.Where(l => l != null && l.id.StartsWith(prefix)).Select(l => l.id).Distinct().ToList();
            Say($"sweep {names.Count} levels");
            foreach (string name in names)
            {
                int before = errors;
                LoadLevel(name);
                yield return new WaitForSecondsRealtime(2f);
                yield return WaitGame(40f);
                yield return new WaitForSecondsRealtime(3f);
                Say($"level {name}: errors {errors - before}");
                FlushNew();
            }
        }

        private IEnumerator Perks(string only)
        {
            foreach (Perk perk in CL_AssetManager.GetFullCombinedAssetDatabase().perkAssets.ToList())
            {
                if (only.Length > 0 && perk.id.IndexOf(only, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }
                int before = errors;
                Cmd("clearperks");
                Cmd("addperk " + perk.id.ToLower());
                yield return new WaitForSecondsRealtime(2f);
                int has = ENT_Player.playerObject != null ? ENT_Player.playerObject.perks.Count(p => p.id == perk.id) : -1;
                Say($"perk {perk.id}: held {has}, errors {errors - before}");
                FlushNew();
            }
            Cmd("clearperks");
        }

        private IEnumerator Items(string only)
        {
            foreach (GameObject prefab in CL_AssetManager.GetFullCombinedAssetDatabase().itemPrefabs.ToList())
            {
                Item_Object obj = prefab.GetComponent<Item_Object>();
                if (obj == null || (only.Length > 0 && prefab.name.IndexOf(only, StringComparison.OrdinalIgnoreCase) < 0))
                {
                    continue;
                }
                int before = errors;
                if (!Hold(obj))
                {
                    FlushNew();
                    continue;
                }
                yield return new WaitForSecondsRealtime(1.5f);
                yield return Shot("item-" + prefab.name);
                Say($"item {prefab.name}: errors {errors - before}");
                FlushNew();
            }
        }

        private static bool Hold(Item_Object obj)
        {
            try
            {
                Inventory inv = Inventory.instance;
                inv.DropItemFromHand(ENT_Player.playerObject.transform.position + Vector3.up, 1, false, true);
                inv.AddItemToHand(obj.itemData.GetClone(), 1);
                return true;
            }
            catch (Exception e)
            {
                Say($"item {obj.name}: can't hold ({e.GetType().Name}: {e.Message})");
                return false;
            }
        }
    }
}
