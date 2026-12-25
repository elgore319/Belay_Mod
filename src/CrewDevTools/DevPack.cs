using BepInEx;
using BepInEx.Configuration;
using Crew.Net;
using HarmonyLib;
using UnityEngine;

namespace Crew
{
    [BepInPlugin(Guid, Name, Version)]
    [BepInDependency(Plugin.Guid, BepInDependency.DependencyFlags.HardDependency)]
    public class DevPack : BaseUnityPlugin
    {
        public const string Guid = "brasswhuckle.crew.devtools";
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
            string running = Plugin.Instance.Info?.Metadata?.Version?.ToString() ?? "?";
            if (running != BuiltForCrew)
            {
                Logger.LogWarning($"Built for Crew {BuiltForCrew} but Crew {running} is running. Rebuild the dev pack from the same commit if anything breaks.");
            }

            Harmony harmony = new Harmony(Guid);
            harmony.PatchAll(typeof(DevPack).Assembly);

            GameObject host = Plugin.Instance.gameObject;
            LoopbackLink link = new LoopbackLink();
            if (TestLink.LaunchedAsClient)
            {
                // Second copy of the game for solo testing: joins the host over the loopback link, never writes saves
                link.StartClient();
                Bot.TestClient.Install(host, harmony);
            }
            NetSession.Instance.UseTestLink(link);

            host.AddComponent<Dev.DevTools>();
            host.AddComponent<Bot.TestBot>();
            host.AddComponent<Dev.PlacementPhotos>();
            host.AddComponent<Dev.DevScript>();
            host.AddComponent<Dev.PlacementEditor>();
            // Unattended runs launch without focus, and the game pauses without it
            if (System.IO.File.Exists(System.IO.Path.Combine(Paths.ConfigPath, "Crew.devscript"))
                || System.IO.File.Exists(System.IO.Path.Combine(Paths.ConfigPath, "Crew.phototour")))
            {
                Application.runInBackground = true;
            }

            DevHooks.MenuOpen = () => Dev.DevTools.Open;
            DevHooks.HurtBot = (id, amount, what, type) => Bot.TestBot.Instance != null && Bot.TestBot.Instance.Hurt(id, amount, what, type);
            DevHooks.KnockBot = (id, velocity) => Bot.TestBot.Instance?.Knock(id, velocity);
            DevHooks.BringBotAlong = (id, inside) => Bot.TestBot.Instance?.BringAlong(id, inside);

            Logger.LogInfo($"{Name} {Version} loaded (built for Crew {BuiltForCrew})");
        }

        private const string BuiltForCrew = Plugin.Version;
    }
}
