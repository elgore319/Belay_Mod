using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Crew.Net;
using Crew.Revive;
using Crew.World;
using UnityEngine;

namespace Crew.Dev
{
    // Move vote terminals and biochambers by hand and lock them where they belong.
    // Locked spots go to BepInEx/config/Crew.placements and are used in place of the automatic search.
    internal class PlacementEditor : MonoBehaviour
    {
        internal static PlacementEditor Instance { get; private set; }

        private const float Reach = 12f;
        private const float StepDegrees = 15f;

        private static readonly (string room, string label)[] Rooms =
        {
            ("M1_Silos_Cold_Intro_01", "Game start, cold (Tangled Sink shortcut)"),
            ("M1_Silos_Intro_01", "Game start (Tangled Sink shortcut)"),
            ("M1_Silos_SafeArea_01", "Silo safe area"),
            ("Campaign_Interlude_Silo_To_Pipeworks_01", "Silo to Pipeworks (Expulsion chute shortcut)"),
            ("Campaign_Interlude_Sink_To_Pipeworks_01", "Sink to Pipeworks"),
            ("M2_Pipeworks_Break_01", "Pipeworks breakroom"),
            ("Campaign_Interlude_Chute_To_Habitation", "Chute to Habitation"),
            ("M3_Habitation_Shaft_Intro", "Habitation shaft (rotten duct shortcut)"),
            ("M3_Habitation_Lab_Lobby", "Habitation lab lobby"),
            ("Campaign_Interlude_Habitation_To_Abyss_01", "Habitation to Abyss (Hadal diver shortcut)"),
            ("Campaign_Interlude_Duct_To_Abyss_01", "Duct to Abyss"),
            ("Campaign_Interlude_Abyss_To_Nest_01_Prison", "Abyss to Nest, prison"),
            ("Campaign_Interlude_Abyss_To_Nest_01_SafeArea", "Abyss to Nest, safe area"),
            ("Campaign_Interlude_Diver_To_Nest_SafeArea_01", "Diver to Nest"),
            ("Campaign_Interlude_Nest_To_Core_01_SafeArea", "Nest to Core"),
            ("MX_Chimney_Interlude_01", "Chimney interlude"),
            ("MX_Chimney_LoopRoom_01", "Chimney loop room"),
        };

        internal bool Editing { get; private set; }

        private Transform held;
        private M_Level heldLevel;
        private string heldKind;
        private Collider[] heldColliders;
        private float floorOffset;
        private float faceOffset;
        private float baseYaw;
        private float turn;
        private Quaternion tilt;
        private Vector3 heldFrom;
        private Quaternion heldFromRotation;

        private ENT_Player godPlayer;

        private Transform aimed;
        private M_Level aimedLevel;
        private string aimedKind;

        private string otherRoom = "";
        private string status = "";
        private Vector2 scroll;
        private Coroutine loading;

        private static string FilePath => Path.Combine(BepInEx.Paths.ConfigPath, "Crew.placements");

        private void Awake()
        {
            Instance = this;
            DevHooks.PlacingByHand = () => Editing;
            Load();
        }

        private static void Load()
        {
            HandPlaced.Local.Clear();
            if (!File.Exists(FilePath))
            {
                return;
            }
            foreach (KeyValuePair<string, HandPlaced.Spot> pair in HandPlaced.Parse(File.ReadAllLines(FilePath)))
            {
                HandPlaced.Local[pair.Key] = pair.Value;
            }
            Plugin.Log.LogInfo($"[Dev] Loaded {HandPlaced.Local.Count} hand-placed spots from {FilePath}");
        }

        private static void Save()
        {
            List<string> lines = new List<string> { "# room kind x y z yaw   (position and yaw relative to the room, kind is vote or pod)" };
            foreach (KeyValuePair<string, HandPlaced.Spot> pair in HandPlaced.Local.OrderBy(p => p.Key))
            {
                lines.Add(HandPlaced.Format(pair.Key, pair.Value));
            }
            File.WriteAllLines(FilePath, lines);
        }

        internal void Draw()
        {
            bool now = GUILayout.Toggle(Editing, " Placement editor on");
            if (now != Editing)
            {
                SetEditing(now);
            }
            GUILayout.Label("Close this menu, look at a vote terminal or pod and press G to pick it up. "
                + "Look where it should go (walls turn it to face out), scroll or [ ] to turn it, G to put it down, L to lock it. "
                + "L on a locked one unlocks it.");
            if (!string.IsNullOrEmpty(status))
            {
                GUILayout.Label(status);
            }
            GUILayout.Label($"{HandPlaced.Local.Count} locked spots, saved in {FilePath}");

            scroll = GUILayout.BeginScrollView(scroll, GUILayout.Height(300));
            foreach ((string room, string label) in Rooms)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label($"{label}  {Mark(room, HandPlaced.Vote, "terminal")} {Mark(room, HandPlaced.Pod, "pod")}");
                if (GUILayout.Button("Go", GUILayout.Width(50)))
                {
                    GoTo(room);
                }
                GUILayout.EndHorizontal();
            }
            GUILayout.EndScrollView();

            GUILayout.BeginHorizontal();
            otherRoom = GUILayout.TextField(otherRoom);
            if (GUILayout.Button("Go to room", GUILayout.Width(110)) && otherRoom.Trim().Length > 0)
            {
                GoTo(otherRoom.Trim());
            }
            GUILayout.EndHorizontal();

            if (CL_GameManager.IsInGame())
            {
                GUILayout.Space(6);
                foreach (VoteTerminalMarker m in VoteTerminal.All().ToList())
                {
                    DrawPlaced(m.Level, HandPlaced.Vote, "Vote terminal");
                }
                foreach (BioChamberMarker m in BioChambers.All().ToList())
                {
                    DrawPlaced(m.Level, HandPlaced.Pod, "Pod");
                }
            }
        }

        private static string Mark(string room, string kind, string what)
        {
            return HandPlaced.Local.ContainsKey(room + " " + kind) ? "[" + what + " locked]" : "";
        }

        private void DrawPlaced(M_Level level, string kind, string what)
        {
            if (level == null)
            {
                return;
            }
            bool locked = HandPlaced.Local.ContainsKey(HandPlaced.Key(level, kind));
            GUILayout.BeginHorizontal();
            GUILayout.Label($"{what} in {HandPlaced.RoomName(level)}: {(locked ? "locked" : "automatic")}");
            if (locked && GUILayout.Button("Back to automatic", GUILayout.Width(150)))
            {
                HandPlaced.Local.Remove(HandPlaced.Key(level, kind));
                Save();
                Rebuild(level, kind);
            }
            GUILayout.EndHorizontal();
        }

        private void SetEditing(bool on)
        {
            if (!on)
            {
                PutDown();
            }
            Editing = on;
            Plugin.Log.LogInfo("[Dev] Placement editor " + (on ? "on" : "off"));
        }

        private void GoTo(string room)
        {
            if (loading != null)
            {
                return;
            }
            SetEditing(true);
            loading = StartCoroutine(Load(room));
        }

        private IEnumerator Load(string room)
        {
            PutDown();
            if (!NetSession.Instance.InLobby)
            {
                status = "Hosting a private lobby first...";
                NetSession.Instance.HostLobby("Crew placements", LobbyPrivacy.Private);
                for (float t = 0; t < 20f && !NetSession.Instance.InLobby; t += 0.5f)
                {
                    yield return new WaitForSecondsRealtime(0.5f);
                }
            }
            if (!NetSession.Instance.IsHost)
            {
                status = "Only the lobby host can load rooms.";
                loading = null;
                yield break;
            }
            status = DevScript.LoadLevel(room) ? "Loading " + room : "No room called " + room;
            loading = null;
        }

        private void Update()
        {
            if (!Editing || !CL_GameManager.IsInGame() || ENT_Player.playerObject == null || Camera.main == null)
            {
                if (held != null && !CL_GameManager.IsInGame())
                {
                    held = null;
                }
                aimed = null;
                return;
            }
            if (godPlayer != ENT_Player.playerObject)
            {
                godPlayer = ENT_Player.playerObject;
                godPlayer.SetGodMode(true);
            }
            if (DevTools.Open || (CL_GameManager.gMan != null && CL_GameManager.gMan.isPaused))
            {
                return;
            }

            if (held != null)
            {
                Carry();
                if (Input.GetKeyDown(KeyCode.G))
                {
                    PutDown();
                }
                else if (Input.GetKeyDown(KeyCode.L))
                {
                    Transform t = held;
                    M_Level level = heldLevel;
                    string kind = heldKind;
                    PutDown();
                    Lock(t, level, kind);
                }
                else if (Input.GetKeyDown(KeyCode.Backspace))
                {
                    held.SetPositionAndRotation(heldFrom, heldFromRotation);
                    PutDown();
                }
                return;
            }

            Aim();
            if (aimed == null)
            {
                return;
            }
            if (Input.GetKeyDown(KeyCode.G))
            {
                PickUp(aimed, aimedLevel, aimedKind);
            }
            else if (Input.GetKeyDown(KeyCode.L))
            {
                string key = HandPlaced.Key(aimedLevel, aimedKind);
                if (HandPlaced.Local.Remove(key))
                {
                    Save();
                    status = "Unlocked " + key;
                    Plugin.Log.LogInfo("[Dev] Unlocked " + key);
                }
                else
                {
                    Lock(aimed, aimedLevel, aimedKind);
                }
            }
        }

        private void Aim()
        {
            aimed = null;
            Transform cam = Camera.main.transform;
            RaycastHit[] hits = Physics.RaycastAll(cam.position, cam.forward, Reach, ~0, QueryTriggerInteraction.Collide);
            System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
            foreach (RaycastHit h in hits)
            {
                if (IsPlayer(h.collider))
                {
                    continue;
                }
                VoteTerminalMarker vote = h.collider.GetComponentInParent<VoteTerminalMarker>();
                if (vote != null)
                {
                    aimed = vote.transform;
                    aimedLevel = vote.Level;
                    aimedKind = HandPlaced.Vote;
                    return;
                }
                BioChamberMarker pod = h.collider.GetComponentInParent<BioChamberMarker>();
                if (pod != null)
                {
                    aimed = pod.transform;
                    aimedLevel = pod.Level;
                    aimedKind = HandPlaced.Pod;
                    return;
                }
                if (!h.collider.isTrigger)
                {
                    return;
                }
            }
        }

        private static bool IsPlayer(Collider c)
        {
            return ENT_Player.playerObject != null && c.transform.IsChildOf(ENT_Player.playerObject.transform);
        }

        private void PickUp(Transform t, M_Level level, string kind)
        {
            if (level == null)
            {
                return;
            }
            held = t;
            heldLevel = level;
            heldKind = kind;
            heldFrom = t.position;
            heldFromRotation = t.rotation;
            heldColliders = t.GetComponentsInChildren<Collider>().Where(c => c.enabled).ToArray();
            foreach (Collider c in heldColliders)
            {
                c.enabled = false;
            }
            float lowest = t.position.y;
            foreach (Renderer r in t.GetComponentsInChildren<Renderer>())
            {
                if (!(r is ParticleSystemRenderer) && !(r is LineRenderer)) lowest = Mathf.Min(lowest, r.bounds.min.y);
            }
            floorOffset = t.position.y - lowest;
            tilt = Upright(t);
            faceOffset = 0f;
            if (kind == HandPlaced.Vote)
            {
                OS_Computer_Interface terminal = t.GetComponentInChildren<OS_Computer_Interface>(true);
                if (terminal != null && terminal.playerPosition != null)
                {
                    Vector3 front = Vector3.ProjectOnPlane(terminal.playerPosition.position - t.position, Vector3.up);
                    if (front.sqrMagnitude > 0.01f)
                    {
                        faceOffset = Mathf.DeltaAngle(Mathf.Atan2(front.x, front.z) * Mathf.Rad2Deg, t.eulerAngles.y);
                    }
                }
            }
            baseYaw = t.eulerAngles.y + (kind == HandPlaced.Vote ? -faceOffset : 0f);
            turn = 0f;
            status = "Holding the " + Describe(kind) + " from " + HandPlaced.RoomName(level);
        }

        private void Carry()
        {
            float wheel = Input.GetAxis("Mouse ScrollWheel");
            float step = Input.GetKey(KeyCode.LeftShift) ? 1f : StepDegrees;
            if (wheel > 0.01f || Input.GetKeyDown(KeyCode.RightBracket)) turn += step;
            if (wheel < -0.01f || Input.GetKeyDown(KeyCode.LeftBracket)) turn -= step;

            Transform cam = Camera.main.transform;
            RaycastHit[] hits = Physics.RaycastAll(cam.position, cam.forward, Reach, ~0, QueryTriggerInteraction.Ignore);
            System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
            RaycastHit hit = default;
            bool found = false;
            foreach (RaycastHit h in hits)
            {
                if (!IsPlayer(h.collider))
                {
                    hit = h;
                    found = true;
                    break;
                }
            }
            if (!found)
            {
                return;
            }
            Vector3 point = hit.point;
            bool wall = Mathf.Abs(hit.normal.y) < 0.5f;
            if (wall)
            {
                Vector3 n = Vector3.ProjectOnPlane(hit.normal, Vector3.up).normalized;
                baseYaw = Mathf.Atan2(n.x, n.z) * Mathf.Rad2Deg;
                point += n * HalfDepth();
            }
            if (Physics.Raycast(point + Vector3.up * 1.2f, Vector3.down, out RaycastHit floor, 4f, ~0, QueryTriggerInteraction.Ignore) && !IsPlayer(floor.collider))
            {
                point = floor.point;
            }
            float yaw = baseYaw + turn + (heldKind == HandPlaced.Vote ? faceOffset : 0f);
            held.SetPositionAndRotation(point + Vector3.up * floorOffset, Quaternion.Euler(0f, yaw, 0f) * tilt);
        }

        // Game props are often modelled lying down and stood up by their root's rotation, so keep that part
        private static Quaternion Upright(Transform t)
        {
            Vector3 e = t.eulerAngles;
            return Quaternion.Euler(e.x, 0f, e.z);
        }

        private float HalfDepth()
        {
            return heldKind == HandPlaced.Pod ? 0.72f : 0.45f;
        }

        private void PutDown()
        {
            if (held == null)
            {
                return;
            }
            if (heldColliders != null)
            {
                foreach (Collider c in heldColliders)
                {
                    if (c != null) c.enabled = true;
                }
            }
            held = null;
            heldColliders = null;
            status = "Put down. Press L while looking at it to lock it there.";
        }

        private void Lock(Transform t, M_Level level, string kind)
        {
            if (t == null || level == null)
            {
                return;
            }
            string key = HandPlaced.Key(level, kind);
            HandPlaced.Local[key] = HandPlaced.ToLocal(level, t);
            Save();
            status = "Locked " + key;
            Plugin.Log.LogInfo("[Dev] Locked " + HandPlaced.Format(key, HandPlaced.Local[key]));
        }

        private static void Rebuild(M_Level level, string kind)
        {
            if (kind == HandPlaced.Pod)
            {
                BioChambers.Replace(level);
            }
            else
            {
                VoteTerminal.Replace(level);
            }
        }

        private static string Describe(string kind) => kind == HandPlaced.Pod ? "pod" : "vote terminal";

        private void OnGUI()
        {
            if (!Editing || DevTools.Open || !CL_GameManager.IsInGame())
            {
                return;
            }
            string text;
            if (held != null)
            {
                text = $"Holding {Describe(heldKind)}   G put down   L lock here   scroll / [ ] turn (Shift: fine)   Backspace undo";
            }
            else if (aimed != null)
            {
                bool locked = HandPlaced.Local.ContainsKey(HandPlaced.Key(aimedLevel, aimedKind));
                text = $"{Describe(aimedKind)} ({(locked ? "locked" : "automatic")})   G pick up   L {(locked ? "unlock" : "lock")}";
            }
            else
            {
                text = "Placement editor: look at a vote terminal or pod";
            }
            GUI.Label(new Rect(Screen.width / 2f - 400f, Screen.height - 90f, 800f, 30f), text, Centered());
        }

        private static GUIStyle centered;

        private static GUIStyle Centered()
        {
            if (centered == null)
            {
                centered = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = 18 };
                centered.normal.textColor = new Color(1f, 0.8f, 0.4f);
            }
            return centered;
        }
    }
}
