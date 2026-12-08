using CrackHash.Core.Cracking;

namespace CrackHash.Core.Tests;

public class WordSpaceTests
{
    [Fact]
    public void TotalWords_CountsAllLengths()
    {
        var space = new WordSpace("abc", 3);

        Assert.Equal(3 + 9 + 27, space.TotalWords);
    }

    [Fact]
    public void TotalWords_ForLabAlphabet()
    {
        var space = new WordSpace(Alphabets.LowercaseAndDigits, 4);

        Assert.Equal(36L + 1296 + 46656 + 1679616, space.TotalWords);
    }

    [Theory]
    [InlineData(0, "a")]
    [InlineData(2, "c")]
    [InlineData(3, "aa")]
    [InlineData(4, "ab")]
    [InlineData(11, "cc")]
    [InlineData(12, "aaa")]
    [InlineData(38, "ccc")]
    public void GetWord_OrdersByLengthThenAlphabet(long index, string expected)
    {
        Assert.Equal(expected, new WordSpace("abc", 3).GetWord(index));
    }

    [Fact]
    public void GetWord_IsBijective()
    {
        var space = new WordSpace("ab1", 4);
        var words = new HashSet<string>();

        for (long i = 0; i < space.TotalWords; i++)
        {
            Assert.True(words.Add(space.GetWord(i)));
        }

        Assert.Equal(space.TotalWords, words.Count);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(39)]
    [InlineData(50)]
    public void Parts_CoverSpaceContiguouslyWithoutOverlap(int partCount)
    {
        var space = new WordSpace("abc", 3);
        long expectedStart = 0;

        for (var part = 0; part < partCount; part++)
        {
            var (start, end) = space.GetPartRange(part, partCount);
            Assert.Equal(expectedStart, start);
            Assert.True(end >= start);
            expectedStart = end;
        }

        Assert.Equal(space.TotalWords, expectedStart);
    }

    [Fact]
    public void Parts_AreBalanced()
    {
        var space = new WordSpace(Alphabets.LowercaseAndDigits, 5);
        var sizes = Enumerable.Range(0, 7).Select(p => space.GetPartRange(p, 7)).Select(r => r.End - r.Start).ToList();

        Assert.True(sizes.Max() - sizes.Min() <= 1);
    }

    [Fact]
    public void Constructor_RejectsDuplicateSymbols()
    {
        Assert.Throws<ArgumentException>(() => new WordSpace("abca", 3));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(WordSpace.MaxSupportedLength + 1)]
    public void Constructor_RejectsUnsupportedLength(int maxLength)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WordSpace("abc", maxLength));
    }

    [Fact]
    public void GetPartRange_RejectsInvalidPart()
    {
        var space = new WordSpace("abc", 2);

        Assert.Throws<ArgumentOutOfRangeException>(() => space.GetPartRange(3, 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => space.GetPartRange(0, 0));
    }
}
