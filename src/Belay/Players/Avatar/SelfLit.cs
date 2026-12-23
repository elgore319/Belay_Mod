using UnityEngine;

namespace Belay.Players.Avatar
{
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
