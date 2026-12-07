using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using ProSek.Core;

// UnityEngine has its own CharacterInfo (font glyph metrics); the viewer means the
// game's character record.
using CharacterInfo = ProSek.Core.CharacterInfo;

namespace ProSek.Viewer
{
    /// <summary>
    /// The whole application in one shell: a song browser, the Live PV player, and
    /// a 3D character viewer, sharing one asset store and one bundle loader.
    ///
    /// Everything it shows comes from the local asset store mirrored off the
    /// device, so a song whose bundles were never downloaded is listed but marked
    /// as unavailable rather than failing at play time.
    /// </summary>
    public class ViewerBootstrap : MonoBehaviour
    {
        private enum Mode
        {
            Songs,
            Characters,
            Cards,
            Live2D,
        }

        private PjskMaster _master;
        private PjskStore _store;
        private PjskBundleLoader _loader;
        private LivePvPlayer _player;
        private CharacterPlayer _dancers;
        private PjskAudio _audio;
        private CardBrowser _cards;
        private Live2DViewer _live2d;
        private PjskVideoPlayer _video;
        private PreviewCapture _preview;

        private Mode _mode = Mode.Songs;

        private List<SongInfo> _mvSongs = new List<SongInfo>();
        private List<CardInfo> _cardList = new List<CardInfo>();
        private List<Live2DInfo> _live2dList = new List<Live2DInfo>();
        private HashSet<int> _videos = new HashSet<int>();
        private Vector2 _songScroll;
        private Vector2 _characterScroll;
        private Vector2 _cardScroll;
        private Vector2 _live2dScroll;
        private string _filter = string.Empty;
        private string _cardFilter = string.Empty;
        private string _live2dFilter = string.Empty;
        private string _songNeedle = string.Empty;
        private SongInfo _selected;
        private Live2DInfo _live2dSelected;
        private string _status = "starting";
        private bool _showOnlyCached;
        private bool _showOnlyCachedCards = true;
        private bool _showOnlyCachedLive2D = true;
        private bool _uiHidden;
        private bool _stopVideoRequested;
        private float _fps;
        private Action _deferred;
        // IMGUI requires every event of a frame to see the same control count.
        // Filtering inside the draw loop made the list shrink during a text-field
        // key event and the count then differed between Layout and Repaint, which
        // throws "Getting control N's position in a group with only M controls".
        // The visible lists are therefore rebuilt once per frame, at Layout.
        private readonly List<SongInfo> _songView = new List<SongInfo>();
        private readonly List<CardInfo> _cardView = new List<CardInfo>();
        private readonly List<Live2DInfo> _live2dView = new List<Live2DInfo>();

        private Camera _freeCamera;
        private float _yaw = 20f;
        private float _pitch = 10f;
        private float _distance = 18f;
        private Vector3 _pivot = new Vector3(0f, 1.5f, 0f);

        /// <summary>
        /// Bring back the song played last time. The app is often launched straight
        /// into one MV while its bundles are being checked, and re-picking it from a
        /// list of several hundred songs every launch is busywork.
        /// </summary>
        private void RestoreSelection()
        {
            int last = PlayerPrefs.GetInt("ProSek.LastSong", 0);
            if (last <= 0)
            {
                return;
            }
            foreach (SongInfo song in _mvSongs)
            {
                if (song.id == last)
                {
                    _selected = song;
                    return;
                }
            }
        }

        private void RememberSelection()
        {
            if (_selected != null)
            {
                PlayerPrefs.SetInt("ProSek.LastSong", _selected.id);
                PlayerPrefs.Save();
            }
        }

        public void Awake()
        {
            try
            {
                _master = PjskMaster.Load();
                _store = new PjskStore();
                _master.RefreshCacheFlags(_store);
                _loader = new PjskBundleLoader(_store);
                _player = gameObject.AddComponent<LivePvPlayer>();
                _player.Initialize(_loader);
                _mvSongs = _master.MvSongs();
                _videos = PjskVideoPlayer.Scan(_store.Root);
                if (_videos.Count > 0)
                {
                    // Songs with only a 2D MV (no 3D MV data) would otherwise never
                    // appear, so their converted video could not be reached at all.
                    var listed = new HashSet<int>();
                    foreach (SongInfo song in _mvSongs)
                    {
                        listed.Add(song.id);
                    }
                    foreach (SongInfo song in _master.Songs)
                    {
                        if (!song.hasMv && _videos.Contains(song.id) && listed.Add(song.id))
                        {
                            _mvSongs.Add(song);
                        }
                    }
                }
                _cardList = new List<CardInfo>(_master.Cards);
                _live2dList = new List<Live2DInfo>(_master.Live2Ds);
                RestoreSelection();
                _status = $"{_master.Songs.Length} songs, {_mvSongs.Count} with MV, " +
                          $"{_videos.Count} 2D MV, {_cardList.Count} cards, " +
                          $"{_live2dList.Count} Live2D, " +
                          $"store {(_store.IsUsable ? "ok" : "missing")}";
            }
            catch (Exception e)
            {
                _status = "load failed: " + e.Message;
                Debug.LogError($"[ProSek] {e}");
            }

            if (PreviewCapture.Requested(out _))
            {
                // Self-check mode: render frames and exit, no UI.
                _preview = gameObject.AddComponent<PreviewCapture>();
                // dataPath sits inside the APK on Android and cannot be written,
                // so device runs write beside the store in the app's own folder.
                string previewRoot = Application.isMobilePlatform
                    ? Application.persistentDataPath
                    : Path.Combine(Application.dataPath, "..");
                _preview.Begin(_loader, Path.Combine(previewRoot, "preview"));
                return;
            }

            SetUpScene();
        }

        private void SetUpScene()
        {
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.35f, 0.37f, 0.42f);
            PjskMaterialRemap.Ambient = 1f;

            var lightGo = new GameObject("KeyLight");
            var light = lightGo.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1.1f;
            light.color = new Color(1f, 0.97f, 0.92f);
            lightGo.transform.rotation = Quaternion.Euler(48f, -35f, 0f);

            var camGo = new GameObject("FreeCamera");
            _freeCamera = camGo.AddComponent<Camera>();
            _freeCamera.nearClipPlane = 0.05f;
            _freeCamera.farClipPlane = 800f;
            _freeCamera.clearFlags = CameraClearFlags.SolidColor;
            _freeCamera.backgroundColor = new Color(0.05f, 0.06f, 0.09f);
            camGo.tag = "MainCamera";
            UpdateFreeCamera();
        }

        private void Update()
        {
            // Smoothed frame rate for the status bar; the raw value is far too
            // jumpy to read on a mobile GPU or a windowed desktop player.
            if (Time.unscaledDeltaTime > 0f)
            {
                float instant = 1f / Time.unscaledDeltaTime;
                _fps = _fps <= 0f ? instant : Mathf.Lerp(_fps, instant, 0.1f);
            }
            if (_preview != null)
            {
                return;
            }

            // Typing a space or an arrow in a filter must not steer the MV.
            bool typing = GUIUtility.keyboardControl != 0;            if (!typing && Input.GetKeyDown(KeyCode.Space) && _player != null && _player.IsLoaded)
            {
                _player.TogglePlay();
            }

            if (_player != null && _player.IsLoaded)
            {
                // Scrub with the arrow keys; the MV camera is live, so the free
                // camera stays out of the way while a PV is loaded.
                if (!typing && Input.GetKeyDown(KeyCode.LeftArrow))
                {
                    _player.Seek((float)_player.CameraTime - 5f);
                }
                if (!typing && Input.GetKeyDown(KeyCode.RightArrow))
                {
                    _player.Seek((float)_player.CameraTime + 5f);
                }
                return;
            }
            HandleFreeCamera();
        }

        private void HandleFreeCamera()
        {
            if (_freeCamera == null)
            {
                return;
            }

            if (Input.GetMouseButton(1))
            {
                _yaw += Input.GetAxis("Mouse X") * 3f;
                _pitch = Mathf.Clamp(_pitch - Input.GetAxis("Mouse Y") * 3f, -80f, 80f);
            }
            _distance = Mathf.Clamp(_distance - Input.mouseScrollDelta.y * 1.5f, 1f, 200f);
            UpdateFreeCamera();
        }

        private void UpdateFreeCamera()
        {
            if (_freeCamera == null)
            {
                return;
            }
            Quaternion rot = Quaternion.Euler(_pitch, _yaw, 0f);
            _freeCamera.transform.position = _pivot - rot * Vector3.forward * _distance;
            _freeCamera.transform.rotation = rot;
        }

        private void OnGUI()
        {
            if (_preview != null)
            {
                return;
            }
            if (_stopVideoRequested)
            {
                _stopVideoRequested = false;
                StopVideo();
            }
            if (_video != null && _video.IsPlaying)
            {
                // A 2D MV takes over the screen; stop is requested through a flag
                // so the control count stays the same across Layout and Repaint.
                if (_video.Image != null)
                {
                    GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height),
                        _video.Image, ScaleMode.ScaleToFit);
                }
                if (GUI.Button(new Rect(Screen.width - 130f, 12f, 110f, 30f), "Stop 2D MV"))
                {
                    _stopVideoRequested = true;
                }
                GUILayout.Label($"2D MV {_video.Time:F1}s / {_video.Length:F1}s");
                return;
            }
            // Buttons that change what the UI draws (load a song, switch mode,
            // stop) run on the next Layout pass instead of where they are
            // clicked. A click is handled outside the Layout pass, so doing the
            // work there makes the control count differ between Layout and
            // Repaint and IMGUI throws "Getting control N's position in a group
            // with only M controls".
            if (_deferred != null && Event.current.type == EventType.Layout)
            {
                Action action = _deferred;
                _deferred = null;
                action();
            }
            if (Event.current.type == EventType.Layout)
            {
                RefreshViews();
            }
            GUI.depth = 0;
            if (_uiHidden)
            {
                // The MV is the point of the app; the panels are only needed while
                // picking a song, so they can be folded away to watch the stage.
                if (GUI.Button(new Rect(8, 8, 96, 26), "Show UI"))
                {
                    _uiHidden = false;
                }
                return;
            }
            DrawTopBar();
            DrawSidebar();

            if (_mode == Mode.Songs)
            {
                DrawDetails();
            }
            else if (_mode == Mode.Characters)
            {
                DrawCharacterDetails();
            }
            else if (_mode == Mode.Live2D)
            {
                DrawLive2DDetails();
            }
            else
            {
                DrawCardDetails();
            }
        }

        private void DrawTopBar()
        {
            GUILayout.BeginArea(new Rect(336, 8, Screen.width - 344, 30));
            GUILayout.BeginHorizontal(GUI.skin.box);
            if (GUILayout.Button("Songs", GUILayout.Width(90)))
            {
                _deferred = () => SwitchMode(Mode.Songs);
            }
            if (GUILayout.Button("Characters", GUILayout.Width(110)))
            {
                _deferred = () => SwitchMode(Mode.Characters);
            }
            if (GUILayout.Button("Cards", GUILayout.Width(90)))
            {
                _deferred = () => SwitchMode(Mode.Cards);
            }
            if (GUILayout.Button("Live2D", GUILayout.Width(90)))
            {
                _deferred = () => SwitchMode(Mode.Live2D);
            }
            if (GUILayout.Button("Hide UI", GUILayout.Width(90)))
            {
                _deferred = () => _uiHidden = true;
            }
            if (GUILayout.Button("Capture", GUILayout.Width(90)))
            {
                string file = $"ProSek_{DateTime.Now:yyyyMMdd_HHmmss}.png";
                ScreenCapture.CaptureScreenshot(file);
                _status = "captured " + file;
            }
            GUILayout.FlexibleSpace();
            GUILayout.Label($"{_fps:F0} fps");
            // Errors can be long; a wrapped label would push the bar over the view
            // and cover the 3D scene, so the status stays on one truncated line.
            GUILayout.Label(Shorten(_status, 110));
            GUILayout.EndHorizontal();
            GUILayout.EndArea();
        }

        private static string Shorten(string text, int max)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= max)
            {
                return text;
            }
            return text.Substring(0, max - 1) + "…";
        }

        private void SwitchMode(Mode mode)
        {
            if (_mode == mode)
            {
                return;
            }
            _mode = mode;
            if (_player != null)
            {
                StopPlayback();
            }
            // The Live2D model sits at the origin, so it would stand inside the
            // stage or behind the dancer; it only belongs to its own tab.
            if (mode != Mode.Live2D)
            {
                ClearLive2D();
            }
            // Card artwork fills the screen on its own; the last MV frame behind it
            // is only visual noise.
            if (_freeCamera != null)
            {
                _freeCamera.enabled = mode != Mode.Cards;
            }
        }

        private void DrawSidebar()
        {
            GUILayout.BeginArea(new Rect(8, 8, 320, Screen.height - 16), GUI.skin.box);
            GUILayout.Label("Project Sekai Viewer");

            if (_mode == Mode.Songs)
            {
                DrawSongList();
            }
            else if (_mode == Mode.Characters)
            {
                DrawCharacterList();
            }
            else if (_mode == Mode.Live2D)
            {
                DrawLive2DList();
            }
            else
            {
                DrawCardList();
            }

            GUILayout.Label($"bundles loaded: {(_loader != null ? _loader.LoadedCount : 0)}");
            GUILayout.EndArea();
        }

        /// <summary>
        /// Rebuild the filtered song and card lists. Called once per frame at the
        /// Layout pass, before any control is drawn, so that every event of the
        /// frame draws the same set of controls.
        /// </summary>
        private void RefreshViews()
        {
            _songView.Clear();
            string songNeedle = (_filter ?? string.Empty).Trim();
            if (_mvSongs != null)
            {
                foreach (SongInfo song in _mvSongs)
                {
                    if (_showOnlyCached && !song.MvPlayable)
                    {
                        continue;
                    }
                    if (songNeedle.Length > 0 &&
                        song.title.IndexOf(songNeedle, StringComparison.OrdinalIgnoreCase) < 0 &&
                        song.id.ToString().IndexOf(songNeedle, StringComparison.Ordinal) < 0)
                    {
                        continue;
                    }
                    _songView.Add(song);
                }
            }
            // Master-table order is not id order, so a numeric filter ("18") would
            // otherwise list 218, 189, 182 ... and push the song itself off screen.
            // An exact id match sorts ahead of the partial ones for the same reason.
            _songView.Sort((a, b) =>
            {
                bool exactA = a.id.ToString() == songNeedle;
                bool exactB = b.id.ToString() == songNeedle;
                if (exactA != exactB)
                {
                    return exactA ? -1 : 1;
                }
                return a.id.CompareTo(b.id);
            });
            if (songNeedle != _songNeedle)
            {
                // A shorter result set with the old offset shows its tail, not its head.
                _songNeedle = songNeedle;
                _songScroll = Vector2.zero;
            }

            _cardView.Clear();
            string cardNeedle = (_cardFilter ?? string.Empty).Trim();
            if (_cardList != null)
            {
                foreach (CardInfo card in _cardList)
                {
                    if (_showOnlyCachedCards && !card.cached)
                    {
                        continue;
                    }
                    if (cardNeedle.Length > 0 &&
                        card.prefix.IndexOf(cardNeedle, StringComparison.OrdinalIgnoreCase) < 0 &&
                        card.id.ToString().IndexOf(cardNeedle, StringComparison.Ordinal) < 0)
                    {
                        continue;
                    }
                    _cardView.Add(card);
                }
            }

            _live2dView.Clear();
            string live2dNeedle = (_live2dFilter ?? string.Empty).Trim();
            if (_live2dList != null)
            {
                foreach (Live2DInfo model in _live2dList)
                {
                    if (_showOnlyCachedLive2D && !model.cached)
                    {
                        continue;
                    }
                    if (live2dNeedle.Length > 0)
                    {
                        string character = CharacterName(model.characterId);
                        if (model.assetName.IndexOf(live2dNeedle, StringComparison.OrdinalIgnoreCase) < 0 &&
                            character.IndexOf(live2dNeedle, StringComparison.OrdinalIgnoreCase) < 0 &&
                            model.characterId.ToString().IndexOf(live2dNeedle, StringComparison.Ordinal) < 0)
                        {
                            continue;
                        }
                    }
                    _live2dView.Add(model);
                }
            }
        }

        private string CharacterName(int characterId)
        {
            CharacterInfo character = _master != null ? _master.Character(characterId) : null;
            return character != null ? character.FullName : $"#{characterId}";
        }

        private void DrawSongList()
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("Filter", GUILayout.Width(40));
            _filter = GUILayout.TextField(_filter ?? string.Empty, GUILayout.Width(180));
            _showOnlyCached = GUILayout.Toggle(_showOnlyCached, "cached", GUILayout.Width(64));
            GUILayout.EndHorizontal();

            _songScroll = GUILayout.BeginScrollView(_songScroll, GUILayout.ExpandHeight(true));
            foreach (SongInfo song in _songView)
            {
                string label = $"{song.id,4}  {song.title}";
                Color prev = GUI.color;
                GUI.color = song.MvPlayable ? Color.white : new Color(1f, 1f, 1f, 0.45f);
                if (GUILayout.Button(label))
                {
                    SongInfo picked = song;
                    _deferred = () =>
                    {
                        // The transport keeps showing the previous PV otherwise,
                        // which reads as the newly picked song already playing.
                        if (_player != null && _player.IsLoaded)
                        {
                            StopPlayback();
                        }
                        _selected = picked;
                    };
                }
                GUI.color = prev;
            }
            if (_songView.Count == 0)
            {
                GUILayout.Label("(nothing matches)");
            }
            GUILayout.EndScrollView();
        }

        private void DrawCharacterList()
        {
            _characterScroll = GUILayout.BeginScrollView(_characterScroll, GUILayout.ExpandHeight(true));
            if (_master != null)
            {
                foreach (CharacterInfo character in _master.Characters)
                {
                    string label = $"{character.id,4}  {character.FullName}";
                    if (GUILayout.Button(label))
                    {
                        CharacterInfo picked = character;
                        _deferred = () => LoadCharacter(picked);
                    }
                }
            }
            GUILayout.EndScrollView();
        }

        private void DrawDetails()
        {
            if (_selected == null)
            {
                return;
            }

            float w = 340f;
            GUILayout.BeginArea(new Rect(Screen.width - w - 8, 44, w, 260), GUI.skin.box);
            GUILayout.Label($"{_selected.id}: {_selected.title}");
            GUILayout.Label($"dancers: {_selected.dancerCount}   jacket: {_selected.jacket}");
            GUILayout.Label($"mv data: {Mark(_selected.mvDataCached)}  camera: {Mark(_selected.cameraCached)}");
            GUILayout.Label($"characters: {Mark(_selected.characterCached)}  stage: {Mark(_selected.stageCached)}");

            if (_player != null && _player.IsLoaded)
            {
                DrawTransport();
            }
            else if (GUILayout.Button("Play MV"))
            {
                _deferred = PlaySelected;
            }

            if (_store != null &&
                _videos.Contains(_selected.id) &&
                GUILayout.Button("Play 2D MV"))
            {
                _deferred = Play2DMV;
            }

            if (_player != null && !string.IsNullOrEmpty(_player.LastError))
            {
                GUILayout.Label("error: " + _player.LastError);
            }
            GUILayout.EndArea();
        }

        /// <summary>Transport bar: play/pause, seek, stop. Shared by every mode.</summary>
        private void DrawTransport()
        {
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(_player.IsPlaying ? "Pause" : "Play", GUILayout.Width(70)))
            {
                _player.TogglePlay();
            }
            if (GUILayout.Button("Restart", GUILayout.Width(70)))
            {
                _player.Seek(0f);
            }
            if (GUILayout.Button("Stop", GUILayout.Width(60)))
            {
                _deferred = StopPlayback;
            }
            GUILayout.EndHorizontal();

            float duration = Mathf.Max(_player.CameraDuration, 0.01f);
            GUILayout.Label($"{_player.CameraTime:F2}s / {duration:F2}s");
            float seek = GUILayout.HorizontalSlider((float)_player.CameraTime, 0f, duration);
            if (Mathf.Abs(seek - (float)_player.CameraTime) > 0.001f)
            {
                _player.Seek(seek);
            }

            GUILayout.BeginHorizontal();
            _player.Loop = GUILayout.Toggle(_player.Loop, "Loop", GUILayout.Width(60));
            GUILayout.Label("Volume", GUILayout.Width(54));
            if (_audio != null)
            {
                _audio.Volume = GUILayout.HorizontalSlider(_audio.Volume, 0f, 1f, GUILayout.Width(120));
            }
            GUILayout.EndHorizontal();

            string audioState = _audio == null
                ? "no audio"
                : (_audio.IsReady
                    ? $"audio {_audio.Length:F1}s"
                    : (_audio.LastError ?? "loading audio"));
            GUILayout.Label(audioState);
        }

        private void DrawCharacterDetails()
        {
            float w = 340f;
            GUILayout.BeginArea(new Rect(Screen.width - w - 8, 44, w, 200), GUI.skin.box);
            GUILayout.Label("Character viewer");
            GUILayout.Label("Pick a character. Right-drag orbits, scroll zooms.");
            if (_dancers != null && _dancers.DancerCount > 0)
            {
                GUILayout.Label($"loaded: {_dancers.DancerCount} model(s)");
            }
            else
            {
                GUILayout.Label("no model loaded");
            }
            if (_dancers != null && !string.IsNullOrEmpty(_dancers.LastError))
            {
                GUILayout.Label("error: " + _dancers.LastError);
            }
            GUILayout.EndArea();
        }

        private static string Mark(bool ok) => ok ? "yes" : "no";

        private void DrawCardList()
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("Filter", GUILayout.Width(40));
            _cardFilter = GUILayout.TextField(_cardFilter ?? string.Empty, GUILayout.Width(180));
            _showOnlyCachedCards = GUILayout.Toggle(_showOnlyCachedCards, "cached", GUILayout.Width(64));
            GUILayout.EndHorizontal();

            _cardScroll = GUILayout.BeginScrollView(_cardScroll, GUILayout.ExpandHeight(true));
            foreach (CardInfo card in _cardView)
            {
                Color prev = GUI.color;
                GUI.color = card.cached ? Color.white : new Color(1f, 1f, 1f, 0.45f);
                if (GUILayout.Button($"{card.id,5}  {card.prefix}"))
                {
                    CardInfo picked = card;
                    _deferred = () => ShowCard(picked);
                }
                GUI.color = prev;
            }
            if (_cardView.Count == 0)
            {
                GUILayout.Label("(nothing matches)");
            }
            GUILayout.EndScrollView();
        }

        private void ShowCard(CardInfo card)
        {
            StopPlayback();
            ClearLive2D();
            _mode = Mode.Cards;

            if (_cards == null)
            {
                _cards = gameObject.GetComponent<CardBrowser>() ?? gameObject.AddComponent<CardBrowser>();
                _cards.Initialize(_loader);
            }
            _cards.Show(card);
            _status = _cards.HasCard
                ? $"{card.prefix} ({card.rarity}, {card.attr})"
                : "card failed: " + _cards.LastError;
        }

        private void DrawCardDetails()
        {
            if (_cards == null || !_cards.HasCard)
            {
                return;
            }
            var area = new Rect(336f, 44f, Screen.width - 344f, Screen.height - 52f);
            _cards.Draw(area);
        }

        private void DrawLive2DList()
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("Filter", GUILayout.Width(40));
            _live2dFilter = GUILayout.TextField(_live2dFilter ?? string.Empty, GUILayout.Width(180));
            _showOnlyCachedLive2D = GUILayout.Toggle(_showOnlyCachedLive2D, "cached", GUILayout.Width(64));
            GUILayout.EndHorizontal();

            _live2dScroll = GUILayout.BeginScrollView(_live2dScroll, GUILayout.ExpandHeight(true));
            foreach (Live2DInfo model in _live2dView)
            {
                Color prev = GUI.color;
                GUI.color = model.cached ? Color.white : new Color(1f, 1f, 1f, 0.45f);
                if (GUILayout.Button($"{CharacterName(model.characterId),-12} {model.assetName}"))
                {
                    Live2DInfo picked = model;
                    _deferred = () =>
                    {
                        _live2dSelected = picked;
                        LoadLive2D(picked);
                    };
                }
                GUI.color = prev;
            }
            if (_live2dView.Count == 0)
            {
                GUILayout.Label("(nothing matches)");
            }
            GUILayout.EndScrollView();
        }

        private void DrawLive2DDetails()
        {
            float w = 340f;
            GUILayout.BeginArea(new Rect(Screen.width - w - 8, 44, w, 240), GUI.skin.box);
            GUILayout.Label("Live2D viewer");
            if (_live2dSelected == null)
            {
                GUILayout.Label("Pick a costume. Right-drag orbits, scroll zooms.");
            }
            else
            {
                GUILayout.Label($"{CharacterName(_live2dSelected.characterId)}  {_live2dSelected.assetName}");
                GUILayout.Label($"cached: {Mark(_live2dSelected.cached)}   bundle: {_live2dSelected.bundle}");
                if (_live2d != null && _live2d.IsLoaded)
                {
                    GUILayout.Label($"drawables: {_live2d.DrawableCount}   textures: {_live2d.TextureCount}");
                    GUILayout.Label($"parameters: {_live2d.ParameterCount}   " +
                                    $"masked: {_live2d.MaskedDrawableCount}");
                }
                if (GUILayout.Button(_live2d != null && _live2d.IsLoaded ? "Reload" : "Load"))
                {
                    Live2DInfo picked = _live2dSelected;
                    _deferred = () => LoadLive2D(picked);
                }
                if (_live2d != null && !string.IsNullOrEmpty(_live2d.LastError))
                {
                    GUILayout.Label("error: " + _live2d.LastError);
                }
            }
            GUILayout.EndArea();
        }

        private void LoadLive2D(Live2DInfo info)
        {
            if (_loader == null || info == null)
            {
                return;
            }
            StopPlayback();
            _mode = Mode.Live2D;
            if (_player != null)
            {
                // The stage would stand in front of the model and the song's lighting
                // would tint it; Live2D is drawn on a bare background.
                _player.UnloadStage();
            }
            if (_dancers != null && _dancers.DancerCount > 0)
            {
                _dancers.Clear();
            }
            if (_freeCamera != null)
            {
                _freeCamera.enabled = true;
            }

            _live2d = gameObject.GetComponent<Live2DViewer>() ?? gameObject.AddComponent<Live2DViewer>();
            bool ok = _live2d.Load(_loader, info.bundle);
            _status = ok
                ? $"Live2D {info.assetName}: {_live2d.DrawableCount} drawables"
                : "Live2D failed: " + _live2d.LastError;
            if (ok)
            {
                FocusOnLive2D();
            }
        }

        private void ClearLive2D()
        {
            if (_live2d != null && _live2d.IsLoaded)
            {
                _live2d.Clear();
            }
        }

        /// <summary>
        /// Frame the model. Cubism's +x is screen-right when the model is seen from
        /// -z, so yaw 0 is the un-mirrored side; the model is normalized to
        /// <see cref="Live2DViewer.TargetHeight"/> and centered on the origin.
        /// </summary>
        private void FocusOnLive2D()
        {
            _pivot = new Vector3(0f, 0f, 0f);
            _distance = 3.0f;
            _yaw = 0f;
            _pitch = 0f;
            UpdateFreeCamera();
        }

        private void LoadCharacter(CharacterInfo character)
        {
            StopPlayback();
            ClearLive2D();
            _mode = Mode.Characters;

            if (_player != null)
            {
                // The stage would fill the view and tint the model with the song's
                // lighting; character mode wants a bare model on a neutral ground.
                _player.UnloadStage();
            }
            _dancers = gameObject.GetComponent<CharacterPlayer>() ?? gameObject.AddComponent<CharacterPlayer>();
            _dancers.Initialize(_loader);
            int loaded = _dancers.LoadDancers(0, new[] { character.id }, false);
            _status = loaded > 0
                ? $"loaded {character.FullName}"
                : $"no 3D model on disk for {character.FullName}";
            FocusOnDancer();
        }

        private void FocusOnDancer()
        {
            _pivot = new Vector3(0f, 1.0f, 0f);
            _distance = 3.4f;
            _yaw = 180f;
            _pitch = 4f;
            UpdateFreeCamera();
        }

        private void PlaySelected()
        {
            if (_player == null || _selected == null)
            {
                return;
            }

            RememberSelection();
            ClearLive2D();
            _player.LoadStage(_selected.ResolvedStageId);
            _player.PlayStageClips(_selected.id);            _player.LoadEffectTimeline(_selected.id);
            _player.LoadLightTimeline(_selected.id);
            if (!_player.PlayCamera(_selected.id))
            {
                _status = "camera load failed: " + _player.LastError;
                return;
            }

            List<string> moved = _player.DiscoverBindings();
            if (moved.Count > 0)
            {
                _player.AttachCameraToBinding();
            }

            if (_dancers == null)
            {
                _dancers = gameObject.GetComponent<CharacterPlayer>() ?? gameObject.AddComponent<CharacterPlayer>();
                _dancers.Initialize(_loader);
            }
            int dancers = _dancers.LoadDancers(_selected.id, _selected.mvCharacters);
            _player.AddSink(_dancers);

            LoadAudioFor(_selected);

            if (_freeCamera != null)
            {
                _freeCamera.enabled = false;
            }

            _player.Seek(0f);
            _player.Play();
            _status = $"{_selected.title}: {dancers} dancer(s), {moved.Count} camera binding(s)";
            // The camera pose is the quickest signal that the rig bound and the clip
            // is actually driving it: a camera stuck at the origin means the graph
            // failed, and that shows up as a black viewport otherwise.
            if (_player.ActiveCamera != null)
            {
                Vector3 p = _player.ActiveCamera.transform.position;
                _status += $", cam ({p.x:F1}, {p.y:F1}, {p.z:F1})";
            }
            if (_player.StageRendererCount > 0)
            {
                _status += $", {_player.StageRendererCount} stage renderer(s)";
            }
            Debug.Log("[ProSek] view: " + _player.DescribeView());
            Debug.Log("[ProSek] dancers: " + _dancers.Describe());
        }

        /// <summary>
        /// Start streaming the song. Decoding is asynchronous and optional, so the
        /// MV plays either way; a song with no decoded audio simply stays silent.
        /// </summary>
        private void LoadAudioFor(SongInfo song)
        {
            if (_audio == null)
            {
                _audio = gameObject.GetComponent<PjskAudio>() ?? gameObject.AddComponent<PjskAudio>();
            }
            _player.AddSink(_audio);

            string suffix = song.vocals != null && song.vocals.Length > 0
                ? song.vocals[0].assetbundleName
                : null;
            if (string.IsNullOrEmpty(suffix))
            {
                _status = song.title + ": no vocal bundle for this song";
                return;
            }
            StartCoroutine(_audio.LoadCoroutine(_store, suffix));
        }

        /// <summary>Play a converted 2D MV (USM -> MP4) for the selected song.</summary>
        private void Play2DMV()
        {
            if (_selected == null || _store == null)
            {
                return;
            }
            string path = PjskVideoPlayer.Find(_store.Root, _selected.id);
            if (path == null)
            {
                _status = "no converted 2D MV for this song";
                return;
            }
            StopPlayback();
            _mode = Mode.Songs;
            if (_video == null)
            {
                _video = gameObject.GetComponent<PjskVideoPlayer>() ?? gameObject.AddComponent<PjskVideoPlayer>();
            }
            _status = _video.Play(path)
                ? $"2D MV: {Path.GetFileName(path)}"
                : "2D MV failed: " + _video.LastError;
        }

        private void StopVideo()
        {
            if (_video != null)
            {
                _video.Stop();
            }
        }

        private void StopPlayback()
        {
            StopVideo();
            if (_player != null)
            {
                if (_dancers != null)
                {
                    _player.RemoveSink(_dancers);
                }
                if (_audio != null)
                {
                    _player.RemoveSink(_audio);
                    _audio.Unload();
                }
                _player.StopCamera();
            }
            if (_freeCamera != null)
            {
                _freeCamera.enabled = true;
            }
        }
    }
}
