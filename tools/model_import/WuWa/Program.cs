// Adapted from WutheringWaves/tools/extractor/{Program,PakProviderFactory,CatalogBuilder}.cs
// dc9a850011e90197f06519ee1acefea8fd28df65. Only explicitly supplied local inputs.
using System.Text.Json;
using CUE4Parse.Compression;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.MappingsProvider.Usmap;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse_Conversion.Options;
using CUE4Parse_Conversion.Textures;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Versions;
using OodleDotNet;
using UmaViewer.Import.WuWa;

const string Usage = "--game-dir <dir> (--catalog <catalog.json> --extract <exact character ID> | --portraits roster) --out <new directory> [--keys <file>] [--usmap <file>] [--oodle <file>]";
var error = Usage;
try
{
    var options = new Dictionary<string, string>(StringComparer.Ordinal);
    for (int i = 0; i < args.Length; i += 2)
    {
        if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("--", StringComparison.Ordinal) ||
            args[i] is not ("--game-dir" or "--catalog" or "--extract" or "--portraits" or "--out" or "--keys" or "--usmap" or "--oodle") ||
            !options.TryAdd(args[i], args[i + 1]))
            throw new ArgumentException();
    }
    bool portraits = options.TryGetValue("--portraits", out var mode);
    if (portraits && (mode != "roster" || options.ContainsKey("--extract") || options.ContainsKey("--catalog"))) throw new ArgumentException();
    var id = portraits ? "" : options["--extract"];
    var output = LocalPath(options["--out"]);
    var game = new DirectoryInfo(LocalPath(options["--game-dir"]));
    error = "Expected exactly one matching character SkeletalMesh ID in the WuWa v1 catalog.";
    var (name, package, vfs) = portraits ? ("", "", "") : SelectCharacter(LocalPath(options["--catalog"]), id);

    error = "Expected a local game root with Client/Content/Paks or a Paks directory.";
    var paks = game.EnumerateFiles("*.pak").Any() ? game : new DirectoryInfo(Path.Combine(game.FullName, "Client", "Content", "Paks"));
    if (!paks.EnumerateFiles("*.pak").Any()) throw new DirectoryNotFoundException();
    var hd = new DirectoryInfo(Path.Combine(paks.Parent!.FullName, "HD"));
    DirectoryInfo[] extras = hd.Exists && !hd.FullName.Equals(paks.FullName, StringComparison.OrdinalIgnoreCase) ? [hd] : [];

    error = "--out must be new, outside the game files and not redirected by links.";
    if (Path.Exists(output)) throw new IOException();
    for (var dir = new DirectoryInfo(output); dir != null; dir = dir.Parent)
    {
        if (dir.LinkTarget != null || dir.FullName.Equals(Path.TrimEndingDirectorySeparator(game.FullName), StringComparison.OrdinalIgnoreCase) ||
            extras.Any(d => d.FullName.Equals(dir.FullName, StringComparison.OrdinalIgnoreCase)))
            throw new IOException();
    }

    error = "Invalid local reader configuration. Check --oodle, --usmap and --keys files.";
    // The string overload can download a library. Only pass the already loaded native instance.
    if (options.TryGetValue("--oodle", out var oodle))
        OodleHelper.Initialize(new Oodle(LocalFile(oodle)));
    using var provider = new DefaultFileProvider(paks, extras, SearchOption.TopDirectoryOnly,
        new VersionContainer(EGame.GAME_WutheringWaves), StringComparer.OrdinalIgnoreCase) { ReadShaderMaps = false };
    if (options.TryGetValue("--usmap", out var mapping))
        provider.MappingsContainer = new FileUsmapTypeMappingsProvider(LocalFile(mapping));
    var keys = options.TryGetValue("--keys", out var config) ? ReadConfig(LocalFile(config)) : null;

    error = "Could not mount the selected package. Check game build and local reader configuration.";
    provider.Initialize();
    provider.Mount();
    if (keys != null) provider.SubmitKeys(keys);
    if (portraits)
    {
        error = "WuWa roster art unavailable in the configured local reader.";
        ExportRoster(provider, output);
        return 0;
    }
    if (!provider.Files.TryGetValue(vfs, out var file) || file.Path != vfs) throw new FileNotFoundException();

    error = "Expected one named SkeletalMesh export matching the catalog.";
    var mesh = provider.LoadPackage(file).GetExports().OfType<USkeletalMesh>().Single(m => m.Name == name);
    error = "Character export failed. Check local dependencies, asset data and output permissions.";
    ModelExporter.ExtractModel(provider, mesh, id, package, vfs, output);
    Console.WriteLine($"Extracted {id}");
    return 0;
}
catch (Exception ex)
{
    // Reader and JSON exceptions can contain configuration values. Never echo their messages.
    Console.Error.WriteLine($"{error} ({ex.GetType().Name})");
    return 1;
}

// One mount per installation revision. Only the fixed role table and square head icons.
static void ExportRoster(DefaultFileProvider provider, string output)
{
    const string table = "Client/Content/Aki/ConfigDB/db_role.db";
    const string folder = "Client/Content/Aki/UI/UIResources/Common/Image/IconRoleHead256/";
    if (!provider.Files.TryGetValue(table, out var db) || db.Size is <= 0 or > (64 << 20) ||
        !provider.TrySaveAsset(table, out var bytes) || bytes == null || !bytes.AsSpan().StartsWith("SQLite format 3\0"u8))
        throw new InvalidDataException("Missing role table.");
    string icons = Path.Combine(output, "icons");
    Directory.CreateDirectory(icons);
    using (var file = File.Open(Path.Combine(icons, "db_role.db"), FileMode.CreateNew, FileAccess.Write)) file.Write(bytes);
    var options = new ExportOptions(textureFormat: ETextureFormat.Png);
    int count = 0, failed = 0;
    foreach (var (path, asset) in provider.Files)
    {
        if (!path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) || !path.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)) continue;
        string name = path[folder.Length..^7];
        if (!name.StartsWith("T_IconRoleHead256_", StringComparison.OrdinalIgnoreCase) || name.Length > 100 ||
            name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_')) continue;
        if (count + failed >= 1024) throw new InvalidDataException("Unexpected roster size.");
        byte[] png;
        try
        {
            var tex = provider.LoadPackage(asset).GetExports().OfType<UTexture2D>().Single(t => t.Name == name);
            var image = tex.Decode(options);
            if (image == null || image.Width != image.Height || image.Width is < 32 or > 1024) throw new InvalidDataException();
            png = image.Encode(options, out _);
            if (png.Length is <= 0 or > (4 << 20)) throw new InvalidDataException();
        }
        catch (Exception e) when (e is not OutOfMemoryException && e is not UnauthorizedAccessException)
        {
            if (++failed == 1) Console.Error.WriteLine($"Skipped invalid head texture ({e.GetType().Name}).");
            continue;
        }
        using var file = File.Open(Path.Combine(icons, name + ".png"), FileMode.CreateNew, FileAccess.Write);
        file.Write(png);
        count++;
    }
    Console.WriteLine($"WuWa: {count} roster icons, {failed} skipped.");
    if (count == 0) throw new InvalidDataException("No head icons.");
}

static string LocalPath(string value)
{
    var path = Path.GetFullPath(value);
    if (path.StartsWith(@"\\", StringComparison.Ordinal)) throw new ArgumentException();
    return path;
}

static string LocalFile(string value)
{
    var path = LocalPath(value);
    return File.Exists(path) ? path : throw new FileNotFoundException();
}

static JsonDocument ReadJson(string path) => JsonDocument.Parse(File.ReadAllText(path),
    new JsonDocumentOptions { AllowDuplicateProperties = false });

static (string Name, string Package, string Vfs) SelectCharacter(string path, string id)
{
    using var doc = ReadJson(path);
    var root = doc.RootElement;
    if (root.GetProperty("game").GetString() != "wutheringwaves" || root.GetProperty("formatVersion").GetInt32() != 1)
        throw new InvalidDataException();
    var entry = root.GetProperty("models").EnumerateArray().Single(m => m.GetProperty("id").GetString() == id);
    var name = entry.GetProperty("name").GetString();
    var package = entry.GetProperty("packagePath").GetString();
    var vfs = entry.GetProperty("vfsPath").GetString();
    // CatalogBuilder.MakeId and VfsPathToGamePath: character IDs are the /Game/ suffix with separators flattened.
    if (entry.GetProperty("category").GetString() != "character" || entry.GetProperty("assetClass").GetString() != "SkeletalMesh" ||
        string.IsNullOrEmpty(name) || package == null || !package.StartsWith("/Game/Aki/Character/Role/", StringComparison.Ordinal) ||
        package.Contains("//") || package[6..].Any(c => !char.IsAsciiLetterOrDigit(c) && !"_-/".Contains(c)) ||
        id != package[6..].Replace("/", "_") || name != Path.GetFileName(package) ||
        entry.GetProperty("objectPath").GetString() != $"{package}.{name}" || vfs != $"Client/Content/{package[6..]}.uasset")
        throw new InvalidDataException();
    return (name, package, vfs);
}

static Dictionary<FGuid, FAesKey> ReadConfig(string path)
{
    using var doc = ReadJson(path);
    var root = doc.RootElement;
    var configured = new Dictionary<FGuid, FAesKey>();
    if (root.TryGetProperty("mainKey", out var main) && !string.IsNullOrWhiteSpace(main.GetString()))
        configured.Add(new FGuid(0u), new FAesKey(main.GetString()!.Trim()));
    if (root.TryGetProperty("dynamicKeys", out var entries))
    {
        foreach (var entry in entries.EnumerateArray())
        {
            var guid = Guid.Parse(entry.GetProperty("guid").GetString()!).ToString("N");
            configured.Add(new FGuid(guid), new FAesKey(entry.GetProperty("key").GetString()!.Trim()));
        }
    }
    return configured.Count > 0 ? configured : throw new InvalidDataException();
}
