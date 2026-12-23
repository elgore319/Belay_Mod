using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.Rendering;
using UnityEngine.ResourceManagement.AsyncOperations;
using static Belay.Players.Avatar.RadSuitRig;

namespace Belay.Players.Avatar
{
    /// <summary>
    /// The Core's radiation suit (Prop_RadSuit) as a wearable model. The game only has it as a single solid prop
    /// in a standing pose, so this cuts its pieces onto a skeleton of our own, adds a helmet in the suit's own
    /// texture, and hands it to <see cref="GameModelAvatar"/> like any rigged game model.
    /// </summary>
    internal static class RadSuitModel
    {
        public const string MeshName = "Prop_RadSuit";
        private static readonly string[] CoreLevels = { "M6_Core_Interrupt_01" };

        private static GameObject built;
        private static float nextScan;
        private static readonly Dictionary<string, AsyncOperationHandle<GameObject>> loads = new Dictionary<string, AsyncOperationHandle<GameObject>>();

        /// <summary>The rigged suit, or null while the prop hasn't been found yet.</summary>
        public static GameObject Source()
        {
            if (built != null)
            {
                return built;
            }
            MeshFilter prop = FindProp();
            if (prop == null || prop.sharedMesh == null)
            {
                return null;
            }
            Mesh mesh = prop.sharedMesh;
            if (mesh.isReadable)
            {
                gPos = mesh.vertices;
                gNormals = mesh.normals;
                gUv = mesh.uv;
                gTris = mesh.triangles;
            }
            else if (!ReadFromGpu(mesh))
            {
                return null;
            }
            Renderer renderer = prop.GetComponent<Renderer>();
            built = Build(gPos, gNormals, gUv, gTris, renderer != null ? renderer.sharedMaterial : null);
            return built;
        }

        private static Vector3[] gPos, gNormals;
        private static Vector2[] gUv;
        private static int[] gTris;
        private static bool gpuStarted, gpuFailed;
        private static int gpuPending, gpuWaits;

        /// <summary>
        /// The game ships the suit's mesh without a CPU copy, so copy its vertex and index buffers back from the
        /// graphics card. Returns true once both have arrived.
        /// </summary>
        private static bool ReadFromGpu(Mesh mesh)
        {
            if (gpuFailed)
            {
                return false;
            }
            if (gpuStarted)
            {
                return gpuPending == 0 && gPos != null && gTris != null;
            }
            // Don't change the buffers' targets here: on a mesh without a CPU copy that makes Unity rebuild
            // them from data it no longer has, and the index buffer comes back null. A readback copies any
            // buffer as it is.
            if (mesh.GetIndexBuffer() is GraphicsBuffer probe)
            {
                probe.Dispose();
            }
            else
            {
                // Not on the graphics card yet (the level's still loading): look again shortly.
                if (++gpuWaits == 40)
                {
                    // Keep looking (a slow disk can take a while); just say so once.
                    Plugin.Log.LogInfo("Radiation suit: its mesh isn't on the graphics card yet; still waiting");
                }
                return false;
            }
            gpuStarted = true;
            try
            {
                int count = mesh.vertexCount;
                gPos = new Vector3[count];
                gNormals = new Vector3[count];
                gUv = new Vector2[count];
                VertexAttributeDescriptor[] attributes = mesh.GetVertexAttributes();
                for (int stream = 0; stream < mesh.vertexBufferCount; stream++)
                {
                    int s = stream;
                    int stride = mesh.GetVertexBufferStride(s);
                    GraphicsBuffer buffer = mesh.GetVertexBuffer(s);
                    gpuPending++;
                    AsyncGPUReadback.Request(buffer, request =>
                    {
                        try
                        {
                            if (request.hasError)
                            {
                                Fail("the vertex readback failed");
                                return;
                            }
                            byte[] data = request.GetData<byte>().ToArray();
                            foreach (VertexAttributeDescriptor a in attributes)
                            {
                                if (a.stream != s)
                                {
                                    continue;
                                }
                                int offset = mesh.GetVertexAttributeOffset(a.attribute);
                                for (int i = 0; i < count; i++)
                                {
                                    int at = i * stride + offset;
                                    if (a.attribute == VertexAttribute.Position)
                                    {
                                        gPos[i] = new Vector3(Read(data, at, a.format, 0), Read(data, at, a.format, 1), Read(data, at, a.format, 2));
                                    }
                                    else if (a.attribute == VertexAttribute.Normal)
                                    {
                                        gNormals[i] = new Vector3(Read(data, at, a.format, 0), Read(data, at, a.format, 1), Read(data, at, a.format, 2));
                                    }
                                    else if (a.attribute == VertexAttribute.TexCoord0)
                                    {
                                        gUv[i] = new Vector2(Read(data, at, a.format, 0), Read(data, at, a.format, 1));
                                    }
                                }
                            }
                        }
                        catch (Exception e)
                        {
                            Fail(e.Message);
                        }
                        finally
                        {
                            buffer.Dispose();
                            gpuPending--;
                        }
                    });
                }
                GraphicsBuffer indices = mesh.GetIndexBuffer();
                int start = (int)mesh.GetIndexStart(0), length = (int)mesh.GetIndexCount(0), baseVertex = (int)mesh.GetBaseVertex(0);
                bool wide = mesh.indexFormat == IndexFormat.UInt32;
                gpuPending++;
                AsyncGPUReadback.Request(indices, request =>
                {
                    try
                    {
                        if (request.hasError)
                        {
                            Fail("the index readback failed");
                            return;
                        }
                        byte[] data = request.GetData<byte>().ToArray();
                        var tris = new int[length];
                        for (int i = 0; i < length; i++)
                        {
                            int at = (start + i) * (wide ? 4 : 2);
                            tris[i] = baseVertex + (wide ? BitConverter.ToInt32(data, at) : BitConverter.ToUInt16(data, at));
                        }
                        gTris = tris;
                    }
                    catch (Exception e)
                    {
                        Fail(e.Message);
                    }
                    finally
                    {
                        indices.Dispose();
                        gpuPending--;
                    }
                });
            }
            catch (Exception e)
            {
                Fail(e.Message);
            }
            return false;
        }

        private static void Fail(string why)
        {
            if (!gpuFailed)
            {
                gpuFailed = true;
                Plugin.Log.LogWarning("Couldn't copy the radiation suit's mesh (" + why + "), so the look stays the standard climber.");
            }
        }

        private static float Read(byte[] data, int at, VertexAttributeFormat format, int component)
        {
            switch (format)
            {
                case VertexAttributeFormat.Float32: return BitConverter.ToSingle(data, at + component * 4);
                case VertexAttributeFormat.Float16: return Mathf.HalfToFloat(BitConverter.ToUInt16(data, at + component * 2));
                case VertexAttributeFormat.UNorm16: return BitConverter.ToUInt16(data, at + component * 2) / 65535f;
                case VertexAttributeFormat.SNorm16: return Mathf.Max(BitConverter.ToInt16(data, at + component * 2) / 32767f, -1f);
                case VertexAttributeFormat.UNorm8: return data[at + component] / 255f;
                case VertexAttributeFormat.SNorm8: return Mathf.Max((sbyte)data[at + component] / 127f, -1f);
                default: throw new NotSupportedException("vertex format " + format);
            }
        }

        private static MeshFilter FindProp()
        {
            foreach (string id in CoreLevels)
            {
                M_Level.LevelAssetHolder holder = null;
                try
                {
                    holder = CL_AssetManager.GetLevelAsset(id);
                }
                catch (Exception)
                {
                }
                if (holder == null)
                {
                    continue;
                }
                MeshFilter found = FindIn(holder.level != null ? holder.level.gameObject : null);
                if (found != null)
                {
                    return found;
                }
                if (holder.levelAssetReference == null || !holder.levelAssetReference.RuntimeKeyIsValid())
                {
                    continue;
                }
                if (!loads.TryGetValue(id, out AsyncOperationHandle<GameObject> handle))
                {
                    handle = Addressables.LoadAssetAsync<GameObject>(holder.levelAssetReference.RuntimeKey);
                    loads[id] = handle;
                }
                if (handle.IsValid() && handle.Status == AsyncOperationStatus.Succeeded)
                {
                    found = FindIn(handle.Result);
                    if (found != null)
                    {
                        return found;
                    }
                }
            }
            // The main menu's Core backdrop, or a Core level the run has spawned.
            if (Time.unscaledTime >= nextScan)
            {
                nextScan = Time.unscaledTime + 5f;
                foreach (MeshFilter f in Resources.FindObjectsOfTypeAll<MeshFilter>())
                {
                    if (f != null && f.sharedMesh != null && f.sharedMesh.name == MeshName)
                    {
                        return f;
                    }
                }
            }
            return null;
        }

        private static MeshFilter FindIn(GameObject level)
        {
            if (level == null)
            {
                return null;
            }
            foreach (MeshFilter f in level.GetComponentsInChildren<MeshFilter>(true))
            {
                if (f.sharedMesh != null && f.sharedMesh.name == MeshName)
                {
                    return f;
                }
            }
            return null;
        }

        private static GameObject Build(Vector3[] pos, Vector3[] normals0, Vector2[] uv0, int[] tris0, Material material)
        {
            // Kept under an inactive holder so the copy GameModelAvatar makes is the only one drawn.
            var holder = new GameObject("Belay_RadSuitSource");
            holder.SetActive(false);
            UnityEngine.Object.DontDestroyOnLoad(holder);
            var root = new GameObject("RadSuit");
            root.transform.SetParent(holder.transform, false);

            var bones = new Transform[(int)Bone.Count];
            Transform Make(Bone b, Transform parent, Vector3 at)
            {
                var t = new GameObject(BoneNames[(int)b]).transform;
                t.SetParent(parent, false);
                t.position = root.transform.TransformPoint(at);
                bones[(int)b] = t;
                return t;
            }
            Make(Bone.Hips, root.transform, Pelvis);
            Make(Bone.Chest, bones[(int)Bone.Hips], Chest);
            Make(Bone.Neck, bones[(int)Bone.Chest], Neck);
            new GameObject("Top").transform.SetParent(bones[(int)Bone.Neck], false);
            bones[(int)Bone.Neck].Find("Top").position = root.transform.TransformPoint(Top);
            for (int side = 0; side < 2; side++)
            {
                Vector3 m = side == 0 ? new Vector3(-1f, 1f, 1f) : Vector3.one;
                Bone upper = side == 0 ? Bone.UpperL : Bone.UpperR, thigh = side == 0 ? Bone.ThighL : Bone.ThighR;
                Make(upper, bones[(int)Bone.Chest], Vector3.Scale(Shoulder, m));
                Make(upper + 1, bones[(int)upper], Vector3.Scale(Elbow, m));
                Make(upper + 2, bones[(int)upper + 1], Vector3.Scale(Wrist, m));
                Make(thigh, bones[(int)Bone.Hips], Vector3.Scale(Hip, m));
                Make(thigh + 1, bones[(int)thigh], Vector3.Scale(Knee, m));
                Transform foot = Make(thigh + 2, bones[(int)thigh + 1], Vector3.Scale(Ankle, m));
                var sole = new GameObject("Sole").transform;
                sole.SetParent(foot, false);
                sole.position = root.transform.TransformPoint(Vector3.Scale(Sole, m));
            }

            RadSuitRig.Rig(pos, normals0, uv0, tris0, out List<Vector3> verts, out List<Vector3> normals,
                out List<Vector2> uvs, out List<BoneWeight> weights, out List<int> tris);
            var mesh = new Mesh { name = "Belay_RadSuit" };
            if (verts.Count > 65000)
            {
                mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            }
            mesh.SetVertices(verts);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.boneWeights = weights.ToArray();
            mesh.RecalculateBounds();
            var skin = new GameObject("RadSuit_Body").AddComponent<SkinnedMeshRenderer>();
            skin.transform.SetParent(root.transform, false);
            skin.sharedMesh = mesh;
            var bind = new Matrix4x4[bones.Length];
            for (int i = 0; i < bones.Length; i++)
            {
                bind[i] = bones[i].worldToLocalMatrix * root.transform.localToWorldMatrix;
            }
            mesh.bindposes = bind;
            skin.bones = bones;
            skin.rootBone = bones[(int)Bone.Hips];
            skin.updateWhenOffscreen = true;
            if (material != null)
            {
                skin.sharedMaterial = new Material(material) { name = "Belay_RadSuit" };
            }
            return root;
        }

    }
}
