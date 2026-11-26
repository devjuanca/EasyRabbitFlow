## Observability

EasyRabbitFlow is OpenTelemetry-ready out of the box: spans through an `ActivitySource` and metrics through a `Meter`, both named `EasyRabbitFlow`, plus a native health check. Activity creation depends on listeners and their sampling decisions; logging, header propagation and instrumentation checks still have a cost. Instrumentation covers publishing, consuming, and the dead-letter path. [Temporary batch runs](temporary-processing.md#tracing-tracingmode) emit one span per message (v8.4.1) and one counter of processed messages (v8.5.0); the detailed counters come from the `TemporaryRunResult`.

```csharp
builder.Services.AddOpenTelemetry()
    .WithTracing(tracing => tracing
        .AddSource(RabbitFlowDiagnostics.ActivitySourceName)
        .AddAspNetCoreInstrumentation())
    .WithMetrics(metrics => metrics
        .AddMeter(RabbitFlowDiagnostics.MeterName)
        .AddAspNetCoreInstrumentation())
    .UseOtlpExporter();
```

### Distributed Tracing

EasyRabbitFlow propagates the **W3C trace context** (`traceparent` / `tracestate`) as AMQP headers — so a trace started in an HTTP request continues through the broker into the consumer, across service boundaries.

What you get:

- **`{destination} publish`** (`Producer` span) per `PublishAsync` / `PublishBatchAsync`, tagged with `messaging.system=rabbitmq`, destination, routing key, `messaging.message.id` (single publishes) or `messaging.batch.message_count` (batches), and `messaging.message.conversation_id` (the correlation id). Failed publishes set error status.
- **`{queue} process`** (`Consumer` span) per delivered message, parented to the publisher's remote context extracted from the `traceparent` header. Your handler runs inside this span, so any spans you create (HTTP calls, DB queries) nest under it. Exhausted retries set error status.
- **`{prefix}-temp-queue process`** (`Consumer` span) per message of a [temporary run](temporary-processing.md#tracing-tracingmode) (v8.4.1). `RunTemporaryOptions.TracingMode` chooses between a child of the span that called `RunAsync` (`Child`, default) and a new trace per message linked to it (`LinkedRoot`, for large or fire-and-forget batches). Handler exceptions, timeouts and cancellations set error status. `LinkedRoot` detaches the handler from the caller's ambient activity whether or not this source is registered, so it needs `AddSource(RabbitFlowDiagnostics.ActivitySourceName)` as above: without it there is no message span and no link, and each instrumented call made by the handler starts an unrelated trace.

Notes:

- If there is an ambient `Activity` (e.g. an ASP.NET Core request) when publishing, its context is propagated in headers **even without** an OpenTelemetry listener — consumers on other services can still continue the trace.
- Caller-supplied `traceparent` / `tracestate` entries in `PublishOptions.Headers` are respected and never overwritten.
- Messages replayed by the [Dead-Letter Reprocessor](dead-letter.md#dead-letter-reprocessor) keep their original `traceparent` (captured in the envelope), so the replay links back to the original trace.
- This complements (does not replace) `CorrelationId`, which remains a first-class AMQP property.

Span attributes follow the OpenTelemetry messaging conventions: `messaging.system`, `messaging.operation.type`
(`send` / `process`) and `messaging.operation.name` (plus the legacy `messaging.operation`), `messaging.destination.name`,
`messaging.rabbitmq.destination.routing_key`, `messaging.message.id`, `messaging.message.conversation_id`,
`messaging.batch.message_count`, and on the consumer side `messaging.rabbitmq.message.delivery_tag`,
`messaging.rabbitmq.message.redelivered` and `messaging.rabbitmq.message.delivery_count` (quorum queues).
A failed publish or delivery sets the span status to error, the `error.type` attribute (the exception's full type name)
and an `exception` event with `exception.type`, `exception.message` and `exception.stacktrace`, so the failure shows up
with its stack in the tracing backend (v8.4.0).

### Logging

All library log lines start with `[RABBIT-FLOW]:` and use structured templates (`{Queue}`, `{Consumer}`, `{MessageId}`, …),
so a log platform can filter on the prefix and facet on the fields. Levels:

| Level | What |
|---|---|
| `Error` | A delivery that is dead-lettered (handler exception after the last attempt, deserialization failure, abandoned handler), a dead-letter envelope that could not be written or that stays unroutable after the dead-letter topology was re-declared (the message goes back to the queue), a failed re-declare of that topology, a recovery that keeps failing (third attempt onwards), a temporary-run handler that throws, connection callback exceptions |
| `Warning` | A retried attempt (transient failure or cooperative timeout), a poison message given up on, a broker-initiated consumer cancel, channel/connection shutdown, channel callback exceptions, the first recovery attempts, a dead-letter envelope returned by the broker as unroutable (before the re-declare), a shutdown that could not get hold of a running recovery in time, topology adopted with different arguments, per-message timeouts and cancellations inside a temporary run |
| `Information` | Startup facts (reprocessor enabled, parking queue created), a successful recovery, reprocessor cycle summaries |
| `Debug` | Each publish, reprocessor details |

**Every delivery is processed inside a log scope** carrying `Queue`, `Consumer`, `MessageId`, `CorrelationId` and
`DeliveryTag` (v8.4.0). Logging providers that render scopes (Serilog with `IncludeScopes`, the Datadog and OpenTelemetry
log enrichers, the console logger with `IncludeScopes = true`) attach those fields to **the handler's own log lines** as well
as the library's, so a handler's `logger.LogWarning("payment declined")` can be tied back to its queue and message without
a tracer. The terminal failure line names the reason (`handler_error`, `timeout`, `abandoned`),
the attempt count, `Redelivered`, `DeliveryCount` and `ReprocessAttempts`, and carries the exception. A message that
cannot be deserialized and a poison message have their own line (`Error` and `Warning` respectively), written
before any handler attempt.

### Metrics

| Instrument | Type | Tags | Description |
|------------|------|------|-------------|
| `easyrabbitflow.messages.published` | Counter | `destination` | Messages in operations reported successful under the selected routing policy. A failed batch contributes zero even if some messages were delivered |
| `easyrabbitflow.messages.publish_failures` | Counter | `destination` | Failed publish operations (including mandatory returns); not a count of messages lost |
| `easyrabbitflow.messages.consumed` | Counter | `queue`, `outcome`, `reason` | Messages reaching a terminal consume state (`success` / `failure`). On failures, `reason` says why: `handler_error`, `timeout` (cooperative handler timeout), `abandoned` (stuck-handler watchdog), `poison` (`MaxBrokerDeliveries` reached), `deserialize` (v8.4.0) |
| `easyrabbitflow.messages.retried` | Counter | `queue` | In-process retry attempts (transient failures / per-attempt timeouts) |
| `easyrabbitflow.messages.dead_lettered` | Counter | `queue` | Confirmed envelope publications or native dead-letter requests; native requests do not confirm arrival at the DLQ |
| `easyrabbitflow.messages.reprocessed` | Counter | `queue` | Messages re-enqueued from the DLQ by the reprocessor |
| `easyrabbitflow.messages.parked` | Counter | `queue`, `reason` | Parking events (`exhausted` / `permanent` / `malformed`): exhausted counts after transfer; permanent/malformed counts before the attempt and can include failures |
| `easyrabbitflow.messages.discarded` | Counter | `queue`, `reason` | Messages dropped by the reprocessor instead of parked when `FinalAction = Discard` (`exhausted` / `permanent`) |
| `easyrabbitflow.messages.poisoned` | Counter | `queue` | Deliveries dead-lettered without invoking the handler because the broker had already returned them `MaxBrokerDeliveries` times (`x-delivery-count`, quorum queues) |
| `easyrabbitflow.consumer.cancellations` | Counter | `queue` | Broker-initiated consumer cancellations (`basic.cancel` with the channel still open: queue deleted, node gone, or a quorum-queue consumer timeout on RabbitMQ 4.3+) that triggered a re-subscribe |
| `easyrabbitflow.consumer.message.duration` | Histogram (s) | `queue`, `outcome` | End-to-end processing time per delivery, including in-process retries |
| `easyrabbitflow.temporary.messages.processed` | Counter | `destination`, `outcome` | Messages of [temporary runs](temporary-processing.md) that reached a final state (`success` / `failure`, the latter including publish failures and messages never processed because the run was interrupted). `destination` is the stable `{prefix}-temp-queue`, never the per-run queue name (v8.5.0) |
| `easyrabbitflow.consumer.active_handlers` | Observable gauge | `queue`, `consumer` | Deliveries being handled right now, per consumer registration; compare with the registration's `PrefetchCount` to see saturation (v8.5.0) |
| `easyrabbitflow.consumer.status` | Observable gauge | `queue`, `consumer`, `status` | Always `1`; `status` is the registration's current state (`starting`, `running`, `recovering`, `faulted`, `stopping`, `stopped`, `disabled`). Alert on `status` other than `running` (v8.5.0) |

The two gauges are read from the [consumer monitor](#consumer-monitor) only when a metrics collector asks, so they add nothing to message handling.

A handler abandoned by the [stuck-handler watchdog](consumers.md#consumer-timeout) shows up as
`messages.consumed{outcome=failure, reason=abandoned}` plus `messages.dead_lettered`, with an `Error` log line and a
`RabbitFlowHandlerAbandonedException` in the dead-letter envelope.

### Consumer Monitor

`IRabbitFlowConsumerMonitor` (v8.5.0) is a read-only view of the consumers **this application** registered. It answers what the broker cannot: whether a consumer of this process is subscribed, rebuilding its connection, or down for good.

```csharp
app.MapGet("/consumers", (IRabbitFlowConsumerMonitor monitor) => monitor.GetConsumers());
```

`GetConsumers()` returns one immutable `ConsumerRuntimeState` per registration, in registration order:

| Property | Description |
|----------|-------------|
| `QueueName`, `ConsumerType`, `ConsumerId` | Identity of the registration. The same consumer class on two queues is two entries. |
| `Status` | `Starting`, `Running`, `Recovering`, `Faulted`, `Stopping`, `Stopped` or `Disabled` (see below) |
| `StatusSinceUtc` | When the consumer entered that status |
| `ActiveHandlers` | Deliveries being handled right now |
| `MaxConcurrentHandlers` | The registration's `PrefetchCount` |
| `RecoveryCount` | Times the consumer rebuilt its connection, channel or subscription since the application started |
| `LastError`, `LastErrorUtc` | Last setup, connection or recovery error. Handler failures are not reported here: they have their own metrics and the dead-letter queue. |

| Status | Meaning |
|--------|---------|
| `Starting` | Opening the connection and channel, declaring topology and subscribing for the first time |
| `Running` | Subscribed to its queue |
| `Recovering` | Lost its connection, channel or subscription (or failed its initial setup) and is rebuilding them in the background |
| `Faulted` | Down until the application restarts: it failed with `AutomaticRecoveryEnabled = false` |
| `Stopping` / `Stopped` | The host is shutting down / the consumer has closed |
| `Disabled` | `Enable = false` or an empty queue name: the registration was never started |

Notes:

- Reading the monitor does not contact the broker and does not block message handling. The status is written only on lifecycle events (start, recovery, stop) and `ActiveHandlers` is derived from the concurrency slots already in use, so nothing is counted per message.
- A handler abandoned by the [stuck-handler watchdog](consumers.md#consumer-timeout) frees its slot and is no longer counted in `ActiveHandlers`, even if its task is still running.
- The list is empty until the consumer host has started, and in applications that only publish.

### Health Check

A native `IHealthCheck` integrates with the standard health checks pipeline, built on the single-round-trip [queue state inspection](queue-operations.md#queue-state-inspection):

```csharp
builder.Services.AddHealthChecks()
    .AddRabbitFlow(configure: o =>
    {
        o.Queues.Add("orders-queue");        // must exist → otherwise Unhealthy
        o.MaxReadyMessages = 10_000;          // backlog above this → Degraded
        o.RequireConsumers = true;            // queue without consumers → Degraded
        o.RequireRunningConsumers = true;     // a consumer of this app down for good → Unhealthy; starting/recovering → Degraded
    });

// later:
app.MapHealthChecks("/health");
```

With no queues configured it acts as a pure broker-connectivity probe. Per-queue counts are exposed in the health report's `Data` dictionary (`{queue}.exists`, `{queue}.messages`, `{queue}.consumers`).

Notes:

- A configured queue that does not exist makes the check **Unhealthy**; the backlog and consumer rules are then skipped for that queue (there is nothing to measure).
- The standard `failureStatus` parameter of `AddRabbitFlow(...)` is honored if you want failures reported as something other than `Unhealthy`.
- `RequireConsumers` asks the **broker** whether a queue has any consumer, from any application. `RequireRunningConsumers` (v8.5.0, default `false`) looks at the consumers of **this application** through the [consumer monitor](#consumer-monitor): a `Faulted` consumer fails the check with its last error in the description, a `Starting` or `Recovering` one degrades it, and disabled or stopped consumers are ignored. Each consumer's status is added to `Data` as `{queue}.{ConsumerClass}.status`.
