using System;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ProSek.Viewer
{
    // Slots own independent model instances, even if two roles select the same local bundle.
    // Keep the hosts across seeks, but release missing models before acquiring their replacements.
    internal sealed class ScenarioCast : IDisposable
    {
        sealed class Slot
        {
            internal readonly Live2DViewer View;
            internal readonly SortingGroup Group;
            internal int? Id;
            internal string Model, LoadError, MotionFile, MotionError, ExpressionFile, ExpressionError;

            internal Slot(Transform parent, Live2DViewer view)
            {
                View = view ? view : new GameObject("Scenario actor").AddComponent<Live2DViewer>();
                View.transform.SetParent(parent, false);
                // Keep one actor's drawables together; the viewer updates individual mesh orders each frame.
                Group = View.gameObject.AddComponent<SortingGroup>();
            }

            internal void Place(ScenarioSequence.Actor actor, int index, int count, double now)
            {
                Id = actor.Id;
                var p = actor.Placement(now, index, count);
                View.transform.localPosition = new Vector3(p.x, p.y, 0);
                View.transform.localScale = Vector3.one * p.scale;
                Group.sortingOrder = actor.Layer * ScenarioSequence.MaxActors + index;
                if (!View.gameObject.activeSelf) View.gameObject.SetActive(true);
            }

            internal string Sample(ScenarioSequence.Actor actor, ScenarioMedia media, double now, float? mouth)
            {
                var motion = actor.Motion;
                var face = actor.Face;
                if (MotionFile != motion.File)
                {
                    MotionFile = motion.File;
                    MotionError = LoadTrack(media, MotionFile, false);
                }
                if (ExpressionFile != face.File)
                {
                    ExpressionFile = face.File;
                    ExpressionError = LoadTrack(media, ExpressionFile, true);
                }
                View.SampleScenarioTime(now - motion.Start, now - face.Start);
                View.ClearParameters();
                if (mouth.HasValue) View.ScenarioMouth(mouth.Value);
                string error = MotionError ?? ExpressionError;
                Apply(motion);
                Apply(face);
                return error ?? View.MaskWarning;

                void Apply(ScenarioSequence.Track track)
                {
                    if (track.Keys == null) return;
                    foreach (var key in track.Keys)
                        if (!View.SetParameter(key.Id, key.At(now - track.Start)) && error == null)
                            error = "Missing model parameter: " + key.Id;
                }
            }

            string LoadTrack(ScenarioMedia media, string file, bool expression)
            {
                if (expression) View.ClearExpression(); else View.StopMotion();
                if (string.IsNullOrEmpty(file)) return null;
                try { View.ScenarioTrack(file, media.ReadTrack(file, expression)); }
                catch (Exception ex) { return (expression ? "Expression: " : "Motion: ") + ex.Message; }
                return null;
            }
        }

        readonly Transform _parent;
        readonly Func<Live2DViewer, string, string> _load;
        readonly Slot[] _slots = new Slot[ScenarioSequence.MaxActors];
        readonly Slot[] _ordered = new Slot[ScenarioSequence.MaxActors];
        readonly ScenarioSequence.Actor _preview = new ScenarioSequence.Actor(0);
        int _allocated;

        internal ScenarioCast(Transform parent, Live2DViewer first, Func<Live2DViewer, string, string> load)
        {
            _parent = parent;
            _load = load;
            if (first)
            {
                _slots[_allocated++] = new Slot(parent, first);
                first.gameObject.SetActive(false);
            }
        }

        void Release(Slot slot)
        {
            if (slot.View)
            {
                for (int i = 0; i < _allocated && slot.View.IsLoaded; ++i)
                {
                    var other = _slots[i].View;
                    if (other && other != slot.View && other.IsLoaded) slot.View.TransferScenarioWrapModes(other);
                }
                slot.View.Clear();
            }
            slot.Model = slot.LoadError = slot.MotionFile = slot.MotionError = slot.ExpressionFile = slot.ExpressionError = null;
        }

        int Arrange(ScenarioSequence.Frame frame, double now)
        {
            for (int i = 0; i < _allocated; ++i)
            {
                var slot = _slots[i];
                if (!slot.Id.HasValue || frame.Index(slot.Id.Value) >= 0 || (frame.UsePreview && slot.Id == 0)) continue;
                Release(slot);
                slot.View.gameObject.SetActive(false);
                slot.Id = null;
            }
            int count = frame.UsePreview ? 1 : frame.Actors.Length;
            for (int i = 0; i < count; ++i)
            {
                var actor = frame.UsePreview ? _preview : frame.Actors[i];
                Slot target = null;
                for (int j = 0; j < _allocated; ++j)
                {
                    var existing = _slots[j];
                    if (existing.Id == actor.Id) { target = existing; break; }
                    if (existing.Id == null) target = existing;
                }
                if (target == null)
                {
                    target = new Slot(_parent, null);
                    _slots[_allocated++] = target;
                }
                target.Place(actor, i, count, now);
                _ordered[i] = target;
            }
            return count;
        }

        internal string Sample(ScenarioSequence.Frame frame, double now, float? mouth, ScenarioMedia media, string previewBundle)
        {
            int count = Arrange(frame, now);
            string warning = null;
            for (int i = 0; i < count; ++i)
            {
                var actor = frame.UsePreview ? _preview : frame.Actors[i];
                var slot = _ordered[i];
                string name = actor.Model ?? previewBundle;
                if (slot.Model != name)
                {
                    Release(slot);
                    slot.Model = name;
                    if (!string.IsNullOrEmpty(name)) slot.LoadError = _load(slot.View, name);
                }
                string error = slot.LoadError;
                if (slot.View.IsLoaded)
                    error = slot.Sample(actor, media, now, frame.MouthFor(actor.Id, mouth));
                if (error != null && warning == null) warning = $"Actor {actor.Id}: {error}";
            }
            return warning;
        }

        public void Dispose()
        {
            for (int i = 0; i < _allocated; ++i)
            {
                var slot = _slots[i];
                if (!slot.View) continue;
                Release(slot);
                var host = slot.View.gameObject;
                host.SetActive(false);
                if (Application.isPlaying) Object.Destroy(host); else Object.DestroyImmediate(host);
            }
            _allocated = 0;
        }

#if UNITY_EDITOR
        internal static void CheckLayout(ScenarioSequence sequence)
        {
            // Actual hosts and sorting groups, but no bundles, asset lookup, camera or audio device.
            var cast = new ScenarioCast(null, null, null);
            GameObject left = null, right = null;
            try
            {
                sequence.Seek(1);
                if (cast.Arrange(sequence.Current, sequence.Position) != 2) throw new InvalidOperationException("Scenario cast size");
                left = cast._ordered[0].View.gameObject;
                right = cast._ordered[1].View.gameObject;
                if (left == right || left.transform.localPosition.x != -0.5f || right.transform.localPosition.x != 1 ||
                    left.transform.localScale.x != 1.5f || cast._ordered[0].Group.sortingOrder <= cast._ordered[1].Group.sortingOrder)
                    throw new InvalidOperationException("Scenario transform or draw order");
                for (int i = 0; i < 2; ++i)
                {
                    var slot = cast._ordered[i];
                    slot.View.CheckScenarioTime();
                    var actor = sequence.Current.Actors[i];
                    string error = slot.Sample(actor, null, sequence.Position, null);
                    if (error != null) throw new InvalidOperationException(error);
                    slot.View.CheckScenarioPose(i == 0 ? 1 : 0, i == 0 ? 1 : -1);
                }
                sequence.Seek(3);
                if (cast.Arrange(sequence.Current, sequence.Position) != 1 || left.activeSelf || !right.activeSelf ||
                    cast._ordered[0].View.gameObject != right) throw new InvalidOperationException("Scenario actor release");
                sequence.Seek(0);
                cast.Arrange(sequence.Current, sequence.Position);
                if (cast._allocated != 2 || !left.activeSelf || left.transform.localPosition.x != -1 ||
                    left.transform.localScale.x != 1 || right.transform.localPosition.x != 1)
                    throw new InvalidOperationException("Scenario host reuse after rewind");
            }
            finally { cast.Dispose(); }
            if (!Application.isPlaying && (left || right)) throw new InvalidOperationException("Scenario host disposal");
        }
#endif
    }
}
