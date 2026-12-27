using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace Vulcan.Rebuild
{
    internal static class ShaderResolver
    {
        private static Dictionary<string, Shader> _loadedShaderCache;
        private static bool _deferredChecked;
        private static PropertyInfo _deferredReplacementsProp;

        public static Shader Find(string shaderName)
        {
            if (string.IsNullOrEmpty(shaderName))
                return null;

            // Prefer Deferred's replacement shader table when Deferred is installed.
            Shader deferredShader = TryFindDeferredReplacement(shaderName);
            if (deferredShader != null)
                return deferredShader;

            Shader shader = Shader.Find(shaderName);
            if (shader != null)
                return shader;

            if (_loadedShaderCache != null && _loadedShaderCache.TryGetValue(shaderName, out Shader cached) && cached != null)
                return cached;

            RebuildCache();
            if (_loadedShaderCache.TryGetValue(shaderName, out Shader found) && found != null)
                return found;

            return null;
        }

        public static void InvalidateCache()
        {
            _loadedShaderCache = null;
        }

        private static Shader TryFindDeferredReplacement(string shaderName)
        {
            if (!_deferredChecked)
            {
                _deferredChecked = true;
                try
                {
                    if (AssemblyLoader.loadedAssemblies != null)
                    {
                        foreach (AssemblyLoader.LoadedAssembly loaded in AssemblyLoader.loadedAssemblies)
                        {
                            if (
                                loaded?.assembly == null
                                || !string.Equals(loaded.name, "Deferred", StringComparison.OrdinalIgnoreCase)
                            )
                                continue;

                            Type loaderType = loaded.assembly.GetType("Deferred.ShaderLoader");
                            if (loaderType != null)
                            {
                                _deferredReplacementsProp = loaderType.GetProperty(
                                    "ReplacementShaders",
                                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static
                                );
                            }
                            break;
                        }
                    }
                }
                catch
                {
                    _deferredReplacementsProp = null;
                }
            }

            if (_deferredReplacementsProp == null)
                return null;

            try
            {
                if (
                    _deferredReplacementsProp.GetValue(null) is Dictionary<string, Shader> map
                    && map.TryGetValue(shaderName, out Shader rep)
                    && rep != null
                )
                {
                    return rep;
                }
            }
            catch
            {
            }

            return null;
        }

        private static void RebuildCache()
        {
            var all = Resources.FindObjectsOfTypeAll<Shader>();
            _loadedShaderCache = new Dictionary<string, Shader>(all.Length, StringComparer.Ordinal);
            for (int i = 0; i < all.Length; i++)
            {
                Shader s = all[i];
                if (s != null && !string.IsNullOrEmpty(s.name) && !_loadedShaderCache.ContainsKey(s.name))
                    _loadedShaderCache[s.name] = s;
            }
        }
    }
}
