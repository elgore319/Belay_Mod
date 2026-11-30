using System.Collections.Generic;
using UnityEngine;

namespace Belay.Players.Avatar
{
    /// <summary>
    /// How an avatar grips its held item. Pure vector math, so the preview tool poses items like the game.
    /// Template space: origin where the fist closes, +X along the item to its heavy end, +Z its second-longest
    /// direction, +Y = Z x X. +X leaves the fist on the thumb side.
    /// </summary>
    public static class HeldGrip
    {
        /// <summary>Per-item corrections where the shape alone doesn't say how it's held.</summary>
        public struct Tweak
        {
            /// <summary>Where the fist closes, as a fraction of the length from the light end (negative: automatic).</summary>
            public float GripAt;
            /// <summary>Hold the other end (the shape guessed the heavy end wrong).</summary>
            public bool FlipAxis;
            /// <summary>
            /// The end that comes out of the thumb side, as a direction in the item's model space, for items whose
            /// shape doesn't say (a plain bar has no heavy end). Overrides the shape guess and <see cref="FlipAxis"/>.
            /// </summary>
            public bool TipSet;
            public Vector3 Tip;
            /// <summary>Turn the item about its own length (degrees), e.g. so a blade's edge faces forward.</summary>
            public float Roll;
            /// <summary>Tilt the item forward out of the fist (degrees), like a hammer held ready.</summary>
            public float Tilt;
            /// <summary>Held flat in the palm (food, notes, small things) instead of gripped like a tool.</summary>
            public bool Palm;
            /// <summary>Worn over the hand instead of held (the EVA glove): it replaces the fist.</summary>
            public bool Worn;
            /// <summary>
            /// A pistol grip in the item's world model space: hand position, barrel direction and the gun's top.
            /// Overrides the shape guess.
            /// </summary>
            public bool Pistol;
            public Vector3 PistolGrip, PistolForward, PistolUp;
        }

        /// <summary>
        /// Held copy size relative to the world item. World items are oversized so they read on the ground; at
        /// that size they look cartoonish in a fist.
        /// </summary>
        public const float HeldScale = 0.5f;

        /// <summary>Nothing held is longer than this (rebar is over 2 m in the world).</summary>
        public const float MaxHeldLength = 0.9f;

        /// <summary>Scale for the held copy of an item <paramref name="length"/> long (in the world).</summary>
        public static float SizeFor(string prefabName, float length)
        {
            if (ItemModels.HasModel(prefabName))
            {
                return 1f;
            }
            bool tool = IsTool((prefabName ?? "").ToLowerInvariant());
            float scale = tool ? HeldScale : ObjectScale;
            float max = tool ? MaxHeldLength : MaxObjectLength;
            if (length * scale > max)
            {
                scale = max / Mathf.Max(0.01f, length);
            }
            return scale;
        }

        /// <summary>The default tilt: tools lean forward out of the fist instead of standing straight across it.</summary>
        public const float DefaultTilt = 20f;

        public static Tweak TweakFor(string prefabName, float length)
        {
            var t = new Tweak { GripAt = -1f, Tilt = DefaultTilt };
            string n = (prefabName ?? "").ToLowerInvariant();
            if (ItemModels.IsTotem(prefabName))
            {
                // Our own totem model is built with the grip at the origin, standing straight up.
                t.GripAt = 0f;
                t.Tilt = 0f;
            }
            else if (n.Contains("rapier"))
            {
                // Our own sword model is built with the grip at the origin and the blade along +X.
                t.GripAt = 0f;
                t.Tilt = 30f;
            }
            else if (n.Contains("cleaver"))
            {
                // A machete: by the handle, blade up and leaning forward, cutting edge to the front.
                t.GripAt = 0.12f;
                t.Roll = 180f;
                t.Tilt = 35f;
            }
            else if (n.Contains("hammer") || n.Contains("pipewrench"))
            {
                t.GripAt = 0.12f;
            }
            else if (n.Contains("rebar"))
            {
                // The -Z end (the charge, bone knuckle, candy-cane crook) comes out of the thumb side. The return
                // artifact is a spear the other way round: its blade and point are at +Z, and go up.
                t.GripAt = 0.3f;
                t.Tilt = 35f;
                t.TipSet = true;
                t.Tip = n.Contains("artifact") ? Vector3.forward : Vector3.back;
            }
            else if (n.Contains("piton"))
            {
                // Held by the eye (its heavy end) with the point out past the knuckles, toward the wall.
                t.FlipAxis = true;
                t.GripAt = 0.18f;
                t.Tilt = 80f;
            }
            else if (n.Contains("handgun"))
            {
                // The model lies flat: the barrel runs along -Z and the grip sticks out to -X at the back
                // (+Z) end. The fist closes round the middle of that grip.
                t = Pistol(new Vector3(-0.15f, 0f, 0.21f), Vector3.back, Vector3.right);
            }
            else if (IsWorn(n))
            {
                t.Worn = true;
                t.Tilt = 0f;
            }
            else if (n.Contains("scissors"))
            {
                // Fingers through the loops (at -Z, side by side along X), points out past the knuckles, the
                // blades standing on edge.
                t = Pistol(new Vector3(0.03f, 0f, -0.18f), Vector3.forward, Vector3.right);
            }
            else if (n.Contains("cryogun"))
            {
                // Nozzle at -Z, tank on top (+Y), the fist under the body.
                t = Pistol(new Vector3(0f, -0.2f, 0.08f), Vector3.back, Vector3.up);
            }
            else if (n.Contains("entityscanner"))
            {
                // Carried by the arched handle on top (+X), the sensor box (-Z) pointing ahead.
                t = Pistol(new Vector3(0.22f, 0f, 0.01f), Vector3.back, Vector3.right);
            }
            else if (n.Contains("crossbow"))
            {
                // Like the handgun: the bow is at the front (-Z), the stock runs back along +Z and the pistol grip
                // hangs down to -X under the back of the stock.
                t = Pistol(new Vector3(-0.12f, 0f, 0.29f), Vector3.back, Vector3.right);
            }
            else if (n.Contains("flashlight"))
            {
                // The lamp head (and the game's light) is the wide end at -Z; the fist closes round the thin handle
                // behind it, lamp pointing where the player looks.
                t = Pistol(new Vector3(0f, 0f, 0.08f), Vector3.back, Vector3.up);
            }
            else if (n.Contains("flaregun"))
            {
                // Its grip is raked far back; turn the gun so the grip runs down through the fist, with
                // the fist up under the trigger guard.
                t = Pistol(new Vector3(0f, 0f, 0.07f), new Vector3(0f, 1f, 0.22f).normalized, new Vector3(0f, 0.22f, -1f).normalized);
            }
            else if (length * HeldScale < 0.14f)
            {
                t.Palm = true;
                t.GripAt = 0.5f;
                t.Tilt = 0f;
            }
            else if (!IsLongTool(n))
            {
                // Cans, bottles, cells, gadgets: held round the middle, standing upright in the fist.
                t.GripAt = 0.5f;
                t.Tilt = 0f;
            }
            // Upright containers whose heavy end is the bottom: name the top so they don't stand on their heads.
            if (n.Contains("pillbottle"))
            {
                t.TipSet = true;
                t.Tip = Vector3.forward; // the cap
            }
            else if (n.Contains("milk"))
            {
                t.TipSet = true;
                t.Tip = Vector3.up; // the folded carton top
            }
            return t;
        }

        /// <summary>Items worn over the hand rather than held in it.</summary>
        public static bool IsWorn(string prefabName)
        {
            return (prefabName ?? "").ToLowerInvariant().Contains("evaglove");
        }

        /// <summary>A worn glove's length from cuff to fingertips, in avatar units (a little over the fist).</summary>
        public const float WornLength = 0.24f;

        private static bool IsLongTool(string n)
        {
            return n.Contains("hook") || n.Contains("injector") || n.Contains("wrench");
        }

        /// <summary>Gadgets and food aren't held at tool size: nothing but tools is longer than this in the hand.</summary>
        public const float MaxObjectLength = 0.2f;

        /// <summary>Gadgets, guns and food shrink a little more than tools: the world models are chunkier still.</summary>
        public const float ObjectScale = 0.4f;

        private static bool IsTool(string n)
        {
            return n.Contains("hammer") || n.Contains("cleaver") || n.Contains("wrench") || n.Contains("rebar") || n.Contains("piton")
                || n.Contains("rapier") || n.Contains("crossbow") || n.Contains("cryogun") || IsLongTool(n);
        }

        private static Tweak Pistol(Vector3 grip, Vector3 forward, Vector3 up)
        {
            return new Tweak { GripAt = -1f, Pistol = true, PistolGrip = grip, PistolForward = forward, PistolUp = up };
        }

        /// <summary>
        /// Root space to template space for an item whose renderers span <paramref name="min"/>..<paramref
        /// name="max"/>, mass centered near <paramref name="mass"/>.
        /// </summary>
        public static Matrix4x4 Fit(Vector3 min, Vector3 max, Vector3 mass, string prefabName, bool plain = false)
        {
            Vector3 size = max - min;
            Vector3 center = (min + max) * 0.5f;
            int longest = 0;
            for (int i = 1; i < 3; i++)
            {
                if (size[i] > size[longest])
                {
                    longest = i;
                }
            }
            int second = (longest + 1) % 3, third = (longest + 2) % 3;
            if (size[third] > size[second])
            {
                second = third;
            }
            Vector3 axis = Vector3.zero, across = Vector3.zero;
            axis[longest] = 1f;
            across[second] = 1f;
            if (Vector3.Dot(mass - center, axis) < 0f)
            {
                axis = -axis;
            }
            if (Vector3.Dot(mass - center, across) < 0f)
            {
                across = -across;
            }
            float length = size[longest];
            Tweak tweak = plain ? new Tweak { GripAt = -1f } : TweakFor(prefabName, length);
            if (tweak.Worn)
            {
                // Kept as modelled (cuff at -Z, fingers toward +Z, palm down), origin at the middle of the cuff.
                return Matrix4x4.Translate(-new Vector3(center.x, center.y, min.z));
            }
            if (tweak.Pistol)
            {
                // The top of the gun comes out of the thumb side (+X) and the barrel runs along the
                // forearm out past the knuckles (+Z, as the tilt is 0).
                return Basis(tweak.PistolUp, tweak.PistolForward, tweak.PistolGrip);
            }
            if (tweak.TipSet && Mathf.Abs(Vector3.Dot(tweak.Tip.normalized, axis)) > 0.7f)
            {
                axis = Vector3.Dot(tweak.Tip, axis) < 0f ? -axis : axis;
            }
            else if (tweak.FlipAxis)
            {
                axis = -axis;
            }
            float gripAt = tweak.GripAt >= 0f ? tweak.GripAt : (length > 0.25f ? 0.2f : 0.5f);
            Vector3 grip = center + axis * (length * (gripAt - 0.5f));
            if (tweak.Palm)
            {
                // Sits in the palm: centered, not poking out of the fist.
                grip = center;
            }
            return Basis(axis, across, grip);
        }

        /// <summary>
        /// Adds a mesh's surface (triangles, already in item root space) to a running center of mass, each
        /// triangle weighted by its area. Unlike a plain vertex average this doesn't lean toward wherever the
        /// modeller spent the most vertices (a wrapped grip, a bevelled edge), so a hammer's head stays its heavy end.
        /// </summary>
        public static void AddSurface(IList<Vector3> vertices, IList<int> triangles, ref Vector3 sum, ref float total)
        {
            int n = vertices.Count;
            for (int i = 0; i + 2 < triangles.Count; i += 3)
            {
                int a = triangles[i], b = triangles[i + 1], c = triangles[i + 2];
                if ((uint)a >= (uint)n || (uint)b >= (uint)n || (uint)c >= (uint)n)
                {
                    continue;
                }
                Vector3 pa = vertices[a], pb = vertices[b], pc = vertices[c];
                float area = Vector3.Cross(pb - pa, pc - pa).magnitude * 0.5f;
                sum += (pa + pb + pc) * (area / 3f);
                total += area;
            }
        }

        /// <summary>A piece we can't read the triangles of counts as a solid box (weighted by its surface, like <see cref="AddSurface"/>).</summary>
        public static void AddBox(Vector3 center, Vector3 size, ref Vector3 sum, ref float total)
        {
            float area = Mathf.Max(1e-6f, 2f * (size.x * size.y + size.y * size.z + size.z * size.x));
            sum += center * area;
            total += area;
        }

        private static Matrix4x4 Basis(Vector3 axis, Vector3 across, Vector3 grip)
        {
            Vector3 y = Vector3.Cross(across, axis);
            var m = Matrix4x4.identity;
            m.SetRow(0, new Vector4(axis.x, axis.y, axis.z, -Vector3.Dot(axis, grip)));
            m.SetRow(1, new Vector4(y.x, y.y, y.z, -Vector3.Dot(y, grip)));
            m.SetRow(2, new Vector4(across.x, across.y, across.z, -Vector3.Dot(across, grip)));
            return m;
        }

        /// <summary>
        /// Template space to fist space. <paramref name="avatarScale"/> undoes the avatar's scale so the item
        /// keeps its real size.
        /// </summary>
        public static Matrix4x4 InFist(bool left, string prefabName, float length, float avatarScale)
        {
            Tweak tweak = TweakFor(prefabName, length);
            if (tweak.Worn)
            {
                // Over the fist from just behind the wrist. The model is a right glove (thumb at -X); mirror it
                // for the left hand.
                float g = WornLength / Mathf.Max(0.01f, length);
                var w = Matrix4x4.Scale(new Vector3(left ? -g : g, g, g));
                w.SetColumn(3, new Vector4(0f, -0.015f, -0.05f, 1f));
                return w;
            }
            // Where the curled fingers close: inside the fist, under the knuckles.
            Vector3 hole = tweak.Palm ? new Vector3(left ? 0.012f : -0.012f, -0.05f, 0.075f) : new Vector3(0f, -0.036f, 0.105f);
            // Out of the thumb side (+X for the left hand, -X for the right), leaning forward (toward the
            // knuckles, +Z) by the tilt, and turned about its own length by the roll.
            float side = left ? 1f : -1f;
            float tilt = tweak.Tilt * Mathf.Deg2Rad;
            Vector3 x = new Vector3(side * Mathf.Cos(tilt), 0f, Mathf.Sin(tilt));
            Vector3 z0 = new Vector3(-side * Mathf.Sin(tilt), 0f, Mathf.Cos(tilt));
            Vector3 y0 = Vector3.Cross(z0, x);
            float roll = tweak.Roll * Mathf.Deg2Rad;
            Vector3 z = z0 * Mathf.Cos(roll) + y0 * Mathf.Sin(roll);
            Vector3 y = Vector3.Cross(z, x);
            float s = SizeFor(prefabName, length) / Mathf.Max(0.01f, avatarScale);
            var m = Matrix4x4.identity;
            m.SetColumn(0, new Vector4(x.x, x.y, x.z, 0f) * s);
            m.SetColumn(1, new Vector4(y.x, y.y, y.z, 0f) * s);
            m.SetColumn(2, new Vector4(z.x, z.y, z.z, 0f) * s);
            m.SetColumn(3, new Vector4(hole.x, hole.y, hole.z, 1f));
            return m;
        }

        /// <summary>Guns and gadgets you point at things.</summary>
        public static bool Aims(string prefabName)
        {
            string n = (prefabName ?? "").ToLowerInvariant();
            return n.Contains("gun") || n.Contains("crossbow") || n.Contains("scanner") || n.Contains("flashlight") || n.Contains("remote");
        }

        /// <summary>
        /// Hand direction: along the forearm, except a held-out gun bends toward the look direction by <paramref
        /// name="reach"/> (0 at rest).
        /// </summary>
        public static Vector3 HandForward(Vector3 forearm, Vector3 look, string prefabName, float reach)
        {
            if (!Aims(prefabName) || reach <= 0f)
            {
                return forearm;
            }
            Vector3 f = Vector3.Lerp(forearm, look, Mathf.Clamp01(reach));
            return f.sqrMagnitude > 1e-6f ? f.normalized : forearm;
        }

        /// <summary>
        /// Which way the back of the hand faces. Empty: up when reaching forward, away from the wall reaching up,
        /// outward hanging down. Holding something: outward unless reaching up, so the item points up or forward
        /// like a held tool.
        /// </summary>
        public static Vector3 HandBack(Vector3 forearm, Vector3 up, Vector3 forward, Vector3 right, float side, bool holdsItem)
        {
            float rise = Vector3.Dot(forearm, up);
            Vector3 outward = right * side;
            if (holdsItem)
            {
                Vector3 back = rise > 0.6f ? Vector3.Lerp(outward, -forward, (rise - 0.6f) / 0.4f) : outward;
                // An arm straight out to the side: the back of the hand faces up instead.
                float sideways = Mathf.Abs(Vector3.Dot(forearm, outward));
                return Vector3.Lerp(back, up, Mathf.Clamp01((sideways - 0.75f) / 0.2f));
            }
            return rise >= 0f ? Vector3.Lerp(up, -forward, rise) : Vector3.Lerp(up, outward, -rise);
        }
    }
}
