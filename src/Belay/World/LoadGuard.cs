using HarmonyLib;

namespace Belay.World
{
    /// <summary>
    /// While this PC is still building the map (the pause when the Abyss loads in, for example), starting a
    /// teammate's sequence or world event here can break the load and leave the game on the loading screen for
    /// good. Those wait until the build is done.
    /// </summary>
    internal static class LoadGuard
    {
        private static readonly AccessTools.FieldRef<WorldLoader, bool> Loading = AccessTools.FieldRefAccess<WorldLoader, bool>("loading");

        internal static bool Busy
        {
            get
            {
                try
                {
                    if (CL_GameManager.IsLoading())
                    {
                        return true;
                    }
                    WorldLoader loader = WorldLoader.instance;
                    return loader != null && Loading(loader);
                }
                catch
                {
                    return false;
                }
            }
        }
    }
}
