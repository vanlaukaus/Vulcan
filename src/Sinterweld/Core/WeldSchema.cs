using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.Rendering;

namespace Sinterweld.Core
{
    public enum AttachNodeMode
    {
        AllExternal = 0,
        RootOnly = 1,
        SurfaceOnly = 2,
    }

    public enum ColliderMode
    {
        Exact = 0,
        Simplified = 1,
        SingleBox = 2,
    }

    public enum PreservedModuleKind
    {
        LiftingSurface,
        ResourceIntake,
        ReactionWheel,
        Command,
        Sas,
        DataTransmitter,
        Generator,
        ActiveRadiator,
        InventoryPart,
        MechJeb,
        Kos,
    }

    public sealed class WeldOptions
    {
        public string Title = "Sinterweld Part";
        public string Description = "";
        public bool CombineMeshes = true;
        public bool EnableTweakScale = true;
        public bool EnableCabinLights = true;
        public bool KeepResources = false;
        public bool CenterOriginOnCoM = false;
        public AttachNodeMode NodeMode = AttachNodeMode.AllExternal;
        public ColliderMode ColliderMode = ColliderMode.Exact;
        public HashSet<PreservedModuleKind> PreservedModules = new HashSet<PreservedModuleKind>();
        public bool IncludeSinterweldTab = true;
        public HashSet<PartCategories> StockCategories = new HashSet<PartCategories>();
    }

    public sealed class WeldSourceDef
    {
        public string PartName;
        public Vector3 Position = Vector3.zero;
        public Quaternion Rotation = Quaternion.identity;
        public Vector3 Scale = Vector3.one;

        public Vector3 ModelPosition = Vector3.zero;
        public Quaternion ModelRotation = Quaternion.identity;
        public Vector3 ModelScale = Vector3.one;

        public List<string> HiddenPaths = new List<string>();
        public List<string> ShownPaths = new List<string>();
        public List<string> DisabledRendererPaths = new List<string>();
        public List<string> EnabledRendererPaths = new List<string>();
        public List<string> DisabledColliderPaths = new List<string>();
        public List<string> EnabledColliderPaths = new List<string>();
        public List<TransformOverrideDef> TransformOverrides = new List<TransformOverrideDef>();
        public List<BlendShapeOverrideDef> BlendShapeOverrides = new List<BlendShapeOverrideDef>();
        public List<ShadowOverrideDef> ShadowOverrides = new List<ShadowOverrideDef>();
        public List<MaterialOverrideDef> MaterialOverrides = new List<MaterialOverrideDef>();
        public List<LitRendererDef> LitRenderers = new List<LitRendererDef>();

        public void Save(ConfigNode node)
        {
            node.AddValue("partName", PartName ?? "");
            node.AddValue("position", ConfigFormat.Vec3(Position));
            node.AddValue("rotation", ConfigFormat.Quat(Rotation));
            if ((Scale - Vector3.one).sqrMagnitude > 1e-8f)
                node.AddValue("scale", ConfigFormat.Vec3(Scale));
            if (ModelPosition.sqrMagnitude > 1e-8f)
                node.AddValue("modelPosition", ConfigFormat.Vec3(ModelPosition));
            if (Mathf.Abs(Quaternion.Dot(ModelRotation, Quaternion.identity)) < 0.999999f)
                node.AddValue("modelRotation", ConfigFormat.Quat(ModelRotation));
            if ((ModelScale - Vector3.one).sqrMagnitude > 1e-8f)
                node.AddValue("modelScale", ConfigFormat.Vec3(ModelScale));

            foreach (string path in HiddenPaths)
                node.AddValue("hiddenPath", path);
            foreach (string path in ShownPaths)
                node.AddValue("shownPath", path);
            foreach (string path in DisabledRendererPaths)
                node.AddValue("disabledRendererPath", path);
            foreach (string path in EnabledRendererPaths)
                node.AddValue("enabledRendererPath", path);
            foreach (string path in DisabledColliderPaths)
                node.AddValue("disabledColliderPath", path);
            foreach (string path in EnabledColliderPaths)
                node.AddValue("enabledColliderPath", path);

            foreach (TransformOverrideDef xform in TransformOverrides)
                xform.Save(node.AddNode("XFORM"));
            foreach (BlendShapeOverrideDef blend in BlendShapeOverrides)
                blend.Save(node.AddNode("BLEND"));
            foreach (ShadowOverrideDef shadow in ShadowOverrides)
                shadow.Save(node.AddNode("SHADOW"));
            foreach (MaterialOverrideDef mat in MaterialOverrides)
                mat.Save(node.AddNode("MAT"));
            foreach (LitRendererDef lit in LitRenderers)
                lit.Save(node.AddNode("LIT"));
        }

        public static WeldSourceDef Load(ConfigNode node)
        {
            var def = new WeldSourceDef { PartName = node.GetValue("partName") ?? "" };

            if (ConfigFormat.TryParseVec3(node.GetValue("position"), out Vector3 pos))
                def.Position = pos;
            if (ConfigFormat.TryParseQuat(node.GetValue("rotation"), out Quaternion rot))
                def.Rotation = rot;
            if (ConfigFormat.TryParseVec3(node.GetValue("scale"), out Vector3 scale))
                def.Scale = scale;

            if (ConfigFormat.TryParseVec3(node.GetValue("modelPosition"), out Vector3 mPos))
                def.ModelPosition = mPos;
            if (ConfigFormat.TryParseQuat(node.GetValue("modelRotation"), out Quaternion mRot))
                def.ModelRotation = mRot;
            if (ConfigFormat.TryParseVec3(node.GetValue("modelScale"), out Vector3 mScale))
                def.ModelScale = mScale;

            foreach (string p in node.GetValues("hiddenPath"))
                def.HiddenPaths.Add(p);
            foreach (string p in node.GetValues("shownPath"))
                def.ShownPaths.Add(p);
            foreach (string p in node.GetValues("disabledRendererPath"))
                def.DisabledRendererPaths.Add(p);
            foreach (string p in node.GetValues("enabledRendererPath"))
                def.EnabledRendererPaths.Add(p);
            foreach (string p in node.GetValues("disabledColliderPath"))
                def.DisabledColliderPaths.Add(p);
            foreach (string p in node.GetValues("enabledColliderPath"))
                def.EnabledColliderPaths.Add(p);

            foreach (ConfigNode xn in node.GetNodes("XFORM"))
                def.TransformOverrides.Add(TransformOverrideDef.Load(xn));
            foreach (ConfigNode bn in node.GetNodes("BLEND"))
                def.BlendShapeOverrides.Add(BlendShapeOverrideDef.Load(bn));
            foreach (ConfigNode shn in node.GetNodes("SHADOW"))
                def.ShadowOverrides.Add(ShadowOverrideDef.Load(shn));
            foreach (ConfigNode mn in node.GetNodes("MAT"))
                def.MaterialOverrides.Add(MaterialOverrideDef.Load(mn));
            foreach (ConfigNode ln in node.GetNodes("LIT"))
                def.LitRenderers.Add(LitRendererDef.Load(ln));

            return def;
        }
    }

    public sealed class IntakeTransformDef
    {
        public string Name;
        public Vector3 Position = Vector3.zero;
        public Vector3 Forward = Vector3.up;

        public void Save(ConfigNode node)
        {
            node.AddValue("name", Name ?? "");
            node.AddValue("position", ConfigFormat.Vec3(Position));
            node.AddValue("forward", ConfigFormat.Vec3(Forward));
        }

        public static IntakeTransformDef Load(ConfigNode node)
        {
            var def = new IntakeTransformDef { Name = node.GetValue("name") ?? "" };
            if (ConfigFormat.TryParseVec3(node.GetValue("position"), out Vector3 pos))
                def.Position = pos;
            if (ConfigFormat.TryParseVec3(node.GetValue("forward"), out Vector3 fwd) && fwd.sqrMagnitude > 1e-8f)
                def.Forward = fwd.normalized;
            return def;
        }
    }

    public sealed class LiftTransformDef
    {
        public string Name;
        public Vector3 Position = Vector3.zero;
        public Vector3 Normal = Vector3.forward;

        public void Save(ConfigNode node)
        {
            node.AddValue("name", Name ?? "");
            if (Position.sqrMagnitude > 1e-8f)
                node.AddValue("position", ConfigFormat.Vec3(Position));
            node.AddValue("normal", ConfigFormat.Vec3(Normal));
        }

        public static LiftTransformDef Load(ConfigNode node)
        {
            var def = new LiftTransformDef { Name = node.GetValue("name") ?? "" };
            if (ConfigFormat.TryParseVec3(node.GetValue("position"), out Vector3 pos))
                def.Position = pos;
            if (ConfigFormat.TryParseVec3(node.GetValue("normal"), out Vector3 norm) && norm.sqrMagnitude > 1e-8f)
                def.Normal = norm.normalized;
            return def;
        }
    }

    public sealed class LitRendererDef
    {
        public string Path;
        public Color OnColor = new Color(1f, 0.95f, 0.84f, 1f);
        public Color OffColor = new Color(0f, 0f, 0f, 1f);

        public void Save(ConfigNode node)
        {
            node.AddValue("path", Path ?? "");
            node.AddValue("onColor", ConfigFormat.Color(OnColor));
            node.AddValue("offColor", ConfigFormat.Color(OffColor));
        }

        public static LitRendererDef Load(ConfigNode node)
        {
            var def = new LitRendererDef { Path = node.GetValue("path") ?? "" };
            if (ConfigFormat.TryParseColor(node.GetValue("onColor"), out Color onC))
                def.OnColor = onC;
            if (ConfigFormat.TryParseColor(node.GetValue("offColor"), out Color offC))
                def.OffColor = offC;
            return def;
        }
    }

    public sealed class ProceduralSourceDef
    {
        public string PartName;
        public Vector3 Position = Vector3.zero;
        public Quaternion Rotation = Quaternion.identity;
        public Vector3 Scale = Vector3.one;

        public List<ProceduralRendererDef> Renderers = new List<ProceduralRendererDef>();
        public List<ProceduralColliderDef> Colliders = new List<ProceduralColliderDef>();

        public void Save(ConfigNode node)
        {
            node.AddValue("partName", PartName ?? "");
            node.AddValue("position", ConfigFormat.Vec3(Position));
            node.AddValue("rotation", ConfigFormat.Quat(Rotation));
            node.AddValue("scale", ConfigFormat.Vec3(Scale));

            foreach (ProceduralRendererDef r in Renderers)
                r.Save(node.AddNode("PROC_RENDERER"));
            foreach (ProceduralColliderDef c in Colliders)
                c.Save(node.AddNode("PROC_COLLIDER"));
        }

        public static ProceduralSourceDef Load(ConfigNode node)
        {
            var def = new ProceduralSourceDef { PartName = node.GetValue("partName") ?? "" };
            if (ConfigFormat.TryParseVec3(node.GetValue("position"), out Vector3 pos))
                def.Position = pos;
            if (ConfigFormat.TryParseQuat(node.GetValue("rotation"), out Quaternion rot))
                def.Rotation = rot;
            if (ConfigFormat.TryParseVec3(node.GetValue("scale"), out Vector3 scale))
                def.Scale = scale;

            foreach (ConfigNode rn in node.GetNodes("PROC_RENDERER"))
                def.Renderers.Add(ProceduralRendererDef.Load(rn));
            foreach (ConfigNode cn in node.GetNodes("PROC_COLLIDER"))
                def.Colliders.Add(ProceduralColliderDef.Load(cn));

            return def;
        }
    }

    public sealed class DecalSourceDef
    {
        public string PartName;
        public int MeshIndex = -1;
        public Vector3 LocalPosition = Vector3.zero;
        public Quaternion LocalRotation = Quaternion.identity;
        public Vector3 LocalScale = Vector3.one;
        public int Layer;
        public int RenderQueue = 2450;
        public Matrix4x4 ProjectionMatrix = Matrix4x4.identity;
        public Vector4 DecalNormal = new Vector4(0f, 0f, -1f, 0f);
        public Vector4 DecalTangent = new Vector4(1f, 0f, 0f, 0f);
        public MaterialOverrideDef Material;

        public void Save(ConfigNode node)
        {
            var inv = CultureInfo.InvariantCulture;
            node.AddValue("partName", PartName ?? "");
            node.AddValue("meshIndex", MeshIndex.ToString(inv));
            node.AddValue("position", ConfigFormat.Vec3(LocalPosition));
            node.AddValue("rotation", ConfigFormat.Quat(LocalRotation));
            node.AddValue("scale", ConfigFormat.Vec3(LocalScale));
            node.AddValue("layer", Layer.ToString(inv));
            node.AddValue("renderQueue", RenderQueue.ToString(inv));
            node.AddValue("projectionMatrix", ConfigFormat.Matrix4x4(ProjectionMatrix));
            node.AddValue("decalNormal", ConfigFormat.Vec4(DecalNormal));
            node.AddValue("decalTangent", ConfigFormat.Vec4(DecalTangent));
            if (Material != null)
                Material.Save(node.AddNode("FULL_MAT"));
        }

        public static DecalSourceDef Load(ConfigNode node)
        {
            var inv = CultureInfo.InvariantCulture;
            var def = new DecalSourceDef { PartName = node.GetValue("partName") ?? "" };
            if (int.TryParse(node.GetValue("meshIndex"), NumberStyles.Integer, inv, out int idx))
                def.MeshIndex = idx;
            if (ConfigFormat.TryParseVec3(node.GetValue("position"), out Vector3 pos))
                def.LocalPosition = pos;
            if (ConfigFormat.TryParseQuat(node.GetValue("rotation"), out Quaternion rot))
                def.LocalRotation = rot;
            if (ConfigFormat.TryParseVec3(node.GetValue("scale"), out Vector3 sc))
                def.LocalScale = sc;
            if (int.TryParse(node.GetValue("layer"), NumberStyles.Integer, inv, out int layer))
                def.Layer = layer;
            if (int.TryParse(node.GetValue("renderQueue"), NumberStyles.Integer, inv, out int rq))
                def.RenderQueue = rq;
            if (ConfigFormat.TryParseMatrix4x4(node.GetValue("projectionMatrix"), out Matrix4x4 pm))
                def.ProjectionMatrix = pm;
            if (ConfigFormat.TryParseVec4(node.GetValue("decalNormal"), out Vector4 dn))
                def.DecalNormal = dn;
            if (ConfigFormat.TryParseVec4(node.GetValue("decalTangent"), out Vector4 dt))
                def.DecalTangent = dt;

            ConfigNode matNode = node.GetNode("FULL_MAT");
            if (matNode != null)
                def.Material = MaterialOverrideDef.Load(matNode);

            return def;
        }
    }

    public sealed class ProceduralRendererDef
    {
        public int MeshIndex;
        public Vector3 LocalPosition = Vector3.zero;
        public Quaternion LocalRotation = Quaternion.identity;
        public Vector3 LocalScale = Vector3.one;
        public int Layer;
        public ShadowCastingMode ShadowMode = ShadowCastingMode.On;
        public bool ReceiveShadows = true;
        public List<MaterialOverrideDef> Materials = new List<MaterialOverrideDef>();

        public void Save(ConfigNode node)
        {
            var inv = CultureInfo.InvariantCulture;
            node.AddValue("meshIndex", MeshIndex.ToString(inv));
            node.AddValue("position", ConfigFormat.Vec3(LocalPosition));
            node.AddValue("rotation", ConfigFormat.Quat(LocalRotation));
            node.AddValue("scale", ConfigFormat.Vec3(LocalScale));
            node.AddValue("layer", Layer.ToString(inv));
            node.AddValue("shadowMode", ((int)ShadowMode).ToString(inv));
            node.AddValue("receiveShadows", ReceiveShadows ? "True" : "False");

            foreach (MaterialOverrideDef mat in Materials)
                mat.Save(node.AddNode("FULL_MAT"));
        }

        public static ProceduralRendererDef Load(ConfigNode node)
        {
            var inv = CultureInfo.InvariantCulture;
            var def = new ProceduralRendererDef();
            if (int.TryParse(node.GetValue("meshIndex"), NumberStyles.Integer, inv, out int idx))
                def.MeshIndex = idx;
            if (ConfigFormat.TryParseVec3(node.GetValue("position"), out Vector3 pos))
                def.LocalPosition = pos;
            if (ConfigFormat.TryParseQuat(node.GetValue("rotation"), out Quaternion rot))
                def.LocalRotation = rot;
            if (ConfigFormat.TryParseVec3(node.GetValue("scale"), out Vector3 sc))
                def.LocalScale = sc;
            if (int.TryParse(node.GetValue("layer"), NumberStyles.Integer, inv, out int layer))
                def.Layer = layer;
            if (int.TryParse(node.GetValue("shadowMode"), NumberStyles.Integer, inv, out int sm))
                def.ShadowMode = (ShadowCastingMode)sm;
            if (bool.TryParse(node.GetValue("receiveShadows"), out bool rs))
                def.ReceiveShadows = rs;

            foreach (ConfigNode mn in node.GetNodes("FULL_MAT"))
                def.Materials.Add(MaterialOverrideDef.Load(mn));

            return def;
        }
    }

    public sealed class ProceduralColliderDef
    {
        public string Kind = "Mesh"; // Mesh, Box, Sphere, Capsule
        public int MeshIndex = -1;
        public Vector3 LocalPosition = Vector3.zero;
        public Quaternion LocalRotation = Quaternion.identity;
        public Vector3 LocalScale = Vector3.one;
        public Vector3 Center = Vector3.zero;
        public Vector3 Size = Vector3.one;
        public float Radius = 0.5f;
        public float Height = 1f;
        public int Direction = 1;

        public void Save(ConfigNode node)
        {
            var inv = CultureInfo.InvariantCulture;
            node.AddValue("kind", Kind);
            node.AddValue("position", ConfigFormat.Vec3(LocalPosition));
            node.AddValue("rotation", ConfigFormat.Quat(LocalRotation));
            node.AddValue("scale", ConfigFormat.Vec3(LocalScale));

            if (Kind == "Mesh")
            {
                node.AddValue("meshIndex", MeshIndex.ToString(inv));
            }
            else if (Kind == "Box")
            {
                node.AddValue("center", ConfigFormat.Vec3(Center));
                node.AddValue("size", ConfigFormat.Vec3(Size));
            }
            else if (Kind == "Sphere")
            {
                node.AddValue("center", ConfigFormat.Vec3(Center));
                node.AddValue("radius", ConfigFormat.Float(Radius));
            }
            else if (Kind == "Capsule")
            {
                node.AddValue("center", ConfigFormat.Vec3(Center));
                node.AddValue("radius", ConfigFormat.Float(Radius));
                node.AddValue("height", ConfigFormat.Float(Height));
                node.AddValue("direction", Direction.ToString(inv));
            }
        }

        public static ProceduralColliderDef Load(ConfigNode node)
        {
            var inv = CultureInfo.InvariantCulture;
            var def = new ProceduralColliderDef { Kind = node.GetValue("kind") ?? "Mesh" };
            if (ConfigFormat.TryParseVec3(node.GetValue("position"), out Vector3 pos))
                def.LocalPosition = pos;
            if (ConfigFormat.TryParseQuat(node.GetValue("rotation"), out Quaternion rot))
                def.LocalRotation = rot;
            if (ConfigFormat.TryParseVec3(node.GetValue("scale"), out Vector3 sc))
                def.LocalScale = sc;
            if (int.TryParse(node.GetValue("meshIndex"), NumberStyles.Integer, inv, out int idx))
                def.MeshIndex = idx;
            if (ConfigFormat.TryParseVec3(node.GetValue("center"), out Vector3 c))
                def.Center = c;
            if (ConfigFormat.TryParseVec3(node.GetValue("size"), out Vector3 sz))
                def.Size = sz;
            if (ConfigFormat.TryParseFloat(node.GetValue("radius"), out float r))
                def.Radius = r;
            if (ConfigFormat.TryParseFloat(node.GetValue("height"), out float h))
                def.Height = h;
            if (int.TryParse(node.GetValue("direction"), NumberStyles.Integer, inv, out int d))
                def.Direction = d;
            return def;
        }
    }

    public sealed class TransformOverrideDef
    {
        public string Path;
        public bool HasPosition;
        public Vector3 Position;
        public bool HasRotation;
        public Quaternion Rotation;
        public bool HasScale;
        public Vector3 Scale;

        public void Save(ConfigNode node)
        {
            node.AddValue("path", Path ?? "");
            if (HasPosition)
                node.AddValue("position", ConfigFormat.Vec3(Position));
            if (HasRotation)
                node.AddValue("rotation", ConfigFormat.Quat(Rotation));
            if (HasScale)
                node.AddValue("scale", ConfigFormat.Vec3(Scale));
        }

        public static TransformOverrideDef Load(ConfigNode node)
        {
            var def = new TransformOverrideDef { Path = node.GetValue("path") ?? "" };
            if (ConfigFormat.TryParseVec3(node.GetValue("position"), out Vector3 pos))
            {
                def.HasPosition = true;
                def.Position = pos;
            }
            if (ConfigFormat.TryParseQuat(node.GetValue("rotation"), out Quaternion rot))
            {
                def.HasRotation = true;
                def.Rotation = rot;
            }
            if (ConfigFormat.TryParseVec3(node.GetValue("scale"), out Vector3 scale))
            {
                def.HasScale = true;
                def.Scale = scale;
            }
            return def;
        }
    }

    public sealed class BlendShapeOverrideDef
    {
        public string Path;
        public List<KeyValuePair<int, float>> Weights = new List<KeyValuePair<int, float>>();

        public void Save(ConfigNode node)
        {
            node.AddValue("path", Path ?? "");
            var inv = CultureInfo.InvariantCulture;
            for (int i = 0; i < Weights.Count; i++)
            {
                node.AddValue(
                    "w",
                    string.Format(inv, "{0}:{1}", Weights[i].Key, ConfigFormat.Float(Weights[i].Value))
                );
            }
        }

        public static BlendShapeOverrideDef Load(ConfigNode node)
        {
            var inv = CultureInfo.InvariantCulture;
            var def = new BlendShapeOverrideDef { Path = node.GetValue("path") ?? "" };
            foreach (string raw in node.GetValues("w"))
            {
                if (string.IsNullOrEmpty(raw))
                    continue;
                int colon = raw.IndexOf(':');
                if (colon <= 0 || colon >= raw.Length - 1)
                    continue;
                if (
                    int.TryParse(raw.Substring(0, colon), NumberStyles.Integer, inv, out int idx)
                    && idx >= 0
                    && ConfigFormat.TryParseFloat(raw.Substring(colon + 1), out float weight)
                )
                {
                    def.Weights.Add(new KeyValuePair<int, float>(idx, weight));
                }
            }
            return def;
        }
    }

    public sealed class ShadowOverrideDef
    {
        public string Path;
        public ShadowCastingMode ShadowMode = ShadowCastingMode.On;
        public bool ReceiveShadows = true;

        public void Save(ConfigNode node)
        {
            var inv = CultureInfo.InvariantCulture;
            node.AddValue("path", Path ?? "");
            node.AddValue("shadowMode", ((int)ShadowMode).ToString(inv));
            node.AddValue("receiveShadows", ReceiveShadows ? "True" : "False");
        }

        public static ShadowOverrideDef Load(ConfigNode node)
        {
            var inv = CultureInfo.InvariantCulture;
            var def = new ShadowOverrideDef { Path = node.GetValue("path") ?? "" };
            if (int.TryParse(node.GetValue("shadowMode"), NumberStyles.Integer, inv, out int sm))
                def.ShadowMode = (ShadowCastingMode)sm;
            if (bool.TryParse(node.GetValue("receiveShadows"), out bool rs))
                def.ReceiveShadows = rs;
            return def;
        }
    }

    public sealed class MaterialOverrideDef
    {
        public string Path;
        public int SlotIndex;
        public string ShaderName;
        public int RenderQueue = -1;
        public bool KeywordsChanged;
        public List<string> Keywords = new List<string>();
        public List<TextureOverrideDef> Textures = new List<TextureOverrideDef>();
        public List<FloatOverrideDef> Floats = new List<FloatOverrideDef>();
        public List<ColorOverrideDef> Colors = new List<ColorOverrideDef>();
        public List<VectorOverrideDef> Vectors = new List<VectorOverrideDef>();

        public bool IsEmpty =>
            string.IsNullOrEmpty(ShaderName)
            && RenderQueue < 0
            && !KeywordsChanged
            && Textures.Count == 0
            && Floats.Count == 0
            && Colors.Count == 0
            && Vectors.Count == 0;

        public void Save(ConfigNode node)
        {
            if (!string.IsNullOrEmpty(Path))
                node.AddValue("path", Path);
            node.AddValue("slot", SlotIndex.ToString(CultureInfo.InvariantCulture));
            if (!string.IsNullOrEmpty(ShaderName))
                node.AddValue("shader", ShaderName);
            if (RenderQueue >= 0)
                node.AddValue("renderQueue", RenderQueue.ToString(CultureInfo.InvariantCulture));
            if (KeywordsChanged)
            {
                node.AddValue("keywordsChanged", "True");
                foreach (string kw in Keywords)
                    node.AddValue("kw", kw);
            }
            foreach (TextureOverrideDef t in Textures)
                t.Save(node.AddNode("TEX"));
            foreach (FloatOverrideDef f in Floats)
                f.Save(node.AddNode("FLOAT"));
            foreach (ColorOverrideDef c in Colors)
                c.Save(node.AddNode("COLOR"));
            foreach (VectorOverrideDef v in Vectors)
                v.Save(node.AddNode("VEC"));
        }

        public static MaterialOverrideDef Load(ConfigNode node)
        {
            var def = new MaterialOverrideDef { Path = node.GetValue("path") ?? "" };
            if (int.TryParse(node.GetValue("slot"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int slot))
                def.SlotIndex = slot;
            def.ShaderName = node.GetValue("shader");
            if (
                int.TryParse(node.GetValue("renderQueue"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int rq)
                && rq >= 0
            )
            {
                def.RenderQueue = rq;
            }
            if (bool.TryParse(node.GetValue("keywordsChanged"), out bool kwChanged) && kwChanged)
            {
                def.KeywordsChanged = true;
                foreach (string kw in node.GetValues("kw"))
                    def.Keywords.Add(kw);
            }
            foreach (ConfigNode tn in node.GetNodes("TEX"))
                def.Textures.Add(TextureOverrideDef.Load(tn));
            foreach (ConfigNode fn in node.GetNodes("FLOAT"))
                def.Floats.Add(FloatOverrideDef.Load(fn));
            foreach (ConfigNode cn in node.GetNodes("COLOR"))
                def.Colors.Add(ColorOverrideDef.Load(cn));
            foreach (ConfigNode vn in node.GetNodes("VEC"))
                def.Vectors.Add(VectorOverrideDef.Load(vn));
            return def;
        }
    }

    public sealed class TextureOverrideDef
    {
        public const string NullMarker = "__NULL__";

        public string Property;
        public string Url;
        public bool IsNormalMap;
        public bool HasScaleOffset;
        public Vector2 Scale = Vector2.one;
        public Vector2 Offset = Vector2.zero;

        public void Save(ConfigNode node)
        {
            node.AddValue("prop", Property ?? "");
            if (!string.IsNullOrEmpty(Url))
            {
                node.AddValue("url", Url);
                node.AddValue("normal", IsNormalMap ? "True" : "False");
            }
            if (HasScaleOffset)
            {
                node.AddValue("scale", ConfigFormat.Vec2(Scale));
                node.AddValue("offset", ConfigFormat.Vec2(Offset));
            }
        }

        public static TextureOverrideDef Load(ConfigNode node)
        {
            var def = new TextureOverrideDef
            {
                Property = node.GetValue("prop") ?? "",
                Url = node.GetValue("url"),
            };
            if (bool.TryParse(node.GetValue("normal"), out bool norm))
                def.IsNormalMap = norm;
            if (
                ConfigFormat.TryParseVec2(node.GetValue("scale"), out Vector2 sc)
                && ConfigFormat.TryParseVec2(node.GetValue("offset"), out Vector2 off)
            )
            {
                def.HasScaleOffset = true;
                def.Scale = sc;
                def.Offset = off;
            }
            return def;
        }
    }

    public sealed class FloatOverrideDef
    {
        public string Property;
        public float Value;

        public void Save(ConfigNode node)
        {
            node.AddValue("prop", Property ?? "");
            node.AddValue("val", ConfigFormat.Float(Value));
        }

        public static FloatOverrideDef Load(ConfigNode node)
        {
            var def = new FloatOverrideDef { Property = node.GetValue("prop") ?? "" };
            ConfigFormat.TryParseFloat(node.GetValue("val"), out def.Value);
            return def;
        }
    }

    public sealed class ColorOverrideDef
    {
        public string Property;
        public Color Value;

        public void Save(ConfigNode node)
        {
            node.AddValue("prop", Property ?? "");
            node.AddValue("val", ConfigFormat.Color(Value));
        }

        public static ColorOverrideDef Load(ConfigNode node)
        {
            var def = new ColorOverrideDef { Property = node.GetValue("prop") ?? "" };
            ConfigFormat.TryParseColor(node.GetValue("val"), out def.Value);
            return def;
        }
    }

    public sealed class VectorOverrideDef
    {
        public string Property;
        public Vector4 Value;

        public void Save(ConfigNode node)
        {
            node.AddValue("prop", Property ?? "");
            node.AddValue("val", ConfigFormat.Vec4(Value));
        }

        public static VectorOverrideDef Load(ConfigNode node)
        {
            var def = new VectorOverrideDef { Property = node.GetValue("prop") ?? "" };
            ConfigFormat.TryParseVec4(node.GetValue("val"), out def.Value);
            return def;
        }
    }
}
