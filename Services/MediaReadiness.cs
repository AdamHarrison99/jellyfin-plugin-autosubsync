using Jellyfin.Plugin.AutoSubSync.Data;

namespace Jellyfin.Plugin.AutoSubSync.Services;

public readonly record struct MediaReadyStatus(bool IsReady, string? Message)
{
    public static MediaReadyStatus Ready { get; } = new(true, null);

    public static MediaReadyStatus Holding(string message) => new(false, message);
}

// Whether a video file has finished arriving.
public static class MediaReadiness
{
    // A file touched more recently than this is still being written to.
    public static readonly TimeSpan QuietPeriod = TimeSpan.FromSeconds(90);

    public static MediaReadyStatus Assess(string? path) => Assess(path, DateTime.UtcNow);

    // ! An unreadable file is ready. The pipeline reports what is wrong with it; this does not.
    internal static MediaReadyStatus Assess(string? path, DateTime utcNow)
    {
        if (string.IsNullOrEmpty(path))
        {
            return MediaReadyStatus.Ready;
        }

        FileInfo info;

        try
        {
            info = new FileInfo(path);

            if (!info.Exists)
            {
                return MediaReadyStatus.Ready;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return MediaReadyStatus.Ready;
        }

        if (info.Length == 0)
        {
            return MediaReadyStatus.Holding("the video file is empty");
        }

        // A write time in the future is a clock that moved, and is read as quiet.
        var age = utcNow - info.LastWriteTimeUtc;

        if (age >= TimeSpan.Zero && age < QuietPeriod)
        {
            return MediaReadyStatus.Holding("the video file was written to moments ago");
        }

        var reading = InteriorProbe.TryRead(path);

        if (reading is { EdgeZeroChunks: > 0 })
        {
            return MediaReadyStatus.Holding("the start or the end of the video file has not arrived");
        }

        if (reading is { ZeroChunks: > 0 })
        {
            return MediaReadyStatus.Holding("the video file has unwritten gaps in it");
        }

        return MediaReadyStatus.Ready;
    }
}
