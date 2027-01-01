using System;
using System.Collections;
using System.Reflection;
using UnityEngine;
using Sinterweld.Core;

namespace Sinterweld.Runtime
{
    internal static class TweakScaleBridge
    {
        private const BindingFlags NonPublicInstance =
            BindingFlags.NonPublic | BindingFlags.Instance;
        private const BindingFlags PublicInstance =
            BindingFlags.Public | BindingFlags.Instance;

        private static bool _resolved;
        private static Type _tweakScaleModuleType;
        private static Type _scaleTypeType;
        private static ConstructorInfo _scaleTypeCtor;
        private static FieldInfo _prefabPartField;
        private static FieldInfo _unscaledAttachNodesField;
        private static FieldInfo _attachNodeInfoPositionField;
        private static FieldInfo _attachNodeInfoSizeField;
        private static MethodInfo _setupFromConfigMethod;
        private static MethodInfo _onLoadFinalizeMethod;

        public static bool IsTweakScaleInstalled
        {
            get
            {
                EnsureResolved();
                return _tweakScaleModuleType != null;
            }
        }

        public static bool TryGetUnscaledAttachNode(
            Part part,
            string attachNodeId,
            out Vector3 unscaledPos,
            out float unscaledSize
        )
        {
            unscaledPos = Vector3.zero;
            unscaledSize = 1f;

            if (part == null || string.IsNullOrEmpty(attachNodeId))
                return false;

            EnsureResolved();
            PartModule tsModule = FindTweakScaleModule(part);
            if (tsModule == null || _unscaledAttachNodesField == null || _attachNodeInfoPositionField == null)
                return false;

            try
            {
                if (!(_unscaledAttachNodesField.GetValue(tsModule) is IDictionary dict))
                    return false;
                if (!dict.Contains(attachNodeId))
                    return false;

                object infoObj = dict[attachNodeId];
                if (infoObj == null)
                    return false;

                unscaledPos = (Vector3)_attachNodeInfoPositionField.GetValue(infoObj);
                if (_attachNodeInfoSizeField != null)
                    unscaledSize = (float)_attachNodeInfoSizeField.GetValue(infoObj);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool SetupScaleType(AvailablePart available, ConfigNode tweakScaleModuleNode)
        {
            if (available?.partPrefab == null || tweakScaleModuleNode == null)
                return false;

            EnsureResolved();
            PartModule tsModule = FindTweakScaleModule(available.partPrefab);
            if (tsModule == null)
                return false;

            if (_scaleTypeCtor == null || _prefabPartField == null || _setupFromConfigMethod == null)
            {
                SinterweldLog.Warn(
                    "TweakScale assembly detected, but SetupFromConfig reflection targets were missing."
                );
                return false;
            }

            try
            {
                _prefabPartField.SetValue(tsModule, available.partPrefab);
                object scaleType = _scaleTypeCtor.Invoke(new object[] { tweakScaleModuleNode });
                _setupFromConfigMethod.Invoke(tsModule, new[] { scaleType });
                return true;
            }
            catch (Exception ex)
            {
                SinterweldLog.Exception(
                    $"Failed to set up TweakScale ScaleType for '{available.name}'",
                    ex
                );
                return false;
            }
        }

        public static bool FinalizePrefab(AvailablePart available)
        {
            if (available?.partPrefab == null)
                return false;

            EnsureResolved();
            PartModule tsModule = FindTweakScaleModule(available.partPrefab);
            if (tsModule == null)
                return false;

            if (_onLoadFinalizeMethod == null)
            {
                SinterweldLog.Warn(
                    "TweakScale assembly detected, but OnLoadFinalize reflection target was missing."
                );
                return false;
            }

            try
            {
                _onLoadFinalizeMethod.Invoke(tsModule, Array.Empty<object>());
                SinterweldLog.Info($"Initialized TweakScale Rescaled prefab state for '{available.name}'.");
                return true;
            }
            catch (Exception ex)
            {
                SinterweldLog.Exception(
                    $"Failed to finalize TweakScale prefab state for '{available.name}'",
                    ex
                );
                return false;
            }
        }

        private static PartModule FindTweakScaleModule(Part part)
        {
            if (part?.Modules == null || _tweakScaleModuleType == null)
                return null;

            for (int i = 0; i < part.Modules.Count; i++)
            {
                PartModule mod = part.Modules[i];
                if (mod != null && _tweakScaleModuleType.IsInstanceOfType(mod))
                    return mod;
            }
            return null;
        }

        private static void EnsureResolved()
        {
            if (_resolved)
                return;
            _resolved = true;

            if (AssemblyLoader.loadedAssemblies == null)
                return;

            Assembly scaleAsm = null;
            foreach (AssemblyLoader.LoadedAssembly loaded in AssemblyLoader.loadedAssemblies)
            {
                if (
                    loaded?.assembly != null
                    && string.Equals(loaded.name, "Scale", StringComparison.OrdinalIgnoreCase)
                )
                {
                    scaleAsm = loaded.assembly;
                    break;
                }
            }

            if (scaleAsm == null)
                return;

            _tweakScaleModuleType = scaleAsm.GetType("TweakScale.TweakScale");
            _scaleTypeType = scaleAsm.GetType("TweakScale.ScaleType");
            if (_tweakScaleModuleType == null || _scaleTypeType == null)
            {
                _tweakScaleModuleType = null;
                return;
            }

            _scaleTypeCtor = _scaleTypeType.GetConstructor(new[] { typeof(ConfigNode) });
            _prefabPartField = _tweakScaleModuleType.GetField("_prefabPart", NonPublicInstance);
            _unscaledAttachNodesField = _tweakScaleModuleType.GetField("unscaledAttachNodes", NonPublicInstance);
            _setupFromConfigMethod = _tweakScaleModuleType.GetMethod(
                "SetupFromConfig",
                NonPublicInstance,
                null,
                new[] { _scaleTypeType },
                null
            );
            _onLoadFinalizeMethod = _tweakScaleModuleType.GetMethod(
                "OnLoadFinalize",
                NonPublicInstance,
                null,
                Type.EmptyTypes,
                null
            );

            Type nodeInfoType = _tweakScaleModuleType.GetNestedType("AttachNodeInfo", BindingFlags.NonPublic | BindingFlags.Public);
            if (nodeInfoType != null)
            {
                _attachNodeInfoPositionField = nodeInfoType.GetField("position", PublicInstance);
                _attachNodeInfoSizeField = nodeInfoType.GetField("size", PublicInstance);
            }
        }
    }
}
