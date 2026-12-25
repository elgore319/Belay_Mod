using HarmonyLib;
using System.Collections.Generic;
using Crew.Net;
using Crew.Players;
using Steamworks;
using UnityEngine;

namespace Crew.Dev
{
    internal static class DevMenu
    {
        private static Vector2 levelScroll;
        private static bool moveGoo = true;
        private static bool invincible;
        private static bool flying;
        private static bool hasSaved;
        private static Vector3 saved;
        private static string lastAction = "";

        // Re-applies god mode and noclip every frame while ticked, since the game turns them off in places
        internal static void Tick()
        {
            ENT_Player player = ENT_Player.playerObject;
            if (invincible && player != null && !player.GetGodMode())
            {
                player.SetGodMode(true);
            }
            if (flying && player != null && !player.noclip)
            {
                player.noclip = true;
            }
            TilesetPicker.Tick();
            TickPendingTeleport(player);
            TickShortcutTrip(player);
        }

        private static readonly (string label, string room, string path)[] Shortcuts =
        {
            ("Expulsion chute", "Campaign_Interlude_Silo_To_Pipeworks_01", "ChuteEntrance/Scripting/Tangled Sink Generator"),
            ("Rotten duct", "M3_Habitation_Shaft_Intro", "Scripting/Trigger - Shortcut Generator"),
            ("Hadal diver", "Campaign_Interlude_Habitation_To_Abyss_01", "Exterior/HadalDiver"),
            ("Prison hot zone", "Campaign_Interlude_Abyss_To_Nest_01_Prison", "Scripting/Subregion Generators/Hot Zone Generator"),
            ("Lost Pier fissure", "M4_Abyss_Endless_Start_01", "ENV_DeltaFissure/FX_DeltaFissure_01/Lost Pier Trigger"),
        };

        private static (string room, string path, string label) trip;
        private static float tripUntil;

        private static void DrawShortcuts(ENT_Player player)
        {
            GUILayout.Space(4);
            GUILayout.Label("Shortcuts (loads the room on its own if it isn't here)");
            foreach ((string label, string room, string path) in Shortcuts)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(label);
                if (GUILayout.Button("Go", GUILayout.Width(50)))
                {
                    M_Level level = LoadedLevel(room);
                    if (level != null)
                    {
                        Teleport(player, NearShortcut(level, path), "At the " + label);
                    }
                    else if (!NetSession.Instance.InLobby || NetSession.Instance.IsHost)
                    {
                        trip = (room, path, label);
                        tripUntil = Time.unscaledTime + 60f;
                        DevScript.LoadLevel(room);
                    }
                    else
                    {
                        Done("Only the lobby host can load " + room);
                    }
                }
                GUILayout.EndHorizontal();
            }
        }

        private static void TickShortcutTrip(ENT_Player player)
        {
            if (trip.room == null)
            {
                return;
            }
            if (Time.unscaledTime > tripUntil)
            {
                trip = default;
                return;
            }
            if (player == null || player.dead || !CL_GameManager.IsInGame())
            {
                return;
            }
            M_Level level = LoadedLevel(trip.room);
            if (level == null)
            {
                return;
            }
            Teleport(player, NearShortcut(level, trip.path), "At the " + trip.label);
            trip = default;
        }

        private static M_Level LoadedLevel(string room)
        {
            foreach (M_Level level in Object.FindObjectsByType<M_Level>(FindObjectsSortMode.None))
            {
                if (level != null && level.gameObject.activeInHierarchy && level.name.Replace("(Clone)", "").Trim() == room)
                {
                    return level;
                }
            }
            return null;
        }

        // A few metres short of the trigger, on the floor, so arriving doesn't set it off
        private static Vector3 NearShortcut(M_Level level, string path)
        {
            Transform t = level.transform.Find(path);
            if (t == null)
            {
                return LevelStart(level);
            }
            Vector3 start = LevelStart(level);
            Vector3 back = Vector3.ProjectOnPlane(start - t.position, Vector3.up);
            back = back.sqrMagnitude > 0.01f ? back.normalized : Vector3.forward;
            foreach (float d in new[] { 4f, 6f, 8f, 3f })
            {
                Vector3 from = t.position + back * d + Vector3.up * 3f;
                if (Physics.Raycast(from, Vector3.down, out RaycastHit hit, 12f, ~0, QueryTriggerInteraction.Ignore))
                {
                    return hit.point + Vector3.up * 1f;
                }
            }
            return start;
        }

        private static void TickPendingTeleport(ENT_Player player)
        {
            if (pendingTarget == null)
            {
                return;
            }
            if (player == null || player.dead || !CL_GameManager.IsInGame())
            {
                pendingTarget = null;
                return;
            }
            Vector3 target = pendingTarget();
            if (World.WorldCatchUp.LevelAt(target) != null || Time.unscaledTime > pendingUntil)
            {
                System.Func<Vector3> done = pendingTarget;
                pendingTarget = null;
                Teleport(player, done(), pendingWhat, force: true);
                return;
            }
            if (Time.unscaledTime < pendingNextStep)
            {
                return;
            }
            pendingNextStep = Time.unscaledTime + 0.5f;
            // The game only builds on ahead of the level you're in, so wait at the top of what's built
            Vector3? spot = World.WorldCatchUp.TopSpot();
            if (spot.HasValue && (player.transform.position - spot.Value).sqrMagnitude > 4f)
            {
                player.Teleport(spot.Value);
                player.ResetFallingHeight();
                player.AddIgnoreFallDamageTime(5f);
            }
            World.WorldCatchUp.Nudge(target);
        }

        public static void DrawTeleportPage()
        {
            ENT_Player player = ENT_Player.playerObject;
            WorldLoader loader = WorldLoader.instance;
            if (!CL_GameManager.IsInGame() || player == null || loader == null || loader.GetCurrentBranch() == null)
            {
                GUILayout.Label("Start a run to use the teleports.");
                return;
            }
            if (player.dead)
            {
                GUILayout.Label("You're dead. Teleports work again once you're revived.");
                return;
            }

            Vector3 pos = player.transform.position;
            WorldLoader.LevelInfo current = loader.GetCurrentLevel();
            GUILayout.Label($"Height {pos.y:0} m, in {LevelName(current?.GetLevel())}");
            bool want = GUILayout.Toggle(invincible, " Invincible (nothing can hurt or kill you)");
            if (want != invincible)
            {
                invincible = want;
                player.SetGodMode(want);
                Plugin.Log.LogInfo("[Dev] Invincible " + (want ? "on" : "off"));
            }
            bool fly = GUILayout.Toggle(flying, " Fly (through walls; Jump = up, Crouch = down, Sprint = faster)");
            if (fly != flying)
            {
                flying = fly;
                player.noclip = fly;
                if (!fly)
                {
                    player.ResetFallingHeight();
                    player.AddIgnoreFallDamageTime(3f);
                }
                Plugin.Log.LogInfo("[Dev] Fly " + (fly ? "on" : "off"));
            }
            moveGoo = GUILayout.Toggle(moveGoo, " Push the mass 20 m below me when I teleport");
            GUILayout.Space(4);

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Next level"))
            {
                // The game's own console command: it generates the next level first if it isn't there yet
                try
                {
                    loader.TeleportPlayerToNextLevel(new string[0]);
                    Done("Teleported to the next level");
                }
                catch (System.Exception e)
                {
                    lastAction = "Couldn't go to the next level: " + e.Message;
                }
            }
            if (GUILayout.Button("Where I'm looking"))
            {
                TeleportToLook(player);
            }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Save this spot"))
            {
                saved = pos;
                hasSaved = true;
                lastAction = $"Saved spot at {pos.y:0} m";
            }
            GUI.enabled = hasSaved;
            if (GUILayout.Button(hasSaved ? $"Back to saved spot ({saved.y:0} m)" : "Back to saved spot"))
            {
                Teleport(player, saved, "Back at the saved spot");
            }
            GUI.enabled = true;
            GUILayout.EndHorizontal();

            DrawTeammates(player);
            DrawVoteTerminals(player);
            DrawShortcuts(player);

            GUILayout.Space(4);
            GUILayout.Label("Levels on this path (top is highest)");
            List<WorldLoader.LevelInfo> levels = loader.GetCurrentBranch().levelTracker;
            levelScroll = GUILayout.BeginScrollView(levelScroll, GUILayout.Height(200));
            for (int i = levels.Count - 1; i >= 0; i--)
            {
                M_Level level = levels[i]?.GetLevel();
                if (level == null)
                {
                    continue;
                }
                string name = LevelName(level);
                bool here = levels[i] == current;
                GUILayout.BeginHorizontal();
                GUILayout.Label($"{i + 1}. {name}{(here ? "  (you)" : "")}");
                if (GUILayout.Button("Go", GUILayout.Width(50)))
                {
                    Teleport(player, LevelStart(level), "Teleported to " + name);
                }
                GUILayout.EndHorizontal();
            }
            GUILayout.EndScrollView();

            if (lastAction.Length > 0)
            {
                GUILayout.Label(lastAction);
            }
        }

        private static void DrawVoteTerminals(ENT_Player player)
        {
            List<(M_Level level, Vector3 seat)> terminals = World.VoteTerminal.AllPlaced();
            if (terminals.Count == 0)
            {
                return;
            }
            GUILayout.Space(4);
            GUILayout.Label("Vote terminals (placed in loaded levels)");
            foreach ((M_Level level, Vector3 seat) in terminals)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(LevelName(level));
                if (GUILayout.Button("Go", GUILayout.Width(50)))
                {
                    Teleport(player, seat + Vector3.up * (Players.Avatar.ClimberAvatar.FeetDrop + 0.1f), "At the vote terminal in " + LevelName(level));
                }
                GUILayout.EndHorizontal();
            }
        }

        private static void DrawTeammates(ENT_Player player)
        {
            PlayerSync sync = PlayerSync.Instance;
            if (sync == null || sync.Remotes.Count == 0)
            {
                return;
            }
            GUILayout.Space(4);
            GUILayout.Label("Teammates");
            foreach (KeyValuePair<SteamId, RemotePlayer> pair in sync.Remotes)
            {
                RemotePlayer remote = pair.Value;
                if (remote == null || remote.Ghost)
                {
                    continue;
                }
                GUILayout.BeginHorizontal();
                bool dead = remote.Latest.Dead;
                GUILayout.Label($"{remote.DisplayName}{(dead ? " (dead)" : $"  {remote.LocalPosition.y:0} m")}");
                GUI.enabled = !dead;
                if (GUILayout.Button("Go", GUILayout.Width(50)))
                {
                    RemotePlayer who = remote;
                    Teleport(player, remote.LocalPosition + Vector3.up * 0.5f, "Teleported to " + remote.DisplayName,
                        () => who != null ? who.LocalPosition + Vector3.up * 0.5f : player.transform.position);
                }
                GUI.enabled = true;
                GUILayout.EndHorizontal();
            }
        }

        private static void TeleportToLook(ENT_Player player)
        {
            Camera cam = Camera.main;
            if (cam == null)
            {
                return;
            }
            Ray ray = new Ray(cam.transform.position, cam.transform.forward);
            if (!Physics.Raycast(ray, out RaycastHit hit, 500f, ~0, QueryTriggerInteraction.Ignore))
            {
                lastAction = "Nothing within 500 m in that direction";
                return;
            }
            // Step back off the surface so you don't end up inside a wall
            Vector3 target = hit.point + hit.normal * 0.8f;
            if (hit.normal.y > 0.5f)
            {
                target = hit.point + Vector3.up * 1f;
            }
            Teleport(player, target, $"Teleported {Vector3.Distance(player.transform.position, target):0} m");
        }

        private static System.Func<Vector3> pendingTarget;
        private static string pendingWhat;
        private static float pendingUntil;
        private static float pendingNextStep;

        private static void Teleport(ENT_Player player, Vector3 target, string what, System.Func<Vector3> follow = null, bool force = false)
        {
            M_Level top = World.WorldCatchUp.TopLevel();
            if (!force && World.WorldCatchUp.LevelAt(target) == null && top != null && target.y > World.WorldCatchUp.TopOf(top))
            {
                pendingTarget = follow ?? (() => target);
                pendingWhat = what;
                pendingUntil = Time.unscaledTime + 30f;
                pendingNextStep = 0f;
                lastAction = "Building the map up to there...";
                Plugin.Log.LogInfo("[Dev] Building the map on before teleporting: " + what);
                return;
            }
            pendingTarget = null;
            player.Teleport(target);
            player.ResetFallingHeight();
            player.AddIgnoreFallDamageTime(5f);
            Done(what);
        }

        private static void Done(string what)
        {
            lastAction = what;
            Plugin.Log.LogInfo("[Dev] " + what);
            ENT_Player player = ENT_Player.playerObject;
            DEN_DeathFloor goo = DEN_DeathFloor.instance;
            if (moveGoo && player != null && MassIsHere(goo)
                && goo.transform.position.y > player.transform.position.y)
            {
                // Same rule as the game's own level teleport: only a mass that's above you gets pushed down
                goo.Teleport(player.transform.position - Vector3.up * 20f);
            }
        }

        private static bool MassIsHere(DEN_DeathFloor goo)
        {
            if (goo == null || !goo.gameObject.activeInHierarchy || !goo.IsActive())
            {
                return false;
            }
            return Traverse.Create(goo).Field("hasStarted").GetValue<bool>();
        }

        private static Vector3 LevelStart(M_Level level)
        {
            if (level.spawnPosition != null)
            {
                return level.GetSpawnPosition();
            }
            Transform entrance = level.GetLevelEntrance();
            return entrance != null ? entrance.position + Vector3.up * 5f : level.GetSpawnPosition();
        }

        private static string LevelName(M_Level level)
        {
            if (level == null)
            {
                return "unknown level";
            }
            return string.IsNullOrEmpty(level.levelName) ? level.name.Replace("(Clone)", "") : level.levelName;
        }
    }

    internal class DevTools : MonoBehaviour
    {
        internal static bool Open { get; private set; }

        private static readonly string[] Pages = { "Teleport", "Tilesets", "Bots", "Photos", "Place" };
        private int page;
        private Rect window = new Rect(500, 40, 480, 560);
        private Vector2 botScroll;
        private bool lockedCamera;

        private static bool ShortcutPressed()
        {
            bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            return ctrl && shift && Input.GetKeyDown(KeyCode.F9);
        }

        private void Update()
        {
            if (!DevPack.DevMenuEnabled.Value)
            {
                if (Open)
                {
                    SetOpen(false);
                }
                return;
            }
            if (ShortcutPressed())
            {
                SetOpen(!Open);
            }
            DevMenu.Tick();
        }

        private void DrawMainMenuToggle()
        {
            if (CL_GameManager.IsInGame())
            {
                return;
            }
            bool was = DevPack.DevMenuEnabled.Value;
            bool now = GUI.Toggle(new Rect(12, Screen.height - 46, 320, 34), was, " Dev menu (Ctrl + Shift + F9)");
            if (now != was)
            {
                DevPack.DevMenuEnabled.Value = now;
                Plugin.Log.LogInfo("[Dev] Dev menu " + (now ? "enabled" : "disabled") + " from the main menu");
            }
        }

        private void SetOpen(bool value)
        {
            Open = value;
            Plugin.Log.LogInfo("[Dev] Dev menu " + (value ? "opened" : "closed"));
            ENT_Player player = ENT_Player.playerObject;
            if (value)
            {
                if (player != null && CL_GameManager.gMan != null && !CL_GameManager.gMan.isPaused && !player.dead)
                {
                    player.LockCamera();
                    lockedCamera = true;
                }
            }
            else
            {
                if (lockedCamera && player != null)
                {
                    player.UnlockCamera();
                }
                lockedCamera = false;
            }
        }

        private void OnGUI()
        {
            GUISkin previous = GUI.skin;
            if (UI.CrewTheme.Skin != null)
            {
                GUI.skin = UI.CrewTheme.Skin;
            }
            try
            {
                DrawMainMenuToggle();
                if (Open)
                {
                    window = GUILayout.Window(0x8E1D3, window, DrawWindow, "CREW DEV");
                }
            }
            finally
            {
                GUI.skin = previous;
            }
        }

        private void DrawWindow(int id)
        {
            GUILayout.BeginHorizontal();
            page = GUILayout.Toolbar(page, Pages, UI.CrewTheme.Tab ?? GUI.skin.button);
            if (GUILayout.Button("X", UI.CrewTheme.Tab ?? GUI.skin.button, GUILayout.Width(32)))
            {
                SetOpen(false);
            }
            GUILayout.EndHorizontal();
            GUILayout.Space(6);
            if (page == 0)
            {
                DevMenu.DrawTeleportPage();
            }
            else if (page == 1)
            {
                TilesetPicker.Draw();
            }
            else if (page == 3)
            {
                PlacementPhotos.Instance?.Draw();
            }
            else if (page == 4)
            {
                PlacementEditor.Instance?.Draw();
            }
            else
            {
                botScroll = GUILayout.BeginScrollView(botScroll);
                if (Bot.TestBot.Instance != null)
                {
                    Bot.TestBot.Instance.DrawTab();
                }
                GUILayout.EndScrollView();
            }
            GUI.DragWindow();
        }
    }
}
