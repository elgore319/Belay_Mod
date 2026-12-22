using Crew.Net;
using HarmonyLib;

namespace Crew.Patches
{
    // Same level layout for the whole lobby: feed WorldLoader the lobby seed before each run is generated
    [HarmonyPatch(typeof(WorldLoader))]
    internal static class WorldLoaderPatches
    {
        [HarmonyPatch(nameof(WorldLoader.Initialize))]
        [HarmonyPrefix]
        private static void UseLobbySeed()
        {
            NetSession net = NetSession.Instance;
            if (net == null || !net.InLobby || net.Seed == 0)
            {
                return;
            }
            WorldLoader.SetPresetSeed(net.Seed.ToString());
            World.ShortcutSync.OnWorldReload();
            Plugin.Log.LogInfo("Using lobby seed " + net.Seed);
        }

        [HarmonyPatch("GenerateLevels")]
        [HarmonyPrefix]
        private static void SeedEachBuild(WorldLoader.BranchInfo branch, WorldLoader.GenerationParameters genParams, ref int ___seed)
        {
            NetSession net = NetSession.Instance;
            if (net == null || !net.InLobby || net.Seed == 0 || ___seed == -1)
            {
                return;
            }
            if (World.ShortcutSync.BuildSeed.HasValue)
            {
                BranchKeys.Register(branch, World.ShortcutSync.BuildSeed.Value);
            }
            int offset = 0; // the game no longer offsets the build seed
            int seed;
            unchecked
            {
                seed = World.ShortcutSync.BuildSeed
                    ?? (net.Seed * 486187739 + BranchKeys.CountOf(branch) * 16777619 + BranchKeys.SaltOf(branch) * 31 + 0x2F1);
            }
            if (seed + offset == -1)
            {
                seed += 2;
            }
            ___seed = seed - offset;
        }

        // The save system bumps the seed on some restarts; that would split the lobby
        [HarmonyPatch("IncrementSeed")]
        [HarmonyPrefix]
        private static bool BlockSeedIncrement()
        {
            NetSession net = NetSession.Instance;
            return net == null || !net.InLobby;
        }
    }
}
