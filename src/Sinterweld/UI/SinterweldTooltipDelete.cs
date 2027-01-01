using System.Collections.Generic;
using System.Linq;
using KSP.UI;
using KSP.UI.Screens;
using KSP.UI.Screens.Editor;
using UnityEngine;
using UnityEngine.UI;
using Sinterweld.Core;

namespace Sinterweld.UI
{
    internal static class SinterweldTooltipDelete
    {
        private const string ButtonChildName = "SinterweldDeleteButton";
        private const string LockId = "SinterweldDeleteConfirmLock";

        public static void HandleTooltipSpawned(ITooltipController controller, Tooltip tooltip)
        {
            if (!(controller is PartListTooltipController plc) || !(tooltip is PartListTooltip plt))
                return;

            Button button = GetOrCreateDeleteButton(plt);
            if (button == null)
                return;

            AvailablePart ap = KspInternals.GetTooltipPartInfo(plc);
            if (ap == null || !SinterweldRegistry.IsWelded(ap))
            {
                button.gameObject.SetActive(false);
                return;
            }

            button.gameObject.SetActive(true);
            button.onClick.RemoveAllListeners();
            button.onClick.AddListener(() => PromptDelete(ap));
        }

        private static Button GetOrCreateDeleteButton(PartListTooltip tooltip)
        {
            Transform titleRow = tooltip.textName?.transform?.parent;
            if (titleRow == null)
                return null;

            Transform existing = titleRow.Find(ButtonChildName);
            if (existing != null)
                return existing.GetComponent<Button>();

            Button template = EditorPartList.Instance?.subassemblyPrefab?.btnDelete;
            if (template == null)
                return null;

            GameObject clone = Object.Instantiate(template.gameObject, titleRow);
            clone.name = ButtonChildName;
            clone.SetActive(true);

            LayoutElement layout = clone.GetComponent<LayoutElement>() ?? clone.AddComponent<LayoutElement>();
            layout.ignoreLayout = true;

            if (clone.transform is RectTransform rt)
            {
                rt.anchorMin = new Vector2(1f, 0.5f);
                rt.anchorMax = new Vector2(1f, 0.5f);
                rt.pivot = new Vector2(1f, 0.5f);
                rt.anchoredPosition = new Vector2(-4f, 0f);
            }

            Button btn = clone.GetComponent<Button>();
            btn.onClick.RemoveAllListeners();
            return btn;
        }

        private static void PromptDelete(AvailablePart ap)
        {
            if (SinterweldRegistry.IsInCurrentEditorShip(ap))
            {
                ShowBlocked($"Cannot delete '{ap.title}': it is currently placed in this craft.");
                return;
            }

            List<string> vessels = SinterweldRegistry.VesselsUsing(ap).ToList();
            if (vessels.Count > 0)
            {
                ShowBlocked(FormatVesselUsage(ap.title, vessels));
                return;
            }

            InputLockManager.SetControlLock(ControlTypes.EDITOR_SOFT_LOCK, LockId);

            PopupDialog
                .SpawnPopupDialog(
                    new Vector2(0.5f, 0.5f),
                    new Vector2(0.5f, 0.5f),
                    new MultiOptionDialog(
                        "SinterweldConfirmDelete",
                        $"Permanently delete welded part '{ap.title}'?",
                        "Sinterweld — Delete Part",
                        HighLogic.UISkin,
                        new DialogGUIButton(
                            "Delete",
                            () =>
                            {
                                SinterweldRegistry.Delete(ap);
                                EditorPartList.Instance?.Refresh();
                                ReleaseLock();
                            },
                            dismissOnSelect: true
                        ),
                        new DialogGUIButton("Cancel", ReleaseLock, dismissOnSelect: true)
                    ),
                    persistAcrossScenes: false,
                    HighLogic.UISkin
                )
                .OnDismiss = ReleaseLock;
        }

        private static void ShowBlocked(string message)
        {
            InputLockManager.SetControlLock(ControlTypes.EDITOR_SOFT_LOCK, LockId);

            PopupDialog
                .SpawnPopupDialog(
                    new Vector2(0.5f, 0.5f),
                    new Vector2(0.5f, 0.5f),
                    new MultiOptionDialog(
                        "SinterweldDeleteBlocked",
                        message,
                        "Sinterweld — Cannot Delete",
                        HighLogic.UISkin,
                        new DialogGUIButton("OK", ReleaseLock, dismissOnSelect: true)
                    ),
                    persistAcrossScenes: false,
                    HighLogic.UISkin
                )
                .OnDismiss = ReleaseLock;
        }

        private static string FormatVesselUsage(string title, List<string> vessels)
        {
            const int maxShown = 5;
            string names = string.Join(", ", vessels.Take(maxShown).Select(v => $"'{v}'"));
            if (vessels.Count > maxShown)
                names += $", and {vessels.Count - maxShown} more";
            return $"Cannot delete '{title}': active vessel(s) use it ({names}).";
        }

        private static void ReleaseLock()
        {
            InputLockManager.RemoveControlLock(LockId);
        }
    }
}
