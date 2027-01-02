#if UNITY_EDITOR
using UnityEngine;
using Object = UnityEngine.Object;
using static ProSek.Viewer.ViewerFeatureChecks;

namespace ProSek.Viewer
{
    public partial class LivePvPlayer
    {
        // An isolated layer, generated geometry and a silent clock; no bundle or capture files.
        internal static void CheckPhotoMode()
        {
            Require(PhotoCapture.ValidSize(3840, 2160) && PhotoCapture.ValidSize(1080, 1920) &&
                !PhotoCapture.ValidSize(8192, 8192) && !PhotoCapture.ValidSize(-1, 300), "photo size limits");
            var root = new GameObject("Photo fixture") { hideFlags = HideFlags.HideAndDontSave };
            var player = root.AddComponent<LivePvPlayer>();
            var camera = player._camera = root.AddComponent<Camera>();
            var light = root.AddComponent<Light>();
            var pixel = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            var previous = RenderTexture.active;
            bool fog = RenderSettings.fog;
            Color ambient = PjskMaterialRemap.AmbientColor;
            Material material = null;
            Texture2D soft = null;
            try
            {
                RenderSettings.fog = false;
                camera.enabled = false;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.blue;
                camera.cullingMask = 1 << 28;
                camera.allowMSAA = false;
                camera.fieldOfView = 52;
                camera.aspect = 1.25f;
                light.intensity = 1.4f;
                player.IsLoaded = player.IsPlaying = true;
                player.CameraTime = 1.25;
                player._performanceEnd = 10;
                GameObject Quad(string label, float x)
                {
                    var go = GameObject.CreatePrimitive(PrimitiveType.Quad);
                    go.layer = 28;
                    go.name = label;
                    go.transform.SetParent(root.transform, false);
                    go.transform.localPosition = new Vector3(x, 0, 3);
                    return go;
                }
                var stage = player._stageRoot = Quad("Backdrop", -1);
                var hidden = Quad("Already hidden", 1).GetComponent<Renderer>();
                hidden.transform.SetParent(stage.transform, true);
                hidden.forceRenderingOff = true;
                var actor = Quad("Actor", 0).GetComponent<Renderer>();
                var shader = Shader.Find("Unlit/Color");
                Require(shader, "photo opaque test shader");
                actor.sharedMaterial = material = new Material(shader) { color = new Color(.8f, .2f, .1f, 0f) };
                using (var photo = new PhotoSession(camera, player, null, light))
                {
                    photo.Begin();
                    Require(player.FreeView && !player.IsPlaying, "photo director takeover and pause");
                    photo.Frame(new Rect(.1f, 0, .4f, 1), .5625f);
                    photo.SetStageHidden(true);
                    Require(stage.GetComponent<Renderer>().forceRenderingOff, "photo hide stage");
                    photo.SetBackground(PhotoBackground.Skybox);
                    Require(camera.clearFlags == CameraClearFlags.Skybox && camera.GetComponent<Skybox>().material, "photo skybox");
                    photo.SetBackground(PhotoBackground.Alpha);
                    var png = PhotoCapture.Encode(camera, null, 90, 160, true);
                    Require(pixel.LoadImage(png) && pixel.width == 90 && pixel.height == 160 && png[25] == 6, "portrait RGBA PNG");
                    Color center = pixel.GetPixel(45, 80);
                    Require(center.a > .99f && center.r > .6f && pixel.GetPixel(1, 1).a < .01f, "alpha ignores glow channel");
                    Require(RenderTexture.active == previous && camera.targetTexture == null && camera.aspect == .5625f,
                        "photo capture restores render targets and framing");
                    var translucent = Shader.Find("Unlit/Transparent");
                    Require(translucent, "photo alpha test shader");
                    material.shader = translucent;
                    soft = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                    soft.SetPixel(0, 0, new Color(1, .5f, .25f, .5f));
                    soft.Apply();
                    material.mainTexture = soft;
                    Require(pixel.LoadImage(PhotoCapture.Encode(camera, null, 90, 160, true)), "translucent matte decode");
                    center = pixel.GetPixel(45, 80);
                    Require(Mathf.Abs(center.a - .5f) < .04f && center.r > .91f && pixel.GetPixel(0, 0).a < .01f,
                        "soft edge recovered and unpremultiplied");
                    photo.Solid = new Color(0, 1, 0, 0);
                    photo.SetBackground(PhotoBackground.Solid);
                    var solid = PhotoCapture.Encode(camera, null, 160, 90, false);
                    Require(pixel.LoadImage(solid) && pixel.GetPixel(2, 2).g > .98f && solid[25] == 2, "solid RGB PNG");
                    if (SystemInfo.maxTextureSize >= 3840)
                    {
                        // PNG IHDR dimensions are big-endian. No second 4K allocation for decoding.
                        byte[] uhd = PhotoCapture.Encode(camera, null, 3840, 2160, false);
                        Require(uhd[18] == 15 && uhd[19] == 0 && uhd[22] == 8 && uhd[23] == 112, "4K photo dimensions");
                    }
                    photo.SetShot(new Pose(Vector3.up * 3, Quaternion.Euler(0, 0, 28)), 67);
                    light.intensity = 2;
                    PjskMaterialRemap.Ambient = .2f;
                }
                Require(player.IsPlaying && !player.FreeView && player.CameraTime == 1.25, "photo resume at original time");
                Require(camera.transform.position == Vector3.zero && camera.transform.rotation == Quaternion.identity &&
                    Mathf.Approximately(camera.fieldOfView, 52) && camera.rect == new Rect(0, 0, 1, 1) && camera.aspect == 1.25f &&
                    camera.backgroundColor == Color.blue && camera.clearFlags == CameraClearFlags.SolidColor && !camera.GetComponent<Skybox>(),
                    "photo camera and sky restoration");
                Require(!stage.GetComponent<Renderer>().forceRenderingOff && hidden.forceRenderingOff && actor.sharedMaterial == material &&
                    light.intensity == 1.4f && PjskMaterialRemap.AmbientColor == ambient, "photo light, material and visibility restore");
                player.Pause();
                player.SetFreeView(true);
                player.SetViewPose(Vector3.up, Quaternion.Euler(2, 5, 7), 37);
                using (var photo = new PhotoSession(camera, player, null, light))
                {
                    photo.Begin();
                    photo.SetShot(new Pose(Vector3.one * 5, Quaternion.identity), 90);
                }
                Require(!player.IsPlaying && player.FreeView && camera.transform.position == Vector3.up &&
                    Mathf.Approximately(camera.fieldOfView, 37), "cancel preserves paused manual camera");
            }
            finally
            {
                RenderTexture.active = previous;
                Object.DestroyImmediate(pixel);
                Object.DestroyImmediate(root);
                if (material) Object.DestroyImmediate(material);
                if (soft) Object.DestroyImmediate(soft);
                PjskMaterialRemap.AmbientColor = ambient;
                RenderSettings.fog = fog;
            }
        }
    }
}
#endif
