using Crew.Net;
using UnityEngine;

namespace Crew.Players
{
    // Lifting a teammate drains that hand's grip much faster and slows you on foot; run out and you drop them
    public class CarryStrain : MonoBehaviour
    {
        private const float ForceToVel = 0.1f;

        private const float GripDrain = 1.2f;
        private const float Drag = 0.12f;

        private void FixedUpdate()
        {
            if (NetSession.Instance == null || !NetSession.Instance.InLobby || !WorldSpace.Ready || !Plugin.SolidTeammates.Value)
            {
                return;
            }
            ENT_Player player = ENT_Player.playerObject;
            if (player == null || player.dead || CL_GameManager.gMan == null || CL_GameManager.gMan.isPaused)
            {
                return;
            }
            ENT_Player.Hand holding = null;
            bool otherOnWall = false;
            foreach (ENT_Player.Hand hand in player.hands)
            {
                if (hand == null || hand.interactState != ENT_Player.InteractType.hanging || hand.holdTarget == null)
                {
                    continue;
                }
                RemoteBody body = hand.holdTarget.GetComponent<RemoteBody>();
                if (body != null && body.Owner != null && !body.Owner.Ghost)
                {
                    holding = holding ?? hand;
                }
                else
                {
                    otherOnWall = true;
                }
            }
            if (holding == null)
            {
                return;
            }
            bool grounded = player.IsGrounded(true);
            if (!grounded && !otherOnWall)
            {
                return;
            }
            holding.DamageGripStrength(GripDrain * Time.fixedDeltaTime);
            if (grounded)
            {
                Vector3 v = player.GetVelocity();
                v.y = 0f;
                player.AddForce(-v * (Drag / ForceToVel));
            }
        }
    }
}
