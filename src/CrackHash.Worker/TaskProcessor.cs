using System.Diagnostics;
using CrackHash.Core.Contracts.Generated;
using CrackHash.Core.Cracking;
using Prometheus;

namespace CrackHash.Worker;

/// <summary>A task that can never succeed (bad hash, bad part numbers...). It must not be retried.</summary>
public sealed class InvalidTaskException(string message) : Exception(message);

public static class WorkerMetrics
{
    public static readonly Counter Tasks = Metrics.CreateCounter(
        "crackhash_worker_tasks_total", "Tasks by outcome (completed, rejected, requeued, cancelled).", "outcome");

    public static readonly Counter WordsChecked = Metrics.CreateCounter(
        "crackhash_worker_words_checked_total", "Candidate words hashed and compared.");

    public static readonly Gauge Busy = Metrics.CreateGauge(
        "crackhash_worker_busy", "1 while the worker is brute-forcing a task.");

    public static readonly Histogram TaskDuration = Metrics.CreateHistogram(
        "crackhash_worker_task_duration_seconds",
        "Wall time spent on one task.",
        new HistogramConfiguration { Buckets = Histogram.ExponentialBuckets(0.25, 2, 12) });
}

public sealed class TaskProcessor(WorkerOptions options, ILogger<TaskProcessor> logger)
{
    public void Validate(CrackHashManagerRequest task)
    {
        if (string.IsNullOrWhiteSpace(task.RequestId))
        {
            throw new InvalidTaskException("RequestId is empty");
        }

        if (!HashFormat.TryNormalize(task.Hash, out _))
        {
            throw new InvalidTaskException("Hash is not an MD5 hex digest");
        }

        if (task.PartCount < 1 || task.PartNumber < 0 || task.PartNumber >= task.PartCount)
        {
            throw new InvalidTaskException($"Invalid part {task.PartNumber}/{task.PartCount}");
        }

        if (task.MaxLength < 1 || task.MaxLength > Math.Min(options.MaxLengthLimit, WordSpace.MaxSupportedLength))
        {
            throw new InvalidTaskException($"MaxLength {task.MaxLength} is outside the supported range");
        }

        if (task.Alphabet.Count == 0 || task.Alphabet.Any(s => s is null || s.Length != 1))
        {
            throw new InvalidTaskException("Alphabet must be a non-empty list of single characters");
        }
    }

    public CrackHashWorkerResponse Process(CrackHashManagerRequest task, CancellationToken cancellationToken)
    {
        Validate(task);

        WordSpace space;
        try
        {
            space = new WordSpace(string.Concat(task.Alphabet), task.MaxLength);
        }
        catch (ArgumentException ex)
        {
            throw new InvalidTaskException(ex.Message);
        }

        var (start, end) = space.GetPartRange(task.PartNumber, task.PartCount);
        logger.LogInformation("Task {RequestId} part {Part}/{PartCount}: {Words} words, {Threads} threads",
            task.RequestId, task.PartNumber, task.PartCount, end - start, options.EffectiveThreads);

        var stopwatch = Stopwatch.StartNew();
        WorkerMetrics.Busy.Set(1);
        IReadOnlyList<string> found;
        try
        {
            found = BruteForcer.Crack(task.Hash, space, start, end, options.EffectiveThreads, cancellationToken, n => WorkerMetrics.WordsChecked.Inc(n));
        }
        finally
        {
            WorkerMetrics.Busy.Set(0);
        }

        var elapsed = stopwatch.Elapsed;
        WorkerMetrics.TaskDuration.Observe(elapsed.TotalSeconds);
        logger.LogInformation("Task {RequestId} part {Part} done in {Elapsed:F1}s ({Rate:F1} M words/s), {Found} match(es)",
            task.RequestId, task.PartNumber, elapsed.TotalSeconds, (end - start) / Math.Max(elapsed.TotalSeconds, 1e-3) / 1e6, found.Count);

        var response = new CrackHashWorkerResponse { RequestId = task.RequestId, PartNumber = task.PartNumber };
        foreach (var word in found)
        {
            response.Answers.Add(word);
        }

        return response;
    }
}
