using System;
using System.Collections.Generic;
using KSP.UI.Screens;
using RUI.Icons.Selectable;
using UnityEngine;

namespace Sinterweld.Core
{
    internal sealed class StockCategoryEntry
    {
        public PartCategories Category { get; }
        public string DisplayName { get; }
        public string ShortName { get; }
        public string StockIconName { get; }
        public Func<PartCategorizer, PartCategorizer.Category> GetSubcategory { get; }

        public StockCategoryEntry(
            PartCategories category,
            string displayName,
            string shortName,
            string stockIconName,
            Func<PartCategorizer, PartCategorizer.Category> getSubcategory
        )
        {
            Category = category;
            DisplayName = displayName;
            ShortName = shortName;
            StockIconName = stockIconName;
            GetSubcategory = getSubcategory;
        }
    }

    internal static class EditorCategoryCatalog
    {
        public const string SinterweldToken = "Sinterweld";
        public const string LegacyVulcanToken = "Vulcan";
        public const string SinterweldIconUrl = "Sinterweld/Icons/sinterweld-flame";

        public static readonly StockCategoryEntry[] StockCategories =
        {
            new StockCategoryEntry(PartCategories.Pods, "Pods", "Pods", "stockIcon_pods", pc => pc.subcategoryFunctionPods),
            new StockCategoryEntry(PartCategories.FuelTank, "Fuel Tanks", "Fuel", "stockIcon_fueltank", pc => pc.subcategoryFunctionFuelTank),
            new StockCategoryEntry(PartCategories.Engine, "Engines", "Engines", "stockIcon_engine", pc => pc.subcategoryFunctionEngine),
            new StockCategoryEntry(PartCategories.Control, "Command & Control", "Control", "stockIcon_cmdctrl", pc => pc.subcategoryFunctionControl),
            new StockCategoryEntry(PartCategories.Structural, "Structural", "Structural", "stockIcon_structural", pc => pc.subcategoryFunctionStructural),
            new StockCategoryEntry(PartCategories.Robotics, "Robotics", "Robotics", "serenityIcon_robotics", pc => pc.subcategoryFunctionRobotics),
            new StockCategoryEntry(PartCategories.Coupling, "Coupling", "Coupling", "stockIcon_coupling", pc => pc.subcategoryFunctionCoupling),
            new StockCategoryEntry(PartCategories.Payload, "Payload", "Payload", "stockIcon_payload", pc => pc.subcategoryFunctionPayload),
            new StockCategoryEntry(PartCategories.Aero, "Aerodynamics", "Aero", "stockIcon_aerodynamics", pc => pc.subcategoryFunctionAero),
            new StockCategoryEntry(PartCategories.Ground, "Ground", "Ground", "stockIcon_ground", pc => pc.subcategoryFunctionGround),
            new StockCategoryEntry(PartCategories.Thermal, "Thermal", "Thermal", "stockIcon_thermal", pc => pc.subcategoryFunctionThermal),
            new StockCategoryEntry(PartCategories.Electrical, "Electrical", "Electrical", "stockIcon_electrical", pc => pc.subcategoryFunctionElectrical),
            new StockCategoryEntry(PartCategories.Communication, "Communication", "Comms", "stockIcon_communication", pc => pc.subcategoryFunctionCommunication),
            new StockCategoryEntry(PartCategories.Science, "Science", "Science", "stockIcon_science", pc => pc.subcategoryFunctionScience),
            new StockCategoryEntry(PartCategories.Cargo, "Cargo", "Cargo", "stockIcon_cargo", pc => pc.subcategoryFunctionCargo),
            new StockCategoryEntry(PartCategories.Utility, "Utility", "Utility", "stockIcon_utility", pc => pc.subcategoryFunctionUtility),
        };

        public static bool IsStockCategory(PartCategories category)
        {
            for (int i = 0; i < StockCategories.Length; i++)
            {
                if (StockCategories[i].Category == category)
                    return true;
            }
            return false;
        }

        public static bool IsAvailableInEditor(PartCategorizer pc, StockCategoryEntry entry)
        {
            if (entry == null)
                return false;
            if (entry.Category == PartCategories.Robotics && pc != null)
                return pc.subcategoryFunctionRobotics != null;
            return true;
        }

        public static Texture GetStockIconTexture(PartCategorizer pc, StockCategoryEntry entry)
        {
            if (entry == null)
                return null;

            Icon icon = null;
            if (pc != null)
            {
                PartCategorizer.Category sub = entry.GetSubcategory(pc);
                icon = sub?.button?.icon;
                if (icon == null && pc.iconLoader != null && !string.IsNullOrEmpty(entry.StockIconName))
                    icon = pc.iconLoader.GetIcon(entry.StockIconName);
            }

            if (icon == null)
                return null;

            return icon.iconSelected != null ? icon.iconSelected : icon.iconNormal;
        }

        public static Texture GetSinterweldIconTexture()
        {
            return GameDatabase.Instance?.GetTexture(SinterweldIconUrl, asNormalMap: false);
        }

        public static PartCategories GetPrimaryPartCategory(ICollection<PartCategories> stockCategories)
        {
            if (stockCategories == null || stockCategories.Count == 0)
                return PartCategories.none;

            for (int i = 0; i < StockCategories.Length; i++)
            {
                PartCategories cat = StockCategories[i].Category;
                if (stockCategories.Contains(cat))
                    return cat;
            }

            return PartCategories.none;
        }

        public static string FormatPartConfigCategory(ICollection<PartCategories> stockCategories)
        {
            PartCategories primary = GetPrimaryPartCategory(stockCategories);
            return primary == PartCategories.none ? "none" : primary.ToString();
        }

        public static string SerializeSelection(
            bool includeSinterweld,
            ICollection<PartCategories> stockCategories
        )
        {
            var tokens = new List<string>();
            if (includeSinterweld)
                tokens.Add(SinterweldToken);

            if (stockCategories != null && stockCategories.Count > 0)
            {
                for (int i = 0; i < StockCategories.Length; i++)
                {
                    PartCategories cat = StockCategories[i].Category;
                    if (stockCategories.Contains(cat))
                        tokens.Add(cat.ToString());
                }
            }

            if (tokens.Count == 0)
                tokens.Add(SinterweldToken);

            return string.Join(",", tokens);
        }

        public static void ParseCategories(
            string raw,
            out bool includeSinterweld,
            out HashSet<PartCategories> stockCategories
        )
        {
            includeSinterweld = false;
            stockCategories = new HashSet<PartCategories>();

            if (string.IsNullOrWhiteSpace(raw))
            {
                // Legacy configs without editorCategories stay in the Sinterweld tab only.
                includeSinterweld = true;
                return;
            }

            string[] parts = raw.Split(',');
            for (int i = 0; i < parts.Length; i++)
            {
                string token = parts[i].Trim();
                if (string.IsNullOrEmpty(token))
                    continue;

                if (
                    string.Equals(token, SinterweldToken, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(token, LegacyVulcanToken, StringComparison.OrdinalIgnoreCase)
                )
                {
                    includeSinterweld = true;
                }
                else if (
                    Enum.TryParse(token, ignoreCase: true, out PartCategories parsed)
                    && parsed != PartCategories.none
                    && IsStockCategory(parsed)
                )
                {
                    stockCategories.Add(parsed);
                }
            }

            if (!includeSinterweld && stockCategories.Count == 0)
                includeSinterweld = true;
        }
    }
}
