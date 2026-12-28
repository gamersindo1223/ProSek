using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using ProSek.Core;
using Debug = UnityEngine.Debug;

namespace ProSek.Viewer
{
    /// <summary>
    /// Clean UI-free screenshot capture and 60 FPS H.264 MP4 (+ synced AAC song audio) video recorder.
    /// Captures directly from the active 3D MV, 2D MV, or free-orbit camera <see cref="RenderTexture"/>
    /// so IMGUI overlays never appear in captured screenshots or recorded videos.
    /// </summary>
    public class PjskRecorder : MonoBehaviour
    {
        private RenderTexture _captureRt;
        private RenderTexture[] _captureRing;
        private int _ringIndex;
        private Texture2D _readbackTex;
        private BlockingCollection<byte[]> _frameQueue;
        private ConcurrentBag<byte[]> _bufferPool;
        private Task _writerTask;
        private Process _ffmpegProc;

        private string _tempVideoPath;
        private string _finalOutputPath;
        private string _fallbackFramesDir;
        private string _audioFilePath;
        private float _audioStartSec;
        private bool _usingFfmpeg;
        private bool _savedCaptureFramerateApplied;
        private int _prevCaptureFramerate;

        public bool IsRecording { get; private set; }
        public bool IsFinalizing { get; private set; }
        public int RecordedFrames { get; private set; }
        public int Fps { get; private set; } = 60;
        public int Width { get; private set; } = 1280;
        public int Height { get; private set; } = 720;
        public string LastOutputPath { get; private set; }
        public string LastError { get; private set; }

        public float RecordedSeconds => Fps > 0 ? (float)RecordedFrames / Fps : 0f;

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

            RenderTexture rt = RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.ARGBHalf);
            RenderSourceToTarget(rt, pvPlayer, freeCamera, videoTexture);

            RenderTexture prev = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(width, height, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            tex.Apply();
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);

            byte[] png = tex.EncodeToPNG();
            Destroy(tex);
            File.WriteAllBytes(outPath, png);
            LastOutputPath = outPath;
            return outPath;
        }

        public bool StartRecording(
            string tag,
            string audioFilePath = null,
            float audioStartSec = 0f,
            int width = 1280,
            int height = 720,
            int fps = 60,
            string explicitOutPath = null,
            bool lockFramerate = true)
        {
            if (IsRecording || IsFinalizing)
            {
                return false;
            }

            LastError = null;
            Width = Mathf.Max(160, width & ~1);
            Height = Mathf.Max(90, height & ~1);
            Fps = Mathf.Clamp(fps, 15, 120);
            RecordedFrames = 0;
            _audioFilePath = audioFilePath;
            _audioStartSec = Mathf.Max(0f, audioStartSec);

            string outDir = !string.IsNullOrEmpty(explicitOutPath)
                ? Path.GetDirectoryName(explicitOutPath)
                : DefaultRecordingsDirectory();
            if (!string.IsNullOrEmpty(outDir))
            {
                Directory.CreateDirectory(outDir);
            }

            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            string safeTag = SanitizeFileStem(tag);
            _finalOutputPath = !string.IsNullOrEmpty(explicitOutPath)
                ? explicitOutPath
                : Path.Combine(outDir ?? ".", $"ProSek_{safeTag}_{stamp}.mp4");
            _tempVideoPath = _finalOutputPath + ".part.mp4";

            EnsureBuffers(Width, Height);
            _ringIndex = 0;
            _frameQueue = new BlockingCollection<byte[]>(48);
            _bufferPool = new ConcurrentBag<byte[]>();
            _usingFfmpeg = TryStartFfmpegPipe(Width, Height, Fps, _tempVideoPath, out _ffmpegProc);

            if (_usingFfmpeg)
            {
                Process proc = _ffmpegProc;
                BlockingCollection<byte[]> queue = _frameQueue;
                ConcurrentBag<byte[]> pool = _bufferPool;
                _writerTask = Task.Run(() =>
                {
                    try
                    {
                        Stream stdin = proc.StandardInput.BaseStream;
                        foreach (byte[] frame in queue.GetConsumingEnumerable())
                        {
                            stdin.Write(frame, 0, frame.Length);
                            if (pool != null && pool.Count < 48)
                            {
                                pool.Add(frame);
                            }
                        }
                        stdin.Flush();
                        stdin.Close();
                    }
                    catch (Exception e)
                    {
                        LastError = "ffmpeg write error: " + e.Message;
                    }
                });
            }
            else
            {
                _fallbackFramesDir = Path.Combine(outDir ?? ".", $"ProSek_{safeTag}_{stamp}_frames");
                Directory.CreateDirectory(_fallbackFramesDir);
                _finalOutputPath = _fallbackFramesDir;
                BlockingCollection<byte[]> queue = _frameQueue;
                ConcurrentBag<byte[]> pool = _bufferPool;
                int fw = Width;
                int fh = Height;
                string fdir = _fallbackFramesDir;
                _writerTask = Task.Run(() =>
                {
                    int idx = 0;
                    foreach (byte[] raw in queue.GetConsumingEnumerable())
                    {
                        idx++;
                        File.WriteAllBytes(Path.Combine(fdir, $"frame_{idx:00000}.rgb24"), raw);
                        if (pool != null && pool.Count < 48)
                        {
                            pool.Add(raw);
                        }
                    }
                });
            }

            if (lockFramerate)
            {
                _prevCaptureFramerate = Time.captureFramerate;
                Time.captureFramerate = Fps;
                _savedCaptureFramerateApplied = true;
            }
            else
            {
                _savedCaptureFramerateApplied = false;
            }

            IsRecording = true;
            return true;
        }

        public void SetLateAudioSource(string audioFilePath, float audioStartSec)
        {
            if (IsRecording && string.IsNullOrEmpty(_audioFilePath) && !string.IsNullOrEmpty(audioFilePath))
            {
                _audioFilePath = audioFilePath;
                _audioStartSec = Mathf.Max(0f, audioStartSec);
            }
        }

        private static byte[] RentBuffer(ConcurrentBag<byte[]> pool, int length)
        {
            if (pool != null && pool.TryTake(out byte[] buf) && buf != null && buf.Length == length)
            {
                return buf;
            }
            return new byte[length];
        }

        public void CaptureFrame(LivePvPlayer pvPlayer, Camera freeCamera, Texture videoTexture)
        {
            if (!IsRecording || _frameQueue == null || _frameQueue.IsAddingCompleted)
            {
                return;
            }

            EnsureBuffers(Width, Height);

            if (SystemInfo.supportsAsyncGPUReadback && _captureRing != null && _captureRing.Length > 0)
            {
                RenderTexture rt = _captureRing[_ringIndex % _captureRing.Length];
                _ringIndex++;
                RenderSourceToTarget(rt, pvPlayer, freeCamera, videoTexture);

                BlockingCollection<byte[]> queue = _frameQueue;
                ConcurrentBag<byte[]> pool = _bufferPool;
                RecordedFrames++;
                AsyncGPUReadback.Request(rt, 0, TextureFormat.RGBA32, req =>
                {
                    if (req.hasError || queue == null || queue.IsAddingCompleted)
                    {
                        return;
                    }
                    try
                    {
                        NativeArray<byte> data = req.GetData<byte>();
                        byte[] frameBytes = RentBuffer(pool, data.Length);
                        NativeArray<byte>.Copy(data, frameBytes, frameBytes.Length);
                        queue.Add(frameBytes);
                    }
                    catch (Exception)
                    {
                    }
                });
                return;
            }

            RenderSourceToTarget(_captureRt, pvPlayer, freeCamera, videoTexture);

            RenderTexture prev = RenderTexture.active;
            RenderTexture.active = _captureRt;
            _readbackTex.ReadPixels(new Rect(0, 0, Width, Height), 0, 0, false);
            RenderTexture.active = prev;

            NativeArray<byte> native = _readbackTex.GetRawTextureData<byte>();
            byte[] syncBytes = RentBuffer(_bufferPool, native.Length);
            NativeArray<byte>.Copy(native, syncBytes, syncBytes.Length);

            try
            {
                _frameQueue.Add(syncBytes);
                RecordedFrames++;
            }
            catch (Exception)
            {
            }
        }

        public string StopRecordingBlocking()
        {
            if (!IsRecording)
            {
                return LastOutputPath;
            }

            if (SystemInfo.supportsAsyncGPUReadback)
            {
                AsyncGPUReadback.WaitAllRequests();
            }

            IsRecording = false;
            IsFinalizing = true;
            RestoreFramerate();

            try
            {
                _frameQueue?.CompleteAdding();
                _writerTask?.Wait(30000);
                if (_usingFfmpeg && _ffmpegProc != null)
                {
                    if (!_ffmpegProc.WaitForExit(30000))
                    {
                        try { _ffmpegProc.Kill(); } catch (Exception) { }
                    }
                    _ffmpegProc.Dispose();
                    _ffmpegProc = null;

                    FinalizeMp4Mux(_tempVideoPath, _finalOutputPath, _audioFilePath, _audioStartSec, RecordedSeconds);
                }
                LastOutputPath = _finalOutputPath;
            }
            catch (Exception e)
            {
                LastError = e.Message;
                Debug.LogError($"[ProSek] recorder stop error: {e}");
            }
            finally
            {
                _frameQueue?.Dispose();
                _frameQueue = null;
                _bufferPool = null;
                _writerTask = null;
                IsFinalizing = false;
            }

            return LastOutputPath;
        }

        public void StopRecordingAsync(Action<string> onFinished = null)
        {
            if (!IsRecording)
            {
                onFinished?.Invoke(LastOutputPath);
                return;
            }

            if (SystemInfo.supportsAsyncGPUReadback)
            {
                AsyncGPUReadback.WaitAllRequests();
            }

            IsRecording = false;
            IsFinalizing = true;
            RestoreFramerate();

            BlockingCollection<byte[]> queue = _frameQueue;
            Task writer = _writerTask;
            Process proc = _ffmpegProc;
            bool usedFfmpeg = _usingFfmpeg;
            string tmpVideo = _tempVideoPath;
            string finalOut = _finalOutputPath;
            string audioFile = _audioFilePath;
            float audioStart = _audioStartSec;
            float durSec = RecordedSeconds;

            _frameQueue = null;
            _bufferPool = null;
            _writerTask = null;
            _ffmpegProc = null;

            Task.Run(() =>
            {
                try
                {
                    queue?.CompleteAdding();
                    writer?.Wait(30000);
                    if (usedFfmpeg && proc != null)
                    {
                        if (!proc.WaitForExit(30000))
                        {
                            try { proc.Kill(); } catch (Exception) { }
                        }
                        proc.Dispose();
                        FinalizeMp4Mux(tmpVideo, finalOut, audioFile, audioStart, durSec);
                    }
                    LastOutputPath = finalOut;
                }
                catch (Exception e)
                {
                    LastError = e.Message;
                }
                finally
                {
                    queue?.Dispose();
                    IsFinalizing = false;
                    onFinished?.Invoke(finalOut);
                }
            });
        }

        private static void FinalizeMp4Mux(
            string tempVideoPath,
            string finalOutputPath,
            string audioFilePath,
            float audioStartSec,
            float durationSec)
        {
            if (!File.Exists(tempVideoPath))
            {
                return;
            }

            bool hasAudio = !string.IsNullOrEmpty(audioFilePath) && File.Exists(audioFilePath) && durationSec > 0.08f;
            if (hasAudio)
            {
                CultureInfo inv = CultureInfo.InvariantCulture;
                string args = string.Format(
                    inv,
                    "-y -i \"{0}\" -ss {1:F3} -i \"{2}\" -t {3:F3} -map 0:v:0 -map 1:a:0 -c:v copy -c:a aac -b:a 192k -movflags +faststart \"{4}\"",
                    tempVideoPath,
                    Mathf.Max(0f, audioStartSec),
                    audioFilePath,
                    durationSec,
                    finalOutputPath);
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
                            mux.WaitForExit(30000);
                            Task.WaitAll(new Task[] { errTask }, 1000);
                            if (mux.ExitCode == 0 && File.Exists(finalOutputPath) && new FileInfo(finalOutputPath).Length > 512)
                            {
                                try { File.Delete(tempVideoPath); } catch (Exception) { }
                                return;
                            }
                        }
                    }
                }
                catch (Exception)
                {
                }
            }

            if (File.Exists(finalOutputPath))
            {
                try { File.Delete(finalOutputPath); } catch (Exception) { }
            }
            File.Move(tempVideoPath, finalOutputPath);
        }

        private static bool TryStartFfmpegPipe(int w, int h, int fps, string outVideoPath, out Process proc)
        {
            proc = null;
            if (Application.isMobilePlatform)
            {
                return false;
            }
            string args = string.Format(
                CultureInfo.InvariantCulture,
                "-y -f rawvideo -pix_fmt rgba -s {0}x{1} -r {2} -i - -vf vflip -c:v libx264 -preset superfast -crf 18 -pix_fmt yuv420p -movflags +faststart \"{3}\"",
                w, h, fps, outVideoPath);
            try
            {
                var psi = new ProcessStartInfo("ffmpeg", args)
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                };
                proc = Process.Start(psi);
                if (proc == null)
                {
                    return false;
                }
                // Consume stderr asynchronously so pipe buffer never blocks on long MV recordings
                _ = proc.StandardError.ReadToEndAsync();
                return true;
            }
            catch (Exception)
            {
                proc = null;
                return false;
            }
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
                pvPlayer.RenderFrameToTexture(target);
                return;
            }
            if (freeCamera != null)
            {
                RenderTexture prevTarget = freeCamera.targetTexture;
                bool prevEnabled = freeCamera.enabled;
                freeCamera.targetTexture = target;
                freeCamera.Render();
                freeCamera.targetTexture = prevTarget;
                freeCamera.enabled = prevEnabled;
            }
        }

        private void EnsureBuffers(int w, int h)
        {
            if (_captureRt != null && (_captureRt.width != w || _captureRt.height != h))
            {
                _captureRt.Release();
                Destroy(_captureRt);
                _captureRt = null;
            }
            if (_captureRt == null)
            {
                _captureRt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
                _captureRt.Create();
            }
            if (_captureRing != null && (_captureRing.Length == 0 || _captureRing[0] == null || _captureRing[0].width != w || _captureRing[0].height != h))
            {
                for (int i = 0; i < _captureRing.Length; i++)
                {
                    if (_captureRing[i] != null)
                    {
                        _captureRing[i].Release();
                        Destroy(_captureRing[i]);
                    }
                }
                _captureRing = null;
            }
            if (_captureRing == null)
            {
                _captureRing = new RenderTexture[3];
                for (int i = 0; i < _captureRing.Length; i++)
                {
                    _captureRing[i] = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
                    _captureRing[i].Create();
                }
            }
            if (_readbackTex != null && (_readbackTex.width != w || _readbackTex.height != h))
            {
                Destroy(_readbackTex);
                _readbackTex = null;
            }
            if (_readbackTex == null)
            {
                _readbackTex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            }
        }

        private void RestoreFramerate()
        {
            if (_savedCaptureFramerateApplied)
            {
                Time.captureFramerate = _prevCaptureFramerate;
                _savedCaptureFramerateApplied = false;
            }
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

        private void OnDestroy()
        {
            if (IsRecording)
            {
                StopRecordingBlocking();
            }
            RestoreFramerate();
            if (_captureRt != null)
            {
                _captureRt.Release();
                Destroy(_captureRt);
                _captureRt = null;
            }
            if (_captureRing != null)
            {
                for (int i = 0; i < _captureRing.Length; i++)
                {
                    if (_captureRing[i] != null)
                    {
                        _captureRing[i].Release();
                        Destroy(_captureRing[i]);
                    }
                }
                _captureRing = null;
            }
            if (_readbackTex != null)
            {
                Destroy(_readbackTex);
                _readbackTex = null;
            }
        }
    }
}
