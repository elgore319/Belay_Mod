using System.IO;
using Belay.Net;
using Belay.Players;
using HarmonyLib;
using Steamworks;
using UnityEngine;

namespace Belay.World
{
    /// <summary>
    /// Permanent level changes that used to happen on one PC only, now shared: breakable handholds
    /// (CL_Handhold_Breakable, anyone on it drops), shatter props (UT_ShatterProp), and item slots
    /// (UT_InsertableItem, except on terminals, which stay personal).
    /// </summary>
    public class LevelBreaks : MonoBehaviour
    {
        public static LevelBreaks Instance { get; private set; }

        internal static bool Applying;

        private void Awake()
        {
            Instance = this;
        }

        private void Start()
        {
            NetSession.Instance.On(PacketType.HandholdBroke, (o, r) => Apply<CL_Handhold_Breakable>(o, r.ReadString(), h => h.Break()));
            NetSession.Instance.On(PacketType.PropShattered, (o, r) => Apply<UT_ShatterProp>(o, r.ReadString(), p => p.Shatter()));
            NetSession.Instance.On(PacketType.ItemInserted, HandleInserted);
        }

        internal static bool Live => Instance != null && !Applying && NetSession.InLobbyRun;

        internal static void Share(PacketType type, Component c, string extra = null)
        {
            string id = ButtonSync.ObjectId(c);
            NetSession.Instance.Send(type, w =>
            {
                w.Write(id);
                if (extra != null) w.Write(extra);
            });
        }

        private static T FindById<T>(string id, bool inactive = false) where T : Component
            => IdLookup.Find<T>(id, inactive ? FindObjectsInactive.Include : FindObjectsInactive.Exclude);

        private static void Apply<T>(SteamId origin, string id, System.Action<T> act, bool inactive = false) where T : Component
        {
            if (origin == NetSession.LocalId || !WorldSpace.Ready)
            {
                return;
            }
            T c = FindById<T>(id, inactive);
            if (c == null)
            {
                return; // already gone here, or not built yet
            }
            Applying = true;
            try
            {
                act(c);
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning($"Couldn't apply a teammate's {typeof(T).Name} ({id}): {e.Message}");
            }
            finally
            {
                Applying = false;
            }
        }

        private void HandleInserted(SteamId origin, BinaryReader r)
        {
            string id = r.ReadString();
            string text = r.ReadString();
            if (text == InteractorMark)
            {
                Apply<UT_ItemInteractor>(origin, id, slot =>
                {
                    usedInteractors.RemoveWhere(u => u == null);
                    if (slot.disableOnInteract && !usedInteractors.Add(slot))
                    {
                        return; // already used here
                    }
                    ButtonSync.RunShared(() => slot.interactEvent?.Invoke(null), slot.interactEvent);
                    if (slot.disableOnInteract) slot.DisableObject();
                }, inactive: true); // some only switch on while the player holds an item up to them
                return;
            }
            Apply<UT_InsertableItem>(origin, id, slot =>
            {
                if (!slot.active || slot.hasBeenPressed)
                {
                    return;
                }
                slot.activeEvent?.Invoke();
                slot.interactEvent?.Invoke(text);
                slot.hasBeenPressed = true;
            });
        }

        // One use per slot each run: a teammate's replay never fires a slot twice.
        internal static readonly System.Collections.Generic.HashSet<UT_ItemInteractor> usedInteractors = new System.Collections.Generic.HashSet<UT_ItemInteractor>();

        // Rides the item-slot packet so older versions just ignore it.
        internal const string InteractorMark = "\u0001interactor";

        // Shops, lockers, vending and other personal machines keep their item slots to themselves.
        internal static bool Personal(Component c)
        {
            return OnTerminal(c) || c.GetComponentInParent<ENV_EquipmentLocker>() != null || c.GetComponentInParent<ENV_VendingMachine>() != null
                || c.GetComponentInParent<ENV_RoachTrader>() != null || c.GetComponentInParent<ENV_ArtifactDevice>() != null
                || c.GetComponentInParent<ENV_ItemPrinter>() != null || c.GetComponentInParent<ENV_Recycler>() != null
                || c.GetComponentInParent<ENV_Barterer>() != null || c.GetComponentInParent<ENV_ATM>() != null;
        }

        internal static bool OnTerminal(Component c) => c.GetComponentInParent<OS_Computer_Interface>() != null;
    }

    [HarmonyPatch]
    internal static class LevelBreakPatches
    {
        [HarmonyPatch(typeof(CL_Handhold_Breakable), nameof(CL_Handhold_Breakable.Break))]
        [HarmonyPrefix]
        private static void Break(CL_Handhold_Breakable __instance)
        {
            if (LevelBreaks.Live && __instance.gameObject.activeInHierarchy)
            {
                LevelBreaks.Share(PacketType.HandholdBroke, __instance);
            }
        }

        [HarmonyPatch(typeof(UT_ShatterProp), nameof(UT_ShatterProp.Shatter))]
        [HarmonyPrefix]
        private static void Shatter(UT_ShatterProp __instance, bool ___shattered)
        {
            if (LevelBreaks.Live && !___shattered)
            {
                LevelBreaks.Share(PacketType.PropShattered, __instance);
            }
        }

        [HarmonyPatch(typeof(UT_InsertableItem), nameof(UT_InsertableItem.Interact), new[] { typeof(Clickable.InteractionInfo) })]
        [HarmonyPrefix]
        private static void Insert(UT_InsertableItem __instance, Clickable.InteractionInfo info)
        {
            if (LevelBreaks.Live && !__instance.hasBeenPressed && !LevelBreaks.OnTerminal(__instance))
            {
                LevelBreaks.Share(PacketType.ItemInserted, __instance, info?.interactionString ?? "");
            }
        }

        [HarmonyPatch(typeof(UT_ItemInteractor), nameof(UT_ItemInteractor.Interact))]
        [HarmonyPrefix]
        private static void Interactor(UT_ItemInteractor __instance, Clickable.InteractionInfo info)
        {
            if (!LevelBreaks.Live || LevelBreaks.Personal(__instance) || !ButtonSync.Shareable(__instance, __instance.interactEvent))
            {
                return;
            }
            try
            {
                Item item = info?.hand?.GetHandItem()?.item;
                if (item == null || !info.hand.GetHandItem().CanDrop())
                {
                    return;
                }
                if (__instance.allowBlockedInteraction
                    && ((__instance.interactWhiteList != null && __instance.interactWhiteList.Count > 0 && !item.HasTagInList(__instance.interactWhiteList))
                        || (__instance.interactBlockList != null && __instance.interactBlockList.Count > 0 && item.HasTagInList(__instance.interactBlockList))))
                {
                    return;
                }
                if (__instance.disableOnInteract && !LevelBreaks.usedInteractors.Add(__instance))
                {
                    return;
                }
                LevelBreaks.Share(PacketType.ItemInserted, __instance, LevelBreaks.InteractorMark);
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("Couldn't share an item slot: " + e.Message);
            }
        }

        [HarmonyPatch(typeof(UT_InsertableItem), nameof(UT_InsertableItem.Interact), new System.Type[0])]
        [HarmonyPrefix]
        private static void InsertPlain(UT_InsertableItem __instance)
        {
            if (LevelBreaks.Live && !__instance.hasBeenPressed && !LevelBreaks.OnTerminal(__instance))
            {
                LevelBreaks.Share(PacketType.ItemInserted, __instance, "");
            }
        }
    }
}
