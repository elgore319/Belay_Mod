using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Steamworks;
using Steamworks.Data;
using UnityEngine;

namespace Crew.Net
{
    public enum LobbyPrivacy
    {
        Public,
        FriendsOnly,
        Private,
    }

    public class NetSession : MonoBehaviour
    {
        public const int MaxPlayers = 8;
        public const string ProtocolVersion = "crew-50";

        public const string KeyTag = "crew";
        public const string KeyVersion = "crew_ver";
        public const string KeyName = "name";
        public const string KeySeed = "seed";
        public const string KeyRopeLength = "rope_len";
        public const string KeyTether = "tether";
        public const string KeyRopePull = "rope_pull";
        public const string KeyRun = "crew_run";
        public const string KeyDoorDelay = "crew_door_delay";
        public const string KeyReviveCost = "crew_revive_cost";
        public const string KeyBannedTrinkets = "crew_banned_trinkets";
        public const string KeyMods = "crew_mods";
        public const string KeyModVersion = "crew_mod_ver";

        private readonly HashSet<ulong> versionWarned = new HashSet<ulong>();

        public static NetSession Instance { get; private set; }

        public Lobby? CurrentLobby { get; private set; }
        public bool InLobby => CurrentLobby.HasValue || Loopback.ClientConnected;
        public static bool InLobbyRun => Instance != null && Instance.InLobby && Players.WorldSpace.Ready;
        public bool IsHost => CurrentLobby.HasValue && CurrentLobby.Value.Owner.Id == SteamClient.SteamId;
        public SteamId HostId => Loopback.IsClient ? Loopback.HostId : CurrentLobby.HasValue ? CurrentLobby.Value.Owner.Id : default;

        // This game's id in the session
        public static SteamId LocalId => Instance != null && Instance.Loopback.IsClient ? TestLink.ClientId : SteamClient.SteamId;

        // Second copy of the game on this PC, for solo testing
        public TestLink Loopback { get; private set; } = TestLink.None;
        public bool IsTestClient => Loopback.IsClient;
        public string Status { get; private set; } = "Not connected";

        public event Action<SteamId, PlayerState> OnPlayerState;
        public event Action<SteamId> OnPlayerLeft;
        public event Action<SteamId> OnPeerHello;
        public event Action OnLobbyChanged;

        private readonly MemoryStream sendBuffer = new MemoryStream(256);
        private BinaryWriter sendWriter;
        private bool callbacksHooked;

        public static bool SteamReady => SteamClient.IsValid;

        private void Awake()
        {
            Instance = this;
            sendWriter = new BinaryWriter(sendBuffer);
        }

        public void UseTestLink(TestLink link)
        {
            Loopback.Stop();
            Loopback = link ?? TestLink.None;
            if (Loopback.IsClient)
            {
                Status = "Test client: waiting for the host";
            }
        }

        private void Update()
        {
            if (Loopback.IsClient)
            {
                UpdateTestClient();
                return;
            }
            if (!SteamReady)
            {
                return;
            }
            if (!callbacksHooked)
            {
                HookCallbacks();
            }
            if (Loopback.IsListening)
            {
                bool wasAlive = Loopback.PeerAlive;
                Loopback.Poll((channel, packet) => HandleSafe(TestLink.ClientId, packet, channel));
                if (wasAlive != Loopback.PeerAlive)
                {
                    if (!Loopback.PeerAlive)
                    {
                        OnPlayerLeft?.Invoke(TestLink.ClientId);
                    }
                    OnLobbyChanged?.Invoke();
                }
                if (IsHost)
                {
                    Loopback.HostTick(HostId, MemberIds(), NameOf, CurrentLobby.Value.Data);
                }
            }
            if (InLobby)
            {
                Receive(Channels.Reliable);
                Receive(Channels.State);
            }
        }

        private void UpdateTestClient()
        {
            bool wasConnected = Loopback.ClientConnected;
            bool changed = Loopback.Poll((channel, packet) => HandleSafe(Loopback.HostId, packet, channel));
            Loopback.ClientTick();
            if (Loopback.ClientConnected && !wasConnected)
            {
                Status = "Test client: connected to " + NameOf(Loopback.HostId);
                SendReliable(PacketType.Hello, HostId, w => w.Write(ProtocolVersion));
            }
            else if (!Loopback.ClientConnected && wasConnected)
            {
                Status = "Test client: lost the host";
            }
            if (changed)
            {
                OnLobbyChanged?.Invoke();
            }
        }

        // Host: accept a second copy of the game on this PC as a client
        public bool AllowTestClient()
        {
            return !Loopback.IsClient && Loopback.StartListening();
        }

        private void OnDestroy()
        {
            LeaveLobby();
            Loopback.Stop();
        }

        private void HookCallbacks()
        {
            callbacksHooked = true;
            SteamMatchmaking.OnLobbyEntered += HandleLobbyEntered;
            SteamMatchmaking.OnLobbyMemberJoined += (lobby, friend) => HandleMembersChanged(lobby);
            SteamMatchmaking.OnLobbyMemberLeave += (lobby, friend) => HandleMemberGone(lobby, friend);
            SteamMatchmaking.OnLobbyMemberDisconnected += (lobby, friend) => HandleMemberGone(lobby, friend);
            SteamMatchmaking.OnLobbyDataChanged += lobby => HandleMembersChanged(lobby);
            SteamMatchmaking.OnLobbyMemberDataChanged += (lobby, friend) => HandleMembersChanged(lobby);
            SteamFriends.OnGameLobbyJoinRequested += (lobby, friend) => JoinLobby(lobby.Id);
            SteamNetworking.OnP2PSessionRequest += HandleSessionRequest;
            SteamNetworking.AllowP2PPacketRelay(true);
        }

        public async void HostLobby(string lobbyName, LobbyPrivacy privacy)
        {
            if (!SteamReady)
            {
                Status = "Steam is not running";
                return;
            }
            LeaveLobby();
            Status = "Creating lobby...";
            Lobby? created = await SteamMatchmaking.CreateLobbyAsync(MaxPlayers);
            if (!created.HasValue)
            {
                Status = "Failed to create lobby";
                return;
            }
            Lobby lobby = created.Value;
            switch (privacy)
            {
                case LobbyPrivacy.Public: lobby.SetPublic(); break;
                case LobbyPrivacy.FriendsOnly: lobby.SetFriendsOnly(); break;
                default: lobby.SetPrivate(); break;
            }
            lobby.SetJoinable(true);
            lobby.SetData(KeyTag, "1");
            lobby.SetData(KeyVersion, ProtocolVersion);
            lobby.SetData(KeyModVersion, Plugin.Version);
            lobby.SetData(KeyName, string.IsNullOrEmpty(lobbyName) ? SteamClient.Name + "'s climb" : lobbyName);
            lobby.SetData(KeyRopeLength, Plugin.DefaultRopeLength.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            lobby.SetData(KeyTether, Plugin.RopeOnByDefault.Value ? "1" : "0");
            lobby.SetData(KeyRopePull, "1");
            lobby.SetData(KeyDoorDelay, "1");
            lobby.SetData(KeyReviveCost, Revive.ReviveSystem.DefaultCost.ToString(System.Globalization.CultureInfo.InvariantCulture));
            RerollSeed(lobby);
        }

        public async void JoinLobby(SteamId lobbyId)
        {
            if (!SteamReady)
            {
                return;
            }
            LeaveLobby();
            Status = "Joining...";
            Lobby? joined = await SteamMatchmaking.JoinLobbyAsync(lobbyId);
            if (!joined.HasValue)
            {
                Status = "Failed to join lobby";
            }
        }

        public void LeaveLobby()
        {
            if (!CurrentLobby.HasValue)
            {
                return;
            }
            Lobby lobby = CurrentLobby.Value;
            foreach (Friend member in lobby.Members)
            {
                if (member.Id != SteamClient.SteamId)
                {
                    SteamNetworking.CloseP2PSessionWithUser(member.Id);
                }
            }
            lobby.Leave();
            CurrentLobby = null;
            memberCache = null;
            Status = "Not connected";
            OnLobbyChanged?.Invoke();
        }

        public async Task<Lobby[]> FindPublicLobbies()
        {
            if (!SteamReady)
            {
                return Array.Empty<Lobby>();
            }
            Lobby[] lobbies = await SteamMatchmaking.LobbyList
                .WithKeyValue(KeyTag, "1")
                .WithKeyValue(KeyVersion, ProtocolVersion)
                .WithSlotsAvailable(1)
                .FilterDistanceWorldwide()
                .WithMaxResults(50)
                .RequestAsync();
            return lobbies ?? Array.Empty<Lobby>();
        }

        public void OpenInviteOverlay()
        {
            if (CurrentLobby.HasValue)
            {
                SteamFriends.OpenGameInviteOverlay(CurrentLobby.Value.Id);
            }
        }

        public IEnumerable<Friend> Members => CurrentLobby.HasValue ? CurrentLobby.Value.Members : Enumerable.Empty<Friend>();

        public List<SteamId> MemberIds()
        {
            if (Loopback.IsClient)
            {
                return Loopback.ClientConnected ? new List<SteamId>(Loopback.Members) : new List<SteamId>();
            }
            return new List<SteamId>(CachedMembers());
        }

        private List<SteamId> CachedMembers()
        {
            if (memberCacheFrame != Time.frameCount || memberCache == null)
            {
                List<SteamId> ids = Members.Select(m => m.Id).ToList();
                if (IsHost && Loopback.PeerAlive)
                {
                    ids.Add(TestLink.ClientId);
                }
                memberCache = ids;
                memberCacheFrame = Time.frameCount;
            }
            return memberCache;
        }

        private List<SteamId> MemberIdsNoCopy()
        {
            return Loopback.IsClient ? MemberIds() : CachedMembers();
        }

        private List<SteamId> memberCache;
        private int memberCacheFrame = -1;

        // Members in join order, used to decide who is roped to whom
        public List<SteamId> MemberOrder()
        {
            List<SteamId> order = MemberIds();
            if (InLobby)
            {
                order.AddRange(LocalBots);
            }
            return order;
        }

        public readonly List<SteamId> LocalBots = new List<SteamId>();
        public readonly Dictionary<SteamId, string> LocalBotNames = new Dictionary<SteamId, string>();

        public bool IsLocalBot(SteamId id) => LocalBotNames.ContainsKey(id);

        public static string NameOf(SteamId id)
        {
            if (Instance != null && Instance.LocalBotNames.TryGetValue(id, out string name))
            {
                return name;
            }
            if (id == TestLink.ClientId)
            {
                return TestLink.ClientName;
            }
            if (Instance != null && Instance.Loopback.IsClient && Instance.Loopback.Names.TryGetValue(id, out string hostName) && !string.IsNullOrEmpty(hostName))
            {
                return hostName;
            }
            return new Friend(id).Name;
        }

        public void AddLocalBot(SteamId id, string name)
        {
            if (!LocalBotNames.ContainsKey(id))
            {
                LocalBots.Add(id);
                LocalBotNames[id] = name;
                OnLobbyChanged?.Invoke();
            }
        }

        public void RemoveLocalBot(SteamId id)
        {
            if (LocalBotNames.Remove(id))
            {
                LocalBots.Remove(id);
                OnPlayerLeft?.Invoke(id);
                OnLobbyChanged?.Invoke();
            }
        }

        public void InjectLocalBotState(SteamId id, PlayerState state)
        {
            if (InLobby && IsLocalBot(id))
            {
                OnPlayerState?.Invoke(id, state);
            }
        }

        public string GetLobbyData(string key)
        {
            if (Loopback.IsClient)
            {
                return Loopback.LobbyData.TryGetValue(key, out string value) ? value : null;
            }
            return CurrentLobby.HasValue ? CurrentLobby.Value.GetData(key) : null;
        }

        public void SetLobbyData(string key, string value)
        {
            if (IsHost)
            {
                CurrentLobby.Value.SetData(key, value);
            }
        }

        public int Seed
        {
            get
            {
                RunInfo run = CurrentRun;
                if (run.IsValid && run.Seed != 0)
                {
                    return run.Seed;
                }
                int.TryParse(GetLobbyData(KeySeed), out int seed);
                return seed;
            }
        }

        public RunInfo CurrentRun => RunInfo.Parse(GetLobbyData(KeyRun));

        public RunInfo StartRun(string gamemode, List<string> settings)
        {
            var run = new RunInfo
            {
                RunId = Math.Max(1, CurrentRun.RunId + 1),
                Seed = UnityEngine.Random.Range(1, 10000000),
                Gamemode = gamemode,
                Settings = settings ?? new List<string>(),
            };
            if (IsHost)
            {
                CurrentLobby.Value.SetData(KeySeed, run.Seed.ToString());
                CurrentLobby.Value.SetData(KeyRun, run.Serialize());
            }
            return run;
        }

        private static void RerollSeed(Lobby lobby)
        {
            // 0 means "no preset" to WorldLoader, so never pick it
            lobby.SetData(KeySeed, UnityEngine.Random.Range(1, 10000000).ToString());
        }

        private void HandleLobbyEntered(Lobby lobby)
        {
            if (lobby.GetData(KeyTag) != "1")
            {
                return;
            }
            string hostVersion = lobby.GetData(KeyModVersion);
            if (lobby.GetData(KeyVersion) != ProtocolVersion)
            {
                Status = "Version mismatch: host runs " + (string.IsNullOrEmpty(hostVersion) ? lobby.GetData(KeyVersion) : "Crew " + hostVersion);
                lobby.Leave();
                WarnVersion(hostVersion, "the host", joined: false);
                return;
            }
            CurrentLobby = lobby;
            memberCache = null;
            versionWarned.Clear();
            lobby.SetMemberData(KeyMods, UI.ModManager.LoadedModList());
            lobby.SetMemberData(KeyModVersion, Plugin.Version);
            if (!IsHost && hostVersion != Plugin.Version)
            {
                WarnVersion(hostVersion, "the host", joined: true);
            }
            Status = IsHost ? "Hosting" : "Connected to " + lobby.Owner.Name;
            if (!IsHost)
            {
                SendReliable(PacketType.Hello, HostId, w => w.Write(ProtocolVersion));
            }
            Plugin.Log.LogInfo($"Entered lobby {lobby.Id} ({lobby.GetData(KeyName)}), host={lobby.Owner.Name}, seed={lobby.GetData(KeySeed)}");
            OnLobbyChanged?.Invoke();
        }

        private void WarnVersion(string theirs, string who, bool joined)
        {
            bool theyAreNewer = !string.IsNullOrEmpty(theirs) && UI.Versions.Compare(theirs, Plugin.Version) > 0;
            string them = string.IsNullOrEmpty(theirs) ? "an older version of Crew" : "Crew " + theirs;
            string head = joined ? "Version mismatch: " : "Can't join: ";
#if MOD_SITE
            string fix = theyAreNewer
                ? "Update Crew in your mod manager."
                : char.ToUpperInvariant(who[0]) + who.Substring(1) + " needs to update Crew.";
#else
            string fix = theyAreNewer
                ? "Updating, then restart."
                : char.ToUpperInvariant(who[0]) + who.Substring(1) + " needs to restart to update.";
#endif
            Plugin.Log.LogWarning($"Crew version mismatch: {who} has {them}, you have {Plugin.Version}");
            Run.RunFlow.Instance?.ShowNotice($"{head}{who} has {them}, you have {Plugin.Version}. {fix}", 12f);
#if !MOD_SITE
            if (theyAreNewer && Plugin.AutoUpdate.Value)
            {
                UI.Updater.Instance?.UpdateNow();
            }
#endif
        }

        private void CheckMemberVersions(Lobby lobby)
        {
            if (!IsHost) return;
            foreach (Friend member in lobby.Members)
            {
                if (member.Id == SteamClient.SteamId || versionWarned.Contains(member.Id.Value)) continue;
                string theirs = lobby.GetMemberData(member, KeyModVersion);
                if (string.IsNullOrEmpty(theirs) || theirs == Plugin.Version) continue;
                versionWarned.Add(member.Id.Value);
                WarnVersion(theirs, member.Name, joined: true);
            }
        }

        private void HandleMembersChanged(Lobby lobby)
        {
            memberCache = null;
            if (CurrentLobby.HasValue && lobby.Id == CurrentLobby.Value.Id)
            {
                CheckMemberVersions(lobby);
                Status = IsHost ? "Hosting" : "Connected to " + lobby.Owner.Name;
                OnLobbyChanged?.Invoke();
            }
        }

        private void HandleMemberGone(Lobby lobby, Friend friend)
        {
            if (!CurrentLobby.HasValue || lobby.Id != CurrentLobby.Value.Id)
            {
                return;
            }
            memberCache = null;
            SteamNetworking.CloseP2PSessionWithUser(friend.Id);
            OnPlayerLeft?.Invoke(friend.Id);
            HandleMembersChanged(lobby);
        }

        private void HandleSessionRequest(SteamId from)
        {
            if (CurrentLobby.HasValue && CurrentLobby.Value.Members.Any(m => m.Id == from))
            {
                SteamNetworking.AcceptP2PSessionWithUser(from);
            }
        }

        public void BroadcastState(PlayerState state)
        {
            byte[] packet = Build(PacketType.PlayerState, LocalId, state.Write);
            if (IsHost)
            {
                SendToAllExcept(packet, LocalId, Channels.State, P2PSend.UnreliableNoDelay);
            }
            else
            {
                SendRaw(HostId, packet, Channels.State, P2PSend.UnreliableNoDelay);
            }
        }

        private static readonly bool[] RelayedByHost = Flags(PacketType.DoorOpen, PacketType.ButtonPress, PacketType.HoldInteract, PacketType.LeverAngle, PacketType.HandTouch, PacketType.ItemDrop, PacketType.DoorRequestClose, PacketType.RopePull, PacketType.ZoneEntered, PacketType.Knockback, PacketType.PropKill, PacketType.EnemyHurt, PacketType.EnemyKilled, PacketType.EnemyHit, PacketType.HandholdBroke, PacketType.PropShattered, PacketType.ItemInserted, PacketType.ProjectileFired, PacketType.PlayerGrabbed, PacketType.SpawnerFired, PacketType.PlayerAction, PacketType.PlayerDied, PacketType.RunWon, PacketType.ObjectPlaced, PacketType.ObjectHammered, PacketType.ObjectBroken, PacketType.ItemSettled, PacketType.HarpoonRope, PacketType.WaveSpawned, PacketType.TickSackBurst, PacketType.Blast, PacketType.LevelPulse, PacketType.GantryDrones, PacketType.SeatTaken, PacketType.TeamDiskSave, PacketType.LevelDamaged, PacketType.RunFlagSet, PacketType.MotherEnraged, PacketType.BindingHunterHit, PacketType.LeverSnap, PacketType.MapState, PacketType.GantryCellTaken);
        private static readonly bool[] RelayedUnreliable = Flags(PacketType.PropState, PacketType.EnemyStates, PacketType.EnemyShot, PacketType.ItemSound, PacketType.HeldLight, PacketType.LadderNightmare, PacketType.ItemEffect, PacketType.HeldEffects, PacketType.BindingHunters, PacketType.VentHand, PacketType.CraneState);

        private static bool[] Flags(params PacketType[] types)
        {
            var flags = new bool[256];
            foreach (PacketType t in types) flags[(byte)t] = true;
            return flags;
        }

        private readonly Action<SteamId, BinaryReader>[] handlers = new Action<SteamId, BinaryReader>[256];

        public void On(PacketType type, Action<SteamId, BinaryReader> handler)
        {
            handlers[(byte)type] = handler;
        }

        public void Send(PacketType type, Action<BinaryWriter> payload, bool reliable = true)
        {
            if (!InLobby)
            {
                return;
            }
            byte[] packet = Build(type, LocalId, payload);
            int channel = reliable ? Channels.Reliable : Channels.State;
            P2PSend sendType = reliable ? P2PSend.Reliable : P2PSend.UnreliableNoDelay;
            if (IsHost)
            {
                SendToAllExcept(packet, LocalId, channel, sendType);
            }
            else
            {
                SendRaw(HostId, packet, channel, sendType);
            }
        }

        public void SendTo(SteamId to, PacketType type, Action<BinaryWriter> payload) => SendReliable(type, to, payload);

        private void SendReliable(PacketType type, SteamId to, Action<BinaryWriter> payload)
        {
            byte[] packet = Build(type, LocalId, payload);
            SendRaw(to, packet, Channels.Reliable, P2PSend.Reliable);
        }

        private void SendRaw(SteamId to, byte[] packet, int channel, P2PSend sendType)
        {
            if (Loopback.IsClient)
            {
                Loopback.SendGame(channel, packet);
            }
            else if (to == TestLink.ClientId)
            {
                if (Loopback.PeerAlive)
                {
                    Loopback.SendGame(channel, packet);
                }
            }
            else if (!IsLocalBot(to))
            {
                SteamNetworking.SendP2PPacket(to, packet, packet.Length, channel, sendType);
            }
        }

        private byte[] Build(PacketType type, SteamId origin, Action<BinaryWriter> payload)
        {
            sendBuffer.SetLength(0);
            sendWriter.Write((byte)type);
            sendWriter.Write(origin.Value);
            payload?.Invoke(sendWriter);
            sendWriter.Flush();
            return sendBuffer.ToArray();
        }

        private void SendToAllExcept(byte[] packet, SteamId except, int channel, P2PSend sendType)
        {
            foreach (SteamId member in MemberIdsNoCopy())
            {
                if (member != LocalId && member != except)
                {
                    SendRaw(member, packet, channel, sendType);
                }
            }
        }

        private void Receive(int channel)
        {
            while (SteamNetworking.IsP2PPacketAvailable(channel))
            {
                P2Packet? packet = SteamNetworking.ReadP2PPacket(channel);
                if (!packet.HasValue || packet.Value.Data == null || packet.Value.Data.Length < 9)
                {
                    continue;
                }
                HandleSafe(packet.Value.SteamId, packet.Value.Data, channel);
            }
        }

        private void HandleSafe(SteamId sender, byte[] data, int channel)
        {
            if (data == null || data.Length < 9)
            {
                return;
            }
            try
            {
                Handle(sender, data, channel);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Bad packet from {sender}: {e.Message}");
            }
        }

        private void Handle(SteamId sender, byte[] data, int channel)
        {
            using (var reader = new BinaryReader(new MemoryStream(data)))
            {
                var type = (PacketType)reader.ReadByte();
                SteamId origin = reader.ReadUInt64();

                if (IsHost)
                {
                    if (origin != sender)
                    {
                        return;
                    }
                    if (type == PacketType.PlayerState)
                    {
                        SendToAllExcept(data, sender, channel, P2PSend.UnreliableNoDelay);
                    }
                    else if (RelayedUnreliable[(byte)type])
                    {
                        SendToAllExcept(data, sender, channel, channel == Channels.Reliable ? P2PSend.Reliable : P2PSend.UnreliableNoDelay);
                    }
                    else if (RelayedByHost[(byte)type])
                    {
                        SendToAllExcept(data, sender, channel, P2PSend.Reliable);
                    }
                }
                else if (sender != HostId)
                {
                    return;
                }

                switch (type)
                {
                    case PacketType.Hello:
                        string version = reader.ReadString();
                        Plugin.Log.LogInfo($"Hello from {origin} ({version})");
                        if (IsHost && origin != LocalId)
                        {
                            try { OnPeerHello?.Invoke(origin); }
                            catch (Exception e) { Plugin.Log.LogWarning("Catching up a teammate failed: " + e.Message); }
                        }
                        break;
                    case PacketType.PlayerState:
                        if (origin != LocalId)
                        {
                            OnPlayerState?.Invoke(origin, PlayerState.Read(reader));
                        }
                        break;
                    case PacketType.PlayerLeft:
                        OnPlayerLeft?.Invoke(origin);
                        break;
                    default:
                        Action<SteamId, BinaryReader> handler = handlers[(byte)type];
                        if (handler != null)
                        {
                            handler(origin, reader);
                        }
                        break;
                }
            }
        }
    }
}
