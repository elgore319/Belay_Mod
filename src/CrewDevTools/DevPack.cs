using BepInEx;
using BepInEx.Configuration;
using Belay.Net;
using HarmonyLib;
using UnityEngine;

namespace Belay
{
    /// <summary>
    /// The Crew dev pack: dev menu (Ctrl + Shift + F9), test bots and the local test client. A separate plugin so
    /// the released mod carries no dev tools; it plugs into Crew through NetSession and DevHooks.
    /// </summary>
    [BepInPlugin(Guid, Name, Version)]
    [BepInDependency(Plugin.Guid, BepInDependency.DependencyFlags.HardDependency)]
    public class DevPack : BaseUnityPlugin
    {
        public const string Guid = "elgore319.crew.devtools";
        public const string Name = "Crew Dev Tools";
        public const string Version = "1.0.0";

        public static ConfigEntry<KeyCode> BotPovKey;
        public static ConfigEntry<float> BotFollowDelay;
        public static ConfigEntry<KeyCode> TestClientAutopilotKey;
        public static ConfigEntry<bool> DevMenuEnabled;

        private void Awake()
        {
            BotPovKey = Config.Bind("Test Bot", "PovWindowKey", KeyCode.F8, "Shows or hides the test bot's point-of-view window.");
            TestClientAutopilotKey = Config.Bind("Test Bot", "TestClientAutopilotKey", KeyCode.F9, "In the test client window: switch between following you automatically and playing it yourself.");
            DevMenuEnabled = Config.Bind("Dev Menu", "Enabled", false, "Lets Ctrl + Shift + F9 open the dev menu. Same as the Dev menu checkbox on the main menu.");
            BotFollowDelay = Config.Bind("Test Bot", "FollowDelay", 2f, "Seconds the test client window trails behind you when it follows you.");

            if (Plugin.Instance == null || NetSession.Instance == null)
            {
                Logger.LogError("Crew isn't loaded, so the dev tools are off.");
                return;
            }
            // Plugin.Version is a const, so read the running Crew's version from BepInEx rather than the copy baked in here.
            string running = Plugin.Instance.Info?.Metadata?.Version?.ToString() ?? "?";
            if (running != BuiltForCrew)
            {
                Logger.LogWarning($"Built for Crew {BuiltForCrew} but Crew {running} is running. Rebuild the dev pack from the same commit if anything breaks.");
            }

            var harmony = new Harmony(Guid);
            harmony.PatchAll(typeof(DevPack).Assembly);

            // Crew's manager object survives scene loads, so the dev tools live on it too.
            GameObject host = Plugin.Instance.gameObject;
            var link = new LoopbackLink();
            if (TestLink.LaunchedAsClient)
            {
                // Second copy of the game for solo testing: joins the host over the loopback link, never writes saves.
                link.StartClient();
                Bot.TestClient.Install(host, harmony);
            }
            NetSession.Instance.UseTestLink(link);

            host.AddComponent<Dev.DevTools>();
            host.AddComponent<Bot.TestBot>();
            host.AddComponent<Dev.PlacementPhotos>();

            DevHooks.MenuOpen = () => Dev.DevTools.Open;
            DevHooks.HurtBot = (id, amount, what, type) => Bot.TestBot.Instance != null && Bot.TestBot.Instance.Hurt(id, amount, what, type);
            DevHooks.KnockBot = (id, velocity) => Bot.TestBot.Instance?.Knock(id, velocity);
            DevHooks.BringBotAlong = (id, inside) => Bot.TestBot.Instance?.BringAlong(id, inside);

            Logger.LogInfo($"{Name} {Version} loaded (built for Crew {BuiltForCrew})");
        }

        /// <summary>The Crew version this pack was built with (baked in at compile time).</summary>
        private const string BuiltForCrew = Plugin.Version;
    }
}
