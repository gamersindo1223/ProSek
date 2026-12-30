using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ProSek.Viewer
{
    internal sealed partial class ModelCast
    {
        // Scan only known portrait directories once, not every root × extension for every model.
        internal sealed class PortraitIndex
        {
            readonly Dictionary<string, string> _paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            readonly string _game;

            internal PortraitIndex(string game, IEnumerable<string> roots)
            {
                _game = game;
                foreach (string root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
                foreach (string sub in new[] { "portraits-v3", "portraits-v2", "portraits" })
                {
                    try
                    {
                        var dir = new DirectoryInfo(Path.Combine(root, sub));
                        if (!dir.Exists || (dir.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        foreach (var file in dir.EnumerateFiles().Take(8192))
                        {
                            string ext = file.Extension.ToLowerInvariant();
                            if (ext != ".png" && ext != ".rgba" && ext != ".jpg") continue;
                            if ((file.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                            if (ext == ".rgba" ? file.Length != PortraitSize * PortraitSize * 4 : file.Length <= 0 || file.Length > (4 << 20)) continue;
                            _paths.TryAdd(Path.GetFileNameWithoutExtension(file.Name), file.FullName);
                        }
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }

            internal string Find(string id, string manifest = null)
            {
                if (_paths.Count == 0) return null;
                if (!string.IsNullOrEmpty(id) && (_paths.TryGetValue(CharacterImport.ModelId(id), out var portrait) ||
                    _paths.TryGetValue(id, out portrait))) return portrait;
                // The original sample cache hashes the local slot name, not the package's catalog ID.
                if (manifest == null) return null;
                string folder = Path.GetFileName(Path.GetDirectoryName(manifest));
                if (string.IsNullOrEmpty(folder)) return null;
                return _paths.TryGetValue(CharacterImport.ModelId("local_" + _game + "_" + folder), out var legacy) ? legacy : null;
            }
        }

        readonly HashSet<Pick> _failedPreviews = new HashSet<Pick>();
        CancellationTokenSource _previewJob;
        CharacterGroup _visibleMissing;
        float _nextPreview;
        string _previewName;
        string _previewPause;

        // A bad disk hit must not permanently mask another variant or block regeneration.
        internal static bool UsableCutout(byte[] rgba)
        {
            int visible = 0, colored = 0;
            for (int i = 0; i + 3 < rgba.Length; i += 4)
            {
                if (rgba[i + 3] < 32) continue;
                visible++;
                if (Math.Min(rgba[i], Math.Min(rgba[i + 1], rgba[i + 2])) < 248) colored++;
            }
            return visible >= rgba.Length / 100 && colored > visible / 10;
        }

        void DrawCharacterPortrait(CharacterGroup group, Pick outfit = null)
        {
            Rect rect = GUILayoutUtility.GetRect(32, 32, GUILayout.ExpandWidth(false));
            if (Event.current.type != EventType.Repaint) return;
            float y = GUIUtility.GUIToScreenPoint(rect.position).y;
            if (y < -32 || y > Screen.height) return;
            var image = ResolvePortrait(group, outfit);
            if (image) GUI.DrawTexture(rect, image, ScaleMode.ScaleToFit);
            else if (group.Portrait == null && _visibleMissing == null && NextPick(group) != null)
                _visibleMissing = group;
        }

        static void EnsurePortraitDir(string dir)
        {
            for (var parent = new DirectoryInfo(dir); parent != null; parent = parent.Parent)
                if (parent.Exists && (parent.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Linked portrait directory.");
            Directory.CreateDirectory(dir);
        }

        static void PublishPortrait(string path, byte[] data)
        {
            EnsurePortraitDir(Path.GetDirectoryName(path));
            if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Linked portrait file.");
            string tmp = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                using (var file = File.Open(tmp, FileMode.CreateNew, FileAccess.Write)) file.Write(data, 0, data.Length);
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }

        // Native art keeps its original resolution. Also publish a bottom-up Unity RGBA32
        // thumbnail for consumers that know only UmaViewer's catalog or local sample key.
        readonly HashSet<string> _sharedImages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Texture2D SharePortrait(Pick pick, string source, Texture2D image)
        {
            if (!image || string.IsNullOrEmpty(pick.CatalogId) || !_sharedImages.Add(pick.GameKey + ":" + pick.CatalogId + ":" + source)) return image;
            try
            {
                string dir = CharacterImport.PortraitDir(pick.GameKey);
                string name = CharacterImport.ModelId(pick.CatalogId);
                string path = Path.Combine(dir, name + ".rgba");
                string folder = pick.Gmdl ? Path.GetFileName(Path.GetDirectoryName(pick.Key)) : null;
                string alias = !string.IsNullOrEmpty(folder) && !name.Equals(folder, StringComparison.OrdinalIgnoreCase)
                    ? Path.Combine(dir, CharacterImport.ModelId("local_" + pick.GameKey + "_" + folder) + ".rgba") : null;
                bool Needed(string dest) => dest != null && !dest.Equals(source, StringComparison.OrdinalIgnoreCase) &&
                    (!File.Exists(dest) || new FileInfo(dest).Length != PortraitSize * PortraitSize * 4 ||
                     (source == pick.NativeIcon && File.GetLastWriteTimeUtc(source) > File.GetLastWriteTimeUtc(dest)));
                if (!Needed(path) && !Needed(alias)) return image;
                byte[] pixels;
                if (source.EndsWith(".rgba", StringComparison.OrdinalIgnoreCase)) pixels = File.ReadAllBytes(source);
                else
                {
                    var previous = RenderTexture.active;
                    var rt = RenderTexture.GetTemporary(PortraitSize, PortraitSize, 0, RenderTextureFormat.ARGB32);
                    var copy = new Texture2D(PortraitSize, PortraitSize, TextureFormat.RGBA32, false);
                    try
                    {
                        Graphics.Blit(image, rt);
                        RenderTexture.active = rt;
                        copy.ReadPixels(new Rect(0, 0, PortraitSize, PortraitSize), 0, 0, false);
                        pixels = copy.GetRawTextureData();
                    }
                    finally
                    {
                        RenderTexture.active = previous;
                        RenderTexture.ReleaseTemporary(rt);
                        Object.Destroy(copy);
                    }
                }
                if (pixels.Length == PortraitSize * PortraitSize * 4 && UsableCutout(pixels))
                {
                    if (Needed(path)) PublishPortrait(path, pixels);
                    if (Needed(alias)) PublishPortrait(alias, pixels);
                }
            }
            catch (Exception e) { Debug.LogWarning("[ProSek] Cannot share portrait: " + e.Message); }
            return image;
        }

        Texture2D ResolvePortrait(CharacterGroup group, Pick outfit = null, bool force = false)
        {
            Texture2D Load(Pick pick)
            {
                if (pick == null) return null;
                if (pick.NativeIcon != null)
                {
                    var native = GetRgbaPortrait(pick.NativeIcon, force);
                    if (native || !_rgbaPortraits.ContainsKey(pick.NativeIcon)) return SharePortrait(pick, pick.NativeIcon, native);
                    pick.NativeIcon = null;
                }
                if (pick.PortraitPath == null) return null;
                var cached = GetRgbaPortrait(pick.PortraitPath, force);
                if (!cached && _rgbaPortraits.ContainsKey(pick.PortraitPath)) pick.PortraitPath = null;
                return SharePortrait(pick, pick.PortraitPath, cached);
            }
            if (outfit != null)
            {
                var image = Load(outfit);
                if (image) return image;
            }
            while (group.Portrait != null)
            {
                var pick = group.Portrait;
                var image = Load(pick);
                if (image || pick.NativeIcon != null || pick.PortraitPath != null) return image;
                group.Portrait = BestPortrait(group);
            }
            return null;
        }

        static Pick BestPortrait(CharacterGroup group) => group.Outfits.FirstOrDefault(o => o.NativeIcon != null)
            ?? group.Outfits.FirstOrDefault(o => o.PortraitPath != null);

        Pick NextPick(CharacterGroup group)
        {
            foreach (var pick in group.Outfits)
                if (!_failedPreviews.Contains(pick) && !string.IsNullOrEmpty(pick.CatalogId) &&
                    (pick.NeedsImport || pick.Gmdl)) return pick;
            return null;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MemoryStatus
        {
            public uint Length, Load;
            public ulong TotalPhysical, FreePhysical, TotalCommit, FreeCommit, TotalVirtual, FreeVirtual, FreeExtended;
        }
        [DllImport("kernel32.dll")]
        static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

        static string PreviewPauseReason(string cache, bool importing)
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null) return "graphics disabled";
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return "requires Windows";
            var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
            if (!GlobalMemoryStatusEx(ref memory)) return "memory status unavailable";
            if ((memory.FreePhysical >> 20) < (importing ? 1800UL : 900UL)) return "low physical memory";
            if ((memory.FreeCommit >> 20) < (importing ? 2200UL : 1200UL)) return "low virtual memory";
            if (new DriveInfo(Path.GetPathRoot(cache)).AvailableFreeSpace < (importing ? 1L << 30 : 64L << 20)) return "low disk space";
            return null;
        }

        bool _wuwaIconsChecked;

        // Request the roster on first use of the tab, including rows with old model previews.
        async Task LoadWuWaIcons(List<CharacterGroup> groups, bool cachedOnly = false)
        {
            if (_wuwaIconsChecked) return;
            _wuwaIconsChecked = true;
            if (!_dataPaths.TryGetValue("wuwa", out string data) || !CharacterImport.IsGameInstall("wuwa", data)) return;
            using var request = new CancellationTokenSource();
            _previewJob = request;
            _previewName = "WuWa roster";
            _previewPause = null;
            try
            {
                string tools = CharacterImport.ToolsDir;
                string roster = await Task.Run(() => CharacterImport.WuWaRoster(data));
                request.Token.ThrowIfCancellationRequested();
                bool hit = CharacterImport.HasRoster(roster);
                if (!hit)
                {
                    if (cachedOnly || !CharacterImport.HasReader("wuwa")) return;
                    _previewPause = PreviewPauseReason(roster, true);
                    if (_previewPause != null) { _wuwaIconsChecked = false; return; }
                    await Task.Run(() => CharacterImport.PrepareRoster(tools, data, roster, request.Token));
                }
                request.Token.ThrowIfCancellationRequested();
                var icons = new CharacterIcons("wuwa", new[] { roster });
                int matched = 0;
                foreach (var group in groups)
                {
                    bool found = false;
                    foreach (var pick in group.Outfits)
                    {
                        string path = icons.Find(pick.CatalogId, pick.VariantName, pick.CharacterName);
                        if (path == null) continue;
                        pick.NativeIcon ??= path;
                        found = true;
                    }
                    if (found) { group.Portrait = BestPortrait(group); matched++; }
                }
                Debug.Log($"[ProSek] WuWa roster {(hit ? "cache hit" : "extracted")}: {matched}/{groups.Count} groups");
            }
            catch (OperationCanceledException) { _wuwaIconsChecked = false; }
            catch (Exception e) { Debug.LogWarning("[ProSek] WuWa roster unavailable: " + e.Message); }
            finally
            {
                _previewJob = null;
                _previewName = null;
                _nextPreview = Time.unscaledTime + (_previewPause == null ? .45f : 4f);
            }
        }

        // Called from Update, never Layout/Repaint. One reader at a time; user imports preempt previews.
        internal void TickPortraits(bool active)
        {
            if (!active || !_initialized || _modalOpen || IsImporting || IsIndexingGenshin ||
                !_groupsByGame.TryGetValue(_activeGameKey, out var groups) || CharacterImport.GameId(_activeGameKey) == null)
            {
                _previewJob?.Cancel();
                _previewPause = null;
                _visibleMissing = null;
                return;
            }
            if (_previewJob != null || Time.unscaledTime < _nextPreview) return;
            if (_activeGameKey == "wuwa" && !_wuwaIconsChecked) { _ = LoadWuWaIcons(groups); return; }
            _nextPreview = Time.unscaledTime + .5f;
            var group = _visibleMissing;
            _visibleMissing = null;
            if (group == null || group.Portrait != null || !groups.Contains(group) || NextPick(group) == null)
                group = groups.FirstOrDefault(g => g.Portrait == null && NextPick(g) != null);
            if (group == null) { _previewPause = null; return; }
            _ = MakePortrait(group, NextPick(group));
        }

        // Shared caches can supply a pose without promoting the entry to a prepared dancer.
        static string CachedPreviewModel(Pick pick)
        {
            if (!pick.NeedsImport) return Path.Combine(pick.Root, pick.Key);
            string hash = CharacterImport.ModelId(pick.CatalogId);
            foreach (var root in (pick.PreviewRoots ?? Array.Empty<string>()).Prepend(CharacterImport.CacheDir(pick.GameKey)))
            {
                try
                {
                    var folder = new DirectoryInfo(Path.Combine(root, hash));
                    if (!folder.Exists || (folder.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    string title = GmdlImport.Title(Path.Combine(folder.FullName, "model.json"), out string id);
                    if (id == pick.CatalogId && title != null && title.StartsWith(ExpectedGmdlGame(pick.GameKey) + " / ", StringComparison.OrdinalIgnoreCase))
                        return folder.FullName;
                }
                catch (Exception e) when (e is IOException || e is InvalidDataException || e is UnauthorizedAccessException || e is FormatException) { }
            }
            return null;
        }

        async Task MakePortrait(CharacterGroup group, Pick pick, bool cachedOnly = false)
        {
            using var request = new CancellationTokenSource();
            _previewJob = request;
            _previewName = group.CharacterName;
            _previewPause = null;
            string scratch = null;
            try
            {
                string model = CachedPreviewModel(pick);
                if (model == null && cachedOnly) return;
                string dir = CharacterImport.PortraitDir(pick.GameKey);
                _previewPause = PreviewPauseReason(dir, model == null);
                if (_previewPause != null) return;
                EnsurePortraitDir(dir);
                string dest = Path.Combine(dir, CharacterImport.ModelId(pick.CatalogId) + ".rgba");
                if (model == null)
                {
                    // Use the existing configured model importer without publishing a full model or assigning a slot.
                    string tools = CharacterImport.ToolsDir;
                    scratch = Path.Combine(dir, ".preview-" + Guid.NewGuid().ToString("N"));
                    model = await Task.Run(() => CharacterImport.Prepare(tools, scratch, pick.GameKey, pick.GameDataDir,
                        pick.CatalogPath, pick.CatalogId, request.Token));
                }
                request.Token.ThrowIfCancellationRequested();
                PublishPortrait(dest, RenderPortrait(model));
                _rgbaPortraits.Remove(dest);
                pick.PortraitPath = dest;
                group.Portrait = BestPortrait(group);
                Debug.Log($"[ProSek] Portrait saved: {pick.GameTag} {group.CharacterName}");
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                if (!request.IsCancellationRequested)
                {
                    _failedPreviews.Add(pick);
                    Debug.LogWarning($"[ProSek] No preview for {pick.GameTag} {pick.CatalogId}: {e.Message}");
                }
            }
            finally
            {
                if (scratch != null && Directory.Exists(scratch))
                {
                    try { Directory.Delete(scratch, true); }
                    catch (Exception e) { Debug.LogWarning("[ProSek] Portrait cleanup: " + e.Message); }
                }
                _previewName = null;
                _previewJob = null;
                _nextPreview = Time.unscaledTime + (_previewPause != null ? 4f : .45f);
            }
        }

        // Batch warm-up uses the very same catalog, preview queue and decoder as the Cast tabs.
        internal IEnumerator CachePortraits(string requested, bool cachedOnly)
        {
            var run = WarmPortraits(requested, cachedOnly);
            while (true)
            {
                try { if (!run.MoveNext()) yield break; }
                catch (Exception e)
                {
                    Debug.LogException(e);
                    Application.Quit(2);
                    yield break;
                }
                yield return run.Current;
            }
        }

        IEnumerator WarmPortraits(string requested, bool cachedOnly)
        {
            EnsureInitialized(loadGames: false);
            yield return null;
            int total = 0, missing = 0;
            foreach (var spec in Games)
            {
                if (spec.LiveCacheFolder == null || !(requested == "all" || spec.Key == requested ||
                    spec.ShortLabel.Equals(requested, StringComparison.OrdinalIgnoreCase))) continue;
                RefreshGame(spec);
                if (!_groupsByGame.TryGetValue(spec.Key, out var groups))
                {
                    Debug.LogWarning($"[ProSek] No groups for {spec.Tag}: {_gameStatus[spec.Key]}");
                    continue;
                }
                bool nativeOnly = Array.IndexOf(Environment.GetCommandLineArgs(), "--native-only") >= 0;
                if (spec.Key == "wuwa")
                {
                    var roster = LoadWuWaIcons(groups, cachedOnly);
                    while (!roster.IsCompleted) yield return null;
                    if (roster.IsFaulted || _previewPause != null)
                    {
                        Debug.LogError("[ProSek] Portrait warm-up paused: " + (roster.Exception?.GetBaseException().Message ?? _previewPause));
                        Application.Quit(2);
                        yield break;
                    }
                }
                int ready = 0, icons = 0;
                foreach (var group in groups)
                {
                    var image = ResolvePortrait(group, force: true);
                    while (!nativeOnly && !image && NextPick(group) is Pick pick)
                    {
                        var task = MakePortrait(group, pick, cachedOnly);
                        while (!task.IsCompleted) yield return null;
                        if (task.IsFaulted || _previewPause != null)
                        {
                            Debug.LogError("[ProSek] Portrait warm-up paused: " + (task.Exception?.GetBaseException().Message ?? _previewPause));
                            Application.Quit(2);
                            yield break;
                        }
                        yield return null;
                        image = ResolvePortrait(group, force: true);
                        if (!image) _failedPreviews.Add(pick);
                    }
                    if (image)
                    {
                        ready++;
                        if (group.Portrait?.NativeIcon != null)
                        {
                            icons++;
                            Debug.Log($"[ProSek] Cast icon: {spec.Tag} {group.CharacterName} ({image.width}x{image.height})");
                        }
                    }
                    else Debug.LogWarning($"[ProSek] Portrait missing: {spec.Tag} {group.CharacterName}");
                    if ((ready % 12) == 0) yield return null;
                }
                Debug.Log($"[ProSek] Portraits {spec.Tag}: {ready}/{groups.Count} ({icons} supplied icons, {ready - icons} previews)");
                total += groups.Count;
                missing += groups.Count - ready;
            }
            Debug.Log($"[ProSek] Portrait check complete: {total - missing}/{total}");
            Application.Quit(total > 0 && missing == 0 ? 0 : 1);
        }

        // Bake the bind pose under an inactive parent. Only the private render target sees it.
        static byte[] RenderPortrait(string path)
        {
            var root = new GameObject("Cast portrait") { hideFlags = HideFlags.HideAndDontSave };
            root.SetActive(false);
            var baked = new Mesh();
            var pixels = new Texture2D(PortraitSize, PortraitSize, TextureFormat.RGBA32, false);
            var target = RenderTexture.GetTemporary(PortraitSize, PortraitSize, 24, RenderTextureFormat.ARGB32);
            var prev = RenderTexture.active;
            GL.PushMatrix();
            try
            {
                var model = GmdlImport.Load(path, root.transform, portrait: true);
                var bones = GmdlImport.Bones(model);
                var parts = model.GetComponentsInChildren<Renderer>(true).Where(p => p.enabled && !p.forceRenderingOff).ToArray();
                Mesh Geometry(Renderer part)
                {
                    if (!(part is SkinnedMeshRenderer skin)) return part.GetComponent<MeshFilter>()?.sharedMesh;
                    skin.BakeMesh(baked);
                    return baked;
                }
                var yaw = Quaternion.identity;
                bool shoulders = bones.TryGetValue("LeftUpperArm", out var left);
                shoulders &= bones.TryGetValue("RightUpperArm", out var right);
                if (shoulders)
                {
                    var forward = Vector3.Cross(right.position - left.position, Vector3.up);
                    if (forward.sqrMagnitude > 1e-8f) yaw = Quaternion.Inverse(Quaternion.LookRotation(forward));
                }
                var rotate = Matrix4x4.Rotate(yaw);
                bool face = false, first = true;
                var bounds = new Bounds();
                foreach (var part in parts)
                {
                    bool facial = part.name == "Face" || part.name == "Face_Eye" ||
                        part.name.EndsWith("_Face", StringComparison.OrdinalIgnoreCase) ||
                        part.name.EndsWith("_Face01", StringComparison.OrdinalIgnoreCase);
                    if (!facial && (face || (shoulders && bones.ContainsKey("Head")))) continue;
                    var mesh = Geometry(part);
                    if (!mesh || mesh.vertexCount == 0) continue;
                    var b = GeometryUtility.CalculateBounds(mesh.vertices, rotate * part.localToWorldMatrix);
                    if (first || (facial && !face)) bounds = b;
                    else bounds.Encapsulate(b);
                    first = false;
                    face |= facial;
                }
                float size = Mathf.Max(bounds.extents.x, bounds.extents.y) * (face ? 2.0f : 1.05f);
                Vector3 center = bounds.center;
                if (!face && shoulders && bones.TryGetValue("Head", out var head))
                {
                    size = Vector3.Distance(left.position, right.position) * .85f;
                    center = yaw * head.position + Vector3.up * (size * .32f);
                }
                if (!(size > .001f && size < 100f)) throw new InvalidDataException("Invalid portrait bounds.");
                RenderTexture.active = target;
                GL.Clear(true, true, Color.clear);
                float depth = Mathf.Max(2, size * 6);
                GL.LoadProjectionMatrix(Matrix4x4.Ortho(-size, size, -size, size, -depth, depth));
                GL.modelview = Matrix4x4.Scale(new Vector3(-1, 1, 1)) * Matrix4x4.Translate(-center) * rotate;
                foreach (var part in parts)
                {
                    if (part.name == "Weapon" || part.name == "Effect" || part.name == "Face_Mask") continue;
                    var mesh = Geometry(part);
                    if (!mesh) continue;
                    var mats = part.sharedMaterials;
                    for (int i = 0; i < Mathf.Min(mesh.subMeshCount, mats.Length); i++)
                    {
                        var mat = mats[i];
                        if (!mat || !mat.mainTexture || mat.GetFloat("_ColorMask") == 0) continue;
                        mat.SetFloat("_Portrait", 1);
                        mat.SetFloat("_Flat", 1);
                        mat.SetFloat("_OutlineWidth", 0);
                        if (mat.SetPass(0)) Graphics.DrawMeshNow(mesh, part.localToWorldMatrix, i);
                    }
                }
                pixels.ReadPixels(new Rect(0, 0, PortraitSize, PortraitSize), 0, 0, false);
                byte[] rgba = pixels.GetRawTextureData();
                if (!UsableCutout(rgba)) throw new InvalidDataException("Empty portrait.");
                return rgba;
            }
            finally
            {
                GL.PopMatrix();
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(target);
                Object.Destroy(pixels);
                Object.Destroy(baked);
                Object.Destroy(root);
            }
        }
    }
}
