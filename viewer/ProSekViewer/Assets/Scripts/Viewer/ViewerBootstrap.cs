using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using ProSek.Core;
using CharacterInfo = ProSek.Core.CharacterInfo;

namespace ProSek.Viewer
{
    /// <summary>
    /// Main application shell: All 746 Songs (3D MV, 2D MV, Original MV, Audio),
    /// Stages & 3D Areas Browser, 3D Character & Model Viewer with Animation & glTF/FBX Export,
    /// Cards/Texture Inspector, Live2D, Audio Player, and Manifest Asset Browser.
    /// </summary>
    public class ViewerBootstrap : MonoBehaviour
    {
        private enum Mode
        {
            Songs,
            Stages,
            Characters,
            Cards,
            Live2D,
            Audio,
            Assets,
        }

        private sealed class StageBrowserItem
        {
            public string Kind;      // "Stage", "Deco", "Area"
            public string Label;
            public string Bundle;
            public int StageId;      // >0 for live_pv/model/stage/{id}
            public bool Cached;
        }

        private static readonly string[] SongFilterLabels = { "All", "3D", "2D", "Orig", "Audio" };
        private static readonly string[] StageFilterLabels = { "All", "Stages", "Decos", "Areas" };

        private PjskMaster _master;
        private PjskStore _store;
        private PjskBundleLoader _loader;
        private LivePvPlayer _player;
        private CharacterPlayer _dancers;
        private readonly ModelCast _cast = new ModelCast();
        private bool _showCast;
        private PjskAudio _audio;
        private CardBrowser _cards;
        private Live2DViewer _live2d;
        private PjskVideoPlayer _video;
        private PjskAssetBrowser _assetBrowser;
        private PjskRecorder _recorder;
        private PreviewCapture _preview;
        private bool _portraitBatch;

        private Mode _mode = Mode.Songs;

        private List<SongInfo> _allSongs = new List<SongInfo>();
        private List<StageBrowserItem> _stageItems = new List<StageBrowserItem>();
        private List<StageInfo> _cachedStages = new List<StageInfo>();
        private List<CardInfo> _cardList = new List<CardInfo>();
        private List<Live2DInfo> _live2dList = new List<Live2DInfo>();
        private HashSet<int> _videos = new HashSet<int>();

        private Vector2 _songScroll;
        private Vector2 _stageScroll;
        private Vector2 _characterScroll;
        private Vector2 _cardScroll;
        private Vector2 _live2dScroll;
        private Vector2 _audioScroll;

        private string _filter = string.Empty;
        private int _songFilterMode;
        private string _stageFilter = string.Empty;
        private int _stageFilterMode;
        private string _cardFilter = string.Empty;
        private string _live2dFilter = string.Empty;
        private string _animSongIdInput = "1";
        private string _songNeedle = string.Empty;

        private SongInfo _selected;
        private int _selectedVocalIdx;
        private int _selectedStageOverrideId;
        private Texture2D _selectedJacketTex;
        private int _selectedJacketSongId = -1;

        private StageBrowserItem _selectedStageItem;
        private GameObject _activeStageOrSceneGo;
        private CharacterInfo _selectedCharacter;
        private Live2DInfo _live2dSelected;

        private string _status = "starting";
        private bool _showOnlyCached;
        private bool _showOnlyCachedCards = true;
        private bool _showOnlyCachedLive2D = true;
        private bool _uiHidden;
        private bool _showCreditWhenHidden = true;
        private float _uiHiddenHintUntil;
        private bool _showLightingPanel;
        private bool _showExportPanel;
        private Vector2 _exportScroll;
        private bool _exportIncludeAnim = true;
        private bool _exportShadowOff;
        private string _lastExportSummary = string.Empty;
        private bool _stopVideoRequested;
        private bool _audioOnlyMode;
        private float _fps;
        private Action _deferred;

        private readonly List<SongInfo> _songView = new List<SongInfo>();
        private readonly List<StageBrowserItem> _stageView = new List<StageBrowserItem>();
        private readonly List<CardInfo> _cardView = new List<CardInfo>();
        private readonly List<Live2DInfo> _live2dView = new List<Live2DInfo>();

        private Camera _freeCamera;
        private Light _keyLight;
        private float _yaw = 20f;
        private float _pitch = 10f;
        private float _distance = 18f;
        private Vector3 _pivot = new Vector3(0f, 1.5f, 0f);
        private float _lightYaw = 155f;
        private float _lightPitch = 32f;
        private float _lightIntensity = 1.1f;
        private float _ambientLevel = 1f;
        private Color _bgColor = new Color(0.05f, 0.06f, 0.09f);
        private GUISkin _styledSkin;
        private Texture2D _panelBgTex;
        private Texture2D _btnBgTex;
        private Texture2D _btnHoverTex;
        private Texture2D _fieldBgTex;

        private void RestoreSelection()
        {
            int last = PlayerPrefs.GetInt("ProSek.LastSong", 0);
            if (last <= 0)
            {
                return;
            }
            foreach (SongInfo song in _allSongs)
            {
                if (song.id == last)
                {
                    SelectSong(song);
                    return;
                }
            }
        }

        private void SelectSong(SongInfo song)
        {
            _selected = song;
            _cast.SelectSong(song?.id ?? -1);
            _selectedVocalIdx = 0;
            _selectedStageOverrideId = song != null ? song.ResolvedStageId : 1;
            LoadSelectedJacket(song);
        }

        private void LoadSelectedJacket(SongInfo song)
        {
            if (song == null || song.id == _selectedJacketSongId)
            {
                return;
            }
            _selectedJacketSongId = song.id;
            _selectedJacketTex = null;
            if (string.IsNullOrEmpty(song.jacketBundle) || _loader == null || !_store.Exists(song.jacketBundle))
            {
                return;
            }
            try
            {
                AssetBundle ab = _loader.LoadWithDependencies(song.jacketBundle);
                Texture2D[] texs = ab.LoadAllAssets<Texture2D>();
                if (texs != null && texs.Length > 0)
                {
                    _selectedJacketTex = texs[0];
                }
            }
            catch (Exception)
            {
                _selectedJacketTex = null;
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

        private void BuildStageBrowserItems()
        {
            _stageItems.Clear();
            _cachedStages.Clear();
            if (_master == null)
            {
                return;
            }
            foreach (StageInfo st in _master.Stages)
            {
                if (st == null) continue;
                string bundle = string.IsNullOrEmpty(st.bundle) ? PjskPaths.Stage(st.id) : st.bundle;
                bool cached = _store != null && _store.Exists(bundle);
                st.bundle = bundle;
                st.cached = cached;
                if (cached)
                {
                    _cachedStages.Add(st);
                }
                _stageItems.Add(new StageBrowserItem
                {
                    Kind = "Stage",
                    Label = $"{st.id:0000}  {st.name}",
                    Bundle = bundle,
                    StageId = st.id,
                    Cached = cached,
                });
            }
            foreach (SceneBundleInfo deco in _master.StageDecorations)
            {
                if (deco == null) continue;
                bool cached = _store != null && _store.Exists(deco.bundle);
                _stageItems.Add(new StageBrowserItem
                {
                    Kind = "Deco",
                    Label = deco.name,
                    Bundle = deco.bundle,
                    StageId = 0,
                    Cached = cached,
                });
            }
            foreach (SceneBundleInfo area in _master.Areas)
            {
                if (area == null) continue;
                bool cached = _store != null && _store.Exists(area.bundle);
                _stageItems.Add(new StageBrowserItem
                {
                    Kind = "Area",
                    Label = string.IsNullOrEmpty(area.name) ? area.id : $"{area.id}  {area.name}",
                    Bundle = area.bundle,
                    StageId = 0,
                    Cached = cached,
                });
            }
        }

        public void Awake()
        {
            var args = Environment.GetCommandLineArgs();
            int portraitArg = Array.IndexOf(args, "--cache-portraits");
            if (Application.isBatchMode && portraitArg >= 0 && portraitArg + 1 < args.Length)
            {
                _portraitBatch = true;
                StartCoroutine(_cast.CachePortraits(args[portraitArg + 1], Array.IndexOf(args, "--cached-only") >= 0));
                return;
            }
            try
            {
                _master = PjskMaster.Load();
                _store = new PjskStore();
                _master.RefreshCacheFlags(_store);
                _loader = new PjskBundleLoader(_store);
                _player = gameObject.AddComponent<LivePvPlayer>();
                _player.Initialize(_loader);
                _recorder = gameObject.AddComponent<PjskRecorder>();

                _assetBrowser = gameObject.AddComponent<PjskAssetBrowser>();
                _assetBrowser.Initialize(_store, _loader);
                _assetBrowser.OnOpenModelBundle = OpenArbitraryModel;
                _assetBrowser.OnOpenTextureBundle = OpenArbitraryTextures;
                _assetBrowser.OnOpenAnimationBundle = OpenArbitraryAnimation;
                _assetBrowser.OnOpenLive2DBundle = OpenArbitraryLive2D;

                _allSongs = _master.AllSongs();
                _videos = PjskVideoPlayer.Scan(_store.Root);
                if (!string.IsNullOrEmpty(_store.FallbackRoot))
                {
                    foreach (int vid in PjskVideoPlayer.Scan(_store.FallbackRoot))
                    {
                        _videos.Add(vid);
                    }
                }
                foreach (int vid in PjskVideoPlayer.Scan(PjskStore.ResolveDiskCacheRoot()))
                {
                    _videos.Add(vid);
                }
                BuildStageBrowserItems();
                _cardList = new List<CardInfo>(_master.Cards);
                _live2dList = new List<Live2DInfo>(_master.Live2Ds);
                RestoreSelection();

                int mv3dCount = 0;
                int mv2dCount = 0;
                foreach (SongInfo s in _allSongs)
                {
                    if (s.MvPlayable) mv3dCount++;
                    if (s.Any2dVideoPlayable || _videos.Contains(s.id)) mv2dCount++;
                }
                _status = $"{_allSongs.Count} songs ({mv3dCount} 3D, {mv2dCount} 2D/Orig), {_cachedStages.Count} stages, {_master.Areas.Length} areas";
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
            if (_preview != null || _portraitBatch)
            {
                return;
            }

            _cast.TickPortraits(_showCast && _mode == Mode.Songs && !_uiHidden && _selected != null &&
                !(_player && _player.IsPlaying) && !(_video && _video.IsPlaying) &&
                !(_recorder && (_recorder.IsRecording || _recorder.IsFinalizing)));
            if (_showCast && _cast.IsModalOpen)
            {
                if (Input.GetKeyDown(KeyCode.Escape)) _cast.CloseModal();
                return;
            }
            bool typing = GUIUtility.keyboardControl != 0;
            if (!typing && (Input.GetKeyDown(KeyCode.H) || Input.GetKeyDown(KeyCode.F1)))
            {
                SetUiHidden(!_uiHidden);
            }
            if (!typing && Input.GetKeyDown(KeyCode.Escape))
            {
                if (_uiHidden)
                {
                    SetUiHidden(false);
                }
                else if (_showExportPanel || _showLightingPanel)
                {
                    _showExportPanel = false;
                    _showLightingPanel = false;
                }
            }
            if (!typing && (Input.GetKeyDown(KeyCode.R) || Input.GetKeyDown(KeyCode.F9)))
            {
                ToggleRecording();
            }
            if (!typing && Input.GetKeyDown(KeyCode.F12))
            {
                CaptureCleanScreenshotNow();
            }
            if (!typing && Input.GetKeyDown(KeyCode.E))
            {
                _showExportPanel = !_showExportPanel;
                if (_showExportPanel) _showLightingPanel = false;
            }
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

        private void LateUpdate()
        {
            if (_preview != null || _recorder == null || !_recorder.IsRecording)
            {
                return;
            }
            if (_audio != null && _audio.IsReady && !string.IsNullOrEmpty(_audio.LoadedFilePath))
            {
                _recorder.SetLateAudioSource(_audio.LoadedFilePath, CurrentAudioCaptureTime());
            }
            Texture vidTex = (_video != null && _video.IsPlaying) ? _video.Image : null;
            LivePvPlayer activePv = (_player != null && _player.IsLoaded) ? _player : null;
            _recorder.CaptureFrame(activePv, _freeCamera, vidTex);

            if (activePv != null && !activePv.Loop && !activePv.IsPlaying &&
                activePv.CameraDuration > 1f && activePv.CameraTime >= activePv.CameraDuration - 0.05)
            {
                StopRecordingNow();
            }
        }

        private void SetUiHidden(bool hidden)
        {
            _uiHidden = hidden;
            if (hidden)
            {
                _uiHiddenHintUntil = Time.unscaledTime + 2.2f;
            }
        }

        private float CurrentAudioCaptureTime()
        {
            if (_player != null && _player.IsLoaded)
            {
                float off = _audio != null ? _audio.AudioOffset : 0f;
                return Mathf.Max(0f, (float)_player.CameraTime + off);
            }
            if (_audio != null && _audio.IsReady)
            {
                return Mathf.Max(0f, _audio.Time);
            }
            return 0f;
        }

        private string ActiveCaptureTag()
        {
            if (_selected != null && ((_player != null && _player.IsLoaded) || (_video != null && _video.IsPlaying)))
            {
                return $"mv_{_selected.id:0000}";
            }
            if (_mode == Mode.Stages && _selectedStageItem != null)
            {
                return $"stage_{_selectedStageItem.StageId:0000}";
            }
            if (_mode == Mode.Characters && _selectedCharacter != null)
            {
                return $"chr_{_selectedCharacter.id:00}";
            }
            if (_mode == Mode.Live2D && _live2dSelected != null)
            {
                return _live2dSelected.assetName;
            }
            return _mode.ToString().ToLowerInvariant();
        }

        private void CaptureCleanScreenshotNow()
        {
            if (_recorder == null)
            {
                _recorder = gameObject.GetComponent<PjskRecorder>() ?? gameObject.AddComponent<PjskRecorder>();
            }
            Texture vidTex = (_video != null && _video.IsPlaying) ? _video.Image : null;
            LivePvPlayer activePv = (_player != null && _player.IsLoaded) ? _player : null;
            string saved = _recorder.CaptureCleanScreenshot(activePv, _freeCamera, vidTex, ActiveCaptureTag());
            _status = "Captured " + Path.GetFileName(saved);
        }

        private void ToggleRecording()
        {
            if (_recorder == null)
            {
                _recorder = gameObject.GetComponent<PjskRecorder>() ?? gameObject.AddComponent<PjskRecorder>();
            }
            if (_recorder.IsFinalizing)
            {
                return;
            }
            if (_recorder.IsRecording)
            {
                StopRecordingNow();
                return;
            }

            string audioPath = (_audio != null && !string.IsNullOrEmpty(_audio.LoadedFilePath)) ? _audio.LoadedFilePath : null;
            float audioStart = CurrentAudioCaptureTime();
            if (_recorder.StartRecording(ActiveCaptureTag(), audioPath, audioStart, 1280, 720, 60))
            {
                if (_audio != null) _audio.Muted = true;
                _status = "Recording 60fps MP4... (press R or Stop to finish)";
            }
        }

        private void StartRecordingFromMvStart()
        {
            if (_player == null || !_player.IsLoaded)
            {
                return;
            }
            if (_recorder != null && _recorder.IsRecording)
            {
                StopRecordingNow();
                return;
            }
            float startAt = _player.CameraDuration > LivePvPlayer.DefaultMvStartTime + 2f
                ? LivePvPlayer.DefaultMvStartTime
                : 0f;
            _player.Loop = false;
            _player.Seek(startAt);
            _player.Play();
            if (_recorder == null)
            {
                _recorder = gameObject.GetComponent<PjskRecorder>() ?? gameObject.AddComponent<PjskRecorder>();
            }
            string audioPath = (_audio != null && !string.IsNullOrEmpty(_audio.LoadedFilePath)) ? _audio.LoadedFilePath : null;
            float audioOff = _audio != null ? _audio.AudioOffset : 0f;
            if (_recorder.StartRecording(ActiveCaptureTag(), audioPath, Mathf.Max(0f, startAt + audioOff), 1280, 720, 60))
            {
                if (_audio != null) _audio.Muted = true;
                _status = "Recording MV from start (60fps MP4)...";
            }
        }

        private async void StopRecordingNow()
        {
            if (_recorder == null || !_recorder.IsRecording)
            {
                return;
            }
            if (_audio != null) _audio.Muted = false;
            _status = "Finalizing MP4 recording...";
            string savedPath = await _recorder.StopRecordingAsync();
            if (this == null) return;
            if (string.IsNullOrEmpty(savedPath))
            {
                _status = "Recording failed: " + _recorder.LastError;
                return;
            }
            _status = "Saved recording: " + Path.GetFileName(savedPath);
            RevealRecording(savedPath);
        }

        internal static void RevealRecording(string path)
        {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            if (Application.isBatchMode || string.IsNullOrEmpty(path)) return;
            try
            {
                string full = Path.GetFullPath(path).Replace('/', '\\');
                // No ffmpeg: open the frames folder instead of selecting a nonexistent MP4.
                bool folder = Directory.Exists(full);
                if (!folder && !File.Exists(full)) return;
                string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                string args = folder ? $"\"{full}\"" : $"/select,\"{full}\"";
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(explorer, args)
                {
                    UseShellExecute = false
                })?.Dispose();
                Debug.Log("[ProSek] Revealing recording in Explorer: " + full);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[ProSek] Could not reveal recording: " + ex.Message);
            }
#endif
        }

        private void HandleFreeCamera()
        {
            if (_freeCamera == null)
            {
                return;
            }

            bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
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
            if (_preview != null || _portraitBatch)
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
                if (_uiHidden)
                {
                    DrawHiddenUiOverlay(true);
                    return;
                }
                if (GUI.Button(new Rect(Screen.width - 220f, 12f, 82f, 30f), "Hide UI"))
                {
                    SetUiHidden(true);
                }
                if (GUI.Button(new Rect(Screen.width - 130f, 12f, 110f, 30f), "Stop MV"))
                {
                    _stopVideoRequested = true;
                }
                string audioInfo = _audio != null && _audio.IsReady
                    ? $"  |  audio {_audio.Time:F1}s / {_audio.Length:F1}s"
                    : (_audio != null && _audio.IsDecoding ? "  |  decoding audio..." : string.Empty);
                GUI.Box(new Rect(12f, 12f, 380f, 28f), $"2D/Orig MV {_video.Time:F1}s / {_video.Length:F1}s{audioInfo}");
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
            EnsureStyledSkin();
            GUISkin prevSkin = GUI.skin;
            if (_styledSkin != null)
            {
                GUI.skin = _styledSkin;
            }
            if (_uiHidden)
            {
                if (_showCreditWhenHidden)
                {
                    DrawCredit(true);
                }
                DrawHiddenUiOverlay(false);
                GUI.skin = prevSkin;
                return;
            }

            bool modal = _showCast && _cast.IsModalOpen;
            bool enabledBefore = GUI.enabled;
            if (modal) GUI.enabled = false;
            DrawTopBar();
            DrawSidebar();
            DrawCredit(false);

            if (_showLightingPanel)
            {
                DrawCameraAndLightingPanel();
            }
            if (_showExportPanel)
            {
                DrawExportModelsPanel();
            }

            if ((_assetBrowser != null && _assetBrowser.IsBusy) ||
                (_video != null && _video.IsExtracting) ||
                (_audio != null && _audio.IsDecoding))
            {
                DrawBusyBanner();
            }

            switch (_mode)
            {
                case Mode.Songs:
                    DrawDetails();
                    break;
                case Mode.Stages:
                    DrawStageDetails();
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
            GUI.enabled = enabledBefore;
            if (modal) _cast.DrawModal();
            GUI.skin = prevSkin;
        }

        private static Texture2D MakeSolidTex(Color col)
        {
            var t = new Texture2D(2, 2, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                wrapMode = TextureWrapMode.Clamp
            };
            t.SetPixels(new[] { col, col, col, col });
            t.Apply();
            return t;
        }

        private void EnsureStyledSkin()
        {
            if (_styledSkin != null) return;
            _panelBgTex = MakeSolidTex(new Color(0.07f, 0.09f, 0.14f, 0.88f));
            _btnBgTex = MakeSolidTex(new Color(0.16f, 0.20f, 0.29f, 0.94f));
            _btnHoverTex = MakeSolidTex(new Color(0.24f, 0.33f, 0.48f, 0.98f));
            _fieldBgTex = MakeSolidTex(new Color(0.10f, 0.13f, 0.19f, 0.95f));

            _styledSkin = Instantiate(GUI.skin);
            _styledSkin.hideFlags = HideFlags.HideAndDontSave;

            _styledSkin.box.normal.background = _panelBgTex;
            _styledSkin.box.normal.textColor = new Color(0.92f, 0.95f, 0.99f, 1f);
            _styledSkin.box.padding = new RectOffset(10, 10, 8, 8);
            _styledSkin.box.fontSize = 12;

            _styledSkin.label.normal.textColor = new Color(0.92f, 0.95f, 0.99f, 1f);
            _styledSkin.label.fontSize = 12;

            _styledSkin.button.normal.background = _btnBgTex;
            _styledSkin.button.normal.textColor = new Color(0.94f, 0.97f, 1f, 1f);
            _styledSkin.button.hover.background = _btnHoverTex;
            _styledSkin.button.hover.textColor = Color.white;
            _styledSkin.button.active.background = _btnHoverTex;
            _styledSkin.button.active.textColor = new Color(0.45f, 0.92f, 1f, 1f);
            _styledSkin.button.border = new RectOffset(2, 2, 2, 2);
            _styledSkin.button.margin = new RectOffset(3, 3, 2, 2);
            _styledSkin.button.padding = new RectOffset(8, 8, 4, 4);
            _styledSkin.button.fontSize = 12;

            _styledSkin.textField.normal.background = _fieldBgTex;
            _styledSkin.textField.focused.background = _btnBgTex;
            _styledSkin.textField.normal.textColor = Color.white;
            _styledSkin.textField.focused.textColor = Color.white;
            _styledSkin.textField.padding = new RectOffset(6, 6, 4, 4);
        }

        private void DrawCredit(bool fullScreen)
        {
            if (_selected == null || _player == null || !_player.IsLoaded) return;
            string text = "\u266a " + _selected.title + (string.IsNullOrEmpty(_selected.artist) ? "" : "/" + _selected.artist);
            var style = new GUIStyle(GUI.skin.label)
            {
                fontSize = 19,
                fontStyle = FontStyle.Normal,
                alignment = TextAnchor.LowerLeft,
            };
            float x = fullScreen ? 28f : 344f;
            var r = new Rect(x, Screen.height - 52f, 760f, 34f);
            style.normal.textColor = new Color(0f, 0f, 0f, 0.72f);
            GUI.Label(new Rect(r.x + 1.5f, r.y + 1.5f, r.width, r.height), text, style);
            GUI.Label(new Rect(r.x - 1f, r.y + 1f, r.width, r.height), text, style);
            style.normal.textColor = new Color(0.98f, 0.99f, 1f, 0.96f);
            GUI.Label(r, text, style);
        }

        private void DrawBusyBanner()
        {
            string msg = (_video != null && _video.IsExtracting)
                ? "Extracting 2D/Original MV video..."
                : (_audio != null && _audio.IsDecoding)
                    ? "Decoding song audio..."
                    : _assetBrowser.BusyMessage;
            GUILayout.BeginArea(new Rect(336f, Screen.height - 42f, 480f, 34f), GUI.skin.box);
            GUILayout.BeginHorizontal();
            GUILayout.Label(msg, GUILayout.Width(370f));
            if (GUILayout.Button("Cancel", GUILayout.Width(80f)))
            {
                _assetBrowser?.CancelCurrentOperation();
                _video?.Stop();
                _audio?.Unload();
            }
            GUILayout.EndHorizontal();
            GUILayout.EndArea();
        }

        private void DrawHiddenUiOverlay(bool is2dVideo)
        {
            Vector2 mp = Event.current != null ? Event.current.mousePosition : new Vector2(999f, 999f);
            bool hoverTop = mp.y >= 0f && mp.y <= 40f;
            if (hoverTop)
            {
                Color prev = GUI.color;
                GUI.color = new Color(1f, 1f, 1f, 0.88f);
                GUILayout.BeginArea(new Rect(10f, 8f, 540f, 30f));
                GUILayout.BeginHorizontal(GUI.skin.box);
                if (GUILayout.Button("Show UI (H)", GUILayout.Width(96f)))
                {
                    SetUiHidden(false);
                }
                if (GUILayout.Button("Capture (F12)", GUILayout.Width(102f)))
                {
                    CaptureCleanScreenshotNow();
                }
                bool isRec = _recorder != null && _recorder.IsRecording;
                Color prevBtn = GUI.color;
                if (isRec) GUI.color = new Color(1f, 0.42f, 0.42f, 0.96f);
                string recLabel = isRec ? $"Stop Rec ({_recorder.RecordedSeconds:F1}s)" : "Record (R)";
                if (GUILayout.Button(recLabel, GUILayout.Width(132f)))
                {
                    ToggleRecording();
                }
                GUI.color = prevBtn;
                if (!is2dVideo)
                {
                    _showCreditWhenHidden = GUILayout.Toggle(_showCreditWhenHidden, "Credit", GUILayout.Width(66f));
                }
                else if (GUILayout.Button("Stop MV", GUILayout.Width(76f)))
                {
                    _stopVideoRequested = true;
                }
                GUILayout.EndHorizontal();
                GUILayout.EndArea();
                GUI.color = prev;
            }
            else if (Time.unscaledTime < _uiHiddenHintUntil)
            {
                float alpha = Mathf.Clamp01((_uiHiddenHintUntil - Time.unscaledTime) / 0.8f);
                Color prev = GUI.color;
                GUI.color = new Color(1f, 1f, 1f, alpha * 0.85f);
                GUI.Box(new Rect(Screen.width * 0.5f - 210f, 14f, 420f, 28f),
                    "UI hidden — press H or Esc (or move cursor to top edge) to restore");
                GUI.color = prev;
            }
        }

        private void DrawTopBar()
        {
            GUILayout.BeginArea(new Rect(336, 8, Screen.width - 344, 30));
            GUILayout.BeginHorizontal(GUI.skin.box);
            if (GUILayout.Button("Songs", GUILayout.Width(56))) _deferred = () => SwitchMode(Mode.Songs);
            if (GUILayout.Button("Stages", GUILayout.Width(58))) _deferred = () => SwitchMode(Mode.Stages);
            if (GUILayout.Button("Characters", GUILayout.Width(80))) _deferred = () => SwitchMode(Mode.Characters);
            if (GUILayout.Button("Cards", GUILayout.Width(52))) _deferred = () => SwitchMode(Mode.Cards);
            if (GUILayout.Button("Live2D", GUILayout.Width(58))) _deferred = () => SwitchMode(Mode.Live2D);
            if (GUILayout.Button("Audio", GUILayout.Width(52)))
            {
                _deferred = () =>
                {
                    SwitchMode(Mode.Audio);
                    _assetBrowser?.SetFilterPreset("audio");
                };
            }
            if (GUILayout.Button("Assets", GUILayout.Width(56)))
            {
                _deferred = () =>
                {
                    SwitchMode(Mode.Assets);
                    _assetBrowser?.EnsureIndexLoaded();
                };
            }
            if (GUILayout.Button("Cam/Light", GUILayout.Width(74)))
            {
                _deferred = () =>
                {
                    _showLightingPanel = !_showLightingPanel;
                    if (_showLightingPanel) _showExportPanel = false;
                };
            }
            Color prevExp = GUI.color;
            if (_showExportPanel) GUI.color = Color.cyan;
            if (GUILayout.Button("Export Models", GUILayout.Width(98)))
            {
                _deferred = () =>
                {
                    _showExportPanel = !_showExportPanel;
                    if (_showExportPanel) _showLightingPanel = false;
                };
            }
            GUI.color = prevExp;
            if (GUILayout.Button("Hide UI", GUILayout.Width(62))) _deferred = () => SetUiHidden(true);
            if (GUILayout.Button("Capture", GUILayout.Width(62)))
            {
                _deferred = CaptureCleanScreenshotNow;
            }
            bool isRec = _recorder != null && _recorder.IsRecording;
            bool isFin = _recorder != null && _recorder.IsFinalizing;
            Color prevRec = GUI.color;
            if (isRec) GUI.color = new Color(1f, 0.36f, 0.36f, 1f);
            else if (isFin) GUI.color = new Color(1f, 0.82f, 0.35f, 1f);
            string recText = isFin
                ? "Saving..."
                : (isRec ? $"Stop {_recorder.RecordedSeconds:F1}s" : "Record");
            if (GUILayout.Button(recText, GUILayout.Width(isRec ? 86 : 64)))
            {
                _deferred = ToggleRecording;
            }
            GUI.color = prevRec;
            GUILayout.FlexibleSpace();
            GUILayout.Label($"{_fps:F0} fps");
            GUILayout.Label(Shorten(_status, 48));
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
                case Mode.Stages:
                    DrawStageList();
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

            GUILayout.Label($"bundles in RAM: {(_loader != null ? _loader.LoadedCount : 0)} (evicted: {(_loader != null ? _loader.EvictionCount : 0)})");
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

        private bool MatchesSongFilterMode(SongInfo song)
        {
            switch (_songFilterMode)
            {
                case 1: return song.hasMv || song.cameraCached;
                case 2: return song.has2dMv || song.sekaiMvCached;
                case 3: return song.hasOriginalMv || song.originalMvCached;
                case 4: return song.audioCached;
                default: return true;
            }
        }

        private void RefreshViews()
        {
            _songView.Clear();
            string songNeedle = (_filter ?? string.Empty).Trim();
            if (_allSongs != null)
            {
                foreach (SongInfo song in _allSongs)
                {
                    if (!MatchesSongFilterMode(song)) continue;
                    bool playable = song.AnyPlayable || _videos.Contains(song.id);
                    if (_showOnlyCached && !playable) continue;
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

            _stageView.Clear();
            string stageNeedle = (_stageFilter ?? string.Empty).Trim();
            foreach (StageBrowserItem item in _stageItems)
            {
                if (_stageFilterMode == 1 && item.Kind != "Stage") continue;
                if (_stageFilterMode == 2 && item.Kind != "Deco") continue;
                if (_stageFilterMode == 3 && item.Kind != "Area") continue;
                if (stageNeedle.Length > 0 &&
                    item.Label.IndexOf(stageNeedle, StringComparison.OrdinalIgnoreCase) < 0 &&
                    item.Bundle.IndexOf(stageNeedle, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }
                _stageView.Add(item);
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

        private string SongBadges(SongInfo song)
        {
            var tags = new List<string>(3);
            if (song.MvPlayable) tags.Add("3D");
            if (song.sekaiMvCached) tags.Add("2D");
            if (song.originalMvCached) tags.Add("Orig");
            if (tags.Count == 0 && _videos.Contains(song.id)) tags.Add("2D");
            if (tags.Count == 0 && song.audioCached) tags.Add("Aud");
            return tags.Count > 0 ? "[" + string.Join("/", tags) + "]" : string.Empty;
        }

        private void DrawSongList()
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("Filter", GUILayout.Width(38));
            _filter = GUILayout.TextField(_filter ?? string.Empty, GUILayout.Width(174));
            _showOnlyCached = GUILayout.Toggle(_showOnlyCached, "ready", GUILayout.Width(60));
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            for (int i = 0; i < SongFilterLabels.Length; i++)
            {
                Color prev = GUI.color;
                if (_songFilterMode == i) GUI.color = Color.cyan;
                if (GUILayout.Button(SongFilterLabels[i]))
                {
                    _songFilterMode = i;
                    _songScroll = Vector2.zero;
                }
                GUI.color = prev;
            }
            GUILayout.EndHorizontal();

            GUILayout.Label($"showing {_songView.Count} / {_allSongs.Count} songs");

            // Virtualized scroll list so 746 songs stay buttery smooth
            const float rowHeight = 23f;
            float viewHeight = Mathf.Max(160f, Screen.height - 165f);
            _songScroll = GUILayout.BeginScrollView(_songScroll, GUILayout.Height(viewHeight));
            int total = _songView.Count;
            int first = Mathf.Clamp(Mathf.FloorToInt(_songScroll.y / rowHeight), 0, Mathf.Max(0, total - 1));
            int visibleCount = Mathf.CeilToInt(viewHeight / rowHeight) + 3;
            int last = Mathf.Min(total, first + visibleCount);

            if (first > 0) GUILayout.Space(first * rowHeight);
            for (int i = first; i < last; i++)
            {
                SongInfo song = _songView[i];
                bool playable = song.AnyPlayable || _videos.Contains(song.id);
                string badge = SongBadges(song);
                string label = $"{song.id,3} {badge} {song.title}";
                Color prev = GUI.color;
                if (_selected != null && _selected.id == song.id)
                {
                    GUI.color = Color.cyan;
                }
                else
                {
                    GUI.color = playable ? Color.white : new Color(1f, 1f, 1f, 0.45f);
                }
                if (GUILayout.Button(label, GUILayout.Height(rowHeight - 2f)))
                {
                    SongInfo picked = song;
                    _deferred = () =>
                    {
                        if (_player != null && _player.IsLoaded) StopPlayback();
                        SelectSong(picked);
                    };
                }
                GUI.color = prev;
            }
            if (last < total) GUILayout.Space((total - last) * rowHeight);
            if (total == 0) GUILayout.Label("(nothing matches)");
            GUILayout.EndScrollView();
        }

        private void DrawStageList()
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("Filter", GUILayout.Width(38));
            _stageFilter = GUILayout.TextField(_stageFilter ?? string.Empty, GUILayout.Width(240));
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            for (int i = 0; i < StageFilterLabels.Length; i++)
            {
                Color prev = GUI.color;
                if (_stageFilterMode == i) GUI.color = Color.cyan;
                if (GUILayout.Button(StageFilterLabels[i]))
                {
                    _stageFilterMode = i;
                    _stageScroll = Vector2.zero;
                }
                GUI.color = prev;
            }
            GUILayout.EndHorizontal();

            GUILayout.Label($"showing {_stageView.Count} / {_stageItems.Count} scenes");

            _stageScroll = GUILayout.BeginScrollView(_stageScroll, GUILayout.ExpandHeight(true));
            foreach (StageBrowserItem item in _stageView)
            {
                Color prev = GUI.color;
                if (_selectedStageItem == item) GUI.color = Color.cyan;
                else GUI.color = item.Cached ? Color.white : new Color(1f, 1f, 1f, 0.45f);
                if (GUILayout.Button($"[{item.Kind}] {item.Label}"))
                {
                    StageBrowserItem picked = item;
                    _deferred = () => LoadStageBrowserItem(picked);
                }
                GUI.color = prev;
            }
            if (_stageView.Count == 0) GUILayout.Label("(nothing matches)");
            GUILayout.EndScrollView();
        }

        private void LoadStageBrowserItem(StageBrowserItem item)
        {
            StopPlayback();
            ClearLive2D();
            _mode = Mode.Stages;
            _selectedStageItem = item;
            if (_dancers != null) _dancers.Clear();
            if (_player != null) _player.UnloadStage();
            if (_freeCamera != null) _freeCamera.enabled = true;
            _activeStageOrSceneGo = null;

            if (item.Kind == "Stage" && item.StageId > 0)
            {
                GameObject stage = _player.LoadStage(item.StageId);
                _activeStageOrSceneGo = stage;
                if (stage != null)
                {
                    int broken = PjskMaterialRemap.CountBrokenShaders(stage, out int totalMats);
                    _status = $"Loaded {item.Label} ({_player.StageRendererCount} renderers, {totalMats} mats, {broken} broken)";
                    FocusOnSceneBounds(stage);
                }
                else
                {
                    _status = "Stage load failed: " + _player.LastError;
                }
            }
            else
            {
                _dancers = gameObject.GetComponent<CharacterPlayer>() ?? gameObject.AddComponent<CharacterPlayer>();
                _dancers.Initialize(_loader, _master);
                bool ok = _dancers.LoadArbitraryModelBundle(item.Bundle);
                if (ok && _dancers.DancerCount > 0)
                {
                    _activeStageOrSceneGo = _dancers.Dancers[0];
                    int broken = PjskMaterialRemap.CountBrokenShaders(_activeStageOrSceneGo, out int totalMats);
                    int rcnt = _activeStageOrSceneGo.GetComponentsInChildren<Renderer>(true).Length;
                    _status = $"Loaded {item.Label} ({rcnt} renderers, {totalMats} mats, {broken} broken)";
                    FocusOnSceneBounds(_activeStageOrSceneGo);
                }
                else
                {
                    _status = "Scene load failed: " + _dancers.LastError;
                }
            }
        }

        private void FocusOnSceneBounds(GameObject root)
        {
            if (root == null) return;
            Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
            if (renderers.Length == 0)
            {
                ApplyCameraPreset("stage");
                return;
            }
            Bounds b = renderers[0].bounds;
            for (int i = 1; i < renderers.Length; i++)
            {
                if (renderers[i].enabled) b.Encapsulate(renderers[i].bounds);
            }
            _pivot = b.center;
            float radius = Mathf.Clamp(b.extents.magnitude, 2f, 45f);
            _distance = Mathf.Clamp(radius * 1.4f, 4f, 60f);
            _yaw = 180f;
            _pitch = 16f;
            UpdateFreeCamera();
        }

        private void DrawStageDetails()
        {
            float w = 360f;
            GUILayout.BeginArea(new Rect(Screen.width - w - 8, 44, w, 250), GUI.skin.box);
            GUILayout.Label("Stages, Decorations & 3D Sekai Areas");
            GUILayout.Label("Right-drag: Orbit | Mid/Shift+Right: Pan | Scroll: Zoom");

            if (_selectedStageItem != null)
            {
                GUILayout.Label($"[{_selectedStageItem.Kind}] {_selectedStageItem.Label}");
                GUILayout.Label($"Bundle: {_selectedStageItem.Bundle}");
                if (_activeStageOrSceneGo != null)
                {
                    int rcnt = _activeStageOrSceneGo.GetComponentsInChildren<Renderer>(true).Length;
                    int broken = PjskMaterialRemap.CountBrokenShaders(_activeStageOrSceneGo, out int totalMats);
                    GUILayout.Label($"Renderers: {rcnt}   Materials: {totalMats}   Broken: {broken}");

                    GUILayout.BeginHorizontal();
                    if (GUILayout.Button("Reframe")) FocusOnSceneBounds(_activeStageOrSceneGo);
                    if (GUILayout.Button("Export glTF")) ExportLoadedModel(_activeStageOrSceneGo, null, true);
                    if (GUILayout.Button("Export FBX")) ExportLoadedModel(_activeStageOrSceneGo, null, false);
                    GUILayout.EndHorizontal();
                }
            }
            else
            {
                GUILayout.Label($"Pick any of the {_stageItems.Count} Stages, Decorations, or 3D Areas on the left.");
            }
            GUILayout.EndArea();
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

            float w = 360f;
            if (_showCast)
            {
                w = Mathf.Min(420f, Screen.width - 16);
                GUILayout.BeginArea(new Rect(Screen.width - w - 8, 44, w, Screen.height - 64f), GUI.skin.box);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("← Back", GUILayout.Width(68))) _deferred = () => { _cast.CloseModal(); _showCast = false; };
                GUILayout.Label($"  {_selected.title}  —  Cast");
                GUILayout.EndHorizontal();
                GUILayout.Space(2);
                int slots = Mathf.Max(1, _selected.dancerCount, _selected.mvCharacters?.Length ?? 0);
                string[] slotNames = new string[slots];
                for (int si = 0; si < slots; si++)
                {
                    if (_selected.mvCharacters != null && si < _selected.mvCharacters.Length)
                        slotNames[si] = CharacterName(_selected.mvCharacters[si]);
                }
                _cast.Draw(slots, () => _deferred = () => { _showCast = false; PlaySelected(); }, slotNames);
                GUILayout.EndArea();
                return;
            }
            float h = _selectedJacketTex != null ? 536f : 426f;
            GUILayout.BeginArea(new Rect(Screen.width - w - 8, 44, w, h), GUI.skin.box);
            string artistSuffix = string.IsNullOrEmpty(_selected.artist) ? string.Empty : $"  —  {_selected.artist}";
            GUILayout.Label($"{_selected.id}: {_selected.title}{artistSuffix}");

            if (_selectedJacketTex != null)
            {
                GUILayout.BeginHorizontal();
                GUILayout.FlexibleSpace();
                GUILayout.Label(_selectedJacketTex, GUILayout.Width(110), GUILayout.Height(110));
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
            }

            GUILayout.Label($"3D MV: {Mark(_selected.MvPlayable)} (mv_data: {Mark(_selected.mvDataCached)})  dancers: {_selected.dancerCount}");
            GUILayout.Label($"2D MV: {Mark(_selected.sekaiMvCached)}   Orig MV: {Mark(_selected.originalMvCached)}   Audio: {Mark(_selected.audioCached)}");

            if (_selected.MvPlayable)
            {
                string castBtn = _cast.AssignedCount > 0
                    ? $"Cast & Game Data ({_cast.AssignedCount} custom)"
                    : "Cast & Custom Game Data";
                if (GUILayout.Button(castBtn)) _deferred = () => { _showCast = true; _showExportPanel = false; };
            }

            // Vocal selector
            if (_selected.vocals != null && _selected.vocals.Length > 0)
            {
                _selectedVocalIdx = Mathf.Clamp(_selectedVocalIdx, 0, _selected.vocals.Length - 1);
                VocalInfo v = _selected.vocals[_selectedVocalIdx];
                bool vocalChanged = false;
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("<", GUILayout.Width(26)))
                {
                    _selectedVocalIdx = (_selectedVocalIdx - 1 + _selected.vocals.Length) % _selected.vocals.Length;
                    vocalChanged = true;
                }
                GUILayout.Label($"Vocal {_selectedVocalIdx + 1}/{_selected.vocals.Length}: {v.type} ({v.assetbundleName})");
                if (GUILayout.Button(">", GUILayout.Width(26)))
                {
                    _selectedVocalIdx = (_selectedVocalIdx + 1) % _selected.vocals.Length;
                    vocalChanged = true;
                }
                GUILayout.EndHorizontal();

                if (vocalChanged)
                {
                    SongInfo activeSong = _selected;
                    if (_player != null && _player.IsLoaded)
                    {
                        float t = (float)_player.CameraTime;
                        bool playing = _player.IsPlaying;
                        float mvAudioOffset = Mathf.Max(0f, activeSong.ResolvedFillerSec - 6f);
                        _deferred = () => LoadAudioFor(activeSong, mvAudioOffset, playing, true, t);
                    }
                    else if (_video != null && _video.IsPlaying)
                    {
                        float t = (float)_video.Time;
                        _deferred = () => LoadAudioFor(activeSong, 0f, true, false, t);
                    }
                    else if (_audioOnlyMode)
                    {
                        float t = _audio != null && _audio.IsReady ? _audio.Time : 0f;
                        bool playing = _audio == null || _audio.IsPlaying || _audio.IsDecoding;
                        _deferred = () => LoadAudioFor(activeSong, 0f, playing, false, t);
                    }
                }
            }

            // Stage selector for 3D MV playback
            if (_selected.MvPlayable && _cachedStages.Count > 0)
            {
                int curStageIdx = 0;
                for (int i = 0; i < _cachedStages.Count; i++)
                {
                    if (_cachedStages[i].id == _selectedStageOverrideId)
                    {
                        curStageIdx = i;
                        break;
                    }
                }
                StageInfo curSt = _cachedStages[curStageIdx];
                bool stageChanged = false;
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("<", GUILayout.Width(26)))
                {
                    curStageIdx = (curStageIdx - 1 + _cachedStages.Count) % _cachedStages.Count;
                    _selectedStageOverrideId = _cachedStages[curStageIdx].id;
                    stageChanged = true;
                }
                GUILayout.Label($"Stage: {curSt.id:0000} {curSt.name}");
                if (GUILayout.Button(">", GUILayout.Width(26)))
                {
                    curStageIdx = (curStageIdx + 1) % _cachedStages.Count;
                    _selectedStageOverrideId = _cachedStages[curStageIdx].id;
                    stageChanged = true;
                }
                GUILayout.EndHorizontal();

                if (stageChanged && _player != null && _player.IsLoaded)
                {
                    SongInfo activeSong = _selected;
                    int nextStageId = _selectedStageOverrideId;
                    _deferred = () => HotSwapStage(activeSong, nextStageId);
                }
            }

            if (_player != null && _player.IsLoaded)
            {
                DrawTransport();
            }
            else
            {
                GUILayout.BeginHorizontal();
                if (_selected.MvPlayable && GUILayout.Button("Play 3D MV"))
                {
                    _deferred = PlaySelected;
                }
                if ((_selected.sekaiMvCached || _videos.Contains(_selected.id)) && GUILayout.Button("Play 2D MV"))
                {
                    _deferred = () => Play2DMV("sekai_mv");
                }
                if (_selected.originalMvCached && GUILayout.Button("Play Orig MV"))
                {
                    _deferred = () => Play2DMV("original_mv");
                }
                GUILayout.EndHorizontal();

                if (_selected.audioCached)
                {
                    if (_audioOnlyMode && _audio != null && _audio.IsDecoding)
                    {
                        GUILayout.Label("Decoding song audio...");
                    }
                    else if (_audioOnlyMode && _audio != null && _audio.IsReady)
                    {
                        GUILayout.BeginHorizontal();
                        if (GUILayout.Button(_audio.IsPlaying ? "Pause Audio" : "Resume Audio"))
                        {
                            _audio.TogglePlayDirect();
                        }
                        if (GUILayout.Button("Stop Audio", GUILayout.Width(90)))
                        {
                            _audioOnlyMode = false;
                            _audio.Unload();
                        }
                        GUILayout.EndHorizontal();
                        GUILayout.Label($"Audio {_audio.Time:F1}s / {_audio.Length:F1}s");
                        float nextT = GUILayout.HorizontalSlider(_audio.Time, 0f, Mathf.Max(0.01f, _audio.Length));
                        if (Mathf.Abs(nextT - _audio.Time) > 0.2f) _audio.SeekDirect(nextT);
                    }
                    else if (GUILayout.Button("Play Song Audio"))
                    {
                        _deferred = PlayAudioOnly;
                    }
                    if (_audioOnlyMode && _audio != null && !string.IsNullOrEmpty(_audio.LastError))
                    {
                        GUILayout.Label(_audio.LastError);
                    }
                }
            }

            if (_player != null && !string.IsNullOrEmpty(_player.LastError))
            {
                GUILayout.Label("error: " + _player.LastError);
            }
            if (_video != null && !string.IsNullOrEmpty(_video.LastError))
            {
                GUILayout.Label("video error: " + _video.LastError);
            }
            GUILayout.EndArea();
        }

        private void DrawTransport()
        {
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(_player.IsPlaying ? "Pause" : "Play", GUILayout.Width(70))) _player.TogglePlay();
            if (GUILayout.Button("Restart", GUILayout.Width(70)))
            {
                float startAt = _player.CameraDuration > LivePvPlayer.DefaultMvStartTime + 2f
                    ? LivePvPlayer.DefaultMvStartTime
                    : 0f;
                _player.Seek(startAt);
            }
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
                : (_audio.IsDecoding
                    ? "decoding audio..."
                    : (_audio.IsReady ? $"audio {_audio.Length:F1}s" : (_audio.LastError ?? "loading audio")));
            GUILayout.Label(audioState);

            GUILayout.Space(4f);
            GUILayout.BeginHorizontal();
            bool isRec = _recorder != null && _recorder.IsRecording;
            Color prevCol = GUI.color;
            if (isRec) GUI.color = new Color(1f, 0.36f, 0.36f, 1f);
            if (GUILayout.Button(isRec ? $"Stop Rec ({_recorder.RecordedSeconds:F1}s)" : "Record Clip"))
            {
                _deferred = ToggleRecording;
            }
            GUI.color = prevCol;
            if (!isRec && GUILayout.Button("Rec Full MV"))
            {
                _deferred = StartRecordingFromMvStart;
            }
            if (GUILayout.Button("Export Models"))
            {
                _showExportPanel = true;
                _showLightingPanel = false;
            }
            GUILayout.EndHorizontal();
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

        private void DrawExportModelsPanel()
        {
            GUILayout.BeginArea(new Rect(336f, 44f, 410f, Mathf.Min(460f, Screen.height - 60f)), GUI.skin.box);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Export 3D Models (glTF 2.0 .glb / Binary FBX 7400)");
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("X", GUILayout.Width(26f)))
            {
                _showExportPanel = false;
            }
            GUILayout.EndHorizontal();

            string expDir = PjskExporter.DefaultExportDirectory();
            GUILayout.BeginHorizontal();
            GUILayout.Label("Folder: " + Shorten(expDir, 40));
            if (GUILayout.Button("Open Folder", GUILayout.Width(94f)))
            {
                try
                {
                    Directory.CreateDirectory(expDir);
                    if (Application.platform == RuntimePlatform.WindowsPlayer || Application.platform == RuntimePlatform.WindowsEditor)
                    {
                        System.Diagnostics.Process.Start("explorer.exe", "\"" + expDir.Replace('/', '\\') + "\"");
                    }
                }
                catch (Exception)
                {
                }
            }
            GUILayout.EndHorizontal();

            _exportIncludeAnim = GUILayout.Toggle(_exportIncludeAnim, "Include active animation clip (when loaded)");
            _exportShadowOff = GUILayout.Toggle(_exportShadowOff, "Shadow-Off materials (imports only, unlit)");
            GUILayout.Space(4f);

            var stageRoots = new List<GameObject>();
            if (_player != null && _player.StageRoot != null)
            {
                stageRoots.Add(_player.StageRoot);
                foreach (GameObject deco in _player.StageDecorations)
                {
                    if (deco != null) stageRoots.Add(deco);
                }
            }
            else if (_activeStageOrSceneGo != null)
            {
                stageRoots.Add(_activeStageOrSceneGo);
            }

            var activeDancers = new List<GameObject>();
            if (_dancers != null)
            {
                foreach (GameObject d in _dancers.Dancers)
                {
                    if (d != null && d.activeInHierarchy)
                    {
                        activeDancers.Add(d);
                    }
                }
            }

            _exportScroll = GUILayout.BeginScrollView(_exportScroll, GUILayout.ExpandHeight(true));

            if (stageRoots.Count > 0 && activeDancers.Count > 0)
            {
                GUILayout.Label("Combined MV Scene (Stage + Decorations + All Dancers):");
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Export MV Scene (.glb)"))
                {
                    var all = new List<GameObject>(stageRoots);
                    all.AddRange(activeDancers);
                    string stem = _selected != null ? $"mv_scene_{_selected.id:0000}" : "mv_scene";
                    ExportEnsembleModels(all, stem, null, true, true);
                }
                if (GUILayout.Button("Export MV Scene (.fbx)"))
                {
                    var all = new List<GameObject>(stageRoots);
                    all.AddRange(activeDancers);
                    string stem = _selected != null ? $"mv_scene_{_selected.id:0000}" : "mv_scene";
                    ExportEnsembleModels(all, stem, null, false, true);
                }
                GUILayout.EndHorizontal();
                GUILayout.Space(6f);
            }

            if (stageRoots.Count > 0)
            {
                string stLabel = stageRoots[0].name + (stageRoots.Count > 1 ? $" (+{stageRoots.Count - 1} deco)" : string.Empty);
                GUILayout.Label($"Stage / Scene: {stLabel}");
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Export Stage (.glb)"))
                {
                    ExportEnsembleModels(stageRoots, stageRoots[0].name, null, true, stageRoots.Count > 1);
                }
                if (GUILayout.Button("Export Stage (.fbx)"))
                {
                    ExportEnsembleModels(stageRoots, stageRoots[0].name, null, false, stageRoots.Count > 1);
                }
                GUILayout.EndHorizontal();
                GUILayout.Space(6f);
            }

            if (activeDancers.Count > 0)
            {
                GUILayout.Label($"Characters / Dancers ({activeDancers.Count} active):");
                AnimationClip clip = _exportIncludeAnim && _dancers != null ? _dancers.ActiveClip : null;
                for (int i = 0; i < activeDancers.Count; i++)
                {
                    GameObject d = activeDancers[i];
                    GUILayout.BeginHorizontal();
                    GUILayout.Label(Shorten($"{i + 1}. {d.name}", 22), GUILayout.Width(160f));
                    if (GUILayout.Button("glTF (.glb)"))
                    {
                        ExportLoadedModel(d, clip, true);
                    }
                    if (GUILayout.Button("FBX (.fbx)"))
                    {
                        ExportLoadedModel(d, clip, false);
                    }
                    GUILayout.EndHorizontal();
                }
            }

            if (stageRoots.Count == 0 && activeDancers.Count == 0)
            {
                GUILayout.Label("Load a 3D MV (Songs), Stage/Area (Stages), or Character (Characters) first to export its 3D meshes, rig, and textures.");
            }

            GUILayout.EndScrollView();

            if (!string.IsNullOrEmpty(_lastExportSummary))
            {
                GUILayout.Space(4f);
                GUILayout.Label(_lastExportSummary);
            }
            GUILayout.EndArea();
        }

        private void ExportLoadedModel(GameObject modelGo, AnimationClip clip, bool glb)
        {
            if (modelGo == null) return;
            ExportEnsembleModels(new[] { modelGo }, modelGo.name, clip, glb, false);
        }

        private void ExportEnsembleModels(
            IReadOnlyList<GameObject> roots,
            string baseName,
            AnimationClip clip,
            bool glb,
            bool preserveRootTransforms)
        {
            try
            {
                string dir = PjskExporter.DefaultExportDirectory();
                string ext = glb ? ".glb" : ".fbx";
                string safeName = string.IsNullOrEmpty(baseName) ? "model" : baseName;
                foreach (char c in Path.GetInvalidFileNameChars())
                {
                    safeName = safeName.Replace(c, '_');
                }
                string outPath = Path.Combine(dir, $"{safeName}_{DateTime.Now:HHmmss}{ext}");
                PjskExporter.ExportReport rep;
                if (glb)
                {
                    PjskExporter.ExportGlb(roots, safeName, outPath, clip, preserveRootTransforms, _exportShadowOff, out rep);
                }
                else
                {
                    PjskExporter.ExportFbx(roots, safeName, outPath, clip, preserveRootTransforms, _exportShadowOff, out rep);
                }
                double mb = rep.ByteLength / (1024.0 * 1024.0);
                _lastExportSummary =
                    $"Saved {Path.GetFileName(rep.Path)} ({mb:F2} MB): {rep.MeshCount} meshes, " +
                    $"{rep.VertexCount:N0} verts, {rep.TriangleCount:N0} tris, {rep.TextureCount} tex" +
                    (rep.LightmapCount > 0 ? $" ({rep.LightmapCount} lightmaps)" : string.Empty) +
                    (rep.BlendShapeCount > 0 ? $", {rep.BlendShapeCount} blendshapes" : string.Empty) +
                    (rep.SkinCount > 0 ? $", {rep.SkinCount} skin(s)" : string.Empty) +
                    (rep.HasAnimation ? ", +anim" : string.Empty) +
                    (rep.ShadowOff ? ", shadow-off" : string.Empty);
                _status = _lastExportSummary;
            }
            catch (Exception e)
            {
                _lastExportSummary = "Export failed: " + e.Message;
                _status = _lastExportSummary;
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
                _dancers.Initialize(_loader, _master);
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

        private string SelectedVocalSuffix(SongInfo song)
        {
            if (song == null || song.vocals == null || song.vocals.Length == 0)
            {
                return null;
            }
            int idx = Mathf.Clamp(_selectedVocalIdx, 0, song.vocals.Length - 1);
            return song.vocals[idx].assetbundleName;
        }

        private void PlaySelected()
        {
            if (_player == null || _selected == null) return;

            _audioOnlyMode = false;
            RememberSelection();
            ClearLive2D();
            _assetBrowser?.StopAudio();
            bool userOverrodeStage = _selectedStageOverrideId > 0 && _selectedStageOverrideId != _selected.ResolvedStageId;
            int stageToUse = _selectedStageOverrideId > 0 ? _selectedStageOverrideId : _selected.ResolvedStageId;
            _player.LoadSongStage(_selected.id, stageToUse, userOverrodeStage);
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
                _dancers.Initialize(_loader, _master);
            }
            _dancers.Cast = _cast;
            int dancers = _dancers.LoadDancers(_selected.id, _selected.mvCharacters);
            _player.AddSink(_dancers);

            // Project Sekai's MusicVideoController.OnAwake (VA 0x5448E24) starts both the 3DMV
            // PlayableDirectors and CriAtom song playback together at t = 6.0s (t_audio == t_timeline).
            float startAt = _player.CameraDuration > LivePvPlayer.DefaultMvStartTime + 2f
                ? LivePvPlayer.DefaultMvStartTime
                : 0f;
            LoadAudioFor(_selected, 0f, false, true, startAt);

            if (_freeCamera != null) _freeCamera.enabled = false;

            _player.Seek(startAt);
            _player.Play();
            _status = _cast.Error ?? $"{_selected.title}: stage {stageToUse:0000}, {dancers} dancer(s)";
        }

        private void HotSwapStage(SongInfo song, int stageId)
        {
            if (_player == null || !_player.IsLoaded || song == null)
            {
                return;
            }
            float curTime = (float)_player.CameraTime;
            _player.LoadStage(stageId);
            _player.LoadStageAccessories(song.id);
            _player.PlayStageClips(song.id);
            _player.LoadEffectTimeline(song.id);
            _player.LoadLightTimeline(song.id);
            _player.SampleCamera(curTime);
            int dancerCount = _dancers != null ? _dancers.DancerCount : 0;
            _status = $"{song.title}: stage {stageId:0000}, {dancerCount} dancer(s)";
        }

        private void PlayAudioOnly()
        {
            if (_selected == null) return;
            StopPlayback();
            _audioOnlyMode = true;
            LoadAudioFor(_selected, 0f, true, false);
            _status = "Playing audio: " + _selected.title;
        }

        private void LoadAudioFor(
            SongInfo song,
            float offset,
            bool playImmediately,
            bool attachToPlayer,
            float startTime = 0f)
        {
            if (_audio == null)
            {
                _audio = gameObject.GetComponent<PjskAudio>() ?? gameObject.AddComponent<PjskAudio>();
            }
            _audio.AudioOffset = offset;
            if (attachToPlayer)
            {
                _player.AddSink(_audio);
            }
            else
            {
                _player?.RemoveSink(_audio);
            }
            string suffix = SelectedVocalSuffix(song);
            if (string.IsNullOrEmpty(suffix))
            {
                _status = song.title + ": no vocal bundle for this song";
                return;
            }
            StartCoroutine(_audio.LoadCoroutine(_store, _loader, suffix, playImmediately, startTime));
        }

        private void Play2DMV(string variant)
        {
            if (_selected == null || _store == null) return;
            StopPlayback();
            _mode = Mode.Songs;
            string bundle = variant == "original_mv" ? _selected.originalMvBundle : _selected.sekaiMvBundle;
            _video = gameObject.GetComponent<PjskVideoPlayer>() ?? gameObject.AddComponent<PjskVideoPlayer>();
            SongInfo targetSong = _selected;
            StartCoroutine(_video.EnsureAndPlayCoroutine(
                _store,
                bundle,
                targetSong.id,
                variant,
                msg => _status = msg,
                ok =>
                {
                    if (ok)
                    {
                        _videos.Add(targetSong.id);
                        _status = $"Playing {variant}: {targetSong.title}";
                        LoadAudioFor(targetSong, 0f, true, false);
                    }
                    else
                    {
                        _status = "2D MV failed: " + _video.LastError;
                    }
                }));
        }

        private void StopVideo()
        {
            if (_video != null) _video.Stop();
            if (_audio != null && !_player.IsLoaded) _audio.Unload();
        }

        private void StopPlayback()
        {
            if (_recorder != null && _recorder.IsRecording)
            {
                StopRecordingNow();
            }
            _audioOnlyMode = false;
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

        private void OnDestroy()
        {
            _cast?.CancelAll();
        }
    }
}
