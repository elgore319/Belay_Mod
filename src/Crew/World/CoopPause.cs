using Crew.Net;
using HarmonyLib;
using UnityEngine;

namespace Crew.World
{
    // Co-op pause doesn't stop the game, only local input
    public class CoopPause : MonoBehaviour
    {
        public static CoopPause Instance { get; private set; }

        // Our pause menu is open but the game keeps running
        public static bool SoftPaused { get; private set; }

        // The pause menu is up, whether or not the game is actually stopped
        public static bool InPauseMenu => CL_GameManager.gMan != null && (CL_GameManager.gMan.isPaused || SoftPaused);

        internal static bool InCoop => NetSession.Instance != null && NetSession.Instance.InLobby && CL_GameManager.IsInGame();

        private static int unpausedFrame = -1;
        private static bool lockedCamera;
        private static bool inputWasLocked;
        private static readonly AccessTools.FieldRef<ENT_Player, bool> CamLocked = AccessTools.FieldRefAccess<ENT_Player, bool>("camLocked");

        private void Awake()
        {
            Instance = this;
        }

        private void Update()
        {
            CL_GameManager gMan = CL_GameManager.gMan;
            if (SoftPaused && (gMan == null || gMan.pauseMenu == null || !gMan.pauseMenu.activeInHierarchy || !CL_GameManager.IsInGame()))
            {
                EndSoft();
            }
        }

        // Right after the game opened its pause menu: keep the world running
        internal static void Soften(CL_GameManager gMan)
        {
            gMan.isPaused = false;
            CL_GameManager.SetTimescale(1f);
            AudioListener.pause = false;
            if (!SoftPaused)
            {
                inputWasLocked = gMan.lockPlayerInput;
            }
            gMan.lockPlayerInput = true;
            SoftPaused = true;
            ENT_Player player = ENT_Player.playerObject;
            // Only lock if not already locked, or closing the menu frees terminals and cutscenes
            if (player != null && !lockedCamera && !CamLocked(player))
            {
                player.LockCamera();
                lockedCamera = true;
            }
        }

        internal static void EndSoft()
        {
            if (!SoftPaused)
            {
                return;
            }
            SoftPaused = false;
            CL_GameManager gMan = CL_GameManager.gMan;
            if (gMan != null)
            {
                gMan.lockPlayerInput = inputWasLocked || CommandConsole.IsConsoleVisible();
            }
            if (lockedCamera && ENT_Player.playerObject != null)
            {
                ENT_Player.playerObject.UnlockCamera();
            }
            lockedCamera = false;
            inputWasLocked = false;
        }

        internal static bool PausedThisFrame => unpausedFrame == Time.frameCount;

        internal static void MarkUnpaused()
        {
            unpausedFrame = Time.frameCount;
        }
    }

    [HarmonyPatch]
    internal static class CoopPausePatches
    {
        [HarmonyPatch(typeof(CL_GameManager), nameof(CL_GameManager.Pause))]
        [HarmonyPrefix]
        private static bool PausePrefix()
        {
            // Eat the key press, or the game reopens the menu this frame
            return !(CoopPause.SoftPaused || CoopPause.InCoop && CoopPause.PausedThisFrame);
        }

        [HarmonyPatch(typeof(CL_GameManager), nameof(CL_GameManager.Pause))]
        [HarmonyPostfix]
        private static void PausePostfix(CL_GameManager __instance)
        {
            if (CoopPause.InCoop && __instance.isPaused)
            {
                CoopPause.Soften(__instance);
            }
        }

        [HarmonyPatch(typeof(CL_GameManager), nameof(CL_GameManager.UnPause))]
        [HarmonyPostfix]
        private static void UnPausePostfix()
        {
            if (CoopPause.SoftPaused)
            {
                CoopPause.MarkUnpaused();
            }
            CoopPause.EndSoft();
        }
    }
}
