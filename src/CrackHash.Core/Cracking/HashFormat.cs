namespace CrackHash.Core.Cracking;

public static class HashFormat
{
    /// <summary>Accepts 32 hex characters in any case and returns them lower-cased.</summary>
    public static bool TryNormalize(string? hash, out string normalized)
    {
        normalized = string.Empty;
        if (hash is null)
        {
            return false;
        }

        var trimmed = hash.Trim();
        if (trimmed.Length != 32 || !trimmed.All(char.IsAsciiHexDigit))
        {
            return false;
        }

        normalized = trimmed.ToLowerInvariant();
        return true;
    }
}
