## Temporary Batch Processing

`IRabbitFlowTemporary` processes a collection or an asynchronous source of messages through RabbitMQ
with automatic queue creation and cleanup. Await the result or use completion callbacks in background workflows.

**Ideal for:**

- Background jobs (PDF generation, email sending, report calculation)
- One-time batch processing (database cleanup, data migration)
- Parallel processing with configurable concurrency

### Basic Usage

```csharp
public class InvoiceService
{
    private readonly IRabbitFlowTemporary _temporary;

    public InvoiceService(IRabbitFlowTemporary temporary)
    {
        _temporary = temporary;
    }

    public async Task ProcessInvoiceBatchAsync(List<Invoice> invoices)
    {
        TemporaryRunResult run = await _temporary.RunAsync(
            invoices,
            onMessageReceived: async (invoice, ct) =>
            {
                Console.WriteLine($"Processing invoice {invoice.Id}...");
                await Task.Delay(500, ct); // Simulate work
            },
            onCompleted: run =>
            {
                Console.WriteLine($"Done! Processed: {run.ProcessedMessages}, Errors: {run.FailedMessages}");
            },
            options: new RunTemporaryOptions
            {
                PrefetchCount = 10,
                Timeout = TimeSpan.FromSeconds(30),
                CorrelationId = Guid.NewGuid().ToString()
            });

        Console.WriteLine($"Succeeded: {run.SucceededMessages}, Failed: {run.FailedMessages}");
    }
}
```

### Asynchronous Sources (`IAsyncEnumerable<T>`)

All three callback/result variants also accept `IAsyncEnumerable<T>`. The source is enumerated once,
without collecting its input into a list. Consumers start before publication, so handlers can process
earlier messages while the producer waits for its next page, cursor row or channel item.

```csharp
using System.Runtime.CompilerServices;

async IAsyncEnumerable<Invoice> ReadInvoicesAsync(
    [EnumeratorCancellation] CancellationToken ct = default)
{
    for (var page = 1; page <= 3; page++)
    {
        var invoices = await invoiceApi.GetPageAsync(page, ct);
        foreach (var invoice in invoices)
            yield return invoice;
    }
}

var run = await temporary.RunAsync(
    ReadInvoicesAsync(),
    onMessageReceived: (invoice, ct) => ProcessInvoiceAsync(invoice, ct),
    options: new RunTemporaryOptions
    {
        PrefetchCount = 4,
        RunTimeout = TimeSpan.FromMinutes(2)
    },
    cancellationToken: cancellationToken);
```

Completion requires **source exhaustion plus resolution of all observed messages**. A source waiting
for its next item keeps the run open, even if the queue is empty. For `ChannelReader.ReadAllAsync`,
the producer must complete its writer. There is no inactivity timeout, session registry or autoscaling.

- `SourceCompleted` is `true` when enumeration and enumerator disposal finish normally, `false` when
  interrupted or failed, and `null` for collection overloads. It does not indicate handler success.
- `TotalMessages` counts observed source elements. On interruption, it does not include unknown future
  elements. `Success` is false for an interrupted source, even if all observed messages succeeded.
- Source/enumerator errors appear as `Enumeration` errors with no message index. They do not invoke
  `onError`, because there is no failed message to supply. Handlers already admitted finish normally,
  bounded only by `Timeout` / `RunTimeout`, exactly as in a collection run; the run cannot hang because
  every observed element was either published or counted as a publish failure.
- Cancellation and `RunTimeout` apply while awaiting source elements as well as during processing.
  Sources should honor their enumerator token. If `MoveNextAsync` ignores cancellation, the run stops
  waiting and disposes that enumerator once its pending move settles; it never disposes concurrently
  with a pending move. Non-cooperative source work cannot be forcibly terminated. As with collection
  runs, connection/setup failures can throw before a run result is available.
- A broker connection loss interrupts a source waiting for its next element (nothing more can be
  admitted) and is reported as a `ConnectionLost` error, but it does **not** cancel handlers that are
  already running: they own an acknowledged message and their work usually does not depend on the broker.
  An element pulled from the source but not yet published when the run is interrupted is counted in
  `TotalMessages` and reported as failed, never silently dropped.
- An empty asynchronous source completes successfully and invokes the completion callback once. A null
  asynchronous source throws `ArgumentNullException`. A `null` or empty collection also completes and invokes the
  completion callback (v9.0.0).
- Publication is sequential and completed handler tasks are released. `PrefetchCount` limits consumer
  processing, not the producer's broker backlog: without `MaxInFlightMessages` (below) the temporary
  queue absorbs the whole source at publish speed. Results and error details are retained in memory;
  avoid unbounded result collection and use finite sources or explicit cancellation/timeouts.

These overloads keep the existing exclusive, non-durable, best-effort temporary queue semantics,
including acknowledgement before handler execution. They do not turn webhook acceptance into durable
storage. See the runnable [catalog import sample](../sample/RabbitFlowSample/Samples/CatalogImport/README.md).

### Backpressure (`MaxInFlightMessages`)

For a source that fits comfortably in a list, the temporary queue is exactly the buffer you want and no
backpressure is needed: the run behaves like the collection overloads. The option matters when the
source is much larger than you would ever materialize, or never ends (a `Channel` fed by webhooks).
Without a bound, RabbitMQ becomes the place where the whole source is materialized, and its memory alarm
blocks every publisher on the broker, not just this run.

`MaxInFlightMessages` caps the elements pulled from the source that have not yet reached a terminal state
(processed, failed, or failed to publish). The permit is taken **before** `MoveNextAsync` is called, so
when the window is full the run simply stops asking the source for more. Because `IAsyncEnumerable<T>`
is pull-based, the producer stays parked at its `yield return`, and the pause propagates upstream: a
bounded `Channel` writer blocks, a database cursor stops advancing, a paged API is not called.

```csharp
var run = await temporary.RunAsync(
    channel.Reader.ReadAllAsync(stoppingToken),
    onMessageReceived: (evt, ct) => HandleAsync(evt, ct),
    options: new RunTemporaryOptions
    {
        PrefetchCount = 4,          // handler concurrency
        MaxInFlightMessages = 16,   // at most 16 messages pulled and not yet terminal
        Timeout = TimeSpan.FromSeconds(5)
        // no RunTimeout: an infinite source has no "whole run" duration
    },
    cancellationToken: stoppingToken);
```

- Opt-in. `null` (default) keeps the unbounded behavior. Must be at least `PrefetchCount`, otherwise
  the run throws `ArgumentException` before touching the source or the broker.
- Ignored by the collection overloads: their input already lives in memory.
- If the source is push-based and adapted through an unbounded `Channel`, the run stops pulling but the
  channel keeps growing in your process. Use `Channel.CreateBounded` so the whole chain is bounded.

#### Choosing a value

`PrefetchCount` is how many handlers work at once. `MaxInFlightMessages` is how many messages exist
between the source and the end of a handler. The difference is the reserve waiting in the temporary
queue so no handler idles while the producer fetches the next element. A good default is
**2× to 4× `PrefetchCount`**: enough reserve, negligible broker-side backlog.

| `PrefetchCount` | Reasonable `MaxInFlightMessages` |
|---|---|
| 1 | 4 |
| 4 | 8 – 16 |
| 8 | 16 – 32 |
| 16 | 32 – 64 |

- **Raise it** when the source has high latency per batch, for example a paged API where each page
  takes hundreds of milliseconds: a small window leaves handlers idle between pages. Size the window
  to cover one or two full pages (pages of 50 elements → 100 in flight). The practical ceiling is how
  much you are willing to lose on a connection drop, because everything in the temporary queue is lost.
- **Lower it** when messages are large, handlers are slow, or losing messages on a drop costs more
  than throughput. With `MaxInFlightMessages == PrefetchCount` there is no reserve: each message is
  published only when a handler is free, the maximum loss on a drop is `PrefetchCount` messages, and
  you pay a small gap between messages.
- **Never** set hundreds or thousands "just in case": that is the unbounded behavior with a false
  sense of safety. Never below `PrefetchCount`: the run rejects it.

Two signals tell you whether the value is right in production. If the temporary queue's message
count sits near `MaxInFlightMessages - PrefetchCount` for long periods, handlers are the bottleneck:
raise `PrefetchCount` or speed up the handler, a larger window will not help. If the queue is almost
always empty and handlers have gaps, the source is the bottleneck: a larger window only helps when
the source delivers in bursts.

### Infinite sources

A source that never ends keeps the run open indefinitely. Silence does not end it: while `MoveNextAsync`
is pending the run waits with no CPU cost, the connection stays alive through heartbeats, and the queue
stays declared. Practical consequences:

- Do not set `RunTimeout`; use the per-message `Timeout` only.
- Own the run in a hosted service with the application's stopping token, never inside an HTTP request.
  Endpoints only write into a bounded `Channel`; the run reads from it.
- A broker connection loss ends the run with `ConnectionLost`. Messages already in the temporary queue
  are lost (best-effort semantics); messages still in the in-process channel are not, and the next run
  picks them up. Restart the run in a loop with a short delay.
- `Errors` accumulates one entry per failed message for the whole run. For runs that live for days,
  rotate: end the source periodically (the run drains and completes normally with `SourceCompleted = true`),
  then start a new one over the same channel. Rotation ends the source, not the handlers, so nothing is lost.

See the runnable [webhook ingest sample](../sample/RabbitFlowSample/Samples/WebhookIngest/README.md).

### Error Handling with `onError`

The `onError` callback is invoked whenever a message fails to publish or fails during processing (timeout, cancellation, or exception). It receives the failed message, the `TemporaryRunError` that says **at which stage and why** it failed (v9.0.0), and a `CancellationToken`. Use it to decide what to do with failed messages — log them, persist them, or republish to another queue:

```csharp
TemporaryRunResult run = await _temporary.RunAsync(
    invoices,
    onMessageReceived: async (invoice, ct) =>
    {
        await ProcessInvoiceAsync(invoice, ct);
    },
    onCompleted: run =>
    {
        Console.WriteLine($"Done! Processed: {run.ProcessedMessages}, Errors: {run.FailedMessages}");
    },
    onError: async (failedInvoice, error, ct) =>
    {
        // error.Stage: Publish, Process, Timeout or Cancellation; error.Message and error.ExceptionType say why.
        _logger.LogWarning("Invoice {Id} failed at {Stage}: {Reason}", failedInvoice.Id, error.Stage, error.Message);

        // Store the failed message for later retry or manual review
        await _failedMessageStore.SaveAsync(failedInvoice, ct);

        // Alternatively, publish to a pre-declared failure queue and inspect the result.
        var published = await _publisher.PublishAsync(failedInvoice, "invoices-failed-queue",
            options: new PublishOptions { Mandatory = true, DeliveryMode = MessageDeliveryMode.Persistent },
            cancellationToken: ct);
        if (!published.Success)
            _logger.LogError(published.Error, "Could not forward failed invoice");
    },
    options: new RunTemporaryOptions
    {
        PrefetchCount = 10,
        Timeout = TimeSpan.FromSeconds(30)
    });

if (!run.Success)
{
    Console.WriteLine($"Temporary batch completed with {run.FailedMessages} failures.");
}
```

> **Note:** If `onError` itself throws, the exception is caught and logged internally — it will not break the batch processing flow.

The error handed to `onError` is the same object the run's `Errors` list reports for that message. Errors that have no
message to hand over do not invoke it: a payload that cannot be deserialized, a failed source (`Enumeration`), a run that
could not start (`Setup`).

> **Changed in v9.0.0 (breaking).** The callback used to be `(message, cancellationToken)`. Add the middle parameter:
> `onError: (message, error, ct) => ...`, or `(message, _, ct)` if you do not need it.

### When the run cannot start

`RunAsync` does not throw when the broker cannot be reached or the temporary queue cannot be created (v9.0.0; earlier
versions threw the connection exception). It returns a result like any other run, and the completion callback is
invoked with it:

- `Success` is `false` and `Errors` holds one entry with stage `Setup` (or `Cancellation` / `Timeout` when the caller's
  token or `RunTimeout` ended the attempt) carrying the exception's type and message.
- A collection run reports every message as failed (`TotalMessages` = `FailedMessages` = the collection's size); an
  asynchronous source is not read at all (`TotalMessages = 0`, `SourceCompleted = false`).
- No handler runs and `onError` is not invoked: there is nothing to say about an individual message.

Invalid arguments still throw: a `null` handler, a `null` asynchronous source, or `MaxInFlightMessages` below
`PrefetchCount`.

### Async Completion Callback

When the completion logic needs to `await` (e.g. flushing state to a database, publishing a follow-up message, calling another service), use the overload that takes `onCompletedAsync` instead of `onCompleted`. The callback receives the run's `TemporaryRunResult` and the operation's `CancellationToken`:

```csharp
TemporaryRunResult run = await _temporary.RunAsync(
    invoices,
    onMessageReceived: async (invoice, ct) =>
    {
        await ProcessInvoiceAsync(invoice, ct);
    },
    onCompletedAsync: async (result, ct) =>
    {
        await _metrics.RecordBatchAsync(result.ProcessedMessages, result.FailedMessages, ct);
        var published = await _publisher.PublishAsync(
            new BatchCompleted { Total = result.ProcessedMessages, Errors = result.FailedMessages },
            queueName: "batch-completed-queue",
            options: new PublishOptions { Mandatory = true }, cancellationToken: ct);
        if (!published.Success)
            throw new InvalidOperationException("Could not publish completion notification", published.Error);
    });
```

Picking which overload to use:

| Use this | When |
|----------|------|
| `onCompleted: result => …` | Synchronous wrap-up (logging, in-memory counters) |
| `onCompletedAsync: async (result, ct) => …` | Wrap-up that needs to `await` I/O |

Both overloads coexist. The completion callback receives the same `TemporaryRunResult` that `RunAsync` returns, so it has access to the full counters, `CorrelationId`, `QueueName`, `Duration`, `Success`, and `Errors` — not just the processed/failed counts. (One exception: if the completion callback itself throws, `RunAsync` returns a rebuilt result that additionally carries a `Completion`-stage error entry the callback never saw.)

With a `null` or empty `messages` collection, `RunAsync` returns an empty result immediately, without touching the broker, and **invokes the completion callback with it** (v9.0.0) — the same as an empty asynchronous source. Earlier versions returned without invoking any callback, so a completion callback that announces the end of a job now runs for an empty job too.

### With Result Collection

```csharp
TemporaryRunResult<InvoiceResult> run = await _temporary.RunAsync<Invoice, InvoiceResult>(
    invoices,
    onMessageReceived: async (invoice, ct) =>
    {
        var result = await ProcessInvoiceAsync(invoice, ct);
        return new InvoiceResult { InvoiceId = invoice.Id, Status = "Completed" };
    },
    onCompletedAsync: async (run, ct) =>
    {
        // run.Results is an IReadOnlyList<InvoiceResult> with all collected results
        Console.WriteLine($"Processed {run.ProcessedMessages} invoices, collected {run.Results.Count} results");
        await SaveResultsAsync(run.Results);
    },
    onError: async (failedInvoice, error, ct) =>
    {
        await _failedMessageStore.SaveAsync(failedInvoice, ct);
    });

Console.WriteLine($"Collected {run.Results.Count} successful invoice results.");
```

### Queue type and broker versions

The temporary queue is declared **exclusive, non-durable and auto-delete**, explicitly as a **classic** queue
(`x-queue-type = classic`, v8.4.0; the only type that can be exclusive and non-durable) and without
`x-consumer-timeout`. That combination behaves the same on every supported broker:

| Broker | Behaviour |
|---|---|
| 3.13 | Classic queue. The broker-wide `consumer_timeout` (30 min) is the only ack timeout; see below for why it practically never applies. |
| 4.x, classic default | Classic queue. Exclusive queues are not affected by the `transient_nonexcl_queues` deprecation (only *non-exclusive* non-durable queues are). Classic queues on 4.3+ have no consumer timeout at all. |
| 4.x with `default_queue_type = quorum` | Classic queue, because the declare says so. (Before v8.4.0 the library relied on the broker falling back to classic for exclusive/non-durable declarations, which 4.3.7 and 4.4.0 do; now the type no longer depends on it. Guarded by a test.) `QueueType` / `MaxBrokerDeliveries` do not apply to temporary runs. |

Each delivery is **acknowledged after deserialization, before the handler runs**. Other deliveries can remain
unacknowledged while waiting for processing slots. `Timeout` bounds that wait only when handlers honor cancellation;
temporary handlers have no stuck-handler watchdog. On RabbitMQ 3.13 and 4.0–4.2, the broker acknowledgement timeout
can close the channel during a prolonged wait. Classic queues on 4.3+ do not enforce that timeout.
Exclusivity prevents access from other AMQP connections; it does not protect against administrative deletion.
Temporary runs remain best-effort processing, not durable job storage.

### Progress Reporting (`OnProgress`)

A temporary queue is **exclusive** to the connection that declared it, so no other connection — another instance of
your service, or `IRabbitFlowState` itself — can inspect it (the broker answers `405 RESOURCE_LOCKED`). To observe a
run from outside, have the run report its own progress and store it where your other instances can read it.

The library does not care where the progress goes. The example below uses **Redis** (`StackExchange.Redis`, not a
dependency of EasyRabbitFlow) so that every replica of the service can answer a status request:

1. `POST /imports` stores a `Starting` snapshot, starts the run fire-and-forget and returns its id. The id is the run's `CorrelationId`, so every
   progress snapshot carries it.
2. `OnProgress` writes the snapshot under `runs:{id}` with a **short TTL**, renewed on every call.
3. `onCompletedAsync` overwrites the same key with the final figures and a **long TTL**.
4. `GET /imports/{id}`, on any replica, reads the key.

```csharp
// Program.cs
builder.Services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect("localhost:6379"));

// Any replica can start a run…
app.MapPost("/imports", async (
    IReadOnlyList<Product> products,
    IRabbitFlowTemporary temporary,
    IConnectionMultiplexer redis,
    IHostApplicationLifetime lifetime) =>
{
    var runId = $"import-{Guid.NewGuid():N}";
    var db = redis.GetDatabase();

    // The first progress report arrives one interval after the start: store a "Starting" snapshot now, so a status
    // request made right away finds the run instead of a 404.
    await db.StringSetAsync(RunKeys.For(runId), RunSnapshot.Starting(runId, products.Count), RunKeys.ProgressTtl);

    // Fire-and-forget: the response returns at once. The run is tied to the application's lifetime, not to the
    // request, so it keeps going after the response is sent.
    _ = temporary.RunAsync(
        products,
        ImportProductAsync,
        onCompletedAsync: (result, _) =>
            db.StringSetAsync(RunKeys.For(runId), RunSnapshot.From(result), RunKeys.ResultTtl),
        options: new RunTemporaryOptions
        {
            CorrelationId = runId,
            PrefetchCount = 4,
            ProgressInterval = RunKeys.ProgressInterval,
            OnProgress = (progress, _) =>
                db.StringSetAsync(RunKeys.For(runId), RunSnapshot.From(progress), RunKeys.ProgressTtl)
        },
        cancellationToken: lifetime.ApplicationStopping);

    return Results.Accepted($"/imports/{runId}", new { runId });
});

// …and any replica can report on it.
app.MapGet("/imports/{runId}", async (string runId, IConnectionMultiplexer redis) =>
{
    var stored = await redis.GetDatabase().StringGetAsync(RunKeys.For(runId));

    // Never started, finished long ago, or its progress stopped renewing the key (the run or its process died).
    if (stored.IsNullOrEmpty)
    {
        return Results.NotFound();
    }

    var snapshot = JsonSerializer.Deserialize<RunSnapshot>(stored.ToString())!;

    // A running snapshot whose heartbeat is late: still in Redis, but nothing has refreshed it.
    var stale = snapshot.State == "Running" && DateTime.UtcNow - snapshot.UpdatedUtc > RunKeys.ProgressInterval * 3;

    return Results.Ok(stale ? snapshot with { State = "Stale" } : snapshot);
});

static class RunKeys
{
    public static readonly TimeSpan ProgressInterval = TimeSpan.FromSeconds(5);

    // A few intervals: if the reports stop, the key expires on its own instead of showing "Running" forever.
    public static readonly TimeSpan ProgressTtl = ProgressInterval * 6;

    public static readonly TimeSpan ResultTtl = TimeSpan.FromHours(24);

    public static string For(string runId) => $"runs:{runId}";
}

// TemporaryRunProgress and TemporaryRunResult are built by the library (no public constructor), so store your own
// shape: it is also the contract your status endpoint returns.
sealed record RunSnapshot(
    string RunId, string State, int Total, int Published, int Processed, int Succeeded, int Failed, int InFlight,
    DateTime UpdatedUtc, bool? Success = null)
{
    public static string Starting(string runId, int total) => JsonSerializer.Serialize(new RunSnapshot(
        runId, "Starting", total, 0, 0, 0, 0, 0, DateTime.UtcNow));

    public static string From(TemporaryRunProgress p) => JsonSerializer.Serialize(new RunSnapshot(
        p.CorrelationId!, "Running", p.TotalMessages, p.PublishedMessages, p.ProcessedMessages,
        p.SucceededMessages, p.FailedMessages, p.InFlightMessages, p.TimestampUtc));

    public static string From(TemporaryRunResult r) => JsonSerializer.Serialize(new RunSnapshot(
        r.CorrelationId!, "Completed", r.TotalMessages, r.PublishedMessages, r.ProcessedMessages,
        r.SucceededMessages, r.FailedMessages, 0, r.CompletedUtc, r.Success));
}
```

Notes on the example:

- **Protect the final snapshot.** Closing stops new progress calls, but waits only five seconds for an already
  running callback. A callback that ignores cancellation can finish after `onCompletedAsync`. The simple Redis
  writes above need an atomic terminal-state check (for example, a Lua script) for production use so a late
  progress write cannot replace `Completed`. The runnable in-memory sample includes this guard.
- **Setup failures are unobserved when the task is discarded with `_ =`.** If `RunAsync` cannot even start (for example, the broker is
  unreachable), no progress ever replaces the `Starting` snapshot: it expires after `ProgressTtl` and the status
  endpoint answers `404`. Await the task in a `Task.Run` with a
  `try/catch` if you need to store that failure too, as the [RunMonitoring sample](sample-project.md) does.
- **Asynchronous sources work the same.** The `IAsyncEnumerable<T>` overloads take the same options.
- **Runnable version.** The sample project has a version with an in-memory store instead of Redis:
  `sample/RabbitFlowSample/Samples/RunMonitoring`.

`OnProgress` receives a `TemporaryRunProgress` with `CorrelationId`, `QueueName`, `StartedUtc`, `TimestampUtc` and the
running counters: `TotalMessages` (for asynchronous sources, the elements pulled so far), `PublishedMessages`,
`ProcessedMessages`, `SucceededMessages`, `FailedMessages` and `InFlightMessages` (handlers running right now).

How it is called:

- **Every `ProgressInterval`** (default 5 s), measured from the end of the previous call, **even when nothing changed**.
  That makes it a heartbeat: store it with a short TTL, and a `TimestampUtc` that stops advancing (or a key that
  expires) signals missing progress: the run may have stopped, or reporting/storage may be delayed or failing.
- **One call at a time.** A slow callback delays the next one; calls never overlap or pile up.
- **Beside the run, not inside it.** It never blocks message processing, and an exception it throws is logged as a
  warning without affecting the run or its result.
- **Stops scheduling when the run closes.** The completion callback carries the final figures. Honor the progress
  token: a call already running is waited for at most five seconds and can finish later if it ignores cancellation.
  Stored terminal states should reject subsequent progress updates.
- Reporting starts with the run (before publishing), so a long asynchronous source is observable while it is still
  being read. A `null` or empty collection returns immediately and reports no progress.

`OnProgress = null` (default) starts no timer and adds no overhead.

> **Why an option and not a `RunAsync` parameter?** The callbacks passed to `RunAsync` (`onMessageReceived`,
> `onError`, `onCompleted` / `onCompletedAsync`) define what the run does and receive its outcome. `OnProgress` only
> observes the run and never changes it, and it is configured together with `ProgressInterval`, so it lives in
> `RunTemporaryOptions` with the other settings that shape a run without altering its result.

### How It Works

```text
  Your Code                   RabbitMQ (Temporary)            Handler
  ─────────                   ──────────────────              ───────

  RunAsync(messages) ─────►  Create temp queue  ───────────►  onMessageReceived()
       │                     Publish all msgs                      │
       │                           │                          ┌────┴────┐
       │                           │                        success   failure
       │                           │                          │         │
       │                     Consume & process  ◄─────────────┘    onError()
       │                           │
       │                     All processed?
       │                           │ yes
       ◄──────────────────── Call onCompleted()
       │                     Temp queue auto-removed
       │                     (exclusive + auto-delete,
       │                     gone when the connection closes)
  return TemporaryRunResult
```

`TemporaryRunResult` exposes `TotalMessages`, `PublishedMessages`, `ProcessedMessages`,
`SucceededMessages`, `FailedMessages`, `SourceCompleted`, `Success`, `StartedUtc`, `CompletedUtc`, `Duration`, and `Errors`. `RunTemporaryOptions` exposes `PrefetchCount`, `Timeout`, `RunTimeout`, `MaxInFlightMessages`, `OnProgress`, `ProgressInterval`, `QueuePrefixName`, `CorrelationId` and `TracingMode`. Each entry in
`Errors` records the run stage where the failure happened (`Publish`, `Deserialize`, `Process`,
`Timeout`, `Cancellation`, `Completion`, `ConnectionLost`, `Enumeration`, `Setup`); publish-stage errors also carry the `MessageIndex`
of the failed input message. The `RunAsync<T, TResult>` overload returns
`TemporaryRunResult<TResult>`, adding a `Results` collection with the values returned by
successful handlers. You can still ignore the returned task result in fire-and-forget flows
and rely on `onCompleted` / `onCompletedAsync` for background bookkeeping.

| Option | Type | Default | Description |
|--------|------|---------|-------------|
| `PrefetchCount` | ushort | `1` | Parallel message processing. Must be > 0 (`0` throws `ArgumentOutOfRangeException`) |
| `Timeout` | TimeSpan? | `null` | Per-message timeout. Must not be negative when set |
| `RunTimeout` | TimeSpan? | `null` | Whole-run timeout: cancels in-progress handlers, reports pending messages as failed, and returns the partial result. It also bounds the setup (connection, queue declaration, consumer registration) and, for asynchronous sources, the wait for the next element. It does **not** bound the completion callback: `onCompleted` / `onCompletedAsync` runs after the run has ended, for as long as it takes, and only the caller's `CancellationToken` can interrupt it. Must be positive when set |
| `MaxInFlightMessages` | int? | `null` | Asynchronous sources only: maximum elements pulled from the source that have not reached a terminal state; the run stops pulling until a handler finishes. Must be > 0 and ≥ `PrefetchCount`. Ignored by the collection overloads. See [Backpressure](#backpressure-maxinflightmessages) |
| `OnProgress` | `Func<TemporaryRunProgress, CancellationToken, Task>?` | `null` | Periodic progress snapshot while the run is in progress, for monitoring from outside. See [Progress Reporting](#progress-reporting-onprogress) |
| `ProgressInterval` | TimeSpan | `5 s` | How often `OnProgress` is called. Must be positive |
| `QueuePrefixName` | string? | `null` | Custom prefix for the temp queue name. The queue is named `{prefix}-temp-queue-{guid}`; when `null`, the prefix defaults to the lowercased event type name |
| `CorrelationId` | string? | `Guid` | Correlation ID for tracing/logging |
| `TracingMode` | `TemporaryTracingMode` | `Child` | How each message span relates to the caller's trace: `Child` (same trace) or `LinkedRoot` (a new trace per message, linked to the caller). See [Tracing](#tracing-tracingmode) |

The run also ends early — instead of waiting forever — if the underlying connection or channel
is shut down mid-run (broker restart, network failure): in-flight handlers are drained, the
undelivered messages are reported as failed with a `ConnectionLost` error entry, and the
partial result is returned.

### Tracing (`TracingMode`)

Each message is processed inside its own `Consumer` span from the `EasyRabbitFlow`
[`ActivitySource`](observability.md#distributed-tracing) (v8.4.1). The span covers the handler and, on failure,
the `onError` callback; it is named `{prefix}-temp-queue process`, where `{prefix}` is `QueuePrefixName` or the
lowercased event type name — never the full queue name, whose per-run suffix would make every run a different
span name. A handler that throws, times out (`Timeout` or `RunTimeout`) or is canceled sets the span status to
error, matching the message's `Failed` count in the result.

`RunTemporaryOptions.TracingMode` decides how that span relates to the trace that was active when `RunAsync`
was called:

| Mode | Trace | Sampling | Use it for |
|------|-------|----------|------------|
| `Child` (default) | Every message span is a child of the caller's span: the whole run is one trace | One decision for the whole run, inherited from the caller | Small runs the caller awaits |
| `LinkedRoot` | Every message starts its own trace, with a span link back to the caller's span | Decided per message | Large batches, long runs, fire-and-forget fan-out |

```csharp
// Fan-out from a consumer or a request, not awaited: thousands of items, each making its own HTTP calls.
_ = temporary.RunAsync<Booking>(
    bookings,
    async (booking, ct) =>
    {
        // The handler runs inside the message span, so this tags it.
        Activity.Current?.SetTag("booking.id", booking.Id);
        await syncService.SyncAsync(booking, ct);
    },
    options: new RunTemporaryOptions
    {
        QueuePrefixName = "booking-sync",
        PrefetchCount = 8,
        TracingMode = TemporaryTracingMode.LinkedRoot
    });
```

With `Child`, a fire-and-forget run of a few thousand items puts every span of every item (and of the services
they call) into the caller's trace: one trace with tens of thousands of spans that lasts as long as the batch,
under a parent span that ended in seconds, and sampled all-or-nothing. `LinkedRoot` turns each item into a small,
complete trace that the backend can sample and display on its own, and the link still leads back to the
operation that started the run.

Notes:

- The caller's context is captured once, when `RunAsync` is called — also for `IAsyncEnumerable<T>` sources,
  whatever is ambient when each element is produced.
- `LinkedRoot` detaches the handler from the caller's ambient activity even when nothing listens to the
  `EasyRabbitFlow` source, so the handler's own spans (HTTP, database) never pile up under the caller's span.
  Register the source to get the message span that groups them and carries the link to the caller; without
  it each of those calls starts a trace of its own, with nothing leading back to the operation that started
  the run:

  ```csharp
  builder.Services.AddOpenTelemetry()
      .WithTracing(tracing => tracing.AddSource(RabbitFlowDiagnostics.ActivitySourceName));
  ```
- With `Child` and no listener nothing changes: the handler sees the caller's ambient activity, as before.
- Messages that never reach a handler (a publish failure, a deserialization failure) have no span; they are
  reported in `TemporaryRunResult.Errors`.
- Span attributes: the `messaging.*` set used by regular consumers, with `messaging.destination.name` set to
  the stable `{prefix}-temp-queue`, plus `messaging.destination.temporary = true`,
  `messaging.message.conversation_id` (the run's `CorrelationId`) and `easyrabbitflow.temporary.queue` (the
  real queue name, the same value as `TemporaryRunResult.QueueName`).

> **Metrics:** temporary runs don't count toward the publish and consume instruments of the
> [`EasyRabbitFlow` metrics](observability.md#metrics). They have one counter of their own (v9.0.0),
> `easyrabbitflow.temporary.messages.processed`, tagged with the stable `{prefix}-temp-queue` destination and an
> `outcome` of `success` or `failure`; over a run it adds up to `SucceededMessages` and `FailedMessages`. The
> `TemporaryRunResult` counters, and the duration and status of each message span, remain the detailed view.
