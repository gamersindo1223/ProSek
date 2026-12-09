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
    public class PjskAudio : MonoBehaviour, IPvTimeSink, IPvTransportSink
    {
        public float AudioOffset { get; set; } = 6f;
        public float DriftTolerance { get; set; } = 0.12f;

        private AudioSource _source;
        private string _loadedFor;
        private bool _wantPlaying;
        private float _wantTime;
        private int _loadGeneration;

        public bool IsReady => _source != null && _source.clip != null;
        public bool IsPlaying => _source != null && _source.isPlaying;
        public float Time => _source != null ? _source.time : 0f;
        public float Length => IsReady ? _source.clip.length : 0f;
        public string LastError { get; private set; }
        public bool IsDecoding { get; private set; }

        private float _volume = 1f;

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

        public static string CachedWavPathFor(string bundleSuffix)
        {
            string diskCache = PjskStore.ResolveDiskCacheRoot();
            return Path.Combine(diskCache, "audio", bundleSuffix + ".wav");
        }

        public IEnumerator LoadCoroutine(PjskStore store, string bundleSuffix)
        {
            return LoadCoroutine(store, null, bundleSuffix, false);
        }

        public IEnumerator LoadCoroutine(PjskStore store, PjskBundleLoader loader, string bundleSuffix, bool playImmediately = false)
        {
            Unload();
            int gen = ++_loadGeneration;
            if (playImmediately)
            {
                _wantPlaying = true;
                _wantTime = 0f;
            }

            string path = PathFor(store, bundleSuffix);
            AudioType audioType = AudioType.OGGVORBIS;

            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                string wavCache = CachedWavPathFor(bundleSuffix);
                if (File.Exists(wavCache) && new FileInfo(wavCache).Length > 1024)
                {
                    path = wavCache;
                    audioType = AudioType.WAV;
                }
                else if (!Application.isMobilePlatform && store != null && loader != null)
                {
                    string repo = PjskStore.FindRepoRoot();
                    string vgm = !string.IsNullOrEmpty(repo)
                        ? Path.Combine(repo, "tools", "bin", "vgmstream", "vgmstream-cli.exe")
                        : null;
                    string bundleName = PjskPaths.MusicLong(bundleSuffix);
                    if (!string.IsNullOrEmpty(vgm) && File.Exists(vgm) && store.Exists(bundleName))
                    {
                        IsDecoding = true;
                        AssetBundle ab = null;
                        string loadErr = null;
                        yield return loader.LoadAsync(bundleName, b => ab = b, e => loadErr = e, () => gen != _loadGeneration);
                        if (gen != _loadGeneration)
                        {
                            IsDecoding = false;
                            yield break;
                        }
                        if (ab != null)
                        {
                            TextAsset[] texts = ab.LoadAllAssets<TextAsset>();
                            if (texts != null && texts.Length > 0)
                            {
                                byte[] acbBytes = texts[0].bytes;
                                string wavDir = Path.GetDirectoryName(wavCache);
                                string tmpWav = wavCache + ".tmp_" + Guid.NewGuid().ToString("N") + ".wav";
                                string tmpAcb = Path.Combine(Application.temporaryCachePath, bundleSuffix + "_" + gen + ".acb");
                                Task decodeTask = Task.Run(() =>
                                {
                                    Directory.CreateDirectory(wavDir);
                                    File.WriteAllBytes(tmpAcb, acbBytes);
                                    try
                                    {
                                        var psi = new ProcessStartInfo(vgm, $"-o \"{tmpWav}\" \"{tmpAcb}\"")
                                        {
                                            CreateNoWindow = true,
                                            UseShellExecute = false,
                                            RedirectStandardOutput = true,
                                            RedirectStandardError = true,
                                        };
                                        using (Process proc = Process.Start(psi))
                                        {
                                            proc?.WaitForExit(30000);
                                        }
                                        if (File.Exists(tmpWav) && new FileInfo(tmpWav).Length > 1024)
                                        {
                                            if (File.Exists(wavCache)) File.Delete(wavCache);
                                            File.Move(tmpWav, wavCache);
                                        }
                                    }
                                    finally
                                    {
                                        try { if (File.Exists(tmpAcb)) File.Delete(tmpAcb); } catch (IOException) { }
                                        try { if (File.Exists(tmpWav)) File.Delete(tmpWav); } catch (IOException) { }
                                    }
                                });
                                while (!decodeTask.IsCompleted)
                                {
                                    yield return null;
                                }
                                if (gen != _loadGeneration)
                                {
                                    IsDecoding = false;
                                    yield break;
                                }
                                if (File.Exists(wavCache) && new FileInfo(wavCache).Length > 1024)
                                {
                                    path = wavCache;
                                    audioType = AudioType.WAV;
                                }
                            }
                        }
                        else if (!string.IsNullOrEmpty(loadErr))
                        {
                            Debug.LogWarning($"[ProSek] audio bundle load failed for '{bundleName}': {loadErr}");
                        }
                        IsDecoding = false;
                    }
                }
            }

            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                LastError = "no decoded audio for " + bundleSuffix;
                yield break;
            }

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

                if (_source == null)
                {
                    _source = gameObject.AddComponent<AudioSource>();
                    _source.playOnAwake = false;
                    _source.loop = false;
                    _source.spatialBlend = 0f;
                    _source.volume = _volume;
                }
                _source.clip = clip;
                _loadedFor = bundleSuffix;
                LastError = null;
                if (_wantPlaying)
                {
                    _source.time = Mathf.Clamp(_wantTime + AudioOffset, 0f, Mathf.Max(0f, clip.length - 0.01f));
                    _source.Play();
                }
            }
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
            IsDecoding = false;
            if (_source != null)
            {
                _source.Stop();
                _source.clip = null;
            }
            _loadedFor = null;
            _wantPlaying = false;
        }

        public string LoadedFor => _loadedFor;

        public void Sample(float time)
        {
            if (!IsReady || !_source.isPlaying)
            {
                return;
            }
            float want = Mathf.Clamp(time + AudioOffset, 0f, _source.clip.length);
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

            float want = Mathf.Clamp(time + AudioOffset, 0f, _source.clip.length);
            if (playing)
            {
                if (!_source.isPlaying)
                {
                    _source.time = want;
                    _source.Play();
                }
            }
            else if (_source.isPlaying)
            {
                _source.Pause();
            }
        }
    }
}
