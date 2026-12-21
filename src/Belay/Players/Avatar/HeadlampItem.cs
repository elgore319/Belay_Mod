using System;
using UnityEngine;

namespace Belay.Players.Avatar
{
    /// <summary>
    /// Whether the local player carries the game's lamp: an item whose lamp module lights from the bag, following
    /// the camera like a headlamp. Teammates see a headlamp on the avatar while it does.
    /// </summary>
    public static class HeadlampItem
    {
        private static bool carries;
        private static float nextCheck;

        public static bool LocalCarries()
        {
            if (Time.unscaledTime < nextCheck)
            {
                return carries;
            }
            nextCheck = Time.unscaledTime + 0.5f;
            carries = false;
            try
            {
                Inventory inventory = Inventory.instance;
                if (inventory == null)
                {
                    return false;
                }
                foreach (Item item in inventory.GetItems(checkBag: true, checkHands: false, checkPouches: true))
                {
                    if (Lights(item))
                    {
                        return carries = true;
                    }
                }
            }
            catch (Exception)
            {
                carries = false;
            }
            return carries;
        }

        private static bool Lights(Item item)
        {
            if (item?.executionModules == null)
            {
                return false;
            }
            foreach (ItemExecutionModule module in item.executionModules)
            {
                if (module is ItemExecutionModule_Lamp lamp && lamp.showWhenInBag)
                {
                    return true;
                }
            }
            return false;
        }
    }
}
