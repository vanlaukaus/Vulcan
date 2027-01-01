using System;
using System.Collections.Generic;
using UnityEngine;
using Sinterweld.Core;

namespace Sinterweld.Rebuild
{
    internal static class ModelSanitizer
    {
        private const int SimplifyMinColliderThreshold = 24;
        private const int SimplifyTargetMaxBoxes = 180;
        private const float MinBoxAxisSize = 0.02f;

        private struct VoxelKey : IEquatable<VoxelKey>
        {
            public int X;
            public int Y;
            public int Z;

            public bool Equals(VoxelKey other) => X == other.X && Y == other.Y && Z == other.Z;

            public override bool Equals(object obj) => obj is VoxelKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = X * 73856093;
                    h ^= Y * 19349663;
                    h ^= Z * 83492791;
                    return h;
                }
            }
        }
        private static int _partTriggersLayer = -1;
        private static int _wheelCollidersLayer = -1;
        private static bool _layersInitialized;

        public static void Sanitize(
            Transform containerRoot,
            string ownerPartName,
            Dictionary<Renderer, LitColorPair> litRenderers = null
        )
        {
            EnsureLayers();

            DestroyInactiveAndIconOnly(containerRoot);
            BakeSkinnedMeshes(containerRoot, ownerPartName, litRenderers);
            int replacedCoplanar = StripNonStructuralComponents(containerRoot);
            if (replacedCoplanar > 0)
            {
                SinterweldLog.Info(
                    $"Replaced {replacedCoplanar} coplanar source MeshCollider(s) with BoxCollider(s) on '{containerRoot.name}' for '{ownerPartName}'."
                );
            }
        }

        public static void PruneEmptyTransforms(Transform root)
        {
            for (int i = root.childCount - 1; i >= 0; i--)
            {
                Transform child = root.GetChild(i);
                PruneEmptyTransforms(child);

                if (child.childCount > 0)
                    continue;

                if (child.GetComponent<Renderer>() != null || child.GetComponent<Collider>() != null)
                    continue;

                UnityEngine.Object.DestroyImmediate(child.gameObject);
            }
        }

        // Uses local geometry because PhysX Collider.bounds is uninitialized on inactive prefabs.
        public static void SimplifyColliders(
            Transform modelRoot,
            ColliderMode mode,
            string ownerPartName
        )
        {
            if (modelRoot == null || mode == ColliderMode.Exact)
                return;

            Collider[] allColliders = modelRoot.GetComponentsInChildren<Collider>(includeInactive: true);
            var activeColliders = new List<Collider>(allColliders.Length);
            var colBounds = new List<Bounds>(allColliders.Length);

            for (int i = 0; i < allColliders.Length; i++)
            {
                Collider col = allColliders[i];
                if (col == null || !col.enabled || col.isTrigger)
                    continue;

                activeColliders.Add(col);
                if (TryComputeModelSpaceBounds(col, modelRoot, out Bounds b))
                    colBounds.Add(b);
            }

            if (mode == ColliderMode.SingleBox)
            {
                if (colBounds.Count == 0 && !TryComputeRendererFallbackBounds(modelRoot, out Bounds meshFallback))
                    return;

                Bounds total;
                if (colBounds.Count > 0)
                {
                    total = colBounds[0];
                    for (int i = 1; i < colBounds.Count; i++)
                        total.Encapsulate(colBounds[i]);
                }
                else
                {
                    TryComputeRendererFallbackBounds(modelRoot, out total);
                }

                DestroyCollidersImmediate(activeColliders);
                EmitBoxColliders(modelRoot, "sinterweld_col_hull", new List<Bounds> { total });
                SinterweldLog.Info(
                    $"Simplified {activeColliders.Count} collider(s) into 1 hull BoxCollider for '{ownerPartName}'."
                );
                return;
            }

            if (activeColliders.Count <= SimplifyMinColliderThreshold || colBounds.Count == 0)
                return;

            Bounds overall = colBounds[0];
            for (int i = 1; i < colBounds.Count; i++)
                overall.Encapsulate(colBounds[i]);

            float maxSpan = Mathf.Max(overall.size.x, Mathf.Max(overall.size.y, overall.size.z));
            float cellSize = Mathf.Clamp(maxSpan * 0.045f, 0.15f, 10f);
            float maxCellSize = Mathf.Max(cellSize, Mathf.Clamp(maxSpan * 0.14f, 0.5f, 28f));

            List<Bounds> outputBoxes = ClusterColliders(colBounds, cellSize);

            for (
                int pass = 0;
                pass < 4 && outputBoxes.Count > SimplifyTargetMaxBoxes && cellSize < maxCellSize;
                pass++
            )
            {
                cellSize = Mathf.Min(cellSize * 1.4f, maxCellSize);
                outputBoxes = ClusterColliders(colBounds, cellSize);
            }

            if (outputBoxes.Count == 0 || outputBoxes.Count >= activeColliders.Count)
                return;

            DestroyCollidersImmediate(activeColliders);
            EmitBoxColliders(modelRoot, "sinterweld_colliders", outputBoxes);
            SinterweldLog.Info(
                $"Simplified {activeColliders.Count} collider(s) into {outputBoxes.Count} box collider(s) for '{ownerPartName}'."
            );
        }

        private static List<Bounds> ClusterColliders(List<Bounds> colBounds, float cellSize)
        {
            float invCell = 1f / cellSize;
            float standaloneThreshold = cellSize * 2.5f;

            var mergedByCell = new Dictionary<VoxelKey, Bounds>();
            var standalone = new List<Bounds>();

            for (int i = 0; i < colBounds.Count; i++)
            {
                Bounds b = colBounds[i];
                float maxAxis = Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z));
                if (maxAxis > standaloneThreshold)
                {
                    standalone.Add(b);
                    continue;
                }

                Vector3 c = b.center;
                var key = new VoxelKey
                {
                    X = Mathf.FloorToInt(c.x * invCell),
                    Y = Mathf.FloorToInt(c.y * invCell),
                    Z = Mathf.FloorToInt(c.z * invCell),
                };

                if (mergedByCell.TryGetValue(key, out Bounds existing))
                {
                    existing.Encapsulate(b);
                    mergedByCell[key] = existing;
                }
                else
                {
                    mergedByCell[key] = b;
                }
            }

            var outputBoxes = new List<Bounds>(mergedByCell.Count + standalone.Count);
            foreach (Bounds b in mergedByCell.Values)
                outputBoxes.Add(b);
            outputBoxes.AddRange(standalone);
            return outputBoxes;
        }

        // Normalizes by bounding diagonal so cm-scaled .mu meshes under 100x parent scales are not flagged flat.
        public static bool IsValidConvexColliderMesh(Mesh mesh)
        {
            if (mesh == null || mesh.vertexCount < 4)
                return false;

            if (!mesh.isReadable)
            {
                Vector3 sz = mesh.bounds.size;
                float unscaledDiag = sz.magnitude;
                if (unscaledDiag <= 1e-7f)
                    return false;
                float minAxis = Mathf.Min(sz.x, Mathf.Min(sz.y, sz.z));
                return minAxis > unscaledDiag * 1e-4f;
            }

            Vector3[] verts = mesh.vertices;
            if (verts == null || verts.Length < 4)
                return false;

            int subCount = mesh.subMeshCount;
            var submeshTris = new int[subCount][];
            Vector3 min = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
            Vector3 max = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
            bool anyReferenced = false;

            for (int s = 0; s < subCount; s++)
            {
                int[] tris = mesh.GetTriangles(s);
                submeshTris[s] = tris;
                if (tris == null)
                    continue;
                for (int t = 0; t < tris.Length; t++)
                {
                    int idx = tris[t];
                    if (idx < 0 || idx >= verts.Length)
                        continue;
                    Vector3 v = verts[idx];
                    if (v.x < min.x) min.x = v.x;
                    if (v.y < min.y) min.y = v.y;
                    if (v.z < min.z) min.z = v.z;
                    if (v.x > max.x) max.x = v.x;
                    if (v.y > max.y) max.y = v.y;
                    if (v.z > max.z) max.z = v.z;
                    anyReferenced = true;
                }
            }

            if (!anyReferenced)
                return false;

            float diag = (max - min).magnitude;
            if (diag <= 1e-7f)
                return false;

            Vector3 center = (min + max) * 0.5f;
            float invDiag = 1f / diag;

            var used = new HashSet<int>();
            for (int s = 0; s < subCount; s++)
            {
                int[] tris = submeshTris[s];
                if (tris == null)
                    continue;
                for (int t = 0; t + 2 < tris.Length; t += 3)
                {
                    int i0 = tris[t];
                    int i1 = tris[t + 1];
                    int i2 = tris[t + 2];
                    if (
                        i0 < 0 || i0 >= verts.Length
                        || i1 < 0 || i1 >= verts.Length
                        || i2 < 0 || i2 >= verts.Length
                    )
                        continue;

                    Vector3 e1 = (verts[i1] - verts[i0]) * invDiag;
                    Vector3 e2 = (verts[i2] - verts[i0]) * invDiag;
                    Vector3 cross = Vector3.Cross(e1, e2);
                    if (cross.sqrMagnitude > 1e-12f)
                    {
                        used.Add(i0);
                        used.Add(i1);
                        used.Add(i2);
                    }
                }
            }

            if (used.Count < 4)
                return false;

            var pts = new List<Vector3>(used.Count);
            foreach (int idx in used)
                pts.Add((verts[idx] - center) * invDiag);

            Vector3 p0 = pts[0];
            Vector3 p1 = p0;
            float bestDistSq = 0f;
            for (int i = 1; i < pts.Count; i++)
            {
                float dSq = (pts[i] - p0).sqrMagnitude;
                if (dSq > bestDistSq)
                {
                    bestDistSq = dSq;
                    p1 = pts[i];
                }
            }
            if (bestDistSq <= 1e-6f)
                return false;

            Vector3 d1 = p1 - p0;
            Vector3 bestCross = Vector3.zero;
            float bestCrossSq = 0f;
            for (int i = 1; i < pts.Count; i++)
            {
                Vector3 c = Vector3.Cross(d1, pts[i] - p0);
                float cSq = c.sqrMagnitude;
                if (cSq > bestCrossSq)
                {
                    bestCrossSq = cSq;
                    bestCross = c;
                }
            }
            if (bestCrossSq <= 1e-12f)
                return false;

            Vector3 normal = bestCross.normalized;
            float maxThickness = 0f;
            for (int i = 1; i < pts.Count; i++)
            {
                float dist = Mathf.Abs(Vector3.Dot(pts[i] - p0, normal));
                if (dist > maxThickness)
                    maxThickness = dist;
            }

            return maxThickness > 1e-4f;
        }

        public static Vector3 ComputeEffectiveAxisScale(Transform target)
        {
            if (target == null)
                return Vector3.one;

            Matrix4x4 m = target.localToWorldMatrix;
            return new Vector3(
                new Vector3(m.m00, m.m10, m.m20).magnitude,
                new Vector3(m.m01, m.m11, m.m21).magnitude,
                new Vector3(m.m02, m.m12, m.m22).magnitude
            );
        }

        public static Vector3 ComputeSafeLocalBoxSize(Vector3 localSize, Vector3 effectiveAxisScale)
        {
            float sx = Mathf.Max(Mathf.Abs(effectiveAxisScale.x), 1e-4f);
            float sy = Mathf.Max(Mathf.Abs(effectiveAxisScale.y), 1e-4f);
            float sz = Mathf.Max(Mathf.Abs(effectiveAxisScale.z), 1e-4f);
            return new Vector3(
                Mathf.Max(Mathf.Abs(localSize.x), MinBoxAxisSize / sx),
                Mathf.Max(Mathf.Abs(localSize.y), MinBoxAxisSize / sy),
                Mathf.Max(Mathf.Abs(localSize.z), MinBoxAxisSize / sz)
            );
        }

        public static bool EnsureSafeConvexMeshCollider(MeshCollider mc)
        {
            if (mc == null)
                return false;

            Mesh mesh = mc.sharedMesh;
            if (IsValidConvexColliderMesh(mesh))
            {
                if (!mc.convex)
                    mc.convex = true;
                return true;
            }

            GameObject go = mc.gameObject;
            Bounds bounds = mesh != null ? mesh.bounds : default;
            Vector3 axisScale = ComputeEffectiveAxisScale(go.transform);
            Vector3 worldSize = Vector3.Scale(bounds.size, axisScale);
            UnityEngine.Object.DestroyImmediate(mc);

            if (worldSize.sqrMagnitude > 1e-6f && go.GetComponent<Collider>() == null)
            {
                BoxCollider bc = go.AddComponent<BoxCollider>();
                bc.center = bounds.center;
                bc.size = ComputeSafeLocalBoxSize(bounds.size, axisScale);
            }
            return false;
        }

        private static void DestroyCollidersImmediate(List<Collider> colliders)
        {
            for (int i = 0; i < colliders.Count; i++)
            {
                if (colliders[i] != null)
                    UnityEngine.Object.DestroyImmediate(colliders[i]);
            }
        }

        private static void EmitBoxColliders(
            Transform modelRoot,
            string holderName,
            List<Bounds> boxes
        )
        {
            var holder = new GameObject(holderName);
            holder.layer = modelRoot.gameObject.layer;
            holder.transform.SetParent(modelRoot, worldPositionStays: false);
            holder.transform.localPosition = Vector3.zero;
            holder.transform.localRotation = Quaternion.identity;
            holder.transform.localScale = Vector3.one;

            for (int i = 0; i < boxes.Count; i++)
            {
                Bounds b = boxes[i];
                BoxCollider bc = holder.AddComponent<BoxCollider>();
                bc.center = b.center;
                bc.size = new Vector3(
                    Mathf.Max(b.size.x, MinBoxAxisSize),
                    Mathf.Max(b.size.y, MinBoxAxisSize),
                    Mathf.Max(b.size.z, MinBoxAxisSize)
                );
            }
        }

        private static bool TryComputeModelSpaceBounds(
            Collider col,
            Transform modelRoot,
            out Bounds modelBounds
        )
        {
            Bounds localBounds;
            if (col is BoxCollider bc)
            {
                localBounds = new Bounds(
                    bc.center,
                    new Vector3(Mathf.Abs(bc.size.x), Mathf.Abs(bc.size.y), Mathf.Abs(bc.size.z))
                );
            }
            else if (col is SphereCollider sc)
            {
                float d = Mathf.Abs(sc.radius) * 2f;
                localBounds = new Bounds(sc.center, new Vector3(d, d, d));
            }
            else if (col is CapsuleCollider cc)
            {
                float d = Mathf.Abs(cc.radius) * 2f;
                float h = Mathf.Max(Mathf.Abs(cc.height), d);
                Vector3 sz =
                    cc.direction == 0
                        ? new Vector3(h, d, d)
                        : (cc.direction == 1 ? new Vector3(d, h, d) : new Vector3(d, d, h));
                localBounds = new Bounds(cc.center, sz);
            }
            else if (col is MeshCollider mc && mc.sharedMesh != null)
            {
                localBounds = mc.sharedMesh.bounds;
            }
            else
            {
                modelBounds = default;
                return false;
            }

            if (localBounds.size.sqrMagnitude < 1e-14f)
            {
                modelBounds = default;
                return false;
            }

            Matrix4x4 mtx = ComputeRelativeMatrix(col.transform, modelRoot);
            modelBounds = TransformBounds(localBounds, mtx);
            return modelBounds.size.sqrMagnitude >= 1e-10f;
        }

        private static bool TryComputeRendererFallbackBounds(Transform modelRoot, out Bounds total)
        {
            total = default;
            bool hasAny = false;
            MeshFilter[] filters = modelRoot.GetComponentsInChildren<MeshFilter>(includeInactive: true);
            for (int i = 0; i < filters.Length; i++)
            {
                MeshFilter mf = filters[i];
                if (mf == null || mf.sharedMesh == null)
                    continue;
                Bounds b = TransformBounds(mf.sharedMesh.bounds, ComputeRelativeMatrix(mf.transform, modelRoot));
                if (!hasAny)
                {
                    total = b;
                    hasAny = true;
                }
                else
                {
                    total.Encapsulate(b);
                }
            }
            return hasAny;
        }

        private static Bounds TransformBounds(Bounds local, Matrix4x4 mtx)
        {
            Vector3 c = local.center;
            Vector3 e = local.extents;
            Vector3 min = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
            Vector3 max = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);

            for (int sx = -1; sx <= 1; sx += 2)
            {
                for (int sy = -1; sy <= 1; sy += 2)
                {
                    for (int sz = -1; sz <= 1; sz += 2)
                    {
                        Vector3 p = mtx.MultiplyPoint3x4(new Vector3(c.x + sx * e.x, c.y + sy * e.y, c.z + sz * e.z));
                        if (p.x < min.x) min.x = p.x;
                        if (p.y < min.y) min.y = p.y;
                        if (p.z < min.z) min.z = p.z;
                        if (p.x > max.x) max.x = p.x;
                        if (p.y > max.y) max.y = p.y;
                        if (p.z > max.z) max.z = p.z;
                    }
                }
            }

            var result = new Bounds();
            result.SetMinMax(min, max);
            return result;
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

        private static void EnsureLayers()
        {
            if (_layersInitialized)
                return;
            _partTriggersLayer = LayerMask.NameToLayer("Part Triggers");
            _wheelCollidersLayer = LayerMask.NameToLayer("WheelColliders");
            _layersInitialized = true;
        }

        private static void DestroyInactiveAndIconOnly(Transform root)
        {
            var toDestroy = new List<GameObject>();
            CollectToDestroyRecursive(root, isRoot: true, toDestroy);

            for (int i = 0; i < toDestroy.Count; i++)
            {
                if (toDestroy[i] != null)
                    UnityEngine.Object.DestroyImmediate(toDestroy[i]);
            }
        }

        private static void CollectToDestroyRecursive(
            Transform current,
            bool isRoot,
            List<GameObject> toDestroy
        )
        {
            if (!isRoot)
            {
                GameObject go = current.gameObject;
                if (
                    !go.activeSelf
                    || go.CompareTag("Icon_Only")
                    || go.CompareTag("Airlock")
                    || go.CompareTag("Ladder")
                    || (_partTriggersLayer >= 0 && go.layer == _partTriggersLayer)
                    || (_wheelCollidersLayer >= 0 && go.layer == _wheelCollidersLayer)
                )
                {
                    toDestroy.Add(go);
                    return;
                }
            }

            for (int i = 0; i < current.childCount; i++)
                CollectToDestroyRecursive(current.GetChild(i), isRoot: false, toDestroy);
        }

        // KSP EditorLogic moves held cursor assemblies onto TransparentFX (1) or Ignore Raycast (2).
        // Normalize those transient layers back to Default (0) so welded meshes never get stuck off Layer 0.
        internal static int SanitizeVisualLayer(int layer)
        {
            if (layer <= 2 || layer > 31)
                return 0;
            return layer;
        }

        internal static void UnscaleBakedBoneMesh(Mesh baked, Vector3 lossy)
        {
            if (
                baked == null
                || (
                    Mathf.Abs(lossy.x - 1f) <= 1e-4f
                    && Mathf.Abs(lossy.y - 1f) <= 1e-4f
                    && Mathf.Abs(lossy.z - 1f) <= 1e-4f
                )
            )
            {
                return;
            }

            Vector3 inv = new Vector3(
                Mathf.Abs(lossy.x) > 1e-6f ? 1f / lossy.x : 1f,
                Mathf.Abs(lossy.y) > 1e-6f ? 1f / lossy.y : 1f,
                Mathf.Abs(lossy.z) > 1e-6f ? 1f / lossy.z : 1f
            );

            Vector3[] verts = baked.vertices;
            for (int v = 0; v < verts.Length; v++)
                verts[v] = Vector3.Scale(verts[v], inv);
            baked.vertices = verts;

            // Inverse-transpose of scaling by (1/sx, 1/sy, 1/sz) is scaling normals by (sx, sy, sz).
            Vector3[] normals = baked.normals;
            if (normals != null && normals.Length == verts.Length)
            {
                for (int v = 0; v < normals.Length; v++)
                {
                    Vector3 n = Vector3.Scale(normals[v], lossy);
                    normals[v] = n.sqrMagnitude > 1e-12f ? n.normalized : Vector3.up;
                }
                baked.normals = normals;
            }

            // Tangents are contravariant and transform by the same forward scale (1/sx, 1/sy, 1/sz) as vertices.
            Vector4[] tangents = baked.tangents;
            if (tangents != null && tangents.Length == verts.Length)
            {
                bool mirroredInv = (inv.x * inv.y * inv.z) < 0f;
                for (int v = 0; v < tangents.Length; v++)
                {
                    Vector4 tg = tangents[v];
                    Vector3 dir = Vector3.Scale(new Vector3(tg.x, tg.y, tg.z), inv);
                    if (dir.sqrMagnitude > 1e-12f)
                        dir.Normalize();
                    tangents[v] = new Vector4(dir.x, dir.y, dir.z, mirroredInv ? -tg.w : tg.w);
                }
                baked.tangents = tangents;
            }

            baked.RecalculateBounds();
        }

        internal static void EnsureBakedMeshShadingVectors(Mesh baked)
        {
            if (baked == null || baked.vertexCount == 0)
                return;

            int vc = baked.vertexCount;
            Vector3[] normals = baked.normals;
            if (normals == null || normals.Length != vc)
                baked.RecalculateNormals();

            Vector4[] tangents = baked.tangents;
            Vector2[] uv0 = baked.uv;
            if ((tangents == null || tangents.Length != vc) && uv0 != null && uv0.Length == vc)
                baked.RecalculateTangents();
        }

        internal static bool UsesBoneSkinning(SkinnedMeshRenderer smr)
        {
            if (smr == null || smr.sharedMesh == null)
                return false;

            Transform[] bones = smr.bones;
            if (bones == null || bones.Length == 0)
                return false;

            Matrix4x4[] bindposes = smr.sharedMesh.bindposes;
            return bindposes != null && bindposes.Length > 0;
        }

        private static void BakeSkinnedMeshes(
            Transform root,
            string ownerPartName,
            Dictionary<Renderer, LitColorPair> litRenderers
        )
        {
            SkinnedMeshRenderer[] skinned = root.GetComponentsInChildren<SkinnedMeshRenderer>(includeInactive: true);
            for (int i = 0; i < skinned.Length; i++)
            {
                SkinnedMeshRenderer smr = skinned[i];
                if (smr == null || !smr.gameObject.activeSelf)
                    continue;

                if (!smr.enabled)
                {
                    litRenderers?.Remove(smr);
                    UnityEngine.Object.DestroyImmediate(smr);
                    continue;
                }

                LitColorPair litPair = default;
                bool wasLit = litRenderers != null && litRenderers.TryGetValue(smr, out litPair);
                if (wasLit)
                    litRenderers.Remove(smr);

                bool hasBones = UsesBoneSkinning(smr);
                var baked = new Mesh { name = smr.name + "_Baked" };
                smr.BakeMesh(baked);

                // Bone-rigged BakeMesh bakes world bone lossyScale into vertices; pure blendshape meshes do not.
                if (hasBones)
                    UnscaleBakedBoneMesh(baked, smr.transform.lossyScale);
                EnsureBakedMeshShadingVectors(baked);

                Material[] mats = smr.sharedMaterials;
                UnityEngine.Rendering.ShadowCastingMode castShadows = smr.shadowCastingMode;
                bool receiveShadows = smr.receiveShadows;
                GameObject go = smr.gameObject;

                UnityEngine.Object.DestroyImmediate(smr);

                MeshFilter mf = go.GetComponent<MeshFilter>() ?? go.AddComponent<MeshFilter>();
                mf.sharedMesh = baked;

                MeshRenderer mr = go.GetComponent<MeshRenderer>() ?? go.AddComponent<MeshRenderer>();
                mr.sharedMaterials = mats;
                mr.shadowCastingMode = castShadows;
                mr.receiveShadows = receiveShadows;
                if (wasLit)
                    litRenderers[mr] = litPair;

                SinterweldRegistry.RegisterOwnedMesh(ownerPartName, baked);
            }
        }

        private static int StripNonStructuralComponents(Transform root)
        {
            int replacedCoplanar = 0;
            var components = root.GetComponentsInChildren<Component>(includeInactive: true);
            for (int i = 0; i < components.Length; i++)
            {
                Component c = components[i];
                if (c == null || c is Transform)
                    continue;

                if (c is MeshFilter)
                    continue;

                if (c is MeshRenderer mr)
                {
                    if (!mr.enabled)
                    {
                        MeshFilter mf = mr.GetComponent<MeshFilter>();
                        UnityEngine.Object.DestroyImmediate(mr);
                        if (mf != null)
                            UnityEngine.Object.DestroyImmediate(mf);
                    }
                    continue;
                }

                if (c is Collider col)
                {
                    if (!col.enabled || col.isTrigger || col is WheelCollider)
                    {
                        UnityEngine.Object.DestroyImmediate(col);
                        continue;
                    }

                    // Degenerate convex MeshColliders fail QuickHull and make CheckGroundCollision teleport landed craft.
                    if (col is MeshCollider mc && !EnsureSafeConvexMeshCollider(mc))
                        replacedCoplanar++;

                    continue;
                }

                UnityEngine.Object.DestroyImmediate(c);
            }
            return replacedCoplanar;
        }
    }
}
