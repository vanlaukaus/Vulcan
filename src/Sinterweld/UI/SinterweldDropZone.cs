using KSP.UI;
using KSP.UI.Screens;
using Sinterweld.Core;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Sinterweld.UI
{
    internal class SinterweldDropZone : MonoBehaviour
    {
        public const string ObjectName = "SinterweldDropZone";

        public static SinterweldDropZone Create(Transform parent)
        {
            if (SubassemblyDropZone.Instance == null)
            {
                SinterweldLog.Warn("SubassemblyDropZone.Instance is unavailable; cannot create Sinterweld drop zone.");
                return null;
            }

            // Clone under an inactive parent so SubassemblyDropZone.Awake does not overwrite the stock singleton.
            var staging = new GameObject("SinterweldDropZoneStaging");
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
                tmp.text = "WELD ZONE";

            SinterweldDropZone dz = clone.AddComponent<SinterweldDropZone>();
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
                    "Sinterweld: pick up a connected sub-assembly first, then click the Weld Zone.",
                    4f,
                    ScreenMessageStyle.UPPER_CENTER
                );
                return;
            }

            if (!held.isAttachable)
            {
                ScreenMessages.PostScreenMessage(
                    "Sinterweld: the held root part is not attachable and cannot be welded.",
                    4f,
                    ScreenMessageStyle.UPPER_CENTER
                );
                return;
            }

            SinterweldWeldDialog.Show(held);
        }
    }
}
