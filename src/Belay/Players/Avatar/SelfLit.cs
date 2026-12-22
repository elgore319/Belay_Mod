using UnityEngine;

namespace Belay.Players.Avatar
{
    /// <summary>
    /// Turns on a material's glow (emission) so our models show their own colors in the game's dark levels.
    /// </summary>
    /// <remarks>
    /// The game's build only keeps the Standard shader variants its own materials use. Since the winter update the
    /// only Standard variant with emission is the alpha-blended one (_ALPHABLEND_ON + _EMISSION); asking for
    /// _EMISSION alone falls back to the plain variant, so every teammate came out black. Asking for both keywords
    /// picks the variant that exists, and the blend factors stay opaque (One/Zero, depth write on, geometry
    /// queue), so the model still draws as a solid. Our textures are fully opaque, so the output alpha is 1.
    /// </remarks>
    internal static class SelfLit
    {
        private static readonly int SrcBlend = Shader.PropertyToID("_SrcBlend");
        private static readonly int DstBlend = Shader.PropertyToID("_DstBlend");
        private static readonly int ZWrite = Shader.PropertyToID("_ZWrite");

        public static void Enable(Material m)
        {
            if (m == null)
            {
                return;
            }
            m.EnableKeyword("_EMISSION");
            m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;
            if (m.shader == null || m.shader.name != "Standard")
            {
                return;
            }
            m.EnableKeyword("_ALPHABLEND_ON");
            if (m.HasProperty(SrcBlend))
            {
                m.SetFloat(SrcBlend, (float)UnityEngine.Rendering.BlendMode.One);
            }
            if (m.HasProperty(DstBlend))
            {
                m.SetFloat(DstBlend, (float)UnityEngine.Rendering.BlendMode.Zero);
            }
            if (m.HasProperty(ZWrite))
            {
                m.SetFloat(ZWrite, 1f);
            }
            m.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Geometry;
            m.SetOverrideTag("RenderType", "Opaque");
        }
    }
}
