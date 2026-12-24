using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

namespace Crew.Rope
{
    public class RopeHold : CL_Handhold
    {
        public const float GripRadius = 0.07f;

        public TeamRope Rope { get; private set; }
        public int Segment { get; private set; }
        public CapsuleCollider Collider { get; private set; }

        private const float SwingClimb = 0f;

        public static RopeHold Create(TeamRope rope, int segment, int layer)
        {
            GameObject go = new GameObject("Crew_RopeHold_" + segment);
            go.transform.SetParent(rope.transform, false);
            go.layer = layer;

            CapsuleCollider col = go.AddComponent<CapsuleCollider>();
            col.radius = GripRadius;
            col.direction = 2;
            col.height = 0.5f;

            Rigidbody body = go.AddComponent<Rigidbody>();
            body.isKinematic = true;
            body.useGravity = false;

            ObjectTagger tagger = go.AddComponent<ObjectTagger>();
            tagger.tags = new List<string> { "Handhold" };

            RopeHold hold = go.AddComponent<RopeHold>();
            if (hold.activeEvent == null) hold.activeEvent = new UnityEvent();
            if (hold.stopEvent == null) hold.stopEvent = new UnityEvent();
            if (hold.hammerEvent == null) hold.hammerEvent = new UnityEvent();
            hold.useSharedHandholdMaterial = false;
            hold.canHammer = false;
            hold.secure = true;
            hold.dragMult = 10f;
            hold.Rope = rope;
            hold.Segment = segment;
            hold.Collider = col;
            return hold;
        }

        public override void Interact(Clickable.InteractionInfo info)
        {
            base.Interact(info);
            if (Rope != null && info != null && info.hand != null)
            {
                Rope.OnGrab(this, info.hand);
            }
        }

        public override void StopInteract(ENT_Player p, ENT_Player.Hand dropHand, string s = "")
        {
            if (Rope != null)
            {
                Rope.OnRelease(p, s == "jump");
            }
            base.StopInteract(p, dropHand, s);
        }

        public override float GetClimbMult()
        {
            return Rope != null && Rope.Swinging ? SwingClimb : climbMult;
        }
    }
}
