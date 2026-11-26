# Benchmarks

Publisher and temporary-run benchmarks for EasyRabbitFlow, built with [BenchmarkDotNet](https://benchmarkdotnet.org/) against a real
RabbitMQ broker. They exist to compare one version of the library with another **on the same machine**; the absolute
numbers depend on the hardware and on how the broker is reached, so do not read them as what a production deployment
will see.

## Running them

Docker must be running: a RabbitMQ container is started for the run (image `rabbitmq:4.3-management`, the one the test
suite uses; override it with the `RABBITMQ_IMAGE` environment variable).

```bash
# everything (about 10 minutes)
dotnet run -c Release --project benchmarks/EasyRabbitFlow.Benchmarks -- --filter "*"

# one group
dotnet run -c Release --project benchmarks/EasyRabbitFlow.Benchmarks -- --filter "*BatchPublish*"
```

To publish to a broker that is already running instead of a container, set `RABBITFLOW_BENCH_HOST` (and, when they
differ from the defaults, `RABBITFLOW_BENCH_PORT`, `RABBITFLOW_BENCH_USER`, `RABBITFLOW_BENCH_PASSWORD`).

BenchmarkDotNet writes its reports to `BenchmarkDotNet.Artifacts/results/`.

## What is measured

Every publisher benchmark publishes to one classic durable queue that keeps at most 1,000 messages and drops the oldest
(`x-max-length = 1000`, `x-overflow = drop-head`), so a long run measures the publish path and not a broker that fills
up. Messages are transient, with a JSON body of the stated size. Logging is registered without a Debug provider.

| Benchmark | One operation is | Variants |
|---|---|---|
| `SinglePublishBenchmarks` | one `PublishAsync`, awaited | body of 200 B and 4 KB; `Mandatory` off and on |
| `ConcurrentPublishBenchmarks` | one message out of 1,000 `PublishAsync` calls issued by several publishers at once | 16 and 64 publishers |
| `BatchPublishBenchmarks` | one `PublishBatchAsync` call (time and allocation are **per batch**) | 10, 100 and 1,000 messages; `Transactional` and `Confirm`; `Mandatory` off and on |
| `TemporaryRunBenchmarks` | one message out of an `IRabbitFlowTemporary.RunAsync` over 1,000 messages with a handler that does nothing (the run's own connection and queue are included, spread over the 1,000) | body of 200 B and 4 KB; `PrefetchCount` 10 and 100 |
| `ConcurrentTemporaryRunBenchmarks` | a wave of temporary runs of 10 messages started at the same time, each with its own connection and queue | 16 and 64 runs at once |

A benchmark throws if a publish reports failure, so it never measures the error path by accident.

## Results: v8.4.1 → v9.0.0

Environment of both runs: Windows 11, Intel Core Ultra 7 155H (16 cores), .NET 8.0.34, RabbitMQ 4.3 in Docker Desktop
on the same machine, BenchmarkDotNet 0.15.8, 3 warm-up and 10 measured iterations. "Error" is BenchmarkDotNet's 99.9 %
confidence half-interval. Differences smaller than the error columns are noise.

The publisher figures were measured against a **classic** queue with **transient** messages on a broker running on the
same machine. Do not carry them over to quorum queues, persistent messages, a remote broker or a broker under
pressure: there the broker's share of each round trip is larger, and the gain of the library's changes relative to the
total is different.

### Batch publishing (per batch)

| Messages | Mode | Mandatory | v8.4.1 | v9.0.0 | Change | Allocated v8.4.1 → v9.0.0 |
|---:|---|---|---:|---:|---|---|
| 10 | Confirm | no | 9.63 ms ± 0.41 | 1.08 ms ± 0.05 | **8.9× faster** | 31.6 KB → 17.2 KB |
| 100 | Confirm | no | 70.4 ms ± 2.1 | 4.37 ms ± 0.44 | **16× faster** | 185.6 KB → 168.3 KB |
| 1,000 | Confirm | no | 699 ms ± 63 | 42.4 ms ± 2.4 | **16× faster** | 1,725 KB → 1,678 KB |
| 10 | Confirm | yes | 9.39 ms ± 0.39 | 6.70 ms ± 0.24 | 1.4× faster | 31.6 KB → 17.9 KB |
| 100 | Confirm | yes | 77.1 ms ± 13.7 | 69.0 ms ± 3.5 | within noise | 185.6 KB → 171.9 KB |
| 1,000 | Confirm | yes | 857 ms ± 283 | 683 ms ± 98 | within noise | 1,726 KB → 1,712 KB |
| 10 | Transactional | no | 3.72 ms ± 1.00 | 3.21 ms ± 0.26 | unchanged | 20.3 KB → 20.2 KB |
| 100 | Transactional | no | 6.93 ms ± 1.05 | 6.64 ms ± 0.26 | unchanged | 63.9 KB → 63.8 KB |
| 1,000 | Transactional | no | 43.2 ms ± 14.1 | 37.2 ms ± 3.5 | unchanged | 845 KB → 845 KB |

What changed in v9.0.0:

- A `Confirm` batch without `Mandatory` sends its messages in windows of up to 128 and awaits the confirmations of a
  window together, instead of one broker round trip per message. This is where the 9–16× comes from, and it brings a
  `Confirm` batch level with a `Transactional` one.
- A `Confirm` batch rents its channel from the publisher's pool instead of opening and closing one per batch. That is
  the gain left in the 10-message `Mandatory` case (about 2.7 ms per batch) and the drop in allocation for small batches.
- A `Confirm` batch with `Mandatory = true` still publishes one message at a time, on purpose: it stops at the first
  message the broker cannot route and sends nothing after it. Its cost stays proportional to the number of messages.

### Single publishing (per message)

| Scenario | v8.4.1 | v9.0.0 | Allocated v8.4.1 → v9.0.0 |
|---|---:|---:|---|
| One at a time, 200 B | 923 µs ± 120 | 693 µs ± 58 | 2.57 KB → 2.38 KB |
| One at a time, 200 B, `Mandatory` | 892 µs ± 190 | 688 µs ± 52 | 2.57 KB → 2.38 KB |
| One at a time, 4 KB | 774 µs ± 75 | 754 µs ± 32 | 6.38 KB → 6.18 KB |
| One at a time, 4 KB, `Mandatory` | 803 µs ± 54 | 824 µs ± 139 | 6.38 KB → 6.18 KB |
| 16 concurrent publishers | 89.2 µs ± 20.6 | 86.6 µs ± 10.0 | 2.67 KB → 2.45 KB |
| 64 concurrent publishers | 70.6 µs ± 12.4 | 72.2 µs ± 7.1 | 2.67–3.45 KB → 2.45–3.33 KB |

A single publish is one broker round trip, and that round trip is what the time measures: the differences between the
two versions are inside the error. What did change is the allocation per publish, about 0.2 KB lower (7–8 %), from two
small fixes: the public overloads no longer add a second async state machine, and the Debug log line is skipped when
Debug logging is off.

### Temporary runs (per message)

| Body | PrefetchCount | v8.4.1 | v9.0.0 | Allocated v8.4.1 → v9.0.0 |
|---|---:|---:|---:|---|
| 200 B | 10 | 144 µs ± 14 | 178 µs ± 34 | 2.87 KB → 2.33 KB (−19 %) |
| 200 B | 100 | 72 µs ± 8 | 78 µs ± 10 | 3.35 KB → 2.76 KB (−18 %) |
| 4 KB | 10 | 226 µs ± 20 | 254 µs ± 50 | 21.9 KB → 13.8 KB (−37 %) |
| 4 KB | 100 | 117 µs ± 15 | 133 µs ± 13 | 22.3 KB → 13.9 KB (−38 %) |

The only change measured here is that a message is now serialized straight to UTF-8 bytes instead of to a string that
was then encoded. It removes the intermediate string — two bytes per character of JSON — from every message, which is
the drop in allocation. The times of the two versions overlap within their error: a temporary run is dominated by the
broker round trips, not by serialization. These figures are the baseline for further work on temporary runs.

### Considered and not done

- **Serializing into a pooled buffer.** The body is allocated once per message (the 4 KB case allocates about 3.8 KB
  more than the 200 B one, which is the body itself). Pooling it would lower allocation but not the time, which the
  broker round trip dominates, so it was left out.
- **Closing connections and channels without blocking a thread** (`await using` instead of `using` in temporary runs,
  the state service, the purger, the reprocessor and the exchange declaration). Measured with
  `ConcurrentTemporaryRunBenchmarks`: a wave of 16 runs took 52.8 ms ± 3.6 before and 54.8 ms ± 3.7 after, and a wave
  of 64 took 167.7 ms ± 9.2 before and 168.5 ms ± 11.8 after. No difference, so the change was not kept.
