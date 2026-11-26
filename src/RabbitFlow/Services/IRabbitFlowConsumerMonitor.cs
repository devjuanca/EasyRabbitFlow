using EasyRabbitFlow.Settings;
using System;
using System.Collections.Generic;

namespace EasyRabbitFlow.Services
{
    /// <summary>
    /// Read-only view of the consumers this application registered: whether each one is subscribed, recovering or
    /// down, and how many handlers it is running. Intended for health checks, diagnostics endpoints and dashboards.
    /// </summary>
    public interface IRabbitFlowConsumerMonitor
    {
        /// <summary>
        /// Returns one immutable snapshot per consumer registration, in registration order, including disabled ones.
        /// The list is empty until the consumer host has started (and in applications that only publish).
        /// Reading it does not touch the broker and does not block message handling.
        /// </summary>
        IReadOnlyList<ConsumerRuntimeState> GetConsumers();
    }

    internal sealed class RabbitFlowConsumerMonitor : IRabbitFlowConsumerMonitor, IDisposable
    {
        private readonly object _sync = new object();

        // Replaced as a whole on every registration, so readers enumerate a stable array without taking the lock.
        private Func<ConsumerRuntimeState>[] _sources = Array.Empty<Func<ConsumerRuntimeState>>();

        public void Register(Func<ConsumerRuntimeState> source)
        {
            lock (_sync)
            {
                var updated = new Func<ConsumerRuntimeState>[_sources.Length + 1];

                Array.Copy(_sources, updated, _sources.Length);

                updated[_sources.Length] = source;

                _sources = updated;
            }

            RabbitFlowDiagnostics.RegisterMonitor(this);
        }

        public IReadOnlyList<ConsumerRuntimeState> GetConsumers()
        {
            var sources = _sources;

            var states = new ConsumerRuntimeState[sources.Length];

            for (var i = 0; i < sources.Length; i++)
            {
                states[i] = sources[i]();
            }

            return states;
        }

        // Stops reporting the consumers through the metric gauges; the snapshots stay readable.
        public void StopReportingMetrics() => RabbitFlowDiagnostics.UnregisterMonitor(this);

        public void Dispose() => RabbitFlowDiagnostics.UnregisterMonitor(this);
    }
}
