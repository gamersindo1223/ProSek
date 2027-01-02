using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace ProSek.Viewer
{
    internal sealed partial class PoseStudio
    {
        const int MaxBytes = 2 * 1024 * 1024;
        const string Suffix = ".pose.json";
        static string Folder => Path.Combine(Application.persistentDataPath, "PoseStudio");
        List<string> _files;
        string _fileName = "Pose 1", _confirmSave, _confirmDelete, _notice;
        Action _pendingFile;
        const float MinScaleDelta = -0.9f, MaxScaleDelta = 3f;
        int _filePage;

        static bool ValidName(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 36 || name != name.Trim()) return false;
            foreach (char c in name)
                if (!char.IsLetterOrDigit(c) && c != ' ' && c != '-' && c != '_') return false;
            return true;
        }

        // Prefix also prevents reserved Windows device names. No user path segments.
        static string PosePath(string name)
        {
            if (!ValidName(name)) throw new ArgumentException("Use letters, digits, spaces, - or _.");
            return Path.Combine(Folder, "p-" + name + Suffix);
        }

        void RefreshFiles()
        {
            _files = new List<string>();
            if (!Directory.Exists(Folder)) return;
            foreach (var path in Directory.EnumerateFiles(Folder, "p-*" + Suffix))
            {
                string file = Path.GetFileName(path);
                if (!file.StartsWith("p-", StringComparison.Ordinal) || !file.EndsWith(Suffix, StringComparison.Ordinal)) continue;
                string name = file.Substring(2, file.Length - 2 - Suffix.Length);
                if (ValidName(name)) _files.Add(name);
            }
            _files.Sort(StringComparer.OrdinalIgnoreCase);
        }

        static void Save(string path, Pose data, bool replace)
        {
            var bytes = Encoding.UTF8.GetBytes(JsonUtility.ToJson(data, true));
            if (bytes.Length > MaxBytes) throw new InvalidDataException("Pose exceeds 2 MB.");
            Directory.CreateDirectory(Folder);
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                if (replace) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        static bool Sane(Vector3 value) => Finite(value) && value.sqrMagnitude < 1e14f;

        static bool ValidScale(Vector3 scaleDelta)
        {
            if (!Finite(scaleDelta)) return false;
            for (int i = 0; i < 3; ++i)
                if (scaleDelta[i] < MinScaleDelta || scaleDelta[i] > MaxScaleDelta) return false;
            return true;
        }

        static bool Unit(Quaternion q) => Mathf.Abs(Quaternion.Dot(q, q) - 1f) < 0.001f;

        static bool Valid(JointEdit e, Layer layer) => e.bone != null && Sane(e.move) && Sane(e.turn) &&
            ValidScale(e.scaleDelta) && layer.ByBone.TryGetValue(e.bone, out var b) && b.Bound;

        static bool Valid(Morph m, Layer layer) => m.shape != null && Finite(m.value) &&
            layer.ByShape.TryGetValue(m.shape, out var s) && s.Bound && m.value >= s.Min && m.value <= s.Max;

        static bool Valid(Pin p, Layer layer) => p.start != null && p.middle != null && p.end != null &&
            Sane(p.origin) && Sane(p.offset) && Sane(p.pole) && p.pole.sqrMagnitude >= 1e-8f &&
            Finite(p.swivel) && Mathf.Abs(p.swivel) <= 180f && Finite(p.weight) && p.weight >= 0f && p.weight <= 1f &&
            layer.ByBone.TryGetValue(p.start, out var root) && layer.ByBone.TryGetValue(p.middle, out var mid) &&
            layer.ByBone.TryGetValue(p.end, out var tip) && Layer.Chain(root, mid, tip);

        static bool Same(Bone bone, string path) => bone != null && bone.Bound && bone.Key == path;

        // Only a trusted in-memory wardrobe transition can salvage a subset of edits.
        static int Rebind(Pose p, Layer layer)
        {
            int before = p.Count;
            p.joints.RemoveAll(e => !Valid(e, layer));
            p.morphs.RemoveAll(m => !Valid(m, layer));
            p.pins.RemoveAll(pin => !Valid(pin, layer));
            if (!Same(layer.Head, p.acting.head)) { p.acting.gaze = GazeMode.Off; p.acting.lockHead = false; }
            if (!Same(layer.MotionRoot, p.acting.root)) p.acting.rootMode = RootMode.Animated;
            if (!layer.CanReference) p.acting.reference = false;
            layer.Data = p;
            return before - p.Count;
        }

        // Reject the entire file before changing history or live controls. In particular
        // duplicate bindings could otherwise capture an overlay as its own baseline.
        static Pose Decode(string text, Layer layer) => Validate(JsonUtility.FromJson<Pose>(text), layer);

        static Pose Validate(Pose pose, Layer layer)
        {
            if (pose == null || (pose.version != 1 && pose.version != 2) || pose.joints == null || pose.morphs == null || pose.pins == null || pose.Count == 0)
                throw new InvalidDataException("Empty or unsupported pose.");
            Acting a = pose.acting;
            if (!Enum.IsDefined(typeof(GazeMode), a.gaze) || !Enum.IsDefined(typeof(RootMode), a.rootMode) ||
                !Finite(a.weight) || a.weight < 0f || a.weight > 1f || !Sane(a.target) || !Sane(a.rootPosition) ||
                (a.reference && !layer.CanReference) || ((a.gaze != GazeMode.Off || a.lockHead) && !Same(layer.Head, a.head)) ||
                (a.lockHead && !Unit(a.headInActor)) || (a.rootMode != RootMode.Animated && (!Same(layer.MotionRoot, a.root) || !Unit(a.rootRotation))) ||
                (pose.version == 1 && a.Count != 0)) throw new InvalidDataException("Incompatible acting controls.");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in pose.joints)
                if (!Valid(e, layer) || !seen.Add(e.bone) || (pose.version == 1 && !e.scaleDelta.Equals(Vector3.zero)))
                    throw new InvalidDataException("Invalid joint or scale.");
            seen.Clear();
            foreach (var m in pose.morphs)
                if (!Valid(m, layer) || !seen.Add(m.shape)) throw new InvalidDataException("Incompatible blendshape.");
            seen.Clear();
            foreach (var p in pose.pins)
                if (!Valid(p, layer) || !seen.Add(p.end)) throw new InvalidDataException("Invalid or missing IK chain.");
            pose.version = 2;
            return pose;
        }

        void Store(Layer l)
        {
            string path = PosePath(_fileName);
            bool exists = File.Exists(path);
            if (exists && _confirmSave != _fileName)
            {
                _confirmSave = _fileName;
                _notice = "Name in use. Confirm replace?";
                return;
            }
            Save(path, Validate(l.Data, l), exists);
            _confirmSave = null;
            RefreshFiles();
            _notice = "Saved " + _fileName;
        }

        void Load(Layer l, string name)
        {
            string path = PosePath(name);
            if (new FileInfo(path).Length > MaxBytes) throw new InvalidDataException("Pose exceeds 2 MB.");
            var pose = Decode(File.ReadAllText(path, Encoding.UTF8), l);
            l.Checkpoint();
            l.Data = pose;
            if (pose.pins.Count != 0) l.SelectTip(l.ByBone[pose.pins[0].end]);
            _fileName = name;
            _confirmSave = null;
            _notice = "Loaded " + name;
        }

        void Delete(string name)
        {
            if (name == null || name != _confirmDelete) return;
            _confirmDelete = null;
            File.Delete(PosePath(name));
            RefreshFiles();
            _notice = "Deleted " + name;
        }

        void FileAction(Action action)
        {
            try { action(); }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is ArgumentException ||
                                       ex is UnauthorizedAccessException || ex is NotSupportedException || ex is System.Security.SecurityException)
            {
                _confirmDelete = _confirmSave = null;
                _notice = ex.Message;
            }
        }

        void DrawFiles(Layer l)
        {
            if (_files == null && Event.current.type == EventType.Layout) FileAction(RefreshFiles);
            if (_confirmDelete != null)
            {
                string name = _confirmDelete;
                GUILayout.Label("Permanently delete saved pose?");
                GUILayout.Label(Caption(name, 225f));
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Cancel")) _confirmDelete = null;
                if (GUILayout.Button("Delete file")) _pendingFile = () => Delete(name);
                GUILayout.EndHorizontal();
                return;
            }
            GUILayout.Label($"{l.Data.joints.Count} bones   {l.Data.morphs.Count} shapes   {l.Data.pins.Count} IK");
            GUILayout.Label("Pose name");
            string next = GUILayout.TextField(_fileName, 36, GUILayout.MaxWidth(230));
            if (next != _fileName) { _fileName = next; _confirmSave = _notice = null; }
            GUILayout.BeginHorizontal();
            if (Button(_confirmSave != null ? "Replace" : "Save", l.Data.Count != 0)) _pendingFile = () => Store(l);
            if (_confirmSave != null)
            {
                if (GUILayout.Button("Cancel")) _confirmSave = _notice = null;
            }
            else if (GUILayout.Button("Refresh")) _pendingFile = RefreshFiles;
            GUILayout.EndHorizontal();
            if (!string.IsNullOrEmpty(_notice)) GUILayout.Label(Caption(_notice, 229f));
            if (l.Data.Count == 0) GUILayout.Label("Edit a channel before saving.");
            if (_files == null || _files.Count == 0) { GUILayout.Label("No saved poses."); return; }
            GUILayout.Label("Load on this dancer");
            Pager(ref _filePage, (_files.Count + PageSize - 1) / PageSize, "Poses");
            for (int i = _filePage * PageSize; i < Mathf.Min(_files.Count, (_filePage + 1) * PageSize); i++)
            {
                string name = _files[i];
                GUILayout.BeginHorizontal();
                if (GUILayout.Button(Caption(name, 141f))) _pendingFile = () => Load(l, name);
                if (GUILayout.Button("Delete", GUILayout.Width(60)))
                {
                    _confirmSave = _notice = null;
                    _confirmDelete = name;
                }
                GUILayout.EndHorizontal();
            }
        }
    }
}
