using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;
using Sinterweld.Core;
using Sinterweld.Runtime;

namespace Sinterweld.Rebuild
{
    internal struct DecalRendererBinding
    {
        public string IndexPath;
        public Matrix4x4 ProjectionMatrix;
        public Vector4 DecalNormal;
        public Vector4 DecalTangent;
        public int RenderQueue;
    }

    public class ModuleSinterweld : PartModule, IModuleInfo
    {
        private static readonly int ProjectionMatrixId = Shader.PropertyToID("_ProjectionMatrix");
        private static readonly int DecalNormalId = Shader.PropertyToID("_DecalNormal");
        private static readonly int DecalTangentId = Shader.PropertyToID("_DecalTangent");

        [KSPField]
        public int sourcePartCount = 0;

        [KSPField]
        public bool combineMeshes = true;

        [KSPField]
        public string meshFile = "";

        // Legacy field name preserved so parts welded with Vulcan continue loading.
        [KSPField]
        public string vmeshFile = "";

        internal string EffectiveMeshFile => !string.IsNullOrEmpty(meshFile) ? meshFile : vmeshFile;

        [KSPField]
        public string colliderMode = "Exact";

        [KSPField]
        public string editorCategories = "";

        internal List<LitRendererBinding> BuiltLitBindings { get; private set; }
        internal List<DecalRendererBinding> BuiltDecalBindings { get; private set; }

        private readonly List<Material> _ownedDecalMaterials = new List<Material>();
        private ConfigNode _pendingBlueprintNode;
        private bool _isBuilt;
        private string _cachedCategoriesRaw;
        private bool _categoriesParsed;
        private bool _includesSinterweldTab = true;
        private HashSet<PartCategories> _selectedStockCategories;

        internal bool HasLegacyCategories => string.IsNullOrWhiteSpace(editorCategories);

        internal bool IncludesSinterweldTab
        {
            get
            {
                EnsureCategoriesParsed();
                return _includesSinterweldTab;
            }
        }

        internal bool IncludesStockCategory(PartCategories category)
        {
            EnsureCategoriesParsed();
            return _selectedStockCategories != null && _selectedStockCategories.Contains(category);
        }

        private void EnsureCategoriesParsed()
        {
            string raw = editorCategories ?? "";
            if (_categoriesParsed && string.Equals(_cachedCategoriesRaw, raw, StringComparison.Ordinal))
                return;

            EditorCategoryCatalog.ParseCategories(
                raw,
                out _includesSinterweldTab,
                out _selectedStockCategories
            );
            _cachedCategoriesRaw = raw;
            _categoriesParsed = true;
        }

        public override void OnLoad(ConfigNode node)
        {
            base.OnLoad(node);

            if (part.partInfo?.partPrefab != null || _isBuilt)
                return;

            List<WeldSourceDef> sources = ParseSources(node);
            List<ProceduralSourceDef> procSources = ParseProceduralSources(node);
            List<DecalSourceDef> decalSources = ParseDecalSources(node);
            List<IntakeTransformDef> intakeTransforms = ParseIntakeTransforms(node);
            List<LiftTransformDef> liftTransforms = ParseLiftTransforms(node);

            if (sources.Count == 0 && procSources.Count == 0 && decalSources.Count == 0)
            {
                SinterweldLog.Warn($"ModuleSinterweld on '{part.name}' has no SOURCE, PROC_SOURCE, or DECAL_SOURCE entries.");
                return;
            }

            if (!TryResolveAllSources(sources, out Dictionary<string, AvailablePart> resolved))
            {
                _pendingBlueprintNode = node.CreateCopy();
                SinterweldDeferredLoader.Enqueue(this);
                return;
            }

            if (!SinterweldDeferredLoader.HasCompleted)
            {
                string missingShader = FindFirstMissingShader(sources, procSources, decalSources);
                if (missingShader != null)
                {
                    SinterweldLog.Info(
                        $"Deferring welded part '{part.partInfo?.name ?? part.name}' until MainMenu: shader '{missingShader}' is not loaded yet."
                    );
                    _pendingBlueprintNode = node.CreateCopy();
                    SinterweldDeferredLoader.Enqueue(this);
                    return;
                }
            }

            BuildPrefab(sources, procSources, decalSources, intakeTransforms, liftTransforms, resolved);
        }

        internal bool TryCompleteDeferredBuild()
        {
            if (_isBuilt || _pendingBlueprintNode == null || part == null)
                return true;

            List<WeldSourceDef> sources = ParseSources(_pendingBlueprintNode);
            List<ProceduralSourceDef> procSources = ParseProceduralSources(_pendingBlueprintNode);
            List<DecalSourceDef> decalSources = ParseDecalSources(_pendingBlueprintNode);
            List<IntakeTransformDef> intakeTransforms = ParseIntakeTransforms(_pendingBlueprintNode);
            List<LiftTransformDef> liftTransforms = ParseLiftTransforms(_pendingBlueprintNode);

            if (!TryResolveAllSources(sources, out Dictionary<string, AvailablePart> resolved))
                return false;

            BuildPrefab(sources, procSources, decalSources, intakeTransforms, liftTransforms, resolved);
            _pendingBlueprintNode = null;
            return true;
        }

        public override void OnStart(StartState state)
        {
            base.OnStart(state);
            enabled = false;
        }

        public override void OnStartFinished(StartState state)
        {
            base.OnStartFinished(state);
            ApplySpawnedDecalUniforms();
            enabled = false;
            isEnabled = false;
        }

        protected virtual void OnDestroy()
        {
            for (int i = 0; i < _ownedDecalMaterials.Count; i++)
            {
                if (_ownedDecalMaterials[i] != null)
                    Destroy(_ownedDecalMaterials[i]);
            }
            _ownedDecalMaterials.Clear();
        }

        private void ApplySpawnedDecalUniforms()
        {
            Part prefab = part?.partInfo?.partPrefab;
            ModuleSinterweld prefabWeld = prefab?.FindModuleImplementing<ModuleSinterweld>();
            List<DecalRendererBinding> bindings = prefabWeld?.BuiltDecalBindings;
            if (bindings == null || bindings.Count == 0)
                return;

            Transform modelRoot = part?.transform?.Find("model");
            Transform prefabModelRoot = prefab?.transform?.Find("model");
            if (modelRoot == null)
                return;

            for (int i = 0; i < bindings.Count; i++)
            {
                DecalRendererBinding b = bindings[i];
                Transform t = ResolveIndexPath(modelRoot, b.IndexPath);
                Renderer rend = t?.GetComponent<Renderer>();
                if (rend == null)
                    continue;

                Material[] mats = rend.sharedMaterials;
                if (mats == null || mats.Length == 0 || mats[0] == null)
                    continue;

                Renderer prefabRend =
                    prefabModelRoot != null
                        ? ResolveIndexPath(prefabModelRoot, b.IndexPath)?.GetComponent<Renderer>()
                        : null;
                Material prefabMat =
                    prefabRend?.sharedMaterials != null && prefabRend.sharedMaterials.Length > 0
                        ? prefabRend.sharedMaterials[0]
                        : null;

                Material mat = mats[0];
                if (prefabMat != null && ReferenceEquals(mat, prefabMat))
                {
                    mat = new Material(mat);
                    _ownedDecalMaterials.Add(mat);
                    mats[0] = mat;
                    rend.sharedMaterials = mats;
                }

                // Re-apply non-Properties projection uniforms after MaterialColorUpdater clones Renderer.materials.
                mat.SetMatrix(ProjectionMatrixId, b.ProjectionMatrix);
                mat.SetVector(DecalNormalId, b.DecalNormal);
                mat.SetVector(DecalTangentId, b.DecalTangent);
                mat.renderQueue = b.RenderQueue;
                mat.SetShaderPassEnabled("SHADOWCASTER", false);
            }
        }

        private void BuildPrefab(
            List<WeldSourceDef> sources,
            List<ProceduralSourceDef> procSources,
            List<DecalSourceDef> decalSources,
            List<IntakeTransformDef> intakeTransforms,
            List<LiftTransformDef> liftTransforms,
            Dictionary<string, AvailablePart> resolvedSources
        )
        {
            string ownerName = part.partInfo?.name ?? part.name;
            Transform modelTransform = part.transform.Find("model");
            if (modelTransform == null)
            {
                var modelGo = new GameObject("model");
                modelTransform = modelGo.transform;
                modelTransform.SetParent(part.transform, worldPositionStays: false);
            }

            ClearChildrenImmediate(modelTransform);

            var materialCache = new Dictionary<string, Material>(StringComparer.Ordinal);
            var runtimeTexCache = new Dictionary<string, Texture2D>(StringComparer.Ordinal);
            var litRenderers = new Dictionary<Renderer, LitColorPair>();

            SinterweldLog.Trace(
                $"ModuleSinterweld.BuildPrefab('{ownerName}'): sources={sources.Count}, proc={procSources.Count}, decals={decalSources.Count}"
            );
            for (int i = 0; i < sources.Count; i++)
            {
                WeldSourceDef src = sources[i];
                if (!resolvedSources.TryGetValue(src.PartName, out AvailablePart ap) || ap?.partPrefab == null)
                {
                    SinterweldLog.Error($"'{ownerName}': missing source part prefab '{src.PartName}'.");
                    continue;
                }

                SinterweldLog.Trace($"BuildPrefab: AttachSource[{i}] '{src.PartName}'");
                AttachSource(modelTransform, src, ap.partPrefab, i, ownerName, materialCache, runtimeTexCache, litRenderers);
            }

            List<Mesh> procMeshes = null;
            if (procSources.Count > 0 || decalSources.Count > 0)
                procMeshes = LoadProceduralMeshes(ownerName);

            if (procSources.Count > 0 && procMeshes != null)
            {
                SinterweldLog.Trace($"BuildPrefab: AttachProceduralSources ({procSources.Count})");
                AttachProceduralSources(modelTransform, procSources, procMeshes, ownerName, materialCache, runtimeTexCache);
            }

            if (combineMeshes)
            {
                SinterweldLog.Trace("BuildPrefab: MeshBatcher.BatchModel");
                MeshBatcher.BatchModel(modelTransform, ownerName, litRenderers);
            }

            ColliderMode parsedColliderMode = ParseColliderMode(colliderMode);
            if (parsedColliderMode != ColliderMode.Exact)
            {
                SinterweldLog.Trace($"BuildPrefab: ModelSanitizer.SimplifyColliders ({parsedColliderMode})");
                ModelSanitizer.SimplifyColliders(modelTransform, parsedColliderMode, ownerName);
            }

            foreach (Material patched in materialCache.Values)
                SinterweldRegistry.RegisterOwnedAsset(ownerName, patched);

            SinterweldLog.Trace("BuildPrefab: ModelSanitizer.PruneEmptyTransforms");
            ModelSanitizer.PruneEmptyTransforms(modelTransform);

            // Resolve lit child-index paths after batching, collider simplification, and pruning.
            BuiltLitBindings = BuildLitBindings(modelTransform, litRenderers);

            // Attach decals after batching and pruning so child indices stay final and decals are never batched.
            BuiltDecalBindings =
                decalSources.Count > 0 && procMeshes != null
                    ? AttachDecalSources(modelTransform, decalSources, procMeshes, ownerName, runtimeTexCache)
                    : null;

            // Attach synthetic intake/lift transforms last so pruning skips them and earlier indices stay valid.
            AttachIntakeTransforms(modelTransform, intakeTransforms);
            AttachLiftTransforms(modelTransform, liftTransforms);

            SinterweldLog.Trace(
                $"BuildPrefab: done (litBindings={BuiltLitBindings?.Count ?? 0}, decalBindings={BuiltDecalBindings?.Count ?? 0})"
            );
            _isBuilt = true;
        }

        private static void AttachLiftTransforms(
            Transform modelRoot,
            List<LiftTransformDef> liftTransforms
        )
        {
            if (liftTransforms == null || liftTransforms.Count == 0)
                return;

            for (int i = 0; i < liftTransforms.Count; i++)
            {
                LiftTransformDef def = liftTransforms[i];
                if (string.IsNullOrEmpty(def.Name))
                    continue;

                var go = new GameObject(def.Name);
                go.transform.SetParent(modelRoot, worldPositionStays: false);
                go.transform.localPosition = def.Position;
                go.transform.localRotation = Capture.ModuleAggregator.BuildLiftTransformRotation(def.Normal);
                go.transform.localScale = Vector3.one;
            }
        }

        private static void AttachIntakeTransforms(
            Transform modelRoot,
            List<IntakeTransformDef> intakeTransforms
        )
        {
            if (intakeTransforms == null || intakeTransforms.Count == 0)
                return;

            for (int i = 0; i < intakeTransforms.Count; i++)
            {
                IntakeTransformDef def = intakeTransforms[i];
                if (string.IsNullOrEmpty(def.Name))
                    continue;

                var go = new GameObject(def.Name);
                go.transform.SetParent(modelRoot, worldPositionStays: false);
                go.transform.localPosition = def.Position;
                Vector3 fwd = def.Forward.sqrMagnitude > 1e-8f ? def.Forward.normalized : Vector3.up;
                Vector3 upRef = Mathf.Abs(Vector3.Dot(fwd, Vector3.up)) > 0.99f ? Vector3.forward : Vector3.up;
                go.transform.localRotation = Quaternion.LookRotation(fwd, upRef);
                go.transform.localScale = Vector3.one;
            }
        }

        private static ColliderMode ParseColliderMode(string value)
        {
            if (
                !string.IsNullOrEmpty(value)
                && Enum.TryParse(value, ignoreCase: true, out ColliderMode parsed)
            )
            {
                return parsed;
            }
            return ColliderMode.Exact;
        }

        private static void AttachSource(
            Transform weldModelRoot,
            WeldSourceDef source,
            Part sourcePrefab,
            int index,
            string ownerPartName,
            Dictionary<string, Material> materialCache,
            Dictionary<string, Texture2D> runtimeTexCache,
            Dictionary<Renderer, LitColorPair> litRenderers
        )
        {
            Transform sourcePrefabModel = sourcePrefab.transform.Find("model");
            if (sourcePrefabModel == null)
            {
                SinterweldLog.Warn($"'{ownerPartName}': source '{source.PartName}' prefab has no 'model' transform.");
                return;
            }

            var container = new GameObject($"v_{index}_{source.PartName}");
            container.transform.SetParent(weldModelRoot, worldPositionStays: false);
            container.transform.localPosition = source.Position;
            container.transform.localRotation = source.Rotation;
            container.transform.localScale = source.Scale;

            GameObject clonedModelGo = Instantiate(
                sourcePrefabModel.gameObject,
                container.transform,
                worldPositionStays: false
            );
            clonedModelGo.name = "model";
            clonedModelGo.SetActive(true);
            clonedModelGo.transform.localPosition = source.ModelPosition;
            clonedModelGo.transform.localRotation = source.ModelRotation;
            clonedModelGo.transform.localScale = source.ModelScale;

            // Replay diffs before destroying inactive objects so child-index paths match the prefab.
            ApplyShownPaths(clonedModelGo.transform, source.ShownPaths);
            ApplyTransformOverrides(clonedModelGo.transform, source.TransformOverrides);
            ApplyBlendShapeOverrides(clonedModelGo.transform, source.BlendShapeOverrides);
            ApplyShadowOverrides(clonedModelGo.transform, source.ShadowOverrides);
            ApplyMaterialOverrides(clonedModelGo.transform, source.MaterialOverrides, ownerPartName, materialCache, runtimeTexCache);
            RegisterLitRenderers(clonedModelGo.transform, source.LitRenderers, litRenderers);
            ApplyEnabledRenderers(clonedModelGo.transform, source.EnabledRendererPaths);
            ApplyDisabledRenderers(clonedModelGo.transform, source.DisabledRendererPaths);
            ApplyEnabledColliders(clonedModelGo.transform, source.EnabledColliderPaths);
            ApplyDisabledColliders(clonedModelGo.transform, source.DisabledColliderPaths);
            ApplyHiddenPaths(clonedModelGo.transform, source.HiddenPaths);

            ModelSanitizer.Sanitize(container.transform, ownerPartName, litRenderers);
        }

        private List<Mesh> LoadProceduralMeshes(string ownerPartName)
        {
            string activeMeshFile = EffectiveMeshFile;
            if (string.IsNullOrEmpty(activeMeshFile))
            {
                SinterweldLog.Error($"'{ownerPartName}': has procedural/decal sources but no meshFile specified.");
                return null;
            }

            string meshPath = SinterweldRegistry.ResolvePartMeshAbsPath(activeMeshFile);
            List<Mesh> meshes;
            try
            {
                meshes = ProceduralMeshCodec.Load(meshPath);
            }
            catch (Exception ex)
            {
                SinterweldLog.Exception($"'{ownerPartName}': failed to load meshes from '{meshPath}'", ex);
                return null;
            }

            if (meshes == null || meshes.Count == 0)
            {
                SinterweldLog.Error($"'{ownerPartName}': mesh file '{meshPath}' is missing or empty.");
                return null;
            }

            for (int i = 0; i < meshes.Count; i++)
                SinterweldRegistry.RegisterOwnedMesh(ownerPartName, meshes[i]);

            return meshes;
        }

        private static List<DecalRendererBinding> AttachDecalSources(
            Transform weldModelRoot,
            List<DecalSourceDef> decalSources,
            List<Mesh> meshes,
            string ownerPartName,
            Dictionary<string, Texture2D> runtimeTexCache
        )
        {
            var bindings = new List<DecalRendererBinding>(decalSources.Count);

            for (int i = 0; i < decalSources.Count; i++)
            {
                DecalSourceDef ds = decalSources[i];
                if (
                    ds.MeshIndex < 0
                    || ds.MeshIndex >= meshes.Count
                    || meshes[ds.MeshIndex] == null
                    || ds.Material == null
                )
                {
                    continue;
                }

                Shader shader = ShaderResolver.Find(ds.Material.ShaderName);
                if (shader == null)
                {
                    SinterweldLog.Warn(
                        $"'{ownerPartName}': ConformalDecals shader '{ds.Material.ShaderName}' not found; skipping decal."
                    );
                    continue;
                }

                var mat = new Material(shader);
                ApplyMaterialProperties(mat, ds.Material, ownerPartName, runtimeTexCache);
                mat.SetMatrix(ProjectionMatrixId, ds.ProjectionMatrix);
                mat.SetVector(DecalNormalId, ds.DecalNormal);
                mat.SetVector(DecalTangentId, ds.DecalTangent);
                mat.renderQueue = ds.RenderQueue;
                mat.SetShaderPassEnabled("SHADOWCASTER", false);
                SinterweldRegistry.RegisterOwnedAsset(ownerPartName, mat);

                var dgo = new GameObject($"swd_{i}_{ds.PartName}");
                dgo.layer = ModelSanitizer.SanitizeVisualLayer(ds.Layer);
                dgo.tag = "Icon_Hidden";
                dgo.transform.SetParent(weldModelRoot, worldPositionStays: false);
                dgo.transform.localPosition = ds.LocalPosition;
                dgo.transform.localRotation = ds.LocalRotation;
                dgo.transform.localScale = ds.LocalScale;

                MeshFilter mf = dgo.AddComponent<MeshFilter>();
                mf.sharedMesh = meshes[ds.MeshIndex];

                MeshRenderer mr = dgo.AddComponent<MeshRenderer>();
                mr.sharedMaterial = mat;
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = true;

                string idxPath = ComputeIndexPath(dgo.transform, weldModelRoot);
                if (idxPath != null)
                {
                    bindings.Add(
                        new DecalRendererBinding
                        {
                            IndexPath = idxPath,
                            ProjectionMatrix = ds.ProjectionMatrix,
                            DecalNormal = ds.DecalNormal,
                            DecalTangent = ds.DecalTangent,
                            RenderQueue = ds.RenderQueue,
                        }
                    );
                }
            }

            return bindings.Count > 0 ? bindings : null;
        }

        private void AttachProceduralSources(
            Transform weldModelRoot,
            List<ProceduralSourceDef> procSources,
            List<Mesh> meshes,
            string ownerPartName,
            Dictionary<string, Material> materialCache,
            Dictionary<string, Texture2D> runtimeTexCache
        )
        {
            int replacedCoplanarColliders = 0;
            for (int p = 0; p < procSources.Count; p++)
            {
                ProceduralSourceDef ps = procSources[p];
                var container = new GameObject($"swp_{p}_{ps.PartName}");
                container.transform.SetParent(weldModelRoot, worldPositionStays: false);
                container.transform.localPosition = ps.Position;
                container.transform.localRotation = ps.Rotation;
                container.transform.localScale = ps.Scale;

                for (int r = 0; r < ps.Renderers.Count; r++)
                {
                    ProceduralRendererDef rd = ps.Renderers[r];
                    if (rd.MeshIndex < 0 || rd.MeshIndex >= meshes.Count || meshes[rd.MeshIndex] == null)
                        continue;

                    var rgo = new GameObject($"pr_{r}");
                    rgo.layer = ModelSanitizer.SanitizeVisualLayer(rd.Layer);
                    rgo.transform.SetParent(container.transform, worldPositionStays: false);
                    rgo.transform.localPosition = rd.LocalPosition;
                    rgo.transform.localRotation = rd.LocalRotation;
                    rgo.transform.localScale = rd.LocalScale;

                    MeshFilter mf = rgo.AddComponent<MeshFilter>();
                    mf.sharedMesh = meshes[rd.MeshIndex];

                    MeshRenderer mr = rgo.AddComponent<MeshRenderer>();
                    mr.shadowCastingMode = rd.ShadowMode;
                    mr.receiveShadows = rd.ReceiveShadows;

                    if (rd.Materials.Count > 0)
                    {
                        var mats = new Material[rd.Materials.Count];
                        for (int m = 0; m < rd.Materials.Count; m++)
                            mats[m] = GetOrCreateFullMaterial(rd.Materials[m], ownerPartName, materialCache, runtimeTexCache);
                        mr.sharedMaterials = mats;
                    }
                }

                for (int c = 0; c < ps.Colliders.Count; c++)
                {
                    ProceduralColliderDef cd = ps.Colliders[c];
                    var cgo = new GameObject($"pc_{c}");
                    cgo.transform.SetParent(container.transform, worldPositionStays: false);
                    cgo.transform.localPosition = cd.LocalPosition;
                    cgo.transform.localRotation = cd.LocalRotation;
                    cgo.transform.localScale = cd.LocalScale;

                    if (cd.Kind == "Mesh")
                    {
                        if (cd.MeshIndex >= 0 && cd.MeshIndex < meshes.Count && meshes[cd.MeshIndex] != null)
                        {
                            Mesh colMesh = meshes[cd.MeshIndex];
                            if (ModelSanitizer.IsValidConvexColliderMesh(colMesh))
                            {
                                MeshCollider mc = cgo.AddComponent<MeshCollider>();
                                mc.sharedMesh = colMesh;
                                mc.convex = true;
                            }
                            else
                            {
                                // Replace degenerate mesh colliders to avoid QuickHull failures and ground-check teleports.
                                Bounds b = colMesh.bounds;
                                Vector3 axisScale = ModelSanitizer.ComputeEffectiveAxisScale(cgo.transform);
                                if (Vector3.Scale(b.size, axisScale).sqrMagnitude > 1e-6f)
                                {
                                    BoxCollider bc = cgo.AddComponent<BoxCollider>();
                                    bc.center = b.center;
                                    bc.size = ModelSanitizer.ComputeSafeLocalBoxSize(b.size, axisScale);
                                }
                                replacedCoplanarColliders++;
                            }
                        }
                    }
                    else if (cd.Kind == "Box")
                    {
                        BoxCollider bc = cgo.AddComponent<BoxCollider>();
                        bc.center = cd.Center;
                        bc.size = cd.Size;
                    }
                    else if (cd.Kind == "Sphere")
                    {
                        SphereCollider sc = cgo.AddComponent<SphereCollider>();
                        sc.center = cd.Center;
                        sc.radius = cd.Radius;
                    }
                    else if (cd.Kind == "Capsule")
                    {
                        CapsuleCollider cc = cgo.AddComponent<CapsuleCollider>();
                        cc.center = cd.Center;
                        cc.radius = cd.Radius;
                        cc.height = cd.Height;
                        cc.direction = cd.Direction;
                    }
                }
            }

            if (replacedCoplanarColliders > 0)
            {
                SinterweldLog.Info(
                    $"Replaced {replacedCoplanarColliders} coplanar procedural MeshCollider(s) with BoxCollider(s) for '{ownerPartName}'."
                );
            }
        }

        private static Material GetOrCreateFullMaterial(
            MaterialOverrideDef ov,
            string ownerPartName,
            Dictionary<string, Material> materialCache,
            Dictionary<string, Texture2D> runtimeTexCache
        )
        {
            string key = "FULL|" + BuildMaterialCacheKey(null, ov);
            if (materialCache.TryGetValue(key, out Material cached))
                return cached;

            Shader shader = ShaderResolver.Find(ov.ShaderName);
            if (shader == null)
            {
                if (!string.IsNullOrEmpty(ov.ShaderName))
                {
                    SinterweldLog.Warn(
                        $"'{ownerPartName}': shader '{ov.ShaderName}' not found; falling back to KSP/Diffuse."
                    );
                }
                shader = ShaderResolver.Find("KSP/Diffuse");
            }
            var mat = new Material(shader);
            ApplyMaterialProperties(mat, ov, ownerPartName, runtimeTexCache);
            materialCache[key] = mat;
            return mat;
        }

        private static void RegisterLitRenderers(
            Transform modelRoot,
            List<LitRendererDef> litDefs,
            Dictionary<Renderer, LitColorPair> litRenderers
        )
        {
            for (int i = 0; i < litDefs.Count; i++)
            {
                LitRendererDef ld = litDefs[i];
                Transform target = ResolveIndexPath(modelRoot, ld.Path);
                Renderer rend = target?.GetComponent<Renderer>();
                if (rend == null)
                    continue;

                litRenderers[rend] = new LitColorPair
                {
                    OnColor = ld.OnColor,
                    OffColor = ld.OffColor,
                };
            }
        }

        private static List<LitRendererBinding> BuildLitBindings(
            Transform modelRoot,
            Dictionary<Renderer, LitColorPair> litRenderers
        )
        {
            if (litRenderers.Count == 0)
                return null;

            var list = new List<LitRendererBinding>(litRenderers.Count);
            foreach (var kvp in litRenderers)
            {
                Renderer rend = kvp.Key;
                if (rend == null || !rend.enabled || !rend.gameObject.activeSelf)
                    continue;

                string idxPath = ComputeIndexPath(rend.transform, modelRoot);
                if (idxPath == null)
                    continue;

                list.Add(
                    new LitRendererBinding
                    {
                        IndexPath = idxPath,
                        OnColor = kvp.Value.OnColor,
                        OffColor = kvp.Value.OffColor,
                    }
                );
            }
            return list.Count > 0 ? list : null;
        }

        private static string ComputeIndexPath(Transform target, Transform ancestor)
        {
            if (target == ancestor)
                return "";

            var indices = new List<int>(8);
            Transform cur = target;
            while (cur != null && cur != ancestor)
            {
                indices.Add(cur.GetSiblingIndex());
                cur = cur.parent;
            }

            if (cur != ancestor)
                return null;

            indices.Reverse();
            var sb = new StringBuilder(indices.Count * 3);
            for (int i = 0; i < indices.Count; i++)
            {
                if (i > 0)
                    sb.Append('/');
                sb.Append(indices[i].ToString(CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        private static void ApplyTransformOverrides(
            Transform modelRoot,
            List<TransformOverrideDef> overrides
        )
        {
            for (int i = 0; i < overrides.Count; i++)
            {
                TransformOverrideDef ov = overrides[i];
                Transform target = ResolveIndexPath(modelRoot, ov.Path);
                if (target == null)
                    continue;

                if (ov.HasPosition)
                    target.localPosition = ov.Position;
                if (ov.HasRotation)
                    target.localRotation = ov.Rotation;
                if (ov.HasScale)
                    target.localScale = ov.Scale;
            }
        }

        private static void ApplyBlendShapeOverrides(
            Transform modelRoot,
            List<BlendShapeOverrideDef> overrides
        )
        {
            for (int i = 0; i < overrides.Count; i++)
            {
                BlendShapeOverrideDef ov = overrides[i];
                Transform target = ResolveIndexPath(modelRoot, ov.Path);
                SkinnedMeshRenderer smr = target?.GetComponent<SkinnedMeshRenderer>();
                if (smr == null || smr.sharedMesh == null)
                    continue;

                int shapeCount = smr.sharedMesh.blendShapeCount;
                for (int w = 0; w < ov.Weights.Count; w++)
                {
                    int idx = ov.Weights[w].Key;
                    if (idx >= 0 && idx < shapeCount)
                        smr.SetBlendShapeWeight(idx, ov.Weights[w].Value);
                }
            }
        }

        private static void ApplyShadowOverrides(
            Transform modelRoot,
            List<ShadowOverrideDef> overrides
        )
        {
            for (int i = 0; i < overrides.Count; i++)
            {
                ShadowOverrideDef ov = overrides[i];
                Transform target = ResolveIndexPath(modelRoot, ov.Path);
                Renderer rend = target?.GetComponent<Renderer>();
                if (rend == null)
                    continue;

                rend.shadowCastingMode = ov.ShadowMode;
                rend.receiveShadows = ov.ReceiveShadows;
            }
        }

        private static void ApplyMaterialOverrides(
            Transform modelRoot,
            List<MaterialOverrideDef> overrides,
            string ownerPartName,
            Dictionary<string, Material> materialCache,
            Dictionary<string, Texture2D> runtimeTexCache
        )
        {
            for (int i = 0; i < overrides.Count; i++)
            {
                MaterialOverrideDef ov = overrides[i];
                Transform target = ResolveIndexPath(modelRoot, ov.Path);
                if (target == null)
                    continue;

                Renderer rend = target.GetComponent<Renderer>();
                if (rend == null)
                    continue;

                Material[] sharedMats = rend.sharedMaterials;
                if (sharedMats == null || ov.SlotIndex < 0 || ov.SlotIndex >= sharedMats.Length)
                    continue;

                Material baseMat = sharedMats[ov.SlotIndex];
                if (baseMat == null)
                    continue;

                string cacheKey = BuildMaterialCacheKey(baseMat, ov);
                if (!materialCache.TryGetValue(cacheKey, out Material patchedMat))
                {
                    patchedMat = CreatePatchedMaterial(baseMat, ov, ownerPartName, runtimeTexCache);
                    materialCache[cacheKey] = patchedMat;
                }

                sharedMats[ov.SlotIndex] = patchedMat;
                rend.sharedMaterials = sharedMats;
            }
        }

        private static Material CreatePatchedMaterial(
            Material baseMat,
            MaterialOverrideDef ov,
            string ownerPartName,
            Dictionary<string, Texture2D> runtimeTexCache
        )
        {
            var mat = new Material(baseMat);

            if (!string.IsNullOrEmpty(ov.ShaderName))
            {
                Shader shader = ShaderResolver.Find(ov.ShaderName);
                if (shader != null)
                    mat.shader = shader;
                else
                    SinterweldLog.Warn($"Shader '{ov.ShaderName}' not found while rebuilding welded material.");
            }

            ApplyMaterialProperties(mat, ov, ownerPartName, runtimeTexCache);
            return mat;
        }

        private static void ApplyMaterialProperties(
            Material mat,
            MaterialOverrideDef ov,
            string ownerPartName,
            Dictionary<string, Texture2D> runtimeTexCache
        )
        {
            if (ov.KeywordsChanged)
                ApplyShaderKeywords(mat, ov.Keywords);

            if (ov.RenderQueue >= 0)
                mat.renderQueue = ov.RenderQueue;

            GameDatabase gdb = GameDatabase.Instance;
            for (int i = 0; i < ov.Textures.Count; i++)
            {
                TextureOverrideDef t = ov.Textures[i];
                if (!mat.HasProperty(t.Property))
                    continue;

                if (!string.IsNullOrEmpty(t.Url))
                {
                    if (t.Url == TextureOverrideDef.NullMarker)
                    {
                        mat.SetTexture(t.Property, null);
                    }
                    else if (RuntimeTextureStore.IsRuntimeMarker(t.Url))
                    {
                        string shaderName = mat.shader?.name;
                        bool isLinear = RuntimeTextureStore.IsLinearTextureProperty(t.Property, shaderName);
                        bool clampWrap =
                            !string.IsNullOrEmpty(shaderName)
                            && shaderName.StartsWith("ConformalDecals/", StringComparison.OrdinalIgnoreCase);
                        Texture2D rtTex = RuntimeTextureStore.ResolveRuntimeTexture(
                            t.Url,
                            isLinear,
                            ownerPartName,
                            runtimeTexCache,
                            clampWrap
                        );
                        if (rtTex != null)
                            mat.SetTexture(t.Property, rtTex);
                    }
                    else if (gdb != null)
                    {
                        bool requestNormalMap = t.IsNormalMap && IsNormalMapProperty(t.Property);
                        Texture tex = ResolveDatabaseTexture(gdb, t.Url, requestNormalMap);
                        if (tex != null)
                            mat.SetTexture(t.Property, tex);
                        else
                            SinterweldLog.Warn($"Texture '{t.Url}' not found in GameDatabase for property '{t.Property}'.");
                    }
                }

                if (t.HasScaleOffset)
                {
                    mat.SetTextureScale(t.Property, t.Scale);
                    mat.SetTextureOffset(t.Property, t.Offset);
                }
            }

            for (int i = 0; i < ov.Floats.Count; i++)
            {
                FloatOverrideDef f = ov.Floats[i];
                if (mat.HasProperty(f.Property))
                    mat.SetFloat(f.Property, f.Value);
            }

            for (int i = 0; i < ov.Colors.Count; i++)
            {
                ColorOverrideDef c = ov.Colors[i];
                if (mat.HasProperty(c.Property))
                    mat.SetColor(c.Property, c.Value);
            }

            for (int i = 0; i < ov.Vectors.Count; i++)
            {
                VectorOverrideDef v = ov.Vectors[i];
                if (mat.HasProperty(v.Property))
                    mat.SetVector(v.Property, v.Value);
            }
        }

        // Toggle keywords individually via EnableKeyword/DisableKeyword so Unity 6's LocalKeyword table
        // binds variants cleanly (matching TexturesUnlimited's pipeline instead of legacy shaderKeywords[]).
        private static void ApplyShaderKeywords(Material mat, List<string> targetKeywords)
        {
            string[] existing = mat.shaderKeywords;
            if (existing != null && existing.Length > 0)
            {
                var wanted = new HashSet<string>(targetKeywords, StringComparer.Ordinal);
                for (int i = 0; i < existing.Length; i++)
                {
                    string kw = existing[i];
                    if (!string.IsNullOrEmpty(kw) && !wanted.Contains(kw))
                        mat.DisableKeyword(kw);
                }
            }

            for (int i = 0; i < targetKeywords.Count; i++)
            {
                string kw = targetKeywords[i];
                if (!string.IsNullOrEmpty(kw))
                    mat.EnableKeyword(kw);
            }
        }

        private static bool IsNormalMapProperty(string propertyName)
        {
            if (string.IsNullOrEmpty(propertyName))
                return false;
            return propertyName.IndexOf("Bump", StringComparison.OrdinalIgnoreCase) >= 0
                || propertyName.IndexOf("Normal", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static Texture ResolveDatabaseTexture(
            GameDatabase gdb,
            string url,
            bool requestNormalMap
        )
        {
            if (requestNormalMap)
                return gdb.GetTexture(url, asNormalMap: true);

            GameDatabase.TextureInfo info = gdb.GetTextureInfo(url);
            return info != null ? info.texture : gdb.GetTexture(url, asNormalMap: false);
        }

        private static string BuildMaterialCacheKey(Material baseMat, MaterialOverrideDef ov)
        {
            var sb = new StringBuilder(128);
            sb.Append(baseMat != null ? baseMat.GetInstanceID() : 0);
            sb.Append('|').Append(ov.ShaderName ?? "");
            if (ov.RenderQueue >= 0)
                sb.Append("|RQ:").Append(ov.RenderQueue);
            if (ov.KeywordsChanged)
            {
                sb.Append("|KW:");
                for (int i = 0; i < ov.Keywords.Count; i++)
                    sb.Append(ov.Keywords[i]).Append(';');
            }
            for (int i = 0; i < ov.Textures.Count; i++)
            {
                TextureOverrideDef t = ov.Textures[i];
                sb.Append("|T:").Append(t.Property).Append('=').Append(t.Url ?? "").Append(t.IsNormalMap ? ":N" : ":D");
                if (t.HasScaleOffset)
                    sb.Append('@').Append(ConfigFormat.Vec2(t.Scale)).Append('/').Append(ConfigFormat.Vec2(t.Offset));
            }
            for (int i = 0; i < ov.Floats.Count; i++)
                sb.Append("|F:").Append(ov.Floats[i].Property).Append('=').Append(ConfigFormat.Float(ov.Floats[i].Value));
            for (int i = 0; i < ov.Colors.Count; i++)
                sb.Append("|C:").Append(ov.Colors[i].Property).Append('=').Append(ConfigFormat.Color(ov.Colors[i].Value));
            for (int i = 0; i < ov.Vectors.Count; i++)
                sb.Append("|V:").Append(ov.Vectors[i].Property).Append('=').Append(ConfigFormat.Vec4(ov.Vectors[i].Value));
            return sb.ToString();
        }

        private static void ApplyShownPaths(Transform modelRoot, List<string> paths)
        {
            for (int i = 0; i < paths.Count; i++)
            {
                Transform target = ResolveIndexPath(modelRoot, paths[i]);
                if (target != null && target != modelRoot)
                    target.gameObject.SetActive(true);
            }
        }

        private static void ApplyEnabledRenderers(Transform modelRoot, List<string> paths)
        {
            for (int i = 0; i < paths.Count; i++)
            {
                Transform target = ResolveIndexPath(modelRoot, paths[i]);
                Renderer rend = target?.GetComponent<Renderer>();
                if (rend != null)
                    rend.enabled = true;
            }
        }

        private static void ApplyDisabledRenderers(Transform modelRoot, List<string> paths)
        {
            for (int i = 0; i < paths.Count; i++)
            {
                Transform target = ResolveIndexPath(modelRoot, paths[i]);
                Renderer rend = target?.GetComponent<Renderer>();
                if (rend != null)
                    rend.enabled = false;
            }
        }

        private static void ApplyEnabledColliders(Transform modelRoot, List<string> paths)
        {
            for (int i = 0; i < paths.Count; i++)
            {
                Transform target = ResolveIndexPath(modelRoot, paths[i]);
                Collider col = target?.GetComponent<Collider>();
                if (col != null)
                    col.enabled = true;
            }
        }

        private static void ApplyDisabledColliders(Transform modelRoot, List<string> paths)
        {
            for (int i = 0; i < paths.Count; i++)
            {
                Transform target = ResolveIndexPath(modelRoot, paths[i]);
                Collider col = target?.GetComponent<Collider>();
                if (col != null)
                    col.enabled = false;
            }
        }

        private static void ApplyHiddenPaths(Transform modelRoot, List<string> paths)
        {
            for (int i = 0; i < paths.Count; i++)
            {
                Transform target = ResolveIndexPath(modelRoot, paths[i]);
                if (target != null && target != modelRoot)
                    target.gameObject.SetActive(false);
            }
        }

        private static Transform ResolveIndexPath(Transform root, string path)
        {
            if (string.IsNullOrEmpty(path))
                return root;

            Transform current = root;
            string[] segments = path.Split('/');
            for (int i = 0; i < segments.Length; i++)
            {
                if (
                    !int.TryParse(
                        segments[i],
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out int childIdx
                    )
                )
                    return null;

                if (childIdx < 0 || childIdx >= current.childCount)
                    return null;

                current = current.GetChild(childIdx);
            }
            return current;
        }

        private static List<WeldSourceDef> ParseSources(ConfigNode node)
        {
            ConfigNode[] sourceNodes = node.GetNodes("SOURCE");
            var list = new List<WeldSourceDef>(sourceNodes.Length);
            for (int i = 0; i < sourceNodes.Length; i++)
                list.Add(WeldSourceDef.Load(sourceNodes[i]));
            return list;
        }

        private static List<ProceduralSourceDef> ParseProceduralSources(ConfigNode node)
        {
            ConfigNode[] procNodes = node.GetNodes("PROC_SOURCE");
            var list = new List<ProceduralSourceDef>(procNodes.Length);
            for (int i = 0; i < procNodes.Length; i++)
                list.Add(ProceduralSourceDef.Load(procNodes[i]));
            return list;
        }

        private static List<DecalSourceDef> ParseDecalSources(ConfigNode node)
        {
            ConfigNode[] decalNodes = node.GetNodes("DECAL_SOURCE");
            var list = new List<DecalSourceDef>(decalNodes.Length);
            for (int i = 0; i < decalNodes.Length; i++)
                list.Add(DecalSourceDef.Load(decalNodes[i]));
            return list;
        }

        private static List<IntakeTransformDef> ParseIntakeTransforms(ConfigNode node)
        {
            ConfigNode[] intakeNodes = node.GetNodes("INTAKE_TRANSFORM");
            var list = new List<IntakeTransformDef>(intakeNodes.Length);
            for (int i = 0; i < intakeNodes.Length; i++)
                list.Add(IntakeTransformDef.Load(intakeNodes[i]));
            return list;
        }

        private static List<LiftTransformDef> ParseLiftTransforms(ConfigNode node)
        {
            ConfigNode[] liftNodes = node.GetNodes("LIFT_TRANSFORM");
            var list = new List<LiftTransformDef>(liftNodes.Length);
            for (int i = 0; i < liftNodes.Length; i++)
                list.Add(LiftTransformDef.Load(liftNodes[i]));
            return list;
        }

        private static string FindFirstMissingShader(
            List<WeldSourceDef> sources,
            List<ProceduralSourceDef> procSources,
            List<DecalSourceDef> decalSources
        )
        {
            var checkedNames = new HashSet<string>(StringComparer.Ordinal);

            for (int i = 0; i < sources.Count; i++)
            {
                List<MaterialOverrideDef> overrides = sources[i].MaterialOverrides;
                for (int j = 0; j < overrides.Count; j++)
                {
                    string name = overrides[j].ShaderName;
                    if (!string.IsNullOrEmpty(name) && checkedNames.Add(name) && ShaderResolver.Find(name) == null)
                        return name;
                }
            }

            for (int i = 0; i < procSources.Count; i++)
            {
                List<ProceduralRendererDef> renderers = procSources[i].Renderers;
                for (int j = 0; j < renderers.Count; j++)
                {
                    List<MaterialOverrideDef> mats = renderers[j].Materials;
                    for (int k = 0; k < mats.Count; k++)
                    {
                        string name = mats[k].ShaderName;
                        if (!string.IsNullOrEmpty(name) && checkedNames.Add(name) && ShaderResolver.Find(name) == null)
                            return name;
                    }
                }
            }

            for (int i = 0; i < decalSources.Count; i++)
            {
                string name = decalSources[i].Material?.ShaderName;
                if (!string.IsNullOrEmpty(name) && checkedNames.Add(name) && ShaderResolver.Find(name) == null)
                    return name;
            }

            return null;
        }

        private static bool TryResolveAllSources(
            List<WeldSourceDef> sources,
            out Dictionary<string, AvailablePart> resolved
        )
        {
            resolved = new Dictionary<string, AvailablePart>(StringComparer.Ordinal);
            var needed = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < sources.Count; i++)
            {
                if (!string.IsNullOrEmpty(sources[i].PartName))
                    needed.Add(sources[i].PartName);
            }

            if (needed.Count == 0)
                return true;

            List<AvailablePart> loaded = PartLoader.Instance?.loadedParts;
            if (loaded == null)
                return false;

            for (int i = 0; i < loaded.Count; i++)
            {
                AvailablePart ap = loaded[i];
                if (ap != null && ap.partPrefab != null && needed.Contains(ap.name))
                {
                    resolved[ap.name] = ap;
                    if (resolved.Count == needed.Count)
                        return true;
                }
            }

            return resolved.Count == needed.Count;
        }

        private static void ClearChildrenImmediate(Transform parent)
        {
            for (int i = parent.childCount - 1; i >= 0; i--)
                DestroyImmediate(parent.GetChild(i).gameObject);
        }

        string IModuleInfo.GetModuleTitle() => "Sinterweld Structure";

        string IModuleInfo.GetInfo()
        {
            if (sourcePartCount <= 0)
                return "Welded structural assembly.";
            string unit = sourcePartCount == 1 ? "solid part" : "solid parts";
            return $"Welded from {sourcePartCount} {unit} into a single rigidbody.";
        }

        Callback<Rect> IModuleInfo.GetDrawModulePanelCallback() => null;

        string IModuleInfo.GetPrimaryField() => null;
    }
}
