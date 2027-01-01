using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using Sinterweld.Core;

namespace Sinterweld.Rebuild
{
    public struct LitColorPair : IEquatable<LitColorPair>
    {
        public Color OnColor;
        public Color OffColor;

        public bool Equals(LitColorPair other)
        {
            return ColorsEqual(OnColor, other.OnColor) && ColorsEqual(OffColor, other.OffColor);
        }

        public override bool Equals(object obj) => obj is LitColorPair other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int h = Quantize(OnColor);
                h = (h * 397) ^ Quantize(OffColor);
                return h;
            }
        }

        private static bool ColorsEqual(Color a, Color b)
        {
            return Mathf.Abs(a.r - b.r) <= 1e-3f
                && Mathf.Abs(a.g - b.g) <= 1e-3f
                && Mathf.Abs(a.b - b.b) <= 1e-3f
                && Mathf.Abs(a.a - b.a) <= 1e-3f;
        }

        private static int Quantize(Color c)
        {
            unchecked
            {
                int r = Mathf.RoundToInt(c.r * 255f);
                int g = Mathf.RoundToInt(c.g * 255f);
                int b = Mathf.RoundToInt(c.b * 255f);
                int a = Mathf.RoundToInt(c.a * 255f);
                return (r << 24) ^ (g << 16) ^ (b << 8) ^ a;
            }
        }
    }

    internal struct LitRendererBinding
    {
        public string IndexPath;
        public Color OnColor;
        public Color OffColor;
    }

    public class ModuleSinterweldLights : PartModule, IModuleInfo
    {
        private const float FadeRate = 2.5f;
        private static readonly int EmissiveColorId = Shader.PropertyToID("_EmissiveColor");

        [KSPField(isPersistant = true)]
        public bool lightsOn = false;

        private struct LitSlotTarget
        {
            public Renderer Renderer;
            public int SlotIndex;
            public Material PrefabMaterial;
            public LitColorPair Colors;
        }

        private readonly List<LitSlotTarget> _targets = new List<LitSlotTarget>();
        private readonly List<Material> _ownedMaterials = new List<Material>();
        private float _blend;

        public override void OnStart(StartState state)
        {
            base.OnStart(state);

            _blend = lightsOn ? 1f : 0f;
            UpdateEventName();

            // Wait for OnStartFinished so MaterialColorUpdater has cloned Renderer.materials.
            enabled = false;
        }

        public override void OnStartFinished(StartState state)
        {
            base.OnStartFinished(state);

            _blend = lightsOn ? 1f : 0f;
            ResolveTargets();
            ApplyCurrentBlend();
            UpdateEventName();

            enabled = false;
        }

        protected virtual void OnDestroy()
        {
            DestroyOwnedMaterials();
        }

        [KSPEvent(
            guiActive = true,
            guiActiveEditor = true,
            guiActiveUnfocused = true,
            unfocusedRange = 10f,
            guiName = "Lights On"
        )]
        public void ToggleLightsEvent()
        {
            bool nextState = !lightsOn;
            SetLights(nextState);

            if (HighLogic.LoadedSceneIsEditor && part?.symmetryCounterparts != null)
            {
                for (int i = 0; i < part.symmetryCounterparts.Count; i++)
                {
                    Part sym = part.symmetryCounterparts[i];
                    ModuleSinterweldLights symLights = sym?.FindModuleImplementing<ModuleSinterweldLights>();
                    if (symLights != null && symLights != this)
                        symLights.SetLights(nextState);
                }
            }
        }

        [KSPAction("Toggle Cabin Lights", KSPActionGroup.Light)]
        public void ToggleLightsAction(KSPActionParam param)
        {
            if (param.type == KSPActionType.Activate)
                SetLights(true);
            else if (param.type == KSPActionType.Deactivate)
                SetLights(false);
            else
                SetLights(!lightsOn);
        }

        public void SetLights(bool on)
        {
            if (_targets.Count == 0)
                ResolveTargets();

            if (lightsOn == on && Mathf.Approximately(_blend, on ? 1f : 0f))
                return;

            lightsOn = on;
            UpdateEventName();

            if (HighLogic.LoadedSceneIsEditor)
            {
                _blend = lightsOn ? 1f : 0f;
                ApplyCurrentBlend();
                enabled = false;
            }
            else
            {
                enabled = true;
            }
        }

        private void Update()
        {
            float target = lightsOn ? 1f : 0f;
            _blend = Mathf.MoveTowards(_blend, target, FadeRate * Time.deltaTime);
            ApplyCurrentBlend();

            if (Mathf.Approximately(_blend, target))
                enabled = false;
        }

        private void ResolveTargets()
        {
            _targets.Clear();

            Part prefab = part?.partInfo?.partPrefab;
            ModuleSinterweld prefabWeld = prefab?.FindModuleImplementing<ModuleSinterweld>();
            List<LitRendererBinding> bindings = prefabWeld?.BuiltLitBindings;
            Transform modelRoot = part?.transform?.Find("model");
            Transform prefabModelRoot = prefab?.transform?.Find("model");

            if (bindings == null || bindings.Count == 0 || modelRoot == null)
            {
                SinterweldLog.Warn(
                    $"ModuleSinterweldLights on '{part?.partInfo?.name ?? part?.name}': no lit bindings found "
                        + $"(prefab={prefab != null}, bindings={bindings?.Count ?? -1}, model={modelRoot != null})."
                );
                return;
            }

            int missedPaths = 0;

            for (int i = 0; i < bindings.Count; i++)
            {
                LitRendererBinding b = bindings[i];
                Transform t = ResolveIndexPath(modelRoot, b.IndexPath);
                Renderer rend = t?.GetComponent<Renderer>();
                if (rend == null)
                {
                    missedPaths++;
                    continue;
                }

                Material[] mats = rend.sharedMaterials;
                if (mats == null || mats.Length == 0)
                    continue;

                Renderer prefabRend =
                    prefabModelRoot != null
                        ? ResolveIndexPath(prefabModelRoot, b.IndexPath)?.GetComponent<Renderer>()
                        : null;
                Material[] prefabMats = prefabRend?.sharedMaterials;

                var colorPair = new LitColorPair { OnColor = b.OnColor, OffColor = b.OffColor };

                for (int slot = 0; slot < mats.Length; slot++)
                {
                    Material liveMat = mats[slot];
                    if (liveMat == null || !liveMat.HasProperty(EmissiveColorId))
                        continue;

                    Material prefabMat =
                        prefabMats != null && slot < prefabMats.Length ? prefabMats[slot] : null;

                    _targets.Add(
                        new LitSlotTarget
                        {
                            Renderer = rend,
                            SlotIndex = slot,
                            PrefabMaterial = prefabMat,
                            Colors = colorPair,
                        }
                    );
                }
            }

            if (missedPaths > 0 || _targets.Count == 0)
            {
                SinterweldLog.Warn(
                    $"ModuleSinterweldLights on '{part?.partInfo?.name ?? part?.name}': bound {_targets.Count} slot(s), missed {missedPaths}/{bindings.Count} path(s)."
                );
            }
            else
            {
                SinterweldLog.Info(
                    $"ModuleSinterweldLights on '{part?.partInfo?.name ?? part?.name}': bound {_targets.Count} lit material slot(s) from {bindings.Count} binding(s)."
                );
            }
        }

        private void ApplyCurrentBlend()
        {
            if (_targets.Count == 0)
                return;

            var assignedColors = new Dictionary<Material, LitColorPair>();

            for (int i = 0; i < _targets.Count; i++)
            {
                LitSlotTarget target = _targets[i];
                if (target.Renderer == null)
                    continue;

                Material[] mats = target.Renderer.sharedMaterials;
                if (mats == null || target.SlotIndex < 0 || target.SlotIndex >= mats.Length)
                    continue;

                Material mat = mats[target.SlotIndex];
                if (mat == null || !mat.HasProperty(EmissiveColorId))
                    continue;

                // Clone on demand to avoid mutating prefab materials or slots with different light curves.
                bool sharedWithPrefab =
                    target.PrefabMaterial != null && ReferenceEquals(mat, target.PrefabMaterial);
                bool colorConflict =
                    assignedColors.TryGetValue(mat, out LitColorPair prevColors)
                    && !prevColors.Equals(target.Colors);

                if (sharedWithPrefab || colorConflict)
                {
                    mat = new Material(mat);
                    _ownedMaterials.Add(mat);
                    mats[target.SlotIndex] = mat;
                    target.Renderer.sharedMaterials = mats;
                }

                assignedColors[mat] = target.Colors;
                mat.SetColor(
                    EmissiveColorId,
                    Color.Lerp(target.Colors.OffColor, target.Colors.OnColor, _blend)
                );
            }
        }

        private void DestroyOwnedMaterials()
        {
            for (int i = 0; i < _ownedMaterials.Count; i++)
            {
                if (_ownedMaterials[i] != null)
                    Destroy(_ownedMaterials[i]);
            }
            _ownedMaterials.Clear();
        }

        private void UpdateEventName()
        {
            BaseEvent evt = Events[nameof(ToggleLightsEvent)];
            if (evt != null)
                evt.guiName = lightsOn ? "Lights Off" : "Lights On";
        }

        private static Transform ResolveIndexPath(Transform root, string path)
        {
            if (string.IsNullOrEmpty(path))
                return root;

            Transform cur = root;
            string[] segments = path.Split('/');
            for (int i = 0; i < segments.Length; i++)
            {
                if (
                    !int.TryParse(
                        segments[i],
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out int idx
                    )
                )
                    return null;

                if (idx < 0 || idx >= cur.childCount)
                    return null;

                cur = cur.GetChild(idx);
            }
            return cur;
        }

        string IModuleInfo.GetModuleTitle() => "Sinterweld Cabin Lights";

        string IModuleInfo.GetInfo() => "Toggles all welded cabin window lights uniformly (Light action group).";

        Callback<Rect> IModuleInfo.GetDrawModulePanelCallback() => null;

        string IModuleInfo.GetPrimaryField() => null;
    }
}
