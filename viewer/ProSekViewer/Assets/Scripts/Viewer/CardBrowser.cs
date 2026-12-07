using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using ProSek.Core;

namespace ProSek.Viewer
{
    /// <summary>
    /// Card artwork and general bundle Texture2D inspector with channel/alpha modes and PNG export.
    /// </summary>
    public class CardBrowser : MonoBehaviour
    {
        private enum ChannelMode
        {
            Rgba,
            RgbOpaque,
            AlphaOnly,
        }

        private PjskBundleLoader _loader;
        private CardInfo _card;
        private string _title;
        private Texture2D[] _textures = Array.Empty<Texture2D>();
        private Texture2D _alphaPreview;
        private int _index;
        private ChannelMode _channelMode = ChannelMode.Rgba;
        private Vector2 _scroll;
        private string _exportNotice;

        public string LastError { get; private set; }
        public bool HasCard => _textures.Length > 0 || _card != null || !string.IsNullOrEmpty(_title);
        public CardInfo Current => _card;

        public void Initialize(PjskBundleLoader loader)
        {
            _loader = loader;
        }

        public void Show(CardInfo card)
        {
            if (card == null)
            {
                Clear();
                return;
            }
            ShowBundle(card.bundle, $"{card.id}  {card.prefix} ({card.rarity}, {card.attr})", card);
        }

        public void ShowBundle(string bundleName, string title = null, CardInfo card = null)
        {
            Clear();
            _card = card;
            _title = title ?? bundleName;
            if (_loader == null || string.IsNullOrEmpty(bundleName))
            {
                LastError = "no texture bundle specified";
                return;
            }

            try
            {
                AssetBundle bundle = _loader.LoadWithDependencies(bundleName);
                var found = new List<Texture2D>(bundle.LoadAllAssets<Texture2D>());
                found.Sort((a, b) => (b.width * b.height).CompareTo(a.width * a.height));
                _textures = found.ToArray();
                if (_textures.Length == 0)
                {
                    LastError = "bundle held no Texture2D assets";
                }
            }
            catch (Exception e)
            {
                LastError = e.Message;
            }
        }

        public void Clear()
        {
            _card = null;
            _title = null;
            _textures = Array.Empty<Texture2D>();
            _index = 0;
            _exportNotice = null;
            LastError = null;
            if (_alphaPreview != null)
            {
                Destroy(_alphaPreview);
                _alphaPreview = null;
            }
        }

        private Texture2D BuildAlphaPreview(Texture2D src)
        {
            if (_alphaPreview != null)
            {
                Destroy(_alphaPreview);
            }
            int w = Mathf.Max(1, src.width);
            int h = Mathf.Max(1, src.height);
            var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32);
            Graphics.Blit(src, rt);
            RenderTexture prev = RenderTexture.active;
            RenderTexture.active = rt;
            var readable = new Texture2D(w, h, TextureFormat.RGBA32, false);
            readable.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            Color32[] px = readable.GetPixels32();
            for (int i = 0; i < px.Length; i++)
            {
                byte a = px[i].a;
                px[i] = new Color32(a, a, a, 255);
            }
            readable.SetPixels32(px);
            readable.Apply();
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);
            _alphaPreview = readable;
            return _alphaPreview;
        }

        public void Draw(Rect area)
        {
            if (!HasCard)
            {
                GUI.Label(area, "pick a card or texture bundle");
                return;
            }
            if (_textures.Length == 0)
            {
                GUI.Label(area, LastError ?? "no textures in bundle");
                return;
            }

            const float listWidth = 230f;
            var imageArea = new Rect(area.x, area.y, area.width - listWidth - 8f, area.height);
            var listArea = new Rect(area.xMax - listWidth, area.y, listWidth, area.height);

            Texture2D texture = _textures[Mathf.Clamp(_index, 0, _textures.Length - 1)];
            if (_channelMode == ChannelMode.AlphaOnly)
            {
                Texture2D alphaTex = _alphaPreview != null && _alphaPreview.width == texture.width && _alphaPreview.height == texture.height
                    ? _alphaPreview
                    : BuildAlphaPreview(texture);
                GUI.DrawTexture(imageArea, alphaTex, ScaleMode.ScaleToFit, false);
            }
            else
            {
                GUI.DrawTexture(imageArea, texture, ScaleMode.ScaleToFit, _channelMode == ChannelMode.Rgba);
            }

            GUILayout.BeginArea(listArea, GUI.skin.box);
            GUILayout.Label(_title ?? texture.name);
            GUILayout.Label($"{texture.width}x{texture.height}  {texture.format}  mips:{texture.mipmapCount}");

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("RGBA")) { _channelMode = ChannelMode.Rgba; }
            if (GUILayout.Button("RGB")) { _channelMode = ChannelMode.RgbOpaque; }
            if (GUILayout.Button("Alpha"))
            {
                _channelMode = ChannelMode.AlphaOnly;
                BuildAlphaPreview(texture);
            }
            GUILayout.EndHorizontal();

            if (GUILayout.Button("Export PNG"))
            {
                byte[] png = PjskExporter.ReadTexturePng(texture);
                if (png != null)
                {
                    string dir = PjskExporter.DefaultExportDirectory();
                    Directory.CreateDirectory(dir);
                    string outPath = Path.Combine(dir, $"{(string.IsNullOrEmpty(texture.name) ? "texture" : texture.name)}.png");
                    File.WriteAllBytes(outPath, png);
                    _exportNotice = "Saved " + Path.GetFileName(outPath);
                }
            }
            if (!string.IsNullOrEmpty(_exportNotice))
            {
                GUILayout.Label(_exportNotice);
            }

            _scroll = GUILayout.BeginScrollView(_scroll, GUILayout.ExpandHeight(true));
            for (int i = 0; i < _textures.Length; i++)
            {
                string label = string.IsNullOrEmpty(_textures[i].name) ? $"texture {i}" : _textures[i].name;
                if (GUILayout.Button(label + (_index == i ? " *" : string.Empty)))
                {
                    _index = i;
                    if (_alphaPreview != null)
                    {
                        Destroy(_alphaPreview);
                        _alphaPreview = null;
                    }
                }
            }
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }
    }
}
