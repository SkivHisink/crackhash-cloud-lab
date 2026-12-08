using System.Security.Cryptography;
using System.Text;
using CrackHash.Core.Cracking;

namespace CrackHash.Core.Tests;

public class BruteForcerTests
{
    private static string Md5(string word) => Convert.ToHexStringLower(MD5.HashData(Encoding.ASCII.GetBytes(word)));

    [Fact]
    public void Crack_FindsLabExampleWord()
    {
        var space = new WordSpace(Alphabets.LowercaseAndDigits, 4);

        var found = BruteForcer.Crack("e2fc714c4727ee9395f324cd2e7f331f", space, 0, space.TotalWords, threads: 4, CancellationToken.None);

        Assert.Equal(["abcd"], found);
    }

    [Theory]
    [InlineData("a")]
    [InlineData("z9")]
    [InlineData("999")]
    [InlineData("0a0a")]
    public void Crack_FindsWordWhenSplitIntoParts(string word)
    {
        var space = new WordSpace(Alphabets.LowercaseAndDigits, 4);
        var hash = Md5(word);
        var found = new List<string>();

        for (var part = 0; part < 5; part++)
        {
            var (start, end) = space.GetPartRange(part, 5);
            found.AddRange(BruteForcer.Crack(hash, space, start, end, threads: 2, CancellationToken.None));
        }

        Assert.Equal([word], found);
    }

    [Fact]
    public void Crack_HandlesEveryBoundaryOfSmallSpace()
    {
        // Every single word must be found exactly by the part that owns it, including words that sit
        // at part edges and at length transitions inside a chunk.
        var space = new WordSpace("ab9", 4);
        for (long index = 0; index < space.TotalWords; index++)
        {
            var word = space.GetWord(index);
            var hash = Md5(word);
            var owners = 0;
            for (var part = 0; part < 4; part++)
            {
                var (start, end) = space.GetPartRange(part, 4);
                var found = BruteForcer.Crack(hash, space, start, end, threads: 1, CancellationToken.None);
                if (found.Count > 0)
                {
                    Assert.Equal([word], found);
                    Assert.InRange(index, start, end - 1);
                    owners++;
                }
            }

            Assert.Equal(1, owners);
        }
    }

    [Fact]
    public void Crack_ReturnsEmptyWhenNothingMatches()
    {
        var space = new WordSpace("abc", 3);

        Assert.Empty(BruteForcer.Crack(Md5("zzz"), space, 0, space.TotalWords, threads: 2, CancellationToken.None));
    }

    [Fact]
    public void Crack_ReportsProgressForWholeRange()
    {
        var space = new WordSpace(Alphabets.LowercaseAndDigits, 4);
        long checkedWords = 0;

        BruteForcer.Crack(Md5("zzzz"), space, 100, space.TotalWords, threads: 3, CancellationToken.None,
            n => Interlocked.Add(ref checkedWords, n));

        Assert.Equal(space.TotalWords - 100, checkedWords);
    }

    [Fact]
    public void Crack_HonoursCancellation()
    {
        var space = new WordSpace(Alphabets.LowercaseAndDigits, 7);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() =>
            BruteForcer.Crack(Md5("abcdefg"), space, 0, space.TotalWords, threads: 2, cts.Token));
    }
}
