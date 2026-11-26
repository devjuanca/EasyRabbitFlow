using EasyRabbitFlow.Services;
using EasyRabbitFlow.Settings;
using EasyRabbitFlow.Tests.Helpers;

namespace EasyRabbitFlow.Tests;

public class PublisherExtensionsTests
{
    // Records which interface overload was reached and with what.
    private sealed class RecordingPublisher : IRabbitFlowPublisher
    {
        public List<string> Calls { get; } = new();

        public Task<PublishResult> PublishAsync<TEvent>(TEvent message, string exchangeName, string routingKey, string? messageId = null, string? correlationId = null, PublishOptions? options = null, CancellationToken cancellationToken = default) where TEvent : class
        {
            Calls.Add($"exchange:{exchangeName}|rk:{routingKey}|id:{messageId}|corr:{correlationId}|mandatory:{options?.Mandatory}|ct:{cancellationToken.CanBeCanceled}");
            return Task.FromResult<PublishResult>(null!);
        }

        public Task<PublishResult> PublishAsync<TEvent>(TEvent message, string queueName, string? messageId = null, string? correlationId = null, PublishOptions? options = null, CancellationToken cancellationToken = default) where TEvent : class
        {
            Calls.Add($"queue:{queueName}|id:{messageId}|corr:{correlationId}|mandatory:{options?.Mandatory}|ct:{cancellationToken.CanBeCanceled}");
            return Task.FromResult<PublishResult>(null!);
        }

        public Task<BatchPublishResult> PublishBatchAsync<TEvent>(IReadOnlyList<TEvent> messages, string exchangeName, string routingKey, ChannelMode channelMode = ChannelMode.Transactional, Func<TEvent, string>? messageIdSelector = null, string? correlationId = null, PublishOptions? options = null, CancellationToken cancellationToken = default) where TEvent : class
        {
            Calls.Add($"batch-exchange:{exchangeName}|rk:{routingKey}|mode:{channelMode}|selector:{messageIdSelector != null}|corr:{correlationId}|count:{messages.Count}");
            return Task.FromResult<BatchPublishResult>(null!);
        }

        public Task<BatchPublishResult> PublishBatchAsync<TEvent>(IReadOnlyList<TEvent> messages, string queueName, ChannelMode channelMode = ChannelMode.Transactional, Func<TEvent, string>? messageIdSelector = null, string? correlationId = null, PublishOptions? options = null, CancellationToken cancellationToken = default) where TEvent : class
        {
            Calls.Add($"batch-queue:{queueName}|mode:{channelMode}|selector:{messageIdSelector != null}|corr:{correlationId}|count:{messages.Count}");
            return Task.FromResult<BatchPublishResult>(null!);
        }
    }

    private static readonly TestEvent Event = new() { Id = "1" };

    [Fact]
    public async Task PublishToQueueAsync_WithTwoStrings_GoesToTheQueueOverload_WithTheSecondAsMessageId()
    {
        var publisher = new RecordingPublisher();

        // The same three positional arguments on PublishAsync do not compile: the call is ambiguous.
        await publisher.PublishToQueueAsync(Event, "orders-queue", "order-1-created");

        Assert.Equal("queue:orders-queue|id:order-1-created|corr:|mandatory:|ct:False", Assert.Single(publisher.Calls));
    }

    [Fact]
    public async Task PublishToExchangeAsync_WithTwoStrings_GoesToTheExchangeOverload_WithTheSecondAsRoutingKey()
    {
        var publisher = new RecordingPublisher();

        await publisher.PublishToExchangeAsync(Event, "orders", "eu");

        Assert.Equal("exchange:orders|rk:eu|id:|corr:|mandatory:|ct:False", Assert.Single(publisher.Calls));
    }

    [Fact]
    public async Task SingleMessageMethods_PassEveryArgumentThrough()
    {
        var publisher = new RecordingPublisher();
        var options = new PublishOptions { Mandatory = true };
        using var cts = new CancellationTokenSource();

        await publisher.PublishToQueueAsync(Event, "orders-queue", "id-1", "corr-1", options, cts.Token);
        await publisher.PublishToExchangeAsync(Event, "orders", "eu", "id-2", "corr-2", options, cts.Token);

        Assert.Equal(new[]
        {
            "queue:orders-queue|id:id-1|corr:corr-1|mandatory:True|ct:True",
            "exchange:orders|rk:eu|id:id-2|corr:corr-2|mandatory:True|ct:True"
        }, publisher.Calls);
    }

    [Fact]
    public async Task BatchMethods_ReachTheMatchingOverload_AndPassEveryArgumentThrough()
    {
        var publisher = new RecordingPublisher();
        var messages = new[] { Event, Event };

        await publisher.PublishBatchToQueueAsync(messages, "orders-queue");
        await publisher.PublishBatchToQueueAsync(messages, "orders-queue", ChannelMode.Confirm, m => m.Id, "corr-1");
        await publisher.PublishBatchToExchangeAsync(messages, "orders", "eu");
        await publisher.PublishBatchToExchangeAsync(messages, "orders", "eu", ChannelMode.Confirm, m => m.Id, "corr-2");

        Assert.Equal(new[]
        {
            "batch-queue:orders-queue|mode:Transactional|selector:False|corr:|count:2",
            "batch-queue:orders-queue|mode:Confirm|selector:True|corr:corr-1|count:2",
            "batch-exchange:orders|rk:eu|mode:Transactional|selector:False|corr:|count:2",
            "batch-exchange:orders|rk:eu|mode:Confirm|selector:True|corr:corr-2|count:2"
        }, publisher.Calls);
    }

    [Fact]
    public void NullPublisher_IsRejected()
    {
        IRabbitFlowPublisher publisher = null!;

        Assert.Throws<ArgumentNullException>(() => { _ = publisher.PublishToQueueAsync(Event, "q"); });
        Assert.Throws<ArgumentNullException>(() => { _ = publisher.PublishToExchangeAsync(Event, "e", "rk"); });
        Assert.Throws<ArgumentNullException>(() => { _ = publisher.PublishBatchToQueueAsync(new[] { Event }, "q"); });
        Assert.Throws<ArgumentNullException>(() => { _ = publisher.PublishBatchToExchangeAsync(new[] { Event }, "e", "rk"); });
    }
}
