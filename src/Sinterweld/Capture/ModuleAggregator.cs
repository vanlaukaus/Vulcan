using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using UnityEngine;
using Sinterweld.Core;

namespace Sinterweld.Capture
{
    internal sealed class DetectedModuleInfo
    {
        public PreservedModuleKind Kind;
        public int PartCount;
        public string CheckboxLabel;
    }

    internal sealed class AggregatedModuleResult
    {
        public readonly List<ConfigNode> ModuleNodes = new List<ConfigNode>();
        public readonly List<IntakeTransformDef> IntakeTransforms = new List<IntakeTransformDef>();
        public readonly List<LiftTransformDef> LiftTransforms = new List<LiftTransformDef>();
        public readonly List<AggregatedResource> AutoResources = new List<AggregatedResource>();
        public readonly List<string> PreservedSummary = new List<string>();
        public bool HasCustomCoL;
        public Vector3 CoLOffset;
    }

    internal static class ModuleAggregator
    {
        private const float MinAxisLiftCoeff = 0.01f;
        private const float MinTorque = 1e-4f;
        private const float LiftClusterCosThreshold = 0.999657f; // ~1.5 deg
        private const float AxisAlignedCosThreshold = 0.99999f;
        private const int MaxLiftClusters = 8;

        internal sealed class LiftingCluster
        {
            public Vector3 WeightedNormalSum;
            public Vector3 UnitNormal;
            public float TotalCoeff;
            public string Curve;
            public bool UseInternalDrag;
            public bool DisableBodyLift;
            public bool Omnidirectional;
        }

        private struct LiftingSummary
        {
            public int PartCount;
            public List<LiftingCluster> Clusters;
            public Vector3 CoLWeightedSum;
            public float TotalWeight;
        }

        private sealed class IntakeResourceBucket
        {
            public string ResourceName;
            public double TotalArea;
            public double WeightedSpeed;
            public double WeightedUnitScalar;
            public double MinKpaThreshold = double.PositiveInfinity;
            public double CheckOxygenWeight;
            public double DisableUnderwaterWeight;
            public double UnderwaterOnlyWeight;
            public Vector3 WeightedPosSum;
            public Vector3 WeightedForwardSum;
            public double BestAreaForCurve = -1.0;
            public FloatCurve BestMachCurve;
            public double BufferMaxAmount;
        }

        private struct IntakeSummary
        {
            public int PartCount;
            public double TotalArea;
            public Dictionary<string, IntakeResourceBucket> ByResource;
        }

        private struct ReactionWheelSummary
        {
            public int PartCount;
            public float Pitch;
            public float Yaw;
            public float Roll;
            public float MaxResponseSpeed;
            public Dictionary<string, double> InputResources;
        }

        private struct CommandSummary
        {
            public int PartCount;
            public bool HasHibernation;
            public double BestHibernationMult;
            public bool HibernateOnWarp;
            public string DefaultControlPointName;
            public Dictionary<string, double> BestInputResources;
        }

        private struct SasSummary
        {
            public int PartCount;
            public int MaxLevel;
            public Dictionary<string, double> InputResources;
        }

        private struct TransmitterSummary
        {
            public int PartCount;
            public AntennaType BestType;
            public double CombinedPower;
            public bool AnyCombinable;
            public double CombinableExponent;
            public float PacketInterval;
            public float PacketSize;
            public double PacketResourceCost;
        }

        private struct GeneratorSummary
        {
            public int PartCount;
            public Dictionary<string, double> OutputResources;
        }

        private struct RadiatorSummary
        {
            public int PartCount;
            public double TotalEnergyTransfer;
            public double WeightedOvercool;
            public bool AnyCoreRadiator;
            public bool AllParentOnly;
            public Dictionary<string, double> InputResources;
        }

        private struct InventorySummary
        {
            public int PartCount;
            public int TotalSlots;
            public float TotalVolumeLimit;
            public bool AllHaveVolumeLimit;
            public float TotalMassLimit;
            public bool AllHaveMassLimit;
        }

        private struct MechJebSummary
        {
            public int PartCount;
            public ConfigNode TemplateModuleNode;
        }

        private struct KosSummary
        {
            public int PartCount;
            public int TotalDiskSpace;
            public float BestEcPerInstruction;
            public float BestEcPerBytePerSecond;
            public float DiskSpaceCostFactor;
            public float DiskSpaceMassFactor;
            public string BootFile;
            public string NameTag;
        }

        public static List<DetectedModuleInfo> InspectSubtree(Part rootPart, List<Part> parts)
        {
            var detected = new List<DetectedModuleInfo>();
            if (rootPart == null || parts == null || parts.Count == 0)
                return detected;

            Vector3 originPos = rootPart.transform.position;
            Quaternion invRot = Quaternion.Inverse(rootPart.transform.rotation);

            LiftingSummary lift = CollectLifting(parts, originPos, invRot);
            if (lift.PartCount > 0 && lift.TotalWeight >= MinAxisLiftCoeff)
            {
                detected.Add(
                    new DetectedModuleInfo
                    {
                        Kind = PreservedModuleKind.LiftingSurface,
                        PartCount = lift.PartCount,
                        CheckboxLabel = FormatLiftingLabel(lift),
                    }
                );
            }

            IntakeSummary intake = CollectResourceIntakes(parts, originPos, invRot);
            if (intake.PartCount > 0 && intake.TotalArea > 1e-6)
            {
                detected.Add(
                    new DetectedModuleInfo
                    {
                        Kind = PreservedModuleKind.ResourceIntake,
                        PartCount = intake.PartCount,
                        CheckboxLabel = FormatIntakeLabel(intake),
                    }
                );
            }

            ReactionWheelSummary rw = CollectReactionWheels(parts, invRot);
            if (rw.PartCount > 0 && (rw.Pitch + rw.Yaw + rw.Roll) > MinTorque)
            {
                detected.Add(
                    new DetectedModuleInfo
                    {
                        Kind = PreservedModuleKind.ReactionWheel,
                        PartCount = rw.PartCount,
                        CheckboxLabel =
                            $"Reaction Wheels ({rw.PartCount}p — {rw.Pitch:0.#}/{rw.Yaw:0.#}/{rw.Roll:0.#} kN·m)",
                    }
                );
            }

            CommandSummary cmd = CollectUnmannedCommand(parts);
            if (cmd.PartCount > 0)
            {
                detected.Add(
                    new DetectedModuleInfo
                    {
                        Kind = PreservedModuleKind.Command,
                        PartCount = cmd.PartCount,
                        CheckboxLabel = $"Probe Control ({cmd.PartCount}p — unmanned)",
                    }
                );
            }

            SasSummary sas = CollectSas(parts);
            if (sas.PartCount > 0)
            {
                detected.Add(
                    new DetectedModuleInfo
                    {
                        Kind = PreservedModuleKind.Sas,
                        PartCount = sas.PartCount,
                        CheckboxLabel = $"SAS Assist ({sas.PartCount}p — Level {sas.MaxLevel})",
                    }
                );
            }

            TransmitterSummary tx = CollectTransmitters(parts);
            if (tx.PartCount > 0 && tx.CombinedPower > 0.0)
            {
                detected.Add(
                    new DetectedModuleInfo
                    {
                        Kind = PreservedModuleKind.DataTransmitter,
                        PartCount = tx.PartCount,
                        CheckboxLabel =
                            $"Antennas ({tx.PartCount}p — {FormatPower(tx.CombinedPower)} {tx.BestType})",
                    }
                );
            }

            GeneratorSummary gen = CollectAlwaysOnGenerators(parts);
            if (gen.PartCount > 0 && gen.OutputResources.Count > 0)
            {
                detected.Add(
                    new DetectedModuleInfo
                    {
                        Kind = PreservedModuleKind.Generator,
                        PartCount = gen.PartCount,
                        CheckboxLabel = $"RTG / Generators ({gen.PartCount}p — {FormatResourceRates(gen.OutputResources)})",
                    }
                );
            }

            RadiatorSummary rad = CollectActiveRadiators(parts);
            if (rad.PartCount > 0 && rad.TotalEnergyTransfer > 0.0)
            {
                detected.Add(
                    new DetectedModuleInfo
                    {
                        Kind = PreservedModuleKind.ActiveRadiator,
                        PartCount = rad.PartCount,
                        CheckboxLabel =
                            $"Active Radiators ({rad.PartCount}p — {FormatRadiatorTransfer(rad.TotalEnergyTransfer)})",
                    }
                );
            }

            InventorySummary inv = CollectInventories(parts);
            if (inv.PartCount > 0 && inv.TotalSlots > 0)
            {
                string vol = inv.AllHaveVolumeLimit ? $", {inv.TotalVolumeLimit:0} L" : "";
                detected.Add(
                    new DetectedModuleInfo
                    {
                        Kind = PreservedModuleKind.InventoryPart,
                        PartCount = inv.PartCount,
                        CheckboxLabel = $"Cargo Inventory ({inv.PartCount}p — {inv.TotalSlots} slots{vol})",
                    }
                );
            }

            MechJebSummary mj = CollectMechJeb(parts);
            if (mj.PartCount > 0)
            {
                detected.Add(
                    new DetectedModuleInfo
                    {
                        Kind = PreservedModuleKind.MechJeb,
                        PartCount = mj.PartCount,
                        CheckboxLabel = $"MechJeb2 ({mj.PartCount}p — autopilot core)",
                    }
                );
            }

            KosSummary kos = CollectKos(parts);
            if (kos.PartCount > 0)
            {
                detected.Add(
                    new DetectedModuleInfo
                    {
                        Kind = PreservedModuleKind.Kos,
                        PartCount = kos.PartCount,
                        CheckboxLabel = $"kOS Processor ({kos.PartCount}p — {FormatBytes(kos.TotalDiskSpace)})",
                    }
                );
            }

            return detected;
        }

        public static AggregatedModuleResult BuildSelectedModules(
            List<Part> parts,
            Vector3 weldOriginWorldPos,
            Quaternion weldOriginWorldRot,
            HashSet<PreservedModuleKind> selected
        )
        {
            var result = new AggregatedModuleResult();
            if (parts == null || parts.Count == 0 || selected == null || selected.Count == 0)
                return result;

            Quaternion invRot = Quaternion.Inverse(weldOriginWorldRot);

            if (selected.Contains(PreservedModuleKind.LiftingSurface))
                EmitLiftingSurfaces(parts, weldOriginWorldPos, invRot, result);

            if (selected.Contains(PreservedModuleKind.ResourceIntake))
                EmitResourceIntakes(parts, weldOriginWorldPos, invRot, result);

            if (selected.Contains(PreservedModuleKind.ReactionWheel))
                EmitReactionWheel(parts, invRot, result);

            bool includedCommand = false;
            if (selected.Contains(PreservedModuleKind.Command))
                includedCommand = EmitCommand(parts, result);

            if (selected.Contains(PreservedModuleKind.Sas))
                EmitSas(parts, standalone: !includedCommand, result);

            if (selected.Contains(PreservedModuleKind.DataTransmitter))
                EmitDataTransmitter(parts, result);

            if (selected.Contains(PreservedModuleKind.Generator))
                EmitGenerator(parts, result);

            if (selected.Contains(PreservedModuleKind.ActiveRadiator))
                EmitActiveRadiator(parts, result);

            if (selected.Contains(PreservedModuleKind.InventoryPart))
                EmitInventoryPart(parts, result);

            if (selected.Contains(PreservedModuleKind.MechJeb))
                EmitMechJeb(parts, result);

            if (selected.Contains(PreservedModuleKind.Kos))
                EmitKos(parts, result);

            return result;
        }

        private static LiftingSummary CollectLifting(
            List<Part> parts,
            Vector3 weldOriginWorldPos,
            Quaternion invWeldRot
        )
        {
            var sum = new LiftingSummary
            {
                Clusters = new List<LiftingCluster>(),
            };

            for (int i = 0; i < parts.Count; i++)
            {
                Part part = parts[i];
                if (part?.Modules == null)
                    continue;

                bool partCounted = false;
                for (int m = 0; m < part.Modules.Count; m++)
                {
                    if (!(part.Modules[m] is ModuleLiftingSurface mls) || mls is ModuleControlSurface)
                        continue;

                    float coeff = mls.deflectionLiftCoeff;
                    if (coeff <= 1e-4f || float.IsNaN(coeff) || float.IsInfinity(coeff))
                        continue;

                    if (!partCounted)
                    {
                        sum.PartCount++;
                        partCounted = true;
                    }

                    Vector3 worldNormal = ResolveLiftWorldNormal(part, mls);
                    Vector3 localNormal = invWeldRot * worldNormal;
                    if (localNormal.sqrMagnitude > 1e-8f)
                        localNormal.Normalize();
                    else
                        localNormal = Vector3.forward;

                    string curve = string.IsNullOrEmpty(mls.liftingSurfaceCurve) ? "Default" : mls.liftingSurfaceCurve;
                    AddToLiftingClusters(
                        sum.Clusters,
                        localNormal,
                        coeff,
                        curve,
                        mls.useInternalDragModel,
                        mls.disableBodyLift,
                        mls.omnidirectional
                    );

                    Vector3 partColWorld = part.transform.TransformPoint(part.CoLOffset);
                    Vector3 partColLocal = invWeldRot * (partColWorld - weldOriginWorldPos);
                    sum.CoLWeightedSum += partColLocal * coeff;
                    sum.TotalWeight += coeff;
                }
            }

            ConsolidateLiftingClusters(sum.Clusters);
            return sum;
        }

        internal static void AddToLiftingClusters(
            List<LiftingCluster> clusters,
            Vector3 localNormal,
            float coeff,
            string curve,
            bool useInternalDrag,
            bool disableBodyLift,
            bool omnidirectional
        )
        {
            if (localNormal.sqrMagnitude <= 1e-8f)
                localNormal = Vector3.forward;
            else
                localNormal.Normalize();

            LiftingCluster best = null;
            float bestAlignment = LiftClusterCosThreshold;
            bool bestFlip = false;

            for (int i = 0; i < clusters.Count; i++)
            {
                LiftingCluster c = clusters[i];
                if (
                    c.UseInternalDrag != useInternalDrag
                    || c.DisableBodyLift != disableBodyLift
                    || c.Omnidirectional != omnidirectional
                    || !string.Equals(c.Curve, curve, StringComparison.Ordinal)
                )
                {
                    continue;
                }

                float dot = Vector3.Dot(localNormal, c.UnitNormal);
                float alignment = omnidirectional ? Mathf.Abs(dot) : dot;
                if (alignment >= bestAlignment)
                {
                    bestAlignment = alignment;
                    best = c;
                    bestFlip = omnidirectional && dot < 0f;
                }
            }

            if (best != null)
            {
                Vector3 aligned = bestFlip ? -localNormal : localNormal;
                best.WeightedNormalSum += aligned * coeff;
                best.TotalCoeff += coeff;
                if (best.WeightedNormalSum.sqrMagnitude > 1e-8f)
                    best.UnitNormal = best.WeightedNormalSum.normalized;
            }
            else
            {
                Vector3 canonical = omnidirectional ? CanonicalizeOmnidirectionalNormal(localNormal) : localNormal;
                clusters.Add(
                    new LiftingCluster
                    {
                        WeightedNormalSum = canonical * coeff,
                        UnitNormal = canonical,
                        TotalCoeff = coeff,
                        Curve = curve,
                        UseInternalDrag = useInternalDrag,
                        DisableBodyLift = disableBodyLift,
                        Omnidirectional = omnidirectional,
                    }
                );
            }
        }

        internal static void ConsolidateLiftingClusters(List<LiftingCluster> clusters)
        {
            if (clusters == null || clusters.Count <= 1)
                return;

            clusters.Sort((a, b) => b.TotalCoeff.CompareTo(a.TotalCoeff));

            while (clusters.Count > MaxLiftClusters)
            {
                LiftingCluster tail = clusters[clusters.Count - 1];
                clusters.RemoveAt(clusters.Count - 1);

                int targetIdx = 0;
                float bestScore = float.NegativeInfinity;
                bool flip = false;

                for (int i = 0; i < clusters.Count; i++)
                {
                    LiftingCluster cand = clusters[i];
                    float dot = Vector3.Dot(tail.UnitNormal, cand.UnitNormal);
                    bool canFlip = cand.Omnidirectional && tail.Omnidirectional;
                    float score = canFlip ? Mathf.Abs(dot) : dot;
                    if (cand.UseInternalDrag == tail.UseInternalDrag)
                        score += 0.25f;

                    if (score > bestScore)
                    {
                        bestScore = score;
                        targetIdx = i;
                        flip = canFlip && dot < 0f;
                    }
                }

                LiftingCluster dst = clusters[targetIdx];
                Vector3 aligned = flip ? -tail.UnitNormal : tail.UnitNormal;
                dst.WeightedNormalSum += aligned * tail.TotalCoeff;
                dst.TotalCoeff += tail.TotalCoeff;
                if (dst.WeightedNormalSum.sqrMagnitude > 1e-8f)
                    dst.UnitNormal = dst.WeightedNormalSum.normalized;
            }
        }

        private static Vector3 CanonicalizeOmnidirectionalNormal(Vector3 n)
        {
            float ax = Mathf.Abs(n.x);
            float ay = Mathf.Abs(n.y);
            float az = Mathf.Abs(n.z);

            if (az >= ay && az >= ax)
                return n.z < 0f ? -n : n;
            if (ay >= ax)
                return n.y < 0f ? -n : n;
            return n.x < 0f ? -n : n;
        }

        private static Vector3 ResolveLiftWorldNormal(Part part, ModuleLiftingSurface mls)
        {
            Transform refT = part.transform;
            if (!string.IsNullOrEmpty(mls.transformName))
            {
                Transform named = part.FindModelTransform(mls.transformName);
                if (named != null)
                    refT = named;
            }

            Vector3 dir;
            switch (mls.transformDir)
            {
                case ModuleLiftingSurface.TransformDir.X:
                    dir = refT.right;
                    break;
                case ModuleLiftingSurface.TransformDir.Y:
                    dir = refT.up;
                    break;
                default:
                    dir = refT.forward;
                    break;
            }

            return mls.transformSign < 0f ? -dir : dir;
        }

        internal static Quaternion BuildLiftTransformRotation(Vector3 normal)
        {
            Vector3 fwd = normal.sqrMagnitude > 1e-8f ? normal.normalized : Vector3.forward;
            Vector3 upRef = Mathf.Abs(Vector3.Dot(fwd, Vector3.up)) > 0.99f ? Vector3.right : Vector3.up;
            return Quaternion.LookRotation(fwd, upRef);
        }

        private static void EmitLiftingSurfaces(
            List<Part> parts,
            Vector3 weldOriginWorldPos,
            Quaternion invWeldRot,
            AggregatedModuleResult result
        )
        {
            LiftingSummary sum = CollectLifting(parts, weldOriginWorldPos, invWeldRot);
            if (sum.PartCount == 0 || sum.TotalWeight < MinAxisLiftCoeff || sum.Clusters == null)
                return;

            Vector3 colOffset = sum.CoLWeightedSum / sum.TotalWeight;
            int emitted = 0;

            for (int i = 0; i < sum.Clusters.Count; i++)
            {
                LiftingCluster cluster = sum.Clusters[i];
                if (cluster.TotalCoeff < MinAxisLiftCoeff)
                    continue;

                Vector3 n = cluster.UnitNormal;
                if (n.sqrMagnitude <= 1e-8f)
                    n = Vector3.forward;
                else
                    n.Normalize();

                var mod = new ConfigNode("MODULE");
                mod.AddValue("name", "ModuleLiftingSurface");
                mod.AddValue("useInternalDragModel", cluster.UseInternalDrag ? "True" : "False");
                mod.AddValue("deflectionLiftCoeff", ConfigFormat.Float(cluster.TotalCoeff));

                if (TryGetAlignedRootAxis(n, out string axisDir, out float axisSign))
                {
                    mod.AddValue("transformDir", axisDir);
                    mod.AddValue("transformSign", axisSign < 0f ? "-1" : "1");
                }
                else
                {
                    // Offset localPosition so baseTransform.TransformPoint(CoLOffset) == CoLOffset,
                    // keeping the editor CoL marker aligned with FixedUpdate's force point.
                    string transformName = $"sinterweld_lift_{emitted}";
                    Quaternion liftRot = BuildLiftTransformRotation(n);
                    Vector3 compensatedPos = colOffset - (liftRot * colOffset);
                    result.LiftTransforms.Add(
                        new LiftTransformDef
                        {
                            Name = transformName,
                            Position = compensatedPos,
                            Normal = n,
                        }
                    );
                    mod.AddValue("transformName", transformName);
                    mod.AddValue("transformDir", "Z");
                    mod.AddValue("transformSign", "1");
                }

                mod.AddValue("disableBodyLift", cluster.DisableBodyLift ? "True" : "False");
                if (!cluster.Omnidirectional)
                    mod.AddValue("omnidirectional", "False");
                if (!string.IsNullOrEmpty(cluster.Curve) && !string.Equals(cluster.Curve, "Default", StringComparison.Ordinal))
                    mod.AddValue("liftingSurfaceCurve", cluster.Curve);

                result.ModuleNodes.Add(mod);
                emitted++;
            }

            if (emitted > 0)
            {
                result.HasCustomCoL = true;
                result.CoLOffset = colOffset;
                string planeSuffix = emitted > 1 ? $", {emitted} planes" : "";
                result.PreservedSummary.Add($"LiftingSurface({sum.TotalWeight:F2}{planeSuffix})");
            }
        }

        private static bool TryGetAlignedRootAxis(Vector3 n, out string dir, out float sign)
        {
            if (Mathf.Abs(n.z) >= AxisAlignedCosThreshold)
            {
                dir = "Z";
                sign = n.z >= 0f ? 1f : -1f;
                return true;
            }
            if (Mathf.Abs(n.y) >= AxisAlignedCosThreshold)
            {
                dir = "Y";
                sign = n.y >= 0f ? 1f : -1f;
                return true;
            }
            if (Mathf.Abs(n.x) >= AxisAlignedCosThreshold)
            {
                dir = "X";
                sign = n.x >= 0f ? 1f : -1f;
                return true;
            }
            dir = null;
            sign = 1f;
            return false;
        }

        private static IntakeSummary CollectResourceIntakes(
            List<Part> parts,
            Vector3 weldOriginWorldPos,
            Quaternion invWeldRot
        )
        {
            var sum = new IntakeSummary
            {
                ByResource = new Dictionary<string, IntakeResourceBucket>(StringComparer.Ordinal),
            };

            for (int i = 0; i < parts.Count; i++)
            {
                Part part = parts[i];
                if (part?.Modules == null)
                    continue;

                bool partCounted = false;
                var partBufferCounted = new HashSet<string>(StringComparer.Ordinal);

                for (int m = 0; m < part.Modules.Count; m++)
                {
                    if (!(part.Modules[m] is ModuleResourceIntake mri))
                        continue;

                    if (
                        string.IsNullOrEmpty(mri.resourceName)
                        || mri.area <= 0.0
                        || double.IsNaN(mri.area)
                        || double.IsInfinity(mri.area)
                    )
                        continue;

                    if (!partCounted)
                    {
                        sum.PartCount++;
                        partCounted = true;
                    }

                    if (!sum.ByResource.TryGetValue(mri.resourceName, out IntakeResourceBucket bucket))
                    {
                        bucket = new IntakeResourceBucket { ResourceName = mri.resourceName };
                        sum.ByResource[mri.resourceName] = bucket;
                    }

                    double a = mri.area;
                    sum.TotalArea += a;
                    bucket.TotalArea += a;
                    bucket.WeightedSpeed += (mri.intakeSpeed > 0.0 ? mri.intakeSpeed : 10.0) * a;
                    bucket.WeightedUnitScalar += (mri.unitScalar > 0.0 ? mri.unitScalar : 0.2) * a;
                    if (mri.kPaThreshold < bucket.MinKpaThreshold)
                        bucket.MinKpaThreshold = mri.kPaThreshold;
                    if (mri.checkForOxygen)
                        bucket.CheckOxygenWeight += a;
                    if (mri.disableUnderwater)
                        bucket.DisableUnderwaterWeight += a;
                    if (mri.underwaterOnly)
                        bucket.UnderwaterOnlyWeight += a;

                    Transform it = mri.intakeTransform;
                    if (it == null && !string.IsNullOrEmpty(mri.intakeTransformName))
                        it = part.FindModelTransform(mri.intakeTransformName);
                    if (it == null)
                        it = part.transform;

                    Vector3 localPos = invWeldRot * (it.position - weldOriginWorldPos);
                    Vector3 localFwd = invWeldRot * it.forward;
                    if (localFwd.sqrMagnitude > 1e-8f)
                        localFwd.Normalize();
                    else
                        localFwd = Vector3.up;

                    float w = (float)a;
                    bucket.WeightedPosSum += localPos * w;
                    bucket.WeightedForwardSum += localFwd * w;

                    if (a > bucket.BestAreaForCurve && mri.machCurve?.Curve != null && mri.machCurve.Curve.length > 0)
                    {
                        bucket.BestAreaForCurve = a;
                        bucket.BestMachCurve = mri.machCurve;
                    }

                    if (partBufferCounted.Add(mri.resourceName) && part.Resources != null)
                    {
                        PartResource pr = part.Resources[mri.resourceName];
                        if (pr != null && pr.maxAmount > 0.0)
                            bucket.BufferMaxAmount += pr.maxAmount;
                    }
                }
            }

            return sum;
        }

        private static void EmitResourceIntakes(
            List<Part> parts,
            Vector3 weldOriginWorldPos,
            Quaternion invWeldRot,
            AggregatedModuleResult result
        )
        {
            IntakeSummary sum = CollectResourceIntakes(parts, weldOriginWorldPos, invWeldRot);
            if (sum.PartCount == 0 || sum.ByResource.Count == 0)
                return;

            foreach (IntakeResourceBucket b in sum.ByResource.Values)
            {
                if (b.TotalArea <= 1e-6)
                    continue;

                string transformName = "sinterweld_intake_" + SanitizeTransformSuffix(b.ResourceName);
                float invTotal = 1f / (float)b.TotalArea;
                Vector3 pos = b.WeightedPosSum * invTotal;
                Vector3 fwd = b.WeightedForwardSum;
                fwd = fwd.sqrMagnitude > 1e-8f ? fwd.normalized : Vector3.up;

                result.IntakeTransforms.Add(
                    new IntakeTransformDef
                    {
                        Name = transformName,
                        Position = pos,
                        Forward = fwd,
                    }
                );

                var mod = new ConfigNode("MODULE");
                mod.AddValue("name", "ModuleResourceIntake");
                mod.AddValue("resourceName", b.ResourceName);
                mod.AddValue("checkForOxygen", b.CheckOxygenWeight >= b.TotalArea * 0.5 ? "True" : "False");
                mod.AddValue("area", ConfigFormat.Double(b.TotalArea));
                mod.AddValue("intakeSpeed", ConfigFormat.Double(b.WeightedSpeed / b.TotalArea));
                mod.AddValue("unitScalar", ConfigFormat.Double(b.WeightedUnitScalar / b.TotalArea));
                mod.AddValue("intakeTransformName", transformName);
                if (!double.IsInfinity(b.MinKpaThreshold) && b.MinKpaThreshold > 0.0)
                    mod.AddValue("kPaThreshold", ConfigFormat.Double(b.MinKpaThreshold));
                if (b.DisableUnderwaterWeight >= b.TotalArea * 0.5)
                    mod.AddValue("disableUnderwater", "True");
                if (b.UnderwaterOnlyWeight >= b.TotalArea * 0.5)
                    mod.AddValue("underwaterOnly", "True");

                if (b.BestMachCurve?.Curve != null && b.BestMachCurve.Curve.length > 0)
                {
                    ConfigNode curveNode = mod.AddNode("machCurve");
                    Keyframe[] keys = b.BestMachCurve.Curve.keys;
                    for (int k = 0; k < keys.Length; k++)
                    {
                        Keyframe kf = keys[k];
                        curveNode.AddValue(
                            "key",
                            string.Format(
                                CultureInfo.InvariantCulture,
                                "{0:R} {1:R} {2:R} {3:R}",
                                kf.time,
                                kf.value,
                                kf.inTangent,
                                kf.outTangent
                            )
                        );
                    }
                }

                result.ModuleNodes.Add(mod);

                double bufferAmount = b.BufferMaxAmount > 0.0 ? b.BufferMaxAmount : Math.Max(1.0, b.TotalArea * 200.0);
                result.AutoResources.Add(
                    new AggregatedResource
                    {
                        Name = b.ResourceName,
                        Amount = bufferAmount,
                        MaxAmount = bufferAmount,
                        FlowState = true,
                        FlowMode = PartResource.FlowMode.Both,
                        IsTweakable = false,
                    }
                );
            }

            result.PreservedSummary.Add($"Intake(area={sum.TotalArea:0.####})");
        }

        private static string SanitizeTransformSuffix(string name)
        {
            if (string.IsNullOrEmpty(name))
                return "air";
            var chars = new char[name.Length];
            for (int i = 0; i < name.Length; i++)
                chars[i] = char.IsLetterOrDigit(name[i]) ? name[i] : '_';
            return new string(chars);
        }

        private static string FormatIntakeLabel(IntakeSummary intake)
        {
            var resNames = new List<string>(intake.ByResource.Keys);
            string kinds = resNames.Count > 0 ? string.Join("+", resNames) : "Air";
            return $"Air Intakes ({intake.PartCount}p — area {intake.TotalArea:0.###}, {kinds})";
        }

        private static ReactionWheelSummary CollectReactionWheels(List<Part> parts, Quaternion invWeldRot)
        {
            var sum = new ReactionWheelSummary
            {
                MaxResponseSpeed = 30f,
                InputResources = new Dictionary<string, double>(StringComparer.Ordinal),
            };

            for (int i = 0; i < parts.Count; i++)
            {
                Part part = parts[i];
                if (part?.Modules == null)
                    continue;

                bool partCounted = false;
                for (int m = 0; m < part.Modules.Count; m++)
                {
                    if (!(part.Modules[m] is ModuleReactionWheel rw))
                        continue;

                    if (rw.PitchTorque <= 0f && rw.YawTorque <= 0f && rw.RollTorque <= 0f)
                        continue;

                    if (!partCounted)
                    {
                        sum.PartCount++;
                        partCounted = true;
                    }

                    // KSP part axes: X = pitch, Y = roll, Z = yaw.
                    Matrix4x4 r = Matrix4x4.Rotate(invWeldRot * part.transform.rotation);
                    sum.Pitch += rw.PitchTorque * r.m00 * r.m00 + rw.RollTorque * r.m01 * r.m01 + rw.YawTorque * r.m02 * r.m02;
                    sum.Roll += rw.PitchTorque * r.m10 * r.m10 + rw.RollTorque * r.m11 * r.m11 + rw.YawTorque * r.m12 * r.m12;
                    sum.Yaw += rw.PitchTorque * r.m20 * r.m20 + rw.RollTorque * r.m21 * r.m21 + rw.YawTorque * r.m22 * r.m22;

                    if (rw.torqueResponseSpeed > sum.MaxResponseSpeed)
                        sum.MaxResponseSpeed = rw.torqueResponseSpeed;

                    AccumulateResources(rw.resHandler?.inputResources, sum.InputResources);
                }
            }

            return sum;
        }

        private static void EmitReactionWheel(
            List<Part> parts,
            Quaternion invWeldRot,
            AggregatedModuleResult result
        )
        {
            ReactionWheelSummary sum = CollectReactionWheels(parts, invWeldRot);
            if (sum.PartCount == 0 || (sum.Pitch + sum.Yaw + sum.Roll) <= MinTorque)
                return;

            var mod = new ConfigNode("MODULE");
            mod.AddValue("name", "ModuleReactionWheel");
            mod.AddValue("PitchTorque", ConfigFormat.Float(sum.Pitch));
            mod.AddValue("YawTorque", ConfigFormat.Float(sum.Yaw));
            mod.AddValue("RollTorque", ConfigFormat.Float(sum.Roll));
            mod.AddValue("torqueResponseSpeed", ConfigFormat.Float(sum.MaxResponseSpeed));
            WriteResourceNodes(mod, "RESOURCE", sum.InputResources);
            result.ModuleNodes.Add(mod);
            result.PreservedSummary.Add($"ReactionWheel({sum.Pitch:0.#}/{sum.Yaw:0.#}/{sum.Roll:0.#})");
        }

        private static CommandSummary CollectUnmannedCommand(List<Part> parts)
        {
            var sum = new CommandSummary
            {
                BestHibernationMult = 1.0,
                DefaultControlPointName = "Up",
            };
            double bestInputTotal = double.PositiveInfinity;

            for (int i = 0; i < parts.Count; i++)
            {
                Part part = parts[i];
                if (part?.Modules == null)
                    continue;

                bool partCounted = false;
                for (int m = 0; m < part.Modules.Count; m++)
                {
                    if (!(part.Modules[m] is ModuleCommand mc) || mc.minimumCrew > 0)
                        continue;

                    if (!partCounted)
                    {
                        sum.PartCount++;
                        partCounted = true;
                    }

                    if (mc.hasHibernation)
                    {
                        sum.HasHibernation = true;
                        if (mc.hibernationMultiplier > 0.0 && mc.hibernationMultiplier < sum.BestHibernationMult)
                            sum.BestHibernationMult = mc.hibernationMultiplier;
                    }
                    sum.HibernateOnWarp |= mc.hibernateOnWarp;

                    if (sum.PartCount == 1 && !string.IsNullOrEmpty(mc.defaultControlPointDisplayName))
                        sum.DefaultControlPointName = mc.defaultControlPointDisplayName;

                    // Use the lowest idle draw instead of summing every structural probe core.
                    var localRes = new Dictionary<string, double>(StringComparer.Ordinal);
                    AccumulateResources(mc.resHandler?.inputResources, localRes);
                    double totalRate = SumValues(localRes);
                    if (totalRate < bestInputTotal)
                    {
                        bestInputTotal = totalRate;
                        sum.BestInputResources = localRes;
                    }
                }
            }

            return sum;
        }

        private static bool EmitCommand(List<Part> parts, AggregatedModuleResult result)
        {
            CommandSummary sum = CollectUnmannedCommand(parts);
            if (sum.PartCount == 0)
                return false;

            var mod = new ConfigNode("MODULE");
            mod.AddValue("name", "ModuleCommand");
            mod.AddValue("minimumCrew", "0");
            if (sum.HasHibernation)
            {
                mod.AddValue("hasHibernation", "True");
                mod.AddValue("hibernationMultiplier", ConfigFormat.Double(sum.BestHibernationMult));
                if (sum.HibernateOnWarp)
                    mod.AddValue("hibernateOnWarp", "True");
            }
            if (!string.IsNullOrEmpty(sum.DefaultControlPointName))
                mod.AddValue("defaultControlPointDisplayName", sum.DefaultControlPointName);
            WriteResourceNodes(mod, "RESOURCE", sum.BestInputResources);
            result.ModuleNodes.Add(mod);
            result.PreservedSummary.Add("Command(unmanned)");
            return true;
        }

        private static SasSummary CollectSas(List<Part> parts)
        {
            var sum = new SasSummary { MaxLevel = -1 };

            for (int i = 0; i < parts.Count; i++)
            {
                Part part = parts[i];
                if (part?.Modules == null)
                    continue;

                bool partCounted = false;
                for (int m = 0; m < part.Modules.Count; m++)
                {
                    if (!(part.Modules[m] is ModuleSAS sas))
                        continue;

                    if (!partCounted)
                    {
                        sum.PartCount++;
                        partCounted = true;
                    }

                    if (sas.SASServiceLevel > sum.MaxLevel)
                    {
                        sum.MaxLevel = sas.SASServiceLevel;
                        var res = new Dictionary<string, double>(StringComparer.Ordinal);
                        AccumulateResources(sas.resHandler?.inputResources, res);
                        sum.InputResources = res;
                    }
                }
            }

            if (sum.MaxLevel < 0)
                sum.MaxLevel = 0;
            return sum;
        }

        private static void EmitSas(List<Part> parts, bool standalone, AggregatedModuleResult result)
        {
            SasSummary sum = CollectSas(parts);
            if (sum.PartCount == 0)
                return;

            var mod = new ConfigNode("MODULE");
            mod.AddValue("name", "ModuleSAS");
            mod.AddValue("SASServiceLevel", sum.MaxLevel.ToString(CultureInfo.InvariantCulture));
            if (standalone)
                mod.AddValue("standalone", "True");
            WriteResourceNodes(mod, "RESOURCE", sum.InputResources);
            result.ModuleNodes.Add(mod);
            result.PreservedSummary.Add($"SAS(L{sum.MaxLevel})");
        }

        private static TransmitterSummary CollectTransmitters(List<Part> parts)
        {
            var sum = new TransmitterSummary
            {
                BestType = AntennaType.INTERNAL,
                CombinableExponent = 0.75,
                PacketInterval = 0.6f,
                PacketSize = 2f,
                PacketResourceCost = 12.0,
            };

            double maxCombinablePower = 0.0;
            double sumCombinablePower = 0.0;
            double weightedExpSum = 0.0;
            double maxNonCombinablePower = 0.0;
            double bestPacketSourcePower = -1.0;
            bool bestPacketSourceIsNonInternal = false;

            for (int i = 0; i < parts.Count; i++)
            {
                Part part = parts[i];
                if (part?.Modules == null)
                    continue;

                bool partCounted = false;
                for (int m = 0; m < part.Modules.Count; m++)
                {
                    if (!(part.Modules[m] is ModuleDataTransmitter tx) || tx.antennaPower <= 0.0)
                        continue;

                    if (!partCounted)
                    {
                        sum.PartCount++;
                        partCounted = true;
                    }

                    if (AntennaRank(tx.antennaType) > AntennaRank(sum.BestType))
                        sum.BestType = tx.antennaType;

                    if (tx.antennaCombinable)
                    {
                        sum.AnyCombinable = true;
                        double exp = tx.antennaCombinableExponent > 0.0 ? tx.antennaCombinableExponent : 0.75;
                        if (tx.antennaPower > maxCombinablePower)
                            maxCombinablePower = tx.antennaPower;
                        sumCombinablePower += tx.antennaPower;
                        weightedExpSum += tx.antennaPower * exp;
                    }
                    else if (tx.antennaPower > maxNonCombinablePower)
                    {
                        maxNonCombinablePower = tx.antennaPower;
                    }

                    bool nonInternal = tx.antennaType != AntennaType.INTERNAL;
                    if (
                        (nonInternal && !bestPacketSourceIsNonInternal)
                        || (nonInternal == bestPacketSourceIsNonInternal && tx.antennaPower > bestPacketSourcePower)
                    )
                    {
                        bestPacketSourcePower = tx.antennaPower;
                        bestPacketSourceIsNonInternal = nonInternal;
                        sum.PacketInterval = tx.packetInterval > 0f ? tx.packetInterval : 0.6f;
                        sum.PacketSize = tx.packetSize > 0f ? tx.packetSize : 2f;
                        sum.PacketResourceCost = tx.packetResourceCost > 0.0 ? tx.packetResourceCost : 12.0;
                    }
                }
            }

            double combinableTotal = 0.0;
            if (maxCombinablePower > 0.0 && sumCombinablePower > 0.0)
            {
                sum.CombinableExponent = weightedExpSum / sumCombinablePower;
                combinableTotal =
                    maxCombinablePower * Math.Pow(sumCombinablePower / maxCombinablePower, sum.CombinableExponent);
            }

            sum.CombinedPower = Math.Max(combinableTotal, maxNonCombinablePower);
            return sum;
        }

        private static void EmitDataTransmitter(List<Part> parts, AggregatedModuleResult result)
        {
            TransmitterSummary sum = CollectTransmitters(parts);
            if (sum.PartCount == 0 || sum.CombinedPower <= 0.0)
                return;

            var mod = new ConfigNode("MODULE");
            mod.AddValue("name", "ModuleDataTransmitter");
            mod.AddValue("antennaType", sum.BestType.ToString());
            mod.AddValue("packetInterval", ConfigFormat.Float(sum.PacketInterval));
            mod.AddValue("packetSize", ConfigFormat.Float(sum.PacketSize));
            mod.AddValue("packetResourceCost", ConfigFormat.Double(sum.PacketResourceCost));
            mod.AddValue("requiredResource", "ElectricCharge");
            mod.AddValue("antennaPower", ConfigFormat.Double(sum.CombinedPower));
            if (sum.AnyCombinable)
            {
                mod.AddValue("antennaCombinable", "True");
                mod.AddValue("antennaCombinableExponent", ConfigFormat.Double(sum.CombinableExponent));
            }
            result.ModuleNodes.Add(mod);
            result.PreservedSummary.Add($"Antenna({FormatPower(sum.CombinedPower)})");
        }

        private static GeneratorSummary CollectAlwaysOnGenerators(List<Part> parts)
        {
            var sum = new GeneratorSummary
            {
                OutputResources = new Dictionary<string, double>(StringComparer.Ordinal),
            };

            for (int i = 0; i < parts.Count; i++)
            {
                Part part = parts[i];
                if (part?.Modules == null)
                    continue;

                bool partCounted = false;
                for (int m = 0; m < part.Modules.Count; m++)
                {
                    if (!(part.Modules[m] is ModuleGenerator gen) || !gen.isAlwaysActive)
                        continue;

                    if (gen.resHandler?.inputResources != null && gen.resHandler.inputResources.Count > 0)
                        continue;

                    if (gen.resHandler?.outputResources == null || gen.resHandler.outputResources.Count == 0)
                        continue;

                    if (!partCounted)
                    {
                        sum.PartCount++;
                        partCounted = true;
                    }

                    AccumulateResources(gen.resHandler.outputResources, sum.OutputResources);
                }
            }

            return sum;
        }

        private static void EmitGenerator(List<Part> parts, AggregatedModuleResult result)
        {
            GeneratorSummary sum = CollectAlwaysOnGenerators(parts);
            if (sum.PartCount == 0 || sum.OutputResources.Count == 0)
                return;

            var mod = new ConfigNode("MODULE");
            mod.AddValue("name", "ModuleGenerator");
            mod.AddValue("isAlwaysActive", "True");
            WriteResourceNodes(mod, "OUTPUT_RESOURCE", sum.OutputResources);
            result.ModuleNodes.Add(mod);
            result.PreservedSummary.Add($"Generator({FormatResourceRates(sum.OutputResources)})");
        }

        private static RadiatorSummary CollectActiveRadiators(List<Part> parts)
        {
            var sum = new RadiatorSummary
            {
                AllParentOnly = true,
                InputResources = new Dictionary<string, double>(StringComparer.Ordinal),
            };

            for (int i = 0; i < parts.Count; i++)
            {
                Part part = parts[i];
                if (part?.Modules == null)
                    continue;

                bool partCounted = false;
                for (int m = 0; m < part.Modules.Count; m++)
                {
                    if (!(part.Modules[m] is ModuleActiveRadiator rad) || rad.maxEnergyTransfer <= 0.0)
                        continue;

                    if (!partCounted)
                    {
                        sum.PartCount++;
                        partCounted = true;
                    }

                    sum.TotalEnergyTransfer += rad.maxEnergyTransfer;
                    sum.WeightedOvercool += rad.overcoolFactor * rad.maxEnergyTransfer;
                    sum.AnyCoreRadiator |= rad.isCoreRadiator;
                    sum.AllParentOnly &= rad.parentCoolingOnly;
                    AccumulateResources(rad.resHandler?.inputResources, sum.InputResources);
                }
            }

            return sum;
        }

        private static void EmitActiveRadiator(List<Part> parts, AggregatedModuleResult result)
        {
            RadiatorSummary sum = CollectActiveRadiators(parts);
            if (sum.PartCount == 0 || sum.TotalEnergyTransfer <= 0.0)
                return;

            double overcool = sum.WeightedOvercool / sum.TotalEnergyTransfer;
            if (overcool <= 0.0 || double.IsNaN(overcool))
                overcool = 0.25;

            var mod = new ConfigNode("MODULE");
            mod.AddValue("name", "ModuleActiveRadiator");
            mod.AddValue("maxEnergyTransfer", ConfigFormat.Double(sum.TotalEnergyTransfer));
            mod.AddValue("overcoolFactor", ConfigFormat.Double(overcool));
            mod.AddValue("isCoreRadiator", sum.AnyCoreRadiator ? "True" : "False");
            mod.AddValue("parentCoolingOnly", sum.AllParentOnly ? "True" : "False");
            WriteResourceNodes(mod, "RESOURCE", sum.InputResources);
            result.ModuleNodes.Add(mod);
            result.PreservedSummary.Add($"Radiator({FormatRadiatorTransfer(sum.TotalEnergyTransfer)})");
        }

        private static InventorySummary CollectInventories(List<Part> parts)
        {
            var sum = new InventorySummary
            {
                AllHaveVolumeLimit = true,
                AllHaveMassLimit = true,
            };

            for (int i = 0; i < parts.Count; i++)
            {
                Part part = parts[i];
                if (part?.Modules == null)
                    continue;

                bool partCounted = false;
                for (int m = 0; m < part.Modules.Count; m++)
                {
                    if (!(part.Modules[m] is ModuleInventoryPart inv) || inv.InventorySlots <= 0)
                        continue;

                    if (!partCounted)
                    {
                        sum.PartCount++;
                        partCounted = true;
                    }

                    sum.TotalSlots += inv.InventorySlots;

                    if (inv.packedVolumeLimit > 0f)
                        sum.TotalVolumeLimit += inv.packedVolumeLimit;
                    else
                        sum.AllHaveVolumeLimit = false;

                    if (inv.massLimit > 0f)
                        sum.TotalMassLimit += inv.massLimit;
                    else
                        sum.AllHaveMassLimit = false;
                }
            }

            sum.TotalSlots = Math.Min(sum.TotalSlots, 99);
            return sum;
        }

        private static void EmitInventoryPart(List<Part> parts, AggregatedModuleResult result)
        {
            InventorySummary sum = CollectInventories(parts);
            if (sum.PartCount == 0 || sum.TotalSlots <= 0)
                return;

            var mod = new ConfigNode("MODULE");
            mod.AddValue("name", "ModuleInventoryPart");
            mod.AddValue("InventorySlots", sum.TotalSlots.ToString(CultureInfo.InvariantCulture));
            if (sum.AllHaveVolumeLimit && sum.TotalVolumeLimit > 0f)
                mod.AddValue("packedVolumeLimit", ConfigFormat.Float(sum.TotalVolumeLimit));
            if (sum.AllHaveMassLimit && sum.TotalMassLimit > 0f)
                mod.AddValue("massLimit", ConfigFormat.Float(sum.TotalMassLimit));
            result.ModuleNodes.Add(mod);
            result.PreservedSummary.Add($"Inventory({sum.TotalSlots} slots)");
        }

        private static MechJebSummary CollectMechJeb(List<Part> parts)
        {
            var sum = new MechJebSummary();
            bool hasLocalSettingsTemplate = false;

            for (int i = 0; i < parts.Count; i++)
            {
                Part part = parts[i];
                if (part?.Modules == null)
                    continue;

                bool found = false;
                for (int m = 0; m < part.Modules.Count; m++)
                {
                    PartModule mod = part.Modules[m];
                    if (mod != null && string.Equals(mod.moduleName, "MechJebCore", StringComparison.Ordinal))
                    {
                        found = true;
                        break;
                    }
                }

                if (!found)
                    continue;

                sum.PartCount++;

                if (!hasLocalSettingsTemplate)
                {
                    ConfigNode cfgMod = FindModuleConfigNode(part, "MechJebCore");
                    if (cfgMod != null)
                    {
                        bool hasSettings = cfgMod.HasNode("MechJebLocalSettings");
                        if (sum.TemplateModuleNode == null || hasSettings)
                        {
                            sum.TemplateModuleNode = cfgMod;
                            hasLocalSettingsTemplate = hasSettings;
                        }
                    }
                }
            }

            return sum;
        }

        private static void EmitMechJeb(List<Part> parts, AggregatedModuleResult result)
        {
            MechJebSummary sum = CollectMechJeb(parts);
            if (sum.PartCount == 0)
                return;

            result.ModuleNodes.Add(BuildMechJebModuleNode(sum.TemplateModuleNode));
            result.PreservedSummary.Add("MechJeb2");
        }

        internal static ConfigNode BuildMechJebModuleNode(ConfigNode templateModuleNode)
        {
            var mod = new ConfigNode("MODULE");
            mod.AddValue("name", "MechJebCore");

            if (templateModuleNode != null)
            {
                for (int i = 0; i < templateModuleNode.values.Count; i++)
                {
                    ConfigNode.Value val = templateModuleNode.values[i];
                    if (!string.Equals(val.name, "name", StringComparison.OrdinalIgnoreCase))
                        mod.AddValue(val.name, val.value);
                }

                ConfigNode localSettings = templateModuleNode.GetNode("MechJebLocalSettings");
                if (localSettings != null)
                    mod.AddNode(localSettings.CreateCopy());
            }

            return mod;
        }

        private static KosSummary CollectKos(List<Part> parts)
        {
            const float defaultEcPerInstruction = 0.000004f;
            const float defaultCostFactor = 0.0244140625f;
            const float defaultMassFactor = 0.0000000048829f;

            var sum = new KosSummary
            {
                BestEcPerInstruction = float.PositiveInfinity,
                BestEcPerBytePerSecond = float.PositiveInfinity,
                DiskSpaceCostFactor = defaultCostFactor,
                DiskSpaceMassFactor = defaultMassFactor,
            };

            long totalDisk = 0;
            int largestCoreDisk = -1;
            string rootTag = null;
            string kosPartTag = null;
            string anyPartTag = null;

            for (int i = 0; i < parts.Count; i++)
            {
                Part part = parts[i];
                if (part?.Modules == null)
                    continue;

                bool partHasKos = false;
                string partTag = null;

                for (int m = 0; m < part.Modules.Count; m++)
                {
                    PartModule mod = part.Modules[m];
                    if (mod == null)
                        continue;

                    if (string.Equals(mod.moduleName, "KOSNameTag", StringComparison.Ordinal))
                    {
                        if (
                            string.IsNullOrEmpty(partTag)
                            && TryReadStringMember(mod, "nameTag", out string tag)
                            && !string.IsNullOrWhiteSpace(tag)
                        )
                        {
                            partTag = tag.Trim();
                        }
                        continue;
                    }

                    if (!string.Equals(mod.moduleName, "kOSProcessor", StringComparison.Ordinal))
                        continue;

                    if (!partHasKos)
                    {
                        sum.PartCount++;
                        partHasKos = true;
                    }

                    int disk = 0;
                    if (!TryReadIntMember(mod, "diskSpace", out disk) || disk <= 0)
                    {
                        if (!TryReadIntMember(mod, "baseDiskSpace", out disk) || disk <= 0)
                            disk = 1024;
                    }
                    totalDisk += disk;

                    if (TryReadFloatMember(mod, "ECPerInstruction", out float ecInstr) && ecInstr >= 0f && !float.IsNaN(ecInstr))
                    {
                        if (ecInstr < sum.BestEcPerInstruction)
                            sum.BestEcPerInstruction = ecInstr;
                    }

                    if (TryReadFloatMember(mod, "ECPerBytePerSecond", out float ecByte) && ecByte >= 0f && !float.IsNaN(ecByte))
                    {
                        if (ecByte < sum.BestEcPerBytePerSecond)
                            sum.BestEcPerBytePerSecond = ecByte;
                    }

                    if (disk > largestCoreDisk)
                    {
                        largestCoreDisk = disk;
                        if (TryReadFloatMember(mod, "diskSpaceCostFactor", out float cf) && cf >= 0f && !float.IsNaN(cf))
                            sum.DiskSpaceCostFactor = cf;
                        if (TryReadFloatMember(mod, "diskSpaceMassFactor", out float mf) && mf >= 0f && !float.IsNaN(mf))
                            sum.DiskSpaceMassFactor = mf;
                    }

                    if (
                        string.IsNullOrEmpty(sum.BootFile)
                        && TryReadStringMember(mod, "bootFile", out string boot)
                        && !string.IsNullOrWhiteSpace(boot)
                        && !string.Equals(boot.Trim(), "None", StringComparison.OrdinalIgnoreCase)
                    )
                    {
                        sum.BootFile = boot.Trim();
                    }
                }

                if (!string.IsNullOrEmpty(partTag))
                {
                    if (i == 0 && rootTag == null)
                        rootTag = partTag;
                    if (partHasKos && kosPartTag == null)
                        kosPartTag = partTag;
                    if (anyPartTag == null)
                        anyPartTag = partTag;
                }
            }

            if (sum.PartCount > 0)
            {
                if (totalDisk <= 0)
                    totalDisk = 1024;
                sum.TotalDiskSpace = totalDisk > int.MaxValue ? int.MaxValue : (int)totalDisk;

                if (float.IsInfinity(sum.BestEcPerInstruction))
                    sum.BestEcPerInstruction = defaultEcPerInstruction;
                if (float.IsInfinity(sum.BestEcPerBytePerSecond))
                    sum.BestEcPerBytePerSecond = 0f;

                sum.NameTag = rootTag ?? kosPartTag ?? anyPartTag;
            }

            return sum;
        }

        private static void EmitKos(List<Part> parts, AggregatedModuleResult result)
        {
            KosSummary sum = CollectKos(parts);
            if (sum.PartCount == 0)
                return;

            result.ModuleNodes.Add(
                BuildKosProcessorModuleNode(
                    sum.TotalDiskSpace,
                    sum.BestEcPerBytePerSecond,
                    sum.BestEcPerInstruction,
                    sum.DiskSpaceCostFactor,
                    sum.DiskSpaceMassFactor,
                    sum.BootFile
                )
            );
            result.ModuleNodes.Add(BuildKosNameTagModuleNode(sum.NameTag));
            result.PreservedSummary.Add($"kOS({FormatBytes(sum.TotalDiskSpace)})");
        }

        internal static ConfigNode BuildKosProcessorModuleNode(
            int totalDiskSpace,
            float ecPerBytePerSecond,
            float ecPerInstruction,
            float diskSpaceCostFactor,
            float diskSpaceMassFactor,
            string bootFile
        )
        {
            var inv = CultureInfo.InvariantCulture;
            var mod = new ConfigNode("MODULE");
            mod.AddValue("name", "kOSProcessor");
            mod.AddValue("diskSpace", totalDiskSpace.ToString(inv));
            // Match baseDiskSpace to diskSpace and zero base cost/mass so kOS does not
            // double-charge upgrade mass or cost already included in the welded part totals.
            mod.AddValue("baseDiskSpace", totalDiskSpace.ToString(inv));
            mod.AddValue("baseModuleCost", "0");
            mod.AddValue("baseModuleMass", "0");
            mod.AddValue("ECPerBytePerSecond", ConfigFormat.Float(ecPerBytePerSecond));
            mod.AddValue("ECPerInstruction", ConfigFormat.Float(ecPerInstruction));
            mod.AddValue("diskSpaceCostFactor", ConfigFormat.Float(diskSpaceCostFactor));
            mod.AddValue("diskSpaceMassFactor", ConfigFormat.Float(diskSpaceMassFactor));
            if (!string.IsNullOrEmpty(bootFile))
                mod.AddValue("bootFile", bootFile);
            return mod;
        }

        internal static ConfigNode BuildKosNameTagModuleNode(string nameTag)
        {
            var mod = new ConfigNode("MODULE");
            mod.AddValue("name", "KOSNameTag");
            if (!string.IsNullOrEmpty(nameTag))
                mod.AddValue("nameTag", nameTag);
            return mod;
        }

        private static ConfigNode FindModuleConfigNode(Part part, string moduleName)
        {
            ConfigNode partCfg = part?.partInfo?.partConfig;
            if (partCfg == null)
                return null;

            ConfigNode[] modNodes = partCfg.GetNodes("MODULE");
            for (int i = 0; i < modNodes.Length; i++)
            {
                if (string.Equals(modNodes[i].GetValue("name"), moduleName, StringComparison.Ordinal))
                    return modNodes[i];
            }
            return null;
        }

        private static bool TryReadIntMember(object obj, string name, out int value)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            value = 0;
            if (obj == null)
                return false;

            Type t = obj.GetType();
            FieldInfo f = t.GetField(name, flags);
            object raw = f != null ? f.GetValue(obj) : t.GetProperty(name, flags)?.GetValue(obj, null);
            if (raw is int i)
            {
                value = i;
                return true;
            }
            if (raw is long l)
            {
                value = l > int.MaxValue ? int.MaxValue : (int)l;
                return true;
            }
            return false;
        }

        private static bool TryReadFloatMember(object obj, string name, out float value)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            value = 0f;
            if (obj == null)
                return false;

            Type t = obj.GetType();
            FieldInfo f = t.GetField(name, flags);
            object raw = f != null ? f.GetValue(obj) : t.GetProperty(name, flags)?.GetValue(obj, null);
            if (raw is float fl)
            {
                value = fl;
                return true;
            }
            if (raw is double d)
            {
                value = (float)d;
                return true;
            }
            return false;
        }

        private static bool TryReadStringMember(object obj, string name, out string value)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            value = null;
            if (obj == null)
                return false;

            Type t = obj.GetType();
            FieldInfo f = t.GetField(name, flags);
            object raw = f != null ? f.GetValue(obj) : t.GetProperty(name, flags)?.GetValue(obj, null);
            if (raw is string s)
            {
                value = s;
                return true;
            }
            return false;
        }

        internal static string FormatBytes(int bytes)
        {
            var inv = CultureInfo.InvariantCulture;
            if (bytes >= 1000000)
                return string.Format(inv, "{0:0.##} MB", bytes / 1000000.0);
            if (bytes >= 1000)
                return string.Format(inv, "{0:0.#} KB", bytes / 1000.0);
            return string.Format(inv, "{0} B", bytes);
        }

        private static void AccumulateResources(
            List<ModuleResource> resources,
            Dictionary<string, double> accumulator
        )
        {
            if (resources == null)
                return;

            for (int i = 0; i < resources.Count; i++)
            {
                ModuleResource res = resources[i];
                if (res == null || string.IsNullOrEmpty(res.name) || res.rate <= 0.0)
                    continue;

                accumulator.TryGetValue(res.name, out double existing);
                accumulator[res.name] = existing + res.rate;
            }
        }

        private static void WriteResourceNodes(
            ConfigNode parent,
            string nodeName,
            Dictionary<string, double> resources
        )
        {
            if (resources == null)
                return;

            foreach (var kvp in resources)
            {
                if (kvp.Value <= 0.0)
                    continue;
                ConfigNode rn = parent.AddNode(nodeName);
                rn.AddValue("name", kvp.Key);
                rn.AddValue("rate", ConfigFormat.Double(kvp.Value));
            }
        }

        private static double SumValues(Dictionary<string, double> map)
        {
            double total = 0.0;
            foreach (double v in map.Values)
                total += v;
            return total;
        }

        private static int AntennaRank(AntennaType t)
        {
            switch (t)
            {
                case AntennaType.RELAY:
                    return 2;
                case AntennaType.DIRECT:
                    return 1;
                default:
                    return 0;
            }
        }

        private static string FormatLiftingLabel(LiftingSummary lift)
        {
            int planes = 0;
            if (lift.Clusters != null)
            {
                for (int i = 0; i < lift.Clusters.Count; i++)
                {
                    if (lift.Clusters[i].TotalCoeff >= MinAxisLiftCoeff)
                        planes++;
                }
            }
            string planeInfo = planes > 1 ? $", {planes} planes" : "";
            return $"Lifting Surfaces ({lift.PartCount}p — coeff {lift.TotalWeight:0.##}{planeInfo})";
        }

        private static string FormatPower(double watts)
        {
            if (watts >= 1e9)
                return $"{watts / 1e9:0.##}G";
            if (watts >= 1e6)
                return $"{watts / 1e6:0.##}M";
            if (watts >= 1e3)
                return $"{watts / 1e3:0.#}k";
            return $"{watts:0}";
        }

        private static string FormatRadiatorTransfer(double energyTransfer)
        {
            double kw = energyTransfer / 50.0;
            if (kw >= 1000.0)
                return $"{kw / 1000.0:0.##} MW";
            return $"{kw:0.#} kW";
        }

        private static string FormatResourceRates(Dictionary<string, double> rates)
        {
            var parts = new List<string>(rates.Count);
            foreach (var kvp in rates)
            {
                string unit = string.Equals(kvp.Key, "ElectricCharge", StringComparison.Ordinal) ? "EC/s" : $"{kvp.Key}/s";
                parts.Add($"+{kvp.Value:0.##} {unit}");
            }
            return string.Join(", ", parts);
        }
    }
}
