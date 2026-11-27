<p align="center">
  <img src="icon.png" alt="EasyRabbitFlow" width="120" />
</p>

<h1 align="center">EasyRabbitFlow</h1>

<p align="center">
  <strong>High-performance RabbitMQ client for .NET — fluent configuration, automatic topology, zero-ceremony consumers.</strong>
</p>

<p align="center">
  <a href="https://www.nuget.org/packages/EasyRabbitFlow"><img src="https://img.shields.io/nuget/v/EasyRabbitFlow" alt="NuGet" /></a>
  <a href="https://www.nuget.org/packages/EasyRabbitFlow"><img src="https://img.shields.io/nuget/dt/EasyRabbitFlow" alt="Downloads" /></a>
  <a href="LICENSE.txt"><img src="https://img.shields.io/badge/license-MIT-blue.svg" alt="License" /></a>
</p>


---

## What's New in v9.0

> v9.0.0 changes some behaviors. See [Breaking Changes (v9.0.0)](#breaking-changes-v900) before upgrading.

- **Breaking: temporary runs report instead of throwing, and `onError` gets the cause** — `onError` now receives the `TemporaryRunError` (stage and reason) between the message and the token; a broker that cannot be reached returns a failed result with stage `Setup` instead of throwing; and a `null` or empty collection invokes the completion callback, as an empty asynchronous source already did. See [Error Handling](docs/temporary-processing.md#error-handling-with-onerror).
- **Publish methods that name the destination** — `PublishToQueueAsync`, `PublishToExchangeAsync`, `PublishBatchToQueueAsync` and `PublishBatchToExchangeAsync` say where the message goes, so a call with two strings is never ambiguous between "exchange and routing key" and "queue and message id". They are extension methods over `IRabbitFlowPublisher`; `PublishAsync` and `PublishBatchAsync` are unchanged. See [Publishing](docs/publishing.md).
- **JSON options that say where they start** — `ConfigureJsonSerializerOptions(JsonSerializerDefaults.Web, json => ...)` adjusts a named set of defaults, and `ConfigureJsonSerializerOptions(JsonSerializerOptions)` uses a ready-made instance (for example `JsonSerializerOptions.Default`). The older form with only a delegate is deprecated: it starts from empty options, so setting one property silently dropped camelCase naming. Its behavior is unchanged. See [JSON Serialization](docs/configuration.md#json-serialization).
- **Publish results you can build in tests** — `PublishResult.Confirmed(...)` / `Failed(...)` and `BatchPublishResult.Confirmed(...)` / `Failed(...)` create results as the publisher returns them, so a fake or mocked `IRabbitFlowPublisher` can return any outcome without reflection. See [Results in your tests](docs/publishing.md#results-in-your-tests).
- **Explicit publish outcome** — `PublishResult.Outcome` and `BatchPublishResult.Outcome` say what is known about a publication: `Confirmed`, `Returned`, `Rejected`, `NotSent` or `Unknown`. A caller that retries (an application, an outbox) can tell a failure that delivered nothing from one whose fate is unknown and may duplicate. Batches also report `ConfirmedMessageIds`. See [Publish outcome](docs/publishing.md#publish-outcome).

- **Breaking: an exchange is generated only when asked for** — with `AutoGenerate = true` a consumer no longer gets a `{queue}-exchange` of its own by default; the queue is reached by name through the broker's default exchange. Setting `ExchangeName`, `RoutingKey` or `GenerateExchange = true` declares the exchange as before. See [When an exchange is generated](docs/consumers.md#when-an-exchange-is-generated).
- **Breaking: obsolete members removed** — `ConfigureRetryPolicy` and in-process retries (a delivery now gets one handler attempt; retries come from the dead-letter reprocessor), `PublisherConnectionOptions.DisposePublisherConnection` (it closed the connection under publishes still in flight) and the unused `RabbitFlowOverRetriesException`. See [Retries](docs/consumers.md#retries) and [Breaking Changes (v9.0.0)](#breaking-changes-v900).
- **Cancellation honoured while connecting** — `IRabbitFlowState.GetConsumersCountAsync` / `HasConsumersAsync` now pass their cancellation token when opening the connection.
- **Configuration mistakes are reported** — `ConfigureHost`, `ConfigureJsonSerializerOptions` and `ConfigurePublisher` are rejected when called a second time (a second call used to replace the first one's values, or be ignored, without a word), and using the library without `ConfigureHost` now fails with "No RabbitMQ host is configured" instead of an unresolved-dependency error. See [Configuration](docs/configuration.md).
- **Temporary runs: a processed-messages counter and less allocation** — `easyrabbitflow.temporary.messages.processed` (tags `destination`, `outcome`) counts every message of a temporary run that reaches a final state, and messages are serialized straight to UTF-8 bytes, which lowers allocation per message by 19–38 % in the [benchmarks](benchmarks/README.md). Also fixed: a run with `MaxInFlightMessages` that was cancelled could ask its source for one more element after the cancellation.
- **`Confirm` batches up to 16× faster** — `PublishBatchAsync` in `Confirm` mode now sends its messages in windows of up to 128 and awaits the confirmations of a window together, instead of one broker round trip per message, and rents its channel from the publisher's pool instead of opening one per batch. In the [benchmarks](benchmarks/README.md) a 1,000-message batch went from 699 ms to 42 ms, level with `Transactional`. A message the broker refuses (nack) is now known when its window is awaited, so the rest of that window has already been sent; batches with `Mandatory = true` keep publishing one message at a time and stop at the first unroutable one. See [Batch Publishing](docs/publishing.md#batch-publishing).
- **Consumer runtime monitor** — `IRabbitFlowConsumerMonitor.GetConsumers()` returns an immutable snapshot per consumer registration: status (`Starting`, `Running`, `Recovering`, `Faulted`, `Stopping`, `Stopped`, `Disabled`), active handlers, recoveries since startup and the last setup or connection error. The health check gains `RequireRunningConsumers` (a consumer of this application down for good → Unhealthy; starting or recovering → Degraded), and two observable gauges expose the same data (`easyrabbitflow.consumer.status`, `easyrabbitflow.consumer.active_handlers`). Nothing is counted per message. See [Consumer Monitor](docs/observability.md#consumer-monitor).
- **Independent settings per consumer registration** — a consumer class registered for several queues now keeps its own auto-generate settings and dead-letter reprocessor per queue. Before, those were looked up by consumer class, so the last registration's values (exchange, routing key, queue type, reprocessor) silently applied to every queue of that class. See [One consumer class on several queues](docs/consumers.md#one-consumer-class-on-several-queues).
- **Explicit interface implementations** — a consumer may implement `HandleAsync` explicitly (`Task IRabbitFlowConsumer<TEvent>.HandleAsync(...)`), and a class with other methods named `HandleAsync` no longer fails to register.
- **Registration mistakes fail at startup** — `AddConsumer` throws a `RabbitFlowException` that names the problem for a class that implements `IRabbitFlowConsumer<TEvent>` for several event types (the first one used to be picked silently) or a value-type event. `PrefetchCount = 0`, which used to leave the consumer subscribed without processing anything, now runs with one slot and logs a warning. See [Registration rules](docs/consumers.md#registration-rules).

## What's New in v8.4

- **Per-message spans in temporary runs (v8.4.1)** — `IRabbitFlowTemporary.RunAsync` now runs each handler inside its own `Consumer` span (`{prefix}-temp-queue process`, error status on handler exceptions, timeouts and cancellations). `RunTemporaryOptions.TracingMode` chooses its relation to the caller's trace: `Child` (default, same trace) or `LinkedRoot` (a new, independently sampled trace per message with a span link to the caller), so a fire-and-forget batch of thousands of items no longer produces a single trace with tens of thousands of spans. With a listener on the `EasyRabbitFlow` source, the handler's own spans now nest under the message span instead of directly under the caller's. Also fixed: a handler that reacts to the per-message `Timeout` by throwing `OperationCanceledException` (rather than `TaskCanceledException`) is now reported at the `Timeout` stage with a `Warning`, not as a `Process` error. See [Tracing](docs/temporary-processing.md#tracing-tracingmode).
- **Opt-in mandatory publishing** — `PublishOptions.Mandatory` defaults to `false`, preserving broadcasts with no subscribers. Set it to `true` for single messages or batches to report unroutable publications through a failed result with `RabbitFlowUnroutableMessageException`. Transactional returns detected at commit cannot undo messages already routed. See [Mandatory routing](docs/publishing.md#mandatory-routing).
- **Consumers survive a broker-initiated cancel** — when the broker cancels a consumer without closing its channel (queue deleted, hosting node gone, or a RabbitMQ 4.3+ quorum queue hitting its consumer acknowledgement timeout), the consumer now rebuilds its channel, re-declares its topology and re-subscribes by itself, serialized with the existing recovery so there is never a second consumer on the queue. Previously the consumer silently stopped receiving until the process restarted. New metric `easyrabbitflow.consumer.cancellations`. See [Channel & connection recovery](docs/consumers.md#channel--connection-recovery).
- **Explicit queue type** — `ConfigureAutoGenerate` gains `QueueType` (`Classic` / `Quorum`, sent as `x-queue-type` for the main queue) and `DeadLetterQueueType` (dead-letter and parking queues). `null`, the default, keeps the previous behavior where the broker's `default_queue_type` decides — set it explicitly on business queues so a broker whose default changes to quorum cannot change the queue type under the consumer. Quorum is validated at registration (durable, not exclusive, not auto-delete). An existing queue of another type — main or dead-letter — is adopted with a warning, never converted. See [Queue types](docs/consumers.md#queue-types).
- **No broker timeout for unbounded handlers** — `Timeout <= 0` (e.g. `Timeout.InfiniteTimeSpan`) no longer derives a 60s `x-consumer-timeout`; the argument is simply not sent. See [Consumer Timeout](docs/consumers.md#consumer-timeout).
- **Poison-message guard on quorum queues** — `ConsumerSettings.MaxBrokerDeliveries` (default 5): a redelivered message the broker has already counted that many returns of (`x-delivery-count`: every return on RabbitMQ 4.0–4.2; from 4.3 only failed deliveries such as crashes and dropped connections, not consumer timeouts or requeues) is dead-lettered with its envelope without invoking the handler and parked by the reprocessor (never discarded), instead of going back to the head of the queue until the broker's `delivery-limit` drops it raw. Only acts when the auto-generated dead-letter queue exists and `AutoAckOnError` is off, so it can never drop a message. `RabbitFlowMessageContext.DeliveryCount` exposes the broker's count to handlers (`null` on classic queues, which only flag `Redelivered`). See [Message Context](docs/consumers.md#message-context).
- **In-process retries deprecated** — `ConfigureRetryPolicy` is marked `[Obsolete]` (still functional, removed in the next major): retry from the dead-letter queue with `ConfigureDeadLetterReprocess`, which keeps a persistent counter without holding the original delivery open between cycles. See [Retry Policies](docs/consumers.md#retry-policies).
- **Failures are visible in logs and traces** — a dead-lettered delivery now logs one `Error` line with the message id, correlation id, consumer, attempts, reason (`handler_error` / `timeout` / `abandoned` / `poison` / `deserialize`) and the exception; every delivery runs inside a log scope (`Queue`, `Consumer`, `MessageId`, `CorrelationId`, `DeliveryTag`) that log providers attach to the handler's own lines; failed spans carry `error.type` and an `exception` event; `messages.consumed{outcome=failure}` gains a `reason` tag. Retry attempts and the first recovery attempts log at `Warning` instead of `Error`; temporary-run log lines use the same `[RABBIT-FLOW]:` prefix as the rest. An abandoned handler surfaces as `RabbitFlowHandlerAbandonedException` (a `RabbitFlowException`). See [Observability](docs/observability.md).
- **Dependencies** — RabbitMQ.Client 7.1.2 → 7.2.2; the explicit `Microsoft.SourceLink.GitHub` reference is gone (Source Link ships with the .NET 8+ SDK), which also drops a transitive `Microsoft.Build.Tasks.Git` with a moderate advisory.
- **Temporary queues declared classic explicitly** — `IRabbitFlowTemporary` now sends `x-queue-type = classic` (the only type that can be exclusive and non-durable), so the temporary queue's type no longer depends on the broker's `default_queue_type`.
- **Faster recovery after a forced disconnect** — the dead channel is now disposed off the recovery path, removing the 20s `ContinuationTimeout` wait that every broker-forced close added before the consumer came back.
- **Bounded shutdown with stuck handlers** — a delivery waiting for a prefetch slot no longer keeps the channel from closing when the slot is held by a handler that ignores cancellation; `StopAsync` completes after its 30s drain instead of waiting for the watchdog. A recovery pass running at shutdown (backoff while the broker is down) is cancelled by the stop and waited for at most 10s, or until the host's shutdown token fires, instead of indefinitely.
- **A deleted dead-letter queue no longer loses failed messages** — the dead-letter envelope is published mandatory; when the broker returns it as unroutable (the DLQ or its binding is gone), the consumer re-declares the dead-letter topology and publishes again, and returns the message to the queue if the envelope still has no route. Before, the publisher confirm of the dropped envelope was taken as success and the original acked. See [Dead-Letter Handling](docs/dead-letter.md).
- **Recovery requests are never lost** — a `basic.cancel` or a channel shutdown that arrives while another recovery pass is finishing used to be recorded and then forgotten if the running pass had already made its last check, leaving the consumer unsubscribed until the next broker event; the pass now hands such a request to a new one on its way out.
- **Broker timeout covers every attempt's grace** — the derived `x-consumer-timeout` budgets the 30s watchdog grace once per attempt, not once per delivery (a handler that honours cancellation slowly can take `Timeout + 30s` on each retried attempt), plus 10s for dead-lettering after the last one. See [Consumer Timeout](docs/consumers.md#consumer-timeout).
- **Tested against quorum-by-default brokers** — the integration suite also runs on RabbitMQ 4.3.7 and 4.4.0 with `default_queue_type = quorum` (slow deterministic tests behind `RABBITFLOW_SLOW_TESTS=1`), plus a broker-dependent test that waits for a real quorum-queue consumer timeout (`RABBITFLOW_BROKER_TIMEOUT_TESTS=1`; minutes long and not deterministic, so it is left out of push/PR runs and only runs on a manual dispatch of the CI workflow with the `broker_timeout_tests` input enabled, or locally).

---

## What's New in v8.3

- **Temporary runs over asynchronous sources** — `IRabbitFlowTemporary.RunAsync` accepts an `IAsyncEnumerable<T>` (three new overloads, mirroring the collection ones): elements are published and processed as the source yields them, without materializing it, and the run completes once the source ends and the observed messages finish. Cancellation, `RunTimeout` or a broker connection loss interrupt the source and return a partial result. See [Asynchronous Sources](docs/temporary-processing.md#asynchronous-sources-iasyncenumerablet).
- **Backpressure for asynchronous sources** — `RunTemporaryOptions.MaxInFlightMessages` caps the elements pulled from the source that have not reached a terminal state, so the pause propagates to the producer instead of the temporary queue absorbing the whole source. Must be at least `PrefetchCount`; ignored by the collection overloads. See [Backpressure](docs/temporary-processing.md#backpressure-maxinflightmessages).
- **Source state in the result** — `TemporaryRunResult.SourceCompleted` tells whether an asynchronous source finished normally (`null` for collections), `Success` is `false` for an interrupted source, and a failing source is reported in the new `Enumeration` error stage.
- **Disposable publisher** — on host shutdown the container now disposes the `IRabbitFlowPublisher` singleton: the confirm-channel pool is drained and the publisher connection is closed cleanly (a close failure is logged, never thrown into the shutdown). A publish attempted after disposal returns a failed result. See [Publisher Options](docs/configuration.md#publisher-options).
- **Progress reporting for temporary runs** — `RunTemporaryOptions.OnProgress` receives a `TemporaryRunProgress` snapshot (published, processed, succeeded, failed and in-flight counters) every `ProgressInterval` while the run is in progress. Calls never overlap, never block processing and act as a heartbeat; store the snapshot where other instances can read it, since a temporary queue is exclusive and cannot be inspected from another connection. See [Progress Reporting](docs/temporary-processing.md#progress-reporting-onprogress).
- **Consumer exchange/routing-key names** — `ConfigureAutoGenerate` `ExchangeName` and `RoutingKey` now reserve only `deadletter` (same rule as `DeclareExchange`), so a consumer can bind to an existing exchange such as `snapshots-exchange`. Queue names still reserve `deadletter`, `-exchange` and `-routing-key`. See [Reserved Name Substrings](docs/consumers.md#reserved-name-substrings).

---

## What's New in v8.2

- **Publisher channel pool** — single-message publishes now rent their confirm-channel from a bounded pool (`PublisherConnectionOptions.MaxPooledChannels`, default 8) instead of opening and closing a channel per publish, which starved the thread pool under large concurrent fan-outs and stalled consumers. The cap is strict; channels are discarded after a failed publish (never returned with ambiguous confirm state), and the pool drains whenever the publisher connection is replaced or disposed. Transactional batch channels are never pooled. See [Publisher Options](docs/configuration.md#publisher-options).
- **Publish never throws for broker failures** — connection and channel acquisition now happen inside the publish operation, so every failure surfaces as `PublishResult.Failed` / `BatchPublishResult.Failed` instead of an exception the caller didn't sign up for. See [Publishing](docs/publishing.md#publishing-messages).
- **Stuck-handler watchdog** — a handler that ignores its cancelled attempt token is abandoned after `Timeout` plus a 30s grace period: the prefetch slot is reclaimed, the message dead-letters (as a non-transient failure), and the detached task is observed and logged. Skipped when `Timeout <= 0`. See [Consumer Timeout](docs/consumers.md#consumer-timeout).

---

## What's New in v8.1

- **Publisher-owned exchange declaration** — declare the exchanges your service owns directly in `AddRabbitFlow`, with no consumer registration required. External clients bind their own queues and routing keys; your service just publishes. Declared at startup by a dedicated hosted service: idempotent, adopts an existing exchange on settings mismatch (with a warning) instead of failing the start, and keeps retrying in the background if the broker is down (requires `AutomaticRecoveryEnabled = true`, the default). See [Application-Owned Exchanges](docs/configuration.md#application-owned-exchanges).

```csharp
// If the file also imports RabbitMQ.Client, alias the enum:
// using ExchangeType = EasyRabbitFlow.Settings.ExchangeType;

builder.Services.AddRabbitFlow(cfg =>
{
    cfg.ConfigureHost(...);
    cfg.DeclareExchange("orders-events", ExchangeType.Topic);
    cfg.DeclareExchange("billing-events", ExchangeType.Fanout);
});
// No UseRabbitFlowConsumers() needed — works in a publisher-only service.
```

---

## What's New in v8.0

- **OpenTelemetry-ready observability** — `ActivitySource` spans with W3C trace-context propagation across the broker, a `Meter` with message counters and a processing-duration histogram, and a native health check. See [Observability](docs/observability.md).
- **Richer temporary batch processing** — `RunAsync` now returns a `TemporaryRunResult` with full counters and per-error detail, supports a whole-run `RunTimeout`, and ends early (instead of hanging) when the broker connection drops. See [Temporary Batch Processing](docs/temporary-processing.md).
- **Hardened dead-letter path** — failed messages are written with **publisher confirms** before acknowledging the original (see the documented fallback and durability limits), the envelope captures and restores the original AMQP properties on replay, and the reprocessor parks non-reprocessable messages instead of churning the DLQ. See [Dead-Letter Handling](docs/dead-letter.md).
- **Fixed-interval, transient-only retry** — the in-handler `RetryPolicy` is now a constant `RetryInterval` scoped to short transient failures (exponential backoff removed); long recovery windows belong to the reprocessor. See [Retry Policies](docs/consumers.md#retry-policies) and [Transient Exceptions](docs/transient-exceptions.md).
- **Queue state inspection & health check** — a single-round-trip `QueueState` snapshot API and an `AddHealthChecks().AddRabbitFlow()` probe. See [Queue Operations](docs/queue-operations.md).
- **Multi-targeting** — `netstandard2.1` (works on .NET 6/7+) and `net8.0`.

See the [Breaking Changes](#breaking-changes-v800) section below before upgrading.

---

## RabbitMQ 4.x compatibility

EasyRabbitFlow works against **RabbitMQ 3.13+ and 4.x**. RabbitMQ 4.x introduced a few server-side changes that affect queue declaration; here's how the library handles them:

- **`x-consumer-timeout` on classic queues (4.x rejects it).** RabbitMQ 4.x only accepts the `x-consumer-timeout` queue argument on quorum queues; declaring a classic queue with it fails (`PRECONDITION_FAILED - invalid arg 'x-consumer-timeout' ... of queue type rabbit_classic_queue`). Older releases of this library always set that argument on the auto-generated queue, so on RabbitMQ 4.x the main queue could not be created. **Fixed in v8.0.0-rc.3** (first stable release with the fix: 8.0.0): when the broker rejects the argument, the consumer logs a warning, **re-declares the queue without `x-consumer-timeout`, and continues** — so `AutoGenerate` works on both 3.x and 4.x with no code change.
  - Your per-message handler timeout (`ConsumerSettings.Timeout`) is **unaffected**: it is enforced by the library itself (a `CancellationToken`), not by the broker. On classic queues the broker-wide `consumer_timeout` still applies on 4.0–4.2, and from 4.3 classic queues have no consumer timeout at all. If you need a broker-side per-queue timeout, use a quorum queue (`QueueType = QueueType.Quorum`), where the derived `x-consumer-timeout` is accepted.

- **Quorum queues and consumer timeouts (4.3+).** On RabbitMQ 4.3+ a quorum queue that hits its consumer acknowledgement timeout **cancels the consumer** (`basic.cancel`) instead of closing the channel. Since v8.4.0 the consumer re-subscribes on its own; earlier versions stayed attached to a channel that delivered nothing until the process restarted. The broker setting `consumer_timeout_response = close_channel` (4.3.7+) restores the pre-4.3 behavior if you must stay on an older library version. See [Consumer Timeout](docs/consumers.md#consumer-timeout).

- **Brokers with `default_queue_type = quorum`.** A cluster or vhost configured that way turns every queue declared without `x-queue-type` — all auto-generated queues before v8.4.0 — into a quorum queue. Set `QueueType` explicitly to keep the type under the application's control. See [Queue types](docs/consumers.md#queue-types).

- **Transient non-exclusive queues are denied by default (`transient_nonexcl_queues`).** RabbitMQ 4.3+ rejects queues that are **both non-durable and non-exclusive** by default (`INTERNAL_ERROR - Feature 'transient_nonexcl_queues' is deprecated`). The library's default is `DurableQueue = true`, so the default configuration is safe. **Only if you explicitly set `DurableQueue = false`** on a consumer will 4.3+ reject it by default — keep the queue durable (recommended) or enable `deprecated_features.permit.transient_nonexcl_queues = true` on the broker. Temporary queues created via `IRabbitFlowTemporary` are **exclusive**, so they are unaffected — and since v8.4.0 they are declared explicitly **classic** (`x-queue-type = classic`), so a broker with `default_queue_type = quorum` cannot change their type (quorum queues cannot be exclusive anyway). See [Queue type and broker versions](docs/temporary-processing.md#queue-type-and-broker-versions).

- **Deploying on a new broker: exchanges you never named (v9.0.0).** Before v9.0.0 every auto-generated consumer declared `{queue}-exchange` and bound its queue to it, whether or not anything used it. From v9.0.0 that exchange is declared only when the consumer sets `ExchangeName`, `RoutingKey` or `GenerateExchange = true`. On the broker you are leaving it still exists, so a publisher that sends to it keeps working there; on a **new** broker or vhost it is never created and that publish returns a failed result. Before moving a service, check what its publishers send to: anything addressed to a `{queue}-exchange` nobody named needs `GenerateExchange = true` on the consumer (or the publisher changed to publish to the queue by name). See [Breaking Changes (v9.0.0)](#breaking-changes-v900).

- **Not affected:** the library uses per-consumer QoS (`global: false`), so the deprecation of global QoS does not apply, and it never sets the removed CQv1 arguments (`x-queue-mode`, `x-queue-version = 1`).

---

## Documentation

| Guide | Contents |
|-------|----------|
| [Getting Started](#getting-started) | Installation and a four-step quick start |
| [Configuration](docs/configuration.md) | Host settings, JSON serialization, publisher options, application-owned exchanges |
| [Consumers](docs/consumers.md) | Implementing & registering consumers, auto-generate topology, retry policies, consumer timeout, message context |
| [Dead-Letter Handling](docs/dead-letter.md) | Delivery guarantee, replicas, reprocessor, manual replay safety net |
| [Publishing Messages](docs/publishing.md) | Single & batch publishing, idempotency, correlation, per-call AMQP options |
| [Queue Operations](docs/queue-operations.md) | Queue state inspection and purging |
| [Temporary Batch Processing](docs/temporary-processing.md) | Collection and asynchronous-source workflows with auto-cleanup |
| [Observability](docs/observability.md) | Distributed tracing, metrics, health check |
| [Transient Exceptions](docs/transient-exceptions.md) | Transient vs. permanent failures and custom retry logic |
| [Sample Project](docs/sample-project.md) | Runnable sample API and Aspire AppHost |
| [API Reference](docs/api-reference.md) | Registered services, extension methods, performance notes |

---

## Why EasyRabbitFlow?

| Feature | EasyRabbitFlow |
|---------|----------------|
| Fluent, strongly-typed configuration | ✅ |
| Automatic queue / exchange / dead-letter generation | ✅ |
| Publisher-owned exchange declaration — no consumer required (`DeclareExchange`) | ✅ |
| Reflection-free per-message processing | ✅ |
| Retry of transient failures from the dead-letter queue (reprocessor) | ✅ |
| Temporary batch processing with auto-cleanup (`IReadOnlyList<T>` / `IAsyncEnumerable<T>`, opt-in backpressure) | ✅ |
| Queue state & purge utilities | ✅ |
| Full DI integration (scoped/transient/singleton) | ✅ |
| Publisher confirms (single) & transactional batch | ✅ |
| Built-in `MessageId` metadata on every message (auto-GUID or caller-supplied deterministic key) | ✅ |
| CorrelationId support (end-to-end tracing) | ✅ |
| `ActivitySource` spans + W3C trace context propagation (OpenTelemetry-ready) | ✅ |
| Built-in metrics (`Meter`) — counters + processing-duration histogram | ✅ |
| Native health check (`AddHealthChecks().AddRabbitFlow()`) | ✅ |
| Graceful shutdown: bounded drain of in-flight handlers before closing channels | ✅ |
| Bounded confirm-channel pool for high-concurrency single-message publishing | ✅ |
| Stuck-handler watchdog — a handler that ignores cancellation can't hold a prefetch slot forever | ✅ |
| `RabbitFlowMessageContext` per-message metadata | ✅ |
| Rich `PublishResult` / `BatchPublishResult` types | ✅ |
| Thread-safe channel operations | ✅ |
| Multi-targeted: .NET Standard 2.1 (works with .NET 6, 7+) and .NET 8 (used by .NET 8, 9+) | ✅ |

---

## Public Services

EasyRabbitFlow registers a small set of services through `AddRabbitFlow(...)`. Inject any of them anywhere in your app via DI.

| Service | Lifetime | What it does |
|---------|----------|--------------|
| [`IRabbitFlowPublisher`](docs/publishing.md) | Singleton | Publishes single messages (with publisher confirms) or batches (transactional / individually confirmed). Returns a rich `PublishResult` / `BatchPublishResult`, and supports `MessageId`, `CorrelationId`, and per-call AMQP options. |
| [`IRabbitFlowConsumer<TEvent>`](docs/consumers.md) | Transient | The interface **you** implement. Each consumer's `HandleAsync` receives the deserialized event, a `RabbitFlowMessageContext` (metadata), and a `CancellationToken`. Registered with `AddConsumer<TConsumer>(...)`, resolved per message from a fresh DI scope, and run by the hosted service. |
| [`IRabbitFlowTemporary`](docs/temporary-processing.md) | Singleton | Collection or asynchronous-source processing over an automatically managed temporary queue. `RunAsync` returns counters, per-error detail and asynchronous source completion state. |
| [`IRabbitFlowState`](docs/queue-operations.md) | Singleton | Single-round-trip queue inspection — message and consumer counts, existence — for one queue (`GetQueueStateAsync`) or many (`GetQueuesStateAsync`). |
| [`IRabbitFlowPurger`](docs/queue-operations.md) | Singleton | Empties a queue of all its messages. |
| [`IRabbitFlowConsumerMonitor`](docs/observability.md#consumer-monitor) | Singleton | Read-only runtime state of this application's consumers: status (running, recovering, faulted, ...), active handlers, recoveries and last error. |
| [`ConsumerHostedService`](docs/consumers.md) | Hosted | Background service (started by `UseRabbitFlowConsumers()`) that owns the lifecycle of every registered consumer: declares topology, dispatches messages, applies retry policies, abandons stuck handlers, dead-letters failures, and drains in-flight handlers on shutdown. |
| [`DeadLetterReprocessorHostedService`](docs/dead-letter.md#dead-letter-reprocessor) | Hosted | Background service (also started by `UseRabbitFlowConsumers()`) that runs the dead-letter reprocessor cycles: re-enqueues transient failures from the DLQ and parks exhausted/permanent ones. |
| [`TopologyHostedService`](docs/configuration.md#application-owned-exchanges) | Hosted | Background service (registered by `DeclareExchange(...)`, no `UseRabbitFlowConsumers()` required) that declares application-owned exchanges at startup. |

See the [API Reference](docs/api-reference.md) for extension methods, configurator options, and observability constants.

---

## Getting Started

### Installation

```bash
dotnet add package EasyRabbitFlow
```

### Quick Start

**1. Define your event model:**

```csharp
public class OrderCreatedEvent
{
    public string OrderId { get; set; } = string.Empty;
    public decimal Total { get; set; }
    public DateTime CreatedAt { get; set; }
}
```

**2. Implement a consumer:**

```csharp
public class OrderConsumer : IRabbitFlowConsumer<OrderCreatedEvent>
{
    private readonly ILogger<OrderConsumer> _logger;

    public OrderConsumer(ILogger<OrderConsumer> logger)
    {
        _logger = logger;
    }

    public async Task HandleAsync(OrderCreatedEvent message, RabbitFlowMessageContext context, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Processing order {OrderId}, total: {Total}, correlationId: {CorrelationId}",
            message.OrderId, message.Total, context.CorrelationId);

        // Your business logic here: save to DB, send email, call API, etc.
        await Task.CompletedTask;
    }
}
```

**3. Configure in `Program.cs`:**

```csharp
builder.Services
    .AddRabbitFlow(cfg =>
    {
        cfg.ConfigureHost(host =>
        {
            host.Host = "localhost";
            host.Port = 5672;
            host.Username = "guest";
            host.Password = "guest";
        });

        cfg.AddConsumer<OrderConsumer>("orders-queue", c =>
        {
            c.AutoGenerate = true;
            c.PrefetchCount = 10;
            c.Timeout = TimeSpan.FromSeconds(30);
            c.ConfigureAutoGenerate(ag => ag.QueueType = QueueType.Classic); // state the type; don't rely on the broker default
            c.ConfigureDeadLetterReprocess(r =>                               // failed messages retried from the DLQ
            {
                r.Enabled = true;
                r.MaxReprocessAttempts = 3;
                r.Interval = TimeSpan.FromMinutes(15);
            });
        });
    })
    .UseRabbitFlowConsumers(); // Starts background consumer automatically
```

**4. Publish from an endpoint or service:**

```csharp
app.MapPost("/orders", async (OrderCreatedEvent order, IRabbitFlowPublisher publisher) =>
{
    var result = await publisher.PublishAsync(order, "orders-queue");
    return result.Success
        ? Results.Ok(new { result.Destination, result.MessageId, result.TimestampUtc })
        : Results.Problem(result.Error?.Message);
});
```

That's it — **four steps** from zero to a working publish/consume pipeline.

---

<a id="breaking-changes-v900"></a>

## ⚠️ Breaking Changes (v9.0.0)

v9.0.0 removes the members that were marked `[Obsolete]` and changes several behaviors. The removals fail at compile time; the behavior changes do not, so read them before upgrading.

**An exchange is generated only when the consumer asks for one**

With `AutoGenerate = true`, earlier versions declared `{queue}-exchange` and bound the queue to it with `{queue}-routing-key` for every consumer, unless `GenerateExchange` was set to `false`. From v9.0.0 an exchange is declared only when the registration sets `ExchangeName`, `RoutingKey` or `GenerateExchange = true`. A consumer that sets none of them gets its queue and its dead-letter topology, and is reached by publishing to the queue by name.

Exchanges and bindings already declared on a broker are never removed, so an existing setup keeps working for as long as that topology stays in place. The difference shows when it has to be built again:

- On a **new** broker or vhost, or for a **new** queue, the default-named exchange is never declared. A publish to it returns a failed `PublishResult`.
- When an **existing queue is deleted and recreated** (by hand, or an auto-delete queue that comes back), its bindings are gone and the library no longer restores the default one. The old exchange is still there, so a publish to it is accepted and, without `Mandatory = true`, **confirmed by the broker and delivered to no queue** — a silent loss, not a failed result.

**Migration:** if anything publishes to a `{queue}-exchange` you never named, add `ag.GenerateExchange = true` to that consumer's `ConfigureAutoGenerate(...)`. Consumers that set `ExchangeName` or `RoutingKey`, and publishers that publish to a queue by name, need no change. See [When an exchange is generated](docs/consumers.md#when-an-exchange-is-generated).

**`ConfigureJsonSerializerOptions(json => ...)` is obsolete**

Nothing changes at run time: the delegate still receives empty options and messages keep their exact format. The method is marked `[Obsolete]`, so a build that treats warnings as errors fails on it.

**Migration:** add the starting point as the first argument. `JsonSerializerDefaults.General` keeps today's behavior exactly; `JsonSerializerDefaults.Web` gives the library's defaults plus your changes, which can change the property names a delegate did not set — check the services that read those messages first.

**`ConfigureHost`, `ConfigureJsonSerializerOptions` and `ConfigurePublisher` can be called only once**

A second call throws a `RabbitFlowException` at registration. Before, a second `ConfigureHost` or `ConfigurePublisher` replaced the first one's values and a second `ConfigureJsonSerializerOptions` was ignored, both silently.

**Migration:** set every value in a single call.

**`AddConsumer` rejects registrations that could not work**

It throws a `RabbitFlowException` for a consumer class that implements `IRabbitFlowConsumer<TEvent>` for several event types (the first one was picked silently) and for a value-type event.

**Migration:** use one consumer class per event type.

**A consumer with `PrefetchCount = 0` now consumes**

`PrefetchCount` is also the number of handlers that may run at once, so with `0` a consumer subscribed and never processed a message. It is now treated as `1`, with a warning in the log when the consumer starts.

**Migration:** if `0` was used to keep a consumer from consuming, use `Enable = false` instead.

**Retry, auto-generate and reprocessor settings belong to each registration**

A consumer class registered for several queues used to share the last registration's `ConfigureAutoGenerate` and `ConfigureDeadLetterReprocess` values across all its queues. Each registration now keeps its own, and a registration that configures none gets the defaults. The library also no longer reads an `AutoGenerateSettings<TConsumer>` or `DeadLetterReprocessSettings<TConsumer>` that the application registered in the container by hand.

**Migration:** repeat the `Configure...` call in every registration that needs it.

**A `Confirm` batch can send messages after one the broker refuses**

`PublishBatchAsync` in `Confirm` mode without `Mandatory` now awaits confirmations in windows of up to 128 messages. A message the broker refuses (a nack) is known when its window is awaited, so the rest of that window has already been sent; before, nothing was sent after the first refused message. A message that cannot be sent at all (`null`, empty `MessageId`, serialization error) still ends the batch at that message, and batches with `Mandatory = true` still publish one message at a time.

**Temporary runs: `onError` has a new parameter**

`onError` was `Func<T, CancellationToken, Task>` and is now `Func<T, TemporaryRunError, CancellationToken, Task>`: the error says at which stage the message failed and why.

**Migration:** add the middle parameter — `onError: (message, error, ct) => ...`, or `(message, _, ct)` to ignore it.

**Temporary runs: a run that cannot start returns a result instead of throwing**

When the broker cannot be reached or the temporary queue cannot be created, `RunAsync` used to throw the connection exception. It now returns a failed `TemporaryRunResult` with one error of stage `Setup` and invokes the completion callback.

**Migration:** replace a `try`/`catch` around `RunAsync` for broker failures with a check of `result.Success` / `result.Errors`. Invalid arguments still throw.

**Temporary runs: an empty collection invokes the completion callback**

With a `null` or empty collection `RunAsync` used to return without invoking `onCompleted` / `onCompletedAsync`. It now invokes it with the empty result, as it already did for an empty asynchronous source.

**Migration:** a completion callback that announces the end of a job (a notification, a status update) now runs for empty jobs too; check `result.TotalMessages` if that is not wanted.

**`BatchPublishResult.MessageIds` lists the messages sent, not the confirmed ones**

In `Confirm` mode `MessageIds` used to contain only the messages the broker had confirmed. It now contains, in both modes, the messages that were handed to the broker, and the confirmed ones are in the new `ConfirmedMessageIds`.

**Migration:** code that reads `MessageIds` of a failed `Confirm` batch to know what was delivered must read `ConfirmedMessageIds` instead. For a successful batch both lists are the same.

**In-process retries are removed (`ConfigureRetryPolicy`, `RetryPolicy<TConsumer>`)**

Deprecated since v8.4.0. A delivery now gets one handler attempt: a transient failure or a handler timeout is dead-lettered after it, instead of being retried `MaxRetryCount` times inside the same delivery. Retries come from the dead-letter reprocessor, at least 10 minutes later, and only for consumers that configure it. The metric `easyrabbitflow.messages.retried` is gone, and the derived `x-consumer-timeout` is now `max(60s, Timeout + 30s + 10s)`, without the per-attempt multiplier.

Processing order can change too: an in-process retry held its delivery, so with `PrefetchCount = 1` the next message waited; a message that fails now comes back from the reprocessor later, behind the messages that arrived in between.

**Migration:** delete the `ConfigureRetryPolicy(...)` call and add `ConfigureDeadLetterReprocess(...)` if the consumer has none. A retry that must happen within seconds belongs inside the handler (for example a retry policy on the `HttpClient` it calls), kept under `Timeout`. A quorum queue created by an earlier version with a retry policy keeps its larger `x-consumer-timeout`; the consumer adopts it with a warning, and deleting and recreating the queue applies the new value. See [Retries](docs/consumers.md#retries).

**`DisposePublisherConnection` is removed**

The option closed the publisher's only connection after every publish, under any publish still in flight. The publisher always keeps one long-lived connection, re-created automatically if it drops.

**Migration:** delete the assignment.

**`RabbitFlowOverRetriesException` is removed**

The type was no longer thrown by the library. Remove any `catch` or reference to it.

---

<a id="breaking-changes-v800"></a>

## ⚠️ Breaking Changes (v8.0.0)

**`IRabbitFlowTemporary.RunAsync` now returns `TemporaryRunResult` instead of `int`**

All three overloads return a rich result (`TotalMessages`, `PublishedMessages`, `ProcessedMessages`, `SucceededMessages`, `FailedMessages`, `Success`, `Duration`, `Errors`); the `<T, TResult>` overload returns `TemporaryRunResult<TResult>` with a `Results` collection. See [Temporary Batch Processing](docs/temporary-processing.md#temporary-batch-processing).

**Migration:** replace `int processed = await temporary.RunAsync(...)` with `var run = await temporary.RunAsync(...)` and read `run.ProcessedMessages` (or the richer counters).

**`onCompleted` / `onCompletedAsync` now receive the `TemporaryRunResult` instead of loose counters**

The completion callbacks no longer take separate `processed` / `errors` (or a `ConcurrentQueue<TResult>`) arguments — they receive the same `TemporaryRunResult` that `RunAsync` returns, so the callback sees the full picture (counters, correlation id, queue name, duration, `Success`, `Errors`, and — for the `<T, TResult>` overload — the collected `Results`). New signatures:

| Callback | Before | After |
|----------|--------|-------|
| `onCompleted` | `Action<int, int>` | `Action<TemporaryRunResult>` |
| `onCompletedAsync` | `Func<int, int, CancellationToken, Task>` | `Func<TemporaryRunResult, CancellationToken, Task>` |
| `onCompletedAsync` (`<T, TResult>`) | `Func<int, ConcurrentQueue<TResult>, Task>` | `Func<TemporaryRunResult<TResult>, CancellationToken, Task>` |

**Migration:**

```csharp
// Before
onCompleted: (processed, errors) => Log(processed, errors)
onCompletedAsync: async (processed, errors, ct) => await Flush(processed, errors, ct)
onCompletedAsync: async (count, results) => await Save(results)            // <T, TResult>

// After
onCompleted: run => Log(run.ProcessedMessages, run.FailedMessages)
onCompletedAsync: async (run, ct) => await Flush(run.ProcessedMessages, run.FailedMessages, ct)
onCompletedAsync: async (run, ct) => await Save(run.Results)               // <T, TResult>
```

> The `<T, TResult>` completion callback also gains the `CancellationToken` it previously lacked.

**`IRabbitFlowState` has two new interface members**

`GetQueueStateAsync` and `GetQueuesStateAsync` were added (see [Queue State Inspection](docs/queue-operations.md#queue-state-inspection)). No change for callers; custom implementations of the interface (e.g. test mocks) must add the new members.

**Transient classification broadened (behavior change)**

The in-process retry policy, the dead-letter envelope, and the reprocessor now share one inheritance-aware classifier: subclasses of `RabbitFlowTransientException`, `TimeoutException`, and transient HTTP failures (`HttpRequestException` with no response or status 408/429/502/503/504) are retried automatically — including through the inner-exception chain. Previously these required manual wrapping; messages that used to go straight to the DLQ may now be retried first. See [Transient Exceptions](docs/transient-exceptions.md#transient-exceptions-and-custom-retry-logic).

**Dead-letter reprocessor parks non-reprocessable messages (behavior change)**

Exhausted, permanent, and malformed messages are moved once to `{queue}-deadletter-parking` (declared durable by the reprocessor) instead of rotating through the DLQ on every cycle. Tooling or operators that inspected those messages in the DLQ should look at the parking queue instead. See [Dead-Letter Reprocessor](docs/dead-letter.md#dead-letter-reprocessor).

**Retry policy is now a fixed interval — exponential backoff removed**

`RetryPolicy<TConsumer>` no longer exposes `ExponentialBackoff`, `ExponentialBackoffFactor`, or `MaxRetryDelay`. The in-handler retry is intentionally scoped to short, ephemeral transient failures, so it now always waits a constant `RetryInterval` between attempts. For failures that take minutes to resolve, use the [dead-letter reprocessor](docs/dead-letter.md#dead-letter-reprocessor), which retries on a slow recovery cadence without holding the delivery unacknowledged. See [Retry Policies](docs/consumers.md#retry-policies).

**Migration:** delete `ExponentialBackoff`, `ExponentialBackoffFactor`, and `MaxRetryDelay` from your `ConfigureRetryPolicy(...)` calls (they no longer compile). Keep `MaxRetryCount` and `RetryInterval`. If you relied on long backoff windows, move that workload to the dead-letter reprocessor instead.

**Other changes (non-breaking but notable)**

- Multi-targeting: `netstandard2.1` + `net8.0`.
- OpenTelemetry-ready observability: `ActivitySource` spans with W3C trace-context propagation, a `Meter` with message counters and duration histograms, and a native health check. See [Observability](docs/observability.md#observability).
- Temporary runs support a whole-run `RunTimeout` and end early (with a `ConnectionLost` error entry) when the broker connection drops, instead of hanging.
- `onError` in temporary runs now also fires for publish failures, and `TemporaryRunError.MessageIndex` identifies the failed input message.
- The dead-letter envelope captures the original AMQP properties (`DeliveryMode`, headers, `Type`, `AppId`, …) and the reprocessor restores them on replay — persistent messages stay persistent.
- Consumers drain in-flight handlers (bounded) during shutdown before closing channels, avoiding redeliveries after deploys.

---

## ⚠️ Breaking Changes (v7.0.0)

**`ConfigureCustomDeadletter` and `CustomDeadLetterSettings<TConsumer>` removed**

The custom dead-letter feature has been replaced by `AutoGenerateSettings<TConsumer>.DeadLetterReplicas` (see [Dead-Letter Replicas](docs/dead-letter.md#dead-letter-replicas)). The new mechanism is strictly more capable:

- Replicates the dead-lettered message to any number of extra queues, not just one.
- Catches **all** failure modes — including messages that fail to deserialize. The old feature only fired when the message was successfully deserialized.
- Declares and binds the extra queues itself; no external topology setup required.
- Routes through the dead-letter exchange instead of issuing an extra publish call, so each replica queue receives the same payload as the primary DLQ (`DeadLetterEnvelope` when `ExtendDeadletterMessage = true`, raw body otherwise).

**Migration:** replace

```csharp
c.ConfigureCustomDeadletter(dl =>
{
    dl.DeadletterQueueName = "custom-errors-queue";
});
```

with

```csharp
c.AutoGenerate = true;                  // required
c.ConfigureAutoGenerate(ag =>
{
    ag.GenerateDeadletterQueue = true;  // required
    ag.DeadLetterReplicas.Add(new DeadLetterReplica
    {
        QueueName = "custom-errors-queue"
    });
});
```

If you previously consumed `"custom-errors-queue"` expecting the raw deserialized event, switch to consuming the `DeadLetterEnvelope` shape (or set `ExtendDeadletterMessage = false` if you only need the original body, at the cost of losing the error metadata on the primary DLQ).

**Dead-letter envelope and reprocessor publications now route through the named DLX**

Previously, the manual `DeadLetterEnvelope` publish from the consumer's error handler and the reprocessor's re-publish to the DLQ used the default exchange (`""`) with the queue name as routing key. They now publish via `{queueName}-deadletter-exchange` / `{queueName}-deadletter-routing-key` — the same path RabbitMQ uses for native dead-lettering.

**Migration:** no code change is required if you only consume the DLQ. The destination queue is identical and routing is transparent. This change is required for `DeadLetterReplicas` to work uniformly: extra queues bound to the DLX now receive a copy of every dead-lettered message, regardless of whether it arrived via native nack-driven dead-lettering or via the manual envelope path.

**`PublisherOptions` renamed to `PublisherConnectionOptions`**

Cosmetic rename to avoid the one-letter visual collision with the new per-call `PublishOptions` type (see next entry). The shape is the same as before, plus the new `PublisherId` property (see below). (v8.2 later added [`MaxPooledChannels`](docs/configuration.md#publisher-options) to this type.)

**Migration:** rename the type at the call site. If you only use the `pub => ...` lambda form, you won't see the change.

```diff
- cfg.ConfigurePublisher((PublisherOptions pub) =>
+ cfg.ConfigurePublisher((PublisherConnectionOptions pub) =>
  {
      pub.DisposePublisherConnection = false;
  });
```

**`PublishAsync` / `PublishBatchAsync`: `publisherId` and `jsonOptions` parameters replaced by `PublishOptions? options`**

The four publish overloads used to take `string publisherId = ""` and `JsonSerializerOptions? jsonOptions = null` as the last two parameters before `cancellationToken`. Both are gone, replaced by a single `PublishOptions? options = null` parameter that also exposes per-call AMQP metadata (`DeliveryMode`, `Headers`, `Type`, `AppId`, `Expiration`, `Priority`, `Timestamp`, `ReplyTo`, `ContentType`).

- `jsonOptions` per-call moved to `PublishOptions.JsonOptions`.
- `publisherId` is no longer per-call — it is now configured once via `PublisherConnectionOptions.PublisherId`. The previous per-call behavior was misleading: since the publisher caches a single connection internally, only the first call's value ever shaped the connection name; subsequent calls reused the cached connection regardless of what was passed.

**Migration:**

```diff
- await publisher.PublishAsync(order, "orders-queue",
-     correlationId: requestId,
-     publisherId: "checkout",
-     jsonOptions: customJson);
+
+ // Once, at startup:
+ cfg.ConfigurePublisher(pub => pub.PublisherId = "checkout");
+
+ // Per call:
+ await publisher.PublishAsync(order, "orders-queue",
+     correlationId: requestId,
+     options: new PublishOptions { JsonOptions = customJson });
```

Callers using only `messageId:` / `correlationId:` named arguments are unaffected. Positional callers, and any callers using `publisherId:` or `jsonOptions:` named arguments, must update.

---

## ⚠️ Breaking Changes (v6.0.0)

**`PublisherOptions.IdempotencyEnabled` removed**

Every published message now carries a `MessageId` unconditionally. The publisher no longer offers a knob to disable identification — it was a misnamed footgun (auto-GUID per call doesn't actually provide idempotency anyway, since retries get a new GUID).

**Migration:** delete the line. Behavior is now what `IdempotencyEnabled = true` used to do.

 ```diff

cfg.ConfigurePublisher(pub =>
 {
     pub.DisposePublisherConnection = false;
    pub.IdempotencyEnabled = true;
 });
 ```

**`PublishAsync` gained a `messageId` parameter; `PublishBatchAsync` gained a `messageIdSelector` parameter**

For real publish-side idempotency (deterministic key derived from business data), pass the value yourself:

``` csharp
// Single — caller supplies the key
await publisher.PublishAsync(order, "orders-queue", messageId: $"order-{order.Id}-created");

// Batch — selector produces a key per event
await publisher.PublishBatchAsync(orders, "orders-queue", messageIdSelector: o => $"order-{o.Id}-created");
```

If you don't pass anything, you still get a unique GUID per message — same as before with `IdempotencyEnabled = true`.

**`PublishResult.MessageId` is now `string` (non-nullable)**

Always populated. If you had `if (result.MessageId != null) ...`, it's now dead code; just use `result.MessageId` directly.

**Positional argument breakage**

`PublishAsync` and `PublishBatchAsync` shifted parameters to insert `messageId` / `messageIdSelector` before `correlationId`. Callers using **named** arguments (`correlationId:`, `routingKey:`, etc.) are unaffected. Positional callers must update.

**`IServiceProvider.InitializeConsumerAsync<TEvent, TConsumer>` removed**

The manual consumer-bootstrap extension — deprecated since v4 in favor of the hosted service registered by `UseRabbitFlowConsumers()` — is gone. All consumers are now started exclusively by the hosted service.

**Migration:** delete any `InitializeConsumerAsync` calls from `Program.cs`/`Startup.cs` and ensure your RabbitFlow registration ends with `.UseRabbitFlowConsumers()`. The hosted service picks up every consumer added via `settings.AddConsumer<TConsumer>(...)` automatically.

```diff
- await app.Services.InitializeConsumerAsync<OrderEvent, OrderConsumer>();
- await app.Services.InitializeConsumerAsync<EmailEvent, EmailConsumer>();
+ // nothing to do — UseRabbitFlowConsumers() in your service registration handles it
```

`ConsumerRegisterSettings` (the options bag taken by that extension) is no longer reachable from public API surface.

**`RetryPolicy.MaxRetryCount` semantics changed — now counts retries, not attempts**

Previously `MaxRetryCount = N` meant "process at most N times" (so `1` was the weird "process once, never retry" default). It now counts **retries after the initial attempt fails**:

- `0` — no retries (1 attempt total). This is the new default.
- `1` — one retry after the first failure (2 attempts total).
- `3` — three retries after the first failure (4 attempts total).

**Migration:** any consumer that explicitly set `MaxRetryCount = N` will now perform one extra attempt. To preserve the old behavior, change `MaxRetryCount = N` to `MaxRetryCount = N - 1`. Consumers relying on the default get a behavior change too — the previous default `1` (one attempt, no retry) and the new default `0` are equivalent, so no action needed there. The auto-generated queue's `x-consumer-timeout` follows the new formula `max(60s, (Timeout + 30s grace) × (MaxRetryCount + 1) + Σ RetryIntervals + 10s)` — floored at 60s because RabbitMQ rejects consumer timeouts below one minute (since 8.4.0 the grace counts once per attempt and 10s are added for dead-lettering; 8.3 budgeted the grace once in total).

**`ConsumerSettings.ExtendDeadletterMessage` default changed from `false` to `true`**

Failed messages now land on the dead-letter queue wrapped in the `DeadLetterEnvelope` (with exception type, message, stack trace, inner exceptions, `MessageId`, `CorrelationId`, and `reprocessAttempts`) by default. Previously the raw payload was nacked and the broker forwarded it untouched.

**Migration:** if you have downstream tooling that reads the DLQ and expects the original message bytes, either set `c.ExtendDeadletterMessage = false` per consumer to keep the old shape, or update the consumer to deserialize `DeadLetterEnvelope` and read `envelope.MessageData`. Consumers that already set this to `true` (and anyone using the dead-letter reprocessor, which forces it on) are unaffected.

## ⚠️ Breaking Changes (v5.0.0)

**`IRabbitFlowConsumer<TEvent>.HandleAsync` signature changed**

A new `RabbitFlowMessageContext` parameter was added to provide AMQP metadata (MessageId, CorrelationId, headers, delivery info) directly to each consumer.

```diff
 - Task HandleAsync(TEvent message, CancellationToken cancellationToken);
 + Task HandleAsync(TEvent message, RabbitFlowMessageContext context, CancellationToken cancellationToken);
```

**How to migrate:** Add the `RabbitFlowMessageContext context` parameter to every `HandleAsync` implementation. If you don't need the context, simply ignore it:

```csharp

public Task HandleAsync(MyEvent message, RabbitFlowMessageContext context, CancellationToken ct)
{
    // context is available but not required to use
    return ProcessAsync(message, ct);
}
```

**Other changes in v5.0.0:**

- `PublishAsync` / `PublishBatchAsync` now accept an optional `correlationId` parameter.

- `PublishAsync` returns `PublishResult` (instead of `bool`). Use `result.Success` instead of the raw return value.
- `PublishBatchAsync` is new — publish multiple messages in a transaction (`Transactional`) or individually confirmed (`Confirm`).
- `ChannelMode` was removed from `PublisherOptions` — it is now a per-call parameter on `PublishBatchAsync` (defaults to `Transactional`). Single-message publishes always use publisher confirms.
- `PublisherOptions.IdempotencyEnabled` introduced (later removed in v6.0.0; `MessageId` is now always assigned).

---

## License

This project is licensed under the [MIT License](LICENSE.txt).
