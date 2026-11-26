using System;

namespace EasyRabbitFlow.Settings
{
    // Derives the broker-side delivery acknowledgement timeout (queue argument 'x-consumer-timeout') from the
    // consumer's handler timeout. The delivery stays unacknowledged while the handler runs, for the watchdog grace
    // it gets after its token is cancelled, and while a failure is dead-lettered: the broker window covers all three.
    internal static class ConsumerTimeoutRules
    {
        // RabbitMQ rejects consumer timeouts below one minute.
        internal const long MinimumServerTimeoutMs = 60_000;

        // Extra window matching the stuck-handler abandon grace the watchdog allows after the handler timeout.
        internal const long ServerTimeoutGraceMs = 30_000;

        // Fixed margin after the handler for dead-lettering the delivery: publishing the envelope, its
        // confirm, a possible re-declare of the dead-letter topology and the ack, all broker round trips.
        internal const long DeadLetterMarginMs = 10_000;

        /// <summary>
        /// Milliseconds to declare as <c>x-consumer-timeout</c>, or <c>null</c> when the handler has no timeout
        /// (<paramref name="handlerTimeout"/> non-positive, e.g. <see cref="System.Threading.Timeout.InfiniteTimeSpan"/>):
        /// a handler allowed to run indefinitely must not be cut off by a finite broker timeout.
        /// </summary>
        internal static long? ServerTimeoutMs(TimeSpan handlerTimeout)
        {
            if (handlerTimeout <= TimeSpan.Zero)
            {
                return null;
            }

            // Computed in floating point so absurd inputs saturate instead of wrapping around to a negative value.
            var computed = handlerTimeout.TotalMilliseconds + ServerTimeoutGraceMs + DeadLetterMarginMs;

            if (computed >= long.MaxValue)
            {
                return long.MaxValue;
            }

            return Math.Max(MinimumServerTimeoutMs, (long)computed);
        }
    }
}
