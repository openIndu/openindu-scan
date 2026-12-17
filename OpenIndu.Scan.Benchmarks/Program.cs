using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using OpenIndu.Scan.Gateway;

var count = GetInt(args, "--requests", 100_000);
var concurrency = GetInt(args, "--concurrency", Math.Min(512, Environment.ProcessorCount * 32));
var capacity = GetInt(args, "--capacity", 4096);
var workers = GetInt(args, "--workers", Math.Max(1, Environment.ProcessorCount));
var sinkDelayMs = GetInt(args, "--sink-delay-ms", 0, allowZero: true);
var overload = string.Equals(GetString(args, "--overload"), "reject", StringComparison.OrdinalIgnoreCase)
    ? OverloadPolicy.Reject : OverloadPolicy.Wait;
var output = GetString(args, "--output");

var sink = new BenchmarkSink(sinkDelayMs);
await using var gateway = new IngestionGateway(sink, new(capacity, workers, overload, TimeSpan.FromMinutes(2)));
var latencies = new long[count];
var failed = new ConcurrentBag<IngestionResult>();
var process = Process.GetCurrentProcess();
var cpuBefore = process.TotalProcessorTime;
var memoryBefore = process.WorkingSet64;
var started = Stopwatch.GetTimestamp();

await Parallel.ForEachAsync(Enumerable.Range(0, count), new ParallelOptions { MaxDegreeOfParallelism = concurrency }, async (i, ct) =>
{
    var requestStarted = Stopwatch.GetTimestamp();
    var result = await gateway.SubmitAsync(new(
        $"benchmark-{i:D8}", $"device-{i % 8}", $"product-{i:D8}", DateTimeOffset.UtcNow, "OK", "benchmark"), ct);
    latencies[i] = Stopwatch.GetTimestamp() - requestStarted;
    if (!result.IsSuccess) failed.Add(result);
});

var elapsed = Stopwatch.GetElapsedTime(started);
process.Refresh();
Array.Sort(latencies);
var metrics = gateway.GetMetrics();
var report = new
{
    timestampUtc = DateTimeOffset.UtcNow,
    hardware = new { machine = Environment.MachineName, processors = Environment.ProcessorCount },
    os = Environment.OSVersion.ToString(),
    runtime = Environment.Version.ToString(),
    scenario = new { requests = count, concurrency, capacity, workers, overloadPolicy = overload.ToString(), sink = "in-memory durability simulator", sinkDelayMs },
    result = new
    {
        processed = sink.Count,
        failures = failed.Count,
        rejected = failed.Count(x => x.Status == IngestionStatus.Rejected),
        silentLoss = count - sink.Count - failed.Count,
        throughputPerSecond = Math.Round(count / elapsed.TotalSeconds, 2),
        elapsedMs = Math.Round(elapsed.TotalMilliseconds, 2),
        p50Ms = Percentile(latencies, .50),
        p95Ms = Percentile(latencies, .95),
        p99Ms = Percentile(latencies, .99),
        peakWorkingSetMiB = Math.Round(process.PeakWorkingSet64 / 1024d / 1024d, 2),
        workingSetDeltaMiB = Math.Round((process.WorkingSet64 - memoryBefore) / 1024d / 1024d, 2),
        cpuMs = Math.Round((process.TotalProcessorTime - cpuBefore).TotalMilliseconds, 2),
        queuePeak = metrics.PeakQueueDepth,
        queueFinal = metrics.QueueDepth
    }
};

var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
Console.WriteLine(json);
if (!string.IsNullOrWhiteSpace(output)) await File.WriteAllTextAsync(Path.GetFullPath(output), json);
return sink.Count + failed.Count == count ? 0 : 1;

static int GetInt(string[] args, string name, int fallback, bool allowZero = false)
{
    var index = Array.IndexOf(args, name);
    return index >= 0 && index + 1 < args.Length && int.TryParse(args[index + 1], out var value) && (allowZero ? value >= 0 : value > 0) ? value : fallback;
}

static string? GetString(string[] args, string name)
{
    var index = Array.IndexOf(args, name);
    return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
}

static double Percentile(long[] sortedTicks, double percentile)
{
    if (sortedTicks.Length == 0) return 0;
    var index = (int)Math.Ceiling(percentile * sortedTicks.Length) - 1;
    return Math.Round(sortedTicks[Math.Clamp(index, 0, sortedTicks.Length - 1)] * 1000d / Stopwatch.Frequency, 3);
}

sealed class BenchmarkSink(int delayMs) : IIngestionSink
{
    private readonly ConcurrentDictionary<string, long> _persisted = new(StringComparer.Ordinal);
    public int Count => _persisted.Count;

    public async ValueTask PersistAsync(IngestionRequest request, long sequence, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (delayMs > 0) await Task.Delay(delayMs, cancellationToken);
        if (!_persisted.TryAdd(request.RequestId, sequence)) throw new InvalidOperationException("Duplicate sink write.");
    }
}
