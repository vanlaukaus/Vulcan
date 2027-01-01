using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Sinterweld.Core;
using Sinterweld.Rebuild;

namespace Sinterweld.Capture
{
    internal sealed class CaptureBundle
    {
        public readonly List<WeldSourceDef> Sources = new List<WeldSourceDef>();
        public readonly List<ProceduralSourceDef> ProceduralSources = new List<ProceduralSourceDef>();
        public readonly List<DecalSourceDef> DecalSources = new List<DecalSourceDef>();
        public readonly List<Mesh> ProceduralMeshes = new List<Mesh>();
        public readonly SortedSet<string> ModDependencies = new SortedSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Sinterweld",
            "Squad",
        };
        public bool HasCabinLights;
        public bool InitialCabinLightsOn;
    }

    internal static class LiveDiffCapturer
    {
        private const float PosEpsilonSq = 1e-8f;
        private const float ScaleEpsilonSq = 1e-8f;
        private const float RotDotThreshold = 0.999999f;
        private const float FloatEpsilon = 1e-4f;
        private const float ColorEpsilon = 1e-3f;

        // Transient KSP properties (hover highlight, ghosting, thermal overlay).
        private static readonly HashSet<string> TransientShaderProperties =
            new HashSet<string>(StringComparer.Ordinal)
            {
                "_RimColor",
                "_RimFalloff",
                "_TemperatureColor",
                "_BurnColor",
                "_UnderwaterFogFactor",
                "_Opacity",
                "_MinX",
                "_MaxX",
                "_MinY",
                "_MaxY",
            };

        private struct ColorChangerInfo
        {
            public bool IsCabinLight;
            public bool AnimState;
            public Color OnColor;
            public Color OffColor;
            public Color LiveColor;
        }

        public static CaptureBundle CaptureAll(
            List<Part> parts,
            Vector3 weldOriginWorldPos,
            Quaternion weldOriginWorldRot,
            WeldOptions options,
            RuntimeTextureStore.CaptureSession runtimeTexSession
        )
        {
            var bundle = new CaptureBundle();
            var texCache = new TextureLookupCache();
            var meshIndexMap = new Dictionary<Mesh, int>();
            var partSet = new HashSet<Part>(parts);
            Quaternion invWeldRot = Quaternion.Inverse(weldOriginWorldRot);

            foreach (Part part in parts)
            {
                string pName = part?.partInfo?.name ?? part?.name ?? "<null>";
                SinterweldLog.Trace($"CaptureAll: part '{pName}'");
                ConfigNode existingWeldNode = FindExistingWeldModuleNode(part);
                if (existingWeldNode != null)
                {
                    SinterweldLog.Trace($"CaptureAll: FlattenNestedWeld '{pName}'");
                    FlattenNestedWeld(
                        part,
                        existingWeldNode,
                        weldOriginWorldPos,
                        invWeldRot,
                        options,
                        runtimeTexSession,
                        bundle
                    );
                    continue;
                }

                if (
                    ConformalDecalCapturer.TryCaptureAttachedDecal(
                        part,
                        partSet,
                        weldOriginWorldPos,
                        invWeldRot,
                        bundle.ProceduralMeshes,
                        texCache,
                        runtimeTexSession,
                        bundle.ModDependencies,
                        bundle.DecalSources
                    )
                )
                {
                    continue;
                }

                if (WeldValidator.IsSupportedProceduralPart(part) || HasRuntimeModifiedHierarchy(part))
                {
                    SinterweldLog.Trace($"CaptureAll: CaptureProceduralPart '{pName}'");
                    ProceduralSourceDef procDef = ProceduralMeshCapturer.CaptureProceduralPart(
                        part,
                        weldOriginWorldPos,
                        invWeldRot,
                        bundle.ProceduralMeshes,
                        meshIndexMap,
                        texCache,
                        runtimeTexSession,
                        bundle.ModDependencies
                    );
                    if (procDef != null)
                        bundle.ProceduralSources.Add(procDef);
                    continue;
                }

                WeldSourceDef def = CaptureSinglePart(
                    part,
                    weldOriginWorldPos,
                    invWeldRot,
                    options,
                    texCache,
                    runtimeTexSession,
                    bundle
                );
                if (def != null)
                    bundle.Sources.Add(def);
            }

            return bundle;
        }

        private static int _partTriggersLayer = -1;
        private static int _wheelCollidersLayer = -1;
        private static bool _layersInitialized;

        private static void EnsureLayers()
        {
            if (_layersInitialized)
                return;
            _partTriggersLayer = LayerMask.NameToLayer("Part Triggers");
            _wheelCollidersLayer = LayerMask.NameToLayer("WheelColliders");
            _layersInitialized = true;
        }

        private static bool HasRuntimeModifiedHierarchy(Part part)
        {
            Transform liveModel = part?.transform?.Find("model");
            Transform prefabModel = part?.partInfo?.partPrefab?.transform?.Find("model");
            if (liveModel == null || prefabModel == null)
                return false;

            EnsureLayers();
            return HasRuntimeModifiedHierarchyRecursive(liveModel, prefabModel, isModelRoot: true);
        }

        private static bool HasRuntimeModifiedHierarchyRecursive(
            Transform live,
            Transform prefab,
            bool isModelRoot
        )
        {
            if (!isModelRoot && !live.gameObject.activeSelf)
                return false;

            MeshRenderer liveMr = live.GetComponent<MeshRenderer>();
            MeshRenderer prefabMr = prefab.GetComponent<MeshRenderer>();
            if (liveMr != null && liveMr.enabled)
            {
                Mesh liveMesh = live.GetComponent<MeshFilter>()?.sharedMesh;
                Material[] liveMats = liveMr.sharedMaterials;

                if (liveMesh != null && liveMesh.isReadable && liveMesh.vertexCount > 0)
                {
                    if (prefabMr == null)
                    {
                        if (HasNonFxMaterial(liveMats))
                            return true;
                    }
                    else
                    {
                        Mesh prefabMesh = prefab.GetComponent<MeshFilter>()?.sharedMesh;
                        Material[] prefabMats = prefabMr.sharedMaterials;

                        if (
                            prefabMesh == null
                            || liveMesh.subMeshCount != prefabMesh.subMeshCount
                            || liveMesh.vertexCount != prefabMesh.vertexCount
                            || (
                                liveMesh.subMeshCount > 0
                                && prefabMesh.subMeshCount > 0
                                && liveMesh.GetIndexCount(0) != prefabMesh.GetIndexCount(0)
                            )
                        )
                            return true;
                        if (liveMats != null && prefabMats != null && liveMats.Length != prefabMats.Length)
                            return true;
                    }
                }
            }

            var liveByName = new Dictionary<string, List<Transform>>(StringComparer.Ordinal);
            for (int i = 0; i < live.childCount; i++)
            {
                Transform lc = live.GetChild(i);
                if (!liveByName.TryGetValue(lc.name, out List<Transform> bucket))
                {
                    bucket = new List<Transform>();
                    liveByName[lc.name] = bucket;
                }
                bucket.Add(lc);
            }

            var matchedLive = new HashSet<Transform>();
            var seen = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < prefab.childCount; i++)
            {
                Transform pc = prefab.GetChild(i);
                seen.TryGetValue(pc.name, out int occ);
                seen[pc.name] = occ + 1;

                Transform matched = null;
                if (liveByName.TryGetValue(pc.name, out List<Transform> bucket) && occ < bucket.Count)
                    matched = bucket[occ];
                else if (i < live.childCount && live.GetChild(i).name == pc.name)
                    matched = live.GetChild(i);

                if (matched != null)
                {
                    matchedLive.Add(matched);
                    if (HasRuntimeModifiedHierarchyRecursive(matched, pc, isModelRoot: false))
                        return true;
                }
            }

            // Detect runtime-instantiated submodels (e.g. SSTUModularPart swapped adapters/cores)
            // that have no counterpart on the source prefab.
            for (int i = 0; i < live.childCount; i++)
            {
                Transform lc = live.GetChild(i);
                if (!matchedLive.Contains(lc) && HasNonFxVisualRendererRecursive(lc))
                    return true;
            }

            return false;
        }

        private static bool HasNonFxVisualRendererRecursive(Transform t)
        {
            if (t == null || t.GetComponent<Part>() != null)
                return false;

            GameObject go = t.gameObject;
            if (
                !go.activeSelf
                || go.CompareTag("Icon_Only")
                || go.CompareTag("Airlock")
                || go.CompareTag("Ladder")
                || (_partTriggersLayer >= 0 && go.layer == _partTriggersLayer)
                || (_wheelCollidersLayer >= 0 && go.layer == _wheelCollidersLayer)
            )
            {
                return false;
            }

            MeshRenderer mr = t.GetComponent<MeshRenderer>();
            if (mr != null && mr.enabled)
            {
                Mesh mesh = t.GetComponent<MeshFilter>()?.sharedMesh;
                if (mesh != null && mesh.isReadable && mesh.vertexCount > 0 && HasNonFxMaterial(mr.sharedMaterials))
                    return true;
            }

            SkinnedMeshRenderer smr = t.GetComponent<SkinnedMeshRenderer>();
            if (smr != null && smr.enabled)
            {
                Mesh mesh = smr.sharedMesh;
                if (mesh != null && mesh.vertexCount > 0 && HasNonFxMaterial(smr.sharedMaterials))
                    return true;
            }

            for (int i = 0; i < t.childCount; i++)
            {
                if (HasNonFxVisualRendererRecursive(t.GetChild(i)))
                    return true;
            }

            return false;
        }

        private static bool HasNonFxMaterial(Material[] mats)
        {
            if (mats == null || mats.Length == 0)
                return false;

            for (int i = 0; i < mats.Length; i++)
            {
                Material m = mats[i];
                if (m == null || m.shader == null)
                    continue;
                if (!IsFxShaderName(m.shader.name))
                    return true;
            }
            return false;
        }

        internal static bool IsFxShaderName(string shaderName)
        {
            if (string.IsNullOrEmpty(shaderName))
                return false;

            return shaderName.StartsWith("Waterfall/", StringComparison.OrdinalIgnoreCase)
                || shaderName.StartsWith("Particles/", StringComparison.OrdinalIgnoreCase)
                || shaderName.StartsWith("KSP/Particles/", StringComparison.OrdinalIgnoreCase)
                || shaderName.StartsWith("KSP/Emissive/Particles/", StringComparison.OrdinalIgnoreCase)
                || shaderName.StartsWith("ConformalDecals/", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsConformalDecalShader(string shaderName)
        {
            return !string.IsNullOrEmpty(shaderName)
                && shaderName.StartsWith("ConformalDecals/", StringComparison.OrdinalIgnoreCase);
        }

        public static MaterialOverrideDef CaptureFullMaterial(
            Material liveMat,
            int slot,
            TextureLookupCache texCache,
            RuntimeTextureStore.CaptureSession runtimeTexSession,
            SortedSet<string> modDependencies,
            TechnicolorOverride? technicolorOverride = null
        )
        {
            Shader shader = liveMat?.shader;
            if (shader == null)
                return null;

            var def = new MaterialOverrideDef
            {
                SlotIndex = slot,
                ShaderName = shader.name,
                RenderQueue =
                    liveMat.renderQueue >= 0 && liveMat.renderQueue != shader.renderQueue
                        ? liveMat.renderQueue
                        : -1,
            };

            string[] kw = liveMat.shaderKeywords;
            if (kw != null && kw.Length > 0)
            {
                def.KeywordsChanged = true;
                for (int i = 0; i < kw.Length; i++)
                {
                    if (!string.IsNullOrEmpty(kw[i]))
                        def.Keywords.Add(kw[i]);
                }
            }

            int propCount = shader.GetPropertyCount();
            bool isOpaqueShader = shader.renderQueue < 2500;

            for (int i = 0; i < propCount; i++)
            {
                string propName = shader.GetPropertyName(i);
                if (string.IsNullOrEmpty(propName) || TransientShaderProperties.Contains(propName))
                    continue;

                int propId = shader.GetPropertyNameId(i);
                ShaderPropertyType propType = shader.GetPropertyType(i);

                switch (propType)
                {
                    case ShaderPropertyType.Texture:
                        Texture tex = liveMat.GetTexture(propId);
                        Vector2 scale = liveMat.GetTextureScale(propName);
                        Vector2 offset = liveMat.GetTextureOffset(propName);
                        bool nonDefaultSo =
                            (scale - Vector2.one).sqrMagnitude > PosEpsilonSq
                            || offset.sqrMagnitude > PosEpsilonSq;

                        string resolvedUrl = null;
                        bool isNormal = false;
                        if (tex != null)
                        {
                            if (texCache.TryResolve(tex, out string url, out bool normal))
                            {
                                resolvedUrl = url;
                                isNormal = normal;
                                string mod = SinterweldNaming.NormalizeModId(SinterweldNaming.TopLevelDir(url));
                                if (!string.IsNullOrEmpty(mod))
                                    modDependencies.Add(mod);
                            }
                            else if (
                                runtimeTexSession != null
                                && runtimeTexSession.TryCapture(
                                    tex,
                                    RuntimeTextureStore.IsLinearTextureProperty(propName, shader.name),
                                    out string rtUrl,
                                    allowCpuRead: !IsConformalDecalShader(shader.name)
                                )
                            )
                            {
                                resolvedUrl = rtUrl;
                                isNormal = false;
                            }
                        }

                        if (resolvedUrl != null || nonDefaultSo)
                        {
                            def.Textures.Add(
                                new TextureOverrideDef
                                {
                                    Property = propName,
                                    Url = resolvedUrl,
                                    IsNormalMap = isNormal,
                                    HasScaleOffset = nonDefaultSo,
                                    Scale = scale,
                                    Offset = offset,
                                }
                            );
                        }
                        break;

                    case ShaderPropertyType.Float:
                    case ShaderPropertyType.Range:
                        float fullFloat =
                            technicolorOverride.HasValue
                            && technicolorOverride.Value.TryGetFloat(propName, out float tcFullFloat)
                                ? tcFullFloat
                                : liveMat.GetFloat(propId);
                        def.Floats.Add(new FloatOverrideDef { Property = propName, Value = fullFloat });
                        break;

                    case ShaderPropertyType.Color:
                        Color c =
                            technicolorOverride.HasValue
                            && technicolorOverride.Value.TryGetColor(propName, out Color tcFullColor)
                                ? tcFullColor
                                : liveMat.GetColor(propId);
                        if (propName == "_Color" && isOpaqueShader && c.a < 0.99f)
                            c.a = 1f;
                        def.Colors.Add(new ColorOverrideDef { Property = propName, Value = c });
                        break;

                    case ShaderPropertyType.Vector:
                        def.Vectors.Add(new VectorOverrideDef { Property = propName, Value = liveMat.GetVector(propId) });
                        break;
                }
            }

            return def;
        }

        private static ConfigNode FindExistingWeldModuleNode(Part part)
        {
            ConfigNode cfg = part?.partInfo?.partConfig;
            if (cfg == null)
                return null;

            foreach (ConfigNode modNode in cfg.GetNodes("MODULE"))
            {
                string modName = modNode.GetValue("name");
                if (
                    string.Equals(modName, nameof(ModuleSinterweld), StringComparison.Ordinal)
                    || string.Equals(modName, nameof(ModuleVulcanWeld), StringComparison.Ordinal)
                )
                    return modNode;
            }
            return null;
        }

        private static void FlattenNestedWeld(
            Part weldedPart,
            ConfigNode existingWeldNode,
            Vector3 weldOriginWorldPos,
            Quaternion invWeldRot,
            WeldOptions options,
            RuntimeTextureStore.CaptureSession runtimeTexSession,
            CaptureBundle bundle
        )
        {
            Transform liveModel = weldedPart.transform.Find("model") ?? weldedPart.transform;
            Vector3 modelLossyScale = liveModel.lossyScale;

            ModuleSinterweldLights existingLights = weldedPart.FindModuleImplementing<ModuleSinterweldLights>();
            if (existingLights != null && options.EnableCabinLights)
            {
                bundle.HasCabinLights = true;
                bundle.InitialCabinLightsOn |= existingLights.lightsOn;
            }

            foreach (ConfigNode sn in existingWeldNode.GetNodes("SOURCE"))
            {
                WeldSourceDef inner = WeldSourceDef.Load(sn);

                Vector3 worldPos = liveModel.TransformPoint(inner.Position);
                Quaternion worldRot = liveModel.rotation * inner.Rotation;

                inner.Position = invWeldRot * (worldPos - weldOriginWorldPos);
                inner.Rotation = invWeldRot * worldRot;
                inner.Scale = Vector3.Scale(modelLossyScale, inner.Scale);

                if (inner.LitRenderers.Count > 0)
                {
                    if (options.EnableCabinLights)
                        bundle.HasCabinLights = true;
                    else
                        inner.LitRenderers.Clear();
                }

                AdoptNestedRuntimeTexUrls(inner.MaterialOverrides, runtimeTexSession);
                bundle.Sources.Add(inner);

                AvailablePart sourceAp = PartLoader.getPartInfoByName(inner.PartName);
                CollectPartModDependencies(sourceAp, bundle.ModDependencies);
                CollectMaterialTextureMods(inner.MaterialOverrides, bundle.ModDependencies);
            }

            ConfigNode[] procNodes = existingWeldNode.GetNodes("PROC_SOURCE");
            ConfigNode[] decalNodes = existingWeldNode.GetNodes("DECAL_SOURCE");
            if (procNodes.Length > 0 || decalNodes.Length > 0)
            {
                string innerMeshFile = existingWeldNode.GetValue("meshFile");
                if (string.IsNullOrEmpty(innerMeshFile))
                    innerMeshFile = existingWeldNode.GetValue("vmeshFile");
                List<Mesh> innerMeshes = null;
                if (!string.IsNullOrEmpty(innerMeshFile))
                    innerMeshes = ProceduralMeshCodec.Load(SinterweldRegistry.ResolvePartMeshAbsPath(innerMeshFile));

                int indexOffset = bundle.ProceduralMeshes.Count;
                if (innerMeshes != null)
                {
                    for (int i = 0; i < innerMeshes.Count; i++)
                        bundle.ProceduralMeshes.Add(innerMeshes[i]);
                }

                foreach (ConfigNode pn in procNodes)
                {
                    ProceduralSourceDef pdef = ProceduralSourceDef.Load(pn);
                    Vector3 worldPos = liveModel.TransformPoint(pdef.Position);
                    Quaternion worldRot = liveModel.rotation * pdef.Rotation;

                    pdef.Position = invWeldRot * (worldPos - weldOriginWorldPos);
                    pdef.Rotation = invWeldRot * worldRot;
                    pdef.Scale = Vector3.Scale(modelLossyScale, pdef.Scale);

                    for (int i = 0; i < pdef.Renderers.Count; i++)
                    {
                        pdef.Renderers[i].MeshIndex += indexOffset;
                        pdef.Renderers[i].Layer = Rebuild.ModelSanitizer.SanitizeVisualLayer(pdef.Renderers[i].Layer);
                        AdoptNestedRuntimeTexUrls(pdef.Renderers[i].Materials, runtimeTexSession);
                        CollectMaterialTextureMods(pdef.Renderers[i].Materials, bundle.ModDependencies);
                    }
                    for (int i = 0; i < pdef.Colliders.Count; i++)
                    {
                        if (pdef.Colliders[i].MeshIndex >= 0)
                            pdef.Colliders[i].MeshIndex += indexOffset;
                    }

                    bundle.ProceduralSources.Add(pdef);
                }

                DoubleMatrix4x4 innerModelToOuterWeld = DoubleMatrix4x4.Multiply(
                    DoubleMatrix4x4.WorldToWeldModel(weldOriginWorldPos, invWeldRot),
                    DoubleMatrix4x4.FromMatrix4x4(liveModel.localToWorldMatrix)
                );

                foreach (ConfigNode dn in decalNodes)
                {
                    DecalSourceDef ddef = DecalSourceDef.Load(dn);
                    ddef.Layer = Rebuild.ModelSanitizer.SanitizeVisualLayer(ddef.Layer);
                    bool isLegacyUnbaked =
                        ddef.LocalPosition.sqrMagnitude > 1e-10f
                        || Mathf.Abs(Quaternion.Dot(ddef.LocalRotation, Quaternion.identity)) < 0.999999f
                        || (ddef.LocalScale - Vector3.one).sqrMagnitude > 1e-8f;

                    Mesh innerMesh =
                        innerMeshes != null && ddef.MeshIndex >= 0 && ddef.MeshIndex < innerMeshes.Count
                            ? innerMeshes[ddef.MeshIndex]
                            : null;

                    DoubleMatrix4x4 innerDecalToOuterWeld = isLegacyUnbaked
                        ? DoubleMatrix4x4.Multiply(
                            innerModelToOuterWeld,
                            DoubleMatrix4x4.FromMatrix4x4(
                                Matrix4x4.TRS(ddef.LocalPosition, ddef.LocalRotation, ddef.LocalScale)
                            )
                        )
                        : innerModelToOuterWeld;

                    // Legacy unbaked decals get the normal bias on upgrade; already-baked decals keep theirs.
                    float nestedBias = isLegacyUnbaked ? ConformalDecalCapturer.DecalSurfaceBiasMeters : 0f;
                    bool bakedOuter = false;
                    if (
                        innerMesh != null
                        && ConformalDecalCapturer.TryTransformProjectionToModelSpace(
                            ddef.ProjectionMatrix,
                            ddef.DecalNormal,
                            ddef.DecalTangent,
                            innerDecalToOuterWeld,
                            nestedBias,
                            out Matrix4x4 outerProj,
                            out Vector4 outerNorm,
                            out Vector4 outerTan
                        )
                    )
                    {
                        Mesh outerMesh = ConformalDecalCapturer.TransformMeshWithBias(
                            innerMesh,
                            innerDecalToOuterWeld,
                            nestedBias,
                            new Vector3(outerNorm.x, outerNorm.y, outerNorm.z),
                            innerMesh.name + "_nested"
                        );
                        if (outerMesh != null)
                        {
                            ddef.MeshIndex = bundle.ProceduralMeshes.Count;
                            bundle.ProceduralMeshes.Add(outerMesh);
                            ddef.LocalPosition = Vector3.zero;
                            ddef.LocalRotation = Quaternion.identity;
                            ddef.LocalScale = Vector3.one;
                            ddef.ProjectionMatrix = outerProj;
                            ddef.DecalNormal = outerNorm;
                            ddef.DecalTangent = outerTan;
                            bakedOuter = true;
                        }
                    }

                    if (!bakedOuter)
                    {
                        Vector3 worldPos = liveModel.TransformPoint(ddef.LocalPosition);
                        Quaternion worldRot = liveModel.rotation * ddef.LocalRotation;

                        ddef.LocalPosition = invWeldRot * (worldPos - weldOriginWorldPos);
                        ddef.LocalRotation = invWeldRot * worldRot;
                        ddef.LocalScale = Vector3.Scale(modelLossyScale, ddef.LocalScale);
                        if (ddef.MeshIndex >= 0)
                            ddef.MeshIndex += indexOffset;
                    }

                    if (ddef.Material != null)
                    {
                        var singleMat = new List<MaterialOverrideDef> { ddef.Material };
                        AdoptNestedRuntimeTexUrls(singleMat, runtimeTexSession);
                        CollectMaterialTextureMods(singleMat, bundle.ModDependencies);
                    }

                    bundle.ModDependencies.Add("ConformalDecals");
                    bundle.DecalSources.Add(ddef);
                }
            }
        }

        private static void AdoptNestedRuntimeTexUrls(
            List<MaterialOverrideDef> materials,
            RuntimeTextureStore.CaptureSession runtimeTexSession
        )
        {
            if (materials == null || runtimeTexSession == null)
                return;

            for (int m = 0; m < materials.Count; m++)
            {
                List<TextureOverrideDef> texs = materials[m].Textures;
                for (int t = 0; t < texs.Count; t++)
                {
                    if (
                        !string.IsNullOrEmpty(texs[t].Url)
                        && RuntimeTextureStore.IsRuntimeTextureFileMarker(texs[t].Url)
                    )
                    {
                        texs[t].Url = runtimeTexSession.AdoptNestedRuntimeTexUrl(texs[t].Url);
                    }
                }
            }
        }

        private static WeldSourceDef CaptureSinglePart(
            Part part,
            Vector3 weldOriginWorldPos,
            Quaternion invWeldRot,
            WeldOptions options,
            TextureLookupCache texCache,
            RuntimeTextureStore.CaptureSession runtimeTexSession,
            CaptureBundle bundle
        )
        {
            AvailablePart info = part.partInfo;
            Part prefab = info?.partPrefab;
            if (info == null || prefab == null)
                return null;

            CollectPartModDependencies(info, bundle.ModDependencies);

            Transform liveModel = part.transform.Find("model");
            Transform prefabModel = prefab.transform.Find("model");

            var def = new WeldSourceDef
            {
                PartName = info.name,
                Position = invWeldRot * (part.transform.position - weldOriginWorldPos),
                Rotation = invWeldRot * part.transform.rotation,
                Scale = part.transform.lossyScale,
                ModelPosition = liveModel != null ? liveModel.localPosition : Vector3.zero,
                ModelRotation = liveModel != null ? liveModel.localRotation : Quaternion.identity,
                ModelScale = liveModel != null ? liveModel.localScale : Vector3.one,
            };

            SinterweldLog.Trace($"CaptureSinglePart('{info.name}'): CollectColorChangerMap");
            Dictionary<Renderer, ColorChangerInfo> colorChangers = CollectColorChangerMap(part, liveModel);
            Dictionary<Renderer, TechnicolorOverride> technicolorOverrides = TechnicolorCapturer.CollectOverrides(part);
            SinterweldLog.Trace(
                $"CaptureSinglePart('{info.name}'): colorChangers={colorChangers.Count}, tc={technicolorOverrides?.Count ?? 0}, starting DiffHierarchyRecursive"
            );

            if (liveModel != null && prefabModel != null)
            {
                DiffHierarchyRecursive(
                    liveModel,
                    prefabModel,
                    pathPrefix: "",
                    isModelRoot: true,
                    def,
                    colorChangers,
                    technicolorOverrides,
                    options,
                    texCache,
                    runtimeTexSession,
                    bundle
                );
            }
            SinterweldLog.Trace(
                $"CaptureSinglePart('{info.name}'): done (hidden={def.HiddenPaths.Count}, shown={def.ShownPaths.Count}, matOv={def.MaterialOverrides.Count}, lit={def.LitRenderers.Count})"
            );

            return def;
        }

        private static Dictionary<Renderer, ColorChangerInfo> CollectColorChangerMap(
            Part part,
            Transform liveModel
        )
        {
            var map = new Dictionary<Renderer, ColorChangerInfo>();
            if (part?.Modules == null || liveModel == null)
                return map;

            for (int i = 0; i < part.Modules.Count; i++)
            {
                if (!(part.Modules[i] is ModuleColorChanger mcc))
                    continue;

                if (!string.Equals(mcc.shaderProperty, "_EmissiveColor", StringComparison.Ordinal))
                    continue;

                SinterweldLog.Trace($"CollectColorChangerMap: mcc[{i}] animState={mcc.animState}, toggleEd={mcc.toggleInEditor}, grp={mcc.defaultActionGroup}");
                bool isLight = WeldValidator.IsCabinLightModule(mcc);
                Color offColor = EvaluateColorChanger(mcc, 0f, new Color(0f, 0f, 0f, 1f));
                Color onColor = EvaluateColorChanger(mcc, 1f, new Color(1f, 0.95f, 0.84f, 1f));
                if (!KspInternals.TryGetColorChangerColor(mcc, out Color liveColor))
                    liveColor = mcc.animState ? onColor : offColor;

                var info = new ColorChangerInfo
                {
                    IsCabinLight = isLight,
                    AnimState = mcc.animState,
                    OnColor = onColor,
                    OffColor = offColor,
                    LiveColor = liveColor,
                };

                List<Renderer> controlled = KspInternals.GetColorChangerRenderers(mcc);
                SinterweldLog.Trace($"CollectColorChangerMap: mcc[{i}] controlled={controlled?.Count ?? -1}, on={onColor}, off={offColor}");
                if (controlled != null && controlled.Count > 0)
                {
                    for (int r = 0; r < controlled.Count; r++)
                    {
                        Renderer rend = controlled[r];
                        if (rend != null && RendererSupportsEmissiveColor(rend))
                            map[rend] = info;
                    }
                }
                else
                {
                    Renderer[] all = liveModel.GetComponentsInChildren<Renderer>(includeInactive: false);
                    for (int r = 0; r < all.Length; r++)
                    {
                        Renderer rend = all[r];
                        if (rend == null || !RendererSupportsEmissiveColor(rend))
                            continue;
                        if (mcc.excludedRenderers != null && mcc.excludedRenderers.Contains(rend.name))
                            continue;
                        if (
                            mcc.includedRenderers != null
                            && mcc.includedRenderers.Count > 0
                            && !mcc.includedRenderers.Contains(rend.name)
                        )
                            continue;

                        map[rend] = info;
                    }
                }
            }

            return map;
        }

        private static bool RendererSupportsEmissiveColor(Renderer rend)
        {
            Material[] mats = rend.sharedMaterials;
            if (mats == null)
                return false;

            for (int i = 0; i < mats.Length; i++)
            {
                if (mats[i] != null && mats[i].HasProperty("_EmissiveColor"))
                    return true;
            }
            return false;
        }

        private static Color EvaluateColorChanger(ModuleColorChanger mcc, float t, Color fallback)
        {
            float a = EvaluateCurve(mcc.alphaCurve, t, fallback.a);
            if (mcc.alphaOnly)
                return new Color(mcc.redColor, mcc.greenColor, mcc.blueColor, a);

            float r = EvaluateCurve(mcc.redCurve, t, fallback.r);
            float g = EvaluateCurve(mcc.greenCurve, t, fallback.g);
            float b = EvaluateCurve(mcc.blueCurve, t, fallback.b);
            return new Color(r, g, b, a);
        }

        private static float EvaluateCurve(FloatCurve curve, float t, float fallback)
        {
            if (curve?.Curve == null || curve.Curve.length == 0)
                return fallback;
            return curve.Evaluate(t);
        }

        private static void DiffHierarchyRecursive(
            Transform live,
            Transform prefab,
            string pathPrefix,
            bool isModelRoot,
            WeldSourceDef def,
            Dictionary<Renderer, ColorChangerInfo> colorChangers,
            Dictionary<Renderer, TechnicolorOverride> technicolorOverrides,
            WeldOptions options,
            TextureLookupCache texCache,
            RuntimeTextureStore.CaptureSession runtimeTexSession,
            CaptureBundle bundle
        )
        {
            if (!isModelRoot)
            {
                if (!live.gameObject.activeSelf)
                {
                    if (prefab.gameObject.activeSelf)
                        def.HiddenPaths.Add(pathPrefix);
                    return;
                }

                // Non-default variant/B9PS meshes are inactive on the prefab; record active paths for rebuild.
                if (!prefab.gameObject.activeSelf)
                    def.ShownPaths.Add(pathPrefix);

                CaptureTransformDiff(live, prefab, pathPrefix, def);
                CaptureRendererAndMaterialDiff(
                    live,
                    prefab,
                    pathPrefix,
                    def,
                    colorChangers,
                    technicolorOverrides,
                    options,
                    texCache,
                    runtimeTexSession,
                    bundle
                );
                CaptureColliderDiff(live, prefab, pathPrefix, def);
            }
            else
            {
                CaptureRendererAndMaterialDiff(
                    live,
                    prefab,
                    pathPrefix,
                    def,
                    colorChangers,
                    technicolorOverrides,
                    options,
                    texCache,
                    runtimeTexSession,
                    bundle
                );
                CaptureColliderDiff(live, prefab, pathPrefix, def);
            }

            // Match by (name, occurrence) so runtime-injected FX children do not shift indices.
            var liveNameCounters = new Dictionary<string, List<Transform>>(StringComparer.Ordinal);
            for (int i = 0; i < live.childCount; i++)
            {
                Transform lc = live.GetChild(i);
                if (!liveNameCounters.TryGetValue(lc.name, out List<Transform> bucket))
                {
                    bucket = new List<Transform>();
                    liveNameCounters[lc.name] = bucket;
                }
                bucket.Add(lc);
            }

            var prefabSeenCount = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < prefab.childCount; i++)
            {
                Transform pc = prefab.GetChild(i);
                prefabSeenCount.TryGetValue(pc.name, out int occurrence);
                prefabSeenCount[pc.name] = occurrence + 1;

                Transform matchedLive = null;
                if (
                    liveNameCounters.TryGetValue(pc.name, out List<Transform> bucket)
                    && occurrence < bucket.Count
                )
                {
                    matchedLive = bucket[occurrence];
                }
                else if (i < live.childCount && live.GetChild(i).name == pc.name)
                {
                    matchedLive = live.GetChild(i);
                }

                string childPath = string.IsNullOrEmpty(pathPrefix)
                    ? i.ToString()
                    : pathPrefix + "/" + i;

                if (matchedLive == null)
                {
                    def.HiddenPaths.Add(childPath);
                    continue;
                }

                DiffHierarchyRecursive(
                    matchedLive,
                    pc,
                    childPath,
                    isModelRoot: false,
                    def,
                    colorChangers,
                    technicolorOverrides,
                    options,
                    texCache,
                    runtimeTexSession,
                    bundle
                );
            }
        }

        private static void CaptureTransformDiff(
            Transform live,
            Transform prefab,
            string path,
            WeldSourceDef def
        )
        {
            bool posDiff = (live.localPosition - prefab.localPosition).sqrMagnitude > PosEpsilonSq;
            bool rotDiff = Mathf.Abs(Quaternion.Dot(live.localRotation, prefab.localRotation)) < RotDotThreshold;
            bool scaleDiff = (live.localScale - prefab.localScale).sqrMagnitude > ScaleEpsilonSq;

            if (!posDiff && !rotDiff && !scaleDiff)
                return;

            def.TransformOverrides.Add(
                new TransformOverrideDef
                {
                    Path = path,
                    HasPosition = posDiff,
                    Position = live.localPosition,
                    HasRotation = rotDiff,
                    Rotation = live.localRotation,
                    HasScale = scaleDiff,
                    Scale = live.localScale,
                }
            );
        }

        private static void CaptureColliderDiff(
            Transform live,
            Transform prefab,
            string path,
            WeldSourceDef def
        )
        {
            Collider liveCol = live.GetComponent<Collider>();
            Collider prefabCol = prefab.GetComponent<Collider>();
            if (liveCol == null || prefabCol == null)
                return;

            if (!liveCol.enabled && prefabCol.enabled)
                def.DisabledColliderPaths.Add(path);
            else if (liveCol.enabled && !prefabCol.enabled)
                def.EnabledColliderPaths.Add(path);
        }

        private static void CaptureRendererAndMaterialDiff(
            Transform live,
            Transform prefab,
            string path,
            WeldSourceDef def,
            Dictionary<Renderer, ColorChangerInfo> colorChangers,
            Dictionary<Renderer, TechnicolorOverride> technicolorOverrides,
            WeldOptions options,
            TextureLookupCache texCache,
            RuntimeTextureStore.CaptureSession runtimeTexSession,
            CaptureBundle bundle
        )
        {
            Renderer liveRend = live.GetComponent<Renderer>();
            Renderer prefabRend = prefab.GetComponent<Renderer>();
            if (liveRend == null || prefabRend == null)
                return;

            if (!liveRend.enabled)
            {
                if (prefabRend.enabled)
                    def.DisabledRendererPaths.Add(path);
                return;
            }

            if (!prefabRend.enabled)
                def.EnabledRendererPaths.Add(path);

            if (
                liveRend.shadowCastingMode != prefabRend.shadowCastingMode
                || liveRend.receiveShadows != prefabRend.receiveShadows
            )
            {
                def.ShadowOverrides.Add(
                    new ShadowOverrideDef
                    {
                        Path = path,
                        ShadowMode = liveRend.shadowCastingMode,
                        ReceiveShadows = liveRend.receiveShadows,
                    }
                );
            }

            if (liveRend is SkinnedMeshRenderer liveSmr && prefabRend is SkinnedMeshRenderer prefabSmr)
                CaptureBlendShapeDiff(liveSmr, prefabSmr, path, def);

            bool hasColorChanger = colorChangers.TryGetValue(liveRend, out ColorChangerInfo ccInfo);
            TechnicolorOverride? tcOverride = null;
            if (technicolorOverrides != null && technicolorOverrides.TryGetValue(liveRend, out TechnicolorOverride tcVal))
                tcOverride = tcVal;

            Color? emissiveOverride = null;

            if (hasColorChanger)
            {
                if (ccInfo.IsCabinLight && options.EnableCabinLights)
                {
                    def.LitRenderers.Add(
                        new LitRendererDef
                        {
                            Path = path,
                            OnColor = ccInfo.OnColor,
                            OffColor = ccInfo.OffColor,
                        }
                    );
                    bundle.HasCabinLights = true;
                    bundle.InitialCabinLightsOn |= ccInfo.AnimState;

                    emissiveOverride = ccInfo.OffColor;
                }
                else
                {
                    emissiveOverride = ccInfo.LiveColor;
                }
            }

            Material[] liveMats = liveRend.sharedMaterials;
            Material[] prefabMats = prefabRend.sharedMaterials;
            if (liveMats == null || prefabMats == null)
                return;

            int count = Math.Min(liveMats.Length, prefabMats.Length);
            for (int slot = 0; slot < count; slot++)
            {
                Material liveMat = liveMats[slot];
                Material prefabMat = prefabMats[slot];
                if (liveMat == null || prefabMat == null)
                    continue;

                if (ReferenceEquals(liveMat, prefabMat) && !emissiveOverride.HasValue && !tcOverride.HasValue)
                    continue;

                MaterialOverrideDef matDiff = DiffMaterial(
                    liveMat,
                    prefabMat,
                    path,
                    slot,
                    emissiveOverride,
                    tcOverride,
                    texCache,
                    runtimeTexSession,
                    bundle.ModDependencies
                );
                if (matDiff != null && !matDiff.IsEmpty)
                    def.MaterialOverrides.Add(matDiff);
            }
        }

        private static void CaptureBlendShapeDiff(
            SkinnedMeshRenderer liveSmr,
            SkinnedMeshRenderer prefabSmr,
            string path,
            WeldSourceDef def
        )
        {
            Mesh liveMesh = liveSmr.sharedMesh;
            if (liveMesh == null || liveMesh.blendShapeCount <= 0)
                return;

            int liveCount = liveMesh.blendShapeCount;
            int prefabCount = prefabSmr.sharedMesh != null ? prefabSmr.sharedMesh.blendShapeCount : 0;
            BlendShapeOverrideDef blendDef = null;

            for (int i = 0; i < liveCount; i++)
            {
                float liveWeight = liveSmr.GetBlendShapeWeight(i);
                float prefabWeight = i < prefabCount ? prefabSmr.GetBlendShapeWeight(i) : 0f;
                if (Mathf.Abs(liveWeight - prefabWeight) <= FloatEpsilon)
                    continue;

                if (blendDef == null)
                    blendDef = new BlendShapeOverrideDef { Path = path };
                blendDef.Weights.Add(new KeyValuePair<int, float>(i, liveWeight));
            }

            if (blendDef != null)
                def.BlendShapeOverrides.Add(blendDef);
        }

        private static MaterialOverrideDef DiffMaterial(
            Material liveMat,
            Material prefabMat,
            string path,
            int slot,
            Color? emissiveColorOverride,
            TechnicolorOverride? technicolorOverride,
            TextureLookupCache texCache,
            RuntimeTextureStore.CaptureSession runtimeTexSession,
            SortedSet<string> modDependencies
        )
        {
            Shader liveShader = liveMat.shader;
            Shader prefabShader = prefabMat.shader;
            if (liveShader == null)
                return null;

            bool shaderChanged = prefabShader == null || liveShader.name != prefabShader.name;
            int expectedQueue = shaderChanged ? liveShader.renderQueue : prefabMat.renderQueue;
            var diff = new MaterialOverrideDef
            {
                Path = path,
                SlotIndex = slot,
                ShaderName = shaderChanged ? liveShader.name : null,
                RenderQueue =
                    liveMat.renderQueue >= 0 && liveMat.renderQueue != expectedQueue
                        ? liveMat.renderQueue
                        : -1,
            };

            string[] liveKw = liveMat.shaderKeywords ?? Array.Empty<string>();
            string[] prefabKw = prefabMat.shaderKeywords ?? Array.Empty<string>();
            if (!KeywordsEqual(liveKw, prefabKw))
            {
                diff.KeywordsChanged = true;
                for (int i = 0; i < liveKw.Length; i++)
                {
                    if (!string.IsNullOrEmpty(liveKw[i]))
                        diff.Keywords.Add(liveKw[i]);
                }
            }

            int propCount = liveShader.GetPropertyCount();
            bool isOpaqueShader = liveShader.renderQueue < 2500;
            if (emissiveColorOverride.HasValue || shaderChanged)
                SinterweldLog.Trace($"DiffMaterial(path='{path}', slot={slot}, shader='{liveShader.name}', props={propCount}, emOv={emissiveColorOverride.HasValue})");

            for (int i = 0; i < propCount; i++)
            {
                string propName = liveShader.GetPropertyName(i);
                if (string.IsNullOrEmpty(propName) || TransientShaderProperties.Contains(propName))
                    continue;

                int propId = liveShader.GetPropertyNameId(i);
                ShaderPropertyType propType = liveShader.GetPropertyType(i);
                bool prefabHasProp = !shaderChanged && prefabMat.HasProperty(propId);

                switch (propType)
                {
                    case ShaderPropertyType.Texture:
                        CaptureTexturePropDiff(
                            liveMat,
                            prefabMat,
                            propName,
                            propId,
                            prefabHasProp,
                            diff,
                            texCache,
                            runtimeTexSession,
                            modDependencies
                        );
                        break;

                    case ShaderPropertyType.Float:
                    case ShaderPropertyType.Range:
                        float liveFloat =
                            technicolorOverride.HasValue
                            && technicolorOverride.Value.TryGetFloat(propName, out float tcFloat)
                                ? tcFloat
                                : liveMat.GetFloat(propId);
                        float prefabFloat = prefabHasProp ? prefabMat.GetFloat(propId) : float.NaN;
                        if (!prefabHasProp || Mathf.Abs(liveFloat - prefabFloat) > FloatEpsilon)
                            diff.Floats.Add(new FloatOverrideDef { Property = propName, Value = liveFloat });
                        break;

                    case ShaderPropertyType.Color:
                        Color liveColor;
                        if (propName == "_EmissiveColor" && emissiveColorOverride.HasValue)
                            liveColor = emissiveColorOverride.Value;
                        else if (
                            technicolorOverride.HasValue
                            && technicolorOverride.Value.TryGetColor(propName, out Color tcColor)
                        )
                            liveColor = tcColor;
                        else
                            liveColor = liveMat.GetColor(propId);

                        Color prefabColor = prefabHasProp
                            ? prefabMat.GetColor(propId)
                            : new Color(-99f, -99f, -99f, -99f);

                        // Held editor parts are temporarily ghosted to ~0.4 alpha via Part.SetOpacity.
                        if (propName == "_Color")
                        {
                            bool baseHasColor = prefabMat.HasProperty(propId);
                            float baseAlpha = baseHasColor ? prefabMat.GetColor(propId).a : 1f;
                            if (
                                (isOpaqueShader && baseAlpha >= 0.99f && liveColor.a < 0.99f)
                                || (baseAlpha > 0.45f && Mathf.Abs(liveColor.a - 0.4f) < 0.02f)
                            )
                            {
                                liveColor.a = baseAlpha;
                            }
                        }

                        if (!prefabHasProp || !ColorsClose(liveColor, prefabColor))
                            diff.Colors.Add(new ColorOverrideDef { Property = propName, Value = liveColor });
                        break;

                    case ShaderPropertyType.Vector:
                        Vector4 liveVec = liveMat.GetVector(propId);
                        Vector4 prefabVec = prefabHasProp ? prefabMat.GetVector(propId) : new Vector4(float.NaN, 0, 0, 0);
                        if (!prefabHasProp || (liveVec - prefabVec).sqrMagnitude > PosEpsilonSq)
                            diff.Vectors.Add(new VectorOverrideDef { Property = propName, Value = liveVec });
                        break;
                }
            }

            return diff;
        }

        private static void CaptureTexturePropDiff(
            Material liveMat,
            Material prefabMat,
            string propName,
            int propId,
            bool prefabHasProp,
            MaterialOverrideDef diff,
            TextureLookupCache texCache,
            RuntimeTextureStore.CaptureSession runtimeTexSession,
            SortedSet<string> modDependencies
        )
        {
            Texture liveTex = liveMat.GetTexture(propId);
            Texture baseTex = prefabMat.HasProperty(propId) ? prefabMat.GetTexture(propId) : null;
            Texture prefabTex = prefabHasProp ? baseTex : null;

            bool texChanged = !ReferenceEquals(liveTex, prefabTex) || (liveTex == null && baseTex != null);
            Vector2 liveScale = liveMat.GetTextureScale(propName);
            Vector2 liveOffset = liveMat.GetTextureOffset(propName);
            bool scaleOffsetChanged =
                !prefabHasProp
                || (liveScale - prefabMat.GetTextureScale(propName)).sqrMagnitude > PosEpsilonSq
                || (liveOffset - prefabMat.GetTextureOffset(propName)).sqrMagnitude > PosEpsilonSq;

            if (!texChanged && !scaleOffsetChanged)
                return;

            string resolvedUrl = null;
            bool isNormal = false;

            if (texChanged)
            {
                if (liveTex == null)
                {
                    if (baseTex != null)
                        resolvedUrl = TextureOverrideDef.NullMarker;
                }
                else if (texCache.TryResolve(liveTex, out string url, out bool normal))
                {
                    resolvedUrl = url;
                    isNormal = normal;
                    string mod = SinterweldNaming.NormalizeModId(SinterweldNaming.TopLevelDir(url));
                    if (!string.IsNullOrEmpty(mod))
                        modDependencies.Add(mod);
                }
                else if (
                    runtimeTexSession != null
                    && runtimeTexSession.TryCapture(
                        liveTex,
                        RuntimeTextureStore.IsLinearTextureProperty(propName, liveMat.shader?.name),
                        out string rtUrl,
                        allowCpuRead: !IsConformalDecalShader(liveMat.shader?.name)
                    )
                )
                {
                    resolvedUrl = rtUrl;
                    isNormal = false;
                }
                else
                {
                    if (!scaleOffsetChanged)
                        return;
                }
            }

            if (resolvedUrl == null && !scaleOffsetChanged)
                return;

            diff.Textures.Add(
                new TextureOverrideDef
                {
                    Property = propName,
                    Url = resolvedUrl,
                    IsNormalMap = isNormal,
                    HasScaleOffset = scaleOffsetChanged,
                    Scale = liveScale,
                    Offset = liveOffset,
                }
            );
        }

        private static bool KeywordsEqual(string[] a, string[] b)
        {
            if (a.Length != b.Length)
                return false;
            if (a.Length == 0)
                return true;

            var set = new HashSet<string>(a, StringComparer.Ordinal);
            for (int i = 0; i < b.Length; i++)
            {
                if (!set.Contains(b[i]))
                    return false;
            }
            return true;
        }

        private static bool ColorsClose(Color a, Color b)
        {
            return Mathf.Abs(a.r - b.r) <= ColorEpsilon
                && Mathf.Abs(a.g - b.g) <= ColorEpsilon
                && Mathf.Abs(a.b - b.b) <= ColorEpsilon
                && Mathf.Abs(a.a - b.a) <= ColorEpsilon;
        }

        private static void CollectPartModDependencies(AvailablePart info, SortedSet<string> mods)
        {
            if (info == null)
                return;

            string partMod = SinterweldNaming.NormalizeModId(SinterweldNaming.TopLevelDir(info.partUrl));
            if (!string.IsNullOrEmpty(partMod))
                mods.Add(partMod);

            ConfigNode cfg = info.partConfig;
            if (cfg == null)
                return;

            foreach (ConfigNode mn in cfg.GetNodes("MODEL"))
            {
                string modelMod = SinterweldNaming.NormalizeModId(SinterweldNaming.TopLevelDir(mn.GetValue("model")));
                if (!string.IsNullOrEmpty(modelMod))
                    mods.Add(modelMod);
            }
        }

        private static void CollectMaterialTextureMods(
            List<MaterialOverrideDef> materials,
            SortedSet<string> mods
        )
        {
            if (materials == null)
                return;

            for (int m = 0; m < materials.Count; m++)
            {
                List<TextureOverrideDef> texs = materials[m].Textures;
                for (int t = 0; t < texs.Count; t++)
                {
                    string url = texs[t].Url;
                    if (
                        string.IsNullOrEmpty(url)
                        || url == TextureOverrideDef.NullMarker
                        || RuntimeTextureStore.IsRuntimeMarker(url)
                    )
                        continue;
                    string mod = SinterweldNaming.NormalizeModId(SinterweldNaming.TopLevelDir(url));
                    if (!string.IsNullOrEmpty(mod))
                        mods.Add(mod);
                }
            }
        }
    }
}
