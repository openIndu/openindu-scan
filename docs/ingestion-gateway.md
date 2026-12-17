# Bounded ingestion gateway

`IngestionGateway` is the northbound request pipeline for integrations that must not execute on the WinForms UI thread. `DatabaseIngestionSink` persists into the existing SQLite traceability store. An HTTP, MQTT, or fieldbus host can translate its wire request into `IngestionRequest` without changing durability or overload semantics.

## Contract and guarantees

| Concern | Contract |
| --- | --- |
| Required fields | `requestId`, `deviceId`, `occurredAt`, `result` (`OK`/`NG`) |
| Optional fields | `productId`, `operator`, string attributes |
| Idempotency | `requestId` is process-wide; concurrent duplicates share the first durable outcome and return `Duplicate` after it succeeds; completed IDs use a bounded recent-result window |
| Durability boundary | `Persisted` is returned only after `IIngestionSink.PersistAsync` completes; a sink exception returns `Failed` |
| Ordering | `Workers=1` preserves assigned sequence order; multiple workers trade completion ordering for throughput |
| Backpressure | The queue is bounded. `Wait` applies a configurable enqueue timeout; `Reject` returns `Rejected` immediately when full |
| Shutdown | Disposal completes the writer and drains accepted work before cancelling workers |
| Observability | Submitted, persisted, duplicate, rejected, failed, current-depth, and peak-depth counters are readable |

An accepted queue write is not reported as persistence. Callers must inspect `IngestionResult`; a timeout, rejection, or sink failure is explicit and can be retried with the same request ID. Queue state and the completed-ID window are bounded. `Wait` also requires the transport host to cap concurrent callers; use `Reject` when an immediate hard admission bound is required. The current idempotency index is process-local. A production HTTP host that needs restart-stable idempotency must back it with a database unique key before enabling external traffic.

## Reproducible load test

The benchmark uses synthetic data and an in-memory sink so it measures gateway scheduling, bounds, and accounting rather than SQLite or network latency.

```powershell
dotnet run --project OpenIndu.Scan.Benchmarks -c Release -- `
  --requests 100000 --concurrency 100000 --capacity 4096 `
  --workers 8 --output benchmark-result.json
```

The command exits non-zero if any request is unaccounted. In the normal wait scenario, the expected result is also zero failures. Its JSON includes OS, runtime, processor count, concurrency, throughput, p50/p95/p99 latency, failure count, silent-loss count, peak memory, CPU time, and peak queue depth. CI runs a smaller smoke scenario; the 100,000-request run remains opt-in because hosted-runner performance is not a product SLA.

To reproduce hard overload, slow the synthetic sink and use immediate rejection. Rejected requests are expected and explicitly accounted; the command fails only if `processed + failures != requests`:

```powershell
dotnet run --project OpenIndu.Scan.Benchmarks -c Release -- `
  --requests 10000 --concurrency 512 --capacity 32 --workers 2 `
  --overload reject --sink-delay-ms 1 --output overload-result.json
```

Results are environment-specific. An in-memory benchmark is evidence for bounded pipeline behavior, not a claim that SQLite, a scanner, the network, or a specific PC sustains the same throughput.

Committed evidence from the latest local run is stored in [`benchmarks/ingestion-100k-windows.json`](benchmarks/ingestion-100k-windows.json); the forced-overload evidence is [`benchmarks/ingestion-overload-windows.json`](benchmarks/ingestion-overload-windows.json). Regenerate both on target hardware before setting a production SLA.
