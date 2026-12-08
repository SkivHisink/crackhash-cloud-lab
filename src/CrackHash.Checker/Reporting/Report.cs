using System.Text.Json.Serialization;

namespace CrackHash.Checker.Reporting;

[JsonConverter(typeof(JsonStringEnumConverter<CheckStatus>))]
public enum CheckStatus
{
    Pass,
    Fail,
    Warn,

    /// <summary>The platform failed (quota, preempted node...), not the submission: the attempt may be repeated.</summary>
    InfraError,
    Skipped,
}

public sealed record CheckItem(string Id, string Title, CheckStatus Status, IReadOnlyList<string> Problems, bool Blocking);

public sealed record TimelineEntry(double AtSeconds, string Message);

public sealed class ScenarioResult
{
    public required string Id { get; init; }

    public required string Title { get; init; }

    public CheckStatus Status { get; set; } = CheckStatus.Skipped;

    public string? Reason { get; set; }

    public double DurationSeconds { get; set; }

    public List<string> Evidence { get; } = [];

    public List<TimelineEntry> Timeline { get; } = [];
}

public sealed record Calibration(double Length4Seconds, double Length5Seconds, int LongLength, double ExpectedLongSeconds, double LongTimeoutSeconds);

public sealed class SubmissionInfo
{
    public string? Repository { get; init; }

    public string? Commit { get; init; }

    public string? Path { get; init; }

    public List<string> Images { get; } = [];
}

public sealed class CheckReport
{
    public required string AttemptId { get; init; }

    public required string Student { get; init; }

    public int Lab { get; init; } = 3;

    public required string CheckerVersion { get; init; }

    public DateTimeOffset StartedAt { get; init; }

    public DateTimeOffset FinishedAt { get; set; }

    public string Namespace { get; init; } = string.Empty;

    public bool PolicyRelaxed { get; init; }

    public SubmissionInfo Submission { get; init; } = new();

    public List<CheckItem> StaticChecks { get; } = [];

    public Calibration? Calibration { get; set; }

    public List<ScenarioResult> Scenarios { get; } = [];

    public string? Error { get; set; }

    public CheckStatus Verdict
    {
        get
        {
            if (Error is not null || StaticChecks.Any(c => c.Status == CheckStatus.Fail))
            {
                return Scenarios.Any(s => s.Status == CheckStatus.InfraError) ? CheckStatus.InfraError : CheckStatus.Fail;
            }

            if (Scenarios.Any(s => s.Status == CheckStatus.InfraError))
            {
                return CheckStatus.InfraError;
            }

            return Scenarios.Count > 0 && Scenarios.All(s => s.Status == CheckStatus.Pass) ? CheckStatus.Pass : CheckStatus.Fail;
        }
    }
}
