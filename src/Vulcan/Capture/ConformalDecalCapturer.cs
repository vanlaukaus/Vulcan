using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;
using Vulcan.Core;

namespace Vulcan.Capture
{
    internal static class ConformalDecalCapturer
    {
        private const BindingFlags AnyInstance =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        private const BindingFlags AnyStatic =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

        // Small margin around projector [0,1]x[0,1]x[-1,1] so boundary triangles are not culled.
        private const float UvMinMargin = -0.05f;
        private const float UvMaxMargin = 1.05f;
        private const float DepthMargin = 1.5f;

        private static Type _decalBaseType;
        private static FieldInfo _isAttachedField;
        private static FieldInfo _decalMaterialField;
        private static FieldInfo _orthoMatrixField;
        private static FieldInfo _projectorTransformField;
        private static FieldInfo _useBaseNormalField;
        private static FieldInfo _targetsField;

        private static bool _shaderIdsResolved;
        private static int _projectionMatrixId;
        private static int _decalNormalId;
        private static int _decalTangentId;

        private static Type _targetType;
        private static FieldInfo _targetTransformField;
        private static FieldInfo _targetRendererField;
        private static FieldInfo _targetMeshField;
        private static FieldInfo _projectionEnabledField;
        private static FieldInfo _decalMpbField;

        private static bool _blankNormalResolved;
        private static FieldInfo _blankNormalField;

        public static bool TryCaptureAttachedDecal(
            Part part,
            HashSet<Part> weldPartSet,
            Vector3 weldOriginWorldPos,
            Quaternion invWeldRot,
            List<Mesh> vmeshList,
            TextureLookupCache texCache,
            RuntimeTextureStore.CaptureSession runtimeTexSession,
            SortedSet<string> modDependencies,
            List<DecalSourceDef> outDecals
        )
        {
            PartModule decalMod = FindConformalDecalModule(part, out Type baseDecalType);
            if (decalMod == null)
                return false;

            try
            {
                EnsureDecalReflection(baseDecalType);
                if (_isAttachedField == null)
                    return false;

                bool isAttached = _isAttachedField.GetValue(decalMod) is bool b && b;
                if (!isAttached)
                    return false;

                Material decalMat = _decalMaterialField?.GetValue(decalMod) as Material;
                Transform projector = _projectorTransformField?.GetValue(decalMod) as Transform;
                Matrix4x4 orthoMatrix =
                    _orthoMatrixField?.GetValue(decalMod) is Matrix4x4 om ? om : DefaultOrthoMatrix();
                bool useBaseNormal = _useBaseNormalField?.GetValue(decalMod) is bool bn && bn;
                IEnumerable targets = _targetsField?.GetValue(decalMod) as IEnumerable;

                if (decalMat == null || decalMat.shader == null || projector == null || targets == null)
                    return true;

                Texture2D blankNormal = GetBlankNormal(baseDecalType.Assembly);
                string partName = part.partInfo?.name ?? part.name;
                int capturedTargets = 0;

                foreach (object targetObj in targets)
                {
                    if (targetObj == null)
                        continue;

                    EnsureTargetReflection(targetObj.GetType());
                    if (!(_projectionEnabledField?.GetValue(targetObj) is bool enabled) || !enabled)
                        continue;

                    Transform targetTransform = _targetTransformField?.GetValue(targetObj) as Transform;
                    Renderer targetRenderer = _targetRendererField?.GetValue(targetObj) as Renderer;
                    Mesh targetMesh = _targetMeshField?.GetValue(targetObj) as Mesh;

                    if (
                        targetTransform == null
                        || targetRenderer == null
                        || targetMesh == null
                        || !targetRenderer.enabled
                        || !targetTransform.gameObject.activeInHierarchy
                    )
                    {
                        continue;
                    }

                    Part targetPart = targetTransform.GetComponentInParent<Part>();
                    if (targetPart != null && weldPartSet != null && !weldPartSet.Contains(targetPart))
                        continue;

                    if (!targetMesh.isReadable)
                    {
                        VulcanLog.Warn(
                            $"ConformalDecal '{partName}' target mesh '{targetMesh.name}' is not readable; skipping target."
                        );
                        continue;
                    }

                    // Prefer ProjectionTarget's live _decalMPB for WYSIWYG parity when tools like
                    // PreciseEditor or ProceduralParts move transforms without firing PartOffsetting.
                    Matrix4x4 projectionMatrix;
                    Vector4 decalNormal;
                    Vector4 decalTangent;
                    if (
                        !TryReadProjectionFromMpb(targetObj, out projectionMatrix, out decalNormal, out decalTangent)
                        || decalNormal.sqrMagnitude <= 1e-12f
                        || decalTangent.sqrMagnitude <= 1e-12f
                    )
                    {
                        Matrix4x4 projectorToTarget = targetTransform.worldToLocalMatrix * projector.localToWorldMatrix;
                        if (!IsValidProjectionMatrix(projectionMatrix))
                            projectionMatrix = orthoMatrix * projectorToTarget.inverse;

                        if (decalNormal.sqrMagnitude <= 1e-12f)
                        {
                            Vector3 normalVec = projectorToTarget.MultiplyVector(Vector3.back);
                            if (normalVec.sqrMagnitude > 1e-12f)
                                normalVec.Normalize();
                            else
                                normalVec = Vector3.back;
                            decalNormal = new Vector4(normalVec.x, normalVec.y, normalVec.z, 0f);
                        }

                        if (decalTangent.sqrMagnitude <= 1e-12f)
                        {
                            Vector3 tangentVec = projectorToTarget.MultiplyVector(Vector3.right);
                            if (tangentVec.sqrMagnitude > 1e-12f)
                                tangentVec.Normalize();
                            else
                                tangentVec = Vector3.right;
                            decalTangent = new Vector4(tangentVec.x, tangentVec.y, tangentVec.z, 0f);
                        }
                    }

                    Mesh culledMesh = ExtractDecalSubmesh(
                        targetMesh,
                        projectionMatrix,
                        $"{partName}_decal_{outDecals.Count}"
                    );
                    if (culledMesh == null)
                        continue;

                    MaterialOverrideDef matDef = LiveDiffCapturer.CaptureFullMaterial(
                        decalMat,
                        slot: 0,
                        texCache,
                        runtimeTexSession,
                        modDependencies
                    );
                    if (matDef == null)
                    {
                        UnityEngine.Object.Destroy(culledMesh);
                        continue;
                    }

                    ApplyBaseBumpOverride(
                        matDef,
                        targetRenderer,
                        useBaseNormal,
                        blankNormal,
                        texCache,
                        runtimeTexSession,
                        modDependencies
                    );

                    int meshIdx = vmeshList.Count;
                    vmeshList.Add(culledMesh);

                    outDecals.Add(
                        new DecalSourceDef
                        {
                            PartName = partName,
                            MeshIndex = meshIdx,
                            LocalPosition = invWeldRot * (targetTransform.position - weldOriginWorldPos),
                            LocalRotation = invWeldRot * targetTransform.rotation,
                            LocalScale = targetTransform.lossyScale,
                            Layer = 0,
                            RenderQueue = decalMat.renderQueue,
                            ProjectionMatrix = projectionMatrix,
                            DecalNormal = decalNormal,
                            DecalTangent = decalTangent,
                            Material = matDef,
                        }
                    );
                    capturedTargets++;
                }

                if (capturedTargets > 0)
                    modDependencies.Add("ConformalDecals");

                VulcanLog.Trace(
                    $"ConformalDecalCapturer('{partName}'): captured {capturedTargets} projection target(s)."
                );
                return true;
            }
            catch (Exception ex)
            {
                VulcanLog.Exception($"Failed to capture ConformalDecal '{part?.partInfo?.name ?? part?.name}'", ex);
                return false;
            }
        }

        internal static Mesh ExtractDecalSubmesh(
            Mesh sourceMesh,
            Matrix4x4 projectionMatrix,
            string meshName
        )
        {
            if (sourceMesh == null || !sourceMesh.isReadable || sourceMesh.vertexCount == 0)
                return null;

            Vector3[] srcVerts = sourceMesh.vertices;
            int vc = srcVerts.Length;
            if (vc == 0)
                return null;

            var projected = new Vector3[vc];
            for (int i = 0; i < vc; i++)
                projected[i] = projectionMatrix.MultiplyPoint3x4(srcVerts[i]);

            var keptTris = new List<int>();
            int subCount = sourceMesh.subMeshCount;
            for (int s = 0; s < subCount; s++)
            {
                int[] tris = sourceMesh.GetTriangles(s);
                if (tris == null || tris.Length < 3)
                    continue;

                for (int t = 0; t + 2 < tris.Length; t += 3)
                {
                    int i0 = tris[t];
                    int i1 = tris[t + 1];
                    int i2 = tris[t + 2];
                    if (i0 < 0 || i0 >= vc || i1 < 0 || i1 >= vc || i2 < 0 || i2 >= vc)
                        continue;

                    if (!TriangleOverlapsProjector(projected[i0], projected[i1], projected[i2]))
                        continue;

                    keptTris.Add(i0);
                    keptTris.Add(i1);
                    keptTris.Add(i2);
                }
            }

            if (keptTris.Count < 3)
                return null;

            Vector3[] srcNormals = sourceMesh.normals;
            Vector4[] srcTangents = sourceMesh.tangents;
            Vector2[] srcUv0 = sourceMesh.uv;
            Vector2[] srcUv2 = sourceMesh.uv2;
            Color32[] srcColors = sourceMesh.colors32;

            bool hasNormals = srcNormals != null && srcNormals.Length == vc;
            bool hasTangents = srcTangents != null && srcTangents.Length == vc;
            bool hasUv0 = srcUv0 != null && srcUv0.Length == vc;
            bool hasUv2 = srcUv2 != null && srcUv2.Length == vc;
            bool hasColors = srcColors != null && srcColors.Length == vc;

            var remap = new int[vc];
            for (int i = 0; i < vc; i++)
                remap[i] = -1;

            var outVerts = new List<Vector3>();
            var outNormals = hasNormals ? new List<Vector3>() : null;
            var outTangents = hasTangents ? new List<Vector4>() : null;
            var outUv0 = hasUv0 ? new List<Vector2>() : null;
            var outUv2 = hasUv2 ? new List<Vector2>() : null;
            var outColors = hasColors ? new List<Color32>() : null;
            var outTris = new int[keptTris.Count];

            for (int t = 0; t < keptTris.Count; t++)
            {
                int orig = keptTris[t];
                int mapped = remap[orig];
                if (mapped < 0)
                {
                    mapped = outVerts.Count;
                    remap[orig] = mapped;
                    outVerts.Add(srcVerts[orig]);
                    if (hasNormals)
                        outNormals.Add(srcNormals[orig]);
                    if (hasTangents)
                        outTangents.Add(srcTangents[orig]);
                    if (hasUv0)
                        outUv0.Add(srcUv0[orig]);
                    if (hasUv2)
                        outUv2.Add(srcUv2[orig]);
                    if (hasColors)
                        outColors.Add(srcColors[orig]);
                }
                outTris[t] = mapped;
            }

            var culled = new Mesh
            {
                name = meshName,
                indexFormat = outVerts.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16,
            };
            culled.SetVertices(outVerts);
            if (hasNormals)
                culled.SetNormals(outNormals);
            if (hasTangents)
                culled.SetTangents(outTangents);
            if (hasUv0)
                culled.SetUVs(0, outUv0);
            if (hasUv2)
                culled.SetUVs(1, outUv2);
            if (hasColors)
                culled.SetColors(outColors);
            culled.SetTriangles(outTris, 0, calculateBounds: true);

            return culled;
        }

        internal static bool TriangleOverlapsProjector(Vector3 p0, Vector3 p1, Vector3 p2)
        {
            float minX = Mathf.Min(p0.x, Mathf.Min(p1.x, p2.x));
            float maxX = Mathf.Max(p0.x, Mathf.Max(p1.x, p2.x));
            if (maxX < UvMinMargin || minX > UvMaxMargin)
                return false;

            float minY = Mathf.Min(p0.y, Mathf.Min(p1.y, p2.y));
            float maxY = Mathf.Max(p0.y, Mathf.Max(p1.y, p2.y));
            if (maxY < UvMinMargin || minY > UvMaxMargin)
                return false;

            float minZ = Mathf.Min(p0.z, Mathf.Min(p1.z, p2.z));
            float maxZ = Mathf.Max(p0.z, Mathf.Max(p1.z, p2.z));
            if (maxZ < -DepthMargin || minZ > DepthMargin)
                return false;

            return true;
        }

        private static void ApplyBaseBumpOverride(
            MaterialOverrideDef matDef,
            Renderer targetRenderer,
            bool useBaseNormal,
            Texture2D blankNormal,
            TextureLookupCache texCache,
            RuntimeTextureStore.CaptureSession runtimeTexSession,
            SortedSet<string> modDependencies
        )
        {
            Texture baseBump = null;
            Vector2 bumpScale = Vector2.one;
            Vector2 bumpOffset = Vector2.zero;

            if (useBaseNormal && targetRenderer != null)
            {
                Material targetMat = targetRenderer.sharedMaterial;
                if (targetMat != null && targetMat.HasProperty("_BumpMap"))
                {
                    baseBump = targetMat.GetTexture("_BumpMap");
                    if (baseBump != null)
                    {
                        bumpScale = targetMat.GetTextureScale("_BumpMap");
                        bumpOffset = targetMat.GetTextureOffset("_BumpMap");
                    }
                }
            }

            if (baseBump == null)
                baseBump = blankNormal;

            if (baseBump == null)
                return;

            string resolvedUrl = null;
            bool isNormal = false;

            if (texCache.TryResolve(baseBump, out string dbUrl, out bool dbNormal))
            {
                resolvedUrl = dbUrl;
                isNormal = dbNormal;
                string mod = VulcanNaming.NormalizeModId(VulcanNaming.TopLevelDir(dbUrl));
                if (!string.IsNullOrEmpty(mod))
                    modDependencies.Add(mod);
            }
            else if (
                runtimeTexSession != null
                && runtimeTexSession.TryCapture(baseBump, isLinear: true, out string rtUrl)
            )
            {
                resolvedUrl = rtUrl;
                isNormal = false;
            }

            if (resolvedUrl == null)
                return;

            bool hasScaleOffset =
                (bumpScale - Vector2.one).sqrMagnitude > 1e-8f
                || bumpOffset.sqrMagnitude > 1e-8f;

            var bumpDef = new TextureOverrideDef
            {
                Property = "_BumpMap",
                Url = resolvedUrl,
                IsNormalMap = isNormal,
                HasScaleOffset = hasScaleOffset,
                Scale = bumpScale,
                Offset = bumpOffset,
            };

            for (int i = 0; i < matDef.Textures.Count; i++)
            {
                if (string.Equals(matDef.Textures[i].Property, "_BumpMap", StringComparison.Ordinal))
                {
                    matDef.Textures[i] = bumpDef;
                    return;
                }
            }
            matDef.Textures.Add(bumpDef);
        }

        private static PartModule FindConformalDecalModule(Part part, out Type baseDecalType)
        {
            baseDecalType = null;
            if (part?.Modules == null)
                return null;

            for (int i = 0; i < part.Modules.Count; i++)
            {
                PartModule mod = part.Modules[i];
                if (mod == null)
                    continue;

                Type cur = mod.GetType();
                while (cur != null && cur != typeof(PartModule))
                {
                    if (
                        string.Equals(cur.Name, "ModuleConformalDecal", StringComparison.Ordinal)
                        || string.Equals(cur.FullName, "ConformalDecals.ModuleConformalDecal", StringComparison.Ordinal)
                    )
                    {
                        baseDecalType = cur;
                        return mod;
                    }
                    cur = cur.BaseType;
                }
            }

            return null;
        }

        private static void EnsureDecalReflection(Type baseDecalType)
        {
            if (_decalBaseType == baseDecalType)
                return;

            _decalBaseType = baseDecalType;
            _isAttachedField = baseDecalType.GetField("_isAttached", AnyInstance);
            _decalMaterialField = baseDecalType.GetField("_decalMaterial", AnyInstance);
            _orthoMatrixField = baseDecalType.GetField("_orthoMatrix", AnyInstance);
            _projectorTransformField = baseDecalType.GetField("decalProjectorTransform", AnyInstance);
            _useBaseNormalField = baseDecalType.GetField("useBaseNormal", AnyInstance);
            _targetsField = baseDecalType.GetField("_targets", AnyInstance);
        }

        private static void EnsureTargetReflection(Type targetType)
        {
            if (_targetType == targetType)
                return;

            _targetType = targetType;
            _targetTransformField = targetType.GetField("target", AnyInstance);
            _targetRendererField = targetType.GetField("_targetRenderer", AnyInstance);
            _targetMeshField = targetType.GetField("_targetMesh", AnyInstance);
            _projectionEnabledField = targetType.GetField("_projectionEnabled", AnyInstance);
            _decalMpbField = targetType.GetField("_decalMPB", AnyInstance);
        }

        private static bool TryReadProjectionFromMpb(
            object targetObj,
            out Matrix4x4 projectionMatrix,
            out Vector4 decalNormal,
            out Vector4 decalTangent
        )
        {
            projectionMatrix = default;
            decalNormal = Vector4.zero;
            decalTangent = Vector4.zero;

            MaterialPropertyBlock mpb = _decalMpbField?.GetValue(targetObj) as MaterialPropertyBlock;
            if (mpb == null)
                return false;

            if (!_shaderIdsResolved)
            {
                _projectionMatrixId = Shader.PropertyToID("_ProjectionMatrix");
                _decalNormalId = Shader.PropertyToID("_DecalNormal");
                _decalTangentId = Shader.PropertyToID("_DecalTangent");
                _shaderIdsResolved = true;
            }

            Matrix4x4 m = mpb.GetMatrix(_projectionMatrixId);
            if (!IsValidProjectionMatrix(m))
                return false;

            projectionMatrix = m;
            decalNormal = mpb.GetVector(_decalNormalId);
            decalTangent = mpb.GetVector(_decalTangentId);
            return true;
        }

        internal static bool IsValidProjectionMatrix(Matrix4x4 m)
        {
            bool anyNonZero = false;
            for (int i = 0; i < 16; i++)
            {
                float v = m[i];
                if (float.IsNaN(v) || float.IsInfinity(v))
                    return false;
                if (Mathf.Abs(v) > 1e-12f)
                    anyNonZero = true;
            }
            return anyNonZero;
        }

        private static Texture2D GetBlankNormal(Assembly cdAssembly)
        {
            if (!_blankNormalResolved)
            {
                _blankNormalResolved = true;
                Type cfgType = cdAssembly?.GetType("ConformalDecals.DecalConfig");
                _blankNormalField = cfgType?.GetField("_blankNormal", AnyStatic);
            }

            return _blankNormalField?.GetValue(null) as Texture2D;
        }

        private static Matrix4x4 DefaultOrthoMatrix()
        {
            Matrix4x4 m = Matrix4x4.identity;
            m[0, 3] = 0.5f;
            m[1, 3] = 0.5f;
            return m;
        }
    }
}
