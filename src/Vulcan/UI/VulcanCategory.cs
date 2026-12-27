using System;
using System.Linq;
using System.Runtime.CompilerServices;
using KSP.UI;
using KSP.UI.Screens;
using RUI.Icons.Selectable;
using UnityEngine;
using UnityEngine.EventSystems;
using Vulcan.Core;

namespace Vulcan.UI
{
    [KSPAddon(KSPAddon.Startup.EditorAny, once: false)]
    internal class VulcanCategory : MonoBehaviour
    {
        private const string CategoryName = "VulcanWelds";
        private const string CategoryDisplayName = "Vulcan";
        private const string IconUrl = "Vulcan/Icons/vulcan-anvil";
        private const string PartListAreaPath =
            "_UIMaster/MainCanvas/Editor/Panel Parts List/Mode Transition/PartList Area";

        private static readonly ConditionalWeakTable<EditorPartListFilter<AvailablePart>, object>
            WrappedStockFilters = new ConditionalWeakTable<EditorPartListFilter<AvailablePart>, object>();

        private PartCategorizer.Category _filter;
        private VulcanDropZone _dropZone;

        private void Awake()
        {
            GameEvents.onGUIEditorToolbarReady.Add(OnToolbarReady);
            GameEvents.onTooltipSpawned.Add(OnTooltipSpawned);

            if (PartCategorizer.Instance != null && PartCategorizer.Instance.filters.Count > 0)
                OnToolbarReady();
        }

        private void OnDestroy()
        {
            GameEvents.onGUIEditorToolbarReady.Remove(OnToolbarReady);
            GameEvents.onTooltipSpawned.Remove(OnTooltipSpawned);
            UnhookFilter();

            if (_dropZone != null)
                Destroy(_dropZone.gameObject);
        }

        private void OnTooltipSpawned(ITooltipController controller, Tooltip tooltip)
        {
            VulcanTooltipDelete.HandleTooltipSpawned(controller, tooltip);
        }

        private void OnToolbarReady()
        {
            if (PartCategorizer.Instance == null)
            {
                VulcanLog.Warn("PartCategorizer.Instance was null when toolbar ready event fired.");
                return;
            }

            RegisterFilter();
            HookStockCategoryFilters();
            BuildDropZone();
        }

        private void RegisterFilter()
        {
            PartCategorizer categorizer = PartCategorizer.Instance;
            PartCategorizer.Category existing = categorizer.filters.FirstOrDefault(
                c => c?.button?.categoryName == CategoryName
            );

            if (existing != null)
            {
                _filter = existing;
                _filter.displayType = EditorPartList.State.PartsList;
                if (_filter.buttonPlus != null)
                {
                    Destroy(_filter.buttonPlus.container.gameObject);
                    _filter.buttonPlus = null;
                }
                foreach (PartCategorizer.Category sub in _filter.subcategories)
                {
                    if (sub.exclusionFilter != null)
                        KspInternals.SetFilterCriteria(sub.exclusionFilter, VulcanRegistry.ShowInVulcanTab);
                }
            }
            else
            {
                Texture2D iconTex = GameDatabase.Instance.GetTexture(IconUrl, asNormalMap: false);
                if (iconTex == null)
                    VulcanLog.Warn($"Category icon '{IconUrl}' not found in GameDatabase.");

                var icon = new Icon(CategoryName, iconTex, iconTex, simple: true);
                var forgeOrange = new Color(0.95f, 0.45f, 0.12f, 1f);

                // Construct with PartsList state so stock hides the CustomPartList "add subcategory" button.
                PartCategorizerButton button = PartCategorizer.InstantiatePartCategorizerButton(
                    CategoryName,
                    CategoryDisplayName,
                    icon,
                    forgeOrange,
                    categorizer.colorIcons
                );

                var topFilter = new EditorPartListFilter<AvailablePart>(
                    CategoryName + "_LeftBar",
                    _ => false
                );

                _filter = new PartCategorizer.Category(
                    PartCategorizer.ButtonType.FILTER,
                    EditorPartList.State.PartsList,
                    button,
                    topFilter,
                    addItem: false
                );

                int insertIdx = Mathf.Max(0, categorizer.filters.Count - 1);
                categorizer.scrollListMain.InsertItem(button.container, insertIdx);

                PartCategorizer.AddCustomSubcategoryFilter(
                    _filter,
                    "VulcanAll",
                    "All Welded Parts",
                    icon,
                    VulcanRegistry.ShowInVulcanTab
                );
            }

            MoveBelowSubassemblies();
            HookFilter();
        }

        private static void HookStockCategoryFilters()
        {
            PartCategorizer categorizer = PartCategorizer.Instance;
            if (categorizer == null)
                return;

            for (int i = 0; i < EditorCategoryCatalog.StockCategories.Length; i++)
            {
                StockCategoryEntry entry = EditorCategoryCatalog.StockCategories[i];
                PartCategorizer.Category sub = entry.GetSubcategory(categorizer);
                EditorPartListFilter<AvailablePart> filter = sub?.exclusionFilter;
                if (filter == null || WrappedStockFilters.TryGetValue(filter, out _))
                    continue;

                Func<AvailablePart, bool> original = KspInternals.GetFilterCriteria(filter);
                if (original == null)
                    continue;

                PartCategories targetCategory = entry.Category;
                KspInternals.SetFilterCriteria(
                    filter,
                    ap => original(ap) || VulcanRegistry.MatchesExtraStockCategory(ap, targetCategory)
                );
                WrappedStockFilters.Add(filter, new object());
            }
        }

        private void MoveBelowSubassemblies()
        {
            PartCategorizer categorizer = PartCategorizer.Instance;
            PartCategorizer.Category sub = KspInternals.GetSubassembliesCategory(categorizer);
            if (sub?.button?.container == null || _filter?.button?.container == null)
                return;

            UIList list = categorizer.scrollListMain;
            int subIndex = list.GetIndex(sub.button.container);
            if (subIndex < 0)
                return;

            list.RemoveItem(_filter.button.container, deleteItem: false);
            list.InsertItem(_filter.button.container, subIndex + 1);
        }

        private void HookFilter()
        {
            if (_filter?.button?.activeButton == null)
                return;
            _filter.button.activeButton.onTrueBtn.AddListener(OnFilterActivated);
            _filter.button.activeButton.onFalseBtn.AddListener(OnFilterDeactivated);
        }

        private void UnhookFilter()
        {
            if (_filter?.button?.activeButton == null)
                return;
            _filter.button.activeButton.onTrueBtn.RemoveListener(OnFilterActivated);
            _filter.button.activeButton.onFalseBtn.RemoveListener(OnFilterDeactivated);
        }

        private void BuildDropZone()
        {
            GameObject partListArea = GameObject.Find(PartListAreaPath);
            if (partListArea == null)
            {
                VulcanLog.Warn($"Could not find PartList Area at '{PartListAreaPath}'.");
                return;
            }

            Transform existing = partListArea.transform.Find(VulcanDropZone.ObjectName);
            if (existing != null)
                DestroyImmediate(existing.gameObject);

            _dropZone = VulcanDropZone.Create(partListArea.transform);
        }

        private void OnFilterActivated(
            UIRadioButton button,
            UIRadioButton.CallType callType,
            PointerEventData data
        )
        {
            if (this == null)
                return;
            _dropZone?.Show();
        }

        private void OnFilterDeactivated(
            UIRadioButton button,
            UIRadioButton.CallType callType,
            PointerEventData data
        )
        {
            if (this == null)
                return;
            _dropZone?.Hide();
        }
    }
}
