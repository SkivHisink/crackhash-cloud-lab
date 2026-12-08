namespace CrackHash.Core.Cracking;

/// <summary>
/// Ordered space of all words over <see cref="Alphabet"/> with length 1..<see cref="MaxLength"/>.
/// Words are ordered by length first, then lexicographically by alphabet position.
/// Every word has a stable global index in [0, <see cref="TotalWords"/>).
/// </summary>
public sealed class WordSpace
{
    /// <summary>MD5 single-block limit is 55 bytes; keep a practical cap well below it.</summary>
    public const int MaxSupportedLength = 12;

    private readonly long[] _lengthOffsets; // _lengthOffsets[l] = index of the first word of length l (1-based l)
    private readonly long[] _powers;        // _powers[l] = |alphabet|^l

    public WordSpace(string alphabet, int maxLength)
    {
        ArgumentException.ThrowIfNullOrEmpty(alphabet);
        if (maxLength < 1 || maxLength > MaxSupportedLength)
        {
            throw new ArgumentOutOfRangeException(nameof(maxLength), maxLength, $"maxLength must be in [1, {MaxSupportedLength}]");
        }

        if (alphabet.Distinct().Count() != alphabet.Length)
        {
            throw new ArgumentException("Alphabet symbols must be unique", nameof(alphabet));
        }

        if (alphabet.Any(ch => ch > 127))
        {
            throw new ArgumentException("Alphabet must contain ASCII symbols only", nameof(alphabet));
        }

        Alphabet = alphabet;
        MaxLength = maxLength;
        AlphabetBytes = alphabet.Select(ch => (byte)ch).ToArray();

        _powers = new long[maxLength + 1];
        _lengthOffsets = new long[maxLength + 2];
        _powers[0] = 1;
        _lengthOffsets[1] = 0;
        checked
        {
            for (var l = 1; l <= maxLength; l++)
            {
                _powers[l] = _powers[l - 1] * alphabet.Length;
                _lengthOffsets[l + 1] = _lengthOffsets[l] + _powers[l];
            }
        }

        TotalWords = _lengthOffsets[maxLength + 1];
    }

    public string Alphabet { get; }

    public byte[] AlphabetBytes { get; }

    public int MaxLength { get; }

    public long TotalWords { get; }

    /// <summary>
    /// Half-open index range [Start, End) of part <paramref name="partNumber"/> when the space
    /// is split into <paramref name="partCount"/> nearly equal contiguous parts.
    /// </summary>
    public (long Start, long End) GetPartRange(int partNumber, int partCount)
    {
        if (partCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(partCount), partCount, "partCount must be positive");
        }

        if (partNumber < 0 || partNumber >= partCount)
        {
            throw new ArgumentOutOfRangeException(nameof(partNumber), partNumber, "partNumber must be in [0, partCount)");
        }

        var start = (long)((Int128)TotalWords * partNumber / partCount);
        var end = (long)((Int128)TotalWords * (partNumber + 1) / partCount);
        return (start, end);
    }

    /// <summary>Decomposes a global index into word length and per-position alphabet digits.</summary>
    public int Decompose(long index, Span<int> digits)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, TotalWords);

        var length = 1;
        while (index >= _lengthOffsets[length + 1])
        {
            length++;
        }

        var local = index - _lengthOffsets[length];
        var radix = AlphabetBytes.Length;
        for (var pos = length - 1; pos >= 0; pos--)
        {
            digits[pos] = (int)(local % radix);
            local /= radix;
        }

        return length;
    }

    public string GetWord(long index)
    {
        Span<int> digits = stackalloc int[MaxLength];
        var length = Decompose(index, digits);
        return string.Create(length, (digits: digits.ToArray(), alphabet: Alphabet), static (span, state) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                span[i] = state.alphabet[state.digits[i]];
            }
        });
    }
}
