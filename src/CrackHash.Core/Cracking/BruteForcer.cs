using System.Collections.Concurrent;

namespace CrackHash.Core.Cracking;

/// <summary>
/// Enumerates a contiguous index range of a <see cref="WordSpace"/> and returns words whose MD5 matches the target.
/// Nothing is materialised: each thread walks its chunk with an odometer over a single 64-byte MD5 block,
/// so memory usage does not depend on the size of the range.
/// </summary>
public static class BruteForcer
{
    /// <summary>Words per scheduling chunk: small enough for load balancing and timely cancellation.</summary>
    private const long ChunkSize = 1 << 20;

    public static IReadOnlyList<string> Crack(
        string targetHash,
        WordSpace space,
        long start,
        long end,
        int threads,
        CancellationToken cancellationToken,
        Action<long>? onProgress = null)
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(end, space.TotalWords);
        if (end <= start)
        {
            return [];
        }

        var target = Md5SingleBlock.Digest.Parse(targetHash);
        var found = new ConcurrentBag<string>();
        var nextChunk = start;
        var degree = Math.Max(1, threads);

        var options = new ParallelOptions { MaxDegreeOfParallelism = degree, CancellationToken = cancellationToken };
        Parallel.For(0, degree, options, (_, state) =>
        {
            var digits = new int[space.MaxLength];
            var block = new byte[64];
            while (!state.ShouldExitCurrentIteration)
            {
                var chunkStart = Interlocked.Add(ref nextChunk, ChunkSize) - ChunkSize;
                if (chunkStart >= end)
                {
                    break;
                }

                var chunkEnd = Math.Min(end, chunkStart + ChunkSize);
                ScanChunk(space, target, chunkStart, chunkEnd, digits, block, found);
                onProgress?.Invoke(chunkEnd - chunkStart);
                cancellationToken.ThrowIfCancellationRequested();
            }
        });

        return found.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
    }

    private static void ScanChunk(
        WordSpace space,
        Md5SingleBlock.Digest target,
        long chunkStart,
        long chunkEnd,
        int[] digits,
        byte[] block,
        ConcurrentBag<string> found)
    {
        var alphabet = space.AlphabetBytes;
        var radix = alphabet.Length;

        var length = space.Decompose(chunkStart, digits);
        Md5SingleBlock.PreparePadding(block, length);
        for (var i = 0; i < length; i++)
        {
            block[i] = alphabet[digits[i]];
        }

        for (var index = chunkStart; index < chunkEnd; index++)
        {
            var digest = Md5SingleBlock.Compress(block);
            if (digest == target)
            {
                found.Add(System.Text.Encoding.ASCII.GetString(block, 0, length));
            }

            // Odometer increment: advance the last position, carry to the left on wrap-around.
            var pos = length - 1;
            while (pos >= 0)
            {
                var digit = digits[pos] + 1;
                if (digit < radix)
                {
                    digits[pos] = digit;
                    block[pos] = alphabet[digit];
                    break;
                }

                digits[pos] = 0;
                block[pos] = alphabet[0];
                pos--;
            }

            if (pos < 0 && index + 1 < chunkEnd)
            {
                // All positions wrapped: continue with the first word of the next length.
                length++;
                Array.Clear(digits, 0, length);
                Md5SingleBlock.PreparePadding(block, length);
                for (var i = 0; i < length; i++)
                {
                    block[i] = alphabet[0];
                }
            }
        }
    }
}
