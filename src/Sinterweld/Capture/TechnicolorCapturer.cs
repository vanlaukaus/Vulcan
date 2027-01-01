using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using Sinterweld.Core;

namespace Sinterweld.Capture
{
    internal struct TechnicolorOverride
    {
        public Color Tc1Color;
        public float Tc1Metalness;
        public float Tc1Smoothness;
        public float Tc1MetalBlend;
        public float Tc1SmoothBlend;

        public Color Tc2Color;
        public float Tc2Metalness;
        public float Tc2Smoothness;
        public float Tc2MetalBlend;
        public float Tc2SmoothBlend;

        public bool TryGetColor(string propName, out Color value)
        {
            if (string.Equals(propName, "_TC1Color", StringComparison.Ordinal))
            {
                value = Tc1Color;
                return true;
            }
            if (string.Equals(propName, "_TC2Color", StringComparison.Ordinal))
            {
                value = Tc2Color;
                return true;
            }
            value = default;
            return false;
        }

        public bool TryGetFloat(string propName, out float value)
        {
            switch (propName)
            {
                case "_TC1Metalness":
                    value = Tc1Metalness;
                    return true;
                case "_TC1Smoothness":
                    value = Tc1Smoothness;
                    return true;
                case "_TC1MetalBlend":
                    value = Tc1MetalBlend;
                    return true;
                case "_TC1SmoothBlend":
                    value = Tc1SmoothBlend;
                    return true;
                case "_TC2Metalness":
                    value = Tc2Metalness;
                    return true;
                case "_TC2Smoothness":
                    value = Tc2Smoothness;
                    return true;
                case "_TC2MetalBlend":
                    value = Tc2MetalBlend;
                    return true;
                case "_TC2SmoothBlend":
                    value = Tc2SmoothBlend;
                    return true;
                default:
                    value = 0f;
                    return false;
            }
        }
    }

    // Technicolor applies _TC1*/_TC2* via Shabby MaterialPropertyBlock without cloning sharedMaterial.
    internal static class TechnicolorCapturer
    {
        private const BindingFlags AnyInstance =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        private static Type _cachedModuleType;
        private static FieldInfo _zoneDataField;

        private static Type _cachedZoneType;
        private static FieldInfo _zoneRenderersField;
        private static PropertyInfo _zoneConfigProp;
        private static PropertyInfo _zonePrimarySwatchProp;
        private static PropertyInfo _zoneSecondarySwatchProp;

        private static Type _cachedConfigZoneType;
        private static FieldInfo _configTransformsField;

        private static Type _cachedSwatchType;
        private static FieldInfo _swatchColorField;
        private static FieldInfo _swatchMetalnessField;
        private static FieldInfo _swatchSmoothnessField;
        private static FieldInfo _swatchMetalBlendField;
        private static FieldInfo _swatchSmoothBlendField;

        public static Dictionary<Renderer, TechnicolorOverride> CollectOverrides(Part part)
        {
            if (part?.Modules == null)
                return null;

            PartModule tcModule = FindTechnicolorModule(part);
            if (tcModule == null)
                return null;

            try
            {
                EnsureModuleReflection(tcModule.GetType());
                if (_zoneDataField == null)
                    return null;

                if (!(_zoneDataField.GetValue(tcModule) is IDictionary zoneDict) || zoneDict.Count == 0)
                    return null;

                var map = new Dictionary<Renderer, TechnicolorOverride>();
                Renderer[] partRenderers = null;

                foreach (DictionaryEntry entry in zoneDict)
                {
                    object zone = entry.Value;
                    if (zone == null)
                        continue;

                    EnsureZoneReflection(zone.GetType());
                    object primary = _zonePrimarySwatchProp?.GetValue(zone, null);
                    object secondary = _zoneSecondarySwatchProp?.GetValue(zone, null);
                    if (primary == null || secondary == null)
                        continue;

                    if (!TryBuildOverride(primary, secondary, out TechnicolorOverride ov))
                        continue;

                    int assigned = 0;
                    if (_zoneRenderersField?.GetValue(zone) is IEnumerable renderers)
                    {
                        foreach (object item in renderers)
                        {
                            if (item is Renderer rend && rend != null)
                            {
                                map[rend] = ov;
                                assigned++;
                            }
                        }
                    }

                    if (assigned == 0)
                    {
                        HashSet<string> transformNames = ReadConfigZoneTransformNames(zone);
                        bool blanket = transformNames == null || transformNames.Count == 0;
                        if (partRenderers == null)
                            partRenderers = part.GetComponentsInChildren<Renderer>(includeInactive: true);

                        for (int i = 0; i < partRenderers.Length; i++)
                        {
                            Renderer rend = partRenderers[i];
                            if (rend == null)
                                continue;
                            if (blanket || transformNames.Contains(rend.transform.name))
                                map[rend] = ov;
                        }
                    }
                }

                return map.Count > 0 ? map : null;
            }
            catch (Exception ex)
            {
                SinterweldLog.Warn($"Failed to read Technicolor swatches from '{part.partInfo?.name ?? part.name}': {ex.Message}");
                return null;
            }
        }

        private static PartModule FindTechnicolorModule(Part part)
        {
            for (int i = 0; i < part.Modules.Count; i++)
            {
                PartModule mod = part.Modules[i];
                if (mod == null)
                    continue;
                Type t = mod.GetType();
                if (
                    string.Equals(t.Name, "ModuleTechnicolor", StringComparison.Ordinal)
                    || string.Equals(t.FullName, "Technicolor.ModuleTechnicolor", StringComparison.Ordinal)
                )
                {
                    return mod;
                }
            }
            return null;
        }

        private static void EnsureModuleReflection(Type moduleType)
        {
            if (_cachedModuleType == moduleType)
                return;
            _cachedModuleType = moduleType;
            _zoneDataField = moduleType.GetField("ZoneData", AnyInstance);
        }

        private static void EnsureZoneReflection(Type zoneType)
        {
            if (_cachedZoneType == zoneType)
                return;
            _cachedZoneType = zoneType;
            _zoneRenderersField = zoneType.GetField("_renderers", AnyInstance);
            _zoneConfigProp = zoneType.GetProperty("_configZone", AnyInstance);
            _zonePrimarySwatchProp = zoneType.GetProperty("PrimarySwatch", AnyInstance);
            _zoneSecondarySwatchProp = zoneType.GetProperty("SecondarySwatch", AnyInstance);
        }

        private static HashSet<string> ReadConfigZoneTransformNames(object zone)
        {
            object cfgZone = _zoneConfigProp?.GetValue(zone, null);
            if (cfgZone == null)
                return null;

            Type t = cfgZone.GetType();
            if (_cachedConfigZoneType != t)
            {
                _cachedConfigZoneType = t;
                _configTransformsField = t.GetField("Transforms", AnyInstance);
            }

            if (!(_configTransformsField?.GetValue(cfgZone) is IEnumerable names))
                return null;

            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (object n in names)
            {
                if (n is string s && !string.IsNullOrEmpty(s))
                    set.Add(s);
            }
            return set;
        }

        private static bool TryBuildOverride(
            object primarySwatch,
            object secondarySwatch,
            out TechnicolorOverride ov
        )
        {
            ov = default;
            Type swatchType = primarySwatch.GetType();
            if (_cachedSwatchType != swatchType)
            {
                _cachedSwatchType = swatchType;
                _swatchColorField = swatchType.GetField("Color", AnyInstance);
                _swatchMetalnessField = swatchType.GetField("Metalness", AnyInstance);
                _swatchSmoothnessField = swatchType.GetField("Smoothness", AnyInstance);
                _swatchMetalBlendField = swatchType.GetField("MetalBlend", AnyInstance);
                _swatchSmoothBlendField = swatchType.GetField("SmoothBlend", AnyInstance);
            }

            if (_swatchColorField == null)
                return false;

            ov = new TechnicolorOverride
            {
                Tc1Color = ReadColor(_swatchColorField, primarySwatch),
                Tc1Metalness = ReadFloat(_swatchMetalnessField, primarySwatch, 0f),
                Tc1Smoothness = ReadFloat(_swatchSmoothnessField, primarySwatch, 0.2f),
                Tc1MetalBlend = ReadFloat(_swatchMetalBlendField, primarySwatch, 1f),
                Tc1SmoothBlend = ReadFloat(_swatchSmoothBlendField, primarySwatch, 1f),

                Tc2Color = ReadColor(_swatchColorField, secondarySwatch),
                Tc2Metalness = ReadFloat(_swatchMetalnessField, secondarySwatch, 0f),
                Tc2Smoothness = ReadFloat(_swatchSmoothnessField, secondarySwatch, 0.2f),
                Tc2MetalBlend = ReadFloat(_swatchMetalBlendField, secondarySwatch, 1f),
                Tc2SmoothBlend = ReadFloat(_swatchSmoothBlendField, secondarySwatch, 1f),
            };
            return true;
        }

        private static Color ReadColor(FieldInfo field, object target)
        {
            object val = field?.GetValue(target);
            return val is Color c ? c : Color.white;
        }

        private static float ReadFloat(FieldInfo field, object target, float fallback)
        {
            object val = field?.GetValue(target);
            return val is float f ? f : fallback;
        }
    }
}
