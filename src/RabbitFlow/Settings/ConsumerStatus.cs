namespace EasyRabbitFlow.Settings
{
    /// <summary>
    /// Lifecycle state of a registered consumer, as reported by <c>IRabbitFlowConsumerMonitor</c>.
    /// </summary>
    public enum ConsumerStatus
    {
        /// <summary>
        /// The registration is not started: <c>Enable</c> is <c>false</c> or the queue name is empty.
        /// </summary>
        Disabled,

        /// <summary>
        /// The consumer is opening its connection and channel, declaring its topology and subscribing to the queue
        /// for the first time.
        /// </summary>
        Starting,

        /// <summary>
        /// The consumer is subscribed to its queue.
        /// </summary>
        Running,

        /// <summary>
        /// The consumer lost its connection, channel or subscription (or failed its initial setup) and is rebuilding
        /// them in the background. It processes nothing until it is back to <see cref="Running"/>.
        /// </summary>
        Recovering,

        /// <summary>
        /// The consumer is down and nothing will bring it back until the application restarts: it failed with
        /// <c>HostSettings.AutomaticRecoveryEnabled</c> set to <c>false</c>.
        /// </summary>
        Faulted,

        /// <summary>
        /// The host is shutting down: the consumer takes no new deliveries and waits for its running handlers.
        /// </summary>
        Stopping,

        /// <summary>
        /// The consumer has closed its channel and connection.
        /// </summary>
        Stopped
    }
}
