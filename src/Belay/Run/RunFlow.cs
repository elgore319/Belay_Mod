using System.Collections.Generic;
using Belay.Net;
using Belay.Players;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Belay.Run
{
    /// <summary>
    /// Keeps the lobby in one run: the host's gamemode, settings and a fresh seed go into lobby data, clients load
    /// in on their own; late joiners spectate until a teammate revives them.
    /// </summary>
    public class RunFlow : MonoBehaviour
    {
        /// <summary>A freshly spawned player further than this (meters) from the team joined late.</summary>
        private const float CatchUpDistance = 60f;
        /// <summary>
        /// Catch-up only happens this soon after spawning, so it can't be used as a teleport later. Long enough to
        /// walk a deep run one level per step (45 s only covered about 30 levels).
        /// </summary>
        private const float CatchUpWindow = 180f;
        /// <summary>A player this far (meters) from where they spawned has been playing: not judged as a late join.</summary>
        private const float PlayedOn = 15f;
        /// <summary>A player spawning more than this far (meters) below the highest living teammate joined late.</summary>
        private const float LateJoinHeight = 20f;

        public static RunFlow Instance { get; private set; }

        /// <summary>Run id this client is playing (0 = none).</summary>
        public int LocalRunId { get; private set; }

        /// <summary>Short message for the HUD, e.g. why a button did nothing.</summary>
        public string Notice { get; private set; }

        private float noticeUntil;
        private int pendingRunId;
        private bool wasInGame;
        private float spawnTime;
        /// <summary>When this PC was last seen joining the lobby, and whether the run it follows started after that.</summary>
        private float inLobbySince = -1f;
        private bool pendingFresh, followedFresh;
        private int seenRunId;
        private float runAppearedAt;
        /// <summary>Where this player's run started on this PC (shared space).</summary>
        private Vector3 spawnShared;
        private bool spawnKnown;
        private bool catchingUp;

        /// <summary>This player just spawned into a run and it isn't known yet whether they joined late.</summary>
        public bool CatchingUp => catchingUp;
        private float nextCatchUpStep;
        private bool sizeLogged;

        /// <summary>The local player's real size, to check teammates' bodies against (they're drawn for a 1.5 m capsule).</summary>
        private static void LogPlayerSize()
        {
            ENT_Player player = ENT_Player.playerObject;
            CharacterController cc = player != null ? player.GetComponent<CharacterController>() : null;
            if (player == null || cc == null)
            {
                return;
            }
            float scale = player.transform.lossyScale.y;
            float feet = (cc.height * 0.5f - cc.center.y) * scale;
            float eye = player.cam != null ? player.cam.transform.position.y - player.transform.position.y : float.NaN;
            Plugin.Log.LogInfo($"[Size] player scale {scale:F2}, capsule {cc.height:F2} m (center {cc.center.y:F2}), feet {feet:F2} m below the transform, eye {eye:F2} m above it");
        }

        private void Awake()
        {
            Instance = this;
        }

        private void Start()
        {
            NetSession.Instance.OnLobbyChanged += CheckForNewRun;
            HostProfile.Register(NetSession.Instance);
        }

        public void ShowNotice(string text, float seconds = 4f)
        {
            Notice = text;
            noticeUntil = Time.unscaledTime + seconds;
        }

        private void Update()
        {
            if (Notice != null && Time.unscaledTime > noticeUntil)
            {
                Notice = null;
            }

            NetSession net = NetSession.Instance;
            HostProfile.Tick();
            if (!net.InLobby)
            {
                LocalRunId = 0;
                pendingRunId = 0;
                catchingUp = false;
                inLobbySince = -1f;
                // Run ids start over in every lobby: the next lobby's run 1 isn't this one.
                seenRunId = 0;
                pendingFresh = false;
                followedFresh = false;
                return;
            }
            if (inLobbySince < 0f)
            {
                inLobbySince = Time.unscaledTime;
            }

            // Follow once the host is actually in the run (sending states), so a stale run left in
            // lobby data after the host went back to the menu doesn't pull anyone in alone.
            if (pendingRunId != 0 && !net.IsHost && HostIsPlaying(net))
            {
                if (FollowRun(net.CurrentRun))
                {
                    pendingRunId = 0;
                    // Only straight after the run started: coming back into it later is a late join.
                    followedFresh = pendingFresh && Time.unscaledTime - runAppearedAt < 60f;
                }
            }

            bool inGame = WorldSpace.Ready;
            if (inGame && !wasInGame)
            {
                spawnTime = Time.unscaledTime;
                spawnKnown = false;
                catchingUp = !net.IsHost;
                sizeLogged = false;
            }
            if (inGame && !sizeLogged && Time.unscaledTime - spawnTime > 3f)
            {
                sizeLogged = true;
                LogPlayerSize();
            }
            wasInGame = inGame;

            if (inGame && catchingUp)
            {
                CatchUpToHost();
            }
        }

        private static bool HostIsPlaying(NetSession net)
        {
            return PlayerSync.Instance.Remotes.TryGetValue(net.HostId, out RemotePlayer host)
                && host != null && Time.unscaledTime - host.LastReceived < 2f;
        }

        // ---------------------------------------------------------------- Host side

        /// <summary>Called when the host picks a gamemode from the menu. Publishes the run before the scene loads.</summary>
        public void HostStartingRun(M_Gamemode mode)
        {
            var settings = new List<string>();
            if (mode.gamemodeSettings != null)
            {
                foreach (GamemodeSetting setting in mode.gamemodeSettings)
                {
                    if (setting != null && mode.HasActiveSetting(setting.id))
                    {
                        settings.Add(setting.id);
                    }
                }
            }
            string daily = Patches.DailySync.HostCode(mode);
            if (daily != null)
            {
                settings.Add(daily);
            }
            string profile = HostProfile.CaptureTeam(mode);
            RunInfo run = NetSession.Instance.StartRun(mode.gamemodeName, settings);
            NetSession.Instance.SetLobbyData(HostProfile.LobbyKey, profile);
            HostProfile.Load(profile, run.RunId);
            LocalRunId = run.RunId;
            Plugin.Log.LogInfo($"Starting run {run.RunId}: {run.Gamemode} [{string.Join(",", run.Settings)}] seed {run.Seed}");
        }

        // ---------------------------------------------------------------- Client side

        private void CheckForNewRun()
        {
            NetSession net = NetSession.Instance;
            if (!net.InLobby || net.IsHost)
            {
                return;
            }
            RunInfo run = net.CurrentRun;
            if (run.IsValid && run.RunId != LocalRunId)
            {
                // Defer to Update: this fires inside a Steam callback.
                pendingRunId = run.RunId;
                // A run that starts while we're already sitting in the lobby is one we start with the team, not
                // one we join late (a slow load there shouldn't put us in spectator).
                if (run.RunId != seenRunId)
                {
                    seenRunId = run.RunId;
                    runAppearedAt = Time.unscaledTime;
                    pendingFresh = inLobbySince >= 0f && Time.unscaledTime - inLobbySince > 5f;
                }
            }
        }

        /// <summary>Loads into the host's run. False to try again next frame (the game isn't ready yet).</summary>
        private bool FollowRun(RunInfo run)
        {
            if (!run.IsValid)
            {
                return true;
            }
            M_Gamemode mode;
            try
            {
                mode = CL_AssetManager.GetGamemodeAsset(run.Gamemode);
            }
            catch (System.NullReferenceException)
            {
                // The game's asset databases aren't loaded yet (a teammate who just started the game and joined
                // straight into a run): try again next frame instead of throwing every frame.
                return false;
            }
            if (mode == null)
            {
                ShowNotice("Can't follow the host: gamemode '" + run.Gamemode + "' not found", 8f);
                Plugin.Log.LogWarning("Gamemode not found: " + run.Gamemode);
                LocalRunId = run.RunId;
                return true;
            }

            ApplySettings(mode, run.Settings);
            CL_GameManager.gamemode = mode;
            if (CL_GameManager.gMan != null)
            {
                Traverse.Create(CL_GameManager.gMan).Field("baseGamemode").SetValue(mode);
            }
            CL_SaveManager.loadSessionSaveOnLoad = false;
            CL_SaveManager.isSavedRun = false;
            HostProfile.Load(NetSession.Instance.GetLobbyData(HostProfile.LobbyKey), run.RunId);
            LocalRunId = run.RunId;
            Plugin.Log.LogInfo($"Following host into run {run.RunId}: {run.Gamemode} seed {run.Seed}");
            SceneManager.LoadScene(mode.gamemodeScene);
            return true;
        }

        /// <summary>Match the host's gamemode options (hard mode etc.), which the game keeps in the save file.</summary>
        private static void ApplySettings(M_Gamemode mode, List<string> active)
        {
            if (mode.gamemodeSettings == null || StatManager.saveData == null)
            {
                return;
            }
            StatManager.saveData.SetupGamemode(mode.gamemodeName);
            foreach (GamemodeSetting setting in mode.gamemodeSettings)
            {
                if (setting != null)
                {
                    StatManager.saveData.SetSetting(mode.gamemodeName, setting.id, active.Contains(setting.id));
                }
            }
        }

        /// <summary>
        /// Decides, once per spawn, whether this player joined a run already underway. A late joiner would spawn at
        /// the bottom of the tower, under the mass, so they go straight to spectating and wait for a teammate to
        /// revive them, like anyone who died. Someone spawning with the team (a fresh run) is only nudged next to
        /// the host if they ended up a little apart.
        /// </summary>
        private void CatchUpToHost()
        {
            if (Time.unscaledTime - spawnTime > CatchUpWindow)
            {
                catchingUp = false;
                return;
            }
            if (Time.unscaledTime < nextCatchUpStep || !WorldLoader.isLoaded || WorldLoader.instance == null)
            {
                return;
            }
            nextCatchUpStep = Time.unscaledTime + 0.25f;
            ENT_Player player = ENT_Player.playerObject;
            if (player == null || World.MapSync.LocalInChamber)
            {
                return;
            }
            if (!spawnKnown)
            {
                spawnShared = WorldSpace.ToShared(player.transform.position);
                spawnKnown = true;
            }

            // Anyone alive on the main climb tells us where the run is. Wait for their state to arrive.
            RemotePlayer ahead = null;
            foreach (RemotePlayer remote in PlayerSync.Instance.Remotes.Values)
            {
                if (remote == null || remote.Latest.Dead || Time.unscaledTime - remote.LastReceived > 2f
                    || !World.MapSync.SameMap(remote.SteamId))
                {
                    continue;
                }
                if (ahead == null || remote.LocalPosition.y > ahead.LocalPosition.y)
                {
                    ahead = remote;
                }
            }
            if (ahead == null)
            {
                return;
            }
            catchingUp = false;
            if ((WorldSpace.ToShared(player.transform.position) - spawnShared).sqrMagnitude > PlayedOn * PlayedOn)
            {
                // Nobody was heard for a while after this player spawned, and they've climbed on since: where
                // they are now is their own doing, not a late join. No teleport, no spectating.
                return;
            }

            Vector3 theirs = ahead.LocalPosition;
            float above = theirs.y - player.transform.position.y;
            if (!followedFresh && (above > LateJoinHeight || Vector3.Distance(theirs, player.transform.position) > CatchUpDistance))
            {
                Plugin.Log.LogInfo($"Joined mid-run ({above:F0} m below {ahead.DisplayName}); spectating until revived");
                player.Kill(Revive.ReviveSystem.LateJoinDeath);
                return;
            }
            if (above > 8f)
            {
                player.AddIgnoreFallDamageTime(2f);
                player.Teleport(theirs + Vector3.up * 0.5f);
                player.ResetFallingHeight();
                ShowNotice("Caught up to " + ahead.DisplayName);
            }
        }
    }

    [HarmonyPatch]
    internal static class RunFlowPatches
    {
        private static bool InLobby => NetSession.Instance != null && NetSession.Instance.InLobby;
        private static bool IsHost => InLobby && NetSession.Instance.IsHost;

        /// <summary>Host: publish the run. Client: only the host starts runs.</summary>
        [HarmonyPatch(typeof(UI_GamemodeScreen), nameof(UI_GamemodeScreen.LoadGamemode))]
        [HarmonyPrefix]
        private static bool LoadGamemode(UI_GamemodeScreen __instance)
        {
            if (!InLobby)
            {
                return true;
            }
            if (!IsHost)
            {
                RunFlow.Instance.ShowNotice("Only the host can start a run. You'll join automatically.");
                return false;
            }
            CL_SaveManager.loadSessionSaveOnLoad = false;
            var mode = Traverse.Create(__instance).Field("baseGamemode").GetValue<M_Gamemode>();
            if (mode != null)
            {
                RunFlow.Instance.HostStartingRun(mode);
            }
            return true;
        }

        /// <summary>Saved runs are single-player state; in a lobby "Continue" starts a fresh shared run.</summary>
        [HarmonyPatch(typeof(UI_GamemodeScreen), nameof(UI_GamemodeScreen.LoadGamemodeSave))]
        [HarmonyPrefix]
        private static bool LoadGamemodeSave(UI_GamemodeScreen __instance)
        {
            if (!InLobby)
            {
                return true;
            }
            if (IsHost)
            {
                RunFlow.Instance.ShowNotice("Saves can't be continued in a lobby. Starting a new run.");
                __instance.LoadGamemode();
            }
            else
            {
                RunFlow.Instance.ShowNotice("Only the host can start a run. You'll join automatically.");
            }
            return false;
        }

        /// <summary>Host restarting gives the whole lobby a new tower.</summary>
        [HarmonyPatch(typeof(CL_GameManager), nameof(CL_GameManager.RestartScene))]
        [HarmonyPrefix]
        private static void RestartScene()
        {
            if (IsHost && CL_GameManager.gamemode != null)
            {
                RunFlow.Instance.HostStartingRun(CL_GameManager.GetBaseGamemode() ?? CL_GameManager.gamemode);
            }
        }
    }
}
