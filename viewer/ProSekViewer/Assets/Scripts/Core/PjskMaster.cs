using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace ProSek.Core
{
    [Serializable]
    public class VocalInfo
    {
        public int id;
        public string type;
        public string assetbundleName;
    }

    [Serializable]
    public class SongInfo
    {
        public int id;
        public string title;
        public string pronunciation;
        public int dancerCount;
        public bool hasMv;
        public int[] mvCharacters;
        public string jacket;
        public string jacketBundle;
        public bool jacketCached;
        public string cameraBundle;
        public bool cameraCached;
        public string characterBundle;
        public bool characterCached;
        public string mvDataBundle;
        public bool mvDataCached;
        public string stageBundle;
        public bool stageCached;
        /// <summary>Stage model id from the song's mv_data; 0 when it was never downloaded.</summary>
        public int stageId;
        public VocalInfo[] vocals;

        /// <summary>Everything needed to render the MV is present in the local store.</summary>
        public bool MvPlayable => hasMv && stageCached && cameraCached;

        /// <summary>Stage to build, falling back to the default arena.</summary>
        public int ResolvedStageId => stageId > 0 ? stageId : 1;
    }

    [Serializable]
    public class CharacterInfo
    {
        public int id;
        public string firstName;
        public string givenName;
        public string firstNameEnglish;
        public string givenNameEnglish;
        public string unit;
        public string figure;

        public string FullName => givenName + " " + firstName;
        public string FullNameEnglish => givenNameEnglish + " " + firstNameEnglish;
    }

    [Serializable]
    public class CharacterUnitInfo
    {
        public int id;
        public int gameCharacterId;
        public string unit;
    }

    [Serializable]
    public class StageInfo
    {
        public int id;
        public string name;
        public string assetbundleName;
    }

    [Serializable]
    public class CardInfo
    {
        public int id;
        public int characterId;
        public string prefix;
        public string rarity;
        public string attr;
        public string assetbundleName;
        public string bundle;
        public bool cached;

        public bool IsFourStar => rarity == "rarity_4" || rarity == "rarity_birthday";
    }

    [Serializable]
    public class Live2DInfo
    {
        public int costumeId;
        public int costumeGroupId;
        public int characterId;
        public string assetName;
        public string bundle;
        public bool cached;
    }

    [Serializable]
    public class MasterCounts
    {
        public int songs;
        public int characters;
        public int stages;
        public int cards;
    }

    [Serializable]
    public class MasterData
    {
        public string source;
        public MasterCounts counts;
        public SongInfo[] songs;
        public CharacterInfo[] characters;
        public CharacterUnitInfo[] characterUnits;
        public StageInfo[] stages;
        public CardInfo[] cards;
        public Live2DInfo[] live2d;
    }

    /// <summary>
    /// The compact master data the viewer browses, exported from the game's
    /// decrypted master tables by <c>tools/export_viewer_data.py</c> and shipped
    /// in StreamingAssets.
    /// </summary>
    public class PjskMaster
    {
        public MasterData Data { get; private set; }

        public SongInfo[] Songs => Data.songs;
        public CharacterInfo[] Characters => Data.characters;
        public CharacterUnitInfo[] CharacterUnits => Data.characterUnits ?? Array.Empty<CharacterUnitInfo>();
        public StageInfo[] Stages => Data.stages;
        public CardInfo[] Cards => Data.cards ?? Array.Empty<CardInfo>();
        public Live2DInfo[] Live2Ds => Data.live2d ?? Array.Empty<Live2DInfo>();

        public static string DefaultPath =>
            Path.Combine(Application.streamingAssetsPath, "prosek", "songs.json");

        /// <summary>
        /// Where the catalogue actually lives. StreamingAssets is a real directory
        /// in the editor and on desktop but sits inside the APK on Android, where
        /// File.ReadAllText cannot reach it, so the store copy is preferred there.
        /// </summary>
        public static string ResolveDataPath()
        {
            string[] candidates =
            {
                Path.Combine(PjskStore.ResolveRoot(), "prosek", "songs.json"),
                Path.Combine(Application.persistentDataPath, "prosek", "songs.json"),
                DefaultPath,
            };
            foreach (string candidate in candidates)
            {
                // Android reports the file as existing but refuses to open it when
                // the app has no grant for that location, so probe by opening.
                try
                {
                    using (File.Open(candidate, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        return candidate;
                    }
                }
                catch (Exception)
                {
                    // try the next candidate
                }
            }
            return DefaultPath;
        }

        public static PjskMaster Load(string path = null)
        {
            string resolved = string.IsNullOrEmpty(path) ? ResolveDataPath() : path;
            if (!File.Exists(resolved))
            {
                throw new FileNotFoundException(
                    $"viewer data not found at {resolved}; run tools/export_viewer_data.py", resolved);
            }

            var master = new PjskMaster
            {
                Data = JsonUtility.FromJson<MasterData>(File.ReadAllText(resolved))
            };
            if (master.Data?.songs == null)
            {
                throw new InvalidDataException($"{resolved} did not contain a songs array");
            }
            return master;
        }

        public SongInfo Song(int id)
        {
            foreach (SongInfo s in Data.songs)
            {
                if (s.id == id)
                {
                    return s;
                }
            }
            return null;
        }

        public CharacterInfo Character(int id)
        {
            foreach (CharacterInfo c in Data.characters)
            {
                if (c.id == id)
                {
                    return c;
                }
            }
            return null;
        }

        /// <summary>
        /// Map a <c>gameCharacterUnitId</c> (e.g. 27 = Leo/need Miku) back to its base
        /// <c>gameCharacterId</c> (21 = Miku), returning <paramref name="characterOrUnitId"/>
        /// unchanged when already a base id or unknown.
        /// </summary>
        public int ResolveBaseCharacterId(int characterOrUnitId)
        {
            if (Data.characterUnits != null)
            {
                foreach (CharacterUnitInfo cu in Data.characterUnits)
                {
                    if (cu != null && cu.id == characterOrUnitId && cu.gameCharacterId > 0)
                    {
                        return cu.gameCharacterId;
                    }
                }
            }
            return characterOrUnitId;
        }

        /// <summary>
        /// Re-check the "cached" flags against the store on this device. The flags
        /// baked into songs.json describe the machine the catalog was built on; a
        /// phone only holds the bundles the game has downloaded there, so without
        /// this the list offers songs whose camera or stage is absent and playback
        /// fails on the first load.
        /// </summary>
        public void RefreshCacheFlags(PjskStore store)
        {
            if (store == null)
            {
                return;
            }
            if (Data.songs != null)
            {
                foreach (SongInfo s in Data.songs)
                {
                    if (s == null)
                    {
                        continue;
                    }
                    s.cameraCached = store.Exists(s.cameraBundle);
                    s.stageCached = store.Exists(s.stageBundle);
                    s.mvDataCached = store.Exists(s.mvDataBundle);
                    s.characterCached = store.Exists(s.characterBundle);
                    s.jacketCached = store.Exists(s.jacketBundle);
                }
            }
            if (Data.cards != null)
            {
                foreach (CardInfo c in Data.cards)
                {
                    if (c != null)
                    {
                        c.cached = store.Exists(c.bundle);
                    }
                }
            }
            if (Data.live2d != null)
            {
                foreach (Live2DInfo m in Data.live2d)
                {
                    if (m != null)
                    {
                        m.cached = store.Exists(m.bundle);
                    }
                }
            }
        }

        /// <summary>Songs with a playable MV, newest first by id.</summary>
        public List<SongInfo> MvSongs()
        {
            var list = new List<SongInfo>();
            foreach (SongInfo s in Data.songs)
            {
                if (s.hasMv)
                {
                    list.Add(s);
                }
            }
            list.Sort((a, b) => b.id.CompareTo(a.id));
            return list;
        }
    }
}
