using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using KSP.UI.Screens;
using KSP.UI.Screens.Editor;
using UnityEngine;

namespace Sinterweld.Core
{
    internal static class KspInternals
    {
        private const BindingFlags NonPublicInstance =
            BindingFlags.NonPublic | BindingFlags.Instance;

        private static readonly MethodInfo ParsePartMethod = ResolveParsePartMethod();

        private static MethodInfo ResolveParsePartMethod()
        {
            MethodInfo twoArg = typeof(PartLoader).GetMethod(
                "ParsePart",
                NonPublicInstance | BindingFlags.Public,
                null,
                new[] { typeof(UrlDir.UrlConfig), typeof(ConfigNode) },
                null
            );
            if (twoArg != null)
                return twoArg;

            // KSP Retooled (Unity 6) adds an optional trailing PartLoader.ModelClones parameter.
            foreach (
                MethodInfo m in typeof(PartLoader).GetMethods(
                    NonPublicInstance | BindingFlags.Public
                )
            )
            {
                if (m.Name != "ParsePart")
                    continue;
                ParameterInfo[] p = m.GetParameters();
                if (
                    p.Length == 3
                    && p[0].ParameterType == typeof(UrlDir.UrlConfig)
                    && p[1].ParameterType == typeof(ConfigNode)
                )
                {
                    return m;
                }
            }
            return null;
        }

        private static readonly MethodInfo CompilePartInfoMethod =
            typeof(PartLoader).GetMethod(
                "CompilePartInfo",
                NonPublicInstance | BindingFlags.Public,
                null,
                new[] { typeof(AvailablePart), typeof(Part) },
                null
            );

        private static readonly MethodInfo SetPartIconMaterialsMethod =
            typeof(PartLoader).GetMethod(
                "SetPartIconMaterials",
                NonPublicInstance | BindingFlags.Public | BindingFlags.Static,
                null,
                new[] { typeof(GameObject) },
                null
            );

        private static readonly FieldInfo ApFinderByNameField =
            typeof(PartLoader).GetField("APFinderByName", NonPublicInstance);

        private static readonly FieldInfo ApFinderByIconField =
            typeof(PartLoader).GetField("APFinderByIcon", NonPublicInstance);

        private static readonly FieldInfo IconRenderersField =
            typeof(AvailablePart).GetField("_iconRenderers", NonPublicInstance);

        private static readonly ConstructorInfo UrlDirCtor =
            typeof(UrlDir).GetConstructor(
                NonPublicInstance,
                null,
                new[] { typeof(UrlDir), typeof(DirectoryInfo) },
                null
            );

        private static readonly FieldInfo UrlConfigTypeField =
            typeof(UrlDir.UrlConfig).GetField("_type", NonPublicInstance);

        private static readonly FieldInfo SubassembliesCategoryField =
            typeof(PartCategorizer).GetField("subassemblies", NonPublicInstance);

        private static readonly FieldInfo TooltipPartIconField =
            typeof(PartListTooltipController).GetField("editorPartIcon", NonPublicInstance);

        private static readonly FieldInfo TooltipPartInfoField =
            typeof(PartListTooltipController).GetField("partInfo", NonPublicInstance);

        private static readonly FieldInfo FilterCriteriaField =
            typeof(EditorPartListFilter<AvailablePart>).GetField("filterCriteria", NonPublicInstance);

        private static readonly FieldInfo ColorChangerRenderersField =
            typeof(ModuleColorChanger).GetField(
                "renderers",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
            );

        private static readonly FieldInfo ColorChangerColorField =
            typeof(ModuleColorChanger).GetField(
                "color",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
            );

        public static AvailablePart ParsePart(
            PartLoader loader,
            UrlDir.UrlConfig urlConfig,
            ConfigNode configNode
        )
        {
            if (ParsePartMethod == null)
                throw new MissingMethodException("PartLoader.ParsePart(UrlConfig, ConfigNode[, ...]) was not found.");

            object[] args =
                ParsePartMethod.GetParameters().Length == 3
                    ? new object[] { urlConfig, configNode, null }
                    : new object[] { urlConfig, configNode };

            return (AvailablePart)ParsePartMethod.Invoke(loader, args);
        }

        public static void TryCompilePartInfo(PartLoader loader, AvailablePart availablePart)
        {
            if (CompilePartInfoMethod == null || loader == null || availablePart?.partPrefab == null)
                return;

            try
            {
                CompilePartInfoMethod.Invoke(loader, new object[] { availablePart, availablePart.partPrefab });
            }
            catch (Exception ex)
            {
                SinterweldLog.Exception($"CompilePartInfo failed for '{availablePart.name}'", ex);
            }
        }

        public static void EnsurePartIcon(
            PartLoader loader,
            AvailablePart available,
            bool forceRebuild = false
        )
        {
            if (loader == null || available == null || available.partPrefab == null)
                return;

            // Keep partPrefab inactive under PartLoader (DontDestroyOnLoad) across scene changes.
            if (available.partPrefab.transform.parent != loader.transform)
                available.partPrefab.transform.SetParent(loader.transform, worldPositionStays: false);
            if (available.partPrefab.gameObject.activeSelf)
                available.partPrefab.gameObject.SetActive(false);

            if (available.partPrefab.partInfo == null)
                available.partPrefab.partInfo = available;

            if (available.partPrefab.collider == null)
            {
                Collider[] cols = available.partPrefab.GetComponentsInChildren<Collider>(includeInactive: true);
                for (int i = 0; i < cols.Length; i++)
                {
                    if (cols[i] != null && cols[i].enabled && !cols[i].isTrigger)
                    {
                        available.partPrefab.collider = cols[i];
                        break;
                    }
                }
            }

            if (!forceRebuild && available.iconPrefab != null)
            {
                if (available.iconPrefab.transform.parent != loader.transform)
                    available.iconPrefab.transform.SetParent(loader.transform, worldPositionStays: false);
                if (available.iconPrefab.activeSelf)
                    available.iconPrefab.SetActive(false);
                EnsurePartSize(available);
                return;
            }

            GameObject oldIcon = available.iconPrefab;
            if (forceRebuild && oldIcon != null)
            {
                var byIcon = GetApFinderByIcon(loader);
                byIcon?.Remove(oldIcon);
                available.iconPrefab = null;
            }

            BuildPartIconFromClone(loader, available);

            if (available.iconPrefab != null)
            {
                if (available.iconPrefab.transform.parent != loader.transform)
                    available.iconPrefab.transform.SetParent(loader.transform, worldPositionStays: false);
                available.iconPrefab.SetActive(false);

                IconRenderersField?.SetValue(available, null);

                var byIcon = GetApFinderByIcon(loader);
                if (byIcon != null)
                    byIcon[available.iconPrefab] = available;

                if (oldIcon != null && oldIcon != available.iconPrefab)
                    UnityEngine.Object.Destroy(oldIcon);

                SinterweldLog.Info(
                    $"Built part icon for '{available.name}' from isolated clone (iconScale={available.iconScale:F4})."
                );
            }
            else
            {
                SinterweldLog.Error($"Failed to build part icon for '{available.name}'; iconPrefab is still null.");
            }

            EnsurePartSize(available, forceRebuild);
        }

        private static bool BuildPartIconFromClone(PartLoader loader, AvailablePart available)
        {
            GameObject staging = null;
            try
            {
                // Clone under an inactive parent so Awake never runs and partPrefab is never mutated.
                staging = new GameObject("SinterweldIconStaging");
                staging.SetActive(false);

                GameObject clone = UnityEngine.Object.Instantiate(
                    available.partPrefab.gameObject,
                    staging.transform,
                    worldPositionStays: false
                );
                clone.name = available.name;

                StripNonIconObjectsAndComponents(clone.transform);

                clone.transform.SetParent(null, worldPositionStays: false);
                clone.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                clone.transform.localScale = Vector3.one;

                Bounds bounds = ComputeVisualMeshBounds(clone.transform);
                float maxExtent = Mathf.Max(
                    Mathf.Abs(bounds.size.x),
                    Mathf.Max(Mathf.Abs(bounds.size.y), Mathf.Abs(bounds.size.z))
                );
                float iconScale = maxExtent > 1e-4f ? 1f / maxExtent : 1f;

                TryApplyIconMaterials(loader, clone);

                var iconRoot = new GameObject(available.name + " icon");
                iconRoot.SetActive(false);
                iconRoot.transform.SetParent(loader.transform, worldPositionStays: false);

                clone.transform.SetParent(iconRoot.transform, worldPositionStays: false);
                clone.transform.localScale = Vector3.one * iconScale;
                clone.transform.localPosition = -bounds.center * iconScale;
                clone.SetActive(true);

                available.iconPrefab = iconRoot;
                available.iconScale = iconScale;
                return true;
            }
            catch (Exception ex)
            {
                SinterweldLog.Exception($"Part icon creation failed for '{available.name}'", ex);
                return false;
            }
            finally
            {
                if (staging != null)
                    UnityEngine.Object.DestroyImmediate(staging);
            }
        }

        private static void StripNonIconObjectsAndComponents(Transform root)
        {
            var hiddenToDestroy = new List<GameObject>();
            CollectIconHidden(root, isRoot: true, hiddenToDestroy);
            for (int i = 0; i < hiddenToDestroy.Count; i++)
            {
                if (hiddenToDestroy[i] != null)
                    UnityEngine.Object.DestroyImmediate(hiddenToDestroy[i]);
            }

            // Destroy PartModules, then Part, before remaining components to satisfy RequireComponent
            // (e.g. KSP Retooled's PartEntityLink).
            PartModule[] modules = root.GetComponentsInChildren<PartModule>(includeInactive: true);
            for (int i = 0; i < modules.Length; i++)
            {
                if (modules[i] != null)
                    UnityEngine.Object.DestroyImmediate(modules[i]);
            }

            Part[] partComponents = root.GetComponentsInChildren<Part>(includeInactive: true);
            for (int i = 0; i < partComponents.Length; i++)
            {
                if (partComponents[i] != null)
                    UnityEngine.Object.DestroyImmediate(partComponents[i]);
            }

            Component[] components = root.GetComponentsInChildren<Component>(includeInactive: true);
            for (int i = 0; i < components.Length; i++)
            {
                Component c = components[i];
                if (
                    c == null
                    || c is Transform
                    || c is MeshFilter
                    || c is MeshRenderer
                    || c is SkinnedMeshRenderer
                )
                    continue;

                UnityEngine.Object.DestroyImmediate(c);
            }
        }

        private static void CollectIconHidden(Transform current, bool isRoot, List<GameObject> results)
        {
            if (!isRoot && (!current.gameObject.activeSelf || current.gameObject.CompareTag("Icon_Hidden")))
            {
                results.Add(current.gameObject);
                return;
            }

            for (int i = 0; i < current.childCount; i++)
                CollectIconHidden(current.GetChild(i), isRoot: false, results);
        }

        private static Bounds ComputeVisualMeshBounds(Transform root)
        {
            Bounds total = default;
            bool hasAny = false;

            MeshRenderer[] renderers = root.GetComponentsInChildren<MeshRenderer>(includeInactive: true);
            for (int i = 0; i < renderers.Length; i++)
            {
                MeshRenderer mr = renderers[i];
                if (mr == null || !mr.enabled)
                    continue;
                MeshFilter mf = mr.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null)
                    continue;

                Bounds b = TransformBoundsRelative(mf.sharedMesh.bounds, mf.transform, root);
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

            SkinnedMeshRenderer[] skinned = root.GetComponentsInChildren<SkinnedMeshRenderer>(includeInactive: true);
            for (int i = 0; i < skinned.Length; i++)
            {
                SkinnedMeshRenderer smr = skinned[i];
                if (smr == null || !smr.enabled)
                    continue;

                Bounds b = TransformBoundsRelative(smr.localBounds, smr.transform, root);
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

            return hasAny ? total : new Bounds(Vector3.zero, Vector3.one);
        }

        private static Bounds TransformBoundsRelative(Bounds local, Transform target, Transform ancestor)
        {
            Matrix4x4 mtx = Matrix4x4.identity;
            Transform cur = target;
            while (cur != null && cur != ancestor)
            {
                mtx = Matrix4x4.TRS(cur.localPosition, cur.localRotation, cur.localScale) * mtx;
                cur = cur.parent;
            }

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

        private static void TryApplyIconMaterials(PartLoader loader, GameObject iconClone)
        {
            if (SetPartIconMaterialsMethod == null)
                return;

            try
            {
                object target = SetPartIconMaterialsMethod.IsStatic ? null : (object)loader;
                SetPartIconMaterialsMethod.Invoke(target, new object[] { iconClone });
            }
            catch (Exception ex)
            {
                SinterweldLog.Warn($"SetPartIconMaterials failed on fallback icon: {ex.Message}");
            }
        }

        private static void EnsurePartSize(AvailablePart available, bool forceRebuild = false)
        {
            if ((!forceRebuild && available.partSize > 0f) || available.partPrefab == null)
                return;

            Bounds b = ComputeVisualMeshBounds(available.partPrefab.transform);
            if (b.size.sqrMagnitude > 1e-6f)
                available.partSize = b.size.magnitude;
        }

        public static Dictionary<string, AvailablePart> GetApFinderByName(PartLoader loader)
        {
            return ApFinderByNameField?.GetValue(loader) as Dictionary<string, AvailablePart>;
        }

        public static Dictionary<GameObject, AvailablePart> GetApFinderByIcon(PartLoader loader)
        {
            return ApFinderByIconField?.GetValue(loader) as Dictionary<GameObject, AvailablePart>;
        }

        public static UrlDir CreateUrlDir(UrlDir parent, DirectoryInfo dirInfo)
        {
            if (UrlDirCtor == null)
                throw new MissingMethodException("UrlDir(UrlDir, DirectoryInfo) constructor was not found.");

            return (UrlDir)UrlDirCtor.Invoke(new object[] { parent, dirInfo });
        }

        public static void SetUrlConfigType(UrlDir.UrlConfig urlConfig, string newType)
        {
            if (UrlConfigTypeField == null)
                throw new MissingFieldException("UrlDir.UrlConfig._type was not found.");

            UrlConfigTypeField.SetValue(urlConfig, newType);
        }

        public static PartCategorizer.Category GetSubassembliesCategory(PartCategorizer categorizer)
        {
            return SubassembliesCategoryField?.GetValue(categorizer) as PartCategorizer.Category;
        }

        public static AvailablePart GetTooltipPartInfo(PartListTooltipController controller)
        {
            if (controller == null)
                return null;

            var icon = TooltipPartIconField?.GetValue(controller) as EditorPartIcon;
            if (icon?.partInfo != null)
                return icon.partInfo;

            return TooltipPartInfoField?.GetValue(controller) as AvailablePart;
        }

        public static Func<AvailablePart, bool> GetFilterCriteria(
            EditorPartListFilter<AvailablePart> filter
        )
        {
            if (filter == null || FilterCriteriaField == null)
                return null;
            return FilterCriteriaField.GetValue(filter) as Func<AvailablePart, bool>;
        }

        public static void SetFilterCriteria(
            EditorPartListFilter<AvailablePart> filter,
            Func<AvailablePart, bool> criteria
        )
        {
            if (filter != null && FilterCriteriaField != null)
                FilterCriteriaField.SetValue(filter, criteria);
        }

        public static List<Renderer> GetColorChangerRenderers(ModuleColorChanger changer)
        {
            if (changer == null || ColorChangerRenderersField == null)
                return null;
            return ColorChangerRenderersField.GetValue(changer) as List<Renderer>;
        }

        public static bool TryGetColorChangerColor(ModuleColorChanger changer, out Color color)
        {
            color = Color.black;
            if (changer == null || ColorChangerColorField == null)
                return false;
            object val = ColorChangerColorField.GetValue(changer);
            if (val is Color c)
            {
                color = c;
                return true;
            }
            return false;
        }
    }
}
