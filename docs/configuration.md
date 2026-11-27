## Configuration

All configuration is done through the `AddRabbitFlow` extension method:

```csharp
builder.Services.AddRabbitFlow(cfg =>
{
    cfg.ConfigureHost(...);                    // Connection settings
    cfg.ConfigureJsonSerializerOptions(...);   // Serialization (optional)
    cfg.ConfigurePublisher(...);               // Publisher behavior (optional)
    cfg.DeclareExchange(...);                  // Application-owned exchanges (optional)
    cfg.AddConsumer<T>(...);                   // Register consumers
});
```

Configuration mistakes are reported with a `RabbitFlowException` that names the problem (v9.0.0):

- **`ConfigureHost`, `ConfigureJsonSerializerOptions` and `ConfigurePublisher` are called once each.** A second call — in the same `AddRabbitFlow` or in another one on the same service collection — is rejected at registration. Before v9.0.0 a second `ConfigureHost` or `ConfigurePublisher` silently replaced the first one's values, and a second `ConfigureJsonSerializerOptions` was silently ignored. Set every value in a single call.
- **A missing `ConfigureHost` says so.** Without it (and without a `ConnectionFactory` registered by the application), the first use of the publisher, the consumers, the state service or a temporary run fails with "No RabbitMQ host is configured" instead of an unresolved-dependency error.
- Consumer registrations are validated too: see [Registration rules](consumers.md#registration-rules).

### Host Settings

```csharp
cfg.ConfigureHost(host =>
{
    host.Host = "rabbitmq.example.com";
    host.Port = 5672;
    host.Username = "admin";
    host.Password = "secret";
    host.VirtualHost = "/";
    host.AutomaticRecoveryEnabled = true;
    host.NetworkRecoveryInterval = TimeSpan.FromSeconds(10);
    host.RequestedHeartbeat = TimeSpan.FromSeconds(30);
});
```

| Property | Type | Default | Description |
|----------|------|---------|-------------|
| `Host` | string | `"localhost"` | RabbitMQ server hostname or IP |
| `Port` | int | `5672` | AMQP port |
| `Username` | string | `"guest"` | Authentication username |
| `Password` | string | `"guest"` | Authentication password |
| `VirtualHost` | string | `"/"` | RabbitMQ virtual host |
| `AutomaticRecoveryEnabled` | bool | `true` | Enables EasyRabbitFlow's own consumer recovery (re-connects, re-creates the channel and re-declares the full topology on an unexpected shutdown). The RabbitMQ client's built-in recovery is always disabled to avoid running two recovery systems at once. |
| `NetworkRecoveryInterval` | TimeSpan | `10s` | Base delay for the library's recovery. Consumers back off exponentially from this value, capped at 30s (or at this value when it is larger). Startup exchange declaration ([below](#application-owned-exchanges)) retries at this fixed interval (minimum 1s), without backoff. |
| `RequestedHeartbeat` | TimeSpan | `30s` | Heartbeat interval for connection health |

### JSON Serialization

By default EasyRabbitFlow serializes and deserializes messages with `JsonSerializerOptions.Web`: camelCase property
names, case-insensitive reading and numbers accepted as strings — the defaults ASP.NET Core uses for JSON. The same
options are used by the publisher, the consumers, temporary runs and the dead-letter reprocessor.

There are two ways to change them (v9.0.0), and both say where the options start from.

**Start from a set of defaults and adjust.** The delegate only sets what should differ:

```csharp
// The library's defaults, with one change: camelCase etc. are kept
cfg.ConfigureJsonSerializerOptions(JsonSerializerDefaults.Web, json =>
{
    json.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
});

// Plain System.Text.Json (PascalCase, case-sensitive), with one change
cfg.ConfigureJsonSerializerOptions(JsonSerializerDefaults.General, json => json.WriteIndented = true);
```

**Pass an instance.** The library uses it exactly as it is, adding nothing:

```csharp
cfg.ConfigureJsonSerializerOptions(JsonSerializerOptions.Default);   // plain System.Text.Json
cfg.ConfigureJsonSerializerOptions(myAppJsonOptions);                // the options the application already uses
```

Call one form, once: a second call throws a `RabbitFlowException`. A single publish can still override the options
through [`PublishOptions.JsonOptions`](publishing.md#per-call-amqp-options-publishoptions).

> **Deprecated in v9.0.0: `ConfigureJsonSerializerOptions(json => ...)` without a starting point.** That delegate
> receives an **empty** `JsonSerializerOptions`, not the web defaults: whatever it does not set falls back to PascalCase
> and case-sensitive reading, so setting a single property silently changes the format of the messages. It still works
> exactly as before and now produces a compiler warning. To migrate without changing anything, add
> `JsonSerializerDefaults.General` as the first argument; to get the library's defaults plus your changes, use
> `JsonSerializerDefaults.Web` — and check that every service that reads those messages agrees on the property names.

### Publisher Options

`ConfigurePublisher` sets connection and channel reuse options. Message-level settings belong in the `PublishOptions` passed to each publish call, including `Mandatory` (default `false`), `DeliveryMode` and `Priority`; see [Publishing options](publishing.md#per-call-amqp-options-publishoptions).

```csharp
cfg.ConfigurePublisher(pub =>
{
    pub.MaxPooledChannels = 8;              // Confirm-channels kept open for reuse (default)
});
```

| Property | Type | Default | Description |
|----------|------|---------|-------------|
| `PublisherId` | string | `""` | Label appended to the publisher connection name in the management UI |
| `MaxPooledChannels` | int | `8` | Confirm-channels kept open for reuse by single-message publishes and `Confirm` batches. A reuse cap, not a concurrency limit: publishes beyond it open a channel on demand and dispose it on return. Size it to the expected number of concurrent single-message publishes. |

**Tuning `MaxPooledChannels`:** the default of 8 saturates moderate concurrency (up to ~16 concurrent
publishes). If your service performs sustained high-concurrency fan-outs of *single-message* publishes
(e.g. hundreds of `PublishAsync` calls in flight at once), raise it toward the expected concurrency — around
32 is a good ceiling: all pooled channels share one connection, so far larger values add contention instead of
throughput. The pool grows on demand up to the cap, so a higher value costs nothing until bursts actually
occur; after a burst, up to that many idle channels stay open on the publisher connection. A `Confirm`
batch rents one channel from this pool for the whole batch (v9.0.0), so size the cap to the batches and single
publishes in flight together; a `Transactional` batch always opens its own dedicated channel and never uses
the pool.

Pool lifecycle guarantees:

- `MaxPooledChannels` is a **strict cap** — concurrent returns never overshoot it.
- Only channels whose publish **succeeded** return to the pool. After a failure (timeout, cancellation,
  protocol error) the channel is discarded even if still open, since it may hold ambiguous confirm-tracking
  state. Under a burst of failures the pool drains and channel-open cost reappears until publishes succeed again.
- The pool is fully drained whenever the publisher connection is replaced (e.g. after a broker restart) or
  disposed — stale channels never linger across connections.

**Shutdown.** `IRabbitFlowPublisher` is a disposable singleton, so the DI container disposes it when the host
stops (both `ServiceProvider.Dispose()` and `DisposeAsync()` work): the confirm-channel pool is drained and the
publisher connection is closed. The close is best-effort — if the connection already died, the failure is logged
as a warning and the resources are released anyway, never thrown into the host's shutdown. Disposing twice is a
no-op. A publish attempted after disposal does not throw: it returns a failed `PublishResult` /
`BatchPublishResult` whose `Error` is an `ObjectDisposedException`, consistent with the
[exception contract](publishing.md#publishing-messages).

### Application-Owned Exchanges

A publisher-only service can declare the exchanges it owns without registering any consumer. This is the
standard ownership split in event-driven topologies: **the producer owns the exchange; each consumer owns its
queue and bindings**. External clients bind their own queues and routing keys to the exchange without the
publishing service knowing about them.

```csharp
cfg.DeclareExchange("orders-events", ExchangeType.Topic);

cfg.DeclareExchange("billing-events", ExchangeType.Fanout, exchange =>
{
    exchange.Durable = true;        // default
    exchange.AutoDelete = false;    // default
    exchange.Args = new Dictionary<string, object?>
    {
        ["alternate-exchange"] = "billing-events-unrouted"
    };
});
```

Call `DeclareExchange` once per exchange — as many as the service owns. The exchanges are created at
application startup by a dedicated hosted service; `UseRabbitFlowConsumers()` is **not** required.

| Parameter / Property | Type | Default | Description |
|----------------------|------|---------|-------------|
| `exchangeName` | string | — | Name of the exchange. Must be non-empty; names containing `deadletter` are reserved for framework-generated dead-letter topology. |
| `exchangeType` | ExchangeType | `Direct` | Routing semantics: `Direct`, `Fanout`, `Topic`, or `Headers`. |
| `Durable` | bool | `true` | Whether the exchange survives broker restarts. |
| `AutoDelete` | bool | `false` | Whether the exchange is deleted when its last binding is removed. Rarely wanted for a publisher-owned exchange. |
| `Args` | IDictionary | `null` | Optional exchange arguments (e.g. `alternate-exchange`). |

Behavior notes:

- **Idempotent** — an exchange that already exists with identical settings is a no-op.
- **Mismatch-tolerant** — if the exchange already exists with a different type or arguments, the existing
  exchange is adopted and a warning is logged instead of failing the application start. To apply the new
  settings, delete the exchange on the broker (draining bound queues first) and restart.
- **Broker down at startup** — the host still starts. When `AutomaticRecoveryEnabled` is `true` (default),
  declaration keeps retrying in the background at a fixed `NetworkRecoveryInterval` (minimum 1s, no backoff)
  until it succeeds; when it is `false`, exchanges stay undeclared until the application restarts. Publishes
  to a not-yet-declared exchange fail and surface through `PublishResult.Success` / `Error` in the meantime.
- Invalid declarations throw `RabbitFlowException` at configuration time: an empty name, a name containing
  `deadletter`, or declaring the same name twice (comparison is case-sensitive).
- `DeclareExchange` requires `ConfigureHost` — the startup declaration service needs the connection settings.

> **`ExchangeType` name collision:** `EasyRabbitFlow.Settings.ExchangeType` is an enum that shares its name
> with the static `RabbitMQ.Client.ExchangeType` class. In a file that imports both namespaces, disambiguate
> with an alias: `using ExchangeType = EasyRabbitFlow.Settings.ExchangeType;`

> Every published message always carries a `MessageId`. By default it is an auto-generated GUID; pass a deterministic key via the `messageId` parameter (single) or `messageIdSelector` (batch) when you need true idempotency from business data — see [Idempotency](publishing.md#idempotency).
