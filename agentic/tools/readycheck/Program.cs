// Is a video file finished arriving, and does a file that finished later stop matching its record?
//
//   dotnet run --project .\agentic\tools\readycheck
//
// The case this exists for: a downloader that preallocates the full length and fetches the first
// and last pieces first. Size, head and tail are all final while the middle is still zeros, so
// FileFingerprint.TryComputePartial reports the same hash before and after the download finishes
// and a sync taken from the hollow file is never redone. Only the interior separates the two.
//
// Mutations that must fail a case here:
//   - MediaReadiness dropping the interior probe      -> the preallocated file syncs hollow
//   - MediaReadiness dropping the quiet period        -> a file still growing syncs truncated
//   - MediaReadiness holding on a future write time   -> a skewed clock parks an item for ever
//   - MediaReadiness holding an unreadable file       -> a permission fault silently stops syncing
//   - InteriorProbe counting a partial chunk as zero  -> every short read reads as a gap
//   - InteriorProbe's cache key dropping the write time -> a filled middle serves the stale digest
//   - InteriorProbe sampling the head or tail         -> the chunks the fingerprint already covers
//   - InteriorProbe folding the edges into the digest -> the interior stops being what is compared
//   - MediaReadiness dropping the edge test           -> a file whose last piece is missing syncs
//   - MediaTailProbe reading a failed probe as Short  -> a missing ffprobe holds the whole library
//   - MediaTailProbe dropping the margin floor        -> a header a second out parks a finished file
//   - MediaTailProbe judging a file below the floor   -> a clip is measured against a 60s margin
//   - MediaTailProbe testing for a packet's presence  -> ffprobe returns the last one it can reach
//                                                        and every truncated file reads complete
//
// The verdict half needs real media and is opt-in:
//
//   dotnet run --project .\agentic\tools\readycheck -- --ffmpeg <ffmpeg> --ffprobe <ffprobe>

using System.Diagnostics;
using System.Globalization;
using Jellyfin.Plugin.AutoSubSync.Data;
using Jellyfin.Plugin.AutoSubSync.Services;
using Microsoft.Extensions.Logging.Abstractions;

const long Whole = 10L * 1024 * 1024;

var failures = 0;
var root = Path.Combine(Path.GetTempPath(), "readycheck-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);

var quiet = DateTime.UtcNow.AddHours(-3);
var ffmpeg = Argument("--ffmpeg");
var ffprobe = Argument("--ffprobe");

try
{
    Run();
}
finally
{
    try
    {
        Directory.Delete(root, recursive: true);
    }
    catch (IOException)
    {
        // A leftover scratch directory is not a failure.
    }
}

Console.WriteLine();
Console.WriteLine(failures == 0 ? "readycheck: all cases pass" : $"readycheck: {failures} failed");
return failures == 0 ? 0 : 1;

void Run()
{
    Console.WriteLine("What the interior probe sees");

    Check("a fully written file reports no gaps", () =>
    {
        var path = Media("whole.mkv", Whole, unwritten: 0.0);

        return InteriorProbe.TryRead(path) is { ZeroChunks: 0, Chunks: InteriorProbe.Samples }
            ? null
            : "a complete file reported a gap";
    });

    // ! The defect this exists for. Head and tail are real; every sampled point in between is not.
    Check("a preallocated file reports every sample as a gap", () =>
    {
        var path = Media("hollow.mkv", Whole, unwritten: 1.0);

        return InteriorProbe.TryRead(path) is { ZeroChunks: InteriorProbe.Samples }
            ? null
            : "a hollow middle read as written";
    });

    Check("a half-filled file still reports a gap", () =>
    {
        var path = Media("half.mkv", Whole, unwritten: 0.5);
        var reading = InteriorProbe.TryRead(path);

        return reading is { ZeroChunks: > 0 } && reading.Value.ZeroChunks < InteriorProbe.Samples
            ? null
            : $"a half-filled file reported {reading?.ZeroChunks} gaps";
    });

    Check("the head and tail are left to the fingerprint", () =>
    {
        // Only the head and tail carry data; every interior sample must still read as a gap.
        var path = Media("edges.mkv", Whole, unwritten: 1.0);

        return InteriorProbe.TryRead(path) is { ZeroChunks: InteriorProbe.Samples }
            ? null
            : "an interior sample landed on the head or the tail";
    });

    Check("a file whose last piece has not arrived is seen", () =>
    {
        var path = Media("tailless.mkv", Whole, unwritten: 0.0);
        Blank(path, Whole - InteriorProbe.ChunkSize, InteriorProbe.ChunkSize, quiet.AddMinutes(4));

        return InteriorProbe.TryRead(path) is { EdgeZeroChunks: 1, ZeroChunks: 0 }
            ? null
            : "a missing final piece read as written";
    });

    Check("a file whose first piece has not arrived is seen", () =>
    {
        var path = Media("headless.mkv", Whole, unwritten: 0.0);
        Blank(path, 0, InteriorProbe.ChunkSize, quiet.AddMinutes(5));

        return InteriorProbe.TryRead(path) is { EdgeZeroChunks: 1, ZeroChunks: 0 }
            ? null
            : "a missing first piece read as written";
    });

    // ! The digest is the interior alone. The partial hash already covers the head and the tail,
    //   and folding them in here makes both fingerprints move together.
    Check("the edges stay out of the digest", () =>
    {
        var path = Media("edgesout.mkv", Whole, unwritten: 0.0);
        var whole = InteriorProbe.TryRead(path)?.Digest;

        Blank(path, Whole - InteriorProbe.ChunkSize, InteriorProbe.ChunkSize, quiet.AddMinutes(6));

        return InteriorProbe.TryRead(path)?.Digest == whole
            ? null
            : "a change to the tail moved the interior digest";
    });

    Check("a file too small to sample reports nothing", () =>
    {
        var path = Media("small.mkv", InteriorProbe.MinimumLength - 1, unwritten: 0.0);

        return InteriorProbe.TryRead(path) is null ? null : "a file under the floor was sampled";
    });

    Check("a missing file reports nothing", () =>
        InteriorProbe.TryRead(Path.Combine(root, "absent.mkv")) is null
            ? null
            : "a missing file was sampled");

    Console.WriteLine();
    Console.WriteLine("Does a filled middle stop matching what was recorded?");

    Check("the digest moves when the middle fills in", () =>
    {
        var path = Media("filling.mkv", Whole, unwritten: 1.0);
        var hollow = InteriorProbe.TryRead(path)?.Digest;

        Fill(path, quiet.AddMinutes(1));
        var filled = InteriorProbe.TryRead(path)?.Digest;

        return hollow is not null && filled is not null && hollow != filled
            ? null
            : "the digest survived the middle being written";
    });

    // ! The cache is keyed on size and write time. Filling a middle changes neither size nor
    //   the head and tail, and only the write time separates the two readings.
    Check("a filled middle is not served from the cache", () =>
    {
        var path = Media("cached.mkv", Whole, unwritten: 1.0);
        var before = InteriorProbe.TryRead(path);

        Fill(path, quiet.AddMinutes(2));
        var after = InteriorProbe.TryRead(path);

        return before?.Digest != after?.Digest && after is { ZeroChunks: 0 }
            ? null
            : "the stale reading was served for a file that had changed";
    });

    Check("an unchanged file reads the same twice", () =>
    {
        var path = Media("stable.mkv", Whole, unwritten: 0.0);

        return InteriorProbe.TryRead(path)?.Digest == InteriorProbe.TryRead(path)?.Digest
            ? null
            : "two readings of one file disagreed";
    });

    Console.WriteLine();
    Console.WriteLine("Is the file ready to sync against?");

    Check("a quiet, fully written file is ready", () =>
    {
        var path = Media("ready.mkv", Whole, unwritten: 0.0);

        return MediaReadiness.Assess(path).IsReady ? null : "a complete file was held";
    });

    Check("a preallocated file is held", () =>
    {
        var path = Media("held.mkv", Whole, unwritten: 1.0);

        return MediaReadiness.Assess(path).IsReady ? "a hollow file was offered for syncing" : null;
    });

    Check("that same file is ready once its middle arrives", () =>
    {
        var path = Media("arrives.mkv", Whole, unwritten: 1.0);
        Fill(path, quiet.AddMinutes(3));

        return MediaReadiness.Assess(path).IsReady ? null : "a completed download stayed held";
    });

    Check("a file whose last piece has not arrived is held", () =>
    {
        var path = Media("nearly.mkv", Whole, unwritten: 0.0);
        Blank(path, Whole - InteriorProbe.ChunkSize, InteriorProbe.ChunkSize, quiet.AddMinutes(7));

        return MediaReadiness.Assess(path).IsReady ? "a file missing its end was offered" : null;
    });

    // ! Nothing is zeroed here. A file still growing is caught by its write time alone.
    Check("a file written moments ago is held", () =>
    {
        var path = Media("growing.mkv", Whole, unwritten: 0.0);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow);

        return MediaReadiness.Assess(path).IsReady ? "a file still growing was offered" : null;
    });

    Check("an empty file is held", () =>
    {
        var path = Path.Combine(root, "empty.mkv");
        File.WriteAllBytes(path, Array.Empty<byte>());
        File.SetLastWriteTimeUtc(path, quiet);

        return MediaReadiness.Assess(path).IsReady ? "an empty file was offered" : null;
    });

    Check("a small file with no interior is ready", () =>
    {
        var path = Media("clip.mkv", InteriorProbe.MinimumLength - 1, unwritten: 1.0);

        return MediaReadiness.Assess(path).IsReady ? null : "a short file was held";
    });

    // ! A share whose clock runs ahead would otherwise hold every file on it for ever.
    Check("a write time in the future does not hold the file", () =>
    {
        var path = Media("skewed.mkv", Whole, unwritten: 0.0);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(1));

        return MediaReadiness.Assess(path).IsReady ? null : "a clock skew parked the item";
    });

    Check("a missing file is ready", () =>
        MediaReadiness.Assess(Path.Combine(root, "gone.mkv")).IsReady
            ? null
            : "a missing file was held rather than reported by the pipeline");

    Check("a file written just inside the quiet period is held", () =>
    {
        var path = Media("recent.mkv", Whole, unwritten: 0.0);
        var stamp = DateTime.UtcNow - MediaReadiness.QuietPeriod + TimeSpan.FromSeconds(30);
        File.SetLastWriteTimeUtc(path, stamp);

        return MediaReadiness.Assess(path, DateTime.UtcNow).IsReady
            ? "a file inside the quiet period was offered"
            : null;
    });

    Check("a file written just outside the quiet period is ready", () =>
    {
        var path = Media("settled.mkv", Whole, unwritten: 0.0);
        var stamp = DateTime.UtcNow - MediaReadiness.QuietPeriod - TimeSpan.FromSeconds(30);
        File.SetLastWriteTimeUtc(path, stamp);

        return MediaReadiness.Assess(path, DateTime.UtcNow).IsReady
            ? null
            : "a settled file was held";
    });

    Console.WriteLine();
    Console.WriteLine("Does the file carry the runtime it declares?");

    Check("the margin never falls below its floor", () =>
        MediaTailProbe.Margin(600) >= MediaTailProbe.MinimumMarginSeconds
            ? null
            : "a short runtime produced a margin under the floor");

    Check("the margin scales with the runtime", () =>
        Math.Abs(MediaTailProbe.Margin(7200) - 144) < 0.001
            ? null
            : "a two-hour runtime gave the wrong margin");

    Check("the margin is capped", () =>
        MediaTailProbe.Margin(100000) == MediaTailProbe.MaximumMarginSeconds
            ? null
            : "a long runtime produced an uncapped margin");

    Check("a duration line is read", () =>
        MediaTailProbe.ParseSeconds("1234.567") == 1234.567 ? null : "a plain duration did not parse");

    Check("an absent duration is not a number", () =>
        MediaTailProbe.ParseSeconds("N/A") is null ? null : "N/A parsed as a duration");

    Check("no output is not a number", () =>
        MediaTailProbe.ParseSeconds(string.Empty) is null ? null : "empty output parsed as a duration");

    // ! The packet reader prints the timestamp alone. A zero is a real answer, not an absent one.
    Check("a zero timestamp counts as a packet", () =>
        MediaTailProbe.ParseSeconds("0.000000") == 0 ? null : "a packet at zero read as absent");

    Check("the probe is never handed a command line", () =>
    {
        var info = MediaTailProbe.Packet("ffprobe", "/m/a film (2001).mkv", 1234.5);

        if (!string.IsNullOrEmpty(info.Arguments))
        {
            return "the arguments were concatenated into a command line";
        }

        return info.ArgumentList.Contains("/m/a film (2001).mkv")
               && info.ArgumentList.Contains("1234.500%+#1")
            ? null
            : "the path or the seek point never reached the argument list";
    });

    Check("the duration call asks for the format duration alone", () =>
        MediaTailProbe.Duration("ffprobe", "/m/x.mkv").ArgumentList.Contains("format=duration")
            ? null
            : "the duration call asked for something else");

    Check("no probe path is not a verdict", () =>
        Probe().InspectAsync(null, Path.Combine(root, "whole.mkv"), CancellationToken.None)
            .GetAwaiter().GetResult().Verdict == TailVerdict.Unknown
            ? null
            : "a missing ffprobe produced a verdict");

    if (ffmpeg is null || ffprobe is null)
    {
        Console.WriteLine("  skip  the verdict cases (pass --ffmpeg and --ffprobe to run them)");
        return;
    }

    if (!File.Exists(ffmpeg) || !File.Exists(ffprobe))
    {
        Console.WriteLine("  skip  the verdict cases (the tools given are not on disk; use absolute paths)");
        return;
    }

    Check("an unreadable file is not a verdict", () =>
        Probe().InspectAsync(ffprobe, Path.Combine(root, "absent.mkv"), CancellationToken.None)
            .GetAwaiter().GetResult().Verdict == TailVerdict.Unknown
            ? null
            : "a missing file produced a verdict");

    var full = Encode("runtime.mkv", 420);

    Check("a whole file carries its declared runtime", () =>
        Probe().InspectAsync(ffprobe, full, CancellationToken.None).GetAwaiter().GetResult()
            is { Verdict: TailVerdict.Complete }
            ? null
            : "a complete file was called short");

    // ! The defect this half exists for. Every byte present is real, and only the runtime the
    //   file claims separates it from a finished one.
    Check("a file cut to 60% does not", () =>
        Verdict(Truncate(full, 60)) == TailVerdict.Short ? null : "a file cut to 60% read as complete");

    Check("a file cut to 80% does not", () =>
        Verdict(Truncate(full, 80)) == TailVerdict.Short ? null : "a file cut to 80% read as complete");

    // ! The tolerance, ¬a miss. A header a little out must never park a finished file.
    Check("a file missing only its last seconds is left alone", () =>
        Verdict(Truncate(full, 95)) == TailVerdict.Complete
            ? null
            : "a nearly whole file was held");

    Check("a runtime under the floor is not judged", () =>
        Probe().InspectAsync(ffprobe, Encode("clip.mkv", 30), CancellationToken.None)
            .GetAwaiter().GetResult().Verdict == TailVerdict.Unknown
            ? null
            : "a short clip was judged against a 60s margin");

    // ! One instance across both calls, and the second is handed a probe path that cannot run.
    //   An answer can then only have come from the cache. One video, many subtitle targets.
    Check("a decided verdict is answered without probing again", () =>
    {
        var probe = Probe();
        var first = probe.InspectAsync(ffprobe, full, CancellationToken.None).GetAwaiter().GetResult();
        var again = probe.InspectAsync(Missing(), full, CancellationToken.None).GetAwaiter().GetResult();

        return first.Verdict == TailVerdict.Complete && again.Verdict == TailVerdict.Complete
            ? null
            : "a second target on the same video re-ran ffprobe";
    });

    // ! The control shares one instance too. An Unknown is a question that went unanswered,
    //   and remembering it would answer every later target with it.
    Check("an undecided file is not remembered", () =>
    {
        var probe = Probe();
        var first = probe.InspectAsync(Missing(), full, CancellationToken.None).GetAwaiter().GetResult();
        var again = probe.InspectAsync(ffprobe, full, CancellationToken.None).GetAwaiter().GetResult();

        return first.Verdict == TailVerdict.Unknown && again.Verdict == TailVerdict.Complete
            ? null
            : "an unanswered question was remembered as the answer";
    });
}

string Missing() => Path.Combine(root, "no-such-ffprobe.exe");

MediaTailProbe Probe() => new(null!, NullLogger<MediaTailProbe>.Instance);

TailVerdict Verdict(string path)
    => Probe().InspectAsync(ffprobe, path, CancellationToken.None).GetAwaiter().GetResult().Verdict;

// A file whose header still declares the whole runtime, carrying part of the data.
string Truncate(string source, int percent)
{
    var path = Path.Combine(root, "cut" + percent.ToString(CultureInfo.InvariantCulture) + ".mkv");
    var bytes = File.ReadAllBytes(source);
    File.WriteAllBytes(path, bytes[..(bytes.Length * percent / 100)]);
    return path;
}

// A real container of a known runtime, so the verdict is measured rather than asserted.
string Encode(string name, int seconds)
{
    var path = Path.Combine(root, name);
    var length = seconds.ToString(CultureInfo.InvariantCulture);

    var info = new ProcessStartInfo
    {
        FileName = ffmpeg!,
        RedirectStandardError = true,
        RedirectStandardOutput = true,
        UseShellExecute = false,
        CreateNoWindow = true
    };

    foreach (var argument in new[]
    {
        "-nostdin", "-v", "error", "-y",
        "-f", "lavfi", "-i", "sine=frequency=440:duration=" + length,
        "-f", "lavfi", "-i", "color=c=black:s=160x120:r=5:d=" + length,
        "-c:a", "aac", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p",
        "-shortest", path
    })
    {
        info.ArgumentList.Add(argument);
    }

    using var process = Process.Start(info)!;
    process.WaitForExit();
    return path;
}

string? Argument(string name)
{
    var args = Environment.GetCommandLineArgs();

    for (var i = 0; i < args.Length - 1; i++)
    {
        if (string.Equals(args[i], name, StringComparison.Ordinal))
        {
            return args[i + 1];
        }
    }

    return null;
}

// A file whose head and tail always carry data. The leading `unwritten` fraction of the span
// between them is left as zeros, which is what a preallocated download looks like.
string Media(string name, long length, double unwritten)
{
    var path = Path.Combine(root, name);
    var head = InteriorProbe.ChunkSize;
    var interior = Math.Max(0, length - (2L * head));
    var writeFrom = head + (long)(interior * unwritten);

    using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write))
    {
        stream.SetLength(length);
        Paint(stream, 0, Math.Min(head, length));

        if (writeFrom < length)
        {
            Paint(stream, writeFrom, length - writeFrom);
        }
        else
        {
            Paint(stream, Math.Max(0, length - head), Math.Min(head, length));
        }
    }

    File.SetLastWriteTimeUtc(path, quiet);
    return path;
}

// Returns a written span to zeros, standing in for a piece that has not arrived.
void Blank(string path, long offset, long count, DateTime stamp)
{
    using (var stream = new FileStream(path, FileMode.Open, FileAccess.Write))
    {
        stream.Seek(offset, SeekOrigin.Begin);
        stream.Write(new byte[count], 0, (int)count);
    }

    File.SetLastWriteTimeUtc(path, stamp);
}

// ! The stamp must differ from the file's first one and stay outside the quiet period.
void Fill(string path, DateTime stamp)
{
    var length = new FileInfo(path).Length;

    using (var stream = new FileStream(path, FileMode.Open, FileAccess.Write))
    {
        Paint(stream, 0, length);
    }

    File.SetLastWriteTimeUtc(path, stamp);
}

static void Paint(FileStream stream, long offset, long count)
{
    var buffer = new byte[64 * 1024];
    stream.Seek(offset, SeekOrigin.Begin);

    for (long written = 0; written < count;)
    {
        var take = (int)Math.Min(buffer.Length, count - written);

        for (var i = 0; i < take; i++)
        {
            // ! Never zero. A zero byte here is indistinguishable from an unwritten one.
            buffer[i] = (byte)(((offset + written + i) % 251) + 1);
        }

        stream.Write(buffer, 0, take);
        written += take;
    }
}

void Check(string name, Func<string?> run)
{
    try
    {
        var failure = run();

        if (failure is null)
        {
            Console.WriteLine($"  ok    {name}");
            return;
        }

        failures++;
        Console.Error.WriteLine($"  FAIL  {name}: {failure}");
    }
    catch (Exception ex)
    {
        failures++;
        Console.Error.WriteLine($"  FAIL  {name}: {ex.Message}");
    }
}
