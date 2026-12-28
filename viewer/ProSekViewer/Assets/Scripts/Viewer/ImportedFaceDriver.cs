using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProSek.Viewer
{
    // Normalized facial state sampled from the native Sekai Face mesh.
    internal struct FacePose
    {
        // Mouth vowels (0..1)
        public float A, I, U, E, O;
        // Mouth expressions (0..1)
        public float MouthShout, MouthSmile, MouthLaugh, MouthSad, MouthAngry, MouthSurprise;
        // Independent eyelids & eye expressions (0..1)
        public float BlinkL, BlinkR;
        public float EyeHappyL, EyeHappyR;
        public float EyeHalf, EyeAngry, EyeSad, EyeSurprise;
        // Eyebrows (0..1)
        public float BrowHappy, BrowAngry, BrowSad, BrowUp, BrowDown;
        // Eye gaze (-1..1: +X = character right / look right, +Y = look up)
        public float LookX, LookY;

        public float BlinkBoth => Mathf.Min(BlinkL, BlinkR);
        public float VowelSum => A + I + U + E + O + MouthShout;
    }

    internal sealed class SekaiFaceReader
    {
        internal static float FullWeight(Mesh mesh, int index)
        {
            int last = mesh.GetBlendShapeFrameCount(index) - 1;
            float weight = last >= 0 ? mesh.GetBlendShapeFrameWeight(index, last) : 0f;
            return weight > 0.001f ? weight : 100f;
        }

        enum SourceSlot
        {
            A, I, U, E, O,
            MouthShout, MouthSmile, MouthLaugh, MouthSad, MouthAngry, MouthSurprise,
            BlinkBoth, BlinkL, BlinkR,
            EyeHappy, EyeHalf, EyeAngry, EyeSad, EyeSurprise,
            BrowHappy, BrowAngry, BrowSad, BrowUp, BrowDown,
            LookUp, LookDown, LookLeft, LookRight
        }

        readonly SkinnedMeshRenderer _face;
        readonly List<(int shape, SourceSlot slot, float scale)> _bindings = new();

        internal SekaiFaceReader(SkinnedMeshRenderer face)
        {
            _face = face;
            if (!face || !face.sharedMesh) return;
            var mesh = face.sharedMesh;
            for (int i = 0; i < mesh.blendShapeCount; i++)
            {
                string raw = mesh.GetBlendShapeName(i);
                if (TryClassifySekai(raw, out var slot, out float gain))
                    _bindings.Add((i, slot, gain / FullWeight(mesh, i)));
            }
        }

        internal static string ShortName(string name)
        {
            int dot = name.LastIndexOf('.');
            string s = dot >= 0 ? name.Substring(dot + 1) : name;
            return s.ToLowerInvariant().Replace("_", "").Replace("-", "");
        }

        static bool TryClassifySekai(string name, out SourceSlot slot, out float gain)
        {
            gain = 1f;
            string n = ShortName(name);
            switch (n)
            {
                // Vowels
                case "moutha": case "moutha2": slot = SourceSlot.A; return true;
                case "mouthshout": slot = SourceSlot.MouthShout; return true;
                case "mouthi": case "mouthi2": case "mouthi3": slot = SourceSlot.I; return true;
                case "mouthu": case "mouthu2": slot = SourceSlot.U; return true;
                case "mouthe": case "mouthe2": case "mouthe3": slot = SourceSlot.E; return true;
                case "moutho": case "moutho2": slot = SourceSlot.O; return true;

                // Mouth emotions
                case "mouthhappy": case "mouthniko": case "mouthniyari": case "mouthup":
                    slot = SourceSlot.MouthSmile; return true;
                case "mouthgrin":
                    slot = SourceSlot.MouthLaugh; return true;
                case "mouthsad": case "mouthakire": case "mouthmu":
                    slot = SourceSlot.MouthSad; return true;
                case "mouthfukigen": case "mouthkime": case "mouthfunbari":
                    slot = SourceSlot.MouthAngry; return true;
                case "mouthodoroki":
                    slot = SourceSlot.MouthSurprise; return true;

                // Eyes
                case "eyeclose":
                    slot = SourceSlot.BlinkBoth; return true;
                case "eyeclosel": case "eyewinkl":
                    slot = SourceSlot.BlinkL; return true;
                case "eyecloser": case "eyewinkr":
                    slot = SourceSlot.BlinkR; return true;
                case "eyehappy": case "eyenagomi":
                    slot = SourceSlot.EyeHappy; return true;
                case "eyejitome":
                    slot = SourceSlot.EyeHalf; return true;
                case "eyechikaral": case "eyechikarar": case "eyekiritsu":
                    slot = SourceSlot.EyeAngry; return true;
                case "eyesad": case "eyewail":
                    slot = SourceSlot.EyeSad; return true;
                case "eyebikkuri": case "eyewup": case "eyeelup":
                    slot = SourceSlot.EyeSurprise; return true;

                // Eyebrows
                case "eyeblowhappy": case "eyeblowsmile": case "eyeblownikori":
                    slot = SourceSlot.BrowHappy; return true;
                case "eyeblowikari": case "eyeblowkime":
                    slot = SourceSlot.BrowAngry; return true;
                case "eyeblowsad": case "eyeblowkomari":
                    slot = SourceSlot.BrowSad; return true;
                case "eyeblowup":
                    slot = SourceSlot.BrowUp; return true;
                case "eyeblowdw":
                    slot = SourceSlot.BrowDown; return true;

                // Eye gaze
                case "lookup": slot = SourceSlot.LookUp; return true;
                case "lookdown": slot = SourceSlot.LookDown; return true;
                case "lookleft": slot = SourceSlot.LookLeft; return true;
                case "lookright": slot = SourceSlot.LookRight; return true;

                default:
                    slot = default;
                    return false;
            }
        }

        internal FacePose Read()
        {
            var p = default(FacePose);
            if (!_face) return p;
            float lookUp = 0f, lookDown = 0f, lookLeft = 0f, lookRight = 0f;
            for (int k = 0; k < _bindings.Count; k++)
            {
                var b = _bindings[k];
                float w = _face.GetBlendShapeWeight(b.shape) * b.scale;
                if (w <= 0.0001f) continue;
                switch (b.slot)
                {
                    case SourceSlot.A: p.A += w; break;
                    case SourceSlot.I: p.I += w; break;
                    case SourceSlot.U: p.U += w; break;
                    case SourceSlot.E: p.E += w; break;
                    case SourceSlot.O: p.O += w; break;
                    case SourceSlot.MouthShout: p.MouthShout = Mathf.Max(p.MouthShout, w); break;
                    case SourceSlot.MouthSmile: p.MouthSmile = Mathf.Max(p.MouthSmile, w); break;
                    case SourceSlot.MouthLaugh: p.MouthLaugh = Mathf.Max(p.MouthLaugh, w); break;
                    case SourceSlot.MouthSad: p.MouthSad = Mathf.Max(p.MouthSad, w); break;
                    case SourceSlot.MouthAngry: p.MouthAngry = Mathf.Max(p.MouthAngry, w); break;
                    case SourceSlot.MouthSurprise: p.MouthSurprise = Mathf.Max(p.MouthSurprise, w); break;
                    case SourceSlot.BlinkBoth:
                        p.BlinkL = Mathf.Max(p.BlinkL, w);
                        p.BlinkR = Mathf.Max(p.BlinkR, w);
                        break;
                    case SourceSlot.BlinkL: p.BlinkL = Mathf.Max(p.BlinkL, w); break;
                    case SourceSlot.BlinkR: p.BlinkR = Mathf.Max(p.BlinkR, w); break;
                    case SourceSlot.EyeHappy:
                        p.EyeHappyL = Mathf.Max(p.EyeHappyL, w);
                        p.EyeHappyR = Mathf.Max(p.EyeHappyR, w);
                        break;
                    case SourceSlot.EyeHalf: p.EyeHalf = Mathf.Max(p.EyeHalf, w); break;
                    case SourceSlot.EyeAngry: p.EyeAngry = Mathf.Max(p.EyeAngry, w); break;
                    case SourceSlot.EyeSad: p.EyeSad = Mathf.Max(p.EyeSad, w); break;
                    case SourceSlot.EyeSurprise: p.EyeSurprise = Mathf.Max(p.EyeSurprise, w); break;
                    case SourceSlot.BrowHappy: p.BrowHappy = Mathf.Max(p.BrowHappy, w); break;
                    case SourceSlot.BrowAngry: p.BrowAngry = Mathf.Max(p.BrowAngry, w); break;
                    case SourceSlot.BrowSad: p.BrowSad = Mathf.Max(p.BrowSad, w); break;
                    case SourceSlot.BrowUp: p.BrowUp = Mathf.Max(p.BrowUp, w); break;
                    case SourceSlot.BrowDown: p.BrowDown = Mathf.Max(p.BrowDown, w); break;
                    case SourceSlot.LookUp: lookUp += w; break;
                    case SourceSlot.LookDown: lookDown += w; break;
                    case SourceSlot.LookLeft: lookLeft += w; break;
                    case SourceSlot.LookRight: lookRight += w; break;
                }
            }
            p.A = Mathf.Clamp01(p.A);
            p.I = Mathf.Clamp01(p.I);
            p.U = Mathf.Clamp01(p.U);
            p.E = Mathf.Clamp01(p.E);
            p.O = Mathf.Clamp01(p.O);
            p.MouthShout = Mathf.Clamp01(p.MouthShout);
            // Overlapping vowel clips share one mouth opening, including during seeks.
            float load = p.VowelSum;
            if (load > 1f)
            {
                p.A /= load; p.I /= load; p.U /= load; p.E /= load; p.O /= load;
                p.MouthShout /= load;
            }
            p.MouthSmile = Mathf.Clamp01(p.MouthSmile);
            p.MouthLaugh = Mathf.Clamp01(p.MouthLaugh);
            p.MouthSad = Mathf.Clamp01(p.MouthSad);
            p.MouthAngry = Mathf.Clamp01(p.MouthAngry);
            p.MouthSurprise = Mathf.Clamp01(p.MouthSurprise);
            p.BlinkL = Mathf.Clamp01(p.BlinkL);
            p.BlinkR = Mathf.Clamp01(p.BlinkR);
            p.EyeHappyL = Mathf.Clamp01(p.EyeHappyL);
            p.EyeHappyR = Mathf.Clamp01(p.EyeHappyR);
            p.EyeHalf = Mathf.Clamp01(p.EyeHalf);
            p.EyeAngry = Mathf.Clamp01(p.EyeAngry);
            p.EyeSad = Mathf.Clamp01(p.EyeSad);
            p.EyeSurprise = Mathf.Clamp01(p.EyeSurprise);
            p.BrowHappy = Mathf.Clamp01(p.BrowHappy);
            p.BrowAngry = Mathf.Clamp01(p.BrowAngry);
            p.BrowSad = Mathf.Clamp01(p.BrowSad);
            p.BrowUp = Mathf.Clamp01(p.BrowUp);
            p.BrowDown = Mathf.Clamp01(p.BrowDown);
            p.LookX = Mathf.Clamp(lookRight - lookLeft, -1f, 1f);
            p.LookY = Mathf.Clamp(lookUp - lookDown, -1f, 1f);
            return p;
        }
    }

    // Full blendshape facial driver for ZZZ, Wuthering Waves, Silver Palace, Sekai, and generic VRM/bundle rigs.
    // Follows UmaViewer's OfflineLiveFace + OfflineLiveFaceWuWa + OfflineLiveFaceSilverPalace conventions,
    // extended with full eyebrow, smiling-eye, wink, emotion, and pupil gaze channels.
    internal sealed class BlendShapeFaceDriver
    {
        struct ShapeRef
        {
            public SkinnedMeshRenderer Skin;
            public int Index;
            public float FrameWeight;
            public float Gain;

            public void Set(float normalized)
            {
                if (Skin) Skin.SetBlendShapeWeight(Index, Mathf.Clamp01(normalized) * FrameWeight * Gain);
            }
        }

        readonly List<ShapeRef> _a = new(), _largeA = new(), _i = new(), _u = new(), _e = new(), _o = new();
        readonly List<ShapeRef> _jaw = new(), _uo = new();
        readonly List<ShapeRef> _mouthSmile = new(), _mouthLaugh = new(), _mouthSad = new(), _mouthAngry = new(), _mouthSurprise = new();
        readonly List<ShapeRef> _eyeCloseBoth = new(), _eyeCloseL = new(), _eyeCloseR = new();
        readonly List<ShapeRef> _eyeHappyL = new(), _eyeHappyR = new(), _eyeLowerLidUp = new();
        readonly List<ShapeRef> _eyeHalf = new(), _eyeAngry = new(), _eyeSad = new(), _eyeSurprise = new();
        readonly List<ShapeRef> _browHappy = new(), _browAngry = new(), _browSad = new(), _browUp = new(), _browDown = new();
        readonly List<ShapeRef> _pupilUp = new(), _pupilDown = new(), _pupilL = new(), _pupilR = new();

        internal bool HasVowels => _a.Count > 0 || _i.Count > 0 || _u.Count > 0 || _e.Count > 0 || _o.Count > 0;
        internal int BoundCount { get; private set; }

        internal static BlendShapeFaceDriver TryBind(GameObject model)
        {
            var driver = new BlendShapeFaceDriver();
            foreach (var skin in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (!skin.sharedMesh || skin.sharedMesh.blendShapeCount == 0) continue;
                driver.BindSkin(skin);
            }
            return driver.BoundCount > 0 ? driver : null;
        }

        void BindSkin(SkinnedMeshRenderer skin)
        {
            var mesh = skin.sharedMesh;
            var exact = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var norm = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < mesh.blendShapeCount; i++)
            {
                string raw = mesh.GetBlendShapeName(i);
                exact.TryAdd(raw, i);
                norm.TryAdd(SekaiFaceReader.ShortName(raw), i);
            }

            bool AddExact(List<ShapeRef> list, float gain, params string[] names)
            {
                for (int k = 0; k < names.Length; k++)
                {
                    if (!exact.TryGetValue(names[k], out int idx)) continue;
                    list.Add(new ShapeRef { Skin = skin, Index = idx, FrameWeight = SekaiFaceReader.FullWeight(mesh, idx), Gain = gain });
                    BoundCount++;
                    return true;
                }
                return false;
            }

            void AddExactBoth(List<ShapeRef> list, float gain, string combined, string left, string right)
            {
                if (AddExact(list, gain, combined)) return;
                AddExact(list, gain, left);
                AddExact(list, gain, right);
            }

            bool AddNorm(List<ShapeRef> list, float gain, Func<string, bool> predicate)
            {
                foreach (var kv in norm)
                {
                    if (!predicate(kv.Key)) continue;
                    int idx = kv.Value;
                    list.Add(new ShapeRef { Skin = skin, Index = idx, FrameWeight = SekaiFaceReader.FullWeight(mesh, idx), Gain = gain });
                    BoundCount++;
                    return true;
                }
                return false;
            }

            // 1. ZZZ (Fac_Eye_*, Fac_Ebr_*, Fac_Mth_*)
            if (exact.ContainsKey("Fac_Eye_Close") || exact.ContainsKey("Fac_Mth_AaTalk") ||
                exact.ContainsKey("Fac_Eye_L_HalfClose") || exact.ContainsKey("Fac_Eye_HalfClose") ||
                exact.ContainsKey("Fac_Ebr_L_Up") || exact.ContainsKey("Fac_Ebr_Up"))
            {
                bool hasA = AddExact(_a, 1f, "Fac_Mth_AaTalk", "Fac_Mth_Aa1");
                AddExact(_largeA, 1f, "Fac_Mth_AaShout", "Fac_Mth_Aa2");
                AddExact(_i, 1f, "Fac_Mth_Ii");
                AddExact(_e, 1f, "Fac_Mth_Ee");
                bool hasU = AddExact(_u, 1f, "Fac_Mth_Uu");
                bool hasO = AddExact(_o, 1f, "Fac_Mth_Oo");
                if (!hasU || !hasO) AddExact(hasU ? _o : hasO ? _u : _uo, 1f, "Fac_Mth_UuOo");
                AddExact(_mouthSmile, 0.85f, "Fac_Mth_Smile", "Fac_Mth_Laugh1", "Fac_Mth_Laugh");
                AddExact(_mouthLaugh, 0.85f, "Fac_Mth_Laugh2");
                AddExact(_mouthAngry, 0.85f, "Fac_Mth_Angry");
                if (hasA) AddExact(_mouthSad, 0.8f, "Fac_Mth_Down", "Fac_Mth_Triangle");
                else AddExact(_jaw, 1f, "Fac_Mth_Down");
                AddExact(_eyeCloseBoth, 1f, "Fac_Eye_Close");
                AddExact(_eyeCloseL, 1f, "Fac_Eye_L_Wink", "Fac_Eye_L_Close", "Fac_Eye_L_HalfClose");
                AddExact(_eyeCloseR, 1f, "Fac_Eye_R_Wink", "Fac_Eye_R_Close", "Fac_Eye_R_HalfClose");
                AddExact(_eyeLowerLidUp, 0.75f, "Fac_Eye_LowlidUp", "Fac_Eye_LowEyeUP");
                AddExact(_eyeHalf, 0.85f, "Fac_Eye_HalfClose");
                AddExact(_eyeAngry, 0.9f, "Fac_Eye_Angry");
                AddExact(_eyeSad, 0.9f, "Fac_Eye_Sad");
                AddExact(_eyeSurprise, 0.85f, "Fac_Eye_L_Open", "Fac_Eye_Open_L");
                AddExact(_eyeSurprise, 0.85f, "Fac_Eye_R_Open");
                AddExactBoth(_browHappy, 0.85f, "Fac_Ebr_Relax", "Fac_Ebr_L_Relax", "Fac_Ebr_R_Relax");
                AddExactBoth(_browAngry, 0.9f, "Fac_Ebr_Angry", "Fac_Ebr_L_Angry", "Fac_Ebr_R_Angry");
                AddExactBoth(_browSad, 0.9f, "Fac_Ebr_Sad", "Fac_Ebr_L_Sad", "Fac_Ebr_R_Sad");
                AddExactBoth(_browUp, 0.85f, "Fac_Ebr_Up", "Fac_Ebr_L_Up", "Fac_Ebr_R_Up");
                AddExactBoth(_browDown, 0.85f, "Fac_Ebr_Down", "Fac_Ebr_L_Down", "Fac_Ebr_R_Down");
                return;
            }

            // 2. Wuthering Waves (E_Close, B_Anger, M_Smile_L/R, A/Aa/I/U/E/O, Pupil_*)
            if (exact.ContainsKey("E_Close") && exact.ContainsKey("A") && exact.ContainsKey("I"))
            {
                AddExact(_a, 1f, "A");
                AddExact(_largeA, 1f, "Aa");
                AddExact(_i, 1f, "I");
                AddExact(_u, 1f, "U");
                AddExact(_e, 1f, "E");
                AddExact(_o, 1f, "O");
                AddExact(_mouthSmile, 0.85f, "M_Smile_L");
                AddExact(_mouthSmile, 0.85f, "M_Smile_R");
                AddExact(_mouthLaugh, 0.85f, "M_Laugh");
                AddExact(_mouthAngry, 0.85f, "M_Anger");
                AddExact(_mouthSad, 0.8f, "M_Ennui_L");
                AddExact(_mouthSad, 0.8f, "M_Ennui_R");
                AddExact(_mouthSurprise, 0.8f, "M_Scared", "M_O");
                AddExact(_eyeCloseBoth, 1f, "E_Close");
                AddExact(_eyeCloseL, 1f, "E_Close_L");
                AddExact(_eyeCloseR, 1f, "E_Close_R");
                AddExact(_eyeHappyL, 0.9f, "E_Smile_L");
                AddExact(_eyeHappyR, 0.9f, "E_Smile_R");
                AddExact(_eyeHalf, 0.8f, "E_Insipid", "E_Focus");
                AddExact(_eyeAngry, 0.9f, "E_Anger");
                AddExact(_eyeSad, 0.9f, "E_Sad");
                AddExact(_eyeSurprise, 0.8f, "E_Stare");
                AddExactBoth(_browHappy, 0.85f, "B_Happy", "B_Happy_L", "B_Happy_R");
                AddExactBoth(_browAngry, 0.9f, "B_Anger", "B_Anger_L", "B_Anger_R");
                AddExactBoth(_browSad, 0.9f, "B_Sad", "B_Sad_L", "B_Sad_R");
                AddExactBoth(_browUp, 0.85f, "B_Up_Add", "B_Cheerful_L", "B_Cheerful_R");
                AddExactBoth(_browDown, 0.85f, "B_Down_Add", "B_Down_Add_L", "B_Down_Add_R");
                AddExact(_pupilUp, 0.85f, "Pupil_Up");
                AddExact(_pupilDown, 0.85f, "Pupil_Down");
                AddExact(_pupilL, 0.85f, "Pupil_L");
                AddExact(_pupilR, 0.85f, "Pupil_R");
                return;
            }

            // 3. Silver Palace (output_mouth_A/I/U/E/O, Eye_Close01_L/R, Brow_*_L/R, Mouth_Smily01_L/R)
            if (exact.ContainsKey("output_mouth_A") || exact.ContainsKey("Eye_Close01_L"))
            {
                AddExact(_a, 1f, "output_mouth_A");
                AddExact(_i, 1f, "output_mouth_I");
                AddExact(_u, 1f, "output_mouth_U");
                AddExact(_e, 1f, "output_mouth_E");
                AddExact(_o, 1f, "output_mouth_O");
                AddExact(_mouthSmile, 0.85f, "Mouth_Smily01_L");
                AddExact(_mouthSmile, 0.85f, "Mouth_Smily01_R");
                AddExact(_mouthLaugh, 0.85f, "Mouth_Smily02");
                AddExact(_mouthSad, 0.85f, "Mouth_Sad01");
                AddExact(_mouthAngry, 0.85f, "Mouth_Angry01");
                AddExact(_mouthSurprise, 0.85f, "Mouth_Surprise01");
                AddExact(_eyeCloseL, 1f, "Eye_Close01_L");
                AddExact(_eyeCloseR, 1f, "Eye_Close01_R");
                AddExact(_eyeHappyL, 0.9f, "Eye_Smily01_L");
                AddExact(_eyeHappyR, 0.9f, "Eye_Smily01_R");
                AddExact(_eyeAngry, 0.9f, "Eye_Angry01_L");
                AddExact(_eyeAngry, 0.9f, "Eye_Angry01_R");
                AddExact(_eyeSurprise, 0.85f, "Eye_Surprise_L");
                AddExact(_eyeSurprise, 0.85f, "Eye_Surprise_R");
                AddExact(_browHappy, 0.85f, "Brow_Relax_L");
                AddExact(_browHappy, 0.85f, "Brow_Relax_R");
                AddExact(_browAngry, 0.9f, "Brow_Angry_L");
                AddExact(_browAngry, 0.9f, "Brow_Angry_R");
                AddExact(_browSad, 0.9f, "Brow_Sad_L");
                AddExact(_browSad, 0.9f, "Brow_Sad_R");
                AddExact(_browUp, 0.85f, "Brow_Up_L");
                AddExact(_browUp, 0.85f, "Brow_Up_R");
                AddExact(_browDown, 0.85f, "Brow_Down_L");
                AddExact(_browDown, 0.85f, "Brow_Down_R");
                return;
            }

            // 4. Genshin Impact (Face: Mouth_A01/Open01/Smile*/Angry*/Fury01/Line*,
            //    Face_Eye: Eye_WinkA/B/C_L/R, Eye_Jito, Eye_Wail, Eye_Hostility, Eye_WUp, Eye_Lowereyelid,
            //    Brow: Brow_Smily/Angry/Trouble/Up/Down_L/R)
            if (exact.ContainsKey("Mouth_A01") || exact.ContainsKey("Eye_WinkA_L") || exact.ContainsKey("Brow_Trouble_L"))
            {
                AddExact(_a, 1f, "Mouth_A01");
                AddExact(_largeA, 0.9f, "Mouth_Fury01", "Mouth_Smile02");
                AddExact(_i, 0.7f, "Mouth_Line02", "Mouth_Smile01");
                AddExact(_u, 0.85f, "Mouth_Open01");
                AddExact(_e, 0.7f, "Mouth_Angry03", "Mouth_Smile01");
                AddExact(_o, 0.85f, "Mouth_A01");
                AddExact(_mouthSmile, 0.85f, "Mouth_Smile01", "Mouth_Doya01");
                AddExact(_mouthLaugh, 0.75f, "Mouth_Smile02", "Mouth_Doya02");
                AddExact(_mouthAngry, 0.85f, "Mouth_Angry01", "Mouth_Angry02");
                AddExact(_mouthSad, 0.85f, "Mouth_Line01", "Mouth_Angry01");
                AddExact(_mouthSurprise, 0.85f, "Mouth_Open01", "Mouth_A01");
                AddExact(_eyeCloseL, 1f, "Eye_WinkB_L", "Eye_WinkA_L", "Eye_WinkC_L");
                AddExact(_eyeCloseR, 1f, "Eye_WinkB_R", "Eye_WinkA_R", "Eye_WinkC_R");
                AddExact(_eyeHappyL, 0.95f, "Eye_WinkA_L", "Eye_WinkC_L");
                AddExact(_eyeHappyR, 0.95f, "Eye_WinkA_R", "Eye_WinkC_R");
                AddExact(_eyeLowerLidUp, 0.75f, "Eye_Lowereyelid");
                AddExact(_eyeHalf, 0.85f, "Eye_Jito", "Eye_Tired");
                AddExact(_eyeAngry, 0.9f, "Eye_Hostility");
                AddExact(_eyeSad, 0.9f, "Eye_Wail");
                AddExact(_eyeSurprise, 0.85f, "Eye_WUp", "Eye_Ha");
                AddExactBoth(_browHappy, 0.85f, "Brow_Smily", "Brow_Smily_L", "Brow_Smily_R");
                AddExactBoth(_browAngry, 0.9f, "Brow_Angry", "Brow_Angry_L", "Brow_Angry_R");
                AddExactBoth(_browSad, 0.9f, "Brow_Trouble", "Brow_Trouble_L", "Brow_Trouble_R");
                AddExactBoth(_browUp, 0.85f, "Brow_Up", "Brow_Up_L", "Brow_Up_R");
                AddExactBoth(_browDown, 0.85f, "Brow_Down", "Brow_Down_L", "Brow_Down_R");
                return;
            }

            // 5. Generic / Sekai / VRM / standalone .bundle fallback
            bool MatchVowel(string n, string v) =>
                n == v || n == "mouth" + v || n.EndsWith("mouth" + v, StringComparison.Ordinal) ||
                n.EndsWith("vrcv" + v, StringComparison.Ordinal) || n.EndsWith("viseme" + v, StringComparison.Ordinal) ||
                n.EndsWith("lip" + v, StringComparison.Ordinal) || n.EndsWith("fclmth" + v, StringComparison.Ordinal);

            AddNorm(_a, 1f, n => MatchVowel(n, "a") || n == "aa");
            AddNorm(_i, 1f, n => MatchVowel(n, "i"));
            AddNorm(_u, 1f, n => MatchVowel(n, "u"));
            AddNorm(_e, 1f, n => MatchVowel(n, "e"));
            AddNorm(_o, 1f, n => MatchVowel(n, "o"));
            AddNorm(_eyeCloseBoth, 1f, n => n == "eyeclose" || n == "blink" || n.EndsWith("eyeblink", StringComparison.Ordinal) || n.EndsWith("eyeclose", StringComparison.Ordinal));
            AddNorm(_eyeCloseL, 1f, n => n == "eyewinkl" || n == "eyeclosel" || n.EndsWith("blinkl", StringComparison.Ordinal));
            AddNorm(_eyeCloseR, 1f, n => n == "eyewinkr" || n == "eyecloser" || n.EndsWith("blinkr", StringComparison.Ordinal));
            AddNorm(_eyeHappyL, 0.9f, n => n == "eyehappy" || n == "eyesmile" || n == "eyejoyl");
            AddNorm(_eyeHalf, 0.85f, n => n == "eyejitome" || n == "eyehalf");
            AddNorm(_eyeAngry, 0.9f, n => n == "eyeangry" || n == "eyechikaral");
            AddNorm(_eyeSad, 0.9f, n => n == "eyesad");
            AddNorm(_eyeSurprise, 0.85f, n => n == "eyebikkuri" || n == "eyesurprise");
            AddNorm(_mouthSmile, 0.85f, n => n == "mouthhappy" || n == "mouthniko" || n == "mouthsmile");
            AddNorm(_mouthSad, 0.85f, n => n == "mouthsad");
            AddNorm(_browHappy, 0.85f, n => n == "eyeblowhappy" || n == "eyeblowsmile" || n == "browhappy");
            AddNorm(_browAngry, 0.9f, n => n == "eyeblowikari" || n == "browangry");
            AddNorm(_browSad, 0.9f, n => n == "eyeblowsad" || n == "eyeblowkomari" || n == "browsad");
            AddNorm(_browUp, 0.85f, n => n == "eyeblowup" || n == "browup");
            AddNorm(_browDown, 0.85f, n => n == "eyeblowdw" || n == "browdown");
            AddNorm(_pupilUp, 0.85f, n => n == "lookup");
            AddNorm(_pupilDown, 0.85f, n => n == "lookdown");
            AddNorm(_pupilL, 0.85f, n => n == "lookleft");
            AddNorm(_pupilR, 0.85f, n => n == "lookright");
        }

        static void AddOrMax(Dictionary<(SkinnedMeshRenderer skin, int index), float> target, List<ShapeRef> list, float value)
        {
            float clamped = Mathf.Clamp01(value);
            for (int k = 0; k < list.Count; k++)
            {
                var r = list[k];
                if (!r.Skin) continue;
                float w = clamped * r.FrameWeight * r.Gain;
                var key = (r.Skin, r.Index);
                if (!target.TryGetValue(key, out float prev) || w > prev)
                    target[key] = w;
            }
        }

        readonly Dictionary<(SkinnedMeshRenderer skin, int index), float> _pending = new();

        internal void Apply(in FacePose p)
        {
            _pending.Clear();
            // Vowels (+ large A / shout routing)
            float a = p.A;
            float bigA = p.MouthShout;
            if (_largeA.Count == 0)
            {
                a = Mathf.Clamp01(a + bigA * 0.9f);
                bigA = 0f;
            }
            AddOrMax(_pending, _a, a);
            AddOrMax(_pending, _largeA, bigA);
            AddOrMax(_pending, _i, p.I);
            AddOrMax(_pending, _u, p.U);
            AddOrMax(_pending, _e, p.E);
            AddOrMax(_pending, _o, p.O);
            AddOrMax(_pending, _uo, p.U + p.O);
            // ponytail: masked rigs only have vertical travel; use full vowels when the mesh supplies them.
            AddOrMax(_pending, _jaw, a + bigA + p.O + .65f * p.E + .4f * (p.I + p.U));

            // Temper mouth emotion shapes slightly while vowels are open so corners don't over-stretch
            float vowelLoad = Mathf.Clamp01(a + bigA + p.I + p.U + p.E + p.O);
            float smileScale = 1f - 0.55f * vowelLoad;
            float exprScale = 1f - 0.75f * vowelLoad;
            AddOrMax(_pending, _mouthSmile, Mathf.Max(p.MouthSmile, _mouthLaugh.Count == 0 ? p.MouthLaugh * 0.9f : 0f) * smileScale);
            AddOrMax(_pending, _mouthLaugh, Mathf.Max(p.MouthLaugh, _mouthSmile.Count == 0 ? p.MouthSmile * .5f : 0f) * smileScale);
            AddOrMax(_pending, _mouthSad, p.MouthSad * exprScale);
            AddOrMax(_pending, _mouthAngry, p.MouthAngry * exprScale);
            AddOrMax(_pending, _mouthSurprise, p.MouthSurprise * exprScale);

            // Independent Left & Right Blink / Wink / Happy-eyes without double-closing eyelids
            float l = Mathf.Clamp01(p.BlinkL);
            float r = Mathf.Clamp01(p.BlinkR);
            float both = _eyeCloseBoth.Count > 0 ? Mathf.Min(l, r) : 0f;
            float remL = Mathf.Clamp01(l - both);
            float remR = Mathf.Clamp01(r - both);
            AddOrMax(_pending, _eyeCloseBoth, both);
            float half = _eyeHalf.Count == 0 ? p.EyeHalf * 0.5f : 0f;
            AddOrMax(_pending, _eyeCloseL, Mathf.Max(remL, half * (1f - both)));
            AddOrMax(_pending, _eyeCloseR, Mathf.Max(remR, half * (1f - both)));

            // If a rig lacks individual L/R close shapes (e.g. WuWa Camellya), fall back one-sided winks to E_Smile_L/R
            float happyL = Mathf.Max(p.EyeHappyL * (1f - l * 0.65f), _eyeCloseL.Count == 0 ? remL : 0f);
            float happyR = Mathf.Max(p.EyeHappyR * (1f - r * 0.65f), _eyeCloseR.Count == 0 ? remR : 0f);
            AddOrMax(_pending, _eyeHappyL, happyL);
            AddOrMax(_pending, _eyeHappyR, happyR);
            float lidOpen = 1f - Mathf.Max(l, r);
            AddOrMax(_pending, _eyeLowerLidUp, Mathf.Max(p.EyeHappyL, p.EyeHappyR) * lidOpen);
            AddOrMax(_pending, _eyeHalf, p.EyeHalf * lidOpen);
            AddOrMax(_pending, _eyeAngry, p.EyeAngry * lidOpen);
            AddOrMax(_pending, _eyeSad, p.EyeSad * lidOpen);
            AddOrMax(_pending, _eyeSurprise, p.EyeSurprise * lidOpen);

            // Eyebrows
            AddOrMax(_pending, _browHappy, p.BrowHappy);
            AddOrMax(_pending, _browAngry, p.BrowAngry);
            AddOrMax(_pending, _browSad, p.BrowSad);
            AddOrMax(_pending, _browUp, p.BrowUp);
            AddOrMax(_pending, _browDown, p.BrowDown);

            // Pupil / Eye Gaze blendshapes (e.g. WuWa Pupil_Up/Down/L/R)
            AddOrMax(_pending, _pupilUp, Mathf.Max(0f, p.LookY));
            AddOrMax(_pending, _pupilDown, Mathf.Max(0f, -p.LookY));
            AddOrMax(_pending, _pupilL, Mathf.Max(0f, -p.LookX));
            AddOrMax(_pending, _pupilR, Mathf.Max(0f, p.LookX));

            foreach (var kv in _pending)
                kv.Key.skin.SetBlendShapeWeight(kv.Key.index, kv.Value);
        }

        internal float MouthMotion
        {
            get
            {
                float max = 0f;
                void Scan(List<ShapeRef> list)
                {
                    for (int k = 0; k < list.Count; k++)
                    {
                        var r = list[k];
                        if (!r.Skin || !r.Skin.enabled || !r.Skin.gameObject.activeInHierarchy) continue;
                        float norm = r.Skin.GetBlendShapeWeight(r.Index) / Mathf.Max(0.001f, r.FrameWeight);
                        if (norm > max) max = norm;
                    }
                }
                Scan(_a); Scan(_largeA); Scan(_i); Scan(_u); Scan(_e); Scan(_o); Scan(_uo); Scan(_jaw);
                return max;
            }
        }
    }
}
