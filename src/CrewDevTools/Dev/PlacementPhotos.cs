using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Crew.Revive;
using Crew.World;
using UnityEngine;

namespace Crew.Dev
{
    internal class PlacementPhotos : MonoBehaviour
    {
        internal static PlacementPhotos Instance { get; private set; }

        private const int Width = 1600, Height = 900;
        private const int MaxTourSteps = 150;

        private readonly HashSet<Object> shot = new HashSet<Object>();
        private string folder;
        private StringBuilder index;
        private Coroutine tour;
        private string status = "";
        private int count;
        private bool autoChecked;

        private void Awake()
        {
            Instance = this;
        }

        internal bool Touring => tour != null;

        private static List<string> levelQueue;
        private static bool levelLoading;
        private float levelArrived = -1f;

        // "levels: a b c" in the flag file: load each level alone (level tester) while hosting and photograph it
        private void RunLevelQueue()
        {
            if (levelQueue == null)
            {
                levelQueue = new List<string>();
                string flag = Path.Combine(BepInEx.Paths.ConfigPath, "Crew.phototour");
                if (File.Exists(flag))
                {
                    foreach (string line in File.ReadAllLines(flag))
                    {
                        string t = line.Trim();
                        if (t.StartsWith("levels:"))
                        {
                            levelQueue.AddRange(t.Substring(7).Split(new[] { ' ', ',' }, System.StringSplitOptions.RemoveEmptyEntries));
                        }
                    }
                }
                autoLevels = levelQueue.Count > 0;
            }
            if (!autoLevels || levelsFinished)
            {
                return;
            }
            Net.NetSession net = Net.NetSession.Instance;
            if (net == null || !net.InLobby || !net.IsHost)
            {
                return;
            }
            bool inGame = CL_GameManager.IsInGame() && ENT_Player.playerObject != null;
            if (!inGame)
            {
                levelArrived = -1f;
                if (!levelLoading && levelQueue.Count > 0)
                {
                    LoadNextLevel();
                }
                return;
            }
            levelLoading = false;
            if (levelArrived < 0f)
            {
                levelArrived = Time.unscaledTime;
                ENT_Player.playerObject.SetGodMode(true);
            }
            if (tour == null && Time.unscaledTime - levelArrived > 7f)
            {
                tour = StartCoroutine(ShootThenNext());
            }
        }

        private bool autoLevels;
        private bool levelsFinished;

        private IEnumerator ShootThenNext()
        {
            yield return ShootAll(false);
            Finish(levelQueue.Count > 0 ? "Level done, " + levelQueue.Count + " to go" : "Level tour finished");
            tour = null;
            if (levelQueue.Count > 0)
            {
                LoadNextLevel();
            }
            else
            {
                levelsFinished = true;
            }
        }

        private void LoadNextLevel()
        {
            string name = levelQueue[0];
            levelQueue.RemoveAt(0);
            M_Gamemode tester = CL_AssetManager.GetGamemodeAsset("GM_Level_Tester");
            if (tester == null || CL_AssetManager.GetLevelAsset(name) == null)
            {
                Plugin.Log.LogWarning("[Dev] Photo tour: can't load " + name);
                return;
            }
            var args = HarmonyLib.Traverse.Create(typeof(CL_GameManager)).Field("gamemodeArgs").GetValue<List<string>>();
            args?.Clear();
            args?.Add(name);
            CL_GameManager.gamemode = tester;
            // A new run each time, or the team's level list from the last load is reused
            Run.RunFlow.Instance?.HostStartingRun(tester);
            levelLoading = true;
            levelArrived = -1f;
            Plugin.Log.LogInfo("[Dev] Photo tour: loading " + name);
            UnityEngine.SceneManagement.SceneManager.LoadScene(string.IsNullOrEmpty(tester.gamemodeScene) ? "Game-Main" : tester.gamemodeScene);
        }

        private void Update()
        {
            RunLevelQueue();
            if (autoLevels)
            {
                return;
            }
            if (autoChecked || !Net.NetSession.InLobbyRun || !CL_GameManager.IsInGame() || ENT_Player.playerObject == null)
            {
                if (!CL_GameManager.IsInGame()) autoChecked = false;
                return;
            }
            autoChecked = true;
            if (File.Exists(Path.Combine(BepInEx.Paths.ConfigPath, "Crew.phototour")) && tour == null)
            {
                Plugin.Log.LogInfo("[Dev] Photo tour flag found, starting the tour");
                StartTour();
            }
        }

        internal void Draw()
        {
            GUILayout.Label("Photographs every vote terminal and biochamber placed so far (two shots each: close and wide).");
            if (!CL_GameManager.IsInGame())
            {
                GUILayout.Label("Start a lobby run first.");
                return;
            }
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Photograph what's placed") && tour == null)
            {
                StartCoroutine(ShootAll(true));
            }
            if (tour == null)
            {
                if (GUILayout.Button("Tour the run"))
                {
                    StartTour();
                }
            }
            else if (GUILayout.Button("Stop the tour"))
            {
                StopCoroutine(tour);
                tour = null;
                Finish("Tour stopped");
            }
            GUILayout.EndHorizontal();
            GUILayout.Label($"{count} photos this session" + (folder != null ? $"\n{folder}" : ""));
            if (!string.IsNullOrEmpty(status))
            {
                GUILayout.Label(status);
            }
        }

        private void StartTour()
        {
            tour = StartCoroutine(Tour());
        }

        private void Begin()
        {
            if (folder != null)
            {
                return;
            }
            folder = Path.Combine(Path.Combine(BepInEx.Paths.BepInExRootPath, "CrewPhotos"), System.DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss"));
            Directory.CreateDirectory(folder);
            index = new StringBuilder("file\tkind\tlevel\tposition\tnote\n");
            shot.Clear();
        }

        private void Finish(string what)
        {
            status = what;
            if (folder != null && index != null)
            {
                File.WriteAllText(Path.Combine(folder, "index.tsv"), index.ToString());
                File.WriteAllText(Path.Combine(folder, "done.txt"), what + "\n");
            }
            Plugin.Log.LogInfo($"[Dev] {what}: {count} photos in {folder}");
        }

        private IEnumerator Tour()
        {
            Begin();
            ENT_Player player = ENT_Player.playerObject;
            if (player != null)
            {
                player.SetGodMode(true);
            }
            int stuck = 0;
            float lastHeight = float.MinValue;
            for (int step = 0; step < MaxTourSteps; step++)
            {
                status = $"Touring: level {step + 1}";
                // Placement scans run every two seconds; give the new level time to be placed into.
                yield return new WaitForSecondsRealtime(4.5f);
                yield return ShootAll(false);
                player = ENT_Player.playerObject;
                if (player == null || !CL_GameManager.IsInGame())
                {
                    break;
                }
                if (player.dead)
                {
                    yield return new WaitForSecondsRealtime(2f);
                    continue;
                }
                player.SetGodMode(true);
                try
                {
                    WorldLoader.instance.TeleportPlayerToNextLevel(new string[0]);
                }
                catch (System.Exception e)
                {
                    Plugin.Log.LogInfo("[Dev] Tour: next level failed: " + e.Message);
                }
                float h = player.transform.position.y;
                stuck = h > lastHeight + 1f ? 0 : stuck + 1;
                lastHeight = Mathf.Max(lastHeight, h);
                if (stuck >= 6)
                {
                    break; // the top, or the game won't build any further
                }
            }
            yield return new WaitForSecondsRealtime(4.5f);
            yield return ShootAll(false);
            tour = null;
            Finish("Tour finished");
        }

        private IEnumerator ShootAll(bool finish)
        {
            Begin();
            var todo = new List<(Object key, string kind, M_Level level, Bounds bounds, Vector3 front, string note)>();
            foreach (VoteTerminalMarker m in new List<VoteTerminalMarker>(VoteTerminal.All()))
            {
                if (m == null || shot.Contains(m) || !m.gameObject.activeInHierarchy) continue;
                Bounds b = RenderBounds(m.gameObject);
                Vector3 front = -m.transform.forward;
                OS_Computer_Interface t = m.GetComponentInChildren<OS_Computer_Interface>(true);
                if (t != null && t.playerPosition != null)
                {
                    Vector3 f = Vector3.ProjectOnPlane(t.playerPosition.position - b.center, Vector3.up);
                    if (f.sqrMagnitude > 0.01f) front = f.normalized;
                }
                todo.Add((m, "vote", m.Level, b, front, m.Note));
            }
            foreach (BioChamberMarker m in new List<BioChamberMarker>(BioChambers.All()))
            {
                if (m == null || shot.Contains(m) || !m.gameObject.activeInHierarchy) continue;
                todo.Add((m, "chamber", m.Level, RenderBounds(m.gameObject), m.transform.forward, ""));
            }
            foreach (var item in todo)
            {
                if (item.key == null) continue;
                shot.Add(item.key);
                string name = Clean(item.level != null ? item.level.name : "unknown");
                string file = $"{count / 2 + 1:000}_{name}_{item.kind}";
                try
                {
                    Photo(item.bounds, item.front, 3.0f, 0.9f, file + "_close.png");
                    Photo(item.bounds, item.front, 6.0f, 2.2f, file + "_wide.png");
                    index.Append($"{file}\t{item.kind}\t{name}\t{item.bounds.center}\t{item.note}\n");
                }
                catch (System.Exception e)
                {
                    Plugin.Log.LogWarning($"[Dev] Photo of {file} failed: {e.Message}");
                }
                yield return null;
            }
            if (finish)
            {
                Finish($"Photographed {todo.Count} placements");
            }
            else if (index != null)
            {
                File.WriteAllText(Path.Combine(folder, "index.tsv"), index.ToString());
            }
        }

        private static string Clean(string s)
        {
            s = s.Replace("(Clone)", "").Trim();
            foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            return s.Replace(' ', '_');
        }

        private static Bounds RenderBounds(GameObject go)
        {
            bool any = false;
            var b = new Bounds(go.transform.position + Vector3.up, Vector3.one);
            foreach (Renderer r in go.GetComponentsInChildren<Renderer>())
            {
                if (r is ParticleSystemRenderer) continue;
                if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds);
            }
            return b;
        }

        private static System.Reflection.MethodInfo encode;

        internal static byte[] Png(Texture2D tex)
        {
            if (encode == null)
            {
                System.Type t = System.Type.GetType("UnityEngine.ImageConversion, UnityEngine.ImageConversionModule");
                encode = t?.GetMethod("EncodeToPNG", new[] { typeof(Texture2D) });
                if (encode == null)
                {
                    throw new System.Exception("no PNG encoder in this build");
                }
            }
            return (byte[])encode.Invoke(null, new object[] { tex });
        }

        private void Photo(Bounds target, Vector3 front, float distance, float up, string file)
        {
            Vector3 look = target.center;
            Vector3 want = look + front * distance + Vector3.up * up;
            Vector3 dir = want - look;
            if (Physics.Raycast(look + front * 0.6f, dir.normalized, out RaycastHit hit, dir.magnitude, ~0, QueryTriggerInteraction.Ignore))
            {
                want = hit.point - dir.normalized * 0.25f;
            }
            Camera main = Camera.main;
            var go = new GameObject("Belay_PhotoCam");
            var rt = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32);
            var tex = new Texture2D(Width, Height, TextureFormat.RGB24, false);
            RenderTexture previous = RenderTexture.active;
            try
            {
                Camera cam = go.AddComponent<Camera>();
                if (main != null) cam.CopyFrom(main);
                cam.enabled = false;
                cam.targetTexture = rt;
                cam.fieldOfView = 70f;
                cam.nearClipPlane = 0.05f;
                cam.farClipPlane = Mathf.Max(cam.farClipPlane, 200f);
                go.transform.position = want;
                go.transform.rotation = Quaternion.LookRotation(look - want, Vector3.up);
                // A soft fill light at the lens: the rooms are dark and a black photo shows nothing.
                Light fill = go.AddComponent<Light>();
                fill.type = LightType.Point;
                fill.range = distance * 3f;
                fill.intensity = 0.8f;
                fill.shadows = LightShadows.None;
                cam.Render();
                RenderTexture.active = rt;
                tex.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
                tex.Apply();
                File.WriteAllBytes(Path.Combine(folder, file), Png(tex));
                count++;
            }
            finally
            {
                RenderTexture.active = previous;
                Destroy(go);
                rt.Release();
                Destroy(rt);
                Destroy(tex);
            }
        }
    }
}
