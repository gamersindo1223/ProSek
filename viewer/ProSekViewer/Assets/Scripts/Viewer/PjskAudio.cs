using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;
using ProSek.Core;
using ProSek.Generated;
using Debug = UnityEngine.Debug;

namespace ProSek.Viewer
{
    /// <summary>
    /// Song audio for Live PVs, 2D/Original MVs, and standalone playback.
    ///
    /// Resolves pre-decoded Ogg Vorbis files first, then disk-cached WAV files, and on
    /// desktop automatically decodes CRI ACB bundles from <c>music/long/*</c> on demand
    /// via <c>vgmstream-cli</c> so every cached song plays with full audio.
    /// </summary>
    public class PjskAudio : MonoBehaviour, IPvTimeSink, IPvTransportSink, IPvRateSink
    {
        // All MV vocals share the same timeline origin, including after an asynchronous switch.
        public float AudioOffset { get; set; }
        private float _rate = 1f;
        public float PlaybackRate
        {
            get => _rate;
            set
            {
                _rate = Mathf.Clamp(value, 0.25f, 2f);
                if (_source != null) _source.pitch = _rate;
            }
        }
        public float DriftTolerance { get; set; } = 0.12f;

        private AudioSource _source;
        private string _loadedFor;
        private bool _wantPlaying;
        private float _wantTime;
        internal float RequestedTime => _wantTime;
        internal bool WantsPlayback => _wantPlaying;
        private int _loadGeneration;
        private bool _standalone, _loopDirect;

        internal void SetListeningMode(bool loop)
        {
            _standalone = true;
            _loopDirect = loop;
            if (_source) _source.loop = loop;
        }

        public bool IsReady => _source != null && _source.clip != null;
        public bool IsPlaying => _source != null && _source.isPlaying;
        public float Time => _source != null ? _source.time : 0f;
        public float Length => IsReady ? _source.clip.length : 0f;
        public string LastError { get; private set; }
        public bool IsDecoding { get; private set; }
        public string LoadedFilePath { get; private set; }

        private float _volume = 1f;
        private bool _muted;

        public bool Muted
        {
            get => _muted;
            set
            {
                _muted = value;
                if (_source != null)
                {
                    _source.mute = _muted;
                }
            }
        }

        public float Volume
        {
            get => _source != null ? _source.volume : _volume;
            set
            {
                _volume = Mathf.Clamp01(value);
                if (_source != null)
                {
                    _source.volume = _volume;
                }
            }
        }

        public static string PathFor(PjskStore store, string bundleSuffix)
        {
            if (store == null || string.IsNullOrEmpty(bundleSuffix))
            {
                return null;
            }
            string primary = Path.Combine(store.Root, "audio", bundleSuffix + PjskGeneratedConfig.AudioStreamExtension);
            if (File.Exists(primary) || string.IsNullOrEmpty(store.FallbackRoot))
            {
                return primary;
            }
            string fallback = Path.Combine(store.FallbackRoot, "audio", bundleSuffix + PjskGeneratedConfig.AudioStreamExtension);
            return File.Exists(fallback) ? fallback : primary;
        }

        public static string SanitizeCacheKey(string key)
        {
            if (string.IsNullOrEmpty(key))
            {
                return "audio";
            }
            return key.Replace('/', '_').Replace('\\', '_').Replace(':', '_');
        }

        public static string CachedWavPathFor(string key)
        {
            string diskCache = PjskStore.ResolveDiskCacheRoot();
            return Path.Combine(diskCache, "audio", SanitizeCacheKey(key) + ".wav");
        }

        /// <summary>
        /// Decode a CRI ACB Android bundle directly to PCM WAV via <c>tools/decode_audio.py</c>
        /// (which reads the Android UnityFS bundle in Python + UnityPy and invokes vgmstream-cli,
        /// avoiding Unity Windows rejecting Android platform-13 audio bundles).
        /// </summary>
        public static bool DecodeToWavBlocking(
            string repoRoot,
            string argFlag,
            string argValue,
            string wavOut,
            out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(repoRoot))
            {
                error = "repo root not found";
                return false;
            }
            string script = Path.Combine(repoRoot, "tools", "decode_audio.py");
            if (!File.Exists(script))
            {
                error = "decode_audio.py missing";
                return false;
            }

            try
            {
                string dir = Path.GetDirectoryName(wavOut);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                var psi = new ProcessStartInfo(
                    "python",
                    $"-I \"{script}\" {argFlag} \"{argValue}\" --wav-out \"{wavOut}\"")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WorkingDirectory = repoRoot,
                };
                using (Process proc = Process.Start(psi))
                {
                    if (proc == null)
                    {
                        error = "failed to start python";
                        return false;
                    }
                    Task<string> outTask = proc.StandardOutput.ReadToEndAsync();
                    Task<string> errTask = proc.StandardError.ReadToEndAsync();
                    if (!proc.WaitForExit(45000))
                    {
                        try { proc.Kill(); } catch (Exception) { }
                        error = "audio decode timed out";
                        return false;
                    }
                    Task.WaitAll(new Task[] { outTask, errTask }, 2000);
                    if (proc.ExitCode != 0 || !File.Exists(wavOut) || new FileInfo(wavOut).Length <= 1024)
                    {
                        string errText = errTask.IsCompleted ? errTask.Result : string.Empty;
                        string outText = outTask.IsCompleted ? outTask.Result : string.Empty;
                        string detail = !string.IsNullOrWhiteSpace(errText) ? errText.Trim() : outText.Trim();
                        if (detail.Length > 180)
                        {
                            detail = detail.Substring(detail.Length - 180);
                        }
                        error = string.IsNullOrEmpty(detail)
                            ? $"decode_audio.py exited with code {proc.ExitCode}"
                            : detail;
                        return false;
                    }
                }
                return true;
            }
            catch (Exception e)
            {
                error = e.Message;
                return false;
            }
        }

        public IEnumerator LoadCoroutine(PjskStore store, string bundleSuffix)
        {
            return LoadCoroutine(store, null, bundleSuffix, false, 0f);
        }

        public IEnumerator LoadCoroutine(
            PjskStore store,
            PjskBundleLoader loader,
            string bundleSuffix,
            bool playImmediately = false,
            float startTime = 0f)
        {
            Unload();
            int gen = ++_loadGeneration;
            _wantTime = startTime;
            _wantPlaying = playImmediately;

            string path = PathFor(store, bundleSuffix);
            AudioType audioType = AudioType.OGGVORBIS;
            string decodeError = null;

            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                string wavCache = CachedWavPathFor(bundleSuffix);
                if (File.Exists(wavCache) && new FileInfo(wavCache).Length > 1024)
                {
                    path = wavCache;
                    audioType = AudioType.WAV;
                }
                else if (!Application.isMobilePlatform && store != null)
                {
                    bool hasAudioBundle =
                        store.Exists(PjskPaths.MusicLong(bundleSuffix)) ||
                        store.Exists(PjskPaths.MusicShort(bundleSuffix));
                    string repo = PjskStore.FindRepoRoot();
                    if (hasAudioBundle && !string.IsNullOrEmpty(repo))
                    {
                        IsDecoding = true;
                        bool ok = false;
                        Task decodeTask = Task.Run(() =>
                        {
                            ok = DecodeToWavBlocking(
                                repo, "--bundle-suffix", bundleSuffix, wavCache, out decodeError);
                        });
                        while (!decodeTask.IsCompleted)
                        {
                            yield return null;
                        }
                        if (gen != _loadGeneration)
                        {
                            yield break;
                        }
                        IsDecoding = false;
                        if (ok && File.Exists(wavCache) && new FileInfo(wavCache).Length > 1024)
                        {
                            path = wavCache;
                            audioType = AudioType.WAV;
                        }
                        else if (!string.IsNullOrEmpty(decodeError))
                        {
                            Debug.LogWarning($"[ProSek] audio decode failed for '{bundleSuffix}': {decodeError}");
                        }
                    }
                }
            }

            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                LastError = string.IsNullOrEmpty(decodeError)
                    ? "no decoded audio for " + bundleSuffix
                    : $"audio decode failed ({bundleSuffix}): {decodeError}";
                yield break;
            }

            yield return ReadClip(path, audioType, bundleSuffix, gen);
        }

        // Standalone, user-assigned files only. Never fall back to a bundle or the normal
        // vocal cache if an assigned file disappears or cannot be played.
        internal IEnumerator LoadListeningFile(string suffix, string file, bool play, float at)
        {
            Unload();
            _wantPlaying = play;
            _standalone = true;
            _wantTime = at;
            try { file = ListeningFiles.Audio(file); }
            catch (Exception ex) { LastError = ex.Message; }
            if (LastError != null) yield break;
            AudioType type = Path.GetExtension(file).Equals(".wav", StringComparison.OrdinalIgnoreCase)
                ? AudioType.WAV : AudioType.OGGVORBIS;
            yield return ReadClip(file, type, suffix, _loadGeneration);
        }

        private IEnumerator ReadClip(string path, AudioType audioType, string bundleSuffix, int gen)
        {
            using (UnityWebRequest request = UnityWebRequestMultimedia.GetAudioClip(
                       new Uri(path).AbsoluteUri, audioType))
            {
                yield return request.SendWebRequest();
                if (gen != _loadGeneration)
                {
                    yield break;
                }
                if (request.result != UnityWebRequest.Result.Success)
                {
                    LastError = request.error;
                    yield break;
                }

                AudioClip clip = DownloadHandlerAudioClip.GetContent(request);
                if (clip == null)
                {
                    LastError = "decoded audio was empty";
                    yield break;
                }

                // A shorter cut may not contain the old position. Never rewind an MV sink.
                if (_standalone) _wantTime = ListeningFiles.SwitchTime(_wantTime, clip.length);
                BindClip(clip, bundleSuffix, path);
            }
        }

        // Only called after verifying that the asynchronous load is still current.
        internal void BindClip(AudioClip clip, string bundleSuffix, string path)
        {
            if (_source == null)
            {
                _source = gameObject.AddComponent<AudioSource>();
                _source.playOnAwake = false;
                _source.spatialBlend = 0f;
                _source.volume = _volume;
                _source.mute = _muted;
            }
            _source.pitch = _rate;
            _source.loop = _loopDirect;
            _source.clip = clip;
            _loadedFor = bundleSuffix;
            LoadedFilePath = path;
            LastError = null;
            OnTransportChanged(_wantPlaying, _wantTime);
        }

        public void SeekDirect(float time)
        {
            if (IsReady)
            {
                _source.time = Mathf.Clamp(time, 0f, Mathf.Max(0f, _source.clip.length - 0.01f));
            }
        }

        public void TogglePlayDirect()
        {
            if (!IsReady) return;
            if (_source.isPlaying) _source.Pause();
            else _source.Play();
        }

        public void Unload()
        {
            _loadGeneration++;
            _standalone = _loopDirect = false;
            IsDecoding = false;
            LastError = null;
            if (_source != null)
            {
                _source.Stop();
                _source.loop = false;
                AudioClip clip = _source.clip;
                _source.clip = null;
                if (clip != null) Destroy(clip);
            }
            _loadedFor = null;
            LoadedFilePath = null;
            _wantPlaying = false;
            _wantTime = 0f;
        }

        public string LoadedFor => _loadedFor;

        public void Sample(float time)
        {
            // Decoding can take seconds; cue the new clip at the latest sample, not the click.
            _wantTime = time;
            if (!IsReady || !_source.isPlaying)
            {
                return;
            }
            float maxTime = Mathf.Max(0f, _source.clip.length - 0.05f);
            float want = time + AudioOffset;
            if (want >= maxTime)
            {
                _source.Pause();
                return;
            }
            want = Mathf.Clamp(want, 0f, maxTime);
            if (Mathf.Abs(_source.time - want) > DriftTolerance)
            {
                _source.time = want;
            }
        }

        public void OnTransportChanged(bool playing, float time)
        {
            _wantTime = time;
            _wantPlaying = playing;
            if (!IsReady)
            {
                return;
            }

            float maxTime = Mathf.Max(0f, _source.clip.length - 0.05f);
            float want = time + AudioOffset;
            bool run = playing && want < maxTime;
            if (!run && _source.isPlaying) _source.Pause();
            // A transport event is an explicit seek, even if it is less than DriftTolerance.
            _source.time = Mathf.Clamp(want, 0f, maxTime);
            if (run && !_source.isPlaying) _source.Play();
        }
    }
}
