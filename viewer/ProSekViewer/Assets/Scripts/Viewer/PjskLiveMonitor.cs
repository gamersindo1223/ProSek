using System.Collections.Generic;
using UnityEngine;

namespace ProSek.Viewer
{
    /// <summary>
    /// Synchronizes Timeline-animated <see cref="Sekai.Core.LiveMonitor"/> and
    /// <see cref="Sekai.Core.MaterialST"/> MonoBehaviours onto their remapped
    /// <c>ProSek/Monitor</c> and stage materials every frame.
    /// </summary>
    public class PjskLiveMonitorUpdater : MonoBehaviour
    {
        private readonly struct MonitorBinding
        {
            public readonly Sekai.Core.LiveMonitor Monitor;
            public readonly Renderer Renderer;
            public readonly Material[] Materials;

            public MonitorBinding(Sekai.Core.LiveMonitor monitor, Renderer renderer)
            {
                Monitor = monitor;
                Renderer = renderer;
                Materials = renderer != null ? renderer.materials : null;
            }
        }

        private readonly struct MaterialStBinding
        {
            public readonly Sekai.Core.MaterialST St;
            public readonly Renderer Renderer;
            public readonly Material[] Materials;

            public MaterialStBinding(Sekai.Core.MaterialST st, Renderer renderer)
            {
                St = st;
                Renderer = renderer;
                Materials = renderer != null ? renderer.materials : null;
            }
        }

        private readonly List<MonitorBinding> _monitors = new List<MonitorBinding>();
        private readonly List<MaterialStBinding> _materialSts = new List<MaterialStBinding>();

        public int MonitorCount => _monitors.Count;
        public int MaterialStCount => _materialSts.Count;

        public void BindHierarchy(GameObject root)
        {
            if (root == null) return;
            foreach (Sekai.Core.LiveMonitor mon in root.GetComponentsInChildren<Sekai.Core.LiveMonitor>(true))
            {
                if (mon == null) continue;
                Renderer r = mon.GetComponent<Renderer>();
                if (r == null) r = mon.GetComponentInChildren<Renderer>(true);
                if (r != null)
                {
                    _monitors.Add(new MonitorBinding(mon, r));
                }
            }
            foreach (Sekai.Core.MaterialST st in root.GetComponentsInChildren<Sekai.Core.MaterialST>(true))
            {
                if (st == null) continue;
                Renderer r = st.GetComponent<Renderer>();
                if (r != null)
                {
                    _materialSts.Add(new MaterialStBinding(st, r));
                }
            }
        }

        public void ClearBindings()
        {
            _monitors.Clear();
            _materialSts.Clear();
        }

        private void LateUpdate()
        {
            UpdateAll();
        }

        public void UpdateAll()
        {
            for (int i = 0; i < _monitors.Count; i++)
            {
                MonitorBinding b = _monitors[i];
                if (b.Monitor == null || b.Materials == null) continue;
                Sekai.Core.LiveMonitor m = b.Monitor;

                int tx = m.tileX > 0 ? m.tileX : (m.currentTileX > 0 ? m.currentTileX : 1);
                int ty = m.tileY > 0 ? m.tileY : (m.currentTileY > 0 ? m.currentTileY : 1);
                int fps = m.fps > 0 ? m.fps : m.currentFps;
                Vector4 sheetVal = new Vector4(1f / tx, 1f / ty, tx * ty, fps);

                for (int k = 0; k < b.Materials.Length; k++)
                {
                    Material mat = b.Materials[k];
                    if (mat == null) continue;
                    if (m.currentTexture != null && mat.HasProperty("_MainTex"))
                    {
                        mat.SetTexture("_MainTex", m.currentTexture);
                    }
                    else if (m._defaultAnimationTexture != null && mat.HasProperty("_MainTex") && mat.GetTexture("_MainTex") == null)
                    {
                        mat.SetTexture("_MainTex", m._defaultAnimationTexture);
                    }
                    if (mat.HasProperty("_LocalTime")) mat.SetFloat("_LocalTime", m.time);
                    if (mat.HasProperty("_SheetValue")) mat.SetVector("_SheetValue", sheetVal);
                    if (mat.HasProperty("_Brightness")) mat.SetFloat("_Brightness", m.brightness);
                    if (mat.HasProperty("_Fade")) mat.SetFloat("_Fade", m.fade);
                    if (mat.HasProperty("_FadeColor")) mat.SetColor("_FadeColor", m.fadeColor);
                    if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", m.baseColor);
                    if (m.overrideIntensity && mat.HasProperty("_Intensity"))
                    {
                        mat.SetFloat("_Intensity", m.intensity);
                    }
                    if (m.isOverrideBgTextureTilingOffset && mat.HasProperty("_BgTex"))
                    {
                        mat.SetTextureScale("_BgTex", new Vector2(
                            Mathf.Abs(m.bgTexTilingX) > 1e-4f ? m.bgTexTilingX : 1f,
                            Mathf.Abs(m.bgTexTilingY) > 1e-4f ? m.bgTexTilingY : 1f));
                        mat.SetTextureOffset("_BgTex", new Vector2(m.bgTexOffsetX, m.bgTexOffsetY));
                    }
                }
            }

            for (int i = 0; i < _materialSts.Count; i++)
            {
                MaterialStBinding b = _materialSts[i];
                if (b.St == null || b.Materials == null) continue;
                Sekai.Core.MaterialST st = b.St;
                Vector2 scale = new Vector2(
                    Mathf.Abs(st.tilingX) > 1e-5f ? st.tilingX : 1f,
                    Mathf.Abs(st.tilingY) > 1e-5f ? st.tilingY : 1f);
                Vector2 offset = new Vector2(st.offsetX, st.offsetY);
                for (int k = 0; k < b.Materials.Length; k++)
                {
                    Material mat = b.Materials[k];
                    if (mat != null && mat.HasProperty("_MainTex"))
                    {
                        mat.mainTextureScale = scale;
                        mat.mainTextureOffset = offset;
                    }
                }
            }
        }
    }
}
