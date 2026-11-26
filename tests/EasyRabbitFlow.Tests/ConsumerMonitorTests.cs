using System.Diagnostics.Metrics;
using EasyRabbitFlow.Services;
using EasyRabbitFlow.Settings;
using EasyRabbitFlow.Tests.Fixtures;
using EasyRabbitFlow.Tests.Helpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using RabbitMQ.Client;

namespace EasyRabbitFlow.Tests;

[Collection("RabbitMq")]
public class ConsumerMonitorTests
{
    private readonly RabbitMqFixture _fixture;

    public ConsumerMonitorTests(RabbitMqFixture fixture)
    {
        _fixture = fixture;
    }

    private static async Task<bool> WaitForAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;

        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(100);
        }

        return condition();
    }

    private static void ConfigureQueue<TConsumer>(ConsumerSettings<TConsumer> cfg) where TConsumer : class
    {
        cfg.AutoGenerate = true;
        cfg.ConfigureAutoGenerate(ag =>
        {
            ag.GenerateExchange = false;
            ag.GenerateDeadletterQueue = false;
        });
    }

    private async Task DeleteQueuesAsync(params string[] queues)
    {
        using var conn = await _fixture.CreateDirectConnectionAsync();
        using var ch = await conn.CreateChannelAsync();

        foreach (var queue in queues)
        {
            await ch.QueueDeleteAsync(queue);
        }
    }

    private static async Task<HealthCheckResult> RunHealthCheckAsync(IServiceProvider sp)
    {
        var check = new RabbitFlowHealthCheck(
            sp.GetRequiredService<IRabbitFlowState>(),
            new RabbitFlowHealthCheckOptions { RequireRunningConsumers = true },
            sp.GetRequiredService<IRabbitFlowConsumerMonitor>());

        return await check.CheckHealthAsync(new HealthCheckContext
        {
            Registration = new HealthCheckRegistration("rabbitflow", check, failureStatus: null, tags: null)
        });
    }

    [Fact]
    public void PublisherOnlyApplication_HasNoConsumers()
    {
        var sp = _fixture.BuildServiceProvider();

        Assert.Empty(sp.GetRequiredService<IRabbitFlowConsumerMonitor>().GetConsumers());
    }

    [Fact]
    public async Task ReportsRunningDisabledAndStopped_AndFeedsHealthCheckAndGauges()
    {
        var queue = $"test-monitor-{Guid.NewGuid():N}";
        var disabledQueue = $"test-monitor-off-{Guid.NewGuid():N}";

        var sp = _fixture.BuildServiceProviderWithConsumers(settings =>
        {
            settings.AddConsumer<TestConsumer>(queue, cfg =>
            {
                ConfigureQueue(cfg);
                cfg.PrefetchCount = 3;
                cfg.ConsumerId = "monitor-test";
            });

            settings.AddConsumer<LoggingConsumer>(disabledQueue, cfg =>
            {
                ConfigureQueue(cfg);
                cfg.Enable = false;
            });
        });

        var monitor = sp.GetRequiredService<IRabbitFlowConsumerMonitor>();

        Assert.Empty(monitor.GetConsumers());

        var hostedService = sp.GetServices<IHostedService>().First();
        await hostedService.StartAsync(CancellationToken.None);

        try
        {
            var consumers = monitor.GetConsumers();

            Assert.Equal(2, consumers.Count);

            var running = consumers[0];
            Assert.Equal(queue, running.QueueName);
            Assert.Equal(typeof(TestConsumer), running.ConsumerType);
            Assert.Equal("monitor-test", running.ConsumerId);
            Assert.Equal(ConsumerStatus.Running, running.Status);
            Assert.Equal(0, running.ActiveHandlers);
            Assert.Equal(3, running.MaxConcurrentHandlers);
            Assert.Equal(0, running.RecoveryCount);
            Assert.Null(running.LastError);

            var disabled = consumers[1];
            Assert.Equal(disabledQueue, disabled.QueueName);
            Assert.Equal(typeof(LoggingConsumer), disabled.ConsumerType);
            Assert.Equal(ConsumerStatus.Disabled, disabled.Status);

            var health = await RunHealthCheckAsync(sp);
            Assert.Equal(HealthStatus.Healthy, health.Status);
            Assert.Equal("Running", health.Data[$"{queue}.{nameof(TestConsumer)}.status"]);

            var statuses = new List<(string Queue, string Status)>();
            var activeHandlerQueues = new List<string>();

            using (var listener = new MeterListener())
            {
                listener.InstrumentPublished = (instrument, l) =>
                {
                    if (instrument.Meter.Name == RabbitFlowDiagnostics.MeterName && instrument.Name.StartsWith("easyrabbitflow.consumer.", StringComparison.Ordinal))
                    {
                        l.EnableMeasurementEvents(instrument);
                    }
                };

                listener.SetMeasurementEventCallback<int>((instrument, value, tags, _) =>
                {
                    string? tagQueue = null;
                    string? tagStatus = null;

                    foreach (var tag in tags)
                    {
                        if (tag.Key == "queue") tagQueue = tag.Value?.ToString();
                        if (tag.Key == "status") tagStatus = tag.Value?.ToString();
                    }

                    if (instrument.Name == "easyrabbitflow.consumer.status")
                    {
                        statuses.Add((tagQueue!, tagStatus!));
                    }
                    else if (instrument.Name == "easyrabbitflow.consumer.active_handlers")
                    {
                        activeHandlerQueues.Add(tagQueue!);
                    }
                });

                listener.Start();
                listener.RecordObservableInstruments();
            }

            Assert.Contains((queue, "running"), statuses);
            Assert.Contains((disabledQueue, "disabled"), statuses);
            Assert.Contains(queue, activeHandlerQueues);
            Assert.DoesNotContain(disabledQueue, activeHandlerQueues);
        }
        finally
        {
            await hostedService.StopAsync(CancellationToken.None);
            await DeleteQueuesAsync(queue);
        }

        Assert.Equal(ConsumerStatus.Stopped, monitor.GetConsumers()[0].Status);
        Assert.Equal(ConsumerStatus.Disabled, monitor.GetConsumers()[1].Status);
    }

    [Fact]
    public async Task ActiveHandlers_CountsDeliveriesBeingHandled()
    {
        TokenHonoringHoldConsumer.Reset();

        var queue = $"test-monitor-active-{Guid.NewGuid():N}";

        var sp = _fixture.BuildServiceProviderWithConsumers(settings =>
        {
            settings.AddConsumer<TokenHonoringHoldConsumer>(queue, cfg =>
            {
                ConfigureQueue(cfg);
                cfg.PrefetchCount = 4;
                cfg.Timeout = TimeSpan.FromSeconds(120);
            });
        });

        var monitor = sp.GetRequiredService<IRabbitFlowConsumerMonitor>();

        // Cancelling the host token releases the held handlers, so the stop below does not wait for them.
        using var lifetime = new CancellationTokenSource();

        var hostedService = sp.GetServices<IHostedService>().First();
        await hostedService.StartAsync(lifetime.Token);

        try
        {
            var publisher = sp.GetRequiredService<IRabbitFlowPublisher>();
            await publisher.PublishAsync(new TestEvent { Id = "held-1" }, queue);
            await publisher.PublishAsync(new TestEvent { Id = "held-2" }, queue);

            var reached = await WaitForAsync(() => monitor.GetConsumers()[0].ActiveHandlers == 2, TimeSpan.FromSeconds(10));

            var state = monitor.GetConsumers()[0];
            Assert.True(reached, $"ActiveHandlers was {state.ActiveHandlers}; expected 2.");
            Assert.Equal(4, state.MaxConcurrentHandlers);
            Assert.Equal(ConsumerStatus.Running, state.Status);
        }
        finally
        {
            lifetime.Cancel();
            await hostedService.StopAsync(CancellationToken.None);
            await DeleteQueuesAsync(queue);
        }

        Assert.Equal(0, monitor.GetConsumers()[0].ActiveHandlers);
    }

    [Fact]
    public async Task DroppedConnection_IsReportedAsRecovery_AndTheConsumerReturnsToRunning()
    {
        var queue = $"test-monitor-recover-{Guid.NewGuid():N}";

        var sp = _fixture.BuildServiceProviderWithConsumers(
            settings => settings.AddConsumer<TestConsumer>(queue, ConfigureQueue),
            host => host.NetworkRecoveryInterval = TimeSpan.FromSeconds(1));

        var monitor = sp.GetRequiredService<IRabbitFlowConsumerMonitor>();

        var hostedService = sp.GetServices<IHostedService>().First();
        await hostedService.StartAsync(CancellationToken.None);

        try
        {
            Assert.Equal(ConsumerStatus.Running, monitor.GetConsumers()[0].Status);

            Assert.Equal(0, await _fixture.CloseAllConnectionsAsync("monitor-recovery-test"));

            var recovered = await WaitForAsync(() =>
            {
                var current = monitor.GetConsumers()[0];
                return current.RecoveryCount >= 1 && current.Status == ConsumerStatus.Running;
            }, TimeSpan.FromSeconds(30));

            var state = monitor.GetConsumers()[0];
            Assert.True(recovered, $"Status={state.Status}, RecoveryCount={state.RecoveryCount}, LastError={state.LastError}");
            Assert.NotNull(state.LastError);
            Assert.NotNull(state.LastErrorUtc);
        }
        finally
        {
            await hostedService.StopAsync(CancellationToken.None);
            await DeleteQueuesAsync(queue);
        }
    }

    [Fact]
    public async Task DroppedConnection_WithRecoveryDisabled_IsReportedAsFaulted_AndFailsTheHealthCheck()
    {
        var queue = $"test-monitor-faulted-{Guid.NewGuid():N}";

        var sp = _fixture.BuildServiceProviderWithConsumers(
            settings => settings.AddConsumer<TestConsumer>(queue, ConfigureQueue),
            host => host.AutomaticRecoveryEnabled = false);

        var monitor = sp.GetRequiredService<IRabbitFlowConsumerMonitor>();

        var hostedService = sp.GetServices<IHostedService>().First();
        await hostedService.StartAsync(CancellationToken.None);

        try
        {
            Assert.Equal(ConsumerStatus.Running, monitor.GetConsumers()[0].Status);

            Assert.Equal(0, await _fixture.CloseAllConnectionsAsync("monitor-faulted-test"));

            var faulted = await WaitForAsync(() => monitor.GetConsumers()[0].Status == ConsumerStatus.Faulted, TimeSpan.FromSeconds(15));

            var state = monitor.GetConsumers()[0];
            Assert.True(faulted, $"Status={state.Status}, LastError={state.LastError}");
            Assert.NotNull(state.LastError);
            Assert.Equal(0, state.RecoveryCount);

            var health = await RunHealthCheckAsync(sp);
            Assert.Equal(HealthStatus.Unhealthy, health.Status);
            Assert.Contains(queue, health.Description);
            Assert.Equal("Faulted", health.Data[$"{queue}.{nameof(TestConsumer)}.status"]);
        }
        finally
        {
            await hostedService.StopAsync(CancellationToken.None);
            await DeleteQueuesAsync(queue);
        }
    }
}
