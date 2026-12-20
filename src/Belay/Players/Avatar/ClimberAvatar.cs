using BepInEx.Configuration;
using UnityEngine;

namespace Belay.Players.Avatar
{
    /// <summary>
    /// A teammate's visible body, built from <see cref="AvatarDesign"/> and posed each frame from the snapshot: IK
    /// arms to each hand, walking or dangling legs, head follows camera pitch, torso leans into the climb.
    /// </summary>
    public partial class ClimberAvatar
    {
        /// <summary>
        /// Player transform height above the soles. ENT_Player's position is the middle of its 1.5 m capsule, scaled
        /// by the game's player scale; the camera is 0.45 m (times that scale) above it.
        /// </summary>
        public static float FeetDrop => 0.75f * PlayerSize.Scale;

        /// <summary>
        /// Fits the design to the game's capsule so the eyes sit at the player's camera (1.2 m above the soles
        /// before the player scale, 1.8 m after it) and hands are in reach.
        /// </summary>
        public static float Scale => ShrinkToCamera * PlayerSize.Scale;

        /// <summary>Design-to-capsule size before the player scale. Was 0.83, which put the camera at the chest.</summary>
        public const float ShrinkToCamera = 0.725f;

        /// <summary>How much of its own texture the avatar shows with no light on it, like the game's world.</summary>
        public const float SelfLight = 0.55f;

        private static ConfigEntry<bool> headlamps;
        private static ConfigEntry<bool> heldItems;

        /// <summary>Teammates hold a copy of the item in their hand.</summary>
        public static bool HeldItemsEnabled
        {
            get
            {
                if (heldItems == null && Plugin.Instance != null)
                {
                    heldItems = Plugin.Instance.Config.Bind("Avatars", "ShowHeldItems", true,
                        "Show the item each teammate is holding in their avatar's hand.");
                }
                return heldItems == null || heldItems.Value;
            }
        }


        public static bool HeadlampsEnabled
        {
            get
            {
                if (headlamps == null && Plugin.Instance != null)
                {
                    headlamps = Plugin.Instance.Config.Bind("Avatars", "Headlamps", true,
                        "Teammates' helmet lamps light the area in front of them.");
                }
                return headlamps == null || headlamps.Value;
            }
        }

        private static Mesh packMesh, packLidMesh;
        private static readonly Mesh[] headMeshes = new Mesh[AvatarDesign.HeadStyles];
        private static readonly Mesh[] lookHeads = new Mesh[LoreLooks.Count];
        private static readonly Mesh[] lookExtras = new Mesh[LoreLooks.Count];
        // Each head's headlamp, shown only while the player carries the game's lamp.
        private static readonly Mesh[] headLamps = new Mesh[AvatarDesign.HeadStyles];
        private static readonly Mesh[] lookLamps = new Mesh[LoreLooks.Count];
        private static Mesh torsoMesh, upperArmMesh, forearmMesh, thighMesh, shinMesh, bootMesh;
        private static Mesh fistLeft, fistRight, openLeft, openRight;
        private static Shader litShader;

        private readonly Transform root;
        private readonly Transform torso, head, extra, lampGear;
        private readonly Limb leftArm, rightArm, leftLeg, rightLeg;
        private readonly Transform leftBoot, rightBoot;
        private readonly Transform leftFist, rightFist, leftOpen, rightOpen;
        private readonly Transform pack, packLid;
        private readonly Material[] materials;
        private readonly Color color;
        private Outfit outfit;
        private readonly Material[] leftHandMaterials, rightHandMaterials;
        private readonly Light lamp;
        private float packOut;
        private readonly Vector3[] idleHandOffset = new Vector3[2];
        private readonly float[] reachBlend = new float[2];
        // Animation blending: how far into the falling pose the body is (0..1), how long the feet have
        // been back on the ground, and the knee dip left over from a landing.
        private float airBlend;
        private float groundedTime;
        private float landDip;
        private float fallSpeed;
        private bool wasAirborne;

        private Quaternion torsoRotation = Quaternion.identity;
        private float bodyYaw;
        private float walkPhase;
        private float walkAmount;
        private Vector3 leftFoot, rightFoot;
        private bool posed;
        private float crouchAmount;
        private Vector3 wallPush;
        private float frontWall = 1f;
        private readonly PlayerAction[] actions = new PlayerAction[2];
        private readonly float[] actionStart = new float[2];
        private readonly ActionAnimations.Sample[] actionPose = new ActionAnimations.Sample[2];
        private readonly string[] actionItem = new string[2];

        /// <summary>Plays an item action (a hammer swing, setting a piton...) on one arm.</summary>
        public void PlayAction(int hand, PlayerAction action)
        {
            if (hand < 0 || hand > 1)
            {
                return;
            }
            actions[hand] = action;
            actionStart[hand] = Time.unscaledTime;
        }

        /// <summary>Where the rope clips in: the harness belay loop.</summary>
        public Vector3 RopeAnchor { get; private set; }

        /// <summary>Top of the helmet, for name tags.</summary>
        public Vector3 HeadTop { get; private set; }

        public ClimberAvatar(Transform parent, Color color)
        {
            EnsureMeshes();
            this.color = color;
            materials = MakeMaterials(color);
            leftHandMaterials = (Material[])materials.Clone();
            rightHandMaterials = (Material[])materials.Clone();

            root = new GameObject("Climber").transform;
            root.SetParent(parent, false);

            torso = Part("Torso", torsoMesh, materials);
            head = Part("Head", headMeshes[0], materials);
            // A lore look's coat, tool belt or growths, worn over the torso and moving with it.
            extra = Part("Extra", null, materials);
            extra.SetParent(torso, false);
            extra.localScale = Vector3.one;
            extra.gameObject.SetActive(false);
            pack = Part("Pack", packMesh, materials);
            packLid = Part("PackLid", packLidMesh, materials);
            leftArm = new Limb(Part("LeftUpperArm", upperArmMesh, materials), Part("LeftForearm", forearmMesh, materials),
                AvatarDesign.UpperArm * Scale, AvatarDesign.Forearm * Scale);
            rightArm = new Limb(Part("RightUpperArm", upperArmMesh, materials), Part("RightForearm", forearmMesh, materials),
                AvatarDesign.UpperArm * Scale, AvatarDesign.Forearm * Scale);
            leftLeg = new Limb(Part("LeftThigh", thighMesh, materials), Part("LeftShin", shinMesh, materials),
                AvatarDesign.Thigh * Scale, AvatarDesign.Shin * Scale);
            rightLeg = new Limb(Part("RightThigh", thighMesh, materials), Part("RightShin", shinMesh, materials),
                AvatarDesign.Thigh * Scale, AvatarDesign.Shin * Scale);
            leftBoot = Part("LeftBoot", bootMesh, materials);
            rightBoot = Part("RightBoot", bootMesh, materials);
            leftFist = Part("LeftFist", fistLeft, materials);
            rightFist = Part("RightFist", fistRight, materials);
            leftOpen = Part("LeftHand", openLeft, materials);
            rightOpen = Part("RightHand", openRight, materials);

            lampGear = Part("HeadlampGear", headLamps[0], materials);
            lampGear.SetParent(head, false);
            lampGear.localScale = Vector3.one;
            lampGear.gameObject.SetActive(false);

            var lampObject = new GameObject("Headlamp");
            lampObject.transform.SetParent(head, false);
            lampObject.transform.localPosition = new Vector3(0, 0.215f, 0.17f);
            lampObject.transform.localRotation = Quaternion.Euler(12f, 0, 0);
            lamp = lampObject.AddComponent<Light>();
            lamp.type = LightType.Spot;
            lamp.range = 14f;
            lamp.spotAngle = 55f;
            lamp.intensity = 1.6f;
            lamp.color = new Color(1f, 0.93f, 0.8f);
            lamp.shadows = LightShadows.None;
        }

        /// <summary>Dresses the climber in a teammate's outfit choice. Cheap when nothing changed.</summary>
        public void Wear(Outfit wanted)
        {
            if (wanted.Same(outfit))
            {
                return;
            }
            outfit = wanted;
            bool lore = LoreLooks.Valid(wanted.Look);
            head.GetComponent<MeshFilter>().sharedMesh = lore
                ? lookHeads[wanted.Look]
                : headMeshes[Mathf.Clamp(wanted.Headgear, 0, headMeshes.Length - 1)];
            lampGear.GetComponent<MeshFilter>().sharedMesh = lore
                ? lookLamps[wanted.Look]
                : headLamps[Mathf.Clamp(wanted.Headgear, 0, headLamps.Length - 1)];
            extra.GetComponent<MeshFilter>().sharedMesh = lore ? lookExtras[wanted.Look] : null;
            extra.gameObject.SetActive(lore);
            modelKind = ModelFor(wanted);
            Paint(materials, LoreLooks.Recipes(wanted.Look, color, Swatch(wanted.Jacket), Swatch(wanted.Hat), Swatch(wanted.Pants), Swatch(wanted.Pack)));
        }

        private static Color? Swatch(int index)
        {
            return index > 0 && index < Outfits.Colors.Length ? Outfits.Colors[index].Color : (Color?)null;
        }

        public void SetVisible(bool visible)
        {
            if (root.gameObject.activeSelf != visible)
            {
                root.gameObject.SetActive(visible);
            }
            model?.SetVisible(visible);
        }

        /// <summary>The climber's joints as last posed, for a game model that copies the pose.</summary>
        public struct Skeleton
        {
            public Vector3 Pelvis;
            public Quaternion Torso, Head;
            public Vector3 LeftHand, RightHand, LeftElbow, RightElbow, LeftFoot, RightFoot, LeftKnee, RightKnee;
        }

        public Skeleton Bones => new Skeleton
        {
            Pelvis = torso.position, Torso = torso.rotation, Head = head.rotation,
            LeftHand = leftArm.Tip, RightHand = rightArm.Tip, LeftElbow = leftArm.Bend, RightElbow = rightArm.Bend,
            LeftFoot = leftLeg.Tip, RightFoot = rightLeg.Tip, LeftKnee = leftLeg.Bend, RightKnee = rightLeg.Bend,
        };

        // A game model worn instead of the climber (Roach Mode's giant roach, zombie and Soach looks).
        private GameModelAvatar model;
        private string modelKind;
        private bool climberHidden;
        private float nextHideCheck;

        /// <summary>Which game model the outfit calls for, or null for our own climber.</summary>
        private static string ModelFor(Outfit o)
        {
            if (o.Roach)
            {
                return GameModelAvatar.GiantRoach;
            }
            string game = LoreLooks.Valid(o.Look) ? LoreLooks.All[o.Look].Model : null;
            if (game != null || !NewModelsEnabled)
            {
                return game;
            }
            // A newer, detailed model for this look, when one ships with the mod; else our built-in climber.
            string packed = LoreLooks.PackedName(LoreLooks.Valid(o.Look) ? o.Look : LoreLooks.Climber);
            return packed != null && PackedModel.Has(packed) ? GameModelAvatar.PackedPrefix + packed : null;
        }

        private static ConfigEntry<bool> newModels;

        /// <summary>Teammates wear the newer detailed models where a look has one (off: the original built-in models).</summary>
        public static bool NewModelsEnabled
        {
            get
            {
                if (newModels == null && Plugin.Instance != null)
                {
                    newModels = Plugin.Instance.Config.Bind("Avatars", "NewModels", true,
                        "Draw teammates with the newer detailed models where a look has one. Off: the original built-in models.");
                }
                return newModels == null || newModels.Value;
            }
        }

        private void UpdateModel(Vector3 position, Vector3 velocity, bool hanging, float dt)
        {
            if (modelKind != (model != null ? model.Kind : null))
            {
                modelReform?.End(); // it was growing the old model
                modelReform = null;
                model?.Destroy();
                model = modelKind != null ? GameModelAvatar.Create(modelKind, root.parent) : null;
            }
            bool useModel = model != null;
            if (useModel)
            {
                model.SetVisible(root.gameObject.activeInHierarchy);
                model.Follow(Bones, position + Vector3.down * FeetDrop, bodyYaw, velocity, hanging, dt);
            }
            if (useModel != climberHidden || (useModel && Time.unscaledTime >= nextHideCheck))
            {
                climberHidden = useModel;
                nextHideCheck = Time.unscaledTime + 1f;
                foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true))
                {
                    // The revive on a game model draws its bones and muscle from here.
                    if (modelReform == null || !r.transform.IsChildOf(modelReform.Holder))
                    {
                        r.enabled = !useModel;
                    }
                }
                lamp.gameObject.SetActive(!useModel);
            }
        }

        /// <summary>
        /// Poses the climber. <paramref name="position"/> is the player transform position, hands are world
        /// positions, <paramref name="velocity"/> is m/s.
        /// </summary>
        public void Pose(Vector3 position, float yaw, float pitch, Vector3 leftHand, Vector3 rightHand,
            bool leftGrip, bool rightGrip, Vector3 velocity, bool inventoryOpen, float dt,
            string leftHandSkin = null, string rightHandSkin = null, string leftItem = null, string rightItem = null,
            bool crouched = false, bool headlamp = false)
        {
            bool hanging = leftGrip || rightGrip;
            float actionLean = 0f;
            for (int i = 0; i < 2; i++)
            {
                // Putting the item away (or swapping it) ends a charge; a toss plays out after the item has left.
                string item = i == 0 ? leftItem : rightItem;
                if (item != actionItem[i])
                {
                    actionItem[i] = item;
                    if (actions[i] == PlayerAction.Charge)
                    {
                        actions[i] = PlayerAction.None;
                    }
                }
                bool busy = inventoryOpen || (i == 0 ? leftGrip : rightGrip);
                float elapsed = Time.unscaledTime - actionStart[i];
                if (busy || !ActionAnimations.Playing(actions[i], elapsed))
                {
                    actions[i] = PlayerAction.None;
                    actionPose[i] = default;
                    continue;
                }
                actionPose[i] = ActionAnimations.Evaluate(actions[i], elapsed);
                actionLean += actionPose[i].Lean * actionPose[i].Weight;
            }
            Vector3 flat = new Vector3(velocity.x, 0, velocity.z);
            float speed = flat.magnitude;
            // Airborne starts at a clear vertical speed and ends only once it has mostly died away, so
            // a bumpy run down a slope or the top of a jump doesn't flick between poses.
            bool airborne = !hanging && Mathf.Abs(velocity.y) > (wasAirborne ? 1.2f : 2.5f);
            bool grounded = !hanging && !airborne;
            float follow = posed ? 1f - Mathf.Exp(-10f * dt) : 1f;
            if (airborne)
            {
                fallSpeed = Mathf.Max(fallSpeed, -velocity.y);
            }
            else if (wasAirborne && grounded && posed)
            {
                // Touchdown: the knees soak up the landing, more after a longer drop.
                landDip = Mathf.Max(landDip, Mathf.Clamp((fallSpeed - 2f) * 0.018f, 0f, 0.12f));
            }
            if (!airborne)
            {
                fallSpeed = 0f;
            }
            wasAirborne = airborne;
            airBlend = posed ? Mathf.MoveTowards(airBlend, airborne ? 1f : 0f, dt / 0.18f) : (airborne ? 1f : 0f);
            groundedTime = grounded ? groundedTime + dt : 0f;
            landDip = Mathf.MoveTowards(landDip, 0f, dt * 0.45f);

            // Crouching halves the game's capsule (the camera drops 0.75 m), so the avatar kneels down
            // with it instead of sticking its head through vent ceilings.
            float crouchTarget = crouched && !hanging ? 1f : 0f;
            crouchAmount = posed ? Mathf.MoveTowards(crouchAmount, crouchTarget, dt / 0.25f) : crouchTarget;
            float c = crouchAmount * crouchAmount * (3f - 2f * crouchAmount);

            // Body yaw trails the camera so head turns don't snap the body. On a wall it faces the holds instead.
            float bodyTarget = yaw;
            bool facingHolds = false;
            if (hanging)
            {
                Vector3 grip = leftGrip && rightGrip ? (leftHand + rightHand) * 0.5f : leftGrip ? leftHand : rightHand;
                Vector3 toGrip = grip - position;
                toGrip.y = 0f;
                if (toGrip.sqrMagnitude > 0.01f)
                {
                    bodyTarget = Mathf.Atan2(toGrip.x, toGrip.z) * Mathf.Rad2Deg;
                    facingHolds = true;
                }
            }
            bodyYaw = posed ? Mathf.LerpAngle(bodyYaw, bodyTarget, 1f - Mathf.Exp(-6f * dt)) : bodyTarget;
            if (!facingHolds && Mathf.Abs(Mathf.DeltaAngle(bodyYaw, yaw)) > 60f)
            {
                bodyYaw = yaw - Mathf.Sign(Mathf.DeltaAngle(bodyYaw, yaw)) * 60f;
            }
            Quaternion yawRotation = Quaternion.Euler(0, bodyYaw, 0);
            Vector3 forward = yawRotation * Vector3.forward;
            Vector3 right = yawRotation * Vector3.right;

            // Keep the body out of nearby walls: the game's capsule (0.3 m radius) never enters them,
            // but the backpack, shoulders and a lagging smoothed position can.
            Vector3 push = WallPush(position, forward, right, c);
            wallPush = posed ? Vector3.Lerp(wallPush, push, 1f - Mathf.Exp(-12f * dt)) : push;
            position += wallPush;
            frontWall = hanging ? Mathf.Min(
                    WorldProbe.Distance(position + Vector3.down * 0.35f, forward, 0.8f),
                    WorldProbe.Distance(position + Vector3.down * 0.65f, forward, 0.8f))
                : 0.8f;

            // Walk cycle.
            walkAmount = Mathf.MoveTowards(walkAmount, grounded ? Mathf.Clamp01(speed / 3f) : 0f, dt * 4f);
            walkPhase += dt * (grounded ? Mathf.Clamp(speed, 0f, 8f) * 2.4f : 0f);
            float bob = grounded ? Mathf.Abs(Mathf.Sin(walkPhase)) * 0.03f * walkAmount : 0f;

            // Torso: lean into the walk, lean toward the hold when hanging, a share of the look pitch.
            float signedPitch = Mathf.DeltaAngle(0f, pitch);
            float lean = Mathf.Clamp(signedPitch * 0.15f, -8f, 10f);
            float roll = 0f;
            if (grounded)
            {
                lean += Vector3.Dot(flat, forward) * 2.2f;
            }
            else if (hanging)
            {
                lean -= 6f;
                if (leftGrip != rightGrip)
                {
                    roll = leftGrip ? 9f : -9f;
                }
            }
            else
            {
                lean -= 10f;
            }
            lean += Mathf.Clamp(actionLean, -10f, 16f);
            Quaternion torsoTarget = yawRotation * Quaternion.Euler(Mathf.Clamp(lean, -20f, 24f) + 60f * c, 0, roll);
            torsoRotation = posed ? Quaternion.Slerp(torsoRotation, torsoTarget, follow) : torsoTarget;

            Vector3 pelvis = position + Vector3.up * (AvatarDesign.PelvisHeight * Scale - FeetDrop + bob - 0.5f * c - landDip)
                - forward * (0.12f * c);
            torso.SetPositionAndRotation(pelvis, torsoRotation);
            RopeAnchor = pelvis + torsoRotation * (new Vector3(0, -AvatarDesign.HarnessLoopDrop - 0.02f, 0.13f) * Scale);

            // Backpack: rides on the back, and swings round to be held open in front while the
            // teammate is looking through their inventory.
            packOut = posed ? Mathf.MoveTowards(packOut, inventoryOpen ? 1f : 0f, dt / 0.4f) : (inventoryOpen ? 1f : 0f);
            float e = packOut * packOut * (3f - 2f * packOut);
            Vector3 backPosition = pelvis + torsoRotation * (AvatarDesign.PackOnBack * Scale);
            Quaternion backRotation = torsoRotation * Quaternion.Euler(0, 180f, 0);
            Vector3 frontPosition = pelvis + torsoRotation * (new Vector3(0, 0.26f, 0.44f) * Scale);
            Quaternion frontRotation = torsoRotation * Quaternion.Euler(-30f, 0, 0);
            float arc = Mathf.Sin(e * Mathf.PI);
            Vector3 packPosition = Vector3.Lerp(backPosition, frontPosition, e)
                + torsoRotation * (new Vector3(0.38f * arc, 0.06f * arc, 0) * Scale);
            Quaternion packRotation = Quaternion.Slerp(backRotation, torsoRotation * Quaternion.Euler(0, 90f, 0), Mathf.Clamp01(e * 2f));
            if (e > 0.5f)
            {
                packRotation = Quaternion.Slerp(torsoRotation * Quaternion.Euler(0, 90f, 0), frontRotation, (e - 0.5f) * 2f);
            }
            pack.SetPositionAndRotation(packPosition, packRotation);
            packLid.SetPositionAndRotation(pack.TransformPoint(AvatarDesign.PackLidHinge), packRotation * Quaternion.Euler(-115f * e, 0, 0));
            if (e > 0.01f)
            {
                // Both hands hold the sides of the pack.
                leftHand = Vector3.Lerp(leftHand, pack.TransformPoint(new Vector3(0.17f, -0.03f, 0.07f)), e);
                rightHand = Vector3.Lerp(rightHand, pack.TransformPoint(new Vector3(-0.17f, -0.03f, 0.07f)), e);
                leftGrip |= e > 0.5f;
                rightGrip |= e > 0.5f;
                signedPitch = Mathf.Lerp(signedPitch, 40f, e);
            }

            // Head looks where the camera looks.
            Vector3 neck = pelvis + torsoRotation * (new Vector3(0, AvatarDesign.NeckHeight, 0.01f) * Scale);
            float headYaw = bodyYaw + Mathf.Clamp(Mathf.DeltaAngle(bodyYaw, yaw), -80f, 80f);
            Quaternion headRotation = Quaternion.Euler(Mathf.Clamp(signedPitch, -75f, 75f) * 0.85f, headYaw, 0);
            head.SetPositionAndRotation(neck, headRotation);
            HeadTop = neck + Vector3.up * (0.3f * AvatarDesign.HeadScale * Scale);
            // No one starts with a headlamp: it shows (and lights) while the player carries the game's lamp.
            if (lampGear.gameObject.activeSelf != headlamp)
            {
                lampGear.gameObject.SetActive(headlamp);
            }
            bool lampOn = HeadlampsEnabled && headlamp;
            if (lamp.enabled != lampOn)
            {
                lamp.enabled = lampOn;
            }

            // Arms reach to the synced hand positions.
            ApplyHandSkin(0, leftHandSkin, leftHandMaterials, leftFist, leftOpen);
            ApplyHandSkin(1, rightHandSkin, rightHandMaterials, rightFist, rightOpen);
            bool leftHolds = Hold(0, inventoryOpen ? null : leftItem, leftFist);
            bool rightHolds = Hold(1, inventoryOpen ? null : rightItem, rightFist);
            float flailArms = Mathf.Clamp01((Mathf.Abs(velocity.y) - 2.5f) / 6f);
            Quaternion look = Quaternion.Euler(Mathf.Clamp(signedPitch, -89f, 89f), yaw, 0);
            Vector3 eye = position + Vector3.up * ((0.45f - 0.75f * c) * PlayerSize.Scale);
            bool holdingPack = packOut > 0.01f;
            PoseArm(0, leftArm, -1f, pelvis, leftHand, leftGrip, leftHolds, holdingPack, eye, look, dt, leftFist, leftOpen, flailArms);
            PoseArm(1, rightArm, 1f, pelvis, rightHand, rightGrip, rightHolds, holdingPack, eye, look, dt, rightFist, rightOpen, flailArms);

            // Legs.
            float ground = position.y - FeetDrop + AvatarDesign.AnkleHeight * Scale;
            Vector3 moveDir = speed > 0.1f ? flat / speed : forward;
            Vector3 hipLeft = pelvis + yawRotation * (new Vector3(-AvatarDesign.HipWidth, -0.07f, 0) * Scale);
            Vector3 hipRight = pelvis + yawRotation * (new Vector3(AvatarDesign.HipWidth, -0.07f, 0) * Scale);
            Vector3 targetLeft, targetRight;
            if (grounded)
            {
                float stride = 0.28f * walkAmount * (1f - 0.5f * c);
                // Crouched: knees down, feet tucked back behind the hips.
                Vector3 tuck = -forward * (0.3f * c);
                targetLeft = StepTarget(hipLeft, ground, moveDir, stride, walkPhase) + tuck;
                targetRight = StepTarget(hipRight, ground, moveDir, stride, walkPhase + Mathf.PI) + tuck;
            }
            else
            {
                // Dangle below the hips, one knee drawn up like a climber feeling for a foothold, and
                // swing against the motion so the legs have some weight.
                float legLength = (AvatarDesign.Thigh + AvatarDesign.Shin) * Scale;
                Vector3 swing = Vector3.ClampMagnitude(-velocity * 0.06f, 0.35f);
                if (hanging)
                {
                    // Feet stay on our side of the wall in front: at most up against it.
                    float room = Mathf.Max(0f, frontWall - 0.12f);
                    targetLeft = hipLeft + Vector3.down * (legLength * Mathf.Lerp(0.78f, 0.9f, WallNear())) + forward * Mathf.Min(0.22f, room) - right * 0.04f + swing;
                    targetRight = hipRight + Vector3.down * (legLength * 0.95f) + forward * Mathf.Min(0.05f, room) + right * 0.03f + swing;
                }
                else
                {
                    // Legs kick harder the faster the fall.
                    float flail = Mathf.Clamp(Mathf.Abs(velocity.y) / 6f, 0.5f, 1.5f);
                    float kick = Mathf.Sin(Time.time * 9f) * 0.08f * flail;
                    targetLeft = hipLeft + Vector3.down * (legLength * 0.8f) + forward * (0.15f + kick) - right * 0.08f + swing;
                    targetRight = hipRight + Vector3.down * (legLength * 0.85f) + forward * (0.05f - kick) + right * 0.08f + swing;
                }
            }
            // Planted feet track their steps exactly, except just after landing or letting go of the
            // wall, when they swing down to the floor instead of teleporting there.
            float footFollow = grounded
                ? (groundedTime > 0.2f ? 1f : 1f - Mathf.Exp(-18f * dt))
                : 1f - Mathf.Exp(-8f * dt);
            leftFoot = posed ? Vector3.Lerp(leftFoot, targetLeft, footFollow) : targetLeft;
            rightFoot = posed ? Vector3.Lerp(rightFoot, targetRight, footFollow) : targetRight;

            // Knees bend forward, or out to the sides (frog legs) when a wall is right in front, and
            // down to the floor when crouched.
            float near = hanging ? WallNear() : 0f;
            Vector3 kneeHint = forward * (0.6f * (1f - near) + 0.1f * near) + Vector3.down * (0.4f * c);
            Vector3 ankleLeft = leftLeg.Solve(hipLeft, leftFoot, hipLeft + kneeHint - right * (0.1f + 0.5f * near), forward, false);
            Vector3 ankleRight = rightLeg.Solve(hipRight, rightFoot, hipRight + kneeHint + right * (0.1f + 0.5f * near), forward, false);
            // Toes point down when the feet are off the ground.
            Quaternion bootRotation = grounded ? yawRotation : yawRotation * Quaternion.Euler(35f, 0, 0);
            leftBoot.SetPositionAndRotation(ankleLeft, Quaternion.Slerp(leftBoot.rotation, bootRotation, posed ? follow : 1f));
            rightBoot.SetPositionAndRotation(ankleRight, Quaternion.Slerp(rightBoot.rotation, bootRotation, posed ? follow : 1f));

            posed = true;
            UpdateCoat(dt);
            UpdateModel(position, velocity, hanging, dt);
        }

        /// <summary>0 with open space in front of the legs, 1 with a wall right against them.</summary>
        private float WallNear()
        {
            return Mathf.Clamp01((0.6f - frontWall) / 0.3f);
        }

        /// <summary>
        /// Offset that keeps the body's outline (chest, pack, shoulders) out of walls, probed at chest and hip
        /// height.
        /// </summary>
        private static Vector3 WallPush(Vector3 center, Vector3 forward, Vector3 right, float crouch)
        {
            Vector3 total = Vector3.zero;
            float chest = Mathf.Lerp(0.2f, -0.35f, crouch);
            for (int h = 0; h < 2; h++)
            {
                Vector3 origin = center + Vector3.up * (h == 0 ? chest : -0.25f);
                for (int d = 0; d < 4; d++)
                {
                    Vector3 dir = d == 0 ? forward : d == 1 ? -forward : d == 2 ? right : -right;
                    float extent = d == 0 ? (crouch > 0.5f ? 0.4f : 0.2f) : d == 1 ? 0.3f : 0.26f;
                    if (WorldProbe.Cast(origin, dir, extent, out RaycastHit hit))
                    {
                        Vector3 normal = hit.normal;
                        normal.y = 0f;
                        if (normal.sqrMagnitude > 0.01f)
                        {
                            Vector3 away = normal.normalized * (extent - hit.distance);
                            // Several probes can see the same wall; keep the largest push along it.
                            float along = Vector3.Dot(total, normal.normalized);
                            if (along < away.magnitude)
                            {
                                total += normal.normalized * (away.magnitude - Mathf.Max(0f, along));
                            }
                        }
                    }
                }
            }
            return Vector3.ClampMagnitude(total, 0.25f);
        }

        /// <summary>Dresses a hand in the teammate's glove cosmetic, or our own glove when there is none.</summary>
        private readonly string[] heldNames = new string[2];
        private readonly GameObject[] heldModels = new GameObject[2];

        /// <summary>
        /// Puts the teammate's held item in the fist (its world model, held by the handle). True if the hand holds
        /// something.
        /// </summary>
        private bool Hold(int hand, string item, Transform fist)
        {
            item = string.IsNullOrEmpty(item) || !HeldItemsEnabled ? null : item;
            if (item != heldNames[hand])
            {
                if (heldModels[hand] != null)
                {
                    UnityEngine.Object.Destroy(heldModels[hand]);
                    heldModels[hand] = null;
                }
                heldNames[hand] = item;
                if (item != null)
                {
                    GameObject model = HeldItems.Create(item);
                    if (model != null)
                    {
                        // Gripped by the handle, out of the thumb side, at hand size (see HeldGrip).
                        Matrix4x4 inFist = HeldGrip.InFist(hand == 0, item, HeldItems.LengthOf(item), Scale);
                        model.transform.SetParent(fist, false);
                        model.transform.localPosition = inFist.GetColumn(3);
                        model.transform.localRotation = inFist.rotation;
                        model.transform.localScale = inFist.lossyScale;
                        SetLayerRecursive(model.transform, fist.gameObject.layer);
                        heldModels[hand] = model;
                    }
                }
            }
            return item != null;
        }

        private static void SetLayerRecursive(Transform t, int layer)
        {
            t.gameObject.layer = layer;
            for (int i = 0; i < t.childCount; i++)
            {
                SetLayerRecursive(t.GetChild(i), layer);
            }
        }

        private void ApplyHandSkin(int hand, string skin, Material[] handMaterials, Transform fist, Transform open)
        {
            Material glove = HandSkinMaterials.For(skin, hand, litShader) ?? materials[Slot.Glove];
            if (handMaterials[Slot.Glove] == glove)
            {
                return;
            }
            handMaterials[Slot.Glove] = glove;
            fist.GetComponent<MeshRenderer>().sharedMaterials = handMaterials;
            open.GetComponent<MeshRenderer>().sharedMaterials = handMaterials;
        }

        /// <summary>
        /// Poses one arm. A hand on a hold always reaches it, stretching if needed. A free hand rests at the side
        /// and only follows the synced hand (the first-person view model) when it moves away from its usual spot,
        /// without stretching.
        /// </summary>
        private void PoseArm(int index, Limb arm, float side, Vector3 pelvis, Vector3 hand, bool grip, bool holdsItem, bool holdingPack,
            Vector3 eye, Quaternion look, float dt, Transform fist, Transform open, float flail)
        {
            Vector3 shoulder = pelvis + torsoRotation * (new Vector3(side * AvatarDesign.ShoulderWidth, AvatarDesign.ShoulderHeight - 0.02f, 0) * Scale);
            float reach = (AvatarDesign.UpperArm + AvatarDesign.Forearm) * Scale;

            Vector3 viewOffset = Quaternion.Inverse(look) * (hand - eye);
            float reaching = 0f;
            if (!grip && !holdingPack)
            {
                if (idleHandOffset[index] == Vector3.zero)
                {
                    idleHandOffset[index] = viewOffset;
                }
                float away = (viewOffset - idleHandOffset[index]).magnitude;
                reaching = Mathf.Clamp01((away - 0.12f) / 0.15f);
                // Learn the resting spot slowly, and only while the hand is near it.
                if (reaching < 0.5f)
                {
                    idleHandOffset[index] = Vector3.Lerp(idleHandOffset[index], viewOffset, 1f - Mathf.Exp(-0.5f * dt));
                }
            }
            float target = grip || holdingPack ? 1f : reaching;
            reachBlend[index] = posed ? Mathf.MoveTowards(reachBlend[index], target, dt * (target > reachBlend[index] ? 6f : 3f)) : target;

            // Relaxed: hanging by the side, a little forward, swinging opposite the legs; raised when
            // falling (higher and wider on a long drop), blended so the arms lift and settle gradually.
            Vector3 walkRest = new Vector3(side * 0.07f, -0.5f, 0.06f + Mathf.Sin(walkPhase + (side > 0 ? 0f : Mathf.PI)) * 0.14f * walkAmount);
            Vector3 fallRest = new Vector3(side * (0.28f + 0.08f * flail), -0.25f + 0.15f * flail, 0.12f)
                + new Vector3(0f, Mathf.Sin(Time.time * 7f + side) * 0.05f * flail, 0f);
            float a = airBlend * airBlend * (3f - 2f * airBlend);
            Vector3 rest = Vector3.Lerp(walkRest, fallRest, a);
            Vector3 restHand = shoulder + torsoRotation * (rest * Scale);
            if (!grip && !holdingPack)
            {
                // A free reach never stretches the arm.
                Vector3 fromShoulder = hand - shoulder;
                if (fromShoulder.magnitude > reach)
                {
                    hand = shoulder + fromShoulder.normalized * reach;
                }
            }
            hand = Vector3.Lerp(restHand, hand, reachBlend[index]);

            // An item action (swing, piton, toss...) takes the hand along its motion, aimed where the player looks.
            ActionAnimations.Sample action = actionPose[index];
            float wristBend = 0f;
            if (action.Weight > 0f && !grip && !holdingPack)
            {
                Quaternion aim = Quaternion.Slerp(Quaternion.Euler(0f, look.eulerAngles.y, 0f), look, 0.6f);
                Vector3 offset = aim * (new Vector3(side * action.Hand.x, action.Hand.y, action.Hand.z) * Scale);
                Vector3 mouth = eye + Vector3.up * -0.1f;
                Vector3 actionHand = (action.AtMouth ? mouth : shoulder) + offset;
                hand = Vector3.Lerp(hand, actionHand, action.Weight);
                wristBend = action.Wrist * action.Weight;
            }

            Vector3 toHand = hand - shoulder;
            Vector3 dir = toHand.sqrMagnitude > 1e-6f ? toHand.normalized : torsoRotation * Vector3.forward;
            // The synced point is where the palm closes on the hold; the wrist sits just behind it.
            Vector3 wrist = hand - dir * ((grip ? 0.09f : 0.05f) * Scale);
            // Elbows point out, down and back.
            Vector3 pole = shoulder + torsoRotation * new Vector3(side * 0.6f, -0.6f, -0.35f);
            Vector3 up = torsoRotation * Vector3.up;
            Vector3 elbowToWrist = arm.Solve(shoulder, wrist, pole, up, grip) - arm.Joint;

            // Back of the hand faces up when reaching forward, away from the wall when reaching up, and
            // out to the side when the arm hangs down (palms toward the thighs, thumbs forward).
            Vector3 forearmDir = elbowToWrist.sqrMagnitude > 1e-6f ? elbowToWrist.normalized : dir;
            // A gun held out points where the player looks, bending at the wrist.
            if (holdsItem && !grip && !holdingPack)
            {
                float aimReach = Mathf.Max(reachBlend[index], action.Weight);
                forearmDir = HeldGrip.HandForward(forearmDir, look * Vector3.forward, heldNames[index], aimReach);
            }
            // A hand holding an item keeps its back to the side instead (thumb, and the item, up).
            Vector3 back = HeldGrip.HandBack(forearmDir, up, torsoRotation * Vector3.forward, torsoRotation * Vector3.right, side,
                holdsItem && !grip && !holdingPack);
            Quaternion handRotation = SafeLook(forearmDir, back);
            if (action.Weight > 0f && action.ThumbUp && !grip && !holdingPack)
            {
                // Hammer grip: the thumb (the side the item's handle comes out of) is up, so bending the
                // wrist sideways swings the head through the strike. An empty hand rolls its thumb up first.
                Quaternion roll = holdsItem ? Quaternion.identity : Quaternion.Euler(0f, 0f, -side * 90f * action.Weight);
                handRotation *= roll * Quaternion.Euler(0f, side * wristBend, 0f);
            }
            else if (wristBend != 0f)
            {
                handRotation *= Quaternion.Euler(wristBend, 0f, 0f);
            }
            // A hand holding an item is a closed fist around it, even when it isn't on a hold.
            Transform shown = grip || holdsItem ? fist : open;
            Transform hidden = grip || holdsItem ? open : fist;
            if (!shown.gameObject.activeSelf)
            {
                shown.gameObject.SetActive(true);
            }
            if (hidden.gameObject.activeSelf)
            {
                hidden.gameObject.SetActive(false);
            }
            shown.SetPositionAndRotation(wrist, handRotation);
        }

        private static Vector3 StepTarget(Vector3 hip, float ground, Vector3 moveDir, float stride, float phase)
        {
            float swing = Mathf.Sin(phase);
            float lift = Mathf.Max(0f, Mathf.Cos(phase)) * stride * 0.45f;
            return new Vector3(hip.x, ground + lift, hip.z) + moveDir * (swing * stride);
        }

        private static Quaternion SafeLook(Vector3 forward, Vector3 up)
        {
            if (forward.sqrMagnitude < 1e-8f)
            {
                return Quaternion.identity;
            }
            if (Vector3.Cross(forward, up).sqrMagnitude < 1e-6f)
            {
                up = Mathf.Abs(forward.y) < 0.9f ? Vector3.up : Vector3.forward;
            }
            return Quaternion.LookRotation(forward, up);
        }

        private Transform Part(string name, Mesh mesh, Material[] materials)
        {
            var go = new GameObject(name);
            go.transform.SetParent(root, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = materials;
            go.transform.localScale = Vector3.one * Scale;
            return go.transform;
        }

        /// <summary>Two segments (upper arm and forearm, or thigh and shin) solved with two-bone IK.</summary>
        private class Limb
        {
            internal readonly Transform upper, lower;
            private readonly float upperLength, lowerLength;

            public Vector3 Joint { get; private set; }

            /// <summary>Where the limb starts (shoulder or hip), bends (elbow or knee) and ends (wrist or ankle) as last posed.</summary>
            public Vector3 Root => upper.position;
            public Vector3 Bend => lower.position;
            public Vector3 Tip => lower.position + lower.forward * lower.localScale.z;

            public Limb(Transform upper, Transform lower, float upperLength, float lowerLength)
            {
                this.upper = upper;
                this.lower = lower;
                this.upperLength = upperLength;
                this.lowerLength = lowerLength;
            }

            /// <summary>
            /// Two-bone IK from <paramref name="start"/> to <paramref name="target"/>, middle joint toward
            /// <paramref name="pole"/>. With <paramref name="stretch"/> an out-of-reach target is still touched.
            /// Returns where the limb ends.
            /// </summary>
            public Vector3 Solve(Vector3 start, Vector3 target, Vector3 pole, Vector3 twistUp, bool stretch)
            {
                Vector3 toTarget = target - start;
                float distance = toTarget.magnitude;
                Vector3 dir = distance > 1e-5f ? toTarget / distance : Vector3.down;
                float a = upperLength, b = lowerLength;
                float reach = a + b;
                float scale = 1f;
                if (distance > reach * 0.999f)
                {
                    if (stretch)
                    {
                        scale = Mathf.Min(distance / (reach * 0.999f), 3f);
                    }
                    distance = reach * 0.999f;
                }
                distance = Mathf.Max(distance, Mathf.Abs(a - b) + 0.01f);

                // Law of cosines for the angle at the start joint.
                float cos = Mathf.Clamp((a * a + distance * distance - b * b) / (2f * a * distance), -1f, 1f);
                float sin = Mathf.Sqrt(1f - cos * cos);
                Vector3 bend = Vector3.ProjectOnPlane(pole - start, dir);
                if (bend.sqrMagnitude < 1e-6f)
                {
                    bend = Vector3.ProjectOnPlane(twistUp, dir);
                }
                bend.Normalize();

                Joint = start + (dir * cos + bend * sin) * a * scale;
                Vector3 end = start + dir * distance * scale;
                Place(upper, start, Joint, bend);
                Place(lower, Joint, end, bend);
                return end;
            }

            private static void Place(Transform segment, Vector3 from, Vector3 to, Vector3 up)
            {
                Vector3 axis = to - from;
                float length = axis.magnitude;
                segment.SetPositionAndRotation(from, SafeLook(axis, up));
                segment.localScale = new Vector3(Scale, Scale, Mathf.Max(length, 0.01f));
            }
        }

        private static void EnsureMeshes()
        {
            if (torsoMesh != null)
            {
                return;
            }
            torsoMesh = Build("Belay_Torso", AvatarDesign.BuildTorso);
            packMesh = Build("Belay_Pack", AvatarDesign.BuildPack);
            packLidMesh = Build("Belay_PackLid", AvatarDesign.BuildPackLid);
            for (int style = 0; style < headMeshes.Length; style++)
            {
                int which = style;
                headMeshes[style] = Build("Belay_Head" + style, k => AvatarDesign.BuildHead(k, which), out headLamps[style]);
            }
            for (int look = 1; look < LoreLooks.Count; look++)
            {
                if (LoreLooks.Retired(look))
                {
                    continue;
                }
                int which = look;
                lookHeads[look] = Build("Belay_LookHead" + look, k => LoreLooks.BuildHead(k, which), out lookLamps[look]);
                lookExtras[look] = Build("Belay_LookExtra" + look, k => LoreLooks.BuildExtra(k, which));
            }
            upperArmMesh = Build("Belay_UpperArm", AvatarDesign.BuildUpperArm);
            forearmMesh = Build("Belay_Forearm", AvatarDesign.BuildForearm);
            thighMesh = Build("Belay_Thigh", AvatarDesign.BuildThigh);
            shinMesh = Build("Belay_Shin", AvatarDesign.BuildShin);
            bootMesh = Build("Belay_Boot", AvatarDesign.BuildBoot);
            fistLeft = Build("Belay_FistL", k => AvatarDesign.BuildFist(k, true));
            fistRight = Build("Belay_FistR", k => AvatarDesign.BuildFist(k, false));
            openLeft = Build("Belay_HandL", k => AvatarDesign.BuildOpenHand(k, true));
            openRight = Build("Belay_HandR", k => AvatarDesign.BuildOpenHand(k, false));
        }

        /// <summary>Builds a head, with its headlamp as a mesh of its own.</summary>
        private static Mesh Build(string name, System.Action<MeshKit> build, out Mesh lampMesh)
        {
            var kit = new MeshKit(Slot.Count) { LampKit = new MeshKit(Slot.Count) };
            build(kit);
            Mesh mesh = kit.ToMesh(name);
            Object.DontDestroyOnLoad(mesh);
            lampMesh = kit.LampKit.ToMesh(name + "_Lamp");
            Object.DontDestroyOnLoad(lampMesh);
            return mesh;
        }

        private static Mesh Build(string name, System.Action<MeshKit> build)
        {
            var kit = new MeshKit(Slot.Count);
            build(kit);
            Mesh mesh = kit.ToMesh(name);
            Object.DontDestroyOnLoad(mesh);
            return mesh;
        }

        private static Material[] MakeMaterials(Color color)
        {
            if (litShader == null)
            {
                // The default primitive material is guaranteed to render in this game's pipeline.
                GameObject probe = GameObject.CreatePrimitive(PrimitiveType.Cube);
                litShader = probe.GetComponent<Renderer>().sharedMaterial.shader;
                Object.Destroy(probe);
            }
            var materials = new Material[Slot.Count];
            for (int i = 0; i < Slot.Count; i++)
            {
                var material = new Material(litShader) { color = Color.white };
                // Matte, like the game's characters; only the goggles and metal catch a little light.
                float gloss = i == Slot.Visor ? 0.6f : i == Slot.Metal ? 0.35f : 0f;
                if (material.HasProperty("_Glossiness"))
                {
                    material.SetFloat("_Glossiness", gloss);
                }
                materials[i] = material;
            }
            Paint(materials, AvatarDesign.Recipes(color));
            return materials;
        }

        /// <summary>A matte, self-lit material for a model with its own texture (packed models), lit like the avatar.</summary>
        internal static Material MakeTexturedMaterial(Texture2D texture, string name)
        {
            if (litShader == null)
            {
                GameObject probe = GameObject.CreatePrimitive(PrimitiveType.Cube);
                litShader = probe.GetComponent<Renderer>().sharedMaterial.shader;
                Object.Destroy(probe);
            }
            var material = new Material(litShader) { name = name, color = Color.white, mainTexture = texture };
            if (material.HasProperty("_Glossiness"))
            {
                material.SetFloat("_Glossiness", 0f);
            }
            if (material.HasProperty("_EmissionColor"))
            {
                SelfLit.Enable(material);
                material.SetTexture("_EmissionMap", texture);
                material.SetColor("_EmissionColor", Color.white * SelfLight);
            }
            return material;
        }

        /// <summary>Materials for our own item models, lit like the avatar (matte, with some self light).</summary>
        internal static Material[] MakeItemMaterials(PixelTextures.Recipe[] recipes, int glossySlot = ItemModels.MetalSlot)
        {
            if (litShader == null)
            {
                GameObject probe = GameObject.CreatePrimitive(PrimitiveType.Cube);
                litShader = probe.GetComponent<Renderer>().sharedMaterial.shader;
                Object.Destroy(probe);
            }
            var materials = new Material[recipes.Length];
            for (int i = 0; i < recipes.Length; i++)
            {
                materials[i] = new Material(litShader) { color = Color.white };
                if (materials[i].HasProperty("_Glossiness"))
                {
                    materials[i].SetFloat("_Glossiness", i == glossySlot ? 0.45f : 0f);
                }
                var texture = new Texture2D(PixelTextures.Size, PixelTextures.Size, TextureFormat.RGBA32, false)
                {
                    name = "Belay_Item_" + i,
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Repeat,
                };
                texture.SetPixels32(PixelTextures.Generate(recipes[i], 301 + i * 7));
                texture.Apply(false, true);
                materials[i].mainTexture = texture;
                if (materials[i].HasProperty("_EmissionColor"))
                {
                    SelfLit.Enable(materials[i]);
                    materials[i].SetTexture("_EmissionMap", texture);
                    materials[i].SetColor("_EmissionColor", Color.white * SelfLight);
                }
            }
            return materials;
        }

        private static void Paint(Material[] materials, PixelTextures.Recipe[] recipes)
        {
            for (int i = 0; i < Slot.Count; i++)
            {
                Material material = materials[i];
                Texture old = material.mainTexture;
                var texture = new Texture2D(PixelTextures.Size, PixelTextures.Size, TextureFormat.RGBA32, false)
                {
                    name = "Belay_Avatar_" + i,
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Repeat,
                };
                texture.SetPixels32(PixelTextures.Generate(recipes[i], 101 + i * 7));
                texture.Apply(false, true);
                material.mainTexture = texture;
                // The game's levels are mostly self-lit textures in the dark, so plain lighting leaves the
                // avatar near black. Give every surface a share of its own texture as glow.
                if (material.HasProperty("_EmissionColor"))
                {
                    SelfLit.Enable(material);
                    material.SetTexture("_EmissionMap", texture);
                    material.SetColor("_EmissionColor", i == Slot.Lamp ? recipes[i].Base * 2.5f : Color.white * SelfLight);
                }
                if (old != null)
                {
                    Object.Destroy(old);
                }
            }
        }
    }
}
