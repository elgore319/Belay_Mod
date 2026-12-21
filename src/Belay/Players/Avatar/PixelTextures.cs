using UnityEngine;

namespace Belay.Players.Avatar
{
    /// <summary>
    /// Grimy, point-filtered, tileable pixel textures in the game's style: quantized value noise, grime blotches
    /// and specks. Pure math, shared with the preview tool.
    /// </summary>
    public static class PixelTextures
    {
        public const int Size = 32;

        public struct Recipe
        {
            public Color Base;
            public Color Grime;
            public Color Speck;
            public float GrimeAmount;  // 0..1 share of the surface covered in grime blotches
            public float SpeckAmount;  // 0..1 share of single bright/dark pixels
            public float Contrast;     // spread of the shade bands
            public bool Stripes;       // woven webbing rows
            public bool Flat;          // a single color (lamp lens)
            public bool Suit;          // the radiation suit's shading: smooth shade ramp, fine dither weave, no stray specks
            public bool Panels;        // with Suit: dark panel seams with a lit edge, like the suit's plating
        }

        private static readonly float[] Shades = { 0.5f, 0.68f, 0.84f, 1f, 1.16f };

        public static Color32[] Generate(Recipe r, int seed)
        {
            var pixels = new Color32[Size * Size];
            for (int y = 0; y < Size; y++)
            {
                for (int x = 0; x < Size; x++)
                {
                    Color c = r.Base;
                    if (r.Suit && !r.Flat)
                    {
                        c = SuitPixel(r, x, y, seed);
                    }
                    else if (!r.Flat)
                    {
                        float v = 0.4f * Noise(x, y, 8, seed) + 0.3f * Noise(x, y, 4, seed + 11) + 0.3f * Hash(x, y, seed + 23);
                        if (r.Stripes)
                        {
                            v = 0.6f * v + 0.4f * ((y % 4) < 2 ? 0.75f : 0.25f);
                        }
                        int band = Mathf.Clamp(Mathf.FloorToInt(Mathf.Lerp(0.5f - r.Contrast, 0.5f + r.Contrast, v) * Shades.Length), 0, Shades.Length - 1);
                        c = r.Base * Shades[band];

                        float grime = 0.6f * Noise(x, y, 8, seed + 37) + 0.4f * Noise(x, y, 2, seed + 41);
                        if (grime > 1f - r.GrimeAmount)
                        {
                            c = Color.Lerp(c, r.Grime, grime > 1f - r.GrimeAmount * 0.5f ? 0.9f : 0.55f);
                        }
                        if (Hash(x, y, seed + 53) > 1f - r.SpeckAmount)
                        {
                            c = Hash(x, y, seed + 59) > 0.5f ? r.Speck : Color.Lerp(c, r.Grime, 0.8f);
                        }
                    }
                    c.a = 1f;
                    pixels[y * Size + x] = c;
                }
            }
            return pixels;
        }

        // 2x2 ordered dither: gives the fine checker weave between shades that the game's suit texture has.
        private static readonly float[] Bayer = { 0.125f, 0.625f, 0.875f, 0.375f };
        private static readonly float[] SuitShades = { 0.42f, 0.6f, 0.78f, 0.94f, 1.1f };

        private static Color SuitPixel(Recipe r, int x, int y, int seed)
        {
            float threshold = Bayer[(x & 1) + 2 * (y & 1)];
            // Broad, soft light and dark areas rather than per-pixel noise.
            float v = 0.55f * Noise(x, y, 16, seed) + 0.3f * Noise(x, y, 8, seed + 11) + 0.15f * Noise(x, y, 4, seed + 17);
            if (r.Stripes)
            {
                v = 0.55f * v + 0.45f * ((y % 4) < 2 ? 0.8f : 0.2f);
            }
            float spread = Mathf.Clamp(r.Contrast * 1.6f, 0.2f, 0.9f);
            float level = Mathf.Lerp(2f - 2.2f * spread, 2f + 2.2f * spread, v);
            int band = Mathf.Clamp(Mathf.FloorToInt(level + threshold - 0.5f), 0, SuitShades.Length - 1);
            float shade = SuitShades[band];

            if (r.Panels)
            {
                // Plates on an 8 px grid in rows of 16; seams break off at random so it reads as plating, not tiles.
                int row = y % 16;
                int cellX = x / 8, cellY = y / 16;
                bool vertical = (x % 8) == 0 && Hash(cellX, cellY, seed + 71) > 0.75f;
                bool horizontal = row == 0 && Hash(cellX, cellY, seed + 73) > 0.3f;
                if (horizontal || vertical)
                {
                    shade = 0.3f;
                }
                else if (row == 1 && Hash(cellX, cellY, seed + 73) > 0.3f)
                {
                    shade = Mathf.Max(shade, 1.1f);
                }
                else if ((x % 8) == 1 && Hash(cellX, cellY, seed + 71) > 0.75f)
                {
                    shade = Mathf.Max(shade, 0.94f);
                }
            }
            Color c = r.Base * shade;

            // Grime is dithered in at the edges so it soaks into the weave rather than sitting on top in blocks.
            float grime = 0.6f * Noise(x, y, 8, seed + 37) + 0.4f * Noise(x, y, 16, seed + 41);
            float edge = 1f - r.GrimeAmount * 0.8f;
            if (grime > edge + 0.12f || (grime > edge && threshold > 0.5f))
            {
                c = Color.Lerp(c, r.Grime, grime > edge + 0.2f ? 0.7f : 0.45f);
            }
            if (Hash(x, y, seed + 53) > 1f - r.SpeckAmount * 0.3f)
            {
                c = Color.Lerp(c, r.Speck, 0.5f);
            }
            return c;
        }

        /// <summary>Blocky, tileable value noise with cells <paramref name="cell"/> pixels wide.</summary>
        private static float Noise(int x, int y, int cell, int seed)
        {
            int cells = Size / cell;
            float fx = (float)x / cell, fy = (float)y / cell;
            int x0 = Mathf.FloorToInt(fx), y0 = Mathf.FloorToInt(fy);
            float tx = Smooth(fx - x0), ty = Smooth(fy - y0);
            float a = Hash(x0 % cells, y0 % cells, seed);
            float b = Hash((x0 + 1) % cells, y0 % cells, seed);
            float c = Hash(x0 % cells, (y0 + 1) % cells, seed);
            float d = Hash((x0 + 1) % cells, (y0 + 1) % cells, seed);
            return Mathf.Lerp(Mathf.Lerp(a, b, tx), Mathf.Lerp(c, d, tx), ty);
        }

        private static float Smooth(float t) => t * t * (3f - 2f * t);

        private static float Hash(int x, int y, int seed)
        {
            unchecked
            {
                uint h = (uint)(x * 374761393 + y * 668265263 + seed * 2147483647);
                h = (h ^ (h >> 13)) * 1274126177u;
                h ^= h >> 16;
                return (h & 0xFFFFFF) / (float)0x1000000;
            }
        }
    }
}
