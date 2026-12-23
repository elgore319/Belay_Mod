using System;
using System.Collections.Generic;
using System.Linq;
using Steamworks;

namespace Belay.Net
{
    /// <summary>
    /// Hook for the dev pack's local test client (a second game copy on this PC that joins without Steam). The
    /// released mod only has this inert default; the dev pack swaps in its loopback link with
    /// NetSession.UseTestLink.
    /// </summary>
    public class TestLink
    {
        public const string CommandLineFlag = "-belay-testclient";
        public static readonly SteamId ClientId = new SteamId { Value = 0x00BE1A70FFFF0001UL };
        public const string ClientName = "Test client";

        /// <summary>The link used when the dev pack isn't installed: never connects.</summary>
        public static readonly TestLink None = new TestLink();

        /// <summary>
        /// This game was started as a test client. Kept in the main mod so such a copy never self-updates, even if
        /// the dev pack is missing.
        /// </summary>
        public static bool LaunchedAsClient =>
            Environment.GetCommandLineArgs().Any(a => string.Equals(a, CommandLineFlag, StringComparison.OrdinalIgnoreCase));

        /// <summary>This game is the test client.</summary>
        public bool IsClient { get; protected set; }

        /// <summary>This game is a host that accepts a local test client.</summary>
        public virtual bool IsListening => false;

        public virtual bool PeerAlive => false;

        // Test client: what the host last told us.
        public SteamId HostId { get; protected set; }
        public readonly Dictionary<string, string> LobbyData = new Dictionary<string, string>();
        public readonly List<SteamId> Members = new List<SteamId>();
        public readonly Dictionary<SteamId, string> Names = new Dictionary<SteamId, string>();

        public bool ClientConnected => IsClient && PeerAlive && HostId.Value != 0;

        /// <summary>Host: start accepting a local test client. Returns false if it can't.</summary>
        public virtual bool StartListening() => false;

        public virtual void Stop()
        {
        }

        public virtual void SendGame(int channel, byte[] packet)
        {
        }

        /// <summary>Reads waiting datagrams; game packets go to onGame. Returns true if the lobby view changed.</summary>
        public virtual bool Poll(Action<int, byte[]> onGame) => false;

        public virtual void ClientTick()
        {
        }

        public virtual void HostTick(SteamId hostId, List<SteamId> members, Func<SteamId, string> nameOf, IEnumerable<KeyValuePair<string, string>> lobbyData)
        {
        }
    }
}
