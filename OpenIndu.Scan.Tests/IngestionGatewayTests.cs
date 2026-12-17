using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;
using OpenIndu.Scan.Core;
using OpenIndu.Scan.Gateway;

namespace OpenIndu.Scan.Tests;

public class IngestionGatewayTests
{
    [Fact]
    public async Task ConcurrentSubmissions_ArePersistedExactlyOnce()
    {
        var sink = new RecordingSink();
        await using var gateway = new IngestionGateway(sink, new(Capacity: 32, Workers: 4));
        var results = await Task.WhenAll(Enumerable.Range(0, 2_000).Select(i =>
            gateway.SubmitAsync(Request($"id-{i}")).AsTask()));

        Assert.All(results, r => Assert.Equal(IngestionStatus.Persisted, r.Status));
        Assert.Equal(2_000, sink.Items.Count);
        Assert.Equal(2_000, sink.Items.Keys.Distinct().Count());
        Assert.Equal(0, gateway.GetMetrics().QueueDepth);
    }

    [Fact]
    public async Task DuplicateId_ReusesOriginalDurableOutcome()
    {
        var sink = new RecordingSink(delay: TimeSpan.FromMilliseconds(20));
        await using var gateway = new IngestionGateway(sink, new(Capacity: 8, Workers: 1));
        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ =>
            gateway.SubmitAsync(Request("same-id")).AsTask()));

        Assert.Single(sink.Items);
        Assert.Single(results.Where(x => x.Status == IngestionStatus.Persisted));
        Assert.Equal(19, results.Count(x => x.Status == IngestionStatus.Duplicate));
        Assert.All(results, x => Assert.True(x.IsSuccess));
    }

    [Fact]
    public async Task RejectPolicy_ReportsOverloadInsteadOfDroppingSilently()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sink = new RecordingSink(gate: gate.Task);
        await using var gateway = new IngestionGateway(sink, new(Capacity: 1, Workers: 1, OverloadPolicy.Reject));

        var first = gateway.SubmitAsync(Request("one")).AsTask();
        await sink.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var second = gateway.SubmitAsync(Request("two")).AsTask();
        var third = await gateway.SubmitAsync(Request("three"));
        Assert.Equal(IngestionStatus.Rejected, third.Status);

        gate.SetResult();
        Assert.True((await first).IsSuccess);
        Assert.True((await second).IsSuccess);
        Assert.Equal(1, gateway.GetMetrics().Rejected);
    }

    [Theory]
    [InlineData("", "device", "OK")]
    [InlineData("id", "", "OK")]
    [InlineData("id", "device", "UNKNOWN")]
    public async Task InvalidContract_IsRejectedBeforeQueue(string id, string device, string result)
    {
        var sink = new RecordingSink();
        await using var gateway = new IngestionGateway(sink);
        var actual = await gateway.SubmitAsync(Request(id) with { DeviceId = device, Result = result });
        Assert.Equal(IngestionStatus.Invalid, actual.Status);
        Assert.Empty(sink.Items);
    }

    [Fact]
    public async Task SinkFailure_IsObservableAndNotReportedAsPersisted()
    {
        await using var gateway = new IngestionGateway(new FailingSink());
        var actual = await gateway.SubmitAsync(Request("failure"));
        Assert.Equal(IngestionStatus.Failed, actual.Status);
        Assert.False(actual.IsSuccess);
        Assert.Contains("synthetic", actual.Error);
    }

    [Fact]
    public async Task SingleWorker_PreservesSubmissionSequence()
    {
        var sink = new RecordingSink();
        await using var gateway = new IngestionGateway(sink, new(Capacity: 32, Workers: 1));
        for (var i = 0; i < 100; i++) Assert.True((await gateway.SubmitAsync(Request($"ordered-{i}"))).IsSuccess);
        Assert.Equal(Enumerable.Range(1, 100).Select(x => (long)x), sink.Sequences);
    }

    [Fact]
    public async Task DatabaseSink_PersistsOnlyAfterSuccessfulWrite()
    {
        var directory = Path.Combine(Path.GetTempPath(), "openindu-ingress-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var database = new Database(Path.Combine(directory, "records.db"));
            await using var gateway = new IngestionGateway(new DatabaseIngestionSink(database));
            var request = Request("sqlite-1") with
            {
                ProductId = "PRODUCT-001",
                Attributes = new Dictionary<string, string> { ["channel"] = "Line scanner" }
            };
            var result = await gateway.SubmitAsync(request);
            Assert.Equal(IngestionStatus.Persisted, result.Status);
            var rows = database.QueryRecords(DateTime.Now.AddDays(-1), DateTime.Now.AddDays(1), "PRODUCT-001");
            var row = Assert.Single(rows);
            Assert.Equal("device", row.DeviceId);
            Assert.Equal("Line scanner", row.Channel);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, true);
        }
    }

    private static IngestionRequest Request(string id) =>
        new(id, "device", "product", DateTimeOffset.UtcNow, "OK", "tester");

    private sealed class RecordingSink(TimeSpan? delay = null, Task? gate = null) : IIngestionSink
    {
        public ConcurrentDictionary<string, long> Items { get; } = new();
        public ConcurrentQueue<long> Sequences { get; } = new();
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask PersistAsync(IngestionRequest request, long sequence, CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            if (gate != null) await gate.WaitAsync(cancellationToken);
            if (delay.HasValue) await Task.Delay(delay.Value, cancellationToken);
            if (!Items.TryAdd(request.RequestId, sequence)) throw new InvalidOperationException("duplicate");
            Sequences.Enqueue(sequence);
        }
    }

    private sealed class FailingSink : IIngestionSink
    {
        public ValueTask PersistAsync(IngestionRequest request, long sequence, CancellationToken cancellationToken) =>
            ValueTask.FromException(new IOException("synthetic persistence failure"));
    }
}
