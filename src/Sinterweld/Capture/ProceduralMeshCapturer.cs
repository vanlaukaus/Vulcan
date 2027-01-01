using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Sinterweld.Core;

namespace Sinterweld.Capture
{
    internal static class ProceduralMeshCapturer
    {
        private static int _partTriggersLayer = -1;
        private static int _wheelCollidersLayer = -1;
        private static bool _layersInitialized;

        public static ProceduralSourceDef CaptureProceduralPart(
            Part part,
            Vector3 weldOriginWorldPos,
            Quaternion invWeldRot,
            List<Mesh> meshList,
            Dictionary<Mesh, int> meshIndexMap,
            TextureLookupCache texCache,
            RuntimeTextureStore.CaptureSession runtimeTexSession,
            SortedSet<string> modDependencies
        )
        {
            EnsureLayers();

            var def = new ProceduralSourceDef
            {
                PartName = part.partInfo?.name ?? part.name,
                Position = invWeldRot * (part.transform.position - weldOriginWorldPos),
                Rotation = invWeldRot * part.transform.rotation,
                Scale = part.transform.lossyScale,
            };

            string partMod = SinterweldNaming.NormalizeModId(SinterweldNaming.TopLevelDir(part.partInfo?.partUrl));
            if (!string.IsNullOrEmpty(partMod))
                modDependencies.Add(partMod);

            Dictionary<Renderer, TechnicolorOverride> technicolorOverrides =
                TechnicolorCapturer.CollectOverrides(part);

            WalkPartSubtree(
                part.transform,
                part.transform,
                isPartRoot: true,
                def,
                technicolorOverrides,
                meshList,
                meshIndexMap,
                texCache,
                runtimeTexSession,
                modDependencies
            );

            // Fall back to convex visual mesh colliders if procedural colliders were hidden or non-readable.
            if (def.Colliders.Count == 0 && def.Renderers.Count > 0)
            {
                int addedValid3D = 0;
                for (int i = 0; i < def.Renderers.Count; i++)
                {
                    ProceduralRendererDef rd = def.Renderers[i];
                    if (
                        rd.MeshIndex < 0
                        || rd.MeshIndex >= meshList.Count
                        || !Rebuild.ModelSanitizer.IsValidConvexColliderMesh(meshList[rd.MeshIndex])
                    )
                    {
                        continue;
                    }

                    def.Colliders.Add(
                        new ProceduralColliderDef
                        {
                            Kind = "Mesh",
                            MeshIndex = rd.MeshIndex,
                            LocalPosition = rd.LocalPosition,
                            LocalRotation = rd.LocalRotation,
                            LocalScale = rd.LocalScale,
                        }
                    );
                    addedValid3D++;
                }

                if (addedValid3D == 0)
                {
                    for (int i = 0; i < def.Renderers.Count; i++)
                    {
                        ProceduralRendererDef rd = def.Renderers[i];
                        if (rd.MeshIndex < 0 || rd.MeshIndex >= meshList.Count || meshList[rd.MeshIndex] == null)
                            continue;
                        Bounds b = meshList[rd.MeshIndex].bounds;
                        Vector3 effScale = Vector3.Scale(def.Scale, rd.LocalScale);
                        if (Vector3.Scale(b.size, effScale).sqrMagnitude <= 1e-6f)
                            continue;
                        def.Colliders.Add(
                            new ProceduralColliderDef
                            {
                                Kind = "Box",
                                LocalPosition = rd.LocalPosition,
                                LocalRotation = rd.LocalRotation,
                                LocalScale = rd.LocalScale,
                                Center = b.center,
                                Size = Rebuild.ModelSanitizer.ComputeSafeLocalBoxSize(b.size, effScale),
                            }
                        );
                    }
                }
            }

            SinterweldLog.Trace(
                $"CaptureProceduralPart('{def.PartName}'): renderers={def.Renderers.Count}, colliders={def.Colliders.Count}"
            );
            return def.Renderers.Count > 0 || def.Colliders.Count > 0 ? def : null;
        }

        private static void WalkPartSubtree(
            Transform current,
            Transform partRoot,
            bool isPartRoot,
            ProceduralSourceDef def,
            Dictionary<Renderer, TechnicolorOverride> technicolorOverrides,
            List<Mesh> meshList,
            Dictionary<Mesh, int> meshIndexMap,
            TextureLookupCache texCache,
            RuntimeTextureStore.CaptureSession runtimeTexSession,
            SortedSet<string> modDependencies
        )
        {
            if (!isPartRoot)
            {
                if (current.GetComponent<Part>() != null)
                    return;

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
                    return;
                }

                CaptureRenderersOnTransform(
                    current,
                    partRoot,
                    def,
                    technicolorOverrides,
                    meshList,
                    meshIndexMap,
                    texCache,
                    runtimeTexSession,
                    modDependencies
                );
                CaptureCollidersOnTransform(current, partRoot, def, meshList, meshIndexMap);
            }
            else
            {
                CaptureCollidersOnTransform(current, partRoot, def, meshList, meshIndexMap);
            }

            for (int i = 0; i < current.childCount; i++)
            {
                WalkPartSubtree(
                    current.GetChild(i),
                    partRoot,
                    isPartRoot: false,
                    def,
                    technicolorOverrides,
                    meshList,
                    meshIndexMap,
                    texCache,
                    runtimeTexSession,
                    modDependencies
                );
            }
        }

        private static void CaptureRenderersOnTransform(
            Transform target,
            Transform partRoot,
            ProceduralSourceDef def,
            Dictionary<Renderer, TechnicolorOverride> technicolorOverrides,
            List<Mesh> meshList,
            Dictionary<Mesh, int> meshIndexMap,
            TextureLookupCache texCache,
            RuntimeTextureStore.CaptureSession runtimeTexSession,
            SortedSet<string> modDependencies
        )
        {
            MeshRenderer mr = target.GetComponent<MeshRenderer>();
            if (mr != null && mr.enabled && HasNonFxMaterials(mr.sharedMaterials))
            {
                MeshFilter mf = target.GetComponent<MeshFilter>();
                Mesh mesh = mf?.sharedMesh;
                if (mesh != null && mesh.vertexCount > 0)
                {
                    if (!mesh.isReadable)
                    {
                        SinterweldLog.Warn($"Procedural part '{def.PartName}' mesh '{mesh.name}' is not readable; skipping.");
                    }
                    else
                    {
                        int meshIdx;
                        Vector3 lp;
                        Quaternion lr;
                        Vector3 ls;
                        if (TryComputeLocalPose(target, partRoot, out lp, out lr, out ls, out DoubleMatrix4x4 relMtx))
                        {
                            meshIdx = AddOrGetMesh(mesh, meshList, meshIndexMap);
                        }
                        else
                        {
                            // Sheared hierarchy (rotated child under non-uniform scale): bake relative matrix into mesh.
                            Mesh bakedSheared = ConformalDecalCapturer.TransformMeshWithBias(
                                mesh,
                                relMtx,
                                normalBiasMeters: 0f,
                                Vector3.up,
                                mesh.name + "_Sheared"
                            );
                            if (bakedSheared == null)
                                return;
                            meshIdx = meshList.Count;
                            meshList.Add(bakedSheared);
                            lp = Vector3.zero;
                            lr = Quaternion.identity;
                            ls = Vector3.one;
                        }

                        var rdef = new ProceduralRendererDef
                        {
                            MeshIndex = meshIdx,
                            LocalPosition = lp,
                            LocalRotation = lr,
                            LocalScale = ls,
                            Layer = Rebuild.ModelSanitizer.SanitizeVisualLayer(target.gameObject.layer),
                            ShadowMode = mr.shadowCastingMode,
                            ReceiveShadows = mr.receiveShadows,
                        };

                        TechnicolorOverride? mrTc = null;
                        if (technicolorOverrides != null && technicolorOverrides.TryGetValue(mr, out TechnicolorOverride tcVal))
                            mrTc = tcVal;

                        Material[] mats = mr.sharedMaterials;
                        if (mats != null)
                        {
                            for (int s = 0; s < mats.Length; s++)
                            {
                                if (mats[s] == null)
                                    continue;
                                MaterialOverrideDef fullMat = LiveDiffCapturer.CaptureFullMaterial(
                                    mats[s],
                                    slot: s,
                                    texCache,
                                    runtimeTexSession,
                                    modDependencies,
                                    mrTc
                                );
                                if (fullMat != null)
                                    rdef.Materials.Add(fullMat);
                            }
                        }

                        def.Renderers.Add(rdef);
                    }
                }
            }

            SkinnedMeshRenderer smr = target.GetComponent<SkinnedMeshRenderer>();
            if (smr != null && smr.enabled && HasNonFxMaterials(smr.sharedMaterials))
            {
                bool hasBones = Rebuild.ModelSanitizer.UsesBoneSkinning(smr);
                var baked = new Mesh { name = smr.name + "_ProcBaked" };
                smr.BakeMesh(baked);
                if (baked.vertexCount > 0)
                {
                    // Bone-rigged BakeMesh bakes world lossyScale into vertices; unscale in smr's local space
                    // (and compensate normals) so the transform hierarchy applies scale cleanly without double-scaling.
                    if (hasBones)
                        Rebuild.ModelSanitizer.UnscaleBakedBoneMesh(baked, smr.transform.lossyScale);
                    Rebuild.ModelSanitizer.EnsureBakedMeshShadingVectors(baked);

                    int meshIdx;
                    Vector3 lp;
                    Quaternion lr;
                    Vector3 ls;
                    if (TryComputeLocalPose(target, partRoot, out lp, out lr, out ls, out DoubleMatrix4x4 relMtx))
                    {
                        meshIdx = AddOrGetMesh(baked, meshList, meshIndexMap);
                    }
                    else
                    {
                        Mesh shearedSmr = ConformalDecalCapturer.TransformMeshWithBias(
                            baked,
                            relMtx,
                            normalBiasMeters: 0f,
                            Vector3.up,
                            baked.name + "_Sheared"
                        );
                        UnityEngine.Object.Destroy(baked);
                        if (shearedSmr == null)
                            return;
                        meshIdx = meshList.Count;
                        meshList.Add(shearedSmr);
                        lp = Vector3.zero;
                        lr = Quaternion.identity;
                        ls = Vector3.one;
                    }

                    var rdef = new ProceduralRendererDef
                    {
                        MeshIndex = meshIdx,
                        LocalPosition = lp,
                        LocalRotation = lr,
                        LocalScale = ls,
                        Layer = Rebuild.ModelSanitizer.SanitizeVisualLayer(target.gameObject.layer),
                        ShadowMode = smr.shadowCastingMode,
                        ReceiveShadows = smr.receiveShadows,
                    };

                    TechnicolorOverride? smrTc = null;
                    if (technicolorOverrides != null && technicolorOverrides.TryGetValue(smr, out TechnicolorOverride tcVal2))
                        smrTc = tcVal2;

                    Material[] mats = smr.sharedMaterials;
                    if (mats != null)
                    {
                        for (int s = 0; s < mats.Length; s++)
                        {
                            if (mats[s] == null)
                                continue;
                            MaterialOverrideDef fullMat = LiveDiffCapturer.CaptureFullMaterial(
                                mats[s],
                                slot: s,
                                texCache,
                                runtimeTexSession,
                                modDependencies,
                                smrTc
                            );
                            if (fullMat != null)
                                rdef.Materials.Add(fullMat);
                        }
                    }

                    def.Renderers.Add(rdef);
                }
                else
                {
                    UnityEngine.Object.Destroy(baked);
                }
            }
        }

        private static void CaptureCollidersOnTransform(
            Transform target,
            Transform partRoot,
            ProceduralSourceDef def,
            List<Mesh> meshList,
            Dictionary<Mesh, int> meshIndexMap
        )
        {
            Collider[] cols = target.GetComponents<Collider>();
            for (int i = 0; i < cols.Length; i++)
            {
                Collider col = cols[i];
                // EditorLogic disables colliders while a subassembly is held on the cursor.
                if (col == null || col.isTrigger || col is WheelCollider)
                    continue;

                bool isOrthogonal = TryComputeLocalPose(
                    target,
                    partRoot,
                    out Vector3 lp,
                    out Quaternion lr,
                    out Vector3 ls,
                    out DoubleMatrix4x4 relMtx
                );

                if (col is MeshCollider mc)
                {
                    if (mc.sharedMesh == null || !mc.sharedMesh.isReadable || mc.sharedMesh.vertexCount == 0)
                        continue;

                    int meshIdx;
                    if (isOrthogonal)
                    {
                        meshIdx = AddOrGetMesh(mc.sharedMesh, meshList, meshIndexMap);
                    }
                    else
                    {
                        Mesh bakedCol = ConformalDecalCapturer.TransformMeshWithBias(
                            mc.sharedMesh,
                            relMtx,
                            normalBiasMeters: 0f,
                            Vector3.up,
                            mc.sharedMesh.name + "_ColSheared"
                        );
                        if (bakedCol == null)
                            continue;
                        meshIdx = meshList.Count;
                        meshList.Add(bakedCol);
                        lp = Vector3.zero;
                        lr = Quaternion.identity;
                        ls = Vector3.one;
                    }

                    def.Colliders.Add(
                        new ProceduralColliderDef
                        {
                            Kind = "Mesh",
                            MeshIndex = meshIdx,
                            LocalPosition = lp,
                            LocalRotation = lr,
                            LocalScale = ls,
                        }
                    );
                }
                else if (col is BoxCollider bc)
                {
                    def.Colliders.Add(
                        new ProceduralColliderDef
                        {
                            Kind = "Box",
                            LocalPosition = lp,
                            LocalRotation = lr,
                            LocalScale = ls,
                            Center = bc.center,
                            Size = bc.size,
                        }
                    );
                }
                else if (col is SphereCollider sc)
                {
                    def.Colliders.Add(
                        new ProceduralColliderDef
                        {
                            Kind = "Sphere",
                            LocalPosition = lp,
                            LocalRotation = lr,
                            LocalScale = ls,
                            Center = sc.center,
                            Radius = sc.radius,
                        }
                    );
                }
                else if (col is CapsuleCollider cc)
                {
                    def.Colliders.Add(
                        new ProceduralColliderDef
                        {
                            Kind = "Capsule",
                            LocalPosition = lp,
                            LocalRotation = lr,
                            LocalScale = ls,
                            Center = cc.center,
                            Radius = cc.radius,
                            Height = cc.height,
                            Direction = cc.direction,
                        }
                    );
                }
            }
        }

        private static int AddOrGetMesh(Mesh mesh, List<Mesh> meshList, Dictionary<Mesh, int> indexMap)
        {
            if (indexMap.TryGetValue(mesh, out int existing))
                return existing;

            int idx = meshList.Count;
            meshList.Add(mesh);
            indexMap[mesh] = idx;
            return idx;
        }

        private static bool HasNonFxMaterials(Material[] mats)
        {
            if (mats == null || mats.Length == 0)
                return false;

            for (int i = 0; i < mats.Length; i++)
            {
                Material m = mats[i];
                if (m == null || m.shader == null)
                    continue;
                if (!LiveDiffCapturer.IsFxShaderName(m.shader.name))
                    return true;
            }
            return false;
        }

        private static bool TryComputeLocalPose(
            Transform target,
            Transform partRoot,
            out Vector3 localPos,
            out Quaternion localRot,
            out Vector3 localScale,
            out DoubleMatrix4x4 relativeMatrix
        )
        {
            relativeMatrix = DoubleMatrix4x4.Multiply(
                DoubleMatrix4x4.FromMatrix4x4(partRoot.worldToLocalMatrix),
                DoubleMatrix4x4.FromMatrix4x4(target.localToWorldMatrix)
            );
            if (relativeMatrix.TryDecomposeOrthogonalTRS(out localPos, out localRot, out localScale))
                return true;

            // Fallback approximation for primitive colliders if hierarchy is sheared.
            localPos = partRoot.InverseTransformPoint(target.position);
            localRot = Quaternion.Inverse(partRoot.rotation) * target.rotation;
            Vector3 tLossy = target.lossyScale;
            Vector3 pLossy = partRoot.lossyScale;
            localScale = new Vector3(
                Mathf.Abs(pLossy.x) > 1e-6f ? tLossy.x / pLossy.x : tLossy.x,
                Mathf.Abs(pLossy.y) > 1e-6f ? tLossy.y / pLossy.y : tLossy.y,
                Mathf.Abs(pLossy.z) > 1e-6f ? tLossy.z / pLossy.z : tLossy.z
            );
            return false;
        }

        private static void EnsureLayers()
        {
            if (_layersInitialized)
                return;
            _partTriggersLayer = LayerMask.NameToLayer("Part Triggers");
            _wheelCollidersLayer = LayerMask.NameToLayer("WheelColliders");
            _layersInitialized = true;
        }
    }
}
