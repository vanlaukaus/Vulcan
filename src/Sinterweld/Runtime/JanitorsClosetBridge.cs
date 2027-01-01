using System;
using System.Collections.Generic;
using System.Reflection;
using Sinterweld.Core;

namespace Sinterweld.Runtime
{
    internal static class JanitorsClosetBridge
    {
        private const BindingFlags AnyStatic =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        private const BindingFlags AnyInstance =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        private static bool _resolved;
        private static Type _modFilterWindowType;
        private static FieldInfo _inittedField;
        private static FieldInfo _instanceField;
        private static FieldInfo _configsField;
        private static FieldInfo _modHashField;
        private static FieldInfo _sizeHashField;
        private static FieldInfo _resourceHashField;
        private static FieldInfo _partModuleHashField;
        private static MethodInfo _initialPartsScanMethod;

        public static void RegisterWeldedPart(AvailablePart available)
        {
            if (available == null)
                return;

            EnsureResolved();
            if (_modFilterWindowType == null)
                return;

            try
            {
                // Clear JC's cached PART config array so FindPartMod sees newly registered welded configs.
                _configsField?.SetValue(null, null);

                if (_inittedField == null || _instanceField == null || _initialPartsScanMethod == null)
                    return;

                bool initted = _inittedField.GetValue(null) is bool b && b;
                if (!initted)
                    return;

                object instance = _instanceField.GetValue(null);
                if (instance == null || (instance is UnityEngine.Object uo && uo == null))
                    return;

                _initialPartsScanMethod.Invoke(
                    instance,
                    new object[] { new List<AvailablePart> { available } }
                );
                SinterweldLog.Info($"Registered welded part '{available.name}' with Janitor's Closet filter cache.");
            }
            catch (Exception ex)
            {
                SinterweldLog.Exception($"Failed to register '{available.name}' with Janitor's Closet", ex);
            }
        }

        public static void UnregisterDeletedPart(AvailablePart available)
        {
            if (available == null)
                return;

            EnsureResolved();
            if (_modFilterWindowType == null)
                return;

            try
            {
                _configsField?.SetValue(null, null);
                RemoveFromHash(_modHashField, available);
                RemoveFromHash(_sizeHashField, available);
                RemoveFromHash(_resourceHashField, available);
                RemoveFromHash(_partModuleHashField, available);
            }
            catch (Exception ex)
            {
                SinterweldLog.Exception($"Failed to unregister '{available.name}' from Janitor's Closet", ex);
            }
        }

        private static void RemoveFromHash(FieldInfo field, AvailablePart available)
        {
            if (field == null)
                return;

            var dict = field.GetValue(null) as SortedDictionary<string, HashSet<AvailablePart>>;
            if (dict == null)
                return;

            foreach (HashSet<AvailablePart> set in dict.Values)
                set?.Remove(available);
        }

        private static void EnsureResolved()
        {
            if (_resolved)
                return;
            _resolved = true;

            try
            {
                Assembly jcAssembly = FindJanitorsClosetAssembly();
                if (jcAssembly == null)
                    return;

                _modFilterWindowType = jcAssembly.GetType("JanitorsCloset.ModFilterWindow");
                if (_modFilterWindowType == null)
                    return;

                _inittedField = _modFilterWindowType.GetField("initted", AnyStatic);
                _instanceField = _modFilterWindowType.GetField("instance", AnyStatic);
                _configsField = _modFilterWindowType.GetField("configs", AnyStatic);
                _modHashField = _modFilterWindowType.GetField("modHash", AnyStatic);
                _sizeHashField = _modFilterWindowType.GetField("sizeHash", AnyStatic);
                _resourceHashField = _modFilterWindowType.GetField("resourceHash", AnyStatic);
                _partModuleHashField = _modFilterWindowType.GetField("partModuleHash", AnyStatic);
                _initialPartsScanMethod = _modFilterWindowType.GetMethod(
                    "InitialPartsScan",
                    AnyInstance,
                    binder: null,
                    types: new[] { typeof(List<AvailablePart>) },
                    modifiers: null
                );
            }
            catch (Exception ex)
            {
                SinterweldLog.Exception("Failed to initialize Janitor's Closet bridge", ex);
                _modFilterWindowType = null;
            }
        }

        private static Assembly FindJanitorsClosetAssembly()
        {
            if (AssemblyLoader.loadedAssemblies != null)
            {
                foreach (AssemblyLoader.LoadedAssembly loaded in AssemblyLoader.loadedAssemblies)
                {
                    if (
                        loaded?.assembly != null
                        && string.Equals(loaded.name, "JanitorsCloset", StringComparison.OrdinalIgnoreCase)
                    )
                    {
                        return loaded.assembly;
                    }
                }
            }

            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (string.Equals(asm.GetName().Name, "JanitorsCloset", StringComparison.OrdinalIgnoreCase))
                    return asm;
            }

            return null;
        }
    }
}
