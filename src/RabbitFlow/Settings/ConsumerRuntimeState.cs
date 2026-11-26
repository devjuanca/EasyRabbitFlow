using System;

namespace EasyRabbitFlow.Settings
{
    /// <summary>
    /// Immutable snapshot of the runtime state of one consumer registration, taken at the moment it was requested.
    /// </summary>
    public sealed class ConsumerRuntimeState
    {
        internal ConsumerRuntimeState(
            string queueName,
            Type consumerType,
            string consumerId,
            ConsumerStatus status,
            DateTime statusSinceUtc,
            int activeHandlers,
            int maxConcurrentHandlers,
            int recoveryCount,
            string? lastError,
            DateTime? lastErrorUtc)
        {
            QueueName = queueName;
            ConsumerType = consumerType;
            ConsumerId = consumerId;
            Status = status;
            StatusSinceUtc = statusSinceUtc;
            ActiveHandlers = activeHandlers;
            MaxConcurrentHandlers = maxConcurrentHandlers;
            RecoveryCount = recoveryCount;
            LastError = lastError;
            LastErrorUtc = lastErrorUtc;
        }

        /// <summary>
        /// Queue the consumer is registered for.
        /// </summary>
        public string QueueName { get; }

        /// <summary>
        /// Consumer class of the registration. Together with <see cref="QueueName"/> it identifies the registration.
        /// </summary>
        public Type ConsumerType { get; }

        /// <summary>
        /// Connection identifier of the consumer (<c>ConsumerSettings.ConsumerId</c>, or the queue name when not set).
        /// </summary>
        public string ConsumerId { get; }

        /// <summary>
        /// Current lifecycle state.
        /// </summary>
        public ConsumerStatus Status { get; }

        /// <summary>
        /// When the consumer entered <see cref="Status"/> (UTC).
        /// </summary>
        public DateTime StatusSinceUtc { get; }

        /// <summary>
        /// Deliveries being handled right now. A handler abandoned by the stuck-handler watchdog is no longer
        /// counted, even if its task is still running.
        /// </summary>
        public int ActiveHandlers { get; }

        /// <summary>
        /// Most handlers that can run at once: the registration's <c>PrefetchCount</c>.
        /// </summary>
        public int MaxConcurrentHandlers { get; }

        /// <summary>
        /// Times the consumer has rebuilt its connection, channel or subscription since the application started.
        /// </summary>
        public int RecoveryCount { get; }

        /// <summary>
        /// Last setup, connection or recovery error, or <c>null</c> when there has been none. Handler failures are
        /// not reported here: they are covered by the consume metrics and the dead-letter queue.
        /// </summary>
        public string? LastError { get; }

        /// <summary>
        /// When <see cref="LastError"/> happened (UTC).
        /// </summary>
        public DateTime? LastErrorUtc { get; }
    }
}
