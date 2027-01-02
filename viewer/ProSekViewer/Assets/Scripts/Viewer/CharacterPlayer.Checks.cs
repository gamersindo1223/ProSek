#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Timeline;
using Object = UnityEngine.Object;

namespace ProSek.Viewer
{
    public partial class CharacterPlayer
    {
        internal static void CheckActorMotion()
        {
            void Check(bool ok, string label)
            {
                if (!ok) throw new InvalidOperationException("Actor motion: " + label);
            }
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            var owner = new GameObject("synthetic motion check");
            var player = owner.AddComponent<CharacterPlayer>();
            var actor = new GameObject("test performer");
            var lens = new GameObject("test view").AddComponent<Camera>();
            var clips = new List<AnimationClip>();
            AnimationClip Clip(string name, string path, float scale, bool legacy = true)
            {
                var c = new AnimationClip { name = name, legacy = legacy };
                clips.Add(c);
                c.SetCurve(path, typeof(Transform), "localPosition.z", AnimationCurve.Linear(0, 0, 4, 4 * scale));
                return c;
            }
            try
            {
                var group = timeline.CreateTrack<GroupTrack>(null, "Character0");
                var nested = timeline.CreateTrack<GroupTrack>(group, "visibility");
                var activation = timeline.CreateTrack<ActivationTrack>(nested, "Activation");
                var window = activation.CreateDefaultClip();
                window.start = 10.6667;
                window.duration = 121.9667;
                var insert = timeline.CreateTrack<ActivationTrack>(null, "Character0_insert");
                insert.CreateDefaultClip().duration = 1;
                timeline.CreateTrack<ActivationTrack>(null, "not an actor");
                group.muted = true;
                var muted = ReadActivations(timeline);
                Check(muted.Count == 1 && muted.ContainsKey((true, 0)), "muted parent and separate insert binding");
                group.muted = false;
                var state = new ActorState { Root = actor, InitialActive = true, Activation = ReadActivations(timeline)[(false, 0)] };
                player._actors.Add(state);
                void At(float time, bool expected, bool end = false)
                {
                    player.SampleAnimation(time, end);
                    Check(actor.activeSelf == expected, $"active at {time}: expected {expected}");
                }
                At(10.5f, false); At(10.8f, true); At(10.5f, false);
                At(132.60f, true); At(132.70f, false); At((float)window.end, false);
                state.Activation.Post = ActivationTrack.PostPlaybackState.Active;
                At(135.6f, true, true); At(10.5f, false);
                state.Activation.Post = ActivationTrack.PostPlaybackState.Inactive;
                At(50f, false, true);
                state.Activation.Post = ActivationTrack.PostPlaybackState.Revert;
                At(135.6f, true, true);
                state.Activation.Post = ActivationTrack.PostPlaybackState.LeaveAsIs;
                At(135.6f, false, true);
                state.Overrides.Add(new OverrideWindow { End = 100, Position = Vector3.right });
                state.Overrides.Add(new OverrideWindow { Start = 40, End = 50, Hide = true });
                At(10.5f, false); At(35, true); At(45, false); At(35, true);
                Check(actor.transform.position == Vector3.right, "override rewind");
                At(45, false);
                player.RestoreActivations();
                Check(actor.activeSelf && actor.transform.position == Vector3.zero, "release activation");
                player._actors.Clear();

                var track = timeline.CreateTrack<AnimationTrack>(group, "Body");
                var timed = track.CreateClip(Clip("hold", "Body", 1, false));
                timed.start = 1; timed.duration = 1; timed.clipIn = 0.5; timed.timeScale = 2;
                var layer = ReadLayer(track);
                Check(layer.Active(0.5) == 0 && layer.Active(3) == 0 &&
                    layer.Clips[0].Local(0.5) == 0.5 && layer.Clips[0].Local(1.5) == 1.5 &&
                    layer.Clips[0].Local(3) == 2.5, "pre/post hold, trim and scale");

                var body = new GameObject("Body").transform;
                body.SetParent(actor.transform, false);
                var face = new GameObject("Face").transform;
                face.SetParent(actor.transform, false);
                var arm = new GameObject("Arm").transform;
                arm.SetParent(actor.transform, false);
                var wrist = new GameObject("Wrist").transform;
                wrist.SetParent(actor.transform, false);
                var parts = new List<MotionPart>
                {
                    Part(Clip("motion_4321_02", "Body", 1), null),
                    Part(Clip("face_4321_01", "Face", 9), null),
                    Part(Clip("Take", "Face", 2), "4321_02_face.anim"),
                    Part(Clip("motion_add_4321_02", "Arm", 1), null),
                    Part(Clip("position_4321_02", "", 3), null),
                    Part(Clip("transition_4321_02", "Wrist", 1), null),
                    Part(Clip("main_camera_4321", "mainCam", -2), null)
                };
                Check(Part(Clip("sub_camera_4321", "mainCam", 4), null) == null, "exclude sub camera");
                var set = MatchSets(parts).Single();
                Check(set.Parts.Count == 6 && set.Unresolved == "" && !set.Parts.Contains(parts[1]) &&
                    MatchSets(parts.Take(2).ToList()).Single().Unresolved.Contains("Face"), "file, role and slot matching");
                lens.enabled = false;
                lens.transform.position = Vector3.right;
                player._dancers.Add(actor);
                player._motionSets.Add(set);
                player._availableClips.Add(parts[0].Clip);
                player.SelectMotionSet(set);
                player.SetMotionCamera(lens);
                void Pose(float t)
                {
                    Check(Mathf.Approximately(body.localPosition.z, t) && Mathf.Approximately(face.localPosition.z, t * 2) &&
                        Mathf.Approximately(arm.localPosition.z, t) && Mathf.Approximately(wrist.localPosition.z, t) &&
                        Mathf.Approximately(actor.transform.position.z, t * 3) && Mathf.Approximately(lens.transform.position.z, -t * 2),
                        $"set clock at {t}");
                }
                player.SeekStandalone(2); Pose(2);
                player.SeekStandalone(1); Pose(1);
                player.AdvancePreview(3.5f); Pose(0.5f);
                player.SelectClip(0);
                Check(lens.transform.position == Vector3.right && face.localPosition.z == 0 && actor.transform.position.z == 0,
                    "release camera and companions on single clip");

                // Ties leave the channel free, regardless of bundle order. A manual choice
                // must rebuild all layers at the same paused time, not reset the take.
                var alternate = Part(Clip("face_4321_02", "Face", -3), "alternate.anim");
                alternate.Clip.SetCurve("Face", typeof(Transform), "localPosition.z", AnimationCurve.Linear(0, 0, 6, -18));
                var competing = parts.Append(alternate).ToList();
                var tied = MatchSets(competing).Single();
                competing.Reverse();
                var reverse = MatchSets(competing).Single();
                var faces = tied.Choices.Single(c => c.Role == MotionRole.Face);
                Check(tied.Ambiguous == "Face" && reverse.Ambiguous == "Face" && faces.Options.Length == 2 &&
                    !tied.Parts.Any(p => p.Role == MotionRole.Face) && !reverse.Parts.Any(p => p.Role == MotionRole.Face) &&
                    tied.Search.Contains("alternate.anim") && tied.Duration == 4f, "ambiguous face, wrong slot excluded, inactive duration");
                player._motionSets.Add(tied);
                player.SelectMotionSet(tied);
                player.SeekStandalone(1.5f);
                player.StandalonePlaying = false;
                player.SetMotionCamera(lens);
                Check(face.localPosition.z == 0, "unresolved face not sampled");
                int second = Array.FindIndex(faces.Options, o => o.Cuts[0] == alternate);
                Check(second >= 0, "alternative offered");
                player.SelectCompanion(tied, faces, second);
                Check(!player.StandalonePlaying && player.StandaloneTime == 1.5f && player.MotionDuration == 6f &&
                    Mathf.Approximately(face.localPosition.z, -4.5f) && Mathf.Approximately(lens.transform.position.z, -3f) &&
                    tied.Ambiguous == "", "explicit choice retains time, pause and active camera");
                player.SelectCompanion(tied, faces, 1 - second); Pose(1.5f);
                player.SelectCompanion(tied, faces, MotionChoice.Off);
                Check(face.localPosition.z == 0 && tied.Ambiguous == "" && player.MotionDuration == 4f, "explicit off releases face");
                player.SelectCompanion(tied, faces, MotionChoice.Auto);
                Check(tied.Ambiguous == "Face" && face.localPosition.z == 0, "auto restores unresolved choice");
                player.SelectCompanion(tied, tied.Choices.Single(c => c.Role == MotionRole.Camera), MotionChoice.Off);
                Check(!player.MotionCameraActive && lens.transform.position == Vector3.right, "disabling camera restores view");
                player.SelectClip(0);
                player.SelectCompanion(tied, faces, second);
                Check(player.CurrentMotionSet == null && faces.Selection == MotionChoice.Auto && actor.transform.position.z == 0 &&
                    Mathf.Approximately(body.localPosition.z, 1.5f), "deferred choice cannot replace Single");

                // The same slot can carry two incompatible rig variants and an insert.
                // Preserve a selected track's cuts, not every clip with the same take key.
                var small = timeline.CreateTrack<GroupTrack>(null, "Character2_Female");
                var large = timeline.CreateTrack<GroupTrack>(null, "Character2_Male");
                var extra = timeline.CreateTrack<GroupTrack>(null, "Character2_insert");
                var main = timeline.CreateTrack<AnimationTrack>(small, "Body");
                var expressions = timeline.CreateTrack<AnimationTrack>(small, "Face");
                var take = Part(parts[0].Clip, null, main);
                var cutClip = Clip("face_4321_02", "Face", 1, false);
                var cutA = expressions.CreateClip(cutClip);
                var cutB = expressions.CreateClip(cutClip);
                cutA.start = 0; cutA.duration = 1; cutB.start = 2; cutB.duration = 3;
                var paired = MatchSets(new List<MotionPart>
                {
                    take, Part(cutClip, null, expressions, cutB), Part(cutClip, null, expressions, cutA),
                    Part(cutClip, null, timeline.CreateTrack<AnimationTrack>(large, "Face")),
                    Part(cutClip, null, timeline.CreateTrack<AnimationTrack>(extra, "Face")),
                    Part(Clip("face_4321_02_male", "Face", 7), null),
                    Part(Clip("motion_add_4321_02_1", "Arm", 1), null), Part(Clip("motion_add_4321_02_2", "Wrist", 1), null)
                }).Single();
                Check(paired.Choices.Single(c => c.Role == MotionRole.Face).Options.Length == 1 &&
                    paired.Parts[1].Timing == cutA && paired.Parts[2].Timing == cutB && paired.Duration == 5f &&
                    paired.Parts.Count(p => p.Role == MotionRole.Additive) == 2, "variant, insert, ordered repeated cuts and numbered layers");
                var generic = Clip("Face", "Face", 1);
                var byTrack = Part(generic, null, timeline.CreateTrack<AnimationTrack>(null, "face_4321_02"));
                Check(MatchSets(new List<MotionPart> { parts[0], byTrack, Part(Clip("face_4321", "Face", 2), null) })
                    .Single().Parts[1] == byTrack, "specific track key beats shared take");
                Check(Part(cutClip, "motion_female.anim", timeline.CreateTrack<AnimationTrack>(large, "Face")) == null,
                    "conflicting file and actor rig variants cannot auto-bind");
                var unknown = MatchSets(new List<MotionPart> { parts[0], Part(cutClip, null, expressions), parts[3],
                    Part(Clip("motion_add_4321_02", "Wrist", 1), null) }).Single();
                Check(unknown.Parts.Count == 1 && unknown.Ambiguous.Contains("Additive") && unknown.Ambiguous.Contains("Face"),
                    "do not guess an unbound actor or stack competing loose layers");
            }
            finally
            {
                player._dancers.Clear();
                player.Clear();
                Object.DestroyImmediate(owner);
                Object.DestroyImmediate(actor);
                Object.DestroyImmediate(lens.gameObject);
                void DisposeTrack(TrackAsset track)
                {
                    foreach (var child in track.GetChildTracks().ToArray()) if (child) DisposeTrack(child);
                    foreach (var tc in track.GetClips()) if (tc.asset) Object.DestroyImmediate(tc.asset);
                    Object.DestroyImmediate(track);
                }
                foreach (var track in timeline.GetRootTracks().ToArray()) if (track) DisposeTrack(track);
                Object.DestroyImmediate(timeline);
                foreach (var c in clips) Object.DestroyImmediate(c);
            }
        }
    }
}
#endif
