using UnityEngine;

namespace Belay.Players
{
    public static class PlayerSize
    {
        private static float known = 1.5f;

        public static float Scale
        {
            get
            {
                ENT_Player player = ENT_Player.playerObject;
                if (player != null && player.playerScale > 0.1f && player.playerScale < 10f)
                {
                    known = player.playerScale;
                }
                return known;
            }
        }
    }
}
