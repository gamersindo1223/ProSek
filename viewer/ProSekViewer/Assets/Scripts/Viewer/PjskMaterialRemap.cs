using System;
using System.Collections.Generic;
using UnityEngine;
using ProSek.Generated;

namespace ProSek.Viewer
{
    /// <summary>
    /// Replaces the game's Android-precompiled shaders (and Unity's magenta error shader)
    /// with local desktop-compatible substitutes:
    /// <list type="bullet">
    ///   <item><c>ProSek/CharacterToon</c> — anime cel-shading using <c>_ShadowTex</c>, <c>_ValueTex</c>, rim light, and outlines</item>
    ///   <item><c>ProSek/Stage</c> — lit/lightmapped/self-lit stage surfaces with <c>_ColorTex</c> and <c>_SubTex</c></item>
    ///   <item><c>ProSek/StageTransparent</c> — alpha-blended stage/glass/smoke/particle surfaces</item>
    ///   <item><c>ProSek/StageAdd</c> — additive glow beams, flares, spotlights, and eye highlights</item>
    /// </list>
    /// </summary>
    public static class PjskMaterialRemap
    {
        private static Shader _opaque;
        private static Shader _transparent;
        private static Shader _additive;
        private static Shader _characterToon;
        private static Shader _cameraProp;
        private static Shader _monitor;
        private static Shader _stageFx;
        private static Shader _characterShadow;

        public static string AmbientProperty => PjskGeneratedConfig.AmbientGlobalProperty;

        public static float Ambient
        {
            get
            {
                Color c = AmbientColor;
                return (c.r + c.g + c.b) / 3f;
            }
            set => AmbientColor = new Color(value, value, value, 1f);
        }

        public static Color AmbientColor
        {
            get => Shader.GetGlobalColor(AmbientProperty);
            set => Shader.SetGlobalColor(AmbientProperty, value);
        }

        public static Color CharAmbientColor
        {
            get => Shader.GetGlobalColor("_ProSekCharAmbient");
            set => Shader.SetGlobalColor("_ProSekCharAmbient", value);
        }

        public static Color CharRimColor
        {
            get => Shader.GetGlobalColor("_ProSekRimColor");
            set => Shader.SetGlobalColor("_ProSekRimColor", value);
        }

        public static Color CharShadowTint
        {
            get => Shader.GetGlobalColor("_ProSekShadowTint");
            set => Shader.SetGlobalColor("_ProSekShadowTint", value);
        }

        public static Shader Opaque =>
            _opaque != null ? _opaque : _opaque = Shader.Find(PjskGeneratedConfig.OpaqueSubstituteShader);

        public static Shader Transparent =>
            _transparent != null ? _transparent : _transparent = Shader.Find(PjskGeneratedConfig.TransparentSubstituteShader);

        public static Shader Additive =>
            _additive != null ? _additive : _additive = Shader.Find(PjskGeneratedConfig.AdditiveSubstituteShader);

        public static Shader CharacterToon =>
            _characterToon != null ? _characterToon : _characterToon = Shader.Find(PjskGeneratedConfig.CharacterSubstituteShader);

        public static Shader CameraProp =>
            _cameraProp != null ? _cameraProp : _cameraProp = Shader.Find("ProSek/CameraProp");

        public static Shader Monitor =>
            _monitor != null ? _monitor : _monitor = Shader.Find("ProSek/Monitor");

        public static Shader StageFx =>
            _stageFx != null ? _stageFx : _stageFx = Shader.Find("ProSek/StageFX");

        public static Shader CharacterShadow =>
            _characterShadow != null ? _characterShadow : _characterShadow = Shader.Find("ProSek/CharacterShadow");

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void InitializeGlobals()
        {
            ResetLightingGlobals();
        }

        public static void SetStageAmbient(Color rawAmbientColor, float intensity, float glowIntensity)
        {
            Shader.SetGlobalColor("_SekaiAmbientColor", new Color(rawAmbientColor.r, rawAmbientColor.g, rawAmbientColor.b, Mathf.Clamp(intensity, 0f, 2f)));
            Shader.SetGlobalFloat("_SekaiGlowIntensity", Mathf.Clamp(glowIntensity, 0f, 2f));
            Shader.SetGlobalFloat("_SekaiAllLightIntensity", 1f);
            Color compat = new Color(rawAmbientColor.r * 2f * intensity, rawAmbientColor.g * 2f * intensity, rawAmbientColor.b * 2f * intensity, 1f);
            AmbientColor = compat;
        }

        public static void ResetLightingGlobals()
        {
            SetStageAmbient(new Color(0.5f, 0.5f, 0.5f, 1f), 1f, 1f);
            CharAmbientColor = new Color(0.5f, 0.5f, 0.5f, 1f);
            CharRimColor = new Color(0.5f, 0.5f, 0.5f, 0.35f);
            CharShadowTint = new Color(0.88f, 0.86f, 0.90f, 1f);
            Shader.SetGlobalFloat("_ProSekCharAmbientIntensity", 1.0f);
            Shader.SetGlobalVector("_SekaiDirectionalLight", new Vector4(0.35f, 0.25f, -0.90f, 0f));
            Shader.SetGlobalColor("_SekaiShadowColor", new Color(0.88f, 0.84f, 0.90f, 1f));
            Shader.SetGlobalFloat("_SekaiShadowThreshold", 0.5f);
            Shader.SetGlobalFloat("_SekaiCharacterShadowWidth", 0.0f);
            Shader.SetGlobalFloat("_SekaiCharacterShadowTexWeight", 1.0f);
            Shader.SetGlobalFloat("_SekaiCharacterFadeMode", 0.0f);
        }

        private static string[] TextureProps => PjskGeneratedConfig.AlbedoProperties;
        private static string[] ShadowProps => PjskGeneratedConfig.ShadowProperties;
        private static string[] ValueProps => PjskGeneratedConfig.ValueProperties;
        private static string[] ColorMapProps => PjskGeneratedConfig.ColorMapProperties;
        private static string[] SubTexProps => PjskGeneratedConfig.SubTexProperties;
        private static string[] LightMapProps => PjskGeneratedConfig.LightmapProperties;
        private static string[] EmissionProps => PjskGeneratedConfig.EmissionProperties;

        private static bool NeedsRemap(Material source)
        {
            if (source == null)
            {
                return false;
            }
            if (source.shader == null)
            {
                return true;
            }
            string sname = source.shader.name;
            if (string.IsNullOrEmpty(sname))
            {
                return true;
            }
            if (string.Equals(sname, "Hidden/InternalErrorShader", StringComparison.Ordinal))
            {
                return true;
            }
            if (!source.shader.isSupported)
            {
                return true;
            }
            if (IsGameShader(sname))
            {
                return true;
            }
            return false;
        }

        /// <summary>
        /// Swap every unsupported, missing, error, or game-specific shader under <paramref name="root"/>
        /// for a working local substitute. Also remaps <c>ParticleSystemRenderer.trailMaterial</c>.
        /// </summary>
        public static int Apply(GameObject root, bool? character = null, bool cameraProp = false)
        {
            if (root == null)
            {
                return 0;
            }
            int replaced = 0;
            foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                bool meshHasUv2 = RendererHasUv(renderer, UnityEngine.Rendering.VertexAttribute.TexCoord1);
                bool meshHasUv3 = RendererHasUv(renderer, UnityEngine.Rendering.VertexAttribute.TexCoord2);
                bool meshHasUv4 = RendererHasUv(renderer, UnityEngine.Rendering.VertexAttribute.TexCoord3);
                Material[] materials = renderer.sharedMaterials;
                bool changed = false;
                for (int i = 0; i < materials.Length; i++)
                {
                    Material source = materials[i];
                    if (!NeedsRemap(source))
                    {
                        if (source != null)
                        {
                            if (source.HasProperty("_UseUv2")) source.SetFloat("_UseUv2", meshHasUv2 ? 1f : 0f);
                            if (source.HasProperty("_UseUv3")) source.SetFloat("_UseUv3", meshHasUv3 ? 1f : 0f);
                            if (source.HasProperty("_UseUv4")) source.SetFloat("_UseUv4", meshHasUv4 ? 1f : 0f);
                        }
                        continue;
                    }
                    materials[i] = Convert(source, character, renderer is ParticleSystemRenderer, cameraProp, meshHasUv2, meshHasUv3, meshHasUv4);
                    changed = true;
                    replaced++;
                }
                if (changed)
                {
                    renderer.sharedMaterials = materials;
                }

                if (renderer is ParticleSystemRenderer psr && NeedsRemap(psr.trailMaterial))
                {
                    psr.trailMaterial = Convert(psr.trailMaterial, character, true, cameraProp, meshHasUv2, meshHasUv3, meshHasUv4);
                    replaced++;
                }
            }
            return replaced;
        }

        private static bool RendererHasUv(Renderer renderer, UnityEngine.Rendering.VertexAttribute attr)
        {
            Mesh mesh = null;
            if (renderer is SkinnedMeshRenderer smr)
            {
                mesh = smr.sharedMesh;
            }
            else if (renderer is MeshRenderer)
            {
                MeshFilter mf = renderer.GetComponent<MeshFilter>();
                if (mf != null) mesh = mf.sharedMesh;
            }
            if (mesh == null) return false;
            try
            {
                return mesh.HasVertexAttribute(attr);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Count remaining null, unsupported, or pink error shaders under <paramref name="root"/>.</summary>
        public static int CountBrokenShaders(GameObject root, out int totalMaterials)
        {
            totalMaterials = 0;
            if (root == null)
            {
                return 0;
            }
            int broken = 0;
            foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                foreach (Material m in renderer.sharedMaterials)
                {
                    if (m == null) continue;
                    totalMaterials++;
                    if (IsBrokenMaterial(m)) broken++;
                }
                if (renderer is ParticleSystemRenderer psr && psr.trailMaterial != null)
                {
                    totalMaterials++;
                    if (IsBrokenMaterial(psr.trailMaterial)) broken++;
                }
            }
            return broken;
        }

        private static bool IsBrokenMaterial(Material m)
        {
            if (m.shader == null || !m.shader.isSupported)
            {
                return true;
            }
            string sname = m.shader.name ?? string.Empty;
            return string.IsNullOrEmpty(sname) ||
                   string.Equals(sname, "Hidden/InternalErrorShader", StringComparison.Ordinal);
        }

        private static bool IsGameShader(string name)
        {
            foreach (string prefix in PjskGeneratedConfig.GameShaderPrefixes)
            {
                if (name.StartsWith(prefix, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool ContainsAnyToken(string text, string[] tokens)
        {
            if (string.IsNullOrEmpty(text) || tokens == null)
            {
                return false;
            }
            foreach (string token in tokens)
            {
                if (text.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        private readonly struct SourceProps
        {
            public readonly Material Material;
            public readonly bool IsUnsupported;
            public readonly HashSet<string> Textures;
            public readonly HashSet<string> Vectors;
            public readonly HashSet<string> Floats;

            public SourceProps(Material material)
            {
                Material = material;
                string sname = material.shader != null ? material.shader.name : string.Empty;
                IsUnsupported = material.shader == null ||
                                !material.shader.isSupported ||
                                string.IsNullOrEmpty(sname) ||
                                string.Equals(sname, "Hidden/InternalErrorShader", StringComparison.Ordinal);
                Textures = SafeNameSet(material, MaterialPropertyType.Texture);
                try
                {
                    string[] texProps = material.GetTexturePropertyNames();
                    if (texProps != null)
                    {
                        for (int i = 0; i < texProps.Length; i++)
                        {
                            Textures.Add(texProps[i]);
                        }
                    }
                }
                catch (Exception)
                {
                }
                Vectors = SafeNameSet(material, MaterialPropertyType.Vector);
                Floats = SafeNameSet(material, MaterialPropertyType.Float);
            }

            private static HashSet<string> SafeNameSet(Material mat, MaterialPropertyType propType)
            {
                var set = new HashSet<string>(StringComparer.Ordinal);
                try
                {
                    string[] names = mat.GetPropertyNames(propType);
                    if (names != null)
                    {
                        for (int i = 0; i < names.Length; i++)
                        {
                            set.Add(names[i]);
                        }
                    }
                }
                catch (Exception)
                {
                }
                return set;
            }

            public Texture GetTexture(string[] candidates)
            {
                if (candidates == null) return null;
                foreach (string name in candidates)
                {
                    if (!Textures.Contains(name) && !Material.HasProperty(name)) continue;
                    try
                    {
                        Texture tex = Material.GetTexture(name);
                        if (tex != null) return tex;
                    }
                    catch (Exception)
                    {
                    }
                }
                return null;
            }

            public Color GetColor(string name, Color fallback)
            {
                if (!Vectors.Contains(name) && !Material.HasProperty(name)) return fallback;
                try
                {
                    Color c = Material.GetColor(name);
                    if (IsUnsupported && c.r == 0f && c.g == 0f && c.b == 0f && c.a == 0f)
                    {
                        return fallback;
                    }
                    return c;
                }
                catch (Exception)
                {
                    return fallback;
                }
            }

            public float GetFloat(string name, float fallback)
            {
                if (!Floats.Contains(name) && !Material.HasProperty(name)) return fallback;
                try
                {
                    return Material.GetFloat(name);
                }
                catch (Exception)
                {
                    return fallback;
                }
            }

            public Vector4 GetVector(string name, Vector4 fallback)
            {
                if (!Vectors.Contains(name) && !Material.HasProperty(name)) return fallback;
                try
                {
                    return Material.GetVector(name);
                }
                catch (Exception)
                {
                    return fallback;
                }
            }

            public bool HasFloat(string name)
            {
                return Floats.Contains(name) || Material.HasProperty(name);
            }
        }

        private static Material Convert(
            Material source,
            bool? knownCharacter,
            bool isParticle = false,
            bool forceCameraProp = false,
            bool meshHasUv2 = false,
            bool meshHasUv3 = false,
            bool meshHasUv4 = false)
        {
            var props = new SourceProps(source);
            string sourceShader = source.shader != null ? source.shader.name : string.Empty;
            Texture main = props.GetTexture(TextureProps);
            string mainName = main != null ? main.name : string.Empty;

            bool isCameraProp = forceCameraProp ||
                                sourceShader.StartsWith("Sekai/Live/CameraProp/", StringComparison.OrdinalIgnoreCase);
            if (isCameraProp && CameraProp != null)
            {
                var propMat = new Material(CameraProp) { name = source.name + "_prosek" };
                propMat.mainTexture = main;
                try
                {
                    if (props.Textures.Contains("_MainTex") || source.HasProperty("_MainTex"))
                    {
                        propMat.mainTextureScale = source.mainTextureScale;
                        propMat.mainTextureOffset = source.mainTextureOffset;
                    }
                }
                catch (Exception)
                {
                }
                Color propColor = props.GetColor("_Color",
                    props.GetColor("_TintColor", Color.white));
                propMat.SetColor("_Color", propColor);

                bool propHasBlend = props.HasFloat("_BlendSrc") && props.HasFloat("_BlendDst");
                float propSrc = 5f;
                float propDst = 10f;
                if (string.Equals(sourceShader, "Sekai/Live/CameraProp/Default", StringComparison.OrdinalIgnoreCase))
                {
                    propSrc = 1f;
                    propDst = 0f;
                }
                else if (string.Equals(sourceShader, "Sekai/Live/CameraProp/DefaultTransparentAdd", StringComparison.OrdinalIgnoreCase))
                {
                    propSrc = propHasBlend ? props.GetFloat("_BlendSrc", 1f) : 1f;
                    propDst = propHasBlend ? props.GetFloat("_BlendDst", 1f) : 1f;
                }
                else if (propHasBlend)
                {
                    propSrc = props.GetFloat("_BlendSrc", 5f);
                    propDst = props.GetFloat("_BlendDst", 10f);
                }
                propMat.SetFloat("_BlendSrc", propSrc);
                propMat.SetFloat("_BlendDst", propDst);
                if (source.renderQueue >= 0)
                {
                    propMat.renderQueue = source.renderQueue;
                }
                return propMat;
            }

            bool character = knownCharacter ?? (
                ContainsAnyToken(sourceShader, PjskGeneratedConfig.CharacterTokens) ||
                ContainsAnyToken(source.name, PjskGeneratedConfig.CharacterTokens) ||
                ContainsAnyToken(mainName, PjskGeneratedConfig.CharacterTokens));

            Color tint = props.GetColor("_Color",
                props.GetColor("_TintColor",
                    props.GetColor("_BaseColor", Color.white)));
            if (tint.r == 0f && tint.g == 0f && tint.b == 0f && tint.a == 0f)
            {
                tint = Color.white;
            }

            bool hasSekaiBlend = props.HasFloat("_BlendSrc") && props.HasFloat("_BlendDst");
            float sekaiBlendSrc = props.GetFloat("_BlendSrc", -1f);
            float sekaiBlendDst = props.GetFloat("_BlendDst", -1f);

            bool hasBlendProps = props.HasFloat("_SrcBlend") || props.HasFloat("_DstBlend") || props.HasFloat("_Mode");
            float srcBlend = props.GetFloat("_SrcBlend", 1f);
            float dstBlend = props.GetFloat("_DstBlend", 0f);
            float zWrite = props.GetFloat("_ZWrite", 1f);
            float matMode = props.GetFloat("_Mode", 0f);

            // Materials explicitly configured as opaque (ZWrite=1, DstBlend=0, Mode=0)
            // must stay opaque even if their name contains "Add" (e.g. Def_Color_Add_st_01_material).
            bool explicitOpaque = !isParticle && hasBlendProps && zWrite > 0.5f &&
                                  Mathf.Approximately(dstBlend, 0f) && matMode < 0.5f;

            bool faceOverlay = character && ContainsAnyToken(source.name, PjskGeneratedConfig.FaceOverlayTokens);
            bool isMonitor = !character && (
                string.Equals(sourceShader, "Sekai/Live/Brightness/Monitor", StringComparison.OrdinalIgnoreCase) ||
                sourceShader.IndexOf("Monitor", StringComparison.OrdinalIgnoreCase) >= 0 ||
                source.name.StartsWith("Brigh_M_", StringComparison.OrdinalIgnoreCase) ||
                source.name.StartsWith("Brigh_S_", StringComparison.OrdinalIgnoreCase));
            if (isMonitor && Monitor != null)
            {
                var monMat = new Material(Monitor) { name = source.name + "_prosek" };
                monMat.mainTexture = main;
                CopyTexTransform(source, props, new[] { "_MainTex" }, monMat, "_MainTex");
                Texture monSub = props.GetTexture(SubTexProps);
                if (monSub != null)
                {
                    monMat.SetTexture("_SubTex", monSub);
                    monMat.SetFloat("_HasSubTex", 1f);
                    CopyTexTransform(source, props, SubTexProps, monMat, "_SubTex");
                }
                Texture monBg = props.GetTexture(new[] { "_BgTex" });
                if (monBg != null)
                {
                    monMat.SetTexture("_BgTex", monBg);
                    monMat.SetFloat("_HasBgTex", 1f);
                    CopyTexTransform(source, props, new[] { "_BgTex" }, monMat, "_BgTex");
                }
                monMat.SetColor("_BaseColor", props.GetColor("_BaseColor", Color.black));
                monMat.SetColor("_FadeColor", props.GetColor("_FadeColor", Color.black));
                monMat.SetFloat("_Brightness", props.GetFloat("_Brightness", 1f));
                monMat.SetFloat("_Fade", props.GetFloat("_Fade", 0f));
                monMat.SetFloat("_Intensity", props.GetFloat("_Intensity", 0.2f));
                monMat.SetFloat("_LocalTime", props.GetFloat("_LocalTime", 0f));
                Vector4 sv = props.GetVector("_SheetValue", new Vector4(1f, 1f, 1f, 0f));
                if (sv.x <= 0.0001f && sv.y <= 0.0001f) sv = new Vector4(1f, 1f, 1f, 0f);
                monMat.SetVector("_SheetValue", sv);
                monMat.SetFloat("_Cull", Mathf.Clamp(Mathf.Round(props.GetFloat("_Cull", 2f)), 0f, 2f));
                monMat.SetFloat("_UseUv2", meshHasUv2 ? 1f : 0f);
                monMat.SetFloat("_UseUv3", meshHasUv3 ? 1f : 0f);
                return monMat;
            }

            // Specialized Sekai effect shaders -> ProSek/StageFX (Billboard, CrossLightFlare, RimDark,
            // Specular/Transparent, ColorMap-Smoke, ColorMap-Mask-Distortion, Soft-Transparent, Particle/Uber)
            int fxMode = ClassifyStageFxMode(character, sourceShader);
            if (fxMode > 0 && StageFx != null)
            {
                return BuildStageFxMaterial(source, props, sourceShader, main, tint, fxMode,
                    hasSekaiBlend, sekaiBlendSrc, sekaiBlendDst, meshHasUv2, meshHasUv3, meshHasUv4);
            }

            bool isReflectionFloor = !character && (
                sourceShader.IndexOf("Reflection", StringComparison.OrdinalIgnoreCase) >= 0 ||
                source.name.IndexOf("reflection", StringComparison.OrdinalIgnoreCase) >= 0);

            // Authoritative Sekai shader-family classification from `shader/live`, `shader/extend_live`, `shader/particles`.
            // Many opaque/cutout/effect materials carry leftover URP serialized floats (_Mode, _ZWrite, _SrcBlend, _DstBlend),
            // whereas Sekai's programmable blend shaders (`Particle/Uber-*`, `Brightness/*-Transparent`, `Default/*-Transparent`)
            // use `Blend [_BlendSrc] [_BlendDst]`!
            bool isCutout = !character && !isParticle && (
                sourceShader.IndexOf("Cutout", StringComparison.OrdinalIgnoreCase) >= 0 ||
                source.name.IndexOf("Cutout", StringComparison.OrdinalIgnoreCase) >= 0 ||
                (string.IsNullOrEmpty(sourceShader) && hasBlendProps && matMode >= 0.5f && matMode < 1.5f));

            bool isOpaqueStageShader = !character && !isParticle && !isCutout && (
                string.Equals(sourceShader, "Sekai/Live/Stage/LightMap", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(sourceShader, "Sekai/Live/Stage/LightMap-Emission", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(sourceShader, "Sekai/Live/Stage/LightMap-Reflection", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(sourceShader, "Sekai/Live/Stage/Texture", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(sourceShader, "Sekai/Live/Default/Texture", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(sourceShader, "Sekai/Live/CameraProp/Default", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(sourceShader, "Sekai/Live/Brightness/LightMap", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(sourceShader, "Sekai/Live/Brightness/ColorMap", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(sourceShader, "Sekai/Live/Brightness/Monitor", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(sourceShader, "Sekai/Live/Brightness/Penlight", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(sourceShader, "Sekai/Live/Brightness/FixedPenlight", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(sourceShader, "Sekai/Live/Brightness/Psylium", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(sourceShader, "Sekai/Live/Brightness/SphereMap", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(sourceShader, "Sekai/Unlit/TextureColor", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(sourceShader, "Sekai/Unlit/Color", StringComparison.OrdinalIgnoreCase));

            bool isTrueAdditiveShader = !character && !isCutout && !isOpaqueStageShader && (
                sourceShader.EndsWith("-Add", StringComparison.OrdinalIgnoreCase) ||
                sourceShader.EndsWith("/Add", StringComparison.OrdinalIgnoreCase) ||
                sourceShader.IndexOf("ColorMap-Add", StringComparison.OrdinalIgnoreCase) >= 0 ||
                string.Equals(sourceShader, "Sekai/Live/Stage/ColorMap", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(sourceShader, "Sekai/Live/Default/CrossLightFlare", StringComparison.OrdinalIgnoreCase) ||
                sourceShader.IndexOf("Flare/", StringComparison.OrdinalIgnoreCase) >= 0 ||
                sourceShader.IndexOf("Particles/Additive", StringComparison.OrdinalIgnoreCase) >= 0);

            bool isProgrammableBrightness = !character && !isCutout && !isOpaqueStageShader && !isMonitor && (
                string.Equals(sourceShader, "Sekai/Live/Brightness/Transparent", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(sourceShader, "Sekai/Live/Brightness/Billboard-Transparent", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(sourceShader, "Sekai/Live/Brightness/RimDark-Transparent", StringComparison.OrdinalIgnoreCase));

            bool isSekaiProgrammableBlend = !character && !isCutout && !isOpaqueStageShader && !isTrueAdditiveShader && hasSekaiBlend && (
                isProgrammableBrightness ||
                isParticle ||
                sourceShader.IndexOf("Sekai/Live/Particle/", StringComparison.OrdinalIgnoreCase) >= 0 ||
                string.Equals(sourceShader, "Sekai/Live/Default/Transparent", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(sourceShader, "Sekai/Live/Default/Soft-Transparent", StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrEmpty(sourceShader));

            bool sekaiProgOpaque = isSekaiProgrammableBlend &&
                                   Mathf.Approximately(sekaiBlendSrc, 1f) && Mathf.Approximately(sekaiBlendDst, 0f);
            bool sekaiProgAdditive = isSekaiProgrammableBlend && Mathf.Approximately(sekaiBlendDst, 1f);
            bool sekaiProgMultiply = isSekaiProgrammableBlend &&
                                     Mathf.Approximately(sekaiBlendSrc, 2f) &&
                                     (Mathf.Approximately(sekaiBlendDst, 0f) || Mathf.Approximately(sekaiBlendDst, 2f));
            bool sekaiProgAlpha = isSekaiProgrammableBlend && Mathf.Approximately(sekaiBlendDst, 10f);

            bool isAlphaTransparentShader = !character && !isCutout && !isOpaqueStageShader && !isTrueAdditiveShader &&
                !sekaiProgAdditive && !sekaiProgOpaque && (
                sekaiProgAlpha ||
                sekaiProgMultiply ||
                (!isSekaiProgrammableBlend && !isProgrammableBrightness && (
                    string.Equals(sourceShader, "Sekai/Live/Stage/LightMap-Transparent", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(sourceShader, "Sekai/Live/Default/Transparent", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(sourceShader, "Sekai/Live/Default/Soft-Transparent", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(sourceShader, "Sekai/Live/Default/ColorMap-Smoke", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(sourceShader, "Sekai/Live/Particle/ColorMap-Transparent", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(sourceShader, "Sekai/Live/CameraProp/DefaultTransparentAdd", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(sourceShader, "Sekai/Live/CameraProp/TransparentPure", StringComparison.OrdinalIgnoreCase) ||
                    sourceShader.IndexOf("Particles/AlphaBlended", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    sourceShader.IndexOf("Unlit/Transparent", StringComparison.OrdinalIgnoreCase) >= 0)));

            // Leftover serialized floats (_ZWrite=1, _DstBlend=0, _Mode=0) ONLY indicate opaque when the
            // compiled shader itself is NOT an authoritative additive, alpha-transparent, or programmable-blend shader!
            bool forceOpaque = isCutout || isOpaqueStageShader || isMonitor || isReflectionFloor || sekaiProgOpaque ||
                               (!isTrueAdditiveShader && !isAlphaTransparentShader && !isSekaiProgrammableBlend && explicitOpaque) ||
                               (isProgrammableBrightness && !hasSekaiBlend && hasBlendProps && zWrite > 0.5f && Mathf.Approximately(dstBlend, 0f));

            bool nameAdditive = !forceOpaque && !isAlphaTransparentShader && (
                ContainsAnyToken(sourceShader, PjskGeneratedConfig.AdditiveTokens) ||
                ContainsAnyToken(source.name, PjskGeneratedConfig.AdditiveTokens));
            bool nameTransparent = !forceOpaque && !sekaiProgAdditive && (
                isAlphaTransparentShader ||
                ContainsAnyToken(sourceShader, PjskGeneratedConfig.TransparentTokens) ||
                ContainsAnyToken(source.name, PjskGeneratedConfig.TransparentTokens));

            bool glowCard = !character && !forceOpaque && !isAlphaTransparentShader && (
                (isProgrammableBrightness && !sekaiProgAlpha && !sekaiProgMultiply) ||
                (!isTrueAdditiveShader && !isSekaiProgrammableBlend && !nameTransparent && hasBlendProps && zWrite < 0.5f &&
                 srcBlend > 0.5f && srcBlend < 1.5f &&
                 (Mathf.Approximately(dstBlend, 1f) || Mathf.Approximately(dstBlend, 10f))));

            bool blendTransparent = !character && !forceOpaque && !glowCard && !isTrueAdditiveShader && !sekaiProgAdditive && (
                isAlphaTransparentShader ||
                (!isSekaiProgrammableBlend && hasBlendProps && zWrite < 0.5f && (
                    (Mathf.Approximately(srcBlend, 5f) && Mathf.Approximately(dstBlend, 10f)) ||
                    (Mathf.Approximately(srcBlend, 1f) && Mathf.Approximately(dstBlend, 10f) && tint.a < 0.99f))));

            bool additive = !forceOpaque && (
                isTrueAdditiveShader ||
                sekaiProgAdditive ||
                glowCard ||
                nameAdditive ||
                (!character && !isAlphaTransparentShader && !isSekaiProgrammableBlend && hasBlendProps && zWrite < 0.5f && Mathf.Approximately(dstBlend, 1f)));

            bool transparent = !additive && !faceOverlay && !forceOpaque && (
                blendTransparent ||
                (nameTransparent && (!hasBlendProps || isSekaiProgrammableBlend || zWrite < 0.5f || matMode >= 1.5f)) ||
                (isParticle && !nameAdditive));

            // Character floor shadow shaders -> ProSek/CharacterShadow
            bool isCharShadowShader =
                string.Equals(sourceShader, "Sekai/Live/Character/Shadow", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(sourceShader, "Sekai/Live/Character/Shadow-Directional", StringComparison.OrdinalIgnoreCase);
            if (isCharShadowShader && CharacterShadow != null)
            {
                var shMat = new Material(CharacterShadow) { name = source.name + "_prosek" };
                shMat.mainTexture = main;
                CopyTexTransform(source, props, new[] { "_MainTex" }, shMat, "_MainTex");
                shMat.SetColor("_Color", tint);
                shMat.SetFloat("_Alpha", props.GetFloat("_Alpha", 1f));
                bool isDir = string.Equals(sourceShader, "Sekai/Live/Character/Shadow-Directional", StringComparison.OrdinalIgnoreCase);
                shMat.SetFloat("_IsDirectional", isDir ? 1f : 0f);
                shMat.SetFloat("_DirectionalShadowSrcBlend", props.GetFloat("_DirectionalShadowSrcBlend", 5f));
                return shMat;
            }

            bool isEyeBase = character && (
                string.Equals(sourceShader, "Sekai/Live/Character/Eye-Base", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(sourceShader, "Sekai/Live/Character/Toon-CollaboE-Eye", StringComparison.OrdinalIgnoreCase) ||
                source.name.IndexOf("_eye_", StringComparison.OrdinalIgnoreCase) >= 0);
            bool isCollaboEye = character &&
                string.Equals(sourceShader, "Sekai/Live/Character/Toon-CollaboE-Eye", StringComparison.OrdinalIgnoreCase);
            bool isPearl = character &&
                string.Equals(sourceShader, "Sekai/Live/Character/Toon-CollaboE-Pearl", StringComparison.OrdinalIgnoreCase);
            bool isEyeHighlight = character && (
                string.Equals(sourceShader, "Sekai/Live/Character/Eye-Highlight", StringComparison.OrdinalIgnoreCase) ||
                source.name.IndexOf("_ehl_", StringComparison.OrdinalIgnoreCase) >= 0);

            bool useCharacterToon = character && CharacterToon != null &&
                                    (isEyeBase || isEyeHighlight || (!additive && !transparent));

            Shader target = useCharacterToon
                ? CharacterToon
                : (additive ? Additive : (transparent ? Transparent : Opaque));
            if (target == null)
            {
                target = Opaque ?? Shader.Find("Standard");
            }
            if (target == null)
            {
                throw new InvalidOperationException(
                    "substitute shader 'ProSek/Stage' is missing from this build; " +
                    "run ProSekTools.PinShaders or add it to Always Included Shaders");
            }

            var material = new Material(target) { name = source.name + "_prosek" };
            material.mainTexture = main;
            try
            {
                if (props.Textures.Contains("_MainTex") || source.HasProperty("_MainTex"))
                {
                    material.mainTextureScale = source.mainTextureScale;
                    material.mainTextureOffset = source.mainTextureOffset;
                }
            }
            catch (Exception)
            {
            }

            if (isMonitor)
            {
                tint.a = 1f;
            }
            material.color = tint;

            if (useCharacterToon)
            {
                Texture shadowTex = props.GetTexture(ShadowProps);
                Texture valueTex = props.GetTexture(ValueProps);
                Texture faceShadowTex = props.GetTexture(new[] { "_FaceShadowTex" });
                if (shadowTex != null)
                {
                    material.SetTexture("_ShadowTex", shadowTex);
                    material.SetFloat("_HasShadowTex", 1f);
                }
                if (valueTex != null)
                {
                    material.SetTexture("_ValueTex", valueTex);
                    material.SetFloat("_HasValueTex", 1f);
                }
                if (faceShadowTex != null)
                {
                    material.SetTexture("_FaceShadowTex", faceShadowTex);
                }

                bool hasFaceSdfKeyword = false;
                try
                {
                    string[] kws = source.shaderKeywords;
                    if (kws != null)
                    {
                        for (int ki = 0; ki < kws.Length; ki++)
                        {
                            if (string.Equals(kws[ki], "_UseFaceSDF", StringComparison.OrdinalIgnoreCase))
                            {
                                hasFaceSdfKeyword = true;
                                break;
                            }
                        }
                    }
                }
                catch (Exception)
                {
                }

                bool useFaceSdf = faceShadowTex != null && (hasFaceSdfKeyword || props.GetFloat("_UseFaceSDF", 0f) > 0.5f);
                bool isFace = !faceOverlay && !isEyeBase && !isEyeHighlight && (
                    useFaceSdf ||
                    source.name.IndexOf("face", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    source.name.StartsWith("mtl_chr_0", StringComparison.OrdinalIgnoreCase));

                material.SetColor("_DefaultSkinColor", props.GetColor("_DefaultSkinColor", new Color(0.992f, 0.961f, 0.922f, 1f)));
                material.SetColor("_Shadow1SkinColor", props.GetColor("_Shadow1SkinColor", new Color(0.891f, 0.770f, 0.797f, 1f)));
                material.SetColor("_Shadow2SkinColor", props.GetColor("_Shadow2SkinColor", new Color(0.797f, 0.594f, 0.637f, 1f)));

                material.SetFloat("_ShadowTexWeight", props.GetFloat("_ShadowTexWeight", shadowTex != null ? 1f : 0f));
                material.SetFloat("_ShadowWidth", props.GetFloat("_ShadowWidth", 0f));
                material.SetFloat("_FadeMode", props.GetFloat("_FadeMode", 0f));
                material.SetFloat("_UseFaceSDF", useFaceSdf ? 1f : 0f);
                material.SetFloat("_HueSinAngle", props.GetFloat("_HueSinAngle", 0f));
                material.SetFloat("_HueCosAngle", props.GetFloat("_HueCosAngle", 1f));
                material.SetFloat("_Saturation", props.GetFloat("_Saturation", 0.5f));
                material.SetFloat("_Value", props.GetFloat("_Value", 0.5f));
                material.SetFloat("_Contrast", props.GetFloat("_Contrast", 0.5f));

                float specPower = props.GetFloat("_SpecularPower", 0f);
                float rimThreshold = props.GetFloat("_RimThreshold", 0.2f);
                material.SetFloat("_SpecularPower", Mathf.Max(0f, specPower));
                material.SetFloat("_RimThreshold", rimThreshold);
                material.SetFloat("_HeadNormalBlend", Mathf.Clamp01(props.GetFloat("_HeadNormalBlend", 0f)));
                material.SetFloat("_IsFace", isFace ? 1f : 0f);
                material.SetFloat("_IsEye", isEyeBase ? 1f : 0f);
                material.SetFloat("_IsEyeHighlight", isEyeHighlight ? 1f : 0f);
                if (isCollaboEye)
                {
                    material.SetFloat("_IsCollaboEye", 1f);
                    Texture pupWh = props.GetTexture(new[] { "DiffuseSampler_PupWH", "_MainTex" });
                    if (pupWh != null) material.mainTexture = pupWh;
                    Texture pup = props.GetTexture(new[] { "DiffuseSampler_Pup" });
                    if (pup != null)
                    {
                        material.SetTexture("_ShadowTex", pup);
                        material.SetFloat("_HasShadowTex", 1f);
                    }
                    Texture pupHi = props.GetTexture(new[] { "DiffuseSampler_PupHI" });
                    if (pupHi != null)
                    {
                        material.SetTexture("_ValueTex", pupHi);
                        material.SetFloat("_HasValueTex", 1f);
                    }
                    material.SetColor("_HighlightColor", props.GetColor("_HighlightColor", Color.white));
                }
                if (isPearl)
                {
                    material.SetFloat("_IsPearl", 1f);
                    Texture detailMap = props.GetTexture(new[] { "_DetailMap", "_SubTex" });
                    if (detailMap != null)
                    {
                        material.SetTexture("_DetailMap", detailMap);
                        CopyTexTransform(source, props, new[] { "_DetailMap", "_SubTex" }, material, "_DetailMap");
                    }
                    material.SetColor("_EmissionColor", props.GetColor("_EmissionColor", Color.black));
                    material.SetFloat("_Emission", props.GetFloat("_Emission", 0f));
                }
                material.SetFloat("_Threshold", props.GetFloat("_Threshold", 0.5f));
                float lightInf = isEyeHighlight
                    ? props.GetFloat("_LightInfluenceForEyeHighlight", props.GetFloat("_LightInfluence", 1f))
                    : props.GetFloat("_LightInfluence", 1f);
                material.SetFloat("_LightInfluence", Mathf.Clamp01(lightInf));
                material.SetFloat("_Mode", (faceOverlay && !isEyeBase && !isEyeHighlight) ? 1f : 0f);
                material.SetFloat("_Cutoff", props.GetFloat("_Cutoff", faceOverlay ? 0.05f : 0.01f));

                float outlineW = (faceOverlay || isEyeBase || isEyeHighlight)
                    ? 0f
                    : Mathf.Clamp(props.GetFloat("_OutlineWidth", 0.001f), 0.0f, 0.0020f);
                if (isFace)
                {
                    outlineW = Mathf.Min(outlineW, 0.0008f);
                }
                material.SetFloat("_OutlineWidth", outlineW);
                material.SetFloat("_OutlineOffset", props.GetFloat("_OutlineOffset", 0f));
                material.SetFloat("_UseOutlineSecondNormal", props.GetFloat("_UseOutlineSecondNormal", 0f));
                if (source.renderQueue >= 0 && (faceOverlay || isEyeHighlight))
                {
                    material.renderQueue = source.renderQueue;
                }
                return material;
            }

            Texture lightMap = props.GetTexture(LightMapProps);
            Texture emissionTex = props.GetTexture(EmissionProps);
            Texture colorTex = props.GetTexture(ColorMapProps);
            Texture subTex = props.GetTexture(SubTexProps);

            if (material.HasProperty("_LightMapTex") && lightMap != null)
            {
                material.SetTexture("_LightMapTex", lightMap);
                if (material.HasProperty("_HasLightMap")) material.SetFloat("_HasLightMap", 1f);
                CopyTexTransform(source, props, LightMapProps, material, "_LightMapTex");
            }
            if (material.HasProperty("_ColorTex") && colorTex != null)
            {
                material.SetTexture("_ColorTex", colorTex);
                if (material.HasProperty("_HasColorTex")) material.SetFloat("_HasColorTex", 1f);
                CopyTexTransform(source, props, ColorMapProps, material, "_ColorTex");
            }
            if (material.HasProperty("_SubTex") && subTex != null)
            {
                material.SetTexture("_SubTex", subTex);
                if (material.HasProperty("_HasSubTex")) material.SetFloat("_HasSubTex", 1f);
            }
            if (material.HasProperty("_EmissionTex") && emissionTex != null)
            {
                material.SetTexture("_EmissionTex", emissionTex);
            }

            // Decompiled Sekai/Live/Stage/LightMap*, Brightness/ColorMap*, Brightness/Add, and Default/Add
            // do NOT declare or multiply by `_Color` (whose leftover URP value is often 0.8 grey).
            // Apply `_Color` on Particle/*, Particles/*, Transparent, Billboard, Sprites, Unlit, or animated effect meshes.
            bool useTint =
                isParticle ||
                sourceShader.IndexOf("Particle", StringComparison.OrdinalIgnoreCase) >= 0 ||
                sourceShader.IndexOf("Transparent", StringComparison.OrdinalIgnoreCase) >= 0 ||
                sourceShader.IndexOf("Billboard", StringComparison.OrdinalIgnoreCase) >= 0 ||
                sourceShader.IndexOf("Sprites", StringComparison.OrdinalIgnoreCase) >= 0 ||
                sourceShader.IndexOf("Unlit", StringComparison.OrdinalIgnoreCase) >= 0 ||
                string.IsNullOrEmpty(sourceShader);
            if (material.HasProperty("_UseTint"))
            {
                material.SetFloat("_UseTint", useTint ? 1f : 0f);
            }

            Color emission = props.GetColor("_EmissionColor", additive ? Color.white : Color.black);
            if (additive && emission.maxColorComponent < 0.01f)
            {
                emission = Color.white;
            }
            if (material.HasProperty("_EmissionColor"))
            {
                material.SetColor("_EmissionColor", emission);
            }

            float intensity = props.GetFloat("_Intensity", 1f);
            if (material.HasProperty("_Intensity"))
            {
                material.SetFloat("_Intensity", intensity);
            }

            if (additive)
            {
                material.SetFloat("_AlphaFromLuma", 0f);
                if (material.HasProperty("_BloomEmitScale"))
                {
                    bool isBrightnessAdd =
                        ContainsAnyToken(sourceShader, PjskGeneratedConfig.BrightnessTokens) ||
                        ContainsAnyToken(source.name, PjskGeneratedConfig.BrightnessTokens);
                    material.SetFloat("_BloomEmitScale", isBrightnessAdd ? 0.5f : 0f);
                    if (material.HasProperty("_BloomDstBlend"))
                    {
                        // In `shader/live`, `rtSeparateBlend = False`, so additive Brightness/* shaders
                        // use `Blend One One` / `Blend SrcAlpha One` on SV_Target2 too (accumulating bloom).
                        material.SetFloat("_BloomDstBlend", 1f);
                    }
                }
                if (material.HasProperty("_ZTest"))
                {
                    float zTest = Mathf.Clamp(Mathf.Round(props.GetFloat("_ZTest", 4f)), 0f, 8f);
                    material.SetFloat("_ZTest", zTest <= 0.5f ? 4f : zTest);
                }
            }
            else if (transparent)
            {
                bool selfLitTrans = isProgrammableBrightness ||
                                    ContainsAnyToken(sourceShader, PjskGeneratedConfig.BrightnessTokens) ||
                                    ContainsAnyToken(source.name, PjskGeneratedConfig.BrightnessTokens);
                if (material.HasProperty("_SelfLit"))
                {
                    material.SetFloat("_SelfLit", selfLitTrans ? 1f : 0f);
                }
                if (material.HasProperty("_BloomSrcBlend"))
                {
                    material.SetFloat("_BloomSrcBlend", (selfLitTrans && intensity > 0.01f) ? 5f : 0f);
                }
                bool unlitTrans = !selfLitTrans &&
                                  lightMap == null &&
                                  sourceShader.IndexOf("Stage/LightMap", StringComparison.OrdinalIgnoreCase) < 0;
                if (material.HasProperty("_Unlit"))
                {
                    material.SetFloat("_Unlit", unlitTrans ? 1f : 0f);
                }
                if (sekaiProgMultiply && material.HasProperty("_BlendSrc") && material.HasProperty("_BlendDst"))
                {
                    material.SetFloat("_BlendSrc", sekaiBlendSrc);
                    material.SetFloat("_BlendDst", sekaiBlendDst);
                }
                if (material.HasProperty("_ZTest"))
                {
                    float zTest = Mathf.Clamp(Mathf.Round(props.GetFloat("_ZTest", 4f)), 0f, 8f);
                    material.SetFloat("_ZTest", zTest <= 0.5f ? 4f : zTest);
                }
            }
            else
            {
                bool selfLit = isMonitor ||
                               ContainsAnyToken(sourceShader, PjskGeneratedConfig.BrightnessTokens) ||
                               ContainsAnyToken(source.name, PjskGeneratedConfig.BrightnessTokens);
                if (material.HasProperty("_SelfLit"))
                {
                    material.SetFloat("_SelfLit", selfLit ? 1f : 0f);
                }

                bool unlitStage = !selfLit && (
                    sourceShader.IndexOf("CameraProp", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    sourceShader.IndexOf("Default/Texture", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    sourceShader.IndexOf("Stage/Texture", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    sourceShader.IndexOf("Unlit", StringComparison.OrdinalIgnoreCase) >= 0);
                if (material.HasProperty("_Unlit"))
                {
                    material.SetFloat("_Unlit", unlitStage ? 1f : 0f);
                }

                if (material.HasProperty("_Cull"))
                {
                    float defaultCull = (
                        sourceShader.IndexOf("Texture", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        sourceShader.IndexOf("Reflection", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        sourceShader.IndexOf("SphereMap", StringComparison.OrdinalIgnoreCase) >= 0) ? 0f : 2f;
                    float cull = Mathf.Clamp(Mathf.Round(props.GetFloat("_Cull", defaultCull)), 0f, 2f);
                    material.SetFloat("_Cull", cull);
                }

                // Specialized opaque stage modes inside ProSek/Stage:
                //   LightMap-Emission, SphereMap, Penlight/FixedPenlight/Psylium, LightMap-Reflection
                bool isEmissionBlend = string.Equals(sourceShader, "Sekai/Live/Stage/LightMap-Emission", StringComparison.OrdinalIgnoreCase);
                if (isEmissionBlend && material.HasProperty("_HasEmissionBlend"))
                {
                    material.SetFloat("_HasEmissionBlend", 1f);
                    material.SetFloat("_LightIntensityMin", props.GetFloat("_LightIntensityMin", 0f));
                    material.SetFloat("_LightIntensityMax", props.GetFloat("_LightIntensityMax", 1f));
                }

                bool isSphereMap = string.Equals(sourceShader, "Sekai/Live/Brightness/SphereMap", StringComparison.OrdinalIgnoreCase);
                if (isSphereMap && material.HasProperty("_IsSphereMap"))
                {
                    material.SetFloat("_IsSphereMap", 1f);
                }

                bool isPenlight =
                    string.Equals(sourceShader, "Sekai/Live/Brightness/Penlight", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(sourceShader, "Sekai/Live/Brightness/FixedPenlight", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(sourceShader, "Sekai/Live/Brightness/Psylium", StringComparison.OrdinalIgnoreCase);
                if (isPenlight && material.HasProperty("_IsPenlight"))
                {
                    material.SetFloat("_IsPenlight", 1f);
                }

                if (isReflectionFloor && material.HasProperty("_HasReflection"))
                {
                    material.SetFloat("_HasReflection", 1f);
                    float reflMode = props.GetFloat("_ReflectionMode", 0f);
                    material.SetFloat("_ReflectionMode", reflMode);
                    material.SetFloat("_Smoothness", props.GetFloat("_Smoothness", 0.35f));
                    Texture noiseTex = props.GetTexture(new[] { "_NoiseTex" });
                    if (noiseTex != null)
                    {
                        material.SetTexture("_NoiseTex", noiseTex);
                        CopyTexTransform(source, props, new[] { "_NoiseTex" }, material, "_NoiseTex");
                    }
                    material.SetFloat("_DistortionPower", props.GetFloat("_DistortionPower", 0.05f));
                    material.SetFloat("_MoveSpeedX", props.GetFloat("_MoveSpeedX", 0f));
                    material.SetFloat("_MoveSpeedY", props.GetFloat("_MoveSpeedY", 0f));
                    material.SetFloat("_WaterBrightness", props.GetFloat("_Brightness", 0.5f));
                    material.SetVector("_LightDir", props.GetVector("_LightDir", new Vector4(0f, 1f, 0f, 0f)));
                    material.SetFloat("_UsePolarUV", props.GetFloat("_UsePolarUV", 0f));
                    material.SetVector("_CenterPos", props.GetVector("_CenterPos", new Vector4(0.5f, 0.5f, 0f, 0f)));
                    material.SetFloat("_RadialScale", props.GetFloat("_RadialScale", 1f));
                    material.SetFloat("_RadialSpreadSpeed", props.GetFloat("_RadialSpreadSpeed", 0f));
                    material.SetFloat("_RotationSpeed", props.GetFloat("_RotationSpeed", 0f));
                    material.SetFloat("_WaterSurfaceTime", props.GetFloat("_WaterSurfaceTime", 0f));
                    CopyTexTransform(source, props, SubTexProps, material, "_SubTex");
                }

                material.SetFloat("_Mode", (faceOverlay || isCutout) ? 1f : 0f);
            }

            if (material.HasProperty("_Cutoff"))
            {
                float defaultCutoff = faceOverlay ? 0.05f : (isCutout ? 0.5f : (sekaiProgMultiply ? 0f : 0.01f));
                material.SetFloat("_Cutoff", sekaiProgMultiply ? 0f : props.GetFloat("_Cutoff", defaultCutoff));
            }
            if (material.HasProperty("_VertexColor"))
            {
                material.SetFloat("_VertexColor", character ? 0f : 1f);
            }
            if (material.HasProperty("_UseUv2"))
            {
                material.SetFloat("_UseUv2", meshHasUv2 ? 1f : 0f);
            }
            if (material.HasProperty("_UseUv3"))
            {
                material.SetFloat("_UseUv3", meshHasUv3 ? 1f : 0f);
            }

            if (source.renderQueue >= 0 && (additive || transparent))
            {
                material.renderQueue = source.renderQueue;
            }

            return material;
        }

        private static int ClassifyStageFxMode(bool character, string sourceShader)
        {
            if (character || string.IsNullOrEmpty(sourceShader)) return 0;
            if (string.Equals(sourceShader, "Sekai/Live/Brightness/Billboard-Add", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(sourceShader, "Sekai/Live/Brightness/Billboard-Transparent", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(sourceShader, "Sekai/Live/Flare/Billboard-Add", StringComparison.OrdinalIgnoreCase))
            {
                return 1;
            }
            if (string.Equals(sourceShader, "Sekai/Live/Default/CrossLightFlare", StringComparison.OrdinalIgnoreCase))
            {
                return 2;
            }
            if (string.Equals(sourceShader, "Sekai/Live/Brightness/RimDark-Add", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(sourceShader, "Sekai/Live/Brightness/RimDark-Transparent", StringComparison.OrdinalIgnoreCase))
            {
                return 3;
            }
            if (string.Equals(sourceShader, "Sekai/Live/Specular/Transparent", StringComparison.OrdinalIgnoreCase))
            {
                return 4;
            }
            if (string.Equals(sourceShader, "Sekai/Live/Default/ColorMap-Smoke", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(sourceShader, "Sekai/Live/Default/ColorMap-Add-Smoke", StringComparison.OrdinalIgnoreCase))
            {
                return 5;
            }
            if (string.Equals(sourceShader, "Sekai/Live/Default/ColorMap-Mask-Distortion", StringComparison.OrdinalIgnoreCase))
            {
                return 6;
            }
            if (string.Equals(sourceShader, "Sekai/Live/Default/Soft-Transparent", StringComparison.OrdinalIgnoreCase))
            {
                return 7;
            }
            if (string.Equals(sourceShader, "Sekai/Live/Particle/Uber-Opaque", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(sourceShader, "Sekai/Live/Particle/Uber-Transparent", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(sourceShader, "Sekai/Live/Particle/Uber-Brightness", StringComparison.OrdinalIgnoreCase))
            {
                return 8;
            }
            return 0;
        }

        private static Material BuildStageFxMaterial(
            Material source,
            SourceProps props,
            string sourceShader,
            Texture main,
            Color tint,
            int fxMode,
            bool hasSekaiBlend,
            float sekaiBlendSrc,
            float sekaiBlendDst,
            bool meshHasUv2,
            bool meshHasUv3,
            bool meshHasUv4)
        {
            var mat = new Material(StageFx) { name = source.name + "_prosek" };
            mat.SetFloat("_FxMode", fxMode);
            mat.SetFloat("_UseUv2", meshHasUv2 ? 1f : 0f);
            mat.SetFloat("_UseUv3", meshHasUv3 ? 1f : 0f);
            mat.SetFloat("_UseUv4", meshHasUv4 ? 1f : 0f);
            mat.SetFloat("_VertexColor", 1f);

            bool shaderAdd =
                sourceShader.EndsWith("-Add", StringComparison.OrdinalIgnoreCase) ||
                sourceShader.IndexOf("-Add-", StringComparison.OrdinalIgnoreCase) >= 0 ||
                fxMode == 2;
            bool progAdd = hasSekaiBlend && Mathf.Approximately(sekaiBlendDst, 1f);
            bool progOpaque = hasSekaiBlend && Mathf.Approximately(sekaiBlendSrc, 1f) && Mathf.Approximately(sekaiBlendDst, 0f);
            bool uberOpaque = string.Equals(sourceShader, "Sekai/Live/Particle/Uber-Opaque", StringComparison.OrdinalIgnoreCase);
            bool isAdditive = !uberOpaque && !progOpaque && (shaderAdd || progAdd || Mathf.Approximately(props.GetFloat("_BlendMode", 0f), 1f));
            bool isBrightness = sourceShader.IndexOf("Brightness", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                sourceShader.IndexOf("Flare", StringComparison.OrdinalIgnoreCase) >= 0;

            float blendSrc = isAdditive ? 1f : ((uberOpaque || progOpaque) ? 1f : (hasSekaiBlend ? sekaiBlendSrc : 5f));
            float blendDst = isAdditive ? 1f : ((uberOpaque || progOpaque) ? 0f : (hasSekaiBlend ? sekaiBlendDst : 10f));
            float zWrite = (uberOpaque || progOpaque) ? 1f : props.GetFloat("_ZWrite", 0f);
            float zTest = Mathf.Clamp(Mathf.Round(props.GetFloat("_ZTest", 4f)), 0f, 8f);
            if (zTest <= 0.5f) zTest = 4f;
            float cull = Mathf.Clamp(Mathf.Round(props.GetFloat("_Cull", 0f)), 0f, 2f);

            mat.SetFloat("_IsAdditive", isAdditive ? 1f : 0f);
            mat.SetFloat("_BlendSrc", blendSrc);
            mat.SetFloat("_BlendDst", blendDst);
            mat.SetFloat("_BloomSrcBlend", isAdditive ? 1f : (isBrightness ? 5f : 0f));
            mat.SetFloat("_BloomDstBlend", isAdditive ? 1f : 10f);
            mat.SetFloat("_BloomEmitScale", isBrightness ? 0.5f : 0f);
            mat.SetFloat("_ZWrite", zWrite > 0.5f ? 1f : 0f);
            mat.SetFloat("_ZTest", zTest);
            mat.SetFloat("_Cull", cull);
            mat.SetFloat("_Intensity", props.GetFloat("_Intensity", 1f));

            if (fxMode == 2)
            {
                // CrossLightFlare uses _BaseLightTex and _BaseLightTint
                Texture baseLight = props.GetTexture(new[] { "_BaseLightTex", "_MainTex" }) ?? main;
                mat.SetTexture("_MainTex", baseLight);
                CopyTexTransform(source, props, new[] { "_BaseLightTex", "_MainTex" }, mat, "_MainTex");
                mat.SetColor("_Color", props.GetColor("_BaseLightTint", tint));
            }
            else if (fxMode == 6)
            {
                // ColorMap-Mask-Distortion: _NoiseTex -> _MainTex, _MaskTex -> _ColorTex, _MaskDistortionTex -> _SubTex, _NoiseDistortionTex
                Texture noiseTex = props.GetTexture(new[] { "_NoiseTex", "_MainTex" }) ?? main;
                Texture maskTex = props.GetTexture(new[] { "_MaskTex" });
                Texture maskDist = props.GetTexture(new[] { "_MaskDistortionTex" });
                Texture noiseDist = props.GetTexture(new[] { "_NoiseDistortionTex" });
                mat.SetTexture("_MainTex", noiseTex);
                CopyTexTransform(source, props, new[] { "_NoiseTex", "_MainTex" }, mat, "_MainTex");
                if (maskTex != null)
                {
                    mat.SetTexture("_ColorTex", maskTex);
                    mat.SetFloat("_HasColorTex", 1f);
                    CopyTexTransform(source, props, new[] { "_MaskTex" }, mat, "_ColorTex");
                }
                if (maskDist != null)
                {
                    mat.SetTexture("_SubTex", maskDist);
                    mat.SetFloat("_HasSubTex", 1f);
                    CopyTexTransform(source, props, new[] { "_MaskDistortionTex" }, mat, "_SubTex");
                }
                if (noiseDist != null)
                {
                    mat.SetTexture("_NoiseDistortionTex", noiseDist);
                    mat.SetFloat("_HasNoiseDistortionTex", 1f);
                    CopyTexTransform(source, props, new[] { "_NoiseDistortionTex" }, mat, "_NoiseDistortionTex");
                }
                mat.SetColor("_Color", props.GetColor("_MainColor", tint));
                mat.SetVector("_MaskDistortionSpeed", props.GetVector("_MaskDistortionSpeed", Vector4.zero));
                mat.SetFloat("_MaskDistortionAmount", props.GetFloat("_MaskDistortionAmount", 0f));
                mat.SetVector("_NoiseSpeed", props.GetVector("_NoiseSpeed", Vector4.zero));
                mat.SetVector("_NoiseDistortionSpeed", props.GetVector("_NoiseDistortionSpeed", Vector4.zero));
                mat.SetFloat("_NoiseDistortionAmount", props.GetFloat("_NoiseDistortionAmount", 0f));
                Vector4 soft = props.GetVector("_Soft", new Vector4(0f, 0f, 1f, 0f));
                if (soft.sqrMagnitude < 1e-6f) soft = new Vector4(0f, 0f, 1f, 0f);
                mat.SetVector("_Soft", soft);
            }
            else
            {
                mat.mainTexture = main;
                CopyTexTransform(source, props, new[] { "_MainTex" }, mat, "_MainTex");
                Texture colorTex = props.GetTexture(ColorMapProps);
                if (colorTex != null)
                {
                    mat.SetTexture("_ColorTex", colorTex);
                    mat.SetFloat("_HasColorTex", 1f);
                    CopyTexTransform(source, props, ColorMapProps, mat, "_ColorTex");
                }
                Texture subTex = props.GetTexture(SubTexProps);
                if (subTex != null)
                {
                    mat.SetTexture("_SubTex", subTex);
                    mat.SetFloat("_HasSubTex", 1f);
                    CopyTexTransform(source, props, SubTexProps, mat, "_SubTex");
                }
                mat.SetColor("_Color", tint);
                mat.SetFloat("_Scale", props.GetFloat("_Scale", 1f));
                mat.SetFloat("_FloatMeshDist", props.GetFloat("_FloatMeshDist", 0f));
                mat.SetFloat("_SpecularPower", props.GetFloat("_SpecularPower", 16f));
                mat.SetVector("_MoveVector", props.GetVector("_MoveVector", Vector4.zero));
                Vector4 soft = props.GetVector("_Soft", new Vector4(0f, 0f, 1f, 0f));
                if (soft.sqrMagnitude < 1e-6f) soft = new Vector4(0f, 0f, 1f, 0f);
                mat.SetVector("_Soft", soft);
            }

            if (uberOpaque || progOpaque)
            {
                mat.renderQueue = 2000;
            }
            else if (source.renderQueue >= 0)
            {
                mat.renderQueue = source.renderQueue;
            }
            return mat;
        }

        private static void CopyTexTransform(Material source, SourceProps props, string[] candidates, Material dest, string destProp)
        {
            if (candidates == null) return;
            foreach (string name in candidates)
            {
                if (!props.Textures.Contains(name) && !source.HasProperty(name)) continue;
                try
                {
                    if (source.GetTexture(name) != null)
                    {
                        dest.SetTextureScale(destProp, source.GetTextureScale(name));
                        dest.SetTextureOffset(destProp, source.GetTextureOffset(name));
                        return;
                    }
                }
                catch (Exception)
                {
                }
            }
        }

        private static float ResolveMode(Material source, string shaderName, float matMode, bool hasBlendProps)
        {
            if (shaderName.IndexOf("Cutout", StringComparison.OrdinalIgnoreCase) >= 0 ||
                source.name.IndexOf("Cutout", StringComparison.OrdinalIgnoreCase) >= 0 ||
                (hasBlendProps && matMode >= 0.5f && matMode < 1.5f))
            {
                return 1f;
            }
            if (shaderName.IndexOf("Transparent", StringComparison.OrdinalIgnoreCase) >= 0 ||
                shaderName.IndexOf("Alpha", StringComparison.OrdinalIgnoreCase) >= 0 ||
                (hasBlendProps && matMode >= 2.5f))
            {
                return 2f;
            }
            return 0f;
        }
    }
}
