using System;
using System.Collections.Generic;
using System.Reflection;
using Sinterweld.Core;

namespace Sinterweld.Runtime
{
    internal static class CraftManagerBridge
    {
        private const BindingFlags AnyStatic =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

        private static bool _resolved;
        private static Type _craftDataCacheType;
        private static FieldInfo _partDataField;
        private static MethodInfo _cacheGamePartsMethod;

        public static void RegisterWeldedPart(AvailablePart available)
        {
            if (available == null || string.IsNullOrEmpty(available.name))
                return;

            EnsureResolved();
            if (_craftDataCacheType == null || _partDataField == null)
                return;

            try
            {
                var partData = _partDataField.GetValue(null) as Dictionary<string, AvailablePart>;
                // Leave uninitialized CraftManager untouched; its first open scans PartLoader.LoadedPartsList.
                if (partData == null || partData.Count == 0)
                    return;

                partData[available.name] = available;
                // Re-running cache_game_parts refreshes locked_parts and installed_part_sig so stale
                // missing_parts entries in CraftManager's craft_data cache are automatically invalidated.
                _cacheGamePartsMethod?.Invoke(null, null);
                SinterweldLog.Info($"Synced welded part '{available.name}' with CraftManager part cache.");
            }
            catch (Exception ex)
            {
                SinterweldLog.Exception($"Failed to sync '{available.name}' with CraftManager", ex);
            }
        }

        public static void UnregisterDeletedPart(AvailablePart available)
        {
            if (available == null || string.IsNullOrEmpty(available.name))
                return;

            EnsureResolved();
            if (_craftDataCacheType == null || _partDataField == null)
                return;

            try
            {
                var partData = _partDataField.GetValue(null) as Dictionary<string, AvailablePart>;
                if (partData == null || partData.Count == 0)
                    return;

                if (!partData.Remove(available.name))
                    return;

                _cacheGamePartsMethod?.Invoke(null, null);
                SinterweldLog.Info($"Removed deleted part '{available.name}' from CraftManager part cache.");
            }
            catch (Exception ex)
            {
                SinterweldLog.Exception($"Failed to unregister '{available.name}' from CraftManager", ex);
            }
        }

        private static void EnsureResolved()
        {
            if (_resolved)
                return;
            _resolved = true;

            try
            {
                Assembly cmAssembly = FindCraftManagerAssembly();
                if (cmAssembly == null)
                    return;

                _craftDataCacheType = cmAssembly.GetType("CraftManager.CraftDataCache");
                if (_craftDataCacheType == null)
                    return;

                _partDataField = _craftDataCacheType.GetField("part_data", AnyStatic);
                _cacheGamePartsMethod = _craftDataCacheType.GetMethod(
                    "cache_game_parts",
                    AnyStatic,
                    binder: null,
                    types: Type.EmptyTypes,
                    modifiers: null
                );
            }
            catch (Exception ex)
            {
                SinterweldLog.Exception("Failed to initialize CraftManager bridge", ex);
                _craftDataCacheType = null;
            }
        }

        private static Assembly FindCraftManagerAssembly()
        {
            if (AssemblyLoader.loadedAssemblies != null)
            {
                foreach (AssemblyLoader.LoadedAssembly loaded in AssemblyLoader.loadedAssemblies)
                {
                    if (
                        loaded?.assembly != null
                        && string.Equals(loaded.name, "CraftManager", StringComparison.OrdinalIgnoreCase)
                    )
                    {
                        return loaded.assembly;
                    }
                }
            }

            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (string.Equals(asm.GetName().Name, "CraftManager", StringComparison.OrdinalIgnoreCase))
                    return asm;
            }

            return null;
        }
    }
}
