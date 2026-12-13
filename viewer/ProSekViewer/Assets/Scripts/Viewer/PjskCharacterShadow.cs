using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ProSek.Viewer
{
    /// <summary>
    /// Renders projected / directional floor shadow quads beneath active dancers, driven by
    /// <see cref="Sekai.LivePerformance.CharacterShadowTrack"/> / <see cref="Sekai.LivePerformance.CharacterShadowClip"/>
    /// (with smooth foot-height alpha attenuation when <c>isAdjustShadow</c> is enabled).
    /// </summary>
    public sealed class PjskCharacterShadowRig
    {
        public sealed class ShadowClipData
        {
            public double Start;
            public double End;
            public float Width;
            public float Height;
            public Color Color;
            public Texture CustomTexture;
            public bool IsAdjustShadow;
        }

        private sealed class ActorShadowEntry
        {
            public GameObject Quad;
            public Material Material;
            public Transform HipTransform;
            public Transform LeftFoot;
            public Transform RightFoot;
            public bool IsAdjustShadowAlpha;
            public readonly List<ShadowClipData> Clips = new List<ShadowClipData>();
        }

        private GameObject _root;
        private Mesh _quadMesh;
        private Texture2D _softOvalTex;
        private readonly Dictionary<GameObject, ActorShadowEntry> _entries = new Dictionary<GameObject, ActorShadowEntry>();

        public void RegisterActor(
            GameObject actorRoot,
            Animator animator,
            List<ShadowClipData> clips,
            bool isAdjustShadowAlpha)
        {
            if (actorRoot == null || clips == null || clips.Count == 0)
            {
                return;
            }
            EnsureSharedResources();
            Shader sh = Shader.Find("ProSek/CharacterShadow");
            if (sh == null || !sh.isSupported)
            {
                return;
            }

            if (_root == null)
            {
                _root = new GameObject("ProSekCharacterShadows") { hideFlags = HideFlags.HideAndDontSave };
            }

            var mat = new Material(sh)
            {
                name = $"CharShadowMat_{actorRoot.name}",
                mainTexture = _softOvalTex,
                hideFlags = HideFlags.HideAndDontSave,
            };

            var quad = new GameObject($"CharShadow_{actorRoot.name}") { hideFlags = HideFlags.HideAndDontSave };
            quad.transform.SetParent(_root.transform, false);
            MeshFilter mf = quad.AddComponent<MeshFilter>();
            mf.sharedMesh = _quadMesh;
            MeshRenderer mr = quad.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.lightProbeUsage = LightProbeUsage.Off;
            mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
            mr.allowOcclusionWhenDynamic = false;
            quad.SetActive(false);

            Transform hips = null;
            Transform leftFoot = null;
            Transform rightFoot = null;
            if (animator != null && animator.isHuman)
            {
                hips = animator.GetBoneTransform(HumanBodyBones.Hips);
                leftFoot = animator.GetBoneTransform(HumanBodyBones.LeftFoot);
                rightFoot = animator.GetBoneTransform(HumanBodyBones.RightFoot);
            }
            if (hips == null)
            {
                hips = FindTransformByName(actorRoot.transform, "Hip");
            }

            var entry = new ActorShadowEntry
            {
                Quad = quad,
                Material = mat,
                HipTransform = hips,
                LeftFoot = leftFoot,
                RightFoot = rightFoot,
                IsAdjustShadowAlpha = isAdjustShadowAlpha,
            };
            entry.Clips.AddRange(clips);
            _entries[actorRoot] = entry;
        }

        public void UpdateActor(GameObject actorRoot, bool actorVisible, float localTime, float floorY = 0f)
        {
            if (actorRoot == null || !_entries.TryGetValue(actorRoot, out ActorShadowEntry entry))
            {
                return;
            }
            if (entry.Quad == null || entry.Material == null)
            {
                return;
            }
            if (!actorVisible)
            {
                if (entry.Quad.activeSelf) entry.Quad.SetActive(false);
                return;
            }

            ShadowClipData active = null;
            for (int i = 0; i < entry.Clips.Count; i++)
            {
                ShadowClipData c = entry.Clips[i];
                if (localTime >= c.Start && localTime <= c.End)
                {
                    active = c;
                    break;
                }
            }
            if (active == null || active.Color.a <= 0.002f)
            {
                if (entry.Quad.activeSelf) entry.Quad.SetActive(false);
                return;
            }

            Vector3 anchor = entry.HipTransform != null ? entry.HipTransform.position : actorRoot.transform.position;
            float footHeight = 0f;
            if (entry.LeftFoot != null && entry.RightFoot != null)
            {
                footHeight = Mathf.Max(0f, Mathf.Min(entry.LeftFoot.position.y, entry.RightFoot.position.y) - floorY - 0.08f);
            }
            else if (entry.HipTransform != null)
            {
                footHeight = Mathf.Max(0f, anchor.y - floorY - 0.90f);
            }

            // Slight directional offset opposite global character light direction
            Vector4 lightDir = Shader.GetGlobalVector("_SekaiDirectionalLight");
            Vector3 shadowShift = Vector3.zero;
            if (lightDir.sqrMagnitude > 0.001f)
            {
                Vector3 ld = new Vector3(lightDir.x, 0f, lightDir.z);
                if (ld.sqrMagnitude > 0.001f)
                {
                    shadowShift = -ld.normalized * (0.08f + footHeight * 0.25f);
                }
            }

            float heightScale = (active.IsAdjustShadow || entry.IsAdjustShadowAlpha)
                ? Mathf.Clamp01(1f - footHeight * 0.65f)
                : 1f;
            float spread = 1f + footHeight * 0.35f;

            float w = Mathf.Clamp(active.Width > 0.01f ? active.Width : 1f, 0.1f, 5f) * 0.45f * spread;
            float h = Mathf.Clamp(active.Height > 0.01f ? active.Height : 1f, 0.1f, 5f) * 0.45f * spread;

            entry.Quad.transform.position = new Vector3(anchor.x + shadowShift.x, floorY + 0.005f, anchor.z + shadowShift.z);
            entry.Quad.transform.rotation = Quaternion.Euler(90f, actorRoot.transform.eulerAngles.y, 0f);
            entry.Quad.transform.localScale = new Vector3(w, h, 1f);

            entry.Material.mainTexture = active.CustomTexture != null ? active.CustomTexture : _softOvalTex;
            entry.Material.SetColor("_Color", active.Color);
            entry.Material.SetFloat("_Alpha", heightScale);
            if (!entry.Quad.activeSelf)
            {
                entry.Quad.SetActive(true);
            }
        }

        public void Clear()
        {
            foreach (ActorShadowEntry e in _entries.Values)
            {
                if (e.Quad != null) Object.Destroy(e.Quad);
                if (e.Material != null) Object.Destroy(e.Material);
            }
            _entries.Clear();
            if (_root != null)
            {
                Object.Destroy(_root);
                _root = null;
            }
        }

        public void Dispose()
        {
            Clear();
            if (_quadMesh != null)
            {
                Object.Destroy(_quadMesh);
                _quadMesh = null;
            }
            if (_softOvalTex != null)
            {
                Object.Destroy(_softOvalTex);
                _softOvalTex = null;
            }
        }

        private void EnsureSharedResources()
        {
            if (_quadMesh == null)
            {
                _quadMesh = new Mesh { name = "ProSek_CharShadowQuad", hideFlags = HideFlags.HideAndDontSave };
                _quadMesh.vertices = new[]
                {
                    new Vector3(-0.5f, -0.5f, 0f),
                    new Vector3( 0.5f, -0.5f, 0f),
                    new Vector3(-0.5f,  0.5f, 0f),
                    new Vector3( 0.5f,  0.5f, 0f),
                };
                _quadMesh.uv = new[]
                {
                    new Vector2(0f, 0f),
                    new Vector2(1f, 0f),
                    new Vector2(0f, 1f),
                    new Vector2(1f, 1f),
                };
                _quadMesh.triangles = new[] { 0, 2, 1, 2, 3, 1 };
                _quadMesh.RecalculateBounds();
            }

            if (_softOvalTex == null)
            {
                const int size = 64;
                _softOvalTex = new Texture2D(size, size, TextureFormat.RGBA32, false)
                {
                    name = "ProSek_SoftShadowBlob",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                    hideFlags = HideFlags.HideAndDontSave,
                };
                var px = new Color32[size * size];
                float inv = 1f / (size - 1);
                for (int y = 0; y < size; y++)
                {
                    float dy = (y * inv) * 2f - 1f;
                    for (int x = 0; x < size; x++)
                    {
                        float dx = (x * inv) * 2f - 1f;
                        float r2 = dx * dx + dy * dy;
                        float falloff = r2 >= 1f ? 0f : Mathf.Pow(1f - r2, 1.85f);
                        byte a = (byte)Mathf.Clamp(Mathf.RoundToInt(falloff * 255f), 0, 255);
                        px[y * size + x] = new Color32(255, 255, 255, a);
                    }
                }
                _softOvalTex.SetPixels32(px);
                _softOvalTex.Apply(false, false);
            }
        }

        private static Transform FindTransformByName(Transform root, string token)
        {
            if (root == null) return null;
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
            {
                if (t.name.IndexOf(token, System.StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return t;
                }
            }
            return null;
        }
    }
}
