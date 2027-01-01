using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Sinterweld.Capture;
using Sinterweld.Core;
using Sinterweld.Rebuild;

namespace Sinterweld.Runtime
{
    internal static class RuntimeWelder
    {
        private const string StubModelPath = "Squad/Parts/Misc/PotatoRoid/Cube";

        public static Task<AvailablePart> WeldSubtreeAsync(Part rootPart, WeldOptions options)
        {
            if (rootPart == null)
                throw new ArgumentNullException(nameof(rootPart));
            if (options == null)
                options = new WeldOptions();

            SinterweldLog.Trace("RuntimeWelder: ValidateSubtree");
            ValidationResult validation = WeldValidator.ValidateSubtree(rootPart);
            if (!validation.IsValid)
                throw new InvalidOperationException(string.Join("\n", validation.BlockingErrors));

            List<Part> parts = WeldValidator.CollectSubtreeParts(rootPart);
            SinterweldLog.Trace($"RuntimeWelder: CollectSubtreeParts -> {parts.Count} parts");
            AggregatedPartStats stats = NodeAndPhysicsAggregator.Aggregate(rootPart, parts, options);
            SinterweldLog.Trace($"RuntimeWelder: Aggregate done (mass={stats.DryMass:F3}, nodes={stats.ExternalNodes.Count})");
            AggregatedModuleResult preservedModules = ModuleAggregator.BuildSelectedModules(
                parts,
                stats.WeldOriginWorldPos,
                stats.WeldOriginWorldRot,
                options.PreservedModules
            );
            string partId = SinterweldNaming.GeneratePartId(options.Title);
            var runtimeTexSession = new RuntimeTextureStore.CaptureSession(partId);
            CaptureBundle capture = LiveDiffCapturer.CaptureAll(
                parts,
                stats.WeldOriginWorldPos,
                stats.WeldOriginWorldRot,
                options,
                runtimeTexSession
            );
            SinterweldLog.Trace(
                $"RuntimeWelder: CaptureAll done (sources={capture.Sources.Count}, proc={capture.ProceduralSources.Count}, decals={capture.DecalSources.Count}, hasLights={capture.HasCabinLights}, stex={runtimeTexSession.PendingFileCount})"
            );

            if (
                capture.Sources.Count == 0
                && capture.ProceduralSources.Count == 0
                && capture.DecalSources.Count == 0
            )
                throw new InvalidOperationException("No weldable source geometry could be captured.");

            string partsAbsDir = SinterweldRegistry.GetPartsAbsDir();
            SinterweldLog.Trace($"RuntimeWelder: partId='{partId}', partsAbsDir='{partsAbsDir}'");
            Directory.CreateDirectory(partsAbsDir);
            runtimeTexSession.FlushToDisk();

            string meshFileName = "";
            if (capture.ProceduralMeshes.Count > 0)
            {
                meshFileName = SinterweldRegistry.GetPartMeshFileName(partId);
                SinterweldLog.Trace($"RuntimeWelder: saving swmesh '{meshFileName}' ({capture.ProceduralMeshes.Count} meshes)");
                ProceduralMeshCodec.Save(
                    SinterweldRegistry.GetPartMeshAbsPath(meshFileName),
                    capture.ProceduralMeshes
                );
            }

            bool useModuleManagerNeeds = IsModuleManagerInstalled();
            bool includeTweakScale = options.EnableTweakScale && TweakScaleBridge.IsTweakScaleInstalled;
            bool includeLights = options.EnableCabinLights && capture.HasCabinLights;

            SinterweldLog.Trace($"RuntimeWelder: BuildPartConfigNode (MM={useModuleManagerNeeds}, TS={includeTweakScale}, Lights={includeLights})");
            ConfigNode pristinePartNode = BuildPartConfigNode(
                partId,
                options,
                stats,
                capture,
                preservedModules,
                meshFileName,
                includeTweakScale,
                includeLights,
                out ConfigNode tweakScaleModuleNode
            );

            string diskPartHeader = useModuleManagerNeeds
                ? $"PART:NEEDS[{string.Join("&", capture.ModDependencies)}]"
                : "PART";

            string cfgPath = SinterweldRegistry.GetPartCfgAbsPath(partId);
            SinterweldLog.Trace($"RuntimeWelder: SaveDiskBlueprint -> '{cfgPath}'");
            SaveDiskBlueprint(cfgPath, pristinePartNode, diskPartHeader, useModuleManagerNeeds);
            SinterweldLog.Trace("RuntimeWelder: SaveDiskBlueprint done");

            // ParsePart mutates the ConfigNode in-place, stripping metadata keys.
            SinterweldLog.Trace("RuntimeWelder: pristinePartNode.CreateCopy for ParsePart");
            ConfigNode parseCopy = pristinePartNode.CreateCopy();
            SinterweldLog.Trace("RuntimeWelder: RegisterInGameDatabase");
            UrlDir.UrlConfig urlConfig = RegisterInGameDatabase(cfgPath, parseCopy);
            SinterweldLog.Trace("RuntimeWelder: CompileInSession");
            AvailablePart available = CompileInSession(urlConfig, tweakScaleModuleNode, includeTweakScale);
            SinterweldLog.Trace($"RuntimeWelder: CompileInSession done ('{available.name}')");

            SinterweldLog.Trace("RuntimeWelder: RenderPaletteThumbnail");
            RenderPaletteThumbnail(available);
            SinterweldLog.Trace("RuntimeWelder: RenderPaletteThumbnail done");

            string preservedInfo =
                preservedModules.PreservedSummary.Count > 0
                    ? $", modules=[{string.Join(", ", preservedModules.PreservedSummary)}]"
                    : "";
            string stexInfo = runtimeTexSession.PendingFileCount > 0 ? $", stex={runtimeTexSession.PendingFileCount}" : "";
            string decalInfo = capture.DecalSources.Count > 0 ? $", decals={capture.DecalSources.Count}" : "";
            SinterweldLog.Info(
                $"Welded '{available.title}' ({available.name}) from {parts.Count} parts "
                    + $"(mass={stats.DryMass:F3}t, nodes={stats.ExternalNodes.Count}, "
                    + $"sources={capture.Sources.Count}, proc={capture.ProceduralSources.Count}{decalInfo}{stexInfo}, "
                    + $"colliders={options.ColliderMode}, lights={includeLights}{preservedInfo})."
            );

            SinterweldLog.Trace("RuntimeWelder: DragCubeQueue.Enqueue");
            return DragCubeQueue.Enqueue(
                available,
                dragCubeNode =>
                {
                    SinterweldLog.Trace("RuntimeWelder: DragCube OnBaked -> SaveDiskBlueprint");
                    pristinePartNode.RemoveNodes("DRAG_CUBE");
                    pristinePartNode.AddNode(dragCubeNode.CreateCopy());
                    SaveDiskBlueprint(
                        cfgPath,
                        pristinePartNode,
                        diskPartHeader,
                        useModuleManagerNeeds
                    );
                    SinterweldLog.Trace("RuntimeWelder: DragCube OnBaked SaveDiskBlueprint done");
                }
            );
        }

        private static ConfigNode BuildPartConfigNode(
            string partId,
            WeldOptions options,
            AggregatedPartStats stats,
            CaptureBundle capture,
            AggregatedModuleResult preservedModules,
            string meshFileName,
            bool includeTweakScale,
            bool includeLights,
            out ConfigNode tweakScaleModuleNode
        )
        {
            var inv = CultureInfo.InvariantCulture;
            var node = new ConfigNode("PART");

            node.AddValue("name", partId);
            node.AddValue("module", "Part");
            node.AddValue("author", "Sinterweld");
            node.AddValue("rescaleFactor", "1");
            node.AddValue("PhysicsSignificance", "0");

            node.AddValue("mass", ConfigFormat.Float(stats.DryMass));
            node.AddValue("cost", ConfigFormat.Float(stats.TotalCost));
            node.AddValue("crashTolerance", ConfigFormat.Float(stats.CrashTolerance));
            node.AddValue("maxTemp", ConfigFormat.Double(stats.MaxTemp));
            node.AddValue("skinMaxTemp", ConfigFormat.Double(stats.SkinMaxTemp));
            node.AddValue("breakingForce", ConfigFormat.Float(stats.BreakingForce));
            node.AddValue("breakingTorque", ConfigFormat.Float(stats.BreakingTorque));
            node.AddValue("CoMOffset", ConfigFormat.Vec3(stats.CoMOffset));
            node.AddValue("CoPOffset", ConfigFormat.Vec3(stats.CoMOffset));
            node.AddValue(
                "CoLOffset",
                ConfigFormat.Vec3(preservedModules.HasCustomCoL ? preservedModules.CoLOffset : stats.CoMOffset)
            );
            if (options.PreservedModules != null && options.PreservedModules.Contains(PreservedModuleKind.Command))
                node.AddValue("vesselType", "Probe");

            node.AddValue("TechRequired", "start");
            node.AddValue("entryCost", "0");
            node.AddValue("category", EditorCategoryCatalog.FormatPartConfigCategory(options.StockCategories));
            node.AddValue("subcategory", "0");
            node.AddValue("title", string.IsNullOrWhiteSpace(options.Title) ? "Welded Part" : options.Title.Trim());
            node.AddValue("manufacturer", "Sinterweld Joining Inc.");
            node.AddValue("description", options.Description ?? "");
            node.AddValue("attachRules", stats.AttachRules.String());
            node.AddValue("bulkheadProfiles", "srf");

            if (stats.StackSymmetry > 0)
                node.AddValue("stackSymmetry", stats.StackSymmetry.ToString(inv));

            for (int i = 0; i < stats.ExternalNodes.Count; i++)
                stats.ExternalNodes[i].WriteToConfig(node);

            ConfigNode stubModel = node.AddNode("MODEL");
            stubModel.AddValue("model", StubModelPath);
            stubModel.AddValue("position", "0,0,0");
            stubModel.AddValue("scale", "1,1,1");
            stubModel.AddValue("rotation", "0,0,0");

            var emittedResources = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < stats.Resources.Count; i++)
            {
                AggregatedResource res = stats.Resources[i];
                emittedResources.Add(res.Name);
                WriteResourceNode(node, res);
            }

            for (int i = 0; i < preservedModules.AutoResources.Count; i++)
            {
                AggregatedResource res = preservedModules.AutoResources[i];
                if (emittedResources.Add(res.Name))
                    WriteResourceNode(node, res);
            }

            // ModuleSinterweld must be index 0 so geometry exists before ModuleSinterweldLights and TweakScale run.
            int totalSourceCount = capture.Sources.Count + capture.ProceduralSources.Count;
            ConfigNode weldModule = node.AddNode("MODULE");
            weldModule.AddValue("name", nameof(ModuleSinterweld));
            weldModule.AddValue("schemaVersion", "2");
            weldModule.AddValue("sourcePartCount", totalSourceCount.ToString(inv));
            weldModule.AddValue("combineMeshes", options.CombineMeshes ? "True" : "False");
            weldModule.AddValue(
                "editorCategories",
                EditorCategoryCatalog.SerializeSelection(options.IncludeSinterweldTab, options.StockCategories)
            );
            if (options.ColliderMode != ColliderMode.Exact)
                weldModule.AddValue("colliderMode", options.ColliderMode.ToString());
            if (!string.IsNullOrEmpty(meshFileName))
                weldModule.AddValue("meshFile", meshFileName);

            for (int i = 0; i < capture.Sources.Count; i++)
                capture.Sources[i].Save(weldModule.AddNode("SOURCE"));

            for (int i = 0; i < capture.ProceduralSources.Count; i++)
                capture.ProceduralSources[i].Save(weldModule.AddNode("PROC_SOURCE"));

            for (int i = 0; i < capture.DecalSources.Count; i++)
                capture.DecalSources[i].Save(weldModule.AddNode("DECAL_SOURCE"));

            for (int i = 0; i < preservedModules.IntakeTransforms.Count; i++)
                preservedModules.IntakeTransforms[i].Save(weldModule.AddNode("INTAKE_TRANSFORM"));

            for (int i = 0; i < preservedModules.LiftTransforms.Count; i++)
                preservedModules.LiftTransforms[i].Save(weldModule.AddNode("LIFT_TRANSFORM"));

            if (includeLights)
            {
                ConfigNode lightsModule = node.AddNode("MODULE");
                lightsModule.AddValue("name", nameof(ModuleSinterweldLights));
                lightsModule.AddValue("lightsOn", capture.InitialCabinLightsOn ? "True" : "False");
            }

            // Emit preserved modules before TweakScale so OnLoadFinalize discovers and scales them.
            for (int i = 0; i < preservedModules.ModuleNodes.Count; i++)
                node.AddNode(preservedModules.ModuleNodes[i].CreateCopy());

            tweakScaleModuleNode = null;
            if (includeTweakScale)
            {
                tweakScaleModuleNode = node.AddNode("MODULE");
                tweakScaleModuleNode.AddValue("name", "TweakScale");
                tweakScaleModuleNode.AddValue("type", "free");
                tweakScaleModuleNode.AddValue("defaultScale", "100");
            }

            return node;
        }

        private static void WriteResourceNode(ConfigNode partNode, AggregatedResource res)
        {
            ConfigNode rn = partNode.AddNode("RESOURCE");
            rn.AddValue("name", res.Name);
            rn.AddValue("amount", ConfigFormat.Double(res.Amount));
            rn.AddValue("maxAmount", ConfigFormat.Double(res.MaxAmount));
            rn.AddValue("flowState", res.FlowState ? "True" : "False");
            rn.AddValue("flowMode", res.FlowMode.ToString());
            rn.AddValue("isTweakable", res.IsTweakable ? "True" : "False");
        }

        private static readonly Dictionary<string, string> OptionalModuleNeedsHeaders =
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                { "TweakScale", "MODULE:NEEDS[TweakScale]" },
                { "MechJebCore", "MODULE:NEEDS[MechJeb2]" },
                { "kOSProcessor", "MODULE:NEEDS[kOS]" },
                { "KOSNameTag", "MODULE:NEEDS[kOS]" },
            };

        internal static void ApplyOptionalModuleNeedsHeaders(ConfigNode diskCopy)
        {
            if (diskCopy == null)
                return;

            foreach (ConfigNode mod in diskCopy.GetNodes("MODULE"))
            {
                string modName = mod.GetValue("name");
                if (
                    !string.IsNullOrEmpty(modName)
                    && OptionalModuleNeedsHeaders.TryGetValue(modName, out string needsHeader)
                )
                {
                    mod.name = needsHeader;
                }
            }
        }

        private static void SaveDiskBlueprint(
            string cfgPath,
            ConfigNode pristinePartNode,
            string diskPartHeader,
            bool useModuleManagerNeeds
        )
        {
            SinterweldLog.Trace("SaveDiskBlueprint: pristinePartNode.CreateCopy");
            ConfigNode diskCopy = pristinePartNode.CreateCopy();
            diskCopy.name = diskPartHeader;

            if (useModuleManagerNeeds)
                ApplyOptionalModuleNeedsHeaders(diskCopy);

            var wrapper = new ConfigNode();
            wrapper.AddNode(diskCopy);
            SinterweldLog.Trace($"SaveDiskBlueprint: wrapper.Save('{cfgPath}')");
            bool saved = wrapper.Save(cfgPath);
            SinterweldLog.Trace($"SaveDiskBlueprint: wrapper.Save returned {saved}");
        }

        private static UrlDir.UrlConfig RegisterInGameDatabase(
            string cfgPath,
            ConfigNode parseCopy
        )
        {
            GameDatabase gdb = GameDatabase.Instance;
            if (gdb?.root == null)
                throw new InvalidOperationException("GameDatabase.Instance.root is unavailable.");

            UrlDir gameDataDir = gdb.root.children.FirstOrDefault(
                c => c.type == UrlDir.DirectoryType.GameData
            );
            if (gameDataDir == null)
                throw new InvalidOperationException("GameDatabase root has no GameData directory.");

            UrlDir weldDir = GetOrCreateUrlDir(gameDataDir, SinterweldRegistry.WeldedPartsDir);
            UrlDir partsDir = GetOrCreateUrlDir(weldDir, SinterweldRegistry.PartsSubdir);

            var urlFile = new UrlDir.UrlFile(partsDir, new FileInfo(cfgPath));
            partsDir.files.Add(urlFile);

            UrlDir.UrlConfig urlConfig = urlFile.configs.FirstOrDefault(
                c => c.type != null && c.type.StartsWith("PART", StringComparison.Ordinal)
            );
            if (urlConfig == null)
                throw new InvalidOperationException($"Failed to parse UrlConfig from '{cfgPath}'.");

            urlConfig.config = parseCopy;
            KspInternals.SetUrlConfigType(urlConfig, "PART");
            return urlConfig;
        }

        private static UrlDir GetOrCreateUrlDir(UrlDir parent, string folderName)
        {
            UrlDir existing = parent.children.FirstOrDefault(
                c => string.Equals(c.name, folderName, StringComparison.OrdinalIgnoreCase)
            );
            if (existing != null)
                return existing;

            var dirInfo = new DirectoryInfo(Path.Combine(parent.path, folderName));
            if (!dirInfo.Exists)
                dirInfo.Create();

            UrlDir child = KspInternals.CreateUrlDir(parent, dirInfo);
            parent.children.Add(child);
            return child;
        }

        private static AvailablePart CompileInSession(
            UrlDir.UrlConfig urlConfig,
            ConfigNode tweakScaleModuleNode,
            bool includeTweakScale
        )
        {
            PartLoader loader = PartLoader.Instance;
            if (loader == null)
                throw new InvalidOperationException("PartLoader.Instance is unavailable.");

            SinterweldLog.Trace("CompileInSession: ParsePart");
            AvailablePart available = KspInternals.ParsePart(loader, urlConfig, urlConfig.config);
            if (available == null || available.partPrefab == null)
                throw new InvalidOperationException("PartLoader.ParsePart returned null for welded part.");

            SinterweldLog.Trace("CompileInSession: ParsePart ok");
            KspInternals.EnsurePartIcon(loader, available);

            if (available.partPrefab == null)
                throw new InvalidOperationException(
                    $"Welded part '{available.name}' lost its partPrefab during icon initialization."
                );

            if (includeTweakScale && tweakScaleModuleNode != null)
            {
                SinterweldLog.Trace("CompileInSession: TweakScaleBridge.SetupScaleType");
                TweakScaleBridge.SetupScaleType(available, tweakScaleModuleNode);
            }

            SinterweldLog.Trace("CompileInSession: TryCompilePartInfo");
            KspInternals.TryCompilePartInfo(loader, available);

            if (includeTweakScale && tweakScaleModuleNode != null)
            {
                SinterweldLog.Trace("CompileInSession: TweakScaleBridge.FinalizePrefab");
                TweakScaleBridge.FinalizePrefab(available);
            }

            loader.loadedParts.Add(available);

            var byName = KspInternals.GetApFinderByName(loader);
            if (byName != null)
                byName[available.name] = available;

            var byIcon = KspInternals.GetApFinderByIcon(loader);
            if (byIcon != null && available.iconPrefab != null)
                byIcon[available.iconPrefab] = available;

            RegisterWithResearchAndDevelopment(available);
            JanitorsClosetBridge.RegisterWeldedPart(available);
            CraftManagerBridge.RegisterWeldedPart(available);

            return available;
        }

        private static void RegisterWithResearchAndDevelopment(AvailablePart available)
        {
            if (available == null || ResearchAndDevelopment.Instance == null)
                return;

            try
            {
                string techId = string.IsNullOrEmpty(available.TechRequired)
                    ? "start"
                    : available.TechRequired;
                ProtoTechNode tech = ResearchAndDevelopment.Instance.GetTechState(techId);
                if (
                    tech != null
                    && tech.state == RDTech.State.Available
                    && tech.partsPurchased != null
                    && !tech.partsPurchased.Contains(available)
                )
                {
                    tech.partsPurchased.Add(available);
                }
            }
            catch (Exception ex)
            {
                SinterweldLog.Exception(
                    $"Failed to register '{available.name}' with ResearchAndDevelopment",
                    ex
                );
            }
        }

        private static void RenderPaletteThumbnail(AvailablePart available)
        {
            try
            {
                string thumbsRel = SinterweldRegistry.GetThumbsRelDir();
                string thumbsAbs = Path.Combine(KSPUtil.ApplicationRootPath, "GameData", thumbsRel);
                Directory.CreateDirectory(thumbsAbs);

                CraftThumbnail.TakePartSnapshot(
                    partName: available.name,
                    sPart: null,
                    part: available.partPrefab,
                    resolution: 256,
                    folderPath: thumbsRel,
                    fullFileName: out _
                );
            }
            catch (Exception ex)
            {
                SinterweldLog.Exception($"Thumbnail generation failed for '{available.name}'", ex);
            }
        }

        private static bool IsModuleManagerInstalled()
        {
            if (AssemblyLoader.loadedAssemblies == null)
                return false;

            foreach (AssemblyLoader.LoadedAssembly loaded in AssemblyLoader.loadedAssemblies)
            {
                if (
                    loaded?.name != null
                    && loaded.name.StartsWith("ModuleManager", StringComparison.OrdinalIgnoreCase)
                )
                    return true;
            }
            return false;
        }
    }
}
