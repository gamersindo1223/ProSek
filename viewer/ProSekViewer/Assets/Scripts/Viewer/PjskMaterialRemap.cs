using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProSek.Viewer
{
    /// <summary>
    /// Replaces the game's shaders with local substitutes.
    ///
    /// Project Sekai ships its shaders precompiled for Android with the source
    /// stripped, so a desktop build cannot run them. The materials themselves use
    /// the standard Unity property set, so the substitute shaders read the same
    /// textures and colours and the stage still renders with its real artwork.
    /// </summary>
    public static class PjskMaterialRemap
    {
        private static Shader _opaque;
        private static Shader _additive;

        /// <summary>Global shader colour that scales stage albedo; see ProSek/Stage.</summary>
        public const string AmbientProperty = "_Ambient";

        /// <summary>
        /// Stage brightness as a grey scale. Kept as a float for the editor tools
        /// and the simple cases; the light timeline sets a full colour instead.
        /// </summary>
        public static float Ambient
        {
            get
            {
                Color c = AmbientColor;
                return (c.r + c.g + c.b) / 3f;
            }
            set => AmbientColor = new Color(value, value, value, 1f);
        }

        /// <summary>Colour multiplier applied to every stage surface.</summary>
        public static Color AmbientColor
        {
            get => Shader.GetGlobalColor(AmbientProperty);
            set => Shader.SetGlobalColor(AmbientProperty, value);
        }

        public static Shader Opaque => _opaque != null ? _opaque : _opaque = Shader.Find("ProSek/Stage");
        public static Shader Additive => _additive != null ? _additive : _additive = Shader.Find("ProSek/StageAdd");

        /// <summary>
        /// Give the substitute shader its default brightness. The shader multiplies
        /// albedo by the <c>_Ambient</c> global, and an unset global reads as zero,
        /// which renders every opaque surface black - the stage then looks like an
        /// empty viewport even though it is drawing.
        /// </summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void InitializeGlobals()
        {
            AmbientColor = Color.white;
        }

        private static readonly string[] TextureProps = { "_MainTex", "_BaseMap", "_BaseColorMap" };
        private static readonly string[] LightMapProps = { "_LightMapTex", "_LightMap", "_BakedLightMap" };
        private static readonly string[] EmissionProps = { "_EmissionTex", "_EmissionMap" };

        /// <summary>
        /// Swap every unsupported shader under <paramref name="root"/> for a substitute.
        /// <paramref name="character"/> says whether the subtree is a character model:
        /// its vertex colours are shading masks rather than tint, and the caller
        /// knows that with certainty while the material names only hint at it.
        /// </summary>
        public static int Apply(GameObject root, bool? character = null)
        {
            int replaced = 0;
            foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                Material[] materials = renderer.sharedMaterials;
                bool changed = false;
                for (int i = 0; i < materials.Length; i++)
                {
                    Material source = materials[i];
                    if (source == null)
                    {
                        continue;
                    }
                    if (source.shader != null && source.shader.isSupported && !IsGameShader(source.shader.name))
                    {
                        continue;
                    }
                    materials[i] = Convert(source, character);
                    changed = true;
                    replaced++;
                }
                if (changed)
                {
                    renderer.sharedMaterials = materials;
                }
            }
            return replaced;
        }

        private static bool IsGameShader(string name)
        {
            return name.StartsWith("Sekai/", StringComparison.Ordinal) ||
                   name.StartsWith("Sandbox/", StringComparison.Ordinal);
        }

        private static Material Convert(Material source, bool? knownCharacter)
        {
            // In a player build the game's shaders are absent, so source.shader is
            // null and its name is empty. Everything below therefore has to work
            // from what the material itself still carries: its own name and the
            // names of the textures it references.
            string sourceShader = source.shader != null ? source.shader.name : string.Empty;
            Texture main = FindTexture(source, TextureProps);
            string mainName = main != null ? main.name : string.Empty;

            bool character = knownCharacter ?? (
                sourceShader.IndexOf("Character", StringComparison.OrdinalIgnoreCase) >= 0 ||
                source.name.IndexOf("chr", StringComparison.OrdinalIgnoreCase) >= 0 ||
                mainName.StartsWith("tex_chr", StringComparison.OrdinalIgnoreCase));

            bool additive = sourceShader.EndsWith("Add", StringComparison.Ordinal) ||
                            sourceShader.Contains("Additive") ||
                            source.name.IndexOf("Add", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            // `mtl_chr_ehl_*` is the eye-highlight overlay: a black
                            // texture with white sparkles. Opaque it paints the
                            // iris black, which is why characters looked like they
                            // had empty eyes. Additively the black vanishes.
                            source.name.IndexOf("ehl", StringComparison.OrdinalIgnoreCase) >= 0;

            // Layered face parts (eyes, lashes, brows, mouth) draw over the face
            // with a texture whose outside is transparent. Drawing them opaque
            // puts a black patch over the eyes, so they clip instead. Their
            // material names are the only signal a player build still carries.
            // A material's own blend state survives in the bundle even when its
            // shader does not, and it is a far better signal than the name. The
            // stage's light cards are called `light1`, `flarelight1` and
            // `spotlight1`, carry no "Add" anywhere, and so were drawn opaque -
            // which turns a beam sprite's black surround into a solid white slab
            // across the view. `_ZWrite 0` with `_SrcBlend 1` (One) and
            // `_DstBlend 10` (OneMinusSrcAlpha) or `1` (One) is the signature of a
            // transparent additive card in Unity's Standard-style materials.
            float srcBlend = FindFloat(source, "_SrcBlend", 1f);
            float dstBlend = FindFloat(source, "_DstBlend", 0f);
            float zWrite = FindFloat(source, "_ZWrite", 1f);
            bool glowCard = !character &&
                            zWrite < 0.5f &&
                            srcBlend > 0.5f && srcBlend < 1.5f &&
                            (Mathf.Approximately(dstBlend, 1f) || Mathf.Approximately(dstBlend, 10f));
            additive = additive || glowCard;

            bool faceOverlay = character && (
                source.name.IndexOf("eye", StringComparison.OrdinalIgnoreCase) >= 0 ||
                source.name.IndexOf("lash", StringComparison.OrdinalIgnoreCase) >= 0 ||
                source.name.IndexOf("brow", StringComparison.OrdinalIgnoreCase) >= 0 ||
                source.name.IndexOf("mouth", StringComparison.OrdinalIgnoreCase) >= 0);

            if (faceOverlay)
            {
                LogSourceProperties(source);
            }

            Shader target = additive ? Additive : Opaque;
            if (target == null)
            {
                target = Shader.Find("Standard");
            }
            if (target == null)
            {
                // Both substitutes live in Assets/Shaders and are pinned into the
                // build; reaching here means the pin was skipped, and saying so is
                // far more useful than the null the Material constructor reports.
                throw new InvalidOperationException(
                    "substitute shader 'ProSek/Stage' is missing from this build; " +
                    "run ProSekTools.PinShaders or add it to Always Included Shaders");
            }

            var material = new Material(target) { name = source.name + "_prosek" };

            // Everything is read from the source without asking HasProperty first.
            // A material whose shader is missing (every game material, in a player
            // build) reports an empty property table, so guarded reads return
            // nothing and the substitute ends up with a white albedo - which is
            // exactly how a character turns neon green. The reads are wrapped so a
            // genuinely absent property is just a miss.
            material.mainTexture = main;
            material.color = FindColor(source, "_Color", Color.white);

            material.SetTexture("_LightMapTex", FindTexture(source, LightMapProps));
            material.SetTexture("_EmissionTex", FindTexture(source, EmissionProps));
            // Additive materials multiply by the emission colour, so a black
            // default would switch the glow off entirely. Their textures carry
            // the glow in RGB, so white leaves them as authored - and a material
            // that explicitly authors black there is relying on an HDR term the
            // game's shader adds, which the substitute cannot recover.
            Color emission = FindColor(source, "_EmissionColor", additive ? Color.white : Color.black);
            if (additive && emission.maxColorComponent < 0.01f)
            {
                emission = Color.white;
            }
            material.SetColor("_EmissionColor", emission);
            material.SetFloat("_Intensity", FindFloat(source, "_Intensity", 1f));
            // These sprites ship as ASTC_RGB_6x6 or with alpha pinned at 255, so
            // their shape is only in the RGB channels and the shader has to
            // rebuild an alpha from luminance.
            material.SetFloat("_AlphaFromLuma", glowCard ? 1f : 0f);
            material.SetFloat("_Metallic", FindFloat(source, "_Metallic", 0f));
            material.SetFloat("_Glossiness", FindFloat(source, "_Glossiness", 0.4f));
            material.SetFloat("_Cutoff", FindFloat(source, "_Cutoff", 0.01f));
            if (!additive)
            {
                material.SetFloat("_Mode", faceOverlay ? 1f : ResolveMode(source, sourceShader));
            }

            // Character shaders store shading masks in the vertex colour stream;
            // multiplying them into albedo tints the model instead of shading it.
            material.SetFloat("_VertexColor", character ? 0f : 1f);

            return material;
        }

        private static readonly HashSet<string> Logged = new HashSet<string>();

        /// <summary>
        /// Report the texture property names a game material still carries. The
        /// shader is absent in a player build, so this is the only way to learn
        /// whether a face part keeps its transparency in a separate mask texture
        /// or in the main texture's alpha channel.
        /// </summary>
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

        private static float ResolveMode(Material source, string shaderName)
        {
            if (shaderName.IndexOf("Cutout", StringComparison.OrdinalIgnoreCase) >= 0)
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
            // The game's shaders ship without a property table, so HasProperty is
            // always false for them and cannot be used as a guard. GetTexture still
            // resolves the value from the material's own property sheet, so it is
            // called directly and a missing property is caught instead.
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
                    // A property the substitute does not know about is not fatal.
                }
            }
            return null;
        }

        private static Color FindColor(Material material, string name, Color fallback)
        {
            try
            {
                return material.HasProperty(name) ? material.GetColor(name) : fallback;
            }
            catch (Exception)
            {
                return fallback;
            }
        }

        private static float FindFloat(Material material, string name, float fallback)
        {
            try
            {
                return material.HasProperty(name) ? material.GetFloat(name) : fallback;
            }
            catch (Exception)
            {
                return fallback;
            }
        }
    }
}
