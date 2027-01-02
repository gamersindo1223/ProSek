using System;
using System.Collections.Generic;
using System.Linq;
using ProSek.Core;
using UnityEngine;
using CharacterInfo = ProSek.Core.CharacterInfo;

namespace ProSek.Viewer
{
    internal sealed partial class ModelCast
    {
        // A slot is a performer, not a track: its appearance and imported replacement
        // move together. Motion, instrument, camera and lighting always stay on the track.
        [Serializable] sealed class Look
        {
            public int character;
            public string body, face, head;
            public string game, model;
            public bool HasImport => !string.IsNullOrEmpty(model);
            public bool HasParts => !string.IsNullOrEmpty(body) || !string.IsNullOrEmpty(face) || !string.IsNullOrEmpty(head);
            public bool Edited => character > 0 || HasParts || HasImport;
        }

        [Serializable] sealed class Formation
        {
            public int stage, vocal;
            public Look[] slots;
        }

        const string FormationPref = "ProSek.Formation.v1.";
        NativeWardrobe _wardrobe;
        Formation _formation;
        bool _formationOpen, _wardrobeOpen;
        int _swapFrom = -1;
        int _picker = -1, _page;
        string _search = "";
        Look _standalone;
        int _standaloneId;
        string _saveError;

        public void InitializeFormation(PjskMaster master, PjskBundleLoader loader)
        {
            _wardrobe = new NativeWardrobe(master, loader);
        }

        static T Read<T>(string key) where T : class, new()
        {
            string json = PlayerPrefs.GetString(key, "");
            if (json.Length > 0 && json.Length < 64000)
                try { return JsonUtility.FromJson<T>(json) ?? new T(); }
                catch (ArgumentException) { Debug.LogWarning("[ProSek] Invalid formation; using defaults."); }
            return new T();
        }

        void Save(string key, object value)
        {
            try
            {
                PlayerPrefs.SetString(key, JsonUtility.ToJson(value));
                PlayerPrefs.Save();
                _saveError = null;
            }
            catch (PlayerPrefsException) { _saveError = "Changes applied for this session only. Storage full."; }
        }

        void SaveFormation()
        {
            if (_formation != null && _song > 0) Save(FormationPref + _song, _formation);
        }

        public void SelectSong(SongInfo song, IReadOnlyList<StageInfo> stages, out int vocalIndex, out int stageId, bool defaultsOnly = false)
        {
            SelectSong(song?.id ?? -1);
            vocalIndex = 0;
            stageId = song?.DefaultStageChoice ?? 1;
            if (song == null) return;
            if (_formation == null)
            {
                _formation = defaultsOnly ? new Formation() : Read<Formation>(FormationPref + song.id);
                int count = Mathf.Max(1, song.dancerCount, song.mvCharacters?.Length ?? 0);
                Array.Resize(ref _formation.slots, count);
                for (int i = 0; i < count; i++)
                {
                    Look look = _formation.slots[i] ??= new Look();
                    if (look.HasImport) RestoreImported(i, look);
                }
                _swapFrom = -1;
                ShowPicker(-1);
            }
            int wanted = _formation.vocal;
            if (song.vocals != null && wanted > 0)
                vocalIndex = Math.Max(0, Array.FindIndex(song.vocals, v => v != null && v.id == wanted));
            if (_formation.stage > 0 && stages != null && stages.Any(s => s != null && s.id == _formation.stage))
                stageId = _formation.stage;
        }

        public void RememberPlayback(SongInfo song, int vocalIndex, int stageId)
        {
            if (song == null || _song != song.id || _formation == null) return;
            if (vocalIndex >= 0 && song.vocals != null && vocalIndex < song.vocals.Length)
                _formation.vocal = song.vocals[vocalIndex]?.id ?? 0;
            _formation.stage = stageId == song.DefaultStageChoice ? 0 : stageId;
            SaveFormation();
        }

        // The game key chooses a configured catalogue. Persist only an opaque ID made
        // from catalogue identities/relative names, never paths, titles or credentials.
        static string ModelId(Pick p)
        {
            string id = p.Uma != null ? p.Uma.Character + ":" + p.Uma.DressId :
                p.CgssDirect != null ? p.CgssDirect.Id : !string.IsNullOrEmpty(p.CatalogId) ? p.CatalogId : p.Key;
            return string.IsNullOrEmpty(id) ? null : Hash128.Compute(id).ToString();
        }

        void RestoreImported(int slot, Look look)
        {
            var game = Games.FirstOrDefault(g => g.Key == look.game);
            if (game == null) return;
            EnsureInitialized(false);
            if (!_byGame.ContainsKey(game.Key)) IndexGame(game);
            ResolveImported(slot, look);
        }

        void ResolveImported(int slot, Look look)
        {
            if (!_byGame.TryGetValue(look.game, out var choices)) return;
            var pick = choices.FirstOrDefault(p => p.Available && !p.NeedsImport && ModelId(p) == look.model);
            if (pick != null) _slots[slot] = pick;
        }

        Look SlotLook(int slot) => _formation != null && slot >= 0 && slot < _formation.slots.Length
            ? _formation.slots[slot] : null;

        void SetImported(int index, Pick pick)
        {
            if (pick != null) _slots[index] = pick;
            else _slots.Remove(index);
            Look look = SlotLook(index);
            if (look == null) return;
            look.game = pick?.GameKey;
            look.model = pick == null ? null : ModelId(pick);
            SaveFormation();
        }

        void ClearImported()
        {
            _slots.Clear();
            if (_formation == null) return;
            foreach (var look in _formation.slots) look.game = look.model = null;
            SaveFormation();
        }

        int Original(SongInfo song, int slot) => song.mvCharacters != null && slot < song.mvCharacters.Length
            ? song.mvCharacters[slot] : 0;

        void Swap(SongInfo song, int a, int b)
        {
            var left = SlotLook(a);
            var right = SlotLook(b);
            if (left.character == 0) left.character = Original(song, a);
            if (right.character == 0) right.character = Original(song, b);
            _formation.slots[a] = right;
            _formation.slots[b] = left;
            var pa = Get(a);
            var pb = Get(b);
            _slots.Remove(a);
            _slots.Remove(b);
            if (pa != null) _slots[b] = pa;
            if (pb != null) _slots[a] = pb;
        }

        string NativeSlotName(int slot, string fallback)
        {
            var look = SlotLook(slot);
            if (look == null || look.character <= 0) return fallback;
            return _wardrobe?.Name(look.character) ?? fallback;
        }

        Look Standalone(int id)
        {
            if (_standalone == null || _standaloneId != id)
            {
                _standaloneId = id;
                _standalone = Read<Look>(FormationPref + "solo." + id);
                ShowPicker(-1);
            }
            return _standalone;
        }

        // Sekai.Core.CharacterInfo is a value type: edit only the caller's temporary
        // copy, retaining the slot's motion, props, heel reference and visibility.
        internal void Dress(int slot, bool standalone, ref int id, ref Sekai.Core.CharacterInfo info, ref bool hasInfo)
        {
            if (_wardrobe == null || (!standalone && Get(slot) != null)) return;
            Look look = standalone ? Standalone(id) : SlotLook(slot);
            if (look == null || !look.Edited) return;
            if (!standalone && look.character > 0 && look.character != id && _wardrobe.Available(look.character))
            {
                id = look.character;
                info.id = id;
                info.body = info.face = info.headOptional = null;
                info.colorVariation = info.headOptionalColorVariation = null;
                info.prefabType = 0;
            }
            if (!look.HasParts) return;
            if (!hasInfo)
            {
                info.id = id;
                info.isHeelOffset = true;
                hasInfo = true;
            }
            if (_wardrobe.Contains(id, "body", look.body)) info.body = look.body;
            if (_wardrobe.Contains(id, "face", look.face)) info.face = look.face;
            if (look.head == "-") info.headOptional = null;
            else if (_wardrobe.Contains(id, "head", look.head)) info.headOptional = look.head;
        }

        void ShowPicker(int index)
        {
            _picker = index;
            _page = 0;
            _search = "";
        }

        bool Button(string label, bool on = false) => GUILayout.Button(label,
            on ? _btnActiveStyle : _btnStyle, GUILayout.Height(26));

        public void DrawFormation(SongInfo song, Action apply, Action openCast)
        {
            if (song == null || _song != song.id || _formation == null || _wardrobe == null) return;
            EnsureStyles();
            int count = _formation.slots.Length;
            int edited = _formation.slots.Count(x => x.Edited);
            if (Button(($"{(_formationOpen ? "−" : "+")}  Formation  ·  {count} slots") +
                (edited > 0 ? $"  /  {edited} edited" : ""), _formationOpen))
            {
                _formationOpen = !_formationOpen;
                _swapFrom = -1;
                ShowPicker(-1);
            }
            if (!_formationOpen) return;
            _slot = Mathf.Clamp(_slot, 0, count - 1);
            if (_swapFrom >= 0) GUILayout.Label($"Swap slot {_swapFrom + 1} with…", _sectionStyle);
            for (int i = 0; i < count; i++)
            {
                var pick = Get(i);
                var look = SlotLook(i);
                string name = pick != null ? $"[{pick.GameTag}] {pick.ShortLabel}" :
                    NativeSlotName(i, _wardrobe.Name(Original(song, i)));
                string label = $"{i + 1:00}   {name}" + (look.HasParts && pick == null ? "  · styled" : "");
                if (!GUILayout.Button(new GUIContent(label, label), i == _slot ? _rowSelectedStyle : _rowStyle,
                    GUILayout.Height(26), GUILayout.MaxWidth(258))) continue;
                if (_swapFrom >= 0 && _swapFrom != i)
                {
                    Swap(song, _swapFrom, i);
                    SaveFormation();
                    apply();
                }
                _slot = i;
                _swapFrom = -1;
                ShowPicker(-1);
            }
            GUILayout.BeginHorizontal();
            if (count > 1 && Button(_swapFrom >= 0 ? "Cancel" : "Swap", _swapFrom >= 0))
                _swapFrom = _swapFrom >= 0 ? -1 : _slot;
            if (Button("Reset slot"))
            {
                _formation.slots[_slot] = new Look();
                _slots.Remove(_slot);
                _swapFrom = -1;
                ShowPicker(-1);
                SaveFormation();
                apply();
            }
            if (Button("Reset cast"))
            {
                for (int i = 0; i < count; i++) _formation.slots[i] = new Look();
                _slots.Clear();
                _swapFrom = -1;
                ShowPicker(-1);
                SaveFormation();
                apply();
            }
            GUILayout.EndHorizontal();
            if (_swapFrom >= 0) return;
            var current = SlotLook(_slot);
            int original = Original(song, _slot);
            int id = current.character > 0 ? current.character : original;
            bool imported = Get(_slot) != null;
            if (current.HasImport && !imported)
                GUILayout.Label("Saved import unavailable. Using native cast; reselect it in Cast.", _mutedStyle);
            GUILayout.BeginHorizontal();
            if (Button(_picker == 0 ? "Close roster" : "Native…", _picker == 0 || !imported)) ShowPicker(_picker == 0 ? -1 : 0);
            if (Button("Imported…", imported)) openCast();
            GUILayout.EndHorizontal();
            if (_picker == 0)
            {
                var candidates = _wardrobe.Characters;
                for (int row = 0; row < candidates.Count; row += 3)
                {
                    GUILayout.BeginHorizontal();
                    for (int i = row; i < Math.Min(row + 3, candidates.Count); i++)
                    {
                        int cid = candidates[i];
                        if (!Button(_wardrobe.Name(cid), !imported && id == cid)) continue;
                        _formation.slots[_slot] = new Look { character = cid };
                        _slots.Remove(_slot);
                        ShowPicker(-1);
                        SaveFormation();
                        apply();
                    }
                    GUILayout.EndHorizontal();
                }
                if (candidates.Count == 0) GUILayout.Label("No compatible models in the local store.", _mutedStyle);
            }
            else if (!imported) DrawParts(current, id, () => { SaveFormation(); apply(); });
            if (_saveError != null) GUILayout.Label(_saveError, _mutedStyle);
        }

        public void DrawWardrobe(CharacterInfo character, Action apply)
        {
            if (character == null || _wardrobe == null) return;
            EnsureStyles();
            if (Button((_wardrobeOpen ? "−" : "+") + "  Native wardrobe", _wardrobeOpen))
            {
                _wardrobeOpen = !_wardrobeOpen;
                ShowPicker(-1);
            }
            if (!_wardrobeOpen) return;
            var look = Standalone(character.id);
            void UpdateLook() { Save(FormationPref + "solo." + character.id, look); apply(); }
            DrawParts(look, character.id, UpdateLook);
            if (look.HasParts && Button("Reset wardrobe"))
            {
                look.body = look.face = look.head = null;
                ShowPicker(-1);
                UpdateLook();
            }
            if (_saveError != null) GUILayout.Label(_saveError, _mutedStyle);
        }

        void DrawParts(Look look, int id, Action changed)
        {
            if (!_wardrobe.Available(id))
            {
                GUILayout.Label("No compatible native model cached. Choose another character.", _mutedStyle);
                return;
            }
            DrawPart(1, id, "Outfit", "body", ref look.body, changed);
            DrawPart(2, id, "Hair / face", "face", ref look.face, changed);
            DrawPart(3, id, "Head", "head", ref look.head, changed);
        }

        void DrawPart(int index, int id, string title, string part, ref string selected, Action changed)
        {
            var options = _wardrobe.Options(id, part);
            string previous = selected;
            var active = !string.IsNullOrEmpty(previous) ? options.FirstOrDefault(x => x.spec == previous) : null;
            string label = active?.Label ?? (selected == "-" ? "None" : string.IsNullOrEmpty(selected) ? "Default" : "Missing · default");
            string text = $"{title} ({options.Count})   {label}";
            if (GUILayout.Button(new GUIContent(text, text), _picker == index ? _rowSelectedStyle : _rowStyle,
                GUILayout.MaxWidth(258), GUILayout.Height(27))) ShowPicker(_picker == index ? -1 : index);
            if (_picker != index) return;
            string next = selected;
            GUILayout.BeginHorizontal();
            if (Button("Default", string.IsNullOrEmpty(selected))) next = null;
            if (part == "head" && Button("None", selected == "-")) next = "-";
            GUILayout.EndHorizontal();
            const int pageSize = 6;
            if (options.Count > pageSize)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label("Filter", _sectionStyle, GUILayout.Width(36));
                string query = GUILayout.TextField(_search, 48, GUILayout.MinWidth(75), GUILayout.Height(23));
                if (query != _search) { _page = 0; _search = query; }
                GUILayout.EndHorizontal();
                if (_search.Length > 0)
                    options = options.FindAll(x => x.Label.IndexOf(_search, StringComparison.OrdinalIgnoreCase) >= 0);
            }
            if (options.Count == 0) GUILayout.Label(_search.Length > 0 ? "No matches." : "No more compatible parts cached.", _mutedStyle);
            int pages = Math.Max(1, (options.Count + pageSize - 1) / pageSize);
            _page = Mathf.Clamp(_page, 0, pages - 1);
            if (pages > 1)
            {
                GUILayout.BeginHorizontal();
                if (Button("Prev")) _page = (_page + pages - 1) % pages;
                GUILayout.Label($"{_page + 1} / {pages}", _sectionStyle, GUILayout.Width(62));
                if (Button("Next")) _page = (_page + 1) % pages;
                GUILayout.EndHorizontal();
            }
            for (int i = _page * pageSize; i < Math.Min((_page + 1) * pageSize, options.Count); i++)
            {
                var item = options[i];
                if (GUILayout.Button(new GUIContent(item.Label, item.Label), selected == item.spec ? _rowSelectedStyle : _rowStyle,
                    GUILayout.Height(25), GUILayout.MaxWidth(258))) next = item.spec;
            }
            if (next != selected)
            {
                selected = next;
                ShowPicker(-1);
                changed();
            }
        }
    }
}
