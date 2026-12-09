using System;
using System.Collections.Generic;
using UnityEngine;
using ProSek.Generated;

namespace ProSek.Viewer
{
    /// <summary>
    /// Replaces the game's Android-precompiled shaders (and Unity's magenta error shader)
    /// with local desktop-compatible substitutes: <c>ProSek/Stage</c> (opaque/cutout),
    /// <c>ProSek/StageTransparent</c> (alpha-blended), and <c>ProSek/StageAdd</c> (additive/glow).
    /// </summary>
    public static class PjskMaterialRemap
    {
        private static Shader _opaque;
        private static Shader _transparent;
        private static Shader _additive;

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

        public static Shader Opaque =>
            _opaque != null ? _opaque : _opaque = Shader.Find(PjskGeneratedConfig.OpaqueSubstituteShader);

        public static Shader Transparent =>
            _transparent != null ? _transparent : _transparent = Shader.Find(PjskGeneratedConfig.TransparentSubstituteShader);

        public static Shader Additive =>
            _additive != null ? _additive : _additive = Shader.Find(PjskGeneratedConfig.AdditiveSubstituteShader);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void InitializeGlobals()
        {
            AmbientColor = Color.white;
        }

        private static string[] TextureProps => PjskGeneratedConfig.AlbedoProperties;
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

        private static Material Convert(Material source, bool? knownCharacter, bool isParticle = false)
        {
            string sourceShader = source.shader != null ? source.shader.name : string.Empty;
            Texture main = FindTexture(source, TextureProps);
            string mainName = main != null ? main.name : string.Empty;

            bool character = knownCharacter ?? (
                ContainsAnyToken(sourceShader, PjskGeneratedConfig.CharacterTokens) ||
                ContainsAnyToken(source.name, PjskGeneratedConfig.CharacterTokens) ||
                ContainsAnyToken(mainName, PjskGeneratedConfig.CharacterTokens));

            Color tint = FindColor(source, "_Color",
                FindColor(source, "_TintColor",
                    FindColor(source, "_BaseColor", Color.white)));

            float srcBlend = FindFloat(source, "_SrcBlend", 1f);
            float dstBlend = FindFloat(source, "_DstBlend", 0f);
            float zWrite = FindFloat(source, "_ZWrite", 1f);
            float matMode = FindFloat(source, "_Mode", 0f);
            bool hasBlendProps = (srcBlend > 0.5f) || (dstBlend > 0.5f) || (matMode > 0.5f);

            bool faceOverlay = character && ContainsAnyToken(source.name, PjskGeneratedConfig.FaceOverlayTokens);
            bool nameAdditive = ContainsAnyToken(sourceShader, PjskGeneratedConfig.AdditiveTokens) ||
                                ContainsAnyToken(source.name, PjskGeneratedConfig.AdditiveTokens);
            bool nameTransparent = ContainsAnyToken(sourceShader, PjskGeneratedConfig.TransparentTokens) ||
                                   ContainsAnyToken(source.name, PjskGeneratedConfig.TransparentTokens);

            // Standard/Sekai alpha-blended transparency:
            //   - SrcAlpha (5) / OneMinusSrcAlpha (10) with ZWrite 0
            //   - Or Mode 3 / Premult (SrcBlend 1, DstBlend 10, ZWrite 0) with explicit partial alpha tint
            //   - Or shader/material name carries transparent tokens (unless opaque ZWrite=1 Mode=0)
            bool blendTransparent = !character && hasBlendProps && zWrite < 0.5f && (
                (Mathf.Approximately(srcBlend, 5f) && Mathf.Approximately(dstBlend, 10f)) ||
                (Mathf.Approximately(srcBlend, 1f) && Mathf.Approximately(dstBlend, 10f) && tint.a < 0.99f));

            bool glowCard = !character && !blendTransparent && !nameTransparent && hasBlendProps &&
                            zWrite < 0.5f &&
                            srcBlend > 0.5f && srcBlend < 1.5f &&
                            (Mathf.Approximately(dstBlend, 1f) || Mathf.Approximately(dstBlend, 10f));

            bool additive = nameAdditive ||
                            glowCard ||
                            (!character && hasBlendProps && zWrite < 0.5f && Mathf.Approximately(dstBlend, 1f));

            bool transparent = !additive && !faceOverlay && (
                blendTransparent ||
                (nameTransparent && (!hasBlendProps || zWrite < 0.5f || matMode >= 1.5f)) ||
                (isParticle && !nameAdditive));

            if (faceOverlay)
            {
                LogSourceProperties(source);
            }

            Shader target = additive ? Additive : (transparent ? Transparent : Opaque);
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
                material.mainTextureScale = source.mainTextureScale;
                material.mainTextureOffset = source.mainTextureOffset;
            }
            catch (Exception)
            {
            }
            material.color = tint;

            material.SetTexture("_LightMapTex", FindTexture(source, LightMapProps));
            material.SetTexture("_EmissionTex", FindTexture(source, EmissionProps));

            Color emission = FindColor(source, "_EmissionColor", additive ? Color.white : Color.black);
            if (additive && emission.maxColorComponent < 0.01f)
            {
                emission = Color.white;
            }
            material.SetColor("_EmissionColor", emission);
            material.SetFloat("_Intensity", FindFloat(source, "_Intensity", 1f));

            if (additive)
            {
                material.SetFloat("_AlphaFromLuma", glowCard ? 1f : 0f);
            }
            else if (!transparent)
            {
                material.SetFloat("_Mode", faceOverlay ? 1f : ResolveMode(source, sourceShader, matMode, hasBlendProps));
            }

            material.SetFloat("_Cutoff", FindFloat(source, "_Cutoff", faceOverlay ? 0.05f : 0.01f));
            material.SetFloat("_VertexColor", (character || isParticle) ? 0f : 1f);

            if (source.renderQueue >= 0 && (additive || transparent))
            {
                material.renderQueue = source.renderQueue;
            }

            return material;
        }

        private static readonly HashSet<string> Logged = new HashSet<string>();

        private static void LogSourceProperties(Material source)
        {
            if (!Logged.Add(source.name))
            {
                return;
            }
            string textures;
            try
            {
                textures = string.Join(",", source.GetTexturePropertyNames());
            }
            catch (Exception)
            {
                textures = "(unavailable)";
            }
            Debug.Log($"[ProSek] source '{source.name}' textures [{textures}]");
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

        private static Texture FindTexture(Material material, string[] names)
        {
            foreach (string name in names)
            {
                try
                {
                    Texture texture = material.GetTexture(name);
                    if (texture != null)
                    {
                        return texture;
                    }
                }
                catch (Exception)
                {
                }
            }
            return null;
        }

        /// <summary>
        /// Reads serialized color properties directly even when the source shader is stripped/missing
        /// (where <c>Material.HasProperty</c> falsely returns <c>false</c>).
        /// </summary>
        private static Color FindColor(Material material, string name, Color fallback)
        {
            try
            {
                if (material.HasProperty(name))
                {
                    return material.GetColor(name);
                }
                Color c = material.GetColor(name);
                // Absent serialized colors read back as (0,0,0,0) when shader has no property table.
                if (c.r == 0f && c.g == 0f && c.b == 0f && c.a == 0f)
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

        /// <summary>
        /// Reads serialized float properties directly even when the source shader is stripped/missing.
        /// </summary>
        private static float FindFloat(Material material, string name, float fallback)
        {
            try
            {
                if (material.HasProperty(name))
                {
                    return material.GetFloat(name);
                }
                string[] savedFloats = material.GetPropertyNames(MaterialPropertyType.Float);
                if (savedFloats != null)
                {
                    for (int i = 0; i < savedFloats.Length; i++)
                    {
                        if (string.Equals(savedFloats[i], name, StringComparison.Ordinal))
                        {
                            return material.GetFloat(name);
                        }
                    }
                    return fallback;
                }
                return fallback;
            }
            catch (Exception)
            {
                return fallback;
            }
        }
    }
}
