using System;
using Steamworks;
using UnityEngine;

namespace Belay.Net
{
    public static class DevHooks
    {
        public static Func<bool> MenuOpen;

        public static Func<SteamId, float, string, string, bool> HurtBot;

        public static Action<SteamId, Vector3> KnockBot;

        public static Action<SteamId, Func<Vector3, bool>> BringBotAlong;

        public static bool DevMenuOpen => MenuOpen != null && MenuOpen();
    }
}
