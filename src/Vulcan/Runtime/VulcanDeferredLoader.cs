using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using Vulcan.Core;
using Vulcan.Rebuild;

namespace Vulcan.Runtime
{
    // Completes deferred rebuilds for source parts or AssetBundle shaders that load after zzzzVulcanParts.
    [KSPAddon(KSPAddon.Startup.MainMenu, once: true)]
    internal class VulcanDeferredLoader : MonoBehaviour
    {
        private static readonly List<ModuleVulcanWeld> Pending = new List<ModuleVulcanWeld>();

        public static bool HasCompleted { get; private set; }

        public static void Enqueue(ModuleVulcanWeld module)
        {
            if (module != null && !Pending.Contains(module))
                Pending.Add(module);
        }

        private void Start()
        {
            VulcanRegistry.NormalizeLegacyCategories();
            StartCoroutine(RunDeferredPass());
        }

        private IEnumerator RunDeferredPass()
        {
            // Wait two frames so MainMenu addons (e.g. B9-PWings-Fork AssetBundle shaders,
            // Deferred) finish Start() before we refresh shaders and rebuild deferred prefabs.
            yield return null;
            yield return null;

            HasCompleted = true;

            if (Pending.Count == 0)
                yield break;

            ShaderResolver.InvalidateCache();
            VulcanLog.Info($"Processing {Pending.Count} deferred welded part prefab(s)...");
            int rebuilt = 0;
            int failed = 0;

            for (int i = 0; i < Pending.Count; i++)
            {
                ModuleVulcanWeld mod = Pending[i];
                if (mod == null)
                    continue;

                if (mod.TryCompleteDeferredBuild())
                {
                    rebuilt++;
                    AvailablePart ap = mod.part?.partInfo;
                    if (ap != null && PartLoader.Instance != null)
                        KspInternals.EnsurePartIcon(PartLoader.Instance, ap, forceRebuild: true);
                }
                else
                {
                    failed++;
                    VulcanLog.Error(
                        $"Deferred weld build failed for '{mod.part?.name}': one or more source parts could not be found."
                    );
                }
            }

            Pending.Clear();
            VulcanLog.Info($"Deferred weld rebuild complete: {rebuilt} succeeded, {failed} failed.");
        }
    }
}
