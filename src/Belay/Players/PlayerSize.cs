using UnityEngine;

namespace Belay.Players
{
    /// <summary>
    /// The game draws its player at 1.5 times the size of its 1.5 m capsule (ENT_Player.playerScale): 2.25 m from
    /// soles to crown, eyes 1.8 m up. Teammates' bodies were made for an unscaled capsule and came out two thirds
    /// of the player's size; everything sized in those old meters is multiplied by this.
    /// </summary>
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
                    known = player.playerScale; // the base size, without buffs that grow the local player
                }
                return known;
            }
        }
    }
}
