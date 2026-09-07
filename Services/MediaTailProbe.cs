using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Jellyfin.Plugin.AutoSubSync.Subtitles;
using MediaBrowser.Controller.MediaEncoding;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.AutoSubSync.Services;

public enum TailVerdict
{
    Complete = 0,

    // The container declares a runtime the file does not carry.
    Short = 1,

    Unknown = 2
}

public readonly record struct TailReading(
    TailVerdict Verdict,
    double DeclaredSeconds,
    double MarginSeconds,
    double ReachedSeconds);

// Does the file carry the runtime its container declares?
public class MediaTailProbe
{
    internal const double MarginFraction = 0.02;

    // A shortfall smaller than this is left alone.
    internal const double MinimumMarginSeconds = 60;

    internal const double MaximumMarginSeconds = 300;

    // ! ffprobe answers a seek past the data with the last packet it can reach. Compare where
    //   that lands, never whether one came back.
    internal const double SeekSlackSeconds = 15;

    // The shortest runtime this is asked about.
    internal const double MinimumDurationSeconds = 180;

    // ! A bound, not a policy. Keyed on size and write time, as InteriorProbe is.
    private const int MaxCached = 1024;

    private readonly ConcurrentDictionary<string, TailReading> _cache = new();

    private readonly IMediaEncoder _mediaEncoder;
    private readonly ILogger<MediaTailProbe> _logger;

    public MediaTailProbe(IMediaEncoder mediaEncoder, ILogger<MediaTailProbe> logger)
    {
        _mediaEncoder = mediaEncoder;
        _logger = logger;
    }

    public Task<TailReading> InspectAsync(string videoPath, CancellationToken cancellationToken)
        => InspectAsync(_mediaEncoder.ProbePath, videoPath, cancellationToken);

    // ! Only an answered question counts. Every failure and every doubt reads as Unknown.
    internal async Task<TailReading> InspectAsync(
        string? probePath,
        string videoPath,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(probePath))
        {
            return new TailReading(TailVerdict.Unknown, 0, 0, 0);
        }

        var key = Key(videoPath);

        if (key is not null && _cache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var declared = await RunAsync(Duration(probePath, videoPath), cancellationToken).ConfigureAwait(false);

        if (!declared.Succeeded
            || ParseSeconds(declared.StandardOutput) is not { } seconds
            || seconds < MinimumDurationSeconds)
        {
            return new TailReading(TailVerdict.Unknown, 0, 0, 0);
        }

        var margin = Margin(seconds);
        var from = seconds - margin;
        var packets = await RunAsync(Packet(probePath, videoPath, from), cancellationToken).ConfigureAwait(false);

        // A stream with no audio to reach is not a short file.
        if (!packets.Succeeded || ParseSeconds(packets.StandardOutput) is not { } reached)
        {
            return new TailReading(TailVerdict.Unknown, seconds, margin, 0);
        }

        var verdict = from - reached > SeekSlackSeconds ? TailVerdict.Short : TailVerdict.Complete;
        return Remember(key, new TailReading(verdict, seconds, margin, reached));
    }

    // ! Only a decided verdict reaches here. Every Unknown returns above, and none is kept.
    private TailReading Remember(string? key, TailReading reading)
    {
        if (key is null)
        {
            return reading;
        }

        if (_cache.Count >= MaxCached)
        {
            _cache.Clear();
        }

        _cache[key] = reading;
        return reading;
    }

    // Null where the file is unreadable or gone; the probe then answers for itself.
    private static string? Key(string videoPath)
    {
        try
        {
            var info = new FileInfo(videoPath);

            if (!info.Exists)
            {
                return null;
            }

            return new StringBuilder(videoPath)
                .Append('\t')
                .Append(info.Length.ToString(CultureInfo.InvariantCulture))
                .Append('\t')
                .Append(info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture))
                .ToString();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    internal static double Margin(double seconds)
        => Math.Clamp(seconds * MarginFraction, MinimumMarginSeconds, MaximumMarginSeconds);

    // The first line that reads as a number. ffprobe prints "N/A" where it has none.
    internal static double? ParseSeconds(string output)
    {
        foreach (var line in output.Split('\n'))
        {
            var trimmed = line.Trim();

            if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                && double.IsFinite(value)
                && value >= 0)
            {
                return value;
            }
        }

        return null;
    }

    internal static ProcessStartInfo Duration(string probePath, string videoPath)
    {
        var startInfo = Base(probePath);

        startInfo.ArgumentList.Add("-show_entries");
        startInfo.ArgumentList.Add("format=duration");
        startInfo.ArgumentList.Add("-of");
        startInfo.ArgumentList.Add("default=noprint_wrappers=1:nokey=1");
        startInfo.ArgumentList.Add(videoPath);
        return startInfo;
    }

    // Reads the first audio packet at or after the seek point, and nothing more.
    internal static ProcessStartInfo Packet(string probePath, string videoPath, double fromSeconds)
    {
        var startInfo = Base(probePath);

        startInfo.ArgumentList.Add("-select_streams");
        startInfo.ArgumentList.Add("a:0");
        startInfo.ArgumentList.Add("-show_entries");
        startInfo.ArgumentList.Add("packet=pts_time");
        startInfo.ArgumentList.Add("-of");
        startInfo.ArgumentList.Add("csv=p=0");
        startInfo.ArgumentList.Add("-read_intervals");
        startInfo.ArgumentList.Add(
            fromSeconds.ToString("F3", CultureInfo.InvariantCulture) + "%+#1");
        startInfo.ArgumentList.Add(videoPath);
        return startInfo;
    }

    // ! ArgumentList, never a command line. A media path is not quoted into a shell string.
    private static ProcessStartInfo Base(string probePath)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = probePath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        startInfo.ArgumentList.Add("-v");
        startInfo.ArgumentList.Add("error");
        return startInfo;
    }

    private Task<FfmpegOutcome> RunAsync(ProcessStartInfo startInfo, CancellationToken cancellationToken)
        => FfmpegProcess.RunAsync(startInfo, _logger, cancellationToken, captureStandardOutput: true);
}
