using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using Crew.Net;
using Crew.Players;
using Crew.Revive;
using Crew.Rope;
using Crew.Run;
using Crew.UI;
using Crew.World;
using HarmonyLib;
using UnityEngine;

namespace Crew
{
    [BepInPlugin(Guid, Name, Version)]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "brasswhuckle.crew";
        public const string Name = "Crew";
        public const string DefaultUpdateRepo = "BrassWhuckle/Crew";
        public const string Version = "0.9.8";

        public static Plugin Instance { get; private set; }
        public static ManualLogSource Log { get; private set; }

        public static ConfigEntry<float> DefaultRopeLength;
        public static ConfigEntry<bool> ShowRope;
        public static ConfigEntry<bool> RopeOnByDefault;
        public static ConfigEntry<KeyCode> RopePullKey;
        public static ConfigEntry<int> SendRate;
        public static ConfigEntry<KeyCode> SpectateNextKey;
        public static ConfigEntry<KeyCode> VoteYesKey;
        public static ConfigEntry<KeyCode> VoteNoKey;
        public static ConfigEntry<bool> AutoUpdate;
        public static ConfigEntry<string> UpdateRepo;
        public static ConfigEntry<KeyCode> BotPovKey;
        public static ConfigEntry<float> BotFollowDelay;
        public static ConfigEntry<KeyCode> TestClientAutopilotKey;
        public static ConfigEntry<bool> SolidTeammates;
        public static ConfigEntry<bool> SyncProps;

        private void Awake()
        {
            Instance = this;
            Log = Logger;
            Migration.Run(Config);

            DefaultRopeLength = Config.Bind("Rope", "DefaultRopeLength", 12f, "Rope length (meters) used when you host a lobby.");
            RopeOnByDefault = Config.Bind("Rope", "RopeOnByDefault", false, "Turn the rope on when you host a lobby (you can switch it in Rules).");
            RopePullKey = Config.Bind("Rope", "RopePullKey", KeyCode.V, "Hold while gripping a wall to haul up the teammates roped below you.");
            ShowRope = Config.Bind("Rope", "ShowRope", true, "Draw the rope between you and your teammates.");
            VoteYesKey = Config.Bind("Votes", "VoteYesKey", KeyCode.F1, "Vote yes when a teammate wants to take a shortcut.");
            VoteNoKey = Config.Bind("Votes", "VoteNoKey", KeyCode.F2, "Vote no when a teammate wants to take a shortcut.");
            SpectateNextKey = Config.Bind("Revive", "SpectateNextKey", KeyCode.Tab, "While dead, switch which teammate you watch.");
            SendRate = Config.Bind("Network", "SendRate", 20, "Player state updates sent per second.");
#if !MOD_SITE
            AutoUpdate = Config.Bind("Updates", "AutoUpdate", true, "Install new Crew releases when the game starts, and check for new ones every 10 minutes while it runs.");
#endif
            BotPovKey = Config.Bind("Test Bot", "PovWindowKey", KeyCode.F8, "Shows or hides the test bot's point-of-view window.");
            TestClientAutopilotKey = Config.Bind("Test Bot", "TestClientAutopilotKey", KeyCode.F9, "In the test client window: switch between following you automatically and playing it yourself.");
            BotFollowDelay = Config.Bind("Test Bot", "FollowDelay", 2f, "Seconds the test client window trails behind you when it follows you.");
            SolidTeammates = Config.Bind("Teammates", "SolidTeammates", true, "Teammates are solid: you bump into them, can stand on them, grip them to climb them, and lift them while you stand or hold the wall.");
            SyncProps = Config.Bind("World", "SyncProps", true, "Boxes and other loose physics objects move the same for everyone.");
#if !MOD_SITE
            UpdateRepo = Config.Bind("Updates", "UpdateRepo", DefaultUpdateRepo, "GitHub repo (owner/name) whose releases Crew updates from.");
#endif

            var harmony = new Harmony(Guid);
            harmony.PatchAll(typeof(Plugin).Assembly);
            Patches.LevelRandomPatches.Apply(harmony);

            // BepInEx's manager object survives scene loads, so our components live on it too.
            gameObject.AddComponent<NetSession>();
            gameObject.AddComponent<PlayerSync>();
            gameObject.AddComponent<PlayerContact>();
            gameObject.AddComponent<Tether>();
            gameObject.AddComponent<RunFlow>();
            gameObject.AddComponent<GooSync>();
            gameObject.AddComponent<DeathwallSync>();
            gameObject.AddComponent<DoorSync>();
            gameObject.AddComponent<ButtonSync>();
            gameObject.AddComponent<InteractionSync>();
            gameObject.AddComponent<ItemSync>();
            gameObject.AddComponent<PlacedSync>();
            gameObject.AddComponent<Dev.DevTools>();
            gameObject.AddComponent<PropSync>();
            gameObject.AddComponent<EnemySync>();
            gameObject.AddComponent<EnemyMotion>();
            gameObject.AddComponent<TeethSync>();
            gameObject.AddComponent<ChaserSync>();
            gameObject.AddComponent<CreatureSync>();
            gameObject.AddComponent<BindingHunter>();
            gameObject.AddComponent<VentHandSync>();
            gameObject.AddComponent<EnemyTargets>();
            gameObject.AddComponent<ShortcutSync>();
            gameObject.AddComponent<VoteTerminal>();
            gameObject.AddComponent<Revive.BioChambers>();
            gameObject.AddComponent<AreaVote>();
            gameObject.AddComponent<ZoneSync>();
            gameObject.AddComponent<WorldEvents>();
            gameObject.AddComponent<HostSpawns>();
            gameObject.AddComponent<LevelBreaks>();
            gameObject.AddComponent<LevelDamage>();
            gameObject.AddComponent<LevelLists>();
            gameObject.AddComponent<FlagSync>();
            gameObject.AddComponent<MotherSync>();
            gameObject.AddComponent<ThrownSync>();
            gameObject.AddComponent<GrabSync>();
            gameObject.AddComponent<ItemFx>();
            gameObject.AddComponent<Blasts>();
            gameObject.AddComponent<LevelPulses>();
            gameObject.AddComponent<SeatLock>();
            gameObject.AddComponent<ElevatorHold>();
            gameObject.AddComponent<LaserFields>();
            gameObject.AddComponent<LevelCheck>();
            gameObject.AddComponent<Players.Avatar.OutfitPreview>();
            gameObject.AddComponent<ReviveSystem>();
            gameObject.AddComponent<Items.CoopItems>();
            gameObject.AddComponent<Items.Harpoon>();
            gameObject.AddComponent<CoopPause>();
            gameObject.AddComponent<CarryStrain>();
            gameObject.AddComponent<CrewMenu>();
            gameObject.AddComponent<GameMenuEntry>();
            gameObject.AddComponent<DeathFeed>();
            gameObject.AddComponent<Diagnostics.FocusLog>();
            if (Net.LoopbackLink.LaunchedAsClient)
            {
                // Second copy of the game for solo testing: never self-update, never write saves.
                Bot.TestClient.Install(gameObject, harmony);
            }
#if !MOD_SITE
            else
            {
                gameObject.AddComponent<Updater>();
            }
#endif
            gameObject.AddComponent<Bot.TestBot>();

            Log.LogInfo($"{Name} {Version} loaded");
        }
    }
}
