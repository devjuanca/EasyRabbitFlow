using System.Text;
using System.Text.Json;
using System.Reflection;
using EasyRabbitFlow.Services;
using EasyRabbitFlow.Tests.Fixtures;
using EasyRabbitFlow.Tests.Helpers;
using Microsoft.Extensions.DependencyInjection;
using RabbitMQ.Client;

namespace EasyRabbitFlow.Tests;

[Collection("RabbitMq")]
public class PublisherTests
{
    private readonly RabbitMqFixture _fixture;

    public PublisherTests(RabbitMqFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task PublishAsync_ToQueue_MessageArrivesInQueue()
    {
        // Arrange
        var queueName = $"test-publish-{Guid.NewGuid():N}";
        var sp = _fixture.BuildServiceProvider();
        var publisher = sp.GetRequiredService<IRabbitFlowPublisher>();

        // Pre-declare queue
        using var conn = await _fixture.CreateDirectConnectionAsync();
        using var ch = await conn.CreateChannelAsync();
        await ch.QueueDeclareAsync(queueName, durable: true, exclusive: false, autoDelete: true);

        var evt = new TestEvent { Id = "1", Message = "hello" };

        // Act
        var result = await publisher.PublishAsync(evt, queueName);

        // Assert
        Assert.True(result.Success);

        var messageCount = await ch.MessageCountAsync(queueName);
        Assert.True(messageCount >= 1, $"Expected at least 1 message in queue, found {messageCount}");
    }

    [Theory]
    [InlineData("no-options", false)]
    [InlineData("ids-only", false)]
    [InlineData("options-default", false)]
    [InlineData("options-persistent", true)]
    public async Task PublishAsync_DeliveryModeOnTheWire_IsTransientUnlessRequested(string path, bool expectPersistent)
    {
        // Every publish path (no properties at all, ids without options, options with the default mode, options asking
        // for Persistent) must put the same documented delivery mode on the wire: transient unless Persistent is set.
        var queueName = $"test-publish-dm-{Guid.NewGuid():N}";
        var sp = _fixture.BuildServiceProvider();
        var publisher = sp.GetRequiredService<IRabbitFlowPublisher>();

        using var conn = await _fixture.CreateDirectConnectionAsync();
        using var ch = await conn.CreateChannelAsync();
        await ch.QueueDeclareAsync(queueName, durable: true, exclusive: false, autoDelete: true);

        var evt = new TestEvent { Id = path, Message = "delivery-mode" };

        var result = path switch
        {
            "no-options" => await publisher.PublishAsync(evt, queueName),
            "ids-only" => await publisher.PublishAsync(evt, queueName, messageId: "m-1", correlationId: "c-1"),
            "options-default" => await publisher.PublishAsync(evt, queueName, options: new EasyRabbitFlow.Settings.PublishOptions()),
            _ => await publisher.PublishAsync(evt, queueName, options: new EasyRabbitFlow.Settings.PublishOptions { DeliveryMode = EasyRabbitFlow.Settings.MessageDeliveryMode.Persistent })
        };

        Assert.True(result.Success);

        BasicGetResult? got = null;
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (got == null && DateTime.UtcNow < deadline)
        {
            got = await ch.BasicGetAsync(queueName, autoAck: true);
            if (got == null) await Task.Delay(50);
        }

        Assert.NotNull(got);

        var persistentOnWire = got!.BasicProperties.IsDeliveryModePresent() && got.BasicProperties.DeliveryMode == DeliveryModes.Persistent;

        Assert.Equal(expectPersistent, persistentOnWire);
    }

    [Theory]
    [InlineData("classic", EasyRabbitFlow.Settings.ChannelMode.Transactional)]
    [InlineData("classic", EasyRabbitFlow.Settings.ChannelMode.Confirm)]
    [InlineData("quorum", EasyRabbitFlow.Settings.ChannelMode.Transactional)]
    [InlineData("quorum", EasyRabbitFlow.Settings.ChannelMode.Confirm)]
    public async Task PublishBatchAsync_ToQueue_DeliversEveryMessage_OnBothQueueTypes(string queueType, EasyRabbitFlow.Settings.ChannelMode mode)
    {
        // Batch publishing relies on AMQP transactions (tx.select / tx.commit) or publisher confirms. Both must work
        // against classic and quorum queues on every supported broker; the queue type is pinned explicitly so the
        // test means the same on every CI leg.
        var queueName = $"test-batch-{queueType}-{mode}-{Guid.NewGuid():N}".ToLowerInvariant();
        var sp = _fixture.BuildServiceProvider();
        var publisher = sp.GetRequiredService<IRabbitFlowPublisher>();

        using var conn = await _fixture.CreateDirectConnectionAsync();
        using var ch = await conn.CreateChannelAsync();
        await ch.QueueDeclareAsync(queueName, durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?> { ["x-queue-type"] = queueType });

        try
        {
            var messages = Enumerable.Range(1, 25).Select(i => new TestEvent { Id = i.ToString(), Message = $"batch-{i}" }).ToList();

            var result = await publisher.PublishBatchAsync(messages, queueName, channelMode: mode);

            Assert.True(result.Success, $"Batch failed: {result.Error?.Message}");
            Assert.Equal(25, result.MessageCount);

            uint depth = 0;
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (depth < 25 && DateTime.UtcNow < deadline)
            {
                await Task.Delay(100);
                depth = await ch.MessageCountAsync(queueName);
            }

            Assert.Equal(25u, depth);
            Assert.Equal(queueType, await _fixture.GetQueueTypeAsync(queueName));
        }
        finally
        {
            try { await ch.QueueDeleteAsync(queueName); } catch { }
        }
    }

    [Fact]
    public async Task PublishAsync_ToExchange_MessageRouted()
    {
        // Arrange
        var exchangeName = $"test-ex-{Guid.NewGuid():N}";
        var queueName = $"test-q-{Guid.NewGuid():N}";
        var routingKey = "test-rk";

        var sp = _fixture.BuildServiceProvider();
        var publisher = sp.GetRequiredService<IRabbitFlowPublisher>();

        using var conn = await _fixture.CreateDirectConnectionAsync();
        using var ch = await conn.CreateChannelAsync();
        await ch.ExchangeDeclareAsync(exchangeName, "direct", durable: false, autoDelete: true);
        await ch.QueueDeclareAsync(queueName, durable: true, exclusive: false, autoDelete: true);
        await ch.QueueBindAsync(queueName, exchangeName, routingKey);

        var evt = new TestEvent { Id = "2", Message = "routed" };

        // Act
        var result = await publisher.PublishAsync(evt, exchangeName, routingKey: routingKey);

        // Assert
        Assert.True(result.Success);

        await Task.Delay(200); // small delay for message to be routed
        var messageCount = await ch.MessageCountAsync(queueName);
        Assert.True(messageCount >= 1, $"Expected at least 1 message in queue after routing, found {messageCount}");
    }

    [Fact]
    public async Task PublishAsync_NullEvent_ThrowsArgumentNullException()
    {
        var sp = _fixture.BuildServiceProvider();
        var publisher = sp.GetRequiredService<IRabbitFlowPublisher>();

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            publisher.PublishAsync<TestEvent>(null!, "some-queue"));
    }

    [Fact]
    public async Task PublishAsync_MessageContent_IsCorrectJson()
    {
        // Arrange
        var queueName = $"test-content-{Guid.NewGuid():N}";
        var sp = _fixture.BuildServiceProvider();
        var publisher = sp.GetRequiredService<IRabbitFlowPublisher>();

        using var conn = await _fixture.CreateDirectConnectionAsync();
        using var ch = await conn.CreateChannelAsync();
        await ch.QueueDeclareAsync(queueName, durable: true, exclusive: false, autoDelete: true);

        var evt = new TestEvent { Id = "42", Message = "content-check" };

        // Act
        await publisher.PublishAsync(evt, queueName);

        // Assert - fetch the message and verify content
        await Task.Delay(200);
        var getResult = await ch.BasicGetAsync(queueName, autoAck: true);
        Assert.NotNull(getResult);

        var json = Encoding.UTF8.GetString(getResult.Body.ToArray());
        var deserialized = JsonSerializer.Deserialize<TestEvent>(json, JsonSerializerOptions.Web);
        Assert.NotNull(deserialized);
        Assert.Equal("42", deserialized.Id);
        Assert.Equal("content-check", deserialized.Message);
    }

    [Fact]
    public async Task DisposeAsync_DrainsConfirmChannelPool_AndIsIdempotent()
    {
        // Arrange
        var queueName = $"test-dispose-{Guid.NewGuid():N}";
        await using var sp = (ServiceProvider)_fixture.BuildServiceProvider(settings =>
        {
            settings.ConfigurePublisher(options => options.MaxPooledChannels = 1);
        });

        var publisherContract = sp.GetRequiredService<IRabbitFlowPublisher>();
        var publisher = Assert.IsType<RabbitFlowPublisher>(publisherContract);

        using var conn = await _fixture.CreateDirectConnectionAsync();
        using var ch = await conn.CreateChannelAsync();
        await ch.QueueDeclareAsync(queueName, durable: true, exclusive: false, autoDelete: true);

        // Act
        var result = await publisherContract.PublishAsync(new TestEvent { Id = "dispose", Message = "before-dispose" }, queueName);

        // Assert
        Assert.True(result.Success);
        Assert.Equal(1, GetPooledChannelCount(publisher));

        await publisher.DisposeAsync();
        await publisher.DisposeAsync();

        Assert.Equal(0, GetPooledChannelCount(publisher));

        var afterDispose = await publisherContract.PublishAsync(new TestEvent { Id = "dispose", Message = "after-dispose" }, queueName);

        Assert.False(afterDispose.Success);
        Assert.IsType<ObjectDisposedException>(afterDispose.Error);
    }

    [Fact]
    public async Task Dispose_Synchronous_ViaServiceProvider_DoesNotThrow()
    {
        // Arrange
        var queueName = $"test-sync-dispose-{Guid.NewGuid():N}";
        var sp = (ServiceProvider)_fixture.BuildServiceProvider();

        var publisher = sp.GetRequiredService<IRabbitFlowPublisher>();

        using var conn = await _fixture.CreateDirectConnectionAsync();
        using var ch = await conn.CreateChannelAsync();
        await ch.QueueDeclareAsync(queueName, durable: true, exclusive: false, autoDelete: true);

        var result = await publisher.PublishAsync(new TestEvent { Id = "sync-dispose", Message = "before-dispose" }, queueName);
        Assert.True(result.Success);

        // Act: synchronous container disposal must not throw (RabbitFlowPublisher bridges IDisposable).
        sp.Dispose();

        // Assert
        var afterDispose = await publisher.PublishAsync(new TestEvent { Id = "sync-dispose", Message = "after-dispose" }, queueName);

        Assert.False(afterDispose.Success);
        Assert.IsType<ObjectDisposedException>(afterDispose.Error);
    }

    [Theory]
    [InlineData("single", false, 0)]
    [InlineData("single", false, 1)]
    [InlineData("single", false, 2)]
    [InlineData("single", false, 3)]
    [InlineData("single", true, 0)]
    [InlineData("single", true, 1)]
    [InlineData("single", true, 2)]
    [InlineData("single", true, 3)]
    [InlineData("confirm", false, 0)]
    [InlineData("confirm", false, 1)]
    [InlineData("confirm", false, 2)]
    [InlineData("confirm", false, 3)]
    [InlineData("confirm", true, 0)]
    [InlineData("confirm", true, 1)]
    [InlineData("confirm", true, 2)]
    [InlineData("confirm", true, 3)]
    [InlineData("transactional", false, 0)]
    [InlineData("transactional", false, 1)]
    [InlineData("transactional", false, 2)]
    [InlineData("transactional", false, 3)]
    [InlineData("transactional", true, 0)]
    [InlineData("transactional", true, 1)]
    [InlineData("transactional", true, 2)]
    [InlineData("transactional", true, 3)]
    public async Task Mandatory_ControlsUnroutableResult_AndAllowsLaterDelivery(string mode, bool toExchange, int optionKind)
    {
        var name = $"test-mandatory-{Guid.NewGuid():N}";
        var queue = $"{name}-queue";
        var options = optionKind switch
        {
            0 => null,
            1 => new EasyRabbitFlow.Settings.PublishOptions(),
            _ => new EasyRabbitFlow.Settings.PublishOptions { Mandatory = optionKind == 3 }
        };
        await using var sp = (ServiceProvider)_fixture.BuildServiceProvider();
        var publisher = sp.GetRequiredService<IRabbitFlowPublisher>();
        using var conn = await _fixture.CreateDirectConnectionAsync();
        using var ch = await conn.CreateChannelAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        if (toExchange) await ch.ExchangeDeclareAsync(name, "direct", durable: true);

        async Task<(bool Success, Exception? Error)> Publish()
        {
            var message = new TestEvent { Id = "mandatory", Message = "payload" };
            if (mode == "single")
            {
                var result = toExchange
                    ? await publisher.PublishAsync(message, name, routingKey: "route", options: options, cancellationToken: timeout.Token)
                    : await publisher.PublishAsync(message, queueName: queue, options: options, cancellationToken: timeout.Token);
                return (result.Success, result.Error);
            }
            var channelMode = mode == "confirm" ? EasyRabbitFlow.Settings.ChannelMode.Confirm : EasyRabbitFlow.Settings.ChannelMode.Transactional;
            var batch = toExchange
                ? await publisher.PublishBatchAsync(new[] { message, message }, name, routingKey: "route", channelMode: channelMode, options: options, cancellationToken: timeout.Token)
                : await publisher.PublishBatchAsync(new[] { message, message }, queueName: queue, channelMode: channelMode, options: options, cancellationToken: timeout.Token);
            return (batch.Success, batch.Error);
        }

        try
        {
            var missing = await Publish();
            Assert.Equal(optionKind != 3, missing.Success);
            if (optionKind == 3)
            {
                var error = Assert.IsType<EasyRabbitFlow.Exceptions.RabbitFlowUnroutableMessageException>(missing.Error);
                Assert.Equal((ushort)312, error.ReplyCode);
                Assert.Equal(toExchange ? name : "", error.Exchange);
                Assert.Equal(toExchange ? "route" : queue, error.RoutingKey);
            }
            else Assert.Null(missing.Error);

            await ch.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false);
            if (toExchange) await ch.QueueBindAsync(queue, name, "route");
            var routed = await Publish();
            Assert.True(routed.Success, routed.Error?.ToString());
            Assert.Null(routed.Error);
            Assert.Equal(mode == "single" ? 1u : 2u, await ch.MessageCountAsync(queue));
        }
        finally
        {
            await ch.QueueDeleteAsync(queue);
            if (toExchange) await ch.ExchangeDeleteAsync(name);
        }
    }

    [Theory]
    [InlineData(EasyRabbitFlow.Settings.ChannelMode.Transactional, 2)]
    [InlineData(EasyRabbitFlow.Settings.ChannelMode.Confirm, 1)]
    public async Task Mandatory_MixedRoutingBatch_ReportsFailureWithoutUndoingRoutedMessages(
        EasyRabbitFlow.Settings.ChannelMode mode, int deliveredCount)
    {
        var name = $"test-mixed-routing-{Guid.NewGuid():N}";
        await using var sp = (ServiceProvider)_fixture.BuildServiceProvider();
        var publisher = sp.GetRequiredService<IRabbitFlowPublisher>();
        using var conn = await _fixture.CreateDirectConnectionAsync();
        using var ch = await conn.CreateChannelAsync();
        await ch.ExchangeDeclareAsync(name, "headers", durable: true);
        await ch.QueueDeclareAsync(name, durable: true, exclusive: false, autoDelete: false);
        await ch.QueueBindAsync(name, name, "", new Dictionary<string, object?> { ["route"] = "keep" });
        var options = new EasyRabbitFlow.Settings.PublishOptions { Mandatory = true };
        try
        {
            var messages = new[] { "first", "unroutable", "last" }.Select(id => new TestEvent { Id = id }).ToArray();
            var result = await publisher.PublishBatchAsync(messages, name, routingKey: "", channelMode: mode,
                messageIdSelector: message =>
                {
                    options.Headers = new Dictionary<string, object?> { ["route"] = message.Id == "unroutable" ? "drop" : "keep" };
                    return message.Id;
                }, options: options);
            Assert.False(result.Success);
            Assert.IsType<EasyRabbitFlow.Exceptions.RabbitFlowUnroutableMessageException>(result.Error);
            Assert.Equal((uint)deliveredCount, await ch.MessageCountAsync(name));
            Assert.Equal(EasyRabbitFlow.Settings.PublishOutcome.Returned, result.Outcome);

            // Transactional: all three were published inside the transaction; none is reported as confirmed because
            // a message was returned. Confirm: the batch stops at the returned message, "last" is never sent.
            Assert.Equal(mode == EasyRabbitFlow.Settings.ChannelMode.Transactional
                ? new[] { "first", "unroutable", "last" } : new[] { "first", "unroutable" }, result.MessageIds);
            Assert.Equal(mode == EasyRabbitFlow.Settings.ChannelMode.Transactional
                ? Array.Empty<string>() : new[] { "first" }, result.ConfirmedMessageIds);
        }
        finally
        {
            await ch.QueueDeleteAsync(name);
            await ch.ExchangeDeleteAsync(name);
        }
    }

    private static async Task<List<string>> DrainMessageIdsAsync(IChannel ch, string queue, int expected)
    {
        var ids = new List<string>();

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);

        while (ids.Count < expected && DateTime.UtcNow < deadline)
        {
            var delivery = await ch.BasicGetAsync(queue, autoAck: true);

            if (delivery == null)
            {
                await Task.Delay(50);
                continue;
            }

            ids.Add(delivery.BasicProperties.MessageId!);
        }

        return ids;
    }

    [Fact]
    public async Task PublishBatchAsync_Confirm_BatchLargerThanOneConfirmWindow_DeliversEveryMessageInOrder()
    {
        var queue = $"test-batch-window-{Guid.NewGuid():N}";
        await using var sp = (ServiceProvider)_fixture.BuildServiceProvider();
        var publisher = sp.GetRequiredService<IRabbitFlowPublisher>();
        using var conn = await _fixture.CreateDirectConnectionAsync();
        using var ch = await conn.CreateChannelAsync();
        await ch.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false);

        try
        {
            var messages = Enumerable.Range(0, 250).Select(i => new TestEvent { Id = $"m-{i:D3}" }).ToList();
            var expectedIds = messages.Select(m => m.Id).ToList();

            var result = await publisher.PublishBatchAsync(messages, queue, EasyRabbitFlow.Settings.ChannelMode.Confirm, messageIdSelector: m => m.Id);

            Assert.True(result.Success, result.Error?.ToString());
            Assert.Equal(EasyRabbitFlow.Settings.PublishOutcome.Confirmed, result.Outcome);
            Assert.Equal(expectedIds, result.MessageIds);
            Assert.Equal(expectedIds, result.ConfirmedMessageIds);
            Assert.Equal(expectedIds, await DrainMessageIdsAsync(ch, queue, 250));
        }
        finally
        {
            await ch.QueueDeleteAsync(queue);
        }
    }

    [Fact]
    public async Task PublishBatchAsync_Confirm_NullMessageMidBatch_ReportsEveryEarlierMessage_AndSendsNothingAfterIt()
    {
        var queue = $"test-batch-null-{Guid.NewGuid():N}";
        await using var sp = (ServiceProvider)_fixture.BuildServiceProvider();
        var publisher = sp.GetRequiredService<IRabbitFlowPublisher>();
        using var conn = await _fixture.CreateDirectConnectionAsync();
        using var ch = await conn.CreateChannelAsync();
        await ch.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false);

        try
        {
            var messages = Enumerable.Range(0, 250).Select(i => i == 150 ? null! : new TestEvent { Id = $"m-{i:D3}" }).ToList();
            var expectedIds = messages.Take(150).Select(m => m.Id).ToList();

            var result = await publisher.PublishBatchAsync(messages, queue, EasyRabbitFlow.Settings.ChannelMode.Confirm, messageIdSelector: m => m.Id);

            Assert.False(result.Success);
            Assert.IsType<ArgumentNullException>(result.Error);
            Assert.Equal(EasyRabbitFlow.Settings.PublishOutcome.NotSent, result.Outcome);
            Assert.Equal(250, result.MessageCount);
            Assert.Equal(expectedIds, result.MessageIds);
            Assert.Equal(expectedIds, result.ConfirmedMessageIds);
            Assert.Equal(expectedIds, await DrainMessageIdsAsync(ch, queue, 150));
            Assert.Equal(0u, await ch.MessageCountAsync(queue));
        }
        finally
        {
            await ch.QueueDeleteAsync(queue);
        }
    }

    [Fact]
    public async Task PublishBatchAsync_Confirm_SerializationFailureMidBatch_ReportsEveryEarlierMessage_AndSendsNothingAfterIt()
    {
        var queue = $"test-batch-poison-{Guid.NewGuid():N}";
        await using var sp = (ServiceProvider)_fixture.BuildServiceProvider();
        var publisher = sp.GetRequiredService<IRabbitFlowPublisher>();
        using var conn = await _fixture.CreateDirectConnectionAsync();
        using var ch = await conn.CreateChannelAsync();
        await ch.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false);

        try
        {
            var messages = Enumerable.Range(0, 250).Select(i => new PoisonSerializationEvent { Id = $"m-{i:D3}", ShouldThrow = i == 150 }).ToList();
            var expectedIds = messages.Take(150).Select(m => m.Id).ToList();

            var result = await publisher.PublishBatchAsync(messages, queue, EasyRabbitFlow.Settings.ChannelMode.Confirm, messageIdSelector: m => m.Id);

            Assert.False(result.Success);
            Assert.NotNull(result.Error);
            Assert.Equal(EasyRabbitFlow.Settings.PublishOutcome.NotSent, result.Outcome);
            Assert.Equal(expectedIds, result.MessageIds);
            Assert.Equal(expectedIds, result.ConfirmedMessageIds);
            Assert.Equal(expectedIds, await DrainMessageIdsAsync(ch, queue, 150));
            Assert.Equal(0u, await ch.MessageCountAsync(queue));
        }
        finally
        {
            await ch.QueueDeleteAsync(queue);
        }
    }

    [Fact]
    public async Task PublishBatchAsync_Confirm_QueueThatRejectsOverflow_ReportsFailure_AndOnlyTheAcceptedMessages()
    {
        // A full queue with overflow = reject-publish makes the broker refuse (nack) each message it cannot take.
        var queue = $"test-batch-reject-{Guid.NewGuid():N}";
        await using var sp = (ServiceProvider)_fixture.BuildServiceProvider();
        var publisher = sp.GetRequiredService<IRabbitFlowPublisher>();
        using var conn = await _fixture.CreateDirectConnectionAsync();
        using var ch = await conn.CreateChannelAsync();
        await ch.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false, arguments: new Dictionary<string, object?>
        {
            ["x-queue-type"] = "classic",
            ["x-max-length"] = 5,
            ["x-overflow"] = "reject-publish"
        });

        try
        {
            var messages = Enumerable.Range(0, 20).Select(i => new TestEvent { Id = $"m-{i:D3}" }).ToList();

            var result = await publisher.PublishBatchAsync(messages, queue, EasyRabbitFlow.Settings.ChannelMode.Confirm, messageIdSelector: m => m.Id);

            Assert.False(result.Success);
            Assert.NotNull(result.Error);
            Assert.Equal(EasyRabbitFlow.Settings.PublishOutcome.Rejected, result.Outcome);

            var inQueue = await DrainMessageIdsAsync(ch, queue, 5);

            // All twenty were sent in one window; the broker accepted exactly the ones that fit.
            Assert.Equal(5, inQueue.Count);
            Assert.Equal(messages.Select(m => m.Id), result.MessageIds);
            Assert.Equal(inQueue, result.ConfirmedMessageIds);
        }
        finally
        {
            await ch.QueueDeleteAsync(queue);
        }
    }

    [Fact]
    public async Task PublishBatchAsync_Confirm_ConcurrentBatches_AllSucceed()
    {
        var queue = $"test-batch-concurrent-{Guid.NewGuid():N}";
        await using var sp = (ServiceProvider)_fixture.BuildServiceProvider();
        var publisher = sp.GetRequiredService<IRabbitFlowPublisher>();
        using var conn = await _fixture.CreateDirectConnectionAsync();
        using var ch = await conn.CreateChannelAsync();
        await ch.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false);

        try
        {
            var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(batch =>
                publisher.PublishBatchAsync(
                    Enumerable.Range(0, 150).Select(i => new TestEvent { Id = $"b{batch}-{i:D3}" }).ToList(),
                    queue,
                    EasyRabbitFlow.Settings.ChannelMode.Confirm,
                    messageIdSelector: m => m.Id)));

            Assert.All(results, r => Assert.True(r.Success, r.Error?.ToString()));

            var delivered = await DrainMessageIdsAsync(ch, queue, 1200);

            Assert.Equal(1200, delivered.Distinct().Count());

            // Within each batch the messages keep their order, whatever the interleaving between batches.
            for (var batch = 0; batch < 8; batch++)
            {
                var prefix = $"b{batch}-";
                var ofBatch = delivered.Where(id => id.StartsWith(prefix, StringComparison.Ordinal)).ToList();

                Assert.Equal(ofBatch.OrderBy(id => id, StringComparer.Ordinal), ofBatch);
            }
        }
        finally
        {
            await ch.QueueDeleteAsync(queue);
        }
    }

    [Fact]
    public async Task PublishBatchAsync_Confirm_CancelledToken_ReturnsAFailedResult()
    {
        var queue = $"test-batch-cancel-{Guid.NewGuid():N}";
        await using var sp = (ServiceProvider)_fixture.BuildServiceProvider();
        var publisher = sp.GetRequiredService<IRabbitFlowPublisher>();
        using var conn = await _fixture.CreateDirectConnectionAsync();
        using var ch = await conn.CreateChannelAsync();
        await ch.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false);

        try
        {
            // The first publish opens the connection, so the cancelled batch below fails while publishing.
            Assert.True((await publisher.PublishAsync(new TestEvent { Id = "warm-up" }, queue)).Success);

            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();

            var messages = Enumerable.Range(0, 250).Select(i => new TestEvent { Id = $"m-{i:D3}" }).ToList();

            var result = await publisher.PublishBatchAsync(messages, queue, EasyRabbitFlow.Settings.ChannelMode.Confirm, cancellationToken: cancelled.Token);

            Assert.False(result.Success);
            Assert.IsAssignableFrom<OperationCanceledException>(result.Error);
            Assert.Empty(result.ConfirmedMessageIds);

            // Handed to the channel with a cancelled token: the library cannot tell whether the broker took it.
            Assert.Equal(EasyRabbitFlow.Settings.PublishOutcome.Unknown, result.Outcome);
        }
        finally
        {
            await ch.QueueDeleteAsync(queue);
        }
    }

    [Fact]
    public async Task PublishBatchAsync_Confirm_ReusesAPooledChannel_AndDiscardsItAfterAFailure()
    {
        var queue = $"test-batch-pool-{Guid.NewGuid():N}";
        await using var sp = (ServiceProvider)_fixture.BuildServiceProvider();
        var publisherContract = sp.GetRequiredService<IRabbitFlowPublisher>();
        var publisher = Assert.IsType<RabbitFlowPublisher>(publisherContract);
        using var conn = await _fixture.CreateDirectConnectionAsync();
        using var ch = await conn.CreateChannelAsync();
        await ch.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false);

        try
        {
            var messages = Enumerable.Range(0, 10).Select(i => new TestEvent { Id = $"m-{i}" }).ToList();

            Assert.True((await publisherContract.PublishBatchAsync(messages, queue, EasyRabbitFlow.Settings.ChannelMode.Confirm)).Success);
            Assert.Equal(1, GetPooledChannelCount(publisher));

            // The same channel serves the next batch and a single publish: the pool does not grow.
            Assert.True((await publisherContract.PublishBatchAsync(messages, queue, EasyRabbitFlow.Settings.ChannelMode.Confirm)).Success);
            Assert.True((await publisherContract.PublishAsync(messages[0], queue)).Success);
            Assert.Equal(1, GetPooledChannelCount(publisher));

            // A batch that fails leaves its channel in an unknown confirm state, so it is not returned.
            var failing = messages.Select((m, i) => i == 5 ? null! : m).ToList();
            Assert.False((await publisherContract.PublishBatchAsync(failing, queue, EasyRabbitFlow.Settings.ChannelMode.Confirm)).Success);
            Assert.Equal(0, GetPooledChannelCount(publisher));

            // A transactional batch never uses the confirm pool.
            Assert.True((await publisherContract.PublishBatchAsync(messages, queue, EasyRabbitFlow.Settings.ChannelMode.Transactional)).Success);
            Assert.Equal(0, GetPooledChannelCount(publisher));
        }
        finally
        {
            await ch.QueueDeleteAsync(queue);
        }
    }

    [Fact]
    public async Task PublishAsync_Outcome_TellsApartConfirmedReturnedRejectedNotSentAndUnknown()
    {
        var queue = $"test-outcome-{Guid.NewGuid():N}";
        var fullQueue = $"test-outcome-full-{Guid.NewGuid():N}";
        await using var sp = (ServiceProvider)_fixture.BuildServiceProvider();
        var publisher = sp.GetRequiredService<IRabbitFlowPublisher>();
        using var conn = await _fixture.CreateDirectConnectionAsync();
        using var ch = await conn.CreateChannelAsync();
        await ch.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false);
        await ch.QueueDeclareAsync(fullQueue, durable: true, exclusive: false, autoDelete: false, arguments: new Dictionary<string, object?>
        {
            ["x-queue-type"] = "classic",
            ["x-max-length"] = 1,
            ["x-overflow"] = "reject-publish"
        });

        try
        {
            // Confirmed: the broker took it.
            var confirmed = await publisher.PublishAsync(new TestEvent { Id = "ok" }, queueName: queue);
            Assert.True(confirmed.Success);
            Assert.Equal(EasyRabbitFlow.Settings.PublishOutcome.Confirmed, confirmed.Outcome);

            // Returned: mandatory, and no queue with that name.
            var returned = await publisher.PublishAsync(new TestEvent { Id = "nowhere" }, queueName: $"missing-{Guid.NewGuid():N}",
                options: new EasyRabbitFlow.Settings.PublishOptions { Mandatory = true });
            Assert.False(returned.Success);
            Assert.Equal(EasyRabbitFlow.Settings.PublishOutcome.Returned, returned.Outcome);

            // Rejected: the queue is full and refuses new messages.
            Assert.True((await publisher.PublishAsync(new TestEvent { Id = "fills-it" }, queueName: fullQueue)).Success);
            var rejected = await publisher.PublishAsync(new TestEvent { Id = "one-too-many" }, queueName: fullQueue);
            Assert.False(rejected.Success);
            Assert.Equal(EasyRabbitFlow.Settings.PublishOutcome.Rejected, rejected.Outcome);

            // What the broker's negative acknowledgement looks like to the library: a publish error that is not a return.
            Assert.False(Assert.IsType<RabbitMQ.Client.Exceptions.PublishException>(rejected.Error).IsReturn);

            // NotSent: it could not even be serialized, so nothing reached the broker.
            var notSent = await publisher.PublishAsync(new PoisonSerializationEvent { Id = "bad", ShouldThrow = true }, queueName: queue);
            Assert.False(notSent.Success);
            Assert.Equal(EasyRabbitFlow.Settings.PublishOutcome.NotSent, notSent.Outcome);

            // Unknown: handed to the channel with a token that is already cancelled. A successful publish first
            // leaves a channel in the pool, so the cancelled one gets as far as the channel.
            Assert.True((await publisher.PublishAsync(new TestEvent { Id = "warm" }, queueName: queue)).Success);
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            var unknown = await publisher.PublishAsync(new TestEvent { Id = "cancelled" }, queueName: queue, cancellationToken: cancelled.Token);
            Assert.False(unknown.Success);
            Assert.Equal(EasyRabbitFlow.Settings.PublishOutcome.Unknown, unknown.Outcome);

            Assert.Equal(1u, await ch.MessageCountAsync(fullQueue));
        }
        finally
        {
            await ch.QueueDeleteAsync(queue);
            await ch.QueueDeleteAsync(fullQueue);
        }
    }

    [Fact]
    public async Task PublishBatchAsync_Transactional_FailureBeforeCommit_IsNotSent_AndDeliversNothing()
    {
        var queue = $"test-outcome-tx-{Guid.NewGuid():N}";
        await using var sp = (ServiceProvider)_fixture.BuildServiceProvider();
        var publisher = sp.GetRequiredService<IRabbitFlowPublisher>();
        using var conn = await _fixture.CreateDirectConnectionAsync();
        using var ch = await conn.CreateChannelAsync();
        await ch.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false);

        try
        {
            // The third message cannot be serialized: the two before it were published inside a transaction that is
            // never committed.
            var messages = Enumerable.Range(0, 5).Select(i => new PoisonSerializationEvent { Id = $"m-{i}", ShouldThrow = i == 2 }).ToList();

            var result = await publisher.PublishBatchAsync(messages, queue, EasyRabbitFlow.Settings.ChannelMode.Transactional, messageIdSelector: m => m.Id);

            Assert.False(result.Success);
            Assert.Equal(EasyRabbitFlow.Settings.PublishOutcome.NotSent, result.Outcome);
            Assert.Equal(new[] { "m-0", "m-1" }, result.MessageIds);
            Assert.Empty(result.ConfirmedMessageIds);

            await Task.Delay(300);
            Assert.Equal(0u, await ch.MessageCountAsync(queue));

            var committed = await publisher.PublishBatchAsync(
                Enumerable.Range(0, 3).Select(i => new TestEvent { Id = $"ok-{i}" }).ToList(), queue,
                EasyRabbitFlow.Settings.ChannelMode.Transactional, messageIdSelector: m => m.Id);

            Assert.Equal(EasyRabbitFlow.Settings.PublishOutcome.Confirmed, committed.Outcome);
            Assert.Equal(new[] { "ok-0", "ok-1", "ok-2" }, committed.ConfirmedMessageIds);
        }
        finally
        {
            await ch.QueueDeleteAsync(queue);
        }
    }

    [Fact]
    public async Task PublishAsync_ExchangeWithSeveralQueues_OneRefuses_IsRejected_ButTheOtherQueuesKeepTheMessage()
    {
        // Rejected does not mean "delivered nowhere": the broker refuses the publication when any one queue refuses
        // it, and still delivers to the rest. Publishing again would duplicate the message in those.
        var id = Guid.NewGuid().ToString("N");
        var exchange = $"test-rejected-fanout-{id}";
        var open = $"test-rejected-open-{id}";
        var full = $"test-rejected-full-{id}";

        await using var sp = (ServiceProvider)_fixture.BuildServiceProvider();
        var publisher = sp.GetRequiredService<IRabbitFlowPublisher>();
        using var conn = await _fixture.CreateDirectConnectionAsync();
        using var ch = await conn.CreateChannelAsync();

        await ch.ExchangeDeclareAsync(exchange, "fanout", durable: true);
        await ch.QueueDeclareAsync(open, durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?> { ["x-queue-type"] = "classic" });
        await ch.QueueDeclareAsync(full, durable: true, exclusive: false, autoDelete: false, arguments: new Dictionary<string, object?>
        {
            ["x-queue-type"] = "classic",
            ["x-max-length"] = 1,
            ["x-overflow"] = "reject-publish"
        });
        await ch.QueueBindAsync(open, exchange, "");
        await ch.QueueBindAsync(full, exchange, "");

        try
        {
            var fits = await publisher.PublishToExchangeAsync(new TestEvent { Id = "fits" }, exchange, "", messageId: "fits");
            Assert.Equal(EasyRabbitFlow.Settings.PublishOutcome.Confirmed, fits.Outcome);

            var refused = await publisher.PublishToExchangeAsync(new TestEvent { Id = "refused-by-one" }, exchange, "", messageId: "refused-by-one");
            Assert.False(refused.Success);
            Assert.Equal(EasyRabbitFlow.Settings.PublishOutcome.Rejected, refused.Outcome);

            // The queue with room took both; the full one kept only the first.
            Assert.Equal(new[] { "fits", "refused-by-one" }, await DrainMessageIdsAsync(ch, open, 2));
            Assert.Equal(1u, await ch.MessageCountAsync(full));
        }
        finally
        {
            await ch.QueueDeleteAsync(open);
            await ch.QueueDeleteAsync(full);
            await ch.ExchangeDeleteAsync(exchange);
        }
    }

    private static int GetPooledChannelCount(RabbitFlowPublisher publisher)
    {
        var field = typeof(RabbitFlowPublisher).GetField("pooledChannelCount", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);

        return (int)field.GetValue(publisher)!;
    }
}
