using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using KSP.UI.Screens;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Sinterweld.Capture;
using Sinterweld.Core;
using Sinterweld.Runtime;

namespace Sinterweld.UI
{
    internal static class SinterweldWeldDialog
    {
        private const string LockId = "SinterweldWeldDialogLock";

        public static void Show(Part rootPart)
        {
            ValidationResult validation = WeldValidator.ValidateSubtree(rootPart);
            if (!validation.IsValid)
            {
                ShowBlockedDialog(validation);
                return;
            }

            ShowOptionsDialog(rootPart, validation);
        }

        private static void ShowBlockedDialog(ValidationResult validation)
        {
            InputLockManager.SetControlLock(ControlTypes.EDITOR_SOFT_LOCK, LockId);

            var sb = new StringBuilder();
            sb.AppendLine("This assembly cannot be welded:");
            sb.AppendLine();
            for (int i = 0; i < validation.BlockingErrors.Count; i++)
                sb.Append("• ").AppendLine(validation.BlockingErrors[i]);

            PopupDialog
                .SpawnPopupDialog(
                    new Vector2(0.5f, 0.5f),
                    new Vector2(0.5f, 0.5f),
                    new MultiOptionDialog(
                        "SinterweldWeldBlocked",
                        sb.ToString().TrimEnd(),
                        "Sinterweld — Unsupported Parts",
                        HighLogic.UISkin,
                        360f,
                        new DialogGUIButton("OK", ReleaseLock, dismissOnSelect: true)
                    ),
                    persistAcrossScenes: false,
                    HighLogic.UISkin
                )
                .OnDismiss = ReleaseLock;
        }

        private static void ShowOptionsDialog(Part rootPart, ValidationResult validation)
        {
            InputLockManager.SetControlLock(ControlTypes.EDITOR_SOFT_LOCK, LockId);

            bool autoRootNodes = validation.ExternalNodeCount > 64;
            bool autoSimpleColliders = validation.PartCount >= 150;

            var options = new WeldOptions
            {
                Title = SuggestTitle(rootPart),
                Description = $"Welded with Sinterweld from {validation.PartCount} parts.",
                CombineMeshes = true,
                EnableTweakScale = TweakScaleBridge.IsTweakScaleInstalled,
                EnableCabinLights = validation.CabinLightPartCount > 0,
                KeepResources = false,
                CenterOriginOnCoM = false,
                NodeMode = autoRootNodes ? AttachNodeMode.RootOnly : AttachNodeMode.AllExternal,
                ColliderMode = autoSimpleColliders ? ColliderMode.Simplified : ColliderMode.Exact,
                IncludeSinterweldTab = true,
            };

            CategoryPickerState categoryPicker = BuildCategoryPicker(options);

            var summary = new StringBuilder();
            summary.Append(
                $"Ready to weld {validation.PartCount} parts into 1 structural part ({validation.ExternalNodeCount} external attach node(s))."
            );
            if (validation.ProceduralPartCount > 0)
                summary.Append($"\nIncludes {validation.ProceduralPartCount} procedural part(s) (baked to .swmesh).");
            if (validation.CabinLightPartCount > 0)
                summary.Append($"\nDetected {validation.CabinLightPartCount} part(s) with cabin window lights.");
            if (autoRootNodes || autoSimpleColliders)
                summary.Append("\nLarge-build performance defaults pre-selected below (click to change).");
            for (int i = 0; i < validation.Warnings.Count; i++)
                summary.Append("\n\nNote: ").Append(validation.Warnings[i]);

            var items = new List<DialogGUIBase>
            {
                new DialogGUILabel("Part Title:"),
                new DialogGUITextInput(
                    options.Title,
                    false,
                    64,
                    val =>
                    {
                        options.Title = val;
                        return val;
                    },
                    26f
                ),
                new DialogGUILabel("Description:"),
                new DialogGUITextInput(
                    options.Description,
                    true,
                    256,
                    val =>
                    {
                        options.Description = val;
                        return val;
                    },
                    48f
                ),
                new DialogGUILabel(() => categoryPicker.BuildHeaderText(), expandW: true, expandH: false),
                categoryPicker.Container,
                new DialogGUIButton(
                    () => "Attach Nodes: " + FormatNodeMode(options.NodeMode),
                    () => options.NodeMode = (AttachNodeMode)(((int)options.NodeMode + 1) % 3),
                    370f,
                    28f,
                    false
                ),
                new DialogGUIButton(
                    () => "Colliders: " + FormatColliderMode(options.ColliderMode),
                    () => options.ColliderMode = (ColliderMode)(((int)options.ColliderMode + 1) % 3),
                    370f,
                    28f,
                    false
                ),
                new DialogGUIToggle(
                    () => options.CombineMeshes,
                    "Combine static meshes (reduces draw calls)",
                    val => options.CombineMeshes = val
                ),
                new DialogGUIToggle(
                    () => options.CenterOriginOnCoM,
                    "Center part origin on Center of Mass",
                    val => options.CenterOriginOnCoM = val
                ),
            };

            if (validation.CabinLightPartCount > 0)
            {
                items.Add(
                    new DialogGUIToggle(
                        () => options.EnableCabinLights,
                        "Unified cabin light toggle (PAW + U key)",
                        val => options.EnableCabinLights = val
                    )
                );
            }

            if (TweakScaleBridge.IsTweakScaleInstalled)
            {
                items.Add(
                    new DialogGUIToggle(
                        () => options.EnableTweakScale,
                        "Enable TweakScale Rescaled on welded part",
                        val => options.EnableTweakScale = val
                    )
                );
            }

            List<Part> subtreeParts = WeldValidator.CollectSubtreeParts(rootPart);
            List<DetectedModuleInfo> detectedModules = ModuleAggregator.InspectSubtree(rootPart, subtreeParts);

            if (validation.HasResources)
            {
                items.Add(
                    new DialogGUIToggle(
                        () => options.KeepResources,
                        "Keep resource capacities (tanks / batteries)",
                        val => options.KeepResources = val
                    )
                );
            }

            if (detectedModules.Count > 0)
            {
                items.Add(new DialogGUILabel("Preserved Modules (optional):"));
                if (detectedModules.Count <= 4)
                {
                    for (int i = 0; i < detectedModules.Count; i++)
                        items.Add(CreateModuleToggle(detectedModules[i], options));
                }
                else
                {
                    var scrollItems = new List<DialogGUIBase>(detectedModules.Count + 1)
                    {
                        new DialogGUIContentSizer(
                            ContentSizeFitter.FitMode.Unconstrained,
                            ContentSizeFitter.FitMode.PreferredSize,
                            true
                        ),
                    };
                    for (int i = 0; i < detectedModules.Count; i++)
                        scrollItems.Add(CreateModuleToggle(detectedModules[i], options));

                    items.Add(
                        new DialogGUIScrollList(
                            new Vector2(370f, 128f),
                            hScroll: false,
                            vScroll: true,
                            new DialogGUIVerticalLayout(
                                10f,
                                100f,
                                4f,
                                new RectOffset(6, 18, 4, 4),
                                TextAnchor.UpperLeft,
                                scrollItems.ToArray()
                            )
                        )
                    );
                }
            }

            items.Add(
                new DialogGUIHorizontalLayout(
                    new DialogGUIButton(
                        "Weld",
                        () => OnConfirm(rootPart, options),
                        dismissOnSelect: true
                    ),
                    new DialogGUIButton(
                        "Cancel",
                        ReleaseLock,
                        dismissOnSelect: true
                    )
                )
            );

            PopupDialog dialog = PopupDialog.SpawnPopupDialog(
                new Vector2(0.5f, 0.5f),
                new Vector2(0.5f, 0.5f),
                new MultiOptionDialog(
                    "SinterweldWeldOptions",
                    summary.ToString(),
                    "Sinterweld — Create Welded Part",
                    HighLogic.UISkin,
                    400f,
                    items.ToArray()
                ),
                persistAcrossScenes: false,
                HighLogic.UISkin
            );
            dialog.OnDismiss = ReleaseLock;
            categoryPicker.AttachPostSpawnVisuals();
        }

        private sealed class CategoryIconCell
        {
            public string DisplayName;
            public Func<bool> IsSelected;
            public Color ActiveTint;
            public DialogGUIToggleButton Button;
            public DialogGUIImage IconImage;
            public bool IsHovered;
        }

        private sealed class CategoryPickerState
        {
            public const int Columns = 9;
            public const float CellWidth = 36f;
            public const float CellHeight = 30f;
            public const float Spacing = 4f;
            public const int Padding = 2;

            public WeldOptions Options;
            public DialogGUIVerticalLayout Container;
            public List<DialogGUIHorizontalLayout> Rows = new List<DialogGUIHorizontalLayout>();
            public List<CategoryIconCell> Cells = new List<CategoryIconCell>();
            public string HoveredName;

            public string BuildHeaderText()
            {
                string selectedSummary = FormatSelectedTabs(Options, maxListed: 4);
                if (!string.IsNullOrEmpty(HoveredName))
                    return $"Editor Tabs: {selectedSummary}  [{HoveredName}]";
                return $"Editor Tabs: {selectedSummary}";
            }

            public void AttachPostSpawnVisuals()
            {
                if (Container?.uiItem != null)
                {
                    int rows = Mathf.Max(1, Rows.Count);
                    float gridHeight = rows * CellHeight + (rows - 1) * Spacing + Padding * 2;
                    LayoutElement le =
                        Container.uiItem.GetComponent<LayoutElement>()
                        ?? Container.uiItem.AddComponent<LayoutElement>();
                    le.minHeight = gridHeight;
                    le.preferredHeight = gridHeight;
                    le.flexibleHeight = 0f;

                    var vlg = Container.uiItem.GetComponent<VerticalLayoutGroup>();
                    if (vlg != null)
                    {
                        vlg.childAlignment = TextAnchor.UpperCenter;
                        vlg.childControlWidth = true;
                        vlg.childControlHeight = true;
                        vlg.childForceExpandWidth = true;
                        vlg.childForceExpandHeight = false;
                        vlg.spacing = Spacing;
                    }
                }

                for (int r = 0; r < Rows.Count; r++)
                {
                    GameObject rowGo = Rows[r]?.uiItem;
                    if (rowGo == null)
                        continue;

                    var hlg = rowGo.GetComponent<HorizontalLayoutGroup>();
                    if (hlg != null)
                    {
                        hlg.childAlignment = TextAnchor.MiddleCenter;
                        hlg.childControlWidth = true;
                        hlg.childControlHeight = true;
                        hlg.childForceExpandWidth = false;
                        hlg.childForceExpandHeight = false;
                        hlg.spacing = Spacing;
                    }

                    LayoutElement rowLe =
                        rowGo.GetComponent<LayoutElement>() ?? rowGo.AddComponent<LayoutElement>();
                    rowLe.minHeight = CellHeight;
                    rowLe.preferredHeight = CellHeight;
                    rowLe.flexibleWidth = 1f;
                    rowLe.flexibleHeight = 0f;
                }

                for (int i = 0; i < Cells.Count; i++)
                {
                    CategoryIconCell cell = Cells[i];
                    if (cell.IconImage?.uiItem != null)
                    {
                        var rt = cell.IconImage.uiItem.GetComponent<RectTransform>();
                        if (rt != null)
                        {
                            rt.anchorMin = new Vector2(0.5f, 0.5f);
                            rt.anchorMax = new Vector2(0.5f, 0.5f);
                            rt.pivot = new Vector2(0.5f, 0.5f);
                            rt.anchoredPosition = Vector2.zero;
                            rt.sizeDelta = new Vector2(20f, 20f);
                        }

                        var rawImg = cell.IconImage.uiItem.GetComponent<RawImage>();
                        if (rawImg != null)
                        {
                            rawImg.raycastTarget = false;
                            ApplyCellIconTint(cell, rawImg);
                            cell.IconImage.OnUpdate = () => ApplyCellIconTint(cell, rawImg);
                        }
                    }

                    if (cell.Button?.uiItem != null)
                    {
                        LayoutElement btnLe =
                            cell.Button.uiItem.GetComponent<LayoutElement>()
                            ?? cell.Button.uiItem.AddComponent<LayoutElement>();
                        btnLe.minWidth = CellWidth;
                        btnLe.preferredWidth = CellWidth;
                        btnLe.flexibleWidth = 0f;
                        btnLe.minHeight = CellHeight;
                        btnLe.preferredHeight = CellHeight;
                        btnLe.flexibleHeight = 0f;

                        EventTrigger trigger =
                            cell.Button.uiItem.GetComponent<EventTrigger>()
                            ?? cell.Button.uiItem.AddComponent<EventTrigger>();

                        var enterEntry = new EventTrigger.Entry { eventID = EventTriggerType.PointerEnter };
                        enterEntry.callback.AddListener(_ =>
                        {
                            cell.IsHovered = true;
                            HoveredName = cell.DisplayName;
                        });
                        trigger.triggers.Add(enterEntry);

                        var exitEntry = new EventTrigger.Entry { eventID = EventTriggerType.PointerExit };
                        exitEntry.callback.AddListener(_ =>
                        {
                            cell.IsHovered = false;
                            if (HoveredName == cell.DisplayName)
                                HoveredName = null;
                        });
                        trigger.triggers.Add(exitEntry);
                    }
                }

                if (Container?.uiItem != null)
                {
                    var containerRt = Container.uiItem.GetComponent<RectTransform>();
                    if (containerRt != null)
                        LayoutRebuilder.ForceRebuildLayoutImmediate(containerRt);
                }
            }

            private static void ApplyCellIconTint(CategoryIconCell cell, RawImage rawImg)
            {
                if (rawImg == null)
                    return;

                Color target;
                if (cell.IsSelected())
                    target = cell.ActiveTint;
                else if (cell.IsHovered)
                    target = new Color(0.84f, 0.84f, 0.84f, 0.90f);
                else
                    target = new Color(0.50f, 0.50f, 0.50f, 0.55f);

                if (rawImg.color != target)
                    rawImg.color = target;
            }
        }

        private static CategoryPickerState BuildCategoryPicker(WeldOptions options)
        {
            var state = new CategoryPickerState { Options = options };
            PartCategorizer categorizer = PartCategorizer.Instance;
            var gridButtons = new List<DialogGUIBase>();

            var sinterTeal = new Color(0.16f, 0.85f, 0.80f, 1f);
            AddCategoryCell(
                state,
                gridButtons,
                displayName: "Sinterweld",
                fallbackText: "SW",
                iconTexture: EditorCategoryCatalog.GetSinterweldIconTexture(),
                activeTint: sinterTeal,
                isSelected: () => options.IncludeSinterweldTab,
                onToggle: val =>
                {
                    if (!val && CountSelectedTabs(options) <= 1)
                        return;
                    options.IncludeSinterweldTab = val;
                }
            );

            for (int i = 0; i < EditorCategoryCatalog.StockCategories.Length; i++)
            {
                StockCategoryEntry entry = EditorCategoryCatalog.StockCategories[i];
                if (!EditorCategoryCatalog.IsAvailableInEditor(categorizer, entry))
                    continue;

                PartCategories category = entry.Category;
                string fallback =
                    entry.ShortName.Length > 3 ? entry.ShortName.Substring(0, 3).ToUpperInvariant() : entry.ShortName;

                AddCategoryCell(
                    state,
                    gridButtons,
                    displayName: entry.DisplayName,
                    fallbackText: fallback,
                    iconTexture: EditorCategoryCatalog.GetStockIconTexture(categorizer, entry),
                    activeTint: Color.white,
                    isSelected: () => options.StockCategories.Contains(category),
                    onToggle: val =>
                    {
                        if (val)
                        {
                            options.StockCategories.Add(category);
                        }
                        else if (CountSelectedTabs(options) > 1)
                        {
                            options.StockCategories.Remove(category);
                        }
                    }
                );
            }

            var rowLayouts = new List<DialogGUIBase>();
            for (int start = 0; start < gridButtons.Count; start += CategoryPickerState.Columns)
            {
                int count = Mathf.Min(CategoryPickerState.Columns, gridButtons.Count - start);
                var rowItems = new DialogGUIBase[count];
                for (int c = 0; c < count; c++)
                    rowItems[c] = gridButtons[start + c];

                var row = new DialogGUIHorizontalLayout(
                    sw: true,
                    sh: false,
                    sp: CategoryPickerState.Spacing,
                    pad: new RectOffset(0, 0, 0, 0),
                    achr: TextAnchor.MiddleCenter,
                    list: rowItems
                );
                state.Rows.Add(row);
                rowLayouts.Add(row);
            }

            state.Container = new DialogGUIVerticalLayout(
                sw: true,
                sh: false,
                sp: CategoryPickerState.Spacing,
                pad: new RectOffset(
                    CategoryPickerState.Padding,
                    CategoryPickerState.Padding,
                    CategoryPickerState.Padding,
                    CategoryPickerState.Padding
                ),
                achr: TextAnchor.UpperCenter,
                list: rowLayouts.ToArray()
            );

            return state;
        }

        private static void AddCategoryCell(
            CategoryPickerState state,
            List<DialogGUIBase> gridButtons,
            string displayName,
            string fallbackText,
            Texture iconTexture,
            Color activeTint,
            Func<bool> isSelected,
            Callback<bool> onToggle
        )
        {
            string label = iconTexture != null ? "" : fallbackText;
            var btn = new DialogGUIToggleButton(
                isSelected,
                label,
                onToggle,
                CategoryPickerState.CellWidth,
                CategoryPickerState.CellHeight
            );

            DialogGUIImage img = null;
            if (iconTexture != null)
            {
                Color initialTint = isSelected() ? activeTint : new Color(0.50f, 0.50f, 0.50f, 0.55f);
                img = new DialogGUIImage(new Vector2(20f, 20f), Vector2.zero, initialTint, iconTexture);
                btn.children.Add(img);
            }

            state.Cells.Add(
                new CategoryIconCell
                {
                    DisplayName = displayName,
                    IsSelected = isSelected,
                    ActiveTint = activeTint,
                    Button = btn,
                    IconImage = img,
                }
            );
            gridButtons.Add(btn);
        }

        private static int CountSelectedTabs(WeldOptions options)
        {
            return (options.IncludeSinterweldTab ? 1 : 0) + options.StockCategories.Count;
        }

        private static string FormatSelectedTabs(WeldOptions options, int maxListed)
        {
            var names = new List<string>();
            if (options.IncludeSinterweldTab)
                names.Add("Sinterweld");

            for (int i = 0; i < EditorCategoryCatalog.StockCategories.Length; i++)
            {
                StockCategoryEntry entry = EditorCategoryCatalog.StockCategories[i];
                if (options.StockCategories.Contains(entry.Category))
                    names.Add(entry.ShortName);
            }

            if (names.Count == 0)
                return "Sinterweld";
            if (names.Count <= maxListed)
                return string.Join(", ", names);

            return string.Join(", ", names.GetRange(0, maxListed)) + $" +{names.Count - maxListed}";
        }

        private static DialogGUIToggle CreateModuleToggle(
            DetectedModuleInfo info,
            WeldOptions options
        )
        {
            PreservedModuleKind kind = info.Kind;
            return new DialogGUIToggle(
                () => options.PreservedModules.Contains(kind),
                info.CheckboxLabel,
                val =>
                {
                    if (val)
                        options.PreservedModules.Add(kind);
                    else
                        options.PreservedModules.Remove(kind);
                }
            );
        }

        private static string FormatNodeMode(AttachNodeMode mode)
        {
            switch (mode)
            {
                case AttachNodeMode.RootOnly:
                    return "Root Part Only";
                case AttachNodeMode.SurfaceOnly:
                    return "Surface Attach Only";
                default:
                    return "All External";
            }
        }

        private static string FormatColliderMode(ColliderMode mode)
        {
            switch (mode)
            {
                case ColliderMode.Simplified:
                    return "Simplified Boxes (Fast)";
                case ColliderMode.SingleBox:
                    return "Single Hull Box (Fastest)";
                default:
                    return "Exact (Original Shapes)";
            }
        }

        private static string SuggestTitle(Part rootPart)
        {
            string baseTitle = rootPart?.partInfo?.title;
            if (string.IsNullOrWhiteSpace(baseTitle))
                return "Welded Structure";
            return baseTitle.StartsWith("Welded ", StringComparison.OrdinalIgnoreCase)
                ? baseTitle
                : "Welded " + baseTitle;
        }

        private static void OnConfirm(Part rootPart, WeldOptions options)
        {
            SinterweldLog.BeginTrace($"Weld '{options?.Title}' root='{rootPart?.partInfo?.name ?? rootPart?.name}'");
            SinterweldLog.Trace("OnConfirm: ReleaseLock");
            ReleaseLock();
            SinterweldLog.Trace("OnConfirm: launching ExecuteWeldAsync");
            _ = ExecuteWeldAsync(rootPart, options);
            SinterweldLog.Trace("OnConfirm: ExecuteWeldAsync returned Task handle");
        }

        private static async Task ExecuteWeldAsync(Part rootPart, WeldOptions options)
        {
            SinterweldLog.Trace("ExecuteWeldAsync: PostScreenMessage welding");
            ScreenMessages.PostScreenMessage(
                $"Sinterweld: welding '{options.Title}'...",
                2.5f,
                ScreenMessageStyle.UPPER_CENTER
            );

            AvailablePart available;
            try
            {
                SinterweldLog.Trace("ExecuteWeldAsync: calling RuntimeWelder.WeldSubtreeAsync");
                available = await RuntimeWelder.WeldSubtreeAsync(rootPart, options);
                SinterweldLog.Trace($"ExecuteWeldAsync: WeldSubtreeAsync awaited ok ('{available?.name}')");

                SinterweldLog.Trace("ExecuteWeldAsync: EditorPartList.Refresh");
                EditorPartList.Instance?.Refresh();
            }
            catch (Exception ex)
            {
                SinterweldLog.Exception("Weld operation failed", ex);
                ScreenMessages.PostScreenMessage(
                    $"Sinterweld: weld failed — {ex.Message}",
                    6f,
                    ScreenMessageStyle.UPPER_CENTER
                );
                SinterweldLog.EndTrace();
                return;
            }

            SinterweldLog.Trace("ExecuteWeldAsync: PostScreenMessage welded");
            ScreenMessages.PostScreenMessage(
                $"Sinterweld: welded '{available.title}' — ready in {FormatSelectedTabs(options, maxListed: 3)}!",
                5f,
                ScreenMessageStyle.UPPER_CENTER
            );
            SinterweldLog.EndTrace();
        }

        private static void ReleaseLock()
        {
            InputLockManager.RemoveControlLock(LockId);
        }
    }
}
