#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using ProSek.Core;
using Sekai.Core.Live;
using UnityEngine;
using UnityEngine.Timeline;
using Object = UnityEngine.Object;
using static ProSek.Viewer.ViewerFeatureChecks;

namespace ProSek.Viewer
{
    public static class ViewerMetadataChecks
    {
        internal static void CheckSetups()
        {
            const string json = "{\"id\":42,\"stageId\":7,\"stageDecorationIds\":[0,6],\"additionalStageDecorationIds\":[9]," +
                "\"characters\":[{\"id\":31,\"isHeelOffset\":1,\"body\":\"01/0025\",\"musicItemIds\":[9]},{\"id\":2,\"isInsertCharacter\":true}]," +
                "\"cutinInfo\":{\"ChildIds\":[120000]},\"useSubCamera\":true,\"subCameraWidth\":1536,\"subCameraHeight\":765}";
            var asset = MvSetup.Parse(json, 42);
            var skip = MvSetup.Parse(json.Replace("\"id\":42", "\"id\":43,\"version\":2,\"skipBaseStageLoad\":true,\"subCameraResolution\":2"), 43);
            try
            {
                Require(MvSetup.Unique(new[] { skip, asset }, 42) == asset && !MvSetup.Unique(new[] { asset, asset }, 42) &&
                    !MvSetup.Unique(new[] { skip }, 42), "unique setup must match its song");
                Require(asset.characterInfos[0].isHeelOffset && asset.characterInfos[0].musicItemInfos[0].id == 9 &&
                    asset.cameraInfo.subCameraResolution == 1 && skip.cameraInfo.subCameraResolution == 2 &&
                    asset.cutinInfo.ChildIds.Single() == 120000, "legacy and current setup controls");
                var original = asset.cutinInfo;
                asset.cutinInfo.ParentId = 42;
                asset.cutinInfo.ChildIds = new[] { 120000, 120001 };
                Require(MvSetup.Unique(new[] { asset }, 42) == asset, "cut-in root may name its own group");
                foreach (var ids in new[] { null, Array.Empty<int>(), new[] { 42 }, new[] { 0 }, new[] { 120000, 120000 } })
                {
                    asset.cutinInfo.ChildIds = ids;
                    Require(!MvSetup.Valid(asset, 42), "invalid cut-in root children");
                }
                asset.cutinInfo = original;
                asset.cutinInfo.ChildIds = new[] { 120000, 120000 };
                Require(!MvSetup.Valid(asset, 42), "duplicate child slots without a root marker");
                asset.cutinInfo = original;
                asset.cutinInfo.ParentId = 100000000;
                Require(!MvSetup.Valid(asset, 42), "out-of-range parent");
                asset.cutinInfo = original;
                var song = new SongInfo { id = 42, hasMv = true, cameraCached = true, artist = "Testing", dancerCount = 4 };
                MvSetup.Apply(song, asset, path => path == PjskPaths.Stage(7));
                Require(song.mvCharacters.Single() == 31 && song.dancerCount == 1 && song.stageCached && !song.MvPlayable &&
                    song.missingExtras.Contains("0006") && song.missingExtras.Contains("0009"), "insert, missing actor timeline and optional decorations");
                song.characterCached = true;
                Require(song.MvPlayable && song.DefaultStageChoice == 7 && ViewerBootstrap.MatchesSong(song, "0042", 42) &&
                    ViewerBootstrap.MatchesSong(song, "test", 0), "search, readiness and stage");
                skip.cameraInfo.hasCameraDecoration = true;
                skip.stageInfo.penlightInfo.id = 7;
                MvSetup.Apply(song, skip, _ => false);
                Require(!song.MvPlayable && song.DefaultStageChoice == 0 && song.missingScenery.Contains("0009") &&
                    song.missingScenery.Contains("camera decoration") && song.missingExtras == "penlight", "scene vs optional penlight");
                MvSetup.Apply(song, skip, path => path != PjskPaths.Penlight(7));
                Require(song.MvPlayable && song.DefaultStageChoice == 0, "intentional empty base with supplied decorations");
                skip.stageInfo.stageDecorationInfos = skip.stageInfo.additionalStageDecorationInfos = null;
                skip.cameraInfo.hasCameraDecoration = false;
                MvSetup.Apply(song, skip, _ => false);
                Require(song.MvPlayable && song.DefaultStageChoice == 0, "intentional empty base without declarations");
                foreach (string bad in new[] { json.Replace("01/0025", "../part"), json.Replace("1536", "8500"),
                    json.Replace("\"id\":42", "\"id\":41"), "{}", "{", new string(' ', MvSetup.MaxBytes + 1) })
                {
                    try { var unexpected = MvSetup.Parse(bad, 42); MvSetup.Release(unexpected); }
                    catch (Exception e) when (e is InvalidDataException || e is ArgumentException) { continue; }
                    Require(false, "malformed setup accepted");
                }
            }
            finally { MvSetup.Release(asset); MvSetup.Release(skip); }
        }

        // Opt in with a TSV of trusted local bundle names and ordinary UnityFS paths. The
        // probe never calls PlayCamera, builds a cast, renders, or loads audio or prefabs.
        public static void Run()
        {
            string[] args = Environment.GetCommandLineArgs();
            string Arg(string key)
            {
                int i = Array.IndexOf(args, key);
                return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
            }
            string catalog = Arg("-viewer-catalog");
            if (!string.IsNullOrEmpty(catalog)) CheckCatalog(catalog);
            var rows = File.ReadAllLines(Arg("-viewer-metadata") ?? throw new ArgumentException("Missing -viewer-metadata"));
            var names = new HashSet<string>();
            int cameras = 0, characters = 0, setups = 0, failures = 0;
            foreach (string row in rows)
            {
                var pair = row.Split('\t');
                Require(pair.Length == 2 && names.Add(pair[0]), "unique TSV record");
                var match = Regex.Match(pair[0], @"^live_pv/(?:mv_data/([0-9]{4,8})|timeline/([0-9]{4,8})/(camera|character))$");
                Require(match.Success && Path.IsPathRooted(pair[1]), "expected metadata bundle path");
                int id = int.Parse(match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value);
                using (var reader = new BinaryReader(File.OpenRead(pair[1])))
                    Require(new string(reader.ReadChars(7)) == "UnityFS", "not a UnityFS file");
                AssetBundle bundle = null;
                try
                {
                    bundle = AssetBundle.LoadFromFile(pair[1]);
                    Require(bundle && bundle.name == pair[0], "bundle identity " + pair[0]);
                    if (match.Groups[1].Success)
                    {
                        var setup = MvSetup.Unique(bundle.LoadAllAssets<Sekai.Core.MusicVideoData>(), id);
                        Require(setup, "invalid native setup " + id);
                        if (id == 60) Require(setup.cutinInfo.ChildIds.Contains(100600), "0060 declared child");
                        if (id == 662) Require(setup.cameraInfo.subCameraResolution == 1 && setup.cameraInfo.subCameraCustomWidth == 1536 &&
                            setup.cameraInfo.subCameraCustomHeight == 765 && setup.characterInfos.Length == 11, "0662 setup");
                        Debug.Log($"[ProSek metadata] setup {id:0000} stage={setup.stageInfo.id}, actors={setup.characterInfos.Length}, children={string.Join(",", setup.cutinInfo.ChildIds ?? Array.Empty<int>())}");
                        setups++;
                        continue;
                    }
                    var timeline = LivePvPlayer.LoadMainTimeline(bundle);
                    Require(timeline && timeline.name != "sample", "main timeline " + pair[0]);
                    if (match.Groups[3].Value == "camera")
                    {
                        LivePvPlayer.CheckCameraMetadata(id, timeline, bundle.LoadAllAssets<AnimationClip>());
                        MonitorFeedRig.CheckMetadata(id, bundle);
                        cameras++;
                    }
                    else
                    {
                        CharacterPlayer.CheckActorMetadata(id, timeline);
                        characters++;
                    }
                }
                catch (Exception ex) { failures++; Debug.LogError("[ProSek metadata] " + pair[0] + ": " + ex); }
                finally { if (bundle) bundle.Unload(true); }
            }
            Require(failures == 0 && names.Count > 0, $"{failures} metadata failures for {names.Count} files");
            Debug.Log($"[ProSek metadata] PASS cameras={cameras}, characters={characters}, setups={setups}");
        }

        static void CheckCatalog(string file)
        {
            var master = PjskMaster.Load(file);
            var store = new PjskStore();
            master.RefreshCacheFlags(store);
            var loader = new PjskBundleLoader(store);
            try
            {
                loader.IndexSetups(master);
                var ready = master.Songs.Where(s => s.MvPlayable).ToArray();
                int records = master.Data.setupRecords?.Length ?? 0;
                foreach (var r in master.Data.setupRecords ?? Array.Empty<MvSetupRecord>()) MvSetup.Release(MvSetup.Parse(r.json, r.id));
                Debug.Log($"[ProSek metadata] catalog: {records} records, 3D={master.Songs.Count(s => s.hasMv)}, ready={ready.Length}, setup={ready.Count(s => s.setupVerified)}, fallback={ready.Count(s => !s.HasSetup)}, missing optional={ready.Count(s => !string.IsNullOrEmpty(s.missingExtras))}");
                if (records == 0) return;
                var specific = master.Song(662);
                if (specific?.setupVerified == true) Require(specific.dancerCount == 5 && specific.mvCharacters[3] == 31, "unit identity and insert separation");
            }
            finally { loader.ClearSetups(); }
        }
    }

    public partial class LivePvPlayer
    {
        internal static void CheckDecorationSlots()
        {
            var root = new GameObject("Stage slot check");
            var player = root.AddComponent<LivePvPlayer>();
            try
            {
                var deco = new GameObject("StageDecoration1");
                deco.transform.SetParent(root.transform);
                player._stageDecorations.Add(deco);
                Require(!player.ResolveStageTrackTarget("StageDecoration0") && !player.ResolveStageTrackTarget("StageDecorationX") &&
                    player.ResolveStageTrackTarget("StageDecoration1") == deco && player.ResolveStageTrackTarget("StageDecoration[1]") == deco, "missing decoration slot must stay missing");
            }
            finally { player._stageDecorations.Clear(); Object.DestroyImmediate(root); }
        }

        internal static void CheckCameraMetadata(int id, TimelineAsset timeline, AnimationClip[] clips)
        {
            var root = new GameObject("Metadata probe") { hideFlags = HideFlags.HideAndDontSave };
            var p = root.AddComponent<LivePvPlayer>();
            try
            {
                p.BindDirector(timeline, clips, id);
                Require(p._director.Clips[0].Timing != null, $"{id:0000} fell back to raw camera");
                if (new[] { 2, 10, 19, 26, 110 }.Contains(id))
                    Require(p._cameraAdjustClip && CameraKey(p._cameraAdjustClip.name) == $"cameraabjustment{id:0000}", "alias " + id);
                if (id == 1) Require(Math.Abs(p.CameraDuration - 135.6) < .001 && Math.Abs(p._director.Clips[0].Local(6)) < .001 &&
                    Math.Abs(p._adjustment.Clips[0].Local(6) - .266667) < .001, "0001 local mapping");
                if (id == 3 || id == 41) Require(Math.Abs(p.CameraDuration - (id == 3 ? 123.3 : 172.56667)) < .002, "authored duration " + id);
                if (id == 662) Require(p._cameraAdjustClip && !p._cameraAdjustClip.name.ToLowerInvariant().Contains("sub"), "main vs sub adjustment");
                if (id == 729)
                {
                    Require(p._lensClips.Count == 1, "0729 lens count");
                    p._camera = root.AddComponent<Camera>();
                    p._camera.enabled = false;
                    var changed = new HashSet<string>();
                    float minNear = float.MaxValue, maxNear = 0;
                    for (int frame = 0; frame < p.CameraDuration * 60; frame++)
                    {
                        p._camera.nearClipPlane = .321f; p._camera.farClipPlane = 975f; p._camera.fieldOfView = 61;
                        p.SampleLens(frame / 60f);
                        minNear = Mathf.Min(minNear, p._camera.nearClipPlane);
                        maxNear = Mathf.Max(maxNear, p._camera.nearClipPlane);
                        if (!Mathf.Approximately(p._camera.nearClipPlane, .321f)) changed.Add("near");
                        if (!Mathf.Approximately(p._camera.farClipPlane, 975f)) changed.Add("far");
                        if (!Mathf.Approximately(p._camera.fieldOfView, 61)) changed.Add("fov");
                    }
                    Debug.Log($"[ProSek metadata] lens 0729 observed: {string.Join(",", changed)}, near={minNear:F3}..{maxNear:F3}");
                    Require(Math.Abs(minNear - .01f) < .001f && Mathf.Abs(maxNear - .1f) < .001f, "0729 near range");
                    Require(changed.SetEquals(new[] { "near" }), "0729 auxiliary lens near-plane binding");
                    p._camera = null;
                }
                Debug.Log($"[ProSek metadata] {id:0000} {p.DirectorSummary.Replace('\n', ' ')}");
            }
            finally { p.ClearDirector(); Object.DestroyImmediate(root); }
        }
    }

    public partial class CharacterPlayer
    {
        internal static void CheckActorMetadata(int id, TimelineAsset timeline)
        {
            var activations = ReadActivations(timeline);
            if (id == 1)
            {
                Require(activations.TryGetValue((false, 0), out var first) && !first.Visible(10.66f, false, true) &&
                    first.Visible(10.67f, false, true) && first.Visible(132.63f, false, true) && !first.Visible(132.64f, false, true), "0001 activation edges");
            }
            if (id != 662) return;
            var all = timeline.GetOutputTracks().Where(t => t && !t.mutedInHierarchy).SelectMany(t => t.GetClips()).ToList();
            var camera = all.Where(c => c.asset is CharacterDrawCameraSelectClip).ToList();
            var reflection = all.Where(c => c.asset is CharacterReflectionOffClip).ToList();
            int MainOnly(double t) => camera.Count(c => t >= c.start && t < c.end &&
                ((CharacterDrawCameraSelectClip)c.asset).DisplayCameraLayerKind == DisplayCameraLayerKinds.MainCameraOnly);
            int Excluded(double t) => reflection.Count(c => t >= c.start && t < c.end);
            Debug.Log($"[ProSek metadata] 0662 camera={camera.Count} reflection={reflection.Count} main={MainOnly(35)}/{MainOnly(80)} excluded={Excluded(85.60)}/{Excluded(85.65)}");
            Require(camera.Count == 55 && reflection.Count == 15 && MainOnly(35) == 6 && MainOnly(80) == 6 && MainOnly(85.60) == 0 &&
                Excluded(85.60) == 5 && Excluded(85.65) == 0, "0662 route and reflection boundaries");
            CheckRoutingWindows(timeline);
            Debug.Log("[ProSek metadata] 0662 named actor routes verified on 11 neutral slots, including release and reverse seeks");
        }
    }
}
#endif
