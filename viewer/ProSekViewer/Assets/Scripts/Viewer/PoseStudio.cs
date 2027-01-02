using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProSek.Viewer
{
    /// <summary>
    /// Per-player, post-retarget pose layer. BeforeSample releases owned channels before
    /// evaluating *any* graph. Apply runs after the native and imported actors are sampled.
    /// Draw only changes the edit data; it never evaluates an animator from OnGUI.
    /// </summary>
    internal sealed partial class PoseStudio
    {
        readonly List<Layer> _layers = new();
        CharacterPlayer _owner;

        public void BeforeSample()
        {
            foreach (var layer in _layers) layer.Release();
        }

        public bool Apply()
        {
            bool changed = false;
            for (int i = _layers.Count - 1; i >= 0; --i)
            {
                var layer = _layers[i];
                if (!layer.Alive || (!ReferenceEquals(_owner, null) && !InCast(layer.Actor)))
                {
                    if (layer == _dragLayer) EndDrag(false);
                    layer.Release();
                    _layers.RemoveAt(i);
                    changed = true;
                    continue;
                }
                layer.TrackCamera(_viewCamera);
                changed |= layer.Dirty;
                layer.Apply();
            }
            return changed;
        }

        bool InCast(Transform actor)
        {
            if (!_owner) return false;
            var cast = _owner.Dancers;
            for (int i = 0; i < cast.Count; i++)
                if (cast[i] && cast[i].transform == actor) return true;
            return false;
        }

        public void Clear()
        {
            EndDrag(false);
            _viewCamera = null;
            _pendingFile = null;
            _overlay = false;
            BeforeSample();
            _layers.Clear();
            _owner = null;
            _actorIndex = 0;
            _files = null;
            _confirmDelete = _confirmSave = _notice = null;
            _filePage = 0;
        }

        // A wardrobe change rebuilds the entire cast. Carry edits only across the same
        // character + slot (including insert identity) and the same imported pick, if any.
        // Validate against the replacement rig exactly as for a saved pose.
        internal int Reload(CharacterPlayer owner, Func<int> rebuild)
        {
            EndDrag(false);
            var camera = _viewCamera;
            bool overlay = _overlay;
            var edits = new Dictionary<(string actor, ModelCast.Pick model), (Pose pose, bool enabled)>();
            foreach (var layer in _layers)
            {
                if (!layer.Alive || layer.Data.Count == 0) continue;
                var driver = layer.Rig != layer.Actor ? layer.Rig.GetComponent<ImportedDancer>() : null;
                edits[(layer.Actor.name, driver ? driver.Source : null)] = (layer.Data.Copy(), layer.Enabled);
            }
            string selected = _actorIndex < owner.Dancers.Count && owner.Dancers[_actorIndex]
                ? owner.Dancers[_actorIndex].name : null;
            int count = rebuild(); // LoadDancers releases all previous Unity object references.
            _owner = owner;
            _viewCamera = camera;
            _overlay = overlay;
            for (int i = 0; i < owner.Dancers.Count; ++i)
            {
                GameObject actor = owner.Dancers[i];
                if (!actor) continue;
                if (actor.name == selected) _actorIndex = i;
                if (edits.Count == 0) continue;
                var driver = ActiveImport(actor.transform);
                if (!edits.TryGetValue((actor.name, driver ? driver.Source : null), out var prior)) continue;
                var layer = ForActor(actor.transform);
                int lost = Rebind(prior.pose, layer);
                layer.Enabled = prior.enabled;
                layer.Dirty = true;
                if (lost > 0)
                {
                    _notice = $"Wardrobe: skipped {lost} incompatible edits.";
                    Debug.LogWarning("[ProSek] " + _notice + " " + actor.name);
                }
            }
            Apply();
            return count;
        }

        static ImportedDancer ActiveImport(Transform actor)
        {
            var driver = actor.GetComponentInChildren<ImportedDancer>(true);
            return driver && driver.enabled && driver.gameObject.activeSelf ? driver : null;
        }

        // Keep selection independent of slot order. Don't scan the whole cast on each GUI event.
        Layer ForActor(Transform actor)
        {
            foreach (var existing in _layers)
                if (existing.Actor == actor && existing.Alive) return existing;

            var driver = ActiveImport(actor);
            var rig = driver ? driver.transform : actor;
            var layer = new Layer(actor, rig);
            _layers.Add(layer);
            return layer;
        }

        // Persist only rig-relative edits and intentional lock anchors, never full
        // animation samples, object IDs, live animation weights or asset paths.
        [Serializable]
        struct JointEdit
        {
            public string bone;
            public Vector3 move, turn, scaleDelta; // multiplicative factor minus one; zero preserves mirrored rigs
            public bool Empty => move.Equals(Vector3.zero) && turn.Equals(Vector3.zero) && scaleDelta.Equals(Vector3.zero);
        }

        [Serializable]
        struct Morph
        {
            public string shape;
            public float value; // fraction of this mesh's authored frame weight
            public bool preset;
        }

        [Serializable]
        struct Pin
        {
            public string start, middle, end;
            public Vector3 origin, offset, pole; // in dancer space, not in the animated joint frame
            public float swivel, weight;
        }

        [Serializable]
        sealed class Pose
        {
            public int version = 2;
            public Acting acting;
            public List<JointEdit> joints = new();
            public List<Morph> morphs = new();
            public List<Pin> pins = new();
            public int Count => joints.Count + morphs.Count + pins.Count + acting.Count;

            public Pose Copy() => new Pose
            {
                acting = acting,
                joints = new List<JointEdit>(joints),
                morphs = new List<Morph>(morphs),
                pins = new List<Pin>(pins)
            };

            public int JointIndex(string key)
            {
                for (int i = 0; i < joints.Count; i++) if (joints[i].bone == key) return i;
                return -1;
            }

            public int MorphIndex(string key)
            {
                for (int i = 0; i < morphs.Count; i++) if (morphs[i].shape == key) return i;
                return -1;
            }

            public int PinIndex(string key)
            {
                for (int i = 0; i < pins.Count; i++) if (pins[i].end == key) return i;
                return -1;
            }
        }

        sealed partial class Layer
        {
            public readonly Transform Actor, Rig;
            public bool Alive => Actor && Rig && (Actor == Rig || Rig.IsChildOf(Actor));
            public Pose Data = new();
            public readonly List<Pose> Undo = new(), Redo = new();
            public bool Enabled = true;
            public bool Dirty = true;
            public int DragControl;
            public int Skipped;
            readonly List<Bone> _writtenBones = new();
            readonly List<Shape> _writtenShapes = new();

            public Layer(Transform actor, Transform rig)
            {
                Actor = actor;
                Rig = rig;
                Discover();
            }

            public void Checkpoint(int drag = 0)
            {
                Dirty = true;
                if (drag != 0 && drag == DragControl) return;
                DragControl = drag;
                Remember(Data.Copy());
            }

            public void Remember(Pose previous)
            {
                if (Undo.Count == 32) Undo.RemoveAt(0);
                Undo.Add(previous);
                Redo.Clear();
            }

            public void StepBack() => Step(Undo, Redo);
            public void StepForward() => Step(Redo, Undo);

            void Step(List<Pose> from, List<Pose> to)
            {
                if (from.Count == 0) return;
                to.Add(Data);
                Data = from[from.Count - 1];
                from.RemoveAt(from.Count - 1);
                DragControl = 0;
                Dirty = true;
            }

            // The same rotation may be touched by both FK and IK. Capture once, before
            // either writes it, and read back the final native value after both passes.
            void Capture(Bone bone, bool move, bool turn, bool scale = false)
            {
                if (!bone.Moved && !bone.Turned && !bone.Scaled) _writtenBones.Add(bone);
                if (scale && !bone.Scaled)
                {
                    bone.BaseScale = bone.Node.localScale;
                    bone.Scaled = true;
                }
                if (move && !bone.Moved)
                {
                    bone.BasePosition = bone.Node.localPosition;
                    bone.Moved = true;
                }
                if (turn && !bone.Turned)
                {
                    bone.BaseRotation = bone.Node.localRotation;
                    bone.Turned = true;
                }
            }

            public void Release()
            {
                // Never subtract offsets or go through Euler angles. A later writer may
                // already have replaced a channel. Leave its values alone.
                foreach (var b in _writtenBones)
                {
                    if (b.Bound)
                    {
                        if (b.Moved)
                        {
                            var p = b.Node.localPosition;
                            for (int axis = 0; axis < 3; ++axis)
                                if (p[axis] == b.LastPosition[axis]) p[axis] = b.BasePosition[axis];
                            b.Node.localPosition = p;
                        }
                        if (b.Scaled)
                        {
                            var s = b.Node.localScale;
                            for (int axis = 0; axis < 3; ++axis)
                                if (s[axis] == b.LastScale[axis]) s[axis] = b.BaseScale[axis];
                            b.Node.localScale = s;
                        }
                        if (b.Turned && b.Node.localRotation.Equals(b.LastRotation))
                            b.Node.localRotation = b.BaseRotation;
                    }
                    b.Moved = b.Turned = b.Scaled = false;
                }
                foreach (var s in _writtenShapes)
                    if (s.Bound && s.Skin.GetBlendShapeWeight(s.Index) == s.LastWeight)
                        s.Skin.SetBlendShapeWeight(s.Index, s.BaseWeight);
                _writtenBones.Clear();
                _writtenShapes.Clear();
                Dirty = true;
            }

            void WriteShape(Shape s, float weight)
            {
                s.BaseWeight = s.Skin.GetBlendShapeWeight(s.Index);
                s.Skin.SetBlendShapeWeight(s.Index, weight);
                s.LastWeight = s.Skin.GetBlendShapeWeight(s.Index);
                _writtenShapes.Add(s);
            }

            public void Apply()
            {
                // A paused frame can receive many Apply calls and no BeforeSample. With
                // no edit, do not even round-trip the sampled quaternion through Unity.
                if (!Dirty) return;
                if (_writtenBones.Count > 0 || _writtenShapes.Count > 0) Release();
                Dirty = false;
                Skipped = 0;
                if (!Enabled || !Alive) return;

                ApplyBody(Data.acting);
                foreach (var edit in Data.joints)
                {
                    if (!ByBone.TryGetValue(edit.bone, out var b) || !b.Bound)
                    {
                        ++Skipped;
                        continue;
                    }
                    bool move = !edit.move.Equals(Vector3.zero), turn = !edit.turn.Equals(Vector3.zero);
                    bool scale = !edit.scaleDelta.Equals(Vector3.zero);
                    if (!move && !turn && !scale) continue;
                    Capture(b, move, turn, scale);
                    if (move) b.Node.localPosition += edit.move;
                    if (turn) b.Node.localRotation *= Quaternion.Euler(edit.turn);
                    if (scale) b.Node.localScale = Vector3.Scale(b.BaseScale, Vector3.one + edit.scaleDelta);
                }
                foreach (var pin in Data.pins)
                    if (pin.weight > 0f && !Solve(pin)) ++Skipped;
                ApplyActing(Data.acting);
                foreach (var b in _writtenBones)
                {
                    if (b.Scaled) b.LastScale = b.Node.localScale;
                    if (b.Moved) b.LastPosition = b.Node.localPosition;
                    if (b.Turned) b.LastRotation = b.Node.localRotation;
                }
                foreach (var edit in Data.morphs)
                {
                    if (!ByShape.TryGetValue(edit.shape, out var s) || !s.Bound)
                    {
                        ++Skipped;
                        continue;
                    }
                    WriteShape(s, edit.value * s.Unit);
                }
            }
        }
    }
}
