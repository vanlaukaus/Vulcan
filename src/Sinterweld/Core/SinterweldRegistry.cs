using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Sinterweld.Rebuild;
using Sinterweld.Runtime;
using UnityEngine;

namespace Sinterweld.Core
{
    internal static class SinterweldRegistry
    {
        public const string WeldedPartsDir = "zzzzSinterweldParts";
        public const string LegacyWeldedPartsDir = "zzzzVulcanParts";
        public const string PartsSubdir = "Parts";
        public const string ThumbsSubdir = "@thumbs";
        public const string PluginDataSubdir = "PluginData";
        public const string StexSubdir = "stex";
        public const string LegacyVtexSubdir = "vtex";

        private static readonly Dictionary<string, List<UnityEngine.Object>> OwnedAssetsByPart =
            new Dictionary<string, List<UnityEngine.Object>>(StringComparer.Ordinal);

        public static string GetPartsAbsDir()
        {
            return Path.Combine(KSPUtil.ApplicationRootPath, "GameData", WeldedPartsDir, PartsSubdir);
        }

        public static string GetLegacyPartsAbsDir()
        {
            return Path.Combine(KSPUtil.ApplicationRootPath, "GameData", LegacyWeldedPartsDir, PartsSubdir);
        }

        public static string GetThumbsRelDir()
        {
            return $"{WeldedPartsDir}/{PartsSubdir}/{ThumbsSubdir}/";
        }

        public static string GetPartCfgAbsPath(string partId)
        {
            return Path.Combine(GetPartsAbsDir(), SinterweldNaming.SanitizeFileName(partId) + ".cfg");
        }

        public static string GetPartThumbAbsPath(string partId)
        {
            return Path.Combine(GetPartsAbsDir(), ThumbsSubdir, SinterweldNaming.SanitizeFileName(partId) + ".png");
        }

        public static string GetPartMeshFileName(string partId)
        {
            return SinterweldNaming.SanitizeFileName(partId) + ".swmesh";
        }

        public static string GetPartMeshAbsPath(string meshFileName)
        {
            return Path.Combine(GetPartsAbsDir(), Path.GetFileName(meshFileName ?? ""));
        }

        // Checks current zzzzSinterweldParts first, then falls back to legacy zzzzVulcanParts.
        public static string ResolvePartMeshAbsPath(string meshFileName)
        {
            string safeName = Path.GetFileName(meshFileName ?? "");
            string currentPath = Path.Combine(GetPartsAbsDir(), safeName);
            if (File.Exists(currentPath))
                return currentPath;

            string legacyPath = Path.Combine(GetLegacyPartsAbsDir(), safeName);
            if (File.Exists(legacyPath))
                return legacyPath;

            return currentPath;
        }

        // Stored under PluginData so GameDatabase does not preload them at boot.
        public static string GetStexAbsDir()
        {
            return Path.Combine(
                KSPUtil.ApplicationRootPath,
                "GameData",
                WeldedPartsDir,
                PluginDataSubdir,
                StexSubdir
            );
        }

        public static string GetLegacyVtexAbsDir()
        {
            return Path.Combine(
                KSPUtil.ApplicationRootPath,
                "GameData",
                LegacyWeldedPartsDir,
                PluginDataSubdir,
                LegacyVtexSubdir
            );
        }

        public static string ResolveRuntimeTexAbsPath(string fileName)
        {
            string safeName = Path.GetFileName(fileName ?? "");
            string currentPath = Path.Combine(GetStexAbsDir(), safeName);
            if (File.Exists(currentPath))
                return currentPath;

            string legacyPath = Path.Combine(GetLegacyVtexAbsDir(), safeName);
            if (File.Exists(legacyPath))
                return legacyPath;

            return currentPath;
        }

        public static bool IsWelded(AvailablePart ap)
        {
            return GetWeldModule(ap) != null;
        }

        public static bool ShowInSinterweldTab(AvailablePart ap)
        {
            ModuleSinterweld weld = GetWeldModule(ap);
            return weld != null && weld.IncludesSinterweldTab;
        }

        public static bool MatchesExtraStockCategory(AvailablePart ap, PartCategories category)
        {
            if (category == PartCategories.none)
                return false;

            ModuleSinterweld weld = GetWeldModule(ap);
            return weld != null && weld.IncludesStockCategory(category);
        }

        public static void NormalizeLegacyCategories()
        {
            List<AvailablePart> loaded = PartLoader.LoadedPartsList;
            if (loaded == null)
                return;

            int normalized = 0;
            for (int i = 0; i < loaded.Count; i++)
            {
                AvailablePart ap = loaded[i];
                ModuleSinterweld weld = GetWeldModule(ap);
                if (weld != null && weld.HasLegacyCategories && ap.category != PartCategories.none)
                {
                    ap.category = PartCategories.none;
                    normalized++;
                }
            }

            if (normalized > 0)
            {
                SinterweldLog.Info(
                    $"Normalized {normalized} legacy welded part(s) from Structural to Sinterweld-only category."
                );
            }
        }

        private static ModuleSinterweld GetWeldModule(AvailablePart ap)
        {
            if (ap?.partPrefab == null)
                return null;
            return ap.partPrefab.FindModuleImplementing<ModuleSinterweld>();
        }

        public static void RegisterOwnedAsset(string partName, UnityEngine.Object asset)
        {
            if (string.IsNullOrEmpty(partName) || asset == null)
                return;

            if (!OwnedAssetsByPart.TryGetValue(partName, out List<UnityEngine.Object> list))
            {
                list = new List<UnityEngine.Object>();
                OwnedAssetsByPart[partName] = list;
            }
            list.Add(asset);
        }

        public static void RegisterOwnedMesh(string partName, Mesh mesh) =>
            RegisterOwnedAsset(partName, mesh);

        public static bool IsInCurrentEditorShip(AvailablePart ap)
        {
            if (ap == null)
                return false;

            ShipConstruct ship = EditorLogic.fetch?.ship;
            if (ship?.parts == null)
                return false;

            string targetName = ap.name;
            foreach (Part p in ship.parts)
            {
                if (p?.partInfo?.name == targetName)
                    return true;
            }
            return false;
        }

        public static IEnumerable<string> VesselsUsing(AvailablePart ap)
        {
            if (ap == null || FlightGlobals.Vessels == null)
                yield break;

            string targetName = ap.name;
            foreach (Vessel v in FlightGlobals.Vessels)
            {
                var snapshots = v?.protoVessel?.protoPartSnapshots;
                if (snapshots == null)
                    continue;

                foreach (ProtoPartSnapshot pps in snapshots)
                {
                    if (pps?.partName == targetName)
                    {
                        yield return v.vesselName;
                        break;
                    }
                }
            }
        }

        public static bool Delete(AvailablePart ap)
        {
            if (ap == null)
                return false;

            string name = ap.name;
            string safeName = SinterweldNaming.SanitizeFileName(name);
            ModuleSinterweld weld = GetWeldModule(ap);
            string meshFile = weld?.EffectiveMeshFile;

            bool isLegacyPart =
                !string.IsNullOrEmpty(ap.partUrl)
                && ap.partUrl.StartsWith(LegacyWeldedPartsDir + "/", StringComparison.OrdinalIgnoreCase);

            string targetRootDir = isLegacyPart ? LegacyWeldedPartsDir : WeldedPartsDir;
            string targetPartsAbsDir = isLegacyPart ? GetLegacyPartsAbsDir() : GetPartsAbsDir();

            string cfgPath = Path.Combine(targetPartsAbsDir, safeName + ".cfg");
            string thumbPath = Path.Combine(targetPartsAbsDir, ThumbsSubdir, safeName + ".png");

            TryDeleteFile(cfgPath);
            TryDeleteFile(thumbPath);
            if (!string.IsNullOrEmpty(meshFile))
            {
                TryDeleteFile(Path.Combine(targetPartsAbsDir, Path.GetFileName(meshFile)));
            }
            else
            {
                TryDeleteFile(Path.Combine(targetPartsAbsDir, safeName + ".swmesh"));
                TryDeleteFile(Path.Combine(targetPartsAbsDir, safeName + ".vmesh"));
            }
            DeletePartRuntimeTexFiles(name, GetStexAbsDir());
            DeletePartRuntimeTexFiles(name, GetLegacyVtexAbsDir());

            PartLoader loader = PartLoader.Instance;
            if (loader != null)
            {
                loader.loadedParts.Remove(ap);
                KspInternals.GetApFinderByName(loader)?.Remove(name);
                if (ap.iconPrefab != null)
                    KspInternals.GetApFinderByIcon(loader)?.Remove(ap.iconPrefab);
            }

            UrlDir gdbRoot = GameDatabase.Instance?.root;
            UrlDir weldDir = gdbRoot?.GetDirectory(targetRootDir);
            UrlDir partsDir = weldDir?.GetDirectory(PartsSubdir);
            if (partsDir != null)
            {
                UrlDir.UrlFile file = partsDir.files.FirstOrDefault(f =>
                    string.Equals(f.fullPath, cfgPath, StringComparison.OrdinalIgnoreCase)
                );
                if (file != null)
                    partsDir.files.Remove(file);
            }

            UnregisterFromResearchAndDevelopment(ap);
            JanitorsClosetBridge.UnregisterDeletedPart(ap);
            CraftManagerBridge.UnregisterDeletedPart(ap);

            if (OwnedAssetsByPart.TryGetValue(name, out List<UnityEngine.Object> ownedAssets))
            {
                foreach (UnityEngine.Object asset in ownedAssets)
                {
                    if (asset != null)
                        UnityEngine.Object.Destroy(asset);
                }
                OwnedAssetsByPart.Remove(name);
            }

            if (ap.partPrefab != null)
                UnityEngine.Object.Destroy(ap.partPrefab.gameObject);
            if (ap.iconPrefab != null)
                UnityEngine.Object.Destroy(ap.iconPrefab);

            SinterweldLog.Info($"Deleted welded part '{name}'.");
            return true;
        }

        private static void UnregisterFromResearchAndDevelopment(AvailablePart ap)
        {
            if (ap == null || ResearchAndDevelopment.Instance == null)
                return;

            try
            {
                string techId = string.IsNullOrEmpty(ap.TechRequired) ? "start" : ap.TechRequired;
                ProtoTechNode tech = ResearchAndDevelopment.Instance.GetTechState(techId);
                tech?.partsPurchased?.Remove(ap);
            }
            catch (Exception ex)
            {
                SinterweldLog.Exception(
                    $"Failed to unregister '{ap.name}' from ResearchAndDevelopment",
                    ex
                );
            }
        }

        private static void DeletePartRuntimeTexFiles(string partId, string dir)
        {
            try
            {
                if (!Directory.Exists(dir))
                    return;

                string prefix = SinterweldNaming.SanitizeFileName(partId) + "_t";
                foreach (string file in Directory.GetFiles(dir, prefix + "*.png"))
                    TryDeleteFile(file);
            }
            catch (Exception ex)
            {
                SinterweldLog.Exception($"Failed to clean up runtime textures for '{partId}'", ex);
            }
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch (Exception ex)
            {
                SinterweldLog.Exception($"Failed to delete file '{path}'", ex);
            }
        }
    }
}
