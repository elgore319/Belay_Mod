using System;
using Steamworks;
using UnityEngine;

namespace Belay.Net
{
    /// <summary>
    /// Hooks the separate dev pack (CrewDevTools) fills in. The released mod has no dev tools: with no dev pack
    /// installed these stay empty and do nothing.
    /// </summary>
    public static class DevHooks
    {
        /// <summary>True while the dev menu is open (frees the cursor, blocks revive keys).</summary>
        public static Func<bool> MenuOpen;

        /// <summary>A local test bot was hurt here (it has no PC of its own). Returns true if the hit landed.</summary>
        public static Func<SteamId, float, string, string, bool> HurtBot;

        /// <summary>Knock a local test bot back with this velocity.</summary>
        public static Action<SteamId, Vector3> KnockBot;

        /// <summary>Bring a local test bot through an interlude gate (the test says whether a point is inside).</summary>
        public static Action<SteamId, Func<Vector3, bool>> BringBotAlong;

        public static bool DevMenuOpen => MenuOpen != null && MenuOpen();
    }
}
