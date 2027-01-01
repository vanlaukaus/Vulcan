using System.Collections.Generic;

namespace Sinterweld.Rebuild
{
    // Legacy PartModule aliases so parts, .craft files, and vessels saved with Vulcan still load seamlessly.
    public class ModuleVulcanWeld : ModuleSinterweld { }

    public class ModuleVulcanLights : ModuleSinterweldLights { }

    // Registers "Vulcan" with ModuleManager so legacy PART:NEEDS[...&Vulcan] configs continue loading.
    public static class LegacyVulcanModList
    {
        public static IEnumerable<string> ModuleManagerAddToModList()
        {
            return new[] { "Vulcan" };
        }
    }
}
