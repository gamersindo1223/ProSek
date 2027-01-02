using ProSek.Generated;

namespace ProSek.Core
{
    /// <summary>
    /// Logical bundle path builders driven by <see cref="PjskGeneratedConfig.BundleTemplates"/>.
    /// </summary>
    public static class PjskPaths
    {
        private static string Tmpl(string key) => PjskGeneratedConfig.BundleTemplates[key];

        /// <summary>Literal part up to the first variable, for cached manifest lookups.</summary>
        internal static string Prefix(string key) => Tmpl(key).Split('{')[0];

        public static string MvData(int musicId) =>
            Tmpl("mv_data").Replace("{music_id:04d}", $"{musicId:0000}");

        public static string Timeline(int musicId, string kind) =>
            Tmpl("timeline").Replace("{music_id:04d}", $"{musicId:0000}").Replace("{kind}", kind);

        public static string Stage(int stageId) =>
            Tmpl("stage").Replace("{stage_id:04d}", $"{stageId:0000}");

        public static string StageOverrideTexture(int id) =>
            Tmpl("stage_override_texture").Replace("{id:04d}", $"{id:0000}");

        public static string StageDecoration(int id) =>
            Tmpl("stage_decoration").Replace("{id:04d}", $"{id:0000}");

        public static string Penlight(int id) =>
            Tmpl("penlight").Replace("{id:04d}", $"{id:0000}");

        public static string MusicItem(int id) =>
            Tmpl("music_item").Replace("{id:04d}", $"{id:0000}");

        public static string HeightFog(int id) =>
            Tmpl("height_fog").Replace("{id:04d}", $"{id:0000}");

        public static string CameraDecoration(int id) =>
            Tmpl("camera_decoration").Replace("{id:04d}", $"{id:0000}");

        public static string MeshFlareParaTextures(int id) =>
            Tmpl("mesh_flare_para_textures").Replace("{id:04d}", $"{id:0000}");

        public static string CharacterFaceV2(int characterId, string faceName) =>
            Tmpl("character_face_v2")
                .Replace("{character_id:02d}", $"{characterId:00}")
                .Replace("{character_id}", $"{characterId:00}")
                .Replace("{face_name}", faceName);

        public static string CharacterFaceCommon => Tmpl("character_face_common");

        public static string CharacterBodyV2(int characterId, int costume3dId, string variant) =>
            Tmpl("character_body_v2")
                .Replace("{character_id:02d}", $"{characterId:00}")
                .Replace("{character_id}", $"{characterId:00}")
                .Replace("{costume_id:04d}", $"{costume3dId:0000}")
                .Replace("{variant}", variant);

        public static string CharacterHeadOptionalV2(int character3dId, string variant) =>
            Tmpl("character_head_optional_v2")
                .Replace("{character3d_id:04d}", $"{character3dId:0000}")
                .Replace("{variant}", variant);

        public static string CharacterHeadOptional(int character3dId, string variant) =>
            Tmpl("character_head_optional")
                .Replace("{character3d_id:04d}", $"{character3dId:0000}")
                .Replace("{variant}", variant);

        public static string WaterEyePreset => Tmpl("water_eye_preset");

        public static string Jacket(string assetbundleName) =>
            Tmpl("jacket").Replace("{assetbundle_name}", assetbundleName);

        public static string MusicLong(string assetbundleName) =>
            Tmpl("music_long").Replace("{assetbundle_name}", assetbundleName);

        public static string MusicShort(string assetbundleName) =>
            Tmpl("music_short").Replace("{assetbundle_name}", assetbundleName);

        public static string Background(string name) =>
            Tmpl("scenario_background").Replace("{name}", name);

        public static string VirtualLiveTimeline(string id, string kind) =>
            Tmpl("virtual_live_timeline").Replace("{id}", id).Replace("{kind}", kind);
    }
}
