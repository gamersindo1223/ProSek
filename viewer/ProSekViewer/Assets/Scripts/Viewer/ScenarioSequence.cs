using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace ProSek.Viewer
{
    /// <summary>
    /// A local subset of ScenarioSceneData. Minimal UTF-8 JSON (case sensitive):
    /// {"FirstBackground":"#22354A","TalkData":[{"WindowDisplayName":"Guide","Body":"This way.",
    /// "Model":"my_costume","Duration":3,"SpeechWav":"line.wav","MotionChangeFrom":1,
    /// "Motions":[{"TimingSyncValue":0.3,"FacialName":"smile","Parameters":[{"Id":"ParamAngleX",
    /// "From":0,"Value":15,"Duration":0.6}]}]}],"Poses":[{"Name":"smile","Parameters":[
    /// {"Id":"ParamMouthForm","Value":1}]}]}
    /// Without Snippets, talks run in array order. Otherwise Action 1 indexes TalkData, 2/4 LayoutData,
    /// 6 SpecialEffectData (7/17 StringVal changes background), 7 SoundData (SpeechWav or PlayMode 3).
    /// ReferenceIndex is zero-based. Delay precedes the action; ProgressBehavior 1 waits for Duration.
    /// Talks with no explicit progression or timing in the entire document play sequentially.
    /// Times are seconds except TimingSyncValue with MotionChangeFrom 0 (text character position).
    /// AppearCharacters registers models and optional WindowDisplayName defaults. FirstLayout, LayoutData,
    /// TalkCharacters and Motions target
    /// Character2dId; use positive, distinct IDs for a cast. Omitted IDs inherit the speaker or first actor.
    /// Position:[x,y] is relative to the stage center (unscaled actor height 2.2), Scale is a multiplier,
    /// Layer is a signed draw priority. Duration animates placement; Type 3 or Model:"-" exits at its end.
    /// TalkData.Character2dId selects the speaker (otherwise the first TalkCharacters entry). Poses can
    /// specialize a Name by Character2dId. MotionFile/ExpressionFile select local .motion3.json/.exp3.json;
    /// MotionName/FacialName select parameter poses ("default" clears the corresponding track).
    /// Backgrounds: #RRGGBB or PNG. Optional FadeColor on effects 7/17 covers the cut at half Duration.
    /// Media paths are relative to the JSON. Speech is opt-in; no music, script execution or lookup by sound ID.
    /// </summary>
    internal sealed class ScenarioSequence
    {
        // Serialized field names follow the scene and snippet declarations. Model, Duration on talks/layouts,
        // SpeechWav, Poses and Parameters bind otherwise external references to user-authored local data.
#pragma warning disable 0649
        [Serializable] sealed class Scene
        {
            public string FirstBackground;
            public Layout[] AppearCharacters, FirstLayout, LayoutData;
            public Snippet[] Snippets;
            public Talk[] TalkData;
            public Effect[] SpecialEffectData;
            public Sound[] SoundData;
            public Pose[] Poses;
        }
        [Serializable] sealed class Snippet
        {
            public int Action, ProgressBehavior, ReferenceIndex;
            public float Delay;
        }
        [Serializable] sealed class Layout
        {
            public int Type, Character2dId, Layer;
            public string CostumeType, Model, WindowDisplayName, MotionName, FacialName, MotionFile, ExpressionFile;
            public float[] Position;
            public float Scale, Duration, TimingSyncValue;
            public Parameter[] Parameters;
        }
        [Serializable] sealed class Effect
        {
            public int EffectType;
            public string StringVal, FadeColor;
            public float Duration;
        }
        [Serializable] sealed class Sound
        {
            public int PlayMode, Character2dId;
            public string SpeechWav, VoiceId;
            public float Duration, Volume;
        }
        [Serializable] sealed class Talk
        {
            public string WindowDisplayName, Body, Model, SpeechWav;
            public int Character2dId, MotionChangeFrom, LipSync, EffectReferenceIdx, SoundReferenceIdx;
            public bool RequirePlayEffect, RequirePlaySound, WhenFinishCloseWindow;
            public float Duration;
            public Layout[] TalkCharacters, Motions;
            public Sound[] Voices;
        }
        [Serializable] sealed class Pose
        {
            public int Character2dId;
            public string Name;
            public Parameter[] Parameters;
        }
        [Serializable] internal sealed class Parameter
        {
            public string Id;
            public float From, Value, Duration;
            internal float At(double seconds) => Duration > 0f
                ? Mathf.Lerp(From, Value, (float)(seconds / Duration)) : Value;
        }
#pragma warning restore 0649

        internal const int MaxActors = 8;

        internal readonly struct Track
        {
            internal readonly double Start;
            internal readonly Parameter[] Keys;
            internal readonly string File;
            internal Track(double start, Parameter[] keys, string file)
            {
                Start = start; Keys = keys; File = string.IsNullOrEmpty(file) ? null : file;
            }
        }

        // Layout and scale have independent clocks. A second move starts at the sampled position of
        // the first, and a pose-only cue must not interrupt either tween.
        internal readonly struct Tween
        {
            readonly double _start;
            readonly float _duration, _from, _to;
            internal Tween(double start, float duration, float from, float to)
            {
                _start = start; _duration = duration; _from = from; _to = to;
            }
            internal float At(double time) => _duration > 0
                ? Mathf.Lerp(_from, _to, (float)((time - _start) / _duration)) : _to;
        }

        // Copy just the changed actor and the bounded array of references. Published frames and their
        // tracks are never mutated, including when several snippets share a timestamp.
        internal sealed class Actor
        {
            internal readonly int Id;
            internal string Model;
            internal Track Motion, Face;
            internal Tween? X, Y, Scale;
            internal int Layer;
            internal double ExitAt;

            internal Actor(int id) { Id = id; }
            internal Actor Copy() => (Actor)MemberwiseClone();
            internal (float x, float y, float scale) Placement(double now, int index, int count)
            {
                float spacing = Mathf.Min(1f, 2.2f / count);
                return (X?.At(now) ?? (index - (count - 1) * 0.5f) * spacing,
                    Y?.At(now) ?? 0, Scale?.At(now) ?? (X.HasValue ? 1f : spacing));
            }
        }

        internal struct Frame
        {
            internal Actor[] Actors;
            internal bool UsePreview;
            internal int SpeakerId, SpeechId;
            internal string Background, Speaker, Text, Speech;
            internal double Start, TalkStart, TalkEnd, SpeechStart, SpeechEnd;
            internal float Volume;
            internal bool CloseMouth, CloseText, LineSpeech;
            internal string PreviousBackground;
            internal double FadeStart;
            internal float FadeDuration;
            internal Color FadeColor;

            internal int Index(int id)
            {
                for (int i = 0; i < Actors.Length; ++i) if (Actors[i].Id == id) return i;
                return -1;
            }
            internal Actor Primary => Actors.Length == 0 ? null : Actors[Math.Max(0, Index(SpeakerId))];
            internal string Model => Primary?.Model ?? (UsePreview ? null : "-");
            internal Track Motion => Primary?.Motion ?? default;
            internal Track Face => Primary?.Face ?? default;
            internal bool ShowsText(double now) => !string.IsNullOrEmpty(Text) && (!CloseText || now < TalkEnd);
            internal float? MouthFor(int id, float? level) => SpeechId == id ? level : null;
            internal string BackgroundAt(double now) => FadeDuration > 0 && now < FadeStart + FadeDuration * 0.5
                ? PreviousBackground : Background;
            internal Color FadeAt(double now)
            {
                Color color = FadeColor;
                color.a *= FadeDuration > 0 ? Mathf.Clamp01(1f - Mathf.Abs((float)((now - FadeStart) * 2 / FadeDuration) - 1f)) : 0;
                return color;
            }

            internal void Remove(int id, double exitAt = 0)
            {
                int i = Index(id);
                if (i < 0 || (exitAt != 0 && Actors[i].ExitAt != exitAt)) return;
                var next = new Actor[Actors.Length - 1];
                Array.Copy(Actors, next, i);
                Array.Copy(Actors, i + 1, next, i, next.Length - i);
                Actors = next;
            }

            internal void Voice(string path, double start, double duration, float volume = 1f, int id = 0)
            {
                LineSpeech = false;
                SpeechId = id != 0 ? id : SpeakerId != 0 ? SpeakerId : Primary?.Id ?? 0;
                Speech = path;
                SpeechStart = start;
                SpeechEnd = duration > 0 ? start + duration : double.PositiveInfinity;
                Volume = volume > 0 ? Mathf.Clamp01(volume) : 1f;
            }
        }

        readonly List<Frame> _frames = new List<Frame>();
        readonly List<double> _lines = new List<double>();
        int _index;
        internal double Duration { get; private set; }
        internal double Position { get; private set; }
        internal bool Playing { get; private set; }
        internal Frame Current
        {
            get
            {
                var frame = _frames[_index];
                frame.Background = frame.BackgroundAt(Position);
                return frame;
            }
        }
        internal string Warning { get; private set; }
        internal int Count => _lines.Count;
        internal int Line { get; private set; }

        internal void Seek(double seconds)
        {
            Position = double.IsNaN(seconds) ? 0 : Math.Max(0, Math.Min(Duration, seconds));
            if (Position >= Duration) Playing = false;
            int lo = 0, hi = _frames.Count;
            while (lo + 1 < hi)
            {
                int mid = (lo + hi) / 2;
                if (_frames[mid].Start <= Position) lo = mid; else hi = mid;
            }
            _index = lo;
            int line = _lines.BinarySearch(Position);
            Line = line < 0 ? ~line : line + 1;
        }

        internal void Skip(bool forward) => Seek(forward
            ? (Line < Count ? _lines[Line] : Duration)
            : (Line > 1 ? _lines[Line - 2] : 0));

        internal void Play(bool playing)
        {
            if (playing && Position >= Duration) Seek(0);
            Playing = playing;
        }

        internal void Advance(double seconds)
        {
            if (Playing && seconds > 0) Seek(Position + seconds);
        }

        static T Ref<T>(T[] rows, int index, string field) where T : class
        {
            if (rows == null || index < 0 || index >= rows.Length || rows[index] == null)
                throw new InvalidDataException($"Missing {field}[{index}].");
            return rows[index];
        }

        static float TimeValue(float value)
        {
            if (!(value >= 0 && value <= 3600)) throw new InvalidDataException("Expected 0–3600 seconds per cue.");
            return value;
        }

        static Parameter[] Validate(Parameter[] keys)
        {
            if (keys == null) return null;
            if (keys.Length > 512) throw new InvalidDataException("Too many parameters in a pose.");
            foreach (var key in keys)
            {
                if (key == null || string.IsNullOrWhiteSpace(key.Id) || !(Math.Abs(key.From) <= 1e6f) || !(Math.Abs(key.Value) <= 1e6f))
                    throw new InvalidDataException("Expected parameter Id and finite From / Value.");
                TimeValue(key.Duration);
            }
            return keys;
        }

        delegate void Change(ref Frame frame);

        // Compile once: a seek reads a complete state, never replaying previous audio/model loads.
        internal static ScenarioSequence Parse(string json)
        {
            var scene = JsonUtility.FromJson<Scene>(json);
            if (scene == null) throw new InvalidDataException("Expected a scenario JSON object.");
            var result = new ScenarioSequence();
            var cues = new List<(double at, int order, Change apply)>();
            var models = new Dictionary<int, string>();
            var names = new Dictionary<int, string>();
            var introduced = new HashSet<int>();
            var poses = new Dictionary<(int id, string name), Parameter[]>();
            double cursor = 0, end = 0;
            void Add(double at, Change apply)
            {
                if (cues.Count >= 32768 || at > 86400) throw new InvalidDataException("Scenario exceeds 32,768 cues or 24 hours.");
                cues.Add((at, cues.Count, apply));
            }
            void Register(Layout layout)
            {
                if (layout == null || layout.Character2dId == 0) return;
                string name = !string.IsNullOrEmpty(layout.Model) ? layout.Model : layout.CostumeType;
                if (!string.IsNullOrEmpty(name) && name != "-") models[layout.Character2dId] = name;
                if (!string.IsNullOrEmpty(layout.WindowDisplayName)) names[layout.Character2dId] = layout.WindowDisplayName;
            }
            Parameter[] PoseKeys(int id, string name)
            {
                if (string.IsNullOrEmpty(name) || name == "default") return null;
                if (poses.TryGetValue((id, name), out var keys) || poses.TryGetValue((0, name), out keys)) return keys;
                result.Warning = $"Actor {id}: unbound pose {name}";
                return null;
            }
            void SetLayout(Layout row, double at, Func<int> speaker = null, bool motionOnly = false, string overrideModel = null)
            {
                float duration = TimeValue(row.Duration);
                if (row.Position?.Length > 0 && (row.Position.Length != 2 || !(Math.Abs(row.Position[0]) <= 100) ||
                    !(Math.Abs(row.Position[1]) <= 100))) throw new InvalidDataException("Expected Position: [x, y] within ±100.");
                if (!(row.Scale >= 0 && row.Scale <= 8) || row.Layer < -2048 || row.Layer > 2048)
                    throw new InvalidDataException("Expected Scale up to 8 and Layer within ±2048.");
                var keys = row.Parameters?.Length > 0 ? Validate(row.Parameters) : null;
                string model = !string.IsNullOrEmpty(overrideModel) ? overrideModel :
                    !string.IsNullOrEmpty(row.Model) ? row.Model : row.CostumeType;
                bool exit = row.Type == 3 || model == "-";
                int id = row.Character2dId;
                Add(at, (ref Frame f) =>
                {
                    if (id == 0) id = speaker?.Invoke() ?? f.Primary?.Id ?? 0;
                    int i = f.Index(id);
                    // A delayed gesture must not bring back an actor who has already left the stage.
                    if (motionOnly && i < 0 && string.IsNullOrEmpty(model) && introduced.Contains(id)) return;
                    introduced.Add(id);
                    f.UsePreview = false;
                    if (exit && (i < 0 || duration == 0)) { f.Remove(id); return; }
                    bool entering = i < 0;
                    if (entering && f.Actors.Length >= MaxActors)
                        throw new InvalidDataException($"At most {MaxActors} simultaneous scenario actors.");
                    var actor = entering ? new Actor(id) : f.Actors[i].Copy();
                    if (!exit && !string.IsNullOrEmpty(model))
                    {
                        if (actor.Model != model) actor.Motion = actor.Face = default;
                        actor.Model = model;
                        if (id != 0) models[id] = model;
                    }
                    else if (entering && id != 0 && !models.TryGetValue(id, out actor.Model))
                    {
                        result.Warning = $"Actor {id}: no model registered.";
                        return;
                    }
                    if (entering) i = f.Actors.Length;
                    var next = new Actor[f.Actors.Length + (entering ? 1 : 0)];
                    Array.Copy(f.Actors, next, f.Actors.Length);
                    var from = actor.Placement(at, i, next.Length);
                    float move = entering ? 0 : duration;
                    if (row.Position?.Length > 0)
                    {
                        actor.X = new Tween(at, move, from.x, row.Position[0]);
                        actor.Y = new Tween(at, move, from.y, row.Position[1]);
                    }
                    if (row.Scale > 0) actor.Scale = new Tween(at, move, from.scale, row.Scale);
                    if (row.Layer != 0) actor.Layer = row.Layer;
                    if (exit) actor.ExitAt = at + duration;
                    else if (!motionOnly) actor.ExitAt = 0;
                    if (keys != null || !string.IsNullOrEmpty(row.MotionName) || !string.IsNullOrEmpty(row.MotionFile))
                        actor.Motion = new Track(at, keys ?? PoseKeys(id, row.MotionName), row.MotionFile);
                    if (!string.IsNullOrEmpty(row.FacialName) || !string.IsNullOrEmpty(row.ExpressionFile))
                        actor.Face = new Track(at, PoseKeys(id, row.FacialName), row.ExpressionFile);
                    next[i] = actor;
                    f.Actors = next;
                });
                if (exit && duration > 0) Add(at + duration, (ref Frame f) => f.Remove(id, at + duration));
                end = Math.Max(end, at + duration);
            }
            float EffectAt(int index, double at)
            {
                var effect = Ref(scene.SpecialEffectData, index, "SpecialEffectData");
                float duration = TimeValue(effect.Duration);
                if (effect.EffectType == 7 || effect.EffectType == 17)
                {
                    Color color = Color.clear;
                    bool fade = !string.IsNullOrEmpty(effect.FadeColor);
                    if (fade && !ColorUtility.TryParseHtmlString(effect.FadeColor, out color))
                        throw new InvalidDataException("Expected an HTML FadeColor.");
                    Add(at, (ref Frame f) =>
                    {
                        f.PreviousBackground = f.BackgroundAt(at);
                        f.Background = effect.StringVal;
                        f.FadeColor = color;
                        f.FadeStart = at;
                        f.FadeDuration = fade ? duration : 0;
                    });
                    end = Math.Max(end, at + duration);
                }
                else result.Warning = $"Skipped effect type {effect.EffectType}.";
                return duration;
            }
            float SoundAt(int index, double at)
            {
                var sound = Ref(scene.SoundData, index, "SoundData");
                if (sound.PlayMode == 3) Add(at, (ref Frame f) => f.Voice(null, at, 0));
                else if (!string.IsNullOrEmpty(sound.SpeechWav))
                    Add(at, (ref Frame f) => f.Voice(sound.SpeechWav, at, sound.Duration, sound.Volume, sound.Character2dId));
                return TimeValue(sound.Duration);
            }
            double TalkAt(int index, double at)
            {
                const double charsPerSecond = 14;
                var talk = Ref(scene.TalkData, index, "TalkData");
                double duration = TimeValue(talk.Duration);
                if (duration == 0) duration = Math.Max(2, (talk.Body?.Length ?? 0) / charsPerSecond + 1.25);
                var first = talk.TalkCharacters?.Length > 0 ? talk.TalkCharacters[0] : null;
                int speakerId = talk.Character2dId != 0 ? talk.Character2dId : first?.Character2dId ?? 0;
                var voice = talk.Voices?.Length > 0 ? talk.Voices[0] : null;
                string speech = !string.IsNullOrEmpty(talk.SpeechWav) ? talk.SpeechWav : voice?.SpeechWav;
                if (string.IsNullOrEmpty(speech) && voice?.VoiceId?.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) == true)
                    speech = voice.VoiceId;
                if (result._lines.Count == 0 || result._lines[result._lines.Count - 1] != at) result._lines.Add(at);
                Add(at, (ref Frame f) =>
                {
                    // Resolve once at line start. Later anonymous Motions still belong to this line's speaker.
                    if (speakerId == 0) speakerId = f.Primary?.Id ?? 0;
                    f.SpeakerId = speakerId;
                    f.Text = talk.Body;
                    f.Speaker = talk.WindowDisplayName;
                    if (string.IsNullOrEmpty(f.Speaker)) names.TryGetValue(speakerId, out f.Speaker);
                    f.TalkStart = at;
                    f.TalkEnd = at + duration;
                    f.CloseText = talk.WhenFinishCloseWindow;
                    f.CloseMouth = talk.LipSync == 2;
                    if (!string.IsNullOrEmpty(speech))
                    {
                        f.Voice(speech, at, duration, voice?.Volume ?? 1, voice?.Character2dId ?? 0);
                        f.LineSpeech = true;
                    }
                    else if (f.LineSpeech) f.Voice(null, at, 0); // indexed sound cues have their own lifetime
                });
                bool hasSpeakerRow = false;
                if (talk.TalkCharacters != null) foreach (var character in talk.TalkCharacters)
                {
                    if (character == null) continue;
                    bool primary = character.Character2dId == speakerId || character.Character2dId == 0;
                    SetLayout(character, at, () => speakerId, overrideModel: primary ? talk.Model : null);
                    hasSpeakerRow |= primary;
                }
                if (!hasSpeakerRow && (talk.Character2dId != 0 || !string.IsNullOrEmpty(talk.Model)))
                    SetLayout(new Layout { Character2dId = talk.Character2dId, Model = talk.Model }, at, () => speakerId);
                if (talk.RequirePlayEffect) EffectAt(talk.EffectReferenceIdx, at);
                if (talk.RequirePlaySound) SoundAt(talk.SoundReferenceIdx, at);
                if (talk.Motions != null) foreach (var motion in talk.Motions)
                {
                    if (motion == null) continue;
                    double offset = TimeValue(motion.TimingSyncValue);
                    if (talk.MotionChangeFrom == 0) offset /= charsPerSecond;
                    if (offset < duration) SetLayout(motion, at + offset, () => speakerId, motionOnly: true);
                }
                return duration;
            }

            if (scene.Poses != null) foreach (var pose in scene.Poses)
            {
                if (string.IsNullOrWhiteSpace(pose?.Name)) throw new InvalidDataException("Expected pose Name.");
                poses.Add((pose.Character2dId, pose.Name), Validate(pose.Parameters));
            }
            if (scene.AppearCharacters != null) foreach (var row in scene.AppearCharacters) Register(row);
            if (scene.FirstLayout?.Length > 0)
            {
                foreach (var row in scene.FirstLayout) Register(row);
                for (int i = 0; i < scene.FirstLayout.Length; ++i) SetLayout(Ref(scene.FirstLayout, i, "FirstLayout"), 0);
            }
            if (scene.Snippets?.Length > 0)
            {
                bool untimed = !Array.Exists(scene.Snippets, x => x != null && (x.ProgressBehavior != 0 || x.Delay != 0));
                foreach (var snippet in scene.Snippets)
                {
                    if (snippet == null) throw new InvalidDataException("Empty snippet.");
                    cursor += TimeValue(snippet.Delay);
                    int i = snippet.ReferenceIndex;
                    double wait = 0;
                    switch (snippet.Action)
                    {
                        case 0: break;
                        case 1: wait = TalkAt(i, cursor); break;
                        case 2:
                        case 4:
                            var row = Ref(scene.LayoutData, i, "LayoutData");
                            SetLayout(row, cursor);
                            wait = TimeValue(row.Duration);
                            break;
                        case 6: wait = EffectAt(i, cursor); break;
                        case 7: wait = SoundAt(i, cursor); break;
                        default: result.Warning = $"Skipped action {snippet.Action}."; break;
                    }
                    end = Math.Max(end, cursor + wait);
                    if (snippet.ProgressBehavior == 1 || (untimed && snippet.Action == 1)) cursor += wait;
                }
            }
            else if (scene.TalkData != null)
            {
                for (int i = 0; i < scene.TalkData.Length; ++i) cursor += TalkAt(i, cursor);
                end = Math.Max(end, cursor);
            }
            if (result.Count == 0 || end > 86400) throw new InvalidDataException("Expected at least one talk and at most 24 hours.");
            cues.Sort((a, b) => a.at == b.at ? a.order.CompareTo(b.order) : a.at.CompareTo(b.at));
            var state = new Frame { Background = scene.FirstBackground, Actors = Array.Empty<Actor>(), UsePreview = true };
            result._frames.Add(state);
            foreach (var cue in cues)
            {
                state.Start = cue.at;
                cue.apply(ref state);
                int last = result._frames.Count - 1;
                if (result._frames[last].Start == cue.at) result._frames[last] = state;
                else result._frames.Add(state);
            }
            result.Duration = end;
            result.Seek(0);
            return result;
        }

#if UNITY_EDITOR
        internal static void SelfTest()
        {
            const string json = @"{""FirstBackground"":""#112233"",""FirstLayout"":[{""Character2dId"":1,""CostumeType"":""a""}],
              ""Poses"":[{""Name"":""look"",""Parameters"":[{""Id"":""lookX"",""Value"":1}]}],
              ""Snippets"":[{""Action"":1,""ReferenceIndex"":1,""ProgressBehavior"":1},
                {""Action"":6},{""Action"":2},{""Action"":7},{""Action"":1,""Delay"":0.5}],
              ""TalkData"":[{""Body"":""Second"",""Duration"":1},{""WindowDisplayName"":""A"",""Body"":""First"",""Duration"":2,
                ""MotionChangeFrom"":1,""Motions"":[{""TimingSyncValue"":0.5,""FacialName"":""look"",
                ""Parameters"":[{""Id"":""turn"",""From"":-4,""Value"":4,""Duration"":1}]}]}],
              ""SpecialEffectData"":[{""EffectType"":7,""StringVal"":""room.png""}],
              ""LayoutData"":[{""Model"":""b""}],""SoundData"":[{""SpeechWav"":""speech.wav"",""Duration"":1}]}";
            var s = Parse(json);
            void Check(bool ok, string label)
            {
                if (!ok) throw new InvalidOperationException("Scenario: " + label);
            }
            Check(s.Duration == 3.5 && s.Current.Model == "a" && s.Current.Text == "First", "indexed dialogue");
            s.Play(true);
            s.Advance(1.25);
            var frame = s.Current;
            Check(frame.Face.Keys[0].Value == 1 && frame.Motion.Keys[0].At(s.Position - frame.Motion.Start) == 2, "motion and face");
            s.Play(false);
            s.Advance(2);
            Check(s.Position == 1.25, "pause");
            s.Skip(true);
            frame = s.Current;
            Check(!s.Playing && s.Position == 2.5 && frame.Text == "Second" && frame.Model == "b" && frame.Face.Keys == null,
                "skip, actor and parameter reset");
            Check(frame.Background == "room.png" && frame.Speech == "speech.wav" && s.Position - frame.SpeechStart == 0.5, "media offset");
            s.Seek(0.25);
            Check(s.Current.Speech == null && s.Current.Motion.Keys == null && s.Current.Background == "#112233", "backward seek");
            s.Play(true);
            s.Advance(6);
            Check(!s.Playing && s.Position == 3.5, "end clamp");
            s.Play(true);
            Check(s.Position == 0 && s.Playing, "replay");
            Check(Parse(@"{""TalkData"":[{""Body"":""Hi""}]}").Duration == 2, "simple document");
            var untimed = Parse(@"{""Snippets"":[{""Action"":1},{""Action"":1}],""TalkData"":[{""Body"":""Hi""}]}");
            Check(untimed.Count == 2 && untimed.Duration == 4, "untimed dialogue fallback");
            bool invalid = false;
            try { Parse(@"{""Snippets"":[{""Action"":1,""ReferenceIndex"":9}]}"); }
            catch (InvalidDataException) { invalid = true; }
            Check(invalid, "invalid reference");

            // Same local model, different IDs. Nothing in this fixture resolves an asset or opens a file.
            var duo = Parse(@"{
              ""FirstBackground"":""#111111"",
              ""AppearCharacters"":[{""Character2dId"":7,""Model"":""local""},{""Character2dId"":9,""CostumeType"":""local"",""WindowDisplayName"":""Right""}],
              ""FirstLayout"":[{""Character2dId"":7,""Position"":[-1,0],""Layer"":2},{""Character2dId"":9,""Position"":[1,0.25]}],
              ""Poses"":[{""Name"":""rest"",""Parameters"":[{""Id"":""face"",""Value"":1}]},
                {""Character2dId"":9,""Name"":""rest"",""Parameters"":[{""Id"":""face"",""Value"":-1}]}],
              ""LayoutData"":[{""Character2dId"":7,""Position"":[0,0.5],""Scale"":2,""Duration"":2},
                {""Type"":3,""Character2dId"":7,""Position"":[-2,0],""Duration"":1},{""Character2dId"":9,""Model"":""changed""}],
              ""SpecialEffectData"":[{""EffectType"":17,""StringVal"":""#222222"",""FadeColor"":""#000000"",""Duration"":2}],
              ""TalkData"":[{""WindowDisplayName"":""Left"",""Body"":""One"",""Duration"":2,""SpeechWav"":""silence.wav"",
                ""TalkCharacters"":[{""Character2dId"":7,""FacialName"":""rest""},{""Character2dId"":9,""FacialName"":""rest""}],
                ""Motions"":[{""TimingSyncValue"":7,""Parameters"":[{""Id"":""turn"",""From"":0,""Value"":4,""Duration"":1}]},
                  {""TimingSyncValue"":21,""Character2dId"":9,""MotionFile"":""a.motion3.json"",""ExpressionFile"":""a.exp3.json""}]},
                {""Character2dId"":9,""Body"":""Two"",""Duration"":1,""WhenFinishCloseWindow"":true,
                ""Voices"":[{""SpeechWav"":""silence.wav""}],""Motions"":[{""FacialName"":""default""}]}],
              ""Snippets"":[{""Action"":2},{""Action"":6},{""Action"":1,""ProgressBehavior"":1},{""Action"":4,""ReferenceIndex"":1},
                {""Action"":1,""ReferenceIndex"":1},{""Action"":2,""Delay"":1,""ReferenceIndex"":2}]}");
            Check(duo.Warning == null && duo.Count == 2 && duo.Duration == 3, "indexed cast duration");
            duo.Seek(1);
            frame = duo.Current;
            var left = frame.Actors[0];
            var right = frame.Actors[1];
            Check(frame.Actors.Length == 2 && left.Id == 7 && right.Id == 9 && left.Model == right.Model &&
                left.Face.Keys[0].Value == 1 && right.Face.Keys[0].Value == -1, "distinct actors and scoped faces");
            Check(frame.SpeakerId == 7 && frame.MouthFor(7, 0) == 0 && !frame.MouthFor(9, 0).HasValue &&
                left.Motion.Keys[0].At(1 - left.Motion.Start) == 2 && right.Motion.Keys == null, "speaker-only motion and speech");
            Check(frame.Background == "#222222" && frame.FadeAt(1).a == 1 && left.Placement(1, 0, 2).y == 0.25f,
                "midpoint background cut and layout progression");
            duo.Seek(1.5);
            right = duo.Current.Actors[1];
            Check(right.Motion.Start == 1.5 && right.Motion.File == "a.motion3.json" && right.Face.File == "a.exp3.json" &&
                duo.Current.Actors[0].Face.Keys[0].Value == 1, "other actor motion and expression binding");
            duo.Skip(true);
            frame = duo.Current;
            Check(duo.Position == 2 && frame.Speaker == "Right" && frame.Text == "Two" && frame.SpeakerId == 9 &&
                frame.SpeechId == 9 && frame.SpeechStart == 2 && frame.Face.File == null && frame.Motion.File == "a.motion3.json",
                "dialogue handoff, independent track reset and repeated voice path");
            duo.Seek(2.5);
            Check(duo.Current.Actors[0].Placement(2.5, 0, 2).x == -1, "timed departure");
            duo.Seek(3);
            Check(duo.Current.Actors.Length == 1 && duo.Current.Model == "changed" && duo.Current.Motion.File == null &&
                !duo.Current.ShowsText(3), "exit, costume reset and close text at boundary");
            duo.Seek(0.5);
            Check(duo.Current.Background == "#111111" && duo.Current.FadeAt(0.5).a == 0.5f &&
                duo.Current.Actors[1].Face.Keys[0].Value == -1 && duo.Current.Actors[1].Motion.File == null &&
                duo.Current.SpeechId == 7 && duo.Current.Text == "One", "rewind cast, effect, speech and dialogue");
            ScenarioCast.CheckLayout(duo);

            var overlap = Parse(@"{
              ""FirstLayout"":[{""Character2dId"":1,""Model"":""a"",""Position"":[0,0]},{""Character2dId"":2,""Model"":""b""}],
              ""LayoutData"":[{""Character2dId"":1,""Type"":3,""Position"":[2,0],""Duration"":2},
                {""Character2dId"":1,""Position"":[0,0],""Duration"":1}],
              ""TalkData"":[{""Character2dId"":1,""Duration"":3,""SpeechWav"":""silence.wav"",""MotionChangeFrom"":1,
                ""Motions"":[{""TimingSyncValue"":1.5,""Parameters"":[{""Id"":""turn"",""Value"":1}]}]},
                {""Character2dId"":2,""Duration"":1,""Body"":""Interruption""}],
              ""Snippets"":[{""Action"":1},{""Action"":4},{""Action"":1,""ReferenceIndex"":1,""Delay"":1},
                {""Action"":2,""ReferenceIndex"":1,""ProgressBehavior"":1}]}");
            overlap.Seek(1.5);
            frame = overlap.Current;
            Check(frame.SpeakerId == 2 && frame.Speech == null && frame.Actors[0].Motion.Keys[0].Value == 1 &&
                frame.Actors[1].Motion.Keys == null && frame.Actors[0].Placement(1.5, 0, 2).x == 0.5f,
                "interrupted move, speech cutoff and delayed motion stays with original speaker");
            overlap.Seek(2);
            Check(overlap.Current.Actors.Length == 2 && overlap.Current.Actors[0].Placement(2, 0, 2).x == 0,
                "superseded exit does not remove a returned actor");
            overlap.Seek(0.5);
            Check(overlap.Current.SpeechId == 1 && overlap.Current.Speech == "silence.wav" &&
                overlap.Current.Actors[0].Motion.Keys == null, "rewind interrupted talk");

            var rows = new string[MaxActors + 1];
            for (int i = 0; i < rows.Length; ++i) rows[i] = "{\"Character2dId\":" + (i + 1) + ",\"Model\":\"local\"}";
            invalid = false;
            try { Parse("{\"FirstLayout\":[" + string.Join(",", rows) + "],\"TalkData\":[{\"Body\":\"Hi\"}]}"); }
            catch (InvalidDataException) { invalid = true; }
            Check(invalid, "simultaneous actor bound");
            ScenarioMedia.CheckSpeech();
        }
#endif
    }
}
