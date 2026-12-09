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

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void InitializeGlobals()
        {
            ResetLightingGlobals();
        }

        public static void ResetLightingGlobals()
        {
            AmbientColor = Color.white;
            CharAmbientColor = Color.white;
            CharRimColor = new Color(1f, 1f, 1f, 0.55f);
            CharShadowTint = Color.white;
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
        public static int Apply(GameObject root, bool? character = null)
        {
            if (root == null)
            {
                return 0;
            }
            int replaced = 0;
            foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                Material[] materials = renderer.sharedMaterials;
                bool changed = false;
                for (int i = 0; i < materials.Length; i++)
                {
                    Material source = materials[i];
                    if (!NeedsRemap(source))
                    {
                        continue;
                    }
                    materials[i] = Convert(source, character, renderer is ParticleSystemRenderer);
                    changed = true;
                    replaced++;
                }
                if (changed)
                {
                    renderer.sharedMaterials = materials;
                }

                if (renderer is ParticleSystemRenderer psr && NeedsRemap(psr.trailMaterial))
                {
                    psr.trailMaterial = Convert(psr.trailMaterial, character, true);
                    replaced++;
                }
            }
            return replaced;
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

            public bool HasFloat(string name)
            {
                return Floats.Contains(name) || Material.HasProperty(name);
            }
        }

        private static Material Convert(Material source, bool? knownCharacter, bool isParticle = false)
        {
            var props = new SourceProps(source);
            string sourceShader = source.shader != null ? source.shader.name : string.Empty;
            Texture main = props.GetTexture(TextureProps);
            string mainName = main != null ? main.name : string.Empty;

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
                sourceShader.IndexOf("Monitor", StringComparison.OrdinalIgnoreCase) >= 0 ||
                source.name.StartsWith("Brigh_M_", StringComparison.OrdinalIgnoreCase) ||
                source.name.StartsWith("Brigh_S_", StringComparison.OrdinalIgnoreCase));
            bool isReflectionFloor = !character && (
                sourceShader.IndexOf("Reflection", StringComparison.OrdinalIgnoreCase) >= 0 ||
                source.name.IndexOf("reflection", StringComparison.OrdinalIgnoreCase) >= 0);

            bool nameAdditive = ContainsAnyToken(sourceShader, PjskGeneratedConfig.AdditiveTokens) ||
                                ContainsAnyToken(source.name, PjskGeneratedConfig.AdditiveTokens);
            bool nameTransparent = ContainsAnyToken(sourceShader, PjskGeneratedConfig.TransparentTokens) ||
                                   ContainsAnyToken(source.name, PjskGeneratedConfig.TransparentTokens);

            // Project Sekai Brightness light/spotlight/flare billboards carry RGB-only sprites
            // (alpha = 1.0 everywhere, black surround) with Mode=3, ZWrite=0, SrcBlend=1, DstBlend=10.
            // They must render additively with _AlphaFromLuma = 1 so spotlights glow instead of
            // drawing opaque dark rectangles over the stage.
            bool isBrightnessGlow = !character && !isMonitor && !isReflectionFloor && !explicitOpaque && (
                sourceShader.IndexOf("Brightness/Transparent", StringComparison.OrdinalIgnoreCase) >= 0 ||
                sourceShader.IndexOf("Brightness/Billboard", StringComparison.OrdinalIgnoreCase) >= 0 ||
                sourceShader.IndexOf("Brightness/Add", StringComparison.OrdinalIgnoreCase) >= 0 ||
                sourceShader.IndexOf("Default/Add", StringComparison.OrdinalIgnoreCase) >= 0 ||
                sourceShader.IndexOf("ColorMap-Add", StringComparison.OrdinalIgnoreCase) >= 0);

            bool glowCard = !character && !isMonitor && !isReflectionFloor && !explicitOpaque && (
                isBrightnessGlow ||
                (!nameTransparent && hasBlendProps && zWrite < 0.5f &&
                 srcBlend > 0.5f && srcBlend < 1.5f &&
                 (Mathf.Approximately(dstBlend, 1f) || Mathf.Approximately(dstBlend, 10f))));

            bool blendTransparent = !character && !isMonitor && !isReflectionFloor && !explicitOpaque && !glowCard &&
                                    hasBlendProps && zWrite < 0.5f && (
                (Mathf.Approximately(srcBlend, 5f) && Mathf.Approximately(dstBlend, 10f)) ||
                (Mathf.Approximately(srcBlend, 1f) && Mathf.Approximately(dstBlend, 10f) && tint.a < 0.99f));

            bool additive = (!explicitOpaque && !isMonitor && !isReflectionFloor) && (
                glowCard ||
                nameAdditive ||
                (!character && hasBlendProps && zWrite < 0.5f && Mathf.Approximately(dstBlend, 1f)));

            bool transparent = !additive && !faceOverlay && !explicitOpaque && !isMonitor && !isReflectionFloor && (
                blendTransparent ||
                (nameTransparent && (!hasBlendProps || zWrite < 0.5f || matMode >= 1.5f)) ||
                (isParticle && !nameAdditive));

            bool useCharacterToon = character && !additive && !transparent && CharacterToon != null;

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

                float specPower = props.GetFloat("_SpecularPower", 2.5f);
                float rimThreshold = props.GetFloat("_RimThreshold", 0.2f);
                bool isFace = !faceOverlay && (
                    props.GetFloat("_UseFaceSDF", 0f) > 0.5f ||
                    source.name.IndexOf("face", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    source.name.StartsWith("mtl_chr_0", StringComparison.OrdinalIgnoreCase));

                material.SetFloat("_SpecularPower", specPower > 0.01f ? specPower : 1.5f);
                material.SetFloat("_RimThreshold", rimThreshold);
                material.SetFloat("_IsFace", isFace ? 1f : 0f);
                material.SetFloat("_Mode", faceOverlay ? 1f : 0f);
                material.SetFloat("_Cutoff", props.GetFloat("_Cutoff", faceOverlay ? 0.05f : 0.01f));

                float outlineW = faceOverlay
                    ? 0f
                    : Mathf.Clamp(props.GetFloat("_OutlineWidth", 0.0012f), 0.0007f, 0.0020f);
                if (isFace)
                {
                    outlineW = Mathf.Min(outlineW, 0.0008f);
                }
                material.SetFloat("_OutlineWidth", outlineW);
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
            }
            if (material.HasProperty("_ColorTex") && colorTex != null)
            {
                material.SetTexture("_ColorTex", colorTex);
                if (material.HasProperty("_HasColorTex")) material.SetFloat("_HasColorTex", 1f);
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
            if (additive && glowCard)
            {
                intensity = Mathf.Max(intensity, 0.35f);
            }
            if (material.HasProperty("_Intensity"))
            {
                material.SetFloat("_Intensity", intensity);
            }

            if (additive)
            {
                material.SetFloat("_AlphaFromLuma", glowCard ? 1f : 0f);
            }
            else if (!transparent)
            {
                bool selfLit = isMonitor ||
                               ContainsAnyToken(sourceShader, PjskGeneratedConfig.BrightnessTokens) ||
                               ContainsAnyToken(source.name, PjskGeneratedConfig.BrightnessTokens);
                if (material.HasProperty("_SelfLit"))
                {
                    material.SetFloat("_SelfLit", selfLit ? 1f : 0f);
                }
                material.SetFloat("_Mode", faceOverlay ? 1f : ResolveMode(source, sourceShader, matMode, hasBlendProps));
            }

            if (material.HasProperty("_Cutoff"))
            {
                material.SetFloat("_Cutoff", props.GetFloat("_Cutoff", faceOverlay ? 0.05f : 0.01f));
            }
            if (material.HasProperty("_VertexColor"))
            {
                material.SetFloat("_VertexColor", (character || isParticle) ? 0f : 1f);
            }

            if (source.renderQueue >= 0 && (additive || transparent))
            {
                material.renderQueue = source.renderQueue;
            }

            return material;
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
                shaderName.IndexOf("Alpha", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return 2f;
            }
            return 0f;
        }
    }
}
