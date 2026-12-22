using System.Collections.Generic;
using UnityEngine;

namespace Crew.Players.Avatar
{
    // How an avatar grips its held item
    public static class HeldGrip
    {
        // Per-item corrections where the shape alone doesn't say how it's held
        public struct Tweak
        {
            public float GripAt;
            public bool FlipAxis;
            public bool TipSet;
            public Vector3 Tip;
            public float Roll;
            public float Tilt;
            // Held flat in the palm instead of gripped like a tool
            public bool Palm;
            // Worn over the hand instead of held: it replaces the fist
            public bool Worn;
            public bool Pistol;
            public Vector3 PistolGrip, PistolForward, PistolUp;
        }

        public const float HeldScale = 0.5f;

        public const float MaxHeldLength = 0.9f;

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

        // The default tilt: tools lean forward out of the fist instead of standing straight across it
        public const float DefaultTilt = 20f;

        public static Tweak TweakFor(string prefabName, float length)
        {
            var t = new Tweak { GripAt = -1f, Tilt = DefaultTilt };
            string n = (prefabName ?? "").ToLowerInvariant();
            if (ItemModels.IsTotem(prefabName))
            {
                t.GripAt = 0f;
                t.Tilt = 0f;
            }
            else if (n.Contains("rapier"))
            {
                t.GripAt = 0f;
                t.Tilt = 30f;
            }
            else if (n.Contains("cleaver"))
            {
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
                t.GripAt = 0.3f;
                t.Tilt = 35f;
                t.TipSet = true;
                t.Tip = n.Contains("artifact") ? Vector3.forward : Vector3.back;
            }
            else if (n.Contains("piton"))
            {
                t.FlipAxis = true;
                t.GripAt = 0.18f;
                t.Tilt = 80f;
            }
            else if (n.Contains("handgun"))
            {
                t = Pistol(new Vector3(-0.15f, 0f, 0.21f), Vector3.back, Vector3.right);
            }
            else if (IsWorn(n))
            {
                t.Worn = true;
                t.Tilt = 0f;
            }
            else if (n.Contains("scissors"))
            {
                t = Pistol(new Vector3(0.03f, 0f, -0.18f), Vector3.forward, Vector3.right);
            }
            else if (n.Contains("cryogun"))
            {
                t = Pistol(new Vector3(0f, -0.2f, 0.08f), Vector3.back, Vector3.up);
            }
            else if (n.Contains("entityscanner"))
            {
                t = Pistol(new Vector3(0.22f, 0f, 0.01f), Vector3.back, Vector3.right);
            }
            else if (n.Contains("crossbow"))
            {
                t = Pistol(new Vector3(-0.12f, 0f, 0.29f), Vector3.back, Vector3.right);
            }
            else if (n.Contains("flashlight"))
            {
                // Lamp head is at -Z; grip the handle behind it
                t = Pistol(new Vector3(0f, 0f, 0.08f), Vector3.back, Vector3.up);
            }
            else if (n.Contains("flaregun"))
            {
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
                t.GripAt = 0.5f;
                t.Tilt = 0f;
            }
            // Upright containers whose heavy end is the bottom: name the top so they don't stand on their heads
            if (n.Contains("pillbottle"))
            {
                t.TipSet = true;
                t.Tip = Vector3.forward;
            }
            else if (n.Contains("milk"))
            {
                t.TipSet = true;
                t.Tip = Vector3.up;
            }
            return t;
        }

        public static bool IsWorn(string prefabName)
        {
            return (prefabName ?? "").ToLowerInvariant().Contains("evaglove");
        }

        public const float WornLength = 0.24f;

        private static bool IsLongTool(string n)
        {
            return n.Contains("hook") || n.Contains("injector") || n.Contains("wrench");
        }

        public const float MaxObjectLength = 0.2f;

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
                return Matrix4x4.Translate(-new Vector3(center.x, center.y, min.z));
            }
            if (tweak.Pistol)
            {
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
                grip = center;
            }
            return Basis(axis, across, grip);
        }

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

        // A piece we can't read the triangles of counts as a solid box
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

        public static Matrix4x4 InFist(bool left, string prefabName, float length, float avatarScale)
        {
            Tweak tweak = TweakFor(prefabName, length);
            if (tweak.Worn)
            {
                float g = WornLength / Mathf.Max(0.01f, length);
                var w = Matrix4x4.Scale(new Vector3(left ? -g : g, g, g));
                w.SetColumn(3, new Vector4(0f, -0.015f, -0.05f, 1f));
                return w;
            }
            Vector3 hole = tweak.Palm ? new Vector3(left ? 0.012f : -0.012f, -0.05f, 0.075f) : new Vector3(0f, -0.036f, 0.105f);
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

        public static bool Aims(string prefabName)
        {
            string n = (prefabName ?? "").ToLowerInvariant();
            return n.Contains("gun") || n.Contains("crossbow") || n.Contains("scanner") || n.Contains("flashlight") || n.Contains("remote");
        }

        public static Vector3 HandForward(Vector3 forearm, Vector3 look, string prefabName, float reach)
        {
            if (!Aims(prefabName) || reach <= 0f)
            {
                return forearm;
            }
            Vector3 f = Vector3.Lerp(forearm, look, Mathf.Clamp01(reach));
            return f.sqrMagnitude > 1e-6f ? f.normalized : forearm;
        }

        public static Vector3 HandBack(Vector3 forearm, Vector3 up, Vector3 forward, Vector3 right, float side, bool holdsItem)
        {
            float rise = Vector3.Dot(forearm, up);
            Vector3 outward = right * side;
            if (holdsItem)
            {
                Vector3 back = rise > 0.6f ? Vector3.Lerp(outward, -forward, (rise - 0.6f) / 0.4f) : outward;
                float sideways = Mathf.Abs(Vector3.Dot(forearm, outward));
                return Vector3.Lerp(back, up, Mathf.Clamp01((sideways - 0.75f) / 0.2f));
            }
            return rise >= 0f ? Vector3.Lerp(up, -forward, rise) : Vector3.Lerp(up, outward, -rise);
        }
    }
}
