using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using ProSek.Core;
using UnityEngine;

namespace ProSek.Viewer
{
    // Separate from the zero-bundle wardrobe check. Batch only, local data only. Use
    // the normal selection and scene loading paths without saved overrides or jackets.
    public partial class ViewerBootstrap
    {
        sealed class BlockedMvException : Exception
        {
            internal BlockedMvException(string message) : base(message) { }
        }

        IEnumerator CheckLocalMvs(string[] args)
        {
            string failure = null;
            string blocked = null;
            static bool KnownImportedAssetNoise(string message)
            {
                return message.Contains("Desired shader compiler platform") ||
                    message.Contains("is not supported on this GPU") ||
                    message.Contains("The referenced script") ||
                    message.Contains("ShaderProperty") ||
                    message.Contains("Shader compiler platform");
            }
            void Watch(string message, string stack, LogType kind)
            {
                // The official game bundles carry mobile-only shader variants and
                // serialized scripts that are intentionally remapped by the viewer.
                // Unity reports those while importing a scene; they are not a failed
                // ProSek check unless they prevent the explicit path below from running.
                if ((kind == LogType.Exception || kind == LogType.Error || kind == LogType.Assert) &&
                    !KnownImportedAssetNoise(message) && !message.StartsWith("ERROR: Shader ", StringComparison.Ordinal))
                    failure ??= message;
            }
            Application.logMessageReceived += Watch;
            try
            {
                using var probe = ExerciseLocalMvs(args);
                while (failure == null)
                {
                    try { if (!probe.MoveNext()) break; }
                    catch (BlockedMvException e) { blocked = e.Message; break; }
                    catch (Exception e) { failure = e.ToString(); break; }
                    yield return probe.Current;
                }
            }
            finally
            {
                Application.logMessageReceived -= Watch;
                if (_audio) _audio.Unload();
                _loader?.UnloadAll(false);
            }
            if (blocked != null) Debug.LogWarning("[ProSek MV] BLOCKED " + blocked);
            else if (failure == null) Debug.Log("[ProSek MV] PASS");
            else Debug.LogError("[ProSek MV] FAIL " + failure);
            Application.Quit(blocked != null ? 2 : failure == null ? 0 : 1);
        }

        IEnumerator<object> ExerciseLocalMvs(string[] args)
        {
            int render = Array.IndexOf(args, "--check-mv");
            int setups = Array.IndexOf(args, "--check-native-setups");
            if (render >= 0 && setups >= 0 || Array.IndexOf(args, "--viewer-check") >= 0)
                throw new ArgumentException("Use one check per run");
            _master = PjskMaster.Load();
            _store = new PjskStore();
            _master.RefreshCacheFlags(_store);
            _loader = new PjskBundleLoader(_store);
            _loader.IndexSetups(_master);
            _player = gameObject.AddComponent<LivePvPlayer>();
            _player.Initialize(_loader);
            _cast.InitializeFormation(_master, _loader);
            BuildStageBrowserItems();
            if (setups >= 0)
            {
                string selection = setups + 1 < args.Length && !args[setups + 1].StartsWith("-") ? args[setups + 1] : null;
                CheckSetupSelection(selection);
                yield break;
            }
            if (render + 1 >= args.Length || !int.TryParse(args[render + 1], out int id) || id <= 0)
                throw new ArgumentException("Provide a positive song ID for --check-mv");
            var song = _master.Songs.SingleOrDefault(s => s != null && s.id == id && s.hasMv);
            if (song == null)
            {
                var parents = _master.Songs.Where(s => s != null && s.hasMv && s.HasSetup &&
                    _store.Exists(PjskPaths.Timeline(s.id, "cutin")) && _player.BranchesFor(s.id).Contains(id));
                var parent = parents.SingleOrDefault();
                throw new BlockedMvException(parent == null ? $"{id:0000}: no 3D catalog row" :
                    $"{id:0000}: declared cut-in of {parent.id:0000}; inspect the parent's cut-in track");
            }
            SelectSong(song, true);
            var tracks = _loader.FindCachedBundlesWithPrefix(PjskPaths.Timeline(id, ""));
            Debug.Log($"[ProSek MV] {id:0000} {song.title} / {song.artist}: {DescribeSetup(song)}; " +
                $"timelines={tracks.Count}; cast={string.Join(",", song.mvCharacters ?? Array.Empty<int>())}; " +
                $"vocals={song.vocals?.Length ?? 0}; missing={song.missingExtras}; issue={song.setupIssue}");
            if (song.NeedsSetup) throw new BlockedMvException($"{id:0000}: missing local {song.mvDataBundle}; catalog metadata only");
            if (!string.IsNullOrEmpty(song.missingScenery))
                throw new BlockedMvException($"{id:0000} requires unavailable local {song.missingScenery}; no substitute was used");
            if (!song.MvPlayable || _selectedStageOverrideId != song.DefaultStageChoice)
                throw new InvalidDataException("Missing required stage or timeline");
            SetUpScene();
            if (!LoadVisuals()) throw new InvalidOperationException(_status);
            _player.Pause();
            yield return null;
            int main = _dancers.ActiveActorKeys.Count(k => !k.isInsert && _dancers.GetActorRoot(false, k.slot));
            int inserts = _dancers.ActiveActorKeys.Count(k => k.isInsert && _dancers.GetActorRoot(true, k.slot));
            Debug.Log($"[ProSek MV] principals={main}/{song.dancerCount} inserts={inserts} stage={_player.StageRoot.name} decorations={_player.StageDecorations.Count(x => x)} cues={_player.TimedCueCount} penlights={_player.PenlightClipCount} feeds={_player.FeedCount}");
            if (song.setupVerified && song.skipBaseStage &&
                (_player.StageDecorations.Count(x => x) != song.stageDecorationIds.Count(n => n > 0) ||
                 _loader.LoadMvData(id).cameraInfo.hasCameraDecoration && !_player.HasCameraDecoration))
                throw new InvalidDataException("Declared scene files did not instantiate");
            foreach (var child in _player.BranchesFor(id))
                Debug.Log($"[ProSek MV] child={child} windows={_player.InsertWindows(child)}");
            int audioArg = Array.IndexOf(args, "--mv-audio");
            if (audioArg >= 0)
            {
                if (audioArg + 1 >= args.Length) throw new ArgumentException("Missing audio file");
                // User-specified, already playable WAV/Ogg only. Never fetch or decode a bundle.
                string file = ListeningFiles.Audio(args[audioArg + 1]);
                var key = Path.GetFileNameWithoutExtension(file);
                if (song.vocals == null || !song.vocals.Any(v => v?.assetbundleName == key))
                    throw new InvalidDataException("Local vocal filename must match the selected song");
                _audio = gameObject.AddComponent<PjskAudio>();
                _audio.Muted = true;
                yield return _audio.LoadListeningFile(key, file, false, 0);
                if (!_audio.IsReady) throw new IOException(_audio.LastError ?? "Cannot load local vocal");
                _player.AddSink(_audio);
                // Unity reports zero for a freshly bound source until its first playback.
                // Prime muted and pause once before measuring the real cursor, including reverse seeks.
                _player.Play();
                yield return null;
                _player.Pause();
            }
            int times = Array.IndexOf(args, "--mv-times");
            float[] samples = times < 0 ? new[] { 10f, 16f, 24f, 16f } :
                args[times + 1].Split(',').Select(s => float.Parse(s, CultureInfo.InvariantCulture)).ToArray();
            if (samples.Length < 2 || samples.Length > 64 || samples.Any(t => !float.IsFinite(t) || t < 0 ||
                t >= _player.CameraDuration || _audio && t >= _audio.Length - .05f)) throw new ArgumentException("Sample outside performance");
            using (var frames = CheckRenderedSamples(samples))
                while (frames.MoveNext()) yield return frames.Current;
            if (main != song.dancerCount || main == 0) throw new InvalidDataException("Incomplete principal actor binding");
            if (_audio)
            {
                _player.Play();
                float at = (float)_player.CameraTime;
                for (int i = 0; i < 240 && _player.CameraTime < at + .5; ++i) yield return null;
                float drift = Mathf.Abs(_audio.Time - (float)_player.CameraTime);
                Debug.Log($"[ProSek MV] local vocal running={_audio.IsPlaying} drift={drift:F5}s");
                if (!_audio.IsPlaying || _player.CameraTime < at + .5 || !float.IsFinite(drift) || drift > _audio.DriftTolerance)
                    throw new InvalidOperationException("Local vocal clock failed to track playhead");
                _player.Pause();
            }
            AbortVisualLoad();
        }

        void CheckSetupSelection(string selection)
        {
            var songs = _master.Songs.Where(s => s != null && s.hasMv).ToArray();
            var ids = selection == null ? songs.Where(s => s.mvDataCached).Select(s => s.id).OrderBy(i => i).ToArray() :
                selection.Split(',').Select(s => int.Parse(s, NumberStyles.None, CultureInfo.InvariantCulture)).ToArray();
            if (ids.Length == 0 || ids.Any(i => i <= 0) || ids.Length != ids.Distinct().Count())
                throw new InvalidDataException("Expected distinct native song IDs");
            int passed = 0;
            foreach (int id in ids)
            {
                try
                {
                    var song = songs.Single(s => s.id == id);
                    SelectSong(song, true);
                    if (!song.setupChecked || !song.setupVerified || song.setupJson || !song.mvDataCached)
                        throw new InvalidDataException(song.setupIssue ?? "No verified native setup");
                    var setup = _loader.LoadMvData(id);
                    if (!MvSetup.Valid(setup, id) || !song.cameraCached || !song.characterCached || !song.stageCached || song.dancerCount == 0 ||
                        !song.mvCharacters.SequenceEqual(setup.characterInfos.Where(c => !c.isInsertCharacter).Select(c => c.id)) ||
                        _selectedStageOverrideId != song.DefaultStageChoice || _selected != song)
                        throw new InvalidDataException("Setup, cast, camera, character or stage mismatch");
                    if (_loader.GetDirectDependencies(PjskPaths.MvData(id)).Any(dep => !_store.Exists(dep)))
                        throw new InvalidDataException("Missing setup dependency");
                    Debug.Log($"[ProSek MV] setup {id:0000} PASS stage={song.DefaultStageChoice:0000} authored={song.stageId:0000} skip={song.skipBaseStage} actors={song.dancerCount} children={setup.cutinInfo.ChildIds?.Length ?? 0} ready={song.MvPlayable} scenery={song.missingScenery} missing={song.missingExtras}");
                    passed++;
                }
                catch (Exception e) { Debug.LogWarning($"[ProSek MV] setup {id:0000} FAIL {e.Message}"); }
            }
            Debug.Log($"[ProSek MV] selected={ids.Length} native={passed} ready={songs.Count(s => s.MvPlayable)} fallback={songs.Count(s => s.MvPlayable && !s.HasSetup)} missingSetup={songs.Count(s => s.NeedsSetup)} missingScenery={songs.Count(s => !string.IsNullOrEmpty(s.missingScenery))} unchecked={songs.Count(s => !s.setupChecked)} optional={songs.Count(s => !string.IsNullOrEmpty(s.missingExtras))}");
            if (passed != ids.Length) throw new InvalidDataException("Native selection failures");
        }

        // No stills, recordings or model exports. Keep only numeric frame statistics in the log.
        IEnumerator<object> CheckRenderedSamples(float[] times)
        {
            const int w = 640, h = 360;
            var target = RenderTexture.GetTemporary(w, h, 24, RenderTextureFormat.ARGB32);
            var previous = RenderTexture.active;
            var frame = new Texture2D(w, h, TextureFormat.RGBA32, false);
            var views = new Dictionary<float, (Vector3 position, Quaternion rotation, float fov)>();
            float maxSigma = 0;
            try
            {
                foreach (float time in times)
                {
                    _player.Seek(time);
                    if (_audio) yield return null;
                    var cam = _player.ActiveCamera;
                    if (!cam || Math.Abs(_player.CameraTime - time) > .001 || _player.IsPlaying ||
                        !float.IsFinite(cam.fieldOfView) || !float.IsFinite(cam.transform.position.sqrMagnitude))
                        throw new InvalidOperationException("Invalid camera or seek");
                    if (_audio && (_audio.IsPlaying || !float.IsFinite(_audio.Time) || Mathf.Abs(_audio.Time - time) > .002f))
                        throw new InvalidOperationException($"Paused local vocal cursor {_audio.Time:F5} != {time:F5}");
                    var t = cam.transform;
                    if (views.TryGetValue(time, out var before) && (Vector3.Distance(t.position, before.position) > .001f ||
                        Quaternion.Angle(t.rotation, before.rotation) > .1f || Mathf.Abs(cam.fieldOfView - before.fov) > .01f))
                        throw new InvalidOperationException("Camera changed on repeat seek at " + time);
                    views[time] = (t.position, t.rotation, cam.fieldOfView);
                    _player.RenderFrameToTexture(target);
                    RenderTexture.active = target;
                    frame.ReadPixels(new Rect(0, 0, w, h), 0, 0, false);
                    RenderTexture.active = previous;
                    var pixels = frame.GetRawTextureData<Color32>();
                    double sum = 0, squared = 0, center = 0;
                    int pink = 0;
                    for (int i = 0; i < pixels.Length; i++)
                    {
                        var c = pixels[i];
                        double l = (77 * c.r + 150 * c.g + 29 * c.b) / 256d;
                        sum += l; squared += l * l;
                        int x = i % w, y = i / w;
                        if (x >= w / 4 && x < 3 * w / 4 && y >= h / 4 && y < 3 * h / 4) center += l;
                        if (c.r > 249 && c.g < 6 && c.b > 249) pink++;
                    }
                    center *= 4d / pixels.Length;
                    double mean = sum / pixels.Length;
                    float sigma = (float)Math.Sqrt(Math.Max(0, squared / pixels.Length - mean * mean));
                    maxSigma = Mathf.Max(maxSigma, sigma);
                    string clock = _audio ? _audio.Time.ToString("F5", CultureInfo.InvariantCulture) : "not-run";
                    Debug.Log($"[ProSek MV] frame={time:F5} pos={t.position:F3} rot={t.eulerAngles:F2} fov={cam.fieldOfView:F2} luma={mean:F2} sigma={sigma:F2} pink={pink} audio={clock} center={center:F2}");
                }
                if (maxSigma < 2f) throw new InvalidDataException("Every sampled frame is flat");
            }
            finally { RenderTexture.active = previous; RenderTexture.ReleaseTemporary(target); Destroy(frame); }
        }
    }
}
