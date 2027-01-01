using System;
using UnityEngine;

namespace Sinterweld.Core
{
    internal static class SinterweldLog
    {
        private const string Prefix = "[Sinterweld] ";

        public static void Info(string message) => Debug.Log(Prefix + message);

        public static void Warn(string message) => Debug.LogWarning(Prefix + message);

        public static void Error(string message) => Debug.LogError(Prefix + message);

        public static void Exception(string context, Exception ex)
        {
            Debug.LogError(Prefix + context + ": " + ex);
        }

        public static void BeginTrace(string sessionLabel) { }

        public static void Trace(string message) { }

        public static void EndTrace() { }
    }
}
