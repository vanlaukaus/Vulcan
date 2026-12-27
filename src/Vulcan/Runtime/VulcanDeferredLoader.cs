using System.Collections.Generic;
using UnityEngine;
using Vulcan.Core;
using Vulcan.Rebuild;

namespace Vulcan.Runtime
{
    // Completes deferred rebuilds for source parts that loaded after zzzzVulcanParts.
    [KSPAddon(KSPAddon.Startup.MainMenu, once: true)]
    internal class VulcanDeferredLoader : MonoBehaviour
    {
        private static readonly List<ModuleVulcanWeld> Pending = new List<ModuleVulcanWeld>();

        public static void Enqueue(ModuleVulcanWeld module)
        {
            if (module != null && !Pending.Contains(module))
                Pending.Add(module);
        }

        private void Start()
        {
            if (Pending.Count > 0)
            {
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

            VulcanRegistry.NormalizeLegacyCategories();
        }
    }
}
