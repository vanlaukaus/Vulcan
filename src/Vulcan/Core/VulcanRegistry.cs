using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using Vulcan.Rebuild;
using Vulcan.Runtime;

namespace Vulcan.Core
{
    internal static class VulcanRegistry
    {
        public const string WeldedPartsDir = "zzzzVulcanParts";
        public const string PartsSubdir = "Parts";
        public const string ThumbsSubdir = "@thumbs";
        public const string PluginDataSubdir = "PluginData";
        public const string VtexSubdir = "vtex";

        private static readonly Dictionary<string, List<UnityEngine.Object>> OwnedAssetsByPart =
            new Dictionary<string, List<UnityEngine.Object>>(StringComparer.Ordinal);

        public static string GetPartsAbsDir()
        {
            return Path.Combine(KSPUtil.ApplicationRootPath, "GameData", WeldedPartsDir, PartsSubdir);
        }

        public static string GetThumbsRelDir()
        {
            return $"{WeldedPartsDir}/{PartsSubdir}/{ThumbsSubdir}/";
        }

        public static string GetPartCfgAbsPath(string partId)
        {
            return Path.Combine(GetPartsAbsDir(), VulcanNaming.SanitizeFileName(partId) + ".cfg");
        }

        public static string GetPartThumbAbsPath(string partId)
        {
            return Path.Combine(GetPartsAbsDir(), ThumbsSubdir, VulcanNaming.SanitizeFileName(partId) + ".png");
        }

        public static string GetPartVmeshFileName(string partId)
        {
            return VulcanNaming.SanitizeFileName(partId) + ".vmesh";
        }

        public static string GetPartVmeshAbsPath(string vmeshFileName)
        {
            return Path.Combine(GetPartsAbsDir(), vmeshFileName);
        }

        // Stored under PluginData so GameDatabase does not preload them at boot.
        public static string GetVtexAbsDir()
        {
            return Path.Combine(
                KSPUtil.ApplicationRootPath,
                "GameData",
                WeldedPartsDir,
                PluginDataSubdir,
                VtexSubdir
            );
        }

        public static string GetVtexAbsPath(string fileName)
        {
            return Path.Combine(GetVtexAbsDir(), Path.GetFileName(fileName ?? ""));
        }

        public static bool IsWelded(AvailablePart ap)
        {
            return ap?.partPrefab != null && ap.partPrefab.Modules.Contains(nameof(ModuleVulcanWeld));
        }

        public static bool ShowInVulcanTab(AvailablePart ap)
        {
            ModuleVulcanWeld weld = GetWeldModule(ap);
            return weld != null && weld.IncludesVulcanTab;
        }

        public static bool MatchesExtraStockCategory(AvailablePart ap, PartCategories category)
        {
            if (category == PartCategories.none)
                return false;

            ModuleVulcanWeld weld = GetWeldModule(ap);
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
                ModuleVulcanWeld weld = GetWeldModule(ap);
                if (weld != null && weld.HasLegacyCategories && ap.category != PartCategories.none)
                {
                    ap.category = PartCategories.none;
                    normalized++;
                }
            }

            if (normalized > 0)
            {
                VulcanLog.Info(
                    $"Normalized {normalized} legacy welded part(s) from Structural to Vulcan-only category."
                );
            }
        }

        private static ModuleVulcanWeld GetWeldModule(AvailablePart ap)
        {
            if (ap?.partPrefab == null)
                return null;
            return ap.partPrefab.FindModuleImplementing<ModuleVulcanWeld>();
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
            string cfgPath = GetPartCfgAbsPath(name);
            string thumbPath = GetPartThumbAbsPath(name);
            string vmeshPath = GetPartVmeshAbsPath(GetPartVmeshFileName(name));

            TryDeleteFile(cfgPath);
            TryDeleteFile(thumbPath);
            TryDeleteFile(vmeshPath);
            DeletePartVtexFiles(name);

            PartLoader loader = PartLoader.Instance;
            if (loader != null)
            {
                loader.loadedParts.Remove(ap);
                KspInternals.GetApFinderByName(loader)?.Remove(name);
                if (ap.iconPrefab != null)
                    KspInternals.GetApFinderByIcon(loader)?.Remove(ap.iconPrefab);
            }

            UrlDir gdbRoot = GameDatabase.Instance?.root;
            UrlDir weldDir = gdbRoot?.GetDirectory(WeldedPartsDir);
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

            VulcanLog.Info($"Deleted welded part '{name}'.");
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
                VulcanLog.Exception(
                    $"Failed to unregister '{ap.name}' from ResearchAndDevelopment",
                    ex
                );
            }
        }

        private static void DeletePartVtexFiles(string partId)
        {
            try
            {
                string dir = GetVtexAbsDir();
                if (!Directory.Exists(dir))
                    return;

                string prefix = VulcanNaming.SanitizeFileName(partId) + "_t";
                foreach (string file in Directory.GetFiles(dir, prefix + "*.png"))
                    TryDeleteFile(file);
            }
            catch (Exception ex)
            {
                VulcanLog.Exception($"Failed to clean up runtime textures for '{partId}'", ex);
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
                VulcanLog.Exception($"Failed to delete file '{path}'", ex);
            }
        }
    }
}
