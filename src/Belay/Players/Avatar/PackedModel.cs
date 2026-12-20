using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using UnityEngine;

namespace Belay.Players.Avatar
{
    /// <summary>
    /// Reads a rigged character packed by tools/model-pack/glb_to_crew.py (a .crewmodel: skinned mesh, bones with
    /// fixed names, small pixel texture) into a hidden template object that <see cref="GameModelAvatar"/> copies
    /// and poses like the game's own models. The game has no glTF loader, so the packing happens ahead of time.
    /// </summary>
    internal static class PackedModel
    {
        private const string Magic = "CRWM";
        private const string ResourcePrefix = "Belay.Models.";
        private static GameObject templates;

        /// <summary>The model's bone span over its full height (used to size it like the climber).</summary>
        public static readonly Dictionary<string, float> BoneHeightRatio = new Dictionary<string, float>();

        /// <summary>Whether a packed model with this name ships inside the mod.</summary>
        public static bool Has(string name)
        {
            return typeof(PackedModel).Assembly.GetManifestResourceInfo(ResourcePrefix + name + ".crewmodel") != null;
        }

        /// <summary>Builds the hidden template for a packed model, or returns null (logged) if it can't.</summary>
        public static GameObject Load(string name)
        {
            using (Stream stream = typeof(PackedModel).Assembly.GetManifestResourceStream(ResourcePrefix + name + ".crewmodel"))
            {
                if (stream == null)
                {
                    throw new FileNotFoundException("no packed model " + name);
                }
                var header = new byte[8];
                if (stream.Read(header, 0, 8) != 8 || Encoding.ASCII.GetString(header, 0, 4) != Magic || BitConverter.ToInt32(header, 4) != 1)
                {
                    throw new InvalidDataException("not a version 1 packed model");
                }
                using (var inflate = new DeflateStream(stream, CompressionMode.Decompress))
                using (var reader = new BinaryReader(inflate))
                {
                    return Build(name, reader);
                }
            }
        }

        private static GameObject Build(string name, BinaryReader r)
        {
            if (templates == null)
            {
                // Inactive parent: templates never draw or run, copies are made from them.
                templates = new GameObject("Belay_PackedModels");
                templates.SetActive(false);
                UnityEngine.Object.DontDestroyOnLoad(templates);
            }
            string modelName = Str(r);
            BoneHeightRatio[name] = r.ReadSingle();
            var root = new GameObject("Packed_" + modelName);
            root.transform.SetParent(templates.transform, false);

            int boneCount = r.ReadInt32();
            var bones = new Transform[boneCount];
            var bindposes = new Matrix4x4[boneCount];
            var parents = new int[boneCount];
            for (int i = 0; i < boneCount; i++)
            {
                bones[i] = new GameObject(Str(r)).transform;
                parents[i] = r.ReadInt32();
                Vector3 position = V3(r);
                var rotation = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                Vector3 scale = V3(r);
                bones[i].SetParent(parents[i] >= 0 && parents[i] < i ? bones[parents[i]] : root.transform, false);
                bones[i].localPosition = position;
                bones[i].localRotation = rotation;
                bones[i].localScale = scale;
                var m = new Matrix4x4();
                for (int c = 0; c < 16; c++)
                {
                    m[c] = r.ReadSingle(); // column-major, as written
                }
                bindposes[i] = m;
            }
            // A parent listed after its child (allowed in glTF) is attached now that it exists.
            for (int i = 0; i < boneCount; i++)
            {
                if (parents[i] >= i && parents[i] < boneCount)
                {
                    bones[i].SetParent(bones[parents[i]], false);
                }
            }

            int vertexCount = r.ReadInt32();
            var vertices = new Vector3[vertexCount];
            var normals = new Vector3[vertexCount];
            var uvs = new Vector2[vertexCount];
            var weights = new BoneWeight[vertexCount];
            for (int i = 0; i < vertexCount; i++) vertices[i] = V3(r);
            for (int i = 0; i < vertexCount; i++) normals[i] = V3(r);
            for (int i = 0; i < vertexCount; i++) uvs[i] = new Vector2(r.ReadSingle(), r.ReadSingle());
            byte[] boneIndex = r.ReadBytes(vertexCount * 4);
            for (int i = 0; i < vertexCount; i++)
            {
                weights[i] = new BoneWeight
                {
                    boneIndex0 = boneIndex[i * 4], boneIndex1 = boneIndex[i * 4 + 1],
                    boneIndex2 = boneIndex[i * 4 + 2], boneIndex3 = boneIndex[i * 4 + 3],
                    weight0 = r.ReadSingle(), weight1 = r.ReadSingle(), weight2 = r.ReadSingle(), weight3 = r.ReadSingle(),
                };
            }
            int indexCount = r.ReadInt32();
            var triangles = new int[indexCount];
            for (int i = 0; i < indexCount; i++) triangles[i] = r.ReadInt32();

            int texW = r.ReadInt32(), texH = r.ReadInt32();
            byte[] rgba = r.ReadBytes(texW * texH * 4);
            var pixels = new Color32[texW * texH];
            for (int i = 0; i < pixels.Length; i++)
            {
                pixels[i] = new Color32(rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2], 255);
            }

            var mesh = new Mesh { name = "Packed_" + modelName };
            if (vertexCount > 65000)
            {
                mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            }
            mesh.vertices = vertices;
            mesh.normals = normals;
            mesh.uv = uvs;
            mesh.boneWeights = weights;
            mesh.bindposes = bindposes;
            mesh.triangles = triangles;
            mesh.RecalculateBounds();
            UnityEngine.Object.DontDestroyOnLoad(mesh);

            // Point-filtered like the game's characters and our own climber.
            var texture = new Texture2D(texW, texH, TextureFormat.RGBA32, false)
            {
                name = "Packed_" + modelName,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
            };
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            UnityEngine.Object.DontDestroyOnLoad(texture);

            // The renderer sits on the root, which the avatar code leaves out when it measures the bones.
            var skin = root.AddComponent<SkinnedMeshRenderer>();
            skin.sharedMesh = mesh;
            skin.bones = bones;
            skin.rootBone = FirstRoot(bones, parents) ?? root.transform;
            skin.sharedMaterial = ClimberAvatar.MakeTexturedMaterial(texture, "Packed_" + modelName);
            skin.updateWhenOffscreen = true;
            Plugin.Log.LogInfo("Loaded packed model " + name + ": " + boneCount + " bones, " + vertexCount + " vertices.");
            return root;
        }

        private static Transform FirstRoot(Transform[] bones, int[] parents)
        {
            for (int i = 0; i < bones.Length; i++)
            {
                if (parents[i] < 0 || parents[i] >= bones.Length)
                {
                    return bones[i];
                }
            }
            return null;
        }

        private static Vector3 V3(BinaryReader r) => new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

        private static string Str(BinaryReader r)
        {
            int length = r.ReadInt32();
            return Encoding.UTF8.GetString(r.ReadBytes(length));
        }
    }
}
