using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

namespace Sinterweld.Core
{
    internal static class ProceduralMeshCodec
    {
        private static readonly byte[] Magic = { (byte)'S', (byte)'W', (byte)'M', (byte)'S' };
        private static readonly byte[] LegacyMagic = { (byte)'V', (byte)'M', (byte)'S', (byte)'H' };
        private const int FormatVersion = 1;

        private const byte FlagNormals = 1 << 0;
        private const byte FlagTangents = 1 << 1;
        private const byte FlagUv0 = 1 << 2;
        private const byte FlagUv2 = 1 << 3;
        private const byte FlagColors = 1 << 4;

        public static void Save(string filePath, List<Mesh> meshes)
        {
            if (meshes == null || meshes.Count == 0)
                return;

            string dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            using (var fs = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var bw = new BinaryWriter(fs))
            {
                bw.Write(Magic);
                bw.Write(FormatVersion);
                bw.Write(meshes.Count);

                for (int i = 0; i < meshes.Count; i++)
                    WriteMesh(bw, meshes[i]);
            }
        }

        public static List<Mesh> Load(string filePath)
        {
            if (!File.Exists(filePath))
                return null;

            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var br = new BinaryReader(fs))
            {
                byte[] header = br.ReadBytes(4);
                bool matchesCurrent =
                    header.Length == 4
                    && header[0] == Magic[0]
                    && header[1] == Magic[1]
                    && header[2] == Magic[2]
                    && header[3] == Magic[3];
                bool matchesLegacy =
                    header.Length == 4
                    && header[0] == LegacyMagic[0]
                    && header[1] == LegacyMagic[1]
                    && header[2] == LegacyMagic[2]
                    && header[3] == LegacyMagic[3];
                if (!matchesCurrent && !matchesLegacy)
                {
                    throw new InvalidDataException($"Invalid .swmesh header in '{filePath}'.");
                }

                int version = br.ReadInt32();
                if (version != FormatVersion)
                    throw new InvalidDataException($"Unsupported .swmesh version {version} in '{filePath}'.");

                int count = br.ReadInt32();
                var result = new List<Mesh>(count);
                for (int i = 0; i < count; i++)
                    result.Add(ReadMesh(br));

                return result;
            }
        }

        private static void WriteMesh(BinaryWriter bw, Mesh mesh)
        {
            if (mesh == null)
            {
                bw.Write("");
                bw.Write(0);
                return;
            }

            Vector3[] verts = mesh.vertices;
            int vc = verts != null ? verts.Length : 0;

            bw.Write(mesh.name ?? "");
            bw.Write(vc);
            if (vc == 0)
                return;

            Vector3[] normals = mesh.normals;
            Vector4[] tangents = mesh.tangents;
            Vector2[] uv0 = mesh.uv;
            Vector2[] uv2 = mesh.uv2;
            Color32[] colors = mesh.colors32;

            byte flags = 0;
            if (normals != null && normals.Length == vc)
                flags |= FlagNormals;
            if (tangents != null && tangents.Length == vc)
                flags |= FlagTangents;
            if (uv0 != null && uv0.Length == vc)
                flags |= FlagUv0;
            if (uv2 != null && uv2.Length == vc)
                flags |= FlagUv2;
            if (colors != null && colors.Length == vc)
                flags |= FlagColors;

            bw.Write(flags);

            for (int i = 0; i < vc; i++)
            {
                bw.Write(verts[i].x);
                bw.Write(verts[i].y);
                bw.Write(verts[i].z);
            }

            if ((flags & FlagNormals) != 0)
            {
                for (int i = 0; i < vc; i++)
                {
                    bw.Write(normals[i].x);
                    bw.Write(normals[i].y);
                    bw.Write(normals[i].z);
                }
            }

            if ((flags & FlagTangents) != 0)
            {
                for (int i = 0; i < vc; i++)
                {
                    bw.Write(tangents[i].x);
                    bw.Write(tangents[i].y);
                    bw.Write(tangents[i].z);
                    bw.Write(tangents[i].w);
                }
            }

            if ((flags & FlagUv0) != 0)
            {
                for (int i = 0; i < vc; i++)
                {
                    bw.Write(uv0[i].x);
                    bw.Write(uv0[i].y);
                }
            }

            if ((flags & FlagUv2) != 0)
            {
                for (int i = 0; i < vc; i++)
                {
                    bw.Write(uv2[i].x);
                    bw.Write(uv2[i].y);
                }
            }

            if ((flags & FlagColors) != 0)
            {
                for (int i = 0; i < vc; i++)
                {
                    bw.Write(colors[i].r);
                    bw.Write(colors[i].g);
                    bw.Write(colors[i].b);
                    bw.Write(colors[i].a);
                }
            }

            int subMeshCount = mesh.subMeshCount;
            bw.Write(subMeshCount);
            for (int s = 0; s < subMeshCount; s++)
            {
                int[] tris = mesh.GetTriangles(s);
                bw.Write(tris.Length);
                for (int t = 0; t < tris.Length; t++)
                    bw.Write(tris[t]);
            }
        }

        private static Mesh ReadMesh(BinaryReader br)
        {
            string name = br.ReadString();
            int vc = br.ReadInt32();
            if (vc <= 0)
                return null;

            byte flags = br.ReadByte();

            var verts = new Vector3[vc];
            for (int i = 0; i < vc; i++)
                verts[i] = new Vector3(br.ReadSingle(), br.ReadSingle(), br.ReadSingle());

            Vector3[] normals = null;
            if ((flags & FlagNormals) != 0)
            {
                normals = new Vector3[vc];
                for (int i = 0; i < vc; i++)
                    normals[i] = new Vector3(br.ReadSingle(), br.ReadSingle(), br.ReadSingle());
            }

            Vector4[] tangents = null;
            if ((flags & FlagTangents) != 0)
            {
                tangents = new Vector4[vc];
                for (int i = 0; i < vc; i++)
                    tangents[i] = new Vector4(br.ReadSingle(), br.ReadSingle(), br.ReadSingle(), br.ReadSingle());
            }

            Vector2[] uv0 = null;
            if ((flags & FlagUv0) != 0)
            {
                uv0 = new Vector2[vc];
                for (int i = 0; i < vc; i++)
                    uv0[i] = new Vector2(br.ReadSingle(), br.ReadSingle());
            }

            Vector2[] uv2 = null;
            if ((flags & FlagUv2) != 0)
            {
                uv2 = new Vector2[vc];
                for (int i = 0; i < vc; i++)
                    uv2[i] = new Vector2(br.ReadSingle(), br.ReadSingle());
            }

            Color32[] colors = null;
            if ((flags & FlagColors) != 0)
            {
                colors = new Color32[vc];
                for (int i = 0; i < vc; i++)
                    colors[i] = new Color32(br.ReadByte(), br.ReadByte(), br.ReadByte(), br.ReadByte());
            }

            int subMeshCount = br.ReadInt32();
            var mesh = new Mesh
            {
                name = name,
                indexFormat = vc > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16,
                vertices = verts,
            };

            if (normals != null)
                mesh.normals = normals;
            if (tangents != null)
                mesh.tangents = tangents;
            if (uv0 != null)
                mesh.uv = uv0;
            if (uv2 != null)
                mesh.uv2 = uv2;
            if (colors != null)
                mesh.colors32 = colors;

            mesh.subMeshCount = subMeshCount;
            for (int s = 0; s < subMeshCount; s++)
            {
                int triLen = br.ReadInt32();
                var tris = new int[triLen];
                for (int t = 0; t < triLen; t++)
                    tris[t] = br.ReadInt32();
                mesh.SetTriangles(tris, s, calculateBounds: false);
            }

            mesh.RecalculateBounds();
            if (normals == null)
                mesh.RecalculateNormals();
            if (tangents == null && uv0 != null)
                mesh.RecalculateTangents();

            mesh.UploadMeshData(markNoLongerReadable: false);
            return mesh;
        }
    }
}
