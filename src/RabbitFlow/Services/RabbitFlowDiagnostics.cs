using EasyRabbitFlow.Settings;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text;

namespace EasyRabbitFlow.Services
{
    /// <summary>
    /// Observability entry point for EasyRabbitFlow.
    /// Register <see cref="ActivitySourceName"/> with your tracing provider (e.g. OpenTelemetry's <c>AddSource</c>)
    /// to collect publish and process spans, and <see cref="MeterName"/> with your metrics provider
    /// (e.g. <c>AddMeter</c>) to collect message counters and processing-duration histograms.
    /// Trace context is propagated through the standard W3C <c>traceparent</c> / <c>tracestate</c>
    /// AMQP headers, so traces continue across services even when only one side uses EasyRabbitFlow.
    /// </summary>
    public static class RabbitFlowDiagnostics
    {
        /// <summary>
        /// Name of the <see cref="ActivitySource"/> used by EasyRabbitFlow.
        /// </summary>
        public const string ActivitySourceName = "EasyRabbitFlow";

        /// <summary>
        /// Name of the <see cref="Meter"/> used by EasyRabbitFlow.
        /// </summary>
        public const string MeterName = "EasyRabbitFlow";

        internal const string TraceParentHeader = "traceparent";

        internal const string TraceStateHeader = "tracestate";

        private static readonly string AssemblyVersion = typeof(RabbitFlowDiagnostics).Assembly.GetName().Version?.ToString() ?? "0.0.0";

        internal static readonly ActivitySource Source = new ActivitySource(ActivitySourceName, AssemblyVersion);

        internal static readonly Meter Meter = new Meter(MeterName, AssemblyVersion);

        internal static readonly Counter<long> PublishedMessages = Meter.CreateCounter<long>(
            "easyrabbitflow.messages.published", "{message}", "Messages successfully published to the broker.");

        internal static readonly Counter<long> PublishFailures = Meter.CreateCounter<long>(
            "easyrabbitflow.messages.publish_failures", "{message}", "Publish operations that failed.");

        internal static readonly Counter<long> ConsumedMessages = Meter.CreateCounter<long>(
            "easyrabbitflow.messages.consumed", "{message}", "Messages that reached a terminal consume state (tag 'outcome' = success | failure).");

        internal static readonly Counter<long> RetriedMessages = Meter.CreateCounter<long>(
            "easyrabbitflow.messages.retried", "{message}", "In-process retry attempts triggered by transient failures or per-attempt timeouts.");

        internal static readonly Counter<long> DeadLetteredMessages = Meter.CreateCounter<long>(
            "easyrabbitflow.messages.dead_lettered", "{message}", "Messages routed to a dead-letter queue after exhausting attempts.");

        internal static readonly Counter<long> ReprocessedMessages = Meter.CreateCounter<long>(
            "easyrabbitflow.messages.reprocessed", "{message}", "Messages re-enqueued from the dead-letter queue back to the main queue.");

        internal static readonly Counter<long> ParkedMessages = Meter.CreateCounter<long>(
            "easyrabbitflow.messages.parked", "{message}", "Messages moved to the parking queue (tag 'reason' = exhausted | permanent | malformed).");

        internal static readonly Counter<long> DiscardedMessages = Meter.CreateCounter<long>(
            "easyrabbitflow.messages.discarded", "{message}", "Messages permanently dropped by the reprocessor instead of being parked (tag 'reason' = exhausted | permanent).");

        internal static readonly Counter<long> PoisonedMessages = Meter.CreateCounter<long>(
            "easyrabbitflow.messages.poisoned", "{message}", "Deliveries dead-lettered without invoking the handler because the broker had already returned them MaxBrokerDeliveries times (x-delivery-count).");

        internal static readonly Counter<long> ConsumerCancellations = Meter.CreateCounter<long>(
            "easyrabbitflow.consumer.cancellations", "{cancellation}", "Broker-initiated consumer cancellations (basic.cancel with the channel still open) that triggered a re-subscribe.");

        internal static readonly Histogram<double> ConsumeDuration = Meter.CreateHistogram<double>(
            "easyrabbitflow.consumer.message.duration", "s", "End-to-end processing time per delivered message, including in-process retries.");

        internal static readonly Counter<long> TemporaryProcessedMessages = Meter.CreateCounter<long>(
            "easyrabbitflow.temporary.messages.processed", "{message}", "Messages of temporary runs that reached a final state (tag 'outcome' = success | failure).");

        // Observable instruments: read from the consumer monitors only when a metrics collector asks, so they add
        // nothing to message handling.
        internal static readonly ObservableGauge<int> ConsumerActiveHandlers = Meter.CreateObservableGauge(
            "easyrabbitflow.consumer.active_handlers", ObserveActiveHandlers, "{handler}", "Deliveries being handled right now, per consumer registration.");

        internal static readonly ObservableGauge<int> ConsumerStatusGauge = Meter.CreateObservableGauge(
            "easyrabbitflow.consumer.status", ObserveConsumerStatus, "{consumer}", "Always 1; the 'status' tag carries the consumer's current lifecycle state (running, recovering, faulted, ...).");

        private static readonly object MonitorsSync = new object();

        private static RabbitFlowConsumerMonitor[] _monitors = Array.Empty<RabbitFlowConsumerMonitor>();

        internal static void RegisterMonitor(RabbitFlowConsumerMonitor monitor)
        {
            lock (MonitorsSync)
            {
                if (Array.IndexOf(_monitors, monitor) >= 0)
                {
                    return;
                }

                var updated = new RabbitFlowConsumerMonitor[_monitors.Length + 1];

                Array.Copy(_monitors, updated, _monitors.Length);

                updated[_monitors.Length] = monitor;

                _monitors = updated;
            }
        }

        internal static void UnregisterMonitor(RabbitFlowConsumerMonitor monitor)
        {
            lock (MonitorsSync)
            {
                var index = Array.IndexOf(_monitors, monitor);

                if (index < 0)
                {
                    return;
                }

                var updated = new RabbitFlowConsumerMonitor[_monitors.Length - 1];

                Array.Copy(_monitors, 0, updated, 0, index);

                Array.Copy(_monitors, index + 1, updated, index, _monitors.Length - index - 1);

                _monitors = updated;
            }
        }

        private static IEnumerable<Measurement<int>> ObserveActiveHandlers()
        {
            foreach (var monitor in _monitors)
            {
                foreach (var consumer in monitor.GetConsumers())
                {
                    if (consumer.Status == ConsumerStatus.Disabled)
                    {
                        continue;
                    }

                    yield return new Measurement<int>(
                        consumer.ActiveHandlers,
                        new KeyValuePair<string, object?>("queue", consumer.QueueName),
                        new KeyValuePair<string, object?>("consumer", consumer.ConsumerType.Name));
                }
            }
        }

        private static IEnumerable<Measurement<int>> ObserveConsumerStatus()
        {
            foreach (var monitor in _monitors)
            {
                foreach (var consumer in monitor.GetConsumers())
                {
                    yield return new Measurement<int>(
                        1,
                        new KeyValuePair<string, object?>("queue", consumer.QueueName),
                        new KeyValuePair<string, object?>("consumer", consumer.ConsumerType.Name),
                        new KeyValuePair<string, object?>("status", consumer.Status.ToString().ToLowerInvariant()));
                }
            }
        }

        /// <summary>
        /// True when there is an ambient W3C activity whose context should be propagated,
        /// regardless of whether a listener is attached to this source.
        /// </summary>
        internal static bool HasCurrentW3CContext => Activity.Current?.IdFormat == ActivityIdFormat.W3C && Activity.Current.Id != null;

        internal static Activity? StartPublish(string destination, string routingKey, string? messageId, string? correlationId, int? batchCount = null)
        {
            var activity = Source.StartActivity($"{destination} publish", ActivityKind.Producer);

            if (activity != null)
            {
                activity.SetTag("messaging.system", "rabbitmq");
                // Both the legacy attribute and the current OpenTelemetry messaging convention names.
                activity.SetTag("messaging.operation", "publish");
                activity.SetTag("messaging.operation.type", "send");
                activity.SetTag("messaging.operation.name", "publish");
                activity.SetTag("messaging.destination.name", destination);

                if (!string.IsNullOrEmpty(routingKey))
                {
                    activity.SetTag("messaging.rabbitmq.destination.routing_key", routingKey);
                }

                if (messageId != null)
                {
                    activity.SetTag("messaging.message.id", messageId);
                }

                if (correlationId != null)
                {
                    activity.SetTag("messaging.message.conversation_id", correlationId);
                }

                if (batchCount.HasValue)
                {
                    activity.SetTag("messaging.batch.message_count", batchCount.Value);
                }
            }

            return activity;
        }

        internal static Activity? StartProcess(string queueName, IDictionary<string, object?>? headers, string? messageId, string? correlationId, bool redelivered, ulong deliveryTag, int? deliveryCount)
        {
            var parentContext = ExtractContext(headers);

            var activity = Source.StartActivity($"{queueName} process", ActivityKind.Consumer, parentContext);

            if (activity != null)
            {
                activity.SetTag("messaging.system", "rabbitmq");
                activity.SetTag("messaging.operation", "process");
                activity.SetTag("messaging.operation.type", "process");
                activity.SetTag("messaging.operation.name", "process");
                activity.SetTag("messaging.destination.name", queueName);
                activity.SetTag("messaging.rabbitmq.message.delivery_tag", deliveryTag);

                if (messageId != null)
                {
                    activity.SetTag("messaging.message.id", messageId);
                }

                if (correlationId != null)
                {
                    activity.SetTag("messaging.message.conversation_id", correlationId);
                }

                if (redelivered)
                {
                    activity.SetTag("messaging.rabbitmq.message.redelivered", true);
                }

                if (deliveryCount.HasValue)
                {
                    activity.SetTag("messaging.rabbitmq.message.delivery_count", deliveryCount.Value);
                }
            }

            return activity;
        }

        /// <summary>
        /// Starts the consumer span of one message of a temporary run. <paramref name="destination"/> is the
        /// stable name (no per-run suffix) used for the span name and <c>messaging.destination.name</c>, so
        /// neither is high-cardinality; the real queue name travels as a plain attribute.
        /// With a default <paramref name="parentContext"/> the span is parented to <see cref="Activity.Current"/>,
        /// so a caller that wants a new root must clear it first.
        /// </summary>
        internal static Activity? StartTemporaryProcess(string destination, string queueName, string? correlationId, ulong deliveryTag, ActivityContext parentContext, ActivityLink[]? links)
        {
            var activity = Source.StartActivity($"{destination} process", ActivityKind.Consumer, parentContext, tags: null, links: links);

            if (activity != null)
            {
                activity.SetTag("messaging.system", "rabbitmq");
                activity.SetTag("messaging.operation", "process");
                activity.SetTag("messaging.operation.type", "process");
                activity.SetTag("messaging.operation.name", "process");
                activity.SetTag("messaging.destination.name", destination);
                activity.SetTag("messaging.destination.temporary", true);
                activity.SetTag("easyrabbitflow.temporary.queue", queueName);
                activity.SetTag("messaging.rabbitmq.message.delivery_tag", deliveryTag);

                if (correlationId != null)
                {
                    activity.SetTag("messaging.message.conversation_id", correlationId);
                }
            }

            return activity;
        }

        /// <summary>
        /// Marks the activity as failed the way tracing backends expect: error status, the <c>error.type</c>
        /// attribute and an <c>exception</c> event carrying type, message and stack trace. Uses
        /// <see cref="ActivityEvent"/> rather than newer helpers so it behaves identically on netstandard2.1 and net8.0.
        /// </summary>
        internal static void RecordFailure(Activity? activity, Exception exception)
        {
            if (activity == null)
            {
                return;
            }

            var type = exception.GetType().FullName ?? exception.GetType().Name;

            activity.SetStatus(ActivityStatusCode.Error, exception.Message);

            activity.SetTag("error.type", type);

            activity.AddEvent(new ActivityEvent("exception", tags: new ActivityTagsCollection
            {
                ["exception.type"] = type,
                ["exception.message"] = exception.Message,
                ["exception.stacktrace"] = exception.ToString()
            }));
        }

        /// <summary>
        /// Writes the current W3C trace context into AMQP headers so consumers can continue the trace.
        /// Caller-supplied <c>traceparent</c> / <c>tracestate</c> headers are respected.
        /// </summary>
        internal static void InjectContext(IDictionary<string, object?> headers)
        {
            var current = Activity.Current;

            if (current == null || current.IdFormat != ActivityIdFormat.W3C || current.Id == null)
            {
                return;
            }

            if (!headers.ContainsKey(TraceParentHeader))
            {
                headers[TraceParentHeader] = current.Id;

                if (!string.IsNullOrEmpty(current.TraceStateString) && !headers.ContainsKey(TraceStateHeader))
                {
                    headers[TraceStateHeader] = current.TraceStateString;
                }
            }
        }

        internal static ActivityContext ExtractContext(IDictionary<string, object?>? headers)
        {
            var traceparent = ReadHeaderString(headers, TraceParentHeader);

            if (traceparent == null)
            {
                return default;
            }

            var tracestate = ReadHeaderString(headers, TraceStateHeader);

            return ActivityContext.TryParse(traceparent, tracestate, isRemote: true, out var context) ? context : default;
        }

        private static string? ReadHeaderString(IDictionary<string, object?>? headers, string name)
        {
            if (headers == null || !headers.TryGetValue(name, out var raw) || raw == null)
            {
                return null;
            }

            return raw switch
            {
                string text => text,
                byte[] bytes => Encoding.UTF8.GetString(bytes),
                _ => null,
            };
        }
    }
}
