using EasyRabbitFlow.Services;
using EasyRabbitFlow.Settings;
using EasyRabbitFlow.Tests.Fixtures;
using EasyRabbitFlow.Tests.Helpers;
using Microsoft.Extensions.DependencyInjection;

namespace EasyRabbitFlow.Tests;

[Collection("RabbitMq")]
public class TemporaryTests
{
    private readonly RabbitMqFixture _fixture;

    public TemporaryTests(RabbitMqFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task RunAsync_BrokerDisconnect_DoesNotCancelInFlightHandler()
    {
        // Arrange: a handler that already acked its message must be able to finish its (non-broker) work
        // even if the temporary connection is dropped meanwhile.
        using var sp = (ServiceProvider)_fixture.BuildServiceProvider();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var handlerOutcome = "not-run";

        var run = sp.GetRequiredService<IRabbitFlowTemporary>().RunAsync(
            new List<TestEvent> { new() { Id = "1", Message = "1" } },
            async (_, ct) =>
            {
                started.TrySetResult(true);
                try { await release.Task.WaitAsync(ct); handlerOutcome = "completed"; }
                catch (OperationCanceledException) { handlerOutcome = "canceled"; throw; }
            }, cancellationToken: deadline.Token);

        await started.Task.WaitAsync(deadline.Token);

        // Act
        Assert.Equal(0, await _fixture.CloseAllConnectionsAsync("temporary-test"));
        await Task.Delay(1500);
        Assert.False(run.IsCompleted);
        release.TrySetResult(true);
        var result = await run.WaitAsync(deadline.Token);

        // Assert
        Assert.Equal("completed", handlerOutcome);
        Assert.Equal(1, result.SucceededMessages);
        Assert.Equal(0, result.FailedMessages);
        Assert.Equal(1, result.ProcessedMessages);
        Assert.DoesNotContain(result.Errors, e => e.Stage == TemporaryRunErrorStage.Process);
    }

    [Fact]
    public async Task RunAsync_ProcessesAllMessages()
    {
        // Arrange
        var sp = _fixture.BuildServiceProvider();
        var temporary = sp.GetRequiredService<IRabbitFlowTemporary>();

        var messages = Enumerable.Range(1, 5)
            .Select(i => new TestEvent { Id = i.ToString(), Message = $"msg-{i}" })
            .ToList();

        var received = new List<TestEvent>();

        // Act
        var result = await temporary.RunAsync<TestEvent>(
            messages,
            async (msg, ct) =>
            {
                lock (received) { received.Add(msg); }
                await Task.CompletedTask;
            });

        // Assert
        Assert.True(result.Success);
        Assert.Equal(5, result.TotalMessages);
        Assert.Equal(5, result.PublishedMessages);
        Assert.Equal(5, result.ProcessedMessages);
        Assert.Equal(5, result.SucceededMessages);
        Assert.Equal(0, result.FailedMessages);
        Assert.Equal(5, received.Count);
    }

    [Fact]
    public async Task RunAsync_EmptyList_ReturnsZero()
    {
        var sp = _fixture.BuildServiceProvider();
        var temporary = sp.GetRequiredService<IRabbitFlowTemporary>();

        var result = await temporary.RunAsync<TestEvent>(
            new List<TestEvent>(),
            async (msg, ct) => await Task.CompletedTask);

        Assert.True(result.Success);
        Assert.Equal(0, result.TotalMessages);
        Assert.Equal(0, result.ProcessedMessages);
    }

    [Fact]
    public async Task RunAsync_EmptyOrNullList_InvokesTheCompletionCallback_OnEveryCollectionOverload()
    {
        var sp = _fixture.BuildServiceProvider();
        var temporary = sp.GetRequiredService<IRabbitFlowTemporary>();
        var empty = new List<TestEvent>();

        TemporaryRunResult? fromSync = null;
        TemporaryRunResult? fromAsync = null;
        TemporaryRunResult<int>? fromResults = null;
        TemporaryRunResult? fromNull = null;

        var syncResult = await temporary.RunAsync(empty, (_, _) => Task.CompletedTask, onCompleted: r => fromSync = r);

        var asyncResult = await temporary.RunAsync(empty, (_, _) => Task.CompletedTask, (r, _) =>
        {
            fromAsync = r;
            return Task.CompletedTask;
        });

        var withResults = await temporary.RunAsync<TestEvent, int>(empty, (_, _) => Task.FromResult(1), (r, _) =>
        {
            fromResults = r;
            return Task.CompletedTask;
        });

        var nullResult = await temporary.RunAsync((IReadOnlyList<TestEvent>)null!, (_, _) => Task.CompletedTask, onCompleted: r => fromNull = r);

        Assert.Same(syncResult, fromSync);
        Assert.Same(asyncResult, fromAsync);
        Assert.Same(withResults, fromResults);
        Assert.Same(nullResult, fromNull);
        Assert.Equal(0, withResults.TotalMessages);
        Assert.Empty(withResults.Results);
        Assert.True(withResults.Success);
        Assert.True(nullResult.Success);
    }

    [Fact]
    public async Task RunAsync_EmptyList_CompletionCallbackThatThrows_IsReportedInTheResult_NotThrown()
    {
        var sp = _fixture.BuildServiceProvider();
        var temporary = sp.GetRequiredService<IRabbitFlowTemporary>();

        var result = await temporary.RunAsync(
            new List<TestEvent>(),
            (_, _) => Task.CompletedTask,
            (_, _) => throw new InvalidOperationException("completion failed"));

        Assert.Equal(0, result.TotalMessages);

        var error = Assert.Single(result.Errors);
        Assert.Equal(TemporaryRunErrorStage.Completion, error.Stage);
        Assert.Equal("completion failed", error.Message);
    }

    [Fact]
    public async Task RunAsync_OnError_ReceivesTheErrorThatFailedTheMessage()
    {
        var sp = _fixture.BuildServiceProvider();
        var temporary = sp.GetRequiredService<IRabbitFlowTemporary>();
        var seen = new System.Collections.Concurrent.ConcurrentDictionary<string, TemporaryRunError>();

        var result = await temporary.RunAsync(
            new List<TestEvent> { new() { Id = "ok" }, new() { Id = "throws" }, new() { Id = "slow" } },
            async (msg, ct) =>
            {
                if (msg.Id == "throws") throw new InvalidOperationException("boom");
                if (msg.Id == "slow") await Task.Delay(TimeSpan.FromSeconds(30), ct);
            },
            onError: (msg, error, _) =>
            {
                seen[msg.Id] = error;
                return Task.CompletedTask;
            },
            options: new RunTemporaryOptions { Timeout = TimeSpan.FromMilliseconds(500), PrefetchCount = 3 });

        Assert.Equal(2, result.FailedMessages);
        Assert.Equal(2, seen.Count);

        Assert.Equal(TemporaryRunErrorStage.Process, seen["throws"].Stage);
        Assert.Equal("boom", seen["throws"].Message);
        Assert.Equal(nameof(InvalidOperationException), seen["throws"].ExceptionType);

        Assert.Equal(TemporaryRunErrorStage.Timeout, seen["slow"].Stage);

        // The callback is handed the same errors the result reports.
        Assert.Contains(seen["throws"], result.Errors);
        Assert.Contains(seen["slow"], result.Errors);
    }

    [Fact]
    public async Task RunAsync_BrokerThatCannotBeReached_ReturnsAFailedResult_AndCompletes_InsteadOfThrowing()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRabbitFlow(cfg => cfg.ConfigureHost(h =>
        {
            h.Host = "127.0.0.1";
            h.Port = 1; // nothing listens there
        }));

        await using var sp = services.BuildServiceProvider();
        var temporary = sp.GetRequiredService<IRabbitFlowTemporary>();

        var handled = 0;
        TemporaryRunResult? completed = null;

        var messages = Enumerable.Range(0, 3).Select(i => new TestEvent { Id = i.ToString() }).ToList();

        var result = await temporary.RunAsync(
            messages,
            (_, _) => { Interlocked.Increment(ref handled); return Task.CompletedTask; },
            onCompleted: r => completed = r).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Same(result, completed);
        Assert.False(result.Success);
        Assert.Equal(3, result.TotalMessages);
        Assert.Equal(3, result.FailedMessages);
        Assert.Equal(0, result.PublishedMessages);
        Assert.Equal(0, handled);
        Assert.Equal(TemporaryRunErrorStage.Setup, Assert.Single(result.Errors).Stage);

        async IAsyncEnumerable<TestEvent> Source()
        {
            yield return new TestEvent { Id = "never-pulled" };
            await Task.CompletedTask;
        }

        // An asynchronous source is not touched when the run cannot start.
        var streamed = await temporary.RunAsync(Source(), (_, _) => Task.CompletedTask).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.False(streamed.Success);
        Assert.Equal(0, streamed.TotalMessages);
        Assert.False(streamed.SourceCompleted);
        Assert.Equal(TemporaryRunErrorStage.Setup, Assert.Single(streamed.Errors).Stage);
    }

    [Fact]
    public async Task RunAsync_CountsEachMessageOnce_InTheProcessedMetric()
    {
        var sp = _fixture.BuildServiceProvider();
        var temporary = sp.GetRequiredService<IRabbitFlowTemporary>();
        var prefix = $"metric-{Guid.NewGuid():N}";
        var destination = $"{prefix}-temp-queue";

        long succeeded = 0;
        long failed = 0;

        using var listener = new System.Diagnostics.Metrics.MeterListener();

        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == RabbitFlowDiagnostics.MeterName && instrument.Name == "easyrabbitflow.temporary.messages.processed")
            {
                l.EnableMeasurementEvents(instrument);
            }
        };

        listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
        {
            string? tagDestination = null;
            string? tagOutcome = null;

            foreach (var tag in tags)
            {
                if (tag.Key == "destination") tagDestination = tag.Value?.ToString();
                if (tag.Key == "outcome") tagOutcome = tag.Value?.ToString();
            }

            // Other tests' runs use other prefixes: only this run's destination is counted.
            if (tagDestination != destination)
            {
                return;
            }

            if (tagOutcome == "success") Interlocked.Add(ref succeeded, value);
            if (tagOutcome == "failure") Interlocked.Add(ref failed, value);
        });

        listener.Start();

        var messages = Enumerable.Range(0, 6).Select(i => new TestEvent { Id = i.ToString() }).ToList();

        var result = await temporary.RunAsync(
            messages,
            (msg, _) => msg.Id is "2" or "4" ? throw new InvalidOperationException("boom") : Task.CompletedTask,
            options: new RunTemporaryOptions { QueuePrefixName = prefix, PrefetchCount = 3 });

        Assert.Equal(4, result.SucceededMessages);
        Assert.Equal(2, result.FailedMessages);
        Assert.Equal(4, Interlocked.Read(ref succeeded));
        Assert.Equal(2, Interlocked.Read(ref failed));
    }

    [Fact]
    public async Task RunAsync_HandlerThatFinishesAfterTheRunClosed_IsCountedOnce_InTheProcessedMetric()
    {
        var sp = _fixture.BuildServiceProvider();
        var temporary = sp.GetRequiredService<IRabbitFlowTemporary>();
        var prefix = $"metric-late-{Guid.NewGuid():N}";
        var destination = $"{prefix}-temp-queue";

        long succeeded = 0;
        long failed = 0;

        using var listener = new System.Diagnostics.Metrics.MeterListener();

        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == RabbitFlowDiagnostics.MeterName && instrument.Name == "easyrabbitflow.temporary.messages.processed")
            {
                l.EnableMeasurementEvents(instrument);
            }
        };

        listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
        {
            string? tagDestination = null;
            string? tagOutcome = null;

            foreach (var tag in tags)
            {
                if (tag.Key == "destination") tagDestination = tag.Value?.ToString();
                if (tag.Key == "outcome") tagOutcome = tag.Value?.ToString();
            }

            if (tagDestination != destination)
            {
                return;
            }

            if (tagOutcome == "success") Interlocked.Add(ref succeeded, value);
            if (tagOutcome == "failure") Interlocked.Add(ref failed, value);
        });

        listener.Start();

        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var cancellation = new CancellationTokenSource();

        // The handler ignores its token: it is still running when the cancelled run gives up waiting for it.
        var run = temporary.RunAsync(
            new List<TestEvent> { new() { Id = "late" } },
            async (_, _) =>
            {
                started.TrySetResult(true);
                try { await release.Task; }
                finally { finished.TrySetResult(true); }
            },
            options: new RunTemporaryOptions { QueuePrefixName = prefix },
            cancellationToken: cancellation.Token);

        await started.Task.WaitAsync(TimeSpan.FromSeconds(20));

        cancellation.Cancel();

        var result = await run.WaitAsync(TimeSpan.FromSeconds(40));

        Assert.Equal(1, result.FailedMessages);
        Assert.Equal(0, result.SucceededMessages);

        // Only now does the handler end, successfully, after the run reported its message as never processed.
        release.TrySetResult(true);
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.Delay(500);

        Assert.Equal(1, Interlocked.Read(ref failed));
        Assert.Equal(0, Interlocked.Read(ref succeeded));
    }

    [Fact]
    public async Task RunAsync_CompletionCallbackInvoked()
    {
        // Arrange
        var sp = _fixture.BuildServiceProvider();
        var temporary = sp.GetRequiredService<IRabbitFlowTemporary>();

        var messages = new List<TestEvent>
        {
            new() { Id = "1", Message = "a" },
            new() { Id = "2", Message = "b" }
        };

        int completedCount = 0;
        int errorCount = -1;
        TemporaryRunResult? callbackResult = null;

        // Act
        await temporary.RunAsync<TestEvent>(
            messages,
            async (msg, ct) => await Task.CompletedTask,
            onCompleted: r => { completedCount = r.ProcessedMessages; errorCount = r.FailedMessages; callbackResult = r; });

        // Assert
        Assert.Equal(2, completedCount);
        Assert.Equal(0, errorCount);
        // The callback now receives the full run result, not just counters.
        Assert.NotNull(callbackResult);
        Assert.True(callbackResult!.Success);
        Assert.Equal(2, callbackResult.TotalMessages);
        Assert.Equal(2, callbackResult.SucceededMessages);
        Assert.Empty(callbackResult.Errors);
    }

    [Fact]
    public async Task RunAsync_WithResults_CollectsResults()
    {
        // Arrange
        var sp = _fixture.BuildServiceProvider();
        var temporary = sp.GetRequiredService<IRabbitFlowTemporary>();

        var messages = Enumerable.Range(1, 3)
            .Select(i => new TestEvent { Id = i.ToString(), Message = $"item-{i}" })
            .ToList();

        var collectedResults = new List<string>();

        // Act
        var result = await temporary.RunAsync<TestEvent, string>(
            messages,
            async (msg, ct) =>
            {
                await Task.CompletedTask;
                return $"processed-{msg.Id}";
            },
            async (runResult, ct) =>
            {
                collectedResults.AddRange(runResult.Results);
                await Task.CompletedTask;
            });

        // Assert
        Assert.True(result.Success);
        Assert.Equal(3, result.ProcessedMessages);
        Assert.Equal(3, result.SucceededMessages);
        Assert.Equal(0, result.FailedMessages);
        Assert.Equal(3, result.Results.Count);
        Assert.Equal(3, collectedResults.Count);
        Assert.All(collectedResults, r => Assert.StartsWith("processed-", r));
    }

    [Fact]
    public async Task RunAsync_WithOptions_UsesCustomSettings()
    {
        // Arrange
        var sp = _fixture.BuildServiceProvider();
        var temporary = sp.GetRequiredService<IRabbitFlowTemporary>();

        var messages = new List<TestEvent>
        {
            new() { Id = "1", Message = "custom" }
        };

        var options = new RunTemporaryOptions
        {
            PrefetchCount = 2,
            QueuePrefixName = "custom-test"
        };

        var received = new List<TestEvent>();

        // Act
        var result = await temporary.RunAsync<TestEvent>(
            messages,
            async (msg, ct) =>
            {
                lock (received) { received.Add(msg); }
                await Task.CompletedTask;
            },
            options: options);

        // Assert
        Assert.True(result.Success);
        Assert.Equal(1, result.ProcessedMessages);
        Assert.Single(received);
    }

    [Fact]
    public async Task RunAsync_OnError_InvokedForFailedMessages()
    {
        // Arrange
        var sp = _fixture.BuildServiceProvider();
        var temporary = sp.GetRequiredService<IRabbitFlowTemporary>();

        var messages = Enumerable.Range(1, 3)
            .Select(i => new TestEvent { Id = i.ToString(), Message = $"msg-{i}" })
            .ToList();

        var failedMessages = new List<TestEvent>();

        // Act – message with Id "2" throws
        var result = await temporary.RunAsync<TestEvent>(
            messages,
            async (msg, ct) =>
            {
                if (msg.Id == "2")
                    throw new InvalidOperationException("Simulated failure");

                await Task.CompletedTask;
            },
            onCompleted: _ => { },
            onError: async (msg, error, ct) =>
            {
                lock (failedMessages) { failedMessages.Add(msg); }
                await Task.CompletedTask;
            },
            options: new RunTemporaryOptions { PrefetchCount = 1 });

        // Assert
        Assert.False(result.Success);
        Assert.Equal(3, result.ProcessedMessages);
        Assert.Equal(2, result.SucceededMessages);
        Assert.Equal(1, result.FailedMessages);
        Assert.Single(result.Errors);
        Assert.Single(failedMessages);
        Assert.Equal("2", failedMessages[0].Id);
    }

    [Fact]
    public async Task RunAsync_OnError_InvokedOnTimeout()
    {
        // Arrange
        var sp = _fixture.BuildServiceProvider();
        var temporary = sp.GetRequiredService<IRabbitFlowTemporary>();

        var messages = new List<TestEvent>
        {
            new() { Id = "slow", Message = "will-timeout" }
        };

        var failedMessages = new List<TestEvent>();

        // Act – handler exceeds the timeout
        var result = await temporary.RunAsync<TestEvent>(
            messages,
            async (msg, ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            },
            onError: async (msg, error, ct) =>
            {
                lock (failedMessages) { failedMessages.Add(msg); }
                await Task.CompletedTask;
            },
            options: new RunTemporaryOptions
            {
                Timeout = TimeSpan.FromMilliseconds(200),
                PrefetchCount = 1
            });

        // Assert
        Assert.False(result.Success);
        Assert.Equal(1, result.ProcessedMessages);
        Assert.Equal(0, result.SucceededMessages);
        Assert.Equal(1, result.FailedMessages);
        Assert.Single(result.Errors);
        Assert.Equal(TemporaryRunErrorStage.Timeout, result.Errors[0].Stage);
        Assert.Single(failedMessages);
        Assert.Equal("slow", failedMessages[0].Id);
    }

    [Fact]
    public async Task RunAsync_OnError_ReportsCorrectErrorCount()
    {
        // Arrange
        var sp = _fixture.BuildServiceProvider();
        var temporary = sp.GetRequiredService<IRabbitFlowTemporary>();

        var messages = Enumerable.Range(1, 4)
            .Select(i => new TestEvent { Id = i.ToString(), Message = $"msg-{i}" })
            .ToList();

        int completedTotal = 0;
        int completedErrors = 0;
        var failedMessages = new List<TestEvent>();

        // Act – even-numbered messages fail
        var result = await temporary.RunAsync<TestEvent>(
            messages,
            async (msg, ct) =>
            {
                if (int.Parse(msg.Id) % 2 == 0)
                    throw new Exception("Even fail");

                await Task.CompletedTask;
            },
            onCompleted: r => { completedTotal = r.ProcessedMessages; completedErrors = r.FailedMessages; },
            onError: async (msg, error, ct) =>
            {
                lock (failedMessages) 
                { 
                    failedMessages.Add(msg); 
                }
                await Task.CompletedTask;
            },
            options: new RunTemporaryOptions { PrefetchCount = 1 });

        // Assert
        Assert.False(result.Success);
        Assert.Equal(4, result.ProcessedMessages);
        Assert.Equal(2, result.SucceededMessages);
        Assert.Equal(2, result.FailedMessages);
        Assert.Equal(4, completedTotal);
        Assert.Equal(2, completedErrors);
        Assert.Equal(2, failedMessages.Count);
    }

    [Fact]
    public async Task RunAsync_WithResults_OnError_InvokedForFailedMessages()
    {
        // Arrange
        var sp = _fixture.BuildServiceProvider();
        var temporary = sp.GetRequiredService<IRabbitFlowTemporary>();

        var messages = Enumerable.Range(1, 3)
            .Select(i => new TestEvent { Id = i.ToString(), Message = $"item-{i}" })
            .ToList();

        var collectedResults = new List<string>();
        var failedMessages = new List<TestEvent>();

        // Act – message with Id "2" throws
        var result = await temporary.RunAsync<TestEvent, string>(
            messages,
            async (msg, ct) =>
            {
                if (msg.Id == "2")
                    throw new InvalidOperationException("Simulated failure");

                await Task.CompletedTask;
                return $"processed-{msg.Id}";
            },
            async (runResult, ct) =>
            {
                collectedResults.AddRange(runResult.Results);
                await Task.CompletedTask;
            },
            onError: async (msg, error, ct) =>
            {
                lock (failedMessages) { failedMessages.Add(msg); }
                await Task.CompletedTask;
            },
            options: new RunTemporaryOptions { PrefetchCount = 1 });

        // Assert
        Assert.False(result.Success);
        Assert.Equal(3, result.ProcessedMessages);
        Assert.Equal(2, result.SucceededMessages);
        Assert.Equal(1, result.FailedMessages);
        Assert.Equal(2, result.Results.Count);
        Assert.Equal(2, collectedResults.Count);
        Assert.Single(failedMessages);
        Assert.Equal("2", failedMessages[0].Id);
    }

    [Fact]
    public async Task RunAsync_OnError_NullCallback_DoesNotThrow()
    {
        // Arrange
        var sp = _fixture.BuildServiceProvider();
        var temporary = sp.GetRequiredService<IRabbitFlowTemporary>();

        var messages = new List<TestEvent>
        {
            new() { Id = "1", Message = "will-fail" }
        };

        // Act – handler throws but no onError callback provided
        var result = await temporary.RunAsync<TestEvent>(
            messages,
            async (msg, ct) =>
            {
                throw new Exception("Boom");
            },
            options: new RunTemporaryOptions { PrefetchCount = 1 });

        // Assert – should complete without throwing
        Assert.False(result.Success);
        Assert.Equal(1, result.ProcessedMessages);
        Assert.Equal(1, result.FailedMessages);
    }

    [Fact]
    public async Task RunAsync_PublishFailure_ReportsMessageIndex_And_InvokesOnError()
    {
        // Arrange
        var sp = _fixture.BuildServiceProvider();
        var temporary = sp.GetRequiredService<IRabbitFlowTemporary>();

        var messages = new List<PoisonSerializationEvent>
        {
            new() { Id = "0" },
            new() { Id = "1", ShouldThrow = true },
            new() { Id = "2" }
        };

        var received = new List<string>();
        var failedMessages = new List<PoisonSerializationEvent>();

        // Act – message at index 1 fails to serialize during publish
        var result = await temporary.RunAsync(
            messages,
            async (msg, ct) =>
            {
                lock (received) { received.Add(msg.Id); }
                await Task.CompletedTask;
            },
            onError: (msg, error, ct) =>
            {
                lock (failedMessages) { failedMessages.Add(msg); }
                return Task.CompletedTask;
            },
            options: new RunTemporaryOptions { PrefetchCount = 1 });

        // Assert
        Assert.False(result.Success);
        Assert.Equal(3, result.TotalMessages);
        Assert.Equal(2, result.PublishedMessages);
        Assert.Equal(2, result.ProcessedMessages);
        Assert.Equal(2, result.SucceededMessages);
        Assert.Equal(1, result.FailedMessages);
        Assert.Equal(2, received.Count);

        var error = Assert.Single(result.Errors);
        Assert.Equal(TemporaryRunErrorStage.Publish, error.Stage);
        Assert.Equal(1, error.MessageIndex);

        var failed = Assert.Single(failedMessages);
        Assert.Equal("1", failed.Id);
    }

    [Fact]
    public async Task RunAsync_RunTimeout_CompletesEarly_And_ReportsUnprocessedAsFailed()
    {
        // Arrange
        var sp = _fixture.BuildServiceProvider();
        var temporary = sp.GetRequiredService<IRabbitFlowTemporary>();

        var messages = Enumerable.Range(1, 3)
            .Select(i => new TestEvent { Id = i.ToString(), Message = $"msg-{i}" })
            .ToList();

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        // Act – every handler outlives the run timeout; without RunTimeout this would take 30s+
        var result = await temporary.RunAsync<TestEvent>(
            messages,
            async (msg, ct) => await Task.Delay(TimeSpan.FromSeconds(30), ct),
            options: new RunTemporaryOptions { PrefetchCount = 1, RunTimeout = TimeSpan.FromSeconds(2) });

        stopwatch.Stop();

        // Assert — how many messages reach a terminal state before the cutoff depends on
        // delivery/cancellation interleaving; the invariant is that none succeed and all 3 end up failed.
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(20), $"Run took {stopwatch.Elapsed}, expected to end shortly after the 2s RunTimeout.");
        Assert.False(result.Success);
        Assert.Equal(3, result.TotalMessages);
        Assert.Equal(3, result.PublishedMessages);
        Assert.InRange(result.ProcessedMessages, 0, 3);
        Assert.Equal(0, result.SucceededMessages);
        Assert.Equal(3, result.FailedMessages);
        Assert.Contains(result.Errors, e => e.Stage == TemporaryRunErrorStage.Timeout);
    }
}
