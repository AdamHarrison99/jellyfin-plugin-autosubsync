using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Jellyfin.Plugin.AutoSubSync.Data;

// Samples the span FileFingerprint's head and tail chunks leave unread.
public static class InteriorProbe
{
    public const int ChunkSize = 64 * 1024;

    public const int Samples = 24;

    // Under this there is no interior left to sample.
    public const long MinimumLength = 8L * 1024 * 1024;

    // ! A bound, not a policy. Keyed on size and write time.
    private const int MaxCached = 4096;

    private static readonly ConcurrentDictionary<string, Reading> Cache = new();

    // ! Digest covers the interior alone. The head and tail belong to the partial hash.
    public readonly record struct Reading(string Digest, int ZeroChunks, int Chunks, int EdgeZeroChunks);

    // Null where the file is unreadable, gone, or too small to sample.
    public static Reading? TryRead(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        try
        {
            var info = new FileInfo(path);

            if (!info.Exists || info.Length < MinimumLength)
            {
                return null;
            }

            var key = Key(path, info.Length, info.LastWriteTimeUtc);

            if (Cache.TryGetValue(key, out var cached))
            {
                return cached;
            }

            var reading = Read(path, info.Length);

            if (Cache.Count >= MaxCached)
            {
                Cache.Clear();
            }

            Cache[key] = reading;
            return reading;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string Key(string path, long length, DateTime lastWriteUtc)
    {
        var builder = new StringBuilder(path);

        builder
            .Append('\t')
            .Append(length.ToString(CultureInfo.InvariantCulture))
            .Append('\t')
            .Append(lastWriteUtc.Ticks.ToString(CultureInfo.InvariantCulture));

        return builder.ToString();
    }

    private static Reading Read(string path, long length)
    {
        using var stream = File.OpenRead(path);
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        var buffer = new byte[ChunkSize];
        var interior = length - (2L * ChunkSize);
        var stride = interior / (Samples + 1);
        var zeroChunks = 0;
        var chunks = 0;
        var edgeZeroChunks = 0;

        foreach (var edge in new[] { 0L, length - ChunkSize })
        {
            stream.Seek(edge, SeekOrigin.Begin);
            stream.ReadExactly(buffer, 0, ChunkSize);

            if (buffer.AsSpan(0, ChunkSize).IndexOfAnyExcept((byte)0) < 0)
            {
                edgeZeroChunks++;
            }
        }

        for (var i = 1; i <= Samples; i++)
        {
            var offset = ChunkSize + (stride * i);
            var take = (int)Math.Min(ChunkSize, length - ChunkSize - offset);

            if (take <= 0)
            {
                break;
            }

            stream.Seek(offset, SeekOrigin.Begin);

            // ! Must be ReadExactly, not Read.
            stream.ReadExactly(buffer, 0, take);
            hasher.AppendData(buffer, 0, take);
            chunks++;

            if (buffer.AsSpan(0, take).IndexOfAnyExcept((byte)0) < 0)
            {
                zeroChunks++;
            }
        }

        return new Reading(Convert.ToHexString(hasher.GetHashAndReset()), zeroChunks, chunks, edgeZeroChunks);
    }
}
