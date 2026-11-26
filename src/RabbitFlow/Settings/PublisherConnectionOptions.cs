namespace EasyRabbitFlow.Settings
{
    /// <summary>
    /// Represents options for configuring the behavior of the RabbitFlow publisher service.
    /// This class provides configuration for how the publisher manages its connection to RabbitMQ.
    /// </summary>
    public class PublisherConnectionOptions
    {
        /// <summary>
        /// When <c>true</c>, the publisher closes its connection after every publish and opens a new one for the next.
        /// Default is <c>false</c>: one long-lived connection, re-created automatically if it drops.
        /// </summary>
        /// <remarks>
        /// Deprecated; leave it at <c>false</c>. The publisher has a single connection, so with this option a publish
        /// that finishes closes the connection other publishes are still using: it is only safe when publishes never
        /// overlap. Every publish also pays for a full connection handshake, and no channel is pooled. Still
        /// functional; scheduled for removal in the next major version.
        /// </remarks>
        [System.Obsolete("Closing the connection after every publish is not safe when publishes overlap and gives up connection and channel reuse. Leave it at false: the long-lived publisher connection is re-created automatically if it drops. It will be removed in the next major version.")]
        public bool DisposePublisherConnection { get; set; } = false;

        /// <summary>
        /// Label appended to the publisher connection name as <c>"Publisher_{PublisherId}"</c> in the RabbitMQ
        /// management UI and broker logs. Purely cosmetic — it does not affect routing, identity, or connection pooling.
        /// Default is empty (connection name is <c>"Publisher_"</c>).
        /// </summary>
        public string PublisherId { get; set; } = "";

        /// <summary>
        /// Maximum number of confirm-channels kept open for reuse by single-message publishes and <c>Confirm</c>
        /// batches. The pool serves that many concurrent publishes without opening a new channel; publishes beyond it
        /// create a channel on demand and dispose it on return, so this is a reuse cap, not a concurrency limit.
        /// Size it to the expected number of concurrent single-message publishes and <c>Confirm</c> batches: each
        /// pooled channel handles one of them at a time, and a publish+confirm round-trip typically takes
        /// single-digit milliseconds. Values below 1 are treated as 1. Ignored when the deprecated
        /// <c>DisposePublisherConnection</c> is <c>true</c> (channels cannot outlive the per-publish connection, so
        /// nothing is pooled).
        /// Default is 8, which saturates moderate concurrency (≤16 concurrent publishes). For sustained
        /// high-concurrency fan-outs of single-message publishes, raise it toward the expected concurrency
        /// (around 32 is a good ceiling: all channels share one connection, so far larger pools add contention
        /// instead of throughput). A <c>Transactional</c> batch never uses the pool: it opens its own channel.
        /// The pool grows on demand up to the cap, so a higher value costs nothing until bursts actually occur.
        /// </summary>
        public int MaxPooledChannels { get; set; } = 8;
    }

    /// <summary>
    /// Specifies the mode in which the RabbitMQ channel operates for batch message publishing.
    /// </summary>
    public enum ChannelMode
    {
        /// <summary>
        /// Publish the batch within one AMQP transaction. Failures before commit attempt rollback.
        /// Mandatory returns detected at commit cannot undo routed messages; a failed commit may have
        /// an unknown outcome. This is not an unconditional all-or-nothing delivery guarantee.
        /// </summary>
        Transactional,

        /// <summary>
        /// Each message in the batch is individually confirmed by the broker.
        /// A failure mid-batch does not roll back previously confirmed messages.
        /// </summary>
        Confirm
    }
}
