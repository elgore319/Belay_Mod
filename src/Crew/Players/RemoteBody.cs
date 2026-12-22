using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

namespace Crew.Players
{
    // The solid part of a teammate: a capsule you bump into, stand on and grip like a handhold
    public class RemoteBody : MonoBehaviour, Damageable
    {
        // The player's capsule, at the game's player scale
        public static float Radius => 0.32f * PlayerSize.Scale;
        public static float Height => 1.5f * PlayerSize.Scale;

        public RemotePlayer Owner { get; private set; }
        public CapsuleCollider Collider { get; private set; }
        public CL_Handhold Handhold { get; private set; }

        private Rigidbody body;
        private bool solid = true;
        private float nextPhysicsScan;
        private readonly HashSet<Collider> ignored = new HashSet<Collider>();
        private static readonly Collider[] nearby = new Collider[64];

        private const float ScanRadius = 3f;
        private const float ScanInterval = 0.1f;

        public static readonly List<RemoteBody> All = new List<RemoteBody>();

        public static RemoteBody Create(RemotePlayer owner)
        {
            var go = new GameObject("Body");
            go.transform.SetParent(owner.transform, false);
            go.layer = PlayerContact.BodyLayer;
            var result = go.AddComponent<RemoteBody>();
            result.Owner = owner;
            result.Build();
            World.PropSync.Instance?.OnBodyCreated(result);
            return result;
        }

        private void Build()
        {
            Collider = gameObject.AddComponent<CapsuleCollider>();
            Collider.radius = Radius;
            Collider.height = Height;
            Collider.direction = 1;

            body = gameObject.AddComponent<Rigidbody>();
            body.isKinematic = true;
            body.useGravity = false;
            body.interpolation = RigidbodyInterpolation.None;

            var tagger = gameObject.AddComponent<ObjectTagger>();
            tagger.tags = new List<string> { "Handhold", "Damageable" };

            Handhold = gameObject.AddComponent<CL_Handhold>();
            if (Handhold.activeEvent == null) Handhold.activeEvent = new UnityEvent();
            if (Handhold.stopEvent == null) Handhold.stopEvent = new UnityEvent();
            if (Handhold.hammerEvent == null) Handhold.hammerEvent = new UnityEvent();
            Handhold.useSharedHandholdMaterial = false;
            Handhold.canHammer = false;
            Handhold.secure = true;
            Handhold.dragMult = 8f;
            Handhold.strainRate = 1.25f;
        }

        private void OnEnable()
        {
            All.Add(this);
        }

        private void OnDisable()
        {
            All.Remove(this);
        }

        public void SetSolid(bool on)
        {
            if (solid == on)
            {
                return;
            }
            solid = on;
            if (!on && Handhold != null)
            {
                Handhold.ForceDropHands();
            }
            Collider.enabled = on;
            Handhold.active = on;
        }

        private void FixedUpdate()
        {
            if (Collider == null || !Collider.enabled || Time.time < nextPhysicsScan)
            {
                return;
            }
            nextPhysicsScan = Time.time + ScanInterval;
            int count = Physics.OverlapSphereNonAlloc(Collider.bounds.center, ScanRadius, nearby, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                Collider c = nearby[i];
                Rigidbody rb = c != null ? c.attachedRigidbody : null;
                if (rb == null || rb.isKinematic || rb == body || c.isTrigger || ignored.Contains(c) || c.GetComponent<RemoteBody>() != null)
                {
                    continue;
                }
                if (ENT_Player.playerObject != null && rb.transform.IsChildOf(ENT_Player.playerObject.transform))
                {
                    continue;
                }
                Physics.IgnoreCollision(Collider, c, true);
                ignored.Add(c);
            }
            if (ignored.Count > 512)
            {
                ignored.RemoveWhere(x => x == null);
            }
        }

        public static RemoteBody Of(Collider c)
        {
            return c != null ? c.GetComponent<RemoteBody>() : null;
        }

        public bool Damage(Damageable.DamageInfo info)
        {
            if (info == null || Owner == null)
            {
                return false;
            }
            bool fromLocalPlayer = info.sourceEntity != null && info.sourceEntity == ENT_Player.playerObject
                || info.sourceObject != null && ENT_Player.playerObject != null && info.sourceObject == ENT_Player.playerObject.gameObject
                || info.HasTag("player");
            if (!fromLocalPlayer)
            {
                return Bot.TestBot.Instance != null && Bot.TestBot.Instance.IsBot(Owner.SteamId)
                    && Bot.TestBot.Instance.Hurt(Owner.SteamId, info.amount, info.sourceObject != null ? info.sourceObject.name : "something", info.type);
            }
            Vector3 dir = info.direction.sqrMagnitude > 0.01f ? info.direction.normalized
                : Camera.main != null ? Camera.main.transform.forward : transform.forward;
            float strength = Mathf.Clamp(6f + info.amount * 2f, 6f, 14f);
            PlayerContact.Instance?.SendKnockback(Owner, dir, strength, "hammer");
            return true;
        }

        public bool Damage(float amount)
        {
            return Damage(Damageable.DamageInfo.CreateDamageInfo(amount));
        }

        public GameObject GetGameObject()
        {
            return gameObject;
        }
    }
}
