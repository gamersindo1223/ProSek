using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Video;
using ProSek.Core;
using ProSek.Generated;

namespace ProSek.Viewer
{
    /// <summary>
    /// Plays the game's 2D / Original MVs, extracting CRI USM bundles from
    /// <c>live/2dmode/*</c> into cached H.264 MP4 files on demand via <c>tools/extract_usm.py</c>.
    /// </summary>
    public class PjskVideoPlayer : MonoBehaviour
    {
        private VideoPlayer _player;
        private RenderTexture _texture;
        private string _path;
        private int _extractGeneration;

        private AudioSource _embedded;
        private bool _paused;
        private PjskAudio _syncedAudio;
        public event Action<string> PlaybackFailed;
        private long _pendingFrame = -1;
        public bool IsOpen => _player != null;
        public bool IsReady => IsOpen && _player.isPrepared;
        public bool IsPlaying => _player != null && _player.isPlaying;
        public bool Paused => _paused;
        public bool CanSeek => IsReady && _player.canSetTime;
        public bool CanChangeRate => IsReady && _player.canSetPlaybackSpeed;
        public float Rate => IsReady ? _player.playbackSpeed : 1f;
        public bool Loop { get => IsOpen && _player.isLooping; set { if (IsOpen) _player.isLooping = value; } }
        public long Frame => _pendingFrame >= 0 ? _pendingFrame : IsReady ? _player.frame : 0;
        public void SetRate(float rate)
        {
            if (CanChangeRate) _player.playbackSpeed = Mathf.Clamp(rate, 0.25f, 2f);
        }

        public void Seek(double seconds)
        {
            if (!CanSeek) return;
            _pendingFrame = -1;
            _player.time = Math.Max(0d, Math.Min(seconds, Length));
        }

        public void StepFrame(int delta)
        {
            if (!CanSeek || _player.frameCount == 0) return;
            Pause();
            _pendingFrame = Math.Max(0, Math.Min(Frame + delta, (long)_player.frameCount - 1));
            _player.frame = _pendingFrame;
        }

        public void SyncAudio(PjskAudio audio)
        {
            if (!IsOpen || !audio) return;
            _syncedAudio = audio;
            if (_embedded)
            {
                _embedded.volume = audio.Volume;
                _embedded.mute = audio.IsReady || audio.Muted;
            }
            float time = (float)Math.Max(0d, Time);
            bool play = !_paused && IsPlaying;
            if (!Mathf.Approximately(audio.PlaybackRate, Rate)) audio.PlaybackRate = Rate;
            // The audio load may have been replaced even if the movie never paused.
            if (play != audio.WantsPlayback || (!play && Mathf.Abs(audio.RequestedTime - time) > .0001f) ||
                (play && audio.IsReady && !audio.IsPlaying && time < audio.Length - 0.05f))
                audio.OnTransportChanged(play, time);
            else audio.Sample(time);
        }
        public bool IsExtracting { get; private set; }
        public Texture Image => _texture;
        public string LastError { get; private set; }
        public string Path => _path;

        public double Time => _player != null ? _player.time : 0d;

        public double Length
        {
            get
            {
                if (_player == null)
                {
                    return 0d;
                }
                if (_player.clip != null)
                {
                    return _player.clip.length;
                }
                return _player.frameRate > 0f ? _player.frameCount / _player.frameRate : 0d;
            }
        }

        public static HashSet<int> Scan(string root, string variant = null)
        {
            var ids = new HashSet<int>();
            if (string.IsNullOrEmpty(root))
            {
                return ids;
            }
            string dir = System.IO.Path.Combine(root, "video");
            if (!Directory.Exists(dir))
            {
                return ids;
            }
            foreach (string file in Directory.GetFiles(dir, "*" + PjskGeneratedConfig.VideoOutputExtension))
            {
                string name = System.IO.Path.GetFileNameWithoutExtension(file);
                int cut = name.IndexOf('_');
                int id;
                if (cut > 0 && (variant == null || name.Substring(cut + 1).Equals(variant, StringComparison.OrdinalIgnoreCase)) &&
                    int.TryParse(name.Substring(0, cut), out id))
                {
                    ids.Add(id);
                }
            }
            return ids;
        }

        public static string Find(string root, int musicId, string preferredVariant = null)
        {
            if (string.IsNullOrEmpty(root))
            {
                return null;
            }
            string[] variants = !string.IsNullOrEmpty(preferredVariant)
                ? new[] { preferredVariant }
                : new[] { "original_mv", "sekai_mv" };
            foreach (string variant in variants)
            {
                string path = System.IO.Path.Combine(
                    root, "video", $"{musicId:0000}_{variant}{PjskGeneratedConfig.VideoOutputExtension}");
                if (File.Exists(path))
                {
                    return path;
                }
            }
            return null;
        }

        public static string FindAcrossStores(PjskStore store, int musicId, string preferredVariant = null)
        {
            string diskCache = PjskStore.ResolveDiskCacheRoot();
            return Find(store?.Root, musicId, preferredVariant)
                   ?? Find(store?.FallbackRoot, musicId, preferredVariant)
                   ?? Find(diskCache, musicId, preferredVariant);
        }

        /// <summary>
        /// Locate an already-extracted MP4 or extract <paramref name="bundleName"/> on demand
        /// off the main thread, then begin playback.
        /// </summary>
        public IEnumerator EnsureAndPlayCoroutine(
            PjskStore store,
            string bundleName,
            int musicId,
            string variant,
            Action<string> onStatus,
            Action<bool> onComplete)
        {
            Stop();
            LastError = null;
            int gen = ++_extractGeneration;
            string path = FindAcrossStores(store, musicId, variant);

            if (string.IsNullOrEmpty(path) && !Application.isMobilePlatform && store != null && store.Exists(bundleName))
            {
                string repo = PjskStore.FindRepoRoot();
                string script = !string.IsNullOrEmpty(repo)
                    ? System.IO.Path.Combine(repo, "tools", "extract_usm.py")
                    : null;
                if (!string.IsNullOrEmpty(script) && File.Exists(script))
                {
                    string outDir = System.IO.Path.Combine(PjskStore.ResolveDiskCacheRoot(), "video");
                    Directory.CreateDirectory(outDir);
                    IsExtracting = true;
                    onStatus?.Invoke($"Extracting {variant} for song {musicId:0000}...");
                    string errText = null;
                    Task task = Task.Run(() =>
                    {
                        var psi = new ProcessStartInfo(
                            "python",
                            $"-I \"{script}\" \"{bundleName}\" --out \"{outDir}\"")
                        {
                            CreateNoWindow = true,
                            UseShellExecute = false,
                            RedirectStandardOutput = true,
                            RedirectStandardError = true,
                            WorkingDirectory = repo,
                        };
                        using (Process proc = Process.Start(psi))
                        {
                            if (proc != null)
                            {
                                errText = proc.StandardError.ReadToEnd();
                                proc.WaitForExit(180000);
                            }
                        }
                    });
                    while (!task.IsCompleted)
                    {
                        yield return null;
                    }
                    if (gen != _extractGeneration)
                    {
                        yield break;
                    }
                    IsExtracting = false;
                    path = FindAcrossStores(store, musicId, variant);
                    if (string.IsNullOrEmpty(path) && !string.IsNullOrEmpty(errText))
                    {
                        LastError = errText.Trim();
                    }
                }
            }

            if (string.IsNullOrEmpty(path))
            {
                if (string.IsNullOrEmpty(LastError))
                {
                    LastError = $"no extracted 2D MV for {bundleName}";
                }
                onComplete?.Invoke(false);
                yield break;
            }

            bool ok = Play(path);
            onComplete?.Invoke(ok);
        }

        public bool Play(string path)
        {
            Stop();
            LastError = null;
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                LastError = "no converted 2D MV at " + path;
                return false;
            }

            try
            {
                _path = path;
                _texture = new RenderTexture(1280, 720, 24, RenderTextureFormat.ARGB32);
                _texture.Create();
                _player = gameObject.AddComponent<VideoPlayer>();
                _player.playOnAwake = false;
                _player.isLooping = true;
                _player.renderMode = VideoRenderMode.RenderTexture;
                _player.targetTexture = _texture;
                _player.aspectRatio = VideoAspectRatio.FitInside;
                _player.source = VideoSource.Url;
                _player.url = new Uri(path).AbsoluteUri;
                _player.audioOutputMode = VideoAudioOutputMode.AudioSource;
                _embedded = gameObject.AddComponent<AudioSource>();
                _player.SetTargetAudioSource(0, _embedded);
                _player.errorReceived += (p, message) =>
                {
                    if (p != _player) return;
                    LastError = message;
                    Stop();
                    PlaybackFailed?.Invoke(message);
                };
                _player.loopPointReached += p => { if (p == _player && !p.isLooping) _paused = true; };
                _player.seekCompleted += p =>
                {
                    if (p != _player) return;
                    if (p.frame == _pendingFrame) _pendingFrame = -1;
                    if (_syncedAudio) _syncedAudio.OnTransportChanged(!_paused && p.isPlaying, (float)Math.Max(0d, p.time));
                };
                _player.Play();
                return true;
            }
            catch (Exception e)
            {
                LastError = e.Message;
                Stop();
                return false;
            }
        }

        public void Pause()
        {
            _paused = true;
            if (_player != null && _player.isPlaying)
            {
                _player.Pause();
            }
        }

        public void Resume()
        {
            _paused = false;
            _pendingFrame = -1;
            if (_player != null && !_player.isPlaying)
            {
                if (IsReady && Length > 0 && Time >= Length - 0.05) Seek(0d);
                _player.Play();
            }
        }

        public void Stop()
        {
            _extractGeneration++;
            if (_syncedAudio) _syncedAudio.OnTransportChanged(false, 0f);
            _syncedAudio = null;
            _paused = false;
            _pendingFrame = -1;
            IsExtracting = false;
            if (_embedded != null)
            {
                Destroy(_embedded);
                _embedded = null;
            }
            if (_player != null)
            {
                _player.Stop();
                Destroy(_player);
                _player = null;
            }
            if (_texture != null)
            {
                _texture.Release();
                Destroy(_texture);
                _texture = null;
            }
            _path = null;
        }

        private void OnDestroy()
        {
            Stop();
        }
    }
}
