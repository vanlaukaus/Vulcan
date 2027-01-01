using System;
using System.Collections.Generic;
using UnityEngine;
using Sinterweld.Rebuild;

namespace Sinterweld.Core
{
    public sealed class ValidationResult
    {
        public readonly List<string> BlockingErrors = new List<string>();
        public readonly List<string> Warnings = new List<string>();
        public int PartCount;
        public int ProceduralPartCount;
        public int CabinLightPartCount;
        public int ExternalNodeCount;
        public long EstimatedTriangles;
        public bool HasFunctionalModules;
        public bool HasResources;

        public bool IsValid => BlockingErrors.Count == 0;
    }

    internal static class WeldValidator
    {
        private const long HighPolyTriangleWarningThreshold = 500000;

        private static readonly Dictionary<string, string> UnsupportedModules =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "CModuleStrut", "physical struts are not supported" },
                { "CModuleFuelLine", "fuel lines are not supported" },
                { "ModuleProceduralFairing", "stock procedural fairings are not supported" },
                { "ModuleSimpleAdjustableFairing", "adjustable fairings are not supported" },
                { "ProceduralFairingBase", "procedural fairings are not supported" },
                { "ProceduralFairingAdapter", "procedural fairings are not supported" },
                { "ProceduralFairingSide", "procedural fairings are not supported" },
                { "ProceduralFairingDecoupler", "procedural fairings are not supported" },
                { "KSPFairingBase", "procedural fairings are not supported" },
                { "ModuleCarnationVariablePart", "procedural flexible parts are not supported" },
            };

        private static readonly HashSet<string> SupportedProceduralModules =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "ProceduralPart",
                "WingProcedural",
                "WingManipulator",
                "ModuleROTank",
            };

        private static readonly HashSet<string> BenignVisualOrStructuralModules =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "ModuleSinterweld",
                "ModuleSinterweldLights",
                "ModuleVulcanWeld",
                "ModuleVulcanLights",
                "TweakScale",
                "ModuleStretchScale",
                "ModulePartVariants",
                "ModuleB9PartSwitch",
                "ModuleB9PartInfo",
                "ModuleB9DisableTransform",
                "ModuleB9AssignUiGroups",
                "ModuleCargoPart",
                "ModuleDragModifier",
                "ModuleColorChanger",
                "FlagDecal",
                "FlagDecalBackground",
                "ModuleConformalDecal",
                "ModuleConformalFlag",
                "ModuleConformalText",
                "ModuleTechnicolor",
                "ModuleReforged",
                "KSPTextureSwitch",
                "KSPTextureSwitch2",
                "SSTURecolorGUI",
                "ModuleSimpleRepaint",
                "FSmeshSwitch",
                "FStextureSwitch",
                "FStextureSwitch2",
                "InterstellarMeshSwitch",
                "InterstellarTextureSwitch",
                "InterstellarTextureSwitch2",
                "ModuleJettison",
                "ProceduralPart",
                "ProceduralShapeCylinder",
                "ProceduralShapeCone",
                "ProceduralShapePill",
                "ProceduralShapeBezierCone",
                "ProceduralShapePolygon",
                "ProceduralShapeHollowCylinder",
                "ProceduralShapeHollowPill",
                "ProceduralShapeHollowCone",
                "ProceduralShapeHollowTruss",
                "TankContentSwitcher",
                "WingProcedural",
                "WingManipulator",
                "KOSNameTag",
            };

        public static bool IsSupportedProceduralPart(Part part)
        {
            if (part?.Modules == null)
                return false;

            for (int i = 0; i < part.Modules.Count; i++)
            {
                PartModule mod = part.Modules[i];
                if (mod != null && SupportedProceduralModules.Contains(mod.moduleName))
                    return true;
            }
            return false;
        }

        public static bool IsCabinLightModule(ModuleColorChanger changer)
        {
            if (changer == null)
                return false;

            if (!string.Equals(changer.shaderProperty, "_EmissiveColor", StringComparison.Ordinal))
                return false;

            return (changer.defaultActionGroup & KSPActionGroup.Light) != 0
                || changer.toggleInEditor
                || changer.toggleInFlight;
        }

        public static bool HasCabinLights(Part part)
        {
            if (part?.Modules == null)
                return false;

            for (int i = 0; i < part.Modules.Count; i++)
            {
                PartModule mod = part.Modules[i];
                if (mod is ModuleSinterweldLights)
                    return true;
                if (mod is ModuleColorChanger mcc && IsCabinLightModule(mcc))
                    return true;
            }
            return false;
        }

        public static ValidationResult ValidateSubtree(Part rootPart)
        {
            var result = new ValidationResult();
            if (rootPart == null)
            {
                result.BlockingErrors.Add("No part or sub-assembly selected.");
                return result;
            }

            List<Part> parts = CollectSubtreeParts(rootPart);
            result.PartCount = parts.Count;

            if (parts.Count < 2)
            {
                result.BlockingErrors.Add("Pick up at least 2 connected parts to weld.");
                return result;
            }

            var blockedByReason = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var partSet = new HashSet<Part>(parts);
            int functionalModuleParts = 0;

            foreach (Part part in parts)
            {
                string title = part.partInfo?.title ?? part.name;

                if (part is CompoundPart)
                {
                    AddBlocked(blockedByReason, "physical struts and fuel lines are not supported", title);
                    continue;
                }

                if (part.partInfo?.partPrefab == null)
                {
                    AddBlocked(blockedByReason, "missing part prefab reference", title);
                    continue;
                }

                if (IsSupportedProceduralPart(part))
                    result.ProceduralPartCount++;

                if (HasCabinLights(part))
                    result.CabinLightPartCount++;

                if (part.attachNodes != null)
                {
                    for (int n = 0; n < part.attachNodes.Count; n++)
                    {
                        AttachNode an = part.attachNodes[n];
                        if (
                            an != null
                            && an.nodeType != AttachNode.NodeType.Surface
                            && an.radius >= 0.05f
                            && (an.attachedPart == null || !partSet.Contains(an.attachedPart))
                        )
                        {
                            result.ExternalNodeCount++;
                        }
                    }
                }

                bool hasFunctional = false;
                if (part.Modules != null)
                {
                    for (int i = 0; i < part.Modules.Count; i++)
                    {
                        PartModule mod = part.Modules[i];
                        if (mod == null)
                            continue;

                        string modName = mod.moduleName;
                        if (UnsupportedModules.TryGetValue(modName, out string reason))
                        {
                            AddBlocked(blockedByReason, reason, title);
                        }
                        else if (!BenignVisualOrStructuralModules.Contains(modName))
                        {
                            hasFunctional = true;
                        }
                    }
                }

                if (hasFunctional)
                    functionalModuleParts++;

                if (part.Resources != null && part.Resources.Count > 0)
                    result.HasResources = true;

                result.EstimatedTriangles += EstimatePartVisualTriangles(part);
            }

            foreach (var kvp in blockedByReason)
            {
                string exampleList = FormatPartExamples(kvp.Value);
                result.BlockingErrors.Add($"Unsupported part(s) ({kvp.Key}): {exampleList}");
            }

            if (functionalModuleParts > 0)
            {
                result.HasFunctionalModules = true;
                result.Warnings.Add(
                    $"{functionalModuleParts} part(s) have functional modules (engines, animations, science, etc.) that will be stripped into a structural shell."
                );
            }

            if (result.EstimatedTriangles >= HighPolyTriangleWarningThreshold)
            {
                string triText =
                    result.EstimatedTriangles >= 1000000
                        ? $"{result.EstimatedTriangles / 1000000.0:0.##}M"
                        : $"{result.EstimatedTriangles / 1000.0:N0}k";
                result.Warnings.Add(
                    $"High polygon count (~{triText} triangles). Stacking many copies of this welded part in one vessel can saturate GPU/VRAM."
                );
            }

            return result;
        }

        private static long EstimatePartVisualTriangles(Part part)
        {
            Transform model = part?.transform?.Find("model");
            if (model == null)
                return 0;

            long tris = 0;
            MeshRenderer[] renderers = model.GetComponentsInChildren<MeshRenderer>(includeInactive: false);
            for (int i = 0; i < renderers.Length; i++)
            {
                MeshRenderer mr = renderers[i];
                if (mr == null || !mr.enabled)
                    continue;
                Mesh mesh = mr.GetComponent<MeshFilter>()?.sharedMesh;
                if (mesh != null)
                    tris += CountMeshTriangles(mesh);
            }

            SkinnedMeshRenderer[] skinned = model.GetComponentsInChildren<SkinnedMeshRenderer>(includeInactive: false);
            for (int i = 0; i < skinned.Length; i++)
            {
                SkinnedMeshRenderer smr = skinned[i];
                if (smr != null && smr.enabled && smr.sharedMesh != null)
                    tris += CountMeshTriangles(smr.sharedMesh);
            }

            return tris;
        }

        private static long CountMeshTriangles(Mesh mesh)
        {
            long indices = 0;
            int subCount = mesh.subMeshCount;
            for (int s = 0; s < subCount; s++)
                indices += mesh.GetIndexCount(s);
            return indices / 3;
        }

        public static List<Part> CollectSubtreeParts(Part rootPart)
        {
            var parts = new List<Part>();
            if (rootPart == null)
                return parts;

            var stack = new Stack<Part>();
            var visited = new HashSet<Part>();
            stack.Push(rootPart);

            while (stack.Count > 0)
            {
                Part current = stack.Pop();
                if (current == null || !visited.Add(current))
                    continue;

                parts.Add(current);

                if (current.children != null)
                {
                    for (int i = current.children.Count - 1; i >= 0; i--)
                        stack.Push(current.children[i]);
                }
            }

            return parts;
        }

        private static void AddBlocked(
            Dictionary<string, List<string>> map,
            string reason,
            string partTitle
        )
        {
            if (!map.TryGetValue(reason, out List<string> list))
            {
                list = new List<string>();
                map[reason] = list;
            }

            if (!list.Contains(partTitle))
                list.Add(partTitle);
        }

        private static string FormatPartExamples(List<string> titles)
        {
            const int maxShown = 3;
            if (titles.Count <= maxShown)
                return string.Join(", ", titles);

            return string.Join(", ", titles.GetRange(0, maxShown))
                + $", and {titles.Count - maxShown} more";
        }
    }
}
