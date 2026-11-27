using System;
using System.Collections.Generic;

namespace EasyRabbitFlow.Settings
{
    /// <summary>
    /// Represents the outcome of a single message publish operation to RabbitMQ.
    /// Single-message publishes always use publisher confirms (<see cref="ChannelMode.Confirm"/>).
    /// </summary>
    public sealed class PublishResult
    {
        /// <summary>
        /// Gets whether the broker confirmed the publication and, when Mandatory is enabled, did not return it.
        /// This does not indicate consumer processing; by default it does not require routing to a queue.
        /// </summary>
        public bool Success { get; }

        /// <summary>
        /// Gets what is known about the publication: confirmed, returned, rejected, never sent, or unknown.
        /// <see cref="Success"/> is <c>true</c> exactly when this is <see cref="PublishOutcome.Confirmed"/>.
        /// Read it before retrying a failed publish: <see cref="PublishOutcome.NotSent"/> and
        /// <see cref="PublishOutcome.Returned"/> rule out a duplicate; <see cref="PublishOutcome.Rejected"/> does so
        /// only when a single queue receives the message, because queues that did not refuse it keep their copy.
        /// </summary>
        public PublishOutcome Outcome { get; }

        /// <summary>
        /// Gets the identifier assigned to the published message. Always populated:
        /// either the value supplied by the caller via the <c>messageId</c> parameter (deterministic key for idempotency),
        /// or a unique GUID generated automatically when no value is supplied.
        /// </summary>
        public string MessageId { get; }

        /// <summary>
        /// Gets the destination exchange or queue name used for the publish operation.
        /// </summary>
        public string Destination { get; }

        /// <summary>
        /// Gets the routing key used for the publish operation.
        /// Empty when publishing directly to a queue.
        /// </summary>
        public string RoutingKey { get; }

        /// <summary>
        /// Gets the UTC timestamp when the publish operation was executed.
        /// </summary>
        public DateTime TimestampUtc { get; }

        /// <summary>
        /// Gets the exception that occurred during the publish operation, if any.
        /// <c>null</c> when <see cref="Success"/> is <c>true</c>.
        /// </summary>
        public Exception? Error { get; }

        private PublishResult(PublishOutcome outcome, string destination, string routingKey, string messageId, Exception? error)
        {
            Outcome = outcome;
            Success = outcome == PublishOutcome.Confirmed;
            Destination = destination;
            RoutingKey = routingKey;
            MessageId = messageId;
            TimestampUtc = DateTime.UtcNow;
            Error = error;
        }

        /// <summary>
        /// Creates the result of a publication the broker confirmed, as the publisher returns it. Meant for tests
        /// that replace <c>IRabbitFlowPublisher</c> with a fake and need a result to hand back.
        /// </summary>
        /// <param name="destination">The exchange or queue the message was published to.</param>
        /// <param name="routingKey">The routing key; empty when publishing straight to a queue.</param>
        /// <param name="messageId">The identifier of the message.</param>
        public static PublishResult Confirmed(string destination, string routingKey, string messageId)
        {
            if (destination is null) throw new ArgumentNullException(nameof(destination));
            if (routingKey is null) throw new ArgumentNullException(nameof(routingKey));
            if (messageId is null) throw new ArgumentNullException(nameof(messageId));

            return new PublishResult(PublishOutcome.Confirmed, destination, routingKey, messageId, null);
        }

        /// <summary>
        /// Creates the result of a publication that failed, as the publisher returns it. Meant for tests that
        /// replace <c>IRabbitFlowPublisher</c> with a fake: choose the <paramref name="outcome"/> the code under
        /// test has to react to (returned, rejected, not sent, unknown).
        /// </summary>
        /// <param name="destination">The exchange or queue the message was published to.</param>
        /// <param name="routingKey">The routing key; empty when publishing straight to a queue.</param>
        /// <param name="messageId">The identifier of the message.</param>
        /// <param name="error">The exception the result carries in <see cref="Error"/>.</param>
        /// <param name="outcome">Any outcome except <see cref="PublishOutcome.Confirmed"/>.</param>
        public static PublishResult Failed(string destination, string routingKey, string messageId, Exception error, PublishOutcome outcome)
        {
            if (destination is null) throw new ArgumentNullException(nameof(destination));
            if (routingKey is null) throw new ArgumentNullException(nameof(routingKey));
            if (messageId is null) throw new ArgumentNullException(nameof(messageId));
            if (error is null) throw new ArgumentNullException(nameof(error));

            if (outcome == PublishOutcome.Confirmed)
            {
                throw new ArgumentException("A failed result cannot have the outcome Confirmed; use PublishResult.Confirmed for a successful one.", nameof(outcome));
            }

            return new PublishResult(outcome, destination, routingKey, messageId, error);
        }

        // The internal factories keep their names and signatures: tests written before the public ones existed reach
        // them by name through reflection.
        internal static PublishResult Successful(string destination, string routingKey, string messageId)
            => new PublishResult(PublishOutcome.Confirmed, destination, routingKey, messageId, null);

        // Without a known outcome the conservative answer is Unknown: it never claims the message was not sent.
        internal static PublishResult Failed(string destination, string routingKey, string messageId, Exception error)
            => new PublishResult(PublishOutcome.Unknown, destination, routingKey, messageId, error);

        internal static PublishResult FailedWithOutcome(string destination, string routingKey, string messageId, Exception error, PublishOutcome outcome)
            => new PublishResult(outcome, destination, routingKey, messageId, error);
    }

    /// <summary>
    /// Represents the outcome of a batch publish operation to RabbitMQ.
    /// When <see cref="ChannelMode.Transactional"/> is used,
    /// messages are published within one AMQP transaction. A failed result can still include delivered messages,
    /// notably when mandatory returns are detected at commit or the commit outcome is unknown.
    /// </summary>
    public sealed class BatchPublishResult
    {
        /// <summary>
        /// Gets a value indicating whether all messages in the batch were published successfully.
        /// </summary>
        public bool Success { get; }

        /// <summary>
        /// Gets the destination exchange or queue name used for the batch publish operation.
        /// </summary>
        public string Destination { get; }

        /// <summary>
        /// Gets the routing key used for the batch publish operation.
        /// Empty when publishing directly to a queue.
        /// </summary>
        public string RoutingKey { get; }

        /// <summary>
        /// Gets the total number of messages included in the batch.
        /// </summary>
        public int MessageCount { get; }

        /// <summary>
        /// Gets what failed the batch, or <see cref="PublishOutcome.Confirmed"/> when every message was published.
        /// For a failed batch it describes the message or step that ended it; <see cref="ConfirmedMessageIds"/>
        /// lists what the broker had accepted by then. When several messages of a <c>Confirm</c> batch fail in
        /// different ways, the least certain one is reported: <see cref="PublishOutcome.Unknown"/> if the fate of
        /// any message was not learnt.
        /// <para>
        /// It is not a statement about every message of the batch: a <c>Confirm</c> batch that ends with
        /// <see cref="PublishOutcome.NotSent"/> can hold messages confirmed before the one that could not be sent.
        /// Publish again only what is missing from <see cref="ConfirmedMessageIds"/>.
        /// </para>
        /// </summary>
        public PublishOutcome Outcome { get; }

        /// <summary>
        /// Gets the identifiers of the messages that were handed to the broker, in input order, using the selector
        /// or generated GUIDs. It stops at the message that ended the batch. This list is not a delivery receipt:
        /// see <see cref="ConfirmedMessageIds"/>.
        /// </summary>
        public IReadOnlyList<string> MessageIds { get; }

        /// <summary>
        /// Gets the identifiers of the messages the broker accepted, in input order. In <c>Confirm</c> mode these
        /// are the individually confirmed messages, also when the batch failed. In <c>Transactional</c> mode it is
        /// every message once the transaction is committed and no message was returned, and empty otherwise.
        /// </summary>
        public IReadOnlyList<string> ConfirmedMessageIds { get; }

        /// <summary>
        /// Gets the UTC timestamp when the batch publish operation was executed.
        /// </summary>
        public DateTime TimestampUtc { get; }

        /// <summary>
        /// Gets the <see cref="Settings.ChannelMode"/> used for the batch publish operation.
        /// </summary>
        public ChannelMode ChannelMode { get; }

        /// <summary>
        /// Gets the exception that caused the batch to fail, if any.
        /// When <see cref="ChannelMode.Transactional"/>, failures before commit attempt rollback.
        /// Returns detected at commit cannot undo routed messages. A failed or cancelled commit can have
        /// an unknown outcome; do not assume that no messages were delivered.
        /// <c>null</c> when <see cref="Success"/> is <c>true</c>.
        /// </summary>
        public Exception? Error { get; }

        private BatchPublishResult(PublishOutcome outcome, string destination, string routingKey, ChannelMode channelMode, int messageCount, IReadOnlyList<string> messageIds, IReadOnlyList<string> confirmedMessageIds, Exception? error)
        {
            Outcome = outcome;
            Success = outcome == PublishOutcome.Confirmed;
            Destination = destination;
            RoutingKey = routingKey;
            ChannelMode = channelMode;
            MessageCount = messageCount;
            MessageIds = messageIds;
            ConfirmedMessageIds = confirmedMessageIds;
            TimestampUtc = DateTime.UtcNow;
            Error = error;
        }

        /// <summary>
        /// Creates the result of a batch that was published completely, as the publisher returns it. Meant for
        /// tests that replace <c>IRabbitFlowPublisher</c> with a fake.
        /// </summary>
        /// <param name="destination">The exchange or queue the batch was published to.</param>
        /// <param name="routingKey">The routing key; empty when publishing straight to a queue.</param>
        /// <param name="channelMode">The mode the batch was published in.</param>
        /// <param name="messageIds">The identifiers of the messages, in input order. They are also the confirmed ones.</param>
        public static BatchPublishResult Confirmed(string destination, string routingKey, ChannelMode channelMode, IReadOnlyList<string> messageIds)
        {
            if (destination is null) throw new ArgumentNullException(nameof(destination));
            if (routingKey is null) throw new ArgumentNullException(nameof(routingKey));
            if (messageIds is null) throw new ArgumentNullException(nameof(messageIds));

            return new BatchPublishResult(PublishOutcome.Confirmed, destination, routingKey, channelMode, messageIds.Count, messageIds, messageIds, null);
        }

        /// <summary>
        /// Creates the result of a batch that failed, as the publisher returns it. Meant for tests that replace
        /// <c>IRabbitFlowPublisher</c> with a fake.
        /// </summary>
        /// <param name="destination">The exchange or queue the batch was published to.</param>
        /// <param name="routingKey">The routing key; empty when publishing straight to a queue.</param>
        /// <param name="channelMode">The mode the batch was published in.</param>
        /// <param name="messageCount">The number of messages the batch had.</param>
        /// <param name="error">The exception the result carries in <see cref="Error"/>.</param>
        /// <param name="outcome">Any outcome except <see cref="PublishOutcome.Confirmed"/>.</param>
        /// <param name="messageIds">The identifiers of the messages handed to the broker; none when omitted.</param>
        /// <param name="confirmedMessageIds">The identifiers of the messages the broker accepted; none when omitted.</param>
        public static BatchPublishResult Failed(string destination, string routingKey, ChannelMode channelMode, int messageCount, Exception error, PublishOutcome outcome, IReadOnlyList<string>? messageIds = null, IReadOnlyList<string>? confirmedMessageIds = null)
        {
            if (destination is null) throw new ArgumentNullException(nameof(destination));
            if (routingKey is null) throw new ArgumentNullException(nameof(routingKey));
            if (error is null) throw new ArgumentNullException(nameof(error));

            if (outcome == PublishOutcome.Confirmed)
            {
                throw new ArgumentException("A failed result cannot have the outcome Confirmed; use BatchPublishResult.Confirmed for a successful one.", nameof(outcome));
            }

            return new BatchPublishResult(outcome, destination, routingKey, channelMode, messageCount,
                messageIds ?? Array.Empty<string>(), confirmedMessageIds ?? Array.Empty<string>(), error);
        }

        // The internal factories keep their names and signatures: tests written before the public ones existed reach
        // them by name through reflection.
        internal static BatchPublishResult Successful(string destination, string routingKey, ChannelMode channelMode, int messageCount, IReadOnlyList<string> messageIds)
            => new BatchPublishResult(PublishOutcome.Confirmed, destination, routingKey, channelMode, messageCount, messageIds, messageIds, null);

        // Without a known outcome the conservative answer is Unknown, with nothing reported as confirmed.
        internal static BatchPublishResult Failed(string destination, string routingKey, ChannelMode channelMode, int messageCount, IReadOnlyList<string> messageIds, Exception error)
            => new BatchPublishResult(PublishOutcome.Unknown, destination, routingKey, channelMode, messageCount, messageIds, Array.Empty<string>(), error);

        internal static BatchPublishResult FailedWithOutcome(string destination, string routingKey, ChannelMode channelMode, int messageCount, IReadOnlyList<string> messageIds, IReadOnlyList<string> confirmedMessageIds, Exception error, PublishOutcome outcome)
            => new BatchPublishResult(outcome, destination, routingKey, channelMode, messageCount, messageIds, confirmedMessageIds, error);
    }
}
