using EasyRabbitFlow.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using EasyRabbitFlow.Exceptions;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace EasyRabbitFlow.Services
{

    /// <summary>
    /// Defines methods for publishing messages to RabbitMQ exchanges or queues.
    /// </summary>
    public interface IRabbitFlowPublisher
    {
        /// <summary>
        /// Asynchronously publishes a single message to a RabbitMQ exchange using publisher confirms.
        /// The <c>await</c> completes only after the broker confirms receipt of the message.
        /// Set PublishOptions.Mandatory to require routing; broker returns produce a failed result.
        /// </summary>
        /// <typeparam name="TEvent">The type of the message to publish.</typeparam>
        /// <param name="message">The message to publish.</param>
        /// <param name="exchangeName">The name of the exchange to publish the message to.</param>
        /// <param name="routingKey">The routing key for the message.</param>
        /// <param name="messageId">
        /// Optional deterministic identifier for the message. Pass a key derived from your business data
        /// (e.g. <c>OrderId + Operation</c>) when you need true publish-side idempotency — retries of the same logical
        /// publish will then carry the same <c>MessageId</c> and consumers can deduplicate. When <c>null</c> (default),
        /// a unique GUID is generated automatically.
        /// </param>
        /// <param name="correlationId">An optional correlation identifier for tracing related messages.</param>
        /// <param name="options">
        /// Optional publish settings: AMQP metadata (delivery mode, custom headers, type, app-id, expiration,
        /// priority, timestamp, reply-to, content-type) and a per-call JSON serializer override.
        /// When <c>null</c>, library defaults are used (transient delivery, no custom headers,
        /// JSON serializer from DI).
        /// </param>
        /// <param name="cancellationToken">A token to cancel the operation.</param>
        /// <returns>A <see cref="PublishResult"/> describing the outcome of the publish operation.</returns>
        Task<PublishResult> PublishAsync<TEvent>(
            TEvent message, 
            string exchangeName, 
            string routingKey, 
            string? messageId = null, 
            string? correlationId = null, 
            PublishOptions? options = null, 
            CancellationToken cancellationToken = default) where TEvent : class;


        /// <summary>
        /// Asynchronously publishes a single message to a RabbitMQ queue using publisher confirms.
        /// The <c>await</c> completes only after the broker confirms receipt of the message.
        /// Set PublishOptions.Mandatory to require routing; broker returns produce a failed result.
        /// </summary>
        /// <typeparam name="TEvent">The type of the message to publish.</typeparam>
        /// <param name="message">The message to publish.</param>
        /// <param name="queueName">The name of the queue to publish the message to.</param>
        /// <param name="messageId">
        /// Optional deterministic identifier for the message. Pass a key derived from your business data
        /// (e.g. <c>OrderId + Operation</c>) when you need true publish-side idempotency — retries of the same logical
        /// publish will then carry the same <c>MessageId</c> and consumers can deduplicate. When <c>null</c> (default),
        /// a unique GUID is generated automatically.
        /// </param>
        /// <param name="correlationId">An optional correlation identifier for tracing related messages.</param>
        /// <param name="options">
        /// Optional publish settings: AMQP metadata (delivery mode, custom headers, type, app-id, expiration,
        /// priority, timestamp, reply-to, content-type) and a per-call JSON serializer override.
        /// When <c>null</c>, library defaults are used (transient delivery, no custom headers,
        /// JSON serializer from DI).
        /// </param>
        /// <param name="cancellationToken">A token to cancel the operation.</param>
        /// <returns>A <see cref="PublishResult"/> describing the outcome of the publish operation.</returns>
        Task<PublishResult> PublishAsync<TEvent>(
            TEvent message, 
            string queueName, 
            string? messageId = null, 
            string? correlationId = null, 
            PublishOptions? options = null, 
            CancellationToken cancellationToken = default) where TEvent : class;

        /// <summary>
        /// Asynchronously publishes a batch of messages to a RabbitMQ exchange.
        /// <list type="bullet">
        /// <item><c>Transactional</c> (default): Messages are published within a single AMQP transaction.
        /// Failures before commit attempt rollback. Mandatory returns detected at commit fail the result
        /// but cannot undo messages already routed.</item>
        /// <item><c>Confirm</c>: Each message is individually confirmed by the broker.
        /// A failure mid-batch does not roll back previously confirmed messages.</item>
        /// </list>
        /// </summary>
        /// <typeparam name="TEvent">The type of the messages to publish.</typeparam>
        /// <param name="messages">The collection of messages to publish.</param>
        /// <param name="exchangeName">The name of the exchange to publish messages to.</param>
        /// <param name="routingKey">The routing key for the messages.</param>
        /// <param name="channelMode">The channel mode for the batch operation. Defaults to <see cref="ChannelMode.Transactional"/>.</param>
        /// <param name="messageIdSelector">
        /// Optional selector that produces a deterministic <c>MessageId</c> per event (for true idempotency from business data).
        /// When <c>null</c> (default), each message gets an auto-generated unique GUID. The selector must return a
        /// non-empty string; an empty/null result causes the batch to fail (rolled back in <c>Transactional</c> mode).
        /// </param>
        /// <param name="correlationId">An optional correlation identifier shared by all messages in the batch.</param>
        /// <param name="options">
        /// Optional publish settings applied to every message in the batch: AMQP metadata (delivery mode, custom
        /// headers, type, app-id, expiration, priority, timestamp, reply-to, content-type) and a per-call JSON
        /// serializer override. If you need per-message metadata, publish each message individually with
        /// <see cref="PublishAsync{TEvent}(TEvent, string, string, string?, string?, PublishOptions?, CancellationToken)"/> instead.
        /// </param>
        /// <param name="cancellationToken">A token to cancel the operation.</param>
        /// <returns>A <see cref="BatchPublishResult"/> describing the outcome of the batch publish operation.</returns>
        Task<BatchPublishResult> PublishBatchAsync<TEvent>(
            IReadOnlyList<TEvent> messages, 
            string exchangeName, 
            string routingKey, 
            ChannelMode channelMode = ChannelMode.Transactional, 
            Func<TEvent, string>? messageIdSelector = null, 
            string? correlationId = null, 
            PublishOptions? options = null, 
            CancellationToken cancellationToken = default) where TEvent : class;

        /// <summary>
        /// Asynchronously publishes a batch of messages to a RabbitMQ queue.
        /// <list type="bullet">
        /// <item><c>Transactional</c> (default): Messages are published within a single AMQP transaction.
        /// Failures before commit attempt rollback. Mandatory returns detected at commit fail the result
        /// but cannot undo messages already routed.</item>
        /// <item><c>Confirm</c>: Each message is individually confirmed by the broker.
        /// A failure mid-batch does not roll back previously confirmed messages.</item>
        /// </list>
        /// </summary>
        /// <typeparam name="TEvent">The type of the messages to publish.</typeparam>
        /// <param name="messages">The collection of messages to publish.</param>
        /// <param name="queueName">The name of the queue to publish messages to.</param>
        /// <param name="channelMode">The channel mode for the batch operation. Defaults to <see cref="ChannelMode.Transactional"/>.</param>
        /// <param name="messageIdSelector">
        /// Optional selector that produces a deterministic <c>MessageId</c> per event (for true idempotency from business data).
        /// When <c>null</c> (default), each message gets an auto-generated unique GUID. The selector must return a
        /// non-empty string; an empty/null result causes the batch to fail (rolled back in <c>Transactional</c> mode).
        /// </param>
        /// <param name="correlationId">An optional correlation identifier shared by all messages in the batch.</param>
        /// <param name="options">
        /// Optional publish settings applied to every message in the batch: AMQP metadata (delivery mode, custom
        /// headers, type, app-id, expiration, priority, timestamp, reply-to, content-type) and a per-call JSON
        /// serializer override. If you need per-message metadata, publish each message individually with
        /// <see cref="PublishAsync{TEvent}(TEvent, string, string?, string?, PublishOptions?, CancellationToken)"/> instead.
        /// </param>
        /// <param name="cancellationToken">A token to cancel the operation.</param>
        /// <returns>A <see cref="BatchPublishResult"/> describing the outcome of the batch publish operation.</returns>
        Task<BatchPublishResult> PublishBatchAsync<TEvent>(
            IReadOnlyList<TEvent> messages, 
            string queueName, 
            ChannelMode channelMode = ChannelMode.Transactional, 
            Func<TEvent, string>? messageIdSelector = null, 
            string? correlationId = null, 
            PublishOptions? options = null, 
            CancellationToken cancellationToken = default) where TEvent : class;
    }

    internal sealed class RabbitFlowPublisher : IRabbitFlowPublisher, IAsyncDisposable, IDisposable
    {
        private readonly ConnectionFactory connectionFactory;
        private readonly JsonSerializerOptions jsonOptions;
        private readonly PublisherConnectionOptions publisherOptions;
        private readonly ILogger<RabbitFlowPublisher> logger;
        private IConnection? globalConnection;
        private readonly SemaphoreSlim semaphore = new SemaphoreSlim(1, 1);

        // Reusable confirm-channels for single-message publishes. Opening (and synchronously closing) a channel
        // per publish is what made large concurrent publish fan-outs starve the thread pool and stall consumers;
        // renting from this pool bounds channel churn. Channels beyond the cap are created on demand and
        // async-disposed on return. Only channels whose publish completed successfully are returned: after a
        // failure (cancellation awaiting the confirm, timeout, protocol error) the channel may hold ambiguous
        // confirm-tracking state that IsOpen does not reveal, so it is discarded. The pool is drained whenever
        // the global connection is replaced or disposed.
        private readonly ConcurrentBag<IChannel> confirmChannelPool = new ConcurrentBag<IChannel>();
        private readonly int maxPooledChannels;

        // Channels currently stored in the pool. Slots are reserved via CAS before adding, making
        // maxPooledChannels a strict cap (ConcurrentBag.Count alone races under concurrent returns).
        private int pooledChannelCount;
        private int disposed;

        private static readonly CreateChannelOptions ConfirmChannelOptions =
            new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true);

        private static readonly CreateChannelOptions PlainChannelOptions =
            new CreateChannelOptions(publisherConfirmationsEnabled: false, publisherConfirmationTrackingEnabled: false);

        public RabbitFlowPublisher(ConnectionFactory connectionFactory, ILogger<RabbitFlowPublisher> logger, PublisherConnectionOptions? publisherOptions = null, [FromKeyedServices(RabbitFlowJson.ServiceKey)] JsonSerializerOptions? jsonOptions = null)
        {
            this.connectionFactory = connectionFactory;
            this.logger = logger;
            this.jsonOptions = jsonOptions ?? RabbitFlowJson.Default;
            this.publisherOptions = publisherOptions ?? new PublisherConnectionOptions();
            this.maxPooledChannels = Math.Max(1, this.publisherOptions.MaxPooledChannels);
        }

        // The public overloads hand the inner task straight back: an awaiting wrapper would add a second async
        // state machine to every publish for nothing.
        public Task<PublishResult> PublishAsync<TEvent>(TEvent @event, string exchangeName, string routingKey = "", string? messageId = null, string? correlationId = null, PublishOptions? options = null, CancellationToken cancellationToken = default) where TEvent : class
        {
            return PublishMessageAsync(@event, exchangeName, routingKey, messageId, correlationId, options, isQueue: false, cancellationToken);
        }

        public Task<PublishResult> PublishAsync<TEvent>(TEvent @event, string queueName, string? messageId = null, string? correlationId = null, PublishOptions? options = null, CancellationToken cancellationToken = default) where TEvent : class
        {
            return PublishMessageAsync(@event, queueName, "", messageId, correlationId, options, isQueue: true, cancellationToken);
        }

        public Task<BatchPublishResult> PublishBatchAsync<TEvent>(IReadOnlyList<TEvent> messages, string exchangeName, string routingKey, ChannelMode channelMode = ChannelMode.Transactional, Func<TEvent, string>? messageIdSelector = null, string? correlationId = null, PublishOptions? options = null, CancellationToken cancellationToken = default) where TEvent : class
        {
            return PublishBatchInternalAsync(messages, exchangeName, routingKey, channelMode, messageIdSelector, correlationId, options, isQueue: false, cancellationToken);
        }

        public Task<BatchPublishResult> PublishBatchAsync<TEvent>(IReadOnlyList<TEvent> messages, string queueName, ChannelMode channelMode = ChannelMode.Transactional, Func<TEvent, string>? messageIdSelector = null, string? correlationId = null, PublishOptions? options = null, CancellationToken cancellationToken = default) where TEvent : class
        {
            return PublishBatchInternalAsync(messages, queueName, "", channelMode, messageIdSelector, correlationId, options, isQueue: true, cancellationToken);
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0)
            {
                return;
            }

            await DisposeGlobalConnection(CancellationToken.None);
        }

        // Sync bridge for containers disposed via ServiceProvider.Dispose(): without it, Microsoft DI
        // throws InvalidOperationException on singletons that only implement IAsyncDisposable.
        public void Dispose()
        {
            DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        private async Task<PublishResult> PublishMessageAsync<TEvent>(TEvent @event, string destination, string routingKey, string? messageId, string? correlationId, PublishOptions? options, bool isQueue, CancellationToken cancellationToken = default) where TEvent : class
        {
            if (@event is null)
            {
                throw new ArgumentNullException(nameof(@event));
            }

            var resolvedMessageId = string.IsNullOrEmpty(messageId) ? Guid.NewGuid().ToString("N") : messageId!;

            using var activity = RabbitFlowDiagnostics.StartPublish(destination, routingKey, resolvedMessageId, correlationId);

            var serializerOptions = options?.JsonOptions ?? jsonOptions;

            IChannel? channel = null;

            var channelReusable = false;

            // False until the message is handed to the channel: a failure before that point provably sent nothing.
            var handedToBroker = false;

            // Connection and channel acquisition live INSIDE the try: the public contract is that every failure
            // surfaces as PublishResult.Failed, never as a thrown exception the caller didn't sign up for.
            try
            {
                ThrowIfDisposed();

                var connection = await ResolveConnection(publisherOptions.PublisherId, cancellationToken);

                channel = await RentConfirmChannelAsync(connection, cancellationToken);

                var body = JsonSerializer.SerializeToUtf8Bytes(@event, serializerOptions);

                handedToBroker = true;

                await PublishToChannelAsync(channel, body, destination, routingKey, isQueue, resolvedMessageId, correlationId, options, cancellationToken);

                channelReusable = true;

                // Checked first: the call below builds its argument array even when Debug is off.
                if (logger.IsEnabled(LogLevel.Debug))
                {
                    logger.LogDebug("[RABBIT-FLOW]: Message of type {MessageType} published to {Destination}. MessageId={MessageId}",
                        typeof(TEvent).FullName, destination, resolvedMessageId);
                }

                RabbitFlowDiagnostics.PublishedMessages.Add(1, new KeyValuePair<string, object?>("destination", destination));

                return PublishResult.Successful(destination, routingKey, resolvedMessageId);
            }
            catch (Exception ex)
            {
                RabbitFlowDiagnostics.RecordFailure(activity, ex);

                RabbitFlowDiagnostics.PublishFailures.Add(1, new KeyValuePair<string, object?>("destination", destination));

                logger.LogError(ex, "[RABBIT-FLOW]: Error publishing message to {Destination}", destination);

                return PublishResult.FailedWithOutcome(destination, routingKey, resolvedMessageId, ex, ClassifyFailure(ex, handedToBroker));
            }
            finally
            {
                if (channel != null)
                {
                    // Only a channel whose publish succeeded goes back to the pool; a failed or ambiguous
                    // operation may leave confirm-tracking state behind, so the channel is discarded even if open.
                    if (channelReusable)
                    {
                        await ReturnConfirmChannelAsync(channel);
                    }
                    else
                    {
                        await SafeDisposeChannelAsync(channel);
                    }
                }

            }
        }

        private async Task<IChannel> RentConfirmChannelAsync(IConnection connection, CancellationToken cancellationToken)
        {
            while (confirmChannelPool.TryTake(out var pooled))
            {
                Interlocked.Decrement(ref pooledChannelCount);

                if (pooled.IsOpen)
                {
                    return pooled;
                }

                await SafeDisposeChannelAsync(pooled);
            }

            return await connection.CreateChannelAsync(ConfirmChannelOptions, cancellationToken);
        }

        private async ValueTask ReturnConfirmChannelAsync(IChannel channel)
        {
            if (Volatile.Read(ref disposed) == 0 && channel.IsOpen && TryReservePoolSlot())
            {
                confirmChannelPool.Add(channel);

                // An in-flight publish can reach this Add after DisposeAsync already drained the pool;
                // re-drain so the channel doesn't outlive the drain instead of being disposed.
                if (Volatile.Read(ref disposed) != 0)
                {
                    await DrainConfirmChannelPoolAsync();
                }

                return;
            }

            await SafeDisposeChannelAsync(channel);
        }

        private bool TryReservePoolSlot()
        {
            while (true)
            {
                var current = Volatile.Read(ref pooledChannelCount);

                if (current >= maxPooledChannels)
                {
                    return false;
                }

                if (Interlocked.CompareExchange(ref pooledChannelCount, current + 1, current) == current)
                {
                    return true;
                }
            }
        }

        private async Task DrainConfirmChannelPoolAsync()
        {
            while (confirmChannelPool.TryTake(out var channel))
            {
                Interlocked.Decrement(ref pooledChannelCount);

                await SafeDisposeChannelAsync(channel);
            }
        }

        private static async ValueTask SafeDisposeChannelAsync(IChannel channel)
        {
            try { await channel.DisposeAsync(); } catch { }
        }

        private async Task<BatchPublishResult> PublishBatchInternalAsync<TEvent>(IReadOnlyList<TEvent> messages, string destination, string routingKey, ChannelMode channelMode, Func<TEvent, string>? messageIdSelector, string? correlationId, PublishOptions? options, bool isQueue, CancellationToken cancellationToken = default) where TEvent : class
        {
            if (messages is null || messages.Count == 0)
            {
                throw new ArgumentException("Messages collection must not be null or empty.", nameof(messages));
            }

            var progress = new BatchProgress(messages.Count);

            using var activity = RabbitFlowDiagnostics.StartPublish(destination, routingKey, messageId: null, correlationId, messages.Count);

            var serializerOptions = options?.JsonOptions ?? jsonOptions;

            IChannel? channel = null;
            var channelReusable = false;
            var commitStarted = false;
            RabbitFlowUnroutableMessageException? returnedMessage = null;

            // Connection and channel acquisition live INSIDE the try: every failure surfaces as
            // BatchPublishResult.Failed, never as a thrown exception. Transactional channels carry
            // tx state, so they are never pooled — one fresh channel per batch, async-disposed. A confirm
            // batch uses the same pooled confirm-channels as single publishes, so it does not pay for
            // opening and closing a channel of its own.
            try
            {
                ThrowIfDisposed();

                var connection = await ResolveConnection(publisherOptions.PublisherId, cancellationToken);

                channel = channelMode == ChannelMode.Transactional
                    ? await connection.CreateChannelAsync(PlainChannelOptions, cancellationToken)
                    : await RentConfirmChannelAsync(connection, cancellationToken);

                if (channelMode == ChannelMode.Transactional)
                {
                    if (options?.Mandatory == true)
                    {
                        // Returns precede commit-ok on this dedicated channel. Capture metadata only;
                        // channel I/O in the callback would block the incoming command dispatcher.
                        channel.BasicReturnAsync += (_, returned) =>
                        {
                            Interlocked.CompareExchange(ref returnedMessage,
                                new RabbitFlowUnroutableMessageException(returned.Exchange, returned.RoutingKey,
                                    returned.ReplyCode, returned.ReplyText), null);
                            return Task.CompletedTask;
                        };
                    }
                    await channel.TxSelectAsync(cancellationToken);
                }

                if (channelMode == ChannelMode.Confirm && options?.Mandatory != true)
                {
                    await PublishConfirmWindowsAsync(channel, messages, destination, routingKey, serializerOptions, isQueue, messageIdSelector, correlationId, options, progress, cancellationToken);
                }
                else
                {
                    // One message at a time. A transaction has no confirmation to wait for, and a mandatory
                    // confirm batch stops at the first message the broker cannot route, sending nothing after it.
                    for (var i = 0; i < messages.Count; i++)
                    {
                        progress.FailedBeforeSend = true;

                        var messageId = ResolveBatchMessageId(messages, i, messageIdSelector);

                        var body = JsonSerializer.SerializeToUtf8Bytes(messages[i], serializerOptions);

                        progress.FailedBeforeSend = false;

                        progress.Submitted.Add(messageId);

                        await PublishToChannelAsync(channel, body, destination, routingKey, isQueue, messageId, correlationId, options, cancellationToken);

                        if (channelMode == ChannelMode.Confirm)
                        {
                            progress.Confirmed.Add(messageId);
                        }
                    }
                }

                if (channelMode == ChannelMode.Transactional)
                {
                    progress.FailedBeforeSend = false;
                    commitStarted = true;
                    await channel.TxCommitAsync(cancellationToken);
                    var returnError = Volatile.Read(ref returnedMessage);
                    if (returnError != null) throw returnError;

                    // Committed with nothing returned: the whole batch is in.
                    progress.Confirmed.AddRange(progress.Submitted);
                }

                channelReusable = true;

                if (logger.IsEnabled(LogLevel.Debug))
                {
                    logger.LogDebug("[RABBIT-FLOW]: Batch of {Count} messages published to {Destination}. Mode={Mode}",
                        messages.Count, destination, channelMode);
                }

                RabbitFlowDiagnostics.PublishedMessages.Add(messages.Count, new KeyValuePair<string, object?>("destination", destination));

                return BatchPublishResult.Successful(destination, routingKey, channelMode, messages.Count, progress.Submitted);
            }
            catch (Exception ex)
            {
                RabbitFlowDiagnostics.RecordFailure(activity, ex);

                RabbitFlowDiagnostics.PublishFailures.Add(1, new KeyValuePair<string, object?>("destination", destination));

                // A rollback cannot undo a commit, including one whose outcome is unknown.
                if (channel != null && channelMode == ChannelMode.Transactional && !commitStarted)
                {
                    try
                    {
                        await channel.TxRollbackAsync(cancellationToken);
                    }
                    catch (Exception rollbackEx)
                    {
                        logger.LogWarning(rollbackEx, "[RABBIT-FLOW]: Transaction rollback failed during batch publish.");
                    }
                }

                logger.LogError(ex, "[RABBIT-FLOW]: Error publishing batch to {Destination}. Mode={Mode}", destination, channelMode);

                return BatchPublishResult.FailedWithOutcome(destination, routingKey, channelMode, messages.Count, progress.Submitted, progress.Confirmed, ex,
                    ClassifyBatchFailure(ex, progress.FailedBeforeSend, channelMode, commitStarted));
            }
            finally
            {
                if (channel != null)
                {
                    // As with single publishes, only a confirm channel whose batch succeeded goes back to the pool.
                    if (channelMode == ChannelMode.Confirm && channelReusable)
                    {
                        await ReturnConfirmChannelAsync(channel);
                    }
                    else
                    {
                        await SafeDisposeChannelAsync(channel);
                    }
                }

            }
        }

        // Messages a confirm batch sends before it waits for their confirmations. It bounds how many publishes are
        // outstanding at once, whatever the size of the batch.
        internal const int ConfirmWindowSize = 128;

        // Confirm batch without mandatory routing: the messages of a window are written to the channel one after
        // another, in order, and their confirmations are awaited together instead of one broker round trip per
        // message. A message that cannot be sent at all (null, invalid MessageId, serialization failure) ends the
        // batch at that message, exactly as when publishing one by one. A message the broker refuses (nack) is only
        // known once its window is awaited, so the rest of that window has been sent by then: every message of the
        // window is settled and the confirmed ones are reported before the batch fails.
        private async Task PublishConfirmWindowsAsync<TEvent>(IChannel channel, IReadOnlyList<TEvent> messages, string destination, string routingKey, JsonSerializerOptions serializerOptions, bool isQueue, Func<TEvent, string>? messageIdSelector, string? correlationId, PublishOptions? options, BatchProgress progress, CancellationToken cancellationToken) where TEvent : class
        {
            var window = new List<(string MessageId, ValueTask Publish)>(Math.Min(messages.Count, ConfirmWindowSize));

            for (var i = 0; i < messages.Count; i++)
            {
                Exception? rejectedBeforeSending = null;

                var stop = false;

                try
                {
                    var messageId = ResolveBatchMessageId(messages, i, messageIdSelector);

                    var body = JsonSerializer.SerializeToUtf8Bytes(messages[i], serializerOptions);

                    progress.Submitted.Add(messageId);

                    var publish = PublishToChannelAsync(channel, body, destination, routingKey, isQueue, messageId, correlationId, options, cancellationToken);

                    window.Add((messageId, publish));

                    stop = publish.IsFaulted || publish.IsCanceled;
                }
                catch (Exception ex)
                {
                    rejectedBeforeSending = ex;
                }

                if (stop || rejectedBeforeSending != null || window.Count == ConfirmWindowSize || i == messages.Count - 1)
                {
                    // Messages already sent come before the one that was rejected, so their failure is the first.
                    var windowFailure = await SettleConfirmWindowAsync(window, progress.Confirmed).ConfigureAwait(false);

                    var failure = windowFailure ?? rejectedBeforeSending;

                    // Only a batch ended by the message that could not be sent, with every earlier one confirmed,
                    // failed before sending.
                    progress.FailedBeforeSend = windowFailure == null && rejectedBeforeSending != null;

                    if (failure != null)
                    {
                        ExceptionDispatchInfo.Capture(failure).Throw();
                    }
                }
            }
        }

        // Awaits every publish of the window, also after one fails, so no confirmation is left unobserved and the
        // result lists every message the broker did confirm. Returns the failure that represents the window, if any.
        private static async Task<Exception?> SettleConfirmWindowAsync(List<(string MessageId, ValueTask Publish)> window, List<string> confirmed)
        {
            Exception? failure = null;

            foreach (var (messageId, publish) in window)
            {
                try
                {
                    await publish.ConfigureAwait(false);

                    confirmed.Add(messageId);
                }
                catch (Exception ex)
                {
                    failure = MostUncertainFailure(failure, ex);
                }
            }

            window.Clear();

            return failure;
        }

        // A window can fail in several ways at once: a message the broker refused, and others whose confirmation
        // never arrived because the connection dropped. The batch reports one outcome, so it has to be the one a
        // caller can act on safely: if the fate of any message is unknown, the batch is unknown, whatever failed
        // first. Among failures of the same kind the earliest is kept.
        internal static Exception MostUncertainFailure(Exception? current, Exception candidate)
        {
            if (current is null)
            {
                return candidate;
            }

            var currentIsUnknown = ClassifyFailure(current, handedToBroker: true) == PublishOutcome.Unknown;

            var candidateIsUnknown = ClassifyFailure(candidate, handedToBroker: true) == PublishOutcome.Unknown;

            return candidateIsUnknown && !currentIsUnknown ? candidate : current;
        }

        private static string ResolveBatchMessageId<TEvent>(IReadOnlyList<TEvent> messages, int index, Func<TEvent, string>? messageIdSelector) where TEvent : class
        {
            var message = messages[index];

            if (message is null)
            {
                throw new ArgumentNullException($"messages[{index}]", "Message at index " + index + " is null.");
            }

            if (messageIdSelector == null)
            {
                return Guid.NewGuid().ToString("N");
            }

            var selected = messageIdSelector(message);

            if (string.IsNullOrEmpty(selected))
            {
                throw new ArgumentException($"messageIdSelector returned a null or empty MessageId for messages[{index}].", nameof(messageIdSelector));
            }

            return selected;
        }


        // What a batch has handed to the broker and what the broker has accepted so far.
        private sealed class BatchProgress
        {
            public BatchProgress(int capacity)
            {
                Submitted = new List<string>(capacity);

                Confirmed = new List<string>(capacity);
            }

            public List<string> Submitted { get; }

            public List<string> Confirmed { get; }

            // True while nothing of the step in progress has reached the broker: connecting, opening the channel,
            // validating or serializing the next message.
            public bool FailedBeforeSend { get; set; } = true;
        }

        // Conservative on purpose: "not sent" only when nothing was handed to the broker. A cancellation or a lost
        // connection after that point leaves the fate of the message unknown, because the broker may have accepted it.
        internal static PublishOutcome ClassifyFailure(Exception error, bool handedToBroker)
        {
            if (!handedToBroker)
            {
                return PublishOutcome.NotSent;
            }

            if (error is RabbitFlowUnroutableMessageException)
            {
                return PublishOutcome.Returned;
            }

            if (error is PublishException publishError)
            {
                return publishError.IsReturn ? PublishOutcome.Returned : PublishOutcome.Rejected;
            }

            return PublishOutcome.Unknown;
        }

        // A transaction that was never committed delivered nothing, whatever was published inside it.
        internal static PublishOutcome ClassifyBatchFailure(Exception error, bool failedBeforeSend, ChannelMode channelMode, bool commitStarted)
        {
            if (failedBeforeSend || (channelMode == ChannelMode.Transactional && !commitStarted))
            {
                return PublishOutcome.NotSent;
            }

            return ClassifyFailure(error, handedToBroker: true);
        }

        private async ValueTask PublishToChannelAsync(IChannel channel, byte[] body, string destination, string routingKey, bool isQueue, string? messageId, string? correlationId, PublishOptions? options, CancellationToken cancellationToken = default)
        {
            var exchange = isQueue ? "" : destination;

            var rk = isQueue ? destination : routingKey;

            var hasTraceContext = RabbitFlowDiagnostics.HasCurrentW3CContext;

            if (messageId == null && correlationId == null && options == null && !hasTraceContext)
            {
                await channel.BasicPublishAsync(exchange, rk, body, cancellationToken);
                return;
            }

            var properties = new BasicProperties
            {
                MessageId = messageId,
                CorrelationId = correlationId
            };

            if (options != null)
            {
                properties.DeliveryMode = (DeliveryModes)(byte)options.DeliveryMode;

                if (options.Type != null) 
                    properties.Type = options.Type;

                if (options.AppId != null) 
                    properties.AppId = options.AppId;
                
                if (options.Priority.HasValue) 
                    properties.Priority = options.Priority.Value;
                
                if (options.ReplyTo != null) 
                    properties.ReplyTo = options.ReplyTo;

                if (options.ContentType != null) 
                    properties.ContentType = options.ContentType;

                if (options.Expiration.HasValue)
                {
                    var ms = (long)options.Expiration.Value.TotalMilliseconds;
                    properties.Expiration = ms.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
                
                if (options.Timestamp.HasValue)
                {
                    properties.Timestamp = new AmqpTimestamp(options.Timestamp.Value.ToUnixTimeSeconds());
                }
            }

            if (hasTraceContext)
            {
                // Copy caller headers before injecting so the user's dictionary is never mutated
                var headers = options?.Headers != null
                    ? new Dictionary<string, object?>(options.Headers)
                    : new Dictionary<string, object?>();

                RabbitFlowDiagnostics.InjectContext(headers);

                properties.Headers = headers;
            }
            else if (options?.Headers != null)
            {
                properties.Headers = options.Headers;
            }

            try
            {
                await channel.BasicPublishAsync(exchange, rk, options?.Mandatory ?? false, properties, body, cancellationToken);
            }
            catch (PublishReturnException ex)
            {
                throw new RabbitFlowUnroutableMessageException(ex.Exchange, ex.RoutingKey, ex.ReplyCode, ex.ReplyText, ex);
            }
        }

        private async Task<IConnection> ResolveConnection(string connectionId, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();

            // The RabbitMQ client's automatic recovery is disabled (EasyRabbitFlow manages recovery itself), so this
            // long-lived publisher connection is not healed by the client when it drops — it must be re-created here.
            // Fast path: reuse it while open.
            if (globalConnection != null && globalConnection.IsOpen)
            {
                return globalConnection;
            }

            await semaphore.WaitAsync(cancellationToken);

            try
            {
                ThrowIfDisposed();

                // Replace a connection that closed since the last publish. Its pooled channels belong to the
                // dying connection, so drain them first — otherwise they linger until future rents discard them.
                if (globalConnection != null && !globalConnection.IsOpen)
                {
                    await DrainConfirmChannelPoolAsync();

                    try { await globalConnection.DisposeAsync(); } catch { }

                    globalConnection = null;
                }

                globalConnection ??= await connectionFactory.CreateConnectionAsync($"Publisher_{connectionId}", cancellationToken);
            }
            finally
            {
                semaphore.Release();
            }

            return globalConnection;
        }

        private async Task DisposeGlobalConnection(CancellationToken cancellationToken = default)
        {
            await semaphore.WaitAsync(cancellationToken);

            try
            {
                await DrainConfirmChannelPoolAsync();

                var connection = globalConnection;
                globalConnection = null;

                if (connection != null)
                {
                    try
                    {
                        // Best-effort clean AMQP close: the connection can die between the IsOpen check
                        // and CloseAsync, and a shutdown-path failure must not propagate into the host's
                        // container disposal. DisposeAsync below still reclaims the resources.
                        if (connection.IsOpen)
                        {
                            await connection.CloseAsync(cancellationToken);
                        }
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex, "[RABBIT-FLOW]: Clean close of publisher connection failed; disposing anyway.");
                    }
                    finally
                    {
                        await connection.DisposeAsync();
                    }
                }
            }
            finally
            {
                semaphore.Release();
            }
        }

        private void ThrowIfDisposed()
        {
            if (Volatile.Read(ref disposed) != 0)
            {
                throw new ObjectDisposedException(nameof(RabbitFlowPublisher));
            }
        }
    }
}
