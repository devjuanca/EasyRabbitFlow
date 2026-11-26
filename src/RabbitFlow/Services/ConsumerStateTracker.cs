using EasyRabbitFlow.Settings;
using System;

namespace EasyRabbitFlow.Services
{
    /// <summary>
    /// Holds the lifecycle state of one consumer. It is written only on lifecycle events (start, recovery, stop),
    /// never per message, and read when a snapshot is requested.
    /// </summary>
    internal sealed class ConsumerStateTracker
    {
        private readonly object _sync = new object();

        private ConsumerStatus _status;

        private DateTime _statusSinceUtc;

        private int _recoveryCount;

        private string? _lastError;

        private DateTime? _lastErrorUtc;

        public ConsumerStateTracker(ConsumerStatus initialStatus)
        {
            _status = initialStatus;

            _statusSinceUtc = DateTime.UtcNow;
        }

        public ConsumerStatus Status
        {
            get
            {
                lock (_sync)
                {
                    return _status;
                }
            }
        }

        /// <summary>
        /// Moves to <paramref name="status"/>. Shutdown is one-way: once the consumer is stopping, only
        /// <see cref="ConsumerStatus.Stopped"/> is accepted, so a recovery or shutdown event that arrives late
        /// cannot report a closed consumer as running again.
        /// </summary>
        public bool Set(ConsumerStatus status)
        {
            lock (_sync)
            {
                return SetLocked(status);
            }
        }

        /// <summary>
        /// Moves to <paramref name="to"/> only from <paramref name="from"/>.
        /// </summary>
        public bool TrySet(ConsumerStatus from, ConsumerStatus to)
        {
            lock (_sync)
            {
                return _status == from && SetLocked(to);
            }
        }

        public void RecordError(Exception exception)
            => RecordError($"{exception.GetType().Name}: {exception.Message}");

        public void RecordError(string error)
        {
            lock (_sync)
            {
                _lastError = error;

                _lastErrorUtc = DateTime.UtcNow;
            }
        }

        /// <summary>
        /// A recovery pass rebuilt the subscription: counts it and reports the consumer as running.
        /// </summary>
        public void RecoverySucceeded()
        {
            lock (_sync)
            {
                if (SetLocked(ConsumerStatus.Running))
                {
                    _recoveryCount++;
                }
            }
        }

        public ConsumerRuntimeState Snapshot(string queueName, Type consumerType, string consumerId, int activeHandlers, int maxConcurrentHandlers)
        {
            lock (_sync)
            {
                return new ConsumerRuntimeState(
                    queueName, consumerType, consumerId, _status, _statusSinceUtc,
                    activeHandlers, maxConcurrentHandlers, _recoveryCount, _lastError, _lastErrorUtc);
            }
        }

        private bool SetLocked(ConsumerStatus status)
        {
            if (_status == status)
            {
                return false;
            }

            if (_status == ConsumerStatus.Stopped || _status == ConsumerStatus.Disabled)
            {
                return false;
            }

            if (_status == ConsumerStatus.Stopping && status != ConsumerStatus.Stopped)
            {
                return false;
            }

            _status = status;

            _statusSinceUtc = DateTime.UtcNow;

            return true;
        }
    }
}
