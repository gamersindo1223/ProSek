using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using ProSek.Core;
using UnityEngine;
using Cut = ProSek.Viewer.ListeningTrack.Cut;

namespace ProSek.Viewer
{
    public partial class ViewerBootstrap
    {
        private readonly Dictionary<(int song, int vocal), ListeningTrack> _listeningTracks = new();
        private bool _listeningOpen, _listeningLoop;
        private Vector2 _listeningScroll;
        private string _listeningMessage;
        private string _copySource;
        private Task<string> _copyTask;
        private GUIStyle _cueStyle;
        private ListeningTrack _lastListeningTrack;
        private bool _listeningWasMv, _listeningWasStandalone;

        private ListeningTrack ListeningSelection()
        {
            var key = (_selected.id, _selectedVocalIdx);
            if (!_listeningTracks.TryGetValue(key, out var track)) _listeningTracks.Add(key, track = new ListeningTrack());
            return track;
        }

        // The Audio list and Songs panel share the same standalone transport. Keep the
        // manifest browser's preview source separate, and never send a cut to an MV sink.
        private void PlayListeningSong(SongInfo song)
        {
            if (Recording || song == null) return;
            SelectSong(song);
            _listeningScroll = Vector2.zero;
            PlayAudioOnly();
        }

        private void LoadListening(bool play, float at)
        {
            _assetBrowser?.StopAudio();
            var track = ListeningSelection();
            string file = track.FileFor(track.Selected);
            if (file == null) LoadAudioFor(_selected, 0f, play, false, at);
            else
            {
                if (!_audio) _audio = gameObject.GetComponent<PjskAudio>() ?? gameObject.AddComponent<PjskAudio>();
                _player?.RemoveSink(_audio);
                _audio.AudioOffset = 0f;
                _audio.PlaybackRate = 1f;
                StartCoroutine(_audio.LoadListeningFile(SelectedVocalSuffix(_selected), file, play, at));
            }
            if (_audio) _audio.SetListeningMode(_listeningLoop);
        }

        private void SwitchListeningVocal()
        {
            if (!_audioOnlyMode || Recording) return;
            bool ready = _audio && _audio.IsReady;
            bool play = !_audio || (ready ? _audio.IsPlaying : _audio.WantsPlayback);
            float at = !_audio ? 0f : ready ? _audio.Time : _audio.RequestedTime;
            LoadListening(play, at);
        }

        private GUIStyle ListeningCueStyle => _cueStyle ??= new GUIStyle((_styledSkin ?? GUI.skin).label)
        {
            richText = false, wordWrap = true, clipping = TextClipping.Clip, alignment = TextAnchor.MiddleCenter
        };

        // Video has its own full-screen GUI and clock. No transport changes or input
        // capture here; use only the default vocal's already-imported timing file.
        private void DrawListeningVideoCue()
        {
            if (_selected == null || !_video || !_video.IsReady || _uiHidden || Screen.height < 245) return;
            if (!_listeningTracks.TryGetValue((_selected.id, _selectedVocalIdx), out var track)) return;
            var lyrics = track.LyricsFor(Cut.Default);
            if (lyrics == null) return;
            string text = lyrics.Line(lyrics.IndexAt(_video.Time));
            if (string.IsNullOrEmpty(text)) return;
            float width = Mathf.Min(650f, Screen.width - 24f);
            var rect = new Rect((Screen.width - width) * .5f, Screen.height - 199f, width, 50f);
            GUI.Box(rect, GUIContent.none, (_styledSkin ?? GUI.skin).box);
            GUI.Label(rect, text, ListeningCueStyle);
        }

        private void DrawListeningTools()
        {
            bool standalone = _mode == Mode.Audio;
            if (standalone)
            {
                const float w = 360f;
                GUILayout.BeginArea(new Rect(Screen.width - w - 8f, 44, w, Screen.height - 56f), GUI.skin.box);
                _listeningScroll = GUILayout.BeginScrollView(_listeningScroll);
            }
            bool enabled = GUI.enabled;
            GUI.enabled = enabled && !Recording && !(_video && _video.IsExtracting);
            try
            {
                if (_selected == null)
                {
                    GUILayout.Label("Choose a song to start listening.");
                    return;
                }
                if (standalone) DrawListeningHeader();
                var track = ListeningSelection();
                bool mv = _player && _player.IsLoaded;
                Cut cut = mv ? Cut.Default : track.Selected;
                if (Event.current.type == EventType.Layout)
                {
                    if (_lastListeningTrack != track || mv != _listeningWasMv || standalone != _listeningWasStandalone)
                    {
                        _copySource = _listeningMessage = null;
                        _lastListeningTrack = track;
                        _listeningWasMv = mv;
                        _listeningWasStandalone = standalone;
                    }
                    if (_copyTask != null && _copyTask.IsCompleted)
                    {
                        _listeningMessage = _copyTask.IsFaulted ? _copyTask.Exception.GetBaseException().Message
                            : "Saved " + Path.GetFileName(_copyTask.Result);
                        _copyTask = null;
                    }
                }
                if (!mv) DrawListeningTransport(track);
                var lyrics = track.LyricsFor(cut);
                if (lyrics != null && (mv || (_audioOnlyMode && _audio && _audio.IsReady)))
                {
                    double time = mv ? _player.CameraTime + (_audio ? _audio.AudioOffset : 0f) : _audio.Time;
                    int index = lyrics.IndexAt(time);
                    var color = GUI.contentColor;
                    GUI.contentColor = Color.cyan;
                    GUILayout.Label(lyrics.Line(index), ListeningCueStyle, GUILayout.Height(44), GUILayout.MaxWidth(310));
                    GUI.contentColor = color;
                    GUILayout.Label(lyrics.Line(index + 1), ListeningCueStyle, GUILayout.Height(34), GUILayout.MaxWidth(310));
                }
                if (GUILayout.Button((_listeningOpen ? "−  " : "+  ") + (mv ? "Lyrics  /  Export audio" : "Versions  /  Lyrics  /  Export audio")))
                    _deferred = () => { _listeningOpen = !_listeningOpen; _copySource = null; };
                if (!_listeningOpen) return;
                if (Environment.OSVersion.Platform != PlatformID.Win32NT)
                {
                    GUILayout.Label("Local file selection requires Windows.");
                    return;
                }
                if (!mv)
                {
                    DrawCutRow(track, Cut.Long);
                    DrawCutRow(track, Cut.Short);
                }
                GUILayout.BeginHorizontal();
                if (GUILayout.Button((lyrics == null ? "Load" : "Replace") + $" LRC · {cut}..."))
                    QueueListening(() =>
                    {
                        string path = WinFolderPicker.PickFile("Select your timed .lrc file", "Lyrics\0*.lrc\0\0");
                        if (!string.IsNullOrEmpty(path)) track.SetLyrics(cut, ListeningFiles.Lyrics(path));
                    });
                if (lyrics != null && GUILayout.Button("Clear", GUILayout.Width(60)))
                    QueueListening(() => track.SetLyrics(cut, null));
                GUILayout.EndHorizontal();
                DrawAudioCopy(track.FileFor(cut));
                if (!string.IsNullOrEmpty(_listeningMessage)) GUILayout.Label(Shorten(_listeningMessage, 110), GUILayout.MaxWidth(310));
            }
            finally
            {
                GUI.enabled = enabled;
                if (standalone) { GUILayout.EndScrollView(); GUILayout.EndArea(); }
            }
        }

        private void DrawListeningHeader()
        {
            GUILayout.Label($"{_selected.id}   /   {_selected.title}");
            int count = _selected.vocals?.Length ?? 0;
            if (count < 2) return;
            if (GUILayout.Button($"Vocal {_selectedVocalIdx + 1}/{count}   ·   {_selected.vocals[_selectedVocalIdx].type}   >"))
                _deferred = () =>
                {
                    _selectedVocalIdx = (_selectedVocalIdx + 1) % count;
                    RememberSetup();
                    SwitchListeningVocal();
                };
        }

        private void DrawListeningTransport(ListeningTrack track)
        {
            if (track.FileFor(Cut.Long) != null || track.FileFor(Cut.Short) != null)
            {
                GUILayout.BeginHorizontal();
                Button(Cut.Default);
                Button(Cut.Long);
                Button(Cut.Short);
                GUILayout.EndHorizontal();
            }
            if (_audioOnlyMode && _audio)
            {
                GUILayout.BeginHorizontal();
                if (_audio.IsReady)
                {
                    if (GUILayout.Button(_audio.IsPlaying ? "Pause audio" : "Play audio")) _deferred = _audio.TogglePlayDirect;
                }
                else GUILayout.Label(_audio.LastError == null ? "Loading audio..." : "Unavailable");
                if (GUILayout.Button("Stop", GUILayout.Width(58))) _deferred = StopPlayback;
                bool loop = GUILayout.Toggle(_listeningLoop, "Loop", GUILayout.Width(60));
                if (loop != _listeningLoop) _audio.SetListeningMode(_listeningLoop = loop);
                GUILayout.EndHorizontal();
                if (_audio.IsReady)
                {
                    float t = _audio.Time;
                    GUILayout.Label($"{track.Selected}   ·   {t:F2} / {_audio.Length:F2} s");
                    float next = GUILayout.HorizontalSlider(t, 0f, Mathf.Max(.01f, _audio.Length));
                    if (Mathf.Abs(t - next) > .001f) _audio.SeekDirect(next);
                    GUILayout.BeginHorizontal();
                    GUILayout.Label("Volume", GUILayout.Width(55));
                    _audio.Volume = GUILayout.HorizontalSlider(_audio.Volume, 0f, 1f);
                    GUILayout.EndHorizontal();
                }
                else if (!string.IsNullOrEmpty(_audio.LastError)) GUILayout.Label(Shorten(_audio.LastError, 110));
            }
            else if ((_selected.audioCached || track.Selected != Cut.Default || _mode == Mode.Audio) && GUILayout.Button("Play song audio"))
                _deferred = PlayAudioOnly;

            void Button(Cut cut)
            {
                if (cut != Cut.Default && track.FileFor(cut) == null) return;
                var color = GUI.color;
                if (cut == track.Selected) GUI.color = Color.cyan;
                if (GUILayout.Button((cut == track.Selected ? "• " : "") + cut) && cut != track.Selected)
                    QueueListening(() => { track.Select(cut); _copySource = null; SwitchListeningVocal(); });
                GUI.color = color;
            }
        }

        private void DrawCutRow(ListeningTrack track, Cut cut)
        {
            string file = track.FileFor(cut);
            if (GUILayout.Button(new GUIContent($"{cut}   /   " + (file == null ? "Choose WAV or OGG..." : Shorten(Path.GetFileName(file), 28)), file)))
                QueueListening(() =>
                {
                    string path = PickListeningFile();
                    if (string.IsNullOrEmpty(path)) return;
                    track.Assign(cut, path);
                    _copySource = null;
                    SwitchListeningVocal();
                });
        }

        private static string PickListeningFile() => WinFolderPicker.PickFile("Choose your local WAV or Ogg Vorbis file", "Audio\0*.wav;*.ogg\0\0");

        private void DrawAudioCopy(string assigned)
        {
            if (_copyTask != null) { GUILayout.Label("Saving copy..."); return; }
            if (_copySource == null)
            {
                if (GUILayout.Button(assigned == null ? "Export audio from local file..." : "Export selected audio..."))
                    QueueListening(() =>
                    {
                        string source = assigned ?? PickListeningFile();
                        if (!string.IsNullOrEmpty(source)) _copySource = ListeningFiles.Audio(source);
                    });
                return;
            }
            GUILayout.Label(new GUIContent("Copy unchanged: " + Shorten(Path.GetFileName(_copySource), 26), _copySource));
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("I have copy rights · Save..."))
                QueueListening(() =>
                {
                    string folder = WinFolderPicker.PickFolder("Save a copy in this folder");
                    if (string.IsNullOrEmpty(folder)) return;
                    string source = _copySource;
                    _copySource = null;
                    _copyTask = Task.Run(() => ListeningFiles.SaveCopy(source, folder, true));
                });
            if (GUILayout.Button("Cancel")) _deferred = () => _copySource = null;
            GUILayout.EndHorizontal();
        }

        private void QueueListening(Action action)
        {
            var song = _selected;
            int vocal = _selectedVocalIdx;
            _deferred = () =>
            {
                if (Recording || _selected != song || vocal != _selectedVocalIdx) return;
                _listeningMessage = null;
                try { action(); }
                catch (Exception ex) { _listeningMessage = ex.Message; }
            };
        }
    }
}
