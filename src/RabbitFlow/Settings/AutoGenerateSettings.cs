using System.Collections.Generic;

namespace EasyRabbitFlow.Settings
{
    /// <summary>
    /// Class to generate settings for auto-generation of queues and exchanges for a consumer.
    /// </summary>
    /// <typeparam name="TConsumer">Type of the consumer.</typeparam>
    public class AutoGenerateSettings<TConsumer> where TConsumer : class
    {
        private bool? _generateExchange;

        /// <summary>
        /// Whether to declare an exchange and bind the queue to it.
        /// <para>
        /// When not set, an exchange is generated only if this registration asks for one by setting
        /// <see cref="ExchangeName"/> or <see cref="RoutingKey"/>. A consumer that sets neither gets just its queue
        /// (plus the dead-letter topology): messages published to the queue by name travel through the broker's
        /// default exchange and need no exchange of their own.
        /// </para>
        /// <para>
        /// Set it to <c>true</c> to generate the exchange with the default names (<c>{queue}-exchange</c>, bound with
        /// <c>{queue}-routing-key</c>), or to <c>false</c> to bind nothing even when a name is set.
        /// </para>
        /// </summary>
        /// <remarks>
        /// Changed in v8.5.0: earlier versions generated <c>{queue}-exchange</c> for every auto-generated consumer
        /// unless this was set to <c>false</c>.
        /// </remarks>
        public bool GenerateExchange
        {
            get => _generateExchange ?? (!string.IsNullOrWhiteSpace(ExchangeName) || !string.IsNullOrWhiteSpace(RoutingKey));
            set => _generateExchange = value;
        }

        /// <summary>
        /// Gets or sets a value indicating wether to generate and bind a deadletter queue. Default is true.
        /// </summary>
        public bool GenerateDeadletterQueue { get; set; } = true;

        /// <summary>
        /// Gets or sets the type of exchange to be generated. Default is <see cref="ExchangeType.Direct"/>.
        /// </summary>
        public ExchangeType ExchangeType { get; set; } = ExchangeType.Direct;

        /// <summary>
        /// Name of the exchange to generate and bind the queue to. Setting it asks for the exchange (see
        /// <see cref="GenerateExchange"/>). When an exchange is generated without a name, it is <c>{queue}-exchange</c>.
        /// </summary>
        public string? ExchangeName { get; set; }

        /// <summary>
        /// Routing key of the binding between the generated exchange and the queue. Setting it asks for the exchange
        /// (see <see cref="GenerateExchange"/>). When an exchange is generated without a routing key, it is
        /// <c>{queue}-routing-key</c>.
        /// </summary>
        public string? RoutingKey { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the exchange should be durable. Default is true.
        /// </summary>
        public bool DurableExchange { get; set; } = true;

        /// <summary>
        /// Should this queue will survive a broker restart? Default is true.
        /// </summary>
        public bool DurableQueue { get; set; } = true;

        /// <summary>
        /// Should this queue use be limited to its declaring connection? Such a queue will be deleted when its declaring connection closes. Default is false.
        /// </summary>
        public bool ExclusiveQueue { get; set; } = false;

        /// <summary>
        /// Should this queue be auto-deleted when its last consumer (if any) unsubscribes? Default is false.
        /// </summary>
        public bool AutoDeleteQueue { get; set; } = false;

        /// <summary>
        /// Gets or sets additional arguments for the queue or exchange. Default is null.
        /// </summary>
        public IDictionary<string, object?>? Args { get; set; } = null;

        /// <summary>
        /// Type of the auto-generated main queue, sent as the <c>x-queue-type</c> argument on declare.
        /// <para>
        /// Default is <c>null</c>: the argument is not sent and the <b>broker</b> decides the type from its
        /// <c>default_queue_type</c> (classic unless the cluster or vhost says otherwise). Set it explicitly on
        /// business queues so the type is part of the application's contract: a broker whose default changes to
        /// quorum can no longer silently change the queue type under the consumer, and a mismatch with an existing
        /// queue surfaces as the usual "already exists with different arguments" warning instead of going unnoticed.
        /// </para>
        /// <para>
        /// <see cref="QueueType.Quorum"/> requires <see cref="DurableQueue"/> = <c>true</c> and
        /// <see cref="ExclusiveQueue"/> = <c>false</c> (quorum queues are replicated and always durable); the
        /// consumer fails fast at registration otherwise. An existing queue is never converted: RabbitMQ fixes the
        /// type at creation, so a queue created with another type is adopted as-is with a warning. If
        /// <see cref="Args"/> also carries <c>x-queue-type</c>, both must agree.
        /// </para>
        /// </summary>
        public QueueType? QueueType { get; set; } = null;

        /// <summary>
        /// Type of the auto-generated dead-letter queue and of the reprocessor's parking queue, sent as
        /// <c>x-queue-type</c> when they are created. Default is <c>null</c>: same as <see cref="QueueType"/>
        /// (and, when that is <c>null</c> too, the broker's default). Lets a classic main queue keep a quorum DLQ,
        /// or the reverse.
        /// </summary>
        public QueueType? DeadLetterQueueType { get; set; } = null;

        /// <summary>
        /// When set, declares the auto-generated queue as a priority queue with the given maximum priority,
        /// emitting the <c>x-max-priority</c> queue argument. Required on classic queues for the broker to honor the
        /// <c>Priority</c> field set via <see cref="PublishOptions.Priority"/> — messages published with a
        /// priority to a classic queue without this argument are not prioritized. Quorum queues ignore this
        /// argument and use their broker version's built-in priority behavior.
        /// <para>
        /// RabbitMQ recommends a small value (1–10) since each priority level allocates internal resources.
        /// If <see cref="Args"/> already contains <c>x-max-priority</c>, that explicit entry wins and this
        /// property is ignored.
        /// </para>
        /// <para>
        /// Default is <c>null</c> (the queue is declared without <c>x-max-priority</c>).
        /// </para>
        /// </summary>
        public byte? MaxPriority { get; set; } = null;

        /// <summary>
        /// Extra queues that should be bound to the auto-generated dead-letter exchange in addition to
        /// the primary dead-letter queue. Every entry is declared at startup and bound to
        /// <c>{queueName}-deadletter-exchange</c> with routing key <c>{queueName}-deadletter-routing-key</c>,
        /// so each dead-lettered message is delivered as a copy to every queue in this list.
        /// <para>
        /// Useful for audit/observability copies, alerting consumers, or any side-channel processing
        /// that must not interfere with the primary dead-letter queue or the reprocessor. Requires
        /// <see cref="GenerateDeadletterQueue"/> to be <c>true</c>; otherwise the list is ignored
        /// and a warning is logged at startup.
        /// </para>
        /// </summary>
        public List<DeadLetterReplica> DeadLetterReplicas { get; set; } = new List<DeadLetterReplica>();
    }

    /// <summary>
    /// Declares an additional queue that should receive a copy of every message routed to the
    /// auto-generated dead-letter exchange of a consumer. Use it to replicate dead-lettered messages
    /// into audit, alerting, or side-channel processing consumers without affecting the primary
    /// dead-letter queue or the reprocessor.
    /// <para>
    /// The queue does <b>not</b> need to pre-exist: it is declared and bound automatically at consumer
    /// startup. The declare is idempotent — if a queue with the same name already exists with identical
    /// settings it is reused, but if it exists with different arguments the broker raises
    /// <c>PRECONDITION_FAILED</c>. To use specific arguments (TTL, max-length, queue type, ...), set
    /// <see cref="Arguments"/> from the start rather than declaring the queue separately.
    /// </para>
    /// </summary>
    public class DeadLetterReplica
    {
        /// <summary>
        /// Name of the queue to declare and bind to the dead-letter exchange. Must be non-empty.
        /// </summary>
        public string QueueName { get; set; } = string.Empty;

        /// <summary>
        /// Whether the queue survives broker restarts. Default is true.
        /// </summary>
        public bool Durable { get; set; } = true;

        /// <summary>
        /// Whether the queue is auto-deleted when its last consumer unsubscribes. Default is false.
        /// </summary>
        public bool AutoDelete { get; set; } = false;

        /// <summary>
        /// Optional queue arguments (e.g. <c>x-message-ttl</c>, <c>x-max-length</c>). Default is null.
        /// </summary>
        public IDictionary<string, object?>? Arguments { get; set; } = null;
    }

    /// <summary>
    /// RabbitMQ queue type, declared through the <c>x-queue-type</c> queue argument.
    /// </summary>
    public enum QueueType
    {
        /// <summary>
        /// Classic queue: single-node, supports exclusive and non-durable queues, priorities and TTLs.
        /// RabbitMQ 4.x rejects the per-queue <c>x-consumer-timeout</c> argument on classic queues (the library
        /// re-declares without it); from 4.3 the broker does not enforce consumer timeouts on classic queues at all.
        /// </summary>
        Classic,

        /// <summary>
        /// Quorum queue: replicated (Raft) and always durable; cannot be exclusive. Every message is written to
        /// disk regardless of its delivery mode. On RabbitMQ 4.x it enforces a delivery limit (20 by default, then
        /// dead-letter or drop) and, from 4.3, the consumer acknowledgement timeout — which cancels the consumer
        /// without closing the channel; the library re-subscribes automatically.
        /// </summary>
        Quorum
    }

    internal static class QueueTypeExtensions
    {
        // The literal values RabbitMQ expects in x-queue-type.
        internal static string ToArgument(this QueueType type)
            => type == QueueType.Quorum ? "quorum" : "classic";

        // The reverse mapping for a raw Args["x-queue-type"] value; null for anything the library does not model
        // (absent, "stream", unknown).
        internal static QueueType? FromArgument(object? raw)
        {
            var text = raw?.ToString();

            if (string.Equals(text, "quorum", System.StringComparison.OrdinalIgnoreCase))
            {
                return QueueType.Quorum;
            }

            if (string.Equals(text, "classic", System.StringComparison.OrdinalIgnoreCase))
            {
                return QueueType.Classic;
            }

            return null;
        }
    }

    /// <summary>
    /// RabbitMQ exchange type. Determines how the broker routes a published message to bound queues.
    /// </summary>
    public enum ExchangeType
    {
        /// <summary>
        /// Routes a message to every queue whose binding key is an exact match for the message's routing key.
        /// <para>
        /// Best for point-to-point delivery and simple work queues where producers know which logical destination
        /// to address (e.g. routing key <c>"orders.created"</c> reaches only queues bound with exactly that key).
        /// This is the default and the most common choice for command/event-per-queue topologies.
        /// </para>
        /// </summary>
        Direct,

        /// <summary>
        /// Broadcasts every message to all queues bound to the exchange, ignoring the routing key entirely.
        /// <para>
        /// Best for pub/sub fan-out: one publish reaches every subscriber. Typical use cases include
        /// notifications that need to land in multiple independent consumers (e.g. send the same
        /// "user-signed-up" event to email, analytics, and audit consumers, each with its own queue).
        /// </para>
        /// </summary>
        Fanout,

        /// <summary>
        /// Routes a message to queues whose binding key matches the message's routing key using a dotted
        /// pattern with <c>*</c> (exactly one word) and <c>#</c> (zero or more words) wildcards.
        /// <para>
        /// Best when subscribers want to filter by a hierarchical key — e.g. routing key
        /// <c>"orders.eu.created"</c> can reach a queue bound to <c>"orders.*.created"</c>
        /// (per-region) and another bound to <c>"orders.#"</c> (everything orders-related). Use it
        /// to express category/region/severity-style routing without forcing the publisher to know
        /// every subscriber.
        /// </para>
        /// </summary>
        Topic,

        /// <summary>
        /// Routes based on message <em>headers</em> instead of the routing key. Bindings declare a header set
        /// and an <c>x-match</c> argument (<c>all</c> = AND, <c>any</c> = OR) that the broker evaluates against
        /// the message's headers.
        /// <para>
        /// Best when routing depends on multiple, non-hierarchical attributes (e.g. <c>format=pdf</c> AND
        /// <c>tier=premium</c>) that don't fit naturally into a single dotted routing key. More expressive than
        /// Topic but slower, and bindings must be configured outside this library.
        /// </para>
        /// </summary>
        Headers
    }

}
