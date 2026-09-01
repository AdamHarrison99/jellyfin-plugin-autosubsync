using Jellyfin.Plugin.AutoSubSync.Configuration;
using Jellyfin.Plugin.AutoSubSync.Data;
using Jellyfin.Plugin.AutoSubSync.Models;
using Jellyfin.Plugin.AutoSubSync.Services;
using Jellyfin.Plugin.AutoSubSync.Subtitles;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

// The marker rule: a file the plugin CREATES carries the marker; a file it rewrites under a name
// Jellyfin already indexed does not, and a file it only scans or deletes is never renamed.

var failures = 0;
var sandbox = Path.Combine(Path.GetTempPath(), "markercheck-" + Guid.NewGuid().ToString("N"));
var media = Path.Combine(sandbox, "media");
Directory.CreateDirectory(media);

const string Marker = "autosubsync";

var paths = new Jellyfin.Plugin.AutoSubSync.PluginPaths(
    new StubPaths(sandbox),
    NullLogger<Jellyfin.Plugin.AutoSubSync.PluginPaths>.Instance);
var placer = new SubtitlePlacer(
    new BackupVault(paths, NullLogger<BackupVault>.Instance),
    NullLogger<SubtitlePlacer>.Instance);

var video = Path.Combine(media, "Movie (2001).mkv");
File.WriteAllText(video, "not really a video");

Check("a downloaded subtitle is created, so it carries the marker", () =>
{
    var result = placer.Place(
        Acquired("eng"), NewRecord(), Scratch(".srt", "downloaded"), Config(ExternalWriteMode.Overwrite));

    Expect(result is not null, "placement returned null");
    var name = Path.GetFileName(result!.OutputPath);
    Expect(name == "Movie (2001).eng.autosubsync.srt", "named " + name);
    Expect(result.Provenance == SubtitleProvenance.Created, "provenance " + result.Provenance);
});

// ! Overwrite mode must never reach an acquired or embedded target; both are new files.
Check("an extracted embedded track is created, so it carries the marker", () =>
{
    var result = placer.Place(
        Embedded("fra"), NewRecord(), Scratch(".srt", "extracted"), Config(ExternalWriteMode.Overwrite));

    Expect(result is not null, "placement returned null");
    var name = Path.GetFileName(result!.OutputPath);
    Expect(SubtitleNaming.IsPluginOutput(result.OutputPath, Marker), "no marker on " + name);
    Expect(result.Provenance == SubtitleProvenance.Created, "provenance " + result.Provenance);
});

Check("a side-by-side sync creates a marked file and leaves the original alone", () =>
{
    var original = Write("Movie (2001).spa.srt", "the original");
    var result = placer.Place(
        External(original, "spa"), NewRecord(), Scratch(".srt", "synced"), Config(ExternalWriteMode.SideBySide));

    Expect(result is not null, "placement returned null");
    var name = Path.GetFileName(result!.OutputPath);
    Expect(name == "Movie (2001).spa.autosubsync.srt", "named " + name);
    Expect(File.ReadAllText(original) == "the original", "the original was modified");
});

// ! The name Jellyfin already indexed. Renaming here costs a metadata refresh before the
//   retimed subtitle is playable, which is the whole reason overwrite mode exists.
Check("an in-place retime keeps its name and gains no marker", () =>
{
    var original = Write("Movie (2001).deu.srt", "old");
    var result = placer.Place(
        External(original, "deu"), NewRecord(), Scratch(".srt", "retimed"), Config(ExternalWriteMode.Overwrite));

    Expect(result is not null, "placement returned null");
    Expect(result!.OutputPath == original, "wrote to " + result.OutputPath);
    Expect(File.ReadAllText(original) == "retimed", "the content was not replaced");
    Expect(!SubtitleNaming.IsPluginOutput(result.OutputPath, Marker), "an in-place retime gained the marker");
});

// ! Deduplication is the only thing that renames, and it renames off CanonicalPath. A file the
//   plugin has only seen must give it nothing to propose.
Check("a subtitle that is only scanned is never renamed", () =>
{
    var original = Write("Movie (2001).ita.srt", "untouched");

    Expect(
        SubtitleDeduplicator.CanonicalPath(original) is null,
        "a rename was proposed for a file nothing had processed");

    var present = Directory.GetFiles(media, "*.ita.*");

    Expect(present.Length == 1, present.Length + " files where one was written");
    Expect(present[0] == original, "the file moved without being processed");
    Expect(!SubtitleNaming.IsPluginOutput(original, Marker), "an untouched file carries the marker");
});

Check("deduplicating a user keeper strips the numeric tail and adds no marker", () =>
{
    var canonical = Canonical("Movie (2001).eng.2.srt");

    Expect(Path.GetFileName(canonical) == "Movie (2001).eng.srt", "became " + Path.GetFileName(canonical));
    Expect(!SubtitleNaming.IsPluginOutput(canonical, Marker), "deduplication marked a user file");
});

// ! A keeper losing the marker is invisible to rollback and re-synced forever by discovery.
Check("deduplicating a plugin keeper preserves the marker", () =>
{
    var canonical = Canonical("Movie (2001).eng.autosubsync.2.srt");

    Expect(
        Path.GetFileName(canonical) == "Movie (2001).eng.autosubsync.srt",
        "became " + Path.GetFileName(canonical));
    Expect(SubtitleNaming.IsPluginOutput(canonical, Marker), "deduplication stripped the marker");
});

// ! The V1 guard. A digit marker is legal, and the tail-stripping rename would take it off,
//   hiding the file from discovery and from rollback.
Check("a digit marker survives the rename that would strip it", () =>
{
    var path = Path.Combine(media, "Movie (2001).eng.7.srt");
    var canonical = SubtitleDeduplicator.CanonicalPath(path);

    Expect(canonical is not null, "no canonical name for a numeric tail");
    Expect(
        !SubtitleDeduplicator.MarkerSurvives(path, canonical!, "7"),
        "the rename was allowed to take the marker off");
    Expect(
        SubtitleDeduplicator.MarkerSurvives(path, canonical!, Marker),
        "an ordinary marker blocked a rename it survives");
});

Check("an unusable marker falls back to autosubsync", () =>
{
    var config = new PluginConfiguration { MarkerSuffix = "   ***   " };
    config.Normalize();

    Expect(config.MarkerSuffix == Marker, "sanitized to " + config.MarkerSuffix);
});

TryCleanup();

if (failures > 0)
{
    Console.Error.WriteLine();
    Console.Error.WriteLine("markercheck: " + failures + " failure(s)");
    return 1;
}

Console.WriteLine("markercheck: all cases pass");
return 0;

void Check(string name, Action body)
{
    try
    {
        body();
        Console.WriteLine("  ok    " + name);
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine("  FAIL  " + name + ": " + ex.Message);
        failures++;
    }
}

static void Expect(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}

string Canonical(string name)
{
    var canonical = SubtitleDeduplicator.CanonicalPath(Path.Combine(media, name));
    Expect(canonical is not null, "no canonical name for " + name);
    return canonical!;
}

string Write(string name, string content)
{
    var path = Path.Combine(media, name);
    File.WriteAllText(path, content);
    return path;
}

string Scratch(string extension, string content)
{
    var path = Path.Combine(sandbox, Guid.NewGuid().ToString("N") + extension);
    File.WriteAllText(path, content);
    return path;
}

SubtitleTarget External(string subtitlePath, string language) => new()
{
    ItemName = "Movie",
    VideoPath = video,
    Origin = SubtitleOrigin.External,
    SubtitlePath = subtitlePath,
    Language = language,
    Key = SubtitleTarget.ExternalKey(video, subtitlePath)
};

SubtitleTarget Acquired(string language) => new()
{
    ItemName = "Movie",
    VideoPath = video,
    Origin = SubtitleOrigin.Acquired,
    Language = language,
    Key = SubtitleTarget.AcquireKey(language)
};

SubtitleTarget Embedded(string language) => new()
{
    ItemName = "Movie",
    VideoPath = video,
    Origin = SubtitleOrigin.Embedded,
    StreamIndex = 2,
    Language = language,
    Key = SubtitleTarget.EmbeddedKey(2, "subrip")
};

static SyncRecord NewRecord() => new() { Id = Guid.NewGuid(), ItemName = "Movie" };

static PluginConfiguration Config(ExternalWriteMode mode)
{
    var config = new PluginConfiguration { ExternalWriteMode = mode };
    config.Normalize();
    return config;
}

void TryCleanup()
{
    try
    {
        Directory.Delete(sandbox, recursive: true);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine("  note  left " + sandbox + " behind");
    }
}

internal sealed class StubPaths(string root) : IApplicationPaths
{
    public string ProgramDataPath => root;

    public string WebPath => Path.Combine(root, "web");

    public string ProgramSystemPath => root;

    public string DataPath => Path.Combine(root, "data");

    public string ImageCachePath => Path.Combine(root, "cache", "images");

    public string PluginsPath => Path.Combine(root, "plugins");

    public string PluginConfigurationsPath => Path.Combine(root, "plugins", "configurations");

    public string LogDirectoryPath => Path.Combine(root, "log");

    public string ConfigurationDirectoryPath => Path.Combine(root, "config");

    public string SystemConfigurationFilePath => Path.Combine(root, "config", "system.xml");

    public string CachePath => Path.Combine(root, "cache");

    public string TempDirectory => Path.Combine(root, "temp");

    public string VirtualDataPath => Path.Combine(root, "data");

    public string TrickplayPath => Path.Combine(root, "trickplay");

    public string BackupPath => Path.Combine(root, "backup");

    public void MakeSanityCheckOrThrow()
    {
    }

    public void CreateAndCheckMarker(string path, string markerName, bool recursive = false)
    {
    }
}
