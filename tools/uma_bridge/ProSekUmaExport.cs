#if UNITY_EDITOR
// Install under Assets/Scripts (umamusume.asmdef), NOT Assets/Editor.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

static class ProSekUmaExport
{
    const string ShaderName = "ProSek/Uma";
    const string Vowels = "AIUEO";
    const string Menu = "Tools/ProSek/";

    static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    [MenuItem(Menu + "0 Prepare native character picker (Play Mode)")]
    static void Prepare()
    {
        Require(EditorApplication.isPlaying && UmaViewerMain.Instance && UmaViewerMain.Instance.InitializationComplete,
            "Wait for UmaViewer to finish loading before choosing an outfit.");
        var settings = UmaViewerUI.Instance.ModelSettings;
        settings.IsHeadFix = false;
        settings.IsTPose = true;
        settings.DynamicBoneEnable = false;
        settings.EnableEyeTracking = false;
        Debug.Log("Choose the character and outfit in UmaViewer, then capture the current preview.");
    }

    [MenuItem(Menu + "1 Capture current Uma (Play Mode)")]
    static void Capture()
    {
        var actor = UmaViewerBuilder.Instance ? UmaViewerBuilder.Instance.CurrentUMAContainer : null;
        Require(EditorApplication.isPlaying && actor && !actor.IsLive && !actor.IsMini && actor.Position && actor.FaceDrivenKeyTarget,
            "Load a fully assembled, full-size preview character in Play Mode.");
        Require(UmaViewerUI.Instance.ModelSettings.IsTPose && !UmaViewerUI.Instance.ModelSettings.DynamicBoneEnable,
            "Enable T-pose, disable physics, then reload the character before capture.");
        var shader = Shader.Find(ShaderName);
        Require(shader && AssetDatabase.Contains(shader), "Install ProSekUma.shader in Assets/Scripts first.");
        var label = actor.CharaEntry.GetName() + " - " + actor.name.Split(new[] {'_'}, 3).Last();
        foreach (char c in Path.GetInvalidFileNameChars()) label = label.Replace(c, '_');
        var path = EditorUtility.SaveFilePanelInProject("New Uma prefab (use a private scratch folder)", label, "prefab", "Model - outfit");
        if (string.IsNullOrEmpty(path)) return;
        Require(!File.Exists(path) && !Directory.Exists(path) && path.StartsWith("Assets/", StringComparison.Ordinal), "Pick an unused prefab name under Assets.");
        var folder = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder(Path.GetDirectoryName(path).Replace('\\', '/'), "UmaParts_" + Guid.NewGuid().ToString("N")));
        Require(!string.IsNullOrEmpty(folder), "Cannot create staging folder.");
        var root = new GameObject(Path.GetFileNameWithoutExtension(path));
        root.SetActive(false);
        try
        {
            var nodes = new Dictionary<Transform, Transform> { [actor.transform] = root.transform };
            Transform Node(Transform source)
            {
                if (!source) return null;
                if (nodes.TryGetValue(source, out var existing)) return existing;
                Require(source.IsChildOf(actor.transform), "External bone: " + source.name);
                var parent = Node(source.parent);
                var copy = new GameObject(source.name).transform;
                copy.SetParent(parent, false);
                copy.SetLocalPositionAndRotation(source.localPosition, source.localRotation);
                copy.localScale = source.localScale;
                return nodes[source] = copy;
            }

            int next = 0;
            void Save(Object asset, string extension)
            {
                asset.hideFlags = HideFlags.None;
                AssetDatabase.CreateAsset(asset, $"{folder}/{next++}.{extension}");
                Require(AssetDatabase.Contains(asset), "Could not save " + asset.name);
            }
            var textures = new Dictionary<Texture2D, Texture2D>();
            var materials = new Dictionary<Material, Material>();
            Material CopyMaterial(Material source)
            {
                Require(source && source.shader, "Missing source material or shader.");
                if (materials.TryGetValue(source, out var saved)) return saved;
                var mat = new Material(shader) { name = source.name, renderQueue = source.renderQueue };
                for (int i = 0; i < shader.GetPropertyCount(); i++)
                {
                    string key = shader.GetPropertyName(i);
                    if (!source.HasProperty(key)) continue;
                    if (shader.GetPropertyType(i) == ShaderPropertyType.Color) mat.SetColor(key, source.GetColor(key));
                    if (shader.GetPropertyType(i) != ShaderPropertyType.Texture || !(source.GetTexture(key) is Texture2D tex)) continue;
                    if (!textures.TryGetValue(tex, out var image))
                    {
                        image = TextureExporter.duplicateTexture(tex);
                        image.name = tex.name;
                        image.wrapModeU = tex.wrapModeU;
                        image.wrapModeV = tex.wrapModeV;
                        image.filterMode = tex.filterMode;
                        Save(image, "asset");
                        textures.Add(tex, image);
                    }
                    mat.SetTexture(key, image);
                    mat.SetTextureScale(key, source.GetTextureScale(key));
                    mat.SetTextureOffset(key, source.GetTextureOffset(key));
                }
                Require(mat.GetTexture("_MainTex"), "Missing diffuse: " + source.name);
                mat.SetFloat("_UseMask", source.IsKeywordEnabled("USE_MASK_COLOR") && mat.GetTexture("_MaskColorTex") ? 1 : 0);
                mat.SetFloat("_UseToon", mat.GetTexture("_ToonMap") ? 1 : 0);
                bool transparent = source.renderQueue >= 3000 || source.shader.name.Contains("Alpha");
                mat.SetFloat("_UseAlpha", transparent ? 1 : 0);
                mat.SetFloat("_WriteDepth", transparent ? 0 : 1);
                if (transparent && mat.renderQueue < 3000) mat.renderQueue = 3000;
                Save(mat, "mat");
                return materials[source] = mat;
            }

            // Snapshot only model data. Never clone UmaViewer behaviours, controllers or scene references.
            using (actor.FaceDrivenKeyTarget.BeginExportPose())
            {
                foreach (var bone in actor.Position.GetComponentsInChildren<Transform>(true))
                    if (!bone.GetComponentInParent<UIHandle>(true)) Node(bone);
                // Preserve the merged, post-costume CySpring bone selection even for opaque joint names.
                var springs = new HashSet<string>(StringComparer.Ordinal);
                if (actor.cySpringDataContainers != null)
                    foreach (var container in actor.cySpringDataContainers)
                    {
                        if (!container || container.springParam == null) continue;
                        foreach (var chain in container.springParam)
                        {
                            if (chain == null) continue;
                            springs.Add(chain._boneName);
                            if (chain._childElements != null)
                                foreach (var child in chain._childElements)
                                    if (child != null) springs.Add(child._boneName);
                        }
                    }
                foreach (var joint in nodes.Values)
                    if (springs.Contains(joint.name)) new GameObject("__ProSekSpring").transform.SetParent(joint, false);
                foreach (var socket in actor.GetComponentsInChildren<Transform>(true))
                    if (socket.name.Contains("_Attach_") || socket.name.StartsWith("Mic_Node_", StringComparison.Ordinal)) Node(socket);
                foreach (var src in actor.Renderers.Where(r => r && r.enabled && r.gameObject.activeInHierarchy))
                {
                    // These are effect instructions, not ordinary textured surfaces.
                    if (src.name.EndsWith("_Billboard", StringComparison.Ordinal) || src.name == "M_Cheek" ||
                        src.gameObject == actor.StaticTear_L || src.gameObject == actor.StaticTear_R) continue;
                    Renderer dst;
                    Mesh mesh;
                    if (src is SkinnedMeshRenderer skin)
                    {
                        var copy = Node(src.transform).gameObject.AddComponent<SkinnedMeshRenderer>();
                        copy.bones = skin.bones.Select(Node).ToArray();
                        copy.rootBone = Node(skin.rootBone);
                        copy.quality = skin.quality;
                        copy.updateWhenOffscreen = true;
                        mesh = CaptureSkin(actor, skin);
                        copy.sharedMesh = mesh;
                        copy.localBounds = skin.localBounds;
                        dst = copy;
                    }
                    else if (src is MeshRenderer && src.TryGetComponent(out MeshFilter filter) && filter.sharedMesh)
                    {
                        Require(filter.sharedMesh.isReadable, "Unavailable mesh: " + src.name);
                        mesh = Object.Instantiate(filter.sharedMesh);
                        var go = Node(src.transform).gameObject;
                        go.AddComponent<MeshFilter>().sharedMesh = mesh;
                        dst = go.AddComponent<MeshRenderer>();
                    }
                    else continue;
                    mesh.name = src.name;
                    Save(mesh, "asset");
                    dst.sharedMaterials = src.sharedMaterials.Select(CopyMaterial).ToArray();
                }
            }
            root.SetActive(true);
            Check(root);
            var prefab = PrefabUtility.SaveAsPrefabAsset(root, path);
            Require(prefab, "Prefab save failed.");
            Debug.Log($"Captured {path}. Stop Play Mode, select that prefab, run Tools/ProSek/2.");
        }
        catch
        {
            AssetDatabase.DeleteAsset(folder);
            throw;
        }
        finally { Object.DestroyImmediate(root); }
    }

    static Mesh CaptureSkin(UmaContainerCharacter actor, SkinnedMeshRenderer skin)
    {
        var source = skin.sharedMesh;
        var bones = skin.bones;
        Require(source && source.isReadable && bones.Length > 0 && bones.All(b => b), "Unavailable skin or incomplete skeleton: " + skin.name);
        // BakeMesh outputs renderer-local vertices. Rebind in that same neutral space so
        // Position's authored scale and facial bone offsets aren't applied twice.
        var mesh = new Mesh { indexFormat = source.indexFormat };
        try
        {
            skin.BakeMesh(mesh);
            mesh.bindposes = bones.Select(b => b.worldToLocalMatrix * skin.localToWorldMatrix).ToArray();
            mesh.SetBoneWeights(source.GetBonesPerVertex(), source.GetAllBoneWeights());
            Require(mesh.vertexCount == source.vertexCount && mesh.subMeshCount == source.subMeshCount && mesh.GetAllBoneWeights().Length > 0,
                "Lost geometry or skin weights: " + skin.name);
            if (skin.name != "M_Face") return mesh;
            var neutral = mesh.vertices;
            var sample = new Mesh { indexFormat = source.indexFormat };
            try
            {
                var face = actor.FaceDrivenKeyTarget;
                foreach (char vowel in Vowels)
                {
                    var morph = face.MouthMorphs.Single(m => m.tag == $"TalkA_{vowel}_L");
                    face.BakeExportMorph(skin, morph, sample);
                    var delta = sample.vertices;
                    for (int i = 0; i < delta.Length; i++) delta[i] -= neutral[i];
                    Require(delta.Any(v => v.sqrMagnitude > 1e-12f), "Empty vowel: " + vowel);
                    mesh.AddBlendShapeFrame(vowel.ToString(), 100, delta, null, null);
                }
            }
            finally { Object.DestroyImmediate(sample); }
            return mesh;
        }
        catch { Object.DestroyImmediate(mesh); throw; }
    }

    [MenuItem(Menu + "2 Build selected prefab (Edit Mode)")]
    static void Build()
    {
        var prefabs = Selection.objects.OfType<GameObject>().Where(PrefabUtility.IsPartOfPrefabAsset).ToArray();
        Require(!EditorApplication.isPlayingOrWillChangePlaymode && prefabs.Length > 0, "Select captured prefabs in Edit Mode.");
        Require(EditorUserBuildSettings.activeBuildTarget == BuildTarget.StandaloneWindows64 && Application.unityVersion.StartsWith("2022.3."), "Use Unity 2022.3 with Windows x86_64 active.");
        foreach (var prefab in prefabs) Check(prefab);
        string data = EditorUtility.OpenFolderPanel("Choose ProSekViewer data root (not Uma)", "", "");
        if (string.IsNullOrEmpty(data)) return;
        foreach (var prefab in prefabs) BuildOne(prefab, data);
    }

    static void BuildOne(GameObject prefab, string data)
    {
        string label = Path.GetFileNameWithoutExtension(AssetDatabase.GetAssetPath(prefab));
        Require(label.Split(new[] { " - " }, StringSplitOptions.None).Length == 2 && !label.StartsWith(" - ") && !label.EndsWith(" - "), "Name the prefab <model> - <outfit>.");
        string output = Path.Combine(data, "Uma", label + ".bundle");
        Require(!File.Exists(output), "Already exists: " + output);
        string id = Guid.NewGuid().ToString("N");
        string temp = Path.Combine("Library", "Uma_" + id);
        Directory.CreateDirectory(temp);
        try
        {
            var entry = new AssetBundleBuild { assetBundleName = id + ".bundle", assetNames = new[] { AssetDatabase.GetAssetPath(prefab) } };
            var manifest = BuildPipeline.BuildAssetBundles(temp, new[] { entry }, BuildAssetBundleOptions.StrictMode | BuildAssetBundleOptions.ChunkBasedCompression, BuildTarget.StandaloneWindows64);
            Require(manifest && manifest.GetAllDependencies(entry.assetBundleName).Length == 0, "Bundle failed or requires another bundle.");
            var file = Path.Combine(temp, entry.assetBundleName);
            var bundle = AssetBundle.LoadFromFile(file);
            Require(bundle, "Cannot reopen bundle.");
            try { Check(bundle.LoadAllAssets<GameObject>().Single()); }
            finally { bundle.Unload(true); }
            Directory.CreateDirectory(Path.GetDirectoryName(output));
            string partial = output + "." + id + ".tmp";
            try { File.Copy(file, partial); File.Move(partial, output); }
            finally { if (File.Exists(partial)) File.Delete(partial); }
            Debug.Log("Uma bundle verified: " + output);
        }
        finally { Directory.Delete(temp, true); }
    }

    static void Check(GameObject root)
    {
        Require(root && root.GetComponentsInChildren<Component>(true).All(c => c is Transform || c is MeshRenderer || c is SkinnedMeshRenderer || c is MeshFilter), "Unexpected or missing component.");
        var names = root.GetComponentsInChildren<Transform>(true).Select(t => t.name).ToHashSet();
        foreach (string name in "Position Hip Waist Chest Head Wrist_L Wrist_R Ankle_L Ankle_R M_Body M_Face".Split(' '))
            Require(names.Contains(name), "Missing node: " + name);
        foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
        {
            Mesh mesh = renderer is SkinnedMeshRenderer s ? s.sharedMesh : renderer.GetComponent<MeshFilter>().sharedMesh;
            Require(mesh && mesh.vertexCount > 0 && mesh.HasVertexAttribute(VertexAttribute.TexCoord0), "Missing mesh or UV: " + renderer.name);
            if (renderer is SkinnedMeshRenderer skin)
                Require(skin.bones.Length > 0 && skin.bones.Length == mesh.bindposeCount && skin.bones.All(b => b && b.IsChildOf(root.transform)) && mesh.isReadable && mesh.GetAllBoneWeights().Length > 0, "Broken skin: " + skin.name);
            Require(renderer.sharedMaterials.Length >= mesh.subMeshCount && renderer.sharedMaterials.All(m => m && m.shader && m.shader.name == ShaderName && m.shader.isSupported && m.GetTexture("_MainTex")), "Invalid material: " + renderer.name);
        }
        var skins = root.GetComponentsInChildren<SkinnedMeshRenderer>();
        Require(skins.Any(s => s.name == "M_Body"), "Missing outfit.");
        var face = skins.Single(s => s.name == "M_Face").sharedMesh;
        foreach (char vowel in Vowels)
        {
            int index = face.GetBlendShapeIndex(vowel.ToString());
            Require(index >= 0 && face.GetBlendShapeFrameWeight(index, 0) == 100, "Missing vowel: " + vowel);
        }
    }
}
#endif
