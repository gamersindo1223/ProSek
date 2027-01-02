using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Video;
using ProSek.Core;
using Debug = UnityEngine.Debug;

namespace ProSek.Viewer
{
    /// <summary>Record only the scene camera or movie texture, never the IMGUI backbuffer.</summary>
    public class PjskRecorder : MonoBehaviour
    {
        private RenderTexture _captureRt;
        private Texture2D _readbackTex;
        private AsyncGPUReadbackRequest _readback;
        private bool _pendingReadback;
        private FrameSequence _output;
        private string _audioFilePath;
        private float _audioStartSec;
        private float? _prevCaptureDelta;
        private LivePvPlayer _clock;
        private double _startTime;
        private VideoPlayer _movie;
        private VideoTimeUpdateMode _movieClock;

        internal Action Interrupted { private get; set; }
        public bool IsRecording { get; private set; }
        public bool IsFinalizing { get; private set; }
        public int RecordedFrames { get; private set; }
        public int FrameLimit { get; private set; }
        public int Fps { get; private set; } = 60;
        public int Width { get; private set; } = 1280;
        public int Height { get; private set; } = 720;
        public RecordingFormat Format { get; private set; }
        public string LastOutputPath { get; private set; }
        public string LastError { get; private set; }
        public bool ShouldStop => LastError != null || (FrameLimit > 0 && RecordedFrames >= FrameLimit);
        public float RecordedSeconds => (float)RecordedFrames / Fps;

        public static string DefaultRecordingsDirectory()
        {
            string repo = PjskStore.FindRepoRoot();
            if (!string.IsNullOrEmpty(repo) && !Application.isMobilePlatform)
            {
                return Path.Combine(repo, "decoded", "recordings");
            }
            return Path.Combine(Application.persistentDataPath, "recordings");
        }

        public static string DefaultCapturesDirectory()
        {
            string repo = PjskStore.FindRepoRoot();
            if (!string.IsNullOrEmpty(repo) && !Application.isMobilePlatform)
            {
                return Path.Combine(repo, "decoded", "captures");
            }
            return Path.Combine(Application.persistentDataPath, "captures");
        }

        public string CaptureCleanScreenshot(
            LivePvPlayer pvPlayer,
            Camera freeCamera,
            Texture videoTexture,
            string tag = "capture",
            int width = 1280,
            int height = 720)
        {
            string dir = DefaultCapturesDirectory();
            Directory.CreateDirectory(dir);
            string safeTag = SanitizeFileStem(tag);
            string outPath = Path.Combine(dir, $"ProSek_{safeTag}_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png");

            var prev = RenderTexture.active;
            var rt = RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.ARGBHalf);
            Texture2D tex = null;
            try
            {
                RenderSourceToTarget(rt, pvPlayer, freeCamera, videoTexture);
                RenderTexture.active = rt;
                tex = new Texture2D(width, height, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                File.WriteAllBytes(outPath, tex.EncodeToPNG());
                return LastOutputPath = outPath;
            }
            finally
            {
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
                if (tex) ReleaseObject(tex);
            }
        }

        public bool StartRecording(
            string tag,
            string audioFilePath = null,
            float audioStartSec = 0f,
            int width = 1280,
            int height = 720,
            int fps = 60,
            string explicitOutPath = null,
            bool lockFramerate = true,
            RecordingFormat format = RecordingFormat.MP4,
            int frameLimit = 0,
            LivePvPlayer player = null,
            VideoPlayer movie = null)
        {
            if (IsRecording || IsFinalizing) return false;
            LastError = LastOutputPath = null;
            RecordedFrames = 0;
            FrameLimit = Math.Max(0, frameLimit);
            Width = Mathf.Max(160, width & ~1);
            Height = Mathf.Max(90, height & ~1);
            Fps = Mathf.Clamp(fps, format == RecordingFormat.MP4 ? 15 : 1, 120);
            _audioFilePath = audioFilePath;
            _audioStartSec = Mathf.Max(0f, audioStartSec);
            try
            {
                if (Application.isPlaying && !isActiveAndEnabled) throw new InvalidOperationException("Recorder is disabled.");
                if (format == RecordingFormat.GIF && (Fps > 50 || 100 % Fps != 0))
                    throw new ArgumentException("GIF requires a whole centisecond delay (try 10, 20 or 25 fps).");
                if (Width > SystemInfo.maxTextureSize || Height > SystemInfo.maxTextureSize || (long)Width * Height > 3840 * 2160)
                    throw new ArgumentException("Output exceeds the supported texture size.");
                if (string.IsNullOrEmpty(explicitOutPath)) explicitOutPath = null;
                else if (File.Exists(explicitOutPath) || Directory.Exists(explicitOutPath))
                    throw new IOException("Recording destination exists. Choose a new output name.");
                string dir = explicitOutPath == null ? DefaultRecordingsDirectory() : Path.GetDirectoryName(Path.GetFullPath(explicitOutPath));
                Directory.CreateDirectory(dir);
                string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
                string stem = Path.Combine(dir, $"ProSek_{SanitizeFileStem(tag)}_{stamp}");

                _captureRt = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32);
                if (!_captureRt.Create() || _captureRt.width != Width || _captureRt.height != Height)
                    throw new IOException("Cannot allocate recording texture. Try a smaller size.");
                if (!SystemInfo.supportsAsyncGPUReadback || !Application.isPlaying)
                    _readbackTex = new Texture2D(Width, Height, TextureFormat.RGBA32, false);
                _output = new FrameSequence(stem, explicitOutPath, format, Width, Height, Fps, !Application.isMobilePlatform);
                Format = _output.Format;
                if (lockFramerate)
                {
                    _prevCaptureDelta = Time.captureDeltaTime;
                    Time.captureFramerate = Fps;
                    if (movie)
                    {
                        _movie = movie;
                        _movieClock = movie.timeUpdateMode;
                        if (_movieClock != VideoTimeUpdateMode.GameTime) movie.timeUpdateMode = VideoTimeUpdateMode.GameTime;
                    }
                    else if (player && player.IsLoaded && player.enabled)
                    {
                        // Own Tick until stop. Otherwise the UI and shortcut take different
                        // first samples depending on whether Update already ran this frame.
                        _clock = player;
                        player.enabled = false;
                    }
                }
                IsRecording = true;
                return true;
            }
            catch (Exception e)
            {
                LastError = e.GetBaseException().Message;
                try { ReleaseCapture(); }
                catch (Exception cleanup) { Debug.LogWarning(cleanup.Message); }
                _output?.Finish(0, null, 0f, true);
                _output = null;
                return false;
            }
        }

        public void SetLateAudioSource(string audioFilePath)
        {
            if (IsRecording && Format == RecordingFormat.MP4 && string.IsNullOrEmpty(_audioFilePath) && !string.IsNullOrEmpty(audioFilePath))
            {
                // Preserve the start time of the first frame, not the time decoding finished.
                _audioFilePath = audioFilePath;
            }
        }

        private void AdvanceClock()
        {
            if (!_clock) return;
            if (RecordedFrames == 0)
            {
                // BeginCaptureTransport has now applied any requested start seek.
                _startTime = _clock.CameraTime;
                int remaining = FrameSequence.FrameCount(_clock.CameraDuration - _startTime, Fps);
                if (FrameLimit == 0 || FrameLimit > remaining) FrameLimit = remaining;
            }
            else
            {
                double at = _startTime + (double)RecordedFrames / Fps;
                _clock.Tick((float)(at - _clock.CameraTime));
            }
        }

        public void CaptureFrame(LivePvPlayer pvPlayer, Camera freeCamera, Texture videoTexture)
        {
            if (!IsRecording || ShouldStop) return;
            var prev = RenderTexture.active;
            try
            {
                if (_output.Error is string error) throw new IOException(error);
                AdvanceClock();
                // One request in flight. Drain it before reusing its RT, including on
                // the last frame. No out-of-order callbacks or global WaitAllRequests.
                FlushReadback();
                RenderSourceToTarget(_captureRt, pvPlayer, freeCamera, videoTexture);
                if (_readbackTex)
                {
                    RenderTexture.active = _captureRt;
                    _readbackTex.ReadPixels(new Rect(0, 0, Width, Height), 0, 0, false);
                    Submit(_readbackTex.GetRawTextureData<byte>());
                }
                else
                {
                    _readback = AsyncGPUReadback.Request(_captureRt, 0, TextureFormat.RGBA32);
                    _pendingReadback = true;
                }
                ++RecordedFrames;
            }
            catch (Exception e) { LastError = e.GetBaseException().Message; }
            finally { RenderTexture.active = prev; }
        }

        private void FlushReadback(bool discard = false)
        {
            if (!_pendingReadback) return;
            _pendingReadback = false;
            if (!_readback.done) _readback.WaitForCompletion();
            if (discard) return;
            if (_readback.hasError) throw new IOException("GPU readback failed. Try a smaller output size.");
            Submit(_readback.GetData<byte>());
        }

        private void Submit(NativeArray<byte> data)
        {
            byte[] pixels = _output.Rent();
            if (data.Length != pixels.Length) throw new IOException("Unexpected recording frame size.");
            NativeArray<byte>.Copy(data, pixels, data.Length);
            _output.Submit(pixels);
        }

        public string StopRecordingBlocking() => StopRecordingAsync(background: false).GetAwaiter().GetResult();

        public async Task<string> StopRecordingAsync(bool background = true, bool cancel = false)
        {
            if (!IsRecording) return null;
            IsRecording = false;
            IsFinalizing = true;
            Interrupted = null;
            try
            {
                try { FlushReadback(cancel || LastError != null); }
                catch (Exception e) { LastError = e.GetBaseException().Message; }
                try { ReleaseCapture(); }
                catch (Exception e) { LastError = e.GetBaseException().Message; }
                bool discard = cancel || LastError != null;
                void Finish() => _output.Finish(RecordedFrames, _audioFilePath, _audioStartSec, discard);
                if (background) await Task.Run(Finish);
                else Finish();
                if (discard) return null;
                return LastOutputPath = _output.OutputPath;
            }
            catch (Exception e)
            {
                LastError = e.GetBaseException().Message;
                Debug.LogWarning($"[ProSek] recorder stop error: {e}");
                return null;
            }
            finally
            {
                _output = null;
                IsFinalizing = false;
            }
        }

        internal static void FinalizeMp4Mux(
            string tempVideoPath,
            string finalOutputPath,
            string audioFilePath,
            float audioStartSec,
            float durationSec)
        {
            if (!File.Exists(tempVideoPath) || new FileInfo(tempVideoPath).Length == 0)
                throw new IOException("ffmpeg did not produce a video.");

            bool hasAudio = !string.IsNullOrEmpty(audioFilePath) && File.Exists(audioFilePath) && durationSec > 0.08f;
            if (hasAudio)
            {
                // Mux to our own path. File.Move below never overwrites a destination
                // created by another process while the recording was in progress.
                string muxPath = tempVideoPath + ".mux.mp4";
                CultureInfo inv = CultureInfo.InvariantCulture;
                string args = string.Format(
                    inv,
                    "-n -i \"{0}\" -ss {1:F3} -i \"{2}\" -t {3:F3} -map 0:v:0 -map 1:a:0 -c:v copy -c:a aac -b:a 192k -movflags +faststart \"{4}\"",
                    tempVideoPath,
                    Mathf.Max(0f, audioStartSec),
                    audioFilePath,
                    durationSec,
                    muxPath);
                try
                {
                    var psi = new ProcessStartInfo("ffmpeg", args)
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false,
                        RedirectStandardError = true,
                        RedirectStandardOutput = true,
                    };
                    using (Process mux = Process.Start(psi))
                    {
                        if (mux != null)
                        {
                            Task<string> errTask = mux.StandardError.ReadToEndAsync();
                            if (!mux.WaitForExit(30000))
                            {
                                mux.Kill();
                                mux.WaitForExit();
                            }
                            Task.WaitAll(new Task[] { errTask }, 1000);
                            if (mux.ExitCode == 0 && File.Exists(muxPath) && new FileInfo(muxPath).Length > 512)
                            {
                                File.Move(muxPath, finalOutputPath);
                                return;
                            }
                        }
                    }
                }
                catch (Exception) when (!File.Exists(finalOutputPath)) { /* Fall back to the silent video. */ }
                finally
                {
                    try { File.Delete(muxPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
            }
            File.Move(tempVideoPath, finalOutputPath);
        }

        private static void RenderSourceToTarget(
            RenderTexture target,
            LivePvPlayer pvPlayer,
            Camera freeCamera,
            Texture videoTexture)
        {
            if (videoTexture != null)
            {
                Graphics.Blit(videoTexture, target);
                return;
            }
            if (pvPlayer != null && pvPlayer.IsLoaded)
            {
                if (!pvPlayer.ActiveCamera) throw new InvalidOperationException("No active recording camera.");
                pvPlayer.RenderFrameToTexture(target);
                return;
            }
            if (!freeCamera) throw new InvalidOperationException("No camera or movie to record.");
            RenderTexture prevTarget = freeCamera.targetTexture;
            try
            {
                freeCamera.targetTexture = target;
                freeCamera.Render();
            }
            finally { freeCamera.targetTexture = prevTarget; }
        }

        private void ReleaseCapture()
        {
            if (_prevCaptureDelta.HasValue) Time.captureDeltaTime = _prevCaptureDelta.Value;
            _prevCaptureDelta = null;
            if (_clock) _clock.enabled = true;
            _clock = null;
            if (_captureRt)
            {
                _captureRt.Release();
                ReleaseObject(_captureRt);
                _captureRt = null;
            }
            if (_readbackTex) ReleaseObject(_readbackTex);
            _readbackTex = null;
            var movie = _movie;
            _movie = null;
            if (movie && movie.timeUpdateMode != _movieClock) movie.timeUpdateMode = _movieClock;
        }

        private static void ReleaseObject(UnityEngine.Object obj)
        {
            if (Application.isPlaying) Destroy(obj);
            else DestroyImmediate(obj);
        }

        private static string SanitizeFileStem(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return "clip";
            }
            char[] invalid = Path.GetInvalidFileNameChars();
            var chars = raw.Trim().ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                if (Array.IndexOf(invalid, chars[i]) >= 0 || char.IsWhiteSpace(chars[i]))
                {
                    chars[i] = '_';
                }
            }
            string s = new string(chars);
            return s.Length > 40 ? s.Substring(0, 40) : s;
        }

        private void OnDisable()
        {
            if (!IsRecording) return;
            try { Interrupted?.Invoke(); }
            finally { StopRecordingBlocking(); }
        }
    }
}
