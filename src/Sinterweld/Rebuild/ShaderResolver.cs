using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using Sinterweld.Core;

namespace Sinterweld.Rebuild
{
    internal static class ShaderResolver
    {
        private static Dictionary<string, Shader> _loadedShaderCache;

        private static bool _deferredChecked;
        private static PropertyInfo _deferredReplacementsProp;
        private static FieldInfo _deferredReplacementsField;

        private static bool _shabbyChecked;
        private static PropertyInfo _shabbyShadersProp;
        private static FieldInfo _shabbyShadersField;

        private static bool _tuChecked;
        private static MethodInfo _tuGetShaderMethod;

        public static Shader Find(string shaderName)
        {
            if (string.IsNullOrEmpty(shaderName))
                return null;

            // Prefer authoritative mod shader registries before built-in Shader.Find so Deferred,
            // Shabby, and TexturesUnlimited replacements win over stock forward shaders.
            Shader deferredShader = TryFindDeferredReplacement(shaderName);
            if (deferredShader != null)
                return deferredShader;

            Shader shabbyShader = TryFindShabbyShader(shaderName);
            if (shabbyShader != null)
                return shabbyShader;

            Shader tuShader = TryFindTexturesUnlimitedShader(shaderName);
            if (tuShader != null)
                return tuShader;

            if (_loadedShaderCache != null && _loadedShaderCache.TryGetValue(shaderName, out Shader cached) && cached != null)
                return cached;

            RebuildCache();
            if (_loadedShaderCache.TryGetValue(shaderName, out Shader found) && found != null)
                return found;

            return Shader.Find(shaderName);
        }

        public static void InvalidateCache()
        {
            _loadedShaderCache = null;
        }

        private static Assembly FindLoadedAssembly(string targetName)
        {
            if (AssemblyLoader.loadedAssemblies == null)
                return null;

            foreach (AssemblyLoader.LoadedAssembly loaded in AssemblyLoader.loadedAssemblies)
            {
                if (loaded?.assembly == null)
                    continue;

                if (string.Equals(loaded.name, targetName, StringComparison.OrdinalIgnoreCase))
                    return loaded.assembly;

                string asmName = loaded.assembly.GetName()?.Name;
                if (string.Equals(asmName, targetName, StringComparison.OrdinalIgnoreCase))
                    return loaded.assembly;
            }

            return null;
        }

        private static Shader LookupFromDictionaryMember(
            PropertyInfo prop,
            FieldInfo field,
            string shaderName
        )
        {
            if (prop == null && field == null)
                return null;

            try
            {
                object raw = prop != null ? prop.GetValue(null, null) : field.GetValue(null);
                if (raw is IDictionary dict && dict.Contains(shaderName))
                    return dict[shaderName] as Shader;
            }
            catch
            {
            }

            return null;
        }

        private static Shader TryFindDeferredReplacement(string shaderName)
        {
            if (!_deferredChecked)
            {
                _deferredChecked = true;
                try
                {
                    Assembly asm = FindLoadedAssembly("Deferred");
                    if (asm != null)
                    {
                        Type loaderType = asm.GetType("Deferred.ShaderLoader");
                        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
                        if (loaderType != null)
                        {
                            _deferredReplacementsProp = loaderType.GetProperty("ReplacementShaders", flags);
                            if (_deferredReplacementsProp == null)
                                _deferredReplacementsField = loaderType.GetField("replacementShaders", flags);
                        }

                        if (_deferredReplacementsProp == null && _deferredReplacementsField == null)
                        {
                            SinterweldLog.Warn(
                                "Deferred assembly is loaded, but Deferred.ShaderLoader.ReplacementShaders could not be reflected."
                            );
                        }
                    }
                }
                catch (Exception ex)
                {
                    SinterweldLog.Warn($"Deferred shader registry reflection failed: {ex.Message}");
                    _deferredReplacementsProp = null;
                    _deferredReplacementsField = null;
                }
            }

            return LookupFromDictionaryMember(_deferredReplacementsProp, _deferredReplacementsField, shaderName);
        }

        private static Shader TryFindShabbyShader(string shaderName)
        {
            if (!_shabbyChecked)
            {
                _shabbyChecked = true;
                try
                {
                    Assembly asm = FindLoadedAssembly("Shabby");
                    if (asm != null)
                    {
                        Type shabbyType = asm.GetType("Shabby.Shabby");
                        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
                        if (shabbyType != null)
                        {
                            _shabbyShadersField = shabbyType.GetField("loadedShaders", flags);
                            if (_shabbyShadersField == null)
                                _shabbyShadersProp = shabbyType.GetProperty("loadedShaders", flags);
                        }
                    }
                }
                catch (Exception ex)
                {
                    SinterweldLog.Warn($"Shabby shader registry reflection failed: {ex.Message}");
                    _shabbyShadersProp = null;
                    _shabbyShadersField = null;
                }
            }

            return LookupFromDictionaryMember(_shabbyShadersProp, _shabbyShadersField, shaderName);
        }

        private static Shader TryFindTexturesUnlimitedShader(string shaderName)
        {
            if (!_tuChecked)
            {
                _tuChecked = true;
                try
                {
                    Assembly asm = FindLoadedAssembly("TexturesUnlimited");
                    if (asm != null)
                    {
                        Type loaderType = asm.GetType("KSPShaderTools.TexturesUnlimitedLoader");
                        if (loaderType != null)
                        {
                            _tuGetShaderMethod = loaderType.GetMethod(
                                "getShader",
                                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
                                binder: null,
                                types: new[] { typeof(string) },
                                modifiers: null
                            );
                        }
                    }
                }
                catch (Exception ex)
                {
                    SinterweldLog.Warn($"TexturesUnlimited shader lookup reflection failed: {ex.Message}");
                    _tuGetShaderMethod = null;
                }
            }

            if (_tuGetShaderMethod == null)
                return null;

            try
            {
                return _tuGetShaderMethod.Invoke(null, new object[] { shaderName }) as Shader;
            }
            catch
            {
                return null;
            }
        }

        private static void RebuildCache()
        {
            var all = Resources.FindObjectsOfTypeAll<Shader>();
            _loadedShaderCache = new Dictionary<string, Shader>(all.Length, StringComparer.Ordinal);
            for (int i = 0; i < all.Length; i++)
            {
                Shader s = all[i];
                // Overwrite so later-loaded AssetBundle replacement shaders win over built-in ones.
                if (s != null && !string.IsNullOrEmpty(s.name))
                    _loadedShaderCache[s.name] = s;
            }
        }
    }
}
