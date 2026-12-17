using System.Collections.Concurrent;
using System.Threading.Channels;
using OpenIndu.Scan.Core;

namespace OpenIndu.Scan.Gateway;

public sealed record IngestionRequest(
    string RequestId,
    string DeviceId,
    string ProductId,
    DateTimeOffset OccurredAt,
    string Result,
    string Operator,
    IReadOnlyDictionary<string, string>? Attributes = null);

public enum IngestionStatus
{
    Persisted,
    Duplicate,
    Rejected,
    Invalid,
    Failed
}

public sealed record IngestionResult(
    string RequestId,
    IngestionStatus Status,
    long Sequence,
    string? Error = null)
{
    public bool IsSuccess => Status is IngestionStatus.Persisted or IngestionStatus.Duplicate;
}

public enum OverloadPolicy { Wait, Reject }

public sealed record IngestionOptions(
    int Capacity = 4096,
    int Workers = 1,
    OverloadPolicy OverloadPolicy = OverloadPolicy.Wait,
    TimeSpan? EnqueueTimeout = null,
    int IdempotencyCapacity = 100_000)
{
    public TimeSpan EffectiveEnqueueTimeout => EnqueueTimeout ?? TimeSpan.FromSeconds(5);
}

/// <summary>
/// The sink defines the durability boundary: a Persisted result is returned only after
/// this method completes. Implementations must make the write durable or throw.
/// </summary>
public interface IIngestionSink
{
    ValueTask PersistAsync(IngestionRequest request, long sequence, CancellationToken cancellationToken);
}

/// <summary>Production sink for the existing SQLite traceability store.</summary>
public sealed class DatabaseIngestionSink(Database database) : IIngestionSink
{
    public ValueTask PersistAsync(IngestionRequest request, long sequence, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var channel = request.Attributes != null && request.Attributes.TryGetValue("channel", out var value)
            ? value : request.DeviceId;
        var record = new ScanRecord
        {
            ScanTime = request.OccurredAt.LocalDateTime,
            Barcode = request.ProductId ?? "",
            DeviceId = request.DeviceId,
            Channel = channel,
            Result = request.Result,
            Operator = request.Operator ?? ""
        };
        database.InsertCycle(new ScanCycle { StartedAt = record.ScanTime, FinishedAt = record.ScanTime, Result = record.Result, Operator = record.Operator, Mode = "Gateway" }, [record]);
        return ValueTask.CompletedTask;
    }
}

public sealed record IngestionMetrics(
    long Submitted,
    long Persisted,
    long Duplicates,
    long Rejected,
    long Failed,
    long QueueDepth,
    long PeakQueueDepth);

/// <summary>
/// UI-independent bounded ingestion pipeline. Ordering is stable per process when Workers=1.
/// With multiple workers, assignment order is stable but completion order is intentionally not guaranteed.
/// </summary>
public sealed class IngestionGateway : IAsyncDisposable
{
    private sealed record WorkItem(IngestionRequest Request, long Sequence, TaskCompletionSource<IngestionResult> Completion);

    private readonly IngestionOptions _options;
    private readonly IIngestionSink _sink;
    private readonly Channel<WorkItem> _channel;
    private readonly ConcurrentDictionary<string, Task<IngestionResult>> _idempotency = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<string> _completedIds = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Task[] _workers;
    private long _sequence;
    private long _submitted;
    private long _persisted;
    private long _duplicates;
    private long _rejected;
    private long _failed;
    private long _peakQueueDepth;
    private int _completedIdCount;

    public IngestionGateway(IIngestionSink sink, IngestionOptions? options = null)
    {
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
        _options = options ?? new IngestionOptions();
        if (_options.Capacity <= 0) throw new ArgumentOutOfRangeException(nameof(options), "Capacity must be positive.");
        if (_options.Workers <= 0) throw new ArgumentOutOfRangeException(nameof(options), "Workers must be positive.");
        if (_options.IdempotencyCapacity <= 0) throw new ArgumentOutOfRangeException(nameof(options), "IdempotencyCapacity must be positive.");

        _channel = Channel.CreateBounded<WorkItem>(new BoundedChannelOptions(_options.Capacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = _options.Workers == 1,
            SingleWriter = false,
            AllowSynchronousContinuations = false
        });
        _workers = Enumerable.Range(0, _options.Workers).Select(_ => Task.Run(ConsumeAsync)).ToArray();
    }

    public async ValueTask<IngestionResult> SubmitAsync(IngestionRequest request, CancellationToken cancellationToken = default)
    {
        var validationError = Validate(request);
        if (validationError != null) return new(request?.RequestId ?? "", IngestionStatus.Invalid, 0, validationError);

        Interlocked.Increment(ref _submitted);
        var completion = new TaskCompletionSource<IngestionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sequence = Interlocked.Increment(ref _sequence);
        var item = new WorkItem(request, sequence, completion);
        var existing = _idempotency.GetOrAdd(request.RequestId, completion.Task);
        if (!ReferenceEquals(existing, completion.Task))
        {
            Interlocked.Increment(ref _duplicates);
            var original = await existing.WaitAsync(cancellationToken).ConfigureAwait(false);
            return original with { Status = original.IsSuccess ? IngestionStatus.Duplicate : original.Status };
        }

        if (!await EnqueueAsync(item, cancellationToken).ConfigureAwait(false))
        {
            _idempotency.TryRemove(request.RequestId, out _);
            Interlocked.Increment(ref _rejected);
            return new(request.RequestId, IngestionStatus.Rejected, sequence, "Queue capacity or enqueue timeout exceeded.");
        }

        return await completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<bool> EnqueueAsync(WorkItem item, CancellationToken callerToken)
    {
        if (_options.OverloadPolicy == OverloadPolicy.Reject && !_channel.Writer.TryWrite(item)) return false;
        if (_options.OverloadPolicy == OverloadPolicy.Wait)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(callerToken, _stop.Token);
            timeout.CancelAfter(_options.EffectiveEnqueueTimeout);
            try { await _channel.Writer.WriteAsync(item, timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return false; }
            catch (ChannelClosedException) { return false; }
        }

        var depth = _channel.Reader.Count;
        UpdatePeak(depth);
        return true;
    }

    private async Task ConsumeAsync()
    {
        await foreach (var item in _channel.Reader.ReadAllAsync(_stop.Token).ConfigureAwait(false))
        {
            try
            {
                await _sink.PersistAsync(item.Request, item.Sequence, _stop.Token).ConfigureAwait(false);
                Interlocked.Increment(ref _persisted);
                item.Completion.TrySetResult(new(item.Request.RequestId, IngestionStatus.Persisted, item.Sequence));
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested)
            {
                item.Completion.TrySetResult(new(item.Request.RequestId, IngestionStatus.Failed, item.Sequence, "Gateway stopped."));
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref _failed);
                item.Completion.TrySetResult(new(item.Request.RequestId, IngestionStatus.Failed, item.Sequence, ex.Message));
            }
            TrackCompleted(item.Request.RequestId);
        }
    }

    private void TrackCompleted(string requestId)
    {
        _completedIds.Enqueue(requestId);
        var count = Interlocked.Increment(ref _completedIdCount);
        while (count > _options.IdempotencyCapacity && _completedIds.TryDequeue(out var expired))
        {
            _idempotency.TryRemove(expired, out _);
            count = Interlocked.Decrement(ref _completedIdCount);
        }
    }

    private static string? Validate(IngestionRequest? request)
    {
        if (request == null) return "Request is required.";
        if (string.IsNullOrWhiteSpace(request.RequestId) || request.RequestId.Length > 128) return "RequestId is required and limited to 128 characters.";
        if (string.IsNullOrWhiteSpace(request.DeviceId) || request.DeviceId.Length > 128) return "DeviceId is required and limited to 128 characters.";
        if (request.ProductId?.Length > 512) return "ProductId is limited to 512 characters.";
        if (request.Result is not ("OK" or "NG")) return "Result must be OK or NG.";
        return null;
    }

    private void UpdatePeak(long depth)
    {
        long peak;
        while (depth > (peak = Volatile.Read(ref _peakQueueDepth)) &&
               Interlocked.CompareExchange(ref _peakQueueDepth, depth, peak) != peak) { }
    }

    public IngestionMetrics GetMetrics() => new(
        Volatile.Read(ref _submitted), Volatile.Read(ref _persisted), Volatile.Read(ref _duplicates),
        Volatile.Read(ref _rejected), Volatile.Read(ref _failed), _channel.Reader.Count,
        Volatile.Read(ref _peakQueueDepth));

    public async ValueTask DisposeAsync()
    {
        _channel.Writer.TryComplete();
        try { await Task.WhenAll(_workers).WaitAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false); }
        finally { _stop.Cancel(); _stop.Dispose(); }
    }
}
