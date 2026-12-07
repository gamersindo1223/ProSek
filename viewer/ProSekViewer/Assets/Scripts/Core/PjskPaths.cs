namespace ProSek.Core
{
    /// <summary>
    /// Logical bundle names for Project Sekai content.
    ///
    /// Every entry here comes from a `*_BUNDLE_NAME_BASE` constant declared in the
    /// game (see dump_kit/dump.cs around the LiveAssetBundleNames class), with the
    /// placeholder widths the game uses: content ids are zero-padded to four
    /// digits, character ids are not.
    /// </summary>
    public static class PjskPaths
    {
        // --- Live PV ---------------------------------------------------------

        /// <summary>`live_pv/mv_data/{0}` - the per-song MV manifest.</summary>
        public static string MvData(int musicId) => $"live_pv/mv_data/{musicId:0000}";

        /// <summary>`live_pv/timeline/{0}/{1}` where kind is camera, character, ...</summary>
        public static string Timeline(int musicId, string kind) => $"live_pv/timeline/{musicId:0000}/{kind}";

        /// <summary>`live_pv/model/stage/{0}`</summary>
        public static string Stage(int stageId) => $"live_pv/model/stage/{stageId:0000}";

        /// <summary>`live_pv/model/stage_decoration/{0}`</summary>
        public static string StageDecoration(int id) => $"live_pv/model/stage_decoration/{id:0000}";

        /// <summary>`live_pv/model/penlight/{0}`</summary>
        public static string Penlight(int id) => $"live_pv/model/penlight/{id:0000}";

        /// <summary>`live_pv/model/music_item/{0}`</summary>
        public static string MusicItem(int id) => $"live_pv/model/music_item/{id:0000}";

        /// <summary>`live_pv/model/height_fog/{0}`</summary>
        public static string HeightFog(int id) => $"live_pv/model/height_fog/{id:0000}";

        /// <summary>`live_pv/model/camera_decoration/{0}`</summary>
        public static string CameraDecoration(int id) => $"live_pv/model/camera_decoration/{id:0000}";

        // --- Live PV characters ---------------------------------------------

        /// <summary>`live_pv/model/characterv2/face/{characterId}/{faceName}`</summary>
        public static string CharacterFaceV2(int characterId, string faceName) =>
            $"live_pv/model/characterv2/face/{characterId}/{faceName}";

        /// <summary>`live_pv/model/characterv2/face/common` - the shared face bundle.</summary>
        public const string CharacterFaceCommon = "live_pv/model/characterv2/face/common";

        /// <summary>
        /// `live_pv/model/characterv2/body/{characterId}/{costume3dId}/{type}`.
        /// The trailing segment is a body variant, e.g. `ladies_s`.
        /// </summary>
        public static string CharacterBodyV2(int characterId, int costume3dId, string variant) =>
            $"live_pv/model/characterv2/body/{characterId}/{costume3dId:0000}/{variant}";

        /// <summary>`live_pv/model/characterv2/head_optional/{character3dId}/{variant}`</summary>
        public static string CharacterHeadOptionalV2(int character3dId, string variant) =>
            $"live_pv/model/characterv2/head_optional/{character3dId:0000}/{variant}";

        /// <summary>`live_pv/model/character/head_optional/{character3dId}/{variant}`</summary>
        public static string CharacterHeadOptional(int character3dId, string variant) =>
            $"live_pv/model/character/head_optional/{character3dId:0000}/{variant}";

        /// <summary>`live_pv/model/character_settings/water_eye_preset`</summary>
        public const string WaterEyePreset = "live_pv/model/character_settings/water_eye_preset";

        // --- Music -----------------------------------------------------------

        /// <summary>`music/jacket/{0}` - the song jacket thumbnail bundle.</summary>
        public static string Jacket(string assetbundleName) => $"music/jacket/{assetbundleName}";

        /// <summary>`music/long/{0}` - the full-length audio bundle.</summary>
        public static string MusicLong(string assetbundleName) => $"music/long/{assetbundleName}";

        /// <summary>`music/short/{0}` - the game-size audio bundle.</summary>
        public static string MusicShort(string assetbundleName) => $"music/short/{assetbundleName}";

        // --- Scenario --------------------------------------------------------

        /// <summary>`scenario/background/{0}`</summary>
        public static string Background(string name) => $"scenario/background/{name}";

        // --- Virtual live ----------------------------------------------------

        /// <summary>`live_pv/virtual_live/timeline/{0}/{1}`</summary>
        public static string VirtualLiveTimeline(string id, string kind) =>
            $"live_pv/virtual_live/timeline/{id}/{kind}";
    }
}
