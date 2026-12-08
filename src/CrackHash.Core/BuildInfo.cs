using System.Reflection;

namespace CrackHash.Core;

/// <summary>Version stamped into images at build time (see Dockerfiles); exposed via /version.</summary>
public static class BuildInfo
{
    public static string Version { get; } =
        Environment.GetEnvironmentVariable("CRACKHASH_VERSION")
        ?? Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? "dev";

    public static string Commit { get; } = Environment.GetEnvironmentVariable("CRACKHASH_COMMIT") ?? "unknown";
}
