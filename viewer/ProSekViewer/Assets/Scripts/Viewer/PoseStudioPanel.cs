using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace ProSek.Viewer
{
    internal sealed partial class PoseStudio
    {
        bool _open;
        int _actorIndex, _tab;
        static readonly string[] Tabs = { "Face", "Bones", "IK", "Poses", "Act" };
        enum Tool { Rotate, Move, Scale }
        Tool _tool;
        bool _overlay, _allBones;
        const int PageSize = 6;

        sealed partial class Layer
        {
            public Bone Tip, Middle, Start;
            public readonly List<Bone> Selected = new();
            public Bone Selection => Selected.Count == 0 ? null : Selected[Selected.Count - 1];
            public bool AddMode;
            public bool HasSelectedEdit
            {
                get
                {
                    foreach (var b in Selected) if (Data.JointIndex(b.Key) >= 0) return true;
                    return false;
                }
            }

            public void Select(Bone bone, bool toggle)
            {
                if (!toggle) Selected.Clear();
                if (bone != null && !Selected.Remove(bone)) Selected.Add(bone);
            }

            public JointEdit Edit(Bone b, Pose source)
            {
                int at = source.JointIndex(b.Key);
                return at >= 0 ? source.joints[at] : new JointEdit { bone = b.Key };
            }

            public void SetEdit(JointEdit edit)
            {
                int at = Data.JointIndex(edit.bone);
                if (edit.Empty) { if (at >= 0) Data.joints.RemoveAt(at); }
                else if (at >= 0) Data.joints[at] = edit;
                else Data.joints.Add(edit);
                Dirty = true;
            }

            public void Adjust(Bone bone, Pose source, Tool tool, Vector3 delta)
            {
                var edit = Edit(bone, source);
                switch (tool)
                {
                    case Tool.Move: edit.move += delta; break;
                    case Tool.Rotate: edit.turn += delta; break;
                    case Tool.Scale:
                        edit.scaleDelta += delta;
                        for (int i = 0; i < 3; i++) edit.scaleDelta[i] = Mathf.Clamp(edit.scaleDelta[i], MinScaleDelta, MaxScaleDelta);
                        break;
                }
                if (Sane(edit.move) && Sane(edit.turn) && ValidScale(edit.scaleDelta)) SetEdit(edit);
            }
            public string BoneFilter = "", ShapeFilter = "";
            public readonly List<Bone> BoneHits = new();
            public readonly List<Shape> ShapeHits = new();
            public int BonePage, ShapePage;
            public bool EditedOnly, Fine;
        }

        // The host supplies the scroll view and skin. Bound the lists rather than
        // nesting another wheel region or laying out thousands of IMGUI controls.
        public void Draw(CharacterPlayer dancers)
        {
            if (!ReferenceEquals(_owner, dancers))
            {
                Clear();
                _owner = dancers;
            }
            if (Event.current.type == EventType.Layout && _pendingFile != null)
            {
                var action = _pendingFile;
                _pendingFile = null;
                FileAction(action);
            }
            if (GUILayout.Button(_open ? "-  Pose studio" : "+  Pose studio"))
            {
                _open = !_open;
                _confirmDelete = _confirmSave = _notice = null;
                if (!_open) EndDrag(false);
            }
            if (!_open) return;
            if (!dancers || dancers.Dancers.Count == 0)
            {
                GUILayout.Label("Load a dancer to start posing.");
                return;
            }

            var cast = dancers.Dancers;
            _actorIndex = Mathf.Clamp(_actorIndex, 0, cast.Count - 1);
            int previous = _actorIndex;
            if (cast.Count > 1) Pager(ref _actorIndex, cast.Count, "Dancer");
            if (_actorIndex != previous) _confirmDelete = _confirmSave = _notice = null;
            var actor = cast[_actorIndex];
            if (!actor) { GUILayout.Label("Dancer unavailable."); return; }
            var l = ForActor(actor.transform);
            if (Event.current.rawType == EventType.MouseUp || GUIUtility.hotControl == 0) l.DragControl = 0;
            string name = actor.name;
            if (l.Rig != l.Actor && l.Rig.childCount > 0) name = "Import: " + l.Rig.GetChild(0).name;
            GUILayout.Label(Caption(name, 232f));
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(l.Enabled ? "Mute" : "Unmute")) { l.Enabled = !l.Enabled; l.Dirty = true; }
            if (Button("Undo", l.Undo.Count > 0)) l.StepBack();
            if (Button("Redo", l.Redo.Count > 0)) l.StepForward();
            if (Button("Reset", l.Data.Count > 0)) { l.Checkpoint(); l.Data = new Pose(); }
            GUILayout.EndHorizontal();
            if (l.Skipped > 0) GUILayout.Label($"{l.Skipped} unavailable edits. Check rig.");
            GUILayout.BeginHorizontal();
            for (int i = 0; i < Tabs.Length; ++i)
                if (GUILayout.Button(_tab == i ? "[" + Tabs[i] + "]" : Tabs[i]) && _tab != i)
                {
                    _confirmDelete = _confirmSave = _notice = null;
                    _tab = i;
                }
            GUILayout.EndHorizontal();
            switch (_tab)
            {
                case 0: DrawFace(l); break;
                case 1: DrawBones(l); break;
                case 2: DrawIK(l); break;
                case 3: DrawFiles(l); break;
                case 4: DrawActing(l); break;
            }
        }

        static bool Button(string title, bool available, params GUILayoutOption[] options)
        {
            bool enabled = GUI.enabled;
            GUI.enabled = enabled && available;
            try { return GUILayout.Button(title, options); }
            finally { GUI.enabled = enabled; }
        }

        // Keep long imported node paths/mesh names out of layout's minimum width.
        static GUIContent Caption(string s, float width)
        {
            var content = new GUIContent(s, s);
            if (GUI.skin.label.CalcSize(content).x <= width) return content;
            int n = Mathf.Min(s.Length, 40);
            do
            {
                int left = (n + 1) / 2;
                content.text = s.Substring(0, left) + "..." + s.Substring(s.Length - (n - left));
            } while (--n > 0 && GUI.skin.label.CalcSize(content).x > width);
            return content;
        }

        static void Pager(ref int page, int count, string label)
        {
            page = Mathf.Clamp(page, 0, Mathf.Max(0, count - 1));
            if (count <= 1) return;
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("<", GUILayout.Width(36))) page = (page + count - 1) % count;
            GUILayout.FlexibleSpace();
            GUILayout.Label($"{label} {page + 1} / {count}");
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(">", GUILayout.Width(36))) page = (page + 1) % count;
            GUILayout.EndHorizontal();
        }

        static void Filter(ref string text, ref int page)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("Find", GUILayout.Width(32));
            string next = GUILayout.TextField(text, 64, GUILayout.MinWidth(60), GUILayout.MaxWidth(155));
            if (Button("Clear", text.Length > 0)) next = "";
            GUILayout.EndHorizontal();
            if (text != next) { text = next; page = 0; }
        }

        static bool Match(string s, string filter) => s.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;

        static void DrawFace(Layer l)
        {
            if (l.Shapes.Count == 0)
            {
                GUILayout.Label("This rig has no blendshapes.");
                return;
            }
            for (int i = 0; i < l.Presets.Count; i += 3)
            {
                GUILayout.BeginHorizontal();
                for (int j = i; j < Mathf.Min(i + 3, l.Presets.Count); j++)
                    if (GUILayout.Button(l.Presets[j].Name)) l.UsePreset(l.Presets[j]);
                GUILayout.EndHorizontal();
            }
            GUILayout.BeginHorizontal();
            if (Button("Release face", l.Data.morphs.Count > 0)) { l.Checkpoint(); l.Data.morphs.Clear(); }
            bool edited = GUILayout.Toggle(l.EditedOnly, "Pinned only");
            if (edited != l.EditedOnly) { l.EditedOnly = edited; l.ShapePage = 0; }
            GUILayout.EndHorizontal();
            Filter(ref l.ShapeFilter, ref l.ShapePage);
            l.ShapeHits.Clear();
            foreach (var s in l.Shapes)
                if ((!l.EditedOnly || l.Data.MorphIndex(s.Key) >= 0) && (Match(s.Name, l.ShapeFilter) || Match(s.Label, l.ShapeFilter)))
                    l.ShapeHits.Add(s);
            int count = l.ShapeHits.Count;
            if (count == 0) GUILayout.Label(l.EditedOnly ? "No matching pins." : "No matching shapes.");
            Pager(ref l.ShapePage, (count + PageSize - 1) / PageSize, "Shapes");
            for (int i = l.ShapePage * PageSize; i < Mathf.Min(count, (l.ShapePage + 1) * PageSize); ++i)
            {
                var s = l.ShapeHits[i];
                if (!s.Bound) { GUILayout.Label("Mesh unavailable"); continue; }
                int at = l.Data.MorphIndex(s.Key);
                float current = at >= 0 ? l.Data.morphs[at].value : s.Skin.GetBlendShapeWeight(s.Index) / s.Unit;
                float value = Finite(current) ? Mathf.Clamp(current, s.Min, s.Max) : 0f;
                var title = Caption(s.Label + " / " + s.Name, 227f);
                title.tooltip = s.Key;
                GUILayout.Label(title);
                GUILayout.BeginHorizontal();
                float next = GUILayout.HorizontalSlider(value, s.Min, s.Max);
                GUILayout.Label($"{value * 100f:0}%", GUILayout.Width(43));
                bool toggle = GUILayout.Button(at >= 0 ? "Free" : "Pin", GUILayout.Width(52));
                GUILayout.EndHorizontal();
                if (!toggle && next == value) continue;
                l.Checkpoint(toggle ? 0 : GUIUtility.hotControl);
                if (toggle && at >= 0) l.Data.morphs.RemoveAt(at);
                else
                {
                    var edit = new Morph { shape = s.Key, value = next };
                    if (at >= 0) l.Data.morphs[at] = edit;
                    else l.Data.morphs.Add(edit);
                }
            }
        }

        void DrawBones(Layer l)
        {
            GUILayout.BeginHorizontal();
            _overlay = GUILayout.Toggle(_overlay, "Viewport");
            l.AddMode = GUILayout.Toggle(l.AddMode, "Multi");
            if (Button("Clear", l.Selected.Count != 0)) l.Selected.Clear();
            GUILayout.EndHorizontal();
            if (_overlay)
            {
                _allBones = GUILayout.Toggle(_allBones, "Include helpers and accessories");
                GUILayout.Label("Shift-click adds. Drag center or axis.");
            }
            Filter(ref l.BoneFilter, ref l.BonePage);
            l.BoneHits.Clear();
            foreach (var b in l.Bones)
                if (Match(b.Name, l.BoneFilter)) l.BoneHits.Add(b);
            int count = l.BoneHits.Count;
            if (count == 0) GUILayout.Label("No matching bones.");
            Pager(ref l.BonePage, (count + PageSize - 1) / PageSize, "Bones");
            for (int i = l.BonePage * PageSize; i < Mathf.Min(count, (l.BonePage + 1) * PageSize); ++i)
            {
                var b = l.BoneHits[i];
                string mark = (b == l.Selection ? "> " : l.Selected.Contains(b) ? "+ " : "") + (l.Data.JointIndex(b.Key) >= 0 ? "* " : "");
                var title = Caption(mark + b.Name + (b.Parent != null ? "  / " + b.Parent.Name : ""), 210f);
                title.tooltip = b.Key;
                if (GUILayout.Button(title)) l.Select(b, ExtendSelection(l, Event.current));
            }
            Bone bone = l.Selection;
            if (bone == null || !bone.Bound) return;
            GUILayout.Space(4);
            GUILayout.Label(Caption($"{l.Selected.Count} selected  /  {bone.Name}", 225f));
            GUILayout.BeginHorizontal();
            if (Button("Reset selected", l.HasSelectedEdit))
            {
                l.Checkpoint();
                foreach (var b in l.Selected) l.SetEdit(new JointEdit { bone = b.Key });
            }
            if (Button("Use as IK tip", bone.Parent?.Parent != null)) { l.SelectTip(bone); _tab = 2; }
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(_tool == Tool.Rotate ? "[Rotate]" : "Rotate")) _tool = Tool.Rotate;
            if (GUILayout.Button(_tool == Tool.Move ? "[Move]" : "Move")) _tool = Tool.Move;
            if (GUILayout.Button(_tool == Tool.Scale ? "[Scale]" : "Scale")) _tool = Tool.Scale;
            GUILayout.EndHorizontal();
            l.Fine = GUILayout.Toggle(l.Fine, "Fine adjustment");
            var edit = l.Edit(bone, l.Data);
            Vector3 delta;
            if (_tool == Tool.Scale)
            {
                GUILayout.Label("Local factor  /  click value for 1");
                delta = Axes(edit.scaleDelta, MaxScaleDelta, l.Fine ? 0.001f : 0.01f, true) - edit.scaleDelta;
            }
            else if (_tool == Tool.Move)
            {
                GUILayout.Label("Local units  /  click value for 0");
                delta = Axes(edit.move, bone.Span, bone.Span * (l.Fine ? 0.001f : 0.01f)) - edit.move;
            }
            else
            {
                GUILayout.Label("Local degrees  /  click value for 0");
                delta = Axes(edit.turn, 180f, l.Fine ? 0.1f : 1f) - edit.turn;
            }
            if (delta.Equals(Vector3.zero)) return;
            l.Checkpoint(GUIUtility.hotControl);
            foreach (var b in l.Selected) if (b.Bound) l.Adjust(b, l.Data, _tool, delta);
        }

        static bool ExtendSelection(Layer l, Event e) => l.AddMode || e.shift || e.control || e.command;

        static Vector3 Axes(Vector3 value, float range, float step, bool scale = false)
        {
            for (int axis = 0; axis < 3; ++axis)
            {
                GUILayout.BeginHorizontal();
                string label = axis == 0 ? "X" : axis == 1 ? "Y" : "Z";
                GUILayout.Label(label, GUILayout.Width(14));
                float n = value[axis];
                float extent = Mathf.Max(range, Mathf.Abs(n));
                float min = scale ? MinScaleDelta : -extent;
                float next = GUILayout.HorizontalSlider(n, min, extent);
                if (GUILayout.Button("-", GUILayout.Width(25))) next -= step;
                // The value is also a per-axis zero button.
                float shown = scale ? n + 1f : n;
                if (GUILayout.Button(new GUIContent(shown.ToString("0.###", CultureInfo.InvariantCulture), "Reset " + label), GUILayout.Width(65))) next = 0f;
                if (GUILayout.Button("+", GUILayout.Width(25))) next += step;
                value[axis] = Mathf.Clamp(next, min, extent);
                GUILayout.EndHorizontal();
            }
            return value;
        }

        void DrawIK(Layer l)
        {
            if (l.Limbs.Count > 0)
            {
                GUILayout.BeginHorizontal();
                foreach (var limb in l.Limbs)
                    if (GUILayout.Button(limb.name)) l.SelectTip(limb.tip);
                GUILayout.EndHorizontal();
            }
            if (GUILayout.Button("Choose a tip in Bones")) _tab = 1;
            foreach (var active in l.Data.pins)
                if (GUILayout.Button(Caption("Pinned: " + l.ByBone[active.end].Name, 210f))) l.SelectTip(l.ByBone[active.end]);
            if (l.Tip == null) { GUILayout.Label("Pick a wrist, ankle or other tip."); return; }
            int at = l.Data.PinIndex(l.Tip.Key);
            GUILayout.Label(Caption("Tip   " + l.Tip.Name, 230f));
            if (at >= 0) { l.Start = l.ByBone[l.Data.pins[at].start]; l.Middle = l.ByBone[l.Data.pins[at].middle]; }
            var oldMid = l.Middle;
            PickAncestor("Mid", l.Tip, ref l.Middle, at < 0, true);
            if (l.Middle != oldMid) l.Start = l.Middle?.Parent;
            PickAncestor("Root", l.Middle, ref l.Start, at < 0, false);
            if (at < 0)
            {
                bool valid = l.TryPin(out var fresh);
                if (Button("Pin current position", valid)) { l.Checkpoint(); l.Data.pins.Add(fresh); }
                if (!valid) GUILayout.Label("Choose two non-zero segments.");
                return;
            }
            if (GUILayout.Button("Release this pin")) { l.Checkpoint(); l.Data.pins.RemoveAt(at); return; }
            if (!Layer.Chain(l.Start, l.Middle, l.Tip)) { GUILayout.Label("Chain unavailable."); return; }
            Pin pin = l.Data.pins[at];
            Vector3 a = l.Actor.InverseTransformPoint(l.Start.Node.position);
            Vector3 b = l.Actor.InverseTransformPoint(l.Middle.Node.position);
            Vector3 c = l.Actor.InverseTransformPoint(l.Tip.Node.position);
            float span = Vector3.Distance(a, b) + Vector3.Distance(b, c);
            if (!Finite(span) || span < 1e-6f) return;
            GUILayout.Label("Target offset  /  dancer units");
            pin.offset = Axes(pin.offset, span * 2f, span * 0.005f);
            GUILayout.Label($"Bend angle  {pin.swivel:0} deg");
            pin.swivel = GUILayout.HorizontalSlider(pin.swivel, -180f, 180f);
            GUILayout.Label($"Influence  {pin.weight * 100f:0}%");
            pin.weight = GUILayout.HorizontalSlider(pin.weight, 0f, 1f);
            if (GUILayout.Button("Reset target and bend")) { pin.offset = Vector3.zero; pin.swivel = 0f; }
            Pin old = l.Data.pins[at];
            if (pin.offset.Equals(old.offset) && pin.swivel == old.swivel && pin.weight == old.weight) return;
            l.Checkpoint(GUIUtility.hotControl);
            l.Data.pins[at] = pin;
        }

        static void PickAncestor(string label, Bone tip, ref Bone current, bool editable, bool needParent)
        {
            var first = tip?.Parent;
            var next = current?.Parent;
            if (next == null || (needParent && next.Parent == null)) next = first;
            GUILayout.BeginHorizontal();
            GUILayout.Label(Caption(label + "   " + (current?.Name ?? "-"), 159f));
            GUILayout.FlexibleSpace();
            if (Button("Cycle", editable && next != current && next != null, GUILayout.Width(61))) current = next;
            GUILayout.EndHorizontal();
        }
    }
}
