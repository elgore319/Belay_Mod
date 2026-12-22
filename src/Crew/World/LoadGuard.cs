using HarmonyLib;

namespace Crew.World
{
    // Starting a sequence while the map is still building can hang the load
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
