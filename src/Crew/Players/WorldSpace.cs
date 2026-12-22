using UnityEngine;

namespace Crew.Players
{
    // The game shifts the world down past y=10000, on each client's own schedule
    public static class WorldSpace
    {
        public static bool Ready => CL_GameManager.IsInGame() && ENT_Player.playerObject != null;

        public static float Offset
        {
            get
            {
                if (!Ready)
                {
                    return 0f;
                }
                return -CL_GameManager.gMan.GetCorrectedPosition(Vector3.zero).y;
            }
        }

        public static Vector3 ToShared(Vector3 local)
        {
            return local - Vector3.up * Offset;
        }

        public static Vector3 ToLocal(Vector3 shared)
        {
            return shared + Vector3.up * Offset;
        }
    }
}
