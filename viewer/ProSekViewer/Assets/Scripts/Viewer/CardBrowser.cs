using System;
using System.Collections.Generic;
using UnityEngine;
using ProSek.Core;

namespace ProSek.Viewer
{
    /// <summary>
    /// Card artwork viewer.
    ///
    /// A card bundle holds several illustrations of the same card - the untrained
    /// art, the trained art and a thumbnail - so they are all collected and the
    /// largest is shown first. Textures come straight out of the game bundle; no
    /// remapping is involved because IMGUI draws them without a material.
    /// </summary>
    public class CardBrowser : MonoBehaviour
    {
        private PjskBundleLoader _loader;
        private CardInfo _card;
        private Texture2D[] _textures = Array.Empty<Texture2D>();
        private int _index;
        private Vector2 _scroll;

        public string LastError { get; private set; }
        public bool HasCard => _card != null;
        public CardInfo Current => _card;

        public void Initialize(PjskBundleLoader loader)
        {
            _loader = loader;
        }

        /// <summary>Load a card's artwork, replacing whatever was shown before.</summary>
        public void Show(CardInfo card)
        {
            Clear();
            _card = card;
            if (card == null || _loader == null)
            {
                return;
            }
            if (string.IsNullOrEmpty(card.bundle))
            {
                LastError = "card has no bundle";
                return;
            }

            try
            {
                AssetBundle bundle = _loader.LoadWithDependencies(card.bundle);
                var found = new List<Texture2D>(bundle.LoadAllAssets<Texture2D>());
                // Largest first: that is the full illustration rather than the icon.
                found.Sort((a, b) => (b.width * b.height).CompareTo(a.width * a.height));
                _textures = found.ToArray();
                if (_textures.Length == 0)
                {
                    LastError = "bundle held no textures";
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
            _textures = Array.Empty<Texture2D>();
            _index = 0;
            LastError = null;
        }

        /// <summary>Draw the artwork and its texture list inside the given area.</summary>
        public void Draw(Rect area)
        {
            if (_card == null)
            {
                GUI.Label(area, "pick a card");
                return;
            }
            if (_textures.Length == 0)
            {
                GUI.Label(area, LastError ?? "no artwork");
                return;
            }

            const float listWidth = 190f;
            var imageArea = new Rect(area.x, area.y, area.width - listWidth - 8f, area.height);
            var listArea = new Rect(area.xMax - listWidth, area.y, listWidth, area.height);

            Texture2D texture = _textures[Mathf.Clamp(_index, 0, _textures.Length - 1)];
            GUI.DrawTexture(imageArea, texture, ScaleMode.ScaleToFit, true);

            GUILayout.BeginArea(listArea);
            GUILayout.Label($"{_card.id}  {_card.prefix}");
            GUILayout.Label($"{_card.rarity}  {_card.attr}");
            GUILayout.Label($"{texture.width}x{texture.height}");
            _scroll = GUILayout.BeginScrollView(_scroll, GUILayout.ExpandHeight(true));
            for (int i = 0; i < _textures.Length; i++)
            {
                string label = _textures[i].name;
                if (string.IsNullOrEmpty(label))
                {
                    label = $"texture {i}";
                }
                if (GUILayout.Button(label + (_index == i ? " *" : string.Empty)))
                {
                    _index = i;
                }
            }
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }
    }
}
