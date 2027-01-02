using System;
using System.IO;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ProSek.Viewer
{
    /// <summary>Still rendering is independent of the recorder, screen resolution and IMGUI.</summary>
    internal static class PhotoCapture
    {
        internal const int MaxSide = 8192, MaxPixels = 16777216;

        internal static bool ValidSize(int width, int height) => width >= 16 && height >= 16 &&
            width <= MaxSide && height <= MaxSide && width * height <= MaxPixels;

        internal static void Release(Object value)
        {
            if (!value) return;
            if (Application.isPlaying) Object.Destroy(value);
            else Object.DestroyImmediate(value);
        }

        internal static Material MaterialFor(string resource)
        {
            var shader = Resources.Load<Shader>(resource);
            if (!shader || !shader.isSupported) throw new InvalidOperationException(resource + " shader unavailable.");
            return new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
        }

        internal static string Save(Camera camera, Camera prop, int width, int height, bool alpha, string tag)
        {
            string dir = PjskRecorder.DefaultCapturesDirectory();
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, $"Photo_{tag}_{DateTime.Now:yyyyMMdd_HHmmss_fff}_{width}x{height}.png");
            var png = Encode(camera, prop, width, height, alpha);
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            file.Write(png, 0, png.Length);
            return path;
        }

        internal static byte[] Encode(Camera camera, Camera prop, int width, int height, bool alpha)
        {
            if (!camera || !ValidSize(width, height) || Math.Max(width, height) > SystemInfo.maxTextureSize)
                throw new ArgumentException("Unavailable camera or unsupported photo dimensions.");

            RenderTexture previous = RenderTexture.active, output = null;
            Texture2D pixels = null;
            try
            {
                output = RenderTexture.GetTemporary(width, height, alpha ? 0 : 24, RenderTextureFormat.ARGB32);
                // Unity allocates pooled render textures lazily. Calling Create twice can
                // report false for a valid lease. Validate the resulting surface before readback.
                if (!output || output.width != width || output.height != height)
                    throw new InvalidOperationException("Unable to allocate the requested photo size.");
                if (alpha) RenderMatte(camera, prop, output);
                else
                {
                    Render(camera, output);
                    if (prop && prop.isActiveAndEnabled) Render(prop, output);
                }
                RenderTexture.active = output;
                if (!output.IsCreated()) throw new InvalidOperationException("Photo render failed. Try a smaller size.");
                pixels = new Texture2D(width, height, alpha ? TextureFormat.RGBA32 : TextureFormat.RGB24, false);
                pixels.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                return pixels.EncodeToPNG();
            }
            finally
            {
                RenderTexture.active = previous;
                if (output) RenderTexture.ReleaseTemporary(output);
                Release(pixels);
            }
        }

        private static void Render(Camera camera, RenderTexture output)
        {
            var target = camera.targetTexture;
            var rect = camera.rect;
            var aspect = camera.aspect;
            var background = camera.backgroundColor;
            try
            {
                camera.targetTexture = output;
                camera.rect = new Rect(0, 0, 1, 1);
                camera.aspect = (float)output.width / output.height;
                camera.Render();
            }
            finally
            {
                camera.targetTexture = target;
                camera.rect = rect;
                camera.aspect = aspect;
                camera.backgroundColor = background;
            }
        }

        // CopyFrom copies camera settings, not scripts. Bypass the MV composite/flare/fade
        // passes: their nonlinear operations and emissive alpha cannot describe coverage.
        // Draw the original materials twice, so cutouts, outlines and soft edges all survive.
        private static void RenderMatte(Camera source, Camera prop, RenderTexture output)
        {
            var previous = RenderTexture.active;
            var go = new GameObject("Photo matte") { hideFlags = HideFlags.HideAndDontSave };
            RenderTexture black = null, white = null;
            Material matte = null;
            try
            {
                var camera = go.AddComponent<Camera>();
                camera.enabled = false;
                matte = MaterialFor("PhotoMatte");
                // Bound the two multisampled 4K plates; keep the scene's off/AA choice.
                int samples = source.allowMSAA ? Mathf.Clamp(QualitySettings.antiAliasing, 1, 4) : 1;
                if (output.width * output.height > 4096 * 2160) samples = 1;
                else if (output.width * output.height > 2560 * 1440) samples = Mathf.Min(samples, 2);
                var desc = new RenderTextureDescriptor(output.width, output.height, RenderTextureFormat.ARGB32, 24)
                {
                    msaaSamples = samples,
                    sRGB = QualitySettings.activeColorSpace == ColorSpace.Linear
                };
                desc.msaaSamples = SystemInfo.GetRenderTextureSupportedMSAASampleCount(desc);
                black = RenderTexture.GetTemporary(desc);
                white = RenderTexture.GetTemporary(desc);
                if (!black || !white || black.width != output.width || white.width != output.width ||
                    black.height != output.height || white.height != output.height)
                    throw new InvalidOperationException("Reduce the photo size.");
                DrawPlate(black, Color.clear);
                DrawPlate(white, new Color(1, 1, 1, 0));
                matte.SetTexture("_White", white);
                Graphics.Blit(black, output, matte);

                void DrawPlate(RenderTexture plate, Color background)
                {
                    Copy(source);
                    camera.clearFlags = CameraClearFlags.SolidColor;
                    camera.backgroundColor = background;
                    Render(camera, plate);
                    if (!prop || !prop.isActiveAndEnabled) return;
                    Copy(prop);
                    Render(camera, plate);
                }
                void Copy(Camera from)
                {
                    camera.CopyFrom(from);
                    camera.enabled = false;
                    camera.allowHDR = false;
                    camera.allowDynamicResolution = false;
                    camera.depthTextureMode = DepthTextureMode.None;
                    camera.transform.SetPositionAndRotation(from.transform.position, from.transform.rotation);
                    camera.ResetWorldToCameraMatrix();
                    camera.ResetCullingMatrix();
                }
            }
            finally
            {
                RenderTexture.active = previous;
                if (black) RenderTexture.ReleaseTemporary(black);
                if (white) RenderTexture.ReleaseTemporary(white);
                Release(matte);
                Release(go);
            }
        }
    }
}
