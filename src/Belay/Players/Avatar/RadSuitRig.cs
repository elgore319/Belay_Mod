using System.Collections.Generic;
using UnityEngine;

namespace Belay.Players.Avatar
{
    /// <summary>
    /// Pure geometry for <see cref="RadSuitModel"/>: the skeleton's joints, how each piece of the suit is weighted
    /// to it, and the helmet. Kept free of scene objects so the preview tool can run it.
    /// </summary>
    public static class RadSuitRig
    {
        // Joints in the prop's own size (2.04 m to the neck), after turning it upright: y up, z forward.
        public const float Depth = -0.15f;
        public static readonly Vector3 Pelvis = new Vector3(0f, 1.05f, Depth), Chest = new Vector3(0f, 1.5f, Depth),
            Neck = new Vector3(0f, 1.98f, -0.13f), Top = new Vector3(0f, 2.37f, -0.13f);
        public static readonly Vector3 Shoulder = new Vector3(0.28f, 1.86f, -0.17f), Elbow = new Vector3(0.31f, 1.48f, -0.17f),
            Wrist = new Vector3(0.37f, 1.12f, -0.16f), Hip = new Vector3(0.11f, 1.05f, Depth),
            Knee = new Vector3(0.12f, 0.62f, -0.14f), Ankle = new Vector3(0.12f, 0.13f, -0.12f), Sole = new Vector3(0.12f, 0f, -0.12f);

        public enum Bone { Hips, Chest, Neck, UpperL, ForeL, HandL, UpperR, ForeR, HandR, ThighL, ShinL, FootL, ThighR, ShinR, FootR, Count }

        public static readonly string[] BoneNames =
        {
            "Hips", "Chest", "Neck", "UpperArm.L", "Forearm.L", "Hand.L", "UpperArm.R", "Forearm.R", "Hand.R",
            "Thigh.L", "Shin.L", "Foot.L", "Thigh.R", "Shin.R", "Foot.R",
        };

        public static string[] ArmL => new[] { BoneNames[(int)Bone.UpperL], BoneNames[(int)Bone.ForeL], BoneNames[(int)Bone.HandL] };
        public static string[] ArmR => new[] { BoneNames[(int)Bone.UpperR], BoneNames[(int)Bone.ForeR], BoneNames[(int)Bone.HandR] };
        public static string[] LegL => new[] { BoneNames[(int)Bone.ThighL], BoneNames[(int)Bone.ShinL], BoneNames[(int)Bone.FootL] };
        public static string[] LegR => new[] { BoneNames[(int)Bone.ThighR], BoneNames[(int)Bone.ShinR], BoneNames[(int)Bone.FootR] };

        /// <summary>
        /// The prop's triangles turned upright, each piece weighted to its bone (blended across elbows, wrists and
        /// hips), plus the helmet.
        /// </summary>
        public static void Rig(Vector3[] raw, Vector3[] rawNormals, Vector2[] rawUv, int[] tris,
            out List<Vector3> verts, out List<Vector3> normals, out List<Vector2> uvs, out List<BoneWeight> weights, out List<int> allTris)
        {

            verts = new List<Vector3>(raw.Length + 600);
            normals = new List<Vector3>(raw.Length + 600);
            uvs = new List<Vector2>(raw.Length + 600);
            weights = new List<BoneWeight>(raw.Length + 600);
            for (int i = 0; i < raw.Length; i++)
            {
                // The prop stands on z with its front toward -y.
                verts.Add(new Vector3(raw[i].x, raw[i].z, -raw[i].y));
                Vector3 n = rawNormals.Length == raw.Length ? rawNormals[i] : Vector3.up;
                normals.Add(new Vector3(n.x, n.z, -n.y));
                uvs.Add(rawUv.Length == raw.Length ? rawUv[i] : Vector2.zero);
            }

            // Separate pieces (chest, arms, waist and thighs, shins, ankle cuffs, boots), found by shared corners.
            int[] piece = Pieces(verts, tris, out int count);
            var low = new Vector3[count];
            var high = new Vector3[count];
            var sum = new Vector3[count];
            var n2 = new int[count];
            for (int p = 0; p < count; p++)
            {
                low[p] = Vector3.one * float.MaxValue;
                high[p] = Vector3.one * float.MinValue;
            }
            for (int i = 0; i < verts.Count; i++)
            {
                int p = piece[i];
                low[p] = Vector3.Min(low[p], verts[i]);
                high[p] = Vector3.Max(high[p], verts[i]);
                sum[p] += verts[i];
                n2[p]++;
            }
            for (int i = 0; i < verts.Count; i++)
            {
                int p = piece[i];
                Vector3 center = sum[p] / Mathf.Max(1, n2[p]);
                weights.Add(Weigh(verts[i], center, low[p], high[p]));
            }

            allTris = new List<int>(tris);
            Helmet(verts, normals, uvs, weights, allTris);
        }

        private static BoneWeight Weigh(Vector3 v, Vector3 center, Vector3 low, Vector3 high)
        {
            bool right = center.x > 0f;
            float side = Mathf.Sign(v.x);
            if (high.y > 2.0f)
            {
                return One(Bone.Chest);
            }
            if (Mathf.Abs(center.x) > 0.22f && high.y > 1.8f)
            {
                // An arm, hand and all.
                Bone upper = right ? Bone.UpperR : Bone.UpperL;
                if (v.y > Elbow.y + 0.04f)
                {
                    return Blend(upper, Bone.Chest, Mathf.InverseLerp(Shoulder.y - 0.02f, Shoulder.y + 0.1f, v.y) * 0.5f);
                }
                if (v.y > Wrist.y + 0.02f)
                {
                    return Blend(upper + 1, upper, Mathf.InverseLerp(Elbow.y - 0.04f, Elbow.y + 0.04f, v.y));
                }
                return Blend(upper + 2, upper + 1, Mathf.InverseLerp(Wrist.y - 0.02f, Wrist.y + 0.02f, v.y));
            }
            if (high.y > 1.2f)
            {
                // Waist and both thighs in one piece: split down the middle below the crotch.
                Bone thigh = side > 0f ? Bone.ThighR : Bone.ThighL;
                if (v.y > Hip.y + 0.08f)
                {
                    return One(Bone.Hips);
                }
                return Blend(thigh, Bone.Hips, Mathf.InverseLerp(Hip.y - 0.06f, Hip.y + 0.08f, v.y));
            }
            Bone thighSide = right ? Bone.ThighR : Bone.ThighL;
            if (low.y > 0.08f && high.y > 0.4f)
            {
                return One(thighSide + 1);
            }
            return One(thighSide + 2);
        }

        private static BoneWeight One(Bone b)
        {
            return new BoneWeight { boneIndex0 = (int)b, weight0 = 1f };
        }

        /// <summary><paramref name="t"/> = 0 is all <paramref name="a"/>, 1 is all <paramref name="b"/>.</summary>
        private static BoneWeight Blend(Bone a, Bone b, float t)
        {
            t = Mathf.Clamp01(t);
            return new BoneWeight { boneIndex0 = (int)a, weight0 = 1f - t, boneIndex1 = (int)b, weight1 = t };
        }

        private static int[] Pieces(List<Vector3> verts, int[] tris, out int count)
        {
            var parent = new int[verts.Count];
            var same = new Dictionary<Vector3Int, int>();
            for (int i = 0; i < verts.Count; i++)
            {
                parent[i] = i;
            }
            int Find(int a)
            {
                while (parent[a] != a)
                {
                    parent[a] = parent[parent[a]];
                    a = parent[a];
                }
                return a;
            }
            void Join(int a, int b)
            {
                parent[Find(a)] = Find(b);
            }
            for (int i = 0; i < verts.Count; i++)
            {
                Vector3 v = verts[i] * 10000f;
                var key = new Vector3Int(Mathf.RoundToInt(v.x), Mathf.RoundToInt(v.y), Mathf.RoundToInt(v.z));
                if (same.TryGetValue(key, out int other))
                {
                    Join(i, other);
                }
                else
                {
                    same[key] = i;
                }
            }
            for (int t = 0; t + 2 < tris.Length; t += 3)
            {
                Join(tris[t], tris[t + 1]);
                Join(tris[t], tris[t + 2]);
            }
            var ids = new Dictionary<int, int>();
            var piece = new int[verts.Count];
            for (int i = 0; i < verts.Count; i++)
            {
                int r = Find(i);
                if (!ids.TryGetValue(r, out int id))
                {
                    id = ids.Count;
                    ids[r] = id;
                }
                piece[i] = id;
            }
            count = ids.Count;
            return piece;
        }

        // Patches of the suit's own texture (128 px) the helmet is painted with: a few texels each, so it keeps
        // the suit's chunky look without its busiest detail.
        private static readonly Rect BluePatch = new Rect(64f / 128f, 34f / 128f, 6f / 128f, 6f / 128f);
        private static readonly Rect BlackPatch = new Rect(18f / 128f, 107f / 128f, 4f / 128f, 4f / 128f);
        private static readonly Rect GreyPatch = new Rect(92f / 128f, 118f / 128f, 6f / 128f, 6f / 128f);

        /// <summary>
        /// A helmet in the suit's style, riding on the neck bone: blue shell in panels split by black
        /// seams, a wide slanted visor in a grey frame, round silver ear plates, a top ridge,
        /// chin vents and twin filters.
        /// </summary>
        private static void Helmet(List<Vector3> verts, List<Vector3> normals, List<Vector2> uvs, List<BoneWeight> weights, List<int> tris)
        {
            const int Blue = 0, Black = 1, Grey = 2;
            const float Z = -0.13f;
            var k = new MeshKit(3) { TileSize = 0.2f, Softness = 0.4f };

            // Shell: a twelve-sided loft, straight-sided with a rounded crown.
            k.Use(Blue).Loft(new[]
            {
                new Vector4(1.98f, 0.14f, 0.15f, Z + 0.01f),
                new Vector4(2.04f, 0.166f, 0.18f, Z + 0.02f),
                new Vector4(2.18f, 0.172f, 0.19f, Z),
                new Vector4(2.26f, 0.162f, 0.18f, Z - 0.008f),
                new Vector4(2.31f, 0.138f, 0.156f, Z - 0.012f),
                new Vector4(2.345f, 0.1f, 0.115f, Z - 0.015f),
                new Vector4(2.362f, 0.05f, 0.06f, Z - 0.015f),
            }, 12);
            // Black seam bands round the jaw and the crown, like the suit's joint bands.
            k.Use(Black).Loft(new[] { new Vector4(2.055f, 0.172f, 0.186f, Z + 0.02f), new Vector4(2.075f, 0.174f, 0.188f, Z + 0.018f) }, 12, false, false);
            k.Use(Black).Loft(new[] { new Vector4(2.27f, 0.162f, 0.18f, Z - 0.009f), new Vector4(2.285f, 0.156f, 0.173f, Z - 0.01f) }, 12, false, false);
            // Ridge over the top, front to back.
            k.Use(Grey).Block(new Vector3(0f, 2.315f, Z - 0.015f), 0.05f, 0.04f, 0.26f, 0.026f, 0.2f);
            // Visor: a wide slanted plate in a grey frame.
            k.Use(Grey).Block(new Vector3(0f, 2.105f, 0.045f), 0.125f, 0.27f, 0.035f, 0.25f, 0.035f, -0.015f);
            k.Use(Black).Block(new Vector3(0f, 2.117f, 0.058f), 0.1f, 0.24f, 0.024f, 0.22f, 0.024f, -0.015f);
            // Chin: a raised block with vent slots.
            k.Use(Blue).Block(new Vector3(0f, 2.0f, 0.03f), 0.09f, 0.16f, 0.05f, 0.2f, 0.04f, 0.005f);
            for (int i = 0; i < 3; i++)
            {
                k.Use(Black).Box(new Vector3(0f, 2.02f + i * 0.022f, 0.058f), new Vector3(0.1f, 0.009f, 0.012f));
            }
            for (int s = -1; s <= 1; s += 2)
            {
                // Round silver plate over each ear with a bolt.
                k.Use(Grey).Tube(new Vector3(s * 0.16f, 2.17f, Z), new Vector3(s * 0.185f, 2.17f, Z), 0.075f, 0.068f, 10);
                k.Use(Black).Tube(new Vector3(s * 0.184f, 2.17f, Z), new Vector3(s * 0.196f, 2.17f, Z), 0.022f, 0.02f, 8);
                // Filters on either side of the chin.
                Vector3 a = new Vector3(s * 0.11f, 2.03f, 0.0f);
                k.Use(Grey).Tube(a, a + new Vector3(s * 0.045f, -0.035f, 0.05f), 0.038f, 0.038f, 8);
                k.Use(Black).Tube(a + new Vector3(s * 0.045f, -0.035f, 0.05f), a + new Vector3(s * 0.05f, -0.04f, 0.058f), 0.032f, 0.028f, 8);
            }
            // Collar ring where the helmet seals to the suit.
            k.Use(Grey).Torus(new Vector3(0f, 1.99f, Z), Vector3.up, 0.16f, 0.024f, 12, 4);

            Rect[] patches = { BluePatch, BlackPatch, GreyPatch };
            int start = verts.Count;
            for (int i = 0; i < k.Vertices.Count; i++)
            {
                verts.Add(k.Vertices[i]);
                normals.Add(k.Normals[i]);
                uvs.Add(Vector2.zero);
                weights.Add(One(Bone.Neck));
            }
            for (int s = 0; s < 3; s++)
            {
                Rect r = patches[s];
                foreach (int i in k.Submeshes[s])
                {
                    Vector2 uv = k.UVs[i];
                    uvs[start + i] = new Vector2(r.x + Frac(uv.x) * r.width, r.y + Frac(uv.y) * r.height);
                    tris.Add(start + i);
                }
            }
        }

        private static float Frac(float x)
        {
            return x - Mathf.Floor(x);
        }
    }
}
