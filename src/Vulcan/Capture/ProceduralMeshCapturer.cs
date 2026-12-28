using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Vulcan.Core;

namespace Vulcan.Capture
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
            List<Mesh> vmeshList,
            Dictionary<Mesh, int> vmeshIndexMap,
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

            string partMod = VulcanNaming.NormalizeModId(VulcanNaming.TopLevelDir(part.partInfo?.partUrl));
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
                vmeshList,
                vmeshIndexMap,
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
                        || rd.MeshIndex >= vmeshList.Count
                        || !Rebuild.ModelSanitizer.IsValidConvexColliderMesh(vmeshList[rd.MeshIndex])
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
                        if (rd.MeshIndex < 0 || rd.MeshIndex >= vmeshList.Count || vmeshList[rd.MeshIndex] == null)
                            continue;
                        Bounds b = vmeshList[rd.MeshIndex].bounds;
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

            VulcanLog.Trace(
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
            List<Mesh> vmeshList,
            Dictionary<Mesh, int> vmeshIndexMap,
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
                    vmeshList,
                    vmeshIndexMap,
                    texCache,
                    runtimeTexSession,
                    modDependencies
                );
                CaptureCollidersOnTransform(current, partRoot, def, vmeshList, vmeshIndexMap);
            }
            else
            {
                CaptureCollidersOnTransform(current, partRoot, def, vmeshList, vmeshIndexMap);
            }

            for (int i = 0; i < current.childCount; i++)
            {
                WalkPartSubtree(
                    current.GetChild(i),
                    partRoot,
                    isPartRoot: false,
                    def,
                    technicolorOverrides,
                    vmeshList,
                    vmeshIndexMap,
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
            List<Mesh> vmeshList,
            Dictionary<Mesh, int> vmeshIndexMap,
            TextureLookupCache texCache,
            RuntimeTextureStore.CaptureSession runtimeTexSession,
            SortedSet<string> modDependencies
        )
        {
            MeshRenderer mr = target.GetComponent<MeshRenderer>();
            if (mr != null && mr.enabled)
            {
                MeshFilter mf = target.GetComponent<MeshFilter>();
                Mesh mesh = mf?.sharedMesh;
                if (mesh != null && mesh.vertexCount > 0)
                {
                    if (!mesh.isReadable)
                    {
                        VulcanLog.Warn($"Procedural part '{def.PartName}' mesh '{mesh.name}' is not readable; skipping.");
                    }
                    else
                    {
                        int meshIdx = AddOrGetMesh(mesh, vmeshList, vmeshIndexMap);
                        ComputeLocalPose(target, partRoot, out Vector3 lp, out Quaternion lr, out Vector3 ls);

                        var rdef = new ProceduralRendererDef
                        {
                            MeshIndex = meshIdx,
                            LocalPosition = lp,
                            LocalRotation = lr,
                            LocalScale = ls,
                            Layer = target.gameObject.layer,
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
            if (smr != null && smr.enabled)
            {
                bool hasBones = Rebuild.ModelSanitizer.UsesBoneSkinning(smr);
                var baked = new Mesh { name = smr.name + "_ProcBaked" };
                smr.BakeMesh(baked);
                if (baked.vertexCount > 0)
                {
                    int meshIdx = AddOrGetMesh(baked, vmeshList, vmeshIndexMap);
                    ComputeLocalPose(target, partRoot, out Vector3 lp, out Quaternion lr, out Vector3 ls);

                    // Bone-rigged BakeMesh already includes partRoot.lossyScale; cancel container scale to avoid double-scaling.
                    Vector3 bakedLocalScale = ls;
                    if (hasBones)
                    {
                        Vector3 pLossy = partRoot.lossyScale;
                        bakedLocalScale = new Vector3(
                            Mathf.Abs(pLossy.x) > 1e-6f ? 1f / pLossy.x : 1f,
                            Mathf.Abs(pLossy.y) > 1e-6f ? 1f / pLossy.y : 1f,
                            Mathf.Abs(pLossy.z) > 1e-6f ? 1f / pLossy.z : 1f
                        );
                    }

                    var rdef = new ProceduralRendererDef
                    {
                        MeshIndex = meshIdx,
                        LocalPosition = lp,
                        LocalRotation = lr,
                        LocalScale = bakedLocalScale,
                        Layer = target.gameObject.layer,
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
            List<Mesh> vmeshList,
            Dictionary<Mesh, int> vmeshIndexMap
        )
        {
            Collider[] cols = target.GetComponents<Collider>();
            for (int i = 0; i < cols.Length; i++)
            {
                Collider col = cols[i];
                // EditorLogic disables colliders while a subassembly is held on the cursor.
                if (col == null || col.isTrigger || col is WheelCollider)
                    continue;

                ComputeLocalPose(target, partRoot, out Vector3 lp, out Quaternion lr, out Vector3 ls);

                if (col is MeshCollider mc)
                {
                    if (mc.sharedMesh == null || !mc.sharedMesh.isReadable || mc.sharedMesh.vertexCount == 0)
                        continue;

                    int meshIdx = AddOrGetMesh(mc.sharedMesh, vmeshList, vmeshIndexMap);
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

        private static int AddOrGetMesh(Mesh mesh, List<Mesh> vmeshList, Dictionary<Mesh, int> indexMap)
        {
            if (indexMap.TryGetValue(mesh, out int existing))
                return existing;

            int idx = vmeshList.Count;
            vmeshList.Add(mesh);
            indexMap[mesh] = idx;
            return idx;
        }

        private static void ComputeLocalPose(
            Transform target,
            Transform partRoot,
            out Vector3 localPos,
            out Quaternion localRot,
            out Vector3 localScale
        )
        {
            localPos = partRoot.InverseTransformPoint(target.position);
            localRot = Quaternion.Inverse(partRoot.rotation) * target.rotation;

            Vector3 tLossy = target.lossyScale;
            Vector3 pLossy = partRoot.lossyScale;
            localScale = new Vector3(
                Mathf.Abs(pLossy.x) > 1e-6f ? tLossy.x / pLossy.x : tLossy.x,
                Mathf.Abs(pLossy.y) > 1e-6f ? tLossy.y / pLossy.y : tLossy.y,
                Mathf.Abs(pLossy.z) > 1e-6f ? tLossy.z / pLossy.z : tLossy.z
            );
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
