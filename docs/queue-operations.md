# Queue Operations

## Queue State Inspection

Use `IRabbitFlowState` to query queue metadata at runtime. For health checks and dashboards, prefer `GetQueueStateAsync` — it returns everything in a **single broker round trip** (each individual method opens its own connection):

```csharp
public class HealthCheckService
{
    private readonly IRabbitFlowState _state;

    public HealthCheckService(IRabbitFlowState state)
    {
        _state = state;
    }

    public async Task<QueueState> GetQueueHealthAsync(string queueName)
    {
        // One connection, one round trip: Exists, MessageCount, ConsumerCount, IsEmpty, HasConsumers
        return await _state.GetQueueStateAsync(queueName);
    }

    public async Task<IReadOnlyList<QueueState>> GetAllQueuesHealthAsync(string[] queueNames)
    {
        // One shared connection for the whole batch
        return await _state.GetQueuesStateAsync(queueNames);
    }
}
```

`GetQueueStateAsync` does **not throw** when the queue is missing — it reports `Exists = false` with zero counts, which is what a health endpoint usually wants. The granular methods remain available and still throw on missing queues:

| Method | Returns | Description |
|--------|---------|-------------|
| `GetQueueStateAsync(queueName)` | `Task<QueueState>` | Full snapshot in one round trip: `QueueName`, `Exists`, `MessageCount`, `ConsumerCount`, `IsEmpty`, `HasConsumers` |
| `GetQueuesStateAsync(queueNames)` | `Task<IReadOnlyList<QueueState>>` | Snapshots for several queues over a single connection, in input order |
| `IsEmptyQueueAsync(queueName)` | `Task<bool>` | Is the queue empty? |
| `GetQueueLengthAsync(queueName)` | `Task<uint>` | Number of ready messages; excludes unacknowledged deliveries |
| `GetConsumersCountAsync(queueName)` | `Task<uint>` | Number of active consumers |
| `HasConsumersAsync(queueName)` | `Task<bool>` | Does the queue have any consumers? |

All methods also accept an optional `CancellationToken` as their last parameter.

> **Exclusive queues cannot be inspected.** RabbitMQ only lets the connection that declared an exclusive queue
> access it, even passively, and every `IRabbitFlowState` call opens its own connection. Inspecting an exclusive
> queue owned by another connection fails with `405 RESOURCE_LOCKED`, which is thrown as an
> `OperationInterruptedException` by every method, `GetQueueStateAsync` included (only a missing queue is reported as
> `Exists = false`). The queues created by `IRabbitFlowTemporary` are exclusive: to monitor a temporary run, use
> [`RunTemporaryOptions.OnProgress`](temporary-processing.md#progress-reporting-onprogress) instead.

> **Queue types and broker versions.** Every method here works the same for classic and quorum queues on RabbitMQ
> 3.13 and 4.x: they use a passive `queue.declare`, which never compares arguments and reports `MessageCount`
> (ready messages) and `ConsumerCount` for both types. One change to know about on **RabbitMQ 4.3+**: passive
> declarations are now subject to the user's **`configure` permission** on the queue name (release notes 4.3.0),
> so a RabbitMQ user that only has `read`/`write` rights will get `403 ACCESS_REFUSED` from `IRabbitFlowState`, the
> health check and `IRabbitFlowPurger` where 3.x and 4.0–4.2 answered. Grant `configure` on the inspected queues
> (most applications use `.*` and are unaffected).

---

## Queue Purging

Use `IRabbitFlowPurger` to remove ready messages from queues. Messages already delivered and awaiting acknowledgement are not purged:

```csharp
// Purge a single queue
await purger.PurgeMessagesAsync("orders-queue");

// Purge multiple queues at once
await purger.PurgeMessagesAsync(new[] { "orders-queue", "emails-queue", "notifications-queue" });
```

Purging a queue that does not exist fails — broker errors are wrapped in an `InvalidOperationException` with the
original error as its inner exception. The single-queue overload names the queue in the message; the multi-queue
overload reports "Failed to purge one or more queues." A blank queue name throws `ArgumentException`. The multi-queue
overload deduplicates names and skips empty entries before purging.
