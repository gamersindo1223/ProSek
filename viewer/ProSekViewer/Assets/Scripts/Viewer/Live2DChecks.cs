#if UNITY_EDITOR
using System;
using System.IO;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace ProSek.Viewer
{
    public partial class Live2DViewer
    {
        // No moc, native plugin, audio device or files required. Exercise the
        // actual shader too when running the viewer suite with a graphics device.
        internal static void RunCubismChecks()
        {
            static void Check(bool ok, string what)
            {
                if (!ok) throw new InvalidOperationException("Cubism check: " + what);
            }
            static bool Near(float a, float b) => Mathf.Abs(a - b) < 0.0001f;
            var table = Marshal.AllocHGlobal(2 * IntPtr.Size);
            var row = Marshal.AllocHGlobal(4 * sizeof(int));
            try
            {
                Marshal.WriteIntPtr(table, IntPtr.Size, row);
                Marshal.Copy(new[] { 3, 0, 3, -1 }, 0, row, 4);
                var set = ReadMaskSet(table, 1, 4, 5);
                Check(set.Length == 2 && set[0] == 0 && set[1] == 3, "mask indices and deduplication");
                Check(ReadMaskSet(table, 1, 6, 5).Length == 0, "mask count guard");
                Check(ReadMaskSet(table, 5, 2, 5).Length == 0, "mask row guard");
            }
            finally { Marshal.FreeHGlobal(row); Marshal.FreeHGlobal(table); }
            var map = MaskTransform(new Vector2(-3, 4), new Vector2(1, 6));
            Check(Near(-3 * map.x + map.z, 0) && Near(6 * map.y + map.w, 1), "clip projection");
            var broad = new Bounds(Vector3.zero, new Vector3(20, 10, 0));
            var detail = new Bounds(new Vector3(2, -1, 0), new Vector3(2, 1, 0));
            Check(MaskWindow(broad, detail, 100, out var crop) && Near(crop.x + crop.z, 0.01f) &&
                Near(3 * crop.x + crop.z, 0.99f) && Near(-crop.y + crop.w, 0.5f), "target crop and one-texel inset");
            Check(!MaskWindow(broad, new Bounds(Vector3.right * 20, Vector3.one), 100, out _) &&
                !MaskWindow(broad, default, 100, out _), "disjoint and zero-area masks");

            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null) CheckMaskPixels();

            string[] eyes = { "Eye" }, lips = { "Jaw" };
            var pose = new Pose(new[] { "X", "Tail", "Eye", "Jaw" }, new[] { -2f, -2f, 0f, 0f },
                new[] { 2f, 2f, 1f, 1f }, new[] { 0f, 0f, 1f, 0f }, new[] { "Sleeve" }, new[] { 1f });
            var motion = new Motion(@"{""Meta"":{""Duration"":4,""Loop"":true},""Curves"":[
                {""Target"":""Parameter"",""Id"":""X"",""Segments"":[0,0,0,1,1,1,1.1,1,1.4,2,2,2,2,3,1,3,4,0]},
                {""Target"":""Model"",""Id"":""LipSync"",""Segments"":[0,0.7]},
                {""Target"":""Parameter"",""Id"":""Eye"",""Segments"":[0,0.8]},
                {""Target"":""Model"",""Id"":""EyeBlink"",""Segments"":[0,0.5]},
                {""Target"":""PartOpacity"",""Id"":""Sleeve"",""Segments"":[0,0.25]}]}", pose, eyes, lips);
            motion.Apply(pose, 0.5f);
            Check(Near(pose.Values[0], 0.5f) && motion.Loop && motion.Duration == 4, "linear motion");
            Check(Near(pose.Values[2], 0.4f) && Near(pose.Values[3], 0.7f) && Near(pose.Parts[0], 0.25f), "groups and parts");
            motion.Apply(pose, 1.3125f);
            Check(Near(pose.Values[0], 1.5f), "nonuniform Bezier");
            motion.Apply(pose, 2.5f);
            Check(pose.Values[0] == 2, "step");
            motion.Apply(pose, 3.5f);
            Check(pose.Values[0] == 0, "inverse step");
            bool rejected = false;
            try { new Curve { Id = "X", Segments = new[] { 0f, 1f, 1f, 2f } }.Validate(); }
            catch (InvalidDataException) { rejected = true; }
            Check(rejected, "truncated Bezier");

            var faded = new Motion(@"{""Meta"":{""Duration"":2,""FadeInTime"":1,""FadeOutTime"":1},""Curves"":[
                {""Target"":""Parameter"",""Id"":""X"",""Segments"":[0,2]},
                {""Target"":""Parameter"",""Id"":""Tail"",""FadeInTime"":0,""FadeOutTime"":0.5,""Segments"":[0,-1]},
                {""Target"":""Model"",""Id"":""EyeBlink"",""Segments"":[0,0.4]},
                {""Target"":""Parameter"",""Id"":""Eye"",""Segments"":[0,1.5]},
                {""Target"":""Model"",""Id"":""LipSync"",""Segments"":[0,0.8]},
                {""Target"":""Model"",""Id"":""Opacity"",""FadeInTime"":-1,""Segments"":[0,0.6]},
                {""Target"":""PartOpacity"",""Id"":""Sleeve"",""Segments"":[0,0]}]}", pose, new[] { "Eye", "Eye" }, lips);
            faded.Apply(pose, 0.5);
            Check(Near(pose.Values[0], 1) && Near(pose.Values[1], -1), "inherit vs zero curve fade");
            Check(Near(pose.Values[2], 0.8f) && Near(pose.Values[3], 0.4f), "single group fade before clamping");
            Check(Near(pose.Opacity, 0.8f) && Near(pose.Parts[0], 0.5f), "model and part fades");
            faded.Apply(pose, 1.75);
            Check(Near(pose.Values[0], 0.2928932f) && Near(pose.Values[1], -0.5f), "cosine and per-track release");
            faded.Apply(pose, 2);
            Check(pose.Values[0] == 0 && pose.Values[2] == 1 && pose.Parts[0] == 1, "end at rest");

            const string loopJson = @"{""Meta"":{""Duration"":1,""Fps"":4,""Loop"":true,""FadeInTime"":0.5,
                ""FadeOutTime"":1,""AreBeziersRestricted"":true},""Curves"":[
                {""Target"":""Parameter"",""Id"":""X"",""Segments"":[0,0,0,1,2]},
                {""Target"":""Parameter"",""Id"":""Tail"",""Segments"":[0,-1,2,1,1]},
                {""Target"":""Parameter"",""Id"":""Eye"",""Segments"":[0,0,0,0.5,0.5,3,1,1]},
                {""Target"":""Parameter"",""Id"":""Jaw"",""Segments"":[0,0,1,0.1,0,0.4,1,1,1]}]}";
            var loop = new Motion(loopJson, pose, eyes, lips);
            loop.Apply(pose, 0.5);
            Check(Near(pose.Values[3], 0.5f), "restricted Bezier uses normalized time");
            loop.Apply(pose, 1.125);
            Check(Near(pose.Values[0], 1) && pose.Values[1] == 1 && pose.Values[2] == 0, "linear, step and inverse loop seam");
            loop.Apply(pose, 2.625);
            Check(Near(pose.Values[0], 0.25f), "loop consumes last frame and fades only on entry");
            loop.Apply(pose, 1, false);
            Check(pose.Values[0] == 0, "non-loop override honors authored end and fade");
            var catalog = ReadMotionFiles(@"{""FileReferences"":{""Motions"":{
                ""Group A"":[{""File"":""clips/short.motion3.json"",""FadeInTime"":0}, {""File"":""a/long.motion3.json""}],
                ""GroupB"":[{""File"":""b/long.motion3.json"",""FadeOutTime"":0}]}}}");
            Check(catalog["Long.motion3"] == null, "no ambiguous group match");
            var embedded = new Motion(loopJson, pose, eyes, lips, catalog["short.motion3"]);
            embedded.Apply(pose, 0.25);
            Check(Near(pose.Values[0], 0.5f), "embedded model3 fade overrides motion meta");
            loop.Apply(pose, 0.25);
            Check(Near(pose.Values[0], 0.25f), "standalone timing remains independent");

            var expression = new Expression(@"{""Parameters"":[{""Id"":""X"",""Value"":1,""Blend"":""Add""},
                {""Id"":""Eye"",""Value"":0.5,""Blend"":""Multiply""},{""Id"":""Jaw"",""Value"":1,""Blend"":""Overwrite""}]}", pose);
            pose.Reset();
            expression.Apply(pose, 0.5f);
            Check(Near(pose.Values[0], 0.5f) && Near(pose.Values[2], 0.75f) && Near(pose.Values[3], 0.5f), "expression mix");
            var physics = new Dynamics(@"{""PhysicsSettings"":[{""Normalization"":{
                ""Position"":{""Minimum"":-1,""Maximum"":1},""Angle"":{""Minimum"":-30,""Maximum"":30}},
                ""Input"":[{""Source"":{""Id"":""X""},""Weight"":100,""Type"":""X"",""Reflect"":true}],
                ""Output"":[{""Destination"":{""Id"":""Tail""},""Weight"":100,""Scale"":1,""Type"":""X"",""VertexIndex"":1}],
                ""Vertices"":[{}, {""Position"":{""Y"":1},""Radius"":1,""Delay"":0.5,""Mobility"":0.7,""Acceleration"":1}]}]}", pose);
            physics.Apply(pose, 1f / 30f);
            float swing = pose.Values[1];
            physics.Reset();
            physics.Apply(pose, 1f / 30f);
            Check(swing < 0 && Near(swing, pose.Values[1]), "driven physics and reset");
            Check(VoiceLevel(new float[8]) == 0 && VoiceLevel(new[] { -0.5f, 0.5f }) == 1, "lip envelope");

            var go = new GameObject("Synthetic Cubism input") { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                var viewer = go.AddComponent<Live2DViewer>();
                viewer._pose = pose;
                Check(!viewer.SetParameter("Missing", 1) && !viewer.SetParameter("X", float.NaN), "reject invalid inputs");
                Check(viewer.SetParameter("X", 8), "authored override");
                viewer.ApplyOverrides();
                Check(pose.Values[0] == 2, "clamped override");
                viewer.ClearParameters();
                pose.Reset();
                viewer.ApplyOverrides();
                Check(pose.Values[0] == 0 && pose.Parts[0] == 1, "reset without accumulation");

                viewer.ReadGroups(new Model3File { Groups = new[] {
                    new Group { Target = "Part", Name = "EyeBlink", Id = "X" },
                    new Group { Target = "Parameter", Name = "EyeBlink", Ids = eyes },
                    new Group { Name = "LipSync", Id = "Jaw" } } });
                Check(viewer._eyeBlinkIds.Length == 1 && viewer._eyeBlinkIds[0] == "Eye" && viewer.HasMouth, "parameter groups only");
                viewer.LoadData("fade.exp3.json", @"{""FadeInTime"":0.5,""FadeOutTime"":0.4,
                    ""Parameters"":[{""Id"":""X"",""Value"":2,""Blend"":""Overwrite""}]}");
                viewer.ExpressionWeight = 0.8f;
                viewer.EvaluatePose(0.25f);
                Check(Near(pose.Values[0], 0.8f), "expression attack and slider weight");
                viewer.ClearExpression();
                viewer.EvaluatePose(0.2f);
                Check(Near(pose.Values[0], 0.4f), "expression release starts at actual weight");
                viewer.EvaluatePose(0.2f);
                Check(pose.Values[0] == 0, "expression release ends at base");

                viewer._physics = physics;
                viewer.PhysicsEnabled = true;
                viewer.LoadData("sample.motion3.json", loopJson);
                viewer.EvaluatePose(0.1f);
                Check(viewer.Playhead == 0 && Near(viewer.Duration, 1.25f), "first frame and loop duration");
                viewer.Seek(0.5f);
                viewer.EvaluatePose(0.7f);
                float sought = pose.Values[1];
                Check(viewer.Playhead == 0.5f && Near(pose.Values[0], 1) && Near(sought, -0.0501582f), "seek with 15-tick dynamic pre-roll");
                viewer.Playing = false;
                viewer.EvaluatePose(0.5f);
                Check(Near(sought, pose.Values[1]), "pause freezes motion-driven physics");
                viewer.Seek(0);
                viewer.EvaluatePose(0);
                viewer.Playing = true;
                for (int i = 0; i < 5; i++) viewer.EvaluatePose(0.1f);
                Check(Near(sought, pose.Values[1]), "physics independent of frame subdivision");
                viewer.EvaluatePose(0.4f);
                viewer.Seek(0.5f);
                viewer.Seek(float.NaN);
                viewer.EvaluatePose(0.015f);
                Check(Near(sought, pose.Values[1]) && Near(viewer.Playhead, 0.5f), "backward re-seek and nonfinite guard");
                viewer.SetManual(1, -9);
                viewer.SetManual(1, float.NaN);
                Check(viewer.Current(1) == -2 && viewer.SetParameter("Tail", 0.75f), "manual clamp and valid track");
                viewer.EvaluatePose(0.1f);
                Check(Near(pose.Values[1], 0.75f), "authored input wins over manual and dynamics");
                viewer.ResetManual();
                viewer.ClearParameters();
                viewer.Loop = false;
                viewer.Seek(0.9f);
                viewer.EvaluatePose(0);
                viewer.EvaluatePose(0.2f);
                Check(!viewer.Playing && viewer.Playhead == 1 && viewer.Duration == 1 && pose.Values[0] == 0, "stop at authored end");
            }
            finally { DestroyImmediate(go); }
        }

        private static void CheckMaskPixels()
        {
            var shader = Shader.Find(ProSek.Generated.PjskGeneratedConfig.Live2DSubstituteShader);
            if (!shader || !shader.isSupported) throw new InvalidOperationException("Cubism check: missing shader");
            var saved = RenderTexture.active;
            bool srgb = GL.sRGBWrite;
            var atlas = RenderTexture.GetTemporary(32, 16, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            var result = RenderTexture.GetTemporary(4, 4, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            var source = new Texture2D(1, 1, TextureFormat.RGBA32, false, true);
            var pixel = new Texture2D(1, 1, TextureFormat.RGBA32, false, true);
            var material = new Material(shader);
            var mesh = new Mesh();
            using var cmd = new CommandBuffer { name = "Synthetic mask overlap" };
            try
            {
                GL.sRGBWrite = false;
                source.SetPixel(0, 0, new Color(1, 1, 1, 0.5f));
                source.Apply();
                mesh.vertices = new[] { new Vector3(-4, -4), new Vector3(-4, 4), new Vector3(4, 4), new Vector3(4, -4) };
                mesh.uv = new[] { Vector2.zero, Vector2.up, Vector2.one, Vector2.right };
                mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
                material.mainTexture = source;
                material.SetFloat(MaskMode, 2);
                material.SetVector(MaskUV, new Vector4(0.5f, 0.5f, 0.5f, 0.5f));
                material.SetVector(MaskTile, new Vector4(12f / 32, 12f / 16, 2f / 32, 2f / 16));
                cmd.SetRenderTarget(atlas);
                cmd.ClearRenderTarget(false, true, Color.clear);
                cmd.DrawMesh(mesh, Matrix4x4.identity, material, 0, 0);
                cmd.DrawMesh(mesh, Matrix4x4.identity, material, 0, 0);
                Graphics.ExecuteCommandBuffer(cmd);

                Color Read(RenderTexture rt, int x, int y)
                {
                    RenderTexture.active = rt;
                    pixel.ReadPixels(new Rect(x, y, 1, 1), 0, 0, false);
                    return pixel.GetPixel(0, 0);
                }
                if (Mathf.Abs(Read(atlas, 8, 8).r - 0.75f) > 0.015f || Read(atlas, 24, 8).r > 0.01f)
                    throw new InvalidOperationException("Cubism check: alpha union or spill across mask tiles");

                // Replace the destination so the readback measures fragment alpha,
                // not the contents of the pooled target.
                material.mainTexture = Texture2D.whiteTexture;
                material.SetFloat("_DstBlend", (float)BlendMode.Zero);
                material.SetTexture("_MaskTex", atlas);
                float Sample(float mode, float x)
                {
                    material.SetFloat(MaskMode, mode);
                    material.SetVector(MaskUV, new Vector4(0, 0, x, 0.5f));
                    Graphics.Blit(Texture2D.whiteTexture, result, material, 0);
                    return Read(result, 2, 2).a;
                }
                if (Mathf.Abs(Sample(1, 0.5f) - 0.75f) > 0.015f || Mathf.Abs(Sample(-1, 0.5f) - 0.25f) > 0.015f ||
                    Sample(1, -0.1f) > 0.01f || Sample(-1, -0.1f) < 0.99f)
                    throw new InvalidOperationException("Cubism check: normal/inverted mask sampling");
            }
            finally
            {
                RenderTexture.active = saved;
                GL.sRGBWrite = srgb;
                RenderTexture.ReleaseTemporary(atlas);
                RenderTexture.ReleaseTemporary(result);
                DestroyImmediate(material);
                DestroyImmediate(mesh);
                DestroyImmediate(source);
                DestroyImmediate(pixel);
            }
        }
    }
}
#endif
