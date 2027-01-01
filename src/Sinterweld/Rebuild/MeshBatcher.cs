using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Sinterweld.Core;

namespace Sinterweld.Rebuild
{
    internal static class MeshBatcher
    {
        private const int MaxVerticesPerChunk = 2000000;
        // Keep moderate combined meshes readable for mods like KJR; release CPU buffers on huge assemblies.
        private const int MaxReadableBatchVertices = 150000;
        // Skip batching repeated high-poly meshes so instanced geometry is not duplicated in VRAM.
        private const long HighPolyBucketVertLimit = 500000;
        private const int HighPolyAvgVertsThreshold = 2500;

        private struct BatchKey : IEquatable<BatchKey>
        {
            public Material Material;
            public int Layer;
            public ShadowCastingMode ShadowMode;
            public bool ReceiveShadows;
            public bool IsLit;
            public LitColorPair LitColors;

            public bool Equals(BatchKey other)
            {
                return ReferenceEquals(Material, other.Material)
                    && Layer == other.Layer
                    && ShadowMode == other.ShadowMode
                    && ReceiveShadows == other.ReceiveShadows
                    && IsLit == other.IsLit
                    && (!IsLit || LitColors.Equals(other.LitColors));
            }

            public override bool Equals(object obj) => obj is BatchKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = Material != null ? Material.GetInstanceID() : 0;
                    hash = (hash * 397) ^ Layer;
                    hash = (hash * 397) ^ (int)ShadowMode;
                    hash = (hash * 397) ^ (ReceiveShadows ? 1 : 0);
                    hash = (hash * 397) ^ (IsLit ? 1 : 0);
                    if (IsLit)
                        hash = (hash * 397) ^ LitColors.GetHashCode();
                    return hash;
                }
            }
        }

        private struct SubmeshEntry
        {
            public Mesh Mesh;
            public int SubmeshIndex;
            public Matrix4x4 LocalToModel;
            public MeshRenderer SourceRenderer;
        }

        public static void BatchModel(
            Transform modelRoot,
            string ownerPartName,
            Dictionary<Renderer, LitColorPair> litRenderers
        )
        {
            if (modelRoot == null)
                return;

            var buckets = new Dictionary<BatchKey, List<SubmeshEntry>>();
            var rendererSubmeshTotal = new Dictionary<MeshRenderer, int>();
            var rendererSubmeshBatched = new Dictionary<MeshRenderer, int>();

            MeshRenderer[] renderers = modelRoot.GetComponentsInChildren<MeshRenderer>(includeInactive: true);
            for (int i = 0; i < renderers.Length; i++)
            {
                MeshRenderer mr = renderers[i];
                if (mr == null || !mr.enabled || !mr.gameObject.activeSelf)
                    continue;

                MeshFilter mf = mr.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null || !mf.sharedMesh.isReadable)
                    continue;

                Mesh mesh = mf.sharedMesh;
                if (mesh.vertexCount == 0 || mesh.subMeshCount == 0)
                    continue;

                Material[] mats = mr.sharedMaterials;
                if (mats == null || mats.Length == 0)
                    continue;

                bool allMatsValid = true;
                for (int s = 0; s < mesh.subMeshCount; s++)
                {
                    Material subMat = mats[Math.Min(s, mats.Length - 1)];
                    if (
                        subMat == null
                        || (
                            subMat.shader != null
                            && subMat.shader.name != null
                            && subMat.shader.name.StartsWith("ConformalDecals/", StringComparison.OrdinalIgnoreCase)
                        )
                    )
                    {
                        allMatsValid = false;
                        break;
                    }
                }
                if (!allMatsValid)
                    continue;

                LitColorPair litPair = default;
                bool isLit = litRenderers != null && litRenderers.TryGetValue(mr, out litPair);

                Matrix4x4 localToModel = ComputeRelativeMatrix(mf.transform, modelRoot);
                rendererSubmeshTotal[mr] = mesh.subMeshCount;

                for (int s = 0; s < mesh.subMeshCount; s++)
                {
                    Material mat = mats[Math.Min(s, mats.Length - 1)];
                    var key = new BatchKey
                    {
                        Material = mat,
                        Layer = mr.gameObject.layer,
                        ShadowMode = mr.shadowCastingMode,
                        ReceiveShadows = mr.receiveShadows,
                        IsLit = isLit,
                        LitColors = litPair,
                    };

                    if (!buckets.TryGetValue(key, out List<SubmeshEntry> list))
                    {
                        list = new List<SubmeshEntry>();
                        buckets[key] = list;
                    }

                    list.Add(
                        new SubmeshEntry
                        {
                            Mesh = mesh,
                            SubmeshIndex = s,
                            LocalToModel = localToModel,
                            SourceRenderer = mr,
                        }
                    );
                }
            }

            var skippedHighPolyBuckets = new HashSet<BatchKey>();
            var eligibleRenderers = new HashSet<MeshRenderer>();
            foreach (var kvp in buckets)
            {
                if (kvp.Value.Count < 2)
                    continue;

                long bucketEstVerts = EstimateBucketVertices(kvp.Value, out int uniqueMeshes);
                if (ShouldSkipHighPolyBucket(bucketEstVerts, kvp.Value.Count, uniqueMeshes))
                {
                    skippedHighPolyBuckets.Add(kvp.Key);
                    SinterweldLog.Info(
                        $"Skipped batching {kvp.Value.Count} high-poly renderers (~{bucketEstVerts:N0} verts across "
                            + $"{uniqueMeshes} shared mesh(es)) for '{ownerPartName}' to save GPU VRAM."
                    );
                    continue;
                }

                for (int i = 0; i < kvp.Value.Count; i++)
                {
                    MeshRenderer mr = kvp.Value[i].SourceRenderer;
                    rendererSubmeshBatched.TryGetValue(mr, out int count);
                    rendererSubmeshBatched[mr] = count + 1;
                }
            }

            foreach (var kvp in rendererSubmeshBatched)
            {
                if (rendererSubmeshTotal.TryGetValue(kvp.Key, out int total) && kvp.Value == total)
                    eligibleRenderers.Add(kvp.Key);
            }

            if (eligibleRenderers.Count < 2)
                return;

            int bucketIndex = 0;
            int totalBatchedRenderers = 0;
            int totalOutputMeshes = 0;
            long totalOutputVerts = 0;
            long totalOutputTris = 0;

            foreach (var kvp in buckets)
            {
                if (skippedHighPolyBuckets.Contains(kvp.Key))
                    continue;

                var filtered = new List<SubmeshEntry>(kvp.Value.Count);
                for (int i = 0; i < kvp.Value.Count; i++)
                {
                    if (eligibleRenderers.Contains(kvp.Value[i].SourceRenderer))
                        filtered.Add(kvp.Value[i]);
                }

                if (filtered.Count < 2)
                    continue;

                int created = BuildBatchedChunks(
                    modelRoot,
                    kvp.Key,
                    filtered,
                    bucketIndex++,
                    ownerPartName,
                    litRenderers,
                    ref totalOutputVerts,
                    ref totalOutputTris
                );
                totalOutputMeshes += created;
            }

            foreach (MeshRenderer mr in eligibleRenderers)
            {
                if (mr == null)
                    continue;
                litRenderers?.Remove(mr);
                MeshFilter mf = mr.GetComponent<MeshFilter>();
                UnityEngine.Object.DestroyImmediate(mr);
                if (mf != null)
                    UnityEngine.Object.DestroyImmediate(mf);
                totalBatchedRenderers++;
            }

            if (totalBatchedRenderers > 0)
            {
                SinterweldLog.Info(
                    $"Batched {totalBatchedRenderers} static MeshRenderers into {totalOutputMeshes} combined mesh(es) "
                        + $"({totalOutputVerts:N0} verts, {totalOutputTris:N0} tris) for '{ownerPartName}'."
                );
            }
        }

        private static int BuildBatchedChunks(
            Transform modelRoot,
            BatchKey key,
            List<SubmeshEntry> entries,
            int bucketIndex,
            string ownerPartName,
            Dictionary<Renderer, LitColorPair> litRenderers,
            ref long totalOutputVerts,
            ref long totalOutputTris
        )
        {
            int chunkIndex = 0;
            int cursor = 0;

            while (cursor < entries.Count)
            {
                var chunk = new List<SubmeshEntry>();
                int vertTotal = 0;

                while (cursor < entries.Count)
                {
                    Mesh srcMesh = entries[cursor].Mesh;
                    int estVerts =
                        srcMesh.subMeshCount > 1
                            ? Math.Min(srcMesh.vertexCount, (int)srcMesh.GetIndexCount(entries[cursor].SubmeshIndex))
                            : srcMesh.vertexCount;

                    if (chunk.Count > 0 && vertTotal + estVerts > MaxVerticesPerChunk)
                        break;

                    chunk.Add(entries[cursor]);
                    vertTotal += estVerts;
                    cursor++;
                }

                string prefix = key.IsLit ? "sinterweld_lit" : "sinterweld_batch";
                Mesh combined = MergeSubmeshes(
                    chunk,
                    $"{prefix}_mesh_{bucketIndex}_{chunkIndex}",
                    out int chunkVerts,
                    out int chunkTris
                );
                if (combined == null)
                    continue;

                totalOutputVerts += chunkVerts;
                totalOutputTris += chunkTris;

                SinterweldRegistry.RegisterOwnedMesh(ownerPartName, combined);

                var batchGo = new GameObject($"{prefix}_{bucketIndex}_{chunkIndex}");
                batchGo.layer = key.Layer;
                batchGo.transform.SetParent(modelRoot, worldPositionStays: false);
                batchGo.transform.localPosition = Vector3.zero;
                batchGo.transform.localRotation = Quaternion.identity;
                batchGo.transform.localScale = Vector3.one;

                MeshFilter mf = batchGo.AddComponent<MeshFilter>();
                mf.sharedMesh = combined;

                MeshRenderer mr = batchGo.AddComponent<MeshRenderer>();
                mr.sharedMaterial = key.Material;
                mr.shadowCastingMode = key.ShadowMode;
                mr.receiveShadows = key.ReceiveShadows;

                if (key.IsLit && litRenderers != null)
                    litRenderers[mr] = key.LitColors;

                chunkIndex++;
            }

            return chunkIndex;
        }

        private static Mesh MergeSubmeshes(
            List<SubmeshEntry> entries,
            string meshName,
            out int outVertCount,
            out int outTriCount
        )
        {
            outVertCount = 0;
            outTriCount = 0;

            int estimatedVerts = 0;
            bool anyUv0 = false;
            bool anyUv2 = false;
            bool anyColors = false;
            bool allHaveNormals = true;
            bool allHaveTangents = true;

            for (int i = 0; i < entries.Count; i++)
            {
                Mesh m = entries[i].Mesh;
                int vc = m.vertexCount;
                estimatedVerts +=
                    m.subMeshCount > 1
                        ? Math.Min(vc, (int)m.GetIndexCount(entries[i].SubmeshIndex))
                        : vc;

                if (m.uv != null && m.uv.Length == vc)
                    anyUv0 = true;
                if (m.uv2 != null && m.uv2.Length == vc)
                    anyUv2 = true;
                if (m.colors32 != null && m.colors32.Length == vc)
                    anyColors = true;
                if (m.normals == null || m.normals.Length != vc)
                    allHaveNormals = false;
                if (m.tangents == null || m.tangents.Length != vc)
                    allHaveTangents = false;
            }

            if (estimatedVerts == 0)
                return null;

            var outVerts = new List<Vector3>(estimatedVerts);
            var outNormals = allHaveNormals ? new List<Vector3>(estimatedVerts) : null;
            var outTangents = allHaveTangents ? new List<Vector4>(estimatedVerts) : null;
            var outUv0 = anyUv0 ? new List<Vector2>(estimatedVerts) : null;
            var outUv2 = anyUv2 ? new List<Vector2>(estimatedVerts) : null;
            var outColors = anyColors ? new List<Color32>(estimatedVerts) : null;
            var outTris = new List<int>(estimatedVerts * 2);

            for (int i = 0; i < entries.Count; i++)
            {
                SubmeshEntry entry = entries[i];
                Mesh src = entry.Mesh;
                int vc = src.vertexCount;
                int[] tris = src.GetTriangles(entry.SubmeshIndex);
                if (tris == null || tris.Length < 3)
                    continue;

                Matrix4x4 mtx = entry.LocalToModel;
                bool mirrored = mtx.determinant < 0f;
                Matrix4x4 normalMtx = mtx.inverse.transpose;

                Vector3[] srcVerts = src.vertices;
                Vector3[] srcNormals = outNormals != null ? src.normals : null;
                Vector4[] srcTangents = outTangents != null ? src.tangents : null;
                Vector2[] srcUv0 = outUv0 != null ? src.uv : null;
                Vector2[] srcUv2 = outUv2 != null ? src.uv2 : null;
                Color32[] srcCols = outColors != null ? src.colors32 : null;
                bool hasUv0 = srcUv0 != null && srcUv0.Length == vc;
                bool hasUv2 = srcUv2 != null && srcUv2.Length == vc;
                bool hasCols = srcCols != null && srcCols.Length == vc;
                var white = new Color32(255, 255, 255, 255);

                if (src.subMeshCount > 1)
                {
                    var remap = new int[vc];
                    for (int r = 0; r < vc; r++)
                        remap[r] = -1;

                    var remappedTris = new int[tris.Length];
                    for (int t = 0; t < tris.Length; t++)
                    {
                        int origIdx = tris[t];
                        int mapped = remap[origIdx];
                        if (mapped < 0)
                        {
                            mapped = outVerts.Count;
                            remap[origIdx] = mapped;

                            outVerts.Add(mtx.MultiplyPoint3x4(srcVerts[origIdx]));
                            if (outNormals != null)
                            {
                                Vector3 n = normalMtx.MultiplyVector(srcNormals[origIdx]);
                                outNormals.Add(n.sqrMagnitude > 1e-12f ? n.normalized : Vector3.up);
                            }
                            if (outTangents != null)
                            {
                                Vector4 tg = srcTangents[origIdx];
                                Vector3 dir = mtx.MultiplyVector(new Vector3(tg.x, tg.y, tg.z));
                                if (dir.sqrMagnitude > 1e-12f)
                                    dir.Normalize();
                                outTangents.Add(new Vector4(dir.x, dir.y, dir.z, mirrored ? -tg.w : tg.w));
                            }
                            if (outUv0 != null)
                                outUv0.Add(hasUv0 ? srcUv0[origIdx] : Vector2.zero);
                            if (outUv2 != null)
                                outUv2.Add(hasUv2 ? srcUv2[origIdx] : Vector2.zero);
                            if (outColors != null)
                                outColors.Add(hasCols ? srcCols[origIdx] : white);
                        }
                        remappedTris[t] = mapped;
                    }

                    if (mirrored)
                    {
                        for (int t = 0; t + 2 < remappedTris.Length; t += 3)
                        {
                            outTris.Add(remappedTris[t]);
                            outTris.Add(remappedTris[t + 2]);
                            outTris.Add(remappedTris[t + 1]);
                        }
                    }
                    else
                    {
                        outTris.AddRange(remappedTris);
                    }
                }
                else
                {
                    int baseVertex = outVerts.Count;

                    for (int v = 0; v < vc; v++)
                        outVerts.Add(mtx.MultiplyPoint3x4(srcVerts[v]));

                    if (outNormals != null)
                    {
                        for (int v = 0; v < vc; v++)
                        {
                            Vector3 n = normalMtx.MultiplyVector(srcNormals[v]);
                            outNormals.Add(n.sqrMagnitude > 1e-12f ? n.normalized : Vector3.up);
                        }
                    }

                    if (outTangents != null)
                    {
                        for (int v = 0; v < vc; v++)
                        {
                            Vector4 tg = srcTangents[v];
                            Vector3 dir = mtx.MultiplyVector(new Vector3(tg.x, tg.y, tg.z));
                            if (dir.sqrMagnitude > 1e-12f)
                                dir.Normalize();
                            outTangents.Add(new Vector4(dir.x, dir.y, dir.z, mirrored ? -tg.w : tg.w));
                        }
                    }

                    if (outUv0 != null)
                    {
                        if (hasUv0)
                            outUv0.AddRange(srcUv0);
                        else
                            for (int v = 0; v < vc; v++)
                                outUv0.Add(Vector2.zero);
                    }

                    if (outUv2 != null)
                    {
                        if (hasUv2)
                            outUv2.AddRange(srcUv2);
                        else
                            for (int v = 0; v < vc; v++)
                                outUv2.Add(Vector2.zero);
                    }

                    if (outColors != null)
                    {
                        if (hasCols)
                            outColors.AddRange(srcCols);
                        else
                            for (int v = 0; v < vc; v++)
                                outColors.Add(white);
                    }

                    if (mirrored)
                    {
                        for (int t = 0; t + 2 < tris.Length; t += 3)
                        {
                            outTris.Add(baseVertex + tris[t]);
                            outTris.Add(baseVertex + tris[t + 2]);
                            outTris.Add(baseVertex + tris[t + 1]);
                        }
                    }
                    else
                    {
                        for (int t = 0; t < tris.Length; t++)
                            outTris.Add(baseVertex + tris[t]);
                    }
                }
            }

            if (outVerts.Count == 0 || outTris.Count < 3)
                return null;

            outVertCount = outVerts.Count;
            outTriCount = outTris.Count / 3;

            var mesh = new Mesh
            {
                name = meshName,
                indexFormat = outVerts.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16,
            };

            mesh.SetVertices(outVerts);
            if (outNormals != null)
                mesh.SetNormals(outNormals);
            if (outTangents != null)
                mesh.SetTangents(outTangents);
            if (outUv0 != null)
                mesh.SetUVs(0, outUv0);
            if (outUv2 != null)
                mesh.SetUVs(1, outUv2);
            if (outColors != null)
                mesh.SetColors(outColors);

            mesh.SetTriangles(outTris, 0, calculateBounds: true);

            if (outNormals == null)
                mesh.RecalculateNormals();
            if (outTangents == null && outUv0 != null)
                mesh.RecalculateTangents();

            mesh.UploadMeshData(markNoLongerReadable: outVerts.Count > MaxReadableBatchVertices);
            return mesh;
        }

        internal static bool ShouldSkipHighPolyBucket(
            long estimatedBucketVerts,
            int entryCount,
            int uniqueMeshCount
        )
        {
            if (entryCount < 2 || uniqueMeshCount >= entryCount)
                return false;

            return estimatedBucketVerts > HighPolyBucketVertLimit
                && (estimatedBucketVerts / entryCount) > HighPolyAvgVertsThreshold;
        }

        private static long EstimateBucketVertices(List<SubmeshEntry> entries, out int uniqueMeshCount)
        {
            long total = 0;
            var uniqueMeshes = new HashSet<Mesh>();
            for (int i = 0; i < entries.Count; i++)
            {
                Mesh m = entries[i].Mesh;
                if (m == null)
                    continue;
                uniqueMeshes.Add(m);
                total +=
                    m.subMeshCount > 1
                        ? Math.Min(m.vertexCount, (int)m.GetIndexCount(entries[i].SubmeshIndex))
                        : m.vertexCount;
            }
            uniqueMeshCount = uniqueMeshes.Count;
            return total;
        }

        private static Matrix4x4 ComputeRelativeMatrix(Transform target, Transform ancestor)
        {
            Matrix4x4 mat = Matrix4x4.identity;
            Transform cur = target;
            while (cur != null && cur != ancestor)
            {
                mat = Matrix4x4.TRS(cur.localPosition, cur.localRotation, cur.localScale) * mat;
                cur = cur.parent;
            }
            return mat;
        }
    }
}
