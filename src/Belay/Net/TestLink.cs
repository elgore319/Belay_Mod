using System;
using System.Collections.Generic;
using System.Linq;
using Steamworks;

namespace Belay.Net
{
    public class TestLink
    {
        public const string CommandLineFlag = "-belay-testclient";
        public static readonly SteamId ClientId = new SteamId { Value = 0x00BE1A70FFFF0001UL };
        public const string ClientName = "Test client";

        // The link used when the dev pack isn't installed: never connects
        public static readonly TestLink None = new TestLink();

        // This game was started as a test client
        public static bool LaunchedAsClient =>
            Environment.GetCommandLineArgs().Any(a => string.Equals(a, CommandLineFlag, StringComparison.OrdinalIgnoreCase));

        public bool IsClient { get; protected set; }

        public virtual bool IsListening => false;

        public virtual bool PeerAlive => false;

        public SteamId HostId { get; protected set; }
        public readonly Dictionary<string, string> LobbyData = new Dictionary<string, string>();
        public readonly List<SteamId> Members = new List<SteamId>();
        public readonly Dictionary<SteamId, string> Names = new Dictionary<SteamId, string>();

        public bool ClientConnected => IsClient && PeerAlive && HostId.Value != 0;

        // Host: start accepting a local test client
        public virtual bool StartListening() => false;

        public virtual void Stop()
        {
        }

        public virtual void SendGame(int channel, byte[] packet)
        {
        }

        public virtual bool Poll(Action<int, byte[]> onGame) => false;

        public virtual void ClientTick()
        {
        }

        public virtual void HostTick(SteamId hostId, List<SteamId> members, Func<SteamId, string> nameOf, IEnumerable<KeyValuePair<string, string>> lobbyData)
        {
        }
    }
}
