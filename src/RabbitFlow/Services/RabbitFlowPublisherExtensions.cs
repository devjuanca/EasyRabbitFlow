using EasyRabbitFlow.Settings;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace EasyRabbitFlow.Services
{
    /// <summary>
    /// Publish methods whose name says where the message goes. They call the matching
    /// <see cref="IRabbitFlowPublisher"/> overload, so they behave exactly like it; what they add is that a call with
    /// two string arguments is never ambiguous between "exchange and routing key" and "queue and message id".
    /// </summary>
    public static class RabbitFlowPublisherExtensions
    {
        /// <summary>
        /// Publishes a single message straight to a queue, by its name, through the broker's default exchange.
        /// Same behavior as the queue overload of <c>PublishAsync</c>.
        /// </summary>
        /// <param name="publisher">The publisher.</param>
        /// <param name="message">The message to publish.</param>
        /// <param name="queueName">The name of the queue.</param>
        /// <param name="messageId">Optional deterministic identifier; a GUID is generated when <c>null</c>.</param>
        /// <param name="correlationId">Optional correlation identifier.</param>
        /// <param name="options">Optional publish settings.</param>
        /// <param name="cancellationToken">A token to cancel the operation.</param>
        public static Task<PublishResult> PublishToQueueAsync<TEvent>(
            this IRabbitFlowPublisher publisher,
            TEvent message,
            string queueName,
            string? messageId = null,
            string? correlationId = null,
            PublishOptions? options = null,
            CancellationToken cancellationToken = default) where TEvent : class
        {
            if (publisher is null)
            {
                throw new ArgumentNullException(nameof(publisher));
            }

            return publisher.PublishAsync(message, queueName: queueName, messageId: messageId, correlationId: correlationId, options: options, cancellationToken: cancellationToken);
        }

        /// <summary>
        /// Publishes a single message to an exchange with a routing key.
        /// Same behavior as the exchange overload of <c>PublishAsync</c>.
        /// </summary>
        /// <param name="publisher">The publisher.</param>
        /// <param name="message">The message to publish.</param>
        /// <param name="exchangeName">The name of the exchange.</param>
        /// <param name="routingKey">The routing key; empty for exchanges that ignore it (fanout, headers).</param>
        /// <param name="messageId">Optional deterministic identifier; a GUID is generated when <c>null</c>.</param>
        /// <param name="correlationId">Optional correlation identifier.</param>
        /// <param name="options">Optional publish settings.</param>
        /// <param name="cancellationToken">A token to cancel the operation.</param>
        public static Task<PublishResult> PublishToExchangeAsync<TEvent>(
            this IRabbitFlowPublisher publisher,
            TEvent message,
            string exchangeName,
            string routingKey,
            string? messageId = null,
            string? correlationId = null,
            PublishOptions? options = null,
            CancellationToken cancellationToken = default) where TEvent : class
        {
            if (publisher is null)
            {
                throw new ArgumentNullException(nameof(publisher));
            }

            return publisher.PublishAsync(message, exchangeName: exchangeName, routingKey: routingKey, messageId: messageId, correlationId: correlationId, options: options, cancellationToken: cancellationToken);
        }

        /// <summary>
        /// Publishes a batch of messages straight to a queue, by its name.
        /// Same behavior as the queue overload of <c>PublishBatchAsync</c>.
        /// </summary>
        /// <param name="publisher">The publisher.</param>
        /// <param name="messages">The messages to publish.</param>
        /// <param name="queueName">The name of the queue.</param>
        /// <param name="channelMode">Transaction or individual confirmations. Defaults to <see cref="ChannelMode.Transactional"/>.</param>
        /// <param name="messageIdSelector">Optional selector of a deterministic identifier per message.</param>
        /// <param name="correlationId">Optional correlation identifier shared by the batch.</param>
        /// <param name="options">Optional publish settings applied to every message.</param>
        /// <param name="cancellationToken">A token to cancel the operation.</param>
        public static Task<BatchPublishResult> PublishBatchToQueueAsync<TEvent>(
            this IRabbitFlowPublisher publisher,
            IReadOnlyList<TEvent> messages,
            string queueName,
            ChannelMode channelMode = ChannelMode.Transactional,
            Func<TEvent, string>? messageIdSelector = null,
            string? correlationId = null,
            PublishOptions? options = null,
            CancellationToken cancellationToken = default) where TEvent : class
        {
            if (publisher is null)
            {
                throw new ArgumentNullException(nameof(publisher));
            }

            return publisher.PublishBatchAsync(messages, queueName: queueName, channelMode: channelMode, messageIdSelector: messageIdSelector, correlationId: correlationId, options: options, cancellationToken: cancellationToken);
        }

        /// <summary>
        /// Publishes a batch of messages to an exchange with a routing key.
        /// Same behavior as the exchange overload of <c>PublishBatchAsync</c>.
        /// </summary>
        /// <param name="publisher">The publisher.</param>
        /// <param name="messages">The messages to publish.</param>
        /// <param name="exchangeName">The name of the exchange.</param>
        /// <param name="routingKey">The routing key; empty for exchanges that ignore it (fanout, headers).</param>
        /// <param name="channelMode">Transaction or individual confirmations. Defaults to <see cref="ChannelMode.Transactional"/>.</param>
        /// <param name="messageIdSelector">Optional selector of a deterministic identifier per message.</param>
        /// <param name="correlationId">Optional correlation identifier shared by the batch.</param>
        /// <param name="options">Optional publish settings applied to every message.</param>
        /// <param name="cancellationToken">A token to cancel the operation.</param>
        public static Task<BatchPublishResult> PublishBatchToExchangeAsync<TEvent>(
            this IRabbitFlowPublisher publisher,
            IReadOnlyList<TEvent> messages,
            string exchangeName,
            string routingKey,
            ChannelMode channelMode = ChannelMode.Transactional,
            Func<TEvent, string>? messageIdSelector = null,
            string? correlationId = null,
            PublishOptions? options = null,
            CancellationToken cancellationToken = default) where TEvent : class
        {
            if (publisher is null)
            {
                throw new ArgumentNullException(nameof(publisher));
            }

            return publisher.PublishBatchAsync(messages, exchangeName: exchangeName, routingKey: routingKey, channelMode: channelMode, messageIdSelector: messageIdSelector, correlationId: correlationId, options: options, cancellationToken: cancellationToken);
        }
    }
}
