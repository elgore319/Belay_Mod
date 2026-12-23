using System.Collections.Generic;
using System.Globalization;
using Crew.Net;
using Crew.Players;
using HarmonyLib;
using Steamworks;
using UnityEngine;

namespace Crew.Revive
{
    public class ReviveSystem : MonoBehaviour
    {
        public const int DefaultCost = 4;
        public const int MaxCost = 50;
        private const float RunOverDelay = 3f;
        // A client ends the run itself if everyone has looked dead this long and the host's word never came
        private const float ClientRunOverDelay = 12f;
        // How long after ending the run we wait to see the game-over screen start before forcing it
        private const float GameOverCheckDelay = 4f;

        public static ReviveSystem Instance { get; private set; }

        // Lets the game's own death/game-over sequence run
        internal static bool AllowGameOver;

        // Lets the game's own death call run its disk revive
        internal static bool AllowTeamReload;

        private const float TeamReloadLimit = 30f;
        private float teamReloadAt = -1f;

        private CL_GameManager runManager;

        public bool Spectating { get; private set; }

        public const string LateJoinDeath = "latejoin";
        public string Prompt { get; private set; }

        private string promptHead, promptName;
        private KeyCode promptKey;

        private void SetPrompt(string head, string name)
        {
            KeyCode key = Plugin.SpectateNextKey.Value;
            if (Prompt != null && ReferenceEquals(head, promptHead) && name == promptName && key == promptKey)
            {
                return;
            }
            promptHead = head;
            promptName = name;
            promptKey = key;
            Prompt = name == null ? head + key + "] next player" : head + name + ".  [" + key + "] next player";
        }

        private string lastDeathType = "";
        private int spectateIndex;
        private float allDeadSince = -1f;
        private bool runOver;
        private float gameOverCheckAt = -1f;
        private bool forcedGameOver;
        private readonly Dictionary<SteamId, float> recentRevives = new Dictionary<SteamId, float>();

        public int Cost
        {
            get
            {
                string raw = NetSession.Instance.GetLobbyData(NetSession.KeyReviveCost);
                return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int cost)
                    ? Mathf.Clamp(cost, 0, MaxCost)
                    : DefaultCost;
            }
        }

        private void Awake()
        {
            Instance = this;
        }

        private void Start()
        {
            NetSession net = NetSession.Instance;
            net.On(PacketType.ReviveRequest, HandleReviveRequest);
            net.On(PacketType.Revived, HandleRevived);
            Run.WinSync.Listen();
            TeamDiskSave.Listen();
            net.On(PacketType.RunOver, (origin, r) =>
            {
                if (origin == NetSession.Instance.HostId)
                {
                    EndRun();
                }
            });
            net.On(PacketType.TeamDiskReload, (origin, r) =>
            {
                string id = r.ReadString();
                if (origin == NetSession.Instance.HostId)
                {
                    StartTeamReload(id);
                }
            });
        }

        private static bool Active => NetSession.Instance.InLobby && WorldSpace.Ready;

        private void Update()
        {
            Prompt = null;
            if (CL_GameManager.gMan != runManager)
            {
                // A new run
                runManager = CL_GameManager.gMan;
                ResetRun();
                TeamDiskSave.NewRun();
            }
            if (!Active && runOver && gameOverCheckAt >= 0f && NetSession.Instance.InLobby)
            {
                CheckGameOverStarted();
                return;
            }
            if (!Active)
            {
                ResetRun();
                return;
            }
            ENT_Player player = ENT_Player.playerObject;
            if (Spectating && player != null && !player.dead)
            {
                Spectating = false;
            }

            if (Spectating)
            {
                if (Input.GetKeyDown(Plugin.SpectateNextKey.Value))
                {
                    spectateIndex++;
                }
                SetPrompt("You died. A teammate can revive you at a terminal, or by using a totem.  [", null);
            }

            if (player != null && player.dead && !Spectating && !runOver && teamReloadAt < 0f && !pendingRevive)
            {
                // Dead but not spectating: show the spectator again instead of leaving the player stuck on their body
                Spectating = true;
            }
            if (NetSession.Instance.IsHost && recentRevives.Count > 0)
            {
                PruneRecentRevives();
            }
            if (landingSince.Count > 0)
            {
                List<SteamId> down = DeadMembers();
                foreach (SteamId id in new List<SteamId>(landingSince.Keys))
                {
                    if (!down.Contains(id)) landingSince.Remove(id);
                }
            }

            if (pendingRevive && Time.unscaledTime >= nextPendingTry)
            {
                nextPendingTry = Time.unscaledTime + 0.5f;
                TryFinishRevive();
            }

            CheckRunOver();
            CheckGameOverStarted();
        }

        private void PruneRecentRevives()
        {
            List<SteamId> dead = DeadMembers();
            List<SteamId> done = null;
            foreach (KeyValuePair<SteamId, float> pair in recentRevives)
            {
                if (!dead.Contains(pair.Key) || Time.unscaledTime - pair.Value >= RecentReviveWindow)
                {
                    (done ??= new List<SteamId>()).Add(pair.Key);
                }
            }
            if (done != null)
            {
                foreach (SteamId id in done)
                {
                    recentRevives.Remove(id);
                }
            }
        }

        private void ResetRun()
        {
            pendingRevive = false;
            Spectating = false;
            runOver = false;
            allDeadSince = -1f;
            gameOverCheckAt = -1f;
            forcedGameOver = false;
            teamReloadAt = -1f;
        }

        private Vector3 spectateEye;
        private Quaternion spectateLook;
        private bool spectateEyeValid;
        private Vector3 spectatePivot;
        private RemotePlayer orbitTarget;
        private float orbitYaw;
        private float orbitPitch;
        private const float OrbitDistance = 3.2f;
        private const float MinOrbitDistance = 1f;
        private const float MaxOrbitDistance = 10f;
        private float orbitZoom = OrbitDistance;
        private float orbitDistance = OrbitDistance;
        private float nextLevelSync;

        private void OnEnable()
        {
            Camera.onPreCull += PlaceSpectateCamera;
            Camera.onPostRender += RestoreSpectateCamera;
        }

        private void OnDisable()
        {
            Camera.onPreCull -= PlaceSpectateCamera;
            Camera.onPostRender -= RestoreSpectateCamera;
        }

        private Camera movedCamera;
        private Vector3 movedLocalPos;
        private Quaternion movedLocalRot;

        // Put the camera back where the game had it, so nothing else sees our move
        private void RestoreSpectateCamera(Camera camera)
        {
            if (camera != null && camera == movedCamera)
            {
                camera.transform.localPosition = movedLocalPos;
                camera.transform.localRotation = movedLocalRot;
                movedCamera = null;
            }
        }

        private RemotePlayer SpectateTarget()
        {
            List<RemotePlayer> alive = LivingRemotes();
            return alive.Count == 0 ? null : alive[Mathf.Abs(spectateIndex) % alive.Count];
        }

        private void LateUpdate()
        {
            if (!Active || !Spectating)
            {
                spectateEyeValid = false;
                return;
            }
            RemotePlayer target = SpectateTarget();
            if (target == null)
            {
                return;
            }
            if (!spectateEyeValid || target != orbitTarget)
            {
                orbitTarget = target;
                orbitYaw = target.Latest.Yaw;
                orbitPitch = 15f;
            }
            // Keep the cursor locked while dead, or the camera gets stuck
            bool canLook = SpectateInputFree();
            if (canLook && (Cursor.lockState != CursorLockMode.Locked || CL_GameManager.showCursor))
            {
                // The game's unpause skips re-locking the cursor for dead players
                Cursor.lockState = CursorLockMode.Locked;
                CL_GameManager.showCursor = false;
                Cursor.visible = false;
            }
            if (canLook)
            {
                float scroll = Input.mouseScrollDelta.y;
                if (Mathf.Abs(scroll) > 0.01f)
                {
                    orbitZoom = Mathf.Clamp(orbitZoom * Mathf.Pow(0.87f, scroll), MinOrbitDistance, MaxOrbitDistance);
                }
                Vector2 lookInput = InputManager.GetLookVector();
                float pitchInput = -lookInput.y;
                if (SettingsManager.settings.invertY)
                {
                    pitchInput = -pitchInput;
                }
                orbitYaw = Mathf.Repeat(orbitYaw + lookInput.x, 360f);
                orbitPitch = Mathf.Clamp(orbitPitch + pitchInput, -80f, 80f);
            }

            // Smooth the teammate's position every rendered frame, independent of network and physics rates
            float dt = Mathf.Max(Time.unscaledDeltaTime, 0.0001f);
            Vector3 pivot = target.LocalPosition + Vector3.up * 1.4f;
            if (!spectateEyeValid || (spectatePivot - pivot).sqrMagnitude > 400f)
            {
                spectatePivot = pivot;
            }
            else
            {
                spectatePivot = Vector3.Lerp(spectatePivot, pivot, 1f - Mathf.Exp(-12f * dt));
            }
            Quaternion look = Quaternion.Euler(orbitPitch, orbitYaw, 0f);
            Vector3 back = look * Vector3.back;
            // Keep the camera on our side of walls and floors
            float wanted = orbitZoom;
            if (WorldProbe.CastCamera(spectatePivot, back, orbitZoom + 0.3f, out RaycastHit hit))
            {
                wanted = Mathf.Clamp(hit.distance - 0.3f, 0.35f, orbitZoom);
            }
            if (!spectateEyeValid || wanted < orbitDistance)
            {
                orbitDistance = wanted;
            }
            else
            {
                orbitDistance = Mathf.Lerp(orbitDistance, wanted, 1f - Mathf.Exp(-6f * dt));
            }
            float distance = orbitDistance;
            spectateEye = spectatePivot + back * distance;
            spectateLook = look;
            spectateEyeValid = true;

            ENT_Player player = ENT_Player.playerObject;
            player.transform.position = spectateEye;
            player.transform.rotation = Quaternion.Euler(0f, orbitYaw, 0f);
            player.ResetCameraInterpolation();
            if (Time.unscaledTime >= nextLevelSync)
            {
                nextLevelSync = Time.unscaledTime + 1f;
                // Watch them in their map: into the shop or an artifact room with them, or back out to the main map
                World.MapSync.Follow(target.SteamId);
                if (!World.MapSync.InChamber(target.SteamId))
                {
                    EnsureLevelAt(target.LocalPosition);
                }
            }
            SetPrompt("Spectating ", target.DisplayName);
        }

        private void PlaceSpectateCamera(Camera camera)
        {
            if (!spectateEyeValid || !Spectating || !Active)
            {
                return;
            }
            ENT_Player player = ENT_Player.playerObject;
            if (player == null || camera == null || (camera != player.cam && camera != Camera.main))
            {
                return;
            }
            if (movedCamera == null)
            {
                movedCamera = camera;
                movedLocalPos = camera.transform.localPosition;
                movedLocalRot = camera.transform.localRotation;
            }
            camera.transform.SetPositionAndRotation(spectateEye, spectateLook);
        }

        private bool SpectateInputFree()
        {
            return Application.isFocused
                && !runOver
                && Time.timeScale > 0f
                && !World.CoopPause.InPauseMenu
                && !UI.CrewMenu.CapturingInput
                && !Net.DevHooks.DevMenuOpen
                && !OS_Manager.inUse
                && !CommandConsole.IsConsoleVisible();
        }

        private const float RunOverSilence = 60f;

        private static List<RemotePlayer> LivingRemotes() => LivingRemotes(RemotePlayer.PresenceTimeout);

        private static List<RemotePlayer> LivingRemotes(float silence)
        {
            var alive = new List<RemotePlayer>();
            foreach (SteamId id in NetSession.Instance.MemberOrder())
            {
                if (PlayerSync.Instance.Remotes.TryGetValue(id, out RemotePlayer remote) && remote != null
                    && !remote.Latest.Dead && Time.unscaledTime - remote.LastReceived <= silence)
                {
                    alive.Add(remote);
                }
            }
            return alive;
        }

        private static List<SteamId> DeadMembers()
        {
            var dead = new List<SteamId>();
            foreach (SteamId id in NetSession.Instance.MemberOrder())
            {
                if (id == NetSession.LocalId)
                {
                    if (ENT_Player.playerObject != null && ENT_Player.playerObject.dead)
                    {
                        dead.Add(id);
                    }
                }
                else if (PlayerSync.Instance.Remotes.TryGetValue(id, out RemotePlayer remote) && remote != null && remote.Latest.Dead)
                {
                    dead.Add(id);
                }
            }
            return dead;
        }

        // Called instead of the game-over sequence when the local player dies in a lobby
        internal void OnLocalDeath(string type)
        {
            lastDeathType = type;
            Spectating = true;
            spectateIndex = 0;
            Plugin.Log.LogInfo("Died (" + type + "), spectating");
        }

        private void CheckRunOver()
        {
            if (runOver)
            {
                return;
            }
            ENT_Player player = ENT_Player.playerObject;
            if (teamReloadAt >= 0f)
            {
                bool reloadDone = player != null && !player.dead && !CL_GameManager.gMan.IsReviving();
                if (!reloadDone && Time.unscaledTime - teamReloadAt < TeamReloadLimit)
                {
                    allDeadSince = -1f;
                    return;
                }
                teamReloadAt = -1f;
            }
            bool everyoneDead = player != null && player.dead && LivingRemotes(RunOverSilence).Count == 0;
            if (!everyoneDead)
            {
                allDeadSince = -1f;
                return;
            }
            if (allDeadSince < 0f)
            {
                allDeadSince = Time.unscaledTime;
                Plugin.Log.LogInfo("Everyone is down, the run ends soon");
                return;
            }
            float waited = Time.unscaledTime - allDeadSince;
            if (NetSession.Instance.IsHost)
            {
                if (waited > RunOverDelay)
                {
                    if (TeamDiskSave.Available(out string saveId))
                    {
                        // The team would have had its game over: everyone comes back from the disk save
                        NetSession.Instance.Send(PacketType.TeamDiskReload, w => w.Write(saveId));
                        StartTeamReload(saveId);
                    }
                    else
                    {
                        NetSession.Instance.Send(PacketType.RunOver, null);
                        EndRun();
                    }
                }
            }
            else if (waited > ClientRunOverDelay)
            {
                if (TeamDiskSave.Available(out string saveId))
                {
                    Plugin.Log.LogWarning("Everyone has been down for a while and the host didn't bring the team back; using the disk save here");
                    StartTeamReload(saveId);
                }
                else
                {
                    Plugin.Log.LogWarning("Everyone has been down for a while and the host didn't end the run; ending it here");
                    EndRun();
                }
            }
        }

        // Starts the game-over screen if the game's death call bailed early
        private void CheckGameOverStarted()
        {
            if (!runOver || gameOverCheckAt < 0f || Time.unscaledTime < gameOverCheckAt)
            {
                return;
            }
            if (ScoreScreenShowing())
            {
                gameOverCheckAt = -1f;
                return;
            }
            CL_GameManager gMan = CL_GameManager.gMan;
            if (gMan == null)
            {
                gameOverCheckAt = -1f;
                return;
            }
            if (!CL_GameManager.runHasEnded && !forcedGameOver)
            {
                // The game's own death call returned early: start the end sequence directly and check again shortly
                forcedGameOver = true;
                gameOverCheckAt = Time.unscaledTime + GameOverCheckDelay;
                Plugin.Log.LogWarning("The game-over screen didn't start after the run ended; starting it directly");
                try
                {
                    var sequence = AccessTools.Method(typeof(CL_GameManager), "EndGameSequence");
                    gMan.StartCoroutine((System.Collections.IEnumerator)sequence.Invoke(gMan, new object[] { false }));
                }
                catch (System.Exception e)
                {
                    Plugin.Log.LogWarning("Couldn't start the game-over screen: " + e.Message);
                }
                return;
            }
            gameOverCheckAt = -1f;
            Plugin.Log.LogWarning("The game-over sequence stalled before the score screen; showing it directly");
            StatManager stats = Traverse.Create(gMan).Field("statManager").GetValue<StatManager>();
            Try("pause", () => gMan.isPaused = true);
            Try("fade", () => gMan.uiMan.SetFadeTarget(1f));
            Try("score screen", () => stats.ShowScoreScreen(false));
            Try("cursor", () =>
            {
                Cursor.lockState = CursorLockMode.None;
                CL_GameManager.showCursor = true;
            });
        }

        private static void Try(string what, System.Action step)
        {
            try
            {
                step();
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning($"Game-over screen ({what}) failed: {e.Message}");
            }
        }

        private static bool ScoreScreenShowing()
        {
            try
            {
                CL_GameManager gMan = CL_GameManager.gMan;
                StatManager stats = gMan != null ? Traverse.Create(gMan).Field("statManager").GetValue<StatManager>() : null;
                if (stats == null)
                {
                    return false;
                }
                foreach (string field in new[] { "loseScreen", "winScreen" })
                {
                    Component screen = Traverse.Create(stats).Field(field).GetValue<Component>();
                    if (screen != null && screen.gameObject.activeInHierarchy)
                    {
                        return true;
                    }
                }
            }
            catch (System.Exception)
            {
            }
            return false;
        }

        internal void OnRunWon()
        {
            runOver = true;
            Spectating = false;
            gameOverCheckAt = -1f;
        }

        // Whole team down with a disk save: every PC runs the game's disk revive when the host says so
        private void StartTeamReload(string id)
        {
            if (runOver || teamReloadAt >= 0f)
            {
                return;
            }
            World.ItemSync.Instance?.ForgetTakenAway();
            if (!TeamDiskSave.Prepare(id))
            {
                Plugin.Log.LogWarning("The team is coming back from a disk save this PC doesn't have; ending the run here");
                EndRun();
                return;
            }
            teamReloadAt = Time.unscaledTime;
            allDeadSince = -1f;
            pendingRevive = false;
            Spectating = false;
            Plugin.Log.LogInfo("Everyone is down: the team comes back from the disk save at " + id);
            AllowTeamReload = true;
            try
            {
                // Die does nothing if the game already thinks you're dead, so clear that first
                Traverse.Create(typeof(CL_GameManager)).Field("dead").SetValue(false);
                CL_GameManager.gMan.Die(string.IsNullOrEmpty(lastDeathType) ? "basic" : lastDeathType);
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("Coming back from the disk save failed: " + e.Message);
            }
            finally
            {
                AllowTeamReload = false;
            }
        }

        private void EndRun()
        {
            if (runOver)
            {
                return;
            }
            runOver = true;
            Spectating = false;
            gameOverCheckAt = Time.unscaledTime + GameOverCheckDelay;
            Plugin.Log.LogInfo("Everyone is dead: ending the run");
            AllowGameOver = true;
            try
            {
                // Die does nothing if the game already thinks you're dead, so clear that first
                Traverse.Create(typeof(CL_GameManager)).Field("dead").SetValue(false);
                CL_GameManager.gMan.Die(string.IsNullOrEmpty(lastDeathType) ? "basic" : lastDeathType);
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("Ending the run failed: " + e.Message);
            }
            finally
            {
                AllowGameOver = false;
            }
        }

        private static void RequestRevive(SteamId target, Vector3 localSpawn, bool free, float podYaw = float.NaN)
        {
            Vector3 spawn = WorldSpace.ToShared(localSpawn);
            if (NetSession.Instance.IsHost)
            {
                Instance.HostApproveRevive(target, NetSession.LocalId, spawn, free, podYaw);
            }
            else
            {
                NetSession.Instance.Send(PacketType.ReviveRequest, w =>
                {
                    w.Write(target.Value);
                    w.WriteVector(spawn);
                    w.Write(free);
                    w.Write(podYaw);
                });
            }
        }

        private static Vector3 SpotBehindLocalPlayer()
        {
            ENT_Player player = ENT_Player.playerObject;
            Vector3 back = Vector3.ProjectOnPlane(-player.transform.forward, Vector3.up);
            if (back.sqrMagnitude < 0.001f)
            {
                back = Vector3.back;
            }
            return player.transform.position + back.normalized * 1.2f + Vector3.up * 0.3f;
        }

        internal static bool FirstDeadTeammate(out SteamId target)
        {
            List<SteamId> dead = DeadMembers();
            dead.Remove(NetSession.LocalId);
            // Not someone already revived who's still waiting for their ground: the host would refuse it and the totem would be used up for nothing
            if (Instance != null)
            {
                dead.RemoveAll(id => Instance.landingSince.TryGetValue(id, out float at) && Time.unscaledTime - at < RecentReviveWindow);
            }
            target = dead.Count > 0 ? dead[0] : default;
            return dead.Count > 0;
        }

        internal static bool HeldTotemRevive()
        {
            ENT_Player player = ENT_Player.playerObject;
            if (!Active || Instance == null || player == null || player.dead || !FirstDeadTeammate(out SteamId target))
            {
                return false;
            }
            RequestRevive(target, SpotBehindLocalPlayer(), true);
            Plugin.Log.LogInfo("Totem revive requested for " + NetSession.NameOf(target));
            return true;
        }

        internal static bool BotRevive(SteamId bot, SteamId target, Vector3 localSpawn)
        {
            if (!Active || Instance == null || !NetSession.Instance.IsHost || !DeadMembers().Contains(target))
            {
                return false;
            }
            if (Instance.recentRevives.TryGetValue(target, out float at) && Time.unscaledTime - at < RecentReviveWindow)
            {
                return false;
            }
            Instance.HostApproveRevive(target, bot, WorldSpace.ToShared(localSpawn), true);
            return true;
        }

        internal static bool TerminalsAreReviveStations => Active && Instance != null;

        internal static string TerminalStatus()
        {
            int cost = Instance.Cost;
            int wallet = CL_GameManager.GetRoaches();
            if (!FirstDeadTeammate(out SteamId target))
            {
                return $"REVIVE | EVERYONE IS ALIVE | COST {cost} ROACHES";
            }
            return $"REVIVE | {NetSession.NameOf(target).ToUpperInvariant()} IS DOWN | COST {cost} | YOU HAVE {wallet}";
        }

        internal static string TerminalRevive(OS_Manager os = null)
        {
            ENT_Player player = ENT_Player.playerObject;
            if (player == null || player.dead)
            {
                return "You can't revive anyone while you're dead.";
            }
            if (!FirstDeadTeammate(out SteamId target))
            {
                return "Everyone is alive. Nobody to revive.";
            }
            int cost = Instance.Cost;
            int wallet = CL_GameManager.GetRoaches();
            if (wallet < cost)
            {
                return $"Reviving {NetSession.NameOf(target)} costs {cost} roaches. You have {wallet}.";
            }
            // Bring them back in the room's biochamber, or else just behind the player at the terminal
            if (BioChambers.SpotFor(os, out Vector3 chamber, out float podYaw))
            {
                RequestRevive(target, chamber, false, podYaw);
            }
            else
            {
                RequestRevive(target, SpotBehindLocalPlayer(), false);
            }
            Plugin.Log.LogInfo("Terminal revive requested for " + NetSession.NameOf(target));
            return $"Reviving {NetSession.NameOf(target)} for {cost} roaches.";
        }

        private void HandleReviveRequest(SteamId origin, System.IO.BinaryReader reader)
        {
            SteamId target = reader.ReadUInt64();
            Vector3 spawn = reader.ReadVector();
            bool free = reader.ReadBoolean();
            float podYaw = ReadPodYaw(reader);
            if (NetSession.Instance.IsHost)
            {
                HostApproveRevive(target, origin, spawn, free, podYaw);
            }
        }

        // Which way the reviver's biochamber faces (NaN: no chamber). Trails the packet, so older builds skip it.
        private static float ReadPodYaw(System.IO.BinaryReader reader)
        {
            System.IO.Stream stream = reader.BaseStream;
            return stream.CanSeek && stream.Length - stream.Position >= 4 ? reader.ReadSingle() : float.NaN;
        }

        private void HostApproveRevive(SteamId target, SteamId reviver, Vector3 sharedSpawn, bool free, float podYaw = float.NaN)
        {
            if (!Active || target == reviver)
            {
                return;
            }
            if (!DeadMembers().Contains(target))
            {
                recentRevives.Remove(target);
                return;
            }
            if (recentRevives.TryGetValue(target, out float at) && Time.unscaledTime - at < RecentReviveWindow)
            {
                return;
            }
            recentRevives[target] = Time.unscaledTime;
            NetSession.Instance.Send(PacketType.Revived, w =>
            {
                w.Write(target.Value);
                w.Write(reviver.Value);
                w.WriteVector(sharedSpawn);
                w.Write(free);
                w.Write(podYaw);
            });
            ApplyRevive(target, reviver, sharedSpawn, free, podYaw);
        }

        private void HandleRevived(SteamId origin, System.IO.BinaryReader reader)
        {
            SteamId target = reader.ReadUInt64();
            SteamId reviver = reader.ReadUInt64();
            Vector3 spawn = reader.ReadVector();
            bool free = reader.ReadBoolean();
            float podYaw = ReadPodYaw(reader);
            if (origin == NetSession.Instance.HostId)
            {
                ApplyRevive(target, reviver, spawn, free, podYaw);
            }
        }

        public static event System.Action<SteamId, SteamId, Vector3> Revived;

        private readonly Dictionary<SteamId, float> landingSince = new Dictionary<SteamId, float>();

        private void ApplyRevive(SteamId target, SteamId reviver, Vector3 sharedSpawn, bool free, float podYaw = float.NaN)
        {
            landingSince[target] = Time.unscaledTime;
            Revived?.Invoke(target, reviver, sharedSpawn);
            bool totem = free && !NetSession.Instance.IsLocalBot(reviver);
            // Match the reviver's chamber so the teammate isn't regrown in thin air
            BioChamberMarker chamber = null;
            if (!free && WorldSpace.Ready)
            {
                Vector3 local = WorldSpace.ToLocal(sharedSpawn);
                chamber = float.IsNaN(podYaw) ? BioChambers.At(local) : BioChambers.Adopt(local, podYaw);
            }
            if (totem || chamber != null)
            {
                TotemRevive.Mark(target);
            }
            if (chamber != null && target != NetSession.LocalId)
            {
                BioChambers.Play(chamber);
            }
            if (reviver == NetSession.LocalId)
            {
                if (!free)
                {
                    CL_GameManager.AddRoaches(-Mathf.Min(Cost, CL_GameManager.GetRoaches()));
                }
                RunFlowNotice("Revived " + NetSession.NameOf(target) + (free ? " with a totem" : ""));
            }
            if (target != NetSession.LocalId || !WorldSpace.Ready)
            {
                return;
            }
            pendingRevive = true;
            pendingSpawn = sharedSpawn;
            pendingReviver = reviver;
            pendingTotem = totem || chamber != null;
            pendingSince = Time.unscaledTime;
            TryFinishRevive();
        }

        private bool pendingRevive;
        private Vector3 pendingSpawn;
        private SteamId pendingReviver;
        private bool pendingTotem;
        private float pendingSince;
        private float nextPendingTry;

        private const float ReviveWaitLimit = 45f;

        // A revived teammate can stay down for up to ReviveWaitLimit while their ground builds; a second revive in that time would charge another reviver for nothing
        private const float RecentReviveWindow = ReviveWaitLimit + 5f;

        private void TryFinishRevive()
        {
            if (!pendingRevive || !WorldSpace.Ready)
            {
                return;
            }
            ENT_Player player = ENT_Player.playerObject;
            if (player == null)
            {
                return;
            }
            if (!player.dead)
            {
                pendingRevive = false;
                return;
            }
            bool waitedTooLong = Time.unscaledTime - pendingSince > ReviveWaitLimit;
            // Revive into the reviver's map
            bool theirRoom = World.MapSync.InChamber(pendingReviver);
            if (!World.MapSync.Follow(pendingReviver) && !waitedTooLong)
            {
                return;
            }
            bool inRoom = theirRoom && World.MapSync.LocalInChamber;
            Vector3 spot = inRoom ? World.MapSync.FromTheirChamber(pendingReviver, pendingSpawn) : WorldSpace.ToLocal(pendingSpawn);
            bool ready = inRoom ? GroundUnder(spot) : GroundReady(spot);
            if (!ready && !waitedTooLong)
            {
                if (!inRoom)
                {
                    EnsureLevelAt(spot);
                }
                return;
            }
            if (!ready)
            {
                Plugin.Log.LogWarning("The revive spot still isn't built here; getting up there anyway");
                if (!inRoom && World.WorldCatchUp.LevelAt(spot) == null && !GroundUnder(spot))
                {
                    Vector3? near = World.WorldCatchUp.NearestBuiltSpot(spot);
                    if (near.HasValue)
                    {
                        Plugin.Log.LogWarning("No level at the revive spot here; reviving at the nearest built level instead");
                        spot = near.Value;
                    }
                }
            }
            pendingRevive = false;
            Spectating = false;
            player.Revive();
            player.GetTagger()?.RemoveTag("Dead");
            World.TeethSync.CleanUpAfterRevive(player);
            ReviveScreenCleanup.Run(player);
            if (!inRoom)
            {
                EnsureLevelAt(spot);
            }
            BioChamberMarker pod = BioChambers.At(spot);
            if (pod != null)
            {
                // Standing on the chamber's floor, facing out; a plain teleport to the floor spot put the body
                // half inside the plinth, and the push out of it could land the player outside the chamber.
                BioChambers.StandIn(pod, out Vector3 standAt, out Quaternion facing);
                player.Teleport(standAt, facing);
            }
            else
            {
                player.Teleport(spot);
            }
            player.ResetFallingHeight();
            player.AddIgnoreFallDamageTime(5f);
            if (pendingTotem)
            {
                TotemRevive.PlayFirstPerson();
                ReviveSounds.PlayFlesh(player.transform, 1.6f, 0f);
            }
            BioChambers.Play(pod);
            RunFlowNotice(NetSession.NameOf(pendingReviver) + " revived you");
        }

        private static bool GroundReady(Vector3 spot)
        {
            M_Level level = World.WorldCatchUp.LevelAt(spot);
            if (level == null)
            {
                return false;
            }
            if (!level.gameObject.activeInHierarchy)
            {
                EnsureLevelAt(spot);
                return false;
            }
            return GroundUnder(spot);
        }

        private static bool GroundUnder(Vector3 spot)
        {
            foreach (RaycastHit hit in Physics.RaycastAll(spot + Vector3.up * 1f, Vector3.down, 30f, ~0, QueryTriggerInteraction.Ignore))
            {
                if (hit.collider != null && hit.collider.GetComponentInParent<RemoteBody>() == null)
                {
                    return true;
                }
            }
            return false;
        }

        private static float lastNoLevelWarning = -100f;

        internal static void EnsureLevelAt(Vector3 worldPos)
        {
            if (World.MapSync.LocalInChamber)
            {
                // Inside a room the world is hidden; switching its levels around would only break the way back
                return;
            }
            M_Level best = World.WorldCatchUp.LevelAt(worldPos);
            if (best == null)
            {
                World.WorldCatchUp.Nudge(worldPos);
                if (Time.unscaledTime - lastNoLevelWarning > 30f)
                {
                    lastNoLevelWarning = Time.unscaledTime;
                    Plugin.Log.LogWarning("No level built at the revive spot yet, building on");
                }
                return;
            }
            try
            {
                if (!best.gameObject.activeSelf)
                {
                    best.gameObject.SetActive(true);
                }
                WorldLoader loader = WorldLoader.instance;
                if (loader != null)
                {
                    var branch = loader.GetBranchOfLevel(best);
                    if (branch != null && branch != loader.GetCurrentBranch())
                    {
                        loader.ChangeBranch(branch);
                        Plugin.Log.LogInfo("Switched map branch to follow " + best.name);
                    }
                    if (loader.GetCurrentLevel() == null || loader.GetCurrentLevel().GetLevel() != best)
                    {
                        best.SetAsCurrentLevel();
                    }
                }
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("Couldn't load the level at the revive spot: " + e.Message);
            }
        }

        private static void RunFlowNotice(string text)
        {
            Run.RunFlow.Instance?.ShowNotice(text);
        }
    }

    // When the run ends, it must really end instead of falling into the disk revive
    [HarmonyPatch(typeof(CL_SaveManager), nameof(CL_SaveManager.GetMostRecentSaveStateByType))]
    internal static class NoDiskReviveAtGameOverPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(CL_SaveManager.SaveState.SaveType type, ref CL_SaveManager.SaveState __result)
        {
            if (ReviveSystem.AllowGameOver && type == CL_SaveManager.SaveState.SaveType.disk)
            {
                __result = null;
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(CL_GameManager), nameof(CL_GameManager.Die))]
    internal static class DiePatch
    {
        // In a lobby, dying starts spectating instead of game over or disk revive, until the whole team is down
        [HarmonyPrefix]
        private static bool Prefix(CL_GameManager __instance, string type)
        {
            if (ReviveSystem.AllowGameOver || ReviveSystem.AllowTeamReload || NetSession.Instance == null || !NetSession.Instance.InLobby)
            {
                return true;
            }
            if (ReviveSystem.Instance.Spectating)
            {
                return false; // already down: don't replay the death or reset who you're watching
            }
            __instance.localPlayer.KillEffects(type);
            ReviveSystem.Instance.OnLocalDeath(type);
            UI.DeathFeed.LocalDied(type);
            return false;
        }
    }
}
