using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using ProSek.Core;
using CharacterInfo = ProSek.Core.CharacterInfo;

namespace ProSek.Viewer
{
    /// <summary>
    /// Main application shell: Songs (3D/2D MV), 3D Character & Model Viewer with Animation
    /// & glTF/FBX Export, Cards/Texture Inspector, Live2D, Audio Player, and Manifest Asset Browser.
    /// </summary>
    public class ViewerBootstrap : MonoBehaviour
    {
        private enum Mode
        {
            Songs,
            Characters,
            Cards,
            Live2D,
            Audio,
            Assets,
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
        private PjskAssetBrowser _assetBrowser;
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
        private Vector2 _audioScroll;
        private string _filter = string.Empty;
        private string _cardFilter = string.Empty;
        private string _live2dFilter = string.Empty;
        private string _animSongIdInput = "1";
        private string _songNeedle = string.Empty;
        private SongInfo _selected;
        private CharacterInfo _selectedCharacter;
        private Live2DInfo _live2dSelected;
        private string _status = "starting";
        private bool _showOnlyCached;
        private bool _showOnlyCachedCards = true;
        private bool _showOnlyCachedLive2D = true;
        private bool _uiHidden;
        private bool _showLightingPanel;
        private bool _stopVideoRequested;
        private float _fps;
        private Action _deferred;

        private readonly List<SongInfo> _songView = new List<SongInfo>();
        private readonly List<CardInfo> _cardView = new List<CardInfo>();
        private readonly List<Live2DInfo> _live2dView = new List<Live2DInfo>();

        private Camera _freeCamera;
        private Light _keyLight;
        private float _yaw = 20f;
        private float _pitch = 10f;
        private float _distance = 18f;
        private Vector3 _pivot = new Vector3(0f, 1.5f, 0f);
        private float _lightYaw = -35f;
        private float _lightPitch = 48f;
        private float _lightIntensity = 1.1f;
        private float _ambientLevel = 1f;
        private Color _bgColor = new Color(0.05f, 0.06f, 0.09f);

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

                _assetBrowser = gameObject.AddComponent<PjskAssetBrowser>();
                _assetBrowser.Initialize(_store, _loader);
                _assetBrowser.OnOpenModelBundle = OpenArbitraryModel;
                _assetBrowser.OnOpenTextureBundle = OpenArbitraryTextures;
                _assetBrowser.OnOpenAnimationBundle = OpenArbitraryAnimation;
                _assetBrowser.OnOpenLive2DBundle = OpenArbitraryLive2D;

                _mvSongs = _master.MvSongs();
                _videos = PjskVideoPlayer.Scan(_store.Root);
                if (!string.IsNullOrEmpty(_store.FallbackRoot))
                {
                    foreach (int vid in PjskVideoPlayer.Scan(_store.FallbackRoot))
                    {
                        _videos.Add(vid);
                    }
                }
                if (_videos.Count > 0)
                {
                    var listed = new HashSet<int>();
                    foreach (SongInfo song in _mvSongs) listed.Add(song.id);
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
                _status = $"{_master.Songs.Length} songs, {_mvSongs.Count} MV, {_cardList.Count} cards, {_live2dList.Count} Live2D";
            }
            catch (Exception e)
            {
                _status = "load failed: " + e.Message;
                Debug.LogError($"[ProSek] {e}");
            }

            if (PreviewCapture.Requested(out _))
            {
                _preview = gameObject.AddComponent<PreviewCapture>();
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
            PjskMaterialRemap.Ambient = _ambientLevel;

            var lightGo = new GameObject("KeyLight");
            _keyLight = lightGo.AddComponent<Light>();
            _keyLight.type = LightType.Directional;
            _keyLight.intensity = _lightIntensity;
            _keyLight.color = new Color(1f, 0.97f, 0.92f);
            lightGo.transform.rotation = Quaternion.Euler(_lightPitch, _lightYaw, 0f);

            var camGo = new GameObject("FreeCamera");
            _freeCamera = camGo.AddComponent<Camera>();
            _freeCamera.nearClipPlane = 0.05f;
            _freeCamera.farClipPlane = 800f;
            _freeCamera.clearFlags = CameraClearFlags.SolidColor;
            _freeCamera.backgroundColor = _bgColor;
            camGo.tag = "MainCamera";
            UpdateFreeCamera();
        }

        private void Update()
        {
            if (Time.unscaledDeltaTime > 0f)
            {
                float instant = 1f / Time.unscaledDeltaTime;
                _fps = _fps <= 0f ? instant : Mathf.Lerp(_fps, instant, 0.1f);
            }
            if (_preview != null)
            {
                return;
            }

            bool typing = GUIUtility.keyboardControl != 0;
            if (!typing && Input.GetKeyDown(KeyCode.Space) && _player != null && _player.IsLoaded)
            {
                _player.TogglePlay();
            }

            if (_player != null && _player.IsLoaded)
            {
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

            bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            // Pan with Middle-drag or Shift+Right-drag
            if (Input.GetMouseButton(2) || (Input.GetMouseButton(1) && shift))
            {
                float panScale = Mathf.Max(0.002f, _distance * 0.0025f);
                Vector3 right = _freeCamera.transform.right;
                Vector3 up = _freeCamera.transform.up;
                _pivot -= right * (Input.GetAxis("Mouse X") * panScale * 12f);
                _pivot -= up * (Input.GetAxis("Mouse Y") * panScale * 12f);
            }
            else if (Input.GetMouseButton(1))
            {
                _yaw += Input.GetAxis("Mouse X") * 3f;
                _pitch = Mathf.Clamp(_pitch - Input.GetAxis("Mouse Y") * 3f, -85f, 85f);
            }
            _distance = Mathf.Clamp(_distance - Input.mouseScrollDelta.y * 1.5f, 0.4f, 250f);
            UpdateFreeCamera();
        }

        private void ResetFreeCamera()
        {
            if (_mode == Mode.Live2D)
            {
                FocusOnLive2D();
            }
            else if (_mode == Mode.Characters)
            {
                FocusOnDancer();
            }
            else
            {
                _pivot = new Vector3(0f, 1.5f, 0f);
                _distance = 18f;
                _yaw = 20f;
                _pitch = 10f;
                UpdateFreeCamera();
            }
        }

        private void ApplyCameraPreset(string preset)
        {
            switch (preset)
            {
                case "front":
                    _pivot = new Vector3(0f, 1.0f, 0f);
                    _distance = 3.2f;
                    _yaw = 180f;
                    _pitch = 4f;
                    break;
                case "face":
                    _pivot = new Vector3(0f, 1.45f, 0f);
                    _distance = 1.15f;
                    _yaw = 180f;
                    _pitch = 2f;
                    break;
                case "side":
                    _pivot = new Vector3(0f, 1.0f, 0f);
                    _distance = 3.2f;
                    _yaw = 90f;
                    _pitch = 6f;
                    break;
                case "stage":
                    _pivot = new Vector3(0f, 2.0f, 0f);
                    _distance = 18f;
                    _yaw = 180f;
                    _pitch = 14f;
                    break;
            }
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
                if (_video.Image != null)
                {
                    GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), _video.Image, ScaleMode.ScaleToFit);
                }
                if (GUI.Button(new Rect(Screen.width - 130f, 12f, 110f, 30f), "Stop 2D MV"))
                {
                    _stopVideoRequested = true;
                }
                GUILayout.Label($"2D MV {_video.Time:F1}s / {_video.Length:F1}s");
                return;
            }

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
                if (GUI.Button(new Rect(8, 8, 96, 26), "Show UI"))
                {
                    _uiHidden = false;
                }
                return;
            }

            DrawTopBar();
            DrawSidebar();

            if (_showLightingPanel)
            {
                DrawCameraAndLightingPanel();
            }

            if (_assetBrowser != null && _assetBrowser.IsBusy)
            {
                DrawBusyBanner();
            }

            switch (_mode)
            {
                case Mode.Songs:
                    DrawDetails();
                    break;
                case Mode.Characters:
                    DrawCharacterDetails();
                    break;
                case Mode.Live2D:
                    DrawLive2DDetails();
                    break;
                case Mode.Cards:
                    DrawCardDetails();
                    break;
                case Mode.Audio:
                    _assetBrowser?.DrawDetailsPanel(true);
                    break;
                case Mode.Assets:
                    _assetBrowser?.DrawDetailsPanel(false);
                    break;
            }
        }

        private void DrawBusyBanner()
        {
            GUILayout.BeginArea(new Rect(336f, Screen.height - 42f, 480f, 34f), GUI.skin.box);
            GUILayout.BeginHorizontal();
            GUILayout.Label(_assetBrowser.BusyMessage, GUILayout.Width(370f));
            if (GUILayout.Button("Cancel", GUILayout.Width(80f)))
            {
                _assetBrowser.CancelCurrentOperation();
            }
            GUILayout.EndHorizontal();
            GUILayout.EndArea();
        }

        private void DrawTopBar()
        {
            GUILayout.BeginArea(new Rect(336, 8, Screen.width - 344, 30));
            GUILayout.BeginHorizontal(GUI.skin.box);
            if (GUILayout.Button("Songs", GUILayout.Width(68))) _deferred = () => SwitchMode(Mode.Songs);
            if (GUILayout.Button("Characters", GUILayout.Width(92))) _deferred = () => SwitchMode(Mode.Characters);
            if (GUILayout.Button("Cards", GUILayout.Width(64))) _deferred = () => SwitchMode(Mode.Cards);
            if (GUILayout.Button("Live2D", GUILayout.Width(68))) _deferred = () => SwitchMode(Mode.Live2D);
            if (GUILayout.Button("Audio", GUILayout.Width(64)))
            {
                _deferred = () =>
                {
                    SwitchMode(Mode.Audio);
                    _assetBrowser?.SetFilterPreset("audio");
                };
            }
            if (GUILayout.Button("Assets", GUILayout.Width(68)))
            {
                _deferred = () =>
                {
                    SwitchMode(Mode.Assets);
                    _assetBrowser?.EnsureIndexLoaded();
                };
            }
            if (GUILayout.Button("Cam/Light", GUILayout.Width(84)))
            {
                _deferred = () => _showLightingPanel = !_showLightingPanel;
            }
            if (GUILayout.Button("Hide UI", GUILayout.Width(68))) _deferred = () => _uiHidden = true;
            if (GUILayout.Button("Capture", GUILayout.Width(72)))
            {
                string file = $"ProSek_{DateTime.Now:yyyyMMdd_HHmmss}.png";
                ScreenCapture.CaptureScreenshot(file);
                _status = "captured " + file;
            }
            GUILayout.FlexibleSpace();
            GUILayout.Label($"{_fps:F0} fps");
            GUILayout.Label(Shorten(_status, 80));
            GUILayout.EndHorizontal();
            GUILayout.EndArea();
        }

        private void DrawCameraAndLightingPanel()
        {
            GUILayout.BeginArea(new Rect(336f, 44f, 320f, 270f), GUI.skin.box);
            GUILayout.Label("Camera & Lighting (Right=Orbit, Mid/Shift+Right=Pan)");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Reset")) ResetFreeCamera();
            if (GUILayout.Button("Front")) ApplyCameraPreset("front");
            if (GUILayout.Button("Face")) ApplyCameraPreset("face");
            if (GUILayout.Button("Side")) ApplyCameraPreset("side");
            if (GUILayout.Button("Stage")) ApplyCameraPreset("stage");
            GUILayout.EndHorizontal();

            GUILayout.Label($"Key Light Intensity: {_lightIntensity:F2}");
            float nextInt = GUILayout.HorizontalSlider(_lightIntensity, 0f, 3f);
            if (Mathf.Abs(nextInt - _lightIntensity) > 0.001f)
            {
                _lightIntensity = nextInt;
                if (_keyLight != null) _keyLight.intensity = _lightIntensity;
            }

            GUILayout.Label($"Light Angle: {_lightYaw:F0} deg");
            float nextYaw = GUILayout.HorizontalSlider(_lightYaw, -180f, 180f);
            if (Mathf.Abs(nextYaw - _lightYaw) > 0.1f)
            {
                _lightYaw = nextYaw;
                if (_keyLight != null) _keyLight.transform.rotation = Quaternion.Euler(_lightPitch, _lightYaw, 0f);
            }

            GUILayout.Label($"Ambient Brightness: {_ambientLevel:F2}");
            float nextAmb = GUILayout.HorizontalSlider(_ambientLevel, 0f, 2f);
            if (Mathf.Abs(nextAmb - _ambientLevel) > 0.001f)
            {
                _ambientLevel = nextAmb;
                PjskMaterialRemap.Ambient = _ambientLevel;
            }

            GUILayout.Label("Background Color:");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Dark")) SetBg(new Color(0.05f, 0.06f, 0.09f));
            if (GUILayout.Button("Grey")) SetBg(new Color(0.22f, 0.24f, 0.27f));
            if (GUILayout.Button("Light")) SetBg(new Color(0.78f, 0.80f, 0.84f));
            if (GUILayout.Button("Green")) SetBg(new Color(0.0f, 0.65f, 0.15f));
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            float r = GUILayout.HorizontalSlider(_bgColor.r, 0f, 1f, GUILayout.Width(95));
            float g = GUILayout.HorizontalSlider(_bgColor.g, 0f, 1f, GUILayout.Width(95));
            float b = GUILayout.HorizontalSlider(_bgColor.b, 0f, 1f, GUILayout.Width(95));
            if (r != _bgColor.r || g != _bgColor.g || b != _bgColor.b)
            {
                SetBg(new Color(r, g, b, 1f));
            }
            GUILayout.EndHorizontal();
            GUILayout.EndArea();
        }

        private void SetBg(Color c)
        {
            _bgColor = c;
            if (_freeCamera != null)
            {
                _freeCamera.backgroundColor = _bgColor;
            }
        }

        private static string Shorten(string text, int max)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= max)
            {
                return text;
            }
            return text.Substring(0, max - 1) + "...";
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
            if (mode != Mode.Live2D)
            {
                ClearLive2D();
            }
            if (_freeCamera != null)
            {
                _freeCamera.enabled = mode != Mode.Cards;
            }
        }

        private void DrawSidebar()
        {
            GUILayout.BeginArea(new Rect(8, 8, 320, Screen.height - 16), GUI.skin.box);
            GUILayout.Label("Project Sekai Viewer");

            switch (_mode)
            {
                case Mode.Songs:
                    DrawSongList();
                    break;
                case Mode.Characters:
                    DrawCharacterList();
                    break;
                case Mode.Live2D:
                    DrawLive2DList();
                    break;
                case Mode.Cards:
                    DrawCardList();
                    break;
                case Mode.Audio:
                    DrawAudioSongList();
                    break;
                case Mode.Assets:
                    _assetBrowser?.DrawSidebarList();
                    break;
            }

            GUILayout.Label($"bundles cached in RAM: {(_loader != null ? _loader.LoadedCount : 0)} (evicted: {(_loader != null ? _loader.EvictionCount : 0)})");
            GUILayout.EndArea();
        }

        private void DrawAudioSongList()
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("Filter", GUILayout.Width(40));
            _filter = GUILayout.TextField(_filter ?? string.Empty, GUILayout.Width(250));
            GUILayout.EndHorizontal();

            _audioScroll = GUILayout.BeginScrollView(_audioScroll, GUILayout.ExpandHeight(true));
            if (_master != null)
            {
                string needle = (_filter ?? string.Empty).Trim();
                foreach (SongInfo song in _master.Songs)
                {
                    if (song.vocals == null || song.vocals.Length == 0) continue;
                    if (needle.Length > 0 &&
                        song.title.IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0 &&
                        song.id.ToString().IndexOf(needle, StringComparison.Ordinal) < 0)
                    {
                        continue;
                    }
                    string suffix = song.vocals[0].assetbundleName;
                    if (GUILayout.Button($"{song.id,4}  {song.title} [{suffix}]"))
                    {
                        string pickedSuffix = suffix;
                        _deferred = () => _assetBrowser?.PlaySongVocal(pickedSuffix);
                    }
                }
            }
            GUILayout.EndScrollView();
        }

        private void RefreshViews()
        {
            _songView.Clear();
            string songNeedle = (_filter ?? string.Empty).Trim();
            if (_mvSongs != null)
            {
                foreach (SongInfo song in _mvSongs)
                {
                    if (_showOnlyCached && !song.MvPlayable) continue;
                    if (songNeedle.Length > 0 &&
                        song.title.IndexOf(songNeedle, StringComparison.OrdinalIgnoreCase) < 0 &&
                        song.id.ToString().IndexOf(songNeedle, StringComparison.Ordinal) < 0)
                    {
                        continue;
                    }
                    _songView.Add(song);
                }
            }
            _songView.Sort((a, b) =>
            {
                bool exactA = a.id.ToString() == songNeedle;
                bool exactB = b.id.ToString() == songNeedle;
                if (exactA != exactB) return exactA ? -1 : 1;
                return a.id.CompareTo(b.id);
            });
            if (songNeedle != _songNeedle)
            {
                _songNeedle = songNeedle;
                _songScroll = Vector2.zero;
            }

            _cardView.Clear();
            string cardNeedle = (_cardFilter ?? string.Empty).Trim();
            if (_cardList != null)
            {
                foreach (CardInfo card in _cardList)
                {
                    if (_showOnlyCachedCards && !card.cached) continue;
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
                    if (_showOnlyCachedLive2D && !model.cached) continue;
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
                        if (_player != null && _player.IsLoaded) StopPlayback();
                        _selected = picked;
                    };
                }
                GUI.color = prev;
            }
            if (_songView.Count == 0) GUILayout.Label("(nothing matches)");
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
            if (_selected == null) return;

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

            if (_store != null && _videos.Contains(_selected.id) && GUILayout.Button("Play 2D MV"))
            {
                _deferred = Play2DMV;
            }

            if (_player != null && !string.IsNullOrEmpty(_player.LastError))
            {
                GUILayout.Label("error: " + _player.LastError);
            }
            GUILayout.EndArea();
        }

        private void DrawTransport()
        {
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(_player.IsPlaying ? "Pause" : "Play", GUILayout.Width(70))) _player.TogglePlay();
            if (GUILayout.Button("Restart", GUILayout.Width(70))) _player.Seek(0f);
            if (GUILayout.Button("Stop", GUILayout.Width(60))) _deferred = StopPlayback;
            GUILayout.EndHorizontal();

            float duration = Mathf.Max(_player.CameraDuration, 0.01f);
            GUILayout.Label($"{_player.CameraTime:F2}s / {duration:F2}s");
            float seek = GUILayout.HorizontalSlider((float)_player.CameraTime, 0f, duration);
            if (Mathf.Abs(seek - (float)_player.CameraTime) > 0.001f) _player.Seek(seek);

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
                : (_audio.IsReady ? $"audio {_audio.Length:F1}s" : (_audio.LastError ?? "loading audio"));
            GUILayout.Label(audioState);
        }

        private void DrawCharacterDetails()
        {
            float w = 360f;
            GUILayout.BeginArea(new Rect(Screen.width - w - 8, 44, w, Screen.height - 60f), GUI.skin.box);
            GUILayout.Label("3D Model, Animation & Export");
            GUILayout.Label("Right-drag: Orbit | Mid/Shift+Right: Pan | Scroll: Zoom");

            if (_dancers != null && _dancers.DancerCount > 0)
            {
                GameObject modelGo = _dancers.Dancers[0];
                GUILayout.Label($"Model: {modelGo.name}");

                // Export controls (glTF primary, FBX secondary)
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Export glTF (.glb)"))
                {
                    ExportLoadedModel(modelGo, _dancers.ActiveClip, true);
                }
                if (GUILayout.Button("Export FBX (.fbx)"))
                {
                    ExportLoadedModel(modelGo, _dancers.ActiveClip, false);
                }
                GUILayout.EndHorizontal();

                GUILayout.Space(6f);
                GUILayout.Label("Load Dance/Face Clips by Song ID:");
                GUILayout.BeginHorizontal();
                _animSongIdInput = GUILayout.TextField(_animSongIdInput ?? "1", GUILayout.Width(80));
                if (GUILayout.Button("Load Clips"))
                {
                    if (int.TryParse(_animSongIdInput, out int sid))
                    {
                        int n = _dancers.LoadAnimationBundle(PjskPaths.Timeline(sid, "character"));
                        _status = n > 0 ? $"loaded {n} clip(s) from song {sid:0000}" : $"no clips: {_dancers.LastError}";
                    }
                }
                GUILayout.EndHorizontal();

                if (_dancers.AvailableClips.Count > 0)
                {
                    GUILayout.Label("Clip Selection:");
                    for (int i = 0; i < _dancers.AvailableClips.Count; i++)
                    {
                        AnimationClip c = _dancers.AvailableClips[i];
                        string mark = i == _dancers.SelectedClipIndex ? " *" : string.Empty;
                        if (GUILayout.Button($"{c.name} ({c.length:F1}s){mark}"))
                        {
                            int pick = i;
                            _dancers.SelectClip(pick);
                        }
                    }

                    GUILayout.BeginHorizontal();
                    if (GUILayout.Button(_dancers.StandalonePlaying ? "Pause" : "Play", GUILayout.Width(70)))
                    {
                        _dancers.StandalonePlaying = !_dancers.StandalonePlaying;
                    }
                    if (GUILayout.Button("Restart", GUILayout.Width(70)))
                    {
                        _dancers.SeekStandalone(0f);
                    }
                    _dancers.StandaloneLoop = GUILayout.Toggle(_dancers.StandaloneLoop, "Loop", GUILayout.Width(60));
                    GUILayout.EndHorizontal();

                    float dur = Mathf.Max(0.01f, _dancers.MotionDuration);
                    GUILayout.Label($"Scrub: {_dancers.StandaloneTime:F2}s / {dur:F2}s");
                    float nextT = GUILayout.HorizontalSlider(_dancers.StandaloneTime, 0f, dur);
                    if (Mathf.Abs(nextT - _dancers.StandaloneTime) > 0.02f)
                    {
                        _dancers.SeekStandalone(nextT);
                    }

                    GUILayout.Label($"Speed: {_dancers.PlaybackSpeed:F2}x");
                    GUILayout.BeginHorizontal();
                    if (GUILayout.Button("0.5x", GUILayout.Width(50))) _dancers.PlaybackSpeed = 0.5f;
                    if (GUILayout.Button("1.0x", GUILayout.Width(50))) _dancers.PlaybackSpeed = 1.0f;
                    if (GUILayout.Button("2.0x", GUILayout.Width(50))) _dancers.PlaybackSpeed = 2.0f;
                    _dancers.PlaybackSpeed = GUILayout.HorizontalSlider(_dancers.PlaybackSpeed, 0.1f, 3.0f);
                    GUILayout.EndHorizontal();
                }
            }
            else
            {
                GUILayout.Label("Pick a character on the left (or open a model in Assets).");
            }

            if (_dancers != null && !string.IsNullOrEmpty(_dancers.LastError))
            {
                GUILayout.Label("error: " + _dancers.LastError);
            }
            GUILayout.EndArea();
        }

        private void ExportLoadedModel(GameObject modelGo, AnimationClip clip, bool glb)
        {
            try
            {
                string dir = PjskExporter.DefaultExportDirectory();
                string ext = glb ? ".glb" : ".fbx";
                string safeName = string.IsNullOrEmpty(modelGo.name) ? "model" : modelGo.name;
                string outPath = Path.Combine(dir, $"{safeName}_{DateTime.Now:HHmmss}{ext}");
                if (glb) PjskExporter.ExportGlb(modelGo, outPath, clip);
                else PjskExporter.ExportFbx(modelGo, outPath, clip);
                _status = "Exported " + outPath;
            }
            catch (Exception e)
            {
                _status = "Export failed: " + e.Message;
                Debug.LogError($"[ProSek] export failed: {e}");
            }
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
            if (_cardView.Count == 0) GUILayout.Label("(nothing matches)");
            GUILayout.EndScrollView();
        }

        private void ShowCard(CardInfo card)
        {
            StopPlayback();
            ClearLive2D();
            _mode = Mode.Cards;
            if (_freeCamera != null) _freeCamera.enabled = false;

            if (_cards == null)
            {
                _cards = gameObject.GetComponent<CardBrowser>() ?? gameObject.AddComponent<CardBrowser>();
                _cards.Initialize(_loader);
            }
            _cards.Show(card);
            _status = _cards.HasCard ? $"{card.prefix} ({card.rarity}, {card.attr})" : "card failed: " + _cards.LastError;
        }

        private void DrawCardDetails()
        {
            if (_cards == null || !_cards.HasCard) return;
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
            if (_live2dView.Count == 0) GUILayout.Label("(nothing matches)");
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
                    GUILayout.Label($"parameters: {_live2d.ParameterCount}   masked: {_live2d.MaskedDrawableCount}");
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
            if (_loader == null || info == null) return;
            OpenArbitraryLive2D(info.bundle);
        }

        private void OpenArbitraryLive2D(string bundleName)
        {
            StopPlayback();
            _mode = Mode.Live2D;
            if (_player != null) _player.UnloadStage();
            if (_dancers != null && _dancers.DancerCount > 0) _dancers.Clear();
            if (_freeCamera != null) _freeCamera.enabled = true;

            _live2d = gameObject.GetComponent<Live2DViewer>() ?? gameObject.AddComponent<Live2DViewer>();
            bool ok = _live2d.Load(_loader, bundleName);
            _status = ok ? $"Live2D {bundleName}: {_live2d.DrawableCount} drawables" : "Live2D failed: " + _live2d.LastError;
            if (ok) FocusOnLive2D();
        }

        private void OpenArbitraryModel(string bundleName)
        {
            StopPlayback();
            ClearLive2D();
            _mode = Mode.Characters;
            if (_player != null) _player.UnloadStage();
            if (_freeCamera != null) _freeCamera.enabled = true;

            _dancers = gameObject.GetComponent<CharacterPlayer>() ?? gameObject.AddComponent<CharacterPlayer>();
            _dancers.Initialize(_loader, _master);
            bool ok = _dancers.LoadArbitraryModelBundle(bundleName);
            _status = ok ? $"Loaded model {bundleName}" : $"Model load failed: {_dancers.LastError}";
            FocusOnDancer();
        }

        private void OpenArbitraryTextures(string bundleName)
        {
            StopPlayback();
            ClearLive2D();
            _mode = Mode.Cards;
            if (_freeCamera != null) _freeCamera.enabled = false;

            _cards = gameObject.GetComponent<CardBrowser>() ?? gameObject.AddComponent<CardBrowser>();
            _cards.Initialize(_loader);
            _cards.ShowBundle(bundleName, bundleName);
            _status = _cards.HasCard ? $"Textures: {bundleName}" : $"Texture load failed: {_cards.LastError}";
        }

        private void OpenArbitraryAnimation(string bundleName)
        {
            _mode = Mode.Characters;
            if (_dancers == null || _dancers.DancerCount == 0)
            {
                _dancers = gameObject.GetComponent<CharacterPlayer>() ?? gameObject.AddComponent<CharacterPlayer>();
                _dancers.Initialize(_loader);
                _dancers.LoadDancers(0, new[] { 21 }, false);
                FocusOnDancer();
            }
            int n = _dancers.LoadAnimationBundle(bundleName);
            _status = n > 0 ? $"Loaded {n} clip(s) from {bundleName}" : $"Animation failed: {_dancers.LastError}";
        }

        private void ClearLive2D()
        {
            if (_live2d != null && _live2d.IsLoaded) _live2d.Clear();
        }

        private void FocusOnLive2D()
        {
            _pivot = Vector3.zero;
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
            _selectedCharacter = character;

            if (_player != null) _player.UnloadStage();
            if (_freeCamera != null) _freeCamera.enabled = true;

            _dancers = gameObject.GetComponent<CharacterPlayer>() ?? gameObject.AddComponent<CharacterPlayer>();
            _dancers.Initialize(_loader, _master);
            int loaded = _dancers.LoadDancers(0, new[] { character.id }, false);
            _status = loaded > 0 ? $"loaded {character.FullName}" : $"no 3D model on disk for {character.FullName}";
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
            if (_player == null || _selected == null) return;

            RememberSelection();
            ClearLive2D();
            _assetBrowser?.StopAudio();
            _player.LoadStage(_selected.ResolvedStageId);
            _player.LoadStageAccessories(_selected.id);
            _player.PlayStageClips(_selected.id);
            _player.LoadEffectTimeline(_selected.id);
            _player.LoadLightTimeline(_selected.id);
            if (!_player.PlayCamera(_selected.id))
            {
                _status = "camera load failed: " + _player.LastError;
                return;
            }

            List<string> moved = _player.DiscoverBindings();
            if (moved.Count > 0) _player.AttachCameraToBinding();

            if (_dancers == null)
            {
                _dancers = gameObject.GetComponent<CharacterPlayer>() ?? gameObject.AddComponent<CharacterPlayer>();
                _dancers.Initialize(_loader);
            }
            int dancers = _dancers.LoadDancers(_selected.id, _selected.mvCharacters);
            _player.AddSink(_dancers);

            LoadAudioFor(_selected);

            if (_freeCamera != null) _freeCamera.enabled = false;

            _player.Seek(0f);
            _player.Play();
            _status = $"{_selected.title}: {dancers} dancer(s), {moved.Count} camera binding(s)";
        }

        private void LoadAudioFor(SongInfo song)
        {
            if (_audio == null)
            {
                _audio = gameObject.GetComponent<PjskAudio>() ?? gameObject.AddComponent<PjskAudio>();
            }
            _player.AddSink(_audio);
            string suffix = song.vocals != null && song.vocals.Length > 0 ? song.vocals[0].assetbundleName : null;
            if (string.IsNullOrEmpty(suffix))
            {
                _status = song.title + ": no vocal bundle for this song";
                return;
            }
            StartCoroutine(_audio.LoadCoroutine(_store, suffix));
        }

        private void Play2DMV()
        {
            if (_selected == null || _store == null) return;
            string path = PjskVideoPlayer.Find(_store.Root, _selected.id)
                          ?? (!string.IsNullOrEmpty(_store.FallbackRoot)
                              ? PjskVideoPlayer.Find(_store.FallbackRoot, _selected.id)
                              : null);
            if (path == null)
            {
                _status = "no converted 2D MV for this song";
                return;
            }
            StopPlayback();
            _mode = Mode.Songs;
            _video = gameObject.GetComponent<PjskVideoPlayer>() ?? gameObject.AddComponent<PjskVideoPlayer>();
            _status = _video.Play(path) ? $"2D MV: {Path.GetFileName(path)}" : "2D MV failed: " + _video.LastError;
        }

        private void StopVideo()
        {
            if (_video != null) _video.Stop();
        }

        private void StopPlayback()
        {
            StopVideo();
            if (_player != null)
            {
                if (_dancers != null) _player.RemoveSink(_dancers);
                if (_audio != null)
                {
                    _player.RemoveSink(_audio);
                    _audio.Unload();
                }
                _player.StopCamera();
            }
            if (_freeCamera != null) _freeCamera.enabled = true;
        }
    }
}
