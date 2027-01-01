using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using Sinterweld.Core;
using Sinterweld.Runtime;

namespace Sinterweld.Capture
{
    internal sealed class AggregatedPartStats
    {
        public float DryMass;
        public float TotalCost;
        public float CrashTolerance;
        public double MaxTemp;
        public double SkinMaxTemp;
        public float BreakingForce;
        public float BreakingTorque;
        public Vector3 CoMOffset;
        public Vector3 WeldOriginWorldPos;
        public Quaternion WeldOriginWorldRot;
        public AttachRules AttachRules;
        public int StackSymmetry;
        public readonly List<ExternalAttachNode> ExternalNodes = new List<ExternalAttachNode>();
        public readonly List<AggregatedResource> Resources = new List<AggregatedResource>();
    }

    internal struct ExternalAttachNode
    {
        public string Id;
        public Vector3 Position;
        public Vector3 Orientation;
        public int Size;
        public AttachNode.NodeType NodeType;
        public AttachNodeMethod Method;
        public bool Crossfeed;
        public bool Rigid;

        public void WriteToConfig(ConfigNode partNode)
        {
            var inv = CultureInfo.InvariantCulture;
            if (NodeType == AttachNode.NodeType.Surface)
            {
                partNode.AddValue(
                    "node_attach",
                    string.Format(
                        inv,
                        "{0:R}, {1:R}, {2:R}, {3:R}, {4:R}, {5:R}",
                        Position.x,
                        Position.y,
                        Position.z,
                        Orientation.x,
                        Orientation.y,
                        Orientation.z
                    )
                );
                return;
            }

            string prefix = NodeType == AttachNode.NodeType.Dock ? "node_dock_" : "node_stack_";
            partNode.AddValue(
                prefix + Id,
                string.Format(
                    inv,
                    "{0:R}, {1:R}, {2:R}, {3:R}, {4:R}, {5:R}, {6}, {7}, {8}, {9}",
                    Position.x,
                    Position.y,
                    Position.z,
                    Orientation.x,
                    Orientation.y,
                    Orientation.z,
                    Size,
                    (int)Method,
                    Crossfeed ? 1 : 0,
                    Rigid ? 1 : 0
                )
            );
        }
    }

    internal sealed class AggregatedResource
    {
        public string Name;
        public double Amount;
        public double MaxAmount;
        public double UnitCost;
        public bool FlowState;
        public PartResource.FlowMode FlowMode;
        public bool IsTweakable;
    }

    internal static class NodeAndPhysicsAggregator
    {
        private const float SymAxisEpsilon = 0.01f;
        private const float SymPosTolSq = 0.01f * 0.01f;
        private const float SymDirTol = 0.02f;
        private const float MinStructuralMass = 0.001f;
        private const float MinBreakingStrength = 200f;
        // B9PartSwitch hides inactive attach nodes with nodeType=Dock and radius=0.001.
        private const float HiddenNodeRadiusThreshold = 0.05f;

        public static AggregatedPartStats Aggregate(Part rootPart, List<Part> parts, WeldOptions options)
        {
            var stats = new AggregatedPartStats();

            float totalDryMass = 0f;
            double totalDryCost = 0.0;
            Vector3 worldCoMSum = Vector3.zero;
            double weightedCrash = 0.0;
            double weightedMaxTemp = 0.0;
            double weightedSkinTemp = 0.0;
            float maxBreakingForce = MinBreakingStrength;
            float maxBreakingTorque = MinBreakingStrength;

            var resourceMap = new Dictionary<string, AggregatedResource>(StringComparer.Ordinal);

            foreach (Part part in parts)
            {
                SinterweldLog.Trace($"Aggregate: stats for '{part?.partInfo?.name ?? part?.name}'");
                float prefabMass = part.partInfo?.partPrefab != null ? part.partInfo.partPrefab.mass : part.mass;
                // GetModuleMass returns module deltas only, not base mass.
                float partDryMass = Mathf.Max(
                    0f,
                    prefabMass + part.GetModuleMass(prefabMass, ModifierStagingSituation.CURRENT)
                );

                float baseCost = part.partInfo != null ? part.partInfo.cost : 0f;
                double partResourceCapCost = ComputeResourceCapacityCost(part);
                double partDryCost = Math.Max(
                    0.0,
                    baseCost + part.GetModuleCosts(baseCost, ModifierStagingSituation.CURRENT) - partResourceCapCost
                );

                totalDryMass += partDryMass;
                totalDryCost += partDryCost;

                Vector3 partWorldCoM = part.transform.TransformPoint(part.CoMOffset);
                worldCoMSum += partWorldCoM * partDryMass;

                float weight = Mathf.Max(partDryMass, 0.0001f);
                weightedCrash += part.crashTolerance * weight;
                weightedMaxTemp += part.maxTemp * weight;
                weightedSkinTemp += part.skinMaxTemp * weight;

                maxBreakingForce = Mathf.Max(maxBreakingForce, part.breakingForce);
                maxBreakingTorque = Mathf.Max(maxBreakingTorque, part.breakingTorque);

                if (options.KeepResources && part.Resources != null)
                {
                    foreach (PartResource res in part.Resources)
                    {
                        if (res?.info == null || res.maxAmount <= 0.0)
                            continue;

                        if (!resourceMap.TryGetValue(res.info.name, out AggregatedResource acc))
                        {
                            acc = new AggregatedResource
                            {
                                Name = res.info.name,
                                UnitCost = res.info.unitCost,
                                FlowState = res.flowState,
                                FlowMode = res.flowMode,
                                IsTweakable = res.isTweakable,
                            };
                            resourceMap[res.info.name] = acc;
                        }

                        acc.Amount += res.amount;
                        acc.MaxAmount += res.maxAmount;
                        acc.FlowState |= res.flowState;
                        acc.FlowMode |= res.flowMode;
                        acc.IsTweakable |= res.isTweakable;
                    }
                }
            }

            float effectiveMass = Mathf.Max(totalDryMass, MinStructuralMass);
            Vector3 worldCoM = totalDryMass > 1e-6f ? worldCoMSum / totalDryMass : rootPart.transform.position;

            stats.WeldOriginWorldPos = options.CenterOriginOnCoM ? worldCoM : rootPart.transform.position;
            stats.WeldOriginWorldRot = rootPart.transform.rotation;
            Quaternion invWeldRot = Quaternion.Inverse(stats.WeldOriginWorldRot);

            stats.DryMass = effectiveMass;
            stats.CoMOffset = options.CenterOriginOnCoM
                ? Vector3.zero
                : invWeldRot * (worldCoM - stats.WeldOriginWorldPos);

            double totalWeight = Math.Max(totalDryMass, 0.0001 * parts.Count);
            stats.CrashTolerance = Mathf.Clamp((float)(weightedCrash / totalWeight), 6f, 200f);
            stats.MaxTemp = ClampDouble(weightedMaxTemp / totalWeight, 800.0, 4000.0);
            stats.SkinMaxTemp = ClampDouble(weightedSkinTemp / totalWeight, stats.MaxTemp, 4500.0);
            stats.BreakingForce = maxBreakingForce;
            stats.BreakingTorque = maxBreakingTorque;

            double keptResourceCapCost = 0.0;
            foreach (AggregatedResource res in resourceMap.Values)
            {
                stats.Resources.Add(res);
                keptResourceCapCost += res.MaxAmount * res.UnitCost;
            }
            // KSP part.cfg cost includes full resource cost (TweakScale expects this too).
            stats.TotalCost = (float)Math.Max(1.0, totalDryCost + keptResourceCapCost);

            SinterweldLog.Trace("Aggregate: ExtractExternalNodes");
            ExtractExternalNodes(
                rootPart,
                parts,
                stats.WeldOriginWorldPos,
                invWeldRot,
                options.NodeMode,
                stats.ExternalNodes
            );
            SinterweldLog.Trace($"Aggregate: DetectStackSymmetry ({stats.ExternalNodes.Count} nodes)");
            stats.StackSymmetry = DetectStackSymmetry(stats.ExternalNodes);
            stats.AttachRules = BuildAttachRules(rootPart, parts, options.NodeMode, stats.ExternalNodes);

            return stats;
        }

        private static double ComputeResourceCapacityCost(Part part)
        {
            if (part?.Resources == null)
                return 0.0;

            double sum = 0.0;
            foreach (PartResource res in part.Resources)
            {
                if (res?.info != null)
                    sum += res.maxAmount * res.info.unitCost;
            }
            return sum;
        }

        private static void ExtractExternalNodes(
            Part rootPart,
            List<Part> parts,
            Vector3 weldOriginWorldPos,
            Quaternion invWeldRot,
            AttachNodeMode mode,
            List<ExternalAttachNode> output
        )
        {
            var partSet = new HashSet<Part>(parts);
            var seenNodeKeys = new HashSet<string>(StringComparer.Ordinal);
            int ordinal = 0;
            bool emittedSurfaceNode = false;
            int correctedNodes = 0;
            int skippedHiddenNodes = 0;
            int dedupedNodes = 0;

            foreach (Part part in parts)
            {
                bool isRoot = ReferenceEquals(part, rootPart);
                if (mode != AttachNodeMode.AllExternal && !isRoot)
                    continue;

                Vector3 visualScaleRatio = ComputeVisualScaleRatio(part);
                bool isVisuallyRescaled = (visualScaleRatio - Vector3.one).sqrMagnitude > 1e-4f;

                foreach (AttachNode node in EnumerateAttachNodes(part))
                {
                    if (node == null)
                        continue;

                    if (node.attachedPart != null && partSet.Contains(node.attachedPart))
                        continue;

                    if (node.nodeType != AttachNode.NodeType.Surface && node.radius < HiddenNodeRadiusThreshold)
                    {
                        skippedHiddenNodes++;
                        continue;
                    }

                    if (node.nodeType == AttachNode.NodeType.Surface)
                    {
                        if (!isRoot || !rootPart.attachRules.srfAttach || emittedSurfaceNode)
                            continue;
                        emittedSurfaceNode = true;
                    }
                    else if (mode == AttachNodeMode.SurfaceOnly)
                    {
                        continue;
                    }

                    Vector3 localPos = ResolveCorrectedNodePosition(
                        part,
                        node,
                        visualScaleRatio,
                        isVisuallyRescaled,
                        out int correctedSize,
                        out bool wasCorrected
                    );
                    if (wasCorrected)
                        correctedNodes++;

                    Vector3 worldPos = part.transform.TransformPoint(localPos);
                    Vector3 worldDir = part.transform.TransformDirection(node.orientation);
                    Vector3 localDir = invWeldRot * worldDir;
                    if (localDir.sqrMagnitude > 1e-8f)
                        localDir.Normalize();
                    else
                        localDir = Vector3.up;

                    Vector3 weldLocalPos = invWeldRot * (worldPos - weldOriginWorldPos);

                    if (node.nodeType != AttachNode.NodeType.Surface)
                    {
                        string dedupKey = string.Format(
                            CultureInfo.InvariantCulture,
                            "{0}|{1},{2},{3}|{4},{5},{6}",
                            (int)node.nodeType,
                            Mathf.RoundToInt(weldLocalPos.x * 200f),
                            Mathf.RoundToInt(weldLocalPos.y * 200f),
                            Mathf.RoundToInt(weldLocalPos.z * 200f),
                            Mathf.RoundToInt(localDir.x * 20f),
                            Mathf.RoundToInt(localDir.y * 20f),
                            Mathf.RoundToInt(localDir.z * 20f)
                        );
                        if (!seenNodeKeys.Add(dedupKey))
                        {
                            dedupedNodes++;
                            continue;
                        }
                    }

                    output.Add(
                        new ExternalAttachNode
                        {
                            Id = SinterweldNaming.MakeAttachNodeId(part.partInfo?.name ?? part.name, ordinal++),
                            Position = weldLocalPos,
                            Orientation = localDir,
                            Size = Mathf.Max(0, correctedSize),
                            NodeType = node.nodeType,
                            Method = node.attachMethod,
                            Crossfeed = node.ResourceXFeed,
                            Rigid = node.rigid,
                        }
                    );
                }
            }

            // Ensure at least one surface attach point if all root stack nodes are occupied.
            if (output.Count == 0)
            {
                output.Add(
                    new ExternalAttachNode
                    {
                        Id = "srfAttach",
                        Position = Vector3.zero,
                        Orientation = Vector3.down,
                        Size = 1,
                        NodeType = AttachNode.NodeType.Surface,
                        Method = AttachNodeMethod.HINGE_JOINT,
                        Crossfeed = true,
                        Rigid = false,
                    }
                );
            }

            if (skippedHiddenNodes > 0 || correctedNodes > 0 || dedupedNodes > 0)
            {
                SinterweldLog.Info(
                    $"Attach nodes: filtered {skippedHiddenNodes} hidden, deduped {dedupedNodes} coincident, corrected {correctedNodes} unscaled node(s)."
                );
            }
        }

        // TweakScale Rescaled skips MoveNode on craft load in the editor, leaving unconnected nodes at 1x.
        private static Vector3 ResolveCorrectedNodePosition(
            Part part,
            AttachNode node,
            Vector3 visualScaleRatio,
            bool isVisuallyRescaled,
            out int resolvedSize,
            out bool wasCorrected
        )
        {
            resolvedSize = node.size;
            wasCorrected = false;

            if (!isVisuallyRescaled || node.nodeType == AttachNode.NodeType.Surface)
                return node.position;

            Vector3 unscaledPos;
            float unscaledSize;
            SinterweldLog.Trace($"ResolveCorrectedNodePosition: part='{part.partInfo?.name}', node='{node.id}', ratio={visualScaleRatio}");
            if (!TweakScaleBridge.TryGetUnscaledAttachNode(part, node.id, out unscaledPos, out unscaledSize))
            {
                AttachNode prefabNode = part.partInfo?.partPrefab?.FindAttachNode(node.id);
                if (prefabNode == null)
                    return node.position;
                unscaledPos = prefabNode.position;
                unscaledSize = prefabNode.size;
            }

            if (unscaledPos.sqrMagnitude <= 1e-6f)
                return node.position;

            Vector3 expectedScaledPos = Vector3.Scale(unscaledPos, visualScaleRatio);
            float distSqToUnscaled = (node.position - unscaledPos).sqrMagnitude;
            float distSqToScaled = (node.position - expectedScaledPos).sqrMagnitude;

            if (distSqToUnscaled < distSqToScaled * 0.25f)
            {
                wasCorrected = true;
                float avgScale =
                    (Mathf.Abs(visualScaleRatio.x) + Mathf.Abs(visualScaleRatio.y) + Mathf.Abs(visualScaleRatio.z))
                    / 3f;
                float tmpSize = Mathf.Max(unscaledSize, 0.5f);
                resolvedSize = Mathf.Max(0, (int)(tmpSize * avgScale + 0.49f));
                return expectedScaledPos;
            }

            return node.position;
        }

        private static Vector3 ComputeVisualScaleRatio(Part part)
        {
            Transform liveModel = part?.transform?.Find("model");
            Transform prefabModel = part?.partInfo?.partPrefab?.transform?.Find("model");
            if (liveModel == null || prefabModel == null)
                return Vector3.one;

            Vector3 live = liveModel.localScale;
            Vector3 pref = prefabModel.localScale;
            return new Vector3(
                Mathf.Abs(pref.x) > 1e-6f ? live.x / pref.x : live.x,
                Mathf.Abs(pref.y) > 1e-6f ? live.y / pref.y : live.y,
                Mathf.Abs(pref.z) > 1e-6f ? live.z / pref.z : live.z
            );
        }

        private static IEnumerable<AttachNode> EnumerateAttachNodes(Part part)
        {
            if (part.attachNodes != null)
            {
                foreach (AttachNode n in part.attachNodes)
                    yield return n;
            }

            AttachNode srf = part.srfAttachNode;
            if (
                srf != null
                && srf.nodeType == AttachNode.NodeType.Surface
                && (part.attachNodes == null || !part.attachNodes.Contains(srf))
            )
            {
                yield return srf;
            }
        }

        private static AttachRules BuildAttachRules(
            Part rootPart,
            List<Part> parts,
            AttachNodeMode mode,
            List<ExternalAttachNode> externalNodes
        )
        {
            bool hasStackNode = false;
            bool hasSrfNode = false;
            foreach (ExternalAttachNode n in externalNodes)
            {
                if (n.NodeType == AttachNode.NodeType.Surface)
                    hasSrfNode = true;
                else
                    hasStackNode = true;
            }

            bool surfaceOnly = mode == AttachNodeMode.SurfaceOnly;

            var rules = new AttachRules
            {
                stack = !surfaceOnly && (rootPart.attachRules.stack || hasStackNode),
                srfAttach = surfaceOnly || rootPart.attachRules.srfAttach || hasSrfNode,
                allowStack = hasStackNode,
                allowSrfAttach = true,
                allowCollision = false,
                allowRotate = true,
                allowRoot = true,
            };

            foreach (Part p in parts)
            {
                rules.allowStack |= !surfaceOnly && p.attachRules.allowStack;
                rules.allowCollision |= p.attachRules.allowCollision;
            }

            return rules;
        }

        private static int DetectStackSymmetry(List<ExternalAttachNode> nodes)
        {
            var ring = new List<ExternalAttachNode>();
            foreach (ExternalAttachNode n in nodes)
            {
                if (n.NodeType == AttachNode.NodeType.Surface)
                    continue;
                if (new Vector2(n.Position.x, n.Position.z).magnitude < SymAxisEpsilon)
                    continue;
                ring.Add(n);
            }

            if (ring.Count < 2 || ring.Count > 64)
                return 0;

            for (int order = ring.Count; order >= 2; order--)
            {
                if (ring.Count % order != 0)
                    continue;
                if (IsRotationallySymmetric(ring, order))
                    return order - 1;
            }

            return 0;
        }

        private static bool IsRotationallySymmetric(List<ExternalAttachNode> ring, int order)
        {
            Quaternion rot = Quaternion.AngleAxis(360f / order, Vector3.up);
            var matched = new bool[ring.Count];

            foreach (ExternalAttachNode node in ring)
            {
                Vector3 targetPos = rot * node.Position;
                Vector3 targetDir = rot * node.Orientation;

                int found = -1;
                for (int i = 0; i < ring.Count; i++)
                {
                    if (matched[i])
                        continue;

                    ExternalAttachNode candidate = ring[i];
                    if (candidate.NodeType != node.NodeType || candidate.Size != node.Size)
                        continue;
                    if ((candidate.Position - targetPos).sqrMagnitude > SymPosTolSq)
                        continue;
                    if (Vector3.Dot(candidate.Orientation, targetDir) < 1f - SymDirTol)
                        continue;

                    found = i;
                    break;
                }

                if (found < 0)
                    return false;
                matched[found] = true;
            }

            return true;
        }

        private static double ClampDouble(double v, double min, double max)
        {
            if (double.IsNaN(v) || double.IsInfinity(v))
                return min;
            if (v < min)
                return min;
            if (v > max)
                return max;
            return v;
        }
    }
}
