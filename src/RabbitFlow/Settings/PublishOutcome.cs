namespace EasyRabbitFlow.Settings
{
    /// <summary>
    /// What is known about a publish operation once it ends. It tells a caller that wants to retry
    /// (an application, an outbox) whether doing so can produce a duplicate.
    /// </summary>
    public enum PublishOutcome
    {
        /// <summary>
        /// The broker confirmed the publication (for a transactional batch: the transaction was committed).
        /// </summary>
        Confirmed,

        /// <summary>
        /// The broker could not route the message to any queue and returned it. Only reported when
        /// <c>PublishOptions.Mandatory</c> is <c>true</c>. The message is not in any queue.
        /// </summary>
        Returned,

        /// <summary>
        /// The broker refused the message (a negative acknowledgement), for example a full queue declared with
        /// <c>x-overflow = reject-publish</c>. The message is not in the queue that refused it — but when an
        /// exchange routes it to several queues, the broker refuses the publication if any one of them does, and the
        /// other queues still receive it. Publishing again is free of duplicates only when a single queue receives
        /// the message.
        /// </summary>
        Rejected,

        /// <summary>
        /// The operation failed before anything was handed to the broker — no connection or channel, a
        /// serialization error, an invalid message — or, for a transactional batch, before the transaction was
        /// committed. Nothing was delivered: publishing again cannot duplicate.
        /// </summary>
        NotSent,

        /// <summary>
        /// The message was handed to the broker but its fate was not learnt: the connection dropped, the wait for
        /// the confirmation was cancelled or timed out, or a commit did not complete. The broker may or may not
        /// have accepted it, so publishing again can duplicate; use a deterministic <c>MessageId</c> and deduplicate
        /// at the consumer.
        /// </summary>
        Unknown
    }
}
