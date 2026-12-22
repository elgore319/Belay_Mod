using UnityEngine;

namespace Crew.Players.Avatar
{
    // Totem revive animation: skeleton, muscle, skin, then clothes
    public static class Reform
    {
        // Order parts form in, inside to outside
        public enum Part { Torso, Head, UpperLimb, LowerLimb, Hand, Boot, Gear }

        public static int Stage(Part part)
        {
            switch (part)
            {
                case Part.Torso: return 0;
                case Part.Head: return 1;
                case Part.UpperLimb: return 1;
                case Part.LowerLimb: return 2;
                case Part.Hand: return 3;
                case Part.Boot: return 3;
                default: return 4;
            }
        }

        public const float Duration = 3.6f;

        private const float BoneStart = 0.2f, BoneStep = 0.14f, BoneTime = 0.32f;
        private const float StageStep = 0.2f;

        // Layers that grow over the bones, inside out: muscle strands, skin patches, then clothes and gear
        public enum Layer { Muscle, Skin, Clothes }

        private static float LayerStart(Layer layer)
        {
            switch (layer)
            {
                case Layer.Muscle: return 0.65f;
                case Layer.Skin: return 1.25f;
                default: return 1.8f;
            }
        }

        private static float LayerTime(Layer layer) => layer == Layer.Muscle ? 0.75f : 0.65f;

        public const float SkinSize = 0.94f;

        public static Vector3 SkinScale(Part part)
        {
            return part == Part.UpperLimb || part == Part.LowerLimb ? new Vector3(SkinSize, SkinSize, 1f) : Vector3.one * SkinSize;
        }

        public static Color LayerTint(Layer layer)
        {
            return layer == Layer.Muscle ? new Color(0.85f, 0.42f, 0.4f) : Color.white;
        }

        public static Color32[] SkinFrom(Color32[] meat)
        {
            var pale = new Color(0.86f, 0.72f, 0.64f);
            float average = 0f;
            foreach (Color32 c in meat)
            {
                average += (c.r + c.g + c.b) / 765f;
            }
            average = Mathf.Max(0.05f, average / Mathf.Max(1, meat.Length));
            var skin = new Color32[meat.Length];
            for (int i = 0; i < meat.Length; i++)
            {
                Color c = meat[i];
                float shade = Mathf.Clamp((c.r + c.g + c.b) / 3f / average, 0.55f, 1.25f);
                Color washed = Color.Lerp(c, pale * shade, 0.72f);
                washed.a = 1f;
                skin[i] = washed;
            }
            return skin;
        }

        // Roach flesh: the meat grain as waxy yellow-brown bug meat with greenish streaks
        public static Color32[] RoachMeatFrom(Color32[] meat)
        {
            var light = new Color(0.86f, 0.74f, 0.42f);
            var ichor = new Color(0.36f, 0.42f, 0.16f);
            return Remap(meat, (c, shade) => Color.Lerp(ichor, light, Mathf.InverseLerp(0.55f, 1.25f, shade)) * Mathf.Lerp(0.85f, 1.1f, shade - 0.5f));
        }

        public static Color32[] RoachShellFrom(Color32[] meat)
        {
            var wax = new Color(0.6f, 0.55f, 0.4f);
            var milk = new Color(0.93f, 0.9f, 0.78f);
            return Remap(meat, (c, shade) => Color.Lerp(wax, milk, Mathf.InverseLerp(0.7f, 1.1f, shade)));
        }

        private static Color32[] Remap(Color32[] meat, System.Func<Color, float, Color> map)
        {
            float average = 0f;
            foreach (Color32 c in meat)
            {
                average += (c.r + c.g + c.b) / 765f;
            }
            average = Mathf.Max(0.05f, average / Mathf.Max(1, meat.Length));
            var result = new Color32[meat.Length];
            for (int i = 0; i < meat.Length; i++)
            {
                Color c = meat[i];
                float shade = Mathf.Clamp((c.r + c.g + c.b) / 3f / average, 0.55f, 1.25f);
                Color m = map(c, shade);
                m.a = 1f;
                result[i] = m;
            }
            return result;
        }

        public static readonly Color RoachBoneTint = new Color(0.92f, 0.85f, 0.6f);

        public static float Bone(Part part, float t) => BoneAt(Stage(part), t);

        public static float BoneAt(int stage, float t)
        {
            return Ease((t - BoneStart - stage * BoneStep) / BoneTime);
        }

        public static float Progress(Part part, Layer layer, float t)
        {
            if (part == Part.Gear && layer != Layer.Clothes)
            {
                return 0f;
            }
            return ProgressAt(Stage(part), layer, t);
        }

        public static float ProgressAt(int stage, Layer layer, float t)
        {
            return Mathf.Clamp01((t - LayerStart(layer) - stage * StageStep) / LayerTime(layer));
        }

        public static float WholeProgress(Layer layer, float t)
        {
            return Mathf.Clamp01((t - LayerStart(layer)) / (LayerTime(layer) + 3 * StageStep));
        }

        public static bool BoneShows(Part part, float t)
        {
            return Bone(part, t) > 0.001f && (part == Part.Gear || Progress(part, Layer.Skin, t) < 0.7f);
        }

        public static bool LayerShows(Part part, Layer layer, float t)
        {
            if (Progress(part, layer, t) <= 0f)
            {
                return false;
            }
            return layer == Layer.Clothes || Progress(part, layer + 1, t) < 1f;
        }

        public static Vector3 BoneScale(Part part, float t)
        {
            float b = Bone(part, t);
            return part == Part.UpperLimb || part == Part.LowerLimb ? new Vector3(1f, 1f, b) : new Vector3(b, b, b);
        }

        private const float Front = 0.3f;

        public static float[] SpreadKeys(System.Collections.Generic.IList<Vector3> vertices, System.Collections.Generic.IList<int> triangles, Part part, int seed)
        {
            var seeds = new System.Collections.Generic.List<Vector3>();
            switch (part)
            {
                case Part.UpperLimb:
                case Part.LowerLimb:
                    seeds.Add(new Vector3(0, 0, 0));
                    break;
                case Part.Torso:
                    seeds.Add(new Vector3(0, 0.32f, 0.12f));
                    seeds.Add(new Vector3(0, 0.3f, -0.12f));
                    break;
                case Part.Head:
                case Part.Hand:
                case Part.Boot:
                    seeds.Add(Vector3.zero);
                    break;
            }
            Vector3 metric = part == Part.UpperLimb || part == Part.LowerLimb ? new Vector3(1f, 1f, 0.3f) : Vector3.one;
            return SpreadKeys(vertices, triangles, seeds, metric, seed, 0.03f);
        }

        public static float[] SpreadKeys(System.Collections.Generic.IList<Vector3> vertices, System.Collections.Generic.IList<int> triangles,
            System.Collections.Generic.IList<Vector3> mainSeeds, Vector3 metric, int seed, float patchDelay = -1f)
        {
            int count = triangles.Count / 3;
            var keys = new float[count];
            if (count == 0)
            {
                return keys;
            }
            Vector3 min = Vector3.one * 1e9f, max = Vector3.one * -1e9f;
            foreach (int i in triangles)
            {
                min = Vector3.Min(min, vertices[i]);
                max = Vector3.Max(max, vertices[i]);
            }
            Vector3 size = max - min;
            var seeds = new System.Collections.Generic.List<Vector3>(mainSeeds);
            for (int s = 0; s < 3; s++)
            {
                seeds.Add(min + Vector3.Scale(size, new Vector3(Hash(s, 1, seed), Hash(s, 2, seed), Hash(s, 3, seed))));
            }
            if (patchDelay < 0f)
            {
                patchDelay = 0.05f * Mathf.Max(size.x, Mathf.Max(size.y, size.z));
            }
            var distance = new float[count];
            float far = 1e-4f;
            for (int t = 0; t < count; t++)
            {
                Vector3 c = (vertices[triangles[t * 3]] + vertices[triangles[t * 3 + 1]] + vertices[triangles[t * 3 + 2]]) / 3f;
                float best = float.MaxValue;
                for (int s = 0; s < seeds.Count; s++)
                {
                    float d = Vector3.Scale(c - seeds[s], metric).magnitude + (s >= seeds.Count - 3 ? patchDelay : 0f);
                    best = Mathf.Min(best, d);
                }
                distance[t] = best;
                far = Mathf.Max(far, best);
            }
            for (int t = 0; t < count; t++)
            {
                keys[t] = Mathf.Clamp01(0.8f * distance[t] / far + 0.2f * Hash(t, 7, seed));
            }
            return keys;
        }

        public static void Spread(System.Collections.Generic.IList<Vector3> vertices, System.Collections.Generic.IList<int> triangles, float[] keys, float progress, Vector3[] output)
        {
            float edge = progress * (1f + Front);
            for (int t = 0; t < keys.Length; t++)
            {
                float local = Mathf.Clamp01((edge - keys[t]) / Front);
                float grow = Ease(local);
                grow += 0.25f * Mathf.Sin(Mathf.PI * grow) * (1f - grow * 0.5f);
                int a = triangles[t * 3], b = triangles[t * 3 + 1], c = triangles[t * 3 + 2];
                Vector3 center = (vertices[a] + vertices[b] + vertices[c]) / 3f;
                output[a] = center + (vertices[a] - center) * grow;
                output[b] = center + (vertices[b] - center) * grow;
                output[c] = center + (vertices[c] - center) * grow;
            }
        }

        private struct Strand
        {
            public Vector3 A, C, B;
            public float Thickness;
        }

        public static void BuildMuscle(MeshKit k, Part part, float progress, int seed)
        {
            if (progress <= 0f)
            {
                return;
            }
            k.Use(0);
            var strands = Strands(part);
            for (int i = 0; i < strands.Count; i++)
            {
                Strand s = strands[i];
                float delay = 0.45f * Hash(i, 11, seed);
                float g = Ease((progress - delay) / 0.5f);
                if (g <= 0.01f)
                {
                    continue;
                }
                const int segments = 4;
                Vector3 previous = Bezier(s, 0f);
                float previousRadius = s.Thickness * 0.35f;
                for (int j = 1; j <= segments; j++)
                {
                    float u = g * j / segments;
                    Vector3 p = Bezier(s, u);
                    float belly = 0.45f + 0.55f * Mathf.Sin(Mathf.PI * u);
                    float tip = j == segments && g < 1f ? 0.5f : 1f;
                    float radius = s.Thickness * belly * tip * (0.4f + 0.6f * g);
                    k.Tube(previous, p, previousRadius, radius, 5, caps: j == segments);
                    previous = p;
                    previousRadius = radius;
                }
            }
        }

        private static Vector3 Bezier(Strand s, float u)
        {
            float v = 1f - u;
            return s.A * (v * v) + s.C * (2f * u * v) + s.B * (u * u);
        }

        private static readonly System.Collections.Generic.Dictionary<Part, System.Collections.Generic.List<Strand>> strandCache =
            new System.Collections.Generic.Dictionary<Part, System.Collections.Generic.List<Strand>>();

        private static System.Collections.Generic.List<Strand> Strands(Part part)
        {
            if (strandCache.TryGetValue(part, out var cached))
            {
                return cached;
            }
            var list = new System.Collections.Generic.List<Strand>();
            void Add(Vector3 a, Vector3 c, Vector3 b, float thick) => list.Add(new Strand { A = a, C = c, B = b, Thickness = thick });
            switch (part)
            {
                case Part.UpperLimb:
                case Part.LowerLimb:
                    for (int i = 0; i < 9; i++)
                    {
                        float a = i * Mathf.PI * 2f / 9f + 0.3f * Hash(i, 3, 5);
                        float r = 0.034f + 0.008f * Hash(i, 4, 5);
                        Vector3 Ring(float angle, float radius, float z) => new Vector3(Mathf.Cos(angle) * radius, Mathf.Sin(angle) * radius, z);
                        Add(Ring(a, r * 0.7f, 0.03f), Ring(a + 0.2f, r * 1.45f, 0.48f), Ring(a + 0.4f, r * 0.75f, 0.97f), 0.017f);
                    }
                    break;
                case Part.Torso:
                    for (int side = -1; side <= 1; side += 2)
                    {
                        for (int j = 0; j < 3; j++)
                        {
                            Add(new Vector3(0.01f * side, 0.3f + j * 0.05f, 0.1f), new Vector3(side * 0.1f, 0.36f + j * 0.03f, 0.135f), new Vector3(side * 0.19f, 0.45f, 0.02f), 0.024f);
                        }
                        Add(new Vector3(side * 0.035f, 0.02f, 0.095f), new Vector3(side * 0.04f, 0.16f, 0.125f), new Vector3(side * 0.04f, 0.3f, 0.11f), 0.022f);
                        Add(new Vector3(side * 0.08f, 0.03f, 0.085f), new Vector3(side * 0.09f, 0.16f, 0.115f), new Vector3(side * 0.09f, 0.29f, 0.105f), 0.02f);
                        Add(new Vector3(side * 0.16f, 0.04f, 0.0f), new Vector3(side * 0.165f, 0.17f, 0.07f), new Vector3(side * 0.08f, 0.3f, 0.11f), 0.02f);
                        Add(new Vector3(side * 0.035f, -0.02f, -0.09f), new Vector3(side * 0.07f, 0.24f, -0.125f), new Vector3(side * 0.05f, 0.5f, -0.085f), 0.024f);
                        Add(new Vector3(side * 0.05f, 0.1f, -0.1f), new Vector3(side * 0.16f, 0.24f, -0.1f), new Vector3(side * 0.19f, 0.43f, -0.02f), 0.024f);
                        Add(new Vector3(side * 0.02f, 0.5f, -0.05f), new Vector3(side * 0.1f, 0.55f, -0.04f), new Vector3(side * 0.2f, 0.47f, 0.0f), 0.022f);
                        Add(new Vector3(side * 0.03f, 0.47f, 0.04f), new Vector3(side * 0.045f, 0.54f, 0.03f), new Vector3(side * 0.02f, 0.61f, 0.0f), 0.016f);
                        Add(new Vector3(side * 0.03f, -0.06f, 0.07f), new Vector3(side * 0.12f, -0.02f, 0.09f), new Vector3(side * 0.15f, 0.06f, 0.0f), 0.02f);
                    }
                    break;
                case Part.Head:
                    for (int i = 0; i < 8; i++)
                    {
                        float a = i * Mathf.PI * 2f / 8f;
                        Vector3 around = new Vector3(Mathf.Sin(a), 0f, Mathf.Cos(a));
                        Add(new Vector3(0, 0.05f, 0) + around * 0.055f, new Vector3(0, 0.14f, 0) + new Vector3(around.x * 0.1f, 0, around.z * 0.105f), new Vector3(0, 0.235f, 0), 0.017f);
                    }
                    Add(new Vector3(-0.065f, 0.09f, 0.02f), new Vector3(-0.04f, 0.04f, 0.08f), new Vector3(0.0f, 0.035f, 0.095f), 0.014f);
                    Add(new Vector3(0.065f, 0.09f, 0.02f), new Vector3(0.04f, 0.04f, 0.08f), new Vector3(0.0f, 0.035f, 0.095f), 0.014f);
                    break;
                case Part.Hand:
                    for (int i = 0; i < 5; i++)
                    {
                        float x = (i - 2) * 0.02f;
                        Add(new Vector3(x * 0.5f, -0.02f, 0f), new Vector3(x, -0.008f, 0.06f), new Vector3(x * 1.1f, -0.025f, 0.13f), 0.012f);
                    }
                    break;
                case Part.Boot:
                    foreach (float x in new[] { -0.045f, -0.016f, 0.016f, 0.045f })
                    {
                        Add(new Vector3(x * 0.6f, 0f, -0.02f), new Vector3(x, -0.04f, 0.06f), new Vector3(x * 1.2f, -0.06f, 0.17f), 0.016f);
                    }
                    Add(new Vector3(0f, 0f, 0f), new Vector3(0f, -0.04f, -0.05f), new Vector3(0f, -0.07f, -0.02f), 0.02f);
                    break;
            }
            strandCache[part] = list;
            return list;
        }

        // The meat area of the game's meat texture, as fractions
        public static readonly Vector4 MeatRegion = new Vector4(6f / 64f, 27f / 64f, 0.5f, 0.5f);

        public const string MeatItem = "Item_Food_Meat";

        // Used when the game's meat can't be found
        public static PixelTextures.Recipe FallbackMeat => new PixelTextures.Recipe
        {
            Base = new Color(0.72f, 0.33f, 0.34f),
            Grime = new Color(0.3f, 0.06f, 0.05f),
            Speck = new Color(0.95f, 0.7f, 0.7f),
            GrimeAmount = 0.25f,
            SpeckAmount = 0.12f,
            Contrast = 0.6f,
            Stripes = true,
        };

        private static float Hash(int x, int y, int seed)
        {
            unchecked
            {
                int h = x * 374761393 + y * 668265263 + seed * 1442695041;
                h = (h ^ (h >> 13)) * 1274126177;
                h ^= h >> 16;
                return (h & 0xFFFF) / 65535f;
            }
        }

        public static float Glow(float t)
        {
            return 1f - Ease((t - 2.6f) / (Duration - 2.6f));
        }

        public static readonly Color GlowColor = new Color(1f, 0.55f, 0.15f);

        private static float Ease(float x)
        {
            x = Mathf.Clamp01(x);
            return x * x * (3f - 2f * x);
        }

        public static void BuildBone(MeshKit k, Part part, bool left = false)
        {
            k.Use(0);
            switch (part)
            {
                case Part.Torso:
                    k.Tube(new Vector3(0, -0.06f, -0.04f), new Vector3(0, 0.58f, -0.03f), 0.024f, 0.02f, 6);
                    k.Torus(new Vector3(0, -0.02f, -0.01f), new Vector3(0, 1f, 0.35f), 0.1f, 0.016f, 8, 4);
                    for (int i = 0; i < 4; i++)
                    {
                        float y = 0.24f + i * 0.065f;
                        float r = 0.115f - Mathf.Abs(i - 1.5f) * 0.012f;
                        k.Torus(new Vector3(0, y, 0.0f), new Vector3(0, 1f, -0.25f), r, 0.011f, 10, 4);
                    }
                    k.Tube(new Vector3(-AvatarDesign.ShoulderWidth, AvatarDesign.ShoulderHeight, 0), new Vector3(0, 0.52f * AvatarDesign.TorsoStretch, 0.02f), 0.015f, 0.013f, 5);
                    k.Tube(new Vector3(AvatarDesign.ShoulderWidth, AvatarDesign.ShoulderHeight, 0), new Vector3(0, 0.52f * AvatarDesign.TorsoStretch, 0.02f), 0.015f, 0.013f, 5);
                    k.Tube(new Vector3(-AvatarDesign.HipWidth, -0.07f, 0), new Vector3(0, 0.0f, -0.03f), 0.016f, 0.016f, 5);
                    k.Tube(new Vector3(AvatarDesign.HipWidth, -0.07f, 0), new Vector3(0, 0.0f, -0.03f), 0.016f, 0.016f, 5);
                    break;
                case Part.Head:
                    k.Tube(new Vector3(0, -0.03f, -0.01f), new Vector3(0, 0.06f, 0f), 0.02f, 0.02f, 6);
                    k.Ellipsoid(new Vector3(0, 0.14f, 0.0f), new Vector3(0.075f, 0.085f, 0.09f), 4, 9);
                    k.Block(new Vector3(0, 0.05f, 0.05f), 0.04f, 0.08f, 0.06f, 0.1f, 0.07f, 0.01f);
                    break;
                case Part.UpperLimb:
                case Part.LowerLimb:
                    k.Tube(new Vector3(0, 0, 0f), new Vector3(0, 0, 1f), 0.022f, 0.018f, 6);
                    break;
                case Part.Hand:
                    k.Ellipsoid(new Vector3(0, -0.02f, 0.05f), new Vector3(0.034f, 0.02f, 0.05f), 3, 6);
                    for (int i = 0; i < 4; i++)
                    {
                        float x = (i - 1.5f) * 0.018f;
                        k.Tube(new Vector3(x, -0.02f, 0.08f), new Vector3(x, -0.03f, 0.13f), 0.006f, 0.005f, 4);
                    }
                    break;
                case Part.Boot:
                    k.Tube(new Vector3(0, 0, 0), new Vector3(0, -0.055f, 0.15f), 0.02f, 0.014f, 5);
                    k.Ellipsoid(new Vector3(0, -0.04f, -0.02f), new Vector3(0.025f, 0.025f, 0.035f), 3, 6);
                    break;
            }
        }
    }
}
