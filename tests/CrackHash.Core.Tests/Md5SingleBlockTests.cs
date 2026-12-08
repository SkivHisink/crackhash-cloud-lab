using System.Security.Cryptography;
using System.Text;
using CrackHash.Core.Cracking;

namespace CrackHash.Core.Tests;

public class Md5SingleBlockTests
{
    [Theory]
    [InlineData("", "d41d8cd98f00b204e9800998ecf8427e")]
    [InlineData("abcd", "e2fc714c4727ee9395f324cd2e7f331f")]
    [InlineData("The quick brown fox jumps over the lazy dog", "9e107d9d372bb6826bd81d3542a419d6")]
    public void Hash_MatchesKnownVectors(string message, string expected)
    {
        var digest = Md5SingleBlock.Hash(Encoding.ASCII.GetBytes(message));

        Assert.Equal(expected, digest.ToString());
    }

    [Fact]
    public void Hash_MatchesSystemMd5_ForAllSingleBlockLengths()
    {
        var random = new Random(12345);
        for (var length = 0; length <= Md5SingleBlock.MaxMessageLength; length++)
        {
            for (var sample = 0; sample < 20; sample++)
            {
                var message = new byte[length];
                random.NextBytes(message);

                var expected = Convert.ToHexStringLower(MD5.HashData(message));

                Assert.Equal(expected, Md5SingleBlock.Hash(message).ToString());
            }
        }
    }

    [Fact]
    public void Digest_ParseRoundTrips_AndIsCaseInsensitive()
    {
        var digest = Md5SingleBlock.Digest.Parse("E2FC714C4727EE9395F324CD2E7F331F");

        Assert.Equal("e2fc714c4727ee9395f324cd2e7f331f", digest.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("e2fc714c4727ee9395f324cd2e7f331")]
    [InlineData("z2fc714c4727ee9395f324cd2e7f331f")]
    public void Digest_RejectsInvalidHex(string hex)
    {
        Assert.Throws<FormatException>(() => Md5SingleBlock.Digest.Parse(hex));
    }
}
