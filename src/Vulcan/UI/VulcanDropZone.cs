using KSP.UI;
using KSP.UI.Screens;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Vulcan.Core;

namespace Vulcan.UI
{
    internal class VulcanDropZone : MonoBehaviour
    {
        public const string ObjectName = "VulcanWeldDropZone";

        public static VulcanDropZone Create(Transform parent)
        {
            if (SubassemblyDropZone.Instance == null)
            {
                VulcanLog.Warn("SubassemblyDropZone.Instance is unavailable; cannot create Vulcan drop zone.");
                return null;
            }

            // Clone under an inactive parent so SubassemblyDropZone.Awake does not overwrite the stock singleton.
            var staging = new GameObject("VulcanDropZoneStaging");
            staging.SetActive(false);

            GameObject clone = Instantiate(
                SubassemblyDropZone.Instance.gameObject,
                staging.transform,
                worldPositionStays: false
            );
            clone.name = ObjectName;

            SubassemblyDropZone stockZone = clone.GetComponent<SubassemblyDropZone>();
            if (stockZone != null)
                DestroyImmediate(stockZone);

            PointerClickHandler pointerHandler = clone.GetComponent<PointerClickHandler>();
            if (pointerHandler != null)
                DestroyImmediate(pointerHandler);

            foreach (TextMeshProUGUI tmp in clone.GetComponentsInChildren<TextMeshProUGUI>(includeInactive: true))
                tmp.text = "VULCAN WELD ZONE";

            VulcanDropZone dz = clone.AddComponent<VulcanDropZone>();
            Button btn = clone.GetComponent<Button>();
            if (btn != null)
            {
                btn.onClick.RemoveAllListeners();
                btn.onClick.AddListener(dz.OnClick);
            }

            clone.transform.SetParent(parent, worldPositionStays: false);
            Destroy(staging);

            clone.SetActive(false);
            return dz;
        }

        public void Show()
        {
            if (this != null)
                gameObject.SetActive(true);
        }

        public void Hide()
        {
            if (this != null)
                gameObject.SetActive(false);
        }

        private void OnClick()
        {
            Part held = EditorLogic.SelectedPart;
            if (held == null)
            {
                ScreenMessages.PostScreenMessage(
                    "Vulcan: pick up a connected sub-assembly first, then click the Vulcan Weld Zone.",
                    4f,
                    ScreenMessageStyle.UPPER_CENTER
                );
                return;
            }

            if (!held.isAttachable)
            {
                ScreenMessages.PostScreenMessage(
                    "Vulcan: the held root part is not attachable and cannot be welded.",
                    4f,
                    ScreenMessageStyle.UPPER_CENTER
                );
                return;
            }

            VulcanWeldDialog.Show(held);
        }
    }
}
