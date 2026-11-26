using System.Collections.Concurrent;
using EasyRabbitFlow.Exceptions;
using EasyRabbitFlow.Services;
using EasyRabbitFlow.Settings;
using EasyRabbitFlow.Tests.Helpers;
using Microsoft.Extensions.DependencyInjection;

namespace EasyRabbitFlow.Tests;

public class OtherTestEvent
{
    public string Id { get; set; } = string.Empty;
}

public struct ValueTestEvent
{
    public string Id { get; set; }
}

// HandleAsync exists only as an explicit interface implementation: the class has no public method of that name.
public class ExplicitInterfaceConsumer : IRabbitFlowConsumer<TestEvent>
{
    public static readonly ConcurrentBag<TestEvent> Received = new();

    Task IRabbitFlowConsumer<TestEvent>.HandleAsync(TestEvent message, RabbitFlowMessageContext context, CancellationToken cancellationToken)
    {
        Received.Add(message);
        return Task.CompletedTask;
    }
}

// A second public HandleAsync with another signature next to the interface method.
public class OverloadedHandleConsumer : IRabbitFlowConsumer<TestEvent>
{
    public static readonly ConcurrentBag<string> Calls = new();

    public Task HandleAsync(TestEvent message, RabbitFlowMessageContext context, CancellationToken cancellationToken)
    {
        Calls.Add("interface");
        return Task.CompletedTask;
    }

    public Task HandleAsync(TestEvent message)
    {
        Calls.Add("helper");
        return Task.CompletedTask;
    }
}

public class TwoEventTypesConsumer : IRabbitFlowConsumer<TestEvent>, IRabbitFlowConsumer<OtherTestEvent>
{
    public Task HandleAsync(TestEvent message, RabbitFlowMessageContext context, CancellationToken cancellationToken) => Task.CompletedTask;

    Task IRabbitFlowConsumer<OtherTestEvent>.HandleAsync(OtherTestEvent message, RabbitFlowMessageContext context, CancellationToken cancellationToken) => Task.CompletedTask;
}

public class ValueEventConsumer : IRabbitFlowConsumer<ValueTestEvent>
{
    public Task HandleAsync(ValueTestEvent message, RabbitFlowMessageContext context, CancellationToken cancellationToken) => Task.CompletedTask;
}

public class NotAConsumer
{
}

public class ConsumerRegistrationTests
{
    private static IReadOnlyList<IConsumerSettingsMarker> Register(Action<RabbitFlowConfigurator> configure)
    {
        var services = new ServiceCollection();

        configure(new RabbitFlowConfigurator(services));

        return services
            .Where(d => d.ServiceType == typeof(IConsumerSettingsMarker))
            .Select(d => (IConsumerSettingsMarker)d.ImplementationInstance!)
            .ToList();
    }

    private static T Get<T>(object settings, string property) => (T)settings.GetType().GetProperty(property)!.GetValue(settings)!;

    [Fact]
    public async Task ExplicitInterfaceImplementation_IsRegisteredAndInvoked()
    {
        ExplicitInterfaceConsumer.Received.Clear();

        var marker = Assert.Single(Register(c => c.AddConsumer<ExplicitInterfaceConsumer>("explicit-orders", _ => { })));

        Assert.Equal(typeof(TestEvent), marker.EventType);

        await marker.Factory.InvokeHandleAsync(new ExplicitInterfaceConsumer(), new TestEvent { Id = "e-1" }, null!, CancellationToken.None);

        Assert.Equal("e-1", Assert.Single(ExplicitInterfaceConsumer.Received).Id);
    }

    [Fact]
    public async Task ExtraPublicHandleAsyncOverload_DoesNotBreakRegistration_AndTheInterfaceMethodIsInvoked()
    {
        OverloadedHandleConsumer.Calls.Clear();

        var marker = Assert.Single(Register(c => c.AddConsumer<OverloadedHandleConsumer>("overloaded-orders", _ => { })));

        await marker.Factory.InvokeHandleAsync(new OverloadedHandleConsumer(), new TestEvent { Id = "o-1" }, null!, CancellationToken.None);

        Assert.Equal("interface", Assert.Single(OverloadedHandleConsumer.Calls));
    }

    [Fact]
    public void ConsumerForSeveralEventTypes_IsRejected_NamingTheEventTypes()
    {
        var ex = Assert.Throws<RabbitFlowException>(() => Register(c => c.AddConsumer<TwoEventTypesConsumer>("two-events", _ => { })));

        Assert.Contains(nameof(TwoEventTypesConsumer), ex.Message);
        Assert.Contains(nameof(TestEvent), ex.Message);
        Assert.Contains(nameof(OtherTestEvent), ex.Message);
    }

    [Fact]
    public void ClassWithoutTheConsumerInterface_IsRejected()
    {
        var ex = Assert.Throws<RabbitFlowException>(() => Register(c => c.AddConsumer<NotAConsumer>("not-a-consumer", _ => { })));

        Assert.Contains(nameof(NotAConsumer), ex.Message);
        Assert.Contains("IRabbitFlowConsumer", ex.Message);
    }

    [Fact]
    public void ValueTypeEvent_IsRejected_WithAnActionableMessage()
    {
        var ex = Assert.Throws<RabbitFlowException>(() => Register(c => c.AddConsumer<ValueEventConsumer>("value-events", _ => { })));

        Assert.Contains(nameof(ValueTestEvent), ex.Message);
        Assert.Contains("reference type", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ZeroPrefetchCount_IsAcceptedAtRegistration()
    {
        // Not a registration error: the consumer starts with one slot and a warning (see ConsumerTests).
        var marker = Assert.Single(Register(c => c.AddConsumer<TestConsumer>("orders", cfg => cfg.PrefetchCount = 0)));

        Assert.Equal(0, marker.SettingsInstance.PrefetchCount);
    }

    [Fact]
    public void NullSettingsDelegate_IsRejected()
    {
        Assert.Throws<ArgumentNullException>(() => Register(c => c.AddConsumer<TestConsumer>("orders", null!)));
    }

    [Fact]
    public void SameConsumerClassOnTwoQueues_KeepsItsOwnAutoGenerateSettingsPerQueue()
    {
        var markers = Register(c =>
        {
            c.AddConsumer<TestConsumer>("orders-eu", cfg =>
            {
                cfg.AutoGenerate = true;
                cfg.ConfigureAutoGenerate(ag =>
                {
                    ag.ExchangeName = "orders-eu-topic";
                    ag.RoutingKey = "eu";
                    ag.QueueType = QueueType.Quorum;
                });
            });

            c.AddConsumer<TestConsumer>("orders-us", cfg =>
            {
                cfg.AutoGenerate = true;
                cfg.ConfigureAutoGenerate(ag =>
                {
                    ag.ExchangeName = "orders-us-topic";
                    ag.RoutingKey = "us";
                    ag.QueueType = QueueType.Classic;
                });
            });
        });

        Assert.Equal(2, markers.Count);

        var eu = markers.Single(m => m.SettingsInstance.QueueName == "orders-eu").SettingsInstance.AutoGenerateInstance!;
        var us = markers.Single(m => m.SettingsInstance.QueueName == "orders-us").SettingsInstance.AutoGenerateInstance!;

        Assert.Equal("orders-eu-topic", Get<string>(eu, nameof(AutoGenerateSettings<TestConsumer>.ExchangeName)));
        Assert.Equal("eu", Get<string>(eu, nameof(AutoGenerateSettings<TestConsumer>.RoutingKey)));
        Assert.Equal(QueueType.Quorum, Get<QueueType?>(eu, nameof(AutoGenerateSettings<TestConsumer>.QueueType)));

        Assert.Equal("orders-us-topic", Get<string>(us, nameof(AutoGenerateSettings<TestConsumer>.ExchangeName)));
        Assert.Equal("us", Get<string>(us, nameof(AutoGenerateSettings<TestConsumer>.RoutingKey)));
        Assert.Equal(QueueType.Classic, Get<QueueType?>(us, nameof(AutoGenerateSettings<TestConsumer>.QueueType)));
    }

    [Fact]
    public void SameConsumerClassOnTwoQueues_KeepsItsOwnRetryAndReprocessSettingsPerQueue()
    {
        var markers = Register(c =>
        {
            c.AddConsumer<TestConsumer>("orders-eu", cfg =>
            {
                cfg.AutoGenerate = true;
#pragma warning disable CS0618 // In-process retries are deprecated but still supported.
                cfg.ConfigureRetryPolicy(rp => { rp.MaxRetryCount = 4; rp.RetryInterval = 250; });
#pragma warning restore CS0618
                cfg.ConfigureDeadLetterReprocess(r => r.MaxReprocessAttempts = 7);
            });

            // No retry policy and no reprocessor on this one: it must not inherit the other queue's.
            c.AddConsumer<TestConsumer>("orders-us", cfg => cfg.AutoGenerate = true);
        });

        var eu = markers.Single(m => m.SettingsInstance.QueueName == "orders-eu").SettingsInstance;
        var us = markers.Single(m => m.SettingsInstance.QueueName == "orders-us").SettingsInstance;

        Assert.Equal(4, Get<int>(eu.RetryPolicyInstance!, nameof(RetryPolicy<TestConsumer>.MaxRetryCount)));
        Assert.Equal(250, Get<int>(eu.RetryPolicyInstance!, nameof(RetryPolicy<TestConsumer>.RetryInterval)));
        Assert.Equal(7, Get<int>(eu.DeadLetterReprocessInstance!, nameof(DeadLetterReprocessSettings<TestConsumer>.MaxReprocessAttempts)));

        Assert.Null(us.RetryPolicyInstance);
        Assert.Null(us.DeadLetterReprocessInstance);
        Assert.Null(us.AutoGenerateInstance);
    }
}
